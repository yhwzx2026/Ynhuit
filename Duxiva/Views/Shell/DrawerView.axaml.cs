using System;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Duxiva.Platform;
using Duxiva.ViewModels.Shell;

namespace Duxiva.Views.Shell;

public partial class DrawerView : UserControl
{
    private INotifyCollectionChanged? _communities;

    public DrawerView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => HookCommunities();
        FontScale.Changed += OnFontScaleChanged;
        Unloaded += (_, _) =>
        {
            FontScale.Changed -= OnFontScaleChanged;
            LayoutUpdated -= OnLayoutForChrome;
            UnhookCommunities();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyChrome();
        // 挂上时子元素可能还没进可视树（首跑 icons=0）：等第一次布局后再补一次，成功后退订
        LayoutUpdated += OnLayoutForChrome;
    }

    private void OnLayoutForChrome(object? sender, EventArgs e)
    {
        ApplyChrome();
        if (_chromeApplied) LayoutUpdated -= OnLayoutForChrome;
    }

    private void OnFontScaleChanged(object? sender, EventArgs e) => ApplyChrome();

    private void HookCommunities()
    {
        UnhookCommunities();
        if (DataContext is DrawerViewModel vm)
        {
            _communities = vm.Communities;
            _communities.CollectionChanged += OnCommunitiesChanged;
        }
    }

    private void UnhookCommunities()
    {
        if (_communities is not null)
        {
            _communities.CollectionChanged -= OnCommunitiesChanged;
            _communities = null;
        }
    }

    private void OnCommunitiesChanged(object? sender, NotifyCollectionChangedEventArgs e) => ApplyChrome();

    /// <summary>侧栏视觉尺寸跟字号走：行图标 20、头像 32/24 按 FontScale.Chrome 缩放（Reddit 实测：行图标约 20dp、社区头像约 20dp）。
    /// 行高 48/52 是触控热区，不缩；18 的小三角、主题按钮里 24 的图标不动。
    /// Tag 标记已处理过的元素，字号来回切时始终按基准值重算，不会越缩越小。</summary>
    private bool _chromeApplied;

    private void ApplyChrome()
    {
        var icons = this.GetVisualDescendants().OfType<PathIcon>().ToList();
        var tagged = 0;
        foreach (var icon in icons)
        {
            if (icon.Tag as string == "dx-icon" || Math.Abs(icon.Width - 20) < 0.01)
            {
                icon.Tag = "dx-icon";
                icon.Width = icon.Height = FontScale.Chrome(20);
                tagged++;
            }
        }
        if (tagged > 0) _chromeApplied = true;
        foreach (var b in this.GetVisualDescendants().OfType<Border>())
        {
            if (b.Tag as string == "dx-av32" || (Math.Abs(b.Width - 32) < 0.01 && Math.Abs(b.Height - 32) < 0.01))
            {
                b.Tag = "dx-av32";
                b.Width = b.Height = FontScale.Chrome(32);
                b.CornerRadius = new CornerRadius(FontScale.Chrome(16));
            }
            else if (b.Tag as string == "dx-av24" || (Math.Abs(b.Width - 24) < 0.01 && Math.Abs(b.Height - 24) < 0.01))
            {
                b.Tag = "dx-av24";
                b.Width = b.Height = FontScale.Chrome(24);
                b.CornerRadius = new CornerRadius(FontScale.Chrome(12));
            }
        }
    }
}
