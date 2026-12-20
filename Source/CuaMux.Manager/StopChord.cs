using CuaMux.Contracts;

namespace CuaMux.Manager;

public sealed record EmergencyStopSettings(bool Enabled=false,string Hotkey="Ctrl+F10",bool Consume=true,
    bool FollowElevation=true,bool RequireManualResume=true);

// State is bounded to the trigger and the left/right modifier bits. Never store a key stream.
public sealed class StopChord(StopKey chord,bool consume,bool held=false)
{
    private int sides;
    private bool down=held,swallow;

    public bool Handle(int key,int flags,out bool fire)
    {
        fire=false;
        if((flags & 0x12)!=0) return false; // LLKHF_INJECTED or LLKHF_LOWER_IL_INJECTED, either edge
        bool up=(flags & 0x80)!=0;
        if(key!=chord.Trigger)
        {
            int bit=key switch
            {
                0x12 or 0xA4=>1, 0x11 or 0xA2=>2, 0x10 or 0xA0=>4, 0x5B=>8,
                0xA5=>16, 0xA3=>32, 0xA1=>64, 0x5C=>128, _=>0
            };
            sides=up ? sides & ~bit : sides | bit;
            return false;
        }
        if(up)
        {
            bool handled=swallow;
            down=swallow=false;
            return handled;
        }
        if(!down)
        {
            down=true;
            fire=(((sides>>4)|sides)&15)==chord.Modifiers;
            swallow=fire && consume;
        }
        return swallow;
    }
}
