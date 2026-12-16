using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>보내기 전 가리기(SfxMask): 획 → 쪽 마스크(Carrot imageRedactionRaster), 겹침 판정, 흰색 가림, 줄인 그림의 마스크, 선택 도구의 셈, 다른 쪽에 복사</summary>
public class SfxMaskTests
{
    private static SfxMaskStroke Rect(double x1, double y1, double x2, double y2, string op = SfxMask.Hide) =>
        new(SfxMask.Rectangle, [new(x1, y1), new(x2, y2)], 1, op);

    private static SfxMaskStroke Brush(string shape, double size, string op, params (double X, double Y)[] pts) =>
        new(shape, [.. pts.Select(p => new SfxMaskPoint(p.X, p.Y))], size, op);

    private static bool On(Mat m, int x, int y) => m.At<byte>(y, x) == 255;

    [Fact]
    public void Rectangle_FillsEveryPixelItTouches()
    {
        using var m = SfxMask.Rasterize(100, 80, [Rect(30.1, 40.0, 10.2, 20.7)]);   // 모서리 차례는 상관없음

        // 내림(10.2) = 10 … 올림(30.1) = 31, 내림(20.7) = 20 … 올림(40.0) = 40
        Assert.Equal((31 - 10) * (40 - 20), Cv2.CountNonZero(m));
        Assert.True(On(m, 10, 20) && On(m, 30, 39));
        Assert.False(On(m, 9, 20) || On(m, 31, 39) || On(m, 10, 19) || On(m, 10, 40));
    }

    [Fact]
    public void Rectangle_OutsideThePage_IsClipped()
    {
        using var m = SfxMask.Rasterize(50, 40, [Rect(-20, -20, 10, 10), Rect(45, 35, 500, 500)]);

        Assert.Equal(10 * 10 + 5 * 5, Cv2.CountNonZero(m));
    }

    [Fact]
    public void RoundStamp_CoversPixelsWhoseCentersAreWithinTheRadius()
    {
        using var m = SfxMask.Rasterize(100, 100, [Brush(SfxMask.Round, 10, SfxMask.Hide, (50, 50))]);

        Assert.True(On(m, 45, 49));    // 가운데 (45.5, 49.5): 거리 4.53
        Assert.False(On(m, 45, 46));   // (45.5, 46.5): 거리 5.70
        Assert.True(On(m, 54, 50) && On(m, 50, 54) && On(m, 49, 45));
        Assert.False(On(m, 55, 50) || On(m, 44, 50));
        Assert.Equal(80, Cv2.CountNonZero(m));   // 반지름 5의 원에 가운데가 드는 픽셀 수
    }

    [Fact]
    public void SquareStamp_FillsTheBox()
    {
        using var m = SfxMask.Rasterize(100, 100, [Brush(SfxMask.Square, 10, SfxMask.Hide, (50, 50))]);

        Assert.Equal(100, Cv2.CountNonZero(m));
        Assert.True(On(m, 45, 45) && On(m, 54, 54));
        Assert.False(On(m, 44, 45) || On(m, 55, 54));
    }

    [Fact]
    public void BrushSegment_IsStampedWithoutGaps()
    {
        using var m = SfxMask.Rasterize(200, 60, [Brush(SfxMask.Round, 8, SfxMask.Hide, (10, 30), (150, 30), (150, 50))]);

        for (int x = 10; x <= 150; x++) Assert.True(On(m, x, 30), $"x {x}");
        for (int y = 30; y < 50; y++) Assert.True(On(m, 150, y), $"y {y}");
        Assert.False(On(m, 80, 35));   // 반지름 4 밖
    }

    [Fact]
    public void Restore_ErasesWhatWasHiddenBefore_NotAfter()
    {
        var hide = Rect(10, 10, 50, 50);
        var erase = Brush(SfxMask.Square, 10, SfxMask.Restore, (30, 30));

        using var after = SfxMask.Rasterize(60, 60, [hide, erase]);
        using var before = SfxMask.Rasterize(60, 60, [erase, hide]);

        Assert.False(On(after, 30, 30));
        Assert.True(On(after, 12, 12));
        Assert.Equal(40 * 40 - 100, Cv2.CountNonZero(after));
        Assert.Equal(40 * 40, Cv2.CountNonZero(before));   // 먼저 지운 것은 뒤의 가림에 덮임
    }

    [Fact]
    public void IsolationGroup_ItsEraserOnlyErasesInsideTheGroup()
    {
        // 있던 가림 위에 '가림 + 지우개' 묶음을 복사 — 묶음의 지우개는 있던 가림을 못 지움
        var existing = Rect(0, 0, 40, 40);
        var copied = new[] { Rect(20, 20, 60, 60) with { Isolation = [1] }, Rect(0, 0, 30, 30, SfxMask.Restore) with { Isolation = [1] } };

        using var m = SfxMask.Rasterize(80, 80, [existing, .. copied]);
        using var flat = SfxMask.Rasterize(80, 80, [existing, Rect(20, 20, 60, 60), Rect(0, 0, 30, 30, SfxMask.Restore)]);

        Assert.True(On(m, 5, 5));          // 있던 가림은 그대로
        Assert.True(On(m, 25, 25));        // 묶음 안에서는 지워졌지만 있던 가림이 덮고 있음
        Assert.True(On(m, 50, 50));
        Assert.False(On(flat, 5, 5));      // 묶음이 아니면 다 지움
        Assert.Equal(40 * 40 + 40 * 40 - 20 * 20, Cv2.CountNonZero(m));
    }

    [Fact]
    public void IsolationGroups_SeparateRunsAreSeparateLayers_ThenLaterPlainEraserEditsAll()
    {
        var a = Rect(0, 0, 10, 10) with { Isolation = [1] };
        var b = Rect(0, 0, 20, 20, SfxMask.Restore) with { Isolation = [2] };   // 다른 묶음의 지우개는 a를 못 지움
        var plain = Rect(0, 0, 5, 5, SfxMask.Restore);                           // 묶음 밖 지우개는 합친 마스크를 고침

        using var m = SfxMask.Rasterize(30, 30, [a, b, plain]);

        Assert.Equal(100 - 25, Cv2.CountNonZero(m));
        Assert.False(On(m, 2, 2));
        Assert.True(On(m, 8, 8));
    }

    [Fact]
    public void Touches_AnyMaskedPixelInsideTheBoxRect()
    {
        using var m = SfxMask.Rasterize(200, 100, [Rect(100, 50, 110, 60)]);

        Assert.True(SfxMask.Touches(m, new SfxBox(450, 400, 100, 200)));    // 쪽 px (90,40)~(110,60)
        Assert.False(SfxMask.Touches(m, new SfxBox(400, 400, 100, 200)));   // (80,40)~(100,60) — 맞닿기만
        Assert.False(SfxMask.Touches(m, new SfxBox(0, 0, 100, 100)));
    }

    [Fact]
    public void ApplyWhite_OnlyMaskedPixels()
    {
        using var img = new Mat(40, 40, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var m = SfxMask.Rasterize(40, 40, [Rect(5, 5, 10, 10)]);

        SfxMask.ApplyWhite(img, m);

        Assert.Equal(new Vec3b(255, 255, 255), img.At<Vec3b>(7, 7));
        Assert.Equal(new Vec3b(10, 20, 30), img.At<Vec3b>(12, 12));
        using var other = new Mat(41, 40, MatType.CV_8UC3);
        Assert.Throws<ArgumentException>(() => SfxMask.ApplyWhite(other, m));
    }

    [Fact]
    public void Derived_Upscaled_MasksTheFootprintGrownByFourPixels()
    {
        // 쪽의 (100,100) 한 픽셀을 가리고 (90,90)부터 20×20을 4배로 늘림
        using var m = SfxMask.Rasterize(300, 300, [Rect(100, 100, 101, 101)]);

        using var d = SfxMask.Derived(m, new Rect(90, 90, 20, 20), 80, 80);

        // 원고 열 96~104가 가림에 닿음 → 늘린 그림의 열 (96-90)×4 = 24 … (105-90)×4 − 1 = 59
        Assert.True(On(d, 24, 40) && On(d, 59, 40) && On(d, 40, 24) && On(d, 40, 59));
        Assert.False(On(d, 23, 40) || On(d, 60, 40) || On(d, 40, 23) || On(d, 40, 60));
        Assert.Equal(36 * 36, Cv2.CountNonZero(d));
    }

    [Fact]
    public void Derived_Downscaled_KeepsAnyMaskedSourcePixel()
    {
        using var m = SfxMask.Rasterize(1000, 1000, [Rect(500, 500, 501, 501)]);

        using var d = SfxMask.Derived(m, new Rect(0, 0, 1000, 1000), 100, 100);   // 픽셀 하나가 원고 10px

        Assert.True(On(d, 50, 50));
        Assert.True(On(d, 49, 50));    // 원고 490~500 + 4px이 가림(500)에 닿음
        Assert.False(On(d, 48, 50) || On(d, 51, 50));   // 510 − 4 = 506 > 500
        Assert.Equal(4, Cv2.CountNonZero(d));
    }

    [Fact]
    public void Derived_EmptyMask_IsEmpty()
    {
        using var m = SfxMask.Rasterize(100, 100, []);
        using var d = SfxMask.Derived(m, new Rect(0, 0, 100, 100), 50, 50);

        Assert.Equal(0, Cv2.CountNonZero(d));
    }

    [Fact]
    public void HitTest_TopmostFirst_BrushPaddedByHalfItsSize()
    {
        var strokes = new[] { Rect(0, 0, 50, 50), Brush(SfxMask.Round, 10, SfxMask.Restore, (40, 40), (60, 40)) };

        Assert.Equal(1, SfxMask.HitTest(strokes, 36, 36));    // 붓 상자 (35,35)~(65,45)에 듦 — 위의 것
        Assert.Equal(0, SfxMask.HitTest(strokes, 30, 30));
        Assert.Equal(1, SfxMask.HitTest(strokes, 65, 45));    // 가장자리 포함
        Assert.Equal(-1, SfxMask.HitTest(strokes, 66, 40));
    }

    [Fact]
    public void Moved_KeepsEveryPointOnThePage()
    {
        var s = Brush(SfxMask.Round, 10, SfxMask.Hide, (10, 10), (30, 20));

        var moved = SfxMask.Moved(s, -50, 500, 100, 100);

        Assert.Equal([new SfxMaskPoint(0, 90), new SfxMaskPoint(20, 100)], moved.Points);
    }

    [Fact]
    public void Resized_RectangleOnly_TopLeftAnchored_AtLeastOnePixel()
    {
        var r = Rect(40, 40, 20, 20);

        Assert.Equal([new SfxMaskPoint(20, 20), new SfxMaskPoint(70, 55)], SfxMask.Resized(r, 70, 55, 100, 100).Points);
        Assert.Equal([new SfxMaskPoint(20, 20), new SfxMaskPoint(21, 21)], SfxMask.Resized(r, 0, 0, 100, 100).Points);
        Assert.Equal([new SfxMaskPoint(20, 20), new SfxMaskPoint(100, 100)], SfxMask.Resized(r, 999, 999, 100, 100).Points);
        var brush = Brush(SfxMask.Round, 10, SfxMask.Hide, (10, 10));
        Assert.Same(brush, SfxMask.Resized(brush, 50, 50, 100, 100));
    }

    [Theory]
    [InlineData(100, 200, 100, 200, false, null)]
    [InlineData(100, 200, 200, 400, false, "size")]        // 같은 크기만
    [InlineData(100, 200, 200, 400, true, null)]
    [InlineData(100, 200, 200, 401, true, "aspect")]       // 비율은 정수로 꼭 같아야 함
    [InlineData(100, 200, 0, 400, true, "dimensions")]
    [InlineData(100, 200, 200001, 400002, true, "dimensions")]
    public void CopyProblem_SizeAndAspect(int sw, int sh, int tw, int th, bool proportional, string? expected) =>
        Assert.Equal(expected, SfxMask.CopyProblem(sw, sh, [Rect(1, 1, 5, 5)], tw, th, proportional));

    [Theory]
    [InlineData(40, 100, 10100, "brush")]         // 40 × 101 = 4040 > 4000
    [InlineData(40, 100, 10000, null)]            // 40 × 100 = 4000
    [InlineData(4, 1000, 249, "brush")]           // 4 × 0.249 < 1
    [InlineData(4, 1000, 250, null)]
    public void CopyProblem_ScaledBrushMustStayInRange(double size, int sw, int tw, string? expected)
    {
        var strokes = new[] { Rect(1, 1, 5, 5), Brush(SfxMask.Round, size, SfxMask.Hide, (5, 5)) };

        Assert.Equal(expected, SfxMask.CopyProblem(sw, sw, strokes, tw, tw, true));
    }

    [Fact]
    public void Scaled_UsesTheWidthFactor_ClampsPoints_ScalesBrushOnly()
    {
        var strokes = new[] { Rect(10, 20, 100, 200) with { Size = 7 }, Brush(SfxMask.Square, 8, SfxMask.Restore, (50, 99.9)) };

        var scaled = SfxMask.Scaled(strokes, 100, 250, 249);

        Assert.Equal([new SfxMaskPoint(25, 50), new SfxMaskPoint(250, 249)], scaled[0].Points);   // 500 → 쪽 높이 249로
        Assert.Equal(7, scaled[0].Size);       // 사각형의 크기 칸은 그대로
        Assert.Equal(20, scaled[1].Size);
        Assert.Equal((125, 249), (scaled[1].Points[0].X, scaled[1].Points[0].Y));
        Assert.Equal(SfxMask.Restore, scaled[1].Operation);
    }

    [Fact]
    public void Merged_ReplaceOrEmpty_TakesTheCopy()
    {
        var existing = new[] { Rect(0, 0, 5, 5) };
        var copied = new[] { Rect(10, 10, 20, 20) };

        Assert.Equal(copied, SfxMask.Merged(existing, copied, replace: true));
        Assert.Equal(copied, SfxMask.Merged([], copied, replace: false));
        Assert.Equal(existing, SfxMask.Merged(existing, [], replace: false));
        Assert.Empty(SfxMask.Merged(existing, [], replace: true));
    }

    [Fact]
    public void Merged_CopyWithoutErasers_IsAppendedPlain()
    {
        var merged = SfxMask.Merged([Rect(0, 0, 5, 5)], [Rect(10, 10, 20, 20)], replace: false);

        Assert.Equal(2, merged.Count);
        Assert.All(merged, s => Assert.Null(s.Isolation));
    }

    [Fact]
    public void Merged_CopyWithAnEraser_GetsItsOwnGroup_AfterTheHighestExisting()
    {
        var existing = new[] { Rect(0, 0, 5, 5), Rect(1, 1, 2, 2) with { Isolation = [3] } };
        // 복사본은 이미 묶음 [7] 안에 있던 것 — 공통 앞머리는 떼고 새 번호를 붙임
        var copied = new[] { Rect(10, 10, 20, 20) with { Isolation = [7] }, Rect(12, 12, 14, 14, SfxMask.Restore) with { Isolation = [7, 2] } };

        var merged = SfxMask.Merged(existing, copied, replace: false);

        Assert.Equal([4], merged[2].Isolation);
        Assert.Equal([4, 2], merged[3].Isolation);
        Assert.Null(merged[0].Isolation);
    }

    [Fact]
    public void Merged_TooManyStrokes_Throws()
    {
        var many = Enumerable.Range(0, 600).Select(i => Rect(i, 0, i + 1, 1)).ToList();

        Assert.Throws<InvalidOperationException>(() => SfxMask.Merged(many, many, replace: false));
        Assert.Equal(600, SfxMask.Merged(many, many, replace: true).Count);
    }

    [Fact]
    public void Stroke_EqualsByValue()
    {
        Assert.Equal(Rect(1, 2, 3, 4), Rect(1, 2, 3, 4));
        Assert.NotEqual(Rect(1, 2, 3, 4), Rect(1, 2, 3, 5));
        Assert.NotEqual(Rect(1, 2, 3, 4), Rect(1, 2, 3, 4) with { Isolation = [1] });
        Assert.Equal(Rect(1, 2, 3, 4) with { Isolation = [1] }, Rect(1, 2, 3, 4) with { Isolation = [1] });
    }
}
