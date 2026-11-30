namespace NekoManga.Core.Engine;

/// <summary>한 발 앞서 읽어 두는 그릇 (번역 응답을 기다리는 동안 다음 쪽의 감지 → 글자 읽기를 미리 돌림)</summary>
/// <remarks>열쇠는 번역에 넘길 그림 경로 (대소문자 무시, 검열을 지울 쪽은 원고가 아니라서 미리 안 읽음)
/// 읽기끼리 겹치면 안 됨 (같은 모델을 씀): 다른 쪽을 찾으면 미리 읽던 것이 끝나길 기다려 치운 뒤 읽음
/// 안 쓰는 결과는 치움 (Mat을 듦). 미리 읽기의 실패는 그 쪽 차례(<see cref="TakeOrReadAsync"/>)에만 나옴
/// 한 흐름이 차례로 부른다고 전제 (잠금은 다른 스레드에서 끝나는 것만 가림)</remarks>
internal sealed class Prefetched<T> where T : class, IDisposable
{
    private readonly object _gate = new();
    // 미리 읽는 것의 열쇠와 작업
    private string? _key;
    private Task<T>? _task;

    /// <summary>이 열쇠의 것을 뒤에서 미리 읽기 시작함 (같은 열쇠가 있으면 그대로, 다른 열쇠가 있으면 끝난 뒤 치우고 읽음)</summary>
    /// <param name="key">그림 경로 (대소문자 무시)</param>
    /// <param name="read">읽는 일</param>
    public void Start(string key, Func<Task<T>> read)
    {
        lock (_gate)
        {
            if (_task != null && Same(_key, key)) return;   // 이미 같은 열쇠를 읽는 중이거나 읽어 뒀으면 그대로
            var before = _task;
            _key = key;
            // Task.Run: 파일 읽기도 부른 스레드에서 안 돌게, read가 바로 던져도 Task 실패로 남게
            _task = before == null ? Task.Run(read) : Task.Run(() => After(before, read));
            // 아무도 안 찾은 미리 읽기의 예외가 관찰되지 않은 예외로 안 남게 본 것으로 둠
            _ = _task.ContinueWith(done => _ = done.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
    }

    /// <summary>이 열쇠의 것을 줌 (미리 읽은 게 있으면 그것을, 없으면 지금 읽음). 받은 것은 받은 쪽이 치움 (그릇은 비워짐)</summary>
    /// <param name="key">그림 경로</param>
    /// <param name="read">미리 읽은 게 없을 때 읽는 일</param>
    /// <returns>읽은 결과</returns>
    public Task<T> TakeOrReadAsync(string key, Func<Task<T>> read)
    {
        Task<T>? held;
        bool hit;
        lock (_gate)
        {
            held = _task;
            hit = held != null && Same(_key, key);
            _task = null;
            _key = null;
        }
        if (held == null) return read();   // 미리 읽은 게 없으면 지금 읽음
        return hit ? held : After(held, read);   // 열쇠가 다르면 치운 뒤 읽음
    }

    /// <summary>미리 읽어 둔 것을 버림 (읽는 중이면 끝나길 기다려 치움, 모델을 내리기 전에 부름)</summary>
    /// <returns>다 치우면 끝나는 작업</returns>
    public Task DropAsync()
    {
        Task<T>? held;
        lock (_gate)
        {
            held = _task;
            _task = null;
            _key = null;
        }
        return held == null ? Task.CompletedTask : Discard(held);
    }

    /// <summary>앞의 미리 읽기를 치운 뒤 읽음</summary>
    private static async Task<T> After(Task<T> before, Func<Task<T>> read)
    {
        await Discard(before);
        return await read();
    }

    /// <summary>미리 읽은 결과를 기다려 치움</summary>
    private static async Task Discard(Task<T> task)
    {
        try { (await task).Dispose(); }
        catch { }   // 실패·취소된 미리 읽기는 버릴 것이 없음 (그 쪽을 정말 읽게 되면 그때 같은 까닭으로 실패)
    }

    /// <summary>열쇠가 같은지 (대소문자 무시)</summary>
    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
