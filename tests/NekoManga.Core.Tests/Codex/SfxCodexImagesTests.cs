using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>효과음 Codex 번역에 보내는 두 그림 — Carrot soundEffectTranslationImages·calculateOpenAIOriginalDetailSize와 같은 크기·표시</summary>
public class SfxCodexImagesTests
{
    [Theory]
    [InlineData(1200, 1800, 784, 1176)]
    [InlineData(800, 12000, 107, 1600)]
    [InlineData(600, 700, 600, 700)]
    public void ContextSize_MatchesCarrot(int w, int h, int ew, int eh) => Assert.Equal((ew, eh), SfxCodexImages.ContextSize(w, h));

    [Theory]
    [InlineData(100, 200, 384, 768)]
    [InlineData(25, 150, 171, 1024)]
    [InlineData(800, 900, 800, 900)]
    [InlineData(10, 10, 120, 120)]
    public void CropSize_MatchesCarrot(int w, int h, int ew, int eh) => Assert.Equal((ew, eh), SfxCodexImages.CropSize(w, h));

    // 기준값은 Carrot simple-page-image-utils.cjs의 calculateOpenAIOriginalDetailSize를 Node로 돌린 값
    [Theory]
    [InlineData(1024, 1024, 1024, 1024)]
    [InlineData(3300, 3300, 3200, 3200)]
    [InlineData(3200, 3200, 3200, 3200)]
    [InlineData(4000, 6000, 2591, 3887)]
    [InlineData(7000, 100, 6000, 85)]
    [InlineData(100, 7000, 85, 6000)]
    [InlineData(6001, 10, 6000, 9)]
    public void VisionSize_MatchesCarrot(int w, int h, int ew, int eh) => Assert.Equal((ew, eh), SfxCodexImages.VisionSize(w, h));

    [Theory]
    [InlineData(0, 0, 1000, 1000, 200, 100, 0, 0, 200, 100)]
    [InlineData(500, 500, 0.1, 0.1, 200, 100, 100, 50, 2, 2)]
    [InlineData(999, 999, 1, 1, 100, 100, 99, 99, 1, 1)]
    [InlineData(-5, 10, 2000, 50, 300, 200, 0, 2, 300, 10)]
    [InlineData(333.3, 0, 333.4, 1000, 1131, 1600, 376, 0, 378, 1600)]
    [InlineData(double.NaN, double.NaN, double.NaN, double.NaN, 100, 100, 0, 0, 2, 2)]
    [InlineData(100, 100, 0.5, 0.5, 4000, 4000, 400, 400, 4, 4)]
    public void ToPixels_MatchesCarrot(double x, double y, double w, double h, int pw, int ph, int ex, int ey, int ew, int eh) =>
        Assert.Equal(new Rect(ex, ey, ew, eh), SfxCodexImages.ToPixels(new SfxBox(x, y, w, h), pw, ph));

    [Theory]
    [InlineData(100, 50, 2, 2, 200, 100, 88, 38, 26, 26)]
    [InlineData(0, 0, 200, 100, 200, 100, 0, 0, 200, 100)]
    [InlineData(300, 300, 125, 125, 1000, 1000, 285, 285, 155, 155)]
    public void Expand_MatchesCarrot(int x, int y, int w, int h, int pw, int ph, int ex, int ey, int ew, int eh) =>
        Assert.Equal(new Rect(ex, ey, ew, eh), SfxCodexImages.Expand(new Rect(x, y, w, h), pw, ph));

    private static Vec3b At(Mat m, int x, int y) => m.At<Vec3b>(y, x);

    [Fact]
    public void Highlight_TintsInsideAndOutlinesOutward()
    {
        using var m = new Mat(100, 100, MatType.CV_8UC3, Scalar.White);
        SfxCodexImages.Highlight(m, new Rect(20, 20, 60, 60));
        Assert.Equal(new Vec3b(143, 45, 255), At(m, 20, 20));
        Assert.Equal(new Vec3b(255, 250, 219), At(m, 50, 50));
        Assert.Equal(new Vec3b(255, 255, 255), At(m, 5, 5));
        // 두께 4 (짧은 변 × 0.006이 작아 최소값) — 안쪽 첫 줄은 물들인 채, 바깥으로 네 줄
        Assert.Equal(new Vec3b(255, 250, 219), At(m, 50, 21));
        Assert.Equal(new Vec3b(143, 45, 255), At(m, 50, 17));
        Assert.Equal(new Vec3b(255, 255, 255), At(m, 50, 16));
        Assert.Equal(new Vec3b(143, 45, 255), At(m, 82, 50));
        Assert.Equal(new Vec3b(255, 255, 255), At(m, 83, 50));
    }

    [Fact]
    public void Highlight_ThickensWithTheShortSide_AndClampsAtTheEdge()
    {
        using var m = new Mat(1000, 2000, MatType.CV_8UC3, Scalar.White);
        SfxCodexImages.Highlight(m, new Rect(0, 500, 100, 100));
        // 1000 × 0.006 = 6줄, 아래로만 (위·왼쪽은 그림 밖이라 첫 줄에 겹침)
        Assert.Equal(new Vec3b(143, 45, 255), At(m, 50, 604));
        Assert.Equal(new Vec3b(255, 255, 255), At(m, 50, 605));
        Assert.Equal(new Vec3b(143, 45, 255), At(m, 0, 550));
    }

    [Fact]
    public void Build_MakesMarkedPageAndEnlargedCrop()
    {
        using var page = new Mat(100, 200, MatType.CV_8UC3, Scalar.White);
        page.Rectangle(new Rect(90, 45, 20, 10), Scalar.Black, -1);
        var set = SfxCodexImages.Build(page, new SfxBox(400, 400, 200, 200));

        // 상자 (80,40,40,20) → 여백 12 → (68,28,64,44) → 짧은 변 384로 키움 (559×384), OpenAI 한도 안이라 그대로
        Assert.Equal((559, 384, 559, 384), (set.CropW, set.CropH, set.CropSrcW, set.CropSrcH));
        Assert.Equal((200, 100), (set.PageW, set.PageH));
        using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
        using var marked = Cv2.ImDecode(set.PagePng, ImreadModes.Unchanged);
        Assert.Equal((559, 384, 3), (crop.Width, crop.Height, crop.Channels()));
        Assert.Equal((200, 100, 3), (marked.Width, marked.Height, marked.Channels()));
        Assert.Equal(new Vec3b(143, 45, 255), At(marked, 80, 50));
        Assert.Equal(new Vec3b(255, 250, 219), At(marked, 85, 50));
        Assert.Equal(new Vec3b(36, 31, 0), At(marked, 100, 50));   // 상자 안의 검은 네모도 물듦
        Assert.Equal(new Vec3b(255, 255, 255), At(marked, 60, 50));
        // 크롭 한가운데는 검은 네모 (표시 없는 원고 그대로)
        Assert.True(At(crop, 279, 192).Item0 < 30);
        Assert.StartsWith("data:image/png;base64,", set.CropDataUrl);
        Assert.Equal(set.PagePng, Convert.FromBase64String(set.PageDataUrl["data:image/png;base64,".Length..]));
    }

    [Fact]
    public void Build_WithMask_WhitensWhatCameFromTheMaskedArea_InBothImages()
    {
        // 회색 쪽 200×100, 상자 (80,40,40,20) 안의 검은 네모 (90,45,20,10)를 가림
        using var page = new Mat(100, 200, MatType.CV_8UC3, new Scalar(120, 120, 120));
        page.Rectangle(new Rect(90, 45, 20, 10), Scalar.Black, -1);
        using var mask = SfxMask.Rasterize(200, 100, [new SfxMaskStroke(SfxMask.Rectangle, [new(90, 45), new(110, 55)])]);
        var before = page.Clone();

        var plain = SfxCodexImages.Build(page, new SfxBox(400, 400, 200, 200));
        var masked = SfxCodexImages.Build(page, new SfxBox(400, 400, 200, 200), mask);

        using var crop = Cv2.ImDecode(masked.CropPng, ImreadModes.Unchanged);
        using var marked = Cv2.ImDecode(masked.PagePng, ImreadModes.Unchanged);
        using var plainCrop = Cv2.ImDecode(plain.CropPng, ImreadModes.Unchanged);
        Assert.Equal((plain.CropW, plain.CropH, plain.PageW, plain.PageH), (masked.CropW, masked.CropH, masked.PageW, masked.PageH));
        Assert.Equal(new Vec3b(255, 255, 255), At(marked, 100, 50));   // 쪽 그림: 가린 자리는 표시 색도 아닌 흰색
        Assert.Equal(new Vec3b(255, 255, 255), At(marked, 86, 50));    // 사방 4px까지
        Assert.NotEqual(new Vec3b(255, 255, 255), At(marked, 84, 50)); // 그 밖은 표시한 그대로
        Assert.Equal(new Vec3b(255, 255, 255), At(crop, 279, 192));    // 크롭 한가운데(검은 네모)가 흰색
        Assert.Equal(At(plainCrop, 20, 20), At(crop, 20, 20));         // 가리지 않은 자리는 같음
        Assert.NotEqual(new Vec3b(255, 255, 255), At(crop, 20, 20));
        using var diff = new Mat();
        Cv2.Absdiff(page, before, diff);
        Assert.Equal(0, Cv2.CountNonZero(diff.Reshape(1)));            // 받은 원고 그림은 안 고침
        before.Dispose();
    }

    [Fact]
    public void Build_WithMask_NothingUnderTheMaskReachesTheImages()
    {
        // 가린 자리의 그림이 달라도 보내는 두 그림은 바이트까지 같음 (늘릴 때 둘레 픽셀에 섞여 나가지 않게)
        using var dark = new Mat(100, 200, MatType.CV_8UC3, new Scalar(120, 120, 120));
        using var light = dark.Clone();
        dark.Rectangle(new Rect(90, 45, 20, 10), Scalar.Black, -1);
        light.Rectangle(new Rect(90, 45, 20, 10), Scalar.White, -1);
        using var mask = SfxMask.Rasterize(200, 100, [new SfxMaskStroke(SfxMask.Rectangle, [new(90, 45), new(110, 55)])]);
        var box = new SfxBox(400, 400, 200, 200);

        var a = SfxCodexImages.Build(dark, box, mask);
        var b = SfxCodexImages.Build(light, box, mask);

        Assert.Equal(a.CropPng, b.CropPng);
        Assert.Equal(a.PagePng, b.PagePng);
    }

    [Fact]
    public void Build_MaskOfAnotherSize_Throws()
    {
        using var page = new Mat(100, 200, MatType.CV_8UC3, Scalar.White);
        using var mask = new Mat(50, 200, MatType.CV_8UC1, Scalar.All(0));

        Assert.Throws<InvalidOperationException>(() => SfxCodexImages.Build(page, new SfxBox(400, 400, 200, 200), mask));
    }

    [Fact]
    public void Build_ShrinksPageAndOversizedCrop()
    {
        using var page = new Mat(3300, 3300, MatType.CV_8UC3, Scalar.Gray);
        var set = SfxCodexImages.Build(page, new SfxBox(0, 0, 1000, 1000));
        Assert.Equal((3200, 3200, 3300, 3300), (set.CropW, set.CropH, set.CropSrcW, set.CropSrcH));
        Assert.Equal((960, 960), (set.PageW, set.PageH));
        using var crop = Cv2.ImDecode(set.CropPng, ImreadModes.Unchanged);
        Assert.Equal((3200, 3200), (crop.Width, crop.Height));
    }

    [Fact]
    public void Build_MarksTheTargetOnTheShrunkPage()
    {
        using var page = new Mat(3300, 3300, MatType.CV_8UC3, Scalar.Gray);
        var set = SfxCodexImages.Build(page, new SfxBox(0, 0, 500, 500));
        using var marked = Cv2.ImDecode(set.PagePng, ImreadModes.Unchanged);
        // 960px 쪽에서 대상은 (0,0)~(479,479) — 그 안만 물듦
        Assert.Equal(new Vec3b(146, 141, 110), At(marked, 240, 240));
        Assert.Equal(new Vec3b(128, 128, 128), At(marked, 700, 700));
    }

    [Fact]
    public void Build_GrayAndAlphaPagesBecomeColorPng()
    {
        using var gray = new Mat(100, 200, MatType.CV_8UC1, Scalar.All(200));
        using var bgra = new Mat(100, 200, MatType.CV_8UC4, new Scalar(10, 20, 30, 0));
        foreach (var page in new[] { gray, bgra })
        {
            var set = SfxCodexImages.Build(page, new SfxBox(400, 400, 200, 200));
            using var marked = Cv2.ImDecode(set.PagePng, ImreadModes.Unchanged);
            Assert.Equal(3, marked.Channels());
        }
    }

    [Fact]
    public void Build_EmptyPage_Throws()
    {
        using var empty = new Mat();
        var ex = Assert.Throws<InvalidOperationException>(() => SfxCodexImages.Build(empty, new SfxBox(0, 0, 10, 10)));
        Assert.Contains("원본 그림", ex.Message);
    }
}
