using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;

namespace AlongDesk;

internal sealed record BrokerResult(bool Created, uint SessionId, long LogonTime, int Win32Error, bool SignedOut, int ExitCode)
{
    public string? Stage { get; init; }
    public int? HResult { get; init; }
    public int? SeatExitCode { get; init; }
    internal bool CredentialRejected => ExitCode == 32 && Win32Error == 1326;
    internal ConnectionFailure Failure => ConnectionFailure.Full(ExitCode, Win32Error, Stage, HResult, SeatExitCode);
    public bool Confirmed => Created && SignedOut && LogonTime > 0 && ExitCode is not (>= 33 and <= 36);
    internal bool AllowRecovery(bool requested) => requested && Confirmed;
    internal static BrokerResult Read(string root, int fallback)
    {
        try
        {
            return JsonSerializer.Deserialize<BrokerResult>(File.ReadAllText(Path.Combine(root, "broker.json")), Protocol.Json)
                ?? throw new InvalidDataException();
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return new(false, 0, 0, 0, false, fallback);
        }
    }
}

internal sealed record FullLogin(SessionIdentity Identity, FullDisplay Display);

internal delegate BrokerResult FullRun(string worker, HostSettings settings, string password,
    TaskCompletionSource<FullLogin> ready, ChannelReader<byte[]> queue, CancellationToken token);

internal sealed class FullSessionBackend(FullRun? runner = null, Func<SessionIdentity,bool>? validate = null) : ISessionBackend, IViewerInput
{
    public string Route => "full";
    public SessionIdentity? Current { get; private set; }
    public FullDisplay Display { get; private set; }
    public bool Connected { get; private set; }
    public bool Active => Completion is { IsCompleted: false } || Current != null;
    public Task<BrokerResult>? Completion { get; private set; }
    public string? AudioStatus { get; private set; }
    public ConnectionFailure? LastFailure { get; private set; }
    public string? AppliedAudioMode { get; private set; }
    public AudioRouterStatus? AudioRouter => activeSpeaker?.Snapshot;
    private string stage = "staging";
    private volatile DesktopSpeaker? activeSpeaker;
    public bool? AudioRebindRequired => activeSpeaker?.RebindRequired;
    private Channel<byte[]>? commands;
    private bool holding;
    internal event Action? ManualFailed;
    private int sequence, displaySequence;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<DisplayReply>> displays = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<SeatReceipt>> pendingReceipts = new();
    internal bool WorkerReleased { get; private set; } = true;


    internal static void ValidateAccount(AccountSnapshot account)
    {
        if (account.IsBlankPassword)
            throw new ApiException("full_password_required", UiText.Choose("Full 需要 Windows 登录密码。点击「切换到 RDP」。",
                "Full requires a Windows password. Select Switch to RDP."));
    }

    internal async Task ConnectAsync(string worker, HostSettings settings, string password, CancellationToken token)
    {
        if (Active) throw new ApiException("busy", "Full is already running.");
        AudioStatus = null;
        LastFailure = null;
        stage = "staging";
        var ready = new TaskCompletionSource<FullLogin>(TaskCreationOptions.RunContinuationsAsynchronously);
        commands = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        FullRun start = runner ?? Run;
        var reader = commands.Reader;
        Completion = Task.Run(() =>
        {
            var secret = password;
            password = "";
            try { return start(worker, settings, secret, ready, reader, token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                string code = stage switch
                {
                    "audioSetup" or "audioRouter" => DesktopAudioInstaller.Error(Protocol.ErrorCode(ex), stage).DiagnosticCode!,
                    "staging" => "full_staging_failed",
                    "display" => "full_display_defaults_failed",
                    _ => "full_handshake_failed"
                };
                LastFailure = new("full", stage, code, HResult: ex.HResult);
                throw LastFailure.Error(ex is ApiException api ? api.Code : "full_login_failed", UiText.Language);
            }
        });
        await Task.WhenAny(Completion, ready.Task);
        if (!ready.Task.IsCompletedSuccessfully || Completion.IsCompleted)
        {
            var result = await Completion;
            LastFailure = result.Failure;
            throw LastFailure.Error(result.CredentialRejected ? "credential_rejected" : "full_login_failed", UiText.Language);
        }
        Attach(await ready.Task);
        AppliedAudioMode = settings.FullAudioMode;
    }

    internal void Attach(FullLogin login)
    {
        if (Current != null && Current != login.Identity) throw new ApiException("session_changed", "Full login changed.");
        Current = login.Identity;
        Display = login.Display;
        Connected = true;
    }

    public bool Matches(SessionIdentity identity) => Current == identity && Completion is { IsCompleted: false } &&
        (validate?.Invoke(identity) ?? IsLive(identity));

    private static bool IsLive(SessionIdentity identity) =>
        identity.SessionId != FullTransport.WTSGetActiveConsoleSessionId() &&
        ChildSessionNative.LogonTime(identity.SessionId, true) == identity.LogonTime;

    internal void Reconnect()
    {
        if (Current == null || !Matches(Current)) throw new ApiException("session_changed", "Full login unavailable.");
        Connected = true;
    }

    // The display mutex must be released on its acquiring thread. Only this background
    // owner waits synchronously, never the WinForms dispatcher or a pipe request thread.
    private BrokerResult Run(string worker, HostSettings settings, string password, TaskCompletionSource<FullLogin> ready,
        ChannelReader<byte[]> queue, CancellationToken token)
    {
        using var run = new FullRunDirectory(worker, settings);
        string root = run.Root;
        using var pipe = PipeApiServer.CreateSameUserPipe(FullTransport.PipeName(root));
        stage = "prepareLogin";
        int code = FullNative.PrepareLogin(password, out var pending);
        password = "";
        if (code != 0) return new(false, 0, 0, 0, false, code) { Stage = stage };
        DesktopSpeaker? speaker = null;
        Task<int>? broker = null;
        int serviceError = 0;
        BrokerResult result = new(false, 0, 0, 0, false, 117);
        try
        {
            token.ThrowIfCancellationRequested();
            stage = "audioSetup";
            activeSpeaker = speaker = DesktopSpeaker.StartAsync(root, name =>
            {
                if (name == "full.audio_rebind_required") DiagnosticLog.Host.Write(name);
                if (name == "audioRouter") stage = name;
            }).GetAwaiter().GetResult();
            stage = "display";
            FullLogin login;
            using (var defaults = new DisplayDefaults(settings))
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(100));
                token.ThrowIfCancellationRequested();
                var handle = pending;
                stage = "seatHandshake";
                broker = Task.Factory.StartNew(() => FullNative.RunDesktop(handle, root, out serviceError),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                pending = 0;
                var handshake = AcceptAsync(pipe, root, settings, timeout.Token);
                if (Task.WhenAny(broker, handshake).GetAwaiter().GetResult() == broker) timeout.Cancel();
                login = handshake.GetAwaiter().GetResult();
                stage = "audioRouter";
                speaker?.Attach((int)login.Identity.SessionId);
                stage = "display";
            }
            token.ThrowIfCancellationRequested();
            stage = "seat";
            ready.SetResult(login);
            using var stop = new CancellationTokenSource();
            var read = ReadSeatAsync(pipe, speaker, stop.Token);
            var write = WriteAsync(pipe, queue, stop.Token);
            Task.WhenAny(read, write, broker).GetAwaiter().GetResult();
            ManualFailed?.Invoke();
            stop.Cancel();
            try { Task.WhenAll(read, write).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
        }
        catch (Exception ex) when (broker != null && ex is IOException or OperationCanceledException)
        {
            DiagnosticLog.Host.Write("full.handshake");
        }
        finally
        {
            if (pending != 0) FullNative.DiscardLogin(pending);
            pipe.Dispose();
            try
            {
                if (broker != null)
                {
                    int exit = broker.GetAwaiter().GetResult();
                    result = BrokerResult.Read(root, exit);
                    // A failed SCM query can race the protected final broker record. Keep the first
                    // recorded failure, but never rely on a mismatched result to authorize recovery.
                    if (result.ExitCode != exit)
                        result = result with { SignedOut = false, ExitCode = result.ExitCode > 0 ? result.ExitCode : exit };
                    if (serviceError != 0 && result.ExitCode == exit) result = result with { Win32Error = serviceError };
                }
            }
            finally
            {
                activeSpeaker = null;
                if (speaker != null) speaker.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            if (result.Created || result.ExitCode is >= 33 and <= 36)
                AudioStatus = ConsoleAudio.AfterExit(root, result, settings.FullRecoverAudioOnExit).GetAwaiter().GetResult();
        }
        return result;
    }

    internal static FullLogin VerifyDisplay(BrokerResult state, int id, long liveTime, int[] p)
    {
        if (!state.Created || state.SignedOut || state.SessionId != id || id <= 0 ||
            p.Length != 7 || p[0] != id || p[1] <= 0 || p[2] <= 0 || liveTime <= 0 || liveTime != state.LogonTime)
            throw new IOException("Invalid Full identity.");
        return new(new("full", (uint)id, liveTime, Guid.NewGuid()), new(p[1], p[2], p[3], p[4], p[5], p[6]));
    }

    private static async Task<FullLogin> AcceptAsync(NamedPipeServerStream pipe, string root, HostSettings settings, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token);
        if (!FullTransport.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid)) throw new IOException();
        using var peer = Process.GetProcessById(pid);
        int id = peer.SessionId;
        var state = BrokerResult.Read(root, -1);
        if (!state.Created || state.SessionId != id || id <= 0 || id == FullTransport.WTSGetActiveConsoleSessionId() ||
            File.ReadAllText(Path.Combine(root, "seat.id")) != $"{id} {pid}") throw new IOException("Invalid Full peer.");
        await pipe.WriteAsync(FullTransport.Packet(settings.DesktopWidth, settings.DesktopHeight, settings.FullRefreshHz), token);
        var p = await FullTransport.ReadAsync(pipe, 7, token);
        return VerifyDisplay(state, id, ChildSessionNative.LogonTime((uint)id, true), p);
    }

    internal async Task ReadSeatAsync(Stream pipe, DesktopSpeaker? speaker, CancellationToken token)
    {
        while (true)
        {
            var p = await FullTransport.ReadAsync(pipe, 3, token);
            if (p[0] == (int)SeatCommand.ManualFailed) { ManualFailed?.Invoke(); continue; }
            if (p[0] == (int)SeatCommand.DisplayResult)
            {
                var result = await FullTransport.BodyAsync<DisplayReply>(pipe, p[2], token);
                if (displays.TryGetValue(p[1], out var display)) display.TrySetResult(result);
                continue;
            }
            if (p[0] == (int)SeatCommand.Receipt)
            {
                var receipt = await FullTransport.BodyAsync<SeatReceipt>(pipe, p[2], token);
                if (receipt.Sequence != p[1]) throw new IOException("Wrong Seat receipt.");
                if (pendingReceipts.TryGetValue(receipt.Sequence, out var pending)) pending.TrySetResult(receipt);
                continue;
            }
            if (p[0] != (int)SeatCommand.Volume) throw new IOException("Invalid Seat command.");
            speaker?.FullVolume(BitConverter.Int32BitsToSingle(p[1]), p[2]);
        }
    }

    private static async Task WriteAsync(Stream pipe, ChannelReader<byte[]> queue, CancellationToken token)
    {
        await foreach (var packet in queue.ReadAllAsync(token)) await pipe.WriteAsync(packet, token);
    }

    internal async Task<FullDisplay> ResizeAsync(DisplayRequest request)
    {
        var login = Current ?? throw SessionCoordinator.Changed();
        if (!Matches(login)) throw SessionCoordinator.Changed();
        int id = ++displaySequence;
        var pending = new TaskCompletionSource<DisplayReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        displays[id] = pending;
        try
        {
            if (commands?.Writer.TryWrite(FullTransport.Frame(SeatCommand.Display, id, request)) != true)
                throw SessionCoordinator.Changed();
            var reply = await pending.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (login != Current) throw SessionCoordinator.Changed();
            if (reply.Error != 0 || reply.Mode.Width <= 0 || reply.Mode.Height <= 0)
                throw new ApiException("display_failed", $"Full display readback failed ({reply.Error}).");
            return Display = reply.Mode;
        }
        finally { displays.TryRemove(id, out _); }
    }

    internal void LaunchHelper(SessionIdentity login, SeatCommand kind, Guid ticket)
    {
        var writer = commands?.Writer;
        if (kind is not (SeatCommand.Preview or SeatCommand.Launch or SeatCommand.Benchmark or SeatCommand.Recording) || login != Current ||
            writer?.TryWrite(FullTransport.Frame(kind, 0, ticket)) != true)
            throw SessionCoordinator.Changed();
    }

    // Issued on the UI dispatcher in order. Only Seat can confirm which SendInput calls succeeded.
    internal async Task<SeatReceipt> SubmitAsync(SeatEvent[] batch)
    {
        var login = Current ?? throw SessionCoordinator.Changed();
        int id = ++sequence;
        var pending = new TaskCompletionSource<SeatReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingReceipts[id] = pending;
        WorkerReleased = false;
        try
        {
            if (commands?.Writer.TryWrite(FullTransport.Frame(SeatCommand.Batch, id, batch)) != true)
                throw SessionCoordinator.Changed();
            var receipt = await pending.Task.WaitAsync(TimeSpan.FromSeconds(2));
            if (login != Current) throw SessionCoordinator.Changed();
            if (receipt.Executed < 0 || receipt.Executed > batch.Length ||
                receipt.ErrorCode == null && receipt.Executed != batch.Length)
                throw new IOException("Invalid input receipt.");
            if (id == sequence) WorkerReleased = receipt.InputReleased;
            return receipt;
        }
        catch (TimeoutException) { throw new ApiException("input_release_unconfirmed", "No Full input receipt."); }
        finally { pendingReceipts.TryRemove(id, out _); }
    }

    internal async Task<object?> ForwardAsync(SeatEvent[] events) => (await SubmitAsync(events)).Result();

    internal async Task<bool> ReleaseWorkerAsync()
    {
        if (WorkerReleased) return true;
        try { return (await SubmitAsync([])).InputReleased; }
        catch (Exception e) when (e is IOException or ApiException) { return false; }
    }

    private void Send(SeatCommand op, int a = 0, int b = 0) => commands?.Writer.TryWrite(FullTransport.Packet((int)op, a, b));
    public void Key(int scan, bool extended, bool up, bool repeat)
    {
        holding = true;
        Send(SeatCommand.Key, scan, (extended ? 1 : 0) | (up ? 2 : 0));
    }
    public void MouseButton(int button, bool up)
    {
        holding = true;
        Send(SeatCommand.Button, FullTransport.Button(button, up));
    }
    public void Move(uint x, uint y) => Send(SeatCommand.Move, (int)x, (int)y);
    public void HorizontalWheel(int delta) => Send(SeatCommand.Wheel, delta, 1);
    public void Relative(int dx, int dy) => Send(SeatCommand.Relative, dx, dy);
    public void Wheel(int delta) => Send(SeatCommand.Wheel, delta);
    public bool ReleaseAll()
    {
        if (holding) Send(SeatCommand.Release);
        holding = false;
        return true;
    }
    public void Disconnect() { ReleaseAll(); Connected = false; }
    public async Task LogoffAsync(uint id)
    {
        var login = Current;
        if (login?.SessionId != id || Completion == null || !Matches(login)) throw new ApiException("session_changed", "Full login changed.");
        Disconnect();
        Send(SeatCommand.Stop);
        var result = await Completion;
        if (!result.Confirmed || result.SessionId != id || result.LogonTime != login.LogonTime) throw new ApiException("full_logoff_unconfirmed",
            UiText.Choose("未确认 Full 注销，请检查 Windows 会话。", "Full sign-out unconfirmed. Check Windows sessions.") + $" ({result.ExitCode})");
    }
    internal void Finish()
    {
        Disconnect();
        commands?.Writer.TryComplete();
        commands = null;
        Current = null;
        AppliedAudioMode = null;
        foreach (var pending in displays.Values) pending.TrySetException(SessionCoordinator.Changed());
        foreach (var pending in pendingReceipts.Values) pending.TrySetException(SessionCoordinator.Changed());
        WorkerReleased = true;
    }
}
