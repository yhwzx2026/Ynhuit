using Ynhuit.Services.Auth;
using Ynhuit.Services.Data.Http;
using Ynhuit.Services.Data.Mock;

namespace Ynhuit.Services.Data;

/// <summary>数据服务集合（AppServices.Data），按 AppConfig 选择 Mock 或 Http 实现。</summary>
public sealed class DataServices
{
    public DataServices(IAuthService auth, IFeedService feed, ICommunityService communities, IAccountService accounts,
        ISearchService search, IInteractionService interactions, IComposeService compose, IBotService bots, IBotChatService botChats,
        INotificationService notifications, IModerationService moderation, IUserChatService userChats)
    {
        Moderation = moderation;
        Notifications = notifications;
        Bots = bots;
        BotChats = botChats;
        UserChats = userChats;
        Compose = compose;
        Auth = auth;
        Feed = feed;
        Communities = communities;
        Accounts = accounts;
        Search = search;
        Interactions = interactions;
    }

    /// <summary>登录 / 注册 / 会话。</summary>
    public IAuthService Auth { get; }
    public IFeedService Feed { get; }
    public ICommunityService Communities { get; }
    public IAccountService Accounts { get; }
    public ISearchService Search { get; }
    public IInteractionService Interactions { get; }
    /// <summary>发帖 / 上传媒体。</summary>
    public IComposeService Compose { get; }
    /// <summary>我的 Bots（主人代管）。</summary>
    public IBotService Bots { get; }
    /// <summary>与自己的 bot 私聊。</summary>
    public IBotChatService BotChats { get; }
    /// <summary>用户私信会话列表（收件箱「消息」Tab；不是 bot 会话）。</summary>
    public IUserChatService UserChats { get; }
    /// <summary>收件箱通知。</summary>
    public INotificationService Notifications { get; }
    /// <summary>版主后台：规则、队列、操作、封禁、日志。</summary>
    public IModerationService Moderation { get; }
    /// <summary>云湖模式的共享客户端（API 密钥等云湖专有接口）；非云湖模式 null。</summary>
    public YunhuApiClient? Yunhu { get; set; }

    /// <param name="sessions">会话存储；默认 Mock 用内存、Http 用本地文件。</param>
    public static DataServices Create(AppConfig config, ISessionStore? sessions = null)
    {
        // UseYunhu 与 UseMock 互斥：云湖模式开启时绝不能落到 Mock（否则全是样例数据）。
        if (config.UseMock && !config.UseYunhu)
        {
            var store = new MockStore(config.MockLatencyMs);
            var mem = sessions ?? new MemorySessionStore();
            if (config.MockSignedIn && mem.Load() is null)
                mem.Save(new Models.AuthSession { AccessToken = "mock-access", RefreshToken = "mock-refresh", Account = store.Me });
            var auth = new MockAuthService(mem, () => store.Me, config.MockLatencyMs, a => store.Me = a);
            return new DataServices(auth, new MockFeedService(store), new MockCommunityService(store),
                new MockAccountService(store), new MockSearchService(store), new MockInteractionService(store), new MockComposeService(store), new MockOwnedBotService(store), new MockBotChatService(store, config.MockBotReplyMs),
                new MockNotificationService(store), new MockModerationService(store), new MockUserChatService(store));
        }

        System.Net.Http.HttpMessageHandler? Handler() =>
            config.UseSystemProxy ? null : new System.Net.Http.HttpClientHandler { UseProxy = false };
        if (config.UseYunhu)
        {
            // 云湖模式（Ynhuit）：一个 YunhuApiClient 全应用共用，token 由 YunhuAuthService 从会话同步进来；
            // 会话默认存本地文件（FileSessionStore），和 Ynhuit Http 一样。Mock / Ynhuit Http 两档不受影响。
            // ApiBaseUrl 没指到云湖 host 时（比如还留着 Ynhuit 占位地址）用客户端默认的 chat-go.jwzhd.com。
            var baseUrl = config.ApiBaseUrl.Contains("jwzhd.com", System.StringComparison.OrdinalIgnoreCase) ? config.ApiBaseUrl : null;
            var yunhu = new YunhuApiClient(baseUrl, config.UseSystemProxy);
            var yunhuAuth = new Auth.YunhuAuthService(yunhu, sessions ?? new FileSessionStore());
            return new DataServices(yunhuAuth, new YunhuFeedService(yunhu), new YunhuCommunityService(yunhu),
                new YunhuAccountService(yunhu, yunhuAuth), new YunhuSearchService(yunhu), new YunhuInteractionService(yunhu), new YunhuComposeService(yunhu),
                new YunhuPendingBotService(), new YunhuPendingBotChatService(), new YunhuPendingNotificationService(), new YunhuModerationService(yunhu), new YunhuUserChatService(yunhu))
            { Yunhu = yunhu };
        }
        // 登录接口用不带 Token 的客户端；业务接口用 auth 作为 Token 来源（过期 / 401 自动刷新）
        var httpAuth = new HttpAuthService(new ApiClient(config.ApiBaseUrl, new StaticTokenProvider(null), Handler()),
            sessions ?? new FileSessionStore());
        var api = new ApiClient(config.ApiBaseUrl, httpAuth, Handler());
        return new DataServices(httpAuth, new HttpFeedService(api), new HttpCommunityService(api),
            new HttpAccountService(api), new HttpSearchService(api), new HttpInteractionService(api), new HttpComposeService(api), new HttpBotService(api), new HttpBotChatService(api),
            new HttpNotificationService(api), new HttpModerationService(api), new HttpPendingUserChatService());
    }
}
