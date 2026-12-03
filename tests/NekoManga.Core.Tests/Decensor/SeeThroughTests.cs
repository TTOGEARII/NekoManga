using NekoManga.Core.Decensor;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>SeeThrough — 비치는 덧칠(반투명한 검은 검열) 찾기·걷어 내기. 합성 쪽: 흰 바탕에 선과 톤, 그 위를 k배로 어둡게 덮은 타원</summary>
public class SeeThroughTests
{
    private const int W = 1000, H = 1400;

    private static Point P(double x, double y, double f) => new((int)Math.Round(x * f), (int)Math.Round(y * f));

    /// <summary>선과 톤이 있는 합성 쪽 (BGR) — 한가운데(500,700)에 톤 깔린 면과 윤곽선</summary>
    internal static Mat Page(int w = W, int h = H)
    {
        double f = w / (double)W;
        var m = new Mat(h, w, MatType.CV_8UC3, Scalar.White);
        int t = Math.Max(2, (int)Math.Round(2 * f));
        for (int i = 0; i < 9; i++)   // 비스듬한 긴 선
            m.Line(P(60 + i * 105, 90, f), P(170 + i * 88, 1310, f), Scalar.Black, t, LineTypes.AntiAlias);
        for (int i = 0; i < 6; i++)   // 가로로 굽은 선
            Cv2.Ellipse(m, P(500, 250 + i * 190, f), new Size((int)(430 * f), (int)(60 * f)), 0, 200, 340, Scalar.Black, t, LineTypes.AntiAlias);
        Cv2.Ellipse(m, P(500, 700, f), new Size((int)(46 * f), (int)(30 * f)), 20, 0, 360, new Scalar(200, 200, 200), -1, LineTypes.AntiAlias);
        Cv2.Ellipse(m, P(500, 700, f), new Size((int)(46 * f), (int)(30 * f)), 20, 0, 360, Scalar.Black, t, LineTypes.AntiAlias);
        Cv2.Ellipse(m, P(470, 690, f), new Size((int)(80 * f), (int)(22 * f)), -30, 0, 360, Scalar.Black, t, LineTypes.AntiAlias);
        return m;
    }

    internal static Mat EllipseMask(int w, int h, Point center, Size radii, double angle = 0)
    {
        var m = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        Cv2.Ellipse(m, center, radii, angle, 0, 360, Scalar.White, -1, LineTypes.Link8);
        return m;
    }

    /// <summary>shape 안을 k배로 어둡게 (가장자리는 살짝 번짐) — 덧칠을 덮은 그림</summary>
    internal static Mat Veiled(Mat page, Mat shape, double k)
    {
        using var a = new Mat();
        shape.ConvertTo(a, MatType.CV_32FC1, 1 / 255.0);
        Cv2.GaussianBlur(a, a, new Size(0, 0), 0.6);
        using var gain = new Mat();
        a.ConvertTo(gain, MatType.CV_32FC1, -(1 - k), 1);   // 1 - a(1-k): 덧칠 밖은 정확히 1
        using var gain3 = new Mat();
        Cv2.Merge([gain, gain, gain], gain3);
        using var f = new Mat();
        page.ConvertTo(f, MatType.CV_32FC3);
        Cv2.Multiply(f, gain3, f);
        var res = new Mat();
        f.ConvertTo(res, MatType.CV_8UC3);
        return res;
    }

    internal static double IoU(Mat a, Mat b)
    {
        using var and = new Mat(); using var or = new Mat();
        Cv2.BitwiseAnd(a, b, and); Cv2.BitwiseOr(a, b, or);
        int u = Cv2.CountNonZero(or);
        return u == 0 ? 1 : Cv2.CountNonZero(and) / (double)u;
    }

    private static readonly Rect Seed = new(380, 600, 240, 200);

    [Theory]
    [InlineData(0.30)]
    [InlineData(0.52)]
    [InlineData(0.68)]
    public void Find_BlackVeilOverLineArt_FindsItsShapeAndStrength(double k)
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, k);
        using var found = SeeThrough.Find(img, [Seed]);
        Assert.NotNull(found);
        Assert.True(IoU(found!.Mask, shape) >= 0.90, $"IoU {IoU(found.Mask, shape):F3}");
        Assert.InRange(found.K, k - 0.03, k + 0.03);
        Assert.InRange(found.Top, (int)(k * 255) - 8, (int)(k * 255) + 4);
        Assert.Single(found.Items);
    }

    [Fact]
    public void Find_GrayInput_WorksLikeColor()
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var found = SeeThrough.Find(gray, [Seed]);
        Assert.NotNull(found);
        Assert.True(IoU(found!.Mask, shape) >= 0.90);
    }

    [Fact]
    public void Find_NothingVeiled_ReturnsNull()
    {
        using var page = Page();
        Assert.Null(SeeThrough.Find(page, [Seed]));
        Assert.Null(SeeThrough.Find(page, []));
    }

    public enum Fake { OutlinedGray, FineTexture, BlackBar, LightShadow, OpaqueGrayBar }

    [Theory]
    [InlineData(Fake.OutlinedGray)]    // 외곽선을 두른 평평한 회색 면 — 톤을 깐 물체
    [InlineData(Fake.FineTexture)]     // 잔무늬 톤 — 꼭대기 밝기가 면으로 안 깔림
    [InlineData(Fake.BlackBar)]        // 납작한 검은 막대 — 비치는 것이 없음
    [InlineData(Fake.LightShadow)]     // k = 0.80의 옅은 그늘 — 덧칠로 보기엔 너무 옅음
    [InlineData(Fake.OpaqueGrayBar)]   // 안이 안 비치는 평평한 회색 막대 — 걷으면 흰 면만 남고 다시 안 그려짐
    public void Find_NotAVeil_ReturnsNull(Fake kind)
    {
        using var img = Page();
        var c = new Point(500, 700); var radii = new Size(120, 76);
        switch (kind)
        {
            case Fake.OutlinedGray:
                Cv2.Ellipse(img, c, radii, 15, 0, 360, new Scalar(128, 128, 128), -1, LineTypes.AntiAlias);
                for (int i = 0; i < 4; i++)   // 면 안의 주름 선 — '안에 그림이 있다'는 통과하게
                    img.Line(new Point(420, 670 + i * 20), new Point(580, 680 + i * 20), Scalar.Black, 3, LineTypes.AntiAlias);
                Cv2.Ellipse(img, c, radii, 15, 0, 360, Scalar.Black, 1, LineTypes.Link8);   // 가는 외곽선 — 다른 규칙은 다 통과하고 '경계가 그린 선'만 걸리게
                break;
            case Fake.FineTexture:
            {
                using var shape = EllipseMask(W, H, c, radii, 15);
                using var stripes = new Mat(H, W, MatType.CV_8UC3, new Scalar(50, 50, 50));   // 3px 줄무늬(70·50) — 꼭대기 밝기가 면으로 안 깔림
                for (int x = 0; x < W; x += 6) stripes.Rectangle(new Rect(x, 0, 3, H), new Scalar(70, 70, 70), -1);
                stripes.CopyTo(img, shape);
                break;
            }
            case Fake.BlackBar:
                img.Rectangle(new Rect(420, 680, 160, 40), Scalar.Black, -1);
                break;
            case Fake.OpaqueGrayBar:
                Cv2.Ellipse(img, c, radii, 15, 0, 360, new Scalar(133, 133, 133), -1, LineTypes.AntiAlias);
                break;
            case Fake.LightShadow:
            {
                using var shape = EllipseMask(W, H, c, radii, 15);
                using var v = Veiled(img, shape, 0.80);
                v.CopyTo(img);
                break;
            }
        }
        Assert.Null(SeeThrough.Find(img, [Seed]));
    }

    [Fact]
    public void Find_VeilRunningPastTheSearchWindow_IsNotCutAtTheWindow()
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(200, 60));
        using var img = Veiled(page, shape, 0.52);
        using var found = SeeThrough.Find(img, [new Rect(330, 650, 120, 100)]);   // 덧칠의 왼쪽 3분의 1만 덮는 씨앗
        Assert.NotNull(found);
        Assert.True(IoU(found!.Mask, shape) >= 0.85, $"IoU {IoU(found.Mask, shape):F3}");
    }

    [Fact]
    public void Find_TwoVeilsOfOneStrength_BothFound()
    {
        using var page = Page();
        using var a = EllipseMask(W, H, new Point(300, 400), new Size(90, 60));
        using var b = EllipseMask(W, H, new Point(700, 1000), new Size(70, 90));
        using var both = new Mat(); Cv2.BitwiseOr(a, b, both);
        using var img = Veiled(page, both, 0.52);
        using var found = SeeThrough.Find(img, [new Rect(220, 330, 160, 140), new Rect(630, 910, 140, 180)]);
        Assert.NotNull(found);
        Assert.Equal(2, found!.Items.Count);
        Assert.True(IoU(found.Mask, both) >= 0.90, $"IoU {IoU(found.Mask, both):F3}");
    }

    [Fact]
    public void Find_DarkShapeTouchingTheVeil_IsTrimmedOff()
    {
        // 덧칠 가장자리에 붙은 어두운 것(머리카락·먹칠 같은 짙은 면) — 덧칠이 아니니 마스크에서 빠져야 함(걷으면 밝아져 망가짐)
        using var page = Page();
        using var junk = EllipseMask(W, H, new Point(660, 700), new Size(60, 40));
        page.SetTo(new Scalar(40, 40, 40), junk);
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        using var found = SeeThrough.Find(img, [new Rect(380, 600, 360, 200)]);
        Assert.NotNull(found);
        using var onlyJunk = new Mat(); using var notShape = new Mat();
        Cv2.BitwiseNot(shape, notShape); Cv2.BitwiseAnd(junk, notShape, onlyJunk);
        using var taken = new Mat(); Cv2.BitwiseAnd(found!.Mask, onlyJunk, taken);
        Assert.True(Cv2.CountNonZero(taken) <= 0.25 * Cv2.CountNonZero(onlyJunk), $"붙은 것의 {100.0 * Cv2.CountNonZero(taken) / Cv2.CountNonZero(onlyJunk):F0}%가 덧칠로 잡힘");
        Assert.True(IoU(found.Mask, shape) >= 0.85, $"IoU {IoU(found.Mask, shape):F3}");
    }

    [Fact]
    public void Find_VeilAwayFromEverySeed_IsNotLookedFor()
    {
        // 같은 세기의 덧칠 둘, 씨앗은 하나 — 씨앗 둘레만 본다(쪽 전체를 훑으면 그늘·톤을 덧칠로 잡을 자리가 늘어남)
        using var page = Page();
        using var near = EllipseMask(W, H, new Point(300, 400), new Size(90, 60));
        using var far = EllipseMask(W, H, new Point(700, 1000), new Size(70, 90));
        using var both = new Mat(); Cv2.BitwiseOr(near, far, both);
        using var img = Veiled(page, both, 0.52);
        using var found = SeeThrough.Find(img, [new Rect(220, 330, 160, 140)]);
        Assert.NotNull(found);
        Assert.Single(found!.Items);
        using var onFar = new Mat(); Cv2.BitwiseAnd(found.Mask, far, onFar);
        Assert.Equal(0, Cv2.CountNonZero(onFar));
        Assert.True(IoU(found.Mask, near) >= 0.90, $"IoU {IoU(found.Mask, near):F3}");
    }

    /// <summary>흰 살이 가는 테로만 남은 덧칠(톤 위의 덧칠): 테가 가늘어 '평평한 면'이 없음 — 앞서 잰 세기와 맞을 때만 받음</summary>
    private static (Mat Img, Mat Shape) ThinFringe()
    {
        var page = new Mat(H, W, MatType.CV_8UC3, Scalar.White);
        Cv2.Ellipse(page, new Point(500, 700), new Size(96, 58), 0, 0, 360, new Scalar(200, 200, 200), -1, LineTypes.AntiAlias);
        var shape = EllipseMask(W, H, new Point(500, 700), new Size(100, 62));
        using (page) return (Veiled(page, shape, 0.52), shape);
    }

    [Fact]
    public void Find_VeilWithOnlyAThinWhiteFringe_NeedsThePriorTop()
    {
        var (img, shape) = ThinFringe();
        using (img) using (shape)
        {
            Assert.Null(SeeThrough.Find(img, [Seed]));
            using var found = SeeThrough.Find(img, [Seed], priorTop: 133);
            Assert.NotNull(found);
            Assert.True(IoU(found!.Mask, shape) >= 0.85, $"IoU {IoU(found.Mask, shape):F3}");
            Assert.InRange(found.K, 0.49, 0.55);
        }
    }

    [Fact]
    public void Find_PriorTopOfAnotherStrength_RejectsTheCandidate()
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        Assert.Null(SeeThrough.Find(img, [Seed], priorTop: 70));   // 이 작품의 덧칠 세기는 다름(0.27) — 0.52짜리는 덧칠이 아님
    }

    [Fact]
    public void Find_ScalesWithPageWidth()
    {
        using var page = Page(2000, 2800);
        using var shape = EllipseMask(2000, 2800, new Point(1000, 1400), new Size(240, 152), 15);
        using var img = Veiled(page, shape, 0.52);
        using var found = SeeThrough.Find(img, [new Rect(760, 1200, 480, 400)]);
        Assert.NotNull(found);
        Assert.True(IoU(found!.Mask, shape) >= 0.90, $"IoU {IoU(found.Mask, shape):F3}");
        Assert.InRange(found.K, 0.49, 0.55);
    }

    [Fact]
    public void Find_SpeckOnALargePage_IsIgnored_ButTheSameSizeCountsOnASmallPage()
    {
        // 넓이 문턱은 쪽 크기를 따라감: 600px짜리는 너비 1000의 쪽에서는 덧칠, 너비 2400의 쪽에서는 티끌 (안의 점 = 비치는 그림)
        using var small = Page();
        small.Circle(new Point(300, 1060), 4, Scalar.Black, -1, LineTypes.AntiAlias);
        using var shapeS = EllipseMask(W, H, new Point(300, 1060), new Size(16, 12));
        using var imgS = Veiled(small, shapeS, 0.52);
        using var foundS = SeeThrough.Find(imgS, [new Rect(265, 1025, 70, 70)]);
        Assert.NotNull(foundS);

        using var large = Page(2400, 3360);
        large.Circle(new Point(720, 2544), 4, Scalar.Black, -1, LineTypes.AntiAlias);
        using var shapeL = EllipseMask(2400, 3360, new Point(720, 2544), new Size(16, 12));
        using var imgL = Veiled(large, shapeL, 0.52);
        Assert.Null(SeeThrough.Find(imgL, [new Rect(685, 2509, 70, 70)]));
    }

    private static double Psnr(Mat a, Mat b, Mat within)
    {
        using var diff = new Mat(); Cv2.Absdiff(a, b, diff);
        using var sq = new Mat(); diff.ConvertTo(sq, MatType.CV_32F); Cv2.Multiply(sq, sq, sq);
        var mean = Cv2.Mean(sq, within);
        double mse = a.Channels() == 3 ? (mean.Val0 + mean.Val1 + mean.Val2) / 3 : mean.Val0;
        return mse <= 1e-9 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static Mat Grow(Mat mask, int px)
    {
        var g = new Mat();
        using var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * px + 1, 2 * px + 1));
        Cv2.Dilate(mask, g, k);
        return g;
    }

    [Theory]
    [InlineData(0.30)]
    [InlineData(0.52)]
    [InlineData(0.68)]
    public void Lift_UndoesTheVeil_AndTouchesNothingElse(double k)
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, k);
        using var found = SeeThrough.Find(img, [Seed]);
        Assert.NotNull(found);
        using var before = img.Clone();
        using var near = Grow(shape, 3);
        double veiled = Psnr(img, page, near);

        SeeThrough.Lift(img, found!.Mask, found.K);

        double lifted = Psnr(img, page, near);
        Assert.True(lifted >= 28, $"걷은 뒤 PSNR {lifted:F1}dB (걷기 전 {veiled:F1}dB)");
        Assert.True(lifted >= veiled + 15, $"걷은 뒤 {lifted:F1}dB, 걷기 전 {veiled:F1}dB");
        // 덧칠에서 6px 넘게 떨어진 곳은 바이트까지 그대로
        using var far = Grow(shape, 6); using var outside = new Mat(); Cv2.BitwiseNot(far, outside);
        using var changed = new Mat(); Cv2.Absdiff(img, before, changed);
        using var changedGray = changed.CvtColor(ColorConversionCodes.BGR2GRAY);
        Cv2.BitwiseAnd(changedGray, outside, changedGray);
        Assert.Equal(0, Cv2.CountNonZero(changedGray));
    }

    [Fact]
    public void Lift_LeavesNoDarkRimAroundTheVeil()
    {
        // 흰 바탕 위의 덧칠: 가장자리의 번진 픽셀(반쯤 덮인 것)이 어두운 테로 남으면 안 됨
        using var page = new Mat(H, W, MatType.CV_8UC3, Scalar.White);
        Cv2.Ellipse(page, new Point(500, 700), new Size(40, 26), 0, 0, 360, new Scalar(200, 200, 200), -1, LineTypes.AntiAlias);   // 덧칠 한가운데의 톤 — 비치는 그림(경계에는 안 닿음)
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        using var found = SeeThrough.Find(img, [Seed]);
        Assert.NotNull(found);
        SeeThrough.Lift(img, found!.Mask, found.K);
        using var outer = Grow(shape, 3); using var inner = new Mat();
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7))) Cv2.Erode(shape, inner, k);
        using var ring = new Mat(); Cv2.Subtract(outer, inner, ring);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        Cv2.MinMaxLoc(gray, out double min, out _, out _, out _, ring);
        Assert.True(min >= 230, $"경계 고리의 가장 어두운 값 {min}");
    }

    [Fact]
    public void Lift_RimIsHeldDownToTheSurroundings()
    {
        // 회색(128) 바탕 위의 덧칠: 걷으면 쪽이 다시 고른 회색 — 마스크 밖 테의 안 덮인 픽셀까지 ÷k 하면 밝은 테(246)가 생김
        using var page = new Mat(H, W, MatType.CV_8UC3, new Scalar(128, 128, 128));
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        SeeThrough.Lift(img, shape, 0.52);
        using var near = Grow(shape, 6);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        Cv2.MinMaxLoc(gray, out double min, out double max, out _, out _, near);
        Assert.True(min >= 122 && max <= 132, $"걷은 뒤 덧칠 둘레의 밝기 {min}~{max} (128이어야 함)");
    }

    [Fact]
    public void Lift_ColorPage_ScalesEveryChannel()
    {
        using var page = new Mat(H, W, MatType.CV_8UC3, Scalar.White);
        page.Rectangle(new Rect(440, 660, 120, 80), new Scalar(200, 150, 100), -1);   // 색 면 (B, G, R)
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        SeeThrough.Lift(img, shape, 0.52);
        var v = img.At<Vec3b>(700, 500);
        Assert.InRange(v.Item0, 194, 206); Assert.InRange(v.Item1, 144, 156); Assert.InRange(v.Item2, 94, 106);
        var white = img.At<Vec3b>(650, 420);   // 덧칠 안의 흰 자리
        Assert.InRange(white.Item0, 249, 255);
    }

    [Fact]
    public void Lift_GrayPage_AndEmptyMask()
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        using var gray = img.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var grayPage = page.CvtColor(ColorConversionCodes.BGR2GRAY);
        SeeThrough.Lift(gray, shape, 0.52);
        Assert.InRange(gray.At<byte>(650, 420), 249, 255);
        using var same = gray.Clone(); using var empty = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        SeeThrough.Lift(gray, empty, 0.52);
        using var d = new Mat(); Cv2.Absdiff(gray, same, d);
        Assert.Equal(0, Cv2.CountNonZero(d));
    }

    [Theory]
    [InlineData(0.30)]
    [InlineData(0.52)]
    [InlineData(0.68)]
    public void Measure_OnTheVeilShape_GivesItsStrength(double k)
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, k);
        var measured = SeeThrough.Measure(img, shape);
        Assert.NotNull(measured);
        Assert.InRange(measured!.Value, k - 0.03, k + 0.03);
    }

    [Fact]
    public void Measure_OnAPlainOrLiftedPicture_IsNull()
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        Assert.Null(SeeThrough.Measure(page, shape));            // 덮인 것이 없음 — 안팎의 비가 1
        using var img = Veiled(page, shape, 0.52);
        SeeThrough.Lift(img, shape, 0.52);
        Assert.Null(SeeThrough.Measure(img, shape));             // 이미 걷힘
        using var empty = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        Assert.Null(SeeThrough.Measure(img, empty));
    }

    [Fact]
    public void StillVeiled_TrueOnTheVeil_FalseOnceLifted()
    {
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        Assert.True(SeeThrough.StillVeiled(img, shape, 0.52));
        SeeThrough.Lift(img, shape, 0.52);
        Assert.False(SeeThrough.StillVeiled(img, shape, 0.52));   // 두 번 걷으면 그림이 날아감
        Assert.False(SeeThrough.StillVeiled(page, shape, 0.52));
    }

    // ── 검토 뒤 (2026-12-03): 작은·가는 덧칠, 색 그림자, 글 상자, 씨앗보다 훨씬 큰 덧칠 ──

    /// <summary>감지가 적어 두는 덧칠 자리 = 찾은 덧칠을 3×3으로 1px 불린 것</summary>
    private static Mat Kept(Mat shape)
    {
        var g = new Mat();
        using var three = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.Dilate(shape, g, three);
        return g;
    }

    [Fact]
    public void StillVeiled_SmallOrThinVeil_KeptWithItsOnePixelRim_IsStillVeiled()
    {
        // 불린 테는 안 덮인 밝은 픽셀 — 작은·가는 덧칠은 테의 몫이 커서 그대로 세면 '안 덮였다'가 됨. 깎은 자리에서 재야 함
        using var small = Page();
        small.Circle(new Point(300, 1060), 4, Scalar.Black, -1, LineTypes.AntiAlias);
        using var shapeS = EllipseMask(W, H, new Point(300, 1060), new Size(16, 12));
        using var imgS = Veiled(small, shapeS, 0.52);
        using var keptS = Kept(shapeS);
        Assert.True(SeeThrough.StillVeiled(imgS, keptS, 0.52));
        SeeThrough.Lift(imgS, keptS, 0.52);
        Assert.False(SeeThrough.StillVeiled(imgS, keptS, 0.52));

        using var wide = Page(1762, 2467);
        using var band = new Mat(2467, 1762, MatType.CV_8UC1, Scalar.Black);
        band.Line(new Point(400, 1900), new Point(700, 2100), Scalar.White, 11, LineTypes.Link8);   // 두께 11px의 비스듬한 띠
        using var imgB = Veiled(wide, band, 0.52);
        using var keptB = Kept(band);
        Assert.True(SeeThrough.StillVeiled(imgB, keptB, 0.52));

        using var flat = new Mat(2467, 1762, MatType.CV_8UC1, Scalar.Black);
        flat.Rectangle(new Rect(400, 1500, 300, 10), Scalar.White, -1);                              // 두께 10px의 반듯한 띠 — 상자를 꽉 채워 상자 가장자리가 곧 덧칠의 가장자리
        using var imgF = Veiled(wide, flat, 0.52);
        using var keptF = Kept(flat);
        Assert.True(SeeThrough.StillVeiled(imgF, keptF, 0.52));
    }

    [Fact]
    public void StillVeiled_AllowsTheStrengthToBeOffAsMuchAsTheFinderDoes()
    {
        // 찾기는 경계의 비와 꼭대기 밝기가 16까지 어긋나도 받음 — 그만큼 옅게 잰 세기로도 '덮였다'고 봐야 걷힘
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        Assert.True(SeeThrough.StillVeiled(img, shape, 0.47));
        Assert.False(SeeThrough.StillVeiled(page, shape, 0.47));
    }

    [Fact]
    public void Measure_OnATinyVeil_WhereNoCellHasEnoughPixels_UsesTheWholeRing()
    {
        // 칸마다 잴 픽셀이 모자란 작은 덧칠: 둘레 전체를 한 칸으로 재서라도 세기를 냄 (못 재면 감지된 덧칠이 안 걷힘)
        using var page = new Mat(H, W, MatType.CV_8UC3, Scalar.White);
        using var shape = EllipseMask(W, H, new Point(300, 1060), new Size(8, 8));
        using var img = Veiled(page, shape, 0.52);
        using var kept = Kept(shape);
        var k = SeeThrough.Measure(img, kept);
        Assert.NotNull(k);
        Assert.InRange(k!.Value, 0.48, 0.56);
    }

    /// <summary>채널마다 다른 세기로 어둡게 (색 그림자·색 덮개)</summary>
    private static Mat VeiledPerChannel(Mat page, Mat shape, double kb, double kg, double kr)
    {
        using var vb = Veiled(page, shape, kb); using var vg = Veiled(page, shape, kg); using var vr = Veiled(page, shape, kr);
        Cv2.Split(vb, out var cb); Cv2.Split(vg, out var cg); Cv2.Split(vr, out var cr);
        var res = new Mat();
        Cv2.Merge([cb[0], cg[1], cr[2]], res);
        foreach (var m in cb.Concat(cg).Concat(cr)) m.Dispose();
        return res;
    }

    [Fact]
    public void Find_ColoredShadow_IsNotAVeil_ButABlackVeilOverAColorPageIs()
    {
        // 검은 덧칠은 세 채널을 같은 세기로 어둡게 함 — 채널마다 세기가 다르면 색 그림자·색 덮개
        using var page = Page();
        Cv2.Multiply(page, new Scalar(0.80, 0.88, 0.98), page);   // 살색 바탕의 컬러 쪽
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var shadow = VeiledPerChannel(page, shape, 0.45, 0.50, 0.62);
        Assert.Null(SeeThrough.Find(shadow, [Seed]));
        using var veiled = Veiled(page, shape, 0.52);
        using var found = SeeThrough.Find(veiled, [Seed]);
        Assert.NotNull(found);
        Assert.True(IoU(found!.Mask, shape) >= 0.90, $"IoU {IoU(found.Mask, shape):F3}");
    }

    [Fact]
    public void Find_TranslucentBoxWithWhiteTextOnTop_IsNotAVeil()
    {
        // 글 상자의 반투명한 검은 바탕은 덧칠과 같은 꼴 — 그 위에 뜬 흰 글(덧칠보다 밝은 섬)이 있으면 덧칠 위에 그린 것이 있다는 뜻. 걷으면 글의 바탕이 사라짐
        using var page = Page();
        using var shape = EllipseMask(W, H, new Point(500, 700), new Size(120, 76), 15);
        using var img = Veiled(page, shape, 0.52);
        for (int row = 0; row < 3; row++)   // 흰 글 세 줄 (굵은 획 토막)
            for (int i = 0; i < 7; i++)
                img.Rectangle(new Rect(425 + i * 22, 672 + row * 24, 14, 9), Scalar.White, -1);
        Assert.Null(SeeThrough.Find(img, [Seed]));
    }

    [Fact]
    public void Find_VeilFarLargerThanItsSeed_IsNotTakenHalfway()
    {
        // 범위를 끝까지 넓히고도 덩어리가 범위 밖으로 이어지면 잘린 반쪽만 걷게 됨 — 그럴 바엔 안 잡음
        using var page = Page();
        using var shape = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        shape.Rectangle(new Rect(60, 600, 880, 200), Scalar.White, -1);        // 쪽을 가로지르는 긴 덧칠
        using var img = Veiled(page, shape, 0.52);
        using var found = SeeThrough.Find(img, [new Rect(64, 696, 8, 8)]);      // 왼쪽 끝의 아주 작은 씨앗
        Assert.True(found == null || IoU(found.Mask, shape) >= 0.90, found == null ? "" : $"잘린 채 잡힘: IoU {IoU(found.Mask, shape):F3}");
    }

    [Fact]
    public void Find_VeilBarelyReachedByTheSearchWindow_IsFoundWhole()
    {
        // 찾는 범위가 덧칠의 가장자리만 스친 경우(실제 쪽: 부위 상자 곁의 덧칠): 넓히기를 몇 번 더 해서라도 통째로 잡음 — 세 번에서 멈추면 한 뼘 모자라 잘림
        using var page = Page();
        using var shape = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        shape.Rectangle(new Rect(600, 600, 200, 190), Scalar.White, -1);
        using var img = Veiled(page, shape, 0.52);
        var seed = new Rect(330, 620, 220, 150);                                // 사방 30% 넓힌 범위의 오른쪽 끝이 x = 616 — 덧칠을 16px만 스침
        using var found = SeeThrough.Find(img, [seed], priorTop: 133);          // 씨앗 상자에는 덧칠이 없어 봉우리가 안 섬 — 앞서 잰 값으로 찾음
        Assert.NotNull(found);
        Assert.True(IoU(found!.Mask, shape) >= 0.90, $"IoU {IoU(found.Mask, shape):F3}");
    }
}
