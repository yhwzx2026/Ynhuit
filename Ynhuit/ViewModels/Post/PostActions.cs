using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Compose;

namespace Ynhuit.ViewModels.Post;

/// <summary>
/// 帖子菜单（⋮）和分享面板的共用逻辑：帖子详情页、信息流卡片都调这里。
/// 状态（已保存 / 已关注）直接记在 PostDto 上，卡片和详情页共享同一个对象。
/// 每个操作都调用 IInteractionService；失败回滚并提示。
/// </summary>
public static class PostActions
{
/// <summary>菜单出现的位置：三处原版的项目和顺序都不一样。</summary>
    public enum MenuContext { Detail, Feed, Video }

    /// <param name="unsave">「已保存」列表里的卡片：已保存时「取消保存」改由列表处理（移除卡片 + 撤销）。</param>
    /// <param name="hide">信息流里的卡片：「隐藏」交给列表（移除卡片 + 撤销，见 <see cref="HideFromListAsync"/>）。</param>
    public static void OpenMenu(AppServices app, PostDto p, Action? onHidden = null, MenuContext where = MenuContext.Detail, IOriginalToggle? orig = null,
        Action? unsave = null, Action? hide = null)
    {
        var s = app.Sheets;
        var ix = app.Data.Interactions;
        var items = new Dictionary<string, MenuItemViewModel>
        {
            ["copy-link"] = new(s, "copy-link", "Ph.Link", Loc.T("common.copyLink"), () => _ = CopyLinkAsync(app, p.Id, p.Permalink)),
            ["share"] = new(s, "share", "Ph.ShareFat", Loc.T("common.share"), () => OpenShare(app, p)),
            ["follow"] = new(s, "follow", p.IsFollowing ? "Ph.BellRinging" : "Ph.Bell", p.IsFollowing ? Loc.T("post.menu.unfollow") : Loc.T("post.menu.follow"),
                () => _ = ToggleAsync(app, () => p.IsFollowing, v => p.IsFollowing = v,
                    v => ix.SetFollowingAsync(p.Id, v), Loc.T("post.menu.followed"), Loc.T("post.menu.unfollowed"))),
            ["save"] = new(s, "save", p.IsSaved ? "Ph.BookmarkSimpleFill" : "Ph.BookmarkSimple", p.IsSaved ? Loc.T("common.unsave") : Loc.T("common.save"),
                () => { if (p.IsSaved && unsave is not null) unsave(); else _ = ToggleSaveAsync(app, p); }),
            ["show-original"] = new(s, "show-original", "Ph.Translate",
                orig?.IsShowingOriginal == true ? Loc.T("common.showTranslation") : where == MenuContext.Video ? Loc.T("post.menu.showOriginalVideo") : Loc.T("common.showOriginal"),
                () => { if (orig is not null) _ = orig.ToggleOriginalAsync(); }),
            ["translation"] = new(s, "translation", "Ph.GearSix", Loc.T("settings.language"), () => app.Nav.Push(Settings.SettingsPages.Language(app))),
            ["award"] = new(s, "award", "Ph.Medal", Loc.T("post.menu.award"), () => app.Sheets.Show(new AwardSheetViewModel(app, new AwardTarget(p.Id, p.AuthorId)))),
            ["copy-text"] = new(s, "copy-text", "Ph.Copy", Loc.T("common.copyText"),
                () => _ = app.CopyAsync(string.IsNullOrEmpty(p.RawBody) ? p.Title : p.Title + "\n\n" + p.RawBody, Loc.T("common.textCopied"))),
            ["hide"] = new(s, "hide", "Ph.EyeSlash", Loc.T("common.hide"),
                () => { if (hide is not null) hide(); else _ = RunAsync(app, () => ix.HidePostAsync(p.Id), Loc.T("post.hidden"), onHidden); }),
            ["block"] = new(s, "block", "Ph.Prohibit", Loc.T("common.blockAccount"),
                () => _ = RunAsync(app, () => ix.BlockUserAsync(p.Author), Loc.T("common.blocked", p.Author))),
            ["report"] = new(s, "report", "Ph.Flag", Loc.T("common.report"), () => app.Sheets.Show(new ReportSheetViewModel(app, p.Id, p.Subynhuit))),
            ["crosspost"] = new(s, "crosspost", "Ph.ArrowsClockwise", Loc.T("post.menu.crosspost"), () => Crosspost(app, p)),
            ["download"] = new(s, "download", "Ph.DownloadSimple", Loc.T("post.menu.download"), () => _ = DownloadAsync(app, p)),
            ["edit"] = new(s, "edit", "Ph.PencilSimple", Loc.T("common.edit"), () => app.Nav.Push(new CreatePostViewModel(app, p))),
            ["delete"] = new(s, "delete", "Ph.Trash", Loc.T("common.delete"), () => ConfirmDelete(app, p)),
            // 作者：PATCH /posts/{id} {nsfw} / {spoiler}（post.Handler.update）
            ["nsfw"] = new(s, "nsfw", "Ph.Warning", p.IsNsfw ? Loc.T("post.menu.unmarkNsfw") : Loc.T("post.menu.markNsfw"),
                () => _ = ToggleAsync(app, () => p.IsNsfw, v => p.IsNsfw = v,
                    v => ix.UpdatePostAsync(p.Id, new UpdatePostRequest(Nsfw: v)), Loc.T("post.menu.nsfwMarked"), Loc.T("post.menu.nsfwUnmarked"))),
            ["spoiler"] = new(s, "spoiler", "Ph.EyeSlash", p.IsSpoiler ? Loc.T("post.menu.unmarkSpoiler") : Loc.T("post.menu.markSpoiler"),
                () => _ = ToggleAsync(app, () => p.IsSpoiler, v => p.IsSpoiler = v,
                    v => ix.UpdatePostAsync(p.Id, new UpdatePostRequest(Spoiler: v)), Loc.T("post.menu.spoilerMarked"), Loc.T("post.menu.spoilerUnmarked"))),
            // 版主：POST /posts/{id}/mod（moderation.Handler.modPost）
            ["mod-approve"] = new(s, "mod-approve", "Ph.ShieldCheck", Loc.T("common.approve"), () => _ = ModPostAsync(app, p, ModActions.Approve, Loc.T("post.mod.approved"))),
            ["mod-remove"] = new(s, "mod-remove", "Ph.XCircle", Loc.T("common.remove"),
                () => app.Sheets.Show(new ConfirmSheetViewModel(app, Loc.T("post.mod.removeTitle"), Loc.T("post.mod.removeDesc"), Loc.T("common.remove"),
                    () => _ = ModPostAsync(app, p, ModActions.Remove, Loc.T("post.mod.removed"), notify: true, after: onHidden)))),
            ["mod-lock"] = new(s, "mod-lock", "Ph.Lock", p.IsLocked ? Loc.T("post.mod.unlock") : Loc.T("post.mod.lock"),
                () => _ = ModPostAsync(app, p, p.IsLocked ? ModActions.Unlock : ModActions.Lock, p.IsLocked ? Loc.T("post.mod.unlocked") : Loc.T("post.mod.locked"))),
            ["mod-pin"] = new(s, "mod-pin", "Ph.PushPin",
                Services.Data.AppConfig.Current.UseYunhu ? (p.IsStickied ? "取消置顶" : "置顶文章")
                    : p.IsStickied ? Loc.T("post.mod.unpin") : Loc.T("post.mod.pin"),
                () => _ = ModPostAsync(app, p, p.IsStickied ? ModActions.Unsticky : ModActions.Sticky, p.IsStickied ? Loc.T("post.mod.unpinned") : Loc.T("post.mod.pinned"))),
            ["mod-nsfw"] = new(s, "mod-nsfw", "Ph.Warning", p.IsNsfw ? Loc.T("post.menu.unmarkNsfw") : Loc.T("post.menu.markNsfw"),
                () => _ = ModPostAsync(app, p, p.IsNsfw ? ModActions.UnmarkNsfw : ModActions.MarkNsfw, p.IsNsfw ? Loc.T("post.menu.nsfwUnmarked") : Loc.T("post.menu.nsfwMarked"))),
            ["mod-spoiler"] = new(s, "mod-spoiler", "Ph.EyeSlash", p.IsSpoiler ? Loc.T("post.menu.unmarkSpoiler") : Loc.T("post.menu.markSpoiler"),
                () => _ = ModPostAsync(app, p, p.IsSpoiler ? ModActions.UnmarkSpoiler : ModActions.MarkSpoiler, p.IsSpoiler ? Loc.T("post.menu.spoilerUnmarked") : Loc.T("post.menu.spoilerMarked"))),
            // 移动文章（云湖 posts/post-move）：选目标板块后确认
            ["essence"] = new(s, "essence", "Ph.Medal",
                app.Data.Communities.IsPostEssence(p) ? "移出精华" : "加入精华",
                () => _ = ToggleEssenceAsync(app, p)),
            ["move-post"] = new(s, "move-post", "Ph.ArrowsDownUp", "移动文章",
                () => app.Sheets.Show(new Compose.CommunityPickerSheetViewModel(app, name =>
                    app.Sheets.Show(new ConfirmSheetViewModel(app, "确认移动", $"确认将文章移动到「v/{name}」吗？", "确认",
                        () => _ = MovePostAsync(app, p, name, onHidden)))))),
        };
        string[] order = where switch
        {
            MenuContext.Feed => ["copy-link", "share", "follow", "save", "show-original", "translation", "block", "report", "hide",
                                 "copy-text", "crosspost", "award", "download"],
            MenuContext.Video => ["copy-link", "share", "save", "show-original", "translation", "report", "block", "hide",
                                  "follow", "award", "download"],
            _ => ["copy-link", "share", "follow", "save", "show-original", "translation", "award", "copy-text", "hide",
                  "block", "report", "crosspost", "download"],
        };
        var hasMedia = p.IsVideo || !string.IsNullOrEmpty(p.Image);
        var keys = order.Where(k => k != "download" || hasMedia).ToList();
        if (IsMine(app, p))
        {
            // 作者本人：不需要屏蔽 / 举报 / 隐藏自己；「编辑」放在分享后面（链接帖没有正文，服务端不能改），「删除」放最后
            keys.RemoveAll(k => k is "block" or "report" or "hide");
            if (p.Kind != "link") keys.Insert(Math.Min(2, keys.Count), "edit");
            keys.Insert(Math.Min(p.Kind != "link" ? 3 : 2, keys.Count), "nsfw");
            keys.Insert(Math.Min(p.Kind != "link" ? 4 : 3, keys.Count), "spoiler");
            keys.Add("delete");
        }
        if (!p.IsDeleted && ModeratorRoles.IsMod(p.Subynhuit))
        {
            // 版主工具放在最后；作者本人已有 nsfw / spoiler（PATCH），不重复
            keys.AddRange(IsMine(app, p) ? ["mod-approve", "mod-remove", "mod-lock", "mod-pin"]
                                         : ["mod-approve", "mod-remove", "mod-lock", "mod-pin", "mod-nsfw", "mod-spoiler"]);

        }
        // 云湖原生置顶/移动：作者本人或板块管理员（Yhchat_MD3 canManagePost 同口径），真板块才有
        if (Services.Data.AppConfig.Current.UseYunhu && p.BaId is > 0 && (IsMine(app, p) || ModeratorRoles.IsMod(p.Subynhuit)))
        {
            if (!keys.Contains("mod-pin")) keys.Add("mod-pin");
            keys.Add("essence");
            keys.Add("move-post");
        }
        app.Sheets.Show(new ActionMenuSheetViewModel(keys.Select(k => items[k]).ToList()));
    }

    /// <summary>版主操作：POST posts/{id}/mod，成功后把服务端返回的锁定 / 置顶 / NSFW / 剧透状态写回 PostDto。</summary>
    public static async Task ModPostAsync(AppServices app, PostDto p, string action, string done, bool notify = false, Action? after = null)
    {
        try
        {
            var r = await app.Data.Moderation.ModeratePostAsync(p.Id, new ModActionRequest(action, NotifyAuthor: notify));
            p.IsLocked = r.Locked; p.IsStickied = r.Stickied; p.IsNsfw = r.Nsfw; p.IsSpoiler = r.Spoiler;
            app.Toast(done);
            after?.Invoke();
        }
        catch (Exception e) { app.ReportError(e); }
    }

    /// <summary>加入/移出精华：编辑精华索引载体正文。</summary>
    public static async Task ToggleEssenceAsync(AppServices app, PostDto p)
    {
        var target = !app.Data.Communities.IsPostEssence(p);
        try
        {
            var now = await app.Data.Communities.SetPostEssenceAsync(p, target);
            app.Toast(now ? "已加入精华" : "已移出精华");
        }
        catch (Exception e) { app.ReportError(e); }
    }

    /// <summary>移动文章：posts/post-move 成功后更新本地板块名并从原列表移除。</summary>
    public static async Task MovePostAsync(AppServices app, PostDto p, string target, Action? after = null)
    {
        try
        {
            await app.Data.Communities.MovePostAsync(p.Id, target);
            p.Subynhuit = target;
            app.Toast($"已移动到 v/{target}");
            after?.Invoke();
        }
        catch (Exception e) { app.ReportError(e); }
    }

    /// <summary>当前用户是不是作者：服务端 viewer_is_author，或作者名等于当前账户（Mock / 旧数据）。已删除的帖子不再算。</summary>
    public static bool IsMine(AppServices app, PostDto p) =>
        !p.IsDeleted && (p.IsMine || (app.CurrentAccount.Name.Length > 0 && string.Equals(p.Author, app.CurrentAccount.Name, StringComparison.OrdinalIgnoreCase)));

    /// <summary>「删除」：确认弹窗 → DELETE /posts/{id} → 本地标记已删除并广播（列表移除卡片、详情显示「[已删除]」）。</summary>
    public static void ConfirmDelete(AppServices app, PostDto p) =>
        app.Sheets.Show(new ConfirmSheetViewModel(app, Loc.T("post.deleteTitle"), Loc.T("post.deleteDesc"), Loc.T("common.delete"), () => _ = DeleteAsync(app, p)));

    public static async Task DeleteAsync(AppServices app, PostDto p)
    {
        try { await app.Data.Interactions.DeletePostAsync(p.Id); }
        catch (Exception e) { app.ReportError(e); return; }
        MarkDeleted(p);
        CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(new PostDeletedMessage(p.Id));
        app.Toast(Loc.T("post.deleted"));
    }

    /// <summary>与服务端 post.ToDTO 一致：标题「[已删除]」，正文 / 作者 / 媒体清空。</summary>
    public static void MarkDeleted(PostDto p)
    {
        p.IsDeleted = true; p.IsMine = false; p.Title = Loc.DeletedMarker; p.Body = null; p.Author = Loc.DeletedMarker;
        p.Image = null; p.Gallery = null; p.VideoFrames = null; p.VideoUrl = null;
    }

    /// <summary>编辑结果写回另一个页面持有的 PostDto（Http 下信息流和详情页可能是两个对象）。</summary>
    public static void ApplyEdit(PostDto target, PostDto edited)
    {
        if (ReferenceEquals(target, edited)) return;
        target.Body = edited.Body;
        target.IsMarkdown = edited.IsMarkdown;
        // 云湖：图片在 Markdown 正文里，改了正文要重新抽图，卡片轮播才跟着变
        if (Services.Data.AppConfig.Current.UseYunhu && !target.IsVideo)
        {
            var images = Ynhuit.Controls.MarkdownView.ExtractImageUrls(edited.Body);   // 与 YunhuMappers.ToPost 一致：不看 contentType
            target.Image = images.Count > 0 ? images[0] : null;
            target.Gallery = images.Count > 1 ? images : null;
        }
        target.IsEdited = edited.IsEdited || target.IsEdited;
        // 全文版带真板块名（详情 ba 对象/补拉已回填）时同步过来，列表版留空的头部随之补齐
        if (edited.HasKnownBoard)
        {
            target.BaId = edited.BaId;
            target.Subynhuit = edited.Subynhuit;
            target.SubynhuitIcon = edited.SubynhuitIcon;
            target.SubynhuitColor = edited.SubynhuitColor;
        }
    }

    /// <summary>「下载」：图片 / 视频保存到相册（平台层 IShareService.SaveMediaAsync）。</summary>
    public static async Task DownloadAsync(AppServices app, PostDto p)
    {
        var url = p.IsVideo ? p.VideoUrl ?? p.VideoFrames?[0] : p.Image;
        if (string.IsNullOrEmpty(url)) return;
        try { await app.Share.SaveMediaAsync(url); app.Toast(Loc.T("post.savedToGallery")); }
        catch (Exception e) { app.ReportError(e); }
    }

    /// <summary>广告卡片「⋮」菜单（原版第 17 张截图）。</summary>
    public static void OpenAdMenu(AppServices app, AdDto ad, Action? onHidden = null)
    {
        var s = app.Sheets;
        var ix = app.Data.Interactions;
        var link = ad.ClickUrl ?? "https://www.ynhuit.com";
        app.Sheets.Show(new ActionMenuSheetViewModel(
        [
            new(s, "copy-link", "Ph.Link", Loc.T("common.copyLink"), () => _ = app.CopyAsync(link, Loc.T("common.linkCopied"))),
            new(s, "share", "Ph.ShareFat", Loc.T("common.share"), () => app.Sheets.Show(new ShareSheetViewModel(app, ad.Id, ad.Text, link))),
            new(s, "copy-text", "Ph.Copy", Loc.T("common.copyText"), () => _ = app.CopyAsync(ad.Text, Loc.T("common.textCopied"))),
            new(s, "save", "Ph.BookmarkSimple", Loc.T("common.save"), () => app.Toast(Loc.T("common.saved"))),   // 广告不进服务端收藏（posts/{adId}/save 会 404），仅本地提示
            new(s, "report", "Ph.Flag", Loc.T("common.report"), () => app.Sheets.Show(new ReportSheetViewModel(app, ad.Id))),
            // 广告不是帖子（PUT posts/{adId}/hide 会 404）：只在本地移除
            new(s, "hide", "Ph.EyeSlash", Loc.T("common.hide"), () => { app.Toast(Loc.T("ad.hidden")); onHidden?.Invoke(); }),
            new(s, "about-ad", "Ph.Info", Loc.T("ad.about"), () => app.Sheets.Show(new Ads.AdPersonalizationSheetViewModel(app))),
            new(s, "premium", "Ph.ShieldStar", Loc.T("ad.tired"), () => app.OpenUrl("https://www.ynhuit.com/premium"))
            {
                Subtitle = Loc.T("ad.premiumDesc"),
            },
        ]));
    }

    public static void OpenShare(AppServices app, PostDto p) =>
        app.Sheets.Show(new ShareSheetViewModel(app, p.Id, p.Title, p.Permalink,
            () => p.IsSaved, () => _ = ToggleSaveAsync(app, p), () => Crosspost(app, p)));

    public static void Crosspost(AppServices app, PostDto p) =>
        app.Nav.Push(new CreatePostViewModel(app, attachment: ComposeAttachment.FromPost(p)));

    public static Task ToggleSaveAsync(AppServices app, PostDto p) =>
        ToggleAsync(app, () => p.IsSaved, v => p.IsSaved = v, v => app.Data.Interactions.SetSavedAsync(p.Id, v), Loc.T("common.saved"), Loc.T("common.unsaved"));

    public static async Task CopyLinkAsync(AppServices app, string thingId, string? permalink)
    {
        try
        {
            var url = !string.IsNullOrEmpty(permalink) ? permalink : (await app.Data.Interactions.GetShareLinkAsync(thingId)).Url;
            await app.CopyAsync(url, Loc.T("common.linkCopied"));
        }
        catch (Exception e) { app.ReportError(e); }
    }

    /// <summary>乐观切换：先改本地状态并提示，失败回滚。</summary>
    public static async Task ToggleAsync(AppServices app, Func<bool> get, Action<bool> set, Func<bool, Task> call, string onText, string offText)
    {
        var target = !get();
        set(target);
        app.Toast(target ? onText : offText);
        try { await call(target); }
        catch (Exception e) { set(!target); app.ReportError(e); }
    }

    /// <summary>
    /// 信息流「隐藏」：先从列表移除这一行并调 PUT posts/{id}/hide；成功后提示「撤销」，
    /// 撤销 = DELETE posts/{id}/hide 并放回原位置。失败时放回并报错。
    /// </summary>
    public static async Task HideFromListAsync(AppServices app, System.Collections.IList items, object row, string postId)
    {
        var index = items.IndexOf(row);
        if (index < 0) return;
        items.RemoveAt(index);
        try { await app.Data.Interactions.HidePostAsync(postId); }
        catch (Exception e)
        {
            if (!items.Contains(row)) items.Insert(Math.Min(index, items.Count), row);
            app.ReportError(e);
            return;
        }
        app.Toast(Loc.T("post.hidden"), Loc.T("common.undo"), () => _ = UndoHideAsync(app, items, row, index, postId));
    }

    private static async Task UndoHideAsync(AppServices app, System.Collections.IList items, object row, int index, string postId)
    {
        try { await app.Data.Interactions.UnhidePostAsync(postId); }
        catch (Exception e) { app.ReportError(e); return; }
        if (!items.Contains(row)) items.Insert(Math.Min(index, items.Count), row);
        app.Toast(Loc.T("post.unhidden"));
    }

    public static async Task RunAsync(AppServices app, Func<Task> call, string done, Action? after = null)
    {
        try { await call(); app.Toast(done); after?.Invoke(); }
        catch (Exception e) { app.ReportError(e); }
    }
}

/// <summary>
/// 当前账户在哪些社区是 owner / 版主（服务端 community viewer_role）。社区页 / 帖子详情拿到 CommunityInfo 时记下，
/// 帖子和评论「⋯」菜单据此显示版主工具。会话内缓存，切换账户时 Clear()。
/// </summary>
public static class ModeratorRoles
{
    private static readonly Dictionary<string, bool> _roles = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsMod(string? community) => community is { Length: > 0 } && _roles.TryGetValue(community, out var m) && m;

    public static void Note(CommunityInfo info) { if (!string.IsNullOrEmpty(info.Name)) _roles[info.Name] = info.IsModerator; }

    public static void Clear() => _roles.Clear();

    /// <summary>还没记过的社区：GET communities/{name} 一次（失败忽略，菜单只是不显示版主工具）。</summary>
    public static async Task EnsureAsync(AppServices app, string? community)
    {
        if (string.IsNullOrEmpty(community) || _roles.ContainsKey(community)) return;
        try { Note(await app.Data.Communities.GetCommunityAsync(community)); }
        catch { /* 离线 / 404：不显示版主工具 */ }
    }
}
