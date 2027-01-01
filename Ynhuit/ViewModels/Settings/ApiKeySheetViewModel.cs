using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ynhuit.Services;
using Ynhuit.Services.Data.Http;

namespace Ynhuit.ViewModels.Settings;

/// <summary>一条 API 密钥（列表只显示掩码；完整密钥只在生成后显示一次，不存本地）。</summary>
public sealed class ApiKeyItem
{
    public required string Id { get; init; }
    public required string Remark { get; init; }
    public required string Masked { get; init; }
}

/// <summary>
/// 账号安全 · API 密钥（官方 Community API）：生成填备注、完整密钥只显示一次可复制、
/// 列表掩码、撤销立即失效。端点 GET/POST/DELETE /v1/user/api-keys（2026-12-19 探活确认，
/// 字段名未公开，解析多名兼容；服务端报错原话显示，不编造成功）。
/// </summary>
public partial class ApiKeySheetViewModel : ViewModelBase
{
    private readonly AppServices _app;
    public ApiKeySheetViewModel(AppServices app)
    {
        _app = app;
        _ = LoadAsync();
    }
    public ApiKeySheetViewModel() : this(new AppServices()) { }

    public ObservableCollection<ApiKeyItem> Keys { get; } = new();
    [ObservableProperty] public partial string Remark { get; set; } = "";
    [ObservableProperty] public partial string NewKey { get; set; } = "";
    [ObservableProperty] public partial string StatusText { get; set; } = "加载中…";
    [ObservableProperty] public partial bool Busy { get; set; }
    public bool HasNewKey => NewKey.Length > 0;
    partial void OnNewKeyChanged(string value) => OnPropertyChanged(nameof(HasNewKey));

    [RelayCommand] private void Cancel() => _app.Sheets.Close();

    [RelayCommand]
    private async Task CopyNewKey()
    {
        if (NewKey.Length == 0) return;
        await _app.CopyAsync(NewKey, "完整密钥已复制，只显示这一次，请妥善保存");
    }

    [RelayCommand]
    private async Task Generate()
    {
        var client = _app.Data.Yunhu;
        if (client is null) { StatusText = "当前不是云湖模式，无法管理 API 密钥"; return; }
        if (Busy) return;
        Busy = true;
        try
        {
            var remark = Remark.Trim();
            var resp = await client.ApiKeyCreateAsync(remark);
            var full = ExtractFullKey(resp);
            if (string.IsNullOrEmpty(full))
            {
                StatusText = "服务端已响应但没找到完整密钥字段，未生成可复制内容";
            }
            else
            {
                NewKey = full;
                Remark = "";
                StatusText = "已生成。完整密钥只显示这一次，关闭后只能看掩码。";
            }
            await LoadAsync();
        }
        catch (Exception ex) { StatusText = ex.Message; }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task Revoke(ApiKeyItem? item)
    {
        var client = _app.Data.Yunhu;
        if (client is null || item is null || Busy) return;
        Busy = true;
        try
        {
            await client.ApiKeyRevokeAsync(item.Id);
            StatusText = $"已撤销「{item.Remark}」，该密钥立即失效";
            await LoadAsync();
        }
        catch (Exception ex) { StatusText = ex.Message; }
        finally { Busy = false; }
    }

    private async Task LoadAsync()
    {
        var client = _app.Data.Yunhu;
        if (client is null) { StatusText = "当前不是云湖模式，无法管理 API 密钥"; return; }
        try
        {
            var resp = await client.ApiKeyListAsync();
            Keys.Clear();
            foreach (var item in ParseList(resp)) Keys.Add(item);
            if (!HasNewKey)
                StatusText = Keys.Count == 0 ? "还没有 API 密钥，填备注生成一个" : $"共 {Keys.Count} 个密钥（列表只显示掩码）";
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    public static System.Collections.Generic.IEnumerable<ApiKeyItem> ParseList(JsonObject resp)
    {
        var arr = resp["data"] as JsonArray
            ?? (resp["data"] as JsonObject)?["keys"] as JsonArray
            ?? (resp["data"] as JsonObject)?["items"] as JsonArray
            ?? (resp["data"] as JsonObject)?["list"] as JsonArray;
        if (arr is null) yield break;
        foreach (var node in arr.OfType<JsonObject>())
        {
            var id = Str(node, "id", "keyId", "key_id");
            if (string.IsNullOrEmpty(id)) continue;
            var remark = Str(node, "name", "remark", "note", "label");
            var masked = Str(node, "maskedKey", "masked", "mask", "keyMask", "keyPrefix", "prefix");
            if (string.IsNullOrEmpty(masked))
            {
                var k = Str(node, "key", "apiKey");
                masked = string.IsNullOrEmpty(k) ? "••••••••" : Mask(k);
            }
            yield return new ApiKeyItem
            {
                Id = id,
                Remark = string.IsNullOrEmpty(remark) ? "未命名密钥" : remark,
                Masked = masked,
            };
        }
    }

    public static string? ExtractFullKey(JsonObject resp)
    {
        if (resp["data"] is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        if (resp["data"] is JsonObject d)
        {
            var k = Str(d, "key", "apiKey", "plainKey", "fullKey", "secret", "token", "value");
            if (!string.IsNullOrEmpty(k)) return k;
        }
        return Str(resp, "key", "apiKey");
    }

    internal static string Mask(string key) =>
        key.Length <= 8 ? "••••" : key[..4] + "••••••••" + key[^4..];

    private static string? Str(JsonObject o, params string[] names)
    {
        foreach (var n in names)
        {
            if (o[n] is JsonValue v)
            {
                if (v.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s)) return s;
                if (v.TryGetValue<long>(out var l)) return l.ToString();
            }
        }
        return null;
    }
}
