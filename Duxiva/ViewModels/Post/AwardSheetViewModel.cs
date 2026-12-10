using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Post;

public sealed partial class AwardItemViewModel(AwardDto dto) : ObservableObject
{
    public AwardDto Dto { get; } = dto;
    public string IconUrl => Dto.Icon;
    public bool IsFree => Dto.Cost == 0;
    public string CostText => Dto.Cost.ToString();
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>
/// 「给予奖励」弹窗（帖子菜单「奖励此帖子」、评论下方奖章按钮）。
/// 后端：IInteractionService.GetAwardsAsync（奖励列表 + 金币余额），GiveAwardAsync（赠送，可附消息）。
/// </summary>
public partial class AwardSheetViewModel : ViewModelBase
{
    public const int MaxMessage = 100;
    private readonly AppServices _app;
    private readonly string _thingId;
    private readonly Action? _onGiven;

    public AwardSheetViewModel(AppServices app, string thingId, Action? onGiven = null)
    {
        _app = app;
        _thingId = thingId;
        _onGiven = onGiven;
        _ = Load.RunAsync(async () =>
        {
            var cat = await app.Data.Interactions.GetAwardsAsync(thingId);
            Balance = cat.Balance;
            Notice = cat.Notice;
            Awards = cat.Awards.Select(a => new AwardItemViewModel(a)).ToList();
            if (Awards.Count > 0) Select(Awards[0]);
        });
    }

    public AwardSheetViewModel() : this(new AppServices(), "t3_demo") { }

    public LoadState Load { get; } = new();

    [ObservableProperty] public partial int Balance { get; private set; }
    [ObservableProperty] public partial string? Notice { get; private set; }
    [ObservableProperty] public partial List<AwardItemViewModel> Awards { get; private set; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GiveText))]
    [NotifyCanExecuteChangedFor(nameof(GiveCommand))]
    public partial AwardItemViewModel? Selected { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemainingText))]
    public partial string? Message { get; set; }

    public string RemainingText => (MaxMessage - (Message?.Length ?? 0)).ToString();

    public string GiveText => Selected is null || Selected.IsFree ? Loc.T("award.giveFree") : Loc.P("award.give", Selected.Dto.Cost);

    [RelayCommand]
    private void Select(AwardItemViewModel a)
    {
        foreach (var x in Awards) x.IsSelected = x == a;
        Selected = a;
    }

    private bool CanGive => Selected is not null;

    [RelayCommand(CanExecute = nameof(CanGive))]
    private async Task Give()
    {
        if (Selected is not { } a) return;
        if (a.Dto.Cost > Balance) { _app.Toast(Loc.T("award.notEnough")); return; }
        try
        {
            await _app.Data.Interactions.GiveAwardAsync(_thingId, a.Dto.Id, string.IsNullOrWhiteSpace(Message) ? null : Message.Trim());
            _app.Sheets.Close();
            _app.Toast(Loc.T("award.given", a.Dto.Name));
            _onGiven?.Invoke();
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand]
    private void OpenTerms() => _app.OpenUrl("https://www.duxiva.com/policies/earn-terms");

    [RelayCommand] private void Close() => _app.Sheets.Close();
}
