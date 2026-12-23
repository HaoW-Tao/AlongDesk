namespace AlongDesk;

internal static class StartupApproval
{
    public static bool Enabled(object? value) =>
        value is null || value is byte[] { Length:12 } bytes && BitConverter.ToUInt32(bytes)==2;

    public static bool Matches(object? value, byte[]? expected) =>
        expected is null ? value is null : value is byte[] bytes && bytes.SequenceEqual(expected);
}
