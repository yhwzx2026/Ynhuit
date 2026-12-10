using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.CreateCommunity;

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

    public CreateCommunityViewModel(AppServices app)
    {
        _app = app;
        Thoughts = new ThoughtsStepViewModel(app.Sheets);
        Topic = new TopicStepViewModel();
        Naming = new NameStepViewModel();
        _steps = new() { Thoughts, Topic, Naming };
        foreach (var s in _steps) s.PropertyChanged += OnStepChanged;
        CurrentStep = Thoughts;
    }

    public CreateCommunityViewModel() : this(new AppServices()) { }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Progress))]
    [NotifyCanExecuteChangedFor(nameof(ContinueCommand))]
    public partial WizardStepViewModel CurrentStep { get; private set; }

    /// <summary>后退切换时让过渡动画反向。</summary>
    [ObservableProperty]
    public partial bool IsGoingBack { get; private set; }

    private int Index => _steps.IndexOf(CurrentStep);

    /// <summary>截图里第 1/2/3 步分别约 25% / 50% / 75%，最后一步（版主欢迎）在社区页完成。</summary>
    public double Progress => (Index + 1) / (double)(_steps.Count + 1);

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

    /// <summary>完成：把向导内容提交给 ICommunityService.CreateCommunityAsync，进入新社区主页并弹出「欢迎加入版主团队」。</summary>
    private async Task SubmitAsync()
    {
        if (IsSubmitting) return;
        IsSubmitting = true;
        try
        {
            var req = new Models.CreateCommunityRequest(
                Naming.Name ?? "NewCommunity", Thoughts.Description ?? "",
                Thoughts.Type.ToString().ToLowerInvariant(), Thoughts.IsMature,
                Topic.Selected is { } t ? new List<string> { t.Name } : new List<string>());
            var info = await _app.Data.Communities.CreateCommunityAsync(req);
            _app.Nav.Replace(new Community.CommunityViewModel(_app, info));
            _app.Sheets.Show(new Community.ModWelcomeSheetViewModel(_app, info.Name));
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
