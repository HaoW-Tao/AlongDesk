using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

internal sealed partial class DesktopActions
{
    private sealed record Observation(WindowRef Window, Rectangle Bounds, Rectangle Client, Rectangle Desktop,
        uint Dpi, IntPtr Focus, int ExpiryVersion, long Created);

    private Observation? _observed;
    private bool _desktopObserved;
    private WindowRef? _modalParent;
    private DispatchEvidence? _dispatch;
    private readonly DesktopReceiver _receiver = new();
    private bool _keyboardAction;
    private string? _focusedElement;
    private JsonElement? _expectedReceiver;
    private CaptureRef? _inputCapture;
    public string? SelectedWindowId => Volatile.Read(ref _selected)?.Id;
    public Task MonitorInputAsync(CancellationToken cancellation) => Inputs.MonitorAsync(cancellation);

    public void ForgetObservation()
    {
        _observed = null;
        _capture = null;
        _elements.Clear();
        _receiver.Reset();
    }

    private ReceiverWindow ToReceiver(WindowRef window) =>
        new(window.Id, window.ProcessId, Title(window.Handle), ClassName(window.Handle),
            IsWindowEnabled(window.Handle) && !IsIconic(window.Handle));

    private WindowRef? TryReadChildWindow(IntPtr handle)
    {
        if (handle == IntPtr.Zero || !IsWindowVisible(handle)) return null;
        GetWindowThreadProcessId(handle, out uint pid);
        if (pid == 0 || !ProcessIdToSessionId(pid, out uint sid) || sid != options.SessionId) return null;
        try
        {
            using Process proc = Process.GetProcessById((int)pid);
            return new(handle, pid, proc.StartTime.ToUniversalTime().Ticks);
        }
        catch { return null; }
    }

    private ReceiverWindow? ReadForegroundReceiver() =>
        TryReadChildWindow(GetForegroundWindow()) is { } w ? ToReceiver(w) : null;

    private ReceiverWindow? WindowAtPointReceiver(int screenX, int screenY) =>
        TryReadChildWindow(GetAncestor(WindowFromPoint(new NativeDesktop.Point { X = screenX, Y = screenY }), 2)) is { } w ? ToReceiver(w) : null;

    private void RequireAllowedForegroundKeyboard()
    {
        if (options.AllowAnyExecutable) return;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || !IsWindowVisible(fg))
            throw new ApiException("focus_changed", "No visible foreground window for keyboard input.");
        GetWindowThreadProcessId(fg, out uint fgPid);
        if (fgPid == 0 || !ProcessIdToSessionId(fgPid, out uint sid) || sid != options.SessionId)
            throw new ApiException("app_not_allowed", "Foreground window does not belong to the child session.");
        RequireAllowed(ProcessExecutable(fgPid));
    }

    private static WindowRef ParseWindowRef(string windowId)
    {
        string[] identity = windowId.Split(':');
        if (identity.Length != 3) throw new ArgumentException("windowId 格式错误，请重新列出窗口。");
        return new(new IntPtr(long.Parse(identity[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture)),
            uint.Parse(identity[1]), long.Parse(identity[2]));
    }

    private WindowRef ResolveConditionWindow(JsonElement p)
    {
        string? requestedId = OptionalText(p, "windowId");
        if (requestedId is not null)
        {
            if (_selected?.Id == requestedId) { CheckWindow(_selected); return _selected; }
            if (_receiver is { State: ReceiverState.Anchored, Window.WindowId: var rwId } && rwId == requestedId)
            {
                WindowRef anchored = ParseWindowRef(requestedId);
                CheckWindow(anchored);
                return anchored;
            }
            throw new ApiException("window_changed", "The requested windowId does not match the active target.");
        }
        bool desktopActive = _observed is { Window.Handle: var h } && h == IntPtr.Zero;
        if (!desktopActive && _selected is not null) return RequireSelected();
        if (_receiver is { State: ReceiverState.Anchored, Window: { } rw })
        {
            WindowRef anchored = ParseWindowRef(rw.WindowId);
            CheckWindow(anchored);
            return anchored;
        }
        if (_selected is not null) return RequireSelected();
        throw new ApiException("no_window", "No target window is selected or anchored.");
    }

    private static object WithDpi(object result, uint dpi)
    {
        var json = JsonSerializer.SerializeToNode(result, Protocol.Json)!.AsObject();
        json["dpi"] = dpi;
        return json;
    }

    private static GuiThreadInfo ReadGuiThread(WindowRef window)
    {
        GuiThreadInfo info = new() { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        uint thread = GetWindowThreadProcessId(window.Handle, out _);
        if (thread == 0 || !GetGUIThreadInfo(thread, ref info))
            throw new ApiException("focus_changed", "Cannot verify keyboard focus for the selected window.");
        return info;
    }

    private static IntPtr FocusedHandle(WindowRef window) => ReadGuiThread(window).Focus;

    private void VerifyForeground(WindowRef window)
    {
        CheckForeground(window);
        if (!IsWindowEnabled(window.Handle))
            throw new ApiException("modal_active", "Select the modal window before continuing.");
    }

    private Observation ObserveDesktop()
    {
        _desktopObserved = true;
        Rectangle desktop = SystemInformation.VirtualScreen;
        uint dpi = GetDpiForSystem();
        if (dpi == 0) dpi = 96;
        return new(DesktopRef, desktop, desktop, desktop, dpi,
            IntPtr.Zero, Inputs.ExpiryVersion, Environment.TickCount64);
    }

    private Observation ObserveTarget()
    {
        _desktopObserved = false;
        WindowRef window = RequireSelected();
        VerifyForeground(window);
        uint dpi = GetDpiForWindow(window.Handle);
        if (dpi == 0) throw new ApiException("window_changed", "Cannot determine the selected window DPI.");
        return new(window, Bounds(window), ClientBounds(window), SystemInformation.VirtualScreen,
            dpi, FocusedHandle(window), Inputs.ExpiryVersion, Environment.TickCount64);
    }

    private static bool SameGeometry(Observation state, WindowRef window) =>
        state.Window == window && GetDpiForWindow(window.Handle) == state.Dpi &&
        state.Bounds == Bounds(window) && state.Client == ClientBounds(window) &&
        state.Desktop == SystemInformation.VirtualScreen;

    private void VerifyTarget(Observation? state, bool keyboard, bool allowFocusTransition = false)
    {
        if (state is null || Environment.TickCount64 - state.Created > 120000)
            throw new ApiException("stale_observation", "Observe the target again.");
        if (state.Window.Handle == IntPtr.Zero)
        {
            Inputs.CheckExpiry(state.ExpiryVersion);
            if (SystemInformation.VirtualScreen != state.Desktop)
                throw new ApiException("window_changed", "Child desktop geometry changed. Observe again.");
            return;
        }
        if (_selected is null)
            throw new ApiException("stale_observation", "Observe the selected window again.");
        VerifyForeground(state.Window);
        Inputs.CheckExpiry(state.ExpiryVersion);
        if (_inputCapture?.Source == "window") CheckCaptureBounds(_inputCapture);
        if (!SameGeometry(state, _selected))
            throw new ApiException("window_changed", "Target geometry or DPI changed. Observe again.");
        if (keyboard && !allowFocusTransition && FocusedHandle(state.Window) != state.Focus)
            throw new ApiException("focus_changed", "Keyboard focus moved within the window. Observe again.");
    }

    private void CheckManagedInput() => CheckManagedInput(null);

    private void CheckManagedInput(JsonElement? focusedSpec)
    {
        if (_keyboardAction) RequireAllowedForegroundKeyboard();
        if (focusedSpec is { } spec)
            _elements.VerifyFocusedSpec(spec, _observed!.Window.Handle == IntPtr.Zero ? _receiver.Window!.ProcessId : _observed.Window.ProcessId);
        if (_focusedElement is not null)
            _elements.RequireFocused(_focusedElement, _observed!.Window.ProcessId);
        VerifyTarget(_observed, _keyboardAction, allowFocusTransition: focusedSpec.HasValue);
        if (_observed?.Window.Handle == IntPtr.Zero && _keyboardAction)
            _receiver.VerifyContinuingKeyboard(ReadForegroundReceiver());
    }

    private async Task<object> ExecuteManagedAsync(string method, JsonElement p, CancellationToken cancellation)
    {
        if (method == "element.check")
            return await ExecuteCoreAsync(method, p, cancellation);
        bool keepObs = p.TryGetProperty("_keepManagedObservation", out var kmo) && kmo.GetBoolean();
        if (method == "element.wait" && keepObs)
        {
            WindowRef waitWindow = ResolveConditionWindow(p);
            object FindPreserved(CancellationToken token)
            {
                CheckWindow(waitWindow);
                VerifyForeground(waitWindow);
                object found = _elements.Find(waitWindow.Handle, waitWindow.ProcessId, waitWindow.Id, p, token, preserveIdentities: true);
                CheckWindow(waitWindow);
                return found;
            }
            object waited = await ElementQuery.WaitAsync(FindPreserved,
                p.TryGetProperty("timeoutSeconds", out JsonElement ew) ? ew.GetInt32() : 15, cancellation);
            if (_observed is { } obs && obs.Window == waitWindow && waitWindow.Handle != IntPtr.Zero)
                _observed = obs with { Focus = FocusedHandle(waitWindow) };
            return waited;
        }
        bool paired = method is ("window.capture" or "window.get") &&
            p.TryGetProperty("requirePreviousObservation", out var previousRequired) && previousRequired.GetBoolean();
        if (paired) VerifyTarget(_observed, keyboard: true);
        if (method is "window.capture" or "element.list" or "element.get" or "element.find" or "element.wait")
        {
            bool desktopCapture = method == "window.capture" && OptionalText(p, "source") == "desktop";
            ReceiverWindow? fgBefore = desktopCapture ? ReadForegroundReceiver() : null;
            var baseline = paired ? _observed! : desktopCapture ? ObserveDesktop() : ObserveTarget();
            if (!paired && _observed is { } previous && (desktopCapture || previous.Window.Handle == IntPtr.Zero ||
                !SameGeometry(previous, baseline.Window) ||
                previous.ExpiryVersion != baseline.ExpiryVersion || previous.Focus != baseline.Focus))
                ForgetObservation();
            object result = await ExecuteCoreAsync(method, p, cancellation);
            cancellation.ThrowIfCancellationRequested();
            VerifyTarget(baseline, keyboard: !desktopCapture);
            _observed = baseline;
            if (desktopCapture)
            {
                ReceiverWindow? fgAfter = ReadForegroundReceiver();
                if (fgBefore is not null && fgBefore.SameIdentity(fgAfter)) _receiver.Anchor(fgAfter, "observed_foreground");
                else _receiver.Reset();
            }
            else _receiver.Anchor(ToReceiver(baseline.Window), "selected_window");
            return method == "window.capture" ? WithDpi(result, baseline.Dpi) : result;
        }
        if (method == "window.get")
        {
            VerifyForeground(RequireSelected());
            object window = await ExecuteCoreAsync(method, p, cancellation);
            if (paired) VerifyTarget(_observed, keyboard: true);
            return window;
        }
        if (method is "window.select" or "process.launch") ForgetObservation();
        bool input = method.StartsWith("input.", StringComparison.Ordinal);
        bool element = method is "element.invoke" or "element.setValue" or "element.toggle" or "element.select" or "element.expand" or "element.collapse";
        if (!input && !element && method != "window.set")
        {
            object otherResult = await ExecuteCoreAsync(method, p, cancellation);
            if (method == "window.select" && _selected is { } sel)
                _receiver.Anchor(ToReceiver(sel), "selected_window");
            else if (method == "window.wait" && keepObs && !_desktopObserved &&
                     TryReadChildWindow(GetForegroundWindow()) is { } fgWin &&
                     IsWindowEnabled(fgWin.Handle) && !IsIconic(fgWin.Handle))
            {
                if (fgWin == _modalParent) _modalParent = null;
                else if (_selected is not null && _selected != fgWin) _modalParent ??= _selected;
                if (_selected != fgWin)
                {
                    _selected = fgWin;
                    _capture = null;
                    _elements.Clear();
                }
                _observed = ObserveTarget();
                _receiver.Anchor(ToReceiver(fgWin), "window_wait");
            }
            return otherResult;
        }
        bool succeeded = false;
        try
        {
            if (method is not ("input.keyUp" or "input.mouseUp"))
            {
                _keyboardAction = method is "input.keyDown" or "input.type" or "input.press";
                bool renewal = method is ("input.keyDown" or "input.mouseDown") &&
                    p.TryGetProperty("renew", out var renew) && renew.GetBoolean();
                JsonElement? focusedSpec = null;
                if (input && p.TryGetProperty("expect", out var expect))
                {
                    if (expect.ValueKind != JsonValueKind.Object) throw new ArgumentException("expect must be an object.");
                    foreach (var field in expect.EnumerateObject())
                    {
                        if (field.Name == "windowId")
                        {
                            if (_observed is null) throw new ApiException("stale_observation", "Observe the target again.");
                            string currentId = _observed.Window.Handle == IntPtr.Zero ? "desktop" : _selected!.Id;
                            if (field.Value.GetString() != currentId)
                                throw new ApiException("precondition_failed", "The target window changed.");
                        }
                        else if (field.Name == "focused" && _keyboardAction && field.Value.ValueKind == JsonValueKind.Object)
                            focusedSpec = field.Value;
                        else if (field.Name == "focusedElementId" && _keyboardAction)
                            _focusedElement = field.Value.GetString() ?? throw new ArgumentException("focusedElementId must be a string.");
                        else if (field.Name == "receiver")
                        {
                            if (field.Value.ValueKind != JsonValueKind.Object) throw new ArgumentException("expect.receiver must be an object.");
                            _expectedReceiver = field.Value;
                        }
                        else throw new ArgumentException($"Unsupported input precondition: {field.Name}.");
                    }
                }
                if (renewal)
                {
                    if (_observed?.Window.Handle == IntPtr.Zero) VerifyTarget(_observed, false);
                    else VerifyForeground(RequireSelected());
                }
                else VerifyTarget(_observed, _keyboardAction, allowFocusTransition: focusedSpec.HasValue);
                if (input && (!renewal || _focusedElement is not null))
                {
                    if (_observed is null) throw new ApiException("stale_observation", "Observe the target again.");
                    if (!renewal && _keyboardAction)
                    {
                        if (_observed.Window.Handle == IntPtr.Zero)
                            await _receiver.SettleAndVerifyKeyboardAsync(ReadForegroundReceiver, _expectedReceiver,
                                static (ms, ct) => Task.Delay(ms, ct), cancellation);
                        else if (_expectedReceiver is { } spec)
                        {
                            ReceiverWindow current = ToReceiver(_selected!);
                            if (!DesktopReceiver.MatchesSpec(current, spec))
                                throw new ApiException("precondition_failed", "Selected window does not match expect.receiver.");
                            _receiver.Anchor(current, "explicit_expect");
                        }
                    }
                    else if (!renewal && _expectedReceiver is { } ptrSpec && _observed.Window.Handle != IntPtr.Zero &&
                             !DesktopReceiver.MatchesSpec(ToReceiver(_selected!), ptrSpec))
                        throw new ApiException("precondition_failed", "Selected window does not match expect.receiver.");
                    CheckManagedInput(focusedSpec);
                }
            }
            object actionResult = await ExecuteCoreAsync(method, p, cancellation);
            succeeded = true;
            return actionResult;
        }
        finally
        {
            _keyboardAction = false;
            _focusedElement = null;
            _expectedReceiver = null;
            _inputCapture = null;
            if (!keepObs || !succeeded) ForgetObservation();
            else if (_observed is { } obs && obs.Window.Handle != IntPtr.Zero)
            {
                try
                {
                    if (_selected != obs.Window || Bounds(obs.Window) != obs.Bounds) ForgetObservation();
                    else
                    {
                        VerifyForeground(obs.Window);
                        _observed = obs with { Focus = FocusedHandle(obs.Window) };
                        _receiver.Anchor(ToReceiver(obs.Window), "selected_window");
                    }
                }
                catch { ForgetObservation(); }
            }
        }
    }
}
