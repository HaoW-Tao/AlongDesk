using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

internal sealed partial class DesktopActions
{
    internal static (object Sources, nint Handle) RecordingSources(int sessionId, string target)
    {
        var desktop = new { windowId = "desktop", bounds = Screen.PrimaryScreen!.Bounds };
        List<object> windows = [];
        nint selected = 0;
        EnumWindows((handle, unused) =>
        {
            if (!IsWindowVisible(handle) || IsIconic(handle) || !GetWindowRect(handle, out var rect) ||
                rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
            GetWindowThreadProcessId(handle, out uint pid);
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.SessionId != sessionId) return true;
                WindowRef window = new(handle, pid, process.StartTime.ToUniversalTime().Ticks);
                windows.Add(new { windowId = window.Id, title = Title(handle), processId = pid,
                    executable = ProcessExecutable(pid), bounds = rect.Rectangle, clientBounds = ClientBounds(window) });
                if (window.Id == target) selected = handle;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception or ApiException or NotSupportedException) { } // Window closed during enumeration.
            return true;
        }, 0);
        if (selected == 0 && target != "desktop")
            throw new ApiException("window_changed", "Refresh recording.sources and select a visible, restored window.");
        return (new { desktop, windows }, selected);
    }
}

internal static class RecordingProcess
{
    public static async Task<int> RunAsync(int sessionId, Guid ticket, int owner)
    {
        using var self = Process.GetCurrentProcess();
        if (sessionId <= 0 || self.SessionId != sessionId || sessionId == FullTransport.WTSGetActiveConsoleSessionId()) return 142;
        using var pipe = new NamedPipeClientStream(".", RecordingOptions.PipeName(ticket), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(8000);
        if (!FullTransport.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) || pid != owner) return 142;
        using var host = Process.GetProcessById(pid);
        if (host.SessionId == sessionId) return 142;

        using StreamReader reader = new(pipe, Encoding.UTF8, false, leaveOpen: true);
        using StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        Task Report(object data) => writer.WriteLineAsync(JsonSerializer.Serialize(new ApiResponse("", true, data, null), Protocol.Json));
        try
        {
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var login = await new PipeClient((uint)host.SessionId).CallAsync("session.status", new { }, startup.Token);
            if (login.GetProperty("hostProcessId").GetInt32() != pid || login.GetProperty("childSessionId").GetInt32() != sessionId)
                return 142;
            var options = JsonSerializer.Deserialize<RecordingOptions>(await Protocol.ReadLineAsync(reader, startup.Token), Protocol.Json);
            var (sources, handle) = DesktopActions.RecordingSources(sessionId, options?.Target ?? "desktop");
            if (options == null) { await Report(sources); return 0; }

            RecordingInput.Ticket = ticket;
            using var stop = new CancellationTokenSource();
            var video = new RecordingVideo(options, handle);
            // A stop line and a lost Host connection both close the same half-open timeline.
            Task command = reader.ReadLineAsync();
            Task run = Task.Run(() => video.RunAsync(stop.Token));
            try
            {
                await Task.WhenAny(video.Ready, command, run);
                if (video.Ready.IsCompletedSuccessfully)
                {
                    while (!run.IsCompleted)
                    {
                        if (command.IsCompleted && !stop.IsCancellationRequested) stop.Cancel();
                        var snapshot = JsonSerializer.SerializeToElement(video.Status(), Protocol.Json);
                        if (snapshot.GetProperty("status").GetString() is "completed" or "failed") break;
                        await Report(snapshot);
                        var tick = Task.Delay(250);
                        if (stop.IsCancellationRequested) await Task.WhenAny(run, tick);
                        else await Task.WhenAny(command, run, tick);
                    }
                }
            }
            finally
            {
                stop.Cancel();
                await run;
            }
            await Report(video.Status());
            return 0;
        }
        catch (Exception error)
        {
            if (pipe.IsConnected) await writer.WriteLineAsync(JsonSerializer.Serialize(Protocol.Failure("", error), Protocol.Json));
            return 1;
        }
    }
}
