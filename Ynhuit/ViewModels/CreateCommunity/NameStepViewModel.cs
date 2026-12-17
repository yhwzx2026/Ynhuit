using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.CreateCommunity;

/// <summary>第 3 步：为社区命名（带预览卡片和可用名称建议）。
/// 云湖规则（文档 ba/create 一节 + Murexide 输入框）：分区名最多 10 个字，不限字符集（中文也可）。
/// 查重：先查分区缓存，再调 community/search 按名字查（data.ba 精确同名即占用）；搜索失败时放行、由服务端裁决。
/// 头像：ba/create 要求真实头像 URL，不带头像服务端报 yunhu_1100——点头像圆圈选图上传（云湖图床），没选头像提交时会被拦住。
/// 建议只在有输入时出现，且只推真正可用的、从输入派生的变体；以前写死的那三个 debug 名已删掉。</summary>
public partial class NameStepViewModel : WizardStepViewModel
{
    /// <summary>云湖分区名最多 10 个字（文档 ba/create 一节；Murexide 输入框同样限 10 字）。</summary>
    public const int MaxName = 10;

    private static readonly string[] Suffixes = { "吧", "社区", "Hub", "Official" };

    private readonly Func<string, CancellationToken, Task<bool>>? _isAvailable;
    private readonly AppServices? _app;
    private int _suggestGen;

    public NameStepViewModel(Func<string, CancellationToken, Task<bool>>? isAvailable = null, AppServices? app = null)
    {
        _isAvailable = isAvailable;
        _app = app;
        Suggestions = new ObservableCollection<string>();
    }

    public override string Title => "为社区命名";
    public override string Subtitle => "最好的名称应具有描述性且清晰明了";

    [ObservableProperty]
    public partial string? Name { get; set; }

    /// <summary>板块头像的云湖图床公开地址（选图上传后填进来）；没选时为空，提交会被拦住。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    [NotifyPropertyChangedFor(nameof(HasNoAvatar))]
    public partial string AvatarUrl { get; set; } = "";

    /// <summary>头像正在上传。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickAvatarCommand))]
    public partial bool IsUploadingAvatar { get; private set; }

    public bool HasAvatar => AvatarUrl.Length > 0;
    public bool HasNoAvatar => !HasAvatar;

    /// <summary>点头像选图：IMediaPicker 选图 → IComposeService.UploadMediaAsync 上传到云湖图床，拿回公开地址当板块头像。
    /// 没接 AppServices（设计时 / 探针）时按钮不可点。</summary>
    [RelayCommand(CanExecute = nameof(CanPickAvatar))]
    private async Task PickAvatar()
    {
        if (_app?.MediaPicker is not { } picker) return;
        try
        {
            var picked = await picker.PickAsync(MediaKind.Image);
            if (picked is null) return;
            IsUploadingAvatar = true;
            try
            {
                await using var content = picked.Content;
                var up = await _app.Data.Compose.UploadMediaAsync(content, picked.FileName, picked.ContentType);
                AvatarUrl = up.Url;
            }
            finally { IsUploadingAvatar = false; }
        }
        catch (System.Exception e) { _app.ReportError(e); }
    }

    private bool CanPickAvatar() => _app?.MediaPicker is not null && !IsUploadingAvatar;

    /// <summary>从输入派生的可用名称变体（已查重）；没有输入或没有可用变体时为空。</summary>
    public ObservableCollection<string> Suggestions { get; }

    [ObservableProperty]
    public partial bool HasSuggestions { get; private set; }

    public string DisplayName => "v/" + (string.IsNullOrEmpty(Name) ? "社区名称" : Name);
    public string StatsText => "1 位访客和 1 个贡献";

    /// <summary>云湖分区名：去空格后 1–10 个字；字符集不限（中文也可），服务端做最终校验。</summary>
    public static bool IsValidName(string? name)
    {
        var n = (name ?? "").Trim();
        return n.Length is >= 1 and <= MaxName;
    }

    partial void OnNameChanged(string? value)
    {
        CanContinue = IsValidName(value);
        OnPropertyChanged(nameof(DisplayName));
        _ = RefreshSuggestionsAsync();
    }

    private async Task RefreshSuggestionsAsync()
    {
        var gen = ++_suggestGen;
        var input = (Name ?? "").Trim();
        if (input.Length == 0)
        {
            Suggestions.Clear();
            HasSuggestions = false;
            return;
        }
        // 打字时不抖：等 300ms 再查重；期间输入变了就丢弃这次结果。
        // 候选并行查重（每个未命中缓存的候选都要调一次搜索，串行要等好几个 TTFB）。
        await Task.Delay(300);
        if (gen != _suggestGen) return;
        var candidates = CandidatesFor(input).ToList();
        var results = await Task.WhenAll(candidates.Select(IsAvailableAsync));
        if (gen != _suggestGen) return;
        var found = new List<string>();
        for (var i = 0; i < candidates.Count && found.Count < 3; i++)
            if (results[i]) found.Add(candidates[i]);
        if (gen != _suggestGen) return;
        Suggestions.Clear();
        foreach (var s in found) Suggestions.Add(s);
        HasSuggestions = Suggestions.Count > 0;
    }

    private async Task<bool> IsAvailableAsync(string candidate)
    {
        if (_isAvailable is null) return true;
        try { return await _isAvailable(candidate, CancellationToken.None); }
        catch { return true; } // 查重失败不挡建议：最终由服务端裁决
    }

    /// <summary>从输入派生变体：输入 + 后缀；超 10 字、与输入相同、重复的都不要。</summary>
    private static IEnumerable<string> CandidatesFor(string input)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { input };
        foreach (var suffix in Suffixes)
        {
            var c = input + suffix;
            if (c.Length > MaxName) continue;
            if (seen.Add(c)) yield return c;
        }
    }

    [RelayCommand]
    private void UseSuggestion(string name) => Name = name;
}
