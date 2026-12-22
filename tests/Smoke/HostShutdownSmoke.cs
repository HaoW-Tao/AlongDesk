using AlongDesk;
using System.Text;

internal static class HostShutdownSmoke
{
    private static async Task Expect(Task operation, string code)
    {
        try { await operation.WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("expected " + code); }
        catch (ApiException e) when (e.Code == code) { }
    }
    public static async Task RunAsync()
    {
        using var stopping = new CancellationTokenSource();
        Action? queued = null;
        bool executed = false;
        var waiting = UiDispatch.PostAsync(a => queued = a, () => executed = true, stopping.Token, default);
        stopping.Cancel();
        await Expect(waiting, "host_stopping");
        queued!();
        await Expect(UiDispatch.PostAsync(_ => executed = true, () => null, stopping.Token, default), "host_stopping");
        await Expect(UiDispatch.PostAsync(_ => throw new ObjectDisposedException("window"), () => null, default, default), "host_stopping");
        if (executed) throw new Exception("stale work executed");

        using var shutdown = new CancellationTokenSource();
        var committed = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var launch = UiDispatch.PostAsync(a => a(), () => committed.Task, shutdown.Token, default);
        shutdown.Cancel();
        committed.SetResult(42);
        if (!Equals(await launch, 42)) throw new Exception("committed launch lost");

        uint session = (uint)Random.Shared.Next(100000000, int.MaxValue);
        string name = Protocol.PipeName(session);
        var client = new PipeClient(session);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var posted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PipeApiServer server = null!;
        using (server = new PipeApiServer(name, (_, _, cancel) =>
            UiDispatch.PostAsync(_ => posted.SetResult(), () => null, server.Stopping, cancel), DiagnosticLog.Host))
        {
            var loop = server.RunAsync();
            var reply = client.CallAsync("session.status", new { }, deadline.Token);
            await posted.Task.WaitAsync(deadline.Token);
            await server.StopAsync().WaitAsync(deadline.Token);
            await Expect(reply, "host_stopping");
            await loop;
        }
        var pipe = PipeApiServer.CreateSameUserPipe(name);
        var accept = pipe.WaitForConnectionAsync(deadline.Token);
        var eof = client.CallAsync("session.status", new { }, deadline.Token);
        await accept;
        using (var reader = new StreamReader(pipe, Encoding.UTF8))
            await reader.ReadLineAsync(deadline.Token);
        await Expect(eof, "host_not_running");
    }
}
