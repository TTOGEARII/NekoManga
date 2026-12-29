using System.Net;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>무료 돌려쓰기의 '잠깐 쉬었다 돌아오기' — 잠깐 막힌 서비스(분 한도·과부하·제한 시간)는 작업에서 빼지 않고 쉬게 했다가 때가 되면 다시 먼저 씀.
/// 시계와 기다림은 가짜로 끼운다 (시험은 실제로 기다리지 않음).</summary>
public class RotatingCoolDownTests
{
    private sealed class Clock
    {
        public DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public readonly List<TimeSpan> Waits = [];
        public CancellationTokenSource? CancelOnWait;
        public Task Wait(TimeSpan t, CancellationToken ct)
        {
            CancelOnWait?.Cancel();
            ct.ThrowIfCancellationRequested();
            Waits.Add(t);
            Now += t;
            return Task.CompletedTask;
        }
    }

    /// <summary>가짜 서비스: 차례대로 준비한 답(HTTP 응답)을 줌</summary>
    private sealed class Service(string name)
    {
        public int Sent;
        public readonly Queue<Func<HttpResponseMessage>> Next = new();
        public RotatingSlot Slot() => new(name, name, new LlmTranslator("http://test.invalid/" + name, "k", "m", name)
        {
            NoFill = true, ResendWait = TimeSpan.Zero, RateLimitWait = TimeSpan.Zero,
            SendOverride = (_, _) => { Sent++; return Task.FromResult(Next.Dequeue()()); },
        });
        public Service Busy(int times = 2, string body = "{}", string? retryAfter = null)
        {
            // 돌려쓰기 안에서는 429에 한 번만 다시 보냄 → 한 번 막히는 데 요청 둘
            for (int i = 0; i < times; i++) Next.Enqueue(() => Status(429, body, retryAfter));
            return this;
        }
        public Service Says(string content) { Next.Enqueue(() => Ok(content)); return this; }
    }

    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content }, finish_reason = "stop" } } })),
    };

    private static HttpResponseMessage Status(int code, string body = "{}", string? retryAfter = null)
    {
        var r = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body) };
        if (retryAfter != null) r.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return r;
    }

    private static (RotatingTranslator R, Clock Clock, List<string> Notes) Make(params Service[] services)
    {
        var clock = new Clock();
        var notes = new List<string>();
        return (new RotatingTranslator(services.Select(s => s.Slot()).ToList()) { Now = () => clock.Now, Wait = clock.Wait, Notify = notes.Add }, clock, notes);
    }

    private static Task<IReadOnlyList<string>> Ask(RotatingTranslator r, CancellationToken ct = default) => r.TranslateAsync(["こんにちは"], "ja", "ko", ct);

    [Fact]
    public async Task RateLimitedService_Rests_AndIsUsedAgainWhenItsTimeIsUp()
    {
        var a = new Service("A").Busy().Says("[1] 에이");
        var b = new Service("B").Says("[1] 비1").Says("[1] 비2");
        var (r, clock, notes) = Make(a, b);

        Assert.Equal(["비1"], await Ask(r));                 // A가 막혀 B로
        Assert.Equal(["B"], r.Alive);
        Assert.Equal(TimeSpan.FromSeconds(60), r.CoolingFor("A"));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Equal(["비2"], await Ask(r));                 // 아직 쉬는 중: A에 안 물음
        Assert.Equal(2, a.Sent);
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal(["에이"], await Ask(r));                // 때가 됨: 다시 A부터 (따로 묻는 요청 없음)

        Assert.Equal(3, a.Sent);
        Assert.Equal(["A", "B"], r.Alive);
        Assert.Empty(clock.Waits);                           // 다른 서비스가 있으면 기다리지 않음
        Assert.Contains("A가 잠깐 막혀 60초 쉬었다가 다시 쓴다냥 — 그동안 B로 번역한다냥", notes);
        Assert.Contains("A로 돌아왔다냥", notes);
        Assert.Contains("잠깐 쉰 서비스: A 1번", r.Summary());
        Assert.DoesNotContain("빠진 서비스", r.Summary());
        Assert.False(r.NeedsALook);                          // 다 옮겼으면 쉰 것은 볼 일이 아님
    }

    [Fact]
    public async Task EveryServiceOnlyRested_AndNothingWasTranslated_NeedsALook()
    {
        // 요약이 '옮긴 줄 없음'인데 잘됐다는 표시로 뜨지 않게
        var a = new Service("A").Busy(20);
        var (r, _, _) = Make(a);

        Assert.Equal([""], await Ask(r));                   // 기다려 봐도 막혀 원문으로 둔 줄

        Assert.Contains("옮긴 줄 없음", r.Summary());
        Assert.DoesNotContain("빠진 서비스", r.Summary());
        Assert.True(r.NeedsALook);
    }

    [Fact]
    public async Task ConsecutiveHits_DoubleTheRest_UpToTenMinutes_AndASuccessResetsIt()
    {
        var a = new Service("A");
        var b = new Service("B");
        var (r, clock, _) = Make(a, b);
        var rests = new List<double>();
        for (int i = 0; i < 6; i++)
        {
            a.Busy(); b.Says("[1] 비");
            await Ask(r);
            rests.Add(r.CoolingFor("A")!.Value.TotalSeconds);
            clock.Now += r.CoolingFor("A")!.Value;           // 쉬는 시간이 끝남 → 다음 요청이 A로 돌아감
        }
        Assert.Equal([60, 120, 240, 480, 600, 600], rests);

        a.Says("[1] 에이");                                   // 돌아와서 성공 → 다시 60초부터
        Assert.Equal(["에이"], await Ask(r));
        a.Busy(); b.Says("[1] 비");
        await Ask(r);
        Assert.Equal(60, r.CoolingFor("A")!.Value.TotalSeconds);
        Assert.Contains("잠깐 쉰 서비스: A 7번", r.Summary());
    }

    [Theory]
    [InlineData(503)]   // 과부하
    [InlineData(500)]
    [InlineData(202)]
    public async Task Overload_IsARest_NotADrop(int status)
    {
        var a = new Service("A"); a.Next.Enqueue(() => Status(status));
        var b = new Service("B").Says("[1] 비");
        var (r, _, _) = Make(a, b);

        Assert.Equal(["비"], await Ask(r));

        Assert.NotNull(r.CoolingFor("A"));
        Assert.DoesNotContain("빠진 서비스", r.Summary());
    }

    [Fact]
    public async Task Timeout_And_ConnectionFailure_AreRests_WithoutASecondTry()
    {
        var a = new Service("A"); a.Next.Enqueue(() => throw new TaskCanceledException("timeout"));
        var b = new Service("B"); b.Next.Enqueue(() => throw new HttpRequestException("no route")); b.Next.Enqueue(() => throw new HttpRequestException("no route"));
        var c = new Service("C").Says("[1] 씨");
        var (r, _, _) = Make(a, b, c);

        Assert.Equal(["씨"], await Ask(r));

        Assert.Equal(1, a.Sent);   // 제한 시간은 돌려쓰기 안에서 다시 안 보냄 (150초를 두 번 기다리지 않게)
        Assert.NotNull(r.CoolingFor("A"));
        Assert.NotNull(r.CoolingFor("B"));
    }

    [Theory]
    [InlineData("20", 20.0)]
    [InlineData("600", 600.0)]
    public async Task RetryAfter_SetsTheRest(string header, double seconds)
    {
        var a = new Service("A").Busy(retryAfter: header);
        var b = new Service("B").Says("[1] 비");
        var (r, _, _) = Make(a, b);

        await Ask(r);

        Assert.Equal(seconds, r.CoolingFor("A")!.Value.TotalSeconds);
    }

    [Theory]
    // 하루·한 달 한도, 결제, 10분 넘게 기다리라는 답은 이 작업에서 뺌
    [InlineData(429, "{}", "3600")]
    [InlineData(429, "{\"error\":{\"message\":\"Rate limit reached for model in organization on requests per day (RPD): Limit 1000\"}}", null)]
    [InlineData(429, "{\"error\":{\"message\":\"tokens per day (TPD) exhausted\"}}", null)]
    [InlineData(429, "{\"error\":{\"message\":\"Rate limit exceeded: free-models-per-day\",\"code\":429}}", null)]
    [InlineData(429, "{\"error\":{\"message\":\"You exceeded your daily quota\"}}", null)]
    [InlineData(402, "{}", null)]
    [InlineData(401, "{}", null)]
    [InlineData(404, "{}", null)]
    public async Task DailyQuota_Payment_Key_Model_AreDroppedForTheJob(int status, string body, string? retryAfter)
    {
        var a = new Service("A"); for (int i = 0; i < 2; i++) a.Next.Enqueue(() => Status(status, body, retryAfter));
        var b = new Service("B").Says("[1] 비").Says("[1] 비");
        var (r, clock, _) = Make(a, b);

        await Ask(r);
        clock.Now += TimeSpan.FromHours(2);
        await Ask(r);                                        // 한참 지나도 A로 안 돌아감

        Assert.Null(r.CoolingFor("A"));
        Assert.Equal(["B"], r.Alive);
        Assert.Contains("빠진 서비스: A(", r.Summary());
        Assert.DoesNotContain("잠깐 쉰 서비스", r.Summary());
    }

    [Fact]
    public async Task EveryServiceResting_WaitsForTheSoonest_ThenUsesIt()
    {
        var a = new Service("A").Busy(retryAfter: "40").Says("[1] 에이");
        var b = new Service("B").Busy();                     // 60초
        var (r, clock, _) = Make(a, b);

        Assert.Equal(["에이"], await Ask(r));

        Assert.Equal([TimeSpan.FromSeconds(40)], clock.Waits);   // 가장 먼저 풀리는 A까지만 기다림
        Assert.Equal(2, b.Sent);
    }

    [Fact]
    public async Task EveryServiceResting_WaitsAtMostNinetySeconds_ThenLeavesTheLinesUntranslated()
    {
        var a = new Service("A").Busy(retryAfter: "300");
        var (r, clock, _) = Make(a);

        Assert.Equal([""], await Ask(r));                    // 던지지 않음: 호출부가 '못 옮긴 줄'로 다룸

        Assert.Equal(90, clock.Waits.Sum(w => w.TotalSeconds));
        Assert.Equal(2, a.Sent);
        Assert.NotNull(r.CoolingFor("A"));
    }

    [Fact]
    public async Task StopDuringTheWait_Stops()
    {
        var a = new Service("A").Busy().Says("[1] 에이");
        var (r, clock, _) = Make(a);
        using var cts = new CancellationTokenSource();
        clock.CancelOnWait = cts;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(r, cts.Token));

        Assert.Equal(2, a.Sent);   // 쉬는 동안 멈추면 돌아가 묻지 않음
    }

    [Fact]
    public async Task ARefusedLine_DoesNotWaitForARestingService()
    {
        // 다른 서비스가 답했으면(줄을 거절했더라도) 쉬는 서비스를 기다리지 않음
        var a = new Service("A").Busy();
        var b = new Service("B").Says("[1] I cannot translate this.");
        var (r, clock, _) = Make(a, b);

        Assert.Equal([""], await Ask(r));
        Assert.Empty(clock.Waits);
    }

    [Fact]
    public async Task Ask_SkipsARestingService_AndRestsOneThatIsBusy()
    {
        var a = new Service("A").Busy();
        var b = new Service("B").Says("NONE").Says("NONE");
        var (r, clock, _) = Make(a, b);

        Assert.Equal("NONE", await r.AskAsync("s", "u", 100, CancellationToken.None));
        Assert.Equal("NONE", await r.AskAsync("s", "u", 100, CancellationToken.None));

        Assert.Equal(2, a.Sent);
        Assert.NotNull(r.CoolingFor("A"));
        Assert.Empty(clock.Waits);
    }

    [Fact]
    public async Task RateLimitResend_OneShortTryInsideTheRotation_TwoForAPaidTranslator()
    {
        int sent = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage q, CancellationToken c) { sent++; return Task.FromResult(Status(429)); }
        var rotating = new LlmTranslator("http://test.invalid/a", "k", "m", "A") { NoFill = true, RateLimitWait = TimeSpan.Zero, SendOverride = Send };
        var paid = new LlmTranslator("http://test.invalid/a", "k", "m", "A") { RateLimitWait = TimeSpan.Zero, SendOverride = Send };

        await Assert.ThrowsAsync<InvalidOperationException>(() => rotating.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal(2, sent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => paid.TranslateAsync(["こんにちは"], "ja", "ko", CancellationToken.None));
        Assert.Equal(2 + 3, sent);
        Assert.Equal(TimeSpan.FromSeconds(5), LlmTranslator.RotationResendCap);
    }
}
