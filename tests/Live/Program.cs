using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using AlongDesk;

// Explicit opt-in. This test creates and controls only its allowlisted fixture in an already-ready child session.
if (args.Length is < 1 or > 2 || args[0] != "--run" || args.Length == 2 && args[1] != "--dist")
{ Console.WriteLine("Use --run [--dist] with a ready host and clipboard redirection disabled."); return 2; }
string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
string evidence = Path.Combine(root, ".planning", "features", "live-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
Directory.CreateDirectory(evidence);
uint parent = (uint)Process.GetCurrentProcess().SessionId;
PipeClient host = new(parent);
using CancellationTokenSource limit = new(TimeSpan.FromMinutes(4));
JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
async Task Error(Func<Task> action, string code)
{
    try { await action(); throw new Exception("Expected " + code); }
    catch (ApiException error) { Check(error.Code == code, $"Expected {code}, got {error.Code}: {error.Message}"); }
}
void Save(string file, object value) => File.WriteAllText(Path.Combine(evidence, file), JsonSerializer.Serialize(value, Protocol.Json));
void Pass(string message) { Console.WriteLine("PASS " + message); File.AppendAllText(Path.Combine(evidence, "results.txt"), "PASS " + message + Environment.NewLine); }
Task<JsonElement> Host(string method, object p) => host.CallAsync(method, p, limit.Token);
JsonElement status = await Host("session.status", new { });
Check(status.GetProperty("ready").GetBoolean(), "Host not ready");
Check(status.GetProperty("appliedRedirectClipboard").ValueKind == JsonValueKind.False, "Disable clipboard redirection before this test");
uint child = status.GetProperty("childSessionId").GetUInt32();
Check(child != parent && child != 0, "Wrong child session");
Save("host.json", await Host("host.capabilities", new { }));
string fixture = Path.Combine(root, "tests", "InteractionProbe", "bin", "Release", "net10.0-windows", "interaction-probe.exe");
string workerExe = args.Contains("--dist") ? Path.Combine(root, "dist", $"AlongDesk-{Capabilities.AssemblyVersion}", "alongdesk-worker.exe") :
    Path.Combine(root, "src", "Worker", "bin", "Release", "net10.0-windows10.0.19041.0", "alongdesk-worker.exe");
WorkerClient client = new(parent, workerExe, [fixture]);
JsonElement started = Json(await client.StartAsync(Json(new { instanceId = status.GetProperty("instanceId").GetString(), sessionId = child }), limit.Token));
string desktopId = started.GetProperty("desktopId").GetString()!;
int? fixturePid = null;
long? fixtureStart = null;
Task<WorkerResult> Call(string method, object? p = null)
{
    Dictionary<string, JsonElement> parameters = p is null ? new() : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Json(p).GetRawText())!;
    parameters["desktopId"] = Json(desktopId);
    return client.CallAsync(method, Json(parameters), limit.Token);
}
async Task<JsonElement> Result(string method, object? p = null) => (await Call(method, p)).Result;
try
{
    JsonElement worker = await Result("worker.status"); Save("worker.json", worker);
    Check(worker.GetProperty("workerVersion").GetString() == Capabilities.AssemblyVersion, "Wrong worker build");
    long latest = status.GetProperty("latestEvent").GetInt64();
    Task<JsonElement> events = Host("event.read", new { after = latest, waitMs = 2000 });
    await Host("session.status", new { });
    await Host("viewer.hide", new { });
    JsonElement eventPage = await events;
    Check(eventPage.GetProperty("events").GetArrayLength() > 0, "Event wait blocked UI");
    Pass("live capability query and event wait leave Host responsive");
    Check((await Host("host.capabilities", new { })).GetProperty("requirements").GetProperty("environment").GetString() == "per_launch", "Shared launch environment support");

    await Error(() => Call("process.launch", new { executable = Path.Combine(Environment.SystemDirectory, "notepad.exe") }), "app_not_allowed");
    JsonElement launch = await Result("process.launch", new { executable = fixture, elevated = true,
        arguments = CommandLine.Quote(evidence) + " " + parent,
        environment = new { ALONGDESK_TEST_VALUE = "child-only" } });
    fixturePid = launch.GetProperty("processId").GetInt32();
    fixtureStart = launch.GetProperty("processStartedAt").GetInt64();
    string processToken = launch.GetProperty("processToken").GetString()!;
    JsonElement windows = await Result("window.wait", new { processId = fixturePid, timeoutSeconds = 15 });
    string windowId = windows.GetProperty("windows")[0].GetProperty("windowId").GetString()!;
    await Result("window.select", new { windowId });
    JsonElement original = await Result("window.get");
    JsonElement resized = await Result("window.set", new { state = "normal", bounds = new { x = 90, y = 70, width = 800, height = 560 } });
    Check(resized.GetProperty("applied").GetBoolean(), "Window bounds not applied");
    Check((await Result("window.set", new { state = "maximized" })).GetProperty("window").GetProperty("state").GetString() == "maximized", "maximize");
    Check((await Result("window.set", new { state = "minimized" })).GetProperty("window").GetProperty("state").GetString() == "minimized", "minimize");
    await Error(() => Call("window.capture", new { source = "window" }), "capture_unavailable");
    Check((await Result("window.set", new { state = "normal", bounds = new { x = 90, y = 70, width = 800, height = 560 } })).GetProperty("applied").GetBoolean(), "Restore normal from previously maximized/minimized");
    Pass("window get/set bounds and normal/maximized/minimized state; minimized WGC rejection");

    Check((await Result("element.list", new { maxNodes = 1 })).GetProperty("truncated").GetBoolean(), "UIA limits not marked");
    JsonElement controls = await Result("element.list", new { maxNodes = 64, maxDepth = 6 }); Save("elements.json", controls);
    Check(!controls.GetRawText().Contains("do-not-export"), "Password data leaked");
    JsonElement[] elements = controls.GetProperty("elements").EnumerateArray().ToArray();
    JsonElement text = elements.First(e => e.GetProperty("automationId").GetString() == "ProbeText");
    JsonElement pad = elements.First(e => e.GetProperty("automationId").GetString() == "ProbePad");
    JsonElement overlap = elements.First(e => e.GetProperty("automationId").GetString() == "ProbeOverlap");
    Check(elements.Any(e => e.GetProperty("isPassword").GetBoolean()), "Password control missing from UIA test");
    string elementId = text.GetProperty("elementId").GetString()!;
    WorkerResult capture = await Call("window.capture");
    async Task ClickElement(JsonElement element)
    {
        WorkerResult frame = await Call("window.capture");
        JsonElement b = element.GetProperty("bounds"), origin = frame.Result.GetProperty("imageOrigin");
        await Result("input.click", new { captureId = frame.Result.GetProperty("captureId").GetString(),
            x = b.GetProperty("x").GetInt32() + b.GetProperty("width").GetInt32() / 2 - origin.GetProperty("x").GetInt32(),
            y = b.GetProperty("y").GetInt32() + b.GetProperty("height").GetInt32() / 2 - origin.GetProperty("y").GetInt32() });
    }
    await ClickElement(text);
    capture = await Call("window.capture");
    const string sample = "AlongDesk 中文 123";
    await Result("input.type", new { captureId = capture.Result.GetProperty("captureId").GetString(), text = sample });
    // SendInput queues text. The app may still be consuming the batch on the first UIA read.
    Stopwatch delivery = Stopwatch.StartNew();
    JsonElement currentText = await Result("element.get", new { elementId });
    while (currentText.GetProperty("value").GetString() != sample && delivery.ElapsedMilliseconds < 1500)
    {
        await Task.Delay(25, limit.Token);
        currentText = await Result("element.get", new { elementId });
    }
    Save("element-get.json", currentText);
    Check(currentText.GetProperty("value").GetString() == sample, "UIA live value not updated");
    Pass("bounded native UIA tree, live element.get and password redaction");

    uint mainSequence = Native.GetClipboardSequenceNumber();
    JsonElement clipboard = await Result("clipboard.get");
    JsonElement written = await Result("clipboard.set", new { text = "AlongDesk child 剪贴板", expectedSequence = clipboard.GetProperty("sequence").GetUInt32() });
    JsonElement copied = await Result("clipboard.get");
    Check(copied.GetProperty("text").GetString() == "AlongDesk child 剪贴板", "Clipboard roundtrip");
    await Error(() => Call("clipboard.set", new { text = "must not write", expectedSequence = written.GetProperty("sequence").GetUInt32() - 1 }), "clipboard_changed");
    Check((await Result("clipboard.get")).GetProperty("text").GetString() == "AlongDesk child 剪贴板", "Conflict changed clipboard");
    Check(Native.GetClipboardSequenceNumber() == mainSequence, "Parent clipboard changed");
    Pass("child Unicode clipboard, conflict rejection, parent clipboard unchanged");

    WorkerResult wgc = await Call("window.capture", new { source = "window" });
    File.WriteAllBytes(Path.Combine(evidence, "wgc.png"), wgc.Image!); Save("wgc.json", wgc.Result);
    await ClickElement(overlap);
    await Result("window.wait", new { processId = fixturePid, titleContains = "Probe separate window", timeoutSeconds = 5 });
    await Result("window.select", new { windowId });
    WorkerResult screen = await Call("window.capture");
    wgc = await Call("window.capture", new { source = "window" });
    File.WriteAllBytes(Path.Combine(evidence, "screen-occluded.png"), screen.Image!);
    File.WriteAllBytes(Path.Combine(evidence, "wgc-occluded.png"), wgc.Image!);
    Color Pixel(WorkerResult frame, int x, int y)
    {
        using MemoryStream stream = new(frame.Image!); using Bitmap bitmap = new(stream);
        JsonElement origin = frame.Result.GetProperty("imageOrigin");
        return bitmap.GetPixel(x - origin.GetProperty("x").GetInt32(), y - origin.GetProperty("y").GetInt32());
    }
    Check(Pixel(screen, 430, 370).ToArgb() != Pixel(wgc, 430, 370).ToArgb(), "WGC did not differ from occluded screen");
    JsonElement wgcOrigin = wgc.Result.GetProperty("imageOrigin");
    await Error(() => Call("input.click", new { captureId = wgc.Result.GetProperty("captureId").GetString(),
        x = 430 - wgcOrigin.GetProperty("x").GetInt32(), y = 370 - wgcOrigin.GetProperty("y").GetInt32() }), "window_occluded");
    Pass("actual WGC frame remains independent of occluder; occluded input still rejected");

    // Drag in the uncovered left edge of the fixture, then cancel through the control lane.
    capture = await Call("window.capture");
    JsonElement padBounds = pad.GetProperty("bounds"), screenOrigin = capture.Result.GetProperty("imageOrigin");
    int px = padBounds.GetProperty("x").GetInt32() - screenOrigin.GetProperty("x").GetInt32() + 15;
    int py = padBounds.GetProperty("y").GetInt32() - screenOrigin.GetProperty("y").GetInt32() + 35;
    Task<WorkerResult> drag = Call("input.drag", new { captureId = capture.Result.GetProperty("captureId").GetString(), x = px, y = py, endX = px + 80, endY = py, durationMs = 5000 });
    await Task.Delay(500);
    Check((await Result("worker.status")).GetProperty("state").GetString() == "busy", "Drag not active");
    JsonElement paused = await Result("worker.pause");
    Check(paused.GetProperty("paused").GetBoolean() && paused.GetProperty("inputReleased").GetBoolean(), "Pause did not confirm release");
    await Error(async () => await drag, "operation_cancelled");
    await Error(() => Call("window.list"), "worker_paused");
    await Task.Delay(200);
    JsonElement probe = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(evidence, "control-result.json")));
    Check(probe.GetProperty("heldKeys").GetArrayLength() == 0 && probe.GetProperty("down").GetInt32() == probe.GetProperty("up").GetInt32(), "Input not released in target app");
    Check(probe.GetProperty("testEnvironment").GetString() == "child-only", "Per-process environment");
    await Result("worker.resume");
    await Error(() => Call("window.get"), "no_window");
    await Error(() => Call("input.type", new { captureId = capture.Result.GetProperty("captureId").GetString(), text = "must not type" }), "stale_capture");
    await Result("window.select", new { windowId });
    await Error(() => Call("element.get", new { elementId }), "stale_element");
    Pass("pause interrupts real drag and releases buttons; resume invalidates selection, captures and elements");

    capture = await Call("window.capture");
    await Result("input.press", new { captureId = capture.Result.GetProperty("captureId").GetString(), key = "MENU" });
    // Opening the menu can invalidate a concurrent capture. Observe again without replaying MENU.
    Stopwatch menu = Stopwatch.StartNew();
    while (true)
    {
        try
        {
            screen = await Call("window.capture");
            if (screen.Result.GetProperty("surfaces").GetArrayLength() > 1) break;
        }
        catch (ApiException error) when (error.Code == "window_changed") { }
        Check(menu.ElapsedMilliseconds < 2000, "Context menu did not open");
        await Task.Delay(30, limit.Token);
    }
    wgc = await Call("window.capture", new { source = "window" });
    await Error(() => Call("input.press", new { captureId = wgc.Result.GetProperty("captureId").GetString(), key = "ESCAPE" }), "stale_capture");
    capture = await Call("window.capture");
    await Result("input.press", new { captureId = capture.Result.GetProperty("captureId").GetString(), key = "ESCAPE" });
    Pass("WGC does not allow unseen popup keyboard input; screen capture can dismiss the menu");

    JsonElement timeout = await Result("process.wait", new { processToken, timeoutSeconds = 1 });
    Check(timeout.GetProperty("timedOut").GetBoolean() && timeout.GetProperty("state").GetString() == "running", "Process wait killed fixture");
    await Result("window.select", new { windowId });
    capture = await Call("window.capture");
    await Result("input.press", new { captureId = capture.Result.GetProperty("captureId").GetString(), key = "ALT_L+F4" });
    JsonElement exited = await Result("process.wait", new { processToken, timeoutSeconds = 5 }); Save("process-exited.json", exited);
    Check(exited.GetProperty("state").GetString() == "exited", "Fixture not exited");
    Pass("live process wait timeout preserves app, then detects fixture exit");
    await client.StopAsync(Json(new { desktopId }));

    // Same executable in both sessions: only the child snapshot may be terminated.
    using (Process parentFixture = Process.Start(new ProcessStartInfo(fixture, "--lifetime-fixture")
        { UseShellExecute = false, CreateNoWindow = true })!)
    {
        JsonElement childApp = default;
        try
        {
            await Error(() => Host("process.launch", new { sessionId = child, executable = fixture, elevated = true, arguments = "--lifetime-fixture" }), "application_conflict");
            await Host("process.launch", new { sessionId = child, executable = fixture, elevated = true, arguments = "--lifetime-fixture", allowExistingInstance = true });
            for (int attempt = 0; attempt < 30; attempt++)
            {
                JsonElement apps = await Host("application.list", new { sessionId = child });
                childApp = apps.GetProperty("applications").EnumerateArray().FirstOrDefault(app =>
                    string.Equals(app.GetProperty("executable").GetString(), fixture, StringComparison.OrdinalIgnoreCase));
                if (childApp.ValueKind != JsonValueKind.Undefined) break;
                await Task.Delay(200);
            }
            Check(childApp.ValueKind == JsonValueKind.Object, "Child app fixture did not start");
            Check(childApp.GetProperty("otherSessions").EnumerateArray().Any(id => id.GetUInt32() == parent), "Missing parent instance warning");
            JsonElement childIdentity = childApp.GetProperty("processes")[0];
            JsonElement skipped = await Host("application.terminate", new { sessionId = child, application = new {
                name = "fixture", executable = fixture, otherSessions = Array.Empty<int>(), processes = new[] {
                    new { processId = parentFixture.Id, processStartedAt = parentFixture.StartTime.ToUniversalTime().Ticks },
                    new { processId = childIdentity.GetProperty("processId").GetInt32(), processStartedAt = childIdentity.GetProperty("processStartedAt").GetInt64() + 1 }
                } } });
            Check(skipped.GetProperty("skippedProcessIds").GetArrayLength() == 2 && skipped.GetProperty("terminatedProcessIds").GetArrayLength() == 0,
                "Parent/stale identity was not rejected");
            JsonElement terminated = await Host("application.terminate", new { sessionId = child, application = childApp });
            Check(terminated.GetProperty("terminatedProcessIds").GetArrayLength() == childApp.GetProperty("processes").GetArrayLength(), "Child app not terminated");
            Check(!parentFixture.HasExited, "Parent instance was terminated");
            Save("application-management.json", new { childApp, skipped, terminated, parentSurvived = true });
            childApp = default;
            Pass("cross-session launch warning, explicit override, stale/PID identity rejection and child-only app termination");
        }
        finally
        {
            if (childApp.ValueKind == JsonValueKind.Object)
                await Host("application.terminate", new { sessionId = child, application = childApp });
            if (!parentFixture.HasExited) parentFixture.Kill();
        }
    }
    Console.WriteLine("Evidence: " + evidence);
    return 0;
}
catch (Exception error)
{
    Save("failure.json", new { error = error.ToString() });
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Evidence: " + evidence);
    return 1;
}
finally
{
    await client.StopBestEffortAsync();
    if (fixturePid.HasValue)
    {
        try
        {
            using Process process = Process.GetProcessById(fixturePid.Value);
            if (process.SessionId == child && process.StartTime.ToUniversalTime().Ticks == fixtureStart)
            { process.CloseMainWindow(); if (!process.WaitForExit(2000)) process.Kill(); }
        }
        catch (ArgumentException) { }
    }
}

internal static class Native
{
    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
}
