using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.Services.Data;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.ViewModels.Inbox;

/// <summary>
/// 群分享页 / 群详情页（2026-12-31）：应用内点云湖群链接（yhchat.com/group/homepage/{id} 外部形式、
/// yhfx.jwznb.com/share 内部形式）或会话右上进群详情，都渲染这一页，不再跳浏览器。
/// 布局照用户给的参考：胶囊 UI、长胶囊「申请加群」、其上方斜置邀请人名片（头像+“xxx 邀请你”，
/// 渐变圆角，仅分享链接带分享人时出现）、群头像/名/简介/分类框；不显成员数/建群时间/二维码。
/// 资料走 /v1/group/info；yhfx 链接先 /v1/share/info 解析目标群+分享人；加群走 /v1/friend/apply
/// （chatType=2），免审核群加入成功直接跳该群收件箱会话，需审核群如实提示申请已发送。
/// 分享弹窗问外部/内部两种形式：外部复制 yhchat 主页链接（微信可开），内部调 /v1/share/create
/// 生成 yhfx 链接复制。group/info 拉不到时可内嵌 WebView 打开原外部链接（链接不变）兜底。
/// </summary>
public partial class GroupShareViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly GroupLinkParser.GroupLink? _link;
    private string? _groupId;
    private string _seedName;
    private string? _seedAvatar;

    /// <summary>从群链接打开（外部主页 / yhfx 分享 / chat-add 深链）。</summary>
    public GroupShareViewModel(AppServices app, GroupLinkParser.GroupLink link)
    {
        _app = app;
        _link = link;
        _groupId = link.GroupId;
        _seedName = "";
        _ = LoadAsync();
    }

    /// <summary>从群会话右上打开群详情（已是成员，名字/头像先用会话的垫底）。</summary>
    public GroupShareViewModel(AppServices app, string groupId, string name, string? avatarUrl)
    {
        _app = app;
        _groupId = groupId;
        _seedName = name;
        _seedAvatar = avatarUrl;
        IsMember = true;
        _ = LoadAsync();
    }

    public GroupShareViewModel() : this(new AppServices(), "g_vibecoding", "Vibe Coding 交流群", "icon_vibecoding.png") { }

    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Name), nameof(HasAvatar), nameof(AvatarUrl), nameof(Initial),
        nameof(Introduction), nameof(HasIntroduction), nameof(CategoryName), nameof(HasCategory),
        nameof(JoinButtonText), nameof(CanJoin))]
    public partial GroupInfo? Info { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JoinButtonText), nameof(CanJoin))]
    public partial bool IsMember { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JoinButtonText), nameof(CanJoin))]
    public partial bool IsJoining { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JoinButtonText), nameof(CanJoin))]
    public partial bool Applied { get; private set; }

    /// <summary>邀请人（yhfx 分享链接的分享人；外部主页链接不带分享人则无名片）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInviter), nameof(InviterText), nameof(InviterInitial), nameof(HasInviterAvatar))]
    public partial string? InviterName { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInviterAvatar))]
    public partial string? InviterAvatarUrl { get; private set; }

    public bool HasInviter => !string.IsNullOrWhiteSpace(InviterName);
    public string InviterText => Loc.T("group.invitesYou", InviterName ?? "");
    public string InviterInitial => string.IsNullOrEmpty(InviterName) ? "?" : InviterName[..1].ToUpperInvariant();
    public bool HasInviterAvatar => !string.IsNullOrEmpty(InviterAvatarUrl);

    public string Name => Info?.Name is { Length: > 0 } n ? n : _seedName;
    public string? AvatarUrl => Info?.AvatarUrl ?? _seedAvatar;
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public string Initial => Name.Length == 0 ? "?" : Name[..1].ToUpperInvariant();
    public string Introduction => Info?.Introduction ?? "";
    public bool HasIntroduction => Introduction.Length > 0;
    public string CategoryName => Info?.CategoryName ?? "";
    public bool HasCategory => CategoryName.Length > 0;
    public string GroupIdText => _groupId is { Length: > 0 } id ? "ID " + id : "";

    public bool CanJoin => !IsJoining && !Applied && _groupId is { Length: > 0 };
    public string JoinButtonText => IsMember ? Loc.T("group.openChat")
        : Applied ? Loc.T("group.applied")
        : IsJoining ? Loc.T("group.joining")
        : Loc.T("group.applyJoin");

    private async Task LoadAsync()
    {
        await Load.RunAsync(async () =>
        {
            if (_link is { IsShareLink: true } link)
            {
                var target = await _app.Data.UserChats.ResolveShareAsync(link.ShareKey!, link.ShareTs!);
                if (target.ChatType != UserChatTypes.Group)
                    throw new ApiException(Loc.T("group.notGroupLink"), 400, null, "not_group");
                _groupId = target.ChatId;
                _seedName = target.ChatName;
                _seedAvatar = target.ImageUrl;
                OnPropertyChanged(nameof(GroupIdText));
                _ = LoadInviterAsync(target.InviterId);
            }
            if (_groupId is not { Length: > 0 }) throw new ApiException(Loc.T("group.badLink"), 400, null, "bad_link");
            Info = await _app.Data.UserChats.GetGroupInfoAsync(_groupId);
            if (!IsMember) IsMember = await IsInConversationsAsync(_groupId);
        });
    }

    private async Task LoadInviterAsync(string inviterId)
    {
        if (inviterId.Length == 0 || inviterId == _app.CurrentAccount.Id) return;
        try
        {
            var user = await _app.Data.Accounts.GetUserAsync("", inviterId);
            var name = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Name : user.DisplayName;
            if (string.IsNullOrWhiteSpace(name)) return;
            InviterName = name;
            InviterAvatarUrl = string.IsNullOrEmpty(user.Avatar) ? null : user.Avatar;
        }
        catch { /* 邀请人名片拉不到就不显，不挡群资料 */ }
    }

    /// <summary>成员判定：会话列表里有这个群（chat_type=2）就是已加入；拉不到按未加入处理（申请接口会如实报错）。</summary>
    private async Task<bool> IsInConversationsAsync(string groupId)
    {
        try
        {
            var list = await _app.Data.UserChats.ListConversationsAsync();
            return list.Any(c => c.ChatId == groupId && c.ChatType == UserChatTypes.Group);
        }
        catch { return false; }
    }

    [RelayCommand]
    private Task RetryLoad() => LoadAsync();

    [RelayCommand]
    private void Back() => _app.Nav.GoBack();

    /// <summary>长胶囊：已成员进群聊；未成员申请加群——免审核成功直接跳该群会话，需审核提示已发送。</summary>
    [RelayCommand]
    private async Task Join()
    {
        if (_groupId is not { Length: > 0 } groupId || IsJoining || Applied) return;
        if (IsMember) { OpenChat(groupId); return; }
        if (_app.BlockedByIncognito()) return;
        IsJoining = true;
        try
        {
            await _app.Data.UserChats.JoinGroupAsync(groupId);
            if (Info?.DirectJoin == true)
            {
                IsMember = true;
                _app.Toast(Loc.T("group.joined"));
                OpenChat(groupId);
            }
            else
            {
                Applied = true;
                _app.Toast(Loc.T("group.applySent"));
            }
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsJoining = false; }
    }

    private void OpenChat(string groupId)
    {
        var chat = new ChatViewModel(_app, groupId, UserChatTypes.Group, Name, AvatarUrl);
        // 从链接进来的分享页用 Replace 换成会话，返回直接回列表；群详情页（会话里进）Push 叠一层。
        if (_link is not null) _app.Nav.Replace(chat);
        else _app.Nav.Push(chat);
    }

    /// <summary>分享弹窗：先问外部/内部两种形式，再复制对应链接。</summary>
    [RelayCommand]
    private void Share()
    {
        if (_groupId is not { Length: > 0 } groupId) return;
        var s = _app.Sheets;
        var items = new List<MenuItemViewModel>
        {
            new(s, "share-external", "Ph.Link", Loc.T("group.shareExternal"),
                () => _ = _app.CopyAsync(GroupLinkParser.HomepageLinkFor(groupId), Loc.T("group.externalLinkCopied")))
            { Subtitle = Loc.T("group.shareExternalHint") },
            new(s, "share-internal", "Ph.ShareFat", Loc.T("group.shareInternal"),
                () => _ = CopyInternalLinkAsync(groupId))
            { Subtitle = Loc.T("group.shareInternalHint") },
        };
        s.Show(new ActionMenuSheetViewModel(items));
    }

    private async Task CopyInternalLinkAsync(string groupId)
    {
        try
        {
            var url = await _app.Data.UserChats.CreateShareLinkAsync(groupId, UserChatTypes.Group, Name);
            await _app.CopyAsync(url, Loc.T("group.internalLinkCopied"));
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    /// <summary>兜底：内嵌 WebView 打开原外部主页链接（链接不变），group/info 拉不到时也能看官方分享页。</summary>
    [RelayCommand]
    private void OpenOriginalPage()
    {
        var url = _link is { IsShareLink: false } ? _link.OriginalUrl
            : _groupId is { Length: > 0 } id ? GroupLinkParser.HomepageLinkFor(id) : null;
        if (url is not null) _app.Nav.Push(new Shell.WebPageViewModel(_app, url));
    }
}
