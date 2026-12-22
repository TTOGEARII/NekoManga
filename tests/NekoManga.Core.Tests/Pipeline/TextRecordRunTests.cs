using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>러너의 제목·그림 속 글 기록 (작업 11): Codex가 준비된 번역 작업만 후보를 .text.json에 남기고, 자동이면 보낼 제목을 골라 번역기가 원문 그대로 두게 함.
/// 끝난 제목은 Codex와 상관없이 비켜 두고 얹으며, 번역본 가져오기 작업은 글 기록을 끔. 번역 단계·Codex 준비는 대역으로 — 모델 없이 러너만 봄</summary>
[Collection(EnvCollection.Name)]   // Codex 준비 대역(정적)·환경 변수를 바꿈
public class TextRecordRunTests : IDisposable
{
    private const int W = 100, H = 100;
    private static readonly Rect TitleAt = new(10, 10, 40, 20), DialogueAt = new(60, 60, 30, 30);
    private static readonly Vec3b Red = new(0, 0, 255);

    public void Dispose() => PipelineRunner.CodexReadyOverride = null;

    private static void Ready(bool ready) => PipelineRunner.CodexReadyOverride = () => ready;

    private static AppSettings Settings(TempDir t, bool auto = false) => new()
    {
        EnableTranslate = true, EnableDecensor = false, EnableAutoColor = false, OnnxGpu = "Off",
        RuntimeRoot = t.At("runtime"), OutputRoot = "", TranslateTarget = "ko", TitleAutoOn = auto,
    };

    private static TextBlockInfo Dialogue() =>
        new(DialogueAt.X, DialogueAt.Y, DialogueAt.Right, DialogueAt.Bottom, "あ", "아", 12, false, "#000000");

    private static TitleGroup Group(int id, Rect box, bool titlePage = true, string text = "有料少女") =>
        new(id, box, [id], [], [new TitlePart(box, text)], text, titlePage);

    /// <summary>제목 쪽 — 로고 묶음 하나 (TitleAt)</summary>
    private static PageTitles TitlePage() => new(W, H, [Group(0, TitleAt)]);

    /// <summary>번역 단계 대역 — 대사 자리를 흰색으로 지운 그림과 블록을 돌려주고, 부른 쪽이 고르는 함수를 넘기면 찾은 묶음으로 불러 고른 것을 적음.
    /// 찾은 묶음이 있으면 후보도 돌려줌 (러너가 쓸지를 정함), 그림 속 글은 <see cref="Art"/> 그대로</summary>
    private sealed class TranslateStub
    {
        public readonly List<PipelineRunner.TranslateCall> Calls = [];
        public readonly List<TitleKeep?> Kept = [];
        public IReadOnlyList<TextBlockInfo> Blocks = [Dialogue()];
        public Func<PipelineRunner.TranslateCall, PageTitles?> TitlesOf = _ => TitlePage();
        public IReadOnlyList<ArtBlock> Art = [];
        /// <summary>원문 언어가 아니라 빠진 블록 — 있으면 그림 속 글을 번역기와 같은 함수(TextsOf)로 지음</summary>
        public IReadOnlyList<(DetectedBlock Box, string Text)>? Rejected;
        /// <summary>번역기처럼 끝난 자리에 덮인 블록은 원문 그대로 두고(UnderFinished) 전에 고친 글을 옮김(CarryEdits)</summary>
        public bool AsTranslator;

        public PageTranslation Invoke(PipelineRunner.TranslateCall call)
        {
            Calls.Add(call);
            var titles = TitlesOf(call);
            var keep = call.Titles != null && titles != null ? call.Titles(titles) : null;
            Kept.Add(keep);
            using var img = ImgIo.Read(call.Work);
            var blocks = Blocks;
            if (AsTranslator && keep != null)
            {
                var px = EmbeddedTranslator.KeepRegionsPx(keep, img.Width, img.Height);
                blocks = [.. blocks.Where(b => !EmbeddedTranslator.UnderFinished(new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1), b.SourceText, px, keep))];
            }
            if (AsTranslator && call.Previous is { Count: > 0 } previous) blocks = TextBlockInfo.CarryEdits(blocks, previous, out _);
            foreach (var b in blocks) Cv2.Rectangle(img, new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1), Scalar.White, -1);
            Directory.CreateDirectory(call.WorkDir);
            var path = Path.Combine(call.WorkDir, call.Key + ".inpainted.png");
            ImgIo.Write(path, img);
            return new PageTranslation(path, blocks, Width: img.Width, Height: img.Height,
                Texts: titles == null ? null
                    : Rejected != null ? EmbeddedTranslator.TextsOf(titles, keep ?? TitleKeep.None, [], [], Rejected)
                    : new PageTexts(titles, keep?.GroupIds ?? [], Art));
        }
    }

    private static PipelineRunner Runner(AppSettings s, TempDir t, TranslateStub tr) =>
        new(s) { WorkRootOverride = t.At("work"), TranslatePageOverride = tr.Invoke };

    private static async Task<ProgressLog> Run(PipelineRunner runner, params string[] src)
    {
        var log = new ProgressLog();
        await runner.RunAsync(src, log, CancellationToken.None);
        foreach (var f in src) Assert.Null(log.FinalOf(f).Error);
        return log;
    }

    private static string Page(TempDir t, string name = "01.png", int seed = 1) => WriteImageFile(t.At("vol1", name), seed, W, H);

    private static Vec3b PixelOf(string file, Rect at)
    {
        using var img = ImgIo.Read(file);
        return img.At<Vec3b>(at.Y + 2, at.X + 2);
    }

    /// <summary>앞 작업이 끝낸 제목 — 결과 블록과 그 그림(빨강)만 (지운 조각 없음)</summary>
    private static TextSidecar Finished(string outPath, string src, Rect at, int w = W, int h = H)
    {
        using var size = new Mat(h, w, MatType.CV_8UC3, Scalar.All(0));
        using var layer = new Mat(at.Height, at.Width, MatType.CV_8UC4, new Scalar(0, 0, 255, 255));
        return TextLayersTests.WriteText(outPath, src, size, null, null, at.Location, layer);
    }

    [Theory]
    [InlineData(true)]    // 설치 확인 그대로 (시험 폴더엔 Codex가 없음)
    [InlineData(false)]   // 대역으로 준비 안 됨
    public async Task Run_CodexNotReady_WritesNoTextRecord(bool realCheck)
    {
        using var t = new TempDir();
        var src = Page(t);
        if (!realCheck) Ready(false);
        var tr = new TranslateStub();   // 번역기가 후보를 돌려줘도

        using (var runner = Runner(Settings(t, auto: true), t, tr)) await Run(runner, src);

        Assert.Null(Assert.Single(tr.Calls).Titles);   // 번역기는 묶음을 찾지도 않음 (지금과 같음)
        Assert.Equal(["01.png", @"vol1_neko\.neko\01.base.png", @"vol1_neko\.neko\01.json", @"vol1_neko\.neko\01.owner", @"vol1_neko\01.png"],
            FilesUnder(t.At("vol1")));
    }

    [Fact]
    public async Task Run_ReadyNotLoggedIn_WritesCandidatesOnly()
    {
        // 자동이 안 도는 작업: 결과물·식자 정보는 준비 안 된 작업과 바이트가 같고 후보 기록만 생김
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: false);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Ready(false);
        using (var runner = Runner(s, t, new TranslateStub())) await Run(runner, src);
        var png = File.ReadAllBytes(outPath);
        var letter = File.ReadAllBytes(LetterSidecar.JsonPathFor(outPath));
        Assert.False(File.Exists(TextSidecar.JsonPathFor(outPath)));

        Ready(true);
        var tr = new TranslateStub();
        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        Assert.Equal(png, File.ReadAllBytes(outPath));
        Assert.Equal(letter, File.ReadAllBytes(LetterSidecar.JsonPathFor(outPath)));
        var keep = Assert.Single(tr.Kept);
        Assert.NotNull(keep);
        Assert.Empty(keep.GroupIds);
        Assert.Empty(keep.Regions);
        var record = TextSidecar.Load(outPath, src)!;
        var region = Assert.Single(record.Regions);
        Assert.Equal(("T001", TextKind.Title, false, true), (region.Id, region.Kind, region.Auto, region.TitlePage));
        Assert.Empty(record.Blocks);
    }

    [Fact]
    public async Task Run_Ready_NothingFound_WritesNoRecord()
    {
        // 옛 기록도 찾은 후보도 없으면 새 파일을 안 만듦
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        Ready(true);
        var tr = new TranslateStub { TitlesOf = _ => new PageTitles(W, H, []) };

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        Assert.NotNull(Assert.Single(tr.Calls).Titles);
        Assert.False(File.Exists(TextSidecar.JsonPathFor(PipelineRunner.OutputPathFor(s, src))));
    }

    [Fact]
    public async Task Run_SameCandidatesAgain_DoesNotRewrite()
    {
        // 같은 후보를 또 찾으면 기록을 다시 쓰지 않음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        var json = TextSidecar.JsonPathFor(PipelineRunner.OutputPathFor(s, src));
        Ready(true);
        using (var runner = Runner(s, t, new TranslateStub())) await Run(runner, src);
        var bytes = File.ReadAllBytes(json);
        var written = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(json, written);

        using (var runner = Runner(s, t, new TranslateStub())) await Run(runner, src);

        Assert.Equal(bytes, File.ReadAllBytes(json));
        Assert.Equal(written, File.GetLastWriteTimeUtc(json));
    }

    [Fact]
    public async Task Run_Auto_ChosenGroupMarkedAuto()
    {
        // 제목 쪽의 묶음은 보낼 것으로 골라 Auto, 제목 쪽이 아닌 쪽의 큰 글은 그림 속 글 후보 (안 고름)
        using var t = new TempDir();
        var p1 = Page(t, "01.png", 1);
        var p2 = Page(t, "02.png", 2);
        var s = Settings(t, auto: true);
        Ready(true);
        var tr = new TranslateStub { TitlesOf = call => call.Order == 0 ? TitlePage() : new PageTitles(W, H, [Group(0, TitleAt, titlePage: false, text: "看板")]) };

        using (var runner = Runner(s, t, tr)) await Run(runner, p1, p2);

        Assert.Equal([0], tr.Kept[0]!.GroupIds);
        Assert.Empty(tr.Kept[1]!.GroupIds);
        var title = Assert.Single(TextSidecar.Load(PipelineRunner.OutputPathFor(s, p1), p1)!.Regions);
        Assert.Equal(("T001", TextKind.Title, "有料少女", true, true), (title.Id, title.Kind, title.RecognizedText, title.Auto, title.TitlePage));
        Assert.Equal(new SfxBox(100, 100, 400, 200), title.Box);
        Assert.Equal([new TextRegionHint(new SfxBox(100, 100, 400, 200), "有料少女")], title.Hints!);
        var art = Assert.Single(TextSidecar.Load(PipelineRunner.OutputPathFor(s, p2), p2)!.Regions);
        Assert.Equal((TextKind.Art, "看板", false, false), (art.Kind, art.RecognizedText, art.Auto, art.TitlePage));
    }

    [Fact]
    public async Task Run_Auto_BudgetSharedAcrossTheJob_SixOfSeven()
    {
        // 자동은 한 작업에 6개까지 — 쪽마다 새로 세지 않음 (검열 제거와 같이 켠 두 단계 흐름)
        using var t = new TempDir();
        var pages = Enumerable.Range(1, 7).Select(n => Page(t, $"{n:D2}.png", n)).ToArray();
        var s = Settings(t, auto: true);
        s.EnableDecensor = true;
        s.DecensorMode = "Basic";
        s.DecensorReview = false;
        s.CollectCorrections = false;
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        Ready(true);
        var tr = new TranslateStub();

        using (var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work"), DetectorOverride = (_, _) => null, TranslatePageOverride = tr.Invoke })
            await Run(runner, pages);

        var chosen = tr.Calls.Zip(tr.Kept, (c, k) => (c.Order, Count: k!.GroupIds.Count)).OrderBy(x => x.Order).Select(x => x.Count);
        Assert.Equal([1, 1, 1, 1, 1, 1, 0], chosen);
        Assert.Equal([true, true, true, true, true, true, false],
            pages.Select(p => TextSidecar.Load(PipelineRunner.OutputPathFor(s, p), p)!.Regions.Single().Auto));
    }

    [Fact]
    public async Task Run_FinishedResult_KeptAndDrawnOnRerun()
    {
        // 끝난 제목은 Codex가 준비 안 된 작업에서도 번역기가 비켜 두고 결과물에 얹음 — 기록은 안 고침
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var done = Finished(outPath, src, TitleAt);
        var before = File.ReadAllBytes(TextSidecar.JsonPathFor(outPath));
        Ready(false);
        var tr = new TranslateStub();

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        var keep = Assert.Single(tr.Kept);
        Assert.NotNull(keep);
        Assert.Empty(keep.GroupIds);
        Assert.Equal([new Rect2d(100, 100, 400, 200)], keep.Regions);
        Assert.Equal(done.Blocks[0].Box.ToRect2d(), keep.Regions[0]);
        Assert.Equal(Red, PixelOf(outPath, TitleAt));
        Assert.Equal(before, File.ReadAllBytes(TextSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public async Task Run_FinishedResult_ReadyAuto_NotSentAgain_ResultKept()
    {
        // 자동이 도는 작업도 끝난 자리의 묶음은 다시 안 보냄 — 후보는 옛 id를 이어받아 끝난 것으로 남음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Finished(outPath, src, TitleAt);
        Ready(true);
        var tr = new TranslateStub();

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        Assert.Empty(tr.Kept.Single()!.GroupIds);
        var record = TextSidecar.Load(outPath, src)!;
        var region = Assert.Single(record.Regions);
        Assert.Equal(("T001", false), (region.Id, region.Auto));
        Assert.Equal("T001", Assert.Single(record.ResolvedRegions).RegionId);
        Assert.Equal("txt-T001", Assert.Single(record.Blocks).Id);
        Assert.Equal(Red, PixelOf(outPath, TitleAt));
    }

    /// <summary>제목 자리(TitleAt)에 반쯤 덮인 대사 · 거의 다 덮인 대사 · 먼 대사</summary>
    private static readonly TextBlockInfo HalfUnder = new(35, 20, 65, 40, "いい", "이이", 12, false, "#000000"),
        MostlyUnder = new(12, 12, 32, 26, "うう", "우우", 12, false, "#000000"), Away = new(60, 60, 90, 90, "え", "에", 12, false, "#000000");

    /// <summary>대사 셋이 든 쪽을 돌린 뒤, 창에서 보낸 제목(TitleAt)이 반쯤·거의 다 덮인 대사를 숨긴 것처럼 기록·식자 정보를 지음 (거의 다 덮인 대사는 번역을 고쳐 둠)</summary>
    /// <returns>원고·결과 경로·설정</returns>
    private static async Task<(string Src, string OutPath, AppSettings S)> HiddenByWindowSend(TempDir t)
    {
        var src = Page(t);
        var s = Settings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Ready(false);
        using (var runner = Runner(s, t, new TranslateStub { Blocks = [HalfUnder, MostlyUnder, Away] })) await Run(runner, src);
        var record = Finished(outPath, src, TitleAt);
        TextSidecar.Write(outPath, record with
        {
            ResolvedRegions = [new TextResolved("T001", "txt-T001", false, DateTime.UnixEpoch)],
            HiddenDialogue = [new TextHiddenDialogue("txt-T001", new SfxBox(350, 200, 300, 200), "いい"), new TextHiddenDialogue("txt-T001", new SfxBox(120, 120, 200, 140), "うう")],
        });
        var letter = LetterSidecar.Load(outPath)!;
        (letter with { Blocks = [HalfUnder with { Hidden = true }, MostlyUnder with { Hidden = true, Translation = "고친 글", Machine = "우우" }, Away] }).Save(outPath);
        return (src, outPath, s);
    }

    [Fact]
    public async Task Run_ReRun_KeepsWindowHiddenDialogueHidden()
    {
        // 창에서 보낸 제목이 숨긴 대사는 다시 번역해도 숨김 — 반쯤 덮인 것은 다시 숨기고, 거의 다 덮인 것도 원문으로 빠지지 않고 번역한 뒤 숨김 (기록은 안 고침)
        using var t = new TempDir();
        var (src, outPath, s) = await HiddenByWindowSend(t);
        var json = File.ReadAllBytes(TextSidecar.JsonPathFor(outPath));

        using (var runner = Runner(s, t, new TranslateStub { Blocks = [HalfUnder, MostlyUnder, Away], AsTranslator = true })) await Run(runner, src);

        Assert.Equal([("いい", true), ("うう", true), ("え", false)], LetterSidecar.Load(outPath)!.Blocks.Select(b => (b.SourceText, b.Hidden)));
        Assert.Equal(json, File.ReadAllBytes(TextSidecar.JsonPathFor(outPath)));
        Assert.Equal(Red, PixelOf(outPath, TitleAt));
    }

    [Fact]
    public async Task Revert_AfterReRun_UnhidesDialogue()
    {
        // 다시 번역한 뒤에 되돌려도 숨긴 대사가 다 돌아오고, 고쳐 둔 번역도 남음
        using var t = new TempDir();
        var (src, outPath, s) = await HiddenByWindowSend(t);
        using (var runner = Runner(s, t, new TranslateStub { Blocks = [HalfUnder, MostlyUnder, Away], AsTranslator = true })) await Run(runner, src);

        TextSendRun.Revert(outPath, src, "T001", s);

        Assert.Equal([("いい", false, "이이"), ("うう", false, "고친 글"), ("え", false, "에")],
            LetterSidecar.Load(outPath)!.Blocks.Select(b => (b.SourceText, b.Hidden, b.Translation)));
        Assert.Empty(TextSidecar.Load(outPath, src)!.HiddenDialogue);
    }

    [Fact]
    public async Task Run_TitleOnlyPageWithChosenGroup_WritesLetterSidecar()
    {
        // 대사가 없어도 보낼 제목을 고른 쪽은 블록 없는 식자 정보를 남김 (작업 끝 제목 걸음이 그림을 얹을 바탕)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Ready(true);

        using (var runner = Runner(s, t, new TranslateStub { Blocks = [] })) await Run(runner, src);

        var letter = LetterSidecar.Load(outPath);
        Assert.NotNull(letter);
        Assert.Empty(letter.Blocks);
        Assert.True(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.True(Assert.Single(TextSidecar.Load(outPath, src)!.Regions).Auto);

        // 자동이 아니면 지금처럼 식자 정보 없이 끝남
        using var t2 = new TempDir();
        var src2 = Page(t2);
        var s2 = Settings(t2, auto: false);
        using (var runner = Runner(s2, t2, new TranslateStub { Blocks = [] })) await Run(runner, src2);
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(PipelineRunner.OutputPathFor(s2, src2))));
    }

    [Fact]
    public async Task Run_BrokenTextRecord_WarnsAndKeepsFile()
    {
        // 깨진 기록: 작업은 멈추지 않고, 덮지 않고, 경고는 한 번 — 그 쪽은 비켜 두지도 고르지도 않음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var json = TextSidecar.JsonPathFor(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(json)!);
        File.WriteAllText(json, "{ broken");
        var before = File.ReadAllBytes(json);
        Ready(true);
        var tr = new TranslateStub();

        ProgressLog log;
        using (var runner = Runner(s, t, tr)) log = await Run(runner, src);

        Assert.Null(Assert.Single(tr.Calls).Titles);
        Assert.Equal(before, File.ReadAllBytes(json));
        const string broken = "제목·글 기록(.neko 폴더의 01.text.json)이 깨졌다냥 — 지우면 다음 번역 때 새로 짓는다냥.";
        Assert.Single(log.Items, p => p.Percent == -1 && p.Stage == broken);
        Assert.Contains(broken, log.FinalOf(src).Stage);
    }

    [Fact]
    public async Task Run_LockedTextRecord_FailsThePage_BeforeWritingAnything()
    {
        // 쥐인 기록은 없는 셈 치지 않음 — 끝난 제목 자리를 대사로 번역해 덮지 않게 번역을 부르기 전에 그 쪽의 실패
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Finished(outPath, src, TitleAt);
        var json = TextSidecar.JsonPathFor(outPath);
        var before = File.ReadAllBytes(json);
        Ready(false);
        var log = new ProgressLog();
        var tr = new TranslateStub();

        using (new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var runner = Runner(s, t, tr))
            await runner.RunAsync([src], log, CancellationToken.None);

        Assert.Equal("제목·글 기록(.neko 폴더의 01.text.json)을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 잠시 뒤 다시 해 줘냥.", log.FinalOf(src).Error);
        Assert.Empty(tr.Calls);
        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
        Assert.Equal(before, File.ReadAllBytes(json));
    }

    [Fact]
    public async Task Run_LetteringFails_RecordAlreadyOn_StaysOn()
    {
        // 이번 작업이 켜지 않은 기록은 식자가 실패해도 안 끔 (되돌리는 것은 이번에 켠 것뿐)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Finished(outPath, src, TitleAt);
        var before = File.ReadAllBytes(TextSidecar.JsonPathFor(outPath));
        Ready(false);
        var log = new ProgressLog();

        using (new FileStream(SfxFiles.ForOut(outPath, TextSidecar.FilesKind).Layer("txt-T001"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (var runner = Runner(s, t, new TranslateStub()))
            await runner.RunAsync([src], log, CancellationToken.None);

        Assert.NotNull(log.FinalOf(src).Error);   // 글 그림이 쥐여 식자가 실패함
        Assert.Equal(before, File.ReadAllBytes(TextSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public async Task Run_Auto_SkipsGroupsUnderSfxResultsAndEditedDialogue()
    {
        // 효과음 결과(A)·전에 고친 대사(B)와 겹치는 묶음은 자동으로 안 보내고 창 후보로 둠, 안 겹치는 C만
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        s.SfxMode = "Review";
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", KoharuLayout.ModelFile), 64);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with { Blocks = [new SfxBlock("b1", "FX001", new SfxBox(100, 100, 400, 200), "ドン", "쾅")] });
        var b = new Rect(10, 60, 40, 20);
        new LetterSidecar(src, W, H, LetterSidecar.BasePathFor(outPath), [new TextBlockInfo(b.X, b.Y, b.Right, b.Bottom, "あ", "고친 글", 12, false, "#000000", Machine: "기계 글")],
            SrcLen: MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
        Ready(true);
        var tr = new TranslateStub { TitlesOf = _ => new PageTitles(W, H, [Group(0, TitleAt), Group(1, b), Group(2, new Rect(55, 10, 40, 20))]) };

        using (var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), TranslatePageOverride = tr.Invoke,
            KoharuOverride = _ => throw new InvalidOperationException("효과음 기록이 있어 다시 찾지 않음"),   // loc:none
        })
            await Run(runner, src);

        Assert.Equal([2], tr.Kept.Single()!.GroupIds);
    }

    [Fact]
    public async Task Run_SendMask_OnlyConfirmedPagesAndUntouchedGroups()
    {
        // 보내기 전 가리기를 켠 자동: 가림을 확인한 쪽만, 가린 자리에 닿는 묶음은 빼고
        using var t = new TempDir();
        var p1 = Page(t, "01.png", 1);
        var p2 = Page(t, "02.png", 2);
        var store = new SfxMaskStore();
        store.SetConfirmed(p1, SfxMaskStore.Fingerprint(p1), [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(12, 12), new SfxMaskPoint(20, 20)])]);
        store.Save(t.At("sfx-masks.json"));
        var s = Settings(t, auto: true);
        s.SfxSendMask = true;
        Ready(true);
        var tr = new TranslateStub { TitlesOf = _ => new PageTitles(W, H, [Group(0, TitleAt), Group(1, new Rect(10, 60, 40, 20))]) };
        var settingsBefore = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", t.At("settings.json"));   // 가림 저장소는 설정 파일 곁
        try
        {
            using var runner = Runner(s, t, tr);
            await Run(runner, p1, p2);
        }
        finally { Environment.SetEnvironmentVariable("NEKO_SETTINGS", settingsBefore); }

        Assert.Equal([1], tr.Kept[0]!.GroupIds);
        Assert.Empty(tr.Kept[1]!.GroupIds);
    }

    // ── 그림 속 글 후보 ──

    private static readonly Rect SignAt = new(10, 70, 30, 15), CreditAt = new(55, 5, 40, 12);

    private static ArtBlock ArtAt(Rect box, string text, string reason = ArtBlock.TitleKept) => new(box, text, reason);

    /// <summary>제목 묶음 없이 그림 속 글만 돌려주는 번역 대역</summary>
    private static TranslateStub ArtOnly(params ArtBlock[] art) => new() { TitlesOf = _ => new PageTitles(W, H, []), Art = art };

    /// <summary>글 기록의 후보 (기록이 안 써졌으면 실패)</summary>
    private static IReadOnlyList<TextRegion> RegionsOf(string outPath, string src)
    {
        var record = TextSidecar.Load(outPath, src);
        Assert.NotNull(record);
        return record.Regions;
    }

    /// <summary>후보를 보내 끝난 것으로 바꿈 — TextSendRun이 넣는 대로 결과 블록·끝난 표시와 그 그림(빨강)을 적음</summary>
    private static void FinishRegion(string outPath, string src, string regionId, Rect at)
    {
        var record = TextSidecar.Load(outPath, src)!;
        var region = record.Regions.Single(g => g.Id == regionId);
        string id = TextSendRun.BlockHead + regionId;
        var files = SfxFiles.ForOut(outPath, TextSidecar.FilesKind);
        Directory.CreateDirectory(files.Dir);
        using var layer = new Mat(at.Height, at.Width, MatType.CV_8UC4, new Scalar(0, 0, 255, 255));
        Assert.True(ImgIo.Write(files.Layer(id), layer));
        TextSidecar.Write(outPath, record with
        {
            Blocks = [new SfxBlock(id, regionId, region.Box, region.RecognizedText, "간판", new SfxLayer(true, region.RecognizedText, "간판"))],
            ResolvedRegions = [new TextResolved(regionId, id, false, DateTime.UnixEpoch)],
        });
    }

    [Fact]
    public async Task Run_ArtBlocksRecorded()
    {
        // 번역기가 번역도 지우기도 안 한 글(제목 글씨꼴·원문 언어 아님)은 그림 속 글 후보로 남음 — 자동으로 안 보내고 결과물은 후보가 없을 때와 바이트가 같음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Ready(false);
        using (var runner = Runner(s, t, ArtOnly())) await Run(runner, src);
        var png = File.ReadAllBytes(outPath);
        var letter = File.ReadAllBytes(LetterSidecar.JsonPathFor(outPath));
        Assert.False(File.Exists(TextSidecar.JsonPathFor(outPath)));

        Ready(true);
        var tr = ArtOnly(ArtAt(SignAt, "看板"), ArtAt(CreditAt, "STUDIO", ArtBlock.NotSource));
        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        Assert.Empty(Assert.Single(tr.Kept)!.GroupIds);
        Assert.Equal(png, File.ReadAllBytes(outPath));
        Assert.Equal(letter, File.ReadAllBytes(LetterSidecar.JsonPathFor(outPath)));
        var record = TextSidecar.Load(outPath, src);
        Assert.NotNull(record);
        Assert.Equal([("T001", "看板", "title-kept", new SfxBox(100, 700, 300, 150)), ("T002", "STUDIO", "not-source", new SfxBox(550, 50, 400, 120))],
            record.Regions.Select(r => (r.Id, r.RecognizedText, r.Origin, r.Box)));
        Assert.All(record.Regions, r =>
        {
            Assert.Equal((TextKind.Art, false, false), (r.Kind, r.Auto, r.TitlePage));
            Assert.Equal([new TextRegionHint(r.Box, r.RecognizedText)], r.Hints!);
        });
        Assert.Empty(record.Blocks);
    }

    [Fact]
    public async Task Run_ArtUnderDialogue_NotRecorded()
    {
        // 번역한 대사(효과음 역할 블록도)와 겹치는 글은 후보로 안 남김 — 겹침 규칙은 SfxPending의 것이라 모서리만 닿은 글은 남음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        Ready(true);
        var sound = new TextBlockInfo(5, 40, 35, 55, "ドン", "쾅", 12, false, "#000000", Sfx: true);
        var tr = ArtOnly(ArtAt(new Rect(55, 62, 20, 10), "A"), ArtAt(new Rect(8, 42, 20, 10), "B", ArtBlock.NotSource), ArtAt(new Rect(85, 85, 15, 15), "C"));
        tr.Blocks = [Dialogue(), sound];

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        Assert.Equal(["C"], RegionsOf(PipelineRunner.OutputPathFor(s, src), src).Select(r => r.RecognizedText));
    }

    [Fact]
    public async Task Run_ArtOverlapsTitleGroup_NotRecorded()
    {
        // 제목 묶음 자리의 글은 후보로 안 남김 — 고른 묶음이든 아니든 (묶음이 이미 후보라 같은 글이 둘이 되지 않게)
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t, auto: true);
        Ready(true);
        var tr = new TranslateStub
        {
            TitlesOf = _ => new PageTitles(W, H, [Group(0, TitleAt), Group(1, new Rect(10, 40, 40, 15), titlePage: false, text: "看板")]),
            Art = [ArtAt(new Rect(12, 12, 20, 10), "副題"), ArtAt(new Rect(12, 42, 20, 8), "掲示"), ArtAt(CreditAt, "STUDIO", ArtBlock.NotSource)],
        };

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        Assert.Equal([0], Assert.Single(tr.Kept)!.GroupIds);
        var regions = RegionsOf(PipelineRunner.OutputPathFor(s, src), src);
        Assert.Equal([("T001", TextKind.Title, "有料少女", ""), ("T002", TextKind.Art, "看板", ""), ("T003", TextKind.Art, "STUDIO", "not-source")],
            regions.Select(r => (r.Id, r.Kind, r.RecognizedText, r.Origin)));
    }

    [Fact]
    public async Task Run_ZhKanaCredit_RecordedAsArt()
    {
        // 중국어판의 가나 글(작가 표기 — 원문 언어가 아니라 번역기가 안 읽음)은 제목 묶음에 안 들었으면 그림 속 글 후보로 남음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        s.TranslateSource = "zh";
        Ready(true);
        var tr = new TranslateStub { Art = [ArtAt(CreditAt, "原作 どじろー", ArtBlock.NotSource)] };   // 기본 대역은 제목 묶음 하나 (TitleAt)

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        var regions = RegionsOf(PipelineRunner.OutputPathFor(s, src), src);
        Assert.Equal([(TextKind.Title, ""), (TextKind.Art, "not-source")], regions.Select(r => (r.Kind, r.Origin)));
        Assert.Equal("原作 どじろー", regions[1].RecognizedText);
    }

    [Fact]
    public async Task Run_DropArt_NotRecorded()
    {
        // 풍선 밖 효과음 꼴로 빠진 글(drop)은 후보가 아님 — 제목 글씨꼴·원문 언어가 아니라 그대로 둔 글만
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Ready(true);
        using (var runner = Runner(s, t, ArtOnly(ArtAt(SignAt, "ドドド", ArtBlock.Drop)))) await Run(runner, src);
        Assert.False(File.Exists(TextSidecar.JsonPathFor(outPath)));   // 찾은 것이 없어 새 파일도 없음

        using (var runner = Runner(s, t, ArtOnly(ArtAt(SignAt, "ドドド", ArtBlock.Drop), ArtAt(CreditAt, "看板")))) await Run(runner, src);
        Assert.Equal(["看板"], RegionsOf(outPath, src).Select(r => r.RecognizedText));
    }

    [Fact]
    public async Task Run_ArtUnderSfxRegion_NotRecorded()
    {
        // 효과음 Carrot 방식 쪽은 효과음 자리에 70% 넘게 덮인 글을 후보로 안 남김 (효과음 창의 몫) — 자리 밖의 글만
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        s.SfxMode = "Review";
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", KoharuLayout.ModelFile), 64);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with { Regions = [new SfxRegion("FX001", new SfxBox(50, 600, 400, 300), 0.9)] });   // 쪽 픽셀 (5,60)~(45,90)
        Ready(true);
        var tr = ArtOnly(ArtAt(new Rect(10, 65, 20, 10), "A"), ArtAt(new Rect(10, 78, 20, 8), "B", ArtBlock.NotSource), ArtAt(CreditAt, "C"));

        using (var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), TranslatePageOverride = tr.Invoke,
            KoharuOverride = _ => throw new InvalidOperationException("효과음 기록이 있어 다시 찾지 않음"),   // loc:none
        })
            await Run(runner, src);

        Assert.Equal(["C"], RegionsOf(outPath, src).Select(r => r.RecognizedText));
    }

    [Fact]
    public async Task Run_FinishedArt_NotFoundAgain_StaysListedAndDrawn()
    {
        // 끝난 그림 속 글은 다시 번역할 때 번역기가 끝난 자리를 비켜 두어 못 찾아도 기록에 남아 창이 되돌릴 수 있고, 결과물은 그대로
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Ready(true);
        using (var runner = Runner(s, t, ArtOnly(ArtAt(SignAt, "看板")))) await Run(runner, src);   // 후보 T001
        FinishRegion(outPath, src, "T001", SignAt);
        Ready(false);
        using (var runner = Runner(s, t, ArtOnly())) await Run(runner, src);   // 끝난 글을 얹은 결과물 (Codex가 준비 안 돼 기록은 안 건드림)
        var png = File.ReadAllBytes(outPath);
        var json = File.ReadAllBytes(TextSidecar.JsonPathFor(outPath));
        Assert.Equal(Red, PixelOf(outPath, SignAt));

        Ready(true);
        using (var runner = Runner(s, t, ArtOnly())) await Run(runner, src);   // 다시 번역 — 번역기가 이 글을 못 찾음

        var record = TextSidecar.Load(outPath, src);
        Assert.NotNull(record);
        Assert.Equal("T001", Assert.Single(record.Regions).Id);
        var done = Assert.Single(TextPending.Of(record, []));
        Assert.Equal(("T001", true), (done.RegionId, done.Done));
        Assert.Equal(png, File.ReadAllBytes(outPath));
        Assert.Equal(json, File.ReadAllBytes(TextSidecar.JsonPathFor(outPath)));   // 같은 기록이라 안 씀
    }

    [Fact]
    public async Task Run_ReRun_NotSourceUnderFinished_NotRecorded()
    {
        // 끝난 결과 자리에 덮인 원문 언어 아닌 글은 다시 돌려도 새 그림 속 글 후보가 되지 않음 — 그 자리 밖의 것은 후보
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Finished(outPath, src, TitleAt);
        Ready(true);
        var tr = new TranslateStub
        {
            TitlesOf = _ => new PageTitles(W, H, []),
            Rejected = [(new DetectedBlock(12, 12, 48, 28, 0.9f, true), "ABC"), (new DetectedBlock(55, 5, 95, 17, 0.9f, true), "XYZ")],
        };

        using (var runner = Runner(s, t, tr)) await Run(runner, src);

        var record = TextSidecar.Load(outPath, src);
        Assert.NotNull(record);
        Assert.Equal([("T001", ""), ("T002", "XYZ")], record.Regions.Select(r => (r.Id, r.RecognizedText)));
        Assert.Equal("T001", Assert.Single(record.ResolvedRegions).RegionId);
    }

    // ── 다시 렌더링 ──

    [Fact]
    public async Task RedoPage_FinishedTextWithoutBlocks_LettersAndDrawsIt()
    {
        // 대사 없는 쪽도 글 기록에 결과가 있으면 다시 렌더링이 식자 갈래로 가서 그림을 얹음
        using var t = new TempDir();
        var src = Page(t);
        var s = Settings(t);
        s.EnableDecensor = true;
        s.DecensorMode = "Basic";
        s.DecensorReview = true;
        s.DecensorReviewMode = "PerPage";
        s.ReuseStoredMasks = true;
        s.CollectCorrections = false;
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        var bar = new Rect(60, 10, 30, 10);
        PipelineRunner Make() => new(s)
        {
            WorkRootOverride = t.At("work"),
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, bar),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask),
            TranslatePageOverride = new TranslateStub { Blocks = [] }.Invoke,
        };
        using (var first = Make())
        {
            first.PageWaiting += pg => first.ConfirmPage(pg.File);
            await Run(first, src);
        }
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
        Finished(outPath, src, TitleAt);

        using (var again = Make())
            await again.RedoPageAsync(src, new ProgressLog(), CancellationToken.None, outPath, new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));

        Assert.NotNull(LetterSidecar.Load(outPath));
        Assert.Equal(Red, PixelOf(outPath, TitleAt));
    }

    // ── 번역본에서 말풍선 가져오기 ──

    private static readonly Rect EdBubble = new(300, 300, 400, 460), EdText = new(440, 410, 120, 240), EdTitle = new(100, 60, 200, 80);

    /// <summary>번역본 가져오기의 쪽 — 풍선 하나와 그 글, 아래에 그림 (위 왼쪽의 흰 자리에 끝난 제목을 얹음)</summary>
    private static string EditionPage(string path, int textSeed)
    {
        using var img = EditionOverlayTests.White();
        EditionOverlayTests.Art(img, new Rect(100, 900, 800, 400), seed: 5);
        EditionOverlayTests.Bubble(img, EdBubble);
        EditionOverlayTests.Glyphs(img, EdText, textSeed);
        Assert.True(ImgIo.Write(path, img));
        return path;
    }

    /// <summary>글자 감지 대역: 풍선의 글 자리를 블록으로, 그 안의 어두운 픽셀을 마스크로</summary>
    private static (IReadOnlyList<Rect>, Mat) EditionDetect(Mat page)
    {
        using var gray = new Mat();
        if (page.Channels() == 1) page.CopyTo(gray); else Cv2.CvtColor(page, gray, ColorConversionCodes.BGR2GRAY);
        return ([EdText], EditionOverlayTests.MaskOf(gray, EdText));
    }

    private static AppSettings EditionSettings(TempDir t)
    {
        var s = EnginelessSettings(t);
        s.EnableTranslate = true;
        s.TranslatedEditionDir = t.At("ko");
        s.TitleAutoOn = true;
        return s;
    }

    /// <summary>받는 쪽(vol1\01.png)과 번역본(ko\k.png)</summary>
    private static string EditionPair(TempDir t)
    {
        Directory.CreateDirectory(t.At("vol1"));
        Directory.CreateDirectory(t.At("ko"));
        EditionPage(t.At("ko", "k.png"), textSeed: 11);
        return EditionPage(t.At("vol1", "01.png"), textSeed: 1);
    }

    private static async Task RunEdition(TempDir t, AppSettings s, string src)
    {
        using var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work"), OverlayDetectOverride = EditionDetect };
        await Run(runner, src);
    }

    [Fact]
    public async Task Run_Edition_NoTextRecord()
    {
        // 번역본 가져오기는 Codex가 준비되고 자동이어도 후보를 안 남김 (표지는 번역본에서 옴)
        using var t = new TempDir();
        var src = EditionPair(t);
        var s = EditionSettings(t);
        Ready(true);

        await RunEdition(t, s, src);

        Assert.True(File.Exists(PipelineRunner.OutputPathFor(s, src)));
        Assert.False(File.Exists(TextSidecar.JsonPathFor(PipelineRunner.OutputPathFor(s, src))));
    }

    [Fact]
    public async Task Run_Edition_TurnsFinishedTextOff()
    {
        // 결과가 번역본 쪽이라 끝난 제목을 얹지 않고 기록을 끔 (파일은 둠)
        using var t = new TempDir();
        var src = EditionPair(t);
        var s = EditionSettings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Finished(outPath, src, EdTitle, EditionOverlayTests.W, EditionOverlayTests.H);
        Ready(true);

        await RunEdition(t, s, src);

        Assert.True(TextSidecar.Load(outPath, src)!.Off);
        Assert.NotEqual(Red, PixelOf(outPath, EdTitle));
    }

    /// <summary>번역본과 안 닮은 쪽 — 그림이 위에, 풍선이 아래에 (짝이 안 지어짐)</summary>
    private static string OtherPage(string path)
    {
        using var img = EditionOverlayTests.White();
        EditionOverlayTests.Art(img, new Rect(100, 100, 800, 500), seed: 6);
        EditionOverlayTests.Bubble(img, new Rect(250, 800, 400, 460));
        EditionOverlayTests.Glyphs(img, new Rect(390, 910, 120, 240), 2);
        Assert.True(ImgIo.Write(path, img));
        return path;
    }

    [Fact]
    public async Task Run_Edition_AsIsPage_TurnsFinishedTextOff()
    {
        // 번역본에 짝이 없어 '원본 그대로'로 끝난 쪽도 결과 있는 기록을 끔 (결과가 원고 그대로라 끝난 제목이 없음)
        using var t = new TempDir();
        var p1 = EditionPair(t);
        var p2 = OtherPage(t.At("vol1", "02.png"));
        var s = EditionSettings(t);
        var out2 = PipelineRunner.OutputPathFor(s, p2);
        Finished(out2, p2, EdTitle, EditionOverlayTests.W, EditionOverlayTests.H);
        Ready(true);

        using (var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work"), OverlayDetectOverride = EditionDetect })
            await Run(runner, p1, p2);

        Assert.Equal(File.ReadAllBytes(p2), File.ReadAllBytes(out2));   // 원본 그대로 복사
        Assert.True(TextSidecar.Load(out2, p2)!.Off);
    }

    [Fact]
    public async Task Run_AfterEdition_LetteringFails_TurnsTextBackOff()
    {
        // 켠 뒤 식자가 실패하면 기록을 다시 끔 — 남은 옛(번역본) 결과물 위에 끝난 제목이 얹히지 않게
        using var t = new TempDir();
        var src = EditionPair(t);
        var edition = EditionSettings(t);
        var outPath = PipelineRunner.OutputPathFor(edition, src);
        Finished(outPath, src, EdTitle, EditionOverlayTests.W, EditionOverlayTests.H);
        Ready(false);
        await RunEdition(t, edition, src);
        var result = File.ReadAllBytes(outPath);
        var normal = EnginelessSettings(t);
        normal.EnableTranslate = true;
        var tr = new TranslateStub
        {
            Blocks = [],
            TitlesOf = _ => new PageTitles(EditionOverlayTests.W, EditionOverlayTests.H, [Group(0, EdTitle)]),
        };
        var log = new ProgressLog();

        using (new FileStream(SfxFiles.ForOut(outPath, TextSidecar.FilesKind).Layer("txt-T001"), FileMode.Open, FileAccess.Read, FileShare.None))
        using (var runner = new PipelineRunner(normal) { WorkRootOverride = t.At("work"), TranslatePageOverride = tr.Invoke })
            await runner.RunAsync([src], log, CancellationToken.None);

        Assert.NotNull(log.FinalOf(src).Error);   // 글 그림이 쥐여 식자가 실패함
        Assert.True(TextSidecar.Load(outPath, src)!.Off);
        Assert.Equal(result, File.ReadAllBytes(outPath));
    }

    [Fact]
    public async Task Run_AfterEdition_SavingWithoutTranslationFails_TurnsTextBackOff()
    {
        // 번역이 실패해 검열 지운 그림만 저장하다 못 쓴 쪽도 켠 기록을 되돌림
        using var t = new TempDir();
        var src = EditionPair(t);
        var edition = EditionSettings(t);
        var outPath = PipelineRunner.OutputPathFor(edition, src);
        Finished(outPath, src, EdTitle, EditionOverlayTests.W, EditionOverlayTests.H);
        Ready(false);
        await RunEdition(t, edition, src);
        var result = File.ReadAllBytes(outPath);
        var normal = EnginelessSettings(t);
        normal.EnableTranslate = true;
        normal.EnableDecensor = true;
        normal.DecensorMode = "Basic";
        normal.DecensorReview = false;
        normal.CollectCorrections = false;
        WriteBytesFile(Path.Combine(normal.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        var bar = new Rect(150, 1200, 200, 40);
        var log = new ProgressLog();

        using (new FileStream(outPath, FileMode.Open, FileAccess.Read, FileShare.None))
        using (var runner = new PipelineRunner(normal)
        {
            WorkRootOverride = t.At("work"),
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, bar),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask),
            TranslatePageOverride = _ => throw new InvalidOperationException("translator down"),   // loc:none
        })
            await runner.RunAsync([src], log, CancellationToken.None);

        Assert.NotNull(log.FinalOf(src).Error);   // 결과물이 쥐여 못 씀
        Assert.True(TextSidecar.Load(outPath, src)!.Off);
        Assert.Equal(result, File.ReadAllBytes(outPath));
    }

    [Fact]
    public async Task Run_Edition_CandidatesOnlyRecord_LeftAlone()
    {
        // 얹을 결과가 없는 기록(후보만)은 번역본 가져오기도 안 건드림 (창에서 보낸 제목이 꺼진 기록에 묻히지 않게)
        using var t = new TempDir();
        var src = EditionPair(t);
        var s = EditionSettings(t);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        Directory.CreateDirectory(Path.GetDirectoryName(TextSidecar.JsonPathFor(outPath))!);
        TextSidecar.Write(outPath, TextSidecar.For(src) with { Regions = [new TextRegion("T001", TextKind.Title, new SfxBox(100, 40, 200, 60))] });
        var before = File.ReadAllBytes(TextSidecar.JsonPathFor(outPath));
        Ready(true);

        await RunEdition(t, s, src);

        Assert.Equal(before, File.ReadAllBytes(TextSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public async Task Run_AfterEdition_TurnsTextOn()
    {
        // 원고에서 다시 번역하면 꺼진 기록을 켜고 끝난 제목을 비켜 두고 다시 얹음 (Codex가 준비 안 돼도)
        using var t = new TempDir();
        var src = EditionPair(t);
        var edition = EditionSettings(t);
        var outPath = PipelineRunner.OutputPathFor(edition, src);
        var done = Finished(outPath, src, EdTitle, EditionOverlayTests.W, EditionOverlayTests.H);
        Ready(false);
        await RunEdition(t, edition, src);
        Assert.True(TextSidecar.Load(outPath, src)!.Off);

        var normal = EnginelessSettings(t);
        normal.EnableTranslate = true;
        var tr = new TranslateStub
        {
            Blocks = [],
            TitlesOf = _ => new PageTitles(EditionOverlayTests.W, EditionOverlayTests.H, [Group(0, EdTitle)]),
        };
        using (var runner = new PipelineRunner(normal) { WorkRootOverride = t.At("work"), TranslatePageOverride = tr.Invoke }) await Run(runner, src);

        Assert.False(TextSidecar.Load(outPath, src)!.Off);
        Assert.Equal([done.Blocks[0].Box.ToRect2d()], tr.Kept.Single()!.Regions);
        Assert.Equal(Red, PixelOf(outPath, EdTitle));
    }
}
