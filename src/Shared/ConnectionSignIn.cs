using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Security.Principal;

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

internal static partial class SessionAuth
{
    private const string LsaKeyPath = @"SYSTEM\CurrentControlSet\Control\Lsa";
    private const string LimitBlankValueName = "LimitBlankPasswordUse";
    internal const string PasswordlessKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\PasswordLess\Device";
    internal const string PasswordlessValueName = "DevicePasswordLessBuildVersion";

    public static string CredentialFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlongDesk", "session-credential.dat");

    public static AccountSnapshot InspectSignInPolicy()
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

        int? passwordless = ReadLocalMachineDword(PasswordlessKeyPath, PasswordlessValueName);
        int limitBlank = ReadLocalMachineDword(LsaKeyPath, LimitBlankValueName) ?? 1;
        return new(fullName, domain, localUser, sid, isInternet, internetProvider, internetPrincipal,
            false, passwordless, limitBlank, File.Exists(CredentialFilePath));
    }

    private static int? ReadLocalMachineDword(string subKeyPath, string valueName)
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
        return key?.GetValue(valueName) as int?;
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
}
