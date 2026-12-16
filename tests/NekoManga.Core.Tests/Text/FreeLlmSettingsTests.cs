using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>번역기 세 갈래(로컬·무료·유료)의 설정 — 서비스 목록, 기본값, 옛 TranslateEngine 이관, 쓸 수 있는 서비스 고르기, LLM 여부.
/// Load는 NEKO_SETTINGS로 임시 폴더의 파일만 읽는다.</summary>
[Collection("Env")]
public class FreeLlmSettingsTests
{
    private static AppSettings LoadJson(TempDir t, string json)
    {
        var path = t.At("settings.json");
        File.WriteAllText(path, json);
        return RuntimeTestHelpers.WithEnv("NEKO_SETTINGS", path, AppSettings.Load);
    }

    private static FreeLlmService Entry(AppSettings s, string id) => s.FreeServices.Single(f => f.Id == id);

    [Fact]
    public void Catalog_ListsTheServicesInOrder_GoogleLast()
    {
        Assert.Equal(["Groq", "Nvidia", "Gemini", "OpenRouter", "Google"], FreeLlmCatalog.All.Select(e => e.Id));
        Assert.All(FreeLlmCatalog.All.Where(e => e.Id != "Google"), e =>
        {
            Assert.True(e.NeedsKey);
            Assert.StartsWith("https://", e.Endpoint);
            Assert.EndsWith("/chat/completions", e.Endpoint);
            Assert.StartsWith("https://", e.KeyUrl);
            Assert.NotEqual("", e.DefaultModel);
        });
        Assert.False(FreeLlmCatalog.Find("Google")!.NeedsKey);
        Assert.Null(FreeLlmCatalog.Find("Mistral"));
        Assert.Null(FreeLlmCatalog.Find("GitHubModels"));
    }

    [Theory]
    [InlineData("OpenRouter", "https://openrouter.ai/api/v1/chat/completions", "nvidia/nemotron-3-ultra-550b-a55b:free")]
    [InlineData("Groq", "https://api.groq.com/openai/v1/chat/completions", "qwen/qwen3.8-27b")]
    [InlineData("Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", "gemini-flash-lite-latest")]
    [InlineData("Nvidia", "https://integrate.api.nvidia.com/v1/chat/completions", "qwen/qwen4-35b-a3b")]
    public void Catalog_EndpointsAndDefaultModels(string id, string endpoint, string model)
    {
        var e = FreeLlmCatalog.Find(id)!;

        Assert.Equal(endpoint, e.Endpoint);
        Assert.Equal(model, e.DefaultModel);
    }

    [Theory]
    [InlineData("https://openrouter.ai/settings/keys", true)]
    [InlineData("https://ollama.com/download", true)]
    [InlineData("https://console.x.ai/", true)]
    [InlineData("https://platform.deepseek.com/api_keys", true)]
    [InlineData("https://www.deepl.com/your-account/keys", true)]
    [InlineData("https://platform.deepseek.com", false)]        // 뿌리 주소는 목록의 주소가 아님
    [InlineData("http://openrouter.ai/settings/keys", false)]   // https만
    [InlineData("https://example.com/keys", false)]             // 목록에 없는 주소
    [InlineData("cmd.exe", false)]
    [InlineData("", false)]
    public void CanOpen_OnlyHttpsUrlsFromTheCatalog(string url, bool ok)
    {
        Assert.Equal(ok, FreeLlmCatalog.CanOpen(url));
    }

    [Theory]
    [InlineData("DeepSeek")]
    [InlineData("Grok")]
    [InlineData("DeepL")]
    [InlineData("Ollama")]
    [InlineData("Groq")]
    public void KeyUrl_KnowsPaidServicesAndOllamaToo(string id)
    {
        Assert.StartsWith("https://", FreeLlmCatalog.KeyUrl(id));
        Assert.True(FreeLlmCatalog.CanOpen(FreeLlmCatalog.KeyUrl(id)));
    }

    [Theory]
    // 키를 실제로 만드는 쪽
    [InlineData("DeepSeek", "https://platform.deepseek.com/api_keys")]
    [InlineData("Grok", "https://console.x.ai/")]
    [InlineData("DeepL", "https://www.deepl.com/your-account/keys")]
    [InlineData("Ollama", "https://ollama.com/download")]
    [InlineData("Nope", "")]
    public void KeyUrl_PaidServices_OpenTheKeyPage(string id, string url)
    {
        Assert.Equal(url, FreeLlmCatalog.KeyUrl(id));
    }

    [Fact]
    public void Defaults_FreeMode_AllServicesListed_OnlyGoogleOn()
    {
        var s = new AppSettings();

        Assert.Equal("Free", s.TranslateMode);
        Assert.Equal("DeepSeek", s.PaidEngine);
        Assert.False(s.FreeFallbackLocal);
        Assert.Equal(FreeLlmCatalog.All.Select(e => e.Id), s.FreeServices.Select(f => f.Id));
        Assert.Equal(["Google"], s.FreeServices.Where(f => f.Enabled).Select(f => f.Id));
        Assert.All(s.FreeServices, f => Assert.Equal("", f.ApiKey));
        Assert.False(s.UsesLlmTranslator);
        Assert.IsType<GoogleTranslator>(TranslatorFactory.Create(s));
        Assert.Equal("무료 LLM · Google 번역", TranslatorFactory.EngineLabel(s));
    }

    [Theory]
    // 옛 TranslateEngine → 방식 · 유료 번역기 · 켜진 무료 서비스
    [InlineData("Google", "Free", "DeepSeek", "Google")]
    [InlineData("DeepL", "Paid", "DeepL", "Google")]
    [InlineData("DeepSeek", "Paid", "DeepSeek", "Google")]
    [InlineData("Grok", "Paid", "Grok", "Google")]
    [InlineData("Ollama", "Local", "DeepSeek", "Google")]
    [InlineData("Nvidia", "Free", "DeepSeek", "Nvidia,Google")]
    [InlineData("Papago", "Free", "DeepSeek", "Google")]
    public void Load_OldEngine_BecomesTheNewMode(string engine, string mode, string paid, string enabled)
    {
        using var t = new TempDir();

        var s = LoadJson(t, $"{{\"SettingsVersion\": 2, \"TranslateEngine\": \"{engine}\"}}");

        Assert.Equal(mode, s.TranslateMode);
        Assert.Equal(paid, s.PaidEngine);
        Assert.Equal(enabled.Split(','), s.FreeServices.Where(f => f.Enabled).Select(f => f.Id));
    }

    [Fact]
    public void Load_OldFileWithKeys_KeepsEveryKey_AndMovesTheNvidiaKey()
    {
        using var t = new TempDir();

        var s = LoadJson(t, """
            {"SettingsVersion": 2, "TranslateEngine": "Nvidia", "DeepLApiKey": "dl:fx", "DeepSeekApiKey": "ds", "GrokApiKey": "xai",
             "NvidiaApiKey": "nvapi-1", "NvidiaModel": "my/model", "OllamaModel": "qwen3:8b"}
            """);

        Assert.Equal(("dl:fx", "ds", "xai"), (s.DeepLApiKey, s.DeepSeekApiKey, s.GrokApiKey));
        Assert.Equal("qwen3:8b", s.OllamaModel);
        Assert.Equal("nvapi-1", Entry(s, "Nvidia").ApiKey);
        Assert.Equal("my/model", Entry(s, "Nvidia").Model);
        Assert.Equal("", s.NvidiaApiKey);   // 옮긴 뒤 옛 칸은 비움 (키가 두 군데 남지 않게)
        Assert.True(s.UsesLlmTranslator);
    }

    [Fact]
    public void Load_NvidiaKeyWithAnotherEngine_StillMovesTheKey_ButLeavesNvidiaOff()
    {
        using var t = new TempDir();

        var s = LoadJson(t, """{"TranslateEngine": "DeepSeek", "DeepSeekApiKey": "ds", "NvidiaApiKey": "nvapi-2"}""");

        Assert.Equal("Paid", s.TranslateMode);
        Assert.Equal("nvapi-2", Entry(s, "Nvidia").ApiKey);
        Assert.False(Entry(s, "Nvidia").Enabled);
    }

    [Fact]
    public void Load_NewFile_IsNotMigratedAgain()
    {
        using var t = new TempDir();
        var path = t.At("settings.json");
        var s = new AppSettings { TranslateMode = "Local", TranslateEngine = "DeepSeek" };
        Entry(s, "Groq").Enabled = true; Entry(s, "Groq").ApiKey = "gsk"; Entry(s, "Groq").Model = "m";
        // 차례를 바꿔 저장: Groq를 맨 앞으로
        var groq = Entry(s, "Groq"); s.FreeServices.Remove(groq); s.FreeServices.Insert(0, groq);
        RuntimeTestHelpers.WithEnv("NEKO_SETTINGS", path, s.Save);

        var back = RuntimeTestHelpers.WithEnv("NEKO_SETTINGS", path, AppSettings.Load);

        Assert.Equal(AppSettings.CurrentSettingsVersion, back.SettingsVersion);
        Assert.Equal("Local", back.TranslateMode);
        Assert.Equal("Groq", back.FreeServices[0].Id);
        Assert.Equal(new FreeLlmService { Id = "Groq", Enabled = true, ApiKey = "gsk", Model = "m" }, back.FreeServices[0]);
        Assert.Equal(s.FreeServices, back.FreeServices);
    }

    [Fact]
    public void Load_BrokenServiceList_IsRepaired()
    {
        using var t = new TempDir();

        // 모르는 서비스·겹친 항목·null 글·빠진 서비스
        var s = LoadJson(t, """
            {"TranslateMode": "Free", "FreeServices": [
              {"Id": "Mistral", "Enabled": true, "ApiKey": "m"},
              {"Id": "Groq", "Enabled": true, "ApiKey": null, "Model": null},
              {"Id": "Groq", "Enabled": false, "ApiKey": "dup"},
              null
            ]}
            """);

        Assert.Equal(["Groq", "Nvidia", "Gemini", "OpenRouter", "Google"], s.FreeServices.Select(f => f.Id));
        Assert.Equal(("", ""), (Entry(s, "Groq").ApiKey, Entry(s, "Groq").Model));
        Assert.False(Entry(s, "Google").Enabled);   // 빠져서 채운 서비스는 꺼진 채
    }

    [Theory]
    [InlineData("{\"TranslateMode\": \"Cloud\"}")]
    [InlineData("{\"TranslateMode\": null, \"PaidEngine\": \"Papago\", \"FreeServices\": null}")]
    public void Load_UnknownModeOrPaidEngine_FallBackToDefaults(string json)
    {
        using var t = new TempDir();

        var s = LoadJson(t, json);

        Assert.Equal("Free", s.TranslateMode);
        Assert.Equal("DeepSeek", s.PaidEngine);
        Assert.Equal(new AppSettings().FreeServices, s.FreeServices);
    }

    [Fact]
    public void Usable_NeedsEnabledAndAKey_KeepsTheListOrder()
    {
        var s = new AppSettings();
        Entry(s, "OpenRouter").Enabled = true;                                   // 키 없음 → 못 씀
        Entry(s, "Groq").Enabled = true; Entry(s, "Groq").ApiKey = " gsk ";
        Entry(s, "Gemini").ApiKey = "g";                                          // 꺼짐 → 못 씀
        Entry(s, "Nvidia").Enabled = true; Entry(s, "Nvidia").ApiKey = "c";

        Assert.Equal(["Groq", "Nvidia", "Google"], FreeLlmCatalog.Usable(s).Select(f => f.Id));
        Assert.True(s.UsesLlmTranslator);
        Assert.IsType<RotatingTranslator>(TranslatorFactory.Create(s));
        Assert.Equal("무료 LLM · Groq 외 2곳", TranslatorFactory.EngineLabel(s));
    }

    [Theory]
    [InlineData("Local", "", "", true)]
    [InlineData("Paid", "DeepSeek", "k", true)]
    [InlineData("Paid", "Grok", "k", true)]
    [InlineData("Paid", "DeepSeek", " ", false)]   // 키가 없으면 Google로 떨어짐
    [InlineData("Paid", "DeepL", "k", false)]      // DeepL은 LLM이 아님
    [InlineData("Free", "DeepSeek", "k", false)]   // 무료 방식에서는 유료 키를 안 봄
    public void UsesLlmTranslator_ByMode(string mode, string paid, string key, bool llm)
    {
        var s = new AppSettings { TranslateMode = mode, PaidEngine = paid, DeepSeekApiKey = key, GrokApiKey = key, DeepLApiKey = key };

        Assert.Equal(llm, s.UsesLlmTranslator);
        Assert.Equal(llm, TranslatorFactory.IsLlm(s));
        Assert.Equal(llm, TranslatorFactory.Create(s) is IChatModel);
    }

    [Fact]
    public void EngineLabel_OneFreeLlmOnly_NamesIt_PaidWithoutAKey_SaysGoogle()
    {
        var one = new AppSettings();
        foreach (var f in one.FreeServices) f.Enabled = false;
        Entry(one, "OpenRouter").Enabled = true; Entry(one, "OpenRouter").ApiKey = "k";
        Assert.Equal("무료 LLM · OpenRouter", TranslatorFactory.EngineLabel(one));

        // 유료인데 키가 없으면 실제로 도는 것은 Google 번역
        Assert.Equal("Google 번역", TranslatorFactory.EngineLabel(new AppSettings { TranslateMode = "Paid" }));
    }

    [Fact]
    public void KeyEdited_FirstKey_TurnsTheServiceOn_LaterEditsLeaveTheTickAlone()
    {
        var f = new FreeLlmService { Id = "Groq" };

        Assert.True(FreeLlmCatalog.KeyEdited(f, " gsk "));      // 빈 칸 → 키: 켬
        Assert.Equal(("gsk", true), (f.ApiKey, f.Enabled));

        f.Enabled = false;                                       // 사용자가 다시 끔
        Assert.False(FreeLlmCatalog.KeyEdited(f, "gsk-2"));     // 키를 고친 것으로는 안 켬
        Assert.False(f.Enabled);
        Assert.False(FreeLlmCatalog.KeyEdited(f, ""));          // 지움
        Assert.Equal("", f.ApiKey);
        Assert.False(FreeLlmCatalog.KeyEdited(f, "   "));       // 빈칸뿐인 글은 키가 아님
        Assert.False(f.Enabled);
        Assert.True(FreeLlmCatalog.KeyEdited(f, "gsk-3"));      // 다시 빈 칸 → 키
    }

    [Theory]
    [InlineData("Groq", true, "", true)]       // 켰는데 키가 없음 → 건너뜀
    [InlineData("Groq", true, "  ", true)]
    [InlineData("Groq", true, "k", false)]
    [InlineData("Groq", false, "", false)]     // 꺼 둔 줄은 알릴 것 없음
    [InlineData("Google", true, "", false)]    // 키가 필요 없는 서비스
    public void SkippedForKey_OnlyATickedServiceThatNeedsAKeyAndHasNone(string id, bool enabled, string key, bool skipped)
    {
        Assert.Equal(skipped, FreeLlmCatalog.SkippedForKey(new FreeLlmService { Id = id, Enabled = enabled, ApiKey = key }));
    }

    [Fact]
    public void Free_NothingUsable_FallsBackToGoogle()
    {
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;

        Assert.IsType<GoogleTranslator>(TranslatorFactory.Create(s));
        Assert.False(s.UsesLlmTranslator);
    }

    [Fact]
    public void ShallowClone_CopiesTheServiceList()
    {
        var s = new AppSettings();

        var copy = s.ShallowClone();
        Entry(copy, "Groq").ApiKey = "changed";
        copy.FreeServices.RemoveAt(0);

        Assert.Equal("", Entry(s, "Groq").ApiKey);
        Assert.Equal(FreeLlmCatalog.All.Count, s.FreeServices.Count);
    }

    [Fact]
    public void WithEngine_AppliesTheSameMappingAsTheMigration()
    {
        var s = new AppSettings { NvidiaApiKey = "nv" };

        s.ApplyLegacyEngine("Nvidia");

        Assert.Equal("Free", s.TranslateMode);
        Assert.True(Entry(s, "Nvidia").Enabled);
        Assert.Equal("nv", Entry(s, "Nvidia").ApiKey);
    }
}
