using System.Buffers.Binary;
using System.Text.Json;

namespace AlongDesk;

internal static class ComputerFiles
{
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlongDesk", "computer");

    public static string EnsureDirectory(string computerId)
    {
        if (!Guid.TryParseExact(computerId, "N", out _)) throw new ArgumentException("Invalid attachment directory.");
        string directory = Path.Combine(Root, computerId);
        foreach (string parent in new[] { Path.GetDirectoryName(Root)!, Root, directory })
        {
            Directory.CreateDirectory(parent);
            Check(parent);
        }
        return directory;
    }

    private static void Check(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ApiException("invalid_capture", "Attachment links are not supported.");
    }

    internal static void ReplaceFile(string path, byte[] data)
    {
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1) && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Destination must be a regular file.");
        string dir = Path.GetDirectoryName(path) ?? throw new IOException("Invalid destination directory.");
        if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Destination directory cannot be a reparse point.");
        string temporary = Path.Combine(dir, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output) output.Write(data);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Delete(temporary);
            throw;
        }
    }

    public static byte[] ReadImage(JsonElement image)
    {
        string path = image.GetProperty("path").GetString()!;
        string file = Path.GetFileName(path);
        string folder = Path.GetFileName(Path.GetDirectoryName(path))!;
        if (!Guid.TryParseExact(folder, "N", out _) || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) ||
            !file.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.Combine(Root, folder, file), path, StringComparison.OrdinalIgnoreCase))
            throw new ApiException("invalid_capture", "Invalid managed image reference.");
        if (!File.Exists(path) || image.GetProperty("expiresAt").GetDateTimeOffset() <= DateTimeOffset.UtcNow)
            throw new ApiException("attachment_expired", "Observe again to obtain a new image.");
        Check(Path.GetDirectoryName(Root)!);
        Check(Root);
        Check(Path.Combine(Root, folder));
        Check(path);
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 32 * 1024 * 1024) throw new ApiException("capture_too_large", "Invalid image size.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (bytes.Length < 24 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4)) != image.GetProperty("width").GetInt32() ||
            BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4)) != image.GetProperty("height").GetInt32())
            throw new ApiException("invalid_capture", "PNG size mismatch.");
        return bytes;
    }
}
