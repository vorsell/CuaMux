using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Transport;
using System.Text.Json.Nodes;

namespace CuaMux.Driver;

public sealed partial class DesktopAdapter : IDisposable
{
    private readonly IDriver driver;
    private readonly IDesktopState desktop;
    private readonly IWindowSystem system;
    public Capabilities Capabilities { get; }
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
    internal DesktopAdapter(IDriver driver,IDesktopState desktop,IWindowSystem system,bool elevated)
    {
        this.driver=driver;
        this.desktop=desktop;
        this.system=system;
        this.elevated=elevated;
        windows=new(driver,system,desktop,elevated);
        Capabilities=DriverCapabilities.Describe(driver,system);
    }

    private ToolCall Map(Target target,ClientStep step,NativeTree? tree,FrameInfo? frame) =>
        Actions.Map(target,step,tree,frame,step.Coordinate && frame==null
            ? system.InputArea(target.Key.DriverId,target.Info.Bounds) : null);

    public async Task<Reply> ExecuteAsync(ExecutionGate.Work work)
    {
        var request=work.Request;
        var id=request.Target.WindowId;
        var command=request.Steps[0];
        bool submitted=false, entered=false, readSent=false;
        Reply Bad(Failure failure,bool uncertain=false,ScreenshotContextReason? reason=null)
        {
            var result=ExecutionResult.Interrupted(request,failure,uncertain && submitted,reason);
            if(readSent) result.Steps[0]=result.Steps[0] with {ReadSubmitted=true};
            return new(result);
        }
        Reply Done(byte[]? bytes=null,FrameInfo? frame=null,WindowInfo? state=null,bool? effect=null)
        {
            var attachment=bytes==null?null:new Attachment(Protocol.NewId(),frame==null?"application/json":command.Operation?.Format=="jpeg"?"image/jpeg":"image/png",bytes.Length);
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
            desktop.ValidateStep(op);
            if(DriverCapabilities.FailureFor(system.SupportFor(op.Action)) is {} unavailable)
                return Bad(unavailable);
            var target=windows.Check(id);
            if(op.ConditionalWait)
            {
                CheckGate(()=>readSent=true);
                await WaitForConditionAsync(op,target,held=>entered=held,token);
                return Done();
            }
            if(Actions.WindowCommand(op.Action))
            {
                void CheckWindow()
                {
                    windows.Check(id);
                    if(!elevated && op.Action==ActionKind.Activate && desktop.ForegroundPrivilege()!=Privilege.Standard)
                        throw new DriverError(Failure.PermissionRequired);
                }
                bool accepted=false;
                if ((op.Action==ActionKind.Activate && driver.Supports("bring_to_front")) ||
                    (op.Action is ActionKind.Move or ActionKind.Resize && system is IDriverGeometry && driver.Supports("set_window_frame")))
                {
                    Task<JsonObject>? activation=null;
                    CheckGate(()=>
                    {
                        CheckWindow();
                        submitted=true;
                        var w=target.Info.Bounds;
                        activation=op.Action==ActionKind.Activate ?
                            driver.InvokeAsync("bring_to_front",new {pid=target.Info.Pid,window_id=target.Key.DriverId},token):
                            driver.InvokeAsync("set_window_frame",new {pid=target.Info.Pid,window_id=target.Key.DriverId,
                                x=op.X??w.X,y=op.Y??w.Y,width=op.Width??w.Width,height=op.Height??w.Height},token);
                    });
                    await activation!;
                    accepted=true;
                }
                else CheckGate(()=>{ CheckWindow(); submitted=true; accepted=system.Post(target.Key.DriverId,op); });
                Invalidate();
                if(!accepted) return Bad(Failure.ExecutionFailed,true);
                WindowInfo? observed=null;
                for(int n=0;n<15;n++)
                {
                    observed=windows.Current(id)?.Info;
                    if(Actions.Changed(op,observed)) break;
                    await Task.Delay(30,token);
                }
                return Done(state:observed,effect:Actions.Changed(op,observed));
            }
            if(target.Info.State=="minimized") return Bad(Failure.TargetChanged);
            // The Manager performed any long wait. Never continue waiting after its final checks.
            var currentTarget=windows.Check(id);
            if(!Actions.SameView(target.Info,currentTarget.Info)) return Bad(Failure.TargetChanged);
            CheckInputConditions(op,currentTarget.Info);
            var frame=op.Frame!=null && frames.TryGetValue(op.Frame,out var entry) && entry.Window==id ? entry.Frame : null;
            if(op.Action==ActionKind.MovePointer)
            {
                var (x,y)=Actions.Point(currentTarget.Info,op,frame);
                var point=new ScreenPoint(target.Info.Bounds.X+x,target.Info.Bounds.Y+y);
                CheckGate(()=>
                {
                    var final=windows.Check(id);
                    if(!Actions.SameView(currentTarget.Info,final.Info) || !final.Info.Focused ||
                        !system.Hit(final.Key.DriverId,point)) throw new DriverError(Failure.TargetChanged);
                    submitted=true;
                    if(!system.MovePointer(point)) throw new DriverError(Failure.ExecutionFailed);
                });
                Invalidate();
                var state=windows.Current(id)?.Info;
                return Done(state:state,effect:state?.Focused==true && system.At(point) && system.Hit(target.Key.DriverId,point));
            }
            var call=Map(currentTarget,op,trees.GetValueOrDefault(id),frame);
            if(!driver.Supports(call.Name)) return Bad(Failure.Unsupported);
            if(op.Writes || op.Action is ActionKind.Tree or ActionKind.Probe) trees.Remove(id);
            if(op.Writes) ForgetFrames(id);
            Task<JsonObject>? pending=null;
            CheckGate(()=>
            {
                var final=windows.Check(id);
                if(!Actions.SameView(currentTarget.Info,final.Info)) throw new DriverError(Failure.TargetChanged);
                CheckInputConditions(op,final.Info);
                if(op.Coordinate && op.Frame==null)
                {
                    var verified=Map(final,op,null,null);
                    if(!call.Args.SequenceEqual(verified.Args)) throw new DriverError(Failure.TargetChanged);
                }
                if(op.Foreground && op.Coordinate)
                {
                    bool Visible(bool end)
                    {
                        var (x,y)=Actions.Point(final.Info,op,frame,end);
                        return system.Hit(final.Key.DriverId,new(final.Info.Bounds.X+x,final.Info.Bounds.Y+y));
                    }
                    if(!Visible(false) || op.Action==ActionKind.Drag && !Visible(true)) throw new DriverError(Failure.TargetChanged);
                }
                submitted=op.Writes;
                readSent=!op.Writes;
                pending=driver.InvokeAsync(call.Name,call.Args,token);
            });
            var raw=await pending!;
            token.ThrowIfCancellationRequested();
            if(op.Writes) return Done(state:windows.Current(id)?.Info,effect:false);
            var data=raw["structuredContent"] as JsonObject ?? throw new DriverError(Failure.InvalidReply);
            if(data["window_id"]?.ToString()!=target.Key.DriverId.ToString() || data["pid"]?.ToString()!=target.Key.Pid.ToString() ||
                !Actions.SameView(target.Info,windows.Check(id).Info)) return Bad(Failure.TargetChanged);
            if(op.Action==ActionKind.Capture)
            {
                var captured=system.Render(CaptureSource.Decode(raw),target.Info,op,target.Key.DriverId);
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
        catch(DriverError e) { return Bad(e.Failure,e.Uncertain,e.ScreenshotReason); }
        catch(OperationCanceledException) { return Bad(Failure.Cancelled,true); }
        catch(ProtocolException e) { return Bad(e.Message switch
        {
            "OUTSIDE_FRAME"=>Failure.OutsideFrame,"ATTACHMENT_LIMIT"=>Failure.AttachmentLimit,_=>Failure.InvalidReply
        },true); }
        catch(Exception) { return Bad(Failure.ExecutionFailed,true); }
        finally { if(entered) lane.Release(); }
    }
    public void Dispose() { system.Dispose(); lane.Dispose(); }
}
