using static AlongDesk.UiText;

namespace AlongDesk;

internal sealed class ComparisonForm : Form
{
    private readonly ComboBox _fps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly ListView _list = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
        MultiSelect = false, HideSelection = false, ShowItemToolTips = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    public int Rate => (int)_fps.SelectedItem!;
    public string? SelectedMode => _list.SelectedItems.Count == 1 ? _list.SelectedItems[0].Tag as string : null;

    private static string Title(string mode) => mode switch
    {
        "rdp" => Choose("纯 RDP", "RDP only"),
        "dxgi" => Choose("DXGI 低延迟", "DXGI low latency"),
        "dxgiSync" => Choose("DXGI 同步", "DXGI synced"),
        "eco" => Choose("WGC 仅查看省电", "WGC view-only eco"),
        _ => "WGC"
    };

    public ComparisonForm(Comparison? previous, bool full = false)
    {
        Text = Choose("画面对比", "Compare previews");
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimizeBox = false;
        ClientSize = previous == null ? new(530, 184) : new(824, 405);
        Padding = new Padding(16);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);
        static Label TextBlock(string text) => new() { Text = text, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(4,4,4,10) };
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        var run = new Button { Text = Choose("开始对比", "Run comparison"), AutoSize = true, DialogResult = DialogResult.Retry };
        var close = new Button { Text = Choose("关闭", "Close"), AutoSize = true, DialogResult = DialogResult.Cancel };
        _fps.Items.AddRange([60,120,144,240,333]);
        _fps.SelectedItem = previous?.TargetFps ?? 144;
        bar.Controls.AddRange([new Label { Text = Choose("测试源 FPS", "Source FPS"), AutoSize = true, Margin = new(3,8,5,0) }, _fps, run]);
        layout.Controls.Add(bar, 0, 3);
        CancelButton = close;
        if (previous == null)
        {
            layout.Controls.Add(TextBlock(full ? Choose("对比 Full 的 WGC 和两种 DXGI 模式。", "Compare WGC and both DXGI modes on Full.") : Choose("在当前连接中对比纯 RDP、WGC、两种 DXGI 和仅查看省电模式。约需 20 秒，使用当前刷新设置，无需重新登录。",
                "Compare RDP, WGC, both DXGI modes and view-only eco on this connection in about 20 seconds. Refresh settings stay unchanged.")), 0, 0);
            layout.Controls.Add(TextBlock(Choose("子桌面会显示滚动测试图并临时启用仅查看。请保持预览可见、无遮挡。可随时点击「停止测试」。",
                "A scrolling pattern temporarily covers the child desktop in view-only mode. Keep the viewer visible and unobstructed. Click Stop test to cancel.")), 0, 1);
        }
        else
        {
            double? highest = previous.HighestVisibleFps, lowest = previous.LowestP95Ms;
            string legend = highest.HasValue ? Choose("↑ 最高可见帧率    ↓ 最低 P95 延迟", "↑ Highest visible FPS    ↓ Lowest P95")
                : Choose("无有效数据，请保持亮屏、窗口无遮挡后重试。", "No data. Keep the viewer visible and retry.");
            layout.Controls.Add(TextBlock($"{legend}     ·     {previous.TargetFps} FPS     ·     {previous.Width} × {previous.Height}   →   {previous.ViewerWidth} × {previous.ViewerHeight}     ·     {previous.ChildHz} Hz"),0,0);
            layout.Controls.Add(_list, 0, 1);
            string[] names = [Choose("画面", "Preview"),Choose("可见 FPS","Visible FPS"),Choose("中位 ms","Median ms"),"P95 ms",
                Choose("RDP 输出","RDP out"), "CPU %", "GPU %", Choose("状态","Status")];
            int[] widths = [144,93,84,86,92,70,70,125];
            for(int i=0;i<names.Length;i++) _list.Columns.Add(names[i],widths[i]);
            static string ShowValue(double? v) => v?.ToString("0.##") ?? "—";
            foreach (var s in previous.Results)
            {
                string state = s.Error switch {
                    "covered" => Choose("有遮挡","Obstructed"), "bad_marker" or "no_frames" => Choose("无有效帧","No valid IDs"),
                    "no_desktop_updates" => Choose("主屏无更新","No updates"),
                    "incomplete_sample" => Choose("取样中断","Interrupted"),
                    "reader_overloaded" => Choose("采样过载","Overloaded"),
                    null => s.Missed > 0 ? Choose("有合并采样","Coalesced") : "OK",
                    _ => Choose("不可用","Unavailable")
                };
                string fps = ShowValue(s.VisibleFps), p95 = ShowValue(s.P95Ms);
                if (s.Error == null && highest.HasValue && s.VisibleFps == highest) fps += " ↑";
                if (s.Error == null && lowest.HasValue && s.P95Ms == lowest) p95 += " ↓";
                var item = new ListViewItem(new[] { Title(s.Mode), fps, ShowValue(s.MedianMs), p95,
                    ShowValue(s.RdpOutputFps), ShowValue(s.CpuPercent), ShowValue(s.GpuPercent), state }) { Tag = s.Error == null ? s.Mode : null };
                item.ToolTipText = s.Error ?? Choose(
                    $"每秒提交 {ShowValue(s.SourceFps)} 帧，RDP 图形输入 {ShowValue(s.RdpInputFps)} 帧，服务端跳过 {ShowValue(s.ServerSkippedFps)} 帧。合并取样 {s.Missed} 次。",
                    $"Source {ShowValue(s.SourceFps)} FPS, RDP graphics input {ShowValue(s.RdpInputFps)} FPS, server skips {ShowValue(s.ServerSkippedFps)}/s. Coalesced updates: {s.Missed}.");
                _list.Items.Add(item);
            }
            layout.Controls.Add(TextBlock(Choose("已恢复原设置。请选择任一有效结果再点「应用所选模式」。省电模式会同时启用仅查看。CPU 和 GPU 为全机负载，横线表示无数据。",
                "Settings restored. Choose any valid result to apply. Eco also enables view-only. CPU and GPU include all workloads. Dashes indicate unavailable data.")),0,2);
            var apply = new Button { Text = Choose("应用所选模式", "Apply selected mode"), AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
            _list.SelectedIndexChanged += (_, _) => apply.Enabled = SelectedMode != null;
            bar.Controls.Add(apply);
        }
        bar.Controls.Add(close);
    }
}
