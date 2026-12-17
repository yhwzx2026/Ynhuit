using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Platform;

namespace Ynhuit.Services;

/// <summary>
/// 中国行政区划（省/市/区三级）离线数据，编辑资料所在地选择器用。
/// 数据文件 Assets/china_regions.json 派生自 province-city-china 8.5.8（MIT，
/// https://github.com/uiwjs/province-city-china，已加致谢页），GB/T 2260 编码；
/// 直辖市/特别行政区按 Murexide ChinaRegionData 的同款归一化成三列
/// （如 北京市 / 北京城区 / 东城区，locationCode=110101），保存格式与参考客户端一致。
/// </summary>
public static class ChinaRegions
{
    public sealed record Item(string Code, string Name);
    public sealed record City(string Code, string Name, List<Item> Districts);
    public sealed record Province(string Code, string Name, List<City> Cities);

    private static readonly HashSet<string> DirectPrefixes = new() { "11", "12", "31", "50", "81", "82" };
    private static List<Province>? _cache;

    public static List<Province> Load()
    {
        if (_cache is not null) return _cache;
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://Ynhuit/Assets/china_regions.json"));
            var root = JsonNode.Parse(stream) as JsonArray;
            _cache = root?.OfType<JsonObject>().Select(ToProvince).Where(p => p.Cities.Count > 0).ToList()
                     ?? new List<Province>();
        }
        catch { _cache = new List<Province>(); }
        return _cache;
    }

    /// <summary>按 locationCode（优先）或省/市/区名定位三级下标；定位不到返回 (-1,-1,-1)。</summary>
    public static (int Province, int City, int District) Resolve(
        string? provinceName, string? cityName, string? districtName, string? locationCode)
    {
        var regions = Load();
        if (regions.Count == 0) return (-1, -1, -1);
        if (!string.IsNullOrWhiteSpace(locationCode))
        {
            for (var pi = 0; pi < regions.Count; pi++)
                for (var ci = 0; ci < regions[pi].Cities.Count; ci++)
                {
                    var di = regions[pi].Cities[ci].Districts.FindIndex(d => d.Code == locationCode);
                    if (di >= 0) return (pi, ci, di);
                }
        }
        var p = regions.FindIndex(x => x.Name == provinceName);
        if (p < 0) return (-1, -1, -1);
        var c = regions[p].Cities.FindIndex(x => x.Name == cityName);
        if (c < 0) c = 0;
        var d = regions[p].Cities[c].Districts.FindIndex(x => x.Name == districtName);
        return (p, c, Math.Max(d, 0));
    }

    private static string Code(JsonObject o) => o["c"]?.GetValue<string>() ?? "";
    private static string Name(JsonObject o) => o["n"]?.GetValue<string>() ?? "";
    private static List<JsonObject> Children(JsonObject o) =>
        o["d"] is JsonArray arr ? arr.OfType<JsonObject>().ToList() : new List<JsonObject>();

    private static Province ToProvince(JsonObject o)
    {
        var code = Code(o);
        var name = Name(o);
        var prefix = code.Length >= 2 ? code[..2] : code;
        var children = Children(o);
        List<City> cities;
        if (DirectPrefixes.Contains(prefix))
        {
            cities = children.Count == 0
                ? new List<City> { new(code, name, new List<Item> { new(code, name) }) }
                : children
                    .GroupBy(ch => Code(ch).Length >= 4 ? Code(ch).Substring(2, 2) : "01")
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => new City(
                        prefix + g.Key + "00",
                        DirectCityName(prefix, g.Key),
                        g.Where(ch => Name(ch) != "市辖区").Select(ch => new Item(Code(ch), Name(ch))).ToList()))
                    .Where(c => c.Districts.Count > 0)
                    .ToList();
        }
        else if (children.Count == 0)
        {
            cities = new List<City> { new(code, name, new List<Item> { new(code, name) }) };
        }
        else
        {
            cities = children.Select(city =>
            {
                var districts = Children(city)
                    .Where(ch => Name(ch) != "市辖区")
                    .Select(ch => new Item(Code(ch), Name(ch)))
                    .ToList();
                if (districts.Count == 0) districts.Add(new Item(Code(city), CleanName(Name(city))));
                return new City(Code(city), CleanName(Name(city)), districts);
            }).ToList();
        }
        return new Province(code, name, cities);
    }

    private static string DirectCityName(string prefix, string cityPart) => prefix switch
    {
        "11" => "北京城区",
        "12" => "天津城区",
        "31" => "上海城区",
        "50" => cityPart == "01" ? "重庆城区" : "重庆郊县",
        "81" => "香港特别行政区",
        "82" => "澳门特别行政区",
        _ => "城区",
    };

    private static string CleanName(string name)
    {
        var i = name.LastIndexOf('-');
        return i >= 0 && i + 1 < name.Length ? name[(i + 1)..] : name;
    }
}
