using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal enum SeatCommand { Stop, Release, Move, Button, Wheel, Key, Volume, Batch, Receipt, Launch, Preview, Relative, Display, DisplayResult, ManualFailed, Benchmark, Recording }
internal sealed record DisplayRequest(int Width, int Height, int Hz);
internal sealed record DisplayReply(int Error, FullDisplay Mode);

internal readonly record struct SeatEvent(SeatCommand Kind, int A, int B = 0, int X = 0, int Y = 0);
internal sealed record SeatReceipt(int Sequence, int Executed, int[] HeldKeys, int[] HeldButtons, string? ErrorCode)
{
    public bool InputReleased => HeldKeys.Length == 0 && HeldButtons.Length == 0;
    internal object Result() => new
    {
        forwarded = ErrorCode == null, transport = "rdp", effectiveTransport = "sendInput", sessionRoute = "full",
        inputReleased = InputReleased, heldKeys = HeldKeys.Length, heldButtons = HeldButtons.Length, receipt = this
    };
}

internal readonly record struct FullDisplay(int Width, int Height, int RefreshHz, int OriginX, int OriginY, int Orientation)
{
    internal bool Matches(int width, int height, int hz) => Width == width && Height == height && RefreshHz == hz;
}

internal static class FullTransport
{
    internal static string PipeName(string root) => "AlongDesk-" + Path.GetFileName(root);
    [DllImport("kernel32.dll")] internal static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] internal static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    internal static byte[] Frame<T>(SeatCommand op, int sequence, T data)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(data, Protocol.Json);
        return [.. Packet((int)op, sequence, body.Length), .. body];
    }

    internal static async Task<T> BodyAsync<T>(Stream stream, int length, CancellationToken token = default)
    {
        if (length is < 1 or > 16384) throw new IOException("Invalid Seat frame.");
        byte[] bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, token);
        return JsonSerializer.Deserialize<T>(bytes, Protocol.Json) ?? throw new IOException("Empty Seat frame.");
    }

    internal static int Button(int index, bool up) => index switch
    {
        0 or 1 or 2 => (up ? 4 : 2) << (index * 2),
        3 or 4 => (up ? 256 : 128) | ((index - 2) << 16),
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    internal static byte[] Packet(params int[] words) => MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
    internal static async Task<int[]> ReadAsync(Stream stream, int count, CancellationToken token = default)
    {
        byte[] bytes = new byte[count * sizeof(int)];
        await stream.ReadExactlyAsync(bytes, token);
        return MemoryMarshal.Cast<byte,int>(bytes).ToArray();
    }
}

// Both apphosts load only the fixed native payload beside the release or in the source build output.
// Process-lifetime P/Invoke bindings must not pin DLLs in the per-login directory.
internal static class FullNative
{
    internal static readonly string Source = Resolve();
    private static string Resolve()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "HeadlessSession", "out");
        var project = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Parent?.Parent;
        if (!Directory.Exists(dir) && project?.Parent?.Name == "src" && project.Name is "Host" or "Worker")
            dir = Path.Combine(project.Parent.Parent!.FullName, "HeadlessSession", "out");
        return dir;
    }

    static FullNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(FullNative).Assembly, (name, _, _) => name switch
        {
            "FullHost.dll" => NativeLibrary.Load(Path.Combine(Source, name)),
            "WinPcmFork.dll" => NativeLibrary.Load(Path.Combine(Source, "Audio", name)),
            _ => 0
        });
    }

    internal static int Probe()
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Source, "FullHost.dll"), out var module)) return 70;
        try
        {
            foreach (string name in new[] { "CheckFullSupport", "CanRecoverConsoleAudio", "UnregisterLegacyAudio", "PrepareLogin", "DiscardLogin", "RunDesktopInDirectory",
                "WaitForDisplayMode", "ApplyDisplayMode", "StartFullMute", "StopFullMute" })
                if (!NativeLibrary.TryGetExport(module, name, out _)) return 71;
            return CheckFullSupport();
        }
        finally { NativeLibrary.Free(module); }
    }
    [DllImport("FullHost.dll")] private static extern int CheckFullSupport();
    [DllImport("FullHost.dll")] internal static extern bool CanRecoverConsoleAudio(uint previous);
    [DllImport("FullHost.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int PrepareLogin(string password, out nint pending);
    [DllImport("FullHost.dll")] internal static extern int DiscardLogin(nint pending);
    [DllImport("FullHost.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RunDesktopInDirectory(nint pending, string root);
    [DllImport("FullHost.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RunDesktopInDirectoryEx(nint pending, string root, out int serviceError);

    internal static int RunDesktop(nint pending, string root, out int serviceError)
    {
        try { return RunDesktopInDirectoryEx(pending, root, out serviceError); }
        catch (EntryPointNotFoundException) { serviceError = 0; return RunDesktopInDirectory(pending, root); }
    }
    internal static int WaitForDisplay(int session, int width, int height, int hz, out FullDisplay display) =>
        WaitForDisplayMode(session, width, height, hz, out display);
    [DllImport("FullHost.dll")] internal static extern int ApplyDisplayMode(int session, int width, int height, int hz, out FullDisplay display);
    [DllImport("FullHost.dll")] private static extern int WaitForDisplayMode(int session, int width, int height, int hz, out FullDisplay display);
    [DllImport("FullHost.dll")] internal static extern nint StartFullMute(int session);
    [DllImport("FullHost.dll")] internal static extern uint StopFullMute(nint monitor);
}
