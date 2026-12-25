namespace AlongDesk;

public sealed record ConnectionFailureInfo(string Route, string Stage, string Code, int? ExitCode = null,
    int? Win32Error = null, int? HResult = null, int? SeatExitCode = null);
public sealed record AudioRouterStatus(bool? ReceiverReady, bool? ApoConnected, bool? RebindRequired, bool? Muted);
public sealed record SessionDisplay(int Width, int Height, int? ActualWidth, int? ActualHeight,
    int? RefreshHz, int? ActualRefreshHz, bool? ModeMatched, bool Pending);
public sealed record SessionStatus(string InstanceId, uint HostSessionId, uint? ChildSessionId, bool Ready, string State,
    string? HostDesktop = null, bool HostDesktopInteractive = true)
{
    public string SessionRoute { get; init; } = "rdp";
    public Guid? SessionGeneration { get; init; }
    public ConnectionFailureInfo? ConnectionFailure { get; init; }
    public string? RecoveryCode { get; init; }
    public string? RecoveryDomain { get; init; }
    public SessionDisplay? Display { get; init; }
    public bool FullSessionActive { get; init; }
    public bool FullSignOutUncertain { get; init; }
    public string? FullAudioMode { get; init; }
    public string? AppliedFullAudioMode { get; init; }
    public AudioRouterStatus? FullAudioRouter { get; init; }
    public string? FullAudioStatus { get; init; }
    public bool? FullAudioRebindRequired { get; init; }
}
public sealed record WorkerBinding(string DesktopId, uint SessionId, string InstanceId, int WorkerProcessId,
    string? DirectPipe = null);
public sealed record ProcessLaunchRequest(string Executable)
{
    public string Arguments { get; init; } = "";
    public string? WorkingDirectory { get; init; }
    public Dictionary<string, string?>? Environment { get; init; }
    public bool Elevated { get; init; }
    public bool AllowExistingInstance { get; init; }
    public string? ProfileName { get; init; }
    public bool? ProfileRedirectTemp { get; init; }
    public bool? RedirectUserProfile { get; init; }
}
public sealed record ProcessInfo(string ProcessToken, int? ProcessId, long? ProcessStartedAt, string State, int? ExitCode,
    bool TimedOut = false, bool CancellationRequested = false);
public sealed record WindowBounds(int X, int Y, int Width, int Height);
public sealed record WindowInfo(string WindowId, uint ProcessId, string Title, string ClassName, string State,
    WindowBounds? Bounds = null, WindowBounds? ClientBounds = null);
public sealed record WindowList(WindowInfo[] Windows, bool Truncated);

public sealed record KeyInput
{
    public string? Key { get; init; }
    public int? ScanCode { get; init; }
    public bool? Extended { get; init; }
    public string Mode { get; init; } = "scanCode";
    public string Transport { get; init; } = "sendInput";
}
public sealed record InputPoint(int X, int Y);
