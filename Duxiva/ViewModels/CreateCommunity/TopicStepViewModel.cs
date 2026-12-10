using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Duxiva.ViewModels.CreateCommunity;

public partial class TopicItem : ObservableObject
{
    public TopicItem(string emoji, string name, bool recommended = false)
    {
        Emoji = emoji;
        Name = name;
        IsRecommended = recommended;
    }

    public string Emoji { get; }
    public string Name { get; }
    public bool IsRecommended { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>第 2 步：选择主题（单选，默认选中推荐项）。</summary>
public partial class TopicStepViewModel : WizardStepViewModel
{
    public override string Title => "选择主题";
    public override string Subtitle => "这个一般性主题可帮助我们将你的社区推荐给感兴趣的用户";

    public ObservableCollection<TopicItem> Topics { get; } = new()
    {
        new("🛰️", "技术", recommended: true),
        new("🐵", "互联网文化"),
        new("🚗", "交通工具"),
        new("📜", "人文与法律"),
        new("🏅", "体育"),
        new("❤️‍🩹", "健康"),
        new("🧘", "健康与幸福"),
        new("🍣", "动漫与角色扮演"),
        new("🧩", "可收藏品与其他爱好"),
        new("💵", "商业与金融"),
        new("🏡", "家居与园艺"),
        new("🎞️", "影视"),
        new("🎮", "游戏"),
        new("🎵", "音乐"),
        new("🔬", "科学"),
        new("✈️", "旅行"),
        new("🍜", "美食与饮品"),
        new("👗", "时尚与美容"),
    };

    public TopicItem? Selected => Topics.FirstOrDefault(t => t.IsSelected);

    public TopicStepViewModel()
    {
        Select(Topics.First(t => t.IsRecommended));
    }

    [RelayCommand]
    private void Select(TopicItem topic)
    {
        foreach (var t in Topics) t.IsSelected = ReferenceEquals(t, topic);
        CanContinue = true;
        OnPropertyChanged(nameof(Selected));
    }
}
