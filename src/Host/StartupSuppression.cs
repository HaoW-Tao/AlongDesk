using Microsoft.Win32;
using System.Security.Principal;
using System.Text.Json;

namespace AlongDesk;

internal sealed class StartupSuppression
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string JournalPath = @"SOFTWARE\AlongDesk\StartupRecovery";
    internal const string LegacyPath = @"SOFTWARE\AlongDeskLab\HeadlessSession\StartupRecovery";
    internal static TimeSpan ReadyHold(string route) => TimeSpan.FromSeconds(route == "full" ? 45 : 90);
    internal sealed record Entry(bool Machine, string Group, string Name, byte[]? Original);
    private sealed record ChangeSet(byte[] Disabled, List<Entry> Entries, ProcessIdentity? Process = null);
    private readonly ChangeSet _changes;
    private readonly string _owner;
    private bool _restored;
    public int Count { get; private set; }

    private StartupSuppression(string owner, ChangeSet changes) { _owner = owner; _changes = changes; }

    private static T Locked<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, @"Global\AlongDesk-StartupSuppression");
        try { mutex.WaitOne(); }
        catch (AbandonedMutexException) { }
        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    public static StartupSuppression? Acquire() => Locked(() =>
    {
        var selection = Read();
        selection?.Hold();
        return selection;
    });

    private static StartupSuppression? Read()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string owner = identity.User!.Value;
        List<Entry> entries = [];
        foreach (bool machine in new[] { false, true })
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
            void Collect(string group, IEnumerable<string> names)
            {
                using RegistryKey? approval = root.OpenSubKey(ApprovalPath + group);
                foreach (string name in names)
                {
                    object? original = approval?.GetValue(name);
                    // Missing approval means enabled by default. Preserve disabled, policy and unfamiliar states.
                    if (original is null || original is byte[] { Length: 12 } bytes && BitConverter.ToUInt32(bytes) == 2)
                        entries.Add(new(machine, group, name, original as byte[]));
                }
            }

            foreach (RegistryView view in machine ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry64 })
            {
                using RegistryKey source = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);
                using RegistryKey? run = source.OpenSubKey(RunPath);
                if (run is not null)
                    Collect(view == RegistryView.Registry64 ? "Run" : "Run32",
                        run.GetValueNames().Where(n => n.Length != 0 && run.GetValue(n) is string command && !string.IsNullOrWhiteSpace(command)));
            }
            string folder = Environment.GetFolderPath(machine ? Environment.SpecialFolder.CommonStartup : Environment.SpecialFolder.Startup);
            if (Directory.Exists(folder))
                Collect("StartupFolder", new DirectoryInfo(folder).EnumerateFiles()
                    .Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .Select(f => f.Name));
        }
        if (entries.Count == 0) return null;
        byte[] disabled = new byte[12];
        disabled[0] = 3;
        BitConverter.TryWriteBytes(disabled.AsSpan(4), DateTime.UtcNow.ToFileTimeUtc());
        return new(owner, new(disabled, entries, ProcessIdentity.Current()));
    }

    private void Hold()
    {
        using RegistryKey journal = Registry.LocalMachine.CreateSubKey(JournalPath);
        if (journal.GetValue(_owner) is not null) throw new InvalidOperationException("Pending startup settings must be restored before connecting.");
        journal.SetValue(_owner, JsonSerializer.Serialize(_changes));
        journal.Flush();
        try
        {
            foreach (Entry entry in _changes.Entries)
            {
                using RegistryKey key = Root(entry).CreateSubKey(ApprovalPath + entry.Group);
                object? current = key.GetValue(entry.Name);
                if (entry.Original is null ? current is null : current is byte[] b && b.SequenceEqual(entry.Original))
                {
                    key.SetValue(entry.Name, _changes.Disabled, RegistryValueKind.Binary);
                    if (key.GetValue(entry.Name) is not byte[] readback || !readback.SequenceEqual(_changes.Disabled))
                        throw new IOException("Windows did not confirm a temporary startup change.");
                    Count++;
                }
            }
            if (Count == 0) RestoreCore();
        }
        catch
        {
            RestoreCore();
            throw;
        }
    }

    private static RegistryKey Root(Entry entry) => entry.Machine ? Registry.LocalMachine : Registry.CurrentUser;

    internal sealed record RecoveryState(int PendingCount, int Recoverable, string OwnerState);
    internal static RecoveryState Inspect()
    {
        using var identity = WindowsIdentity.GetCurrent();
        int count = 0, recoverable = 0;
        string state = "none";
        foreach (var path in JournalPaths)
        {
            using var journal = Registry.LocalMachine.OpenSubKey(path);
            if (journal?.GetValue(identity.User!.Value) is not { } value) continue;
            count++;
            if (value is not string json) throw new InvalidDataException();
            string owner = Parse(json).Process?.State() ?? "unknown";
            if (owner == "exited") recoverable++;
            state = state == "none" || state == owner ? owner : "mixed";
        }
        return new(count, recoverable, state);
    }

    internal static object RestoreAbandoned() => Locked<object>(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        string owner = identity.User!.Value;
        int restored = 0, skipped = 0;
        foreach (var path in JournalPaths)
        {
            using var journal = Registry.LocalMachine.OpenSubKey(path, writable: true);
            if (journal?.GetValue(owner) is not string json) continue;
            var changes = Parse(json);
            if (changes.Process?.State() != "exited") continue;
            RestoreEntries(changes, (entry, disabled) =>
            {
                if (!RestoreEntry(entry, disabled)) skipped++;
            });
            if (!Equals(journal.GetValue(owner), json)) throw new ApiException("policy_conflict", "Recovery record changed.");
            journal.DeleteValue(owner);
            restored++;
        }
        if (restored == 0) throw new ApiException("repair_unavailable", "No abandoned startup record.");
        var after = Inspect();
        return new { action = "startupRestore", changed = true, repaired = after.Recoverable == 0,
            verified = after.Recoverable == 0, restored, skipped, remaining = after.PendingCount };
    });

    public static void Recover() => Locked(() =>
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string owner = identity.User!.Value;
        foreach (var path in JournalPaths)
        {
            using var journal = Registry.LocalMachine.OpenSubKey(path, writable: true);
            if (journal?.GetValue(owner) is not string json) continue;
            if (RestoreRecord(json, (entry, disabled) => RestoreEntry(entry, disabled))) journal.DeleteValue(owner, false);
        }
        return true;
    });

    internal static bool RestoreRecord(string json, Action<Entry, byte[]> restore)
    {
        var changes = Parse(json);
        if (changes.Process is { } process && process.State() != "exited") return false;
        RestoreEntries(changes, restore);
        return true;
    }

    internal static readonly string[] JournalPaths = [JournalPath, LegacyPath];
    private static ChangeSet Parse(string json)
    {
        var changes = JsonSerializer.Deserialize<ChangeSet>(json);
        if (changes?.Disabled is not { Length: > 0 } || changes.Entries == null ||
            changes.Entries.Any(e => e == null || e.Group is not ("Run" or "Run32" or "StartupFolder") || string.IsNullOrEmpty(e.Name)))
            throw new InvalidDataException("Unreadable startup recovery record.");
        return changes;
    }

    public void Restore() => Locked(() => { RestoreCore(); return true; });

    private void RestoreCore()
    {
        if (_restored) return;
        using var journal = Registry.LocalMachine.OpenSubKey(JournalPath, writable: true);
        if (journal?.GetValue(_owner) is string json && Parse(json).Disabled.SequenceEqual(_changes.Disabled))
        {
            RestoreEntries(_changes, (entry, disabled) => RestoreEntry(entry, disabled));
            journal.DeleteValue(_owner, false);
        }
        _restored = true;
    }

    private static void RestoreEntries(ChangeSet changes, Action<Entry, byte[]> restore)
    {
        List<Exception> failures = [];
        foreach (var entry in changes.Entries)
        {
            try { restore(entry, changes.Disabled); }
            catch (Exception error) { failures.Add(error); }
        }
        if (failures.Count != 0) throw new AggregateException("Could not restore all startup approvals.", failures);
    }

    internal static bool Owned(object? current, byte[] disabled) => current is byte[] bytes && bytes.SequenceEqual(disabled);

    private static bool RestoreEntry(Entry entry, byte[] disabled)
    {
        using RegistryKey? key = Root(entry).OpenSubKey(ApprovalPath + entry.Group, writable: true);
        if (key == null || !Owned(key.GetValue(entry.Name), disabled)) return false;
        if (entry.Original is null) key.DeleteValue(entry.Name, false);
        else key.SetValue(entry.Name, entry.Original, RegistryValueKind.Binary);
        object? restored = key.GetValue(entry.Name);
        if (entry.Original is null ? restored is not null : !Owned(restored, entry.Original))
            throw new IOException("Windows did not confirm startup restoration.");
        return true;
    }
}
