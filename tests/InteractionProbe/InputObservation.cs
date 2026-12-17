using System.Runtime.InteropServices;

// The lab fixtures record input only while their own form is foreground.
internal sealed class InputObservation : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct KeyboardHook { public uint Key, Scan, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseHook { public Point Point; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Target; }
    [StructLayout(LayoutKind.Sequential)] private struct RawList { public IntPtr Device; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] private struct MessageSource { public uint Device, Origin; }
    private delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, Hook proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? module);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputDeviceList([Out] RawList[]? devices, ref uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll")] private static extern bool GetCurrentInputMessageSource(out MessageSource source);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr handle, uint command, System.Text.StringBuilder? data, ref uint size);
    private readonly List<object> _keys = [], _mouse = [], _messages = [], _raw = [];
    private readonly Hook _keyboardProc, _mouseProc;
    private IntPtr _keyboardHook, _mouseHook;
    private readonly IntPtr _form;
    private readonly Thread _hookThread;
    private readonly ApplicationContext _hookContext = new();
    private int _keyboardHookError, _mouseHookError;
    private readonly List<ObservedWindow> _windows = [];
    private readonly object _devices;
    private readonly bool _rawRegistered;
    private readonly HashSet<long> _deviceHandles = [];
    private int _keyCallbacks, _keyForegroundMismatch;
    private long _messageSequence, _rawSequence;
    public InputObservation(Form form, params Control[] observed)
    {
        _form = form.Handle;
        _keyboardProc = (code, message, data) =>
        {
            Interlocked.Increment(ref _keyCallbacks);
            if (code >= 0 && GetForegroundWindow() != _form) Interlocked.Increment(ref _keyForegroundMismatch);
            if (code >= 0 && GetForegroundWindow() == _form)
            {
                var e = Marshal.PtrToStructure<KeyboardHook>(data);
                Append(_keys, new { message = message.ToInt64(), key = e.Key, scan = e.Scan, flags = e.Flags, injected = (e.Flags & 16) != 0 });
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        };
        _mouseProc = (code, message, data) =>
        {
            if (code >= 0 && GetForegroundWindow() == _form)
            {
                var e = Marshal.PtrToStructure<MouseHook>(data);
                Append(_mouse, new { message = message.ToInt64(), x = e.Point.X, y = e.Point.Y, flags = e.Flags, injected = (e.Flags & 1) != 0 });
            }
            return CallNextHookEx(IntPtr.Zero, code, message, data);
        };
        // UIA, window capture and state serialization can block the fixture UI thread.
        // Keep the low-level hook message pump separate, as required by its timeout.
        using ManualResetEventSlim installed = new();
        _hookThread = new Thread(() =>
        {
            _keyboardHook = SetWindowsHookEx(13, _keyboardProc, GetModuleHandle(null), 0);
            _keyboardHookError = _keyboardHook == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            _mouseHook = SetWindowsHookEx(14, _mouseProc, GetModuleHandle(null), 0);
            _mouseHookError = _mouseHook == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            installed.Set();
            try { Application.Run(_hookContext); }
            finally
            {
                if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
                if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
            }
        }) { IsBackground = true, Name = "Input probe hooks" };
        _hookThread.SetApartmentState(ApartmentState.STA);
        _hookThread.Start();
        installed.Wait();
        _rawRegistered = RegisterRawInputDevices([new() { Page = 1, Usage = 6, Target = _form }, new() { Page = 1, Usage = 2, Target = _form }], 2, (uint)Marshal.SizeOf<RawDevice>());
        uint count = 0; uint size = (uint)Marshal.SizeOf<RawList>();
        uint result = GetRawInputDeviceList(null, ref count, size);
        RawList[] devices = new RawList[count];
        result = result == uint.MaxValue ? result : GetRawInputDeviceList(devices, ref count, size);
        foreach (var device in devices.Take((int)count)) _deviceHandles.Add(device.Device.ToInt64());
        _devices = new { count, error = result == uint.MaxValue, types = devices.Take((int)count).Select(d => d.Type).ToArray(),
            entries = devices.Take((int)count).Select(d => new { handle = d.Device.ToInt64(), type = d.Type, name = DeviceName(d.Device) }).ToArray() };
        _windows.Add(new(form, this));
        foreach (Control control in observed) _windows.Add(new(control, this));
    }
    private static void Append(List<object> target, object value) { lock (target) { if (target.Count == 512) target.RemoveAt(0); target.Add(value); } }
    private static object[] Copy(List<object> target) { lock (target) return target.ToArray(); }
    private static string? DeviceName(IntPtr handle)
    {
        uint count = 0;
        if (GetRawInputDeviceInfo(handle, 0x20000007, null, ref count) == uint.MaxValue || count is 0 or > 4096) return null;
        System.Text.StringBuilder value = new((int)count);
        return GetRawInputDeviceInfo(handle, 0x20000007, value, ref count) == uint.MaxValue ? null : value.ToString();
    }
    public object Snapshot() => new { keyboardHook = _keyboardHook != IntPtr.Zero, mouseHook = _mouseHook != IntPtr.Zero,
        keyboardHookError = _keyboardHookError, mouseHookError = _mouseHookError,
        keyCallbacks = Volatile.Read(ref _keyCallbacks), keyForegroundMismatch = Volatile.Read(ref _keyForegroundMismatch),
        rawRegistered = _rawRegistered, devices = _devices, keyboard = Copy(_keys), mouse = Copy(_mouse),
        messages = Copy(_messages), raw = Copy(_raw) };
    public void Dispose()
    {
        foreach (var window in _windows) window.ReleaseHandle();
        _hookContext.ExitThread();
        if (_hookThread.Join(3000)) _hookContext.Dispose();
    }
    private sealed class ObservedWindow : NativeWindow
    {
        private readonly InputObservation _owner;
        private readonly string _name;
        public ObservedWindow(Control control, InputObservation owner) { _owner = owner; _name = control.Name; AssignHandle(control.Handle); }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg is 0x100 or 0x101 or 0x102 or 0x104 or 0x105 or 0x10D or 0x10E or 0x10F)
            {
                bool available = GetCurrentInputMessageSource(out MessageSource source);
                Append(_owner._messages, new { sequence = ++_owner._messageSequence, control = _name, message = m.Msg, key = m.WParam.ToInt64(), data = m.LParam.ToInt64(),
                    sourceAvailable = available, deviceType = source.Device, origin = source.Origin });
            }
            if (m.Msg == 0xFF)
            {
                uint size = 0; uint header = (uint)(8 + 2 * IntPtr.Size);
                GetRawInputData(m.LParam, 0x10000003, IntPtr.Zero, ref size, header);
                if (size is > 0 and < 4096)
                {
                    IntPtr data = Marshal.AllocHGlobal((int)size);
                    try
                    {
                        if (GetRawInputData(m.LParam, 0x10000003, data, ref size, header) != uint.MaxValue)
                        {
                            int type = Marshal.ReadInt32(data); long device = Marshal.ReadIntPtr(data, 8).ToInt64();
                            Append(_owner._raw, new { sequence = ++_owner._rawSequence, type, bytes = size, device, listed = _owner._deviceHandles.Contains(device),
                                makeCode = type == 1 && size >= header + 16 ? (int?)unchecked((ushort)Marshal.ReadInt16(data, (int)header)) : null,
                                flags = type == 1 && size >= header + 16 ? (int?)unchecked((ushort)Marshal.ReadInt16(data, (int)header + 2)) : null,
                                virtualKey = type == 1 && size >= header + 16 ? (int?)unchecked((ushort)Marshal.ReadInt16(data, (int)header + 6)) : null });
                        }
                    }
                    finally { Marshal.FreeHGlobal(data); }
                }
            }
            base.WndProc(ref m);
        }
    }
}
