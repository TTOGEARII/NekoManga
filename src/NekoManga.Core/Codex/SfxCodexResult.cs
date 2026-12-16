using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Codex;

/// <summary>확인된 효과음 번역 하나 (Carrot ValidatedSoundEffectTranslation)</summary>
/// <param name="Verdict">"sound" | "reaction"</param>
public sealed record SfxCodexItem(string RegionId, string Verdict, string ConfirmedSource, string Translation, double Confidence);

/// <summary>효과음 Codex 답 검사 (Carrot soundEffectTranslationResult + Page의 JSON 실패 처리) — 경고 글은 Carrot 한국어 원문 그대로 (다시 보내기 피드백에 씀)</summary>
public static partial class SfxCodexResult
{
    private const int MaxTranslation = 120;
    private const double OcrSimilarity = 0.72;
    private const string Unrequested = "모델이 요청하지 않은 효과음 후보를 반환해 무시했습니다.";   // loc:none
    private const string JsonFailure = ": 효과음 응답의 JSON 형식을 읽지 못했습니다. items 배열에 regionId, verdict, confirmedSource, translation, confidence를 포함해 다시 응답해 주세요.";   // loc:none
    private static readonly string[] Keys = ["regionId", "verdict", "confirmedSource", "translation", "confidence"];

    /// <summary>입력: Codex 최종 답 글·대상·원문/번역 언어 / 반환: 확인된 번역(아니면 null)·경고·다시 물을지</summary>
    public static (SfxCodexItem? Item, List<string> Warnings, bool Retry) Validate(string text, SfxCodexTarget target, string sourceLang, string targetLang)
    {
        var id = target.RegionId;
        // JSON을 못 읽으면 꼴을 알려 주며 다시 물음 (Carrot validateOneRegionOutput)
        if (Parse(text) is not { } payload) return (null, [id + JsonFailure], true);
        var warnings = new List<string>();
        bool seen = false, invalid = false;
        SfxCodexItem? valid = null;
        foreach (var raw in Items(payload))
        {
            var item = ReadItem(raw);
            if (item == null || item.RegionId != id)
            {
                warnings.Add(Unrequested);
                continue;
            }
            if (seen)
            {
                invalid = true;
                warnings.Add($"{id}: 중복 결과를 반환해 다시 시도합니다.");   // loc:none
                continue;
            }
            seen = true;
            if (Reason(item, sourceLang, targetLang) is { } reason)
            {
                invalid = true;
                warnings.Add($"{id}: {reason}");
                continue;
            }
            if (item.Verdict == "uncertain")
            {
                invalid = true;
                warnings.Add($"{id}: 모델이 검토 필요로 판정했습니다.");   // loc:none
                continue;
            }
            // 일본어 OCR 글과 많이 다르면 이미지에서 읽은 원문을 쓰고 알림
            if (Mismatch(target.RecognizedText, item.ConfirmedSource)) warnings.Add($"{id}: OCR 참고문과 이미지 판독이 달라 이미지에서 읽은 원문을 사용했습니다.");   // loc:none
            valid = item;
        }
        if (!seen)
        {
            invalid = true;
            warnings.Add($"{id}: 모델 응답에서 누락되어 다시 시도합니다.");   // loc:none
        }
        return (invalid ? null : valid, warnings, invalid);
    }

    /// <summary>입력: 항목·언어 / 반환: 틀린 까닭 (맞으면 null — Carrot validateItem)</summary>
    private static string? Reason(SfxCodexItem item, string sourceLang, string targetLang)
    {
        if (item.Confidence < 0 || item.Confidence > 1) return "confidence가 0~1 범위를 벗어났습니다.";   // loc:none
        if (item.Verdict == "uncertain") return item.Translation.Length > 0 ? "불확실 판정에 번역문이 포함됐습니다." : null;   // loc:none
        if (!JsText.HasLetterOrNumber(item.ConfirmedSource) || (LangCode.IsJapanese(sourceLang) && !HasJapanese(item.ConfirmedSource)))
            return "확인한 원문이 없습니다.";   // loc:none
        if (item.Translation.Length == 0 || item.Translation.Length > MaxTranslation) return "번역문이 비어 있거나 지나치게 깁니다.";   // loc:none
        var target = JsText.Trim(targetLang).ToLowerInvariant();
        // 일본어 번역이 아니면 가나(중국어면 가나만, 그 밖엔 한자까지)가 남으면 안 됨
        bool chinese = target == "zh" || target.StartsWith("zh-", StringComparison.Ordinal);
        bool japanese = target == "ja" || target.StartsWith("ja-", StringComparison.Ordinal);
        if (!japanese && item.Translation.Any(c => IsKana(c) || (!chinese && IsHan(c)))) return "번역문에 일본어가 남아 있습니다.";   // loc:none
        bool korean = target == "ko" || target.StartsWith("ko-", StringComparison.Ordinal);
        if (korean && !item.Translation.Any(c => (int)c is (>= 0xAC00 and <= 0xD7A3) or (>= 0x3131 and <= 0x3163))) return "한국어 번역문이 아닙니다.";   // loc:none
        return null;
    }

    private static bool IsKana(char c) => (int)c is >= 0x3040 and <= 0x30FF;
    private static bool IsHan(char c) => (int)c is >= 0x3400 and <= 0x9FFF;
    private static bool HasJapanese(string s) => s.Any(c => IsKana(c) || IsHan(c));

    /// <summary>입력: OCR 글·이미지에서 읽은 원문 / 반환: OCR 글이 일본어인데 닮음이 0.72 아래인가 (Carrot hasJapaneseSourceMismatch)</summary>
    private static bool Mismatch(string? hint, string confirmed)
    {
        var ocr = JsText.Trim(hint ?? "");
        return ocr.Length > 0 && HasJapanese(ocr) && Similarity(ocr, confirmed) < OcrSimilarity;
    }

    /// <summary>입력: 두 글 / 반환: 닮음 — 같거나 한쪽이 다른 쪽을 품으면 짧은 쪽 ÷ 긴 쪽, 아니면 겹치는 글자 수 × 2 ÷ 글자 수 합 (Carrot sourceSimilarity)</summary>
    private static double Similarity(string left, string right)
    {
        string a = NormalizeSource(left), b = NormalizeSource(right);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))
            return (double)Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length);
        var ac = a.EnumerateRunes().ToList();
        var bc = b.EnumerateRunes().ToList();
        int common = ac.Where(bc.Contains).Distinct().Count();
        return common * 2.0 / (ac.Count + bc.Count);
    }

    /// <summary>입력: 글 / 반환: NFKC → 공백·문장 부호·기호를 뺀 소문자 (Carrot normalizeSource)</summary>
    private static string NormalizeSource(string value)
    {
        var sb = new StringBuilder();
        foreach (var r in value.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(r);
            bool punctuation = cat is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation
                or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;
            bool symbol = cat is UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol;
            if (punctuation || symbol || (r.IsBmp && JsText.IsSpace((char)r.Value))) continue;
            sb.Append(r.ToString());
        }
        return sb.ToString().ToLowerInvariant();
    }

    /// <summary>입력: 답 글 / 반환: items·blocks 배열이 있는 객체 또는 배열 (못 읽으면 null) — Carrot parseJsonLenient 가운데 Codex 답 꼴에서 걸리는 앞부분</summary>
    /// <remarks>특수 토큰 떼기 → JSON 덩어리 찾기(그대로·코드 울타리·첫 { ~ 끝 }·첫 [ ~ 끝 ]) → 그대로·끝 쉼표 뺀 것 순으로 읽음. 깨진 JSON 고치기와 줄 글 꼴 읽기는 지역 모델의 글 꼴용이라 안 옮김</remarks>
    private static JsonElement? Parse(string raw)
    {
        if (Candidate(SpecialToken().Replace(raw, "")) is not { } candidate) return null;
        foreach (var attempt in new[] { candidate, TrailingComma().Replace(candidate, "$1") })
        {
            try
            {
                using var doc = JsonDocument.Parse(attempt);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array || (root.ValueKind == JsonValueKind.Object && (IsArray(root, "items") || IsArray(root, "blocks"))))
                    return root.Clone();
            }
            catch (JsonException) { }   // 다음 고침으로
        }
        return null;
    }

    private static bool IsArray(JsonElement obj, string name) => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array;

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

    private static IEnumerable<JsonElement> Items(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && IsArray(payload, "items") ? payload.GetProperty("items").EnumerateArray() : [];

    /// <summary>입력: 항목 / 반환: 다섯 칸만 있고 id·판정·점수가 쓸 만한 항목 (글은 JS String·Number처럼 바꿈, 같은 칸이 두 번이면 뒤의 것)</summary>
    private static SfxCodexItem? ReadItem(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object || v.EnumerateObject().Any(p => !Keys.Contains(p.Name))) return null;
        string id = JsText.Trim(Field(v, "regionId")), verdict = JsText.Trim(Field(v, "verdict"));
        double confidence = v.TryGetProperty("confidence", out var c) ? JsNumber(c) : double.NaN;
        if (id.Length == 0 || verdict is not ("sound" or "reaction" or "uncertain") || !double.IsFinite(confidence)) return null;
        return new SfxCodexItem(id, verdict, JsText.Trim(Field(v, "confirmedSource")), JsText.Trim(Field(v, "translation")), confidence);
    }

    /// <summary>String(record[name] ?? "")</summary>
    private static string Field(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? JsString(v) : "";

    private static string JsString(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!,
        JsonValueKind.Number => JsText.Number(Num(v)),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        JsonValueKind.Array => string.Join(",", v.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? "" : JsString(e))),
        _ => "[object Object]",
    };

    /// <summary>JS Number(값) — 글은 앞뒤 공백을 떼고 10진 수로 (빈 글은 0)</summary>
    private static double JsNumber(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => Num(v),
        JsonValueKind.True => 1,
        JsonValueKind.False or JsonValueKind.Null => 0,
        JsonValueKind.String or JsonValueKind.Array => StringToNumber(JsString(v)),
        _ => double.NaN,
    };

    private static double StringToNumber(string s)
    {
        var t = JsText.Trim(s);
        if (t.Length == 0) return 0;
        return double.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
    }

    private static double Num(JsonElement v) => double.Parse(v.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"</?(?:unused\d+|start_of_turn|end_of_turn|eos|bos|pad|mask|unk)>", RegexOptions.IgnoreCase)]
    private static partial Regex SpecialToken();
    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)```", RegexOptions.IgnoreCase)]
    private static partial Regex Fence();
    [GeneratedRegex(@",\s*([}\]])")]
    private static partial Regex TrailingComma();
}
