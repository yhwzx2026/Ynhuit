using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Media;

namespace Ynhuit.Controls.Motion;

/// <summary>
/// 大页面转场（2026-12-31）：淡入 + 轻微位移/缩放，240ms。
/// 此前 NavigationPage 转场显式传 null 硬切，点频道名进板块像没点中、
/// 卡一下直接出骨架；现在 Push/Pop/Replace 默认走这个转场，
/// 点击后页面立刻动起来（板块页另有预览即时进页，见 CommunityViewModel.Open）。
/// 减少动效开关开时 NavigationService 不传转场（瞬间切换），不在这里判断。
/// 结束/取消都恢复两页的 Opacity/RenderTransform，不留残留变换。
/// </summary>
public sealed class FadeSlidePageTransition : IPageTransition
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(240);

    public async Task Start(Visual? from, Visual? to, bool forward, CancellationToken cancellationToken)
    {
        if (to is null && from is null) return;
        var dir = forward ? 1 : -1;

        var fromOpacity = from?.Opacity ?? 1;
        var toOpacity = to?.Opacity ?? 1;
        var fromTransform = from?.RenderTransform;
        var toTransform = to?.RenderTransform;
        var fromOrigin = from?.RenderTransformOrigin ?? RelativePoint.Center;
        var toOrigin = to?.RenderTransformOrigin ?? RelativePoint.Center;

        var fromGroup = new TransformGroup();
        var fromMove = new TranslateTransform();
        fromGroup.Children.Add(fromMove);
        var toGroup = new TransformGroup();
        var toMove = new TranslateTransform();
        var toScale = new ScaleTransform(1, 1);
        toGroup.Children.Add(toScale);
        toGroup.Children.Add(toMove);

        try
        {
            if (from is not null)
            {
                from.RenderTransformOrigin = RelativePoint.Center;
                from.RenderTransform = fromGroup;
            }
            if (to is not null)
            {
                to.RenderTransformOrigin = RelativePoint.Center;
                to.RenderTransform = toGroup;
                to.Opacity = 0;
                toMove.X = 28 * dir;
                toScale.ScaleX = toScale.ScaleY = 0.985;
            }

            var sw = Stopwatch.StartNew();
            while (true)
            {
                var t = Math.Min(1, sw.Elapsed / Duration);
                var e = 1 - Math.Pow(1 - t, 3);   // cubic-out：起步快、落点稳
                if (from is not null)
                {
                    from.Opacity = fromOpacity * Math.Max(0, 1 - e * 1.5);
                    fromMove.X = -18 * dir * e;
                }
                if (to is not null)
                {
                    to.Opacity = toOpacity * e;
                    toMove.X = 28 * dir * (1 - e);
                    var k = 0.985 + 0.015 * e;
                    toScale.ScaleX = toScale.ScaleY = k;
                }
                if (t >= 1 || cancellationToken.IsCancellationRequested) break;
                await Task.Delay(15, cancellationToken);
            }
        }
        catch (OperationCanceledException) { /* 新导航打断：恢复原状即可 */ }
        finally
        {
            if (from is not null)
            {
                from.Opacity = fromOpacity;
                from.RenderTransform = fromTransform;
                from.RenderTransformOrigin = fromOrigin;
            }
            if (to is not null)
            {
                to.Opacity = toOpacity;
                to.RenderTransform = toTransform;
                to.RenderTransformOrigin = toOrigin;
            }
        }
    }
}
