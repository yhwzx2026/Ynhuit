using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Ynhuit.Platform;

namespace Ynhuit.Views.Post;

/// <summary>
/// 分享面板。布局尺寸跟字号走（2026-12-13 用户真机对照 参考客户端 示范：字体调到最小「小」时
/// 别处都缩小、分享框写死尺寸纹丝不动，比例大一圈）。基值是原写死值（tile 82、ring 64、
/// 标题 margin 26 等），全部过 FontScale.Chrome()：默认档（1.0）不变，「小」档（0.9）ring
/// 64→57.6、tile 82→73.8，与量测的 参考客户端 示范（圆圈 57.6dp、tile pitch 76.8dp）对齐。
/// 字号本身已由 FontScale 全局缩放，这里只缩布局，别重复缩字。
/// 做法照 CreatePostView.ApplyChrome + DrawerView 的 Tag 记基值（字号来回切不越缩越小）。
/// </summary>
public partial class ShareSheet : UserControl
{
    public ShareSheet()
    {
        InitializeComponent();
        ApplyChrome();
        FontScale.Changed += OnFontScaleChanged;
        Unloaded += (_, _) =>
        {
            FontScale.Changed -= OnFontScaleChanged;
            LayoutUpdated -= OnLayoutForChrome;
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ApplyChrome();
        // 上排 tile 是 ItemsControl 生成的，挂上时可能还没生成：等布局后再补一次
        LayoutUpdated += OnLayoutForChrome;
    }

    private void OnLayoutForChrome(object? sender, EventArgs e)
    {
        ApplyChrome();
        LayoutUpdated -= OnLayoutForChrome;
    }

    private void OnFontScaleChanged(object? sender, EventArgs e) => ApplyChrome();

    /// <summary>记基值：第一次见到时把当前尺寸存进 Tag，之后始终按基值 × 系数重算。</summary>
    private static double Base(Control c, string key, double current)
    {
        if (c.Tag is System.Collections.Generic.Dictionary<string, double> d && d.TryGetValue(key, out var v))
            return v;
        var dict = c.Tag as System.Collections.Generic.Dictionary<string, double>
                   ?? new System.Collections.Generic.Dictionary<string, double>();
        dict[key] = current;
        c.Tag = dict;
        return current;
    }

    private void ApplyChrome()
    {
        RootPanel.Margin = new Thickness(0, FontScale.Chrome(26), 0, FontScale.Chrome(14));
        HeadingText.Margin = new Thickness(0, 0, 0, FontScale.Chrome(26));
        TargetsItems.Margin = new Thickness(FontScale.Chrome(14), 0);
        DividerBorder.Margin = new Thickness(0, FontScale.Chrome(14), 0, FontScale.Chrome(14));
        ActionsPanel.Margin = new Thickness(FontScale.Chrome(14), 0);

        foreach (var v in this.GetVisualDescendants())
        {
            switch (v)
            {
                case Button b when b.Classes.Contains("tile"):
                    b.Width = FontScale.Chrome(Base(b, "tileW", 82));
                    break;
                case Border ring when ring.Classes.Contains("ring"):
                {
                    var d = FontScale.Chrome(Base(ring, "ringD", 64));
                    ring.Width = ring.Height = d;
                    ring.CornerRadius = new CornerRadius(d / 2);
                    break;
                }
                case Panel p when p.Parent is StackPanel && p.Children.Count == 3:
                {
                    // 上排 tile 的图标槽（ring + 两张 Image 叠放），与 ring 同步缩放
                    var d = FontScale.Chrome(Base(p, "slotD", 64));
                    p.Width = p.Height = d;
                    break;
                }
                case Image img:
                {
                    // Framed 图标基值 46、满圆图标基值 64（axaml 写死值，第一次按当前 Width 记）
                    var d = FontScale.Chrome(Base(img, "imgD", img.Width));
                    img.Width = img.Height = d;
                    break;
                }
                case PathIcon icon:
                {
                    // 下排 ring 里图标基值 25（转载到个人资料 30），按当前 Width 记
                    var d = FontScale.Chrome(Base(icon, "iconD", icon.Width));
                    icon.Width = icon.Height = d;
                    break;
                }
                case TextBlock label when label.Classes.Contains("label"):
                    label.Margin = new Thickness(0, FontScale.Chrome(9), 0, 0);
                    break;
            }
        }
    }
}
