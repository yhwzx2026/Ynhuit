using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Ynhuit.ViewModels.Home;

namespace Ynhuit.Views.Home;

/// <summary>A/B 自动滚动测帧：同速（约 1800px/s）同距程序滚动，Render 节拍间隔即帧时探针
/// （同 FrameStats 口径，非 vsync 时间戳、非手势 fling）。A 先 B 后，结果写回 VM。</summary>
public partial class DrawnCardAbView : UserControl
{
    private bool _running;

    public DrawnCardAbView()
    {
        InitializeComponent();
        RunBtn.Click += async (_, _) => await RunAbAsync();
        BtnA.Click += (_, _) => { if (DataContext is DrawnCardAbViewModel vm) vm.ShowB = false; };
        BtnB.Click += (_, _) => { if (DataContext is DrawnCardAbViewModel vm) vm.ShowB = true; };
    }

    private async Task RunAbAsync()
    {
        if (_running || DataContext is not DrawnCardAbViewModel vm) return;
        _running = true;
        try
        {
            vm.ShowB = false;
            vm.ResultText = "测 A 现卡片中…";
            var a = await MeasureAsync();
            vm.ShowB = true;
            vm.ResultText = "A " + a + "\n测 B 自绘中…";
            var b = await MeasureAsync();
            vm.ResultText = "A 现卡片：" + a + "\nB 自绘展示：" + b
                + "\n口径：120 条文字帖程序匀速滚动约 1800px/s，B 无交互岛/图片；低配机数为准。";
        }
        finally { _running = false; }
    }

    private async Task<string> MeasureAsync()
    {
        Scroller.Offset = new Avalonia.Vector(0, 0);
        await Task.Delay(700); // 首屏实现完再测，不把冷实现算进滚动帧
        var samples = new List<double>();
        var clock = Stopwatch.StartNew();
        var last = -1L;
        var done = new TaskCompletionSource();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += (_, _) =>
        {
            var now = clock.ElapsedMilliseconds;
            if (last >= 0 && now - last < 1000) samples.Add(now - last);
            last = now;
            var max = Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
            var next = Scroller.Offset.Y + 29; // 29px/16ms ≈ 1800px/s
            if (next >= Math.Min(max, 24000)) { timer.Stop(); done.TrySetResult(); return; }
            Scroller.Offset = new Avalonia.Vector(0, next);
        };
        timer.Start();
        await done.Task;
        if (samples.Count < 10) return "样本不足";
        var sorted = samples.OrderBy(x => x).ToList();
        double P(double q) => sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * q))];
        var over = samples.Count(x => x > 33.3);
        return $"avg {samples.Average():0.0}ms · p95 {P(0.95):0.0}ms · p99 {P(0.99):0.0}ms · >33ms {over}/{samples.Count}";
    }
}
