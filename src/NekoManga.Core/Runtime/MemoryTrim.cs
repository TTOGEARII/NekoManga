namespace NekoManga.Core.Runtime;

/// <summary>큰 작업(번역·식자·검열 제거)이 끝난 뒤 쓰고 남은 메모리를 운영체제에 돌려준다.
///
/// .NET의 수거는 할당이 있을 때만 돈다 — 작업이 끝나 앱이 쉬면 마지막 쪽들이 쓴 큰 배열(무늬 메우기의 표·그림 버퍼)이 죽은 채로 남고,
/// 보통의 수거는 죽은 것을 지워도 잡아 둔 힙은 놓지 않는다. 그래서 작업을 끝낸 앱이 창을 닫을 때까지 메모리를 쥐고 있었다.
/// 실측(2026-11-28, 실제 40쪽 번역·식자 뒤 30초): 전용 바이트 1,077MB 가운데 관리 힙 674MB(큰 객체 힙 652MB — 살아 있는 것은 10MB).
/// 보통의 강제 수거로는 1,019MB(잡아 둔 힙 683 → 671MB), 공격적 수거(<see cref="GCCollectionMode.Aggressive"/>)로 351MB(잡아 둔 힙 10MB).
///
/// 작업이 도는 동안의 요청(결과 창을 닫음 등)은 하지 않는다 — 도는 작업의 힙을 비웠다 다시 잡게 할 뿐이다. 작업이 끝나는 것이 곧 요청이라
/// (<see cref="Hold"/>를 놓을 때) 그때 한 번에 한다. 수거는 화면 스레드 밖에서 돌리고(살아 있는 것이 적어 짧다), 한 번에 하나만 돈다.</summary>
public sealed class MemoryTrim
{
    /// <summary>앱이 쓰는 것 — 실제 수거를 스레드풀에서 돌린다. 시험은 가짜 수거·가짜 예약을 넣은 것을 따로 만든다.</summary>
    public static readonly MemoryTrim App = new(CollectNow, work => Task.Run(work));

    private readonly Action _collect;
    private readonly Action<Action> _schedule;
    private readonly object _lock = new();
    private int _holds;         // 도는 큰 작업 수
    private bool _waiting;      // 예약했고 아직 돌기 전이다
    private bool _collecting;   // 수거가 돌고 있다
    private bool _again;        // 도는 사이에 요청이 또 왔다 — 끝나면 한 번 더

    internal MemoryTrim(Action collect, Action<Action> schedule)
    {
        _collect = collect;
        _schedule = schedule;
    }

    /// <summary>큰 작업이 돈다 — 놓을 때까지 수거를 미루고, 마지막 작업이 놓을 때 모은다. 여러 번 놓아도 한 번만 센다.</summary>
    public IDisposable Hold()
    {
        lock (_lock) _holds++;
        return new Handle(this);
    }

    /// <summary>메모리를 쓰던 것이 끝났다(창을 닫았다) — 도는 작업이 없으면 지금 모으고, 있으면 그 작업이 끝날 때 모은다.</summary>
    public void Request()
    {
        lock (_lock)
        {
            if (_collecting) { _again = true; return; }
            if (_waiting) return;
            _waiting = true;
        }
        _schedule(Run);
    }

    private void Release()
    {
        bool last;
        lock (_lock) last = --_holds == 0;
        if (last) Request();
    }

    private void Run()
    {
        lock (_lock)
        {
            _waiting = false;
            if (_holds > 0) return;   // 작업이 도는 중이다(요청이 그사이에 왔거나, 예약한 뒤에 작업이 시작됐다) — 그 작업이 끝날 때 한다
            _collecting = true;
            _again = false;
        }
        while (true)
        {
            try { _collect(); }
            catch { /* 수거가 실패해도 끝난 작업을 오류로 만들지 않는다 */ }
            lock (_lock)
            {
                // 한 번 더 돌지를 '돌고 있다'를 내리는 바로 그 잠금 안에서 정한다 — 내리고 나서 다시 잡으면 그 틈에 온 요청이 수거를 하나 더 예약해 둘이 같이 돈다(검토 2026-11-29).
                // 그사이 작업이 시작됐으면 더 돌지 않는다(그 작업이 끝날 때 한다)
                if (_again && _holds == 0) { _again = false; continue; }
                _collecting = false;
                _again = false;
                return;
            }
        }
    }

    /// <summary>죽은 것을 지우고 잡아 둔 힙까지 놓는다. 종료자가 놓는 것(그림 버퍼를 쥔 네이티브 객체)을 기다린 뒤 한 번 더 — 그것들이 붙잡고 있던 관리 객체까지.</summary>
    internal static void CollectNow()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private sealed class Handle(MemoryTrim owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release();
        }
    }
}
