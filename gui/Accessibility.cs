using System;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Provider;
using System.Windows.Forms;

// Some Framework 4.x installations expose owner-drawn WinForms buttons
// only as HWND panes. Give these two control types stable, localized UIA
// metadata. Other controls keep their native providers.
[ComVisible(true)]
public sealed class PanelActionProvider : IRawElementProviderSimple, IInvokeProvider, IToggleProvider {
    readonly ButtonBase control;
    PanelActionProvider(ButtonBase value) {control=value;}
    internal static bool Respond(ButtonBase c,ref Message m) {
        if(m.Msg!=0x003D || m.LParam.ToInt64()!=AutomationInteropProvider.RootObjectId) return false;
        m.Result=AutomationInteropProvider.ReturnRawElementProvider(c.Handle,m.WParam,m.LParam,new PanelActionProvider(c));
        return true;
    }
    public ProviderOptions ProviderOptions {get{return ProviderOptions.ServerSideProvider;}}
    public IRawElementProviderSimple HostRawElementProvider {get{return AutomationInteropProvider.HostProviderFromHandle(control.Handle);}}
    public object GetPatternProvider(int id) {
        return id==(control is Button ? InvokePatternIdentifiers.Pattern.Id : TogglePatternIdentifiers.Pattern.Id) ? this : null;
    }
    public object GetPropertyValue(int id) {
        if(id==AutomationElementIdentifiers.ControlTypeProperty.Id) return control is Button ? ControlType.Button.Id : ControlType.CheckBox.Id;
        if(id==AutomationElementIdentifiers.AutomationIdProperty.Id) return control.Name;
        if(id==AutomationElementIdentifiers.NameProperty.Id) return control.AccessibleName??control.Text;
        if(id==AutomationElementIdentifiers.IsKeyboardFocusableProperty.Id) return control.CanFocus;
        if(id==AutomationElementIdentifiers.IsEnabledProperty.Id) return control.Enabled;
        return null;
    }
    public void Invoke() {
        control.BeginInvoke((Action)delegate {
            var button=control as Button;
            if(button!=null && button.CanSelect)button.PerformClick();
        });
    }
    public ToggleState ToggleState {
        get {return control is CheckBox && ((CheckBox)control).Checked ? ToggleState.On : ToggleState.Off;}
    }
    public void Toggle() {
        control.BeginInvoke((Action)delegate {
            var box=control as CheckBox;
            if(box!=null && box.CanSelect)box.Checked=!box.Checked;
        });
    }
}
sealed class PanelButton : Button {
    protected override void WndProc(ref Message m) {
        if(!PanelActionProvider.Respond(this,ref m)) base.WndProc(ref m);
    }
}
sealed class PanelCheckBox : CheckBox {
    protected override void WndProc(ref Message m) {
        if(!PanelActionProvider.Respond(this,ref m)) base.WndProc(ref m);
    }
}
