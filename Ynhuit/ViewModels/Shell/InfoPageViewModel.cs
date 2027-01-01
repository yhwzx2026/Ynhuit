using System.Collections.Generic;
using System.IO;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Shell;

/// <summary>静态说明页（Ynhuit 规则 / 隐私政策 / 用户协议 / 致谢；云湖用户协议 / 云湖隐私协议是随包的 Markdown 文档）。文本随应用打包，服务端没有对应接口，不需要联网。</summary>
public partial class InfoPageViewModel : ViewModelBase
{
    private readonly AppServices _app;

    public InfoPageViewModel(AppServices app, string title, string intro, IReadOnlyList<InfoSection> sections)
    {
        _app = app;
        Title = title;
        Intro = intro;
        Sections = sections;
    }

    /// <summary>Markdown 文档模式：整篇用 MarkdownView 渲染，Sections 为空、Intro 为空。</summary>
    public InfoPageViewModel(AppServices app, string title, string markdown)
    {
        _app = app;
        Title = title;
        Intro = string.Empty;
        Sections = System.Array.Empty<InfoSection>();
        Markdown = markdown;
    }

    public string Title { get; }
    public string Intro { get; }
    public IReadOnlyList<InfoSection> Sections { get; }
    /// <summary>非空时按 Markdown 文档渲染（云湖协议两篇）；空时按原来的分节纯文本渲染。</summary>
    public string? Markdown { get; }
    public string Footer => Branding.Brand.AppName + " " + Branding.Brand.Version;

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    /// <summary>打开致谢条目附带的仓库链接（AppServices.OpenUrl：按「打开链接」设置走应用内浏览器或系统浏览器）。</summary>
    [RelayCommand] private void OpenLink(string? url)
    {
        if (!string.IsNullOrEmpty(url)) _app.OpenUrl(url);
    }

    /// <summary>按侧边栏 / 设置里的 key 打开；未知 key 返回 null。文字在 i18n 词典 info.&lt;key&gt;.*（title / intro / N.h / N.b）；云湖协议两篇是 Assets/docs 下随包的 Markdown 文件。</summary>
    public static InfoPageViewModel? For(AppServices app, string key)
    {
        if (key is "yunhu-agreement" or "yunhu-privacy")
        {
            var asset = key == "yunhu-agreement" ? "yunhu-user-agreement.md" : "yunhu-privacy.md";
            using var stream = AssetLoader.Open(new System.Uri($"avares://Ynhuit/Assets/docs/{asset}"));
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            return new(app, Loc.T($"info.{key}.title"), reader.ReadToEnd());
        }
        var count = key switch { "rules" => 6, "privacy" => 4, "agreement" => 4, "credits" => 18, _ => 0 };
        if (count == 0) return null;
        // 致谢的标题是项目名，不翻译；正文走 i18n info.credits.{n}.b，新增条目的协议按仓库实际的写，
        // 查不到的不编（yhchatAPI 仓库未附开源协议，只写仓库名 + 链接；GSAP Flip 只是思路参考，未直接用其代码）。
        string[] credits = { "Avalonia UI", "CommunityToolkit.Mvvm", "Phosphor Icons", "Radix Icons", "Inter",
            "yhchatAPI", "Murexide", "YunHuGram", "Yhchat_MD3", "YunHu_Lite", "Noto Color Emoji", "GSAP Flip",
            "Avalonia.Controls.WebView", "province-city-china", "Avalonia.Controls.ColorPicker",
            "Xamarin.Google.MLKit.Translate", "CSharpMath", "Telegram for Android" };
        string?[] creditLinks = { null, null, null, null, null,
            "https://github.com/yh-Tpdev/yhchatAPI",
            "https://github.com/murexide-project/Murexide",
            "https://github.com/Kauid323/YunHuGram",
            "https://github.com/Kauid323/Yhchat_MD3",
            "https://github.com/Kauid323/YunHu_Lite",
            "https://github.com/googlefonts/noto-emoji",
            "https://gsap.com/docs/v3/Plugins/Flip/",
            "https://github.com/AvaloniaUI/Avalonia.Controls.WebView",
            "https://github.com/uiwjs/province-city-china",
            "https://github.com/AvaloniaUI/Avalonia",
            "https://www.nuget.org/packages/Xamarin.Google.MLKit.Translate/",
            "https://github.com/verybadcat/CSharpMath",
            "https://github.com/TelegramMessenger/Telegram-Android" };
        var sections = new InfoSection[count];
        for (var i = 0; i < count; i++)
            sections[i] = new(key == "credits" ? credits[i] : Loc.T($"info.{key}.{i + 1}.h"), Loc.T($"info.{key}.{i + 1}.b"),
                key == "credits" ? creditLinks[i] : null);
        return new(app, Loc.T($"info.{key}.title"), Loc.T($"info.{key}.intro"), sections);
    }
}

/// <summary>静态说明页的一节；Link 非空时在正文下方显示一条可点开的仓库链接（只用于致谢页新增条目）。</summary>
public sealed record InfoSection(string Heading, string Body, string? Link = null);
