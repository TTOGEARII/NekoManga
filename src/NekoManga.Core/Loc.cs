using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace NekoManga.Core;

/// <summary>화면 글의 언어 (한국어·영어·일본어). 소스에 적힌 한국어 글이 곧 번역표의 열쇠</summary>
/// <remarks>
/// 번역표(Lang/en.json·ja.json, 내장)에 열쇠가 있으면 그 번역, 없으면 한국어 그대로. XAML 글은 App의 UiText가 바꿈.
/// 고정 글은 Loc.T("대기"), 값이 낀 글은 Loc.F($"고친 {n}장") (열쇠는 서식 "고친 {0}장", 번역은 자리 순서를 바꿔도 됨).
/// const·표처럼 만들 때 번역할 수 없는 자리는 // loc:key, 화면에 안 나오는 글(로그·개발용)은 // loc:none
/// 글을 견주는 데 쓰면 안 됨 (번역되면 어긋남)
/// </remarks>
public static class Loc
{
    /// <summary>고를 수 있는 언어 (설정 칸의 순서). "ko"가 소스의 언어</summary>
    public static readonly IReadOnlyList<string> Languages = ["ko", "en", "ja"];

    private static volatile string _lang = "ko";
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>?> Tables = new();

    /// <summary>지금 화면 언어 ("ko"|"en"|"ja"). 안 정하면 한국어 (시험·진단 진입점이 그렇게 돎)</summary>
    public static string Lang => _lang;

    /// <summary>언어가 바뀌면 알림 (열린 창이 글을 다시 번역함). 바꾼 스레드에서 불림</summary>
    public static event Action? Changed;

    /// <summary>화면 언어를 바꿈. 모르는 값은 한국어, 같은 언어면 아무것도 안 함</summary>
    /// <param name="code">언어 코드 (ko|en|ja)</param>
    public static void SetLanguage(string? code)
    {
        var lang = Known(code) ?? "ko";
        if (lang == _lang) return;
        _lang = lang;
        // 듣는 쪽 하나가 던져도 나머지는 알림을 받게 함 → 다 알린 뒤 첫 예외를 다시 던짐
        Exception? first = null;
        foreach (var listener in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action)listener)(); }
            catch (Exception ex) { first ??= ex; }
        }
        if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
    }

    /// <summary>설정 값으로 쓸 화면 언어를 정함</summary>
    /// <param name="setting">설정의 언어 칸 (UiLanguage). 비었거나 모르는 값이면 Windows 언어를 따름</param>
    /// <param name="windows">Windows 화면 언어</param>
    /// <returns>"ko"|"en"|"ja". Windows가 한국어·일본어가 아니면 영어 (한국어를 못 읽는 사람이 첫 화면에서 막히지 않게)</returns>
    public static string Resolve(string? setting, CultureInfo windows) =>
        Known(setting) ?? windows.TwoLetterISOLanguageName switch { "ko" => "ko", "ja" => "ja", _ => "en" };

    /// <summary>지원하는 언어 코드면 소문자로, 아니면 null</summary>
    private static string? Known(string? code)
    {
        var c = code?.Trim().ToLowerInvariant();
        return c is "ko" or "en" or "ja" ? c : null;
    }

    /// <summary>언어 이름을 그 언어로 적어 돌려줌 (지금 언어를 못 읽어도 제 언어를 찾게)</summary>
    public static string NativeName(string lang) => lang switch { "en" => "English", "ja" => "日本語", _ => "한국어" };   // loc:none — 언어 이름은 번역 안 함

    /// <summary>고정된 글을 지금 언어로 바꿈</summary>
    /// <param name="ko">한국어 원문 (번역표 열쇠)</param>
    /// <returns>번역. 없으면 원문</returns>
    public static string T(string ko) => Translate(Table(_lang), ko);

    /// <summary>값이 낀 글을 지금 언어로 바꿈 (Loc.F($"고친 {n}장"))</summary>
    /// <param name="text">보간 문자열 (컴파일러가 서식과 값을 따로 넘김)</param>
    /// <returns>값을 끼운 번역. 없으면 원문</returns>
    public static string F(FormattableString text) => Format(Table(_lang), text);

    /// <summary>나중에 T로 번역할 글이라는 표시 (글은 그대로 돌려줌)</summary>
    /// <remarks>정적 초기화는 언어가 정해지기 전에 돌고 다시 안 돎 → 표·정적 목록처럼 보여 줄 때 Loc.T(값)으로 번역해야 하는 자리에 씀</remarks>
    public static string Key(string ko) => ko;

    /// <summary>번역표에서 번역을 찾음</summary>
    /// <param name="table">번역표 (없으면 원문)</param>
    /// <param name="ko">한국어 원문. null이면 null 그대로 (언어마다 다르게 던지지 않게)</param>
    /// <returns>번역. 열쇠가 없거나 번역이 비면 원문</returns>
    public static string Translate(IReadOnlyDictionary<string, string>? table, string ko) =>
        table != null && ko != null && table.TryGetValue(ko, out var t) && t.Length > 0 ? t : ko!;

    /// <summary>서식을 번역해 값을 끼움</summary>
    /// <param name="table">번역표</param>
    /// <param name="text">보간 문자열</param>
    /// <returns>값을 끼운 번역. 번역이 없거나 자리가 안 맞아 못 끼우면 원문 (화면 글 하나 때문에 작업이 죽으면 안 됨)</returns>
    public static string Format(IReadOnlyDictionary<string, string>? table, FormattableString text)
    {
        if (table == null || !table.TryGetValue(text.Format, out var pattern) || pattern.Length == 0) return text.ToString();
        try { return string.Format(CultureInfo.CurrentCulture, pattern, text.GetArguments()); }
        catch (FormatException) { return text.ToString(); }   // 번역의 자리가 원문과 안 맞음 → 원문으로
    }

    /// <summary>그 언어의 번역표를 가져옴 (처음 한 번만 읽음)</summary>
    /// <returns>번역표. 한국어(소스의 언어)·모르는 언어는 null</returns>
    public static IReadOnlyDictionary<string, string>? Table(string lang) => lang == "ko" ? null : Tables.GetOrAdd(lang, Load);

    /// <summary>내장된 번역표 json을 읽음 (없거나 깨졌으면 null)</summary>
    private static IReadOnlyDictionary<string, string>? Load(string lang)
    {
        try
        {
            using var s = typeof(Loc).Assembly.GetManifestResourceStream($"NekoManga.Core.Lang.{lang}.json");
            return s == null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(s);
        }
        catch { return null; }   // 깨진 표로 앱이 죽지 않게 → 그 언어는 한국어로 보임 (시험이 표를 확인함)
    }
}
