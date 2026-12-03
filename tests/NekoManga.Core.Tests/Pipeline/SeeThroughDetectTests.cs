using NekoManga.Core.Decensor;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;
using static NekoManga.Core.Tests.SeeThroughTests;

namespace NekoManga.Core.Tests;

/// <summary>감지에 비치는 덧칠을 더하는 길(PipelineRunner.DetectCensorMask → AddSeeThrough) — 재생성 모드에서만, 종류 지도에 따로 적고, 앞서 잰 세기는 원고 폴더마다.
/// 감지기는 시험용으로 갈아 끼우고(DetectorOverride) 씨앗 상자도 준다(VeilSeedsOverride — 부위 감지 모델 대신).</summary>
public class SeeThroughDetectTests
{
    private const int W = 1000, H = 1400;
    private static readonly Rect Seed = new(380, 600, 240, 200);
    private static readonly Point Center = new(500, 700);
    private static readonly Size Radii = new(120, 76);

    private static PipelineRunner Runner(TempDir t, string mode = "ComfyRegen", bool on = true, Func<Mat, IReadOnlyList<Rect>?, Mat?>? detector = null)
    {
        var s = EnginelessSettings(t);
        s.DecensorMode = mode; s.RegenSeeThrough = on;
        return new PipelineRunner(s) { DetectorOverride = detector ?? ((_, _) => null), VeilSeedsOverride = _ => [Seed] };
    }

    private static (Mat Img, Mat Shape) VeiledPage(double k = 0.52)
    {
        using var page = Page();
        var shape = EllipseMask(W, H, Center, Radii, 15);
        return (Veiled(page, shape, k), shape);
    }

    [Fact]
    public void DetectCensorMask_RegenMode_AddsTheVeil_MarksItsKind_AndSaysSoInTheSummary()
    {
        using var t = new TempDir();
        using var runner = Runner(t);
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
            using var kindsOwner = kinds;
            Assert.NotNull(mask);
            Assert.True(IoU(mask!, shape) >= 0.85, $"IoU {IoU(mask, shape):F3}");
            Assert.Contains("비치는 검열 1", summary);
            Assert.NotNull(kinds);
            Assert.Equal(CensorKind.SeeThrough, kinds!.At<byte>(Center.Y - 40, Center.X - 60));
            Assert.Equal(CensorKind.None, kinds.At<byte>(100, 100));
        }
    }

    [Theory]
    [InlineData("Basic", true)]
    [InlineData("ComfyCustom", true)]
    [InlineData("ComfyRegen", false)]
    public void DetectCensorMask_OtherModes_OrSettingOff_LeaveTheDetectionAlone(string mode, bool on)
    {
        using var t = new TempDir();
        var bar = new Rect(100, 100, 160, 30);
        using var runner = Runner(t, mode, on, (_, _) => RectMask(W, H, bar));
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            using var expected = RectMask(W, H, bar);
            using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
            Assert.NotNull(mask);
            using var diff = new Mat(); Cv2.BitwiseXor(mask!, expected, diff);
            Assert.Equal(0, Cv2.CountNonZero(diff));
            Assert.DoesNotContain("비치는", summary);
            Assert.Null(kinds);
        }
    }

    [Fact]
    public void DetectCensorMask_LoosePieceOverAVeil_IsReplacedByTheVeil()
    {
        // 감지기는 덧칠을 실제보다 넓게 잡는다 — 그 헐렁한 조각 대신 덧칠 자리만 남김
        using var t = new TempDir();
        using var runner = Runner(t, detector: (_, _) => EllipseMask(W, H, Center, new Size(160, 110), 15));
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            using var mask = runner.DetectCensorMask(img, null, out _, out var kinds);
            using var kindsOwner = kinds;
            int veil = Cv2.CountNonZero(shape), got = Cv2.CountNonZero(mask!);
            Assert.InRange(got, veil * 0.92, veil * 1.08);
            Assert.Equal(CensorKind.None, kinds!.At<byte>(Center.Y, Center.X + 150));   // 헐렁한 조각의 가장자리였던 곳
        }
    }

    [Fact]
    public void DetectCensorMask_SolidBarNextToAVeil_KeepsTheBarAsABar()
    {
        using var t = new TempDir();
        var bar = new Rect(640, 690, 150, 26);
        using var runner = Runner(t, detector: (_, _) => RectMask(W, H, new Rect(bar.X - 8, bar.Y - 8, bar.Width + 16, bar.Height + 16)));
        using var page = Page();
        page.Rectangle(bar, Scalar.Black, -1);
        using var shape = EllipseMask(W, H, Center, Radii, 15);
        using var img = Veiled(page, shape, 0.52);
        using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
        using var kindsOwner = kinds;
        Assert.Equal(255, mask!.At<byte>(bar.Y + 13, bar.X + 100));
        Assert.Equal(CensorKind.Bar, kinds!.At<byte>(bar.Y + 13, bar.X + 100));
        Assert.Equal(CensorKind.SeeThrough, kinds.At<byte>(Center.Y - 40, Center.X - 60));
        Assert.Contains("비치는 검열 1", summary);
    }

    [Fact]
    public void DetectCensorMask_SolidBarInsideTheVeil_KeepsItsKind()
    {
        // 덧칠 위에 불투명한 검은 막대가 겹친 자리: 걷어도 검정이라 지우고 그려야 함 — 감지기가 잡은 막대는 덧칠로 바꾸지 않음
        using var t = new TempDir();
        var bar = new Rect(470, 730, 70, 22);
        using var runner = Runner(t, detector: (_, _) => RectMask(W, H, new Rect(bar.X - 4, bar.Y - 4, bar.Width + 8, bar.Height + 8)));
        using var page = Page();
        using var shape = EllipseMask(W, H, Center, Radii, 15);
        using var img = Veiled(page, shape, 0.52);
        img.Rectangle(bar, Scalar.Black, -1);
        using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
        using var kindsOwner = kinds;
        Assert.Contains("비치는 검열 1", summary);
        Assert.Equal(CensorKind.Bar, kinds!.At<byte>(bar.Y + 11, bar.X + 35));
        Assert.Equal(CensorKind.SeeThrough, kinds.At<byte>(Center.Y - 40, Center.X - 60));
        Assert.Equal(255, mask!.At<byte>(bar.Y + 11, bar.X + 35));
    }

    [Fact]
    public void VeilTop_IsPerFolder_AndCountsFromThreePages()
    {
        using var t = new TempDir();
        using var runner = Runner(t);
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            Assert.Null(runner.VeilTopFor("A"));
            for (int i = 0; i < 2; i++) runner.DetectCensorMask(img, null, out _, out var k, veilGroup: "A")?.Dispose();
            Assert.Null(runner.VeilTopFor("A"));          // 두 쪽으로는 아직 — 첫 쪽이 오검출이어도 뒤 쪽을 막지 않게
            using var m3 = runner.DetectCensorMask(img, null, out _, out var k3, veilGroup: "A");
            k3?.Dispose();
            Assert.InRange(runner.VeilTopFor("A") ?? 0, 124, 136);
            Assert.Null(runner.VeilTopFor("B"));          // 다른 폴더(다른 작품)는 따로
        }
        // 흰 살이 가는 테뿐인 덧칠은 앞서 잰 세기가 있는 폴더에서만 잡힘
        using var plain = new Mat(H, W, MatType.CV_8UC3, Scalar.White);
        Cv2.Ellipse(plain, Center, new Size(96, 58), 0, 0, 360, new Scalar(200, 200, 200), -1, LineTypes.AntiAlias);
        using var thin = EllipseMask(W, H, Center, new Size(100, 62));
        using var fringe = Veiled(plain, thin, 0.52);
        using var inA = runner.DetectCensorMask(fringe, null, out _, out var ka, veilGroup: "A");
        using var inB = runner.DetectCensorMask(fringe, null, out _, out var kb, veilGroup: "B");
        ka?.Dispose(); kb?.Dispose();
        Assert.NotNull(inA);
        Assert.Null(inB);
    }

    [Fact]
    public void WithoutSeeThrough_TakesTheVeilOutOfATrainingMask()
    {
        // 학습 재료의 마스크에는 덧칠 자리를 안 넣음 — 전용 AI가 배우는 종류(흰·검은 막대·모자이크)가 아님
        using var mask = RectMask(W, H, new Rect(100, 100, 200, 50));
        mask.Rectangle(new Rect(400, 400, 100, 100), Scalar.White, -1);
        using var kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        kinds.Rectangle(new Rect(100, 100, 200, 50), new Scalar(CensorKind.Bar), -1);
        kinds.Rectangle(new Rect(400, 400, 100, 100), new Scalar(CensorKind.SeeThrough), -1);
        using var cleaned = PipelineRunner.WithoutSeeThrough(mask, kinds);
        Assert.Equal(200 * 50, Cv2.CountNonZero(cleaned));
        Assert.Equal(0, cleaned.At<byte>(450, 450));
        using var same = PipelineRunner.WithoutSeeThrough(mask, null);
        Assert.Equal(Cv2.CountNonZero(mask), Cv2.CountNonZero(same));
    }

    // ── 검토 뒤 (2026-12-03) ──

    [Fact]
    public void DetectCensorMask_ThinSolidBarAcrossTheVeilEdge_GrownByTheDetector_StaysABar()
    {
        // 감지기는 조각을 여유만큼 불려 줌 — 가는 막대는 불린 조각에서 검정 몫이 30% 아래로 떨어짐. 불리기 전 넓이로 재야 막대가 조각째 빠지지 않음
        using var t = new TempDir();
        var bar = new Rect(560, 694, 100, 6);      // 덧칠 오른쪽 가장자리를 가로지르는 두께 6px 막대
        var s = EnginelessSettings(t);
        s.DecensorMode = "ComfyRegen"; s.RegenSeeThrough = true; s.DecensorMaskGrow = 8;
        using var runner = new PipelineRunner(s)
        {
            DetectorOverride = (_, _) => RectMask(W, H, new Rect(bar.X - 9, bar.Y - 9, bar.Width + 18, bar.Height + 18)),
            VeilSeedsOverride = _ => [Seed],
        };
        using var page = Page();
        using var shape = EllipseMask(W, H, Center, Radii, 15);
        using var img = Veiled(page, shape, 0.52);
        img.Rectangle(bar, Scalar.Black, -1);
        using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
        using var kindsOwner = kinds;
        Assert.Contains("비치는 검열 1", summary);
        var outside = new Point(bar.X + 85, bar.Y + 3);   // 막대의 덧칠 밖 부분
        Assert.Equal(255, mask!.At<byte>(outside.Y, outside.X));
        Assert.Equal(CensorKind.Bar, kinds!.At<byte>(outside.Y, outside.X));
        Assert.Equal(CensorKind.Bar, kinds.At<byte>(bar.Y + 3, bar.X + 20));   // 덧칠 안 부분도 막대로 남음 (걷어도 검정)
    }

    [Fact]
    public void AddSeeThrough_LoosePieceOfAnotherKindByTheVeil_IsKept()
    {
        // 덧칠이 갈음하는 것은 감지기가 '막대'로 잡은 헐렁한 조각뿐 — 곁의 모자이크·보완 조각은 그대로
        using var t = new TempDir(); using var runner = Runner(t);
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            var mosaic = new Rect(590, 660, 40, 60);   // 덧칠 오른쪽 끝에 걸친 모자이크 조각
            var mask = RectMask(W, H, mosaic);
            Mat? kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
            kinds.Rectangle(mosaic, new Scalar(CensorKind.Mosaic), -1);
            string summary = "";
            var result = runner.AddSeeThrough(img, mask, ref kinds, ref summary, null, null);
            using (result) using (kinds)
            {
                Assert.Contains("비치는 검열 1", summary);
                var at = new Point(mosaic.X + 36, mosaic.Y + 4);   // 덧칠 밖의 모자이크 자리
                Assert.Equal(255, result!.At<byte>(at.Y, at.X));
                Assert.Equal(CensorKind.Mosaic, kinds!.At<byte>(at.Y, at.X));
            }
        }
    }

    [Theory]
    [InlineData("WhiteBar", false)]
    [InlineData("Mosaic", false)]
    [InlineData("Color", false)]
    [InlineData("BlackBar", true)]
    [InlineData("Auto", true)]
    public void DetectCensorMask_LooksForVeils_OnlyWhenBlackBarsAreTheTarget(string target, bool looks)
    {
        // 비치는 검열은 검은 반투명 막대 — '흰색 막대만'·'모자이크만'을 고른 원고에서는 안 찾음
        using var t = new TempDir();
        var s = EnginelessSettings(t);
        s.DecensorMode = "ComfyRegen"; s.RegenSeeThrough = true; s.DecensorTarget = target;
        using var runner = new PipelineRunner(s) { DetectorOverride = (_, _) => null, VeilSeedsOverride = _ => [Seed] };
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
            using var kindsOwner = kinds;
            Assert.Equal(looks, mask != null);
            Assert.Equal(looks, summary.Contains("비치는"));
        }
    }

    [Fact]
    public void DetectCensorMask_VeilSearchThrows_KeepsTheDetectionAndGoesOn()
    {
        // 덧칠 찾기(부위 감지·그림 분석)가 실패해도 그 장의 감지는 전처럼 끝나야 함
        using var t = new TempDir();
        var bar = new Rect(100, 100, 160, 30);
        using var runner = Runner(t, detector: (_, _) => RectMask(W, H, bar));
        runner.VeilSeedsOverride = _ => throw new InvalidOperationException("부위 감지 실패");
        var (img, shape) = VeiledPage();
        using (img) using (shape)
        {
            using var mask = runner.DetectCensorMask(img, null, out string summary, out var kinds);
            using var kindsOwner = kinds;
            Assert.NotNull(mask);
            Assert.Equal(bar.Width * bar.Height, Cv2.CountNonZero(mask!));
            Assert.DoesNotContain("비치는", summary);
        }
    }
}
