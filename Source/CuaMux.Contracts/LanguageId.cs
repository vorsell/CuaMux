using System.Linq;

namespace CuaMux.Contracts;

// The identifier is a configuration value, never a relative path or user-visible name.
public static class LanguageId
{
    public static bool Valid(string? value)
    {
        if(value is not {Length:>=2 and <=35}) return false;
        var parts=value.Split('-');
        return parts[0].Length is >=2 and <=8 && parts[0].All(char.IsAsciiLetter) &&
            parts.Skip(1).All(p=>p.Length is >=1 and <=8 && p.All(char.IsAsciiLetterOrDigit));
    }
}
