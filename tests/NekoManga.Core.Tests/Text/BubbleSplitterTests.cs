using NekoManga.Core.Engine;
using OpenCvSharp;
using static NekoManga.Core.Tests.TextTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>말풍선 판정(BubbleSplitter) — 한 블록에 묶인 여러 풍선 나누기(Split)와 기둥마다 갈라진 한 풍선 합치기(MergeSiblings).
/// 회색 쪽에 테두리 있는 풍선을 그리고, 글자 마스크는 감지기처럼 7px 불려 쓴다.</summary>
public class BubbleSplitterTests
{
    [Theory]
    [InlineData("touching")]   // 테두리가 맞닿은 두 풍선
    [InlineData("joined")]     // 안쪽이 잘록한 목으로 이어진 결합 풍선
    public void Split_TextOfTwoBubblesInOneBlock_GivesOneBlockPerBubble(string layout)
    {
        using var page = SolidPage(800, 500, 150);
        using var mask = EmptyMask(page);
        Rect left, right;
        if (layout == "touching")
        {
            DrawBubble(page, 260, 250, 120, 150);
            DrawBubble(page, 500, 250, 120, 150);
            left = DrawGlyphs(page, mask, 230, 170, 3, 8);
            right = DrawGlyphs(page, mask, 470, 170, 3, 8);
        }
        else
        {
            DrawJoinedBubbles(page, 3, (280, 250, 130, 110), (500, 250, 130, 110));
            left = DrawGlyphs(page, mask, 240, 190, 3, 7);
            right = DrawGlyphs(page, mask, 460, 190, 3, 7);
        }
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, right.Right + 2, right.Bottom + 2, 0.8f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        // 풍선마다 블록 하나: 제 풍선의 글은 다 담고 옆 풍선의 글은 건드리지 않는다
        Assert.Equal(2, parts.Count);
        var leftPart = Assert.Single(parts, p => Covers(p, left));
        var rightPart = Assert.Single(parts, p => Covers(p, right));
        Assert.False(Touches(leftPart, right));
        Assert.False(Touches(rightPart, left));
        // 나눈 블록은 원래 블록의 신뢰도·언어를 물려받는다
        Assert.All(parts, p =>
        {
            Assert.Equal(0.8f, p.Confidence);
            Assert.True(p.LangJa);
        });
    }

    [Theory]
    [InlineData("close-columns")]    // 한 풍선 안에서 붙어 있는 글 기둥 둘
    [InlineData("speck")]            // 글 옆의 작은 잡티
    [InlineData("too-little-ink")]   // 나눠 볼 만큼 글이 없다
    public void Split_TextOfOneBubble_ReturnsOriginalBlock(string layout)
    {
        // 의미 있는 글 덩어리가 하나뿐이면 풍선 하나다 (잡티·너무 적은 글은 덩어리로 치지 않는다) — 원래 블록을 그대로 돌려준다
        using var page = SolidPage(800, 500, 150);
        using var mask = EmptyMask(page);
        DetectedBlock block;
        switch (layout)
        {
            case "close-columns":
            {
                DrawBubble(page, 400, 250, 250, 150);
                var a = DrawGlyphs(page, mask, 330, 170, 3, 8);
                var b = DrawGlyphs(page, mask, 390, 170, 3, 8);
                block = new DetectedBlock(a.X - 2, a.Y - 2, b.Right + 2, b.Bottom + 2, 0.9f, true);
                break;
            }
            case "speck":
            {
                DrawBubble(page, 400, 250, 250, 150);
                var a = DrawGlyphs(page, mask, 330, 170, 3, 8);
                Cv2.Rectangle(mask, new Rect(450, 300, 4, 4), Scalar.White, -1);
                block = new DetectedBlock(a.X - 2, a.Y - 2, a.X + 132, a.Bottom + 12, 0.9f, true);
                break;
            }
            default:
            {
                DrawBubble(page, 260, 250, 120, 150);
                DrawBubble(page, 500, 250, 120, 150);
                var a = DrawGlyphs(page, mask, 250, 240, 1, 1, glyph: 6);
                var b = DrawGlyphs(page, mask, 490, 240, 1, 1, glyph: 6);
                block = new DetectedBlock(a.X - 2, a.Y - 2, b.Right + 2, b.Bottom + 2, 0.9f, true);
                break;
            }
        }
        if (layout != "too-little-ink") DilateLikeDetector(mask);

        Assert.Equal(new[] { block }, BubbleSplitter.Split(page, mask, block));
    }

    [Theory]
    [InlineData(false, 1)]   // 같은 상자 안에서 위아래로 띄어 쓴 글 — 한 풍선
    [InlineData(true, 2)]    // 사이를 먹선이 가로지른다 — 다른 칸(풍선)
    public void Split_StackedTextInOneColumn_InkLineBetweenDecides(bool inkLine, int expectedParts)
    {
        using var page = SolidPage(600, 700, 150);
        using var mask = EmptyMask(page);
        DrawBox(page, new Rect(150, 100, 300, 500));
        var top = DrawGlyphs(page, mask, 250, 150, 3, 6);
        var bottom = DrawGlyphs(page, mask, 250, 400, 3, 6);
        if (inkLine) Cv2.Line(page, new Point(150, 340), new Point(450, 340), Scalar.Black, 3);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(top.X - 2, top.Y - 2, top.Right + 2, bottom.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(expectedParts, parts.Count);
        if (expectedParts == 1) Assert.Equal(block, parts[0]);
        else Assert.False(Touches(Assert.Single(parts, p => Covers(p, top)), bottom));
    }

    [Fact]
    public void Split_StackedTextInOneColumn_OverlappedBubblesWithoutSeam_GivesOneBlockPerBubble()
    {
        // 위아래로 겹친 두 풍선(이음선 없음)의 글이 같은 기둥에 있다 — 사이에 먹선이 없어도 목이 가르면 다른 풍선이다.
        // 실측(2026-11-16, 번역본 대조 117·139쪽): 여기서 다시 붙이면 한 블록이 두 풍선에 걸쳐 남는다
        using var page = SolidPage(600, 800, 150);
        using var mask = EmptyMask(page);
        DrawJoinedBubbles(page, 3, (300, 250, 150, 170), (300, 530, 150, 170));
        var top = DrawGlyphs(page, mask, 250, 150, 3, 9);
        var bottom = DrawGlyphs(page, mask, 250, 470, 3, 9);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(top.X - 2, top.Y - 2, top.Right + 2, bottom.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.False(Touches(Assert.Single(parts, p => Covers(p, top)), bottom));
        Assert.False(Touches(Assert.Single(parts, p => Covers(p, bottom)), top));
    }

    [Fact]
    public void Split_SmallTextBesideABubblesMainText_StaysWithThatBubble()
    {
        // 두 풍선에 걸친 블록을 나눌 때 작은 덩어리(떨어진 기둥 끝·짧은 기둥)도 제 풍선의 블록에 넣음: 버리면 읽지도 번역하지도 지우지도 않아 일본어가 남음
        using var page = SolidPage(600, 900, 150);
        using var mask = EmptyMask(page);
        DrawJoinedBubbles(page, 3, (300, 250, 160, 200), (300, 640, 160, 200));
        var top = DrawGlyphs(page, mask, 230, 120, 4, 9);
        var topTail = DrawGlyphs(page, mask, 266, top.Bottom + 24, 1, 1);
        var bottom = DrawGlyphs(page, mask, 230, 540, 4, 9);
        var bottomSide = DrawGlyphs(page, mask, bottom.Right + 24, 520, 1, 2);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(top.X - 2, top.Y - 2, bottomSide.Right + 2, bottom.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        var topPart = Assert.Single(parts, p => Covers(p, top));
        var bottomPart = Assert.Single(parts, p => Covers(p, bottom));
        Assert.True(Covers(topPart, topTail), "위 풍선의 떨어진 기둥 끝");
        Assert.True(Covers(bottomPart, bottomSide), "아래 풍선의 짧은 기둥");
        Assert.False(Touches(topPart, bottom));
        Assert.False(Touches(bottomPart, top));
    }

    [Fact]
    public void Split_SmallTextNearTheBorder_JoinsItsOwnBubble_NotTheNearerTextAcrossTheBorder()
    {
        // 가장 가까운 묶음이라도 사이에 풍선 테두리(먹선)가 지나가면 안 붙이고 제 풍선의 글에 붙임
        using var page = SolidPage(800, 500, 150);
        using var mask = EmptyMask(page);
        DrawBubble(page, 270, 250, 120, 150);
        DrawBubble(page, 510, 250, 120, 150);
        var left = DrawGlyphs(page, mask, 325, 207, 3, 5);
        var right = DrawGlyphs(page, mask, 456, 207, 3, 5);
        var small = DrawGlyphs(page, mask, 406, 243, 1, 1);   // 오른쪽 풍선 안 테두리 옆 (왼쪽 글이 조금 더 가까움)
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, right.Right + 2, right.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.True(Covers(Assert.Single(parts, p => Covers(p, right)), small));
        Assert.False(Touches(Assert.Single(parts, p => Covers(p, left)), small));
    }

    [Fact]
    public void Split_SmallMarkOnTone_IsNotPulledIntoTheDialogue()
    {
        // 톤·그림 위의 작은 덩어리(효과음 조각)는 대사 블록에 안 붙임: 상자가 효과음 위로 넓어져 효과음이 지워짐
        // 톤은 먹선 판정에 안 걸리는 밝기: 둘레가 흰 풍선 속이 아닌 것으로 가름
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        Cv2.Rectangle(page, new Rect(262, 280, 60, 60), new Scalar(180, 180, 180), -1);
        var left = DrawGlyphs(page, mask, 200, 175, 3, 8);
        var right = DrawGlyphs(page, mask, 520, 175, 3, 8);
        var mark = DrawGlyphs(page, mask, 285, 300, 1, 1);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, right.Right + 2, right.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.False(Touches(p, mark)));
    }

    [Fact]
    public void Split_FirstColumnOnToneRightBesideTheDialogue_JoinsIt()
    {
        // 110쪽: 대사의 첫 줄(짧은 기둥)이 옅은 톤 위라 흰 바탕 조각이 아니어서 버려짐 — 바로 옆에서 머리를 맞춘 줄은 그 대사 줄
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        Cv2.Rectangle(page, new Rect(257, 160, 40, 70), new Scalar(180, 180, 180), -1);
        var left = DrawGlyphs(page, mask, 200, 175, 3, 8);
        DrawGlyphs(page, mask, 520, 175, 3, 8);
        var first = DrawGlyphs(page, mask, 262, 175, 1, 2);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, 576, left.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.Contains(parts, p => Covers(p, first) && Covers(p, left));
    }

    [Fact]
    public void Split_NextWordOfAHorizontalLineOnBlack_IsNotPulledIn()
    {
        // 006·008쪽 목차: 검은 바탕 가로 글줄 옆 항목까지 붙여 상자가 겹치고 덜 지워짐 — 머리 맞춘 조각 붙이기는 세로쓰기 기둥만
        using var page = SolidPage(600, 600, 30);
        using var mask = EmptyMask(page);
        DrawGlyphs(page, mask, 100, 200, 12, 2, ink: 255);
        var word = DrawGlyphs(page, mask, 324, 200, 1, 1, ink: 255);
        DrawGlyphs(page, mask, 100, 400, 12, 2, ink: 255);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(98, 198, 340, 434, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.False(Covers(p, word)));
    }

    [Fact]
    public void Split_SmallTextFarFromTheDialogue_IsNotPulledIn()
    {
        // 같은 흰 바탕이라도 글자 크기보다 멀리 떨어진 조각은 안 붙임: 상자가 그쪽으로 넓어져 옆 효과음까지 한 블록으로 합쳐짐
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        var left = DrawGlyphs(page, mask, 200, 175, 3, 8);
        var right = DrawGlyphs(page, mask, 560, 175, 3, 8);
        var piece = DrawGlyphs(page, mask, 330, 180, 1, 1);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, right.Right + 2, right.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.False(Touches(p, piece)));
    }

    [Fact]
    public void Split_SmallTextIsNotAttachedToAGroupMostlyOutsideTheBlock()
    {
        // 감지 상자 밖으로 대부분 삐져나간 묶음(옆에서 끌려 들어온 효과음)에는 작은 덩어리를 안 붙임: 효과음 상자가 넓어져 대사와 합쳐짐
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        var dialogue = DrawGlyphs(page, mask, 200, 175, 3, 8);
        var sfx = DrawGlyphs(page, mask, 480, 230, 1, 1, glyph: 160);
        var small = DrawGlyphs(page, mask, 528, 196, 1, 1);   // 효과음 바로 위 흰 바탕, 글자 하나 거리
        DilateLikeDetector(mask);
        var block = new DetectedBlock(dialogue.X - 2, dialogue.Y - 2, 560, dialogue.Bottom + 2, 0.9f, true);   // 효과음은 40%쯤만 걸침

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.False(Touches(p, small)));
    }

    [Fact]
    public void Split_SmallPiecesInARow_OnlyTheOneNextToTheTextIsAttached()
    {
        // 붙일 곳은 처음 묶음 상자로 고름: 넓어진 상자로 고르면 조각을 타고 멀리까지 번짐
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        var left = DrawGlyphs(page, mask, 200, 175, 3, 8);
        var right = DrawGlyphs(page, mask, 560, 175, 3, 8);
        var near = DrawGlyphs(page, mask, 280, 175, 1, 1);
        var far = DrawGlyphs(page, mask, 320, 175, 1, 1);   // 가까운 조각과는 글자 하나 거리, 글 묶음과는 그보다 멂
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, right.Right + 2, right.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.Contains(parts, p => Covers(p, left) && Covers(p, near));
        Assert.All(parts, p => Assert.False(Touches(p, far)));
    }

    [Fact]
    public void Split_ColumnsOfSeparateGlyphs_AllJoinTheirBubble()
    {
        // 글자가 하나씩 따로 잡히는 풍선(019쪽): 큰 덩어리는 이어 쓴 기둥 하나뿐이고 나머지 기둥은 글자마다 작은 덩어리 — 큰 덩어리 옆 기둥만 붙고 그 너머 기둥이 빠져 일본어가 남았음
        using var page = SolidPage(600, 900, 150);
        using var mask = EmptyMask(page);
        DrawBubble(page, 290, 250, 200, 200);
        DrawBubble(page, 290, 690, 200, 170);
        var topMain = DrawGlyphs(page, mask, 340, 120, 1, 8, glyph: 20, gap: 4);
        Rect[] topCols = [DrawGlyphs(page, mask, 300, 120, 1, 5, glyph: 20, gap: 14), DrawGlyphs(page, mask, 260, 120, 1, 5, glyph: 20, gap: 14), DrawGlyphs(page, mask, 220, 120, 1, 5, glyph: 20, gap: 14)];
        var bottomMain = DrawGlyphs(page, mask, 340, 580, 1, 8, glyph: 20, gap: 4);
        Rect[] bottomCols = [DrawGlyphs(page, mask, 300, 580, 1, 5, glyph: 20, gap: 14), DrawGlyphs(page, mask, 260, 580, 1, 5, glyph: 20, gap: 14)];
        DilateLikeDetector(mask);
        var block = new DetectedBlock(218, 118, 362, bottomMain.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        var top = Assert.Single(parts, p => Covers(p, topMain));
        var bottom = Assert.Single(parts, p => Covers(p, bottomMain));
        Assert.All(topCols, c => Assert.True(Covers(top, c), $"위 풍선의 기둥 {c}"));
        Assert.All(bottomCols, c => Assert.True(Covers(bottom, c), $"아래 풍선의 기둥 {c}"));
        Assert.False(Touches(top, bottomMain));
        Assert.False(Touches(bottom, topMain));
    }

    [Fact]
    public void Split_RunOfGlyphsFarFromTheText_StaysOut()
    {
        // 여러 글자로 된 줄이라도 글 묶음과 글자 하나 넘게 떨어져 있으면 안 붙임 (흰 바탕의 효과음까지 한 블록이 되지 않게)
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        var left = DrawGlyphs(page, mask, 200, 175, 3, 8);
        var right = DrawGlyphs(page, mask, 560, 175, 3, 8);
        var run = DrawGlyphs(page, mask, 330, 180, 2, 2, glyph: 14, gap: 12);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(left.X - 2, left.Y - 2, right.Right + 2, right.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        Assert.Equal(2, parts.Count);
        Assert.All(parts, p => Assert.False(Touches(p, run)));
    }

    [Fact]
    public void Split_GlyphsAcrossABoxBorder_AreNotChainedIntoTheOtherBox()
    {
        // 이어진 줄을 찾을 때도 먹선(상자 테두리) 너머 글자는 안 이음 — 큰 글자는 테두리를 사이에 두고도 글자 절반 안에 놓일 수 있음
        using var page = SolidPage(800, 420, 255);
        using var mask = EmptyMask(page);
        DrawBox(page, new Rect(100, 60, 300, 320));
        DrawBox(page, new Rect(406, 60, 300, 320));
        var leftMain = DrawGlyphs(page, mask, 170, 100, 1, 6, glyph: 40, gap: 4);
        foreach (var x in new[] { 230, 290, 350 }) DrawGlyphs(page, mask, x, 100, 1, 4, glyph: 40, gap: 20);
        var across = DrawGlyphs(page, mask, 416, 100, 1, 4, glyph: 40, gap: 20);
        var rightMain = DrawGlyphs(page, mask, 600, 100, 1, 6, glyph: 40, gap: 4);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(leftMain.X - 2, leftMain.Y - 2, rightMain.Right + 2, rightMain.Bottom + 2, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block);

        var left = Assert.Single(parts, p => Covers(p, leftMain));
        Assert.True(left.X2 <= 400, "왼쪽 상자의 기둥까지만");
        Assert.False(Touches(left, across));
    }

    [Fact]
    public void Split_ColumnGluedToTheNextBlocksText_IsKept()
    {
        // 120쪽: 풍선 왼쪽 기둥 끝이 아래 블록 글의 첫 글자와 마스크로 닿아 한 덩어리가 되고, 덩어리 대부분이 블록 밖이라 기둥째 버려졌음
        using var page = SolidPage(700, 900, 255);
        using var mask = EmptyMask(page);
        var right = DrawGlyphs(page, mask, 380, 120, 1, 16, glyph: 20, gap: 4);
        var middle = DrawGlyphs(page, mask, 340, 120, 1, 16, glyph: 20, gap: 4);
        var left = DrawGlyphs(page, mask, 300, 400, 1, 5, glyph: 20, gap: 4);
        DrawGlyphs(page, mask, 250, 520, 3, 15, glyph: 20, gap: 4);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(298, 118, 402, 540, 0.9f, true);   // 아래 블록과 겹침 — 겹친 자리의 아래 글은 살린 몫에서 뺌
        var next = new DetectedBlock(248, 516, 330, 880, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block, new[] { block, next });

        var kept = Assert.Single(parts, p => Covers(p, left));
        Assert.True(kept.Y2 < 530, $"아래 블록 글까지 끌고 오지 않음 ({string.Join(" | ", parts)})");
        Assert.Contains(parts, p => Covers(p, middle));
        Assert.Contains(parts, p => Covers(p, right));
    }

    [Fact]
    public void Split_LongDashBetweenGlyphsOfOneColumn_KeepsTheColumnTogether()
    {
        // 042·033쪽: "は ー …♡"의 긴 장음(감지기 마스크에 없음)을 풍선 테두리로 봐서 한 기둥이 둘로 갈렸음 — 갈린 반쪽만 번역되고 반쪽은 일본어로 남음
        using var page = SolidPage(400, 700, 255);
        using var mask = EmptyMask(page);
        DrawBubble(page, 200, 350, 90, 300);
        var top = DrawGlyphs(page, mask, 180, 100, 1, 2, glyph: 30, gap: 6);
        Cv2.Line(page, new Point(195, 175), new Point(195, 470), Scalar.Black, 4);
        var bottom = DrawGlyphs(page, mask, 180, 480, 1, 2, glyph: 30, gap: 6);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(top.X - 2, top.Y - 2, top.Right + 2, bottom.Bottom + 2, 0.9f, true);

        Assert.Equal(new[] { block }, BubbleSplitter.Split(page, mask, block));
    }

    [Fact]
    public void Split_LongDashOnLightTone_KeepsTheColumnTogether()
    {
        // 033·030쪽: 옅은 톤 위 "はーっ…♡" — 사이 띠의 톤 점은 장음 판정에서 안 셈 (세면 점이 띠 폭 전체에 흩어져 기둥이 갈림)
        using var page = SolidPage(400, 700, 255);
        for (int y = 0; y < 700; y += 6)
            for (int x = 0; x < 400; x += 6) page.Rectangle(new Rect(x, y, 2, 2), Scalar.Black, -1);
        using var mask = EmptyMask(page);
        var top = DrawGlyphs(page, mask, 180, 100, 1, 2, glyph: 30, gap: 6);
        Cv2.Line(page, new Point(195, 175), new Point(195, 470), Scalar.Black, 4);
        var bottom = DrawGlyphs(page, mask, 180, 480, 1, 2, glyph: 30, gap: 6);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(top.X - 2, top.Y - 2, top.Right + 2, bottom.Bottom + 2, 0.9f, true);

        Assert.Equal(new[] { block }, BubbleSplitter.Split(page, mask, block));
    }

    [Fact]
    public void Split_InkOffTheGapBetweenTwoBlocks_IsNotTakenForADash()
    {
        // 227쪽 후기: 셋째 글줄과 서명 사이 띠는 비었고 먹은 비스듬한 길에 걸린 넷째 줄 글자 — 빈 띠를 '장음뿐'으로 봐 서명까지 한 묶음이 되고 감지기의 좁은 상자가 그대로 쓰여 글줄 끝이 빠짐
        using var page = SolidPage(800, 400, 255);
        using var mask = EmptyMask(page);
        DrawGlyphs(page, mask, 100, 100, 33, 1);
        DrawGlyphs(page, mask, 100, 140, 21, 1);
        DrawGlyphs(page, mask, 500, 190, 10, 3);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(98, 98, 692, 242, 0.9f, true);

        Assert.Equal(2, BubbleSplitter.Split(page, mask, block).Count);
    }

    [Fact]
    public void Split_ArtGluedToTheNextBlocksText_IsNotRescued()
    {
        // 108쪽: 이웃 블록 글에 붙은 그림 획(풍선 밖)은 블록 안 몫이 커도 새 블록으로 살리지 않음 — 살리면 그림 위에 번역이 얹힘
        using var page = SolidPage(700, 900, 255);
        using var mask = EmptyMask(page);
        DrawBox(page, new Rect(330, 110, 80, 400));
        var right = DrawGlyphs(page, mask, 380, 120, 1, 16, glyph: 20, gap: 4);
        var middle = DrawGlyphs(page, mask, 340, 120, 1, 16, glyph: 20, gap: 4);
        foreach (var (m, ink) in new[] { (page, Scalar.Black), (mask, Scalar.White) })
            m.Rectangle(new Rect(298, 400, 22, 130), ink, -1);
        DrawGlyphs(page, mask, 250, 520, 3, 15, glyph: 20, gap: 4);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(296, 118, 402, 520, 0.9f, true);
        var next = new DetectedBlock(248, 516, 322, 880, 0.9f, true);

        var parts = BubbleSplitter.Split(page, mask, block, new[] { block, next });

        Assert.DoesNotContain(parts, p => p.X2 <= 330);
    }

    [Fact]
    public void Split_OneBubbleWithAColumnGluedToTheNextBlocksText_ReturnsTheOriginalBlock()
    {
        // 블록 안 글이 한 묶음이면 원래 상자가 붙은 기둥까지 덮음 — 살린 몫이 따로 묶음이 되어 블록이 갈리면 안 됨
        using var page = SolidPage(700, 900, 255);
        using var mask = EmptyMask(page);
        DrawGlyphs(page, mask, 340, 120, 1, 16, glyph: 20, gap: 4);
        DrawGlyphs(page, mask, 300, 400, 1, 4, glyph: 20, gap: 4);
        DrawGlyphs(page, mask, 250, 496, 3, 15, glyph: 20, gap: 4);
        DilateLikeDetector(mask);
        var block = new DetectedBlock(298, 118, 362, 520, 0.9f, true);
        var next = new DetectedBlock(248, 516, 322, 880, 0.9f, true);

        Assert.Equal(new[] { block }, BubbleSplitter.Split(page, mask, block, new[] { block, next }));
    }

    [Fact]
    public void Split_MaskOfWrongSize_ReturnsOriginalBlockInsteadOfThrowing()
    {
        // 나누기는 보너스다 — 무엇이 잘못돼도 원래 블록 그대로 돌려주고 번역은 계속된다
        using var page = SolidPage(800, 500, 150);
        using var mask = new Mat(10, 10, MatType.CV_8UC1, Scalar.White);
        var block = new DetectedBlock(100, 100, 400, 300, 0.5f, false);

        Assert.Equal(new[] { block }, BubbleSplitter.Split(page, mask, block));
    }

    [Fact]
    public void MergeSiblings_ColumnsOfSameBubble_BecomeOneBlock()
    {
        // 세로쓰기 풍선의 글 기둥이 기둥마다 따로 잡힌 것 — 둘을 감싸는 블록 하나로, 신뢰도는 큰 쪽, 언어는 어느 한쪽이라도 일본어면 일본어
        using var page = SolidPage(800, 600, 150);
        using var mask = EmptyMask(page);
        DrawBubble(page, 400, 300, 200, 220);
        var first = DrawGlyphs(page, mask, 410, 180, 1, 10);
        var second = DrawGlyphs(page, mask, 375, 180, 1, 8);
        DilateLikeDetector(mask);
        var a = BlockOf(first, 3, 0.6f, false);
        var b = BlockOf(second, 3, 0.9f, true);

        var merged = Assert.Single(BubbleSplitter.MergeSiblings(page, mask, new[] { a, b }));

        Assert.Equal(new DetectedBlock(b.X1, a.Y1, a.X2, a.Y2, 0.9f, true), merged);
    }

    [Fact]
    public void MergeSiblings_BigHandLetteringBesideSmallText_StaysApart()
    {
        // 112쪽: 가시 풍선의 큰 손글씨 신음(여러 기둥)과 옆 작은 대사가 같은 흰 바탕으로 이어져 한 블록이 됨 — 여러 기둥 블록의 짧은 변으로 틈을 재면 멀리 떨어져도 이웃이 됨
        using var page = SolidPage(900, 600, 255);
        using var mask = EmptyMask(page);
        var big = DrawGlyphs(page, mask, 520, 150, 3, 4, glyph: 48, gap: 8);
        var small = DrawGlyphs(page, mask, 400, 150, 3, 10, glyph: 14, gap: 4);
        DilateLikeDetector(mask);
        var blocks = new[] { BlockOf(big, 3), BlockOf(small, 3) };

        Assert.Equal(blocks, BubbleSplitter.MergeSiblings(page, mask, blocks));
    }

    [Fact]
    public void MergeSiblings_ColumnOfDotsAndDashBesideText_StillMerges()
    {
        // 015·147쪽: 한 풍선의 "〜〜……!!"·"…う…" 기둥 — 긴 물결·점·느낌표만 든 기둥은 글자 크기를 못 재므로 글자 크기로 가르지 않음
        using var page = SolidPage(800, 600, 255);
        using var mask = EmptyMask(page);
        var text = DrawGlyphs(page, mask, 410, 180, 1, 8, glyph: 24, gap: 6);
        foreach (var (m, ink) in new[] { (page, Scalar.Black), (mask, Scalar.White) })
        {
            Cv2.Line(m, new Point(373, 182), new Point(373, 342), ink, 3);
            m.Rectangle(new Rect(370, 352, 6, 6), ink, -1);
            m.Rectangle(new Rect(370, 364, 6, 6), ink, -1);
            m.Rectangle(new Rect(366, 378, 4, 20), ink, -1);
            m.Rectangle(new Rect(376, 378, 4, 20), ink, -1);
        }
        DilateLikeDetector(mask);
        var marks = new Rect(366, 180, 15, 218);   // 틈 23px — 바짝 붙은 짝(Close)은 아니고 이웃(Adjacent)인 거리

        var merged = Assert.Single(BubbleSplitter.MergeSiblings(page, mask, new[] { BlockOf(text, 3), BlockOf(marks, 3) }));

        Assert.True(merged.X1 <= marks.X && merged.X2 >= text.Right);
    }

    [Fact]
    public void MergeSiblings_SmallKanaRightNextToBigKana_StillMerges()
    {
        // 027·039쪽 "よっ"·"あっ♡": 작은 "っ"는 글자 크기가 절반이라 크기로 가르면 한 풍선이 갈림 — 바짝 붙은 짝은 크기를 안 봄
        using var page = SolidPage(600, 500, 255);
        using var mask = EmptyMask(page);
        var big = DrawGlyphs(page, mask, 250, 150, 1, 2, glyph: 60, gap: 8);
        var small = DrawGlyphs(page, mask, 270, 290, 1, 1, glyph: 20);
        DilateLikeDetector(mask);

        Assert.Single(BubbleSplitter.MergeSiblings(page, mask, new[] { BlockOf(big, 3), BlockOf(small, 3) }));
    }

    [Theory]
    [InlineData("touching-bubbles")]   // 테두리가 맞닿은 두 풍선의 기둥
    [InlineData("joined-with-seam")]   // 결합 풍선 — 이음선이 두 기둥 사이를 지난다
    [InlineData("stacked-with-rule")]  // 위아래 두 줄 사이를 칸 선이 가른다
    [InlineData("far-apart")]          // 같은 흰 바탕이지만 글자 크기보다 훨씬 멀다
    public void MergeSiblings_BlocksOfDifferentBubbles_StayApartInOriginalOrder(string layout)
    {
        using var page = SolidPage(800, 600, layout == "far-apart" ? 255 : 150);
        using var mask = EmptyMask(page);
        Rect first, second;
        switch (layout)
        {
            case "touching-bubbles":
                DrawBubble(page, 330, 300, 60, 200);
                DrawBubble(page, 456, 300, 60, 200);
                first = DrawGlyphs(page, mask, 400, 180, 1, 10);
                second = DrawGlyphs(page, mask, 370, 180, 1, 10);
                break;
            case "joined-with-seam":
                DrawJoinedBubbles(page, 3, (330, 300, 130, 180), (520, 300, 130, 180));
                Cv2.Line(page, new Point(429, 100), new Point(429, 500), Scalar.Black, 2);
                first = DrawGlyphs(page, mask, 440, 200, 1, 10);
                second = DrawGlyphs(page, mask, 410, 200, 1, 10);
                break;
            case "stacked-with-rule":
                DrawBox(page, new Rect(100, 100, 500, 300));
                Cv2.Line(page, new Point(100, 219), new Point(600, 219), Scalar.Black, 2);
                first = DrawGlyphs(page, mask, 250, 200, 8, 1);
                second = DrawGlyphs(page, mask, 250, 226, 8, 1);
                break;
            default:
                first = DrawGlyphs(page, mask, 500, 180, 1, 10);
                second = DrawGlyphs(page, mask, 200, 180, 1, 10);
                break;
        }
        DilateLikeDetector(mask);
        // 읽기 순서와 다르게 넣는다 — 합칠 것이 없으면 순서도 손대지 않는다
        var blocks = new[] { BlockOf(second, 3), BlockOf(first, 3) };

        Assert.Equal(blocks, BubbleSplitter.MergeSiblings(page, mask, blocks));
    }

    [Theory]
    [InlineData("side-by-side")]   // 좌우로 겹친 두 풍선
    [InlineData("stacked")]        // 위아래로 겹친 두 풍선
    [InlineData("diagonal")]       // 비스듬히 겹친 두 풍선
    [InlineData("small-on-big")]   // 큰 풍선 옆에 작은 풍선이 붙었다
    [InlineData("cut-by-page-edge")]   // 위아래로 겹친 두 풍선 — 위 풍선이 쪽 위 가장자리에 잘렸다(흰 영역이 쪽 끝에 닿는다)
    public void MergeSiblings_OverlappedBubblesWithoutSeam_KeepOneBlockPerBubble(string layout)
    {
        // 이음선 없이 안이 통째로 이어진 겹친 풍선 — 흰 영역은 하나지만 윤곽이 양쪽에서 잘록하게 패어 있다(목).
        // 목을 사이에 둔 두 글은 다른 풍선의 대사다: 합치지 않고 풍선마다 제 자리에 식자한다
        using var page = SolidPage(900, 700, 150);
        using var mask = EmptyMask(page);
        Rect first, second;
        switch (layout)
        {
            case "side-by-side":
                DrawJoinedBubbles(page, 3, (330, 300, 130, 180), (520, 300, 130, 180));
                first = DrawGlyphs(page, mask, 440, 220, 3, 9);
                second = DrawGlyphs(page, mask, 340, 220, 3, 9);
                break;
            case "stacked":
                DrawJoinedBubbles(page, 3, (400, 220, 150, 110), (400, 400, 150, 110));
                first = DrawGlyphs(page, mask, 330, 200, 8, 4);
                second = DrawGlyphs(page, mask, 330, 335, 8, 4);
                break;
            case "cut-by-page-edge":
                DrawJoinedBubbles(page, 3, (400, 50, 110, 80), (400, 180, 110, 80));   // 넓이는 쪽의 8%쯤
                first = DrawGlyphs(page, mask, 357, 15, 5, 4);
                second = DrawGlyphs(page, mask, 357, 150, 5, 4);
                break;
            case "diagonal":
                DrawJoinedBubbles(page, 3, (300, 250, 140, 120), (480, 380, 140, 120));
                first = DrawGlyphs(page, mask, 412, 290, 3, 5);
                second = DrawGlyphs(page, mask, 310, 240, 3, 5);
                break;
            default:
                DrawJoinedBubbles(page, 3, (360, 320, 190, 220), (600, 300, 90, 110));
                first = DrawGlyphs(page, mask, 570, 250, 3, 6);
                second = DrawGlyphs(page, mask, 470, 250, 3, 9);
                break;
        }
        DilateLikeDetector(mask);
        var blocks = new[] { BlockOf(first, 3), BlockOf(second, 3) };

        Assert.Equal(blocks, BubbleSplitter.MergeSiblings(page, mask, blocks));
    }

    [Fact]
    public void NeckLine_BlocksOffTheLineThroughTheNeck_StillFindsTheNeckBetweenThem()
    {
        // 비스듬히 겹친 두 풍선 — 글 블록이 제 풍선의 한쪽에 치우쳐 있으면 두 블록 중심을 이은 선이 목을 비켜 지나간다
        // (실측 2026-11-16: 뾰족한 풍선 둘이 비스듬히 겹친 곳에서 한 블록이 효과음까지 품어 길쭉했다 — 목은 찾았는데 "중심선이 목을 지나야 한다"에 걸려
        //  두 대사가 한 블록으로 합쳐지고 글이 풍선 밖으로 나갔다). 목이 두 블록을 서로 다른 쪽으로 가르면 겹친 풍선이다
        using var page = SolidPage(900, 700, 150);
        DrawJoinedBubbles(page, 3, (300, 250, 140, 120), (480, 380, 140, 120));
        using var gray = new Mat();
        Cv2.CvtColor(page, gray, ColorConversionCodes.BGR2GRAY);
        var upper = new DetectedBlock(360, 150, 420, 230, 1f, true);    // 왼쪽 위 풍선의 오른쪽 위
        var lower = new DetectedBlock(530, 330, 590, 410, 1f, true);    // 오른쪽 아래 풍선의 오른쪽
        var sameLobe = new DetectedBlock(200, 220, 260, 300, 1f, true); // 왼쪽 위 풍선의 왼쪽

        Assert.NotNull(BubbleSplitter.NeckLine(gray, upper, lower));
        Assert.Null(BubbleSplitter.NeckLine(gray, upper, sameLobe));
    }

    [Fact]
    public void MergeSiblings_ChainOfThreeOverlappedBubbles_KeepsThreeBlocks()
    {
        using var page = SolidPage(1000, 600, 150);
        using var mask = EmptyMask(page);
        DrawJoinedBubbles(page, 3, (250, 300, 130, 180), (440, 300, 130, 180), (630, 300, 130, 180));
        var blocks = new[]
        {
            BlockOf(DrawGlyphs(page, mask, 560, 220, 3, 9), 3),
            BlockOf(DrawGlyphs(page, mask, 468, 220, 3, 9), 3),   // 가운데 풍선 — 오른쪽 목 옆
            BlockOf(DrawGlyphs(page, mask, 372, 220, 3, 9), 3),   // 가운데 풍선 — 왼쪽 목 옆
            BlockOf(DrawGlyphs(page, mask, 270, 220, 3, 9), 3),
        };
        DilateLikeDetector(mask);

        var result = BubbleSplitter.MergeSiblings(page, mask, blocks);

        // 가운데 풍선의 두 기둥만 합쳐진다 — 양옆 풍선의 글은 따로
        Assert.Equal(new[]
        {
            blocks[0],
            new DetectedBlock(blocks[2].X1, blocks[2].Y1, blocks[1].X2, blocks[1].Y2, 0.9f, true),
            blocks[3],
        }, result);
    }

    [Theory]
    [InlineData("tail")]         // 꼬리 달린 풍선 — 꼬리 양옆의 패임은 두 글 사이를 지나지 않는다
    [InlineData("cloud")]        // 구름 풍선 — 패임이 촘촘하고 얕다
    [InlineData("burst")]        // 외침 풍선(뾰족뾰족) — 가시 사이의 패임
    [InlineData("almost-one")]   // 거의 다 겹친 두 타원 — 목이 풍선 폭과 다름없다(한 풍선)
    [InlineData("box-notch")]    // 한쪽 귀퉁이만 팬 상자 — 맞은편에 짝이 없다
    [InlineData("unframed")]     // 테두리 없는 흰 바탕의 글
    public void MergeSiblings_ColumnsOfOneBubbleWithConcaveOutline_StillBecomeOneBlock(string layout)
    {
        // 겹친 풍선을 가르는 기준이 한 풍선 안의 글 기둥을 가르면 안 된다(2026-11-10에 되돌린 PinchedBetween의 실패) — 윤곽이 패인 풍선도 예전처럼 한 블록
        using var page = SolidPage(900, 700, layout == "unframed" ? 255 : 150);
        using var mask = EmptyMask(page);
        switch (layout)
        {
            case "tail":
                DrawBubble(page, 400, 300, 200, 220);
                Cv2.FillConvexPoly(page, new[] { new Point(380, 500), new Point(430, 500), new Point(400, 640) }, Scalar.White);
                Cv2.Line(page, new Point(378, 518), new Point(400, 642), Scalar.Black, 3);
                Cv2.Line(page, new Point(432, 518), new Point(400, 642), Scalar.Black, 3);
                break;
            case "cloud":
                for (int pass = 0; pass < 2; pass++)
                    for (int k = 0; k < 14; k++)
                    {
                        double t = 2 * Math.PI * k / 14;
                        var c = new Point(400 + (int)(170 * Math.Cos(t)), 300 + (int)(190 * Math.Sin(t)));
                        Cv2.Circle(page, c, pass == 0 ? 58 : 55, pass == 0 ? Scalar.Black : Scalar.White, -1);
                    }
                Cv2.Ellipse(page, new Point(400, 300), new Size(170, 190), 0, 0, 360, Scalar.White, -1);
                break;
            case "burst":
            {
                var pts = new List<Point>();
                for (int k = 0; k < 24; k++)
                {
                    double t = 2 * Math.PI * k / 24, r = k % 2 == 0 ? 1.0 : 0.72;
                    pts.Add(new Point(400 + (int)(230 * r * Math.Cos(t)), 300 + (int)(250 * r * Math.Sin(t))));
                }
                Cv2.FillPoly(page, new[] { pts.ToArray() }, Scalar.White);
                Cv2.Polylines(page, new[] { pts.ToArray() }, true, Scalar.Black, 3);
                break;
            }
            case "almost-one":
                DrawJoinedBubbles(page, 3, (370, 300, 180, 220), (430, 300, 180, 220));
                break;
            case "box-notch":
                DrawBox(page, new Rect(200, 100, 400, 420));
                Cv2.Rectangle(page, new Rect(385, 97, 30, 60), new Scalar(150, 150, 150), -1);
                Cv2.Rectangle(page, new Rect(385, 97, 30, 60), Scalar.Black, 3);
                break;
        }
        var first = DrawGlyphs(page, mask, 410, 200, 3, 9);
        var second = DrawGlyphs(page, mask, 322, 200, 3, 9);
        DilateLikeDetector(mask);
        var a = BlockOf(first, 3);
        var b = BlockOf(second, 3);

        var merged = Assert.Single(BubbleSplitter.MergeSiblings(page, mask, new[] { a, b }));

        Assert.Equal(new DetectedBlock(b.X1, a.Y1, a.X2, a.Y2, 0.9f, true), merged);
    }

    [Fact]
    public void MergeSiblings_ChainOfColumns_MergesTransitivelyAndSortsInReadingOrder()
    {
        using var page = SolidPage(900, 700, 150);
        using var mask = EmptyMask(page);
        DrawBubble(page, 330, 350, 200, 220);
        DrawBubble(page, 720, 300, 120, 150);
        // 왼쪽 풍선: 기둥 셋이 이웃끼리만 가깝다 (양 끝 기둥은 서로 멀다)
        var c1 = BlockOf(DrawGlyphs(page, mask, 420, 200, 1, 10), 3);
        var c2 = BlockOf(DrawGlyphs(page, mask, 385, 200, 1, 10), 3);
        var c3 = BlockOf(DrawGlyphs(page, mask, 350, 200, 1, 10), 3);
        // 오른쪽 풍선: 같은 높이에서 시작하는 기둥 하나
        var other = BlockOf(DrawGlyphs(page, mask, 700, 200, 1, 6), 3);
        DilateLikeDetector(mask);

        var result = BubbleSplitter.MergeSiblings(page, mask, new[] { c3, other, c1, c2 });

        // 일본 만화 읽기 순서: 위→아래, 같은 높이면 오른쪽→왼쪽
        Assert.Equal(new[]
        {
            other,
            new DetectedBlock(c3.X1, c1.Y1, c1.X2, c1.Y2, c1.Confidence, true),
        }, result);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void MergeSiblings_FewerThanTwoBlocks_ReturnsThemAsIs(int count)
    {
        // 합칠 상대가 없으면 그림도 보지 않는다 — 빈 Mat이어도 된다
        using var page = new Mat();
        using var mask = new Mat();
        var blocks = new[] { new DetectedBlock(10, 20, 30, 40, 0.5f, true) }.Take(count).ToArray();

        Assert.Equal(blocks, BubbleSplitter.MergeSiblings(page, mask, blocks));
    }

    private static bool Covers(DetectedBlock b, Rect r) =>
        b.X1 <= r.X && b.Y1 <= r.Y && b.X2 >= r.Right && b.Y2 >= r.Bottom;

    private static bool Touches(DetectedBlock b, Rect r) =>
        b.X1 < r.Right && r.X < b.X2 && b.Y1 < r.Bottom && r.Y < b.Y2;
}
