using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>글꼴로 그리는 효과음 블록(SfxText): 쓸 생성 그림이 없는 블록은 번역 글을 상자에 맞춰 그림 — 가운데·줄 간격 1.18·글자 #111111·외곽선 #ffffff (Carrot OverlayText)</summary>
public class SfxTextBlockTests
{
    private const int W = 400, H = 400;
    /// <summary>쪽 px (100,100)~(300,300)</summary>
    private static readonly SfxBox Box = new(250, 250, 500, 500);

    private static Mat Gray() => new(H, W, MatType.CV_8UC3, Scalar.All(200));

    private static SfxSidecar Record(params SfxBlock[] blocks) => new() { Version = SfxSidecar.CurrentVersion, Source = "x", SrcLen = 1, Blocks = blocks };

    private static SfxFiles Files(TempDir dir)
    {
        var files = SfxFiles.ForOut(dir.At("out", "p.png"));
        Directory.CreateDirectory(files.Dir);
        return files;
    }

    /// <summary>불투명 빨강 레이어 파일을 씀</summary>
    private static void RedLayer(SfxFiles files, string id)
    {
        using var red = new Mat(20, 20, MatType.CV_8UC4, new Scalar(0, 0, 255, 255));
        Assert.True(ImgIo.Write(files.Layer(id), red));
    }

    /// <summary>얹은 그림에서 (어두운 글자 픽셀 수, 흰 외곽선 픽셀 수, 빨강 픽셀 수, 상자 16px 밖에서 바뀐 픽셀 수)</summary>
    private static (int Ink, int White, int Red, int Outside) Drawn(SfxFiles files, SfxSidecar record, string? font = null)
    {
        using var b = Gray();
        using var o = SfxOverlay.Load(files, record, b, font);
        using var draw = b.Clone();
        o?.ApplyLayers(draw);
        int ink = 0, white = 0, red = 0, outside = 0;
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            var p = draw.At<Vec3b>(y, x);
            if (p == new Vec3b(200, 200, 200)) continue;
            if (x < 84 || x >= 316 || y < 84 || y >= 316) outside++;
            if (p.Item0 < 60 && p.Item1 < 60 && p.Item2 < 60) ink++;
            else if (p.Item0 > 250 && p.Item1 > 250 && p.Item2 > 250) white++;
            else if (p.Item2 > 200 && p.Item0 < 60) red++;
        }
        return (ink, white, red, outside);
    }

    [Fact]
    public void BlockWithoutLayer_DrawsItsTranslation_InsideTheBox()
    {
        using var dir = new TempDir();
        var record = Record(new SfxBlock("b1", "FX001", Box, "ドン", "쾅"));

        var (ink, white, red, outside) = Drawn(Files(dir), record);

        Assert.True(ink > 2000, $"ink {ink}");      // 상자를 채우는 큰 글자
        Assert.True(white > 300, $"white {white}"); // 흰 외곽선
        Assert.Equal((0, 0), (red, outside));
    }

    [Theory]
    [InlineData(false, "ドン", "쾅")]    // 꺼진 그림
    [InlineData(true, "ドン", "콰앙")]   // 번역을 고친 뒤의 옛 그림
    [InlineData(true, "ドーン", "쾅")]   // 원문을 고친 뒤의 옛 그림
    public void LayerThatIsNotUsed_DrawsTextInstead(bool enabled, string madeFrom, string madeTo)
    {
        using var dir = new TempDir();
        var files = Files(dir);
        RedLayer(files, "b1");
        var record = Record(new SfxBlock("b1", "FX001", Box, "ドン", "쾅", new SfxLayer(enabled, madeFrom, madeTo)));

        var (ink, _, red, _) = Drawn(files, record);

        Assert.True(ink > 2000, $"ink {ink}");
        Assert.Equal(0, red);
    }

    [Fact]
    public void ActiveLayer_DrawsTheImage_NotText()
    {
        using var dir = new TempDir();
        var files = Files(dir);
        RedLayer(files, "b1");
        var record = Record(new SfxBlock("b1", "FX001", Box, "ドン", "쾅", new SfxLayer(true, "ドン", "쾅")));

        var (ink, white, red, _) = Drawn(files, record);

        Assert.Equal((0, 0, 200 * 200), (ink, white, red));
    }

    [Fact]
    public void ActiveLayerWhoseFileIsMissing_DrawsNothing()
    {
        // 그림이 있어야 할 블록을 글로 바꿔 그리지 않음 (파일이 돌아오면 그림)
        using var dir = new TempDir();
        using var b = Gray();
        var record = Record(new SfxBlock("b1", "FX001", Box, "ドン", "쾅", new SfxLayer(true, "ドン", "쾅")));

        Assert.Null(SfxOverlay.Load(Files(dir), record, b));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    public void EmptyTranslation_DrawsNothing(string translation)
    {
        using var dir = new TempDir();
        using var b = Gray();

        Assert.Null(SfxOverlay.Load(Files(dir), Record(new SfxBlock("b1", "FX001", Box, "ドン", translation)), b));
    }

    [Fact]
    public void TextBlocks_KeepRecordOrder_WithImages_AndSurviveClone()
    {
        using var dir = new TempDir();
        var files = Files(dir);
        RedLayer(files, "b2");
        using var b = Gray();
        // 글 블록 뒤의 그림 블록이 같은 상자를 덮음 — 기록 차례대로 얹으면 빨강만 남음
        var record = Record(new SfxBlock("b1", "FX001", Box, "ドン", "쾅"), new SfxBlock("b2", "FX002", Box, "バン", "빵", new SfxLayer(true, "バン", "빵")));

        using var o = SfxOverlay.Load(files, record, b)!;
        using var clone = o.CloneLayers();
        using var draw = b.Clone();
        clone.ApplyLayers(draw);

        Assert.Equal(2, clone.Count);
        Assert.Equal(new Vec3b(0, 0, 255), draw.At<Vec3b>(200, 200));
        Assert.Equal(new Vec3b(0, 0, 255), draw.At<Vec3b>(110, 110));
    }

    [Fact]
    public void UnknownFont_FallsBack_StillDraws()
    {
        using var dir = new TempDir();

        var (ink, _, _, _) = Drawn(Files(dir), Record(new SfxBlock("b1", "FX001", Box, "ドン", "쾅")), "이런 글꼴은 없음");

        Assert.True(ink > 2000, $"ink {ink}");
    }

    [Fact]
    public void TextTooLongForTheBox_StaysAtTheReadableMinimum()
    {
        var text = string.Join(" ", Enumerable.Repeat("두근두근", 60));

        Assert.Equal(10, SfxText.FitSize(text, vertical: false, 40, 30, "Malgun Gothic"));
    }

    [Fact]
    public void FitSize_GrowsToFillTheBox_AndShrinksWithIt()
    {
        int big = SfxText.FitSize("쾅", false, 300, 300, "Malgun Gothic"), small = SfxText.FitSize("쾅", false, 40, 40, "Malgun Gothic");

        Assert.InRange(big, 150, 256);     // 상자를 채우게 커짐 (줄 높이 1.18 → 254 이하)
        Assert.InRange(small, 20, 34);
        Assert.Equal(256, SfxText.FitSize("쾅", false, 2000, 2000, "Malgun Gothic"));   // 상한
    }

    [Fact]
    public void FitSize_DoesNotBreakAWordJustToGrow()
    {
        // 세 글자 낱말은 한 줄에 — 두 줄로 끊으면 더 크게 들어가지만 낱말이 갈라짐
        int size = SfxText.FitSize("휘이청", false, 300, 400, "Malgun Gothic");

        Assert.InRange(size, 80, 115);   // 폭 300에 세 글자 (끊으면 160 넘게 커짐)
        Assert.InRange(SfxText.FitSize("철컥 철컥", false, 300, 400, "Malgun Gothic"), 120, 170);   // 띄어 쓴 곳에서는 줄을 나눔
    }

    [Fact]
    public void FitSize_Vertical_BoundedByColumnWidth()
    {
        int size = SfxText.FitSize("두근", true, 30, 400, "Malgun Gothic");

        Assert.InRange(size, 20, 26);   // 열 폭 30 ÷ 1.18
    }

    [Theory]
    [InlineData("쾅", 200, 200, 40)]                              // 폭 한계 50·높이 한계 166 → 40
    [InlineData("쾅", 60, 200, 15)]                               // 폭 60 ÷ 4
    [InlineData("두근두근두근두근두근두근두근두근", 100, 40, 12)]   // 16자: 줄 4 → 높이 한계 8 → 하한 12
    [InlineData("", 200, 200, 40)]                                // 빈 글은 한 글자로 침
    public void EstimateSize_CarrotFormula(string text, double w, double h, int expected) =>
        Assert.Equal(expected, SfxText.EstimateSize(text, w, h));

    [Theory]
    [InlineData("vertical", 34, 400, true)]      // 추정 12px → 열 round(34 ÷ 13.8) = 2
    [InlineData("vertical", 35, 400, false)]     // 열 3
    [InlineData("vertical", 100, 600, false)]    // 추정 25px → 열 3
    [InlineData("horizontal", 34, 400, false)]
    public void IsVertical_NeedsVerticalSource_AndAtMostTwoColumns(string direction, double w, double h, bool vertical) =>
        Assert.Equal(vertical, SfxText.IsVertical(new SfxBlock("b1", "FX001", Box, "ドン", "두근", Direction: direction), "두근", w, h));

    [Theory]
    [InlineData(20, 1.1)]
    [InlineData(40, 2.2)]
    [InlineData(100, 4.0)]
    [InlineData(2, 0.4)]     // 하한 0.35 → 0.1 단위로 올림
    public void OutlinePx_CarrotFormula(double size, double expected) =>
        Assert.Equal(expected, SfxText.OutlinePx(size), 6);

    [Fact]
    public void VerticalBlock_StacksCharacters()
    {
        using var dir = new TempDir();
        using var b = Gray();
        // 쪽 px (190,40)~(220,360): 폭 30 → 세로
        var record = Record(new SfxBlock("b1", "FX001", new SfxBox(475, 100, 75, 800), "ドキ", "두근", Direction: "vertical"));

        using var o = SfxOverlay.Load(Files(dir), record, b)!;
        using var draw = b.Clone();
        o.ApplyLayers(draw);

        // 두 글자가 위아래로 놓임 — 글자가 있는 줄의 범위가 글자 하나 높이보다 훨씬 김
        int top = -1, bottom = -1;
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
            if (draw.At<Vec3b>(y, x).Item0 < 60) { if (top < 0) top = y; bottom = y; }
        Assert.True(bottom - top > 36, $"{top}..{bottom}");
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
            if (draw.At<Vec3b>(y, x) != new Vec3b(200, 200, 200)) Assert.InRange(x, 180, 230);
    }
}
