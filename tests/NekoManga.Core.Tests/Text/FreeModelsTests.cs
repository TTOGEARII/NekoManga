using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>무료 서비스의 모델 목록 — 목록 주소, 답 읽기, 대화 모델만 거르기·차례, 저장한 모델이 목록에 없을 때 고르기, 모델 없음 응답.
/// 네트워크는 안 씀 (목록은 글로 주고, 보내는 자리는 가짜).</summary>
public class FreeModelsTests
{
    private static readonly string[] NvidiaLive =
        ["qwen/qwen4-35b-a3b", "nvidia/nv-embedqa-e5-v5", "moonshotai/kimi-k3.1-pro", "z-ai/glm-5.3-flash", "google/gemma-3-12b-it", "google/gemma-3-4b-it",
         "nvidia/nv-rerankqa-mistral-4b-v3", "meta/llama-guard-4-12b", "nvidia/parakeet-ctc-1.1b-asr", "nvidia/nemoretriever-ocr-v1", "black-forest-labs/flux.1-dev"];
    private static readonly string[] OpenRouterLive =
        ["google/gemma-4-31b-it:free", "openai/gpt-6", "google/gemma-4-26b-a4b-it:free", "z-ai/glm-5.3:free", "~anthropic/claude-latest:free", "google/gemma-4-31b-it", "openai/text-embedding-4:free"];

    private static FreeLlmEntry Entry(string id) => FreeLlmCatalog.Find(id)!;

    [Theory]
    [InlineData("OpenRouter", "https://openrouter.ai/api/v1/models", false)]
    [InlineData("Groq", "https://api.groq.com/openai/v1/models", true)]
    [InlineData("Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/models", true)]
    [InlineData("Nvidia", "https://integrate.api.nvidia.com/v1/models", false)]
    public void ModelsUrl_SitsNextToTheChatUrl(string id, string url, bool needsKey)
    {
        Assert.Equal(url, Entry(id).ModelsUrl);
        Assert.Equal(needsKey, Entry(id).ListNeedsKey);
    }

    [Fact]
    public void Catalog_DefaultIsTheFirstPreference_AndNvidiaHasNoDeepSeek()
    {
        Assert.All(FreeLlmCatalog.All.Where(e => e.IsLlm), e => Assert.Equal(e.Preferred[0], e.DefaultModel));
        // 2026-12-16에 실제로 불러 본 차례 (gemma-3은 목록에 있지만 404라 뺌)
        Assert.Equal(["qwen/qwen4-35b-a3b", "nvidia/riva-translate-4b-instruct-v2", "z-ai/glm-5.3-flash", "moonshotai/kimi-k3.1-pro"], Entry("Nvidia").Preferred);
        Assert.Equal(["nvidia/riva-translate-4b-instruct-v2"], FreeModels.Filter("Nvidia", ["nvidia/riva-translate-4b-instruct-v2"]));
        Assert.Equal(["nvidia/nemotron-3-ultra-550b-a55b:free", "google/gemma-4-31b-it:free", "nvidia/nemotron-3.5-super-vl:free", "z-ai/glm-5.3:free"], Entry("OpenRouter").Preferred);
        Assert.DoesNotContain(FreeLlmCatalog.All.SelectMany(e => e.Preferred), m => m.Contains("deepseek"));
    }

    [Fact]
    public void ParseIds_ReadsOpenAiAndGeminiShapes()
    {
        Assert.Equal(["a/b", "c"], FreeModels.ParseIds("""{"object":"list","data":[{"id":"a/b"},{"id":"c"},{"id":""},{"name":"x"}]}"""));
        Assert.Equal(["gemini-3.8-flash"], FreeModels.ParseIds("""{"data":[{"id":"models/gemini-3.8-flash"}]}"""));
        Assert.Empty(FreeModels.ParseIds("<html>"));
        Assert.Empty(FreeModels.ParseIds("{}"));
    }

    [Fact]
    public void Filter_Nvidia_DropsNonChatModels_AndSorts()
    {
        Assert.Equal(["google/gemma-3-12b-it", "google/gemma-3-4b-it", "moonshotai/kimi-k3.1-pro", "qwen/qwen4-35b-a3b", "z-ai/glm-5.3-flash"],
            FreeModels.Filter("Nvidia", NvidiaLive));
    }

    [Fact]
    public void Filter_OpenRouter_KeepsOnlyFreeIds_WithoutTildeAliases()
    {
        Assert.Equal(["google/gemma-4-26b-a4b-it:free", "google/gemma-4-31b-it:free", "z-ai/glm-5.3:free"], FreeModels.Filter("OpenRouter", OpenRouterLive));
    }

    [Fact]
    public void Filter_LiveLists_KeepOnlyTranslationModels()
    {
        // 2026-12-16에 실제로 받은 목록의 꼴
        Assert.Equal(["openai/gpt-oss-120b", "openai/gpt-oss-20b", "qwen/qwen3.8-27b"],
            FreeModels.Filter("Groq", ["whisper-large-v4", "qwen/qwen3.8-27b", "playai-tts", "openai/gpt-oss-120b", "meta-llama/llama-guard-5", "openai/gpt-oss-20b", "allam-2-7b"]));
        Assert.Equal(["gemini-3.8-flash", "gemini-flash-latest"],
            FreeModels.Filter("Gemini", FreeModels.ParseIds(JsonSerializer.Serialize(new
            {
                data = new[]
                {
                    "gemini-3.8-flash", "antigravity-1", "deep-research-pro", "gemini-3-flash-transcribe", "nano-banana-2", "genie-4", "gemini-decision-1", "gemini-omni-1",
                    "gemini-3-pro-customtools", "gemini-live-3", "gemini-robotics-er", "gemini-3-computer-use", "gemini-embedding-2", "imagen-5", "veo-4", "gemini-3-flash-tts",
                    "gemini-3-native-audio", "gemini-flash-latest", "gemma-4-31b-it", "gemini-4-argon",
                }.Select(id => new { id = "models/" + id }),
            }))));
        Assert.Equal(["google/gemma-4-31b-it:free", "liquid/lfm-3-1.7b:free", "meta/muse-ember-1.1:free", "nvidia/nemotron-3.5-lightning:free"],
            FreeModels.Filter("OpenRouter", ["scaledown/toolcall:free", "scaledown/toolcall-fast:free", "nvidia/nemotron-3.5-lightning:free", "meta/muse-ember-1.1:free", "liquid/lfm-3-1.7b:free", "google/gemma-4-31b-it:free"]));
        Assert.Equal(["qwen/qwen4-35b-a3b"],
            FreeModels.Filter("Nvidia", ["bigcode/starcoder3-15b", "fastino/gliner-2", "nvidia/cosmos-reason2", "nvidia/ising-1", "acme/decision-xl", "perplexity-ai/pplx-decider-1", "poolside/laguna-1", "qwen/qwen4-35b-a3b"]));
    }

    [Fact]
    public void Catalog_GroqAndGeminiPreferences()
    {
        Assert.Equal(["qwen/qwen3.8-27b", "openai/gpt-oss-120b", "openai/gpt-oss-20b"], Entry("Groq").Preferred);
        Assert.Equal(["gemini-flash-lite-latest", "gemini-3.5-flash-lite", "gemini-3.1-flash-lite", "gemini-3.8-flash"], Entry("Gemini").Preferred);
    }

    [Theory]
    [InlineData("whisper-large-v4")]
    [InlineData("playai-tts")]
    [InlineData("meta-llama/llama-prompt-guard-3")]
    [InlineData("gemini-3-flash-image")]
    [InlineData("imagen-5")]
    [InlineData("veo-4")]
    [InlineData("text-embedding-005")]
    [InlineData("gemini-live-speech")]
    public void Filter_DropsObviousNonChatIds(string id)
    {
        Assert.Empty(FreeModels.Filter("Groq", [id]));
    }

    [Theory]
    [InlineData("llama-3.3-70b-versatile")]
    [InlineData("openai/gpt-oss-120b")]
    [InlineData("qwen/qwen3.8-27b")]
    [InlineData("gemini-3.8-flash")]
    [InlineData("meta/llama-4-vision-90b")]   // 그림도 읽는 대화 모델은 남김
    public void Filter_KeepsChatIds_AndRemovesRepeats(string id)
    {
        Assert.Equal([id], FreeModels.Filter("Groq", [id, id]));
    }

    [Theory]
    // 저장한 모델 · 기대하는 모델 · 바뀌었는지
    [InlineData("google/gemma-3-4b-it", "google/gemma-3-4b-it", false)]          // 목록에 있으면 그대로
    [InlineData("GOOGLE/GEMMA-3-4B-IT", "google/gemma-3-4b-it", false)]          // 대소문자만 다르면 목록의 꼴로 (바뀐 것 아님)
    [InlineData("deepseek-ai/deepseek-v4-flash", "qwen/qwen4-35b-a3b", true)]    // 없으면 첫 선호
    [InlineData("", "qwen/qwen4-35b-a3b", false)]                                 // 비었고 기본이 목록에 있음
    public void Pick_Nvidia(string saved, string expected, bool changed)
    {
        var list = FreeModels.Filter("Nvidia", NvidiaLive);

        Assert.Equal((expected, changed), FreeModels.Pick(Entry("Nvidia"), saved, list));
    }

    [Fact]
    public void Pick_FallsThroughPreferences_ThenFamilies_ThenTheFirstItem()
    {
        var nv = Entry("Nvidia");
        Assert.Equal(("z-ai/glm-5.3-flash", true), FreeModels.Pick(nv, "", ["moonshotai/kimi-k3.1-pro", "z-ai/glm-5.3-flash"]));   // 목록 차례가 아니라 선호 차례
        Assert.Equal(("z-ai/glm-5.3-flash", true), FreeModels.Pick(nv, "", ["meta/llama-4-8b", "z-ai/glm-5.3-flash"]));    // 셋째 선호
        Assert.Equal(("alibaba/qwen-next", true), FreeModels.Pick(nv, "", ["meta/llama-4-8b", "alibaba/qwen-next"]));       // 계열: qwen이 llama보다 먼저
        Assert.Equal(("aaa/unknown", true), FreeModels.Pick(nv, "gone", ["aaa/unknown", "bbb/other"]));                      // 아무것도 안 맞으면 첫 항목
        Assert.Equal(("gone", false), FreeModels.Pick(nv, "gone", []));                                                      // 목록이 비면 손대지 않음
        Assert.Equal((nv.DefaultModel, false), FreeModels.Pick(nv, " ", []));
    }

    [Theory]
    [InlineData(404, "{}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"The model `x` does not exist or you do not have access to it.\",\"code\":\"model_not_found\"}}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"x is not a valid model ID\"}}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"Unknown model: x\"}}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"This model models/gemini-2.5-flash is no longer available to new users.\"}}", true)]
    [InlineData(400, "{\"error\":{\"message\":\"unknown parameter: thinking\"}}", false)]
    [InlineData(400, "{\"error\":{\"message\":\"Content Exists Risk\"}}", false)]
    [InlineData(401, "{\"error\":{\"message\":\"model not found\"}}", false)]
    [InlineData(500, "model not found", false)]
    public void IsModelMissing_ByStatusAndBody(int status, string body, bool missing)
    {
        Assert.Equal(missing, LlmRefusal.IsModelMissing(status, body));
    }

    [Theory]
    [InlineData(404, "{}")]
    [InlineData(400, "{\"error\":{\"message\":\"model `m-gone` not found\"}}")]
    public async Task Rotating_ModelNotFound_DropsTheService_NamingServiceAndModel(int status, string body)
    {
        int asked = 0;
        var gone = new LlmTranslator("http://test.invalid/a", "k", "m-gone", "NVIDIA")
        {
            NoFill = true, ResendWait = TimeSpan.Zero, ExtraBody = new System.Text.Json.Nodes.JsonObject { ["reasoning_effort"] = "none" },
            SendOverride = (_, _) => { asked++; return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) }); },
        };
        var ok = new LlmTranslator("http://test.invalid/b", "k", "m", "Groq")
        {
            NoFill = true,
            SendOverride = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = "[1] 안녕" }, finish_reason = "stop" } } })),
            }),
        };
        var notes = new List<string>();
        var r = new RotatingTranslator([new("Nvidia", "NVIDIA", gone), new("Groq", "Groq", ok)]) { Notify = notes.Add };

        Assert.Equal(["안녕"], await r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));

        Assert.Equal(1, asked);   // 모델이 없다는 답에는 다시 보내지 않음
        Assert.Equal(["Groq"], r.Alive);
        Assert.Contains(notes, n => n.Contains("NVIDIA") && n.Contains("m-gone") && n.Contains("모델이 없다냥") && n.Contains("설정에서 다시 골라 줘냥"));
        Assert.Contains("NVIDIA(모델 없음)", r.Summary());
    }

    [Fact]
    public async Task Nvidia_ListedButNotCallable_IsModelMissing_WithoutEchoingTheAccount()
    {
        // 목록에는 있지만 부르면 404가 오는 모델의 실제 답 꼴 (error 객체 없음, detail에 계정 번호)
        const string body = "{\"status\":404,\"title\":\"Not Found\",\"detail\":\"Function 'b1e2-uuid': Not found for account 'acct-SECRET-123'\"}";
        Assert.True(LlmRefusal.IsModelMissing(404, body));
        var gone = new LlmTranslator("http://test.invalid/a", "k", "google/gemma-3-12b-it", "NVIDIA")
        {
            NoFill = true, SendOverride = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(body) }),
        };
        var notes = new List<string>();
        var r = new RotatingTranslator([new("Nvidia", "NVIDIA", gone)], null) { Notify = notes.Add };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));

        Assert.Empty(r.Alive);
        var note = Assert.Single(notes);
        Assert.Equal("NVIDIA에 google/gemma-3-12b-it 모델이 없다냥 — 설정에서 다시 골라 줘냥.", note);
        Assert.DoesNotContain("acct-SECRET-123", note + ex.Message + r.Summary());
        Assert.DoesNotContain("b1e2-uuid", note + ex.Message + r.Summary());
    }

    [Fact]
    public async Task Overloaded503_DropsTheService_AndTheNextOneAnswers()
    {
        var busy = new LlmTranslator("http://test.invalid/a", "k", "moonshotai/kimi-k3.1-pro", "NVIDIA")
        {
            NoFill = true,
            SendOverride = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            { Content = new StringContent("{\"message\":\"router policy class \\\"default\\\" queue max_wait_ms limit reached\",\"type\":\"Overloaded\",\"code\":503}") }),
        };
        var r = new RotatingTranslator([new("Nvidia", "NVIDIA", busy), new("Groq", "Groq", Answering("[1] 안녕"))]);

        Assert.Equal(["안녕"], await r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal(["Groq"], r.Alive);
        Assert.Contains("잠깐 쉰 서비스: NVIDIA 1번", r.Summary());   // 과부하는 빼지 않고 쉬게 함
    }

    [Fact]
    public async Task ReasoningOnlyAnswer_IsNotUsed_TheLineGoesToTheNextService()
    {
        // 생각만 하다 끝난 답: content는 null, 생각은 reasoning_content·reasoning에 — 생각의 글을 번역으로 쓰면 안 됨
        int asked = 0;
        var thinker = new LlmTranslator("http://test.invalid/a", "k", "z-ai/glm-5.3-flash", "NVIDIA")
        {
            NoFill = true,
            SendOverride = (_, _) =>
            {
                asked++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"choices\":[{\"message\":{\"content\":null,\"reasoning_content\":\"[1] 생각 중인 글\",\"reasoning\":\"[1] 생각\"},\"finish_reason\":\"stop\"}]}"),
                });
            },
        };
        var r = new RotatingTranslator([new("Nvidia", "NVIDIA", thinker), new("Groq", "Groq", Answering("[1] 안녕"))]);

        Assert.Equal(["안녕"], await r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal(1, asked);
        Assert.Equal(["Nvidia", "Groq"], r.Alive);   // 빈 답은 서비스를 빼지 않고 줄만 넘김
    }

    [Fact]
    public async Task Check_ReasoningOnlyAnswer_SaysTheModelOnlyThought()
    {
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;
        var nv = s.FreeServices.Single(f => f.Id == "Nvidia");
        nv.Enabled = true; nv.ApiKey = "k";
        int max = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c)
        {
            max = JsonDocument.Parse(q.Content!.ReadAsStringAsync(c).Result).RootElement.GetProperty("max_tokens").GetInt32();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("{\"choices\":[{\"message\":{\"content\":null,\"reasoning_content\":\"...\"},\"finish_reason\":\"length\"}]}") });
        }

        var line = Assert.Single(await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send));

        Assert.Equal((false, "빈 답"), (line.Ok, line.Short));
        Assert.Equal("답이 비었다냥 (생각만 하고 끝남) — 다른 모델을 골라 줘냥", line.Message);
        Assert.True(max >= 512, $"max_tokens {max}");
    }

    [Theory]
    // 답 머리의 생각 블록은 떼고, 닫히지 않았거나 남는 것이 없으면 빈 답
    [InlineData("<thought>The user wants…</thought>\n[1] 안녕", "[1] 안녕")]
    [InlineData("  <think>\nhmm\n</think>[1] 안녕", "[1] 안녕")]
    [InlineData("<thought>never closed [1] 안녕", "")]
    [InlineData("<think>only thinking</think>", "")]
    [InlineData("[1] 안녕", "[1] 안녕")]
    [InlineData("[1] <thought> 라는 낱말", "[1] <thought> 라는 낱말")]   // 머리가 아니면 손대지 않음
    [InlineData("", "")]
    public void StripThinking_RemovesALeadingThoughtBlock(string content, string expected)
    {
        Assert.Equal(expected, LlmTranslator.StripThinking(content));
    }

    [Theory]
    [InlineData("<thought>Let me translate. [1] 생각 속의 글</thought>")]
    [InlineData("<thought>Let me translate. [1] 생각 속의 글")]
    public async Task ThoughtOnlyContent_IsAnEmptyAnswer_TheLineGoesToTheNextService(string content)
    {
        var r = new RotatingTranslator([new("Gemini", "Gemini", Answering(content)), new("Groq", "Groq", Answering("[1] 안녕"))]);

        Assert.Equal(["안녕"], await r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
    }

    [Fact]
    public async Task ThoughtThenAnswer_UsesOnlyTheAnswer_AlsoWhenAsking()
    {
        var llm = Answering("<thought>[1] 틀린 글</thought>[1] 안녕");

        Assert.Equal(["안녕"], await llm.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal("[1] 안녕", await llm.AskAsync("s", "u", 100, CancellationToken.None));
    }

    [Fact]
    public async Task OpenRouter_UpstreamRateLimit429_DropsTheService()
    {
        const string body = "{\"error\":{\"message\":\"Provider returned error\",\"code\":429,\"metadata\":{\"raw\":\"google/gemma-4-31b-it:free is temporarily rate-limited upstream\"}}}";
        foreach (var status in new[] { 429, 200 })   // HTTP 429로도, 200 본문의 error로도 옴
        {
            var limited = new LlmTranslator("http://test.invalid/a", "k", "google/gemma-4-31b-it:free", "OpenRouter")
            {
                NoFill = true, RateLimitWait = TimeSpan.Zero,
                SendOverride = (_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) }),
            };
            var r = new RotatingTranslator([new("OpenRouter", "OpenRouter", limited), new("Groq", "Groq", Answering("[1] 안녕"))]);

            Assert.Equal(["안녕"], await r.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
            Assert.Equal(["Groq"], r.Alive);
            Assert.Contains("잠깐 쉰 서비스: OpenRouter 1번", r.Summary());
        }
    }

    private static LlmTranslator Answering(string content) => new("http://test.invalid/ok", "k", "m", "Groq")
    {
        NoFill = true,
        SendOverride = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } })),
        }),
    };

    [Fact]
    public async Task CheckFree_ModelNotInTheKnownList_SaysSo_WithoutAsking()
    {
        var s = new AppSettings();
        foreach (var f in s.FreeServices) f.Enabled = false;
        var nv = s.FreeServices.Single(f => f.Id == "Nvidia");
        nv.Enabled = true; nv.ApiKey = "k"; nv.Model = "deepseek-ai/deepseek-v4-flash";
        int asked = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c) { asked++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") }); }
        var known = new Dictionary<string, IReadOnlyList<string>> { ["Nvidia"] = FreeModels.Filter("Nvidia", NvidiaLive) };

        var line = Assert.Single(await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send, known: known));

        Assert.Equal((false, "모델 없음", 0), (line.Ok, line.Short, asked));
        Assert.Contains("deepseek-ai/deepseek-v4-flash", line.Message);

        // 목록을 모르면 물어보고, 404면 모델이 없다고 알림
        var asking = Assert.Single(await TranslatorCheck.FreeAsync(s, CancellationToken.None, Send));
        Assert.Equal(("모델 없음", 1), (asking.Short, asked));
        Assert.Contains("모델이 없다냥", asking.Message);
    }

    [Fact]
    public async Task CheckPaid_MissingModel_IsReportedClearly()
    {
        var s = new AppSettings { PaidEngine = "Grok", GrokApiKey = "k", GrokModel = "grok-gone" };

        var line = await TranslatorCheck.PaidAsync(s, CancellationToken.None,
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"The model grok-gone does not exist\"}") }));

        Assert.Equal("모델 없음", line!.Short);
        Assert.Contains("grok-gone", line.Message);
    }

    [Fact]
    public async Task HttpModelList_SendsTheKeyWhenThereIsOne_FiltersTheAnswer_AndFailsOnAnError()
    {
        var seen = new List<string>();
        Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c)
        {
            seen.Add(q.Method + " " + q.RequestUri + " " + (q.Headers.TryGetValues("Authorization", out var v) ? v.Single() : "-"));
            return Task.FromResult(q.RequestUri!.Host.Contains("groq")
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data = NvidiaLive.Select(id => new { id }) })) });
        }
        var list = new HttpModelList { SendOverride = Send };

        var models = await list.ListAsync(new FreeLlmService { Id = "Nvidia" }, CancellationToken.None);
        Assert.Equal(FreeModels.Filter("Nvidia", NvidiaLive), models);
        await list.ListAsync(new FreeLlmService { Id = "Nvidia", ApiKey = " nv " }, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => list.ListAsync(new FreeLlmService { Id = "Groq", ApiKey = "bad" }, CancellationToken.None));

        Assert.Equal(["GET https://integrate.api.nvidia.com/v1/models -", "GET https://integrate.api.nvidia.com/v1/models Bearer nv", "GET https://api.groq.com/openai/v1/models Bearer bad"], seen);
        Assert.Contains("키를 확인해 줘냥", ex.Message);
        // 키가 꼭 필요한 목록은 키 없이는 묻지 않음
        await Assert.ThrowsAsync<InvalidOperationException>(() => list.ListAsync(new FreeLlmService { Id = "Groq" }, CancellationToken.None));
        Assert.Equal(3, seen.Count);
    }
}
