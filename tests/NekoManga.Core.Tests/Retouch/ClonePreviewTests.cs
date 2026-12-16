using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>ClonePreview.At — 복제 도장을 그 자리에 찍으면 원본의 어느 네모가 붓의 어느 네모로 오는지 (붓 커서 안 미리보기)</summary>
public class ClonePreviewTests
{
    private static readonly Size Page = new(1000, 800);

    [Fact]
    public void NoSource_NoPreview()
    {
        Assert.Null(ClonePreview.At(new Point(100, 100), 10, null, false, default, Page));
    }

    [Fact]
    public void BeforeTheFirstStroke_TheSourcePointItselfComesUnderTheCursor()
    {
        // 간격은 첫 획에서 정해짐 — 그 전에는 어디에 대든 찍어 둔 자리가 붓 한가운데
        var p = ClonePreview.At(new Point(300, 400), 10, new Point(120, 90), anchored: false, new Point(999, 999), Page);

        Assert.NotNull(p);
        Assert.Equal(new Point(120, 90), p.Value.SourceCenter);
        Assert.Equal(new Rect(110, 80, 21, 21), p.Value.Source);
        Assert.Equal(new Rect(290, 390, 21, 21), p.Value.Target);
    }

    [Fact]
    public void AfterTheFirstStroke_TheSourceFollowsTheCursorAtTheFixedOffset()
    {
        // 정렬: 원본 = 붓 + 간격 (찍어 둔 자리와 상관없음)
        var p = ClonePreview.At(new Point(300, 400), 10, new Point(120, 90), anchored: true, new Point(-50, 25), Page);

        Assert.Equal(new Point(250, 425), p!.Value.SourceCenter);
        Assert.Equal(new Rect(240, 415, 21, 21), p.Value.Source);
        Assert.Equal(new Rect(290, 390, 21, 21), p.Value.Target);
    }

    [Fact]
    public void SourceRunningOffThePage_OnlyThePartThatExistsIsShown()
    {
        // 원본이 왼쪽·위로 그림 밖 — 도장도 그 픽셀은 안 칠함
        var p = ClonePreview.At(new Point(300, 400), 10, new Point(0, 0), anchored: true, new Point(-295, -398), Page);

        Assert.Equal(new Rect(0, 0, 16, 13), p!.Value.Source);
        Assert.Equal(new Rect(295, 398, 16, 13), p.Value.Target);
        Assert.Equal(new Point(5, 2), p.Value.SourceCenter);
    }

    [Fact]
    public void BrushRunningOffThePage_IsCutAtThePageEdge()
    {
        // 붓이 오른쪽·아래 끝에 걸침 — 그림 안의 부분만
        var p = ClonePreview.At(new Point(995, 795), 10, new Point(0, 0), anchored: true, new Point(-500, -500), Page);

        Assert.Equal(new Rect(985, 785, 15, 15), p!.Value.Target);
        Assert.Equal(new Rect(485, 285, 15, 15), p.Value.Source);
    }

    [Theory]
    [InlineData(-1, 100)]
    [InlineData(100, 800)]
    [InlineData(1000, 10)]
    public void CursorOutsideThePage_NoPreview(int x, int y)
    {
        Assert.Null(ClonePreview.At(new Point(x, y), 10, new Point(50, 50), true, new Point(5, 5), Page));
    }

    [Fact]
    public void SourceWhollyOffThePage_NoPreview()
    {
        Assert.Null(ClonePreview.At(new Point(100, 100), 10, new Point(0, 0), true, new Point(-500, 0), Page));
    }

    [Fact]
    public void SameRectsTheStampUses_PaintedPixelsStayInsideTheTarget()
    {
        // 실제 도장과 맞댐: 그 자리에 한 번 찍어 바뀐 자리는 미리보기의 Target 안이고, 그 픽셀은 Source의 같은 자리 것
        using var page = new Mat(80, 100, MatType.CV_8UC3, Scalar.All(255));
        Cv2.Rectangle(page, new Rect(0, 0, 30, 30), new Scalar(0, 0, 200), -1);
        using var layer = new RetouchLayer(page, null);
        var brush = new RetouchBrush(6, 1.0, 1.0);
        var delta = new Point(-58, -38);
        var at = new Point(60, 40);

        var preview = ClonePreview.At(at, brush.Radius, new Point(2, 2), true, delta, new Size(100, 80));
        layer.BeginClone(brush, delta);
        layer.StrokeTo(at);
        var changed = layer.EndStroke();

        Assert.NotNull(preview);
        Assert.True(preview.Value.Target.Contains(changed), $"{changed} in {preview.Value.Target}");
        var px = layer.View.At<Vec3b>(at.Y, at.X);
        Assert.Equal(new Vec3b(0, 0, 200), px);
        Assert.Equal(delta, preview.Value.Source.Location - preview.Value.Target.Location);
    }
}
