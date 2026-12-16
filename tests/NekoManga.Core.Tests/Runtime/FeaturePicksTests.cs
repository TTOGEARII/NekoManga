using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>FeaturePicks — 준비 창의 기능 단추가 체크한 행의 장부 (누가 체크했는지, 끌 때 무엇을 푸는지)</summary>
public class FeaturePicksTests
{
    private static readonly AppSettings S = new();
    private static IReadOnlyList<Component> Need(InstallFeature f) => ComponentCatalog.ForFeature(f, S);

    [Fact]
    public void Check_TakesOnlyRowsThatAreFree_AndRemembersThem()
    {
        var picks = new FeaturePicks();
        // 글자 감지 모델은 이미 깔렸고 LaMa는 이미 체크돼 있음
        var added = picks.Check(InstallFeature.Translate, Need(InstallFeature.Translate), c => c != ComponentCatalog.ModelCtd && c != ComponentCatalog.ModelLama);

        Assert.Equal(["model-nar-ocr", "model-nar-vocab"], added.Select(c => c.Id));
        Assert.True(picks.IsActive(InstallFeature.Translate));
        Assert.False(picks.IsActive(InstallFeature.Color));
    }

    [Fact]
    public void Uncheck_ReleasesOnlyWhatThatChipChecked()
    {
        var picks = new FeaturePicks();
        picks.Check(InstallFeature.Translate, Need(InstallFeature.Translate), c => c.Ocr != null);

        var freed = picks.Uncheck(InstallFeature.Translate, Need);

        Assert.Equal(["model-nar-ocr", "model-nar-vocab"], freed.Select(c => c.Id));
        Assert.False(picks.IsActive(InstallFeature.Translate));
    }

    [Fact]
    public void Uncheck_KeepsRowsAnotherActiveChipNeeds_AndHandsThemOver()
    {
        var picks = new FeaturePicks();
        picks.Check(InstallFeature.Color, Need(InstallFeature.Color), _ => true);
        // 재생성은 채색이 이미 체크한 것(ComfyUI·체크포인트…)을 빼고 제 것만 체크함
        var colorIds = Need(InstallFeature.Color).ToHashSet();
        picks.Check(InstallFeature.DecensorRegen, Need(InstallFeature.DecensorRegen), c => !colorIds.Contains(c));

        var freed = picks.Uncheck(InstallFeature.Color, Need);

        // 재생성도 쓰는 것은 남고 채색만 쓰는 것만 풀림
        Assert.DoesNotContain(ComponentCatalog.ComfyPortable, freed);
        Assert.DoesNotContain(ComponentCatalog.ModelCheckpoint, freed);
        Assert.Contains(ComponentCatalog.ModelIpAdapter, freed);
        Assert.Contains(ComponentCatalog.NodeWd14, freed);

        // 넘겨받은 것은 재생성을 끌 때 같이 풀림
        var freed2 = picks.Uncheck(InstallFeature.DecensorRegen, Need);
        Assert.Contains(ComponentCatalog.ComfyPortable, freed2);
        Assert.Contains(ComponentCatalog.ModelBodyParts, freed2);
    }

    [Fact]
    public void Uncheck_AChipThatCheckedNothing_ReleasesNothing()
    {
        var picks = new FeaturePicks();
        picks.Check(InstallFeature.Translate, Need(InstallFeature.Translate), _ => false);

        Assert.True(picks.IsActive(InstallFeature.Translate));
        Assert.Empty(picks.Uncheck(InstallFeature.Translate, Need));
    }

    [Fact]
    public void Forget_DropsARowTheUserUncheckedByHand()
    {
        var picks = new FeaturePicks();
        picks.Check(InstallFeature.Translate, Need(InstallFeature.Translate), _ => true);

        picks.Forget(ComponentCatalog.ModelLama);

        Assert.DoesNotContain(ComponentCatalog.ModelLama, picks.Uncheck(InstallFeature.Translate, Need));
    }

    [Fact]
    public void Clear_TurnsEveryChipOff()
    {
        var picks = new FeaturePicks();
        picks.Check(InstallFeature.Color, Need(InstallFeature.Color), _ => true);

        picks.Clear();

        Assert.False(picks.IsActive(InstallFeature.Color));
        Assert.Empty(picks.Uncheck(InstallFeature.Color, Need));
    }

    [Fact]
    public void Prerequisites_ComfyPartsBringTheUnpackerAndComfy()
    {
        Assert.Equal([ComponentCatalog.SevenZip, ComponentCatalog.ComfyPortable], FeaturePicks.Prerequisites([ComponentCatalog.ModelCtd, ComponentCatalog.NodeWd14]));
        // 내장 모델만 고르면 없음, ComfyUI 자신만 골라도 압축 풀기는 딸림
        Assert.Empty(FeaturePicks.Prerequisites([ComponentCatalog.ModelCtd, ComponentCatalog.ModelLama]));
        Assert.Equal([ComponentCatalog.SevenZip], FeaturePicks.Prerequisites([ComponentCatalog.ComfyPortable]));
        Assert.Empty(FeaturePicks.Prerequisites([ComponentCatalog.SevenZip]));
    }
}
