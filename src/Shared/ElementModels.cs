namespace AlongDesk;

/// <summary>Exact, case-sensitive UIA filters. Index is zero-based among matching controls.</summary>
public sealed record ElementSelector
{
    public string? AutomationId { get; init; }
    public string? Name { get; init; }
    public int? ControlType { get; init; }
    public string? ClassName { get; init; }
    public ElementSelector? Ancestor { get; init; }
    public int? Index { get; init; }
}

public sealed record ElementBounds(int X, int Y, int Width, int Height);

public sealed record ElementInfo
{
    public required string ElementId { get; init; }
    public string? ParentId { get; init; }
    public required string WindowId { get; init; }
    public int Depth { get; init; }
    public string? Name { get; init; }
    public string? Value { get; init; }
    public bool IsPassword { get; init; }
    public string? AutomationId { get; init; }
    public int ControlType { get; init; }
    public string? ClassName { get; init; }
    public bool Enabled { get; init; }
    public bool Offscreen { get; init; }
    public bool Focused { get; init; }
    public required ElementBounds Bounds { get; init; }
    public string[] SupportedPatterns { get; init; } = [];
    public bool? ReadOnly { get; init; }
    public string? ToggleState { get; init; }
    public string? ExpandState { get; init; }
    public bool? Selected { get; init; }
}

public sealed record ElementList(string WindowId, ElementInfo[] Elements, bool Truncated, string? Reason, bool Complete = false)
{
    public FocusedElementInfo? FocusedElement { get; init; }
    public string? SelectedText { get; init; }
    public string? DocumentText { get; init; }
    public bool DocumentTextTruncated { get; init; }
}

public sealed record FocusedElementInfo(string? ElementId, string? Name, string? Value, bool IsPassword,
    string? AutomationId, int ControlType, string? ClassName, bool Enabled, bool? ReadOnly, ElementBounds Bounds);

public sealed record ElementCheckResult(bool? Matched, bool Complete, int MatchCount, string Reason);
public sealed record ElementActionResult(string ElementId, string Method, bool Performed, string ApplicationResult);
