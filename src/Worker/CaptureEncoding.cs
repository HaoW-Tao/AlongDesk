using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;

namespace AlongDesk;

internal static class CaptureEncoding
{
    internal static byte[] EncodeCapturePng(Bitmap source, JsonElement p, out Size imageSize)
    {
        int maxW = p.TryGetProperty("maxWidth", out JsonElement mw) && mw.ValueKind == JsonValueKind.Number ? mw.GetInt32() : source.Width;
        int maxH = p.TryGetProperty("maxHeight", out JsonElement mh) && mh.ValueKind == JsonValueKind.Number ? mh.GetInt32() : source.Height;
        if (maxW < 1 || maxH < 1) throw new ArgumentException("maxWidth and maxHeight must be >= 1.");
        double factor = Math.Min(1.0, Math.Min((double)maxW / source.Width, (double)maxH / source.Height));
        imageSize = new(Math.Max(1, (int)Math.Round(source.Width * factor)), Math.Max(1, (int)Math.Round(source.Height * factor)));
        if (imageSize == source.Size) return EncodePng(source);
        using Bitmap scaled = new(imageSize.Width, imageSize.Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(scaled))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using ImageAttributes attrs = new();
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(source, new Rectangle(System.Drawing.Point.Empty, imageSize), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
        }
        return EncodePng(scaled);
    }

    private static byte[] EncodePng(Bitmap bitmap)
    {
        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }
}
