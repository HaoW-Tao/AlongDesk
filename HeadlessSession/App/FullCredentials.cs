using System.Security.Cryptography;
using System.Text;

namespace AlongDesk;

// The caller supplies the trusted private directory, never a password on the command line.
// A pending save holds ciphertext only. Commit after the broker's seat has authenticated.
internal sealed class FullCredentials(string folder, string sid)
{
    readonly string path = Path.Combine(folder, sid + ".dat");
    readonly byte[] entropy = Encoding.UTF8.GetBytes("AlongDeskLab.HeadlessSession.v1:" + sid);
    public bool Exists => File.Exists(path);
    public bool Rejected => File.Exists(path + ".rejected");
    public bool Available => Exists && !Rejected;

    public string Load()
    {
        if (!Available) throw new InvalidOperationException("请重新输入当前账户的 Windows 密码。");
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
        try
        {
            if (plain.Length == 0 || (plain.Length & 1) != 0) throw new InvalidDataException();
            return Encoding.Unicode.GetString(plain);
        }
        finally { Array.Clear(plain); }
    }

    public byte[]? Stage(string typed, bool remember)
    {
        if (!remember || typed.Length == 0) return null;
        byte[] plain = Encoding.Unicode.GetBytes(typed);
        try { return ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser); }
        finally { Array.Clear(plain); }
    }

    public void Commit(byte[]? pending)
    {
        if (pending is null) return;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, pending);
            File.Move(temp, path, overwrite:true);
            File.Delete(path + ".rejected");
        }
        finally { File.Delete(temp); }
    }

    public void RejectIfNeeded(bool usedSaved, int result, string? windowsError)
    {
        // A capture, permission, or driver failure says nothing about the saved password.
        if (usedSaved && result == 32 && windowsError is "1326" or "1315")
            File.WriteAllText(path + ".rejected", "");
    }

    public void Clear()
    {
        File.Delete(path);
        File.Delete(path + ".rejected");
    }
}
