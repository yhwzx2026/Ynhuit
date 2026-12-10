using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Duxiva.Services.Images;

namespace Duxiva.Controls;

/// <summary>
/// 给 Image 绑定「图片地址」而不是 Bitmap：<c>&lt;Image c:RemoteImage.Url="{Binding AvatarUrl}" /&gt;</c>。
/// 地址可以是 http(s) 网络图片、avares:// 资源或 Assets/Images 下的文件名；由 <see cref="ImageLoader.Current"/> 加载。
/// 地址变化时取消上一次加载，避免列表复用时图片错位。
/// </summary>
public static class RemoteImage
{
    public static readonly AttachedProperty<string?> UrlProperty =
        AvaloniaProperty.RegisterAttached<Image, string?>("Url", typeof(RemoteImage));

    /// <summary>可选：按显示宽度（像素）解码，节省内存。</summary>
    public static readonly AttachedProperty<int> DecodeWidthProperty =
        AvaloniaProperty.RegisterAttached<Image, int>("DecodeWidth", typeof(RemoteImage));

    private static readonly AttachedProperty<CancellationTokenSource?> CtsProperty =
        AvaloniaProperty.RegisterAttached<Image, CancellationTokenSource?>("Cts", typeof(RemoteImage));

    static RemoteImage() => UrlProperty.Changed.AddClassHandler<Image>((img, _) => Load(img));

    public static string? GetUrl(Image i) => i.GetValue(UrlProperty);
    public static void SetUrl(Image i, string? v) => i.SetValue(UrlProperty, v);
    public static int GetDecodeWidth(Image i) => i.GetValue(DecodeWidthProperty);
    public static void SetDecodeWidth(Image i, int v) => i.SetValue(DecodeWidthProperty, v);

    private static async void Load(Image img)
    {
        img.GetValue(CtsProperty)?.Cancel();
        var url = GetUrl(img);
        if (string.IsNullOrWhiteSpace(url)) { img.Source = null; return; }

        var w = GetDecodeWidth(img);
        // 设置 › 低数据模式：按较小宽度解码（服务端没有缩略图尺寸，只省内存 / 解码，不省流量）
        if (Services.UserSettings.Current.LowDataMode) w = w > 0 ? System.Math.Min(w, Services.ContentPrefs.LowDataDecodeWidth) : Services.ContentPrefs.LowDataDecodeWidth;
        int? width = w > 0 ? w : null;
        var loader = ImageLoader.Current;
        var hit = loader.TryGetCached(url, width);
        if (hit is not null) { img.Source = hit; return; }

        img.Source = null;
        var cts = new CancellationTokenSource();
        img.SetValue(CtsProperty, cts);
        var bmp = await loader.LoadAsync(url, width, cts.Token);
        if (cts.IsCancellationRequested) return;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (GetUrl(img) == url) img.Source = bmp;
        });
    }
}
