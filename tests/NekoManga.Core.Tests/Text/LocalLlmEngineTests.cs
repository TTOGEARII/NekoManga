using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>LLM 번역기 둘(Ollama = 로컬 방식, NVIDIA = 무료 목록의 한 서비스) — 만들기·준비 판정·이름, 키 없는 요청, 긴 제한 시간, 꺼진 서버 안내, 429 다시 보내기.
/// 보내는 자리(<see cref="LlmTranslator.SendOverride"/>)만 가짜로 바꿔 본다 (진짜 Ollama·네트워크는 안 씀).</summary>
public class LocalLlmEngineTests
{
    private sealed class Wire
    {
        public readonly List<bool> HadAuth = [];
        public readonly List<string?> Auth = [];
        public readonly Queue<Func<HttpResponseMessage>> Next = new();
        public LlmTranslator Llm(string key = "key", string name = "DeepSeek", bool local = false) =>
            new("http://test.invalid/v1/chat/completions", key, "model-x", name, local: local)
            { SendOverride = Send, ResendWait = TimeSpan.Zero, RateLimitWait = TimeSpan.Zero };

        private Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            HadAuth.Add(req.Headers.Contains("Authorization"));
            Auth.Add(req.Headers.TryGetValues("Authorization", out var v) ? v.Single() : null);
            return Task.FromResult(Next.Dequeue()());
        }
    }

    private static HttpResponseMessage Answer(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } })),
    };

    private static HttpResponseMessage Busy() => new((HttpStatusCode)429) { Content = new StringContent("{}") };

    /// <summary>무료 방식에서 NVIDIA를 켜고 키를 넣은 설정 (Google은 기본대로 켜져 있음)</summary>
    private static AppSettings Nvidia(string key)
    {
        var s = new AppSettings();
        var nv = s.FreeServices.Single(f => f.Id == "Nvidia");
        nv.Enabled = true; nv.ApiKey = key;
        return s;
    }

    [Fact]
    public void Defaults_OllamaAndNvidia()
    {
        var s = new AppSettings();

        Assert.Equal("http://localhost:11434/v1/chat/completions", s.OllamaEndpoint);
        Assert.Equal("gemma4:e4b", s.OllamaModel);
        Assert.Equal("", s.NvidiaApiKey);
        Assert.Equal("", s.NvidiaModel);
        Assert.Equal("https://integrate.api.nvidia.com/v1/chat/completions", FreeLlmCatalog.Find("Nvidia")!.Endpoint);
    }

    [Fact]
    public void Ollama_NeedsNoKey_IsAnLlm_AndShowsItsModel()
    {
        var s = new AppSettings { TranslateMode = "Local" };

        Assert.IsType<LlmTranslator>(TranslatorFactory.Create(s));
        Assert.True(TranslatorFactory.IsLlm(s));
        Assert.Equal("로컬 LLM · gemma4:e4b", TranslatorFactory.EngineLabel(s));
    }

    [Theory]
    [InlineData("nv-key", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]   // 키가 없으면 Google
    public void Nvidia_IsReadyOnlyWithAKey(string key, bool ready)
    {
        var s = Nvidia(key);

        Assert.Equal(ready, TranslatorFactory.Create(s) is RotatingTranslator);
        Assert.Equal(ready, TranslatorFactory.IsLlm(s));
        Assert.Equal(ready ? "무료 LLM · NVIDIA 외 1곳" : "무료 LLM · Google 번역", TranslatorFactory.EngineLabel(s));
    }

    [Fact]
    public void OtherEnginesKeys_DoNotMakeNvidiaReady()
    {
        var s = Nvidia("");
        s.DeepSeekApiKey = "ds"; s.GrokApiKey = "xai";

        Assert.IsType<GoogleTranslator>(TranslatorFactory.Create(s));
    }

    [Theory]
    // 비우면 기본값, 적으면 앞뒤 공백을 뗀 값
    [InlineData("", "", "로컬 LLM · gemma4:e4b", "http://localhost:11434/v1/chat/completions")]
    [InlineData("   ", "  ", "로컬 LLM · gemma4:e4b", "http://localhost:11434/v1/chat/completions")]
    [InlineData(" qwen3:8b ", " http://127.0.0.1:9999/v1/chat/completions ", "로컬 LLM · qwen3:8b", "http://127.0.0.1:9999/v1/chat/completions")]
    public void Ollama_BlankModelOrEndpoint_FallsBackToTheDefault(string model, string endpoint, string label, string endpointInUse)
    {
        var s = new AppSettings { TranslateMode = "Local", OllamaModel = model, OllamaEndpoint = endpoint };

        Assert.Equal(label, TranslatorFactory.EngineLabel(s));
        Assert.Equal(endpointInUse, TranslatorFactory.OllamaEndpointInUse(s));
        Assert.True(TranslatorFactory.IsLlm(s));
    }

    [Fact]
    public void Nvidia_BlankModel_FallsBackToTheDefault()
    {
        var s = Nvidia("k");
        s.FreeServices.Single(f => f.Id == "Nvidia").Model = "  ";

        Assert.Equal("qwen/qwen4-35b-a3b", FreeLlmCatalog.ModelInUse(s.FreeServices.Single(f => f.Id == "Nvidia")));
    }

    [Fact]
    public void Ollama_WaitsTenMinutes_TheCloudEnginesKeepTheirLimit()
    {
        var ollama = (LlmTranslator)TranslatorFactory.Create(new AppSettings { TranslateMode = "Local" });
        var deepSeek = (LlmTranslator)TranslatorFactory.Create(new AppSettings { TranslateMode = "Paid", PaidEngine = "DeepSeek", DeepSeekApiKey = "k" });
        var nvidia = (LlmTranslator)TranslatorFactory.ForFreeService(new FreeLlmService { Id = "Nvidia", ApiKey = "k" });

        Assert.Equal(TimeSpan.FromMinutes(10), ollama.RequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(150), deepSeek.RequestTimeout);
        Assert.Equal(TimeSpan.FromSeconds(150), nvidia.RequestTimeout);
    }

    [Fact]
    public async Task EmptyKey_SendsNoAuthorizationHeader_AKeyIsSentAsBearer()
    {
        var keyless = new Wire();
        keyless.Next.Enqueue(() => Answer("[1] 안녕"));
        keyless.Next.Enqueue(() => Answer("NONE"));
        var llm = keyless.Llm(key: "", name: "Ollama", local: true);
        Assert.Equal(["안녕"], await llm.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal("NONE", await llm.AskAsync("s", "u", 2048, CancellationToken.None));
        Assert.Equal([false, false], keyless.HadAuth);

        var keyed = new Wire();
        keyed.Next.Enqueue(() => Answer("[1] 안녕"));
        keyed.Next.Enqueue(() => Answer("NONE"));
        var cloud = keyed.Llm(key: "nv-key", name: "NVIDIA");
        await cloud.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None);
        await cloud.AskAsync("s", "u", 2048, CancellationToken.None);
        Assert.Equal(["Bearer nv-key", "Bearer nv-key"], keyed.Auth);
    }

    [Fact]
    public async Task Ollama_ServerNotRunning_SaysToStartOllama()
    {
        // 연결이 안 되면 한 번 다시 보내고, 또 안 되면 서버를 켜라고 알림 (영어 예외 글을 그대로 안 보임)
        var page = new Wire();
        page.Next.Enqueue(() => throw new HttpRequestException("Connection refused"));
        page.Next.Enqueue(() => throw new HttpRequestException("Connection refused"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            page.Llm(key: "", name: "Ollama", local: true).TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Contains("Ollama 서버가 꺼져 있다냥", ex.Message);
        Assert.Contains("Ollama를 실행", ex.Message);
        Assert.Equal(2, page.HadAuth.Count);

        var ask = new Wire();
        ask.Next.Enqueue(() => throw new HttpRequestException("Connection refused"));
        ask.Next.Enqueue(() => throw new HttpRequestException("Connection refused"));
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ask.Llm(key: "", name: "Ollama", local: true).AskAsync("s", "u", 2048, CancellationToken.None));
        Assert.Contains("Ollama 서버가 꺼져 있다냥", ex2.Message);
    }

    [Fact]
    public async Task CloudEngine_NetworkErrorTwice_StaysANetworkError()
    {
        var page = new Wire();
        page.Next.Enqueue(() => throw new HttpRequestException("끊겼다"));
        page.Next.Enqueue(() => throw new HttpRequestException("또 끊겼다"));

        await Assert.ThrowsAsync<HttpRequestException>(() => page.Llm().TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
    }

    [Fact]
    public async Task Ollama_ModelNotPulled_SaysToPullTheModel_NotToCheckAKey()
    {
        var wire = new Wire();
        wire.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            wire.Llm(key: "", name: "Ollama", local: true).TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));

        Assert.Contains("404", ex.Message);
        Assert.Contains("ollama pull model-x", ex.Message);
        Assert.DoesNotContain("API 키", ex.Message);
    }

    [Fact]
    public async Task TooManyRequests_IsSentAgainAfterAWait_ButOnlyTwice()
    {
        // 429(요청이 잦다)는 잠깐 쉬고 다시 보냄 — 두 번까지만, 그래도 막히면 알림
        var page = new Wire();
        page.Next.Enqueue(Busy);
        page.Next.Enqueue(() => Answer("[1] 안녕"));
        Assert.Equal(["안녕"], await page.Llm().TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal(2, page.HadAuth.Count);

        var ask = new Wire();
        ask.Next.Enqueue(Busy);
        ask.Next.Enqueue(Busy);
        ask.Next.Enqueue(() => Answer("NONE"));
        Assert.Equal("NONE", await ask.Llm().AskAsync("s", "u", 2048, CancellationToken.None));
        Assert.Equal(3, ask.HadAuth.Count);

        foreach (bool asking in new[] { false, true })
        {
            var blocked = new Wire();
            for (int i = 0; i < 3; i++) blocked.Next.Enqueue(Busy);
            var llm = blocked.Llm(name: "NVIDIA");
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => asking
                ? llm.AskAsync("s", "u", 2048, CancellationToken.None)
                : llm.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
            Assert.Contains("429", ex.Message);
            Assert.Contains("NVIDIA", ex.Message);
            Assert.DoesNotContain("API 키", ex.Message);
            Assert.Equal(3, blocked.HadAuth.Count);
        }
    }

    [Fact]
    public async Task OtherHttpErrors_AreNotSentAgain()
    {
        var wire = new Wire();
        wire.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") });

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => wire.Llm().TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));

        Assert.Contains("401", ex.Message);
        Assert.Contains("API 키", ex.Message);
        Assert.Single(wire.HadAuth);
    }
}
