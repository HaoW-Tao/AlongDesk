using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

// Each helper serves a single source query or a single take. The Host owns its control pipe
// independently of the caller, the viewer, and any automation binding.
internal sealed class RecordingSession(SessionTarget target, string worker)
{
    public Guid Ticket { get; } = Guid.NewGuid();
    public JsonElement? Current { get; private set; }
    private readonly TaskCompletionSource<object?> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<object?> Ready => _ready.Task;
    public void Stop() => _stop.TrySetResult();

    public async Task<object?> RunAsync(RecordingOptions? options, CancellationToken cancellation = default)
    {
        using var pipe = ProcessLaunchService.CreatePipe(RecordingOptions.PipeName(Ticket));
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        startup.CancelAfter(TimeSpan.FromSeconds(Protocol.LaunchTimeoutSeconds));
        await ChildSessionProcessLauncher.ConnectAsync(target, worker,
            $"--recording {target.Id} {Ticket:N} {Environment.ProcessId}", Path.GetDirectoryName(worker)!, false,
            pipe, SeatCommand.Recording, Ticket, startup.Token);
        if (!PipeApiServer.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint id) || id != target.Id ||
            !FullTransport.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid)) throw SessionCoordinator.Changed();
        using var peer = Process.GetProcessById(pid);
        if (!string.Equals(peer.MainModule?.FileName, worker, StringComparison.OrdinalIgnoreCase))
            throw SessionCoordinator.Changed();

        using StreamReader reader = new(pipe, Encoding.UTF8, false, leaveOpen: true);
        using StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        await writer.WriteLineAsync(JsonSerializer.Serialize(options, Protocol.Json));
        bool sent = false;
        for (;;)
        {
            var reading = Protocol.ReadLineAsync(reader, cancellation, Protocol.MaxDirectPipeCharacters);
            if (options != null && !sent && await Task.WhenAny(reading, _stop.Task) == _stop.Task)
            {
                sent = true;
                await writer.WriteLineAsync("stop");
            }
            using var response = JsonDocument.Parse(await reading);
            var message = response.RootElement;
            if (!message.GetProperty("ok").GetBoolean()) throw ApiException.Read(message.GetProperty("error"));
            var result = message.GetProperty("result").Clone();
            if (options == null) return result;
            Current = result;
            string? state = result.GetProperty("status").GetString();
            if (state == "recording") _ready.TrySetResult(result);
            if (state is "completed" or "failed")
            {
                await peer.WaitForExitAsync();
                return result;
            }
        }
    }

    public void Finish(Exception? error)
    {
        if (error != null) _ready.TrySetException(error);
        else _ready.TrySetResult(Current);
    }
}
