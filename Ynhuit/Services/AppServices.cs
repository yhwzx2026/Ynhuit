using System.Threading.Tasks;
using Ynhuit.Services.Data;
using Ynhuit.ViewModels.Shell;

namespace Ynhuit.Services;

/// <summary>带操作按钮的轻提示（AppServices.Toast(text, actionText, action)）。</summary>
public sealed record ToastAction(string Text, string ActionText, System.Action Action);

/// <summary>页面共用的服务集合，通过构造函数传给各 ViewModel。</summary>
public sealed class AppServices
{
    public AppServices(DataServices? data = null)
    {
        Data = data ?? DataServices.Create(AppConfig.Current);
        Tabs = new TabBarViewModel(this);
        ViewModels.Post.VoteViewModel.Gate = () => !BlockedByIncognito();   // 隐身中点赞 / 踩：不改状态，只提示
        Data.Auth.SessionChanged += (_, _) => OnSessionChanged();
        OnSessionChanged();
        if (UserSettings.PersistEnabled) BindThemePersistence();
        // 桌面启动图标随全局主题深/浅切换（Android activity-alias；其余平台无实现静默）
        Theme.Changed += (_, _) => Platform.LauncherIcon.Apply(Theme.IsDark);
        // 正文普通外链统一走 OpenUrl（读「打开链接」设置）；MarkdownView 无 AppServices 引用，走静态钩子
        Controls.MarkdownView.ExternalLinkOpener = OpenUrl;
        Platform.LauncherIcon.Apply(Theme.IsDark);
        Mcp = new LocalMcpServer(this);
        if (UserSettings.Current.McpEnabled && DevOptionsGate.IsVisible) Mcp.Start();
    }

    /// <summary>深浅色设置持久化：启动时从 settings.json 恢复，之后每次修改写回（截图工具关闭持久化时跳过，保持每个场景独立）。</summary>
    private void BindThemePersistence()
    {
        var us = UserSettings.Current;
        Theme.DarkTheme = us.DarkTheme;
        Theme.AutoDarkMode = us.AutoDarkMode;
        if (!us.AutoDarkMode) Theme.DarkMode = us.DarkMode;
        Theme.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ThemeService.AutoDarkMode): us.AutoDarkMode = Theme.AutoDarkMode; break;
                case nameof(ThemeService.DarkMode): us.DarkMode = Theme.DarkMode; break;
                case nameof(ThemeService.DarkTheme): us.DarkTheme = Theme.DarkTheme; break;
            }
        };
    }

    /// <summary>Google 登录的平台实现（Android 项目里替换成 Credential Manager 实现）。</summary>
    public Auth.IGoogleSignInProvider Google { get; set; } = new Auth.MockGoogleSignInProvider();

    /// <summary>打开外部链接（用户协议、隐私政策）；MainView 用 TopLevel.Launcher 设置。</summary>
    public System.Func<System.Uri, Task>? UriLauncher { get; set; }

    /// <summary>平台分享（Android 项目里替换成 Intent 实现）。</summary>
    public Sharing.IShareService Share { get; set; } = new Sharing.MockShareService();

    /// <summary>选择图片 / 视频（MainView 设置为 StorageMediaPicker）。</summary>
    public IMediaPicker? MediaPicker { get; set; }

    /// <summary>切到 Bots Tab 并打开某个 bot 的管理面板（参数 dxbots_ic，null = 第一个）。由 MainShellViewModel 设置。</summary>
    public System.Action<string?>? OpenBotPanel { get; set; }

    /// <summary>写剪贴板；MainView 用 TopLevel.Clipboard 设置。</summary>
    public System.Func<string, Task>? ClipboardWriter { get; set; }

    /// <summary>系统保存文件（文件名, 内容）→ 是否已保存；MainView 用 StorageProvider.SaveFilePicker 设置。</summary>
    public System.Func<string, string, Task<bool>>? FileSaver { get; set; }

    /// <summary>导出日志（开发者门控入口调用）：系统保存选择器存 .log，取消不报错。</summary>
    public async Task ExportLogAsync(bool video)
    {
        var name = $"ynhuit-{(video ? "video" : "app")}-{System.DateTime.Now:yyyyMMdd-HHmmss}.log";
        try
        {
            if (FileSaver is { } save && await save(name, App.ReadLogForExport(video)))
                Toast(Loc.T("settings.dev.logExported"));
        }
        catch (System.Exception e) { ReportError(e); }
    }

    public async Task CopyAsync(string text, string toast)
    {
        if (ClipboardWriter is { } w) { try { await w(text); } catch { } }
        Toast(toast);
    }

    /// <summary>底部轻提示（已复制链接、已保存…），MainView 显示约 2 秒。错误也走这里。</summary>
    public event System.EventHandler<string>? ToastRequested;

    public void Toast(string text) => ToastRequested?.Invoke(this, text);

    /// <summary>带操作按钮的轻提示（如「已取消保存 · 撤销」），约 4 秒；点按钮执行 action 并收起。</summary>
    public event System.EventHandler<ToastAction>? ToastActionRequested;

    /// <summary>某个会话进聊天页清了未读后触发（参数 chatId；本地乐观清零即发，不等服务端回执）；
    /// 收件箱据此立刻清掉对应行红点/计数并重刷列表与角标。</summary>
    public event System.EventHandler<string>? ConversationDismissed;

    public void NotifyConversationDismissed(string chatId) => ConversationDismissed?.Invoke(this, chatId);

    /// <summary>已关注板块集合变了（创建板块后自动关注等）：侧栏「你的社区」据此重拉，不用重启才找得到新板块。</summary>
    public event System.EventHandler? CommunitiesChanged;

    public void NotifyCommunitiesChanged() => CommunitiesChanged?.Invoke(this, System.EventArgs.Empty);

    public void Toast(string text, string actionText, System.Action action) =>
        ToastActionRequested?.Invoke(this, new ToastAction(text, actionText, action));

    /// <summary>打开普通外链：统一读设置「打开链接」。在应用程序内打开 → 推应用内 WebView 页
    /// （WebPageViewModel，标题/关闭/在浏览器打开）；在默认浏览器中打开 → 系统浏览器。
    /// 非 http(s)（mailto/tel 等）始终走系统。已定义链接（视频外部打开/仓库卡/文档原链接）
    /// 原处理不变，走 <see cref="OpenUrlExternal"/>。</summary>
    public void OpenUrl(string url)
    {
        // 云湖群聊链接（yhchat.com/group/homepage/<id> 外部形式、yhfx.jwznb.com/share 内部形式）：
        // 应用内渲染自有群分享页，不跳浏览器（2026-12-31）。
        if (GroupLinkParser.TryParse(url) is { } groupLink)
        {
            Nav.Push(new ViewModels.Inbox.GroupShareViewModel(this, groupLink));
            return;
        }
        // 粘贴/正文里的云湖帖子链接（yhchat.com/c/p/<id> 与 yunhu:// 深链）：应用内打开对应帖子
        if (PostLinkParser.TryParsePostUrl(url) is { } postId)
        {
            _ = OpenPostByIdAsync(postId);
            return;
        }
        if (!System.Uri.TryCreate(url, System.UriKind.Absolute, out var u)) return;
        if (u.Scheme is ("http" or "https") && UserSettings.Current.OpenLinks == "在应用程序内打开")   // i18n:keep 规范值
        {
            Nav.Push(new ViewModels.Shell.WebPageViewModel(this, url));
            return;
        }
        if (UriLauncher is { } l) _ = l(u);
    }

    private async Task OpenPostByIdAsync(string postId)
    {
        try
        {
            var post = await Data.Feed.GetPostAsync(postId);
            Nav.Push(new ViewModels.Post.PostDetailViewModel(this, post));
        }
        catch (System.Exception e) { ReportError(e); }
    }

    /// <summary>强制系统浏览器打开（已定义链接的原处理、应用内页的「在浏览器打开」）。</summary>
    public void OpenUrlExternal(string url)
    {
        if (System.Uri.TryCreate(url, System.UriKind.Absolute, out var u) && UriLauncher is { } l) _ = l(u);
    }

    private void OnSessionChanged()
    {
        ViewModels.Post.ModeratorRoles.Clear();   // 换账户后版主身份重新判断
        // 刚提交的 pending 属于旧账户：换账户 / 登出 / 进出隐身时清掉；只刷新 token（同账户，
        // RefreshAsync 也走 SetSession → SessionChanged）时不清——刷新不能把刚发的评论清掉。
        var nextKey = Data.Auth.IsIncognito ? "incognito" : (Data.Auth.Session?.Account?.Id ?? CurrentAccount.Id ?? "");
        if (_pendingAccountKey is not null && _pendingAccountKey != nextKey)
        {
            PendingComments.Clear();
            BoardFollowState.Clear();   // 旧账户关注态不能带到新账户（同账户刷新 token 不清）
        }
        _pendingAccountKey = nextKey;
        _meGeneration++;                          // 之前发出的 GET /me 回来时丢弃（避免旧账户资料覆盖新账户）
        if (Data.Auth.IsIncognito) CurrentAccount = IncognitoAccount;
        else if (Data.Auth.Session?.Account is { } a) CurrentAccount = a;
        if (Data.Auth.IsSignedIn) _ = RefreshMeAsync();
        _ = Tabs.RefreshInboxBadgeAsync();   // 未登录时清零
        Tabs.NotifySessionChanged();
    }

    /// <summary>后端数据（Mock 或 Http，见 Services/Data）。</summary>
    public DataServices Data { get; }

    /// <summary>从服务器拉取当前账户资料（Mock 下同步完成）。</summary>
    public async Task RefreshMeAsync()
    {
        if (Data.Auth.IsIncognito) return;
        var gen = _meGeneration;
        Models.AccountInfo me;
        try { me = await Data.Accounts.GetMeAsync(); }
        catch (System.Exception e) { if (gen == _meGeneration) ReportError(e); return; }
        // 请求期间切换了账户 / 进入隐身：这份资料已经不是当前账户的（_meGeneration 在 OnSessionChanged 里自增，足以识别切换）。
        // 注意：不要再拿名字比对来判断“是不是同一个人”——旧会话里存的可能是登录时解析失败回落的邮箱/手机号，
        // 而服务端返回的是真实昵称；名字对不上就丢弃，会让老用户永远卡在邮箱名 + 占位头像、个人主页永远不刷新。
        // （2026-12-03 修：删掉名字比对守卫，见 IMPLEMENTATION.md。）
        if (gen != _meGeneration || Data.Auth.IsIncognito) return;
        CurrentAccount = me;
    }

    private int _meGeneration;

    /// <summary>pending 归属的账户（OnSessionChanged 里比对：账户变了才清 pending，token 刷新不清）。</summary>
    private string? _pendingAccountKey;

    // ---------------- 隐身模式 ----------------

    /// <summary>隐身模式（临时未登录浏览）：不投票、不评论、不发帖，也不记录浏览历史。</summary>
    public bool IsIncognito => Data.Auth.IsIncognito;

    /// <summary>隐身时「我的」显示的占位账户（专用隐身头像）。</summary>
    public static Models.AccountInfo IncognitoAccount => new(Loc.T("drawer.incognito"), "avatar_incognito.png", 0, "", 0, 0);

    public static string IncognitoBlockedText => Loc.T("app.incognitoBlocked");

    /// <summary>需要登录身份的操作前调用：隐身中提示「退出隐身模式后可用」并返回 true（调用方直接 return）。</summary>
    public bool BlockedByIncognito()
    {
        if (!IsIncognito) return false;
        Toast(IncognitoBlockedText, Loc.T("app.exitIncognito"), ExitIncognito);
        return true;
    }

    /// <summary>浏览历史 / 最近访问：隐身中不记录（以后加历史功能时统一走这里判断）。</summary>
    public bool ShouldRecordHistory => !IsIncognito;

    public void EnterIncognito()
    {
        if (IsIncognito || !Data.Auth.IsSignedIn) return;
        Sheets.Close();
        Data.Auth.EnterIncognito();   // → MainViewModel 重建主界面（匿名请求的信息流）
        Toast(Loc.T("app.incognitoOn"));
    }

    public void ExitIncognito()
    {
        if (!IsIncognito) return;
        Sheets.Close();
        Data.Auth.ExitIncognito();    // → 原账户会话原样恢复
        Toast(Loc.T("app.incognitoOff"));
    }

    public NavigationService Nav { get; } = new();
    public SheetService Sheets { get; } = new();

    /// <summary>全局深/浅色主题。</summary>
    public ThemeService Theme { get; } = new();

    /// <summary>液态玻璃档位（全局单例，设置页绑定）。</summary>
    public GlassSettings Glass => GlassSettings.Current;

    /// <summary>刚提交、还没在服务端评论列表里确认到的评论（按 postId 存，跨帖子详情页存活）：
    /// 退出帖子重进后 10 分钟内、服务端列表还没收录时仍显示“发送中”；服务端版一出现就换真身、清除。
    /// 换账户时清空（见 OnSessionChanged）。</summary>
    public PendingCommentStore PendingComments { get; } = new();

    /// <summary>引用帖子摘要缓存（转载/引用微卡）：多张卡片引用同一原帖只拉一次，失败负缓存防重试风暴。</summary>
    public QuotedPostCache QuotedPosts { get; } = new();

    /// <summary>帖子全文缓存（信息流卡片补图）：列表预览截断的可疑卡片按 id 拉全文，同 id 只拉一次。</summary>
    public FullPostCache FullPosts { get; } = new();

    /// <summary>仓库小卡元数据缓存（详情正文 GitHub/Gitee/GitLab 裸链接）：同仓库只拉一次，失败负缓存防限流轰炸。</summary>
    public RepoMetadataCache RepoCards { get; } = new();

    /// <summary>文档嵌入卡缓存（%[Notion/FlowUs](链接)）：按链接缓存、失败负缓存、在飞去重。</summary>
    public DocEmbedCache DocCards { get; } = new();
    /// <summary>本地 MCP 服务（开发者隐藏、回环配对；开关在开发者选项里）。</summary>
    public LocalMcpServer Mcp { get; private set; } = null!;

    /// <summary>底部 Tab 栏状态。主外壳和带 Tab 栏的子页面（社区主页）共用同一个实例。</summary>
    public TabBarViewModel Tabs { get; }

    /// <summary>当前登录账户（账户切换弹窗 / 资料保存会修改它）。启动时由 MainViewModel 从 Accounts.GetMeAsync 刷新。</summary>
    public Models.AccountInfo CurrentAccount
    {
        get => _current;
        set { _current = value; CurrentAccountChanged?.Invoke(this, System.EventArgs.Empty); }
    }

    private Models.AccountInfo _current = new("", "avatar_me.png", 0, "", 0, 0);

    public event System.EventHandler? CurrentAccountChanged;

    /// <summary>后台调用失败时的统一提示出口（界面可订阅后显示 Toast）。</summary>
    public event System.EventHandler<string>? Error;

    /// <summary>投票：界面已乐观更新，这里后台提交，失败只提示。</summary>
    public async void Vote(string thingId, int dir)
    {
        if (string.IsNullOrEmpty(thingId) || IsIncognito) return;
        try { await Data.Interactions.VoteAsync(thingId, dir); }
        catch (System.Exception e) { ReportError(e); }
    }

    public void ReportError(System.Exception e)
    {
        // 报错要说出真正原因，别再只给一句通用话：
        // - ApiException 是服务端业务错误，原样显示 msg，并把服务端 code 也带上（如 yunhu_-101）；
        // - 传输层失败（PostRawBytesAsync 不包 try/catch，原样抛上来）：网络异常 / 30 秒超时分流提示；
        //   超时尤其要提醒：服务端可能已建帖，先去“我的帖子”看一眼再重试，别直接重发撞上限流；
        // - 其他才走通用兜底。所有异常的类型名 + 首行/堆栈都记进 crash.log。
        string msg;
        if (e is ApiException a)
        {
            msg = a.Message;
            if (!string.IsNullOrEmpty(a.Code)) msg += $"（{a.Code}）";
        }
        else if (e is System.Threading.Tasks.TaskCanceledException) msg = Loc.T("app.requestTimeout");
        else if (e is System.Net.Http.HttpRequestException) msg = Loc.T("app.networkError");
        else msg = Loc.T("app.genericError");
        if (IsIncognito && e is ApiException { StatusCode: 401 or 403 }) msg = IncognitoBlockedText;   // 隐身 = 匿名请求，需要登录的接口统一这样提示
        App.LogError("error", e);
        Error?.Invoke(this, msg);
        Toast(msg);
    }
}
