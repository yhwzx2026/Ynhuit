using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Search;
using Ynhuit.ViewModels.Shell;

namespace Ynhuit.ViewModels.Community;

public sealed partial class RuleViewModel(int index, CommunityRule rule) : ObservableObject
{
    public string Title { get; } = $"{index}. {rule.Title}";
    public string? Detail { get; } = rule.Detail;
    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    [ObservableProperty] public partial bool IsExpanded { get; set; }

    [RelayCommand] private void Toggle() { if (HasDetail) IsExpanded = !IsExpanded; }
}

public sealed partial class ModeratorViewModel(AppServices app, CommunityModerator m)
{
    /// <summary>点版主 → 用户主页（App 不是用户，不可点）。</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Open() { if (!m.IsApp) Profile.ProfileViewModel.Open(app, m.Name); }

    public string Name { get; } = m.Name;
    public string? Flair { get; } = m.Flair;
    public bool HasFlair => !string.IsNullOrEmpty(Flair);
    public string? Badge { get; } = m.Badge;
    public bool HasBadge => !string.IsNullOrEmpty(Badge);
    public bool IsApp { get; } = m.IsApp;
}

/// <summary>
/// 社区「关于」页（点社区名 / 版主卡片按钮 / 菜单「了解有关该社区的更多信息」）：
/// 描述、话题、Subynhuit 规则（可展开）、侧边栏小组件、版主列表、已安装的应用程序。
/// 后端：ICommunityService.GetAboutAsync。
/// </summary>
public partial class CommunityAboutViewModel : ViewModelBase, IFullBleedPage
{
    public bool IsFullBleed => true;
    private readonly AppServices _app;
    private readonly CommunityViewModel? _owner;

    public CommunityAboutViewModel(AppServices app, CommunityInfo info, CommunityViewModel? owner = null)
    {
        _app = app;
        Info = info;
        _owner = owner;
        var bus = CommunityToolkit.Mvvm.Messaging.WeakReferenceMessenger.Default;
        CommunityToolkit.Mvvm.Messaging.IMessengerExtensions.Register<CommunityAboutViewModel, Ynhuit.ViewModels.Post.CommunityFollowChangedMessage>(bus, this, (r, m) =>
        {
            if (!string.Equals(m.Community, r.Info.Name, System.StringComparison.OrdinalIgnoreCase)) return;
            r.Info.IsSubscribed = m.Subscribed;
            r.OnPropertyChanged(nameof(IsSubscribed));
            r.OnPropertyChanged(nameof(SubscribeText));
        });
        _ = Load.RunAsync(async () =>
        {
            var a = await app.Data.Communities.GetAboutAsync(info.Name);
            Description = a.Description;
            RulesMarkdown = a.RulesMarkdown;
            Topic = a.Topic;
            Rules = a.Rules.Select((r, i) => new RuleViewModel(i + 1, r)).ToList();
            Widgets = a.Widgets;
            Moderators = a.Moderators.Select(m => new ModeratorViewModel(_app, m)).ToList();
            Apps = a.InstalledApps;
        });
    }

    public CommunityAboutViewModel() : this(new AppServices(), MockCatalog.AgeOfCivilization) { }

    public CommunityInfo Info { get; }
    public LoadState Load { get; } = new();
    public TabBarViewModel Tabs => _app.Tabs;

    public string Name => "v/" + Info.Name;
    public string? StatsLine => Info.StatsLine;
    public string BannerUrl => Info.Banner ?? "banner_default.png";

    [ObservableProperty] public partial string? Description { get; private set; }
    /// <summary>社区规则 Markdown（规则载体帖正文）：非空时渲染它，不显示规则列表。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRulesMarkdown))]
    public partial string? RulesMarkdown { get; private set; }
    public bool HasRulesMarkdown => !string.IsNullOrWhiteSpace(RulesMarkdown);
    [ObservableProperty] public partial string? Topic { get; private set; }
    [ObservableProperty] public partial List<RuleViewModel> Rules { get; private set; } = new();
    [ObservableProperty] public partial List<CommunityWidget> Widgets { get; private set; } = new();
    [ObservableProperty] public partial List<ModeratorViewModel> Moderators { get; private set; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasApps))]
    public partial List<string> Apps { get; private set; } = new();
    public bool HasApps => Apps.Count > 0;

    public bool IsSubscribed => Info.IsSubscribed;
    public string SubscribeText => Info.IsSubscribed ? "已订阅" : "加入";

    [RelayCommand]
    private async Task ToggleSubscribe()
    {
        await CommunityViewModel.SetSubscribedAsync(_app, Info, !Info.IsSubscribed, () =>
        {
            OnPropertyChanged(nameof(SubscribeText));
            OnPropertyChanged(nameof(IsSubscribed));
            _owner?.SyncFromInfo();
        });
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
    [RelayCommand] private void OpenSearch() => _app.Nav.Push(new SearchViewModel(_app, community: Info.Name) { MorphEntry = true }, null);
    [RelayCommand] private void Share() => CommunityViewModel.OpenShare(_app, Info);

    /// <summary>「向版主发送消息」：打开发帖页样式的私信（目前复用发帖页，收件人为 v/xxx 版主）。</summary>
    [RelayCommand] private void MessageMods() => CommunityViewModel.MessageMods(_app, Info);
}
