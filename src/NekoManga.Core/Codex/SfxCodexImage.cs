using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Codex;

/// <summary>그림 하나를 청해 받는 길 (시험은 가짜로 갈아 끼움)</summary>
public interface ISfxImageClient : IAsyncDisposable
{
    /// <summary>지시문과 참고 그림으로 그림 하나를 받음</summary>
    /// <param name="pngs">참고 그림 (PNG 바이트, 차례대로)</param>
    /// <returns>받은 그림의 바이트</returns>
    /// <exception cref="CodexException">턴 실패·만료·한도·시간 초과</exception>
    /// <exception cref="SfxImageRefusedException">그림 도구가 거절함</exception>
    Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct);

    /// <summary>지시문·사용자 글과 그림 하나로 그림 없는 턴을 돌려 답 글을 받음 (나누기 단계) — 안 구현한 대역은 못 쓴다고 던짐</summary>
    /// <param name="png">보낼 그림 (PNG 바이트, 원래 크기)</param>
    /// <returns>최종 답 글 (앞뒤 공백 뗌)</returns>
    /// <exception cref="CodexException">턴 실패·만료·한도·빈 답·시간 초과</exception>
    Task<string> InspectAsync(string instructions, string prompt, byte[] png, CancellationToken ct) => throw new NotSupportedException();

    /// <summary>InspectAsync와 같되 그 턴의 effort를 고름 (그린 글자 다시 읽기) — 안 구현한 대역은 effort 없이 물음</summary>
    Task<string> InspectAsync(string instructions, string prompt, byte[] png, string effort, CancellationToken ct) => InspectAsync(instructions, prompt, png, ct);
}

/// <summary>그림 도구가 그림을 내지 않음</summary>
/// <param name="sexual">성적 내용 판정으로 막혔는지 (그 블록은 다시 보내지 않음)</param>
public sealed class SfxImageRefusedException(string message, bool sexual) : Exception(message)
{
    /// <summary>성적 내용 판정으로 막혔는지</summary>
    public bool Sexual { get; } = sexual;
}

/// <summary>Codex app-server의 그림 도구로 효과음 그림을 받는 세션 (Carrot 'Codex 기본' 길)</summary>
public sealed class SfxCodexImage : ISfxImageClient
{
    private static readonly TimeSpan RpcWait = TimeSpan.FromSeconds(30), TurnWait = TimeSpan.FromMinutes(12), CleanupWait = TimeSpan.FromSeconds(5),
        FailureWait = TimeSpan.FromMilliseconds(1500);
    private const int MaxBase64 = 90_000_000;
    private const long MaxSavedBytes = 67_500_000;
    private const string Instructions = "Generate exactly one requested image using the built-in imagegen tool. Use the built-in imagegen tool only. Work only on supplied images. Do not read unrelated files, browse, or run shell commands.";   // loc:none

    private readonly CodexServer _server;
    /// <summary>effort를 안 고른 물음의 effort (Carrot 나누기 요청)</summary>
    private const string PlanEffort = "low";   // loc:none

    private readonly string _home, _model, _effort;
    private readonly CodexImageMode _mode;

    private SfxCodexImage(CodexServer server, string home, string model, string effort, CodexImageMode mode) =>
        (_server, _home, _model, _effort, _mode) = (server, home, model, effort, mode);

    /// <summary>문을 잡고 그림 도구를 켠 서버를 띄워 계정을 확인함</summary>
    /// <param name="mode">그림 도구를 켜는 꼴 (Safe = 읽기 전용, Carrot = Carrot 설정)</param>
    /// <exception cref="CodexBusyException">다른 NekoManga 창이 쓰는 중</exception>
    /// <exception cref="CodexException">로그인 필요·만료·띄우기 실패, 시험 실행(설정 사본)</exception>
    public static async Task<SfxCodexImage> StartAsync(AppSettings settings, string model, string effort, CancellationToken ct, CodexImageMode mode = CodexImageMode.Safe)
    {
        var home = CodexLaunch.Home() ?? throw new CodexException(Loc.T("시험 실행(설정 사본)에서는 진짜 로그인을 쓰지 않는다냥 — NEKO_CODEX_HOME을 걸어 줘냥."));
        var exe = CodexCli.FindExe(settings.RuntimeRoot) ?? await CodexCli.InstallAsync(settings.RuntimeRoot, new Silent(), ct);
        var server = await CodexServer.StartAsync(new(home, exe, CodexAccount.AppVersion, mode), ct);
        try
        {
            // 갱신은 끝까지 받고 멈춤은 그 뒤에 봄 (도중에 끊으면 갱신 토큰이 날아감)
            var read = await server.Rpc.RequestAsync("account/read", new JsonObject { ["refreshToken"] = true }, RpcWait, CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            if (!(read.TryGetProperty("account", out var a) && a.ValueKind == JsonValueKind.Object && Str(a, "type") == "chatgpt"))
                throw new CodexException(Loc.T("ChatGPT 로그인이 필요하다냥. ⚙ 설정 → ✨ 추가 기능 → ChatGPT 계정에서 로그인해 줘냥."));
            return new SfxCodexImage(server, home, model, effort, mode);
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    /// <summary>시험용: 이미 띄운 서버로 세션을 지음</summary>
    internal static SfxCodexImage Over(CodexServer server, string home, string model, string effort, CodexImageMode mode = CodexImageMode.Safe) =>
        new(server, home, model, effort, mode);

    public async Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
    {
        var rpc = _server.Rpc;
        var thread = await rpc.RequestAsync("thread/start", new JsonObject
        {
            ["model"] = _model,
            ["cwd"] = _server.WorkDir,
            ["approvalPolicy"] = "never",
            ["sandbox"] = _mode == CodexImageMode.Carrot ? "workspace-write" : "read-only",
            ["developerInstructions"] = Instructions,
            ["personality"] = "none",
            ["ephemeral"] = true,
            ["serviceName"] = "neko_manga",
            ["config"] = CodexLaunch.TurnConfig(_mode),
        }, RpcWait, ct);
        var threadId = Nested(thread, "thread", "id") ?? throw new CodexException(Loc.T("Codex가 스레드 id를 주지 않았다냥."), "thread/start");
        try
        {
            var input = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt, ["text_elements"] = new JsonArray() });
            foreach (var png in pngs)
                input.Add(new JsonObject { ["type"] = "image", ["url"] = "data:image/png;base64," + Convert.ToBase64String(png), ["detail"] = "original" });
            var turn = await rpc.RequestAsync("turn/start", new JsonObject { ["threadId"] = threadId, ["input"] = input, ["model"] = _model, ["effort"] = _effort }, RpcWait, ct);
            var turnId = Nested(turn, "turn", "id") ?? throw new CodexException(Loc.T("Codex가 턴 id를 주지 않았다냥."), "turn/start");
            try
            {
                return await ReceiveAsync(threadId, turnId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 멈추면 턴을 끊어 달라고만 하고 답은 안 기다림
                Forget(rpc.RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = threadId, ["turnId"] = turnId }, CleanupWait, CancellationToken.None));
                throw;
            }
        }
        finally
        {
            var cleanup = rpc.RequestAsync("thread/delete", new JsonObject { ["threadId"] = threadId }, CleanupWait, CancellationToken.None);
            if (ct.IsCancellationRequested) Forget(cleanup);
            else
            {
                try { await cleanup; }
                catch (Exception) { }
            }
            // codex가 로그인 자리에 따로 남긴 그림을 지움
            DropSaved(threadId);
        }
    }

    /// <summary>입력: 지시문·사용자 글·그림(PNG) / 반환: 그림을 보고 쓴 최종 답 글 — 그림 도구를 끈 임시 스레드의 턴 하나 (Carrot isolated runEphemeralTurn — 나누기 단계)</summary>
    /// <exception cref="CodexException">턴 실패·만료·한도·빈 답·시간 초과</exception>
    public Task<string> InspectAsync(string instructions, string prompt, byte[] png, CancellationToken ct) => InspectAsync(instructions, prompt, png, PlanEffort, ct);

    /// <summary>InspectAsync와 같되 그 턴의 effort를 고름</summary>
    /// <exception cref="CodexException">턴 실패·만료·한도·빈 답·시간 초과</exception>
    public async Task<string> InspectAsync(string instructions, string prompt, byte[] png, string effort, CancellationToken ct)
    {
        var rpc = _server.Rpc;
        var thread = await rpc.RequestAsync("thread/start", new JsonObject
        {
            ["model"] = _model,
            ["cwd"] = _server.WorkDir,
            ["approvalPolicy"] = "never",
            ["sandbox"] = "read-only",
            ["baseInstructions"] = instructions,
            ["developerInstructions"] = SfxCodexSession.DeveloperInstructions,
            ["personality"] = "none",
            ["ephemeral"] = true,
            ["serviceName"] = "neko_manga",
            ["config"] = CodexLaunch.TurnConfig(),
        }, RpcWait, ct);
        var threadId = Nested(thread, "thread", "id") ?? throw new CodexException(Loc.T("Codex가 스레드 id를 주지 않았다냥."), "thread/start");
        try
        {
            var input = new JsonArray(
                new JsonObject { ["type"] = "image", ["url"] = "data:image/png;base64," + Convert.ToBase64String(png), ["detail"] = "original" },
                new JsonObject { ["type"] = "text", ["text"] = prompt, ["text_elements"] = new JsonArray() });
            var turn = await rpc.RequestAsync("turn/start", new JsonObject { ["threadId"] = threadId, ["input"] = input, ["model"] = _model, ["effort"] = effort }, RpcWait, ct);
            var turnId = Nested(turn, "turn", "id") ?? throw new CodexException(Loc.T("Codex가 턴 id를 주지 않았다냥."), "turn/start");
            try
            {
                // 그림 항목은 안 기다리고 턴 끝의 글 답만 봄
                var done = await rpc.WaitNotificationAsync("turn/completed", p => Str(p, "threadId") == threadId && Nested(p, "turn", "id") == turnId, TurnWait, ct);
                return SfxCodexSession.FinalText(done);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 멈추면 턴을 끊어 달라고만 하고 답은 안 기다림
                Forget(rpc.RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = threadId, ["turnId"] = turnId }, CleanupWait, CancellationToken.None));
                throw;
            }
        }
        finally
        {
            // 임시 스레드 지우기 — 실패는 결과를 바꾸지 않고, 멈출 때는 안 기다림
            var cleanup = rpc.RequestAsync("thread/delete", new JsonObject { ["threadId"] = threadId }, CleanupWait, CancellationToken.None);
            if (ct.IsCancellationRequested) Forget(cleanup);
            else
            {
                try { await cleanup; }
                catch (Exception) { }
            }
        }
    }

    /// <summary>그 턴의 그림 항목이 먼저 오면 그것으로, 아니면 턴 끝의 항목들에서 그림을 꺼냄</summary>
    private async Task<byte[]> ReceiveAsync(string threadId, string turnId, CancellationToken ct)
    {
        var rpc = _server.Rpc;
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bool IsImage(JsonElement p) => Str(p, "threadId") == threadId && Str(p, "turnId") == turnId && Str(Obj(p, "item"), "type") == "imageGeneration";
        var item = rpc.WaitNotificationAsync("item/completed", IsImage, TurnWait, either.Token);
        var done = rpc.WaitNotificationAsync("turn/completed", p => Str(p, "threadId") == threadId && Nested(p, "turn", "id") == turnId, TurnWait, either.Token);
        var first = await Task.WhenAny(item, done);
        JsonElement image = default, turn = default;
        if (first == item)
        {
            image = Obj(await item, "item");
            // 실패한 그림 항목이면 턴 끝의 자세한 까닭을 잠깐 기다림
            if (Str(image, "status") != "completed" && await Task.WhenAny(done, Task.Delay(FailureWait, ct)) == done) turn = Obj(await done, "turn");
        }
        else
        {
            turn = Obj(await done, "turn");
            // 둘이 거의 같이 오면 턴 끝을 기다리던 쪽이 먼저 깨기도 함 — 그림 항목이 와 있으면 그것
            if (rpc.Arrived("item/completed", IsImage) is { } came) image = Obj(came, "item");
            else if (turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                image = items.EnumerateArray().LastOrDefault(i => Str(i, "type") == "imageGeneration");
        }
        either.Cancel();
        Forget(item);
        Forget(done);
        if (image.ValueKind != JsonValueKind.Object)
        {
            var why = TurnError(turn);
            if (CodexAuth.IsExpired(why)) throw new CodexException(CodexAuth.ExpiredMessage, "turn/completed", authExpired: true);
            if (why != null && why.StartsWith("You've hit your usage limit.", StringComparison.Ordinal))
                throw new CodexException(Loc.F($"ChatGPT 사용 한도에 걸렸다냥: {why}"), "turn/completed", usageLimit: true);
            throw new CodexException(why != null ? Loc.F($"그림을 받지 못했다냥: {why}")
                : Said(turn, threadId, turnId) is { } said ? Loc.F($"그림을 받지 못했다냥 — ChatGPT의 말: {said}")
                : Loc.T("그림을 받지 못했다냥."), "turn/completed");
        }
        if (Str(image, "status") != "completed" || image.TryGetProperty("failure", out var f) && f.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw Refused(image, turn);
        return Bytes(image);
    }

    /// <summary>알림에 붙이는 ChatGPT의 말의 길이</summary>
    private const int SaidMax = 300;

    /// <summary>그림 없이 끝난 턴에서 ChatGPT가 마지막에 한 말 (그리지 않은 까닭이 여기에만 있음)</summary>
    /// <returns>빈칸을 줄여 300자까지, 말이 없으면 null</returns>
    private string? Said(JsonElement turn, string threadId, string turnId)
    {
        static string? Words(JsonElement item) => Str(item, "type") == "agentMessage" && Str(item, "text") is { } t && !string.IsNullOrWhiteSpace(t) ? t : null;
        string? text = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(Words).LastOrDefault(t => t != null) : null;
        // 턴 끝의 항목이 비어 오면 앞서 온 말
        text ??= _server.Rpc.Arrived("item/completed", p => Str(p, "threadId") == threadId && Str(p, "turnId") == turnId && Words(Obj(p, "item")) != null) is { } came ? Words(Obj(came, "item")) : null;
        return text == null ? null : JsText.Sanitize(text, SaidMax);
    }

    /// <summary>실패한 그림 항목의 까닭을 지음 (항목·턴·서버 로그에서 자세한 글을 찾음)</summary>
    private Exception Refused(JsonElement image, JsonElement turn)
    {
        string detail = FailureDetail(_server.StderrTail) ?? TurnError(turn)
            ?? (image.TryGetProperty("failure", out var f) && f.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? f.ToString() : Str(image, "status") ?? "failed");
        detail = JsText.Cut(detail, 600);
        return new SfxImageRefusedException(Loc.F($"그림 도구가 그림을 내지 않았다냥: {detail}"), IsSexual(detail));
    }

    /// <summary>성적 내용 판정으로 막힌 글인지 (Carrot isSexualImageModeration)</summary>
    internal static bool IsSexual(string? detail) =>
        detail != null && (System.Text.RegularExpressions.Regex.IsMatch(detail, @"\bsafety_violations\s*=\s*\[[^\]]*\bsexual\b[^\]]*\]", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || detail.Contains("moderation_blocked", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(detail, @"\bsexual\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    /// <summary>서버 로그의 끝에서 그림 실패 줄을 찾아 그 글을 돌려줌</summary>
    /// <returns>실패 글, 없으면 null</returns>
    internal static string? FailureDetail(IReadOnlyList<string> stderr)
    {
        for (int i = stderr.Count - 1; i >= 0; i--)
        {
            var line = stderr[i];
            int at = line.IndexOf("image generation failed:", StringComparison.Ordinal);
            if (at < 0) continue;
            try
            {
                // JSON 로그면 fields.error의 글
                using var doc = JsonDocument.Parse(line);
                if (Str(Obj(doc.RootElement, "fields"), "error") is { } error) return error;
            }
            catch (JsonException) { }
            return line[at..];
        }
        return null;
    }

    /// <summary>그림 항목에서 바이트를 꺼냄 — result(base64) 먼저, 없거나 빈 그림이면 codex가 남긴 파일 (빈 파일은 안 씀)</summary>
    private byte[] Bytes(JsonElement image)
    {
        if (Str(image, "result") is { Length: > 0 } result)
        {
            int comma = result.StartsWith("data:image/", StringComparison.Ordinal) ? result.IndexOf(',') : -1;
            var b64 = comma >= 0 ? result[(comma + 1)..] : result;
            if (b64.Length > MaxBase64) throw new CodexException(Loc.T("받은 그림 자료가 올바르지 않다냥."));
            byte[] bytes;
            try { bytes = Convert.FromBase64String(b64); }
            catch (FormatException) { throw new CodexException(Loc.T("받은 그림 자료가 올바르지 않다냥.")); }
            // 빈 그림으로 풀리면 남긴 파일을 봄
            if (bytes.Length > 0) return bytes;
        }
        if (Str(image, "savedPath") is { Length: > 0 } saved)
        {
            // 로그인 자리의 그림 폴더나 일 폴더 안의 파일만 읽음
            var full = Path.GetFullPath(saved);
            bool inside = new[] { Path.Combine(_home, "generated_images"), _server.WorkDir }
                .Any(root => full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (inside && File.Exists(full) && new FileInfo(full).Length is > 0 and <= MaxSavedBytes) return File.ReadAllBytes(full);
        }
        throw new CodexException(Loc.T("그림을 받지 못했다냥."));
    }

    /// <summary>codex가 로그인 자리에 남긴 그 스레드의 그림 폴더를 지움 (못 지워도 넘어감)</summary>
    private void DropSaved(string threadId)
    {
        if (threadId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return;
        try
        {
            var dir = Path.Combine(_home, "generated_images", threadId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>끝나지 못한 턴의 오류 글</summary>
    private static string? TurnError(JsonElement turn)
    {
        if (turn.ValueKind != JsonValueKind.Object) return null;
        var message = Str(Obj(turn, "error"), "message");
        return string.IsNullOrWhiteSpace(message) ? null : JsText.Cut(JsText.Squash(message), 600);
    }

    private static void Forget(Task task) => task.ContinueWith(x => _ = x.Exception, TaskScheduler.Default);

    private static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Nested(JsonElement e, string obj, string name) => Str(Obj(e, obj), name);

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    /// <summary>받기 진행을 버림</summary>
    private sealed class Silent : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) { }
    }
}
