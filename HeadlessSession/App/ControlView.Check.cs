namespace AlongDesk;

sealed partial class ControlView
{
    readonly bool checkRate;
    readonly ToolStripMenuItem checkItem=new();
    PreviewCheck? check;
    int? reportedInputs;
    int reportedSession;
    CaptureMode previousMode;
    bool wasConnected;
    double deadline, readySince;
    string lastResult="";

    void AddCheckMenu()
    {
        menu.Items.Add(checkItem);
        checkItem.Click+=(_,_)=>{
            if(check!=null){FinishCheck("已取消检查。");return;}
            if(!testMode || !viewOnly || state is not (State.Detached or State.Showing))return;
            RestoreWindow();
            previousMode=(CaptureMode)choices.SelectedIndex;
            wasConnected=state==State.Showing;
            choices.Enabled=reconnect.Enabled=false;
            check=new PreviewCheck(session,checkRate);
            Route.Note("check.log",$"begin session={session} display={display} rateMatches={checkRate} viewOnly={viewOnly}");
            deadline=Clock.Now+15000;
            if(wasConnected)Detach();
            RefreshTitle();
        };
    }

    void UpdateCheckMenu()
    {
        if(!testMode)return;
        checkItem.Text=check==null?"检查 Auto / DXGI / WGC 与重连"+lastResult:"取消三模式检查";
        checkItem.Enabled=check!=null || state is State.Detached or State.Showing;
    }

    void TickCheck()
    {
        if(check==null)return;
        if(!viewOnly || !testMode || !Visible || WindowState==FormWindowState.Minimized)
        {
            FinishCheck("已中止，检查期间需保持仅查看与预览可见。");
            return;
        }
        double now=Clock.Now;
        if(state==State.Detached)
        {
            if(check.Active)
            {
                string row=check.Record(reportedSession,generation,engine,Volatile.Read(ref renders),reportedInputs,problem);
                Route.Note("check.log",row);
                if(reportedInputs is >0){FinishCheck("检查失败，检测到输入尝试。");return;}
            }
            if(check.Complete)
            {
                bool ok=check.Passed;
                choices.SelectedIndex=(int)previousMode;
                if(wasConnected)Attach();
                FinishCheck(ok?"三种模式均通过。":"检查未通过，请核对刷新率和逐项记录。");
                return;
            }
            choices.SelectedIndex=(int)check.Next;
            check.Begin(generation+1);
            deadline=now+30000;
            readySince=0;
            Attach();
        }
        else if(state==State.Showing)
        {
            if(readySince==0)readySince=now;
            if(now-readySince>=1000)
            {
                deadline=now+15000;
                Detach();
            }
        }
        else if(state==State.Connecting)
        {
            readySince=0;
            if(now>deadline){deadline=now+15000;Detach("等待捕获首帧超时。");}
        }
        else if(state==State.Detaching && now>deadline)
            FinishCheck("断开确认超时，未强制退出会话。");
    }

    void FinishCheck(string result, bool notify=true)
    {
        check=null;
        choices.Enabled=reconnect.Enabled=true;
        lastResult=" · "+result;
        Route.Note("check.log",result);
        RefreshTitle();
        if(notify && !closing && !confirmed)
        {
            asking=true;
            try { MessageBox.Show(this,$"{result}\n记录见 {Route.Log("check.log")}","只读预览检查"); }
            finally { asking=false; }
        }
    }
}
