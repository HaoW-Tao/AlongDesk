using System.Text.Json;

namespace AlongDesk;

// Only fixed identifiers and numbers may cross the report boundary.
internal sealed record ConnectionFailure(string Route, string Stage, string Code, int? ExitCode = null,
    int? Win32Error = null, int? HResult = null, int? SeatExitCode = null)
{
    internal static ConnectionFailure Full(int exit, int win32 = 0, string? stage = null, int? hr = null, int? seat = null)
    {
        // Preserve the Seat failure when a later identity/logoff check determines the final process exit.
        if (exit is >= 33 and <= 36 && seat is > 0)
            return Full(seat.Value, win32, stage, hr) with { ExitCode = exit, SeatExitCode = seat };
        var (where, code) = exit switch
        {
            30 => ("preflight", "full_create_export_missing"),
            31 => ("preflight", "full_stop_export_missing"),
            32 => ("sessionCreate", win32 switch
            {
                1315 => "auth_account_name_invalid", 1326 => "credential_rejected",
                1327 => "auth_account_restricted", _ => "full_create_failed"
            }),
            33 => ("sessionCreate", "full_identity_invalid"),
            34 => ("sessionIdentity", "full_identity_unconfirmed"),
            35 => ("cleanup", "full_cleanup_unverified"),
            36 => ("logoff", "full_logoff_timeout"),
            38 => ("sessionCreate", "full_console_changed"),
            39 => ("broker", "full_identity_exchange_failed"),
            40 => ("broker", "full_service_dispatch_failed"),
            41 => ("broker", "full_service_context_invalid"),
            43 => ("broker", "full_broker_log_failed"),
            44 => ("broker", "full_console_unverified"),
            46 => ("broker", "full_service_arguments_invalid"),
            60 when stage == "prepareLogin" => ("prepareLogin", "full_login_input_invalid"),
            60 => ("preflight", "full_console_required"),
            61 => ("prepareLogin", "full_login_prepare_failed"),
            62 => ("prepareLogin", "full_login_channel_failed"),
            63 => ("prepareLogin", "full_account_identity_failed"),
            66 => ("prepareLogin", "full_login_pack_failed"),
            69 => ("serviceCreate", "full_service_create_failed"),
            70 when stage == "preflight" => ("preflight", "full_payload_load_failed"),
            70 => ("staging", "full_run_untrusted"),
            71 => ("preflight", "full_payload_incompatible"),
            >= 91 and <= 96 => ("seatLaunch", exit switch
            {
                91 => "full_worker_descriptor_invalid", 92 => "full_seat_token_failed",
                93 => "full_seat_environment_failed", 94 => "full_seat_launch_failed",
                95 => "full_seat_process_failed", _ => "full_seat_identity_unverified"
            }),
            116 => ("serviceStart", "full_service_start_failed"),
            117 => ("serviceStatus", "full_service_status_failed"),
            118 => ("serviceStatus", "full_service_failed"),
            119 => ("cleanup", "full_service_cleanup_failed"),
            130 when stage == "comInitialize" => ("comInitialize", "full_com_initialize_failed"),
            130 when stage == "audioDescriptor" => ("audioDescriptor", "audio_descriptor_invalid"),
            130 when stage == "audioReceiver" => ("audioReceiver", "audio_receiver_failed"),
            130 => ("broker", "full_broker_initialize_failed"),
            131 => ("display", "full_display_unavailable"),
            132 => ("display", "full_display_context_invalid"),
            133 => ("display", "full_display_request_invalid"),
            142 => ("seatHandshake", "full_seat_peer_invalid"),
            143 => ("seat", "full_seat_protocol_invalid"),
            0 or -1 => ("seatHandshake", "full_handshake_failed"),
            _ => ("broker", "full_unknown_failure")
        };
        return new("full", where, code, exit, win32 == 0 ? null : win32, hr, seat);
    }

    internal ApiException Error(string apiCode, string language) => new(apiCode,
        ConnectionDiagnosis.Message(Code, language) + (ExitCode is int exit ? $" ({exit}, {Win32Error ?? 0})" : ""))
        { DiagnosticCode = Code, DiagnosticStage = Stage };
}

internal sealed record DiagnosticObservation(string Domain, string Id, bool? Passed);
internal sealed record DiagnosticIssue(string Domain, string Component, string Code, string Severity,
    string Confidence, string Title, string Cause, Remediation[] Remediations);
internal sealed record Remediation(string Id, string Kind, string Title, string[] Impact, string Scope,
    bool RequiresAdmin, bool RequiresHost, bool RequiresConfirmation, string Rollback,
    string? Method = null, object? Params = null, string? Verification = null,
    string? SettingsUri = null, string? BlockedReason = null)
{
    public bool Available => BlockedReason == null;
}

internal sealed partial record ConnectionReport
{
    public int DiagnosticVersion => 1;
    public string Route { get; init; } = "rdp";
    public string Language { get; init; } = "zh-CN";
    public bool RuntimeAvailable { get; init; }
    public bool? PasswordlessBackup { get; init; }
    public ConnectionFailure? ConnectionFailure { get; init; }
    public List<DiagnosticObservation> Observations { get; init; } = [];
    public List<DiagnosticIssue> Issues { get; init; } = [];
}

// Private inputs. Do not serialize the Host snapshot, account, setup output or recovery records.
internal sealed record DiagnosticFacts(string Route, string Language, string AudioMode, JsonElement Runtime,
    AccountSnapshot? Account, bool? SignInBackup, StartupSuppression.RecoveryState? Startup,
    FullInspection? Full, AudioPluginStatus? Audio)
{
    public bool Interactive { get; init; }
    public bool Online => Runtime.ValueKind == JsonValueKind.Object;
    public bool Current => Online && Runtime.Text("sessionRoute") == Route;
    public bool Active => Online && (Runtime.Field("childSessionId") != null || Runtime.Flag("connected") || Runtime.Flag("ready") ||
        Runtime.Flag("fullSessionActive") || Runtime.Text("state") is "connecting" or "initializing");
}
