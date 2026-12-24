using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>글자 감지 마스크에서 상자 없는 글자 덩어리 찾기 (TitleInk.Blobs) — 제목 묶음에 붙일 놓친 글자</summary>
public class TitleInkTests
{
    /// <summary>1000×1500 쪽의 빈 마스크에 먹(255)을 칠함</summary>
    private static Mat Mask(params Rect[] ink)
    {
        var m = new Mat(1500, 1000, MatType.CV_8UC1, Scalar.All(0));
        foreach (var r in ink) Cv2.Rectangle(m, r, Scalar.All(255), -1);
        return m;
    }

    [Fact]
    public void Blobs_InkOutsideBlocks_IsFound()
    {
        using var mask = Mask(new Rect(500, 300, 100, 100));

        Assert.Equal([new Rect(500, 300, 100, 100)], TitleInk.Blobs(mask, [new Rect(100, 100, 200, 200)]));
    }

    [Fact]
    public void Blobs_InkInsideABlock_IsNot()
    {
        // 블록 상자가 덮은 먹은 그 블록의 글자
        using var mask = Mask(new Rect(500, 300, 100, 100));

        Assert.Empty(TitleInk.Blobs(mask, [new Rect(490, 290, 120, 120)]));
    }

    [Theory]
    [InlineData(29, false)]
    [InlineData(30, true)]
    public void Blobs_NeedsInkOfThreePercentSquared(int side, bool found)
    {
        // 먹이 (짧은 변 3%)² = 900px 아래면 부스러기
        using var mask = Mask(new Rect(500, 300, side, 30));

        Assert.Equal(found, TitleInk.Blobs(mask, []).Count == 1);
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(40, 2)]
    public void Blobs_StrokesCloseTogether_AreOneBlob(int gap, int blobs)
    {
        // 가까운 획은 한 글자로 이어 봄 (틈 16px까지 — 짧은 변 0.8%의 두 배)
        using var mask = Mask(new Rect(300, 300, 40, 100), new Rect(340 + gap, 300, 40, 100));

        var got = TitleInk.Blobs(mask, []);

        Assert.Equal(blobs, got.Count);
        if (blobs == 1) Assert.Equal(new Rect(300, 300, 80 + gap, 100), got[0]);
    }

    [Fact]
    public void Blobs_CountsInkNotTheBridgedGap()
    {
        // 가는 획 둘을 이은 자리(틈)는 먹이 아님 — 이은 넓이는 바닥을 넘어도 먹이 모자라면 부스러기
        using var mask = Mask(new Rect(300, 300, 10, 30), new Rect(326, 300, 10, 30));

        Assert.Empty(TitleInk.Blobs(mask, []));
    }

    [Fact]
    public void Blobs_InkStickingOutOfABlock_OnlyTheOutsidePart()
    {
        // 블록 상자(둘레 4px 포함) 밖으로 나온 먹만 덩어리
        using var mask = Mask(new Rect(300, 300, 200, 60));

        Assert.Equal([new Rect(404, 300, 96, 60)], TitleInk.Blobs(mask, [new Rect(250, 250, 150, 200)]));
    }

    [Fact]
    public void Blobs_FaintMask_IsNotInk()
    {
        // 옅은 값(128 아래)은 먹이 아님
        using var mask = new Mat(1500, 1000, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(500, 300, 100, 100), Scalar.All(100), -1);

        Assert.Empty(TitleInk.Blobs(mask, []));
    }

    [Fact]
    public void Blobs_InkByThePageEdge_BoxHugsTheInk()
    {
        // 쪽 끝 가까운 먹은 이을 때 쪽 끝까지 붙음 — 상자는 이은 자리가 아니라 먹에 바짝
        using var mask = Mask(new Rect(3, 300, 100, 100));

        Assert.Equal([new Rect(3, 300, 100, 100)], TitleInk.Blobs(mask, []));
    }

    [Fact]
    public void Blobs_SmallPage_StillBridgesSixPixels()
    {
        // 작은 쪽도 이을 틈의 바닥(6px)은 지킴 — 짧은 변 500px 쪽의 틈 10px 획 둘은 한 덩어리
        using var mask = new Mat(600, 500, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(100, 100, 20, 30), Scalar.All(255), -1);
        Cv2.Rectangle(mask, new Rect(130, 100, 20, 30), Scalar.All(255), -1);

        Assert.Equal([new Rect(100, 100, 50, 30)], TitleInk.Blobs(mask, []));
    }

    [Fact]
    public void Blobs_AreInTopToBottomOrder()
    {
        using var mask = Mask(new Rect(700, 900, 60, 60), new Rect(100, 200, 60, 60), new Rect(600, 200, 60, 60));

        Assert.Equal([new Rect(100, 200, 60, 60), new Rect(600, 200, 60, 60), new Rect(700, 900, 60, 60)], TitleInk.Blobs(mask, []));
    }
}
