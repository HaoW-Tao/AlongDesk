using System.Text.Json;

namespace AlongDesk;

internal enum ReceiverState { Unknown, Anchored, Pending }

internal sealed record ReceiverWindow(string WindowId, uint ProcessId, string Title = "", string ClassName = "", bool Enabled = true)
{
    public bool SameIdentity(ReceiverWindow? other) => other is not null && WindowId == other.WindowId && ProcessId == other.ProcessId;
}

internal sealed class DesktopReceiver
{
    public ReceiverState State { get; private set; } = ReceiverState.Unknown;
    public ReceiverWindow? Window { get; private set; }
    public ReceiverWindow? ExpectedTarget { get; private set; }
    public string Basis { get; private set; } = "unverified";

    public void Reset() { State = ReceiverState.Unknown; Window = null; ExpectedTarget = null; Basis = "unverified"; }

    public void Anchor(ReceiverWindow? window, string basis)
    {
        if (window is null || !window.Enabled) { Reset(); return; }
        State = ReceiverState.Anchored;
        Window = window;
        ExpectedTarget = null;
        Basis = basis;
    }

    public void AfterPointer(ReceiverWindow? hitTarget, ReceiverWindow? foregroundAfter)
    {
        if (hitTarget is null) { Reset(); return; }
        if (hitTarget.SameIdentity(foregroundAfter) && foregroundAfter!.Enabled)
            Anchor(foregroundAfter, "pointer_target");
        else
        {
            State = ReceiverState.Pending;
            ExpectedTarget = hitTarget;
            Basis = "pointer_target";
        }
    }

    public void AfterKeyPress(ReceiverWindow? foregroundAfter)
    {
        if (State != ReceiverState.Anchored || Window is not { } current) return;
        if (current.SameIdentity(foregroundAfter) && foregroundAfter!.Enabled)
            Window = foregroundAfter;
        else
        {
            State = ReceiverState.Pending;
            ExpectedTarget = null;
            Basis = "key_transition";
        }
    }

    public async Task<ReceiverWindow> SettleAndVerifyKeyboardAsync(Func<ReceiverWindow?> readForeground,
        JsonElement? explicitReceiver, Func<int, CancellationToken, Task> delay, CancellationToken cancellation,
        int maxWaitMs = 150, int pollMs = 15)
    {
        if (State == ReceiverState.Pending && ExpectedTarget is { } expected)
        {
            ReceiverWindow? previous = Window;
            for (int elapsed = 0; ; elapsed += pollMs)
            {
                cancellation.ThrowIfCancellationRequested();
                ReceiverWindow? fg = readForeground();
                if (expected.SameIdentity(fg))
                {
                    if (!fg!.Enabled) throw new ApiException("focus_changed", "Target window is disabled by a modal dialog.");
                    Anchor(fg, "pointer_target");
                    break;
                }
                if (fg is not null && !fg.SameIdentity(previous))
                {
                    Reset();
                    break;
                }
                if (elapsed >= maxWaitMs) { Reset(); break; }
                await delay(Math.Min(pollMs, maxWaitMs - elapsed), cancellation);
            }
        }
        ReceiverWindow? currentFg = readForeground();
        if (explicitReceiver is { ValueKind: JsonValueKind.Object } spec)
        {
            if (currentFg is null || !currentFg.Enabled || !MatchesSpec(currentFg, spec))
                throw new ApiException("precondition_failed", "Foreground window does not match expect.receiver.");
            Anchor(currentFg, "explicit_expect");
            return currentFg;
        }
        if (State != ReceiverState.Anchored || Window is not { } anchored || !anchored.SameIdentity(currentFg))
            throw new ApiException("focus_changed", "Keyboard receiver changed or is unconfirmed. Wait for the target window or observe again.");
        if (!currentFg!.Enabled)
            throw new ApiException("focus_changed", "Keyboard receiver is disabled by a modal dialog.");
        Window = currentFg;
        return currentFg;
    }

    public void VerifyContinuingKeyboard(ReceiverWindow? currentForeground)
    {
        if (State != ReceiverState.Anchored || Window is not { } anchored || !anchored.SameIdentity(currentForeground) || !currentForeground!.Enabled)
            throw new ApiException("focus_changed", "Keyboard receiver lost focus during input.");
    }

    public static bool MatchesSpec(ReceiverWindow window, JsonElement spec)
    {
        if (spec.ValueKind != JsonValueKind.Object) throw new ArgumentException("expect.receiver must be an object.");
        foreach (var field in spec.EnumerateObject())
        {
            bool ok = field.Name switch
            {
                "windowId" => field.Value.ValueKind == JsonValueKind.String && window.WindowId == field.Value.GetString(),
                "processId" => field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetUInt32(out uint pid) && window.ProcessId == pid,
                "titleContains" => field.Value.ValueKind == JsonValueKind.String &&
                    window.Title.Contains(field.Value.GetString()!, StringComparison.OrdinalIgnoreCase),
                "className" => field.Value.ValueKind == JsonValueKind.String && window.ClassName == field.Value.GetString(),
                _ => throw new ArgumentException($"Unsupported receiver precondition: {field.Name}.")
            };
            if (!ok) return false;
        }
        return true;
    }

    public object? Summary() => State == ReceiverState.Anchored && Window is { } w
        ? new { windowId = w.WindowId, processId = w.ProcessId, verified = true, basis = Basis }
        : null;
}
