namespace AlongDesk;

internal sealed class SessionCoordinator(ISessionBackend rdp, ISessionBackend full)
{
    internal static readonly string[] Routes = ["rdp", "full"];
    internal static object FullCapabilities(bool installed, bool supported) => new { installed, supported, automation = true };

    private volatile ISessionBackend? selected;
    private volatile SessionIdentity? snapshot;
    internal SessionIdentity? Snapshot => snapshot;
    internal SessionIdentity? Refresh() => snapshot = Active.Current;
    internal SessionTarget Target(uint id, Guid? generation = null)
    {
        var identity = snapshot;
        if (identity == null || identity.SessionId != id || identity.LogonTime <= 0 || identity.Route != Active.Route ||
            generation.HasValue && generation != identity.Generation)
            throw Changed();
        return new(this, identity);
    }

    internal static ApiException Changed() => new("session_changed", "The managed Windows login changed. Read session.status again.");
    public ISessionBackend Active => selected ?? rdp;
    public bool IsFull => Active == full;
    public void Select(string route, bool busy)
    {
        if (route == Active.Route) return;
        if (route is not ("rdp" or "full")) throw new ArgumentException("Invalid session route.");
        if (busy || Active.Current != null || Active.Connected)
            throw new ApiException("session_route_busy", UiText.Choose("请先结束当前桌面，再切换路线。", "End the current desktop before switching routes."));
        snapshot = null;
        selected = route == "rdp" ? rdp : full;
    }

    internal static void RequireQuit(bool active)
    {
        if (active) throw new ApiException("full_session_active", UiText.Choose("请先注销 Full 桌面，或隐藏窗口。", "Sign out Full first or hide the viewer."));
    }
}

internal sealed record SessionTarget(SessionCoordinator Sessions, SessionIdentity Identity)
{
    internal uint Id => Identity.SessionId;
    internal FullSessionBackend? Full => Sessions.Active as FullSessionBackend;

    // Do live WTS validation at authority boundaries. High-rate actions use the published login.
    internal void Require()
    {
        if (Identity != Sessions.Snapshot || !Sessions.Active.Matches(Identity))
            throw SessionCoordinator.Changed();
    }
}
