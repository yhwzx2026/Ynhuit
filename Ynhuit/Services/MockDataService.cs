using System;
using System.Text.Json;
using Avalonia.Platform;
using Ynhuit.Models;

namespace Ynhuit.Services;

/// <summary>从 Assets/Mock 读取本地 JSON 假数据。</summary>
public static class MockDataService
{
    public static PostDto LoadPost(string name = "post_pcbuild")
    {
        using var stream = AssetLoader.Open(new Uri($"avares://Ynhuit/Assets/Mock/{name}.json"));
        return JsonSerializer.Deserialize(stream, MockJsonContext.Default.PostDto)
               ?? throw new InvalidOperationException($"Mock 数据 {name} 解析失败");
    }
}
