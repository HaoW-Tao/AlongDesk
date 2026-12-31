using System.Text.Json;

namespace AlongDesk;

internal sealed record RecordingOptions(string Target, int Fps, int MaxHeight, bool CaptureCursor,
    string OutputDirectory, string? Note)
{
    public static string DefaultDirectory => Path.Combine(Protocol.LocalData, "AlongDesk", "recordings");
    internal static string PipeName(Guid ticket) => $"AlongDesk-Recording-{ticket:N}";

    public static RecordingOptions Parse(JsonElement p)
    {
        var options = p.Deserialize<RecordingOptions>(Protocol.Json)!;
        int fps = p.TryGetProperty("fps", out _) ? options.Fps : 60;
        if (fps is < 1 or > 240) throw new ArgumentException("fps must be an integer from 1 to 240.");
        if (options.MaxHeight < 0 || options.MaxHeight % 2 != 0)
            throw new ArgumentException("maxHeight must be 0 or a positive even integer.");
        return options with
        {
            Target = options.Target ?? "desktop", Fps = fps,
            CaptureCursor = !p.TryGetProperty("captureCursor", out _) || options.CaptureCursor,
            OutputDirectory = Path.GetFullPath(options.OutputDirectory ?? DefaultDirectory)
        };
    }
}
