using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AlongDesk;

internal sealed record FullInspection(bool PayloadPresent, int? Support, bool? DirectoryTrusted, bool DirectoryPresent);

internal static class ConnectionFullDiagnostics
{
    internal static readonly string[] Files = ["FullBroker.exe", "FullHost.dll",
        @"Audio\WinPcmFork.dll", @"Audio\WinPcmForkSetup.exe", @"Audio\WinPcmForkEffect.dll"];

    internal static void CheckAccess(FileSystemSecurity actual, string? sid = null, bool logs = false)
    {
        if (new RawSecurityDescriptor(actual.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl == null ||
            actual.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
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

    // Resolve only this bundle, or its sibling Worker in a source build.
    private static string Worker()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "alongdesk-worker.exe");
        if (File.Exists(beside)) return beside;
        var config = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        if (config?.Parent?.Name == "bin" && config.Parent.Parent?.Name is "Cli" or "Host" &&
            config.Parent.Parent.Parent?.Name == "src")
            return Path.Combine(config.Parent.Parent.Parent.FullName, "Worker", "bin", config.Name,
                "net10.0-windows10.0.19041.0", "alongdesk-worker.exe");
        return beside;
    }

    internal static FullInspection Inspect(CancellationToken token)
    {
        string worker = Worker();
        string source = Path.GetDirectoryName(DesktopAudioInstaller.BuildDirectory)!;
        bool payload = File.Exists(worker) && Files.All(name => File.Exists(Path.Combine(source, name)));
        bool? trusted = null;
        bool present = false;
        try
        {
            string parent = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlongDesk");
            foreach (var dir in new[] { parent, Path.Combine(parent, "FullRuns") })
            {
                if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
                CheckAccess(new DirectoryInfo(dir).GetAccessControl());
            }
            present = true;
            trusted = true;
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { trusted = true; }
        catch (UnauthorizedAccessException) { }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { trusted = false; }
        int? support = null;
        if (File.Exists(worker))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(worker, "--check-full-support")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
                if (probe != null)
                {
                    if (probe.WaitForExit(3000)) support = probe.ExitCode;
                    else probe.Kill();
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
        }
        return new(payload, support, trusted, present);
    }
}
