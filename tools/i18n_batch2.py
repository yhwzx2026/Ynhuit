#!/usr/bin/env python3
"""第 2 批：Post / Feed / Compose + Services 共用提示。一次性脚本（幂等性差，只跑一次）。"""
import json, os, re, sys
from collections import OrderedDict

ROOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "Duxiva")
I18N = os.path.join(ROOT, "Assets", "i18n")

K = OrderedDict()
def k(key, zh, en): K[key] = (zh, en)

# ── common ──
k("common.cancel", "取消", "Cancel")
k("common.delete", "删除", "Delete")
k("common.edit", "编辑", "Edit")
k("common.remove", "移除", "Remove")
k("common.approve", "批准", "Approve")
k("common.save", "保存", "Save")
k("common.unsave", "取消保存", "Unsave")
k("common.saved", "已保存", "Saved")
k("common.unsaved", "已取消保存", "Removed from saved")
k("common.share", "分享", "Share")
k("common.copyLink", "复制链接", "Copy link")
k("common.linkCopied", "已复制链接", "Link copied")
k("common.copyText", "复制文本", "Copy text")
k("common.textCopied", "已复制文本", "Text copied")
k("common.hide", "隐藏", "Hide")
k("common.report", "举报", "Report")
k("common.blockAccount", "屏蔽账户", "Block account")
k("common.blocked", "已屏蔽 m/{0}", "Blocked m/{0}")
k("common.undo", "撤销", "Undo")
k("common.deleted", "[已删除]", "[deleted]")
k("common.edited", "已编辑", "Edited")
k("common.editedSuffix", " • 已编辑", " • edited")
k("common.showTranslation", "显示翻译", "Show translation")
k("common.showOriginal", "显示原内容", "Show original")
k("common.pickerUnsupported", "当前设备不支持选择文件", "File picking isn't supported on this device")
k("common.create", "创建", "Create")
k("common.apply", "应用", "Apply")
k("common.free", "免费", "Free")
k("common.endOfList", "已经到底了", "You've reached the end")
k("common.menu", "菜单", "Menu")
k("common.subscribe", "订阅", "Join")
k("common.subscribed", "已订阅", "Joined")
# ── 相对时间（卡片上的「3 小时」）/ 计数 ──
k("time.now", "刚刚", "now")
for unit, zh, en in [("minutes", "分钟", "m"), ("hours", "小时", "h"), ("days", "天", "d"), ("months", "个月", "mo"), ("years", "年", "y")]:
    k(f"time.{unit}.one", "{0} " + zh, "{0}" + en)
    k(f"time.{unit}.other", "{0} " + zh, "{0}" + en)
k("post.votes.one", "{1} 赞", "{1} vote")
k("post.votes.other", "{1} 赞", "{1} votes")
k("post.comments.one", "{1} 评论", "{1} comment")
k("post.comments.other", "{1} 评论", "{1} comments")
k("community.members.one", "{1} 位成员", "{1} member")
k("community.members.other", "{1} 位成员", "{1} members")
# ── 帖子菜单 ──
k("post.menu.follow", "关注帖子", "Follow post")
k("post.menu.unfollow", "取消关注帖子", "Unfollow post")
k("post.menu.followed", "已关注帖子", "Following post")
k("post.menu.unfollowed", "已取消关注帖子", "Unfollowed post")
k("post.menu.showOriginalVideo", "显示原始内容", "Show original")
k("post.menu.award", "奖励此帖子", "Award this post")
k("post.menu.crosspost", "转载到社区", "Crosspost to community")
k("post.menu.download", "下载", "Download")
k("post.menu.markNsfw", "标记为 NSFW", "Mark as NSFW")
k("post.menu.unmarkNsfw", "取消 NSFW 标记", "Unmark NSFW")
k("post.menu.nsfwMarked", "已标记为 NSFW", "Marked as NSFW")
k("post.menu.nsfwUnmarked", "已取消 NSFW 标记", "NSFW mark removed")
k("post.menu.markSpoiler", "标记为剧透", "Mark as spoiler")
k("post.menu.unmarkSpoiler", "取消剧透标记", "Unmark spoiler")
k("post.menu.spoilerMarked", "已标记为剧透", "Marked as spoiler")
k("post.menu.spoilerUnmarked", "已取消剧透标记", "Spoiler mark removed")
k("post.hidden", "帖子已隐藏", "Post hidden")
k("post.unhidden", "已取消隐藏", "Post unhidden")
k("post.mod.approved", "已批准帖子", "Post approved")
k("post.mod.removeTitle", "移除帖子？", "Remove post?")
k("post.mod.removeDesc", "帖子将从社区中移除，作者会收到通知。", "The post will be removed from the community and the author will be notified.")
k("post.mod.removed", "帖子已移除", "Post removed")
k("post.mod.lock", "锁定评论", "Lock comments")
k("post.mod.unlock", "解锁评论", "Unlock comments")
k("post.mod.locked", "已锁定评论", "Comments locked")
k("post.mod.unlocked", "已解锁评论", "Comments unlocked")
k("post.mod.pin", "置顶帖子", "Pin post")
k("post.mod.unpin", "取消置顶", "Unpin post")
k("post.mod.pinned", "已置顶帖子", "Post pinned")
k("post.mod.unpinned", "已取消置顶", "Post unpinned")
k("post.deleteTitle", "删除帖子？", "Delete post?")
k("post.deleteDesc", "删除后无法恢复，评论会保留。", "This can't be undone. Comments will stay.")
k("post.deleteDescShort", "删除后无法恢复。", "This can't be undone.")
k("post.deleted", "帖子已删除", "Post deleted")
k("post.savedToGallery", "已保存到相册", "Saved to gallery")
k("ad.hidden", "广告已隐藏", "Ad hidden")
k("ad.about", "关于此广告", "About this ad")
k("ad.tired", "厌倦了广告？", "Tired of ads?")
k("ad.premiumDesc", "获取 Duxiva Premium，畅享无广告浏览体验和专属福利。立即升级。", "Get Duxiva Premium for ad-free browsing and exclusive perks. Upgrade now.")
# ── 帖子详情 / 评论 ──
k("post.commentGone", "这条评论已被删除或不可见", "This comment was deleted or isn't visible")
k("post.translate.showingOriginal", "正在显示原内容 ", "Showing original ")
k("post.translate.available", "可提供翻译 ", "Translation available ")
k("post.translate.action", "翻译", "Translate")
k("post.searchComments", "搜索评论", "Search comments")
k("post.noMatchingComments", "没有找到匹配的评论", "No matching comments")
k("comment.menu.shareAsPost", "分享为帖子", "Share as post")
k("comment.menu.follow", "关注评论", "Follow comment")
k("comment.menu.unfollow", "取消关注评论", "Unfollow comment")
k("comment.menu.followed", "已关注评论", "Following comment")
k("comment.menu.unfollowed", "已取消关注评论", "Unfollowed comment")
k("comment.menu.collapseThread", "折叠讨论串", "Collapse thread")
k("comment.mod.approved", "已批准评论", "Comment approved")
k("comment.mod.removeTitle", "移除评论？", "Remove comment?")
k("comment.mod.removeDesc", "评论将从讨论中移除，作者会收到通知。", "The comment will be removed from the discussion and the author will be notified.")
k("comment.mod.removed", "评论已移除", "Comment removed")
k("comment.editing", "正在编辑", "Editing")
k("comment.updated", "评论已更新", "Comment updated")
k("comment.deleteTitle", "删除评论？", "Delete comment?")
k("comment.deleteDesc", "删除后无法恢复，回复会保留。", "This can't be undone. Replies will stay.")
k("comment.deleted", "评论已删除", "Comment deleted")
k("comment.commenting", "正在评论", "Commenting on")
k("comment.replying", "正在回复", "Replying to")
k("comment.linkTemplate", "[链接文字](https://)", "[link text](https://)")
k("comment.searchGif", "搜索 GIF", "Search GIFs")
k("comment.noGif", "没有找到 GIF", "No GIFs found")
k("comment.joinConversation", "加入对话", "Join the conversation")
k("comment.op", " 原发帖人", " OP")
k("comment.reply", "回复", "Reply")
k("comment.sort.title", "评论排序依据", "Sort comments by")
k("comment.sort.best", "最佳", "Best")
k("comment.sort.new", "新", "New")
k("comment.sort.top", "最受欢迎", "Top")
k("comment.sort.qa", "问答", "Q&A")
k("comment.sort.controversial", "有争议", "Controversial")
k("comment.sort.old", "旧", "Old")
# ── 奖励 / 举报 / 分享 / 定制信息流 / 标识 / 翻译 ──
k("award.title", "给予奖励", "Give an award")
k("award.giveFree", "给予免费奖励", "Give free award")
k("award.give.one", "给予奖励（{0} 金币）", "Give award (1 coin)")
k("award.give.other", "给予奖励（{0} 金币）", "Give award ({0} coins)")
k("award.notEnough", "金币不足", "Not enough coins")
k("award.given", "已赠送「{0}」", "Gave \"{0}\"")
k("award.addMessage", "添加消息", "Add a message")
k("award.terms", "继续操作即表示你同意遵守我们的 ", "By continuing, you agree to our ")
k("translate.shown", "已显示翻译", "Showing translation")
k("translate.originalShown", "已显示原内容", "Showing original")
k("report.ruleDetail", "违反了 v/{0} 的某条规则", "Breaks one of v/{0}'s rules")
k("report.thanks", "感谢举报，我们会尽快处理", "Thanks for reporting. We'll look into it soon.")
k("report.intro", "感谢你帮助 Duxiva 保持安全。这条内容违反了什么？", "Thanks for helping keep Duxiva safe. What does this content break?")
k("report.submit", "提交举报", "Submit report")
k("customFeed.sheetTitle", "添加到定制信息流", "Add to custom feed")
k("customFeed.create", "创建定制信息流", "Create custom feed")
k("customFeed.namePlaceholder", "信息流名称", "Feed name")
k("customFeed.addTo", "将 v/{0} 添加到", "Add v/{0} to")
k("customFeed.added", "已添加到「{0}」", "Added to \"{0}\"")
k("customFeed.removed", "已从「{0}」移除", "Removed from \"{0}\"")
k("customFeed.created", "已创建「{0}」并添加 v/{1}", "Created \"{0}\" and added v/{1}")
k("flair.none", "无标识", "No flair")
k("flair.subtitle", "v/{0} 中的用户标识", "User flair in v/{0}")
k("flair.cleared", "已清除标识", "Flair cleared")
k("flair.updated", "标识已更新为「{0}」", "Flair updated to \"{0}\"")
k("flair.edit", "编辑标识", "Edit flair")
k("flair.show", "在此社区显示我的标识", "Show my flair in this community")
k("flair.showDesc", "标识会显示在你的帖子和评论旁边", "Your flair appears next to your posts and comments")
k("share.demoPost", "示例帖子", "Sample post")
k("share.heading", "分享至", "Share to")
k("share.shareVia", "分享方式...", "Share via...")
k("share.crosspostProfile", "转载到个人资料", "Crosspost to profile")
k("share.email", "电子邮件", "Email")
k("share.wechat", "微信", "WeChat")
# ── 信息流 ──
k("feed.searchDuxiva", "搜索 Duxiva", "Search Duxiva")
k("feed.searchIncognito", "隐身浏览中 · 搜索", "Incognito · Search")
k("feed.nsfw", "成人内容 (18+)", "Adult content (18+)")
k("feed.tapToView", "点击查看", "Tap to view")
# ── 发帖 ──
k("compose.pollOption", "选项 {0}", "Option {0}")
k("compose.post", "发帖", "Post")
k("compose.crosspostTo", "转帖到…", "Crosspost to…")
k("compose.pickCommunity", "选择社区", "Choose a community")
k("compose.titleOptional", "标题（可选，留空沿用原帖标题）", "Title (optional, keeps the original title)")
k("compose.title", "标题", "Title")
k("compose.pollEnds.one", "{0} 天后结束", "Ends in 1 day")
k("compose.pollEnds.other", "{0} 天后结束", "Ends in {0} days")
k("compose.pollDuration", "投票时长", "Poll duration")
k("compose.pollDays.one", "{0} 天", "1 day")
k("compose.pollDays.other", "{0} 天", "{0} days")
k("compose.amaOn", "已设为 AMA（问我任何问题）", "Marked as AMA (Ask Me Anything)")
k("compose.amaOff", "已取消 AMA", "AMA removed")
k("compose.published", "帖子已发布", "Post published")
k("compose.updated", "帖子已更新", "Post updated")
k("compose.discardEdit", "放弃修改？", "Discard changes?")
k("compose.discardPost", "放弃提交帖子？", "Discard post?")
k("compose.discard", "放弃", "Discard")
k("compose.titleLocked", "发布后标题无法修改，只能编辑正文", "Titles can't be changed after posting; only the body can be edited")
k("compose.crosspostHint", "转帖 · 标题可选，原帖会以卡片形式嵌入", "Crosspost · Title optional; the original post is embedded as a card")
k("compose.url", "网址", "URL")
k("compose.bodyOptional", "正文文本（可选）", "Body text (optional)")
k("compose.addOption", "添加选项", "Add option")
k("compose.uploading", "上传中…", "Uploading…")
k("compose.postTo", "发布到", "Post to")
k("compose.myProfile", "我的个人主页", "My profile")
k("compose.noCommunities", "你还没有加入任何社区", "You haven't joined any communities yet")
# ── Services 共用提示 ──
k("app.incognitoBlocked", "退出隐身模式后可用", "Available after you leave incognito mode")
k("app.exitIncognito", "退出隐身", "Exit incognito")
k("app.incognitoOn", "已进入隐身模式：不会记录浏览历史", "Incognito mode on: browsing history won't be saved")
k("app.incognitoOff", "已退出隐身模式", "Incognito mode off")
k("app.genericError", "出了点问题，请稍后重试", "Something went wrong. Please try again later.")
k("api.network", "网络连接失败，请稍后重试", "Network connection failed. Please try again later.")
k("api.requestFailed", "请求失败（{0}）", "Request failed ({0})")
k("api.uploadFailed", "上传失败（{0}）", "Upload failed ({0})")
k("api.emptyResponse", "{0} 返回空内容", "{0} returned an empty response")
k("api.badFormat", "{0} 返回的数据格式不正确", "{0} returned data in an unexpected format")
k("api.imageProcessing", "图片还在处理中，请稍后再试", "The image is still processing. Please try again shortly.")
k("api.mediaMissingId", "media 返回缺少 id", "media response is missing an id")
k("api.mediaMissingUrl", "media 返回缺少上传地址", "media response is missing an upload URL")
k("api.mediaFailed", "媒体处理失败", "Media processing failed")

# 简单字面量 → 键（只在下面列出的 C# 文件里替换）
SIMPLE = {zh: key for key, (zh, en) in K.items() if "{" not in zh and not key.endswith((".one", ".other"))}
# 同一中文多个键时指定
SIMPLE.update({"删除": "common.delete", "移除": "common.remove", "保存": "common.save", "已保存": "common.saved",
               "隐身模式": "drawer.incognito", "语言和翻译": "settings.language", "流行": "drawer.popular", "最新": "drawer.latest"})

CS_FILES_SIMPLE = [
    "ViewModels/Post/PostActions.cs", "ViewModels/Post/PostDetailViewModel.cs", "ViewModels/Post/MoreSheetsViewModels.cs",
    "ViewModels/Post/CommentSortSheetViewModel.cs", "ViewModels/Post/ShareSheetViewModel.cs", "ViewModels/Post/AwardSheetViewModel.cs",
    "ViewModels/Post/CommentComposerViewModel.cs", "ViewModels/Post/CommentViewModel.cs", "ViewModels/Post/PostEditMessages.cs",
    "ViewModels/Feed/FeedPageViewModel.cs", "ViewModels/Feed/PostCardViewModel.cs", "ViewModels/Compose/CreatePostViewModel.cs",
    "Services/AppServices.cs", "Services/Data/Http/ApiClient.cs", "Services/Data/Http/HttpServices.cs", "Services/Sharing/IShareService.cs",
]

# 先做的精确替换（插值字符串、规范值、哨兵）
EXACT = {
    "ViewModels/Post/PostActions.cs": [
        ('$"已屏蔽 m/{p.Author}"', 'Loc.T("common.blocked", p.Author)'),
        ('p.Title = "[已删除]"; p.Body = null; p.Author = "[已删除]";', 'p.Title = Loc.DeletedMarker; p.Body = null; p.Author = Loc.DeletedMarker;'),
    ],
    "ViewModels/Post/PostDetailViewModel.cs": [
        ('$"已屏蔽 m/{c.Author}"', 'Loc.T("common.blocked", c.Author)'),
        ('public string AuthorText => Author == "[已删除]" ? Author : $"m/{Author}";',
         'public string AuthorText => Author == Loc.DeletedMarker ? Loc.T("common.deleted") : $"m/{Author}";'),
        ('if (Author is "" or "[已删除]") return;', 'if (Author is "" or Loc.DeletedMarker) return;'),
        ('public string Age => _post.Age;', 'public string Age => Loc.Age(_post.Age);'),
        ('Title = post.Title;', 'Title = Loc.D(post.Title);'),
        ('Title = _post.Title;', 'Title = Loc.D(_post.Title);'),
    ],
    "ViewModels/Post/CommentViewModel.cs": [
        ('Age = dto.Age;', 'Age = Loc.Age(dto.Age);'),
        ('Body = dto.Body;', 'Body = dto.IsDeleted ? Loc.D(dto.Body) : dto.Body;'),
        ('Body = "[已删除]";\n        Author = "[已删除]";', 'Body = Loc.T("common.deleted");\n        Author = Loc.T("common.deleted");'),
        ('if (IsApp || Author is "" or "[已删除]") return;', 'if (IsApp || IsDeleted || Author is "" or Loc.DeletedMarker) return;'),
    ],
    "ViewModels/Post/AwardSheetViewModel.cs": [
        ('$"给予奖励（{Selected.Dto.Cost} 金币）"', 'Loc.P("award.give", Selected.Dto.Cost)'),
        ('$"已赠送「{a.Dto.Name}」"', 'Loc.T("award.given", a.Dto.Name)'),
    ],
    "ViewModels/Post/CommentComposerViewModel.cs": [
        ('this("正在评论", "Alienware', 'this(Loc.T("comment.commenting"), "Alienware'),
    ],
    "ViewModels/Post/CommentSortSheetViewModel.cs": [
        ('public static IReadOnlyList<(string Key, string Icon, string Text)> All { get; } =',
         'public static IReadOnlyList<(string Key, string Icon, string Text)> All =>'),
        ('("best", "Ph.RocketLaunch", "最佳")', '("best", "Ph.RocketLaunch", Loc.T("comment.sort.best"))'),
        ('("new", "Ph.ClockClockwise", "新")', '("new", "Ph.ClockClockwise", Loc.T("comment.sort.new"))'),
        ('("top", "Ph.ArrowFatLineUp", "最受欢迎")', '("top", "Ph.ArrowFatLineUp", Loc.T("comment.sort.top"))'),
        ('("qa", "Ph.ChatCircleDots", "问答")', '("qa", "Ph.ChatCircleDots", Loc.T("comment.sort.qa"))'),
        ('("controversial", "Ph.ArrowsDownUp", "有争议")', '("controversial", "Ph.ArrowsDownUp", Loc.T("comment.sort.controversial"))'),
        ('("old", "Ph.Clock", "旧")', '("old", "Ph.Clock", Loc.T("comment.sort.old"))'),
    ],
    "ViewModels/Post/MoreSheetsViewModels.cs": [
        ('$"违反了 v/{community} 的某条规则"', 'Loc.T("report.ruleDetail", community)'),
        ('$"{dto.CommunityCount} 个社区"', 'Loc.P("customFeeds.communities", dto.CommunityCount)'),
        ('$"将 v/{_community} 添加到"', 'Loc.T("customFeed.addTo", _community)'),
        ('$"已添加到「{row.Name}」"', 'Loc.T("customFeed.added", row.Name)'),
        ('$"已从「{row.Name}」移除"', 'Loc.T("customFeed.removed", row.Name)'),
        ('$"已创建「{f.Name}」并添加 v/{_community}"', 'Loc.T("customFeed.created", f.Name, _community)'),
        ('$"v/{_community} 中的用户标识"', 'Loc.T("flair.subtitle", _community)'),
        ('$"标识已更新为「{Selected.Text}」"', 'Loc.T("flair.updated", Selected.Text)'),
    ],
    "ViewModels/Feed/PostCardViewModel.cs": [
        ('public string Age => _post.IsEdited ? _post.Age + " • 已编辑" : _post.Age;',
         'public string Age => _post.IsEdited ? Loc.Age(_post.Age) + Loc.T("common.editedSuffix") : Loc.Age(_post.Age);'),
        ('$"v/{x.Subduxiva} • {x.Age} • m/{x.Author}"', '$"v/{x.Subduxiva} • {Loc.Age(x.Age)} • m/{x.Author}"'),
        ('$"{Format.Count(x.Score)} 赞 • {Format.Count(x.CommentCount)} 评论"',
         'Loc.P("post.votes", x.Score, Format.Count(x.Score)) + " • " + Loc.P("post.comments", x.CommentCount, Format.Count(x.CommentCount))'),
        ('Header = showCommunity ? "v/" + post.Subduxiva : post.Author;', 'Header = showCommunity ? "v/" + post.Subduxiva : Loc.D(post.Author);'),
        ('Title = post.Title;', 'Title = Loc.D(post.Title);'),
        ('Title = _post.Title;', 'Title = Loc.D(_post.Title);'),
    ],
    "ViewModels/Compose/CreatePostViewModel.cs": [
        ('$"选项 {Index}"', 'Loc.T("compose.pollOption", Index)'),
        ('$"{PollDays} 天后结束"', 'Loc.P("compose.pollEnds", PollDays)'),
        ('$"{d} 天"', 'Loc.P("compose.pollDays", d)'),
        ('public string Title { get; init; } = "放弃提交帖子？";', 'public string Title { get; init; } = Loc.T("compose.discardPost");'),
    ],
    "ViewModels/Compose/ComposeAttachment.cs": [
        ('Header = c.Author, Age = c.Age,', 'Header = c.Author, Age = Loc.Age(c.Age),'),
        ('Age = p.Age, Title = p.Title,', 'Age = Loc.Age(p.Age), Title = p.Title,'),
        ('MetaLine = $"v/{p.Subduxiva} • {p.Age} • m/{p.Author}"', 'MetaLine = $"v/{p.Subduxiva} • {Loc.Age(p.Age)} • m/{p.Author}"'),
    ],
    "ViewModels/Profile/ProfileLists.cs": [('public string Age => Hit.Comment.Age;', 'public string Age => Loc.Age(Hit.Comment.Age);')],
    "ViewModels/Search/SearchResultsViewModel.cs": [('public string Age => Hit.Comment.Age;', 'public string Age => Loc.Age(Hit.Comment.Age);')],
    "Services/AppServices.cs": [
        ('== "在应用程序内打开"', '== "在应用程序内打开"   // i18n:keep 规范值'),
        ('public static readonly Models.AccountInfo IncognitoAccount = new("隐身模式",', 'public static Models.AccountInfo IncognitoAccount => new(Loc.T("drawer.incognito"),'),
        ('public const string IncognitoBlockedText = "退出隐身模式后可用";', 'public static string IncognitoBlockedText => Loc.T("app.incognitoBlocked");'),
    ],
    "Services/Data/Http/ApiClient.cs": [
        ('$"请求失败（{(int)res.StatusCode}）"', 'Loc.T("api.requestFailed", (int)res.StatusCode)'),
        ('$"上传失败（{(int)res.StatusCode}）"', 'Loc.T("api.uploadFailed", (int)res.StatusCode)'),
        ('$"{path} 返回空内容"', 'Loc.T("api.emptyResponse", path)'),
        ('$"{path} 返回的数据格式不正确"', 'Loc.T("api.badFormat", path)'),
    ],
    "Services/Data/Http/ServerMappers.cs": [
        ('private const string DeletedName = "[已删除]";', 'private const string DeletedName = Loc.DeletedMarker;'),
        ('StatsLine = $"{Count(s.MemberCount)} 位成员",', 'StatsLine = Loc.P("community.members", s.MemberCount, Count(s.MemberCount)),'),
    ],
    "Services/Sharing/IShareService.cs": [
        ('private static readonly ShareTarget[] Targets =', 'private static ShareTarget[] Targets =>'),
    ],
}

# 只加 i18n:keep（规范值 / 与 Mock 一致的规范相对时间，显示时经 Loc.Age 翻译）
KEEP_LINES = {
    "Services/ContentPrefs.cs": None, "Services/ThemeService.cs": None, "Services/UserSettings.cs": None,
    "Services/Data/Http/ServerMappers.cs": None,
}

AX = {  # axaml 中文 → 键
    "给予奖励": "award.title", "免费": "common.free", "添加消息": "award.addMessage", "继续操作即表示你同意遵守我们的 ": "award.terms",
    "搜索 GIF": "comment.searchGif", "没有找到 GIF": "comment.noGif", "加入对话": "comment.joinConversation",
    " 原发帖人": "comment.op", " • 已编辑": "common.editedSuffix", "回复": "comment.reply", "取消": "common.cancel",
    "添加到定制信息流": "customFeed.sheetTitle", "创建定制信息流": "customFeed.create", "创建": "common.create", "信息流名称": "customFeed.namePlaceholder",
    "搜索评论": "post.searchComments", "已编辑": "common.edited", "没有找到匹配的评论": "post.noMatchingComments",
    "举报": "common.report", "感谢你帮助 Duxiva 保持安全。这条内容违反了什么？": "report.intro", "提交举报": "report.submit",
    "复制链接": "common.copyLink", "分享方式...": "share.shareVia", "转载到社区": "post.menu.crosspost", "转载到个人资料": "share.crosspostProfile",
    "编辑标识": "flair.edit", "在此社区显示我的标识": "flair.show", "标识会显示在你的帖子和评论旁边": "flair.showDesc", "应用": "common.apply",
    "已经到底了": "common.endOfList", "重试": "common.retry", "菜单": "common.menu", "搜索 Duxiva": "feed.searchDuxiva",
    "隐身浏览中 · 搜索": "feed.searchIncognito", "成人内容 (18+)": "feed.nsfw", "点击查看": "feed.tapToView",
    "发布到": "compose.postTo", "我的个人主页": "compose.myProfile", "你还没有加入任何社区": "compose.noCommunities",
    "发布后标题无法修改，只能编辑正文": "compose.titleLocked", "转帖 · 标题可选，原帖会以卡片形式嵌入": "compose.crosspostHint",
    "网址": "compose.url", "正文文本（可选）": "compose.bodyOptional", "添加选项": "compose.addOption", "上传中…": "compose.uploading",
    "放弃": "compose.discard",
}
AX_DIRS = ["Views/Post", "Views/Feed", "Views/Compose"]

HAN = re.compile(r"[\u3400-\u9fff]")
errors = []


def rd(p): return open(os.path.join(ROOT, p), encoding="utf-8").read()
def wr(p, s): open(os.path.join(ROOT, p), "w", encoding="utf-8").write(s)


def ensure_using(s):
    if "using Duxiva.Services;" in s or "namespace Duxiva.Services" in s: return s
    m = re.search(r"^namespace ", s, re.M)
    # 放在第一个 using 之前；没有 using 时放在 namespace 前
    m2 = re.search(r"^using ", s, re.M)
    pos = m2.start() if m2 else m.start()
    return s[:pos] + "using Duxiva.Services;\n" + s[pos:]


def str_ranges_ok(line, start):
    """粗略判断 start 不在行尾注释里。"""
    i = line.find("//")
    return i < 0 or start < i


files = sorted(set(CS_FILES_SIMPLE) | set(EXACT) | set(KEEP_LINES))
for f in files:
    s = rd(f)
    for old, new in EXACT.get(f, []):
        if old not in s: errors.append(f"{f}: 未找到 {old[:50]}"); continue
        s = s.replace(old, new)
    if f in CS_FILES_SIMPLE:
        out = []
        for line in s.split("\n"):
            if line.lstrip().startswith("//") or "i18n:keep" in line:
                out.append(line); continue
            def rep(m):
                lit = m.group(1)
                if lit in SIMPLE and str_ranges_ok(line, m.start()):
                    return f'Loc.T("{SIMPLE[lit]}")'
                return m.group(0)
            line = re.sub(r'(?<![\$@\w])"([^"\\\n]*)"', rep, line)
            out.append(line)
        s = "\n".join(out)
    if f in KEEP_LINES:
        out = []
        for line in s.split("\n"):
            code = line.split("//")[0] if not line.lstrip().startswith("///") else ""
            if re.search(r'"[^"]*[\u3400-\u9fff][^"]*"', code) and "i18n:keep" not in line and "Loc." not in code:
                line += "   // i18n:keep 规范值" if "Age" not in f else "   // i18n:keep"
            out.append(line)
        s = "\n".join(out)
    if "Loc." in s: s = ensure_using(s)
    wr(f, s)

for d in AX_DIRS:
    for fn in sorted(os.listdir(os.path.join(ROOT, d))):
        if not fn.endswith(".axaml"): continue
        p = f"{d}/{fn}"
        s = rd(p)
        orig = s
        def arep(m):
            attr, val = m.group(1), m.group(2)
            if val in AX: return f'{attr}="{{loc:Tr {AX[val]}}}"'
            if HAN.search(val): errors.append(f"{p}: 未映射 {attr}={val}")
            return m.group(0)
        s = re.sub(r'\b(Text|Content|PlaceholderText|ToolTip\.Tip|Watermark)="([^"{]*)"', arep, s)
        if s != orig:
            if 'xmlns:loc=' not in s:
                s = re.sub(r'(<\w+(?::\w+)?\s+xmlns="[^"]+")', r'\1\n             xmlns:loc="using:Duxiva.Localization"', s, count=1)
            wr(p, s)

# 词典
for name, idx in (("zh-CN.json", 0), ("en.json", 1)):
    path = os.path.join(I18N, name)
    d = json.load(open(path, encoding="utf-8"), object_pairs_hook=OrderedDict)
    for key, v in K.items():
        if key in d and d[key] != v[idx]: errors.append(f"{name}: {key} 已存在且不同")
        d.setdefault(key, v[idx])
    open(path, "w", encoding="utf-8").write(json.dumps(d, ensure_ascii=False, indent=2) + "\n")

print("\n".join(errors) or "ok")
