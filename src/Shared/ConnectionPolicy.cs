using Microsoft.Win32;
using System.Diagnostics;
using System.Text.Json;

namespace AlongDesk;

internal readonly record struct LsaValues(int? ForceGuest, int? LimitBlankPasswordUse);
internal sealed record PolicyChange(Guid Id, string Mode, LsaValues Before, int Owner, long Started)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Blank => Mode == "blankPassword";
    [System.Text.Json.Serialization.JsonIgnore]
    public LsaValues Target => Blank ? Before with { LimitBlankPasswordUse = 0 } : new(0, 1);
}

internal interface IPolicyStore
{
    LsaValues Read();
    void Write(string name, int? value);
    PolicyChange? Pending { get; set; }
    string? Backup { get; set; }
}

internal sealed class PolicyTransaction(IPolicyStore store)
{
    private static ApiException Conflict() => new("policy_conflict", "Policy changed or recovery is pending.");
    private void Set(string name, int? value, LsaValues expected)
    {
        if (store.Read() != expected) throw Conflict();
        var after = name == "ForceGuest" ? expected with { ForceGuest = value } : expected with { LimitBlankPasswordUse = value };
        if (after == expected) return;
        store.Write(name, value);
        if (store.Read() != after) throw Conflict();
    }

    private static void Validate(PolicyChange change)
    {
        if (change.Id == Guid.Empty || change.Owner <= 0 || change.Started <= 0) throw Conflict();
        if (change.Blank ? change.Before.LimitBlankPasswordUse is not (null or 1) :
            change.Mode is not ("classicTemporary" or "classicPermanent") || change.Before is not { ForceGuest: 1, LimitBlankPasswordUse: 0 or 1 })
            throw Conflict();
    }

    public void Begin(PolicyChange change)
    {
        Validate(change);
        if (store.Pending != null || store.Read() != change.Before || (!change.Blank && store.Backup != null)) throw Conflict();
        try
        {
            store.Pending = change;
            if (store.Pending != change) throw Conflict();
            Set("LimitBlankPasswordUse", change.Target.LimitBlankPasswordUse, change.Before);
            if (!change.Blank) Set("ForceGuest", 0, new(1, 1));
        }
        catch { if (store.Pending == change) Rollback(change); throw; }
    }

    public void Finish(PolicyChange change, bool live)
    {
        if (store.Pending != change) throw Conflict();
        if (live && change.Mode == "classicPermanent")
        {
            if (store.Read() != change.Target || store.Backup != null) throw Conflict();
            string backup = $"v1:1:{change.Before.LimitBlankPasswordUse}";
            try
            {
                store.Backup = backup;
                if (store.Backup != backup) throw Conflict();
                store.Pending = null;
            }
            catch
            {
                if (store.Pending == change) Rollback(change);
                throw;
            }
        }
        else Rollback(change);
    }

    public void Rollback(PolicyChange change)
    {
        Validate(change);
        if (store.Pending != change) throw Conflict();
        var current = store.Read();
        if (change.Blank)
        {
            // Blank logins own only this one value. Never rewrite ForceGuest.
            if (current.LimitBlankPasswordUse == 0) Set("LimitBlankPasswordUse", change.Before.LimitBlankPasswordUse, current);
            else if (current.LimitBlankPasswordUse != change.Before.LimitBlankPasswordUse) throw Conflict();
        }
        else
        {
            if (current == change.Target) Set("ForceGuest", 1, current);
            else if (current != change.Before && current != new LsaValues(1, 1)) throw Conflict();
            if (store.Read() != change.Before) Set("LimitBlankPasswordUse", change.Before.LimitBlankPasswordUse, new(1, 1));
            if (store.Read() != change.Before) throw Conflict();
            if (change.Mode == "classicPermanent" && store.Backup == $"v1:1:{change.Before.LimitBlankPasswordUse}")
                store.Backup = null;
        }
        store.Pending = null;
    }

    public void Restore()
    {
        if (store.Pending != null || store.Backup is not ("v1:1:0" or "v1:1:1")) throw Conflict();
        int original = store.Backup![5] - '0';
        var current = store.Read();
        if (current == new LsaValues(0, 1)) Set("ForceGuest", 1, current);
        if (store.Read() != new LsaValues(1, original)) Set("LimitBlankPasswordUse", original, new(1, 1));
        if (store.Read() != new LsaValues(1, original)) throw Conflict();
        store.Backup = null;
    }
}

internal sealed class ConnectionPolicy : IPolicyStore, IDisposable
{
    internal const string Lsa = @"SYSTEM\CurrentControlSet\Control\Lsa";
    internal const string Journal = @"SOFTWARE\AlongDesk\ConnectionRecovery";
    internal const string Legacy = @"SOFTWARE\AlongDeskConnectionCheck_v1";
    private const string Gate = @"Global\AlongDeskClassicWindow";
    private readonly RegistryKey journal = Registry.LocalMachine.CreateSubKey(Journal);
    private readonly RegistryKey lsa = Registry.LocalMachine.OpenSubKey(Lsa, true) ?? throw new IOException();
    public void Dispose() { journal.Dispose(); lsa.Dispose(); }

    public static int? Dword(RegistryKey key, string name) => key.GetValue(name) switch
    {
        null => null,
        int value when key.GetValueKind(name) == RegistryValueKind.DWord => value,
        _ => throw new ApiException("policy_conflict", "Unexpected policy type.")
    };
    public LsaValues Read() => new(Dword(lsa, "ForceGuest"), Dword(lsa, "LimitBlankPasswordUse"));
    public void Write(string name, int? value)
    {
        if (value.HasValue) lsa.SetValue(name, value.Value, RegistryValueKind.DWord);
        else lsa.DeleteValue(name, false);
    }

    private void Record(string key, string? value)
    {
        if (value == null) journal.DeleteValue(key, false);
        else journal.SetValue(key, value);
        journal.Flush();
        if (!Equals(journal.GetValue(key), value)) throw new IOException();
    }
    public PolicyChange? Pending
    {
        get => journal.GetValue("Pending") switch
        {
            null => null,
            string json => JsonSerializer.Deserialize<PolicyChange>(json, Protocol.Json) ?? throw new IOException(),
            _ => throw new IOException()
        };
        set => Record("Pending", value == null ? null : JsonSerializer.Serialize(value, Protocol.Json));
    }
    public string? Backup
    {
        get => (string?)journal.GetValue("Original");
        set => Record("Original", value);
    }

    private static void Locked(Action<ConnectionPolicy> run)
    {
        using var mutex = new Mutex(false, Gate);
        try { if (!mutex.WaitOne(0)) throw new ApiException("busy", "Another policy operation is active."); }
        catch (AbandonedMutexException) { }
        try { using var store = new ConnectionPolicy(); run(store); }
        finally { mutex.ReleaseMutex(); }
    }

    private static PolicyChange New(string mode, LsaValues before)
    {
        using var owner = Process.GetCurrentProcess();
        return new(Guid.NewGuid(), mode, before, owner.Id, owner.StartTime.ToUniversalTime().Ticks);
    }

    private static void Begin(PolicyChange change)
    {
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\AlongDesk-Policy-" + change.Id.ToString("N"), out bool created);
        if (!created) throw new IOException();
        using var guard = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--watch-policy {change.Id:N}")
            { UseShellExecute = false, CreateNoWindow = true }) ?? throw new IOException();
        if ((!change.Blank && !ready.WaitOne(5000)) || guard.HasExited) throw new ApiException("repair_failed", "Policy guard unavailable.");
        Locked(s =>
        {
            if (!change.Blank) s.ImportLegacy();
            new PolicyTransaction(s).Begin(change);
        });
    }

    public static void Watch(Guid id)
    {
        if (EventWaitHandle.TryOpenExisting(@"Local\AlongDesk-Policy-" + id.ToString("N"), out var ready))
            using (ready) ready.Set();
        var timer = Stopwatch.StartNew();
        PolicyChange? active = null;
        while (timer.Elapsed < TimeSpan.FromSeconds(120))
        {
            Thread.Sleep(active == null ? 50 : 300);
            using var key = Registry.LocalMachine.OpenSubKey(Journal);
            if (key?.GetValue("Pending") is not string json)
            {
                if (active != null || timer.Elapsed.TotalSeconds > 8) return;
                continue;
            }
            active = JsonSerializer.Deserialize<PolicyChange>(json, Protocol.Json);
            if (active?.Id != id) return;
            if (!OwnerAlive(active)) break;
        }
        for (int retry = 0; retry < 20; retry++)
        {
            try { Locked(s => { if (s.Pending is { } p && p.Id == id) new PolicyTransaction(s).Rollback(p); }); return; }
            catch when (retry < 19) { Thread.Sleep(250); }
        }
    }

    private static bool OwnerAlive(PolicyChange p)
    {
        try { using var owner = Process.GetProcessById(p.Owner); return owner.StartTime.ToUniversalTime().Ticks == p.Started && !owner.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public static IDisposable? AcquireBlank()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Lsa) ?? throw new IOException();
        var before = new LsaValues(Dword(key, "ForceGuest"), Dword(key, "LimitBlankPasswordUse"));
        if (before.LimitBlankPasswordUse == 0)
        {
            using var journal = Registry.LocalMachine.OpenSubKey(Journal);
            if (journal?.GetValue("Pending") != null) throw new ApiException("busy", "Policy recovery is pending.");
            return null;
        }
        var change = New("blankPassword", before);
        Begin(change);
        return new Lease(change);
    }

    private sealed class Lease(PolicyChange change) : IDisposable
    {
        public void Dispose() => Locked(s =>
        {
            if (s.Pending == change) new PolicyTransaction(s).Rollback(change);
        });
    }

    public static async Task<bool> TrialAsync(bool permanent, LsaValues before, Func<Task<bool>> retest)
    {
        var change = New(permanent ? "classicPermanent" : "classicTemporary", before);
        Begin(change);
        bool live = false;
        try { return live = await retest().ConfigureAwait(false); }
        finally { Locked(s => new PolicyTransaction(s).Finish(change, live)); }
    }

    private void ImportLegacy()
    {
        using var legacy = Registry.LocalMachine.OpenSubKey(Legacy, true);
        if (legacy?.GetValue("Original") is not string old) return;
        if (old is not ("v1:1:0" or "v1:1:1") || Backup != null && Backup != old) throw new IOException();
        Backup = old;
        legacy.DeleteValue("Original");
    }

    private const string SignInOriginal = "PasswordlessOriginal";
    internal static bool HasSignInBackup()
    {
        using var key = Registry.LocalMachine.OpenSubKey(Journal);
        return key?.GetValue(SignInOriginal) != null;
    }

    internal static void ChangeSignIn(bool restore) => Locked(s =>
    {
        if (s.Pending != null) throw new ApiException("busy", "Policy recovery is pending.");
        using var device = Registry.LocalMachine.OpenSubKey(SessionAuth.PasswordlessKeyPath, true)
            ?? throw new ApiException("repair_unavailable", "Sign-in setting unavailable.");
        const string name = SessionAuth.PasswordlessValueName;
        int? original = Dword(s.journal, SignInOriginal);
        int? current = Dword(device, name);
        if (restore)
        {
            if (original != 2 || current is not (0 or 2))
                throw new ApiException("policy_conflict", "Sign-in setting changed.");
        }
        else
        {
            if (original != null) throw new ApiException("policy_conflict", "Sign-in backup already exists.");
            if (current != 2 || !SessionAuth.InspectSignInPolicy().IsInternetIdentity)
                throw new ApiException("repair_unavailable", "Hello-only Microsoft account sign-in is not active.");
            s.journal.SetValue(SignInOriginal, 2, RegistryValueKind.DWord);
            s.journal.Flush();
            if (Dword(s.journal, SignInOriginal) != 2) throw new IOException();
        }
        int target = restore ? 2 : 0;
        if (Dword(device, name) != current) throw new ApiException("policy_conflict", "Sign-in setting changed.");
        if (current != target) device.SetValue(name, target, RegistryValueKind.DWord);
        if (Dword(device, name) != target) throw new IOException();
        if (restore) s.Record(SignInOriginal, null);
    });

    public static void Restore() => Locked(s =>
    {
        s.ImportLegacy();
        if (s.Pending is { } p)
        {
            if (OwnerAlive(p)) throw new ApiException("busy", "Policy trial in progress.");
            new PolicyTransaction(s).Rollback(p);
        }
        else new PolicyTransaction(s).Restore();
    });

    public static void Recover()
    {
        // Startup only recovers unfinished leases. No service, event or sharing probes.
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AlongDesk", "blank-password-guard.json");
        using var key = Registry.LocalMachine.OpenSubKey(Journal);
        using var legacy = Registry.LocalMachine.OpenSubKey(Legacy);
        if (key?.GetValue("Pending") == null && legacy?.GetValue("Original") == null && !File.Exists(path)) return;
        Locked(s =>
        {
            if (s.Pending is { } p && !OwnerAlive(p)) new PolicyTransaction(s).Rollback(p);
            if (s.Pending == null) s.ImportLegacy();
            if (s.Pending == null && File.Exists(path))
            {
                // Old releases only created a lease when switching 1 to 0.
                using var record = JsonDocument.Parse(File.ReadAllText(path));
                if (record.RootElement.GetProperty("originalValue").GetInt32() != 1) throw new IOException();
                if (s.Read().LimitBlankPasswordUse == 0) s.Write("LimitBlankPasswordUse", 1);
                if (s.Read().LimitBlankPasswordUse != 1) throw new IOException();
                File.Delete(path);
            }
        });
    }
}
