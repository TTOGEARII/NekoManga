using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>무료 방식은 무료 모델만 쓴다 (사용자 요구) — 무료 모델 판정 표, 무료가 아닌 모델로는 요청을 아예 안 보냄, Cerebras 빼기.</summary>
[Collection("Env")]
public class FreeOnlyTests
{
    [Theory]
    // OpenRouter: :free로 끝나는 것만
    [InlineData("OpenRouter", "google/gemma-4-31b-it:free", true)]
    [InlineData("OpenRouter", "google/gemma-4-31b-it", false)]
    [InlineData("OpenRouter", "openai/gpt-6", false)]
    [InlineData("OpenRouter", "~anthropic/claude-latest:free", false)]
    [InlineData("OpenRouter", "scaledown/toolcall:free", false)]
    [InlineData("OpenRouter", "google/gemma-4-31b-it:FREE", false)]
    [InlineData("OpenRouter", "openrouter/free", false)]
    [InlineData("OpenRouter", "", false)]
    // Gemini: 무료 등급이 있는 계열(flash·gemma)만
    [InlineData("Gemini", "gemini-3.8-flash", true)]
    [InlineData("Gemini", "models/gemini-3.8-flash", true)]
    [InlineData("Gemini", "gemini-3.5-flash-lite", true)]
    [InlineData("Gemini", "gemini-flash-latest", true)]
    [InlineData("Gemini", "gemini-flash-lite-latest", true)]
    [InlineData("Gemini", "gemini-3-flash-preview", true)]
    [InlineData("Gemini", "gemma-4-31b-it", false)]            // 생각을 답에 섞어 보내 번역에 못 씀
    [InlineData("Gemini", "gemini-2.5-flash", false)]          // 새 사용자에게 닫힌 모델 (404)
    [InlineData("Gemini", "gemini-2.5-flash-lite", false)]
    [InlineData("Gemini", "gemini-3.1-flash-lite", true)]
    [InlineData("Groq", "allam-2-7b", false)]                  // 엉뚱한 답을 냄
    [InlineData("Gemini", "gemini-2.5-pro", false)]
    [InlineData("Gemini", "gemini-3.1-pro-preview", false)]
    [InlineData("Gemini", "gemini-pro-latest", false)]
    [InlineData("Gemini", "gemini-4-argon", false)]
    [InlineData("Gemini", "gemini-4-hydrogen", false)]
    [InlineData("Gemini", "gemini-3-flash-tts", false)]
    [InlineData("Gemini", "gemini-3-flash-image", false)]
    [InlineData("Gemini", "gemini-embedding-2", false)]
    [InlineData("Gemini", "", false)]
    // Groq·NVIDIA: 번역에 쓸 수 있는 모델이면 무료 (손으로 적은 이름도)
    [InlineData("Groq", "qwen/qwen3.8-27b", true)]
    [InlineData("Groq", "some/typed-model", true)]
    [InlineData("Groq", "whisper-large-v4", false)]
    [InlineData("Nvidia", "qwen/qwen4-35b-a3b", true)]
    [InlineData("Nvidia", "nvidia/nv-embedqa-e5-v5", false)]
    [InlineData("Nvidia", " ", false)]
    // Google 번역은 모델이 없음, 모르는 서비스는 무료가 아님
    [InlineData("Google", "", true)]
    [InlineData("Cerebras", "qwen-3.8-27b", false)]
    public void IsFreeModel_Table(string service, string model, bool free)
    {
        Assert.Equal(free, FreeLlmCatalog.IsFreeModel(service, model));
    }

    [Fact]
    public void Catalog_HasNoCerebras_AndEveryDefaultIsAFreeModel()
    {
        Assert.Equal(["Groq", "Nvidia", "Gemini", "OpenRouter", "Google"], FreeLlmCatalog.All.Select(e => e.Id));
        Assert.All(FreeLlmCatalog.All.Where(e => e.IsLlm), e => Assert.All(e.Preferred, m => Assert.True(FreeLlmCatalog.IsFreeModel(e.Id, m), e.Id + " " + m)));
    }

    [Fact]
    public void Load_SavedCerebrasEntry_IsDropped()
    {
        using var t = new TempDir();
        var path = t.At("settings.json");
        File.WriteAllText(path, """
            {"SettingsVersion": 3, "TranslateMode": "Free", "FreeServices": [
              {"Id": "Cerebras", "Enabled": true, "ApiKey": "csk", "Model": "qwen-3.8-27b"},
              {"Id": "Groq", "Enabled": true, "ApiKey": "gsk", "Model": ""},
              {"Id": "Google", "Enabled": true, "ApiKey": "", "Model": ""}
            ]}
            """);

        var s = RuntimeTestHelpers.WithEnv("NEKO_SETTINGS", path, AppSettings.Load);

        Assert.Equal(["Groq", "Google", "Nvidia", "Gemini", "OpenRouter"], s.FreeServices.Select(f => f.Id));   // 저장된 차례는 그대로, 빠진 것만 뒤에
        Assert.Equal(["Groq", "Google"], FreeLlmCatalog.Usable(s).Select(f => f.Id));
    }

    [Theory]
    [InlineData("OpenRouter", "openai/gpt-6", "무료 모델(:free)만 쓴다냥 — 설정에서 다시 골라 줘냥")]
    [InlineData("OpenRouter", "google/gemma-4-31b-it", "무료 모델(:free)만 쓴다냥 — 설정에서 다시 골라 줘냥")]
    [InlineData("Gemini", "gemini-3.1-pro-preview", "무료 등급이 있는 모델만 쓴다냥 — 설정에서 다시 골라 줘냥")]
    [InlineData("Gemini", "gemini-4-argon", "무료 등급이 있는 모델만 쓴다냥 — 설정에서 다시 골라 줘냥")]
    public async Task FreeService_WithANonFreeModel_NeverSends_AndIsDroppedWithAWarning(string id, string model, string warning)
    {
        int sent = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c)
        {
            sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "[1] 안녕" }, finish_reason = "stop" } } })),
            });
        }
        var paid = TranslatorFactory.ForFreeService(new FreeLlmService { Id = id, Enabled = true, ApiKey = "k", Model = model }, Send);
        var free = TranslatorFactory.ForFreeService(new FreeLlmService { Id = "Groq", Enabled = true, ApiKey = "k" }, Send);
        Assert.False(paid is IChatModel);   // 화 전체 검수로도 못 보냄
        var notes = new List<string>();
        var r = new RotatingTranslator([new(id, id, paid), new("Groq", "Groq", free)]) { Notify = notes.Add };

        Assert.Equal(["안녕"], await r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal("NONE", await SendsOnlyToTheFreeOne(r));

        Assert.Equal(["Groq"], r.Alive);
        Assert.Contains(notes, n => n.Contains(warning) && n.Contains(model));
        Assert.Contains(id + "(무료 모델 아님)", r.Summary());

        async Task<string> SendsOnlyToTheFreeOne(RotatingTranslator rot)
        {
            int before = sent;
            await rot.TranslateAsync(["さよなら"], "ja", "ko", CancellationToken.None);
            Assert.Equal(before + 1, sent);   // 무료 모델의 서비스로만 한 번
            return "NONE";
        }
    }

    [Fact]
    public async Task FreeMode_Factory_BlocksASavedNonFreeModel_AndTheCheckSaysSo()
    {
        // 옛 설정 파일에 남았거나 손으로 적은 유료 모델
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;
        var or = s.FreeServices.Single(f => f.Id == "OpenRouter");
        or.Enabled = true; or.ApiKey = "k"; or.Model = "openai/gpt-6";
        int sent = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c) { sent++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }); }

        var rotating = Assert.IsType<RotatingTranslator>(TranslatorFactory.Create(s));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rotating.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rotating.AskAsync("s", "u", 100, CancellationToken.None));
        var line = Assert.Single(await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send));

        Assert.Equal(0, sent);
        Assert.Equal((false, "무료 모델 아님"), (line.Ok, line.Short));
        Assert.Contains("무료 모델(:free)만 쓴다냥", line.Message);
        Assert.Contains("무료 모델(:free)만 쓴다냥", FreeLlmCatalog.NotFreeNote(or));
        or.Model = "";
        Assert.Null(FreeLlmCatalog.NotFreeNote(or));
    }

    [Fact]
    public void Filter_Gemini_KeepsOnlyFreeTierFamilies()
    {
        Assert.Equal(["gemini-3-flash-preview", "gemini-3.8-flash", "gemini-flash-latest", "gemini-flash-lite-latest"],
            FreeModels.Filter("Gemini", ["gemini-3.8-flash", "gemini-2.5-pro", "gemini-3.1-pro-preview", "gemini-pro-latest", "gemini-4-argon", "gemini-4-neon",
                "gemini-flash-latest", "gemini-flash-lite-latest", "gemini-2.5-flash-lite", "gemini-3-flash-preview", "gemma-4-31b-it", "gemini-3-flash-tts"]));
    }
}
