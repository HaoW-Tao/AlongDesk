using System.Diagnostics;
using System.Text;
using AlongDesk;

Console.InputEncoding = new UTF8Encoding(false);
bool visual = args.Length > 0 && args[0] == "--visual";
if (visual) args = args[1..];
if (args.Length is < 2 or > 3)
{
    Console.WriteLine("AlongDesk.QuickStart [--visual] <alongdesk-worker.exe> <AlongDesk.DemoApp.exe> [hostSessionId]");
    Console.WriteLine("First connect AlongDesk manually. This example leaves the demo app open and stops only its Worker.");
    return 2;
}
uint hostSession = args.Length == 3 ? uint.Parse(args[2]) : (uint)Process.GetCurrentProcess().SessionId;
string worker = Path.GetFullPath(args[0]), demo = Path.GetFullPath(args[1]);
using CancellationTokenSource stop = new(TimeSpan.FromMinutes(5));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    await using AlongDeskClient client = new(hostSession, worker, demo);
    string? sdkVersion = typeof(AlongDeskClient).Assembly.GetName().Version?.ToString(3);
    var capabilities = await client.CallHostAsync("host.capabilities", cancellationToken: stop.Token);
    string? hostVersion = capabilities.GetProperty("hostVersion").GetString();
    if (hostVersion != sdkVersion)
        throw new InvalidOperationException($"Running Host {hostVersion}, SDK {sdkVersion}. Use the matching release files.");
    Console.WriteLine($"Host {hostVersion}, protocol {capabilities.GetProperty("protocolVersion").GetString()}");
    WorkerBinding binding = await client.StartWorkerAsync(stop.Token);
    var workerState = (await client.GetWorkerStatusAsync(stop.Token)).Result;
    if (workerState.GetProperty("workerVersion").GetString() != sdkVersion ||
        workerState.GetProperty("protocolVersion").GetString() != capabilities.GetProperty("protocolVersion").GetString())
        throw new InvalidOperationException("The started Worker does not match the Host and SDK.");
    Console.WriteLine($"Worker ready in child session {binding.SessionId}");
    if (visual)
    {
        await RunVisualAsync(client, demo, stop.Token);
        await client.StopWorkerAsync();
        Console.WriteLine("Done. The demo windows remain open; the Worker has stopped.");
        return 0;
    }
    ProcessInfo process = await client.LaunchProcessAsync(new(demo) { AllowExistingInstance = true, Elevated = true }, stop.Token);
    WindowList windows = await client.WaitForWindowAsync(process.ProcessId!.Value, timeoutSeconds: 45, cancellationToken: stop.Token);
    if (windows.Truncated || windows.Windows.Length != 1) throw new InvalidOperationException("Expected exactly one demo window.");
    await client.SelectWindowAsync(windows.Windows[0].WindowId, stop.Token);

    ElementInfo input = await client.WaitForElementAsync(new() { AutomationId = "InputText" }, cancellationToken: stop.Token);
    await client.SetElementValueAsync(input.ElementId, "Hello AlongDesk", stop.Token);
    ElementInfo enabled = await client.FindElementAsync(new() { AutomationId = "EnableOutput" }, cancellationToken: stop.Token);
    if (enabled.ToggleState == "off") await client.ToggleElementAsync(enabled.ElementId, stop.Token);
    ElementInfo choice = await client.FindElementAsync(new() { Name = "Two", ControlType = 50007,
        Ancestor = new() { AutomationId = "Choice" } }, cancellationToken: stop.Token);
    await client.SelectElementAsync(choice.ElementId, stop.Token);
    ElementInfo submit = await client.FindElementAsync(new() { AutomationId = "Submit" }, cancellationToken: stop.Token);
    await client.InvokeElementAsync(submit.ElementId, stop.Token);
    ElementInfo result = await client.WaitForElementAsync(new() { AutomationId = "Result", Name = "Submitted: Hello AlongDesk / Two" },
        cancellationToken: stop.Token);
    Console.WriteLine(result.Name);
    await client.StopWorkerAsync();
    Console.WriteLine("Done. The demo app is still open; the Worker has stopped.");
    return 0;
}
catch (ApiException error)
{
    Console.Error.WriteLine($"{error.Code}: {error.Message}");
    Console.Error.WriteLine("Check Worker status and inspect a fresh image of the intended window before issuing another input.");
    return 1;
}
catch (OperationCanceledException) { Console.Error.WriteLine("Cancelled or timed out."); return 1; }
catch (InvalidOperationException error) { Console.Error.WriteLine(error.Message); return 1; }

static async Task RunVisualAsync(AlongDeskClient client, string demo, CancellationToken cancellation)
{
    string runId = Guid.NewGuid().ToString("N");
    string targetTitle = $"AlongDesk target {runId}";
    var session = await client.GetSessionAsync(cancellation);
    var methods = await client.CallHostAsync("inputMethod.list", new { sessionId = session.ChildSessionId }, cancellation);
    if (methods.GetProperty("selectedId").GetString()?.StartsWith("layout:", StringComparison.Ordinal) != true)
        throw new InvalidOperationException("Select an enabled child keyboardLayout before running --visual.");
    var launch = await client.LaunchProcessAsync(new(demo) { Arguments = $"--launcher {runId}", AllowExistingInstance = true, Elevated = true }, cancellation);
    var windows = await client.WaitForWindowAsync(launch.ProcessId!.Value, timeoutSeconds: 45, cancellationToken: cancellation);
    if (windows.Truncated || windows.Windows is not [var launcher] || launcher.Title != $"AlongDesk launcher {runId}")
        throw new InvalidOperationException("Expected one launcher window.");
    await client.SelectWindowAsync(launcher.WindowId, cancellation);
    await ClickImageAsync("launcher");

    // The process token and PID from process.launch identify only the launcher.
    var targets = await client.WaitForWindowAsync(targetTitle, timeoutSeconds: 45, cancellationToken: cancellation);
    if (targets.Truncated || targets.Windows is not [var target] || target.Title != targetTitle || target.ProcessId == launcher.ProcessId)
        throw new InvalidOperationException("Expected one allowed target window in a second process.");
    await client.SelectWindowAsync(target.WindowId, cancellation);
    var firstFrame = await CaptureAsync();
    var pressed = await client.PressAsync(CaptureId(firstFrame), new() { Key = "A", Transport = "rdp" }, cancellationToken: cancellation);
    if (pressed.Result.GetProperty("transport").GetString() != "rdp" ||
        pressed.Result.GetProperty("keyboard").GetProperty("verification").GetString() != "foreground_layout")
        throw new InvalidOperationException("Expected RDP with the target thread's selected keyboard layout.");
    Console.WriteLine(pressed.Result.GetProperty("keyboard"));
    await ClickImageAsync("target");
    var verified = await client.WaitForWindowAsync(targetTitle + " verified", cancellationToken: cancellation);
    if (verified.Truncated || !verified.Windows.Any(w => w.WindowId == target.WindowId && w.Title == targetTitle + " verified"))
        throw new InvalidOperationException("The selected target did not confirm both the click and A.");
    Console.WriteLine($"Verified launcher PID {launcher.ProcessId}, target PID {target.ProcessId}.");
    Console.WriteLine(await SaveImageAsync("result", await CaptureAsync()));

    Task<WorkerResult> CaptureAsync() => client.CallWorkerAsync("window.capture", cancellationToken: cancellation);
    static string CaptureId(WorkerResult frame) => frame.Result.GetProperty("captureId").GetString()!;
    async Task<string> SaveImageAsync(string label, WorkerResult frame)
    {
        string path = Path.GetFullPath($"alongdesk-{label}-{runId}.png");
        await File.WriteAllBytesAsync(path, frame.Image!, cancellation);
        return path;
    }
    async Task ClickImageAsync(string label)
    {
        WorkerResult frame;
        string line;
        while (true)
        {
            frame = await CaptureAsync();
            string path = await SaveImageAsync(label, frame);
            Console.WriteLine($"{path} — enter x y from the Worker image, 'center' for the demo button, or 'pause' for human control.");
            line = await ReadCommandAsync();
            if (line != "pause") break;
            string windowId = frame.Result.GetProperty("windowId").GetString()!;
            var paused = await client.PauseWorkerAsync(cancellation);
            if (!paused.Result.GetProperty("paused").GetBoolean() || !paused.Result.GetProperty("inputReleased").GetBoolean())
                throw new InvalidOperationException("Pause and input release could not be confirmed.");
            Console.WriteLine("Worker paused and released. Use the child viewer if it permits manual interaction. Enter 'resume' to reselect and recapture the demo window.");
            if (await ReadCommandAsync() != "resume")
                throw new InvalidOperationException("Manual takeover ended the example.");
            await client.ResumeWorkerAsync(cancellation);
            await client.SelectWindowAsync(windowId, cancellation);
        }
        int x, y;
        if (line == "center")
        {
            x = frame.Result.GetProperty("width").GetInt32() / 2;
            y = frame.Result.GetProperty("height").GetInt32() / 2;
        }
        else
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], out x) || !int.TryParse(parts[1], out y))
                throw new InvalidOperationException("Expected two image coordinates or 'center'.");
        }
        var clicked = await client.ClickAsync(CaptureId(frame), x, y, transport: "rdp", cancellationToken: cancellation);
        if (clicked.Result.GetProperty("transport").GetString() != "rdp")
            throw new InvalidOperationException("Expected the RDP mouse path.");
    }
    async Task<string> ReadCommandAsync() =>
        (await Task.Run(Console.ReadLine).WaitAsync(cancellation) ?? "").TrimStart('\uFEFF').Trim();
}
