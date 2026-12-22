using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>제목·그림 속 글 Codex 답 읽기 — Carrot 영역 번역 답 길로 지은 기준값(TestData/text-codex/parse.cases.json)과 같은지 + 더한 검사</summary>
public class TextCodexResultTests
{
    private static readonly Lazy<JsonElement> ParseCases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "text-codex", "parse.cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    });

    public static IEnumerable<object[]> CaseIds() =>
        ParseCases.Value.EnumerateArray().Select(c => new object[] { c.GetProperty("input").GetProperty("id").GetString()! }).ToList();

    private static JsonElement Case(string id) =>
        ParseCases.Value.EnumerateArray().Single(c => c.GetProperty("input").GetProperty("id").GetString() == id);

    /// <summary>보낸 그림·조각 크기만 든 그림 묶음 (답 읽기는 PNG를 안 봄)</summary>
    private static TextCodexImageSet Images(int sentW, int sentH, int cropW, int cropH) =>
        new([], sentW, sentH, new Rect(0, 0, cropW, cropH), [], cropW, cropH);

    /// <summary>번역만 바꾼 정상 답 (보낸 그림 픽셀 x1 150~270)</summary>
    private static string Answer(string ko) => JsonSerializer.Serialize(new
    {
        item = new { type = "nonsolid", textRole = "ordinary", x1 = 150, y1 = 30, x2 = 270, y2 = 120, direction = "horizontal", fontSize = 20, confidence = 0.9, jp = "ろーちゃんといっしょ!", ko },
    });

    private static TextCodexAnswer ReadKo(string ko, string target = "ko") => TextCodexResult.Read(Answer(ko), Images(300, 150, 600, 300), target);

    private const string KanaHanLeft = "번역에 가나·한자가 너무 많이 남았다냥.";
    private const string EmptyOrLong = "번역이 비었거나 300자를 넘는다냥.";

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Read_MatchesCarrot(string id)
    {
        var c = Case(id);
        var input = c.GetProperty("input");
        JsonElement sent = input.GetProperty("sent"), crop = input.GetProperty("crop");
        var answer = TextCodexResult.Read(input.GetProperty("answer").GetString()!,
            Images(sent[0].GetInt32(), sent[1].GetInt32(), crop[0].GetInt32(), crop[1].GetInt32()), input.GetProperty("target").GetString()!);

        // Carrot이 던진 글은 그대로 문제로
        if (c.TryGetProperty("error", out var error))
        {
            Assert.Equal(new TextCodexAnswer(null, false, error.GetString()), answer);
            return;
        }
        if (c.TryGetProperty("noText", out _))
        {
            Assert.Equal(new TextCodexAnswer(null, true, null), answer);
            return;
        }
        var e = c.GetProperty("item");
        var b = e.GetProperty("bbox");
        var want = new TextCodexItem(
            e.GetProperty("sourceText").GetString()!,
            e.GetProperty("translatedText").GetString()!,
            e.GetProperty("direction").GetString()!,
            e.GetProperty("confidence") is { ValueKind: JsonValueKind.Number } conf ? conf.GetDouble() : (double?)null,
            new SfxBox(b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("w").GetDouble(), b.GetProperty("h").GetDouble()),
            e.GetProperty("fontSize") is { ValueKind: JsonValueKind.Number } size ? size.GetInt32() : (int?)null,
            e.GetProperty("textRole").GetString()!);
        Assert.Equal(new TextCodexAnswer(want, false, null), answer);
    }

    [Fact]
    public void Read_PixelsToCropBox()
    {
        // 보낸 그림(300×150) 픽셀 ÷ 보낸 폭 × 1000 — 조각(600×300)으로 나누면 250·200
        var box = ReadKo("로짱이랑 함께!").Item!.CropBox;
        Assert.Equal(500, box.X);
        Assert.Equal(400, box.W);
    }

    [Fact]
    public void Read_KanaLeftInKoreanTarget_IsProblem()
    {
        Assert.Equal(new TextCodexAnswer(null, false, KanaHanLeft), ReadKo("ろーちゃん이랑 함께!"));
    }

    [Fact]
    public void Read_HanDecorationUnderShare_IsAccepted()
    {
        var a = ReadKo("呂500이랑 함께!");
        Assert.Null(a.Problem);
        Assert.Equal("呂500이랑 함께!", a.Item!.Translation);
    }

    [Theory]
    [InlineData(300, false)]
    [InlineData(301, true)]
    public void Read_TooLong_IsProblem(int length, bool problem)
    {
        var a = ReadKo(new string('가', length));
        Assert.Equal(problem ? EmptyOrLong : null, a.Problem);
        Assert.Equal(problem, a.Item == null);
    }

    [Fact]
    public void Read_SymbolOnlyTranslation_IsProblem()
    {
        // 글자·숫자가 없는 번역은 빈 번역으로 봄
        Assert.Equal(new TextCodexAnswer(null, false, EmptyOrLong), ReadKo("…!?"));
    }

    [Theory]
    [InlineData("ろー呂가나다라마바사", false)]   // 가나 2 + 한자 1 / 글자 10 = 30%
    [InlineData("ろー呂呂가나다라마바사자차", true)]   // 4 / 13 ≈ 31%
    [InlineData("呂呂 500 가나다라!!", true)]   // 숫자·기호는 글자로 안 셈 — 2 / 6
    public void Read_KanaHanShare_AboveThirtyPercentIsProblem(string ko, bool problem)
    {
        var a = ReadKo(ko);
        Assert.Equal(problem ? KanaHanLeft : null, a.Problem);
        Assert.Equal(problem, a.Item == null);
    }

    [Theory]
    [InlineData("ja", "ろーちゃんといっしょ!")]
    [InlineData("ja-JP", "有料少女")]
    [InlineData("zh-TW", "有料少女")]
    public void Read_JapaneseOrChineseTarget_SkipsShareCheck(string target, string ko)
    {
        var a = ReadKo(ko, target);
        Assert.Null(a.Problem);
        Assert.Equal(ko, a.Item!.Translation);
    }

    [Theory]
    [InlineData(false)]   // 외톨이 서로게이트 글자가 답에 그대로
    [InlineData(true)]   // JSON 글 안의 외톨이 서로게이트 escape
    public void Read_TextDotNetCannotDecode_IsContractViolation(bool escaped)
    {
        // JS는 읽지만 .NET은 못 푸는 글 — 던지지 않고 꼴 위반으로 둠
        string lone = escaped ? "\\" + "ud800" : ((char)0xD800).ToString();
        var a = TextCodexResult.Read("{\"item\":{\"x1\":1,\"y1\":1,\"x2\":9,\"y2\":9,\"ko\":\"로" + lone + "\"}}", Images(300, 150, 600, 300), "ko");
        Assert.Equal(new TextCodexAnswer(null, false, "Region response contract violation: expected { \"item\": {...} } or { \"item\": null }."), a);
    }
}
