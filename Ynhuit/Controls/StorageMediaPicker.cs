using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Ynhuit.Services;

namespace Ynhuit.Controls;

/// <summary>用 Avalonia StorageProvider 实现的媒体选择（Android 上即系统文件 / 相册选择器）。</summary>
public sealed class StorageMediaPicker(TopLevel top) : IMediaPicker
{
    public async Task<PickedMedia?> PickAsync(MediaKind kind)
    {
        // GIF 单独一档：只放行 .gif（评论 GIF 走本地选文件→图床，不再走 GIF 搜索服务）；
        // 图片档 ImageAll 本就含 gif。上传图床按扩展名保留 .gif（UploadChatImageAsync 白名单含 gif）。
        var type = kind switch
        {
            MediaKind.Image => FilePickerFileTypes.ImageAll,
            MediaKind.Gif => new FilePickerFileType("GIF") { Patterns = ["*.gif"], MimeTypes = ["image/gif"] },
            _ => new FilePickerFileType("视频") { Patterns = ["*.mp4", "*.mov", "*.webm"], MimeTypes = ["video/*"] },
        };
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false, FileTypeFilter = [type],
            Title = kind switch { MediaKind.Image => "选择图片", MediaKind.Gif => "选择 GIF", _ => "选择视频" },
        });
        if (files.FirstOrDefault() is not { } f) return null;
        var ext = System.IO.Path.GetExtension(f.Name).ToLowerInvariant();
        var mime = ext switch
        {
            ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg",
            ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".webm" => "video/webm",
            _ => kind == MediaKind.Video ? "video/*" : "image/*",
        };
        return new PickedMedia(await f.OpenReadAsync(), f.Name, mime);
    }
}
