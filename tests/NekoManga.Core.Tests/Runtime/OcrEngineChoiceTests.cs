using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>글자 읽기 엔진 고르기(설정 <see cref="AppSettings.OcrEngine"/>, 2026-11-27): 기본은 manga-ocr-nar-small, Hayai OCR도 고를 수 있다(전의 manga-ocr는 2026-12-16 사용자 결정으로 삭제).
/// 고른 엔진의 모델만 받고, 고른 엔진의 모델이 없으면 다른 엔진으로 조용히 넘어가지 않는다(번역이 준비되지 않은 것으로 본다).</summary>
public class OcrEngineChoiceTests
{
    private static readonly Component[] Nar = [ComponentCatalog.ModelNarOcr, ComponentCatalog.ModelNarVocab];
    private static readonly Component[] Hayai =
        [ComponentCatalog.ModelHayaiPrefill, ComponentCatalog.ModelHayaiDecode, ComponentCatalog.ModelHayaiPos, ComponentCatalog.ModelHayaiTokenizer];

    // 중국어 원고의 글자 읽기 (2026-12-09): 고르는 엔진이 아니라 원문 언어가 중국어면 쓰는 엔진
    private static readonly Component[] Pp = [ComponentCatalog.ModelPpOcrDet, ComponentCatalog.ModelPpOcrRec, ComponentCatalog.ModelPpOcrDict];

    private static Component[] ModelsOf(string engine) => engine switch { "NarSmall" => Nar, "Hayai" => Hayai, "PpOcr" => Pp, _ => throw new ArgumentException(engine) };
    private static string[] FilesOf(string engine) => engine switch
    {
        "NarSmall" => NarOcr.Files,
        "Hayai" => HayaiOcr.Files,
        "PpOcr" => PpOcr.Files,
        _ => throw new ArgumentException(engine),
    };
    private static readonly string[] Engines = ["NarSmall", "Hayai"];

    [Fact]
    public void Default_IsNarSmall()
    {
        Assert.Equal("NarSmall", new AppSettings().OcrEngine);
    }

    [Fact]
    public void Catalog_OcrModelsAreTaggedWithTheirEngine_AndNothingElseIs()
    {
        Assert.Equal(Nar, ComponentCatalog.All.Where(c => c.Ocr == "NarSmall"));
        Assert.Equal(Hayai, ComponentCatalog.All.Where(c => c.Ocr == "Hayai"));
        Assert.Equal(Pp, ComponentCatalog.All.Where(c => c.Ocr == "PpOcr"));
        Assert.Equal(Nar.Length + Hayai.Length + Pp.Length, ComponentCatalog.All.Count(c => c.Ocr != null));
        // 번역에 쓰는 모델이라 ComfyUI 없이 받는 묶음에 든다
        Assert.All(Nar.Concat(Hayai).Concat(Pp), c => Assert.False(c.ForComfy));
    }

    [Fact]
    public void Catalog_HayaiFiles_ArePinnedToOneRevision_AndChecked()
    {
        // 저장소의 main이 바뀌어도 같은 파일을 받게 판(커밋)을 박아 두고, 받은 뒤 해시로 확인한다 — main을 가리키면 모델이 바뀐 날부터 해시가 어긋나 새 설치가 막힌다
        Assert.All(Hayai, c =>
        {
            Assert.StartsWith("https://huggingface.co/JustANormalTinkerer/hayai-ocr-v2.7-supernova-onnx/resolve/", c.Url);
            Assert.DoesNotContain("/resolve/main/", c.Url);
            Assert.Equal(64, c.Sha256?.Length);
        });
    }

    [Fact]
    public void Catalog_NarSmallFiles_ComeFromOurModelsRelease_AndAreChecked()
    {
        // 기본 엔진의 모델은 우리 모델 릴리스(고정 태그 models)에서 받는다 — 사용자가 비영리 개인 프로젝트로 바꾸지 않고 다시 올렸다(2026-11-27, CC BY-NC-SA 4.0).
        // 주소의 파일 이름은 올린 자산의 이름 그대로여야 하고(다르면 새 설치가 404), 받은 뒤 해시로 원본과 같은 파일인지 확인한다
        Assert.Equal("https://github.com/TTOGEARII/NekoManga/releases/download/models/ocr_nar.onnx", ComponentCatalog.ModelNarOcr.Url);
        Assert.Equal("https://github.com/TTOGEARII/NekoManga/releases/download/models/ocr_nar_vocab.json", ComponentCatalog.ModelNarVocab.Url);
        Assert.Equal("5ee628dfd40c59c522022d87c31f8f903104198877b9ba4cf795603dc540dcf5", ComponentCatalog.ModelNarOcr.Sha256);
        Assert.Equal("9f1059427b54216c869dbf1244157f86bef74b1a0061c46a6001402c6f0c1dbf", ComponentCatalog.ModelNarVocab.Sha256);
    }

    [Theory]
    [InlineData("NarSmall")]
    [InlineData("Hayai")]
    public void IsWanted_OnlyTheChosenEnginesOcrModels(string engine)
    {
        using var t = new TempDir();
        var installer = new ComponentInstaller(new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = engine });

        foreach (var other in Engines)
            Assert.All(ModelsOf(other), c => Assert.Equal(other == engine, installer.IsWanted(c)));
        Assert.All(ComponentCatalog.All.Where(c => c.Ocr == null && !c.SfxOnly), c => Assert.True(installer.IsWanted(c)));
    }

    [Fact]
    public void MissingEngine_AsksOnlyForTheChosenEnginesModels()
    {
        // 글자 읽기 모델이 하나도 없는 PC (옛 manga-ocr만 쓰던 PC도 같음): 고른 엔진의 모델만 받는다
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = "NarSmall" };
        var installer = new ComponentInstaller(s);
        foreach (var c in ComponentCatalog.EngineComponents.Except(Nar).Except(Hayai)) RuntimeTestHelpers.Touch(installer.Resolve(c.Probe));

        Assert.Equal(Nar, installer.MissingEngine());         // 기본 엔진이면 그 모델 둘만 받는다(Hayai의 것은 받지 않는다)

        s.OcrEngine = "Hayai";
        Assert.Equal(Hayai, installer.MissingEngine());

        foreach (var c in Hayai) RuntimeTestHelpers.Touch(installer.Resolve(c.Probe));
        Assert.Empty(installer.MissingEngine());              // 고른 엔진의 모델이 있으면 더 받을 것이 없다
    }

    [Theory]
    [InlineData("NarSmall")]
    [InlineData("Hayai")]
    public void Translator_IsReady_OnlyWithTheChosenEnginesModels(string engine)
    {
        // 다른 엔진의 모델만 있는 PC에서는 준비되지 않은 것이다 — 있는 엔진으로 조용히 읽지 않는다
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = engine };
        using var env = new OnnxEnv(s);
        foreach (var file in new[] { TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(Engines.Where(e => e != engine).SelectMany(FilesOf)))
            RuntimeTestHelpers.Touch(env.ModelPath(file));

        Assert.False(new EmbeddedTranslator(s, env).IsReady);

        foreach (var file in FilesOf(engine)) RuntimeTestHelpers.Touch(env.ModelPath(file));
        Assert.True(new EmbeddedTranslator(s, env).IsReady);
    }


    // ── 중국어 원고 (2026-12-09 사용자 "중국어 번역 기능도 같이 넣어주고" → 물음 창 "중국어 원고를 번역"): 일본어 엔진은 중국어를 못 읽어 전용 엔진으로 읽는다 ──

    [Theory]
    [InlineData("ja", "NarSmall", "NarSmall")]
    [InlineData("ja", "Hayai", "Hayai")]
    [InlineData("zh", "NarSmall", "PpOcr")]
    [InlineData("zh", "Hayai", "PpOcr")]          // 고른 엔진과 상관없이
    [InlineData("zh-Hans", "Hayai", "PpOcr")]     // 지역·문자 꼬리표가 붙어도
    [InlineData("zho", "NarSmall", "PpOcr")]
    [InlineData("en", "Hayai", "Hayai")]          // 그 밖의 원문 언어는 전과 같이 고른 엔진
    [InlineData("auto", "NarSmall", "NarSmall")]  // 못 가린 자동은 일본어로 읽음
    [InlineData("auto", "Hayai", "Hayai")]
    public void OcrEngineInUse_IsTheChineseReaderForChineseSource_OtherwiseTheChosenEngine(string source, string chosen, string expected)
    {
        Assert.Equal(expected, new AppSettings { TranslateSource = source, OcrEngine = chosen }.OcrEngineInUse);
    }

    [Fact]
    public void OcrEngineInUse_IsNotWrittenToTheSettingsFile()
    {
        // 원문 언어에서 끌어내는 값이라 파일에 적히면 안 됨 (적히면 읽을 때 모르는 칸이 되거나 옛 값으로 굳음)
        var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { TranslateSource = "zh" });
        Assert.DoesNotContain("OcrEngineInUse", json);
        Assert.Contains("\"OcrEngine\"", json);
    }

    [Theory]
    [InlineData("NarSmall")]
    [InlineData("Hayai")]
    public void IsWanted_ChineseSource_WantsOnlyTheChineseReadersModels_WhateverEngineIsChosen(string chosen)
    {
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = chosen };
        var installer = new ComponentInstaller(s);
        Assert.All(Pp, c => Assert.False(installer.IsWanted(c)));           // 일본어 원고에는 안 받음

        s.TranslateSource = "zh";

        Assert.All(Pp, c => Assert.True(installer.IsWanted(c)));
        Assert.All(Nar.Concat(Hayai), c => Assert.False(installer.IsWanted(c)));   // 못 읽는 일본어 엔진의 모델은 받으라고 하지 않음
        Assert.All(ComponentCatalog.All.Where(c => c.Ocr == null && !c.SfxOnly), c => Assert.True(installer.IsWanted(c)));
    }

    [Fact]
    public void MissingEngine_ChineseSource_AsksOnlyForTheChineseReadersModels()
    {
        // 일본어로 쓰던 PC에서 원문 언어를 중국어로 바꾼 경우: 중국어 읽기 모델 셋만 더 받는다
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt") };
        var installer = new ComponentInstaller(s);
        foreach (var c in ComponentCatalog.EngineComponents.Except(Hayai).Except(Pp)) RuntimeTestHelpers.Touch(installer.Resolve(c.Probe));
        Assert.Empty(installer.MissingEngine());

        s.TranslateSource = "zh";

        Assert.Equal(Pp, installer.MissingEngine());
    }

    [Fact]
    public void Translator_ChineseSource_IsReadyOnlyWithTheChineseReadersModels()
    {
        // 일본어 엔진의 모델이 다 있어도 중국어 원고는 준비되지 않은 것이다 — 일본어 엔진으로 조용히 읽지 않는다
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt"), TranslateSource = "zh" };
        using var env = new OnnxEnv(s);
        foreach (var file in new[] { TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(Engines.SelectMany(FilesOf)))
            RuntimeTestHelpers.Touch(env.ModelPath(file));

        Assert.False(new EmbeddedTranslator(s, env).IsReady);

        foreach (var file in PpOcr.Files) RuntimeTestHelpers.Touch(env.ModelPath(file));
        Assert.True(new EmbeddedTranslator(s, env).IsReady);
    }

    [Fact]
    public void Catalog_ChineseReaderFiles_ArePinnedToOneRevision_AndChecked()
    {
        // 저장소의 main이 바뀌어도 같은 파일을 받게 판(커밋)을 박아 두고 해시로 확인한다. 받는 것은 fp32(fp16은 입력도 반정밀이라 안 씀)
        Assert.All(Pp, c =>
        {
            Assert.StartsWith("https://huggingface.co/Kellenok/PP-OCRv6_manga/resolve/d65838996a00ef6b1c73ca3a700d7a8c5fbbef8a/", c.Url);
            Assert.Equal(64, c.Sha256?.Length);
            Assert.DoesNotContain("fp16", c.Url);
        });
        Assert.Equal(PpOcr.Files.Select(f => "models/" + f), Pp.Select(c => c.Probe));
    }

    // ── 원본 언어 '자동' (사용자 결정 — 고를 수 있는 선택지): 작업마다 원고를 읽어 일본어·중국어 가운데 하나로 가림. 가리기 전의 '자동'은 일본어로 읽고, 읽기 모델은 둘 다 받아 둠 ──

    [Theory]
    [InlineData("auto", true)]
    [InlineData("AUTO", true)]
    [InlineData("ja", false)]
    [InlineData("zh", false)]
    [InlineData("", false)]
    public void SourceIsAuto_OnlyForTheAutoValue(string source, bool expected)
    {
        Assert.Equal(expected, new AppSettings { TranslateSource = source }.SourceIsAuto);
    }

    [Theory]
    [InlineData("auto", "ja")]
    [InlineData("zh", "zh")]
    [InlineData("ja", "ja")]
    [InlineData("zh-TW", "zh-TW")]     // 고른 값은 그대로
    public void TranslateSourceInUse_UnpickedAutoReadsAsJapanese(string source, string expected)
    {
        Assert.Equal(expected, new AppSettings { TranslateSource = source }.TranslateSourceInUse);
    }

    [Theory]
    [InlineData("auto", "NarSmall", "NarSmall,PpOcr")]
    [InlineData("auto", "Hayai", "Hayai,PpOcr")]
    [InlineData("zh", "Hayai", "PpOcr")]
    [InlineData("ja", "Hayai", "Hayai")]
    public void UsesOcr_AutoTakesTheChosenEngineAndTheChineseReader(string source, string chosen, string expected)
    {
        var s = new AppSettings { TranslateSource = source, OcrEngine = chosen };

        Assert.Equal(expected.Split(','), new[] { "NarSmall", "Hayai", "PpOcr" }.Where(s.UsesOcr));
    }

    [Fact]
    public void WithSource_ChangesOnlyTheCopy()
    {
        var s = new AppSettings { TranslateSource = "auto", OcrEngine = "Hayai", TranslateTarget = "en" };

        var copy = s.WithSource("zh");

        Assert.NotSame(s, copy);
        Assert.Equal(("zh", "Hayai", "en"), (copy.TranslateSource, copy.OcrEngine, copy.TranslateTarget));
        Assert.Equal("auto", s.TranslateSource);
    }

    [Fact]
    public void AutoSource_ComputedValues_AreNotWrittenToTheSettingsFile()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { TranslateSource = "auto" });

        Assert.DoesNotContain("SourceIsAuto", json);
        Assert.DoesNotContain("TranslateSourceInUse", json);
        Assert.Contains(@"""TranslateSource"":""auto""", json);
    }

    [Theory]
    [InlineData("NarSmall")]
    [InlineData("Hayai")]
    public void IsWanted_AutoSource_WantsTheChosenEngineAndTheChineseReader(string chosen)
    {
        // 가리기 전에는 어느 쪽일지 몰라 둘 다 받아 둠 (중국어용 엔진은 가리는 데도 씀)
        using var t = new TempDir();
        var installer = new ComponentInstaller(new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = chosen, TranslateSource = "auto" });

        Assert.All(Pp.Concat(ModelsOf(chosen)), c => Assert.True(installer.IsWanted(c)));
        Assert.All(ModelsOf(chosen == "Hayai" ? "NarSmall" : "Hayai"), c => Assert.False(installer.IsWanted(c)));
    }

    [Fact]
    public void MissingEngine_AutoSource_AsksForTheChineseReaderToo()
    {
        // 일본어로 쓰던 PC에서 원본 언어를 자동으로 바꾼 경우: 중국어 읽기 모델 셋을 더 받음
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt") };
        var installer = new ComponentInstaller(s);
        foreach (var c in ComponentCatalog.EngineComponents.Except(Hayai).Except(Pp)) RuntimeTestHelpers.Touch(installer.Resolve(c.Probe));
        Assert.Empty(installer.MissingEngine());

        s.TranslateSource = "auto";

        Assert.Equal(Pp, installer.MissingEngine());
    }

    [Fact]
    public void Translator_UnpickedAuto_IsReadyWithTheChosenEnginesModels()
    {
        // 못 가린 자동은 일본어로 읽음 — 고른 엔진의 모델이 있으면 준비된 것 (중국어용 모델만으로는 아님)
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("rt"), TranslateSource = "auto" };
        using var env = new OnnxEnv(s);
        foreach (var file in new[] { TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(PpOcr.Files))
            RuntimeTestHelpers.Touch(env.ModelPath(file));
        Assert.False(new EmbeddedTranslator(s, env).IsReady);

        foreach (var file in NarOcr.Files) RuntimeTestHelpers.Touch(env.ModelPath(file));
        Assert.True(new EmbeddedTranslator(s, env).IsReady);
    }
}
