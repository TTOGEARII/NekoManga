using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>설정 창의 [연결 확인] — Ollama의 설치 모델 목록(주소 짓기·답 읽기), 무료 서비스마다 한 줄 결과, VRAM 안내.
/// 네트워크는 안 씀: Ollama는 가짜 <see cref="IOllamaTags"/>, 서비스는 보내는 자리를 바꿔 끼움.</summary>
public class TranslatorCheckTests
{
    private sealed class Tags(Func<string, IReadOnlyList<string>> answer) : IOllamaTags
    {
        public readonly List<string> Asked = [];
        public Task<IReadOnlyList<string>> ListAsync(string chatEndpoint, CancellationToken ct)
        {
            Asked.Add(chatEndpoint);
            return Task.FromResult(answer(chatEndpoint));
        }
    }

    [Theory]
    [InlineData("http://localhost:11434/v1/chat/completions", "http://localhost:11434/api/tags")]
    [InlineData("http://127.0.0.1:9999/v1/chat/completions/", "http://127.0.0.1:9999/api/tags")]
    [InlineData("http://192.168.0.5:11434", "http://192.168.0.5:11434/api/tags")]
    [InlineData("https://box.example/ollama/v1/chat/completions", "https://box.example/ollama/api/tags")]
    public void TagsUrl_SwapsTheChatPathForTheTagList(string chat, string tags)
    {
        Assert.Equal(tags, OllamaTags.TagsUrl(chat));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://localhost/v1/chat/completions")]
    public void TagsUrl_NotAnHttpAddress_IsNull(string chat)
    {
        Assert.Null(OllamaTags.TagsUrl(chat));
    }

    [Fact]
    public void ParseModels_ReadsTheNames_InOrder_WithoutBlanksOrRepeats()
    {
        var json = """{"models":[{"name":"gemma4:e4b","size":1},{"name":"qwen3:8b"},{"name":""},{"model":"no-name"},{"name":"gemma4:e4b"}]}""";

        Assert.Equal(["gemma4:e4b", "qwen3:8b"], OllamaTags.ParseModels(json));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"models\":null}")]
    [InlineData("[]")]
    [InlineData("<html>")]
    public void ParseModels_UnexpectedAnswer_IsEmpty(string json)
    {
        Assert.Empty(OllamaTags.ParseModels(json));
    }

    [Fact]
    public async Task CheckLocal_ListsModels_AndSaysWhetherTheChosenOneIsInstalled()
    {
        var tags = new Tags(_ => ["gemma4:e4b", "qwen3:8b"]);
        var s = new AppSettings { OllamaEndpoint = " http://localhost:11434/v1/chat/completions ", OllamaModel = "qwen3:8b" };

        var sent = new List<string>();
        Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            var body = JsonDocument.Parse(req.Content!.ReadAsStringAsync(ct).Result).RootElement;
            sent.Add($"{req.RequestUri} {body.GetProperty("model").GetString()} max={body.GetProperty("max_tokens").GetInt32()}");
            return Task.FromResult(Ok("[1] 안녕"));
        }

        var found = await TranslatorCheck.LocalAsync(s, tags, CancellationToken.None, Send);

        Assert.True(found.Ok);
        Assert.Equal(["gemma4:e4b", "qwen3:8b"], found.Models);
        Assert.Contains("번역 응답 확인", found.Message);
        Assert.Equal(["http://localhost:11434/v1/chat/completions"], tags.Asked);
        // 목록을 본 뒤 고른 모델로 진짜 번역 요청 한 번 (작은 상한)
        Assert.Equal(["http://localhost:11434/v1/chat/completions qwen3:8b max=1024"], sent);

        s.OllamaModel = "missing:1b";
        var missing = await TranslatorCheck.LocalAsync(s, tags, CancellationToken.None, Send);
        Assert.False(missing.Ok);
        Assert.Contains("ollama pull missing:1b", missing.Message);
        Assert.Equal(2, missing.Models.Count);   // 목록은 그래도 채움
        Assert.Single(sent);                     // 설치 안 된 모델로는 안 물음

        // 목록에는 있는데 부르면 실패하는 모델
        s.OllamaModel = "qwen3:8b";
        var broken = await TranslatorCheck.LocalAsync(s, tags, CancellationToken.None,
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }));
        Assert.False(broken.Ok);
        Assert.Equal(2, broken.Models.Count);
    }

    [Fact]
    public async Task CheckLocal_ServerOff_SaysToStartOllama()
    {
        var tags = new Tags(_ => throw new HttpRequestException("refused"));

        var r = await TranslatorCheck.LocalAsync(new AppSettings(), tags, CancellationToken.None);

        Assert.False(r.Ok);
        Assert.Empty(r.Models);
        Assert.Contains("Ollama 서버가 꺼져 있다냥", r.Message);
    }

    [Fact]
    public async Task CheckFree_OneLinePerEnabledService_WithoutDroppingTheRest()
    {
        var s = new AppSettings();
        foreach (var id in new[] { "OpenRouter", "Groq", "Gemini" })
        {
            var f = s.FreeServices.Single(x => x.Id == id);
            f.Enabled = true; f.ApiKey = id == "Gemini" ? "" : "key-" + id;
        }
        var asked = new List<string>();
        Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            asked.Add(req.RequestUri!.Host);
            return Task.FromResult(req.RequestUri.Host.Contains("openrouter")
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "[1] 안녕" }, finish_reason = "stop" } } })),
                });
        }

        var lines = await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send, plain: _ => new FakePlain());

        // 새 설정의 차례: Groq → (NVIDIA) → Gemini → OpenRouter → Google
        Assert.Equal(["Groq", "Gemini", "OpenRouter", "Google"], lines.Select(l => l.Id));
        Assert.Equal([true, false, false, true], lines.Select(l => l.Ok));
        Assert.Contains("API 키를 확인해 줘냥", lines[2].Message);
        Assert.Contains("번역 응답을 받았다냥", lines[0].Message);
        Assert.Contains("키가 없다냥", lines[1].Message);
        // 줄 안에 보일 짧은 글
        Assert.Equal(["번역 응답 확인", "키 없음", "키 오류", "번역 응답 확인"], lines.Select(l => l.Short));
        Assert.Equal(["api.groq.com", "openrouter.ai"], asked);   // 키 없는 서비스에는 안 물음
    }

    [Theory]
    [InlineData(429, "한도·서버")]
    [InlineData(402, "한도·서버")]
    [InlineData(503, "한도·서버")]
    [InlineData(404, "모델 없음")]
    [InlineData(418, "오류")]
    public async Task CheckFree_ShortReason_ByFailureKind(int status, string reason)
    {
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;
        var groq = s.FreeServices.Single(x => x.Id == "Groq");
        groq.Enabled = true; groq.ApiKey = "k";

        var lines = await TranslatorCheck.FreeAsync(s, CancellationToken.None,
            (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("{}") }));

        Assert.Equal(reason, Assert.Single(lines).Short);
        Assert.False(lines[0].Ok);
    }

    [Theory]
    [InlineData("DeepSeek", "api.deepseek.com")]
    [InlineData("Grok", "api.x.ai")]
    public async Task CheckPaid_AsksTheChosenLlmOnce(string engine, string host)
    {
        var s = new AppSettings { TranslateMode = "Free", PaidEngine = engine, DeepSeekApiKey = "ds", GrokApiKey = "xai" };
        var asked = new List<string>();
        Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            asked.Add(req.RequestUri!.Host + " " + req.Headers.GetValues("Authorization").Single());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "[1] 안녕" }, finish_reason = "stop" } } })),
            });
        }

        var line = await TranslatorCheck.PaidAsync(s, CancellationToken.None, Send);

        Assert.True(line!.Ok);
        Assert.Equal("번역 응답 확인", line.Short);
        Assert.Equal([host + " Bearer " + (engine == "Grok" ? "xai" : "ds")], asked);
    }

    [Fact]
    public async Task CheckPaid_NoKey_DoesNotAsk_BadKey_SaysKeyError_DeepL_IsNotChecked()
    {
        int asked = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            asked++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") });
        }

        var noKey = await TranslatorCheck.PaidAsync(new AppSettings { PaidEngine = "DeepSeek" }, CancellationToken.None, Send);
        Assert.Equal(("키 없음", false, 0), (noKey!.Short, noKey.Ok, asked));

        var bad = await TranslatorCheck.PaidAsync(new AppSettings { PaidEngine = "Grok", GrokApiKey = "x" }, CancellationToken.None, Send);
        Assert.Equal(("키 오류", false, 1), (bad!.Short, bad.Ok, asked));

        Assert.Null(await TranslatorCheck.PaidAsync(new AppSettings { PaidEngine = "DeepL", DeepLApiKey = "d" }, CancellationToken.None, Send));
        Assert.Equal(1, asked);
    }

    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } })),
    };

    private static AppSettings OnlyGroq()
    {
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;
        var groq = s.FreeServices.Single(x => x.Id == "Groq");
        groq.Enabled = true; groq.ApiKey = "k";
        return s;
    }

    [Fact]
    public async Task CheckFree_SendsOneSmallRealRequest_ToTheChosenModel()
    {
        var sent = new List<string>();
        Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            var body = JsonDocument.Parse(req.Content!.ReadAsStringAsync(ct).Result).RootElement;
            sent.Add($"{req.RequestUri!.Host} {body.GetProperty("model").GetString()} max={body.GetProperty("max_tokens").GetInt32()} user={body.GetProperty("messages")[1].GetProperty("content").GetString()}");
            return Task.FromResult(Ok("[1] 안녕"));
        }

        var line = Assert.Single(await TranslatorCheck.FreeAsync(OnlyGroq(), CancellationToken.None, Send));

        Assert.True(line.Ok);
        Assert.Equal(["api.groq.com qwen/qwen3.8-27b max=1024 user=[1] こんにちは"], sent);
        Assert.Equal(TimeSpan.FromSeconds(30), ((LlmTranslator)TranslatorFactory.ForFreeService(OnlyGroq().FreeServices.Single(f => f.Id == "Groq"), quick: true)).RequestTimeout);
    }

    [Theory]
    // 실패는 다시 보내지 않고 한 번에 가름
    [InlineData(429, "{}", "한도·서버")]
    [InlineData(401, "{}", "키 오류")]
    [InlineData(400, "{\"error\":{\"message\":\"Content Exists Risk\"}}", "거절")]
    [InlineData(404, "{}", "모델 없음")]
    public async Task CheckFree_AFailure_IsNotRetried(int status, string body, string reason)
    {
        int sent = 0;
        var line = Assert.Single(await TranslatorCheck.FreeAsync(OnlyGroq(), CancellationToken.None, (_, _) =>
        {
            sent++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) });
        }));

        Assert.Equal((reason, false), (line.Short, line.Ok));
        Assert.True(sent <= 2, $"sent {sent}");   // 400만 서비스별 값 없이 한 번 더 볼 수 있음
        if (status != 400) Assert.Equal(1, sent);
    }

    [Fact]
    public async Task CheckFree_Timeout_And_ConnectionFailure_AreNamed_WithoutASecondTry()
    {
        int sent = 0;
        var slow = Assert.Single(await TranslatorCheck.FreeAsync(OnlyGroq(), CancellationToken.None, (_, _) => { sent++; throw new TaskCanceledException("timeout"); }));
        Assert.Equal(("시간 초과", 1), (slow.Short, sent));

        var down = Assert.Single(await TranslatorCheck.FreeAsync(OnlyGroq(), CancellationToken.None, (_, _) => { sent++; throw new HttpRequestException("no route"); }));
        Assert.Equal(("연결 실패", 2), (down.Short, sent));
    }

    [Fact]
    public async Task CheckFree_EmptyAnswer_IsAFailure()
    {
        var line = Assert.Single(await TranslatorCheck.FreeAsync(OnlyGroq(), CancellationToken.None, (_, _) => Task.FromResult(Ok(""))));

        Assert.Equal(("빈 답", false), (line.Short, line.Ok));
    }

    private sealed class FakePlain : PlainTranslator
    {
        public override Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<string>>([.. texts.Select(_ => "안녕")]);
    }

    [Theory]
    [InlineData(0, "")]                 // 못 읽었으면 안내 없음
    [InlineData(4096, "4GB")]
    [InlineData(8192, "8GB")]
    [InlineData(12288, "12GB")]
    [InlineData(24576, "24GB")]
    public void VramAdvice_NamesTheVram(int vramMb, string expected)
    {
        var text = TranslatorCheck.VramAdvice(vramMb);

        if (expected == "") Assert.Equal("", text);
        else Assert.Contains(expected, text);
    }

    [Fact]
    public void VramAdvice_EightGb_SuggestsTheDefaultModel()
    {
        Assert.Contains(TranslatorFactory.OllamaDefaultModel, TranslatorCheck.VramAdvice(8192));
        Assert.DoesNotContain(TranslatorFactory.OllamaDefaultModel, TranslatorCheck.VramAdvice(4096));
    }
}
