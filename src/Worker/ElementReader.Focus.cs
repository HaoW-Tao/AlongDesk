using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Interop.UIAutomationClient;

namespace AlongDesk;

internal sealed partial class ElementReader
{
    private IUIAutomation2 Automation => _automation ??= new CUIAutomation8
        { AutoSetFocus = 0, ConnectionTimeout = 1000, TransactionTimeout = 1000 };

    internal void VerifyFocusedSpec(JsonElement spec, uint foregroundPid)
    {
        IUIAutomationElement? focused = null;
        try
        {
            focused = Automation.GetFocusedElement();
            if (focused != null && SameSession((uint)focused.CurrentProcessId, foregroundPid) && MatchesFocusedSpec(focused, spec))
                return;
        }
        catch (COMException) { /* No reliable focus evidence. */ }
        finally { if (focused != null) Marshal.ReleaseComObject(focused); }
        throw new ApiException("focus_changed", "Focused control does not match expect.focused.") { Dispatch = "not_sent" };
    }

    internal static bool MatchesFocusedSpec(IUIAutomationElement element, JsonElement spec)
    {
        foreach (var field in spec.EnumerateObject())
        {
            bool match = field.Name switch
            {
                "automationId" => element.CurrentAutomationId == field.Value.GetString(),
                "name" => element.CurrentIsPassword == 0 && element.CurrentName == field.Value.GetString(),
                "nameContains" => element.CurrentIsPassword == 0 &&
                    element.CurrentName?.Contains(field.Value.GetString()!, StringComparison.OrdinalIgnoreCase) == true,
                "className" => element.CurrentClassName == field.Value.GetString(),
                "controlType" => element.CurrentControlType == field.Value.GetInt32(),
                "editable" => field.Value.GetBoolean() == (element.CurrentIsEnabled != 0 &&
                    (element.CurrentControlType is 50004 or 50030 || element.GetCurrentPropertyValue(30040) is true ||
                     element.GetCurrentPropertyValue(30043) is true && element.GetCurrentPropertyValue(30046) is false)),
                _ => false
            };
            if (!match) return false;
        }
        return true;
    }

    internal static IUIAutomationCacheRequest CreateCache(IUIAutomation2 automation)
    {
        var cache = automation.CreateCacheRequest();
        foreach (int propId in CachedProperties) cache.AddProperty(propId);
        return cache;
    }

    internal readonly record struct FocusDigest(FocusedElementInfo? FocusedElement, string? SelectedText,
        string? DocumentText, bool DocumentTextTruncated);

    internal static FocusDigest ReadFocus(IUIAutomationElement element, IntPtr window, uint pid, IUIAutomationTreeWalker walker,
        List<(ElementInfo Info, int[] Runtime)> matches, bool includeDocument)
    {
        if (!SameSession((uint)element.CachedProcessId, pid)) return default;
        int[] runtime = element.GetRuntimeId();
        var node = matches.FirstOrDefault(m => m.Runtime.SequenceEqual(runtime)).Info;
        if (node == null && !BelongsToWindow(element, window, walker)) return default;

        bool password = element.CachedIsPassword != 0;
        bool hasValue = element.GetCachedPropertyValue(30043) is true;
        string? value = hasValue && !password ? element.GetCachedPropertyValue(30045) as string : null;
        var rect = element.CachedBoundingRectangle;
        bool ignored = false;
        var info = new FocusedElementInfo(node?.ElementId, password ? null : Trim(element.CachedName, 128, ref ignored),
            Trim(value, 256, ref ignored), password, Trim(element.CachedAutomationId, 96, ref ignored), element.CachedControlType,
            Trim(element.CachedClassName, 64, ref ignored), element.CachedIsEnabled != 0,
            hasValue ? element.GetCachedPropertyValue(30046) is true : null,
            new(rect.left, rect.top, rect.right - rect.left, rect.bottom - rect.top));
        string? selected = null, document = includeDocument ? value : null;
        if (!password && element.GetCachedPropertyValue(30040) is true)
        {
            IUIAutomationTextPattern? text = null;
            try
            {
                text = element.GetCurrentPattern(10014) as IUIAutomationTextPattern;
                if (text != null)
                {
                    try { selected = Selection(text.GetSelection()); }
                    catch (COMException) { /* Some document providers do not expose selections. */ }
                    if (includeDocument) document = RangeText(text.DocumentRange, 4097);
                }
            }
            catch (COMException) { /* Keep the cached summary if the live range expired. */ }
            finally { if (text != null) Marshal.ReleaseComObject(text); }
        }
        bool truncated = false;
        return new(info, selected, Trim(document, 4096, ref truncated), truncated);
    }

    private static bool BelongsToWindow(IUIAutomationElement element, IntPtr window, IUIAutomationTreeWalker walker)
    {
        IUIAutomationElement? parent = null;
        try
        {
            for (int depth = 0; depth <= 24; depth++)
            {
                var current = parent ?? element;
                if (current.CurrentNativeWindowHandle == window) return true;
                var next = walker.GetParentElement(current);
                if (parent != null) Marshal.ReleaseComObject(parent);
                parent = next;
                if (parent == null) break;
            }
            return false;
        }
        finally { if (parent != null) Marshal.ReleaseComObject(parent); }
    }

    private static string? Selection(IUIAutomationTextRangeArray? ranges)
    {
        if (ranges == null) return null;
        try
        {
            StringBuilder result = new();
            int count = ranges.Length;
            for (int i = 0; i < count && result.Length < 512; i++)
                result.Append(RangeText(ranges.GetElement(i), 512 - result.Length));
            return result.Length == 0 ? null : result.ToString();
        }
        finally { Marshal.ReleaseComObject(ranges); }
    }

    private static string? RangeText(IUIAutomationTextRange? range, int limit)
    {
        if (range == null) return null;
        try { return range.GetText(limit); }
        finally { Marshal.ReleaseComObject(range); }
    }
}
