using NekoManga.Core;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;

namespace NekoManga.App;

/// <summary>메인 창의 제목 자동 번역 — 작업 시작 때 로그인 확인, 작업 끝 제목 걸음(TextSendRun)과 끝·멈춤 알림, Codex 준비 확인</summary>
public partial class MainWindow
{
    /// <summary>작업 끝 제목 걸음이 도는 중 (결과 창을 못 열게 막음 — 창의 저장과 제목 결과가 서로 덮지 않게)</summary>
    private bool _titleRunning;
    /// <summary>로그인 확인을 갈아 끼움 (하네스) — 로그인돼 있는지를 돌려줌</summary>
    private static Func<CancellationToken, Task<bool>>? TitleLoginCheck { get; set; }
    /// <summary>글 보내기 실행을 갈아 끼움 (하네스) — 없으면 Codex로 도는 진짜 실행</summary>
    internal static Func<TextSendRun>? TextRunFactory { get; private set; }
    /// <summary>Codex가 준비됐는지를 갈아 끼움 (하네스) — 없으면 설치·로그인 자리를 파일로 봄</summary>
    private static Func<bool>? CodexReadyCheck { get; set; }
    /// <summary>작업 시작 때 로그인 읽기를 기다리는 한도 — 넘으면 이번 작업은 자동 안 함</summary>
    private static readonly TimeSpan TitleLoginLimit = TimeSpan.FromSeconds(10);
    /// <summary>작업이 끝난 뒤 보일 제목 걸음의 경고나 건너뛴 알림 (창 이름·머리 글·경고 — 알림이면 경고 없음), 없거나 멈췄으면 null</summary>
    private (string Title, string Head, IReadOnlyList<string> Warnings)? _titleWarnings;

    /// <summary>입력: 설정 / 반환: Codex가 설치돼 있고 로그인 자리가 있는지 (파일만 봄 — Codex를 띄우지 않음)</summary>
    internal static bool CodexReady(AppSettings s) => CodexReadyCheck?.Invoke() ?? (CodexLaunch.Home() != null && CodexCli.FindExe(s.RuntimeRoot) != null);

    /// <summary>작업 시작 때 정한 제목 자동 번역</summary>
    private enum TitleGate
    {
        /// <summary>보냄 — 로그인돼 있음</summary>
        Send,
        /// <summary>안 보냄 — 한도 안에 읽었는데 로그인이 아님 (작업 끝에 알림)</summary>
        LoggedOut,
        /// <summary>안 보냄 — 조건이 안 맞거나 바쁨·읽기 실패·한도 넘음·멈춤 (알리지 않음)</summary>
        Skip,
    }

    /// <summary>이번 작업이 제목을 자동으로 보낼지 정함 — 번역 켬·설정 켬·번역본 아님·Codex 준비를 먼저 보고, 다 되면 ChatGPT 로그인을 한 번 읽음</summary>
    /// <param name="s">작업의 설정</param>
    /// <returns>보냄 · 로그인 안 됨 (한도 안에 읽었고 로그인이 아님 — 작업 끝에 알림) · 안 보냄 (조건 안 맞음·바쁨·읽기 실패·한도 넘음·멈춤 — 알리지 않음)</returns>
    private async Task<TitleGate> TitleAutoAllowedAsync(AppSettings s, CancellationToken ct)
    {
        // 번역을 끄거나 설정을 끈 작업·번역본 가져오기는 안 봄
        if (!s.EnableTranslate || !s.TitleAutoTranslate || s.UsesTranslatedEdition) return TitleGate.Skip;
        string before = TxtStatus.Text;
        try
        {
            // Codex가 없으면 띄우지 않음 (파일만 봄)
            if (!CodexReady(s)) return TitleGate.Skip;
            TxtStatus.Text = Loc.T("ChatGPT 로그인을 확인하는 중이다냥…");
            // 읽기는 한도까지만 기다림 — 넘으면 읽기만 거두고 작업은 자동 없이 시작
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TitleLoginLimit);
            var read = (TitleLoginCheck ?? (c => TitleLoginAsync(s, c)))(limit.Token);
            // 한도 안에 읽었으면 로그인돼 있는지대로
            if (await Task.WhenAny(read, Task.Delay(Timeout.Infinite, limit.Token)) == read) return await read ? TitleGate.Send : TitleGate.LoggedOut;
            // 취소를 늦게 듣는 읽기는 버림 (뒤늦은 오류는 삼킴)
            _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return TitleGate.Skip;
        }
        catch (Exception) { return TitleGate.Skip; }   // 바쁨·읽기 실패·멈춤은 이번 작업에서 안 보냄
        finally { TxtStatus.Text = before; }
    }

    /// <summary>ChatGPT에 로그인돼 있는지 읽음 (문을 안 기다림 — 다른 Codex 일이 쥐었으면 던짐, 모델 목록은 안 받음)</summary>
    private static async Task<bool> TitleLoginAsync(AppSettings s, CancellationToken ct) =>
        (await Task.Run(() => new CodexAccount(s, _ => false).ReadAsync(ct, waitForGate: false, withModels: false), ct)).LoggedIn;

    /// <summary>반환: 이번 작업이 끝내고 실패하지 않은 쪽 — 번역이 실패해 검열 제거 그림만 저장한 쪽은 뺌 (번호는 목록 차례)</summary>
    private List<SfxPageRef> JobPages() =>
        [.. _rows.Select((r, i) => (Row: r, Index: i)).Where(x => _jobFiles?.Contains(x.Row.Path) == true && x.Row.Done && !x.Row.Failed && !x.Row.Untranslated)
            .Select(x => new SfxPageRef(OutPathOf(x.Row), x.Row.Path, x.Index))];

    /// <summary>작업 끝 제목 걸음 — 끝난 쪽들의 자동 후보를 번역·그림·Codex 지우기로 넣음 (번역·그림 세션 하나씩, 결과 창·효과음 창·가리기 창이 열려 있으면 안 함)</summary>
    /// <param name="s">작업의 설정</param>
    /// <param name="pages">이번 작업이 끝낸 쪽 (실패한 쪽은 뺌)</param>
    /// <returns>상태 줄에 붙일 글, 건너뛰었는지 (건너뛴 알림은 줄 앞에 둠), 원문으로 남은 제목이 있어 볼 만한지. 보낼 제목이 없으면 null</returns>
    private async Task<(string Note, bool Skipped, bool Look)?> RunTitleAutoAsync(AppSettings s, IReadOnlyList<SfxPageRef> pages, CancellationToken ct)
    {
        _titleWarnings = null;
        try
        {
            var sends = await Task.Run(() => TextSendRun.AutoSends(pages));
            // 고른 제목이 없으면 알리지 않음
            if (sends.Count == 0) return null;
            // 결과 창·효과음 창·가리기 창이 열려 있으면 안 보냄 (창의 저장·가림과 제목 결과가 어긋남) — 고른 제목은 창 후보로 남고 알림은 창으로도 (멈췄으면 안 남김)
            if (TitleSkipNote(sends.Count) is { } skip)
            {
                if (!ct.IsCancellationRequested) _titleWarnings = (Loc.T("제목 자동 번역"), skip, []);
                return (skip, true, true);
            }
            TextRunOutcome outcome;
            _titleRunning = true;
            try
            {
                using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();
                var progress = new Progress<string>(t => TxtStatus.Text = t);
                var run = TextRunFactory?.Invoke() ?? new TextSendRun();
                var chapter = SfxPages();   // 앞 쪽 문맥은 목록 전체에서
                outcome = await Task.Run(() => run.RunAsync(s, chapter, sends,
                    TextRunOptions.From(s, image: true, eraseSource: true, TextSendRun.StoreMasks(s, sends.Select(x => x.Page.Source).Distinct(StringComparer.OrdinalIgnoreCase))),
                    progress, ct));
            }
            finally { _titleRunning = false; }
            // 제목을 얹은 쪽의 썸네일·미리보기 ('원본 그대로' 복사본이 png가 된 쪽은 보기 경로도)
            RefreshResultViews();
            RefreshThumbsAfterReletter();
            RefreshSfxLauncher();
            string note = TitleEndText(outcome);
            // 경고는 작업을 다 끝낸 뒤에 따로 보임 (멈췄으면 안 남김 — 창을 닫는 중일 수 있음)
            if (outcome.Warnings.Count > 0 && !ct.IsCancellationRequested) _titleWarnings = (Loc.F($"제목 번역 경고 {outcome.Warnings.Count}개"), note, outcome.Warnings);
            return (note, false, outcome.Stopped || outcome.Refused + outcome.Failed > 0);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (Loc.T("제목 번역을 멈췄다냥 — 남은 제목은 🔊 창에서 보낼 수 있다냥"), false, true); }   // 멈춤은 알리기만 함 (작업 멈춤이 아님)
        catch (Exception ex) { return (Loc.T("제목 자동 번역을 하지 못했다냥: ") + ex.Message, false, true); }   // 작업은 끝났으니 오류로 덮지 않음
    }

    /// <summary>입력: 고른 제목 수 / 반환: 제목 걸음을 건너뛸 까닭의 알림 — 결과 창·가리기 창·효과음 창(후보를 읽는 중도)이 열려 있으면, 아니면 null</summary>
    private string? TitleSkipNote(int n) =>
        OwnedWindows.OfType<ResultWindow>().Any() ? Loc.F($"결과 창이 열려 있어 제목 {n}개를 원문으로 뒀다냥 — 🔊 창에서 보내 줘냥")
        : !_sfxOpening ? null
        : OwnedWindows.OfType<SfxMaskWindow>().Any() ? Loc.F($"가리기 창이 열려 있어 제목 {n}개를 원문으로 뒀다냥 — 🔊 창에서 보내 줘냥")
        : Loc.F($"🔊 창이 열려 있어 제목 {n}개를 원문으로 뒀다냥 — 🔊 창에서 보내 줘냥");

    /// <summary>작업의 finally 뒤에 남겨 둔 제목 걸음의 경고나 건너뛴 알림을 보임 (닫을 때까지 기다림) — 창을 닫는 중이면 버림</summary>
    private void ShowTitleWarnings()
    {
        if (_titleWarnings is not { } w) return;
        _titleWarnings = null;
        // 닫기를 묻는 중이거나 멈추고 닫는 중이면 안 보임
        if (_closeAsking || _closeAfterStop) return;
        ShowWarnings(w.Title, w.Head, w.Warnings);
    }

    /// <summary>입력: 제목 걸음의 결과 / 반환: 끝 글 — 사용자 멈춤·멈춘 까닭·넣은 수·원문으로 남은 수</summary>
    private static string TitleEndText(TextRunOutcome o) =>
        o.Stopped && o.Error == null && o.Done > 0 ? Loc.F($"제목 {o.Done}개를 넣고 멈췄다냥 — 남은 제목은 🔊 창에서 보낼 수 있다냥")
        : o.Stopped && o.Error == null ? Loc.T("제목 번역을 멈췄다냥 — 남은 제목은 🔊 창에서 보낼 수 있다냥")
        : o.Stopped ? Loc.F($"제목 {o.Done}개를 넣고 멈췄다냥 — {o.Error}")
        : o.Refused + o.Failed > 0 ? Loc.F($"제목 {o.Done}개를 그림으로 넣었다냥 — {o.Refused + o.Failed}개는 원문 그대로 뒀다냥")
        : Loc.F($"제목 {o.Done}개를 그림으로 넣었다냥");

    /// <summary>작업 끝 상태 줄에 붙일 제목 알림 — 로그인이 안 돼 원문으로 둔 제목 후보 수·다른 언어로 들어가 있는 제목·그림 속 글 수 (못 세면 안 붙임)</summary>
    /// <param name="s">작업의 설정</param>
    /// <param name="gate">작업 시작 때 정한 제목 자동 번역</param>
    /// <returns>알림 글들, 알릴 것이 없으면 빈 목록</returns>
    private async Task<IReadOnlyList<string>> JobTitleNotesAsync(AppSettings s, TitleGate gate)
    {
        // 번역을 끈 작업은 끝난 제목을 얹지 않아 안 셈
        if (!s.EnableTranslate) return [];
        var pages = JobPages();
        string target = s.TranslateTarget;
        try
        {
            // 쪽마다 글 기록을 한 번만 읽음 (제목 후보는 로그인이 안 돼 자동으로 안 보낸 작업만 셈)
            var (waiting, other) = await Task.Run(() => TextSendRun.JobNotes(pages, target, gate == TitleGate.LoggedOut));
            var notes = new List<string>();
            // 로그인이 안 돼 원문으로 둔 제목 후보 — 이번 작업의 제목은 창에서 보냄 (다음 작업부터 자동)
            if (waiting > 0) notes.Add(Loc.F($"제목 후보 {waiting}개는 원문으로 뒀다냥 — ChatGPT에 로그인하면 다음 작업부터 자동으로 넣는다냥 (⚙ 설정 → ✨ 추가 기능 → ChatGPT 계정), 이번 제목은 🔊 창에서 보내 줘냥"));
            // 지금 목표 언어와 다른 언어로 끝난 제목·그림 속 글
            if (other > 0) notes.Add(Loc.F($"제목·그림 속 글 {other}개가 다른 언어로 들어가 있다냥 — 🔊 창에서 다시 보내 줘냥"));
            return notes;
        }
        catch (Exception) { return []; }   // 세지 못하면 알리지 않음
    }

    /// <summary>멈춤·오류로 끝난 작업의 꼬리 글 — 끝난 쪽에서 고른 자동 제목이 원문으로 남은 수 (자동이 아니거나 창을 닫는 중이거나 못 세면 빈 글)</summary>
    /// <param name="s">작업의 설정</param>
    private async Task<string> UnsentTitlesNoteAsync(AppSettings s)
    {
        // 자동이 아닌 작업·창을 닫는 중이면 안 셈
        if (!s.TitleAutoOn || _closeAsking || _closeAfterStop) return "";
        var pages = JobPages();
        try
        {
            int n = await Task.Run(() => TextSendRun.AutoSends(pages).Count);
            return n > 0 ? Loc.F($" · 제목 {n}개는 원문 그대로다냥 — 🔊 창에서 보내 줘냥") : "";
        }
        catch (Exception) { return ""; }   // 세지 못하면 알리지 않음
    }
}
