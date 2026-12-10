using Avalonia.Controls;
using Avalonia.Input;
using Duxiva.ViewModels.Auth;

namespace Duxiva.Views.Auth;

public partial class AuthSheet : UserControl
{
    private const string Prefix = "继续操作，即表示你同意我们的";
    private const string Terms = "用户协议";
    private const string Middle = "并确认已了解";
    private const string Privacy = "隐私政策";

    public AuthSheet()
    {
        InitializeComponent();
        Legal.Tapped += OnLegalTapped;
    }

    /// <summary>根据点击的字符位置判断点的是「用户协议」还是「隐私政策」。</summary>
    private void OnLegalTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not AuthSheetViewModel vm) return;
        var hit = Legal.TextLayout.HitTestPoint(e.GetPosition(Legal));
        var i = hit.TextPosition;
        int t0 = Prefix.Length, t1 = t0 + Terms.Length;
        int p0 = t1 + Middle.Length, p1 = p0 + Privacy.Length;
        if (i >= t0 && i < t1) vm.OpenTermsCommand.Execute(null);
        else if (i >= p0 && i < p1) vm.OpenPrivacyCommand.Execute(null);
    }
}
