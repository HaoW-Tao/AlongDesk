using System.Text.Json;

namespace AlongDesk;

internal record AudioReport(string Status,float AppPeak,float OutputPeak,float Volume,
    bool Restarted,string Error,string[] Dependents,string[] RestoreFailed,int HeadlessSessionId=0)
{
    public bool Silent => Status=="silent" && !Restarted && RestoreFailed.Length==0;
    public bool CanRepair => Silent && HeadlessSessionId==0;
    public string Summary => Status switch
    {
        "output" when HeadlessSessionId!=0 => "默认设备有信号，也可能来自 Full。请在主桌面确认声音。",
        "output" => "默认播放设备有输出信号。",
        "silent" => "连续两次检测到测试音有信号，但默认播放设备没有有效输出。",
        "deferred" => "Full 仍在运行。未重启服务，请在结束第二桌面后复查。",
        "muted" => "音量为零或已静音，保留现有设置。",
        "approvalRequired" => "依赖服务发生变化，未执行重启。请重新检查。",
        "error" => $"操作失败（{Error}）。请检查设备和服务状态。",
        _ => "未能可靠判断输出，请检查默认设备是否切换或被独占。"
    };
    public string Details => $"{Summary}\n测试音峰值 {AppPeak:F6}　设备峰值 {OutputPeak:F6}" +
        (RestoreFailed.Length==0?"":"\n以下服务未能确认恢复，请在「服务」中核对\n"+string.Join("、",RestoreFailed));

    public static AudioReport Parse(string json) =>
        JsonSerializer.Deserialize<AudioReport>(json,JsonSerializerOptions.Web) ?? throw new InvalidDataException();
}

// Per-login consent, never persisted or reused for a different set of services.
internal sealed class AudioRecovery
{
    string[]? approved;
    public bool Scheduled => approved!=null;
    public void Schedule(AudioReport report)
    {
        if(report.Silent)approved=[..report.Dependents];
    }
    public void Cancel() => approved=null;
    public string[]? Take(AudioReport? report)
    {
        var services=approved;
        approved=null;
        return services!=null && report?.CanRepair==true && report.Dependents.All(services.Contains)
            ? services : null;
    }
}
