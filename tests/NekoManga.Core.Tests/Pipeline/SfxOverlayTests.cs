using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>효과음 기록 판 3 얹기(SfxOverlay, B2): 지운 조각과 생성 그림을 따로 — 생성 그림은 만들 때의 글이 지금 블록과 같을 때만, 블록 상자를 꽉 채워 늘려(Carrot object-fit: fill),
/// 쪽 밖은 잘라 안쪽만. 지운 조각은 base 크기가 다르면 비율로 옮김. 흑백 쪽도 색 그대로 (2026-12-12)</summary>
public class SfxOverlayTests
{
    private const int W = 120, H = 100;
    private static readonly Rect PatchAt = new(20, 20, 30, 20);
    private static readonly Rect LayerAt = new(60, 20, 30, 30);
    /// <summary>LayerAt을 0~1000으로 (120×100 → 500, 200, 250, 300)</summary>
    private static readonly SfxBox LayerBox = new(500, 200, 250, 300);

    private static Mat White(int w = W) => new(H, w, MatType.CV_8UC3, Scalar.All(255));

    /// <summary>불투명 회색 128 조각</summary>
    private static Mat GrayPatch() => new(PatchAt.Height, PatchAt.Width, MatType.CV_8UC4, new Scalar(128, 128, 128, 255));

    /// <summary>안쪽 (10,10)부터 10×10만 불투명 검정인 레이어</summary>
    private static Mat MarkLayer()
    {
        var m = new Mat(LayerAt.Height, LayerAt.Width, MatType.CV_8UC4, Scalar.All(0));
        m.Rectangle(new Rect(10, 10, 10, 10), new Scalar(0, 0, 0, 255), -1);
        return m;
    }

    private static SfxErasePatch Patch(Rect at, int baseW = W) => new("e1", at.X, at.Y, at.Width, at.Height, baseW, H);

    /// <summary>블록 b1 (원문 ドン·번역 쾅) — 레이어는 만들 때의 글을 따로 받음</summary>
    private static SfxBlock Block(SfxBox box, bool? enabled = true, string madeFrom = "ドン", string madeTo = "쾅") =>
        new("b1", "FX001", box, "ドン", "쾅", enabled is { } e ? new SfxLayer(e, madeFrom, madeTo) : null);

    /// <summary>결과 자리에 조각·레이어 파일을 쓰고 기록을 지음 (조각 e1, 블록 b1)</summary>
    private static (SfxFiles Files, SfxSidecar Record) Page(TempDir dir, Mat? patch, Mat? layer, SfxErasePatch? place = null, SfxBlock? block = null, bool off = false)
    {
        var files = SfxFiles.ForOut(dir.At("out", "p.png"));
        Directory.CreateDirectory(files.Dir);
        if (patch != null) Assert.True(ImgIo.Write(files.Erase("e1"), patch));
        if (layer != null) Assert.True(ImgIo.Write(files.Layer("b1"), layer));
        var record = new SfxSidecar
        {
            Version = SfxSidecar.CurrentVersion, Source = "x", SrcLen = 1,
            Regions = [new SfxRegion("FX001", LayerBox, 0.9)],
            ErasePatches = patch != null ? [place ?? Patch(PatchAt)] : [],
            Blocks = layer != null ? [block ?? Block(LayerBox)] : [],
            Off = off,
        };
        return (files, record);
    }

    private static int B(Mat m, int x, int y) => m.At<Vec3b>(y, x).Item0;

    [Fact]
    public void PatchThenLayer_OnlyInsideTheirRects()
    {
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, patch, layer);

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.NotNull(o);
        Assert.Equal(2, o!.Count);
        using var draw = b.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(128, B(draw, 25, 25));
        Assert.Equal(255, B(draw, 75, 35));
        o.ApplyLayers(draw);
        Assert.Equal(0, B(draw, 75, 35));
        Assert.Equal(255, B(draw, 62, 22));   // 레이어의 빈 자리
        using var diff = new Mat();
        Cv2.Absdiff(draw, b, diff);
        using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
        gray.Rectangle(PatchAt, Scalar.All(0), -1);
        gray.Rectangle(LayerAt, Scalar.All(0), -1);
        Assert.Equal(0, Cv2.CountNonZero(gray));   // 두 상자 밖은 그대로
    }

    [Fact]
    public void RegionsOnlyRecord_IsNull()
    {
        // 감지만 한 쪽 — 얹을 것이 없어 기록 없는 쪽과 같음
        using var dir = new TempDir();
        using var b = White();
        var (files, rec) = Page(dir, null, null);

        Assert.Null(SfxOverlay.Load(files, rec, b));
    }

    [Fact]
    public void OffRecord_IsNull()
    {
        // 다른 모드로 다시 식자한 쪽 — 파일은 있어도 안 얹음
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, patch, layer, off: true);

        Assert.Null(SfxOverlay.Load(files, rec, b));
    }

    [Fact]
    public void DisabledLayer_ImageIsNotDrawn_PatchStill()
    {
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, patch, layer, block: Block(LayerBox, enabled: false));

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.Equal(2, o!.Count);   // 조각 + 글꼴로 그린 글 (그림 대신)
        using var draw = b.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(128, B(draw, 25, 25));
        o.ApplyLayers(draw);
        Assert.NotEqual(0, B(draw, 75, 35));   // 그림의 검정(0)이 아님 — 글자는 #111111
    }

    [Theory]
    [InlineData("ドドン", "쾅")]   // 원문을 고침
    [InlineData("ドン", "쿵")]     // 번역을 고침
    public void LayerMadeForOtherText_ImageIsNotDrawn(string madeFrom, string madeTo)
    {
        // Carrot getActiveGeneratedLettering: 만들 때의 원문·번역이 지금 블록과 같을 때만 그림 (아니면 글꼴로 — SfxTextBlockTests)
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer, block: Block(LayerBox, madeFrom: madeFrom, madeTo: madeTo));

        Assert.Equal(0, ImageMarkPixels(files, rec, b));
    }

    /// <summary>레이어 그림의 검정 표시(쪽 px (70,30)부터 10×10) 가운데 새까만(0) 픽셀 수 — 글꼴 글자는 #111111이라 0이 아님</summary>
    private static int ImageMarkPixels(SfxFiles files, SfxSidecar rec, Mat b)
    {
        using var o = SfxOverlay.Load(files, rec, b);
        using var draw = b.Clone();
        o?.ApplyLayers(draw);
        int n = 0;
        for (int y = 30; y < 40; y++)
        for (int x = 70; x < 80; x++)
            if (draw.At<Vec3b>(y, x) == new Vec3b(0, 0, 0)) n++;
        return n;
    }

    [Fact]
    public void BlockWithoutLayer_ImageIsNotDrawn()
    {
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer, block: Block(LayerBox, enabled: null));

        Assert.Equal(0, ImageMarkPixels(files, rec, b));
    }

    [Fact]
    public void ActiveLayer_MarkIsDrawn()
    {
        // 위 시험들의 잣대가 그림을 알아보는지
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer);

        Assert.Equal(100, ImageMarkPixels(files, rec, b));
    }

    [Fact]
    public void PatchOnly_IsDrawn()
    {
        // 지운 조각은 블록과 수명이 따로 — '다시 찾기' 뒤에도 남음
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        var (files, rec) = Page(dir, patch, null);

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.Equal(1, o!.Count);
        using var draw = b.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(128, B(draw, 25, 25));
    }

    [Fact]
    public void LayerOnly_IsDrawn()
    {
        // 원문 지우기를 끈 블록 — 레이어만
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer);

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.Equal(1, o!.Count);
        using var draw = b.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(255, B(draw, 25, 25));
        o.ApplyLayers(draw);
        Assert.Equal(0, B(draw, 75, 35));
    }

    [Fact]
    public void PatchOfAnotherBaseSize_IsMovedByRatio()
    {
        // base 너비가 두 배 — 자리·크기도 두 배로 옮겨 늘림 (generate-8)
        using var dir = new TempDir();
        using var b = White(W * 2);
        using var patch = GrayPatch();
        var (files, rec) = Page(dir, patch, null);

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.Equal(1, o!.Count);
        using var draw = b.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(255, B(draw, 39, 25));
        Assert.Equal(128, B(draw, 40, 25));
        Assert.Equal(128, B(draw, 99, 39));
        Assert.Equal(255, B(draw, 100, 25));
        Assert.Equal(255, B(draw, 50, 40));
    }

    [Fact]
    public void PatchFileOfAnotherSize_IsDropped()
    {
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        var (files, rec) = Page(dir, patch, null, place: Patch(new Rect(PatchAt.X, PatchAt.Y, PatchAt.Width + 1, PatchAt.Height)));

        Assert.Null(SfxOverlay.Load(files, rec, b));
    }

    [Fact]
    public void PatchPartlyOutside_DrawsTheInsidePart()
    {
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        var (files, rec) = Page(dir, patch, null, place: Patch(new Rect(W - 10, PatchAt.Y, PatchAt.Width, PatchAt.Height)));

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.Equal(1, o!.Count);
        using var draw = b.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(255, B(draw, W - 11, 25));
        Assert.Equal(128, B(draw, W - 10, 25));
        Assert.Equal(128, B(draw, W - 1, 25));
    }

    [Fact]
    public void PatchNearIntMax_IsDropped()
    {
        // 손으로 고친 터무니없는 자리 — 넘치는 덧셈 없이 '쪽 밖'으로 빠짐
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        var (files, rec) = Page(dir, patch, null, place: Patch(new Rect(int.MaxValue - 5, 0, PatchAt.Width, PatchAt.Height)));

        Assert.Null(SfxOverlay.Load(files, rec, b));
    }

    [Fact]
    public void LayerSmallerThanTheBox_IsStretchedToFill()
    {
        // 블록 상자를 꽉 채워 늘림 (Carrot .lettering object-fit: fill)
        using var dir = new TempDir();
        using var b = White();
        using var small = new Mat(10, 10, MatType.CV_8UC4, new Scalar(60, 60, 60, 255));
        var (files, rec) = Page(dir, null, small);

        using var o = SfxOverlay.Load(files, rec, b);
        using var draw = b.Clone();
        o!.ApplyLayers(draw);

        foreach (var (x, y) in new[] { (60, 20), (89, 20), (60, 49), (89, 49), (75, 35) }) Assert.Equal(60, B(draw, x, y));
        Assert.Equal(255, B(draw, 59, 35));
        Assert.Equal(255, B(draw, 90, 35));
    }

    [Theory]
    [InlineData(0, 255)]     // 투명 검정 옆 불투명 흰색 — 가장자리가 회색으로 번지면 검은 테
    [InlineData(255, 0)]     // 투명 흰색 옆 불투명 검정 — 가장자리가 밝게 번지면 흰 테
    public void Stretch_KeepsEdgesTheColorOfTheOpaqueSide(byte clear, byte ink)
    {
        // 투명한 자리의 색은 늘려도 가장자리에 섞이지 않아야 함 (곱한 알파로 늘림)
        using var src = new Mat(1, 2, MatType.CV_8UC4);
        src.Set(0, 0, new Vec4b(clear, clear, clear, 0));
        src.Set(0, 1, new Vec4b(ink, ink, ink, 255));

        using var big = SfxOverlay.Stretch(src, new Size(8, 1));

        for (int x = 0; x < 8; x++)
        {
            var p = big.At<Vec4b>(0, x);
            if (p.Item3 > 0) Assert.True(Math.Abs(p.Item0 - ink) <= 1 && Math.Abs(p.Item1 - ink) <= 1 && Math.Abs(p.Item2 - ink) <= 1, $"x={x} {p}");
        }
        Assert.Contains(Enumerable.Range(0, 8), x => big.At<Vec4b>(0, x).Item3 is > 0 and < 255);   // 반투명 가장자리가 있음
    }

    [Fact]
    public void Stretch_PartOfTheBox_IsThatPartOfTheWhole()
    {
        // 쪽 안 부분만 늘려 만듦 (상자가 쪽보다 훨씬 커도 쪽 크기만 씀) — 전부 늘려 자른 것과 같아야 함
        using var src = new Mat(5, 7, MatType.CV_8UC4);
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < 7; x++)
                src.Set(y, x, new Vec4b((byte)(x * 37), (byte)(y * 51), (byte)((x + y) * 23), (byte)((x * 3 + y * 5) % 4 * 85)));
        var size = new Size(23, 17);
        var part = new Rect(5, 3, 10, 9);

        using var whole = SfxOverlay.Stretch(src, size);
        using var some = SfxOverlay.Stretch(src, size, part);

        Assert.Equal(part.Size, some.Size());
        for (int y = 0; y < part.Height; y++)
            for (int x = 0; x < part.Width; x++)
            {
                Vec4b a = whole.At<Vec4b>(part.Y + y, part.X + x), b = some.At<Vec4b>(y, x);
                for (int c = 0; c < 4; c++) Assert.True(Math.Abs(a[c] - b[c]) <= 1, $"({x},{y}) c{c} {a} {b}");
            }
    }

    [Fact]
    public void Stretch_OpaqueImage_IsPlainResize()
    {
        // 불투명하면 곱한 알파가 없는 셈 — 늘림의 자리 짝이 Cv2.Resize(선형)와 같아야 함
        using var src = new Mat(5, 7, MatType.CV_8UC4);
        for (int y = 0; y < 5; y++)
            for (int x = 0; x < 7; x++)
                src.Set(y, x, new Vec4b((byte)(x * 37), (byte)(y * 51), (byte)((x + y) * 23), 255));
        var size = new Size(23, 17);

        using var ours = SfxOverlay.Stretch(src, size);
        using var plain = new Mat();
        Cv2.Resize(src, plain, size, 0, 0, InterpolationFlags.Linear);

        for (int y = 0; y < size.Height; y++)
            for (int x = 0; x < size.Width; x++)
            {
                Vec4b a = plain.At<Vec4b>(y, x), b = ours.At<Vec4b>(y, x);
                for (int c = 0; c < 4; c++) Assert.True(Math.Abs(a[c] - b[c]) <= 1, $"({x},{y}) c{c} {a} {b}");
            }
    }

    [Fact]
    public void Stretch_Shrinking_AveragesLikeAreaResize()
    {
        // 5배 줄임 — 5px마다 1px 검은 세로줄이 평균으로 남아야 함 (점 뽑기면 줄이 통째로 사라지거나 까매짐)
        using var src = Lines(50, 10);
        var size = new Size(10, 2);

        using var ours = SfxOverlay.Stretch(src, size);
        using var area = new Mat();
        Cv2.Resize(src, area, size, 0, 0, InterpolationFlags.Area);

        AssertClose(area, ours);
        Assert.InRange((int)ours.At<Vec4b>(0, 0).Item0, 185, 195);   // 검은 줄(0)과 바탕(평균 237)이 1 : 4로 섞임
    }

    [Fact]
    public void Stretch_ShrinkOneAxis_GrowTheOther()
    {
        // 가로는 넓이 평균으로 줄이고 세로는 선형으로 늘림
        using var src = Lines(50, 4);
        var size = new Size(10, 8);

        using var ours = SfxOverlay.Stretch(src, size);
        using var narrow = new Mat();
        Cv2.Resize(src, narrow, new Size(10, 4), 0, 0, InterpolationFlags.Area);
        using var expected = new Mat();
        Cv2.Resize(narrow, expected, size, 0, 0, InterpolationFlags.Linear);

        AssertClose(expected, ours);
    }

    /// <summary>5px마다 1px 세로줄 (x = 0, 5, 10, …) — 줄의 짙기는 묶음마다, 바탕 밝기는 줄마다 달라 자리가 틀리면 값이 달라짐</summary>
    private static Mat Lines(int w, int h)
    {
        var m = new Mat(h, w, MatType.CV_8UC4);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte v = x % 5 == 0 ? (byte)(x / 5 * 20) : (byte)(255 - y * 9);
                m.Set(y, x, new Vec4b(v, v, v, 255));
            }
        return m;
    }

    /// <summary>두 BGRA 그림의 모든 값이 ±1 안인지</summary>
    private static void AssertClose(Mat expected, Mat actual)
    {
        Assert.Equal(expected.Size(), actual.Size());
        int w = expected.Width, h = expected.Height;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                Vec4b a = expected.At<Vec4b>(y, x), b = actual.At<Vec4b>(y, x);
                for (int c = 0; c < 4; c++) Assert.True(Math.Abs(a[c] - b[c]) <= 1, $"({x},{y}) c{c} {a} {b}");
            }
    }

    [Fact]
    public void LayerBoxPartlyOutsideOnTheLeft_DrawsTheInsidePart()
    {
        // 왼쪽으로 10px 나간 상자 — 레이어의 10번째 열이 쪽의 0번째 열
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer, block: Block(LayerBox with { X = -1000.0 / 12 }));

        using var o = SfxOverlay.Load(files, rec, b);
        using var draw = b.Clone();
        o!.ApplyLayers(draw);

        Assert.Equal(0, B(draw, 0, 35));
        Assert.Equal(0, B(draw, 9, 35));
        Assert.Equal(255, B(draw, 10, 35));
    }

    [Fact]
    public void LayerBoxPartlyOutside_DrawsTheInsidePart()
    {
        // 쪽 밖으로 나간 상자 — 안쪽만 잘라 그림 (generate-13)
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer, block: Block(LayerBox with { X = 900 }));

        using var o = SfxOverlay.Load(files, rec, b);
        using var draw = b.Clone();
        o!.ApplyLayers(draw);

        Assert.Equal(0, B(draw, W - 2, 35));    // 레이어 10번째 열 = 쪽의 118
        Assert.Equal(255, B(draw, W - 3, 35));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e300)]
    public void LayerBoxNotFinite_IsDropped(double x)
    {
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer, block: Block(LayerBox with { X = x }));

        Assert.Null(SfxOverlay.Load(files, rec, b));
    }

    [Fact]
    public void LayerBoxFarBiggerThanThePage_DrawsTheVisiblePart()
    {
        // 쪽 너비의 10배 상자 — 쪽 안 부분만 늘려 그림 (Carrot도 잘라 그림)
        using var dir = new TempDir();
        using var b = White();
        using var layer = new Mat(1, 2, MatType.CV_8UC4);
        layer.Set(0, 0, new Vec4b(40, 40, 40, 255));
        layer.Set(0, 1, new Vec4b(200, 200, 200, 255));
        var (files, rec) = Page(dir, null, layer, block: Block(new SfxBox(0, 0, 10000, 1000)));

        using var o = SfxOverlay.Load(files, rec, b);
        using var draw = b.Clone();
        o!.ApplyLayers(draw);

        Assert.Equal(40, B(draw, 0, 0));        // 늘린 그림의 왼쪽 끝
        Assert.Equal(40, B(draw, W - 1, H - 1));
    }

    [Fact]
    public void MissingLayerFile_OnlyTheLayerIsDropped()
    {
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, patch, layer);
        File.Delete(files.Layer("b1"));

        using var o = SfxOverlay.Load(files, rec, b);

        Assert.Equal(1, o!.Count);
    }

    [Fact]
    public void BrokenOrOpaqueLayer_IsDropped()
    {
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, null, layer);
        File.WriteAllBytes(files.Layer("b1"), [9, 9, 9]);
        Assert.Null(SfxOverlay.Load(files, rec, b));

        // 알파 없는 그림(손으로 바꿔 넣은 파일 등)은 레이어가 아님 — 던지지 않고 뺌
        using (var opaque = new Mat(LayerAt.Height, LayerAt.Width, MatType.CV_8UC3, Scalar.All(0))) Assert.True(ImgIo.Write(files.Layer("b1"), opaque));
        Assert.Null(SfxOverlay.Load(files, rec, b));
    }

    [Fact]
    public void GrayPage_KeepsTheColors()
    {
        // 흑백 쪽이어도 받은 그림의 색 그대로 (Carrot — generate-14)
        using var dir = new TempDir();
        using var b = White();
        using var layer = MarkLayer();
        layer.Set(0, 0, new Vec4b(0, 255, 0, 255));
        var (files, rec) = Page(dir, null, layer);

        using var o = SfxOverlay.Load(files, rec, b);
        using var draw = b.Clone();
        o!.ApplyLayers(draw);

        Assert.Equal(new Vec3b(0, 255, 0), draw.At<Vec3b>(20, 60));
    }

    [Fact]
    public void LockedLayerOrPatch_Throws()
    {
        // 백신·동기화가 쥔 그림을 '없음'으로 치면 효과음 빠진 결과물로 덮음
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, patch, layer);

        foreach (var held in new[] { files.Layer("b1"), files.Erase("e1") })
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var ex = Assert.Throws<IOException>(() => SfxOverlay.Load(files, rec, b, retries: 1, waitMs: 20));
                Assert.Contains("잠시 뒤", ex.Message);
            }
    }

    /// <summary>결과 자리에 원고와 기록을 지음 (기록의 주인 = 그 원고)</summary>
    private static (string Src, string Out) OwnedPage(TempDir dir)
    {
        var src = dir.At("src", "p.png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = new Mat(H, W, MatType.CV_8UC3, Scalar.All(200))) Assert.True(ImgIo.Write(src, img));
        var outPath = dir.At("out", "p.png");
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (_, rec) = Page(dir, patch, layer);
        var own = SfxSidecar.For(src);
        SfxSidecar.Write(outPath, rec with { Source = own.Source, SrcLen = own.SrcLen, SrcHash = own.SrcHash });
        return (src, outPath);
    }

    [Fact]
    public void ForPage_LoadsThePagesRecord_EvenAfterTheSourceIsResaved()
    {
        // 결과 창이 쪽을 읽을 때 쓰는 입구 — 같은 자리의 원고를 고쳐 저장해도 그 쪽의 기록 (detect-m9)
        using var dir = new TempDir();
        using var b = White();
        var (src, outPath) = OwnedPage(dir);

        using (var o = SfxOverlay.ForPage(outPath, src, b)) Assert.Equal(2, o!.Count);
        using (var img = new Mat(H + 10, W, MatType.CV_8UC3, Scalar.All(10))) Assert.True(ImgIo.Write(src, img));
        using (var o = SfxOverlay.ForPage(outPath, src, b)) Assert.Equal(2, o!.Count);
    }

    [Fact]
    public void ForPage_CorruptRecord_IsNull()
    {
        using var dir = new TempDir();
        using var b = White();
        var (src, outPath) = OwnedPage(dir);
        File.WriteAllText(SfxSidecar.JsonPathFor(outPath), "{ broken");

        Assert.Null(SfxOverlay.ForPage(outPath, src, b));
    }

    [Fact]
    public void CloneLayers_OutlivesTheOriginal()
    {
        // 결과 창의 글 겹은 뒤에서 그림 — 쪽을 넘겨 원래 것을 놓아도 떠 둔 레이어로 그림
        using var dir = new TempDir();
        using var b = White();
        using var patch = GrayPatch();
        using var layer = MarkLayer();
        var (files, rec) = Page(dir, patch, layer);
        var o = SfxOverlay.Load(files, rec, b)!;

        using var copy = o.CloneLayers();
        o.Dispose();
        using var draw = b.Clone();
        copy.ApplyPatches(draw);
        copy.ApplyLayers(draw);

        Assert.Equal(1, copy.Count);
        Assert.Equal(255, B(draw, 25, 25));   // 조각은 안 뜸
        Assert.Equal(0, B(draw, 75, 35));
    }

    [Fact]
    public void CompositeAt_PieceOutsideTheTarget_Throws()
    {
        using var b = White();
        using var piece = new Mat(10, 10, MatType.CV_8UC4, Scalar.All(255));

        Assert.Throws<ArgumentException>(() => RetouchLayer.CompositeAt(b, piece, new Point(W - 5, 0)));
    }
}
