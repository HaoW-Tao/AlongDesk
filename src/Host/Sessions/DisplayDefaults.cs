using Microsoft.Win32;
using System.Text.Json;

namespace AlongDesk;

// One login at a time. The owning background thread holds the mutex until the display handshake.
internal sealed class DisplayDefaults : IDisposable
{
    private const string Path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\HeadlessTerminal";
    private const string Journal = @"SOFTWARE\AlongDesk\DisplayDefaultsRecovery";
    private readonly Mutex gate = new(false, @"Global\AlongDesk.DisplayDefaults");
    internal record Change(string Name, int? Before, int Written);
    private record Snapshot(bool Created, Change[] Values);

    public DisplayDefaults(HostSettings? settings = null)
    {
        try
        {
            if (!gate.WaitOne(0))
            {
                gate.Dispose();
                throw new ApiException("busy", "Full display in use.");
            }
        }
        catch (AbandonedMutexException) { }
        try
        {
            Recover();
            if (settings == null) return;
            using var current = Registry.LocalMachine.OpenSubKey(Path);
            Change ChangeFor(string name, int value) => new(name, (int?)current?.GetValue(name), value);
            var snapshot = new Snapshot(current == null, [ChangeFor("DefaultWidth", settings.DesktopWidth),
                ChangeFor("DefaultHeight", settings.DesktopHeight), ChangeFor("DefaultRefreshRate", settings.FullRefreshHz)]);
            using (var log = Registry.LocalMachine.CreateSubKey(Journal))
            {
                log.SetValue("Snapshot", JsonSerializer.Serialize(snapshot));
                log.Flush();
            }
            using var key = Registry.LocalMachine.CreateSubKey(Path);
            foreach (var item in snapshot.Values)
            {
                key.SetValue(item.Name, item.Written);
                if (!Equals(key.GetValue(item.Name), item.Written)) throw new IOException("Display write failed.");
            }
        }
        catch { Dispose(); throw; }
    }

    internal static void Restore(IEnumerable<Change> values, Func<string,object?> read, Action<string,int?> write)
    {
        foreach (var item in values)
            if (Equals(read(item.Name), item.Written)) write(item.Name, item.Before);
    }

    private static void Recover()
    {
        using var log = Registry.LocalMachine.OpenSubKey(Journal);
        if (log?.GetValue("Snapshot") is not string json) return;
        var snapshot = JsonSerializer.Deserialize<Snapshot>(json) ?? throw new InvalidDataException();
        bool remove = false;
        using (var key = Registry.LocalMachine.OpenSubKey(Path, true))
        {
            if (key != null)
            {
                Restore(snapshot.Values, key.GetValue, (name, value) =>
                {
                    if (value.HasValue) key.SetValue(name, value.Value);
                    else key.DeleteValue(name, false);
                    if (!Equals(key.GetValue(name), value)) throw new IOException("Display restore failed.");
                });
                remove = snapshot.Created && key.ValueCount == 0 && key.SubKeyCount == 0;
            }
        }
        if (remove) Registry.LocalMachine.DeleteSubKey(Path, false);
        Registry.LocalMachine.DeleteSubKey(Journal, false);
    }

    public void Dispose()
    {
        try { Recover(); }
        finally { gate.ReleaseMutex(); gate.Dispose(); }
    }
}
