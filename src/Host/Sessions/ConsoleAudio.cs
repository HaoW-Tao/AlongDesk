namespace AlongDesk;

internal static class ConsoleAudio
{
    private static async Task<AudioReport> Measure(string root, string[]? approved)
    {
        string directory = File.Exists(Path.Combine(root, AudioSetup.FileName)) ? root : Path.Combine(root, "Audio");
        List<string> arguments = [approved == null ? "probe" : "recover"];
        foreach (string name in approved ?? [])
        {
            arguments.Add("--allow-dependent");
            arguments.Add(name);
        }
        var (code, json) = await AudioSetup.RunAsync(directory, arguments.ToArray());
        var report = AudioReport.Parse(json);
        if (code != 1 && report.Status == "silent") throw new InvalidDataException("Inconsistent probe result.");
        return report;
    }

    internal static Task<string> AfterExit(string root, BrokerResult result, bool recover) =>
        AfterExit(result, recover, approved => Measure(root, approved), FullNative.CanRecoverConsoleAudio);

    internal static async Task<string> AfterExit(BrokerResult result, bool recover,
        Func<string[]?, Task<AudioReport>> measure, Func<uint, bool> canRecover)
    {
        try
        {
            var report = await measure(null);
            if (!result.AllowRecovery(recover) || !report.CanRepair) return report.Status;
            // A disconnected Full station can still own console audio. Check WTS
            // immediately before authorizing the host-agnostic recovery command.
            if (!canRecover(result.SessionId)) return "deferred";
            return (await measure(report.Dependents)).Status;
        }
        catch (Exception) { return "unknown"; }
    }
}
