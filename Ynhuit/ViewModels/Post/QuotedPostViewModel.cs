using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Post;

/// <summary>
/// 转载/引用帖子微卡的状态（信息流卡片与帖子详情共用，2026-12-12）。
/// 正文里的裸帖子链接（yunhu://post-detail?id=…）解析出被引用帖 id 后，
/// 按 id 拉原帖摘要填卡；拉取走 AppServices.QuotedPosts 缓存 + 在飞去重。
/// 虚拟化回收防护：每次 Update 记下当前想要的 id，异步回来时 id 对不上就丢弃，
/// 卡片被回收绑到别的帖子时绝不串卡。拉不到显示占位（可点，点开按 id 跳原帖）。
/// 服务端/Mock 直接给了 CrosspostParent 时用现成的，不发请求。
/// </summary>
public sealed partial class QuotedPostViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private string? _wantedId;
    private bool _loadStarted;

    public QuotedPostViewModel(AppServices app) => _app = app;

    /// <summary>被引用帖摘要（拉到后才有；占位态为 null）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCrosspost), nameof(CrosspostMeta), nameof(CrosspostStats),
        nameof(HasCrosspostThumb), nameof(CrosspostTitleText))]
    public partial CrosspostParent? Crosspost { get; private set; }

    /// <summary>正文里解析出的被引用帖 id；没有引用链接时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCrosspost), nameof(CrosspostTitleText))]
    public partial string? QuotedPostId { get; private set; }

    /// <summary>拉取失败（原帖已删/断网）：占位文案换成不可用，点卡仍按 id 尝试打开。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CrosspostTitleText))]
    public partial bool QuotedFailed { get; private set; }

    /// <summary>微卡是否显示：有引用链接就显示（拉取中/失败是占位态，不先藏后闪）。</summary>
    public bool HasCrosspost => QuotedPostId is not null || Crosspost is not null;
    public string CrosspostMeta => Crosspost is { } x
        ? !x.HasKnownBoard ? $"{Loc.Age(x.Age)} • {x.Author}" : $"v/{x.Subynhuit} • {Loc.Age(x.Age)} • {x.Author}"
        : "";
    public string CrosspostStats => Crosspost is { } x
        ? Loc.P("post.votes", x.Score, Format.Count(x.Score)) + " • " + Loc.P("post.comments", x.CommentCount, Format.Count(x.CommentCount))
        : "";
    public bool HasCrosspostThumb => !string.IsNullOrEmpty(Crosspost?.Thumb);
    /// <summary>卡片标题行：拉到显示原帖标题；拉取中/失败显示占位文案。</summary>
    public string CrosspostTitleText => Crosspost?.Title
        ?? Loc.T(QuotedFailed ? "post.quotedUnavailable" : "post.quotedLoading");

    /// <summary>
    /// 按当前帖子正文刷新引用状态。body 变化（详情拉到全文、编辑）时再调；
    /// 同一引用 id 不重复拉。preset 是服务端/Mock 已给的摘要，有就直接用。
    /// </summary>
    public void Update(string? selfPostId, string? body, CrosspostParent? preset)
    {
        var id = preset?.Id ?? PostLinkParser.Split(body, selfPostId).QuotedPostId;
        if (id == _wantedId)
        {
            if (preset is not null && Crosspost is null) Crosspost = preset;
            return;
        }
        _wantedId = id;
        _loadStarted = false;
        QuotedPostId = id;
        QuotedFailed = false;
        Crosspost = preset ?? (id is not null ? _app.QuotedPosts.Peek(id) : null);
        if (Crosspost is not null)
        {
            _loadStarted = true;
            if (id is not null) _ = HideIfCarrierAsync(id, Crosspost);   // 预置/缓存摘要也要过载体隐藏校验
        }
    }

    /// <summary>触发拉取（信息流卡片在视图挂载时调，详情页构造时调）；重复调只拉一次。</summary>
    public void EnsureLoaded()
    {
        if (_loadStarted || _wantedId is not { } id) return;
        _loadStarted = true;
        _ = LoadAsync(id);
    }

    private async Task LoadAsync(string id)
    {
        var parent = await _app.QuotedPosts.ResolveAsync(id,
            (pid, ct) => _app.Data.Feed.GetPostAsync(pid, ct));
        if (_wantedId != id) return;   // 卡片已被回收/正文已变：这份结果不属于当前卡，丢弃防串卡
        // 规则/介绍载体不以引用卡出现：合格载体整卡隐藏（成员伪造的作者校验不过，照常显示）
        if (parent is not null && await IsHiddenCarrierAsync(parent))
        {
            if (_wantedId != id) return;
            ScrollGate.PostWhenIdle("quoted-apply:" + id, () =>
            {
                if (_wantedId != id) return;
                Crosspost = null;
                QuotedPostId = null;
            });
            return;
        }
        // 回填会改卡高：滚动中攒到停稳再应用（触发时过了闸门不代表回来时没在滚）
        ScrollGate.PostWhenIdle("quoted-apply:" + id, () =>
        {
            if (_wantedId != id) return;
            if (parent is not null) Crosspost = parent;
            else QuotedFailed = true;
        });
    }

    private async Task HideIfCarrierAsync(string id, CrosspostParent parent)
    {
        if (!await IsHiddenCarrierAsync(parent)) return;
        if (_wantedId != id) return;
        Crosspost = null;
        QuotedPostId = null;
    }

    private async Task<bool> IsHiddenCarrierAsync(CrosspostParent parent)
    {
        var probe = new PostDto { Id = parent.Id, BaId = parent.BaId, Title = parent.Title, AuthorId = parent.AuthorId };
        if (probe.Carrier is null) return false;   // 三类载体（规则/介绍/置顶索引）引用卡全隐藏
        try { return await _app.Data.Communities.IsAuthorizedCarrierAsync(probe); }
        catch { return false; }
    }

    /// <summary>点微卡：打开原帖（视频帖进视频页）；占位态也按 id 跳，拉不到报错提示。</summary>
    [RelayCommand]
    private async Task OpenCrosspost()
    {
        var id = Crosspost?.Id ?? QuotedPostId;
        if (id is null) return;
        try
        {
            var orig = await _app.Data.Feed.GetPostAsync(id);
            if (orig.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, orig));
            else _app.Nav.Push(new PostDetailViewModel(_app, orig));
        }
        catch (Exception e) { _app.ReportError(e); }
    }
}
