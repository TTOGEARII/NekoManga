using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>제목·그림 속 글 Codex 번역 요청 — Carrot 영역 번역 길로 지은 기준값(TestData/text-codex)과 글자까지 같은지</summary>
public class TextCodexPromptTests
{
    private static readonly Lazy<JsonElement> PromptCases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "text-codex", "prompt.cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    });

    public static IEnumerable<object[]> CaseIds() =>
        PromptCases.Value.EnumerateArray().Select(c => new object[] { c.GetProperty("input").GetProperty("id").GetString()! }).ToList();

    private static JsonElement Case(string id) =>
        PromptCases.Value.EnumerateArray().Single(c => c.GetProperty("input").GetProperty("id").GetString() == id);

    /// <summary>예산 사례의 입력 — text_prompt.mjs의 fromRecipe와 같은 규칙</summary>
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

    /// <summary>입력의 상자(쪽 0~1000)와 힌트([x, y, w, h, 글] 쪽 픽셀)</summary>
    private static TextCodexTarget TargetOf(JsonElement input)
    {
        var b = input.GetProperty("box");
        var hints = input.GetProperty("hints").EnumerateArray()
            .Select(h => new TextOcrHint(new Rect(h[0].GetInt32(), h[1].GetInt32(), h[2].GetInt32(), h[3].GetInt32()), h[4].GetString()!))
            .ToList();
        return new TextCodexTarget(input.GetProperty("id").GetString()!, "title",
            new SfxBox(b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("w").GetDouble(), b.GetProperty("h").GetDouble()), hints);
    }

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void Prompt_MatchesCarrot(string id)
    {
        var c = Case(id);
        var input = c.GetProperty("input");
        string src = input.GetProperty("source").GetString()!, tgt = input.GetProperty("target").GetString()!;
        var page = input.GetProperty("page");
        using var mat = new Mat(page[1].GetInt32(), page[0].GetInt32(), MatType.CV_8UC3, Scalar.White);
        var target = TargetOf(input);
        var images = TextCodexImages.Build(mat, target.Box);
        var crop = c.GetProperty("crop");
        var sent = c.GetProperty("sent");

        Assert.Equal(new Rect(crop.GetProperty("x").GetInt32(), crop.GetProperty("y").GetInt32(), crop.GetProperty("w").GetInt32(), crop.GetProperty("h").GetInt32()), images.Crop);
        Assert.Equal((sent[0].GetInt32(), sent[1].GetInt32()), (images.SentW, images.SentH));
        Assert.Equal(c.GetProperty("system").GetString(), SfxCodexPrompt.SystemPrompt(src, tgt));
        Assert.Equal(c.GetProperty("image1Note").GetString(), TextCodexPrompt.Image1Note(images));
        Assert.Equal(c.GetProperty("image2Note").GetString(), TextCodexPrompt.Image2Note(images));

        string User() => TextCodexPrompt.UserPrompt(target, images, ContextOf(input), src, tgt);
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
}
