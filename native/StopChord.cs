// Only the configured trigger and left/right modifier bits have state.
// Neither key names nor key events ever go up the Manager pipe.
public sealed class StopChord {
    readonly int trigger, modifiers;
    readonly bool consume;
    int sides;
    bool down, swallow;
    public StopChord(int trigger,int modifiers,bool consume,bool held=false) {
        down=held;
        this.trigger=trigger;this.modifiers=modifiers;this.consume=consume;
    }
    static int Modifier(int key) {
        switch(key) {
            case 0x12: case 0xA4:return 1;  // Alt
            case 0x11: case 0xA2:return 2;  // Ctrl
            case 0x10: case 0xA0:return 4;  // Shift
            case 0x5B:return 8;
            case 0xA5:return 16;
            case 0xA3:return 32;
            case 0xA1:return 64;
            case 0x5C:return 128;
            default:return 0;
        }
    }
    public bool Handle(int key,int flags,out bool stop) {
        stop=false;
        // LLKHF_INJECTED / LLKHF_LOWER_IL_INJECTED. Filter both edges
        // before touching either modifier state or repeat suppression.
        if((flags & 0x12)!=0)return false;
        bool up=(flags & 0x80)!=0;
        if(key!=trigger) {
            int bit=Modifier(key);
            if(bit!=0)sides=up ? sides & ~bit : sides | bit;
            return false;
        }
        if(up) {
            bool handled=swallow;
            down=swallow=false;
            return handled;
        }
        if(!down) {
            down=true;
            stop=(((sides>>4)|sides)&15)==modifiers;
            swallow=stop && consume;
        }
        return swallow;
    }
}
