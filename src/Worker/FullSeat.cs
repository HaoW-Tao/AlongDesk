using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AlongDesk;

internal static class FullSeat
{
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, ref SessionInput.Native input, int size);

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
        var input = new SessionInput(e => SendInput(1, ref e, Marshal.SizeOf<SessionInput.Native>()) == 1, mode.Width, mode.Height);
        try
        {
            await pipe.WriteAsync(FullTransport.Packet(id, mode.Width, mode.Height, mode.RefreshHz,
                mode.OriginX, mode.OriginY, mode.Orientation), limit.Token);
            using var mixer = routed ? new DesktopMixer(File.ReadAllText(device), "AlongDesk · Full", muted,
                (gain, mute) => pipe.Write(FullTransport.Packet((int)SeatCommand.Volume, BitConverter.SingleToInt32Bits(gain), mute)),
                _ => { }) : null;
            while (true)
            {
                var p = await FullTransport.ReadAsync(pipe, 3);
                switch ((SeatCommand)p[0])
                {
                    case SeatCommand.Stop: return 0;
                    case SeatCommand.Release: input.Release(); break;
                    case SeatCommand.Move: input.Move(p[1], p[2]); break;
                    case SeatCommand.Button: input.Button(p[1]); break;
                    case SeatCommand.Wheel: input.Wheel(p[1], p[2] != 0); break;
                    case SeatCommand.Key: input.Key(p[1], p[2], 0); break;
                    default: return 143;
                }
            }
        }
        finally
        {
            input.Release();
            if (monitor != 0) FullNative.StopFullMute(monitor);
        }
    }
}
