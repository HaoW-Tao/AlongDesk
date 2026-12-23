using System.Text.Json;

namespace AlongDesk;

// The two retired SFXs used the same single and composite FxProperties slots.
internal sealed record AudioEndpointEffects(string? Single, string[]? Chain)
{
    internal const string WindowsSessionAudio = "{E6A1D862-78F3-41C4-90DC-8653EEE980D3}";
    internal const string AlongDeskAudio = "{E01A69B2-26A2-4C4D-A64D-6BB195688AAD}";

    internal static bool IsLegacy(string? cls) => Guid.TryParse(cls, out var id) &&
        (id == new Guid(WindowsSessionAudio) || id == new Guid(AlongDeskAudio));
    internal bool HasLegacy => IsLegacy(Single) || Chain?.Any(IsLegacy) == true;

    // WindowsSessionAudio v1/v2 recorded the endpoint inside endpoint.json.
    // AlongDeskAudio used the endpoint GUID as the file name.
    internal static (Guid Id, string? Single) ReadOriginal(string json, Guid id)
    {
        using var doc = JsonDocument.Parse(json);
        var state = doc.RootElement;
        if (id == Guid.Empty && (!state.TryGetProperty("alongDesk", out var owned) || owned.ValueKind != JsonValueKind.True ||
            !state.TryGetProperty("id", out var endpoint) || !Guid.TryParse(endpoint.GetString(), out id) || id == Guid.Empty))
            throw new ApiException("audio_conflict", "Unrecognized legacy endpoint record.");
        string? original = state.TryGetProperty("single", out var single) ? single.GetString() : null;
        return (id, IsLegacy(original) ? null : original);
    }

    internal AudioEndpointEffects Detach(string? original)
    {
        if (!HasLegacy) return this;
        var remaining = Chain?.Where(x => !IsLegacy(x)).ToArray() ?? [];
        string? single = IsLegacy(Single) ? null : Single;
        // AlongDeskAudio could replace the single outright. Later versions moved
        // it into a chain. Never collapse a chain that another installer edited.
        if (string.IsNullOrEmpty(single) && !string.IsNullOrEmpty(original) && !IsLegacy(original) &&
            (remaining.Length == 1 && string.Equals(remaining[0], original, StringComparison.OrdinalIgnoreCase) ||
             remaining.Length == 0 && (string.Equals(Single, AlongDeskAudio, StringComparison.OrdinalIgnoreCase) ||
                Chain?.Contains(AlongDeskAudio, StringComparer.OrdinalIgnoreCase) == true)))
            return new(original, null);
        return new(single, remaining.Length == 0 ? null : remaining);
    }
}
