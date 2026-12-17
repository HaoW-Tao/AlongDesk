using System.Text;

namespace AlongDesk;

internal static class CommandLine
{
    // Windows CommandLineToArgvW / C runtime quoting, including trailing backslashes.
    public static string Quote(string value)
    {
        if (value.IndexOf('\0') >= 0) throw new ArgumentException("参数不能包含空字符。");
        StringBuilder result = new("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            result.Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
}
