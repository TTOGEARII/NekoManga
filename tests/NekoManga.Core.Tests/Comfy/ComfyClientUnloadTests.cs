using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NekoManga.Core.Comfy;

namespace NekoManga.Core.Tests;

/// <summary>ComfyClient.UnloadModelsAsync — 서버를 켜 둔 채 작업이 끝나면 엔진이 올려 둔 모델을 내리게 한다(POST /free).
/// 줄이 비어 있을 때만 보내는지(남이 쓰는 중이면 그쪽 모델을 내리게 된다), 실패해도 조용한지를 가짜 응답기로 본다 — 서버도 네트워크도 없다.</summary>
public class ComfyClientUnloadTests
{
    private const string Url = "http://127.0.0.1:1";

    /// <summary>요청을 적어 두는 가짜 ComfyUI — GET /queue는 처음 <see cref="BusyFor"/>번은 '찼다'고, 그 뒤로는 '비었다'고 답한다.</summary>
    private sealed class FakeComfy : HttpMessageHandler
    {
        private readonly List<(string Method, string Path, string Body)> _calls = [];
        private int _queueAsked;

        /// <summary>GET /queue의 처음 이만큼은 줄이 차 있다.</summary>
        public int BusyFor { get; init; }

        /// <summary>차 있을 때의 모양 — true면 도는 것은 없고 기다리는 것만 있다.</summary>
        public bool PendingOnly { get; init; }

        /// <summary>GET /queue의 답을 이 글로 바꾼다(읽을 수 없는 답).</summary>
        public string? QueueReply { get; init; }

        /// <summary>서버가 꺼져 있다 — 모든 요청이 연결 오류.</summary>
        public bool Down { get; init; }

        /// <summary>GET /queue의 처음 이만큼은 답하지 않는다(요청이 취소될 때까지) — 모델을 올리느라 바쁜 엔진.</summary>
        public int HangQueue { get; init; }

        /// <summary>POST /free의 답 — /free를 모르는 옛 ComfyUI는 404·405.</summary>
        public HttpStatusCode FreeStatus { get; init; } = HttpStatusCode.OK;

        /// <summary>줄이 차 있다 — 시험이 도중에 바꾼다.</summary>
        public volatile bool Busy;

        private long _freedAt, _firstAt;
        private readonly List<long> _queueAt = [];
        /// <summary>GET /queue를 받은 때들(Stopwatch.GetTimestamp).</summary>
        public IReadOnlyList<long> QueueAt { get { lock (_queueAt) return _queueAt.ToList(); } }
        /// <summary>첫 요청을 받은 때(Stopwatch.GetTimestamp) — 아직이면 0.</summary>
        public long FirstCallAt => Interlocked.Read(ref _firstAt);
        /// <summary>GET /queue를 받았을 때 답하기 전에 부른다(몇 번째 물음인지) — 묻고 보내는 사이에 끼어드는 일을 흉내 낸다.</summary>
        public Action<int>? OnQueue { get; set; }
        /// <summary>마지막 POST /free가 온 때(Stopwatch.GetTimestamp).</summary>
        public long FreedAt => Interlocked.Read(ref _freedAt);

        public IReadOnlyList<(string Method, string Path, string Body)> Calls { get { lock (_calls) return _calls.ToList(); } }
        public int QueueAsked => Volatile.Read(ref _queueAsked);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            Interlocked.CompareExchange(ref _firstAt, Stopwatch.GetTimestamp(), 0);
            // 온 때를 먼저 적는다 — 요청 목록에서 /free를 본 시험이 곧바로 그때를 읽는다
            if (request.Method == HttpMethod.Post && path == "/free") Interlocked.Exchange(ref _freedAt, Stopwatch.GetTimestamp());
            lock (_calls) _calls.Add((request.Method.Method, path, body));
            if (Down) throw new HttpRequestException("연결할 수 없음");
            if (request.Method == HttpMethod.Post && path == "/free") return new HttpResponseMessage(FreeStatus);
            string json = "{}";
            if (request.Method == HttpMethod.Get && path == "/queue")
            {
                lock (_queueAt) _queueAt.Add(Stopwatch.GetTimestamp());
                int asked = Interlocked.Increment(ref _queueAsked);
                OnQueue?.Invoke(asked);
                if (asked <= HangQueue) await Task.Delay(Timeout.Infinite, cancellationToken);
                bool busy = asked <= BusyFor || Busy;
                // 항목의 짜임은 ComfyUI의 (번호, prompt_id, 프롬프트, …)
                json = QueueReply ?? new JsonObject
                {
                    ["queue_running"] = busy && !PendingOnly ? new JsonArray(new JsonArray(7, "남의 것", new JsonObject())) : new JsonArray(),
                    ["queue_pending"] = busy && PendingOnly ? new JsonArray(new JsonArray(8, "남의 것", new JsonObject())) : new JsonArray(),
                }.ToJsonString();
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static ComfyClient Client(FakeComfy fake, int patienceMs = 5000, int graceMs = 0) =>
        new(Url, fake) { UnloadPollMs = 1, UnloadPatience = TimeSpan.FromMilliseconds(patienceMs), UnloadGrace = TimeSpan.FromMilliseconds(graceMs) };

    /// <summary>끝나지 않으면 30초 뒤 실패로 끝낸다 — 시험이 영영 매달리지 않게.</summary>
    private static async Task<bool> Settled(Task<bool> work)
    {
        var first = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.True(ReferenceEquals(first, work), "요청이 끝나지 않는다");
        return await work;
    }

    private static (string Method, string Path, string Body)[] Frees(FakeComfy fake) =>
        [.. fake.Calls.Where(c => c.Method == "POST" && c.Path == "/free")];

    [Fact]
    public async Task UnloadModelsNow_FreesAtOnce_WithoutTheGrace_WhenTheQueueIsEmpty()
    {
        // 검열 제거 단계와 번역 단계 사이: 유예 없이 바로 내림 (그 뒤 내장 AI가 그래픽카드를 씀)
        var fake = new FakeComfy();
        var client = new ComfyClient(Url, fake) { UnloadPollMs = 1, UnloadGrace = TimeSpan.FromMinutes(10) };   // 유예를 기다리면 30초 안에 안 끝남

        Assert.True(await Settled(client.UnloadModelsNowAsync()));

        Assert.Single(Frees(fake));
    }

    [Fact]
    public async Task UnloadModelsNow_GivesUpAtOnce_WhenTheJobIsStopped()
    {
        // 답하지 않는 엔진에 묻는 중에 [멈추기] → 요청 한도(5초)를 기다리지 않고 그만둠 (창 닫기는 15초까지만 기다림)
        var fake = new FakeComfy { HangQueue = 1 };
        var client = new ComfyClient(Url, fake) { UnloadPollMs = 1 };
        using var cts = new CancellationTokenSource();
        var sw = Stopwatch.StartNew();
        var work = client.UnloadModelsNowAsync(cts.Token);
        cts.CancelAfter(100);

        Assert.False(await Settled(work));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"{sw.Elapsed.TotalSeconds:0.0}초 걸림");
        Assert.Empty(Frees(fake));
    }

    [Fact]
    public async Task UnloadModelsNow_LeavesABusyQueueAlone()
    {
        // 줄이 차 있으면 남이 쓰는 중 → 기다리지 않고 그만둠 (번역 단계는 CPU 그대로)
        var fake = new FakeComfy { BusyFor = 1000 };
        var client = new ComfyClient(Url, fake) { UnloadPollMs = 1 };

        Assert.False(await Settled(client.UnloadModelsNowAsync()));

        Assert.Empty(Frees(fake));
        Assert.Equal(1, fake.QueueAsked);
    }

    [Fact]
    public async Task QueueEmpty_PostsFree_AskingToUnloadModelsAndDropTheCache()
    {
        var fake = new FakeComfy();

        Assert.True(await Settled(Client(fake).UnloadModelsAsync()));

        // 모델을 내리고(unload_models) 실행 캐시도 비운다(free_memory — 캐시가 모델을 붙들고 있으면 VRAM에서만 내려가고 RAM에는 남는다)
        var free = JsonNode.Parse(Assert.Single(Frees(fake)).Body)!.AsObject();
        Assert.True(free["unload_models"]!.GetValue<bool>());
        Assert.True(free["free_memory"]!.GetValue<bool>());
        // 줄을 먼저 본다
        Assert.Equal(("GET", "/queue"), (fake.Calls[0].Method, fake.Calls[0].Path));
    }

    [Theory]
    [InlineData(false)]   // 도는 것이 있다
    [InlineData(true)]    // 기다리는 것만 있다
    public async Task QueueBusy_WaitsForItToEmpty_ThenPostsFree(bool pendingOnly)
    {
        // 우리가 멈춘 프롬프트가 끊기는 사이(실측 0.6~0.8초)일 수 있다 — 빌 때까지 다시 본다
        var fake = new FakeComfy { BusyFor = 3, PendingOnly = pendingOnly };

        Assert.True(await Settled(Client(fake).UnloadModelsAsync()));

        Assert.Equal(4, fake.QueueAsked);
        Assert.Single(Frees(fake));
        Assert.Equal("/free", fake.Calls[^1].Path);   // 빈 것을 본 뒤에 보냈다
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueueNeverEmpties_GivesUp_WithoutPosting(bool pendingOnly)
    {
        // 줄이 계속 차 있다 — 남이 쓰는 중이다(다른 NekoManga의 작업, 브라우저에서 직접 돌리는 사용자). 내리면 그쪽이 다음 프롬프트에서 모델을 다시 읽는다
        var fake = new FakeComfy { BusyFor = int.MaxValue, PendingOnly = pendingOnly };

        // 참을성을 넉넉히 (짧으면 부하가 걸린 날 한 번만 묻고 끝남)
        Assert.False(await Settled(Client(fake, patienceMs: 800).UnloadModelsAsync()));

        Assert.Empty(Frees(fake));
        Assert.True(fake.QueueAsked >= 2);   // 한 번 보고 그만두지 않았다
    }

    [Fact]
    public async Task NoLongerWanted_StopsWithoutPosting()
    {
        // 이 앱의 다음 작업이 서버를 쥐었다 — 쓰기 시작한 모델을 내리지 않는다
        var fake = new FakeComfy();

        Assert.False(await Settled(Client(fake).UnloadModelsAsync(wanted: () => false)));

        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task NoLongerWanted_WhileWaitingForTheQueue_StopsWithoutPosting()
    {
        // 줄이 비기를 기다리는 사이 다음 작업이 쥐었다(그 작업의 프롬프트 사이에 줄이 잠깐 빌 수 있다 — 그때 보내면 안 된다)
        var fake = new FakeComfy { BusyFor = 2 };
        bool wanted = true;
        var client = Client(fake);

        var unload = client.UnloadModelsAsync(wanted: () => { if (fake.QueueAsked >= 2) wanted = false; return wanted; });

        Assert.False(await Settled(unload));
        Assert.Empty(Frees(fake));
    }

    [Fact]
    public async Task NoLongerWanted_BetweenSeeingTheEmptyQueueAndPosting_StopsWithoutPosting()
    {
        // 빈 줄을 본 바로 뒤에 다음 작업이 쥐었다 — 보내기 직전에 한 번 더 본다
        var fake = new FakeComfy();

        Assert.False(await Settled(Client(fake).UnloadModelsAsync(wanted: () => fake.QueueAsked == 0)));

        Assert.Equal(1, fake.QueueAsked);
        Assert.Empty(Frees(fake));
    }

    // ── 놓자마자 내리지 않는다 ──

    [Fact]
    public async Task Waits_TheGrace_BeforeAskingTheEngineAnything()
    {
        // 작업이 놓자마자 내리면 곧바로 이어지는 작업이 모델을 다시 읽는다(이 PC에서 30~50초) — 결과 창에서 재생성 값을 바꿔 [지우기]를 누를 때마다 러너를 바꾸며 잠깐 놓고,
        // 결과 창을 닫고 [고친 장 다시 렌더링]을 누르는 사이에도 놓여 있다(검토 2026-11-28). 놓인 채로 유예만큼 지난 뒤에 엔진에 묻는다
        var fake = new FakeComfy();
        long started = Stopwatch.GetTimestamp();

        Assert.True(await Settled(Client(fake, graceMs: 600).UnloadModelsAsync()));

        // 첫 요청이 온 때로 본다 — '잠깐 기다렸다 아직 안 왔는지 본다'는 부하가 걸리면 그 잠깐이 유예를 넘겨 헛되이 깨진다(검토 2026-11-29)
        var waited = Stopwatch.GetElapsedTime(started, fake.FirstCallAt);
        Assert.True(waited >= TimeSpan.FromMilliseconds(550), $"유예를 기다리지 않았다: {waited.TotalMilliseconds:0}ms");
        Assert.Single(Frees(fake));
    }

    [Fact]
    public async Task NoLongerWanted_ByTheEndOfTheGrace_AsksNothing()
    {
        // 유예 동안 다음 작업이 서버를 쥐었다 — 유예가 끝난 때에 다시 본다(부를 때 한 번 보고 마는 것이 아니다)
        var fake = new FakeComfy();
        bool wanted = true;

        var unload = Client(fake, graceMs: 200).UnloadModelsAsync(wanted: () => wanted);
        wanted = false;

        Assert.False(await Settled(unload));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task QueueQuestionGoesUnanswered_AsksAgain_ThenPostsFree()
    {
        // 멈춘 프롬프트가 모델을 올리는 중이면 엔진이 한동안 답하지 않는다 — 답 없는 물음 하나로 그만두지 않고 한도까지 다시 묻는다(그만두면 올라간 모델이 다음 작업 끝까지 남는다)
        var fake = new FakeComfy { HangQueue = 1 };
        var client = new ComfyClient(Url, fake) { UnloadPollMs = 1, UnloadGrace = TimeSpan.Zero, UnloadRequestTimeout = TimeSpan.FromMilliseconds(100) };

        Assert.True(await Settled(client.UnloadModelsAsync()));

        Assert.Equal(2, fake.QueueAsked);
        Assert.Single(Frees(fake));
    }

    [Theory]
    [InlineData("깨진 답")]
    [InlineData("[]")]
    [InlineData("{}")]                                   // 줄이 어떤지 적혀 있지 않다
    [InlineData("{\"queue_running\": []}")]              // 기다리는 줄을 모른다
    [InlineData("{\"queue_running\": 0, \"queue_pending\": []}")]
    public async Task QueueUnreadable_IsNotTakenForEmpty(string reply)
    {
        var fake = new FakeComfy { QueueReply = reply };

        Assert.False(await Settled(Client(fake).UnloadModelsAsync()));

        Assert.Empty(Frees(fake));
    }

    [Fact]
    public async Task ServerDown_SaysNo_WithoutThrowing()
    {
        // 서버가 꺼졌다(앱이 끝나며 껐다·엔진 끄기) — 작업의 끝을 오류로 만들지 않는다
        var fake = new FakeComfy { Down = true };

        Assert.False(await Settled(Client(fake).UnloadModelsAsync()));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    public async Task ComfyWithoutFree_SaysNo_WithoutThrowing(HttpStatusCode status)
    {
        // /free를 모르는 옛 ComfyUI(연결해 둔 사용자의 ComfyUI가 옛 판일 수 있다)
        var fake = new FakeComfy { FreeStatus = status };

        Assert.False(await Settled(Client(fake).UnloadModelsAsync()));

        Assert.Single(Frees(fake));
    }

    // ── 쥔 채로 쉬는 엔진 ──

    private static ComfyClient Watcher(string url, FakeComfy fake, int idleMs, int patienceMs = 5000) =>
        new(url, fake) { UnloadPollMs = 1, UnloadPatience = TimeSpan.FromMilliseconds(patienceMs), IdleLimit = TimeSpan.FromMilliseconds(idleMs) };

    /// <summary>이 앱이 엔진에 일을 시킨다 — 작업의 요청(올리기·줄 넣기·끝났는지 묻기)이 지나는 길을 탄다.</summary>
    private static Task Use(ComfyClient client) => client.HasNodeAsync("아무 노드", CancellationToken.None);

    private static async Task Until(Func<bool> cond, string what)
    {
        var giveUp = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!cond())
        {
            Assert.True(DateTime.UtcNow < giveUp, what);
            await Task.Delay(10);
        }
    }

    private static async Task Settled(Task work)
    {
        // 지켜보기는 놓인 뒤 다음에 깰 때 끝난다 — 시험의 한도는 길어야 1초다
        var first = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.True(ReferenceEquals(first, work), "지켜보기가 끝나지 않는다");
        await work;
    }

    // 지켜보기는 주소마다 '마지막으로 일을 시킨 때'를 본다(프로세스에 하나) — 시험마다 다른 주소를 쓴다

    [Fact]
    public async Task HeldButQuiet_ForTheIdleLimit_PostsFree()
    {
        // 결과 창은 ComfyUI 작업을 한 번 돌리면 닫힐 때까지 서버를 쥔다(작업마다 놓지 않는다) — 놓지 않으니 '놓고 30초 뒤'가 오지 않아, 창을 열어 둔 채 쉬면 모델이 그대로 남았다.
        // 쥐고 있어도 이 앱이 엔진에 일을 시키지 않은 지 한도가 지나면 내린다
        var fake = new FakeComfy();
        bool held = true;
        long started = Stopwatch.GetTimestamp();

        var watch = Watcher("http://127.0.0.1:11", fake, idleMs: 400).UnloadWhenQuietAsync(() => held);
        await Until(() => Frees(fake).Length == 1, "쉬어도 내리지 않는다");

        Assert.True(Stopwatch.GetElapsedTime(started, fake.FreedAt) >= TimeSpan.FromMilliseconds(350), "한도를 기다리지 않았다");
        Assert.Equal(("GET", "/queue"), (fake.Calls[0].Method, fake.Calls[0].Path));   // 줄을 먼저 본다 — 남이 쓰는 중이면 안 보낸다
        var free = JsonNode.Parse(Frees(fake)[0].Body)!.AsObject();
        Assert.True(free["unload_models"]!.GetValue<bool>());
        Assert.True(free["free_memory"]!.GetValue<bool>());
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task UsingTheEngine_PushesTheUnloadBack()
    {
        // 한도는 마지막으로 일을 시킨 때부터 센다 — 쥔 때부터 세면 긴 작업의 프롬프트 사이(줄이 잠깐 빈다)에 내려, 다음 프롬프트가 모델을 다시 읽는다(이 PC에서 50초쯤)
        var fake = new FakeComfy();
        bool held = true;
        // 한도를 넉넉히 둔다 — 아래의 0.3초가 부하로 늘어져 한도를 넘기면(쓰기도 전에 내린다) 헛되이 깨진다
        var client = Watcher("http://127.0.0.1:12", fake, idleMs: 3000);

        var watch = client.UnloadWhenQuietAsync(() => held);
        await Task.Delay(300);
        long used = Stopwatch.GetTimestamp();
        await Use(client);
        await Until(() => Frees(fake).Length == 1, "쉬어도 내리지 않는다");

        Assert.True(Stopwatch.GetElapsedTime(used, fake.FreedAt) >= TimeSpan.FromMilliseconds(2950), "마지막으로 쓴 때부터 세지 않았다");
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task UseBeforeTheServerWasHeld_DoesNotCount_TheLimitRunsFromTheHold()
    {
        // 쥐기 전의 사용(앞선 작업)은 세지 않는다 — 쥔 쪽은 이제 쓸 참이다. 세면 쥐자마자(작업의 첫 프롬프트를 넣기도 전에) 내리라고 한다
        var fake = new FakeComfy();
        bool held = true;
        var client = Watcher("http://127.0.0.1:13", fake, idleMs: 400);
        await Use(client);
        await Task.Delay(450);   // 앞선 사용에서 한도보다 오래 지났다
        long started = Stopwatch.GetTimestamp();

        var watch = client.UnloadWhenQuietAsync(() => held);
        await Until(() => Frees(fake).Length == 1, "쉬어도 내리지 않는다");

        Assert.True(Stopwatch.GetElapsedTime(started, fake.FreedAt) >= TimeSpan.FromMilliseconds(350), "쥐기 전의 사용부터 셌다");
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task NoLongerHeld_ByTheTimeTheLimitComes_AsksNothing()
    {
        // 지켜보는 사이 다 놓았다(창이 닫혔다) — 놓은 쪽의 길(놓고 30초 뒤)이 맡는다. 앱이 끝날 때도 같다
        var fake = new FakeComfy();
        bool held = true;

        var watch = Watcher("http://127.0.0.1:14", fake, idleMs: 200).UnloadWhenQuietAsync(() => held);
        held = false;

        await Settled(watch);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task AfterUnloading_AsksAgain_OnlyOnceTheEngineWasUsedAgain()
    {
        // 한 번 내렸으면 쉬는 동안 되풀이해 보내지 않는다(내릴 것이 없고, 그사이 사용자가 브라우저에서 올린 모델을 내리게 된다) — 다시 일을 시킨 뒤에 쉬면 그때 또 내린다.
        // 줄이 비었는지 묻는 것(지켜보기 자신의 요청)은 일을 시킨 것으로 세지 않는다
        var fake = new FakeComfy();
        bool held = true;
        var client = Watcher("http://127.0.0.1:15", fake, idleMs: 150);

        var watch = client.UnloadWhenQuietAsync(() => held);
        await Until(() => Frees(fake).Length == 1, "쉬어도 내리지 않는다");
        await Task.Delay(700);   // 한도의 네 배 남짓을 더 쉰다
        Assert.Single(Frees(fake));

        await Use(client);
        await Until(() => Frees(fake).Length == 2, "다시 쓰고 쉬어도 내리지 않는다");
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task QueueBusyWhenTheLimitComes_TriesAgainLater()
    {
        // 한도가 왔을 때 줄이 차 있다 — 남이 쓰는 중이다(다른 NekoManga의 작업·브라우저의 사용자). 그만두지 않고 다음 한도에 다시 본다: 그만두면 창을 닫을 때까지 모델이 남는다
        var fake = new FakeComfy { Busy = true };
        bool held = true;

        var watch = Watcher("http://127.0.0.1:16", fake, idleMs: 150, patienceMs: 30).UnloadWhenQuietAsync(() => held);
        await Until(() => fake.QueueAsked >= 2, "줄을 보지 않는다");
        await Task.Delay(100);   // 줄이 비기를 기다리는 한도(30ms)가 지나도록
        Assert.Empty(Frees(fake));

        fake.Busy = false;
        await Until(() => Frees(fake).Length == 1, "줄이 빈 뒤에도 내리지 않는다");
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task QueueBusyWhenTheLimitComes_LooksOnce_AndComesBackAFullLimitLater()
    {
        // 쥔 채로 쉰 지 한도가 됐는데 줄이 차 있다 — 우리가 넣은 것은 없으니(한도 내내 아무 일도 안 시켰다) 남이 쓰는 중이다. 한 번만 보고 한도 뒤에 다시 온다.
        // 놓은 뒤의 길처럼 줄이 비기를 1분 동안 1초마다 지켜보면, 그쪽 작업의 프롬프트 사이(줄이 잠깐 빈다)에 내려 그쪽이 모델을 다시 읽는다(검토 2026-11-29)
        var fake = new FakeComfy { Busy = true };
        bool held = true;

        var watch = Watcher("http://127.0.0.1:20", fake, idleMs: 400).UnloadWhenQuietAsync(() => held);   // 줄을 지켜보는 한도(UnloadPatience)는 5초 그대로
        await Until(() => fake.QueueAsked >= 2, "줄을 다시 보지 않는다");

        var between = Stopwatch.GetElapsedTime(fake.QueueAt[0], fake.QueueAt[1]);
        Assert.True(between >= TimeSpan.FromMilliseconds(350), $"한도를 기다리지 않고 다시 봤다: {between.TotalMilliseconds:0}ms");
        Assert.Empty(Frees(fake));
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task UsedAgain_BetweenTheLookAndThePost_DoesNotUnload_UntilQuietAgain()
    {
        // 줄이 비었는지 묻고 답을 받는 사이 이 앱이 다시 일을 시켰다 — 보내지 않는다(막 쓰기 시작한 모델을 내린다). 그 사용이 제 한도를 새로 센다
        var fake = new FakeComfy();
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        fake.OnQueue = n => { if (n == 1) { asked.Set(); answer.Wait(TimeSpan.FromSeconds(15)); } };
        bool held = true;
        var client = Watcher("http://127.0.0.1:18", fake, idleMs: 400);

        var watch = client.UnloadWhenQuietAsync(() => held);
        await Task.Run(() => Assert.True(asked.Wait(TimeSpan.FromSeconds(15)), "줄을 보지 않는다"));
        long used = Stopwatch.GetTimestamp();
        await Use(client);
        answer.Set();
        await Until(() => Frees(fake).Length == 1, "다시 쉬어도 내리지 않는다");

        Assert.True(Stopwatch.GetElapsedTime(used, fake.FreedAt) >= TimeSpan.FromMilliseconds(350), "다시 쓴 때부터 세지 않았다");
        Assert.True(fake.QueueAsked >= 2, "첫 물음에서 바로 보냈다");
        held = false;
        await Settled(watch);
    }

    [Fact]
    public async Task LetGo_BetweenTheLookAndThePost_DoesNotUnload()
    {
        // 줄이 비었는지 묻고 답을 받는 사이 다 놓았다(창이 닫혔다·앱이 끝난다) — 보내지 않는다(놓은 쪽의 길이 제 유예를 센다)
        var fake = new FakeComfy();
        using var asked = new ManualResetEventSlim();
        using var answer = new ManualResetEventSlim();
        fake.OnQueue = n => { if (n == 1) { asked.Set(); answer.Wait(TimeSpan.FromSeconds(15)); } };
        bool held = true;

        var watch = Watcher("http://127.0.0.1:19", fake, idleMs: 150).UnloadWhenQuietAsync(() => held);
        await Task.Run(() => Assert.True(asked.Wait(TimeSpan.FromSeconds(15)), "줄을 보지 않는다"));
        held = false;
        answer.Set();

        await Settled(watch);
        Assert.Empty(Frees(fake));
    }

    [Fact]
    public async Task EngineDown_WhileWatching_StaysQuiet_AndEndsWhenLetGo()
    {
        // 지켜보는 사이 엔진이 꺼졌다([끄기]·자가 학습) — 오류를 내지 않고, 놓으면 끝난다
        var fake = new FakeComfy { Down = true };
        bool held = true;

        var watch = Watcher("http://127.0.0.1:17", fake, idleMs: 100).UnloadWhenQuietAsync(() => held);
        await Until(() => fake.Calls.Count >= 1, "엔진에 묻지 않는다");
        held = false;

        await Settled(watch);
        Assert.Empty(Frees(fake));
    }
}
