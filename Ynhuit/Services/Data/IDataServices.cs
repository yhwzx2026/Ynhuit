using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Ynhuit.Models;

namespace Ynhuit.Services.Data;

// ============================================================================
// 后端接口契约。ViewModel 只依赖这些接口；
//   Mock/  —— 本地假数据（当前默认），
//   Http/  —— 调用服务器 REST API 的实现（路径见 docs/API.md），
// 在 AppConfig 里切换，界面代码不需要改动。
// 所有方法都是异步的；失败时抛出 ApiException，由 ViewModel 显示错误/重试。
// ============================================================================

/// <summary>信息流与帖子。</summary>
public interface IFeedService
{
    /// <summary>首页信息流。cursor 为上一页返回的 NextCursor，首次传 null。sort：hot / new / top（GET feed/home?sort=），null = 服务端默认。</summary>
    Task<PagedResult<PostDto>> GetHomeFeedAsync(string? cursor = null, CancellationToken ct = default, string? sort = null);

    /// <summary>
    /// 首页磁盘缓存（冷启动先显示缓存再后台刷新）：没有缓存返回 null。默认实现没有缓存
    /// （Mock / Ynhuit Http 不用改）；云湖实现读 FeedCache。SavedAt 是缓存存盘时间，调用方据此标“旧内容”。
    /// </summary>
    Task<(PagedResult<PostDto> Page, DateTimeOffset SavedAt)?> TryGetCachedHomeFeedAsync(CancellationToken ct = default) =>
        Task.FromResult<(PagedResult<PostDto>, DateTimeOffset)?>(null);

    /// <summary>全站信息流（侧边栏「流行」= hot，「最新」= new）。GET feed/popular?sort=hot|new|top；游标绑定 sort。</summary>
    Task<PagedResult<PostDto>> GetPopularFeedAsync(string sort = "hot", string? cursor = null, CancellationToken ct = default);

    /// <summary>社区内帖子，可按 flair 过滤（null = 全部）。sort：hot / new / top（CommunitySorts）；time 只对 top 有效：
    /// hour / day / week / month / year / all（null = 服务端默认 day）。换排序要从头取（游标绑定 sort）。</summary>
    Task<PagedResult<PostDto>> GetCommunityPostsAsync(string community, string? flair = null, string? cursor = null,
                                                      string sort = "hot", string? time = null, CancellationToken ct = default);

    /// <summary>帖子详情（含正文、媒体）。</summary>
    Task<PostDto> GetPostAsync(string postId, CancellationToken ct = default);

    /// <summary>评论树。sort：best / top / new / controversial / old / qa。</summary>
    Task<List<CommentDto>> GetCommentsAsync(string postId, string sort = "best", CancellationToken ct = default);

    /// <summary>帖子详情页里插入的广告，没有则返回 null。</summary>
    Task<AdDto?> GetPostAdAsync(string postId, CancellationToken ct = default);

    /// <summary>帖子详情顶栏「搜索评论」。返回匹配的评论（扁平列表，不含回复）。</summary>
    Task<List<CommentDto>> SearchCommentsAsync(string postId, string query, CancellationToken ct = default);

    /// <summary>从通知跳到某条评论：返回从一级评论到该评论的单条链（根 → … → 目标，每层只含下一层）。
    /// 服务端 GET comments/{id}/context（祖先链）+ GET comments/{id}（目标本身）。评论不存在时 ApiException(404)。</summary>
    Task<CommentDto> GetCommentThreadAsync(string commentId, CancellationToken ct = default);

    /// <summary>「显示原内容」：帖子或评论翻译前的原文。</summary>
    Task<OriginalContent> GetOriginalAsync(string thingId, CancellationToken ct = default);

    /// <summary>我的定制信息流；community 不为空时标出该社区是否已加入（Contains）。</summary>
    Task<List<CustomFeedDto>> GetCustomFeedsAsync(string? community = null, CancellationToken ct = default);

    Task<CustomFeedDto> CreateCustomFeedAsync(CreateCustomFeedRequest request, CancellationToken ct = default);

    /// <summary>把社区加入 / 移出定制信息流。</summary>
    Task SetCustomFeedMemberAsync(string feedId, string community, bool member, CancellationToken ct = default);
}

/// <summary>社区。</summary>
public interface ICommunityService
{
    Task<CommunityInfo> GetCommunityAsync(string name, CancellationToken ct = default);

    /// <summary>按板块 id 拉资料（yunhu://alley-detail?id= 深链）。</summary>
    Task<CommunityInfo> GetCommunityByIdAsync(string id, CancellationToken ct = default);

    /// <summary>当前账户加入的社区（社区 Tab、侧边栏「你的社区」）。</summary>
    Task<List<CommunityInfo>> GetMyCommunitiesAsync(CancellationToken ct = default);

    /// <summary>官方全部板块（侧栏「全部社区」），分页；名称/头像/关注状态/成员与文章数走服务端字段。
    /// 与「你的社区」=关注列表严格区分，不拿关注占位。</summary>
    Task<PagedResult<CommunityInfo>> GetAllCommunitiesAsync(string? cursor = null, CancellationToken ct = default);

    Task SetSubscribedAsync(string name, bool subscribed, CancellationToken ct = default);

    Task SetFavoriteAsync(string name, bool favorite, CancellationToken ct = default);

    /// <summary>名称是否可用（创建社区命名步骤）。</summary>
    Task<bool> IsNameAvailableAsync(string name, CancellationToken ct = default);

    Task<CommunityInfo> CreateCommunityAsync(CreateCommunityRequest request, CancellationToken ct = default);

    /// <summary>这个分区是不是我创建的（分区所有者 → 版主工具入口显示；按 ba/list-by-create 判断）。</summary>
    Task<bool> IsMyCreatedCommunityAsync(long baId, CancellationToken ct = default);

    /// <summary>板块设置：visibleRange 0=所有人可见、1=仅所有者可见；
    /// publishAuthority 0=都可发帖评论、1=仅所有者发帖任何人评论、2=仅所有者发帖评论。要求分区所有者。</summary>
    Task SaveBaSettingsAsync(long baId, int visibleRange, int publishAuthority, CancellationToken ct = default);

    /// <summary>设 / 取消板块管理员：userLevel 2=管理员，0=普通成员。要求分区创建者。</summary>
    Task SetBaManagerAsync(long baId, string userId, int userLevel, CancellationToken ct = default);

    /// <summary>板块成员列表（要求分区管理者）：按关注顺序分页，memberName 搜昵称。</summary>
    Task<(List<BaFollower> Followers, int Total)> GetBaFollowersAsync(long baId, int size, int page, string? memberName = null, CancellationToken ct = default);

    /// <summary>「关于」页：描述、规则、小组件、版主、已安装的应用。</summary>
    Task<CommunityAbout> GetAboutAsync(string name, CancellationToken ct = default);

    // ---- 板块载体帖（云湖模式：规则/介绍/置顶存载体帖，见 Services.BoardCarrierCodec） ----
    // 默认实现 = 不支持（Mock / Ynhuit 原生后端有自己的规则/描述字段，不需要载体）。

    /// <summary>这篇是不是合格载体（识别符 + 作者是板块创建者/管理员）：深链/引用卡据此决定隐藏还是当普通帖。</summary>
    Task<bool> IsAuthorizedCarrierAsync(PostDto post, CancellationToken ct = default) =>
        Task.FromResult(false);

    /// <summary>版主工具编辑规则/介绍：取现有载体正文（Markdown）；没有载体返回 (null, "")，保存时新建。</summary>
    Task<(string? PostId, string Body)> GetCarrierForEditAsync(string name, Services.BoardCarrierType type, CancellationToken ct = default) =>
        throw new ApiException("该功能暂未开放", 501, null, "unsupported");

    /// <summary>保存规则/介绍载体（有则编辑原帖、无则新建），返回载体帖 id。</summary>
    Task<string> SaveCarrierAsync(string name, Services.BoardCarrierType type, string markdownBody, CancellationToken ct = default) =>
        throw new ApiException("该功能暂未开放", 501, null, "unsupported");

    /// <summary>移动文章到目标板块（云湖 posts/post-move）。置顶走原生 edit-sticky（IModerationService），
    /// 置顶索引载体只保留兼容读取，不再写入。</summary>
    Task MovePostAsync(string postId, string targetCommunity, CancellationToken ct = default) =>
        throw new ApiException("该功能暂未开放", 501, null, "unsupported");

    /// <summary>加入/移出精华：编辑精华索引载体正文，返回操作后是否在精华区。</summary>
    Task<bool> SetPostEssenceAsync(PostDto post, bool essence, CancellationToken ct = default) =>
        throw new ApiException("该功能暂未开放", 501, null, "unsupported");

    /// <summary>同步查某帖是否已知在精华索引里（菜单文案用）。</summary>
    bool IsPostEssence(PostDto post) => false;

    /// <summary>铃铛弹窗 / 「获取社区提醒」：all / popular / off。</summary>
    Task SetNotificationLevelAsync(string name, string level, CancellationToken ct = default);

    /// <summary>静音社区（隐藏此社区的所有内容）。</summary>
    Task SetMutedAsync(string name, bool muted, CancellationToken ct = default);

    /// <summary>「向版主发送消息」（modmail）。</summary>
    Task SendModMailAsync(string name, string subject, string body, CancellationToken ct = default);

    /// <summary>「编辑标识」：本社区可选的用户标识、当前标识、是否显示。</summary>
    Task<UserFlairOptions> GetUserFlairsAsync(string name, CancellationToken ct = default);

    Task SetUserFlairAsync(string name, string? flairId, bool showFlair, CancellationToken ct = default);
}

/// <summary>账户与个人资料。</summary>
public interface IAccountService
{
    /// <summary>本机已登录的全部账户（账户切换弹窗）。</summary>
    Task<List<AccountInfo>> GetAccountsAsync(CancellationToken ct = default);

    /// <summary>当前账户的最新资料。</summary>
    Task<AccountInfo> GetMeAsync(CancellationToken ct = default);

    Task<AccountInfo> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct = default);

    /// <summary>更换头像（kind = avatar）或横幅（kind = banner），mediaId 来自 IComposeService.UploadMediaAsync。</summary>
    Task<AccountInfo> SetProfileImageAsync(string kind, string mediaId, CancellationToken ct = default);

    /// <summary>用户发布的帖子。sort：hot / new / top / controversial；time：hour/day/week/month/year/all（top、controversial 用）；
    /// filter：all / posts / comments。</summary>
    Task<PagedResult<PostDto>> GetUserPostsAsync(string username, string sort, string? time, string filter, string? cursor = null, CancellationToken ct = default);

    /// <summary>他人（或自己）的公开主页资料。userId 有值时按 id 调 get-user（帖子/评论里带来的 senderId），不再走昵称模糊搜；
    /// 只有名字时先 home-search 解析 id。解析不到人时 ApiException(404, "user_unresolved")——只是没解析到，不等于用户不存在。</summary>
    Task<AccountInfo> GetUserAsync(string username, string? userId = null, CancellationToken ct = default);

    /// <summary>这个名字是不是当前登录用户：会话名与 GetMeAsync 解析到的真实昵称都算本人（旧会话存的可能是邮箱/手机号回落名）。</summary>
    bool IsMe(string username);

    /// <summary>用户发表的评论（GET users/{username}/comments?cursor=，新 → 旧）：每条带所在帖子的 id / 标题 / 社区。
    /// 被移除的评论只有本人能看到（服务端过滤）。</summary>
    Task<PagedResult<SearchCommentHit>> GetUserCommentsAsync(string username, string? cursor = null, CancellationToken ct = default);

    /// <summary>Ta 创建的板块（云湖 ba/list-by-create 传对方 userId）；无接口后端返回空。</summary>
    Task<List<CommunityInfo>> GetCreatedBoardsAsync(string username, string? userId = null, CancellationToken ct = default);

    /// <summary>「已保存」（仅本人）：GET me/saved?type=all|posts|comments&amp;cursor=，按保存时间新 → 旧。type 见 <see cref="SavedTypes"/>。</summary>
    Task<PagedResult<SavedItem>> GetSavedAsync(string type = SavedTypes.All, string? cursor = null, CancellationToken ct = default);

    /// <summary>「发帖数量」弹窗。</summary>
    Task<ContributionStats> GetContributionStatsAsync(string username, CancellationToken ct = default);

    /// <summary>成就页：按分类（探索 / 初来乍到 / 连续活跃天数 …）。</summary>
    Task<List<AchievementCategory>> GetAchievementsAsync(string username, CancellationToken ct = default);

    /// <summary>保存社交链接（整组替换，最多 5 个）。</summary>
    Task<AccountInfo> SetSocialLinksAsync(List<SocialLink> links, CancellationToken ct = default);
}

/// <summary>搜索。</summary>
public interface ISearchService
{
    Task<List<TrendingItem>> GetTrendingAsync(CancellationToken ct = default);
    Task<List<PopularCommunity>> GetPopularCommunitiesAsync(CancellationToken ct = default);

    /// <summary>输入联想：返回匹配的热门搜索词和社区。</summary>
    Task<SearchSuggestions> SuggestAsync(string query, CancellationToken ct = default);

    /// <summary>GET search?q&amp;type&amp;sort&amp;time&amp;community&amp;cursor。type：posts / comments / communities / users（SearchTypes）；
    /// sort：relevance / top / new；time：hour / day / week / month / year / all（null = all）。sort / time / community 只对帖子和评论有效，
    /// 社区 / 用户只能 relevance、不带 time 和 community（服务端 400）。q 为 1..100 个字符。</summary>
    Task<SearchPage> SearchAsync(string query, string type = SearchTypes.Posts, string sort = SearchSorts.Relevance, string? time = null,
        string? community = null, string? cursor = null, CancellationToken ct = default);

    /// <summary>评论 GIF 搜索；query 为空返回热门。</summary>
    Task<List<GifDto>> SearchGifsAsync(string? query, CancellationToken ct = default);
}

/// <summary>互动：投票、评论。</summary>
public interface IInteractionService
{
    /// <summary>thingId 为帖子或评论 Id；dir：1 赞 / -1 踩 / 0 取消。</summary>
    Task VoteAsync(string thingId, int dir, CancellationToken ct = default);

    /// <summary>parentId 为帖子 Id（一级评论）或评论 Id（回复）。返回服务器生成的评论。</summary>
    Task<CommentDto> SubmitCommentAsync(string postId, string? parentId, string text, CancellationToken ct = default);

    /// <summary>保存 / 取消保存帖子或评论：PUT / DELETE posts/{id}/save 或 comments/{id}/save（幂等，204）。
    /// 评论 id 按 t1_ 前缀或客户端已见过的评论区分（ApiClient.ThingPath）。</summary>
    Task SetSavedAsync(string thingId, bool saved, CancellationToken ct = default);

    /// <summary>关注帖子 / 评论：有新回复时收到通知。</summary>
    Task SetFollowingAsync(string thingId, bool following, CancellationToken ct = default);

    /// <summary>从信息流隐藏帖子：PUT posts/{id}/hide（幂等 204）。</summary>
    Task HidePostAsync(string postId, CancellationToken ct = default);

    /// <summary>取消隐藏（「撤销」）：DELETE posts/{id}/hide（幂等 204）。</summary>
    Task UnhidePostAsync(string postId, CancellationToken ct = default);

    /// <summary>编辑自己的帖子：PATCH /posts/{id}（body / nsfw / spoiler；标题不可改，链接帖不能改正文）。
    /// 返回服务端最新的帖子（edited_at → IsEdited）；不是作者 403，已删除 404。</summary>
    Task<PostDto> UpdatePostAsync(string postId, UpdatePostRequest request, CancellationToken ct = default);

    /// <summary>删除自己的帖子：DELETE /posts/{id}（幂等 204）。之后列表里不再出现，详情返回 deleted=true / 标题「[已删除]」。</summary>
    Task DeletePostAsync(string postId, CancellationToken ct = default);

    /// <summary>编辑自己的评论：PATCH /comments/{id} {"body"}，返回最新评论（Edited=true）。</summary>
    Task<CommentDto> UpdateCommentAsync(string commentId, string body, CancellationToken ct = default);

    /// <summary>删除自己的评论：DELETE /comments/{id}（幂等 204）。评论留在树里：正文「[已删除]」、作者为空，回复保留。</summary>
    Task DeleteCommentAsync(string commentId, CancellationToken ct = default);

    /// <summary>屏蔽用户。</summary>
    Task BlockUserAsync(string username, CancellationToken ct = default);

    /// <summary>举报帖子或评论。</summary>
    Task ReportAsync(string thingId, string? reason, CancellationToken ct = default);

    /// <summary>举报弹窗的原因列表（含社区规则）。</summary>
    Task<List<ReportReason>> GetReportReasonsAsync(string thingId, CancellationToken ct = default);

    /// <summary>生成分享短链（复制链接、分享至各 App 都用它）。</summary>
    Task<ShareLink> GetShareLinkAsync(string thingId, CancellationToken ct = default);

    /// <summary>奖励弹窗：可赠送的奖励和金币余额。</summary>
    Task<AwardCatalog> GetAwardsAsync(AwardTarget target, CancellationToken ct = default);

    /// <summary>赠送奖励（可附带 100 字以内的消息）。</summary>
    Task GiveAwardAsync(AwardTarget target, string awardId, string? message, CancellationToken ct = default);
}

/// <summary>发帖：上传媒体、创建帖子（含「分享为帖子」引用评论、「转载到社区」）。</summary>
public interface IComposeService
{
    Task<MediaUpload> UploadMediaAsync(System.IO.Stream content, string fileName, string contentType, CancellationToken ct = default);

    Task<PostDto> CreatePostAsync(CreatePostRequest request, CancellationToken ct = default);
}

/// <summary>Bots：主人代管自己名下的 bot（后端 /me/bots，用主人自己的登录）。
/// bot 自己调用走单独的 /bots/v1 线路（Authorization: Bot &lt;token&gt; + X-Dxbots-IC），客户端不直接使用。</summary>
public interface IBotService
{
    Task<List<BotInfo>> GetMyBotsAsync(CancellationToken ct = default);

    /// <summary>代为注册；用户名和真人共用一个命名空间，被占用时抛 ApiException(409)，超过上限 403。</summary>
    Task<BotInfo> CreateBotAsync(CreateBotRequest request, CancellationToken ct = default);

    Task<BotInfo> GetBotAsync(string dxbotsIc, CancellationToken ct = default);

    /// <summary>设置 bot 主页：显示名、简介、头像。</summary>
    Task<BotInfo> UpdateBotAsync(string dxbotsIc, UpdateBotRequest request, CancellationToken ct = default);

    /// <summary>暂停 / 恢复：status = active / suspended。</summary>
    Task<BotInfo> SetBotStatusAsync(string dxbotsIc, string status, CancellationToken ct = default);

    /// <summary>注销 bot：吊销全部 token，内容保留。</summary>
    Task DeleteBotAsync(string dxbotsIc, CancellationToken ct = default);

    Task<List<BotToken>> GetTokensAsync(string dxbotsIc, CancellationToken ct = default);

    /// <summary>签发 token；明文只在返回值里出现一次。</summary>
    Task<NewBotToken> IssueTokenAsync(string dxbotsIc, string? name, CancellationToken ct = default);

    Task RevokeTokenAsync(string dxbotsIc, string tokenId, CancellationToken ct = default);

    /// <summary>主页外观：头像、横幅、签名、自定义头衔、心情状态（PATCH me/bots/{ic}/profile，后端待实现）。
    /// 只改不为 null 的字段；签名 &gt; 500、头衔 &gt; 16、心情文字 &gt; 80 字时抛 ApiException(400)。</summary>
    Task<BotInfo> UpdateBotProfileAsync(string dxbotsIc, UpdateBotProfileRequest request, CancellationToken ct = default);

    /// <summary>「行为与权限」：活动范围 / 主板块、谁能私聊、谁能拉进社区、目录展示、@ 触发、私聊频率、免打扰（GET me/bots/{ic}/settings）。</summary>
    Task<BotSettings> GetBotSettingsAsync(string dxbotsIc, CancellationToken ct = default);

    /// <summary>PATCH me/bots/{ic}/settings：只改不为 null 的字段。取值不合法、home_only / members 缺主板块、
    /// 主板块不是自己加入的社区时抛 ApiException(400)。</summary>
    Task<BotSettings> UpdateBotSettingsAsync(string dxbotsIc, UpdateBotSettingsRequest request, CancellationToken ct = default);

    /// <summary>公开的 bot 主页（GET bots/{ic}）：任何人可看；CanChat 表示当前用户能否私聊（按 chat_policy）。</summary>
    Task<PublicBotProfile> GetPublicBotAsync(string dxbotsIc, CancellationToken ct = default);

    /// <summary>Bots 目录（GET bots?cursor=）：只含 listed = true 的 bot。</summary>
    Task<PagedResult<PublicBotProfile>> ListPublicBotsAsync(string? cursor = null, CancellationToken ct = default);
}

/// <summary>
/// 「与机器人私聊」：用户和 bot 一对一聊天，会话按 (用户, bot) 区分。主人永远可以和自己的 bot 聊；
/// 其他人能否私聊由 bot 的 chat_policy 决定（服务器校验，不允许时 403）（后端 /me/bot-chats，待实现，见 docs/API.md）。
/// 主人发的消息由服务器转交给 bot 程序；bot 的回复通过 <see cref="MessageReceived"/> 到达
/// （Mock：延迟后回一句；Http：发送后短轮询，以后换成 WebSocket 推送 bot_chat.message）。
/// </summary>
public interface IBotChatService
{
    /// <summary>会话列表，按最后一条消息时间倒序。</summary>
    Task<List<BotConversation>> ListConversationsAsync(CancellationToken ct = default);

    /// <summary>消息，新 → 旧分页：cursor = 上一页的 NextCursor（更早的消息），首次传 null。
    /// 返回的 Items 按时间正序（旧 → 新）。调用会把该会话标为已读。</summary>
    Task<PagedResult<BotChatMessage>> GetMessagesAsync(string dxbotsIc, string? cursor = null, CancellationToken ct = default);

    /// <summary>发送一条消息（≤ 2000 字），返回服务器保存的消息。bot 已暂停时抛 ApiException(409)。</summary>
    Task<BotChatMessage> SendMessageAsync(string dxbotsIc, string text, CancellationToken ct = default);

    /// <summary>收到 bot 的新消息（可能在后台线程触发，订阅方自行切回 UI 线程）。</summary>
    event System.EventHandler<BotChatMessage>? MessageReceived;
}

/// <summary>
/// 用户私信会话列表（收件箱「消息」Tab）。只接列表这一层：云湖有会话列表接口
/// （POST /v1/conversation/list），消息记录 / 发送是下一步（私信聊天界面本轮不做）。
/// </summary>
/// <summary>1v1 私聊（云湖正常私聊原样接；群聊、机器人对话、语音通话不在本接口范围）。</summary>
public interface IUserChatService
{
    /// <summary>会话列表，按最后一条消息时间倒序。</summary>
    Task<List<UserConversation>> ListConversationsAsync(CancellationToken ct = default);

    /// <summary>拉历史（list-message；beforeMsgId 为空取最新一页，翻页传最老一条的 Id；返回按 msg_seq 升序）。</summary>
    Task<PagedResult<ChatMessage>> GetMessagesAsync(string chatId, int chatType, string? beforeMsgId = null, CancellationToken ct = default);

    /// <summary>发文字 / Markdown；返回本地回显消息（Id 是客户端生成的 msg_id，服务端原样回显，靠它去重）。</summary>
    Task<ChatMessage> SendTextAsync(string chatId, int chatType, string text, int contentType = ChatContentType.Text,
        string? quoteMsgId = null, string? quoteText = null, CancellationToken ct = default);

    /// <summary>发图片（七牛上传，发帖同款流程；content.image 传 key，media 照 Murexide 填）。</summary>
    Task<ChatMessage> SendImageAsync(string chatId, int chatType, Stream content, string fileName, string contentType,
        string? quoteMsgId = null, string? quoteText = null, string? quoteImageUrl = null, CancellationToken ct = default);

    Task RecallAsync(string msgId, string chatId, int chatType, CancellationToken ct = default);
    Task RecallBatchAsync(IReadOnlyList<string> msgIds, string chatId, int chatType, CancellationToken ct = default);
    Task EditAsync(string msgId, string chatId, int chatType, string text, int contentType = ChatContentType.Text, CancellationToken ct = default);
    /// <summary>删除（仅删自己视图；云湖模式下接口未公开，暂未开放）。</summary>
    Task DeleteAsync(string msgId, string chatId, int chatType, CancellationToken ct = default);
    Task ForwardAsync(string msgId, int sourceChatType, IReadOnlyList<(string ChatId, int ChatType)> recipients, CancellationToken ct = default);
    /// <summary>会话级已读（dismiss-notification；云湖没有单条已读回执，不要设计“已读”小字）。
    /// readUpToMs = 已读到的最后一条消息时间（Unix ms），本地已读水位用它压住服务端旧未读回弹。</summary>
    Task DismissAsync(string chatId, long readUpToMs = 0, CancellationToken ct = default);

    /// <summary>群聊资料（POST /v1/group/info）：群分享页/会话右上群详情用。</summary>
    Task<GroupInfo> GetGroupInfoAsync(string groupId, CancellationToken ct = default);

    /// <summary>申请加群（POST /v1/friend/apply，chatType=2；免审核群直接进、需审核群发申请，
    /// 服务端 msg 原样抛 ApiException 给 UI 显示，不假装已加入）。</summary>
    Task JoinGroupAsync(string groupId, CancellationToken ct = default);

    /// <summary>解析 yhfx 分享链接（POST /v1/share/info {key,ts}）→ 目标会话 + 分享人。</summary>
    Task<ShareTargetInfo> ResolveShareAsync(string key, string ts, CancellationToken ct = default);

    /// <summary>生成内部（云湖客户端）分享链接（POST /v1/share/create → yhfx.jwznb.com/share?key=&amp;ts=）。</summary>
    Task<string> CreateShareLinkAsync(string chatId, int chatType, string chatName, CancellationToken ct = default);
    /// <summary>断线后按最后一条的 update_time 补拉（云湖模式下接口未公开，暂未开放）。</summary>
    Task<List<ChatMessage>> GetUpdatesAsync(string chatId, int chatType, long sinceMs, CancellationToken ct = default);

    /// <summary>保证 WebSocket 已连（有 token 时）；没登录时什么都不做，聊天只走 HTTP。</summary>
    void EnsureConnected();

    void Disconnect();

    /// <summary>实时到的消息（新消息 / 撤回 / 编辑）；调用方按 ChatId/ChatType 过滤、自己切 UI 线程。</summary>
    event EventHandler<ChatMessage>? MessageReceived;

    event EventHandler<bool>? ConnectionChanged;
}

/// <summary>
/// 收件箱通知（后端 notify 模块，第 10b 步，已实现）：GET notifications?cursor=、GET notifications/unread-count、
/// POST notifications/{id}/read、POST notifications/read-all。通知由服务端在评论 / 发帖 / 版主移除时异步生成。
/// </summary>
public interface INotificationService
{
    /// <summary>通知列表，新 → 旧；cursor 为上一页的 NextCursor，首次传 null。</summary>
    Task<PagedResult<NotificationDto>> ListAsync(string? cursor = null, CancellationToken ct = default);

    /// <summary>未读数（底部「收件箱」Tab 角标）。</summary>
    Task<UnreadCount> GetUnreadCountAsync(CancellationToken ct = default);

    /// <summary>标为已读（幂等）。</summary>
    Task MarkReadAsync(string id, CancellationToken ct = default);

    /// <summary>全部已读。upToId = 客户端看到的最新一条，之后新到的保持未读；null = 全部。返回标记的条数。</summary>
    Task<int> MarkAllReadAsync(string? upToId = null, CancellationToken ct = default);

    /// <summary>通知偏好（GET me/notification-settings）：五个键都有值，未设置过的默认 true。</summary>
    Task<NotificationSettings> GetSettingsAsync(CancellationToken ct = default);

    /// <summary>改通知偏好（PUT me/notification-settings，只发非 null 的键，至少一个）→ 改后的全部五个键。</summary>
    Task<NotificationSettings> UpdateSettingsAsync(NotificationSettings patch, CancellationToken ct = default);
}

/// <summary>
/// 版主后台（后端 moderation 模块第 11 步，已实现）：社区规则、版主队列、版主操作、封禁、版务日志。
/// 只给社区 owner / 版主，否则 ApiException(403, details.reason = not_moderator)。列表新 → 旧，cursor 为上一页 NextCursor。
/// </summary>
public interface IModerationService
{
    /// <summary>GET communities/{name}/rules：按 Position 排序（任何人可看）。</summary>
    Task<List<ModRule>> GetRulesAsync(string community, CancellationToken ct = default);

    /// <summary>PUT communities/{name}/rules：整组替换（≤ 15 条，按列表顺序重排；Id 为空 = 新规则，列表里没有的旧规则被删除）。
    /// 返回服务端保存后的规则。超过上限 / 标题为空 / applies_to 不合法时 ApiException(400)。</summary>
    Task<List<ModRule>> SetRulesAsync(string community, IReadOnlyList<ModRule> rules, CancellationToken ct = default);

    /// <summary>GET communities/{name}/modqueue?status=open|resolved&amp;kind=post|comment&amp;cursor=。kind = null 为全部。</summary>
    Task<PagedResult<ModQueueItem>> GetModQueueAsync(string community, string status = ModQueueStatus.Open, string? kind = null,
        string? cursor = null, CancellationToken ct = default);

    /// <summary>POST posts/{id}/mod {action, reason, notify_author}：返回操作后的帖子状态。不支持的动作 400；管理员移除的内容不能批准 403（admin_removed）。</summary>
    Task<ModActionResult> ModeratePostAsync(string postId, ModActionRequest request, CancellationToken ct = default);

    /// <summary>POST comments/{id}/mod：评论只支持 remove / approve / dismiss_reports。</summary>
    Task<ModActionResult> ModerateCommentAsync(string commentId, ModActionRequest request, CancellationToken ct = default);

    /// <summary>GET communities/{name}/bans?cursor=：当前有效的封禁。</summary>
    Task<PagedResult<CommunityBan>> GetBansAsync(string community, string? cursor = null, CancellationToken ct = default);

    /// <summary>PUT communities/{name}/bans/{username} {duration_days (null = 永久, ≤ 365), reason, mod_note}：封禁或修改封禁。
    /// 用户不存在 404；不能封 owner / 版主 403（target_is_moderator）。</summary>
    Task<CommunityBan> BanUserAsync(string community, string username, BanRequest request, CancellationToken ct = default);

    /// <summary>DELETE communities/{name}/bans/{username}：解封（204；没被封也是 204，幂等）。用户不存在 404。</summary>
    Task UnbanUserAsync(string community, string username, CancellationToken ct = default);

    /// <summary>GET communities/{name}/modlog?action=&amp;cursor=：版务日志；action = null 为全部（取值见 <see cref="ModActions"/>，未知值 400）。</summary>
    Task<PagedResult<ModLogEntry>> GetModLogAsync(string community, string? action = null, string? cursor = null, CancellationToken ct = default);
}

/// <summary>后端调用失败（网络 / 鉴权 / 业务错误）。</summary>
public sealed class ApiException(string message, int statusCode = 0, System.Exception? inner = null,
    string? code = null, System.Text.Json.JsonElement? details = null)
    : System.Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;
    /// <summary>服务端错误码（错误信封 error.code，如 not_found / validation_failed）；旧格式或网络错误时为 null。</summary>
    public string? Code { get; } = code;
    /// <summary>错误信封 error.details（任意 JSON 对象），没有时为 null。</summary>
    public System.Text.Json.JsonElement? Details { get; } = details;
}
