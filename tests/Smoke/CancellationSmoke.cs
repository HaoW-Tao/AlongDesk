using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using AlongDesk;

internal static class CancellationSmoke
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task RunAsync(string temporary)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(25));
        using (StreamReader lines = new(new MemoryStream(Encoding.UTF8.GetBytes("request\ncancel\n"))))
        {
            Check(await Protocol.ReadLineAsync(lines, deadline.Token) == "request" &&
                await Protocol.ReadLineAsync(lines, deadline.Token) == "cancel", "coalesced line was discarded");
        }
        Stopwatch connectElapsed = Stopwatch.StartNew();
        try
        {
            await new PipeClient((uint)Random.Shared.Next(4000000, 5000000)).CallAsync("session.status", new { }, deadline.Token);
            throw new Exception("Missing host pipe succeeded");
        }
        catch (ApiException error)
        {
            Check(error.Code == "host_not_running", $"Expected host_not_running, got {error.Code}");
            Check(connectElapsed.Elapsed < TimeSpan.FromSeconds(3), $"Missing host pipe waited too long: {connectElapsed.Elapsed}");
        }
        using (CancellationTokenSource alreadyCancelled = new())
        {
            alreadyCancelled.Cancel();
            try
            {
                await new PipeClient((uint)Random.Shared.Next(4000000, 5000000)).CallAsync("session.status", new { }, alreadyCancelled.Token);
                throw new Exception("Cancelled pipe call succeeded");
            }
            catch (OperationCanceledException) when (alreadyCancelled.IsCancellationRequested) { }
        }
        uint hostId = (uint)Random.Shared.Next(2000000, 3000000);
        TaskCompletionSource entered = Signal(), cancelled = Signal();
        using PipeApiServer server = new(Protocol.PipeName(hostId), async (request, _, token) =>
        {
            entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException)
            {
                cancelled.TrySetResult();
                if (request.Params.TryGetProperty("committed", out JsonElement committed) && committed.GetBoolean())
                    return new { processId = 42, state = "running", cancellationRequested = true };
                throw;
            }
            throw new Exception("Unexpected dispatch completion");
        }, new DiagnosticLog("host", Path.Combine(temporary, "cancel-logs")));
        Task serving = server.RunAsync();
        try
        {
            foreach (bool committed in new[] { false, true })
            {
                entered = Signal(); cancelled = Signal();
                using CancellationTokenSource caller = new();
                Task<JsonElement> call = new PipeClient(hostId).CallAsync("process.launch", new { committed }, caller.Token);
                await entered.Task.WaitAsync(deadline.Token);
                caller.Cancel();
                if (committed)
                {
                    JsonElement result = await call.WaitAsync(deadline.Token);
                    Check(result.GetProperty("processId").GetInt32() == 42 && result.GetProperty("cancellationRequested").GetBoolean(), "committed launch result lost");
                }
                else
                {
                    try { await call.WaitAsync(deadline.Token); throw new Exception("Pending launch ignored cancellation"); }
                    catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
                }
                await cancelled.Task.WaitAsync(deadline.Token);
            }
            foreach (bool coalesced in new[] { false, true })
            {
                entered = Signal(); cancelled = Signal();
                using NamedPipeClientStream pipe = new(".", Protocol.PipeName(hostId), PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(deadline.Token);
                using (StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                    await writer.WriteAsync(Json(new { id = "disconnect", method = "process.launch", @params = new { } }).GetRawText() + "\n" + (coalesced ? "cancel\n" : ""));
                if (coalesced)
                {
                    using StreamReader reader = new(pipe, Encoding.UTF8, leaveOpen: true);
                    JsonElement response = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, deadline.Token));
                    Check(response.GetProperty("error").GetProperty("code").GetString() == "operation_cancelled", "coalesced cancellation not observed");
                }
                else { await entered.Task.WaitAsync(deadline.Token); pipe.Dispose(); }
                await cancelled.Task.WaitAsync(deadline.Token);
            }
        }
        finally { server.Dispose(); await serving; }
        Console.WriteLine("PASS real pipe cancellation acknowledgement, committed result, disconnect and coalesced framing");

        uint session = (uint)Process.GetCurrentProcess().SessionId;
        string marker = Path.Combine(temporary, "must-not-launch.txt");
        string name = "AlongDesk-Launch-" + Guid.NewGuid().ToString("N");
        using (NamedPipeServerStream pipe = ProcessLaunchService.CreatePipe(name))
        {
            Task<int> helper = LaunchHelper.RunAsync(name, session);
            await pipe.WaitForConnectionAsync(deadline.Token);
            using StreamReader reader = new(pipe, Encoding.UTF8, leaveOpen: true);
            using (StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                await writer.WriteLineAsync(Json(new LaunchRequest(Environment.ProcessPath!, "--launch-marker " + CommandLine.Quote(marker),
                    AppContext.BaseDirectory, Json(new { }), session)).GetRawText());
            JsonElement prepared = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, deadline.Token));
            Check(prepared.GetProperty("result").GetProperty("prepared").GetBoolean(), "helper skipped preparation");
            pipe.Dispose();
            Check(await helper.WaitAsync(deadline.Token) == 1 && !File.Exists(marker), "uncommitted helper started target");
        }

        using ProcessLaunchService launches = new();
        using CancellationTokenSource cancel = new();
        name = "AlongDesk-Launch-" + Guid.NewGuid().ToString("N");
        using (NamedPipeServerStream pipe = ProcessLaunchService.CreatePipe(name))
        {
            Task helper = Task.Run(async () =>
            {
                using NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(deadline.Token);
                using StreamReader reader = new(client, Encoding.UTF8, leaveOpen: true);
                using StreamWriter writer = new(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                await Protocol.ReadLineAsync(reader, deadline.Token);
                await writer.WriteLineAsync(Json(new ApiResponse("launch", true, new { prepared = true }, null)).GetRawText());
                Check(await Protocol.ReadLineAsync(reader, deadline.Token) == "start", "missing launch commitment");
                cancel.Cancel();
                ProcessStartInfo info = new(Environment.ProcessPath!, "--process-fixture") { UseShellExecute = false, CreateNoWindow = true };
                info.Environment["ALONGDESK_TEST_VALUE"] = "child-only";
                using Process process = Process.Start(info)!;
                await writer.WriteLineAsync(Json(new ApiResponse("launch", true, new LaunchedProcess(process.Id, process.StartTime.ToUniversalTime().Ticks), null)).GetRawText());
                Check(await Protocol.ReadLineAsync(reader, deadline.Token) == "tracked", "cancelled committed process was not tracked");
                await process.WaitForExitAsync(deadline.Token);
            });
            await pipe.WaitForConnectionAsync(deadline.Token);
            JsonElement tracked = Json((await launches.CompleteHandshakeAsync(new(Environment.ProcessPath!, "", AppContext.BaseDirectory,
                Json(new { }), session), pipe, cancel.Token))!);
            Check(tracked.GetProperty("cancellationRequested").GetBoolean(), "committed launch lost cancellation flag");
            JsonElement exited = Json((await launches.GetAsync(Json(new { processToken = tracked.GetProperty("processToken").GetString(), timeoutSeconds = 5 }), true, deadline.Token))!);
            Check(exited.GetProperty("exitCode").GetInt32() == 37, "committed process was killed or lost");
            await helper.WaitAsync(deadline.Token);
        }
        Console.WriteLine("PASS helper preparation without launch, commit cancellation and retained actual process/exit code");
    }
}
