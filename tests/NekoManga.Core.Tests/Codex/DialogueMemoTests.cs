using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>작업 동안 쌓는 대사 문맥 — 이 쪽 글에 나온 용어만, 같은 인물의 말씨는 새것으로, 같은 쪽을 다시 물어도 요약은 하나</summary>
public class DialogueMemoTests
{
    private static readonly (string Source, string Target)[] NoGlossary = [];

    private static DialogueResult Answer(string scene = "", DialogueTerm[]? terms = null, DialogueVoice[]? voices = null, string[]? reads = null) =>
        new(["번역"], [false], reads ?? [""], scene, terms ?? [], voices ?? []);

    /// <summary>n번째 쪽: 그 쪽에만 나오는 이름 하나를 용어로 답함</summary>
    private static void TakeNamedPage(DialogueMemo memo, int n) =>
        memo.Take(Answer(terms: [new DialogueTerm($"<{n}>", $"이름{n}", "")]), [$"<{n}> が来た"], NoGlossary);

    [Fact]
    public void Take_TermSeenInThePageText_Kept()
    {
        var memo = new DialogueMemo();

        memo.Take(Answer(terms: [new DialogueTerm("ユキ", "유키", "주인공")]), ["ユキちゃん、おはよう"], NoGlossary);

        Assert.Equal([new DialogueTerm("ユキ", "유키", "주인공")], memo.TermsFor(["다음 쪽"]));
    }

    [Fact]
    public void Take_TermSeenOnlyInWhatTheModelRead_Kept()
    {
        // 글자 읽기가 틀린 이름을 모델이 그림에서 바로 읽은 경우
        var memo = new DialogueMemo();

        memo.Take(Answer(terms: [new DialogueTerm("ユキ", "유키", "")], reads: ["ユキちゃん"]), ["ユ千ちゃん"], NoGlossary);

        Assert.Single(memo.TermsFor([]));
    }

    [Fact]
    public void Take_TermNotInThePageText_Dropped()
    {
        // 이 쪽 글에 없는 낱말은 모델이 지어낸 것일 수 있어 안 쌓음
        var memo = new DialogueMemo();

        memo.Take(Answer(terms: [new DialogueTerm("ミカ", "미카", "")]), ["おはよう"], NoGlossary);

        Assert.Empty(memo.TermsFor([]));
    }

    [Fact]
    public void Take_TermInTheUsersGlossary_Dropped()
    {
        // 사용자가 정한 번역이 있는 원문은 모델의 후보로 덮지 않음
        var memo = new DialogueMemo();

        memo.Take(Answer(terms: [new DialogueTerm("ユキ", "유끼", "")]), ["ユキ"], [("ユキ", "유키 님")]);

        Assert.Empty(memo.TermsFor([]));
    }

    [Fact]
    public void Take_SameTermAgain_FirstSpellingStays()
    {
        var memo = new DialogueMemo();
        memo.Take(Answer(terms: [new DialogueTerm("ユキ", "유키", "")]), ["ユキ"], NoGlossary);

        memo.Take(Answer(terms: [new DialogueTerm("ユキ", "유끼", "다른 표기")]), ["ユキは?"], NoGlossary);

        Assert.Equal([new DialogueTerm("ユキ", "유키", "")], memo.TermsFor([]));
    }

    [Fact]
    public void Take_VoiceForTheSameCharacter_Replaced()
    {
        var memo = new DialogueMemo();
        memo.Take(Answer(voices: [new DialogueVoice("유키", "반말"), new DialogueVoice("미카", "존댓말")]), ["a"], NoGlossary);

        memo.Take(Answer(voices: [new DialogueVoice("유키", "선배에게만 존댓말")]), ["b"], NoGlossary);

        Assert.Equal([new DialogueVoice("미카", "존댓말"), new DialogueVoice("유키", "선배에게만 존댓말")], memo.Voices);
    }

    [Fact]
    public void Take_SamePageAskedTwice_OneScene()
    {
        // 줄 검사에 걸려 같은 쪽을 다시 물으면 요약은 새것 하나만 남음
        var memo = new DialogueMemo();
        memo.Take(Answer("앞 쪽"), ["前"], NoGlossary);
        memo.Take(Answer("처음 답"), ["一", "二"], NoGlossary);

        memo.Take(Answer("다시 물은 답"), ["一", "二"], NoGlossary);

        Assert.Equal(["앞 쪽", "다시 물은 답"], memo.Scenes);
    }

    [Fact]
    public void Take_SamePageAskedTwice_SecondAnswerWithoutScene_KeepsTheFirst()
    {
        var memo = new DialogueMemo();
        memo.Take(Answer("처음 답"), ["一"], NoGlossary);

        memo.Take(Answer(""), ["一"], NoGlossary);

        Assert.Equal(["처음 답"], memo.Scenes);
    }


    [Fact]
    public void Take_SamePageAskedTwice_FirstAnswerWithoutScene_DoesNotReplaceAnEarlierPage()
    {
        var memo = new DialogueMemo();
        memo.Take(Answer("앞 쪽"), ["前"], NoGlossary);
        memo.Take(Answer(""), ["一"], NoGlossary);

        memo.Take(Answer("다시 물은 답"), ["一"], NoGlossary);

        Assert.Equal(["앞 쪽", "다시 물은 답"], memo.Scenes);
    }

    [Fact]
    public void Take_SamePageAskedThreeTimes_StillOneScene()
    {
        var memo = new DialogueMemo();
        memo.Take(Answer("처음 답"), ["一"], NoGlossary);
        memo.Take(Answer(""), ["一"], NoGlossary);

        memo.Take(Answer("셋째 답"), ["一"], NoGlossary);

        Assert.Equal(["셋째 답"], memo.Scenes);
    }

    [Fact]
    public void Take_EmptyScene_NotAdded()
    {
        var memo = new DialogueMemo();

        memo.Take(Answer(""), ["一"], NoGlossary);

        Assert.Empty(memo.Scenes);
    }

    [Fact]
    public void Scenes_MoreThanFourPages_LatestFourOldestFirst()
    {
        var memo = new DialogueMemo();

        for (int n = 1; n <= 6; n++) memo.Take(Answer($"요약{n}"), [$"쪽{n}"], NoGlossary);

        Assert.Equal(["요약3", "요약4", "요약5", "요약6"], memo.Scenes);
    }

    [Fact]
    public void TermsFor_TermsOfThisPageFirst()
    {
        var memo = new DialogueMemo();
        TakeNamedPage(memo, 1);
        TakeNamedPage(memo, 2);
        TakeNamedPage(memo, 3);

        var terms = memo.TermsFor(["ねえ <2> ってば", "<3>"]);

        Assert.Equal(["<2>", "<3>", "<1>"], terms.Select(t => t.Src));
    }

    [Fact]
    public void TermsFor_MoreThanSixty_ThisPagesTermSurvivesTheCut()
    {
        var memo = new DialogueMemo();
        for (int n = 1; n <= 70; n++) TakeNamedPage(memo, n);

        var terms = memo.TermsFor(["<65> だよ"]);

        Assert.Equal(60, terms.Count);
        Assert.Equal("<65>", terms[0].Src);
        Assert.Equal(["<1>", "<2>"], terms.Skip(1).Take(2).Select(t => t.Src));
    }

    [Fact]
    public void Take_MoreThanTwoHundredTerms_OldestDropped()
    {
        var memo = new DialogueMemo();

        for (int n = 1; n <= 205; n++) TakeNamedPage(memo, n);

        // 처음 다섯은 밀려나 그 쪽의 글이 다시 와도 없음
        Assert.DoesNotContain("<5>", memo.TermsFor(["<5>"]).Select(t => t.Src));
        Assert.Equal("<6>", memo.TermsFor(["<6>"])[0].Src);
    }

    [Fact]
    public void Voices_MoreThanTwelve_LatestTwelve()
    {
        var memo = new DialogueMemo();

        for (int n = 1; n <= 15; n++) memo.Take(Answer(voices: [new DialogueVoice($"인물{n}", "반말")]), [$"쪽{n}"], NoGlossary);

        Assert.Equal(Enumerable.Range(4, 12).Select(n => $"인물{n}"), memo.Voices.Select(v => v.Who));
    }
}
