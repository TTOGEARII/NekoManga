using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>제목·그림 속 글 Codex 번역에 보내는 두 그림 — Carrot 영역 번역의 조각(여백 없음·최소 8px·OpenAI 한도로만 줄임)과 원래 크기의 쪽</summary>
public class TextCodexImagesTests
{
    private static readonly Scalar Gray = new(120, 120, 120);

    // 쪽 400×320에서 (250,125,500,375)/1000 → 픽셀 (100,40,200,120) — 2의 거듭제곱 분수라 어림 없이 떨어짐
    private static readonly SfxBox Box = new(250, 125, 500, 375);

    private static Vec3b At(Mat m, int x, int y) => m.At<Vec3b>(y, x);

    [Fact]
    public void Build_CropHasNoMargin()
    {
        using var page = new Mat(320, 400, MatType.CV_8UC3, Gray);
        page.Rectangle(new Rect(100, 40, 10, 10), Scalar.Black, -1);    // 상자 왼쪽 위 모서리
        page.Rectangle(new Rect(290, 150, 10, 10), Scalar.White, -1);   // 상자 오른쪽 아래 모서리

        var set = TextCodexImages.Build(page, Box);

        Assert.Equal(new Rect(100, 40, 200, 120), set.Crop);
        Assert.Equal((200, 120), (set.SentW, set.SentH));
        using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
        Assert.Equal((200, 120, 3), (crop.Width, crop.Height, crop.Channels()));
        Assert.Equal(new Vec3b(0, 0, 0), At(crop, 0, 0));
        Assert.Equal(new Vec3b(255, 255, 255), At(crop, 199, 119));
        Assert.Equal(new Vec3b(120, 120, 120), At(crop, 100, 60));
    }

    [Fact]
    public void Build_TinyBox_IsAtLeast8px()
    {
        // (500,500,1,1)/1000 → 1px 남짓 → Carrot 영역 번역의 최소 8px (효과음 크롭은 2px)
        using var page = new Mat(320, 400, MatType.CV_8UC3, Gray);

        var set = TextCodexImages.Build(page, new SfxBox(500, 500, 1, 1));

        Assert.Equal(new Rect(200, 160, 8, 8), set.Crop);
        Assert.Equal((8, 8), (set.SentW, set.SentH));
        using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
        Assert.Equal((8, 8), (crop.Width, crop.Height));
    }

    [Fact]
    public void Build_PageIsNativeSize()
    {
        // 효과음 쪽 그림(1280×720 넓이 한도·표시)과 달리 줄이지도 표시하지도 않은 원래 쪽
        using var page = new Mat(2400, 1600, MatType.CV_8UC3, Gray);
        page.Rectangle(new Rect(100, 200, 300, 400), Scalar.Black, -1);
        page.Rectangle(new Rect(1200, 1800, 200, 100), new Scalar(10, 200, 30), -1);

        var set = TextCodexImages.Build(page, new SfxBox(0, 0, 500, 500));

        Assert.Equal((1600, 2400), (set.PageW, set.PageH));
        using var sent = Cv2.ImDecode(set.PagePng, ImreadModes.Unchanged);
        Assert.Equal((1600, 2400, 3), (sent.Width, sent.Height, sent.Channels()));
        using var diff = new Mat();
        Cv2.Absdiff(sent, page, diff);
        Assert.Equal(0, Cv2.CountNonZero(diff.Reshape(1)));
    }

    [Fact]
    public void Build_HugeCrop_ShrinksToPatchLimit()
    {
        // 조각 3300×3300 → 32px 조각 1만 개 한도로 3200×3200 (Carrot calculateOpenAIOriginalDetailSize를 Node로 돌린 값), 자리는 원래 크기 그대로
        using var page = new Mat(3300, 3300, MatType.CV_8UC3, Gray);

        var set = TextCodexImages.Build(page, new SfxBox(0, 0, 1000, 1000));

        Assert.Equal(new Rect(0, 0, 3300, 3300), set.Crop);
        Assert.Equal((3200, 3200), (set.SentW, set.SentH));
        using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
        Assert.Equal((3200, 3200), (crop.Width, crop.Height));
    }

    [Fact]
    public void Build_MaskWhitensCropAndPage()
    {
        // 조각 (100,40,200,120) 안의 검은 네모 (150,80,40,30)를 가림
        using var page = new Mat(320, 400, MatType.CV_8UC3, Gray);
        page.Rectangle(new Rect(150, 80, 40, 30), Scalar.Black, -1);
        using var mask = SfxMask.Rasterize(400, 320, [new SfxMaskStroke(SfxMask.Rectangle, [new(150, 80), new(190, 110)])]);
        using var before = page.Clone();

        var set = TextCodexImages.Build(page, Box, mask);

        using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
        using var full = Cv2.ImDecode(set.PagePng, ImreadModes.Unchanged);
        Assert.Equal(new Vec3b(255, 255, 255), At(full, 150, 80));
        Assert.Equal(new Vec3b(255, 255, 255), At(full, 189, 109));
        Assert.Equal(new Vec3b(255, 255, 255), At(crop, 50, 40));     // 쪽 (150,80)
        Assert.Equal(new Vec3b(255, 255, 255), At(crop, 89, 69));     // 쪽 (189,109)
        Assert.Equal(new Vec3b(120, 120, 120), At(full, 120, 60));    // 가리지 않은 자리는 그대로
        Assert.Equal(new Vec3b(120, 120, 120), At(crop, 20, 20));
        using var diff = new Mat();
        Cv2.Absdiff(page, before, diff);
        Assert.Equal(0, Cv2.CountNonZero(diff.Reshape(1)));            // 받은 원고 그림은 안 고침
    }

    [Fact]
    public void Build_WithMask_NothingUnderTheMaskReachesTheImages()
    {
        // 가린 자리의 그림만 다른 두 쪽 → 보내는 두 그림이 바이트까지 같음 (조각을 한 변 6000 한도로 줄여도 둘레에 섞여 나가지 않게)
        using var dark = new Mat(40, 7000, MatType.CV_8UC3, Gray);
        using var light = dark.Clone();
        dark.Rectangle(new Rect(3000, 10, 100, 20), Scalar.Black, -1);
        light.Rectangle(new Rect(3000, 10, 100, 20), Scalar.White, -1);
        using var mask = SfxMask.Rasterize(7000, 40, [new SfxMaskStroke(SfxMask.Rectangle, [new(3000, 10), new(3100, 30)])]);
        var box = new SfxBox(0, 0, 1000, 1000);

        var a = TextCodexImages.Build(dark, box, mask);
        var b = TextCodexImages.Build(light, box, mask);

        Assert.Equal((6000, 34), (a.SentW, a.SentH));
        Assert.Equal(a.CropPng, b.CropPng);
        Assert.Equal(a.PagePng, b.PagePng);
    }

    [Fact]
    public void Build_MaskOfAnotherSize_Throws()
    {
        using var page = new Mat(320, 400, MatType.CV_8UC3, Gray);
        using var mask = new Mat(160, 400, MatType.CV_8UC1, Scalar.All(0));

        Assert.Throws<InvalidOperationException>(() => TextCodexImages.Build(page, Box, mask));
    }

    [Fact]
    public void Build_GrayAndAlphaPagesBecomeColorPng()
    {
        using var gray = new Mat(320, 400, MatType.CV_8UC1, Scalar.All(200));
        using var bgra = new Mat(320, 400, MatType.CV_8UC4, new Scalar(10, 20, 30, 0));
        foreach (var page in new[] { gray, bgra })
        {
            var set = TextCodexImages.Build(page, Box);
            using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
            using var full = Cv2.ImDecode(set.PagePng, ImreadModes.Unchanged);
            Assert.Equal((3, 3), (crop.Channels(), full.Channels()));
        }
    }

    [Fact]
    public void Build_EmptyPage_Throws()
    {
        using var empty = new Mat();

        var ex = Assert.Throws<InvalidOperationException>(() => TextCodexImages.Build(empty, Box));
        Assert.Contains("원본 그림", ex.Message);
    }
}
