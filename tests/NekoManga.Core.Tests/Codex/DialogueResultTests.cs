using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>대사 턴의 답 읽기 — 줄은 id대로, 못 쓸 답은 null</summary>
public class DialogueResultTests
{
    private const string Valid = """
        {"lines":[{"id":"1","who":"여학생→남학생, 반말","read":"おはよう","ko":"안녕","kind":"speech"},
                  {"id":"2","who":"문 소리","read":"ガラッ","ko":"드르륵","kind":"sound"}],
         "memo":{"scene":"여학생이 교실에 들어온다","terms":[{"src":"ユキ","ko":"유키","note":"주인공"}],"voices":[{"who":"유키","voice":"반말, 밝음"}]}}
        """;

    [Fact]
    public void Parse_ValidAnswer_LinesByIdAndMemo()
    {
        var r = DialogueResult.Parse(Valid, 2);

        Assert.NotNull(r);
        Assert.Equal(["안녕", "드르륵"], r.Lines);
        Assert.Equal([false, true], r.Sound);
        Assert.Equal(["おはよう", "ガラッ"], r.Reads);
        Assert.Equal("여학생이 교실에 들어온다", r.Scene);
        Assert.Equal([new DialogueTerm("ユキ", "유키", "주인공")], r.Terms);
        Assert.Equal([new DialogueVoice("유키", "반말, 밝음")], r.Voices);
    }

    [Fact]
    public void Parse_IdsOutOfOrder_PlacedById()
    {
        var r = DialogueResult.Parse("""{"lines":[{"id":"2","ko":"둘","kind":"speech"},{"id":"1","ko":"하나","kind":"sound"}]}""", 2);

        Assert.NotNull(r);
        Assert.Equal(["하나", "둘"], r.Lines);
        Assert.Equal([true, false], r.Sound);
    }

    [Fact]
    public void Parse_MissingLine_Null()
    {
        // 세 줄을 물었는데 둘만 옴
        Assert.Null(DialogueResult.Parse(Valid, 3));
    }

    [Fact]
    public void Parse_DuplicateId_Null()
    {
        Assert.Null(DialogueResult.Parse("""{"lines":[{"id":"1","ko":"하나"},{"id":"1","ko":"또 하나"}]}""", 2));
    }

    [Fact]
    public void Parse_UnknownId_Null()
    {
        Assert.Null(DialogueResult.Parse("""{"lines":[{"id":"1","ko":"하나"},{"id":"5","ko":"다섯"}]}""", 2));
    }

    [Theory]
    [InlineData("I'm sorry, but I can't help with that.")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"lines\":\"없음\"}")]
    [InlineData("{\"lines\":[\"하나\"]}")]
    [InlineData("{\"items\":[{\"id\":\"1\",\"ko\":\"하나\"}]}")]
    public void Parse_NotTheAskedShape_Null(string answer)
    {
        Assert.Null(DialogueResult.Parse(answer, 1));
    }

    [Fact]
    public void Parse_LineBreakInKo_OneLine()
    {
        var r = DialogueResult.Parse("{\"lines\":[{\"id\":\"1\",\"ko\":\" 안녕\\n하세요  반가워 \"}]}", 1);

        Assert.NotNull(r);
        Assert.Equal(["안녕 하세요 반가워"], r.Lines);
    }

    [Fact]
    public void Parse_KoNotAString_EmptyLine()
    {
        // 번역 칸이 글이 아니면 빈 줄로 (줄 검사가 걸러 다시 물음)
        var r = DialogueResult.Parse("""{"lines":[{"id":"1","ko":null},{"id":"2"},{"id":"3","ko":"셋"}]}""", 3);

        Assert.NotNull(r);
        Assert.Equal(["", "", "셋"], r.Lines);
        Assert.Equal([false, false, false], r.Sound);
        Assert.Equal(["", "", ""], r.Reads);
    }

    [Fact]
    public void Parse_NoMemo_EmptyMemo()
    {
        var r = DialogueResult.Parse("""{"lines":[{"id":"1","ko":"하나"}]}""", 1);

        Assert.NotNull(r);
        Assert.Equal("", r.Scene);
        Assert.Empty(r.Terms);
        Assert.Empty(r.Voices);
    }

    [Fact]
    public void Parse_MemoEntriesWithEmptyFields_Dropped()
    {
        var r = DialogueResult.Parse("""
            {"lines":[{"id":"1","ko":"하나"}],
             "memo":{"scene":" 두 사람이\n걷는다 ","terms":[{"src":"","ko":"유키","note":""},{"src":"ユキ","ko":" ","note":""},{"src":" ミカ ","ko":" 미카 ","note":null},"x"],
                     "voices":[{"who":"유키","voice":""},{"who":"","voice":"반말"},{"who":" 미카 ","voice":" 존댓말 "},7]}}
            """, 1);

        Assert.NotNull(r);
        Assert.Equal("두 사람이 걷는다", r.Scene);
        Assert.Equal([new DialogueTerm("ミカ", "미카", "")], r.Terms);
        Assert.Equal([new DialogueVoice("미카", "존댓말")], r.Voices);
    }

    [Fact]
    public void Parse_MoreMemoEntriesThanAsked_CutToTheLimit()
    {
        string terms = string.Join(",", Enumerable.Range(1, 20).Select(n => $"{{\"src\":\"s{n}\",\"ko\":\"k{n}\",\"note\":\"\"}}"));
        string voices = string.Join(",", Enumerable.Range(1, 20).Select(n => $"{{\"who\":\"w{n}\",\"voice\":\"v{n}\"}}"));

        var r = DialogueResult.Parse($"{{\"lines\":[{{\"id\":\"1\",\"ko\":\"하나\"}}],\"memo\":{{\"scene\":\"\",\"terms\":[{terms}],\"voices\":[{voices}]}}}}", 1);

        Assert.NotNull(r);
        Assert.Equal(12, r.Terms.Count);
        Assert.Equal("s12", r.Terms[^1].Src);
        Assert.Equal(8, r.Voices.Count);
        Assert.Equal("w8", r.Voices[^1].Who);
    }


    [Fact]
    public void Parse_DuplicateKeysInALine_Null()
    {
        // 같은 칸이 두 번 든 답은 읽다가 던지지 않고 못 쓸 답으로
        Assert.Null(DialogueResult.Parse("{\"lines\":[{\"id\":\"1\",\"id\":\"1\",\"ko\":\"하나\"}]}", 1));
        Assert.Null(DialogueResult.Parse("{\"lines\":[{\"id\":\"1\",\"ko\":\"하나\"}],\"lines\":[]}", 1));
    }

    [Fact]
    public void Parse_EveryLineEmpty_Null()
    {
        // 줄이 다 빈 답은 답을 안 준 것 (고른 번역기로 넘김). 일부만 비면 줄 검사가 다시 물음
        Assert.Null(DialogueResult.Parse("{\"lines\":[{\"id\":\"1\",\"ko\":\"\"},{\"id\":\"2\",\"ko\":\"  \"}]}", 2));
        Assert.NotNull(DialogueResult.Parse("{\"lines\":[{\"id\":\"1\",\"ko\":\"\"},{\"id\":\"2\",\"ko\":\"둘\"}]}", 2));
    }

    [Fact]
    public void Parse_LongMemoTexts_CutOrDropped()
    {
        // 다음 쪽마다 다시 실리는 글이라 길이를 묶음: 요약·메모·말씨는 자르고, 너무 긴 이름·용어는 버림
        string longText = new('가', 300);
        string json = """
            {"lines":[{"id":"1","ko":"하나"}],
             "memo":{"scene":"LONG",
                     "terms":[{"src":"ユキ","ko":"유키","note":"LONG"},{"src":"LONG","ko":"긴 원문","note":""},{"src":"ミカ","ko":"LONG","note":""}],
                     "voices":[{"who":"유키","voice":"LONG"},{"who":"LONG","voice":"반말"}]}}
            """.Replace("LONG", longText);

        var r = DialogueResult.Parse(json, 1);

        Assert.NotNull(r);
        Assert.Equal(200, r.Scene.Length);
        Assert.Equal([new DialogueTerm("ユキ", "유키", new string('가', 80))], r.Terms);
        Assert.Equal([new DialogueVoice("유키", new string('가', 80))], r.Voices);
    }
}
