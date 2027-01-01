using CommunityToolkit.Mvvm.Messaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Compose;

/// <summary>投票选项。</summary>
public sealed partial class PollOption(int index) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Placeholder))]
    public partial int Index { get; set; } = index;
    public string Placeholder => Loc.T("compose.pollOption", Index);
    [ObservableProperty] public partial string? Text { get; set; }
}

/// <summary>已上传的媒体（工具栏图片 / 视频按钮）。</summary>
public sealed partial class MediaChip(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] public partial string? MediaId { get; set; }
    [ObservableProperty] public partial bool IsUploading { get; set; } = true;
}

/// <summary>
/// 发帖页：底部 Tab「创建」、评论菜单「分享为帖子」（引用评论）、帖子菜单「转载到社区」都进这里。
/// 选择社区 → 标题 → 正文（可选）→ 工具栏（链接 / 图片 / 视频 / 投票 / AMA / 粗体 / 斜体）→ 发帖。
/// 后端：IComposeService.UploadMediaAsync（选中图片 / 视频后立即上传），CreatePostAsync（发帖）。
/// </summary>
public partial class CreatePostViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _app;

    /// <summary>入口预选的板块（板块页点发帖）：与草稿冲突时预选优先，草稿标题/正文照常恢复。</summary>
    private readonly string? _preselectedCommunity;

    internal string? DraftId { get; private set; }

    public CreatePostViewModel(AppServices app, string? community = null, ComposeAttachment? attachment = null, bool communityPreselected = false, string? draftId = null)
    {
        _app = app;
        DraftId = draftId;
        Media.CollectionChanged += (_, _) => SaveDraftSoon();
        Attachment = attachment;
        _preselectedCommunity = communityPreselected ? community : null;
        Community = community ?? attachment?.SuggestedCommunity;
        Title = attachment?.SuggestedTitle;
        RestoreDraftIfAny();
        RebuildSegments();
        _lastSnapshot = Body ?? "";
    }

    /// <summary>
    /// 编辑模式（帖子菜单「编辑」，仅作者）：预填标题 / 正文；服务端 PATCH /posts/{id} 只能改正文（和 nsfw / spoiler），
    /// 所以标题只读、社区不能换、工具栏只剩文字格式。保存后广播 <see cref="Post.PostEditedMessage"/>，卡片 / 详情原位更新。
    /// </summary>
    public CreatePostViewModel(AppServices app, PostDto editing) : this(app, editing.Subynhuit)
    {
        Editing = editing;
        Title = editing.Title;
        Flair = editing.EffectiveFlair;
        Body = editing.BodyNoFlair;
        IsMarkdown = editing.IsMarkdown;
        _originalBody = editing.BodyNoFlair ?? "";
        _originalFlair = Flair;
        RebuildSegments();
        _lastSnapshot = Body ?? "";
    }

    public CreatePostViewModel() : this(new AppServices()) { }

    // ---- 编辑模式 ----
    public PostDto? Editing { get; }
    public bool IsEditing => Editing is not null;
    public bool CanChangeCommunity => !IsEditing;
    public string PostButtonText => IsEditing ? Loc.T("common.save") : Loc.T("compose.post");
    private readonly string _originalBody = "";
    private readonly PostFlair? _originalFlair;
    private bool BodyChanged => (Body ?? "").Trim() != _originalBody.Trim() || Flair != _originalFlair;
    /// <summary>只有文字格式的工具栏：转载、编辑。</summary>
    public bool ShowFormatToolbar => IsCrosspost || IsEditing;

    /// <summary>工具栏按焦点切换（2026-12-07 用户对照官方客户端）：标题获焦 → 简版（链接/图片/视频/列表）；
    /// 正文获焦 → 完整版（再加 B/i/删除线/字号/剧透）。预览态下正文框隐藏、无法获焦，固定完整版——
    /// 不然“编辑”按钮没了、退不出预览。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSimpleToolbar), nameof(ShowFullToolbar))]
    public partial bool IsBodyFocused { get; set; }

    public bool ShowSimpleToolbar => IsNormalToolbar && !IsBodyFocused && !IsPreview;
    public bool ShowFullToolbar => IsNormalToolbar && (IsBodyFocused || IsPreview);

    // ---- 社区 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommunityText), nameof(HasCommunity))]
    [NotifyCanExecuteChangedFor(nameof(PostCommand))]
    public partial string? Community { get; set; }

    public bool HasCommunity => !string.IsNullOrEmpty(Community);
    public string CommunityText => HasCommunity ? "v/" + Community : IsCrosspost ? Loc.T("compose.crosspostTo") : Loc.T("compose.pickCommunity");

    [RelayCommand]
    private void PickCommunity()
    {
        if (IsEditing) return;   // 编辑时社区不能换
        ShowCommunityPicker();
    }

    /// <summary>转帖时选择器多一行「我的个人主页」：服务端没有个人主页社区（u_/m/），该行显示并提示「该功能暂未开放」。</summary>
    private void ShowCommunityPicker() => _app.Sheets.Show(new CommunityPickerSheetViewModel(_app, name => Community = name) { ShowProfileOption = IsCrosspost });

    // ---- 文本 ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PostCommand))]
    public partial string? Title { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PostCommand))]
    public partial string? Body { get; set; }

    /// <summary>链接帖：标题下方出现网址输入框。</summary>
    [ObservableProperty] public partial bool IsLink { get; set; }
    [ObservableProperty] public partial string? Url { get; set; }
    [ObservableProperty] public partial bool IsAma { get; set; }

    /// <summary>Markdown 兼容模式（云湖 contentType=2）。发稿页底栏的 Markdown 按钮切换；关闭时发纯文本（contentType=1）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPreviewButton), nameof(ShowEditButton), nameof(ShowMarkdownHint))]
    public partial bool IsMarkdown { get; set; }

    /// <summary>Markdown 预览态：只在 IsMarkdown 时有意义；关 Markdown 时自动退出预览（与 Murexide 的 CreatePostScreen 一致）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPreviewButton), nameof(ShowEditButton), nameof(ShowMarkdownHint), nameof(ShowSimpleToolbar), nameof(ShowFullToolbar), nameof(ShowInsertChips), nameof(ShowStatusBar))]
    public partial bool IsPreview { get; set; }

    /// <summary>“预览”按钮：Markdown 模式、编辑态时显示。</summary>
    public bool ShowPreviewButton => IsMarkdown && !IsPreview;
    /// <summary>“编辑”按钮：Markdown 模式、预览态时显示。</summary>
    public bool ShowEditButton => IsMarkdown && IsPreview;
    /// <summary>Markdown 模式提示：Markdown 模式、编辑态时显示（预览态显示的是渲染结果，不再提示）。</summary>
    public bool ShowMarkdownHint => false; // 双模式规格：MD 模式说明文字收掉，开关本身即状态

    /// <summary>Markdown 模式正在上传图片（插图按钮防重复点）。</summary>
    [ObservableProperty] public partial bool IsUploadingImage { get; private set; }

    // ---- 附件 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachment), nameof(IsCrosspost), nameof(IsQuote), nameof(IsNormalToolbar), nameof(ShowFormatToolbar), nameof(ShowSimpleToolbar), nameof(ShowFullToolbar), nameof(TitlePlaceholder))]
    public partial ComposeAttachment? Attachment { get; set; }

    public bool HasAttachment => Attachment is not null;
    /// <summary>转载：卡片在标题下方，工具栏只有文字格式（原版第 15 张截图）。</summary>
    public bool IsCrosspost => Attachment?.Kind == AttachmentKind.Crosspost;
    public bool IsQuote => Attachment?.Kind == AttachmentKind.QuotedComment;
    public bool IsNormalToolbar => !IsCrosspost && !IsEditing;
    public string TitlePlaceholder => IsCrosspost ? Loc.T("compose.titleOptional") : Loc.T("compose.title");

    [RelayCommand] private void RemoveAttachment() => Attachment = null;

    public ObservableCollection<MediaChip> Media { get; } = new();

    [RelayCommand]
    private void RemoveMedia(MediaChip m) => Media.Remove(m);

    // ---- 工具栏 ----
    [RelayCommand] private void ToggleLink() => IsLink = !IsLink;
    [RelayCommand] private Task AddImage() => AddMediaAsync(MediaKind.Image);

    /// <summary>图片对比（MD 模式）：依次选两张图上传图床，中间夹零宽标记插入，
    /// Ynhuit 并排渲染，其他客户端两图上下显示（Services.ImageCompare）。</summary>
    [RelayCommand]
    private async Task AddImageCompare()
    {
        if (!IsMarkdown || IsUploadingImage) return;
        if (_app.MediaPicker is not { } picker) { _app.Toast(Loc.T("common.pickerUnsupported")); return; }
        var urls = new System.Collections.Generic.List<string>();
        for (var n = 0; n < 2; n++)
        {
            PickedMedia? picked;
            try { picked = await picker.PickAsync(MediaKind.Image); }
            catch (Exception e) { _app.ReportError(e); return; }
            if (picked is null) return; // 取消选图：整组不插入，不留半截
            IsUploadingImage = true;
            _app.Toast(Loc.T("compose.uploadingImage"));
            try
            {
                await using (picked.Content)
                {
                    var uploaded = await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType);
                    _ = Ynhuit.Services.Images.ImageLoader.Current.LoadAsync(uploaded.Url, 1440);
                    urls.Add(uploaded.Url);
                }
            }
            catch (Exception e) { _app.ReportError(e); return; }
            finally { IsUploadingImage = false; }
        }
        InsertText?.Invoke(this, Ynhuit.Services.ImageCompare.Build(urls[0], urls[1]));
    }
    [RelayCommand] private Task AddVideo() => AddMediaAsync(MediaKind.Video);
    // ---- 投票帖 ----
    public const int MaxPollOptions = 6;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PostCommand))]
    public partial bool IsPoll { get; private set; }

    public ObservableCollection<PollOption> PollOptions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PollDurationText))]
    public partial int PollDays { get; private set; } = 3;

    public string PollDurationText => Loc.P("compose.pollEnds", PollDays);
    public bool CanAddPollOption => PollOptions.Count < MaxPollOptions;

    /// <summary>工具栏投票按钮：打开 / 关闭投票编辑区（默认 2 个选项）。</summary>
    [RelayCommand]
    private void AddPoll()
    {
        IsPoll = !IsPoll;
        if (IsPoll && PollOptions.Count == 0) { AddPollOption(); AddPollOption(); }
    }

    [RelayCommand]
    private void AddPollOption()
    {
        if (!CanAddPollOption) return;
        var o = new PollOption(PollOptions.Count + 1);
        o.PropertyChanged += (_, _) => PostCommand.NotifyCanExecuteChanged();
        PollOptions.Add(o);
        OnPropertyChanged(nameof(CanAddPollOption));
    }

    [RelayCommand]
    private void RemovePollOption(PollOption o)
    {
        if (PollOptions.Count <= 2) return;
        PollOptions.Remove(o);
        for (var i = 0; i < PollOptions.Count; i++) PollOptions[i].Index = i + 1;
        OnPropertyChanged(nameof(CanAddPollOption));
        PostCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand] private void RemovePoll() => IsPoll = false;

    [RelayCommand]
    private void PickPollDuration() => _app.Sheets.Show(new Post.CommentSortSheetViewModel(_app.Sheets, PollDays.ToString(), Loc.T("compose.pollDuration"),
        Enumerable.Range(1, 7).Select(d => (d.ToString(), "Ph.Clock", Loc.P("compose.pollDays", d))).ToList(), k => PollDays = int.Parse(k)));

    private bool PollValid => !IsPoll || PollOptions.Count(o => !string.IsNullOrWhiteSpace(o.Text)) >= 2;

    [RelayCommand]
    private void ToggleAma()
    {
        IsAma = !IsAma;
        _app.Toast(IsAma ? Loc.T("compose.amaOn") : Loc.T("compose.amaOff"));
    }

    [RelayCommand]
    private void ToggleMarkdown()
    {
        IsMarkdown = !IsMarkdown;
        _app.Toast(IsMarkdown ? Loc.T("compose.markdownOn") : Loc.T("compose.markdownOff"));
    }

    /// <summary>编辑 ⇄ 预览切换（Markdown 模式下才有意义；预览态显示 MarkdownView 渲染结果）。</summary>
    [RelayCommand]
    private void TogglePreview()
    {
        if (!IsMarkdown) return;
        IsPreview = !IsPreview;
    }

    /// <summary>文字格式：View 在正文选中文字两侧插入 Markdown 标记（前缀, 后缀）。</summary>
    public event EventHandler<(string Prefix, string Suffix)>? WrapSelection;
    /// <summary>Markdown 模式插图：View 在正文光标处替换选区插入指定文本（光标移到文本之后）。</summary>
    public event EventHandler<string>? InsertText;
    [RelayCommand] private void Bold() => WrapSelection?.Invoke(this, ("**", "**"));
    [RelayCommand] private void Italic() => WrapSelection?.Invoke(this, ("*", "*"));
    [RelayCommand] private void Strike() => WrapSelection?.Invoke(this, ("~~", "~~"));
    [RelayCommand] private void Heading() => WrapSelection?.Invoke(this, ("# ", ""));
    [RelayCommand] private void InsertLink() => WrapSelection?.Invoke(this, ("[", "](https://)"));
    [RelayCommand] private void Spoiler() => WrapSelection?.Invoke(this, (">!", "!<"));

    private async Task AddMediaAsync(MediaKind kind)
    {
        if (_app.MediaPicker is not { } picker) { _app.Toast(Loc.T("common.pickerUnsupported")); return; }
        PickedMedia? picked;
        try { picked = await picker.PickAsync(kind); }
        catch (Exception e) { _app.ReportError(e); return; }
        if (picked is null) return;

        // Markdown 模式 + 图片：不走 MediaChip（云湖 create-article 没有媒体 id 字段），
        // 直接上传七牛图床，把地址以标准 Markdown 格式 ![](url) 插进正文光标处，
        // 前后各空一行，保证图独占一行、渲染时能显示成图片。
        if (!IsMarkdown && kind == MediaKind.Image && !IsCrosspost)
        {
            await AddNormalImageAsync(picked);
            return;
        }
        if (IsMarkdown && kind == MediaKind.Image)
        {
            if (IsUploadingImage) return;
            IsUploadingImage = true;
            _app.Toast(Loc.T("compose.uploadingImage"));
            try
            {
                await using (picked.Content)
                {
                    var uploaded = await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType);
                    // 预热图片缓存（与预览 ImageBlock 同解码宽）：切预览直接命中，不等图床慢下载
                    _ = Ynhuit.Services.Images.ImageLoader.Current.LoadAsync(uploaded.Url, 1440);
                    InsertText?.Invoke(this, "\n![](" + uploaded.Url + ")\n");
                }
            }
            catch (Exception e) { _app.ReportError(e); }
            finally { IsUploadingImage = false; }
            return;
        }

        var chip = new MediaChip(picked.FileName);
        Media.Add(chip);
        PostCommand.NotifyCanExecuteChanged();
        try
        {
            await using (picked.Content)
                chip.MediaId = (await _app.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType)).Id;
        }
        catch (Exception e) { Media.Remove(chip); _app.ReportError(e); }
        finally { chip.IsUploading = false; PostCommand.NotifyCanExecuteChanged(); }
    }

    // ---- 发帖 ----
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PostCommand))]
    public partial bool IsBusy { get; private set; }

    private bool CanPost() => IsEditing ? !IsBusy && BodyChanged && !HasUploadingSegment : !IsBusy && HasCommunity && (IsCrosspost || !string.IsNullOrWhiteSpace(Title)) && Media.All(m => !m.IsUploading) && !HasUploadingSegment && PollValid;

    [RelayCommand(CanExecute = nameof(CanPost))]
    private async Task Post()
    {
        if (IsEditing) { await SaveEditAsync(); return; }
        // 照 Murexide：正文空白（只有标题）不发请求，直接提示。链接帖（有 Url）、投票帖、有图帖不拦。
        // 转帖正文可选（图二/图三）：正文为空时正文就是被转载帖子的裸链接一行，不拦。
        if (!IsCrosspost && string.IsNullOrWhiteSpace(Body) && string.IsNullOrWhiteSpace(Url) && Media.Count == 0 && !IsPoll)
        {
            _app.Toast(Loc.T("compose.emptyContent"));
            return;
        }
        IsBusy = true;
        try
        {
            var mediaIds = Media.Where(m => m.MediaId is not null).Select(m => m.MediaId!).ToList();
            var (publishBody, publishMarkdown) = SerializeForPublish();
            var req = new CreatePostRequest
            {
                Community = Community!,
                Title = string.IsNullOrWhiteSpace(Title) && IsCrosspost ? Attachment!.Title ?? "" : Title!.Trim(),
                Body = publishBody,
                IsMarkdown = publishMarkdown,
                Kind = IsPoll ? "poll"
                    : IsLink && !string.IsNullOrWhiteSpace(Url) ? "link"
                    : mediaIds.Count > 0 ? (Media[0].Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? "video" : "image")
                    : "text",
                Url = IsLink ? Url?.Trim() : null,
                MediaIds = mediaIds.Count > 0 ? mediaIds : null,
                QuotedCommentId = Attachment?.Kind == AttachmentKind.QuotedComment ? Attachment.SourceId : null,
                CrosspostOf = Attachment?.Kind == AttachmentKind.Crosspost ? Attachment.SourceId : null,
                IsAma = IsAma,
                Poll = IsPoll ? new PollRequest
                {
                    Options = PollOptions.Where(o => !string.IsNullOrWhiteSpace(o.Text)).Select(o => o.Text!.Trim()).ToList(),
                    DurationDays = PollDays,
                } : null,
            };
            var post = await _app.Data.Compose.CreatePostAsync(req);
            ClearDraft();
            _app.Toast(Loc.T("compose.published"));
            _app.Nav.Replace(new Post.PostDetailViewModel(_app, post)); // 返回时不再回到发帖页
        }
        catch (System.Threading.Tasks.TaskCanceledException)
        {
            // 超时：请求 30 秒没回，服务端可能已建帖——绝不能直接说失败。
            // 带“去我的帖子看看”按钮：点一下进自己主页的帖子列表，确认发没发出来，别直接重发撞上限流。
            _app.Toast(Loc.T("app.requestTimeout"), Loc.T("compose.viewMyPosts"),
                () => _app.Nav.Push(new Profile.ProfileViewModel(_app)));
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsBusy = false; }
    }

    /// <summary>编辑保存：PATCH /posts/{id} {"body"}（标题不发，服务端不能改）→ 广播 → 返回上一页。</summary>
    private async Task SaveEditAsync()
    {
        IsBusy = true;
        try
        {
            var (editBody, editMarkdown) = SerializeForPublish();
            var updated = await _app.Data.Interactions.UpdatePostAsync(Editing!.Id, new UpdatePostRequest(editBody?.Trim() ?? "") { IsMarkdown = editMarkdown });
            Ynhuit.ViewModels.Post.PostActions.ApplyEdit(Editing, updated);
            Editing.IsEdited = true;
            CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default.Send(new Ynhuit.ViewModels.Post.PostEditedMessage(Editing));
            _app.Toast(Loc.T("compose.updated"));
            _app.Nav.GoBack();
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsBusy = false; }
    }

    // ---- 关闭：有内容时先确认「放弃提交帖子？」（编辑模式：改过正文才确认「放弃修改？」） ----
    public bool HasContent => IsEditing ? BodyChanged : !string.IsNullOrWhiteSpace(Title) || !string.IsNullOrWhiteSpace(Body)
                              || !string.IsNullOrWhiteSpace(Url) || Media.Count > 0 || HasAttachment || HasFlair;

    [RelayCommand]
    private void Close()
    {
        if (IsEditing && HasContent)
        {
            _app.Sheets.Show(new DiscardPostSheetViewModel(_app) { Title = Loc.T("compose.discardEdit") });
            return;
        }
        SaveDraftNow();   // 退出保存草稿，不再丢弃
        _app.Nav.GoBack();
    }

    public bool HandleBack()
    {
        if (_app.Sheets.IsOpen) { _app.Sheets.Close(); return true; }
        if (IsEditing && !HasContent) return false;
        Close();   // 非编辑：保存草稿后退栈
        return true;
    }
}

/// <summary>「放弃提交帖子？」确认弹窗。草稿不保存（如需草稿箱，可在这里调用后端草稿接口）。</summary>
public partial class DiscardPostSheetViewModel(AppServices app) : ViewModelBase
{
    public DiscardPostSheetViewModel() : this(new AppServices()) { }

    public string Title { get; init; } = Loc.T("compose.discardPost");

    [RelayCommand] private void Cancel() => app.Sheets.Close();

    [RelayCommand]
    private void Discard()
    {
        app.Sheets.Close();
        app.Nav.GoBack();
    }
}
