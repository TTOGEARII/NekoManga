using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>ComponentCatalog.ForFeature — 기능마다 받아야 하는 구성요소 표 (준비 창의 기능 단추)</summary>
public class ComponentFeatureTests
{
    private static string[] Ids(InstallFeature f, AppSettings? s = null) =>
        ComponentCatalog.ForFeature(f, s ?? new AppSettings()).Select(c => c.Id).ToArray();

    [Theory]
    [InlineData(InstallFeature.Translate, "model-ctd,model-lama,model-nar-ocr,model-nar-vocab")]
    [InlineData(InstallFeature.DecensorBasic, "model-lama,model-censor,model-aletheia-mrcnn,model-aletheia-bar,model-aletheia-mosaic")]
    [InlineData(InstallFeature.DecensorRegen, "model-censor,model-aletheia-mrcnn,7zr,comfyui,node-layerstyle,node-cnaux,model-wai,model-cn-union,model-bodyparts,model-wdtagger")]
    [InlineData(InstallFeature.Color, "7zr,comfyui,node-wd14,model-colortagger,model-colortagger-tags,node-pysssss,node-layerstyle,node-cnaux,node-ipadapter,model-wai,model-cn-union,model-ipadapter,model-clipvision")]
    [InlineData(InstallFeature.SfxCarrot, "model-ctd,model-lama,model-nar-ocr,model-nar-vocab,model-koharu-layout")]
    [InlineData(InstallFeature.SelfTrain, "model-censor,7zr,comfyui,model-censor-pt")]
    public void ForFeature_DefaultSettings_ListsWhatTheFeatureNeeds(InstallFeature feature, string expected)
    {
        Assert.Equal(expected.Split(','), Ids(feature));
    }

    [Fact]
    public void ForFeature_Translate_FollowsTheChosenOcrEngine()
    {
        var hayai = Ids(InstallFeature.Translate, new AppSettings { OcrEngine = "Hayai" });

        Assert.Equal(["model-ctd", "model-lama", "model-hayai-prefill", "model-hayai-decode", "model-hayai-pos", "model-hayai-tokenizer"], hayai);
    }

    [Fact]
    public void ForFeature_ChineseSource_TakesTheChineseOcr_WhateverEngineIsChosen()
    {
        var s = new AppSettings { OcrEngine = "Hayai", TranslateSource = "zh" };

        Assert.Equal(["model-ctd", "model-lama", "model-ppocr-det", "model-ppocr-rec", "model-ppocr-dict"], Ids(InstallFeature.Translate, s));
        Assert.Contains("model-ppocr-rec", Ids(InstallFeature.SfxCarrot, s));
        Assert.DoesNotContain("model-hayai-decode", Ids(InstallFeature.SfxCarrot, s));
    }

    [Fact]
    public void ForFeature_AutoSource_TakesTheChosenOcrAndTheChineseOcr()
    {
        // 원본 언어가 자동이면 작업마다 가려서 둘 다 씀
        var s = new AppSettings { OcrEngine = "Hayai", TranslateSource = "auto" };

        Assert.Equal(["model-ctd", "model-lama", "model-hayai-prefill", "model-hayai-decode", "model-hayai-pos", "model-hayai-tokenizer", "model-ppocr-det", "model-ppocr-rec", "model-ppocr-dict"],
            Ids(InstallFeature.Translate, s));
    }

    [Fact]
    public void ForFeature_KeepsInstallOrder_AndComfyBeforeItsNodes()
    {
        var all = ComponentCatalog.All.ToList();
        foreach (var f in Enum.GetValues<InstallFeature>())
        {
            var list = ComponentCatalog.ForFeature(f, new AppSettings());
            var order = list.Select(c => all.IndexOf(c)).ToList();

            Assert.DoesNotContain(-1, order);
            Assert.Equal(order.OrderBy(i => i), order);
            Assert.Equal(list.Count, list.Distinct().Count());
            // ComfyUI 쪽 구성요소가 하나라도 있으면 압축 풀기·ComfyUI도 같이
            if (list.Any(c => c.ForComfy))
            {
                Assert.Contains(ComponentCatalog.SevenZip, list);
                Assert.Contains(ComponentCatalog.ComfyPortable, list);
            }
        }
    }

    [Fact]
    public void ForFeature_DoesNotDependOnTheInstallSwitches()
    {
        // 기능 단추는 '채색도 설치'·효과음 방식 설정과 상관없이 그 기능의 것을 다 돌려줌
        var s = new AppSettings { InstallColor = false, EnableTranslate = false, SfxMode = "Off" };

        Assert.Contains("model-ipadapter", Ids(InstallFeature.Color, s));
        Assert.Contains("model-koharu-layout", Ids(InstallFeature.SfxCarrot, s));
    }
}
