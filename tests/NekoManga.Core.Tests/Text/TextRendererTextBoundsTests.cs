using System.Drawing;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.TextTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>TextRenderer.Render의 textRects — 블록마다 실제로 그린 글의 자리 (식자 탭의 선택 상자가 글에 붙게)</summary>
public class TextRendererTextBoundsTests
{
    private static AppSettings Plain(double outline = 0) => new()
    {
        LetterFontFamily = "Arial", LetterColorHex = "#000000", LetterOutlineColorHex = "#0000FF", LetterOutlineScale = outline, LetterAutoContrast = false,
    };

    /// <summary>손으로 잡은 큰 자리(400×300)에 짧은 글</summary>
    private static TextBlockInfo Block(string text = "HHHH", double size = 40) => new(100, 600, 500, 900, "", text, 20, false, "#000000", ManualRect: true, SizePx: size);

    private static (RectangleF[] Text, List<TextRenderer.BlockLayout> Layouts, Rect Ink) Drawn(AppSettings s, params TextBlockInfo[] blocks)
    {
        using var page = SolidPage(600, 1457, 255);
        using var img = TextRenderer.Render(page, blocks, 1, 1, s, out _, out var layouts, out var text);
        // 실제로 바뀐 픽셀의 상자
        using var diff = new Mat(); Cv2.Absdiff(page, img, diff);
        using var gray = new Mat(); Cv2.CvtColor(diff, gray, ColorConversionCodes.BGR2GRAY);
        using var on = new Mat(); Cv2.Threshold(gray, on, 8, 255, ThresholdTypes.Binary);
        return (text, layouts, Cv2.BoundingRect(on));
    }

    private static void AssertHugs(RectangleF box, Rect ink, float slack = 4)
    {
        // 글의 픽셀은 상자 안에 있고 (가장자리 번짐 2px), 상자는 글보다 slack px 넘게 크지 않음
        Assert.True(box.Left <= ink.Left + 2 && box.Top <= ink.Top + 2 && box.Right >= ink.Right - 2 && box.Bottom >= ink.Bottom - 2, $"box {box} ink {ink}");
        Assert.True(ink.Left - box.Left <= slack && ink.Top - box.Top <= slack && box.Right - ink.Right <= slack && box.Bottom - ink.Bottom <= slack, $"box {box} ink {ink}");
    }

    [Fact]
    public void ShortTextInALargeBlock_BoxHugsTheInk_NotTheBlock()
    {
        var (text, layouts, ink) = Drawn(Plain(), Block());

        var box = Assert.Single(text);
        var area = layouts[0].Rect;
        AssertHugs(box, ink);
        // 글 자리(360×282)보다 훨씬 작고 그 한가운데
        Assert.True(box.Width < area.Width * 0.5f && box.Height < area.Height * 0.3f, $"box {box} area {area}");
        Assert.InRange(box.Left + box.Width / 2, area.Left + area.Width / 2 - 3, area.Left + area.Width / 2 + 3);
        Assert.InRange(box.Top + box.Height / 2, area.Top + area.Height / 2 - 12, area.Top + area.Height / 2 + 12);
    }

    [Fact]
    public void Outline_IsInsideTheBox()
    {
        var (text, _, ink) = Drawn(Plain(outline: 4), Block());

        AssertHugs(text[0], ink);
    }

    [Fact]
    public void MoreLines_MakeATallerBox_LeftAlignedTextStaysInside()
    {
        var one = Drawn(Plain(), Block("HH"));
        var three = Drawn(Plain(), Block("HH\nHHHHHH\nH") with { ManualLines = true, Align = "Left" });

        AssertHugs(three.Text[0], three.Ink);
        Assert.True(three.Text[0].Height > one.Text[0].Height * 2.2f, $"{three.Text[0]} vs {one.Text[0]}");
        Assert.True(three.Text[0].Width > one.Text[0].Width * 2.2f);
    }

    [Fact]
    public void StackedVerticalSfx_BoxIsTallAndNarrow()
    {
        // 세로 효과음은 글자를 한 줄에 하나씩 쌓음
        var sfx = new TextBlockInfo(200, 300, 300, 800, "", "HHHH", 20, true, "#000000", ManualRect: true, Sfx: true);

        var (text, layouts, ink) = Drawn(Plain(), sfx);

        AssertHugs(text[0], ink);
        Assert.True(text[0].Height > text[0].Width * 2.5f, $"{text[0]}");
        Assert.True(text[0].Height < layouts[0].Rect.Height);
    }

    [Fact]
    public void RotatedText_GivesTheBoxBeforeTurning_SameAsTheUnrotatedBlock()
    {
        // 창은 상자를 글 자리 가운데 기준으로 같이 돌림 — 돌리기 전의 자리를 줌
        var straight = Drawn(Plain(), Block());
        var turned = Drawn(Plain(), Block() with { RotationDeg = 30 });

        Assert.Equal(straight.Text[0], turned.Text[0]);
        Assert.NotEqual(straight.Ink, turned.Ink);
    }

    [Fact]
    public void HiddenEmptyAndSkippedBlocks_FallBackToTheLayoutRect()
    {
        using var page = SolidPage(600, 1457, 255);
        TextBlockInfo[] blocks = [Block() with { Hidden = true }, Block("") with { Y1 = 100, Y2 = 400 }, Block() with { Y1 = 1000, Y2 = 1300 }];

        using var img = TextRenderer.Render(page, blocks, 1, 1, Plain(), out _, out var layouts, out var text, skip: 2);

        Assert.Equal(3, text.Length);
        for (int i = 0; i < 3; i++) Assert.Equal(layouts[i].Rect, text[i]);
    }

    [Fact]
    public void EachBlockGetsItsOwnBox_AndThePictureIsTheSameAsWithoutAskingForBoxes()
    {
        using var page = SolidPage(600, 1457, 255);
        TextBlockInfo[] blocks = [Block("HH"), Block("HHHHHH") with { Y1 = 1000, Y2 = 1300 }];

        using var a = TextRenderer.Render(page, blocks, 1, 1, Plain(2), out _, out var layouts, out var text);
        using var b = TextRenderer.Render(page, blocks, 1, 1, Plain(2), out _, out _);

        Assert.True(text[0].Bottom < text[1].Top);
        Assert.True(text[1].Width > text[0].Width * 2);
        Assert.True(layouts[0].Rect.Contains(text[0]) && layouts[1].Rect.Contains(text[1]));
        using var diff = new Mat(); Cv2.Absdiff(a, b, diff);
        using var gray = new Mat(); Cv2.CvtColor(diff, gray, ColorConversionCodes.BGR2GRAY);
        Assert.Equal(0, Cv2.CountNonZero(gray));
    }
}
