using System.IO.MemoryMappedFiles;
using System.Text.Json;
using AlongDesk;
using static AlongDesk.NativeDesktop;

internal static class InputSmoke
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static async Task RunAsync()
    {
        List<(Input Event, string Transport, bool Repeat)> recorded = [];
        bool failUp = false;
        InputSession inputs = new((events, transport, repeat, cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (failUp && events.Any(e => e.Type == 1 && (e.Data.Keyboard.Flags & 2) != 0)) throw new IOException("fixture release failure");
            recorded.AddRange(events.Select(e => (e, transport, repeat)));
            return Task.CompletedTask;
        });
        InputKey shift = new(160, 0x2A, false, true), a = new(65, 0x1E, false, true);
        await inputs.KeyDownAsync(shift, "sendInput", false, default);
        Check(!inputs.Released && inputs.OwnsVirtualKey(16) && inputs.OwnsVirtualKey(160), "Held modifier ownership");
        await inputs.KeyDownAsync(a, "rdp", false, default);
        await inputs.KeyDownAsync(a, "rdp", true, default);
        Check(recorded[^1].Repeat && recorded[^1].Transport == "rdp", "Explicit repeat uses held transport");
        await inputs.UpAsync(a.Id);
        Check(inputs.Owns(shift.Id) && !inputs.Owns(a.Id), "Convenience key release must preserve Shift");
        int before = recorded.Count;
        Check(!await inputs.UpAsync("mouse:right") && recorded.Count == before, "Unknown up must not emit input");
        await inputs.MouseDownAsync("left", "sendInput", default);
        Check(inputs.OwnsVirtualKey(1), "Mouse ownership across calls");
        failUp = true;
        Check(!await inputs.ReleaseAllAsync() && inputs.ReleaseFailed && inputs.Owns(shift.Id), "Failed release remains tracked");
        Check(!inputs.OwnsVirtualKey(1), "Release failure must not skip the other held inputs");
        failUp = false;
        Check(await inputs.ReleaseAllAsync() && !inputs.ReleaseFailed && inputs.Released, "Pause retries pending release");
        await inputs.KeyDownAsync(a, "rdp", false, default);
        try { await inputs.KeyDownAsync(a, "sendInput", true, default); throw new Exception("transport changed while held"); }
        catch (ApiException error) { Check(error.Code == "input_transport_conflict", "Transport conflict code"); }
        await inputs.ReleaseAllAsync();
        Check(recorded[^1].Transport == "rdp" && (recorded[^1].Event.Data.Keyboard.Flags & 2) != 0, "Release follows original transport");
        await inputs.KeyDownAsync(a with { ScanMode = false }, "rdp", false, default);
        string originalId = inputs.KeyIdForRelease(a with { ScanCode = 0x10 }, raw: false);
        Check(originalId == a.Id, "Named key release keeps the scan code from before a layout change");
        await inputs.UpAsync(originalId);
        Check(recorded[^1].Event.Data.Keyboard.Scan == a.ScanCode &&
            (recorded[^1].Event.Data.Keyboard.Flags & 8) != 0, "RDP virtual-key request stores its original scan-code up event");
        using CancellationTokenSource cancelled = new(); cancelled.Cancel();
        try { await inputs.KeyDownAsync(a, "sendInput", false, cancelled.Token); throw new Exception("cancelled down accepted"); }
        catch (OperationCanceledException) { Check(inputs.Released, "Cancellation before dispatch must not acquire input"); }
        JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
        InputKey left = InputSession.Resolve(Json(new { key = "CONTROL_L", mode = "scanCode" }));
        InputKey right = InputSession.Resolve(Json(new { key = "CONTROL_R", mode = "scanCode" }));
        Check(left.ScanCode == right.ScanCode && !left.Extended && right.Extended && left.Id != right.Id, "Left/right control scan codes");
        Check(InputSession.Resolve(Json(new { key = "KP_ENTER" })).Extended, "Keypad Enter");
        Check(InputSession.Resolve(Json(new { key = "SHIFT" })).Id == InputSession.Resolve(Json(new { key = "SHIFT_L" })).Id, "Modifier alias has same physical identity");
        Check((ScanKey(0x1E, false).Data.Keyboard.Flags & 8) != 0 && ScanKey(0x1E, false).Data.Keyboard.Key == 0, "Scan events use KEYEVENTF_SCANCODE and zero virtual key");
        Check(RelativeMove(-3, 4).Data.Mouse.Flags == 1, "Relative move is not normalized absolute input");
        RecordingRdp sink = new();
        RdpInput rdp = new(() => sink);
        rdp.Forward(Json(new { events = new object[] { new { kind = "move", x = 100, y = 80 },
            new { kind = "button", button = "left", up = false, x = 100, y = 80 },
            new { kind = "key", scanCode = 0x1D, extended = true, up = false, repeat = false } } }), false, 1920, 1080);
        Check(!rdp.Released && sink.Events.SequenceEqual(["move:100:80", "button:0:True:100:80", "key:0:29:False:False:True"]), "RDP event kinds, physical code type, button mapping and remote pixels");
        Check(rdp.ReleaseAll() && sink.Events[^2] == "button:0:False:100:80" && sink.Events[^1] == "key:0:29:True:False:True", "Host releases original RDP input on owner exit without marking key-up as a repeat");
        int beforeInvalid = sink.Events.Count;
        try
        {
            rdp.Forward(Json(new { events = new object[] { new { kind = "move", x = 100, y = 80 }, new { kind = "move", x = -1, y = 80 } } }), false, 1920, 1080);
            throw new Exception("Invalid batch accepted");
        }
        catch (ArgumentException) { Check(sink.Events.Count == beforeInvalid, "Validate whole RDP batch before dispatch"); }
        try { rdp.Forward(Json(new { events = new[] { new { kind = "key", scanCode = 30, extended = false, up = false, repeat = false } } }), true, 1920, 1080); throw new Exception("Paused input accepted"); }
        catch (ApiException error) { Check(error.Code == "worker_paused", "Paused RDP gate"); }
        RecordingSources();
    }

    private static void RecordingSources()
    {
        using var memory = MemoryMappedFile.CreateNew(null, RecordingDispatchMap.Size);
        using var host = new RecordingDispatchMap(memory.CreateViewAccessor());
        using var child = new RecordingDispatchMap(memory.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read));
        var sink = new RecordingRdp();
        var worker = new RdpInput(() => sink) { Dispatch = e => host.Publish(e, false) };
        var manual = new RdpInput(() => sink) { Dispatch = e => host.Publish(e, true) };
        worker.Move(10, 20);
        worker.Move(11, 22);
        worker.Key(0x1D, true, false, false);
        worker.ReleaseAll();
        manual.MouseButton(0, false);
        manual.ReleaseAll();
        Check(child.Match(SeatCommand.Move, 11, 22) == "automation" &&
            child.Match(SeatCommand.Key, 0x1D, 1) == "automation" && child.Match(SeatCommand.Key, 0x1D, 3) == "automation",
            "RDP coalesced moves, extended key and automatic release");
        Check(child.Match(SeatCommand.Button, 2, 0) == "manual" && child.Match(SeatCommand.Button, 4, 0) == "manual" &&
            child.Match(SeatCommand.Button, 4, 0) == "session", "RDP takeover and single-use dispatch");
        manual.Wheel(120);
        Check(sink.Events[^1] == "wheel:120" && child.Match(SeatCommand.Wheel, 120, 0) == "manual" &&
            child.Match(SeatCommand.Wheel, 120, 0) == "session", "RDP viewer wheel dispatch and source");
        host.NativeViewer = true;
        Check(child.Match(SeatCommand.Wheel, 120, 0) == "manual", "Native RDP viewer gate");
        using var motion = new RecordingMotion();
        List<SessionInput.Native> wire = [];
        var seat = new SeatInputs(e => { wire.Add(e); return true; }, 1920, 1080);
        seat.Manual.Relative(-8, 3);
        seat.Execute(1, [new(SeatCommand.Key, 0x1E), new(SeatCommand.Relative, 2, -5)]);
        seat.Close();
        Check(motion.Take((uint)wire[0].mouseExtra) == ("manual", -8, 3) && wire[1].keyExtra == InputOrigin.Automation &&
            motion.Take((uint)wire[2].mouseExtra) == ("automation", 2, -5) && wire[3].keyExtra == InputOrigin.Automation,
            "Seat owner tags, signed relative motion and release");
        foreach (var (x, y) in new[] { (4, 3), (-8192, 8192), (0, 0), (int.MinValue, int.MaxValue) })
        {
            uint ticket = (uint)InputOrigin.Mouse(InputOrigin.Automation, 1, x, y);
            Check(motion.Take(ticket) == ("automation", x, y) && motion.Take(ticket) == null,
                "A single DWORD identifies each pair of original relative deltas once");
        }
    }
    private sealed class RecordingRdp : IRdpInputSink
    {
        public readonly List<string> Events = [];
        public void SendMouseButtonEvent(int buttonType, bool down, uint x, uint y) => Events.Add($"button:{buttonType}:{down}:{x}:{y}");
        public void SendMouseMoveEvent(uint x, uint y) => Events.Add($"move:{x}:{y}");
        public void SendMouseWheelEvent(ushort rotation) => Events.Add($"wheel:{rotation}");
        public void SendKeyboardEvent(int codeType, ushort keyCode, bool up, bool repeat, bool extended) => Events.Add($"key:{codeType}:{keyCode}:{up}:{repeat}:{extended}");
    }
}
