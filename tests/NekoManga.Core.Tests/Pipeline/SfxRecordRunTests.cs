using System.Text.Json;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using NekoManga.Core.Runtime;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>러너의 효과음 Carrot 방식 (2026-12-12 A3): 쪽마다 원고로 효과음 자리를 찾아(Koharu) 기록 판 3에 바로 쓰고, 그 자리를 번역 부름에 넘김.
/// 기록이 있으면 다시 안 찾음('효과음 다시 찾기'만 새로), Koharu 실패는 번역 실패 길. Koharu·번역 단계는 대역으로 — 모델 없이 러너만 봄</summary>
public class SfxRecordRunTests
{
    private const int W = 60, H = 40;
    private static readonly Rect TextAt = new(10, 8, 20, 12);
    private static readonly Rect BarAt = new(35, 25, 15, 6);
    private static readonly Scalar Repaired = new(128, 128, 128);

    private static AppSettings Settings(TempDir t, string mode, bool decensor = true, bool review = false)
    {
        var s = new AppSettings
        {
            EnableTranslate = true, EnableDecensor = decensor, EnableAutoColor = false, DecensorMode = "Basic",
            DecensorReview = review, DecensorReviewMode = "PerPage", ReuseStoredMasks = true, CollectCorrections = false, OnnxGpu = "Off",
            RuntimeRoot = t.At("runtime"), OutputRoot = "", TranslateTarget = "ko", SfxMode = mode,
        };
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", KoharuLayout.ModelFile), 64);   // 받기를 건너뛰게 (찾기는 대역)
        return s;
    }

    private static TextBlockInfo Lettered() => new(TextAt.X, TextAt.Y, TextAt.Right, TextAt.Bottom, "あ", "아", 12, false, "#000000");

    /// <summary>효과음 영역 하나 (쪽 px [40, 2, 55, 20] — 대사와 안 겹침)</summary>
    private static KoharuManifest Found(double x1 = 40, double y1 = 2, double x2 = 55, double y2 = 20) =>
        new(W, H, [new KoharuRegion(1, "FX001", [x1, y1, x2, y2], 0.87, null, ["F002"])], 0, 0, 0);

    /// <summary>Koharu 대역 — 불린 수와 받은 그림의 막대·글 자리 픽셀을 적음</summary>
    private sealed class KoharuStub(Func<Mat, KoharuManifest>? make = null)
    {
        public int Calls;
        public Vec3b BarPixel, TextPixel;
        public KoharuManifest Invoke(Mat page)
        {
            Calls++;
            BarPixel = page.At<Vec3b>(BarAt.Y + 2, BarAt.X + 2);
            TextPixel = page.At<Vec3b>(TextAt.Y + 2, TextAt.X + 2);
            return (make ?? (_ => Found()))(page);
        }
    }

    /// <summary>번역 단계 대역 — 글 자리를 흰색으로 지운 그림을 쓰고 블록을 돌려줌, 부름과 그때 기록이 있었는지를 적음</summary>
    private sealed class TranslateStub
    {
        public readonly List<PipelineRunner.TranslateCall> Calls = [];
        public IReadOnlyList<TextBlockInfo> Blocks = [Lettered()];
        public Exception? Throw;
        public string? RecordPath;
        public bool RecordExisted;
        public PageTranslation Invoke(PipelineRunner.TranslateCall call)
        {
            Calls.Add(call);
            if (RecordPath != null) RecordExisted = File.Exists(RecordPath);
            if (Throw != null) throw Throw;
            using var img = ImgIo.Read(call.Work);
            Cv2.Rectangle(img, TextAt, Scalar.White, -1);
            Directory.CreateDirectory(call.WorkDir);
            var path = Path.Combine(call.WorkDir, call.Key + ".inpainted.png");
            ImgIo.Write(path, img);
            return new PageTranslation(path, Blocks, Width: img.Width, Height: img.Height);
        }
    }

    private static Mat BarMask(Mat page) => RectMask(page.Width, page.Height, BarAt);

    private static PipelineRunner Runner(AppSettings s, TempDir t, KoharuStub koharu, TranslateStub tr, Func<Mat, Mat?>? detect = null) =>
        new(s)
        {
            WorkRootOverride = t.At("work"),
            DetectorOverride = (img, exclude) => detect?.Invoke(img),
            RepairOverride = (img, mask) => img.SetTo(Repaired, mask),
            TranslatePageOverride = tr.Invoke,
            KoharuOverride = koharu.Invoke,
        };

    private static async Task<ProgressLog> Run(PipelineRunner runner, string src)
    {
        var log = new ProgressLog();
        await runner.RunAsync([src], log, CancellationToken.None);
        Assert.Null(log.FinalOf(src).Error);
        return log;
    }

    private static async Task<ProgressLog> RunAllowingFailure(PipelineRunner runner, string src)
    {
        var log = new ProgressLog();
        await runner.RunAsync([src], log, CancellationToken.None);
        return log;
    }

    private static string Page(TempDir t) => WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);

    private static string RecordOf(string outPath) => SfxSidecar.JsonPathFor(outPath);

    private static string Json(SfxSidecar? r) => JsonSerializer.Serialize(r);

    private static Rect2d Norm(double x1, double y1, double x2, double y2) => SfxBox.FromPixels(x1, y1, x2, y2, W, H).ToRect2d();

    private static string[] NekoNames(string outPath) =>
        [.. FilesUnder(Path.Combine(Path.GetDirectoryName(outPath)!, ".neko")).Select(f => Path.GetFileName(f)).Order()];

    private static Vec3b PixelOf(string file, Rect at)
    {
        using var img = ImgIo.Read(file);
        return img.At<Vec3b>(at.Y + 2, at.X + 2);
    }

    [Fact]
    public async Task ReviewJob_FindsEffectsOnTheOriginal_WritesRecord_PassesRegions()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var koharu = new KoharuStub();
        var tr = new TranslateStub();

        using (var runner = Runner(s, t, koharu, tr, BarMask)) await Run(runner, src);

        Assert.Equal(1, koharu.Calls);
        // 원고를 봄 — 검열 자리가 복원 그림(128)이 아니고 글 자리가 지워지지 않음
        var barSrc = PixelOf(src, BarAt);
        Assert.NotEqual(new Vec3b(128, 128, 128), barSrc);
        Assert.Equal(barSrc, koharu.BarPixel);
        Assert.Equal(PixelOf(src, TextAt), koharu.TextPixel);
        Assert.Equal(Json(SfxSidecar.Detected(Found(), src, null)), Json(SfxSidecar.Load(outPath, src)));
        Assert.Equal(new[] { Norm(40, 2, 55, 20) }, Assert.Single(tr.Calls).Sfx);
    }

    [Theory]
    [InlineData("Keep", true)]
    [InlineData("Replace", true)]
    [InlineData("Review", false)]   // '대사처럼'에 남은 옛 값
    public async Task OtherModes_DoNotFindEffects_PassNoRegions(string mode, bool bubbleOnly)
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, mode);
        s.TranslateBubbleOnly = bubbleOnly;
        var koharu = new KoharuStub();
        var tr = new TranslateStub();

        using (var runner = Runner(s, t, koharu, tr)) await Run(runner, src);

        Assert.Equal(0, koharu.Calls);
        Assert.Null(Assert.Single(tr.Calls).Sfx);
        Assert.False(File.Exists(RecordOf(PipelineRunner.OutputPathFor(s, src))));
    }

    [Theory]
    [InlineData(true)]    // 검열 제거 + 번역 (두 단계)
    [InlineData(false)]   // 번역만
    public async Task RegionsOnlyRecord_ResultsSameAsKeep(bool decensor)
    {
        // 대역 번역 결과가 같으면 결과물·식자 전 원고·식자 정보는 Keep과 바이트까지 같고 .neko의 차이는 기록 하나
        using var tk = new TempDir();
        using var tr = new TempDir();
        string srcK = Page(tk), srcR = Page(tr);
        var keep = Settings(tk, "Keep", decensor);
        var review = Settings(tr, "Review", decensor);
        string outK = PipelineRunner.OutputPathFor(keep, srcK), outR = PipelineRunner.OutputPathFor(review, srcR);

        using (var runner = Runner(keep, tk, new KoharuStub(), new TranslateStub(), BarMask)) await Run(runner, srcK);
        using (var runner = Runner(review, tr, new KoharuStub(), new TranslateStub(), BarMask)) await Run(runner, srcR);

        Assert.Equal(File.ReadAllBytes(outK), File.ReadAllBytes(outR));
        Assert.Equal(File.ReadAllBytes(LetterSidecar.BasePathFor(outK)), File.ReadAllBytes(LetterSidecar.BasePathFor(outR)));
        var (lk, lr) = (LetterSidecar.Load(outK)!, LetterSidecar.Load(outR)!);
        Assert.Equal(lk.Blocks, lr.Blocks);
        Assert.Equal((lk.SrcW, lk.SrcH, lk.SrcLen, lk.Target, lk.CommonSize), (lr.SrcW, lr.SrcH, lr.SrcLen, lr.Target, lr.CommonSize));
        Assert.Equal(NekoNames(outK).Append("01.sfx.json").Order(), NekoNames(outR));
    }

    private static readonly DateTime At = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task RecordExists_KoharuNotRun_SplitUsesTheRecord()
    {
        // 기록이 있는 쪽은 다시 찾지 않고 그 자리로 가름 — 고친 상자·손 상자는 넣고 삭제한 것은 뺌 (detect-23)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with
        {
            Regions = [new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9), new SfxRegion("FX002", new SfxBox(500, 500, 100, 100), 0.8)],
            RegionOverrides = [new("FX001", new SfxBox(120, 100, 100, 100), At)],
            ManualRegions = [new("manual-a", new SfxBox(800, 0, 100, 100), At)],
            DismissedRegionIds = ["FX002"],
        });
        var before = File.ReadAllBytes(RecordOf(outPath));
        var koharu = new KoharuStub();
        var tr = new TranslateStub();

        using (var runner = Runner(s, t, koharu, tr)) await Run(runner, src);

        Assert.Equal(0, koharu.Calls);
        Assert.Equal(new[] { new Rect2d(120, 100, 100, 100), new Rect2d(800, 0, 100, 100) }, Assert.Single(tr.Calls).Sfx);
        Assert.Equal(before, File.ReadAllBytes(RecordOf(outPath)));
    }

    [Fact]
    public async Task RecordWithOnlyDrawnBoxes_StillFindsEffects_KeepsTheBoxes()
    {
        // 효과음 창에서 상자만 그려 둔 쪽(자리를 찾은 적 없음)은 번역 때 찾고, 그린 상자와 결정은 남김
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Directory.CreateDirectory(Path.GetDirectoryName(RecordOf(outPath))!);
        SfxSidecar.Write(outPath, SfxSidecar.Undetected(src) with
        {
            ManualRegions = [new SfxManualRegion("manual-1a2b3c4d", new SfxBox(700, 700, 100, 50), At)],
            DismissedRegionIds = ["manual-0000aaaa"],
        });
        var koharu = new KoharuStub();

        using (var runner = Runner(s, t, koharu, new TranslateStub())) await Run(runner, src);

        Assert.Equal(1, koharu.Calls);
        var record = SfxSidecar.Load(outPath, src)!;
        Assert.True(record.EffectsFound);
        Assert.Equal(["FX001"], record.Regions.Select(g => g.Id));
        Assert.Equal(["manual-1a2b3c4d"], record.ManualRegions.Select(m => m.Id));
        Assert.Equal(["manual-0000aaaa"], record.DismissedRegionIds);

        using (var again = Runner(s, t, koharu, new TranslateStub())) await Run(again, src);
        Assert.Equal(1, koharu.Calls);   // 찾은 뒤로는 다시 안 찾음
    }

    [Fact]
    public async Task NextPage_EffectsAreFoundWhileThisPageTranslates()
    {
        using var t = new TempDir();
        var first = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var second = WriteImageFile(t.At("vol1", "02.png"), seed: 2, width: W, height: H);
        var s = Settings(t, "Review", decensor: false);
        var koharu = new KoharuStub();
        var tr = new TranslateStub();
        using var secondFound = new ManualResetEventSlim();
        int found = 0;
        bool? ahead = null;
        using (var runner = Runner(s, t, koharu, tr))
        {
            runner.KoharuOverride = page =>
            {
                var manifest = koharu.Invoke(page);
                if (Interlocked.Increment(ref found) == 2) secondFound.Set();
                return manifest;
            };
            runner.TranslatePageOverride = call =>
            {
                // 첫 쪽을 번역하는 사이 둘째 쪽의 자리 찾기가 끝나는지
                ahead ??= secondFound.Wait(TimeSpan.FromSeconds(10));
                return tr.Invoke(call);
            };
            var log = new ProgressLog();
            await runner.RunAsync([first, second], log, CancellationToken.None);
            Assert.Null(log.FinalOf(first).Error);
            Assert.Null(log.FinalOf(second).Error);
        }

        Assert.True(ahead);
        Assert.Equal(2, koharu.Calls);   // 미리 찾은 것을 그대로 씀 (다시 안 찾음)
        Assert.True(SfxSidecar.Load(PipelineRunner.OutputPathFor(s, first), first)!.EffectsFound);
        Assert.True(SfxSidecar.Load(PipelineRunner.OutputPathFor(s, second), second)!.EffectsFound);
    }

    [Fact]
    public async Task NextPage_WithARecord_IsNotFoundAhead()
    {
        using var t = new TempDir();
        var first = WriteImageFile(t.At("vol1", "01.png"), seed: 1, width: W, height: H);
        var second = WriteImageFile(t.At("vol1", "02.png"), seed: 2, width: W, height: H);
        var s = Settings(t, "Review", decensor: false);
        var koharu = new KoharuStub();
        using (var runner = Runner(s, t, koharu, new TranslateStub())) await runner.RunAsync([first, second], new ProgressLog(), CancellationToken.None);
        Assert.Equal(2, koharu.Calls);

        using (var again = Runner(s, t, koharu, new TranslateStub())) await again.RunAsync([first, second], new ProgressLog(), CancellationToken.None);

        Assert.Equal(2, koharu.Calls);
    }

    [Fact]
    public async Task Refind_RebuildsFromFX001_ClearsDecisions_KeepsErasePatches()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        s.SfxRefind = true;
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var old = SfxSidecar.For(src) with
        {
            Regions = [new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9), new SfxRegion("FX002", new SfxBox(500, 500, 100, 100), 0.8)],
            RegionOverrides = [new("FX001", new SfxBox(120, 100, 100, 100), At)],
            ManualRegions = [new("manual-a", new SfxBox(800, 0, 100, 100), At)],
            ResolvedRegions = [new("FX002", "b1", At)],
            DismissedRegionIds = ["FX001"],
            Blocks = [new SfxBlock("b1", "FX002", new SfxBox(500, 500, 100, 100), "ドン", "쾅")],
            ErasePatches = [new SfxErasePatch("e1", 1, 1, 5, 5, W, H)],
        };
        SfxSidecar.Write(outPath, old);
        var koharu = new KoharuStub(_ => Found(0, 0, 30, 40));
        var tr = new TranslateStub();

        using (var runner = Runner(s, t, koharu, tr)) await Run(runner, src);

        Assert.Equal(1, koharu.Calls);
        Assert.Equal(Json(SfxSidecar.Detected(Found(0, 0, 30, 40), src, old)), Json(SfxSidecar.Load(outPath, src)));
        Assert.Equal(new[] { Norm(0, 0, 30, 40) }, Assert.Single(tr.Calls).Sfx);
    }

    [Fact]
    public async Task TranslationFails_RecordIsAlreadyWritten()
    {
        // 감지 직후 기록 — 번역이 실패해도 후보는 남음 (detect-25)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var tr = new TranslateStub { Throw = new InvalidOperationException("번역기 오류"), RecordPath = RecordOf(outPath) };

        ProgressLog log;
        using (var runner = Runner(s, t, new KoharuStub(), tr, BarMask)) log = await Run(runner, src);

        Assert.True(tr.RecordExisted);
        Assert.True(log.FinalOf(src).TranslateFailed);
        Assert.Equal(Json(SfxSidecar.Detected(Found(), src, null)), Json(SfxSidecar.Load(outPath, src)));
    }

    [Fact]
    public async Task TranslationFails_OnARerun_KeepsTheEarlierLetteringAside()
    {
        // 번역이 실패한 쪽은 효과음 후보가 있어도 빈 식자 정보로 덮지 않음 — 전의 식자 정보(고친 글)는 옆으로 치워 다음 번역이 지킴
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, new KoharuStub(), new TranslateStub(), BarMask)) await Run(first, src);
        Assert.Single(LetterSidecar.Load(outPath)!.Blocks);
        var failing = new TranslateStub { Throw = new InvalidOperationException("번역기 오류") };

        ProgressLog log;
        using (var again = Runner(s, t, new KoharuStub(), failing, BarMask)) log = await Run(again, src);

        Assert.True(log.FinalOf(src).TranslateFailed);
        Assert.Single(LetterSidecar.LoadAside(outPath)!.Blocks);
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public async Task KoharuFails_CensoredPage_SavedWithoutTranslation()
    {
        // CPU로 다시 해도 실패 — 그 쪽의 번역 실패 (검열을 지웠으면 번역 없이 저장, detect-5)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var tr = new TranslateStub();

        ProgressLog log;
        using (var runner = Runner(s, t, new KoharuStub(_ => throw new InvalidOperationException("모델 오류")), tr, BarMask)) log = await Run(runner, src);

        var final = log.FinalOf(src);
        Assert.True(final.TranslateFailed);
        Assert.Contains("효과음 자리 찾기가 실패했다냥", final.Stage);
        Assert.Contains("모델 오류", final.Stage);
        Assert.Empty(tr.Calls);
        Assert.True(File.Exists(outPath));
        Assert.False(File.Exists(RecordOf(outPath)));
    }

    [Fact]
    public async Task KoharuFails_CleanPage_FailsThePage()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review", decensor: false);
        var outPath = PipelineRunner.OutputPathFor(s, src);

        ProgressLog log;
        using (var runner = Runner(s, t, new KoharuStub(_ => throw new InvalidOperationException("모델 오류")), new TranslateStub())) log = await RunAllowingFailure(runner, src);

        Assert.Contains("효과음 자리 찾기가 실패했다냥", log.FinalOf(src).Error);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public async Task CancelDuringKoharu_StopsTheJob_WithoutTranslateFailedWarning()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        using var cts = new CancellationTokenSource();
        var koharu = new KoharuStub(_ => { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); return Found(); });
        var log = new ProgressLog();

        using (var runner = Runner(s, t, koharu, new TranslateStub(), BarMask))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync([src], log, cts.Token));

        Assert.DoesNotContain(log.Items, p => p.Stage.Contains("번역에 실패해") || p.TranslateFailed);
        Assert.False(File.Exists(RecordOf(PipelineRunner.OutputPathFor(s, src))));
    }

    [Fact]
    public async Task LockedRecord_FailsThePage_BeforeKoharu()
    {
        // 다른 프로그램이 쥔 기록 — '없음'으로 치면 다시 감지해 결정·결과를 덮음 → 그 장의 실패
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        SfxSidecar.Write(outPath, SfxSidecar.For(src));
        var koharu = new KoharuStub();

        ProgressLog log;
        // 검열 없는 쪽 (검열을 지운 쪽은 두 단계 흐름이 검열 제거만 된 결과를 먼저 저장함)
        using (new FileStream(RecordOf(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
        using (var runner = Runner(s, t, koharu, new TranslateStub()))
            log = await RunAllowingFailure(runner, src);

        Assert.Contains("쥐고 있어", log.FinalOf(src).Error);
        Assert.Equal(0, koharu.Calls);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public async Task UnreadableRecord_FailsThePage()
    {
        // 잠금이 아닌 까닭(클라우드 전용 파일·권한)으로 못 읽은 기록도 그 장의 실패
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        SfxSidecar.Write(outPath, SfxSidecar.For(src));
        var koharu = new KoharuStub();

        ProgressLog log;
        using (new DenyRead(RecordOf(outPath)))
        using (var runner = Runner(s, t, koharu, new TranslateStub()))
            log = await RunAllowingFailure(runner, src);

        Assert.NotNull(log.FinalOf(src).Error);
        Assert.Equal(0, koharu.Calls);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public async Task RecordCannotBeWritten_FailsThePage()
    {
        // 감지한 기록을 못 쓰면 그 장의 실패 (기록 자리에 폴더가 있음)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Directory.CreateDirectory(RecordOf(outPath));
        var tr = new TranslateStub();

        ProgressLog log;
        using (var runner = Runner(s, t, new KoharuStub(), tr)) log = await RunAllowingFailure(runner, src);

        Assert.Contains("효과음 기록을 저장하지 못했다냥", log.FinalOf(src).Error);
        Assert.Empty(tr.Calls);
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public async Task CorruptRecord_Warns_SplitsWithFreshRegions_LeavesFileAlone()
    {
        // 손으로 고쳐 깨진 기록 — 담긴 결정·그림 자리를 잃지 않게 덮지 않고 경고만, 이번 가르기는 새로 찾은 자리로
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Directory.CreateDirectory(Path.GetDirectoryName(RecordOf(outPath))!);
        File.WriteAllText(RecordOf(outPath), "{ broken");
        var koharu = new KoharuStub();
        var tr = new TranslateStub();

        ProgressLog log;
        using (var runner = Runner(s, t, koharu, tr)) log = await Run(runner, src);

        Assert.Contains("깨졌다냥", log.FinalOf(src).Stage);
        Assert.Equal(1, koharu.Calls);
        Assert.Equal(new[] { Norm(40, 2, 55, 20) }, Assert.Single(tr.Calls).Sfx);
        Assert.Equal("{ broken", File.ReadAllText(RecordOf(outPath)));
        Assert.True(File.Exists(outPath));
    }

    [Fact]
    public async Task RecordOfAnotherManuscript_IsReplaced()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var other = WriteImageFile(t.At("other", "q.png"), seed: 7, width: W + 10, height: H);
        SfxSidecar.Write(outPath, SfxSidecar.For(other) with { Regions = [new SfxRegion("FX001", new SfxBox(1, 1, 5, 5), 0.5)] });
        var koharu = new KoharuStub();

        using (var runner = Runner(s, t, koharu, new TranslateStub())) await Run(runner, src);

        Assert.Equal(1, koharu.Calls);
        Assert.Equal(Json(SfxSidecar.Detected(Found(), src, null)), Json(SfxSidecar.Load(outPath, src)));
    }

    [Fact]
    public async Task SourceResavedAtTheSamePath_KeepsTheRecord()
    {
        // 원고를 고쳐 같은 자리에 다시 저장 — 쪽 기준으로 이어 씀 (detect-m9)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with { Regions = [new SfxRegion("FX001", new SfxBox(1, 1, 5, 5), 0.5)] });
        var before = File.ReadAllBytes(RecordOf(outPath));
        WriteImageFile(src, seed: 9, width: W, height: H);
        var koharu = new KoharuStub();

        using (var runner = Runner(s, t, koharu, new TranslateStub())) await Run(runner, src);

        Assert.Equal(0, koharu.Calls);
        Assert.Equal(before, File.ReadAllBytes(RecordOf(outPath)));
    }

    /// <summary>지운 조각·생성 그림 자리 — 조각은 불투명 회색 128, 그림은 안쪽 (2,2)부터 4×4 검정</summary>
    private static readonly Rect PieceAt = new(40, 2, 15, 18);

    /// <summary>쪽에 지운 조각 e1과 결과 블록 b1(켜진 그림)을 지음 (E단계가 낼 꼴)</summary>
    private static void MakeDone(string outPath, string src)
    {
        var files = SfxFiles.ForOut(outPath);
        Directory.CreateDirectory(files.Dir);
        using (var patch = new Mat(PieceAt.Height, PieceAt.Width, MatType.CV_8UC4, new Scalar(128, 128, 128, 255))) Assert.True(ImgIo.Write(files.Erase("e1"), patch));
        using (var layer = new Mat(PieceAt.Height, PieceAt.Width, MatType.CV_8UC4, Scalar.All(0)))
        {
            layer.Rectangle(new Rect(2, 2, 4, 4), new Scalar(0, 0, 0, 255), -1);
            Assert.True(ImgIo.Write(files.Layer("b1"), layer));
        }
        var box = SfxBox.FromPixels(PieceAt.X, PieceAt.Y, PieceAt.Right, PieceAt.Bottom, W, H);
        SfxSidecar.Write(outPath, (SfxSidecar.Load(outPath, src) ?? SfxSidecar.For(src)) with
        {
            Regions = [new SfxRegion("FX001", box, 0.9)],
            ResolvedRegions = [new SfxResolved("FX001", "b1", At)],
            Blocks = [new SfxBlock("b1", "FX001", box, "ドン", "쾅", new SfxLayer(true, "ドン", "쾅"))],
            ErasePatches = [new SfxErasePatch("e1", PieceAt.X, PieceAt.Y, PieceAt.Width, PieceAt.Height, W, H)],
        });
    }

    /// <summary>결과물의 그 픽셀이 식자 전 원고와 같은지 (효과음이 안 얹힘)</summary>
    private static bool Plain(string outPath, int x, int y)
    {
        using var result = ImgIo.Read(outPath);
        using var b = ImgIo.Read(LetterSidecar.BasePathFor(outPath));
        return result.At<Vec3b>(y, x) == b.At<Vec3b>(y, x);
    }

    private static int BlueAt(string outPath, int x, int y)
    {
        using var result = ImgIo.Read(outPath);
        return result.At<Vec3b>(y, x).Item0;
    }

    [Fact]
    public async Task ReviewRerun_DonePieces_AreDrawn_RecordUntouched()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        MakeDone(outPath, src);
        var before = File.ReadAllBytes(RecordOf(outPath));
        var koharu = new KoharuStub();

        using (var runner = Runner(s, t, koharu, new TranslateStub())) await Run(runner, src);

        Assert.Equal(0, koharu.Calls);
        Assert.Equal(0, BlueAt(outPath, 43, 5));      // 생성 그림
        Assert.Equal(128, BlueAt(outPath, 50, 15));   // 지운 조각
        Assert.Equal(before, File.ReadAllBytes(RecordOf(outPath)));
    }

    [Fact]
    public async Task KeepRun_TurnsTheRecordOff_ThenReviewRunTurnsItBack()
    {
        // '그대로 둠'으로 다시 번역한 쪽은 효과음을 안 얹음 — 그 뒤의 다시 식자도. 파일은 둬서 Carrot 방식으로 돌리면 돌아옴
        using var t = new TempDir();
        var src = Page(t);
        var review = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(review, src);
        MakeDone(outPath, src);
        var keep = Settings(t, "Keep");

        using (var runner = Runner(keep, t, new KoharuStub(), new TranslateStub())) await Run(runner, src);

        Assert.True(Plain(outPath, 50, 15));
        Assert.True(SfxSidecar.Load(outPath, src)!.Off);
        LetterSidecar.Load(outPath)!.SaveAndRender(outPath, keep);
        Assert.True(Plain(outPath, 50, 15));

        var koharu = new KoharuStub();
        using (var runner = Runner(review, t, koharu, new TranslateStub())) await Run(runner, src);

        Assert.Equal(0, koharu.Calls);
        Assert.False(SfxSidecar.Load(outPath, src)!.Off);
        Assert.Equal(128, BlueAt(outPath, 50, 15));
    }

    [Fact]
    public async Task RedoPage_DrawsTheDonePieces_WithoutTouchingTheRecord()
    {
        // [지우기]는 디스크의 기록대로 얹기만 함
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review", review: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, new KoharuStub(), new TranslateStub(), BarMask))
        {
            first.PageWaiting += pg => first.ConfirmPage(pg.File);
            await Run(first, src);
        }
        MakeDone(outPath, src);
        var before = File.ReadAllBytes(RecordOf(outPath));
        var koharu = new KoharuStub();

        using (var again = Runner(s, t, koharu, new TranslateStub()))
            await again.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));

        Assert.Equal(0, koharu.Calls);
        Assert.Equal(128, BlueAt(outPath, 50, 15));
        Assert.Equal(before, File.ReadAllBytes(RecordOf(outPath)));
    }

    [Fact]
    public async Task ReviewJob_PageWithOnlyEffects_LeavesLettering_SoEffectsCanBeDrawn()
    {
        // 대사가 없어도 효과음 후보가 있는 쪽은 식자 정보와 식자 전 원고를 남김 (효과음 창이 번역한 글을 얹을 바탕)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);

        using (var runner = Runner(s, t, new KoharuStub(), new TranslateStub { Blocks = [] })) await Run(runner, src);

        var letter = LetterSidecar.Load(outPath);
        Assert.NotNull(letter);
        Assert.Empty(letter.Blocks);
        Assert.True(SfxReviewDraft.Build([new SfxPageRef(outPath, src, 0)]).Pages[0].Ready);
    }

    [Fact]
    public async Task ReviewJob_PageWithNoEffectsAndNoText_LeavesNoLettering()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var koharu = new KoharuStub(_ => new KoharuManifest(W, H, [], 0, 0, 0));

        using (var runner = Runner(s, t, koharu, new TranslateStub { Blocks = [] })) await Run(runner, src);

        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
    }

    [Fact]
    public async Task KeepRun_PageWithoutText_LeavesNoLettering_EvenWithARecord()
    {
        using var t = new TempDir();
        var src = Page(t);
        var keep = Settings(t, "Keep");
        var outPath = PipelineRunner.OutputPathFor(keep, src);
        MakeDone(outPath, src);

        using (var runner = Runner(keep, t, new KoharuStub(), new TranslateStub { Blocks = [] })) await Run(runner, src);

        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public async Task RedoPage_PageWithOnlyEffects_KeepsLetteringAndDrawsTheEffects()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review", review: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, new KoharuStub(), new TranslateStub { Blocks = [] }, BarMask))
        {
            first.PageWaiting += pg => first.ConfirmPage(pg.File);
            await Run(first, src);
        }
        MakeDone(outPath, src);

        using (var again = Runner(s, t, new KoharuStub(), new TranslateStub { Blocks = [] }))
            await again.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));

        Assert.NotNull(LetterSidecar.Load(outPath));
        Assert.Equal(128, BlueAt(outPath, 50, 15));   // 지운 조각이 얹힘
    }

    [Fact]
    public async Task RedoPage_WithoutRecord_DoesNotReadTheSource()
    {
        // 효과음을 안 쓴 쪽의 [지우기]는 효과음 때문에 원고를 읽지 않음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Keep", review: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, new KoharuStub(), new TranslateStub(), BarMask))
        {
            first.PageWaiting += pg => first.ConfirmPage(pg.File);
            await Run(first, src);
        }
        File.WriteAllBytes(src, []);   // 원고가 깨짐 — 다시 렌더링은 식자 전 원고·pre로 돎

        var log = new ProgressLog();
        using (var again = Runner(s, t, new KoharuStub(), new TranslateStub()))
            await again.RedoPageAsync(src, log, CancellationToken.None, outPath, new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));

        Assert.DoesNotContain("효과음", log.FinalOf(src).Stage);
    }

    [Fact]
    public async Task KeepRun_LockedRecord_OnlyWarns()
    {
        // 효과음 흐름이 아닌 번역은 기록을 끄지 못해도 그 장을 실패로 두지 않음 (결과물은 기록과 상관없이 맞음)
        using var t = new TempDir();
        var src = Page(t);
        var keep = Settings(t, "Keep");
        var outPath = PipelineRunner.OutputPathFor(keep, src);
        MakeDone(outPath, src);

        ProgressLog log;
        using (new FileStream(RecordOf(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
        using (var runner = Runner(keep, t, new KoharuStub(), new TranslateStub()))
            log = await Run(runner, src);

        Assert.Contains("효과음 기록을 고치지 못했다냥", log.FinalOf(src).Stage);
        Assert.True(Plain(outPath, 50, 15));
    }

    private static string ModelPath(AppSettings s) => Path.Combine(s.RuntimeRoot, "models", KoharuLayout.ModelFile);

    /// <summary>받기 대역 — 부른 구성요소를 적고 진행 한 줄을 알린 뒤 모델 자리에 파일을 씀</summary>
    private static Func<Runtime.Component, IProgress<Runtime.InstallProgress>, CancellationToken, Task> Installer(AppSettings s, List<Runtime.Component> calls) =>
        (c, p, ct) =>
        {
            calls.Add(c);
            p.Report(new Runtime.InstallProgress(c.Id, "1 / 2 MB", 50, 1, 2));
            WriteBytesFile(ModelPath(s), 64);
            return Task.CompletedTask;
        };

    [Fact]
    public async Task MissingModel_IsDownloadedOnce_BeforeTheFirstPage()
    {
        // Carrot 방식 작업의 준비가 묻지 않고 받음 (detect-7)
        using var t = new TempDir();
        var src = Page(t);
        var second = WriteImageFile(t.At("vol1", "02.png"), seed: 2, width: W, height: H);
        var s = Settings(t, "Review");
        File.Delete(ModelPath(s));
        var installs = new List<Runtime.Component>();
        var koharu = new KoharuStub();
        var log = new ProgressLog();

        using (var runner = Runner(s, t, koharu, new TranslateStub()))
        {
            runner.InstallOverride = Installer(s, installs);
            await runner.RunAsync([src, second], log, CancellationToken.None);
        }

        Assert.Same(ComponentCatalog.ModelKoharuLayout, Assert.Single(installs));
        Assert.Contains(log.Items, p => p.Stage == "효과음 자리 찾기 모델 받는 중이다냥 — 1 / 2 MB");
        Assert.Null(log.FinalOf(src).Error);
        Assert.Null(log.FinalOf(second).Error);
        Assert.Equal(2, koharu.Calls);
    }

    [Theory]
    [InlineData("Review", true)]    // 모델이 있음
    [InlineData("Keep", false)]     // 효과음 흐름이 아님
    public async Task ModelPresentOrOtherMode_DoesNotDownload(string mode, bool present)
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, mode);
        if (!present) File.Delete(ModelPath(s));
        var installs = new List<Runtime.Component>();

        using (var runner = Runner(s, t, new KoharuStub(), new TranslateStub()))
        {
            runner.InstallOverride = Installer(s, installs);
            await Run(runner, src);
        }

        Assert.Empty(installs);
    }

    [Fact]
    public async Task RedoPage_ModelMissing_DoesNotDownload()
    {
        // 다시 렌더링은 효과음 자리를 안 찾음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review", review: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        using (var first = Runner(s, t, new KoharuStub(), new TranslateStub(), BarMask))
        {
            first.PageWaiting += pg => first.ConfirmPage(pg.File);
            await Run(first, src);
        }
        File.Delete(ModelPath(s));
        var installs = new List<Runtime.Component>();

        using (var again = Runner(s, t, new KoharuStub(), new TranslateStub()))
        {
            again.InstallOverride = Installer(s, installs);
            await again.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));
        }

        Assert.Empty(installs);
    }

    [Fact]
    public async Task DownloadFails_JobFails_WithResumeHint()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        File.Delete(ModelPath(s));
        var koharu = new KoharuStub();

        using var runner = Runner(s, t, koharu, new TranslateStub());
        runner.InstallOverride = (c, p, ct) => throw new IOException("연결이 끊김");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync([src], new ProgressLog(), CancellationToken.None));

        Assert.Contains("다시 시작하면 이어받는다냥", ex.Message);
        Assert.Contains("연결이 끊김", ex.Message);
        Assert.Equal(0, koharu.Calls);
    }

    [Fact]
    public async Task CancelDuringDownload_StopsTheJob()
    {
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, "Review");
        File.Delete(ModelPath(s));
        using var cts = new CancellationTokenSource();

        using var runner = Runner(s, t, new KoharuStub(), new TranslateStub());
        runner.InstallOverride = (c, p, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync([src], new ProgressLog(), cts.Token));
    }
}
