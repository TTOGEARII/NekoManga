using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Codex;

/// <summary>효과음 번역을 보낼 쪽</summary>
/// <param name="ImagePath">원고 파일 (결과 그림이 아님)</param>
/// <param name="Name">쪽 이름 (경고 글에 씀)</param>
/// <param name="PageIndex">쪽 번호 (0부터)</param>
/// <param name="Context">작품 문맥</param>
/// <param name="Mask">보내기 전 가리기의 획 (쪽 픽셀) — 보내는 그림에서만 그 자리를 흰색으로, 없으면 null</param>
public sealed record SfxCodexPage(string ImagePath, string Name, int PageIndex, SfxCodexContext Context, IReadOnlyList<SfxMaskStroke>? Mask = null);

/// <summary>한 쪽의 효과음 번역 결과</summary>
/// <param name="Items">확인된 번역 (후보 차례대로)</param>
/// <param name="Warnings">판정 경고 (Carrot 한국어 원문)</param>
/// <param name="PendingIds">두 번 물어도 확인 못 한 자리</param>
public sealed record SfxCodexPageResult(IReadOnlyList<SfxCodexItem> Items, IReadOnlyList<string> Warnings, IReadOnlyList<string> PendingIds);

/// <summary>제목·그림 속 글 번역에서 못 받은 대상 하나</summary>
/// <param name="RegionId">자리 id</param>
/// <param name="Refused">글 없음·쓸 수 없는 답이면 true (다음 작업에서 자동으로 다시 안 보냄), 시간 초과·전송 실패면 false</param>
/// <param name="Reason">까닭 — 쓸 수 없는 답은 그 글 그대로, 나머지는 화면 글</param>
public sealed record TextCodexMiss(string RegionId, bool Refused, string Reason);

/// <summary>한 쪽의 제목·그림 속 글 번역 결과</summary>
/// <param name="Items">번역한 것 (대상 차례대로)</param>
/// <param name="Misses">못 받은 것 (대상 차례대로)</param>
/// <param name="Warnings">못 받은 것마다 '쪽 이름 / 자리 id: 까닭' 한 줄</param>
public sealed record TextCodexPageResult(IReadOnlyList<(string RegionId, TextCodexItem Item)> Items, IReadOnlyList<TextCodexMiss> Misses, IReadOnlyList<string> Warnings);

/// <summary>대사 턴 하나의 요청</summary>
/// <param name="SystemText">시스템 글</param>
/// <param name="PageJpeg">쪽 그림 (JPEG)</param>
/// <param name="ImageNote">그림 설명 한 줄</param>
/// <param name="User">쪽마다 바뀌는 글</param>
/// <param name="Schema">답 꼴</param>
/// <param name="Effort">추론 강도</param>
public sealed record DialogueTurn(string SystemText, byte[] PageJpeg, string ImageNote, string User, JsonNode Schema, string Effort);

/// <summary>쪽의 대사를 쪽 그림과 함께 묻는 것 (Codex 세션, 시험의 대역)</summary>
public interface IDialogueCodex : IAsyncDisposable
{
    /// <summary>시작할 때의 경고 (고른 모델이 계정 목록에 없음 등)</summary>
    IReadOnlyList<string> StartWarnings { get; }

    /// <summary>한 턴을 묻고 마지막 답을 돌려줌</summary>
    /// <exception cref="CodexException">턴 실패·빈 답 (만료·사용 한도·빈 답은 표시가 붙음)</exception>
    Task<string> AskDialogueAsync(DialogueTurn turn, CancellationToken ct);
}

/// <summary>쪽의 효과음 후보·제목·그림 속 글을 번역하는 것 (Codex 세션, 시험·하네스의 대역)</summary>
public interface ISfxPageTranslator : IAsyncDisposable
{
    /// <summary>시작할 때의 경고</summary>
    IReadOnlyList<string> StartWarnings { get; }

    /// <summary>한 쪽의 후보들을 번역함</summary>
    /// <returns>번역한 것·경고·대기로 남길 id</returns>
    Task<SfxCodexPageResult> TranslatePageAsync(SfxCodexPage page, IReadOnlyList<SfxCodexTarget> targets, CancellationToken ct);

    /// <summary>한 쪽의 제목·그림 속 글 대상들을 번역함 (대상마다 한 번만 물음) — 안 구현한 대역은 못 쓴다고 던짐</summary>
    /// <returns>번역한 것·못 받은 것·경고</returns>
    Task<TextCodexPageResult> TranslateTextsAsync(SfxCodexPage page, IReadOnlyList<TextCodexTarget> targets, CancellationToken ct) => throw new NotSupportedException();
}

/// <summary>효과음·제목·그림 속 글 Codex 번역 세션 — app-server 하나로 쪽들을 번역함 (Carrot codexAppServerEndpoint + soundEffectTranslationPage·영역 번역 + runEphemeralTurn)</summary>
/// <remarks>보내는 그림은 메모리의 data URL로만, Codex의 기록은 서버의 일 폴더에 (끌 때 지움). 효과음은 요청 오류가 나면 그 쪽의 결과를 버리고 던짐 — 제목·글은 만료·사용 한도만 던지고 나머지 실패는 대상마다 남김</remarks>
public sealed class SfxCodexSession : ISfxPageTranslator, IDialogueCodex
{
    private static readonly TimeSpan RpcWait = TimeSpan.FromSeconds(30), CleanupWait = TimeSpan.FromSeconds(5);

    /// <summary>턴이 끝나기를 기다리는 한도 (시험이 줄임)</summary>
    internal static TimeSpan TurnTimeout = TimeSpan.FromMinutes(12);

    internal const string DeveloperInstructions = "Process only the supplied text and images. Do not inspect files, call tools, browse, or modify the environment. Return only the requested final answer.";
    private readonly CodexServer _server;
    private readonly string _model, _effort, _source, _target;
    /// <summary>원문 언어를 못 박지 않는 요청의 언어 코드</summary>
    private const string Auto = "auto";

    /// <summary>시작할 때의 경고 (고른 모델이 계정 목록에 없음 등)</summary>
    public IReadOnlyList<string> StartWarnings { get; }

    private SfxCodexSession(CodexServer server, AppSettings s, IReadOnlyList<string> warnings)
    {
        _server = server;
        (_model, _effort, _source, _target) = (s.SfxCodexModel, s.SfxCodexEffort, RequestSource(s.TranslateSource), s.TranslateTarget);
        StartWarnings = warnings;
    }

    /// <summary>입력: 책의 원문 언어 (설정) / 반환: 요청(효과음·제목·그림 속 글)에 적을 원문 언어</summary>
    /// <remarks>일본어 책은 받은 값 그대로 (요청이 안 바뀜). 그 밖의 책은 글자를 보고 가리게 함 — 번역판에 일본어 글이 원문으로 남음 (사용자 결정)</remarks>
    internal static string RequestSource(string? book) => Engine.LangCode.IsJapanese(book) ? book! : Auto;

    /// <summary>문을 잡고 서버를 띄워 계정·모델을 확인함 — 실행 파일이 없으면 먼저 조용히 받음</summary>
    /// <returns>세션 (다 쓰면 DisposeAsync)</returns>
    /// <exception cref="CodexBusyException">다른 NekoManga 창이 쓰는 중</exception>
    /// <exception cref="CodexException">로그인 필요·만료·띄우기 실패, 시험 실행(설정 사본)</exception>
    public static async Task<SfxCodexSession> StartAsync(AppSettings settings, CancellationToken ct)
    {
        var home = CodexLaunch.Home() ?? throw new CodexException(Loc.T("시험 실행(설정 사본)에서는 진짜 로그인을 쓰지 않는다냥 — NEKO_CODEX_HOME을 걸어 줘냥."));
        var exe = CodexCli.FindExe(settings.RuntimeRoot) ?? await CodexCli.InstallAsync(settings.RuntimeRoot, new Silent(), ct);
        var server = await CodexServer.StartAsync(new(home, exe, CodexAccount.AppVersion), ct);
        try
        {
            // 갱신은 끝까지 받고 멈춤은 그 뒤에 봄 — 도중에 끊으면 한 번 쓰는 갱신 토큰이 날아가 다시 로그인해야 함
            var read = await server.Rpc.RequestAsync("account/read", new JsonObject { ["refreshToken"] = true }, RpcWait, CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            bool needsAuth = read.TryGetProperty("requiresOpenaiAuth", out var r) && r.ValueKind == JsonValueKind.True;
            // 로그인을 요구하는데 계정이 없으면 멈춤 (Carrot)
            if (needsAuth && !(read.TryGetProperty("account", out var a) && a.ValueKind == JsonValueKind.Object))
                throw new CodexException(Loc.T("ChatGPT 로그인이 필요하다냥. ⚙ 설정 → ✨ 추가 기능 → ChatGPT 계정에서 로그인해 줘냥."));
            var models = await CodexAccount.ListModelsAsync(server, ct);
            var warnings = new List<string>();
            // 목록이 있는데 고른 모델이 없으면 경고만 하고 그대로 보냄
            if (models.Count > 0 && !models.Any(m => m.Id == settings.SfxCodexModel))
                warnings.Add(Loc.F($"고른 Codex 모델({settings.SfxCodexModel})이 지금 계정 목록에 없다냥 — 그대로 보내 본다냥."));
            return new SfxCodexSession(server, settings, warnings);
        }
        catch
        {
            // 점잖게 끔 (stdin을 닫으면 하던 요청을 마치고 끝남)
            await server.DisposeAsync();
            throw;
        }
    }

    /// <summary>한 쪽의 후보를 차례대로 하나씩 번역함 — 틀린 답이면 까닭을 붙여 한 번 더, 그래도 아니면 대기로</summary>
    /// <exception cref="InvalidOperationException">원고를 못 읽었을 때</exception>
    /// <exception cref="CodexException">턴 실패·사용 한도·만료·빈 답·시간 초과</exception>
    /// <exception cref="OperationCanceledException">취소 (진행 중인 턴은 끊어 달라고 함)</exception>
    public async Task<SfxCodexPageResult> TranslatePageAsync(SfxCodexPage page, IReadOnlyList<SfxCodexTarget> targets, CancellationToken ct)
    {
        using var mat = ReadPage(page.ImagePath);
        var items = new List<SfxCodexItem>();
        var warnings = new List<string>();
        var pending = new List<string>();
        // 가린 자리는 보내는 그림에서만 흰색 (원고는 그대로)
        using var mask = page.Mask is { Count: > 0 } strokes && !mat.Empty() ? SfxMask.Rasterize(mat.Width, mat.Height, strokes) : null;
        foreach (var t in targets)
        {
            ct.ThrowIfCancellationRequested();
            var images = SfxCodexImages.Build(mat, t.Box, mask);
            var first = SfxCodexResult.Validate(await AskAsync(page, t, images, 1, null, ct), t, _source, _target);
            warnings.AddRange(first.Warnings);
            if (!first.Retry)
            {
                items.Add(first.Item!);
                continue;
            }
            var second = SfxCodexResult.Validate(await AskAsync(page, t, images, 2, string.Join(" ", first.Warnings), ct), t, _source, _target);
            warnings.AddRange(second.Warnings);
            // 두 번째도 아니면 대기로 남김
            if (second.Retry)
            {
                warnings.Add($"{page.Name} / {t.RegionId}: 이미지 재판독 후에도 pending으로 남겼습니다.");   // loc:none
                pending.Add(t.RegionId);
            }
            else items.Add(second.Item!);
        }
        return new SfxCodexPageResult(items, warnings, pending);
    }

    /// <summary>한 쪽의 제목·그림 속 글 대상을 차례대로 한 번씩 물음 — 틀린 답은 다시 안 보내고, 못 받은 대상은 까닭을 달아 남기고 다음으로</summary>
    /// <exception cref="InvalidOperationException">원고를 못 읽었거나 지침이 문맥 예산에 안 들어갈 때</exception>
    /// <exception cref="CodexException">로그인 만료·사용 한도 (그 쪽의 결과는 버림)</exception>
    /// <exception cref="OperationCanceledException">취소 (진행 중인 턴은 끊어 달라고 함)</exception>
    public async Task<TextCodexPageResult> TranslateTextsAsync(SfxCodexPage page, IReadOnlyList<TextCodexTarget> targets, CancellationToken ct)
    {
        using var mat = ReadPage(page.ImagePath);
        var items = new List<(string RegionId, TextCodexItem Item)>();
        var misses = new List<TextCodexMiss>();
        // 가린 자리는 보내는 그림에서만 흰색 (원고는 그대로)
        using var mask = page.Mask is { Count: > 0 } strokes && !mat.Empty() ? SfxMask.Rasterize(mat.Width, mat.Height, strokes) : null;
        foreach (var t in targets)
        {
            ct.ThrowIfCancellationRequested();
            var images = TextCodexImages.Build(mat, t.Box, mask);
            // 가린 자리에 닿는 힌트 글은 요청 글에 안 넣음 (가림이 없으면 그대로)
            var asked = mask == null ? t : t with { Hints = Unmasked(t.Hints, mask) };
            // 원문 언어가 아닌 글은 언어를 못 박지 않고 물음
            string source = t.AutoSource ? Auto : _source;
            string answer;
            try
            {
                answer = await RunTurnAsync(() => (TextInput(page, asked, images, source), null), ct, source);
            }
            // 시간 초과·전송 실패는 거절이 아님 — 까닭만 남기고 다음 대상으로 (만료·사용 한도는 던져서 부르는 쪽이 멈춤)
            catch (CodexException ex) when (!ex.AuthExpired && !ex.UsageLimit)
            {
                misses.Add(new TextCodexMiss(t.RegionId, false, ex.Message));
                continue;
            }
            var read = TextCodexResult.Read(answer, images, _target);
            // 글 없음·쓸 수 없는 답이면 거절
            if (Refusal(read) is { } reason) misses.Add(new TextCodexMiss(t.RegionId, true, reason));
            else items.Add((t.RegionId, read.Item!));
        }
        return new TextCodexPageResult(items, misses, [.. misses.Select(m => $"{page.Name} / {m.RegionId}: {m.Reason}")]);
    }

    /// <summary>입력: 쪽·대상·보낼 그림 / 반환: turn/start의 input — 조각·설명·쪽·설명·사용자 글 (Carrot 영역 번역)</summary>
    private JsonArray TextInput(SfxCodexPage page, TextCodexTarget t, TextCodexImageSet images, string source) => new(
        Image(DataUrl(images.CropPng)), Text(TextCodexPrompt.Image1Note(images)),
        Image(DataUrl(images.PagePng)), Text(TextCodexPrompt.Image2Note(images)),
        Text(TextCodexPrompt.UserPrompt(t, images, page.Context, source, _target)));

    /// <summary>입력: 글자 읽기 힌트·가리기 마스크(쪽 크기) / 반환: 자리를 사방 DerivedGrow px 넓혀 쪽 안으로 자른 곳에 가린 픽셀이 없는 힌트 (그림의 가림 규칙과 같음)</summary>
    private static List<TextOcrHint> Unmasked(IReadOnlyList<TextOcrHint> hints, OpenCvSharp.Mat mask)
    {
        var page = new OpenCvSharp.Rect(0, 0, mask.Width, mask.Height);
        int g = SfxMask.DerivedGrow;
        return [.. hints.Where(h => !Touches(new OpenCvSharp.Rect(h.Box.X - g, h.Box.Y - g, h.Box.Width + 2 * g, h.Box.Height + 2 * g) & page))];

        // 쪽 밖이면 빈 자리라 가린 픽셀이 없음
        bool Touches(OpenCvSharp.Rect r)
        {
            using var part = new OpenCvSharp.Mat(mask, r);
            return OpenCvSharp.Cv2.CountNonZero(part) > 0;
        }
    }

    /// <summary>입력: 읽은 답 / 반환: 거절 까닭 (쓸 수 있으면 null) — 문제·글 없음·글이 아니라는 항목·원문이 빈 항목 (Carrot 영역 길이 버리는 항목)</summary>
    private static string? Refusal(TextCodexAnswer a)
    {
        if (a.Problem != null) return a.Problem;
        if (a.NoText || a.Item is not { } item) return Loc.T("ChatGPT가 읽을 글이 없다고 답했다냥.");
        if (item.TextRole == "nontext") return Loc.T("ChatGPT가 글이 아니라고 답했다냥.");
        return item.Source.Length == 0 ? Loc.T("ChatGPT가 원문 없이 번역만 답했다냥.") : null;
    }

    /// <summary>입력: 원고 경로 / 반환: 그림 (없거나 못 열면 빈 그림 — 그림 짓기가 '원본 그림을 못 읽음'으로 막음)</summary>
    private static OpenCvSharp.Mat ReadPage(string path)
    {
        try { return ImgIo.Read(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new OpenCvSharp.Mat(); }
    }

    /// <summary>효과음 후보 하나를 턴 하나로 물음 — 조각·설명·쪽·설명·사용자 글, 답 꼴을 붙임</summary>
    /// <returns>최종 답 글 (앞뒤 공백 뗌)</returns>
    private Task<string> AskAsync(SfxCodexPage page, SfxCodexTarget t, SfxCodexImageSet images, int attempt, string? feedback, CancellationToken ct) =>
        RunTurnAsync(() => (new JsonArray(
            Image(images.CropDataUrl), Text(SfxCodexPrompt.Image1Note(images.CropW, images.CropH, images.CropSrcW, images.CropSrcH)),
            Image(images.PageDataUrl), Text(SfxCodexPrompt.Image2Note(images.PageW, images.PageH)),
            Text(SfxCodexPrompt.UserPrompt(t, page.Context, _source, _target, attempt, feedback))),
            SfxCodexPrompt.Schema(t.RegionId)), ct);

    /// <summary>쪽의 대사를 쪽 그림과 함께 한 턴으로 물음. 시스템 글·답 꼴·추론 강도는 요청의 것</summary>
    /// <returns>턴의 마지막 답</returns>
    /// <exception cref="CodexException">턴 실패·빈 답 (만료·사용 한도는 표시가 붙음)</exception>
    public Task<string> AskDialogueAsync(DialogueTurn turn, CancellationToken ct) =>
        RunTurnAsync(() => (new JsonArray(Image("data:image/jpeg;base64," + Convert.ToBase64String(turn.PageJpeg)), Text(turn.ImageNote), Text(turn.User)), turn.Schema.DeepClone()),
            ct, system: turn.SystemText, effort: turn.Effort);

    /// <summary>새 임시 스레드의 턴 하나를 돌림 (Carrot buildThreadStart·runTurnInThread·extractCompletedTurn)</summary>
    /// <param name="request">스레드를 연 뒤 부름 — turn/start의 input과 답 꼴 (없으면 null — 영역 번역은 안 붙임)</param>
    /// <param name="source">시스템 글의 원문 언어, 없으면 요청 언어 (<see cref="RequestSource"/>)</param>
    /// <param name="system">시스템 글을 통째로 줌 (대사 턴), 없으면 효과음·글의 시스템 글</param>
    /// <param name="effort">이 턴의 추론 강도, 없으면 설정의 강도</param>
    /// <returns>최종 답 글 (앞뒤 공백 뗌)</returns>
    private async Task<string> RunTurnAsync(Func<(JsonArray Input, JsonNode? Schema)> request, CancellationToken ct, string? source = null, string? system = null, string? effort = null)
    {
        var rpc = _server.Rpc;
        var thread = await rpc.RequestAsync("thread/start", new JsonObject
        {
            ["model"] = _model,
            ["cwd"] = _server.WorkDir,
            ["approvalPolicy"] = "never",
            ["sandbox"] = "read-only",
            ["baseInstructions"] = system ?? SfxCodexPrompt.SystemPrompt(source ?? _source, _target),
            ["developerInstructions"] = DeveloperInstructions,
            ["personality"] = "none",
            ["ephemeral"] = true,
            ["serviceName"] = "neko_manga",
            ["config"] = CodexLaunch.TurnConfig(),
        }, RpcWait, ct);
        var threadId = Nested(thread, "thread", "id") ?? throw new CodexException(Loc.T("Codex가 스레드 id를 주지 않았다냥."), "thread/start");
        try
        {
            var (input, schema) = request();
            var start = new JsonObject
            {
                ["threadId"] = threadId,
                ["input"] = input,
                ["model"] = _model,
                ["effort"] = effort ?? _effort,
            };
            // 답 꼴이 있는 요청만 붙임
            if (schema != null) start["outputSchema"] = schema;
            var turn = await rpc.RequestAsync("turn/start", start, RpcWait, ct);
            var turnId = Nested(turn, "turn", "id") ?? throw new CodexException(Loc.T("Codex가 턴 id를 주지 않았다냥."), "turn/start");
            JsonElement done;
            try
            {
                done = await rpc.WaitNotificationAsync("turn/completed", p => Str(p, "threadId") == threadId && Nested(p, "turn", "id") == turnId, TurnTimeout, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 멈추면 턴을 끊어 달라고만 하고 답은 안 기다림 (Carrot)
                Forget(rpc.RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = threadId, ["turnId"] = turnId }, CleanupWait, CancellationToken.None));
                throw;
            }
            return FinalText(done);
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

    private static void Forget(Task task) => task.ContinueWith(x => _ = x.Exception, TaskScheduler.Default);

    private static string DataUrl(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);
    private static JsonObject Image(string url) => new() { ["type"] = "image", ["url"] = url, ["detail"] = "original" };
    private static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray() };

    /// <summary>입력: turn/completed의 params / 반환: 최종 답 — 가장 늦은 final_answer ‖ 가장 늦은 phase null ‖ 마지막 agentMessage (Carrot selectFinalMessage)</summary>
    /// <exception cref="CodexException">턴이 completed가 아니거나 답이 비었을 때</exception>
    internal static string FinalText(JsonElement p)
    {
        var turn = p.TryGetProperty("turn", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
        if (turn.ValueKind != JsonValueKind.Object || Str(turn, "status") != "completed") throw Failure(turn);
        var messages = turn.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object && Str(i, "type") == "agentMessage" && Str(i, "text") != null).ToList()
            : [];
        int pick = messages.FindLastIndex(m => Str(m, "phase") == "final_answer");
        if (pick < 0) pick = messages.FindLastIndex(m => m.TryGetProperty("phase", out var ph) && ph.ValueKind == JsonValueKind.Null);
        if (pick < 0) pick = messages.Count - 1;
        var text = pick >= 0 ? JsText.Trim(Str(messages[pick], "text")!) : "";
        return text.Length > 0 ? text : throw new CodexException(Loc.T("Codex가 빈 답을 돌려줬다냥."), "turn/completed", emptyAnswer: true);
    }

    /// <summary>입력: 끝나지 못한 turn / 반환: 실패 예외 — 만료 · 사용 한도 · 그 밖 (Carrot assertCompletedTurn·readTurnFailure)</summary>
    private static CodexException Failure(JsonElement turn)
    {
        var status = turn.ValueKind == JsonValueKind.Object ? Str(turn, "status") : null;
        var error = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
        var encoded = error.ValueKind == JsonValueKind.Object ? Str(error, "message") ?? "" : "";
        var payload = Record(encoded);
        var upstream = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("error", out var u) && u.ValueKind == JsonValueKind.Object ? u : default;
        var detail = NonEmpty(Str(upstream, "message")) ?? NonEmpty(Str(payload, "message")) ?? NonEmpty(encoded);
        var info = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("codexErrorInfo", out var i) ? i : default;
        // 구조화된 표시가 없을 때만 옛 글머리로 사용 한도를 알아봄
        bool usage = Str(info, null) == "usageLimitExceeded" || Str(upstream, "type") == "usage_limit_reached"
            || (info.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && upstream.ValueKind != JsonValueKind.Object
                && detail != null && detail.StartsWith("You've hit your usage limit.", StringComparison.Ordinal));
        if (CodexAuth.IsExpired(detail)) return new CodexException(CodexAuth.ExpiredMessage, "turn/completed", authExpired: true);
        if (usage)
            return new CodexException(detail != null ? Loc.F($"ChatGPT 사용 한도에 걸렸다냥: {detail}") : Loc.T("ChatGPT 사용 한도에 걸렸다냥."), "turn/completed", usageLimit: true);
        if (detail != null) return new CodexException(Loc.F($"Codex 요청이 실패했다냥: {detail}"), "turn/completed");
        return new CodexException(status == "interrupted" ? Loc.T("Codex 요청이 중단됐다냥.") : Loc.T("Codex 요청이 실패했다냥."), "turn/completed");
    }

    /// <summary>입력: 글 / 반환: '{'로 시작하는 JSON 객체면 그 객체 (아니면 Undefined)</summary>
    private static JsonElement Record(string text)
    {
        if (!JsText.Trim(text).StartsWith('{')) return default;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : default;
        }
        catch (JsonException) { return default; }
    }

    /// <summary>입력: 객체(또는 값)·칸 이름(null이면 값 자체) / 반환: 그 글 (글이 아니면 null)</summary>
    private static string? Str(JsonElement e, string? name)
    {
        if (name != null) e = e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    private static string? Nested(JsonElement e, string obj, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(obj, out var o) ? Str(o, name) : null;

    private static string? NonEmpty(string? s) => s != null && JsText.Trim(s) is { Length: > 0 } t ? t : null;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    /// <summary>조용히 받기 (진행을 안 보임)</summary>
    private sealed class Silent : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) { }
    }
}
