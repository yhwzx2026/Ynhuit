namespace Ynhuit.Models;

/// <summary>代码仓库来源平台（帖子正文里的仓库裸链接解析结果，2026-12-13）。</summary>
public enum RepoPlatform
{
    GitHub,
    Gitee,
    GitLab,
}

/// <summary>
/// 帖子正文里的一个仓库链接（<see cref="Services.RepoLinkParser"/> 的解析结果）。
/// 只认仓库根链接 github.com/&lt;owner&gt;/&lt;repo&gt;（Gitee/GitLab 同形），
/// 详情页渲染成一张紧凑小卡（与引用帖子微卡一个量级，不是完整渲染）；
/// 信息流卡片不抽、不渲染，预览里链接照旧显示。
/// </summary>
public sealed class RepoEmbed
{
    public RepoEmbed(RepoPlatform platform, string owner, string repo, string originalUrl)
    {
        Platform = platform;
        Owner = owner;
        Repo = repo;
        OriginalUrl = originalUrl;
    }

    public RepoPlatform Platform { get; }
    public string Owner { get; }
    public string Repo { get; }
    /// <summary>正文里的原始链接（复制正文时原样保留）。</summary>
    public string OriginalUrl { get; }

    public string PlatformName => Platform switch
    {
        RepoPlatform.GitHub => "GitHub",
        RepoPlatform.Gitee => "Gitee",
        _ => "GitLab",
    };

    /// <summary>小卡左侧平台小标识的字母（现有 Phosphor 图标集里没有三家 logo，自绘色块+字母）。</summary>
    public string BadgeText => Platform switch
    {
        RepoPlatform.GitHub => "G",
        RepoPlatform.Gitee => "码",
        _ => "L",
    };

    /// <summary>平台标识色块底色：GitHub 近黑、Gitee 红、GitLab 橙（品牌色近似，深浅色下都成立）。</summary>
    public string BadgeColor => Platform switch
    {
        RepoPlatform.GitHub => "#24292F",
        RepoPlatform.Gitee => "#C71D23",
        _ => "#FC6D26",
    };

    /// <summary>owner/repo（小卡标题行）。</summary>
    public string FullName => Owner + "/" + Repo;

    /// <summary>规范仓库地址（点小卡外部打开用；去掉 www/.git/尾随斜杠/查询串）。</summary>
    public string CanonicalUrl => Platform switch
    {
        RepoPlatform.GitHub => $"https://github.com/{Owner}/{Repo}",
        RepoPlatform.Gitee => $"https://gitee.com/{Owner}/{Repo}",
        _ => $"https://gitlab.com/{Owner}/{Repo}",
    };

    /// <summary>去重/缓存键（平台 + owner/repo 小写：三家 owner/repo 都不区分大小写）。</summary>
    public string Key => Platform + ":" + FullName.ToLowerInvariant();
}

/// <summary>仓库元数据（公开 API 拉到的简介/star/语言；拉不到为 null，小卡只显示平台+owner/repo）。</summary>
public sealed record RepoMetadata(string? Description, long? Stars, string? Language);
