using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Interop.UIAutomationClient;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

internal sealed partial class ElementReader
{
    public const int MaxNodes = 64, MaxInteractiveNodes = 128, MaxDepth = 16, MaxSearchNodes = 4096;
    private static readonly int[] CachedProperties =
        [30000, 30001, 30002, 30003, 30005, 30008, 30010, 30011, 30012, 30019, 30020, 30022, 30028, 30031, 30036, 30040, 30041, 30043, 30045, 30046, 30070, 30079, 30086];
    private sealed record IdentityEntry(int[] Runtime, string? ParentId, int Depth);
    private readonly Dictionary<string, IdentityEntry> _identities = new();
    private IUIAutomation2? _automation;
    private IUIAutomationTreeWalker? _walker;
    private IUIAutomationCondition? _controlCondition;
    private IUIAutomationCacheRequest? _elementCache, _childCache;

    public void Clear() => _identities.Clear();

    private void EnsureCaches(out IUIAutomation2 automation, out IUIAutomationTreeWalker walker,
        out IUIAutomationCondition condition, out IUIAutomationCacheRequest elemCache, out IUIAutomationCacheRequest childCache)
    {
        automation = Automation;
        walker = _walker ??= automation.ControlViewWalker;
        var filter = _controlCondition ??= automation.ControlViewCondition;
        condition = filter;
        IUIAutomationCacheRequest Build(TreeScope scope)
        {
            var c = CreateCache(Automation);
            c.TreeScope = scope;
            c.TreeFilter = filter;
            return c;
        }
        elemCache = _elementCache ??= Build(TreeScope.TreeScope_Element);
        childCache = _childCache ??= Build(TreeScope.TreeScope_Element | TreeScope.TreeScope_Children);
    }

    public void RequireFocused(string elementId, uint processId)
    {
        if (!_identities.TryGetValue(elementId, out IdentityEntry? entry))
            throw new ApiException("stale_element", "Find the focused element in the current window again.");
        IUIAutomationElement? focused = null;
        try
        {
            focused = Automation.GetFocusedElement();
            if (focused is null || !SameSession((uint)focused.CurrentProcessId, processId) || !entry.Runtime.SequenceEqual(focused.GetRuntimeId()))
                throw new ApiException("precondition_failed", "The expected control no longer has keyboard focus.");
        }
        catch (COMException)
        {
            throw new ApiException("uia_unavailable", "Could not verify keyboard focus.");
        }
        finally
        {
            if (focused is not null) Marshal.ReleaseComObject(focused);
        }
    }

    private static bool SameSession(uint candidatePid, uint windowPid) =>
        candidatePid == windowPid ||
        (ProcessIdToSessionId(windowPid, out uint expected) && ProcessIdToSessionId(candidatePid, out uint actual) && actual == expected);

    private static bool IsMeaningfulInteractive(ElementInfo info, int depth)
    {
        if (depth == 0 || info.Focused || info.SupportedPatterns.Length > 0 || !string.IsNullOrWhiteSpace(info.Value))
            return true;
        if (info.ControlType is 50033 or 50026 or 50025)
            return false;
        return !string.IsNullOrWhiteSpace(info.Name) || !string.IsNullOrWhiteSpace(info.AutomationId);
    }

    public object Read(IntPtr window, uint processId, string windowId, JsonElement p, bool single, CancellationToken cancellation) =>
        Query(window, processId, windowId, p, single ? "element.get" : "element.list", cancellation);

    public object Find(IntPtr window, uint processId, string windowId, JsonElement p, CancellationToken cancellation, bool preserveIdentities = false) =>
        Query(window, processId, windowId, p, "element.find", cancellation, preserveIdentities: preserveIdentities);

    public ElementCheckResult Check(IntPtr window, uint processId, string windowId, JsonElement p, CancellationToken cancellation) =>
        (ElementCheckResult)Query(window, processId, windowId, p, "element.check", cancellation, preserveIdentities: true);

    public object Act(IntPtr window, uint processId, string windowId, JsonElement p, string method,
        Action beforeAction, CancellationToken cancellation, DispatchEvidence? dispatch = null) =>
        Act(window, processId, windowId, p, method, _ => beforeAction(), cancellation, dispatch);

    public object Act(IntPtr window, uint processId, string windowId, JsonElement p, string method,
        Action<uint> beforeAction, CancellationToken cancellation, DispatchEvidence? dispatch = null)
    {
        bool keep = p.TryGetProperty("_keepManagedObservation", out var k) && k.GetBoolean();
        bool succeeded = false;
        try
        {
            object result = Query(window, processId, windowId, p, method, cancellation, beforeAction, dispatch);
            succeeded = true;
            return result;
        }
        finally { if (!keep || !succeeded) Clear(); }
    }

    private object Query(IntPtr window, uint processId, string windowId, JsonElement p, string method,
        CancellationToken cancellation, Action<uint>? beforeAction = null, DispatchEvidence? dispatch = null, bool preserveIdentities = false)
    {
        bool list = method == "element.list", find = method == "element.find", check = method == "element.check", single = !list && !find && !check;
        if (check) preserveIdentities = true;
        bool document = list && p.TryGetProperty("includeDocumentText", out var include) && include.GetBoolean();
        bool interactiveFilter = list && p.TryGetProperty("filter", out var filterProp) &&
            string.Equals(filterProp.GetString(), "interactive", StringComparison.Ordinal);
        ElementSelector? selector = find || check ? ElementQuery.Parse(p) : null;
        int defaultListMax = interactiveFilter ? 48 : 16;
        int allowedListMax = interactiveFilter ? MaxInteractiveNodes : MaxNodes;
        int maxNodes = p.TryGetProperty("maxNodes", out JsonElement count) ? count.GetInt32() : list ? defaultListMax : MaxSearchNodes;
        int maxDepth = p.TryGetProperty("maxDepth", out JsonElement depthValue) ? depthValue.GetInt32() : list ? (interactiveFilter ? 14 : 4) : MaxDepth;
        if (maxNodes < 1 || maxNodes > (list ? allowedListMax : MaxSearchNodes) || maxDepth is < 0 or > MaxDepth)
            throw new ArgumentException($"maxNodes: 1..{allowedListMax} for list, 1..{MaxSearchNodes} for find; maxDepth: 0..{MaxDepth}.");
        int maxScan = interactiveFilter ? MaxSearchNodes : maxNodes;
        string? requested = single ? p.GetProperty("elementId").GetString() : null;
        IdentityEntry? targetEntry = null;
        if (single && (requested is null || !_identities.TryGetValue(requested, out targetEntry)))
            throw new ApiException("stale_element", "Find or list elements again in the selected window.");
        if (!single && !preserveIdentities) Clear();

        EnsureCaches(out var automation, out var walker, out var condition, out var elemCache, out var childCache);
        IUIAutomationElement? root = null;
        Stopwatch clock = Stopwatch.StartNew();
        List<(ElementInfo Info, int[] Runtime)> matches = [];
        List<ElementInfo> ancestors = [];
        bool truncated = false, anyPruned = false, anyTrimmed = false;
        string? reason = null;
        int budget = interactiveFilter ? 24000 : 11000, visited = 0;

        void CheckBudget()
        {
            cancellation.ThrowIfCancellationRequested();
            if (clock.ElapsedMilliseconds > 5000) throw new ApiException("timeout", "UIA query reached its five-second budget.");
        }
        T Read<T>(Func<T> read) { CheckBudget(); return read(); }
        void Truncate(string cause) { truncated = true; reason ??= cause; }

        ElementInfo BuildInfo(IUIAutomationElement element, string id, string? parentId, int depth)
        {
            bool password = element.CachedIsPassword != 0;
            bool Available(int property) => element.GetCachedPropertyValue(property) is bool value && value;
            List<string> patterns = new(4);
            if (Available(30031)) patterns.Add("Invoke");
            if (Available(30043)) patterns.Add("Value");
            if (Available(30041)) patterns.Add("Toggle");
            if (Available(30036)) patterns.Add("SelectionItem");
            if (Available(30028)) patterns.Add("ExpandCollapse");
            tagRECT rect = element.CachedBoundingRectangle;
            string? expandState = patterns.Contains("ExpandCollapse") ? ExpandName(element.GetCachedPropertyValue(30070)) : null;
            return new ElementInfo
            {
                ElementId = id, ParentId = parentId, WindowId = windowId, Depth = depth,
                IsPassword = password, Name = password ? null : element.CachedName,
                Value = !password && patterns.Contains("Value") ? element.GetCachedPropertyValue(30045) as string : null,
                AutomationId = element.CachedAutomationId, ControlType = element.CachedControlType,
                ClassName = element.CachedClassName, Enabled = element.CachedIsEnabled != 0,
                Offscreen = element.CachedIsOffscreen != 0, Focused = element.CachedHasKeyboardFocus != 0,
                Bounds = new(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top),
                SupportedPatterns = patterns.ToArray(),
                ReadOnly = patterns.Contains("Value") ? Available(30046) : null,
                ToggleState = patterns.Contains("Toggle") ? Convert.ToInt32(element.GetCachedPropertyValue(30086)) switch
                    { 0 => "off", 1 => "on", _ => "indeterminate" } : null,
                ExpandState = expandState,
                Selected = patterns.Contains("SelectionItem") ? Available(30079) : null
            };
        }

        try
        {
            if (single)
            {
                IUIAutomationElement? targetEl = null;
                try
                {
                    if (targetEntry!.Runtime is [42, int rawHwnd])
                    {
                        IntPtr hwnd = new(rawHwnd);
                        if (GetWindowThreadProcessId(hwnd, out uint hPid) != 0 &&
                            (hwnd == window || GetAncestor(hwnd, 2) == window) && SameSession(hPid, processId))
                        {
                            var candidate = Read(() => automation.ElementFromHandleBuildCache(hwnd, elemCache));
                            if (candidate is not null)
                            {
                                int[] rid = candidate.GetCachedPropertyValue(30000) as int[] ?? candidate.GetRuntimeId();
                                if (rid.SequenceEqual(targetEntry.Runtime)) targetEl = candidate;
                                else Marshal.ReleaseComObject(candidate);
                            }
                        }
                    }
                    if (targetEl is null)
                    {
                        root = Read(() => automation.ElementFromHandleBuildCache(window, elemCache));
                        if (root is null) throw new ApiException("uia_unavailable", "No UIA provider for this window.");
                        IUIAutomationCondition cond = automation.CreatePropertyCondition(30000, targetEntry.Runtime);
                        try { targetEl = Read(() => root.FindFirstBuildCache(TreeScope.TreeScope_Subtree, cond, elemCache)); }
                        finally { Marshal.ReleaseComObject(cond); }
                    }
                    if (targetEl is null || targetEl.CachedProcessId <= 0 || !SameSession((uint)targetEl.CachedProcessId, processId))
                        throw new ApiException("stale_element", "Element disappeared or moved outside the bounded selected-window tree; find again.");
                    if (method == "element.get")
                        return Compact(BuildInfo(targetEl, requested!, targetEntry.ParentId, targetEntry.Depth), out _);
                    uint targetPid = (uint)targetEl.CachedProcessId;
                    Read(() => { beforeAction!(targetPid); return true; });
                    return Operate(targetEl, requested!, windowId, method, p, cancellation, () => beforeAction!(targetPid), dispatch, condition, elemCache);
                }
                finally { if (targetEl is not null) Marshal.ReleaseComObject(targetEl); }
            }

            bool prefetchRoot = maxDepth > 0;
            root = Read(() => automation.ElementFromHandleBuildCache(window, prefetchRoot ? childCache : elemCache));
            if (root is null) throw new ApiException("uia_unavailable", "No UIA provider for this window.");
            Walk(root, 0, null, prefetchRoot);
            cancellation.ThrowIfCancellationRequested();
            if (check)
            {
                JsonElement? checkSpec = p.TryGetProperty("check", out var cs) && cs.ValueKind == JsonValueKind.Object ? cs : null;
                return EvaluateCheck(selector!, matches, !truncated && !anyPruned, reason, checkSpec);
            }
            if (find)
            {
                int index = ElementQuery.SelectIndex(selector!, matches.Count, truncated);
                return Compact(matches[index].Info, out _);
            }
            bool complete = !truncated && !interactiveFilter && !anyPruned && !anyTrimmed;
            FocusDigest focus = default;
            IUIAutomationElement? current = null;
            try
            {
                current = automation.GetFocusedElementBuildCache(elemCache);
                if (current != null) focus = ReadFocus(current, window, processId, walker, matches, document);
            }
            catch (COMException) { }
            finally { if (current != null) Marshal.ReleaseComObject(current); }
            return new { windowId, elements = matches.Select(match => match.Info).ToArray(), truncated, reason, complete, readOnly = true,
                focus.FocusedElement, focus.SelectedText, focus.DocumentText, focus.DocumentTextTruncated };
        }
        catch (COMException error)
        {
            string code = error.HResult == unchecked((int)0x80040201) ? "stale_element" : "uia_unavailable";
            throw new ApiException(code, $"UIA provider failed (0x{error.HResult:X8}): {error.Message}");
        }
        finally
        {
            if (root is not null) Marshal.ReleaseComObject(root);
        }

        void Walk(IUIAutomationElement element, int depth, string? parentId, bool childrenCached)
        {
            CheckBudget();
            int elementPid = element.CachedProcessId;
            IntPtr nh = element.CachedNativeWindowHandle;
            if (depth > 0 && nh != IntPtr.Zero)
            {
                if (nh == window) return;
                if (GetAncestor(nh, 2) != window && ((uint)elementPid != processId || element.CachedControlType == 50032))
                    return;
            }
            if (++visited > maxScan) { Truncate("node_limit"); return; }
            if (list && matches.Count >= maxNodes) { Truncate("node_limit"); return; }
            if (elementPid <= 0 || !SameSession((uint)elementPid, processId)) { anyPruned = true; return; }
            int[] runtimeId = element.GetCachedPropertyValue(30000) as int[] ?? Read(() => element.GetRuntimeId());
            string id = Guid.NewGuid().ToString("N");
            if (!preserveIdentities) _identities[id] = new(runtimeId, parentId, depth);
            ElementInfo info = BuildInfo(element, id, parentId, depth);
            string? childParentId = id;
            if (list)
            {
                if (!interactiveFilter || IsMeaningfulInteractive(info, depth))
                {
                    ElementInfo compact = Compact(info, out bool trimmedNode);
                    anyTrimmed |= trimmedNode;
                    int length = 210 + (compact.Name?.Length ?? 0) * 2 + (compact.Value?.Length ?? 0) * 2 +
                        (compact.AutomationId?.Length ?? 0) + (compact.ClassName?.Length ?? 0) + compact.SupportedPatterns.Length * 14;
                    if (length > budget) { Truncate("response_limit"); return; }
                    budget -= length;
                    matches.Add((compact, runtimeId));
                }
                else
                {
                    anyPruned = true;
                    childParentId = parentId;
                }
            }
            else if (ElementQuery.Matches(selector!, info, ancestors)) matches.Add((info, runtimeId));

            // Fast Win32 kernel leaf check: skip cross-process RPCs on childless Win32 leaf HWNDs.
            if (!childrenCached && depth > 0 && nh != IntPtr.Zero &&
                (info.ControlType is 50000 or 50002 or 50013 or 50020 ||
                 (info.ControlType == 50033 && info.ClassName?.StartsWith("WindowsForms10.Window.", StringComparison.Ordinal) == true)) &&
                GetWindow(nh, 5) == IntPtr.Zero)
                return;

            if (depth >= maxDepth)
            {
                if (childrenCached)
                {
                    IUIAutomationElementArray? cachedKids = element.GetCachedChildren();
                    if (cachedKids is not null)
                    {
                        try { if (cachedKids.Length > 0) Truncate("depth_limit"); }
                        finally { Marshal.ReleaseComObject(cachedKids); }
                    }
                }
                else
                {
                    IUIAutomationElement? probeChild = Read(() => walker.GetFirstChildElement(element));
                    if (probeChild is not null) { Truncate("depth_limit"); Marshal.ReleaseComObject(probeChild); }
                }
                return;
            }

            bool nextCached = !childrenCached && (depth + 1 < maxDepth);
            IUIAutomationElementArray? children = childrenCached
                ? element.GetCachedChildren()
                : Read(() => element.FindAllBuildCache(TreeScope.TreeScope_Children, condition, nextCached ? childCache : elemCache));
            if (children is null) return;
            ancestors.Add(info);
            try
            {
                int childCount = children.Length;
                for (int idx = 0; idx < childCount; idx++)
                {
                    if (visited >= maxScan || (list && (matches.Count >= maxNodes || budget < 700)))
                    {
                        Truncate(list && budget < 700 ? "response_limit" : "node_limit");
                        return;
                    }
                    IUIAutomationElement? child = children.GetElement(idx);
                    if (child is null) continue;
                    try { Walk(child, depth + 1, childParentId, nextCached); }
                    finally { Marshal.ReleaseComObject(child); }
                }
            }
            finally
            {
                ancestors.RemoveAt(ancestors.Count - 1);
                Marshal.ReleaseComObject(children);
            }
        }
    }

    private static ElementCheckResult EvaluateCheck(ElementSelector selector, List<(ElementInfo Info, int[] Runtime)> matches,
        bool complete, string? truncateReason, JsonElement? checkSpec)
    {
        if (selector.Index is int index)
        {
            if (index >= matches.Count)
                return complete ? new(false, true, matches.Count, "element_not_found")
                    : new(null, false, matches.Count, truncateReason ?? "node_limit");
            bool? ok = checkSpec.HasValue ? MatchesProperties(matches[index].Info, checkSpec.Value) : true;
            return new(ok, complete, matches.Count, ok.HasValue ? "ok" : "property_unavailable");
        }
        if (matches.Count > 1) return new(null, complete, matches.Count, "ambiguous_element");
        if (!complete) return new(null, false, matches.Count, truncateReason ?? "node_limit");
        if (matches.Count == 0) return new(false, true, 0, "element_not_found");
        bool? singleOk = checkSpec.HasValue ? MatchesProperties(matches[0].Info, checkSpec.Value) : true;
        return new(singleOk, true, 1, singleOk.HasValue ? "ok" : "property_unavailable");
    }

    private static bool? MatchesProperties(ElementInfo item, JsonElement check)
    {
        foreach (var prop in check.EnumerateObject())
        {
            if (prop.Name is "windowId" or "titleContains") continue;
            bool? equal = prop.Name switch
            {
                "name" => item.IsPassword ? null : item.Name == prop.Value.GetString(),
                "automationId" => item.AutomationId == prop.Value.GetString(),
                "value" => item.IsPassword || !item.SupportedPatterns.Contains("Value") ? null : item.Value == prop.Value.GetString(),
                "toggleState" => item.ToggleState is null ? null : item.ToggleState == prop.Value.GetString(),
                "expandState" => item.ExpandState is null ? null : item.ExpandState == prop.Value.GetString(),
                "selected" => item.Selected is null ? null : item.Selected == prop.Value.GetBoolean(),
                "focused" => item.Focused == prop.Value.GetBoolean(),
                "enabled" => item.Enabled == prop.Value.GetBoolean(),
                _ => null
            };
            if (equal != true) return equal;
        }
        return true;
    }

    private static string? ExpandName(object? raw) => raw is null ? null : Convert.ToInt32(raw) switch
        { 0 => "collapsed", 1 => "expanded", 2 => "partiallyExpanded", _ => null };

    private static bool TrySelectComboItem(IUIAutomationElement combo, string targetText, DispatchEvidence? dispatch,
        IUIAutomationCondition condition, IUIAutomationCacheRequest elemCache)
    {
        IUIAutomationExpandCollapsePattern? expander = null;
        bool expandedHere = false;
        try
        {
            try { expander = combo.GetCurrentPattern(10005) as IUIAutomationExpandCollapsePattern; } catch (COMException) { }
            if (expander is { CurrentExpandCollapseState: ExpandCollapseState.ExpandCollapseState_Collapsed })
            {
                dispatch?.Begin();
                expander.Expand();
                expandedHere = true;
            }
            IUIAutomationElementArray? items = combo.FindAllBuildCache(TreeScope.TreeScope_Descendants, condition, elemCache);
            if (items is not null)
            {
                try
                {
                    for (int i = 0, n = items.Length; i < n; i++)
                    {
                        IUIAutomationElement? item = items.GetElement(i);
                        if (item is null) continue;
                        try
                        {
                            if (item.CachedControlType is not (50007 or 50029) || item.CachedName != targetText ||
                                item.GetCurrentPattern(10010) is not IUIAutomationSelectionItemPattern sel) continue;
                            try { dispatch?.Begin(); sel.Select(); return true; }
                            finally { Marshal.ReleaseComObject(sel); }
                        }
                        finally { Marshal.ReleaseComObject(item); }
                    }
                }
                finally { Marshal.ReleaseComObject(items); }
            }
            return false;
        }
        catch (COMException) { return false; }
        finally
        {
            if (expandedHere && expander is not null) { try { expander.Collapse(); } catch (COMException) { } }
            if (expander is not null) Marshal.ReleaseComObject(expander);
        }
    }

    private static object Operate(IUIAutomationElement element, string id, string windowId, string method, JsonElement p,
        CancellationToken cancellation, Action beforeAction, DispatchEvidence? dispatch,
        IUIAutomationCondition condition, IUIAutomationCacheRequest elemCache)
    {
        cancellation.ThrowIfCancellationRequested();
        if (element.CurrentIsPassword != 0) throw new ApiException("password_element", "Password controls are not supported by element actions.");
        if (element.CurrentIsEnabled == 0) throw new ApiException("element_disabled", "The control is disabled.");
        int patternId = method switch
        {
            "element.invoke" => 10000, "element.setValue" => 10002,
            "element.toggle" => 10015, "element.select" => 10010,
            "element.expand" or "element.collapse" => 10005,
            _ => throw new ArgumentException("Unknown element action.")
        };
        string? text = null;
        if (method == "element.setValue")
        {
            text = p.GetProperty("value").GetString() ?? throw new ArgumentException("value must be a string.");
            if (text.Length > 4000 || text.Contains('\0')) throw new ArgumentException("value: at most 4000 characters, without NUL.");
        }
        bool isComboSet = method == "element.setValue" && element.CurrentControlType == 50003;
        object? pattern = null;
        try { pattern = element.GetCurrentPattern(patternId); }
        catch (COMException error) when (error.HResult == unchecked((int)0x80040200) && !isComboSet)
        {
            throw new ApiException("pattern_not_supported", "This control does not expose the requested UIA pattern.");
        }
        catch (COMException) when (isComboSet) { }
        if (pattern is null && !isComboSet)
            throw new ApiException("pattern_not_supported", "This control does not expose the requested UIA pattern.");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (dispatch is not null)
            {
                bool satisfied = p.TryGetProperty("expect", out JsonElement expect) &&
                    ManagedWorker.CheckExpected(expect, method, text, name => name switch
                    {
                        "windowId" => windowId, "name" => element.CurrentName, "automationId" => element.CurrentAutomationId,
                        "className" => element.CurrentClassName, "controlType" => element.CurrentControlType,
                        "enabled" => element.CurrentIsEnabled != 0, "focused" => element.CurrentHasKeyboardFocus != 0,
                        "value" => element.GetCurrentPropertyValue(30045) as string,
                        "selected" => element.GetCurrentPropertyValue(30079) as bool?,
                        "toggleState" => element.GetCurrentPropertyValue(30086) switch { 0 => "off", 1 => "on", 2 => "indeterminate", _ => null },
                        "expandState" => ExpandName(element.GetCurrentPropertyValue(30070)),
                        _ => throw new ArgumentException($"Unsupported element precondition: {name}.")
                    });
                beforeAction();
                cancellation.ThrowIfCancellationRequested();
                if (satisfied)
                    return new { elementId = id, method, performed = false, alreadySatisfied = true, dispatch = "not_sent", applicationResult = "already_satisfied" };
            }
            switch (method)
            {
                case "element.invoke": dispatch?.Begin(); ((IUIAutomationInvokePattern)pattern!).Invoke(); break;
                case "element.setValue":
                    if (isComboSet && TrySelectComboItem(element, text!, dispatch, condition, elemCache)) break;
                    var value = pattern as IUIAutomationValuePattern ?? throw new ApiException("pattern_not_supported", "ComboBox item matching value was not found.");
                    if (value.CurrentIsReadOnly != 0) throw new ApiException("element_read_only", "The control is read-only.");
                    dispatch?.Begin();
                    value.SetValue(text!);
                    break;
                case "element.toggle": dispatch?.Begin(); ((IUIAutomationTogglePattern)pattern!).Toggle(); break;
                case "element.select": dispatch?.Begin(); ((IUIAutomationSelectionItemPattern)pattern!).Select(); break;
                case "element.expand": dispatch?.Begin(); ((IUIAutomationExpandCollapsePattern)pattern!).Expand(); break;
                case "element.collapse": dispatch?.Begin(); ((IUIAutomationExpandCollapsePattern)pattern!).Collapse(); break;
            }
            dispatch?.Complete();
            return new ElementActionResult(id, method, true, "observe_again");
        }
        finally { if (pattern is not null) Marshal.ReleaseComObject(pattern); }
    }

    private static ElementInfo Compact(ElementInfo value, out bool trimmed)
    {
        bool t = false;
        return (value with
        {
            Name = Trim(value.Name, 128, ref t), Value = Trim(value.Value, 256, ref t),
            AutomationId = Trim(value.AutomationId, 96, ref t), ClassName = Trim(value.ClassName, 64, ref t)
        }, trimmed = t).Item1;
    }
    private static string? Trim(string? value, int max, ref bool trimmed)
    {
        if (value is null || value.Length <= max) return value;
        trimmed = true;
        return value[..max];
    }
}
