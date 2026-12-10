namespace Duxiva.Models;

/// <summary>「已保存」筛选（GET me/saved?type=）：全部 / 帖子 / 评论。</summary>
public static class SavedTypes
{
    public const string All = "all";
    public const string Posts = "posts";
    public const string Comments = "comments";
}

/// <summary>
/// 「已保存」列表的一项（服务端 saved.ItemDTO）：Post 和 Comment 恰好一个非 null。
/// 评论带所在帖子的 id / 标题 / 社区（复用 <see cref="SearchCommentHit"/>）。
/// </summary>
public sealed class SavedItem
{
    /// <summary>post / comment。</summary>
    public string Type { get; set; } = "post";
    public string SavedAt { get; set; } = "";
    public PostDto? Post { get; set; }
    public SearchCommentHit? Comment { get; set; }

    /// <summary>被保存的帖子或评论 id（取消保存用）。</summary>
    public string ThingId => Post?.Id ?? Comment?.Comment.Id ?? "";
}
