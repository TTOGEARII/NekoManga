namespace NekoManga.Core.Codex;

/// <summary>계정 카드 단추의 단계 (Carrot accountRuntimePresentation)</summary>
public enum CodexCardStage { Connect, Download, RetryDownload, Downloading, SigningIn }

/// <summary>계정 카드에 보일 글 — 단계 차례는 Carrot 그대로, 글은 Carrot 뜻을 NekoManga 말투로</summary>
public static class CodexCard
{
    /// <summary>단추 단계: 진행 중 → 눌렀는데 진행이 아직 → 없다고 확인 안 됨(설치됨·아직 모름)이면 로그인 → 없음(실패 뒤면 다시 받기)</summary>
    /// <param name="activity">로그인 진행, 없으면 null</param>
    /// <param name="loginClicked">로그인을 눌렀는지 (진행이 오기 전)</param>
    /// <param name="lastLoginFailed">지난 로그인이 실패했는지 (취소는 빼고)</param>
    public static CodexCardStage Stage(CodexAccountState? state, CodexLoginProgress? activity, bool loginClicked, bool lastLoginFailed)
    {
        if (activity != null) return activity.Phase == CodexLoginPhase.Downloading ? CodexCardStage.Downloading : CodexCardStage.SigningIn;
        bool missing = state is { Installed: false };
        if (loginClicked) return missing ? CodexCardStage.Downloading : CodexCardStage.SigningIn;
        if (!missing) return CodexCardStage.Connect;
        return lastLoginFailed ? CodexCardStage.RetryDownload : CodexCardStage.Download;
    }

    /// <summary>단추 글 — 로그인됐으면 로그아웃</summary>
    public static string Button(CodexAccountState? state, CodexCardStage stage, bool loggingOut)
    {
        if (state is { LoggedIn: true }) return loggingOut ? Loc.T("로그아웃 중…") : Loc.T("로그아웃");
        return stage switch
        {
            CodexCardStage.Connect => Loc.T("ChatGPT로 로그인"),
            CodexCardStage.RetryDownload => Loc.T("다시 내려받고 ChatGPT로 로그인"),
            CodexCardStage.Downloading => Loc.T("내려받는 중…"),
            CodexCardStage.SigningIn => Loc.T("브라우저 로그인 대기 중…"),
            _ => Loc.T("내려받고 ChatGPT로 로그인"),
        };
    }

    /// <summary>상태 줄 — 첫 읽기 중·로그인(메일 ‖ 연결됨)·로그인 안 됨</summary>
    public static string Status(CodexAccountState? state, bool loading)
    {
        if (loading) return Loc.T("인증 상태 확인 중이다냥…");
        if (state is { LoggedIn: true }) return state.Email ?? Loc.T("ChatGPT 연결됨");
        return Loc.T("로그인되지 않았다냥");
    }

    /// <summary>플랜 줄 (로그인됐고 플랜이 있을 때만)</summary>
    public static string? Plan(CodexAccountState? state) => state is { LoggedIn: true, Plan: { Length: > 0 } plan } ? Loc.F($"{plan} 플랜") : null;

    /// <summary>안내 칸 (Carrot AccountRuntimeSetup) — 진행 중이면 없음, 실패면 제목 + 글, 실행 파일이 없으면 그 안내</summary>
    /// <param name="busy">로그인 진행 중</param>
    /// <param name="failed">지난 로그인이 실패함 (취소는 빼고)</param>
    /// <param name="error">실패 글</param>
    public static string? Panel(CodexAccountState? state, bool busy, bool failed, string? error)
    {
        if (busy) return null;
        bool missing = state is { Installed: false };
        if (failed) return (missing ? Loc.T("Codex 실행 파일을 내려받지 못했다냥") : Loc.T("Codex 연결을 완료하지 못했다냥")) + (error is { Length: > 0 } ? "\n" + error : "");
        return missing ? Loc.T("Codex 실행 파일이 아직 없다냥") : null;
    }

    /// <summary>진행 줄 (받기는 % — 크기를 모르면 줄임표)</summary>
    public static string? Progress(CodexLoginProgress? activity) => activity?.Phase switch
    {
        CodexLoginPhase.Downloading when activity.Total > 0 => Loc.F($"Codex 실행 파일을 받는 중이다냥 — {(int)(activity.Bytes * 100 / activity.Total)}%"),
        CodexLoginPhase.Downloading => Loc.T("Codex 실행 파일을 받는 중이다냥…"),
        CodexLoginPhase.OpeningBrowser => Loc.T("로그인 페이지를 여는 중이다냥…"),
        CodexLoginPhase.WaitingForUser => Loc.T("브라우저 로그인을 기다리는 중이다냥…"),
        _ => null,
    };

    /// <summary>추론 강도 이름 (Carrot settings.options.reasoning)</summary>
    public static string EffortLabel(string effort) => effort switch
    {
        "none" => Loc.T("없음"),
        "low" => Loc.T("낮음"),
        "medium" => Loc.T("중간"),
        "high" => Loc.T("높음"),
        "xhigh" => Loc.T("매우 높음"),
        "max" => Loc.T("최대"),
        "ultra" => "Ultra",   // loc:none
        _ => effort,
    };
}
