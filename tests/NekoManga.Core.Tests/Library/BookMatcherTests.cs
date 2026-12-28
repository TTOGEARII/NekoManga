using NekoManga.Core.Engine;
using static NekoManga.Core.Tests.HashTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>BookMatcher — 두 작품의 쪽을 차례대로 짝짓고 "X의 쪽이 Y 안에 다 있는가"를 본다. 지문은 손으로 만든다(그림 없음).
/// 여기서 틀리면 쪽이 모자란 작품을 근거로 다른 작품이 치워진다.</summary>
public class BookMatcherTests
{
    private static (int, int)[] Pairs(PairMatch m) => [.. m.Pairs];

    /// <summary>x를 맞댄 결과가 포함인지(쪽 수와 그림 쪽 수는 x에서 센다).</summary>
    private static bool Contains(PairMatch m, List<PageHash> x, int percent) =>
        BookMatcher.Contains(m, x.Count, x.Count(p => !p.IsBlank), percent);

    [Fact]
    public void SameSequence_PairsEveryPage()
    {
        var x = Pictures(1..7);

        var m = BookMatcher.Align(x, Pictures(1..7));

        Assert.Equal((6, 6), (m.Matched, m.Evidence));
        Assert.Equal([(0, 0), (1, 1), (2, 2), (3, 3), (4, 4), (5, 5)], Pairs(m));
        Assert.Equal(0, m.DiffRate);
        Assert.InRange(m.NeighbourRate, 0.35, 0.65);   // 이웃 쪽은 전혀 다른 그림이다
        Assert.True(Contains(m, x, 90));
    }

    [Fact]
    public void ExtraPagesInTheOtherBook_AtTheFrontMiddleAndEnd_DoNotBreakThePairing()
    {
        // 식자 크레딧·광고가 끼어든 번역본
        var x = Pictures(1, 2, 3, 4);
        var y = Pictures(90, 1, 2, 91, 3, 4, 92);

        var m = BookMatcher.Align(x, y);

        Assert.Equal(4, m.Matched);
        Assert.Equal([(0, 1), (1, 2), (2, 4), (3, 5)], Pairs(m));
        Assert.True(Contains(m, x, 90));
        // 거꾸로는 포함이 아니다: y의 7쪽 가운데 4쪽만 x에 있다
        Assert.False(Contains(BookMatcher.Align(y, x), y, 90));
    }

    [Fact]
    public void PagesMissingFromTheOtherBook_AreSimplyUnpaired()
    {
        var x = Pictures(1..7);
        var y = Pictures(1, 2, 4, 6);

        var m = BookMatcher.Align(x, y);

        Assert.Equal(4, m.Matched);
        Assert.Equal([(0, 0), (1, 1), (3, 2), (5, 3)], Pairs(m));
        Assert.False(Contains(m, x, 90));
    }

    [Fact]
    public void Order_IsKept_AReversedBookSharesOnlyOnePageInOrder()
    {
        var x = Pictures(1, 2, 3, 4, 5);
        var y = Pictures(5, 4, 3, 2, 1);

        var m = BookMatcher.Align(x, y);

        Assert.Equal(1, m.Matched);
    }

    [Fact]
    public void OnePage_IsPairedOnlyOnce()
    {
        // 같은 그림이 세 번 든 작품이 그 그림 한 장짜리 작품에 "다 들어 있다"가 되면 안 된다
        var x = Pictures(1, 1, 1, 2, 2);
        var y = Pictures(1, 2);

        var m = BookMatcher.Align(x, y);

        Assert.Equal(2, m.Matched);
        Assert.Equal(m.Pairs.Count, m.Pairs.Select(p => p.Y).Distinct().Count());
        Assert.Equal(m.Pairs.Count, m.Pairs.Select(p => p.X).Distinct().Count());
    }

    [Fact]
    public void BlankPages_PairWithBlankPages_ButAreNotEvidence()
    {
        List<PageHash> x = [Picture(1), Blank(), Picture(2), Blank(), Picture(3)];
        List<PageHash> y = [Picture(1), Blank(), Picture(2), Blank(), Picture(3)];

        var m = BookMatcher.Align(x, y);

        Assert.Equal((5, 3, 3), (m.Matched, m.Pictures, m.Evidence));
        Assert.True(Contains(m, x, 100));
    }

    [Fact]
    public void BlankPairs_DoNotFillTheSharedPercent()
    {
        // 표지와 뒤표지는 서로 다르고, 가운데 그림 석 장과 백지 스물다섯 장만 같은 두 작품: 백지끼리의 짝까지 세면 30장 가운데 28장이 "같다".
        // 그림 쪽만 보면 다섯 장 가운데 석 장(60%)이다 — 백지가 다른 그림 쪽의 몫을 채워 주면 안 된다
        List<PageHash> x = [Picture(1), .. Enumerable.Repeat(Blank(), 25), Picture(2), Picture(3), Picture(4), Picture(5)];
        List<PageHash> y = [Picture(91), .. Enumerable.Repeat(Blank(), 30), Picture(2), Picture(3), Picture(4), Picture(95)];

        var m = BookMatcher.Align(x, y);

        Assert.Equal((28, 3, 3), (m.Matched, m.Pictures, m.Evidence));
        Assert.False(Contains(m, x, 90));
        // 그림 쪽이 다 들어 있으면 포함이다
        List<PageHash> all = [Picture(1), .. Enumerable.Repeat(Blank(), 30), Picture(2), Picture(3), Picture(4), Picture(5)];
        Assert.True(Contains(BookMatcher.Align(x, all), x, 90));
    }

    [Fact]
    public void SparsePages_PairUp_ButAreNotEvidence()
    {
        // 작은 점 하나씩만 있는 쪽들: 같은 쪽끼리 짝은 되지만 증거로는 세지 않는다 — 그림 쪽 증거가 석 장은 있어야 포함이다
        static PageHash Dot(int at)
        {
            var fine = new byte[17 * 17];
            Array.Fill(fine, (byte)255);
            for (int y = at; y < at + 3; y++)
                for (int x = at; x < at + 3; x++) fine[y * 17 + x] = 0;
            return PageHash.FromGrids(fine, new byte[81], 1200, 1700);
        }
        List<PageHash> x = [Dot(1), Dot(5), Dot(9), Dot(13)];

        var m = BookMatcher.Align(x, [Dot(1), Dot(5), Dot(9), Dot(13)]);

        Assert.Equal((4, 4, 0), (m.Matched, m.Pictures, m.Evidence));
        Assert.False(Contains(m, x, 90));
    }

    [Fact]
    public void BlankPage_NeverPairsWithAPicture()
    {
        List<PageHash> x = [Blank(), Blank(), Blank()];

        var m = BookMatcher.Align(x, Pictures(1, 2, 3));

        Assert.Equal((0, 0), (m.Matched, m.Evidence));
    }

    [Fact]
    public void OnlyBlankPagesInCommon_IsNotContainment()
    {
        // 백지가 많은 두 작품이 백지끼리만 맞는다고 같은 작품은 아니다
        List<PageHash> x = [Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Picture(1)];
        List<PageHash> y = [Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Blank(), Picture(2)];

        var m = BookMatcher.Align(x, y);

        Assert.Equal((9, 0), (m.Matched, m.Evidence));
        Assert.False(Contains(m, x, 90));
    }

    [Fact]
    public void EditedCopy_PairsEveryPage_AndReportsHowDifferentThePairsAre()
    {
        // 번역본·무검열본: 쪽마다 좁은 자리만 다르다
        var x = Pictures(1..9);
        List<PageHash> y = [.. Enumerable.Range(1, 8).Select(id => Picture(id, edit: 5))];

        var m = BookMatcher.Align(x, y);

        Assert.Equal((8, 8), (m.Matched, m.Evidence));
        Assert.InRange(m.DiffRate, 0.001, PageHash.MaxDistance);
        Assert.True(m.DiffRate < BookMatcher.ContrastFactor * m.NeighbourRate);
        Assert.True(Contains(m, x, 90));
    }

    [Fact]
    public void LookAlikePages_PairUp_ButAreNotContainment()
    {
        // 한 그림의 차분 열 장으로 된 작품 둘(서로 다른 차분): 쪽마다 "같은 그림" 문턱 안이지만, 어느 쪽과 견줘도 그만큼 닮았다 — 같은 작품이라는 증거가 못 된다
        List<PageHash> x = [.. Enumerable.Range(1, 10).Select(i => Picture(7, edit: i))];
        List<PageHash> y = [.. Enumerable.Range(1, 10).Select(i => Picture(7, edit: 100 + i))];

        var m = BookMatcher.Align(x, y);

        Assert.Equal(10, m.Matched);                       // 쪽끼리는 다 짝이 된다
        Assert.True(m.DiffRate > BookMatcher.ContrastFactor * m.NeighbourRate, $"{m.DiffRate:0.000} · 이웃 {m.NeighbourRate:0.000}");
        Assert.False(Contains(m, x, 90));
    }

    [Fact]
    public void BlankPairs_DoNotDiluteTheContrast()
    {
        // 서로 다른 차분 석 장씩인 두 작품에 빈 쪽이 다섯 장씩 끼어 있다: 그림 쪽 짝은 이웃과 다를 바 없이 닮았다(대비 없음).
        // 빈 쪽끼리의 짝(거리 0)을 통계에 넣으면 짝 거리의 중앙값이 0이 되어 대비가 있는 것처럼 보인다
        List<PageHash> x = [Picture(7, edit: 1), Blank(), Blank(), Picture(7, edit: 2), Blank(), Blank(), Picture(7, edit: 3), Blank()];
        List<PageHash> y = [Picture(7, edit: 101), Blank(), Blank(), Picture(7, edit: 102), Blank(), Blank(), Picture(7, edit: 103), Blank()];

        var m = BookMatcher.Align(x, y);

        Assert.Equal((8, 3), (m.Matched, m.Evidence));
        Assert.True(m.DiffRate > 0, "빈 쪽의 짝이 거리 통계에 섞였다");
        Assert.True(m.DiffRate > BookMatcher.ContrastFactor * m.NeighbourRate, $"{m.DiffRate:0.000} · 이웃 {m.NeighbourRate:0.000}");
        Assert.False(Contains(m, x, 90));
    }

    [Fact]
    public void ExactCopyOfLookAlikePages_IsContainment()
    {
        // 차분 모음이라도 똑같은 사본이면 치울 수 있다(짝의 거리가 0이다)
        List<PageHash> x = [.. Enumerable.Range(1, 10).Select(i => Picture(7, edit: i))];
        List<PageHash> y = [.. Enumerable.Range(1, 10).Select(i => Picture(7, edit: i))];

        var m = BookMatcher.Align(x, y);

        Assert.Equal((10, 0.0), (m.Matched, m.DiffRate));
        Assert.True(Contains(m, x, 90));
    }

    [Theory]
    [InlineData(27, 90, 24, false)]   // 27쪽의 90% = 24.3 → 25쪽이 있어야 한다
    [InlineData(27, 90, 25, true)]
    [InlineData(10, 90, 9, true)]
    [InlineData(10, 90, 8, false)]
    [InlineData(10, 100, 9, false)]
    [InlineData(10, 50, 5, true)]
    [InlineData(3, 90, 3, true)]
    [InlineData(3, 90, 2, false)]
    public void Contains_NeedsTheSharedPercent_RoundedUp(int pages, int percent, int matched, bool expected)
    {
        var m = new PairMatch(matched, matched, matched, 0.02, 0.5, []);

        Assert.Equal(expected, BookMatcher.Contains(m, pages, pages, percent));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Contains_NeedsThreePicturePairs(int evidence, bool expected)
    {
        var m = new PairMatch(Matched: 10, Pictures: 10, Evidence: evidence, DiffRate: 0.02, NeighbourRate: 0.5, Pairs: []);

        Assert.Equal(expected, BookMatcher.Contains(m, 10, 10, 90));
        Assert.Equal(3, BookMatcher.MinEvidencePages);
    }

    [Theory]
    [InlineData(0.05, 0.10, true)]    // 짝의 거리가 이웃과의 거리의 절반 이하
    [InlineData(0.05, 0.09, false)]
    [InlineData(0.00, 0.00, true)]    // 전부 똑같은 사본
    [InlineData(0.01, 0.00, false)]   // 견줄 이웃이 없으면 똑같은 사본만
    public void Contains_NeedsThePairsToStandOutFromTheirNeighbours(double diff, double neighbour, bool expected)
    {
        var m = new PairMatch(10, 10, 10, diff, neighbour, []);

        Assert.Equal(expected, BookMatcher.Contains(m, 10, 10, 90));
    }

    [Fact]
    public void BooksTooBigToCompare_AreNotJudged()
    {
        // 쪽이 수천 장인 묶음끼리는 맞춤표가 메모리를 넘친다 — 판정하지 않으면 둘 다 남는다(안전한 쪽)
        var page = Picture(1);
        var x = Enumerable.Repeat(page, 4001).ToList();
        var y = Enumerable.Repeat(page, 4000).ToList();
        Assert.True((long)x.Count * y.Count > BookMatcher.MaxCells);

        var m = BookMatcher.Align(x, y);

        Assert.Equal(0, m.Matched);
        Assert.False(Contains(m, x, 90));
    }

    [Fact]
    public void Nearest_FindsTheClosestPictureInTheOtherBook_ForEachPage()
    {
        // 진단용(--compare): 같은 작품인데 안 묶였을 때 쪽마다 "가장 가까운 쪽이 얼마나 먼가"를 수치로 본다 — 차례·문턱과 무관하게 잰다
        List<PageHash> x = [Picture(1), Blank(), Picture(2, edit: 4), Picture(50)];
        List<PageHash> y = [Picture(90), Picture(2), Blank(), Picture(1)];

        var nearest = BookMatcher.Nearest(x, y);

        Assert.Equal(4, nearest.Count);
        Assert.Equal((3, 0.0), nearest[0]);
        Assert.Equal(-1, nearest[1].Y);                                      // 빈 쪽은 견주지 않는다
        Assert.Equal(1, nearest[2].Y);
        Assert.InRange(nearest[2].Distance, 0.001, PageHash.MaxDistance);
        Assert.InRange(nearest[3].Distance, 0.3, 0.7);                       // 어느 쪽과도 다른 그림
        Assert.All(BookMatcher.Nearest(x, [Blank()]), n => Assert.Equal(-1, n.Y));   // 상대에 그림 쪽이 없다
    }

    [Fact]
    public void Align_FindsTheLongestOrderedPairing_LikeTryingEveryWay()
    {
        // 답이 하나로 정해지는 부품: 작은 무작위 입력의 짝 수를 모든 경우를 다 해 본 값과 견준다(짝은 차례대로, 한 쪽은 한 번만, 같은 쪽끼리만)
        PageHash[] kinds = [Picture(1), Picture(2), Picture(3), Picture(1, edit: 9), Blank()];
        var rnd = new Random(20261209);
        for (int round = 0; round < 400; round++)
        {
            List<PageHash> x = [.. Enumerable.Range(0, rnd.Next(8)).Select(_ => kinds[rnd.Next(kinds.Length)])];
            List<PageHash> y = [.. Enumerable.Range(0, rnd.Next(8)).Select(_ => kinds[rnd.Next(kinds.Length)])];

            var m = BookMatcher.Align(x, y);

            Assert.Equal(Longest(x, y, 0, 0), m.Matched);
            Assert.Equal(m.Matched, m.Pairs.Count);
            Assert.All(m.Pairs, p => Assert.True(PageHash.Same(x[p.X], y[p.Y])));
            for (int k = 1; k < m.Pairs.Count; k++)
                Assert.True(m.Pairs[k].X > m.Pairs[k - 1].X && m.Pairs[k].Y > m.Pairs[k - 1].Y, "짝이 차례대로가 아니다");
            Assert.Equal(m.Pairs.Count(p => !x[p.X].IsBlank), m.Pictures);
        }

        static int Longest(List<PageHash> x, List<PageHash> y, int i, int j)
        {
            if (i == x.Count || j == y.Count) return 0;
            int best = Math.Max(Longest(x, y, i + 1, j), Longest(x, y, i, j + 1));
            return PageHash.Same(x[i], y[j]) ? Math.Max(best, 1 + Longest(x, y, i + 1, j + 1)) : best;
        }
    }

    [Fact]
    public void EmptyBooks_PairNothing()
    {
        var m = BookMatcher.Align([], Pictures(1, 2));

        Assert.Equal((0, 0, 0, 0.0, 0.0), (m.Matched, m.Pictures, m.Evidence, m.DiffRate, m.NeighbourRate));
        Assert.Empty(m.Pairs);
        Assert.False(BookMatcher.Contains(m, 0, 0, 90));
    }
}
