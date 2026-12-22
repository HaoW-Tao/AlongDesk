using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AlongDesk;

static class Program
{
    [DllImport("FullHost.dll")] internal static extern int CheckFullSupport();
    [DllImport("FullHost.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    internal static extern int PrepareLogin(string password, out nint pending);
    [DllImport("FullHost.dll")] internal static extern int DiscardLogin(nint pending);
    [DllImport("FullHost.dll")] internal static extern int RunDesktop(nint pending);

    internal const string Alternative =
        "可改用 AlongDesk 的 RDP 子会话。打开 AlongDesk.exe，选择「连接桌面」。";
    internal static string Explain(int result)
    {
        string message = result switch
        {
            30 => "系统缺少 EXPERIMENTAL_WTSCreateHeadlessSession。",
            31 => "系统缺少 EXPERIMENTAL_WTSStopHeadlessSession，无法安全结束 Full 会话。",
            32 => CreateFailure(),
            33 or 34 or 35 or 36 => "无法确认 Full 会话已安全结束，请先核对 broker.log 和原会话状态。",
            38 or 39 or 60 => "需要从活动控制台以当前登录的同一账户连接。",
            69 or 116 => "无法创建或启动临时 Full 会话服务，请检查管理员权限和已有连接。",
            117 or 118 or 119 => "无法确认临时服务的退出或清理结果，请核对运行目录。",
            130 => "音频插件未能接通主桌面，未创建第二桌面。请检查默认播放设备和音频增强设置，或使用 -NativeMainAudio。",
            131 => "第二会话的输入桌面或 2560 × 1440 显示模式未就绪。",
            142 => "会话身份校验未通过。",
            146 => "主窗口与会话内进程的通道意外关闭。",
            _ => "Full 会话启动或运行失败。"
        };
        return $"{message}\n返回码 {result}。{Alternative}";
    }

    internal static string? BrokerRecord(string prefix)
    {
        string path=Path.Combine(Route.Root,"broker.log");
        try { return File.ReadLines(path).FirstOrDefault(line=>line.StartsWith(prefix,StringComparison.Ordinal)); }
        catch(IOException) { return null; }
        catch(UnauthorizedAccessException) { return null; }
    }

    internal static string? WindowsError() =>
        BrokerRecord("create=")?.Split(' ').FirstOrDefault(s=>s.StartsWith("error="))?[6..];

    static string CreateFailure()
    {
        var code=WindowsError();
        return code switch
        {
            "1326" or "1315" => $"Windows 拒绝登录（{code}）。请核对账户密码，程序不会自动重试。",
            "50" or "87" or "120" or "127" => $"系统未接受 Full 请求（{code}）。实验接口或参数可能不兼容。",
            "5" => "系统拒绝了 Full 会话请求（5）。",
            _ => $"Windows 未能创建 Full 会话（{code ?? "详情见 broker.log"}）。"
        };
    }

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!Route.Run.StartsWith("Full-") || !Guid.TryParseExact(Route.Run[5..], "N", out _) ||
            new DirectoryInfo(Route.Root).Parent?.Name != "Runs") return 122;
        // Exercise the staged apphost, private runtime and native exports without opening a session.
        if (args is ["--check-support"]) return CheckFullSupport();
        if (args is ["--seat", var sid] && int.TryParse(sid, out int id)) return Route.Seat(id);
        var options=LaunchOptions.Parse(args);
        if(options==null)return 125;
        try
        {
            int support = CheckFullSupport();
            using var single = new Mutex(true, @"Global\AlongDeskLab-Full-Owner", out bool acquired);
            if (!acquired) throw new InvalidOperationException("已有 Full 管理窗口，请从该窗口或托盘显示、重连或结束。");
            using var user=WindowsIdentity.GetCurrent();
            var root=new DirectoryInfo(Route.Root).Parent!.Parent!.FullName;
            var credentials=new FullCredentials(Path.Combine(root,"Private"),user.User!.Value);
            using var form = new ConnectForm(options,credentials,support);
            Application.Run(form);
            return form.Result;
        }
        catch (Exception e)
        {
            Error(e.Message.Contains(Alternative) ? e.Message : $"{e.Message}\n{Alternative}");
            return 126;
        }
    }

    internal static void Error(string text)
    {
        Route.Note("host.log",text);
        File.WriteAllText(Path.Combine(Route.Root,"reported"),"1");
        MessageBox.Show($"{text}\n\n记录目录\n{Route.Root}", "AlongDesk · Full", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}

sealed class ConnectForm : Form
{
    readonly LaunchOptions options;
    readonly FullCredentials credentials;
    readonly CheckBox remember=new() { Text="记住密码（本机加密）", AutoSize=true };
    readonly Button clear=new() { Text="清除已存密码" };
    public static readonly string[] Choices = ["自动（优先 DXGI）", "只用 DXGI", "只用 WGC"];
    readonly ComboBox capture = new() { DropDownStyle=ComboBoxStyle.DropDownList };
    readonly ComboBox rate = new() { DropDownStyle=ComboBoxStyle.DropDownList };
    readonly CheckBox viewOnly = new() { Text="仅查看", AutoSize=true };
    readonly CheckBox suppress = new() { Text="登录时跳过常规自启动项", Checked=true, AutoSize=true };
    readonly CheckBox audio = new() { Text="注销后检查主桌面声音，仍失声时自动重启 Windows Audio", AutoSize=true };
    readonly TextBox password = new() { UseSystemPasswordChar=true, PlaceholderText="当前 Windows 账户密码（非 PIN）" };
    readonly Button connect = new() { Text="连接桌面" };
    readonly Label status = new() { ForeColor=Color.Firebrick };
    bool busy;
    internal int Result { get; private set; }

    public ConnectForm(LaunchOptions options, FullCredentials credentials, int support)
    {
        this.options=options;
        this.credentials=credentials;
        var mode=options.Capture;
        int hz=options.Hz;
        Text = options.TestMode ? "AlongDesk · Full 只读测试" : "AlongDesk · Full 第二桌面";
        Font = new Font("Microsoft YaHei UI",10);
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(556,510);
        void Place(Control item,int x,int y,int width,int height=32)
        {
            item.SetBounds(x,y,width,height);
            Controls.Add(item);
        }
        using var user = WindowsIdentity.GetCurrent();
        Place(new Label { Text=$"以 {user.Name} 登录独立会话", AutoEllipsis=true },24,20,510);
        Place(password,24,54,506);
        Place(remember,24,91,290);
        Place(clear,370,88,160,34);
        clear.Click+=(_,_)=>{
            try { credentials.Clear(); UpdateCredentialControls(); password.Focus(); }
            catch(Exception e){ MessageBox.Show(this,e.Message,"未能清除已存密码"); }
        };
        password.TextChanged+=(_,_)=>UpdateCredentialControls();
        UpdateCredentialControls();
        Place(new Label { Text="桌面捕获" },24,139,238);
        Place(new Label { Text="2560 × 1440 · 虚拟刷新率" },292,139,245);
        capture.Items.AddRange(Choices);
        capture.SelectedIndex=(int)mode;
        foreach (int value in LaunchOptions.Rates) rate.Items.Add(value==333?"333 Hz（实验）":$"{value} Hz");
        rate.SelectedIndex=Array.IndexOf(LaunchOptions.Rates,hz);
        Place(capture,24,168,238);
        Place(rate,292,168,238);
        Place(new Label { Text="DXGI 在原型里延迟较低。WGC 可用于排查黑屏或丢帧。\n自动模式会在 DXGI 连续失败时尝试 WGC，手选不会切换。" },24,209,520,52);
        viewOnly.Checked=options.ViewOnly;
        viewOnly.Enabled=suppress.Enabled=!options.TestMode;
        Place(suppress,24,269,262);
        Place(viewOnly,292,269,125);
        audio.Checked=options.CheckAudio;
        Place(audio,24,304,500);
        status.Text=File.Exists(Path.Combine(Route.Root,"desktop-audio"))
            ? "主桌面自动转播。安装、更新或恢复时会短暂中断音频。\n两边可在音量合成器调节各自的 AlongDesk 条目，音箱总音量共享。"
            : "主桌面使用原生播放，Full 登录时可能失声。\n恢复声音时会短暂中断播放和录音。";
        if(options.TestMode)status.Text+="\n只读测试锁定自启动抑制和仅查看，可在预览菜单启动三模式检查。";
        Place(status,24,346,512,88);
        var cancel = new Button { Text="取消" };
        var sound = new Button { Text="检查主桌面声音…" };
        Place(sound,24,448,182,36);
        Place(cancel,294,448,100,36);
        Place(connect,406,448,124,36);
        sound.Click+=async (_,_)=>{
            if(busy)return;
            busy=true;
            sound.Enabled=connect.Enabled=clear.Enabled=false;
            try { await ConsoleAudio.Inspect(this,"manual"); }
            finally {
                busy=false;
                sound.Enabled=true;
                connect.Enabled=support==0;
                UpdateCredentialControls();
            }
        };
        AcceptButton=connect;
        CancelButton=cancel;
        cancel.Click+=(_,_)=>Close();
        FormClosing+=(_,e)=>{if (busy && e.CloseReason==CloseReason.UserClosing) e.Cancel=true;};
        connect.Click+=async (_,_)=>await Connect();
        if(support!=0)
        {
            password.Enabled=remember.Enabled=connect.Enabled=false;
            status.Text=Program.Explain(support);
            Result=support;
            File.WriteAllText(Path.Combine(Route.Root,"reported"),"1");
        }
        else if(options.AutoConnect && credentials.Available)
            Shown+=async (_,_)=>await Connect();
    }

    void UpdateCredentialControls()
    {
        if(busy)return;
        bool typed=password.TextLength!=0;
        remember.Enabled=typed && password.Enabled;
        if(!typed)remember.Checked=false;
        clear.Enabled=credentials.Exists || credentials.Rejected;
        remember.Text=credentials.Exists?"连接成功后更新已存密码":"记住密码（本机加密）";
        password.PlaceholderText=credentials.Available?"已记住密码，留空直接连接，或输入其他密码":
            credentials.Rejected?"已存密码未通过登录，请重新输入 Windows 密码":"当前 Windows 账户密码（非 PIN）";
        connect.Text=!typed && credentials.Available?"直接连接":"连接桌面";
    }

    // Synchronous so plaintext never becomes a field of the async connection state machine.
    nint Prepare(bool useSaved, out byte[]? save)
    {
        try
        {
            string value=useSaved?credentials.Load():password.Text;
            save=credentials.Stage(value,!useSaved && remember.Checked);
            int rc=Program.PrepareLogin(value,out var pending);
            if(rc!=0)throw new InvalidOperationException(Program.Explain(rc));
            return pending;
        }
        finally { password.Clear(); }
    }

    async Task Connect()
    {
        if(busy)return;
        bool usedSaved=password.TextLength==0;
        if(usedSaved && !credentials.Available){password.Focus();return;}
        busy=true;
        byte[]? save;
        nint pending;
        try { pending=Prepare(usedSaved,out save); }
        catch(Exception e)
        {
            busy=false;
            UpdateCredentialControls();
            MessageBox.Show(this,usedSaved?"无法使用已存密码，请重新输入或清除。":e.Message,
                "尚未发起登录",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            password.Focus();
            return;
        }

        foreach(Control c in Controls)if(c!=status)c.Enabled=false;
        status.ForeColor=SystemColors.ControlText;
        status.Text="正在创建 Full 会话，等待第二桌面就绪…";
        int hz=LaunchOptions.Rates[rate.SelectedIndex];
        var requested=(CaptureMode)capture.SelectedIndex;
        bool readOnly=options.ReadOnly(viewOnly.Checked);
        bool skipStartup=options.SuppressStartup(suppress.Checked);
        try
        {
            // The non-elevated seat reads the policy from the protected run directory.
            File.WriteAllText(Path.Combine(Route.Root,"input.mode"),
                options.TestMode?"test":readOnly?"view":"interactive");
            Route.Note("host.log",$"testMode={options.TestMode} suppressStartup={skipStartup} viewOnly={readOnly}");
            if(File.Exists(Path.Combine(Route.Root,"desktop-audio")))
                status.Text="正在连接主桌面音量合成器和会话 0 播放服务…";
            await using var speaker=await DesktopSpeaker.StartAsync(Route.Root,message=>Route.Note("host.log",message));
            status.Text="正在创建 Full 会话，等待第二桌面就绪…";
            using var pipe=Route.Listen();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(80));
            var handshake=Route.Accept(pipe,timeout.Token);
            Task<int>? lifetime=null;
            StartupSuppression? startup=null;
            void RestoreStartup()
            {
                if(startup==null)return;
                startup.Restore();
                Route.Note("host.log","startupRestored=true");
            }
            using var release=new System.Threading.Timer(_=>{
                try { RestoreStartup(); }
                catch(Exception e){Route.Note("host.log",$"startupRestoreFailed={e.Message}");}
            },null,Timeout.Infinite,Timeout.Infinite);
            try
            {
                StartupSuppression.Recover();
                if(skipStartup)startup=StartupSuppression.Read();
                startup?.Hold();
                Route.Note("host.log",$"startupHeld={startup?.Count??0}");
                (int Session,int Hz) peer;
                using(var defaults=new DisplayDefaults(hz))
                {
                    defaults.Apply();
                    var prepared=pending;
                    lifetime=Task.Factory.StartNew(()=>Program.RunDesktop(prepared),
                        CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                    pending=0; // RunDesktop owns the protected page now.
                    if(await Task.WhenAny(lifetime,handshake)==lifetime)return;
                    peer=await handshake;
                }
                timeout.Cancel();
                speaker?.Attach(peer.Session);
                // Give the shell a full suppression interval even on slow logins.
                release.Change(TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
                Route.Note("host.log",$"connected session={peer.Session} readbackHz={peer.Hz} requested={requested}");
                try { credentials.Commit(save); }
                catch(Exception e)
                {
                    MessageBox.Show(this,$"桌面已连接，密码未能保存。\n{e.Message}","保存密码",
                        MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }
                finally { save=null; }
                var channel=new Sender(pipe,new InputPolicy(options.TestMode,readOnly),speaker);
                using var viewer=new ControlView(channel,peer.Session,hz,peer.Hz,requested,readOnly,options.TestMode);
                Hide();
                await viewer.Run();
                status.Text="等待会话退出并核对清理结果…";
                Show();
            }
            finally
            {
                timeout.Cancel();
                pipe.Dispose();
                if(!handshake.IsCompletedSuccessfully)
                {
                    try { await handshake; } catch(Exception e) { Route.Note("host.log",e.Message); }
                }
                try { RestoreStartup(); }
                finally
                {
                    if(lifetime!=null)
                    {
                        Result=await lifetime;
                        Route.Note("host.log",$"serviceResult={Result}");
                        // A playing relay masks loss of ordinary console output.
                        if(speaker!=null)await speaker.DisposeAsync();
                        // A successful Windows login can affect audio even if the seat never connected.
                        if(audio.Checked && (handshake.IsCompletedSuccessfully ||
                            Program.BrokerRecord("create=1 ")!=null)) {
                            if(!Visible)Show();
                            status.Text="正在检查主桌面声音，必要时自动恢复…";
                            if(Result==0 || Program.BrokerRecord("signedOut=1")!=null)await ConsoleAudio.Inspect(this,"exit");
                            else await ConsoleAudio.Measure("exit-unconfirmed");
                        }
                        if(Result!=0)
                        {
                            if(usedSaved && Result==32)
                                credentials.RejectIfNeeded(true,Result,Program.WindowsError());
                            throw new InvalidOperationException(Program.Explain(Result));
                        }
                    }
                }
            }
        }
        catch(Exception e)
        {
            Result=Result==0?141:Result;
            string detail=e is OperationCanceledException?"等待第二桌面超时。":e.Message;
            Program.Error(detail.Contains(Program.Alternative)?detail:$"{detail}\n{Program.Alternative}");
        }
        finally
        {
            if(pending!=0)Program.DiscardLogin(pending);
            busy=false;
            Close();
        }
    }
}
