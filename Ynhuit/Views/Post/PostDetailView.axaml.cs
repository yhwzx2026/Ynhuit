using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Ynhuit.Controls;
using Ynhuit.Platform;
using Ynhuit.Services;
using Ynhuit.ViewModels.Post;

namespace Ynhuit.Views.Post;

public partial class PostDetailView : UserControl
{
    private ScrollMemory? _scrollMemory;
    /// <summary>右下角 ⌄ 闲置隐藏计时：停滚 2.5 秒后收起，不挡正文里的链接行；再滚动时恢复。</summary>
    private readonly DispatcherTimer _fabIdleTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };

    public PostDetailView()
    {
        InitializeComponent();
        _fabIdleTimer.Tick += (_, _) => { _fabIdleTimer.Stop(); NextCommentButton.IsVisible = false; };
        Scroller.ScrollChanged += (_, _) =>
        {
            // 滚过帖子头部后，顶栏显示社区名
            if (DataContext is PostDetailViewModel vm)
                vm.ShowTitleInBar = Scroller.Offset.Y > 140;
            UpdateFabVisibility();
            _fabIdleTimer.Stop();
            _fabIdleTimer.Start();
        };
        NextCommentButton.Click += OnNextComment;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not PostDetailViewModel vm) return;
            // 记住评论位置：离开（进链接 / 用户主页 / 图片查看器）再回来恢复到离开时的评论处（和信息流同一套机制）；
            // 正在搜评论、或通知深链要跳到指定评论时不记不恢复，深链优先
            _scrollMemory?.Dispose();
            _scrollMemory = new ScrollMemory(Scroller, CommentList, vm.ScrollKey,
                dc => (dc as CommentViewModel)?.Id,
                () => vm.IsSearching || vm.TargetCommentId is not null);
            vm.ScrollToCommentRequested += (_, c) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToComment(c),
                Avalonia.Threading.DispatcherPriority.Loaded);
            if (vm.Highlighted is { } h0)   // 评论在视图创建前已加载完（Mock 同步返回）
                Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToComment(h0), Avalonia.Threading.DispatcherPriority.Loaded);
            vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PostDetailViewModel.IsSearching))
                    {
                        ApplyTopBarOverlay();
                        if (vm.IsSearching)
                            Avalonia.Threading.Dispatcher.UIThread.Post(() => SearchBox.Focus());
                    }
                };
            // 评论到齐后（Mock 同步返回时立即）按规则刷新 ⌄ 的可见性
            Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdateFabVisibility(), Avalonia.Threading.DispatcherPriority.Loaded);
        };
        Unloaded += (_, _) =>
        {
            FontScale.Changed -= OnFontScaleChanged;
            UserSettings.Current.PropertyChanged -= OnSettingsChanged;
            _fabIdleTimer.Stop();
            _scrollMemory?.Dispose(); _scrollMemory = null;
        };
        UserSettings.Current.PropertyChanged += OnSettingsChanged;
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UserSettings.CommentJumpButton)) UpdateFabVisibility();
        if (e.PropertyName == nameof(UserSettings.NewTopBarLayout)) ApplyTopBarOverlay();
    }

    /// <summary>右下角 ⌄ 的可见性：设置关了就一直藏；没有下一条一级评论（已滚过最后一条）也藏，
    /// 否则它就是个挡字的圆钮。只看一级评论（和 OnNextComment 同一口径）。</summary>
    private void UpdateFabVisibility()
    {
        if (!UserSettings.Current.CommentJumpButton) { NextCommentButton.IsVisible = false; return; }
        NextCommentButton.IsVisible = HasNextTopComment();
    }

    private bool HasNextTopComment()
    {
        var content = Scroller.Content as Visual;
        if (content is null) return false;
        // 已滚到底：点它目标会被钳制回当前位置、等于没动，藏起来（最后一条一级评论
        // 虽在视口内、Y 仍大于视口顶，但跳过去也不会再滚动）。
        var maxY = System.Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
        if (Scroller.Offset.Y >= maxY) return false;
        var current = Scroller.Offset.Y + 4;
        // 已生成的容器里找视口下方的一级评论（虚拟化下只能看到视口附近）
        if (CommentList.GetRealizedContainers()
            .Where(c => c.DataContext is CommentViewModel { IsTopLevel: true })
            .Select(c => c.TranslatePoint(default, content)?.Y ?? double.MaxValue)
            .Any(y => y > current)) return true;
        // 视口下方还没生成的：按 ViewModel 扫——最后一个已生成条目之后还有一级评论就是有
        if (DataContext is PostDetailViewModel vm && vm.VisibleComments.Count > 0)
        {
            var lastRealized = CommentList.GetRealizedContainers()
                .Select(c => c.DataContext as CommentViewModel)
                .Where(v => v is not null)
                .Select(v => vm.VisibleComments.IndexOf(v!))
                .Where(i => i >= 0).DefaultIfEmpty(-1).Max();
            var start = System.Math.Max(1, lastRealized + 1);
            return vm.VisibleComments.Skip(start).Any(c => c.IsTopLevel);
        }
        return false;
    }

    /// <summary>顶栏 / 搜索行 / 底部「加入对话」跟字号走：小字号变窄变矮（0.9 倍时顶栏 56→50、搜索行 64→58、「加入对话」58→52），
    /// 大字号变高；搜索框本身 48 不缩（里面有个 48 高的清除按钮，框缩了按钮会戳出来）。</summary>
    private void ApplyChrome()
    {
        TopBar.MinHeight = FontScale.Chrome(48); // 新版顶栏缩窄后胶囊高
        SearchRow.Height = FontScale.Chrome(64);
        TopBarOld.MinHeight = FontScale.Chrome(56);
        SearchRowOld.Height = FontScale.Chrome(64);
        JoinButton.MinHeight = FontScale.Chrome(52);
        JoinButton.CornerRadius = new CornerRadius(FontScale.Chrome(26));
        ApplyTopBarOverlay();
    }

    /// <summary>新版顶栏悬浮透明（2026-12-15 用户真机：胶囊背后整宽实色顶栏带没隐去）：
    /// 顶栏仍 Dock 在顶部占位，但内容区负上边距拉到栏下、首屏用 TopSpacer 让出栏高，
    /// 滚动后正文从胶囊间隙透出，只露胶囊本身。旧布局边距/占位归零，完全回上一版本。
    /// 个人主页 / 板块页原本就是 GlassTopBar 透明悬浮，无此病。</summary>
    private void ApplyTopBarOverlay()
    {
        var searching = DataContext is PostDetailViewModel { IsSearching: true };
        var barH = searching ? FontScale.Chrome(64) : FontScale.Chrome(48) + 12;
        if (UserSettings.Current.NewTopBarLayout)
        {
            ContentGrid.Margin = new Thickness(0, -barH, 0, 0);
            TopSpacer.Height = barH;
            SkeletonPanel.Margin = new Thickness(0, barH, 0, 0);
        }
        else
        {
            ContentGrid.Margin = new Thickness(0);
            TopSpacer.Height = 0;
            SkeletonPanel.Margin = new Thickness(0, 60, 0, 0);
        }
    }

    private void OnFontScaleChanged(object? sender, System.EventArgs e) => ApplyChrome();

    /// <summary>把通知目标评论滚到视口上方约 1/4 处。评论列表是虚拟化的，目标容器可能还没生成：
    /// 先按已生成容器的平均高度估算位置滚过去，等布局生成容器后再精确定位（带重试收敛）。</summary>
    public void ScrollToComment(CommentViewModel target)
    {
        if (DataContext is PostDetailViewModel vm)
            ScrollToIndex(vm.VisibleComments.IndexOf(target), placeAtQuarter: true, retries: 10, DateTime.UtcNow.AddSeconds(5));
    }

    /// <summary>按下标滚动到一条评论。容器已生成时精确定位；没生成时按已生成容器的平均高度估算，
    /// 滚过去等布局生成后再精确定位（虚拟化下远处条目没有容器，只能这样分步收敛；5 秒后放弃）。</summary>
    private void ScrollToIndex(int index, bool placeAtQuarter, int retries, DateTime deadline)
    {
        var content = Scroller.Content as Visual;
        if (content is null || DataContext is not PostDetailViewModel vm || index < 0 || index >= vm.VisibleComments.Count) return;
        var max = System.Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
        var target = vm.VisibleComments[index];
        var box = CommentList.GetRealizedContainers().FirstOrDefault(c => c.DataContext == target);
        if (box is not null && box.Bounds.Height > 0 && box.TranslatePoint(default, content) is { } pt)
        {
            var y = System.Math.Max(0, pt.Y - (placeAtQuarter ? Scroller.Viewport.Height / 4 : 0));
            Scroller.Offset = new Vector(Scroller.Offset.X, System.Math.Min(y, max));
            return;
        }
        if (retries <= 0 || DateTime.UtcNow > deadline) return;
        // 还没生成容器：按离目标最近的已生成容器位置 + 平均条目高度估算，滚过去再试。
        var realized = CommentList.GetRealizedContainers()
            .Select(c => (c, v: c.DataContext as CommentViewModel))
            .Where(t => t.v is not null)
            .Select(t => (t.c, i: vm.VisibleComments.IndexOf(t.v!)))
            .Where(t => t.i >= 0 && t.c.Bounds.Height > 0 && t.c.TranslatePoint(default, content) is not null)
            .Select(t => (t.i, y: t.c.TranslatePoint(default, content)!.Value.Y, h: t.c.Bounds.Height))
            .ToList();
        if (realized.Count == 0)
        {
            // 一个容器都没生成（还没布局完）：等下一次布局再试
            void Once0(object? s, System.EventArgs e) { LayoutUpdated -= Once0; if (DateTime.UtcNow <= deadline) Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToIndex(index, placeAtQuarter, retries - 1, deadline)); }
            LayoutUpdated += Once0;
            return;
        }
        var avgH = realized.Average(t => t.h);
        var anchor = realized.MinBy(t => System.Math.Abs(t.i - index));
        var estY = anchor.y + (index - anchor.i) * avgH - (placeAtQuarter ? Scroller.Viewport.Height / 4 : 0);
        Scroller.Offset = new Vector(Scroller.Offset.X, System.Math.Clamp(estY, 0, max));
        void Once(object? s, System.EventArgs e) { LayoutUpdated -= Once; if (DateTime.UtcNow <= deadline) Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToIndex(index, placeAtQuarter, retries - 1, deadline)); }
        LayoutUpdated += Once;
    }

    /// <summary>右下角 ⌄：滚动到当前视口下方的下一条一级评论。视口下方还没生成的（虚拟化），
    /// 按 ViewModel 找下标、估算滚过去（ScrollToIndex 会在容器生成后精确定位）。</summary>
    private void OnNextComment(object? sender, RoutedEventArgs e)
    {
        var content = Scroller.Content as Visual;
        if (content is null) return;
        var current = Scroller.Offset.Y + 4;
        var next = CommentList.GetRealizedContainers()
            .Where(c => c.DataContext is CommentViewModel { IsTopLevel: true })
            .Select(c => c.TranslatePoint(default, content)?.Y ?? double.MaxValue)
            .Where(y => y > current)
            .DefaultIfEmpty(double.NaN)
            .Min();
        if (!double.IsNaN(next))
        {
            Scroller.Offset = new Vector(Scroller.Offset.X, next);
            return;
        }
        if (DataContext is PostDetailViewModel vm && vm.VisibleComments.Count > 0)
        {
            var lastRealized = CommentList.GetRealizedContainers()
                .Select(c => c.DataContext as CommentViewModel)
                .Where(v => v is not null)
                .Select(v => vm.VisibleComments.IndexOf(v!))
                .Where(i => i >= 0).DefaultIfEmpty(-1).Max();
            var start = System.Math.Max(1, lastRealized + 1);
            for (var i = start; i < vm.VisibleComments.Count; i++)
            {
                if (vm.VisibleComments[i].IsTopLevel)
                {
                    ScrollToIndex(i, placeAtQuarter: false, retries: 10, DateTime.UtcNow.AddSeconds(5));
                    return;
                }
            }
        }
    }
}
