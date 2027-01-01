using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Compose;

/// <summary>普通模式正文段 VM：文本段可编辑，图片段是附件块，高级段是排版卡片。</summary>
public abstract partial class ComposeSegmentViewModel : ObservableObject
{
    public abstract string Source { get; }
}

public sealed partial class ComposeTextSegmentViewModel : ComposeSegmentViewModel
{
    private readonly Action _changed;
    public ComposeTextSegmentViewModel(string text, Action changed) { _text = text; _changed = changed; }
    [ObservableProperty] private string _text = "";
    partial void OnTextChanged(string value) => _changed();
    public override string Source => Text;
}

public sealed partial class ComposeImageSegmentViewModel : ComposeSegmentViewModel
{
    private readonly CreatePostViewModel _parent;
    public ComposeImageSegmentViewModel(CreatePostViewModel parent, string alt, string url)
    { _parent = parent; Alt = alt; Url = url; }
    public string Alt { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Source), nameof(DisplayName))]
    public partial string Url { get; set; } = "";
    [ObservableProperty] public partial bool IsUploading { get; set; }
    [ObservableProperty] public partial bool IsFailed { get; set; }
    /// <summary>上传失败重试用的原始字节（选图时读入，成功后释放）。</summary>
    public byte[]? PendingBytes { get; set; }
    /// <summary>上传任务是否真的在飞。防重入认这个，不认 IsUploading 显示态——
    /// 旧版加图时先置 IsUploading=true 再调上传函数，被自己的防重入挡回，上传根本没启动、
    /// 块永远卡在「上传中…」（2026-12-14 真机截图）。</summary>
    internal bool UploadInFlight;
    internal System.Threading.CancellationTokenSource? UploadCts;
    internal bool Removed;
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "image/jpeg";
    public string DisplayName => !string.IsNullOrEmpty(Alt) ? Alt
        : FileName.Length > 0 ? FileName
        : Url.Split('/')[^1];
    public override string Source => Url.Length == 0 ? "" : $"![{Alt}]({Url})";
    [RelayCommand] private void Remove() => _parent.RemoveSegment(this);
    [RelayCommand] private Task Retry() => _parent.RetryImageSegmentAsync(this);
    [RelayCommand] private void Open() { if (Url.Length > 0) _parent.OpenImageUrl(Url); }
}

/// <summary>普通模式文档嵌入块：平台标识 + 链接，可删；点开去 MD 模式改源码。</summary>
public sealed partial class ComposeDocSegmentViewModel : ComposeSegmentViewModel
{
    private readonly CreatePostViewModel _parent;
    public ComposeDocSegmentViewModel(CreatePostViewModel parent, DocEmbed embed)
    { _parent = parent; Embed = embed; }
    public DocEmbed Embed { get; }
    public string PlatformName => Embed.PlatformName;
    public string BadgeText => Embed.BadgeText;
    public IBrush BadgeBrush => SolidColorBrush.Parse(Embed.BadgeColor);
    public string Url => Embed.Url;
    public override string Source => $"%[{Embed.Label}]({Embed.Url})";
    [RelayCommand] private void Remove() => _parent.RemoveSegment(this);
    [RelayCommand] private void Edit() => _parent.EnterMarkdown();
}

public sealed partial class ComposeAdvancedSegmentViewModel : ComposeSegmentViewModel
{
    private readonly CreatePostViewModel _parent;
    public ComposeAdvancedSegmentViewModel(CreatePostViewModel parent, string source, string kind)
    { _parent = parent; _source = source; Kind = kind; }
    private readonly string _source;
    public string Kind { get; }
    public string KindLabel => Loc.T("compose.advanced." + Kind);
    public string PreviewLine => _source.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
    public override string Source => _source;
    /// <summary>点高级排版块去 MD 模式改（普通模式不硬转）。</summary>
    [RelayCommand] private void Edit() => _parent.EnterMarkdown();
}

/// <summary>
/// 双模式编辑器（2026-12-14 规格，原型 workspace/your_files/ynhuit-md-editor-layout.png）：
/// Markdown 开关名字/样子不变。开 = 全功能 MD 编辑器（插入小片/状态栏/语法高亮/当前行）；
/// 关 = 日常发帖（大标题、正文分段、图片附件块、复杂结构收高级排版块）。
/// 序列化：普通带图底层仍 Markdown（图床链接附件块呈现）；普通纯文字走 contentType=1；
/// 标识零宽编码藏正文头（FlairCodec），明文语法不发布。
/// </summary>
public partial class CreatePostViewModel
{
    // ---- 标识 ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFlair), nameof(FlairText), nameof(FlairBrush), nameof(FlairForeground))]
    public partial PostFlair? Flair { get; set; }

    public bool HasFlair => Flair is not null;
    public string? FlairText => Flair?.Text;
    public IBrush FlairBrush => Flair is { } f ? new SolidColorBrush(Color.FromRgb(f.R, f.G, f.B)) : Brushes.Transparent;
    public IBrush FlairForeground => Flair is { } f && FlairCodec.PreferDarkText(f.R, f.G, f.B) ? Brushes.Black : Brushes.White;

    [RelayCommand]
    private void EditFlair() => _app.Sheets.Show(new FlairEditorSheetViewModel(_app, Flair, f => Flair = f));

    [RelayCommand] private void RemoveFlair() => Flair = null;

    // ---- 正文分段（普通模式） ----
    public ObservableCollection<ComposeSegmentViewModel> Segments { get; } = new();
    private bool _syncingSegments;

    private void RebuildSegments()
    {
        // 上传中/失败待重试的附件块不在 Body 里（Url 还空），重建分段时必须原样保留，
        // 否则切模式/改正文就把块弄丢，上传完成回调也找不到它。
        var pending = Segments.OfType<ComposeImageSegmentViewModel>()
            .Where(s => s.PendingBytes is not null && !s.Removed).ToList();
        _syncingSegments = true;
        Segments.Clear();
        foreach (var s in ComposeBodySegments.Parse(Body))
            Segments.Add(s switch
            {
                ComposeImageSegment img => new ComposeImageSegmentViewModel(this, img.Alt, img.Url),
                ComposeDocSegment doc => new ComposeDocSegmentViewModel(this, doc.Embed),
                ComposeAdvancedSegment adv => new ComposeAdvancedSegmentViewModel(this, adv.Source, adv.Kind),
                ComposeTextSegment txt => new ComposeTextSegmentViewModel(txt.Source, SyncBodyFromSegments),
                _ => new ComposeTextSegmentViewModel(s.Source, SyncBodyFromSegments),
            });
        foreach (var seg in pending)
        {
            var insertAt = Segments.Count;
            if (insertAt > 0 && Segments[^1] is ComposeTextSegmentViewModel last && last.Text.Trim().Length == 0)
                insertAt--;
            Segments.Insert(insertAt, seg);
        }
        _syncingSegments = false;
    }

    private void SyncBodyFromSegments()
    {
        if (_syncingSegments) return;
        _syncingSegments = true;
        Body = ComposeBodySegments.Join(Segments.Select(s => s switch
        {
            ComposeImageSegmentViewModel img => (ComposeSegment)new ComposeImageSegment(img.Source, img.Alt, img.Url),
            ComposeDocSegmentViewModel doc => new ComposeDocSegment(doc.Source, doc.Embed),
            ComposeAdvancedSegmentViewModel adv => new ComposeAdvancedSegment(adv.Source, adv.Kind),
            _ => new ComposeTextSegment(s.Source),
        }));
        _syncingSegments = false;
    }

    internal void RemoveSegment(ComposeSegmentViewModel seg)
    {
        if (seg is ComposeImageSegmentViewModel img) { img.Removed = true; img.UploadCts?.Cancel(); }
        Segments.Remove(seg);
        if (Segments.Count == 0) Segments.Add(new ComposeTextSegmentViewModel("", SyncBodyFromSegments));
        SyncBodyFromSegments();
    }

    internal void OpenImageUrl(string url) => _app.OpenUrl(url);

    /// <summary>附件块上传（首次与重试同一入口）：防重入认 UploadInFlight 不认显示态；
    /// 90 秒超时兜底转失败态给重试，不许无限卡「上传中…」。</summary>
    internal async Task RetryImageSegmentAsync(ComposeImageSegmentViewModel seg)
    {
        if (seg.PendingBytes is null || seg.UploadInFlight || seg.Removed) return;
        seg.UploadInFlight = true;
        seg.IsUploading = true; seg.IsFailed = false;
        PostCommand.NotifyCanExecuteChanged();
        using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(90));
        seg.UploadCts = cts;
        try
        {
            using var ms = new System.IO.MemoryStream(seg.PendingBytes);
            var up = await _app.Data.Compose.UploadMediaAsync(ms, seg.FileName, seg.ContentType, cts.Token);
            if (seg.Removed) return;
            seg.Url = up.Url;
            seg.PendingBytes = null;
            // 预热图片缓存：切预览/发出去看详情时直接命中，不再等图床慢下载
            _ = Ynhuit.Services.Images.ImageLoader.Current.LoadAsync(up.Url, 1440);
            if (IsMarkdown)
            {
                // 上传期间切到了 MD 模式：把图追加进正文，不拿旧分段覆盖用户在 MD 里的编辑
                if (!(Body ?? "").Contains(up.Url))
                    Body = ((Body ?? "").TrimEnd('\n') + $"\n\n![{seg.Alt}]({up.Url})\n").TrimStart('\n');
            }
            else if (Segments.Contains(seg)) SyncBodyFromSegments();
            else { Segments.Add(seg); SyncBodyFromSegments(); }
        }
        catch (OperationCanceledException) when (seg.Removed) { /* 用户删了块，静默 */ }
        catch (Exception e) { if (!seg.Removed) { seg.IsFailed = true; _app.ReportError(e); } }
        finally
        {
            seg.UploadInFlight = false;
            seg.UploadCts = null;
            seg.IsUploading = false;
            PostCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>普通模式加图：附件块竖排（图标+截断文件名+×），上传进度/失败重试在块内，不露裸链接。</summary>
    internal async Task AddNormalImageAsync(Services.PickedMedia picked)
    {
        byte[] bytes;
        await using (picked.Content)
        {
            using var ms = new System.IO.MemoryStream();
            await picked.Content.CopyToAsync(ms);
            bytes = ms.ToArray();
        }
        var seg = new ComposeImageSegmentViewModel(this, picked.FileName, "")
        {
            FileName = picked.FileName, ContentType = picked.ContentType,
            PendingBytes = bytes, IsUploading = true,
        };
        // 插在最后一个文本段之前（图跟在正文后面），多图竖排
        var insertAt = Segments.Count;
        if (insertAt > 0 && Segments[^1] is ComposeTextSegmentViewModel last && last.Text.Trim().Length == 0)
            insertAt--;
        Segments.Insert(insertAt, seg);
        PostCommand.NotifyCanExecuteChanged();
        await RetryImageSegmentAsync(seg);
    }

    public bool HasUploadingSegment => Segments.OfType<ComposeImageSegmentViewModel>().Any(s => s.IsUploading);

    // ---- 模式切换：不丢内容 ----
    internal void EnterMarkdown() { if (!IsMarkdown) ToggleMarkdown(); }

    partial void OnIsMarkdownChanged(bool value)
    {
        if (!value)
        {
            IsPreview = false;
            // MD 里的标识语法抽回标识状态，正文不留明文
            var (flair, rest) = FlairCodec.ExtractSyntax(Body);
            if (flair is not null) { Flair = flair; Body = rest; }
            RebuildSegments();
        }
        OnPropertyChanged(nameof(TitleFontSize));
        OnPropertyChanged(nameof(ShowInsertChips));
        OnPropertyChanged(nameof(ShowStatusBar));
    }

    public double TitleFontSize => 27; // MD 与普通同大标题（仿干净笔记编辑器，不再压一行小字）
    public bool ShowInsertChips => IsMarkdown && !IsPreview;

    // ---- MD 预览切段：与帖子详情同一路径（脚注预处理 → %[平台](链接) 文档卡原地切段），
    // 预览不能裸 MarkdownView 直渲正文，否则 % 裸露、平台名变普通链接（2026-12-16 真机）。
    public ObservableCollection<object> PreviewSegments { get; } = new();

    partial void OnIsPreviewChanged(bool value)
    {
        if (value) RefreshPreviewSegments();
    }

    public void RefreshPreviewSegments()
    {
        var footnotes = MarkdownFootnotes.Process(Body ?? "");
        var pool = new Dictionary<string, Queue<Post.DocCardViewModel>>();
        foreach (var item in PreviewSegments.OfType<Post.DocCardViewModel>())
        {
            if (!pool.TryGetValue(item.Key, out var q)) pool[item.Key] = q = new Queue<Post.DocCardViewModel>();
            q.Enqueue(item);
        }
        var keep = new List<object>();
        foreach (var seg in DocEmbedParser.SplitSegments(footnotes.Body))
        {
            if (seg is DocCardSegment dc)
            {
                var card = pool.TryGetValue(dc.Embed.Key, out var q) && q.Count > 0
                    ? q.Dequeue()
                    : new Post.DocCardViewModel(_app, dc.Embed);
                keep.Add(card);
                card.EnsureLoaded();
            }
            else if (((DocTextSegment)seg).Text.Trim().Length > 0)
            {
                // 视频链接（B站/YouTube/niconico/AcFun）预览同详情出视频卡，粘贴即认；
                // 文本段抽掉视频链接，卡按出现顺序跟在文本段后（同 feed/详情位置口径）。
                var (display, embeds) = VideoLinkParser.Split(((DocTextSegment)seg).Text);
                if (!string.IsNullOrWhiteSpace(display))
                    keep.Add(new Post.BodyTextSegmentViewModel(display));
                foreach (var e in embeds) keep.Add(e);
            }
        }
        if (footnotes.HasFootnotes)
            keep.Add(new Post.BodyFootnoteSegmentViewModel(footnotes.Footnotes));
        PreviewSegments.Clear();
        foreach (var item in keep) PreviewSegments.Add(item);
    }
    public bool ShowBodyPlaceholder => !IsMarkdown && string.IsNullOrEmpty(Body);
    public bool ShowStatusBar => IsMarkdown;

    // ---- 状态栏：撤销/重做/大纲/查找/字数/草稿 ----
    private readonly List<string> _undo = new();
    private readonly List<string> _redo = new();
    private string _lastSnapshot = "";
    private DateTime _lastSnapshotAt = DateTime.MinValue;
    private bool _applyingHistory;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string WordCountText => Loc.T("compose.wordCount", (Body ?? "").Count(c => !char.IsWhiteSpace(c)));

    [ObservableProperty] public partial string DraftStateText { get; private set; } = "";
    [ObservableProperty] public partial bool IsFindOpen { get; set; }
    [ObservableProperty] public partial string? FindText { get; set; }
    public event EventHandler<string>? FindNextRequested;

    [RelayCommand]
    private void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Add(Body ?? "");
        var prev = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        _applyingHistory = true; Body = prev; _applyingHistory = false;
        _lastSnapshot = prev;
        NotifyHistory();
    }

    [RelayCommand]
    private void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Add(Body ?? "");
        var next = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        _applyingHistory = true; Body = next; _applyingHistory = false;
        _lastSnapshot = next;
        NotifyHistory();
    }

    private void NotifyHistory()
    {
        OnPropertyChanged(nameof(CanUndo)); OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged(); RedoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand] private void ToggleFind() => IsFindOpen = !IsFindOpen;
    [RelayCommand] private void FindNext() { if (!string.IsNullOrEmpty(FindText)) FindNextRequested?.Invoke(this, FindText); }

    /// <summary>大纲：正文标题行列表，点一条跳到该行（View 负责定位光标）。</summary>
    public IReadOnlyList<string> OutlineHeadings => (Body ?? "").Split('\n')
        .Where(l => Regex.IsMatch(l, @"^#{1,6}\s+\S")).Select(l => l.Trim()).ToList();
    [ObservableProperty] public partial bool IsOutlineOpen { get; set; }
    [RelayCommand] private void ToggleOutline() => IsOutlineOpen = !IsOutlineOpen;
    public event EventHandler<string>? OutlineJumpRequested;
    [RelayCommand]
    private void JumpOutline(string heading) { IsOutlineOpen = false; OutlineJumpRequested?.Invoke(this, heading); }

    // ---- 插入小片 ----
    [RelayCommand] private void InsertHeading() => InsertText?.Invoke(this, "\n## ");
    [RelayCommand] private void InsertList() => InsertText?.Invoke(this, "\n- ");
    [RelayCommand] private void InsertTable() => InsertText?.Invoke(this, "\n| 列1 | 列2 |\n| --- | --- |\n|  |  |\n");
    [RelayCommand] private void InsertCodeBlock() => InsertText?.Invoke(this, "\n```\n\n```\n");
    [RelayCommand]
    private void InsertFootnote()
    {
        var n = Regex.Matches(Body ?? "", @"\[\^(\d+)\]").Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max() + 1;
        InsertText?.Invoke(this, $"[^{n}]");
        // 定义行追加到文末（不抢光标：直接改 Body，光标留在引用处由 View 的 InsertText 决定）
        Body = (Body ?? "").TrimEnd('\n') + $"\n\n[^{n}]: ";
    }

    /// <summary>公式插入（2026-12-17 用户拍板）：插入 $$…$$ 光标放中间，选中文本时包裹选中内容。
    /// WrapSelection 无选区时 SelectionStart=End=a+前缀长，正好居中。</summary>
    [RelayCommand] private void InsertFormula() => WrapSelection?.Invoke(this, ("$$", "$$"));

    /// <summary>嵌入文档：选平台粘链接生成 %[平台](链接) 一行。MD 模式插光标处显源码；
    /// 普通模式成卡片块（同图片附件块），模式切换不丢。</summary>
    [RelayCommand]
    private void InsertDoc() => _app.Sheets.Show(new DocEmbedSheetViewModel(_app, line =>
    {
        if (IsMarkdown)
        {
            InsertText?.Invoke(this, "\n" + line + "\n");
            return;
        }
        var embed = DocEmbedParser.Extract(line).FirstOrDefault();
        if (embed is null) return;
        var insertAt = Segments.Count;
        if (insertAt > 0 && Segments[^1] is ComposeTextSegmentViewModel last && last.Text.Trim().Length == 0)
            insertAt--;
        Segments.Insert(insertAt, new ComposeDocSegmentViewModel(this, embed));
        SyncBodyFromSegments();
    }));

    // ---- 正文变化：历史快照 + 草稿自动保存 + 分段同步 ----
    partial void OnBodyChanged(string? value)
    {
        OnPropertyChanged(nameof(WordCountText));
        OnPropertyChanged(nameof(ShowBodyPlaceholder));
        if (IsOutlineOpen) OnPropertyChanged(nameof(OutlineHeadings)); // 大纲没打开别每击键全量扫标题
        if (!_applyingHistory)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastSnapshotAt).TotalMilliseconds > 900 && _lastSnapshot != (value ?? ""))
            {
                _undo.Add(_lastSnapshot);
                if (_undo.Count > 100) _undo.RemoveAt(0);
                _redo.Clear();
                _lastSnapshot = value ?? "";
                _lastSnapshotAt = now;
                NotifyHistory();
            }
        }
        if (!IsMarkdown && !_syncingSegments) RebuildSegments();
        if (IsPreview) RefreshPreviewSegments();
        SaveDraftSoon();
    }

    partial void OnTitleChanged(string? value) => SaveDraftSoon();

    private Avalonia.Threading.DispatcherTimer? _draftTimer;
    private void SaveDraftSoon()
    {
        if (IsEditing || IsCrosspost || IsQuote) return;
        // 防抖计时器复用一个：旧版每击键起一个 Task.Run+Delay，大文档打字事件风暴
        _draftTimer ??= new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _draftTimer.Stop();
        _draftTimer.Tick -= OnDraftTimerTick;
        _draftTimer.Tick += OnDraftTimerTick;
        _draftTimer.Start();
    }

    private void OnDraftTimerTick(object? sender, EventArgs e)
    {
        _draftTimer?.Stop();
        SaveDraftNow();
    }

    /// <summary>立即保存草稿（自动保存防抖到点 / 退出时）：多份草稿 upsert，含图片媒体；空内容删该草稿。</summary>
    internal void SaveDraftNow()
    {
        if (IsEditing || IsCrosspost || IsQuote) return;
        DraftId ??= Guid.NewGuid().ToString("N");
        var draft = new ComposeDraft
        {
            Id = DraftId,
            Community = Community,
            Title = Title,
            Body = Body,
            IsMarkdown = IsMarkdown,
            FlairSyntax = Flair?.ToSyntax() ?? "",
            Media = Media.Where(m => m.MediaId is not null)
                .Select(m => new DraftMedia { Name = m.Name, MediaId = m.MediaId }).ToList(),
        };
        ComposeDraftStore.Upsert(draft);
        DraftStateText = draft.HasContent ? Loc.T("compose.draftSaved") : "";
    }

    internal void RestoreDraftIfAny()
    {
        if (IsEditing || IsCrosspost || IsQuote) return;
        // 指定草稿（草稿列表点开）恢复那份；普通新建入口恢复最近一份（保持原单草稿手感）
        var draft = DraftId is not null ? ComposeDraftStore.Get(DraftId)
            : (Community is null && Title is null && Body is null
                ? ComposeDraftStore.LoadAll().FirstOrDefault() : null);
        if (draft is null) return;
        DraftId = draft.Id;
        Community = _preselectedCommunity ?? draft.Community;
        Title = draft.Title;
        Body = draft.Body;
        IsMarkdown = draft.IsMarkdown;
        var (flair, _) = FlairCodec.ExtractSyntax(draft.FlairSyntax);
        Flair = flair;
        Media.Clear();
        foreach (var m in draft.Media)
            Media.Add(new MediaChip(m.Name) { MediaId = m.MediaId, IsUploading = false });
        if (!IsMarkdown) RebuildSegments();
        DraftStateText = Loc.T("compose.draftSaved");
    }

    internal void ClearDraft()
    {
        _draftTimer?.Stop();
        if (DraftId is not null) ComposeDraftStore.Delete(DraftId);
        DraftId = null;
        UserSettings.Current.ComposeDraft = "";
        DraftStateText = "";
    }

    /// <summary>发布序列化：抽标识语法/状态 → 载体藏正文头；普通纯文字 contentType=1，
    /// 带图/复杂结构底层 Markdown。返回 (发布正文, 是否 Markdown)。</summary>
    public (string? Body, bool IsMarkdown) SerializeForPublish()
    {
        var (syntaxFlair, rest) = FlairCodec.ExtractSyntax(Body);
        var flair = syntaxFlair ?? Flair;
        var effectiveMarkdown = IsMarkdown || ComposeBodySegments.NeedsMarkdown(rest);
        var body = string.IsNullOrWhiteSpace(rest) ? null : rest;
        if (flair is not null) body = FlairCodec.Attach(body, flair);
        return (body, effectiveMarkdown);
    }
}
