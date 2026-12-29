using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Codex;

/// <summary>Codex 쪽 오류 (요청 실패·시간 초과·통로 끊김)</summary>
/// <param name="message">보여 줄 글</param>
/// <param name="method">실패한 요청 이름, 없으면 null</param>
/// <param name="authExpired">로그인 만료·취소면 true</param>
/// <param name="usageLimit">ChatGPT 사용 한도에 걸렸으면 true</param>
/// <param name="emptyAnswer">턴은 끝났는데 답 글이 비었으면 true</param>
public sealed class CodexException(string message, string? method = null, bool authExpired = false, Exception? inner = null, bool usageLimit = false, bool emptyAnswer = false) : Exception(message, inner)
{
    /// <summary>실패한 요청 이름</summary>
    public string? Method { get; } = method;
    /// <summary>로그인 만료·취소</summary>
    public bool AuthExpired { get; } = authExpired;
    /// <summary>ChatGPT 사용 한도</summary>
    public bool UsageLimit { get; } = usageLimit;
    /// <summary>턴은 끝났는데 답 글이 빔 (모델이 답을 안 씀)</summary>
    public bool EmptyAnswer { get; } = emptyAnswer;
}

/// <summary>Codex app-server와 줄마다 JSON으로 주고받는 통로 (Carrot codexAppServerTransport와 같은 꼴 — jsonrpc 칸 없음, id는 1부터)</summary>
/// <remarks>통로가 죽으면(JSON 아닌 줄·출력 끝·너무 긴 줄) 기다리던 요청·알림이 모두 그 오류로 끝나고 뒤 요청도 바로 실패함. 스트림은 부르는 쪽이 놓음</remarks>
public sealed class CodexRpc : IAsyncDisposable
{
    private const int ReplayCount = 256;
    private const long ReplayBytes = 64L << 20;
    private const string Declined = "This client does not permit tool execution.";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

    private readonly Stream _in, _out;
    private readonly int _maxLine;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<long, (string Method, TaskCompletionSource<JsonElement> Tcs)> _pending = new();
    private readonly object _gate = new();
    private readonly LinkedList<(string Method, JsonElement Params, long Size)> _replay = new();
    private readonly List<(string Method, Func<JsonElement, bool> Match, TaskCompletionSource<JsonElement> Tcs)> _waiters = [];
    private readonly CancellationTokenSource _stop = new();
    private long _replaySize, _nextId;
    private volatile Exception? _fatal;

    /// <param name="fromServer">서버 stdout</param>
    /// <param name="toServer">서버 stdin</param>
    /// <param name="maxLineBytes">한 줄 상한 (넘으면 통로가 죽음)</param>
    public CodexRpc(Stream fromServer, Stream toServer, int maxLineBytes = 64 << 20)
    {
        _in = fromServer;
        _out = toServer;
        _maxLine = maxLineBytes;
        _ = Task.Run(ReadLoopAsync);
    }

    /// <summary>통로가 죽은 까닭, 살아 있으면 null</summary>
    public Exception? Fatal => _fatal;

    /// <summary>요청을 보내고 답(result)을 기다림</summary>
    /// <param name="params">보낼 params, 없으면 null (칸을 뺌)</param>
    /// <returns>result</returns>
    /// <exception cref="CodexException">오류 답·시간 초과·통로 끊김</exception>
    public async Task<JsonElement> RequestAsync(string method, JsonNode? @params, TimeSpan timeout, CancellationToken ct)
    {
        if (_fatal is { } dead) throw dead;
        long id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = (method, tcs);
        try
        {
            var msg = new JsonObject { ["id"] = id, ["method"] = method };
            if (@params != null) msg["params"] = @params.Parent == null ? @params : @params.DeepClone();
            await WriteAsync(msg.ToJsonString(Json), ct);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(timeout);
            try { return await tcs.Task.WaitAsync(timer.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new CodexException(Loc.F($"Codex 요청이 시간을 넘겼다냥: {method}"), method);
            }
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>알림을 보냄 (답 없음)</summary>
    public Task NotifyAsync(string method, JsonNode? @params)
    {
        var msg = new JsonObject { ["method"] = method };
        if (@params != null) msg["params"] = @params.Parent == null ? @params : @params.DeepClone();
        return WriteAsync(msg.ToJsonString(Json), CancellationToken.None);
    }

    /// <summary>입력: 알림 이름·params를 보고 고르기 / 반환: 이미 온 그 알림의 params (받아 둔 최근 알림 256개에서, 없으면 null)</summary>
    public JsonElement? Arrived(string method, Func<JsonElement, bool> match)
    {
        lock (_gate)
            for (var n = _replay.Last; n != null; n = n.Previous)
                if (n.Value.Method == method && Matches(match, n.Value.Params)) return n.Value.Params;
        return null;
    }

    /// <summary>알림 하나를 기다림 — 받아 둔 최근 알림(256개)부터 봄 (답보다 먼저 온 알림도 놓치지 않게)</summary>
    /// <param name="match">params를 보고 고름</param>
    /// <returns>그 알림의 params</returns>
    /// <exception cref="CodexException">시간 초과·통로 끊김</exception>
    public async Task<JsonElement> WaitNotificationAsync(string method, Func<JsonElement, bool> match, TimeSpan timeout, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (Arrived(method, match) is { } here) return here;
            if (_fatal is { } dead) throw dead;
            _waiters.Add((method, match, tcs));
        }
        try
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(timeout);
            try { return await tcs.Task.WaitAsync(timer.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new CodexException(Loc.T("Codex 답을 기다리다 시간을 넘겼다냥."));
            }
        }
        finally
        {
            lock (_gate) _waiters.RemoveAll(w => w.Tcs == tcs);
        }
    }

    /// <summary>통로를 죽임 (서버가 끝났을 때 등) — 기다리던 것이 모두 이 오류로 끝남</summary>
    internal void Fail(Exception ex)
    {
        lock (_gate)
        {
            if (_fatal != null) return;
            _fatal = ex;
            foreach (var w in _waiters) w.Tcs.TrySetException(ex);
            _waiters.Clear();
        }
        foreach (var p in _pending.Values) p.Tcs.TrySetException(ex);
    }

    /// <summary>읽기를 멈추고 기다리던 것을 끝냄 (스트림은 안 닫음)</summary>
    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        Fail(new CodexException(Loc.T("Codex 연결이 닫혔다냥.")));
        return ValueTask.CompletedTask;
    }

    private static bool Matches(Func<JsonElement, bool> match, JsonElement p)
    {
        try { return match(p); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException) { return false; }   // 꼴이 다른 알림은 안 맞는 셈
    }

    private async Task WriteAsync(string line, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await _write.WaitAsync(ct);
        try
        {
            await _out.WriteAsync(bytes, ct);
            await _out.FlushAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new CodexException(Loc.T("Codex 입력 통로를 쓸 수 없다냥."), inner: ex);
        }
        finally { _write.Release(); }
    }

    private async Task ReadLoopAsync()
    {
        var buf = new byte[64 * 1024];
        var line = new MemoryStream();
        try
        {
            while (true)
            {
                int n = await _in.ReadAsync(buf, _stop.Token);
                if (n == 0)
                {
                    if (line.Length > 0) Handle(line);
                    Fail(new CodexException(Loc.T("Codex 출력이 끊겼다냥.")));
                    return;
                }
                int start = 0;
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] != (byte)'\n') continue;
                    line.Write(buf, start, i - start);
                    if (line.Length > _maxLine) throw TooLong();
                    Handle(line);
                    line.SetLength(0);
                    start = i + 1;
                }
                line.Write(buf, start, n - start);
                if (line.Length > _maxLine) throw TooLong();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (CodexException ex) { Fail(ex); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { Fail(new CodexException(Loc.T("Codex 출력이 끊겼다냥."), inner: ex)); }
    }

    private CodexException TooLong() => new(Loc.F($"Codex 답 한 줄이 너무 길다냥 ({_maxLine}바이트 넘음)."));

    /// <summary>한 줄을 나눠 보냄: id만 = 답, id + method = 서버 요청, method만 = 알림</summary>
    private void Handle(MemoryStream line)
    {
        var bytes = line.GetBuffer().AsMemory(0, (int)line.Length);
        if (bytes.Span.Trim(" \t\r"u8).IsEmpty) return;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes); }
        catch (JsonException ex) { throw new CodexException(Loc.T("Codex가 JSON이 아닌 답을 보냈다냥."), inner: ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            bool hasMethod = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String;
            bool hasId = root.TryGetProperty("id", out var id);
            if (!hasMethod)
            {
                if (hasId && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out long rid)) Respond(rid, root);
                return;
            }
            if (hasId)
            {
                _ = AnswerServerRequestAsync(id.GetRawText(), m.GetString()!);
                return;
            }
            Publish(m.GetString()!, root.TryGetProperty("params", out var p) ? p.Clone() : EmptyObject, bytes.Length);
        }
    }

    private void Respond(long id, JsonElement root)
    {
        if (!_pending.TryRemove(id, out var entry)) return;
        if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            var detail = err.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String ? msg.GetString()! : "unknown error";
            entry.Tcs.TrySetException(CodexAuth.IsExpired(detail)
                ? new CodexException(CodexAuth.ExpiredMessage, entry.Method, authExpired: true)
                : new CodexException(Loc.F($"Codex {entry.Method} 요청이 실패했다냥: {detail}"), entry.Method));
            return;
        }
        entry.Tcs.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : EmptyObject);
    }

    /// <summary>서버 요청에 답함 — 도구 승인은 거절, 나머지는 -32601 (Carrot과 같음)</summary>
    private async Task AnswerServerRequestAsync(string rawId, string method)
    {
        string reply = method switch
        {
            "item/commandExecution/requestApproval" or "item/fileChange/requestApproval" => $"{{\"id\":{rawId},\"result\":{{\"decision\":\"decline\"}}}}",
            "applyPatchApproval" or "execCommandApproval" => $"{{\"id\":{rawId},\"result\":{{\"decision\":{{\"denied\":{{\"rejection\":\"{Declined}\"}}}}}}}}",
            _ => $"{{\"id\":{rawId},\"error\":{{\"code\":-32601,\"message\":\"Client method is not available.\"}}}}",
        };
        try { await WriteAsync(reply, CancellationToken.None); }
        catch (CodexException) { }   // 쓰기가 막혔으면 읽기 쪽이 통로 끊김을 알림
    }

    private void Publish(string method, JsonElement p, long size)
    {
        List<TaskCompletionSource<JsonElement>> hit = [];
        lock (_gate)
        {
            _replay.AddLast((method, p, size));
            _replaySize += size;
            while (_replay.Count > ReplayCount || _replaySize > ReplayBytes)
            {
                _replaySize -= _replay.First!.Value.Size;
                _replay.RemoveFirst();
            }
            foreach (var w in _waiters)
                if (w.Method == method && Matches(w.Match, p)) hit.Add(w.Tcs);
        }
        foreach (var t in hit) t.TrySetResult(p);
    }
}
