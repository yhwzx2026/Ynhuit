using System;
using System.Globalization;

namespace Ynhuit.Models;

/// <summary>云湖消息内容类型（msg.proto：content_type；1-文本，2-图片，3-markdown，4-文件，5-表单，6-文章，7-表情，8-html，10-视频，11-语音，13-语音通话）。</summary>
public static class ChatContentType
{
    public const int Text = 1;
    public const int Image = 2;
    public const int Markdown = 3;
    public const int File = 4;
    public const int Form = 5;
    public const int Article = 6;
    public const int Sticker = 7;
    public const int Html = 8;
    public const int Tip = 9;
    public const int Video = 10;
    public const int Audio = 11;
    public const int Call = 13;
    public const int A2ui = 14;
}

/// <summary>1v1 私聊里的一条消息（msg.proto 的 Msg / chat_ws_go.proto 的 WsMsg 映射而来）。</summary>
public sealed class ChatMessage
{
    public string Id { get; set; } = "";
    public string ChatId { get; set; } = "";
    public int ChatType { get; set; } = 1;
    public string SenderId { get; set; } = "";
    public string SenderName { get; set; } = "";
    public string? SenderAvatar { get; set; }
    public bool FromMe { get; set; }
    public int ContentType { get; set; } = ChatContentType.Text;
    public string Text { get; set; } = "";
    public string? ImageUrl { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string? StickerUrl { get; set; }
    public string? AudioUrl { get; set; }
    public int AudioSeconds { get; set; }
    public string? VideoUrl { get; set; }
    public int VideoSeconds { get; set; }
    public string? FileName { get; set; }
    public string? FileUrl { get; set; }
    public long FileSize { get; set; }
    public string? QuoteMsgId { get; set; }
    public string? QuoteText { get; set; }
    public string? QuoteImageUrl { get; set; }
    public string? PostId { get; set; }
    public string? PostTitle { get; set; }
    public string? PostContent { get; set; }
    /// <summary>content.buttons 原始 JSON（Murexide MessageButton[] 形状）；板块邀请等卡片链接常藏在这里。</summary>
    public string? ButtonsJson { get; set; }
    /// <summary>content.form 原始 JSON（表单消息 type=5）。</summary>
    public string? FormJson { get; set; }
    /// <summary>content.tip（提示消息 type=9）。</summary>
    public string? TipText { get; set; }
    public string? CallText { get; set; }
    public string? CallStatusText { get; set; }
    public long SendTimeMs { get; set; }
    public long MsgSeq { get; set; }
    public long UpdateTimeMs { get; set; }
    /// <summary>msg_delete_time &gt; 0：已撤回。</summary>
    public bool IsRecalled { get; set; }
    public string? RecalledByName { get; set; }
    /// <summary>edit_time &gt; 0：已编辑。</summary>
    public bool IsEdited { get; set; }
    public long EditTimeMs { get; set; }
    public bool IsDeleted { get; set; }

    /// <summary>给 BotTime 用：send_time（毫秒）转 ISO。</summary>
    public string TimeIso => SendTimeMs > 0
        ? DateTimeOffset.FromUnixTimeMilliseconds(SendTimeMs).ToString("o", CultureInfo.InvariantCulture)
        : "";
}
