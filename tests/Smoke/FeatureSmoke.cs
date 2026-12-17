using System.Diagnostics;
using System.Text.Json;
using AlongDesk;

internal static class FeatureSmoke
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
    private static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    private static async Task Error(Func<Task> action, string code)
    {
        try { await action(); throw new Exception("Expected " + code); }
        catch (ApiException error) { Check(error.Code == code, error.Code); }
    }
    public static async Task RunAsync(string root)
    {
        EventBuffer events = new("instance");
        Task<object?> pending = events.ReadAsync(Json(new { after = 0, waitMs = 2000 }));
        Check(!pending.IsCompleted, "event read did not wait");
        events.Add("test", new { });
        JsonElement page = Json((await pending)!);
        Check(page.GetProperty("events").GetArrayLength() == 1 && !page.GetProperty("timedOut").GetBoolean(), "event wakeup");
        page = Json((await events.ReadAsync(Json(new { after = 1, waitMs = 20 })))!);
        Check(page.GetProperty("timedOut").GetBoolean(), "bounded event timeout");
        for (int i = 0; i < 140; i++) events.Add("test", new { i });
        page = Json((await events.ReadAsync(Json(new { after = 0 })))!);
        Check(page.GetProperty("truncated").GetBoolean() && page.GetProperty("events").GetArrayLength() == 32, "event retention/page");
        await Error(() => events.ReadAsync(Json(new { instanceId = "old" })), "session_changed");
        await Error(() => events.ReadAsync(Json(new { after = 1000 })), "invalid_cursor");
        Console.WriteLine("PASS event wait/wakeup/timeout, retained pages, instance and cursor checks");

        using ProcessTracker tracker = new();
        ProcessStartInfo start = new(Environment.ProcessPath!, "--process-fixture") { UseShellExecute = false, CreateNoWindow = true };
        string? previous = Environment.GetEnvironmentVariable("ALONGDESK_TEST_VALUE");
        ProcessTracker.ApplyEnvironment(start, Json(new { environment = new { ALONGDESK_TEST_VALUE = "child-only" } }));
        JsonElement launched = Json(tracker.Launch(start, (uint)Process.GetCurrentProcess().SessionId));
        string token = launched.GetProperty("processToken").GetString()!;
        Check(Environment.GetEnvironmentVariable("ALONGDESK_TEST_VALUE") == previous, "environment escaped child process");
        Check(Json(await tracker.GetAsync(Json(new { processToken = token }), false, default)).GetProperty("state").GetString() == "running", "running state");
        JsonElement state = Json(await tracker.GetAsync(Json(new { processToken = token, timeoutSeconds = 1 }), true, default));
        Check(state.GetProperty("timedOut").GetBoolean() && state.GetProperty("state").GetString() == "running", "wait timeout killed process");
        state = Json(await tracker.GetAsync(Json(new { processToken = token, timeoutSeconds = 5 }), true, default));
        Check(state.GetProperty("exitCode").GetInt32() == 37, "exit code / child environment");
        state = Json(await tracker.GetAsync(Json(new { processToken = "unknown" }), false, default));
        Check(state.GetProperty("state").GetString() == "unknown", "unknown process");
        try { ProcessTracker.ApplyEnvironment(start, Json(new { environment = new Dictionary<string, string> { ["bad=name"] = "x" } })); throw new Exception("invalid environment accepted"); }
        catch (ArgumentException) { }
        Console.WriteLine("PASS retained process identity, running/exited/unknown, wait timeout, exit code and child-only environment");

        using MockHost mock = new();
        Task server = mock.RunAsync();
        WorkerClient client = new(mock.HostId, Environment.ProcessPath!, [Environment.ProcessPath!]);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        JsonElement connection = Json(await client.StartAsync(Json(new { instanceId = mock.InstanceId, sessionId = mock.ChildId }), deadline.Token));
        string desktopId = connection.GetProperty("desktopId").GetString()!;
        Task<WorkerResult> waiting = client.CallAsync("window.wait", Json(new { desktopId, titleContains = "never", timeoutSeconds = 90 }), deadline.Token);
        while (mock.Waits == 0) await Task.Delay(20, deadline.Token);
        Check((await client.CallAsync("worker.status", Json(new { desktopId }), deadline.Token)).Result.GetProperty("busy").GetBoolean(), "status blocked by action gate");
        Check((await client.CallAsync("worker.pause", Json(new { desktopId }), deadline.Token)).Result.GetProperty("inputReleased").GetBoolean(), "pause bypass");
        await Error(async () => await waiting, "operation_cancelled");
        await Error(() => client.CallAsync("window.list", Json(new { desktopId }), deadline.Token), "worker_paused");
        await client.CallAsync("worker.resume", Json(new { desktopId }), deadline.Token);
        await client.CallAsync("window.list", Json(new { desktopId }), deadline.Token);
        await client.StopAsync(Json(new { desktopId }));
        mock.Dispose();
        await server;
        Console.WriteLine("PASS client control bypass during action, pause cancellation, paused gate and explicit resume");

        ProcessStartInfo cli = new(SmokePaths.Built(root, "Cli", "alongdeskctl"), "system.inspect")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using Process inspect = Process.Start(cli)!;
        string output = await inspect.StandardOutput.ReadToEndAsync();
        await inspect.WaitForExitAsync();
        JsonElement result = JsonSerializer.Deserialize<JsonElement>(output);
        Check(inspect.ExitCode == 0 && result.GetProperty("result").GetProperty("readOnly").GetBoolean(), "system inspect without host");
        Check(Capabilities.HostMethods.Distinct().Count() == Capabilities.HostMethods.Length &&
            Capabilities.WorkerMethods.Distinct().Count() == Capabilities.WorkerMethods.Length, "duplicate methods");
        Console.WriteLine("PASS standalone system.inspect and unique capability method names");
    }
}
