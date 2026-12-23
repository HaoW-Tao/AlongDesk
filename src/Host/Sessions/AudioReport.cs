using System.Text.Json;

namespace AlongDesk;

internal sealed record AudioReport(string Status, float AppPeak, float OutputPeak, float Volume,
    bool? Restarted, bool? ApprovalRequired, string[] Dependents, string? Endpoint, string? Error)
{
    public bool CanRepair => Status == "silent" && Restarted == false && ApprovalRequired == false && Error == null &&
        Dependents != null && !string.IsNullOrEmpty(Endpoint);

    public static AudioReport Parse(string json) =>
        JsonSerializer.Deserialize<AudioReport>(json, JsonSerializerOptions.Web) ?? throw new InvalidDataException();
}
