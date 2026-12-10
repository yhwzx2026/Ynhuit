using System.Collections.Generic;
using CommunityToolkit.Mvvm.Input;
using Duxiva.Services;

namespace Duxiva.ViewModels.Shell;

/// <summary>静态说明页（Duxiva 规则 / 隐私政策 / 用户协议 / 致谢）。文本随应用打包，服务端没有对应接口，不需要联网。</summary>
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

    public string Title { get; }
    public string Intro { get; }
    public IReadOnlyList<InfoSection> Sections { get; }
    public string Footer => Branding.Brand.AppName + " " + Branding.Brand.Version;

    [RelayCommand] private void Back() => _app.Nav.GoBack();

    /// <summary>按侧边栏 / 设置里的 key 打开；未知 key 返回 null。文字在 i18n 词典 info.&lt;key&gt;.*（title / intro / N.h / N.b）。</summary>
    public static InfoPageViewModel? For(AppServices app, string key)
    {
        var count = key switch { "rules" => 6, "privacy" => 4, "agreement" => 4, "credits" => 5, _ => 0 };
        if (count == 0) return null;
        // 致谢的标题是项目名，不翻译
        string[] credits = { "Avalonia UI", "CommunityToolkit.Mvvm", "Phosphor Icons", "Radix Icons", "Inter" };
        var sections = new InfoSection[count];
        for (var i = 0; i < count; i++)
            sections[i] = new(key == "credits" ? credits[i] : Loc.T($"info.{key}.{i + 1}.h"), Loc.T($"info.{key}.{i + 1}.b"));
        return new(app, Loc.T($"info.{key}.title"), Loc.T($"info.{key}.intro"), sections);
    }
}

public sealed record InfoSection(string Heading, string Body);
