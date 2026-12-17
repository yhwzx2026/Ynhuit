using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Ynhuit.Services;

/// <summary>帖子标识（flair）：文字 + RGB 颜色。一帖一个，文字上限 75 个计数单位（汉字算 2、字母算 1）。</summary>
public sealed record PostFlair(string Text, byte R, byte G, byte B)
{
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    /// <summary>编辑器里的剧透壳语法形态：&gt;!文字!&lt;#RRGGBB（只在编辑器里出现，发布时转零宽载体，明文不发）。</summary>
    public string ToSyntax() => $">!{Text}!<{Hex}";
}

/// <summary>
/// 标识存储：云湖没有标识接口，载荷零宽编码藏在正文头，其他客户端读不到明文。
/// 载荷帧：魔数 'Y''F' + 版本 + 模式 + RGB + 数据长 + 数据 + CRC16；数据在
/// UTF-8 原文 / deflate(UTF-8) / UTF-16LE 原文 / deflate(UTF-16LE) 里取最小的
/// （上限约 37 个汉字或 75 个 ASCII，载荷约 111/75 字节量级；UTF-16 编汉字只要 74 字节，
/// 可压缩文本 deflate 更小。最坏帧约 83 字节 → base8 约 222 个零宽字符。）
/// 帧字节按 base8 编进 8 个零宽/格式字符（每字 3 bit）：
/// U+200B U+200C U+200D U+2060 U+2061 U+2062 U+2063 U+2064
/// （避开 U+202C 定向符与 U+FEFF BOM）。用户已实测零宽字符可正常过云湖；
/// 8 个字符逐个存活待真机验证——任何一个被服务端吞掉/改写都会 CRC 失败，
/// 解码当无标识处理并摘掉载体，不露乱码。
/// 列表摘要截断长度未知：长标识载体可能被摘要切断，卡片解不出时不显示胶囊，
/// 详情（全文）照常解。绝不静默截断标识文字本身。
/// </summary>
public static class FlairCodec
{
    /// <summary>上限 75 个计数单位：宽字符（汉字等）算 2，其余算 1。</summary>
    public const int MaxTextLength = 75;

    public static int CountedLength(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var n = 0;
        foreach (var c in text) n += IsWide(c) ? 2 : 1;
        return n;
    }

    private static bool IsWide(char c) =>
        (c >= '\u1100' && c <= '\u115F') || (c >= '\u2E80' && c <= '\uA4CF')
        || (c >= '\uAC00' && c <= '\uD7A3') || (c >= '\uF900' && c <= '\uFAFF')
        || (c >= '\uFE30' && c <= '\uFE6F') || (c >= '\uFF00' && c <= '\uFF60')
        || (c >= '\uFFE0' && c <= '\uFFE6');

    private static readonly char[] Alphabet =
        { '\u200B', '\u200C', '\u200D', '\u2060', '\u2061', '\u2062', '\u2063', '\u2064' };

    private static int SymbolValue(char c) => c switch
    {
        '\u200B' => 0, '\u200C' => 1, '\u200D' => 2, '\u2060' => 3,
        '\u2061' => 4, '\u2062' => 5, '\u2063' => 6, '\u2064' => 7,
        _ => -1,
    };

    public static bool IsValidText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (CountedLength(t) > MaxTextLength) return false;
        if (t.Contains('\n') || t.Contains('\r')) return false;
        // 禁链接：裸 URL / Markdown 链接 / 剧透壳定界符
        if (t.Contains("http://", StringComparison.OrdinalIgnoreCase)
            || t.Contains("https://", StringComparison.OrdinalIgnoreCase)
            || t.Contains("](", StringComparison.Ordinal)
            || t.Contains("!<", StringComparison.Ordinal)
            || t.Contains(">!", StringComparison.Ordinal)) return false;
        // 标识文字本身不能带载体字母表字符，免得和载体混
        foreach (var c in t) if (SymbolValue(c) >= 0) return false;
        return true;
    }

    /// <summary>编码成零宽载体字符串（拼在正文头）。文字不合法抛 ArgumentException。</summary>
    public static string Encode(PostFlair flair)
    {
        var text = flair.Text.Trim();
        if (!IsValidText(text)) throw new ArgumentException("flair text invalid", nameof(flair));
        var utf8 = Encoding.UTF8.GetBytes(text);
        var utf16 = Encoding.Unicode.GetBytes(text);
        (byte Mode, byte[] Data) best = (0, utf8);
        foreach (var cand in new[] { (Mode: (byte)1, Data: Deflate(utf8)), (Mode: (byte)2, Data: utf16), (Mode: (byte)3, Data: Deflate(utf16)) })
            if (cand.Data.Length < best.Data.Length) best = cand;

        var frame = new byte[2 + 1 + 1 + 3 + 1 + best.Data.Length + 2];
        frame[0] = (byte)'Y'; frame[1] = (byte)'F'; frame[2] = 1; frame[3] = best.Mode;
        frame[4] = flair.R; frame[5] = flair.G; frame[6] = flair.B;
        frame[7] = (byte)best.Data.Length;
        best.Data.CopyTo(frame, 8);
        var crc = Crc16(frame.AsSpan(0, frame.Length - 2));
        frame[^2] = (byte)(crc >> 8); frame[^1] = (byte)crc;

        var sb = new StringBuilder((frame.Length * 8 + 2) / 3);
        var acc = 0; var bits = 0;
        foreach (var b in frame)
        {
            acc = (acc << 8) | b; bits += 8;
            while (bits >= 3) { bits -= 3; sb.Append(Alphabet[(acc >> bits) & 7]); }
        }
        if (bits > 0) sb.Append(Alphabet[(acc << (3 - bits)) & 7]);
        return sb.ToString();
    }

    /// <summary>载体 + 正文拼发布正文。无标识原样返回。</summary>
    public static string Attach(string? body, PostFlair? flair)
        => flair is null ? body ?? "" : Encode(flair) + (body ?? "");

    /// <summary>
    /// 从正文头解标识。返回 (标识, 去载体后的正文)。
    /// 正文头没有载体：(null, 原文)。魔数对但载体损坏/被截断：(null, 摘掉载体残段的正文)——不露乱码。
    /// </summary>
    public static (PostFlair? Flair, string Body) Detach(string? body)
    {
        if (string.IsNullOrEmpty(body)) return (null, body ?? "");
        var run = 0;
        while (run < body.Length && SymbolValue(body[run]) >= 0) run++;
        if (run < 6) return (null, body); // 魔数 2 字节至少 6 个符号（16 bit / 3）
        var bytes = DecodeSymbols(body.AsSpan(0, run));
        if (bytes.Length < 2 || bytes[0] != (byte)'Y' || bytes[1] != (byte)'F')
            return (null, body); // 不是我们的载体，原样保留
        var rest = body[run..];
        try
        {
            if (bytes.Length < 10 || bytes[2] != 1) return (null, rest);
            var mode = bytes[3];
            var len = bytes[7];
            if (bytes.Length < 8 + len + 2) return (null, rest); // 被摘要截断
            var crc = (ushort)((bytes[8 + len] << 8) | bytes[8 + len + 1]);
            if (Crc16(bytes.AsSpan(0, 8 + len)) != crc) return (null, rest);
            var data = bytes.AsSpan(8, len).ToArray();
            var text = mode switch
            {
                0 => Encoding.UTF8.GetString(data),
                1 => Encoding.UTF8.GetString(Inflate(data)),
                2 => Encoding.Unicode.GetString(data),
                3 => Encoding.Unicode.GetString(Inflate(data)),
                _ => null,
            };
            if (text is null || !IsValidText(text)) return (null, rest);
            return (new PostFlair(text.Trim(), bytes[4], bytes[5], bytes[6]), rest);
        }
        catch { return (null, rest); }
    }

    /// <summary>只摘载体不要标识（复制/转载/引用/搜索摘要用，新帖不继承原帖标识）。</summary>
    public static string Strip(string? body) => Detach(body).Body;

    private static byte[] DecodeSymbols(ReadOnlySpan<char> symbols)
    {
        var bytes = new byte[symbols.Length * 3 / 8];
        var acc = 0; var bits = 0; var i = 0;
        foreach (var c in symbols)
        {
            acc = (acc << 3) | SymbolValue(c); bits += 3;
            if (bits >= 8) { bits -= 8; if (i < bytes.Length) bytes[i++] = (byte)(acc >> bits); }
        }
        return bytes;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            ds.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    private static byte[] Inflate(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var ds = new DeflateStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        ds.CopyTo(outMs);
        return outMs.ToArray();
    }

    private static ushort Crc16(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b << 8;
            for (var i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1;
        }
        return (ushort)crc;
    }

    // ---- 编辑器剧透壳语法：>!文字!<#RRGGBB（颜色可省，缺省品牌绿） ----
    private static readonly Regex Syntax = new(@">!([^!<\n]{1,75})!<(?:#([0-9A-Fa-f]{6}))?",
        RegexOptions.Compiled);

    /// <summary>从编辑器正文抽第一处标识语法并移除它（连同其后一个换行）。没有/不合法返回 (null, 原文)。</summary>
    public static (PostFlair? Flair, string Body) ExtractSyntax(string? body)
    {
        if (string.IsNullOrEmpty(body)) return (null, body ?? "");
        var m = Syntax.Match(body);
        if (!m.Success) return (null, body);
        var text = m.Groups[1].Value.Trim();
        if (!IsValidText(text)) return (null, body);
        var (r, g, b) = m.Groups[2].Success ? ParseHex(m.Groups[2].Value) : ((byte)0x22, (byte)0xD3, (byte)0x6B);
        var end = m.Index + m.Length;
        if (end < body.Length && body[end] == '\n') end++;
        return (new PostFlair(text, r, g, b), body[..m.Index] + body[end..]);
    }

    public static (byte R, byte G, byte B) ParseHex(string hex)
    {
        hex = hex.Trim().TrimStart('#');
        return (Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    /// <summary>胶囊文字色：按相对亮度对比度自动黑/白。</summary>
    public static bool PreferDarkText(byte r, byte g, byte b)
    {
        static double Lin(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        var lum = 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
        var vsBlack = (lum + 0.05) / 0.05;
        var vsWhite = 1.05 / (lum + 0.05);
        return vsBlack >= vsWhite;
    }
}
