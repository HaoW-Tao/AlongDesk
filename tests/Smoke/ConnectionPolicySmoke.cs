using AlongDesk;
using System.Text.Json;

internal static class ConnectionPolicySmoke
{
    private sealed class Store(LsaValues values) : IPolicyStore
    {
        public LsaValues Values = values;
        public int FailAt;
        public readonly List<string> Writes = [];
        public PolicyChange? Pending { get; set; }
        public bool FailBackup;
        public string? Backup
        {
            get;
            set
            {
                field = value;
                if (FailBackup && value != null) throw new IOException("injected backup failure");
            }
        }
        public LsaValues Read() => Values;
        public void Write(string name, int? value)
        {
            if (Pending == null && Backup == null) throw new Exception("write before journal");
            Writes.Add(name);
            Values = name == "ForceGuest" ? Values with { ForceGuest = value } : Values with { LimitBlankPasswordUse = value };
            if (Writes.Count == FailAt) throw new IOException("injected write failure");
        }
    }

    private static void Check(bool pass, string name)
    {
        if (!pass) throw new Exception(name);
    }
    private static void Conflict(Action run)
    {
        try { run(); throw new Exception("expected conflict"); }
        catch (ApiException error) when (error.Code == "policy_conflict") { }
    }

    public static Task RunAsync()
    {
        foreach (int limit in new[] { 0, 1 })
        foreach (string mode in new[] { "classicTemporary", "classicPermanent" })
        foreach (bool live in new[] { true, false })
        {
            LsaValues before = new(1, limit);
            var store = new Store(before);
            var tx = new PolicyTransaction(store);
            PolicyChange change = new(Guid.NewGuid(), mode, before, 7, 8);
            tx.Begin(change);
            Check(store.Pending == change && store.Values == new LsaValues(0, 1), "trial protected");
            Check(limit == 1 || store.Writes.SequenceEqual(["LimitBlankPasswordUse", "ForceGuest"]), "protect before Classic");
            Conflict(() => tx.Begin(change));
            var recovered = JsonSerializer.Deserialize<PolicyChange>(JsonSerializer.Serialize(change, Protocol.Json), Protocol.Json)!;
            tx.Finish(recovered, live);
            if (live && mode == "classicPermanent")
            {
                Check(store.Backup == $"v1:1:{limit}" && store.Values == new LsaValues(0, 1), "permanent");
                tx.Restore();
            }
            Check(store.Pending == null && store.Backup == null && store.Values == before, "policy restore");
        }
        PolicyChange trial = new(Guid.NewGuid(), "classicTemporary", new(1, 0), 1, 2);
        foreach (int failAt in new[] { 1, 2 })
        {
            var store = new Store(trial.Before) { FailAt = failAt };
            try { new PolicyTransaction(store).Begin(trial); throw new Exception("fault not injected"); }
            catch (IOException) { }
            Check(store.Values == trial.Before && store.Pending == null, "fault rollback");
        }
        var broken = new Store(trial.Before) { FailBackup = true };
        var permanent = trial with { Mode = "classicPermanent" };
        var committing = new PolicyTransaction(broken);
        committing.Begin(permanent);
        try { committing.Finish(permanent, true); throw new Exception("expected backup failure"); }
        catch (IOException) { }
        Check(broken.Pending == null && broken.Backup == null && broken.Read() == trial.Before, "commit failure rollback");
        var interrupted = new Store(new(0, 1)) { Pending = permanent, Backup = "v1:1:0" };
        new PolicyTransaction(interrupted).Rollback(permanent);
        Check(interrupted.Pending == null && interrupted.Backup == null && interrupted.Read() == trial.Before, "restart during commit");
        Conflict(() => committing.Begin(trial with { Mode = "unknown" }));
        var other = new Store(trial.Before);
        var policy = new PolicyTransaction(other);
        policy.Begin(trial);
        other.Values = new(0, 0);
        Conflict(() => policy.Rollback(trial));
        Check(other.Pending == trial && other.Values == new LsaValues(0, 0), "external policy preserved");
        other.Pending = null;
        other.Backup = "v1:1:0";
        Conflict(policy.Restore);
        Check(other.Backup != null && other.Values == new LsaValues(0, 0), "external changes preserve backup");
        foreach (int? limit in new int?[] { 1, null })
        {
            var change = trial with { Mode = "blankPassword", Before = new(1, limit) };
            var store = new Store(change.Before);
            var tx = new PolicyTransaction(store);
            tx.Begin(change);
            store.Values = new(0, 0);
            tx.Rollback(change);
            Check(store.Values == new LsaValues(0, limit) && store.Writes.All(k => k == "LimitBlankPasswordUse"), "blank scope");
        }
        return Task.CompletedTask;
    }
}
