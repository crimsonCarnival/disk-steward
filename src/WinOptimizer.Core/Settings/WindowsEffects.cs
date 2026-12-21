using System.Runtime.InteropServices;

namespace WinOptimizer.Core;

/// <summary>Animation settings through the documented SystemParametersInfo actions.</summary>
public sealed class WindowsEffects : IEffects
{
    private const int GetAnimation = 0x48, SetAnimation = 0x49, GetClientArea = 0x1042, SetClientArea = 0x1043;
    private const int Save = 0x01 | 0x02; // Persist and tell running programs.

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo
    {
        public int Size;
        public int MinAnimate;
    }

    public bool Get(string effect)
    {
        if (effect == "effects.minimize")
        {
            var info = new AnimationInfo { Size = Marshal.SizeOf<AnimationInfo>() };
            return SystemParametersInfo(GetAnimation, info.Size, ref info, 0) && info.MinAnimate != 0;
        }
        var on = 0;
        return SystemParametersInfo(GetClientArea, 0, ref on, 0) && on != 0;
    }

    public bool Set(string effect, bool on)
    {
        if (effect == "effects.minimize")
        {
            var info = new AnimationInfo { Size = Marshal.SizeOf<AnimationInfo>(), MinAnimate = on ? 1 : 0 };
            return SystemParametersInfo(SetAnimation, info.Size, ref info, Save);
        }
        // This action takes the value in the pointer argument itself.
        return SystemParametersInfo(SetClientArea, 0, on ? 1 : 0, Save);
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int parameter, ref AnimationInfo value, int flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int parameter, ref int value, int flags);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(int action, int parameter, nint value, int flags);
}
