using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Duxiva.Controls;

/// <summary>
/// 会「滚动」的数字：就是一个 TextBlock（StyleKey 仍是 TextBlock，<c>TextBlock.score.up</c> 等样式照常生效），
/// 由 <see cref="VoteButton"/> 驱动：点击前 <see cref="Capture"/> 记下旧文本，点击后 <see cref="BeginRoll"/>，
/// 再逐帧写 <see cref="RollProgress"/>（0→1）：向上滚时旧数字向上滑出并淡出、新数字从下方滑入；向下滚反之。
/// 平时（不在滚动中）和普通 TextBlock 完全一样；绑定导致的文本变化（列表复用、刷新）不会滚动。
/// </summary>
public class RollingNumber : TextBlock
{
    public static readonly StyledProperty<double> RollProgressProperty =
        AvaloniaProperty.Register<RollingNumber, double>(nameof(RollProgress), 1.0);

    static RollingNumber() => AffectsRender<RollingNumber>(RollProgressProperty);

    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <summary>滚动进度：0 = 刚开始（显示旧数字），1 = 结束（只显示新数字）。</summary>
    public double RollProgress { get => GetValue(RollProgressProperty); set => SetValue(RollProgressProperty, value); }

    private string? _captured;
    private string? _oldText;
    private TextLayout? _oldLayout;
    private bool _up = true;

    /// <summary>是否正在滚动（旧数字仍可见）。</summary>
    public bool IsRolling => _oldText is not null && RollProgress < 1;

    /// <summary>点击前调用：记下当前文本。</summary>
    public void Capture() => _captured = Text;

    /// <summary>
    /// 点击后调用：文本确实变了就进入滚动（进度置 0），返回是否需要滚动。
    /// <paramref name="up"/> = 新数字从下方升上来（旧数字向上滑出）。
    /// </summary>
    public bool BeginRoll(bool up)
    {
        var old = _captured; _captured = null;
        _oldLayout?.Dispose(); _oldLayout = null;
        if (old is null || old == Text) { _oldText = null; RollProgress = 1; return false; }
        _oldText = old; _up = up;
        RollProgress = 0;
        return true;
    }

    /// <summary>结束滚动（直接显示新数字）。</summary>
    public void EndRoll()
    {
        _oldText = null;
        _oldLayout?.Dispose(); _oldLayout = null;
        RollProgress = 1;
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        var p = Math.Clamp(RollProgress, 0, 1);
        if (_oldText is null || p >= 1) { base.RenderTextLayout(context, origin); return; }

        // 位移用缓出曲线，透明度线性：旧数字前半程就基本消失，新数字后半程到位
        var e = 1 - Math.Pow(1 - p, 3);
        var h = Math.Max(Bounds.Height, FontSize * 1.2);
        var dir = _up ? -1 : 1;   // 向上滚：内容整体往上（y 变小）
        // 只在竖直方向裁剪（像老虎机的窗口）；水平放宽，旧数字更宽时不被截断
        using (context.PushClip(new Rect(-24, -1, Bounds.Width + 48, Bounds.Height + 2)))
        {
            _oldLayout ??= new TextLayout(_oldText, new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
                FontSize, Foreground, TextAlignment, TextWrapping.NoWrap);
            using (context.PushOpacity((1 - p) * (1 - p)))
            using (context.PushTransform(Matrix.CreateTranslation(0, dir * e * h)))
                _oldLayout.Draw(context, origin);

            using (context.PushOpacity(Math.Clamp(p * 1.6, 0, 1)))
            using (context.PushTransform(Matrix.CreateTranslation(0, -dir * (1 - e) * h)))
                base.RenderTextLayout(context, origin);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // 字体 / 颜色变了：旧数字的排版重建（颜色在滚动中逐帧变化）
        if (change.Property == ForegroundProperty || change.Property == FontSizeProperty || change.Property == FontWeightProperty)
        {
            _oldLayout?.Dispose(); _oldLayout = null;
        }
    }
}
