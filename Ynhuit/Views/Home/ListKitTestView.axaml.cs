using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Ynhuit.ListKit;
using Ynhuit.ListKit.Avalonia;

namespace Ynhuit.Views.Home;

/// ListKit 阶段二独立测试列表页：万行不等高 / 图片卡 / Bottom 模式切换。
/// 只用假数据，不接业务、不迁移正式列表。
/// 批次一诊断：计数器展示 + 详细埋点开关 + 导出 CSV（导出时才写文件，
/// 高频路径只写预分配环形缓冲）。RAF 间隔为应用回调 dt，非 Android 呈现帧时间；
/// Render/GPU 未测。
public partial class ListKitTestView : UserControl
{
    private readonly VirtualListControl _top = new(AnchorMode.Top);
    private readonly VirtualListControl _bottom = new(AnchorMode.Bottom);
    private readonly TextBlock _stats = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly Button _diagToggle = new();
    private bool _showBottom;

    public ListKitTestView()
    {
        _top.DetailedDiagnostics = true;
        _bottom.DetailedDiagnostics = true;
        var toggle = new Button { Content = "切换 Bottom 模式" };
        toggle.Click += (_, _) => { _showBottom = !_showBottom; Refresh(); };
        var jump = new Button { Content = "长距离滚动" };
        jump.Click += (_, _) => { Active.Engine.ScrollBy(200_000); Refresh(); };
        _diagToggle.Click += (_, _) =>
        {
            bool next = !Active.DetailedDiagnostics;
            _top.DetailedDiagnostics = next;
            _bottom.DetailedDiagnostics = next;
            Refresh();
        };
        var reset = new Button { Content = "重置计数" };
        reset.Click += (_, _) => { _top.Diagnostics.ResetCounters(); _bottom.Diagnostics.ResetCounters(); Refresh(); };
        var exportFile = new Button { Content = "导出CSV文件" };
        exportFile.Click += (_, _) => ExportToFile();
        var exportClipboard = new Button { Content = "复制CSV" };
        exportClipboard.Click += async (_, _) => await ExportToClipboardAsync();
        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { toggle, jump, _diagToggle, reset, exportFile, exportClipboard },
        };
        var header = new StackPanel { Spacing = 4, Children = { buttons, _stats, _status } };
        var host = new Panel { Children = { _top, _bottom } };
        Content = new DockPanel { Children = { header, host } };
        DockPanel.SetDock(header, Dock.Top);

        Setup(_top, 10_000, "行");
        Setup(_bottom, 500, "消息");
        Refresh();
        // 计数器 1Hz 刷新（仅测试页文本，不触碰列表帧调度；精细对照时以导出 CSV 为准）
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => RefreshStatsOnly();
        timer.Start();
    }

    private VirtualListControl Active => _showBottom ? _bottom : _top;

    private void Refresh()
    {
        _top.IsVisible = !_showBottom;
        _bottom.IsVisible = _showBottom;
        RefreshStatsOnly();
    }

    private void RefreshStatsOnly()
    {
        var a = Active;
        var d = a.Diagnostics;
        _diagToggle.Content = a.DetailedDiagnostics ? "详细埋点:开(点关)" : "详细埋点:关(点开)";
        var fs = d.FrameSummaryStats();
        _stats.Text =
            $"mode={(_showBottom ? "Bottom" : "Top")} realized={a.RealizedCount} created={a.Pool.CreatedCount} recycled={a.Pool.RecycledCount} offset={a.Engine.Offset:F0} state={a.Engine.State} frameQueued={a.IsFrameQueued}\n" +
            $"callbacks={d.FrameCallbacks} attach={d.AttachCount} detach={d.DetachCount} droppedReq={d.FrameRequestsDroppedNoTopLevel} cbWhileDetached={d.CallbacksWhileDetached}\n" +
            $"realize={d.RealizeCalls}(exec={d.RealizeExecuted} early={d.RealizeEarlyExits}) sigChg={d.SignatureChangedCount} sigSame={d.SignatureUnchangedCount} entered={d.EnteredTotal} exited={d.ExitedTotal} bind={d.BindTotal} unbind={d.UnbindTotal}\n" +
            $"writesEff={d.OffsetWritesEffective} flush={d.FlushFrameCalls} maxWrites/window={d.MaxEffectiveWritesPerSummaryWindow} dragZero={d.DraggingZeroDisplacementFrames}/{d.DraggingFrames}\n" +
            $"internalMs avg={fs.InternalAvgMs:F2} p95={fs.InternalP95Ms:F2} max={fs.InternalMaxMs:F2} | rafIntervalMs avg={fs.IntervalAvgMs:F2} p95={fs.IntervalP95Ms:F2} (非呈现帧时间) | Render/GPU 未测";
    }

    private void ExportToFile()
    {
        try
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string name = $"listkit-diagnostics-{(_showBottom ? "bottom" : "top")}-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, Active.Diagnostics.ExportCsv());
            _status.Text = $"已导出 {Active.Diagnostics.RingCount} 条事件到 {path}";
        }
        catch (Exception ex)
        {
            _status.Text = $"导出失败: {ex.Message}";
        }
        RefreshStatsOnly();
    }

    private async Task ExportToClipboardAsync()
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) { _status.Text = "剪贴板不可用"; return; }
            await clipboard.SetTextAsync(Active.Diagnostics.ExportCsv());
            _status.Text = $"已复制 {Active.Diagnostics.RingCount} 条事件 CSV 到剪贴板";
        }
        catch (Exception ex)
        {
            _status.Text = $"复制失败: {ex.Message}";
        }
        RefreshStatsOnly();
    }

    private void Setup(VirtualListControl list, int count, string prefix)
    {
        list.TemplateFactory = t => new Border
        {
            Margin = new Avalonia.Thickness(12, 4),
            CornerRadius = new Avalonia.CornerRadius(12),
            Background = new SolidColorBrush(Color.FromRgb(0x22, 0x2A, 0x2E)),
            Child = new StackPanel { Margin = new Avalonia.Thickness(12) },
        };
        list.BindRow = (slot, row) =>
        {
            var panel = (StackPanel)((Border)slot.Control).Child!;
            panel.Children.Clear();
            int i = int.Parse(row.Key.Value[1..]);
            panel.Children.Add(new TextBlock { Text = $"{prefix} {i}", FontWeight = FontWeight.Bold });
            if (row.TemplateId == 1) // 图片卡：异步定版高度，写入前三元组校验
            {
                var img = new Border { Height = 80, Background = Brushes.DarkSlateGray, CornerRadius = new Avalonia.CornerRadius(8) };
                panel.Children.Add(img);
                var token = slot.CurrentToken;
                _ = Task.Delay(300).ContinueWith(_ => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!slot.Validate(token)) return; // 过期异步结果丢弃
                    img.Height = 80 + (i % 4) * 40;
                    list.NotifyHeightChanged(row.Key);
                }));
            }
            else
            {
                int lines = 1 + i % 4; // 不等高文本
                for (int l = 0; l < lines; l++)
                    panel.Children.Add(new TextBlock { Text = "不等高测试文本行，验证账本与锚定。" });
            }
        };
        list.SubmitSnapshot(Enumerable.Range(0, count)
            .Select(i => new RowSnapshot($"r{i}", 1, i % 3)).ToList());
    }
}
