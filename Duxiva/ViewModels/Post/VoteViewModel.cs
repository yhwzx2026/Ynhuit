using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Duxiva.ViewModels.Post;

public enum VoteState { None, Up, Down }

/// <summary>赞/踩：再次点击同一方向取消。帖子和评论共用。</summary>
public partial class VoteViewModel : ObservableObject
{
    private readonly int _baseScore;
    private readonly System.Action<int>? _onVote;
    private bool _init = true;

    /// <param name="onVote">用户点赞/踩后回调（1 / -1 / 0），用于提交到后端；界面先乐观更新。</param>
    public VoteViewModel(int score, VoteState initial = VoteState.None, System.Action<int>? onVote = null)
    {
        _baseScore = score - (initial == VoteState.Up ? 1 : initial == VoteState.Down ? -1 : 0);
        _onVote = onVote;
        State = initial;
        _init = false;
    }

    /// <summary>后端的 MyVote（1 / -1 / 0）→ VoteState。</summary>
    public static VoteState FromDir(int dir) => dir > 0 ? VoteState.Up : dir < 0 ? VoteState.Down : VoteState.None;

    partial void OnStateChanged(VoteState value)
    {
        if (!_init) _onVote?.Invoke(value == VoteState.Up ? 1 : value == VoteState.Down ? -1 : 0);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Score), nameof(ScoreText), nameof(IsUp), nameof(IsDown))]
    public partial VoteState State { get; set; }

    public int Score => _baseScore + (State == VoteState.Up ? 1 : State == VoteState.Down ? -1 : 0);
    public string ScoreText => Format.Count(Score);
    public bool IsUp => State == VoteState.Up;
    public bool IsDown => State == VoteState.Down;

    /// <summary>投票前的检查（AppServices 设置：隐身模式返回 false 并提示）。</summary>
    public static System.Func<bool>? Gate { get; set; }

    [RelayCommand]
    private void Up() { if (Gate?.Invoke() == false) return; State = State == VoteState.Up ? VoteState.None : VoteState.Up; }

    [RelayCommand]
    private void Down() { if (Gate?.Invoke() == false) return; State = State == VoteState.Down ? VoteState.None : VoteState.Down; }
}

public static class Format
{
    /// <summary>796 → "796"，1234 → "1.2k"，15300 → "15k"</summary>
    public static string Count(int n) => n switch
    {
        >= 10_000 => $"{n / 1000}k",
        >= 1_000 => $"{n / 1000.0:0.#}k",
        _ => n.ToString(),
    };

    /// <summary>视频时间：21 秒 → "0:21"，75 秒 → "1:15"</summary>
    public static string Duration(System.TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
