using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using static AlongDesk.NativeDesktop;

namespace AlongDesk;

internal sealed partial class DesktopActions(WorkerOptions options) : IDisposable
{
    private sealed record WindowRef(IntPtr Handle, uint ProcessId, long StartedAt)
    {
        public string Id => Handle == IntPtr.Zero ? "desktop" : $"{Handle.ToInt64():X}:{ProcessId}:{StartedAt}";
    }
    private static readonly WindowRef DesktopRef = new(IntPtr.Zero, 0, 0);
    private sealed record SurfaceRef(WindowRef Window, Rectangle Bounds, bool InputAllowed);
    private sealed record CaptureRef(string Id, WindowRef Window, Rectangle WindowBounds, Rectangle ImageBounds,
        Rectangle DesktopBounds, SurfaceRef[] Surfaces, DateTimeOffset CreatedAt, string Source = "screen");
    private WindowRef? _selected;
    private CaptureRef? _capture;
    private readonly PipeClient _host = new(options.HostSessionId);
    private readonly HashSet<string> _processTokens = [];
    private readonly ElementReader _elements = new();
    private readonly FrameStreamService _frames = new();
    private readonly FlightRecorder _recorder = new(options.FlightRecorderEnabled, options.FlightRecorderCapacity);
    private readonly ChildAudioTap _audio = new();
    private readonly string _workerId = options.Channel[Protocol.WorkerChannelPrefix.Length..];
    private byte[]? _lastPngBytes;

    public object FrameStatus => _frames.Status();
    public object RecorderStatus => _recorder.Status();

    public void Invalidate() { _selected = null; _modalParent = null; _desktopObserved = false; ForgetObservation(); _keyboardNeedsSelection = true; }
    public void Dispose() => _frames.Dispose();

    // A failed selection or observation must not synthesize even a key/button up.
    internal Task ReleaseOnErrorAsync(string method) =>
        method is "window.select" or "window.capture" ? Task.CompletedTask : ReleaseInputAsync();

    public async Task<object> ExecuteAsync(string method, JsonElement p, CancellationToken cancellation, DispatchEvidence? dispatch = null)
    {
        _dispatch = dispatch;
        Stopwatch sw = Stopwatch.StartNew();
        try
        {
            object result = options.ManagedComputer
                ? await ExecuteManagedAsync(method, p, cancellation)
                : await ExecuteCoreAsync(method, p, cancellation);
            if (_recorder.Enabled)
            {
                JsonElement jsonResult = JsonSerializer.SerializeToElement(result, Protocol.Json);
                _recorder.Record(method, p, sw.Elapsed.TotalMilliseconds, true, null, _selected?.Id, jsonResult, _lastPngBytes);
            }
            return result;
        }
        catch (Exception error)
        {
            if (_recorder.Enabled)
                _recorder.Record(method, p, sw.Elapsed.TotalMilliseconds, false, Protocol.ErrorCode(error), _selected?.Id, null, _lastPngBytes);
            if (method != "window.select")
            {
                if (options.ManagedComputer) ForgetObservation();
                else _capture = null;
            }
            await ReleaseOnErrorAsync(method);
            throw;
        }
        finally { _dispatch = null; }
    }

    private async Task<object> ExecuteCoreAsync(string method, JsonElement p, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        switch (method)
        {
            case "window.list": return ListWindows(p);
            case "window.select":
                RequireNoHeldInput();
                WindowRef selected = ParseWindowRef(Text(p, "windowId"));
                await FocusAsync(selected, cancellation);
                object description = Describe(selected);
                ForgetObservation();
                _modalParent = null;
                _desktopObserved = false;
                _selected = selected;
                _dispatch?.Complete();
                return description;
            case "window.capture":
                string source = OptionalText(p, "source") ?? "screen";
                return source switch { "screen" => await CaptureAsync(p, cancellation),
                    "window" => await CaptureWindowAsync(p, cancellation),
                    "desktop" => await CaptureDesktopAsync(p, cancellation),
                    _ => throw new ArgumentException("source must be screen, window or desktop.") };
            case "frame.start":
            {
                WindowRef frameWindow = RequireSelected();
                JsonElement hostStatus = await _host.CallAsync("session.status", new { }, cancellation);
                if (hostStatus.TryGetProperty("enableFrameStream", out JsonElement enabledProp) && !enabledProp.GetBoolean())
                    throw new ApiException("frame_stream_unavailable", "Frame stream is disabled in Host settings.");
                if (IsIconic(frameWindow.Handle))
                    throw new ApiException("capture_unavailable", "Restore the minimized window before starting frame stream.");
                if (DwmGetWindowAttribute(frameWindow.Handle, 9, out Rect dwmFrame, Marshal.SizeOf<Rect>()) != 0)
                    dwmFrame = new Rect { Left = Bounds(frameWindow).Left, Top = Bounds(frameWindow).Top, Right = Bounds(frameWindow).Right, Bottom = Bounds(frameWindow).Bottom };
                string frameSource = OptionalText(p, "source") ?? "client";
                if (frameSource is not ("client" or "window")) throw new ArgumentException("source must be client or window.");
                int maxFps = p.TryGetProperty("maxFps", out JsonElement fpsProp) ? fpsProp.GetInt32() : 30;
                return _frames.Start(_workerId, frameWindow.Handle, frameSource == "client", maxFps,
                    dwmFrame.Rectangle, ClientBounds(frameWindow));
            }
            case "frame.status": return _frames.Status();
            case "frame.stop": return _frames.Stop();
            case "recorder.status": return _recorder.Status();
            case "recorder.set":
                return _recorder.Set(
                    p.TryGetProperty("enabled", out JsonElement recEn) ? recEn.GetBoolean() : null,
                    p.TryGetProperty("capacity", out JsonElement recCap) ? recCap.GetInt32() : null);
            case "recorder.clear": return _recorder.Clear();
            case "recorder.export":
                return _recorder.Export(Text(p, "outputPath"), p.TryGetProperty("overwrite", out JsonElement ow) && ow.GetBoolean());
            case "audio.status": return _audio.Status();
            case "audio.sample":
                int audioMs = p.TryGetProperty("durationMs", out JsonElement durProp) ? durProp.GetInt32() : 250;
                bool includeWav = p.TryGetProperty("includeWavBase64", out JsonElement wavProp) && wavProp.GetBoolean();
                return await _audio.SampleAsync(audioMs, includeWav, cancellation);
            case "window.get": return Describe(RequireSelected());
            case "window.set": return await SetWindowAsync(p, cancellation);
            case "element.list":
            case "element.get":
                WindowRef target = RequireSelected();
                object elements = _elements.Read(target.Handle, target.ProcessId, target.Id, p, method == "element.get", cancellation);
                CheckWindow(target);
                return elements;
            case "element.check":
                WindowRef checkWindow = options.ManagedComputer ? ResolveConditionWindow(p) : RequireSelected();
                ElementCheckResult checkedElement = _elements.Check(checkWindow.Handle, checkWindow.ProcessId, checkWindow.Id, p, cancellation);
                CheckWindow(checkWindow);
                return checkedElement;
            case "element.find":
            case "element.wait":
                WindowRef searchWindow = RequireSelected();
                object FindElement(CancellationToken token)
                {
                    CheckWindow(searchWindow);
                    if (options.ManagedComputer) VerifyForeground(searchWindow);
                    object result = _elements.Find(searchWindow.Handle, searchWindow.ProcessId, searchWindow.Id, p, token);
                    CheckWindow(searchWindow);
                    return result;
                }
                return method == "element.find" ? FindElement(cancellation) : await ElementQuery.WaitAsync(FindElement,
                    p.TryGetProperty("timeoutSeconds", out JsonElement elementWait) ? elementWait.GetInt32() : 15, cancellation);
            case "element.invoke":
            case "element.setValue":
            case "element.toggle":
            case "element.select":
            case "element.expand":
            case "element.collapse":
                WindowRef actionWindow = RequireSelected();
                if (!(p.TryGetProperty("_keepManagedObservation", out JsonElement keepElementCap) && keepElementCap.GetBoolean()))
                    _capture = null;
                return _elements.Act(actionWindow.Handle, actionWindow.ProcessId, actionWindow.Id, p, method,
                    elementPid =>
                    {
                        if (elementPid != actionWindow.ProcessId && !options.AllowAnyExecutable)
                            RequireAllowed(ProcessExecutable(elementPid));
                        if (options.ManagedComputer) VerifyTarget(_observed, keyboard: false);
                        else CheckWindow(actionWindow);
                        RequireNoHeldInput();
                    }, cancellation, _dispatch);
            case "clipboard.get": return await TextClipboard.ExecuteAsync(p, false, cancellation);
            case "clipboard.set": return await TextClipboard.ExecuteAsync(p, true, cancellation);
            case "process.get":
            case "process.wait":
                string token = Text(p, "processToken");
                if (!_processTokens.Contains(token)) return new { processToken = token, state = "unknown", reason = "not_launched_by_this_worker", timedOut = false };
                return await _host.CallAsync(method, p, cancellation);
            case "window.wait":
                int seconds = p.TryGetProperty("timeoutSeconds", out JsonElement wait) ? wait.GetInt32() : 15;
                if (seconds is < 1 or > 90) throw new ArgumentException("timeoutSeconds 范围为 1～90。");
                if (!p.TryGetProperty("processId", out _) && string.IsNullOrWhiteSpace(OptionalText(p, "titleContains")))
                    throw new ArgumentException("等待窗口需要 processId 或 titleContains。");
                bool requireForeground = p.TryGetProperty("requireForeground", out JsonElement rf) && rf.GetBoolean();
                int maxResults = MaxWindowResults(p);
                using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(TimeSpan.FromSeconds(seconds));
                    while (true)
                    {
                        WindowRef[] matches = FindWindows(p);
                        if (requireForeground)
                        {
                            IntPtr fg = GetForegroundWindow();
                            matches = matches.Where(w => w.Handle == fg && !IsIconic(w.Handle) && IsWindowEnabled(w.Handle)).ToArray();
                        }
                        if (matches.Length > 0)
                        {
                            if (options.ManagedComputer && requireForeground && matches.Length == 1)
                                _receiver.Anchor(ToReceiver(matches[0]), "window_wait");
                            return new { windows = matches.Take(maxResults).Select(Describe).ToArray(), truncated = matches.Length > maxResults };
                        }
                        await Task.Delay(150, limit.Token);
                    }
                }
            case "process.launch": return await LaunchAsync(p, cancellation);
            case "input.click":
            case "input.type":
            case "input.press":
            case "input.hover":
            case "input.scroll":
            case "input.drag":
            case "input.keyDown":
            case "input.keyUp":
            case "input.mouseDown":
            case "input.mouseUp":
            case "input.move":
                return await InputAsync(method, p, cancellation);
            default: throw new ApiException("unknown_method", $"执行器不支持 {method}。");
        }
    }

    private async Task<object> LaunchAsync(JsonElement p, CancellationToken cancellation)
    {
        string executable = Path.GetFullPath(Text(p, "executable"));
        RequireAllowed(executable);
        Dictionary<string, JsonElement> parameters = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(p.GetRawText())!;
        if (SessionGeneration.HasValue) parameters["sessionGeneration"] = JsonSerializer.SerializeToElement(SessionGeneration);
        parameters["sessionId"] = JsonSerializer.SerializeToElement(options.SessionId);
        cancellation.ThrowIfCancellationRequested();
        _dispatch?.Begin();
        JsonElement result = await _host.CallAsync("process.launch", parameters, cancellation);
        _dispatch?.Complete();
        _processTokens.Add(result.GetProperty("processToken").GetString()!);
        return result;
    }

    private WindowRef RequireSelected()
    {
        if (_selected is { } current && !IsWindowVisible(current.Handle) &&
            _modalParent is { } parent && IsWindowVisible(parent.Handle) && GetForegroundWindow() == parent.Handle)
        {
            _selected = parent;
            _modalParent = null;
        }
        WindowRef window = _selected ?? throw new ApiException("no_window", options.ManagedComputer
            ? "No window selected. Pass scope:\"desktop\" to observe the full child desktop, or select a window from scope:\"windows\"."
            : "Select a window first.");
        CheckWindow(window);
        return window;
    }

    private async Task<object> SetWindowAsync(JsonElement p, CancellationToken cancellation)
    {
        WindowRef window = RequireSelected();
        string? state = OptionalText(p, "state");
        bool hasBounds = p.TryGetProperty("bounds", out JsonElement rectangle);
        if (state is not (null or "normal" or "minimized" or "maximized"))
            throw new ArgumentException("state must be normal, minimized or maximized.");
        if (state is null && !hasBounds) throw new ArgumentException("bounds or state is required.");
        if (hasBounds && (state is "minimized" or "maximized" || state is null && (IsZoomed(window.Handle) || IsIconic(window.Handle))))
            throw new ArgumentException("Set state:normal when setting bounds of a minimized/maximized window.");
        Rectangle? requested = null;
        if (hasBounds)
        {
            int x = rectangle.GetProperty("x").GetInt32(), y = rectangle.GetProperty("y").GetInt32();
            int width = rectangle.GetProperty("width").GetInt32(), height = rectangle.GetProperty("height").GetInt32();
            if (width is < 64 or > 16384 || height is < 64 or > 16384 || x is < -32768 or > 32768 || y is < -32768 or > 32768)
                throw new ArgumentException("Window bounds are outside the supported range.");
            requested = new Rectangle(x, y, width, height);
            if (!SystemInformation.VirtualScreen.IntersectsWith(requested.Value))
                throw new ArgumentException("Window must intersect the child desktop.");
        }
        RequireNoHeldInput();
        _capture = null;
        _elements.Clear();
        if (state is not null)
        {
            _dispatch?.Begin();
            if (ShowWindowAsync(window.Handle, state switch { "minimized" => 6, "maximized" => 3, _ => 1 }))
                _dispatch?.Acknowledge();
        }
        if (requested is { } bounds)
        {
            if (state == "normal") await Task.Delay(100, cancellation);
            CheckWindow(window);
            _dispatch?.Begin();
            if (!SetWindowPos(window.Handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x4014))
                throw new ApiException("window_set_failed", "Windows rejected the bounds request.");
            _dispatch?.Acknowledge();
        }
        _dispatch?.Complete();
        await Task.Delay(150, cancellation);
        CheckWindow(window);
        string actualState = IsIconic(window.Handle) ? "minimized" : IsZoomed(window.Handle) ? "maximized" : "normal";
        return new { window = Describe(window), applied = (state is null || actualState == state) &&
            (requested is null || Bounds(window) == requested.Value), applicationResult = "observe_again" };
    }

    private async Task<object> CaptureWindowAsync(JsonElement p, CancellationToken cancellation)
    {
        WindowRef window = RequireSelected();
        _capture = null;
        if (IsIconic(window.Handle)) throw new ApiException("capture_unavailable", "Restore the minimized window before WGC capture.");
        Rectangle bounds = Bounds(window);
        if (DwmGetWindowAttribute(window.Handle, 9, out Rect frameBounds, Marshal.SizeOf<Rect>()) != 0)
            throw new ApiException("capture_unavailable", "Cannot determine the WGC frame origin.");
        Rectangle frameRect = frameBounds.Rectangle;
        Rectangle region = frameRect;
        if (p.TryGetProperty("crop", out JsonElement windowCrop))
        {
            var requested = new Rectangle(windowCrop.GetProperty("x").GetInt32(), windowCrop.GetProperty("y").GetInt32(),
                windowCrop.GetProperty("width").GetInt32(), windowCrop.GetProperty("height").GetInt32());
            region = Rectangle.Intersect(region, requested);
            if (region.Width <= 0 || region.Height <= 0)
                throw new ApiException("capture_unavailable", "The requested area does not intersect this capture.");
        }
        using Bitmap bitmap = await WindowCapture.CaptureAsync(window.Handle, cancellation);
        cancellation.ThrowIfCancellationRequested();
        CheckWindow(window);
        if (Bounds(window) != bounds || bitmap.Width != frameRect.Width || bitmap.Height != frameRect.Height)
            throw new ApiException("window_changed", "WGC dimensions and window bounds differ; capture again.");
        bool returnImageBase64 = p.TryGetProperty("returnImageBase64", out JsonElement ib) && ib.GetBoolean();
        bool writeFile = !p.TryGetProperty("writeFile", out JsonElement wf) || wf.GetBoolean();
        byte[] pngBytes;
        Size imageSize;
        if (region != frameRect)
        {
            using Bitmap cropped = bitmap.Clone(new Rectangle(region.X - frameRect.X, region.Y - frameRect.Y, region.Width, region.Height),
                PixelFormat.Format32bppArgb);
            pngBytes = CaptureEncoding.EncodeCapturePng(cropped, p, out imageSize);
        }
        else pngBytes = CaptureEncoding.EncodeCapturePng(bitmap, p, out imageSize);
        _lastPngBytes = pngBytes;
        string? path = writeFile ? WriteCaptureFile(pngBytes) : null;
        _capture = new(Guid.NewGuid().ToString("N"), window, bounds, region, SystemInformation.VirtualScreen,
            [new(window, region, true)], DateTimeOffset.UtcNow, "window");
        return new { source = "window", captureId = _capture.Id, windowId = window.Id, path,
            width = region.Width, height = region.Height, imageWidth = imageSize.Width, imageHeight = imageSize.Height,
            coordinateSpace = "image_pixels", sessionId = options.SessionId,
            capturedAt = _capture.CreatedAt, imageOrigin = new { x = region.X, y = region.Y }, window = Describe(window),
            inputRequires = "foreground_and_unoccluded_hit_test", relatedPopupsIncluded = false,
            imageBase64 = returnImageBase64 ? Convert.ToBase64String(pngBytes) : null };
    }

    private Task<object> CaptureDesktopAsync(JsonElement parameters, CancellationToken cancellation)
    {
        _capture = null;
        Rectangle desktop = SystemInformation.VirtualScreen;
        Rectangle region = desktop;
        if (parameters.TryGetProperty("crop", out JsonElement crop))
        {
            var requested = new Rectangle(crop.GetProperty("x").GetInt32(), crop.GetProperty("y").GetInt32(),
                crop.GetProperty("width").GetInt32(), crop.GetProperty("height").GetInt32());
            region = Rectangle.Intersect(region, requested);
        }
        if (region.Width <= 0 || region.Height <= 0 || (long)region.Width * region.Height > 16777216)
            throw new ApiException("capture_unavailable", "请求的子桌面区域不在可见屏幕内或超过 1600 万像素。");
        WindowRef? fgBefore = TryReadChildWindow(GetForegroundWindow());
        using Bitmap bitmap = new(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(region.Location, System.Drawing.Point.Empty, region.Size);
        cancellation.ThrowIfCancellationRequested();
        if (SystemInformation.VirtualScreen != desktop)
            throw new ApiException("window_changed", "截图期间子桌面尺寸发生改变，请重新截图。");
        WindowRef? fgAfter = TryReadChildWindow(GetForegroundWindow());
        object? foregroundWindow = fgBefore is not null && fgBefore == fgAfter ? Describe(fgAfter) : null;
        bool returnImageBase64 = parameters.TryGetProperty("returnImageBase64", out JsonElement ib) && ib.GetBoolean();
        bool writeFile = !parameters.TryGetProperty("writeFile", out JsonElement wf) || wf.GetBoolean();
        byte[] pngBytes = CaptureEncoding.EncodeCapturePng(bitmap, parameters, out Size imageSize);
        _lastPngBytes = pngBytes;
        string? path = writeFile ? WriteCaptureFile(pngBytes) : null;
        uint dpi = GetDpiForSystem();
        if (dpi == 0) dpi = 96;
        _capture = new(Guid.NewGuid().ToString("N"), DesktopRef, desktop, region, desktop,
            [new(DesktopRef, region, true)], DateTimeOffset.UtcNow, "desktop");
        GetCursorPos(out NativeDesktop.Point cursor);
        var desktopDesc = new { windowId = "desktop", processId = 0u, title = "Child Desktop", className = "Desktop",
            minimized = false, state = "normal", enabled = true, foreground = true, ownerHandle = "0",
            dpi, bounds = desktop, clientBounds = desktop };
        return Task.FromResult<object>(new { source = "desktop", captureId = _capture.Id, windowId = "desktop", path,
            width = region.Width, height = region.Height, imageWidth = imageSize.Width, imageHeight = imageSize.Height,
            coordinateSpace = "image_pixels", sessionId = options.SessionId,
            capturedAt = _capture.CreatedAt, dpi, window = desktopDesc, foregroundWindow,
            imageOrigin = new { x = region.Left, y = region.Top },
            cursor = new { x = cursor.X - region.Left, y = cursor.Y - region.Top },
            surfaces = new[] { new { windowId = "desktop", className = "Desktop", x = 0, y = 0,
                width = region.Width, height = region.Height, inputAllowed = true } },
            imageBase64 = returnImageBase64 ? Convert.ToBase64String(pngBytes) : null });
    }

    private string WriteCaptureFile(byte[] pngBytes)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        string path = Path.Combine(options.OutputDirectory, "capture.png");
        File.WriteAllBytes(path + ".tmp", pngBytes);
        File.Move(path + ".tmp", path, overwrite: true);
        return path;
    }

    private static int MaxWindowResults(JsonElement p)
    {
        int limit = p.TryGetProperty("maxResults", out JsonElement value) ? value.GetInt32() : 32;
        if (limit is < 1 or > 128) throw new ArgumentException("maxResults 范围为 1～128。");
        return limit;
    }

    private object ListWindows(JsonElement p)
    {
        int maxResults = MaxWindowResults(p);
        WindowRef[] windows = FindWindows(p);
        return new { windows = windows.Take(maxResults).Select(Describe).ToArray(), truncated = windows.Length > maxResults };
    }

    private WindowRef[] FindWindows(JsonElement p)
    {
        List<WindowRef> windows = [];
        string? title = OptionalText(p, "titleContains");
        uint? pid = p.TryGetProperty("processId", out JsonElement value) ? value.GetUInt32() : null;
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle)) return true;
            GetWindowThreadProcessId(handle, out uint processId);
            if (pid.HasValue && pid.Value != processId) return true;
            try
            {
                using Process process = Process.GetProcessById((int)processId);
                if ((uint)process.SessionId != options.SessionId) return true;
                RequireAllowed(ProcessExecutable(processId));
                if (title is not null && !Title(handle).Contains(title, StringComparison.OrdinalIgnoreCase)) return true;
                windows.Add(new(handle, processId, process.StartTime.ToUniversalTime().Ticks));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception or ApiException or NotSupportedException) { }
            return true;
        }, IntPtr.Zero);
        return windows.ToArray();
    }

    private object Describe(WindowRef window)
    {
        var result = new { windowId = window.Id, processId = window.ProcessId,
        title = Title(window.Handle), className = ClassName(window.Handle), minimized = IsIconic(window.Handle),
        state = IsIconic(window.Handle) ? "minimized" : IsZoomed(window.Handle) ? "maximized" : "normal",
        enabled = IsWindowEnabled(window.Handle), foreground = GetForegroundWindow() == window.Handle,
        ownerHandle = GetWindow(window.Handle, 4).ToInt64().ToString("X"), bounds = Bounds(window), clientBounds = ClientBounds(window) };
        return options.ManagedComputer ? WithDpi(result, GetDpiForWindow(window.Handle)) : result;
    }

    private static Rectangle ClientBounds(WindowRef window)
    {
        if (!GetClientRect(window.Handle, out Rect client)) return Bounds(window);
        NativeDesktop.Point origin = new() { X = client.Left, Y = client.Top };
        if (!ClientToScreen(window.Handle, ref origin)) return Bounds(window);
        return new Rectangle(origin.X, origin.Y, Math.Max(0, client.Right - client.Left), Math.Max(0, client.Bottom - client.Top));
    }

    private static string ClassName(IntPtr window)
    {
        StringBuilder name = new(256);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    private static bool OwnedBy(IntPtr popup, IntPtr owner)
    {
        for (int depth = 0; popup != IntPtr.Zero && depth < 16; depth++)
        {
            popup = GetWindow(popup, 4);
            if (popup == owner) return true;
        }
        return false;
    }

    private bool RelatedPopup(IntPtr popup, WindowRef owner)
    {
        uint popupThread = GetWindowThreadProcessId(popup, out uint pid);
        uint ownerThread = GetWindowThreadProcessId(owner.Handle, out _);
        if (pid != owner.ProcessId || popupThread != ownerThread || !IsWindowVisible(popup) || IsIconic(popup)) return false;
        string name = ClassName(popup);
        long extendedStyle = GetWindowLongPtr(popup, -20).ToInt64();
        long style = GetWindowLongPtr(popup, -16).ToInt64();
        bool transient = name == "#32768" || (extendedStyle & 0x08000080) != 0 ||
            ((style & 0x80000000L) != 0 && (style & 0x00C00000) == 0); // captionless WS_POPUP, e.g. ToolStripDropDown
        if (transient && OwnedBy(popup, owner.Handle)) return true;
        GuiThreadInfo info = new() { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        // A standard ComboLBox can have no GW_OWNER. Tie it to the active dialog
        // through the same GUI thread's mouse capture and keyboard focus.
        if (options.ManagedComputer && name == "ComboLBox")
            return GetGUIThreadInfo(ownerThread, ref info) &&
                ManagedWorker.CapturedComboList(owner.Handle, popup, info, GetAncestor(info.Focus, 2));
        return name == "#32768" && GetGUIThreadInfo(ownerThread, ref info) &&
            (info.Flags & 4) != 0 && GetAncestor(info.MenuOwner, 2) == owner.Handle;
    }

    private SurfaceRef[] Surfaces(WindowRef owner)
    {
        List<SurfaceRef> surfaces = [new(owner, Bounds(owner), true)];
        EnumWindows((handle, _) =>
        {
            if (handle == owner.Handle || !RelatedPopup(handle, owner)) return true;
            WindowRef popup = new(handle, owner.ProcessId, owner.StartedAt);
            if (GetWindowRect(handle, out Rect rectangle) && rectangle.Rectangle.Width > 0 && rectangle.Rectangle.Height > 0)
                surfaces.Add(new(popup, rectangle.Rectangle, !ClassName(handle).Contains("tooltips_class32", StringComparison.OrdinalIgnoreCase)));
            return true;
        }, IntPtr.Zero);
        return surfaces.OrderBy(s => s.Window.Handle.ToInt64()).ToArray();
    }

    private static string Title(IntPtr handle)
    {
        StringBuilder title = new(97);
        GetWindowText(handle, title, title.Capacity);
        return title.ToString();
    }

    private void CheckWindow(WindowRef window)
    {
        GetWindowThreadProcessId(window.Handle, out uint pid);
        if (pid != window.ProcessId || !IsWindowVisible(window.Handle))
            throw new ApiException("window_changed", "窗口已关闭或句柄已变化，请重新列出窗口。");
        using Process process = Process.GetProcessById((int)pid);
        if (!ProcessIdToSessionId(pid, out uint sessionId) || sessionId != options.SessionId ||
            process.StartTime.ToUniversalTime().Ticks != window.StartedAt)
            throw new ApiException("window_changed", "窗口进程或会话已变化。");
        RequireAllowed(ProcessExecutable(pid));
    }

    private void RequireAllowed(string executable)
    {
        if (options.AllowAnyExecutable) return;
        if (!options.AllowedExecutables.Contains(executable, StringComparer.OrdinalIgnoreCase))
            throw new ApiException("app_not_allowed", "此应用不在执行器的 --allow-exe 范围内。");
    }

    private static bool Focused(IntPtr handle) => GetForegroundWindow() == handle && !IsIconic(handle);

    private static void Activate(IntPtr handle)
    {
        BringWindowToTop(handle);
        SetForegroundWindow(handle);
        SetActiveWindow(handle);
    }

    private void ActivateWithForeground(IntPtr target, IntPtr foreground)
    {
        uint foregroundThread = GetWindowThreadProcessId(foreground, out uint pid);
        uint current = GetCurrentThreadId();
        if (foregroundThread == 0 || foregroundThread == current ||
            !ProcessIdToSessionId(pid, out uint session) || session != options.SessionId ||
            !AttachThreadInput(current, foregroundThread, true)) return;
        try
        {
            uint targetThread = GetWindowThreadProcessId(target, out _);
            bool attach = targetThread != foregroundThread && targetThread != current;
            if (attach && !AttachThreadInput(current, targetThread, true)) return;
            try { Activate(target); }
            finally { if (attach) AttachThreadInput(current, targetThread, false); }
        }
        finally { AttachThreadInput(current, foregroundThread, false); }
    }

    // The temporary HWND and both ends of the attachment stay on their original
    // threads until the target owns the foreground. Never await inside this scope.
    private static string? ActivateWithAnchor(IntPtr target, CancellationToken cancellation, out bool anchorFocused)
    {
        const uint WS_EX_TOOLWINDOW = 0x80, WS_POPUP = 0x80000000, WS_VISIBLE = 0x10000000;
        anchorFocused = false;
        IntPtr anchor = CreateWindowEx(WS_EX_TOOLWINDOW, "STATIC", "", WS_POPUP | WS_VISIBLE,
            -32000, -32000, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (anchor == IntPtr.Zero) return "anchor_create";
        try
        {
            uint current = GetCurrentThreadId();
            uint targetThread = GetWindowThreadProcessId(target, out _);
            bool attach = targetThread != current;
            if (attach && !AttachThreadInput(current, targetThread, true)) return "anchor_attach";
            try
            {
                Activate(anchor);
                anchorFocused = GetForegroundWindow() == anchor;
                if (!anchorFocused) return "anchor_focus";
                Activate(target);
                long deadline = Environment.TickCount64 + 500;
                while (!Focused(target))
                {
                    if (Environment.TickCount64 >= deadline) return "anchor_target";
                    cancellation.WaitHandle.WaitOne(10);
                    cancellation.ThrowIfCancellationRequested();
                    PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
                }
            }
            finally { if (attach) AttachThreadInput(current, targetThread, false); }
        }
        finally { DestroyWindow(anchor); }
        return Focused(target) ? null : "anchor_recheck";
    }

    private async Task<bool> FocusAsync(WindowRef window, CancellationToken cancellation)
    {
        CheckWindow(window);
        RequireNoHeldInput();
        if (!IsWindowEnabled(window.Handle)) throw new ApiException("modal_active", "目标窗口已被模态对话框禁用；请列出并选择该对话框。");
        cancellation.ThrowIfCancellationRequested();
        IntPtr handle = window.Handle;
        IntPtr foreground = GetForegroundWindow();
        if (foreground == handle && !IsIconic(handle)) return false;
        _dispatch?.Begin();
        if (IsIconic(handle))
        {
            ShowWindowAsync(handle, 9);
            for (int i = 0; i < 10 && IsIconic(handle); ++i)
                await Task.Delay(50, cancellation).ConfigureAwait(false);
        }
        if (foreground != IntPtr.Zero)
        {
            SetForegroundWindow(handle);
            foreground = GetForegroundWindow();
            if (foreground != IntPtr.Zero && foreground != handle)
            {
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
                ActivateWithForeground(handle, foreground);
            }
        }
        bool anchorFocused = false;
        if (!Focused(handle) && ActivateWithAnchor(handle, cancellation, out anchorFocused) is string stage)
            throw new ApiException("focus_not_acquired", "未获得子会话内目标窗口的焦点；未发送输入。")
                { Details = FocusDetails(window, stage, anchorFocused) };
        _keyboardNeedsSelection = true;
        return anchorFocused;
    }

    private static JsonElement FocusDetails(WindowRef window, string stage, bool anchorFocused)
    {
        static object State(IntPtr handle)
        {
            GetWindowThreadProcessId(handle, out uint pid);
            return new
            {
                hwnd = handle.ToInt64().ToString("X"), pid, className = ClassName(handle),
                ownerHwnd = GetWindow(handle, 4).ToInt64().ToString("X"),
                enabled = IsWindowEnabled(handle), minimized = IsIconic(handle)
            };
        }
        IntPtr foreground = GetForegroundWindow();
        return JsonSerializer.SerializeToElement(new { stage, anchorFocused,
            target = State(window.Handle), foreground = State(foreground) }, Protocol.Json);
    }

    private static ApiException FocusChanged(WindowRef window, string stage, string message, bool anchorFocused = false) =>
        new("focus_changed", message) { Details = FocusDetails(window, stage, anchorFocused) };

    private void CheckForeground(WindowRef window, string stage = "foreground_check", bool anchorFocused = false)
    {
        CheckWindow(window);
        if (!Focused(window.Handle))
            throw FocusChanged(window, stage, "子会话焦点已改变，请重新选择并截图。", anchorFocused);
    }

    private async Task<object> CaptureAsync(JsonElement parameters, CancellationToken cancellation)
    {
        WindowRef window = _selected ?? throw new ApiException("no_window", "请先选择窗口。");
        bool anchorFocused = false;
        if (InputReleased && !options.ManagedComputer) anchorFocused = await FocusAsync(window, cancellation);
        else CheckForeground(window, "capture_before"); // Observing a held gesture must not attach queues or reset keyboard state.
        Rectangle bounds = Bounds(window);
        SurfaceRef[] surfaces = Surfaces(window);
        Rectangle desktop = SystemInformation.VirtualScreen;
        Rectangle region = Rectangle.Intersect(surfaces.Select(s => s.Bounds).Aggregate(Rectangle.Union), desktop);
        if (parameters.TryGetProperty("crop",out JsonElement crop))
        {
            var requested = new Rectangle(crop.GetProperty("x").GetInt32(),crop.GetProperty("y").GetInt32(),
                crop.GetProperty("width").GetInt32(),crop.GetProperty("height").GetInt32());
            region = Rectangle.Intersect(region,requested);
        }
        if (region.Width <= 0 || region.Height <= 0 || (long)region.Width * region.Height > 16777216)
            throw new ApiException("capture_unavailable", "窗口不在可见桌面内或截图超过 1600 万像素。");
        using Bitmap bitmap = new(region.Width, region.Height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(region.Location, System.Drawing.Point.Empty, region.Size);
            // The bounding rectangle between an app and its popup may contain unrelated apps.
            // Keep those gaps out of the returned image, and out of the clickable surfaces.
            using Region gaps = new(new Rectangle(0, 0, region.Width, region.Height));
            foreach (SurfaceRef surface in surfaces)
                gaps.Exclude(new Rectangle(surface.Bounds.Left - region.Left, surface.Bounds.Top - region.Top,
                    surface.Bounds.Width, surface.Bounds.Height));
            graphics.SetClip(gaps, System.Drawing.Drawing2D.CombineMode.Replace);
            graphics.FillRectangle(Brushes.DimGray, 0, 0, region.Width, region.Height);
        }
        cancellation.ThrowIfCancellationRequested();
        CheckForeground(window, "capture_after", anchorFocused);
        if (Bounds(window) != bounds || !surfaces.SequenceEqual(Surfaces(window)))
            throw new ApiException("window_changed", "截图期间窗口或关联弹出窗口改变。请重新截图。");
        bool returnImageBase64 = parameters.TryGetProperty("returnImageBase64", out JsonElement ib) && ib.GetBoolean();
        bool writeFile = !parameters.TryGetProperty("writeFile", out JsonElement wf) || wf.GetBoolean();
        byte[] pngBytes = CaptureEncoding.EncodeCapturePng(bitmap, parameters, out Size imageSize);
        _lastPngBytes = pngBytes;
        string? path = writeFile ? WriteCaptureFile(pngBytes) : null;
        _capture = new(Guid.NewGuid().ToString("N"), window, bounds, region, desktop, surfaces, DateTimeOffset.UtcNow);
        GetCursorPos(out NativeDesktop.Point cursor);
        return new { source = "screen", captureId = _capture.Id, windowId = window.Id, path, width = region.Width, height = region.Height,
            imageWidth = imageSize.Width, imageHeight = imageSize.Height,
            coordinateSpace = "image_pixels", sessionId = options.SessionId, capturedAt = _capture.CreatedAt,
            window = Describe(window), imageOrigin = new { x = region.Left, y = region.Top },
            cursor = new { x = cursor.X - region.Left, y = cursor.Y - region.Top },
            surfaces = surfaces.Select(s => new { windowId = s.Window.Id, className = ClassName(s.Window.Handle),
                x = s.Bounds.Left - region.Left, y = s.Bounds.Top - region.Top, width = s.Bounds.Width,
                height = s.Bounds.Height, inputAllowed = s.InputAllowed }),
            imageBase64 = returnImageBase64 ? Convert.ToBase64String(pngBytes) : null };
    }

    private CaptureRef RequireCapture(JsonElement p)
    {
        CaptureRef capture = _capture ?? throw new ApiException("stale_capture", "请先重新截图。");
        if (Text(p, "captureId") != capture.Id || DateTimeOffset.UtcNow - capture.CreatedAt > TimeSpan.FromMinutes(2))
            throw new ApiException("stale_capture", "截图编号已过期，请重新截图。");
        if (capture.Source != "desktop") CheckForeground(capture.Window);
        CheckCaptureBounds(capture);
        return capture;
    }

    private static Rectangle Bounds(WindowRef window)
    {
        if (!GetWindowRect(window.Handle, out Rect bounds)) throw new ApiException("window_changed", "无法读取窗口尺寸。");
        return bounds.Rectangle;
    }

    private void CheckCaptureBounds(CaptureRef capture)
    {
        if (capture.Source == "desktop")
        {
            if (SystemInformation.VirtualScreen != capture.DesktopBounds)
                throw new ApiException("stale_capture", "子桌面尺寸已改变，请重新截图。");
            return;
        }
        bool strictPopups = !options.ManagedComputer;
        if (capture.Source == "window" && ((strictPopups && Surfaces(capture.Window).Length != 1) ||
            DwmGetWindowAttribute(capture.Window.Handle, 9, out Rect visibleFrame, Marshal.SizeOf<Rect>()) != 0 ||
            visibleFrame.Rectangle != capture.ImageBounds))
            throw new ApiException("stale_capture", "WGC frame changed or an associated popup is open. Use a new screen capture to interact with popups.");
        if (Bounds(capture.Window) != capture.WindowBounds || SystemInformation.VirtualScreen != capture.DesktopBounds ||
            (capture.Source == "screen" && strictPopups && !capture.Surfaces.SequenceEqual(Surfaces(capture.Window))))
            throw new ApiException("stale_capture", "窗口、关联弹出窗口或桌面尺寸已改变，请重新截图。");
    }

    private (int X, int Y) PointFor(CaptureRef capture, JsonElement p, string xName, string yName)
        => PointFor(capture, p.GetProperty(xName).GetInt32(), p.GetProperty(yName).GetInt32());

    private (int X, int Y) PointFor(CaptureRef capture, int x, int y)
    {
        if (x < 0 || y < 0 || x >= capture.ImageBounds.Width || y >= capture.ImageBounds.Height)
            throw new ArgumentException("坐标必须位于本次截图内。");
        x += capture.ImageBounds.Left;
        y += capture.ImageBounds.Top;
        if (capture.Source == "desktop")
        {
            if (!options.AllowAnyExecutable)
            {
                IntPtr desktopHit = GetAncestor(WindowFromPoint(new NativeDesktop.Point { X = x, Y = y }), 2);
                if (desktopHit == IntPtr.Zero) throw new ApiException("app_not_allowed", "此坐标不在允许的应用窗口范围内。");
                GetWindowThreadProcessId(desktopHit, out uint hitPid);
                RequireAllowed(ProcessExecutable(hitPid));
            }
            return (x, y);
        }
        IntPtr hit = GetAncestor(WindowFromPoint(new NativeDesktop.Point { X = x, Y = y }), 2);
        bool allowedSurface = capture.Surfaces.Any(s => s.Window.Handle == hit && s.InputAllowed && s.Bounds.Contains(x, y)) ||
            (options.ManagedComputer && hit != capture.Window.Handle && RelatedPopup(hit, capture.Window) &&
             !ClassName(hit).Contains("tooltips_class32", StringComparison.OrdinalIgnoreCase));
        if (!allowedSurface || (hit != capture.Window.Handle && !RelatedPopup(hit, capture.Window)))
            throw new ApiException("window_occluded", "此坐标不是最新截图中允许的目标或关联弹出菜单，未发送输入。");
        return (x, y);
    }

    private void RequireNoHeldInput()
    {
        if (!InputReleased) throw new ApiException("input_busy", "Release this Worker's held inputs before changing focus, window geometry or UIA values.");
        RequireInputAvailable();
    }

    private void RequireInputAvailable()
    {
        if (InputReleaseFailed) throw new ApiException("input_release_unconfirmed", "Pause to retry input release.");
        if (new[] { 1, 2, 4, 5, 6, 16, 17, 18, 91, 92 }.Any(key => (GetAsyncKeyState(key) & 0x8000) != 0 && !Inputs.OwnsVirtualKey(key)))
            throw new ApiException("input_busy", "子会话有按住的按键或鼠标键，请松开后重试。");
    }

    private static string Text(JsonElement p, string name) => OptionalText(p, name) ?? throw new ArgumentException($"缺少 {name}。");
    private static string? OptionalText(JsonElement p, string name) => p.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
}
