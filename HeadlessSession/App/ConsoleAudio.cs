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

    internal static async Task Inspect(Form owner,string phase,bool automatic=false)
    {
        const string title="主桌面声音";
        var report=await Measure(phase);
        if(automatic && report?.CanRepair!=true)return;
        if(report?.CanRepair==true)
        {
            string dependencies=report.Dependents.Length==0 ? "" :
                "\n以下服务也会停止再启动，灯效可能重新亮起\n"+string.Join("、",report.Dependents)+"\n";
            if(MessageBox.Show(owner,
                $"{report.Details}\n\n重启 Windows Audio 会暂时中断整机播放和录音，部分程序需重新打开。{dependencies}\n"+
                "Full 运行期间问题可能再次出现。现在重启并复测吗？",title,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            report=await Measure("repair",report.Dependents);
        }
        string message=report==null?"无法读取检测结果，请检查运行目录的 host.log。" :
            (report.Restarted?"Windows Audio 已重启。\n":"")+report.Details;
        MessageBox.Show(owner,message,title,MessageBoxButtons.OK,
            report?.Status=="output"?MessageBoxIcon.Information:MessageBoxIcon.Warning);
    }
}
