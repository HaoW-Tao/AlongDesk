namespace AlongDesk;

internal sealed class ApplicationsForm : Form
{
    private readonly SessionTarget _target;
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true };
    private readonly Button _refresh = new() { AutoSize = true };
    private readonly Button _terminate = new() { AutoSize = true, Enabled = false };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(8) };

    public ApplicationsForm(SessionTarget target)
    {
        _target = target;
        Text = UiText.Choose("子桌面应用", "Child desktop applications");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1000, 560);
        MinimumSize = new Size(580, 300);
        _list.Columns.Add(UiText.Choose("应用", "Application"), 180);
        _list.Columns.Add(UiText.Choose("进程数", "Processes"), 70);
        _list.Columns.Add(UiText.Choose("其他桌面", "Other desktops"), 150);
        _list.Columns.Add(UiText.Choose("程序路径", "Executable"), 460);
        Label hint = new() { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(800, 0), Padding = new Padding(8),
            Text = UiText.Choose("断开后应用仍会运行，可能占用单实例锁。选择应用并结束可释放占用，再到主桌面打开。只操作子桌面的当前账户应用；不结束主桌面进程或系统服务。",
                "Apps survive disconnection and may retain single-instance locks. End a selected app here before opening it on the main desktop. Only current-account child apps are targeted, not main-desktop processes or system services.") };
        _refresh.Text = UiText.Choose("刷新", "Refresh");
        _terminate.Text = UiText.Choose("结束所选应用…", "End selected app…");
        _refresh.Click += (_, _) => RefreshApps();
        _list.SelectedIndexChanged += (_, _) => _terminate.Enabled = _refresh.Enabled && _list.SelectedItems.Count == 1;
        _terminate.Click += async (_, _) => await TerminateSelectedAsync();
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8) };
        buttons.Controls.AddRange([_refresh, _terminate]);
        Controls.Add(_list);
        Controls.Add(_status);
        Controls.Add(hint);
        Controls.Add(buttons);
        Shown += (_, _) => RefreshApps();
    }

    private void RefreshApps()
    {
        try
        {
            ChildApplication[] apps = ChildSessionApplications.List(_target);
            _list.Items.Clear();
            foreach (ChildApplication app in apps)
                _list.Items.Add(new ListViewItem([app.Name, app.Processes.Length.ToString(),
                    string.Join(", ", app.OtherSessions.Select(id => id == System.Diagnostics.Process.GetCurrentProcess().SessionId
                        ? UiText.Choose($"主桌面 ({id})", $"Main desktop ({id})") : UiText.Choose($"会话 {id}", $"Session {id}"))),
                    app.Executable]) { Tag = app, ToolTipText = app.Executable });
            _status.Text = UiText.Choose($"子会话 {_target.Id} · {apps.Length} 个应用（按程序路径分组）", $"Child session {_target.Id} · {apps.Length} apps grouped by executable path");
        }
        catch (Exception error) { _status.Text = error.Message; }
    }

    private async Task TerminateSelectedAsync()
    {
        if (_list.SelectedItems.Count != 1 || _list.SelectedItems[0].Tag is not ChildApplication app) return;
        if (MessageBox.Show(this, UiText.Choose($"结束子桌面中的 {app.Name}（{app.Processes.Length} 个进程）？\n未保存的工作会丢失。主桌面的同名应用不受影响。",
                $"End {app.Name} in the child desktop ({app.Processes.Length} processes)?\nUnsaved work will be lost. Instances on the main desktop are not targeted."),
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        _terminate.Enabled = _refresh.Enabled = false;
        try
        {
            ApplicationTerminationResult result = await Task.Run(() => ChildSessionApplications.Terminate(_target, app));
            if (IsDisposed) return;
            RefreshApps();
            _status.Text = UiText.Choose(
                $"已结束 {result.TerminatedProcessIds.Length} 个进程；跳过 {result.SkippedProcessIds.Length} 个已退出或已变化的进程；失败 {result.FailedProcessIds.Length} 个。列表已刷新。",
                $"Ended {result.TerminatedProcessIds.Length} processes; skipped {result.SkippedProcessIds.Length} exited or changed processes; failed {result.FailedProcessIds.Length}. List refreshed.");
        }
        catch (Exception error) { if (!IsDisposed) _status.Text = error.Message; }
        finally
        {
            if (!IsDisposed) { _refresh.Enabled = true; _terminate.Enabled = _list.SelectedItems.Count == 1; }
        }
    }
}
