using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace AlongDesk;

internal sealed class FullRunDirectory : IDisposable
{
    internal static readonly string[] Files = ["FullBroker.exe", "FullHost.dll", "ConsoleAudio.exe",
        @"Audio\SessionAudio.dll", @"Audio\SessionSetup.exe", @"Audio\SessionEffect.dll"];
    internal static readonly string Source = FullNative.Source;
    public static bool Installed => Files.All(f => File.Exists(Path.Combine(Source, f)));
    public string Root { get; }

    internal static void RejectLink(string path) => RejectLink(File.GetAttributes(path));
    internal static void RejectLink(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Unexpected Full directory link.");
    }

    internal static DirectorySecurity Permissions(string? sid, bool logs = false)
    {
        var acl = new DirectorySecurity();
        acl.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;RC;;;OW)" +
            (sid == null ? "" : $"(A;OICI;{(logs ? "0x1301bf" : "0x1200a9")};;;{sid})"));
        return acl;
    }

    private static void Protect(string path, string? sid, bool logs = false)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists) dir.Create(Permissions(sid, logs));
        RejectLink(path);
        var actual = dir.GetAccessControl();
        if (actual.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
            !(owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))
            throw new IOException("Untrusted Full directory owner.");
        foreach (FileSystemAccessRule rule in actual.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            var who = (SecurityIdentifier)rule.IdentityReference;
            if (who.Value == "S-1-3-4" && rule.FileSystemRights == FileSystemRights.ReadPermissions) continue;
            if (who.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || who.IsWellKnown(WellKnownSidType.LocalSystemSid)) continue;
            if (rule.AccessControlType != AccessControlType.Allow || !logs && (rule.FileSystemRights &
                ~(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize)) != 0 || logs && who.Value != sid)
                throw new IOException("Untrusted Full directory access.");
        }
    }

    public FullRunDirectory(string worker, HostSettings settings)
    {
        using var user = WindowsIdentity.GetCurrent();
        string sid = user.User!.Value;
        string parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlongDesk");
        string runs = Path.Combine(parent, "FullRuns");
        Protect(parent, null);
        Protect(runs, null);
        Root = Path.Combine(runs, "Full-" + Guid.NewGuid().ToString("N"));
        Protect(Root, sid);
        try
        {
            Protect(Path.Combine(Root, "logs"), sid, true);
            foreach (string file in Files)
            {
                string target = Path.Combine(Root, Path.GetFileName(file));
                CopyVerified(Path.Combine(Source, file), target);
                var info = new FileInfo(target);
                var acl = info.GetAccessControl();
                acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
                info.SetAccessControl(acl);
            }
            if (!Path.IsPathFullyQualified(worker) || !File.Exists(worker)) throw new FileNotFoundException("Missing Worker.");
            File.WriteAllBytes(Path.Combine(Root, "worker.path"), Encoding.Unicode.GetBytes(worker));
            File.WriteAllText(Path.Combine(Root, "host.id"), Environment.ProcessId.ToString());
            if (settings.FullAudioMode == "relay") File.WriteAllText(Path.Combine(Root, "desktop-audio"), "1");
            if (settings.FullKeepAudio) File.WriteAllText(Path.Combine(Root, "keep-full-audio"), "");
        }
        catch { Dispose(); throw; }
    }

    internal static void CopyVerified(string source, string target)
    {
        RejectLink(source);
        using var input = File.OpenRead(source);
        byte[] hash = SHA256.HashData(input);
        input.Position = 0;
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
        using var copy = File.OpenRead(target);
        if (!hash.SequenceEqual(SHA256.HashData(copy))) throw new IOException("Full staging failed.");
    }

    internal static void Clean(string root)
    {
        RejectLink(root);
        // Never recurse into the user-writable logs directory.
        string logs = Path.Combine(root, "logs");
        if (Directory.Exists(logs))
        {
            RejectLink(logs);
            foreach (string file in Directory.EnumerateFiles(logs)) { RejectLink(file); File.Delete(file); }
            Directory.Delete(logs);
        }
        foreach (string file in Directory.EnumerateFiles(root)) { RejectLink(file); File.Delete(file); }
        Directory.Delete(root);
    }

    public void Dispose()
    {
        try { Clean(Root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { DiagnosticLog.Host.Write("full.cleanup", errorCode: "operation_failed"); }
    }
}
