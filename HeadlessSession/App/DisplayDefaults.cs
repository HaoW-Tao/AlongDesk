using Microsoft.Win32;

namespace AlongDesk;

// These three defaults apply during monitor initialization. Respect concurrent edits.
sealed class DisplayDefaults(int hz) : IDisposable
{
    const string Path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Terminal Server\HeadlessTerminal";
    readonly Dictionary<string,int> requested = new()
    {
        ["DefaultWidth"]=2560, ["DefaultHeight"]=1440, ["DefaultRefreshRate"]=hz
    };
    readonly Dictionary<string,int?> original = new();
    RegistryKey? key;
    bool created;

    public void Apply()
    {
        key = Registry.LocalMachine.OpenSubKey(Path, writable:true);
        created = key == null;
        key ??= Registry.LocalMachine.CreateSubKey(Path);
        foreach (var (name,value) in requested)
        {
            object? old = key.GetValue(name);
            if (old != null && key.GetValueKind(name) != RegistryValueKind.DWord)
                throw new InvalidDataException($"无法识别显示设置 {name}。");
            original[name] = (int?)old;
            key.SetValue(name,value,RegistryValueKind.DWord);
            if (!Equals(key.GetValue(name),value)) throw new IOException($"显示设置 {name} 回读失败。");
        }
        Route.Note("host.log",$"requested=2560x1440@{hz}");
    }

    public void Dispose()
    {
        if (key == null) return;
        List<Exception> errors = [];
        using (key)
        {
            foreach (var (name,old) in original)
            {
                try
                {
                    if (!Equals(key.GetValue(name), requested[name]))
                    {
                        Route.Note("host.log",$"external display change preserved {name}");
                        continue;
                    }
                    if (old.HasValue) key.SetValue(name,old.Value,RegistryValueKind.DWord);
                    else key.DeleteValue(name,false);
                    if (!Equals(key.GetValue(name),old)) throw new IOException($"未恢复显示设置 {name}。");
                }
                catch (Exception e) { errors.Add(e); }
            }
            created &= key.ValueCount==0 && key.SubKeyCount==0;
        }
        key = null;
        if (created) Registry.LocalMachine.DeleteSubKey(Path,false);
        if (errors.Count>0) throw new AggregateException("恢复显示设置失败。", errors);
        Route.Note("host.log","temporary display defaults released");
    }
}
