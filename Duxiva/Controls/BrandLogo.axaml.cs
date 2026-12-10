using System;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Duxiva.Branding;

namespace Duxiva.Controls;

public partial class BrandLogo : UserControl
{
    private static Bitmap? _cache;
    private static string? _cacheUri;

    public BrandLogo()
    {
        InitializeComponent();
        if (_cacheUri != Brand.LogoUri) { _cache = new Bitmap(AssetLoader.Open(new Uri(Brand.LogoUri))); _cacheUri = Brand.LogoUri; }
        Img.Source = _cache;
    }
}
