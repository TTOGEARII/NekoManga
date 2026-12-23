using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests.Codex;

/// <summary>나누기 단계 — Carrot planCodexImageRegions를 돌려 지은 기준값(TestData/text-codex/plan.cases.json)과 같은지 (언제·요청 글·답 읽기)</summary>
public class SfxRegionPlanTests
{
    private const string Broken = "모양 나누기 답의 꼴이 틀렸다냥.";
    private const string Mismatch = "모양 나누기 답이 보낸 번역과 다르다냥.";

    private static readonly Lazy<JsonElement> Cases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "text-codex", "plan.cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    });

    private static List<object[]> Ids(string kind) => Cases.Value.GetProperty(kind).EnumerateArray().Select(c => new object[] { c.GetProperty("id").GetString()! }).ToList();
    public static IEnumerable<object[]> NeedsIds() => Ids("needs");
    public static IEnumerable<object[]> PromptIds() => Ids("prompt");
    public static IEnumerable<object[]> StyleIds() => Ids("style");

    /// <summary>입력: 갈래(needs·prompt·style)·사례 id / 반환: 그 기준값 줄</summary>
    internal static JsonElement Case(string kind, string id) => Cases.Value.GetProperty(kind).EnumerateArray().Single(c => c.GetProperty("id").GetString() == id);

    private static SfxBox Box(JsonElement b) => new(b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("w").GetDouble(), b.GetProperty("h").GetDouble());

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    [Theory]
    [MemberData(nameof(NeedsIds))]
    public void Needs_MatchesCarrot(string id)
    {
        var c = Case("needs", id);
        var crop = c.GetProperty("crop");
        Assert.Equal(c.GetProperty("needs").GetBoolean(), SfxRegionPlan.Needs(crop[0].GetInt32(), crop[1].GetInt32(), Box(c.GetProperty("box"))));
    }

    [Theory]
    [MemberData(nameof(PromptIds))]
    public void Prompt_MatchesCarrot(string id)
    {
        var c = Case("prompt", id);
        var input = c.GetProperty("input");
        var crop = input.GetProperty("crop");
        // 지시문은 상수라 앞에 둠 (xUnit2000)
        Assert.Equal(SfxRegionPlan.Instructions, Text(c.GetProperty("request"), "instructions"));
        Assert.Equal(Text(c, "prompt"), SfxRegionPlan.Prompt(crop[0].GetInt32(), crop[1].GetInt32(), Text(input, "parentId"), Text(input, "sourceText"),
            Text(input, "translatedText"), Box(input.GetProperty("box"))));
    }

    [Theory]
    [MemberData(nameof(StyleIds))]
    public void StyleOf_MatchesCarrot(string id)
    {
        var c = Case("style", id);
        var input = c.GetProperty("input");
        string answer = Text(input, "answer"), parent = Text(input, "parentId"), translated = Text(input, "translatedText");
        // Carrot이 던진 답은 그 블록만 실패 — 번역과 다르면 그 까닭, 나머지는 꼴 틀림
        if (c.TryGetProperty("errorKind", out var kind))
        {
            var ex = Assert.Throws<SfxDrawException>(() => SfxRegionPlan.StyleOf(answer, parent, translated));
            Assert.Equal(kind.GetString() == "plan" ? Mismatch : Broken, ex.Message);
            return;
        }
        var style = c.GetProperty("style");
        Assert.Equal(style.ValueKind == JsonValueKind.Null ? null : style.GetString(), SfxRegionPlan.StyleOf(answer, parent, translated));
    }

    [Theory]
    [InlineData(false)]   // 외톨이 서로게이트 글자가 답에 그대로
    [InlineData(true)]    // JSON 글 안의 외톨이 서로게이트 escape
    public void StyleOf_TextDotNetCannotDecode_Throws(bool escaped)
    {
        // JS는 읽지만 .NET은 못 푸는 글 — 꼴 틀림으로 둠 (그 블록은 설명 없이 그림)
        string lone = escaped ? "\\" + "ud800" : ((char)0xD800).ToString();
        string answer = "{\"regions\":[{\"parentRegionId\":\"T001\",\"sourceText\":\"\",\"translatedText\":\"로\",\"sourceBbox\":{\"x\":0,\"y\":0,\"w\":1000,\"h\":1000},"
            + "\"styleGroupId\":\"g\",\"styleDescription\":\"거친 붓" + lone + "\"}]}";
        var ex = Assert.Throws<SfxDrawException>(() => SfxRegionPlan.StyleOf(answer, "T001", "로"));
        Assert.Equal(Broken, ex.Message);
    }

    [Fact]
    public async Task Interface_DefaultInspect_ThrowsNotSupported()
    {
        ISfxImageClient old = new OldImages();
        await Assert.ThrowsAsync<NotSupportedException>(() => old.InspectAsync(SfxRegionPlan.Instructions, "plan", [1], Ct));
    }

    [Fact]
    public async Task Interface_DefaultInspectWithEffort_AsksWithoutIt()
    {
        // effort를 고르는 물음을 안 구현한 대역은 effort 없이 물은 답을 돌려줌
        ISfxImageClient plain = new PlainInspector();
        Assert.Equal("read|1", await plain.InspectAsync(SfxRegionPlan.Instructions, "read", [1], "high", Ct));
    }

    /// <summary>effort 없는 물음만 구현한 그림 대역</summary>
    private sealed class PlainInspector : ISfxImageClient
    {
        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct) => Task.FromResult(Array.Empty<byte>());
        public Task<string> InspectAsync(string instructions, string prompt, byte[] png, CancellationToken ct) => Task.FromResult($"{prompt}|{png.Length}");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>묻기를 안 구현한 그림 대역</summary>
    private sealed class OldImages : ISfxImageClient
    {
        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct) => Task.FromResult(Array.Empty<byte>());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ── 조각마다의 자리와 글 (긴 제목의 그림 지시문에 씀) ──

    private const string ThreeParts = "{\"regions\":["
        + "{\"parentRegionId\":\"T001\",\"sourceText\":\"#有料少女\",\"translatedText\":\"#유료 소녀 \",\"sourceBbox\":{\"x\":300,\"y\":0,\"w\":700,\"h\":830},\"styleGroupId\":\"main\",\"styleDescription\":\"네온 붓글씨\"},"
        + "{\"parentRegionId\":\"T001\",\"sourceText\":\"～付了钱～\",\"translatedText\":\"~돈을 내면~ \",\"sourceBbox\":{\"x\":40,\"y\":250,\"w\":160,\"h\":380},\"styleGroupId\":\"band\",\"styleDescription\":\"띠 위의 작은 글\"},"
        + "{\"parentRegionId\":\"T001\",\"sourceText\":\"【完全版】\",\"translatedText\":\"【완전판】\",\"sourceBbox\":{\"x\":600,\"y\":830,\"w\":300,\"h\":170},\"styleGroupId\":\"band\",\"styleDescription\":\"띠 위의 작은 글\"}]}";

    [Fact]
    public void Read_ReturnsThePartsInOrder_WithTheirBoxesAndTexts()
    {
        var plan = SfxRegionPlan.Read(ThreeParts, "T001", "#유료 소녀 ~돈을 내면~ 【완전판】");

        Assert.Null(plan.Style);   // 묶음이 둘이라 묶음 설명은 없음
        Assert.Equal(
        [
            ("#有料少女", "#유료 소녀 ", new SfxBox(300, 0, 700, 830)),
            ("～付了钱～", "~돈을 내면~ ", new SfxBox(40, 250, 160, 380)),
            ("【完全版】", "【완전판】", new SfxBox(600, 830, 300, 170)),
        ], plan.Parts.Select(p => (p.Source, p.Translated, p.Box)));
    }

    [Fact]
    public void Read_OneGroup_HasItsStyle_AndStyleOfIsThatStyle()
    {
        const string answer = "{\"regions\":["
            + "{\"parentRegionId\":\"T001\",\"sourceText\":\"タイ\",\"translatedText\":\"제\",\"sourceBbox\":{\"x\":0,\"y\":0,\"w\":500,\"h\":1000},\"styleGroupId\":\"g1\",\"styleDescription\":\"굵은 붓글씨\"},"
            + "{\"parentRegionId\":\"T001\",\"sourceText\":\"トル\",\"translatedText\":\"목\",\"sourceBbox\":{\"x\":500,\"y\":0,\"w\":500,\"h\":1000},\"styleGroupId\":\"g1\",\"styleDescription\":\"다른 설명\"}]}";

        var plan = SfxRegionPlan.Read(answer, "T001", "제목");

        Assert.Equal("굵은 붓글씨", plan.Style);   // 첫 조각의 설명
        Assert.Equal(2, plan.Parts.Count);
        Assert.Equal(plan.Style, SfxRegionPlan.StyleOf(answer, "T001", "제목"));
    }

    [Fact]
    public void Read_BadAnswers_ThrowLikeStyleOf()
    {
        Assert.Equal(Broken, Assert.Throws<SfxDrawException>(() => SfxRegionPlan.Read("not json", "T001", "제목")).Message);
        Assert.Equal(Mismatch, Assert.Throws<SfxDrawException>(() => SfxRegionPlan.Read(ThreeParts, "T001", "#유료 소녀")).Message);
    }
}

/// <summary>나누기 턴 — SfxCodexImage.InspectAsync가 그림 도구 없는 Carrot isolated 턴([그림, 글]·effort low·답 꼴 없음)으로 묻는지 (가짜 app-server)</summary>
[Collection(EnvCollection.Name)]
public class SfxRegionPlanInspectTests : IDisposable
{
    private const string Developer = "Process only the supplied text and images. Do not inspect files, call tools, browse, or modify the environment. Return only the requested final answer.";

    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly FakeCodexServer _server = new();
    private readonly TaskCompletionSource _turnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _syncTurn;   // 턴 답 뒤에 맞춤 요청을 보냄 (멈춤 시험 — 클라이언트가 턴 id를 받은 뒤에 멈추려고)

    public SfxRegionPlanInspectTests()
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
        _server.On("thread/start", "{\"thread\":{\"id\":\"th1\"}}");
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
        await pipe.SendAsync(new JsonObject { ["id"] = JsonNode.Parse(msg.GetProperty("id").GetRawText()), ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = "tu1" } } }.ToJsonString());
        if (_syncTurn) await pipe.SendSyncAsync();
        _turnStarted.TrySetResult();
        foreach (var n in notes) await pipe.SendAsync(n.ToJsonString());
        return null;
    });

    private static JsonObject Done(JsonObject turn)
    {
        turn["id"] = "tu1";
        return new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = "th1", ["turn"] = turn } };
    }

    /// <summary>그림 도구를 켠(Carrot) 서버로 지은 세션 — 인터페이스로 부름 (꼴이 어긋나면 기본 구현이 던짐)</summary>
    private async Task<ISfxImageClient> ClientAsync() =>
        SfxCodexImage.Over(await CodexServer.StartAsync(new CodexStart(_dir.At("home"), "codex.exe", "9.9.9", CodexImageMode.Carrot), Ct), _dir.At("home"), "gpt-5.6-sol", "medium", CodexImageMode.Carrot);

    private IEnumerable<JsonElement> Requests(string method) =>
        _server.Seen.Where(m => m.TryGetProperty("method", out var x) && x.GetString() == method).Select(m => m.GetProperty("params"));

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    private static async Task Until(Func<bool> cond)
    {
        for (int i = 0; i < 300 && !cond(); i++) await Task.Delay(50);
        Assert.True(cond());
    }

    [Fact]
    public async Task Inspect_RunsTextTurnWithImage()
    {
        const string Answer = "{\"regions\":[]}";
        // 그림 항목이 먼저 와도 기다리지 않고 턴 끝의 글 답을 받음
        OnTurn(
            new JsonObject
            {
                ["method"] = "item/completed",
                ["params"] = new JsonObject
                {
                    ["threadId"] = "th1", ["turnId"] = "tu1",
                    ["item"] = new JsonObject { ["type"] = "imageGeneration", ["id"] = "ig", ["status"] = "completed", ["result"] = Convert.ToBase64String(new byte[] { 1, 2, 3 }) },
                },
            },
            Done(new JsonObject { ["status"] = "completed", ["items"] = new JsonArray(new JsonObject { ["type"] = "agentMessage", ["id"] = "m", ["text"] = "  " + Answer + "\n", ["phase"] = "final_answer" }) }));
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 7, 7, 7];
        await using var client = await ClientAsync();

        Assert.Equal(Answer, await client.InspectAsync(SfxRegionPlan.Instructions, "plan this crop", png, Ct));

        // Carrot 나누기 요청(기준값)과 같은 지시문·effort·[그림(original), 글]
        var carrot = SfxRegionPlanTests.Case("prompt", "prompt-600x300").GetProperty("request");
        var thread = Requests("thread/start").Single();
        Assert.Equal("gpt-5.6-sol", Text(thread, "model"));
        Assert.StartsWith(_dir.At("work"), Text(thread, "cwd"));
        // Carrot isolated: 읽기 전용·지시문은 baseInstructions·그림 도구를 끈 config
        Assert.Equal(("never", "read-only", "none", "neko_manga"), (Text(thread, "approvalPolicy"), Text(thread, "sandbox"), Text(thread, "personality"), Text(thread, "serviceName")));
        Assert.True(thread.GetProperty("ephemeral").GetBoolean());
        Assert.Equal(Text(carrot, "instructions"), Text(thread, "baseInstructions"));
        Assert.Equal(Developer, Text(thread, "developerInstructions"));
        Assert.Equal(CodexLaunch.TurnConfig().ToJsonString(), JsonNode.Parse(thread.GetProperty("config").GetRawText())!.ToJsonString());

        var turn = Requests("turn/start").Single();
        Assert.Equal(("th1", "gpt-5.6-sol", Text(carrot, "effort")), (Text(turn, "threadId"), Text(turn, "model"), Text(turn, "effort")));
        Assert.False(turn.TryGetProperty("outputSchema", out _));
        var input = turn.GetProperty("input").EnumerateArray().ToList();
        var want = carrot.GetProperty("input").EnumerateArray().ToList();
        Assert.Equal(want.Select(i => Text(i, "type")), input.Select(i => Text(i, "type")));
        Assert.Equal(Text(want[0], "detail"), Text(input[0], "detail"));
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(png), Text(input[0], "url"));
        Assert.Equal("plan this crop", Text(input[1], "text"));
        Assert.Equal(0, input[1].GetProperty("text_elements").GetArrayLength());

        await Until(() => Requests("thread/delete").Any());
        Assert.Equal("th1", Text(Requests("thread/delete").Single(), "threadId"));
    }

    [Fact]
    public async Task Inspect_WithEffort_SendsThatEffort()
    {
        // 그린 글자 다시 읽기는 나누기(low)보다 높은 effort로 물음
        OnTurn(Done(new JsonObject { ["status"] = "completed", ["items"] = new JsonArray(new JsonObject { ["type"] = "agentMessage", ["id"] = "m", ["text"] = "ok", ["phase"] = "final_answer" }) }));
        await using var client = await ClientAsync();

        Assert.Equal("ok", await client.InspectAsync(SfxRegionPlan.Instructions, "read", [1], "high", Ct));

        Assert.Equal("high", Text(Requests("turn/start").Single(), "effort"));
    }

    [Fact]
    public async Task Inspect_TurnFailed_ThrowsCodexException()
    {
        OnTurn(Done(new JsonObject { ["status"] = "failed", ["error"] = new JsonObject { ["message"] = "model overloaded" } }));
        await using var client = await ClientAsync();

        var ex = await Assert.ThrowsAsync<CodexException>(() => client.InspectAsync(SfxRegionPlan.Instructions, "plan", [1], Ct));
        Assert.Contains("model overloaded", ex.Message);
    }


    [Fact]
    public async Task Inspect_Cancel_InterruptsTheTurn()
    {
        _syncTurn = true;
        OnTurn();
        await using var client = await ClientAsync();
        using var cts = new CancellationTokenSource();
        var run = client.InspectAsync(SfxRegionPlan.Instructions, "plan", [1], cts.Token);
        await _turnStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // 턴 답을 받아 끝 알림을 기다리기 시작한 뒤에 멈춤 — 그 전이면 턴 id를 몰라 끊을 수 없음
        await Until(() => _server.Synced);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Until(() => Requests("turn/interrupt").Any());
        var interrupt = Requests("turn/interrupt").Single();
        Assert.Equal(("th1", "tu1"), (Text(interrupt, "threadId"), Text(interrupt, "turnId")));
    }
}
