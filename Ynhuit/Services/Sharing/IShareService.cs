using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Ynhuit.Services.Sharing;

/// <summary>分享面板第一行的 App（短信、QQ、邮件、微信…）。</summary>
/// <param name="Id">平台标识（Android 为包名 / Activity，如 com.tencent.mm）。</param>
/// <param name="IconUrl">图标地址（本地资源名或网络地址）。</param>
/// <param name="Framed">true：图标外画一圈描边（透明底图标）；false：图标本身就是满圆。</param>
public sealed record ShareTarget(string Id, string Name, string IconUrl, bool Framed = false);

/// <summary>
/// 平台分享能力。Android 项目里实现：GetTargets 查询能处理 ACTION_SEND 的应用（按最近使用排序），
/// ShareToAsync 用 Intent 指定包名发送，ShareWithChooserAsync 弹系统选择器（「分享方式…」）。
/// </summary>
public interface IShareService
{
    IReadOnlyList<ShareTarget> GetTargets();
    Task ShareToAsync(ShareTarget target, string title, string url, CancellationToken ct = default);
    Task ShareWithChooserAsync(string title, string url, CancellationToken ct = default);

    /// <summary>菜单「下载」：把图片 / 视频保存到相册（Android 用 MediaStore）。</summary>
    Task SaveMediaAsync(string mediaUrl, CancellationToken ct = default);

    /// <summary>社区菜单「添加到主屏幕」：创建桌面快捷方式（Android 用 ShortcutManager.requestPinShortcut）。</summary>
    Task<bool> PinShortcutAsync(string id, string label, string? iconUrl, string deepLink, CancellationToken ct = default);
}

/// <summary>固定四个 App（短信 / QQ / 电子邮件 / 微信）。Android 没有真实现、AppServices.Share
/// 默认就是它；面板点按统一复制帖子链接（见 ShareSheetViewModel），这里的发送只写调试日志。
/// share_qq.png 是本端自绘的满圆图标（与 share_wechat.png 同风格），没有套用第三方图标库。</summary>
public sealed class MockShareService : IShareService
{
    private static ShareTarget[] Targets =>
    [
        new("sms", Loc.T("share.sms"), "share_sms.png", Framed: true),
        new("com.tencent.mobileqq", Loc.T("share.qq"), "share_qq.png"),
        new("email", Loc.T("share.email"), "share_email.png", Framed: true),
        new("com.tencent.mm", Loc.T("share.wechat"), "share_wechat.png"),
    ];

    public IReadOnlyList<ShareTarget> GetTargets() => Targets;

    public Task ShareToAsync(ShareTarget target, string title, string url, CancellationToken ct = default)
    {
        Debug.WriteLine($"[share] {target.Id}: {title} {url}");
        return Task.CompletedTask;
    }

    public Task ShareWithChooserAsync(string title, string url, CancellationToken ct = default)
    {
        Debug.WriteLine($"[share] chooser: {title} {url}");
        return Task.CompletedTask;
    }

    public Task SaveMediaAsync(string mediaUrl, CancellationToken ct = default)
    {
        Debug.WriteLine($"[share] save media: {mediaUrl}");
        return Task.CompletedTask;
    }

    public Task<bool> PinShortcutAsync(string id, string label, string? iconUrl, string deepLink, CancellationToken ct = default)
    {
        Debug.WriteLine($"[share] pin shortcut: {label} {deepLink}");
        return Task.FromResult(true);
    }
}
