using System.Runtime.InteropServices;

namespace AlongDesk;

internal sealed partial class RecordingInput
{
    private const uint StopMessage = 0x8001;
    [StructLayout(LayoutKind.Sequential)]
    private struct Keyboard { public int Key, Scan, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Mouse { public NativeDesktop.Point Point; public int Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Device { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct RawMouse
    {
        [FieldOffset(0)] public int Type;
        [FieldOffset(24)] public ushort Flags;
        [FieldOffset(36)] public int X;
        [FieldOffset(40)] public int Y;
        [FieldOffset(44)] public uint Extra;
    }

    private static bool RegisterMouse(nint window)
    {
        Device device = new() { Page = 1, Usage = 2, Flags = window == 0 ? 1u : 0x100u, Target = window };
        return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf<Device>());
    }

    private delegate void Foreground(nint hook, uint code, nint window, int obj, int child, uint thread, uint time);
    private delegate nint Hook(int code, nint msg, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWinEventHook(uint first, uint last,
        nint module, Foreground callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, Hook proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint handle, uint command, out RawMouse data, ref uint size, uint header);
}
