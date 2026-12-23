using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

// Separate helper process. No automation registration or input ownership.
internal static class PreviewCapture
{
    private delegate bool Stopped();
    private delegate void Submit(double time, int id);

    [DllImport("AlongDesk.Preview.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern int DrawBenchmark(int fps, Stopped stopped, Submit submit);

    [DllImport("AlongDesk.Preview.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern int CaptureDesktop(string name, long adapter, bool cpu, int width, int height, Stopped stopped);

    [DllImport("AlongDesk.Preview.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern int CaptureDxgi(string name, long adapter, Stopped stopped);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    public static int Run(uint host, uint child, string channel, uint? hostPid = null)
    {
        if (child == 0 || host == child || Process.GetCurrentProcess().SessionId != child ||
            !Guid.TryParseExact(channel, "N", out _)) return 2;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        using NamedPipeClientStream pipe = new(".", "AlongDesk-Preview-" + channel, PipeDirection.InOut, PipeOptions.Asynchronous);
        // The Host creates this one-use pipe before launch. Once it disappears
        // (rapid hide or resize) there can never be another server for this ID.
        try { pipe.Connect(0); }
        catch (TimeoutException) { return 0; }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || hostPid.HasValue && hostPid != pid) return 3;
        var status = new PipeClient(host).CallAsync("session.status", new { previewChannel = hostPid.HasValue ? channel : null },
            timeout.Token).GetAwaiter().GetResult();
        if (status.GetProperty("childSessionId").GetUInt32() != child || status.GetProperty("hostProcessId").GetUInt32() != pid ||
            !hostPid.HasValue && !status.GetProperty("ready").GetBoolean()) return 3;
        var request = PreviewNegotiation.ReadAsync<PreviewRequest>(pipe, timeout.Token).GetAwaiter().GetResult();
        if (request.Kind != (hostPid.HasValue ? "preview" : "benchmark")) return 2;
        var offer = PreviewNegotiation.Probe();
        PreviewNegotiation.WriteAsync(pipe, offer, timeout.Token).AsTask().GetAwaiter().GetResult();
        if (request.Kind == "benchmark")
        {
            if (!PreviewNegotiation.Rates.Contains(request.Fps)) return 2;
            var stop = pipe.ReadAsync(new byte[1]).AsTask();
            // Return timestamps after drawing so pipe writes never pace the source.
            List<double> timestamps = [];
            int result = DrawBenchmark(request.Fps, () => stop.IsCompleted, (time, _) => timestamps.Add(time));
            if (stop.IsCompletedSuccessfully && stop.Result != 0)
            {
                pipe.Write(BitConverter.GetBytes(result));
                pipe.Write(BitConverter.GetBytes(timestamps.Count));
                pipe.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(timestamps)));
            }
            return result;
        }
        var start = PreviewNegotiation.ReadAsync<PreviewStart>(pipe, timeout.Token).GetAwaiter().GetResult();
        if (start.Texture != @"Global\AlongDesk-" + channel) return 3;
        var ended = pipe.ReadAsync(new byte[1]).AsTask();
        int hr = Task.Run(() =>
        {
            if (!start.Path.Dxgi)
                return CaptureDesktop(start.Texture, start.Path.Capture, start.Path.Cpu, offer.Width, offer.Height, () => ended.IsCompleted);
            int result = CaptureDxgi(start.Texture, start.Path.Capture, () => ended.IsCompleted);
            if (result == PreviewNegotiation.AccessLost && !ended.IsCompleted)
            {
                var now = PreviewNegotiation.Probe();
                if (now.Output == offer.Output && now.Orientation == 0 && now.Width == offer.Width && now.Height == offer.Height)
                    result = CaptureDxgi(start.Texture, start.Path.Capture, () => ended.IsCompleted);
            }
            return result;
        }).GetAwaiter().GetResult();
        if (!ended.IsCompleted) pipe.Write(BitConverter.GetBytes(hr));
        return hr;
    }

}
