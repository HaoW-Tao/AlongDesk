using System.Text.RegularExpressions;

namespace AlongDesk;

internal static partial class ProfileSandbox
{
    public static string RootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlongDesk", "profiles");

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex ValidNamePattern();

    public static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || !ValidNamePattern().IsMatch(name))
            throw new ArgumentException("profileName must be 1..64 characters matching [A-Za-z0-9._-] (excluding '.' and '..').");
        return name;
    }

    public static string ResolveRoot(string name)
    {
        string safe = ValidateName(name);
        string root = Path.GetFullPath(RootDirectory);
        string full = Path.GetFullPath(Path.Combine(root, safe));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid profile path.");
        return full;
    }

    public static string Prepare(string name)
    {
        string full = ResolveRoot(name);
        Directory.CreateDirectory(Path.Combine(full, "AppData", "Roaming"));
        Directory.CreateDirectory(Path.Combine(full, "AppData", "Local"));
        Directory.CreateDirectory(Path.Combine(full, "AppData", "LocalLow"));
        Directory.CreateDirectory(Path.Combine(full, "Temp"));
        Directory.CreateDirectory(Path.Combine(full, "UserProfile"));
        return full;
    }

    public static object List()
    {
        string root = Path.GetFullPath(RootDirectory);
        if (!Directory.Exists(root)) return new { root, profiles = Array.Empty<object>() };
        List<object> profiles = [];
        foreach (string dir in Directory.GetDirectories(root).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            DirectoryInfo info = new(dir);
            profiles.Add(new { name = info.Name, path = info.FullName, createdAt = info.CreationTimeUtc });
        }
        return new { root, profiles };
    }

    public static object Delete(string name)
    {
        string full = ResolveRoot(name);
        if (!Directory.Exists(full)) return new { name, deleted = false, existed = false };
        try
        {
            Directory.Delete(full, recursive: true);
            return new { name, deleted = true, existed = true };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ApiException("profile_in_use", $"Profile '{name}' has files currently locked by a running process: {error.Message}");
        }
    }
}
