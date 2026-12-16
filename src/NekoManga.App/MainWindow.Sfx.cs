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

/// <summary>메인 창의 효과음 번역 (Carrot 방식) — 번역 카드의 런처와 배지, 효과음 창 → (보내기 전 가리기) → 번역 실행 → 끝 상태</summary>
public partial class MainWindow
{
    /// <summary>효과음 번역이 도는 중 (결과 창을 못 열게 막음 — 창의 저장과 번역 결과가 서로 덮지 않게)</summary>
    private bool _sfxRunning;
    /// <summary>효과음 창을 여는 중이거나 열려 있음 (연달아 눌러 겹쳐 열거나 그사이 결과 창을 열지 않게)</summary>
    private bool _sfxOpening;
    private int _sfxPending, _sfxCountGen;
    private DispatcherTimer? _sfxCountTimer;
    /// <summary>번역 실행을 갈아 끼움 (하네스가 반사로 넣음) — 없으면 Codex로 도는 진짜 실행</summary>
    private static Func<SfxTranslateRun>? SfxRunFactory { get; set; }
    /// <summary>로그인 확인을 갈아 끼움 (하네스) — 문제의 까닭을 돌려주고 없으면 null</summary>
    private static Func<CancellationToken, Task<string?>>? SfxLoginCheck { get; set; }

    /// <summary>런처가 보이는지 — 풍선 밖 효과음이 Carrot 방식이고 목록에 쪽이 있을 때</summary>
    private bool SfxLauncherOn => App.Settings is { SfxMode: "Review", TranslateBubbleOnly: true } && _rows.Count > 0;

    private List<SfxPageRef> SfxPages() => [.. _rows.Select((r, i) => new SfxPageRef(OutPathOf(r), r.Path, i))];

    /// <summary>런처의 보임을 맞추고 배지 수를 조금 뒤에 다시 셈 (목록이 연달아 바뀔 때 한 번만)</summary>
    private void RefreshSfxLauncher()
    {
        BtnSfx.Visibility = SfxLauncherOn ? Visibility.Visible : Visibility.Collapsed;
        if (_sfxCountTimer == null)
        {
            _sfxCountTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _sfxCountTimer.Tick += async (_, _) =>
            {
                _sfxCountTimer.Stop();
                if (!SfxLauncherOn) return;
                int gen = ++_sfxCountGen;
                var pages = SfxPages();
                int n;
                try { n = await Task.Run(() => SfxReviewDraft.Build(pages).CandidateCount); }
                catch { n = 0; }
                if (gen != _sfxCountGen) return;
                _sfxPending = n;
                // 0이면 숫자 없이 흐리게 (그래도 열림)
                BtnSfx.Content = n > 0 ? $"🔊 {n}" : "🔊";   // loc:none
                BtnSfx.Opacity = n > 0 ? 1 : 0.55;
                UiText.Bind(BtnSfx, ToolTipProperty, () => Loc.F($"효과음 번역 실행 — 대기 {_sfxPending}개"));
            };
        }
        _sfxCountTimer.Stop();
        _sfxCountTimer.Start();
    }

    /// <summary>지금 효과음 번역을 시작할 수 없는 까닭 (효과음 창이 열려 있는 동안 다시 물음)</summary>
    private string? SfxBusyReason() =>
        _updating ? Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥")
        : _cts != null || !BtnRun.IsEnabled ? Loc.T("다른 작업이 도는 중이다냥 — 끝난 뒤에 번역할 수 있다냥.")   // [시작]이 꺼져 있으면 번역 표 들여오기 같은 다른 일이 결과물을 쓰는 중
        : null;

    /// <summary>ChatGPT 로그인을 확인함</summary>
    /// <returns>문제의 까닭, 로그인돼 있으면 null</returns>
    private static async Task<string?> SfxLoginProblemAsync(CancellationToken ct)
    {
        try
        {
            var state = await Task.Run(() => new CodexAccount(App.Settings, _ => false).ReadAsync(ct, waitForGate: false), ct);
            return state.LoggedIn ? null : Loc.T("ChatGPT 로그인이 필요하다냥 — ⚙ 설정 → 💬 번역 → ChatGPT 계정에서 로그인해 줘냥.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>🔊 — 효과음 창을 열고, [번역]을 누르면 (가리기를 켰으면 가릴 곳을 확인한 뒤) 번역을 돌림</summary>
    private async void BtnSfx_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0 || _sfxRunning || _sfxOpening) return;
        if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = Loc.T("결과 창이 열려 있다냥 — 닫고 효과음 번역을 열어 줘냥"); return; }
        _sfxOpening = true;
        try
        {
            var pages = SfxPages();
            SfxReviewDraft draft;
            try { draft = await Task.Run(() => SfxReviewDraft.Build(pages)); }
            catch (Exception ex) { TxtStatus.Text = Loc.T("효과음 후보를 읽지 못했다냥: ") + ex.Message; return; }
            // 후보를 읽는 사이 결과 창이 열렸으면 그만둠
            if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = Loc.T("결과 창이 열려 있다냥 — 닫고 효과음 번역을 열어 줘냥"); return; }
            var window = new SfxReviewWindow(draft, App.Settings, SfxBusyReason, SfxLoginCheck ?? SfxLoginProblemAsync) { Owner = this };
            if (window.ShowDialog() != true || window.Commit is not { } commit) { RefreshSfxLauncher(); return; }
            var options = window.Options;
            if (commit.Selected.Count > 0 && App.Settings.SfxSendMask)
            {
                // 보내기 전에 보낼 쪽마다 가릴 곳을 확인 (닫으면 보내지 않음)
                var mask = new SfxMaskWindow([.. commit.Selected.Select(p => p.Source)], job: true) { Owner = this };
                if (mask.ShowDialog() != true || mask.Approved == null)
                {
                    TxtStatus.Text = Loc.T("그림 보내기를 취소했다냥 — 효과음 후보는 그대로다냥.");
                    RefreshSfxLauncher();
                    return;
                }
                options = options with { Masks = mask.Approved };
            }
            await RunSfxAsync(pages, commit, options);
        }
        finally { _sfxOpening = false; }
    }

    /// <summary>효과음 번역을 메인 창의 작업으로 돌리고 끝 상태를 알림</summary>
    private async Task RunSfxAsync(List<SfxPageRef> pages, SfxCommit commit, SfxRunOptions options)
    {
        if (SfxBusyReason() is { } busy) { TxtStatus.Text = busy; return; }
        if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = Loc.T("결과 창이 열려 있다냥 — 닫고 효과음 번역을 열어 줘냥"); return; }
        var cts = _cts = new CancellationTokenSource();
        var jobDone = _jobDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);   // 도는 중에 창을 닫으면 멈추고 닫음 (OnClosing)
        BtnReviewSheet.IsEnabled = false; BtnRun.IsEnabled = false; BtnViewResult.IsEnabled = false; BtnEditThis.IsEnabled = false; BtnSfx.IsEnabled = false;
        BtnStop.IsEnabled = true;
        _sfxRunning = true;
        SfxRunOutcome? outcome = null;
        try
        {
            using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();
            TxtStatus.Text = Loc.T("효과음 번역 준비 중이다냥…");
            var progress = new Progress<SfxRunProgress>(p => TxtStatus.Text =
                p.Drawing ? Loc.F($"효과음 그리는 중이다냥 ({p.Page + 1}/{p.PageTotal}) — {Path.GetFileName(p.File)}")
                : p.Erasing ? Loc.F($"효과음 원문 지우는 중이다냥 ({p.Page + 1}/{p.PageTotal}) — {Path.GetFileName(p.File)}")
                : p.Done ? Loc.F($"효과음 번역 중이다냥 ({p.Page}/{p.PageTotal}) — {Path.GetFileName(p.File)}: {p.Translated}개 번역")
                : Loc.F($"효과음 번역 중이다냥 ({p.Page + 1}/{p.PageTotal}) — {Path.GetFileName(p.File)}"));
            var run = SfxRunFactory?.Invoke() ?? new SfxTranslateRun();
            var settings = App.Settings.ShallowClone();
            outcome = await Task.Run(() => run.RunAsync(settings, pages, commit, options, progress, cts.Token));
        }
        catch (Exception ex) { TxtStatus.Text = Loc.T("효과음 번역 실패: ") + ex.Message; }
        finally
        {
            _cts = null;
            _sfxRunning = false;
            BtnReviewSheet.IsEnabled = true; BtnRun.IsEnabled = true; BtnViewResult.IsEnabled = true; BtnEditThis.IsEnabled = true; BtnSfx.IsEnabled = true;
            BtnStop.IsEnabled = false;
            jobDone.TrySetResult();
        }
        RefreshThumbsAfterReletter();
        ShowPreview(FileList.SelectedItem as FileRow);
        RefreshSfxLauncher();
        if (outcome == null) return;
        TxtStatus.Text = SfxEndText(outcome);
        if (outcome.Warnings.Count > 0) ShowSfxWarnings(outcome);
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

    /// <summary>작업의 경고를 따로 보임 (상태 줄은 한 줄이라)</summary>
    private void ShowSfxWarnings(SfxRunOutcome o)
    {
        var text = new TextBox
        {
            Text = string.Join(Environment.NewLine, o.Warnings), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Width = 620, MaxHeight = 380, BorderThickness = new Thickness(0),
        };
        var head = new TextBlock { Text = SfxEndText(o), TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Margin = new Thickness(0, 0, 0, 10), FontWeight = FontWeights.SemiBold };
        head.SetResourceReference(TextBlock.ForegroundProperty, "NekoText");
        var ok = new Button { Content = Loc.T("확인"), IsDefault = true, IsCancel = true, Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var w = new Window
        {
            Title = Loc.F($"효과음 번역 경고 {o.Warnings.Count}개"), Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            Content = new StackPanel { Margin = new Thickness(20), Children = { head, text, ok } },
        };
        w.SetResourceReference(BackgroundProperty, "NekoBg");
        ok.Click += (_, _) => w.Close();
        w.ShowDialog();
    }

    /// <summary>런처 메뉴 — 목록의 쪽들에 가릴 곳을 미리 칠해 둠 (저장만, 보내지 않음)</summary>
    private void SfxPrepareMask_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0 || _sfxRunning || _sfxOpening) return;
        _sfxOpening = true;
        try { new SfxMaskWindow([.. _rows.Select(r => r.Path)], job: false) { Owner = this }.ShowDialog(); }
        finally { _sfxOpening = false; }
    }
}
