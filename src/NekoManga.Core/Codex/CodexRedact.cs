using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Codex;

/// <summary>Codex 로그·오류 글 가리기 (Carrot 두 단계: diagnosticText → errorReportRedaction)</summary>
/// <remarks>JS의 \b는 ASCII만 글자로 봄 → (?&lt;![A-Za-z0-9_])·(?![A-Za-z0-9_])로 옮김 (한글 바로 뒤의 토큰도 가리게)</remarks>
public static class CodexRedact
{
    private const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string LegacyOmitted = "[Legacy model-response diagnostic omitted: contained raw user content.]";
    private static readonly Regex Legacy = new(@"(?<![A-Za-z0-9_])preview=", I);
    private static readonly Regex Placeholder = new("<redacted(?:-token)?>|<user-content>", I);

    /// <summary>1단계: HTTP 머리글·인코딩된 미디어</summary>
    private static readonly (Regex Re, string With)[] Stage1 =
    [
        (new(@"headers=\{[^\r\n]*", I), "headers=<redacted>"),
        (new(@"(?:set-cookie|cookie|authorization)\s*:[^\r\n]*", I), "<redacted-header>"),
        (new(@"data:(?:image|audio)/[^\s""'<>]+", I), "<redacted-media>"),
        (new(@"[A-Za-z0-9+/=]{512,}"), "<redacted-encoded-data>"),
    ];

    /// <summary>2단계의 경로 규칙 (차례대로)</summary>
    private static readonly (Regex Re, string With)[] Paths =
    [
        (new(@"(?<![a-z])(?:file:///)?[a-z]:[\\/]+users[\\/]+[^\\/\s""'<>]+", I), "<home>"),
        (new(@"(?<![a-z])[a-z]%3a(?:%5c|%2f)+(?:users)(?:%5c|%2f)+[^%/?&#\s]+", I), "<home>"),
        (new(@"(?<![a-z0-9+.-])(?:file://)?/(?:users|home|volumes|private|var|tmp)(?:/[^\r\n""'<>]*)?", I), "<local-path>"),
        (new(@"(?:file%3a(?:%2f){2,3})?%2f(?:users|home)%2f[^%/?&#\s]+", I), "<home>"),
        (new(@"(?<![a-z0-9])(?:file%3a(?:%2f){2})?%2f(?:users|home|volumes|private|var|tmp)(?:(?:%2f|%5c)[^&#\s""']*)?", I), "<local-path>"),
        (new(@"""(?:file:///)?[a-z]:[\\/]+(?:\\.|[^""\\])*""", I), "\"<local-path>\""),
        (new(@"(?<![a-z])(?:file:///)?[a-z]:[\\/]+[^\s""'<>]+", I), "<local-path>"),
        (new(@"(?<![a-z])[a-z]%3a(?:%5c|%2f)+[^&#\s""']+", I), "<local-path>"),
    ];

    private static readonly Regex JsonKeys = new(
        @"(""(?:apiKey|tavilyApiKey|authorization|proxyAuthorization|accessToken|refreshToken|token|secret|password|cookie|setCookie|customHeadersJson|extraBodyJson|vertexServiceAccountPath|promptOverrideText|promptOverrideTextPreview|sourceText|translatedText|ocrText|outputPreview|repairedOutputPreview|story|glossary|characters|imagePath|sourcePath|outputPath|outputDir|workName|chapterName|pageName|fileName|page)""\s*:\s*)(""(?:\\.|[^""\\])*""|[^,\s}\]]+)", I);
    private static readonly Regex KeyValue = new(
        @"(?<![A-Za-z0-9_])(authorization|proxy-authorization|x-api-key|api[_-]?key|access[_-]?token|refresh[_-]?token|password|secret|cookie)(?![A-Za-z0-9_])(\s*[:=]\s*)(?!<redacted>)(?:(?:bearer|basic)\s+)?[^\s,;]+", I);
    private static readonly Regex Query = new(
        @"([?&](?:api[_-]?key|access[_-]?token|refresh[_-]?token|token|key|secret|password)=)(?!%3credacted%3e|<redacted>)[^&#\s]+", I);
    private static readonly Regex Bearer = new(@"(?<![A-Za-z0-9_])(Bearer\s+)(?!<redacted>)[A-Za-z0-9._~+/=-]{8,}", I);
    private static readonly Regex Tokens = new(
        @"(?<![A-Za-z0-9_])(?:sk-(?:proj-)?[A-Za-z0-9_-]{8,}|gh[pousr]_[A-Za-z0-9_]{12,}|github_pat_[A-Za-z0-9_]{12,}|hf_[A-Za-z0-9]{12,}|AIza[A-Za-z0-9_-]{20,}|eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,})(?![A-Za-z0-9_])");

    /// <summary>두 단계를 다 걸고 자름 (stderr 끝·실패 글)</summary>
    /// <param name="text">원래 글</param>
    /// <param name="max">최대 글자 수</param>
    /// <returns>가린 글</returns>
    public static string Diagnostic(string? text, int max = 8000)
    {
        if (string.IsNullOrEmpty(text)) return "";
        foreach (var (re, with) in Stage1) text = re.Replace(text, with);
        var r = Redact(text);
        return r.Length > max ? r[..max] : r;
    }

    /// <summary>2단계: 옛 미리보기 글·앱 경로·로컬 경로·JSON 비밀 칸·키=값·주소의 비밀·토큰</summary>
    /// <param name="text">원래 글</param>
    /// <returns>가린 글</returns>
    public static string Redact(string text)
    {
        // 옛 미리보기 글이 든 진단은 사용자 글을 담아 통째로(또는 그 칸만) 뺌
        if (Legacy.IsMatch(text)) return RedactLegacy(text);
        foreach (var (re, with) in AppPaths()) text = re.Replace(text, with);
        foreach (var (re, with) in Paths) text = re.Replace(text, with);
        text = JsonKeys.Replace(text, m => Placeholder.IsMatch(m.Groups[2].Value) ? m.Value : m.Groups[1].Value + "\"<redacted>\"");
        text = KeyValue.Replace(text, "$1$2<redacted>");
        text = Query.Replace(text, "$1<redacted>");
        text = Bearer.Replace(text, "$1<redacted>");
        return Tokens.Replace(text, "<redacted-token>");
    }

    /// <summary>JSON이면 preview= 든 글 칸만 바꾸고, 아니면 통째로 뺌</summary>
    private static string RedactLegacy(string text)
    {
        int start = text.IndexOf('{');
        if (start < 0) return LegacyOmitted;
        try
        {
            var node = JsonNode.Parse(text[start..]);
            int count = 0;
            JsonNode? Walk(JsonNode? n)
            {
                switch (n)
                {
                    case JsonObject o:
                        foreach (var k in o.Select(p => p.Key).ToList()) o[k] = Walk(o[k]?.DeepClone());
                        return o;
                    case JsonArray a:
                        for (int i = 0; i < a.Count; i++) a[i] = Walk(a[i]?.DeepClone());
                        return a;
                    case JsonValue v when v.TryGetValue(out string? s) && Legacy.IsMatch(s):
                        count++;
                        return JsonValue.Create(LegacyOmitted);
                    default:
                        return n;
                }
            }
            node = Walk(node);
            if (count == 0) return LegacyOmitted;
            return Redact(text[..start]) + node!.ToJsonString();
        }
        catch (JsonException) { return LegacyOmitted; }
    }

    /// <summary>NekoManga 자리(데이터 폴더·홈)를 이름표로 — 네 꼴(그대로·역슬래시 두 개·슬래시·URL 인코딩), 긴 것부터</summary>
    private static IEnumerable<(Regex Re, string With)> AppPaths()
    {
        var places = new List<(string Path, string With)>();
        if (AppSettings.DataDir is { Length: > 3 } data) places.Add((data, "<data-root>"));
        if (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 3 } home) places.Add((home, "<home>"));
        return places
            .SelectMany(p => new[] { p.Path, p.Path.Replace("\\", "\\\\"), p.Path.Replace('\\', '/'), Uri.EscapeDataString(p.Path) }.Distinct().Select(f => (Form: f, p.With)))
            .OrderByDescending(f => f.Form.Length)
            .Select(f => (new Regex(Regex.Escape(f.Form), I), f.With));
    }
}
