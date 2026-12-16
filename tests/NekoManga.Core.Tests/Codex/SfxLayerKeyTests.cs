using NekoManga.Core.Codex;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>받은 효과음 그림의 단색 바탕 걷기 — Carrot removeLetteringMatte·assertTransparentLettering과 같은 규칙</summary>
public class SfxLayerKeyTests
{
    private static readonly Scalar Green = new(0, 255, 0);

    /// <summary>초록 바탕에 검은 네모 하나 (BGR)</summary>
    private static Mat GreenWithInk()
    {
        var m = new Mat(40, 60, MatType.CV_8UC3, Green);
        Cv2.Rectangle(m, new Rect(20, 10, 20, 20), new Scalar(17, 17, 17), -1);
        return m;
    }

    [Fact]
    public void Key_RemovesTheMatteAndKeepsTheInk()
    {
        using var src = GreenWithInk();
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(MatType.CV_8UC4, keyed.Type());
        Assert.Equal(new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(0, 0));
        Assert.Equal(new Vec4b(17, 17, 17, 255), keyed.At<Vec4b>(20, 30));
    }

    [Fact]
    public void Key_BlendedEdge_BecomesHalfTransparentInkColour()
    {
        using var src = GreenWithInk();
        src.Set(5, 5, new Vec3b(8, 136, 8));   // 검정(17)과 초록이 반씩 섞인 가장자리
        using var keyed = SfxLayerKey.Key(src, 1);

        var px = keyed.At<Vec4b>(5, 5);
        Assert.InRange(px.Item3, 120, 135);
        Assert.InRange(px.Item1, 0, 40);   // 초록 기운이 빠짐
    }

    [Fact]
    public void Key_NearlyMattePixels_AreFullyCleared()
    {
        using var src = GreenWithInk();
        src.Set(5, 5, new Vec3b(20, 255, 20));   // 남는 알파가 0.12에 못 미침
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(5, 5));
    }

    [Fact]
    public void Key_UsesTheStrongestCornerAsTheMatte()
    {
        using var src = GreenWithInk();
        src.Set(0, 0, new Vec3b(17, 17, 17));   // 귀퉁이 하나를 글자가 덮음
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(255, keyed.At<Vec4b>(0, 0).Item3);
        Assert.Equal(0, keyed.At<Vec4b>(39, 59).Item3);
    }

    [Fact]
    public void Key_NoMatteBackground_Throws()
    {
        using var white = new Mat(40, 60, MatType.CV_8UC3, Scalar.All(255));
        Cv2.Rectangle(white, new Rect(20, 10, 20, 20), new Scalar(17, 17, 17), -1);

        Assert.Throws<SfxDrawException>(() => SfxLayerKey.Key(white, 1));
    }

    [Fact]
    public void Key_OnlyMatte_Throws()
    {
        using var empty = new Mat(40, 60, MatType.CV_8UC3, Green);

        Assert.Throws<SfxDrawException>(() => SfxLayerKey.Key(empty, 1));
    }

    [Fact]
    public void Key_AlreadyTransparent_IsKeptAsIs()
    {
        using var src = new Mat(40, 60, MatType.CV_8UC4, new Scalar(0, 0, 0, 0));
        Cv2.Rectangle(src, new Rect(20, 10, 20, 20), new Scalar(17, 17, 17, 255), -1);
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(0, 0));
        Assert.Equal(new Vec4b(17, 17, 17, 255), keyed.At<Vec4b>(20, 30));
    }

    [Fact]
    public void Key_OtherMatteChannel_Works()
    {
        using var src = new Mat(40, 60, MatType.CV_8UC3, new Scalar(255, 0, 0));   // 파란 바탕 (BGR)
        Cv2.Rectangle(src, new Rect(20, 10, 20, 20), new Scalar(0, 255, 0), -1);   // 초록 글자
        using var keyed = SfxLayerKey.Key(src, 2);

        Assert.Equal(0, keyed.At<Vec4b>(0, 0).Item3);
        Assert.Equal(new Vec4b(0, 255, 0, 255), keyed.At<Vec4b>(20, 30));
    }

    [Fact]
    public void Encode_RoundTripsThroughPng()
    {
        using var src = GreenWithInk();
        using var keyed = SfxLayerKey.Key(src, 1);
        var png = SfxLayerKey.Encode(keyed);
        using var back = Cv2.ImDecode(png, ImreadModes.Unchanged);

        Assert.Equal(MatType.CV_8UC4, back.Type());
        Assert.Equal(new Vec4b(17, 17, 17, 255), back.At<Vec4b>(20, 30));
        Assert.Throws<SfxDrawException>(() => SfxLayerKey.Encode(keyed, maxBytes: 10));
    }
}
