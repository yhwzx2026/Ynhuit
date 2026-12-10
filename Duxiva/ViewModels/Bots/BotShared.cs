using System;
using System.Globalization;
using Duxiva.Models;

namespace Duxiva.ViewModels.Bots;

/// <summary>聊天对象（从 BotInfo 或 BotConversation 构造），私聊页顶栏、列表行共用。</summary>
public sealed record BotPeer(string DxbotsIc, string Username, string? DisplayName, string? AvatarUrl,
    string? CustomTitle, BotMood? Mood, bool IsSuspended)
{
    public static BotPeer From(BotInfo b) => new(b.DxbotsIc, b.Username, b.DisplayName, b.AvatarUrl, b.CustomTitle, b.Mood, b.IsSuspended);
    public static BotPeer From(BotConversation c) => new(c.DxbotsIc, c.Username, c.DisplayName, c.AvatarUrl, c.CustomTitle, c.Mood, false);

    public string Name => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName!;
    public string Initial => Username.Length == 0 ? "?" : Username[..1].ToUpperInvariant();
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
}

/// <summary>私聊里的时间显示。</summary>
public static class BotTime
{
    public static DateTimeOffset? Parse(string? iso) =>
        DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.ToLocalTime() : null;

    /// <summary>会话列表右上角：刚刚 / 5 分钟前 / 14:05 / 昨天 / 3 天前 / 9月27日 / 2025/3/1。</summary>
    public static string Relative(string? iso, DateTimeOffset? now = null)
    {
        if (Parse(iso) is not { } t) return iso ?? "";
        var n = (now ?? DateTimeOffset.Now).ToLocalTime();
        var d = n - t;
        if (d.TotalMinutes < 1) return "刚刚";
        if (t.Date == n.Date) return d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} 分钟前" : t.ToString("HH:mm", CultureInfo.InvariantCulture);
        var days = (n.Date - t.Date).Days;
        if (days == 1) return "昨天";
        if (days < 7) return $"{days} 天前";
        return t.Year == n.Year ? $"{t.Month}月{t.Day}日" : $"{t.Year}/{t.Month}/{t.Day}";
    }

    /// <summary>聊天页日期分隔线：今天 / 昨天 / 10月27日 / 2025年3月1日。</summary>
    public static string Day(string? iso, DateTimeOffset? now = null)
    {
        if (Parse(iso) is not { } t) return "";
        var n = (now ?? DateTimeOffset.Now).ToLocalTime();
        var days = (n.Date - t.Date).Days;
        return days switch
        {
            0 => "今天",
            1 => "昨天",
            _ => t.Year == n.Year ? $"{t.Month}月{t.Day}日" : $"{t.Year}年{t.Month}月{t.Day}日",
        };
    }

    /// <summary>聊天页分隔时间：今天 14:05 / 昨天 09:12 / 9月27日 20:00。</summary>
    public static string Stamp(string? iso, DateTimeOffset? now = null)
    {
        if (Parse(iso) is not { } t) return "";
        var n = (now ?? DateTimeOffset.Now).ToLocalTime();
        var hm = t.ToString("HH:mm", CultureInfo.InvariantCulture);
        var days = (n.Date - t.Date).Days;
        return days switch
        {
            0 => "今天 " + hm,
            1 => "昨天 " + hm,
            _ => t.Year == n.Year ? $"{t.Month}月{t.Day}日 {hm}" : $"{t.Year}/{t.Month}/{t.Day} {hm}",
        };
    }
}
