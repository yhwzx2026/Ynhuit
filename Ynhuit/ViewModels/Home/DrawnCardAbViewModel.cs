using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Ynhuit.Controls;
using Ynhuit.Models;
using Ynhuit.Services;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.ViewModels.Home;

/// <summary>
/// 展示区自绘原型 A/B（Telegram 机制 P2，开发者入口）：同一批 120 条合成文字帖，
/// A=现 PostCardView 全卡，B=DrawnPostDisplay 自绘展示区（零子控件、布局缓存）。
/// 口径如实：只比文字帖展示成本，B 无投票/分享/轮播/嵌入交互岛、无图片；
/// 自动匀速滚动同速同距测帧时（avg/p95/p99/&gt;33ms），低配机为准。
/// </summary>
public sealed partial class DrawnCardAbViewModel : ViewModelBase
{
    public IReadOnlyList<PostCardViewModel> CardsA { get; }
    public IReadOnlyList<DrawnPostSnapshot> CardsB { get; }

    [ObservableProperty] public partial bool ShowB { get; set; }
    [ObservableProperty] public partial string ResultText { get; set; } =
        "点「跑 A/B」：先 A 现卡片自动滚动测帧，再切 B 自绘同速同距。文字帖 120 条，B 无交互岛/图片。";

    public DrawnCardAbViewModel(AppServices app)
    {
        var posts = SyntheticPosts();
        var a = new List<PostCardViewModel>(posts.Count);
        var b = new List<DrawnPostSnapshot>(posts.Count);
        foreach (var p in posts)
        {
            var vm = new PostCardViewModel(app, p, showCommunity: true) { IsCompact = false };
            a.Add(vm);
            b.Add(new DrawnPostSnapshot(
                vm.Header, vm.Age, vm.Initial, vm.IconBrush, vm.Title,
                vm.Flair, vm.HasFlair ? vm.FlairBrush : null, vm.HasFlair ? vm.FlairForeground : null,
                PlainPreview(p.Body), p.Score.ToString(), p.CommentCount.ToString()));
        }
        CardsA = a;
        CardsB = b;
    }

    private static string PlainPreview(string? body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        var s = Regex.Replace(body, @"\[([^\]]+)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"[*_#>`~-]+", "");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 420 ? s[..420] : s;
    }

    private static List<PostDto> SyntheticPosts()
    {
        var rng = new Random(20261223);
        string[] boards = { "vibecoding", "云湖茶馆", "AI陪伴", "玩机交流", "开源项目" };
        string[] colors = { "#8BA2AD", "#22D36B", "#7C6CF0", "#F2994A", "#56CCF2" };
        string[] titles =
        {
            "把贵活挪出帧外之后，滚动到底还剩什么成本",
            "自绘展示区原型：头部标题正文页脚一个控件画完",
            "长标题测试：当标题写得很长很长需要折成两三行的时候卡片高度怎么定版才不跳变",
            "短帖",
            "Markdown 预览在信息流里的真实开销到底在哪一段",
        };
        const string para = "这一段是正文预览，用来模拟真实帖子的文字量。**加粗**和[链接](https://example.com)都会让 Markdown 解析建树，"
            + "回收重绑时如果每次都重跑，滑动帧就要替它买单。布局快照的思路是数据到达时算好，绑定只读。";
        var posts = new List<PostDto>(120);
        for (var i = 0; i < 120; i++)
        {
            var paras = 1 + rng.Next(4);
            var body = string.Join("\n\n", System.Linq.Enumerable.Repeat(para, paras));
            if (i % 5 == 4) body += "\n\n- 第一项\n- 第二项\n- 第三项";
            posts.Add(new PostDto
            {
                Id = "ab-" + i,
                BaId = 1,
                Subynhuit = boards[i % boards.Length],
                SubynhuitColor = colors[i % colors.Length],
                Author = "user" + i,
                Age = (1 + rng.Next(23)) + " 小时",
                Title = titles[i % titles.Length] + " #" + (i + 1),
                Body = body,
                IsMarkdown = true,
                Score = rng.Next(0, 900),
                CommentCount = rng.Next(0, 300),
            });
        }
        return posts;
    }
}
