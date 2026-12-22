using System.Text.Json;

namespace AlongDesk;

// Keep the v1 id, single and alongDesk fields readable by earlier installation tools.
internal sealed record AudioInstallationState(string Id, string? Single, bool AlongDesk, int Version = 1,
    string? Device = null, string? EffectHash = null, string? SetupHash = null, long ControlBytes = 0)
{
    public static string GuidKey(string id) => Guid.TryParse(id, out var value) && value != Guid.Empty
        ? value.ToString("B") : throw new InvalidDataException("Invalid audio endpoint.");
    public static AudioInstallationState Parse(string json)
    {
        var state = JsonSerializer.Deserialize<AudioInstallationState>(json, Protocol.Json) ?? throw new InvalidDataException();
        if (!state.AlongDesk || state.Version is not (1 or 2)) throw new ApiException("audio_conflict", "Unrecognized installation.");
        return state with { Id = GuidKey(state.Id) };
    }
}

internal sealed record AudioTarget(string Id, string Device, string EffectHash, string SetupHash, long ControlBytes);
internal sealed record AudioPluginStatus(bool Installed, bool Ready, bool Busy, bool? DefaultMatches,
    bool? EnhancementsEnabled, int? Version, bool Legacy);
internal interface IAudioMachine
{
    AudioInstallationState? Installed { get; }
    AudioInstallationState? Legacy { get; }
    bool Busy { get; }
    AudioTarget? Target { get; }
    AudioEndpointEffects? Read(string id);
    bool Matches(AudioTarget target);
    IDisposable Reserve();
    IReadOnlyList<IAudioService> Services();
    void Write(string id, AudioEndpointEffects fx);
    void Components(AudioTarget? target, AudioUndo undo);
    void Verify(AudioTarget target);
    void Commit(AudioInstallationState? state, AudioUndo undo);
}

internal sealed class AudioUndo
{
    private readonly Stack<Action> rollback = new();
    private readonly List<Action> cleanup = [];
    public void Add(Action restore, Action? discard = null)
    {
        rollback.Push(restore);
        if (discard != null) cleanup.Add(discard);
    }
    public void Rollback()
    {
        List<Exception> failures = [];
        while (rollback.TryPop(out var restore))
        {
            try { restore(); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count > 0) throw new AggregateException(failures);
    }
    public void Complete()
    {
        foreach (var discard in cleanup)
            try { discard(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
