using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.TextTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>늦게 넣는 블록의 규칙(LateBlocks): 풍선 밖 효과음으로 빠지던 목소리 꼴 글과 글 지운 그림에서 다시 찾은 글을 받는 조건,
/// 제 자리 밖은 안 건드리는 합성, 기존 블록의 식자가 달라지면 버리는 견줌</summary>
public class LateBlocksTests
{
    private static AppSettings Arial() => new() { LetterFontFamily = "Arial" };

    [Theory]
    [InlineData("あっ♡", true)]
    [InlineData("はぁ…", true)]
    [InlineData("んっ", true)]
    [InlineData("あん", true)]
    [InlineData("あ〜ん", true)]
    [InlineData("ふー…", true)]
    [InlineData("ひっ", true)]
    [InlineData("んぶ", true)]      // ん + 히라가나 한 글자
    [InlineData("んぎっ", true)]
    [InlineData("ばっ", false)]     // 다른 자음으로 시작하는 소리는 효과음일 수 있음
    [InlineData("ぷ", false)]
    [InlineData("すき", false)]
    [InlineData("あだめ", false)]
    [InlineData("ひゃわっ", false)]
    [InlineData("ドキ", false)]     // 가타카나는 안 봄
    [InlineData("アッ", false)]
    [InlineData("キャッ", false)]
    [InlineData("んバ", false)]
    [InlineData("…♡", false)]       // 알맹이 없음
    [InlineData("", false)]
    public void VoiceLike_HiraganaVowelsNAndHRowOnly(string text, bool expected) =>
        Assert.Equal(expected, LateBlocks.VoiceLike(text));

    [Theory]
    [InlineData(200, 400, true)]    // 짧은 변이 쪽 짧은 변(2000)의 10%
    [InlineData(201, 400, false)]
    [InlineData(600, 150, true)]
    [InlineData(600, 260, false)]
    public void VoiceSized_ShortSideUpToATenthOfThePage(int w, int h, bool expected) =>
        Assert.Equal(expected, LateBlocks.VoiceSized(new Rect(10, 10, w, h), 2000, 3000));

    [Theory]
    [InlineData("はいってるっ♡", 60, 330, true)]       // 세로 기둥의 문장
    [InlineData("はいってるっ♡", 330, 60, false)]      // 가로 글줄 조각(목차·광고·이름표)은 안 받음
    [InlineData("ミノリ【義理の妹】", 60, 330, false)]   // 히라가나가 하나뿐인 이름표
    [InlineData("ズチュッ", 60, 330, false)]            // 효과음
    [InlineData("あっ♡", 60, 330, false)]              // 목소리는 문장이 아님 (목소리 규칙이 따로 봄)
    [InlineData("それとももしかして", 20, 40, false)]    // 글자가 너무 작음 (지어낸 글)
    [InlineData("それともね", 380, 900, false)]          // 글자가 너무 큼 (제목·장식)
    [InlineData("はひふへほほほほ", 60, 330, false)]     // 같은 글자가 길게 이어진 소리 (효과음 꼴)
    public void SentenceLike_VerticalColumnWithEnoughKana(string text, int w, int h, bool expected) =>
        Assert.Equal(expected, LateBlocks.SentenceLike(text, new Rect(100, 100, w, h), 1966, 2880));

    [Fact]
    public void SentenceLike_BlockAsWideAsAFifthOfThePage_IsNotASentence()
    {
        // 글자 크기는 보통인데 블록이 쪽 짧은 변의 20%를 넘음 (쪽을 덮는 장식 글)
        string text = string.Concat(Enumerable.Repeat("それともね", 12));
        Assert.True(LateBlocks.SentenceLike(text, new Rect(100, 100, 390, 2000), 1966, 2880));
        Assert.False(LateBlocks.SentenceLike(text, new Rect(100, 100, 400, 2000), 1966, 2880));
    }

    [Theory]
    [InlineData("앗", "", true)]
    [InlineData("앗", null, true)]
    [InlineData("", "", false)]
    [InlineData("  ", "", false)]
    [InlineData("ん", ReviewMark.Failed, false)]    // 검증에 걸린 답 (원문이 그대로 옴)
    [InlineData("앗", ReviewMark.Filled, false)]    // 다른 번역기로 메운 답 (확인 표시가 붙음)
    public void Usable_OnlyACleanTranslation(string translation, string? mark, bool expected) =>
        Assert.Equal(expected, LateBlocks.Usable(translation, mark));

    [Fact]
    public void Takes_LineMarkedAsSfx_OnlyWhenVoiceShaped()
    {
        // 따로 번역한 줄에 번역기가 효과음 표시를 붙임: 목소리 꼴은 표시와 상관없이 받고 (표시가 돌릴 때마다 달라짐) 문장 꼴은 표시를 따름
        var small = new Rect(100, 100, 60, 150);
        Assert.True(LateBlocks.Takes("あっ♡", small, 1966, 2880, "앗", "", markedSfx: true));
        Assert.False(LateBlocks.Takes("それともね", small, 1966, 2880, "아니면", "", markedSfx: true));
        Assert.True(LateBlocks.Takes("それともね", small, 1966, 2880, "아니면", "", markedSfx: false));
        // 못 쓸 답은 표시가 없어도 안 받음
        Assert.False(LateBlocks.Takes("あっ♡", small, 1966, 2880, "", "", markedSfx: false));
        Assert.False(LateBlocks.Takes("あっ♡", small, 1966, 2880, "앗", ReviewMark.Failed, markedSfx: false));
    }

    [Fact]
    public void Accepts_VoiceTooSmallToBeRealText_IsNotAccepted()
    {
        // 다시 감지가 작은 얼룩을 가나 한 글자로 읽은 경우 (글자 크기 12px 미만): 첫 감지가 거르는 것과 같은 하한
        Assert.False(LateBlocks.Accepts("あ", new Rect(100, 100, 8, 8), 1966, 2880));
        Assert.True(LateBlocks.Accepts("あ", new Rect(100, 100, 30, 30), 1966, 2880));
        Assert.True(LateBlocks.Accepts("あっ♡", new Rect(100, 100, 24, 72), 1966, 2880));    // 글자 셋에 24x72: 글자 크기 24px
    }

    [Fact]
    public void Accepts_VoiceWithinSizeOrSentence()
    {
        Assert.True(LateBlocks.Accepts("あっ♡", new Rect(0, 0, 80, 160), 1966, 2880));
        Assert.False(LateBlocks.Accepts("あっ♡", new Rect(0, 0, 300, 400), 1966, 2880));   // 큰 소리 글씨
        Assert.True(LateBlocks.Accepts("はいってるっ♡", new Rect(0, 0, 60, 330), 1966, 2880));
        Assert.False(LateBlocks.Accepts("ドキン", new Rect(0, 0, 80, 160), 1966, 2880));
    }

    [Theory]
    [InlineData(90, true)]     // 겹친 넓이가 제 넓이의 10%
    [InlineData(95, false)]
    [InlineData(300, false)]
    public void Known_OverlapsATenthOfItsOwnArea(int knownX, bool expected) =>
        Assert.Equal(expected, LateBlocks.Known(new Rect(0, 0, 100, 100), [new Rect(knownX, 0, 100, 100)]));

    [Fact]
    public void Known_AddsUpSeveralSmallOverlaps()
    {
        // 하나하나는 6%지만 합치면 12%: 그 자리들은 지울 때 안 건드리니 글이 반쯤 남음
        var fresh = new Rect(0, 0, 100, 100);
        Assert.False(LateBlocks.Known(fresh, [new Rect(94, 0, 100, 100)]));
        Assert.True(LateBlocks.Known(fresh, [new Rect(94, 0, 100, 100), new Rect(0, 94, 94, 100)]));
    }

    [Fact]
    public void Known_DoesNotCountTheSamePlaceTwice()
    {
        // 블록 상자와 그 블록의 감지기 상자는 거의 같은 자리: 겹친 자리를 두 번 세면 6%가 12%가 됨
        var fresh = new Rect(0, 0, 100, 100);
        Assert.False(LateBlocks.Known(fresh, [new Rect(94, 0, 100, 100), new Rect(94, 0, 100, 100)]));
    }

    [Fact]
    public void StrokesInOthers_ShareOfTheBlocksStrokesInsideOtherBoxes()
    {
        // 블록 (100,100)~(200,200)의 획 100px 중 10px가 옆 블록 상자 안: 그 자리는 늦게 지울 때 안 건드림
        using var mask = new Mat(400, 400, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mask, new Rect(110, 150, 90, 1), Scalar.White, -1);    // 제 자리의 획 90px
        Cv2.Rectangle(mask, new Rect(190, 160, 10, 1), Scalar.White, -1);    // 옆 블록 상자에 걸친 획 10px
        Cv2.Rectangle(mask, new Rect(300, 300, 50, 50), Scalar.White, -1);   // 블록 밖의 획은 안 셈
        var block = new Rect(100, 100, 100, 100);

        Assert.Equal(0, LateBlocks.StrokesInOthers(mask, block, []), 6);
        Assert.Equal(0, LateBlocks.StrokesInOthers(mask, block, [new Rect(250, 100, 100, 100)]), 6);
        Assert.Equal(0.1, LateBlocks.StrokesInOthers(mask, block, [new Rect(190, 155, 100, 100)]), 6);
        // 겹친 남의 상자가 둘이어도 같은 획을 두 번 안 셈
        Assert.Equal(0.1, LateBlocks.StrokesInOthers(mask, block, [new Rect(190, 155, 100, 100), new Rect(190, 155, 50, 50)]), 6);
    }

    [Fact]
    public void StrokesInOthers_NoStrokesOrOutsideThePage_CountsAsAllLost()
    {
        // 획이 없는 블록은 지울 것이 없어 번역을 얹으면 원문 위에 겹침 → 다 걸친 것으로 봄
        using var mask = new Mat(400, 400, MatType.CV_8UC1, Scalar.Black);
        Assert.Equal(1, LateBlocks.StrokesInOthers(mask, new Rect(100, 100, 100, 100), []), 6);
        Assert.Equal(1, LateBlocks.StrokesInOthers(mask, new Rect(500, 500, 100, 100), []), 6);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void Erasable_UpToThreePercentOfStrokesInOtherBoxes(int inside, bool expected)
    {
        using var mask = new Mat(400, 400, MatType.CV_8UC1, Scalar.Black);
        Cv2.Rectangle(mask, new Rect(100, 150, 100 - inside, 1), Scalar.White, -1);
        Cv2.Rectangle(mask, new Rect(200 - inside, 160, inside, 1), Scalar.White, -1);
        Assert.Equal(expected, LateBlocks.Erasable(mask, new Rect(100, 100, 100, 100), [new Rect(200 - inside, 155, 100, 100)]));
    }

    private static TextBlockInfo LetteredAt(Rect r, int late, bool manual = false) =>
        new(r.X, r.Y, r.X + r.Width, r.Y + r.Height, "あっ", "앗", 20, false, "#000000", Late: late, ManualRect: manual);

    [Fact]
    public void CoveredFound_ABoxOverMostOfABlockFoundByTheSecondLook_IsThatBlock()
    {
        // 글만 다시 지울 때 첫 감지가 이번엔 그 글을 잡음: 겹친 자리가 양쪽의 절반 이상이면 그 글
        var column = LetteredAt(new Rect(100, 100, 60, 300), LateBlocks.Found);
        var voice = LetteredAt(new Rect(400, 100, 60, 300), LateBlocks.Voice);
        var ordinary = LetteredAt(new Rect(700, 100, 60, 300), 0);
        TextBlockInfo[] lettered = [ordinary, voice, column];

        Assert.Equal(2, LateBlocks.CoveredFound(new Rect(95, 95, 70, 310), lettered));
        Assert.Equal(-1, LateBlocks.CoveredFound(new Rect(110, 350, 40, 40), lettered));    // 그 블록 안의 조각
        Assert.Equal(-1, LateBlocks.CoveredFound(new Rect(0, 0, 500, 600), lettered));      // 그 블록을 삼킨 큰 상자
        Assert.Equal(-1, LateBlocks.CoveredFound(new Rect(395, 95, 70, 310), lettered));    // 다른 종류의 블록은 안 봄 (제 길이 있음)
        Assert.Equal(-1, LateBlocks.CoveredFound(new Rect(695, 95, 70, 310), lettered));
        // 손으로 옮긴 블록은 자리를 못 믿음
        Assert.Equal(-1, LateBlocks.CoveredFound(new Rect(95, 95, 70, 310), [LetteredAt(new Rect(100, 100, 60, 300), LateBlocks.Found, manual: true)]));
    }

    [Fact]
    public void Reach_BoxGrownByAThirdOrThePad_WhicheverIsWider()
    {
        // 늦은 지우기가 건드릴 수 있는 자리: 획·흰 테는 상자의 1.3배 창이나 상자 둘레 32px 안
        Assert.Equal(new Rect(68, 55, 124, 390), LateBlocks.Reach(new Rect(100, 100, 60, 300), 2000, 3000));
        Assert.Equal(new Rect(0, 0, 92, 82), LateBlocks.Reach(new Rect(0, 0, 60, 50), 2000, 3000));     // 쪽 밖으로는 안 나감
    }

    private static int Lit(Mat mask, Rect r)
    {
        using var roi = new Mat(mask, r);
        return Cv2.CountNonZero(roi);
    }

    [Fact]
    public void LateStrokes_OwnStrokesWithWhatSticksOutOfTheBox_WithoutTheOthers()
    {
        using var page = SolidPage(600, 400);
        using var mask = EmptyMask(page);
        void Stroke(Rect r) { Cv2.Rectangle(page, r, Scalar.Black, -1); Cv2.Rectangle(mask, r, Scalar.White, -1); }
        // 늦은 블록: 상자 (100,100)~(160,220) 안의 획 + 상자 아래로 6px 나간 꼬리 (하트 끝 같은 것, 창 1.15배 안)
        var late = new Rect(100, 100, 60, 120);
        Stroke(new Rect(110, 110, 40, 100));
        Stroke(new Rect(125, 210, 10, 16));
        // 바로 옆의 남의 첫 감지 블록 (그대로 둔 효과음): 획의 왼쪽 끝 2px이 늦은 블록의 지우기 창(x 96~163)에 듦
        var other = new Rect(162, 100, 60, 120);
        Stroke(new Rect(162, 110, 2, 100));
        Stroke(new Rect(170, 110, 40, 100));
        // 본 단계가 이미 지운 블록의 획 조각이 늦은 블록의 창(y 92~228)에 걸침 (마스크에는 남아 있음)
        using var erasedBefore = EmptyMask(page);
        Cv2.Rectangle(mask, new Rect(120, 93, 20, 5), Scalar.White, -1);
        Cv2.Rectangle(erasedBefore, new Rect(120, 93, 20, 5), Scalar.White, -1);
        // 어느 상자에도 안 든 먼 획 (상자로 안 잡힌 효과음)
        Stroke(new Rect(450, 300, 30, 30));

        using var strokes = LateBlocks.LateStrokes(page, [(late, mask)], [other], mask, erasedBefore);

        Assert.Equal(40 * 100 + 10 * 16, Lit(strokes, new Rect(100, 100, 60, 130)));   // 제 획 + 상자 밖으로 나간 꼬리까지
        Assert.Equal(6 * 10, Lit(strokes, new Rect(100, 220, 60, 10)));                // 꼬리의 상자 밖 부분
        Assert.Equal(0, Lit(strokes, other));                                          // 남의 블록 상자 안은 안 건드림 (창에 든 2px도)
        Assert.Equal(0, Lit(strokes, new Rect(120, 93, 20, 5)));                       // 이미 지운 획은 다시 안 지움
        Assert.Equal(0, Lit(strokes, new Rect(440, 290, 50, 50)));                     // 주인 없는 획
        // 남의 블록으로 안 넘기면 창에 든 2px이, 이미 지운 자리 표시가 없으면 그 조각이 지울 획에 듦 (본 단계의 규칙): 빼는 것이 뜻이 있음
        using var none = EmptyMask(page);
        using var loose = LateBlocks.LateStrokes(page, [(late, mask)], [], mask, none);
        Assert.Equal(2 * 100, Lit(loose, new Rect(162, 110, 2, 100)));
        Assert.Equal(20 * 5, Lit(loose, new Rect(120, 93, 20, 5)));
    }

    [Fact]
    public void LateStrokes_ABlockFoundByTheSecondLook_UsesItsOwnMask()
    {
        // 다시 감지해 찾은 블록의 획은 다시 감지한 마스크에만 있음. 그 마스크의 다른 획(첫 감지 블록의 것)은 안 섞임
        using var page = SolidPage(600, 400);
        using var first = EmptyMask(page);
        using var second = EmptyMask(page);
        var voice = new Rect(100, 100, 60, 120);
        Cv2.Rectangle(page, new Rect(110, 110, 40, 100), Scalar.Black, -1);
        Cv2.Rectangle(first, new Rect(110, 110, 40, 100), Scalar.White, -1);
        Cv2.Rectangle(second, new Rect(110, 110, 40, 100), Scalar.White, -1);
        var found = new Rect(300, 100, 60, 120);
        Cv2.Rectangle(page, new Rect(310, 110, 40, 100), Scalar.Black, -1);
        Cv2.Rectangle(second, new Rect(310, 110, 40, 100), Scalar.White, -1);
        using var erasedBefore = EmptyMask(page);

        using var strokes = LateBlocks.LateStrokes(page, [(voice, first), (found, second)], [], first, erasedBefore);

        Assert.Equal(40 * 100, Lit(strokes, voice));
        Assert.Equal(40 * 100, Lit(strokes, found));
        Assert.Equal(2 * 40 * 100, Cv2.CountNonZero(strokes));
    }

    [Fact]
    public void InkCovered_MaskOverTheWholeText_IsAllCovered()
    {
        using var page = SolidPage(400, 400);
        using var mask = EmptyMask(page);
        var box = DrawGlyphs(page, mask, 150, 150, 2, 3);
        DilateLikeDetector(mask);

        var ink = LateBlocks.InkCovered(page, mask, mask, box);
        Assert.True(ink.Covered > 0.99 && ink.InBox > 0.99, $"{ink}");
        // 흰 글도 같게 잼
        using var dark = SolidPage(400, 400, 0);
        using var mask2 = EmptyMask(dark);
        var box2 = DrawGlyphs(dark, mask2, 150, 150, 2, 3, ink: 255);
        DilateLikeDetector(mask2);
        var white = LateBlocks.InkCovered(dark, mask2, mask2, box2);
        Assert.True(white.Covered > 0.99 && white.InBox > 0.99, $"{white}");
    }

    [Fact]
    public void InkCovered_MaskOverHalfOfAStroke_IsAboutHalf()
    {
        // 긴 획 하나의 아래 절반만 마스크에 듦 (다시 감지한 마스크가 손글씨를 반만 잡은 경우): 지워도 위 절반이 남음
        using var page = SolidPage(400, 400);
        using var mask = EmptyMask(page);
        Cv2.Rectangle(page, new Rect(190, 100, 12, 200), Scalar.Black, -1);
        Cv2.Rectangle(mask, new Rect(190, 200, 12, 100), Scalar.White, -1);
        DilateLikeDetector(mask);
        var box = new Rect(180, 100, 32, 200);

        var ink = LateBlocks.InkCovered(page, mask, mask, box);

        Assert.InRange(ink.Covered, 0.45, 0.60);
        Assert.False(LateBlocks.Clean(ink.Covered, ink.InBox, LateBlocks.Voice));
        Assert.False(LateBlocks.Clean(ink.Covered, ink.InBox, LateBlocks.Found));
    }

    [Fact]
    public void InkCovered_InkThatDoesNotTouchTheStrokes_IsNotCounted()
    {
        // 글 바로 아래를 지나는 풍선 테두리·그림 선은 그 글의 먹이 아님 (마스크의 불린 가장자리에는 걸침)
        using var page = SolidPage(400, 400);
        using var mask = EmptyMask(page);
        var box = DrawGlyphs(page, mask, 150, 150, 2, 3);
        DilateLikeDetector(mask);
        Cv2.Rectangle(page, new Rect(100, 202, 200, 2), Scalar.Black, -1);   // 글 아래 끝(y 199)에서 2px 떨어진 가로 선

        var ink = LateBlocks.InkCovered(page, mask, mask, box);
        Assert.True(ink.Covered > 0.99, $"{ink}");
    }

    [Fact]
    public void InkCovered_ASpeckBesideTheText_IsNotTheTextsInk()
    {
        // 글 옆 2px에 떨어져 있는 작은 점(남의 글 조각·그림): 마스크의 불린 가장자리에만 걸침. 글의 먹이 아니라서 남은 글로 안 셈
        using var page = SolidPage(400, 400);
        using var mask = EmptyMask(page);
        DrawGlyphs(page, mask, 150, 150, 2, 3);
        DilateLikeDetector(mask);
        Cv2.Rectangle(page, new Rect(184, 170, 6, 6), Scalar.Black, -1);

        var ink = LateBlocks.InkCovered(page, mask, mask, new Rect(140, 140, 52, 70));
        Assert.True(ink.Covered > 0.99, $"{ink}");
    }

    [Fact]
    public void InkCovered_WhiteStrokeOnBlackHalfCovered_IsAboutHalfToo()
    {
        using var page = SolidPage(400, 400, 0);
        using var mask = EmptyMask(page);
        Cv2.Rectangle(page, new Rect(190, 100, 12, 200), new Scalar(255, 255, 255), -1);
        Cv2.Rectangle(mask, new Rect(190, 200, 12, 100), Scalar.White, -1);
        DilateLikeDetector(mask);

        var ink = LateBlocks.InkCovered(page, mask, mask, new Rect(180, 100, 32, 200));
        Assert.InRange(ink.Covered, 0.45, 0.60);
    }

    [Fact]
    public void InkCovered_ALineThroughTheTextThatRunsOnPastTheWindow_IsNotLeftoverText()
    {
        // 글에 닿은 풍선 테두리·지나가는 선: 글과 한 덩어리지만 창(상자 1.15배) 밖까지 이어져서 남은 글로 안 셈
        using var page = SolidPage(400, 400);
        using var mask = EmptyMask(page);
        var box = DrawGlyphs(page, mask, 150, 150, 2, 3);
        DilateLikeDetector(mask);
        Cv2.Rectangle(page, new Rect(60, 200, 280, 2), Scalar.Black, -1);   // 글 아래 끝에 붙은 긴 가로 선

        var ink = LateBlocks.InkCovered(page, mask, mask, box);

        Assert.True(ink.Covered > 0.99, $"{ink}");
        Assert.True(LateBlocks.Clean(ink.Covered, ink.InBox, LateBlocks.Found));
    }

    [Fact]
    public void InkCovered_InkUnderTheMaskThatWillNotBeErased_IsLeftoverEvenPastTheWindow()
    {
        // 글의 꼬리(하트 끝 같은 것)가 남의 블록 상자에 들어 지울 획에서 빠짐: 감지기 마스크는 덮었으니 글이 맞고, 창 밖까지 이어져도 남은 글로 셈
        using var page = SolidPage(400, 400);
        using var raw = EmptyMask(page);
        using var plan = EmptyMask(page);
        Cv2.Rectangle(page, new Rect(159, 150, 14, 90), Scalar.Black, -1);   // 글 (y 150~199) + 아래로 40px 나간 꼬리
        Cv2.Rectangle(raw, new Rect(159, 150, 14, 90), Scalar.White, -1);
        Cv2.Rectangle(plan, new Rect(159, 150, 14, 50), Scalar.White, -1);
        DilateLikeDetector(raw);
        DilateLikeDetector(plan);

        var ink = LateBlocks.InkCovered(page, plan, raw, new Rect(150, 150, 32, 50));

        Assert.InRange(ink.Covered, 0.55, 0.75);
        Assert.False(LateBlocks.Clean(ink.Covered, ink.InBox, LateBlocks.Voice));
        // 감지기 마스크가 꼬리를 안 덮었으면 (글이 아닌 선) 지나가는 것으로 봄
        var passing = LateBlocks.InkCovered(page, plan, plan, new Rect(150, 150, 32, 50));
        Assert.True(passing.Covered > 0.99, $"{passing}");
    }

    [Fact]
    public void Clean_ABlockFoundByTheSecondLook_MustAlsoBeCoveredInsideItsBox()
    {
        // 다시 감지한 마스크가 놓친 획이 지나가는 선에 닿아 있으면 창 밖까지 이어진 조각이 돼 안 세어짐 → 상자 안의 덮인 몫으로 한 번 더 봄
        using var page = SolidPage(400, 400);
        using var mask = EmptyMask(page);
        Cv2.Rectangle(page, new Rect(190, 100, 12, 200), Scalar.Black, -1);
        Cv2.Rectangle(mask, new Rect(190, 200, 12, 100), Scalar.White, -1);
        DilateLikeDetector(mask);
        Cv2.Rectangle(page, new Rect(60, 98, 280, 2), Scalar.Black, -1);   // 획 위 끝에 붙은 긴 가로 선

        var ink = LateBlocks.InkCovered(page, mask, mask, new Rect(180, 100, 32, 200));

        Assert.True(ink.Covered > 0.95, $"{ink}");
        Assert.InRange(ink.InBox, 0.45, 0.62);
        Assert.False(LateBlocks.Clean(ink.Covered, ink.InBox, LateBlocks.Found));
        Assert.True(LateBlocks.Clean(ink.Covered, ink.InBox, LateBlocks.Voice));    // 첫 감지의 마스크는 보통 블록과 같은 것이라 상자 안은 따로 안 봄
    }

    [Theory]
    [InlineData(0.95, 0.90, true)]
    [InlineData(0.949, 1.0, false)]
    [InlineData(1.0, 0.899, false)]
    public void Clean_Thresholds(double covered, double inBox, bool expected) =>
        Assert.Equal(expected, LateBlocks.Clean(covered, inBox, LateBlocks.Found));

    [Fact]
    public void InkCovered_NothingToTell_IsZero()
    {
        // 획과 바탕의 밝기가 안 갈리거나 마스크가 비면 잴 수 없음 → 덜 덮인 것으로 봄
        using var page = SolidPage(400, 400, 200);
        using var mask = EmptyMask(page);
        var box = DrawGlyphs(page, mask, 150, 150, 2, 3, ink: 180);
        DilateLikeDetector(mask);
        using var empty = EmptyMask(page);

        Assert.Equal(0, LateBlocks.InkCovered(page, mask, mask, box).Covered, 6);
        Assert.Equal(0, LateBlocks.InkCovered(page, empty, empty, box).Covered, 6);
    }

    [Fact]
    public void Spoiled_PaperTurnedIntoPattern_IsSpoiled()
    {
        // 지운 자리에서 종이였던 곳이 둘레의 무늬로 메워짐 (마스크가 풍선을 통째로 덮어 풍선이 지워진 경우)
        using var before = SolidPage(400, 300);
        Cv2.Rectangle(before, new Rect(150, 100, 12, 80), Scalar.Black, -1);   // 글
        var box = new Rect(140, 90, 40, 100);
        var area = new Rect(100, 60, 120, 160);
        using var clean = before.Clone();
        Cv2.Rectangle(clean, new Rect(147, 97, 18, 86), new Scalar(250, 250, 250), -1);   // 글만 종이 색으로 (종이는 250으로 조금만 달라짐)
        using var wiped = before.Clone();
        for (int y = 70; y < 210; y += 6) Cv2.Rectangle(wiped, new Rect(110, y, 100, 3), new Scalar(90, 90, 90), -1);   // 줄무늬로 메워짐

        Assert.False(LateBlocks.Spoiled(before, clean, area, [], 255, box));
        Assert.True(LateBlocks.Spoiled(before, wiped, area, [], 255, box));
        Assert.False(LateBlocks.Spoiled(before, wiped, area, [new Rect(100, 60, 120, 160)], 255, box));   // 안 옮길 자리(남의 블록 상자)는 안 봄
        Assert.False(LateBlocks.Spoiled(before, before, area, [], 255, box));                              // 바뀐 것이 없음
    }

    [Fact]
    public void Spoiled_WhiteTextErasedToItsDarkPaper_IsNotSpoiled()
    {
        using var before = SolidPage(400, 300, 20);
        Cv2.Rectangle(before, new Rect(150, 100, 12, 80), new Scalar(255, 255, 255), -1);   // 검은 바탕의 흰 글
        using var after = before.Clone();
        Cv2.Rectangle(after, new Rect(147, 97, 18, 86), new Scalar(24, 24, 24), -1);

        Assert.False(LateBlocks.Spoiled(before, after, new Rect(100, 60, 120, 160), [], 20, new Rect(140, 90, 40, 100)));
    }

    [Fact]
    public void Spoiled_InkErasedWellOutsideTheBox_IsTheBubbleOutline()
    {
        // 글과 함께 상자 밖의 먹(풍선 테두리)까지 지워짐: 다시 감지한 마스크가 테두리를 글로 덮은 경우 → 풍선에 구멍이 남
        using var before = SolidPage(400, 300);
        var box = new Rect(140, 90, 40, 100);
        Cv2.Rectangle(before, new Rect(150, 100, 12, 96), Scalar.Black, -1);    // 글: 상자 아래로 6px 나감 (하트 끝 같은 것)
        Cv2.Rectangle(before, new Rect(190, 80, 4, 120), Scalar.Black, -1);     // 상자 오른쪽 밖의 풍선 테두리
        var area = new Rect(100, 60, 120, 160);
        using var textOnly = before.Clone();
        Cv2.Rectangle(textOnly, new Rect(150, 100, 12, 96), new Scalar(255, 255, 255), -1);
        using var withOutline = textOnly.Clone();
        Cv2.Rectangle(withOutline, new Rect(190, 100, 4, 40), new Scalar(255, 255, 255), -1);   // 테두리 160px도 지워짐 (글의 14%)

        Assert.False(LateBlocks.Spoiled(before, textOnly, area, [], 255, box));       // 상자 밖으로 조금 나간 글의 끝은 괜찮음
        Assert.True(LateBlocks.Spoiled(before, withOutline, area, [], 255, box));
    }

    [Fact]
    public void ErasedWell_ABlockTheMainPassErased_IsKeptOnlyIfItsPaperSurvived()
    {
        // 번역기가 효과음으로 표시했지만 목소리 꼴인 블록: 본 단계가 이미 지웠음. 지운 자리가 멀쩡할 때만 안 되돌리고 번역함
        using var original = SolidPage(400, 400);
        using var mask = EmptyMask(original);
        var box = DrawGlyphs(original, mask, 150, 150, 2, 3);
        DilateLikeDetector(mask);
        using var clean = original.Clone();
        clean.SetTo(new Scalar(252, 252, 252), mask);                      // 글만 종이 색으로 지워짐
        using var wiped = original.Clone();
        for (int y = 120; y < 232; y += 6) Cv2.Rectangle(wiped, new Rect(120, y, 92, 3), new Scalar(80, 80, 80), -1);   // 풍선째 줄무늬로 메워짐

        Assert.True(LateBlocks.ErasedWell(original, clean, mask, box, []));
        Assert.False(LateBlocks.ErasedWell(original, wiped, mask, box, []));
        // 바탕을 못 재면 (획과 바탕의 밝기가 안 갈림) 전처럼 되돌림
        using var faint = SolidPage(400, 400, 200);
        using var faintMask = EmptyMask(faint);
        var faintBox = DrawGlyphs(faint, faintMask, 150, 150, 2, 3, ink: 180);
        DilateLikeDetector(faintMask);
        using var faintErased = faint.Clone();
        faintErased.SetTo(new Scalar(200, 200, 200), faintMask);
        Assert.False(LateBlocks.ErasedWell(faint, faintErased, faintMask, faintBox, []));
    }

    [Fact]
    public void SameInk_TheExistingLetteringIsDrawnPixelForPixel()
    {
        // 기존 글만 그린 그림(전)과 늦은 글까지 그린 그림(후): 기존 글이 그려진 픽셀이 후에도 같아야 함
        using var paper = SolidPage(300, 200);
        using var before = paper.Clone();
        Cv2.Rectangle(before, new Rect(40, 40, 80, 30), Scalar.Black, -1);            // 기존 글
        using var withLate = before.Clone();
        Cv2.Rectangle(withLate, new Rect(180, 120, 60, 30), Scalar.Black, -1);        // 다른 자리에 그려진 늦은 글
        using var onTop = before.Clone();
        Cv2.Rectangle(onTop, new Rect(110, 50, 60, 30), new Scalar(255, 255, 255), -1);   // 기존 글의 오른쪽 끝을 덮은 늦은 글의 테
        using var recoloured = before.Clone();
        Cv2.Rectangle(recoloured, new Rect(40, 40, 80, 30), new Scalar(1, 0, 0), -1);   // 기존 글이 다르게 그려짐 (색 하나가 1만 달라도)

        Assert.True(LateBlocks.SameInk(paper, before, withLate));
        Assert.False(LateBlocks.SameInk(paper, before, onTop));
        Assert.False(LateBlocks.SameInk(paper, before, recoloured));
        Assert.True(LateBlocks.SameInk(paper, before, before));
    }

    [Fact]
    public void WhyDropped_PageWithOnlyLateBlocks_KeepsThem()
    {
        // 기존 블록이 하나도 없는 쪽 (신음만 있는 쪽): 견줄 것이 없으니 받음
        using var page = SolidPage(1400, 900, 255);
        DrawBubble(page, 1050, 450, 250, 150);
        var late = Lettered(new Rect(1000, 410, 100, 80), "하앗", LateBlocks.Voice);

        Assert.Null(LateBlocks.WhyDropped(page, page, [], [late], Arial()));
    }

    [Fact]
    public void WhyDropped_NothingInTheWay_DrawsBothAndKeepsTheLateBlock()
    {
        // 풍선 둘: 늦은 글을 실제로 그려 봐도 기존 글의 픽셀이 그대로면 받음 (늦은 글도 실제로 그려짐)
        using var before = SolidPage(1400, 900, 255);
        DrawBubble(before, 350, 450, 250, 150);
        DrawBubble(before, 1050, 450, 250, 150);
        var existing = Lettered(new Rect(250, 410, 200, 80), "가나다라 마바사아");
        var late = Lettered(new Rect(1000, 410, 100, 80), "하앗", LateBlocks.Voice);

        Assert.Null(LateBlocks.WhyDropped(before, before, [existing], [late], Arial()));
    }

    [Fact]
    public void PasteInside_CopiesOnlyTheAllowedAreaMinusTheForbidden()
    {
        using var into = SolidPage(100, 100, 255);
        using var from = SolidPage(100, 100, 0);

        LateBlocks.PasteInside(into, from, [new Rect(10, 10, 30, 30)], [new Rect(20, 20, 10, 10)]);

        Assert.Equal(0, into.At<Vec3b>(12, 12).Item0);       // 허락한 자리
        Assert.Equal(255, into.At<Vec3b>(25, 25).Item0);     // 그 안의 금지 자리
        Assert.Equal(255, into.At<Vec3b>(50, 50).Item0);     // 밖
        Assert.Equal(255, into.At<Vec3b>(9, 12).Item0);
        using var gray = new Mat();
        Cv2.CvtColor(into, gray, ColorConversionCodes.BGR2GRAY);
        Assert.Equal(100 * 100 - (30 * 30 - 10 * 10), Cv2.CountNonZero(gray));
    }

    private static TextBlockInfo Lettered(Rect r, string text, int late = 0) =>
        new(r.X, r.Y, r.Right, r.Bottom, "あ", text, 20, false, "#000000", Late: late);

    [Fact]
    public void KeepsOthers_LateBlockInItsOwnBubble_Kept()
    {
        // 풍선 둘: 왼쪽은 기존 블록(글은 이미 지움), 오른쪽은 늦은 블록(지우기 전엔 글이 있고 뒤엔 없음)
        using var before = SolidPage(1400, 900, 255);
        DrawBubble(before, 350, 450, 250, 150);
        DrawBubble(before, 1050, 450, 250, 150);
        using var after = before.Clone();
        var lateBox = DrawGlyphs(before, null, 990, 400, 6, 5);
        var existing = Lettered(new Rect(250, 410, 200, 80), "가나다라 마바사아");

        Assert.True(LateBlocks.KeepsOthers(before, after, [existing], [Lettered(lateBox, "하", LateBlocks.Voice)], Arial()));
    }

    [Fact]
    public void KeepsOthers_ErasingTheLateBlockChangesAnExistingLayout_Dropped()
    {
        // 한 풍선 안: 기존 블록이 풍선을 잴 때 오른쪽의 글에서 멈췄는데 그 글을 지우면 더 멀리 재짐
        using var before = SolidPage(1400, 900, 255);
        DrawBubble(before, 480, 450, 380, 120);
        using var after = before.Clone();
        var lateBox = DrawGlyphs(before, null, 560, 424, 6, 3);   // 기존 블록이 재는 세 줄(높이 1/4·1/2·3/4)에 다 걸림
        var existing = Lettered(new Rect(180, 410, 240, 80), "가나다라 마바사아");

        Assert.False(LateBlocks.KeepsOthers(before, after, [existing], [Lettered(lateBox, "하", LateBlocks.Voice)], Arial()));
        Assert.Equal("식자 달라짐", LateBlocks.WhyDropped(before, after, [existing], [Lettered(lateBox, "하", LateBlocks.Voice)], Arial()));
    }

    [Fact]
    public void KeepsOthers_LateBoxOnAnExistingTextArea_Dropped()
    {
        // 그림은 그대로여도 늦은 블록의 상자가 기존 블록의 글 자리 위면 글이 겹침
        using var page = SolidPage(1400, 900, 255);
        DrawBubble(page, 700, 450, 400, 120);
        var existing = Lettered(new Rect(600, 410, 200, 80), "가나다라 마바사아");
        var late = Lettered(new Rect(820, 420, 60, 60), "하", LateBlocks.Found);

        Assert.False(LateBlocks.KeepsOthers(page, page, [existing], [late], Arial()));
        Assert.Equal("글 자리에 겹침", LateBlocks.WhyDropped(page, page, [existing], [late], Arial()));
        Assert.True(LateBlocks.KeepsOthers(page, page, [existing], [], Arial()));
    }

    [Fact]
    public void KeepsOthers_PixelsUnderAnExistingTextAreaChanged_Dropped()
    {
        // 늦은 블록의 상자는 기존 글 자리 밖인데 지운 자리(창·되살리던 여백)가 기존 글 자리의 픽셀까지 바꿈: 글 색 자동 반전이 그 자리의 밝기를 봄
        using var before = SolidPage(1400, 900, 255);
        DrawBubble(before, 700, 450, 400, 120);
        var existing = Lettered(new Rect(600, 410, 200, 80), "가나다라 마바사아");
        var area = NekoManga.Core.Pipeline.TextRenderer.PlanLayout(before, [existing], 1, 1, Arial())[0].Rect;
        int right = (int)Math.Ceiling(area.Right), mid = (int)(area.Top + area.Height / 2);
        var late = Lettered(new Rect(650, 650, 100, 100), "하", LateBlocks.Voice);   // 풍선 아래 (기존 글이 그려질 자리와 안 겹침)
        // 글 자리의 오른쪽 끝 픽셀 하나가 바뀜 (255 → 254: 풍선 재기에는 안 걸리는 차이)
        using var touched = before.Clone();
        touched.Set(mid, right - 1, new Vec3b(254, 254, 254));
        // 글 자리 바로 밖의 픽셀이 바뀜
        using var beside = before.Clone();
        beside.Set(mid, right + 1, new Vec3b(254, 254, 254));

        Assert.Equal("글 자리 픽셀 바뀜", LateBlocks.WhyDropped(before, touched, [existing], [late], Arial()));
        Assert.False(LateBlocks.KeepsOthers(before, touched, [existing], [late], Arial()));
        Assert.Null(LateBlocks.WhyDropped(before, beside, [existing], [late], Arial()));
        Assert.True(LateBlocks.KeepsOthers(before, beside, [existing], [late], Arial()));
    }

    private static TextBlockInfo Said(int x, int y, string source, string translation, int late = 0, string? machine = null) =>
        new(x, y, x + 100, y + 100, source, translation, 20, false, "#000000", Machine: machine ?? translation, Late: late);

    [Fact]
    public void CarryEdits_WithNoLateBlocks_IsTheOrdinaryCarry()
    {
        var fresh = new List<TextBlockInfo> { Said(0, 0, "こんにちは", "안녕"), Said(300, 0, "さよなら", "잘 가") };
        var old = new List<TextBlockInfo> { Said(0, 0, "こんにちは", "안녕하세요", machine: "안녕"), Said(300, 0, "さよなら", "잘 가") };

        var (existing, late) = LateBlocks.CarryEdits(fresh, [], old, out int kept);

        Assert.Equal(TextBlockInfo.CarryEdits(fresh, old, out int plain), existing);
        Assert.Equal(plain, kept);
        Assert.Equal(1, kept);
        Assert.Empty(late);
    }

    [Fact]
    public void CarryEdits_ALateBlockWithTheSameWords_DoesNotTakeAnExistingBlocksEdit()
    {
        // 기존 블록이 자리를 옮겨 '그 원문이 하나뿐'으로 맞는 경우: 같은 글의 늦은 블록이 끼어도 기존 블록이 고친 글을 받음
        var fresh = new List<TextBlockInfo> { Said(600, 600, "あっ", "앗") };
        var lateFresh = new List<TextBlockInfo> { Said(0, 0, "あっ", "앗", LateBlocks.Voice) };
        var old = new List<TextBlockInfo> { Said(300, 300, "あっ", "아앗", machine: "앗") };

        var (existing, late) = LateBlocks.CarryEdits(fresh, lateFresh, old, out int kept);

        Assert.Equal("아앗", existing[0].Translation);
        Assert.Equal("앗", late[0].Translation);
        Assert.Equal(1, kept);
    }

    [Fact]
    public void CarryEdits_LateBlocksKeepTheirEdits_AlsoWhenTheKindFlips()
    {
        // 번역기의 효과음 표시는 돌릴 때마다 달라져서 같은 글이 늦은 블록이었다 보통 블록이 됨: 같은 자리면 고친 글을 지킴
        var old = new List<TextBlockInfo>
        {
            Said(0, 0, "あっ", "아앗", LateBlocks.Voice, machine: "앗"),       // 늦은 블록 → 이번에도 늦은 블록
            Said(300, 0, "んっ", "으응", LateBlocks.Marked, machine: "응"),    // 늦은 블록 → 이번엔 보통 블록
            Said(600, 0, "はぁ", "하아아", machine: "하아"),                    // 보통 블록 → 이번엔 늦은 블록
        };
        var fresh = new List<TextBlockInfo> { Said(300, 0, "んっ", "응"), Said(0, 600, "あっ", "앗") };
        var lateFresh = new List<TextBlockInfo> { Said(0, 0, "あっ", "앗", LateBlocks.Voice), Said(600, 0, "はぁ", "하아", LateBlocks.Marked) };

        var (existing, late) = LateBlocks.CarryEdits(fresh, lateFresh, old, out int kept);

        Assert.Equal("으응", existing[0].Translation);
        Assert.Equal("앗", existing[1].Translation);     // 다른 자리의 같은 글은 안 받음
        Assert.Equal("아앗", late[0].Translation);
        Assert.Equal("하아아", late[1].Translation);
        Assert.Equal(3, kept);
    }

}
