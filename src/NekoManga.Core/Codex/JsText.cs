using System.Globalization;
using System.Text;

namespace NekoManga.Core.Codex;

/// <summary>Carrot(JavaScript)과 글자까지 같게 쓰는 도구 — 숫자 글·JSON.stringify·trim·sanitizePromptLine</summary>
internal static class JsText
{
    /// <summary>입력: 글자 / 반환: JS 공백(\s·trim이 지우는 것)인가 — .NET과 달리 U+0085는 아니고 U+FEFF는 맞음</summary>
    internal static bool IsSpace(char c) => (int)c is 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x20 or 0xA0 or 0x1680
        or (>= 0x2000 and <= 0x200A) or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 or 0xFEFF;

    /// <summary>입력: 글 / 반환: 앞뒤 JS 공백을 뗀 글 (String.prototype.trim)</summary>
    internal static string Trim(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a])) a++;
        while (b > a && IsSpace(s[b - 1])) b--;
        return s[a..b];
    }

    /// <summary>입력: 글 / 반환: JS 공백 덩어리를 빈칸 하나로 줄이고 앞뒤를 뗀 글 (replace(/\s+/g, " ").trim())</summary>
    internal static string Squash(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool gap = false;
        foreach (char c in s)
        {
            if (IsSpace(c)) { gap = true; continue; }
            // 앞에 글자가 있고 공백을 지나왔으면 빈칸 하나
            if (gap && sb.Length > 0) sb.Append(' ');
            gap = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>입력: 수 / 반환: JS Math.round (반은 위로)</summary>
    internal static double Round(double v) => Math.Floor(v + 0.5);

    /// <summary>입력: 글 / 반환: 글자·숫자가 하나라도 있는가 (JS /[\p{L}\p{N}]/u — 서로게이트 짝도 한 글자로 봄)</summary>
    internal static bool HasLetterOrNumber(string s) => s.EnumerateRunes().Any(r => Rune.IsLetter(r) || Rune.IsNumber(r));

    /// <summary>입력: 글·최대 길이 / 반환: 넘으면 앞 (최대 − 3)자 + "..." (Carrot 줄임 규칙)</summary>
    internal static string Cut(string text, int max) => text.Length <= max ? text : text[..Math.Max(0, max - 3)] + "...";

    /// <summary>입력: 글·최대 길이 / 반환: 한 줄로 다듬어 길면 줄인 글 (Carrot sanitizePromptLine)</summary>
    internal static string Sanitize(string? value, int max = 240) => Cut(Squash(value ?? ""), max);

    /// <summary>입력: 글 / 반환: JSON.stringify(글) — 따옴표·역슬래시·제어 문자·외톨이 서로게이트만 escape</summary>
    internal static string Stringify(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    // 짝 맞는 서로게이트는 그대로, 제어 문자·외톨이 서로게이트는 \uXXXX (소문자)
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) sb.Append(c).Append(s[++i]);
                    else if (c < ' ' || char.IsSurrogate(c)) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>입력: 수 / 반환: JS Number의 글 꼴 — 가장 짧게 되돌아오는 숫자, 10^21 이상·10^-7 아래는 지수 꼴</summary>
    internal static string Number(double v)
    {
        if (double.IsNaN(v)) return "NaN";
        if (double.IsInfinity(v)) return v > 0 ? "Infinity" : "-Infinity";
        if (v == 0) return "0";
        string r = Math.Abs(v).ToString("R", CultureInfo.InvariantCulture);
        int e = 0, ei = r.IndexOf('E');
        if (ei >= 0)
        {
            e = int.Parse(r[(ei + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            r = r[..ei];
        }
        int dot = r.IndexOf('.');
        string whole = dot < 0 ? r : r[..dot], all = dot < 0 ? r : whole + r[(dot + 1)..];
        string lead = all.TrimStart('0');
        int n = whole.Length - (all.Length - lead.Length) + e;   // 값 = 0.d × 10^n
        string d = lead.TrimEnd('0');
        int k = d.Length;
        string body = k <= n && n <= 21 ? d + new string('0', n - k)
            : 0 < n && n <= 21 ? d[..n] + "." + d[n..]
            : -6 < n && n <= 0 ? "0." + new string('0', -n) + d
            : (k == 1 ? d : d[..1] + "." + d[1..]) + (n - 1 >= 0 ? "e+" : "e-") + Math.Abs(n - 1).ToString(CultureInfo.InvariantCulture);
        return v < 0 ? "-" + body : body;
    }
}
