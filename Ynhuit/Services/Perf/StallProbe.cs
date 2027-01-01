using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Ynhuit.Services.Perf;

/// <summary>
/// 卡顿探针（2026-12-30 帧口径版）。
///
/// 旧版（8ms 心跳 + 每拍 Window.Clear + 只在单次 job 间隔 ≥60ms 结算）的盲区：
/// 布局和渲染是两个 dispatcher job，一帧 30–60ms 会被拆成两个 &lt;60ms 的间隔，
/// 既不触发结算、埋点又被每拍清掉；而且帧里的大头（VSP 换绑/挂树 ApplyStyling/合成渲染）
/// 不在任何埋点 scope 内，看门狗只能采到 (none)。
///
/// 新版按帧统计：
/// 1. Render 优先级 16ms 定时器当帧钟，相邻两拍间隔 ≈ 一帧耗时（含布局+渲染）。
/// 2. 间隔 ≥ JankMs 就结算一次 [jank]（≥ FreezeMs 标 [freeze]）：
///    本帧内所有埋点累计、事件计数、看门狗采样直方图、GC/alloc（冻结另带 JIT）。
/// 3. 看门狗每 5ms 采样 _phase，只在帧超时时记，攒直方图（帧结束时清空）。
/// 4. 日志由后台线程写盘/输出，浮层更新 Post 到 Background，不阻塞当前帧。
/// </summary>
public sealed class StallProbe : INotifyPropertyChanged
{
    /// <summary>默认关；仅开发者选项解锁且开关打开时才启（正式界面不露浮层、不跑看门狗）。
    /// 关掉后埋点只剩一次 bool 判断。</summary>
    public static bool Enabled { get; private set; }
    public static StallProbe Current { get; } = new();

    private const int JankMs = 28;      // 帧间隔阈值（>16.7ms 即掉帧，留出定时器抖动余量）
    private const int FreezeMs = 120;   // 大冻结另标 [freeze]

    // —— 阶段埋点（UI 线程写，看门狗线程读） ——
    private static volatile string? _phase;
    public static string? Phase => _phase;

    private static readonly Dictionary<string, (double Ms, int Count)> Window = new();
    private static readonly Dictionary<string, int> FrameCounts = new();
    private static long _imgPixels;
    private static int _imgCount;

    /// <summary>埋点：using (StallProbe.Enter("card.create")) { ... }</summary>
    public static Scope Enter(string name) => Enabled ? new Scope(name) : default;

    /// <summary>按帧计数（不进耗时表）：如每帧换绑了几张卡。</summary>
    public static void Count(string name)
    {
        if (!Enabled) return;
        FrameCounts[name] = FrameCounts.TryGetValue(name, out var c) ? c + 1 : 1;
    }

    public readonly struct Scope : IDisposable
    {
        private readonly string? _name;
        private readonly string? _prev;
        private readonly long _start;
        public Scope(string name)
        {
            _name = name; _prev = _phase; _phase = name; _start = Stopwatch.GetTimestamp();
        }
        public void Dispose()
        {
            if (_name is null) return;
            var ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
            _phase = _prev;
            Window.TryGetValue(_name, out var v);
            Window[_name] = (v.Ms + ms, v.Count + 1);
        }
    }

    /// <summary>图片上屏（换 Source）时调用，记像素量。</summary>
    public static void ImageSet(object? source)
    {
        if (!Enabled || source is not Avalonia.Media.Imaging.Bitmap b) return;
        _imgCount++;
        _imgPixels += (long)b.PixelSize.Width * b.PixelSize.Height;
    }

    // —— 帧钟 / 看门狗 ——
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastFrame;
    private TopLevel? _top;
    private DispatcherTimer? _frameTimer;
    private Thread? _watchdog;
    private Thread? _logWriter;

    private readonly object _sampleGate = new();
    private readonly Dictionary<string, int> _samples = new();

    // 每帧快照，帧结算时做差
    private int _g0, _g1, _g2;
    private TimeSpan _gcPause;
    private long _alloc;
    private long _jitCount;
    private TimeSpan _jitTime;

    private readonly ConcurrentQueue<string> _logQueue = new();
    private readonly List<string> _recent = new();
    private int _jankCount;
    private double _jankTotalMs;
    private string? _logPath;

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsEnabled => Enabled && DevOptionsGate.IsVisible;

    /// <summary>开发者选项开关调用：未解锁时强制关；打开即启动帧钟/看门狗，关闭即停。</summary>
    public void SetEnabled(bool on)
    {
        on = on && DevOptionsGate.IsVisible;
        UserSettings.Current.StallProbeEnabled = on;
        if (on) Start(); else Stop();
    }
    public string Text { get; private set; } = "卡顿探针：等待中";

    /// <summary>MainView 挂到窗口后调用一次：只记窗口，探针开关开着且开发者已解锁才启动。</summary>
    public void Attach(TopLevel? top)
    {
        _top = top;
        if (DevOptionsGate.IsVisible && UserSettings.Current.StallProbeEnabled) Start();
    }

    private volatile bool _running;

    private void Start()
    {
        if (_running || !DevOptionsGate.IsVisible) return;
        _running = true;
        Enabled = true;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit");
            Directory.CreateDirectory(dir);
            _logPath = Path.Combine(dir, "stall.log");
            File.WriteAllText(_logPath, $"# stall probe (frame) start {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        }
        catch { _logPath = null; }
        Snapshot();
        Volatile.Write(ref _lastFrame, _clock.ElapsedMilliseconds);
        // Render 优先级：排在输入/布局之后，拍与拍的间隔就是一帧的耗时
        _frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _frameTimer.Tick += (_, _) => FrameTick();
        _frameTimer.Start();
        _watchdog = new Thread(WatchdogLoop) { IsBackground = true, Name = "StallProbe", Priority = ThreadPriority.AboveNormal };
        _watchdog.Start();
        _logWriter = new Thread(LogWriterLoop) { IsBackground = true, Name = "StallLog" };
        _logWriter.Start();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        Publish();
    }

    private void Stop()
    {
        Enabled = false;
        _running = false;
        _frameTimer?.Stop();
        _frameTimer = null;
        _watchdog = null;
        _logWriter = null;
        ResetFrame();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
    }

    private void Snapshot()
    {
        _g0 = GC.CollectionCount(0); _g1 = GC.CollectionCount(1); _g2 = GC.CollectionCount(2);
        try { _gcPause = GC.GetTotalPauseDuration(); } catch { }
        _alloc = GC.GetTotalAllocatedBytes(false);
    }

    private void WatchdogLoop()
    {
        while (_running)
        {
            Thread.Sleep(5);
            var gap = _clock.ElapsedMilliseconds - Volatile.Read(ref _lastFrame);
            if (gap < JankMs) continue;
            var key = _phase ?? "(none)";
            lock (_sampleGate)
            {
                _samples[key] = _samples.TryGetValue(key, out var c) ? c + 1 : 1;
            }
        }
    }

    private void FrameTick()
    {
        if (!_running) return;
        var now = _clock.ElapsedMilliseconds;
        var gap = now - Volatile.Read(ref _lastFrame);
        Volatile.Write(ref _lastFrame, now);
        if (gap >= 5000)   // 切后台回来
        {
            ResetFrame();
            Snapshot();
            return;
        }
        if (gap < JankMs) { ResetFrame(); Snapshot(); return; }

        int g0 = GC.CollectionCount(0) - _g0, g1 = GC.CollectionCount(1) - _g1, g2 = GC.CollectionCount(2) - _g2;
        double pause = 0;
        try { pause = (GC.GetTotalPauseDuration() - _gcPause).TotalMilliseconds; } catch { }
        var allocKb = (GC.GetTotalAllocatedBytes(false) - _alloc) / 1024;
        Report(gap, g0, g1, g2, pause, allocKb);
        ResetFrame();
        Snapshot();
    }

    private void ResetFrame()
    {
        Window.Clear();
        FrameCounts.Clear();
        _imgPixels = 0; _imgCount = 0;
        lock (_sampleGate) _samples.Clear();
    }

    private void Report(long gapMs, int g0, int g1, int g2, double pause, long allocKb)
    {
        long jitN = 0; double jitMs = 0;
        if (gapMs >= FreezeMs)
        {
            try
            {
                jitN = System.Runtime.JitInfo.GetCompiledMethodCount(true) - _jitCount;
                jitMs = (System.Runtime.JitInfo.GetCompilationTime(true) - _jitTime).TotalMilliseconds;
                _jitCount = System.Runtime.JitInfo.GetCompiledMethodCount(true);
                _jitTime = System.Runtime.JitInfo.GetCompilationTime(true);
            }
            catch { }
        }

        string hist;
        lock (_sampleGate)
        {
            var total = Math.Max(1, _samples.Values.Sum());
            hist = string.Join(" ", _samples.OrderByDescending(kv => kv.Value).Take(4)
                .Select(kv => $"{kv.Key}:{kv.Value * 100 / total}%"));
        }
        var phases = string.Join(" ", Window.OrderByDescending(kv => kv.Value.Ms).Take(5)
            .Select(kv => $"{kv.Key}={kv.Value.Ms:0}ms/{kv.Value.Count}"));
        var counts = string.Join(" ", FrameCounts.OrderByDescending(kv => kv.Value).Take(4)
            .Select(kv => $"{kv.Key}={kv.Value}"));

        var line = new StringBuilder();
        line.Append(gapMs >= FreezeMs ? "[freeze] " : "[jank] ");
        line.Append($"{gapMs}ms");
        if (g0 + g1 + g2 > 0) line.Append($" GC[{g0}/{g1}/{g2}] pause={pause:0}ms");
        else line.Append(" GC无");
        line.Append($" alloc={allocKb}KB");
        if (gapMs >= FreezeMs && (jitN > 0 || jitMs > 0)) line.Append($" jit={jitN}个/{jitMs:0}ms");
        if (_imgCount > 0) line.Append($" img={_imgCount}张/{_imgPixels / 1000}k像素");
        if (hist.Length > 0) line.Append($" | 采样 {hist}");
        if (phases.Length > 0) line.Append($" | 埋点 {phases}");
        if (counts.Length > 0) line.Append($" | 计数 {counts}");
        var s = line.ToString();

        _jankCount++;
        _jankTotalMs += gapMs;
        _recent.Insert(0, s);
        if (_recent.Count > 4) _recent.RemoveAt(4);
        _logQueue.Enqueue(s);
        Dispatcher.UIThread.Post(Publish, DispatcherPriority.Background);
    }

    private void LogWriterLoop()
    {
        while (_running)
        {
            Thread.Sleep(80);
            if (_logQueue.IsEmpty) continue;
            var sb = new StringBuilder();
            while (_logQueue.TryDequeue(out var s))
            {
                try { Console.WriteLine(s); } catch { }
                sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').AppendLine(s);
            }
            if (_logPath is not null)
                try { File.AppendAllText(_logPath, sb.ToString()); } catch { }
        }
    }

    private void Publish()
    {
        Text = $"掉帧 {_jankCount} 次 / 共 {_jankTotalMs / 1000:0.0}s\n" + string.Join("\n", _recent);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }
}
