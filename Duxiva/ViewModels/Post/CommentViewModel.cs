using Duxiva.Services;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Media;
using Duxiva.Models;

namespace Duxiva.ViewModels.Post;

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
        _orig = new OriginalTextState(owner.App, dto.Id, null, dto.Body, (_, b) => { Body = b ?? ""; OnPropertyChanged(nameof(IsShowingOriginal)); });
        IsEdited = dto.Edited;
        IsMine = dto.IsMine;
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


    public CommentViewModel? Parent { get; }
    public int Depth { get; }
    public List<CommentViewModel> Children { get; }

    public string Id { get; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    public partial string? AvatarUrl { get; private set; }
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Initial))]
    public partial string Author { get; private set; }
    public string Initial => IsDeleted || Author.Length == 0 ? "?" : Author[..1].ToUpperInvariant();

    /// <summary>当前用户是作者（服务端 viewer_is_author）。</summary>
    public bool IsMine { get; private set; }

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
    private void Award() => _owner.App.Sheets.Show(new AwardSheetViewModel(_owner.App, Id));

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
