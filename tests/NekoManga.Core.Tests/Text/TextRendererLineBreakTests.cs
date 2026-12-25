using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using static NekoManga.Core.Tests.TextTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>식자가 고르는 줄 나눔(TextRenderer → LineBreaks): 줄 수는 적게, 붙어 읽히는 말은 한 줄에, 글자 크기는 그대로임.</summary>
public class TextRendererLineBreakTests
{
    private static AppSettings Arial() => new() { LetterFontFamily = "Arial" };

    /// <summary>손으로 잡은 블록 (그 사각형이 자리).</summary>
    private static TextBlockInfo Manual(int x1, int y1, int x2, int y2, string text) =>
        new(x1, y1, x2, y2, "", text, 20, false, "#000000", ManualRect: true);

    /// <summary>감지기가 잡은 블록 (원고에서 풍선을 잼).</summary>
    private static TextBlockInfo Auto(int x1, int y1, int x2, int y2, string text, bool vertical = false) =>
        new(x1, y1, x2, y2, "", text, 20, vertical, "#000000");

    [Fact]
    public void DrawnLines_ShortWordBetweenTwoLongOnes_GoesWithTheLastLine()
    {
        // 두 나눔의 가장 긴 줄이 같으면 끝 줄이 긴 쪽 (앞줄부터 채우지 않음)
        using var page = SolidPage(800, 800);
        var b = Manual(250, 250, 550, 550, "HHHH H HHHH") with { SizePx = 40 };

        Assert.Equal(["HHHH", "H HHHH"], TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0));
    }

    [Fact]
    public void DrawnLines_WordGap_CountsTowardTheLineWidth()
    {
        // 어절 사이 간격까지 넣어 줄 폭을 봄 (간격을 빼고 보면 끝의 한 글자가 윗줄에 붙음)
        using var page = SolidPage(800, 800);
        var b = Manual(300, 300, 433, 491, "HH H HHH H") with { SizePx = 40 };

        Assert.Equal(["HH H", "HHH", "H"], TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0));
    }

    [Fact]
    public void DrawnLines_LineAdvance_CountsTowardTheTextHeight()
    {
        // 줄 간격으로 글 높이를 봄 (줄 높이로 재면 넉 줄이 들어간다고 봄)
        using var page = SolidPage(800, 800);
        var b = Manual(300, 300, 456, 555, "HH H H HHHH H") with { SizePx = 40 };

        Assert.Equal(["HH H H", "HHHH", "H"], TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0));
    }

    [Fact]
    public void DrawnLines_KoreanBoundNoun_StaysWithTheWordBeforeIt()
    {
        // '할 수'를 가르지 않음 (줄 길이를 고르게 하면 그 사이에서 갈림)
        using var page = SolidPage(800, 800);
        var b = Manual(280, 200, 520, 600, "나는 할 수 있어") with { SizePx = 40 };

        Assert.Equal(["나는", "할 수 있어"], TextRenderer.DrawnLines(page, [b], 1, 1, new AppSettings { LetterFontFamily = "Malgun Gothic" }, 0));
    }

    [Fact]
    public void DrawnLines_TallBubble_PutsTwoWordsOnALineInsteadOfStackingThem()
    {
        // 길쭉한 풍선이라도 넉넉히 들어가면 한 줄에 한 어절씩 쌓지 않음
        using var page = SolidPage(800, 1000, 150);
        DrawBubble(page, 400, 500, 120, 260);
        var b = Auto(370, 400, 430, 600, "HHH HHH HHH HHH", vertical: true) with { SizePx = 30 };

        Assert.Equal(["HHH HHH", "HHH HHH"], TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0));
    }

    [Fact]
    public void DrawnLines_TextWithTypedNewline_KeepsTheParagraphs()
    {
        // 직접 넣은 줄바꿈이 있는 글은 문단마다 따로 (고르개를 안 탐)
        using var page = SolidPage(800, 800);
        var b = Manual(250, 250, 550, 550, "HHHH H HHHH\nHH") with { SizePx = 40 };

        var lines = TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0);

        Assert.Equal("HH", lines[^1]);
        Assert.Equal("HHHH H HHHH", string.Join(" ", lines[..^1]));
    }

    [Theory]
    [InlineData("HHHH H HHHH")]
    [InlineData("HH, HHHH HHH H HHHHH HH")]
    [InlineData("HHHHHHHHHHHHHHHHHH HH")]
    public void DrawnLines_AnyText_KeepsEveryWordInOrder(string text)
    {
        using var page = SolidPage(800, 800);
        var b = Manual(250, 250, 550, 550, text);

        var lines = TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0);

        Assert.Equal(text.Replace(" ", ""), string.Concat(lines).Replace(" ", ""));
    }

    [Fact]
    public void DrawnLines_RoundBubble_NeverTakesALineWiderThanTheBubbleAllows()
    {
        // 둥근 풍선의 줄은 자리 폭의 0.92까지 — 한 줄이 그보다 길면 두 줄이 빠듯해도 두 줄 (네모 자리의 한도로 보면 한 줄이 됨)
        using var page = SolidPage(800, 1000, 150);
        DrawBubble(page, 400, 500, 200, 125);
        var probe = Auto(300, 450, 500, 550, "HHH HHH");
        var placed = TextRenderer.PlanLayout(page, [probe], 1, 1, Arial())[0];
        var rect = placed.Rect;
        Assert.True(placed.Round);
        var b = probe with { SizePx = rect.Width / 4.71 };   // 한 줄이면 자리 폭의 0.96쯤

        using var font = new System.Drawing.Font("Arial", (float)b.SizePx, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
        using var bmp = new System.Drawing.Bitmap(8, 8);
        using var g = System.Drawing.Graphics.FromImage(bmp);
        float oneLine = g.MeasureString("HHH", font, System.Drawing.PointF.Empty, System.Drawing.StringFormat.GenericTypographic).Width * 2 + (float)b.SizePx * 0.21f;
        Assert.InRange(oneLine / rect.Width, 0.93f, 0.995f);
        Assert.InRange(rect.Height / rect.Width, 0.56f, 0.655f);

        Assert.Equal(["HHH", "HHH"], TextRenderer.DrawnLines(page, [b], 1, 1, Arial(), 0));
    }

    [Fact]
    public void Render_MoreWordsThanTheChooserTakes_AreStillArrangedAtThePlannedSize()
    {
        // 고르개가 안 받는 긴 글은 옛 줄 나눔 그대로: 크기를 줄이거나 어절을 꺾지 않음
        using var page = SolidPage(800, 800);
        var text = string.Join(" ", Enumerable.Repeat("HH", 20));
        var b = Manual(250, 250, 550, 550, text);
        var s = Arial();

        using var img = TextRenderer.Render(page, [b], 1, 1, s, out var sizes);
        var lines = TextRenderer.DrawnLines(page, [b], 1, 1, s, 0);

        var plan = TextRenderer.PlanLayout(page, [b], 1, 1, s)[0];
        Assert.Equal(plan.Size, sizes[0], 3);
        Assert.Equal(text, string.Join(" ", lines));
        // 글자 단위 꺾기 길로 빠지면 줄이 자리 폭을 넘음
        using var ink = ChangedMask(page, img);
        Assert.True(OpenCvSharp.Cv2.BoundingRect(ink).Width <= plan.Rect.Width + 2, $"{OpenCvSharp.Cv2.BoundingRect(ink).Width} > {plan.Rect.Width}");
    }

    [Fact]
    public void Render_ChosenLines_AreDrawnAtThePlannedSize()
    {
        // 줄 나눔을 고르는 블록도 계획한 크기 그대로 그림
        using var page = SolidPage(800, 800);
        var b = Manual(250, 250, 550, 550, "HHHH H HHHH HHHH H HHHH");
        var s = Arial();

        using var img = TextRenderer.Render(page, [b], 1, 1, s, out var sizes);

        Assert.Equal(TextRenderer.PlanLayout(page, [b], 1, 1, s)[0].Size, sizes[0], 3);
    }

    [Fact]
    public void DrawnLines_SoundEffectBlock_KeepsTheClassicLines()
    {
        // 효과음 블록은 줄 나눔 고르개를 안 탐 (앞줄부터 채우는 옛 줄 그대로)
        using var page = SolidPage(800, 800);
        var sfx = new TextBlockInfo(250, 250, 550, 550, "", "HHHH H HHHH", 20, false, "#000000", Sfx: true, SizePx: 40);

        Assert.Equal(["HHHH H", "HHHH"], TextRenderer.DrawnLines(page, [sfx], 1, 1, Arial(), 0));
    }
}
