namespace AlongDesk;

// Both rectangles are in device pixels. The preview child HWND occupies exactly Draw.
internal readonly record struct ViewportTransform(Rectangle Source, Rectangle Draw)
{
    internal static ViewportTransform Create(Size desktop, Size client, Rectangle? crop, bool smart)
    {
        Rectangle source = new(Point.Empty, desktop);
        if (crop is { } part) source.Intersect(part);
        if (source.Width <= 0 || source.Height <= 0 || client.Width <= 0 || client.Height <= 0) return default;
        int w = source.Width, h = source.Height;
        if (smart)
        {
            double scale = Math.Min((double)client.Width / w, (double)client.Height / h);
            w = Math.Max(1, (int)Math.Round(w * scale, MidpointRounding.AwayFromZero));
            h = Math.Max(1, (int)Math.Round(h * scale, MidpointRounding.AwayFromZero));
        }
        return new(source, new(Math.Max(0, (client.Width - w) / 2), Math.Max(0, (client.Height - h) / 2), w, h));
    }

    private static int Map(int x, int from, int to) => from <= 1 ? 0 :
        (int)(((long)Math.Clamp(x, 0, from-1) * (to-1) + (from-1)/2) / (from-1));

    internal Point? DesktopPoint(Point point, bool dragging)
    {
        if (Draw.IsEmpty || !dragging && !Draw.Contains(point)) return null;
        return new(Source.X + Map(point.X-Draw.X, Draw.Width, Source.Width),
            Source.Y + Map(point.Y-Draw.Y, Draw.Height, Source.Height));
    }

    internal Point ClientPoint(Point source) => new(
        Draw.X + Map(source.X-Source.X, Source.Width, Draw.Width),
        Draw.Y + Map(source.Y-Source.Y, Source.Height, Draw.Height));
}
