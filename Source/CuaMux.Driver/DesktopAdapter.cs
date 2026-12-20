using CuaMux.Contracts;
using CuaMux.Transport;
using System.Text.Json.Nodes;

namespace CuaMux.Driver;

public sealed class DesktopAdapter : IDisposable
{
    private readonly IDriver driver;
    private readonly WindowEvents events = new();
    private readonly WindowCatalog windows;
    private readonly Dictionary<string,NativeTree> trees=[];
    private readonly Dictionary<string,(string Window, FrameInfo Frame)> frames=[];
    private void ForgetFrames(string window)
    {
        foreach(var key in frames.Where(p=>p.Value.Window==window).Select(p=>p.Key).ToArray()) frames.Remove(key);
    }
    // ABI operations share the native snapshot store. Never run two mutations against the same native reference.
    private readonly SemaphoreSlim lane=new(1,1);
    private readonly bool elevated;
    public DesktopAdapter(DriverSession session)
    {
        driver=session;
        elevated=LocalPipes.CurrentPrivilege()==Privilege.Elevated;
        windows=new(driver,events,elevated);
    }

    public async Task<Reply> ExecuteAsync(ExecutionGate.Work work)
    {
        var request=work.Request;
        var id=request.Target.WindowId;
        var command=request.Steps[0];
        bool submitted=false, entered=false, readSent=false;
        Reply Bad(Failure failure,bool uncertain=false)
        {
            var result=ExecutionResult.Interrupted(request,failure,uncertain && submitted);
            if(readSent) result.Steps[0]=result.Steps[0] with {ReadSubmitted=true};
            return new(result);
        }
        Reply Done(byte[]? bytes=null,FrameInfo? frame=null,WindowInfo? state=null,bool? effect=null)
        {
            var attachment=bytes==null?null:new Attachment(Protocol.NewId(),frame==null?"application/json":"image/png",bytes.Length);
            StepResult step=new(0,StepStatus.Completed,submitted ? Dispatch.Sent : Dispatch.NotSent,Cleanup.NotRequired,
                Effect: effect==null ? null : effect.Value ? Effect.Verified : Effect.Unverified,
                Evidence:effect==true ? Evidence.WindowState : null,ReadSubmitted:readSent);
            return new(new(request.Scope,request.StopEpoch,[step],attachment,frame,state),bytes??[]);
        }
        void CheckGate(Action handoff)
        {
            if(work.TryDispatch(0,true,handoff) is {} error) throw new DriverError(error);
        }
        void Invalidate() { trees.Remove(id); ForgetFrames(id); }
        try
        {
            if(request.Steps.Length!=1 || command.Grant!=null || command.Permit!=null) return Bad(Failure.Unsupported);
            var token=work.Token;
            var op=command.Operation;
            if(op?.Action==ActionKind.Wait)
            {
                CheckGate(()=>{});
                await Task.Delay(op.DelayMs!.Value,token);
                return Done();
            }
            await lane.WaitAsync(token);
            entered=true;
            if(command.Action==StepKind.ListWindows)
            {
                CheckGate(()=>{});
                var found=await windows.ListAsync(token);
                var current=found.Select(x=>x.Info.Id).ToHashSet();
                foreach(var key in trees.Keys.Where(k=>!current.Contains(k)).ToArray()) trees.Remove(key);
                foreach(var pair in frames.Where(p=>!current.Contains(p.Value.Window)).ToArray()) frames.Remove(pair.Key);
                return Done(DesktopPayload.Encode(found));
            }
            if (op==null || op.Unsupported) return Bad(Failure.Unsupported);
            var target=windows.Check(id);
            if(Windows.WindowCommand(op.Action))
            {
                void CheckWindow()
                {
                    windows.Check(id);
                    if(!elevated && op.Action==ActionKind.Activate && DesktopState.ForegroundPrivilege()!=Privilege.Standard)
                        throw new DriverError(Failure.PermissionRequired);
                }
                bool accepted=false;
                if (op.Action==ActionKind.Activate && driver.Supports("bring_to_front"))
                {
                    Task<JsonObject>? activation=null;
                    CheckGate(()=>
                    {
                        CheckWindow();
                        submitted=true;
                        activation=driver.InvokeAsync("bring_to_front",
                            new {pid=target.Info.Pid,window_id=(long)target.Key.Handle},token);
                    });
                    await activation!;
                    accepted=true;
                }
                else CheckGate(()=>{ CheckWindow(); submitted=true; accepted=Windows.Post(target.Key.Handle,op); });
                Invalidate();
                if(!accepted) return Bad(Failure.ExecutionFailed,true);
                WindowInfo? observed=null;
                for(int n=0;n<15;n++)
                {
                    observed=windows.Current(id)?.Info;
                    if(Windows.Changed(op,observed)) break;
                    await Task.Delay(30,token);
                }
                return Done(state:observed,effect:Windows.Changed(op,observed));
            }
            if(target.Info.State=="minimized") return Bad(Failure.TargetChanged);
            if(op.Foreground && !target.Info.Focused)
            {
                // Do not monopolize the driver while waiting for user focus.
                lane.Release();
                entered=false;
                while (!windowsFocused())
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(40,token);
                }
                await lane.WaitAsync(token);
                entered=true;
                bool windowsFocused()=>Windows.Focused(target.Key.Handle);
            }
            var currentTarget=windows.Check(id);
            if(!Actions.SameView(target.Info,currentTarget.Info)) return Bad(Failure.TargetChanged);
            if(op.Foreground && !currentTarget.Info.Focused) return Bad(Failure.FocusRequired);
            var frame=op.Frame!=null && frames.TryGetValue(op.Frame,out var entry) && entry.Window==id ? entry.Frame : null;
            var call=Actions.Map(currentTarget,op,trees.GetValueOrDefault(id),frame);
            if(!driver.Supports(call.Name)) return Bad(Failure.Unsupported);
            if(op.Writes || op.Action is ActionKind.Tree or ActionKind.Probe) trees.Remove(id);
            if(op.Writes) ForgetFrames(id);
            Task<JsonObject>? pending=null;
            CheckGate(()=>
            {
                if(op.Foreground && !Windows.Focused(target.Key.Handle)) throw new DriverError(Failure.FocusRequired);
                submitted=op.Writes;
                readSent=!op.Writes;
                pending=driver.InvokeAsync(call.Name,call.Args,token);
            });
            var raw=await pending!;
            token.ThrowIfCancellationRequested();
            if(op.Writes) return Done(state:windows.Current(id)?.Info,effect:false);
            var data=raw["structuredContent"] as JsonObject ?? throw new DriverError(Failure.InvalidReply);
            if(data["window_id"]?.ToString()!=target.Key.Handle.ToString() || data["pid"]?.ToString()!=target.Key.Pid.ToString() ||
                !Actions.SameView(target.Info,windows.Check(id).Info)) return Bad(Failure.TargetChanged);
            if(op.Action==ActionKind.Capture)
            {
                var captured=Images.Read(raw,target.Info,op);
                token.ThrowIfCancellationRequested();
                while(frames.Count>=1024) frames.Remove(frames.Keys.First());
                frames[captured.Frame.Id]=(id,captured.Frame);
                return Done(captured.Data,captured.Frame,target.Info);
            }
            var tree=TreeReader.Read(data,target.Info);
            var result=DesktopPayload.Encode(tree.Tree);
            token.ThrowIfCancellationRequested();
            if(op.Action==ActionKind.Tree) trees[id]=tree;
            return Done(result,state:target.Info);
        }
        catch(DriverError e) { return Bad(e.Failure,e.Failure is Failure.ExecutionFailed or Failure.Deadline or Failure.InvalidReply); }
        catch(OperationCanceledException) { return Bad(Failure.Cancelled,true); }
        catch(ProtocolException e) { return Bad(e.Message switch
        {
            "OUTSIDE_FRAME"=>Failure.OutsideFrame,"ATTACHMENT_LIMIT"=>Failure.AttachmentLimit,_=>Failure.InvalidReply
        },true); }
        catch(Exception) { return Bad(Failure.ExecutionFailed,true); }
        finally { if(entered) lane.Release(); }
    }
    public void Dispose() { events.Dispose(); lane.Dispose(); }
}
