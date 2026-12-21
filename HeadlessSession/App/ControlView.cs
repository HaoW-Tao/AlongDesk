using System.Security.Principal;
namespace AlongDesk;

sealed partial class ControlView : Form, IMessageFilter
{
    enum State { Detached, Connecting, Showing, Detaching, Ending }
    sealed class Viewport : Control
    {
        public Viewport()
        {
            SetStyle(ControlStyles.Selectable|ControlStyles.Opaque|ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint,true);
            ImeMode=ImeMode.Disable;
        }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }
    }

    Viewport surface=null!;
    readonly FlowLayoutPanel offline=new() { AutoSize=true, FlowDirection=FlowDirection.TopDown, WrapContents=false };
    readonly Label reason=new() { AutoSize=true, MaximumSize=new(430,0), Padding=new(0,0,0,10) };
    readonly ComboBox choices=new() { DropDownStyle=ComboBoxStyle.DropDownList, Width=240 };
    readonly Button reconnect=new() { Text="重连原桌面", AutoSize=true };
    readonly ContextMenuStrip menu=new();
    readonly ToolStripMenuItem modeItem=new(), viewOnlyItem=new("仅查看"), linkItem=new(), showItem=new();
    readonly NotifyIcon tray=new() { Icon=SystemIcons.Application };
    readonly Sender channel;
    readonly bool testMode;
    readonly int session;
    readonly string display;
    readonly System.Windows.Forms.Timer poll=new() { Interval=75 };
    readonly TaskCompletionSource done=new(TaskCreationOptions.RunContinuationsAsynchronously);
    State state;
    Task? pump;
    CancellationTokenSource? stop;
    int generation,renders;
    double started;
    bool linkOpen,seatAttached,engaged,viewOnly,confirmed,asking,closing;
    MouseButtons held;
    CaptureMode requested,engine;
    string problem="";

    bool CanControl => state==State.Showing && !viewOnly && !asking && !menu.Visible && Visible &&
                       WindowState!=FormWindowState.Minimized;
    string CaptureText => engine switch
    {
        CaptureMode.Auto => requested==CaptureMode.Auto ? "自动 · 等待画面" : $"{requested} · 等待画面",
        CaptureMode.WGC when requested==CaptureMode.Auto => "自动 → WGC（已回退）",
        _ => requested==CaptureMode.Auto ? $"自动 → {engine}" : $"手选 {engine}"
    };

    public ControlView(Sender output,int id,int targetHz,int actualHz,CaptureMode mode,bool readOnly,bool testMode,bool silent,
        AudioRecovery recovery)
    {
        channel=output;
        session=id;
        requested=mode;
        this.testMode=testMode;
        viewOnly=testMode||readOnly;
        checkRate=actualHz==targetHz;
        display=actualHz<=1 ? $"请求 {targetHz} Hz · 回读未知" :
            actualHz==targetHz ? $"{actualHz} Hz" : $"{actualHz} Hz（请求 {targetHz}）";
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.None;
        Font=new Font("Microsoft YaHei UI",10);
        BackColor=Color.FromArgb(15,22,33);
        ForeColor=Color.White;
        ImeMode=ImeMode.Disable;
        var area=Screen.PrimaryScreen!.WorkingArea;
        int scale=Math.Max(1,Math.Min(160,Math.Min((area.Width-90)/16,(area.Height-130)/9)));
        ClientSize=new Size(scale*16,scale*9);
        MinimumSize=new Size(520,350);
        CreateViewport();
        Controls.Add(offline);
        choices.Items.AddRange(ConnectForm.Choices);
        choices.SelectedIndex=(int)mode;
        var manage=new Button { Text="仅查看 / 隐藏 / 结束…", AutoSize=true };
        foreach(var b in new[]{reconnect,manage})
        {
            b.ForeColor=SystemColors.ControlText;
            b.UseVisualStyleBackColor=true;
        }
        offline.Controls.AddRange([reason,choices,reconnect,manage]);
        offline.SizeChanged+=(_,_)=>LayoutView();
        reconnect.Click+=(_,_)=>{if(check==null)Attach();};
        manage.Click+=(_,_)=>ShowMenu();
        ClientSizeChanged+=(_,_)=>{ LayoutView(); if(WindowState==FormWindowState.Minimized)Release(); };
        DpiChanged+=(_,_)=>LayoutView();
        Deactivate+=(_,_)=>Release();
        Shown+=(_,_)=>{
            LayoutView(); poll.Start(); Attach();
            if(silent)tray.ShowBalloonTip(5000,"主桌面没有声音",
                "按 F12 打开声音检查，可安排在结束第二桌面后恢复。仅断开预览无效。",ToolTipIcon.Warning);
        };
        poll.Tick+=(_,_)=>{ TickDisplay(); if(!closing && !asking)TickCheck(); };
        FormClosing+=ClosingView;
        FormClosed+=(_,_)=>done.TrySetResult();
        ConfigureMenu(recovery);
        RefreshTitle();
    }

    void CreateViewport()
    {
        surface=new Viewport { Visible=false };
        surface.MouseDown+=(_,e)=>ButtonAt(e,true);
        surface.MouseUp+=(_,e)=>ButtonAt(e,false);
        surface.MouseMove+=(_,e)=>{if(engaged && CanControl)MoveTo(e.Location);};
        surface.MouseCaptureChanged+=(_,_)=>{if(!surface.Capture&&held!=MouseButtons.None)Release();};
        surface.LostFocus+=(_,_)=>Release();
        Controls.Add(surface);
    }

    void LayoutView()
    {
        int scale=Math.Max(1,Math.Min(ClientSize.Width/16,ClientSize.Height/9));
        surface.SetBounds((ClientSize.Width-scale*16)/2,(ClientSize.Height-scale*9)/2,scale*16,scale*9);
        offline.Location=new Point(Math.Max(0,(ClientSize.Width-offline.Width)/2),Math.Max(0,(ClientSize.Height-offline.Height)/2));
    }

    void ConfigureMenu(AudioRecovery recovery)
    {
        modeItem.Enabled=false;
        menu.Items.Add(modeItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(viewOnlyItem);
        menu.Items.Add(showItem);
        menu.Items.Add(linkItem);
        var sound=menu.Items.Add("检查主桌面声音…",null,async (_,_)=>{
            if(asking || state==State.Ending || check!=null)return;
            asking=true;
            Release();
            RestoreWindow();
            try { await ConsoleAudio.Inspect(this,"viewer",recovery); }
            finally { asking=false; }
        });
        if(testMode)AddCheckMenu();
        var actions=new ToolStripMenuItem("发送组合键到第二桌面");
        actions.DropDownItems.Add("开始菜单",null,(_,_)=>Chord(0x5B,true));
        actions.DropDownItems.Add("显示桌面",null,(_,_)=>Chord(0x5B,true,0x20));
        actions.DropDownItems.Add("切换窗口",null,(_,_)=>Chord(0x38,false,0x0F));
        menu.Items.Add(actions);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("结束第二桌面（注销并关闭应用）…",null,(_,_)=>ConfirmEnd());
        viewOnlyItem.Enabled=!testMode;
        viewOnlyItem.Click+=(_,_)=>{
            if(testMode)return;
            Release();
            viewOnly=!viewOnly;
            channel.Send(Command.SetViewOnly,viewOnly?1:0);
            RefreshTitle();
        };
        showItem.Click+=(_,_)=>{ if(Visible && WindowState!=FormWindowState.Minimized){Release();Hide();}else RestoreWindow(); };
        linkItem.Click+=(_,_)=>{
            if(state==State.Detached){ RestoreWindow(); Attach(); }
            else Detach();
        };
        menu.Opening+=(_,e)=>{
            if(state==State.Ending || asking){ e.Cancel=true; return; }
            Release();
            modeItem.Text=$"会话 {session} · {display} · "+(state==State.Detached?"已断开预览":CaptureText);
            viewOnlyItem.Checked=viewOnly;
            showItem.Text=Visible && WindowState!=FormWindowState.Minimized?"隐藏到托盘（保持当前状态）":"显示窗口";
            linkItem.Text=state==State.Detached?"重连原桌面":"断开预览（保留应用）";
            linkItem.Enabled=state!=State.Detaching && check==null;
            sound.Enabled=check==null;
            sound.Text=recovery.Scheduled?"取消结束后的声音恢复":"检查主桌面声音并安排恢复…";
            UpdateCheckMenu();
            actions.Enabled=!viewOnly && state==State.Showing;
        };
        tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(_,_)=>RestoreWindow();
    }

    void RestoreWindow()
    {
        Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();
    }

    void ShowMenu()
    {
        Release();
        if(!menu.Visible && !asking && state!=State.Ending)
            menu.Show(this,new Point(Math.Max(0,ClientSize.Width/2-130),Math.Max(0,ClientSize.Height/2-100)));
    }

    void RefreshTitle()
    {
        string status=state switch
        {
            State.Ending=>"正在结束",
            State.Detaching=>"正在断开预览",
            State.Detached=>"预览已断开 · 应用保留",
            State.Connecting=>"正在连接",
            _=>viewOnly?"仅查看":engaged?"操作中 · F12 释放":"点击画面操作"
        };
        string hint=state==State.Ending?"":(engaged?"":" · F12 菜单")+" · × 仅查看 / 隐藏 / 结束";
        string method=state is State.Connecting or State.Showing ? $" · {CaptureText}" : "";
        string label=testMode?check==null?"只读测试":"三模式检查":"Full";
        Text=$"{label} {session} · {status}{method}{hint} · 2560 × 1440 · {display}";
        tray.Text=$"AlongDesk Full {session} · {status}";
    }

    void Chord(int first,bool ext,int second=0)
    {
        if(viewOnly||state!=State.Showing)return;
        channel.Key(first,false,ext);
        if(second!=0){channel.Key(second);channel.Key(second,true);}
        channel.Key(first,true,ext);
    }

    void Release(){
        if(engaged||held!=MouseButtons.None)channel.Send(Command.Release);
        held=MouseButtons.None;engaged=false;
        if(surface.IsHandleCreated && surface.Capture)surface.Capture=false;
        RefreshTitle();
    }
    void Engage(){
        surface.Focus();engaged=true;RefreshTitle();
    }
    void MoveTo(Point p){
        int x=Math.Clamp((int)((p.X+0.5)*2560/surface.Width),0,2559);
        int y=Math.Clamp((int)((p.Y+0.5)*1440/surface.Height),0,1439);
        channel.Send(Command.Move,x,y);
    }
    void ButtonAt(MouseEventArgs e,bool down){
        if(!CanControl||(!down&&(held&e.Button)==0))return;
        int flag=e.Button switch{
            MouseButtons.Left=>2,MouseButtons.Right=>8,MouseButtons.Middle=>32,
            MouseButtons.XButton1=>128|(1<<16),MouseButtons.XButton2=>128|(2<<16),_=>0};
        if(flag==0)return;
        if(down){Engage();held|=e.Button;surface.Capture=true;}
        MoveTo(e.Location);
        channel.Send(Command.Button,down?flag:(flag&~65535)|((flag&65535)*2));
        if(!down){held&=~e.Button;if(held==0)surface.Capture=false;}
    }
    public bool PreFilterMessage(ref Message m){
        if(ActiveForm!=this || state==State.Ending)return false;
        if((m.Msg is 0x100 or 0x104) && (int)m.WParam==(int)Keys.F12){
            if(((long)m.LParam&(1L<<30))==0){
                if(engaged)Release();else ShowMenu();
            }
            return true;
        }
        if(!CanControl||!engaged||!surface.Focused)return false;
        if(m.Msg is 0x20A or 0x20E){
            var pos=surface.PointToClient(new Point(unchecked((short)(long)m.LParam),unchecked((short)((long)m.LParam>>16))));
            if(!surface.ClientRectangle.Contains(pos))return false;
            MoveTo(pos);channel.Send(Command.Wheel,unchecked((short)((long)m.WParam>>16)),m.Msg==0x20E?1:0);
            return true;
        }
        if(m.Msg is not (0x100 or 0x101 or 0x104 or 0x105))return false;
        int vk=(int)m.WParam;
        bool up=m.Msg is 0x101 or 0x105;
        if(vk==(int)Keys.F12)return true;
        long flags=m.LParam;
        channel.Key((int)(flags>>16)&255,up,(flags&(1L<<24))!=0,vk);
        return true;
    }

    void Attach()
    {
        if(state!=State.Detached)return;
        requested=(CaptureMode)choices.SelectedIndex;
        engine=CaptureMode.Auto;
        problem="";
        state=State.Connecting;
        ++generation;
        reportedInputs=null;
        reportedSession=0;
        started=Clock.Now;
        renders=0;
        offline.Visible=false;
        surface.Visible=true;
        RefreshTitle();
        try
        {
            using var user=WindowsIdentity.GetCurrent();
            DesktopLink.Adapter adapter=default;
            int hr=DesktopLink.StartLink(Route.Log($"viewer-{generation}.log"),Route.Texture(generation),session,user.User!.Value,ref adapter);
            linkOpen=true;
            DesktopLink.Check(hr);
            DesktopLink.Check(DesktopLink.SetPreview(surface.Handle,2));
            stop=new CancellationTokenSource();
            var cancel=stop.Token;
            pump=Task.Factory.StartNew(()=>{
                while(!cancel.IsCancellationRequested){
                    int got=DesktopLink.ShowNext();
                    DesktopLink.Check(got);
                    if(got==1)Interlocked.Increment(ref renders);
                }
            },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
            Route.Note("host.log",$"attach={generation} requested={requested} viewOnly={viewOnly}");
            seatAttached=true;
            channel.Send(Command.Start,generation,(int)requested,adapter.Low,adapter.High);
        }
        catch(Exception e){ Detach($"预览初始化失败（0x{e.HResult:X8}）\n{e.Message}"); }
    }

    void Detach(string error="")
    {
        if(state is State.Detached or State.Detaching or State.Ending)return;
        problem=error;
        state=State.Detaching;
        Release();
        stop?.Cancel();
        if(seatAttached)channel.Send(Command.Detach);
        RefreshTitle();
    }

    void EndLink()
    {
        if(linkOpen)DesktopLink.EndLink();
        linkOpen=false;
        stop?.Dispose();
        stop=null;
        pump=null;
        if(!surface.IsDisposed)surface.Visible=false;
        Route.Note("host.log",$"detached={generation} presents={renders} problem={problem}");
    }

    void TickDisplay()
    {
        if(channel.Broken || channel.Reader.IsCompleted)BeginEnd(false);
        while(channel.Notices.TryDequeue(out var notice))
        {
            if(notice.Generation!=generation)continue;
            Route.Note("host.log",$"link={generation} reply={notice.Kind} engine={notice.Engine} hr=0x{notice.Error:X8}");
            if(notice.Kind==Reply.Detached){
                seatAttached=false;
                reportedSession=notice.Session;
                reportedInputs=notice.InputAttempts;
                continue;
            }
            if(state is not (State.Connecting or State.Showing))continue;
            if(notice.Kind==Reply.Failed)
            {
                Detach($"捕获失败（0x{notice.Error:X8}）。可更换捕获方式后重连。");
                continue;
            }
            engine=notice.Engine;
            if(engine==CaptureMode.Auto){state=State.Connecting;Release();}
            RefreshTitle();
        }
        if(state is State.Connecting or State.Showing)
        {
            if(pump?.Exception is Exception error) Detach($"显示失败（0x{error.GetBaseException().HResult:X8}）。");
            else if(state==State.Connecting && engine!=CaptureMode.Auto && Volatile.Read(ref renders)>0)
            {
                state=State.Showing;
                RefreshTitle();
                Route.Note("host.log",$"ready={generation} effective={engine} viewport={surface.Bounds} sinceAttachMs={Clock.Now-started:F0}");
            }
        }
        if(pump is { IsCompleted:false })return;
        if(state==State.Detaching && !seatAttached)
        {
            EndLink();
            // Use a fresh HWND for the next flip chain after both endpoints have retired.
            surface.Dispose();
            CreateViewport();
            state=State.Detached;
            reason.Text=$"会话 {session} · 已断开预览，原应用仍在运行。\n"+
                (problem==""?"可换用其他捕获方式后重连。":problem+"\n"+Program.Alternative);
            offline.Visible=true;
            LayoutView();
            RefreshTitle();
        }
        if(state==State.Ending && !asking && !closing)
        {
            closing=true;
            poll.Stop();
            Close();
        }
    }

    void ConfirmEnd()
    {
        if(asking||state==State.Ending)return;
        asking=true;
        Release();
        RestoreWindow();
        try
        {
            if(MessageBox.Show(this,$"将注销第二桌面 {session} 并关闭其中的所有应用。请先保存文件。\n只想暂时离开，可取消后选择隐藏或断开预览。",
                "结束第二桌面？",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.OK)
                BeginEnd(true);
        }
        finally { asking=false; }
    }

    void BeginEnd(bool explicitRequest)
    {
        if(state==State.Ending)return;
        if(check!=null)FinishCheck("已中止，管理窗口正在退出。",notify:false);
        state=State.Ending;
        confirmed=explicitRequest;
        Release();
        stop?.Cancel();
        if(confirmed)channel.Send(Command.Stop);
        RefreshTitle();
    }

    void ClosingView(object? sender,FormClosingEventArgs e)
    {
        if(closing)return;
        if(e.CloseReason==CloseReason.WindowsShutDown){BeginEnd(true);return;}
        e.Cancel=true;
        if(state!=State.Ending && !asking)BeginInvoke((Action)ShowMenu);
    }

    public async Task Run()
    {
        Application.AddMessageFilter(this);
        try
        {
            tray.Visible=true;
            Show();
            await done.Task;
            if(confirmed)await Task.WhenAny(channel.Reader,Task.Delay(3000));
        }
        finally
        {
            Application.RemoveMessageFilter(this);
            tray.Visible=false;
            tray.Dispose();
            menu.Dispose();
            poll.Dispose();
            stop?.Cancel();
            if(pump!=null)try{await pump;}catch(Exception e){Route.Note("host.log",e.Message);}
            if(linkOpen||pump!=null)EndLink();
        }
    }
}
