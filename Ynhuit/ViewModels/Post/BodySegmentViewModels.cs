namespace Ynhuit.ViewModels.Post;

/// <summary>
/// 帖子详情正文切段里的文本段（2026-12-13 仓库小卡原地渲染）：
/// 正文按仓库链接位置切段，文本段走 MarkdownView，链接处插入 RepoCardViewModel 小卡，
/// 两者同在 PostDetailViewModel.BodySegments 集合里按正文顺序排列。
/// </summary>
public sealed class BodyTextSegmentViewModel
{
    public BodyTextSegmentViewModel(string text) => Text = text;

    /// <summary>Markdown 文本（引用/视频/仓库链接已抽掉，多余空行已压）。</summary>
    public string Text { get; }
}

/// <summary>
/// 正文末尾的脚注区段（2026-12-14 脚注兼容）：脚注预处理在仓库切段前做全正文，
/// 引用编号成上标标记留在各文本段里，脚注区作为独立段拼在 BodySegments 最后。
/// 渲染走 MarkdownView 的 FootnoteItems 模式（分隔线 + 编号列表，点编号回跳引用处）。
/// </summary>
public sealed class BodyFootnoteSegmentViewModel
{
    public BodyFootnoteSegmentViewModel(System.Collections.Generic.IReadOnlyList<Ynhuit.Services.FootnoteItem> footnotes)
        => Footnotes = footnotes;

    public System.Collections.Generic.IReadOnlyList<Ynhuit.Services.FootnoteItem> Footnotes { get; }
}
