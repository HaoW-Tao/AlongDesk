using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal sealed record AudioPluginStatus(bool Installed, bool Ready, bool Busy, bool? DefaultMatches,
    bool? EnhancementsEnabled, int? Version, bool Legacy)
{
    public bool LegacyInstalled => Legacy;
    public bool? Attached { get; init; }
    public bool? Registered { get; init; }
    public bool? HashesMatch { get; init; }
    public string? IssueCode { get; init; }
}

internal sealed record AudioSetupResult(string Status, string? Device = null, bool Installed = false,
    bool Ready = false, bool Busy = false, bool? SameEndpoint = null, bool? EnhancementsEnabled = null,
    string? Error = null, bool? Attached = null, bool? Registered = null, bool? HashesMatch = null)
{
    internal static AudioSetupResult Parse(int exitCode, string json)
    {
        var result = JsonSerializer.Deserialize<AudioSetupResult>(json, Protocol.Json);
        if (result == null || string.IsNullOrEmpty(result.Status) || exitCode != 0 && result.Status != "error")
            throw new ApiException("audio_unavailable", "Invalid WinPcmFork setup response.");
        return result;
    }

    internal void RequireSuccess()
    {
        if (Busy || Error?.StartsWith("busy:", StringComparison.Ordinal) == true)
            throw new ApiException("busy", "Close the audio router or wait for setup to complete.");
        if (Status == "conflict" || Error?.Contains("conflict:", StringComparison.Ordinal) == true)
            throw new ApiException("audio_conflict", "Conflicting audio installation.");
        if (Error?.Contains("enhancements_disabled", StringComparison.Ordinal) == true)
            throw new ApiException("enhancements_disabled", "Enable audio enhancements on the default output.");
        if (Status == "error" || Error != null)
            throw new ApiException("audio_unavailable", "Audio endpoint or APO setup unavailable.");
    }
}

internal static class AudioSetup
{
    internal const string FileName = "WinPcmForkSetup.exe";

    // probe/recover use non-zero exit codes for valid measurements. Preserve both
    // outputs and never kill the service transaction partway through restoration.
    internal static async Task<(int ExitCode, string Json)> RunAsync(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(directory, FileName))
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.ArgumentList.Add("--json");
        using var process = Process.Start(start) ?? throw new IOException("Cannot start WinPcmFork setup.");
        string json = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
        await process.WaitForExitAsync().ConfigureAwait(false);
        return (process.ExitCode, json);
    }
}
