using System.Drawing;
using System.Text.Json;

namespace AlongDesk;

internal sealed record CaptureSnapshot(
    string CaptureId,
    string WindowId,
    int Width,
    int Height,
    int OriginX,
    int OriginY,
    Rectangle? WindowBounds,
    Rectangle? ClientBounds,
    bool ClientOnly);

internal sealed record McpToolResponse(object Result, byte[]? Image = null, IReadOnlyList<byte[]>? ReferenceImages = null);

internal sealed class McpRuntime(uint hostSessionId, AlongDeskClient client, string defaultTransport) : IAsyncDisposable
{
    private readonly SemaphoreSlim _stateGate = new(1);
    private readonly SemaphoreSlim _controlGate = new(1);
    public uint HostSessionId { get; } = hostSessionId;
    public AlongDeskClient Client { get; } = client;
    public WindowInfo? SelectedWindow { get; private set; }
    public CaptureSnapshot? LastCapture { get; private set; }

    public async Task<McpToolResponse> InvokeAsync(McpTool tool, JsonElement args, CancellationToken cancellation)
    {
        if (tool.Method.StartsWith("recording.", StringComparison.Ordinal))
            return new(await Client.CallHostAsync(tool.Method, args, cancellation).ConfigureAwait(false));
        if (args.TryGetProperty("desktopId", out var target) && target.ValueKind == JsonValueKind.String &&
            Client.Worker is { } worker && !target.ValueEquals(worker.DesktopId))
            throw new ApiException("session_changed", "desktopId does not match the current Worker.");
        if (tool.Name == "desktop_status")
            return await McpTools.InvokeAsync(this, tool, args, defaultTransport, cancellation).ConfigureAwait(false);

        // Stop/pause must reach the independent Worker control pipe even while a wait is running.
        if (tool.Name is "desktop_pause" or "desktop_resume" or "desktop_stop")
        {
            if (!_controlGate.Wait(0, cancellation)) throw new ApiException("busy", "Another control request is running.");
            try
            {
                return await McpTools.InvokeAsync(this, tool, args, defaultTransport, cancellation).ConfigureAwait(false);
            }
            finally
            {
                // An older capture might finish right as the control response arrives.
                await _stateGate.WaitAsync().ConfigureAwait(false);
                SelectedWindow = null;
                ClearCapture();
                _stateGate.Release();
                _controlGate.Release();
            }
        }

        // Protect the whole read/dispatch/observe sequence, not just each pipe call.
        if (_controlGate.CurrentCount == 0 || !_stateGate.Wait(0, cancellation))
            throw new ApiException("busy", "A previous tool is still running. Inspect the result before continuing.");
        try
        {
            return await McpTools.InvokeAsync(this, tool, args, defaultTransport, cancellation).ConfigureAwait(false);
        }
        catch
        {
            if (tool.Name == "computer" || tool.Method.StartsWith("input.", StringComparison.Ordinal)) ClearCapture();
            throw;
        }
        finally { _stateGate.Release(); }
    }

    public string RequireCaptureId(JsonElement args)
    {
        if (args.TryGetProperty("captureId", out JsonElement c) && c.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(c.GetString()))
            return c.GetString()!;
        return LastCapture?.CaptureId
            ?? throw new ApiException("stale_capture", "Capture a screenshot first before pointer/capture-bound input.");
    }

    public void UpdateSelectedWindow(WindowInfo window)
    {
        SelectedWindow = window;
        LastCapture = null;
    }

    public void ClearCapture() => LastCapture = null;

    public async Task<McpToolResponse> CaptureAsync(bool clientOnly, string source, CancellationToken cancellation)
    {
        ClearCapture();
        Dictionary<string, object?> parameters = new() { ["source"] = source };
        if (clientOnly && SelectedWindow?.ClientBounds is { Width: > 0, Height: > 0 } cb)
        {
            parameters["source"] = "screen";
            parameters["crop"] = new { x = cb.X, y = cb.Y, width = cb.Width, height = cb.Height };
        }
        WorkerResult res = await Client.CallWorkerAsync("window.capture", parameters, cancellation).ConfigureAwait(false);
        JsonElement r = res.Result;
        string captureId = r.GetProperty("captureId").GetString()!;
        string windowId = r.GetProperty("windowId").GetString()!;
        int width = r.GetProperty("width").GetInt32();
        int height = r.GetProperty("height").GetInt32();
        JsonElement origin = r.GetProperty("imageOrigin");
        int ox = origin.GetProperty("x").GetInt32();
        int oy = origin.GetProperty("y").GetInt32();
        Rectangle? winBounds = null, clientBounds = null;
        if (r.TryGetProperty("window", out JsonElement w))
        {
            WindowInfo? wi = w.Deserialize<WindowInfo>(Protocol.Json);
            if (wi is not null)
            {
                SelectedWindow = wi;
                if (wi.Bounds is { } wb) winBounds = new Rectangle(wb.X, wb.Y, wb.Width, wb.Height);
                if (wi.ClientBounds is { } wcb) clientBounds = new Rectangle(wcb.X, wcb.Y, wcb.Width, wcb.Height);
            }
        }
        LastCapture = new CaptureSnapshot(captureId, windowId, width, height, ox, oy, winBounds, clientBounds, clientOnly);
        return new McpToolResponse(r, res.Image);
    }

    public async Task<McpToolResponse> SelectWindowAsync(string windowId, CancellationToken cancellation)
    {
        WindowInfo info = await Client.SelectWindowAsync(windowId, cancellation).ConfigureAwait(false);
        UpdateSelectedWindow(info);
        return new McpToolResponse(info);
    }

    public Task<WorkerBinding> StartWorkerAsync(CancellationToken cancellation)
    {
        SelectedWindow = null;
        ClearCapture();
        return Client.StartWorkerAsync(cancellation);
    }

    public async Task<object> StopWorkerAsync()
    {
        await Client.StopWorkerAsync().ConfigureAwait(false);
        return new { stopped = true, applicationsPreserved = true };
    }

    public ValueTask DisposeAsync() => Client.DisposeAsync();
}
