using System.IO;
using System.Threading.Tasks;

namespace Ynhuit.Services;

/// <summary>图片（含 gif）/ 动图（只选 .gif）/ 视频。</summary>
public enum MediaKind { Image, Gif, Video }

/// <summary>选中的本地文件。调用方负责 Dispose 流。</summary>
public sealed record PickedMedia(Stream Content, string FileName, string ContentType);

/// <summary>选择图片 / 视频（MainView 用 TopLevel.StorageProvider 实现；Android 走系统相册）。</summary>
public interface IMediaPicker
{
    /// <returns>用户取消返回 null。</returns>
    Task<PickedMedia?> PickAsync(MediaKind kind);
}
