using System.Diagnostics;
using System.Text.Json;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

internal sealed partial class DesktopActions
{
    internal Guid? SessionGeneration { get; init; }
    internal string SessionRoute { get; init; } = "rdp";
    private static readonly string[] Buttons = ["left", "right", "middle", "x1", "x2"];
    private SeatReceipt? _receipt;
    private bool _seatUnconfirmed, _extendedMouse;
    private bool SeatReleased => !_seatUnconfirmed && _receipt?.InputReleased != false;
    private InputSession? _inputs;
    private InputSession Inputs => _inputs ??= options.ManagedComputer
        ? new(SendInputAsync, SendCleanupAsync, CheckManagedInput, () => _dispatch)
        : new(SendInputAsync);
    public bool InputReleased => Inputs.Released && NativeDesktop.InputReleased && SeatReleased;
    public bool InputReleaseFailed => Inputs.ReleaseFailed || !NativeDesktop.InputReleased || _seatUnconfirmed;
    public object InputStatus => Inputs.Snapshot();
    public async Task<bool> ReleaseInputAsync()
    {
        bool released = await Inputs.ReleaseAllAsync();
        if (SessionRoute == "full" && !SeatReleased)
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(3));
            try
            {
                var result = await _host.CallAsync("input.forward", new { channel = options.Channel,
                    instanceId = options.InstanceId, sessionId = options.SessionId, SessionGeneration, releaseAll = true }, limit.Token);
                Confirm(result, 0);
            }
            catch (Exception) { _seatUnconfirmed = true; }
        }
        return NativeDesktop.RetryRelease() && released && SeatReleased;
    }

    private (int X, int Y)? _rdpMouse;
    private bool _keyboardNeedsSelection = true;
    private Task SendInputAsync(Input[] events, string transport, bool repeat, CancellationToken cancellation) =>
        SendInputCoreAsync(events, transport, repeat, cancellation, _dispatch);
    private Task SendCleanupAsync(Input[] events, string transport, bool repeat, CancellationToken cancellation) =>
        SendInputCoreAsync(events, transport, repeat, cancellation, null);

    private async Task SendInputCoreAsync(Input[] events, string transport, bool repeat, CancellationToken cancellation,
        DispatchEvidence? dispatch)
    {
        cancellation.ThrowIfCancellationRequested();
        // On RDP the registered Worker is already in the child session. Leave the
        // three COM buttons alone and inject only unsupported mouse events locally.
        bool extended = SessionRoute == "rdp" && events.Length == 1 && events[0].Type == 0 &&
            events[0].Data.Mouse.Flags is 1 or 128 or 256 or 4096;
        _extendedMouse |= extended;
        if (transport == "sendInput" || extended)
        {
            if (dispatch is null) Send(events);
            else SendTracked(events, dispatch);
            if (events.Any(e => e.Type == 0)) _rdpMouse = null;
            return;
        }
        IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        List<object> forwarded = [];
        foreach (Input e in events)
        {
            if (e.Type == 1)
            {
                var key = e.Data.Keyboard;
                if ((key.Flags & 4) != 0) throw new ApiException("input_transport_unsupported", "Unicode text uses sendInput; RDP keyboard input uses scan codes.");
                uint scan = (key.Flags & 8) != 0 ? key.Scan : MapVirtualKeyEx(key.Key, 4, layout) & 255;
                if (scan is < 1 or > 127) throw new ArgumentException("Key cannot be encoded as an RDP set-1 scan code.");
                forwarded.Add(new { kind = "key", scanCode = (int)scan, extended = (key.Flags & 1) != 0, up = (key.Flags & 2) != 0, repeat });
                continue;
            }
            var mouse = e.Data.Mouse;
            if ((mouse.Flags & 1) != 0)
            {
                if ((mouse.Flags & 0x8000) == 0)
                {
                    forwarded.Add(new { kind = "relative", dx = mouse.X, dy = mouse.Y });
                    _rdpMouse = null;
                    continue;
                }
                Rectangle desktop = SystemInformation.VirtualScreen;
                _rdpMouse = ((int)Math.Round(mouse.X * (desktop.Width - 1) / 65535.0),
                    (int)Math.Round(mouse.Y * (desktop.Height - 1) / 65535.0));
                forwarded.Add(new { kind = "move", x = _rdpMouse.Value.X, y = _rdpMouse.Value.Y });
            }
            if ((mouse.Flags & 0x1800) != 0) forwarded.Add(new { kind = "wheel", delta = unchecked((int)mouse.Data), horizontal = (mouse.Flags & 4096) != 0 });
            foreach (string name in Buttons)
            {
                var button = InputSession.Button(name);
                if ((mouse.Flags & (button.Down | button.Up)) == 0 || button.Data != mouse.Data) continue;
                if (_rdpMouse is null)
                {
                    if (!GetCursorPos(out var cursor)) throw new ApiException("input_unavailable", "Cannot read child cursor position.");
                    Rectangle desktop = SystemInformation.VirtualScreen;
                    _rdpMouse = (cursor.X - desktop.Left, cursor.Y - desktop.Top);
                }
                forwarded.Add(new { kind = "button", button = name, up = (mouse.Flags & button.Up) != 0,
                    x = _rdpMouse.Value.X, y = _rdpMouse.Value.Y });
            }
        }
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        dispatch?.Begin();
        _seatUnconfirmed = SessionRoute == "full";
        var result = await _host.CallAsync("input.forward", new { channel = options.Channel, instanceId = options.InstanceId,
            sessionId = options.SessionId, SessionGeneration, events = forwarded }, limit.Token);
        if (SessionRoute == "full") Confirm(result, forwarded.Count, dispatch);
        else dispatch?.Acknowledge();
    }

    private void Confirm(JsonElement result, int count, DispatchEvidence? dispatch = null)
    {
        var receipt = result.GetProperty("receipt").Deserialize<SeatReceipt>(Protocol.Json);
        if (receipt == null || receipt.Sequence <= (_receipt?.Sequence ?? 0))
            throw new ApiException("input_release_unconfirmed", "Missing or stale Seat receipt.");
        dispatch?.Acknowledge(checked((uint)receipt.Executed));
        _receipt = receipt;
        _seatUnconfirmed = false;
        if (receipt.ErrorCode != null || receipt.Executed != count)
            throw new ApiException(receipt.ErrorCode ?? "input_failed",
                $"Full batch {receipt.Sequence}: {receipt.Executed}/{count} events executed, inputReleased={receipt.InputReleased}.");
    }

    private static int Number(JsonElement p, string name, int fallback, int min, int max)
    {
        int value = p.TryGetProperty(name, out var field) ? field.GetInt32() : fallback;
        if (value < min || value > max) throw new ArgumentException($"{name} must be {min}..{max}.");
        return value;
    }
    private object InputResult(string transport, JsonElement? keyboard = null) =>
        options.ManagedComputer && _keyboardAction && _receiver.Summary() is { } receiver
            ? new { inserted = true, transport, sessionRoute = SessionRoute,
                effectiveTransport = SessionRoute == "full" || _extendedMouse ? "sendInput" : transport,
                receipt = transport == "rdp" ? _receipt : null, inputReleased = InputReleased, input = InputStatus, keyboard, receiver, applicationResult = "observe_again" }
            : new { inserted = true, transport, sessionRoute = SessionRoute,
                effectiveTransport = SessionRoute == "full" || _extendedMouse ? "sendInput" : transport,
                receipt = transport == "rdp" ? _receipt : null, inputReleased = InputReleased, input = InputStatus, keyboard, applicationResult = "observe_again" };

    private async Task<JsonElement> PrepareRdpKeyboardAsync(JsonElement p, WindowRef targetWindow, bool verifyCapture, CancellationToken cancellation)
    {
        IntPtr targetHandle = targetWindow.Handle != IntPtr.Zero ? targetWindow.Handle : GetForegroundWindow();
        if (targetHandle == IntPtr.Zero)
            throw new ApiException("focus_not_acquired", "No foreground window in child desktop for RDP keyboard input.")
                { Details = FocusDetails(targetWindow, "keyboard_prepare", false) };
        using CancellationTokenSource prepare = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        prepare.CancelAfter(TimeSpan.FromSeconds(3));
        JsonElement keyboard = await _host.CallAsync("input.forward", new { channel = options.Channel, instanceId = options.InstanceId,
            sessionId = options.SessionId, SessionGeneration, prepareKeyboardFor = targetHandle.ToInt64(),
            refocused = _keyboardNeedsSelection }, prepare.Token);
        // Resolve scan codes only after the child target's layout has settled.
        if (verifyCapture) RequireCapture(p);
        else if (targetWindow.Handle != IntPtr.Zero) CheckForeground(targetWindow);
        if (SessionRoute == "full" && GetForegroundWindow() != targetHandle)
            throw new ApiException("focus_changed", "Full keyboard target changed.");
        _keyboardNeedsSelection = false;
        return keyboard;
    }

    private Task<object> InputAsync(string method, JsonElement p, CancellationToken cancellation) =>
        InputCoreAsync(method, p, cancellation);

    private async Task<object> InputCoreAsync(string method, JsonElement p, CancellationToken cancellation)
    {
        // Releases do not need a screenshot or focus: the target may have closed while a key was held.
        _extendedMouse = false;
        if (method == "input.keyUp")
        {
            InputKey key = InputSession.Resolve(p);
            string id = Inputs.KeyIdForRelease(key, p.TryGetProperty("scanCode", out _));
            var heldTransport = Inputs.TransportFor(id);
            bool released = await Inputs.UpAsync(id, explicitRelease: true);
            if (released) _dispatch?.Complete();
            if (!(p.TryGetProperty("keepCapture", out JsonElement keepUp) && keepUp.GetBoolean())) _capture = null;
            if (options.ManagedComputer && !released) return new { released, inputReleased = InputReleased, input = InputStatus, dispatch = "not_sent" };
            return new { released, transport = heldTransport, sessionRoute = SessionRoute,
                effectiveTransport = SessionRoute == "full" || _extendedMouse ? "sendInput" : heldTransport,
                receipt = heldTransport == "rdp" ? _receipt : null, inputReleased = InputReleased, input = InputStatus };
        }
        if (method == "input.mouseUp")
        {
            string button = OptionalText(p, "button") ?? "left";
            InputSession.Button(button);
            var heldTransport = Inputs.TransportFor("mouse:" + button);
            bool released = await Inputs.UpAsync("mouse:" + button, explicitRelease: true);
            if (released) _dispatch?.Complete();
            if (!(p.TryGetProperty("keepCapture", out JsonElement keepMouseUp) && keepMouseUp.GetBoolean())) _capture = null;
            if (options.ManagedComputer && !released) return new { released, inputReleased = InputReleased, input = InputStatus, dispatch = "not_sent" };
            return new { released, transport = heldTransport, sessionRoute = SessionRoute,
                effectiveTransport = SessionRoute == "full" || _extendedMouse ? "sendInput" : heldTransport,
                receipt = heldTransport == "rdp" ? _receipt : null, inputReleased = InputReleased, input = InputStatus };
        }
        int? holdMs = null;
        if (options.ManagedComputer && method is ("input.keyDown" or "input.mouseDown"))
        {
            holdMs = Number(p, "holdMs", 10000, 1, 120000);
            if (p.TryGetProperty("renew", out JsonElement renew) && renew.GetBoolean())
            {
                string id = method == "input.keyDown" ?
                    Inputs.KeyIdForRelease(InputSession.Resolve(p), p.TryGetProperty("scanCode", out _)) :
                    "mouse:" + (OptionalText(p, "button") ?? "left");
                if (p.TryGetProperty("transport", out var route) && Inputs.TransportFor(id) is string original && original != route.GetString())
                    throw new ApiException("input_transport_conflict", "Renew on the original transport.");
                Inputs.Renew(id, holdMs.Value);
                return new { renewed = true, inserted = false, dispatch = "not_sent", inputReleased = false, input = InputStatus };
            }
        }
        string transport = InputSession.Transport(p, options.DefaultTransport);
        if (method is "input.move" or "input.hover" or "input.scroll")
            foreach (string button in Buttons)
                if (Inputs.TransportFor("mouse:" + button) is { } heldTransport && heldTransport != transport)
                    throw new ApiException("input_transport_conflict", "Continue a held mouse gesture using its original transport.");
        if (transport == "rdp" && method == "input.type")
            throw new ApiException("input_transport_unsupported", "Unicode text requires sendInput.");
        bool hasCapture = p.TryGetProperty("captureId", out JsonElement captureIdField) && captureIdField.ValueKind != JsonValueKind.Null;
        bool keepCapture = p.TryGetProperty("keepCapture", out JsonElement keepField) && keepField.GetBoolean();
        if (!hasCapture && method is not ("input.keyDown" or "input.press" or "input.type"))
            throw new ArgumentException("缺少 captureId。");
        CaptureRef? capture = null;
        WindowRef targetWindow;
        if (hasCapture)
        {
            capture = RequireCapture(p);
            if (options.ManagedComputer) _inputCapture = capture;
            targetWindow = capture.Window;
        }
        else
        {
            targetWindow = RequireSelected();
            if (InputReleased && !options.ManagedComputer) await FocusAsync(targetWindow, cancellation);
            else CheckForeground(targetWindow);
        }
        RequireInputAvailable();
        JsonElement? keyboard = null;
        if (transport == "rdp" && method is ("input.press" or "input.keyDown"))
            keyboard = await PrepareRdpKeyboardAsync(p, targetWindow, hasCapture, cancellation);
        void Check()
        {
            cancellation.ThrowIfCancellationRequested();
            if (targetWindow.Handle != IntPtr.Zero) CheckForeground(targetWindow);
            else if (capture is not null && SystemInformation.VirtualScreen != capture.DesktopBounds)
                throw new ApiException("stale_capture", "Child desktop geometry changed.");
            if (options.ManagedComputer) Inputs.CheckExpiry(_observed!.ExpiryVersion);
        }
        async Task Delay(int milliseconds)
        {
            for (int elapsed = 0; elapsed < milliseconds; elapsed += 25)
            { await Task.Delay(Math.Min(25, milliseconds - elapsed), cancellation); Check(); }
        }
        async Task SendEvents(params Input[] events)
        { Check(); await Inputs.SendAsync(events, transport, cancellation); }
        async Task Down(InputKey key, bool repeat = false)
        {
            Check();
            if (keyboard is { } prepared && prepared.GetProperty("verification").GetString() == "foreground_layout")
            {
                IntPtr layoutTarget = targetWindow.Handle != IntPtr.Zero ? targetWindow.Handle : GetForegroundWindow();
                uint thread = GetWindowThreadProcessId(layoutTarget, out _);
                string layout = $"{unchecked((uint)GetKeyboardLayout(thread).ToInt64()):X8}";
                if (layout != prepared.GetProperty("foregroundLayout").GetString())
                    throw new ApiException("input_method_unconfirmed", "The child target layout changed before key delivery.");
            }
            if (!Inputs.Owns(key.Id) && (GetAsyncKeyState(key.VirtualKey) & 0x8000) != 0)
                throw new ApiException("input_busy", "A key is already held outside this Worker.");
            await Inputs.KeyDownAsync(key, transport, repeat, cancellation, holdMs);
        }

        switch (method)
        {
            case "input.keyDown":
            {
                InputKey key = InputSession.Resolve(p);
                bool repeat = p.TryGetProperty("repeat", out var r) && r.GetBoolean();
                if (!keepCapture) _capture = null;
                await Down(key, repeat);
                break;
            }
            case "input.press":
            {
                InputKey[] keys;
                if (p.TryGetProperty("scanCode", out _)) keys = [InputSession.Resolve(p)];
                else
                {
                    string[] names = Text(p, "key").Split('+', StringSplitOptions.TrimEntries);
                    if (names.Length is < 1 or > 4) throw new ArgumentException("A chord supports 1..4 keys.");
                    keys = names.Select(name => InputSession.Resolve(p, name)).ToArray();
                }
                if (keys.Select(k => k.Id).Distinct().Count() != keys.Length) throw new ArgumentException("Duplicate physical key in chord.");
                int duration = Number(p, "durationMs", 0, 0, 5000);
                int repeats = Number(p, "repeatCount", 1, 1, 100);
                int interval = Number(p, "intervalMs", 50, 1, 5000);
                if ((long)(repeats - 1) * interval + duration > 20000) throw new ArgumentException("Press duration and repeats must fit within 20000 ms.");
                List<string> acquired = [];
                if (!keepCapture) _capture = null;
                try
                {
                    for (int i = 0; i < keys.Length; i++)
                    {
                        InputKey key = keys[i];
                        if (Inputs.Owns(key.Id))
                        {
                            if (Inputs.TransportFor(key.Id) != transport) throw new ApiException("input_transport_conflict", "An inherited key uses a different transport.");
                            // An explicitly held modifier is inherited, never released by this convenience action.
                            if (i == keys.Length - 1) throw new ApiException("input_already_held", "Use keyDown repeat:true to repeat an already held target key.");
                            continue;
                        }
                        acquired.Add(key.Id);
                        await Down(key);
                    }
                    for (int i = 1; i < repeats; i++) { await Delay(interval); await Down(keys[^1], repeat: true); }
                    await Delay(duration);
                }
                finally { foreach (string id in acquired.AsEnumerable().Reverse()) await Inputs.UpAsync(id); }
                if (options.ManagedComputer && targetWindow.Handle == IntPtr.Zero)
                    _receiver.AfterKeyPress(ReadForegroundReceiver());
                break;
            }
            case "input.type":
            {
                // Unicode text has no meaningful modifier/IME semantics. Require explicit release first.
                RequireNoHeldInput();
                string text = Text(p, "text").Replace("\r\n", "\n").Replace('\r', '\n');
                if (options.ManagedComputer && text.Length == 0)
                    return new { inserted = false, inputReleased = InputReleased, input = InputStatus, dispatch = "not_sent" };
                int interval = Number(p, "intervalMs", 0, 0, 1000);
                if (text.Length > 4000 || text.Contains('\0') || (long)text.Length * interval > 20000)
                    throw new ArgumentException("Text is limited to 4000 characters, no NUL, and 20000 ms total interval.");
                if (!keepCapture) _capture = null;
                List<Input> batch = new(interval == 0 ? Math.Min(128, text.Length * 2) : 0);
                async Task FlushBatchAsync()
                {
                    if (batch.Count == 0) return;
                    Input[] events = batch.ToArray();
                    batch.Clear();
                    await SendEvents(events);
                }
                for (int index = 0; index < text.Length; index++)
                {
                    char c = text[index];
                    if (interval == 0 && c is not ('\n' or '\t'))
                    {
                        batch.Add(Unicode(c, false));
                        batch.Add(Unicode(c, true));
                        if (batch.Count >= 128) await FlushBatchAsync();
                        continue;
                    }
                    await FlushBatchAsync();
                    Input down = c == '\n' ? Key(13, false) : c == '\t' ? Key(9, false) : Unicode(c, false);
                    Input up = c == '\n' ? Key(13, true) : c == '\t' ? Key(9, true) : Unicode(c, true);
                    bool completed = false;
                    uint previous = _dispatch?.Accepted ?? 0;
                    try { await SendEvents(down, up); completed = true; }
                    finally { if (!completed && _dispatch?.DefinitelyRejected(previous) != true) Release(up); }
                    if (interval > 0 && index + 1 < text.Length) await Delay(interval);
                }
                await FlushBatchAsync();
                break;
            }
            case "input.mouseDown":
            case "input.click":
            case "input.drag":
            {
                string button = OptionalText(p, "button") ?? "left";
                InputSession.Button(button);
                if (Inputs.Owns("mouse:" + button)) throw new ApiException("input_already_held", "Use move/mouseUp for the button already held by this Worker.");
                var start = PointFor(capture!, p, "x", "y");
                ReceiverWindow? pointerHit = options.ManagedComputer && capture!.Source == "desktop"
                    ? WindowAtPointReceiver(start.X, start.Y) : null;
                if (options.ManagedComputer && capture!.Source == "desktop" && _expectedReceiver is { } ptrExpect &&
                    (pointerHit is null || !DesktopReceiver.MatchesSpec(pointerHit, ptrExpect)))
                    throw new ApiException("precondition_failed", "Pointer target window does not match expect.receiver.");
                int count = method == "input.click" ? Number(p, "count", 1, 1, 12) : 1;
                int interval = Number(p, "intervalMs", 70, 0, 1000);
                int duration = Number(p, "durationMs", method == "input.drag" ? 500 : 0, 0, 5000);
                var path = method == "input.drag" ? PathPoints(capture!, p, "endX", "endY") : [];
                if (!keepCapture) _capture = null;
                for (int i = 0; i < count; i++)
                {
                    if (i == 0 || count <= 2 || transport != "rdp") await SendEvents(Move(start.X, start.Y));
                    else { Check(); PointFor(capture!, p, "x", "y"); }
                    try
                    {
                        if (options.ManagedComputer) PointFor(capture!, p, "x", "y");
                        await Inputs.MouseDownAsync(button, transport, cancellation, holdMs);
                        if (method == "input.drag")
                            await FollowPathAsync(capture!, start, path, duration, transport, cancellation);
                        else await Delay(duration);
                    }
                    finally { if (method != "input.mouseDown") await Inputs.UpAsync("mouse:" + button); }
                    if (i + 1 < count) await Delay(interval);
                }
                if (options.ManagedComputer && capture!.Source == "desktop")
                {
                    ReceiverWindow? targetHit = method == "input.drag" && path.Length > 0
                        ? WindowAtPointReceiver(path[^1].X, path[^1].Y) : pointerHit;
                    _receiver.AfterPointer(targetHit, ReadForegroundReceiver());
                }
                break;
            }
            case "input.move":
            case "input.hover":
            {
                string mode = OptionalText(p, "mode") ?? "absolute";
                int duration = Number(p, "durationMs", method == "input.hover" ? 600 : 0, 0, 5000);
                if (mode == "relative")
                {
                    if (method == "input.hover" || p.TryGetProperty("path", out _)) throw new ArgumentException("Relative move uses dx/dy only.");
                    int dx = Number(p, "dx", 0, -8192, 8192), dy = Number(p, "dy", 0, -8192, 8192);
                    if (!GetCursorPos(out var cursor)) throw new ApiException("input_unavailable", "Cannot read child cursor position.");
                    PointFor(capture!, cursor.X + dx - capture!.ImageBounds.Left, cursor.Y + dy - capture.ImageBounds.Top);
                    if (!keepCapture) _capture = null;
                    int steps = Math.Max(1, duration / 25), lastX = 0, lastY = 0;
                    for (int i = 1; i <= steps; i++)
                    {
                        if (duration > 0) await Delay(duration / steps);
                        int nextX = dx * i / steps, nextY = dy * i / steps;
                        CheckCaptureBounds(capture);
                        await SendEvents(RelativeMove(nextX - lastX, nextY - lastY));
                        lastX = nextX; lastY = nextY;
                    }
                }
                else if (mode == "absolute")
                {
                    var path = PathPoints(capture!, p, "x", "y");
                    if (options.ManagedComputer && capture!.Source == "desktop" && _expectedReceiver is { } moveExpect)
                    {
                        ReceiverWindow? moveHit = WindowAtPointReceiver(path[^1].X, path[^1].Y);
                        if (moveHit is null || !DesktopReceiver.MatchesSpec(moveHit, moveExpect))
                            throw new ApiException("precondition_failed", "Pointer target window does not match expect.receiver.");
                    }
                    if (!GetCursorPos(out var cursor)) throw new ApiException("input_unavailable", "Cannot read child cursor position.");
                    if (!keepCapture) _capture = null;
                    if (method == "input.hover") { await SendEvents(Move(path[^1].X, path[^1].Y)); await Delay(duration); }
                    else await FollowPathAsync(capture!, (cursor.X, cursor.Y), path, duration, transport, cancellation);
                }
                else throw new ArgumentException("mode must be absolute or relative.");
                break;
            }
            case "input.scroll":
            {
                var point = PointFor(capture!, p, "x", "y");
                if (options.ManagedComputer && capture!.Source == "desktop" && _expectedReceiver is { } scrollExpect)
                {
                    ReceiverWindow? scrollHit = WindowAtPointReceiver(point.X, point.Y);
                    if (scrollHit is null || !DesktopReceiver.MatchesSpec(scrollHit, scrollExpect))
                        throw new ApiException("precondition_failed", "Pointer target window does not match expect.receiver.");
                }
                int delta = Number(p, "delta", 0, -1200, 1200);
                if (delta == 0) throw new ArgumentException("delta must not be zero.");
                int count = Number(p, "count", 1, 1, 100), interval = Number(p, "intervalMs", 50, 0, 5000);
                if ((long)(count - 1) * interval > 20000) throw new ArgumentException("Scroll steps must fit within 20000 ms.");
                bool horizontal = p.TryGetProperty("horizontal", out var h) && h.GetBoolean();
                if (!keepCapture) _capture = null;
                await SendEvents(Move(point.X, point.Y));
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) await Delay(interval);
                    PointFor(capture!, p, "x", "y");
                    await SendEvents(Mouse(horizontal ? 0x1000u : 0x800u, unchecked((uint)delta)));
                }
                break;
            }
        }
        _dispatch?.Complete();
        return InputResult(transport, keyboard);
    }

    private (int X, int Y)[] PathPoints(CaptureRef capture, JsonElement p, string x, string y)
    {
        if (!p.TryGetProperty("path", out var path)) return [PointFor(capture, p, x, y)];
        if (path.ValueKind != JsonValueKind.Array || path.GetArrayLength() is < 1 or > 128)
            throw new ArgumentException("path must contain 1..128 image-pixel points.");
        if (p.TryGetProperty(x, out _) || p.TryGetProperty(y, out _)) throw new ArgumentException("Use path or endpoint coordinates, not both.");
        return path.EnumerateArray().Select(point => PointFor(capture, point, "x", "y")).ToArray();
    }

    private async Task FollowPathAsync(CaptureRef capture, (int X, int Y) start, (int X, int Y)[] path,
        int duration, string transport, CancellationToken cancellation)
    {
        Stopwatch clock = Stopwatch.StartNew();
        for (int segment = 0; segment < path.Length; segment++)
        {
            int segmentStart = duration * segment / path.Length, segmentEnd = duration * (segment + 1) / path.Length;
            int steps = Math.Max(1, (segmentEnd - segmentStart) / 25);
            for (int step = 1; step <= steps; step++)
            {
                int due = segmentStart + (segmentEnd - segmentStart) * step / steps;
                if (due > clock.ElapsedMilliseconds) await Task.Delay((int)(due - clock.ElapsedMilliseconds), cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (capture.Source != "desktop") CheckForeground(capture.Window);
                CheckCaptureBounds(capture);
                int x = start.X + (path[segment].X - start.X) * step / steps;
                int y = start.Y + (path[segment].Y - start.Y) * step / steps;
                PointFor(capture, x - capture.ImageBounds.Left, y - capture.ImageBounds.Top);
                await Inputs.SendAsync([Move(x, y)], transport, cancellation);
            }
            start = path[segment];
        }
    }
}
