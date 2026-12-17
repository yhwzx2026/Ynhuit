using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Avalonia.Threading;

namespace Ynhuit.Services;

/// <summary>帧时间测量（开发版可选浮层，默认关）：Render 优先级的 DispatcherTimer 每 16ms 打一次节拍，
/// 主线程被长帧占住时节拍会延迟，节拍间隔直接反映卡顿（掉帧数 = 间隔 &gt;33ms 的节拍）。
/// 注意：这是 UI 线程节律探针，不是 vsync 时间戳——IRenderLoopTask 在 Avalonia 12.2.1 里是 internal，
/// 应用代码接不进去；RendererDiagnostics 也只有 DebugOverlays 与 LastLayoutPassTiming，没有帧时长。
/// 应用代码不直接调调度器实现（AndroidDispatcherImpl），收益免费，这里只测不改。</summary>
public sealed class FrameStats : INotifyPropertyChanged
{
    public static FrameStats Current { get; } = new();

    private readonly List<double> _samples = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _clock = new();
    private long _lastTickMs = -1;
    private long _lastPublishMs = -1;
    private bool _enabled;

    public FrameStats()
    {
        _timer.Tick += (_, _) => OnTick();
    }

    /// <summary>开发版开关（仅当次运行，默认关，不持久化）。</summary>
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            if (value)
            {
                _samples.Clear();
                _lastTickMs = -1;
                _lastPublishMs = -1;
                _clock.Restart();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                _clock.Stop();
                _samples.Clear();
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double Fps { get; private set; }
    public double AvgMs { get; private set; }
    public double P95Ms { get; private set; }
    public int DroppedFrames { get; private set; }

    public string Text => !IsEnabled ? ""
        : _samples.Count < 5 ? "测帧中…"
        : $"{Fps:0} fps · {AvgMs:0.0}ms · p95 {P95Ms:0.0}ms · 掉帧 {DroppedFrames}";

    private void OnTick()
    {
        var now = _clock.ElapsedMilliseconds;
        if (_lastTickMs >= 0)
        {
            var ms = now - _lastTickMs;
            // 切后台回来后的超大间隔不算（>1s 视为暂停后恢复）
            if (ms > 0 && ms < 1000)
            {
                _samples.Add(ms);
                if (_samples.Count > 120) _samples.RemoveAt(0);
            }
        }
        _lastTickMs = now;
        if (_lastPublishMs < 0 || now - _lastPublishMs >= 500) Publish(now);
    }

    private void Publish(long now)
    {
        _lastPublishMs = now;
        if (_samples.Count == 0) return;
        var sorted = _samples.OrderBy(x => x).ToList();
        AvgMs = _samples.Average();
        Fps = AvgMs > 0 ? 1000 / AvgMs : 0;
        P95Ms = sorted[(int)(sorted.Count * 0.95)];
        DroppedFrames = _samples.Count(x => x > 33.3);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
    }
}
