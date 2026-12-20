using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed record ToolCall(string Name,Dictionary<string,object> Args);

internal static class Actions
{
    internal static bool SameView(WindowInfo a,WindowInfo b) =>
        a.Id==b.Id && a.Bounds==b.Bounds && a.Dpi==b.Dpi && a.State==b.State;

    internal static ToolCall Map(Target target,ClientStep op,NativeTree? tree,FrameInfo? frame)
    {
        var info=target.Info;
        var args=new Dictionary<string,object>
        {
            ["pid"]=info.Pid, ["window_id"]=(long)target.Key.Handle
        };
        if (op.Action is ActionKind.Capture or ActionKind.Tree or ActionKind.Probe)
        {
            bool image=op.Action==ActionKind.Capture;
            args["include_screenshot"]=image;
            args["include_accessibility_tree"]=!image;
            args["tree_format"]="elements";
            if(!image) args["max_elements"]=op.Action==ActionKind.Probe ? 125 : 2500;
            return new("get_window_state",args);
        }
        if(op.Unsupported) throw new DriverError(Failure.Unsupported);
        args["delivery_mode"]=op.Foreground ? "foreground" : "background";
        if (op.Element!=null)
        {
            if (tree==null || tree.Tree.Id!=op.Snapshot || !SameView(tree.Window,info) ||
                !tree.Tokens.TryGetValue(op.Element,out var token)) throw new DriverError(Failure.StaleReference);
            args["element_token"]=token;
        }
        if(op.Frame!=null)
        {
            if(frame==null || frame.Id!=op.Frame || frame.Window!=info.Bounds || frame.Dpi!=info.Dpi)
                throw new DriverError(Failure.StaleReference);
            var a=frame.Map(op.X!.Value,op.Y!.Value);
            if(op.Action==ActionKind.Drag)
            {
                var b=frame.Map(op.ToX!.Value,op.ToY!.Value);
                args["from_x"]=a.X; args["from_y"]=a.Y; args["to_x"]=b.X; args["to_y"]=b.Y;
                args["duration_ms"]=op.DurationMs??500;
            }
            else { args["x"]=a.X; args["y"]=a.Y; }
        }
        if(op.Button!=null) args["button"]=op.Button;
        if(op.Action==ActionKind.Click && op.Frame==null && op.Element==null)
            throw new DriverError(Failure.StaleReference);
        if(op.Action==ActionKind.Press)
        {
            args["key"]=op.Key!;
            if(op.Modifiers!=null) args["modifiers"]=op.Modifiers;
        }
        if(op.Action==ActionKind.Type) args["text"]=op.Text!;
        if(op.Action==ActionKind.SetValue) args["value"]=op.Text!;
        if(op.Action==ActionKind.Scroll) { args["direction"]=op.Direction!; args["amount"]=op.Amount??3; }
        string name=op.Action switch
        {
            ActionKind.Click=>"click", ActionKind.SetValue=>"set_value", ActionKind.Press=>"press_key",
            ActionKind.Type=>"type_text", ActionKind.Drag=>"drag", ActionKind.Scroll=>"scroll",
            _=>throw new DriverError(Failure.Unsupported)
        };
        return new(name,args);
    }
}
