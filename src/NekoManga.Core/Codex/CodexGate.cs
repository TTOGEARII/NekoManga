namespace NekoManga.Core.Codex;

/// <summary>다른 NekoManga 창(또는 이 앱의 다른 일)이 같은 로그인 자리로 Codex를 쓰는 중</summary>
/// <param name="sameApp">이 앱 안의 다른 일이 쥐었으면 true</param>
public sealed class CodexBusyException(bool sameApp = false) : Exception(sameApp
    ? Loc.T("이 NekoManga에서 다른 Codex 일이 도는 중이다냥 — 그 일이 끝난 뒤 다시 해 줘냥.")
    : Loc.T("다른 NekoManga 창이 Codex를 쓰는 중이다냥 — 그 일이 끝난 뒤 다시 해 줘냥."));

/// <summary>한 로그인 자리(CODEX_HOME)엔 app-server를 하나만 — 갱신 토큰은 한 번 쓰면 끝이라 둘이 같이 갱신하면 로그인이 죽음</summary>
/// <remarks>프로세스 안은 차례로 기다리고, 다른 프로세스가 잠금 파일을 쥐었으면 기다리지 않고 CodexBusyException</remarks>
public static class CodexGate
{
    private const string LockName = "neko_manga.codex.lock";
    private static readonly SemaphoreSlim InProcess = new(1, 1);
    private static int _held;

    /// <summary>지금 누가 Codex를 쓰는 중인지 (이 프로세스 안)</summary>
    public static bool Busy => Volatile.Read(ref _held) > 0;

    /// <summary>문을 잡음 (놓을 때까지 다른 일은 기다림)</summary>
    /// <param name="codexHome">로그인 자리 (없으면 만듦)</param>
    /// <param name="wait">이 앱의 다른 일이 쥐었을 때 기다릴지 (false면 바로 CodexBusyException — 설정 카드의 읽기)</param>
    /// <returns>놓기 (DisposeAsync)</returns>
    /// <exception cref="CodexBusyException">다른 프로세스가 쥐고 있음, 또는 기다리지 않는데 이 앱이 쥐고 있음</exception>
    public static async Task<IAsyncDisposable> EnterAsync(string codexHome, CancellationToken ct, bool wait = true)
    {
        if (!wait)
        {
            if (!InProcess.Wait(0)) throw new CodexBusyException(sameApp: true);
        }
        else await InProcess.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(codexHome);
            FileStream file;
            try { file = new FileStream(Path.Combine(codexHome, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new CodexBusyException(); }
            Interlocked.Increment(ref _held);
            return new Held(file);
        }
        catch
        {
            InProcess.Release();
            throw;
        }
    }

    private sealed class Held(FileStream file) : IAsyncDisposable
    {
        private int _done;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return ValueTask.CompletedTask;
            file.Dispose();
            Interlocked.Decrement(ref _held);
            InProcess.Release();
            return ValueTask.CompletedTask;
        }
    }
}
