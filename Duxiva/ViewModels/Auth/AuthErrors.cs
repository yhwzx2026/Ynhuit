using System;
using System.Text.Json;
using Duxiva.Services.Data;

namespace Duxiva.ViewModels.Auth;

/// <summary>
/// 把服务端 auth 错误（apperr 信封：code + message + details.field，见 internal/auth、internal/user）翻成中文。
/// 返回 (字段, 文案)；字段为 username / email / password / login 或 null。
/// </summary>
public static class AuthErrors
{
    public static (string? Field, string Message) Map(Exception e)
    {
        if (e is not ApiException a) return (null, "网络连接失败，请检查网络后重试");
        string? field = null;
        if (a.Details is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String)
            field = f.GetString();
        var m = a.Message ?? "";
        bool Has(string s) => m.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (a.StatusCode == 429 || a.Code == "rate_limited") return (null, "操作太频繁，请稍后再试");
        if (a.Code == "unavailable" || a.StatusCode == 503) return (null, "服务暂时不可用，请稍后重试");
        if (Has("invalid credentials")) return ("login", "用户名 / 邮箱或密码不正确");
        if (Has("username is already taken")) return ("username", "这个用户名已被占用，换一个试试");
        if (Has("email is already registered")) return ("email", "这个邮箱已注册，可以直接登录");
        if (Has("username must be")) return ("username", "用户名需为 3–20 位字母、数字、_ 或 -");
        if (Has("email must be") || Has("email is not a valid")) return ("email", "请输入有效的邮箱地址");
        if (Has("password must be 8")) return ("password", "密码需为 8–128 个字符");
        if (Has("password must not equal")) return ("password", "密码不能与用户名或邮箱相同");
        if (Has("password is required")) return ("password", "请输入密码");
        if (Has("login must be")) return ("login", "请输入用户名或邮箱");
        if (a.StatusCode == 401) return ("login", "用户名 / 邮箱或密码不正确");
        if (a.StatusCode == 409) return (field, "该信息已被使用");
        // 已经是中文（Mock / 「该功能暂未开放」）就原样显示
        foreach (var ch in m) if (ch >= 0x4E00 && ch <= 0x9FFF) return (field, m);
        return (field, a.StatusCode >= 500 ? "服务器出错了，请稍后重试" : "出了点问题，请稍后重试");
    }
}
