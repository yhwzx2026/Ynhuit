using System;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Feed;

/// <summary>信息流 / 社区页里的帖子卡片。点击进入帖子详情。所有文字、图片都来自 PostDto（后端数据）。</summary>
public partial class PostCardViewModel : ViewModelBase, IOriginalToggle
{
    private readonly AppServices _app;
    private readonly PostDto _post;
    /// <summary>调用方原本要不要显示社区（菜单上下文用它，默认主板块改作者头部不改变菜单）。</summary>
    private readonly bool _menuShowCommunity;

    public PostCardViewModel(AppServices app, PostDto post, bool showCommunity)
    {
        _app = app;
        _post = post;
        _menuShowCommunity = showCommunity;
        // 云湖默认主板块（baId=0）或板块名还没查到：不显示板块头像/v/名字，
        // 改走作者头部（和社区页卡片同款）；补拉到真名经 BoardResolvedMessage 回填切换。
        ShowCommunity = showCommunity && post.HasKnownBoard;
        IsCompact = ContentPrefs.CompactByDefault;          // 设置 › 默认视图
        IsMediaBlurred = ContentPrefs.BlurMedia(post);     // 设置 › 虚化成人图像和媒体
        Header = ShowCommunity ? "v/" + post.Subynhuit : Loc.D(post.Author);
        Initial = Header.Length == 0 ? "?" : (ShowCommunity && Header.Length > 2 ? Header[2..] : Header)[..1].ToUpperInvariant();
        CommentText = Format.Count(post.CommentCount);
        IconBrush = SolidColorBrush.Parse(ShowCommunity ? post.SubynhuitColor ?? "#8BA2AD" : Services.Data.Http.ServerMappers.AvatarColor(post.Author));
        Vote = new VoteViewModel(post.Score, VoteViewModel.FromDir(post.MyVote),
            dir => { post.MyVote = dir; post.Score = Vote.Score; app.Vote(post.Id, dir); }, post.Id);
        Title = Loc.D(post.Title);
        Quoted = new QuotedPostViewModel(app);
        Quoted.PropertyChanged += (_, e) =>
        {
            OnPropertyChanged(nameof(Crosspost)); OnPropertyChanged(nameof(HasCrosspost));
            OnPropertyChanged(nameof(CrosspostMeta)); OnPropertyChanged(nameof(CrosspostStats));
            OnPropertyChanged(nameof(HasCrosspostThumb)); OnPropertyChanged(nameof(CrosspostTitleText));
            // 引用链接有无决定卡片类型（正文行预算 6/3 行），变了要重算高度与快照
            if (e.PropertyName == nameof(QuotedPostViewModel.QuotedPostId)) NotifyCardShapeChanged();
        };
        Body = post.BodyNoFlair;
        Quoted.Update(post.Id, Body, post.CrosspostParent);
        IsMarkdown = post.IsMarkdown;
        _orig = new OriginalTextState(app, post.Id, post.Title, post.BodyNoFlair, (t, b) => { Title = t ?? ""; Body = b; OnPropertyChanged(nameof(IsShowingOriginal)); });
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, PostEditedMessage>(bus, this, (r, m) => r.OnEdited(m.Post));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, PostDeletedMessage>(bus, this, (r, m) => r.OnDeleted(m.PostId));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, PostVoteChangedMessage>(bus, this, (r, m) => r.OnVoteChanged(m));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, BoardResolvedMessage>(bus, this, (r, m) => r.OnBoardResolved(m));
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<PostCardViewModel, CommunityFollowChangedMessage>(bus, this, (r, m) => r.OnFollowChanged(m));
        // 订阅态：帖子对象里没有关注字段，false 不能信。先读可信缓存（关注列表/ba/info/广播），
        // 未知就共享拉一次关注列表回填（全信息流一请求），已订阅不再显白色「订阅」。
        IsSubscribed = BoardFollowState.TryGet(post.BaId, post.Subynhuit) ?? post.IsSubscribed;
        if (ShowCommunity && BoardFollowState.TryGet(post.BaId, post.Subynhuit) is null)
            _ = ResolveSubscribedAsync();
    }

    // ---- 订阅胶囊（频道行右侧，翻译按钮左侧；仅板块头部卡显示） ----
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(SubscribeText))]
    public partial bool IsSubscribed { get; private set; }

    public string SubscribeText => IsSubscribed ? Loc.T("common.subscribed") : Loc.T("common.subscribe");

    /// <summary>订阅胶囊只在板块头部卡出现（社区页作者头部/主板块/板块名未查到时不显示）。</summary>
    public bool ShowSubscribeCapsule => ShowCommunity;

    partial void OnShowCommunityChanged(bool value) =>
        OnPropertyChanged(nameof(ShowSubscribeCapsule));

    private int _subscribeVersion;
    private bool _subscribeBusy;

    private void OnFollowChanged(CommunityFollowChangedMessage m)
    {
        if (string.IsNullOrEmpty(_post.Subynhuit)
            || !string.Equals(m.Community, _post.Subynhuit, StringComparison.OrdinalIgnoreCase)) return;
        _subscribeVersion++;   // 广播为准，迟到的回填不覆盖
        IsSubscribed = m.Subscribed;
        _post.IsSubscribed = m.Subscribed;
    }

    private async System.Threading.Tasks.Task ResolveSubscribedAsync()
    {
        var version = _subscribeVersion;
        var resolved = await BoardFollowState.ResolveAsync(_app, _post.BaId, _post.Subynhuit);
        if (version != _subscribeVersion || resolved is not { } value) return;
        // 卡片可能在后台预载线程构造：绑定属性回 UI 线程再改
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            IsSubscribed = value;
            _post.IsSubscribed = value;
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (version != _subscribeVersion) return;
                IsSubscribed = value;
                _post.IsSubscribed = value;
            });
        }
    }

    /// <summary>点订阅胶囊：状态未知先按真实接口解析再切换；乐观更新+广播同步
    /// 信息流/详情/社区页，失败回滚并广播回滚（与详情页同一套）。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task ToggleSubscribe()
    {
        if (!ShowCommunity || _subscribeBusy) return;
        _subscribeBusy = true;
        try
        {
            if (BoardFollowState.TryGet(_post.BaId, _post.Subynhuit) is null)
                await ResolveSubscribedAsync();
            var target = !IsSubscribed;
            _subscribeVersion++;
            IsSubscribed = target;
            _post.IsSubscribed = target;
            BoardFollowState.Note(_post.BaId, _post.Subynhuit, target);
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(
                new CommunityFollowChangedMessage(_post.Subynhuit, target));
            try
            {
                await _app.Data.Communities.SetSubscribedAsync(_post.Subynhuit, target);
                _app.NotifyCommunitiesChanged();
            }
            catch (Exception e)
            {
                IsSubscribed = !target;
                _post.IsSubscribed = !target;
                BoardFollowState.Note(_post.BaId, _post.Subynhuit, !target);
                CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(
                    new CommunityFollowChangedMessage(_post.Subynhuit, !target));
                _app.ReportError(e);
            }
        }
        finally { _subscribeBusy = false; }
    }

    // ---- 卡片翻译（频道行翻译按钮）：接 ML Kit 端侧真翻译标题+正文预览 ----
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool IsTranslating { get; private set; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool IsTranslated { get; private set; }
    private string? _preTranslateTitle, _preTranslateBody, _translatedTitle, _translatedBody;

    /// <summary>
    /// 点翻译：已译则切回原文；没选 ML Kit 引擎（或平台不支持）不假装能翻，
    /// 提示并引导去「语言和翻译」开启（端侧模型约 30MB，必须用户主动选才下载）；
    /// 已选引擎则真翻译标题与正文预览（英↔中，方向按目标语言设置+原文语种判断）。
    /// </summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task TranslateCard()
    {
        if (IsTranslating) return;
        if (IsTranslated)
        {
            Title = _preTranslateTitle ?? Title;
            Body = _preTranslateBody;
            IsTranslated = false;
            _app.Toast(Loc.T("translate.originalShown"));
            return;
        }
        if (!OnDeviceTranslate.EngineSelected || OnDeviceTranslate.Current is not { } translator)
        {
            _app.Toast(
                Loc.T(OnDeviceTranslate.EngineSelected ? "translate.unsupported" : "translate.noEngine"),
                Loc.T("translate.goEnable"),
                () => _app.Nav.Push(Settings.SettingsPages.Language(_app)));
            return;
        }
        var target = UserSettings.Current.TranslateTarget switch
        {
            "English" => "en",        // i18n:keep 规范值
            "简体中文" => "zh",        // i18n:keep 规范值
            _ => Loc.IsEnglish ? "en" : "zh",
        };
        var source = DetectSourceLang(Title, DisplayBody);
        if (source == target)
        {
            _app.Toast(Loc.T("translate.alreadyTarget"));
            return;
        }
        IsTranslating = true;
        _app.Toast(Loc.T("translate.translating"));
        try
        {
            _preTranslateTitle = Title;
            _preTranslateBody = Body;
            _translatedTitle ??= await translator.TranslateAsync(Title, source, target);
            var plain = Controls.MarkdownView.ToPlainText(DisplayBody);
            if (plain.Length > 1200) plain = plain[..1200];   // 预览只需前段，别整篇送引擎
            if (plain.Length > 0)
                _translatedBody ??= await translator.TranslateAsync(plain, source, target);
            Title = _translatedTitle;
            if (_translatedBody is not null) Body = _translatedBody;
            IsTranslated = true;
            _app.Toast(Loc.T("translate.shown"));
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsTranslating = false; }
    }

    /// <summary>原文语种粗判：标题权重×3 + 正文预览，CJK 占比高判中文，其余判英文
    /// （ML Kit 当前只接英↔中；其它语种会被判英文送引擎，结果以引擎为准）。</summary>
    private static string DetectSourceLang(string title, string? body)
    {
        int cjk = 0, latin = 0;
        void Scan(string? text, int weight)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var c in text.AsSpan(0, Math.Min(text.Length, 600)))
            {
                if (c >= 0x4E00 && c <= 0x9FFF) cjk += weight;
                else if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') latin += weight;
            }
        }
        Scan(title, 3);
        Scan(body, 1);
        return cjk > 0 && cjk * 2 >= latin ? "zh" : "en";
    }

    private void ResetTranslationCache()
    {
        _translatedTitle = null;
        _translatedBody = null;
        _preTranslateTitle = null;
        _preTranslateBody = null;
        IsTranslated = false;
    }

    /// <summary>列表设置：帖子被删除时从列表移除这张卡片；没设置（如搜索结果）时卡片显示「[已删除]」。</summary>
    public Action? RemoveFromList { get; set; }

    /// <summary>板块名补拉到真名：回填 PostDto 并把作者头部切回板块头部（社区页卡片保持作者头部）。</summary>
    private void OnBoardResolved(BoardResolvedMessage m)
    {
        if (_post.BaId != m.BaId) return;
        _post.Subynhuit = m.Name;
        if (!string.IsNullOrEmpty(m.Avatar)) _post.SubynhuitIcon = m.Avatar;
        _post.SubynhuitColor = Services.Data.Http.ServerMappers.AvatarColor(m.Name);
        if (!_menuShowCommunity || ShowCommunity) { OnPropertyChanged(nameof(IconUrl)); OnPropertyChanged(nameof(HasIcon)); return; }
        ShowCommunity = true;
        if (BoardFollowState.TryGet(_post.BaId, m.Name) is { } known) IsSubscribed = known;
        else _ = ResolveSubscribedAsync();
        Header = "v/" + m.Name;
        Initial = m.Name.Length == 0 ? "?" : m.Name[..1].ToUpperInvariant();
        IconBrush = SolidColorBrush.Parse(_post.SubynhuitColor);
        OnPropertyChanged(nameof(IconUrl));
        OnPropertyChanged(nameof(HasIcon));
        RefreshDrawn();
    }

    private void OnEdited(PostDto edited)
    {
        if (edited.Id != _post.Id) return;
        ResetTranslationCache();
        PostActions.ApplyEdit(_post, edited);
        Body = _post.BodyNoFlair;
        Quoted.Update(_post.Id, Body, _post.CrosspostParent);
        Quoted.EnsureLoaded();
        IsMarkdown = _post.IsMarkdown;
        OnPropertyChanged(nameof(Age));
        OnPropertyChanged(nameof(Flair)); OnPropertyChanged(nameof(HasFlair));
        OnPropertyChanged(nameof(FlairBrush)); OnPropertyChanged(nameof(FlairForeground));
        _images = null; _flairBrush = null;
        OnPropertyChanged(nameof(ImageUrl)); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(ShowImagePager));
        OnPropertyChanged(nameof(Images)); OnPropertyChanged(nameof(ShowCompactThumb));
        NotifyCardShapeChanged();
    }

    private void OnVoteChanged(PostVoteChangedMessage m)
    {
        if (m.PostId != _post.Id) return;
        _post.MyVote = m.Dir;
        _post.Score = m.Score;
        if (!ReferenceEquals(m.Source, Vote)) Vote.SyncFrom(m.Dir, m.Score);
    }

    private void OnDeleted(string id)
    {
        if (id != _post.Id) return;
        if (RemoveFromList is not null) { RemoveFromList(); return; }
        if (!_post.IsDeleted) PostActions.MarkDeleted(_post);
        Title = Loc.D(_post.Title);
        Body = null;
        _images = null; _flairBrush = null;
        OnPropertyChanged(nameof(ImageUrl)); OnPropertyChanged(nameof(HasImage)); OnPropertyChanged(nameof(ShowImagePager));
        OnPropertyChanged(nameof(Images)); OnPropertyChanged(nameof(HasBody));
        NotifyCardShapeChanged();
    }

    private readonly OriginalTextState _orig;
    public string ThingId => _post.Id;
    public bool IsShowingOriginal => _orig.IsShowingOriginal;
    public System.Threading.Tasks.Task ToggleOriginalAsync() => _orig.ToggleAsync();

    /// <summary>紧凑视图：一行标题 + 右侧缩略图（社区页版主栏的视图切换按钮）。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool IsCompact { get; set; }
    partial void OnIsCompactChanged(bool value) => NotifyCardShapeChanged();

    /// <summary>紧凑视图右侧缩略图（设置 › 缩略图 = 从不显示 时隐藏）。</summary>
    public bool ShowCompactThumb => HasImage && ContentPrefs.ShowThumbnails;

    /// <summary>NSFW 媒体虚化：图片 / 视频封面模糊 + 「点击查看」遮罩；点一次后本卡片不再虚化。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool IsMediaBlurred { get; private set; }

    [RelayCommand] private void RevealMedia() => IsMediaBlurred = false;

    public PostDto Post => _post;
    public string Id => _post.Id;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial bool ShowCommunity { get; private set; }
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Header { get; private set; } = "";
    /// <summary>作者是 bot：信息行末尾显示 AI 标志。</summary>
    public bool AuthorIsBot => _post.AuthorIsBot;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Initial { get; private set; } = "";
    /// <summary>时间；作者改过正文时加「• 已编辑」（服务端 edited_at）。</summary>
    public string Age => _post.IsEdited ? Loc.Age(_post.Age) + Loc.T("common.editedSuffix") : Loc.Age(_post.Age);
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial string Title { get; private set; }
    /// <summary>标识胶囊：正文头零宽载体解码（长标识卡片最多两行截断，全文在详情）。</summary>
    public string? Flair => _post.EffectiveFlair?.Text;
    public bool HasFlair => _post.EffectiveFlair is not null;
    private IBrush? _flairBrush;
    public IBrush FlairBrush => _flairBrush ??= _post.EffectiveFlair is { } f
        ? new SolidColorBrush(Color.FromRgb(f.R, f.G, f.B)) : Brushes.Transparent;
    public IBrush FlairForeground => _post.EffectiveFlair is { } f && FlairCodec.PreferDarkText(f.R, f.G, f.B)
        ? Brushes.Black : Brushes.White;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(HasBody), nameof(DisplayBody), nameof(VideoEmbeds), nameof(HasVideoEmbeds), nameof(MusicEmbeds), nameof(HasMusicEmbeds), nameof(HasDisplayBody), nameof(PreviewBodyLines))]
    public partial string? Body { get; private set; }
    /// <summary>正文预览：有图时也显示（Markdown 帖的图在正文里，图交给轮播、文字照常预览）。</summary>
    public bool HasBody => !string.IsNullOrEmpty(Body) && !_post.IsVideo;
    /// <summary>展示用正文：引用帖子链接已抽掉（改走引用微卡）、视频链接已抽掉（改走视频卡片），
    /// 多余空行压掉；复制正文走 RawBody（原链保留）。</summary>
    // 布局快照（P1）：正文一变就把展示正文/嵌入清单算好缓存，绑定只读快照，
    // 不在实现帧里反复跑 Strip/正则链。预览正文截到 1800 字（预览框高上限 132，
    // 再多也只会被裁掉，纯浪费解析与 TextBlock 排版）。
    private string? _displayBody;
    private System.Collections.Generic.IReadOnlyList<VideoEmbed> _videoEmbeds = System.Array.Empty<VideoEmbed>();
    private System.Collections.Generic.IReadOnlyList<MusicEmbed> _musicEmbeds = System.Array.Empty<MusicEmbed>();
    public string? DisplayBody => _displayBody;

    // ---- 文档嵌入小卡 %[Notion/FlowUs](链接)：预览摘掉语法，小卡在正文预览下方（同视频卡位置） ----
    public System.Collections.ObjectModel.ObservableCollection<DocCardViewModel> DocCards { get; } = new();
    public bool HasDocCards => DocCards.Count > 0;

    // 自绘快照（正式信息流）：正文解析已在数据到达时后台预建（PostCardPrebuild），
    // VM 构造时急切组装 Drawn（只拼引用，不跑正则/Markdown 解析），绑定只读；
    // 此前 Drawn 懒加载，卡片上屏绑定那一帧才解析正文，是滑动尖峰来源之一。
    private Controls.DrawnPostSnapshot? _drawn;
    private System.Collections.Generic.IReadOnlyList<Services.Perf.SnapshotBlock> _blocks =
        System.Array.Empty<Services.Perf.SnapshotBlock>();
    private bool _bodyReady;
    public Controls.DrawnPostSnapshot Drawn => _drawn ??= BuildDrawn();
    private Controls.DrawnPostSnapshot BuildDrawn() => new(
        Header, Age, Initial, IconBrush, Title,
        Flair, HasFlair ? FlairBrush : null, HasFlair ? FlairForeground : null,
        "", Vote.ScoreText, CommentText,
        _blocks, AuthorIsBot, PreviewTitleLines, PreviewBodyLines,
        HeaderReserve: ShowCommunity ? 164 : 88);   // 订阅胶囊位+翻译40+菜单48 / 翻译40+菜单48
    private void RefreshDrawn()
    {
        if (!_bodyReady) { _drawn = null; return; }   // 构造期 Title 先于 Body 到，不拼半成品
        _drawn = BuildDrawn();
        OnPropertyChanged(nameof(Drawn));
    }
    partial void OnTitleChanged(string value) => RefreshDrawn();

    // CardMetrics 槽高缓存（面板每拍对全部条目问高度，实测/估算只算一次）
    internal (string Title, double Width, double Scale, double Height)? TitleSlotCache { get; set; }
    internal (System.Collections.Generic.IReadOnlyList<Services.Perf.SnapshotBlock> Blocks,
        int Budget, double Inner, double Scale, double Height)? BodySlotCache { get; set; }
    internal System.Collections.Generic.IReadOnlyList<Services.Perf.SnapshotBlock> BlocksForMetrics => _blocks;

    /// <summary>标题行数上限 2（实际槽高按实测 1~2 行）；正文行预算见 <see cref="Controls.CardMetrics"/>。</summary>
    public int PreviewTitleLines => Controls.CardMetrics.TitleLines;
    public bool HasBodyText => !string.IsNullOrEmpty(_displayBody);
    /// <summary>正文预览行数预算（上限）：纯文字 6 / 文字+引用 3 / 图或视频 2 / 无正文 0；实际槽高按内容收。</summary>
    public int PreviewBodyLines => Controls.CardMetrics.BodyLines(this);
    /// <summary>卡片类型变化（紧凑切换、引用出现、全文回填带来图片等）：重算行预算并重建自绘快照。</summary>
    private void NotifyCardShapeChanged()
    {
        OnPropertyChanged(nameof(PreviewBodyLines));
        OnPropertyChanged(nameof(HasDisplayBody));
        RefreshDrawn();
    }

    partial void OnBodyChanged(string? value)
    {
        // 预建命中（数据到达时后台算好）直接读；未命中（编辑/全文回填/详情直达）
        // 现算同一管线并回存，后续重绑不再解析。
        var pre = _post.PrebuiltCard;
        if (pre is null || pre.Body != value)
            pre = Services.Perf.PostCardPrebuild.Build(value, _post.Id);
        _post.PrebuiltCard = pre;
        _musicEmbeds = pre.MusicEmbeds;
        _videoEmbeds = pre.VideoEmbeds;
        _displayBody = pre.DisplayBody;
        _blocks = pre.Blocks;
        _bodyReady = true;
        RefreshDrawn();
        var embeds = pre.DocEmbeds;
        if (embeds.Count == DocCards.Count
            && System.Linq.Enumerable.Zip(embeds, DocCards, (e, c) => e.Key == c.Key)
                .All(same => same))
            return;
        DocCards.Clear();
        foreach (var embed in embeds) DocCards.Add(new DocCardViewModel(_app, embed, compact: true));
        OnPropertyChanged(nameof(HasDocCards));
    }
    /// <summary>正文里的视频嵌入（视频卡片的数据源）。</summary>
    // 音乐先抽（YouTube Music 不再被视频解析重复认成视频卡）
    public System.Collections.Generic.IReadOnlyList<VideoEmbed> VideoEmbeds => _videoEmbeds;
    public bool HasVideoEmbeds => _videoEmbeds.Count > 0;
    public System.Collections.Generic.IReadOnlyList<MusicEmbed> MusicEmbeds => _musicEmbeds;
    public bool HasMusicEmbeds => _musicEmbeds.Count > 0;
    public bool HasDisplayBody => PreviewBodyLines > 0;
    /// <summary>视频卡片“外部打开”（参数 = 原视频链接）：走 AppServices.OpenUrl（按“打开链接”设置）。</summary>
    [RelayCommand]
    private void OpenVideoExternal(string? url)
    {
        if (!string.IsNullOrEmpty(url)) _app.OpenUrlExternal(url); // 视频已定义链接：原处理外部打开
    }
    /// <summary>云湖 contentType==2：卡片预览按 Markdown 渲染。</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial bool IsMarkdown { get; private set; }

    /// <summary>封面图地址：视频帖取第一帧（或后端给的封面），图片帖取图片。</summary>
    public string? ImageUrl => _post.IsVideo ? _post.VideoFrames is { Count: > 0 } f ? f[0] : _post.Image : _post.Image;
    public bool HasImage => !string.IsNullOrEmpty(ImageUrl);
    public bool IsVideo => _post.IsVideo;

    /// <summary>图片帖的全部图片（多图帖 = Gallery，单图 = Image）。</summary>
    private System.Collections.Generic.IList<string>? _images;
    public System.Collections.Generic.IList<string> Images => _images ??= Media.MediaViewerViewModel.ImagesOf(_post);
    /// <summary>非视频且有图：用 MediaPager 显示（单图 / 可左右滑动的多图）。</summary>
    public bool ShowImagePager => HasImage && !IsVideo;
    /// <summary>卡片里图集的宽高比：取首图比例，限制在 4:5 ~ 2:1 之间（太高的竖图裁切）。</summary>
    public double MediaAspect => Math.Clamp(_post.ImageAspect > 0 ? _post.ImageAspect : 4.0 / 3, 9.0 / 16, 2.4); // 无元数据按 4:3 估算占位，接近常见图比例，加载后框高锁定不跳
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial int MediaIndex { get; set; }
    public string DurationText => Format.Duration(TimeSpan.FromSeconds(_post.VideoSeconds));

    /// <summary>社区头像（showCommunity）或作者头像。</summary>
    public string? IconUrl => ShowCommunity ? _post.SubynhuitIcon : _post.AuthorAvatar;
    public bool HasIcon => !string.IsNullOrEmpty(IconUrl);
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] public partial IBrush IconBrush { get; private set; } = Brushes.Transparent;
    public VoteViewModel Vote { get; }
    public string CommentText { get; }

    /// <summary>「已保存」列表设置：菜单里「取消保存」交给列表（移除卡片 + 撤销）。</summary>
    public Action? Unsave { get; set; }

    /// <summary>信息流列表设置：菜单里「隐藏」交给列表（移除卡片 + 撤销）。</summary>
    public Action? Hide { get; set; }

    [RelayCommand] private void OpenMenu() => PostActions.OpenMenu(_app, _post, where: _menuShowCommunity ? PostActions.MenuContext.Detail : PostActions.MenuContext.Feed,
        orig: this, unsave: Unsave, hide: Hide);

    /// <summary>卡片头部：首页信息流里是社区（→ 社区页），社区页里是作者（→ 用户主页）。</summary>
    [RelayCommand]
    private void OpenHeader()
    {
        // 打开板块走 BaId，不按名字解析（重名/改名都不串）
        if (ShowCommunity && _post.BaId is > 0)
            Community.CommunityViewModel.OpenById(_app, _post.BaId.Value.ToString(), _post.Subynhuit, _post.SubynhuitIcon);
        else if (ShowCommunity)
            Community.CommunityViewModel.Open(_app, _post.Subynhuit, new CommunityInfo
            {
                Name = _post.Subynhuit, Icon = _post.SubynhuitIcon,
                IconColor = _post.SubynhuitColor ?? "#8BA2AD", IsSubscribed = IsSubscribed,
            });
        else Profile.ProfileViewModel.Open(_app, _post.Author, _post.AuthorId, _post.AuthorAvatar);
    }
    [RelayCommand] private void Share() => PostActions.OpenShare(_app, _post);

    /// <summary>操作栏转载圆钮：直接进转帖发帖页，和分享面板「转载到社区」同一条路径
    /// （PostActions.Crosspost）。注意和 OpenCrosspostCommand 区分：那个是点嵌入卡打开原帖。</summary>
    [RelayCommand] private void CrosspostPost() => PostActions.Crosspost(_app, _post);

    /// <summary>点图片：直接打开全屏查看器（从被点的那张开始），不进帖子详情。</summary>
    [RelayCommand]
    private void OpenMedia(int index) =>
        _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, index, Vote));

    /// <summary>点视频封面：全屏查看器的视频模式（播放 / 暂停 + 进度条）。</summary>
    [RelayCommand]
    private void OpenVideo() => _app.Nav.Push(new Media.MediaViewerViewModel(_app, _post, 0, Vote));

    // ---- 转帖/引用：嵌入的原帖小卡片。正文裸帖子链接解析出被引用帖后按 id 拉摘要
    // （QuotedPostViewModel，缓存+去重+回收防串卡）；服务端/Mock 给了 CrosspostParent 直接用。 ----
    public QuotedPostViewModel Quoted { get; }
    public CrosspostParent? Crosspost => Quoted.Crosspost;
    public bool HasCrosspost => Quoted.HasCrosspost;
    public string CrosspostMeta => Quoted.CrosspostMeta;
    public string CrosspostStats => Quoted.CrosspostStats;
    public bool HasCrosspostThumb => Quoted.HasCrosspostThumb;
    public string CrosspostTitleText => Quoted.CrosspostTitleText;

    /// <summary>列表预览可能截断、需要补拉全文吗：尾巴是半截图片/链接标记必补；
    /// 有图且正文够长也补（预览可能整齐切在某张图之后，尾图不在预览里、表面看不出来）。</summary>
    public static bool NeedsFullPost(string? body, int imageCount) =>
        !string.IsNullOrEmpty(body) &&
        (Controls.MarkdownView.HasTruncatedTail(body) || (imageCount > 0 && body.Length >= 120)
         // 文档嵌入语法被预览截断（有 %[ 没闭合）也要补全文，不然小卡出不来
         || body.Contains("%[") && DocEmbedParser.Extract(body).Count == 0);

    private bool _fullLoaded;

    /// <summary>视图挂载时触发引用帖拉取 + 可疑卡片补拉全文补图（虚拟化只实例化视口附近卡片，
    /// 不为整页预拉；FullPostCache 去重/限并发/负缓存）。拉到全文后图片全进轮播、预览换全文。</summary>
    public void EnsureQuotedLoaded()
    {
        // 滚动闸门：甩动中实现到的卡先不发引用/文档/全文请求，停稳后分片触发，
        // 回来时卡片可能已回收——Ensure* 内部去重，重复触发无害。
        if (ScrollGate.IsActive)
        {
            ScrollGate.PostWhenIdle("card-load:" + _post.Id, EnsureQuotedLoaded);
            return;
        }
        Quoted.EnsureLoaded();
        foreach (var card in DocCards) card.EnsureLoaded();
        if (_fullLoaded || _post.IsDeleted || _post.IsVideo || string.IsNullOrEmpty(_post.Id)) return;
        if (!NeedsFullPost(Body, Images.Count)) return;
        _fullLoaded = true;
        _ = LoadFullAsync();
    }

    private async System.Threading.Tasks.Task LoadFullAsync()
    {
        var full = await _app.FullPosts.ResolveAsync(_post.Id,
            (pid, ct) => _app.Data.Feed.GetPostAsync(pid, ct));
        if (full is null || _post.IsDeleted) return;
        // 全文回填会二次建卡+改高：滚动中先攒着，停稳再应用（闸门看门狗兜底）
        if (ScrollGate.IsActive)
        {
            var captured = full;
            ScrollGate.PostWhenIdle("full-apply:" + _post.Id, () => ApplyFull(captured));
            return;
        }
        ApplyFull(full);
    }

    private void ApplyFull(PostDto full)
    {
        if (_post.IsDeleted) return;
        if (IsTranslated)
        {
            // 译文展示中：全文只更新「切回原文」的那份，不打断当前译文预览
            _preTranslateBody = full.BodyNoFlair;
            PostActions.ApplyEdit(_post, full);
            return;
        }
        ResetTranslationCache();   // 全文回填后旧译文缓存作废
        if (string.IsNullOrWhiteSpace(full.Body) || full.BodyNoFlair == Body) return;
        PostActions.ApplyEdit(_post, full);
        Body = _post.BodyNoFlair;
        Quoted.Update(_post.Id, Body, _post.CrosspostParent);
        IsMarkdown = _post.IsMarkdown;
        _images = null; _flairBrush = null;
        OnPropertyChanged(nameof(ImageUrl)); OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(ShowImagePager)); OnPropertyChanged(nameof(Images));
        OnPropertyChanged(nameof(ShowCompactThumb)); OnPropertyChanged(nameof(Flair));
        OnPropertyChanged(nameof(HasFlair));
        NotifyCardShapeChanged();
    }

    /// <summary>点嵌入卡片：打开原帖。</summary>
    [RelayCommand]
    private System.Threading.Tasks.Task OpenCrosspost() => Quoted.OpenCrosspostCommand.ExecuteAsync(null);

    [RelayCommand]
    private void Open()
    {
        if (_post.IsVideo) _app.Nav.Push(new Video.VideoPostViewModel(_app, _post));
        else _app.Nav.Push(new PostDetailViewModel(_app, _post));
    }
}
