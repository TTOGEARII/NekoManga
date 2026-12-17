using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.EditionOverlayTests;

namespace NekoManga.Core.Tests;

/// <summary>글 자리 짝짓기(<see cref="EditionOverlay.SwapRegions"/>): 전의 방식이 못 옮긴 자리를 두 판의 글자 감지 자리끼리 갈아 끼움.
/// 지키는 것: 번역본 글이 그 자리로 오고(칸이 옮겨진 판은 그만큼 당겨서), 막대·다른 블록의 글·두 판에 같은 글·둘레가 안 맞는 자리는 안 건드림</summary>
public class EditionOverlaySwapTests
{
    private static readonly Rect ArtArea = new(100, 200, 800, 800);
    private static readonly Rect TextAt = new(400, 450, 180, 180);

    /// <summary>그림 위 흰 상자의 글: 그림(톤·선)과 흰 상자는 두 판이 같고 글만 seed로 다름</summary>
    private static Mat Page(int textSeed, int artSeed = 3, Rect? text = null, int cell = 30)
    {
        var img = White();
        Art(img, ArtArea, artSeed);
        var t = text ?? TextAt;
        Cv2.Rectangle(img, Grow(t, 12), Scalar.All(255), -1);
        Glyphs(img, t, textSeed, cell: cell);
        return img;
    }

    /// <summary>쪽을 오른쪽으로 dx만큼 옮김 (드러난 자리는 흰색)</summary>
    private static Mat Moved(Mat page, int dx)
    {
        var o = White();
        using var from = new Mat(page, new Rect(0, 0, page.Width - dx, page.Height));
        using var to = new Mat(o, new Rect(dx, 0, page.Width - dx, page.Height));
        from.CopyTo(to);
        return o;
    }

    private static List<RegionSwap> Swap(Mat a, Mat b, Mat baseMask, Mat donorMask, IReadOnlyList<Rect> sites, Mat? censor = null) =>
        EditionOverlay.SwapRegions(a, b, null, baseMask, sites, Enumerable.Range(0, sites.Count), donorMask, censor);

    [Fact]
    public void ALeftSite_GetsTheTranslatedTextTheDetectorFound()
    {
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);

        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(new Point(0, 0), swap.Shift);
        Assert.Equal(0, Differ(result, b, Grow(TextAt, 4)));
        Assert.Equal(0, Differ(result, a, new Rect(120, 220, 200, 200)));
        swap.Dispose();
    }

    [Fact]
    public void APageMovedInTheTranslatedEdition_TheTextIsTakenFromWhereItMoved()
    {
        // 번역본은 그림·글이 오른쪽으로 30px: 그 자리의 어긋남을 재 번역본 글을 받는 쪽 글 자리에 얹음
        using var a = Page(1);
        using var unmoved = Page(2, cell: 40);
        using var b = Moved(unmoved, 30);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, new Rect(TextAt.X + 30, TextAt.Y, TextAt.Width, TextAt.Height));

        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(new Point(30, 0), swap.Shift);
        Assert.Equal(0, Differ(result, unmoved, Grow(TextAt, 4)));
        swap.Dispose();
    }


    [Fact]
    public void ShiftedBlocks_FindsABlockWhoseSurroundingsMovedInTheTranslatedEdition()
    {
        // 번역본은 그림·글이 오른쪽으로 30px: 그 블록을 어긋남과 함께 찾음
        using var a = Page(1);
        using var unmoved = Page(2, cell: 40);
        using var b = Moved(unmoved, 30);
        using var baseMask = MaskOf(a, TextAt);

        var found = EditionOverlay.ShiftedBlocks(a, b, baseMask, [TextAt]);

        var one = Assert.Single(found);
        Assert.Equal(0, one.Site);
        Assert.Equal(new Point(30, 0), one.Shift);
    }

    [Fact]
    public void ShiftedBlocks_LeavesABlockInPlaceAlone()
    {
        // 제자리 블록(글만 다름)은 안 찾음 — 전의 방식 그대로
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        using var baseMask = MaskOf(a, TextAt);

        Assert.Empty(EditionOverlay.ShiftedBlocks(a, b, baseMask, [TextAt]));
    }


    [Fact]
    public void ShiftedBlocks_FindsAShiftedBlock_WhoseSurroundingsTheTranslatedEditionPaintedOver()
    {
        // 번역본은 칸이 오른쪽으로 30px 옮겨졌고 글 곁을 넓게 희게 칠함 (가로 글을 넣으며 풍선을 다시 그림): 곁은 그대로도 옮긴 것도 안 맞으니 둘레를 따라 찾음
        using var a = Page(1);
        using var unmoved = White();
        Art(unmoved, ArtArea, 3);
        Cv2.Rectangle(unmoved, new Rect(314, 394, 322, 292), Scalar.All(255), -1);
        using var b = Moved(unmoved, 30);
        using var baseMask = MaskOf(a, TextAt);

        var found = EditionOverlay.ShiftedBlocks(a, b, baseMask, [TextAt]);

        var one = Assert.Single(found);
        Assert.Equal(new Point(30, 0), one.Shift);
    }

    [Fact]
    public void ShiftedBlocks_LeavesABlockWhoseBubbleStayedInPlace()
    {
        // 칸은 오른쪽으로 30px 옮겨졌어도 글 곁(풍선 둘레)은 제자리면 안 찾음 — 전의 방식 그대로
        using var a = Page(1);
        using var unmoved = Page(2, cell: 40);
        using var b = Moved(unmoved, 30);
        var stay = Grow(TextAt, 45);
        using (var from = new Mat(unmoved, stay))
        using (var to = new Mat(b, stay)) from.CopyTo(to);
        using var baseMask = MaskOf(a, TextAt);

        Assert.Empty(EditionOverlay.ShiftedBlocks(a, b, baseMask, [TextAt]));
    }

    [Fact]
    public void ASiteTheEarlierWayMoved_IsReplacedOnlyByASwapPulledFromWhereItMoved()
    {
        // 전의 방식이 옮긴 자리는 어긋남만큼 당긴 갈아 끼우기만 받음 (제자리 갈아 끼우기는 버림 — 전의 결과 그대로), 못 옮긴 자리는 제자리도 받음
        var moved = new OverlaySite(TextAt, OverlayOutcome.MovedAsPiece, false);
        var left = new OverlaySite(TextAt, OverlayOutcome.NotOnPaper, false);
        using var still = new RegionSwap(0, TextAt, new Point(0, 0), new Mat());
        using var nudged = new RegionSwap(0, TextAt, new Point(2, -1), new Mat());
        using var pulled = new RegionSwap(0, TextAt, new Point(30, 0), new Mat());

        Assert.False(EditionOverlay.UsesSwap(moved, still));
        Assert.False(EditionOverlay.UsesSwap(moved, nudged));
        Assert.True(EditionOverlay.UsesSwap(moved, pulled));
        Assert.True(EditionOverlay.UsesSwap(left, still));
    }


    [Fact]
    public void WithoutSites_DropsOnlyWhatTheShiftedBlockAloneBroughtOver()
    {
        // 옮길 자리의 덩어리 셋: 빼는 블록에만 닿음(빠짐 — 못 옮긴 자리가 닿아도) · 빼는 블록과 계속 옮기는 블록 둘 다에 닿음(그대로) · 계속 옮기는 블록에만 닿음(그대로)
        using var copy = new Mat(600, 600, MatType.CV_8UC1, Scalar.All(0));
        var onlyShifted = new Rect(20, 20, 80, 80);
        var shared = new Rect(200, 20, 200, 80);
        var onlyKept = new Rect(450, 300, 80, 80);
        foreach (var r in new[] { onlyShifted, shared, onlyKept }) copy.Rectangle(r, Scalar.All(255), -1);
        var sites = new List<OverlaySite>
        {
            new(new Rect(30, 30, 40, 40), OverlayOutcome.MovedAsPiece, false),   // 빼는 블록 (0)
            new(new Rect(210, 30, 40, 40), OverlayOutcome.Moved, false),         // 빼는 블록 (1) — 같이 쓰는 덩어리에 닿음
            new(new Rect(330, 30, 40, 40), OverlayOutcome.MovedAsPiece, false),  // 계속 옮기는 블록 — 같이 쓰는 덩어리에 닿음
            new(new Rect(460, 310, 40, 40), OverlayOutcome.Moved, false),        // 계속 옮기는 블록
            new(new Rect(60, 60, 30, 30), OverlayOutcome.NotOnPaper, false),     // 못 옮긴 자리 — 빼는 블록만의 덩어리에 닿음
        };

        using var kept = EditionOverlay.WithoutSites(copy, sites, new HashSet<int> { 0, 1 });

        Assert.Equal(0, Cv2.CountNonZero(new Mat(kept, onlyShifted)));
        Assert.Equal(shared.Width * shared.Height, Cv2.CountNonZero(new Mat(kept, shared)));
        Assert.Equal(onlyKept.Width * onlyKept.Height, Cv2.CountNonZero(new Mat(kept, onlyKept)));
    }


    [Fact]
    public void WithoutSites_JudgesPiecesByTheirShapeBeforeTheStrayInkWasTakenOut()
    {
        // 조각에서 떠돌이 먹을 빼면 한 덩어리가 끊길 수 있음: 덩어리 주인은 빼기 전 꼴(옮길 자리 ∪ 떠돌이)로 봐 계속 옮기는 블록과 이어진 쪽을 안 버림
        using var copy = new Mat(600, 600, MatType.CV_8UC1, Scalar.All(0));
        var nearShifted = new Rect(20, 20, 80, 80);
        var nearKept = new Rect(300, 20, 80, 80);
        var bridge = new Rect(100, 50, 200, 6);                                     // 두 덩어리를 잇던 떠돌이 먹 (빼고 나면 끊김)
        copy.Rectangle(nearShifted, Scalar.All(255), -1);
        copy.Rectangle(nearKept, Scalar.All(255), -1);
        using var joined = copy.Clone();
        joined.Rectangle(bridge, Scalar.All(255), -1);
        var sites = new List<OverlaySite>
        {
            new(new Rect(30, 30, 40, 40), OverlayOutcome.MovedAsPiece, false),    // 빼는 블록
            new(new Rect(310, 30, 40, 40), OverlayOutcome.MovedAsPiece, false),   // 계속 옮기는 블록
        };

        using var split = EditionOverlay.WithoutSites(copy, sites, new HashSet<int> { 0 });
        using var whole = EditionOverlay.WithoutSites(copy, sites, new HashSet<int> { 0 }, joined);

        Assert.Equal(0, Cv2.CountNonZero(new Mat(split, nearShifted)));             // (끊긴 꼴로 보면 버려짐)
        Assert.Equal(nearShifted.Width * nearShifted.Height, Cv2.CountNonZero(new Mat(whole, nearShifted)));
        Assert.Equal(0, Cv2.CountNonZero(new Mat(whole, bridge)));                  // 잇던 떠돌이는 그대로 안 옮김
    }


    [Fact]
    public void WithoutStale_DropsTheEarlierCopyWhereTheShiftedSwapTookItsTextFrom()
    {
        // 어긋남 (30,0)으로 갈아 끼운 자리: 번역본의 그 글은 원래 자리(얹을 자리 + 30)에 있고 전의 방식이 그 자리를 그대로 옮겼음 →
        // 그 자리를 옮길 자리에서 빼 두 겹이 안 되게. 계속 옮기는 다른 블록의 상자 둘레는 그대로
        using var copy = new Mat(400, 400, MatType.CV_8UC1, Scalar.All(0));
        var pasted = new Rect(100, 100, 60, 40);
        var stale = new Rect(130, 100, 60, 40);
        var elsewhere = new Rect(200, 300, 50, 50);
        copy.Rectangle(stale, Scalar.All(255), -1);
        copy.Rectangle(elsewhere, Scalar.All(255), -1);
        using var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(10, 10, 60, 40), Scalar.All(255), -1);
        var swaps = new List<RegionSwap> { new(0, new Rect(90, 90, 80, 60), new Point(30, 0), mask) };
        var sites = new List<OverlaySite>
        {
            new(pasted, OverlayOutcome.MovedAsPiece, false),                       // 갈아 끼운 블록
            new(elsewhere, OverlayOutcome.Moved, false),                           // 계속 옮기는 블록 (멂)
            new(new Rect(185, 95, 20, 50), OverlayOutcome.MovedAsPiece, false),    // 계속 옮기는 블록 — 원래 글 자리 끝에 걸침
        };

        using var kept = EditionOverlay.WithoutStale(copy, sites, swaps);

        Assert.Equal(0, Cv2.CountNonZero(new Mat(kept, new Rect(130, 100, 47, 40))));          // 원래 글 자리는 뺌
        Assert.Equal(13 * 40, Cv2.CountNonZero(new Mat(kept, new Rect(177, 100, 13, 40))));    // 걸친 블록 상자 둘레 8px 안은 그대로
        Assert.Equal(50 * 50, Cv2.CountNonZero(new Mat(kept, elsewhere)));
    }


    [Fact]
    public void WithoutStale_AlsoClearsWhereTheShiftedSwapLaysItsText()
    {
        // 어긋남 (30,0)으로 갈아 끼울 자리에 전의 방식이 어긋난 번역본을 깔아 둠: 그 픽셀은 덮지 않는 자리라 바른 획이 막혀 흰 띠로 빠짐 →
        // 얹을 자리(갈아 끼울 마스크)도 옮길 자리에서 뺌. 계속 옮기는 블록의 상자 둘레는 그대로
        using var copy = new Mat(400, 400, MatType.CV_8UC1, Scalar.All(0));
        copy.Rectangle(new Rect(100, 100, 60, 40), Scalar.All(255), -1);
        using var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(10, 10, 60, 40), Scalar.All(255), -1);
        var swaps = new List<RegionSwap> { new(0, new Rect(90, 90, 80, 60), new Point(30, 0), mask) };
        var sites = new List<OverlaySite>
        {
            new(new Rect(100, 100, 60, 40), OverlayOutcome.NotOnPaper, false),     // 갈아 끼운 블록 (전에 못 옮김)
            new(new Rect(95, 95, 10, 50), OverlayOutcome.Moved, false),            // 계속 옮기는 블록 — 얹을 자리 왼쪽 끝에 걸침
        };

        using var kept = EditionOverlay.WithoutStale(copy, sites, swaps);

        Assert.Equal(0, Cv2.CountNonZero(new Mat(kept, new Rect(113, 100, 17, 40))));          // 얹을 자리만인 곳 (원래 글 자리는 130부터)도 뺌
        Assert.Equal(13 * 40, Cv2.CountNonZero(new Mat(kept, new Rect(100, 100, 13, 40))));    // 걸친 블록 상자 둘레 8px 안은 그대로
    }


    [Fact]
    public void WithoutStale_ClearsWhereTheShiftedSwapErasesTheOriginal_Too()
    {
        // 흰 바탕 갈아 끼우기(원문은 지우고 새 글 획만 얹음): 지울 원문 자리에 깐 어긋난 번역본도 빼야 원문 자리가 깨끗이 지워짐
        using var copy = new Mat(400, 400, MatType.CV_8UC1, Scalar.All(0));
        copy.Rectangle(new Rect(100, 100, 60, 40), Scalar.All(255), -1);
        using var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(40, 10, 10, 40), Scalar.All(255), -1);            // 새 글 획 (쪽 130~140)
        using var erase = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        erase.Rectangle(new Rect(10, 10, 20, 40), Scalar.All(255), -1);           // 지울 원문 (쪽 100~120)
        var swaps = new List<RegionSwap> { new(0, new Rect(90, 90, 80, 60), new Point(30, 0), mask, erase) };
        var sites = new List<OverlaySite> { new(new Rect(100, 100, 60, 40), OverlayOutcome.NotOnPaper, false) };

        using var kept = EditionOverlay.WithoutStale(copy, sites, swaps);

        Assert.Equal(0, Cv2.CountNonZero(new Mat(kept, new Rect(100, 100, 20, 40))));          // 지울 원문 자리
        Assert.Equal(10 * 40, Cv2.CountNonZero(new Mat(kept, new Rect(145, 100, 10, 40))));    // 마스크·원래 글 자리 밖은 그대로
    }


    [Fact]
    public void WithoutStale_RectsRunningOffThePage_AreClipped()
    {
        // 쪽 끝의 갈아 끼우기: 원래 글 자리가 쪽 밖으로 나가도 쪽 안 몫만 뺌
        using var copy = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(255));
        using var mask = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(255));
        var swaps = new List<RegionSwap> { new(0, new Rect(150, 150, 40, 40), new Point(30, 30), mask) };
        var sites = new List<OverlaySite> { new(new Rect(155, 155, 30, 30), OverlayOutcome.NotOnPaper, false) };

        using var kept = EditionOverlay.WithoutStale(copy, sites, swaps);

        Assert.Equal(0, Cv2.CountNonZero(new Mat(kept, new Rect(150, 150, 40, 40))));          // 얹을 자리
        Assert.Equal(0, Cv2.CountNonZero(new Mat(kept, new Rect(180, 180, 20, 20))));          // 원래 글 자리의 쪽 안 몫
        Assert.Equal(200 * 200 - (40 * 40 + 20 * 20 - 10 * 10), Cv2.CountNonZero(kept));
    }

    [Fact]
    public void WithoutStale_LeavesTheCopyAlone_ForASwapInPlace()
    {
        // 제자리 갈아 끼우기(어긋남 0)는 원래 글 자리 = 얹을 자리라 뺄 것 없음
        using var copy = new Mat(400, 400, MatType.CV_8UC1, Scalar.All(0));
        copy.Rectangle(new Rect(100, 100, 60, 40), Scalar.All(255), -1);
        using var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(255));
        var swaps = new List<RegionSwap> { new(0, new Rect(90, 90, 80, 60), new Point(0, 0), mask) };
        var sites = new List<OverlaySite> { new(new Rect(100, 100, 60, 40), OverlayOutcome.NotOnPaper, false) };

        using var kept = EditionOverlay.WithoutStale(copy, sites, swaps);

        Assert.Equal(60 * 40, Cv2.CountNonZero(kept));
    }


    [Fact]
    public void CopyBeforeSwaps_DropsWhatTheSwappedBlockAloneBrought_AndWhereItsShiftedTextCameFrom()
    {
        // 갈아 끼우기와 같이 얹을 옮길 자리: 갈아 끼운 블록만 가져온 덩어리는 빠지고, 계속 옮기는 블록에 닿아 남는 덩어리에서도 어긋난 채 옮긴 같은 글 자리는 빠짐 (두 겹 방지)
        var copy = new Mat(400, 400, MatType.CV_8UC1, Scalar.All(0));
        var alone = new Rect(95, 145, 30, 20);                                      // 갈아 끼운 블록 상자 둘레에만 닿음
        var stale = new Rect(130, 100, 60, 40);                                     // 어긋난 채 옮긴 같은 글 — 계속 옮기는 블록 상자에 걸침
        copy.Rectangle(alone, Scalar.All(255), -1);
        copy.Rectangle(stale, Scalar.All(255), -1);
        var sites = new List<OverlaySite>
        {
            new(new Rect(100, 100, 60, 40), OverlayOutcome.MovedAsPiece, false),   // 갈아 끼운 블록
            new(new Rect(185, 95, 20, 50), OverlayOutcome.MovedAsPiece, false),    // 계속 옮기는 블록
        };
        using var plan = new OverlayPlan(copy, sites);
        using var mask = new Mat(60, 80, MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(10, 10, 60, 40), Scalar.All(255), -1);
        var swaps = new List<RegionSwap> { new(0, new Rect(90, 90, 80, 60), new Point(30, 0), mask) };

        using var copied = EditionOverlay.CopyBeforeSwaps(plan, swaps, new HashSet<int> { 0 });

        Assert.Equal(0, Cv2.CountNonZero(new Mat(copied, alone)));
        Assert.Equal(0, Cv2.CountNonZero(new Mat(copied, new Rect(130, 100, 47, 40))));        // 원래 글 자리는 뺌
        Assert.Equal(13 * 40, Cv2.CountNonZero(new Mat(copied, new Rect(177, 100, 13, 40))));  // 계속 옮기는 블록 상자 둘레 8px 안은 그대로
    }

    [Fact]
    public void CopyBeforeSwaps_JudgesPiecesByTheirShapeBeforeTheStrayInkWasTakenOut()
    {
        // 떠돌이 먹을 빼 끊긴 조각: 덩어리 주인은 빼기 전 꼴(옮길 자리 ∪ 떠돌이)로 봐 계속 옮기는 블록과 이어진 쪽을 안 버림
        var copy = new Mat(600, 600, MatType.CV_8UC1, Scalar.All(0));
        var nearShifted = new Rect(20, 20, 80, 80);
        var nearKept = new Rect(300, 20, 80, 80);
        copy.Rectangle(nearShifted, Scalar.All(255), -1);
        copy.Rectangle(nearKept, Scalar.All(255), -1);
        var stray = new Mat(600, 600, MatType.CV_8UC1, Scalar.All(0));
        stray.Rectangle(new Rect(100, 50, 200, 6), Scalar.All(255), -1);            // 두 덩어리를 잇던 떠돌이 먹
        var sites = new List<OverlaySite>
        {
            new(new Rect(30, 30, 40, 40), OverlayOutcome.MovedAsPiece, false),    // 갈아 끼운 블록 (제자리)
            new(new Rect(310, 30, 40, 40), OverlayOutcome.MovedAsPiece, false),   // 계속 옮기는 블록
        };
        using var plan = new OverlayPlan(copy, sites, stray: stray);
        using var mask = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(255));
        var swaps = new List<RegionSwap> { new(0, new Rect(30, 30, 40, 40), new Point(0, 0), mask) };

        using var copied = EditionOverlay.CopyBeforeSwaps(plan, swaps, new HashSet<int> { 0 });

        Assert.Equal(nearShifted.Width * nearShifted.Height, Cv2.CountNonZero(new Mat(copied, nearShifted)));
        Assert.Equal(0, Cv2.CountNonZero(new Mat(copied, new Rect(100, 50, 200, 6))));          // 잇던 떠돌이는 그대로 안 옮김
    }

    [Fact]
    public void ABarTheDetectorTookForText_BesideTheTranslatedText_IsNotBroughtOver()
    {
        // 감지기가 글 곁의 검은 막대도 글로 잡음: 막대는 빼고 글만 갈아 끼움
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        var bar = new Rect(TextAt.Right + 4, TextAt.Y, 22, 160);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, new Rect(TextAt.X, TextAt.Y, TextAt.Width + 40, TextAt.Height));

        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(0, Differ(result, b, TextAt));
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 8, bar.Y, bar.Width - 8, bar.Height)));
        swap.Dispose();
    }


    [Fact]
    public void ABarJoinedToTheTranslatedText_TheDetectorTookAsOneText_LeavesTheSite()
    {
        // 번역본의 검은 막대가 새 글에 붙어 감지기가 한 덩어리의 글로 잡음: 글 획보다 굵은 새 검정이라 이 자리는 그대로
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        var bar = new Rect(TextAt.X + 120, TextAt.Y + 20, 26, 150);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);

        Assert.Empty(Swap(a, b, baseMask, donorMask, [TextAt]));
    }


    [Fact]
    public void WhatThePlanTookForABar_IsNotSwappedIn_EvenWhenTheDetectorTookItForText()
    {
        // 글 바로 아래의 가는 막대(막대 꼴 덩어리·굵은 검정에 안 걸림)를 감지기가 글로 잡음: 계획이 막대로 본 자리면 안 옮김
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        var bar = new Rect(TextAt.X + 20, TextAt.Bottom + 2, 140, 8);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, Grow(TextAt, 12));
        using var bars = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        bars.Rectangle(Grow(bar, 2), Scalar.All(255), -1);

        var swaps = EditionOverlay.SwapRegions(a, b, null, baseMask, [TextAt], [0], donorMask, null, null, bars);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(0, Differ(result, b, TextAt));
        Assert.Equal(0, Differ(result, a, bar));
        swap.Dispose();
    }

    [Fact]
    public void WhereTheTranslatedEditionDrewTheSurroundingsDifferently_NothingIsSwapped()
    {
        // 번역본의 그림도 풍선 자리도 다름 (다시 그려진 칸): 둘레·글 곁이 어느 어긋남으로도 안 맞아 그대로
        using var a = Page(1);
        var moved = new Rect(TextAt.X + 70, TextAt.Y + 50, TextAt.Width, TextAt.Height);
        using var b = Page(2, artSeed: 9, text: moved, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, moved);

        Assert.Empty(Swap(a, b, baseMask, donorMask, [TextAt]));
    }

    [Fact]
    public void ABubbleInPlace_WhoseSurroundingsTheTranslatedEditionDrewDifferently_StillGetsItsText()
    {
        // 그림은 달라도 풍선(흰 상자)은 제자리: 글 곁이 맞아 풍선 안의 글만 갈아 끼움
        using var a = Page(1);
        using var b = Page(2, artSeed: 9, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);

        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(0, Differ(result, b, TextAt));
        Assert.Equal(0, Differ(result, a, new Rect(120, 220, 200, 200)));
        swap.Dispose();
    }


    /// <summary>그림 위의 글 (흰 상자 없음): 받는 쪽은 글만, 번역본은 글(donorAt — 없으면 받는 쪽 글 자리) 둘레를 whiten px만큼 희게 칠하거나(0이면 안 칠함) 글에 흰 테(outline px)를 두름</summary>
    private static (Mat Base, Mat Donor, Mat BaseMask, Mat DonorMask) OverArt(int whiten = 0, int outline = 0, Rect? donorAt = null)
    {
        var at = donorAt ?? TextAt;
        var a = White();
        Art(a, ArtArea, 3);
        Glyphs(a, TextAt, 1);
        var b = White();
        Art(b, ArtArea, 3);
        if (whiten > 0) Cv2.Rectangle(b, Grow(at, whiten), Scalar.All(255), -1);
        if (outline > 0) Glyphs(b, at, 2, ink: 255, cell: 40, thickness: 3 + 2 * outline);
        Glyphs(b, at, 2, cell: 40);
        using var baseInk = White();
        Glyphs(baseInk, TextAt, 1);
        using var donorInk = White();
        Glyphs(donorInk, at, 2, cell: 40);
        return (a, b, MaskOf(baseInk, TextAt), MaskOf(donorInk, at));
    }

    [Fact]
    public void WhereTheTranslatedEditionWhitenedAroundItsText_OverArt_NothingIsSwapped()
    {
        // 그림 위의 글: 번역본은 위쪽 절반에 글을 넣으며 둘레를 넓게(30px) 희게 칠함 — 갈아 끼우면 아래쪽 원문 자리에 흰 바탕이 원문 꼴로 비치니 그대로 (번역으로 넘김)
        var (a, b, baseMask, donorMask) = OverArt(whiten: 30, donorAt: new Rect(TextAt.X, TextAt.Y, TextAt.Width, TextAt.Height / 2));
        using var _a = a; using var _b = b; using var _bm = baseMask; using var _dm = donorMask;
        var why = new List<string>();

        var swaps = EditionOverlay.SwapRegions(a, b, null, baseMask, [TextAt], [0], donorMask, null, why);

        Assert.Empty(swaps);
        Assert.Contains(why, w => w.EndsWith("background"));
    }

    [Fact]
    public void TranslatedTextWithAWhiteOutline_OverArt_IsSwapped()
    {
        // 번역본 글에 굵은 흰 테(7px)를 둘러도 그 둘레 그림이 같으면 갈아 끼움 (테는 글로 봄)
        var (a, b, baseMask, donorMask) = OverArt(outline: 7);
        using var _a = a; using var _b = b; using var _bm = baseMask; using var _dm = donorMask;

        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(0, Differ(result, b, TextAt));
        swap.Dispose();
    }


    [Fact]
    public void InAWhiteBubble_TheOriginalIsErasedWhite_AndOnlyTheTranslatedStrokesCome()
    {
        // 받는 쪽은 넓은 흰 상자의 글, 번역본은 흰 상자를 오른쪽 절반에만 다시 그려 원문 자리 왼쪽이 그림임:
        // 흰 바탕이면 원문은 흰색으로 지우고 번역본 글 획만 얹음 — 번역본의 그림이 원문 꼴로 비치지 않음
        var left = new Rect(TextAt.X, TextAt.Y, TextAt.Width / 2, TextAt.Height);
        var right = new Rect(TextAt.X + TextAt.Width / 2, TextAt.Y, TextAt.Width / 2, TextAt.Height);
        using var a = White();
        Art(a, ArtArea, 3);
        Cv2.Rectangle(a, Grow(TextAt, 12), Scalar.All(255), -1);
        Glyphs(a, TextAt, 1);
        using var b = White();
        Art(b, ArtArea, 3);
        Cv2.Rectangle(b, Grow(right, 12), Scalar.All(255), -1);
        Glyphs(b, right, 2, cell: 30);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, right);

        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        using var white = White();
        Assert.Equal(0, Differ(result, white, left));                              // 원문 자리 왼쪽은 흰색 (번역본 그림이 안 옴)
        Assert.Equal(0, Differ(result, b, right));                                 // 번역본 글은 옴
        swap.Dispose();
    }


    [Fact]
    public void AWhiteBubble_WhoseTranslatedTextSitsOnTone_IsNotSwapped()
    {
        // 받는 쪽은 흰 상자의 글, 번역본은 같은 자리의 글이 톤(200) 위에 있음 (다른 글·다시 그린 칸): 흰 바탕으로 보고 글 획만 얹지 않고, 원문 자리에 톤이 비치니 그대로
        using var a = Page(1);
        using var b = White();
        Art(b, ArtArea, 3);
        Cv2.Rectangle(b, Grow(TextAt, 30), Scalar.All(200), -1);
        Glyphs(b, TextAt, 2, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);
        var why = new List<string>();

        var swaps = EditionOverlay.SwapRegions(a, b, null, baseMask, [TextAt], [0], donorMask, null, why);

        Assert.Empty(swaps);
        Assert.Contains(why, w => w.EndsWith("background"));
    }

    [Fact]
    public void TheSameTextInBothEditions_IsNotSwapped()
    {
        using var a = Page(1);
        using var b = Page(1);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);

        Assert.Empty(Swap(a, b, baseMask, donorMask, [TextAt]));
    }

    [Fact]
    public void TranslatedTextReachingIntoAnotherBlock_LeavesTheSite()
    {
        // 번역본 글이 옆 블록 상자에 크게 걸침 (옆 블록의 글): 이 자리는 그대로
        var next = new Rect(TextAt.X, TextAt.Bottom + 30, TextAt.Width, 120);
        using var a = Page(1);
        Glyphs(a, next, 5);
        using var b = Page(2, cell: 40);
        Glyphs(b, new Rect(TextAt.X, TextAt.Bottom - 20, TextAt.Width, 160), 6, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using (var more = MaskOf(a, next)) Cv2.BitwiseOr(baseMask, more, baseMask);
        using var donorMask = MaskOf(b, new Rect(TextAt.X, TextAt.Y, TextAt.Width, TextAt.Height + 160));

        var swaps = EditionOverlay.SwapRegions(a, b, null, baseMask, [TextAt, next], [0], donorMask, null);

        Assert.Empty(swaps);
    }


    [Fact]
    public void ABlockRightBelow_DoesNotStopTheSwap_AndItsTextStays()
    {
        // 바로 아래에 맞닿은 블록: 그 블록의 글은 이 자리의 받는 쪽 글로 안 세고(그대로 남음) 이 자리는 갈아 끼움
        var next = new Rect(TextAt.X, TextAt.Bottom, TextAt.Width, 90);
        using var a = Page(1, text: new Rect(TextAt.X, TextAt.Y, TextAt.Width, TextAt.Height + 90));
        using var b = Page(2, text: TextAt, cell: 40);
        using (var keep = new Mat(a, next))
        using (var to = new Mat(b, next)) keep.CopyTo(to);
        using var baseMask = MaskOf(a, new Rect(TextAt.X, TextAt.Y, TextAt.Width, TextAt.Height + 90));
        using var donorMask = MaskOf(b, TextAt);

        var swaps = EditionOverlay.SwapRegions(a, b, null, baseMask, [TextAt, next], [0], donorMask, null);
        using var result = a.Clone();
        EditionOverlay.PasteSwaps(result, b, swaps);

        var swap = Assert.Single(swaps);
        Assert.Equal(0, Differ(result, b, new Rect(TextAt.X, TextAt.Y, TextAt.Width, TextAt.Height - 8)));
        Assert.Equal(0, Differ(result, a, next));
        swap.Dispose();
    }

    [Fact]
    public void TranslatedTextInACensorTheDetectorFound_IsNotSwapped()
    {
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);
        using var censor = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        censor.Rectangle(TextAt, Scalar.All(255), -1);

        Assert.Empty(Swap(a, b, baseMask, donorMask, [TextAt], censor));
    }


    [Fact]
    public void PasteSwaps_DoesNotCoverPixelsAlreadyBroughtOver()
    {
        // 전의 방식이 이미 옮긴 픽셀(keep)은 갈아 끼우기가 덮지 않음
        using var a = Page(1);
        using var b = Page(2, cell: 40);
        using var baseMask = MaskOf(a, TextAt);
        using var donorMask = MaskOf(b, TextAt);
        var swaps = Swap(a, b, baseMask, donorMask, [TextAt]);
        using var keep = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        var kept = new Rect(TextAt.X, TextAt.Y, TextAt.Width / 2, TextAt.Height);
        keep.Rectangle(kept, Scalar.All(255), -1);
        using var result = a.Clone();

        EditionOverlay.PasteSwaps(result, b, swaps, keep);

        Assert.Single(swaps);
        Assert.Equal(0, Differ(result, a, kept));
        Assert.Equal(0, Differ(result, b, new Rect(kept.Right + 4, TextAt.Y, TextAt.Width / 2 - 4, TextAt.Height)));
        foreach (var w in swaps) w.Dispose();
    }


    [Fact]
    public void PasteSwaps_ErasesEveryOriginalFirst_SoALaterEraseDoesNotWipeTextAlreadyBroughtOver()
    {
        // 앞 자리가 얹는 번역본 글 획이 뒤 자리의 지울 원문 자리에 걸침: 지우기를 먼저 다 하고 얹으니 앞 자리의 글이 남음
        using var basePage = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(255));
        using var donor = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(255));
        var stroke = new Rect(90, 90, 20, 6);
        donor.Rectangle(stroke, Scalar.All(0), -1);
        var win = new Rect(0, 0, 200, 200);
        var pasteA = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(0));
        pasteA.Rectangle(Grow(stroke, 3), Scalar.All(255), -1);
        var eraseB = new Mat(200, 200, MatType.CV_8UC1, Scalar.All(0));
        eraseB.Rectangle(new Rect(80, 80, 40, 40), Scalar.All(255), -1);
        var swaps = new[]
        {
            new RegionSwap(0, win, new Point(0, 0), pasteA),
            new RegionSwap(1, win, new Point(0, 0), new Mat(200, 200, MatType.CV_8UC1, Scalar.All(0)), eraseB),
        };

        EditionOverlay.PasteSwaps(basePage, donor, swaps);

        Assert.Equal(0, Differ(basePage, donor, stroke));
        foreach (var w in swaps) w.Dispose();
    }
}
