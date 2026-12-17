using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;
using System.Text.Json;
using AlongDesk;

internal static class ElementSmoke
{
    private static JsonElement Json(object p) => JsonSerializer.SerializeToElement(p, Protocol.Json);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Error(Action action, string code)
    {
        try { action(); throw new Exception("Expected " + code); }
        catch (ApiException error) { Check(error.Code == code, $"Expected {code}, got {error.Code}"); }
    }

    public static async Task RunAsync()
    {
        ElementInfo node = new() { ElementId = "e", WindowId = "w", Name = "Submit", AutomationId = "submit", ControlType = 50000,
            ClassName = "Button", Bounds = new(0, 0, 10, 10) };
        ElementInfo ancestor = node with { AutomationId = "panel", Name = "Settings" };
        ElementSelector selector = ElementQuery.Parse(Json(new { selector = new { automationId = "submit", name = "Submit", controlType = 50000,
            className = "Button", ancestor = new { automationId = "panel" } } }));
        Check(ElementQuery.Matches(selector, node, [ancestor]), "combined selector/ancestor");
        Check(!ElementQuery.Matches(selector, node with { Name = "submit" }, [ancestor]), "matching must be exact and case-sensitive");
        Check(!ElementQuery.Matches(selector, node, []), "missing ancestor accepted");
        Check(ElementQuery.SelectIndex(selector, 1, false) == 0, "unique result");
        Error(() => ElementQuery.SelectIndex(selector, 0, false), "element_not_found");
        Error(() => ElementQuery.SelectIndex(selector, 2, false), "ambiguous_element");
        Error(() => ElementQuery.SelectIndex(selector, 1, true), "element_search_incomplete");
        Check(ElementQuery.SelectIndex(selector with { Index = 1 }, 2, false) == 1, "explicit zero-based index");
        Error(() => ElementQuery.SelectIndex(selector with { Index = 2 }, 2, false), "element_not_found");
        foreach (object invalid in new object[] { new { selector = new { } }, new { selector = new { name = "x", index = -1 } },
            new { selector = new { automationID = "typo" } }, new { selector = new { name = "x", ancestor = new { name = "y", index = 0 } } } })
        {
            try { ElementQuery.Parse(Json(invalid)); throw new Exception("Invalid selector accepted"); }
            catch (Exception error) when (error is ArgumentException or JsonException) { }
        }
        Console.WriteLine("PASS UIA selector exact matching, ancestor, ambiguity, index and incomplete search");
        int attempts = 0;
        object found = await ElementQuery.WaitAsync(_ => ++attempts < 3 ? throw new ApiException("element_not_found", "waiting") : node, 2, default);
        Check(ReferenceEquals(found, node) && attempts == 3, "wait did not retry only missing element");
        try { await ElementQuery.WaitAsync(_ => throw new ApiException("ambiguous_element", "two"), 2, default); throw new Exception("Ambiguity retried"); }
        catch (ApiException error) { Check(error.Code == "ambiguous_element", "wait hid ambiguity"); }
        try { await ElementQuery.WaitAsync(_ => throw new ApiException("element_not_found", "waiting"), 1, default); throw new Exception("Missing timeout"); }
        catch (ApiException error) { Check(error.Code == "timeout", "wait timeout code"); }
        using CancellationTokenSource cancel = new(150);
        try { await ElementQuery.WaitAsync(_ => throw new ApiException("element_not_found", "waiting"), 20, cancel.Token); throw new Exception("Missing cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Console.WriteLine("PASS UIA wait appearance, timeout, external cancellation and immediate ambiguity");
    }

    public static async Task NativeAsync()
    {
        TaskCompletionSource<Fixture> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread ui = new(() =>
        {
            try
            {
                using Fixture form = new();
                Check(!VirtualDesktopHelper.SummonToCurrentDesktop(form) && !form.IsHandleCreated, "Summon created a hidden HWND");
                form.Shown += (_, _) => ready.SetResult(form);
                Application.Run(form);
                closed.SetResult();
            }
            catch (Exception error) { ready.TrySetException(error); closed.TrySetException(error); }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.IsBackground = true;
        ui.Start();
        Fixture fixture = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        IntPtr handle = fixture.Handle;
        uint pid = (uint)Environment.ProcessId;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(45));
        ElementReader reader = new();
        ElementInfo Find(object selector) => (ElementInfo)reader.Find(handle, pid, "fixture", Json(new { selector }), limit.Token);
        object Act(ElementInfo element, string method, string? value = null) => reader.Act(handle, pid, "fixture",
            Json(new { elementId = element.ElementId, value }), method, () => { }, limit.Token);
        try
        {
            CheckFocus(fixture, pid, reader, limit.Token);
            var shallow = Json(reader.Read(handle, pid, "fixture", Json(new { filter = "interactive", maxDepth = 1 }), false, limit.Token));
            Check(shallow.GetProperty("truncated").GetBoolean() && shallow.GetProperty("reason").GetString() == "depth_limit", "U01 missing depth limit");
            var compact = Json(reader.Read(handle, pid, "fixture", Json(new { filter = "interactive" }), false, limit.Token))
                .Deserialize<ElementList>(Protocol.Json)!;
            var saved = compact.Elements.Single(x => x.AutomationId == "AlreadyOn");
            Check(!compact.Complete && compact.Elements.All(x => x.AutomationId != "Settings"), "U02 expected pruned Settings group");
            ElementCheckResult Probe(object args) => reader.Check(handle, pid, "fixture", Json(args), limit.Token);
            var target = new { automationId = "AlreadyOn", ancestor = new { automationId = "Settings" } };
            Check(Probe(new { selector = target, check = new { toggleState = "on" } }).Matched == true, "U02/U04 lost checked control");
            string prefix = new('x', 256);
            foreach (string suffix in new[] { "a", "b", "" })
                Check(Probe(new { selector = new { automationId = "LongText" }, check = new { value = prefix + suffix } }).Matched == (suffix == "a"),
                    "U03 exact long value");
            Check(Probe(new { selector = new { name = "Duplicate" } }).Matched == null &&
                Probe(new { selector = target, maxDepth = 1 }).Matched == null, "U05 false unique or negative");
            await ElementQuery.WaitAsync(token => reader.Find(handle, pid, "fixture", Json(new { selector = target }),
                token, preserveIdentities: true), 1, limit.Token);
            Check(((ElementInfo)reader.Read(handle, pid, "fixture", Json(new { elementId = saved.ElementId }), true, limit.Token))
                .ToggleState == "on", "U06 condition query invalidated original ID");
            JsonElement listed = Json(reader.Read(handle, pid, "fixture", Json(new { maxNodes = 64, maxDepth = 12 }), false, limit.Token));
            Check(!listed.GetRawText().Contains("secret"), "password leaked");
            JsonElement listedText = listed.GetProperty("elements").EnumerateArray().Single(e => e.GetProperty("automationId").GetString() == "InputText");
            string listedParent = listedText.GetProperty("parentId").GetString()!;
            ElementInfo reread = (ElementInfo)reader.Read(handle, pid, "fixture", Json(new { elementId = listedText.GetProperty("elementId").GetString() }), true, limit.Token);
            Check(listedParent is not null && reread.ParentId == listedParent, "element.get lost the listed parent identity");
            ElementInfo parent = (ElementInfo)reader.Read(handle, pid, "fixture", Json(new { elementId = listedParent }), true, limit.Token);
            Check(parent.ParentId is null, "root should have no parent");
            ElementInfo text = Find(new { automationId = "InputText" });
            ElementInfo foundParent = (ElementInfo)reader.Read(handle, pid, "fixture", Json(new { elementId = text.ParentId }), true, limit.Token);
            Check(foundParent.ElementId == text.ParentId, "find returned an unresolvable parent reference");
            Check(text.SupportedPatterns.Contains("Value"), "Value pattern missing");
            Act(text, "element.setValue", "Hello AlongDesk");
            Error(() => reader.Read(handle, pid, "fixture", Json(new { elementId = text.ElementId }), true, limit.Token), "stale_element");
            Check(Find(new { automationId = "InputText" }).Value == "Hello AlongDesk", "setValue failed");
            ElementInfo toggle = Find(new { automationId = "EnableOutput" });
            Check(toggle.SupportedPatterns.Contains("Toggle") && toggle.ToggleState == "off", "Toggle pattern/state missing");
            Act(toggle, "element.toggle");
            Check(Find(new { automationId = "EnableOutput" }).ToggleState == "on", "toggle failed");
            ElementInfo choice = Find(new { name = "Two", controlType = 50007, ancestor = new { automationId = "Choice" } });
            Check(choice.SupportedPatterns.Contains("SelectionItem"), "SelectionItem pattern missing");
            Act(choice, "element.select");
            Check(Find(new { name = "Two", controlType = 50007 }).Selected == true, "select failed");
            ElementInfo combo = Find(new { automationId = "TierCombo" });
            Check(combo.SupportedPatterns.Contains("ExpandCollapse") && combo.ExpandState == "collapsed", "ComboBox ExpandCollapse missing");
            Act(combo, "element.expand");
            combo = Find(new { automationId = "TierCombo" });
            Check(combo.ExpandState == "expanded", "ComboBox expand failed");
            Act(combo, "element.collapse");
            combo = Find(new { automationId = "TierCombo" });
            Check(combo.ExpandState == "collapsed", "ComboBox collapse failed");
            Act(combo, "element.setValue", "Enterprise");
            Check(fixture.Invoke(() => ((ComboBox)fixture.Controls["TierCombo"]!).SelectedItem?.ToString()) == "Enterprise", "ComboBox setValue selection failed");
            ElementInfo submit = Find(new { automationId = "Submit" });
            Check(submit.SupportedPatterns.Contains("Invoke"), "Invoke pattern missing");
            Act(submit, "element.invoke");
            ElementInfo result = (ElementInfo)await ElementQuery.WaitAsync(_ => Find(new { automationId = "Result", name = "Submitted: Hello AlongDesk / Two" }), 5, limit.Token);
            Check(result.Name == "Submitted: Hello AlongDesk / Two", "example submit result");
            Error(() => Find(new { name = "Duplicate" }), "ambiguous_element");
            Check(Find(new { name = "Duplicate", index = 1 }).Name == "Duplicate", "explicit duplicate index");
            Error(() => reader.Find(handle, pid, "fixture", Json(new { selector = new { automationId = "InputText" }, maxNodes = 1 }), limit.Token), "element_search_incomplete");
            Error(() => Act(Find(new { automationId = "ReadOnly" }), "element.setValue", "changed"), "element_read_only");
            Error(() => Act(Find(new { automationId = "Disabled" }), "element.invoke"), "element_disabled");
            Error(() => Act(Find(new { automationId = "Secret" }), "element.setValue", "changed"), "password_element");
            Error(() => Act(Find(new { automationId = "Result" }), "element.setValue", "changed"), "pattern_not_supported");
            ElementInfo disappearing = Find(new { automationId = "Ephemeral" });
            fixture.Invoke(() => fixture.Controls["Ephemeral"]!.Dispose());
            Error(() => Act(disappearing, "element.invoke"), "stale_element");
            fixture.BeginInvoke(() =>
            {
                System.Windows.Forms.Timer appear = new() { Interval = 200 };
                appear.Tick += (_, _) => { appear.Stop(); appear.Dispose(); fixture.Controls.Add(new Button { Name = "Delayed", Text = "Delayed", Location = new(250, 320) }); };
                appear.Start();
            });
            ElementInfo delayed = (ElementInfo)await ElementQuery.WaitAsync(_ => Find(new { automationId = "Delayed" }), 5, limit.Token);
            Check(delayed.AutomationId == "Delayed", "wait missed a dynamically added control");
            ElementInfo stale = Find(new { automationId = "InputText" });
            reader.Clear();
            Error(() => reader.Read(handle, pid, "fixture", Json(new { elementId = stale.ElementId }), true, limit.Token), "stale_element");
            Console.WriteLine("PASS real UIA on the offscreen example fixture: find, value, toggle, selection, invoke, dynamic wait/disappearance, ambiguity, stale references and unsupported/disabled/read-only/password rejection");
        }
        finally
        {
            fixture.BeginInvoke(fixture.Close);
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static void CheckFocus(Fixture fixture, uint pid, ElementReader reader, CancellationToken ct)
    {
        // No foreground activation. Exercise the provider on two known Edit HWNDs independently of global focus.
        var handles = fixture.Invoke(() =>
        {
            var first = (TextBox)fixture.Controls["LongText"]!;
            first.Select(0, 10);
            return (first.Handle, fixture.Controls["ReadOnly"]!.Handle, fixture.Controls["Secret"]!.Handle);
        });
        IUIAutomation2 automation = new CUIAutomation8 { AutoSetFocus = 0 };
        var walker = automation.ControlViewWalker;
        var cache = ElementReader.CreateCache(automation);
        var first = automation.ElementFromHandleBuildCache(handles.Item1, cache);
        var second = automation.ElementFromHandleBuildCache(handles.Item2, cache);
        var secret = automation.ElementFromHandleBuildCache(handles.Item3, cache);
        try
        {
            var spec = Json(new { controlType = 50004, automationId = "LongText", editable = true });
            Check(ElementReader.MatchesFocusedSpec(first, spec) && !ElementReader.MatchesFocusedSpec(second, spec), "Edit drift");
            Check(!ElementReader.MatchesFocusedSpec(secret, Json(new { nameContains = "secret" })), "password name");
            var focus = ElementReader.ReadFocus(first, fixture.Handle, pid, walker, [], true);
            Check(focus.FocusedElement is { ElementId: null, AutomationId: "LongText" } &&
                focus.DocumentText == new string('x', 256) + "a" && !focus.DocumentTextTruncated, "unlisted document digest");
            Check(focus.SelectedText == new string('x', 10), $"UIA selection: {focus.SelectedText?.Length}");
            Check(ElementReader.ReadFocus(first, fixture.Handle, pid, walker, [], false).DocumentText == null, "unsolicited document");
            fixture.Invoke(() =>
            {
                var editor = (TextBox)fixture.Controls["LongText"]!;
                editor.Text = new string('Z', 4100);
                editor.SelectAll();
            });
            var longText = ElementReader.ReadFocus(first, fixture.Handle, pid, walker, [], true);
            Check(longText.SelectedText?.Length == 512 && longText.DocumentText?.Length == 4096 &&
                longText.DocumentTextTruncated, "text range limits");
            fixture.Invoke(() => { fixture.Controls["LongText"]!.Text = new string('x', 256) + "a"; });
            var protectedFocus = ElementReader.ReadFocus(secret, fixture.Handle, pid, walker, [], true);
            Check(protectedFocus.FocusedElement is { Name: null, Value: null, IsPassword: true } &&
                protectedFocus.DocumentText == null && protectedFocus.SelectedText == null, "password digest");
            Check(ElementReader.ReadFocus(first, handles.Item2, pid, walker, [], true).FocusedElement == null, "foreign window");
            var limited = Json(reader.Read(fixture.Handle, pid, "fixture", Json(new { maxNodes = 1, includeDocumentText = true }), false, ct));
            Check(limited.GetProperty("truncated").GetBoolean() && limited.GetProperty("focusedElement").ValueKind == JsonValueKind.Null,
                "inactive fixture leaked external focus");
            Error(() => reader.VerifyFocusedSpec(Json(new { automationId = Guid.NewGuid().ToString() }), pid), "focus_changed");
        }
        finally
        {
            foreach (object item in new object[] { first, second, secret, cache, walker, automation }) Marshal.ReleaseComObject(item);
        }
    }

    private sealed class Fixture : AlongDesk.Examples.DemoForm
    {
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        { get { CreateParams parameters = base.CreateParams; parameters.ExStyle |= 0x08000000; return parameters; } }
        public Fixture()
        {
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new(-20000, -20000);
            GroupBox group = new() { Name = "Settings", Text = "Settings", Location = new(0, 440) };
            group.Controls.Add(new CheckBox { Name = "AlreadyOn", Checked = true, Text = "Checked" });
            ComboBox tierCombo = new() { Name = "TierCombo", DropDownStyle = ComboBoxStyle.DropDownList, Location = new(210, 400) };
            tierCombo.Items.AddRange(["Standard", "Enterprise"]);
            tierCombo.SelectedIndex = 0;
            Controls.AddRange([
                group, tierCombo, new TextBox { Name = "LongText", Text = new string('x', 256) + "a", Location = new(210, 440) },
                new Button { Text = "Duplicate", Location = new(0, 320) }, new Button { Text = "Duplicate", Location = new(120, 320) },
                new TextBox { Name = "ReadOnly", ReadOnly = true, Location = new(0, 360) },
                new Button { Name = "Disabled", Text = "Disabled", Enabled = false, Location = new(120, 360) },
                new Button { Name = "Ephemeral", Text = "Ephemeral", Location = new(250, 360) },
                new TextBox { Name = "Secret", AccessibleName = "secret-name", Text = "secret-value", UseSystemPasswordChar = true, Location = new(0, 400) }
            ]);
        }
    }
}
