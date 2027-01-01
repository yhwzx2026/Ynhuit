using System;
using System.Collections.Generic;
using Ynhuit.Models;

namespace Ynhuit.Services.Perf;

/// <summary>
/// 卡片展示预建结果（2026-12-24 快照前移）：正文一到（数据加载/预载缓冲填充，
/// 后台线程）就把展示正文、音乐/视频/文档嵌入清单、runs 快照块全部算好存进
/// PostDto；PostCardViewModel 构造/绑定只读这份结果，不再在实现帧里跑
/// DocEmbedParser 正则 + Markdown 快照解析。纯字符串/正则工作，无 Avalonia
/// 对象，任意线程安全。Body 引用对不上（编辑/全文回填换了正文）即失效重算。
/// TextLayout 字形塑形仍在 DrawnPostDisplay.Measure（线程亲和未核实，不假设
/// 可后台建），但按快照+宽度+主题缓存，回收重挂同宽不重排。
/// </summary>
public sealed record PostCardPrebuild(
    string? Body,
    string? DisplayBody,
    IReadOnlyList<MusicEmbed> MusicEmbeds,
    IReadOnlyList<VideoEmbed> VideoEmbeds,
    IReadOnlyList<DocEmbed> DocEmbeds,
    IReadOnlyList<SnapshotBlock> Blocks)
{
    /// <summary>按帖子当前正文预建并存入 post（后台线程调用）。</summary>
    public static PostCardPrebuild BuildFor(PostDto post)
    {
        var pre = Build(post.BodyNoFlair, post.Id);
        post.PrebuiltCard = pre;
        return pre;
    }

    /// <summary>批量预建一页帖子（数据到达时后台调用）。</summary>
    public static void BuildAll(IEnumerable<PostDto> posts)
    {
        foreach (var p in posts)
        {
            try { BuildFor(p); } catch { /* 预建失败不拖死加载，VM 构造时现算兜底 */ }
        }
    }

    /// <summary>与 PostCardViewModel.OnBodyChanged 原管线完全一致的解析：
    /// 音乐先抽 → 视频 → 帖子链接 → 截断尾清理 → 文档嵌入语法摘除 → 预览截 1800 字。</summary>
    public static PostCardPrebuild Build(string? body, string postId)
    {
        var music = new MusicBodyCache();
        var video = new VideoBodyCache();
        var postLink = new PostLinkBodyCache();
        var musicEmbeds = music.Embeds(body);
        var videoEmbeds = video.Embeds(music.DisplayBody(body));
        var display = DocEmbedParser.StripEmbeds(Controls.MarkdownView.StripTruncatedTail(
            video.DisplayBody(music.DisplayBody(postLink.DisplayBody(body, postId)))));
        var displayBody = display is { Length: > 1800 } ? display[..1800] : display;
        return new PostCardPrebuild(
            body, displayBody, musicEmbeds, videoEmbeds,
            DocEmbedParser.Extract(body),
            PostSnapshotBuilder.BuildBody(displayBody));
    }
}
