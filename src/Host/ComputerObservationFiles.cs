using System.Security.Cryptography;

namespace AlongDesk;

internal sealed partial class ComputerObservation
{
    private readonly Queue<(DateTimeOffset Until, string Path)> _pendingFiles = new();
    private System.Threading.Timer? _cleanup;

    private Dictionary<string, object?> Save(byte[] png, string id, Size size, List<string> files)
    {
        if (png.Length > 24 * 1024 * 1024)
            throw new ApiException("capture_too_large", "PNG exceeds 24 MiB. Request a crop or reduce maxWidth and maxHeight.");
        string path;
        try
        {
            string directory = ComputerFiles.EnsureDirectory(_computerId);
            path = Path.Combine(directory, id + ".png");
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            files.Add(path);
            output.Write(png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ApiException("attachment_unavailable", "Could not create a private screenshot. Check the AlongDesk storage directory.");
        }

        return new()
        {
            ["path"] = path, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(png)),
            ["width"] = size.Width, ["height"] = size.Height, ["mimeType"] = "image/png",
            ["bytes"] = png.Length, ["expiresAt"] = DateTimeOffset.UtcNow + Lifetime
        };
    }

    // Keep an already delivered image readable while a client reads an action receipt.
    // A later observation never overwrites it or extends its attachment lifetime.
    private void TrackFiles(List<string> files)
    {
        if (files.Count == 0) return;
        DateTimeOffset until = DateTimeOffset.UtcNow + Lifetime;
        foreach (string path in files) _pendingFiles.Enqueue((until, path));
        _cleanup ??= new System.Threading.Timer(_ => ClearExpired(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private void ClearExpired()
    {
        List<string> expired = [];
        lock (_gate)
        {
            if (_disposed) return;
            while (_pendingFiles.TryPeek(out var first) && first.Until <= DateTimeOffset.UtcNow)
                expired.Add(_pendingFiles.Dequeue().Path);
            if (_baseline is { Expired: true }) _baseline = _latest = null;
        }
        foreach (string path in expired) DeleteFile(path);
    }

    private static bool CleanupError(Exception error) => error is IOException or UnauthorizedAccessException;
    private static bool PngName(string path) =>
        Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _);

    private static void DeleteFile(string path)
    {
        try
        {
            if (PngName(path) && File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                File.Delete(path);
        }
        catch (Exception ex) when (CleanupError(ex)) { } // An in-flight reader may still hold the file.
    }

    internal static void SweepExpired()
    {
        try
        {
            if (!Directory.Exists(ComputerFiles.Root) || (File.GetAttributes(ComputerFiles.Root) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string directory in Directory.EnumerateDirectories(ComputerFiles.Root))
            {
                string id = Path.GetFileName(directory);
                if (!Guid.TryParseExact(id, "N", out _) || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                try
                {
                    foreach (string path in Directory.EnumerateFiles(directory, "*.png"))
                    {
                        if (!PngName(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                        if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow - Lifetime) File.Delete(path);
                    }
                    if (Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow - Lifetime)
                        Directory.Delete(directory, recursive: false);
                }
                catch (Exception ex) when (CleanupError(ex)) { }
            }
        }
        catch (Exception ex) when (CleanupError(ex)) { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _cleanup?.Dispose();
            _baseline = _latest = null;
        }
        foreach (var file in _pendingFiles) DeleteFile(file.Path);
        _pendingFiles.Clear();
        try { Directory.Delete(Path.Combine(ComputerFiles.Root, _computerId), recursive: false); }
        catch (Exception ex) when (CleanupError(ex)) { }
    }
}
