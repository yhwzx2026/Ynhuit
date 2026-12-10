using System;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Duxiva.Services;

/// <summary>液态玻璃效果档位（设置里可调，降低 CPU/GPU 开销）。</summary>
public enum GlassQuality
{
    /// <summary>纯半透明底色 + 细边，无模糊、无采样 —— 最省电。</summary>
    Off = 0,
    /// <summary>只有背景模糊（半分辨率），无折射。</summary>
    Low = 1,
    /// <summary>模糊 + 边缘折射（反向透镜位移图）。</summary>
    Medium = 2,
    /// <summary>折射 + 边缘色散 + 高光闪点，全分辨率。</summary>
    High = 3,
}

/// <summary>
/// 液态玻璃全局设置（单例 <see cref="Current"/>）。所有玻璃控件订阅 <see cref="Changed"/> 实时重绘。
/// 持久化到 LocalApplicationData/Duxiva/glass.json（与 session.json 同目录；手写 JSON，裁剪安全）。
/// 系统「高对比度」、平台注入的「减少透明度 / 省电模式」会自动降到 Off。
/// </summary>
public sealed partial class GlassSettings : ObservableObject
{
    private static GlassSettings? _current;
    public static GlassSettings Current => _current ??= Load();

    /// <summary>平台钩子：省电模式（Android 可设为 PowerManager.IsPowerSaveMode）。</summary>
    public static Func<bool>? PowerSaveProbe { get; set; }

    /// <summary>平台钩子：系统「减少透明度」（若平台提供）。</summary>
    public static Func<bool>? ReducedTransparencyProbe { get; set; }

    private readonly string? _path;

    private GlassSettings(string? path)
    {
        _path = path;
        if (Application.Current?.PlatformSettings is { } ps)
            ps.ColorValuesChanged += (_, _) => RaiseChanged();
    }

    /// <summary>默认档位：桌面 High，移动端 Medium。</summary>
    public static GlassQuality DefaultQuality => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ? GlassQuality.Medium : GlassQuality.High;

    [ObservableProperty] public partial GlassQuality Quality { get; set; } = DefaultQuality;

    /// <summary>跟随系统「减少透明度 / 高对比度 / 省电」自动降为 Off（默认开）。</summary>
    [ObservableProperty] public partial bool FollowSystemReduceTransparency { get; set; } = true;

    /// <summary>截图工具等关闭写盘。</summary>
    public bool PersistEnabled { get; set; } = true;

    /// <summary>系统是否要求减少透明度（高对比度 / 平台钩子 / 省电）。</summary>
    public static bool SystemWantsReducedTransparency
    {
        get
        {
            try
            {
                if (Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High) return true;
                if (ReducedTransparencyProbe?.Invoke() == true) return true;
                if (PowerSaveProbe?.Invoke() == true) return true;
            }
            catch { }
            return false;
        }
    }

    /// <summary>控件实际使用的档位。</summary>
    public GlassQuality Effective =>
        FollowSystemReduceTransparency && SystemWantsReducedTransparency ? GlassQuality.Off : Quality;

    public event EventHandler? Changed;

    /// <summary>平台状态（省电等）变化时由平台层调用。</summary>
    public void RaiseChanged()
    {
        OnPropertyChanged(nameof(Effective));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    partial void OnQualityChanged(GlassQuality value) { Save(); RaiseChanged(); }
    partial void OnFollowSystemReduceTransparencyChanged(bool value) { Save(); RaiseChanged(); }

    private static GlassSettings Load()
    {
        string? path = null;
        try { path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Duxiva", "glass.json"); } catch { }
        var s = new GlassSettings(path);
        try
        {
            if (path is not null && File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                s.PersistEnabled = false;   // 加载期间不回写
                if (root.TryGetProperty("quality", out var q) && q.TryGetInt32(out var qi) && qi is >= 0 and <= 3) s.Quality = (GlassQuality)qi;
                if (root.TryGetProperty("follow_system", out var f) && f.ValueKind is JsonValueKind.True or JsonValueKind.False) s.FollowSystemReduceTransparency = f.GetBoolean();
                s.PersistEnabled = true;
            }
        }
        catch { s.PersistEnabled = true; }
        return s;
    }

    private void Save()
    {
        if (!PersistEnabled || _path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using var fs = File.Create(_path);
            using var w = new Utf8JsonWriter(fs);
            w.WriteStartObject();
            w.WriteNumber("quality", (int)Quality);
            w.WriteBoolean("follow_system", FollowSystemReduceTransparency);
            w.WriteEndObject();
        }
        catch { /* 写盘失败只影响下次启动的默认值 */ }
    }
}
