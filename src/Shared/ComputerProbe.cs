using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using static AlongDesk.ComputerProtocol;

namespace AlongDesk;

internal static class ComputerProbe
{
    private const int Width = 480, Height = 240;
    private const string ProbePrefix = "a10dde5c";

    // A capability check, not a secret or an authorization token. No answer file is needed.
    public static JsonElement Run(JsonElement p, bool host = false)
    {
        if (host) p.Only("probe", "probeId", "answer", "_connection");
        else p.Only("probe", "probeId", "answer");
        if (p.Text("probe") != (host ? "host_image" : "image")) throw new ArgumentException("Invalid image probe.");
        if (!host) Sweep();
        if (p.Field("probeId") != null || p.Field("answer") != null)
        {
            string[] parts = p.Id("probeId").Split('.');
            if (parts.Length != 3 || !long.TryParse(parts[0], out long until) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= until ||
                !Guid.TryParseExact(parts[1], "N", out _))
                throw new ApiException("probe_expired", "Request a new image probe.");
            JsonElement answer = p.GetProperty("answer");
            answer.Only("code", "x", "y");
            double x = answer.GetProperty("x").GetDouble(), y = answer.GetProperty("y").GetDouble();
            string code = answer.Id("code");
            bool readable = false, geometry = false;
            for (int i = 0; i < 6; ++i)
            {
                if (Digest(ComputerProtocol.Json(new { nonce = parts[1], code, i })) != parts[2]) continue;
                readable = true;
                double dx = Width * x - (80 + 160 * (i % 3)), dy = Height * y - (60 + 120 * (i / 3));
                geometry = dx * dx + dy * dy <= 52 * 52;
            }
            if (readable && geometry) Remove(parts[1], expiredOnly: false);
            return ComputerProtocol.Json(new { readable, geometry, passed = readable && geometry });
        }
        string nonce = ProbePrefix + Guid.NewGuid().ToString("N")[ProbePrefix.Length..];
        string path = Path.Combine(ComputerFiles.EnsureDirectory(nonce), nonce + ".png");
        int target = RandomNumberGenerator.GetInt32(6);
        string digits = RandomNumberGenerator.GetInt32(10000).ToString("D4");
        byte[] png = Render(target, digits);
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(png);
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(2);
        string probeId = $"{expiresAt.ToUnixTimeSeconds()}.{nonce}." + Digest(ComputerProtocol.Json(new { nonce, code = digits, i = target }));
        return ComputerProtocol.Json(new { probeId, instruction = "Read the four digits in the blue circle and report its center as x,y fractions of the full image.",
            image = new { path, mimeType = "image/png", bytes = png.Length, width = Width, height = Height, expiresAt, sha256 = Convert.ToHexString(SHA256.HashData(png)) } });
    }

    // Five bits per row, seven rows per glyph. No desktop, font files, GDI or native image codec required.
    private static readonly byte[][] Glyphs =
    [
        [14,17,19,21,25,17,14], [4,12,4,4,4,4,14], [14,17,1,2,4,8,31], [30,1,1,14,1,1,30],
        [2,6,10,18,31,2,2], [31,16,16,30,1,1,30], [14,16,16,30,17,17,14], [31,1,2,4,8,8,8],
        [14,17,17,14,17,17,14], [14,17,17,15,1,1,14]
    ];

    private static byte[] Render(int target, string digits)
    {
        // Indexed RGB palette, one unfiltered scanline at a time.
        using MemoryStream compressed = new();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[Width + 1];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int dx = x % 160 - 80, dy = y % 120 - 60;
                    byte color = 0;
                    if (x / 160 + 3 * (y / 120) != target)
                    {
                        if (dx is >= -32 and < 32 && dy is >= -32 and < 32) color = 1;
                    }
                    else if (dx * dx + dy * dy <= 52 * 52)
                    {
                        color = 2;
                        if (dx is >= -46 and < 46 && dy is >= -14 and < 14)
                        {
                            int column = (dx + 46) / 4;
                            int digit = digits[column / 6] - '0';
                            if (column % 6 < 5 && (Glyphs[digit][(dy + 14) / 4] & (16 >> (column % 6))) != 0) color = 3;
                        }
                    }
                    row[x + 1] = color;
                }
                zlib.Write(row);
            }
        }
        using MemoryStream png = new();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], Height);
        header[8] = 8; header[9] = 3; header[10..].Clear();
        Chunk(png, "IHDR"u8, header);
        Chunk(png, "PLTE"u8, [245,245,245, 255,140,0, 65,105,225, 255,255,255]);
        Chunk(png, "IDAT"u8, compressed.ToArray());
        Chunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void Chunk(Stream png, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data)
    {
        Span<byte> scalar = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(scalar, data.Length);
        png.Write(scalar);
        png.Write(tag);
        png.Write(data);
        uint crc = uint.MaxValue;
        void Update(ReadOnlySpan<byte> bytes)
        {
            foreach (byte b in bytes)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
            }
        }
        Update(tag);
        Update(data);
        BinaryPrimitives.WriteUInt32BigEndian(scalar, ~crc);
        png.Write(scalar);
    }

    // A CLI probe may be the only program ever run on this machine. Reap it on success
    // or at a subsequent probe, independently of Host startup and session ownership.
    private static void Sweep()
    {
        try
        {
            if (!Directory.Exists(ComputerFiles.Root) || Linked(Path.GetDirectoryName(ComputerFiles.Root)!) || Linked(ComputerFiles.Root)) return;
            foreach (string directory in Directory.EnumerateDirectories(ComputerFiles.Root, ProbePrefix + "*"))
                Remove(Path.GetFileName(directory), expiredOnly: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void Remove(string nonce, bool expiredOnly)
    {
        if (!nonce.StartsWith(ProbePrefix, StringComparison.Ordinal) || !Guid.TryParseExact(nonce, "N", out _)) return;
        string directory = Path.Combine(ComputerFiles.Root, nonce);
        string path = Path.Combine(directory, nonce + ".png");
        try
        {
            if (Linked(Path.GetDirectoryName(ComputerFiles.Root)!) || Linked(ComputerFiles.Root) || Linked(directory) || Linked(path)) return;
            if (expiredOnly && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddMinutes(-2)) return;
            File.Delete(path);
            Directory.Delete(directory, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
