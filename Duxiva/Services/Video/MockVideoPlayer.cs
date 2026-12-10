using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Threading;

namespace Duxiva.Services.Video;

/// <summary>Mock 播放器：DispatcherTimer 每 100ms 推进进度，播完自动循环（Duxiva 视频默认循环）。</summary>
public partial class MockVideoPlayer : ObservableObject, IVideoPlayer
{
    private readonly DispatcherTimer _timer;
    private DateTime _last;

    public MockVideoPlayer(TimeSpan duration)
    {
        Duration = duration;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += OnTick;
    }

    public TimeSpan Duration { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    public partial TimeSpan Position { get; private set; }

    [ObservableProperty]
    public partial bool IsPlaying { get; private set; }

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    public double Progress => Duration.TotalMilliseconds <= 0 ? 0 : Position.TotalMilliseconds / Duration.TotalMilliseconds;

    public void Play()
    {
        if (IsPlaying) return;
        _last = DateTime.UtcNow;
        IsPlaying = true;
        _timer.Start();
    }

    public void Pause()
    {
        IsPlaying = false;
        _timer.Stop();
    }

    public void Seek(double progress) =>
        Position = TimeSpan.FromMilliseconds(Math.Clamp(progress, 0, 1) * Duration.TotalMilliseconds);

    /// <summary>测试 / 截图用：直接推进一段时间。</summary>
    public void Advance(TimeSpan delta)
    {
        var p = Position + delta;
        Position = p >= Duration ? TimeSpan.FromTicks(p.Ticks % Math.Max(1, Duration.Ticks)) : p;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        Advance(now - _last);
        _last = now;
    }

    public void Dispose() => Pause();
}
