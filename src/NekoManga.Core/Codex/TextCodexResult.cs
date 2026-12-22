using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Codex;

/// <summary>Codex가 읽고 번역한 제목·그림 속 글 하나 (Carrot normalizeRegionSingleItem → normalizeOverlayItemBboxes를 거친 항목)</summary>
/// <param name="Source">읽은 원문 (없으면 빈 글)</param>
/// <param name="Translation">번역</param>
/// <param name="Direction">"horizontal" | "vertical"</param>
/// <param name="Confidence">0~1 (없으면 null)</param>
/// <param name="CropBox">조각 안 자리 (0~1000)</param>
/// <param name="FontSize">조각 픽셀 글자 크기 (없으면 null)</param>
/// <param name="TextRole">"ordinary" | "sound" | "nontext"</param>
public sealed record TextCodexItem(string Source, string Translation, string Direction, double? Confidence, SfxBox CropBox, int? FontSize, string TextRole);

/// <summary>영역 번역 답 하나를 읽은 결과 — 항목·글 없음·문제 가운데 하나</summary>
/// <param name="Item">읽은 항목 (글 없음·문제면 null)</param>
/// <param name="NoText">답이 {"item":null}</param>
/// <param name="Problem">못 쓰는 까닭 — Carrot이 던진 글은 원문 그대로, 더한 검사는 화면 글</param>
public sealed record TextCodexAnswer(TextCodexItem? Item, bool NoText, string? Problem);

/// <summary>제목·그림 속 글 Codex 답 읽기 — Carrot 영역 번역 답 길 원문 그대로 (overlay-json-recovery parseRegionSingleItem·overlay-items normalizeRegionSingleItem·overlay-values·overlayItemReferences normalizeOverlayItemBboxes, 2a1a92ae) + 번역 검사</summary>
/// <remarks>JS와 갈리는 자리: .NET이 못 푸는 글(외톨이 서로게이트)·64단 넘는 깊이는 못 읽은 답으로 봄</remarks>
public static partial class TextCodexResult
{
    private const int MaxTranslation = 300;
    private const string JsonMissing = "Region response contract violation: JSON object missing.";   // loc:none
    private const string ContractViolation = "Region response contract violation: expected { \"item\": {...} } or { \"item\": null }.";   // loc:none
    private const string Incomplete = "Region response contract violation: item object is incomplete.";   // loc:none
    private static readonly string[] TranslatedKeys = ["ko", "target", "translatedText", "korean", "translation", "translated", "text_ko"];
    private static readonly string[] SourceKeys = ["jp", "source", "sourceText", "japanese", "ocr", "text_jp"];
    private static readonly (string Role, string[] Aliases)[] RoleAliases =
    [
        ("sound", ["sound", "sfx", "soundeffect", "effect", "reaction", "onomatopoeia"]),
        ("ordinary", ["ordinary", "speech", "dialogue", "dialog", "bubble", "caption", "narration", "label", "sign", "note", "title"]),
        ("nontext", ["nontext", "nottext", "reject", "decoration", "texture", "ornament"]),
    ];

    /// <summary>입력: Codex 최종 답 글·보낸 그림 묶음·번역 언어 / 반환: 읽은 항목·글 없음·문제 가운데 하나</summary>
    public static TextCodexAnswer Read(string answer, TextCodexImageSet images, string targetLang)
    {
        // 꼴이 틀리면 Carrot이 던진 글 그대로 문제로
        if (ParseRegion(answer, out var record) is { } violation) return new(null, false, violation);
        // {"item":null}이면 글 없음
        if (record is not { } item) return new(null, true, null);
        if (Normalize(item, images) is not { } read) return new(null, false, Incomplete);
        return Check(read, targetLang) is { } problem ? new(null, false, problem) : new(read, false, null);
    }

    /// <summary>입력: 다듬은 항목·번역 언어 / 반환: 더한 검사에 걸린 까닭 (없으면 null)</summary>
    private static string? Check(TextCodexItem item, string targetLang)
    {
        var t = item.Translation;
        // 글자·숫자가 없거나 300자 넘는 번역
        if (!JsText.HasLetterOrNumber(t) || t.Length > MaxTranslation) return Loc.T("번역이 비었거나 300자를 넘는다냥.");
        // 일본어·중국어 번역이면 가나·한자를 안 봄
        if (LangCode.IsJapanese(targetLang) || LangCode.IsChinese(targetLang)) return null;
        // 가나+한자가 글자의 30%를 넘을 때만 막음 — 로고에 남은 한자 장식 조금은 받음 (범위는 효과음 검사와 같음)
        int letters = 0, kanaHan = 0;
        foreach (var r in t.EnumerateRunes())
        {
            if (!Rune.IsLetter(r)) continue;
            letters++;
            if (r.Value is (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x9FFF)) kanaHan++;
        }
        return kanaHan * 10 > letters * 3 ? Loc.T("번역에 가나·한자가 너무 많이 남았다냥.") : null;
    }

    /// <summary>입력: 답 글 / 반환: 꼴이 틀린 까닭(맞으면 null) · item 객체(null이면 글 없음) — Carrot parseRegionSingleItem</summary>
    /// <remarks>특수 토큰 떼기 → JSON 덩어리 찾기 → 그대로·끝 쉼표 뺀 것·깨진 JSON 고친 것 순으로 읽어 {"item": 객체|null} 꼴인 첫 것</remarks>
    private static string? ParseRegion(string raw, out JsonElement? item)
    {
        item = null;
        if (Candidate(SpecialToken().Replace(raw, "")) is not { } candidate) return JsonMissing;
        foreach (var attempt in new[] { candidate, TrailingComma().Replace(candidate, "$1"), RepairBrokenJson(candidate) })
        {
            try
            {
                using var doc = JsonDocument.Parse(attempt);
                if (ItemOf(doc.RootElement) is not { } found) continue;
                Touch(found);
                item = found.ValueKind == JsonValueKind.Null ? null : found.Clone();
                return null;
            }
            // JSON이 아니거나 .NET이 못 푸는 글이면 다음 고침으로
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException) { }
        }
        return ContractViolation;
    }

    /// <summary>입력: 읽은 JSON / 반환: 열쇠가 item 하나뿐이고 그 값이 객체·null이면 그 값, 아니면 null — Carrot validateRegionSingleItemPayload (같은 열쇠는 뒤의 것)</summary>
    private static JsonElement? ItemOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        var names = root.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).ToList();
        if (names is not ["item"]) return null;
        var item = root.GetProperty("item");
        return item.ValueKind is JsonValueKind.Object or JsonValueKind.Null ? item : null;
    }

    /// <summary>입력: 값 / 기능: 든 글을 모두 풀어 봄 — .NET이 못 푸는 글이면 여기서 던짐</summary>
    private static void Touch(JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String:
                _ = v.GetString();
                break;
            case JsonValueKind.Array:
                foreach (var e in v.EnumerateArray()) Touch(e);
                break;
            case JsonValueKind.Object:
                foreach (var p in v.EnumerateObject())
                {
                    _ = p.Name;
                    Touch(p.Value);
                }
                break;
        }
    }

    /// <summary>입력: 답 글 / 반환: JSON 덩어리 (그대로·코드 울타리 안·첫 { ~ 끝 }·첫 [ ~ 끝 ], 못 찾으면 null) — Carrot extractJsonCandidate</summary>
    private static string? Candidate(string text)
    {
        var t = JsText.Trim(text);
        if (t.StartsWith('{') || t.StartsWith('[')) return t;
        var fence = Fence().Match(t);
        if (fence.Success && fence.Groups[1].Value.Length > 0) return JsText.Trim(fence.Groups[1].Value);
        var obj = Delimited(t, '{', '}');
        if (obj.Length > 0) return obj;
        var arr = Delimited(t, '[', ']');
        return arr.Length > 0 ? arr : null;
    }

    private static string Delimited(string text, char open, char close)
    {
        int first = text.IndexOf(open), last = text.LastIndexOf(close);
        return first != -1 && last > first ? text[first..(last + 1)] : "";
    }

    /// <summary>입력: JSON 덩어리 / 반환: 울타리·따옴표 없는 열쇠·작은따옴표·따옴표 없는 글 값·끝 쉼표를 고친 글 — Carrot repairBrokenJson</summary>
    private static string RepairBrokenJson(string candidate)
    {
        var r = JsText.Trim(FenceMark().Replace(JsText.Trim(candidate), "").Replace("```", "", StringComparison.Ordinal));
        r = KnownKey().Replace(r, m => "\"" + RepairedKey(m.Groups[1].Value) + "\":");
        r = BareKey().Replace(r, "$1\"$2\":");
        r = SingleQuoted().Replace(r, ": \"$1\"");
        r = BareId().Replace(r, "$1\"$2\"$3");
        r = BareText().Replace(r, QuoteText);
        // 좌표·ko 고침은 Carrot 줄 그대로 둠 (알려진 열쇠 고침이 이미 덮음)
        r = CoordQuote().Replace(r, "\"$1\":");
        r = BareCoord().Replace(r, "$1\"$2\":");
        r = KoColon().Replace(r, "\"ko\":");
        return TrailingComma().Replace(r, "$1");
    }

    /// <summary>Carrot normalizeRepairedJsonKey — 소문자로, 별칭은 본디 꼴로</summary>
    private static string RepairedKey(string key)
    {
        var lower = key.ToLowerInvariant();
        return lower switch
        {
            "fontsize" => "fontSize",
            "textrole" or "text_role" => "textRole",
            "fontrole" or "font_role" => "fontRole",
            "fontroleconfidence" or "font_role_confidence" => "fontRoleConfidence",
            "visualclusterid" or "visual_cluster_id" => "visualClusterId",
            "sourcetext" => "sourceText",
            "translatedtext" => "translatedText",
            _ => lower,
        };
    }

    /// <summary>Carrot repairUnquotedTextValues의 바꾸기 — 따옴표 없는 글 값을 큰따옴표로 감쌈</summary>
    private static string QuoteText(Match m)
    {
        string prefix = m.Groups[1].Value, trimmed = JsText.Trim(m.Groups[2].Value);
        // 비었거나 이미 큰따옴표로 시작하면 공백만 뗌
        if (trimmed.Length == 0 || trimmed.StartsWith('"')) return prefix + trimmed;
        return prefix + "\"" + QuoteEdge().Replace(trimmed, "") + "\"";
    }

    /// <summary>입력: item 객체·보낸 그림 묶음 / 반환: 다듬은 항목 (번역·자리가 없거나 자리표뿐이면 null) — Carrot normalizeRegionSingleItem → normalizeItem → normalizeOverlayItemBboxes</summary>
    private static TextCodexItem? Normalize(JsonElement o, TextCodexImageSet images)
    {
        string ko = TextField(FirstText(o, TranslatedKeys)), jp = TextField(FirstText(o, SourceKeys));
        if (ko.Length == 0 || Box(o) is not (var x, var y, var w, var h)) return null;
        // 번역이 자리표이고 원문도 없거나 자리표면 빈 항목
        if (IsPlaceholder(ko) && (jp.Length == 0 || IsPlaceholder(jp))) return null;
        // Codex 좌표는 보낸 그림 픽셀 → 조각 0~1000 (pixelsToBbox), 글자 크기는 줄여 보낸 배율만큼 키움
        double pw = Math.Max(1, images.SentW), ph = Math.Max(1, images.SentH);
        double scale = Math.Max(images.Crop.Width / pw, images.Crop.Height / ph);
        int? fontSize = FontSize(o) is { } size ? (int)Math.Max(1, JsText.Round(size * scale)) : null;
        var box = new SfxBox(x / pw * 1000, y / ph * 1000, w / pw * 1000, h / ph * 1000).Clamped();
        return new TextCodexItem(jp, ko, Direction(o), Confidence(o), box, fontSize, TextRole(o));
    }

    /// <summary>Carrot findFirstText — 열쇠 차례로 공백뿐이 아닌 글이 든 첫 값 (글이 아니면 건너뜀)</summary>
    private static string FirstText(JsonElement o, string[] keys)
    {
        foreach (var key in keys)
            if (o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && JsText.Trim(v.GetString()!).Length > 0) return v.GetString()!;
        return "";
    }

    /// <summary>Carrot normalizeTextField — 역슬래시 n 두 글자를 줄바꿈으로 바꾸고 앞뒤 공백을 뗌</summary>
    private static string TextField(string s) => JsText.Trim(s.Replace("\\n", "\n", StringComparison.Ordinal));

    /// <summary>Carrot isPlaceholderOnly — 공백을 뺀 글이 [?]·？·?</summary>
    private static bool IsPlaceholder(string s) => new string(s.Where(c => !JsText.IsSpace(c)).ToArray()) is "[?]" or "？" or "?";

    /// <summary>입력: 항목 / 반환: 모서리 넷으로 지은 보낸 그림 픽셀 자리 (반올림, x·y ≥ 0·폭·높이 ≥ 1, 하나라도 수가 아니면 null) — Carrot normalizeBBox</summary>
    private static (double X, double Y, double W, double H)? Box(JsonElement o)
    {
        if (ToNumber(Get(o, "x1")) is not { } x1 || ToNumber(Get(o, "y1")) is not { } y1 || ToNumber(Get(o, "x2")) is not { } x2 || ToNumber(Get(o, "y2")) is not { } y2) return null;
        double left = Math.Min(x1, x2), top = Math.Min(y1, y2);
        return (AtLeast(JsText.Round(left), 0), AtLeast(JsText.Round(top), 0), AtLeast(JsText.Round(Math.Max(x1, x2) - left), 1), AtLeast(JsText.Round(Math.Max(y1, y2) - top), 1));
    }

    /// <summary>Carrot clampCoordinate — 유한하지 않으면 하한</summary>
    private static double AtLeast(double v, double min) => double.IsFinite(v) ? Math.Max(min, v) : min;

    /// <summary>Carrot normalizeDirection — vertical이 아니면 horizontal</summary>
    private static string Direction(JsonElement o) =>
        JsText.Trim(JsString(Nullish(o, "direction", "sourceDirection", "writingDirection"))).ToLowerInvariant() == "vertical" ? "vertical" : "horizontal";

    /// <summary>Carrot normalizeFontSize — 수가 아니면 null, 6~160으로 반올림</summary>
    private static double? FontSize(JsonElement o) =>
        ToNumber(Nullish(o, "fontSize", "font_size", "font")) is { } v ? Math.Min(160, Math.Max(6, JsText.Round(v))) : null;

    /// <summary>Carrot normalizeConfidence — null·없음·빈 글이면 null, 1 넘고 100 이하면 백분율로 보고 0~1로 자름</summary>
    private static double? Confidence(JsonElement o)
    {
        var v = Nullish(o, "confidence", "score");
        if (v is not { } e || e.ValueKind == JsonValueKind.Null || (e.ValueKind == JsonValueKind.String && e.GetString() == "")) return null;
        if (ToNumber(e) is not { } p) return null;
        return Math.Min(1, Math.Max(0, p > 1 && p <= 100 ? p / 100 : p));
    }

    /// <summary>Carrot 영역 항목의 글 갈래 — textRole || text_role || "ordinary"를 별칭으로 다듬고 모르면 ordinary</summary>
    private static string TextRole(JsonElement o)
    {
        var raw = Truthy(Get(o, "textRole")) ?? Truthy(Get(o, "text_role"));
        var text = raw is { } v ? Str(v) : "ordinary";
        var key = new string(JsText.Trim(text).ToLowerInvariant().Where(c => c != '_' && c != '-' && !JsText.IsSpace(c)).ToArray());
        foreach (var (role, aliases) in RoleAliases)
            if (aliases.Contains(key)) return role;
        return "ordinary";
    }

    /// <summary>입력: 객체·열쇠 / 반환: 그 값 (없으면 null = JS undefined, 같은 열쇠는 뒤의 것)</summary>
    private static JsonElement? Get(JsonElement o, string key) => o.TryGetProperty(key, out var v) ? v : null;

    /// <summary>JS a ?? b ?? c — 없거나 null이면 다음 열쇠, 모두 그러면 마지막 열쇠의 값</summary>
    private static JsonElement? Nullish(JsonElement o, params string[] keys)
    {
        JsonElement? last = null;
        foreach (var key in keys)
        {
            last = Get(o, key);
            if (last is { ValueKind: not JsonValueKind.Null }) return last;
        }
        return last;
    }

    /// <summary>입력: 값 / 반환: JS에서 참인 값이면 그 값, 아니면 null (없음·null·false·0·빈 글)</summary>
    private static JsonElement? Truthy(JsonElement? v) => v is { } e && e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.False => false,
        JsonValueKind.Number => Num(e) != 0,
        JsonValueKind.String => e.GetString()!.Length > 0,
        _ => true,
    } ? v : null;

    /// <summary>JS String(값 ?? "")</summary>
    private static string JsString(JsonElement? v) => v is { } e ? Str(e) : "";

    /// <summary>JS String — null은 빈 글(?? ""·배열 join처럼), 배열은 쉼표로 잇고 객체는 [object Object]</summary>
    private static string Str(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!,
        JsonValueKind.Number => JsText.Number(Num(v)),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "",
        JsonValueKind.Array => string.Join(",", v.EnumerateArray().Select(Str)),
        _ => "[object Object]",
    };

    /// <summary>Carrot toNumber — JS Number(값)이 유한하면 그 수, 아니면 null (없는 값은 NaN)</summary>
    private static double? ToNumber(JsonElement? v)
    {
        double d = v is not { } e ? double.NaN : e.ValueKind switch
        {
            JsonValueKind.Number => Num(e),
            JsonValueKind.True => 1,
            JsonValueKind.False or JsonValueKind.Null => 0,
            JsonValueKind.String or JsonValueKind.Array => StringToNumber(Str(e)),
            _ => double.NaN,
        };
        return double.IsFinite(d) ? d : null;
    }

    /// <summary>JS Number(글) — 앞뒤 공백을 떼고 빈 글은 0, 10진 수·Infinity·0x/0o/0b 정수(2^53까지 정확)만, 그 밖은 NaN</summary>
    private static double StringToNumber(string s)
    {
        var t = JsText.Trim(s);
        if (t.Length == 0) return 0;
        if (DecimalLiteral().IsMatch(t)) return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
        if (!RadixLiteral().IsMatch(t)) return double.NaN;
        int radix = char.ToLowerInvariant(t[1]) switch { 'x' => 16, 'o' => 8, _ => 2 };
        double v = 0;
        foreach (char c in t[2..]) v = v * radix + Convert.ToInt32(c.ToString(), 16);
        return v;
    }

    private static double Num(JsonElement v) => double.Parse(v.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);

    // JS 정규식의 \s (JsText.IsSpace와 같은 집합 — .NET \s와 달리 U+0085는 빼고 U+FEFF는 넣음)
    private const string SChars = @"\t\n\v\f\r\p{Zs}\p{Zl}\p{Zp}\uFEFF";
    private const string S = "[" + SChars + "]";

    [GeneratedRegex(@"</?(?:unused[0-9]+|start_of_turn|end_of_turn|eos|bos|pad|mask|unk)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SpecialToken();
    [GeneratedRegex("```(?:json)?" + S + @"*([\s\S]*?)```", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Fence();
    [GeneratedRegex("," + S + @"*([}\]])")]
    private static partial Regex TrailingComma();
    [GeneratedRegex("```(?:json)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FenceMark();
    [GeneratedRegex(@"""?(id|type|textRole|text_role|fontRole|font_role|fontRoleConfidence|font_role_confidence|visualClusterId|visual_cluster_id|bbox|jp|ko|sourceText|translatedText|source|target|direction|angle|fontSize|confidence|x1|y1|x2|y2)(?::|" + S + "*:)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KnownKey();
    [GeneratedRegex("([{,]" + S + "*)([A-Za-z_][A-Za-z0-9_]*)" + S + "*:")]
    private static partial Regex BareKey();
    [GeneratedRegex(":" + S + "*'([^']*)'")]
    private static partial Regex SingleQuoted();
    [GeneratedRegex(@"(""id""" + S + "*:" + S + "*)([A-Za-z]+)(" + S + @"*[,\n}])")]
    private static partial Regex BareId();
    [GeneratedRegex(@"(""(?:jp|ko|source|target|sourceText|translatedText|visualClusterId|type)""" + S + "*:" + S + @"*)([^""{[\n][^,\n}]*)")]
    private static partial Regex BareText();
    [GeneratedRegex(@"^['""]|['""]\z")]
    private static partial Regex QuoteEdge();
    [GeneratedRegex(@"""(x1|y1|x2|y2)" + S + "*:")]
    private static partial Regex CoordQuote();
    [GeneratedRegex("([{," + SChars + "])(x1|y1|x2|y2)" + S + "*:")]
    private static partial Regex BareCoord();
    [GeneratedRegex(@"""ko" + S + "*:")]
    private static partial Regex KoColon();
    [GeneratedRegex(@"^[+-]?(?:Infinity|(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?)$")]
    private static partial Regex DecimalLiteral();
    [GeneratedRegex(@"^0(?:[xX][0-9a-fA-F]+|[oO][0-7]+|[bB][01]+)$")]
    private static partial Regex RadixLiteral();
}
