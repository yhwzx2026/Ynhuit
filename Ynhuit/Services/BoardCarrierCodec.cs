using System;
using System.Text;

namespace Ynhuit.Services;

/// <summary>板块载体帖类型：规则 / 介绍 / 精华。</summary>
public enum BoardCarrierType : byte
{
    Rules = 1,
    Intro = 2,
    Pinned = 3,   // 旧置顶索引识别符，解码映射为 Essence（兼容已建索引）
    Essence = 4,
}

/// <summary>标题尾零宽识别符解出的载体信息（类型 + 内嵌板块 id）。</summary>
public sealed record BoardCarrier(BoardCarrierType Type, long BaId);

/// <summary>
/// 板块载体帖（用户 2026-12-15 提出）：云湖板块没有描述/规则字段，用载体帖存——
/// 标题明文（「板块规则」/「板块介绍」/「板块精华」）尾部加零宽识别符，正文 Markdown。
/// 精华是索引载体（原置顶索引改名，置顶已切云湖原生 edit-sticky）：版主自己发「板块精华」载体，正文每行一个原帖裸链接（上限 5，顺序即精华序），
/// 原帖不带标记各处照常可见——版主改不了普通成员帖子的标题，所以不给原帖加识别符。
/// 识别符复用 flair 的 base8 零宽字母表与帧格式，换魔数 'Y''C' 区分：
/// 帧 = 'Y''C' + 版本 + 类型 + 板块 id（LEB128 varint）+ CRC16，base8 编进零宽字符
/// （典型板块 id 3 字节 varint → 帧 10 字节 → 27 个零宽字符；发帖标题客户端上限 300 字放得下）。
/// 用户已实测标题内插零宽字符可正常过云湖。
/// 定位：识别符只是防低门槛伪造的第一层（随手复制标题的人不知道要带它）；
/// 真正的防伪是作者校验——只认板块创建者 / level-2 管理员发的载体（见 YunhuBoardCarriers），
/// 普通成员带符帖一律当普通帖。内嵌板块 id + CRC 让跨板块复制的识别符直接失效。
/// 其他云湖客户端只看到一篇普通帖「板块规则」，识别符不可见。
/// </summary>
public static class BoardCarrierCodec
{
    public const string RulesTitle = "板块规则";
    public const string IntroTitle = "板块介绍";
    public const string PinnedTitle = "板块置顶";   // 旧标题，发现搜索仍认
    public const string EssenceTitle = "板块精华";

    private static readonly char[] Alphabet =
        { '\u200B', '\u200C', '\u200D', '\u2060', '\u2061', '\u2062', '\u2063', '\u2064' };

    private static int SymbolValue(char c) => c switch
    {
        '\u200B' => 0, '\u200C' => 1, '\u200D' => 2, '\u2060' => 3,
        '\u2061' => 4, '\u2062' => 5, '\u2063' => 6, '\u2064' => 7,
        _ => -1,
    };

    public static string PlainTitle(BoardCarrierType type) => type switch
    {
        BoardCarrierType.Rules => RulesTitle,
        BoardCarrierType.Intro => IntroTitle,
        BoardCarrierType.Essence => EssenceTitle,
        _ => "",
    };

    /// <summary>识别符字符串（拼在标题尾）。</summary>
    public static string EncodeMarker(BoardCarrierType type, long baId)
    {
        if (baId <= 0) throw new ArgumentException("baId must be positive", nameof(baId));
        Span<byte> frame = stackalloc byte[2 + 1 + 1 + 10 + 2];
        var n = 0;
        frame[n++] = (byte)'Y'; frame[n++] = (byte)'C'; frame[n++] = 1; frame[n++] = (byte)type;
        var v = (ulong)baId;
        do { var b = (byte)(v & 0x7F); v >>= 7; if (v > 0) b |= 0x80; frame[n++] = b; } while (v > 0);
        var crc = Crc16(frame[..n]);
        frame[n++] = (byte)(crc >> 8); frame[n++] = (byte)crc;

        var sb = new StringBuilder((n * 8 + 2) / 3);
        var acc = 0; var bits = 0;
        for (var i = 0; i < n; i++)
        {
            acc = (acc << 8) | frame[i]; bits += 8;
            while (bits >= 3) { bits -= 3; sb.Append(Alphabet[(acc >> bits) & 7]); }
        }
        if (bits > 0) sb.Append(Alphabet[(acc << (3 - bits)) & 7]);
        return sb.ToString();
    }

    /// <summary>明文标题 + 识别符（先摘掉标题里已有的载体识别符，避免叠两层）。</summary>
    public static string AttachToTitle(string plainTitle, BoardCarrierType type, long baId)
        => StripMarker(plainTitle) + EncodeMarker(type, baId);

    /// <summary>
    /// 从标题尾解识别符。标题尾没有零宽串 / 魔数不对 / CRC 不过 / 类型未知 → null（当普通帖）。
    /// 识别符只认标题尾部整串：正文里、标题中间的零宽串不算。
    /// </summary>
    public static BoardCarrier? TryDecodeTitle(string? title)
    {
        if (string.IsNullOrEmpty(title)) return null;
        var run = TrailingRun(title);
        if (run < 16) return null;   // 最小帧（baId 1 字节 varint）7 字节 → 19 个符号；16 以下不可能是载体
        var bytes = DecodeSymbols(title.AsSpan(title.Length - run, run));
        if (bytes.Length < 7 || bytes[0] != (byte)'Y' || bytes[1] != (byte)'C' || bytes[2] != 1) return null;
        var type = bytes[3];
        if (type is < 1 or > 4) return null;
        if (type == 3) type = 4;   // 旧置顶索引 = 精华
        // varint 板块 id（最多 9 字节），其后紧跟 CRC16 两字节，且帧到此结束（多余字节 = 不是我们的帧）
        long baId = 0; var shift = 0; var i = 4;
        while (true)
        {
            if (i >= bytes.Length || shift > 56) return null;
            var b = bytes[i++];
            baId |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
        }
        if (baId <= 0 || i + 2 != bytes.Length) return null;
        var crc = (ushort)((bytes[i] << 8) | bytes[i + 1]);
        if (Crc16(bytes.AsSpan(0, i)) != crc) return null;
        return new BoardCarrier((BoardCarrierType)type, baId);
    }

    /// <summary>摘掉标题尾的载体识别符（解得出才摘；解不出的零宽串原样保留，不动用户标题）。</summary>
    public static string StripMarker(string? title)
    {
        if (string.IsNullOrEmpty(title)) return title ?? "";
        if (TryDecodeTitle(title) is null) return title;
        return title[..(title.Length - TrailingRun(title))];
    }

    private static int TrailingRun(string title)
    {
        var run = 0;
        while (run < title.Length && SymbolValue(title[title.Length - 1 - run]) >= 0) run++;
        return run;
    }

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
}
