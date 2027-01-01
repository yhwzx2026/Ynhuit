namespace Ynhuit.Services;

/// <summary>
/// 图片对比（双图并排）：两个 Markdown 图片链接中间夹固定零宽标记，
/// Ynhuit 解析为横向并排双图；其他客户端看不到标记，两图正常上下显示。
/// 标记取标识 flair 字母表里的固定序列（U+2061 U+2062 U+2063 U+2064 U+2063 U+2062 U+2061），
/// 与 flair 载体不冲突：flair 在正文头有魔数帧+CRC，此标记只在正文中间紧贴两图之间才认，
/// 位置不对/缺一图时降级普通图片并摘掉标记，不吞图不露乱码。
/// </summary>
public static class ImageCompare
{
    public const string Marker = "\u2061\u2062\u2063\u2064\u2063\u2062\u2061";

    public static string Build(string url1, string url2) =>
        $"\n![]({url1}){Marker}![]({url2})\n";
}
