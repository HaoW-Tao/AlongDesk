namespace AlongDesk;

internal sealed record AudioEndpointEffects(string? Single, string[]? Chain, int? Disabled = null, bool MissingKey = false)
{
    internal const string Effect = "{E6A1D862-78F3-41C4-90DC-8653EEE980D3}";
    internal const string Legacy = "{E01A69B2-26A2-4C4D-A64D-6BB195688AAD}";
    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public bool Has(string cls) => Same(Single, cls) || Chain?.Any(x => Same(x, cls)) == true;

    public AudioEndpointEffects Detach(string cls, string? original)
    {
        if (!Has(cls)) return this;
        var remaining = Chain?.Where(x => !Same(x, cls)).ToArray() ?? [];
        string? single = Same(Single, cls) ? null : Single;
        // Only undo a single-to-chain conversion if nobody edited the remaining chain.
        if (single == null && original != null && (remaining.Length == 1 && Same(remaining[0], original) ||
            cls == Legacy && remaining.Length == 0))
            return new(original, null, Disabled);
        return new(single, remaining.Length == 0 ? null : remaining, Disabled);
    }

    public AudioEndpointEffects Attach()
    {
        if (Disabled == 1) throw new ApiException("enhancements_disabled", "Enable audio enhancements on the default output.");
        var others = (Chain ?? []).Where(x => !Same(x, Effect)).ToList();
        if (!string.IsNullOrEmpty(Single) && !Same(Single, Effect) && !others.Contains(Single, StringComparer.OrdinalIgnoreCase))
            others.Add(Single);
        return new(null, [Effect, .. others], Disabled);
    }
}
