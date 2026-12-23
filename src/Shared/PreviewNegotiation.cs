using System.Runtime.InteropServices;

namespace AlongDesk;

internal sealed record PreviewRequest(string Kind, int Fps = 0);
internal sealed record PreviewOffer(int Width, int Height, int Hz, int Orientation, long? Output, long[] Cards);
internal sealed record PreviewPath(string Mode, long Viewer, long Capture, bool Cpu = false)
{
    public bool Dxgi => Mode is "dxgi" or "dxgiSync";
}
internal sealed record PreviewStart(PreviewPath Path, string Texture);

internal static class PreviewNegotiation
{
    private const int Version = 2;
    internal const int Unsupported = unchecked((int)0x887A0004);
    internal const int AccessLost = unchecked((int)0x887A0026);
    internal static bool Reprobe(int hr) => hr is AccessLost or unchecked((int)0x887A0005) or unchecked((int)0x887A0007);

    [DllImport("AlongDesk.Preview.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern int ProbePreview([Out] long[] cards, int capacity, out int count, out long output, [Out] int[] mode);

    internal static PreviewOffer Probe()
    {
        var cards = new long[64];
        var mode = new int[5];
        Marshal.ThrowExceptionForHR(ProbePreview(cards, cards.Length, out int count, out long output, mode));
        return new(mode[0], mode[1], mode[2], mode[3], mode[4] != 0 ? output : null, cards[..count]);
    }

    internal static IEnumerable<PreviewPath> Paths(PreviewOffer child, long[] host, string mode, bool full)
    {
        long[] common = child.Cards.Intersect(host).OrderByDescending(c => c == child.Output).ToArray();
        if (mode is "auto" or "dxgi" or "dxgiSync" && child.Output is long output &&
            child.Orientation == 0 && common.Contains(output))
            yield return new(mode == "auto" ? "dxgi" : mode, output, output);
        if (full && mode is "dxgi" or "dxgiSync") yield break;
        foreach (long card in common)
            yield return new(mode == "eco" ? "eco" : "wgc", card, card);
        if (!full) yield break;
        // CPU transfer has no same-adapter requirement. WARP is the last device choice.
        foreach (long viewer in host.Append(long.MinValue))
            foreach (long capture in child.Cards.OrderByDescending(c => c == child.Output).Append(long.MinValue))
                yield return new("wgc", viewer, capture, true);
    }

    internal static readonly int[] Rates = [60,120,144,240,333];
    internal static string[] Modes(bool full, string[]? requested = null)
    {
        string[] all = ["rdp","wgc","dxgi","dxgiSync","eco"];
        string[] modes = requested ?? all;
        if (modes.Distinct().Count() != modes.Length || modes.Except(all).Any())
            throw new ArgumentException("Invalid or duplicate benchmark modes.");
        if (full) modes = modes.Where(m => m is not ("rdp" or "eco")).ToArray();
        if (modes.Length == 0) throw new ArgumentException("Select a supported benchmark mode.");
        return modes;
    }

    // Internal length-prefixed control messages, separate from the public Worker frame stream.
    internal static ValueTask WriteAsync<T>(Stream pipe, T message, CancellationToken token) =>
        pipe.WriteAsync(FullTransport.Frame((SeatCommand)0x56504441, Version, message), token);

    internal static async Task<T> ReadAsync<T>(Stream pipe, CancellationToken token)
    {
        int[] header = await FullTransport.ReadAsync(pipe, 3, token);
        if (header[0] != 0x56504441 || header[1] != Version) throw new IOException("Preview protocol mismatch.");
        return await FullTransport.BodyAsync<T>(pipe, header[2], token);
    }
}

// A successor waits even when the previous panel was cancelled during its own startup.
// Closed is signalled by the owner only after the rendering thread has released its HWND.
internal sealed class PreviewLifetime
{
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal CancellationToken Token => stop.Token;
    internal bool Current => !stop.IsCancellationRequested && !closed.Task.IsCompleted;

    internal async Task StartAsync(Task previous)
    {
        await previous;
        Token.ThrowIfCancellationRequested();
    }
    internal Task StopAsync()
    {
        if (Current) stop.Cancel();
        return closed.Task;
    }
    internal void Closed()
    {
        closed.TrySetResult();
        stop.Dispose();
    }
}
