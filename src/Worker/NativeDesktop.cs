using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal static class NativeDesktop
{
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        StringBuilder fileName, ref uint size);

    internal static string ProcessExecutable(uint processId)
    {
        const uint QueryLimitedInformation = 0x1000;
        using SafeProcessHandle process = OpenProcess(QueryLimitedInformation, false, processId);
        if (process.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        StringBuilder fileName = new(32768);
        uint size = (uint)fileName.Capacity;
        if (!QueryFullProcessImageName(process, 0, fileName, ref size))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return fileName.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; public readonly Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMessage { public IntPtr Window; public uint Id; public UIntPtr WParam; public IntPtr LParam; public uint Time; public Point Point; public uint Private; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct GuiThreadInfo
    {
        public uint Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretBounds;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct MouseInput { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardInput { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)]
    internal struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Input { public uint Type; public InputUnion Data; }
    internal delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] internal static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] internal static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out Rect rectangle, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowText(IntPtr window, StringBuilder text, int maxLength);
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ClientToScreen(IntPtr window, ref Point point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] internal static extern IntPtr SetActiveWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] internal static extern bool DestroyWindow(IntPtr window);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] internal static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    private static uint SendAutomation(Input[] inputs)
    {
        foreach (ref var input in inputs.AsSpan())
        {
            if (input.Type == 1) input.Data.Keyboard.Extra = InputOrigin.Automation;
            else
            {
                ref var mouse = ref input.Data.Mouse;
                mouse.Extra = InputOrigin.Mouse(InputOrigin.Automation, mouse.Flags, mouse.X, mouse.Y);
            }
        }
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
    }

    public static void Send(params Input[] inputs)
    {
        if (SendAutomation(inputs) != inputs.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "输入未全部插入；可能被权限或桌面状态阻止。请重新观察，勿自动重试。");
    }

    internal static void SendTracked(Input[] inputs, DispatchEvidence evidence)
    {
        evidence.Begin();
        uint accepted = SendAutomation(inputs);
        int error = Marshal.GetLastWin32Error();
        evidence.Acknowledge(accepted);
        if (accepted != inputs.Length)
            throw new Win32Exception(error, $"SendInput accepted {accepted}/{inputs.Length} events. Observe before retrying.");
    }

    private static Input[] _unreleased = [];
    public static bool InputReleased => _unreleased.Length == 0;
    public static void Release(params Input[] inputs)
    {
        uint sent = SendAutomation(inputs);
        if (sent < inputs.Length) _unreleased = _unreleased.Concat(inputs.Skip((int)sent)).ToArray();
    }
    public static bool RetryRelease()
    {
        Input[] pending = _unreleased;
        _unreleased = [];
        if (pending.Length > 0) Release(pending);
        return InputReleased;
    }

    public static Input Mouse(uint flags, uint data = 0) => new() { Data = new() { Mouse = new() { Flags = flags, Data = data } } };
    public static Input Key(ushort key, bool up, bool extended = false) => new() { Type = 1,
        Data = new() { Keyboard = new() { Key = key, Flags = (up ? 2u : 0u) | (extended ? 1u : 0u) } } };
    public static Input ScanKey(ushort scan, bool up, bool extended = false) => new() { Type = 1,
        Data = new() { Keyboard = new() { Scan = scan, Flags = 8u | (up ? 2u : 0u) | (extended ? 1u : 0u) } } };
    public static Input RelativeMove(int dx, int dy) => new() { Data = new() { Mouse = new() { X = dx, Y = dy, Flags = 1 } } };
    public static Input Unicode(char character, bool up) => new() { Type = 1,
        Data = new() { Keyboard = new() { Scan = character, Flags = 4u | (up ? 2u : 0u) } } };

    public static Input Move(int x, int y)
    {
        Rectangle desktop = SystemInformation.VirtualScreen;
        return new() { Data = new() { Mouse = new() { Flags = 0xC001,
            X = (int)Math.Round((x - desktop.Left) * 65535.0 / (desktop.Width - 1)),
            Y = (int)Math.Round((y - desktop.Top) * 65535.0 / (desktop.Height - 1)) } } };
    }
}
