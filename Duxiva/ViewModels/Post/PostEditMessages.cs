using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Post;

/// <summary>
/// 帖子被作者编辑 / 删除后广播（WeakReferenceMessenger，弱引用不拖住页面）：
/// 信息流卡片、帖子详情、列表都按 Id 自己更新，不管操作是从哪个页面发起的。
/// </summary>
public sealed record PostEditedMessage(PostDto Post);

/// <summary>帖子已删除：列表移除卡片，详情页显示「[已删除]」。</summary>
public sealed record PostDeletedMessage(string PostId);

/// <summary>某板块的关注态变了（详情页里点订阅 / 取消订阅）：已打开的社区页按板块名同步按钮态。</summary>
public sealed record CommunityFollowChangedMessage(string Community, bool Subscribed);

/// <summary>
/// 通用确认弹窗（删除帖子 / 删除评论）：标题 + 说明 + 取消 / 红色确认按钮。
/// 点确认先关闭弹窗再执行动作（动作里可以再弹提示）。
/// </summary>
public partial class ConfirmSheetViewModel(AppServices app, string title, string? message, string confirmText, System.Action onConfirm) : ViewModelBase
{
    public ConfirmSheetViewModel() : this(new AppServices(), Loc.T("post.deleteTitle"), Loc.T("post.deleteDescShort"), Loc.T("common.delete"), () => { }) { }

    public string Title { get; } = title;
    public string? Message { get; } = message;
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public string ConfirmText { get; } = confirmText;

    [RelayCommand] private void Cancel() => app.Sheets.Close();

    [RelayCommand]
    private void Confirm()
    {
        app.Sheets.Close();
        onConfirm();
    }
}
