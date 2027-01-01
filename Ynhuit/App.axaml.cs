using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Ynhuit.ViewModels;
using Ynhuit.Views;

namespace Ynhuit;

public partial class App : Application
{
    // ---- 崩溃取证：未捕获异常写本地日志（LocalApplicationData/Ynhuit/crash.log）。
    // 托管异常能记下堆栈；若下次再闪退且日志里只有 start 行、没有异常行，就是 OOM 这类原生被杀。
    private static readonly object _crashLogGate = new();

    private static string CrashLogPath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "crash.log"); }
        catch { return ""; }
    }

    private static void WriteCrashLog(string kind, string text)
    {
        try
        {
            var path = CrashLogPath();
            if (path.Length == 0) return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            lock (_crashLogGate)
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{kind}] {text}\n");
        }
        catch { /* 日志本身绝不能再抛 */ }
    }

    /// <summary>供 ReportError 等处把已处理异常也记进 crash.log（类型名 + 首行/堆栈），下次排障不用再猜。
    /// 日志在应用私有目录，用户拿不出来，只是留给以后排障。</summary>
    public static void LogError(string kind, System.Exception e)
    {
        WriteCrashLog(kind, e.ToString());
    }

    /// <summary>把一段排障文本记进 crash.log（不是异常时用，如发帖响应原文、会话列表 JSON 回落）。
    /// 调用方自己负责去敏感信息与截断。</summary>
    public static void LogText(string kind, string text)
    {
        WriteCrashLog(kind, text);
    }

    // ---- 外部媒体（视频）解析日志：独立 video.log，开发者选项导出 ----
    private static string VideoLogPath()
    {
        try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "video.log"); }
        catch { return ""; }
    }

    /// <summary>记一条外部媒体解析记录（平台/目标/结果/失败原因）；不记签名播放链接全文。</summary>
    public static void LogVideo(string text)
    {
        try
        {
            var path = VideoLogPath();
            if (path.Length == 0) return;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            lock (_crashLogGate)
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [video] {text}\n");
        }
        catch { /* 日志本身绝不能再抛 */ }
    }

    /// <summary>导出日志全文（带版本/时间头）；文件不存在返回只有头的文本，不假装有记录。</summary>
    public static string ReadLogForExport(bool video)
    {
        var head = $"Ynhuit {Branding.Brand.Version} {(video ? "video" : "app")} log exported {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n";
        try
        {
            var path = video ? VideoLogPath() : CrashLogPath();
            return head + (path.Length > 0 && File.Exists(path) ? File.ReadAllText(path) : "(no records)\n");
        }
        catch (System.Exception e) { return head + "(read failed: " + e.Message + ")\n"; }
    }

    /// <summary>UI 线程异常的可视出口：MainViewModel 构造时把这里接到 AppServices.Toast，
    /// 这样布局/渲染期抛错也不再静默（2026-12-03 搜索胶囊“点不动能说话”）。赋值而非 +=，旧实例不会残留。</summary>
    public static Action<string>? UiErrorToast { get; set; }

    private static void InstallCrashLogging()
    {
        WriteCrashLog("start", "Ynhuit 启动");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog("unhandled", e.ExceptionObject?.ToString() ?? "(null)");
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog("task", e.Exception?.ToString() ?? "(null)");
            e.SetObserved();
        };
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            WriteCrashLog("ui", e.Exception?.ToString() ?? "(null)");
            e.Handled = true; // 一次坏渲染不杀进程；堆栈已留日志供定位
            // 静默吞掉会让用户以为“点不动”：同时弹 Toast 报出原因（只取首行，截断防刷屏）。
            try
            {
                var line = (e.Exception?.Message ?? "").Split('\n')[0].Trim();
                if (line.Length > 100) line = line[..100] + "…";
                UiErrorToast?.Invoke(string.IsNullOrEmpty(line) ? "界面出错了，请重试" : "界面出错了：" + line);
            }
            catch { /* 提示本身绝不能再抛 */ }
        };
    }

    public override void Initialize()
    {
        InstallCrashLogging();
        // 代码高亮正则后台预热：首次渲染代码块不再在 UI 线程建正则（ANR 嫌疑）。
        // Prewarm 只建 Regex 对象，不碰 Avalonia 对象，后台线程安全。
        System.Threading.Tasks.Task.Run(() => Ynhuit.Controls.CodeHighlighter.Prewarm());
        // Ynhuit（云湖版）：用云湖社区 API 做后端，登录只走云湖账户。原版 Ynhuit 的 Mock / 自有 Http 两档保留，
        // 改回它们只要把下面两行改回 UseYunhu = false / 占位 ApiBaseUrl。
        // 注意：UseMock 默认是 true，不在这里关掉，DataServices.Create 会先走 Mock 分支，云湖永远接不上
        // （2026-12-02 真机反馈：登录后全是样例帖子，就是因为漏了这一行）。
        Services.Data.AppConfig.Current.UseMock = false;
        Services.Data.AppConfig.Current.UseYunhu = true;
        Services.Data.AppConfig.Current.ApiBaseUrl = "https://chat-go.jwzhd.com";
        // Ynhuit：去掉液态玻璃效果（用户要求）。强制玻璃档位为 Off：所有 LiquidGlass / ProgressiveBlur /
        // OverlayGlass / SheetGlass 只画实色面 + 1px 边，无模糊、无折射、无渐进模糊垫底；几何、圆角、布局、
        // Jelly 弹簧动效（按压反馈、dock 透镜滑动）都不受影响，dock 的胶囊、底座、透镜形状保留，只是变成实色。
        // 档位会持久化到 glass.json，下次启动仍是 Off。注意：设置页里的玻璃档位选项还在，启动时会再强制回 Off。
        Services.GlassSettings.Current.Quality = Services.GlassQuality.Off;
        // 系统字体缩放（Android 在 CustomizeAppBuilder 里设置系数）；要在加载 XAML 前装上
        Platform.FontScale.Install();
        // 物理按压反馈（轻震动）：Android 实现由 Ynhuit.Android 在 CustomizeAppBuilder 里经
        // Haptics.PlatformFactory 提供；这里在加载 XAML 前注册。桌面端没有平台实现时保持空实现（静默）。
        // MainActivity.OnCreate 里也会先行注册一次；Haptics.Register 只接受首个真实实现，重复注册无操作。
        if (Controls.Haptics.Current is Controls.NoOpHapticFeedback
            && Controls.Haptics.PlatformFactory?.Invoke() is { } haptics)
            Controls.Haptics.Register(haptics);
        AvaloniaXamlLoader.Load(this);
        // 多语言：按设置（跟随系统 / 简体中文 / English）发布词典资源，{loc:Tr} 和 Loc.T 依赖它
        Services.Loc.Init();
#if DEBUG
        // 开发者工具挂载失败绝不能拖死启动（Android 上无桌面窗口环境）
        try { this.AttachDeveloperTools(); } catch { }
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 桌面端：默认手机比例窗口（412 x 860），可自由缩放；变宽后内容列最宽 720 居中
            desktop.MainWindow = new Window
            {
                Title = Branding.Brand.AppName,
                Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new System.Uri(Branding.Brand.WindowIconUri))),
                Width = 412,
                Height = 860,
                MinWidth = 320,
                MinHeight = 520,
                CanResize = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                // 沉浸式标题条：内容画进装饰区，标题条由 MainView 顶部的 TitleBar 自己画（40px，
                // 与 ExtendClientAreaTitleBarHeightHint 一致）；系统不再画标题栏
                ExtendClientAreaToDecorationsHint = true,
                ExtendClientAreaTitleBarHeightHint = 40,
                Content = new MainView { DataContext = new MainViewModel() }
            };
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            activity.MainViewFactory = () => new MainView { DataContext = new MainViewModel() };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new MainView { DataContext = new MainViewModel() };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
