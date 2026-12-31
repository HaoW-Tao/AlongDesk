using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using AlongDesk;

if (args is ["--focus-live"]) { await FocusSmoke.LiveAsync(); return 0; }
if (args is ["--recording-live", var output]) { await RecordingLive.RunAsync(output); return 0; }
if (args is ["--recording-fixture", var login, var recordingPipe]) return RecordingLive.Fixture(int.Parse(login), recordingPipe);
if (args is ["--focus-fixture", var session, var worker, var pipeName])
    return FocusSmoke.Fixture(uint.Parse(session), uint.Parse(worker), pipeName);
if (args.Length == 1 && args[0] == "--uia-fixture") { await ElementSmoke.NativeAsync(); return 0; }
if (args.Length == 2 && args[0] == "--launch-marker") { File.WriteAllText(args[1], "started"); return 0; }
if (args.Length == 1 && args[0] == "--worker-fixture") { await Task.Delay(120000); return 0; }
if (args.Length == 1 && args[0] == "--profile-fixture")
{
    Console.WriteLine(Environment.GetEnvironmentVariable("ALONGDESK_PROFILE"));
    return 0;
}
if (args.Length == 1 && args[0] == "--quick-fixture")
    return Environment.GetEnvironmentVariable("ALONGDESK_TEST_VALUE") == "child-only" ? 37 : 38;
if (args.Length == 1 && args[0] == "--process-fixture")
{
    await Task.Delay(2200);
    return Environment.GetEnvironmentVariable("ALONGDESK_TEST_VALUE") == "child-only" ? 37 : 38;
}

string? filter = null;
string? uiPreview = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--filter" && i + 1 < args.Length) filter = args[++i];
    else if (args[i] == "--ui-preview" && i + 1 < args.Length) uiPreview = Path.GetFullPath(args[++i]);
}

string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
string temporary = Path.Combine(Path.GetTempPath(), "AlongDeskTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temporary);
#if ALONGDESK_SMOKE
Environment.SetEnvironmentVariable("ALONGDESK_SMOKE_DIRECTORY", temporary);
#endif

static JsonElement SmokeJson(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task ExpectError(Func<Task> action, string code)
{
    try { await action(); throw new Exception("Expected " + code); }
    catch (ApiException error) { Check(error.Code == code, $"Expected {code}, got {error.Code}"); }
}
static Process Start(string executable, params string[] arguments)
{
    ProcessStartInfo info = new(executable)
    {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    foreach (string argument in arguments) info.ArgumentList.Add(argument);
    return Process.Start(info)!;
}

(string Name, Func<Task> Run)[] suites =
[
    ("ViewportAndPreview", ViewportAndPreviewSmoke.RunAsync),
    ("FullAutomation", () => FullAutomationSmoke.RunAsync(temporary)),
    ("FullSession", () => FullSessionSmoke.RunAsync(root, temporary)),
    ("AudioInstaller", AudioInstallerSmoke.RunAsync),
    ("Connection", () => ConnectionSmoke.RunAsync(root)),
    ("Diagnosis", () => DiagnosisSmoke.RunAsync(uiPreview)),
    ("ConnectionPolicy", ConnectionPolicySmoke.RunAsync),
    ("HostShutdown", HostShutdownSmoke.RunAsync),
    ("InputSession & RdpInput", InputSmoke.RunAsync),
    ("ManagedWorker", ManagedWorkerSmoke.RunAsync),
    ("RecordingArtifacts", () => RecordingArtifactsSmoke.RunAsync(temporary)),
    ("ComputerSession", ComputerSessionSmoke.RunAsync),
    ("ComputerCLI", () => ComputerCliSmoke.RunAsync(root, temporary)),
    ("MCP agent", () => McpAgentSmoke.RunAsync(root)),
    ("ComputerObservation", ComputerObservationSmoke.RunAsync),
    ("KeyNames", () =>
    {
        Check(KeyNames.Parse("KP_0") == new KeySpec(96), "keypad digit");
        Check(KeyNames.Parse("NUMPAD_9") == new KeySpec(105), "keypad alias");
        Check(KeyNames.Parse("KP_ENTER") == new KeySpec(13, true), "keypad enter extended");
        Check(KeyNames.Parse("KP_DIVIDE") == new KeySpec(111, true), "keypad divide extended");
        Check(KeyNames.Parse("F24") == new KeySpec(135), "F24");
        Check(KeyNames.Parse("CONTROL_R") == new KeySpec(163, true), "right control");
        Check(KeyNames.Parse("PERIOD") == new KeySpec(190), "punctuation");
        Check(KeyNames.Parse("WIN_L") == new KeySpec(91, true), "Windows key for IME switching");
        foreach (string unsupported in new[] { "KP_BOGUS", "F25", "" })
        {
            try { KeyNames.Parse(unsupported); throw new Exception("invalid key accepted"); }
            catch (ArgumentException) { }
        }
        return Task.CompletedTask;
    }),
    ("RdpFrameBuffer", FrameBufferSmoke.RunAsync),
    ("HostSettings & HostOptions", () =>
    {
        string settingsPath = Path.Combine(temporary, "settings.json");
        Check(HostSettings.Load(settingsPath) == new HostSettings(), "defaults");
        Check(!HostSettings.Load(settingsPath).RedirectClipboard, "clipboard defaults off");
        Check(!HostSettings.Load(settingsPath).RedirectAudio, "audio defaults off");
        new HostSettings("suppress", true, 75, true, RedirectAudio: true).Save(settingsPath);
        Check(HostSettings.Load(settingsPath) == new HostSettings("suppress", true, 75, true, RedirectAudio: true), "settings roundtrip");
        Check(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(settingsPath)).GetProperty("redirectAudio").GetBoolean(), "audio JSON field");
        (HostSettings.Load(settingsPath) with { RedirectAudio = false }).Save(settingsPath);
        Check(HostSettings.Load(settingsPath) == new HostSettings("suppress", true, 75, true), "muting preserves other settings");
        try { new HostSettings("bad", false, 60).Save(settingsPath); throw new Exception("invalid settings accepted"); }
        catch (ArgumentException) { }
        Check(HostSettings.Load(settingsPath).StartupPolicy == "suppress", "invalid settings overwrote existing file");
        File.WriteAllText(settingsPath, "{");
        try { HostSettings.Load(settingsPath); throw new Exception("corrupt settings silently accepted"); }
        catch (JsonException) { }
        HostOptions defaults = HostOptions.Parse([]);
        HostOptions trial = HostOptions.Parse(["--preview-test"]);
        Check(trial.PreviewTest && trial.SuppressStartup == true && trial.ViewOnly == true && trial.Hidden &&
            trial.RedirectAudio == false && !trial.Connect && !defaults.PreviewTest, "Quiet preview test preset");
        Check(defaults.SuppressStartup is null && defaults.ViewOnly is null && defaults.RedirectAudio is null, "CLI overrides");
        Check(defaults.Width is null && defaults.Height is null, "CLI resolution default");
        HostOptions options = HostOptions.Parse(["--normal-startup", "--interactive", "--connect-timeout", "30", "--audio"]);
        Check(options.SuppressStartup == false && options.ViewOnly == false && options.ConnectTimeoutSeconds == 30 && options.RedirectAudio == true, "explicit overrides");
        Check(HostOptions.Parse(["--no-audio"]).RedirectAudio == false, "explicit mute override");
        HostSettings customDisplay = new(DesktopWidth: 1680, DesktopHeight: 1050, SmartSizing: false);
        customDisplay.Save(settingsPath);
        Check(HostSettings.Load(settingsPath) == customDisplay, "custom resolution roundtrip");
        foreach (HostSettings invalid in new[] { customDisplay with { DesktopWidth = 639 }, customDisplay with { DesktopHeight = 479 },
            customDisplay with { DesktopWidth = 8193 }, customDisplay with { DesktopHeight = 8193 } })
        {
            try { invalid.Save(settingsPath); throw new Exception("invalid display accepted"); }
            catch (ArgumentException) { }
            Check(HostSettings.Load(settingsPath) == customDisplay, "invalid display overwrote existing file");
        }
        Check(HostOptions.Parse(["--width", "1600", "--height", "900"]) is { Width: 1600, Height: 900 }, "explicit resolution override");
        Check(HostOptions.FitViewportSize(2560, 1440, 3800, 1900) == new Size(2560, 1440), "exact 1:1 viewport fit");
        Check(HostOptions.FitViewportSize(1920, 1080, 1904, 936) == new Size(1664, 936), "aspect-preserving viewport fit");
        return Task.CompletedTask;
    }),
    ("Session Guards & Quoting", async () =>
    {
        foreach (uint forbidden in new[] { 0u, (uint)Process.GetCurrentProcess().SessionId })
        {
            await ExpectError(() => { ChildSessionApplications.RequireChild(forbidden); return Task.CompletedTask; }, "wrong_session");
        }
        string[] quoted = ["", "中文 文件", "trailing\\", "a\\\"b", "$(literal)`value", "two\\\\\"slashes"];
        string[] parsed = Native.Arguments("test.exe " + string.Join(" ", quoted.Select(CommandLine.Quote)));
        Check(parsed.Skip(1).SequenceEqual(quoted), "Windows quoting mismatch");

        uint current = Math.Max(1, (uint)Process.GetCurrentProcess().SessionId);
        string allowedExe = SmokePaths.Built(root, "Cli", "alongdeskctl");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
        using Process worker = Start(SmokePaths.Built(root, "Worker", "alongdesk-worker"), "--host-session", current.ToString(), "--session", current.ToString(),
            "--instance", Guid.NewGuid().ToString("N"), "--channel", Protocol.WorkerChannelPrefix + Guid.NewGuid().ToString("N"), "--allow-exe", allowedExe,
            "--owner-process", Environment.ProcessId.ToString(), "--owner-started", Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks.ToString());
        string error = await worker.StandardError.ReadToEndAsync(limit.Token);
        await worker.WaitForExitAsync(limit.Token);
        Check(worker.ExitCode == 1 && error.Contains("wrong_session"), "worker failed to reject parent desktop");
    }),
    ("Settings UI Bilingual", () =>
    {
        LanguageSmoke.Run(uiPreview);
        return Task.CompletedTask;
    }),
    ("WorkerClient Pipe & Non-Destructive Cancel", async () =>
    {
        using MockHost mock = new();
        Task server = mock.RunAsync();
        try
        {
            string allowedExe = SmokePaths.Built(root, "Cli", "alongdeskctl");
            WorkerClient remote = new(mock.HostId, Environment.ProcessPath!, [allowedExe]);
            using CancellationTokenSource testLimit = new(TimeSpan.FromSeconds(30));
            await ExpectError(() => remote.StartAsync(SmokeJson(new { instanceId = "stale", sessionId = mock.ChildId }), testLimit.Token), "session_changed");
            Check(mock.Launches == 0, "stale start caused launch");
            JsonElement started = SmokeJson(await remote.StartAsync(SmokeJson(new { instanceId = mock.InstanceId, sessionId = mock.ChildId }), testLimit.Token));
            string desktopId = started.GetProperty("desktopId").GetString()!;
            Check(mock.Launches == 1, "executor startup count");
            WorkerResult capture = await remote.CallAsync("window.capture", SmokeJson(new { desktopId }), testLimit.Token);
            Check(capture.Image is not null && capture.Image.SequenceEqual(MockHost.Png), "PNG bytes did not traverse local file return");
            mock.BreakCapturePath = true;
            await ExpectError(() => remote.CallAsync("window.capture", SmokeJson(new { desktopId }), testLimit.Token), "invalid_capture");
            mock.BreakCapturePath = false;
            await ExpectError(() => remote.CallAsync("input.click", SmokeJson(new { desktopId, captureId = "test", x = 1, y = 1 }), testLimit.Token), "focus_changed");
            Check(mock.Inputs == 1, "failed input was replayed");
            await remote.CallAsync("input.type", SmokeJson(new { desktopId, captureId = "test", text = new string('中', 4000) }), testLimit.Token);

            Task<WorkerResult> waitingTask = remote.CallAsync("window.wait", SmokeJson(new { desktopId, titleContains = "never", timeoutSeconds = 90 }), testLimit.Token);
            while (mock.Waits == 0) await Task.Delay(20, testLimit.Token);
            Stopwatch stopTime = Stopwatch.StartNew();
            JsonElement stopped = SmokeJson(await remote.StopAsync(SmokeJson(new { desktopId })));
            Check(stopped.GetProperty("stopped").GetBoolean() && mock.Stops == 1, "stop not acknowledged");
            try { await waitingTask; throw new Exception("stopped wait succeeded"); }
            catch (ApiException error) { Check(error.Code is "timeout" or "worker_stopped", error.Code); }
            Check(stopTime.Elapsed < TimeSpan.FromSeconds(3), "stop waited for original 90 second timeout");

            JsonElement again = SmokeJson(await remote.StartAsync(SmokeJson(new { instanceId = mock.InstanceId, sessionId = mock.ChildId }), testLimit.Token));
            string nextDesktop = again.GetProperty("desktopId").GetString()!;
            using (CancellationTokenSource cancelRead = new())
            {
                Task<WorkerResult> cancelledWait = remote.CallAsync("window.wait", SmokeJson(new { desktopId = nextDesktop, titleContains = "never", timeoutSeconds = 90 }), cancelRead.Token);
                while (mock.Waits < 2) await Task.Delay(20, testLimit.Token);
                cancelRead.Cancel();
                try { await cancelledWait; throw new Exception("cancelled wait succeeded"); }
                catch (OperationCanceledException) { }
                Check(mock.Cancels == 1 && mock.Stops == 1, "read-only cancellation killed worker instead of using worker.cancel");
                await remote.CallAsync("window.list", SmokeJson(new { desktopId = nextDesktop }), testLimit.Token);
            }
            using (CancellationTokenSource cancelMutate = new())
            {
                Task<WorkerResult> cancelledDrag = remote.CallAsync("input.drag", SmokeJson(new { desktopId = nextDesktop, captureId = "c", x = 1, y = 1, endX = 10, endY = 10, durationMs = 4500 }), cancelMutate.Token);
                while (mock.Waits < 3) await Task.Delay(20, testLimit.Token);
                cancelMutate.Cancel();
                try { await cancelledDrag; throw new Exception("cancelled drag succeeded"); }
                catch (OperationCanceledException) { }
                Check(mock.Stops == 2, "mutating cancellation did not stop worker");
            }

            mock.Ready = false;
            using Process cli = Start(SmokePaths.Built(root, "Cli", "alongdeskctl"), "--host-session", mock.HostId.ToString(), "session.wait", "--timeout", "1");
            string? response = await cli.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await cli.WaitForExitAsync(testLimit.Token);
            JsonElement result = JsonSerializer.Deserialize<JsonElement>(response!);
            Check(cli.ExitCode == 1 && result.GetProperty("error").GetProperty("code").GetString() == "timeout", "CLI wait timeout");
            Check(mock.Launches == 2 && mock.Stops == 2, "CLI wait mutated lifecycle");
        }
        finally { mock.Dispose(); await server; }
    }),
    ("FeatureSmoke", () => FeatureSmoke.RunAsync(root)),
    ("ReliabilitySmoke", () => ReliabilitySmoke.RunAsync(root)),
    ("ElementSmoke", ElementSmoke.RunAsync),
    ("ClientSmoke", async () => { await ClientSmoke.RunAsync(); await ClientSmoke.LifecycleAsync(); }),
    ("CancellationSmoke", () => CancellationSmoke.RunAsync(temporary)),
    ("DiagnosticSmoke", () => DiagnosticSmoke.RunAsync(root, temporary)),
    ("V09Smoke", () => V09Smoke.RunAsync(root, temporary))
];

try
{
    var selected = string.IsNullOrWhiteSpace(filter)
        ? suites
        : suites.Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
    if (selected.Length == 0)
    {
        Console.Error.WriteLine($"No suites matched filter: {filter}");
        return 1;
    }

    int passedCount = 0;
    List<(string Name, Exception Error)> failures = [];
    Stopwatch total = Stopwatch.StartNew();
    foreach (var suite in selected)
    {
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            await suite.Run();
            passedCount++;
            Console.WriteLine($"[PASS] {suite.Name} ({sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception error)
        {
            failures.Add((suite.Name, error));
            Console.Error.WriteLine($"[FAIL] {suite.Name} ({sw.ElapsedMilliseconds} ms): {error.Message}");
        }
    }

    Console.WriteLine($"{passedCount}/{selected.Length} suites passed in {total.ElapsedMilliseconds} ms. No real Child Session, registry changes, or desktop input used.");
    return failures.Count == 0 ? 0 : 1;
}
finally
{
    string resolved = Path.GetFullPath(temporary);
    if (Path.GetDirectoryName(resolved) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
        Path.GetFileName(resolved).StartsWith("AlongDeskTests-", StringComparison.Ordinal))
        Directory.Delete(resolved, recursive: true);
}

internal static class SmokePaths
{
    public static string Built(string root, string project, string name)
    {
        if (Environment.GetEnvironmentVariable("ALONGDESK_TEST_BUNDLE") is { Length: > 0 } bundle)
            return Path.Combine(Path.GetFullPath(bundle), name + ".exe");
        string config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Debug" : "Release";
        string tfm = project == "Worker" ? "net10.0-windows10.0.19041.0" : "net10.0-windows";
        string primary = Path.Combine(root, "src", project, "bin", config, tfm, name + ".exe");
        if (File.Exists(primary)) return primary;
        string fallback = Path.Combine(root, "src", project, "bin", config == "Debug" ? "Release" : "Debug", tfm, name + ".exe");
        return File.Exists(fallback) ? fallback : primary;
    }
}

internal static class Native
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
    public static string[] Arguments(string command)
    {
        IntPtr argv = CommandLineToArgvW(command, out int count);
        if (argv == IntPtr.Zero) throw new Exception("CommandLineToArgvW failed");
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(argv); }
    }
}
