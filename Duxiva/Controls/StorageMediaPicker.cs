using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Duxiva.Services;

namespace Duxiva.Controls;

/// <summary>用 Avalonia StorageProvider 实现的媒体选择（Android 上即系统文件 / 相册选择器）。</summary>
public sealed class StorageMediaPicker(TopLevel top) : IMediaPicker
{
    public async Task<PickedMedia?> PickAsync(MediaKind kind)
    {
        var type = kind == MediaKind.Image ? FilePickerFileTypes.ImageAll
            : new FilePickerFileType("视频") { Patterns = ["*.mp4", "*.mov", "*.webm"], MimeTypes = ["video/*"] };
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false, FileTypeFilter = [type],
            Title = kind == MediaKind.Image ? "选择图片" : "选择视频",
        });
        if (files.FirstOrDefault() is not { } f) return null;
        var ext = System.IO.Path.GetExtension(f.Name).ToLowerInvariant();
        var mime = ext switch
        {
            ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg",
            ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".webm" => "video/webm",
            _ => kind == MediaKind.Image ? "image/*" : "video/*",
        };
        return new PickedMedia(await f.OpenReadAsync(), f.Name, mime);
    }
}
