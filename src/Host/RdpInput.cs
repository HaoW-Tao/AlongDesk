using System.Runtime.InteropServices;
using System.Text.Json;

namespace AlongDesk;

// Runs on the Host UI thread, on its existing child-session RDP connection.
internal sealed class RdpInput(Func<object> control, Func<(string Desktop, bool InteractiveDefault)>? desktopState = null) : IViewerInput
{
    private readonly HashSet<(int Scan, bool Extended)> _keys = [];
    private readonly HashSet<int> _buttons = [];
    internal Action<SeatEvent>? Extra { get; init; }
    internal Action<SeatEvent>? Dispatch { get; set; }
    internal Action? GateChanged { get; set; }
    internal bool RelativeMode { get; set; }
    internal void ForgetExtra() => _buttons.RemoveWhere(button => button >= 3 || RelativeMode);
    private uint _x, _y;
    public bool Released => _keys.Count == 0 && _buttons.Count == 0;
    public bool Available
    {
        get
        {
            try { return control() is IRdpInputSink; }
            catch (Exception error) when (error is ExternalException or InvalidComObjectException or InvalidOperationException) { return false; }
        }
    }
    public object Capabilities()
    {
        bool available = Available;
        (string desktop, bool interactive) = desktopState?.Invoke() ?? ("Default", true);
        return new { keyboard = available && interactive, mouse = available && interactive, absoluteMove = available && interactive, verticalWheel = available && interactive,
            relativeMove = false, horizontalWheel = false, sideButtons = false, unicode = false, api = "IMsRdpInputSink",
            extendedMouse = new { sideButtons = true, relativeMove = true, horizontalWheel = true, api = "childSendInput" },
            hostDesktop = desktop, isolatedDesktopBlocked = !interactive,
            verification = !interactive ? "isolated_desktop_blocked" : available ? "query_interface_only" : "unavailable" };
    }
    private static int Button(string? name) => name switch
    { "left" => 0, "right" => 1, "middle" => 2, "x1" => 3, "x2" => 4, _ => throw new ArgumentException("Invalid RDP mouse button.") };
    public object Forward(JsonElement p, bool paused, int width, int height)
    {
        (string desktop, bool interactive) = desktopState?.Invoke() ?? ("Default", true);
        if (!interactive)
            throw new ApiException("host_desktop_isolated",
                $"Host is running on isolated desktop '{desktop}', where IMsRdpInputSink drops events. Restart Host via alongdeskctl host.start.");
        JsonElement events = Validate(p, paused, width, height);
        foreach (var e in events.EnumerateArray())
        {
            string kind = e.GetProperty("kind").GetString()!;
            bool up = e.TryGetProperty("up", out var u) && u.GetBoolean();
            switch (kind)
            {
                case "key": Key(e.GetProperty("scanCode").GetInt32(), e.GetProperty("extended").GetBoolean(), up, e.GetProperty("repeat").GetBoolean()); break;
                case "move":
                    Move(e.GetProperty("x").GetUInt32(), e.GetProperty("y").GetUInt32()); break;
                case "button":
                    _x = e.GetProperty("x").GetUInt32(); _y = e.GetProperty("y").GetUInt32();
                    MouseButton(Button(e.GetProperty("button").GetString()), up); break;
                case "wheel": Wheel(e.GetProperty("delta").GetInt32()); break;
            }
        }
        return new { forwarded = true, transport = "rdp", effectiveTransport = "rdp", sessionRoute = "rdp",
            inputReleased = Released, heldKeys = _keys.Count, heldButtons = _buttons.Count };
    }

    internal static SeatEvent[] SeatBatch(JsonElement p, bool paused, int width, int height) =>
        Validate(p, paused, width, height, true).EnumerateArray().Select(e =>
        {
            bool up = e.TryGetProperty("up", out var u) && u.GetBoolean();
            return e.GetProperty("kind").GetString() switch
            {
                "key" => new SeatEvent(SeatCommand.Key, e.GetProperty("scanCode").GetInt32(),
                    (e.GetProperty("extended").GetBoolean() ? 1 : 0) | (up ? 2 : 0)),
                "move" => new SeatEvent(SeatCommand.Move, e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32()),
                "button" => new SeatEvent(SeatCommand.Button, FullTransport.Button(Button(e.GetProperty("button").GetString()), up),
                    X: e.GetProperty("x").GetInt32(), Y: e.GetProperty("y").GetInt32()),
                "relative" => new SeatEvent(SeatCommand.Relative, e.GetProperty("dx").GetInt32(), e.GetProperty("dy").GetInt32()),
                _ => new SeatEvent(SeatCommand.Wheel, e.GetProperty("delta").GetInt32(), e.Flag("horizontal") ? 1 : 0)
            };
        }).ToArray();

    private static JsonElement Validate(JsonElement p, bool paused, int width, int height, bool seat = false)
    {
        JsonElement events = p.GetProperty("events");
        if (events.ValueKind != JsonValueKind.Array || events.GetArrayLength() is < 1 or > 20)
            throw new ArgumentException("events must contain 1..20 items.");
        // Validate the complete batch before forwarding its first event.
        foreach (var e in events.EnumerateArray())
        {
            string? kind = e.GetProperty("kind").GetString();
            bool up = e.TryGetProperty("up", out var u) && u.GetBoolean();
            if (paused && (!up || kind is not ("key" or "button"))) throw new ApiException("worker_paused", "Only releases are accepted while paused.");
            if (kind == "key")
            {
                int scan = e.GetProperty("scanCode").GetInt32();
                if (scan is < 1 or > 127) throw new ArgumentException("scanCode must be 1..127.");
                e.GetProperty("extended").GetBoolean(); e.GetProperty("repeat").GetBoolean();
            }
            else if (kind is "move" or "button")
            {
                int x = e.GetProperty("x").GetInt32(), y = e.GetProperty("y").GetInt32();
                if (x < 0 || x >= width || y < 0 || y >= height) throw new ArgumentException("RDP point is outside the child display.");
                if (kind == "button" && Button(e.GetProperty("button").GetString()) >= 3 && !seat)
                    throw new ArgumentException("Side buttons require child input.");
            }
            else if (kind == "relative" && seat)
            {
                e.GetProperty("dx").GetInt32();
                e.GetProperty("dy").GetInt32();
            }
            else if (kind == "wheel")
            {
                if (e.Flag("horizontal") && !seat) throw new ArgumentException("Horizontal wheel requires child input.");
                int delta = e.GetProperty("delta").GetInt32();
                if (delta is < -1200 or > 1200 || delta == 0) throw new ArgumentException("Invalid RDP wheel delta.");
            }
            else throw new ArgumentException("Unknown RDP input kind.");
        }
        return events;
    }
    private void Run(SeatEvent input, Action<IRdpInputSink> action)
    {
        try
        {
            var sink = (IRdpInputSink)control();
            Dispatch?.Invoke(input);
            action(sink);
        }
        catch (Exception error) when (error is ExternalException or InvalidComObjectException or InvalidCastException or InvalidOperationException)
        { throw new ApiException("rdp_input_failed", $"RDP input failed (0x{error.HResult:X8})."); }
    }
    public void Move(uint x, uint y)
    {
        _x = x;
        _y = y;
        Run(new(SeatCommand.Move, (int)x, (int)y), sink => sink.SendMouseMoveEvent(x, y));
    }
    public void HorizontalWheel(int delta) => Extra!(new(SeatCommand.Wheel, delta, 1));
    public void Relative(int dx, int dy) => Extra!(new(SeatCommand.Relative, dx, dy));
    public void Wheel(int delta)
    {
        if (RelativeMode) Extra!(new(SeatCommand.Wheel, delta));
        else Run(new(SeatCommand.Wheel, delta), sink => sink.SendMouseWheelEvent(unchecked((ushort)delta)));
    }
    public void Key(int scan, bool extended, bool up, bool repeat)
    {
        if (up && !_keys.Contains((scan, extended))) return;
        bool wasHeld = _keys.Contains((scan, extended));
        if (!up) _keys.Add((scan, extended));
        Run(new(SeatCommand.Key, scan, (extended ? 1 : 0) | (up ? 2 : 0)),
            sink => sink.SendKeyboardEvent(0, (ushort)scan, up, !up && (repeat || wasHeld), extended));
        if (up) _keys.Remove((scan, extended));
    }
    public void MouseButton(int button, bool up)
    {
        if (up && !_buttons.Contains(button)) return;
        if (!up) _buttons.Add(button);
        if (button >= 3 || RelativeMode) Extra!(new(SeatCommand.Button, FullTransport.Button(button, up)));
        else Run(new(SeatCommand.Button, FullTransport.Button(button, up)), sink => sink.SendMouseButtonEvent(button, !up, _x, _y));
        if (up) _buttons.Remove(button);
    }
    public bool ReleaseAll()
    {
        foreach (int button in _buttons.Reverse().ToArray()) { try { MouseButton(button, true); } catch (ApiException) { } }
        foreach (var key in _keys.Reverse().ToArray()) { try { Key(key.Scan, key.Extended, true, false); } catch (ApiException) { } }
        return Released;
    }
}
