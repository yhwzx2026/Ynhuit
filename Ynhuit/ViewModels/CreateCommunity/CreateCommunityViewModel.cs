using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.CreateCommunity;

/// <summary>
/// 创建社区向导外壳：顶栏（返回 + Logo）、进度条、当前步骤、底部「继续」按钮。
/// 返回键 / 左上角返回：先退回上一步，第一步时退出向导。
/// </summary>
public partial class CreateCommunityViewModel : ViewModelBase, IBackHandler
{
    private readonly AppServices _app;
    private readonly List<WizardStepViewModel> _steps;

    public ThoughtsStepViewModel Thoughts { get; }
    public TopicStepViewModel Topic { get; }
    public NameStepViewModel Naming { get; }
    public ReviewStepViewModel Review { get; }

    public CreateCommunityViewModel(AppServices app)
    {
        _app = app;
        Thoughts = new ThoughtsStepViewModel(app.Sheets);
        Topic = new TopicStepViewModel();
        Naming = new NameStepViewModel(app.Data.Communities.IsNameAvailableAsync, app);
        Review = new ReviewStepViewModel(Thoughts, Naming);
        _steps = new() { Thoughts, Topic, Naming, Review };
        foreach (var s in _steps) s.PropertyChanged += OnStepChanged;
        CurrentStep = Thoughts;
    }

    public CreateCommunityViewModel() : this(new AppServices()) { }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyPropertyChangedFor(nameof(ContinueText))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial WizardStepViewModel CurrentStep { get; private set; }

    /// <summary>后退切换时让过渡动画反向。</summary>
    [ObservableProperty]
    public partial bool IsGoingBack { get; private set; }

    private int Index => _steps.IndexOf(CurrentStep);

    /// <summary>截图里第 1/2/3/4 步分别约 20% / 40% / 60% / 80%，最后一步（版主欢迎）在社区页完成。</summary>
    public double Progress => (Index + 1) / (double)(_steps.Count + 1);

    /// <summary>最后一步（查看公开介绍）的按钮是「创建社区」，前面几步是「继续」。</summary>
    public string ContinueText => Index == _steps.Count - 1 ? "创建社区" : "继续";

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WizardStepViewModel.CanContinue))
            ContinueCommand.NotifyCanExecuteChanged();
    }

    private bool CanContinue() => CurrentStep.CanContinue && !IsSubmitting;

    [RelayCommand(CanExecute = nameof(CanContinue))]
    private void Continue()
    {
        if (Index < _steps.Count - 1)
        {
            IsGoingBack = false;
            CurrentStep = _steps[Index + 1];
        }
        else
        {
            _ = SubmitAsync();
        }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial bool IsSubmitting { get; private set; }

    /// <summary>完成：把向导内容提交给 ICommunityService.CreateCommunityAsync，进入新社区主页并弹出「欢迎加入版主团队」。
    /// 没选头像不提交：云湖 ba/create 要求真实头像 URL，不带头像服务端报 yunhu_1100。</summary>
    private async Task SubmitAsync()
    {
        if (IsSubmitting) return;
        if (Naming.IsUploadingAvatar) { _app.Toast("头像还在上传，稍等一下"); return; }
        if (string.IsNullOrWhiteSpace(Naming.AvatarUrl)) { _app.Toast("请先为板块选一张头像"); return; }
        IsSubmitting = true;
        try
        {
            var req = new Models.CreateCommunityRequest(
                (Naming.Name ?? "").Trim(), Review.Description ?? "",
                Thoughts.Type.ToString().ToLowerInvariant(), Thoughts.IsMature,
                Topic.Selected is { } t ? new List<string> { t.Name } : new List<string>(),
                Naming.AvatarUrl.Trim());
            var info = await _app.Data.Communities.CreateCommunityAsync(req);
            // 创建后已自动关注（云湖默认不关注自己创建的板块）：通知侧栏重拉已关注列表。
            _app.NotifyCommunitiesChanged();
            _app.Nav.Replace(new Community.CommunityViewModel(_app, info));
            _app.Sheets.Show(new Community.ModWelcomeSheetViewModel(_app, info.Name));
            if (info.AutoFollowFailed)
                _app.Toast("板块已创建，但自动关注失败，可点订阅按钮手动关注");
            else if (info.IntroCarrierFailed)
                _app.Toast("板块已创建，但公开介绍没存上，可在版主工具里补编辑介绍");
        }
        catch (System.Exception e) { _app.ReportError(e); }
        finally { IsSubmitting = false; }
    }

    [RelayCommand]
    private void Back()
    {
        if (!HandleBack()) _app.Nav.GoBack();
    }

    public bool HandleBack()
    {
        if (_app.Sheets.IsOpen) { _app.Sheets.Close(); return true; }
        if (Index == 0) return false;
        IsGoingBack = true;
        CurrentStep = _steps[Index - 1];
        return true;
    }
}
