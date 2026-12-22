using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>번역기가 보낼 제목을 비켜 두는 고르기·늦은 단계에 알릴 자리·돌려줄 후보 — 모델 없이 되는 순수 함수만 (블록 고리는 작업 17·18의 실제 모델 확인)</summary>
public class TitleKeepTests
{
    private static (DetectedBlock Box, string Text) B(int x1, int y1, int x2, int y2, string text, bool hand = false) =>
        (new DetectedBlock(x1, y1, x2, y2, 0.9f, true, hand), text);

    private static TitleGroup G(int id, Rect box, int[] members, int[]? extras = null) => new(id, box, members, extras ?? [], [], "", true);

    /// <summary>1400×2000 쪽의 묶음 둘 — 0번 = 읽은 블록 0·2, 1번 = 읽은 블록 3</summary>
    private static readonly PageTitles Two = new(1400, 2000, [G(0, new Rect(100, 100, 600, 300), [0, 2]), G(1, new Rect(200, 1500, 300, 200), [3])]);

    /// <summary>묶음 없는 1400×2000 쪽</summary>
    private static readonly PageTitles NoGroup = new(1400, 2000, []);

    [Fact]
    public void TitleKeepMask_MarksMembersOfChosenGroups()
    {
        Assert.Equal([true, false, true, false, false], EmbeddedTranslator.TitleKeepMask(Two, new TitleKeep([0], []), 5));
        Assert.Equal([false, false, false, true, false], EmbeddedTranslator.TitleKeepMask(Two, new TitleKeep([1], []), 5));
        Assert.Equal([true, false, true, true, false], EmbeddedTranslator.TitleKeepMask(Two, new TitleKeep([1, 0], []), 5));
    }

    [Fact]
    public void TitleKeepMask_NoneChosen_AllFalse()
    {
        Assert.Equal(new bool[5], EmbeddedTranslator.TitleKeepMask(Two, TitleKeep.None, 5));
        // 끝난 제목 자리만 있으면 구성원은 안 고름 (자리는 고리가 따로 봄)
        Assert.Equal(new bool[5], EmbeddedTranslator.TitleKeepMask(Two, new TitleKeep([], [new Rect2d(0, 0, 1000, 1000)]), 5));
    }

    [Fact]
    public void TitleKeepMask_IdNotOnPage_Ignored() =>
        Assert.Equal(new bool[5], EmbeddedTranslator.TitleKeepMask(Two, new TitleKeep([2, -1], []), 5));

    [Fact]
    public void KeepRegionsPx_LikeSfxRegions()
    {
        // 끝난 제목 자리(0~1000)를 효과음 자리처럼 축마다 따로 쪽 px로 (반올림 없음)
        var px = EmbeddedTranslator.KeepRegionsPx(new TitleKeep([], [new Rect2d(100, 250, 500, 100), new Rect2d(0, 500, 1000, 500)]), 1200, 800);

        Assert.Equal([new Rect2d(120, 200, 600, 80), new Rect2d(0, 400, 1200, 400)], px);
    }

    [Fact]
    public void KeepRegionsPx_NoRegions_Null() =>
        Assert.Null(EmbeddedTranslator.KeepRegionsPx(new TitleKeep([0], []), 1200, 800));

    [Fact]
    public void KeptTitleAreas_ChosenGroupBoxesAndFinishedRegions()
    {
        // 고른 묶음의 상자 + 끝난 제목 자리를 바깥쪽으로 덮는 px 상자 (쪽 1400×2000 → 14.7, 40.5, 42, 80)
        var areas = EmbeddedTranslator.KeptTitleAreas(Two, new TitleKeep([1], [new Rect2d(10.5, 20.25, 30, 40)]));

        Assert.Equal([new Rect(200, 1500, 300, 200), new Rect(14, 40, 43, 81)], areas);
    }

    [Fact]
    public void KeptTitleAreas_NothingKept_Empty() =>
        Assert.Empty(EmbeddedTranslator.KeptTitleAreas(Two, TitleKeep.None));

    [Fact]
    public void KeptRejected_ChosenExtrasAndFinishedRegions()
    {
        // 원문 언어가 아니라 빠진 블록 중 고른 묶음의 Extras와 끝난 제목 자리에 덮인 것(효과음 자리와 같은 0.7)만 그대로 둘 자리
        var titles = new PageTitles(1000, 1000, [G(0, new Rect(100, 50, 700, 200), [], [0]), G(1, new Rect(100, 250, 700, 150), [], [1])]);

        var kept = EmbeddedTranslator.KeptRejected(titles, new TitleKeep([0], [new Rect2d(0, 500, 100, 100)]),
            [B(600, 100, 700, 150, "presented by どじろー"), B(600, 300, 700, 350, "STUDIO"), B(10, 510, 90, 590, "No.236"), B(80, 510, 120, 590, "ABC")]);

        Assert.Equal([new Rect(600, 100, 100, 50), new Rect(10, 510, 80, 80)], kept);
    }

    [Fact]
    public void KeptRejected_NothingKept_Empty() =>
        Assert.Empty(EmbeddedTranslator.KeptRejected(new PageTitles(1000, 1000, [G(0, new Rect(100, 50, 700, 200), [], [0])]), TitleKeep.None,
            [B(600, 100, 700, 150, "presented by どじろー")]));

    [Fact]
    public void TextsOf_Kept_ChosenGroupsOnThePage()
    {
        var texts = EmbeddedTranslator.TextsOf(Two, new TitleKeep([1, 9], []), [], [], []);

        Assert.Same(Two, texts.Titles);
        Assert.Equal([1], texts.Kept);
    }

    [Fact]
    public void TextsOf_Art_ByReason()
    {
        // 풍선 밖 효과음 꼴로 빠진 글 · 제목 로고 규칙이 그대로 둔 큰 글 · 원문 언어가 아니라 빠진 글 (까닭 없는 블록은 아님)
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(100, 1500, 400, 1700, "ドドド"), B(800, 1500, 900, 1700, "変態"), B(600, 600, 700, 700, "なに")],
            [ArtBlock.Drop, ArtBlock.TitleKept, null],
            [B(100, 1800, 500, 1850, "ABC STUDIO")]);

        Assert.Equal([new ArtBlock(new Rect(100, 1500, 300, 200), "ドドド", "drop"), new ArtBlock(new Rect(800, 1500, 100, 200), "変態", "title-kept"),
            new ArtBlock(new Rect(100, 1800, 400, 50), "ABC STUDIO", "not-source")], texts.Art);
    }

    [Fact]
    public void TextsOf_Art_SkipsTitleGroupBlocks()
    {
        // 묶음에 든 블록은 고르지 않은 묶음이어도 그림 속 글이 아님 — 읽은 구성원도 빠진 블록(Extras)도
        var logo = new PageTitles(1400, 2000, [G(0, new Rect(100, 100, 850, 350), [0], [0])]);

        var texts = EmbeddedTranslator.TextsOf(logo, TitleKeep.None,
            [B(100, 100, 700, 400, "有料少女"), B(100, 1500, 400, 1700, "ドドド")],
            [ArtBlock.TitleKept, ArtBlock.Drop],
            [B(500, 420, 950, 450, "presented by どじろー")]);

        Assert.Equal([new ArtBlock(new Rect(100, 1500, 300, 200), "ドドド", "drop")], texts.Art);
    }

    [Fact]
    public void TextsOf_DropArt_SkipsHandLettered()
    {
        // 떼어 둔 손글씨 획은 그림 속 글이 아님
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(500, 800, 700, 900, "ドン", hand: true), B(100, 1500, 400, 1700, "ドドド")],
            [ArtBlock.Drop, ArtBlock.Drop], []);

        Assert.Equal([new ArtBlock(new Rect(100, 1500, 300, 200), "ドドド", "drop")], texts.Art);
    }

    [Fact]
    public void TextsOf_Art_SkipsMisreadAndBlank()
    {
        // 지어낸 글(작은 상자에 긴 글)·빈 글은 후보가 아님
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(1000, 1000, 1010, 1010, "あいうえおかきくけこ"), B(800, 1500, 900, 1700, "変態")],
            [ArtBlock.TitleKept, ArtBlock.TitleKept],
            [B(1200, 100, 1210, 110, "12345678"), B(1200, 300, 1300, 400, "  ")]);

        Assert.Equal([new ArtBlock(new Rect(800, 1500, 100, 200), "変態", "title-kept")], texts.Art);
    }

    [Fact]
    public void TextsOf_NotSource_NeedsLetters()
    {
        // 원문 언어가 아니라 빠진 글 중 글자 없는 잡음(말줄임·하트·쪽 번호)은 큰 상자여도 후보가 아님 — 영어 글·가나 작가 표기는 남음
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None, [], [],
            [B(100, 100, 120, 160, "……"), B(200, 100, 260, 160, "♡"), B(300, 100, 340, 160, "12"),
             B(400, 100, 700, 150, "STUDIO"), B(400, 200, 700, 240, "どじろー")]);

        Assert.Equal([new ArtBlock(new Rect(400, 100, 300, 50), "STUDIO", "not-source"), new ArtBlock(new Rect(400, 200, 300, 40), "どじろー", "not-source")], texts.Art);
    }

    [Fact]
    public void TextsOf_NotSource_SkipsHandLettered()
    {
        // 떼어 둔 손글씨 획은 원문 언어가 아니라 빠졌어도 후보가 아님
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None, [], [],
            [B(800, 100, 900, 200, "ABC", hand: true), B(400, 100, 700, 150, "STUDIO")]);

        Assert.Equal([new ArtBlock(new Rect(400, 100, 300, 50), "STUDIO", "not-source")], texts.Art);
    }

    [Fact]
    public void TextsOf_Art_TwelvePxIsReadable()
    {
        // 글자 크기 12px부터 읽은 글 (지어낸 글의 바닥과 같음 — 24×6의 한 글자 = 12px, 23×6 = 11.7px)
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(0, 0, 24, 6, "あ"), B(100, 0, 123, 6, "あ")], [ArtBlock.TitleKept, ArtBlock.TitleKept], []);

        Assert.Equal([new ArtBlock(new Rect(0, 0, 24, 6), "あ", "title-kept")], texts.Art);
    }
}
