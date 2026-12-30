using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>효과음 번역 실행(SfxTranslateRun): 쪽 차례대로 번역하고 쪽마다 곧바로 결과 블록·확정을 저장, 실패·취소·끝 상태 (Carrot runSoundEffectTranslationJob의 글자 출력 길)</summary>
public class SfxTranslateRunTests
{
    private const int W = 200, H = 300;

    /// <summary>번역 대역 — 쪽마다 받은 것을 적고 정해 둔 답을 돌려줌</summary>
    private sealed class FakeTranslator : ISfxPageTranslator
    {
        public readonly List<(SfxCodexPage Page, IReadOnlyList<SfxCodexTarget> Targets)> Calls = [];
        public Func<SfxCodexPage, IReadOnlyList<SfxCodexTarget>, SfxCodexPageResult>? Answer;
        public IReadOnlyList<string> StartWarnings { get; init; } = [];
        public bool Disposed;

        public Task<SfxCodexPageResult> TranslatePageAsync(SfxCodexPage page, IReadOnlyList<SfxCodexTarget> targets, CancellationToken ct)
        {
            Calls.Add((page, targets));
            return Task.FromResult((Answer ?? All)(page, targets));
        }

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }

        /// <summary>모든 후보를 번역함</summary>
        public static SfxCodexPageResult All(SfxCodexPage page, IReadOnlyList<SfxCodexTarget> targets) =>
            new([.. targets.Select(t => new SfxCodexItem(t.RegionId, "sound", "ドン", "쾅", 0.8))], [], []);
    }

    private static AppSettings Settings(TempDir t) => new() { RuntimeRoot = t.At("runtime"), TranslateSource = "ja", TranslateTarget = "ko" };

    /// <summary>번역이 끝난 쪽 하나를 지음: 원고·결과물·식자 전 원고·식자 정보(대사 하나)·효과음 기록</summary>
    private static SfxPageRef Page(TempDir t, int index, Func<SfxSidecar, SfxSidecar> fill, string dialogue = "대사")
    {
        var src = WriteImageFile(t.At("vol", $"{index:00}.png"), seed: index + 1, width: W, height: H);
        var outPath = t.At("out", $"{index:00}.png");
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, LetterSidecar.BasePathFor(outPath));
        File.Copy(src, outPath);
        new LetterSidecar(src, W, H, LetterSidecar.BasePathFor(outPath),
            [new TextBlockInfo(150, 250, 190, 290, "あ", dialogue, 12, false, "#000000")], MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
        SfxSidecar.Write(outPath, fill(SfxSidecar.For(src)));
        return new SfxPageRef(outPath, src, index);
    }

    private static SfxRegion Region(string id, double x = 100, double w = 100, double h = 100) => new(id, new SfxBox(x, 100, w, h), 0.9);

    private static SfxSidecar Saved(SfxPageRef p) => SfxSidecar.Load(p.OutPath, p.Source)!;

    private static async Task<(SfxRunOutcome Outcome, FakeTranslator Fake, List<SfxRunProgress> Seen)> Run(TempDir t, IReadOnlyList<SfxPageRef> chapter,
        FakeTranslator? fake = null, SfxCommit? commit = null, CancellationToken ct = default, Func<AppSettings, ISfxEraser>? eraser = null)
    {
        fake ??= new FakeTranslator();
        commit ??= SfxReviewDraft.Build(chapter).Commit();
        var seen = new List<SfxRunProgress>();
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(fake),
            EraserOverride = eraser ?? (_ => throw new InvalidOperationException("지우기를 부르면 안 됨")),
        };
        var outcome = await run.RunAsync(Settings(t), chapter, commit, new SfxRunOptions(eraser != null), new Sync(seen), ct);
        return (outcome, fake, seen);
    }

    /// <summary>부른 스레드에서 바로 적는 진행 받이</summary>
    private sealed class Sync(List<SfxRunProgress> seen) : IProgress<SfxRunProgress>
    {
        public void Report(SfxRunProgress value) => seen.Add(value);
    }

    [Fact]
    public async Task Run_SavesBlocksAndResolves_PagePerPage()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001"), Region("FX002", 400)], Off = true });
        var b = Page(t, 1, r => r with { Regions = [Region("FX001")] });

        var (outcome, fake, seen) = await Run(t, [a, b]);

        Assert.Equal((SfxRunState.Completed, 3, 0, null), (outcome.State, outcome.Translated, outcome.Remaining, outcome.Error));
        var saved = Saved(a);
        Assert.Equal(
        [
            new SfxBlock("sfx-FX001", "FX001", new SfxBox(100, 100, 100, 100), "ドン", "쾅", null, "sound", 0.8, "horizontal"),
            new SfxBlock("sfx-FX002", "FX002", new SfxBox(400, 100, 100, 100), "ドン", "쾅", null, "sound", 0.8, "horizontal"),
        ], saved.Blocks);
        Assert.Equal([("FX001", "sfx-FX001"), ("FX002", "sfx-FX002")], saved.ResolvedRegions.Select(d => (d.RegionId, d.BlockId)));
        Assert.False(saved.Off);   // 다른 모드로 꺼 둔 쪽도 효과음 창이 쓰면 다시 얹음
        Assert.Single(Saved(b).Blocks);
        Assert.Empty(SfxPending.OfPage(a.OutPath, a.Source));
        Assert.Equal([a.Source, b.Source], fake.Calls.Select(c => c.Page.ImagePath));
        Assert.Equal([new SfxCodexTarget("FX001", new SfxBox(100, 100, 100, 100), 0.9, null), new SfxCodexTarget("FX002", new SfxBox(400, 100, 100, 100), 0.9, null)], fake.Calls[0].Targets);
        Assert.True(fake.Disposed);
        Assert.Equal([(0, 2, false, 0), (1, 2, true, 2), (1, 2, false, 0), (2, 2, true, 1)], seen.Select(p => (p.Page, p.PageTotal, p.Done, p.Translated)));
        Assert.DoesNotContain(seen, p => p.Erasing);
    }

    [Fact]
    public async Task Run_PendingStaysPending_Partial()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001"), Region("FX002", 400)] });
        var fake = new FakeTranslator
        {
            StartWarnings = ["모델 경고"],
            Answer = (_, targets) => new([new SfxCodexItem("FX001", "reaction", "あっ", "앗", 0.6)], ["다시 읽어도 못 읽음"], ["FX002"]),
        };

        var (outcome, _, _) = await Run(t, [a], fake);

        Assert.Equal((SfxRunState.Partial, 1, 1), (outcome.State, outcome.Translated, outcome.Remaining));
        Assert.Null(outcome.Error);
        Assert.Equal(["모델 경고", "다시 읽어도 못 읽음"], outcome.Warnings);
        Assert.Equal(new SfxBlock("sfx-FX001", "FX001", new SfxBox(100, 100, 100, 100), "あっ", "앗", null, "reaction", 0.6, "horizontal"), Saved(a).Blocks.Single());
        Assert.Equal(["FX002"], SfxPending.OfPage(a.OutPath, a.Source).Select(c => c.RegionId));
    }

    [Fact]
    public async Task Run_NothingTranslated_Failed_WithAReason()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var fake = new FakeTranslator { Answer = (_, _) => new([], ["경고"], ["FX001"]) };

        var (outcome, _, _) = await Run(t, [a], fake);

        Assert.Equal((SfxRunState.Failed, 0, 1), (outcome.State, outcome.Translated, outcome.Remaining));
        Assert.Equal(SfxTranslateRun.NothingTranslated, outcome.Error);
        Assert.Empty(Saved(a).Blocks);
    }

    [Fact]
    public async Task Run_FailsMidway_KeepsDonePages_StopsTheRest()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i, r => r with { Regions = [Region("FX001")] })).ToList();
        var fake = new FakeTranslator();
        fake.Answer = (page, targets) => page.PageIndex == 1 ? throw new CodexException("사용 한도", usageLimit: true) : FakeTranslator.All(page, targets);

        var (outcome, _, _) = await Run(t, pages, fake);

        Assert.Equal((SfxRunState.Partial, 1, 2, "사용 한도"), (outcome.State, outcome.Translated, outcome.Remaining, outcome.Error));
        Assert.Single(Saved(pages[0]).Blocks);
        Assert.Empty(Saved(pages[1]).Blocks);
        Assert.Equal(2, fake.Calls.Count);   // 셋째 쪽은 안 보냄
        Assert.True(fake.Disposed);
    }

    [Fact]
    public async Task Run_FailsOnFirstPage_Failed()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var fake = new FakeTranslator { Answer = (_, _) => throw new CodexException("로그인 만료", authExpired: true) };

        var (outcome, _, _) = await Run(t, [a], fake);

        Assert.Equal((SfxRunState.Failed, 0, 1, "로그인 만료"), (outcome.State, outcome.Translated, outcome.Remaining, outcome.Error));
    }

    [Fact]
    public async Task Run_StartFails_Failed_NothingWritten()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var commit = SfxReviewDraft.Build([a]).Commit();
        var before = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));
        var run = new SfxTranslateRun { TranslatorOverride = (_, _) => throw new CodexException("ChatGPT 로그인이 필요") };

        var outcome = await run.RunAsync(Settings(t), [a], commit, new SfxRunOptions(false), null, CancellationToken.None);

        Assert.Equal((SfxRunState.Failed, 0, 1, "ChatGPT 로그인이 필요"), (outcome.State, outcome.Translated, outcome.Remaining, outcome.Error));
        Assert.Equal(before, File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)));
    }

    [Fact]
    public async Task Run_Cancel_KeepsDonePages()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 2).Select(i => Page(t, i, r => r with { Regions = [Region("FX001")] })).ToList();
        using var cts = new CancellationTokenSource();
        var fake = new FakeTranslator();
        fake.Answer = (page, targets) =>
        {
            if (page.PageIndex == 0) return FakeTranslator.All(page, targets);
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };

        var (outcome, _, _) = await Run(t, pages, fake, ct: cts.Token);

        Assert.Equal((SfxRunState.Cancelled, 1, 1), (outcome.State, outcome.Translated, outcome.Remaining));
        Assert.Null(outcome.Error);
        Assert.Single(Saved(pages[0]).Blocks);
        Assert.True(fake.Disposed);
    }

    [Fact]
    public async Task Run_TimeoutThatIsNotACancel_IsAFailure()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var fake = new FakeTranslator { Answer = (_, _) => throw new TaskCanceledException("제한 시간") };

        var (outcome, _, _) = await Run(t, [a], fake);

        Assert.Equal((SfxRunState.Failed, "제한 시간"), (outcome.State, outcome.Error));
    }

    [Fact]
    public async Task Run_NoTargets_CompletesWithoutStartingTheTranslator()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var draft = SfxReviewDraft.Build([a]);
        draft.SetAll(false);
        var run = new SfxTranslateRun { TranslatorOverride = (_, _) => throw new InvalidOperationException("부르면 안 됨") };

        var outcome = await run.RunAsync(Settings(t), [a], draft.Commit(), new SfxRunOptions(false), null, CancellationToken.None);

        Assert.Equal((SfxRunState.Completed, 0, 1, null), (outcome.State, outcome.Translated, outcome.Remaining, outcome.Error));
    }

    [Fact]
    public async Task Run_ContextCarriesEarlierPagesDialogue()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r, dialogue: "첫 쪽 대사");
        var b = Page(t, 1, r => r with { Regions = [Region("FX001")] }, dialogue: "둘째 쪽 대사");

        var (_, fake, _) = await Run(t, [a, b]);

        var call = Assert.Single(fake.Calls);
        Assert.Equal((b.Source, "01.png", 1), (call.Page.ImagePath, call.Page.Name, call.Page.PageIndex));
        var story = Assert.Single(call.Page.Context.Story);
        Assert.Equal((0, "00.png", "첫 쪽 대사"), story);
    }

    [Fact]
    public async Task Run_WarningsCappedAt500()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var fake = new FakeTranslator { Answer = (page, targets) => FakeTranslator.All(page, targets) with { Warnings = [.. Enumerable.Range(0, 600).Select(i => $"경고 {i}")] } };

        var (outcome, _, _) = await Run(t, [a], fake);

        Assert.Equal(500, outcome.Warnings.Count);
        Assert.Equal("경고 499", outcome.Warnings[^1]);
    }

    [Fact]
    public async Task Run_PageChangedSinceCommit_FailsWithoutWriting()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var commit = SfxReviewDraft.Build([a]).Commit();
        SfxSidecar.Write(a.OutPath, Saved(a) with { DismissedRegionIds = ["FX001"] });   // 그사이 다른 곳에서 바뀜
        var before = File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath));

        var (outcome, fake, _) = await Run(t, [a], commit: commit);

        Assert.Equal(SfxRunState.Failed, outcome.State);
        Assert.Contains("00.png", outcome.Error);
        Assert.Empty(fake.Calls);
        Assert.Equal(before, File.ReadAllText(SfxSidecar.JsonPathFor(a.OutPath)));
    }

    [Fact]
    public async Task Run_PageChangedWhileTranslating_IsNotOverwritten()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var fake = new FakeTranslator();
        fake.Answer = (page, targets) =>
        {
            // 번역을 기다리는 사이 다른 곳에서 그 쪽의 기록이 바뀜
            SfxSidecar.Write(a.OutPath, Saved(a) with { DismissedRegionIds = ["FX001"] });
            return FakeTranslator.All(page, targets);
        };

        var (outcome, _, _) = await Run(t, [a], fake);

        Assert.Equal((SfxRunState.Failed, 0), (outcome.State, outcome.Translated));
        Assert.Empty(Saved(a).Blocks);
        Assert.Equal(["FX001"], Saved(a).DismissedRegionIds);
    }

    [Theory]
    [InlineData(100, 150, "horizontal")]   // 높이 = 폭 × 1.5는 가로
    [InlineData(100, 150.5, "vertical")]
    public async Task Run_Direction_VerticalWhenTallerThanOneAndAHalf(double w, double h, string direction)
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, w, h)] });

        await Run(t, [a]);

        Assert.Equal(direction, Saved(a).Blocks.Single().Direction);
    }

    [Fact]
    public async Task Run_ResultCannotBeRedrawn_WarnsButKeepsTheBlocks()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var commit = SfxReviewDraft.Build([a]).Commit();
        (SfxRunOutcome Outcome, FakeTranslator Fake, List<SfxRunProgress> Seen) got;
        using (new FileStream(a.OutPath, FileMode.Open, FileAccess.Read, FileShare.None))
            got = await Run(t, [a], commit: commit);

        Assert.Equal((SfxRunState.Completed, 1), (got.Outcome.State, got.Outcome.Translated));
        Assert.Single(Saved(a).Blocks);
        Assert.Contains(got.Outcome.Warnings, w => w.Contains("00.png"));
    }

    [Fact]
    public async Task Run_DrawsTheTranslationOnTheResult_NotOnTheBase()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 400, 300)] });   // 쪽 px (20,30)~(100,120)
        var baseBefore = File.ReadAllBytes(LetterSidecar.BasePathFor(a.OutPath));

        await Run(t, [a]);

        using var result = ImgIo.Read(a.OutPath);
        using var plain = ImgIo.Read(LetterSidecar.BasePathFor(a.OutPath));
        int ink = 0;
        for (int y = 30; y < 120; y++)
        for (int x = 20; x < 100; x++)
            if (result.At<Vec3b>(y, x) == new Vec3b(0x11, 0x11, 0x11) && plain.At<Vec3b>(y, x) != new Vec3b(0x11, 0x11, 0x11)) ink++;
        Assert.True(ink > 200, $"ink {ink}");   // 번역 글 '쾅'이 상자에 그려짐
        Assert.Equal(baseBefore, File.ReadAllBytes(LetterSidecar.BasePathFor(a.OutPath)));   // 식자 전 원고에는 안 구움
    }

    [Fact]
    public async Task Run_TranslatedAgain_ReplacesTheOldBlockOfThatRegion()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with
        {
            Regions = [Region("FX001")],
            Blocks = [new SfxBlock("sfx-FX001", "FX001", new SfxBox(1, 1, 5, 5), "古", "옛"), new SfxBlock("keep", "FX009", new SfxBox(1, 1, 5, 5), "他", "다른")],
        });

        await Run(t, [a]);

        Assert.Equal(["keep", "sfx-FX001"], Saved(a).Blocks.Select(b => b.Id));
        Assert.Equal("쾅", Saved(a).Blocks[1].Translation);
    }

    // ── 원본 언어 '자동': 그 화를 읽었던 언어를 식자 정보의 원문으로 가려 요청을 엶 ──

    [Theory]
    [InlineData("auto", "なにしてるの", "ja")]      // 일본어 책은 일본어를 직접 고른 것과 같은 요청
    [InlineData("auto", "你在干什么啊", "zh")]
    [InlineData("auto", "ABC", "auto")]            // 못 가리면 그대로 (ChatGPT가 글자를 보고 가림)
    [InlineData("zh", "なにしてるの", "zh")]        // 직접 고른 설정은 그대로
    public async Task Run_AutoSource_StartsTheTranslatorWithTheLanguageTheChapterWasReadIn(string source, string read, string expected)
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var record = LetterSidecar.LoadRecord(a.OutPath)!;
        (record with { Blocks = [record.Blocks[0] with { SourceText = read }] }).Save(a.OutPath);
        var s = Settings(t);
        s.TranslateSource = source;
        AppSettings? given = null;
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (got, _) => { given = got; return Task.FromResult<ISfxPageTranslator>(new FakeTranslator()); },
            EraserOverride = _ => throw new InvalidOperationException("지우기를 부르면 안 됨"),
        };

        var outcome = await run.RunAsync(s, [a], SfxReviewDraft.Build([a]).Commit(), new SfxRunOptions(false), null, CancellationToken.None);

        Assert.Equal(SfxRunState.Completed, outcome.State);
        Assert.Equal(expected, given!.TranslateSource);
        Assert.Equal(source, s.TranslateSource);
    }

    private static SfxMaskStroke MaskRect(double x1, double y1, double x2, double y2) => new(SfxMask.Rectangle, [new(x1, y1), new(x2, y2)]);

    private static SfxRunOptions Approved(SfxPageRef page, params SfxMaskStroke[] strokes) =>
        new(false, new Dictionary<string, SfxApprovedMask>(StringComparer.OrdinalIgnoreCase) { [page.Source] = new(SfxMaskStore.Fingerprint(page.Source), strokes) });

    private static async Task<(SfxRunOutcome Outcome, FakeTranslator Fake)> RunMasked(TempDir t, SfxPageRef page, SfxRunOptions options, AppSettings? settings = null)
    {
        var fake = new FakeTranslator();
        var run = new SfxTranslateRun { TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(fake) };
        var outcome = await run.RunAsync(settings ?? Settings(t), [page], SfxReviewDraft.Build([page]).Commit(), options, null, CancellationToken.None);
        return (outcome, fake);
    }

    [Fact]
    public async Task Mask_OverlappingCandidate_StaysPending_TheRestIsSentWithTheMask()
    {
        using var t = new TempDir();
        // 쪽 200×300: FX001 = px (20,30)~(40,60), FX002 = px (80,30)~(100,60)
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100), Region("FX002", 400, 100, 100)] });
        var before = File.ReadAllBytes(a.Source);
        var stroke = MaskRect(39, 59, 45, 65);   // FX001의 귀퉁이 한 픽셀에 닿음

        var (outcome, fake) = await RunMasked(t, a, Approved(a, stroke));

        var call = Assert.Single(fake.Calls);
        Assert.Equal(["FX002"], call.Targets.Select(x => x.RegionId));
        Assert.Equal([stroke], call.Page.Mask);
        Assert.Equal((SfxRunState.Partial, 1, 1), (outcome.State, outcome.Translated, outcome.Remaining));
        Assert.Contains(outcome.Warnings, w => w.Contains("00.png") && w.Contains('1'));
        Assert.Equal(["FX001"], SfxPending.OfPage(a.OutPath, a.Source).Select(c => c.RegionId));
        Assert.Equal(before, File.ReadAllBytes(a.Source));   // 원고 파일은 그대로
    }

    [Fact]
    public async Task Mask_NextToTheBox_IsNotAnOverlap()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100)] });

        var (outcome, fake) = await RunMasked(t, a, Approved(a, MaskRect(40, 30, 60, 60)));   // 상자 오른쪽에 맞닿기만

        Assert.Equal(SfxRunState.Completed, outcome.State);
        Assert.Single(fake.Calls.Single().Targets);
    }

    [Fact]
    public async Task Mask_EveryCandidateHeld_PageIsNotSent()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100)] });

        var (outcome, fake) = await RunMasked(t, a, Approved(a, MaskRect(0, 0, 200, 300)));

        Assert.Empty(fake.Calls);
        Assert.Equal((SfxRunState.Failed, 0, 1), (outcome.State, outcome.Translated, outcome.Remaining));
        Assert.Empty(Saved(a).Blocks);
    }

    [Fact]
    public async Task Mask_ApprovedWithNoStrokes_SendsEverything()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100)] });

        var (outcome, fake) = await RunMasked(t, a, Approved(a));

        Assert.Equal(SfxRunState.Completed, outcome.State);
        Assert.Empty(fake.Calls.Single().Page.Mask!);
    }

    [Fact]
    public async Task Mask_SettingOnButNothingApproved_FailsBeforeSending()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100)] });
        var s = Settings(t);
        s.SfxSendMask = true;

        var (outcome, fake) = await RunMasked(t, a, new SfxRunOptions(false), s);

        Assert.Equal(SfxRunState.Failed, outcome.State);
        Assert.Empty(fake.Calls);
        Assert.False(fake.Disposed);   // 번역기를 띄우지도 않음
    }

    [Fact]
    public async Task Mask_PageThatWasNotApproved_Fails()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100)] });

        var (outcome, fake) = await RunMasked(t, a, new SfxRunOptions(false, new Dictionary<string, SfxApprovedMask>()));

        Assert.Equal(SfxRunState.Failed, outcome.State);
        Assert.Contains("00.png", outcome.Error);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Mask_FileChangedSinceApproval_Fails()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 100, 100)] });
        var options = Approved(a);
        var commit = SfxReviewDraft.Build([a]).Commit();
        WriteImageFile(a.Source, seed: 99, width: W, height: H);   // 확인한 뒤 원고가 바뀜 (크기는 같음)
        var fake = new FakeTranslator();
        var run = new SfxTranslateRun { TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(fake) };

        var outcome = await run.RunAsync(Settings(t), [a], commit, options, null, CancellationToken.None);

        Assert.Equal(SfxRunState.Failed, outcome.State);
        Assert.Contains("00.png", outcome.Error);
        Assert.Empty(fake.Calls);
    }
    /// <summary>지우기 대역 — 글자 마스크는 정해 둔 자리, 메우기는 초록으로 칠함</summary>
    private sealed class FakeEraser(params Rect[] text) : ISfxEraser
    {
        public int Finds, Fills;
        public bool Disposed;
        public Action? OnFind;
        public Exception? FillThrows;

        public Mat FindText(Mat page)
        {
            Finds++;
            OnFind?.Invoke();
            var mask = new Mat(page.Size(), MatType.CV_8UC1, Scalar.All(0));
            foreach (var r in text) mask.Rectangle(r, Scalar.All(255), -1);
            return mask;
        }

        public void Fill(Mat page, Mat mask)
        {
            Fills++;
            if (FillThrows != null) throw FillThrows;
            page.SetTo(new Scalar(0, 255, 0), mask);
        }

        public void Dispose() => Disposed = true;
    }

    private static readonly Vec3b Green = new(0, 255, 0);

    [Fact]
    public async Task Erase_WritesAPatchPerBlock_AndTheResultShowsIt()
    {
        using var t = new TempDir();
        // 쪽 px: 상자 (20,30)~(100,210) — 글 '쾅'은 가운데에 그려져 위쪽 모서리는 빔, 글자는 그 안 (24,34)부터 6×6
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 400, 600)] });
        var baseBefore = File.ReadAllBytes(LetterSidecar.BasePathFor(a.OutPath));
        var eraser = new FakeEraser(new Rect(24, 34, 6, 6), new Rect(150, 200, 10, 10));   // 둘째는 상자 밖 글 (대사 자리) — 안 건드림

        var (outcome, _, seen) = await Run(t, [a], eraser: _ => eraser);

        Assert.Equal((SfxRunState.Completed, 1), (outcome.State, outcome.Translated));
        Assert.Empty(outcome.Warnings);
        var patch = Assert.Single(Saved(a).ErasePatches);
        Assert.Equal(("sfx-FX001", W, H), (patch.Id, patch.BaseW, patch.BaseH));
        Assert.True(patch.X < 20 && patch.Y < 30 && patch.X + patch.W > 100 && patch.Y + patch.H > 210);   // 상자보다 조금 넓음 (가장자리에 걸친 획까지)
        Assert.True(patch.X + patch.W < 150);   // 상자 밖 글까지는 안 감
        using (var piece = ImgIo.Read(SfxFiles.ForOut(a.OutPath).Erase("sfx-FX001"), ImreadModes.Unchanged))
        {
            Assert.Equal((patch.W, patch.H, 4), (piece.Width, piece.Height, piece.Channels()));
            Assert.Equal(new Vec4b(0, 255, 0, 255), piece.At<Vec4b>(36 - patch.Y, 26 - patch.X));   // 글자 자리는 불투명
            Assert.Equal(255, piece.At<Vec4b>(36 - patch.Y, 23 - patch.X).Item3);   // 글자 둘레 2px까지 메움
            Assert.Equal(0, piece.At<Vec4b>(36 - patch.Y, 20 - patch.X).Item3);
            Assert.Equal(0, piece.At<Vec4b>(0, 0).Item3);
        }
        using var result = ImgIo.Read(a.OutPath);
        Assert.Equal(Green, result.At<Vec3b>(36, 26));          // 글자를 메운 자리가 결과물에 보임
        Assert.NotEqual(Green, result.At<Vec3b>(205, 155));     // 상자 밖은 그대로
        Assert.Equal(baseBefore, File.ReadAllBytes(LetterSidecar.BasePathFor(a.OutPath)));   // 식자 전 원고는 안 고침
        Assert.Equal((1, 1, true), (eraser.Finds, eraser.Fills, eraser.Disposed));
        Assert.Contains(seen, p => p.Erasing);
    }

    [Fact]
    public async Task Erase_NoTextInTheBox_WarnsAndKeepsTheBlock()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 400, 600)] });
        var eraser = new FakeEraser(new Rect(150, 200, 10, 10));

        var (outcome, _, _) = await Run(t, [a], eraser: _ => eraser);

        Assert.Equal(SfxRunState.Completed, outcome.State);
        Assert.Contains(outcome.Warnings, w => w.Contains("00.png") && w.Contains("sfx-FX001"));
        Assert.Empty(Saved(a).ErasePatches);
        Assert.Single(Saved(a).Blocks);
        Assert.Equal(0, eraser.Fills);
    }

    [Fact]
    public async Task Erase_EngineMissing_WarnsOnly()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });

        var (outcome, _, _) = await Run(t, [a], eraser: _ => throw new FileNotFoundException("모델 없음"));

        Assert.Equal((SfxRunState.Completed, 1), (outcome.State, outcome.Translated));
        Assert.Contains(outcome.Warnings, w => w.Contains("모델 없음"));
        Assert.Single(Saved(a).Blocks);
    }

    [Fact]
    public async Task Erase_FillFails_WarnsOnly_NoPatch()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 400, 600)] });
        var eraser = new FakeEraser(new Rect(24, 34, 6, 6)) { FillThrows = new InvalidOperationException("메우기 실패") };

        var (outcome, _, _) = await Run(t, [a], eraser: _ => eraser);

        Assert.Equal(SfxRunState.Completed, outcome.State);
        Assert.Contains(outcome.Warnings, w => w.Contains("00.png") && w.Contains("메우기 실패"));
        Assert.Empty(Saved(a).ErasePatches);
        Assert.True(eraser.Disposed);
    }

    [Fact]
    public async Task Erase_NotRunAfterATranslationFailure()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 2).Select(i => Page(t, i, r => r with { Regions = [Region("FX001", 100, 400, 600)] })).ToList();
        var fake = new FakeTranslator();
        fake.Answer = (page, targets) => page.PageIndex == 1 ? throw new CodexException("boom") : FakeTranslator.All(page, targets);
        var eraser = new FakeEraser(new Rect(24, 34, 6, 6));

        var (outcome, _, _) = await Run(t, pages, fake, eraser: _ => eraser);

        Assert.Equal(SfxRunState.Partial, outcome.State);
        Assert.Equal(0, eraser.Finds);
        Assert.Empty(Saved(pages[0]).ErasePatches);
    }

    [Fact]
    public async Task Erase_Cancelled_KeepsTheTranslations()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 400, 600)] });
        using var cts = new CancellationTokenSource();
        var eraser = new FakeEraser(new Rect(24, 34, 6, 6)) { OnFind = cts.Cancel };

        var (outcome, _, _) = await Run(t, [a], ct: cts.Token, eraser: _ => eraser);

        Assert.Equal((SfxRunState.Cancelled, 1), (outcome.State, outcome.Translated));
        Assert.Single(Saved(a).Blocks);
        Assert.Empty(Saved(a).ErasePatches);
        Assert.True(eraser.Disposed);
    }

    [Fact]
    public async Task Erase_ReplacesAnOlderPatchOfTheSameBlock_KeepsOthers()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with
        {
            Regions = [Region("FX001", 100, 400, 600)],
            ErasePatches = [new SfxErasePatch("sfx-FX001", 1, 1, 2, 2, W, H), new SfxErasePatch("other", 3, 3, 2, 2, W, H)],
        });

        await Run(t, [a], eraser: _ => new FakeEraser(new Rect(24, 34, 6, 6)));

        var patches = Saved(a).ErasePatches;
        Assert.Equal(["other", "sfx-FX001"], patches.Select(p => p.Id));
        Assert.True(patches[1].W > 2);
    }

    /// <summary>그림 대역 — 초록 바탕에 검은 네모를 돌려주고 받은 것을 적음</summary>
    private sealed class FakeImages : ISfxImageClient
    {
        public readonly List<(string Prompt, int Images)> Calls = [];
        public Func<int, Exception?>? Fail;
        public bool Disposed;
        public int Delay, Running, MostAtOnce;

        public async Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
        {
            Calls.Add((prompt, pngs.Count));
            if (Fail?.Invoke(Calls.Count) is { } ex) throw ex;
            if (pngs.Count == 2) return (Erased ?? WhiteWhereAllowed)(pngs[0], pngs[1]);
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref Running));
            try { if (Delay > 0) await Task.Delay(Delay, ct); }
            finally { Interlocked.Decrement(ref Running); }
            return Png();
        }

        /// <summary>지우기 청에 돌려줄 그림을 짓는 것 (조각, 마스크 → 그림) — 기본은 허용한 자리를 흰색으로</summary>
        public Func<byte[], byte[], byte[]>? Erased;

        public static byte[] WhiteWhereAllowed(byte[] crop, byte[] mask)
        {
            using var c = Cv2.ImDecode(crop, ImreadModes.Color);
            using var m = Cv2.ImDecode(mask, ImreadModes.Grayscale);
            c.SetTo(Scalar.All(255), m);
            Cv2.ImEncode(".png", c, out var png);
            return png;
        }

        private static byte[] Png()
        {
            using var m = new Mat(64, 64, MatType.CV_8UC3, new Scalar(0, 255, 0));
            Cv2.Rectangle(m, new Rect(16, 16, 32, 32), new Scalar(17, 17, 17), -1);
            Cv2.ImEncode(".png", m, out var png);
            return png;
        }

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private static async Task<SfxRunOutcome> RunWithCodexErase(TempDir t, IReadOnlyList<SfxPageRef> chapter, FakeImages images)
    {
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new FakeTranslator()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };
        return await run.RunAsync(Settings(t), chapter, SfxReviewDraft.Build(chapter).Commit(), new SfxRunOptions(true, CodexErase: true), null, default);
    }

    /// <summary>번역 글자가 안 덮는 쪽 구석의 밝기 (상자 안, 왼쪽 위)</summary>
    private static Vec3b CornerOf(SfxPageRef p, double boxX = 100) { using var r = ImgIo.Read(p.OutPath); return r.At<Vec3b>(H * 102 / 1000, (int)(W * (boxX + 2) / 1000)); }

    [Fact]
    public async Task CodexErase_PastesOnlyTheChangedPixelsInsideTheBox()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 300, 300, 300)] });
        using var before = ImgIo.Read(a.OutPath);
        // 받은 그림: 허용한 자리는 흰색 + 허용 밖(상자 왼쪽)에도 흰 얼룩 하나
        var images = new FakeImages
        {
            Erased = (crop, mask) =>
            {
                using var c = Cv2.ImDecode(FakeImages.WhiteWhereAllowed(crop, mask), ImreadModes.Color);
                Cv2.Rectangle(c, new Rect(10, 60, 12, 20), Scalar.All(255), -1);
                Cv2.ImEncode(".png", c, out var png);
                return png;
            },
        };

        var outcome = await RunWithCodexErase(t, [a], images);

        Assert.Equal(SfxRunState.Completed, outcome.State);
        Assert.Empty(outcome.Warnings);
        var call = Assert.Single(images.Calls);
        Assert.StartsWith("Remove all lettering within the WHITE permitted region in image 2", call.Prompt);
        Assert.Contains("\"sourceText\":\"ドン\"", call.Prompt);
        Assert.Equal(2, call.Images);
        var patch = Assert.Single(Saved(a).ErasePatches);
        Assert.Equal("sfx-FX001", patch.Id);
        // 지운 조각으로 봄 (결과물은 번역 글자가 덮어 글꼴에 따라 달라짐): 상자 안쪽은 받은 흰색이 불투명, 상자 밖의 얼룩은 투명
        using var piece = ImgIo.Read(LayerOf(a, "sfx-FX001").Replace(".sfx-layer-", ".sfx-erase-"), ImreadModes.Unchanged);
        var inside = piece.At<Vec4b>(H * 330 / 1000 - patch.Y, W * 330 / 1000 - patch.X);
        Assert.True(inside.Item0 > 240 && inside.Item1 > 240 && inside.Item2 > 240 && inside.Item3 > 200, inside.ToString());
        Assert.Equal(0, piece.At<Vec4b>(H * 250 / 1000 - patch.Y, W * 250 / 1000 - patch.X).Item3);
        using var baseNow = ImgIo.Read(LetterSidecar.BasePathFor(a.OutPath));
        Assert.Equal(before.At<Vec3b>(H * 330 / 1000, W * 330 / 1000), baseNow.At<Vec3b>(H * 330 / 1000, W * 330 / 1000));   // 식자 전 원고는 안 고침
    }

    [Fact]
    public async Task CodexErase_NothingChanged_WarnsAndWritesNoPatch()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 300, 300, 300)] });
        var images = new FakeImages { Erased = (crop, _) => crop };

        var outcome = await RunWithCodexErase(t, [a], images);

        Assert.Contains(outcome.Warnings, w => w.Contains("지워지지 않았다냥"));
        Assert.Empty(Saved(a).ErasePatches);
        Assert.Single(Saved(a).Blocks);
    }

    [Fact]
    public async Task CodexErase_LeavesTheOtherEffectsBoxAlone()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 300, 200, 300), Region("FX002", 520, 200, 300)] });
        var seen = new List<byte[]>();
        var images = new FakeImages { Erased = (crop, mask) => { seen.Add(mask); return FakeImages.WhiteWhereAllowed(crop, mask); } };

        await RunWithCodexErase(t, [a], images);

        Assert.Equal(2, seen.Count);
        // 첫 블록의 허용 마스크에서 둘째 블록 상자 쪽(오른쪽 끝)은 검정
        using var m = Cv2.ImDecode(seen[0], ImreadModes.Grayscale);
        using var first = new Mat(m, new Rect(0, 0, m.Width / 2, m.Height));
        Assert.True(Cv2.CountNonZero(first) > 0);
        Assert.Equal(2, Saved(a).ErasePatches.Count);
    }

    [Fact]
    public async Task CodexErase_UsageLimit_StopsAndSkipsDrawing()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 300, 300, 300)] });
        var images = new FakeImages { Fail = _ => new CodexException("한도", usageLimit: true) };
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new FakeTranslator()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };

        var outcome = await run.RunAsync(Settings(t), [a], SfxReviewDraft.Build([a]).Commit(), new SfxRunOptions(true, Image: true, CodexErase: true), null, default);

        Assert.Single(images.Calls);
        Assert.Equal((SfxRunState.Failed, 0, 0), (outcome.State, outcome.Translated, outcome.Drawn));
        Assert.Empty(Saved(a).Blocks);   // 그림으로 못 바꾼 효과음은 번역 글자 없이 원문 그대로 (사용자 결정)
    }

    [Fact]
    public async Task Image_AsksForTwoAtOnce_NeverMore()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 60), Region("FX002", 300, 60), Region("FX003", 500, 60), Region("FX004", 700, 60)] });
        var images = new FakeImages { Delay = 150 };

        var outcome = await RunWithImages(t, [a], images);

        Assert.Equal(4, outcome.Drawn);
        Assert.Equal(2, images.MostAtOnce);
        Assert.All(Saved(a).Blocks, b => Assert.NotNull(b.Layer));
    }

    private static async Task<SfxRunOutcome> RunWithImages(TempDir t, IReadOnlyList<SfxPageRef> chapter, FakeImages images, CancellationToken ct = default,
        FakeTranslator? fake = null)
    {
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(fake ?? new FakeTranslator()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };
        return await run.RunAsync(Settings(t), chapter, SfxReviewDraft.Build(chapter).Commit(), new SfxRunOptions(false, Image: true), null, ct);
    }

    private static string LayerOf(SfxPageRef p, string blockId) => Path.Combine(Path.GetDirectoryName(SfxSidecar.JsonPathFor(p.OutPath))!,
        Path.GetFileNameWithoutExtension(p.OutPath) + $".sfx-layer-{blockId}.png");

    [Fact]
    public async Task Image_DrawsALayerPerBlock_AndTheResultShowsIt()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001"), Region("FX002", 400)] });
        var images = new FakeImages();

        var outcome = await RunWithImages(t, [a], images);

        Assert.Equal((SfxRunState.Completed, 2, 2), (outcome.State, outcome.Translated, outcome.Drawn));
        Assert.Empty(outcome.Warnings);
        Assert.True(images.Disposed);
        Assert.Equal(2, images.Calls.Count);
        Assert.All(images.Calls, c => { Assert.Contains("Render exactly \"쾅\"", c.Prompt); Assert.Equal(1, c.Images); });
        var saved = Saved(a);
        Assert.All(saved.Blocks, b => Assert.Equal(new SfxLayer(true, "ドン", "쾅"), b.Layer));
        using var layer = ImgIo.Read(LayerOf(a, "sfx-FX001"), ImreadModes.Unchanged);
        Assert.Equal(MatType.CV_8UC4, layer.Type());
        Assert.Equal(0, layer.At<Vec4b>(0, 0).Item3);
        // 결과물에 그림이 얹힘 (상자 한가운데가 그림의 검은 네모)
        using var result = ImgIo.Read(a.OutPath);
        var mid = result.At<Vec3b>(H * 150 / 1000, W * 150 / 1000);
        Assert.True(mid.Item0 < 60 && mid.Item1 < 60 && mid.Item2 < 60, mid.ToString());
    }

    [Fact]
    public async Task Image_ThinBox_IsWidened_AndKeepsTheSourceBox()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 50, 600)] });

        await RunWithImages(t, [a], new FakeImages());

        var block = Saved(a).Blocks.Single();
        Assert.Equal(new SfxBox(100, 100, 50, 600), block.SourceBox);
        Assert.True(block.Box.W > 50 && block.Box.X < 100, block.Box.ToString());
        Assert.Equal(600, block.Box.H, 6);
    }

    [Fact]
    public async Task Image_OneBlockFails_ThatBlockGoesBackToTheSource_TheRestIsDrawn()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001"), Region("FX002", 400)] });
        var images = new FakeImages { Fail = n => n == 1 ? new SfxImageRefusedException("거절", sexual: false) : null };

        var outcome = await RunWithImages(t, [a], images);

        // 그림을 못 그린 효과음은 번역 글자를 남기지 않고 원문 그대로 — 후보로 되돌아가 다시 보낼 수 있음 (사용자 결정)
        Assert.Equal((SfxRunState.Partial, 1, 1), (outcome.State, outcome.Translated, outcome.Drawn));
        Assert.Contains(outcome.Warnings, w => w.Contains("거절") && w.Contains("ドン") && w.Contains("원문 그대로"));
        var saved = Saved(a);
        var block = Assert.Single(saved.Blocks);
        Assert.Equal("sfx-FX002", block.Id);
        Assert.NotNull(block.Layer);
        Assert.Equal(["FX002"], saved.ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal(1, outcome.Remaining);   // FX001은 다시 대기
        Assert.False(File.Exists(LayerOf(a, "sfx-FX001")));
    }


    [Fact]
    public async Task Image_SourceGoneWhenDrawingStarts_WarnsAndLeavesTheSourceAsItWas()
    {
        // 번역을 저장한 뒤 그리려는데 원고를 못 읽음(동기화·백신이 쥠·사라짐) — 던지지 않고 그 쪽만 글자로 남김 (끝 글·경고가 그대로 나오게)
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001"), Region("FX002", 400)] });
        var images = new FakeImages();
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new FakeTranslator()),
            ImageOverride = (_, _) => { File.Delete(a.Source); return Task.FromResult<ISfxImageClient>(images); },
        };

        var outcome = await run.RunAsync(Settings(t), [a], SfxReviewDraft.Build([a]).Commit(), new SfxRunOptions(false, Image: true), null, default);

        Assert.Equal((0, 0), (outcome.Translated, outcome.Drawn));
        Assert.Contains(outcome.Warnings, w => w.Contains("원고를 읽지 못해"));
        Assert.Empty(images.Calls);
        Assert.Empty(Saved(a).Blocks);   // 그 쪽의 효과음은 원문 그대로
    }

    [Fact]
    public async Task Image_UsageLimit_StopsDrawing_LeavesTheSourceAsItWas()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001", 100, 60), Region("FX002", 300, 60), Region("FX003", 500, 60), Region("FX004", 700, 60)] });
        var images = new FakeImages { Fail = _ => new CodexException("한도", usageLimit: true) };

        var outcome = await RunWithImages(t, [a], images);

        Assert.InRange(images.Calls.Count, 1, 2);   // 한도에 걸리면 남은 블록은 안 보냄 (같이 보낸 둘까지만)
        Assert.Equal((SfxRunState.Failed, 0, 0), (outcome.State, outcome.Translated, outcome.Drawn));
        Assert.Empty(Saved(a).Blocks);
        Assert.Equal(4, outcome.Remaining);
        Assert.Single(outcome.Warnings);
        Assert.Contains("원문 그대로", outcome.Error);
    }

    [Fact]
    public async Task Image_StartFails_WarnsAndLeavesTheSourceAsItWas()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });
        var run = new SfxTranslateRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new FakeTranslator()),
            ImageOverride = (_, _) => throw new CodexException("못 띄움"),
        };

        var outcome = await run.RunAsync(Settings(t), [a], SfxReviewDraft.Build([a]).Commit(), new SfxRunOptions(false, Image: true), null, default);

        Assert.Equal((SfxRunState.Failed, 0, 0), (outcome.State, outcome.Translated, outcome.Drawn));
        Assert.Contains(outcome.Warnings, w => w.Contains("못 띄움"));
        Assert.Empty(Saved(a).Blocks);
    }

    [Fact]
    public async Task Image_Off_NeverStartsTheImageClient()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001")] });

        var (outcome, _, _) = await Run(t, [a]);

        Assert.Equal(0, outcome.Drawn);
        Assert.Null(Saved(a).Blocks.Single().Layer);
    }

    [Fact]
    public async Task Image_Cancelled_KeepsWhatWasDrawn()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [Region("FX001"), Region("FX002", 400)] });
        using var cts = new CancellationTokenSource();
        var images = new FakeImages { Fail = n => { if (n == 2) { cts.Cancel(); return new OperationCanceledException(cts.Token); } return null; } };

        var outcome = await RunWithImages(t, [a], images, cts.Token);

        Assert.Equal((SfxRunState.Cancelled, 1), (outcome.State, outcome.Drawn));
        Assert.NotNull(Assert.Single(Saved(a).Blocks).Layer);   // 그린 것만 남고, 못 그린 것은 원문 그대로
    }

    [Fact]
    public void SfxBlock_OldJson_LoadsWithDefaults()
    {
        var block = JsonSerializer.Deserialize<SfxBlock>("""{"Id":"b1","RegionId":"FX001","Box":{"X":1,"Y":2,"W":3,"H":4},"SourceText":"ドン","Translation":"쾅","Layer":null}""")!;

        Assert.Equal(("sound", 1d, "horizontal"), (block.Verdict, block.Confidence, block.Direction));
    }
}
