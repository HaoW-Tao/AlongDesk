using System.Text.Json;

namespace AlongDesk;

internal sealed partial class ComputerObservation
{
    private static IEnumerable<string> Actions(ElementInfo e)
    {
        if (!e.Enabled || e.IsPassword) yield break;
        foreach (string pattern in e.SupportedPatterns)
        {
            switch (pattern)
            {
                case "Invoke": yield return "element.invoke"; break;
                case "Value" when e.ReadOnly != true: yield return "element.setValue"; break;
                case "Toggle": yield return "element.toggle"; break;
                case "SelectionItem": yield return "element.select"; break;
                case "ExpandCollapse":
                    yield return "element.expand";
                    yield return "element.collapse";
                    if (e.ControlType == 50003 && (!e.SupportedPatterns.Contains("Value") || e.ReadOnly == true)) yield return "element.setValue";
                    break;
            }
        }
    }

    private static bool Meaningful(ElementInfo e) => !e.Offscreen && (Actions(e).Any() ||
        e.Focused || e.Selected == true || !string.IsNullOrWhiteSpace(e.Value) ||
        e is { Depth: > 0, ControlType: 50020, Name.Length: > 0 }); // UIA Text

    private static bool IsChromeContainer(int controlType) =>
        controlType is 50037 or 50010 or 50021 or 50014 or 50022; // TitleBar, MenuBar, ToolBar, ScrollBar, StatusBar

    private static bool HasWorkspaceSemantics(ElementList tree, bool explicitSelector)
    {
        if (explicitSelector) return tree.Elements.Any(Meaningful);
        var byId = tree.Elements.ToDictionary(x => x.ElementId);
        bool UnderChrome(ElementInfo node)
        {
            ElementInfo? cur = node;
            int guard = 0;
            while (cur != null && guard++ < 20)
            {
                if (IsChromeContainer(cur.ControlType)) return true;
                cur = cur.ParentId != null && byId.TryGetValue(cur.ParentId, out var p) ? p : null;
            }
            return false;
        }
        return tree.Elements.Any(e => Meaningful(e) &&
            (!UnderChrome(e) || (e.Focused && (e.ControlType is 50004 or 50030 || e.SupportedPatterns.Contains("Value")))));
    }

    // UIA allocates fresh elementIds on every scan. Match within the same ancestor chain;
    // identical labels without unique identities are never disambiguated by position.
    private static Dictionary<string, int>? IndexTree(ElementList tree)
    {
        var keys = new Dictionary<string, string>();
        var index = new Dictionary<string, int>();
        for (int i = 0; i < tree.Elements.Length; i++)
        {
            var e = tree.Elements[i];
            string? parent = "";
            // A successful element.find can return one node without its ancestors.
            if (e.ParentId != null && tree.Elements.Length != 1 && !keys.TryGetValue(e.ParentId, out parent)) return null;
            if (e.AutomationId?.Length >= 96 || e.ClassName?.Length >= 64 ||
                (string.IsNullOrEmpty(e.AutomationId) && e.Name?.Length >= 128)) return null;
            var name = string.IsNullOrEmpty(e.AutomationId) ? e.Name : null;
            string key = parent + JsonSerializer.Serialize(new { e.AutomationId, e.ControlType, e.ClassName, name });
            if (!index.TryAdd(key, i) || !keys.TryAdd(e.ElementId, key)) return null;
        }
        return index;
    }

    private static object TreeView(Snapshot current, Snapshot? previous, bool requested, Dictionary<string, object?> diff)
    {
        var tree = current.Tree!;
        var nodes = tree.Elements;
        var old = previous?.Tree;
        List<object>? references = null;
        if (requested)
        {
            string? reason = old == null ? "baseline_unavailable" :
                previous!.Selector != current.Selector ? "selector_changed" :
                old.Truncated || tree.Truncated ? "incomplete_tree" : null;
            if (reason == null && IndexTree(old!) is { } before && IndexTree(tree) is { } now)
            {
                references = [];
                List<ElementInfo> updates = [];
                List<int> added = [], changed = [], moved = [];
                foreach (var (key, i) in now)
                {
                    var element = nodes[i];
                    if (!before.TryGetValue(key, out int j))
                    {
                        added.Add(i);
                        updates.Add(element);
                        references.Add(new { index = i, element.ElementId, element.ParentId });
                        continue;
                    }
                    references.Add(new { index = i, element.ElementId, element.ParentId, previousIndex = j });
                    if (i != j) moved.Add(i);
                    // A parentId is a per-observation handle too. Compare stable state only.
                    var prior = old!.Elements[j] with { ElementId = element.ElementId, ParentId = element.ParentId };
                    if (!JsonElement.DeepEquals(Json(prior), Json(element)))
                    {
                        changed.Add(i);
                        updates.Add(element);
                    }
                }
                var removed = before.Where(pair => !now.ContainsKey(pair.Key)).Select(pair => pair.Value).ToArray();
                diff["tree"] = new { status = "delta", added, changed, moved, removedPreviousIndices = removed };
                nodes = updates.ToArray();
            }
            else diff["tree"] = new { status = "full", reason = reason ?? "ambiguous_identity" };
        }

        return new
        {
            capturedAt = current.TreeAt,
            tree.Truncated, tree.Complete, tree.Reason,
            tree.FocusedElement, tree.SelectedText, tree.DocumentText, tree.DocumentTextTruncated,
            format = references == null ? "full" : "delta",
            elements = nodes,
            references,
            focusedElementId = tree.Elements.FirstOrDefault(e => e.Focused)?.ElementId,
            selectedElementIds = tree.Elements.Where(e => e.Selected == true).Select(e => e.ElementId),
            actions = tree.Elements.Select(e => new { e.ElementId, methods = Actions(e).ToArray() }).Where(row => row.methods.Length != 0)
        };
    }
}
