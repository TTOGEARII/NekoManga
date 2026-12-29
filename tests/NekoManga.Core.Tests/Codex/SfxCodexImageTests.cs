using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests.Codex;

/// <summary>그림 턴 — SfxCodexImage.GenerateAsync가 그림 항목·턴 끝 항목·남긴 파일에서 그림을 받고 거절·만료·한도·멈춤을 가르는지 (가짜 app-server)</summary>
[Collection(EnvCollection.Name)]
public class SfxCodexImageTests : IDisposable
{
    private static readonly byte[] A = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3], B = [0x89, 0x50, 0x4E, 0x47, 4, 5, 6], C = [0x89, 0x50, 0x4E, 0x47, 7, 8, 9];
    private static readonly byte[] Ref1 = [10, 11, 12], Ref2 = [20, 21];
    private const string NotReceived = "그림을 받지 못했다냥.";

    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly FakeCodexServer _server = new();
    private readonly TaskCompletionSource _turnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _syncTurn;   // 턴 답 뒤에 맞춤 요청을 보냄 (멈춤 시험 — 클라이언트가 턴 id를 받은 뒤에 멈추려고)
    private FakeCodexProcess? _proc;
    private string _thread = "th1";

    public SfxCodexImageTests()
    {
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", null);
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _dir.At("home"));
        CodexServer.WorkRootOverride = _dir.At("work");
        CodexServer.ProcessOverride = (_, _) =>
        {
            var p = new FakeCodexProcess();
            _proc = p;
            _ = _server.RunAsync(p);
            return p;
        };
        _server.On("thread/start", (_, _) => Task.FromResult<string?>(new JsonObject { ["thread"] = new JsonObject { ["id"] = _thread } }.ToJsonString()));
    }

    public void Dispose()
    {
        CodexServer.AppExiting(TimeSpan.FromMilliseconds(100));
        CodexServer.ProcessOverride = null;
        CodexServer.WorkRootOverride = null;
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _home);
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _settings);
        _dir.Dispose();
    }

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    /// <summary>turn/start에 턴 id로 답한 뒤 알림들을 차례로 보냄</summary>
    private void OnTurn(params JsonObject[] notes) => _server.On("turn/start", async (msg, pipe) =>
    {
        await pipe.SendAsync(TurnAnswer(msg));
        if (_syncTurn) await pipe.SendSyncAsync();
        _turnStarted.TrySetResult();
        foreach (var n in notes) await pipe.SendAsync(n.ToJsonString());
        return null;
    });

    /// <summary>알림들을 먼저 보내고 turn/start에 답함 — 기다리기 시작할 때 알림이 다 와 있음</summary>
    private void OnTurnNotesFirst(params JsonObject[] notes) => _server.On("turn/start", async (msg, pipe) =>
    {
        foreach (var n in notes) await pipe.SendAsync(n.ToJsonString());
        await pipe.SendAsync(TurnAnswer(msg));
        return null;
    });

    private static string TurnAnswer(JsonElement msg) =>
        new JsonObject { ["id"] = JsonNode.Parse(msg.GetProperty("id").GetRawText()), ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = "tu1" } } }.ToJsonString();

    /// <summary>그림 항목 — 준 칸만 넣음</summary>
    private static JsonObject Image(string? result = null, string? saved = null, string status = "completed", JsonObject? failure = null)
    {
        var o = new JsonObject { ["type"] = "imageGeneration", ["id"] = "ig", ["status"] = status };
        if (result != null) o["result"] = result;
        if (saved != null) o["savedPath"] = saved;
        if (failure != null) o["failure"] = failure;
        return o;
    }

    private JsonObject ItemDone(JsonObject item, string turnId = "tu1", string? threadId = null) =>
        new() { ["method"] = "item/completed", ["params"] = new JsonObject { ["threadId"] = threadId ?? _thread, ["turnId"] = turnId, ["item"] = item } };

    private JsonObject TurnDone(string status, string? error, params JsonObject[] items)
    {
        var turn = new JsonObject { ["id"] = "tu1", ["status"] = status, ["items"] = new JsonArray(items) };
        if (error != null) turn["error"] = new JsonObject { ["message"] = error };
        return new() { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = _thread, ["turn"] = turn } };
    }

    private static JsonObject Said(string text) => new() { ["type"] = "agentMessage", ["id"] = "m", ["text"] = text, ["phase"] = "final_answer" };

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes);

    /// <summary>그림 도구를 켠(Carrot) 서버로 지은 세션 — 서버의 일 폴더도 돌려줌</summary>
    private async Task<(SfxCodexImage Client, string WorkDir)> ClientAsync()
    {
        var server = await CodexServer.StartAsync(new CodexStart(_dir.At("home"), "codex.exe", "9.9.9", CodexImageMode.Carrot), Ct);
        return (SfxCodexImage.Over(server, _dir.At("home"), "gpt-5.6-sol", "medium", CodexImageMode.Carrot), server.WorkDir);
    }

    /// <summary>로그인 자리의 그 스레드 그림 폴더에 남긴 파일</summary>
    private string SavedInLogin(byte[] bytes)
    {
        var folder = _dir.At("home", "generated_images", "th1");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "ig.png");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private IEnumerable<JsonElement> Requests(string method) =>
        _server.Seen.Where(m => m.TryGetProperty("method", out var x) && x.GetString() == method).Select(m => m.GetProperty("params"));

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private static async Task Until(Func<bool> cond)
    {
        for (int i = 0; i < 300 && !cond(); i++) await Task.Delay(50);
        Assert.True(cond());
    }

    // 받은 result가 빈 그림으로 풀리고 남긴 파일도 없으면 못 받음 (거절이 아니라 다음 작업이 다시 보냄)
    [Theory]
    [InlineData("data:image/png;base64,")]
    [InlineData("   ")]
    public async Task Generate_ResultDecodesToNothing_ThrowsNotReceived(string result)
    {
        OnTurn(ItemDone(Image(result)));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.Equal(NotReceived, ex.Message);
        Assert.False(ex.AuthExpired || ex.UsageLimit);
    }

    [Fact]
    public async Task Generate_ResultDecodesToNothing_TakesTheSavedFile()
    {
        var saved = SavedInLogin(A);
        OnTurn(ItemDone(Image("data:image/png;base64,", saved)));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(A, await client.GenerateAsync("draw it", [Ref1], Ct));
    }

    [Fact]
    public async Task Generate_SavedFileEmpty_ThrowsNotReceived()
    {
        var saved = SavedInLogin([]);
        OnTurn(ItemDone(Image(saved: saved)));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.Equal(NotReceived, ex.Message);
    }


    // 그림 없이 끝난 턴: ChatGPT가 까닭을 말했으면 그 말을 알림에 붙임 (전에는 버려서 왜 안 됐는지 알 수 없었음)
    [Theory]
    [InlineData("I can't create that image.", "I can't create that image.")]
    [InlineData("  첫 줄\n\n 둘째 줄  ", "첫 줄 둘째 줄")]
    public async Task Generate_TurnEndsWithWordsOnly_SaysThem(string said, string shown)
    {
        OnTurn(TurnDone("completed", null, Said(said)));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("x", [Ref1], Ct));

        Assert.Equal("그림을 받지 못했다냥 — ChatGPT의 말: " + shown, ex.Message);
        Assert.False(ex.AuthExpired || ex.UsageLimit);
    }

    // 턴 끝의 항목이 비어 와도 앞서 온 말을 씀, 남의 턴의 말은 안 씀
    [Fact]
    public async Task Generate_WordsCameBeforeTheTurnEnded_AreUsed()
    {
        OnTurn(ItemDone(Said("다른 턴의 말"), turnId: "tu0"), ItemDone(Said("앞말")), ItemDone(Said("까닭은 이렇다")), TurnDone("completed", null));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("x", [Ref1], Ct));

        Assert.EndsWith("ChatGPT의 말: 까닭은 이렇다", ex.Message);
    }

    [Theory]
    [InlineData(300, 300, "")]
    [InlineData(301, 297, "...")]
    public async Task Generate_LongWords_AreCut(int length, int kept, string dots)
    {
        OnTurn(TurnDone("completed", null, Said(new string('가', length))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("x", [Ref1], Ct));

        Assert.EndsWith(": " + new string('가', kept) + dots, ex.Message);
    }

    [Fact]
    public async Task Generate_BlankWords_AreNotShown()
    {
        OnTurn(TurnDone("completed", null, Said(" \n ")));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(NotReceived, (await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("x", [Ref1], Ct))).Message);
    }

    // 그 턴의 그림 항목이 먼저 오면 그것 — 뒤에 온 턴 끝의 그림은 안 씀
    [Fact]
    public async Task Generate_ImageItemFirst_ReturnsItsBytes()
    {
        OnTurn(ItemDone(Image(B64(A))), TurnDone("completed", null, Image(B64(B))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(A, await client.GenerateAsync("draw it", [Ref1, Ref2], Ct));

        // Carrot 설정의 그림 스레드 — workspace-write·그림 도구를 켠 config·baseInstructions 없음
        var thread = Requests("thread/start").Single();
        Assert.Equal(("gpt-5.6-sol", "never", "workspace-write", "none", "neko_manga"), (Text(thread, "model"), Text(thread, "approvalPolicy"), Text(thread, "sandbox"), Text(thread, "personality"), Text(thread, "serviceName")));
        Assert.True(thread.GetProperty("ephemeral").GetBoolean());
        Assert.False(thread.TryGetProperty("baseInstructions", out _));
        Assert.Equal(CodexLaunch.TurnConfig(CodexImageMode.Carrot).ToJsonString(), JsonNode.Parse(thread.GetProperty("config").GetRawText())!.ToJsonString());
        // 지시문 다음에 참고 그림들을 차례대로
        var turn = Requests("turn/start").Single();
        Assert.Equal(("th1", "gpt-5.6-sol", "medium"), (Text(turn, "threadId"), Text(turn, "model"), Text(turn, "effort")));
        var input = turn.GetProperty("input").EnumerateArray().ToList();
        Assert.Equal(["text", "image", "image"], input.Select(i => Text(i, "type")));
        Assert.Equal("draw it", Text(input[0], "text"));
        Assert.Equal(["data:image/png;base64," + B64(Ref1), "data:image/png;base64," + B64(Ref2)], input.Skip(1).Select(i => Text(i, "url")));
        Assert.All(input.Skip(1), i => Assert.Equal("original", Text(i, "detail")));
        await Until(() => Requests("thread/delete").Any());
        Assert.Equal("th1", Text(Requests("thread/delete").Single(), "threadId"));
    }


    // 기다리기 시작할 때 그림 항목과 턴 끝이 다 와 있으면 앞서 온 그림 항목
    [Fact]
    public async Task Generate_ImageItemAndTurnEndBothIn_ItemWins()
    {
        OnTurnNotesFirst(ItemDone(Image(B64(A))), TurnDone("completed", null, Image(B64(B))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(A, await client.GenerateAsync("draw it", [Ref1], Ct));
    }


    // 다른 스레드·다른 턴의 그림 항목은 안 받고 그 턴의 끝을 기다림
    [Fact]
    public async Task Generate_ItemOfAnotherThreadOrTurn_Ignored()
    {
        OnTurn(ItemDone(Image(B64(C)), threadId: "thX"), ItemDone(Image(B64(C)), turnId: "tu0"), TurnDone("completed", null, Image(B64(B))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(B, await client.GenerateAsync("draw it", [Ref1], Ct));
    }

    [Fact]
    public async Task Generate_DataUrlResult_PrefixStripped()
    {
        OnTurn(ItemDone(Image("data:image/png;base64," + B64(A))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(A, await client.GenerateAsync("draw it", [Ref1], Ct));
    }

    [Fact]
    public async Task Generate_ResultNotBase64_ThrowsBadData()
    {
        OnTurn(ItemDone(Image("@@not base64@@")));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.Equal("받은 그림 자료가 올바르지 않다냥.", ex.Message);
    }

    // 그림 항목 알림 없이 턴이 끝나면 턴 항목 가운데 마지막 그림
    [Fact]
    public async Task Generate_NoItemNotice_TakesTheTurnsLastImage()
    {
        OnTurn(TurnDone("completed", null, Image(B64(A)), Said("done"), Image(B64(B))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(B, await client.GenerateAsync("draw it", [Ref1], Ct));
    }

    // result 없이 남긴 파일 — 로그인 자리의 그림 폴더·일 폴더 안이면 읽고, 그 스레드의 그림 폴더는 지움
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_SavedFileInsideTheAllowedFolders_Read(bool inWork)
    {
        var (client, work) = await ClientAsync();
        await using var _c = client;
        var login = SavedInLogin(B);
        string saved = login;
        if (inWork)
        {
            saved = Path.Combine(work, "ig.png");
            File.WriteAllBytes(saved, A);
        }
        OnTurn(ItemDone(Image(saved: saved)));

        Assert.Equal(inWork ? A : B, await client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.False(Directory.Exists(Path.GetDirectoryName(login)));
    }

    // 허락한 폴더 밖이면 안 읽음 — 그림 폴더로 시작해도 위로 빠져나가면 밖
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_SavedFileOutside_ThrowsNotReceived(bool traversal)
    {
        Directory.CreateDirectory(_dir.At("elsewhere"));
        File.WriteAllBytes(_dir.At("elsewhere", "ig.png"), A);
        var saved = traversal ? _dir.At("home", "generated_images", "..", "..", "elsewhere", "ig.png") : _dir.At("elsewhere", "ig.png");
        OnTurn(ItemDone(Image(saved: saved)));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.Equal(NotReceived, ex.Message);
    }

    // 스레드 id가 폴더 이름으로 못 쓸 꼴이면 그림 폴더를 안 지움 (밖의 폴더를 지우지 않게)
    [Fact]
    public async Task Generate_OddThreadId_DropsNoFolder()
    {
        _thread = @"..\victim";
        Directory.CreateDirectory(_dir.At("home", "victim"));
        OnTurn(ItemDone(Image(B64(A))));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        Assert.Equal(A, await client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.True(Directory.Exists(_dir.At("home", "victim")));
    }

    // 실패한 그림 항목은 거절 — 까닭은 서버 로그의 실패 줄 → 턴 오류 → 항목의 failure 차례, 성적 판정이면 Sexual
    [Theory]
    [InlineData("itemThenTurn", true)]
    [InlineData("logFirst", true)]
    [InlineData("otherViolation", false)]
    [InlineData("failureField", false)]
    public async Task Generate_FailedImage_RefusedWithTheReason(string scene, bool sexual)
    {
        string reason;
        switch (scene)
        {
            case "itemThenTurn":
                // 실패한 그림 항목을 먼저 보면 턴 끝의 까닭을 씀
                reason = "image generation failed: moderation_blocked: safety_violations=[sexual]";
                OnTurnNotesFirst(ItemDone(Image(status: "failed")), TurnDone("failed", reason));
                break;
            case "logFirst":
                reason = "image generation failed: safety_violations=[sexual]";
                OnTurn(TurnDone("failed", "turn failed", Image(status: "failed")));
                break;
            case "otherViolation":
                reason = "image generation failed: safety_violations=[violence]";
                OnTurn(TurnDone("failed", reason, Image(status: "failed")));
                break;
            default:
                // 끝났다는 항목이라도 failure가 있으면 거절
                reason = "blocked by policy";
                OnTurn(ItemDone(Image(B64(A), failure: new JsonObject { ["message"] = reason })));
                break;
        }
        var (client, _) = await ClientAsync();
        await using var _c = client;
        if (scene == "logFirst") _proc!.StderrTail = ["starting", "2026-01-01T00:00:00Z ERROR codex_core::tools: " + reason];

        var ex = await Assert.ThrowsAsync<SfxImageRefusedException>(() => client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.Equal(sexual, ex.Sexual);
        Assert.Contains(reason, ex.Message);
        if (scene == "logFirst") Assert.DoesNotContain("turn failed", ex.Message);
    }

    // 그림 없이 끝난 턴 — 만료·사용 한도는 표시를 단 예외, 그 밖은 못 받음
    [Theory]
    [InlineData("refresh token has expired", true, false)]
    [InlineData("You've hit your usage limit. Upgrade to Pro.", false, true)]
    [InlineData("model overloaded", false, false)]
    public async Task Generate_TurnEndsWithoutImage_ThrowsByReason(string error, bool expired, bool limit)
    {
        OnTurn(TurnDone("failed", error, Said("no image")));
        var (client, _) = await ClientAsync();
        await using var _c = client;

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.GenerateAsync("draw it", [Ref1], Ct));
        Assert.Equal((expired, limit), (ex.AuthExpired, ex.UsageLimit));
        Assert.Equal(expired ? CodexAuth.ExpiredMessage : limit ? "ChatGPT 사용 한도에 걸렸다냥: " + error : "그림을 받지 못했다냥: " + error, ex.Message);
    }

    [Fact]
    public async Task Generate_Cancel_InterruptsTheTurn()
    {
        _syncTurn = true;
        OnTurn();
        var (client, _) = await ClientAsync();
        await using var _c = client;
        using var cts = new CancellationTokenSource();
        var run = client.GenerateAsync("draw it", [Ref1], cts.Token);
        await _turnStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // 턴 답을 받아 그림을 기다리기 시작한 뒤에 멈춤 — 그 전이면 턴 id를 몰라 끊을 수 없음
        await Until(() => _server.Synced);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Until(() => Requests("turn/interrupt").Any());
        var interrupt = Requests("turn/interrupt").Single();
        Assert.Equal(("th1", "tu1"), (Text(interrupt, "threadId"), Text(interrupt, "turnId")));
    }

    [Theory]
    [InlineData("image generation failed: safety_violations=[sexual]", true)]
    [InlineData("SAFETY_VIOLATIONS = [violence, Sexual]", true)]
    [InlineData("moderation_blocked: sexual content", true)]
    [InlineData("safety_violations=[violence]", false)]
    [InlineData("sexual", false)]
    [InlineData(null, false)]
    public void IsSexual_CarrotModerationRule(string? detail, bool sexual) => Assert.Equal(sexual, SfxCodexImage.IsSexual(detail));

    [Fact]
    public void FailureDetail_LastFailureLineOfTheLog()
    {
        Assert.Null(SfxCodexImage.FailureDetail(["starting", "ready"]));
        // 보통 줄은 실패 글부터, 여럿이면 마지막 줄
        Assert.Equal("image generation failed: second", SfxCodexImage.FailureDetail(["a image generation failed: first", "b image generation failed: second", "done"]));
        // JSON 로그는 fields.error
        Assert.Equal("blocked: safety_violations=[sexual]",
            SfxCodexImage.FailureDetail(["{\"level\":\"ERROR\",\"message\":\"image generation failed: see error\",\"fields\":{\"error\":\"blocked: safety_violations=[sexual]\"}}"]));
    }
}
