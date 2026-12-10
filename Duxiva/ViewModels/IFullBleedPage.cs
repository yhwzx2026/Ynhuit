namespace Duxiva.ViewModels;

/// <summary>
/// 页面内容画到状态栏下面（横幅延伸到顶部）。IsFullBleed 可随状态变化
/// （如主界面只有「你」Tab 是全出血），变化时需触发 PropertyChanged。
/// </summary>
public interface IFullBleedPage
{
    bool IsFullBleed { get; }
}
