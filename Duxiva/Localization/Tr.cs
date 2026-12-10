using System;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Duxiva.Services;

namespace Duxiva.Localization;

/// <summary>
/// XAML 多语言文字：<c>Text="{loc:Tr drawer.popular}"</c>。
/// 等价于 <c>{DynamicResource L.drawer.popular}</c>（Loc 把当前语言发布成 Application 资源），切换语言时实时更新；
/// 资源订阅跟随控件的可视树挂载，不会因静态事件泄漏页面。无反射，适合 Android 裁剪 / AOT。
/// </summary>
public sealed class Tr : MarkupExtension
{
    public Tr() { }
    public Tr(string key) { Key = key; }

    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new DynamicResourceExtension(Loc.ResourcePrefix + Key).ProvideValue(serviceProvider);
}
