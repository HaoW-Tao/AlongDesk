using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

// This window, both low-level hooks and the raw mouse sink live exclusively
// on the recording process's child desktop. The Host receives no key stream.
internal sealed partial class RecordingInput : NativeWindow, IDisposable
{
    internal static Guid Ticket { get; set; }
    private readonly nint target;
    private readonly uint session, targetPid;
    private readonly int sourceWidth, sourceHeight, videoWidth, videoHeight;
    private readonly Action<long, Dictionary<string, object>> emit;
    private readonly Thread thread;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool? focused;
    private RecordingDispatchMap dispatch = null!;
    private RecordingMotion motion = null!;
    private Exception? failure;

    internal RecordingInput(nint hwnd, int sourceWidth, int sourceHeight, int videoWidth, int videoHeight,
        Action<long, Dictionary<string, object>> emit)
    {
        target = hwnd;
        if (target != 0) GetWindowThreadProcessId(target, out targetPid);
        this.sourceWidth = sourceWidth;
        this.sourceHeight = sourceHeight;
        this.videoWidth = videoWidth;
        this.videoHeight = videoHeight;
        this.emit = emit;
        using var self = Process.GetCurrentProcess();
        session = (uint)self.SessionId;
        thread = new(Pump) { IsBackground = true, Name = "Recording input" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    private static long Now() => (long)((Int128)Stopwatch.GetTimestamp() * 1_000_000_000 / Stopwatch.Frequency);

    private void Pump()
    {
        try
        {
            if (session == 0 || session == FullTransport.WTSGetActiveConsoleSessionId())
                throw new ApiException("wrong_session", "Recording requires a companion session.");
            using var map = RecordingDispatchMap.Open(Ticket);
            dispatch = map;
            using var relative = new RecordingMotion();
            motion = relative;
            CreateHandle(new CreateParams { Parent = -3, Caption = "AlongDesk recording" });
            Hook keyboard = OnKeyboard, mouse = OnMouse;
            Foreground change = (_, _, _, _, _, _, _) => UpdateFocus(Now());
            nint keys = 0, pointer = 0, foreground = 0;
            try
            {
                if (!RegisterMouse(Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
                nint module = GetModuleHandle(null);
                keys = SetWindowsHookEx(13, keyboard, module, 0);
                if (keys == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                pointer = SetWindowsHookEx(14, mouse, module, 0);
                if (pointer == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (target != 0)
                {
                    foreground = SetWinEventHook(3, 3, 0, change, 0, 0, 0);
                    if (foreground == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                UpdateFocus(Now());
                ready.SetResult();
                Application.Run();
            }
            finally
            {
                if (foreground != 0) UnhookWinEvent(foreground);
                if (pointer != 0) UnhookWindowsHookEx(pointer);
                if (keys != 0) UnhookWindowsHookEx(keys);
                RegisterMouse(0);
                DestroyHandle();
                GC.KeepAlive(change);
                GC.KeepAlive(mouse);
                GC.KeepAlive(keyboard);
            }
        }
        catch (Exception error)
        {
            if (!ready.TrySetException(error)) failure = error;
        }
    }

    private bool InScope()
    {
        if (target == 0) return true;
        nint window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint pid);
        if (window == 0 || pid != targetPid) return false;
        for (; window != 0; window = GetWindow(window, 4)) // GW_OWNER
            if (window == target) return true;
        return false;
    }

    private bool UpdateFocus(long now)
    {
        if (session == FullTransport.WTSGetActiveConsoleSessionId()) return false;
        bool active = InScope();
        if (active != focused)
        {
            focused = active;
            Emit(now, active ? "focus" : "blur", "session", []);
        }
        return active;
    }

    private void Emit(long now, string action, string source, Dictionary<string, object> data, NativeDesktop.Point? point = null)
    {
        data["action"] = action;
        data["source"] = source;
        if (action != "blur")
        {
            if (!point.HasValue && GetCursorPos(out var pos)) point = pos;
            if (point is { } cursor)
            {
                Rect bounds = default;
                if (target != 0 && DwmGetWindowAttribute(target, 9, out bounds, Marshal.SizeOf<Rect>()) < 0)
                    GetWindowRect(target, out bounds);
                int x = cursor.X - bounds.Left, y = cursor.Y - bounds.Top;
                data["x"] = (int)Math.Floor((double)x * videoWidth / sourceWidth);
                data["y"] = (int)Math.Floor((double)y * videoHeight / sourceHeight);
                data["screen_x"] = cursor.X;
                data["screen_y"] = cursor.Y;
                data["inside"] = x >= 0 && y >= 0 && x < sourceWidth && y < sourceHeight;
            }
        }
        emit(now, data);
    }

    private string Source(nuint extra, bool injected, SeatCommand kind, int a, int b) => (uint)extra switch
    {
        InputOrigin.Automation => "automation",
        InputOrigin.Manual => "manual",
        _ => injected ? "session" : dispatch.Match(kind, a, b)
    };

    private nint OnKeyboard(int code, nint msg, nint data)
    {
        long now = Now();
        if (code == 0 && UpdateFocus(now))
        {
            var e = Marshal.PtrToStructure<Keyboard>(data);
            bool up = (e.Flags & 128) != 0;
            string source = Source(e.Extra, (e.Flags & 16) != 0, SeatCommand.Key, e.Scan, (e.Flags & 1) | (up ? 2 : 0));
            string key = e.Key switch
            {
                >= 48 and <= 57 => ((char)e.Key).ToString(),
                13 when (e.Flags & 1) != 0 => "NumEnter",
                231 => $"U+{e.Scan:X4}",
                _ => ((Keys)e.Key).ToString()
            };
            Emit(now, "key", source, new() { ["key"] = key, ["vk"] = e.Key, ["scan"] = e.Scan,
                ["flags"] = e.Flags, ["pressed"] = !up });
        }
        return CallNextHookEx(0, code, msg, data);
    }

    private static readonly string[] Buttons = ["left", "right", "middle", "x1", "x2"];

    private nint OnMouse(int code, nint msg, nint data)
    {
        long now = Now();
        if (code == 0 && UpdateFocus(now))
        {
            var e = Marshal.PtrToStructure<Mouse>(data);
            bool injected = (e.Flags & 1) != 0;
            int detail = (short)(e.Data >> 16);
            if (msg == 0x200)
            {
                if (motion.Take((uint)e.Extra) is { } delta)
                    Emit(now, "move", delta.Source, new() { ["dx"] = delta.X, ["dy"] = delta.Y }, e.Point);
                else Emit(now, "absolute", Source(e.Extra, injected, SeatCommand.Move, e.Point.X, e.Point.Y), [], e.Point);
            }
            else if (msg is 0x20A or 0x20E)
            {
                bool horizontal = msg == 0x20E;
                string source = Source(e.Extra, injected, SeatCommand.Wheel, detail, horizontal ? 1 : 0);
                Emit(now, "scroll", source, new() { ["axis"] = horizontal ? "horizontal" : "vertical", ["delta"] = detail }, e.Point);
            }
            else
            {
                int button = msg switch { 0x201 or 0x202 => 0, 0x204 or 0x205 => 1, 0x207 or 0x208 => 2,
                    0x20B or 0x20C when detail is 1 or 2 => detail + 2, _ => -1 };
                if (button >= 0)
                {
                    bool up = msg is 0x202 or 0x205 or 0x208 or 0x20C;
                    string source = Source(e.Extra, injected, SeatCommand.Button, FullTransport.Button(button, up), 0);
                    Emit(now, "click", source, new() { ["button"] = Buttons[button], ["pressed"] = !up }, e.Point);
                }
            }
        }
        return CallNextHookEx(0, code, msg, data);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == StopMessage) { Application.ExitThread(); return; }
        if (m.Msg == 0xFF) // WM_INPUT
        {
            long now = Now();
            uint size = 48;
            uint bytes = GetRawInputData(m.LParam, 0x10000003, out var raw, ref size, 24);
            // Tagged relative SendInput is already in the low-level stream.
            if (bytes == 48 && raw.Type == 0 && (raw.Flags & 1) == 0 && (raw.X != 0 || raw.Y != 0) &&
                !RecordingMotion.Tagged(raw.Extra) && raw.Extra is not (InputOrigin.Automation or InputOrigin.Manual) && UpdateFocus(now))
                Emit(now, "move", dispatch.NativeViewer ? "manual" : "session", new() { ["dx"] = raw.X, ["dy"] = raw.Y });
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Handle != 0) PostMessage(Handle, StopMessage, 0, 0);
        thread.Join();
        if (failure is not null) throw failure;
    }
}
