using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>번역을 켠 작업은 앱이 번역해 식자한 결과물을 원고로 다시 번역하지 않음 (2026-12-01 사용자 "이미 번역된거면 번역이 안되게").
/// 결과 폴더(&lt;화&gt;_neko)를 끌어다 놓아 229장을 다시 번역하자 글자 읽기가 한국어 식자를 엉뚱한 한자·가나로 읽어 뜻 없는 글이 식자됨 — 그때 .neko 폴더는 없었음.</summary>
public class TranslatedResultTests
{
    /// <summary>한 번 돌린 원고와 그 결과물 (사이드카 기록은 안 씀)</summary>
    private static (string Src, string Out) Processed(TempDir t, AppSettings s, string folder = "vol1")
    {
        var src = WriteImageFile(t.At(folder, "01.jpg"), seed: 1);
        var outPath = PipelineRunner.OutputPathFor(s, src);
        WriteImageFile(outPath, seed: 9);
        return (src, outPath);
    }

    [Fact]
    public void Reason_ResultWithLetterRecord_SaysAlreadyTranslated()
    {
        using var t = new TempDir(); var s = EnginelessSettings(t);
        var (_, outPath) = Processed(t, s);
        WriteBytesFile(LetterSidecar.JsonPathFor(outPath), 8);

        var why = PipelineRunner.TranslatedResultReason(outPath);

        Assert.NotNull(why);
        Assert.Contains("이미 번역한 결과물", why);
    }

    [Theory]
    [InlineData("vol1", "vol1_neko")]
    [InlineData("vol1", "VOL1_NEKO")]   // 폴더 이름의 대소문자는 안 가림 (Windows)
    [InlineData(UnicodeName, UnicodeName + "_neko")]
    public void Reason_ResultFolderWithoutAnyRecord_IsBlocked(string folder, string resultFolder)
    {
        // 사이드카 폴더(.neko)가 없어도 결과 폴더 안이면 막음 (사건 때 .neko가 없었음)
        using var t = new TempDir();
        var file = WriteImageFile(t.At(folder, resultFolder, "01_jpg.png"), seed: 9);

        var why = PipelineRunner.TranslatedResultReason(file);

        Assert.NotNull(why);
        Assert.Contains("결과 폴더", why);
    }

    [Fact]
    public void Reason_ResultOfResult_IsBlocked()
    {
        // 결과 폴더를 다시 돌려 생긴 vol1_neko\vol1_neko_neko
        using var t = new TempDir();
        var file = WriteImageFile(t.At("vol1", "vol1_neko", "vol1_neko_neko", "01_jpg.png"), seed: 9);

        Assert.NotNull(PipelineRunner.TranslatedResultReason(file));
    }

    [Fact]
    public void Reason_DecensorOnlyResult_IsNull()
    {
        // 검열 제거만 한 결과물(주인·마스크 기록, 식자 기록 없음)은 번역할 수 있음
        using var t = new TempDir(); var s = EnginelessSettings(t);
        var (_, outPath) = Processed(t, s);
        WriteBytesFile(ResultOwner.PathFor(outPath), 8);
        WriteBytesFile(MaskSidecar.JsonPathFor(outPath), 8);

        Assert.Null(PipelineRunner.TranslatedResultReason(outPath));
    }

    [Fact]
    public void Reason_SourceBesideItsTranslatedResult_IsNull()
    {
        using var t = new TempDir(); var s = EnginelessSettings(t);
        var (src, outPath) = Processed(t, s);
        WriteBytesFile(LetterSidecar.JsonPathFor(outPath), 8);

        Assert.Null(PipelineRunner.TranslatedResultReason(src));
    }

    [Fact]
    public void Reason_FixedOutputFolderResultWithLetterRecord_SaysAlreadyTranslated()
    {
        // 고정한 출력 폴더는 이름으로 못 가림 — 식자 기록으로 가림
        using var t = new TempDir(); var s = EnginelessSettings(t, outputRoot: t.At("결과"));
        var (_, outPath) = Processed(t, s);
        Assert.Null(PipelineRunner.TranslatedResultReason(outPath));   // 기록이 없으면 원고일 수도 있어 안 막음

        WriteBytesFile(LetterSidecar.JsonPathFor(outPath), 8);

        Assert.Contains("이미 번역한 결과물", PipelineRunner.TranslatedResultReason(outPath));
    }


    /// <summary>번역을 켠 설정 (모델 없이 — 번역·감지·복원은 대역). decensor면 검열 제거도 켜 두 단계로 돎</summary>
    private static AppSettings TranslateSettings(TempDir t, bool decensor = false)
    {
        var s = new AppSettings
        {
            EnableTranslate = true, EnableDecensor = decensor, EnableAutoColor = false, DecensorMode = "Basic",
            DecensorReview = false, ReuseStoredMasks = true, CollectCorrections = false, OnnxGpu = "Off",
            RuntimeRoot = t.At("runtime"), OutputRoot = "", TranslateTarget = "ko",
        };
        if (decensor) WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", LamaInpainter.ActiveModelFile), 64);
        return s;
    }

    /// <summary>대역 러너: 감지·번역을 부를 때마다 calls에 적음 (감지는 검열 없음, 번역은 글 없는 쪽)</summary>
    private static PipelineRunner Runner(AppSettings s, TempDir t, List<string> calls) =>
        new(s)
        {
            WorkRootOverride = t.At("work"),
            DetectorOverride = (_, _) => { lock (calls) calls.Add("detect"); return null; },
            RepairOverride = (_, _) => { },
            TranslatePageOverride = call => { lock (calls) calls.Add("translate"); return new PageTranslation(call.Work, []); },
        };

    [Fact]
    public async Task RunAsync_TranslateOn_ResultFolderPageFailsAndIsNeverTranslated()
    {
        using var t = new TempDir(); var s = TranslateSettings(t);
        var result = WriteImageFile(t.At("vol1", "vol1_neko", "01_jpg.png"), seed: 9);
        var before = File.ReadAllBytes(result);
        var calls = new List<string>(); var log = new ProgressLog();

        using (var runner = Runner(s, t, calls)) await runner.RunAsync([result], log, CancellationToken.None);

        Assert.Contains("결과 폴더", log.FinalOf(result).Error);
        Assert.Empty(calls);
        Assert.False(Directory.Exists(t.At("vol1", "vol1_neko", "vol1_neko_neko")));   // 결과의 결과를 안 만듦
        Assert.Equal(before, File.ReadAllBytes(result));
    }

    [Fact]
    public async Task RunAsync_TranslateOn_SourceProceedsWhileResultFails()
    {
        using var t = new TempDir(); var s = TranslateSettings(t);
        var src = WriteImageFile(t.At("vol2", "02.jpg"), seed: 2);
        var result = WriteImageFile(t.At("vol1", "vol1_neko", "01_jpg.png"), seed: 9);
        var calls = new List<string>(); var log = new ProgressLog();

        using (var runner = Runner(s, t, calls)) await runner.RunAsync([src, result], log, CancellationToken.None);

        Assert.Null(log.FinalOf(src).Error);
        Assert.NotNull(log.FinalOf(result).Error);
        Assert.Equal(["translate"], calls);
    }

    [Fact]
    public async Task RunAsync_TranslateOff_ResultFolderPageIsStillProcessed()
    {
        // 번역을 끈 작업(채색만 다시 하는 식)은 결과 폴더도 지금처럼 받음
        using var t = new TempDir(); var s = EnginelessSettings(t);
        var result = WriteImageFile(t.At("vol1", "vol1_neko", "01_jpg.png"), seed: 9);
        var log = new ProgressLog();

        using (var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work") }) await runner.RunAsync([result], log, CancellationToken.None);

        Assert.Null(log.FinalOf(result).Error);
    }

    [Fact]
    public async Task RunAsync_TranslateAndDecensor_ResultFailsBeforeDetection()
    {
        // 두 단계(검열 제거 → 역식)에서도 그 장은 검열 감지부터 안 함
        using var t = new TempDir(); var s = TranslateSettings(t, decensor: true);
        var src = WriteImageFile(t.At("vol2", "02.jpg"), seed: 2);
        var result = WriteImageFile(t.At("vol1", "vol1_neko", "01_jpg.png"), seed: 9);
        var calls = new List<string>(); var log = new ProgressLog();

        using (var runner = Runner(s, t, calls)) await runner.RunAsync([src, result], log, CancellationToken.None);

        Assert.Null(log.FinalOf(src).Error);
        Assert.NotNull(log.FinalOf(result).Error);
        Assert.Equal(["detect", "translate"], calls);
    }
}
