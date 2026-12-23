using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NekoManga.Core;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using Button = Wpf.Ui.Controls.Button;
using Path = System.IO.Path;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace NekoManga.App;

/// <summary>메인 창의 효과음·글 번역 (Carrot 방식) — 번역 카드의 런처와 배지(다른 방식에서는 제목·그림 속 글만), 효과음·글 창 → (보내기 전 가리기) → 효과음 실행 → 글 보내기 → 끝 상태</summary>
public partial class MainWindow
{
    /// <summary>효과음 번역이 도는 중 (결과 창을 못 열게 막음 — 창의 저장과 번역 결과가 서로 덮지 않게)</summary>
    private bool _sfxRunning;
    /// <summary>효과음 창을 여는 중이거나 열려 있음 (연달아 눌러 겹쳐 열거나 그사이 결과 창을 열지 않게)</summary>
    private bool _sfxOpening;
    /// <summary>마지막으로 연 효과음 창이 효과음도 보는지 (그 흐름의 상태 글이 '효과음'·'제목·글'을 고름)</summary>
    private bool _sfxFlowKinds;
    private int _sfxPending, _sfxCountGen;
    private DispatcherTimer? _sfxCountTimer;
    /// <summary>다른 방식에서 런처를 보일지 — Codex가 준비됐고 글 상자(대기·끝남·거절된 것도)가 있음 (셀 때마다 다시 정함, 목록이 비면 잊음)</summary>
    private bool _textLauncher;
    /// <summary>번역 실행을 갈아 끼움 (하네스가 반사로 넣음) — 없으면 Codex로 도는 진짜 실행</summary>
    private static Func<SfxTranslateRun>? SfxRunFactory { get; set; }
    /// <summary>로그인 확인을 갈아 끼움 (하네스) — 문제의 까닭을 돌려주고 없으면 null</summary>
    private static Func<CancellationToken, Task<string?>>? SfxLoginCheck { get; set; }

    /// <summary>창에 효과음 후보도 올리는지 — 풍선 밖 효과음이 Carrot 방식(Review)</summary>
    private static bool SfxKindsOn => App.Settings is { SfxMode: "Review", TranslateBubbleOnly: true };

    /// <summary>런처가 보이는지 — 목록에 쪽이 있고, 풍선 밖 효과음이 Carrot 방식이거나 다른 방식이면 Codex가 준비돼 있고 글 상자가 있을 때(뒤에서 센 값)</summary>
    private bool SfxLauncherOn => _rows.Count > 0 && (SfxKindsOn || _textLauncher);

    private List<SfxPageRef> SfxPages() => [.. _rows.Select((r, i) => new SfxPageRef(OutPathOf(r), r.Path, i))];

    /// <summary>런처의 보임을 맞추고 배지 수를 조금 뒤에 다시 셈 (목록이 연달아 바뀔 때 한 번만)</summary>
    private void RefreshSfxLauncher()
    {
        // 목록이 비면 다른 방식의 보임을 잊고 도는 셈도 버림 (새 목록에 옛 배지가 비치지 않게)
        if (_rows.Count == 0) { _textLauncher = false; _sfxCountGen++; }
        BtnSfx.Visibility = SfxLauncherOn ? Visibility.Visible : Visibility.Collapsed;
        if (_sfxCountTimer == null)
        {
            _sfxCountTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _sfxCountTimer.Tick += async (_, _) =>
            {
                _sfxCountTimer.Stop();
                if (_rows.Count == 0) return;
                int gen = ++_sfxCountGen;
                var pages = SfxPages();
                bool sfxKinds = SfxKindsOn;
                var settings = App.Settings;
                (int Pending, bool Text) n;
                try { n = await Task.Run(() => CountLauncher(pages, sfxKinds, settings)); }
                catch { n = (0, false); }
                if (gen != _sfxCountGen) return;
                // 다른 방식은 센 뒤에 보일지 정함
                _textLauncher = !sfxKinds && n.Text;
                BtnSfx.Visibility = SfxLauncherOn ? Visibility.Visible : Visibility.Collapsed;
                if (!SfxLauncherOn) return;
                _sfxPending = n.Pending;
                // 0이면 숫자 없이 흐리게 (그래도 열림)
                BtnSfx.Content = n.Pending > 0 ? $"🔊 {n.Pending}" : "🔊";   // loc:none
                BtnSfx.Opacity = n.Pending > 0 ? 1 : 0.55;
                UiText.Bind(BtnSfx, ToolTipProperty, () => sfxKinds ? Loc.F($"효과음·글 번역 실행 — 대기 {_sfxPending}개") : Loc.F($"제목·글 번역 실행 — 대기 {_sfxPending}개"));
                UiText.Bind(MnuSfxRun, HeaderedItemsControl.HeaderProperty, () => sfxKinds ? Loc.T("효과음·글 번역 실행…") : Loc.T("제목·글 번역 실행…"));
            };
        }
        _sfxCountTimer.Stop();
        _sfxCountTimer.Start();
    }

    /// <summary>입력: 쪽들·효과음을 보는지·설정 / 반환: 배지 수(대기 효과음 + 대기 글)와 글 상자(대기·끝남·거절된 것도)가 있는지 — 다른 방식은 Codex가 준비 안 됐으면 기록을 안 읽음 (뒤에서 부름)</summary>
    private static (int Pending, bool Text) CountLauncher(IReadOnlyList<SfxPageRef> pages, bool sfxKinds, AppSettings s)
    {
        // 다른 방식은 Codex가 없으면 안 보임 (파일만 봄)
        if (!sfxKinds && !CodexReady(s)) return (0, false);
        // 다른 언어로 끝난 글도 대기 글로 셈
        var draft = SfxReviewDraft.Build(pages, sfxKinds, target: s.TranslateTarget);
        // 끝난 글·거절된 글도 셈 (창에서 되돌리기·다시 보내기에 닿게)
        bool text = draft.Pages.Any(p => p.Boxes.Any(b => b.Kind != SfxKind.Sfx));
        return (draft.CandidateCount + draft.TextCandidateCount, text);
    }

    /// <summary>지금 효과음 번역을 시작할 수 없는 까닭 (효과음 창이 열려 있는 동안 다시 물음)</summary>
    private string? SfxBusyReason() =>
        _updating ? Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥")
        : _cts != null || !BtnRun.IsEnabled ? Loc.T("다른 작업이 도는 중이다냥 — 끝난 뒤에 번역할 수 있다냥.")   // [시작]이 꺼져 있으면 번역 표 들여오기 같은 다른 일이 결과물을 쓰는 중
        : null;

    /// <summary>ChatGPT 로그인을 확인함 (모델 목록은 안 받음)</summary>
    /// <returns>문제의 까닭, 로그인돼 있으면 null</returns>
    /// <exception cref="CodexBusyException">다른 Codex 일이 문을 쥠 (창이 그 일이 끝난 뒤 다시 확인함)</exception>
    private static async Task<string?> SfxLoginProblemAsync(CancellationToken ct)
    {
        try
        {
            var state = await Task.Run(() => new CodexAccount(App.Settings, _ => false).ReadAsync(ct, waitForGate: false, withModels: false), ct);
            return state.LoggedIn ? null : Loc.T("ChatGPT 로그인이 필요하다냥 — ⚙ 설정 → 💬 번역 → ChatGPT 계정에서 로그인해 줘냥.");
        }
        catch (OperationCanceledException) { throw; }
        catch (CodexBusyException) { throw; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>🔊 — 효과음 창을 열고, [번역]을 누르면 (가리기를 켰으면 가릴 곳을 확인한 뒤) 번역을 돌림</summary>
    private async void BtnSfx_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0 || _sfxRunning || _sfxOpening) return;
        // 작업 끝 제목 걸음이 도는 동안은 안 엶 (그 걸음이 기록·Codex 문을 쥠)
        if (_titleRunning) { TxtStatus.Text = Loc.T("제목 자동 번역 중이다냥 — 끝난 뒤에 열어 줘냥"); return; }
        if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = SfxKindsOn ? Loc.T("결과 창이 열려 있다냥 — 닫고 효과음 번역을 열어 줘냥") : Loc.T("결과 창이 열려 있다냥 — 닫고 제목·글 번역을 열어 줘냥"); return; }
        _sfxOpening = true;
        try
        {
            var pages = SfxPages();
            bool sfxKinds = _sfxFlowKinds = SfxKindsOn;   // 다른 방식은 제목·그림 속 글만 (이 흐름의 상태 글도 따름)
            bool codexReady = CodexReady(App.Settings);   // 준비됐으면 글 기록이 없는 쪽에도 글 상자를 그림
            string target = App.Settings.TranslateTarget;   // 다른 언어로 끝난 글은 안 끝난 것처럼 고름
            SfxReviewDraft draft;
            // 후보를 읽는 동안 상태 줄·기다림 커서로 알림 (글 기록이 있는 쪽마다 원고를 다 읽어 큰 권은 몇 초 걸림)
            string before = TxtStatus.Text, reading = sfxKinds ? Loc.T("효과음·글 후보를 읽는 중이다냥…") : Loc.T("제목·글 후보를 읽는 중이다냥…");
            TxtStatus.Text = reading;
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            try { draft = await Task.Run(() => SfxReviewDraft.Build(pages, sfxKinds, codexReady, target)); }
            catch (Exception ex) { TxtStatus.Text = (sfxKinds ? Loc.T("효과음 후보를 읽지 못했다냥: ") : Loc.T("제목·글 후보를 읽지 못했다냥: ")) + ex.Message; return; }
            finally
            {
                System.Windows.Input.Mouse.OverrideCursor = null;
                // 넣어 둔 읽는 중 글이 그대로면 앞 글로 (창을 닫고 끝나도 '읽는 중'이 안 남게)
                if (TxtStatus.Text == reading) TxtStatus.Text = before;
            }
            // 후보를 읽는 사이 결과 창이 열렸으면 그만둠
            if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = sfxKinds ? Loc.T("결과 창이 열려 있다냥 — 닫고 효과음 번역을 열어 줘냥") : Loc.T("결과 창이 열려 있다냥 — 닫고 제목·글 번역을 열어 줘냥"); return; }
            var window = new SfxReviewWindow(draft, sfxKinds, App.Settings, SfxBusyReason, SfxLoginCheck ?? SfxLoginProblemAsync) { Owner = this };
            bool saved = window.ShowDialog() == true;
            // 창에서 원문으로 되돌린 쪽은 결과물이 바뀜 (닫기·취소여도)
            if (window.ChangedResults)
            {
                RefreshThumbsAfterReletter();
                ShowPreview(FileList.SelectedItem as FileRow);
            }
            if (!saved || window.Commit is not { } commit) { RefreshSfxLauncher(); return; }
            var options = window.Options;
            if (commit.Selected.Count > 0 && App.Settings.SfxSendMask)
            {
                // 보내기 전에 보낼 쪽(효과음·제목·그림 속 글이 있는 쪽 모두)마다 가릴 곳을 확인 (닫으면 보내지 않음)
                var mask = new SfxMaskWindow([.. commit.Selected.Select(p => p.Source)], job: true) { Owner = this };
                if (mask.ShowDialog() != true || mask.Approved == null)
                {
                    TxtStatus.Text = sfxKinds ? Loc.T("그림 보내기를 취소했다냥 — 효과음·글 후보는 그대로다냥.") : Loc.T("그림 보내기를 취소했다냥 — 제목·글 후보는 그대로다냥.");
                    RefreshSfxLauncher();
                    return;
                }
                options = options with { Masks = mask.Approved };
            }
            await RunSfxAsync(pages, commit, options, sfxKinds);
        }
        finally { _sfxOpening = false; }
    }

    /// <summary>효과음·글 번역을 메인 창의 작업으로 돌리고 끝 상태를 알림 — 효과음 대상이 있으면 효과음 실행을 먼저, 그 뒤 제목·그림 속 글을 글 보내기로 (상태 줄·경고는 합침)</summary>
    /// <param name="sfxKinds">효과음 후보도 보는 창이었는지 (아니면 글이 제목·글만 말함)</param>
    private async Task RunSfxAsync(List<SfxPageRef> pages, SfxCommit commit, SfxRunOptions options, bool sfxKinds)
    {
        if (SfxBusyReason() is { } busy) { TxtStatus.Text = busy; return; }
        if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = sfxKinds ? Loc.T("결과 창이 열려 있다냥 — 닫고 효과음 번역을 열어 줘냥") : Loc.T("결과 창이 열려 있다냥 — 닫고 제목·글 번역을 열어 줘냥"); return; }
        bool sfx = commit.Selected.Any(p => p.Targets.Count > 0);
        var sends = TextSends(commit);
        // 보낼 것이 없으면 창의 편집만 저장한 것 ([검토 완료]) — 다른 방식의 창은 제목·글만
        if (!sfx && sends.Count == 0)
        {
            TxtStatus.Text = sfxKinds ? Loc.T("효과음·글 검토를 저장했다냥.") : Loc.T("제목·글 검토를 저장했다냥.");
            RefreshSfxLauncher();
            return;
        }
        var cts = _cts = new CancellationTokenSource();
        var jobDone = _jobDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);   // 도는 중에 창을 닫으면 멈추고 닫음 (OnClosing)
        BtnReviewSheet.IsEnabled = false; BtnRun.IsEnabled = false; BtnViewResult.IsEnabled = false; BtnEditThis.IsEnabled = false; BtnSfx.IsEnabled = false;
        BtnStop.IsEnabled = true;
        _sfxRunning = true;
        SfxRunOutcome? outcome = null;
        TextRunOutcome? text = null;
        try
        {
            using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();
            var settings = App.Settings.ShallowClone();
            // 효과음이 먼저 (효과음 실행이 쪽의 판을 봄 — 글을 먼저 넣으면 그 쪽이 '바뀐 쪽'이 됨)
            if (sfx)
            {
                TxtStatus.Text = Loc.T("효과음 번역 준비 중이다냥…");
                var progress = new Progress<SfxRunProgress>(p => TxtStatus.Text =
                    p.Drawing ? Loc.F($"효과음 그리는 중이다냥 ({p.Page + 1}/{p.PageTotal}) — {Path.GetFileName(p.File)}")
                    : p.Erasing ? Loc.F($"효과음 원문 지우는 중이다냥 ({p.Page + 1}/{p.PageTotal}) — {Path.GetFileName(p.File)}")
                    : p.Done ? Loc.F($"효과음 번역 중이다냥 ({p.Page}/{p.PageTotal}) — {Path.GetFileName(p.File)}: {p.Translated}개 번역")
                    : Loc.F($"효과음 번역 중이다냥 ({p.Page + 1}/{p.PageTotal}) — {Path.GetFileName(p.File)}"));
                var run = SfxRunFactory?.Invoke() ?? new SfxTranslateRun();
                // 효과음 실행에는 효과음 대상이 있는 쪽만 (진행 글의 쪽 수가 맞게)
                var sfxCommit = commit with { Selected = [.. commit.Selected.Where(p => p.Targets.Count > 0)] };
                outcome = await Task.Run(() => run.RunAsync(settings, pages, sfxCommit, options, progress, cts.Token));
            }
            // 그 뒤 제목·그림 속 글 — 창의 결과 형태·원문 지우기·가림을 그대로 (효과음을 멈췄으면 안 보냄)
            if (sends.Count > 0 && !cts.IsCancellationRequested)
            {
                TxtStatus.Text = Loc.T("제목·글 번역 준비 중이다냥…");
                var progress = new Progress<string>(t => TxtStatus.Text = t);
                var run = TextRunFactory?.Invoke() ?? new TextSendRun();
                var textOptions = TextRunOptions.From(settings, options.Image, options.EraseSource, options.Masks);
                text = await Task.Run(() => run.RunAsync(settings, pages, sends, textOptions, progress, cts.Token));
            }
        }
        catch (Exception ex) { TxtStatus.Text = (sfxKinds ? Loc.T("효과음 번역 실패: ") : Loc.T("제목·글 번역 실패: ")) + ex.Message; }
        finally
        {
            _cts = null;
            _sfxRunning = false;
            BtnReviewSheet.IsEnabled = true; BtnRun.IsEnabled = true; BtnViewResult.IsEnabled = true; BtnEditThis.IsEnabled = true; BtnSfx.IsEnabled = true;
            BtnStop.IsEnabled = false;
            jobDone.TrySetResult();
        }
        // 글 보내기가 '원본 그대로' 복사본을 png로 바꾼 쪽은 보기 경로도
        if (text != null) RefreshResultViews();
        RefreshThumbsAfterReletter();
        ShowPreview(FileList.SelectedItem as FileRow);
        RefreshSfxLauncher();
        if (outcome == null && text == null) return;
        string end = SfxEndText(outcome, text);
        TxtStatus.Text = end;
        // 경고는 한 창에 모아 보임 (창을 닫는 중이면 안 띄움 — 상태 줄은 그대로)
        var warnings = (outcome?.Warnings ?? []).Concat(text?.Warnings ?? []).ToList();
        if (warnings.Count > 0 && !_closeAsking && !_closeAfterStop) ShowWarnings(WarningsTitle(outcome, text, warnings.Count), end, warnings);
    }

    /// <summary>끝 상태의 글 (Carrot: 완료·부분 완료·실패·취소)</summary>
    private static string SfxEndText(SfxRunOutcome o) => o.State switch
    {
        SfxRunState.Completed => Loc.F($"효과음 번역 완료 — 효과음 {o.Translated}개 번역 · {o.Remaining}개 대기") + DrawnText(o),
        SfxRunState.Partial => Loc.F($"효과음 번역 일부 완료 — 효과음 {o.Translated}개 번역 · {o.Remaining}개 대기") + DrawnText(o) + (o.Error == null ? "" : " · " + o.Error),
        SfxRunState.Cancelled => Loc.F($"효과음 번역을 멈췄다냥 — 그 전의 {o.Translated}개는 저장했고 번역 안 한 후보는 그대로다냥."),
        _ => Loc.T("효과음 번역 실패: ") + (o.Error ?? Loc.T("효과음 번역을 시작하지 못했다냥.")),
    };

    /// <summary>그림으로 그린 수의 꼬리 글 (없으면 빈 글)</summary>
    private static string DrawnText(SfxRunOutcome o) => o.Drawn > 0 ? Loc.F($" · 그림 {o.Drawn}개") : "";

    /// <summary>입력: 효과음 실행·글 보내기의 결과 (안 돌았으면 null, 하나는 있음) / 반환: 끝 상태 한 줄 — 둘 다 돌았으면 ' · '로 이음</summary>
    private static string SfxEndText(SfxRunOutcome? sfx, TextRunOutcome? text) =>
        sfx == null ? TextEndText(text!) : text == null ? SfxEndText(sfx) : SfxEndText(sfx) + " · " + TextEndText(text);

    /// <summary>입력: 창에서 보낸 제목·그림 속 글의 결과 / 반환: 끝 글 — 사용자 멈춤·멈춘 까닭·넣은 수·원문으로 남은 수</summary>
    private static string TextEndText(TextRunOutcome o) =>
        o.Stopped && o.Error == null ? Loc.F($"제목·글 번역을 멈췄다냥 — 그 전의 {o.Done}개는 넣었다냥.")
        : o.Stopped ? Loc.F($"제목·글 {o.Done}개를 넣고 멈췄다냥 — {o.Error}")
        : o.Refused + o.Failed > 0 ? Loc.F($"제목·글 {o.Done}개를 넣었다냥 — {o.Refused + o.Failed}개는 원문 그대로 뒀다냥")
        : Loc.F($"제목·글 {o.Done}개를 넣었다냥");

    /// <summary>입력: 두 결과·경고 수 / 반환: 경고 창 이름 — 돈 쪽에 맞춤</summary>
    private static string WarningsTitle(SfxRunOutcome? sfx, TextRunOutcome? text, int n) =>
        text == null ? Loc.F($"효과음 번역 경고 {n}개") : sfx == null ? Loc.F($"제목·글 번역 경고 {n}개") : Loc.F($"효과음·글 번역 경고 {n}개");

    /// <summary>입력: 창이 저장한 것 / 반환: 창에서 보낼 제목·그림 속 글 (쪽 차례, 자동 아님 — 끝난 글이면 다시 보냄, 손으로 넣은 번역도 같이)</summary>
    private static List<TextSend> TextSends(SfxCommit commit) =>
        [.. commit.Selected.SelectMany(p => (p.Texts ?? []).Select(t =>
            new TextSend(new SfxPageRef(p.OutPath, p.Source, p.PageIndex), t.RegionId, t.Kind, t.Box, t.RecognizedText, Auto: false, t.Redo, t.Translation)))];

    /// <summary>작업의 경고를 따로 보임 (상태 줄은 한 줄이라) — 닫을 때까지 기다림, 경고가 없으면 머리 글만 (알림)</summary>
    /// <param name="title">창 이름</param>
    /// <param name="head">위의 굵은 글 (끝 상태)</param>
    private void ShowWarnings(string title, string head, IReadOnlyList<string> warnings)
    {
        var text = new TextBox
        {
            Text = string.Join(Environment.NewLine, warnings), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Width = 620, MaxHeight = 380, BorderThickness = new Thickness(0),
        };
        // 알림만이면 목록 칸 없이
        if (warnings.Count == 0) text.Visibility = Visibility.Collapsed;
        var top = new TextBlock { Text = head, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Margin = new Thickness(0, 0, 0, 10), FontWeight = FontWeights.SemiBold };
        top.SetResourceReference(TextBlock.ForegroundProperty, "NekoText");
        var ok = new Button { Content = Loc.T("확인"), IsDefault = true, IsCancel = true, Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var w = new Window
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Content = new StackPanel { Margin = new Thickness(20), Children = { top, text, ok } },
        };
        w.SetResourceReference(BackgroundProperty, "NekoBg");
        ok.Click += (_, _) => w.Close();
        w.ShowDialog();
    }

    /// <summary>런처 메뉴 — 목록의 쪽들에 가릴 곳을 미리 칠해 둠 (저장만, 보내지 않음)</summary>
    private void SfxPrepareMask_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0 || _sfxRunning || _sfxOpening) return;
        // 작업 끝 제목 걸음이 도는 동안은 안 엶 (그 걸음은 시작할 때의 가림으로 보냄)
        if (_titleRunning) { TxtStatus.Text = Loc.T("제목 자동 번역 중이다냥 — 끝난 뒤에 열어 줘냥"); return; }
        _sfxOpening = true;
        try { new SfxMaskWindow([.. _rows.Select(r => r.Path)], job: false) { Owner = this }.ShowDialog(); }
        finally { _sfxOpening = false; }
    }
}
