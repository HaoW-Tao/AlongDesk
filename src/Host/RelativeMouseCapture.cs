using System.Runtime.InteropServices;

namespace AlongDesk;

internal sealed class RelativeMouseCapture(Action? releaseManual = null)
{
    private IDisposable? lease;
    internal bool Active => lease != null;
    internal static bool Allowed(bool focused, bool interactive, bool frame, bool ghost, bool viewOnly, bool occupied) =>
        focused && interactive && frame && !ghost && !viewOnly && !occupied;

    internal static bool ReleaseMessage(int message, nint parameter) => message switch
    {
        0x0006 => (parameter.ToInt64() & 65535) == 0, // WA_INACTIVE
        0x0005 => parameter == 1,                    // SIZE_MINIMIZED
        0x0018 => parameter == 0,                    // WM_SHOWWINDOW
        0x0002 or 0x001F or 0x02B1 => true,          // destroy, cancel, WTS session change
        0x0100 or 0x0104 => parameter == (int)Keys.Escape,
        _ => false
    };

    internal void Enter(bool allowed, Func<IDisposable> acquire)
    {
        if (!allowed) throw new ApiException("viewer_required", UiText.Choose(
            "请聚焦允许人工操作的 GPU 预览，等待首帧并关闭仅查看和穿透模式。",
            "Focus an interactive GPU preview, wait for its first frame and turn off view-only and ghost modes."));
        lease ??= acquire();
    }

    internal bool ExitIfBlocked(bool allowed)
    {
        if (allowed || lease == null) return false;
        var previous = lease;
        lease = null;
        try { previous.Dispose(); }
        finally { releaseManual?.Invoke(); }
        return true;
    }

    internal void Exit() => ExitIfBlocked(false);

    internal void Delta(int flags, int x, int y, Action<int,int> send)
    {
        if (Active && (flags & 1) == 0 && (x != 0 || y != 0)) send(x, y);
    }

    // AlongDesk ships x64. RAWMOUSE.lLastX/Y follow the 24-byte header at offsets 12 and 16.
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct Raw
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(24)] public ushort Flags;
        [FieldOffset(36)] public int X;
        [FieldOffset(40)] public int Y;
    }
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint handle, uint command, out Raw data, ref uint size, uint header);
    internal void Read(nint handle, Action<int,int> send)
    {
        uint size = 48;
        uint bytes = GetRawInputData(handle, 0x10000003, out var data, ref size, 24);
        if (bytes == uint.MaxValue) throw new ApiException("input_failed", "Raw mouse read failed.");
        if (bytes == 48 && data.Type == 0)
            Delta(data.Flags, data.X, data.Y, send);
    }

    internal sealed class CursorLease : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Device { public ushort Page, Usage; public uint Flags; public nint Target; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
        [DllImport("user32.dll")] private static extern bool GetClipCursor(out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClipCursor(ref Rect rect);
        [DllImport("user32.dll")] private static extern bool ClipCursor(nint none);
        private delegate void DesktopEvent(nint hook, uint code, nint window, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module,
            DesktopEvent callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
        private readonly DesktopEvent switched;
        private readonly nint hook;
        private readonly Point position = Cursor.Position;
        private Rect previous;
        private static bool Register(nint window)
        {
            var mouse = new Device { Page = 1, Usage = 2, Flags = window == 0 ? 1u : 0, Target = window };
            return RegisterRawInputDevices(ref mouse, 1, (uint)Marshal.SizeOf<Device>());
        }

        internal CursorLease(nint window, Rectangle area, Action desktopChanged)
        {
            if (area.Width <= 0 || area.Height <= 0 || !GetClipCursor(out previous) || !Register(window))
                throw new ApiException("input_unavailable", "Cannot register the foreground mouse.");
            int x = area.Left + area.Width / 2, y = area.Top + area.Height / 2;
            var center = new Rect { Left = x, Top = y, Right = x + 1, Bottom = y + 1 };
            // EVENT_SYSTEM_DESKTOPSWITCH also covers desktop changes within one WTS session.
            switched = (_, _, _, _, _, _, _) => desktopChanged();
            hook = SetWinEventHook(0x20, 0x20, 0, switched, 0, 0, 0);
            if (hook == 0 || !ClipCursor(ref center))
            {
                if (hook != 0) UnhookWinEvent(hook);
                Register(0);
                throw new ApiException("input_unavailable", "Cannot capture the cursor.");
            }
            Cursor.Hide();
        }

        public void Dispose()
        {
            ClipCursor(0);
            UnhookWinEvent(hook);
            GC.KeepAlive(switched);
            Register(0);
            Cursor.Show();
            try { Cursor.Position = position; }
            finally
            {
                if (Rectangle.FromLTRB(previous.Left, previous.Top, previous.Right, previous.Bottom) != SystemInformation.VirtualScreen)
                    ClipCursor(ref previous);
            }
        }
    }
}
