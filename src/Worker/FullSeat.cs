using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AlongDesk;

internal static class FullSeat
{
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, ref SessionInput.Native input, int size);

    // The authenticated Host supplies only the ticket. No path or arbitrary command crosses this pipe.
    internal static void StartHelper(SeatCommand kind, Guid ticket, int id, Process host)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return;
        string args = kind switch
        {
            SeatCommand.Launch => $"--launch-helper AlongDesk-Launch-{ticket:N} {id}",
            SeatCommand.Recording => $"--recording {id} {ticket:N} {host.Id}",
            SeatCommand.Benchmark => $"--rdp-preview {host.SessionId} {id} {ticket:N}",
            SeatCommand.Preview => $"--rdp-preview {host.SessionId} {id} {ticket:N} {host.Id}",
            _ => throw new ArgumentException("Invalid helper.")
        };
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args)
                { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception) { /* No handshake. Host times out without committing. */ }
    }

    internal static async Task<int> PointerAsync(int id, Guid ticket, int owner)
    {
        using var self = Process.GetCurrentProcess();
        if (id <= 0 || self.SessionId != id || id == FullTransport.WTSGetActiveConsoleSessionId()) return 142;
        using var pipe = new NamedPipeClientStream(".", $"AlongDesk-Pointer-{ticket:N}", PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(8000);
        if (!FullTransport.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) || pid != owner) return 142;
        using var host = Process.GetProcessById(pid);
        if (host.SessionId == id) return 142;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var status = await new PipeClient((uint)host.SessionId).CallAsync("session.status", new { }, timeout.Token);
        if (status.GetProperty("hostProcessId").GetInt32() != pid || status.GetProperty("childSessionId").GetInt32() != id ||
            status.GetProperty("sessionRoute").GetString() != "rdp") return 142;
        var input = new SessionInput(e => SendInput(1, ref e, Marshal.SizeOf<SessionInput.Native>()) == 1, 1, 1);
        try
        {
            while (input.Failed == 0)
            {
                int[] p = await FullTransport.ReadAsync(pipe, 3);
                switch ((SeatCommand)p[0])
                {
                    case SeatCommand.Button: input.Button(p[1]); break;
                    case SeatCommand.Wheel: input.Wheel(p[1], p[2] != 0); break;
                    case SeatCommand.Relative: input.Relative(p[1], p[2]); break;
                    default: return 143;
                }
            }
            return 143;
        }
        catch (EndOfStreamException) { return 0; }
        finally { input.Release(); }
    }

    public static async Task<int> RunAsync(int id, string root)
    {
        using var self = Process.GetCurrentProcess();
        var runs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlongDesk", "FullRuns");
        if (id <= 0 || self.SessionId != id || id == FullTransport.WTSGetActiveConsoleSessionId() ||
            !string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), runs, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(root) is not ['F','u','l','l','-', .. var suffix] || !Guid.TryParseExact(suffix,"N",out _)) return 142;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using var pipe = new NamedPipeClientStream(".", FullTransport.PipeName(root), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(8000);
        if (!FullTransport.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) ||
            File.ReadAllText(Path.Combine(root,"host.id")) != pid.ToString()) return 142;
        using var host = Process.GetProcessById(pid);
        if (host.SessionId != FullTransport.WTSGetActiveConsoleSessionId()) return 142;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var request = await FullTransport.ReadAsync(pipe, 3, limit.Token);
        int rc = FullNative.WaitForDisplay(id, request[0], request[1], request[2], out var mode);
        if (rc != 0) return rc;
        string device = Path.Combine(root, "desktop-audio");
        bool routed = File.Exists(device), muted = !File.Exists(Path.Combine(root, "keep-full-audio"));
        nint monitor = !routed && muted ? FullNative.StartFullMute(id) : 0;
        var owners = new SeatInputs(e => SendInput(1, ref e, Marshal.SizeOf<SessionInput.Native>()) == 1, mode.Width, mode.Height);
        object writeLock = new();
        void Send(byte[] packet) { lock (writeLock) pipe.Write(packet); }
        try
        {
            await pipe.WriteAsync(FullTransport.Packet(id, mode.Width, mode.Height, mode.RefreshHz,
                mode.OriginX, mode.OriginY, mode.Orientation), limit.Token);
            using var mixer = routed ? new DesktopMixer(File.ReadAllText(device), "AlongDesk · Full", muted,
                (gain, mute) => Send(FullTransport.Packet((int)SeatCommand.Volume, BitConverter.SingleToInt32Bits(gain), mute)),
                _ => { }) : null;
            return await DispatchAsync(pipe, id, owners, Send, (kind, ticket) => StartHelper(kind, ticket, id, host));
        }
        finally
        {
            owners.Close();
            if (monitor != 0) FullNative.StopFullMute(monitor);
        }
    }

    internal static async Task<int> DispatchAsync(Stream pipe, int id, SeatInputs owners, Action<byte[]> send, Action<SeatCommand, Guid> start)
    {
        var input = owners.Manual;
        while (true)
        {
            var p = await FullTransport.ReadAsync(pipe, 3);
            int failures = input.Failed;
            switch ((SeatCommand)p[0])
            {
                case SeatCommand.Display:
                    var change = await FullTransport.BodyAsync<DisplayRequest>(pipe, p[2]);
                    int error = FullNative.ApplyDisplayMode(id, change.Width, change.Height, change.Hz, out var actual);
                    if (error == 0) owners.Resize(actual.Width, actual.Height);
                    send(FullTransport.Frame(SeatCommand.DisplayResult, p[1], new DisplayReply(error, actual)));
                    break;
                case SeatCommand.Relative: input.Relative(p[1], p[2]); break;
                case SeatCommand.Batch:
                    var batch = await FullTransport.BodyAsync<SeatEvent[]>(pipe, p[2]);
                    send(FullTransport.Frame(SeatCommand.Receipt, p[1], owners.Execute(p[1], batch)));
                    break;
                case SeatCommand.Launch:
                case SeatCommand.Recording:
                case SeatCommand.Benchmark:
                case SeatCommand.Preview:
                    var ticket = await FullTransport.BodyAsync<Guid>(pipe, p[2]);
                    start((SeatCommand)p[0], ticket);
                    break;
                case SeatCommand.Stop: return 0;
                case SeatCommand.Release: input.Release(); break;
                case SeatCommand.Move: input.Move(p[1], p[2]); break;
                case SeatCommand.Button: input.Button(p[1]); break;
                case SeatCommand.Wheel: input.Wheel(p[1], p[2] != 0); break;
                case SeatCommand.Key: input.Key(p[1], p[2], 0); break;
                default: return 143;
            }
            if (input.Failed != failures) send(FullTransport.Packet((int)SeatCommand.ManualFailed, 0, 0));
        }
    }
}
