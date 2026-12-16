using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests.Codex;

/// <summary>효과음 Codex 답 검사 — Carrot soundEffectTranslationResult·Page의 판정 사례 그대로</summary>
public class SfxCodexResultTests
{
    private const string JsonFailure = "FX001: 효과음 응답의 JSON 형식을 읽지 못했습니다. items 배열에 regionId, verdict, confirmedSource, translation, confidence를 포함해 다시 응답해 주세요.";
    private const string Unrequested = "모델이 요청하지 않은 효과음 후보를 반환해 무시했습니다.";
    private const string Missing = "FX001: 모델 응답에서 누락되어 다시 시도합니다.";

    private static SfxCodexTarget Fx(string? hint = "ドン") => new("FX001", new SfxBox(10, 20, 100, 120), 0.8, hint);

    private static string Item(string id = "FX001", string verdict = "sound", string src = "ドン", string tr = "쿵", double conf = 0.93) =>
        JsonSerializer.Serialize(new { regionId = id, verdict, confirmedSource = src, translation = tr, confidence = conf });

    private static string Items(params string[] items) => "{\"items\":[" + string.Join(",", items) + "]}";

    private static (SfxCodexItem? Item, List<string> Warnings, bool Retry) Check(string text, SfxCodexTarget? t = null, string src = "ja", string tgt = "ko") =>
        SfxCodexResult.Validate(text, t ?? Fx(), src, tgt);

    /// <summary>다시 묻고, 번역 없이, 경고가 꼭 이 차례인지</summary>
    private static void AssertRetry(string text, params string[] warnings)
    {
        var (item, got, retry) = Check(text);
        Assert.True(retry);
        Assert.Null(item);
        Assert.Equal(warnings, got);
    }

    [Fact]
    public void Valid_Sound_IsAccepted()
    {
        var (item, warnings, retry) = Check(Items(Item()));
        Assert.False(retry);
        Assert.Empty(warnings);
        Assert.Equal(new SfxCodexItem("FX001", "sound", "ドン", "쿵", 0.93), item);
    }

    [Fact]
    public void Valid_Reaction_TrimsText()
    {
        var (item, _, retry) = Check(Items(Item(verdict: "reaction", src: "  ブレないなぁ ", tr: " 한결같네\n")), Fx("ブレないなぁ"));
        Assert.False(retry);
        Assert.Equal(new SfxCodexItem("FX001", "reaction", "ブレないなぁ", "한결같네", 0.93), item);
    }

    [Theory]
    [InlineData("zh-Hans", "轰隆！")]
    [InlineData("zh-Hant", "轟隆！")]
    [InlineData("ko", "쾅")]
    [InlineData("en", "BANG")]
    public void TargetLanguages_AreAccepted(string tgt, string text)
    {
        var (item, _, retry) = Check(Items(Item(tr: text)), tgt: tgt);
        Assert.False(retry);
        Assert.Equal(text, item!.Translation);
    }

    [Theory]
    [InlineData("zh-Hans", "轰ドン")]
    [InlineData("zh-Hant", "轟どん")]
    [InlineData("ko", "轟隆")]
    [InlineData("en", "轰隆")]
    [InlineData("ko", "ドン")]
    [InlineData("en", "どん")]
    public void JapaneseResidue_Retries(string tgt, string text)
    {
        var (item, warnings, retry) = Check(Items(Item(tr: text)), tgt: tgt);
        Assert.True(retry);
        Assert.Null(item);
        Assert.Equal(["FX001: 번역문에 일본어가 남아 있습니다."], warnings);
    }

    [Fact]
    public void KoreanJamoOnly_IsKorean() => Assert.False(Check(Items(Item(tr: "ㅋㅋㅋ"))).Retry);

    [Fact]
    public void OcrCompare_FoldsWidthAndCase()
    {
        // 반각 가나는 NFKC로 전각과 같아지고(반각은 일본어 글자 범위 밖이라 원문 언어 검사는 중국어로 비켜 감), 로마자는 소문자로 견줌
        Assert.Empty(Check(Items(Item(src: "ﾄﾞﾝ", tr: "쿵")), Fx("ドン"), src: "zh").Warnings);
        Assert.Empty(Check(Items(Item(src: "ドンbang", tr: "쿵")), Fx("ドンBANG")).Warnings);
    }

    [Fact]
    public void Lenient_PrefersTheFencedJson() =>
        Assert.False(Check("메모 {생각}\n```json\n" + Items(Item()) + "\n```\n끝 {x}").Retry);

    [Fact]
    public void JapaneseTarget_AllowsKana() => Assert.False(Check(Items(Item(tr: "ドーン")), tgt: "ja").Retry);

    [Fact]
    public void ExtraKey_IsIgnoredThenMissing()
    {
        var withBox = Item()[..^1] + ",\"bbox\":{\"x\":0,\"y\":0,\"w\":900,\"h\":900}}";
        var (item, warnings, retry) = Check(Items(withBox));
        Assert.True(retry);
        Assert.Null(item);
        Assert.Equal([Unrequested, Missing], warnings);
    }

    [Fact]
    public void Duplicate_Retries()
    {
        var (item, warnings, retry) = Check(Items(Item(), Item(tr: "덜컹")));
        Assert.True(retry);
        Assert.Null(item);
        Assert.Equal(["FX001: 중복 결과를 반환해 다시 시도합니다."], warnings);
    }

    [Fact]
    public void OcrMismatch_KeepsImageReadingWithWarning()
    {
        var (item, warnings, retry) = Check(Items(Item(src: "ガラガラ", tr: "우르릉")));
        Assert.False(retry);
        Assert.Equal("ガラガラ", item!.ConfirmedSource);
        Assert.Equal(["FX001: OCR 참고문과 이미지 판독이 달라 이미지에서 읽은 원문을 사용했습니다."], warnings);
    }

    [Fact]
    public void OcrSameButPunctuation_NoWarning() => Assert.Empty(Check(Items(Item(src: "ドン！", tr: "쿵")), Fx("ドン")).Warnings);

    [Fact]
    public void OcrSimilarity_ThresholdIs072()
    {
        // 포함 관계면 짧은 쪽 ÷ 긴 쪽: 4/5 = 0.8 통과, 2/3 ≈ 0.67 경고
        Assert.Empty(Check(Items(Item(src: "ドドドドド", tr: "두두두두두")), Fx("ドドドド")).Warnings);
        Assert.Single(Check(Items(Item(src: "ドンッ", tr: "쿵")), Fx("ドン")).Warnings);
        // 겹치는 글자 비율: 'ガタン'과 'ガタゴト' → 겹침 2 × 2 ÷ 7 ≈ 0.57 경고
        Assert.Single(Check(Items(Item(src: "ガタゴト", tr: "덜컹")), Fx("ガタン")).Warnings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("!!")]
    [InlineData("BANG")]
    public void NoJapaneseHint_AcceptsImageReading(string? hint)
    {
        var (item, warnings, retry) = Check(Items(Item()), Fx(hint));
        Assert.False(retry);
        Assert.NotNull(item);
        Assert.Empty(warnings);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"items\":null}")]
    [InlineData("모르겠다냥")]
    [InlineData("")]
    public void NotJsonItems_RetriesWithFormatHint(string text) => AssertRetry(text, JsonFailure);

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"items\":[]}")]
    [InlineData("{\"blocks\":[]}")]
    public void EmptyItems_RetriesAsMissing(string text) => AssertRetry(text, Missing);

    [Theory]
    [InlineData("{\"items\":[null,[],\"bad\"]}", 3)]
    [InlineData("{\"items\":[{}]}", 1)]
    public void UnreadableItems_AreIgnoredThenMissing(string text, int ignored)
    {
        var (item, warnings, retry) = Check(text);
        Assert.True(retry);
        Assert.Null(item);
        Assert.Equal([.. Enumerable.Repeat(Unrequested, ignored), Missing], warnings);
    }

    [Theory]
    [InlineData("\"confidence\":-0.1", "FX001: confidence가 0~1 범위를 벗어났습니다.")]
    [InlineData("\"confidence\":1.1", "FX001: confidence가 0~1 범위를 벗어났습니다.")]
    [InlineData("\"confirmedSource\":null", "FX001: 확인한 원문이 없습니다.")]
    [InlineData("\"confirmedSource\":\"!!\"", "FX001: 확인한 원문이 없습니다.")]
    [InlineData("\"translation\":null", "FX001: 번역문이 비어 있거나 지나치게 깁니다.")]
    [InlineData("\"translation\":\"BANG\"", "FX001: 한국어 번역문이 아닙니다.")]
    [InlineData("\"verdict\":\"uncertain\",\"translation\":\"\"", "FX001: 모델이 검토 필요로 판정했습니다.")]
    [InlineData("\"verdict\":\"uncertain\",\"translation\":\"쿵\"", "FX001: 불확실 판정에 번역문이 포함됐습니다.")]
    public void InvalidItem_RetriesWithReason(string fields, string warning)
    {
        var (item, warnings, retry) = Check(Items(Override(fields)));
        Assert.True(retry);
        Assert.Null(item);
        Assert.Equal([warning], warnings);
    }

    [Theory]
    [InlineData("\"confidence\":\"invalid\"")]
    [InlineData("\"regionId\":\"\"")]
    [InlineData("\"regionId\":\"not-requested\"")]
    [InlineData("\"verdict\":null")]
    [InlineData("\"verdict\":\"ordinary\"")]
    [InlineData("\"confidence\":{}")]
    public void UnreadableFields_AreIgnoredThenMissing(string fields) =>
        AssertRetry(Items(Override(fields)), Unrequested, Missing);

    /// <summary>입력: 바꿀 칸들("키":값,…) / 반환: 기본 항목에서 그 칸만 바꾼 JSON (JS 객체 펼치기처럼 뒤의 값이 이김)</summary>
    private static string Override(string fields) => Item()[..^1] + "," + fields + "}";

    [Fact]
    public void Translation_LengthLimitIs120()
    {
        Assert.False(Check(Items(Item(tr: new string('가', 120)))).Retry);
        Assert.Equal(["FX001: 번역문이 비어 있거나 지나치게 깁니다."], Check(Items(Item(tr: new string('가', 121)))).Warnings);
    }

    [Fact]
    public void JapaneseSource_NeedsJapaneseReading()
    {
        Assert.Equal(["FX001: 확인한 원문이 없습니다."], Check(Items(Item(src: "BANG", tr: "쾅")), Fx(null), src: "ja").Warnings);
        Assert.False(Check(Items(Item(src: "BANG", tr: "쾅")), Fx(null), src: "zh").Retry);
        // 일본어 원고가 아니어도 글자·숫자 없는 원문은 막음
        Assert.Equal(["FX001: 확인한 원문이 없습니다."], Check(Items(Item(src: "!!", tr: "쾅")), Fx(null), src: "zh").Warnings);
    }

    [Theory]
    [InlineData("\"confidence\":\"0.5\"", 0.5)]
    [InlineData("\"confidence\":\" 0.25 \"", 0.25)]
    [InlineData("\"confidence\":null", 0)]
    [InlineData("\"confidence\":true", 1)]
    [InlineData("\"confidence\":\"\"", 0)]
    public void Confidence_ConvertsLikeJsNumber(string fields, double expected) =>
        Assert.Equal(expected, Check(Items(Override(fields))).Item!.Confidence);

    [Theory]
    [InlineData("```json\n{0}\n```")]
    [InlineData("다음과 같다냥: {0} 끝")]
    [InlineData("<end_of_turn>{0}<eos>")]
    [InlineData("{0}<end_of_turn>")]
    public void Lenient_FindsTheJson(string wrapper) =>
        Assert.False(Check(wrapper.Replace("{0}", Items(Item()))).Retry);

    [Fact]
    public void Lenient_DropsTrailingCommas() => Assert.False(Check("{\"items\":[" + Item() + ",],}").Retry);

    [Fact]
    public void DuplicateKeys_LastWins() => Assert.Equal("쾅", Check(Items(Override("\"translation\":\"쾅\""))).Item!.Translation);
}
