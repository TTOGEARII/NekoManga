using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>손질 레이어(RetouchLayer): 식자 전 원고 위에 얹는 BGRA 그림. 붓·복제 도장·원본 되살리기·조각 얹기·되돌리기</summary>
public class RetouchLayerTests
{
    private static Mat Solid(int w, int h, byte gray) => new(h, w, MatType.CV_8UC3, new Scalar(gray, gray, gray));

    private static Vec3b Px(Mat m, int x, int y) => m.At<Vec3b>(y, x);

    /// <summary>두 그림이 픽셀까지 같은지</summary>
    private static bool Same(Mat a, Mat b)
    {
        if (a.Size() != b.Size() || a.Type() != b.Type()) return false;
        using var d = new Mat();
        Cv2.Absdiff(a, b, d);
        using var flat = d.Reshape(1);
        return Cv2.CountNonZero(flat) == 0;
    }

    /// <summary>base에 레이어를 새로 얹은 그림 (View가 늘 이것과 같아야 함)</summary>
    private static Mat Composed(Mat baseImg, RetouchLayer layer)
    {
        var c = baseImg.Clone();
        RetouchLayer.Composite(c, layer.Layer);
        return c;
    }

    private static readonly RetouchBrush Hard4 = new(4, 1, 1);

    /// <summary>가로로 밝아지는 판 (픽셀 값 = x)</summary>
    private static Mat Ramp(int w, int h)
    {
        var m = new Mat(h, w, MatType.CV_8UC3);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                m.Set(y, x, new Vec3b((byte)x, (byte)x, (byte)x));
        return m;
    }

    [Fact]
    public void Composite_OpaquePixel_ReplacesBase_TransparentKeepsBase()
    {
        using var page = Solid(20, 20, 100);
        using var layer = new Mat(20, 20, MatType.CV_8UC4, Scalar.All(0));
        layer.Set(5, 5, new Vec4b(10, 20, 30, 255));

        RetouchLayer.Composite(page, layer);

        Assert.Equal(new Vec3b(10, 20, 30), Px(page, 5, 5));
        Assert.Equal(new Vec3b(100, 100, 100), Px(page, 6, 6));
    }

    [Fact]
    public void Composite_HalfAlpha_Blends()
    {
        using var page = Solid(8, 8, 0);
        using var layer = new Mat(8, 8, MatType.CV_8UC4, Scalar.All(0));
        layer.Set(3, 3, new Vec4b(200, 200, 200, 128));

        RetouchLayer.Composite(page, layer);

        Assert.InRange(Px(page, 3, 3).Item0, 99, 101);   // 200 × 128/255
    }

    [Fact]
    public void Dab_HardBrush_IsADisk()
    {
        var d = RetouchLayer.Dab(5, 1);

        Assert.Equal(11 * 11, d.Length);
        Assert.Equal(255, d[5 * 11 + 5]);    // 가운데
        Assert.Equal(255, d[5 * 11 + 0]);    // 거리 5
        Assert.Equal(255, d[2 * 11 + 1]);    // 거리 5 (3, 4)
        Assert.Equal(0, d[0]);               // 모서리, 거리 7.07
    }

    [Fact]
    public void Dab_SoftBrush_FallsOff()
    {
        var d = RetouchLayer.Dab(10, 0);
        byte At(int dx) => d[10 * 21 + 10 + dx];

        Assert.Equal(255, At(0));
        Assert.InRange(At(5), 1, 254);
        for (int dx = 1; dx <= 10; dx++) Assert.True(At(dx) <= At(dx - 1), $"거리 {dx}에서 늘어남");
        Assert.True(At(10) < At(5));
    }

    [Fact]
    public void Brush_OneStroke_PaintsALineAndViewEqualsComposite()
    {
        using var page = Solid(100, 100, 255);
        using var layer = new RetouchLayer(page);

        layer.BeginBrush(Hard4, Scalar.All(0));
        layer.StrokeTo(new Point(20, 50));
        var changed = layer.StrokeTo(new Point(80, 50));
        var whole = layer.EndStroke();

        Assert.Equal(0, Px(layer.View, 50, 50).Item0);
        Assert.Equal(0, Px(layer.View, 50, 54).Item0);      // 반지름 안
        Assert.Equal(255, Px(layer.View, 50, 56).Item0);    // 반지름 밖
        Assert.Equal(255, Px(layer.View, 50, 62).Item0);
        Assert.Equal(255, layer.Layer.At<Vec4b>(50, 50).Item3);
        Assert.True(changed.Contains(new Point(50, 50)));
        Assert.True(whole.Contains(new Point(20, 50)) && whole.Contains(new Point(80, 50)));
        using var expected = Composed(page, layer);
        Assert.True(Same(layer.View, expected));
        Assert.Equal(255, Px(page, 50, 50).Item0);   // base는 안 바뀜
    }

    [Fact]
    public void Brush_OverlappingDabsInOneStroke_DoNotStackOpacity()
    {
        using var page = Solid(100, 100, 255);
        using var layer = new RetouchLayer(page);

        layer.BeginBrush(new RetouchBrush(6, 1, 0.5), Scalar.All(0));
        layer.StrokeTo(new Point(30, 50));
        layer.StrokeTo(new Point(70, 50));
        layer.StrokeTo(new Point(30, 50));   // 같은 길을 되짚음
        layer.EndStroke();

        Assert.InRange(Px(layer.View, 50, 50).Item0, 126, 129);   // 흰 바탕 위 검정 50%
    }

    [Fact]
    public void Brush_SoftDabsOverlappingInOneStroke_KeepTheSoftEdge()
    {
        // 부드러운 붓의 번지는 가장자리: 한 획 안에서 겹친 도장들이 더해지면 번짐이 꽉 찬 띠로 굳음 → 획의 알파는 도장들의 최댓값
        using var page = Solid(100, 100, 255);
        using var layer = new RetouchLayer(page);
        var dab = RetouchLayer.Dab(20, 0);   // 41×41
        int off = dab[(20 + 10) * 41 + 20];  // 가운데에서 10px 벗어난 자리의 짙기

        layer.BeginBrush(new RetouchBrush(20, 0, 1), Scalar.All(0));
        layer.StrokeTo(new Point(30, 50));
        layer.StrokeTo(new Point(70, 50));   // 5px마다 도장 — (50,50)에도 하나
        layer.EndStroke();

        Assert.InRange(off, 30, 225);   // 번지는 자리 (꽉 차지도 비지도 않음)
        Assert.InRange(Px(layer.View, 50, 60).Item0, 255 - off - 4, 255 - off + 4);
    }

    [Fact]
    public void Brush_TwoStrokes_DoStack()
    {
        using var page = Solid(100, 100, 255);
        using var layer = new RetouchLayer(page);
        for (int k = 0; k < 2; k++)
        {
            layer.BeginBrush(new RetouchBrush(6, 1, 0.5), Scalar.All(0));
            layer.StrokeTo(new Point(30, 50));
            layer.StrokeTo(new Point(70, 50));
            layer.EndStroke();
        }

        Assert.InRange(Px(layer.View, 50, 50).Item0, 62, 66);   // 50%를 두 번 = 25%가 남음
        using var expected = Composed(page, layer);
        Assert.True(Same(layer.View, expected));
    }

    [Fact]
    public void Stroke_OffTheEdge_IsClipped()
    {
        using var page = Solid(50, 50, 255);
        using var layer = new RetouchLayer(page);

        layer.BeginBrush(new RetouchBrush(8, 1, 1), Scalar.All(0));
        layer.StrokeTo(new Point(-20, 10));
        var changed = layer.StrokeTo(new Point(100, 10));
        layer.EndStroke();

        Assert.True(changed.X >= 0 && changed.Y >= 0 && changed.Right <= 50 && changed.Bottom <= 50);
        Assert.Equal(0, Px(layer.View, 25, 10).Item0);
        Assert.Equal(0, Px(layer.View, 0, 10).Item0);
        Assert.Equal(0, Px(layer.View, 49, 3).Item0);
    }

    [Fact]
    public void Clone_CopiesFromTheOffset_UsingTheImageAtStrokeStart()
    {
        // 값이 x인 판에서 왼쪽 20px의 그림을 옮김: 획이 오른쪽으로 가면 원본 자리가 방금 칠한 자리를 지나감
        using var page = Ramp(200, 100);
        using var layer = new RetouchLayer(page);

        layer.BeginClone(new RetouchBrush(5, 1, 1), new Point(-20, 0));
        layer.StrokeTo(new Point(50, 50));
        layer.StrokeTo(new Point(100, 50));
        layer.EndStroke();

        Assert.Equal(30, Px(layer.View, 50, 50).Item0);
        Assert.Equal(50, Px(layer.View, 70, 50).Item0);   // 획을 시작할 때의 그림에서 (방금 칠한 30이 아님)
        Assert.Equal(80, Px(layer.View, 100, 50).Item0);
        Assert.Equal(120, Px(layer.View, 120, 50).Item0);   // 안 칠한 자리
    }

    [Fact]
    public void Clone_SourceOutside_SkipsThosePixels()
    {
        using var page = Solid(60, 60, 100);
        using var layer = new RetouchLayer(page);

        layer.BeginClone(new RetouchBrush(5, 1, 1), new Point(-100, 0));
        layer.StrokeTo(new Point(30, 30));
        var whole = layer.EndStroke();

        Assert.True(layer.IsEmpty);
        Assert.True(Same(layer.View, page));
        Assert.Equal(0, whole.Width);
        Assert.False(layer.CanUndo);
    }

    [Fact]
    public void Restore_PaintsOriginalPixels_ExceptKept()
    {
        using var page = Solid(80, 80, 255);
        using var original = Solid(80, 80, 60);
        using var keep = new Mat(80, 80, MatType.CV_8UC1, Scalar.All(0));
        keep.Rectangle(new Rect(40, 0, 40, 80), Scalar.All(255), -1);   // 오른쪽 반은 안 칠함
        using var layer = new RetouchLayer(page);

        layer.BeginRestore(new RetouchBrush(6, 1, 1), original, keep);
        layer.StrokeTo(new Point(20, 40));
        layer.StrokeTo(new Point(60, 40));
        layer.EndStroke();

        Assert.Equal(60, Px(layer.View, 25, 40).Item0);
        Assert.Equal(255, Px(layer.View, 55, 40).Item0);
        Assert.Equal(0, layer.Layer.At<Vec4b>(40, 55).Item3);
    }

    [Fact]
    public void ApplyPatch_WritesOnlyWhereAlpha()
    {
        using var page = Solid(50, 50, 255);
        using var layer = new RetouchLayer(page);
        using var patch = Solid(10, 10, 0);
        using var alpha = new Mat(10, 10, MatType.CV_8UC1, Scalar.All(0));
        alpha.Rectangle(new Rect(0, 0, 5, 10), Scalar.All(255), -1);

        var changed = layer.ApplyPatch(patch, alpha, new Rect(20, 20, 10, 10));

        Assert.Equal(0, Px(layer.View, 22, 25).Item0);
        Assert.Equal(255, Px(layer.View, 27, 25).Item0);
        Assert.Equal(new Rect(20, 20, 10, 10), changed);
        Assert.True(layer.CanUndo);
        using var expected = Composed(page, layer);
        Assert.True(Same(layer.View, expected));
    }

    [Fact]
    public void Undo_Redo_RoundTrip()
    {
        using var page = Solid(100, 100, 255);
        using var layer = new RetouchLayer(page);
        layer.BeginBrush(Hard4, Scalar.All(0));
        layer.StrokeTo(new Point(20, 50));
        layer.StrokeTo(new Point(80, 50));
        layer.EndStroke();
        using var painted = layer.View.Clone();

        var undone = layer.Undo();

        Assert.True(undone.Width > 0);
        Assert.True(layer.IsEmpty);
        Assert.True(Same(layer.View, page));
        Assert.False(layer.CanUndo);
        Assert.True(layer.CanRedo);

        layer.Redo();

        Assert.True(Same(layer.View, painted));
        Assert.True(layer.CanUndo);
        Assert.False(layer.CanRedo);
    }

    [Fact]
    public void NewStroke_ClearsRedo()
    {
        using var page = Solid(60, 60, 255);
        using var layer = new RetouchLayer(page);
        void Dot(int x) { layer.BeginBrush(Hard4, Scalar.All(0)); layer.StrokeTo(new Point(x, 30)); layer.EndStroke(); }
        Dot(10);
        layer.Undo();
        Assert.True(layer.CanRedo);

        Dot(40);

        Assert.False(layer.CanRedo);
        Assert.Equal(0, layer.Redo().Width);
    }

    [Fact]
    public void Clear_IsOneUndoableStep()
    {
        using var page = Solid(60, 60, 255);
        using var layer = new RetouchLayer(page);
        void Dot(int x) { layer.BeginBrush(Hard4, Scalar.All(0)); layer.StrokeTo(new Point(x, 30)); layer.EndStroke(); }
        Dot(10); Dot(40);
        using var painted = layer.View.Clone();

        var cleared = layer.Clear();

        Assert.True(cleared.Width > 0);
        Assert.True(layer.IsEmpty);
        Assert.True(Same(layer.View, page));

        layer.Undo();

        Assert.True(Same(layer.View, painted));
        Assert.True(layer.Clear().Width > 0);   // 되살아난 것을 다시 지움
    }

    [Fact]
    public void Clear_WhenAlreadyEmpty_DoesNothing()
    {
        using var page = Solid(30, 30, 255);
        using var layer = new RetouchLayer(page);

        Assert.Equal(0, layer.Clear().Width);
        Assert.False(layer.CanUndo);
    }

    [Fact]
    public void EmptyStroke_LeavesNoStep()
    {
        using var page = Solid(30, 30, 255);
        using var layer = new RetouchLayer(page);

        layer.BeginBrush(Hard4, Scalar.All(0));
        Assert.True(layer.InStroke);
        var whole = layer.EndStroke();

        Assert.False(layer.InStroke);
        Assert.Equal(0, whole.Width);
        Assert.False(layer.CanUndo);
    }

    [Fact]
    public void UndoHistory_IsCapped()
    {
        using var page = Solid(40, 40, 255);
        using var layer = new RetouchLayer(page);
        for (int k = 0; k < RetouchLayer.MaxSteps + 5; k++)
        {
            layer.BeginBrush(new RetouchBrush(1, 1, 1), Scalar.All(0));
            layer.StrokeTo(new Point(k % 30 + 5, 20));
            layer.EndStroke();
        }

        int undone = 0;
        while (layer.Undo().Width > 0) undone++;

        Assert.Equal(RetouchLayer.MaxSteps, undone);
    }

    [Fact]
    public void Constructor_WithLayer_ShowsItInTheView()
    {
        using var page = Solid(20, 20, 255);
        var given = new Mat(20, 20, MatType.CV_8UC4, Scalar.All(0));
        given.Set(7, 9, new Vec4b(0, 0, 0, 255));

        using var layer = new RetouchLayer(page, given);

        Assert.Equal(0, Px(layer.View, 9, 7).Item0);
        Assert.Equal(255, Px(layer.View, 10, 7).Item0);
        Assert.False(layer.IsEmpty);
        Assert.False(layer.CanUndo);
    }

    [Fact]
    public void Constructor_WrongSizeOrChannels_Throws()
    {
        using var page = Solid(20, 20, 255);
        using var small = new Mat(10, 10, MatType.CV_8UC4, Scalar.All(0));
        using var bgr = new Mat(20, 20, MatType.CV_8UC3, Scalar.All(0));
        using var gray = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));

        Assert.Throws<ArgumentException>(() => new RetouchLayer(page, small));
        Assert.Throws<ArgumentException>(() => new RetouchLayer(page, bgr));
        Assert.Throws<ArgumentException>(() => new RetouchLayer(gray));
    }

    /// <summary>판의 한 자리를 그 색으로 칠함</summary>
    private static void Paint(Mat m, Rect at, byte b, byte g, byte r)
    {
        using var roi = new Mat(m, at);
        roi.SetTo(new Scalar(b, g, r));
    }

    [Fact]
    public void HasColor_GrayPageWithSlightTint_False()
    {
        // 흑백 원고를 컬러 jpg로 저장하면 채널이 조금씩 어긋남 — 색으로 안 침
        using var page = Solid(400, 600, 200);
        Paint(page, new Rect(0, 0, 400, 300), 196, 200, 206);
        Paint(page, new Rect(100, 350, 200, 100), 20, 22, 18);

        Assert.False(RetouchLayer.HasColor(page));
    }

    [Fact]
    public void HasColor_ColoredArea_True()
    {
        // 채색한 장: 살색이 쪽의 열에 하나쯤
        using var page = Solid(400, 600, 255);
        Paint(page, new Rect(50, 100, 200, 120), 170, 200, 240);

        Assert.True(RetouchLayer.HasColor(page));
    }

    [Fact]
    public void HasColor_TinyColoredSpot_False()
    {
        // 흑백 쪽의 작은 색 얼룩(스캔 티·도장)은 채색이 아님 — 쪽의 1% 아래
        using var page = Solid(400, 600, 255);
        Paint(page, new Rect(10, 10, 40, 40), 0, 0, 255);

        Assert.False(RetouchLayer.HasColor(page));
    }

    [Fact]
    public void HasColor_LargePage_SameAnswerAsSmall()
    {
        // 큰 쪽은 줄여서 봄 — 답은 같아야 함
        using var gray = Solid(2400, 3600, 128);
        using var colored = Solid(2400, 3600, 255);
        Paint(colored, new Rect(300, 600, 1200, 720), 170, 200, 240);

        Assert.False(RetouchLayer.HasColor(gray));
        Assert.True(RetouchLayer.HasColor(colored));
    }

    [Fact]
    public void HasColor_NotBgr_Throws()
    {
        using var gray = new Mat(20, 20, MatType.CV_8UC1, Scalar.All(0));

        Assert.Throws<ArgumentException>(() => RetouchLayer.HasColor(gray));
    }

    [Fact]
    public void Measure_WithoutPlain_IsTheView()
    {
        using var b = Solid(60, 60, 200);
        using var layer = new RetouchLayer(b);

        Assert.Same(layer.View, layer.Measure);
    }

    [Fact]
    public void Measure_WithPlain_FollowsStrokeUndoRedoPatchAndClear()
    {
        // 결과 창: 손질 탭 바탕은 효과음 패치를 얹은 그림(View), 식자의 풍선 재기는 패치 없는 바탕 + 손질(Measure)
        using var patched = Solid(60, 60, 128);
        using var plain = Solid(60, 60, 255);
        using var layer = new RetouchLayer(patched, null, plain);

        layer.BeginBrush(new RetouchBrush(3, 1, 1), Scalar.All(0));
        layer.StrokeTo(new Point(10, 10));
        layer.EndStroke();
        Assert.Equal((0, 0), (Px(layer.View, 10, 10).Item0, Px(layer.Measure, 10, 10).Item0));
        Assert.Equal((128, 255), (Px(layer.View, 40, 40).Item0, Px(layer.Measure, 40, 40).Item0));

        layer.Undo();
        Assert.Equal((128, 255), (Px(layer.View, 10, 10).Item0, Px(layer.Measure, 10, 10).Item0));
        layer.Redo();
        Assert.Equal((0, 0), (Px(layer.View, 10, 10).Item0, Px(layer.Measure, 10, 10).Item0));

        using (var piece = Solid(5, 5, 50))
        using (var alpha = new Mat(5, 5, MatType.CV_8UC1, Scalar.All(255)))
            layer.ApplyPatch(piece, alpha, new Rect(30, 30, 5, 5));
        Assert.Equal((50, 50), (Px(layer.View, 31, 31).Item0, Px(layer.Measure, 31, 31).Item0));

        layer.Clear();
        Assert.Equal((128, 255), (Px(layer.View, 31, 31).Item0, Px(layer.Measure, 31, 31).Item0));
        Assert.Equal((128, 255), (Px(layer.View, 10, 10).Item0, Px(layer.Measure, 10, 10).Item0));
        Assert.True(Same(layer.Measure, plain));
    }

    [Fact]
    public void Ctor_LayerAndPlain_MeasureHasTheLayer()
    {
        using var patched = Solid(60, 60, 128);
        using var plain = Solid(60, 60, 255);
        var painted = new Mat(60, 60, MatType.CV_8UC4, Scalar.All(0));
        painted.Rectangle(new Rect(5, 5, 4, 4), new Scalar(0, 0, 0, 255), -1);

        using var layer = new RetouchLayer(patched, painted, plain);

        Assert.Equal((0, 0), (Px(layer.View, 6, 6).Item0, Px(layer.Measure, 6, 6).Item0));
        Assert.Equal((128, 255), (Px(layer.View, 20, 20).Item0, Px(layer.Measure, 20, 20).Item0));
    }

    [Fact]
    public void Ctor_PlainOfAnotherSize_Throws()
    {
        using var patched = Solid(60, 60, 128);
        using var plain = Solid(61, 60, 255);

        Assert.Throws<ArgumentException>(() => new RetouchLayer(patched, null, plain).Dispose());
    }

    [Theory]
    [InlineData(10, 10, 20, 20, 60, 60, true)]
    [InlineData(40, 40, 20, 20, 60, 60, true)]                  // 오른쪽 아래 끝에 딱 맞음
    [InlineData(41, 40, 20, 20, 60, 60, false)]
    [InlineData(-1, 0, 20, 20, 60, 60, false)]
    [InlineData(int.MaxValue - 5, 0, 30, 30, 120, 100, false)]  // 덧셈이 넘쳐 음수가 되면 안을 지나감 (기록을 손으로 고친 값)
    [InlineData(0, int.MaxValue - 5, 30, 30, 120, 100, false)]
    public void Inside_IsTheBoundsCheckWithoutOverflow(int x, int y, int w, int h, int width, int height, bool inside)
    {
        Assert.Equal(inside, RetouchLayer.Inside(x, y, w, h, width, height));
    }
}
