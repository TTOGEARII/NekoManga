using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NekoManga.Core.Comfy;
using NekoManga.Core.Decensor;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;
using static NekoManga.Core.Tests.ComfyTestHelpers;
using static NekoManga.Core.Tests.SeeThroughTests;

namespace NekoManga.Core.Tests;

/// <summary>재생성 실행(PipelineRunner.ComfyRegenDecensorAsync)이 비치는 덧칠을 다루는 법을 가짜 ComfyUI로 —
/// 덧칠은 걷어서 올리고, 비치는 영역은 새로 그리는 1단계 없이 설정한 세기로만 다듬고, 세기 0이면 요청 없이 걷기만 한다. 덧칠 없는 영역은 전과 같다.</summary>
public class RegenSeeThroughRunTests
{
    private const int W = 1000, H = 1400;
    private static readonly Point Center = new(500, 700);
    private static readonly Point WhiteUnderVeil = new(420, 650);   // 덧칠 안의 흰 자리 (선·톤 없음)

    private static (AppSettings s, RegenAreaRunTests.FakeComfy fake, ComfyClient client) Setup(TempDir t, double denoise = 0.3, bool on = true)
    {
        var s = EnginelessSettings(t);
        s.LinkedComfyRoot = t.At("comfy");
        s.DecensorMode = "ComfyRegen"; s.RegenSeed = 7; s.RegenSeeThrough = on; s.RegenSeeThroughDenoise = denoise;
        s.RegenPrompt = "manga"; s.RegenBodyTagsMale = "penis"; s.RegenBodyTagsFemale = "pussy";
        var fake = new RegenAreaRunTests.FakeComfy(s.ComfyRoot);
        return (s, fake, new ComfyClient("http://127.0.0.1:1", fake));
    }

    private static Mat Grown(Mat m, int px)
    {
        var g = new Mat();
        using var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * px + 1, 2 * px + 1));
        Cv2.Dilate(m, g, k);
        return g;
    }

    /// <summary>덧칠 쪽과 그 감지 결과(마스크 = 덧칠 1px 불림, 종류 지도 = 덧칠)</summary>
    private static (Mat Img, Mat Mask, Mat Kinds) VeiledPage()
    {
        using var page = Page(); using var veil = EllipseMask(W, H, Center, new Size(120, 76), 15);
        var mask = Grown(veil, 1);
        var kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        kinds.SetTo(new Scalar(CensorKind.SeeThrough), mask);
        return (Veiled(page, veil, 0.52), mask, kinds);
    }

    private static string OutDir(AppSettings s) => Path.Combine(s.ComfyRoot, "ComfyUI", "output");
    private static Mat Decode(byte[] png) => Cv2.ImDecode(png, ImreadModes.Unchanged);
    private static int[] InputFiles(AppSettings s) => [Directory.Exists(Path.Combine(s.ComfyRoot, "ComfyUI", "input")) ? Directory.GetFiles(Path.Combine(s.ComfyRoot, "ComfyUI", "input")).Length : 0];

    [Fact]
    public async Task SeeThroughRegion_UploadsTheLiftedPicture_SkipsTheRedrawStage_AndRefinesAtTheSetStrength()
    {
        using var t = new TempDir();
        var (s, fake, client) = Setup(t);
        using var runner = new PipelineRunner(s);
        var (img, mask, kinds) = VeiledPage();
        using (img) using (mask) using (kinds)
        {
            Assert.InRange(img.At<Vec3b>(WhiteUnderVeil.Y, WhiteUnderVeil.X).Item0, 125, 140);   // 걷기 전: 흰 살이 133쯤
            var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
            try
            {
                var region = Assert.Single(plan);
                var win = RegenCrop.WindowFor(region.Bounds, img.Size(), s.RegenCropSize);
                var seeds = await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None);

                Assert.Single(seeds);
                Assert.Equal(1, fake.Prompts);
                string up = Assert.Single(fake.Uploads);                       // 지우기 마스크는 안 올림
                Assert.StartsWith("nm_regen_", up); Assert.DoesNotContain("regenmask", up);
                using var sent = Decode(fake.UploadBytes[up]);
                var at = sent.At<Vec4b>((int)((WhiteUnderVeil.Y - win.Window.Y) * win.Scale), (int)((WhiteUnderVeil.X - win.Window.X) * win.Scale));
                Assert.InRange(at.Item0, 245, 255);                             // 올린 그림은 걷혀 있음
                var g = fake.Graph!;
                Assert.False(g.ContainsKey("16")); Assert.False(g.ContainsKey("21")); Assert.False(g.ContainsKey("27"));   // 새로 그리는 1단계 없음
                Assert.Equal(0.3, Inputs(g["32"]!.AsObject())["denoise"]!.GetValue<double>(), 6);
                Assert.Equal(0, InputFiles(s)[0]);
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
    }

    [Fact]
    public async Task DenoiseZero_LiftsOnly_SendsNothing_AndKeepsTheSeedSlot()
    {
        using var t = new TempDir();
        var (s, fake, client) = Setup(t, denoise: 0);
        using var runner = new PipelineRunner(s);
        var (img, mask, kinds) = VeiledPage();
        using (img) using (mask) using (kinds)
        {
            var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
            try
            {
                var seeds = await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None);
                Assert.Equal(0, fake.Prompts); Assert.Empty(fake.Uploads);
                Assert.Equal([7L], seeds);
                Assert.InRange(img.At<Vec3b>(WhiteUnderVeil.Y, WhiteUnderVeil.X).Item0, 245, 255);   // 그 자리에서 걷힘
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
    }

    private static string Normalized(JsonObject graph) => Regex.Replace(graph.ToJsonString(), "nm_(regen|regenmask|regenarea|regenout)_[0-9a-f]{4}_", "nm_$1_TAG_");

    [Fact]
    public async Task PlanWithoutAVeil_UploadsAndGraphAreTheSameWithTheSettingOnOrOff()
    {
        // 덧칠이 없는 원고는 켜든 끄든 올리는 그림·그래프가 같아야 함
        var graphs = new List<string>(); var uploads = new List<string>();
        foreach (bool on in new[] { true, false })
        {
            using var t = new TempDir();
            var (s, fake, client) = Setup(t, on: on);
            using var runner = new PipelineRunner(s);
            using var img = Page();
            var bar = new Rect(150, 200, 160, 30);
            img.Rectangle(bar, Scalar.Black, -1);
            using var mask = RectMask(W, H, new Rect(bar.X - 8, bar.Y - 8, bar.Width + 16, bar.Height + 16));
            var plan = runner.RegenPlanFor(img, mask, null);
            try
            {
                await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None);
                graphs.Add(Normalized(fake.Graph!));
                uploads.Add(string.Join("|", fake.Uploads.OrderBy(n => n.Contains("mask") ? 1 : 0).Select(n => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fake.UploadBytes[n])))));
                Assert.True(fake.Graph!.ContainsKey("16"));
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
        Assert.Equal(graphs[0], graphs[1]);
        Assert.Equal(uploads[0], uploads[1]);
    }

    [Fact]
    public async Task MixedRegion_RedrawsTheBar_WithTheVeilLiftedAsContext()
    {
        using var t = new TempDir();
        var (s, fake, client) = Setup(t);
        using var runner = new PipelineRunner(s);
        var (img, mask, kinds) = VeiledPage();
        using (img) using (mask) using (kinds)
        {
            var bar = new Rect(600, 690, 120, 26);   // 덧칠 오른쪽 끝에 걸친 불투명 막대
            img.Rectangle(bar, Scalar.Black, -1);
            var grown = new Rect(bar.X - 8, bar.Y - 8, bar.Width + 16, bar.Height + 16);
            mask.Rectangle(grown, Scalar.White, -1);
            kinds.Rectangle(grown, new Scalar(CensorKind.Bar), -1);
            var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
            try
            {
                var region = Assert.Single(plan);
                Assert.False(region.SeeThrough);
                var win = RegenCrop.WindowFor(region.Bounds, img.Size(), s.RegenCropSize);
                await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None);
                var g = fake.Graph!;
                Assert.True(g.ContainsKey("16"));                               // 막대는 전처럼 새로 그림
                Assert.Equal(s.RegenDenoise, Inputs(g["32"]!.AsObject())["denoise"]!.GetValue<double>(), 6);
                string up = fake.Uploads.Single(n => n.StartsWith("nm_regen_")), eraseUp = fake.Uploads.Single(n => n.StartsWith("nm_regenmask_"));
                using var sent = Decode(fake.UploadBytes[up]); using var erase = Decode(fake.UploadBytes[eraseUp]);
                Point Map(Point p) => new((int)((p.X - win.Window.X) * win.Scale), (int)((p.Y - win.Window.Y) * win.Scale));
                var white = Map(WhiteUnderVeil); var onBar = Map(new Point(bar.X + 90, bar.Y + 13)); var onVeil = Map(new Point(Center.X - 60, Center.Y - 40));
                Assert.InRange(sent.At<Vec4b>(white.Y, white.X).Item0, 245, 255);   // 덧칠은 걷힌 채로 올라감
                Assert.Equal(0, erase.At<Vec4b>(onBar.Y, onBar.X).Item3);            // 알파 0 = 지울 자리: 막대
                Assert.Equal(255, erase.At<Vec4b>(onVeil.Y, onVeil.X).Item3);        // 덧칠 자리는 안 지움
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
    }

    [Fact]
    public async Task LockedSeeds_StayAligned_WhenTheFirstRegionIsLiftOnly()
    {
        using var t = new TempDir();
        var (s, fake, client) = Setup(t, denoise: 0);
        s.RegenSplitRegions = true;
        using var runner = new PipelineRunner(s);
        var (img, mask, kinds) = VeiledPage();
        using (img) using (mask) using (kinds)
        {
            var bar = new Rect(420, 1250, 160, 30);   // 덧칠 아래쪽의 떨어진 막대 — 둘째 영역
            img.Rectangle(bar, Scalar.Black, -1);
            var grown = new Rect(bar.X - 8, bar.Y - 8, bar.Width + 16, bar.Height + 16);
            mask.Rectangle(grown, Scalar.White, -1);
            kinds.Rectangle(grown, new Scalar(CensorKind.Bar), -1);
            var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
            try
            {
                Assert.Equal(2, plan.Count);
                Assert.True(plan[0].SeeThrough); Assert.False(plan[1].SeeThrough);
                var seeds = await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None, lockedSeeds: [11L, 22L]);
                Assert.Equal([11L, 22L], seeds);                               // 생성 없이 넘어간 영역도 제 칸을 지킴
                Assert.Equal(1, fake.Prompts);
                Assert.Equal(22L, Inputs(fake.Graph!["16"]!.AsObject())["seed"]!.GetValue<long>());
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
    }

    [Fact]
    public async Task PictureAlreadyLifted_IsNotLiftedAgain()
    {
        // 계획은 세기를 들고 있는데 그림은 이미 걷혀 있음(다른 단계가 먼저 걷었거나 채색 뒤 그림) — 또 ÷k 하면 그림이 날아감
        using var t = new TempDir();
        var (s, fake, client) = Setup(t, denoise: 0);
        using var runner = new PipelineRunner(s);
        var (veiled, mask, kinds) = VeiledPage();
        using (veiled) using (mask) using (kinds)
        {
            var plan = runner.RegenPlanFor(veiled, mask, null, kinds: kinds);
            try
            {
                Assert.True(Assert.Single(plan).LiftK > 0);
                using var plain = Page(); using var before = plain.Clone();
                await runner.ComfyRegenDecensorAsync(client, OutDir(s), plain, plan, 3, CancellationToken.None);
                using var diff = new Mat(); Cv2.Absdiff(plain, before, diff);
                using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
                Assert.Equal(0, Cv2.CountNonZero(gray));
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
    }

    /// <summary>진행 글을 바로 모음 (Progress는 다른 스레드로 늦게 알림)</summary>
    private sealed class Told(List<string> into) : IProgress<string>
    {
        public void Report(string value) { lock (into) into.Add(value); }
    }

    [Fact]
    public async Task PictureAlreadyLifted_DoesNotClaimALift()
    {
        // 안 걷었는데 '걷어 냈다'고 알리면 안 됨
        using var t = new TempDir();
        var (s, fake, client) = Setup(t, denoise: 0);
        using var runner = new PipelineRunner(s);
        var (veiled, mask, kinds) = VeiledPage();
        using (veiled) using (mask) using (kinds)
        {
            var plan = runner.RegenPlanFor(veiled, mask, null, kinds: kinds);
            try
            {
                var said = new List<string>();
                using var plain = Page();
                await runner.ComfyRegenDecensorAsync(client, OutDir(s), plain, plan, 3, CancellationToken.None, status: new Told(said));
                Assert.DoesNotContain(said, m => m.Contains("걷어 냈다냥"));
                Assert.Contains(said, m => m.Contains("그대로"));
                said.Clear();
                await runner.ComfyRegenDecensorAsync(client, OutDir(s), veiled, plan, 3, CancellationToken.None, status: new Told(said));
                Assert.Contains(said, m => m.Contains("걷어 냈다냥"));
            }
            finally { foreach (var r in plan) r.Dispose(); }
        }
    }

    [Fact]
    public async Task SmallVeil_KeptWithItsOnePixelRim_IsLifted()
    {
        // 감지가 1px 불려 적은 작은 덧칠: 불린 테(안 덮인 밝은 픽셀) 때문에 '이미 걷혔다'로 잘못 보고 건너뛰면 덧칠이 그대로 남음
        using var t = new TempDir();
        var (s, fake, client) = Setup(t, denoise: 0);
        using var runner = new PipelineRunner(s);
        using var page = Page();
        page.Circle(new Point(300, 1060), 4, Scalar.Black, -1, LineTypes.AntiAlias);
        using var veil = EllipseMask(W, H, new Point(300, 1060), new Size(16, 12));
        using var img = Veiled(page, veil, 0.52);
        using var mask = new Mat();
        using (var three = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3))) Cv2.Dilate(veil, mask, three);
        using var kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        kinds.SetTo(new Scalar(CensorKind.SeeThrough), mask);
        var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
        try
        {
            var r = Assert.Single(plan);
            Assert.True(r.SeeThrough);
            Assert.InRange(r.LiftK, 0.47, 0.57);
            Assert.InRange(img.At<Vec3b>(1054, 292).Item0, 125, 140);
            await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None);
            Assert.InRange(img.At<Vec3b>(1054, 292).Item0, 245, 255);
        }
        finally { foreach (var r in plan) r.Dispose(); }
    }

    [Fact]
    public async Task EveryVeilIsLifted_BeforeTheFirstRegionIsSent()
    {
        // 앞 영역의 창에 뒤 영역의 덧칠이 덮인 채 비치면 생성이 그 어두운 자리를 맥락으로 봄 — 먼저 전부 걷고 시작
        using var t = new TempDir();
        var (s, fake, client) = Setup(t);
        s.RegenSplitRegions = true;
        s.RegenCropSize = 1024;   // 첫 영역의 창이 둘째 덧칠까지 닿는 크기
        using var runner = new PipelineRunner(s);
        using var page = Page();
        using var a = EllipseMask(W, H, new Point(500, 400), new Size(90, 60)); using var b = EllipseMask(W, H, new Point(500, 1000), new Size(90, 60));
        using var both = new Mat(); Cv2.BitwiseOr(a, b, both);
        using var img = Veiled(page, both, 0.52);
        using var mask = Grown(both, 1);
        using var kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        kinds.SetTo(new Scalar(CensorKind.SeeThrough), mask);
        var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
        try
        {
            Assert.Equal(2, plan.Count);
            Assert.True(plan[0].Bounds.Y < plan[1].Bounds.Y);
            var win = RegenCrop.WindowFor(plan[0].Bounds, img.Size(), s.RegenCropSize);
            var inOther = new Point(460, 990);   // 둘째 덧칠 안의 흰 자리 — 첫 영역의 창에 들어옴
            Assert.True(win.Window.Contains(inOther));
            await runner.ComfyRegenDecensorAsync(client, OutDir(s), img, plan, 3, CancellationToken.None);
            using var sent = Decode(fake.UploadBytes[fake.Uploads[0]]);
            var at = sent.At<Vec4b>((int)((inOther.Y - win.Window.Y) * win.Scale), (int)((inOther.X - win.Window.X) * win.Scale));
            Assert.InRange(at.Item0, 245, 255);
        }
        finally { foreach (var r in plan) r.Dispose(); }
    }
}
