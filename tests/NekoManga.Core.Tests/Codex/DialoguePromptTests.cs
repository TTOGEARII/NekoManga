using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>대사 ChatGPT 번역의 지시문 — 실측한 글 그대로인지, 쪽마다 바뀌는 글의 차례·꼴 (기준 TestData/dialogue)</summary>
public class DialoguePromptTests
{
    private static readonly DialogueContext NoContext = new("", [], [], [], []);

    private static string Golden(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "dialogue", name)).Replace("\r\n", "\n");

    [Fact]
    public void System_DefaultGuide_IsTheMeasuredPromptWordForWord()
    {
        // 실측한 지시문과 글자까지 같아야 함 (고치면 번역을 다시 재야 함)
        Assert.Equal(Golden("system_keep.txt"), DialoguePrompt.SystemText(TranslateGuide.Default));
    }

    [Fact]
    public void System_HonorificsNatural_SwapsTheHonorificLine()
    {
        var keep = DialoguePrompt.SystemText(TranslateGuide.Default);

        var natural = DialoguePrompt.SystemText(TranslateGuide.Default with { Honorifics = "Natural" });

        Assert.Contains("\n- Keep name honorifics", keep);
        Assert.DoesNotContain("- Keep name honorifics", natural);
        Assert.Contains("\n- Adapt name honorifics", natural);
        // 경칭 줄 말고는 그대로
        Assert.Equal(keep.Split('\n').Where(l => !l.Contains("honorifics")), natural.Split('\n').Where(l => !l.Contains("honorifics")));
    }


    [Fact]
    public void System_HonorificsDrop_SaysToLeaveThemOut()
    {
        var drop = DialoguePrompt.SystemText(TranslateGuide.Default with { Honorifics = "Drop" });

        Assert.Contains("\n- Leave out name honorifics", drop);
        Assert.DoesNotContain("- Keep name honorifics", drop);
    }


    [Fact]
    public void System_TellsToLeaveKoEmptyRatherThanWriteARefusalInIt()
    {
        // 거절 글이 번역 칸에 오면 말풍선에 들어감: 못 옮긴 줄은 빈 칸으로 받음
        Assert.Contains("its \"ko\" must be the empty string \"\"", DialoguePrompt.SystemText(TranslateGuide.Default));
    }

    [Fact]
    public void System_ToneLiteral_AddsTheStayCloseLine()
    {
        var natural = DialoguePrompt.SystemText(TranslateGuide.Default);

        var literal = DialoguePrompt.SystemText(TranslateGuide.Default with { Tone = "Literal" });

        Assert.DoesNotContain("Stay close to the wording", natural);
        Assert.Contains("\n- Stay close to the wording of the original: do not embellish or localize beyond what the grammar needs.\n", literal);
        Assert.Equal(natural.Split('\n').Length + 1, literal.Split('\n').Length);
    }

    [Fact]
    public void ImageNote_NamesTheSentSize()
    {
        Assert.Equal("Image 1 is the full page, 1080x1568 px. Each \"box\" below is [x1, y1, x2, y2] in its pixels.", DialoguePrompt.ImageNote(1080, 1568));
    }

    [Fact]
    public void User_OnlyLines_HasNoContextSections()
    {
        var text = DialoguePrompt.User(NoContext, ["こんにちは", "元気?"], [new Rect(10, 20, 30, 40), new Rect(100, 200, 50, 60)], 1.0);

        Assert.Equal("Lines to translate, in reading order:\n"
            + "[{\"id\":\"1\",\"jp\":\"こんにちは\",\"box\":[10,20,40,60]},{\"id\":\"2\",\"jp\":\"元気?\",\"box\":[100,200,150,260]}]", text);
    }

    [Fact]
    public void User_AllSections_InTheMeasuredOrder()
    {
        var cx = new DialogueContext("학생 말투로",
            [new DialogueTerm("ユキ", "유키", ""), new DialogueTerm("裏垢", "뒷계정", "비밀 계정")],
            [new DialogueVoice("유키", "반말, 장난스러움")],
            ["유키가 교실에 들어온다"],
            [("おはよう", "안녕"), ("うん", "응")]);

        var text = DialoguePrompt.User(cx, ["はい"], [new Rect(1, 2, 3, 4)], 1.0);

        Assert.Equal(string.Join("\n",
            "Notes for this work (from the user — follow them):",
            "학생 말투로",
            "",
            "Glossary (use exactly these Korean forms):",
            "- ユキ => 유키",
            "- 裏垢 => 뒷계정 (비밀 계정)",
            "",
            "Voices so far (keep each character speaking the same way):",
            "- 유키: 반말, 장난스러움",
            "",
            "Story so far (earlier pages, oldest first):",
            "- 유키가 교실에 들어온다",
            "",
            "Previous lines, already translated — reference only, for continuity of names, speech levels and wording; do not translate them again:",
            "おはよう => 안녕",
            "うん => 응",
            "",
            "The notes above may come from an earlier scene, or from a different story in the same book: rely on them only where this page clearly continues it.",
            "",
            "Lines to translate, in reading order:",
            "[{\"id\":\"1\",\"jp\":\"はい\",\"box\":[1,2,4,6]}]"), text);
    }

    [Fact]
    public void User_OnlyVoices_StillWarnsThatTheContextMayBeAnotherScene()
    {
        var cx = NoContext with { Voices = [new DialogueVoice("여학생", "반말")] };

        var text = DialoguePrompt.User(cx, ["はい"], [new Rect(1, 2, 3, 4)], 1.0);

        Assert.StartsWith("Voices so far (keep each character speaking the same way):\n- 여학생: 반말\n\nThe notes above may come from", text);
    }

    [Fact]
    public void User_Boxes_ScaledToTheSentImage()
    {
        // 보낸 그림이 원고의 절반이면 상자도 절반 (반은 짝수 쪽으로)
        var text = DialoguePrompt.User(NoContext, ["a", "b"], [new Rect(100, 200, 50, 60), new Rect(3, 5, 4, 4)], 0.5);

        Assert.EndsWith("[{\"id\":\"1\",\"jp\":\"a\",\"box\":[50,100,75,130]},{\"id\":\"2\",\"jp\":\"b\",\"box\":[2,2,4,4]}]", text);
    }

    [Fact]
    public void User_SourceWithLineBreakAndQuotes_SentAsOneJsonLine()
    {
        var text = DialoguePrompt.User(NoContext, ["あ\nい", "\"え\"\\"], [new Rect(0, 0, 1, 1), new Rect(0, 0, 1, 1)], 1.0);

        Assert.EndsWith("[{\"id\":\"1\",\"jp\":\"あ い\",\"box\":[0,0,1,1]},{\"id\":\"2\",\"jp\":\"\\\"え\\\"\\\\\",\"box\":[0,0,1,1]}]", text);
    }

    [Fact]
    public void User_PairsWithLineBreaks_OneLineEach()
    {
        var cx = NoContext with { Pairs = [("あ\nい", "아\n이")] };

        var text = DialoguePrompt.User(cx, ["a"], [new Rect(0, 0, 1, 1)], 1.0);

        Assert.Contains("\nあ い => 아 이\n", text);
    }

    [Fact]
    public void User_NotesOverTheLimit_Cut()
    {
        var cx = NoContext with { Notes = new string('가', TranslateGuide.MaxNotesChars + 5) };

        var text = DialoguePrompt.User(cx, ["a"], [new Rect(0, 0, 1, 1)], 1.0);

        Assert.Contains("\n" + new string('가', TranslateGuide.MaxNotesChars) + "\n", text);
        Assert.DoesNotContain(new string('가', TranslateGuide.MaxNotesChars + 1), text);
    }

    [Fact]
    public void Schema_ForTwoLines_IsTheMeasuredSchema()
    {
        var want = JsonNode.Parse(Golden("schema_2.json"));

        var schema = DialoguePrompt.Schema(2);

        Assert.True(JsonNode.DeepEquals(want, schema), schema.ToJsonString());
    }

    [Fact]
    public void Schema_ForThreeLines_PinsIdsAndCounts()
    {
        var lines = DialoguePrompt.Schema(3)["properties"]!["lines"]!;

        Assert.Equal(3, (int)lines["minItems"]!);
        Assert.Equal(3, (int)lines["maxItems"]!);
        Assert.Equal(["1", "2", "3"], lines["items"]!["properties"]!["id"]!["enum"]!.AsArray().Select(n => (string)n!));
    }
}
