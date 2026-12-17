using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ynhuit.ViewModels.CreateCommunity;

/// <summary>第 4 步：查看公开介绍（参考客户端 命名后那步）。
/// 公开介绍由第 1 步的社区理念生成，可在这里改。
/// 云湖 ba/create 只收 name + avatar，没有介绍字段——创建成功后自动发介绍载体帖保存这段介绍
/// （板块载体帖，2026-12-15 定版），板块详情「描述」区渲染它。</summary>
public partial class ReviewStepViewModel : WizardStepViewModel
{
    private readonly ThoughtsStepViewModel _thoughts;
    private readonly NameStepViewModel _naming;
    private bool _userEdited;

    /// <summary>公开介绍最多 500 字。</summary>
    public const int MaxDescription = 500;

    public ReviewStepViewModel(ThoughtsStepViewModel thoughts, NameStepViewModel naming)
    {
        _thoughts = thoughts;
        _naming = naming;
        Description = thoughts.Description is { Length: > MaxDescription } d ? d[..MaxDescription] : thoughts.Description;
        _userEdited = false;
        CanContinue = true;
        thoughts.PropertyChanged += OnThoughtsChanged;
        naming.PropertyChanged += OnNamingChanged;
    }

    public ReviewStepViewModel() : this(new ThoughtsStepViewModel(), new NameStepViewModel()) { }

    public override string Title => "查看公开介绍";
    public override string Subtitle => "我们根据你的想法生成了这段公开介绍，你可以随意修改。";

    public string DisplayName => "v/" + (string.IsNullOrEmpty(_naming.Name) ? "社区名称" : _naming.Name);
    public string StatsText => "1 位访客和 1 个贡献";

    /// <summary>命名那步选好的板块头像（云湖图床地址），预览卡片里显示；没选时为空。</summary>
    public string AvatarUrl => _naming.AvatarUrl;
    public bool HasAvatar => _naming.AvatarUrl.Length > 0;
    public bool HasNoAvatar => !HasAvatar;

    [ObservableProperty]
    public partial string? Description { get; set; }

    private void OnThoughtsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ThoughtsStepViewModel.Description) && !_userEdited)
            Description = _thoughts.Description;
    }

    private void OnNamingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NameStepViewModel.Name))
            OnPropertyChanged(nameof(DisplayName));
        if (e.PropertyName == nameof(NameStepViewModel.AvatarUrl))
        {
            OnPropertyChanged(nameof(AvatarUrl));
            OnPropertyChanged(nameof(HasAvatar));
            OnPropertyChanged(nameof(HasNoAvatar));
        }
    }

    partial void OnDescriptionChanged(string? value) => _userEdited = true;
}
