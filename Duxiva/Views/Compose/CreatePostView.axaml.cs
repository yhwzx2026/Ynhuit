using Avalonia.Controls;
using Duxiva.ViewModels.Compose;

namespace Duxiva.Views.Compose;

public partial class CreatePostView : UserControl
{
    private CreatePostViewModel? _vm;

    public CreatePostView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) { _vm.WrapSelection -= OnWrap; _vm.InsertText -= OnInsert; }
            _vm = DataContext as CreatePostViewModel;
            if (_vm is not null) { _vm.WrapSelection += OnWrap; _vm.InsertText += OnInsert; }
        };
    }

    /// <summary>粗体 / 斜体：在正文选区两侧加 Markdown 标记（没有选区时插入一对标记，光标放中间）。</summary>
    private void OnWrap(object? sender, (string Prefix, string Suffix) m)
    {
        var box = BodyBox;
        var text = box.Text ?? "";
        int a = System.Math.Min(box.SelectionStart, box.SelectionEnd), b = System.Math.Max(box.SelectionStart, box.SelectionEnd);
        a = System.Math.Clamp(a, 0, text.Length); b = System.Math.Clamp(b, 0, text.Length);
        box.Text = text[..a] + m.Prefix + text[a..b] + m.Suffix + text[b..];
        box.SelectionStart = a + m.Prefix.Length;
        box.SelectionEnd = b + m.Prefix.Length;
        box.Focus();
    }

    /// <summary>Markdown 模式插图：用指定文本替换当前选区，光标移到文本之后。</summary>
    private void OnInsert(object? sender, string text)
    {
        var box = BodyBox;
        var t = box.Text ?? "";
        int a = System.Math.Min(box.SelectionStart, box.SelectionEnd), b = System.Math.Max(box.SelectionStart, box.SelectionEnd);
        a = System.Math.Clamp(a, 0, t.Length); b = System.Math.Clamp(b, 0, t.Length);
        box.Text = t[..a] + text + t[b..];
        box.SelectionStart = box.SelectionEnd = a + text.Length;
        box.Focus();
    }
}
