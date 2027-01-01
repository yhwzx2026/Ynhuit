using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Ynhuit.ViewModels;

namespace Ynhuit;

/// <summary>
/// ViewModel → View 映射。用显式注册代替反射，Android Release 裁剪/AOT 下也安全。
/// 新增页面时在 Map 里加一行。
/// </summary>
public class ViewLocator : IRecyclingDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Map = new()
    {
        [typeof(ViewModels.Shell.MainShellViewModel)] = () => new Views.Shell.MainShellView(),
        [typeof(ViewModels.Auth.WelcomeViewModel)] = () => new Views.Auth.WelcomeView(),
        [typeof(ViewModels.Post.ActionMenuSheetViewModel)] = () => new Views.Post.ActionMenuSheet(),
        [typeof(ViewModels.Post.AwardSheetViewModel)] = () => new Views.Post.AwardSheet(),
        [typeof(ViewModels.Post.ReportSheetViewModel)] = () => new Views.Post.ReportSheet(),
        [typeof(ViewModels.Post.CustomFeedSheetViewModel)] = () => new Views.Post.CustomFeedSheet(),
        [typeof(ViewModels.Post.UserFlairSheetViewModel)] = () => new Views.Post.UserFlairSheet(),
        [typeof(ViewModels.Profile.SocialLinkSheetViewModel)] = () => new Views.Profile.SocialLinkSheet(),
        [typeof(ViewModels.Compose.DiscardPostSheetViewModel)] = () => new Views.Compose.DiscardPostSheet(),
        [typeof(ViewModels.Compose.FlairEditorSheetViewModel)] = () => new Views.Compose.FlairEditorSheet(),
        [typeof(ViewModels.Compose.DocEmbedSheetViewModel)] = () => new Views.Compose.DocEmbedSheet(),
        [typeof(ViewModels.Settings.McpEnableSheetViewModel)] = () => new Views.Settings.McpEnableSheet(),
        [typeof(ViewModels.Settings.ApiKeySheetViewModel)] = () => new Views.Settings.ApiKeySheet(),
        [typeof(ViewModels.Post.ConfirmSheetViewModel)] = () => new Views.Post.ConfirmSheet(),
        [typeof(ViewModels.Profile.FeedOptionsSheetViewModel)] = () => new Views.Profile.FeedOptionsSheet(),
        [typeof(ViewModels.Profile.ContributionsSheetViewModel)] = () => new Views.Profile.ContributionsSheet(),
        [typeof(ViewModels.Profile.ActiveBoardsSheetViewModel)] = () => new Views.Profile.ActiveBoardsSheet(),
        [typeof(ViewModels.Profile.AchievementsViewModel)] = () => new Views.Profile.AchievementsView(),
        [typeof(ViewModels.Community.CommunityNotifySheetViewModel)] = () => new Views.Community.CommunityNotifySheet(),
        [typeof(ViewModels.Community.BestContentSheetViewModel)] = () => new Views.Community.BestContentSheet(),
        [typeof(ViewModels.Community.CommunityAboutViewModel)] = () => new Views.Community.CommunityAboutView(),
        [typeof(ViewModels.Community.ModMailViewModel)] = () => new Views.Community.ModMailView(),
        [typeof(ViewModels.Moderation.ModHubViewModel)] = () => new Views.Moderation.ModHubView(),
        [typeof(ViewModels.Moderation.ModQueueViewModel)] = () => new Views.Moderation.ModQueueView(),
        [typeof(ViewModels.Moderation.ModRulesViewModel)] = () => new Views.Moderation.ModRulesView(),
        [typeof(ViewModels.Moderation.ModBansViewModel)] = () => new Views.Moderation.ModBansView(),
        [typeof(ViewModels.Moderation.ModLogViewModel)] = () => new Views.Moderation.ModLogView(),
        [typeof(ViewModels.Moderation.BaSettingsViewModel)] = () => new Views.Moderation.BaSettingsView(),
        [typeof(ViewModels.Moderation.BaManagersViewModel)] = () => new Views.Moderation.BaManagersView(),
        [typeof(ViewModels.Moderation.CarrierEditViewModel)] = () => new Views.Moderation.CarrierEditView(),
        [typeof(ViewModels.Post.ShareSheetViewModel)] = () => new Views.Post.ShareSheet(),
        [typeof(ViewModels.Post.CommentSortSheetViewModel)] = () => new Views.Post.CommentSortSheet(),
        [typeof(ViewModels.Compose.CreatePostViewModel)] = () => new Views.Compose.CreatePostView(),
        [typeof(ViewModels.Compose.DraftsViewModel)] = () => new Views.Compose.DraftsView(),
        [typeof(ViewModels.Compose.CommunityPickerSheetViewModel)] = () => new Views.Compose.CommunityPickerSheet(),
        [typeof(ViewModels.Auth.AuthSheetViewModel)] = () => new Views.Auth.AuthSheet(),
        [typeof(ViewModels.Auth.AuthFormViewModel)] = () => new Views.Auth.AuthFormView(),
        [typeof(ViewModels.Auth.RegisterViewModel)] = () => new Views.Auth.RegisterView(),
        [typeof(ViewModels.Feed.HomeFeedViewModel)] = () => new Views.Feed.HomeFeedView(),
        [typeof(ViewModels.Feed.PostCardViewModel)] = () => new Views.Feed.PostCardView(),
        [typeof(ViewModels.Community.CommunitiesTabViewModel)] = () => new Views.Community.CommunitiesTabView(),
        [typeof(ViewModels.Inbox.InboxViewModel)] = () => new Views.Inbox.InboxView(),
        [typeof(ViewModels.Community.CommunityViewModel)] = () => new Views.Community.CommunityView(),
        [typeof(ViewModels.Settings.OptionSheetViewModel)] = () => new Views.Settings.OptionSheet(),
        [typeof(ViewModels.Community.ModWelcomeSheetViewModel)] = () => new Views.Community.ModWelcomeSheet(),
        [typeof(ViewModels.Profile.ProfileViewModel)] = () => new Views.Profile.ProfileView(),
        [typeof(ViewModels.Profile.AccountSheetViewModel)] = () => new Views.Profile.AccountSheet(),
        [typeof(ViewModels.Profile.MyAccountSheetViewModel)] = () => new Views.Profile.MyAccountSheet(),
        [typeof(ViewModels.Profile.HistoryViewModel)] = () => new Views.Profile.HistoryView(),
        [typeof(ViewModels.Profile.EditProfileViewModel)] = () => new Views.Profile.EditProfileView(),
        [typeof(ViewModels.Search.SearchViewModel)] = () => new Views.Search.SearchView(),
        [typeof(ViewModels.Search.SearchResultsViewModel)] = () => new Views.Search.SearchResultsView(),
        [typeof(ViewModels.Ads.AdPersonalizationSheetViewModel)] = () => new Views.Ads.AdPersonalizationSheet(),
        [typeof(ViewModels.Home.DevHomeViewModel)] = () => new Views.Home.DevHomeView(),
        [typeof(ViewModels.Home.ListKitTestViewModel)] = () => new Views.Home.ListKitTestView(),
        [typeof(ViewModels.Home.DrawnCardAbViewModel)] = () => new Views.Home.DrawnCardAbView(),
        [typeof(ViewModels.Feed.FeedPageViewModel)] = () => new Views.Feed.FeedPageView(),
        [typeof(ViewModels.Shell.InfoPageViewModel)] = () => new Views.Shell.InfoPageView(),
        [typeof(ViewModels.Shell.AboutViewModel)] = () => new Views.Shell.AboutView(),
        [typeof(ViewModels.Shell.WebPageViewModel)] = () => new Views.Shell.WebPageView(),
        [typeof(ViewModels.Shell.CustomFeedsViewModel)] = () => new Views.Shell.CustomFeedsView(),
        [typeof(ViewModels.Settings.SettingsViewModel)] = () => new Views.Settings.SettingsPageView(),
        [typeof(ViewModels.Settings.SettingsPageViewModel)] = () => new Views.Settings.SettingsPageView(),
        [typeof(ViewModels.Settings.DockOrderViewModel)] = () => new Views.Settings.DockOrderView(),
        [typeof(ViewModels.Bots.BotsHubViewModel)] = () => new Views.Bots.BotsHubView(),
        [typeof(ViewModels.Bots.BotDmListViewModel)] = () => new Views.Bots.BotDmListView(),
        [typeof(ViewModels.Bots.BotPanelViewModel)] = () => new Views.Bots.BotPanelView(),
        [typeof(ViewModels.Bots.BotChatViewModel)] = () => new Views.Bots.BotChatView(),
        [typeof(ViewModels.Inbox.ChatViewModel)] = () => new Views.Inbox.ChatView(),
        [typeof(ViewModels.Inbox.GroupShareViewModel)] = () => new Views.Inbox.GroupShareView(),
        [typeof(ViewModels.Inbox.ForwardSheetViewModel)] = () => new Views.Inbox.ForwardSheetView(),
        [typeof(ViewModels.Bots.BotCreateGuideViewModel)] = () => new Views.Bots.BotCreateGuideView(),
        [typeof(ViewModels.Bots.BotImagePickerSheetViewModel)] = () => new Views.Bots.BotImagePickerSheet(),
        [typeof(ViewModels.Bots.BotHomeCommunitySheetViewModel)] = () => new Views.Bots.BotHomeCommunitySheet(),
        [typeof(ViewModels.Bots.BotProfileViewModel)] = () => new Views.Bots.BotProfileView(),
        [typeof(ViewModels.Post.PostDetailViewModel)] = () => new Views.Post.PostDetailView(),
        [typeof(ViewModels.Media.MediaViewerViewModel)] = () => new Views.Media.MediaViewerView(),
        [typeof(ViewModels.Post.CommentViewModel)] = () => new Views.Post.CommentItemView(),
        [typeof(ViewModels.Video.VideoPostViewModel)] = () => new Views.Video.VideoPostView(),
        [typeof(ViewModels.Post.CommentComposerViewModel)] = () => new Views.Post.CommentComposerSheet(),
        [typeof(ViewModels.CreateCommunity.CreateCommunityViewModel)] = () => new Views.CreateCommunity.CreateCommunityView(),
        [typeof(ViewModels.CreateCommunity.ThoughtsStepViewModel)] = () => new Views.CreateCommunity.ThoughtsStepView(),
        [typeof(ViewModels.CreateCommunity.TopicStepViewModel)] = () => new Views.CreateCommunity.TopicStepView(),
        [typeof(ViewModels.CreateCommunity.NameStepViewModel)] = () => new Views.CreateCommunity.NameStepView(),
        [typeof(ViewModels.CreateCommunity.ReviewStepViewModel)] = () => new Views.CreateCommunity.ReviewStepView(),
        [typeof(ViewModels.CreateCommunity.CommunityTypeSheetViewModel)] = () => new Views.CreateCommunity.CommunityTypeSheet(),
    };

    // 列表行类型：容器回收时复用已有视图，只换 DataContext。
    // 之前 ViewLocator 只实现 IDataTemplate，VirtualizingStackPanel 回收容器后
    // ContentPresenter 每次都 new PostCardView（真机探针：每张卡 create≈20-100ms + measure≈30ms）。
    private static readonly HashSet<Type> Recyclable = new()
    {
        typeof(ViewModels.Feed.PostCardViewModel),
    };

    public Control? Build(object? data, Control? existing)
    {
        if (existing is not null && data is not null
            && Recyclable.Contains(data.GetType())
            && Map.TryGetValue(data.GetType(), out _)
            && existing.GetType() == typeof(Views.Feed.PostCardView))
            return existing;
        return Build(data);
    }

    public Control? Build(object? param)
    {
        if (param is null) return null;
        return Map.TryGetValue(param.GetType(), out var factory)
            ? factory()
            : new TextBlock { Text = "未注册的页面：" + param.GetType().Name };
    }

    public bool Match(object? data) => data is ViewModelBase;
}
