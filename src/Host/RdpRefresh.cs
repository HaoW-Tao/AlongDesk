using Microsoft.Win32;
using System.Diagnostics;
using System.Text.Json;

namespace AlongDesk;

// Windows recreates the RDP display even on reattachment. Preserve the
// distinction between a missing value and an explicit DWORD, including zero.
internal sealed class RdpRefresh
{
    private const string Key = @"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations";
    private const string Value = "DWMFRAMEINTERVAL";
    private const string Rate = "DisplayRefreshRate";
    private const string Journal = @"SOFTWARE\AlongDesk";
    private const string Pending = "PendingRdpInterval";
    private sealed record Change(int? Original, int Temporary, Guid Id, int Owner, int? OriginalHz = null, int Hz = 0);
    private Guid _id;

    public string State { get; private set; } = "idle";
    public int? Requested { get; private set; }
    public bool Held { get; private set; }
    public string? Error { get; private set; }

    public void Begin(int interval, int hz)
    {
        // Keep the integer-ms interval from capping the requested display rate.
        if (hz > 0) interval = Math.Max(1, 1000 / hz);
        if (Held) Restore();
        if (Held) { State = "fallback"; return; }
        Error = null;
        Requested = interval;
        State = interval == 0 ? "default" : "requested";
        if (interval == 0) return;
        try
        {
            using var gate = new Mutex(false, @"Global\AlongDesk-RdpInterval", out bool created);
            if (!created) throw new IOException("Another interval change is in progress.");
            using var key = Registry.LocalMachine.OpenSubKey(Key, writable: true) ?? throw new IOException();
            object? value = key.GetValue(Value);
            if (value != null && value is not int) throw new InvalidDataException("Unexpected interval type.");
            int? originalHz = hz > 0 ? (int?)key.GetValue(Rate) : null;
            if ((int?)value == interval && (hz == 0 || originalHz == hz)) return;
            using var journal = Registry.LocalMachine.CreateSubKey(Journal);
            if (journal.GetValue(Pending) != null) throw new IOException("Pending refresh recovery.");
            _id = Guid.NewGuid();
            journal.SetValue(Pending, JsonSerializer.Serialize(new Change((int?)value, interval, _id, Environment.ProcessId, originalHz, hz)));
            Held = true;
            journal.Flush();
            using var watcher = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--watch-interval {_id:N}")
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden })
                ?? throw new IOException("Cannot start the interval recovery helper.");
            key.SetValue(Value, interval, RegistryValueKind.DWord);
            if (!Equals(key.GetValue(Value), interval)) throw new IOException("Interval readback failed.");
            if (hz > 0)
            {
                key.SetValue(Rate, hz, RegistryValueKind.DWord);
                if (!Equals(key.GetValue(Rate), hz)) throw new IOException("Refresh readback failed.");
            }
        }
        catch (Exception e)
        {
            State = "fallback";
            Error = $"interval_0x{e.HResult:X8}";
            Restore();
        }
    }

    // Independent of the UI timer. A crash or hung login must not leave a
    // machine-wide override behind. Never act on a later connection's journal.
    public static void Watch(Guid id)
    {
        using var journal = Registry.LocalMachine.OpenSubKey(Journal);
        if (journal?.GetValue(Pending) is not string json) return;
        var change = JsonSerializer.Deserialize<Change>(json);
        if (change?.Id != id) return;
        try
        {
            using var owner = Process.GetProcessById(change.Owner);
            for (int i = 0; i < 40 && !owner.WaitForExit(500); i++)
                if (!Equals(journal.GetValue(Pending), json)) return;
        }
        catch (ArgumentException) { } // Host already exited.
        new RdpRefresh { _id = id, Held = true }.Restore();
    }

    public void Reset()
    {
        Restore();
        if (!Held) { State = "idle"; Requested = null; }
    }

    public void Restore(bool recover = false)
    {
        if (!Held && !recover) return;
        try
        {
            using var gate = new Mutex(false, @"Global\AlongDesk-RdpInterval", out bool created);
            if (!created) return;
            using var journal = Registry.LocalMachine.OpenSubKey(Journal, writable: true);
            if (journal?.GetValue(Pending) is string json)
            {
                var change = JsonSerializer.Deserialize<Change>(json) ?? throw new InvalidDataException();
                if (Held && change.Id != _id) { Held = false; return; }
                if (recover && !Held && change.Owner > 0)
                {
                    try { using var other = Process.GetProcessById(change.Owner); if (!other.HasExited) return; }
                    catch (ArgumentException) { }
                }
                _id = change.Id;
                using var key = Registry.LocalMachine.OpenSubKey(Key, writable: true) ?? throw new IOException();
                void RestoreValue(string name, int temporary, int? original)
                {
                    if (!Equals(key.GetValue(name), temporary)) return;
                    if (original is int old) key.SetValue(name, old, RegistryValueKind.DWord);
                    else key.DeleteValue(name, false);
                    if (!Equals(key.GetValue(name), original)) throw new IOException("Refresh restoration failed.");
                }
                if (change.Hz > 0) RestoreValue(Rate, change.Hz, change.OriginalHz);
                RestoreValue(Value, change.Temporary, change.Original);
                journal.DeleteValue(Pending, false);
            }
            Held = false;
        }
        catch (Exception e)
        {
            Held = true;
            Error = $"restore_0x{e.HResult:X8}";
        }
    }
}
