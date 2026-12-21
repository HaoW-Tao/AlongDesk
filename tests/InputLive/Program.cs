using System.Diagnostics;
using System.Text.Json;
using AlongDesk;

bool ownerProbe = args.Length == 4 && args[0] == "--owner-exit";
bool testIme = args.Length == 2 && args[1] is "--ime-microsoft" or "--ime-microsoft-session" or "--ime-current";
if (!ownerProbe && (args.Length != 1 && !testIme || args[0] != "--run")) { Console.WriteLine("Use --run [--ime-current | --ime-microsoft | --ime-microsoft-session] with a ready child session. IME testing is opt-in. --ime-current observes the existing Microsoft Pinyin profile; the other flags activate it for the fixture process or child desktop."); return 2; }
string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
string evidence = Path.Combine(root, ".planning", "input", "live-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
Directory.CreateDirectory(evidence);
Console.WriteLine("Evidence: " + evidence);
uint parent = (uint)Process.GetCurrentProcess().SessionId;
PipeClient host = new(parent);
using CancellationTokenSource limit = new(TimeSpan.FromMinutes(6));
JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
void Save(string name, object value) => File.WriteAllText(Path.Combine(evidence, name), JsonSerializer.Serialize(value, Protocol.Json));
void Pass(string text) { Console.WriteLine("PASS " + text); File.AppendAllText(Path.Combine(evidence, "results.txt"), text + Environment.NewLine); }
JsonElement hostState = await host.CallAsync("session.status", new { }, limit.Token);
Check(hostState.GetProperty("ready").GetBoolean(), "Host not ready");
uint child = hostState.GetProperty("childSessionId").GetUInt32();
Check(child != 0 && child != parent, "Wrong child session");
Save("host.json", await host.CallAsync("host.capabilities", new { }, limit.Token));
string fixture = Path.Combine(root, "tests", "InteractionProbe", "bin", "Release", "net10.0-windows", "interaction-probe.exe");
string workerExe = Path.Combine(root, "src", "Worker", "bin", "Release", "net10.0-windows10.0.19041.0", "alongdesk-worker.exe");
WorkerClient client = new(parent, workerExe, [fixture]);
JsonElement started = Json(await client.StartAsync(Json(new { instanceId = hostState.GetProperty("instanceId").GetString(), sessionId = child }), limit.Token));
string desktopId = started.GetProperty("desktopId").GetString()!;
ProcessIdentity? fixtureIdentity = null;
Task<WorkerResult> Call(string method, object? parameters = null)
{
    var fields = Json(parameters ?? new { }).Deserialize<Dictionary<string, JsonElement>>()!;
    fields["desktopId"] = Json(desktopId);
    return client.CallAsync(method, Json(fields), limit.Token);
}
async Task<JsonElement> Result(string method, object? parameters = null) => (await Call(method, parameters)).Result;
async Task<JsonElement> State()
{
    await Task.Delay(150, limit.Token);
    return JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(evidence, "control-result.json"), limit.Token)).RootElement.Clone();
}
async Task<JsonElement> WaitState(Func<JsonElement, bool> expected, string message)
{
    for (int attempt = 0; attempt < 25; attempt++)
    {
        JsonElement state = await State();
        if (expected(state)) return state;
    }
    throw new Exception(message);
}
async Task<JsonElement> Input(string method, object fields)
{
    var parameters = Json(fields).Deserialize<Dictionary<string, JsonElement>>()!;
    parameters["captureId"] = (await Result("window.capture")).GetProperty("captureId");
    return await Result(method, parameters);
}
async Task Press(string key, string transport = "sendInput", int repeatCount = 1) =>
    await Input("input.press", new { key, transport, mode = "scanCode", repeatCount, intervalMs = 30 });
async Task Click(string automationId)
{
    JsonElement element = await Result("element.find", new { selector = new { automationId } });
    JsonElement frame = await Result("window.capture");
    var b = element.GetProperty("bounds"); var origin = frame.GetProperty("imageOrigin");
    await Result("input.click", new { captureId = frame.GetProperty("captureId").GetString(),
        x = b.GetProperty("x").GetInt32() + b.GetProperty("width").GetInt32() / 2 - origin.GetProperty("x").GetInt32(),
        y = b.GetProperty("y").GetInt32() + b.GetProperty("height").GetInt32() / 2 - origin.GetProperty("y").GetInt32() });
}
if (ownerProbe)
{
    await Result("window.select", new { windowId = args[1] });
    await Input("input.keyDown", new { key = "SHIFT_L", transport = "rdp" });
    await Input("input.mouseDown", new { x = int.Parse(args[2]), y = int.Parse(args[3]), transport = "rdp" });
    Check(!(await Result("worker.status")).GetProperty("inputReleased").GetBoolean(), "Owner fixture did not acquire input");
    // Deliberately omit Stop/Dispose; production owner-death handling must release the held input.
    return 0;
}
try
{
    if (testIme)
    {
        JsonElement methods = await host.CallAsync("inputMethod.list", new { sessionId = child }, limit.Token);
        Save("input-methods.json", methods);
        string id = methods.GetProperty("activeId").GetString() ?? throw new Exception("No current child input profile");
        var choices = methods.GetProperty("methods").EnumerateArray().ToArray();
        Check(choices.All(m => m.GetProperty("language").GetInt32() != 0) &&
            choices.Select(m => m.GetProperty("id").GetString()).Distinct().Count() == choices.Length, "Input-method list contains duplicate/non-keyboard profiles");
        try { await host.CallAsync("inputMethod.set", new { sessionId = child, id }, limit.Token); throw new Exception("Running worker allowed input-method change"); }
        catch (ApiException error) { Check(error.Code == "busy", "Expected input-method busy while automation runs"); }
        await Result("worker.pause");
        await host.CallAsync("inputMethod.set", new { sessionId = child, id }, limit.Token);
        await Result("worker.resume");
        Pass("Host input-method list/set and pause gate; no default-profile write");
    }
    var launch = await Result("process.launch", new { executable = fixture, arguments = CommandLine.Quote(evidence) + " " + parent, elevated = false,
        environment = new Dictionary<string, string> { ["ALONGDESK_TEST_MICROSOFT_IME"] = args.Contains("--ime-microsoft-session") ? "session" : args.Contains("--ime-microsoft") ? "1" : "0" } });
    fixtureIdentity = new(launch.GetProperty("processId").GetInt32(), launch.GetProperty("processStartedAt").GetInt64(), child);
    var windows = await Result("window.wait", new { processId = fixtureIdentity.ProcessId, timeoutSeconds = 15 });
    string windowId = windows.GetProperty("windows")[0].GetProperty("windowId").GetString()!;
    await Result("window.select", new { windowId });
    await Result("window.set", new { state = "normal", bounds = new { x = 90, y = 70, width = 900, height = 760 } });
    await Click("ProbeText");
    await Input("input.type", new { text = "abcdef" });
    await Press("HOME");
    await Input("input.keyDown", new { key = "SHIFT_L", mode = "scanCode" });
    Check(!(await Result("worker.status")).GetProperty("inputReleased").GetBoolean(), "Held status must not claim released");
    await Press("END");
    Check((await State()).GetProperty("selectedText").GetString() == "abcdef", "Shift down + capture + End did not select text");
    await Result("input.keyUp", new { key = "SHIFT_L" });
    Check((await Result("worker.status")).GetProperty("inputReleased").GetBoolean(), "Key up release status");
    Save("shift-selection.json", await State()); Pass("Shift held across capture/press, real selected text and independent release");

    await Press("END"); await Press("BACKSPACE", repeatCount: 3);
    Check((await State()).GetProperty("text").GetString() == "abc", "Explicit repeated backspace");
    await Input("input.press", new { key = "X", mode = "scanCode", durationMs = 400 });
    var afterHold = await State();
    Check(afterHold.GetProperty("text").GetString() == "abcx", "Hold must not invent auto-repeat");
    Save("repeat-hold.json", afterHold); Pass("Explicit repeat count and timed hold are separate behaviors");

    foreach (string transport in new[] { "sendInput", "rdp" })
    {
        await Click("ProbeText"); await Press("CTRL+A"); await Press("BACKSPACE");
        var beforeInput = (await State()).GetProperty("input");
        long lastMessage = beforeInput.GetProperty("messages").EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64()).DefaultIfEmpty().Max();
        long lastRaw = beforeInput.GetProperty("raw").EnumerateArray().Select(e => e.GetProperty("sequence").GetInt64()).DefaultIfEmpty().Max();
        await Press("Q", transport); await Press("CONTROL_R+A", transport); await Press("X", transport);
        await Task.Delay(250, limit.Token);
        JsonElement observed = await State(); Save(transport + "-events.json", observed);
        var observedInput = observed.GetProperty("input");
        Save(transport + "-source.json", new {
            messages = observedInput.GetProperty("messages").EnumerateArray().Where(e => e.GetProperty("sequence").GetInt64() > lastMessage).ToArray(),
            raw = observedInput.GetProperty("raw").EnumerateArray().Where(e => e.GetProperty("sequence").GetInt64() > lastRaw).ToArray(),
            devices = observedInput.GetProperty("devices") });
        Check(observed.GetProperty("text").GetString() == "x", transport + " keyboard did not reach the test application");
        Check(observed.GetProperty("input").GetProperty("keyboardHook").GetBoolean(), "Low-level keyboard hook unavailable");
        Pass(transport + " actual text/shortcut and scan codes; event observations saved separately");
    }

    JsonElement pad = await Result("element.find", new { selector = new { automationId = "ProbePad" } });
    JsonElement frame = await Result("window.capture"), bounds = pad.GetProperty("bounds"), origin = frame.GetProperty("imageOrigin");
    int x = bounds.GetProperty("x").GetInt32() - origin.GetProperty("x").GetInt32() + 50;
    int y = bounds.GetProperty("y").GetInt32() - origin.GetProperty("y").GetInt32() + 60;
    await Input("input.keyDown", new { key = "SHIFT_L" });
    await Input("input.mouseDown", new { x, y });
    await Input("input.move", new { path = new[] { new { x = x + 70, y }, new { x = x + 70, y = y + 30 }, new { x = x + 130, y = y + 30 } }, durationMs = 350 });
    await Input("input.move", new { mode = "relative", dx = 5, dy = -3, durationMs = 100 });
    await Result("input.mouseUp"); await Result("input.keyUp", new { key = "SHIFT_L" });
    var gesture = await State(); Save("gesture.json", gesture);
    Check(gesture.GetProperty("moves").GetInt32() > 4 && gesture.GetProperty("down").GetInt32() == gesture.GetProperty("up").GetInt32(), "Cross-call drag not complete");
    Pass("Shift + independent mouse down, multi-segment path, relative motion, release");
    await Input("input.drag", new { x, y, path = new[] { new { x = x + 40, y }, new { x = x + 100, y = y + 25 } }, durationMs = 250 });
    await Input("input.scroll", new { x, y, delta = 120, count = 3, intervalMs = 30 });
    await Input("input.scroll", new { x, y, delta = -120, count = 2, intervalMs = 30, horizontal = true });
    var wheel = await State(); Save("scroll.json", wheel);
    Check(wheel.GetProperty("wheel").GetInt32() == 360 && wheel.GetProperty("horizontalWheel").GetInt32() == -240, "Wheel steps/direction mismatch");
    Pass("Convenience path drag and paced vertical/horizontal scrolling");
    var beforeRdpMouse = await State();
    await Input("input.mouseDown", new { x, y, transport = "rdp" });
    await Input("input.move", new { path = new[] { new { x = x + 80, y = y + 25 }, new { x = x + 140, y } }, durationMs = 350, transport = "rdp" });
    await Result("input.mouseUp");
    await Input("input.scroll", new { x, y, delta = 120, transport = "rdp" });
    // Input delivery and the probe's JSON snapshot are asynchronous. Only
    // wait for the original wheel event, never send the gesture twice.
    var rdpMouse = await WaitState(state => state.GetProperty("wheel").GetInt32() !=
        beforeRdpMouse.GetProperty("wheel").GetInt32(), "RDP wheel event not observed");
    Save("rdp-mouse.json", rdpMouse);
    Check(rdpMouse.GetProperty("down").GetInt32() == beforeRdpMouse.GetProperty("down").GetInt32() + 1 &&
        rdpMouse.GetProperty("up").GetInt32() == beforeRdpMouse.GetProperty("up").GetInt32() + 1, "RDP mouse button mapping");
    Check(rdpMouse.GetProperty("wheel").GetInt32() == 480, "RDP wheel delta");
    Pass("Hidden-viewer RDP mouse hold, path, release and vertical wheel");
    await Input("input.mouseDown", new { x, y });
    try { await Input("input.move", new { x = 999999, y }); throw new Exception("Invalid coordinate accepted"); }
    catch (ApiException error) { Check(error.Code == "invalid_request", "Expected invalid coordinate error, got " + error.Code); }
    Check((await Result("worker.status")).GetProperty("inputReleased").GetBoolean(), "Error left held mouse");
    await Input("input.keyDown", new { key = "CONTROL_L", transport = "rdp" });
    Check((await Result("worker.pause")).GetProperty("inputReleased").GetBoolean(), "Pause did not release RDP key");
    await Result("worker.resume"); await Result("window.select", new { windowId });
    Save("release.json", await State()); Pass("Error cleanup and pause release for held RDP keys");

    JsonElement source = await Result("element.find", new { selector = new { automationId = "ProbeDragSource" } });
    JsonElement destination = await Result("element.find", new { selector = new { automationId = "ProbeDropTarget" } });
    JsonElement dragFrame = await Result("window.capture"), dragOrigin = dragFrame.GetProperty("imageOrigin");
    (int X, int Y) Center(JsonElement element) => new(element.GetProperty("bounds").GetProperty("x").GetInt32() + 40 - dragOrigin.GetProperty("x").GetInt32(),
        element.GetProperty("bounds").GetProperty("y").GetInt32() + 20 - dragOrigin.GetProperty("y").GetInt32());
    var dragStart = Center(source); var dragEnd = Center(destination);
    await Input("input.drag", new { x = dragStart.X, y = dragStart.Y, endX = dragEnd.X, endY = dragEnd.Y, durationMs = 400, transport = "rdp" });
    Save("drop.json", await WaitState(s => s.GetProperty("drops").GetInt32() == 1, "Native OLE drag/drop between controls"));
    Pass("RDP native OLE cross-control drag/drop");

    bool composed = testIme;
    foreach (string transport in testIme ? new[] { "sendInput", "rdp" } : Array.Empty<string>())
    {
        await Click("ProbeImeText");
        JsonElement beforeIme = await State();
        Check(beforeIme.GetProperty("inputProfile").GetProperty("microsoftPinyin").GetBoolean(), "IME test requires active Microsoft Pinyin in the focused fixture; no IME keys were sent");
        int beforeComposition = beforeIme.GetProperty("input").GetProperty("messages").EnumerateArray().Count(e => e.GetProperty("message").GetInt32() == 0x10F);
        foreach (string key in new[] { "N", "I", "H", "A", "O" }) await Press(key, transport);
        await Task.Delay(750, limit.Token); // The candidate surface is created asynchronously by the IME.
        var imeFrame = await Call("window.capture"); File.WriteAllBytes(Path.Combine(evidence, transport + "-ime-candidates.png"), imeFrame.Image!);
        Save(transport + "-ime-composing.json", await State());
        await Press("SPACE", transport);
        var committed = await WaitState(s => s.GetProperty("imeText").GetString() != beforeIme.GetProperty("imeText").GetString(), "IME/text commit did not reach the application");
        Save(transport + "-ime-committed.json", committed);
        foreach (string key in new[] { "N", "I" }) await Press(key, transport);
        await Press("ESC", transport); var cancelled = await State(); Save(transport + "-ime-cancelled.json", cancelled);
        bool observed = cancelled.GetProperty("input").GetProperty("messages").EnumerateArray().Count(e => e.GetProperty("message").GetInt32() == 0x10F) > beforeComposition;
        composed &= observed;
        if (observed)
        {
            Check(!string.IsNullOrEmpty(committed.GetProperty("imeText").GetString()), "IME commit produced no text");
            Check(cancelled.GetProperty("imeText").GetString() == committed.GetProperty("imeText").GetString(), "Esc did not cancel the new composition");
            Pass(transport + " IME composition, Space commit and Esc cancellation; candidate screenshot recorded");
            string prefix = cancelled.GetProperty("imeText").GetString()!;
            string first = committed.GetProperty("imeText").GetString()![beforeIme.GetProperty("imeText").GetString()!.Length..];
            foreach (string key in new[] { "N", "I", "H", "A", "O" }) await Press(key, transport);
            await Task.Delay(350, limit.Token);
            var choiceFrame = await Call("window.capture"); File.WriteAllBytes(Path.Combine(evidence, transport + "-ime-choice.png"), choiceFrame.Image!);
            await Press("2", transport);
            var second = await WaitState(s => s.GetProperty("imeText").GetString() != prefix, "Second IME candidate did not commit");
            string secondText = second.GetProperty("imeText").GetString()![prefix.Length..];
            Check(secondText != first && !secondText.Contains('2'), "Second candidate was not a different committed phrase");
            Save(transport + "-ime-second.json", new { first, second = secondText });
            foreach (string key in new[] { "N", "I" }) await Press(key, transport);
            await Task.Delay(350, limit.Token);
            var pageBefore = await Call("window.capture"); File.WriteAllBytes(Path.Combine(evidence, transport + "-ime-page-before.png"), pageBefore.Image!);
            await Press("PAGEDOWN", transport);
            await Task.Delay(350, limit.Token);
            var pageAfter = await Call("window.capture"); File.WriteAllBytes(Path.Combine(evidence, transport + "-ime-page-after.png"), pageAfter.Image!);
            await Press("ESC", transport);
            Check((await State()).GetProperty("imeText").GetString() == second.GetProperty("imeText").GetString(), "Page/cancel changed committed text");
            Pass(transport + " second candidate selected by number; page screenshots recorded for visual inspection");
        }
        else Console.WriteLine("NOT VERIFIED " + transport + " IME composition: current child keyboard layout did not activate an IME");
    }
    await client.StopOwnedAsync();
    ProcessStartInfo ownerInfo = new(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
    foreach (string arg in new[] { "--owner-exit", windowId, x.ToString(), y.ToString() }) ownerInfo.ArgumentList.Add(arg);
    using (Process owner = Process.Start(ownerInfo)!)
    {
        await owner.WaitForExitAsync(limit.Token);
        Check(owner.ExitCode == 0, "Owner fixture failed");
        for (int attempt = 0; attempt < 30; attempt++)
        {
            JsonElement registration = await host.CallAsync("worker.status", new { }, limit.Token);
            if (registration.GetProperty("state").GetString() == "stopped") break;
            await Task.Delay(200, limit.Token);
        }
    }
    var afterOwnerExit = await State(); Save("owner-exit.json", afterOwnerExit);
    Check((await host.CallAsync("worker.status", new { }, limit.Token)).GetProperty("state").GetString() == "stopped", "Ownerless worker did not exit");
    Check(afterOwnerExit.GetProperty("heldKeys").GetArrayLength() == 0 && afterOwnerExit.GetProperty("down").GetInt32() == afterOwnerExit.GetProperty("up").GetInt32(), "Owner exit left input held");
    Pass("Client process exit without disposal releases RDP modifier and mouse button");
    Save("summary.json", new { child, parent, imeCompositionObserved = composed, finished = true });
    return 0;
}
catch (Exception error) { Console.Error.WriteLine(error); Save("failure.json", new { error = error.ToString() }); return 1; }
finally
{
    await client.StopBestEffortAsync();
    if (fixtureIdentity?.IsAlive() == true)
    {
        using Process fixtureProcess = Process.GetProcessById(fixtureIdentity.ProcessId);
        fixtureProcess.CloseMainWindow();
        try { await fixtureProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) { if (fixtureIdentity.IsAlive()) fixtureProcess.Kill(); }
    }
}
