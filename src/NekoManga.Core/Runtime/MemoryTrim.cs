namespace NekoManga.Core.Runtime;

/// <summary>큰 작업이 끝난 뒤 쓰고 남은 메모리를 운영체제에 돌려줌</summary>
/// <remarks>
/// .NET 수거는 할당이 있을 때만 돌고 보통 수거는 잡아 둔 힙을 안 놓음 → 작업이 끝나도 앱이 메모리를 쥐고 있어서 공격적 수거를 씀.
/// 도는 작업 중의 요청은 힙만 비웠다 다시 잡게 하니 작업이 끝날 때(Hold를 놓을 때) 한 번에 함. 수거는 화면 스레드 밖에서, 한 번에 하나만 돎.
/// </remarks>
public sealed class MemoryTrim
{
    /// <summary>앱이 쓰는 인스턴스 (실제 수거를 스레드풀에서 돌림). 시험은 가짜 수거·예약을 넣어 따로 만듦</summary>
    public static readonly MemoryTrim App = new(CollectNow, work => Task.Run(work));

    private readonly Action _collect;
    private readonly Action<Action> _schedule;
    private readonly object _lock = new();
    private int _holds;         // 도는 큰 작업 수
    private bool _waiting;      // 예약했고 아직 안 돎
    private bool _collecting;   // 수거가 도는 중
    private bool _again;        // 도는 사이 요청이 또 옴 → 끝나면 한 번 더

    /// <summary>수거와 예약 방식을 받아 만듦</summary>
    /// <param name="collect">실제 수거 동작</param>
    /// <param name="schedule">수거를 돌릴 곳에 일을 넘기는 동작</param>
    internal MemoryTrim(Action collect, Action<Action> schedule)
    {
        _collect = collect;
        _schedule = schedule;
    }

    /// <summary>큰 작업이 도는 동안 수거를 미루는 표시를 잡음</summary>
    /// <returns>놓으면(Dispose) 작업이 끝난 것. 마지막 작업이 놓을 때 수거함 (같은 손잡이를 여러 번 놓아도 한 번만 셈)</returns>
    public IDisposable Hold()
    {
        lock (_lock) _holds++;
        return new Handle(this);
    }

    /// <summary>메모리를 쓰던 것이 끝났다고 알림 (창을 닫음 등). 도는 작업이 없으면 지금 모으고, 있으면 그 작업이 끝날 때 모음</summary>
    public void Request()
    {
        lock (_lock)
        {
            if (_collecting) { _again = true; return; }   // 도는 중이면 끝난 뒤 한 번 더
            if (_waiting) return;   // 이미 예약됨
            _waiting = true;
        }
        _schedule(Run);
    }

    /// <summary>작업 하나가 끝남. 마지막 작업이면 수거를 요청함</summary>
    private void Release()
    {
        bool last;
        lock (_lock) last = --_holds == 0;
        if (last) Request();
    }

    /// <summary>예약된 수거를 돌림. 작업이 도는 중이면 안 하고, 도는 사이 요청이 또 오면 한 번 더 함</summary>
    private void Run()
    {
        lock (_lock)
        {
            _waiting = false;
            if (_holds > 0) return;   // 작업이 도는 중 → 그 작업이 끝날 때 함
            _collecting = true;
            _again = false;
        }
        while (true)
        {
            try { _collect(); }
            catch { /* 수거 실패는 무시 (끝난 작업을 오류로 만들지 않음) */ }
            lock (_lock)
            {
                // 한 번 더 돌지는 '돌고 있다'를 내리는 같은 잠금 안에서 정함 (밖에서 하면 그 틈의 요청이 수거를 하나 더 예약해 둘이 같이 돎)
                // 그사이 작업이 시작됐으면 더 안 돎
                if (_again && _holds == 0) { _again = false; continue; }
                _collecting = false;
                _again = false;
                return;
            }
        }
    }

    /// <summary>죽은 것을 지우고 잡아 둔 힙까지 놓음</summary>
    /// <remarks>종료자가 놓는 것(그림 버퍼를 쥔 네이티브 객체)을 기다린 뒤 한 번 더 수거해 그것들이 붙잡던 관리 객체까지 정리함</remarks>
    internal static void CollectNow()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>Hold가 돌려주는 핸들. 놓으면 작업 하나가 끝난 것</summary>
    private sealed class Handle(MemoryTrim owner) : IDisposable
    {
        private int _released;

        /// <summary>작업이 끝났다고 알림 (처음 한 번만 셈)</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release();
        }
    }
}
