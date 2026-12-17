using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlongDesk;

internal static class ElementQuery
{
    private static readonly JsonSerializerOptions Json = new(Protocol.Json)
        { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, PropertyNameCaseInsensitive = false };

    public static ElementSelector Parse(JsonElement p)
    {
        if (!p.TryGetProperty("selector", out var raw) || raw.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("selector object is required.");
        ElementSelector selector = raw.Deserialize<ElementSelector>(Json)
            ?? throw new ArgumentException("selector is required.");
        Validate(selector, 0);
        return selector;
    }

    private static void Validate(ElementSelector selector, int depth)
    {
        if (depth > 12 || selector.Index is < 0 || (depth > 0 && selector.Index.HasValue))
            throw new ArgumentException("selector.index must be nonnegative and cannot appear in ancestor; ancestor depth is at most 12.");
        if (selector.AutomationId is null && selector.Name is null && selector.ControlType is null && selector.ClassName is null && selector.Ancestor is null)
            throw new ArgumentException("selector needs at least one property filter.");
        if (selector.Ancestor is { } ancestor) Validate(ancestor, depth + 1);
    }

    public static bool Matches(ElementSelector selector, ElementInfo node, IReadOnlyList<ElementInfo> ancestors)
    {
        if (selector.AutomationId is { } id && id != node.AutomationId ||
            selector.Name is { } name && name != node.Name ||
            selector.ControlType is { } type && type != node.ControlType ||
            selector.ClassName is { } cls && cls != node.ClassName) return false;
        if (selector.Ancestor is not { } ancestor) return true;
        for (int i = ancestors.Count - 1; i >= 0; i--)
            if (Matches(ancestor, ancestors[i], ancestors.Take(i).ToArray())) return true;
        return false;
    }

    public static int SelectIndex(ElementSelector selector, int count, bool truncated)
    {
        if (truncated) throw new ApiException("element_search_incomplete", "The UIA search hit its node/depth limit. Increase maxNodes/maxDepth within the supported bounds.");
        if (count == 0 || selector.Index >= count) throw new ApiException("element_not_found", "No control matched the selector.");
        if (selector.Index is int index) return index;
        if (count > 1) throw new ApiException("ambiguous_element", $"{count} controls matched. Add filters/ancestor or an explicit zero-based index.");
        return 0;
    }

    public static async Task<object> WaitAsync(Func<CancellationToken, object> query, int seconds, CancellationToken cancellation)
    {
        if (seconds is < 1 or > 90) throw new ArgumentException("timeoutSeconds: 1..90.");
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try { return query(deadline.Token); }
                catch (ApiException error) when (error.Code == "element_not_found") { }
                await Task.Delay(100, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new ApiException("timeout", "No matching control appeared before timeoutSeconds."); }
    }
}
