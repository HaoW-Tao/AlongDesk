using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AlongDesk;

internal sealed partial class ComputerObservation
{
    private sealed record Surface(string WindowId, Rectangle Bounds, bool InputAllowed);
    private sealed record Frame(string CaptureId, string Source, DateTimeOffset CapturedAt, Rectangle Capture, Rectangle Rect,
        Rectangle Client, int Width, int Height, Surface[] Surfaces, JsonElement Image);

    private async Task<Frame> CaptureAsync(JsonElement p, string id, JsonElement window, bool verify, List<string> files, CancellationToken ct) =>
        (await CaptureFrameAsync(p, id, window, verify, files, ct).ConfigureAwait(false)).Frame;

    private async Task<(Frame Frame, JsonElement Window, JsonElement? Foreground)> CaptureFrameAsync(
        JsonElement p, string id, JsonElement? expectedWindow, bool verify, List<string> files, CancellationToken ct)
    {
        string source = expectedWindow is null ? "desktop" : Text(p, "source") ?? "screen";
        Rectangle? crop = p.TryGetProperty("crop", out var requested) ? Rect(requested) : null;
        if (expectedWindow is { } win && Flag(p, "clientOnly"))
        {
            Rectangle winClient = Rect(win.GetProperty("clientBounds"));
            crop = crop.HasValue ? Rectangle.Intersect(winClient, crop.Value) : winClient;
            if (crop is { Width: <= 0 } or { Height: <= 0 })
                throw new ArgumentException("The crop misses the selected client area.");
        }
        var args = new Dictionary<string, object> { ["source"] = source, ["writeFile"] = !_direct, ["requirePreviousObservation"] = verify };
        if (crop.HasValue) args["crop"] = Box(crop.Value);
        if (p.TryGetProperty("maxWidth", out _)) args["maxWidth"] = Number(p, "maxWidth", 1);
        if (p.TryGetProperty("maxHeight", out _)) args["maxHeight"] = Number(p, "maxHeight", 1);
        WorkerResult response = await _call("window.capture", args, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var capture = response.Result;
        var window = capture.GetProperty("window");
        if (expectedWindow is { } expected) CheckWindow(expected, window);
        string windowId = expectedWindow is { } exp ? Text(exp, "windowId")! : "desktop";
        if (Text(capture, "source") != source || Text(capture, "windowId") != windowId)
            throw new ApiException("window_changed", "Unexpected screenshot target or source.");
        JsonElement? foreground = capture.TryGetProperty("foregroundWindow", out var fg) && fg.ValueKind == JsonValueKind.Object ? fg : null;
        var origin = capture.GetProperty("imageOrigin");
        var bounds = new Rectangle(Number(origin, "x"), Number(origin, "y"), Number(capture, "width", 1), Number(capture, "height", 1));
        Rectangle client = Rect((expectedWindow ?? window).GetProperty("clientBounds"));
        Rectangle region = crop.HasValue ? Rectangle.Intersect(bounds, crop.Value) : bounds;
        if (region.Width <= 0 || region.Height <= 0)
            throw new ApiException("capture_unavailable", "The requested area does not intersect this capture.");
        var surfaces = source == "screen"
            ? capture.GetProperty("surfaces").EnumerateArray().Select(s => new Surface(Text(s, "windowId")!,
                new Rectangle(bounds.X + Number(s, "x"), bounds.Y + Number(s, "y"), Number(s, "width", 1), Number(s, "height", 1)),
                Flag(s, "inputAllowed"))).ToArray()
            : [new Surface(windowId, bounds, true)];
        int maxWidth = p.TryGetProperty("maxWidth", out _) ? Number(p, "maxWidth", 1) : region.Width;
        int maxHeight = p.TryGetProperty("maxHeight", out _) ? Number(p, "maxHeight", 1) : region.Height;
        var size = Fit(region.Size, maxWidth, maxHeight);
        byte[] png = response.Image ?? throw new ApiException("invalid_capture", "The Worker did not return PNG bytes.");
        if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new ApiException("invalid_capture", "PNG header is invalid.");
        int pngWidth = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int pngHeight = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        bool workerScaled = region == bounds && pngWidth == size.Width && pngHeight == size.Height;
        if (!workerScaled && (pngWidth != bounds.Width || pngHeight != bounds.Height))
            throw new ApiException("invalid_capture", "PNG dimensions do not match the Worker capture.");
        if (!workerScaled && (region != bounds || size != region.Size))
        {
            using var stream = new MemoryStream(png, writable: false);
            using var original = new Bitmap(stream);
            using var cropped = original.Clone(new Rectangle(region.X - bounds.X, region.Y - bounds.Y, region.Width, region.Height),
                PixelFormat.Format32bppArgb);
            if (size == region.Size) png = Encode(cropped);
            else
            {
                using var delivered = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(delivered)) Draw(g, cropped, new Rectangle(Point.Empty, size));
                png = Encode(delivered);
            }
        }
        ct.ThrowIfCancellationRequested();
        var capturedAt = capture.GetProperty("capturedAt").GetDateTimeOffset();
        var image = Save(png, id, size, files);
        image["observationId"] = id;
        image["windowId"] = windowId;
        image["source"] = source;
        image["capturedAt"] = capturedAt;
        image["sourceRect"] = Box(region);
        image["clientBounds"] = Box(client);
        image["dpi"] = (expectedWindow ?? window).GetProperty("dpi");
        image["imageWidth"] = size.Width;
        image["imageHeight"] = size.Height;
        image["coordinateSpace"] = "image_pixels";
        image["surfaceCoordinateSpace"] = "screen_pixels";
        image["relatedPopupsIncluded"] = source != "window";
        image["surfaces"] = surfaces.Where(s => region.IntersectsWith(s.Bounds))
            .Select(s => new { s.WindowId, s.InputAllowed, bounds = Box(Rectangle.Intersect(region, s.Bounds)) });
        return (new Frame(Text(capture, "captureId")!, source, capturedAt, bounds, region, client,
            size.Width, size.Height, surfaces, Json(image)), window, foreground);
    }

    private static Size Fit(Size source, int maxWidth, int maxHeight)
    {
        double factor = Math.Min(1, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        return new(Math.Max(1, (int)Math.Round(source.Width * factor)), Math.Max(1, (int)Math.Round(source.Height * factor)));
    }

    private static byte[] Encode(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static void Draw(Graphics g, Bitmap source, Rectangle target)
    {
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        using var attrs = new ImageAttributes();
        attrs.SetWrapMode(WrapMode.TileFlipXY);
        g.DrawImage(source, target, 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
    }

    private void AddVisualDetails(Snapshot current, Snapshot? previous, bool annotate, bool keyframes, bool requested,
        Dictionary<string, object?> result, Dictionary<string, object?> diff, List<string> files, List<object> degraded, CancellationToken ct)
    {
        Frame now = current.Frame!;
        Frame? before = previous?.Frame;
        if (before == null && requested) diff["image"] = new { status = "full", reason = "baseline_unavailable" };
        if (keyframes)
            result["keyframes"] = new { after = now.Image, reason = "baseline_unavailable" };
        if (before == null && !annotate) return;

        // Decode only on request. Never recapture to get an older picture or to build a preview.
        try
        {
            using var buffer = new MemoryStream(ComputerFiles.ReadImage(now.Image), writable: false);
            using var bitmap = new Bitmap(buffer);
            if (annotate) result["annotatedImage"] = Annotate(bitmap, current, files);
            if (before == null) return;
            ct.ThrowIfCancellationRequested();
            using var oldBuffer = new MemoryStream(ComputerFiles.ReadImage(before.Image), writable: false);
            using var old = new Bitmap(oldBuffer);
            if (requested) diff["image"] = now.Source == before.Source && now.Rect == before.Rect && old.Size == bitmap.Size
                ? PixelDiff(old, bitmap, ct)
                : new { status = "full", reason = "geometry_changed" };
            if (keyframes)
            {
                // Side by side, bounded independently from the actionable image. No coordinate transform is exposed.
                Size first = Fit(old.Size, 768, 768), second = Fit(bitmap.Size, 768, 768);
                using var panel = new Bitmap(first.Width + second.Width + 4, Math.Max(first.Height, second.Height));
                using (var g = Graphics.FromImage(panel))
                {
                    g.Clear(Color.DimGray);
                    Draw(g, old, new Rectangle(Point.Empty, first));
                    Draw(g, bitmap, new Rectangle(new Point(first.Width + 4, 0), second));
                }
                var comparison = Save(Encode(panel), Guid.NewGuid().ToString("N"), panel.Size, files);
                comparison["readOnly"] = true;
                comparison["layout"] = "before_left_after_right";
                result["keyframes"] = new { before = before.Image, after = now.Image, comparison };
            }
        }
        catch (ApiException error) when (error.Code is "attachment_expired" or "attachment_unavailable" or "invalid_capture" or "capture_too_large")
        {
            if (requested) diff["image"] = new { status = "full", reason = error.Code };
            degraded.Add(new { channel = "derived", code = error.Code, message = error.Message });
        }
    }

    private object Annotate(Bitmap original, Snapshot view, List<string> files)
    {
        using var annotated = new Bitmap(original.Width, original.Height);
        using var pen = new Pen(Color.OrangeRed, 2);
        using var font = new Font(FontFamily.GenericSansSerif, 13, FontStyle.Bold, GraphicsUnit.Pixel);
        List<object> labels = [];
        var source = view.Frame!.Rect;
        double sx = (double)original.Width / source.Width, sy = (double)original.Height / source.Height;
        using (var g = Graphics.FromImage(annotated))
        {
            g.DrawImageUnscaled(original, 0, 0);
            foreach (var e in view.Tree?.Elements ?? [])
            {
                if (e.Offscreen || !Actions(e).Any()) continue;
                var b = e.Bounds;
                var r = Rectangle.Intersect(source, new Rectangle(b.X, b.Y, b.Width, b.Height));
                if (r.Width <= 0 || r.Height <= 0) continue;
                var target = new Rectangle((int)((r.X - source.X) * sx), (int)((r.Y - source.Y) * sy),
                    Math.Max(1, (int)Math.Ceiling(r.Width * sx)), Math.Max(1, (int)Math.Ceiling(r.Height * sy)));
                int number = labels.Count + 1;
                labels.Add(new { number, e.ElementId, bounds = Box(target) });
                g.DrawRectangle(pen, target);
                int x = Math.Clamp(target.Left, 0, Math.Max(0, original.Width - 24));
                int y = Math.Clamp(target.Top, 0, Math.Max(0, original.Height - 18));
                g.FillRectangle(Brushes.DarkRed, x, y, 24, 18);
                g.DrawString(number.ToString(), font, Brushes.White, x, y);
            }
        }
        var result = Save(Encode(annotated), Guid.NewGuid().ToString("N"), annotated.Size, files);
        result["readOnly"] = true;
        result["labels"] = labels;
        result["sourceObservationId"] = view.Id;
        return result;
    }

    private static object PixelDiff(Bitmap before, Bitmap after, CancellationToken ct)
    {
        var bounds = new Rectangle(Point.Empty, before.Size);
        int left = bounds.Width, top = bounds.Height, right = -1, bottom = -1, changed = 0;
        int[] a = new int[bounds.Width], b = new int[bounds.Width];
        BitmapData first = before.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            BitmapData second = after.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < bounds.Height; y++)
                {
                    ct.ThrowIfCancellationRequested();
                    Marshal.Copy(first.Scan0 + y * first.Stride, a, 0, a.Length);
                    Marshal.Copy(second.Scan0 + y * second.Stride, b, 0, b.Length);
                    if (a.AsSpan().SequenceEqual(b)) continue;
                    top = Math.Min(top, y);
                    bottom = y;
                    for (int x = 0; x < a.Length; x++)
                    {
                        if (a[x] == b[x]) continue;
                        changed++;
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                    }
                }
            }
            finally { after.UnlockBits(second); }
        }
        finally { before.UnlockBits(first); }
        return new { status = "delta", coordinateSpace = "image_pixels", changedPixels = changed,
            changedBounds = changed == 0 ? null : Box(Rectangle.FromLTRB(left, top, right + 1, bottom + 1)) };
    }
}
