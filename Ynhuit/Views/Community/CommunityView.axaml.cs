using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Ynhuit.Controls;
using Ynhuit.Platform;
using Ynhuit.ViewModels.Community;
using Ynhuit.ViewModels.Feed;

namespace Ynhuit.Views.Community;

public partial class CommunityView : UserControl
{
    private ScrollMemory? _scrollMemory;

    public CommunityView()
    {
        InitializeComponent();
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
        // 滚到底自动加载下一页（2026-12-08：PullRefresh 阉割后，加载更多改由这里触发；刷新走 dock 点按）
        CommunityScroller.ScrollChanged += (_, _) =>
        {
            if (DataContext is CommunityViewModel vm && CommunityScroller.Extent.Height > 0
                && CommunityScroller.Offset.Y + CommunityScroller.Viewport.Height >= CommunityScroller.Extent.Height - 400)
                _ = vm.LoadMoreCommand.ExecuteAsync(null);
        };
        // 记住社区信息流位置：返回后恢复到离开时的位置（View 每次导航重建，偏移只活在视觉树里）
        DataContextChanged += (_, _) =>
        {
            _scrollMemory?.Dispose();
            _scrollMemory = null;
            if (DataContext is CommunityViewModel vm)
                _scrollMemory = new ScrollMemory(CommunityScroller, PostList, vm.ScrollKey,
                    dc => (dc as PostCardViewModel)?.Id);
        };
        Unloaded += (_, _) =>
        {
            _scrollMemory?.Dispose();
            _scrollMemory = null;
            FontScale.Changed -= OnFontScaleChanged;
        };
    }

    private void OnFontScaleChanged(object? sender, EventArgs e) => ApplyChrome();

    /// <summary>板块头视觉尺寸跟字号走：板块图标 56、名称旁三角 22 按 FontScale.Chrome 缩放；
    /// 订阅/铃铛按钮 48 是触控热区，横幅 78 不动。</summary>
    private void ApplyChrome()
    {
        HeaderAvatar.Width = HeaderAvatar.Height = FontScale.Chrome(56);
        HeaderAvatar.CornerRadius = new CornerRadius(FontScale.Chrome(28));
        HeaderCaret.Width = HeaderCaret.Height = FontScale.Chrome(22);
    }

    /// <summary>点社区名 / 「查看更多内容」进入「关于」页。</summary>
    private void OnNameTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is CommunityViewModel vm) vm.OpenAboutCommand.Execute(null);
    }
}
