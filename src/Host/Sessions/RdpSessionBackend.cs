using AxMSTSCLib;
using MSTSCLib;

namespace AlongDesk;

internal sealed class RdpSessionBackend : ISessionBackend
{
    public string Route => "rdp";
    internal AxMsRdpClient10NotSafeForScripting? Control;
    internal readonly RdpRefresh Refresh = new();
    internal IDisposable? BlankLease;
    private SessionIdentity? identity;
    public SessionIdentity? Current
    {
        get
        {
            var id = ChildSessionNative.GetCurrentChildSessionId();
            if (id == null) return identity = null;
            if (id != identity?.SessionId || identity.LogonTime == 0)
                identity = new(Route, id.Value, ChildSessionNative.LogonTime(id.Value), Guid.NewGuid());
            return identity;
        }
    }
    internal void Configure(bool fresh, string userName, HostSettings options, Action<AxMsRdpClient10NotSafeForScripting> attach)
    {
        if (fresh)
        {
            // Only before Connect. Recreate the viewer even when reconnecting
            // from the tray, where CreateControl alone can defer handle creation.
            var previous = Control;
            Control = new();
            previous?.Dispose();
            attach(Control);
            _ = Control.Handle;
        }
        Control!.CreateControl();
        Control.Server = "localhost";
        Control.UserName = userName;
        Control.DesktopWidth = options.DesktopWidth;
        Control.DesktopHeight = options.DesktopHeight;
        Control.ColorDepth = 32;
        IMsRdpClientAdvancedSettings8 settings = Control.AdvancedSettings9;
        settings.SmartSizing = options.SmartSizing;
        settings.EnableCredSspSupport = true;
        settings.NegotiateSecurityLayer = true;
        settings.RedirectClipboard = options.RedirectClipboard;
        settings.RedirectDrives = false;
        settings.RedirectPrinters = false;
        settings.RedirectSmartCards = false;
        // RDP: 0 = play through this computer, 2 = do not play.
        bool redirectAudio = options.RedirectAudio || options.EnableAudioTap;
        settings.AudioRedirectionMode = redirectAudio ? 0u : 2u;
        Control.SecuredSettings3.KeyboardHookMode = 0;
        IMsRdpExtendedSettings extended = (IMsRdpExtendedSettings)Control.GetOcx()!;
        object child = true;
        extended.set_Property("ConnectToChildSession", ref child);
    }

    internal bool Reattached(uint id) => Control?.Connected == 1 && Current?.SessionId == id && ChildSessionNative.IsActiveAndUnlocked(id);
    public bool Enable() => ChildSessionNative.EnableIfNeeded();
    public void AcquireBlank() => BlankLease = ConnectionPolicy.AcquireBlank();
    public void ReleaseBlank() { BlankLease?.Dispose(); BlankLease = null; }
    public bool Connected => Control is { IsDisposed: false, IsHandleCreated: true } && Control.Connected != 0;
    public void Disconnect() { if (Connected) Control!.Disconnect(); }
    public Task LogoffAsync(uint id) => Task.Run(() => ChildSessionNative.EndConnection(id, true));
    public Task DetachAsync(uint id) => Task.Run(() => ChildSessionNative.EndConnection(id, false));
}
