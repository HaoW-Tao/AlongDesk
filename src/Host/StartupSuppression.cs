using Microsoft.Win32;
using System.Security.Principal;
using System.Text.Json;

namespace AlongDesk;

internal sealed class StartupSuppression
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovalPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string JournalPath = @"SOFTWARE\AlongDesk\StartupRecovery";
    private sealed record Entry(bool Machine, string Group, string Name, byte[]? Original);
    private sealed record ChangeSet(byte[] Disabled, List<Entry> Entries);
    private readonly ChangeSet _changes;
    private readonly string _owner;
    private bool _restored;
    public int Count { get; private set; }

    private StartupSuppression(string owner, ChangeSet changes) { _owner = owner; _changes = changes; }

    public static StartupSuppression? Read()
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
        return new(owner, new(disabled, entries));
    }

    public void Hold()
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
            if (Count == 0) Restore();
        }
        catch
        {
            Restore();
            throw;
        }
    }

    private static RegistryKey Root(Entry entry) => entry.Machine ? Registry.LocalMachine : Registry.CurrentUser;

    public static void Recover()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string owner = identity.User!.Value;
        using RegistryKey? journal = Registry.LocalMachine.OpenSubKey(JournalPath);
        if (journal?.GetValue(owner) is string json)
            new StartupSuppression(owner, JsonSerializer.Deserialize<ChangeSet>(json)
                ?? throw new InvalidDataException("Unreadable startup recovery record.")).Restore();
    }

    public void Restore()
    {
        lock (_changes)
        {
            if (_restored) return;
            List<Exception> failures = [];
            foreach (Entry entry in _changes.Entries)
            {
                try
                {
                    using RegistryKey? key = Root(entry).OpenSubKey(ApprovalPath + entry.Group, writable: true);
                    if (key?.GetValue(entry.Name) is not byte[] current || !current.SequenceEqual(_changes.Disabled)) continue;
                    if (entry.Original is null) key.DeleteValue(entry.Name, false);
                    else key.SetValue(entry.Name, entry.Original, RegistryValueKind.Binary);
                    object? restored = key.GetValue(entry.Name);
                    if (entry.Original is null ? restored is not null : restored is not byte[] data || !data.SequenceEqual(entry.Original))
                        throw new IOException("Windows did not confirm startup restoration.");
                }
                catch (Exception error) { failures.Add(error); }
            }
            if (failures.Count != 0) throw new AggregateException("Could not restore all startup approvals.", failures);
            using RegistryKey? journal = Registry.LocalMachine.OpenSubKey(JournalPath, writable: true);
            journal?.DeleteValue(_owner, false);
            _restored = true;
        }
    }
}
