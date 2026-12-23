namespace AlongDesk;

internal interface ISessionBackend
{
    string Route { get; }
    SessionIdentity? Current { get; }
    bool Matches(SessionIdentity identity) => Current == identity;
    bool Connected { get; }
    void Disconnect();
    Task LogoffAsync(uint id);
}

internal interface IViewerInput
{
    void Key(int scan, bool extended, bool up, bool repeat);
    void MouseButton(int button, bool up);
    void Move(uint x, uint y);
    void Wheel(int delta);
    void HorizontalWheel(int delta);
    void Relative(int dx, int dy);
    bool ReleaseAll();
}
