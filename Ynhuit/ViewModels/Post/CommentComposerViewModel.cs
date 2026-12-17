using Ynhuit.Services;
using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ynhuit.ViewModels.Post;

/// <summary>底部评论编辑器（「正在评论 …」/「正在回复 …」）。</summary>
public partial class CommentComposerViewModel : ViewModelBase
{
    private readonly Action<string> _submit;

    public CommentComposerViewModel(string contextLabel, string contextTitle, Action<string> submit)
    {
        ContextLabel = contextLabel;
        ContextTitle = contextTitle;
        _submit = submit;
    }

    public CommentComposerViewModel() : this(Loc.T("comment.commenting"), "Alienware PC: Be Honest, was this a Good Deal?", _ => { }) { }

    public string ContextLabel { get; }
    public string ContextTitle { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string? Text { get; set; }

    /// <summary>右上角展开按钮：编辑器铺满屏幕</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    private bool CanSend() => !IsUploading && !string.IsNullOrWhiteSpace(Text);

    /// <summary>评论插入视频暂时放下（用户 2026-12-13）：云湖模式隐藏视频按钮不留死按钮；Mock/原生保留。</summary>
    public bool ShowVideoButton => !Services.Data.AppConfig.Current.UseYunhu;

    [RelayCommand(CanExecute = nameof(CanSend))]
    private void Send() => _submit(Text!.Trim());

    /// <summary>用于选择 / 上传媒体；设计器里为 null。</summary>
    public Services.AppServices? App { get; init; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsUploading { get; private set; }

    /// <summary>链接：插入 Markdown 链接模板。图片 / GIF：统一走发帖正文图床实现——本地选文件
    /// （GIF 只选 .gif）→ IComposeService.UploadMediaAsync 上传云湖图床（七牛，.gif 扩展名保留）
    /// → 文末插入 ![alt](图床url)；不再走 GIF 搜索服务（云湖模式 SearchGifsAsync 是 Pending，按钮是死的）。
    /// 视频：云湖模式按钮已隐藏，这里只剩 Mock/原生路径。上传中有状态、失败 toast（ReportError）。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task Attach(string kind)
    {
        if (kind == "link")
        {
            Text = (Text ?? "") + Loc.T("comment.linkTemplate");
            return;
        }
        if (App?.MediaPicker is not { } picker) { App?.Toast(Loc.T("common.pickerUnsupported")); return; }
        try
        {
            var picked = await picker.PickAsync(kind switch
            {
                "video" => Services.MediaKind.Video,
                "gif" => Services.MediaKind.Gif,
                _ => Services.MediaKind.Image,
            });
            if (picked is null) return;
            IsUploading = true;
            await using (picked.Content)
            {
                var up = await App.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType);
                var alt = kind == "gif" ? "gif" : picked.FileName;
                Text = (Text ?? "") + (string.IsNullOrEmpty(Text) ? "" : "\n") + $"![{alt}]({up.Url})";
            }
        }
        catch (Exception e) { App.ReportError(e); }
        finally { IsUploading = false; }
    }
}
