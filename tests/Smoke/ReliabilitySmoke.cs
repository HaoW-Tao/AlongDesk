using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using AlongDesk;

internal static class ReliabilitySmoke
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
    private static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    public static async Task RunAsync(string root)
    {
        MessageRelay relay = new();
        string channel = Protocol.WorkerChannelPrefix + Guid.NewGuid().ToString("N");
        for (int i = 0; i < MessageRelay.Capacity; i++) relay.Send("ordinary", 1, 2, Json(new { i }));
        try { relay.Send("ordinary", 1, 2, Json(new { })); throw new Exception("queue exceeded capacity"); }
        catch (ApiException error) when (error.Code == "queue_full") { }
        relay.Send(channel, 1, 2, Json(new { method = "worker.pause" }), control: true);
        Check(relay.Receive(channel, 2).Length == 1, "full normal queue blocked control");
        relay.Send(channel + "-reply", 2, 1, Json(new { ok = true }), control: true);
        Check(relay.Receive(channel + "-reply", 1).Length == 1, "full normal queue blocked control reply");
        Check(relay.Clear(channel) == 2 && relay.Receive("ordinary", 2).Length == 8, "channel cleanup touched unrelated messages");
        Console.WriteLine("PASS full ordinary queue preserves control requests/replies and scoped channel cleanup");

        relay.Clear();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        Task<object?> waiting = relay.ReceiveAsync("wake", 2, 2000, deadline.Token);
        Check(!waiting.IsCompleted, "message receive did not wait");
        relay.Send("wake", 1, 2, Json(new { value = 1 }));
        Check(Json((await waiting)!).GetProperty("messages").GetArrayLength() == 1, "waiting receive did not wake");
        Check(Json((await relay.ReceiveAsync("empty", 2, 20))!).GetProperty("messages").GetArrayLength() == 0, "receive timeout");
        relay.Send(channel, 1, 2, Json(new { method = "window.list", deadline = DateTimeOffset.UtcNow.AddMilliseconds(30) }));
        await Task.Delay(60);
        Check(relay.Receive(channel, 2).Length == 0, "expired command survived");
        using (CancellationTokenSource cancel = new())
        {
            Task<object?> cancelled = relay.ReceiveAsync("empty", 2, 2000, cancel.Token);
            cancel.Cancel();
            try { await cancelled; throw new Exception("receive ignored cancellation"); }
            catch (OperationCanceledException) { }
        }
        Console.WriteLine("PASS message long-poll wakeup, bounded timeout, cancellation and expiry");

        ProcessIdentity current = ProcessIdentity.Current();
        Check(current.IsAlive() && !(current with { StartedAt = current.StartedAt + 1 }).IsAlive(), "process identity reused PID");
        WorkerRegistration registration = new(relay, current.SessionId, "instance");
        using Process owner = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--process-fixture")
            { UseShellExecute = false, CreateNoWindow = true })!;
        ProcessIdentity ownerIdentity = new(owner.Id, owner.StartTime.ToUniversalTime().Ticks, current.SessionId);
        registration.Register(Json(new RegisteredWorker(channel, current, ownerIdentity, false, true)), current.SessionId);
        relay.Clear();
        for (int i = 0; i < MessageRelay.Capacity; i++) relay.Send("ordinary", current.SessionId, current.SessionId, Json(new { i }));
        Task<object?> pause = registration.ControlAsync("worker.pause", deadline.Token);
        DesktopMessage control = relay.Receive(channel, current.SessionId).Single();
        string commandId = control.Payload.GetProperty("id").GetString()!;
        relay.Ack(channel, current.SessionId, [control.Id]);
        relay.Send(channel + "-" + commandId, current.SessionId, current.SessionId,
            Json(new ApiResponse(commandId, true, new { paused = true, inputReleased = true }, null)), control: true);
        Check(Json((await pause)!).GetProperty("paused").GetBoolean(), "Host control failed with a full ordinary queue");
        try
        {
            registration.Register(Json(new RegisteredWorker(Protocol.WorkerChannelPrefix + Guid.NewGuid().ToString("N"), current, ownerIdentity, false, true)), current.SessionId);
            throw new Exception("second worker was accepted");
        }
        catch (ApiException error) when (error.Code == "busy") { }
        await owner.WaitForExitAsync(deadline.Token);
        Check(!ownerIdentity.IsAlive() && !Json(registration.Snapshot()).GetProperty("ownerAlive").GetBoolean(), "orphan owner not detected");
        registration.Remove(channel, true);
        Check(registration.Current is null, "worker removal failed");
        using (MockHost failedHost = new() { FailWorkerStartup = true })
        {
            Task server = failedHost.RunAsync();
            WorkerClient client = new(failedHost.HostId, Environment.ProcessPath!, [Environment.ProcessPath!]);
            JsonElement state = Json(new { instanceId = failedHost.InstanceId, sessionId = failedHost.ChildId });
            Stopwatch elapsed = Stopwatch.StartNew();
            try { await client.StartAsync(state, deadline.Token); throw new Exception("dead worker started"); }
            catch (ApiException error) when (error.Code == "worker_stopped") { }
            Check(elapsed.Elapsed < TimeSpan.FromSeconds(3), "dead worker waited for the whole handshake timeout");
            failedHost.FailWorkerStartup = false;
            JsonElement started = Json(await client.StartAsync(state, deadline.Token));
            await client.StopAsync(Json(new { desktopId = started.GetProperty("desktopId").GetString() }));
            failedHost.Dispose();
            await server;
        }
        Console.WriteLine("PASS worker/owner identity, single-owner registration and owner exit detection");

        using ProcessLaunchService launches = new();
        foreach (string argument in new[] { "--quick-fixture", "--process-fixture" })
        {
            JsonElement launched = Json((await Handshake(launches, Environment.ProcessPath!, argument, current.SessionId, deadline.Token))!);
            Check(launched.GetProperty("processId").GetInt32() != Environment.ProcessId, "helper reported itself instead of target");
            JsonElement ended = Json((await launches.GetAsync(Json(new { processToken = launched.GetProperty("processToken").GetString(), timeoutSeconds = 5 }), true, deadline.Token))!);
            Check(ended.GetProperty("state").GetString() == "exited" && ended.GetProperty("exitCode").GetInt32() == 37,
                "launch handshake lost immediate exit or per-process environment");
        }
        try { await Handshake(launches, Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe"), "", current.SessionId, deadline.Token); throw new Exception("missing executable reported success"); }
        catch (ApiException) { }
        string binaryHelper = SmokePaths.Built(root, "Worker", "alongdesk-worker");
        string cli = SmokePaths.Built(root, "Cli", "alongdeskctl");
        JsonElement binaryLaunch = Json((await Handshake(launches, cli, "--help", current.SessionId, deadline.Token, binaryHelper, captureOutput: true))!);
        Check(binaryLaunch.GetProperty("state").GetString() == "exited" && binaryLaunch.GetProperty("exitCode").GetInt32() == 0 &&
            binaryLaunch.GetProperty("streamsComplete").GetBoolean() && !binaryLaunch.GetProperty("outputTruncated").GetBoolean() &&
            binaryLaunch.GetProperty("stdout").GetString()!.Contains("alongdeskctl"), "compiled helper output capture or streamsComplete failed");
        Console.WriteLine("PASS real launch-helper handshake, target identity, fast exit, environment, missing executable and process wait");
    }

    private static async Task<object?> Handshake(ProcessLaunchService launches, string executable, string arguments, uint session, CancellationToken cancellation, string? binaryHelper = null, bool captureOutput = false)
    {
        string name = "AlongDesk-Launch-" + Guid.NewGuid().ToString("N");
        using NamedPipeServerStream pipe = ProcessLaunchService.CreatePipe(name);
        using Process? helperProcess = binaryHelper is null ? null : Process.Start(new ProcessStartInfo(binaryHelper,
            $"--launch-helper {name} {session}") { UseShellExecute = false, CreateNoWindow = true });
        Task helper = helperProcess is null ? LaunchHelper.RunAsync(name, session) : helperProcess.WaitForExitAsync(cancellation);
        await pipe.WaitForConnectionAsync(cancellation);
        try
        {
            return await launches.CompleteHandshakeAsync(new(executable, arguments, AppContext.BaseDirectory,
                Json(new { environment = new { ALONGDESK_TEST_VALUE = "child-only" } }), session, CaptureOutput: captureOutput, WaitSeconds: 10, RequireElevation: true), pipe, cancellation);
        }
        finally { await helper.WaitAsync(cancellation); }
    }
}
