using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Duxiva.ViewModels.Settings;

/// <summary>
/// 设置页里的一行。页面只是一串行（主选项 + 可折叠的「更多选项」），由 SettingsPageView 按类型套模板。
/// <see cref="VisibleWhen"/> 用于依赖项：父开关关闭时整行隐藏（如通知子类型）。
/// 值都是 Func 取自数据源（UserSettings / ThemeService / GlassSettings），数据源变化时页面调 <see cref="Refresh"/>。
/// </summary>
public abstract partial class SettingRow : ObservableObject
{
    protected SettingRow(string title, string? icon = null, string? subtitle = null)
    {
        Title = title; Icon = icon; SubtitleText = subtitle;
    }

    /// <summary>Radix 图标资源键（Rx.*），由 IconKeyConverter 解析。</summary>
    public string? Icon { get; }
    public string Title { get; }
    public string? SubtitleText { get; init; }
    public Func<string?>? SubtitleFunc { get; init; }
    public string? Subtitle => SubtitleFunc?.Invoke() ?? SubtitleText;

    public Func<bool>? VisibleWhen { get; init; }
    public bool IsVisible => VisibleWhen?.Invoke() ?? true;

    /// <summary>依赖项缩进一级，表示从属于上面的开关。</summary>
    public bool IsIndented { get; init; }

    public virtual void Refresh()
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(Subtitle));
    }
}

/// <summary>分组小标题。</summary>
public sealed class SectionRow : SettingRow
{
    public SectionRow(string title) : base(title) { }
}

/// <summary>说明文字（不可点）。</summary>
public sealed class NoteRow : SettingRow
{
    public NoteRow(string text) : base(text) { }
}

/// <summary>开关行：点整行或开关切换。</summary>
public sealed partial class ToggleRow : SettingRow
{
    private readonly Func<bool> _get;
    private readonly Action<bool> _set;

    public ToggleRow(string title, string? icon, Func<bool> get, Action<bool> set, string? subtitle = null)
        : base(title, icon, subtitle) { _get = get; _set = set; }

    public bool IsOn
    {
        get => _get();
        set { if (value != _get()) { _set(value); OnPropertyChanged(); } }
    }

    [RelayCommand] private void Toggle() => IsOn = !IsOn;

    public override void Refresh() { base.Refresh(); OnPropertyChanged(nameof(IsOn)); }
}

/// <summary>导航 / 取值行：右侧显示当前值（可空）+ 箭头，点按执行动作（打开子页或单选弹窗）。</summary>
public sealed partial class LinkRow : SettingRow
{
    private readonly Action _open;
    private readonly Func<string?>? _value;

    public LinkRow(string title, string? icon, Action open, Func<string?>? value = null, string? subtitle = null)
        : base(title, icon, subtitle) { _open = open; _value = value; }

    public string? Value => _value?.Invoke();
    public bool ShowChevron { get; init; } = true;

    [RelayCommand] private void Open() => _open();

    public override void Refresh() { base.Refresh(); OnPropertyChanged(nameof(Value)); }
}

/// <summary>单选项（整页单选，如应用语言、液态玻璃档位）。</summary>
public sealed partial class ChoiceRow : SettingRow
{
    private readonly Func<bool> _isSelected;
    private readonly Action _pick;

    public ChoiceRow(string title, Func<bool> isSelected, Action pick, string? subtitle = null)
        : base(title, null, subtitle) { _isSelected = isSelected; _pick = pick; }

    public bool IsSelected => _isSelected();

    [RelayCommand] private void Pick() => _pick();

    public override void Refresh() { base.Refresh(); OnPropertyChanged(nameof(IsSelected)); }
}
