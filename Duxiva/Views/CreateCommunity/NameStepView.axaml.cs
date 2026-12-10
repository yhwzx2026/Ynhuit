using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Duxiva.ViewModels.CreateCommunity;

namespace Duxiva.Views.CreateCommunity;

/// <summary>
/// 原版行为：输入框有焦点（或名称为空）时显示「可用名称」+ 输入框；
/// 失去焦点后两者收起，底部换成紧凑胶囊「✎ v/名称」，点按重新进入编辑。
/// </summary>
public partial class NameStepView : UserControl
{
    private bool _hasBeenFocused;

    public NameStepView()
    {
        InitializeComponent();
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty)
            {
                if (Editor.IsKeyboardFocusWithin) _hasBeenFocused = true;
                UpdateMode();
            }
        };
        CompactPill.Click += (_, _) =>
        {
            ShowEditor(true);
            Dispatcher.UIThread.Post(() =>
                Editor.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.Focus());
        };
    }

    private void UpdateMode()
    {
        var name = (DataContext as NameStepViewModel)?.Name;
        // 首次进入页面不收起；只有编辑过并离开输入框后才收起
        var compact = _hasBeenFocused && !Editor.IsKeyboardFocusWithin && !string.IsNullOrEmpty(name);
        ShowEditor(!compact);
    }

    private void ShowEditor(bool editing)
    {
        EditorArea.IsVisible = editing;
        CompactPill.IsVisible = !editing;
    }

    /// <summary>截图 / 测试用：直接切换到收起状态。</summary>
    public void Collapse()
    {
        _hasBeenFocused = true;
        ShowEditor(false);
    }
}
