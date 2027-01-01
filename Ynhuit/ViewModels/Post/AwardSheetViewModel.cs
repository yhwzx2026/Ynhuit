using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Models;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Post;

public sealed partial class AwardItemViewModel(AwardDto dto) : ObservableObject
{
    public AwardDto Dto { get; } = dto;
    public string IconUrl => Dto.Icon;
    public bool HasIcon => Dto.Icon.Length > 0;
    public string NameText => Dto.Name;
    public bool IsFree => Dto.Cost == 0;
    public string CostText => Dto.Cost.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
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
    private readonly AwardTarget _target;
    private readonly Action? _onGiven;

    public AwardSheetViewModel(AppServices app, AwardTarget target, Action? onGiven = null)
    {
        _app = app;
        _target = target;
        _onGiven = onGiven;
        _ = Load.RunAsync(async () =>
        {
            var cat = await app.Data.Interactions.GetAwardsAsync(target);
            Balance = cat.Balance;
            IsCoin = cat.IsCoin;
            Notice = cat.Notice;
            Awards = cat.Awards.Select(a => new AwardItemViewModel(a)).ToList();
            if (Awards.Count > 0) Select(Awards[0]);
        });
    }

    public AwardSheetViewModel() : this(new AppServices(), new AwardTarget("t3_demo")) { }

    public LoadState Load { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BalanceText))]
    public partial double Balance { get; private set; }
    public string BalanceText => Balance.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture);
    [ObservableProperty] public partial bool IsCoin { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GiveText))]
    [NotifyCanExecuteChangedFor(nameof(GiveCommand))]
    public partial string? CustomAmount { get; set; }
    /// <summary>自定义金额（金币模式，填了覆盖档位选择）。</summary>
    public double? CustomValue => double.TryParse(CustomAmount, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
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

    public string GiveText => CustomValue is { } cv ? Loc.T("award.give.other", cv.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture))
        : Selected is null || Selected.IsFree ? Loc.T("award.giveFree") : Loc.T("award.give.other", Selected.CostText);

    [RelayCommand]
    private void Select(AwardItemViewModel a)
    {
        foreach (var x in Awards) x.IsSelected = x == a;
        Selected = a;
    }

    private bool CanGive => Selected is not null || CustomValue is not null;

    [RelayCommand(CanExecute = nameof(CanGive))]
    private async Task Give()
    {
        var cost = CustomValue ?? Selected?.Dto.Cost ?? 0;
        var awardId = CustomValue is { } cv
            ? cv.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Selected?.Dto.Id;
        if (awardId is null) return;
        if (cost > Balance) { _app.Toast(Loc.T("award.notEnough")); return; }
        try
        {
            await _app.Data.Interactions.GiveAwardAsync(_target, awardId, string.IsNullOrWhiteSpace(Message) ? null : Message.Trim());
            _app.Sheets.Close();
            _app.Toast(IsCoin
                ? Loc.T("award.coinGiven", cost.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture))
                : Loc.T("award.given", Selected!.Dto.Name));
            _onGiven?.Invoke();
        }
        catch (Exception e) { _app.ReportError(e); }
    }

    [RelayCommand]
    private void OpenTerms() => _app.OpenUrl("https://www.ynhuit.com/policies/earn-terms");

    [RelayCommand] private void Close() => _app.Sheets.Close();
}
