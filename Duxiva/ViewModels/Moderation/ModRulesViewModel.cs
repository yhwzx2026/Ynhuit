using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Models;
using Duxiva.Services;

namespace Duxiva.ViewModels.Moderation;

public sealed partial class ModRuleRowViewModel(ModRulesViewModel owner, ModRule rule) : ObservableObject
{
    public ModRule Rule { get; } = rule;

    [ObservableProperty]
    public partial int Number { get; set; }

    public string Title => Rule.Title;
    public string Description => Rule.Description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Rule.Description);
    public string AppliesText => Rule.AppliesTo switch { RuleAppliesTo.Post => "帖子", RuleAppliesTo.Comment => "评论", _ => "帖子和评论" };

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(HasDescription)); OnPropertyChanged(nameof(AppliesText));
    }

    [RelayCommand] private void Edit() => owner.BeginEdit(this);
    [RelayCommand] private void Delete() => owner.Delete(this);
    [RelayCommand] private void MoveUp() => owner.Move(this, -1);
    [RelayCommand] private void MoveDown() => owner.Move(this, 1);
}

/// <summary>社区规则：列表、增改删、上下移动；「保存」整组替换（≤ 15 条）。</summary>
public partial class ModRulesViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public ModRulesViewModel(AppServices app, string community)
    {
        _app = app;
        Community = community;
        _ = LoadAsync();
    }

    public ModRulesViewModel() : this(new AppServices(), "AgeOfCivilization") { }

    public string Community { get; }
    public LoadState Load { get; } = new();
    public ObservableCollection<ModRuleRowViewModel> Rules { get; } = new();

    public string CountText => $"{Rules.Count}/{RuleAppliesTo.MaxRules}";
    public bool CanAdd => Rules.Count < RuleAppliesTo.MaxRules && !IsEditing;
    public bool IsEmpty => Load.HasLoaded && Rules.Count == 0 && !IsEditing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsDirty { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsSaving { get; private set; }

    // ---- 编辑器（内联） ----
    private ModRuleRowViewModel? _editing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd), nameof(IsEmpty))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsEditing { get; private set; }

    [ObservableProperty]
    public partial string EditorTitle { get; private set; } = "新规则";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CommitEditCommand))]
    public partial string? EditTitle { get; set; }

    [ObservableProperty]
    public partial string? EditDescription { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppliesPost), nameof(AppliesComment), nameof(AppliesBoth))]
    public partial string EditAppliesTo { get; set; } = RuleAppliesTo.Both;

    public bool AppliesPost => EditAppliesTo == RuleAppliesTo.Post;
    public bool AppliesComment => EditAppliesTo == RuleAppliesTo.Comment;
    public bool AppliesBoth => EditAppliesTo == RuleAppliesTo.Both;

    [RelayCommand] private void SetAppliesPost() => EditAppliesTo = RuleAppliesTo.Post;
    [RelayCommand] private void SetAppliesComment() => EditAppliesTo = RuleAppliesTo.Comment;
    [RelayCommand] private void SetAppliesBoth() => EditAppliesTo = RuleAppliesTo.Both;

    private void Changed()
    {
        for (var i = 0; i < Rules.Count; i++) Rules[i].Number = i + 1;
        OnPropertyChanged(nameof(CountText)); OnPropertyChanged(nameof(CanAdd)); OnPropertyChanged(nameof(IsEmpty));
    }

    private void Fill(System.Collections.Generic.IEnumerable<ModRule> rules)
    {
        Rules.Clear();
        foreach (var r in rules.OrderBy(r => r.Position)) Rules.Add(new ModRuleRowViewModel(this, r));
        Changed();
        IsDirty = false;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        await Load.RunAsync(async () => Fill(await _app.Data.Moderation.GetRulesAsync(Community)));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void Add()
    {
        if (!CanAdd) return;
        _editing = null; EditorTitle = "新规则";
        EditTitle = null; EditDescription = null; EditAppliesTo = RuleAppliesTo.Both;
        IsEditing = true;
    }

    internal void BeginEdit(ModRuleRowViewModel row)
    {
        _editing = row; EditorTitle = $"编辑规则 {row.Number}";
        EditTitle = row.Rule.Title; EditDescription = row.Rule.Description; EditAppliesTo = row.Rule.AppliesTo;
        IsEditing = true;
    }

    private bool CanCommit => !string.IsNullOrWhiteSpace(EditTitle);

    [RelayCommand(CanExecute = nameof(CanCommit))]
    private void CommitEdit()
    {
        var title = EditTitle!.Trim();
        var desc = EditDescription?.Trim() ?? "";
        if (_editing is { } row)
        {
            row.Rule.Title = title; row.Rule.Description = desc; row.Rule.AppliesTo = EditAppliesTo;
            row.Refresh();
        }
        else
        {
            if (Rules.Count >= RuleAppliesTo.MaxRules) { _app.Toast($"最多 {RuleAppliesTo.MaxRules} 条规则"); return; }
            Rules.Add(new ModRuleRowViewModel(this, new ModRule { Title = title, Description = desc, AppliesTo = EditAppliesTo }));
        }
        IsEditing = false; _editing = null; IsDirty = true;
        Changed();
    }

    [RelayCommand] private void CancelEdit() { IsEditing = false; _editing = null; }

    internal void Delete(ModRuleRowViewModel row)
    {
        Rules.Remove(row);
        IsDirty = true;
        Changed();
    }

    internal void Move(ModRuleRowViewModel row, int delta)
    {
        var i = Rules.IndexOf(row);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Rules.Count) return;
        Rules.Move(i, j);
        IsDirty = true;
        Changed();
    }

    private bool CanSave => IsDirty && !IsSaving && !IsEditing;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        IsSaving = true;
        try
        {
            var list = Rules.Select((r, i) => new ModRule { Id = r.Rule.Id, Position = i + 1, Title = r.Rule.Title, Description = r.Rule.Description, AppliesTo = r.Rule.AppliesTo }).ToList();
            Fill(await _app.Data.Moderation.SetRulesAsync(Community, list));
            _app.Toast("规则已保存");
        }
        catch (Exception e) { _app.ReportError(e); }
        finally { IsSaving = false; }
    }

    [RelayCommand] private void Back() => _app.Nav.GoBack();
}
