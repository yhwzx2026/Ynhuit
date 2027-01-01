using System.Collections.Generic;

namespace Ynhuit.Models;

/// <summary>GET /v1/search 的 type 取值（服务端 internal/search：posts / comments / communities / users）。</summary>
public static class SearchTypes
{
    public const string Posts = "posts";
    public const string Comments = "comments";
    public const string Communities = "communities";
    public const string Users = "users";
    /// <summary>深度搜索的“询问”tab（CX AI 总结；只在深度搜索打开时出现，不走云湖搜索）。</summary>
    public const string Ask = "ask";
    /// <summary>媒体 tab（帖子搜索的客户端过滤：带图 / 视频的帖子；云湖搜索没有这个类型）。</summary>
    public const string Media = "media";

    /// <summary>community 范围只对帖子 / 评论 / 媒体有效（服务端对 communities / users 带 community 返回 400；询问是全局 AI 总结，不受范围限制）。</summary>
    public static bool SupportsScope(string type) => type is Posts or Comments or Media;

    /// <summary>sort / time 只对帖子 / 评论 / 媒体有效；communities / users 只能按相关度；询问是 AI 总结，没有排序。</summary>
    public static bool SupportsSortAndTime(string type) => type is Posts or Comments or Media;
}

/// <summary>sort：relevance / top / new（服务端 textsearch.Sort；没有「评论最多」）。</summary>
public static class SearchSorts
{
    public const string Relevance = "relevance";
    public const string Top = "top";
    public const string New = "new";
}

/// <summary>评论搜索命中：评论本身 + 所在帖子（服务端 comment.DTO 的 post_id / post_title / community）。</summary>
public sealed class SearchCommentHit
{
    public CommentDto Comment { get; set; } = new();
    public string PostId { get; set; } = "";
    public string PostTitle { get; set; } = "";
    public string Community { get; set; } = "";
}

/// <summary>一页搜索结果：按 Type 只填对应的一个列表。NextCursor 为空表示没有更多。</summary>
public sealed class SearchPage
{
    public string Type { get; set; } = SearchTypes.Posts;
    public List<PostDto> Posts { get; set; } = new();
    public List<SearchCommentHit> Comments { get; set; } = new();
    public List<CommunityInfo> Communities { get; set; } = new();
    public List<AccountInfo> Users { get; set; } = new();
    public string? NextCursor { get; set; }
    public bool HasMore => !string.IsNullOrEmpty(NextCursor);
    public int Count => Posts.Count + Comments.Count + Communities.Count + Users.Count;
}
