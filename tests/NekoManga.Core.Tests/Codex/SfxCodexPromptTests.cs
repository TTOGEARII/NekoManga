using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests.Codex;

/// <summary>효과음 Codex 번역 요청 — Carrot 원본으로 지은 기준값(TestData/sfx-codex)과 글자까지 같은지, 설정에서 문맥 짓기</summary>
public class SfxCodexPromptTests
{
    private static readonly Lazy<JsonElement> PromptCases = new(() => LoadGolden("prompt.cases"));
    private static readonly Lazy<JsonElement> JsCases = new(() => LoadGolden("jstext.cases"));

    private static JsonElement LoadGolden(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "sfx-codex", name + ".json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    public static IEnumerable<object[]> CaseIds() =>
        PromptCases.Value.EnumerateArray().Select(c => new object[] { c.GetProperty("input").GetProperty("id").GetString()! }).ToList();

    private static JsonElement Case(string id) =>
        PromptCases.Value.EnumerateArray().Single(c => c.GetProperty("input").GetProperty("id").GetString() == id);

    private static int[] Pair(JsonElement e) => [e[0].GetInt32(), e[1].GetInt32()];

    /// <summary>예산 사례의 입력 — sfx_prompt.mjs의 fromRecipe와 같은 규칙</summary>
    private static SfxCodexContext FromRecipe(JsonElement input)
    {
        var r = input.GetProperty("recipe");
        int Get(string key) => r.GetProperty(key).GetInt32();
        var glossary = Enumerable.Range(0, Get("glossary")).Select(i => ($"用語{i}", $"용어{i}")).ToList();
        var story = Enumerable.Range(0, Get("story")).Select(i => (i, $"{i + 1:000}.jpg", new string('요', 400))).ToList();
        var characters = new List<(string, string)>();
        if (r.GetProperty("voiceless").GetBoolean()) characters.Add(("말투없는 인물 ".PadRight(200, '이'), ""));
        characters.AddRange(Enumerable.Range(0, Get("voiced")).Select(i => ($"인물{i}", $"{i}".PadRight(2000, '말'))));
        if (Get("tune") >= 0) characters.Add(("조절", new string('조', Get("tune"))));
        var instructions = Get("instr") > 0 ? new string('지', Get("instr")) : input.GetProperty("instructions").GetString()!;
        return new SfxCodexContext(glossary, characters, story, instructions);
    }

    private static SfxCodexContext ContextOf(JsonElement input)
    {
        if (input.TryGetProperty("recipe", out _)) return FromRecipe(input);
        var glossary = input.GetProperty("glossary").EnumerateArray().Select(g => (g[0].GetString()!, g[1].GetString()!)).ToList();
        var characters = input.GetProperty("characters").EnumerateArray().Select(g => (g[0].GetString()!, g[1].GetString()!)).ToList();
        var story = input.GetProperty("story").EnumerateArray().Select(g => (g[0].GetInt32(), g[1].GetString()!, g[2].GetString()!)).ToList();
        return new SfxCodexContext(glossary, characters, story, input.GetProperty("instructions").GetString()!);
    }

    private static SfxCodexTarget TargetOf(JsonElement input)
    {
        var r = input.GetProperty("region");
        var b = r.GetProperty("box");
        var hint = r.GetProperty("hint");
        return new SfxCodexTarget(r.GetProperty("id").GetString()!,
            new SfxBox(b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("w").GetDouble(), b.GetProperty("h").GetDouble()),
            r.GetProperty("conf").GetDouble(), hint.ValueKind == JsonValueKind.Null ? null : hint.GetString());
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Prompt_MatchesCarrot(string id)
    {
        var c = Case(id);
        var input = c.GetProperty("input");
        string src = input.GetProperty("source").GetString()!, tgt = input.GetProperty("target").GetString()!;
        var feedback = input.GetProperty("feedback");
        var target = TargetOf(input);
        int[] crop = Pair(input.GetProperty("crop")), cropSrc = Pair(input.GetProperty("cropSrc")), page = Pair(input.GetProperty("page"));

        Assert.Equal(c.GetProperty("system").GetString(), SfxCodexPrompt.SystemPrompt(src, tgt));
        Assert.Equal(JsonNode.Parse(c.GetProperty("schema").GetRawText())!.ToJsonString(), SfxCodexPrompt.Schema(target.RegionId).ToJsonString());
        Assert.Equal(c.GetProperty("image1Note").GetString(), SfxCodexPrompt.Image1Note(crop[0], crop[1], cropSrc[0], cropSrc[1]));
        Assert.Equal(c.GetProperty("image2Note").GetString(), SfxCodexPrompt.Image2Note(page[0], page[1]));

        string User() => SfxCodexPrompt.UserPrompt(target, ContextOf(input), src, tgt, input.GetProperty("attempt").GetInt32(),
            feedback.ValueKind == JsonValueKind.Null ? null : feedback.GetString());
        if (c.TryGetProperty("error", out _))
        {
            Assert.Throws<InvalidOperationException>(User);
            return;
        }
        var user = User();
        if (c.TryGetProperty("userSha256", out var sha))
        {
            Assert.Equal(c.GetProperty("userLength").GetInt32(), user.Length);
            Assert.Equal(sha.GetString(), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user))).ToLowerInvariant());
        }
        else Assert.Equal(c.GetProperty("user").GetString(), user);
    }

    [Fact]
    public void Schema_EmptyRegion_Throws() => Assert.Throws<ArgumentException>(() => SfxCodexPrompt.Schema(""));

    private static string Units(JsonElement e) => new(e.EnumerateArray().Select(u => (char)u.GetInt32()).ToArray());

    [Fact]
    public void JsText_NumberAndStringify()
    {
        var js = JsCases.Value;
        foreach (var n in js.GetProperty("numbers").EnumerateArray())
        {
            double v = BitConverter.Int64BitsToDouble(Convert.ToInt64(n.GetProperty("bits").GetString(), 16));
            Assert.Equal(n.GetProperty("text").GetString(), JsText.Number(v));
        }
        foreach (var s in js.GetProperty("strings").EnumerateArray())
        {
            var text = Units(s.GetProperty("units"));
            Assert.Equal(Units(s.GetProperty("stringify")), JsText.Stringify(text));
            Assert.Equal(Units(s.GetProperty("trim")), JsText.Trim(text));
            Assert.Equal(Units(s.GetProperty("sanitize")), JsText.Sanitize(text));
            Assert.Equal(Units(s.GetProperty("sanitize5")), JsText.Sanitize(text, 5));
            Assert.Equal(Units(s.GetProperty("sanitize0")), JsText.Sanitize(text, 0));
        }
        foreach (var d in js.GetProperty("digests").EnumerateArray())
            Assert.Equal(Units(d.GetProperty("summary")), SfxCodexContext.Digest(d.GetProperty("lines").EnumerateArray().Select(Units).ToList()));
    }

    private static SfxCodexContext From(AppSettings s, int pages = 1, int index = 0, Func<string, IReadOnlyList<string>?>? translationsOf = null) =>
        SfxCodexContext.From(s, Enumerable.Range(1, pages).Select(i => Path.Combine("C:\\원고", $"{i:000}.jpg")).ToList(), index, translationsOf ?? (_ => null));

    [Fact]
    public void Context_FromSettings_GlossaryFirst80WithoutComments()
    {
        var lines = new List<string> { "# 주석은 빠짐", "", "=원문 없음" };
        lines.AddRange(Enumerable.Range(0, 85).Select(i => $"용어{i}=word{i}"));
        var ctx = From(new AppSettings { TranslateGlossary = string.Join("\n", lines) });
        Assert.Equal(80, ctx.Glossary.Count);
        Assert.Equal(("용어0", "word0"), ctx.Glossary[0]);
        Assert.Equal(("용어79", "word79"), ctx.Glossary[79]);
    }

    [Fact]
    public void Context_FromSettings_KeepsEveryCharacter()
    {
        var ctx = From(new AppSettings { TranslateCharacters = string.Join("\n", Enumerable.Range(0, 65).Select(i => $"인물{i}=말투{i}")) });
        Assert.Equal(65, ctx.Characters.Count);
        Assert.Equal(("인물64", "말투64"), ctx.Characters[64]);
    }

    [Theory]
    [InlineData("Keep", "Natural", "원문의 호칭과 경칭을 유지한다.\n효과음은 번역 언어의 자연스러운 효과음으로 옮긴다.\n번역 언어에 맞는 자연스러운 대사로 번역한다.")]
    [InlineData("Natural", "Literal", "호칭과 경칭은 번역 언어와 인물 관계에 맞게 자연스럽게 옮긴다.\n효과음은 번역 언어의 자연스러운 효과음으로 옮긴다.\n원문의 표현과 의미를 살려 직역에 가깝게 번역한다.")]
    [InlineData("Drop", "Natural", "호칭에 붙은 경칭은 생략한다.\n효과음은 번역 언어의 자연스러운 효과음으로 옮긴다.\n번역 언어에 맞는 자연스러운 대사로 번역한다.")]
    public void Context_FromSettings_InstructionSentencesInOrder(string honorifics, string tone, string expected)
    {
        var ctx = From(new AppSettings { TranslateHonorifics = honorifics, TranslateTone = tone, TranslateNotes = " \n " });
        Assert.Equal(expected, ctx.Instructions);
    }

    [Fact]
    public void Context_FromSettings_NotesAppendedAndCapped()
    {
        var ctx = From(new AppSettings { TranslateNotes = "  학원 코미디\n욕설은 순화  " });
        Assert.EndsWith("번역한다.\n학원 코미디\n욕설은 순화", ctx.Instructions);
        var big = From(new AppSettings { TranslateNotes = new string('메', 5000) });
        Assert.EndsWith("번역한다.\n" + new string('메', 4000), big.Instructions);
    }

    [Fact]
    public void Context_FromSettings_StoryLastSixTranslatedPages()
    {
        var tr = new Dictionary<string, IReadOnlyList<string>?>
        {
            ["007.jpg"] = [], ["008.jpg"] = ["", "  "], ["011.jpg"] = ["지금 쪽"], ["012.jpg"] = ["뒤 쪽"],
        };
        IReadOnlyList<string>? Of(string file) =>
            tr.TryGetValue(Path.GetFileName(file), out var t) ? t : [$"{Path.GetFileNameWithoutExtension(file)}의 대사", "둘째 줄"];

        // 번역 없는 007·008은 건너뛰고 그만큼 앞 쪽(003·004)을 채움, 지금 쪽(011)과 뒤 쪽은 안 넣음
        var ctx = From(new AppSettings(), pages: 12, index: 10, translationsOf: Of);
        Assert.Equal([2, 3, 4, 5, 8, 9], ctx.Story.Select(p => p.PageIndex).ToArray());
        Assert.Equal(("003.jpg", "003의 대사 / 둘째 줄"), (ctx.Story[0].PageName, ctx.Story[0].Digest));
        Assert.Equal("010.jpg", ctx.Story[^1].PageName);
    }

    [Fact]
    public void Context_FromSettings_FirstPageHasNoStory()
    {
        var ctx = From(new AppSettings(), pages: 3, index: 0, translationsOf: _ => ["대사"]);
        Assert.Empty(ctx.Story);
    }
}
