namespace AlongDesk;

enum CaptureMode { Auto, DXGI, WGC }
enum Command { Start=1, Move, Button, Wheel, Key, Release, Detach, Stop, SetViewOnly }
enum Reply { Engine=1, Failed, Detached, Volume }

internal sealed record LaunchOptions(CaptureMode Capture, int Hz, bool ViewOnly, bool AutoConnect, bool TestMode, bool CheckAudio)
{
    public static readonly int[] Rates = [120,144,240,333];
    public static LaunchOptions? Parse(string[] args)
    {
        if (args.Length < 3 || args[0] != "--connect" ||
            !Enum.TryParse<CaptureMode>(args[1],true,out var mode) || !Enum.IsDefined(mode) ||
            !string.Equals(args[1],mode.ToString(),StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(args[2],out int hz) || !Rates.Contains(hz)) return null;
        var flags = args[3..];
        if (flags.Any(f => f is not ("--view-only" or "--auto-connect" or "--test-mode" or "--skip-audio-check"))) return null;
        bool test = flags.Contains("--test-mode");
        return new(mode,hz,test || flags.Contains("--view-only"),flags.Contains("--auto-connect"),test,
            !flags.Contains("--skip-audio-check"));
    }

    public bool SuppressStartup(bool selected) => TestMode || selected;
    public bool ReadOnly(bool selected) => TestMode || selected;
}

// Keep the same gate for the viewer transport and the in-session receiver.
// Management and release commands must still work when keyboard and pointer input is blocked.
internal sealed class InputPolicy(bool testMode, bool initialViewOnly)
{
    public bool ViewOnly { get; private set; } = testMode || initialViewOnly;
    public void SetViewOnly(bool value) => ViewOnly = testMode || value;
    public bool Allows(Command command) => command switch
    {
        Command.Start or Command.Detach or Command.Stop or Command.Release or Command.SetViewOnly => true,
        Command.Move or Command.Button or Command.Wheel or Command.Key => !ViewOnly,
        _ => false
    };
}
