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
    private static extern int CaptureDesktop(string name, long adapter, Stopped stopped);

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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || hostPid.HasValue && hostPid != pid) return 3;
        var status = new PipeClient(host).CallAsync("session.status", new { previewChannel = hostPid.HasValue ? channel : null },
            timeout.Token).GetAwaiter().GetResult();
        if (status.GetProperty("childSessionId").GetUInt32() != child || status.GetProperty("hostProcessId").GetUInt32() != pid ||
            !hostPid.HasValue && !status.GetProperty("ready").GetBoolean()) return 3;
        byte[] request = new byte[9];
        pipe.ReadExactly(request);
        using var dc = Graphics.FromHwnd(IntPtr.Zero);
        IntPtr hdc = dc.GetHdc();
        int hz = GetDeviceCaps(hdc, 116); // VREFRESH
        dc.ReleaseHdc(hdc);
        pipe.Write(BitConverter.GetBytes(hz));
        var stop = pipe.ReadAsync(new byte[1]).AsTask();
        string name = @"Global\AlongDesk-" + channel;
        long luid = BitConverter.ToInt64(request);
        if (request[8] == 2)
        {
            if (luid is not (60 or 120 or 144 or 240)) return 2;
            // Return timestamps after drawing so pipe writes never pace the source.
            List<double> timestamps = [];
            int result = DrawBenchmark((int)luid, () => stop.IsCompleted, (time, _) => timestamps.Add(time));
            if (stop.IsCompletedSuccessfully && stop.Result != 0)
            {
                pipe.Write(BitConverter.GetBytes(result));
                pipe.Write(BitConverter.GetBytes(timestamps.Count));
                pipe.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(timestamps)));
            }
            return result;
        }
        int hr = Task.Run(() => request[8] == 1
            ? CaptureDxgi(name, luid, () => stop.IsCompleted)
            : CaptureDesktop(name, luid, () => stop.IsCompleted)).GetAwaiter().GetResult();
        if (!stop.IsCompleted) pipe.Write(BitConverter.GetBytes(hr));
        return hr;
    }

    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int index);
}
