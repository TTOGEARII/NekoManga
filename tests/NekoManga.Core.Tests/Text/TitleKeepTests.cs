using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>번역기가 보낼 제목을 비켜 두는 고르기·블록 고리의 갈래·늦은 단계에 알릴 자리·돌려줄 후보 — 모델 없이 되는 순수 함수로 봄</summary>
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
        // 풍선 밖 효과음 꼴로 빠진 글 · 제목 로고 규칙이 그대로 둔 큰 글 · 원문 언어가 아니라 빠진 글 (번역할 블록은 아님)
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(100, 1500, 400, 1700, "ドドド"), B(800, 1500, 900, 1700, "変態"), B(600, 600, 700, 700, "なに")],
            [BlockFate.Drop, BlockFate.AsDrawn, BlockFate.Translate],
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
            [BlockFate.AsDrawn, BlockFate.Drop],
            [B(500, 420, 950, 450, "presented by どじろー")]);

        Assert.Equal([new ArtBlock(new Rect(100, 1500, 300, 200), "ドドド", "drop")], texts.Art);
    }

    [Fact]
    public void ClassifyBlocks_WholePage_KeepsEveryBlock()
    {
        // 제목 쪽을 통째로 비켜 두면 풍선 안 대사·그대로 둘 글·효과음 자리의 글도 원문 그대로 — 고른 묶음의 구성원만 보낼 제목
        var fates = EmbeddedTranslator.ClassifyBlocks(
            [B(100, 100, 400, 300, "有料"), B(600, 600, 700, 700, "なに"), B(100, 150, 300, 250, "少女"), B(200, 1500, 500, 1700, "作者"), B(900, 900, 1000, 1000, "変態")],
            null, Two, new TitleKeep([0], [], WholePage: true), [false, false, false, false, true], [new Rect2d(600, 600, 100, 100)], _ => true);

        Assert.Equal([BlockFate.Title, BlockFate.TitlePage, BlockFate.Title, BlockFate.TitlePage, BlockFate.TitlePage], fates);
    }

    [Fact]
    public void ClassifyBlocks_NotWholePage_DialogueStillTranslated()
    {
        var fates = EmbeddedTranslator.ClassifyBlocks([B(100, 100, 400, 300, "有料"), B(600, 600, 700, 700, "なに"), B(100, 150, 300, 250, "少女")],
            null, Two, new TitleKeep([0], []), [false, false, false], null, _ => true);

        Assert.Equal([BlockFate.Title, BlockFate.Translate, BlockFate.Title], fates);
    }

    [Fact]
    public void TextsOf_WholePage_KeptBlocksOutsideGroupsAreArt()
    {
        // 통째로 비켜 둔 쪽의 묶음 밖 글은 그림 속 글 후보 (창에서 골라 보낼 수 있게), 묶음 구성원은 아님
        var logo = new PageTitles(1400, 2000, [G(0, new Rect(100, 100, 600, 300), [0])]);

        var texts = EmbeddedTranslator.TextsOf(logo, new TitleKeep([], [], WholePage: true),
            [B(100, 100, 700, 400, "有料少女"), B(600, 1600, 900, 1700, "たぬま")],
            [BlockFate.TitlePage, BlockFate.TitlePage], []);

        Assert.Equal([new ArtBlock(new Rect(600, 1600, 300, 100), "たぬま", "title-kept")], texts.Art);
    }

    [Fact]
    public void TextsOf_DropArt_SkipsHandLettered()
    {
        // 떼어 둔 손글씨 획은 그림 속 글이 아님
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(500, 800, 700, 900, "ドン", hand: true), B(100, 1500, 400, 1700, "ドドド")],
            [BlockFate.Drop, BlockFate.Drop], []);

        Assert.Equal([new ArtBlock(new Rect(100, 1500, 300, 200), "ドドド", "drop")], texts.Art);
    }

    [Fact]
    public void TextsOf_Art_SkipsMisreadAndBlank()
    {
        // 지어낸 글(작은 상자에 긴 글)·빈 글은 후보가 아님
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(1000, 1000, 1010, 1010, "あいうえおかきくけこ"), B(800, 1500, 900, 1700, "変態")],
            [BlockFate.AsDrawn, BlockFate.AsDrawn],
            [B(1200, 100, 1210, 110, "12345678"), B(1200, 300, 1300, 400, "  ")]);

        Assert.Equal([new ArtBlock(new Rect(800, 1500, 100, 200), "変態", "title-kept")], texts.Art);
    }

    [Fact]
    public void TextsOf_Art_SkipsPatternReadAsText()
    {
        // 무늬를 가릴 때 무늬를 글로 읽은 블록은 그대로 둔 글이어도, 원문 언어가 아니라 빠진 글이어도 후보가 아님
        (DetectedBlock Box, string Text)[] read = [B(1000, 100, 1300, 350, "★米･氷X米X米*♡X*丈"), B(800, 1500, 900, 1700, "変態")];
        (DetectedBlock Box, string Text)[] rejected = [B(200, 100, 500, 350, "X米*氷★A丈")];
        BlockFate[] fates = [BlockFate.AsDrawn, BlockFate.AsDrawn];

        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None, read, fates, rejected, patterns: true);

        Assert.Equal([new ArtBlock(new Rect(800, 1500, 100, 200), "変態", "title-kept")], texts.Art);
        // 안 가릴 때(일본어 원고)는 전과 같이 셋 다 후보
        Assert.Equal(3, EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None, read, fates, rejected).Art.Count);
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
            [B(0, 0, 24, 6, "あ"), B(100, 0, 123, 6, "あ")], [BlockFate.AsDrawn, BlockFate.AsDrawn], []);

        Assert.Equal([new ArtBlock(new Rect(0, 0, 24, 6), "あ", "title-kept")], texts.Art);
    }

    [Fact]
    public void TextsOf_Art_OnlyAsDrawnAndDropFates()
    {
        // 제목·효과음 자리·정해 준 자리 밖으로 둔 글과 번역할 글은 그림 속 글 후보가 아님
        var texts = EmbeddedTranslator.TextsOf(NoGroup, TitleKeep.None,
            [B(100, 100, 400, 300, "看板"), B(100, 500, 400, 700, "変態"), B(100, 900, 400, 1100, "ドドド"), B(800, 1500, 900, 1700, "なに")],
            [BlockFate.Title, BlockFate.SfxArea, BlockFate.Elsewhere, BlockFate.Translate], []);

        Assert.Empty(texts.Art);
    }

    // ── 블록 고리의 갈래 ──

    /// <summary>1000×1000 쪽의 끝난 제목 자리 (100,100)~(500,300) — 0~1000 값과 px가 같음</summary>
    private static readonly TitleKeep Done = new([], [new Rect2d(100, 100, 400, 200)]);

    /// <summary>1000×1000 쪽의 블록 하나를 앞 갈래로 나눔 — 바꿀 것만 이름으로 줌 (풍선 판정은 안 주면 늘 풍선 밖)</summary>
    private static BlockFate Classify(Rect rect, string text = "あ", IReadOnlyList<Rect>? only = null, bool chosen = false, bool member = false, TitleKeep? keep = null,
        bool asDrawn = false, IReadOnlyList<Rect2d>? sfx = null, Func<Rect, bool>? inBubble = null)
    {
        var k = keep ?? TitleKeep.None;
        return EmbeddedTranslator.ClassifyBlock(rect, text, only, chosen, member, EmbeddedTranslator.KeepRegionsPx(k, 1000, 1000), k, asDrawn, sfx, inBubble ?? (_ => false));
    }

    [Fact]
    public void ClassifyBlock_NothingApplies_Translate() =>
        Assert.Equal(BlockFate.Translate, Classify(new Rect(600, 600, 100, 50), keep: Done, sfx: [new Rect2d(0, 0, 100, 100)]));

    [Fact]
    public void ClassifyBlock_OutsideOnly_ElsewhereBeforeEverything()
    {
        // 정해 준 자리 밖이면 다른 갈래보다 먼저 — 그 안이면 앞 갈래를 그대로 봄
        IReadOnlyList<Rect> only = [new Rect(0, 0, 100, 100)];

        Assert.Equal(BlockFate.Elsewhere, Classify(new Rect(150, 150, 100, 50), only: only, chosen: true, keep: Done, asDrawn: true));
        Assert.Equal(BlockFate.Translate, Classify(new Rect(10, 10, 50, 50), only: only));
    }

    [Fact]
    public void ClassifyBlock_ChosenMember_TitleBeforeAsDrawnAndSfx() =>
        Assert.Equal(BlockFate.Title, Classify(new Rect(600, 600, 100, 50), chosen: true, asDrawn: true, sfx: [new Rect2d(0, 0, 1000, 1000)]));

    [Fact]
    public void ClassifyBlock_UnderFinishedRegion_Title()
    {
        // 끝난 제목 자리에 0.7 넘게 덮인 블록은 원문 그대로 (그대로 둘 글보다 먼저) — 반쯤 덮이면 번역
        Assert.Equal(BlockFate.Title, Classify(new Rect(150, 150, 100, 50), keep: Done, asDrawn: true));
        Assert.Equal(BlockFate.Translate, Classify(new Rect(450, 150, 100, 50), keep: Done));
    }

    [Fact]
    public void ClassifyBlock_HiddenDialogueUnderFinished_Translate()
    {
        // 창에서 보낸 결과가 숨긴 대사는 끝난 자리 아래여도 번역 (러너가 다시 숨김)
        var keep = Done with { Hidden = (_, text) => text == "あ" };

        Assert.Equal(BlockFate.Translate, Classify(new Rect(150, 150, 100, 50), "あ", keep: keep));
        Assert.Equal(BlockFate.Title, Classify(new Rect(150, 150, 100, 50), "い", keep: keep));
    }

    [Fact]
    public void ClassifyBlock_InBubbleUnderFinished_Translate()
    {
        // 끝난 제목 자리 아래여도 묶음 밖의 풍선 안 글은 대사라 번역 — 풍선 밖이면 원문 그대로
        var rect = new Rect(150, 150, 100, 50);

        Assert.Equal(BlockFate.Translate, Classify(rect, keep: Done, inBubble: r => r == rect));
        Assert.Equal(BlockFate.Title, Classify(rect, keep: Done, inBubble: _ => false));
    }

    [Fact]
    public void ClassifyBlock_InBubbleGroupMemberUnderFinished_Title()
    {
        // 끝난 제목 자리 아래의 묶음 구성원은 풍선 안으로 보여도 원문 그대로 (줄의 씨앗 말고는 풍선 판정을 안 받은 제목 조각) — 묶음 밖이거나 끝난 자리 밖이면 번역
        var rect = new Rect(150, 150, 100, 50);

        Assert.Equal(BlockFate.Title, Classify(rect, member: true, keep: Done, inBubble: _ => true));
        Assert.Equal(BlockFate.Translate, Classify(rect, keep: Done, inBubble: _ => true));
        Assert.Equal(BlockFate.Translate, Classify(new Rect(600, 600, 100, 50), member: true, keep: Done, inBubble: _ => true));
    }

    [Fact]
    public void ClassifyBlock_AsksBubbleOnlyUnderFinished()
    {
        // 풍선 판정(그림 분석)은 끝난 제목 자리 아래의 묶음 밖 블록만 물음 — 다른 블록·보낼 묶음의 구성원·끝난 자리 아래의 묶음 구성원은 안 물음
        var asked = new List<Rect>();
        bool Ask(Rect r) { asked.Add(r); return false; }

        Classify(new Rect(600, 600, 100, 50), keep: Done, inBubble: Ask);
        Classify(new Rect(150, 150, 100, 50), chosen: true, keep: Done, inBubble: Ask);
        Classify(new Rect(160, 160, 100, 50), keep: Done, inBubble: Ask);
        Classify(new Rect(170, 170, 100, 50), member: true, keep: Done, inBubble: Ask);

        Assert.Equal([new Rect(160, 160, 100, 50)], asked);
    }

    [Fact]
    public void ClassifyBlock_AsDrawn_BeforeSfx() =>
        Assert.Equal(BlockFate.AsDrawn, Classify(new Rect(600, 600, 100, 50), asDrawn: true, sfx: [new Rect2d(0, 0, 1000, 1000)]));

    [Fact]
    public void ClassifyBlock_UnderSfxRegion_SfxArea()
    {
        // 효과음 자리에 0.7 넘게 덮인 블록 — 반쯤 덮이면 번역
        IReadOnlyList<Rect2d> sfx = [new Rect2d(500, 500, 200, 200)];

        Assert.Equal(BlockFate.SfxArea, Classify(new Rect(550, 550, 100, 50), sfx: sfx));
        Assert.Equal(BlockFate.Translate, Classify(new Rect(650, 550, 100, 50), sfx: sfx));
    }

    [Fact]
    public void ClassifyBlocks_TitleBlocksOfThePage()
    {
        // 고른 묶음의 구성원은 어디서든 원문 · 끝난 자리 아래의 묶음 구성원은 풍선 안으로 보여도 원문 · 끝난 자리 아래의 묶음 밖 글은 풍선 안이면 번역, 밖이면 원문
        var titles = new PageTitles(1000, 1000, [G(0, new Rect(600, 100, 100, 50), [0]), G(1, new Rect(150, 550, 250, 50), [1, 2])]);
        var keep = new TitleKeep([0], [new Rect2d(100, 500, 400, 200)]);
        (DetectedBlock Box, string Text)[] read =
        [
            B(600, 100, 700, 150, "看板"), B(150, 550, 250, 600, "有料"), B(300, 550, 400, 600, "少女"),
            B(150, 620, 250, 680, "ふきだし"), B(300, 620, 400, 680, "せつめい"), B(600, 600, 700, 650, "なに"),
        ];
        List<Rect> bubbles = [new Rect(300, 550, 100, 50), new Rect(150, 620, 100, 60)];

        var fates = EmbeddedTranslator.ClassifyBlocks(read, null, titles, keep, new bool[read.Length], null, bubbles.Contains);

        Assert.Equal([BlockFate.Title, BlockFate.Title, BlockFate.Title, BlockFate.Translate, BlockFate.Title, BlockFate.Translate], fates);
    }

    [Fact]
    public void ClassifyBlocks_NoTitles_OtherFatesByBlock()
    {
        // 묶음을 안 찾은 쪽은 정해 준 자리 밖·그대로 둘 글·효과음 자리만 블록마다 봄
        (DetectedBlock Box, string Text)[] read = [B(10, 10, 60, 60, "あ"), B(200, 200, 300, 250, "い"), B(500, 500, 600, 550, "う"), B(700, 700, 800, 750, "え")];

        var fates = EmbeddedTranslator.ClassifyBlocks(read, [new Rect(150, 150, 850, 850)], null, TitleKeep.None, [false, true, false, false],
            [new Rect2d(450, 450, 200, 150)], _ => false);

        Assert.Equal([BlockFate.Elsewhere, BlockFate.AsDrawn, BlockFate.SfxArea, BlockFate.Translate], fates);
    }

    [Fact]
    public void KeptPlaces_TitleRejectedFirst_ThenReadBlocksNotTranslated()
    {
        // 고른 묶음의 빠진 블록·끝난 자리에 덮인 빠진 블록 다음에 번역하지 않는 읽은 블록 (블록 차례) — 번역할 블록은 안 듦
        var titles = new PageTitles(1000, 1000, [G(0, new Rect(100, 50, 700, 200), [], [0])]);
        var keep = new TitleKeep([0], [new Rect2d(0, 500, 100, 100)]);
        (DetectedBlock Box, string Text)[] read =
        [
            B(600, 600, 700, 650, "あ"), B(100, 700, 200, 750, "い"), B(300, 700, 400, 750, "う"),
            B(500, 700, 600, 750, "え"), B(700, 700, 800, 750, "お"), B(100, 800, 200, 850, "か"),
        ];
        BlockFate[] fates = [BlockFate.Translate, BlockFate.Elsewhere, BlockFate.Title, BlockFate.AsDrawn, BlockFate.SfxArea, BlockFate.Drop];

        var kept = EmbeddedTranslator.KeptPlaces(read, fates, titles, keep,
            [B(600, 100, 700, 150, "presented by どじろー"), B(600, 300, 700, 350, "STUDIO"), B(10, 510, 90, 590, "No.236")]);

        Assert.Equal([new Rect(600, 100, 100, 50), new Rect(10, 510, 80, 80),
            new Rect(100, 700, 100, 50), new Rect(300, 700, 100, 50), new Rect(500, 700, 100, 50), new Rect(700, 700, 100, 50), new Rect(100, 800, 100, 50)], kept);
    }

    [Fact]
    public void KeptPlaces_NoTitles_ReadBlocksOnly()
    {
        // 묶음을 안 찾은 쪽은 빠진 블록의 자리를 안 남김
        var kept = EmbeddedTranslator.KeptPlaces([B(100, 100, 200, 150, "あ"), B(300, 100, 400, 150, "い")], [BlockFate.Translate, BlockFate.Drop], null, TitleKeep.None,
            [B(600, 100, 700, 150, "STUDIO")]);

        Assert.Equal([new Rect(300, 100, 100, 50)], kept);
    }

    [Fact]
    public void LateKnown_AddsChosenGroupAndFinishedAreas()
    {
        // 늦은 단계가 아는 자리 = 블록 자리 + 감지기 상자 + 고른 묶음 상자 + 끝난 자리를 바깥으로 덮는 px 상자
        var known = EmbeddedTranslator.LateKnown([new Rect(1, 2, 3, 4)], [new Rect(5, 6, 7, 8)], Two, new TitleKeep([1], [new Rect2d(10.5, 20.25, 30, 40)]));

        Assert.Equal([new Rect(1, 2, 3, 4), new Rect(5, 6, 7, 8), new Rect(200, 1500, 300, 200), new Rect(14, 40, 43, 81)], known);
    }

    [Fact]
    public void LateKnown_NoTitles_BlocksAndDetectedOnly() =>
        Assert.Equal([new Rect(1, 2, 3, 4), new Rect(5, 6, 7, 8)], EmbeddedTranslator.LateKnown([new Rect(1, 2, 3, 4)], [new Rect(5, 6, 7, 8)], null, TitleKeep.None));

    [Fact]
    public void SplitRead_SourceToBlocks_OthersRejected_BlankDropped()
    {
        // 원문 언어 글은 번역할 블록, 원문 언어 글자가 없는 글은 빠진 블록 (제목 묶음·그림 속 글 후보로만), 빈 글은 버림 — 차례는 그대로
        DetectedBlock[] readable = [.. Enumerable.Range(0, 5).Select(i => new DetectedBlock(i * 100, 0, i * 100 + 50, 50, 0.9f, true, false))];

        var (blocks, rejected) = EmbeddedTranslator.SplitRead(readable, ["あいう", "  ", "ABC STUDIO", "", "漢字"], "ja");

        Assert.Equal([(readable[0], "あいう"), (readable[4], "漢字")], blocks);
        Assert.Equal([(readable[2], "ABC STUDIO")], rejected);
    }
}
