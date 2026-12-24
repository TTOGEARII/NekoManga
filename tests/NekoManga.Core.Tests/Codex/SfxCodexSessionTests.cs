using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>효과음 Codex 번역 세션 — 시작(설치·계정·모델)·턴(Carrot과 같은 thread/turn)·다시 보내기·대기·실패·취소 (가짜 app-server)</summary>
[Collection(EnvCollection.Name)]
public class SfxCodexSessionTests : IDisposable
{
    private const string ChatGpt = "{\"account\":{\"type\":\"chatgpt\",\"email\":\"neko@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}";
    private const string ModelList = "{\"data\":[{\"id\":\"gpt-5.6-sol\",\"model\":\"gpt-5.6-sol\",\"displayName\":\"GPT-5.6-Sol\",\"hidden\":false,\"defaultReasoningEffort\":\"low\",\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"low\"},{\"reasoningEffort\":\"medium\"}],\"isDefault\":true}],\"nextCursor\":null}";
    private const string Developer = "Process only the supplied text and images. Do not inspect files, call tools, browse, or modify the environment. Return only the requested final answer.";
    private const string JsonFailure = "FX001: 효과음 응답의 JSON 형식을 읽지 못했습니다. items 배열에 regionId, verdict, confirmedSource, translation, confidence를 포함해 다시 응답해 주세요.";
    private static readonly SfxCodexContext Ctx = new([("魔王", "마왕")], [("아리", "존댓말")], [], "원문의 호칭과 경칭을 유지한다.");

    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly FakeCodexServer _server = new();
    private readonly List<FakeCodexProcess> _procs = [];
    private readonly Queue<JsonObject?> _turns = new();   // 턴마다 turn 객체(id 빼고) — null이면 끝 알림을 안 보냄
    private readonly TaskCompletionSource _turnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _completedFirst;
    private bool _syncTurn;   // 턴 답 뒤에 맞춤 요청을 보냄 (멈춤 시험 — 클라이언트가 턴 id를 받은 뒤에 멈추려고)
    private int _threads;

    public SfxCodexSessionTests()
    {
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", null);
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _dir.At("home"));
        CodexServer.WorkRootOverride = _dir.At("work");
        CodexServer.ProcessOverride = (_, _) =>
        {
            var p = new FakeCodexProcess();
            lock (_procs) _procs.Add(p);
            _ = _server.RunAsync(p);
            return p;
        };
        CodexCli.FreeSpaceOverride = _ => long.MaxValue;
        CodexCli.DownloadOverride = (dest, _, _) =>
        {
            CodexTestKit.WriteTgz(dest);
            return Task.CompletedTask;
        };
        _server.On("account/read", ChatGpt).On("model/list", ModelList)
            .On("thread/start", (_, _) => Task.FromResult<string?>($"{{\"thread\":{{\"id\":\"th{Interlocked.Increment(ref _threads)}\"}}}}"))
            .On("turn/start", TurnAsync);
    }

    public void Dispose()
    {
        CodexServer.AppExiting(TimeSpan.FromMilliseconds(100));
        CodexServer.ProcessOverride = null;
        CodexServer.WorkRootOverride = null;
        CodexCli.FreeSpaceOverride = null;
        CodexCli.DownloadOverride = null;
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _home);
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _settings);
        _dir.Dispose();
    }

    /// <summary>turn/start에 답하고 정해 둔 turn으로 turn/completed를 보냄 (_completedFirst면 답보다 먼저)</summary>
    private async Task<string?> TurnAsync(JsonElement msg, FakeCodexPipe pipe)
    {
        var thread = msg.GetProperty("params").GetProperty("threadId").GetString()!;
        var turnId = "tu-" + thread;
        JsonObject? turn;
        lock (_turns) turn = _turns.Dequeue();
        var answer = new JsonObject { ["id"] = JsonNode.Parse(msg.GetProperty("id").GetRawText()), ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = turnId } } }.ToJsonString();
        string? done = null;
        if (turn != null)
        {
            turn["id"] = turnId;
            done = new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = thread, ["turn"] = turn } }.ToJsonString();
        }
        if (_completedFirst && done != null) await pipe.SendAsync(done);
        await pipe.SendAsync(answer);
        if (_syncTurn) await pipe.SendSyncAsync();
        _turnStarted.TrySetResult();
        if (!_completedFirst && done != null) await pipe.SendAsync(done);
        return null;
    }

    private void Script(params JsonObject?[] turns)
    {
        lock (_turns) foreach (var t in turns) _turns.Enqueue(t);
    }

    private static JsonObject Turn(params JsonObject[] items) => new() { ["status"] = "completed", ["items"] = new JsonArray(items) };
    private static JsonObject Msg(string text, string? phase = "final_answer") => new() { ["type"] = "agentMessage", ["id"] = "m", ["text"] = text, ["phase"] = phase };
    private static JsonObject MsgNoPhase(string text) => new() { ["type"] = "agentMessage", ["id"] = "m", ["text"] = text };
    private static JsonObject Failed(string status, JsonObject? error) => new() { ["status"] = status, ["error"] = error };

    private static string Answer(string id = "FX001", string tr = "쿵", string verdict = "sound") =>
        "{\"items\":[" + JsonSerializer.Serialize(new { regionId = id, verdict, confirmedSource = "ドン", translation = tr, confidence = 0.9 }) + "]}";

    private AppSettings Settings(Action<AppSettings>? edit = null)
    {
        var s = new AppSettings { RuntimeRoot = _dir.At("rt") };
        edit?.Invoke(s);
        return s;
    }

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    private string PagePath()
    {
        var path = _dir.At("page.png");
        using var m = new Mat(100, 200, MatType.CV_8UC3, Scalar.White);
        Assert.True(ImgIo.Write(path, m));
        return path;
    }

    private SfxCodexPage Page() => new(PagePath(), "001.png", 0, Ctx);
    private static SfxCodexTarget Fx(string id = "FX001") => new(id, new SfxBox(400, 400, 200, 200), 0.83, "ドン");

    private IEnumerable<JsonElement> Requests(string method) =>
        _server.Seen.Where(m => m.TryGetProperty("method", out var x) && x.GetString() == method).Select(m => m.GetProperty("params"));

    private static async Task Until(Func<bool> cond)
    {
        for (int i = 0; i < 300 && !cond(); i++) await Task.Delay(50);
        Assert.True(cond());
    }

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    [Fact]
    public async Task Start_NotInstalled_DownloadsThenChecksAccountWithRefresh()
    {
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        Assert.NotNull(CodexCli.FindExe(_dir.At("rt")));
        Assert.Equal(["account/read", "model/list"], _server.Methods);
        Assert.True(Requests("account/read").Single().GetProperty("refreshToken").GetBoolean());
        Assert.Empty(s.StartWarnings);
    }

    [Fact]
    public async Task Start_NoAccount_ThrowsAndStops()
    {
        _server.On("account/read", "{\"account\":null,\"requiresOpenaiAuth\":true}");
        var ex = await Assert.ThrowsAsync<CodexException>(() => SfxCodexSession.StartAsync(Settings(), Ct));
        Assert.Contains("ChatGPT 로그인이 필요하다냥", ex.Message);
        await Until(() => _procs.Single().Exited.IsCompleted);
    }

    [Fact]
    public async Task Start_NoAccountButAuthNotRequired_Continues()
    {
        _server.On("account/read", "{\"account\":null,\"requiresOpenaiAuth\":false}");
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        Assert.Empty(s.StartWarnings);
    }

    [Fact]
    public async Task Start_ModelNotListed_WarnsOnly()
    {
        await using var s = await SfxCodexSession.StartAsync(Settings(x => x.SfxCodexModel = "gpt-9-nova"), Ct);
        Assert.Contains("gpt-9-nova", Assert.Single(s.StartWarnings));
    }

    [Fact]
    public async Task Start_EmptyModelList_NoWarning()
    {
        _server.On("model/list", "{\"data\":[],\"nextCursor\":null}");
        await using var s = await SfxCodexSession.StartAsync(Settings(x => x.SfxCodexModel = "gpt-9-nova"), Ct);
        Assert.Empty(s.StartWarnings);
    }

    [Fact]
    public async Task Start_Expired_ThrowsAuthExpired()
    {
        _server.On("account/read", "ERROR:Your access token could not be refreshed because your refresh token has expired.");
        var ex = await Assert.ThrowsAsync<CodexException>(() => SfxCodexSession.StartAsync(Settings(), Ct));
        Assert.True(ex.AuthExpired);
    }

    [Fact]
    public async Task Start_SafetyNet_DoesNotLaunch()
    {
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", null);
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _dir.At("settings.json"));
        await Assert.ThrowsAsync<CodexException>(() => SfxCodexSession.StartAsync(Settings(), Ct));
        Assert.Empty(_procs);
    }

    [Fact]
    public async Task Translate_SendsThreadAndTurnLikeCarrot()
    {
        Script(Turn(Msg(Answer())));
        await using var s = await SfxCodexSession.StartAsync(Settings(x => x.SfxCodexEffort = "medium"), Ct);
        var r = await s.TranslatePageAsync(Page(), [Fx()], Ct);

        Assert.Equal([new SfxCodexItem("FX001", "sound", "ドン", "쿵", 0.9)], r.Items);
        Assert.Empty(r.Warnings);
        Assert.Empty(r.PendingIds);

        var thread = Requests("thread/start").Single();
        Assert.Equal("gpt-5.6-sol", Text(thread, "model"));
        Assert.StartsWith(_dir.At("work"), Text(thread, "cwd"));
        Assert.Equal(("never", "read-only", "none", "neko_manga"), (Text(thread, "approvalPolicy"), Text(thread, "sandbox"), Text(thread, "personality"), Text(thread, "serviceName")));
        Assert.True(thread.GetProperty("ephemeral").GetBoolean());
        Assert.Equal(SfxCodexPrompt.SystemPrompt("ja", "ko"), Text(thread, "baseInstructions"));
        Assert.Equal(Developer, Text(thread, "developerInstructions"));
        Assert.Equal(CodexLaunch.TurnConfig().ToJsonString(), JsonNode.Parse(thread.GetProperty("config").GetRawText())!.ToJsonString());

        var turn = Requests("turn/start").Single();
        Assert.Equal(("th1", "gpt-5.6-sol", "medium"), (Text(turn, "threadId"), Text(turn, "model"), Text(turn, "effort")));
        Assert.Equal(SfxCodexPrompt.Schema("FX001").ToJsonString(), JsonNode.Parse(turn.GetProperty("outputSchema").GetRawText())!.ToJsonString());
        var input = turn.GetProperty("input").EnumerateArray().ToList();
        Assert.Equal(["image", "text", "image", "text", "text"], input.Select(i => Text(i, "type")));
        foreach (var image in new[] { input[0], input[2] })
        {
            Assert.StartsWith("data:image/png;base64,", Text(image, "url"));
            Assert.Equal("original", Text(image, "detail"));
        }
        foreach (var text in new[] { input[1], input[3], input[4] }) Assert.Equal(0, text.GetProperty("text_elements").GetArrayLength());
        Assert.Equal(SfxCodexPrompt.Image1Note(559, 384, 559, 384), Text(input[1], "text"));
        Assert.Equal(SfxCodexPrompt.Image2Note(200, 100), Text(input[3], "text"));
        Assert.Equal(SfxCodexPrompt.UserPrompt(Fx(), Ctx, "ja", "ko", 1, null), Text(input[4], "text"));
        using var crop = Cv2.ImDecode(Convert.FromBase64String(Text(input[0], "url")["data:image/png;base64,".Length..]), ImreadModes.Unchanged);
        Assert.Equal((559, 384), (crop.Width, crop.Height));

        await Until(() => Requests("thread/delete").Any());
        Assert.Equal("th1", Text(Requests("thread/delete").Single(), "threadId"));
    }

    [Theory]
    // 일본어 책은 받은 값 그대로 (요청이 안 바뀜)
    [InlineData("ja", "ja")]
    [InlineData("ja-JP", "ja-JP")]
    [InlineData("jpn", "jpn")]
    // 그 밖의 책은 글자를 보고 가리게 함
    [InlineData("zh", "auto")]
    [InlineData("zh-Hant", "auto")]
    [InlineData("en", "auto")]
    [InlineData("", "auto")]
    [InlineData(null, "auto")]
    public void RequestSource_KeepsJapanese_AutoForTheRest(string? book, string expected)
    {
        Assert.Equal(expected, SfxCodexSession.RequestSource(book));
    }

    [Fact]
    public async Task Translate_ChineseBook_AsksWithoutAFixedSourceLanguage()
    {
        // 일본어가 아닌 책의 효과음은 언어를 못 박지 않고 물음 (번역판에 남은 일본어 효과음 — 답의 원문이 가나여도 받음), 번역 언어는 설정 그대로
        Script(Turn(Msg(Answer(tr: "BANG"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(x => { x.TranslateSource = "zh"; x.TranslateTarget = "en"; }), Ct);
        var r = await s.TranslatePageAsync(Page(), [Fx()], Ct);

        Assert.Equal(("ドン", "BANG"), (Assert.Single(r.Items).ConfirmedSource, r.Items[0].Translation));
        var system = Text(Requests("thread/start").Single(), "baseInstructions");
        Assert.Equal(SfxCodexPrompt.SystemPrompt("auto", "en"), system);
        Assert.Contains(SfxCodexPrompt.AutoSourceLine, system);
        Assert.Equal(SfxCodexPrompt.UserPrompt(Fx(), Ctx, "auto", "en", 1, null), Text(Requests("turn/start").Single().GetProperty("input")[4], "text"));
    }

    [Fact]
    public async Task Translate_InvalidThenValid_SecondHasFeedback()
    {
        Script(Turn(Msg(Answer(tr: "BANG"))), Turn(Msg(Answer())));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslatePageAsync(Page(), [Fx()], Ct);

        Assert.Equal("쿵", Assert.Single(r.Items).Translation);
        Assert.Equal(["FX001: 한국어 번역문이 아닙니다."], r.Warnings);
        Assert.Empty(r.PendingIds);
        var users = Requests("turn/start").Select(t => Text(t.GetProperty("input")[4], "text")).ToList();
        Assert.Equal(SfxCodexPrompt.UserPrompt(Fx(), Ctx, "ja", "ko", 1, null), users[0]);
        Assert.Equal(SfxCodexPrompt.UserPrompt(Fx(), Ctx, "ja", "ko", 2, "FX001: 한국어 번역문이 아닙니다."), users[1]);
        Assert.Equal(2, Requests("thread/start").Count());
    }

    [Fact]
    public async Task Translate_UncertainTwice_Pending()
    {
        Script(Turn(Msg(Answer(tr: "", verdict: "uncertain"))), Turn(Msg(Answer(tr: "", verdict: "uncertain"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslatePageAsync(Page(), [Fx()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal(["FX001"], r.PendingIds);
        Assert.Equal(["FX001: 모델이 검토 필요로 판정했습니다.", "FX001: 모델이 검토 필요로 판정했습니다.", "001.png / FX001: 이미지 재판독 후에도 pending으로 남겼습니다."], r.Warnings);
    }

    [Fact]
    public async Task Translate_BadJsonThenValid()
    {
        Script(Turn(Msg("모르겠다냥")), Turn(Msg(Answer())));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslatePageAsync(Page(), [Fx()], Ct);

        Assert.Single(r.Items);
        Assert.Equal([JsonFailure], r.Warnings);
        Assert.Equal(SfxCodexPrompt.UserPrompt(Fx(), Ctx, "ja", "ko", 2, JsonFailure), Text(Requests("turn/start").Last().GetProperty("input")[4], "text"));
    }

    [Fact]
    public async Task Translate_PicksFinalAnswerLikeCarrot()
    {
        Script(
            Turn(Msg("생각 중", "commentary"), Msg(Answer("FX001", "쿵")), Msg("끝", null)),
            Turn(Msg(Answer("FX002", "쾅"), null), Msg("덧말", "commentary")),
            Turn(MsgNoPhase("처음"), MsgNoPhase(Answer("FX003", "펑")), new JsonObject { ["type"] = "reasoning", ["text"] = "속생각" }));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslatePageAsync(Page(), [Fx("FX001"), Fx("FX002"), Fx("FX003")], Ct);

        Assert.Equal(["쿵", "쾅", "펑"], r.Items.Select(i => i.Translation));
        Assert.Equal(["FX001", "FX002", "FX003"], r.Items.Select(i => i.RegionId));
    }

    [Fact]
    public async Task Translate_CompletedBeforeTurnResponse_IsReplayed()
    {
        _completedFirst = true;
        Script(Turn(Msg(Answer())));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        Assert.Single((await s.TranslatePageAsync(Page(), [Fx()], Ct)).Items);
    }

    [Fact]
    public async Task Translate_TurnFailed_ThrowsAndDropsPage()
    {
        Script(Turn(Msg(Answer())), Failed("failed", new JsonObject { ["message"] = "{\"error\":{\"message\":\"model overloaded\",\"type\":\"server_error\"}}" }));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var ex = await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx("FX001"), Fx("FX002")], Ct));
        Assert.Equal("Codex 요청이 실패했다냥: model overloaded", ex.Message);
        Assert.False(ex.UsageLimit);
        Assert.False(ex.AuthExpired);
    }

    [Theory]
    [InlineData("{\"codexErrorInfo\":\"usageLimitExceeded\",\"message\":\"slow down\"}")]
    [InlineData("{\"message\":\"{\\\"error\\\":{\\\"type\\\":\\\"usage_limit_reached\\\",\\\"message\\\":\\\"limit\\\"}}\"}")]
    [InlineData("{\"message\":\"You've hit your usage limit. Upgrade to Pro.\"}")]
    public async Task Translate_UsageLimit_Throws(string error)
    {
        Script(Failed("failed", JsonNode.Parse(error)!.AsObject()));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var ex = await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx()], Ct));
        Assert.True(ex.UsageLimit);
        Assert.Contains("사용 한도", ex.Message);
    }

    [Fact]
    public async Task Translate_LimitWordsWithStructuredError_IsNotUsageLimit()
    {
        Script(Failed("failed", new JsonObject { ["codexErrorInfo"] = "other", ["message"] = "You've hit your usage limit." }));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        Assert.False((await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx()], Ct))).UsageLimit);
    }

    [Fact]
    public async Task Translate_Expired_ThrowsAuthExpired()
    {
        Script(Failed("failed", new JsonObject { ["message"] = "Your access token could not be refreshed because your refresh token has expired." }));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var ex = await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx()], Ct));
        Assert.True(ex.AuthExpired);
        Assert.Equal(CodexAuth.ExpiredMessage, ex.Message);
    }

    [Theory]
    [InlineData("interrupted", "Codex 요청이 중단됐다냥.")]
    [InlineData("failed", "Codex 요청이 실패했다냥.")]
    public async Task Translate_FailedWithoutDetail_UsesDefaultText(string status, string message)
    {
        Script(Failed(status, null));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        Assert.Equal(message, (await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx()], Ct))).Message);
    }

    [Fact]
    public async Task Translate_EmptyAnswer_Throws()
    {
        Script(Turn(Msg("   ")), Turn());
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        Assert.Contains("빈 답", (await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx()], Ct))).Message);
        Assert.Contains("빈 답", (await Assert.ThrowsAsync<CodexException>(() => s.TranslatePageAsync(Page(), [Fx()], Ct))).Message);
    }

    [Fact]
    public async Task Translate_Cancel_InterruptsAndThrows()
    {
        Script((JsonObject?)null);
        _syncTurn = true;
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        using var cts = new CancellationTokenSource();
        var run = s.TranslatePageAsync(Page(), [Fx()], cts.Token);
        await _turnStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // 턴 답을 받아 끝 알림을 기다리기 시작한 뒤에 멈춤 — 그 전이면 턴 id를 몰라 끊을 수 없음
        await Until(() => _server.Synced);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Until(() => Requests("turn/interrupt").Any());
        var interrupt = Requests("turn/interrupt").Single();
        Assert.Equal(("th1", "tu-th1"), (Text(interrupt, "threadId"), Text(interrupt, "turnId")));
    }

    [Fact]
    public async Task Translate_UnreadablePage_ThrowsBeforeSending()
    {
        var empty = _dir.At("empty.png");
        File.WriteAllBytes(empty, []);
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        foreach (var path in new[] { empty, _dir.At("none.png") })
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.TranslatePageAsync(new SfxCodexPage(path, "x.png", 0, Ctx), [Fx()], Ct));
            Assert.Contains("원본 그림", ex.Message);
        }
        Assert.Empty(Requests("thread/start"));
    }

    [Fact]
    public async Task Start_CancelDuringRefresh_WaitsForItThenStopsGently()
    {
        var hold = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.On("account/read", (_, _) =>
        {
            asked.TrySetResult();
            return hold.Task;
        });
        using var cts = new CancellationTokenSource();
        var start = SfxCodexSession.StartAsync(Settings(), cts.Token);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        // 갱신 답이 오기 전엔 안 끝남 — 도중에 죽이면 한 번 쓰는 갱신 토큰이 날아감
        await Task.Delay(300);
        Assert.False(start.IsCompleted);
        hold.TrySetResult(ChatGpt);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start).WaitAsync(TimeSpan.FromSeconds(10));
        var p = _procs.Single();
        // stdin을 닫아 스스로 끝나게 함 (죽이지 않음)
        Assert.Equal(0, await p.Exited.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, p.Kills);
    }
}
