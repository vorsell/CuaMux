namespace CuaMux.Contracts;

// Shared grammar for the editor, the Manager and both listener hosts.
public readonly record struct StopKey(int Trigger,int Modifiers)
{
    public static StopKey Parse(string hotkey)
    {
        var parts=hotkey.ToUpperInvariant().Split('+',StringSplitOptions.TrimEntries);
        int mods=0;
        foreach(var part in parts[..^1])
        {
            int bit=part switch { "ALT"=>1,"CTRL"=>2,"SHIFT"=>4,"WIN"=>8,_=>0 };
            Protocol.Require(bit!=0 && (mods&bit)==0,"INVALID_HOTKEY");
            mods|=bit;
        }
        var key=parts[^1];
        if(key.StartsWith('F') && int.TryParse(key.AsSpan(1),out var f) && f is >=1 and <=24 and not 12 && key=="F"+f)
            return new(0x6f+f,mods);
        if(mods!=0 && key.Length==1 && char.IsAsciiLetterOrDigit(key[0])) return new(key[0],mods);
        if(mods!=0 && key is "ESC" or "PAUSE") return new(key=="ESC"?27:19,mods);
        throw new ProtocolException("INVALID_HOTKEY");
    }
}
