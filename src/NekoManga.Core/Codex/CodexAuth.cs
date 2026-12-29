using System.Text.Json;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Codex;

/// <summary>Codex 로그인 만료 알아보기 (Carrot codexAuthentication 정규식)</summary>
public static class CodexAuth
{
    private static readonly Regex Expired = new(
        "refresh token (?:was revoked|has already been used|has expired)|access token could not be refreshed|refresh_token_(?:revoked|reused|expired)|authentication token (?:is|has) expired",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>오류 글이 로그인 만료·취소인지</summary>
    /// <param name="text">Codex가 준 오류 글</param>
    /// <returns>만료·취소면 true</returns>
    public static bool IsExpired(string? text) => !string.IsNullOrEmpty(text) && Expired.IsMatch(text);

    /// <summary>만료·취소 안내 (Carrot 글을 NekoManga 메뉴 경로로)</summary>
    public static string ExpiredMessage => Loc.T("Codex 로그인이 만료됐거나 취소됐다냥. ⚙ 설정 → ✨ 추가 기능 → ChatGPT 계정에서 다시 로그인해 줘냥.");

    /// <summary>Carrot이 아는 추론 강도 (나머지는 뺌)</summary>
    private static readonly string[] KnownEfforts = ["none", "low", "medium", "high", "xhigh", "max", "ultra"];

    /// <summary>로그인 주소 확인 — https이고 호스트가 openai.com·chatgpt.com이거나 그 아래 (Carrot과 같음)</summary>
    /// <param name="url">Codex가 준 authUrl</param>
    /// <returns>맞으면 null, 아니면 보여 줄 글</returns>
    public static string? CheckLoginUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return Loc.T("Codex가 준 로그인 주소가 올바르지 않다냥.");
        var host = u.Host.ToLowerInvariant();
        bool known = host is "openai.com" or "chatgpt.com" || host.EndsWith(".openai.com", StringComparison.Ordinal) || host.EndsWith(".chatgpt.com", StringComparison.Ordinal);
        return u.Scheme == Uri.UriSchemeHttps && known ? null : Loc.T("Codex가 허용되지 않은 로그인 주소를 줬다냥.");
    }

    /// <summary>model/list 항목 정리 (Carrot normalizeModels) — 숨김 뺌·아는 강도만·기본 강도는 남았으면 그것 아니면 첫 것·강도가 없으면 뺌</summary>
    /// <param name="items">model/list의 data 항목들</param>
    /// <returns>고를 수 있는 모델 (500개까지)</returns>
    public static IReadOnlyList<CodexModel> NormalizeModels(IEnumerable<JsonElement> items)
    {
        var list = new List<CodexModel>();
        foreach (var m in items)
        {
            if (m.ValueKind != JsonValueKind.Object || Str(m, "id") is not { } id) continue;
            if (m.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
            var efforts = new List<string>();
            if (m.TryGetProperty("supportedReasoningEfforts", out var se) && se.ValueKind == JsonValueKind.Array)
                foreach (var e in se.EnumerateArray())
                    if (Str(e, "reasoningEffort") is { } v && KnownEfforts.Contains(v) && !efforts.Contains(v)) efforts.Add(v);
            if (efforts.Count == 0) continue;
            var def = Str(m, "defaultReasoningEffort") ?? "medium";
            bool isDefault = m.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True;
            list.Add(new CodexModel(id, Str(m, "displayName") ?? id, efforts, efforts.Contains(def) ? def : efforts[0], isDefault));
            if (list.Count >= 500) break;
        }
        return list;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
