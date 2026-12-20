using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    private TextBox? recording;
    private PanelButton? recordButton;

    // Consume a single chord only while this panel's record button has focus.
    // Never suspend or replace the active emergency listener.
    private void ToggleCapture(TextBox text,PanelButton button)
    {
        if(recording!=null) {CancelCapture();return;}
        if(!button.Focus()) return;
        recording=text;
        recordButton=button;
        button.BackColor=d.Tint;
        button.ForeColor=d.Selected;
        text.Enabled=false;
        feedback.ForeColor=d.Accent;
        feedback.Text=T("recordHelp");
    }
    private void CancelCapture()
    {
        if(recording==null || recordButton==null) return;
        var text=recording;
        var button=recordButton;
        recording=null;recordButton=null;
        if(text.IsDisposed || button.IsDisposed || ending) return;
        text.Enabled=true;
        button.BackColor=d.Card;
        button.ForeColor=d.Ink;
        feedback.Text=T("windowHint");
        feedback.ForeColor=d.Hint;
    }

    internal static string? Chord(Keys data,bool win)
    {
        var key=data & Keys.KeyCode;
        List<string> parts=[];
        if(data.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if(data.HasFlag(Keys.Alt)) parts.Add("Alt");
        if(data.HasFlag(Keys.Shift)) parts.Add("Shift");
        if(win) parts.Add("Win");
        parts.Add(key switch {
            Keys.Escape=>"Esc",Keys.Pause=>"Pause",
            >=Keys.D0 and <=Keys.D9=>((int)key-(int)Keys.D0).ToString(),
            >=Keys.F1 and <=Keys.F24 or >=Keys.A and <=Keys.Z=>key.ToString(),
            _=>""
        });
        var candidate=string.Join("+",parts);
        try { StopKey.Parse(candidate);return candidate; }
        catch(ProtocolException) {return null;}
    }

    private bool CaptureKey(Keys data)
    {
        if(recording is not {} text || recordButton?.Focused!=true) return false;
        if(data==Keys.Escape) {CancelCapture();return true;}
        if((data&Keys.KeyCode) is Keys.ControlKey or Keys.Menu or Keys.ShiftKey or Keys.LWin or Keys.RWin)
            return true;
        var candidate=Chord(data,GetKeyState(0x5B)<0 || GetKeyState(0x5C)<0);
        if(candidate==null)
        {
            feedback.Text=T("keyError");
            feedback.ForeColor=d.Danger;
            return true;
        }
        CancelCapture();
        text.Text=candidate;
        text.Focus();
        return true;
    }
}
