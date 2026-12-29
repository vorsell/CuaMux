using CuaMux.Platform;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed record ToolCall(string Name,Dictionary<string,object> Args);

internal static class Actions
{
    internal static bool WindowCommand(ActionKind kind) => kind is ActionKind.Activate or ActionKind.Minimize or
        ActionKind.Restore or ActionKind.Maximize or ActionKind.Move or ActionKind.Resize or ActionKind.Close;
    internal static bool Changed(ClientStep step,WindowInfo? actual) => step.Action switch
    {
        ActionKind.Activate => actual?.Focused == true,
        ActionKind.Minimize => actual?.State == "minimized",
        ActionKind.Maximize => actual?.State == "maximized",
        ActionKind.Restore => actual?.State == "normal",
        ActionKind.Move => actual?.Bounds.X == step.X && actual?.Bounds.Y == step.Y,
        ActionKind.Resize => actual?.Bounds.Width == step.Width && actual?.Bounds.Height == step.Height,
        ActionKind.Close => actual == null,
        _ => false
    };

    internal static bool SameView(WindowInfo a,WindowInfo b) =>
        a.Id==b.Id && a.Bounds==b.Bounds && a.Dpi==b.Dpi && a.State==b.State && a.Client==b.Client;

    internal static (int X,int Y) Point(WindowInfo info,ClientStep op,FrameInfo? frame,bool end=false)
    {
        if(op.Frame!=null && (frame==null || frame.Id!=op.Frame || frame.Window!=info.Bounds || frame.Dpi!=info.Dpi))
            throw new DriverError(Failure.StaleReference);
        return FrameGeometry.Resolve(info.Bounds,info.Client,frame,(end?op.ToX:op.X)!.Value,(end?op.ToY:op.Y)!.Value,op.Space);
    }
    internal static ToolCall Map(Target target,ClientStep op,NativeTree? tree,FrameInfo? frame,Bounds? inputArea=null)
    {
        var info=target.Info;
        var args=new Dictionary<string,object>
        {
            ["pid"]=info.Pid, ["window_id"]=target.Key.DriverId
        };
        if (op.Action is ActionKind.Capture or ActionKind.Tree or ActionKind.Probe)
        {
            bool image=op.Action==ActionKind.Capture;
            args["include_screenshot"]=image;
            args["include_accessibility_tree"]=!image;
            args["tree_format"]="elements";
            // Crop and resize only once, after locating the native pixels within the window.
            if(image) args["max_image_dimension"]=0;
            else args["max_elements"]=op.Action==ActionKind.Probe ? 125 : 2500;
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
        if(op.Coordinate)
        {
            var area=frame==null ? inputArea : frame.ImageBounds;
            (int X,int Y) Pixel(bool end)
            {
                var p=Point(info,op,frame,end);
                if(area==null) return p;
                Protocol.Require(area.Contains(p.X-area.X,p.Y-area.Y),"OUTSIDE_FRAME");
                return (p.X-area.X,p.Y-area.Y);
            }
            var a=Pixel(false);
            if(op.Action==ActionKind.Drag)
            {
                var b=Pixel(true);
                args["from_x"]=a.X; args["from_y"]=a.Y; args["to_x"]=b.X; args["to_y"]=b.Y;
                args["duration_ms"]=op.DurationMs??500;
            }
            else { args["x"]=a.X; args["y"]=a.Y; }
        }
        if(op.Button!=null) args["button"]=op.Button;
        if(op.Action==ActionKind.DoubleClick) args["count"]=2;
        if(op.Action==ActionKind.Click && !op.Coordinate && op.Element==null)
            throw new DriverError(Failure.StaleReference);
        // The native mouse schema uses singular "modifier". press_key uses "modifiers".
        if(op.Action==ActionKind.Click && op.Modifiers!=null) args["modifier"]=op.Modifiers;
        if(op.Action==ActionKind.Press)
        {
            args["key"]=op.Key!;
            if(op.Modifiers!=null) args["modifiers"]=op.Modifiers;
        }
        if(op.Action==ActionKind.Type) args["text"]=op.Text!;
        if(op.Action==ActionKind.SetValue) args["value"]=op.Text!;
        if(op.Action==ActionKind.ScrollControl && op.Element==null)
            throw new DriverError(Failure.StaleReference);
        if(op.Action is ActionKind.Scroll or ActionKind.ScrollControl) { args["direction"]=op.Direction!; args["amount"]=op.Amount??3; }
        string name=op.Action switch
        {
            ActionKind.Click or ActionKind.DoubleClick=>"click", ActionKind.SetValue=>"set_value", ActionKind.Press=>"press_key",
            ActionKind.Type=>"type_text", ActionKind.Drag=>"drag", ActionKind.Scroll or ActionKind.ScrollControl=>"scroll",
            _=>throw new DriverError(Failure.Unsupported)
        };
        return new(name,args);
    }
}
