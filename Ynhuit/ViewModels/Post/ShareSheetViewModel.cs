using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.Services.Sharing;

namespace Ynhuit.ViewModels.Post;

/// <summary>分享面板第一行：平台 App。</summary>
public sealed partial class ShareTargetViewModel(ShareSheetViewModel owner, ShareTarget target)
{
    public string Name => target.Name;
    public string IconUrl => target.IconUrl;
    public bool Framed => target.Framed;

    [RelayCommand]
    private Task Share() => owner.ShareToAsync(target);
}

/// <summary>
/// 「分享至」面板：上排是平台 App（IShareService.GetTargets），下排是复制链接 / 分享方式… / 保存 / 转载到社区 / 转载到个人资料。
/// 链接统一由 IInteractionService.GetShareLinkAsync 生成（服务器可做短链和来源统计）。
/// </summary>
public partial class ShareSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly string _thingId;
    private readonly string _title;
    private readonly string? _permalink;
    private readonly string? _shareText;
    private readonly Action? _toggleSave;
    private readonly Action? _crosspost;

    public ShareSheetViewModel(AppServices app, string thingId, string title, string? permalink,
                               Func<bool>? isSaved = null, Action? toggleSave = null, Action? crosspost = null,
                               string? shareText = null)
    {
        _app = app;
        _thingId = thingId;
        _title = title;
        _permalink = permalink;
        _shareText = shareText;
        _toggleSave = toggleSave;
        _crosspost = crosspost;
        SaveText = isSaved?.Invoke() == true ? Loc.T("common.unsave") : Loc.T("common.save");
        Targets = app.Share.GetTargets().Select(t => new ShareTargetViewModel(this, t)).ToList();
    }

    public ShareSheetViewModel() : this(new AppServices(), "t3_demo", Loc.T("share.demoPost"), null) { }

    public IReadOnlyList<ShareTargetViewModel> Targets { get; }
    /// <summary>标题：帖子「分享至」，个人主页 / 社区「分享」。</summary>
    public string Heading { get; init; } = Loc.T("share.heading");
    public string SaveText { get; }
    public bool CanSave => _toggleSave is not null;
    public bool CanCrosspost => _crosspost is not null;

    private async Task<string?> LinkAsync()
    {
        // 板块分享给整段文案（名+介绍+深链+介绍帖落地），不是光秃秃一条链接
        if (!string.IsNullOrEmpty(_shareText)) return _shareText;
        if (!string.IsNullOrEmpty(_permalink)) return _permalink;
        try { return (await _app.Data.Interactions.GetShareLinkAsync(_thingId)).Url; }
        catch (Exception e) { _app.ReportError(e); return null; }
    }

    /// <summary>上排四项（短信 / QQ / 电子邮件 / 微信）点按都只复制帖子链接（用户 2026-12-12 定）：
    /// 没有平台发送实现，不再调 Mock 的 Debug 发送，行为与下排「复制链接」一致。</summary>
    internal async Task ShareToAsync(ShareTarget target)
    {
        _app.Sheets.Close();
        if (await LinkAsync() is { } url) await _app.CopyAsync(url, Loc.T("common.linkCopied"));
    }

    [RelayCommand]
    private async Task CopyLink()
    {
        _app.Sheets.Close();
        if (await LinkAsync() is { } url) await _app.CopyAsync(url, Loc.T("common.linkCopied"));
    }

    /// <summary>「分享方式…」：Android 没有系统选择器实现（AppServices.Share 仍是 Mock），
    /// 回落复制链接，别留死按钮；以后接上真选择器再改回 ShareWithChooserAsync。</summary>
    [RelayCommand]
    private async Task More()
    {
        _app.Sheets.Close();
        if (await LinkAsync() is { } url) await _app.CopyAsync(url, Loc.T("common.linkCopied"));
    }

    [RelayCommand]
    private void Save() { _app.Sheets.Close(); _toggleSave?.Invoke(); }

    [RelayCommand]
    private void Crosspost() { _app.Sheets.Close(); _crosspost?.Invoke(); }

    /// <summary>转载到个人资料：服务端没有个人主页社区（u_/m/），提示「该功能暂未开放」。</summary>
    [RelayCommand]
    private void CrosspostToProfile() { _app.Sheets.Close(); _app.Toast(Ynhuit.Services.Data.Http.HttpCompat.PendingMessage); }
}
