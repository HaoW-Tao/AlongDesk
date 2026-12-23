namespace AlongDesk;

internal sealed record SessionIdentity(string Route, uint SessionId, long LogonTime, Guid Generation);
