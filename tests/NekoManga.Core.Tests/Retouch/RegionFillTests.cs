using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>손질 탭의 채우기(RegionFill): 고른 자리를 둘레에 맞춰 메움. 무늬 잇기가 먼저고 못 메운 자리만 LaMa (LaMa는 가짜로 갈아 끼움)</summary>
public class RegionFillTests
{
    private static Mat Solid(int w, int h, byte gray) => new(h, w, MatType.CV_8UC3, new Scalar(gray, gray, gray));

    private static Mat Hole(int w, int h, Rect at)
    {
        var m = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        m.Rectangle(at, Scalar.All(255), -1);
        return m;
    }

    /// <summary>마스크 자리를 (1, 2, 3)으로 칠하는 가짜 LaMa (부른 횟수와 받은 마스크의 픽셀 수를 적음)</summary>
    private sealed class FakeLama
    {
        public int Calls, MaskPx;
        public void Inpaint(Mat img, Mat mask)
        {
            Calls++;
            MaskPx += Cv2.CountNonZero(mask);
            img.SetTo(new Scalar(1, 2, 3), mask);
        }
    }

    /// <summary>씨앗이 정해진 잡음 판 (메워도 우연히 같은 값이 나오지 않게)</summary>
    private static Mat Noise(int w, int h)
    {
        var m = new Mat(h, w, MatType.CV_8UC3);
        var rng = new Random(7);
        var buf = new byte[w * h * 3];
        rng.NextBytes(buf);
        System.Runtime.InteropServices.Marshal.Copy(buf, 0, m.Data, buf.Length);
        return m;
    }

    /// <summary>마스크 밖에서 두 그림이 다른 픽셀 수</summary>
    private static int ChangedOutside(Mat before, Mat after, Mat hole)
    {
        using var diff = new Mat();
        Cv2.Absdiff(before, after, diff);
        using var gray = diff.Reshape(1, diff.Rows * diff.Cols);
        using var any = new Mat();
        Cv2.Reduce(gray, any, ReduceDimension.Column, ReduceTypes.Max, -1);
        using var changed = any.Reshape(1, diff.Rows);
        using var outside = new Mat();
        Cv2.BitwiseNot(hole, outside);
        using var hit = new Mat();
        Cv2.BitwiseAnd(changed, outside, hit);
        return Cv2.CountNonZero(hit);
    }

    [Fact]
    public void FlatSurroundings_AreFilledWithoutLama()
    {
        // 회색 바탕의 낙서를 덮어 고름: 둘레가 평평하니 그 색으로 메움 (LaMa를 안 부름)
        using var page = Solid(300, 300, 180);
        Cv2.Line(page, new Point(120, 130), new Point(180, 170), Scalar.All(0), 5);
        Cv2.Line(page, new Point(180, 130), new Point(120, 170), Scalar.All(0), 5);
        using var hole = Hole(300, 300, new Rect(105, 115, 90, 70));
        var lama = new FakeLama();

        var outcome = RegionFill.Fill(page, hole, FillMethod.Auto, lama.Inpaint);

        Assert.Equal(0, lama.Calls);
        Assert.Equal(0, outcome.LeftPx);
        Assert.Equal(90 * 70, outcome.TexturePx);
        for (int y = 120; y < 180; y += 7)
            for (int x = 110; x < 190; x += 7)
                Assert.InRange(page.At<Vec3b>(y, x).Item0, 177, 183);
    }

    [Fact]
    public void LamaMethod_SendsTheWholeHoleToLama()
    {
        using var page = Solid(200, 200, 180);
        using var hole = Hole(200, 200, new Rect(60, 70, 40, 30));
        var lama = new FakeLama();

        var outcome = RegionFill.Fill(page, hole, FillMethod.Lama, lama.Inpaint);

        Assert.Equal(1, lama.Calls);
        Assert.Equal(40 * 30, lama.MaskPx);
        Assert.Equal(new FillOutcome(0, 40 * 30, 0), outcome);
        Assert.Equal(new Vec3b(1, 2, 3), page.At<Vec3b>(80, 70));
        Assert.Equal(new Vec3b(180, 180, 180), page.At<Vec3b>(80, 110));
    }

    [Fact]
    public void TextureMethod_NeverCallsLama_AndReportsWhatItCouldNotFill()
    {
        // 무늬 잇기의 상한보다 큰 자리: 자동은 LaMa로 넘기고, 무늬 잇기만 고르면 그대로 두고 알림
        using var page = Noise(700, 700);
        using var before = page.Clone();
        using var hole = Hole(700, 700, new Rect(100, 100, 500, 500));
        var lama = new FakeLama();

        var texture = RegionFill.Fill(page, hole, FillMethod.Texture, lama.Inpaint);

        Assert.Equal(0, lama.Calls);
        Assert.Equal(500 * 500, texture.LeftPx);
        Assert.Equal(0, texture.TexturePx + texture.LamaPx);
        using (var diff = new Mat())
        {
            Cv2.Absdiff(page, before, diff);
            using var flat = diff.Reshape(1);
            Assert.Equal(0, Cv2.CountNonZero(flat));   // 못 메운 자리는 한 픽셀도 안 건드림
        }

        var auto = RegionFill.Fill(page, hole, FillMethod.Auto, lama.Inpaint);

        Assert.Equal(1, lama.Calls);
        Assert.Equal(new FillOutcome(0, 500 * 500, 0), auto);
    }

    [Theory]
    [InlineData(FillMethod.Auto)]
    [InlineData(FillMethod.Texture)]
    [InlineData(FillMethod.Lama)]
    public void PixelsOutsideTheHole_NeverChange(FillMethod method)
    {
        using var page = Noise(260, 260);
        using var before = page.Clone();
        using var hole = new Mat(260, 260, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(hole, new Point(130, 120), 28, Scalar.All(255), -1);
        Cv2.Circle(hole, new Point(60, 200), 9, Scalar.All(255), -1);
        // 그림 전체를 덮어쓰는 버릇 없는 가짜: 그래도 고른 자리 밖은 그대로여야 함
        void Sloppy(Mat img, Mat mask) => img.SetTo(new Scalar(9, 9, 9));

        RegionFill.Fill(page, hole, method, Sloppy);

        Assert.Equal(0, ChangedOutside(before, page, hole));
    }

    [Fact]
    public void NoLama_ReportsWhatIsLeft()
    {
        using var page = Noise(200, 200);
        using var before = page.Clone();
        using var hole = Hole(200, 200, new Rect(60, 70, 40, 30));

        var outcome = RegionFill.Fill(page, hole, FillMethod.Lama, null);

        Assert.Equal(new FillOutcome(0, 0, 40 * 30), outcome);
        using var diff = new Mat();
        Cv2.Absdiff(page, before, diff);
        using var flat = diff.Reshape(1);
        Assert.Equal(0, Cv2.CountNonZero(flat));
    }

    [Fact]
    public void EmptyHole_DoesNothing()
    {
        using var page = Noise(100, 100);
        using var before = page.Clone();
        using var hole = new Mat(100, 100, MatType.CV_8UC1, Scalar.All(0));
        var lama = new FakeLama();

        var outcome = RegionFill.Fill(page, hole, FillMethod.Auto, lama.Inpaint);

        Assert.Equal(default, outcome);
        Assert.Equal(0, lama.Calls);
        using var diff = new Mat();
        Cv2.Absdiff(page, before, diff);
        using var flat = diff.Reshape(1);
        Assert.Equal(0, Cv2.CountNonZero(flat));
    }

    [Fact]
    public void WrongShapes_Throw()
    {
        using var page = Solid(50, 50, 0);
        using var small = new Mat(40, 40, MatType.CV_8UC1, Scalar.All(0));
        using var color = new Mat(50, 50, MatType.CV_8UC3, Scalar.All(0));

        Assert.Throws<ArgumentException>(() => RegionFill.Fill(page, small, FillMethod.Auto, null));
        Assert.Throws<ArgumentException>(() => RegionFill.Fill(page, color, FillMethod.Auto, null));
    }
}
