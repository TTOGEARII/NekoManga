using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>원본 언어 '자동'의 작업: 번역 엔진을 만들기 전에 원고에서 고르게 뽑은 쪽을 읽어 일본어·중국어를 가리고, 그 작업의 번역이 그 언어로 돈다
/// (사용자 결정 — 고를 수 있는 선택지. 가린 언어는 그 작업에만 쓰고 설정에는 '자동' 그대로).
/// 읽기와 번역 단계는 대역(SourceReadOverride·TranslatePageOverride)으로 — 모델 없이 러너가 무엇을 읽고 어느 언어를 넘기는지만 본다.</summary>
public class SourceAutoRunTests
{
    private static readonly string[] ChinesePage = ["你在干什么啊", "我不知道你在说什么"];
    private static readonly string[] JapanesePage = ["なにしてるの", "大丈夫だよ"];

    private static AppSettings Settings(TempDir t, string source, bool translate = true)
    {
        var s = EnginelessSettings(t);
        s.EnableTranslate = translate;
        s.TranslateSource = source;
        s.OnnxGpu = "Off";
        return s;
    }

    private static string[] Pages(TempDir t, int n) => [.. Enumerable.Range(1, n).Select(i => WriteImageFile(t.At("vol1", $"{i:D2}.png"), seed: i))];

    /// <summary>번역 단계의 대역 — 받은 그림을 그대로 작업 폴더에 쓰고 블록 없이 돌려줌</summary>
    private static PageTranslation Pass(PipelineRunner.TranslateCall call)
    {
        using var img = ImgIo.Read(call.Work);
        Directory.CreateDirectory(call.WorkDir);
        var path = Path.Combine(call.WorkDir, call.Key + ".inpainted.png");
        ImgIo.Write(path, img);
        return new PageTranslation(path, [], Width: img.Width, Height: img.Height);
    }

    /// <summary>대역들이 받은 것</summary>
    private sealed class Probe
    {
        public readonly List<string> Read = [];
        public readonly List<PipelineRunner.TranslateCall> Calls = [];
    }

    /// <summary>읽기·번역 단계를 대역으로 갈아 끼운 러너. <paramref name="texts"/>가 쪽에서 읽힌 글을 돌려준다 (null이면 읽기 대역 없음)</summary>
    private static PipelineRunner Runner(AppSettings s, TempDir t, Probe probe, Func<string, string[]>? texts) => new(s)
    {
        WorkRootOverride = t.At("work"),
        SourceReadOverride = texts == null ? null : f => { lock (probe.Read) probe.Read.Add(f); return texts(f); },
        TranslatePageOverride = call => { lock (probe.Calls) probe.Calls.Add(call); return Pass(call); },
    };

    [Fact]
    public async Task Run_AutoSource_ChineseBook_ReadsSpreadPages_AndEveryPageTranslatesAsChinese()
    {
        using var t = new TempDir();
        var files = Pages(t, 12);
        var s = Settings(t, "auto");
        var probe = new Probe();
        var log = new ProgressLog();

        using var runner = Runner(s, t, probe, _ => ChinesePage);
        await runner.RunAsync(files, log, CancellationToken.None);

        Assert.Equal(SourceLanguage.Sample(12).Select(i => files[i]), probe.Read);   // 원고에서, 고르게 뽑은 쪽만
        Assert.Equal(12, probe.Calls.Count);
        Assert.All(probe.Calls, c => Assert.Equal("zh", c.Source));
        Assert.Equal("원본 언어를 중국어로 봤다냥", runner.SourceNote);
        Assert.Contains(log.Items, p => p.File == files[0] && p.Stage == "원본 언어를 가리는 중이다냥…");
        Assert.Contains(log.Items, p => p.File == files[0] && p.Stage == "원본 언어를 중국어로 봤다냥");
        Assert.Equal("auto", s.TranslateSource);                                      // 넘긴 설정에는 가린 언어를 안 적음
        foreach (var f in files) Assert.Null(log.FinalOf(f).Error);
    }

    [Fact]
    public async Task Run_AutoSource_JapaneseBook_TranslatesAsJapanese()
    {
        using var t = new TempDir();
        var files = Pages(t, 3);
        var probe = new Probe();

        using var runner = Runner(Settings(t, "auto"), t, probe, _ => JapanesePage);
        await runner.RunAsync(files, new ProgressLog(), CancellationToken.None);

        Assert.Equal(files, probe.Read);                                              // 쪽이 적으면 전부 읽음
        Assert.All(probe.Calls, c => Assert.Equal("ja", c.Source));
        Assert.Equal("원본 언어를 일본어로 봤다냥", runner.SourceNote);
    }

    [Fact]
    public async Task Run_AutoSource_TooLittleText_SaysSo_AndGoesJapanese()
    {
        using var t = new TempDir();
        var files = Pages(t, 2);
        var probe = new Probe();
        var log = new ProgressLog();

        using var runner = Runner(Settings(t, "auto"), t, probe, _ => ["你好"]);
        await runner.RunAsync(files, log, CancellationToken.None);

        Assert.All(probe.Calls, c => Assert.Equal("ja", c.Source));
        Assert.Equal("원본 언어를 가릴 글이 모자라 일본어로 본다냥", runner.SourceNote);
        Assert.Contains(log.Items, p => p.Stage == "원본 언어를 가릴 글이 모자라 일본어로 본다냥");
    }

    [Theory]
    [InlineData("ja")]
    [InlineData("zh")]
    public async Task Run_PickedSource_NeverProbes(string source)
    {
        // 원본 언어를 직접 고른 작업은 전과 같음 — 원고를 미리 읽지 않고 번역 단계에 언어를 따로 안 넘김
        using var t = new TempDir();
        var files = Pages(t, 3);
        var probe = new Probe();
        var log = new ProgressLog();

        using var runner = Runner(Settings(t, source), t, probe, _ => throw new InvalidOperationException("읽으면 안 됨"));
        await runner.RunAsync(files, log, CancellationToken.None);

        Assert.Empty(probe.Read);
        Assert.Equal(3, probe.Calls.Count);
        Assert.All(probe.Calls, c => Assert.Null(c.Source));
        Assert.Null(runner.SourceNote);
        Assert.DoesNotContain(log.Items, p => p.Stage.Contains("원본 언어"));
    }

    [Fact]
    public async Task Run_AutoSource_TranslationOff_NeverProbes()
    {
        using var t = new TempDir();
        var files = Pages(t, 2);
        var probe = new Probe();

        using var runner = Runner(Settings(t, "auto", translate: false), t, probe, _ => ChinesePage);
        await runner.RunAsync(files, new ProgressLog(), CancellationToken.None);

        Assert.Empty(probe.Read);
        Assert.Empty(probe.Calls);
        Assert.Null(runner.SourceNote);
    }

    [Fact]
    public async Task Run_AutoSource_WithoutTheReadingModels_DoesNotStart_AndSaysWhatToGet()
    {
        // 가리는 데 쓸 엔진의 모델이 없으면 조용히 일본어로 돌지 않음
        using var t = new TempDir();
        var files = Pages(t, 2);
        using var runner = new PipelineRunner(Settings(t, "auto")) { WorkRootOverride = t.At("work") };

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => runner.RunAsync(files, new ProgressLog(), CancellationToken.None));

        Assert.Contains("원본 언어 '자동'에 쓸 글자 읽기 모델이 아직 없다냥", ex.Message);
    }

    [Fact]
    public async Task Run_AfterAnAutoJob_APickedSourceJobClearsTheNote()
    {
        using var t = new TempDir();
        var files = Pages(t, 2);
        var s = Settings(t, "auto");
        var probe = new Probe();
        using var runner = Runner(s, t, probe, _ => ChinesePage);
        await runner.RunAsync(files, new ProgressLog(), CancellationToken.None);
        Assert.NotNull(runner.SourceNote);

        s.TranslateSource = "ja";
        await runner.RunAsync(files, new ProgressLog(), CancellationToken.None);

        Assert.Null(runner.SourceNote);
    }

    [Fact]
    public async Task Run_StoppedWhileLookingAtTheLanguage_Stops()
    {
        using var t = new TempDir();
        var files = Pages(t, 4);
        var probe = new Probe();
        using var cts = new CancellationTokenSource();

        using var runner = Runner(Settings(t, "auto"), t, probe, _ => { cts.Cancel(); return ChinesePage; });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(files, new ProgressLog(), cts.Token));
        Assert.Single(probe.Read);
        Assert.Empty(probe.Calls);
    }

    // ── 가린 언어의 엔진을 씀 (모델 파일이 있는지로 봄 — 가짜 파일이라 쪽은 실패함) ──

    /// <summary>런타임에 가짜 모델 파일을 둠 (엔진이 '준비됨'으로 봄)</summary>
    private static void Touch(AppSettings s, IEnumerable<string> files)
    {
        foreach (var file in files) WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", file), 64);
    }

    [Fact]
    public async Task Run_AutoSource_ChineseBook_StartsWithTheChineseReadersModels_WithoutTheChosenEngines()
    {
        // 중국어로 가린 작업은 중국어용 엔진으로 읽음 — 고른 일본어 엔진의 모델이 없어도 시작함
        using var t = new TempDir();
        var files = Pages(t, 2);
        var s = Settings(t, "auto");
        Touch(s, new[] { TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(PpOcr.Files));
        var log = new ProgressLog();
        using var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work"), SourceReadOverride = _ => ChinesePage };

        await runner.RunAsync(files, log, CancellationToken.None);

        Assert.Equal("원본 언어를 중국어로 봤다냥", runner.SourceNote);
        // 준비는 지나가고 쪽에서 (가짜 모델이라) 실패 — 모델이 없다는 실패가 아님
        Assert.All(files, f => Assert.DoesNotContain("모델이 아직 없다냥", Assert.IsType<string>(log.FinalOf(f).Error)));
    }

    [Fact]
    public async Task Run_AutoSource_JapaneseBook_NeedsTheChosenEnginesModels()
    {
        // 일본어로 가린 작업은 고른 엔진으로 읽음 — 중국어용 모델만 있으면 시작 안 함
        using var t = new TempDir();
        var files = Pages(t, 2);
        var s = Settings(t, "auto");
        Touch(s, new[] { TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(PpOcr.Files));
        using var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work"), SourceReadOverride = _ => JapanesePage };

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => runner.RunAsync(files, new ProgressLog(), CancellationToken.None));

        Assert.Contains("번역 엔진 모델이 아직 없다냥", ex.Message);
    }


    [Fact]
    public async Task Run_AutoSource_LooksWithTheChineseReader_SoItNeedsThoseModels_EvenWithTheChosenEnginesModels()
    {
        // 가리기는 중국어용 엔진으로 읽음 (일본어 엔진은 한자를 가나로 지어 읽어 못 가림) — 고른 일본어 엔진의 모델만 있는 PC에서는 시작하지 않고 알림
        using var t = new TempDir();
        var files = Pages(t, 2);
        var s = Settings(t, "auto");
        Touch(s, new[] { TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(NarOcr.Files));
        using var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work") };

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => runner.RunAsync(files, new ProgressLog(), CancellationToken.None));

        Assert.Contains("원본 언어 '자동'에 쓸 글자 읽기 모델이 아직 없다냥", ex.Message);
    }

    // ── 이어서 하는 작업 · 못 읽는 쪽 ──

    [Fact]
    public async Task Run_AutoSource_ResumedJob_LooksAtTheWholeBook_NotJustTheRemainingPages()
    {
        // 멈췄다 이어서 하는 작업은 남은 쪽만 받음 — 그 몇 쪽으로 다시 가리면 앞에서 돌린 쪽과 다른 언어가 될 수 있어 책 전체에서 뽑음
        using var t = new TempDir();
        var book = Pages(t, 12);
        var probe = new Probe();

        using var runner = Runner(Settings(t, "auto"), t, probe, f => f == book[10] || f == book[11] ? JapanesePage : ChinesePage);
        runner.SourceBook = book;
        await runner.RunAsync(book[10..], new ProgressLog(), CancellationToken.None);

        Assert.Equal(SourceLanguage.Sample(12).Select(i => book[i]), probe.Read);
        Assert.Equal(2, probe.Calls.Count);
        Assert.All(probe.Calls, c => Assert.Equal("zh", c.Source));
    }

    [Fact]
    public async Task Run_AutoSource_NoPageCouldBeRead_SaysSo_AndGoesJapanese()
    {
        // 뽑은 쪽을 하나도 못 읽은 것은 글이 모자란 것과 다른 일 — 따로 알림
        using var t = new TempDir();
        var files = Pages(t, 2);
        var probe = new Probe();

        using var runner = Runner(Settings(t, "auto"), t, probe, _ => throw new InvalidDataException("깨진 그림"));
        await runner.RunAsync(files, new ProgressLog(), CancellationToken.None);

        Assert.Equal("원본 언어를 가릴 쪽을 읽지 못해 일본어로 본다냥", runner.SourceNote);
        Assert.All(probe.Calls, c => Assert.Equal("ja", c.Source));
    }
}
