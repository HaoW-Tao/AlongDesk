namespace AlongDesk;

internal sealed class SessionCoordinator(ISessionBackend rdp, ISessionBackend full)
{
    private ISessionBackend? selected;
    public ISessionBackend Active => selected ?? rdp;
    public bool IsFull => Active == full;
    public void Select(string route, bool busy)
    {
        if (route == Active.Route) return;
        if (route is not ("rdp" or "full")) throw new ArgumentException("Invalid session route.");
        if (busy || Active.Current != null || Active.Connected)
            throw new ApiException("session_route_busy", UiText.Choose("请先结束当前桌面，再切换路线。", "End the current desktop before switching routes."));
        selected = route == "rdp" ? rdp : full;
    }

    internal static void RequireQuit(bool active)
    {
        if (active) throw new ApiException("full_session_active", UiText.Choose("请先注销 Full 桌面，或隐藏窗口。", "Sign out Full first or hide the viewer."));
    }
}
