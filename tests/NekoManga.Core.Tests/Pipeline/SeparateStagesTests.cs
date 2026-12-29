using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>검열 제거와 역식(번역·식자)은 따로, 차례로 간다(2026-11-29 사용자 "번역과 검열제거는 별개 프로세스로 가야해" → "검열제거가 된 이후 검열제거된 이미지에서 역식 워크플로우가 돌아야해").
/// 쪽마다: 검열 감지(원고) → 검토 → 검열 복원(원고) → 글자 읽기·번역·글자 지우기(검열을 지운 그림) → 채색 → 식자.
/// 전에는 번역이 먼저 돌아 검열 제거가 글자를 지운 그림을 받았다 — 번역을 켜면 검열 감지가 달라졌고(실제 한 화 90쪽 가운데 16쪽: 흰 글이 든 검은 글 상자가 막대로 잡혀 복원에 뭉개졌다),
/// 복원이 그리는 픽셀도 달랐다(마스크 있는 11쪽 가운데 4쪽). 그리고 한쪽을 끄고 같은 쪽을 다시 돌리면 다른 쪽의 옛 기록이 남아 결과 창의 [지우기]가 옛 번역을 원문 위에 식자했다.
/// 감지·복원·번역 단계는 대역(DetectorOverride·RepairOverride·TranslatePageOverride)으로 — 모델 없이 러너가 부르는 차례와 넘기는 그림만 본다.</summary>
public class SeparateStagesTests
{
    private const int W = 60, H = 40;
    private static readonly Rect TextAt = new(10, 8, 20, 12);
    private static readonly Rect BarAt = new(35, 25, 15, 6);
    /// <summary>복원 대역이 검열 자리에 칠하는 값.</summary>
    private static readonly Scalar Repaired = new(128, 128, 128);
    private static readonly PipelineRunner.RedoPageOptions DecensorOnly = new(DecensorAndLetterOnly: true);

    private static AppSettings Settings(TempDir t, bool translate, bool review = false)
    {
        var s = new AppSettings
        {
            EnableTranslate = translate, EnableDecensor = true, EnableAutoColor = false, DecensorMode = "Basic",
            DecensorReview = review, DecensorReviewMode = "PerPage", ReuseStoredMasks = true, CollectCorrections = false, OnnxGpu = "Off",
            RuntimeRoot = t.At("runtime"), OutputRoot = "", TranslateTarget = "ko",
        };
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        return s;
    }

    /// <summary>번역 단계의 대역 — 글 자리(<see cref="TextAt"/>)를 흰색으로 지운 그림을 작업 폴더에 쓰고 블록 하나를 돌려준다(<paramref name="withBlock"/>이 false면 글이 없는 쪽).</summary>
    private static PageTranslation Erase(string work, string workDir, string key, bool withBlock = true)
    {
        using var img = ImgIo.Read(work);
        Cv2.Rectangle(img, TextAt, Scalar.White, -1);
        Directory.CreateDirectory(workDir);
        var path = Path.Combine(workDir, key + ".inpainted.png");
        ImgIo.Write(path, img);
        IReadOnlyList<TextBlockInfo> blocks = withBlock ? [Lettered()] : [];
        return new PageTranslation(path, blocks, Width: img.Width, Height: img.Height);
    }

    private static TextBlockInfo Lettered(string translation = "아") => new(TextAt.X, TextAt.Y, TextAt.Right, TextAt.Bottom, "あ", translation, 12, false, "#000000");

    private static Mat ErasedPage(string src)
    {
        var img = ImgIo.Read(src);
        Cv2.Rectangle(img, TextAt, Scalar.White, -1);
        return img;
    }

    private static Mat BarMask(Mat page) => RectMask(page.Width, page.Height, BarAt);

    /// <summary>대역들이 받은 것(그림은 사본)을 적어 둔다.</summary>
    private sealed class Probe : IDisposable
    {
        public readonly List<(Mat Img, int Blocks)> Detected = [];
        public readonly List<(Mat Img, Mat Mask)> Removed = [];
        public readonly List<(Mat Img, PipelineRunner.TranslateCall Call)> Translated = [];

        public void Dispose()
        {
            foreach (var d in Detected) d.Img.Dispose();
            foreach (var r in Removed) { r.Img.Dispose(); r.Mask.Dispose(); }
            foreach (var x in Translated) x.Img.Dispose();
        }
    }

    /// <summary>감지·복원·번역 단계를 대역으로 갈아 끼운 러너. <paramref name="detect"/>가 마스크를 돌려준다(없으면 검열 없음), 복원 대역은 마스크 자리를 <see cref="Repaired"/>로 칠한다.</summary>
    private static PipelineRunner Runner(AppSettings s, TempDir t, Probe? probe = null, Func<Mat, Mat?>? detect = null, bool withBlock = true) =>
        new(s)
        {
            WorkRootOverride = t.At("work"),
            DetectorOverride = (img, exclude) => { probe?.Detected.Add((img.Clone(), exclude?.Count ?? -1)); return detect?.Invoke(img); },
            RepairOverride = (img, mask) => { probe?.Removed.Add((img.Clone(), mask.Clone())); img.SetTo(Repaired, mask); },
            TranslatePageOverride = call => { probe?.Translated.Add((ImgIo.Read(call.Work), call)); return Erase(call.Work, call.WorkDir, call.Key, withBlock); },
        };

    private static async Task Run(PipelineRunner runner, params string[] files)
    {
        var log = new ProgressLog();
        await runner.RunAsync(files, log, CancellationToken.None);
        foreach (var f in files) Assert.Null(log.FinalOf(f).Error);
    }

    private static void AssertSameAt(Mat expected, Mat actual, Rect at)
    {
        using var a = new Mat(expected, at);
        using var b = new Mat(actual, at);
        AssertSamePixels(a, b);
    }

    private static void AssertFilled(Mat img, Rect at, Scalar color)
    {
        using var want = new Mat(at.Height, at.Width, img.Type(), color);
        using var got = new Mat(img, at);
        AssertSamePixels(want, got);
    }

    // ── 검열 제거는 번역과 무관하다 ──

    [Fact]
    public async Task CensorRemoval_WithTranslationOn_FindsAndRemovesOnTheSamePage_AsWithTranslationOff()
    {
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var off = new Probe();
        using var on = new Probe();
        var plain = Settings(t, translate: false); plain.ReuseStoredMasks = false;
        var both = Settings(t, translate: true); both.ReuseStoredMasks = false;

        using (var runner = Runner(plain, t, off, BarMask)) await Run(runner, src);
        using (var runner = Runner(both, t, on, BarMask)) await Run(runner, src);

        using var page = ImgIo.Read(src);
        var (a, b) = (Assert.Single(off.Detected), Assert.Single(on.Detected));
        AssertSamePixels(page, b.Img);        // 번역이 글을 지운 그림이 아니라 원고에서 찾는다
        AssertSamePixels(a.Img, b.Img);
        Assert.Equal(a.Blocks, b.Blocks);     // 글 블록도 번역의 블록이 아니라 번역을 끈 실행과 같은 것(말풍선 필터가 원고에서 다시 찾는다)
        var (ra, rb) = (Assert.Single(off.Removed), Assert.Single(on.Removed));
        AssertSamePixels(page, rb.Img);       // 복원이 받는 그림도 원고다
        AssertSamePixels(ra.Img, rb.Img);
        AssertSamePixels(ra.Mask, rb.Mask);
    }

    // ── 역식은 검열을 지운 그림에서 돈다 ──

    [Fact]
    public async Task Translation_RunsOnThePageAfterCensorRemoval()
    {
        using var t = new TempDir();
        using var probe = new Probe();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);

        using (var runner = Runner(s, t, probe, BarMask)) await Run(runner, src);

        var (seen, call) = Assert.Single(probe.Translated);
        Assert.False(call.EraseOnly);
        using var page = ImgIo.Read(src);
        AssertFilled(seen, BarAt, Repaired);    // 검열은 이미 지워져 있다
        AssertSameAt(page, seen, TextAt);       // 글은 아직 그대로다 — 번역 단계가 읽고 지운다
        using var baseImg = ImgIo.Read(LetterSidecar.BasePathFor(PipelineRunner.OutputPathFor(s, src)));
        AssertFilled(baseImg, BarAt, Repaired);
        AssertFilled(baseImg, TextAt, Scalar.White);
    }

    [Theory]
    [InlineData(false)]   // 글과 떨어진 자리
    [InlineData(true)]    // 글 블록과 꼭 같은 자리 — 원고에서 찾은 것은 걷어 내지 않는다(번역을 끈 실행과 같게)
    public async Task PageWaitingForReview_IsNotTranslatedYet_AndThePageKeptForRedoIsTheManuscript(bool onTheText)
    {
        using var t = new TempDir();
        using var probe = new Probe();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var barAt = onTheText ? TextAt : BarAt;
        using var runner = Runner(Settings(t, translate: true, review: true), t, probe, img => RectMask(img.Width, img.Height, barAt));
        Mat? mask = null, pre = null;
        int translatedWhileWaiting = -1;
        runner.PageWaiting += pg =>
        {
            translatedWhileWaiting = probe.Translated.Count;
            mask = MaskSidecar.LoadMask(pg.OutPath);
            pre = ImgIo.Read(MaskSidecar.PrePathFor(pg.OutPath));
            runner.ConfirmPage(pg.File);
        };
        try
        {
            await Run(runner, src);

            Assert.Equal(0, translatedWhileWaiting);   // 번역은 검열을 지운 뒤에 돈다 — 검토를 기다리는 장은 아직 번역하지 않았다
            using var found = RectMask(W, H, barAt);
            AssertSamePixels(found, mask);
            using var page = ImgIo.Read(src);
            AssertSamePixels(page, pre);               // 검열 제거가 시작하는 그림은 원고다(번역을 끈 실행과 같다)
            AssertFilled(Assert.Single(probe.Translated).Img, barAt, Repaired);
        }
        finally { mask?.Dispose(); pre?.Dispose(); }
    }

    // ── 두 단계: 화 전체의 검열 제거를 먼저 끝내고 그다음 역식 (사용자 "별개 프로세스", 2026-11-30) ──

    /// <summary>복원·번역 대역이 부른 차례를 한 목록에 적는 러너</summary>
    private static PipelineRunner Recording(AppSettings s, TempDir t, List<string> events, Probe? probe = null, Func<Mat, Mat?>? detect = null)
    {
        var runner = Runner(s, t, probe, detect);
        var repair = runner.RepairOverride!;
        runner.RepairOverride = (img, mask) => { lock (events) events.Add("restore"); repair(img, mask); };
        var translate = runner.TranslatePageOverride!;
        runner.TranslatePageOverride = call => { lock (events) events.Add("translate"); return translate(call); };
        runner.ReviewMasks = (_, _) => Task.FromResult(true);
        return runner;
    }

    private static AppSettings Mode(TempDir t, string review)
    {
        var s = Settings(t, translate: true, review: review != "Off");
        if (review == "Window") s.DecensorReviewMode = "Window";
        return s;
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("Window")]
    [InlineData("PerPage")]
    public async Task EveryPage_IsRestoredBeforeAnyPageIsTranslated(string review)
    {
        using var t = new TempDir();
        var pages = ThreePages(t);
        var events = new List<string>();
        using var runner = Recording(Mode(t, review), t, events, detect: BarMask);
        runner.PageWaiting += pg => runner.ConfirmPage(pg.File);

        await Run(runner, pages).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { "restore", "restore", "restore", "translate", "translate", "translate" }, events);
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("Window")]
    public async Task NextPage_IsReadAhead_WithItsRestoredImage(string review)
    {
        // 2단계에서는 다음 쪽이 이미 복원돼 있음 → 검열을 지운 쪽도 그 그림으로 미리 읽음
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        int scanned = 0;
        using var runner = Runner(Mode(t, review), t, probe, img => ++scanned == 2 ? BarMask(img) : null);
        runner.ReviewMasks = (_, _) => Task.FromResult(true);

        await Run(runner, pages);

        var restored = probe.Translated[1].Call.Work;
        Assert.EndsWith(".decensored.png", restored);
        Assert.Equal(new string?[] { restored, pages[2], null }, NextOf(probe));
    }


    [Fact]
    public async Task CensorRemovedPage_IsTranslatedWithItsManuscriptNamedForThePageScan()
    {
        // 쪽 그림을 보고 번역하는 번역기에는 검열을 지우기 전의 원고를 보냄: 검열을 지운 쪽만 원고 자리를 따로 알림
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        int scanned = 0;
        using var runner = Runner(Mode(t, "Off"), t, probe, img => ++scanned == 2 ? BarMask(img) : null);

        await Run(runner, pages);

        Assert.EndsWith(".decensored.png", probe.Translated[1].Call.Work);
        Assert.Equal(new string?[] { null, pages[1], null }, probe.Translated.Select(x => x.Call.Scan));
    }

    [Fact]
    public async Task PageConfirmedLate_HoldsBackEveryTranslation_ThenTheBookIsTranslatedInOrder()
    {
        // 확인을 기다리는 쪽이 있으면 어느 쪽도 번역 안 함 → 다 확인한 뒤 쪽 차례대로 (사용자 "마스킹이 잘못된 부분이 있는지 확인후에 작업을 시작해")
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        int scanned = 0, translatedAtConfirm = -1;
        using var runner = Runner(Settings(t, translate: true, review: true), t, probe, img => ++scanned == 1 ? BarMask(img) : null);
        runner.PageWaiting += pg => _ = Task.Run(async () =>
        {
            await Task.Delay(300);   // 그사이 깨끗한 둘째·셋째 쪽이 앞서 갈 틈
            translatedAtConfirm = probe.Translated.Count;
            runner.ConfirmPage(pg.File);
        });

        await Run(runner, pages).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, translatedAtConfirm);
        Assert.Equal(new[] { 0, 1, 2 }, probe.Translated.Select(x => x.Call.Order));
    }

    [Fact]
    public async Task PageWhoseRestoreFails_IsLeftOutOfTranslation()
    {
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        int repaired = 0;
        using var runner = Runner(Settings(t, translate: true), t, probe, BarMask);
        var repair = runner.RepairOverride!;
        runner.RepairOverride = (img, mask) => { if (++repaired == 2) throw new InvalidOperationException("복원 실패"); repair(img, mask); };
        var log = new ProgressLog();

        await runner.RunAsync(pages, log, CancellationToken.None);

        Assert.NotNull(log.FinalOf(pages[1]).Error);
        Assert.Equal(new[] { 0, 2 }, probe.Translated.Select(x => x.Call.Order));
    }

    [Fact]
    public async Task WithTranslationOff_EachPageIsSavedBeforeTheNextIsRestored()
    {
        // 번역을 끄면 2단계에 빨라질 일이 없음 → 지금처럼 쪽마다 복원·저장을 이어서
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: false);
        var savedBefore = new List<bool>();
        int repaired = 0;
        using var runner = Runner(s, t, detect: BarMask);
        var repair = runner.RepairOverride!;
        runner.RepairOverride = (img, mask) =>
        {
            if (repaired++ > 0) savedBefore.Add(File.Exists(PipelineRunner.OutputPathFor(s, pages[repaired - 2])));
            repair(img, mask);
        };

        await Run(runner, pages);

        Assert.Equal(new[] { true, true }, savedBefore);
    }

    [Theory]
    [InlineData(true, false, false, true, true, true)]     // 재생성만 → 번역 단계는 그래픽카드
    [InlineData(true, true, false, true, true, false)]     // 채색 켬 → 번역 단계도 ComfyUI → 그대로
    [InlineData(true, false, true, true, true, false)]     // 글자 자리 다시 그리기 켬 → 그대로
    [InlineData(true, false, true, false, true, true)]     // 번역 안 하면 글자 자리 다시 그리기도 안 돎
    [InlineData(false, false, false, true, true, false)]   // 기본 복원 → ComfyUI를 안 썼으니 바꿀 것 없음
    [InlineData(true, false, false, true, false, false)]   // 그래픽카드를 못 씀(끔·VRAM 부족) → 모델을 내려 봐야 이득 없음
    public void GpuAfterRestore_OnlyWhenTheTranslationStepNeedsNoComfy(bool restoredWithComfy, bool colorize, bool textRegen, bool translate, bool gpuWithoutComfy, bool expected)
    {
        var s = new AppSettings { EnableAutoColor = colorize, TextRegen = textRegen, EnableTranslate = translate };
        Assert.Equal(expected, PipelineRunner.GpuAfterRestore(s, translate, restoredWithComfy, gpuWithoutComfy));
    }

    // ── 다음 쪽 미리 읽기 ──

    private static string[] ThreePages(TempDir t) =>
        [.. Enumerable.Range(1, 3).Select(n => WriteImageFile(t.At("vol1", $"0{n}.png"), seed: n, width: W, height: H))];

    private static string?[] NextOf(Probe probe) => [.. probe.Translated.Select(x => x.Call.Next)];

    [Fact]
    public async Task NextPage_IsReadAhead_WhenCensorRemovalIsOff()
    {
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true); s.EnableDecensor = false;

        using (var runner = Runner(s, t, probe)) await Run(runner, pages);

        Assert.Equal(new string?[] { pages[1], pages[2], null }, NextOf(probe));
    }
    // ── 번역이 실패하면: 검열을 지운 그림은 버리지 않는다(2026-11-30 사용자 "번역이 실패하면 검열제거 이미지로 만들어줘") ──

    /// <summary>둘째 쪽(차례 1)의 번역만 실패하는 러너 — 실패는 번역기의 오류 또는 제한 시간(취소 예외 계열이지만 사용자의 취소가 아니다).</summary>
    private static PipelineRunner FailingSecond(AppSettings s, TempDir t, bool timeoutStyle, Func<Mat, Mat?>? detect = null, int failOrder = 1)
    {
        var runner = Runner(s, t, detect: detect);
        var stub = runner.TranslatePageOverride!;
        runner.TranslatePageOverride = call => call.Order == failOrder
            ? throw (timeoutStyle ? new TaskCanceledException("번역기 제한 시간") : new InvalidOperationException("번역기 오류"))
            : stub(call);
        return runner;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TranslationThatFails_AfterTheCensorWasRemoved_SavesTheCensorRemovedPage_WithAWarning(bool timeoutStyle)
    {
        // 번역은 검열을 지운 뒤에 돈다 — 거기서 실패하면 전에는 그 장이 실패로 끝나 검열 제거(재생성은 쪽당 몇 분)가 작업 폴더와 함께 지워졌다
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using var runner = FailingSecond(s, t, timeoutStyle, BarMask);
        var log = new ProgressLog();

        await runner.RunAsync(pages, log, CancellationToken.None);

        var last = log.FinalOf(pages[1]);
        Assert.Null(last.Error);                       // 그 장의 실패가 아니다 — 결과물이 있다
        Assert.True(last.TranslateFailed);             // 메인 창이 '번역 실패로 검열 제거만 한 장'으로 센다(글이 아니라 표시로)
        Assert.Contains("번역에 실패해", last.Warning);   // 요약이 까닭을 보임 (상태 글을 자르지 않고)
        Assert.Contains("⚠", last.Stage);
        var outPath = PipelineRunner.OutputPathFor(s, pages[1]);
        using (var result = ImgIo.Read(outPath))
        using (var page = ImgIo.Read(pages[1]))
        {
            AssertFilled(result, BarAt, Repaired);     // 검열은 지워져 있다
            AssertSameAt(page, result, TextAt);        // 글은 그대로다 — 번역(글자 지우기·식자)은 되지 않았다
        }
        Assert.Null(LetterSidecar.LoadRecord(outPath));
        foreach (var other in new[] { pages[0], pages[2] })
        {
            Assert.False(log.FinalOf(other).TranslateFailed);
            Assert.NotNull(LetterSidecar.Load(PipelineRunner.OutputPathFor(s, other)));   // 다른 쪽은 전처럼 번역·식자된다
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TranslationThatFails_OnAPageWithNothingToRemove_FailsThatPage_AndKeepsItsEarlierResult(bool timeoutStyle)
    {
        // 지울 검열이 없던 장은 남길 것이 없다 — 전처럼 그 장의 실패다. 전에 번역까지 끝난 결과물이 있으면 그대로 둔다(번역 안 된 원고 사본으로 덮지 않는다)
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using (var first = Runner(s, t)) await Run(first, pages);
        var outPath = PipelineRunner.OutputPathFor(s, pages[1]);
        var before = File.ReadAllBytes(outPath);
        var log = new ProgressLog();

        using (var second = FailingSecond(s, t, timeoutStyle)) await second.RunAsync(pages, log, CancellationToken.None);

        Assert.NotNull(log.FinalOf(pages[1]).Error);
        Assert.False(log.FinalOf(pages[1]).TranslateFailed);
        Assert.Equal(before, File.ReadAllBytes(outPath));
        Assert.NotNull(LetterSidecar.Load(outPath));
        Assert.Null(log.FinalOf(pages[0]).Error);
        Assert.Null(log.FinalOf(pages[2]).Error);
    }

    [Fact]
    public async Task TranslationThatFails_AfterTheCensorWasRemoved_SetsTheEarlierLetteringAside()
    {
        // 번역 없이 새 결과물을 썼다 — 전의 식자 정보는 그 결과물과 맞지 않으니 옆으로 치운다(지우지 않는다: 다음 번역 때 고친 글이 돌아온다)
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using (var first = Runner(s, t, detect: BarMask)) await Run(first, pages);
        var outPath = PipelineRunner.OutputPathFor(s, pages[1]);
        Assert.NotNull(LetterSidecar.Load(outPath));

        using (var second = FailingSecond(s, t, timeoutStyle: false, BarMask)) await second.RunAsync(pages, new ProgressLog(), CancellationToken.None);

        Assert.Null(LetterSidecar.LoadRecord(outPath));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.True(File.Exists(LetterSidecar.AsidePathFor(outPath)));
    }

    // ── 멈춰도 복원이 끝난 쪽은 검열 제거만 된 결과로 남음 (사용자 결정 2026-11-30) ──

    [Fact]
    public async Task StopDuringTranslation_KeepsTheCensorRemovedResult_OfEveryRestoredPage()
    {
        // 번역 실패와 달리 사용자의 [멈추기]는 작업 전체를 멈춤 — 그래도 복원을 마친 쪽은 버리지 않음
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using var cts = new CancellationTokenSource();
        using var runner = Runner(s, t, detect: BarMask);
        var stub = runner.TranslatePageOverride!;
        runner.TranslatePageOverride = call =>
        {
            if (call.Order != 1) return stub(call);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };
        var log = new ProgressLog();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(pages, log, cts.Token));

        Assert.NotNull(LetterSidecar.Load(PipelineRunner.OutputPathFor(s, pages[0])));   // 첫 쪽은 완성본
        Assert.False(log.FinalOf(pages[0]).DecensorOnly);
        foreach (var p in new[] { pages[1], pages[2] })
        {
            var outPath = PipelineRunner.OutputPathFor(s, p);
            using (var result = ImgIo.Read(outPath))
            using (var page = ImgIo.Read(p))
            {
                AssertFilled(result, BarAt, Repaired);   // 검열은 지워짐
                AssertSameAt(page, result, TextAt);      // 글은 그대로 (번역 전)
            }
            Assert.Null(LetterSidecar.LoadRecord(outPath));
            Assert.True(File.Exists(ResultOwner.PathFor(outPath)));
            var last = log.FinalOf(p);
            Assert.True(last.Done && last.DecensorOnly);
            Assert.Contains("끝나기 전에 멈춰 검열 제거만 저장했다냥", last.Stage);   // 채색 중에 멈춘 쪽에도 맞는 말
            Assert.Null(last.Error);
        }
    }

    [Fact]
    public async Task StopDuringTranslation_OfARerun_KeepsTheFinishedResults_AsTheyWere()
    {
        // 끝난 화를 다시 돌리다 멈추면 지난 완성본 그대로 (먼저 쓰기는 결과 자리가 비었을 때만)
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using (var first = Runner(s, t, detect: BarMask)) await Run(first, pages);
        var before = pages.Select(p => File.ReadAllBytes(PipelineRunner.OutputPathFor(s, p))).ToArray();
        using var cts = new CancellationTokenSource();
        using var second = Runner(s, t, detect: BarMask);
        var stub = second.TranslatePageOverride!;
        second.TranslatePageOverride = call =>
        {
            if (call.Order != 1) return stub(call);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };
        var log = new ProgressLog();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.RunAsync(pages, log, cts.Token));

        foreach (var k in new[] { 1, 2 })
        {
            var outPath = PipelineRunner.OutputPathFor(s, pages[k]);
            Assert.Equal(before[k], File.ReadAllBytes(outPath));
            Assert.NotNull(LetterSidecar.Load(outPath));   // 식자 정보도 그대로 (옆으로 안 치움)
            Assert.DoesNotContain(log.Items, x => x.File == pages[k] && x.DecensorOnly);
        }
    }

    [Fact]
    public async Task StopDuringRestore_KeepsOnlyThePagesAlreadyRestored()
    {
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using var cts = new CancellationTokenSource();
        int repaired = 0;
        using var runner = Runner(s, t, detect: BarMask);
        var repair = runner.RepairOverride!;
        runner.RepairOverride = (img, mask) => { repair(img, mask); if (++repaired == 2) cts.Cancel(); };   // 둘째 쪽 복원을 마친 직후 멈춤
        var log = new ProgressLog();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(pages, log, cts.Token));

        foreach (var p in new[] { pages[0], pages[1] })
        {
            using (var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, p))) AssertFilled(result, BarAt, Repaired);
            Assert.True(log.FinalOf(p).DecensorOnly);
        }
        Assert.False(File.Exists(PipelineRunner.OutputPathFor(s, pages[2])));
    }

    [Fact]
    public async Task StopBeforeTranslation_LeavesAPageWithNothingToRemove_AsItWas()
    {
        // 검열이 없던 쪽은 먼저 쓸 게 없음 → 멈추면 지난 결과 그대로
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using (var first = Runner(s, t)) await Run(first, pages);
        var before = pages.Select(p => File.ReadAllBytes(PipelineRunner.OutputPathFor(s, p))).ToArray();
        using var cts = new CancellationTokenSource();
        using var second = Runner(s, t);
        second.TranslatePageOverride = _ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); };
        var log = new ProgressLog();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.RunAsync(pages, log, cts.Token));

        for (int k = 0; k < pages.Length; k++)
        {
            Assert.Equal(before[k], File.ReadAllBytes(PipelineRunner.OutputPathFor(s, pages[k])));
            Assert.DoesNotContain(log.Items, x => x.File == pages[k] && x.DecensorOnly);
        }
    }

    [Fact]
    public async Task PageWithNothingToRemove_InPerPageReview_SaysItWaitsForTheTranslationTurn()
    {
        // 두 단계에서는 검열 없는 쪽도 번역 단계를 기다림 — '바로 진행한다냥'이 아님
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true, review: true);
        using var runner = Runner(s, t);
        runner.PageWaiting += pg => runner.ConfirmPage(pg.File);
        var log = new ProgressLog();

        await runner.RunAsync(pages, log, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.DoesNotContain(log.Items, x => x.Stage == "검열 없음 — 바로 진행한다냥");
        Assert.Contains(log.Items, x => x.File == pages[0] && x.Stage == "검열 없음 — 번역 차례를 기다린다냥");
    }

    [Fact]
    public async Task FullRun_EndsWithTheFinishedResults_AndNoPendingMask()
    {
        // 먼저 쓴 결과는 완성본으로 덮이고, 사이드카 마무리를 두 번 해도 '고친 장' 표시가 안 켜짐
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true, review: true);
        using var runner = Runner(s, t, detect: BarMask);
        runner.PageWaiting += pg => runner.ConfirmPage(pg.File);
        var log = new ProgressLog();

        await runner.RunAsync(pages, log, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        foreach (var p in pages)
        {
            var outPath = PipelineRunner.OutputPathFor(s, p);
            Assert.NotNull(LetterSidecar.Load(outPath));
            Assert.Null(log.FinalOf(p).Error);
            Assert.False(log.FinalOf(p).DecensorOnly);
            Assert.False(MaskSidecar.Load(outPath)!.Pending);
        }
    }

    [Fact]
    public async Task FailureAfterRestore_KeepsTheCensorRemovedResult_AndSaysSo()
    {
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using var runner = Runner(s, t, detect: BarMask);
        var stub = runner.TranslatePageOverride!;
        runner.TranslatePageOverride = call => call.Order == 1
            ? new PageTranslation(Path.Combine(call.WorkDir, "missing.png"), [Lettered()], Width: W, Height: H)   // 식자할 그림이 없음 → 그 쪽 실패
            : stub(call);
        var log = new ProgressLog();

        await runner.RunAsync(pages, log, CancellationToken.None);

        var last = log.FinalOf(pages[1]);
        Assert.NotNull(last.Error);
        Assert.Contains("검열 제거만 된 결과는 남았다냥", last.Error);
        Assert.True(last.DecensorOnly);   // 목록이 그 결과물을 보이게
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, pages[1]));
        AssertFilled(result, BarAt, Repaired);
    }

    [Fact]
    public async Task ReRun_OfFinishedPages_StillCarriesTheEditedTranslationOver()
    {
        // 다시 돌린 화도 번역이 전의 식자 정보(고친 글)를 받음 (고친 번역 지키기)
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using (var first = Runner(s, t, detect: BarMask)) await Run(first, pages);

        using (var second = Runner(s, t, probe, BarMask)) await Run(second, pages);

        Assert.Equal(3, probe.Translated.Count);
        Assert.All(probe.Translated, x => Assert.Single(x.Call.Previous!));
    }

    [Fact]
    public async Task ReRun_WithKeepEditedOff_StillCarriesTheHandAddedText()
    {
        // 고친 번역 지키기를 꺼도 손으로 넣은 글([새 글 넣기])은 다시 돌린 결과에 남음 (번역기 글이 아니라 새 번역이 대신할 것이 없음 — 사용자 결정 "넣은 글도 남김").
        // 번역기에는 전의 블록을 안 넘김 (고친 번역은 새 번역으로 덮임)
        using var t = new TempDir();
        using var probe = new Probe();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);
        s.TranslateKeepEdited = false;
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t)) await Run(first, src);
        var hand = new TextBlockInfo(34, 24, 56, 36, "", "손글", 12, false, "#000000", ManualRect: true, Added: true);
        var was = LetterSidecar.Load(outPath)!;
        (was with { Blocks = [.. was.Blocks, hand] }).Save(outPath);

        using (var second = Runner(s, t, probe)) await Run(second, src);

        Assert.Null(Assert.Single(probe.Translated).Call.Previous);
        var now = LetterSidecar.Load(outPath)!.Blocks;
        Assert.Equal(2, now.Count);
        Assert.Equal("아", now[0].Translation);
        Assert.False(now[0].Added);
        Assert.True(now[1].Added);
        Assert.Equal(("손글", 34, 24, 56, 36), (now[1].Translation, now[1].X1, now[1].Y1, now[1].X2, now[1].Y2));
    }

    [Fact]
    public async Task ReRun_WithKeepEditedOn_TheHandAddedTextTheTranslatorCarried_IsNotAddedAgain()
    {
        // 고친 번역 지키기를 켠 실행은 번역기가 전의 블록(previous)에서 손글을 옮김 — 러너가 한 번 더 붙이면 같은 글이 둘이 됨
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);
        Assert.True(s.TranslateKeepEdited);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t)) await Run(first, src);
        var hand = new TextBlockInfo(34, 24, 56, 36, "", "손글", 12, false, "#000000", ManualRect: true, Added: true);
        var was = LetterSidecar.Load(outPath)!;
        (was with { Blocks = [.. was.Blocks, hand] }).Save(outPath);

        using (var second = Runner(s, t))
        {
            var translate = second.TranslatePageOverride!;
            second.TranslatePageOverride = call =>
            {
                var tr = translate(call);
                return tr with { Blocks = TextBlockInfo.CarryAdded(tr.Blocks, call.Previous!, out _) };   // 번역기가 하는 일
            };
            await Run(second, src);
        }

        var now = LetterSidecar.Load(outPath)!.Blocks;
        Assert.Equal(2, now.Count);
        Assert.Equal(1, now.Count(b => b.Added));
    }

    [Fact]
    public async Task ReRun_WithKeepEditedOff_AndNoHandAddedText_KeepsOnlyTheFreshBlocks()
    {
        // 손으로 넣은 글이 없는 쪽은 전과 같음: 고친 번역은 새 번역으로 덮이고 블록이 늘지 않음
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);
        s.TranslateKeepEdited = false;
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t)) await Run(first, src);
        var was = LetterSidecar.Load(outPath)!;
        (was with { Blocks = [was.Blocks[0] with { Translation = "고친 글" }] }).Save(outPath);

        using (var second = Runner(s, t)) await Run(second, src);

        Assert.Equal("아", Assert.Single(LetterSidecar.Load(outPath)!.Blocks).Translation);
    }

    [Theory]
    [InlineData(true, "ko")]
    [InlineData(false, "ko")]   // 고친 번역 지키기를 꺼도: 손질 레이어의 원문은 늘 남음
    [InlineData(true, "en")]    // 목표 언어를 바꿔도
    public async Task ReRun_TextPutBackToTheSource_StaysTheSource(bool keepEdited, string target)
    {
        // 식자 탭에서 원문으로 되돌린 글: 되살린 원문은 손질 레이어에 남아 있으니 다시 돌려도 그 자리에 번역을 또 그리지 않음
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);
        s.TranslateKeepEdited = keepEdited;
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t)) await Run(first, src);
        var was = LetterSidecar.Load(outPath)!;
        (was with { Blocks = [was.Blocks[0] with { Hidden = true, KeptSource = true }] }).Save(outPath);
        using (var layer = new Mat(H, W, MatType.CV_8UC4, Scalar.All(0)))
        {
            layer.Rectangle(TextAt, new Scalar(10, 20, 30, 255), -1);
            RetouchSidecar.Save(outPath, src, layer);
        }
        s.TranslateTarget = target;

        using (var second = Runner(s, t)) await Run(second, src);

        var now = Assert.Single(LetterSidecar.Load(outPath)!.Blocks);
        Assert.True(now is { Hidden: true, KeptSource: true });
        using var result = ImgIo.Read(outPath, ImreadModes.Color);
        using var there = new Mat(result, TextAt);
        using var other = new Mat();
        Cv2.InRange(there, new Scalar(10, 20, 30), new Scalar(10, 20, 30), other);
        Assert.Equal(TextAt.Width * TextAt.Height, Cv2.CountNonZero(other));   // 글이 겹쳐 그려지지 않음
    }

    [Fact]
    public async Task ReRun_WithColorInAnotherSize_ShowsTheTranslationOfTheTextPutBack_AndSaysSo()
    {
        // 채색은 그림을 정한 크기로 키워 손질 레이어(되살린 원문)가 안 맞음 — 번역까지 숨긴 채면 그 자리가 빈 풍선이 됨
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t)) await Run(first, src);
        var was = LetterSidecar.Load(outPath)!;
        (was with { Blocks = [was.Blocks[0] with { Hidden = true, KeptSource = true }] }).Save(outPath);
        using (var layer = new Mat(H, W, MatType.CV_8UC4, Scalar.All(0)))
        {
            layer.Rectangle(TextAt, new Scalar(10, 20, 30, 255), -1);
            RetouchSidecar.Save(outPath, src, layer);
        }
        s.EnableAutoColor = true;
        var log = new ProgressLog();

        using (var second = Runner(s, t))
        {
            second.ColorizeOverride = work =>
            {
                using var small = ImgIo.Read(work);
                using var big = new Mat();
                Cv2.Resize(small, big, new Size(W * 3 / 2, H * 3 / 2));
                string colored = Path.ChangeExtension(work, null) + ".colored.png";
                ImgIo.Write(colored, big);
                return colored;
            };
            await second.RunAsync([src], log, CancellationToken.None);
        }

        var now = Assert.Single(LetterSidecar.Load(outPath)!.Blocks);
        Assert.False(now.Hidden || now.KeptSource);
        Assert.Contains("원문으로 되돌려 둔 글 1개", log.FinalOf(src).Warning);
    }

    [Fact]
    public void SetAside_ATextPutBackToTheSource_IsWorthKeeping()
    {
        // 번역 없이 돌린 쪽에 제목·효과음을 넣을 때 치워 둔 것을 지우면, 다음 번역이 되살린 원문 위에 겹쳐 그려짐
        using var t = new TempDir();
        string src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H), outPath = t.At("out", "01.png");
        Directory.CreateDirectory(Path.GetDirectoryName(LetterSidecar.JsonPathFor(outPath))!);
        var block = new TextBlockInfo(10, 10, 60, 60, "あ", "글", 12, false, "#000000", Machine: "글");
        void Aside(TextBlockInfo b)
        {
            new LetterSidecar(src, W, H, LetterSidecar.BasePathFor(outPath), [b], SrcLen: MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
            Assert.True(LetterSidecar.SetAside(outPath, src));
        }

        Aside(block);
        Assert.False(LetterSidecar.AsideCarries(outPath));
        Aside(block with { Hidden = true, KeptSource = true });
        Assert.True(LetterSidecar.AsideCarries(outPath));
    }

    [Fact]
    public async Task ReRun_WithKeepEditedOff_EarlierLetteringLockedWhileReading_GoesOnWithTheFreshTranslation()
    {
        // 고친 번역 지키기를 끈 실행은 전 식자 정보를 손글만 옮기려고 읽음 — 그때 쥐여 있어 못 읽어도 (백신·동기화) 그 장을 멈추지 않음 (전에도 이 설정에서는 안 읽고 새 번역으로 갔음).
        // 잠금은 검열을 지운 직후에 걸고 번역이 시작되면 놓음 (식자 걸음은 식자 정보를 새로 써야 함)
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var s = Settings(t, translate: true);
        s.TranslateKeepEdited = false;
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, detect: BarMask)) await Run(first, src);
        var log = new ProgressLog();
        FileStream? held = null;
        bool wasHeld = false;
        try
        {
            using var second = Runner(s, t, detect: BarMask);
            var repair = second.RepairOverride!;
            second.RepairOverride = (img, mask) =>
            {
                repair(img, mask);
                held = File.Open(LetterSidecar.JsonPathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None);
                wasHeld = true;
            };
            var translate = second.TranslatePageOverride!;
            second.TranslatePageOverride = call => { held?.Dispose(); held = null; return translate(call); };
            await second.RunAsync([src], log, CancellationToken.None);
        }
        finally { held?.Dispose(); }

        Assert.True(wasHeld);
        Assert.Null(log.FinalOf(src).Error);
        Assert.Equal("아", Assert.Single(LetterSidecar.Load(outPath)!.Blocks).Translation);
    }

    [Fact]
    public async Task EarlierLetteringThatIsLocked_StillFailsThePage_InsteadOfSavingWithoutTranslation()
    {
        // 번역 걸음이 전의 식자 정보(고친 글)를 읽으려는데 잠겨 있으면(백신·동기화) 그 장은 전처럼 실패다 — 번역 없이 저장하면 고친 글이 든 그 식자 정보를 치우거나 결과물과 어긋나게 둔다.
        // 잠금은 검열을 지운 직후에 건다 — 처음부터 잠겨 있으면 1차의 결과 자리 검사가 먼저 멈춰 번역 걸음까지 가지 않는다
        using var t = new TempDir();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true);
        using (var first = Runner(s, t, detect: BarMask)) await Run(first, pages);
        var outPath = PipelineRunner.OutputPathFor(s, pages[1]);
        var before = File.ReadAllBytes(outPath);
        var log = new ProgressLog();
        FileStream? held = null;
        try
        {
            using var second = Runner(s, t, detect: BarMask);
            var repair = second.RepairOverride!;
            int repaired = 0;
            second.RepairOverride = (img, mask) =>
            {
                repair(img, mask);
                if (++repaired == 2) held = File.Open(LetterSidecar.JsonPathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None);   // 둘째 쪽의 검열을 지운 직후
            };
            await second.RunAsync(pages, log, CancellationToken.None);
        }
        finally { held?.Dispose(); }

        Assert.NotNull(held);
        Assert.NotNull(log.FinalOf(pages[1]).Error);
        Assert.False(log.FinalOf(pages[1]).TranslateFailed);
        Assert.Equal(before, File.ReadAllBytes(outPath));
        Assert.NotNull(LetterSidecar.Load(outPath));
        Assert.Null(log.FinalOf(pages[2]).Error);
    }

    // ── 한쪽을 끄고 다시 돌려도 다른 쪽의 옛 기록이 남지 않는다 ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoredMaskReused_WithoutReview_RefreshesThePageKeptForRedo_ToTheManuscript(bool translateNow)
    {
        // 옛 실행(번역이 먼저 돌던 때)이 남긴 검열 제거 전 원고(pre)는 글을 지운 그림이다. 저장된 마스크를 다시 쓰는 길은 검토 흐름일 때만 pre를 갱신했다 —
        // 검토를 끄고 다시 돌리면 pre가 지난 실행의 것으로 남았다. 이제 pre는 늘 원고다(번역을 켜든 끄든)
        using var t = new TempDir();
        var s = Settings(t, translate: translateNow, review: false);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var mask = RectMask(W, H, BarAt))
        using (var oldPre = ErasedPage(src))
            MaskSidecar.Write(outPath, src, mask, null, oldPre, "감지", skip: true, edited: false, confirmed: true);

        using (var runner = Runner(s, t)) await Run(runner, src);

        using var page = ImgIo.Read(src);
        using var pre = ImgIo.Read(MaskSidecar.PrePathFor(outPath));
        AssertSamePixels(page, pre);
    }

    [Theory]
    [InlineData(false)]   // 번역을 끄고 다시 돌렸다(결과물 = 원고 그대로)
    [InlineData(true)]    // 번역은 켰지만 이번에는 글이 없었다(결과물 = 다시 인코딩한 그림)
    public async Task RunThatLettersNothing_SetsTheEarlierLetteringAside_AndTheNextTranslatedRunGetsItBack(bool translateButNoText)
    {
        // 식자 없이 새 결과물을 쓴 뒤에도 옛 식자 정보가 남아 있으면 결과 창이 없는 글을 보여 주고, [지우기]가 옛 번역을 글이 안 지워진 그림 위에 식자한다.
        // 지우지는 않는다(손으로 고친 번역이 들어 있다) — 옆으로 치워 두고, 다음에 번역을 켜고 돌릴 때 '전의 블록'으로 넘긴다
        using var t = new TempDir();
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var on = Settings(t, translate: true);
        var outPath = PipelineRunner.OutputPathFor(on, src);
        using (var first = Runner(on, t)) await Run(first, src);
        Assert.NotNull(LetterSidecar.Load(outPath));

        using (var second = Runner(translateButNoText ? on : Settings(t, translate: false), t, withBlock: false)) await Run(second, src);

        Assert.Null(LetterSidecar.LoadRecord(outPath));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.True(File.Exists(LetterSidecar.AsidePathFor(outPath)));

        using var probe = new Probe();
        using (var third = Runner(on, t, probe)) await Run(third, src);

        Assert.Equal("아", Assert.Single(Assert.Single(probe.Translated).Call.Previous!).Translation);   // 치워 둔 글이 '전의 블록'으로 넘어왔다
        Assert.NotNull(LetterSidecar.Load(outPath));
        Assert.False(File.Exists(LetterSidecar.AsidePathFor(outPath)));     // 새 식자 정보가 생겼으니 치워 둔 것은 지운다
    }

    [Fact]
    public void SetAside_LeavesAnotherManuscriptsLetteringAlone()
    {
        using var t = new TempDir();
        var s = Settings(t, translate: true);
        var mine = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var other = WriteImageFile(t.At("vol2", "01.png"), seed: 2, width: W + 30, height: H);   // 이름만 같은 다른 원고(길이가 다르다)
        var outPath = PipelineRunner.OutputPathFor(s, mine);
        Directory.CreateDirectory(Path.GetDirectoryName(LetterSidecar.BasePathFor(outPath))!);
        using (var baseImg = ColorImage(W + 30, H, seed: 5)) ImgIo.Write(LetterSidecar.BasePathFor(outPath), baseImg);
        new LetterSidecar(other, W + 30, H, LetterSidecar.BasePathFor(outPath), [new TextBlockInfo(5, 5, 50, 30, "あ", "아", 12, false, "#000000")], MaskSidecar.LengthOf(other)).Save(outPath);

        Assert.False(LetterSidecar.SetAside(outPath, mine));

        Assert.NotNull(LetterSidecar.LoadRecord(outPath));
        Assert.True(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.False(File.Exists(LetterSidecar.AsidePathFor(outPath)));
    }

    // ── 다시 렌더링(결과 창 [지우기]·묶음): 검열을 다시 지운 그림에서 글을 다시 지운다 — 번역은 다시 하지 않는다 ──

    /// <summary>끝난 장의 자리를 손으로 짓는다: 저장 마스크(<see cref="BarAt"/>) + 검열 제거 전 원고 + 식자 전 원고 + 식자 정보(<paramref name="blocks"/>).</summary>
    private static string Result(AppSettings s, string src, Mat pre, Mat baseImg, bool? colorized = null, bool skip = false, params TextBlockInfo[] blocks)
    {
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var mask = RectMask(W, H, BarAt))
            MaskSidecar.Write(outPath, src, mask, null, pre, "감지", skip: skip, edited: false, confirmed: true, colorized: colorized);
        ImgIo.Write(LetterSidecar.BasePathFor(outPath), baseImg);
        new LetterSidecar(src, W, H, LetterSidecar.BasePathFor(outPath), [.. blocks], MaskSidecar.LengthOf(src)).Save(outPath);
        ImgIo.Write(outPath, baseImg);
        return outPath;
    }

    [Fact]
    public async Task Redo_OfAPageTranslatedAfterCensorRemoval_RemovesTheCensor_ThenErasesTheTextAgain_WithoutTranslating()
    {
        using var t = new TempDir();
        var s = Settings(t, translate: true, review: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, detect: BarMask))
        {
            first.PageWaiting += pg => first.ConfirmPage(pg.File);
            await Run(first, src);
        }
        var made = LetterSidecar.Load(outPath)!;
        (made with { Blocks = [made.Blocks[0] with { Translation = "고침" }] }).Save(outPath);   // 사용자가 번역 글을 고쳤다

        using var probe = new Probe();
        using (var again = Runner(s, t, probe))
            await again.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        using var page = ImgIo.Read(src);
        AssertSamePixels(page, Assert.Single(probe.Removed).Img);   // 검열은 원고(pre)에서 다시 지운다
        var (seen, call) = Assert.Single(probe.Translated);
        Assert.True(call.EraseOnly);                                 // 번역은 다시 하지 않는다 — 글만 다시 지운다
        AssertFilled(seen, BarAt, Repaired);                         // 검열을 지운 그림에서
        AssertSameAt(page, seen, TextAt);
        Assert.Equal("고침", Assert.Single(LetterSidecar.Load(outPath)!.Blocks).Translation);   // 식자는 식자 정보의 글로
        using var baseImg = ImgIo.Read(LetterSidecar.BasePathFor(outPath));
        AssertFilled(baseImg, BarAt, Repaired);
        AssertFilled(baseImg, TextAt, Scalar.White);
    }

    [Fact]
    public async Task Redo_OfAPageWithNoCensorToRemove_StillErasesTheTextAgain()
    {
        // '검열 없음'으로 표시한 장: 복원은 돌지 않지만 pre에는 원문 글이 있다 — 글을 다시 지우지 않으면 번역이 원문 위에 식자된다
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: page, baseImg: erased, skip: true, blocks: Lettered());

        using (var runner = Runner(s, t, probe))
            await runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        Assert.Empty(probe.Removed);
        Assert.True(Assert.Single(probe.Translated).Call.EraseOnly);
        using var baseImg = ImgIo.Read(LetterSidecar.BasePathFor(outPath));
        AssertFilled(baseImg, TextAt, Scalar.White);
    }

    [Fact]
    public async Task Redo_WithoutTheTextModels_StopsBeforeRemovingTheCensor_AndLeavesTheResult()
    {
        // 글을 다시 지울 모델(글자 감지·읽기·LaMa)이 없으면 원문 위에 식자하지 않고 멈춘다 — 검열을 지우기 전에(재생성은 장마다 몇 분이다)
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: page, baseImg: erased, blocks: Lettered());
        var before = File.ReadAllBytes(outPath);

        using (var runner = Runner(s, t, probe))
        {
            runner.TranslatePageOverride = null;   // 진짜 길 — 이 시험의 런타임 폴더에는 번역 모델이 없다
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly));
        }

        Assert.Empty(probe.Removed);
        Assert.Equal(before, File.ReadAllBytes(outPath));
        Assert.NotNull(LetterSidecar.Load(outPath));
    }

    // ── 원본 언어 '자동': 글을 다시 지울 때는 그 장을 읽었던 언어로 (식자 정보의 원문으로 가림) ──

    [Theory]
    [InlineData("auto", "你在干什么啊", "zh")]
    [InlineData("auto", "なにしてるの", "ja")]
    [InlineData("auto", "ABC", null)]            // 못 가리면 그대로 (엔진이 일본어로 읽음)
    [InlineData("zh", "你在干什么啊", null)]     // 직접 고른 설정은 전과 같음
    public async Task Redo_AutoSource_ErasesAgainInTheLanguageThePageWasReadIn(string source, string read, string? expected)
    {
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        s.TranslateSource = source;
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: page, baseImg: erased, skip: true, blocks: Lettered() with { SourceText = read });

        using (var runner = Runner(s, t, probe))
            await runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        var call = Assert.Single(probe.Translated).Call;
        Assert.True(call.EraseOnly);
        Assert.Equal(expected, call.Source);
    }

    [Fact]
    public async Task Redo_AutoSource_NeedsTheModelsOfTheLanguageThePageWasReadIn()
    {
        // 일본어 엔진의 모델만 있는 PC에서 중국어로 읽었던 장: 일본어 엔진으로 조용히 지우지 않고 검열을 지우기 전에 멈춤
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        s.TranslateSource = "auto";
        foreach (var file in new[] { NekoManga.Core.Engine.TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(NarOcr.Files))
            WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", file), 64);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: page, baseImg: erased, blocks: Lettered() with { SourceText = "你在干什么啊" });

        using (var runner = Runner(s, t, probe))
        {
            runner.TranslatePageOverride = null;
            var ex = await Assert.ThrowsAsync<FileNotFoundException>(() =>
                runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly));
            Assert.Equal(PipelineRunner.EraseAgainNeedsModels, ex.Message);
        }

        Assert.Empty(probe.Removed);
    }

    [Fact]
    public async Task Redo_AutoSource_ErasesWithTheEngineOfTheLanguageThePageWasReadIn()
    {
        // 중국어로 읽었던 장: 중국어용 엔진의 모델만 있으면 다시 지우러 감 (고른 일본어 엔진의 모델이 없어도) — 가짜 모델이라 지우다 실패함
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        s.TranslateSource = "auto";
        foreach (var file in new[] { NekoManga.Core.Engine.TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(PpOcr.Files))
            WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", file), 64);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: page, baseImg: erased, skip: true, blocks: Lettered() with { SourceText = "你在干什么啊" });

        using var runner = Runner(s, t, probe);
        runner.TranslatePageOverride = null;
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly));

        Assert.IsNotType<FileNotFoundException>(ex);
    }

    [Fact]
    public async Task Redo_WarnsWhenLetteredTextWasNotFoundToErase()
    {
        // 글을 다시 지우다 식자 정보의 블록 가운데 제 원문을 못 찾은 것이 있으면(검열을 다시 지운 그림에서 글이 달리 잡혔다) 그 장의 경고로 남긴다 — 말없이 원문 위에 식자하지 않는다
        using var t = new TempDir();
        var s = Settings(t, translate: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: page, baseImg: erased, blocks: Lettered());
        var log = new ProgressLog();

        using (var runner = Runner(s, t))
        {
            var stub = runner.TranslatePageOverride!;
            runner.TranslatePageOverride = call => stub(call) with { Unmatched = 2 };
            await runner.RedoPageAsync(src, log, CancellationToken.None, outPath, DecensorOnly);
        }

        var last = log.FinalOf(src);
        Assert.Null(last.Error);
        Assert.Contains("⚠", last.Stage);
        Assert.Contains("2", last.Stage);
    }

    [Fact]
    public async Task RedoOfSeveralPages_ErasesAgainOnlyWhereThePageKeptForRedoIsTheManuscript()
    {
        // 묶음 다시 렌더링: 번역이 먼저 돌던 때의 장(pre = 글 지운 그림)과 그 뒤의 장(pre = 원고)이 섞여 있어도 장마다 가린다
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        var older = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var newer = WriteImageFile(t.At("vol1", "02.png"), seed: 2, width: W, height: H);
        using var olderErased = ErasedPage(older);
        using var newerPage = ImgIo.Read(newer);
        using var newerErased = ErasedPage(newer);
        var olderOut = Result(s, older, pre: olderErased, baseImg: olderErased, blocks: Lettered());
        var newerOut = Result(s, newer, pre: newerPage, baseImg: newerErased, blocks: Lettered());

        using (var runner = Runner(s, t, probe))
        {
            var (done, failed) = await runner.RedoPagesAsync([(older, olderOut), (newer, newerOut)], new ProgressLog(), CancellationToken.None, DecensorOnly);
            Assert.Equal((2, 0), (done, failed));
        }

        var (seen, call) = Assert.Single(probe.Translated);
        Assert.True(call.EraseOnly);
        AssertSameAt(newerPage, seen, TextAt);   // 다시 지운 것은 둘째 장이다(그 장의 원문이 남아 있던 그림)
    }

    [Fact]
    public async Task Redo_OfAnOlderResult_WhosePageKeptForRedoIsAlreadyTextErased_DoesNotEraseAgain()
    {
        // 번역이 먼저 돌던 때의 결과: pre가 이미 글을 지운 그림이다 — 다시 지울 것이 없다(전과 같이 돈다, 번역 모델이 없어도)
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var erased = ErasedPage(src);
        var outPath = Result(s, src, pre: erased, baseImg: erased, blocks: Lettered());

        using (var runner = Runner(s, t, probe))
            await runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        Assert.Empty(probe.Translated);
        AssertSamePixels(erased, Assert.Single(probe.Removed).Img);
    }

    [Fact]
    public async Task Redo_ThatStartsFromTheColoredPage_DoesNotEraseAgain()
    {
        // 채색된 장의 [지우기]는 채색 뒤 그림(base — 이미 글을 지운 그림)에서 시작한다. 그 그림이 원고와 같아 보여도 다시 지우지 않는다
        // (여기서는 일부러 원고와 같은 그림을 '채색 뒤 그림'으로 둔다 — 그림을 견주는 판정에 맡기면 다시 지우게 되는 경우)
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        var outPath = Result(s, src, pre: page, baseImg: page, colorized: true, blocks: Lettered());

        using (var runner = Runner(s, t, probe))
            await runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        Assert.Empty(probe.Translated);
        AssertSamePixels(page, Assert.Single(probe.Removed).Img);
    }

    [Fact]
    public async Task Redo_OfAPageWithNothingLettered_DoesNotEraseAgain()
    {
        using var t = new TempDir();
        using var probe = new Probe();
        var s = Settings(t, translate: true);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        var outPath = Result(s, src, pre: page, baseImg: page);

        using (var runner = Runner(s, t, probe))
            await runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        Assert.Empty(probe.Translated);
    }

    [Fact]
    public async Task RedoOfAPage_DoesNotSetItsLetteringAside()
    {
        // 치우는 것은 원고에서 새로 돌린 실행뿐이다 — 다시 렌더링은 그 장의 식자 정보로 도는 길이라, 블록이 없는 식자 정보라도 건드리지 않는다
        using var t = new TempDir();
        var s = Settings(t, translate: false);
        var src = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        var outPath = Result(s, src, pre: page, baseImg: page, skip: true);

        using (var runner = Runner(s, t))
            await runner.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, DecensorOnly);

        Assert.NotNull(LetterSidecar.LoadRecord(outPath));
        Assert.False(File.Exists(LetterSidecar.AsidePathFor(outPath)));
    }

    // ── 검열 제거 전 원고(pre)에 원문 글이 남아 있는가 — 원고와 견줘 가린다 ──

    [Fact]
    public void PreHoldsSourceText_WhenItIsTheManuscript()
    {
        using var t = new TempDir();
        var src = WriteImageFile(t.At("01.png"), seed: 1, width: W, height: H);
        using var page = ImgIo.Read(src);
        ImgIo.Write(t.At("same.png"), page);
        using var drifted = new Mat();
        Cv2.Add(page, new Scalar(2, 2, 2), drifted);   // 디코더가 바뀌어 값이 조금 달라진 정도는 같은 그림이다
        ImgIo.Write(t.At("drifted.png"), drifted);

        Assert.True(PipelineRunner.PreHoldsSourceText(t.At("same.png"), src));
        Assert.True(PipelineRunner.PreHoldsSourceText(t.At("drifted.png"), src));
    }

    [Fact]
    public void PreHoldsSourceText_NotWhenTheTextWasAlreadyErased()
    {
        using var t = new TempDir();
        var src = WriteImageFile(t.At("01.png"), seed: 1, width: W, height: H);
        using var erased = ErasedPage(src);
        ImgIo.Write(t.At("pre.png"), erased);

        Assert.False(PipelineRunner.PreHoldsSourceText(t.At("pre.png"), src));
    }

    [Fact]
    public void PreHoldsSourceText_IsAssumed_WhenTheManuscriptCannotBeCompared()
    {
        // 원고가 없거나 크기가 다르면 견줄 수 없다 — 다시 지우는 쪽이 안전하다(이미 지운 그림에서는 지울 글이 없다. 안 지우면 원문 위에 식자된다)
        using var t = new TempDir();
        var src = WriteImageFile(t.At("01.png"), seed: 1, width: W, height: H);
        using var erased = ErasedPage(src);
        ImgIo.Write(t.At("pre.png"), erased);
        var wider = WriteImageFile(t.At("wider.png"), seed: 1, width: W + 8, height: H);

        Assert.True(PipelineRunner.PreHoldsSourceText(t.At("pre.png"), t.At("gone.png")));
        Assert.True(PipelineRunner.PreHoldsSourceText(t.At("pre.png"), wider));
    }
}
