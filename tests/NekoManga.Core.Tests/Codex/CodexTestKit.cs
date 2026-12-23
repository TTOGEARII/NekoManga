using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NekoManga.Core.Codex;

namespace NekoManga.Core.Tests;

/// <summary>Codex 시험 도우미 — 가짜 실행 파일 묶음(tgz)·가짜 app-server 각본</summary>
internal static class CodexTestKit
{
    /// <summary>npm 묶음 꼴의 작은 tgz (package/ 아래)</summary>
    public static void WriteTgz(string path, string version = CodexCli.PackageVersion, bool withExe = true, Action<TarWriter>? extra = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        using var tar = new TarWriter(gz, TarEntryFormat.Pax);
        Add(tar, "package/package.json", "{\"name\":\"@openai/codex\",\"version\":\"" + version + "\"}");
        if (withExe) Add(tar, "package/" + CodexCli.ExeRelative, "MZ fake exe");
        Add(tar, "package/vendor/x86_64-pc-windows-msvc/codex-package.json", "{}");
        extra?.Invoke(tar);
    }

    public static void Add(TarWriter tar, string name, string text) =>
        tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
}

/// <summary>바로 부르는 진행 보고 (Progress&lt;T&gt;는 스레드 풀로 넘겨 차례가 섞일 수 있음)</summary>
internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

/// <summary>가짜 app-server 각본 — 인사를 받고, 요청 이름마다 정해 둔 답을 줌 (안 정한 요청은 {})</summary>
/// <remarks>답 글이 "ERROR:"로 시작하면 그 뒤 글로 오류 답, null이면 답하지 않음</remarks>
internal sealed class FakeCodexServer
{
    private readonly Dictionary<string, Func<JsonElement, FakeCodexPipe, Task<string?>>> _handlers = [];
    private readonly List<JsonElement> _seen = [];

    /// <summary>받은 요청·알림 (차례대로)</summary>
    public IReadOnlyList<JsonElement> Seen
    {
        get { lock (_seen) return [.. _seen]; }
    }

    public IEnumerable<string> Methods => Seen.Select(m => m.TryGetProperty("method", out var x) ? x.GetString()! : "");

    /// <summary>맞춤 요청(<see cref="FakeCodexPipe.SendSyncAsync"/>)의 답을 받았는지 — 받았으면 클라이언트가 그 앞의 줄을 다 처리함</summary>
    public bool Synced => Seen.Any(m => !m.TryGetProperty("method", out _) && m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
        && id.GetString() == FakeCodexPipe.SyncId);

    public FakeCodexServer On(string method, string resultJson) => On(method, (_, _) => Task.FromResult<string?>(resultJson));

    public FakeCodexServer On(string method, Func<JsonElement, FakeCodexPipe, Task<string?>> handler)
    {
        _handlers[method] = handler;
        return this;
    }

    /// <summary>프로세스 하나를 맡아 돌림 (stdin이 닫히면 끝남)</summary>
    public async Task RunAsync(FakeCodexProcess p)
    {
        try
        {
            await p.Pipe.AnswerAsync("{}");
            await p.Pipe.ReadAsync();   // initialized
            while (true)
            {
                var msg = await p.Pipe.ReadAsync(60_000);
                lock (_seen) _seen.Add(msg);
                if (!msg.TryGetProperty("id", out var id) || !msg.TryGetProperty("method", out var m)) continue;
                var method = m.GetString()!;
                string? result = _handlers.TryGetValue(method, out var h) ? await h(msg, p.Pipe) : "{}";
                if (result == null) continue;
                if (result.StartsWith("ERROR:", StringComparison.Ordinal))
                    await p.Pipe.SendAsync($"{{\"id\":{id.GetRawText()},\"error\":{{\"code\":-32603,\"message\":{JsonSerializer.Serialize(result[6..])}}}}}");
                else
                    await p.Pipe.SendAsync($"{{\"id\":{id.GetRawText()},\"result\":{result}}}");
            }
        }
        catch (EndOfStreamException) { p.Exit(0); }
        catch (Exception) { }   // 끊긴 파이프 등은 시험이 다른 데서 봄
    }
}
