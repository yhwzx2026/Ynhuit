using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Duxiva.Controls;

/// <summary>把 Button.Content 里的 Geometry 交给 PathIcon。</summary>
public sealed class GeometryConverter : IValueConverter
{
    public static readonly GeometryConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value as Geometry;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
