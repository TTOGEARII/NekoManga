using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>무료 돌려쓰기(<see cref="RotatingTranslator"/>) — 막힌 서비스 건너뛰기, 거절된 줄만 다음 서비스로, 다 막힘, 로컬로 메우기, 요약, 멈춤.
/// 보내는 자리(<see cref="LlmTranslator.SendOverride"/>)만 가짜로 바꿔 본다 (네트워크·진짜 Ollama는 안 씀).</summary>
public class RotatingTranslatorTests
{
    /// <summary>가짜 서비스 하나: 받은 요청의 글을 적어 두고 차례대로 준비한 답을 줌</summary>
    private sealed class Service(string name)
    {
        public readonly List<string> Asked = [];
        public readonly Queue<Func<HttpResponseMessage>> Next = new();
        public Func<CancellationToken, Task>? BeforeAnswer;
        public string Name => name;

        public LlmTranslator Llm(bool local = false) =>
            new("http://test.invalid/" + name, local ? "" : "key", "model-x", name, local: local)
            { SendOverride = Send, ResendWait = TimeSpan.Zero, RateLimitWait = TimeSpan.Zero, NoFill = true };

        public RotatingSlot Slot() => new(name, name, Llm());

        private async Task<HttpResponseMessage> Send(HttpRequestMessage req, CancellationToken ct)
        {
            var body = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            Asked.Add(body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            if (BeforeAnswer != null) await BeforeAnswer(ct);
            return Next.Dequeue()();
        }
    }

    /// <summary>지시문을 못 받는 가짜 번역기 (Google 자리)</summary>
    private sealed class Plain(Func<IReadOnlyList<string>, IReadOnlyList<string>> answer) : PlainTranslator
    {
        public readonly List<IReadOnlyList<string>> Asked = [];
        public override Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        {
            Asked.Add(texts);
            return Task.FromResult(answer(texts));
        }
    }

    private static HttpResponseMessage Answer(string content, string finish = "stop") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = finish } } })),
    };

    private static HttpResponseMessage Status(int code, string body = "{}") => new((HttpStatusCode)code) { Content = new StringContent(body) };

    private static Task<IReadOnlyList<string>> Ask(RotatingTranslator r, params string[] lines) =>
        r.TranslateAsync(lines, "ja", "ko", TranslateOptions.None, CancellationToken.None);

    [Fact]
    public async Task FirstServiceAnswers_TheSecondIsNotAsked()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Answer("[1] 안녕\n[2] 잘 가"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["안녕", "", "잘 가"], await Ask(r, "こんにちは", " ", "さよなら"));
        Assert.Empty(b.Asked);
    }

    [Fact]
    public async Task RateLimited_MovesOn_AndSkipsThatServiceAfterwards()
    {
        var a = new Service("A"); var b = new Service("B");
        for (int i = 0; i < 2; i++) a.Next.Enqueue(() => Status(429));   // 한 번 다시 보낸 뒤에도 429 → 잠깐 쉼
        b.Next.Enqueue(() => Answer("[1] 안녕"));
        b.Next.Enqueue(() => Answer("[1] 잘 가"));
        var notes = new List<string>();
        var r = new RotatingTranslator([a.Slot(), b.Slot()]) { Notify = notes.Add };

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        Assert.Equal(["잘 가"], await Ask(r, "さよなら"));

        Assert.Equal(2, a.Asked.Count);   // 두 번째 쪽에서는 (쉬는 중이라) A에 묻지 않음
        Assert.Equal(["B"], r.Alive);
        Assert.Contains(notes, n => n.Contains("A") && n.Contains("잠깐 막혀") && n.Contains("B로 번역한다냥"));
    }

    [Theory]
    [InlineData(402)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(202)]   // NVIDIA의 '대기 중'
    [InlineData(404)]
    public async Task ServiceFailure_DropsTheService(int status)
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Status(status));
        b.Next.Enqueue(() => Answer("[1] 안녕"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        Assert.Equal(["B"], r.Alive);
    }

    [Fact]
    public async Task OkBodyWithAnErrorObject_IsAFailureOfThatService()
    {
        // OpenRouter는 HTTP 200 본문에 error를 담아 보내기도 함
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Status(200, "{\"error\":{\"code\":429,\"message\":\"Rate limit exceeded: free-models-per-day\"}}"));
        b.Next.Enqueue(() => Answer("[1] 안녕"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        Assert.Equal(["B"], r.Alive);
    }

    [Fact]
    public async Task ConnectionFailure_AndTimeout_DropTheService()
    {
        var a = new Service("A"); var b = new Service("B"); var c = new Service("C");
        a.Next.Enqueue(() => throw new HttpRequestException("no route"));
        a.Next.Enqueue(() => throw new HttpRequestException("no route"));
        b.Next.Enqueue(() => throw new TaskCanceledException("timeout"));   // HttpClient 제한 시간 (사용자 멈춤 아님)
        b.Next.Enqueue(() => throw new TaskCanceledException("timeout"));
        c.Next.Enqueue(() => Answer("[1] 안녕"));
        var r = new RotatingTranslator([a.Slot(), b.Slot(), c.Slot()]);

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        Assert.Equal(["C"], r.Alive);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task AuthFailure_DropsTheService_AndSaysToCheckTheKey(int status)
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Status(status, "{\"error\":{\"message\":\"Invalid API key\"}}"));
        b.Next.Enqueue(() => Answer("[1] 안녕"));
        var notes = new List<string>();
        var r = new RotatingTranslator([a.Slot(), b.Slot()]) { Notify = notes.Add };

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));

        Assert.Equal(["B"], r.Alive);
        Assert.Contains(notes, n => n.Contains("A") && n.Contains("키를 확인해 줘냥"));
    }

    [Fact]
    public async Task RefusedLines_GoToTheNextService_TheRestKeepTheFirstAnswer()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Answer("[1] 안녕\n[2] I'm sorry, but I can't help with that.\n[3] 잘 가"));
        b.Next.Enqueue(() => Answer("[1] 좀 더…"));
        a.Next.Enqueue(() => Answer("[1] 또 봐"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["안녕", "좀 더…", "잘 가"], await Ask(r, "こんにちは", "もっと…", "さよなら"));
        // B에는 거절된 줄만 감
        Assert.Equal(["[1] もっと…"], b.Asked);
        // A는 살아 있어 다음 쪽도 먼저 받음
        Assert.Equal(["또 봐"], await Ask(r, "またね"));
        Assert.Equal(["A", "B"], r.Alive);
    }

    [Fact]
    public async Task PartialAnswer_KeepsLineNumbersStraight()
    {
        // 가운데 줄만 답한 서비스: 못 받은 첫·셋째 줄이 다음 서비스로 가고 제자리에 돌아옴
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Answer("[2] 둘"));
        b.Next.Enqueue(() => Answer("[1] 하나\n[2] 셋"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["하나", "", "둘", "셋"], await Ask(r, "いち", "", "に", "さん"));
        Assert.Equal(["[1] いち\n[2] さん"], b.Asked);
    }

    [Fact]
    public async Task ContentBlockedRequest_KeepsTheService_AndHandsEveryLineOver()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Status(400, "{\"error\":{\"message\":\"Content Exists Risk\"}}"));
        b.Next.Enqueue(() => Answer("[1] 좀 더…"));
        a.Next.Enqueue(() => Answer("[1] 안녕"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["좀 더…"], await Ask(r, "もっと…"));
        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        Assert.Equal(["A", "B"], r.Alive);
    }

    [Fact]
    public async Task ContentFilterFinish_HandsTheEmptyLinesOver()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Answer("", "content_filter"));
        b.Next.Enqueue(() => Answer("[1] 좀 더…"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        Assert.Equal(["좀 더…"], await Ask(r, "もっと…"));
        Assert.Equal(["A", "B"], r.Alive);
    }

    [Fact]
    public async Task EveryServiceRefuses_LeavesTheLineEmpty_WithoutThrowing()
    {
        // 살아 있는 서비스가 거절만 한 줄은 빈 채로 돌려줌 (호출부가 '못 옮긴 줄'로 표시)
        var a = new Service("A");
        a.Next.Enqueue(() => Answer("[1] 안녕\n[2] I cannot translate this."));
        var r = new RotatingTranslator([a.Slot()]);

        Assert.Equal(["안녕", ""], await Ask(r, "こんにちは", "もっと…"));
    }

    [Fact]
    public async Task AllServicesDown_Throws_AndLaterPagesFailWithoutAsking()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Status(402));
        b.Next.Enqueue(() => Status(401));   // 둘 다 이 작업에서 빠지는 까닭 (잠깐 막힌 것은 쉬었다 돌아옴 — RotatingCoolDownTests)
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(r, "こんにちは"));
        Assert.Contains("무료 번역 서비스가 전부 막혔다냥", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(r, "さよなら"));

        Assert.Equal((1, 1), (a.Asked.Count, b.Asked.Count));
        Assert.Empty(r.Alive);
    }

    [Fact]
    public async Task PlainService_TakesItsTurn_AndIsDroppedWhenItFails()
    {
        var a = new Service("A");
        a.Next.Enqueue(() => Answer("[1] 안녕\n[2] I cannot translate this."));
        a.Next.Enqueue(() => Answer("[1] I cannot translate this."));
        int calls = 0;
        var google = new Plain(t => ++calls == 1 ? [.. t.Select(_ => "구글")] : throw new InvalidOperationException("HTTP 429"));
        var r = new RotatingTranslator([a.Slot(), new RotatingSlot("Google", "Google", google)]);

        Assert.Equal(["안녕", "구글"], await Ask(r, "こんにちは", "もっと…"));
        Assert.Equal(["もっと…"], google.Asked[0]);

        Assert.Equal([""], await Ask(r, "もっと…"));   // Google이 막힘: A는 살아 있어 던지지 않음
        Assert.Equal(["A"], r.Alive);
    }


    [Fact]
    public async Task PlainService_ConnectionFailure_RestsInsteadOfBeingDropped()
    {
        // Google 번역은 연결 실패를 화면 글로 감싸 던짐 — 잠깐 끊긴 것이라 작업 내내 빼지 않고 쉬었다가 다시 씀
        var a = new Service("A");
        a.Next.Enqueue(() => Answer("[1] I cannot translate this."));
        var google = new Plain(_ => throw new InvalidOperationException("Google 번역에 연결하지 못했다냥", new HttpRequestException("connection reset")));
        var now = DateTime.UtcNow;
        var r = new RotatingTranslator([a.Slot(), new RotatingSlot("Google", "Google", google)]) { Now = () => now, Wait = (_, _) => Task.CompletedTask };

        Assert.Equal([""], await Ask(r, "もっと…"));
        Assert.Equal(["A"], r.Alive);   // 쉬는 동안은 안 씀
        now += RotatingTranslator.MaxRest + TimeSpan.FromSeconds(1);
        Assert.Equal(["A", "Google"], r.Alive);   // 쉰 뒤에는 다시 씀 (빠진 서비스는 안 돌아옴)
    }


    [Fact]
    public async Task Service_AnswersWithNoChoicesOrNotJson_IsNotDroppedForTheJob()
    {
        // 빈 choices(내용을 막은 서비스가 그렇게 답함)는 거절처럼 다음 서비스로 넘기고, JSON이 아닌 200은 잠깐 막힌 것으로 쉼 — 둘 다 그 서비스를 작업에서 빼지 않음
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"choices\":[]}") });
        b.Next.Enqueue(() => Answer("[1] 안녕"));
        var now = DateTime.UtcNow;
        var r = new RotatingTranslator([a.Slot(), b.Slot()]) { Now = () => now, Wait = (_, _) => Task.CompletedTask };

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        Assert.Equal(["A", "B"], r.Alive);

        a.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>blocked</html>") });
        b.Next.Enqueue(() => Answer("[1] 잘 가"));
        Assert.Equal(["잘 가"], await Ask(r, "さようなら"));
        now += RotatingTranslator.MaxRest + TimeSpan.FromSeconds(1);
        Assert.Equal(["A", "B"], r.Alive);   // 쉬었다가 다시 씀
    }

    [Fact]
    public async Task Service_ContentAsAnArrayOfParts_IsReadAsText()
    {
        var a = new Service("A");
        a.Next.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"choices\":[{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"[1] 안\"},{\"type\":\"text\",\"text\":\"녕\"}]},\"finish_reason\":\"stop\"}]}"),
        });
        var r = new RotatingTranslator([a.Slot()]);

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
    }

    [Fact]
    public async Task LocalFill_TranslatesWhatTheServicesLeft()
    {
        var a = new Service("A"); var local = new Service("Ollama");
        a.Next.Enqueue(() => Answer("[1] 안녕\n[2] I cannot translate this."));
        local.Next.Enqueue(() => Answer("[1] 좀 더…"));
        var r = new RotatingTranslator([a.Slot()], local.Llm(local: true));

        Assert.Equal(["안녕", "좀 더…"], await Ask(r, "こんにちは", "もっと…"));
        Assert.Equal(["[1] もっと…"], local.Asked);
    }

    [Fact]
    public async Task LocalFill_AlsoCoversAllServicesDown_AndStopsWhenOllamaIsOff()
    {
        var a = new Service("A"); var local = new Service("Ollama");
        a.Next.Enqueue(() => Status(402));
        local.Next.Enqueue(() => Answer("[1] 안녕"));
        local.Next.Enqueue(() => throw new HttpRequestException("refused"));
        local.Next.Enqueue(() => throw new HttpRequestException("refused"));
        var r = new RotatingTranslator([a.Slot()], local.Llm(local: true));

        Assert.Equal(["안녕"], await Ask(r, "こんにちは"));
        // Ollama도 꺼지면 전부 막힌 것
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(r, "さよなら"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(r, "またね"));
        Assert.Equal(3, local.Asked.Count);
    }

    [Fact]
    public async Task UserStop_IsNotTreatedAsAFailure_TheNextServiceIsNotAsked()
    {
        var a = new Service("A"); var b = new Service("B");
        using var cts = new CancellationTokenSource();
        a.BeforeAnswer = ct => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        a.Next.Enqueue(() => Answer("[1] 안녕"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.TranslateAsync(["こんにちは"], "ja", "ko", TranslateOptions.None, cts.Token));

        Assert.Empty(b.Asked);
        Assert.Equal(["A", "B"], r.Alive);   // 멈춤으로 서비스를 빼지 않음
    }

    [Fact]
    public async Task Summary_CountsLinesPerService_AndNamesTheDropped()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Answer("[1] 안녕\n[2] 잘 가"));
        a.Next.Enqueue(() => Status(402));
        b.Next.Enqueue(() => Answer("[1] 또 봐"));
        var r = new RotatingTranslator([a.Slot(), b.Slot()]);
        Assert.Null(r.Summary());   // 아직 한 줄도 안 옮김

        await Ask(r, "こんにちは", "さよなら");
        await Ask(r, "またね");

        var summary = r.Summary()!;
        Assert.Contains("A 2줄", summary);
        Assert.Contains("B 1줄", summary);
        Assert.Contains("A(한도·서버)", summary);
    }

    [Fact]
    public async Task SameRequestText_WhicheverServiceAnswers()
    {
        // 서비스가 바뀌어도 지시문·용어집은 같은 글
        var a = new Service("A"); var b = new Service("B");
        var systems = new List<string>();
        Task<HttpResponseMessage> Capture(HttpRequestMessage req, CancellationToken ct, Func<HttpResponseMessage> next)
        {
            systems.Add(JsonDocument.Parse(req.Content!.ReadAsStringAsync(ct).Result).RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!);
            return Task.FromResult(next());
        }
        var la = new LlmTranslator("http://test.invalid/a", "k", "m", "A") { SendOverride = (q, c) => Capture(q, c, () => Status(503)), NoFill = true, ResendWait = TimeSpan.Zero };
        var lb = new LlmTranslator("http://test.invalid/b", "k", "m", "B") { SendOverride = (q, c) => Capture(q, c, () => Answer("[1] 미쿠")), NoFill = true, ResendWait = TimeSpan.Zero };
        var r = new RotatingTranslator([new("A", "A", la), new("B", "B", lb)]);
        var opts = new TranslateOptions(Glossary.Parse("ミク=미쿠"), [("前", "앞")], false);

        await r.TranslateAsync(["ミク"], "ja", "ko", opts, CancellationToken.None);

        Assert.Equal(2, systems.Count);
        Assert.Equal(systems[0], systems[1]);
        Assert.Contains("ミク => 미쿠", systems[0]);
    }

    [Fact]
    public async Task Ask_UsesTheFirstLivingLlm_AndMovesOnWhenItFails()
    {
        var a = new Service("A"); var b = new Service("B");
        a.Next.Enqueue(() => Status(402));
        b.Next.Enqueue(() => Answer("NONE"));
        var google = new Plain(t => t);
        var r = new RotatingTranslator([new RotatingSlot("Google", "Google", google), a.Slot(), b.Slot()]);

        Assert.Equal("NONE", await r.AskAsync("s", "u", 2048, CancellationToken.None));
        Assert.Equal(["Google", "B"], r.Alive);
    }

    [Fact]
    public async Task Ask_NoLivingLlm_Throws()
    {
        var a = new Service("A");
        a.Next.Enqueue(() => Status(402));
        var r = new RotatingTranslator([a.Slot()]);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => r.AskAsync("s", "u", 2048, CancellationToken.None));
        Assert.Contains("무료 번역 서비스가 전부 막혔다냥", ex.Message);
    }

    [Fact]
    public void Factory_BuildsSlotsFromTheUsableServices_WithTheLocalFillWhenChosen()
    {
        var s = new AppSettings { FreeFallbackLocal = true };
        var groq = s.FreeServices.Single(f => f.Id == "Groq");
        groq.Enabled = true; groq.ApiKey = "gsk";

        var r = Assert.IsType<RotatingTranslator>(TranslatorFactory.Create(s));

        Assert.Equal(["Groq", "Google"], r.Alive);
        Assert.True(r.HasLocalFill);
        Assert.True(TranslatorFactory.IsLlm(r));
        Assert.False(TranslatorFactory.IsLlm(new GoogleTranslator()));

        s.FreeFallbackLocal = false;
        Assert.False(((RotatingTranslator)TranslatorFactory.Create(s)).HasLocalFill);
    }
}
