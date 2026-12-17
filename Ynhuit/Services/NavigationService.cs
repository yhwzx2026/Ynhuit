using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Ynhuit.ViewModels;

namespace Ynhuit.Services;

/// <summary>
/// 页面栈（VM 层）+ NavigationPage 适配层（官方库翻新第 1 步）。
/// 对外 API 不变（95 处 Nav.Push/SetRoot/Replace/PopToRoot/GoBack 调用点不动）；
/// 内部把 VM 栈镜像到 NavigationPage 的 Page 栈：每个 VM 的 View 用薄 ContentPage
/// 包一层再 push（不改 73 个视图的根元素），全页 HasNavigationBar=false（顶栏还是我们自己画的），
/// 转场显式传 null（无动画，与原来瞬间切换一致）。
/// 导航操作串行化：NavigationPage 在 IsNavigating 期间会静默丢弃新的 Push/Pop，
/// 所以所有操作排队、一次只跑一个；返回只走 MainViewModel.HandleBack() 一条路
/// （NavigationPage 本身不接 TopLevel.BackRequested，不会双重 pop，实测见 snap navtest）。
/// </summary>
public partial class NavigationService : ObservableObject
{
    private readonly Stack<ViewModelBase> _back = new();

    /// <summary>与 Page 栈一一对应的 VM 顺序表（[0] = 根页，末尾 = Current），供重建与同步用。</summary>
    private readonly List<ViewModelBase> _ordered = new();

    private readonly Queue<Func<Task>> _ops = new();
    private bool _pumping;
    private NavigationPage? _host;

    /// <summary>字号切换后待重建的非当前页：回退到前台时再重建。
    /// 注意：对非当前页直接重置 ContentTemplate 会丢视图（实测：根页在栈底时重置，
    /// PopToRoot 回来后视图不再出现），所以只在页面成为当前页时重建它。</summary>
    private readonly HashSet<ContentPage> _stalePages = new();

    [ObservableProperty]
    public partial ViewModelBase? Current { get; private set; }

    public bool CanGoBack => _back.Count > 0;

    /// <summary>MainView 把 NavigationPage 交给适配层；挂上时按当前 VM 栈重建 Page 栈。</summary>
    public void AttachHost(NavigationPage host)
    {
        if (_host == host) return;
        _host = host;
        host.IsGestureEnabled = false;   // 边缘右滑返回先关，只走 HandleBack
        host.PageTransition = null;      // 转场显式关（与原来瞬间切换一致）
        host.ModalTransition = null;
        // 回退到前台的页面若在上次字号切换后没重建过，在这里重建（见 _stalePages）
        host.Popped += (_, _) => RebuildStaleTop();
        host.PoppedToRoot += (_, _) => RebuildStaleTop();
        Enqueue(async () =>
        {
            if (_host is null || _ordered.Count == 0) return;
            if (_host.Content is null)
            {
                _host.Content = Wrap(_ordered[0]);
                for (var i = 1; i < _ordered.Count; i++)
                    await _host.PushAsync(Wrap(_ordered[i]), null);
            }
        });
        Pump();
    }

    /// <summary>字号切换：当前页立即重建（与原来 PageHost.ContentTemplate 重建等价）；
    /// 栈里其余页记为待重建，回退到前台时再重建（对非当前页直接重置会丢视图）。</summary>
    public void RebuildAllPages()
    {
        Enqueue(() =>
        {
            if (_host is null) return Task.CompletedTask;
            var stack = _host.NavigationStack;
            for (var i = 0; i < stack.Count && i < _ordered.Count; i++)
            {
                if (stack[i] is not ContentPage cp) continue;
                if (i == stack.Count - 1)
                    cp.ContentTemplate = new ViewLocator();   // 当前页：新实例 → ContentPresenter 重建页面视图
                else
                    _stalePages.Add(cp);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>回退后新的当前页若是待重建的，重建它；同时清掉已不在栈里的待重建页。</summary>
    private void RebuildStaleTop()
    {
        if (_host is null) return;
        var stack = _host.NavigationStack;
        if (stack.Count == 0) return;
        _stalePages.RemoveWhere(p => !stack.Contains(p));
        if (stack[^1] is ContentPage top && _stalePages.Remove(top))
            top.ContentTemplate = new ViewLocator();
    }

    /// <summary>VM 的 View 用薄 ContentPage 包一层：ContentTemplate 走 ViewLocator（与原来 PageHost 相同机制），
    /// 安全区仍由 MainView 手动管（AutomaticallyApplySafeAreaPadding=false，防 R5 双重让位）。</summary>
    private static ContentPage Wrap(ViewModelBase vm)
    {
        var page = new ContentPage
        {
            Content = vm,
            ContentTemplate = new ViewLocator(),
            AutomaticallyApplySafeAreaPadding = false,
            // 背景透明：底色仍由 MainView 的 Panel（Dx.Brush.Background）提供；
            // ContentPage 在 Fluent 主题里的默认底色是纯黑，不设会把底色盖掉。
            Background = Avalonia.Media.Brushes.Transparent,
        };
        // 前景色同样要显式透传：Fluent 主题的页面样式会把 TextElement.Foreground
        // 钉成主题默认白（#FFFFFF），不设的话、所有没写 Foreground 的文字会从
        // Dx.Brush.TextPrimary（#E5EBEE）变成纯白。动态资源，跟随浅色页切换。
        page.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty,
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Dx.Brush.TextPrimary"));
        NavigationPage.SetHasNavigationBar(page, false);
        return page;
    }

    private void Enqueue(Func<Task> op)
    {
        _ops.Enqueue(op);
        Pump();
    }

    private void Pump()
    {
        if (_pumping || _host is null) return;
        _pumping = true;
        Dispatcher.UIThread.Post(async () =>
        {
            while (_ops.Count > 0)
            {
                var op = _ops.Dequeue();
                try { await op(); }
                catch (Exception e) { App.LogError("nav", e); }
            }
            _pumping = false;
            if (_ops.Count > 0) Pump();
        });
    }

    public void Push(ViewModelBase page) => Push(page, null);

    /// <summary>带官方页面转场的 Push（搜索页打开用 CrossFade 150ms，与微交互 0.12–0.2s 令牌一致）；
    /// 不传转场时仍是 null（瞬间切换，其余 90 多处调用点行为不变）。</summary>
    public void Push(ViewModelBase page, Avalonia.Animation.IPageTransition? transition)
    {
        if (Current is not null) _back.Push(Current);
        Current = page;
        _ordered.Add(page);
        OnPropertyChanged(nameof(CanGoBack));
        Enqueue(async () =>
        {
            if (_host is null) return;
            await _host.PushAsync(Wrap(page), transition);
        });
    }

    /// <summary>清空栈并显示根页面（切换底部 Tab 时用）。
    /// 注意：对非空栈设 NavigationPage.Content 是 no-op（实测 navtest2：栈 A,B,C 设 Content=D 后仍是 A,B,C），
    /// 所以换根必须先 PopToRoot 再 Replace；只有空栈时设 Content 才建根。</summary>
    public void SetRoot(ViewModelBase page)
    {
        _back.Clear();
        Current = page;
        _ordered.Clear();
        _ordered.Add(page);
        OnPropertyChanged(nameof(CanGoBack));
        Enqueue(async () =>
        {
            if (_host is null) return;
            if (_host.StackDepth == 0)
            {
                _host.Content = Wrap(page);
                return;
            }
            await _host.PopToRootAsync(null);
            await _host.ReplaceAsync(Wrap(page), null);
        });
    }

    /// <summary>替换当前页面（如向导完成后直接进入新社区，返回时不再回到向导）。</summary>
    public void Replace(ViewModelBase page)
    {
        Current = page;
        if (_ordered.Count > 0) _ordered[^1] = page;
        else _ordered.Add(page);
        Enqueue(async () =>
        {
            if (_host is null) return;
            if (_host.StackDepth == 0) { _host.Content = Wrap(page); return; }   // 空栈时 ReplaceAsync 是 no-op，改设 Content 建根
            await _host.ReplaceAsync(Wrap(page), null);
        });
    }

    /// <summary>回到栈底（底部 Tab 在子页面里被点击时）。</summary>
    public void PopToRoot()
    {
        if (_back.Count == 0) return;
        while (_back.Count > 1) _back.Pop();
        Current = _back.Pop();
        _ordered.RemoveRange(1, _ordered.Count - 1);
        OnPropertyChanged(nameof(CanGoBack));
        Enqueue(async () =>
        {
            if (_host is null) return;
            await _host.PopToRootAsync(null);
        });
    }

    public bool GoBack()
    {
        if (_back.Count == 0) return false;
        Current = _back.Pop();
        _ordered.RemoveAt(_ordered.Count - 1);
        OnPropertyChanged(nameof(CanGoBack));
        Enqueue(async () =>
        {
            if (_host is null) return;
            await _host.PopAsync(null);
        });
        return true;
    }
}
