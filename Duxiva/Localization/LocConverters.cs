using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Duxiva.Services;

namespace Duxiva.Localization;

/// <summary>
/// 绑定里需要带参数的多语言文字（无反射）：
/// <c>Text="{Binding Count, Converter={x:Static loc:LocConverters.Plural}, ConverterParameter=customFeeds.communities}"</c>
/// → Loc.P("customFeeds.communities", Count)；<c>Format</c> → Loc.T(key, value)。
/// 绑定值本身不会因切换语言重新求值，依赖 MainViewModel 重建主界面。
/// </summary>
public static class LocConverters
{
    public static readonly IValueConverter Plural = new FuncValueConverter<object?, string?, string>((v, key) =>
        key is null ? v?.ToString() : Loc.P(key, Convert.ToInt64(v ?? 0, CultureInfo.InvariantCulture)));

    public static readonly IValueConverter Format = new FuncValueConverter<object?, string?, string>((v, key) =>
        key is null ? v?.ToString() : Loc.T(key, v));
}
