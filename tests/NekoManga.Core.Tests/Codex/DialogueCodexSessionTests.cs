using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests.Codex;

/// <summary>대사 턴 — 우리 시스템 글·쪽 그림(JPEG)·답 꼴로 한 턴을 묻고 마지막 답을 돌려줌 (가짜 app-server)</summary>
[Collection(EnvCollection.Name)]
public class DialogueCodexSessionTests : IDisposable
{
    private const string ChatGpt = "{\"account\":{\"type\":\"chatgpt\",\"email\":\"neko@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}";
    private const string ModelList = "{\"data\":[{\"id\":\"gpt-5.6-sol\",\"model\":\"gpt-5.6-sol\",\"displayName\":\"GPT-5.6-Sol\",\"hidden\":false}],\"nextCursor\":null}";
    private const string Developer = "Process only the supplied text and images. Do not inspect files, call tools, browse, or modify the environment. Return only the requested final answer.";

    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly FakeCodexServer _server = new();
    private readonly Queue<JsonObject> _turns = new();   // 턴마다 turn 객체 (id 빼고)
    private int _threads, _downloads;

    public DialogueCodexSessionTests()
    {
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", null);
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _dir.At("home"));
        CodexServer.WorkRootOverride = _dir.At("work");
        CodexServer.ProcessOverride = (_, _) =>
        {
            var p = new FakeCodexProcess();
            _ = _server.RunAsync(p);
            return p;
        };
        CodexCli.FreeSpaceOverride = _ => long.MaxValue;
        CodexCli.DownloadOverride = (dest, _, _) =>
        {
            _downloads++;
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

    /// <summary>turn/start에 답하고 정해 둔 turn으로 turn/completed를 보냄</summary>
    private async Task<string?> TurnAsync(JsonElement msg, FakeCodexPipe pipe)
    {
        var thread = msg.GetProperty("params").GetProperty("threadId").GetString()!;
        var turnId = "tu-" + thread;
        JsonObject turn;
        lock (_turns) turn = _turns.Dequeue();
        turn["id"] = turnId;
        await pipe.SendAsync(new JsonObject { ["id"] = JsonNode.Parse(msg.GetProperty("id").GetRawText()), ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = turnId } } }.ToJsonString());
        await pipe.SendAsync(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = thread, ["turn"] = turn } }.ToJsonString());
        return null;
    }

    private void Script(JsonObject turn)
    {
        lock (_turns) _turns.Enqueue(turn);
    }

    private static JsonObject Answered(string text) =>
        new() { ["status"] = "completed", ["items"] = new JsonArray(new JsonObject { ["type"] = "agentMessage", ["id"] = "m", ["text"] = text, ["phase"] = "final_answer" }) };

    private AppSettings Settings(Action<AppSettings>? edit = null)
    {
        var s = new AppSettings { RuntimeRoot = _dir.At("rt") };
        edit?.Invoke(s);
        return s;
    }

    private JsonElement Params(string method) =>
        _server.Seen.Single(m => m.TryGetProperty("method", out var x) && x.GetString() == method).GetProperty("params");

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    private static DialogueTurn Turn(string effort = "low") =>
        new("우리 시스템 글", [0xFF, 0xD8, 0xFF, 0xD9], "그림 설명", "쪽의 글", new JsonObject { ["type"] = "object" }, effort);

    [Fact]
    public async Task AskDialogue_SendsOurSystemTextTheJpegAndTheSchema()
    {
        Script(Answered("{\"lines\":[]}"));
        await using var session = await SfxCodexSession.StartAsync(Settings(), Ct);

        string answer = await session.AskDialogueAsync(Turn(), Ct);

        Assert.Equal("{\"lines\":[]}", answer);
        var thread = Params("thread/start");
        Assert.Equal("우리 시스템 글", thread.GetProperty("baseInstructions").GetString());
        Assert.Equal(Developer, thread.GetProperty("developerInstructions").GetString());
        Assert.Equal(("gpt-5.6-sol", "never", "read-only", true),
            (thread.GetProperty("model").GetString(), thread.GetProperty("approvalPolicy").GetString(), thread.GetProperty("sandbox").GetString(), thread.GetProperty("ephemeral").GetBoolean()));
        var turn = Params("turn/start");
        Assert.Equal("th1", turn.GetProperty("threadId").GetString());
        var input = turn.GetProperty("input");
        Assert.Equal(3, input.GetArrayLength());
        Assert.Equal(("image", "data:image/jpeg;base64,/9j/2Q==", "original"),
            (input[0].GetProperty("type").GetString(), input[0].GetProperty("url").GetString(), input[0].GetProperty("detail").GetString()));
        Assert.Equal(("text", "그림 설명"), (input[1].GetProperty("type").GetString(), input[1].GetProperty("text").GetString()));
        Assert.Equal(("text", "쪽의 글"), (input[2].GetProperty("type").GetString(), input[2].GetProperty("text").GetString()));
        Assert.Equal("{\"type\":\"object\"}", turn.GetProperty("outputSchema").GetRawText());
        // 임시 스레드는 답을 받은 뒤 지움
        Assert.Equal("th1", Params("thread/delete").GetProperty("threadId").GetString());
    }

    [Theory]
    [InlineData("low", "high")]
    [InlineData("medium", "low")]
    public async Task AskDialogue_SendsTheTurnsOwnEffort_NotTheSoundEffectSetting(string asked, string setting)
    {
        // 설정의 추론 강도는 효과음·제목 것 — 대사 턴은 제 강도로 보냄
        Script(Answered("{}"));
        await using var session = await SfxCodexSession.StartAsync(Settings(s => s.SfxCodexEffort = setting), Ct);

        await session.AskDialogueAsync(Turn(asked), Ct);

        Assert.Equal(asked, Params("turn/start").GetProperty("effort").GetString());
    }

    [Fact]
    public async Task AskDialogue_UsageLimit_ThrowsItAsTheOtherTurnsDo()
    {
        Script(new JsonObject { ["status"] = "failed", ["error"] = new JsonObject { ["message"] = "You've hit your usage limit.", ["codexErrorInfo"] = "usageLimitExceeded" } });
        await using var session = await SfxCodexSession.StartAsync(Settings(), Ct);

        var ex = await Assert.ThrowsAsync<CodexException>(() => session.AskDialogueAsync(Turn(), Ct));

        Assert.True(ex.UsageLimit);
    }


    [Fact]
    public async Task AskDialogue_EmptyFinalAnswer_ThrowsMarkedAsEmpty()
    {
        // 빈 답은 거절로 다룰 수 있게 표시가 붙음 (끊김·시간 초과와 가름)
        Script(Answered("   "));
        await using var session = await SfxCodexSession.StartAsync(Settings(), Ct);

        var ex = await Assert.ThrowsAsync<CodexException>(() => session.AskDialogueAsync(Turn(), Ct));

        Assert.True(ex.EmptyAnswer);
        Assert.False(ex.UsageLimit);
    }

    [Fact]
    public async Task AskDialogue_TurnFailedForItsContent_TheMessageSaysItWasBlocked()
    {
        Script(new JsonObject { ["status"] = "failed", ["error"] = new JsonObject { ["message"] = "Your request was flagged as potentially violating our usage policy." } });
        await using var session = await SfxCodexSession.StartAsync(Settings(), Ct);

        var ex = await Assert.ThrowsAsync<CodexException>(() => session.AskDialogueAsync(Turn(), Ct));

        Assert.False(ex.EmptyAnswer);
        Assert.True(LlmRefusal.SaysBlocked(ex.Message));
    }


    [Fact]
    public async Task StartSession_CodexNotInstalled_ThrowsWithoutDownloadingOrLaunching()
    {
        // 대사 번역은 Codex를 몰래 받지 않음 (세션 시작은 없으면 받음)
        await Assert.ThrowsAsync<CodexException>(() => ChatGptTranslator.StartSessionAsync(Settings(), Ct));

        Assert.Equal(0, _downloads);
        Assert.Empty(_server.Seen);
    }

    [Fact]
    public async Task StartSession_CodexInstalled_OpensASessionThatAnswers()
    {
        var s = Settings();
        await (await SfxCodexSession.StartAsync(s, Ct)).DisposeAsync();   // 받아 둠
        Script(Answered("{\"lines\":[]}"));

        await using var session = await ChatGptTranslator.StartSessionAsync(s, Ct);

        Assert.Equal("{\"lines\":[]}", await session.AskDialogueAsync(Turn(), Ct));
        Assert.Equal(1, _downloads);
    }
}
