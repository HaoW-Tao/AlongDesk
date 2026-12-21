using System.Diagnostics;

namespace AlongDesk;

static class ConsoleAudio
{
    internal static async Task<AudioReport?> Measure(string phase,string[]? approved=null)
    {
        try
        {
            var start=new ProcessStartInfo(Path.Combine(Route.Root,"ConsoleAudio.exe")) {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, WorkingDirectory=Route.Root
            };
            start.ArgumentList.Add(approved==null?"check":"repair");
            foreach(var name in approved??[]) {
                start.ArgumentList.Add("--allow-dependent");
                start.ArgumentList.Add(name);
            }
            using var process=Process.Start(start)!;
            string json=(await process.StandardOutput.ReadToEndAsync()).Trim();
            await process.WaitForExitAsync();
            Route.Note("host.log",$"consoleAudio={phase} exit={process.ExitCode} {json}");
            return AudioReport.Parse(json);
        }
        catch(Exception e) {
            Route.Note("host.log",$"consoleAudio={phase} {e.Message}");
            return null;
        }
    }

    internal static async Task Inspect(Form owner,string phase,AudioRecovery? recovery=null,bool automatic=false)
    {
        const string title="主桌面声音";
        bool inViewer=recovery!=null && !automatic;
        if(inViewer && recovery!.Scheduled) {
            recovery.Cancel();
            Route.Note("host.log","consoleAudio=cancelled");
            return;
        }
        bool scheduled=automatic && recovery?.Scheduled==true;
        var report=await Measure(phase);
        var approved=automatic?recovery?.Take(report):null;
        if(automatic && !scheduled && report?.Silent!=true)return;
        if(report?.Silent==true && (inViewer || report.CanRepair))
        {
            if(approved==null) {
                string dependencies=report.Dependents.Length==0 ? "" :
                    "\n以下服务也会停止再启动，灯效可能重新亮起\n"+string.Join("、",report.Dependents)+"\n";
                string timing=inViewer ?
                    "Full 运行中重启通常无效。结束第二桌面后若仍失声，自动重启并复测吗？\n可在 F12 菜单取消。":
                    "现在重启并复测吗？";
                if(MessageBox.Show(owner,
                    $"{report.Details}\n\n重启 Windows Audio 会暂时中断整机播放和录音，部分程序需重新打开。{dependencies}\n{timing}",
                    title,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                if(inViewer) {
                    recovery!.Schedule(report);
                    Route.Note("host.log","consoleAudio=scheduledForSignOut");
                    return;
                }
                approved=report.Dependents;
            }
            report=await Measure("repair",approved);
        }
        if(scheduled && report?.Status=="output")return;
        string message=report==null?"无法读取检测结果，请检查运行目录的 host.log。" :
            (report.Restarted?"Windows Audio 已重启。\n":"")+report.Details;
        if(report?.Silent==true && report.HeadlessSessionId!=0)
            message+="\nFull 仍在运行，请结束第二桌面后再恢复。仅断开预览无法释放音频。";
        MessageBox.Show(owner,message,title,MessageBoxButtons.OK,
            report?.Status=="output"?MessageBoxIcon.Information:MessageBoxIcon.Warning);
    }
}
