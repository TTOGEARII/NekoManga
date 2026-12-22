using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>Codex 계정 — 읽기·로그인·취소·로그아웃 (CodexAccount, Carrot codexAccountIpc 흐름)</summary>
[Collection(EnvCollection.Name)]
public class CodexAccountTests : IDisposable
{
    private const string ChatGpt = "{\"account\":{\"type\":\"chatgpt\",\"email\":\"neko@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}";
    private const string Model = "{\"id\":\"gpt-5.6-sol\",\"model\":\"gpt-5.6-sol\",\"displayName\":\"GPT-5.6-Sol\",\"hidden\":false,\"defaultReasoningEffort\":\"low\",\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"low\"},{\"reasoningEffort\":\"medium\"}],\"isDefault\":true}";
    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly FakeCodexServer _server = new();
    private readonly List<FakeCodexProcess> _procs = [];
    private readonly List<string> _opened = [];
    private readonly List<CodexLoginPhase> _phases = [];

    public CodexAccountTests()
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

    private AppSettings Settings => new() { RuntimeRoot = _dir.At("rt") };

    private CodexAccount Account() => new(Settings, url => { _opened.Add(url); return true; });

    private IProgress<CodexLoginProgress> Phases => new SyncProgress<CodexLoginProgress>(p => { lock (_phases) _phases.Add(p.Phase); });

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    private async Task InstallAsync() => await CodexCli.InstallAsync(_dir.At("rt"), new Progress<InstallProgress>(), Ct);

    private JsonElement Request(string method) => _server.Seen.Last(m => m.TryGetProperty("method", out var x) && x.GetString() == method);

    [Fact]
    public async Task Read_WithoutWaiting_WhileThisAppUsesCodex_IsBusyAtOnce()
    {
        await InstallAsync();
        await using var held = await CodexGate.EnterAsync(_dir.At("home"), Ct);

        var ex = await Assert.ThrowsAsync<CodexBusyException>(() => Account().ReadAsync(Ct, waitForGate: false)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("이 NekoManga", ex.Message);
        Assert.Empty(_procs);
    }

    [Fact]
    public async Task Read_Waiting_WhileThisAppUsesCodex_StopsOnCancel()
    {
        await InstallAsync();
        await using var held = await CodexGate.EnterAsync(_dir.At("home"), Ct);
        using var cts = new CancellationTokenSource();

        var read = Account().ReadAsync(cts.Token);
        await Task.Delay(200);
        Assert.False(read.IsCompleted);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_procs);
    }

    [Fact]
    public async Task Read_NotInstalled_DoesNotStart()
    {
        var s = await Account().ReadAsync(Ct);

        Assert.False(s.Installed);
        Assert.False(s.LoggedIn);
        Assert.Empty(_procs);
    }

    [Fact]
    public async Task Read_LoggedOut()
    {
        await InstallAsync();
        _server.On("account/read", "{\"account\":null,\"requiresOpenaiAuth\":true}");

        var s = await Account().ReadAsync(Ct);

        Assert.True(s.Installed);
        Assert.False(s.LoggedIn);
        Assert.False(Request("account/read").GetProperty("params").GetProperty("refreshToken").GetBoolean());   // 갱신 없이 읽음 (판정 R2)
        Assert.DoesNotContain("model/list", _server.Methods);
    }

    [Fact]
    public async Task Read_ChatGpt_WithEmailPlanAndModels()
    {
        await InstallAsync();
        _server.On("account/read", ChatGpt).On("model/list", (req, _) =>
        {
            var p = req.GetProperty("params");
            bool first = p.GetProperty("cursor").ValueKind == JsonValueKind.Null;
            Assert.Equal(100, p.GetProperty("limit").GetInt32());
            Assert.False(p.GetProperty("includeHidden").GetBoolean());
            return Task.FromResult<string?>(first
                ? "{\"data\":[" + Model + "],\"nextCursor\":\"c2\"}"
                : "{\"data\":[{\"id\":\"gpt-6-astra\",\"displayName\":\"GPT-6 Astra\",\"hidden\":false,\"defaultReasoningEffort\":\"high\",\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"high\"}],\"isDefault\":false},"
                  + "{\"id\":\"secret\",\"hidden\":true,\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"low\"}]}],\"nextCursor\":null}");
        });

        var s = await Account().ReadAsync(Ct);

        Assert.True(s.LoggedIn);
        Assert.Equal("neko@example.com", s.Email);
        Assert.Equal("plus", s.Plan);
        Assert.Equal(new[] { "gpt-5.6-sol", "gpt-6-astra" }, s.Models.Select(m => m.Id));
        Assert.Equal(2, _server.Methods.Count(m => m == "model/list"));
        Assert.Equal("c2", Request("model/list").GetProperty("params").GetProperty("cursor").GetString());
    }

    [Fact]
    public async Task Read_WithoutModels_LoggedInWithoutAskingForModels()
    {
        // 로그인만 보는 확인(작업 시작·🔊 창)은 모델 목록을 안 받음
        await InstallAsync();
        _server.On("account/read", ChatGpt).On("model/list", "{\"data\":[" + Model + "],\"nextCursor\":null}");

        var s = await Account().ReadAsync(Ct, withModels: false);

        Assert.True(s.LoggedIn);
        Assert.Equal("neko@example.com", s.Email);
        Assert.Empty(s.Models);
        Assert.Contains("account/read", _server.Methods);
        Assert.DoesNotContain("model/list", _server.Methods);
    }

    [Fact]
    public async Task Read_ExpiredError_LoggedOutWithMessage()
    {
        await InstallAsync();
        _server.On("account/read", "ERROR:Your access token could not be refreshed because your refresh token was revoked.");

        var s = await Account().ReadAsync(Ct);

        Assert.False(s.LoggedIn);
        Assert.Equal(CodexAuth.ExpiredMessage, s.AuthError);
    }

    [Fact]
    public async Task Read_SafetyNet_LoggedOutWithoutStarting()
    {
        await InstallAsync();
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _dir.At("settings.json"));
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", null);

        var s = await Account().ReadAsync(Ct);

        Assert.False(s.LoggedIn);
        Assert.Empty(_procs);
    }

    /// <summary>login/start: 완료 알림을 답보다 먼저 보낸 뒤 답함</summary>
    private Func<JsonElement, FakeCodexPipe, Task<string?>> LoginStart(string url, string? completed) => async (_, pipe) =>
    {
        if (completed != null) await pipe.SendAsync("{\"method\":\"account/login/completed\",\"params\":" + completed + "}");
        return "{\"type\":\"chatgpt\",\"loginId\":\"L1\",\"authUrl\":\"" + url + "\"}";
    };

    [Fact]
    public async Task Login_Success_OpensValidatedUrlAndReadsAgain()
    {
        await InstallAsync();
        _server.On("account/login/start", LoginStart("https://auth.openai.com/oauth/authorize?x=1", "{\"loginId\":\"L1\",\"success\":true,\"error\":null}"))
               .On("account/read", ChatGpt).On("model/list", "{\"data\":[" + Model + "],\"nextCursor\":null}");

        var s = await Account().LoginAsync(Phases, Ct);

        Assert.True(s.LoggedIn);
        Assert.Equal(new[] { "gpt-5.6-sol" }, s.Models.Select(m => m.Id));   // 로그인 뒤 카드가 모델 목록을 보임
        Assert.Equal(new[] { "https://auth.openai.com/oauth/authorize?x=1" }, _opened);
        var p = Request("account/login/start").GetProperty("params");
        Assert.Equal("chatgpt", p.GetProperty("type").GetString());
        Assert.True(p.GetProperty("useHostedLoginSuccessPage").GetBoolean());
        Assert.Equal("codex", p.GetProperty("appBrand").GetString());
        await Task.Delay(50);
        lock (_phases) Assert.Equal(new[] { CodexLoginPhase.OpeningBrowser, CodexLoginPhase.WaitingForUser }, _phases);
    }

    [Fact]
    public async Task Login_BadUrl_CancelsAndThrows()
    {
        await InstallAsync();
        _server.On("account/login/start", LoginStart("http://auth.openai.com/oauth", null));

        await Assert.ThrowsAsync<CodexException>(() => Account().LoginAsync(Phases, Ct));

        Assert.Empty(_opened);
        Assert.Equal("L1", Request("account/login/cancel").GetProperty("params").GetProperty("loginId").GetString());
    }

    [Fact]
    public async Task Login_Failed_SendsCancelAndThrows()
    {
        await InstallAsync();
        _server.On("account/login/start", LoginStart("https://chatgpt.com/auth", "{\"loginId\":\"L1\",\"success\":false,\"error\":\"denied by user\"}"));

        var ex = await Assert.ThrowsAsync<CodexException>(() => Account().LoginAsync(Phases, Ct));

        Assert.Equal("denied by user", ex.Message);
        Assert.Contains("account/login/cancel", _server.Methods);
    }

    [Fact]
    public async Task Login_Cancelled_KillsWithoutCancelRequest()
    {
        await InstallAsync();
        _server.On("account/login/start", LoginStart("https://chatgpt.com/auth", null));
        using var cts = new CancellationTokenSource();
        var account = new CodexAccount(Settings, url => { _opened.Add(url); cts.CancelAfter(100); return true; });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => account.LoginAsync(Phases, cts.Token));

        Assert.Single(_opened);
        Assert.DoesNotContain("account/login/cancel", _server.Methods);   // Carrot runtime-m3: 바로 끄고 글 없음
        Assert.Equal(1, _procs.Single().Kills);
        Assert.False(CodexGate.Busy);
    }

    [Fact]
    public async Task Login_NotInstalled_InstallsWithProgressFirst()
    {
        _server.On("account/login/start", LoginStart("https://chatgpt.com/auth", "{\"loginId\":\"L1\",\"success\":true}"))
               .On("account/read", ChatGpt).On("model/list", "{\"data\":[],\"nextCursor\":null}");
        CodexCli.DownloadOverride = (dest, progress, _) =>
        {
            progress.Report(new InstallProgress("codex-cli", "x", 50, 10, 20));
            CodexTestKit.WriteTgz(dest);
            return Task.CompletedTask;
        };

        var s = await Account().LoginAsync(Phases, Ct);

        Assert.True(s.LoggedIn);
        Assert.NotNull(CodexCli.FindExe(_dir.At("rt")));
        await Task.Delay(50);
        lock (_phases) Assert.Equal(CodexLoginPhase.Downloading, _phases[0]);
    }

    [Fact]
    public async Task Logout_ThenReadsAgain()
    {
        await InstallAsync();
        _server.On("account/read", "{\"account\":null,\"requiresOpenaiAuth\":true}");

        var s = await Account().LogoutAsync(Ct);

        Assert.False(s.LoggedIn);
        var methods = _server.Methods.ToList();
        Assert.True(methods.IndexOf("account/logout") < methods.IndexOf("account/read"));
    }
}
