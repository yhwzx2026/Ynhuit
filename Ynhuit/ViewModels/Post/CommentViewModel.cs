using Ynhuit.Services;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Media;
using Ynhuit.Models;

namespace Ynhuit.ViewModels.Post;

/// <summary>
/// 评论树节点。页面用扁平列表（按深度缩进 + 竖线）显示，折叠时子孙不进入列表。
/// </summary>
public partial class CommentViewModel : ViewModelBase, IOriginalToggle
{
    public const double IndentStep = 20;

    private readonly PostDetailViewModel _owner;

    public CommentViewModel(PostDetailViewModel owner, CommentDto dto, int depth, CommentViewModel? parent)
    {
        _owner = owner;
        Parent = parent;
        Depth = depth;
        Id = dto.Id;
        AvatarUrl = dto.AvatarUrl;
        Author = dto.Author;
        Age = Loc.Age(dto.Age);
        Body = dto.IsDeleted ? Loc.D(dto.Body) : dto.Body;
        // 服务端扁平文本“回复 @[id:昵称]:”：这条若已挂在被 @ 的那条下面，前缀只是重复信息，去掉；
        // 挂不过去时前缀是唯一的指向信号，原样保留。直接父级不是被 @ 的人时再看祖先链——回复自己 /
        // 回复同串里更早的自己人时，直接父级可能是别人，但 @ 的那个人就在祖先链里，前缀同样是重复信息。
        if (Parent is not null)
        {
            var ancestors = new System.Collections.Generic.List<string>();
            for (var a = Parent; a is not null; a = a.Parent) ancestors.Add(a.SenderId);
            Body = Ynhuit.Services.Data.Http.YunhuMappers.StripReplyMentionForAncestors(Body, ancestors);
        }
        _orig = new OriginalTextState(owner.App, dto.Id, null, dto.Body, (_, b) => { Body = b ?? ""; OnPropertyChanged(nameof(IsShowingOriginal)); });
        IsEdited = dto.Edited;
        IsMine = dto.IsMine;
        IsPending = dto.IsPending;
        SenderId = dto.SenderId;
        IsDeleted = dto.IsDeleted;
        IsApp = dto.IsApp;
        AuthorIsBot = dto.AuthorIsBot;
        AwardCount = dto.Awards;
        IsOp = dto.Author == owner.Author;
        AvatarBrush = SolidColorBrush.Parse(dto.AvatarColor ?? "#8BA2AD");
        Vote = new VoteViewModel(dto.Score, VoteViewModel.FromDir(dto.MyVote), d => owner.App.Vote(dto.Id, d));
        IsCollapsed = dto.Collapsed;
        IsSaved = dto.IsSaved;
        IsFollowing = dto.IsFollowing;
        Children = dto.Replies.Select(r => new CommentViewModel(owner, r, depth + 1, this)).ToList();
    }


    /// <summary>点评论里的云湖内部深链（post-detail / alley-detail）：转交详情页同款处理。</summary>
    [RelayCommand]
    private System.Threading.Tasks.Task OpenBodyLink(string? url) => _owner.OpenBodyLinkAsync(url);

    public CommentViewModel? Parent { get; }
    public int Depth { get; }
    /// <summary>渲染用层级：逻辑层级不封顶，但横向缩进最多收敛到这一层，再深也不继续右推（正文不被挤没）。</summary>
    public const int MaxVisualDepth = 6;
    public int VisualDepth => Depth > MaxVisualDepth ? MaxVisualDepth : Depth;
    public List<CommentViewModel> Children { get; }

    public string Id { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    public partial string? AvatarUrl { get; private set; }
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial), nameof(AuthorHandle))]
    public partial string Author { get; private set; }
    public string Initial => IsDeleted || Author.Length == 0 ? "?" : Author[..1].ToUpperInvariant();
    public string AuthorHandle => Author;

    /// <summary>当前用户是作者（服务端 viewer_is_author）。</summary>
    public bool IsMine { get; private set; }

    /// <summary>本地刚提交、还没在服务端列表里确认到（提交后消失 bug 的 pending 保留）：界面显示“发送中”，
    /// 拿到服务端版后换真身、标记消失。</summary>
    public bool IsPending { get; }

    /// <summary>评论作者云湖用户 id（comment-list 的 senderId）：点作者名进主页时按 id 查。</summary>
    public string SenderId { get; }

    /// <summary>已删除：正文「[已删除]」、作者为空，回复保留；隐藏操作栏（只能折叠）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions), nameof(Initial))]
    public partial bool IsDeleted { get; private set; }

    public bool ShowActions => IsExpanded && !IsDeleted;

    /// <summary>编辑成功：原位换正文，显示「• 已编辑」。</summary>
    public void ApplyEdit(string body)
    {
        Body = body;
        IsEdited = true;
    }

    /// <summary>与服务端 comment.ToDTO 一致：正文「[已删除]」，作者 / 头像清空。</summary>
    public void MarkDeleted()
    {
        Body = Loc.T("common.deleted");
        Author = Loc.T("common.deleted");
        AvatarUrl = null;
        IsMine = false;
        IsOp = false;
        IsDeleted = true;
    }
    public IBrush AvatarBrush { get; }
    public string Age { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial string Body { get; private set; }

    /// <summary>
    /// 评论统一按 Markdown 渲染：云湖评论没有 contentType 字段，无法区分，
    /// 但 MarkdownView 的解析是保守的（纯文本无标记时原样显示），所以纯文本评论不受影响。
    /// </summary>
    public bool IsMarkdown => true;

    private readonly OriginalTextState _orig;
    public string ThingId => Id;
    public bool IsShowingOriginal => _orig.IsShowingOriginal;
    public System.Threading.Tasks.Task ToggleOriginalAsync() => _orig.ToggleAsync();
    [ObservableProperty] public partial bool IsEdited { get; private set; }
    public bool IsApp { get; }
    /// <summary>作者是 bot（名字旁 AI 标志）。</summary>
    public bool AuthorIsBot { get; }
    [ObservableProperty] public partial bool IsOp { get; private set; }
    public int AwardCount { get; }
    public bool HasAwards => AwardCount > 0;
    public bool IsTopLevel => Depth == 0;

    /// <summary>从收件箱通知跳来的目标评论：整行淡品牌色底。</summary>
    [ObservableProperty] public partial bool IsHighlighted { get; set; }
    public VoteViewModel Vote { get; }

    /// <summary>左侧缩进宽度（含祖先竖线）</summary>
    public double IndentWidth => Depth * IndentStep;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpanded), nameof(ShowActions))]
    public partial bool IsCollapsed { get; set; }

    public bool IsExpanded => !IsCollapsed;

    /// <summary>折叠时标题行后面显示的一行预览</summary>
    public string Preview => Body.Replace('\n', ' ');

    [RelayCommand]
    private void ToggleCollapse()
    {
        IsCollapsed = !IsCollapsed;
        _owner.RebuildVisible();
    }

    [RelayCommand]
    private void Reply() => _owner.OpenComposer(this);

    public bool IsSaved { get; set; }
    public bool IsFollowing { get; set; }

    /// <summary>评论「⋮」菜单。</summary>
    [RelayCommand]
    private void OpenMenu() => _owner.OpenCommentMenu(this);

    /// <summary>评论下方奖章按钮 → 「给予奖励」弹窗。</summary>
    [RelayCommand]
    private void Award() => _owner.App.Sheets.Show(new AwardSheetViewModel(_owner.App, new AwardTarget(_owner.ThingId, CommentId: Id)));

    /// <summary>点作者名 → 用户主页（App 提示 / 已删除作者不可点；按评论里的 senderId 查，不走昵称模糊搜）。</summary>
    [RelayCommand]
    private void OpenAuthor()
    {
        if (IsApp || IsDeleted || Author is "" or Loc.DeletedMarker) return;
        Profile.ProfileViewModel.Open(_owner.App, Author, SenderId, AvatarUrl);
    }

    /// <summary>所在讨论串的一级评论。</summary>
    public CommentViewModel Root => Parent?.Root ?? this;
}
