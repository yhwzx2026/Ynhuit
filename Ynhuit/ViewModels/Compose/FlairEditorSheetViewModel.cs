using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Compose;

/// <summary>
/// 标识编辑（普通模式点标识按钮 / MD 模式点胶囊打开）：文字（上限 75 计数单位，汉字算 2）
/// + 万色板（官方 Avalonia.Controls.ColorPicker 的 ColorView：HSV 色盘 + 滑杆 + hex）
/// + 最近用色。确认后回填发帖页标识状态，发布时零宽编码藏正文头，明文不发。
/// </summary>
public partial class FlairEditorSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action<PostFlair?> _done;

    public FlairEditorSheetViewModel(AppServices app, PostFlair? current, Action<PostFlair?> done)
    {
        _app = app;
        _done = done;
        HasCurrent = current is not null;
        Text = current?.Text ?? "";
        Color = current is { } f ? Avalonia.Media.Color.FromRgb(f.R, f.G, f.B)
                                 : Avalonia.Media.Color.FromRgb(0x22, 0xD3, 0x6B);
        RecentColors = UserSettings.Current.FlairRecentColors
            .Select(h => new RecentColor(h)).ToList();
    }

    public FlairEditorSheetViewModel() : this(new AppServices(), null, _ => { }) { }

    public bool HasCurrent { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(CanConfirm), nameof(PreviewText))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewBrush), nameof(PreviewForeground))]
    public partial Color Color { get; set; }

    /// <summary>计数器：汉字算 2、字母算 1，上限 75。</summary>
    public string CountText => $"{FlairCodec.CountedLength(Text?.Trim())}/{FlairCodec.MaxTextLength}";
    public bool CanConfirm => FlairCodec.IsValidText(Text);
    public string PreviewText => string.IsNullOrWhiteSpace(Text) ? Loc.T("compose.flairPreview") : Text.Trim();
    public IBrush PreviewBrush => new SolidColorBrush(Color);
    public IBrush PreviewForeground => FlairCodec.PreferDarkText(Color.R, Color.G, Color.B) ? Brushes.Black : Brushes.White;

    public List<RecentColor> RecentColors { get; }
    public bool HasRecent => RecentColors.Count > 0;

    [RelayCommand]
    private void PickRecent(RecentColor c)
    {
        var (r, g, b) = FlairCodec.ParseHex(c.Hex);
        Color = Avalonia.Media.Color.FromRgb(r, g, b);
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        var flair = new PostFlair(Text.Trim(), Color.R, Color.G, Color.B);
        var recent = UserSettings.Current.FlairRecentColors;
        recent.RemoveAll(h => string.Equals(h, flair.Hex, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, flair.Hex);
        UserSettings.Current.FlairRecentColors = recent.Take(8).ToList();
        _app.Sheets.Close();
        _done(flair);
    }

    [RelayCommand]
    private void Remove()
    {
        _app.Sheets.Close();
        _done(null);
    }

    [RelayCommand]
    private void Cancel() => _app.Sheets.Close();
}

public sealed class RecentColor(string hex)
{
    public string Hex { get; } = hex;
    public IBrush Brush => new SolidColorBrush(Avalonia.Media.Color.Parse(Hex));
}
