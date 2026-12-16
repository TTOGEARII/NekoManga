using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>효과음 기록 판 3의 상자 (0~1000, Carrot pixelsToBbox·clampBbox)</summary>
public class SfxRecordTypesTests
{
    private static void Same(SfxBox expected, SfxBox actual)
    {
        Assert.Equal(expected.X, actual.X, 9);
        Assert.Equal(expected.Y, actual.Y, 9);
        Assert.Equal(expected.W, actual.W, 9);
        Assert.Equal(expected.H, actual.H, 9);
    }

    [Fact]
    public void FromPixels_IsCarrotPixelsToBbox()
    {
        Same(new SfxBox(50, 200, 300, 300), SfxBox.FromPixels(10, 20, 70, 50, 200, 100));
    }

    [Fact]
    public void FromPixels_OutsideThePage_IsClampedLikeCarrot()
    {
        // x는 0으로, 폭은 남은 1000까지, 아래로 나간 높이는 1000 - y까지
        Same(new SfxBox(0, 950, 1000, 50), SfxBox.FromPixels(-5, 95, 300, 140, 200, 100));
        // 오른쪽 끝의 x는 999, 폭은 적어도 1
        Same(new SfxBox(999, 0, 1, 100), SfxBox.FromPixels(200, 0, 210, 10, 200, 100));
    }

    [Fact]
    public void FromPixels_ZeroSizeBox_IsAtLeastOne()
    {
        Same(new SfxBox(50, 200, 1, 1), SfxBox.FromPixels(10, 20, 10, 20, 200, 100));
    }

    [Fact]
    public void FromPixels_NotFinite_TakesTheMinimum()
    {
        Same(new SfxBox(0, 200, 1, 300), SfxBox.FromPixels(double.NaN, 20, 70, 50, 200, 100));
    }

    [Fact]
    public void FromPixels_ZeroPageSize_DividesByOne()
    {
        Same(new SfxBox(999, 999, 1, 1), SfxBox.FromPixels(1, 1, 2, 2, 0, 0));
    }

    [Fact]
    public void ToRect2d_KeepsTheNormalizedValues()
    {
        Assert.Equal(new Rect2d(1.5, 2, 3, 4.25), new SfxBox(1.5, 2, 3, 4.25).ToRect2d());
    }

    [Fact]
    public void ToPixels_RoundsEachEdge()
    {
        Assert.Equal(new Rect(60, 20, 30, 30), new SfxBox(500, 200, 250, 300).ToPixels(120, 100));
        // 가장자리 반올림은 0.5에서 위로 (x 0.5 → 1, 끝 2.5 → 3)
        Assert.Equal(new Rect(1, 0, 2, 10), new SfxBox(5, 0, 20, 1000).ToPixels(100, 10));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e300)]
    public void ToPixels_NotFiniteOrHuge_IsNull(double x)
    {
        Assert.Null(new SfxBox(x, 0, 100, 100).ToPixels(100, 100));
    }

    [Fact]
    public void ToPixels_EmptyAfterRounding_IsNull()
    {
        Assert.Null(new SfxBox(500, 200, 0.1, 300).ToPixels(120, 100));
    }
}
