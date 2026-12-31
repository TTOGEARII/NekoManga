using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.EditionOverlayTests;

namespace NekoManga.Core.Tests;

/// <summary>번역본에서 그 자리 가져오기(<see cref="RegionBring"/>·<see cref="PipelineRunner.BringRegionAsync"/>·<see cref="PipelineRunner.FindEditionPage"/>):
/// 번역본 쪽을 겹쳐 맞추고 고른 상자 안만 그 그림으로 가져옴. 번역본 그림이 없는 자리·못 맞춘 쪽·못 읽는 파일은 아무것도 안 가져옴</summary>
public class RegionBringTests
{
    private static readonly Rect BubbleAt = new(330, 480, 340, 400);
    private static readonly Rect TextAt = new(420, 560, 160, 240);
    private static readonly Rect Box = Grow(TextAt, 8);

    /// <summary>톤 깐 쪽: 그림 조각·도형이 흩어진 톤 위에 풍선 하나 (layout이 같으면 그림이 같고 글만 textSeed로 다름)</summary>
    private static Mat GrayPage(int textSeed, int cell = 30, int layout = 41)
    {
        var img = new Mat(H, W, MatType.CV_8UC1, Scalar.All(200));
        var rnd = new Random(layout);
        for (int k = 0; k < 12; k++) Art(img, new Rect(20 + rnd.Next(700), 20 + rnd.Next(1080), 140 + rnd.Next(120), 140 + rnd.Next(140)), layout * 31 + k);
        for (int k = 0; k < 110; k++)
        {
            var c = new Point(rnd.Next(W), rnd.Next(H));
            if (k % 3 == 0) Cv2.Circle(img, c, 6 + rnd.Next(20), Scalar.All(rnd.Next(120)), 2, LineTypes.AntiAlias);
            else Cv2.Rectangle(img, new Rect(c.X, c.Y, 10 + rnd.Next(40), 10 + rnd.Next(40)), Scalar.All(rnd.Next(160)), k % 2 == 0 ? -1 : 2);
        }
        Bubble(img, BubbleAt);
        Glyphs(img, TextAt, textSeed, cell: cell);
        return img;
    }

    private static Mat Bgr(Mat gray)
    {
        var o = new Mat();
        using (gray) Cv2.CvtColor(gray, o, ColorConversionCodes.GRAY2BGR);
        return o;
    }

    private static Mat Gray(Mat bgr)
    {
        var o = new Mat();
        using (bgr) Cv2.CvtColor(bgr, o, ColorConversionCodes.BGR2GRAY);
        return o;
    }

    /// <summary>조각을 알파 자리만 얹은 사본</summary>
    private static Mat Applied(Mat view, BringResult r)
    {
        var o = view.Clone();
        if (r.Patch is { } p && r.Alpha is { } a)
            using (var slot = new Mat(o, r.Area)) p.CopyTo(slot, a);
        return o;
    }

    /// <summary>두 회색 그림의 평균 밝기 차 (area 안)</summary>
    private static double MeanDiff(Mat a, Mat b, Rect area)
    {
        using var ra = new Mat(a, area);
        using var rb = new Mat(b, area);
        using var d = new Mat();
        Cv2.Absdiff(ra, rb, d);
        return Cv2.Mean(d).Val0;
    }

    /// <summary>알파가 켜진 픽셀을 감싼 상자 (쪽 좌표)</summary>
    private static Rect AlphaBounds(BringResult r)
    {
        using var points = new Mat();
        Cv2.FindNonZero(r.Alpha!, points);
        var local = Cv2.BoundingRect(points);
        return new Rect(local.X + r.Area.X, local.Y + r.Area.Y, local.Width, local.Height);
    }

    [Fact]
    public void Bring_CopiesTheBoxFromTheAlignedEdition_AndNothingOutsideIt()
    {
        using var view = Bgr(GrayPage(1));
        using var donor = Bgr(GrayPage(2, cell: 40));

        using var r = RegionBring.Bring(view, donor, Box);

        Assert.Equal(BringOutcome.Done, r.Outcome);
        Assert.NotNull(r.Patch);
        using var got = Gray(Applied(view, r));
        using var want = GrayPage(2, cell: 40);
        Assert.Equal(0, Differ(got, want, Grow(Box, -2)));                         // 상자 안은 번역본의 글
        var bounds = AlphaBounds(r);
        Assert.Equal(bounds, bounds & Box);                                        // 상자 밖은 안 바꿈
        Assert.Equal(MatType.CV_8UC3, r.Patch!.Type());
        Assert.Equal(r.Area.Size, r.Alpha!.Size());
    }

    [Fact]
    public void Bring_EditionShiftedAndScaled_StillLandsOnTheSamePlace()
    {
        // 번역본은 0.9배이고 그림이 오른쪽으로 12px·위로 8px: 겹쳐 맞춘 자리에서 가져옴
        using var full = GrayPage(2, cell: 40);
        using var small = new Mat();
        Cv2.Resize(full, small, new Size(), 0.9, 0.9, InterpolationFlags.Area);
        using var moved = new Mat(small.Size(), small.Type(), Scalar.All(255));
        using (var from = new Mat(small, new Rect(0, 8, small.Width - 12, small.Height - 8)))
        using (var to = new Mat(moved, new Rect(12, 0, small.Width - 12, small.Height - 8))) from.CopyTo(to);
        using var view = Bgr(GrayPage(1));
        using var donor = Bgr(moved.Clone());

        using var r = RegionBring.Bring(view, donor, Box);

        Assert.Equal(BringOutcome.Done, r.Outcome);
        using var got = Gray(Applied(view, r));
        double d = MeanDiff(got, full, Grow(Box, -2));
        Assert.True(d < 12, $"mean difference {d:0.0}");
    }

    [Fact]
    public void Bring_UnrelatedEdition_IsNotAligned()
    {
        using var other = GrayPage(2, cell: 40, layout: 77);
        using var small = new Mat();
        Cv2.Resize(other, small, new Size(), 0.8, 0.8, InterpolationFlags.Area);
        using var view = Bgr(GrayPage(1));
        using var donor = Bgr(small.Clone());

        using var r = RegionBring.Bring(view, donor, Box);

        Assert.Equal(BringOutcome.NotAligned, r.Outcome);
        Assert.Null(r.Patch);
        Assert.Null(r.Alpha);
    }

    [Fact]
    public void Bring_BoxWhereTheEditionHasNoPixels_IsOutside()
    {
        // 번역본이 쪽의 왼쪽 절반뿐: 오른쪽 상자에는 가져올 그림이 없음
        using var full = GrayPage(2, cell: 40);
        using var view = Bgr(GrayPage(1));
        using var left = new Mat(full, new Rect(0, 0, 450, H));
        using var donor = Bgr(left.Clone());

        using var r = RegionBring.Bring(view, donor, new Rect(700, 200, 150, 150));

        Assert.Equal(BringOutcome.Outside, r.Outcome);
        Assert.Null(r.Patch);
    }

    [Fact]
    public void Bring_ALighterEdition_ComesInTheBasesLevels()
    {
        // 검정이 뜬 번역본(38 + 0.85 × 값): 가져온 글은 받는 쪽 밝기 틀로 (새까만 획이 38로 뜨지 않음)
        using var view = Bgr(GrayPage(1));
        using var plain = GrayPage(2, cell: 40);
        using var donor = Bgr(Lifted(plain));

        using var r = RegionBring.Bring(view, donor, Box);

        Assert.Equal(BringOutcome.Done, r.Outcome);
        using var got = Gray(Applied(view, r));
        using var inside = new Mat(got, Grow(Box, -2));
        Cv2.MinMaxLoc(inside, out double darkest, out _);
        Assert.True(darkest < 20, $"darkest {darkest}");
    }

    [Fact]
    public void Bring_PanelMovedInTheEdition_TakesThePixelsFromTheMovedPlace()
    {
        // 한국어판이 상자 둘레의 칸만 오른쪽으로 30px 옮겨 앉힘 (쪽 전체로는 제자리): 그 칸의 어긋남만큼 당겨 가져옴
        const int dx = 30;
        using var unmoved = GrayPage(2, cell: 40);
        using var donorGray = unmoved.Clone();
        var panel = Grow(Box, 200);
        donorGray.Rectangle(new Rect(panel.X, panel.Y, dx, panel.Height), Scalar.All(200), -1);
        using (var from = new Mat(unmoved, panel))
        using (var to = new Mat(donorGray, new Rect(panel.X + dx, panel.Y, panel.Width, panel.Height))) from.CopyTo(to);
        using var view = Bgr(GrayPage(1));
        using var donor = Bgr(donorGray.Clone());

        using var r = RegionBring.Bring(view, donor, Box);

        Assert.Equal(BringOutcome.Done, r.Outcome);
        using var got = Gray(Applied(view, r));
        double d = MeanDiff(got, unmoved, Grow(Box, -2));
        Assert.True(d < 4, $"mean difference {d:0.0}");                           // 옮겨진 자리의 번역본 글 (제자리에서 떴으면 어긋난 글)
    }

    [Fact]
    public async Task BringRegionAsync_UnreadableFile_IsUnreadable()
    {
        using var t = new TempDir();
        var empty = t.At("ko", "01.png");
        Directory.CreateDirectory(Path.GetDirectoryName(empty)!);
        File.WriteAllBytes(empty, []);
        using var view = Bgr(GrayPage(1));
        using var runner = new PipelineRunner(new AppSettings());

        using var r = await runner.BringRegionAsync(view, Box, empty, CancellationToken.None);
        using var gone = await runner.BringRegionAsync(view, Box, t.At("ko", "none.png"), CancellationToken.None);

        Assert.Equal(BringOutcome.Unreadable, r.Outcome);
        Assert.Null(r.Patch);
        Assert.Equal(BringOutcome.Unreadable, gone.Outcome);
    }

    [Fact]
    public async Task BringRegionAsync_ABoxOutsideThePage_Throws()
    {
        using var t = new TempDir();
        using var view = Bgr(GrayPage(1));
        using var runner = new PipelineRunner(new AppSettings());

        await Assert.ThrowsAsync<ArgumentException>(() => runner.BringRegionAsync(view, new Rect(W + 10, 10, 50, 50), t.At("x.png"), CancellationToken.None));
    }

    [Fact]
    public async Task BringRegionAsync_ReadsTheEditionPage_AndBringsTheBox()
    {
        using var t = new TempDir();
        var path = t.At("ko", "01.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var donor = GrayPage(2, cell: 40)) Assert.True(ImgIo.Write(path, donor));
        using var view = Bgr(GrayPage(1));
        using var runner = new PipelineRunner(new AppSettings());

        using var r = await runner.BringRegionAsync(view, Box, path, CancellationToken.None);

        Assert.Equal(BringOutcome.Done, r.Outcome);
        using var got = Gray(Applied(view, r));
        using var want = GrayPage(2, cell: 40);
        Assert.Equal(0, Differ(got, want, Grow(Box, -2)));
    }

    [Fact]
    public void FindEditionPage_PairsTheWholeBook()
    {
        // 원고 셋(이름의 숫자 차례 1·2·10)과 번역본 둘(9·10 — 글자 차례로는 10이 앞): 책 전체를 차례대로 짝지음
        using var t = new TempDir();
        string Put(string path, Mat img)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (img) Assert.True(ImgIo.Write(path, img));
            return path;
        }
        var a = Put(t.At("vol", "1.png"), GrayPage(1, layout: 41));
        var b = Put(t.At("vol", "2.png"), GrayPage(2, layout: 52));
        var c = Put(t.At("vol", "10.png"), GrayPage(3, layout: 63));
        var koA = Put(t.At("ko", "9.png"), GrayPage(11, cell: 40, layout: 41));
        var koC = Put(t.At("ko", "10.png"), GrayPage(13, cell: 40, layout: 63));
        string[] book = [c, a, b];

        Assert.Equal(Path.GetFullPath(koA), PipelineRunner.FindEditionPage(t.At("ko"), book, a, CancellationToken.None));
        Assert.Equal(Path.GetFullPath(koC), PipelineRunner.FindEditionPage(t.At("ko"), book, c, CancellationToken.None));
        Assert.Null(PipelineRunner.FindEditionPage(t.At("ko"), book, b, CancellationToken.None));
        Assert.Equal(Path.GetFullPath(koA), PipelineRunner.FindEditionPage(t.At("ko"), [c, b], a, CancellationToken.None));   // 목록에 없는 원고도 책에 넣어 봄
        Assert.Null(PipelineRunner.FindEditionPage(t.At("none"), book, a, CancellationToken.None));
        Directory.CreateDirectory(t.At("blank"));
        Assert.Null(PipelineRunner.FindEditionPage(t.At("blank"), book, a, CancellationToken.None));
        // 한 번 짝지은 표에 책의 모든 원고가 듦 (짝 없는 원고는 없음)
        var map = PipelineRunner.PairEdition(t.At("ko"), book, CancellationToken.None);
        Assert.Equal(2, map.Count);
        Assert.Equal(Path.GetFullPath(koA), map[a]);
        Assert.Equal(Path.GetFullPath(koC), map[c]);
        Assert.False(map.ContainsKey(b));
        Assert.Empty(PipelineRunner.PairEdition(t.At("none"), book, CancellationToken.None));
    }

    [Fact]
    public void LetterSidecar_WithoutAnEditionPage_WritesNoEditionField_WithOneItReadsBack()
    {
        using var t = new TempDir();
        var outPath = t.At("out", "01.png");
        var plain = new LetterSidecar("src.png", 10, 10, "base.png", [], SrcLen: 3, Target: "ko");
        plain.Save(outPath);
        var json = File.ReadAllText(LetterSidecar.JsonPathFor(outPath));
        Assert.DoesNotContain("Edition", json);
        Assert.EndsWith("\"Target\":\"ko\"}", json);                              // 옛 식자 정보와 같은 꼴

        (plain with { Edition = @"D:\ko\09.png" }).Save(outPath);
        var back = System.Text.Json.JsonSerializer.Deserialize<LetterSidecar>(File.ReadAllText(LetterSidecar.JsonPathFor(outPath)));
        Assert.Equal(@"D:\ko\09.png", back!.Edition);
    }
}
