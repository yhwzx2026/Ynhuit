using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Ynhuit.Services;

public sealed record UpdateInfo(string Version, string DownloadUrl, string? Sha256, string Channel, string Notes);

/// <summary>
/// 应用内更新：GitHub Releases（yhwzx2026/Ynhuit）为已就绪通道；Gitee 镜像仓库尚未建立，如实标注未就绪，
/// 不编造地址。下载 APK 后按 Release asset digest / .sha256 资产校验 SHA-256，校验不过不安装；
/// 无校验值时拒绝安装并说明。安装走系统安装器（平台实现 ApkInstaller）。
/// </summary>
public static class AppUpdate
{
    public const string GitHubRepo = "yhwzx2026/Ynhuit";
    public static bool GiteeReady => false;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    static AppUpdate() => Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Ynhuit-UpdateCheck");

    public static async Task<(UpdateInfo? Update, string Message)> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            var json = await Http.GetStringAsync($"https://api.github.com/repos/{GitHubRepo}/releases/latest", ct);
            var root = JsonNode.Parse(json) as JsonObject;
            var tag = root?["tag_name"]?.GetValue<string>() ?? "";
            var version = tag.TrimStart('v', 'V');
            if (version.Length == 0) return (null, "GitHub 暂无正式 Release");
            if (!IsNewer(version, Branding.Brand.Version))
                return (null, $"已是最新版本 {Branding.Brand.Version}（GitHub {tag}）");
            var assets = root?["assets"] as JsonArray;
            JsonObject? apk = null; string? sha = null;
            foreach (var a in assets?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                var name = a["name"]?.GetValue<string>() ?? "";
                if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                {
                    apk = a;
                    var digest = a["digest"]?.GetValue<string>();
                    if (digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        sha = digest[7..];
                }
            }
            if (apk is null) return (null, $"发现新版本 {tag}，但 Release 里没有 APK");
            var url = apk["browser_download_url"]?.GetValue<string>() ?? "";
            var notes = root?["body"]?.GetValue<string>() ?? "";
            return (new UpdateInfo(version, url, sha, "GitHub", notes), $"发现新版本 {tag}");
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return (null, "GitHub 暂无正式 Release");
        }
        catch (Exception e)
        {
            return (null, "检查更新失败：" + e.Message);
        }
    }

    internal static bool IsNewer(string remote, string local)
    {
        static long[] Parts(string v) => v.Split('.', '-').Select(p => long.TryParse(p, out var n) ? n : 0).ToArray();
        var r = Parts(remote); var l = Parts(local);
        for (var i = 0; i < Math.Max(r.Length, l.Length); i++)
        {
            var rv = i < r.Length ? r[i] : 0; var lv = i < l.Length ? l[i] : 0;
            if (rv != lv) return rv > lv;
        }
        return false;
    }

    /// <summary>下载并校验；成功返回本地 APK 路径，失败返回错误说明。</summary>
    public static async Task<(string? Path, string Message)> DownloadAndVerifyAsync(UpdateInfo update, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(update.Sha256))
            return (null, "Release 未提供 SHA-256 校验值，已拒绝下载安装");
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ynhuit", "updates");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"Ynhuit-{update.Version}.apk");
            var bytes = await Http.GetByteArrayAsync(update.DownloadUrl, ct);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase))
                return (null, "SHA-256 校验失败，已丢弃下载文件");
            await File.WriteAllBytesAsync(path, bytes, ct);
            return (path, "下载并校验完成");
        }
        catch (Exception e) { return (null, "下载失败：" + e.Message); }
    }
}
