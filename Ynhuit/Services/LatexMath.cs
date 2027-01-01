using System;
using System.Text;

namespace Ynhuit.Services;

/// <summary>
/// 公式预处理（2026-12-17）：渲染走 CSharpMath.Avalonia（MIT，原生 Skia 排版，无 WebView/JS；
/// KaTeX 是 JS+字体离线包，行内基线与多公式实例都不合 Avalonia，故评估后选 CSharpMath，
/// 分数/根号/上下标/希腊字母/求和积分/矩阵它都支持）。CSharpMath 不认 mhchem，
/// \ce{...} 在这里转成它认的 LaTeX 子集（元素直立体、下标数字、电荷上标、箭头）。
/// </summary>
public static class LatexMath
{
    /// <summary>把公式里的 \ce{...}（mhchem 化学式）展开成普通 LaTeX；没有 \ce 时原样返回。</summary>
    public static string Preprocess(string latex)
    {
        if (string.IsNullOrEmpty(latex) || !latex.Contains("\\ce", StringComparison.Ordinal)) return latex;
        var sb = new StringBuilder();
        var i = 0;
        while (i < latex.Length)
        {
            if (latex.AsSpan(i).StartsWith("\\ce{", StringComparison.Ordinal))
            {
                var depth = 0;
                var j = i + 3; // 指向 {
                for (; j < latex.Length; j++)
                {
                    if (latex[j] == '{') depth++;
                    else if (latex[j] == '}' && --depth == 0) break;
                }
                if (j < latex.Length)
                {
                    sb.Append(ConvertCe(latex[(i + 4)..j]));
                    i = j + 1;
                    continue;
                }
            }
            sb.Append(latex[i]);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>mhchem 子集 → LaTeX：H2SO4 → \mathrm{H}_{2}\mathrm{SO}_{4}；
    /// 2H2 + O2 -> 2H2O、Ca^2+、SO4^2-、(aq) 状态、<-> / <=> 箭头。</summary>
    public static string ConvertCe(string ce)
    {
        var s = ce.Replace("<->", " \\rightleftharpoons ")
                  .Replace("<=>", " \\rightleftharpoons ")
                  .Replace("->", " \\rightarrow ")
                  .Replace("<-", " \\leftarrow ");
        var sb = new StringBuilder();
        var i = 0;
        var prevAtom = false; // 前一个记号是元素/右括号：紧跟的数字是下标
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsLetter(c))
            {
                var j = i;
                while (j < s.Length && char.IsLetter(s[j])) j++;
                sb.Append("\\mathrm{").Append(s[i..j]).Append('}');
                i = j;
                prevAtom = true;
            }
            else if (char.IsDigit(c))
            {
                var j = i;
                while (j < s.Length && char.IsDigit(s[j])) j++;
                if (prevAtom) sb.Append("_{").Append(s[i..j]).Append('}');
                else sb.Append(s[i..j]);
                i = j;
                prevAtom = false;
            }
            else if (c == '^')
            {
                // 电荷：^2+ / ^+ / ^- / ^{2-}
                var j = i + 1;
                if (j < s.Length && s[j] == '{')
                {
                    var close = s.IndexOf('}', j);
                    if (close > j) { sb.Append("^{").Append(s[(j + 1)..close]).Append('}'); i = close + 1; prevAtom = false; continue; }
                }
                var charge = new StringBuilder();
                while (j < s.Length && (char.IsDigit(s[j]) || s[j] is '+' or '-')) charge.Append(s[j++]);
                if (charge.Length > 0) sb.Append("^{").Append(charge).Append('}');
                i = j;
                prevAtom = false;
            }
            else if (c == '(')
            {
                // 状态 (aq)/(s)/(l)/(g) 直立小字；其余括号原样（后面数字下标）
                var close = s.IndexOf(')', i);
                var inside = close > i ? s[(i + 1)..close] : "";
                if (inside is "aq" or "s" or "l" or "g")
                {
                    sb.Append("\\mathrm{(").Append(inside).Append(")}");
                    i = close + 1;
                    prevAtom = false;
                }
                else { sb.Append(c); i++; prevAtom = false; }
            }
            else if (c == ')') { sb.Append(c); i++; prevAtom = true; }
            else if (c == '\\')
            {
                // 已有 LaTeX 命令原样透传（\rightarrow 等上面替换出来的）
                var j = i + 1;
                while (j < s.Length && char.IsLetter(s[j])) j++;
                sb.Append(s[i..j]);
                i = j;
                prevAtom = false;
            }
            else { sb.Append(c); i++; if (!char.IsWhiteSpace(c)) prevAtom = false; }
        }
        return sb.ToString();
    }
}
