using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace NekoManga.Core.Tests;

/// <summary>메모리 파이프로 된 가짜 Codex app-server — 클라이언트가 쓴 줄을 읽고 답 줄을 써 줌</summary>
internal sealed class FakeCodexPipe : IDisposable
{
    private readonly AnonymousPipeServerStream _toClient = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream _fromClient = new(PipeDirection.In);
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;

    /// <summary>클라이언트가 읽는 쪽 (서버 → 클라이언트)</summary>
    public Stream ClientIn { get; }
    /// <summary>클라이언트가 쓰는 쪽 (클라이언트 → 서버)</summary>
    public Stream ClientOut { get; }

    public FakeCodexPipe()
    {
        ClientIn = new AnonymousPipeClientStream(PipeDirection.In, _toClient.ClientSafePipeHandle);
        ClientOut = new AnonymousPipeClientStream(PipeDirection.Out, _fromClient.ClientSafePipeHandle);
        _reader = new StreamReader(_fromClient, new UTF8Encoding(false));
        _writer = new StreamWriter(_toClient, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
    }

    /// <summary>클라이언트가 쓴 줄 하나 (없으면 끝)</summary>
    public async Task<string> ReadLineAsync(int timeoutMs = 5000)
    {
        var read = _reader.ReadLineAsync();
        if (await Task.WhenAny(read, Task.Delay(timeoutMs)) != read) throw new TimeoutException("client wrote nothing");
        return await read ?? throw new EndOfStreamException();
    }

    /// <summary>클라이언트가 쓴 메시지 하나 (JSON)</summary>
    public async Task<JsonElement> ReadAsync(int timeoutMs = 5000)
    {
        using var doc = JsonDocument.Parse(await ReadLineAsync(timeoutMs));
        return doc.RootElement.Clone();
    }

    /// <summary>클라이언트에게 줄 하나를 보냄</summary>
    public Task SendAsync(string line) => _writer.WriteLineAsync(line);

    /// <summary>맞춤 요청의 id</summary>
    public const string SyncId = "sync";

    /// <summary>클라이언트가 모르는 서버 요청 하나를 보냄 — 클라이언트는 받은 차례대로 처리하므로 이 요청의 답이 오면 앞서 보낸 줄(턴 답 등)은 다 처리된 것</summary>
    public Task SendSyncAsync() => SendAsync("{\"id\":\"" + SyncId + "\",\"method\":\"neko/sync\"}");

    /// <summary>요청 하나를 읽고 결과로 답함</summary>
    public async Task<JsonElement> AnswerAsync(string resultJson)
    {
        var req = await ReadAsync();
        await SendAsync($"{{\"id\":{req.GetProperty("id").GetRawText()},\"result\":{resultJson}}}");
        return req;
    }

    /// <summary>서버 출력을 닫음 (클라이언트에겐 stdout 끝)</summary>
    public void CloseOutput() => _toClient.Dispose();

    public void Dispose()
    {
        foreach (var d in new IDisposable[] { _writer, _reader, ClientIn, ClientOut, _toClient, _fromClient })
            try { d.Dispose(); } catch { }
    }
}
