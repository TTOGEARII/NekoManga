using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Codex;

/// <summary>계정이 쓸 수 있는 Codex 모델 (숨김·모르는 강도는 뺀 것)</summary>
/// <param name="Efforts">고를 수 있는 추론 강도</param>
/// <param name="DefaultEffort">모델의 기본 강도 (Efforts 안)</param>
public sealed record CodexModel(string Id, string DisplayName, IReadOnlyList<string> Efforts, string DefaultEffort, bool IsDefault);

/// <summary>계정 카드에 보일 상태</summary>
/// <param name="Installed">실행 파일이 영수증대로 있음</param>
/// <param name="LoggedIn">ChatGPT 계정으로 로그인됨</param>
/// <param name="AuthError">로그인 만료·취소 안내, 없으면 null</param>
public sealed record CodexAccountState(bool Installed, bool LoggedIn, string? Email, string? Plan, IReadOnlyList<CodexModel> Models, string? AuthError);

/// <summary>로그인 단계 (Carrot cli-downloading·codex-auth-opening-browser·waiting-for-user)</summary>
public enum CodexLoginPhase { Downloading, OpeningBrowser, WaitingForUser }

/// <summary>로그인 진행</summary>
/// <param name="Bytes">받은 바이트 (Downloading)</param>
/// <param name="Total">받을 바이트 (Downloading)</param>
public sealed record CodexLoginProgress(CodexLoginPhase Phase, long Bytes = 0, long Total = 0);

/// <summary>Codex 계정 — 읽기·로그인·취소·로그아웃 (Carrot codexAccountIpc 흐름, 일마다 서버 하나)</summary>
/// <param name="openBrowser">로그인 주소를 브라우저로 엶, 못 열면 false</param>
public sealed class CodexAccount(AppSettings settings, Func<string, bool> openBrowser)
{
    private static readonly TimeSpan RpcWait = TimeSpan.FromSeconds(30), LoginWait = TimeSpan.FromMinutes(10), CancelWait = TimeSpan.FromSeconds(5);
    private const int MaxModels = 500;

    /// <summary>clientInfo.version (앱 판)</summary>
    internal static string AppVersion => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>계정 상태를 읽음 (갱신 없이 — 판정 R2), 로그인됐으면 모델 목록까지</summary>
    /// <param name="waitForGate">이 앱의 다른 Codex 일(번역 등)이 끝나길 기다릴지 — 설정 카드는 안 기다림</param>
    /// <param name="withModels">모델 목록도 받을지 — 로그인만 보는 확인은 안 받음 (빈 목록)</param>
    /// <returns>상태 — 설치 안 됐거나 시험 실행(설정 사본)이면 띄우지 않고 로그아웃</returns>
    /// <exception cref="CodexBusyException">다른 NekoManga 창이 쓰는 중 (기다리지 않으면 이 앱의 다른 일도)</exception>
    /// <exception cref="CodexException">읽기 실패 (만료는 상태의 AuthError로)</exception>
    public async Task<CodexAccountState> ReadAsync(CancellationToken ct, bool waitForGate = true, bool withModels = true)
    {
        var exe = CodexCli.FindExe(settings.RuntimeRoot);
        // 설치 안 됐거나 안전망이면 띄우지 않음
        if (exe == null || CodexLaunch.Home() is not { } home) return LoggedOut(exe != null);
        await using var server = await CodexServer.StartAsync(new(home, exe, AppVersion), ct, waitForGate);
        return await ReadWithAsync(server, ct, withModels);
    }

    /// <summary>ChatGPT로 로그인 — 실행 파일이 없으면 먼저 받음, 브라우저를 열고 완료를 10분까지 기다림</summary>
    /// <param name="progress">단계·받기 진행</param>
    /// <returns>로그인 뒤 상태</returns>
    /// <exception cref="OperationCanceledException">취소 — 서버를 바로 끄고 글 없음 (Carrot runtime-m3)</exception>
    /// <exception cref="CodexException">로그인 실패 (로그인 대기를 거둔 뒤)</exception>
    public async Task<CodexAccountState> LoginAsync(IProgress<CodexLoginProgress> progress, CancellationToken ct)
    {
        var home = CodexLaunch.Home() ?? throw new CodexException(Loc.T("시험 실행(설정 사본)에서는 진짜 로그인을 쓰지 않는다냥 — NEKO_CODEX_HOME을 걸어 줘냥."));
        var exe = CodexCli.FindExe(settings.RuntimeRoot)
            ?? await CodexCli.InstallAsync(settings.RuntimeRoot, new Relay<InstallProgress>(p => progress.Report(new(CodexLoginPhase.Downloading, p.BytesDone, p.BytesTotal))), ct);
        await using var server = await CodexServer.StartAsync(new(home, exe, AppVersion), ct);
        using var stop = ct.Register(server.KillNow);
        string? loginId = null;
        try
        {
            progress.Report(new(CodexLoginPhase.OpeningBrowser));
            var start = await server.Rpc.RequestAsync("account/login/start",
                new JsonObject { ["type"] = "chatgpt", ["useHostedLoginSuccessPage"] = true, ["appBrand"] = "codex" }, RpcWait, ct);
            loginId = Text(start, "loginId");
            var url = Text(start, "authUrl");
            if (loginId == null || url == null) throw new CodexException(Loc.T("Codex가 올바른 로그인 주소를 주지 않았다냥."));
            if (CodexAuth.CheckLoginUrl(url) is { } bad) throw new CodexException(bad);
            if (!openBrowser(url)) throw new CodexException(Loc.T("브라우저를 열지 못했다냥."));
            progress.Report(new(CodexLoginPhase.WaitingForUser));
            var done = await server.Rpc.WaitNotificationAsync("account/login/completed", p => Text(p, "loginId") == loginId, LoginWait, ct);
            // 실패면 서버가 준 글, 없으면 Carrot과 같은 뜻의 글
            if (!(done.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True))
                throw new CodexException(Text(done, "error") ?? Loc.T("Codex 로그인이 끝나지 않았다냥."));
            return await ReadWithAsync(server, ct);
        }
        catch (Exception ex) when (ct.IsCancellationRequested)
        {
            // 취소: 바로 끔 (등록한 끄기가 풀린 뒤일 수 있어 여기서도), 끈 서버의 오류는 취소로 (글 없음)
            server.KillNow();
            if (ex is OperationCanceledException) throw;
            throw new OperationCanceledException(ct);
        }
        catch (CodexException) when (loginId != null && !ct.IsCancellationRequested)
        {
            // 실패한 로그인 대기를 거둠 (답·오류는 무시)
            try { await server.Rpc.RequestAsync("account/login/cancel", new JsonObject { ["loginId"] = loginId }, CancelWait, CancellationToken.None); }
            catch (CodexException) { }
            throw;
        }
    }

    /// <summary>로그아웃 뒤 다시 읽음 (확인 창 없음 — Carrot과 같음)</summary>
    /// <returns>로그아웃 뒤 상태</returns>
    public async Task<CodexAccountState> LogoutAsync(CancellationToken ct)
    {
        var exe = CodexCli.FindExe(settings.RuntimeRoot);
        if (exe == null || CodexLaunch.Home() is not { } home) return LoggedOut(exe != null);
        await using var server = await CodexServer.StartAsync(new(home, exe, AppVersion), ct);
        await server.Rpc.RequestAsync("account/logout", null, RpcWait, ct);
        return await ReadWithAsync(server, ct);
    }

    private static CodexAccountState LoggedOut(bool installed, string? authError = null) => new(installed, false, null, null, [], authError);

    /// <summary>account/read → chatgpt면 model/list (쪽마다 100개, 500개까지)</summary>
    /// <param name="withModels">모델 목록도 받을지 — 아니면 빈 목록</param>
    private static async Task<CodexAccountState> ReadWithAsync(CodexServer server, CancellationToken ct, bool withModels = true)
    {
        JsonElement read;
        try { read = await server.Rpc.RequestAsync("account/read", new JsonObject { ["refreshToken"] = false }, RpcWait, ct); }
        catch (CodexException ex) when (ex.AuthExpired) { return LoggedOut(true, ex.Message); }
        // ChatGPT 계정만 로그인으로 봄 (forced_login_method=chatgpt)
        if (!read.TryGetProperty("account", out var account) || account.ValueKind != JsonValueKind.Object || Text(account, "type") != "chatgpt")
            return LoggedOut(true);
        return new(true, true, Cap(Text(account, "email"), 320), Cap(Text(account, "planType"), 120), withModels ? await ListModelsAsync(server, ct) : [], null);
    }

    /// <summary>model/list를 쪽마다 100개씩 500개까지 읽어 다듬음 (계정 카드·효과음 번역 세션이 같이 씀)</summary>
    internal static async Task<IReadOnlyList<CodexModel>> ListModelsAsync(CodexServer server, CancellationToken ct)
    {
        var items = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var page = await server.Rpc.RequestAsync("model/list",
                new JsonObject { ["cursor"] = cursor, ["limit"] = 100, ["includeHidden"] = false }, RpcWait, ct);
            if (page.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array) items.AddRange(data.EnumerateArray());
            cursor = Text(page, "nextCursor");
        }
        while (cursor != null && items.Count < MaxModels);
        return CodexAuth.NormalizeModels(items);
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    private static string? Cap(string? s, int max) => s is { Length: > 0 } && s.Length > max ? s[..max] : s;

    /// <summary>받기 진행을 바로 넘김 (Progress&lt;T&gt;는 차례가 섞일 수 있음)</summary>
    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
