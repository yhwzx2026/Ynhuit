using Duxiva.Services;
using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Duxiva.ViewModels.Post;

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

    private bool CanSend() => !string.IsNullOrWhiteSpace(Text);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private void Send() => _submit(Text!.Trim());

    /// <summary>用于选择 / 上传媒体；设计器里为 null。</summary>
    public Services.AppServices? App { get; init; }

    [ObservableProperty] public partial bool IsUploading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGifOpen))]
    public partial GifPickerViewModel? Gif { get; private set; }

    public bool IsGifOpen => Gif is not null;

    /// <summary>链接：插入 Markdown 链接；图片 / 视频：选择后经 IComposeService.UploadMediaAsync 上传，再插入地址；GIF：待接 GIF 搜索服务。</summary>
    [RelayCommand]
    private async System.Threading.Tasks.Task Attach(string kind)
    {
        switch (kind)
        {
            case "link":
                Text = (Text ?? "") + Loc.T("comment.linkTemplate");
                return;
            case "gif":
                // 输入框上方的 GIF 面板（ISearchService.SearchGifsAsync），再点一次收起
                if (Gif is not null || App is null) { Gif = null; return; }
                Gif = new GifPickerViewModel(App, g =>
                {
                    Text = (Text ?? "") + (string.IsNullOrEmpty(Text) ? "" : "\n") + $"![gif]({g.Url})";
                    Gif = null;
                });
                return;
        }
        if (App?.MediaPicker is not { } picker) { App?.Toast(Loc.T("common.pickerUnsupported")); return; }
        try
        {
            var picked = await picker.PickAsync(kind == "video" ? Services.MediaKind.Video : Services.MediaKind.Image);
            if (picked is null) return;
            IsUploading = true;
            await using (picked.Content)
            {
                var up = await App.Data.Compose.UploadMediaAsync(picked.Content, picked.FileName, picked.ContentType);
                Text = (Text ?? "") + (string.IsNullOrEmpty(Text) ? "" : "\n") + $"![{picked.FileName}]({up.Url})";
            }
        }
        catch (Exception e) { App.ReportError(e); }
        finally { IsUploading = false; }
    }
}
