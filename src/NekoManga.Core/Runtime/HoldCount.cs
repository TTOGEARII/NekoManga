namespace NekoManga.Core.Runtime;

/// <summary>겹쳐 잡는 손잡이 — 처음 잡을 때 켜고 마지막이 놓을 때 끔</summary>
/// <param name="on">처음 잡을 때 부름</param>
/// <param name="off">마지막이 놓을 때 부름</param>
public sealed class HoldCount(Action on, Action off)
{
    private readonly object _gate = new();
    private int _holds;

    /// <summary>지금 누가 잡고 있는지</summary>
    public bool Held { get { lock (_gate) return _holds > 0; } }

    /// <summary>하나 잡음</summary>
    /// <returns>놓으면(Dispose) 하나 줄어드는 손잡이 (여러 번 놓아도 한 번만 셈)</returns>
    public IDisposable Hold()
    {
        lock (_gate)
            if (_holds++ == 0) on();
        return new Handle(this);
    }

    private void Release()
    {
        lock (_gate)
            if (--_holds == 0) off();
    }

    private sealed class Handle(HoldCount owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release();
        }
    }
}
