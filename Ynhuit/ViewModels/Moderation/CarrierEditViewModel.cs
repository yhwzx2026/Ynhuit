using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Moderation;

/// <summary>
/// 版主工具「编辑介绍 / 编辑规则」：内容存板块载体帖（标题明文 + 零宽识别符，正文 Markdown）。
/// 有合格载体就编辑原帖，没有就新建；保存后板块详情「描述 / 社区规则」区渲染这份正文。
/// 载体帖在 Ynhuit 内全隐藏，其他云湖客户端会看到一篇普通帖「板块介绍 / 板块规则」。
/// </summary>
public partial class CarrierEditViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly BoardCarrierType _type;

    public CarrierEditViewModel(AppServices app, string community, BoardCarrierType type)
    {
        _app = app;
        Community = community;
        _type = type;
        _ = LoadAsync();
    }

    public CarrierEditViewModel() : this(new AppServices(), "AgeOfCivilization", BoardCarrierType.Intro) { }

    public string Community { get; }
    public string Title => "v/" + Community;
    public string Heading => _type == BoardCarrierType.Rules ? "编辑规则" : "编辑介绍";
    public string Hint => _type == BoardCarrierType.Rules
        ? "保存后显示在板块详情的「社区规则」区，支持 Markdown。"
        : "保存后显示在板块详情的「描述」区，支持 Markdown。";
    public LoadState Load { get; } = new();

    [ObservableProperty] public partial string Body { get; set; } = "";
    [ObservableProperty] public partial bool HasExisting { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    [RelayCommand]
    private async Task LoadAsync()
    {
        await Load.RunAsync(async () =>
        {
            var (postId, body) = await _app.Data.Communities.GetCarrierForEditAsync(Community, _type);
            HasExisting = postId is not null;
            Body = body;
        });
        SaveCommand.NotifyCanExecuteChanged();
    }

    private bool CanSave => !IsSaving && Load.HasLoaded;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        IsSaving = true;
        try
        {
            await _app.Data.Communities.SaveCarrierAsync(Community, _type, Body ?? "");
            _app.Toast(_type == BoardCarrierType.Rules ? "社区规则已保存" : "板块介绍已保存");
            _app.Nav.GoBack();
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsSaving = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
