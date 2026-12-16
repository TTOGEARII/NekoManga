using System.Text.Json;
using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>가짜 codex 프로세스 — 메모리 파이프 + 종료·끄기 흉내</summary>
internal sealed class FakeCodexProcess : ICodexProcess
{
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeCodexPipe Pipe { get; } = new();
    public Stream StdOut => Pipe.ClientIn;
    public Stream StdIn => Pipe.ClientOut;
    public Task<int> Exited => _exit.Task;
    public IReadOnlyList<string> StderrTail { get; set; } = [];
    public int Kills { get; private set; }
    /// <summary>끄기 전에 stdin이 닫혔는지 (서버 쪽이 끝을 읽음)</summary>
    public bool StdinEnded { get; private set; }
    public bool StdinEndedBeforeKill { get; private set; }

    public void Kill()
    {
        Kills++;
        StdinEndedBeforeKill = StdinEnded;
        _exit.TrySetResult(-1);
        Pipe.CloseOutput();
    }

    public void Exit(int code) => _exit.TrySetResult(code);

    /// <summary>initialize에 답하고 initialized를 받은 뒤, stdin이 닫히면 exitOnEnd에 따라 끝남</summary>
    public async Task<(JsonElement Init, JsonElement Initialized)> ServeAsync(bool exitOnEnd = true)
    {
        var init = await Pipe.AnswerAsync("{\"userAgent\":\"x\"}");
        var initialized = await Pipe.ReadAsync();
        _ = Task.Run(async () =>
        {
            try { while (true) await Pipe.ReadLineAsync(60_000); }
            catch (EndOfStreamException) { StdinEnded = true; if (exitOnEnd) Exit(0); }
            catch { }
        });
        return (init, initialized);
    }

    public ValueTask DisposeAsync()
    {
        Pipe.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>Codex 서버 띄우기·인사·한 번에 하나·끄기 (CodexServer·CodexGate)</summary>
[Collection(EnvCollection.Name)]
public class CodexServerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly Queue<FakeCodexProcess> _procs = new();
    private readonly List<string> _workDirs = [];

    public CodexServerTests()
    {
        CodexServer.WorkRootOverride = _dir.At("work");
        CodexServer.ProcessOverride = (_, work) =>
        {
            _workDirs.Add(work);
            lock (_procs) return _procs.Dequeue();
        };
        CodexServer.StopWait = TimeSpan.FromSeconds(5);
    }

    public void Dispose()
    {
        CodexServer.AppExiting(TimeSpan.FromMilliseconds(100));
        CodexServer.ProcessOverride = null;
        CodexServer.WorkRootOverride = null;
        CodexServer.StopWait = TimeSpan.FromSeconds(30);
        _dir.Dispose();
    }

    private CodexStart Start => new(_dir.At("home"), "codex.exe", "9.9.9");

    /// <summary>10초 시한 — 문이 새면 멈추지 않고 실패로 끝나게</summary>
    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    private FakeCodexProcess Next()
    {
        var p = new FakeCodexProcess();
        lock (_procs) _procs.Enqueue(p);
        return p;
    }

    [Fact]
    public async Task Start_SendsInitializeThenInitialized()
    {
        var p = Next();
        var serve = p.ServeAsync();

        await using var server = await CodexServer.StartAsync(Start, Ct);
        var (init, initialized) = await serve;

        Assert.Equal("initialize", init.GetProperty("method").GetString());
        var info = init.GetProperty("params").GetProperty("clientInfo");
        Assert.Equal("neko_manga", info.GetProperty("name").GetString());
        Assert.Equal("NekoManga", info.GetProperty("title").GetString());
        Assert.Equal("9.9.9", info.GetProperty("version").GetString());
        var caps = init.GetProperty("params").GetProperty("capabilities");
        Assert.False(caps.GetProperty("experimentalApi").GetBoolean());
        Assert.False(caps.GetProperty("requestAttestation").GetBoolean());
        Assert.Equal("initialized", initialized.GetProperty("method").GetString());
        Assert.False(initialized.TryGetProperty("id", out _));
        Assert.True(Directory.Exists(_dir.At("home")));   // CODEX_HOME는 미리 있어야 함
    }

    [Fact]
    public async Task Start_SecondWaitsUntilFirstDisposed()
    {
        var a = Next();
        var serveA = a.ServeAsync();
        var first = await CodexServer.StartAsync(Start, Ct);
        await serveA;
        var b = Next();

        var second = CodexServer.StartAsync(Start, Ct);
        await Task.Delay(300);
        Assert.False(second.IsCompleted);
        Assert.True(CodexGate.Busy);
        var serveB = b.ServeAsync();
        await first.DisposeAsync();
        await using var s2 = await second;
        await serveB;

        Assert.True(a.StdinEnded);
    }

    [Fact]
    public async Task Start_LockHeldByOtherHandle_ThrowsBusy()
    {
        Directory.CreateDirectory(_dir.At("home"));
        using var other = new FileStream(Path.Combine(_dir.At("home"), "neko_manga.codex.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        await Assert.ThrowsAsync<CodexBusyException>(() => CodexServer.StartAsync(Start, Ct));
        Assert.False(CodexGate.Busy);
    }

    [Fact]
    public async Task Gate_HeldLock_BlocksOtherOpeners()
    {
        // 다른 프로세스가 공유를 허용하며 열어도 막혀야 함 (우리 쪽이 공유를 안 함)
        await using var held = await CodexGate.EnterAsync(_dir.At("home"), Ct);

        Assert.Throws<IOException>(() => new FileStream(Path.Combine(_dir.At("home"), "neko_manga.codex.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite));
    }

    [Fact]
    public async Task Dispose_ExitsOnStdinClose_NoKill()
    {
        var p = Next();
        var serve = p.ServeAsync(exitOnEnd: true);
        var server = await CodexServer.StartAsync(Start, Ct);
        await serve;

        await server.DisposeAsync();

        Assert.True(p.StdinEnded);
        Assert.Equal(0, p.Kills);
        Assert.False(CodexGate.Busy);
    }

    [Fact]
    public async Task Dispose_ClosesStdinBeforeKill_AndKillsOnlyAfterWait()
    {
        CodexServer.StopWait = TimeSpan.FromMilliseconds(300);
        var p = Next();
        var serve = p.ServeAsync(exitOnEnd: false);
        var server = await CodexServer.StartAsync(Start, Ct);
        await serve;

        var t = System.Diagnostics.Stopwatch.StartNew();
        await server.DisposeAsync();

        Assert.Equal(1, p.Kills);
        Assert.True(p.StdinEndedBeforeKill);
        Assert.True(t.ElapsedMilliseconds >= 250);
    }

    [Fact]
    public async Task KillNow_KillsAtOnce()
    {
        var p = Next();
        var serve = p.ServeAsync(exitOnEnd: false);
        await using var server = await CodexServer.StartAsync(Start, Ct);
        await serve;

        server.KillNow();

        Assert.Equal(1, p.Kills);
    }

    [Fact]
    public async Task UnexpectedExit_FailsPendingRequests()
    {
        var p = Next();
        var serve = p.ServeAsync(exitOnEnd: false);
        await using var server = await CodexServer.StartAsync(Start, Ct);
        await serve;

        var call = server.Rpc.RequestAsync("model/list", null, TimeSpan.FromSeconds(5), CancellationToken.None);
        p.Exit(3);

        var ex = await Assert.ThrowsAsync<CodexException>(() => call);
        Assert.Contains("3", ex.Message);
    }

    [Fact]
    public async Task AppExiting_StopsLiveServers()
    {
        var p = Next();
        var serve = p.ServeAsync(exitOnEnd: false);
        await CodexServer.StartAsync(Start, Ct);
        await serve;

        CodexServer.AppExiting(TimeSpan.FromMilliseconds(200));

        Assert.True(p.StdinEnded || p.Kills == 1);
        Assert.Equal(1, p.Kills);   // 짧게 기다린 뒤 끔
    }

    [Fact]
    public async Task Dispose_RemovesWorkDir()
    {
        var p = Next();
        var serve = p.ServeAsync();
        var server = await CodexServer.StartAsync(Start, Ct);
        await serve;
        Assert.True(Directory.Exists(_workDirs.Single()));

        await server.DisposeAsync();

        Assert.False(Directory.Exists(_workDirs.Single()));
    }

    [Fact]
    public async Task InitializeFails_ReleasesTheGate()
    {
        var p = Next();
        var serve = Task.Run(async () =>
        {
            var req = await p.Pipe.ReadAsync();
            await p.Pipe.SendAsync($"{{\"id\":{req.GetProperty("id").GetRawText()},\"error\":{{\"code\":-32600,\"message\":\"Already initialized\"}}}}");
        });

        await Assert.ThrowsAsync<CodexException>(() => CodexServer.StartAsync(Start, Ct));
        await serve;

        Assert.False(CodexGate.Busy);
        Assert.Equal(1, p.Kills);
    }
}
