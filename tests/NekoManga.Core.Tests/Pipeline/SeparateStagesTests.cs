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

    // ── 다음 쪽 미리 읽기: 그 쪽이 원고 그대로 번역으로 간다는 것이 정해졌을 때만 ──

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

    [Fact]
    public async Task NextPage_IsNotReadAhead_BeforeItsCensorScan()
    {
        // 검토 없이 쪽마다 감지 → 복원 → 번역을 이어 도는 흐름: 앞 쪽을 번역할 때 다음 쪽은 아직 감지 전이다 — 검열을 지운 그림에서 번역할지 원고에서 할지 모른다
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);

        using (var runner = Runner(Settings(t, translate: true), t, probe)) await Run(runner, pages);

        Assert.Equal(new string?[] { null, null, null }, NextOf(probe));
    }

    [Fact]
    public async Task NextPage_IsReadAhead_OnlyIfItHasNoCensorToRemove()
    {
        // 검토 창 방식: 모든 쪽의 감지가 끝난 뒤에 2차가 돈다 — 둘째 쪽만 검열이 있다(그 쪽은 검열을 지운 그림에서 번역하니 원고를 미리 읽어 봐야 버린다)
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        var s = Settings(t, translate: true, review: true); s.DecensorReviewMode = "Window";
        int scanned = 0;
        using var runner = Runner(s, t, probe, img => ++scanned == 2 ? BarMask(img) : null);
        runner.ReviewMasks = (_, _) => Task.FromResult(true);

        await Run(runner, pages);

        Assert.Equal(new string?[] { null, pages[2], null }, NextOf(probe));
    }

    [Fact]
    public async Task PageConfirmedLate_IsTranslatedAsItsOwnPlaceInTheBook_AndAFinishedNextPageIsNotReadAhead()
    {
        // 쪽마다 검토: 검열이 잡힌 첫 쪽은 검토를 기다리고, 깨끗한 둘째·셋째 쪽이 먼저 번역된다 — 번역은 쪽 차례대로 돌지 않는다.
        // 번역 쪽에는 부른 순서가 아니라 그 쪽의 차례를 알려 준다(앞 쪽 문맥을 차례가 앞인 쪽에서 고른다). 이미 끝난 다음 쪽은 미리 읽으라고 알리지 않는다(읽어 봐야 버린다)
        using var t = new TempDir();
        using var probe = new Probe();
        var pages = ThreePages(t);
        int scanned = 0, translated = 0;
        var twoDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runner = Runner(Settings(t, translate: true, review: true), t, probe, img => ++scanned == 1 ? BarMask(img) : null);
        var stub = runner.TranslatePageOverride!;
        runner.TranslatePageOverride = call =>
        {
            var done = stub(call);
            if (Interlocked.Increment(ref translated) == 2) twoDone.TrySetResult();
            return done;
        };
        runner.PageWaiting += pg => _ = twoDone.Task.ContinueWith(_ => runner.ConfirmPage(pg.File));

        await Run(runner, pages).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { 1, 2, 0 }, probe.Translated.Select(x => x.Call.Order));
        // 늦게 번역한 첫 쪽의 '다음 쪽'(둘째 쪽)은 벌써 끝났다. (둘째 쪽을 번역할 때 셋째 쪽을 알렸는지는 그때 셋째 쪽의 감지가 끝났느냐에 달려 있어 여기서 보지 않는다)
        Assert.Null(probe.Translated[^1].Call.Next);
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

    [Fact]
    public async Task UserCancelDuringTranslation_StillStopsTheJob_AndWritesNothingForThatPage()
    {
        // 번역 실패로 넘기는 것은 번역기의 실패뿐이다 — 사용자의 [멈추기]는 전처럼 작업 전체를 멈춘다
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

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(pages, new ProgressLog(), cts.Token));

        Assert.False(File.Exists(PipelineRunner.OutputPathFor(s, pages[1])));
        Assert.False(File.Exists(PipelineRunner.OutputPathFor(s, pages[2])));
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
