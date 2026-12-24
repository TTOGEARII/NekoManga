using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>제목·그림 속 글 Codex 번역 턴 — Carrot 영역 번역과 같은 thread/turn(답 꼴 없음·대상마다 한 번만 물음)·거절과 실패 나누기·가림·취소 (가짜 app-server)</summary>
[Collection(EnvCollection.Name)]
public class TextCodexSessionTests : IDisposable
{
    private const string ChatGpt = "{\"account\":{\"type\":\"chatgpt\",\"email\":\"neko@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}";
    private const string ModelList = "{\"data\":[{\"id\":\"gpt-5.6-sol\",\"model\":\"gpt-5.6-sol\",\"displayName\":\"GPT-5.6-Sol\",\"hidden\":false,\"defaultReasoningEffort\":\"low\",\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"low\"},{\"reasoningEffort\":\"medium\"}],\"isDefault\":true}],\"nextCursor\":null}";
    private const string Developer = "Process only the supplied text and images. Do not inspect files, call tools, browse, or modify the environment. Return only the requested final answer.";
    private const string JsonMissing = "Region response contract violation: JSON object missing.";
    private const string ContractViolation = "Region response contract violation: expected { \"item\": {...} } or { \"item\": null }.";
    private const string TimedOut = "Codex 답을 기다리다 시간을 넘겼다냥.";
    private static readonly SfxCodexContext Ctx = new([("魔王", "마왕")], [("아리", "존댓말")], [], "원문의 호칭과 경칭을 유지한다.");

    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly TimeSpan _turnTimeout = SfxCodexSession.TurnTimeout;
    private readonly FakeCodexServer _server = new();
    private readonly List<FakeCodexProcess> _procs = [];
    private readonly Queue<JsonObject?> _turns = new();   // 턴마다 turn 객체(id 빼고) — null이면 끝 알림을 안 보냄
    private readonly TaskCompletionSource _turnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _syncTurn;   // 턴 답 뒤에 맞춤 요청을 보냄 (멈춤 시험 — 클라이언트가 턴 id를 받은 뒤에 멈추려고)
    private int _threads;

    public TextCodexSessionTests()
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
        SfxCodexSession.TurnTimeout = _turnTimeout;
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
        JsonObject? turn;
        lock (_turns) turn = _turns.Dequeue();
        var answer = new JsonObject { ["id"] = JsonNode.Parse(msg.GetProperty("id").GetRawText()), ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = turnId } } }.ToJsonString();
        string? done = null;
        if (turn != null)
        {
            turn["id"] = turnId;
            done = new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = thread, ["turn"] = turn } }.ToJsonString();
        }
        await pipe.SendAsync(answer);
        if (_syncTurn) await pipe.SendSyncAsync();
        _turnStarted.TrySetResult();
        if (done != null) await pipe.SendAsync(done);
        return null;
    }

    private void Script(params JsonObject?[] turns)
    {
        lock (_turns) foreach (var t in turns) _turns.Enqueue(t);
    }

    private static JsonObject Turn(params JsonObject[] items) => new() { ["status"] = "completed", ["items"] = new JsonArray(items) };
    private static JsonObject Msg(string text, string? phase = "final_answer") => new() { ["type"] = "agentMessage", ["id"] = "m", ["text"] = text, ["phase"] = phase };
    private static JsonObject Failed(string status, JsonObject? error) => new() { ["status"] = status, ["error"] = error };

    /// <summary>영역 번역 답 — 항목 하나 (보낸 그림 120×30 안의 자리)</summary>
    private static string Region(string jp = "魔王城", string ko = "마왕성", string role = "ordinary") =>
        "{\"item\":" + JsonSerializer.Serialize(new { type = "nonsolid", textRole = role, x1 = 10, y1 = 5, x2 = 110, y2 = 25, direction = "horizontal", angle = 0, fontSize = 20, confidence = 0.9, jp, ko }) + "}";

    private AppSettings Settings(Action<AppSettings>? edit = null)
    {
        var s = new AppSettings { RuntimeRoot = _dir.At("rt") };
        edit?.Invoke(s);
        return s;
    }

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    /// <summary>쪽 200×100 (흰색, draw로 칠함)</summary>
    private SfxCodexPage Page(Action<Mat>? draw = null)
    {
        var path = _dir.At("page.png");
        using var m = new Mat(100, 200, MatType.CV_8UC3, Scalar.White);
        draw?.Invoke(m);
        Assert.True(ImgIo.Write(path, m));
        return new SfxCodexPage(path, "001.png", 0, Ctx);
    }

    // 쪽 200×100에서 (100,100,600,300)/1000 → 조각 (20,10,120,30) — 줄이지 않은 크기, 글자 읽기 힌트 하나가 조각 안
    private static TextCodexTarget Target(string id = "T001") =>
        new(id, "제목", new SfxBox(100, 100, 600, 300), [new TextOcrHint(new Rect(30, 15, 60, 12), "魔王城")]);

    private IEnumerable<JsonElement> Requests(string method) =>
        _server.Seen.Where(m => m.TryGetProperty("method", out var x) && x.GetString() == method).Select(m => m.GetProperty("params"));

    private static async Task Until(Func<bool> cond)
    {
        for (int i = 0; i < 300 && !cond(); i++) await Task.Delay(50);
        Assert.True(cond());
    }

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    /// <summary>입력 그림 항목의 PNG 바이트</summary>
    private static byte[] Payload(JsonElement image) => Convert.FromBase64String(Text(image, "url")["data:image/png;base64,".Length..]);

    /// <summary>시험이 쓰는 쪽과 대상으로 지은 보낼 그림</summary>
    private static TextCodexImageSet ImagesOf(SfxCodexPage page, TextCodexTarget t)
    {
        using var mat = ImgIo.Read(page.ImagePath);
        return TextCodexImages.Build(mat, t.Box);
    }

    [Fact]
    public async Task TranslateTexts_SendsRegionTurn()
    {
        Script(Turn(Msg(Region())));
        await using var s = await SfxCodexSession.StartAsync(Settings(x => x.SfxCodexEffort = "medium"), Ct);
        var page = Page();
        var r = await s.TranslateTextsAsync(page, [Target()], Ct);

        var images = ImagesOf(page, Target());
        var (id, item) = Assert.Single(r.Items);
        Assert.Equal("T001", id);
        Assert.Equal(("魔王城", "마왕성"), (item.Source, item.Translation));
        Assert.Equal(TextCodexResult.Read(Region(), images, "ko").Item, item);
        Assert.Empty(r.Misses);
        Assert.Empty(r.Warnings);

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
        // 영역 번역은 답 꼴을 안 붙임 (Carrot)
        Assert.False(turn.TryGetProperty("outputSchema", out _));
        var input = turn.GetProperty("input").EnumerateArray().ToList();
        Assert.Equal(["image", "text", "image", "text", "text"], input.Select(i => Text(i, "type")));
        foreach (var image in new[] { input[0], input[2] })
        {
            Assert.StartsWith("data:image/png;base64,", Text(image, "url"));
            Assert.Equal("original", Text(image, "detail"));
        }
        foreach (var text in new[] { input[1], input[3], input[4] }) Assert.Equal(0, text.GetProperty("text_elements").GetArrayLength());
        // 그림 1은 조각, 그림 2는 쪽
        Assert.Equal(images.CropPng, Payload(input[0]));
        Assert.Equal(images.PagePng, Payload(input[2]));
        Assert.Equal(TextCodexPrompt.Image1Note(images), Text(input[1], "text"));
        Assert.Equal(TextCodexPrompt.Image2Note(images), Text(input[3], "text"));
        var user = Text(input[4], "text");
        Assert.Equal(TextCodexPrompt.UserPrompt(Target(), images, Ctx, "ja", "ko"), user);
        Assert.Contains("hint 1: box:", user);

        await Until(() => Requests("thread/delete").Any());
        Assert.Equal("th1", Text(Requests("thread/delete").Single(), "threadId"));
    }

    [Fact]
    public async Task TranslateTexts_ChineseBook_AsksWithoutAFixedSourceLanguage()
    {
        // 일본어가 아닌 책의 제목·글은 표시가 없어도 언어를 못 박지 않고 물음 (번역판에 남은 일본어 로고), 번역 언어는 설정 그대로
        Script(Turn(Msg(Region(ko: "Demon Castle"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(x => { x.TranslateSource = "zh"; x.TranslateTarget = "en"; }), Ct);
        var page = Page();
        var r = await s.TranslateTextsAsync(page, [Target()], Ct);

        Assert.Equal("Demon Castle", Assert.Single(r.Items).Item.Translation);
        var system = Text(Requests("thread/start").Single(), "baseInstructions");
        Assert.Equal(SfxCodexPrompt.SystemPrompt("auto", "en"), system);
        Assert.Contains(SfxCodexPrompt.AutoSourceLine, system);
        Assert.Equal(TextCodexPrompt.UserPrompt(Target(), ImagesOf(page, Target()), Ctx, "auto", "en"), Text(Requests("turn/start").Single().GetProperty("input")[4], "text"));
    }

    [Fact]
    public async Task TranslateTexts_AutoSourceTarget_AsksWithoutAFixedSourceLanguage()
    {
        // 일본어 책에서 원문 언어가 아닌 글은 언어를 못 박지 않고 물음 — 다른 대상은 일본어 그대로
        Script(Turn(Msg(Region(ko: "예"))), Turn(Msg(Region(ko: "마왕성"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var page = Page();
        var auto = Target() with { RegionId = "T009", AutoSource = true };
        var r = await s.TranslateTextsAsync(page, [auto, Target()], Ct);

        Assert.Equal(2, r.Items.Count);
        var threads = Requests("thread/start").ToList();
        var turns = Requests("turn/start").ToList();
        Assert.Equal(SfxCodexPrompt.SystemPrompt("auto", "ko"), Text(threads[0], "baseInstructions"));
        Assert.Equal(TextCodexPrompt.UserPrompt(auto, ImagesOf(page, auto), Ctx, "auto", "ko"), Text(turns[0].GetProperty("input")[4], "text"));
        Assert.Contains(SfxCodexPrompt.AutoSourceLine, Text(threads[0], "baseInstructions"));
        Assert.Equal(SfxCodexPrompt.SystemPrompt("ja", "ko"), Text(threads[1], "baseInstructions"));
        Assert.Equal(TextCodexPrompt.UserPrompt(Target(), ImagesOf(page, Target()), Ctx, "ja", "ko"), Text(turns[1].GetProperty("input")[4], "text"));
    }

    [Fact]
    public async Task TranslateTexts_JapaneseTarget_SkipsKanaCheck()
    {
        // 원문이 일본어가 아니고 번역이 일본어면 가나가 남은 게 아니라 번역 — 원문 언어로 검사하면 거절됨
        Script(Turn(Msg(Region(jp: "Demon Castle", ko: "魔王城のドン"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(x => { x.TranslateSource = "en"; x.TranslateTarget = "ja"; }), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Equal("魔王城のドン", Assert.Single(r.Items).Item.Translation);
        Assert.Empty(r.Misses);
    }

    [Fact]
    public async Task TranslateTexts_NullItem_IsRefusedMiss()
    {
        Script(Turn(Msg("{\"item\":null}")));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal([new TextCodexMiss("T001", true, "ChatGPT가 읽을 글이 없다고 답했다냥.")], r.Misses);
        Assert.Equal(["001.png / T001: ChatGPT가 읽을 글이 없다고 답했다냥."], r.Warnings);
        // 대상마다 한 번만 물음 — 거절을 다시 묻지 않음
        Assert.Single(Requests("turn/start"));
    }

    [Theory]
    [InlineData("모르겠다냥", JsonMissing)]
    [InlineData("{\"items\":[]}", ContractViolation)]
    [InlineData("{\"item\":{\"type\":\"nonsolid\",\"x1\":1,\"y1\":1,\"x2\":9,\"y2\":9}}", "Region response contract violation: item object is incomplete.")]
    public async Task TranslateTexts_BrokenAnswer_IsRefusedMiss(string answer, string reason)
    {
        Script(Turn(Msg(answer)));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal([new TextCodexMiss("T001", true, reason)], r.Misses);
        Assert.Equal(["001.png / T001: " + reason], r.Warnings);
        Assert.Single(Requests("turn/start"));
    }

    [Fact]
    public async Task TranslateTexts_KanaLeftInKoreanTarget_IsRefusedMiss()
    {
        Script(Turn(Msg(Region(ko: "ドンドン"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal([new TextCodexMiss("T001", true, "번역에 가나·한자가 너무 많이 남았다냥.")], r.Misses);
    }

    [Fact]
    public async Task TranslateTexts_EmptySource_IsRefusedMiss()
    {
        Script(Turn(Msg(Region(jp: "  "))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal([new TextCodexMiss("T001", true, "ChatGPT가 원문 없이 번역만 답했다냥.")], r.Misses);
    }

    [Fact]
    public async Task TranslateTexts_NonTextRole_IsRefusedMiss()
    {
        Script(Turn(Msg(Region(role: "decoration"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal([new TextCodexMiss("T001", true, "ChatGPT가 글이 아니라고 답했다냥.")], r.Misses);
    }

    [Fact]
    public async Task TranslateTexts_Timeout_IsPlainMiss()
    {
        SfxCodexSession.TurnTimeout = TimeSpan.FromMilliseconds(700);
        Script((JsonObject?)null);
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        // 시간 초과는 거절이 아니라 다시 보낼 수 있는 실패
        Assert.Equal([new TextCodexMiss("T001", false, TimedOut)], r.Misses);
        Assert.Equal(["001.png / T001: " + TimedOut], r.Warnings);
        // 끝나지 않은 턴의 임시 스레드는 지움
        await Until(() => Requests("thread/delete").Any());
        Assert.Equal("th1", Text(Requests("thread/delete").Single(), "threadId"));
    }

    [Fact]
    public async Task TranslateTexts_TurnFailed_IsPlainMissAndContinues()
    {
        Script(Failed("failed", new JsonObject { ["message"] = "{\"error\":{\"message\":\"model overloaded\",\"type\":\"server_error\"}}" }), Turn(Msg(Region(ko: "넓은 성"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target("T001"), Target("T002")], Ct);

        Assert.Equal([new TextCodexMiss("T001", false, "Codex 요청이 실패했다냥: model overloaded")], r.Misses);
        Assert.Equal(["T002"], r.Items.Select(i => i.RegionId));
        Assert.Equal(2, Requests("thread/start").Count());
    }

    [Fact]
    public async Task TranslateTexts_EmptyAnswer_IsPlainMiss()
    {
        Script(Turn(Msg("   ")));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target()], Ct);

        Assert.Empty(r.Items);
        Assert.Equal([new TextCodexMiss("T001", false, "Codex가 빈 답을 돌려줬다냥.")], r.Misses);
    }

    [Fact]
    public async Task TranslateTexts_UsageLimit_Throws()
    {
        Script(Turn(Msg(Region())), Failed("failed", new JsonObject { ["codexErrorInfo"] = "usageLimitExceeded", ["message"] = "slow down" }));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var ex = await Assert.ThrowsAsync<CodexException>(() => s.TranslateTextsAsync(Page(), [Target("T001"), Target("T002"), Target("T003")], Ct));

        Assert.True(ex.UsageLimit);
        Assert.Contains("사용 한도", ex.Message);
        // 한도에 걸리면 남은 대상은 안 보냄
        Assert.Equal(2, Requests("turn/start").Count());
    }

    [Fact]
    public async Task TranslateTexts_Expired_ThrowsAuthExpired()
    {
        Script(Failed("failed", new JsonObject { ["message"] = "Your access token could not be refreshed because your refresh token has expired." }), Turn(Msg(Region())));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var ex = await Assert.ThrowsAsync<CodexException>(() => s.TranslateTextsAsync(Page(), [Target("T001"), Target("T002")], Ct));

        Assert.True(ex.AuthExpired);
        Assert.Equal(CodexAuth.ExpiredMessage, ex.Message);
        Assert.Single(Requests("turn/start"));
    }

    [Fact]
    public async Task TranslateTexts_MaskWhitensImages()
    {
        Script(Turn(Msg(Region())));
        // 쪽 전체를 회색으로 칠하고 조각 안의 한 자리를 가림
        var page = Page(m => m.SetTo(new Scalar(80, 80, 80))) with { Mask = [new SfxMaskStroke(SfxMask.Rectangle, [new(30, 15), new(60, 25)])] };
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        await s.TranslateTextsAsync(page, [Target()], Ct);

        var input = Requests("turn/start").Single().GetProperty("input").EnumerateArray().ToList();
        using var crop = Cv2.ImDecode(Payload(input[0]), ImreadModes.Unchanged);
        using var full = Cv2.ImDecode(Payload(input[2]), ImreadModes.Unchanged);
        // 조각은 쪽의 (20,10)에서 시작 — 가린 쪽 (35,20)은 흰색, 안 가린 자리는 그대로
        Assert.Equal(new Vec3b(255, 255, 255), crop.At<Vec3b>(10, 15));
        Assert.Equal(new Vec3b(80, 80, 80), crop.At<Vec3b>(20, 80));
        Assert.Equal(new Vec3b(255, 255, 255), full.At<Vec3b>(20, 35));
        Assert.Equal(new Vec3b(80, 80, 80), full.At<Vec3b>(40, 150));
    }


    // 가린 자리 (30,15)-(60,25)·한 픽셀 (120,35)에 걸치거나 사방 4px 안에 든 힌트는 글이 요청에 안 나감 — 4px 밖·먼 힌트·쪽 끝 힌트는 그대로, 가림이 없으면 다 그대로
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TranslateTexts_HintsTouchingTheMask_LeftOutOfTheRequest(bool masked)
    {
        Script(Turn(Msg(Region())));
        var page = Page();
        if (masked) page = page with { Mask = [new SfxMaskStroke(SfxMask.Rectangle, [new(30, 15), new(60, 25)]), new SfxMaskStroke(SfxMask.Rectangle, [new(120, 35), new(121, 36)])] };
        TextOcrHint over = new(new Rect(30, 15, 60, 12), "魔王城"), right3 = new(new Rect(63, 15, 20, 10), "近道"), below3 = new(new Rect(35, 28, 20, 8), "裏面"), pixel3 = new(new Rect(124, 31, 10, 4), "一点");
        TextOcrHint right4 = new(new Rect(64, 15, 20, 10), "外伝"), far = new(new Rect(100, 15, 30, 12), "城下町"), corner = new(new Rect(190, 92, 10, 8), "隅");
        var t = Target() with { Hints = [over, right3, below3, pixel3, right4, far, corner] };
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        await s.TranslateTextsAsync(page, [t], Ct);

        var user = Text(Requests("turn/start").Single().GetProperty("input")[4], "text");
        foreach (var gone in new[] { "魔王城", "近道", "裏面", "一点" }) Assert.Equal(!masked, user.Contains(gone));
        Assert.Contains("外伝", user);
        Assert.Contains("城下町", user);
        TextOcrHint[] kept = masked ? [right4, far, corner] : [over, right3, below3, pixel3, right4, far, corner];
        Assert.Equal(TextCodexPrompt.UserPrompt(t with { Hints = kept }, ImagesOf(page, t), Ctx, "ja", "ko"), user);
    }

    [Fact]
    public async Task TranslateTexts_MixedResults_KeepTargetOrder()
    {
        Script(Turn(Msg(Region(ko: "첫째"))), Turn(Msg("{\"item\":null}")), Turn(Msg(Region(ko: "셋째"))));
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [Target("T001"), Target("T002"), Target("T003")], Ct);

        Assert.Equal([("T001", "첫째"), ("T003", "셋째")], r.Items.Select(i => (i.RegionId, i.Item.Translation)));
        Assert.Equal(["T002"], r.Misses.Select(m => m.RegionId));
        Assert.Equal(3, Requests("thread/start").Count());
    }

    [Fact]
    public async Task TranslateTexts_NoTargets_SendsNothing()
    {
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        var r = await s.TranslateTextsAsync(Page(), [], Ct);

        Assert.Empty(r.Items);
        Assert.Empty(r.Misses);
        Assert.Empty(r.Warnings);
        Assert.Empty(Requests("thread/start"));
    }

    [Fact]
    public async Task TranslateTexts_AlreadyCancelled_StopsBeforeAnyWork()
    {
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        // 못 읽는 원고로 그림 짓기까지 안 가는지 봄 (갔으면 취소가 아니라 원고를 못 읽었다는 오류)
        var unreadable = new SfxCodexPage(_dir.At("none.png"), "x.png", 0, Ctx);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.TranslateTextsAsync(unreadable, [Target()], cts.Token));

        Assert.Empty(Requests("thread/start"));
    }

    [Fact]
    public async Task TranslateTexts_Cancel_InterruptsAndThrows()
    {
        Script((JsonObject?)null);
        _syncTurn = true;
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        using var cts = new CancellationTokenSource();
        var run = s.TranslateTextsAsync(Page(), [Target()], cts.Token);
        await _turnStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // 클라이언트가 턴 답을 받아 끝 알림을 기다리기 시작한 뒤에 취소 — 그 전이면 턴 id를 몰라 끊을 수 없음
        await Until(() => _server.Synced);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Until(() => Requests("turn/interrupt").Any());
        var interrupt = Requests("turn/interrupt").Single();
        Assert.Equal(("th1", "tu-th1"), (Text(interrupt, "threadId"), Text(interrupt, "turnId")));
    }

    [Fact]
    public async Task TranslateTexts_UnreadablePage_ThrowsBeforeSending()
    {
        var empty = _dir.At("empty.png");
        File.WriteAllBytes(empty, []);
        await using var s = await SfxCodexSession.StartAsync(Settings(), Ct);
        foreach (var path in new[] { empty, _dir.At("none.png") })
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => s.TranslateTextsAsync(new SfxCodexPage(path, "x.png", 0, Ctx), [Target()], Ct));
            Assert.Contains("원본 그림", ex.Message);
        }
        Assert.Empty(Requests("thread/start"));
    }

    /// <summary>제목·글 번역이 생기기 전의 대역 — 새 멤버를 안 구현해도 컴파일됨</summary>
    private sealed class OldTranslator : ISfxPageTranslator
    {
        public IReadOnlyList<string> StartWarnings => [];
        public Task<SfxCodexPageResult> TranslatePageAsync(SfxCodexPage page, IReadOnlyList<SfxCodexTarget> targets, CancellationToken ct) =>
            Task.FromResult(new SfxCodexPageResult([], [], []));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Interface_DefaultTranslateTexts_ThrowsNotSupported()
    {
        ISfxPageTranslator old = new OldTranslator();
        await Assert.ThrowsAsync<NotSupportedException>(() => old.TranslateTextsAsync(Page(), [Target()], Ct));
    }
}
