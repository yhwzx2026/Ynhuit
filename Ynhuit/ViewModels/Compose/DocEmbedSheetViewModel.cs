using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;

namespace Ynhuit.ViewModels.Compose;

/// <summary>
/// 嵌入文档（插入菜单）：选平台、粘公开分享链接，生成 %[平台](链接) 一行插进正文。
/// 平台按链接域名自动预选（notion.so / flowus.cn），也可手动改。
/// </summary>
public partial class DocEmbedSheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    private readonly Action<string> _done;

    public DocEmbedSheetViewModel(AppServices app, Action<string> done)
    {
        _app = app;
        _done = done;
    }

    public DocEmbedSheetViewModel() : this(new AppServices(), _ => { }) { }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotion), nameof(IsFlowUs), nameof(IsYuque), nameof(IsFeishu), nameof(IsTencentDocs), nameof(IsKingsoftDocs), nameof(IsBlog), nameof(CanConfirm))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Platform { get; set; } = "Notion";

    public bool IsNotion => Platform == "Notion";
    public bool IsFlowUs => Platform == "FlowUs";
    public bool IsYuque => Platform == "语雀";
    public bool IsFeishu => Platform == "飞书";
    public bool IsTencentDocs => Platform == "腾讯文档";
    public bool IsKingsoftDocs => Platform == "金山文档";
    public bool IsBlog => Platform == "博客";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirm))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string Url { get; set; } = "";

    partial void OnUrlChanged(string value)
    {
        // 粘链接自动认平台，少一步手选
        if (value.Contains("feishu.cn", StringComparison.OrdinalIgnoreCase)
            || value.Contains("larksuite.com", StringComparison.OrdinalIgnoreCase)
            || value.Contains("larkoffice.com", StringComparison.OrdinalIgnoreCase)) Platform = "飞书";
        else if (value.Contains("docs.qq.com", StringComparison.OrdinalIgnoreCase)) Platform = "腾讯文档";
        else if (value.Contains("kdocs.cn", StringComparison.OrdinalIgnoreCase)
            || value.Contains("wps.cn", StringComparison.OrdinalIgnoreCase)) Platform = "金山文档";
        else if (value.Contains("github.io", StringComparison.OrdinalIgnoreCase)) Platform = "博客";
        else if (value.Contains("yuque.com", StringComparison.OrdinalIgnoreCase)) Platform = "语雀";
        else if (value.Contains("flowus.cn", StringComparison.OrdinalIgnoreCase)) Platform = "FlowUs";
        else if (value.Contains("notion.", StringComparison.OrdinalIgnoreCase)) Platform = "Notion";
    }

    public bool CanConfirm => Uri.TryCreate(Url.Trim(), UriKind.Absolute, out var uri)
        && (uri.Scheme == "http" || uri.Scheme == "https");

    [RelayCommand] private void PickNotion() => Platform = "Notion";
    [RelayCommand] private void PickFlowUs() => Platform = "FlowUs";
    [RelayCommand] private void PickYuque() => Platform = "语雀";
    [RelayCommand] private void PickFeishu() => Platform = "飞书";
    [RelayCommand] private void PickTencentDocs() => Platform = "腾讯文档";
    [RelayCommand] private void PickKingsoftDocs() => Platform = "金山文档";
    [RelayCommand] private void PickBlog() => Platform = "博客";
    [RelayCommand] private void Cancel() => _app.Sheets.Close();

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        _app.Sheets.Close();
        _done($"%[{Platform}]({Url.Trim()})");
    }
}
