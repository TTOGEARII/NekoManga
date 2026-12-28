using NekoManga.Core.Engine;
using OpenCvSharp;
using static NekoManga.Core.Tests.SyntheticPages;

namespace NekoManga.Core.Tests;

/// <summary>PageHash — 쪽 그림의 지문과 "같은 그림인가". 합성 쪽으로만 본다(실제 원고·모델 없음).
/// 같은 그림을 다르다고 하면 중복이 남고(안전한 쪽), 다른 그림을 같다고 하면 다른 작품이 치워진다.</summary>
public class PageHashTests
{
    private static readonly int[] Arts = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

    // ── 같은 그림 ──

    [Fact]
    public void SamePage_IsTheSame_WithNoDistance()
    {
        var a = HashOf(1);
        var b = HashOf(1);

        Assert.True(PageHash.Same(a, b));
        Assert.Equal(0, PageHash.Distance(a, b));
        Assert.False(a.IsBlank);
        Assert.True(a.Info >= PageHash.MinEvidenceBits, $"합성 쪽의 뚜렷한 칸이 너무 적어요: {a.Info}");
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(1.6)]
    public void ResizedCopy_IsTheSame(double scale)
    {
        foreach (int art in Arts)
        {
            using var page = Draw(art);
            using var copy = Resized(page, scale);

            Assert.True(PageHash.Same(Hash(page), Hash(copy)), $"art {art} × {scale}: {PageHash.Distance(Hash(page), Hash(copy)):0.000}");
        }
    }

    [Theory]
    [InlineData(85)]
    [InlineData(50)]
    [InlineData(25)]
    public void JpegRecompressedCopy_IsTheSame(int quality)
    {
        foreach (int art in Arts)
        {
            using var page = Draw(art);
            using var copy = Jpeg(page, quality);

            Assert.True(PageHash.Same(Hash(page), Hash(copy)), $"art {art} q{quality}: {PageHash.Distance(Hash(page), Hash(copy)):0.000}");
        }
    }

    [Theory]
    [InlineData(0.85, 25)]    // 바랜 스캔
    [InlineData(1.15, -20)]   // 대비를 올린 판
    [InlineData(0.7, 0)]      // 어둡게
    public void BrightnessOrContrastChanged_IsTheSame(double gain, double offset)
    {
        foreach (int art in Arts)
        {
            using var page = Draw(art);
            using var copy = Toned(page, gain, offset);

            Assert.True(PageHash.Same(Hash(page), Hash(copy)), $"art {art} ×{gain}{offset:+0;-0}: {PageHash.Distance(Hash(page), Hash(copy)):0.000}");
        }
    }

    [Fact]
    public void TranslatedText_IsTheSame()
    {
        // 번역본: 풍선의 글자만 다르다(세로쓰기 → 가로쓰기)
        foreach (int art in Arts)
        {
            var raw = HashOf(art, text: 1, verticalText: true);
            var translated = HashOf(art, text: 77, verticalText: false);

            Assert.True(PageHash.Same(raw, translated), $"art {art}: {PageHash.Distance(raw, translated):0.000}");
        }
    }

    [Fact]
    public void MosaicCensoring_IsTheSame()
    {
        foreach (int art in Arts)
        {
            using var page = Draw(art);
            using var censored = Mosaic(page, new Rect(page.Cols / 3, page.Rows / 2, page.Cols / 5, page.Rows / 8));

            Assert.True(PageHash.Same(Hash(page), Hash(censored)), $"art {art}: {PageHash.Distance(Hash(page), Hash(censored)):0.000}");
        }
    }

    [Fact]
    public void BarCensoring_IsTheSame()
    {
        foreach (int art in Arts)
        {
            using var page = Draw(art);
            using var censored = Bars(page, seed: art);

            Assert.True(PageHash.Same(Hash(page), Hash(censored)), $"art {art}: {PageHash.Distance(Hash(page), Hash(censored)):0.000}");
        }
    }

    [Fact]
    public void RawCensoredPage_And_UncensoredTranslatedPage_AreTheSame()
    {
        // 가장 흔한 짝: 검열된 원본 ↔ 무검열 번역본(글자·검열·크기·압축이 한꺼번에 다르다)
        foreach (int art in Arts)
        {
            using var clean = Draw(art, text: 1, verticalText: true);
            using var mosaic = Mosaic(clean, new Rect(clean.Cols / 3, clean.Rows / 2, clean.Cols / 5, clean.Rows / 8));
            using var raw = Bars(mosaic, seed: art, count: 3);
            using var other = Draw(art, text: 55, verticalText: false);
            using var smaller = Resized(other, 0.8);
            using var translated = Jpeg(smaller, 70);

            Assert.True(PageHash.Same(Hash(raw), Hash(translated)), $"art {art}: {PageHash.Distance(Hash(raw), Hash(translated)):0.000}");
        }
    }

    // ── 다른 그림 ──

    [Fact]
    public void DifferentPages_AreDifferent()
    {
        var hashes = Enumerable.Range(1, 24).Select(art => HashOf(art)).ToList();

        for (int i = 0; i < hashes.Count; i++)
            for (int j = i + 1; j < hashes.Count; j++)
                Assert.False(PageHash.Same(hashes[i], hashes[j]), $"art {i + 1} · {j + 1}: {PageHash.Distance(hashes[i], hashes[j]):0.000}");
    }

    [Fact]
    public void SameFrame_DifferentArt_IsDifferent()
    {
        // 칸 틀이 같다고 같은 그림이 아니다 — 틀의 선이 지문을 좌우하면 같은 작가의 다른 쪽이 전부 같아진다
        foreach (int layout in new[] { 3, 8, 21 })
        {
            var hashes = Enumerable.Range(40, 8).Select(art => HashOf(art, layout)).ToList();
            for (int i = 0; i < hashes.Count; i++)
                for (int j = i + 1; j < hashes.Count; j++)
                    Assert.False(PageHash.Same(hashes[i], hashes[j]), $"layout {layout}, art {40 + i} · {40 + j}: {PageHash.Distance(hashes[i], hashes[j]):0.000}");
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(0.3)]   // 선만 있는 성긴 그림 — 틀의 선이 차지하는 몫이 크다
    public void FourPanelStrips_WithDifferentArt_AreDifferent(double density)
    {
        var hashes = Enumerable.Range(60, 10).Select(art => HashOf(art, FourKoma, density: density)).ToList();

        for (int i = 0; i < hashes.Count; i++)
            for (int j = i + 1; j < hashes.Count; j++)
                Assert.False(PageHash.Same(hashes[i], hashes[j]), $"art {60 + i} · {60 + j}: {PageHash.Distance(hashes[i], hashes[j]):0.000}");
    }

    [Fact]
    public void HalfThePageIsAnotherPicture_IsDifferent()
    {
        foreach (int art in Arts)
        {
            using var a = Draw(art, layout: 5);
            using var b = Draw(art + 100, layout: 5);
            using var mixed = HalfAndHalf(a, b);

            Assert.False(PageHash.Same(Hash(a), Hash(mixed)), $"art {art}: {PageHash.Distance(Hash(a), Hash(mixed)):0.000}");
        }
    }

    [Fact]
    public void SameFrame_WithTheArtInDifferentPlaces_IsDifferent()
    {
        // 칸 틀(굵은 테두리와 가운데 십자)은 똑같고 그림은 서로 다른 칸에 있는 두 쪽: 둘 다 뚜렷한 자리는 틀뿐이고 방향까지 같다.
        // 한쪽만 뚜렷한 자리를 거리에 넣지 않으면 거리가 0이 되어 "같은 그림"이 된다
        var top = Framed(artFromRow: 2);
        var bottom = Framed(artFromRow: 10);

        var (common, diff, union) = PageHash.Compare(top, bottom);

        Assert.True(common >= PageHash.MinEvidenceBits, $"전제: 틀이 넉넉히 겹친다 ({common})");
        Assert.Equal(0, diff);                                   // 전제: 겹친 자리는 방향까지 같다
        Assert.True(union - common > common, $"전제: 한쪽에만 있는 그림이 틀보다 많다 ({union - common} · {common})");
        Assert.False(PageHash.Same(top, bottom));
        Assert.True(PageHash.Distance(top, bottom) > 0.25, $"{PageHash.Distance(top, bottom):0.000}");

        // 17×17 격자: 테두리와 가운데 줄(8행·8열)은 검정, 칸 안은 흰색, 그림은 위쪽 두 칸이나 아래쪽 두 칸의 안쪽 5×5에만
        static PageHash Framed(int artFromRow)
        {
            var fine = new byte[17 * 17];
            var rnd = new Random(artFromRow);
            for (int y = 0; y < 17; y++)
                for (int x = 0; x < 17; x++)
                {
                    bool line = y % 8 == 0 || x % 8 == 0;
                    bool art = y >= artFromRow && y < artFromRow + 5 && x % 8 >= 2 && x % 8 <= 6;
                    fine[y * 17 + x] = line ? (byte)0 : art ? (byte)rnd.Next(40, 200) : (byte)255;
                }
            return PageHash.FromGrids(fine, new byte[81], 1200, 1700);
        }
    }

    // ── 빈 쪽 ──

    [Fact]
    public void BlankPages_WithDifferentSpecks_AreStillTheSame()
    {
        // 쪽 번호나 먼지가 서로 다른 자리에 찍힌 두 백지: 거리로 재면 다른 그림(0.5)이지만 빈 쪽끼리는 같은 것으로 친다.
        // 빈 쪽이 짝이 못 되면 간지가 여러 장 든 작품은 짝 수가 모자라 중복으로 못 잡는다
        var a = Speck(row: 2, column: 3);
        var b = Speck(row: 12, column: 9);

        Assert.True(a.IsBlank && b.IsBlank);
        Assert.True(a.Info > 0 && b.Info > 0, "전제: 뚜렷한 자리가 조금은 있다");
        Assert.True(PageHash.Distance(a, b) > PageHash.MaxDistance, "전제: 거리만으로는 다른 그림이다");
        Assert.True(PageHash.Same(a, b));
        Assert.False(PageHash.IsEvidence(a, b));

        static PageHash Speck(int row, int column)
        {
            var fine = new byte[17 * 17];
            Array.Fill(fine, (byte)255);
            fine[row * 17 + column] = 0;
            return PageHash.FromGrids(fine, new byte[81], 1200, 1700);
        }
    }

    [Theory]
    [InlineData(3, true)]     // 스캔한 백지의 옅은 그늘 (칸마다 밝기 3씩)
    [InlineData(8, false)]    // 뚜렷한 그러데이션은 그림이다
    public void FaintShading_BelowTheFlatLevel_IsNotAPicture(int stepPerCell, bool blank)
    {
        // 제본 쪽으로 갈수록 살짝 어두워지는 백지: 이런 옅은 그늘이 지문이 되면 빈 쪽이 그림 쪽이 되어 다른 판의 빈 쪽과 짝이 안 된다
        var fine = new byte[17 * 17];
        for (int y = 0; y < 17; y++)
            for (int x = 0; x < 17; x++) fine[y * 17 + x] = (byte)(250 - x * stepPerCell);

        var hash = PageHash.FromGrids(fine, new byte[81], 1200, 1700);

        Assert.Equal(blank, hash.IsBlank);
        Assert.Equal(blank ? 0 : 16 * 16, hash.Info);
    }

    [Fact]
    public void BlankPages_AreBlank_MatchEachOther_AndNeverAPicture()
    {
        using var white = new Mat(850, 600, MatType.CV_8UC1, new Scalar(255));
        using var black = new Mat(850, 600, MatType.CV_8UC1, new Scalar(0));
        using var paper = Jpeg(Toned(white, 0.94, 0), 40);   // 누런 종이를 스캔해 압축한 백지
        var picture = HashOf(1);

        foreach (var blank in new[] { Hash(white), Hash(black), Hash(paper) })
        {
            Assert.True(blank.IsBlank);
            Assert.True(PageHash.Same(blank, Hash(white)));
            Assert.False(PageHash.Same(blank, picture));
            Assert.False(PageHash.Same(picture, blank));
        }
    }

    // ── 지문의 꼴 ──

    [Fact]
    public void Compute_EmptyImage_IsNull()
    {
        using var empty = new Mat();

        Assert.Null(PageHash.Compute(empty, 0, 0));
    }

    [Fact]
    public void Compute_RemembersTheOriginalSize()
    {
        using var page = Draw(1, width: 600, height: 848);

        var hash = Hash(page);

        Assert.Equal((600, 848), (hash.Width, hash.Height));
    }

    [Fact]
    public void Compute_OfAJpeg_RemembersTheExactSize_NotTheRoundedUpOne()
    {
        using var page = Draw(1, width: 601, height: 851);

        var hash = Hash(page, ".jpg");

        Assert.Equal((601, 851), (hash.Width, hash.Height));
    }

    [Fact]
    public void Evidence_NeedsEnoughCellsInCommon()
    {
        // 작은 점 하나뿐인 쪽(뚜렷한 칸 12개)끼리는 같은 그림이어도 "같은 작품이라는 증거"로 치지 않는다 — 쪽 번호만 찍힌 쪽은 어느 작품에나 있다
        PageHash small = Block(3), big = Block(13);
        Assert.False(small.IsBlank);
        Assert.True(small.Info < PageHash.MinEvidenceBits && big.Info >= PageHash.MinEvidenceBits, $"전제: {small.Info} · {big.Info}");

        Assert.True(PageHash.Same(small, small));
        Assert.False(PageHash.IsEvidence(small, small));
        Assert.True(PageHash.IsEvidence(big, big));
        Assert.False(PageHash.IsEvidence(big, small));

        // 흰 바탕에 검은 정사각형 하나 (변마다 뚜렷한 칸이 생긴다)
        static PageHash Block(int size)
        {
            var fine = new byte[17 * 17];
            Array.Fill(fine, (byte)255);
            for (int y = 2; y < 2 + size; y++)
                for (int x = 2; x < 2 + size; x++) fine[y * 17 + x] = 0;
            return PageHash.FromGrids(fine, new byte[81], 1200, 1700);
        }
    }

    [Fact]
    public void Distance_IsSymmetric()
    {
        var a = HashOf(3);
        var b = HashOf(4);

        Assert.Equal(PageHash.Distance(a, b), PageHash.Distance(b, a));
        Assert.Equal(PageHash.Compare(a, b), PageHash.Compare(b, a));
    }

    [Fact]
    public void FromGrids_LeftDarkRightBright_SetsOnlyTheBoundaryCells()
    {
        // 17×17 격자: 왼쪽 8열은 검정, 나머지는 흰색 → 가로 차는 경계 열(7→8)에서만 뚜렷하고, 방향은 "왼쪽이 더 밝다"가 아니다(비트 0)
        var fine = new byte[17 * 17];
        for (int y = 0; y < 17; y++)
            for (int x = 8; x < 17; x++) fine[y * 17 + x] = 255;
        var coarse = new byte[9 * 9];

        var hash = PageHash.FromGrids(fine, coarse, 100, 200);

        Assert.Equal(16, hash.Info);                       // 가로 차 16행 × 경계 1열. 세로 차는 전부 밋밋하다
        for (int y = 0; y < 16; y++)
        {
            int bit = y * 16 + 7;                          // 가로 차의 자리 = 행 × 16 + 열
            Assert.True((hash.Mask[bit >> 6] >> (bit & 63) & 1) == 1);
            Assert.True((hash.Bits[bit >> 6] >> (bit & 63) & 1) == 0);
        }
        Assert.Equal((100, 200), (hash.Width, hash.Height));
    }

    [Fact]
    public void FromGrids_TopBrightBottomDark_SetsTheVerticalBits()
    {
        // 위 5행은 흰색, 아래는 검정 → 세로 차는 경계 행(4→5)에서만 뚜렷하고 방향은 "위가 더 밝다"(비트 1). 세로 차의 자리 = 256 + 행 × 16 + 열
        var fine = new byte[17 * 17];
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < 17; x++) fine[y * 17 + x] = 255;

        var hash = PageHash.FromGrids(fine, new byte[81], 1, 1);

        Assert.Equal(16, hash.Info);
        for (int x = 0; x < 16; x++)
        {
            int bit = 256 + 4 * 16 + x;
            Assert.True((hash.Mask[bit >> 6] >> (bit & 63) & 1) == 1);
            Assert.True((hash.Bits[bit >> 6] >> (bit & 63) & 1) == 1);
        }
    }

    [Fact]
    public void FromGrids_SmallDifferences_AreFlat()
    {
        // 옆 칸과의 차가 FlatLevel보다 작으면 견주지 않는다 — 흰 여백의 잡음이 지문이 되면 안 된다
        var fine = new byte[17 * 17];
        for (int i = 0; i < fine.Length; i++) fine[i] = (byte)(200 + (i % 2) * (PageHash.FlatLevel - 1));

        var hash = PageHash.FromGrids(fine, new byte[81], 1, 1);

        Assert.Equal(0, hash.Info);
        Assert.True(hash.IsBlank);
        Assert.All(hash.Bits, w => Assert.Equal(0UL, w));   // 밋밋한 칸의 방향 비트는 0으로 둔다(같은 지문은 비트까지 같다)
    }

    [Fact]
    public void SamePage_SavedAsPngAndAsJpeg_IsTheSame()
    {
        // JPEG은 줄여 읽고 다른 형식은 통째로 읽는다 — 읽는 길이 달라도 같은 쪽은 같은 지문 근처여야 한다
        foreach (int art in Arts)
        {
            using var page = Draw(art);
            using var half = Resized(page, 0.5);
            PageHash png = Hash(page), jpg = Hash(page, ".jpg"), smallJpg = Hash(half, ".jpg");

            Assert.True(PageHash.Same(png, jpg), $"art {art} png·jpg: {PageHash.Distance(png, jpg):0.000}");
            Assert.True(PageHash.Same(jpg, smallJpg), $"art {art} jpg·작은 jpg: {PageHash.Distance(jpg, smallJpg):0.000}");
            Assert.True(PageHash.Same(png, smallJpg), $"art {art} png·작은 jpg: {PageHash.Distance(png, smallJpg):0.000}");
        }
    }

    [Fact]
    public void Coarse_Hashes_OfACopy_StayClose_AndOfAnotherPage_DoNot()
    {
        // 후보 색인이 거친 지문의 토막으로 사본을 찾는다 — 사본끼리는 몇 비트만 다르고, 다른 쪽과는 많이 달라야 한다
        foreach (int art in Arts)
        {
            using var page = Draw(art, text: 1);
            using var other = Draw(art, text: 9, verticalText: false);
            using var small = Resized(other, 0.8);
            using var copy = Jpeg(small, 70);
            PageHash a = Hash(page), b = Hash(copy), c = HashOf(art + 500);

            Assert.True(Flipped(a, b) <= 12, $"art {art}: 사본의 거친 지문이 {Flipped(a, b)}비트 다르다");
            Assert.True(Flipped(a, c) > 12, $"art {art}: 다른 쪽의 거친 지문이 {Flipped(a, c)}비트만 다르다");
        }

        static int Flipped(PageHash x, PageHash y) =>
            System.Numerics.BitOperations.PopCount(x.CoarseH ^ y.CoarseH) + System.Numerics.BitOperations.PopCount(x.CoarseV ^ y.CoarseV);
    }

    [Fact]
    public void Signature_NamesTheConstantsThatShapeAHash()
    {
        // 캐시는 이 글이 다르면 버려진다 — 지문을 바꾸는 상수가 여기에 다 들어 있어야 옛 지문과 섞이지 않는다
        Assert.Contains(PageHash.FlatLevel.ToString(), PageHash.Signature);
        Assert.Contains("17", PageHash.Signature);
    }
}
