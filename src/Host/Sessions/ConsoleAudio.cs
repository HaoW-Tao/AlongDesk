using System.Diagnostics;

namespace AlongDesk;

static class ConsoleAudio
{
    internal static async Task<AudioReport?> Measure(string root,string[]? approved=null)
    {
        try
        {
            var start=new ProcessStartInfo(Path.Combine(root,"ConsoleAudio.exe")) {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, WorkingDirectory=root
            };
            start.ArgumentList.Add(approved==null?"check":"repair");
            foreach(var name in approved??[]) {
                start.ArgumentList.Add("--allow-dependent");
                start.ArgumentList.Add(name);
            }
            using var process=Process.Start(start)!;
            string json=(await process.StandardOutput.ReadToEndAsync()).Trim();
            await process.WaitForExitAsync();
            return AudioReport.Parse(json);
        }
        catch(Exception) {
            return null;
        }
    }


    internal static async Task<string> AfterExit(string root, BrokerResult result, bool recover)
    {
        var report = await Measure(root);
        if (result.AllowRecovery(recover) && report?.CanRepair == true)
            report = await Measure(root, report.Dependents);
        return report?.Status ?? "unknown";
    }
}
