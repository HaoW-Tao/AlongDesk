using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal sealed record SessionInputMethod(string Id, string Name, ushort Language, bool Enabled, string Kind);
internal sealed record SessionInputMethodState(uint SessionId, string? ActiveId, SessionInputMethod[] Methods,
    string? SelectedId = null, string? ForegroundLayout = null, bool Locked = false);

// Selection stays in a child-session STA helper and can optionally lock the foreground
// keyboard layout or profile for automation without modifying main-desktop defaults.
internal sealed class SessionInputMethods : IDisposable
{
    private NamedPipeServerStream? _selection;
    private string? _selectedId;
    private bool _locked;
    private readonly SemaphoreSlim _selectionTurn = new(1);
    private const uint TextService = 1, KeyboardLayout = 2, Enabled = 2, SubstitutedByTextService = 4, ForSession = 0x20000000, KlfActivate = 0x00000001;
    const string PipePrefix = "AlongDesk-InputMethod-";
    static readonly Guid ManagerId = new("71c6e74c-0f28-11d8-a82a-00065b84435c");
    static readonly Guid ProfilesClass = new("33c53a50-f456-4884-b049-85fd643ecfed");
    static readonly Guid KeyboardCategory = new("34745c63-b2f0-4784-8b67-5e12c8701a31");
    [StructLayout(LayoutKind.Sequential)] struct Profile
    {
        public uint Type; public ushort Language; public Guid Clsid, Id, Category;
        public IntPtr Substitute; public uint Caps; public IntPtr Layout; public uint Flags;
        public readonly string Key => Type == KeyboardLayout
            ? $"layout:{unchecked((uint)Layout.ToInt64()):X8}"
            : $"{Language:X4}:{Clsid:D}:{Id:D}";
    }
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr value);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeServerSessionId(SafePipeHandle pipe, out uint session);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadKeyboardLayoutW(string pwszKLID, uint flags);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PostMessage(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);
    private const uint WmInputLangChangeRequest = 0x0050;
    [DllImport("imm32.dll")] [return: MarshalAs(UnmanagedType.Bool)] static extern bool ImmIsIME(IntPtr layout);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetActive(IntPtr self, in Guid category, out Profile profile);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Activate(IntPtr self, uint type, ushort language, in Guid clsid, in Guid profile, IntPtr layout, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumProfiles(IntPtr self, ushort language, out IntPtr iterator);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Next(IntPtr self, uint count, out Profile profile, out uint fetched);
    // Positions are from ITfInputProcessorProfileMgr / IEnumTfInputProcessorProfiles in SDK msctf.h.
    static T Method<T>(IntPtr value, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value), slot * IntPtr.Size));

    private static bool IsPlainLayout(Profile profile)
    {
        if (profile.Type != KeyboardLayout || profile.Layout == IntPtr.Zero ||
            (profile.Flags & SubstitutedByTextService) != 0) return false;
        // TSF can report an enabled US keyboard layout even when ImmIsIME(US) is true.
        // Legacy IMM layouts have an IME file registered under their layout identifier.
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\{unchecked((uint)profile.Layout.ToInt64()):X8}");
        return string.IsNullOrEmpty(key?.GetValue("Ime File") as string);
    }

    private static SessionInputMethodState ReadOrSet(string? id, bool force, out IntPtr activeLayout)
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(ProfilesClass, IntPtr.Zero, 1, ManagerId, out IntPtr manager));
        try
        {
            List<Profile> profiles = [];
            HashSet<IntPtr> enumeratedLayouts = [];
            Profile Active()
            {
                int hr = Method<GetActive>(manager, 10)(manager, KeyboardCategory, out Profile active);
                Marshal.ThrowExceptionForHR(hr);
                return hr == 0 ? active : default;
            }
            Profile current = Active();
            InputLanguage[] installed = InputLanguage.InstalledInputLanguages.Cast<InputLanguage>().ToArray();
            foreach (ushort language in installed.Select(l => (ushort)l.Handle.ToInt64())
                         .Append(current.Language).Append((ushort)0).Distinct())
            {
                Marshal.ThrowExceptionForHR(Method<EnumProfiles>(manager, 6)(manager, language, out IntPtr iterator));
                if (iterator == IntPtr.Zero) continue;
                try
                {
                    while (true)
                    {
                        int hr = Method<Next>(iterator, 4)(iterator, 1, out Profile p, out uint fetched);
                        Marshal.ThrowExceptionForHR(hr);
                        if (fetched == 0) break;
                        if (p.Type == KeyboardLayout) enumeratedLayouts.Add(p.Layout);
                        if ((p.Type == TextService && p.Category == KeyboardCategory ||
                             IsPlainLayout(p)) &&
                            p.Language != 0 && !profiles.Any(existing => existing.Key == p.Key))
                            profiles.Add(p);
                    }
                }
                finally { Marshal.Release(iterator); }
            }
            foreach (InputLanguage language in installed)
            {
                if (enumeratedLayouts.Contains(language.Handle) || ImmIsIME(language.Handle)) continue;
                Profile layout = new() { Type = KeyboardLayout, Language = (ushort)language.Handle.ToInt64(),
                    Layout = language.Handle, Flags = Enabled };
                if (!profiles.Any(p => p.Key == layout.Key)) profiles.Add(layout);
            }
            if (IsPlainLayout(current) &&
                !profiles.Any(p => p.Key == current.Key))
            {
                Profile activeProfile = current;
                activeProfile.Flags |= Enabled;
                profiles.Add(activeProfile);
            }
            if (id is not null && id.Equals("plain", StringComparison.OrdinalIgnoreCase) ||
                id is not null && id.Equals("plainLayout", StringComparison.OrdinalIgnoreCase))
            {
                Profile? plain = profiles
                    .Where(p => IsPlainLayout(p) && (p.Flags & Enabled) != 0)
                    .OrderByDescending(p => p.Language == 0x0409)
                    .Cast<Profile?>()
                    .FirstOrDefault();
                if (plain is null)
                {
                    IntPtr loaded = LoadKeyboardLayoutW("00000409", KlfActivate);
                    if (loaded == IntPtr.Zero)
                        throw new ApiException("input_method_unavailable", "Could not load US plain keyboard layout (00000409) in the child session.");
                    Profile usLayout = new() { Type = KeyboardLayout, Language = 0x0409, Layout = loaded, Flags = Enabled };
                    if (!profiles.Any(p => p.Key == usLayout.Key)) profiles.Add(usLayout);
                    id = usLayout.Key;
                }
                else id = plain.Value.Key;
            }
            if (id is not null)
            {
                Profile selected = profiles.FirstOrDefault(p => p.Key.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (selected.Type == 0 || (selected.Flags & Enabled) == 0)
                    throw new ApiException("input_method_unavailable", "Choose an enabled id returned by inputMethod.list.");
                if (force || current.Key != selected.Key)
                {
                    int hr = Method<Activate>(manager, 3)(manager, selected.Type, selected.Language,
                        selected.Clsid, selected.Id, selected.Type == KeyboardLayout ? selected.Layout : IntPtr.Zero, ForSession);
                    if (hr != 0) throw new ApiException("input_method_failed", $"The child session did not activate this input method (0x{hr:X8}).");
                    current = Active();
                }
            }
            string? activeId = current.Type is TextService or KeyboardLayout ? current.Key : null;
            if (id is not null && !string.Equals(id, activeId, StringComparison.OrdinalIgnoreCase))
                throw new ApiException("input_method_unconfirmed", "The requested input method is not active in the child helper.");
            activeLayout = current.Type == KeyboardLayout ? current.Layout : IntPtr.Zero;
            uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            string? foregroundLayout = foregroundThread == 0 ? null : $"{unchecked((uint)GetKeyboardLayout(foregroundThread).ToInt64()):X8}";
            return new((uint)Process.GetCurrentProcess().SessionId, activeId, profiles.Select(p =>
                new SessionInputMethod(p.Key, p.Type == KeyboardLayout
                    ? installed.FirstOrDefault(l => l.Handle == p.Layout)?.LayoutName ?? p.Key : Description(p),
                    p.Language, (p.Flags & Enabled) != 0, p.Type == KeyboardLayout ? "keyboardLayout" : "textService")).ToArray(),
                ForegroundLayout: foregroundLayout);
        }
        finally { Marshal.Release(manager); }
    }

    static string Description(Profile profile)
    {
        string path = $@"SOFTWARE\Microsoft\CTF\TIP\{{{profile.Clsid:D}}}\LanguageProfile\0x{profile.Language:x8}\{{{profile.Id:D}}}";
        using RegistryKey? user = Registry.CurrentUser.OpenSubKey(path);
        using RegistryKey? machine = Registry.LocalMachine.OpenSubKey(path);
        return user?.GetValue("Description") as string ?? machine?.GetValue("Description") as string ?? profile.Key;
    }

    public Task<SessionInputMethodState> QueryAsync(SessionTarget child, string? id, CancellationToken cancellation) =>
        QueryAsync(child, id, locked: id is not null, cancellation);

    public async Task<SessionInputMethodState> QueryAsync(SessionTarget child, string? id, bool locked, CancellationToken cancellation)
    {
        await _selectionTurn.WaitAsync(cancellation);
        try
        {
            if (id is not null && (id.Length == 0 || id.Equals("none", StringComparison.OrdinalIgnoreCase)))
            {
                _selection?.Dispose();
                _selection = null;
                _selectedId = null;
                _locked = false;
                SessionInputMethodState cleared = await QueryCoreAsync(child, null, keepHelper: false, cancellation);
                return cleared with { SelectedId = null, Locked = false };
            }
            return await QueryCoreAsync(child, id, keepHelper: id is not null && locked, cancellation);
        }
        finally { _selectionTurn.Release(); }
    }

    private async Task<SessionInputMethodState> QueryCoreAsync(SessionTarget child, string? id, bool keepHelper, CancellationToken cancellation)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        string name = PipePrefix + Guid.NewGuid().ToString("N");
        NamedPipeServerStream pipe = ProcessLaunchService.CreatePipe(name);
        bool retained = false;
        try
        {
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Host executable unavailable.");
            await Task.Run(() => ChildSessionProcessLauncher.Launch(child, executable,
                $"--input-method-helper {name} {child.Id}", AppContext.BaseDirectory, elevated: true), limit.Token);
            await pipe.WaitForConnectionAsync(limit.Token);
            if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint actual) || actual != child.Id)
                throw new ApiException("wrong_session", "Input-method helper connected from the wrong session.");
            child.Require();
            using StreamReader reader = new(pipe, Encoding.UTF8, false, 4096, true);
            using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { id, locked = keepHelper }).AsMemory(), limit.Token);
            JsonElement response = JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, limit.Token));
            if (!response.GetProperty("ok").GetBoolean())
                throw new ApiException(response.GetProperty("error").GetProperty("code").GetString()!, response.GetProperty("error").GetProperty("message").GetString()!);
            SessionInputMethodState result = response.GetProperty("result").Deserialize<SessionInputMethodState>(Protocol.Json)!;
            limit.Token.ThrowIfCancellationRequested();
            child.Require();
            if (id is not null)
            {
                _selection?.Dispose();
                if (keepHelper)
                {
                    _selection = pipe;
                    _selectedId = result.ActiveId;
                    _locked = true;
                    retained = true;
                }
                else
                {
                    _selection = null;
                    _selectedId = null;
                    _locked = false;
                }
            }
            return result with { SelectedId = _selectedId, Locked = _locked };
        }
        finally { if (!retained) pipe.Dispose(); }
    }

    public async Task<object?> PrepareKeyboardAsync(long foreground, bool refocused, CancellationToken cancellation)
    {
        await _selectionTurn.WaitAsync(cancellation);
        try
        {
            if (_selectedId is null || !_locked) return new { verification = "unselected", locked = false };
            NamedPipeServerStream pipe = _selection ??
                throw new ApiException("input_method_unconfirmed", "Select the child input method again.");
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(2));
            using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
            using StreamReader reader = new(pipe, Encoding.UTF8, false, 4096, true);
            ApiResponse response;
            try
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { foreground, refocused }).AsMemory(), limit.Token);
                response = JsonSerializer.Deserialize<ApiResponse>(await Protocol.ReadLineAsync(reader, limit.Token), Protocol.Json)!;
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException or JsonException)
            {
                pipe.Dispose();
                if (ReferenceEquals(_selection, pipe)) _selection = null;
                cancellation.ThrowIfCancellationRequested();
                throw new ApiException("input_method_unconfirmed", "Child input-method helper did not answer. Select the input method again.");
            }
            if (!response.Ok) throw new ApiException(response.Error!.Code, response.Error.Message);
            return response.Result;
        }
        finally { _selectionTurn.Release(); }
    }

    public void Dispose()
    {
        _selection?.Dispose();
        _selection = null;
        _selectedId = null;
        _locked = false;
    }

    public static void RunHelper(string name, uint expectedSession)
    {
        uint current = (uint)Process.GetCurrentProcess().SessionId;
        if (!name.StartsWith(PipePrefix, StringComparison.Ordinal) || current == 0 || current != expectedSession)
            throw new ApiException("wrong_session", "Input-method helper must run inside the current child session.");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
        using NamedPipeClientStream pipe = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.ConnectAsync(limit.Token).GetAwaiter().GetResult();
        // WTSGetChildSessionId describes this process's child, not its parent. The Host
        // validates the target before launch; here check that the server is outside it.
        if (!GetNamedPipeServerSessionId(pipe.SafePipeHandle, out uint server) || server == 0 || server == current)
            throw new ApiException("wrong_session", "Input-method helper requires a parent-session Host.");
        Application.OleRequired();
        using StreamReader reader = new(pipe, Encoding.UTF8, false, 4096, true);
        using StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        ApiResponse response;
        string? selectedId = null;
        bool locked = false;
        try
        {
            JsonElement p = JsonSerializer.Deserialize<JsonElement>(Protocol.ReadLineAsync(reader, limit.Token).GetAwaiter().GetResult());
            selectedId = p.GetProperty("id").GetString();
            locked = !p.TryGetProperty("locked", out JsonElement lockProp) || lockProp.ValueKind != JsonValueKind.False;
            SessionInputMethodState state = ReadOrSet(selectedId, true, out _);
            selectedId = state.ActiveId ?? selectedId;
            response = new("input-method", true, state, null);
        }
        catch (Exception error) { response = Protocol.Failure("input-method", error); }
        writer.WriteLine(JsonSerializer.Serialize(response, Protocol.Json));
        if (response.Ok && selectedId is not null && locked) MaintainSelection(reader, writer, selectedId);
    }

    private static void MaintainSelection(StreamReader reader, StreamWriter writer, string id)
    {
        IntPtr lastPrepared = IntPtr.Zero;
        string? lastLayout = null;
        SemaphoreSlim gate = new(1);
        using System.Windows.Forms.Timer pump = new() { Interval = 1 };
        using System.Windows.Forms.Timer guard = new() { Interval = 400 };
        guard.Tick += async (_, _) =>
        {
            if (!gate.Wait(0)) return;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || !IsWindowVisible(fg)) return;
                bool layout = id.StartsWith("layout:", StringComparison.OrdinalIgnoreCase);
                string currentFgLayout = ForegroundLayout(fg);
                if (!layout || !string.Equals(currentFgLayout, id[7..], StringComparison.OrdinalIgnoreCase))
                {
                    ReadOrSet(id, true, out IntPtr activeLayout);
                    if (layout && activeLayout != IntPtr.Zero) PostMessage(fg, WmInputLangChangeRequest, UIntPtr.Zero, activeLayout);
                }
            }
            catch { }
            finally { gate.Release(); }
        };
        pump.Tick += async (_, _) =>
        {
            pump.Stop();
            guard.Start();
            try
            {
                while (await reader.ReadLineAsync() is { } line)
                {
                    await gate.WaitAsync();
                    try
                    {
                        ApiResponse response;
                        try
                        {
                            JsonElement request = JsonSerializer.Deserialize<JsonElement>(line);
                            IntPtr expected = new(request.GetProperty("foreground").GetInt64());
                            if (expected == IntPtr.Zero || GetForegroundWindow() != expected)
                                throw new ApiException("focus_changed", "Child keyboard target lost focus.");
                            bool layout = id.StartsWith("layout:", StringComparison.OrdinalIgnoreCase);
                            string beforeLayout = ForegroundLayout(expected);
                            SessionInputMethodState state = ReadOrSet(id, lastPrepared != expected || lastLayout != beforeLayout ||
                                request.GetProperty("refocused").GetBoolean(), out IntPtr activeLayout);
                            string foregroundLayout = ForegroundLayout(expected);
                            if (layout && foregroundLayout != id[7..] && GetForegroundWindow() == expected &&
                                !PostMessage(expected, WmInputLangChangeRequest, UIntPtr.Zero, activeLayout))
                                throw new ApiException("input_method_unconfirmed", "Could not request the keyboard layout on the child target window.");
                            for (int attempt = 0; layout && foregroundLayout != id[7..] &&
                                 GetForegroundWindow() == expected && attempt < 10; attempt++)
                            {
                                await Task.Delay(20);
                                foregroundLayout = ForegroundLayout(expected);
                            }
                            if (GetForegroundWindow() != expected)
                                throw new ApiException("focus_changed", "Child keyboard target lost focus while preparing input.");
                            if (layout && !string.Equals(id[7..], foregroundLayout, StringComparison.OrdinalIgnoreCase))
                                throw new ApiException("input_method_unconfirmed", "The child target thread has not adopted the selected keyboard layout.");
                            lastPrepared = expected;
                            lastLayout = foregroundLayout;
                            response = new("prepare-keyboard", true, new { selectedId = state.ActiveId, foregroundLayout,
                                verification = layout ? "foreground_layout" : "child_helper_profile" }, null);
                        }
                        catch (Exception error) { response = Protocol.Failure("prepare-keyboard", error); }
                        await writer.WriteLineAsync(JsonSerializer.Serialize(response, Protocol.Json));
                    }
                    finally { gate.Release(); }
                }
            }
            catch (Exception error)
            {
                DiagnosticLog.Host.Write("input-method-maintenance", errorCode: Protocol.ErrorCode(error));
            }
            finally
            {
                guard.Stop();
                Application.ExitThread();
            }
        };
        // Create a message pump for TSF and pipe continuations without activating a window.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        pump.Start();
        Application.Run();
    }

    private static string ForegroundLayout(IntPtr window) =>
        $"{unchecked((uint)GetKeyboardLayout(GetWindowThreadProcessId(window, out _)).ToInt64()):X8}";
}
