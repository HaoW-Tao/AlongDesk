using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace AlongDesk;

internal sealed record AccountSnapshot(
    string WindowsUserName,
    string Domain,
    string LocalUserName,
    string UserSid,
    bool IsInternetIdentity,
    string? InternetProvider,
    string? InternetPrincipal,
    bool IsBlankPassword,
    int? PasswordlessBuildVersion,
    int LimitBlankPasswordUse,
    bool HasSavedCredential)
{
    public string AccountKind => IsInternetIdentity
        ? "microsoft"
        : (!string.IsNullOrEmpty(Domain) && !Domain.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? "domain"
            : "local");

    public object ToPublicStatus() => new
    {
        accountKind = AccountKind,
        blankPassword = IsBlankPassword,
        savedCredential = HasSavedCredential,
        passwordlessRestricted = IsInternetIdentity && PasswordlessBuildVersion == 2
    };
}

internal sealed record PromptedCredential(string Password, bool Remember);

internal static class SessionAuth
{
    private const string LsaKeyPath = @"SYSTEM\CurrentControlSet\Control\Lsa";
    private const string LimitBlankValueName = "LimitBlankPasswordUse";
    private const string PasswordlessKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device";
    private const string PasswordlessValueName = "DevicePasswordLessBuildVersion";
    private const int Logon32LogonInteractive = 2;
    private const int Logon32ProviderDefault = 0;
    private const int ErrorLogonFailure = 1326;
    private const int ErrorAccountRestriction = 1327;

    public static string CredentialFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlongDesk", "session-credential.dat");

    public static string BlankGuardFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlongDesk", "blank-password-guard.json");

    private sealed record StoredCredential(string Sid, string UserName, string Password);
    private sealed record BlankGuardRecord(int OriginalValue);

    public static AccountSnapshot InspectCurrentAccount(string? credentialPath = null)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string fullName = identity.Name;
        string sid = identity.User?.Value ?? "";
        int slash = fullName.IndexOf('\\');
        string domain = slash >= 0 ? fullName[..slash] : "";
        string localUser = slash >= 0 ? fullName[(slash + 1)..] : fullName;

        bool isInternet = false;
        string? internetProvider = null;
        string? internetPrincipal = null;
        if (!string.IsNullOrWhiteSpace(localUser) &&
            (string.IsNullOrEmpty(domain) || domain.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)))
        {
            if (NetUserGetInfo(null, localUser, 24, out IntPtr buffer) == 0 && buffer != IntPtr.Zero)
            {
                try
                {
                    UserInfo24 info = Marshal.PtrToStructure<UserInfo24>(buffer);
                    isInternet = info.InternetIdentity;
                    internetProvider = string.IsNullOrWhiteSpace(info.InternetProviderName) ? null : info.InternetProviderName;
                    internetPrincipal = string.IsNullOrWhiteSpace(info.InternetPrincipalName) ? null : info.InternetPrincipalName;
                }
                finally
                {
                    NetApiBufferFree(buffer);
                }
            }
        }

        bool isBlank = false;
        if (!isInternet && !string.IsNullOrWhiteSpace(localUser) &&
            (string.IsNullOrEmpty(domain) || domain.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)))
        {
            isBlank = IsLocalBlankPassword(localUser);
        }

        int? passwordless = ReadLocalMachineDword(PasswordlessKeyPath, PasswordlessValueName);
        int limitBlank = ReadLocalMachineDword(LsaKeyPath, LimitBlankValueName) ?? 1;

        var preliminary = new AccountSnapshot(fullName, domain, localUser, sid, isInternet,
            internetProvider, internetPrincipal, isBlank, passwordless, limitBlank, HasSavedCredential: false);
        bool hasSaved = !isBlank && TryLoadPassword(preliminary, out _, credentialPath);
        return preliminary with { HasSavedCredential = hasSaved };
    }

    public static bool HasSavedPassword(string? credentialPath = null)
    {
        AccountSnapshot snapshot = InspectCurrentAccount(credentialPath);
        return snapshot.HasSavedCredential;
    }

    public static void SavePassword(string userSid, string userName, string password, string? credentialPath = null)
    {
        if (string.IsNullOrWhiteSpace(userSid)) throw new ArgumentException("User SID is required.");
        string path = credentialPath ?? CredentialFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        StoredCredential record = new(userSid, userName, password);
        byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record, Protocol.Json));
        byte[] cipher = ProtectedData.Protect(plain, GetEntropy(userSid), DataProtectionScope.CurrentUser);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, cipher);
        File.Move(temp, path, overwrite: true);
    }

    public static bool TryLoadPassword(AccountSnapshot account, out string password, string? credentialPath = null, bool verifyAgainstOs = true)
    {
        password = "";
        string path = credentialPath ?? CredentialFilePath;
        if (!File.Exists(path) || string.IsNullOrWhiteSpace(account.UserSid)) return false;
        try
        {
            byte[] cipher = File.ReadAllBytes(path);
            byte[] plain = ProtectedData.Unprotect(cipher, GetEntropy(account.UserSid), DataProtectionScope.CurrentUser);
            StoredCredential? record = JsonSerializer.Deserialize<StoredCredential>(Encoding.UTF8.GetString(plain), Protocol.Json);
            if (record is null || record.Sid != account.UserSid || string.IsNullOrEmpty(record.Password))
            {
                ClearSavedPassword(path);
                return false;
            }
            if (verifyAgainstOs && IsAccountPasswordDefinitelyWrong(account, record.Password))
            {
                ClearSavedPassword(path);
                return false;
            }
            password = record.Password;
            return true;
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or JsonException)
        {
            ClearSavedPassword(path);
            return false;
        }
    }

    public static bool ClearSavedPassword(string? credentialPath = null)
    {
        string path = credentialPath ?? CredentialFilePath;
        if (!File.Exists(path)) return false;
        try { File.Delete(path); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    public static bool EnsurePasswordSignInAllowed(AccountSnapshot account)
    {
        if (!account.IsInternetIdentity) return false;
        int? current = ReadLocalMachineDword(PasswordlessKeyPath, PasswordlessValueName);
        if (current != 2) return false;
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(PasswordlessKeyPath, writable: true);
        if (key is null) return false;
        key.SetValue(PasswordlessValueName, 0, RegistryValueKind.DWord);
        return true;
    }

    public static IDisposable? AcquireBlankPasswordGuard(string? guardFilePath = null)
    {
        string path = guardFilePath ?? BlankGuardFilePath;
        int current = ReadLocalMachineDword(LsaKeyPath, LimitBlankValueName) ?? 1;
        if (current == 0 && !File.Exists(path)) return null;

        int original = current;
        if (File.Exists(path))
        {
            try
            {
                BlankGuardRecord? existing = JsonSerializer.Deserialize<BlankGuardRecord>(File.ReadAllText(path), Protocol.Json);
                if (existing is not null) original = existing.OriginalValue;
            }
            catch { original = 1; }
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new BlankGuardRecord(original), Protocol.Json));
            File.Move(temp, path, overwrite: true);
        }

        if (current != 0)
        {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(LsaKeyPath, writable: true)
                ?? throw new InvalidOperationException("Cannot open LSA policy registry key.");
            key.SetValue(LimitBlankValueName, 0, RegistryValueKind.DWord);
        }
        return new BlankPasswordLease(path, original);
    }

    public static void RecoverBlankPasswordGuard(string? guardFilePath = null)
    {
        string path = guardFilePath ?? BlankGuardFilePath;
        if (!File.Exists(path)) return;
        int original = 1;
        try
        {
            BlankGuardRecord? existing = JsonSerializer.Deserialize<BlankGuardRecord>(File.ReadAllText(path), Protocol.Json);
            if (existing is not null) original = existing.OriginalValue;
        }
        catch { /* Restore safe default 1 on malformed recovery record. */ }
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(LsaKeyPath, writable: true);
            key?.SetValue(LimitBlankValueName, original, RegistryValueKind.DWord);
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public static PromptedCredential? PromptPassword(IWin32Window? owner, AccountSnapshot account)
    {
        using Form dialog = new()
        {
            Text = UiText.Choose("连接子桌面 — 验证登录密码", "Connect child desktop — Sign-in password"),
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = owner is null,
            TopMost = true,
            AutoScaleDimensions = new SizeF(96, 96),
            AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(500, 255)
        };

        string accountDisplay = account.IsInternetIdentity && !string.IsNullOrWhiteSpace(account.InternetPrincipal)
            ? $"{account.InternetPrincipal} ({account.WindowsUserName})"
            : account.WindowsUserName;

        string guidance = account.IsInternetIdentity
            ? UiText.Choose(
                $"当前账户：{accountDisplay}\n请输入该 Microsoft 账户的登录密码（不是开机 PIN 码）。\n已自动开启密码兼容，不影响平时继续用 PIN 解锁电脑。",
                $"Account: {accountDisplay}\nEnter your Microsoft account password (not your Windows Hello PIN).\nDaily PIN sign-in on your main desktop is unaffected.")
            : UiText.Choose(
                $"当前账户：{accountDisplay}\n请输入该 Windows 账户的登录密码以启动子桌面。",
                $"Account: {accountDisplay}\nEnter this Windows account's password to start the child desktop.");

        Label info = new()
        {
            Left = 16,
            Top = 14,
            Width = 468,
            Height = 68,
            Text = guidance
        };

        TextBox passwordBox = new()
        {
            Left = 16,
            Top = 88,
            Width = 376,
            UseSystemPasswordChar = true,
            PlaceholderText = account.IsInternetIdentity
                ? UiText.Choose("输入 Microsoft 账户登录密码", "Microsoft account password")
                : UiText.Choose("输入 Windows 登录密码", "Windows account password")
        };

        CheckBox showPassword = new()
        {
            Left = 402,
            Top = 90,
            AutoSize = true,
            Text = UiText.Choose("显示", "Show")
        };
        showPassword.CheckedChanged += (_, _) => passwordBox.UseSystemPasswordChar = !showPassword.Checked;

        CheckBox remember = new()
        {
            Left = 16,
            Top = 124,
            AutoSize = true,
            Checked = true,
            Text = UiText.Choose("在此电脑记住密码（本机加密保存，下次直接秒进）", "Remember on this PC (encrypted locally for instant sign-in)")
        };

        Label validation = new()
        {
            Left = 16,
            Top = 154,
            Width = 468,
            Height = 40,
            ForeColor = Color.Firebrick,
            Text = ""
        };

        Button connect = new()
        {
            Text = UiText.Choose("连接", "Connect"),
            Left = 304,
            Top = 205,
            Width = 88,
            Height = 32
        };

        Button cancel = new()
        {
            Text = UiText.Choose("取消", "Cancel"),
            Left = 400,
            Top = 205,
            Width = 84,
            Height = 32,
            DialogResult = DialogResult.Cancel
        };

        connect.Click += (_, _) =>
        {
            string typed = passwordBox.Text;
            if (string.IsNullOrEmpty(typed))
            {
                validation.Text = UiText.Choose("请输入账户密码。", "Please enter your account password.");
                passwordBox.Focus();
                return;
            }
            if (account.IsInternetIdentity && typed.Length is >= 4 and <= 6 && typed.All(char.IsAsciiDigit))
            {
                validation.Text = UiText.Choose("这看起来是纯数字开机 PIN 码。请输入 Microsoft 账户（邮箱）的完整登录密码。",
                    "This looks like a numeric Windows Hello PIN. Enter your full Microsoft account password instead.");
                passwordBox.SelectAll();
                passwordBox.Focus();
                return;
            }
            if (IsAccountPasswordDefinitelyWrong(account, typed))
            {
                validation.Text = account.IsInternetIdentity
                    ? UiText.Choose("密码不正确，请核对 Microsoft 账户（邮箱）的登录密码（不是开机 PIN 码）。",
                        "Incorrect password. Verify your Microsoft account password (not your sign-in PIN).")
                    : UiText.Choose("密码不正确，请核对当前 Windows 本地账户密码（不是开机 PIN 码）。",
                        "Incorrect password. Verify your local Windows account password (not your sign-in PIN).");
                passwordBox.SelectAll();
                passwordBox.Focus();
                return;
            }
            dialog.DialogResult = DialogResult.OK;
        };

        dialog.Controls.AddRange([info, passwordBox, showPassword, remember, validation, connect, cancel]);
        dialog.AcceptButton = connect;
        dialog.CancelButton = cancel;
        dialog.Shown += (_, _) => passwordBox.Focus();

        DialogResult result = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return result == DialogResult.OK ? new PromptedCredential(passwordBox.Text, remember.Checked) : null;
    }

    private static bool IsLocalBlankPassword(string localUserName)
    {
        if (LogonUserW(localUserName, ".", "", Logon32LogonInteractive, Logon32ProviderDefault, out IntPtr token))
        {
            if (token != IntPtr.Zero) CloseHandle(token);
            return true;
        }
        return Marshal.GetLastWin32Error() == ErrorAccountRestriction;
    }

    public static bool IsAccountPasswordDefinitelyWrong(AccountSnapshot account, string password)
    {
        if (string.IsNullOrEmpty(password)) return false;
        if (account.AccountKind == "domain") return false;

        if (!string.IsNullOrWhiteSpace(account.LocalUserName))
        {
            if (LogonUserW(account.LocalUserName, ".", password, Logon32LogonInteractive, Logon32ProviderDefault, out IntPtr localToken))
            {
                if (localToken != IntPtr.Zero) CloseHandle(localToken);
                return false;
            }
            int localErr = Marshal.GetLastWin32Error();
            if (!account.IsInternetIdentity)
                return localErr == ErrorLogonFailure;
        }

        if (account.IsInternetIdentity && !string.IsNullOrWhiteSpace(account.InternetPrincipal))
        {
            string provider = string.IsNullOrWhiteSpace(account.InternetProvider) ? "MicrosoftAccount" : account.InternetProvider;
            if (LogonUserW(account.InternetPrincipal, provider, password, Logon32LogonInteractive, Logon32ProviderDefault, out IntPtr msaToken))
            {
                if (msaToken != IntPtr.Zero) CloseHandle(msaToken);
                return false;
            }
            int msaErr = Marshal.GetLastWin32Error();
            return msaErr == ErrorLogonFailure;
        }

        return false;
    }

    private static int? ReadLocalMachineDword(string subKeyPath, string valueName)
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
        object? val = key?.GetValue(valueName);
        return val is int d ? d : val is not null ? Convert.ToInt32(val) : null;
    }

    private static byte[] GetEntropy(string userSid) =>
        Encoding.UTF8.GetBytes("AlongDesk.SessionAuth.v1:" + userSid);

    private sealed class BlankPasswordLease(string guardPath, int originalValue) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(LsaKeyPath, writable: true);
                key?.SetValue(LimitBlankValueName, originalValue, RegistryValueKind.DWord);
                if (File.Exists(guardPath)) File.Delete(guardPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo24
    {
        [MarshalAs(UnmanagedType.Bool)] public bool InternetIdentity;
        public uint Flags;
        public string? InternetProviderName;
        public string? InternetPrincipalName;
        public IntPtr UserSid;
    }

    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserGetInfo(string? serverName, string userName, int level, out IntPtr bufPtr);

    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUserW(string userName, string domain, string password,
        int logonType, int logonProvider, out IntPtr token);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
