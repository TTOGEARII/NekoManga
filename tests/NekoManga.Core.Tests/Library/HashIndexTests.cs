using NekoManga.Core.Engine;
using static NekoManga.Core.Tests.HashTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>HashIndex — 같은 쪽을 가진 작품 쌍을 빨리 추리는 색인. 여기서 빠진 쌍은 맞대 보지도 않는다(중복이 남는다).
/// 색인은 추리기만 한다 — 같은 작품인지는 BookMatcher가 정한다.</summary>
public class HashIndexTests
{
    private static HashIndex Index(params List<PageHash>[] books)
    {
        var index = new HashIndex();
        for (int b = 0; b < books.Length; b++)
            foreach (var page in books[b]) index.Add(b, page);
        return index;
    }

    private static IReadOnlyList<(int A, int B)> Candidates(params List<PageHash>[] books) =>
        Index(books).Candidates(b => books[b].Count(p => !p.IsBlank));

    [Fact]
    public void BooksSharingTheirPages_AreCandidates()
    {
        var pairs = Candidates(Pictures(1..13), Pictures(100..112), Pictures(1..13));

        Assert.Equal([(0, 2)], pairs);
    }

    [Fact]
    public void EditedCopy_IsStillACandidate()
    {
        // 번역본·무검열본은 거친 지문이 그대로다(좁은 자리만 다르다)
        List<PageHash> edited = [.. Enumerable.Range(1, 12).Select(id => Picture(id, edit: 3))];

        Assert.Equal([(0, 1)], Candidates(Pictures(1..13), edited));
    }

    [Fact]
    public void NothingShared_NoCandidates()
    {
        Assert.Empty(Candidates(Pictures(1..13), Pictures(100..112), Pictures(200..212)));
    }

    [Fact]
    public void PagesThatOnlyShareAKey_ButAreDifferentPictures_DoNotMakeCandidates()
    {
        // 거친 지문의 토막 하나가 우연히 같은, 서로 다른 그림들: 열쇠만 보고 후보로 올리면 큰 라이브러리에서는 쌍의 몇 %가 후보가 된다
        // (1만 편에서 250만 쌍 — 맞대는 데 몇 분, 메모리 수 GB). 같은 열쇠의 쪽끼리 실제로 같은 그림일 때만 센다
        static PageHash SharedBand(int id)
        {
            var page = Picture(id);
            return new PageHash(page.Bits, page.Mask, coarseH: 0x0000_0000_0000_BEEFUL, coarseV: (ulong)id << 16, page.Width, page.Height);
        }
        List<PageHash> a = [.. Enumerable.Range(1, 12).Select(SharedBand)], b = [.. Enumerable.Range(101, 12).Select(SharedBand)];
        Assert.True(HashIndex.Keys(a[0]).Intersect(HashIndex.Keys(b[0])).Any(), "전제: 열쇠는 겹친다");

        Assert.Empty(Candidates(a, b));
        // 같은 그림이 두 쪽 있으면 후보다 (열쇠는 그대로 겹친다)
        Assert.Equal([(0, 1)], Candidates(a, [.. b.Take(10), a[3], a[7]]));
    }

    [Fact]
    public void BigBooks_SharingASinglePage_AreNotCandidates_SmallOnesAre()
    {
        // 큰 작품끼리 한 쪽만 겹치는 것은 흔하다(같은 광고·크레딧) — 맞대 볼 것도 없다. 쪽이 적은 작품은 한 쪽이 큰 몫이다
        List<PageHash> big1 = [.. Pictures(1..12), Picture(999)], big2 = [.. Pictures(100..111), Picture(999)];
        List<PageHash> small1 = [.. Pictures(300..303), Picture(888)], small2 = [.. Pictures(400..403), Picture(888)];

        Assert.Empty(Candidates(big1, big2));
        Assert.Equal([(0, 1)], Candidates(small1, small2));
        Assert.Equal([(0, 1)], Candidates(small1, [.. Pictures(500..520), Picture(888)]));   // 작은 쪽이 10장 미만이면 한 쪽으로도
    }

    [Fact]
    public void ABookWithRepeatedPages_IsNotItsOwnCandidate()
    {
        Assert.Empty(Candidates(Pictures(1, 1, 1, 2, 2, 3)));
    }

    [Fact]
    public void BlankPages_AreNotIndexed()
    {
        List<PageHash> a = [Blank(), Blank(), Picture(1), Blank()], b = [Blank(), Blank(), Picture(2), Blank()];

        Assert.Empty(Candidates(a, b));
    }

    [Fact]
    public void BlankPages_AreNotIndexed_EvenWhenTheirCoarseHashIsNot()
    {
        // 촘촘한 격자로는 빈 쪽인데 거친 지문에는 값이 있는 쪽(옅은 그늘이 진 백지): 색인에 넣으면 그런 간지가 든 작품끼리 전부 후보가 된다
        var blank = Blank();
        var shaded = new PageHash(blank.Bits, blank.Mask, coarseH: 0x0000_0000_0101_0101UL, coarseV: 0x0000_0000_0000_FF00UL, 1200, 1700);
        Assert.True(shaded.IsBlank);
        Assert.NotEmpty(HashIndex.Keys(shaded));
        List<PageHash> a = [shaded, Picture(1), Picture(2), Picture(3)], b = [shaded, Picture(4), Picture(5), Picture(6)];

        Assert.Empty(Candidates(a, b));
    }

    [Fact]
    public void PageSharedByVeryManyBooks_DoesNotMakeThemAllCandidates()
    {
        // 같은 식자 크레딧 쪽이 든 작품 수백 편: 그 쪽으로는 추리지 않는다(쌍이 수만 개가 된다). 다른 쪽이 겹치는 쌍은 그대로 잡힌다
        var books = Enumerable.Range(0, HashIndex.BucketCap + 50)
            .Select(i => (List<PageHash>)[Picture(7777), Picture(7778), .. Enumerable.Range(0, 10).Select(k => Picture(10_000 + i * 20 + k))]).ToList();
        books[3].AddRange([Picture(5555), Picture(5556)]);
        books[40].AddRange([Picture(5555), Picture(5556)]);

        var pairs = Index([.. books]).Candidates(b => books[b].Count);

        Assert.Contains((3, 40), pairs);
        // 흔한 쪽으로 추리면 250편의 모든 쌍(3만여 개)이 후보가 된다. 토막이 우연히 겹친 쌍 몇 개는 괜찮다(맞대 보면 걸러진다)
        Assert.True(pairs.Count < 50, $"후보가 {pairs.Count}쌍이다");
    }

    [Fact]
    public void Pairs_ComeOnce_SmallerBookFirst_InOrder()
    {
        var pairs = Candidates(Pictures(1..13), Pictures(1..13), Pictures(1..13));

        Assert.Equal([(0, 1), (0, 2), (1, 2)], pairs);
    }

    [Fact]
    public void RealCopies_ShareAtLeastOneKey()
    {
        // 합성 쪽의 사본(글자·크기·압축이 다름)이 색인의 열쇠를 하나는 같이 가져야 후보에 오른다
        for (int art = 1; art <= 20; art++)
        {
            using var page = SyntheticPages.Draw(art, text: 1);
            using var other = SyntheticPages.Draw(art, text: 9, verticalText: false);
            using var small = SyntheticPages.Resized(other, 0.8);
            using var copy = SyntheticPages.Jpeg(small, 70);
            var a = HashIndex.Keys(SyntheticPages.Hash(page)).ToHashSet();
            var b = HashIndex.Keys(SyntheticPages.Hash(copy)).ToHashSet();

            Assert.True(a.Overlaps(b), $"art {art}: 겹치는 열쇠가 없다");
            Assert.True(a.Count >= 4, $"art {art}: 열쇠가 {a.Count}개뿐이다");
        }
    }

    [Fact]
    public void Keys_AreTheNonZeroSixteenBitBands_OfBothCoarseHashes()
    {
        var hash = PageHash.FromGrids(new byte[17 * 17], new byte[9 * 9], 1, 1);
        var custom = new PageHash(hash.Bits, hash.Mask, coarseH: 0x0000_BEEF_0000_0001UL, coarseV: 0xFFFF_0000_0000_0000UL, 1, 1);

        // 열쇠 = 토막 번호(가로 0~3, 세로 4~7) << 16 | 값. 값이 0인 토막은 열쇠가 아니다(여백뿐인 띠는 어느 쪽에나 있다)
        Assert.Equal([0x0_0001, 0x2_BEEF, 0x7_FFFF], HashIndex.Keys(custom).Order());
    }
}
