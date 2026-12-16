using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>Carrot 방식의 대사·효과음 가르기 — 효과음 자리와 교차 ÷ 블록 넓이 ≥ 0.7인 ctd 블록은 대사에서 뺌 (사용자 결정 Q1·문턱)</summary>
public class SfxRegionSplitTests
{
    private static readonly Rect Block = new(0, 0, 100, 10);   // 넓이 1000

    [Fact]
    public void UnderSfx_ShareBoundary()
    {
        Assert.True(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(0, 0, 70, 10)]));    // 700 / 1000
        Assert.False(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(0, 0, 69, 10)]));   // 690 / 1000
    }

    [Fact]
    public void UnderSfx_BalloonHalfUnderABigBox_StaysDialogue()
    {
        // 큰 효과음 상자가 말풍선 위쪽 2/3쯤을 덮은 경우 — 대사로 번역함
        Assert.False(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(0, -20, 67.8, 40)]));
    }

    [Fact]
    public void UnderSfx_LetteringMostlyInside_IsKept()
    {
        // 효과음 상자 안의 손글씨 신음(위 여백만 조금 밖) — 원문으로 남김
        Assert.True(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(14.6, -20, 200, 40)]));
    }

    [Fact]
    public void UnderSfx_TwoRegionsAreNotSummed()
    {
        Assert.False(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(0, 0, 40, 10), new Rect2d(60, 0, 40, 10)]));   // 합치면 0.8이지만 하나씩은 0.4
    }

    [Fact]
    public void UnderSfx_AnyOneRegionIsEnough()
    {
        Assert.True(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(0, 0, 10, 10), new Rect2d(20, -5, 90, 30)]));
    }

    [Fact]
    public void UnderSfx_RegionOnlyTouching_IsFalse()
    {
        Assert.False(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(100, 0, 50, 10)]));
    }

    [Fact]
    public void UnderSfx_RegionDiagonallyAway_IsFalse()
    {
        // 두 축 모두 떨어진 자리 — 음수 교차 둘을 곱하면 양수가 됨
        Assert.False(EmbeddedTranslator.UnderSfx(Block, [new Rect2d(200, 50, 60, 60)]));
    }

    [Fact]
    public void UnderSfx_ZeroAreaBlock_IsFalse()
    {
        Assert.False(EmbeddedTranslator.UnderSfx(new Rect(5, 5, 0, 10), [new Rect2d(0, 0, 50, 50)]));
    }

    [Fact]
    public void UnderSfx_NoRegions_IsFalse()
    {
        Assert.False(EmbeddedTranslator.UnderSfx(Block, []));
    }

    [Fact]
    public void SfxRegionsPx_ScalesEachAxis()
    {
        var px = Assert.Single(EmbeddedTranslator.SfxRegionsPx([new Rect2d(100, 250, 500, 100)], 1200, 800));
        Assert.Equal(new Rect2d(120, 200, 600, 80), px);
    }
}
