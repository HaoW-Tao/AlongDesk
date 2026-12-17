using System.Text.Json;

namespace AlongDesk;

// The independent control pipe can win the race with the write it cancels. Keep the
// cancellation for this Worker's lifetime, including across pause/resume.
internal sealed class ManagedSteps
{
    private readonly HashSet<Guid> _cancelled = [];

    // Called under WorkerLoop's dispatch lock, before starting or cancelling a task.
    internal Guid? Receive(string method, JsonElement parameters, Guid? activeWrite)
    {
        if (!parameters.TryGetProperty("_managedStep", out var value)) return null;
        if (value.ValueKind != JsonValueKind.String || !Guid.TryParseExact(value.GetString(), "N", out var step))
            throw new ArgumentException("Invalid managed step ID.");
        if (method is "worker.cancel" or "worker.pause")
        {
            _cancelled.Add(step);
            if (method == "worker.cancel" && activeWrite.HasValue && activeWrite != step)
                throw new ApiException("operation_not_active", "The supplied step does not own the current write.");
        }
        else if (_cancelled.Contains(step))
            throw new ApiException("operation_cancelled", "This step was cancelled before it reached the Worker.");
        return step;
    }
}

// Per request. An unanswered call can have succeeded, even when earlier segments were acknowledged.
internal sealed class DispatchEvidence
{
    private bool _inFlight, _complete;
    internal uint Accepted { get; private set; }
    internal string State => _inFlight ? "unknown" : _complete ? "dispatched" : Accepted > 0 ? "partial" : "not_sent";
    internal bool DefinitelyRejected(uint previous) => !_inFlight && Accepted == previous;

    internal void Begin() => _inFlight = true;
    internal void Acknowledge(uint accepted = 1)
    {
        _inFlight = false;
        Accepted += accepted;
    }
    internal void Complete()
    {
        if (_inFlight) Acknowledge();
        _complete = true;
    }
}

internal static class ManagedWorker
{
    private static bool NormalInput(IntPtr owner, NativeDesktop.GuiThreadInfo gui) =>
        gui.Active == owner && gui.MenuOwner == IntPtr.Zero && gui.MoveSize == IntPtr.Zero &&
        (gui.Flags & ~1u) == 0; // Only GUI_CARETBLINKING may vary.

    internal static bool CapturedComboList(IntPtr owner, IntPtr popup, NativeDesktop.GuiThreadInfo gui, IntPtr focusRoot) =>
        NormalInput(owner, gui) && gui.Capture == popup && gui.Focus != IntPtr.Zero && focusRoot == owner;

    internal static bool CanContinueDrag(IntPtr owner, NativeDesktop.GuiThreadInfo gui, IntPtr captureRoot) =>
        NormalInput(owner, gui) && gui.Capture != IntPtr.Zero && captureRoot == owner;

    internal static void CheckRegistration(JsonElement state, string channel, string method)
    {
        if (method is "input.keyUp" or "input.mouseUp") return;
        if (!state.TryGetProperty("worker", out var wrapper) || wrapper.ValueKind != JsonValueKind.Object ||
            !wrapper.TryGetProperty("worker", out var worker) || worker.ValueKind != JsonValueKind.Object ||
            !worker.TryGetProperty("channel", out var registered) || registered.GetString() != channel)
            throw new ApiException("session_changed", "This Worker is no longer registered.");
        if (state.TryGetProperty("viewer", out var viewer) && viewer.ValueKind == JsonValueKind.Object &&
            viewer.TryGetProperty("takeoverActive", out var takeover) && takeover.GetBoolean())
            throw new ApiException("worker_paused", "The user has taken control of the child desktop.");
    }

    // Check identity and every other condition even if the target state already holds.
    internal static bool CheckExpected(JsonElement expect, string method, string? desiredValue,
        Func<string, object?> current)
    {
        if (expect.ValueKind != JsonValueKind.Object) throw new ArgumentException("expect must be an object.");
        bool skip = false;
        foreach (var field in expect.EnumerateObject())
        {
            object? actual = current(field.Name);
            bool equal = actual switch
            {
                bool b => field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False && b == field.Value.GetBoolean(),
                int i => field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out int n) && n == i,
                string s => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() == s,
                _ => false
            };
            if (equal) continue;
            bool satisfied = (method, field.Name, actual) switch
            {
                ("element.toggle", "toggleState", "on" or "off") =>
                    field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is "off" or "on",
                ("element.select", "selected", true) => field.Value.ValueKind == JsonValueKind.False,
                ("element.expand", "expandState", "expanded") => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is "collapsed" or "partiallyExpanded",
                ("element.collapse", "expandState", "collapsed") => field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is "expanded" or "partiallyExpanded",
                ("element.setValue", "value", string value) => field.Value.ValueKind == JsonValueKind.String && value == desiredValue,
                _ => false
            };
            if (!satisfied)
                throw new ApiException("precondition_failed", $"The current {field.Name} does not match the observation. Observe again.");
            skip = true;
        }
        return skip;
    }
}
