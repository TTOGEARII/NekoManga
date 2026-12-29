using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>FeatureReadiness — 설정의 '추가 기능' 탭이 카드마다 '지금 쓸 수 있는지'를 말하는 규칙.
/// 켜 두었는데 조건이 안 맞아 안 도는 것을 쓸 수 있다고 하면, 안 되는 까닭을 끝까지 모르게 됨</summary>
public class FeatureReadinessTests
{
    private static AppSettings S(Action<AppSettings>? set = null)
    {
        var s = new AppSettings { TranslateSource = "ja", TranslateTarget = "ko", TranslateMode = "Paid", PaidEngine = "DeepSeek", DeepSeekApiKey = "k" };
        set?.Invoke(s);
        return s;
    }

    [Theory]
    [InlineData(ChatGptAccount.LoggedIn, FeatureLevel.Ready, FeatureFix.None)]
    [InlineData(ChatGptAccount.LoggedOut, FeatureLevel.Missing, FeatureFix.Login)]
    [InlineData(ChatGptAccount.Checking, FeatureLevel.Checking, FeatureFix.None)]
    [InlineData(ChatGptAccount.Unknown, FeatureLevel.Missing, FeatureFix.None)]   // 읽지 못함 — 로그인하라고 하지 않음
    public void ChatGptFeatures_FollowTheAccount(ChatGptAccount account, FeatureLevel level, FeatureFix fix)
    {
        foreach (var state in new[] { FeatureReadiness.Dialogue(S(), account), FeatureReadiness.Titles(account), FeatureReadiness.Sounds(S(s => s.SfxMode = "Review"), account) })
            Assert.Equal((level, fix), (state.Level, state.Fix));
    }

    [Theory]
    [InlineData("ja", "ko", FeatureLevel.Ready)]
    [InlineData("auto", "ko", FeatureLevel.Ready)]     // 일본어 책으로 가려지면 됨
    [InlineData("zh", "ko", FeatureLevel.Missing)]
    [InlineData("ja", "en", FeatureLevel.Missing)]
    public void Dialogue_OnlyForJapaneseToKorean(string source, string target, FeatureLevel level)
    {
        var state = FeatureReadiness.Dialogue(S(s => (s.TranslateSource, s.TranslateTarget) = (source, target)), ChatGptAccount.LoggedIn);

        Assert.Equal((level, level == FeatureLevel.Ready ? FeatureFix.None : FeatureFix.Translate), (state.Level, state.Fix));
    }

    [Fact]
    public void Dialogue_WithTheAutoSource_SaysWhichBooks() =>
        Assert.Contains("일본어 책", FeatureReadiness.Dialogue(S(s => s.TranslateSource = "auto"), ChatGptAccount.LoggedIn).Text);

    [Theory]
    [InlineData("Keep", true)]
    [InlineData("Replace", true)]
    [InlineData("Review", false)]
    public void Sounds_OnlyTheDrawnOnesNeedAnAccount(string mode, bool ready)
    {
        var state = FeatureReadiness.Sounds(S(s => s.SfxMode = mode), ChatGptAccount.LoggedOut);

        Assert.Equal(ready ? FeatureLevel.Ready : FeatureLevel.Missing, state.Level);
    }

    [Fact]
    public void Sounds_LikeDialogue_NeedsNothing() =>
        // '대사처럼'은 SfxMode에 앞의 값이 남아 있음 — 그것을 보고 로그인하라고 하면 안 됨
        Assert.Equal(FeatureLevel.Ready, FeatureReadiness.Sounds(S(s => (s.SfxMode, s.TranslateBubbleOnly) = ("Review", false)), ChatGptAccount.LoggedOut).Level);

    [Theory]
    [InlineData("Paid", "DeepSeek", true)]
    [InlineData("Paid", "DeepL", false)]
    [InlineData("Local", "", true)]
    [InlineData("Free", "", false)]     // 처음 켜진 것은 Google뿐
    public void PageImageAndReview_NeedAnLlm(string mode, string paid, bool ready)
    {
        var s = S(x => (x.TranslateMode, x.PaidEngine) = (mode, paid.Length > 0 ? paid : x.PaidEngine));

        foreach (var state in new[] { FeatureReadiness.PageImage(s), FeatureReadiness.ChapterReview(s) })
        {
            Assert.Equal((ready ? FeatureLevel.Ready : FeatureLevel.Missing, ready ? FeatureFix.None : FeatureFix.Translate), (state.Level, state.Fix));
            Assert.Contains(NekoManga.Core.Engine.TranslatorFactory.EngineLabel(s, chatGpt: false), state.Text);   // 어느 번역기 이야기인지
        }
    }

    [Fact]
    public void PageImage_NamesTheChosenTranslator_NotChatGpt() =>
        // 대사를 ChatGPT로 번역해도 이 칸이 보내는 곳은 고른 번역기
        Assert.DoesNotContain("ChatGPT", FeatureReadiness.PageImage(S(s => s.TranslateDialogueChatGpt = true)).Text);

    [Theory]
    [InlineData(true, FeatureLevel.Ready, FeatureFix.None)]
    [InlineData(false, FeatureLevel.Missing, FeatureFix.Components)]
    public void Redraw_NeedsTheEngine(bool comfy, FeatureLevel level, FeatureFix fix) =>
        Assert.Equal((level, fix), (FeatureReadiness.Redraw(comfy, null).Level, FeatureReadiness.Redraw(comfy, null).Fix));

    [Fact]
    public void Redraw_WithoutItsModelFile_SaysWhich()
    {
        // 엔진은 있는데 모델이 없으면 작업이 시작도 안 됨 — '준비돼 있다'고 하면 안 됨
        var state = FeatureReadiness.Redraw(comfy: true, missingModel: @"X:\models\checkpoints\my.safetensors");

        Assert.Equal((FeatureLevel.Missing, FeatureFix.Components), (state.Level, state.Fix));
        Assert.Contains("my.safetensors", state.Text);
        Assert.DoesNotContain("X:", state.Text);
        Assert.Equal(FeatureLevel.Missing, FeatureReadiness.Redraw(comfy: false, missingModel: "a").Level);
    }

    [Theory]
    [InlineData("", "", "ck.safetensors")]
    [InlineData("ck.safetensors", "", "cn-promax.safetensors")]
    [InlineData("ck.safetensors", "cn-promax.safetensors", null)]
    [InlineData("ck.safetensors", "installed-promax.safetensors", null)]   // 설치기가 받은 이름으로도 됨
    public void MissingTextRegenModel_IsTheFirstFileThatIsNotThere(string checkpoint, string controlNet, string? missing)
    {
        using var t = new TempDir();
        var s = S(x => (x.LinkedComfyRoot, x.TextRegenCheckpoint, x.TextRegenControlNet, x.ColorControlNet, x.TextRegenCnStrength) = (t.Root, "ck.safetensors", "cn-promax.safetensors", "installed-promax.safetensors", 0.6));
        void Put(string dir, string name) { if (name.Length == 0) return; Directory.CreateDirectory(Path.Combine(s.ComfyRoot, "ComfyUI", "models", dir)); File.WriteAllText(Path.Combine(s.ComfyRoot, "ComfyUI", "models", dir, name), "x"); }
        Put("checkpoints", checkpoint);
        Put("controlnet", controlNet);

        var found = NekoManga.Core.Pipeline.PipelineRunner.MissingTextRegenModel(s, out string? standIn);

        Assert.Equal(missing, Path.GetFileName(found?.Path));
        Assert.Equal(missing?.StartsWith("cn"), found?.IsControlNet);
        Assert.Equal(controlNet.StartsWith("installed") ? controlNet : null, standIn);
        s.TextRegenCnStrength = 0;   // 안 쓰는 ControlNet은 안 봄
        if (checkpoint.Length > 0) Assert.Null(NekoManga.Core.Pipeline.PipelineRunner.MissingTextRegenModel(s, out _));
    }

    [Theory]
    [InlineData("a.example", "b.example", FeatureLevel.Ready)]
    [InlineData("a.example", "", FeatureLevel.Missing)]
    [InlineData("", "b.example", FeatureLevel.Missing)]
    public void Gallery_NeedsBothAddresses(string site, string data, FeatureLevel level) =>
        Assert.Equal(level, FeatureReadiness.Gallery(S(s => (s.GallerySite, s.GalleryData) = (site, data))).Level);
}
