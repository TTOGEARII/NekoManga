using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>쪽 그림도 같이 보내는 설정 — 고른 모델이 그림을 못 읽으면 그 작업은 글만 보내고 알림.
/// 전에는 그 쪽이 통째로 실패했고, 404로 오는 답은 '모델이 없다'로 읽혀 무료 서비스가 작업에서 빠졌음</summary>
public class PageImageRefusedTests
{
    private const string NoVision = "{\"error\":{\"message\":\"No endpoints found that support image input\",\"code\":404}}";
    private readonly List<JsonNode> _bodies = [];
    private readonly List<string> _notes = [];

    private static HttpResponseMessage Answer(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } })),
    };

    private static HttpResponseMessage Error(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body) };

    /// <summary>그림이 든 요청에는 오류를, 글만 든 요청에는 번역을 돌려주는 번역기</summary>
    private LlmTranslator Llm(int status, string body, bool thinkingOff = false, JsonObject? extra = null, Func<JsonNode, HttpResponseMessage?>? before = null, bool noFill = true, string model = "model-x") =>
        new("http://test.invalid/v1/chat/completions", "key", model, "DeepSeek", thinkingOff)
        {
            NoFill = noFill, ResendWait = TimeSpan.Zero, RateLimitWait = TimeSpan.Zero, ExtraBody = extra, Notify = _notes.Add,
            SendOverride = async (req, ct) =>
            {
                var sent = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
                _bodies.Add(sent);
                return before?.Invoke(sent) ?? (HasImage(sent) ? Error(status, body) : Answer("[1] 안녕"));
            },
        };

    private static bool HasImage(JsonNode body) => body["messages"]![1]!["content"] is JsonArray;
    private static string System(JsonNode body) => body["messages"]![0]!["content"]!.GetValue<string>();
    private static readonly TranslateOptions WithImage = TranslateOptions.None with { PageImage = [1, 2, 3] };

    private static Task<IReadOnlyList<string>> Ask(ITranslator t) => t.TranslateAsync(["やあ"], "ja", "ko", WithImage, CancellationToken.None);

    [Theory]
    [InlineData(400, "{\"error\":{\"message\":\"invalid request\"}}")]                                   // 까닭을 안 적는 서비스
    [InlineData(400, "{\"error\":{\"message\":\"image_url is only supported by certain models\"}}")]
    [InlineData(400, "{\"error\":{\"message\":\"Model not found: this model does not support image input\"}}")]
    [InlineData(404, NoVision)]
    [InlineData(413, "")]
    [InlineData(415, "unsupported image")]
    [InlineData(422, "messages[1].content: vision is not supported")]
    public async Task AModelThatCannotReadPictures_GetsTheTextOnly_AndTheUserIsToldOnce(int status, string body)
    {
        var llm = Llm(status, body);

        Assert.Equal(["안녕"], await Ask(llm));
        Assert.Equal(["안녕"], await Ask(llm));

        // 처음 한 번만 그림을 보냄. 글만 보낸 요청의 지시문에는 그림 얘기가 없음
        Assert.Equal([true, false, false], _bodies.Select(HasImage));
        Assert.Contains("attached", System(_bodies[0]));
        Assert.DoesNotContain("attached", System(_bodies[1]));
        Assert.Contains("그림", Assert.Single(_notes));
        Assert.Contains("DeepSeek", llm.Summary());
        Assert.True(llm.NeedsALook);
    }

    [Fact]
    public async Task ThePictureIsReadable_NothingIsSaid()
    {
        var llm = Llm(0, "", before: _ => Answer("[1] 안녕"));

        Assert.Equal(["안녕"], await Ask(llm));

        Assert.True(HasImage(Assert.Single(_bodies)));
        Assert.Empty(_notes);
        Assert.Null(llm.Summary());
        Assert.False(llm.NeedsALook);
    }

    [Theory]
    [InlineData(400, "{\"error\":{\"message\":\"image was flagged by our safety system\"}}")]   // 내용 거절은 그림을 빼고 다시 보내지 않음 (있는 거절 길로)
    [InlineData(404, "{\"error\":{\"message\":\"The model `model-x` does not exist\"}}")]
    [InlineData(401, "{\"error\":{\"message\":\"invalid api key\"}}")]
    [InlineData(500, "image backend down")]
    public async Task OtherTroubles_StayAsTheyWere(int status, string body)
    {
        await Assert.ThrowsAnyAsync<Exception>(() => Ask(Llm(status, body)));

        Assert.DoesNotContain(_bodies, b => !HasImage(b));
        Assert.Empty(_notes);
    }

    [Fact]
    public async Task AnAnswerThatNamesThePicture_DropsThePictureAtOnce_AndNothingElse()
    {
        var llm = Llm(400, "{\"error\":{\"message\":\"image_url is only supported by certain models\"}}", thinkingOff: true, extra: new JsonObject { ["reasoning_effort"] = "none" });

        Assert.Equal(["안녕"], await Ask(llm));

        Assert.Equal(["그림 추론 값", "추론 값"], _bodies.Select(Parts));
    }

    [Fact]
    public async Task AModelThatIsNotThere_IsAskedOnlyOnce()
    {
        var llm = Llm(0, "", thinkingOff: true, extra: new JsonObject { ["reasoning_effort"] = "none" }, before: _ => Error(400, "{\"error\":{\"message\":\"The model `model-x` does not exist\"}}"));

        await Assert.ThrowsAnyAsync<Exception>(() => Ask(llm));

        Assert.Single(_bodies);
    }

    [Fact]
    public async Task ParametersAndThePictureBothUnknown_StillGetsTheTranslation()
    {
        // 추론 끄기·서비스별 값·그림을 다 모르는 모델: 하나씩 가려 보고 셋을 다 뺄 때까지 물음 (도중에 그만두면 빈 답이 Google로 메워짐)
        HttpResponseMessage? Picky(JsonNode b) =>
            b["thinking"] != null || b["reasoning_effort"] != null || HasImage(b) ? Error(400, "{\"error\":{\"message\":\"unknown field\"}}") : null;
        var llm = Llm(400, "", thinkingOff: true, extra: new JsonObject { ["reasoning_effort"] = "none" }, before: Picky);

        Assert.Equal(["안녕"], await Ask(llm));

        // 그림을 둔 채 값을 하나씩 빼고, 그림만 빼고, 다시 값을 하나씩 뺌
        Assert.Equal(["그림 추론 값", "그림 값", "그림", "추론 값", "값", ""], _bodies.Select(Parts));
        Assert.Contains("그림", Assert.Single(_notes));

        // 다음 쪽은 알게 된 대로 바로 보냄 (추론 끄기는 전처럼 쪽마다 물음)
        _bodies.Clear();
        await Ask(llm);
        Assert.Equal(["추론", ""], _bodies.Select(Parts));
    }

    /// <summary>요청에 딸려 간 것들</summary>
    private static string Parts(JsonNode b) => string.Join(" ", new[] { HasImage(b) ? "그림" : "", b["thinking"] != null ? "추론" : "", b["reasoning_effort"] != null ? "값" : "" }.Where(s => s.Length > 0));

    [Fact]
    public async Task OnlyThePictureIsTheTrouble_TheReasoningSwitchStaysOnForTheWholeJob()
    {
        // 까닭에 그림 얘기가 없는 400: 값을 먼저 빼 보지만, 그림 탓으로 드러나면 값은 되살림 (추론이 켜진 채 남으면 작업 내내 느리고 토큰이 듦)
        var llm = Llm(400, "{\"error\":{\"message\":\"messages[1].content must be a string\"}}", extra: new JsonObject { ["reasoning_effort"] = "none" });

        Assert.Equal(["안녕"], await Ask(llm));
        Assert.Equal(["안녕"], await Ask(llm));

        Assert.Equal(["그림 값", "그림", "값", "값"], _bodies.Select(Parts));
        Assert.Contains("그림", Assert.Single(_notes));
    }

    [Fact]
    public async Task OnlyTheReasoningSwitchIsTheTrouble_ThePictureStays()
    {
        var llm = Llm(0, "", extra: new JsonObject { ["reasoning_effort"] = "none" },
            before: b => b["reasoning_effort"] != null ? Error(400, "{\"error\":{\"message\":\"unknown field\"}}") : Answer("[1] 안녕"));

        Assert.Equal(["안녕"], await Ask(llm));
        Assert.Equal(["안녕"], await Ask(llm));

        Assert.Equal(["그림 값", "그림", "그림"], _bodies.Select(Parts));
        Assert.Empty(_notes);
        Assert.False(llm.NeedsALook);
    }

    [Theory]
    [InlineData("llama3.2-vision:11b", 404, "{\"error\":\"model \\\"llama3.2-vision:11b\\\" not found, try pulling it first\"}")]       // 안 받은 Ollama 모델
    [InlineData("llama3.2-vision:11b", 404, "{\"error\":\"model 'llama3.2-vision' not found\"}")]                                       // 꼬리 없이 부르는 답
    [InlineData("meta/llama-3.2-11b-vision-instruct:free", 404, "{\"error\":{\"message\":\"No endpoints found for meta/llama-3.2-11b-vision-instruct.\"}}")]
    [InlineData("grok-2-vision-1212", 422, "The model grok-2-vision-1212 has been decommissioned")]
    public async Task AModelNameWithVisionInIt_IsNotAPictureTrouble(string model, int status, string body)
    {
        // 전에는 이름 속의 vision을 그림 얘기로 읽어 '글만 보낸다'고 알리고, 그 뒤에 '모델이 없다'로 실패했음
        var llm = Llm(status, body, before: _ => Error(status, body), model: model);

        await Assert.ThrowsAnyAsync<Exception>(() => Ask(llm));

        Assert.True(HasImage(Assert.Single(_bodies)));
        Assert.Empty(_notes);
        Assert.Null(llm.Summary());
    }

    [Fact]
    public async Task LeavingThePictureOutDidNotHelp_NothingIsClaimed()
    {
        // 키가 틀려도 400을 주는 서비스: 글만 보내 봐도 안 되면 그림 탓이 아님
        const string body = "{\"error\":{\"message\":\"API key not valid. Please pass a valid API key.\"}}";
        var llm = Llm(400, body, before: _ => Error(400, body));

        await Assert.ThrowsAnyAsync<Exception>(() => Ask(llm));

        Assert.Equal([true, false], _bodies.Select(HasImage));
        Assert.Empty(_notes);
        Assert.Null(llm.Summary());
        Assert.False(llm.NeedsALook);
    }

    [Fact]
    public async Task Rotation_KeepsTheServiceThatOnlyCannotReadPictures_AndNamesItInTheReport()
    {
        // OpenRouter의 404는 '모델 없음'과 같은 번호 — 서비스를 빼면 안 됨
        var slot = Llm(404, NoVision);
        slot.Notify = null;   // 알릴 곳은 돌려쓰기가 넘겨줌
        var rotating = new RotatingTranslator([new("OpenRouter", "OpenRouter", slot)]) { Notify = _notes.Add };

        Assert.Equal(["안녕"], await Ask(rotating));
        Assert.Equal(["안녕"], await Ask(rotating));

        Assert.Equal(["OpenRouter"], rotating.Alive);
        Assert.Contains("그림을 못 읽어 글만 보낸 서비스: OpenRouter", rotating.Summary());
        Assert.True(rotating.NeedsALook);
        Assert.Single(_notes);
    }

    [Fact]
    public async Task WrappedByChatGpt_TheInnersNoticeAndReportStillComeThrough()
    {
        var inner = Llm(400, "no image");
        inner.Notify = null;
        var t = Assert.IsType<ChatGptTranslator>(ChatGptTranslator.For(new AppSettings { TranslateDialogueChatGpt = true }, inner,
            (_, _) => Task.FromException<IDialogueCodex>(new CodexException("로그인 없음"))));
        t.Notify = _notes.Add;

        await Ask(t);

        Assert.Contains("그림", Assert.Single(_notes));
        Assert.Contains("DeepSeek", t.Summary());
    }
}
