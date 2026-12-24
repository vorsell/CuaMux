using System.Runtime.InteropServices;

namespace CuaMux.Platform.Windows;

public static class WindowsAudio
{
    public static bool CanNotify() => SHQueryUserNotificationState(out int state)==0 && state==5;

    // Caller keeps the pinned audio alive while the asynchronous player owns its address.
    public static void Play(byte[] data, bool interrupt)
    {
        const uint asyncFlag=1,noDefault=2,memory=4,noStop=16,system=0x00200000;
        uint flags=asyncFlag|noDefault|memory|system;
        if(!interrupt) flags|=noStop;
        _=PlaySoundW(Marshal.UnsafeAddrOfPinnedArrayElement(data,0),0,flags);
    }

    [DllImport("shell32.dll",ExactSpelling=true)]
    private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("winmm.dll",ExactSpelling=true)]
    private static extern bool PlaySoundW(nint sound,nint module,uint flags);
}
