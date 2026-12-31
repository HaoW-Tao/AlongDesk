using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal sealed record DiagnosticRecord(int Schema, DateTimeOffset Timestamp, string Component,
    string? RequestId, string? Method, string Stage, double ElapsedMs, string? ErrorCode, string? EventName);

// Metadata only. Never pass request parameters, result objects or exception messages here.
internal sealed partial class DiagnosticLog(string component, string? directory = null, int maxBytes = DiagnosticLog.MaxBytes)
{
    public const int MaxBytes = 2 * 1024 * 1024, Archives = 3;
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "AlongDesk", "logs");
    public static readonly DiagnosticLog Host = new("host"), Worker = new("worker"), Cli = new("cli");
    internal static readonly string[] Components = ["host", "worker", "cli"];
    static DiagnosticLog() => RegisterConnectionErrors(Errors);
    static partial void RegisterConnectionErrors(HashSet<string> errors);
    internal static string SafeStage(string? stage) => stage != null && Stages.Contains(stage) ? stage : "event";
    private static readonly string[] Stages = ["preflight", "staging", "prepareLogin", "serviceCreate", "serviceStart",
        "serviceStatus", "broker", "sessionCreate", "sessionIdentity", "seatLaunch", "seatHandshake", "seat", "display",
        "preview", "audioRouter", "audioStatus", "audioSetup", "audioDescriptor", "audioReceiver", "comInitialize",
        "connect", "logon", "initialize", "fatal", "disconnected", "runtime", "recovery", "logoff", "cleanup", "accept", "read", "validate", "dispatch", "reply", "execute",
        "startup", "shutdown", "event", "export", "input-method-helper", "input-method-maintenance", "full.cleanup", "full.handshake", "full.audio_rebind_required"];
    private static readonly HashSet<string> Events = new(StringComparer.Ordinal)
    {
        "recording.failed",
        "session.full_exit", "auth.save_failed", "auth.import_failed", "preview.dxgiFailed",
        "audio.muted", "auth.cleared", "auth.policy_adjusted", "auth.saved", "display.changed", "display.requested", "host.error", "host.started", "inputMethod.changed", "process.launch_requested",
        "preview.started", "preview.fallback", "profile.deleted", "session.changed", "session.state", "session.wait_timeout", "settings.changed", "startup.restore_failed",
        "takeover.changed", "transport.retry", "transport.connected", "transport.disconnected", "transport.logon_notice", "viewer.changed", "viewer.hidden", "viewer.shown",
        "windows.session_changed", "windows.notifications_unavailable", "startup.active", "startup.recovering", "startup.restored"
    };
    private static readonly HashSet<string> Errors = new(StringComparer.Ordinal)
    {
        "recording_active", "recording_inactive", "recording_failed",
        "invalid_request", "timeout", "access_denied", "operation_failed", "app_not_allowed", "application_conflict", "audio_unavailable", "busy",
        "capture_too_large", "capture_unavailable", "capture_unsupported", "clipboard_busy", "clipboard_changed",
        "clipboard_unavailable", "clipboard_write_failed", "credential_required", "focus_changed", "focus_not_acquired", "frame_stream_unavailable", "host_desktop_isolated", "host_not_running", "host_stopping", "policy_conflict", "repair_failed",
        "full_session_active", "full_unsupported", "full_logoff_unconfirmed", "full_login_failed", "full_password_required",
        "session_route_busy", "credential_rejected", "unsupported_route", "preview_expired",
        "audio_unavailable", "audio_conflict", "enhancements_disabled", "connection_failed", "repair_unavailable", "confirmation_required", "session_not_idle", "smb_busy", "managed_policy", "input_already_held",
        "display_failed", "input_failed", "input_busy", "input_method_failed", "input_method_unavailable", "input_method_unconfirmed", "input_not_held",
        "input_release_unconfirmed", "input_transport_conflict", "input_transport_unsupported", "input_unavailable",
        "invalid_capture", "invalid_cursor", "live_resize_required", "message_too_large",
        "benchmark_busy", "benchmark_unavailable", "viewer_required", "viewer_changed",
        "modal_active", "no_session", "no_window", "not_ready", "operation_cancelled", "parent_only", "pause_unconfirmed",
        "process_limit", "profile_disabled", "profile_in_use", "queue_full", "rdp_input_failed", "recorder_disabled", "recovery_required", "session_changed", "stale_capture", "stale_element",
        "stop_unconfirmed", "uia_unavailable", "unknown_method", "unsupported_parameter", "window_changed",
        "element_not_found", "ambiguous_element", "element_search_incomplete", "pattern_not_supported",
        "element_disabled", "element_read_only", "password_element",
        "launch_unconfirmed",
        "computer_unavailable", "observation_required", "stale_observation", "operation_conflict", "receipt_unavailable",
        "attachment_expired", "precondition_failed", "probe_expired", "operation_not_active", "version_mismatch",
        "attachment_unavailable", "image_required", "input_expired", "outside_observation", "paused",
        "window_occluded", "window_set_failed", "worker_paused", "worker_stopped", "wrong_session"
    };

    internal static DiagnosticRecord Sanitize(DiagnosticRecord value) => value with
    {
        Schema = 1,
        Timestamp = value.Timestamp.ToUniversalTime(),
        Component = Components.Contains(value.Component) ? value.Component : "unknown",
        RequestId = Guid.TryParse(value.RequestId, out Guid id) ? id.ToString("N") : null,
        Method = Capabilities.HostMethods.Contains(value.Method) || Capabilities.WorkerMethods.Contains(value.Method) ||
            value.Method is "audioPlugin.status" or "audioPlugin.reset" or "audioPlugin.uninstall" or "diagnostic.check" or "diagnostic.repair" or "diagnostic.restore" or "system.inspect" or "diagnostic.export" or "session.wait" or "host.start" or "worker.bridge" or "computer.describe" ? value.Method : null,
        Stage = SafeStage(value.Stage),
        ElapsedMs = double.IsFinite(value.ElapsedMs) ? Math.Round(Math.Clamp(value.ElapsedMs, 0, 86400000), 3) : 0,
        ErrorCode = value.ErrorCode is null ? null : Errors.Contains(value.ErrorCode) ? value.ErrorCode : "operation_failed",
        EventName = value.EventName is not null && Events.Contains(value.EventName) ? value.EventName : null
    };

    public void Write(string stage, string? requestId = null, string? method = null, double elapsedMs = 0,
        string? errorCode = null, string? eventName = null)
    {
        // Logging must not change the success/failure or timing guarantees of desktop commands.
        try
        {
            if (!Components.Contains(component) || maxBytes < 1024) return;
            byte[] line = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Sanitize(new(1, DateTimeOffset.UtcNow,
                component, requestId, method, stage, elapsedMs, errorCode, eventName)), Protocol.Json) + "\n");
            string folder = directory ?? DefaultDirectory;
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            using Mutex gate = new(false, $@"Global\AlongDesk.Log.{identity.User!.Value}.{component}");
            bool held = false;
            try
            {
                try { held = gate.WaitOne(50); }
                catch (AbandonedMutexException) { held = true; }
                if (!held) return;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, component + ".jsonl");
                if (File.Exists(path) && new FileInfo(path).Length + line.Length > maxBytes)
                {
                    for (int i = Archives; i >= 1; i--)
                    {
                        string from = i == 1 ? path : path + "." + (i - 1);
                        if (File.Exists(from)) File.Move(from, path + "." + i, overwrite: true);
                    }
                }
                using FileStream file = new(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                file.Write(line);
            }
            finally { if (held) gate.ReleaseMutex(); }
        }
        catch (Exception) { /* Best effort: full disk, unavailable mutex, permissions or locked log. */ }
    }
}
