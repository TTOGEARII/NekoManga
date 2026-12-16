using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Codex;

/// <summary>띄운 codex 프로세스 (시험은 가짜로 바꿔 끼움)</summary>
public interface ICodexProcess : IAsyncDisposable
{
    /// <summary>서버 stdout</summary>
    Stream StdOut { get; }
    /// <summary>서버 stdin (닫으면 서버가 하던 일을 마치고 끝남)</summary>
    Stream StdIn { get; }
    /// <summary>끝나면 종료 코드</summary>
    Task<int> Exited { get; }
    /// <summary>stderr 끝 줄들 (최근 24줄, 줄마다 2,000자)</summary>
    IReadOnlyList<string> StderrTail { get; }
    /// <summary>프로세스 트리째 끔</summary>
    void Kill();
}

/// <summary>서버를 띄우는 데 쓸 것</summary>
/// <param name="CodexHome">로그인 자리 (CODEX_HOME)</param>
/// <param name="ExePath">codex.exe (영수증 확인을 마친 것)</param>
/// <param name="AppVersion">clientInfo.version</param>
/// <param name="Image">그림 도구를 켜는 꼴</param>
public sealed record CodexStart(string CodexHome, string ExePath, string AppVersion, CodexImageMode Image = CodexImageMode.None);

/// <summary>Codex app-server 한 번 (일 하나에 하나 — Carrot처럼): 문 잡기 → 띄우기 → initialize → initialized, 끝나면 stdin 닫기 → 기다림 → 끄기</summary>
public sealed class CodexServer : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<CodexServer, byte> Live = new();
    private static readonly TimeSpan InitTimeout = TimeSpan.FromSeconds(30);

    /// <summary>시험용: 프로세스 띄우기 (시작·일 폴더 → 프로세스)</summary>
    internal static Func<CodexStart, string, ICodexProcess>? ProcessOverride;
    /// <summary>시험용: 일 폴더를 만들 곳 (null이면 WorkFolders.Root)</summary>
    internal static string? WorkRootOverride;
    /// <summary>stdin을 닫은 뒤 끝나기를 기다리는 시간 (갱신 중인 토큰을 잃지 않게)</summary>
    internal static TimeSpan StopWait = TimeSpan.FromSeconds(30);

    private readonly ICodexProcess _proc;
    private readonly IAsyncDisposable _gate;
    private readonly string _work;
    private int _stopping, _killed;

    /// <summary>요청·알림 통로</summary>
    public CodexRpc Rpc { get; }

    /// <summary>이 서버의 일 폴더 (스레드의 cwd — 끌 때 지움)</summary>
    public string WorkDir => _work;

    /// <summary>서버 로그(stderr)의 끝 줄들</summary>
    internal IReadOnlyList<string> StderrTail => _proc.StderrTail;

    private CodexServer(ICodexProcess proc, IAsyncDisposable gate, string work)
    {
        _proc = proc;
        _gate = gate;
        _work = work;
        Rpc = new CodexRpc(proc.StdOut, proc.StdIn);
        // 끄는 중이 아닌데 끝나면 기다리던 요청을 그 까닭으로 끝냄
        _ = proc.Exited.ContinueWith(t =>
        {
            if (Volatile.Read(ref _stopping) != 0 || Volatile.Read(ref _killed) != 0) return;
            int code = t.IsCompletedSuccessfully ? t.Result : -1;
            Rpc.Fail(new CodexException(Loc.F($"Codex가 예기치 않게 끝났다냥 (종료 코드 {code}).")));
        }, TaskScheduler.Default);
    }

    /// <summary>문을 잡고 서버를 띄워 인사까지 마침</summary>
    /// <param name="waitForGate">이 앱의 다른 Codex 일이 끝나길 기다릴지 (false면 바로 CodexBusyException)</param>
    /// <returns>쓸 서버 (다 쓰면 DisposeAsync)</returns>
    /// <exception cref="CodexBusyException">다른 NekoManga 창이 쓰는 중 (기다리지 않으면 이 앱의 다른 일도)</exception>
    /// <exception cref="CodexException">띄우기·인사 실패</exception>
    public static async Task<CodexServer> StartAsync(CodexStart start, CancellationToken ct, bool waitForGate = true)
    {
        var gate = await CodexGate.EnterAsync(start.CodexHome, ct, waitForGate);
        CodexServer? server = null;
        try
        {
            var work = CodexLaunch.NewWorkDir(WorkRootOverride);
            ICodexProcess proc;
            try { proc = ProcessOverride?.Invoke(start, work) ?? RealCodexProcess.Start(start, work); }
            catch (Exception ex) when (ex is Win32Exception or IOException)
            {
                TryDelete(work);
                throw new CodexException(Loc.F($"Codex를 띄우지 못했다냥: {ex.Message}"), inner: ex);
            }
            server = new CodexServer(proc, gate, work);
            var hello = new JsonObject
            {
                ["clientInfo"] = new JsonObject { ["name"] = "neko_manga", ["title"] = "NekoManga", ["version"] = start.AppVersion },
                ["capabilities"] = new JsonObject { ["experimentalApi"] = false, ["requestAttestation"] = false },
            };
            await server.Rpc.RequestAsync("initialize", hello, InitTimeout, ct);
            await server.Rpc.NotifyAsync("initialized", null);
            Live[server] = 0;
            return server;
        }
        catch
        {
            // 인사까지 못 갔으면 바로 끄고 문을 놓음
            if (server != null)
            {
                server.KillNow();
                await server.DisposeAsync();
            }
            else await gate.DisposeAsync();
            throw;
        }
    }

    /// <summary>바로 끔 (로그인 취소 — Carrot처럼 오류 글 없이, 한 번만) — 정리는 DisposeAsync</summary>
    public void KillNow()
    {
        if (Interlocked.Exchange(ref _killed, 1) != 0) return;
        try { _proc.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }

    /// <summary>stdin을 닫고 끝나기를 기다린 뒤(넘으면 끔) 일 폴더를 지우고 문을 놓음</summary>
    public async ValueTask DisposeAsync()
    {
        if (!BeginStop()) return;
        if (await Task.WhenAny(_proc.Exited, Task.Delay(StopWait)) != _proc.Exited) KillNow();
        await FinishAsync();
    }

    /// <summary>앱이 끝날 때: 살아 있는 서버의 stdin을 닫고 잠깐 기다린 뒤 남은 것은 끔 (ProcessExit·치명 오류·삭제)</summary>
    /// <param name="wait">기다릴 시간, null이면 2초</param>
    public static void AppExiting(TimeSpan? wait = null)
    {
        var all = Live.Keys.Where(s => s.BeginStop()).ToList();
        if (all.Count == 0) return;
        try { Task.WhenAll(all.Select(s => (Task)s._proc.Exited)).Wait(wait ?? TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
        foreach (var s in all)
        {
            if (!s._proc.Exited.IsCompleted) s.KillNow();
            try { s.FinishAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }

    /// <summary>끄기 시작: 새 요청을 막고 stdin을 닫음</summary>
    /// <returns>이번에 시작했으면 true (이미 끄는 중이면 false)</returns>
    private bool BeginStop()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return false;
        Live.TryRemove(this, out _);
        _ = Rpc.DisposeAsync();
        try { _proc.StdIn.Dispose(); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        return true;
    }

    private async Task FinishAsync()
    {
        await _proc.DisposeAsync();
        TryDelete(_work);
        await _gate.DisposeAsync();
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 남으면 7일 청소가 지움
    }
}

/// <summary>진짜 codex.exe 프로세스</summary>
internal sealed class RealCodexProcess : ICodexProcess
{
    private const int TailLines = 24, TailChars = 2000;
    private readonly Process _p;
    private readonly LinkedList<string> _tail = new();

    private RealCodexProcess(Process p)
    {
        _p = p;
        Exited = WaitAsync(p);
    }

    public Task<int> Exited { get; }
    public Stream StdOut => _p.StandardOutput.BaseStream;
    public Stream StdIn => _p.StandardInput.BaseStream;

    public IReadOnlyList<string> StderrTail
    {
        get { lock (_tail) return [.. _tail]; }
    }

    /// <summary>창 없이 인자·환경을 넣어 띄움 (stdio는 UTF-8 BOM 없음)</summary>
    public static RealCodexProcess Start(CodexStart s, string work)
    {
        var utf8 = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(s.ExePath)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8, StandardErrorEncoding = utf8,
        };
        foreach (var a in CodexLaunch.Args(work, s.Image)) psi.ArgumentList.Add(a);
        CodexLaunch.Env(psi.Environment, s.CodexHome);
        var p = Process.Start(psi) ?? throw new IOException(Loc.T("Codex를 띄우지 못했다냥."));
        var r = new RealCodexProcess(p);
        p.ErrorDataReceived += (_, e) => r.AddTail(e.Data);
        p.BeginErrorReadLine();
        return r;
    }

    public void Kill()
    {
        try { _p.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }   // 이미 끝났음
    }

    public ValueTask DisposeAsync()
    {
        _p.Dispose();
        return ValueTask.CompletedTask;
    }

    private static async Task<int> WaitAsync(Process p)
    {
        await p.WaitForExitAsync();
        return p.ExitCode;
    }

    private void AddTail(string? line)
    {
        if (line == null) return;
        lock (_tail)
        {
            _tail.AddLast(line.Length > TailChars ? line[..TailChars] : line);
            while (_tail.Count > TailLines) _tail.RemoveFirst();
        }
    }
}
