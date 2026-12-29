using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NekoManga.Core;
using NekoManga.Core.Codex;

namespace NekoManga.App;

/// <summary>설정 창 — ChatGPT 계정 카드 (효과음 Carrot 방식의 Codex): 읽기 주기·로그인·취소·로그아웃·번역 모델·강도 (Carrot CodexAccountField·CodexSettingsFields)</summary>
public partial class SettingsWindow
{
    private static readonly TimeSpan CodexReadEvery = TimeSpan.FromMinutes(5);
    private static readonly string[] AllEfforts = ["none", "low", "medium", "high", "xhigh", "max", "ultra"];
    private CodexAccountState? _codexState;
    private CodexLoginProgress? _codexActivity;
    private CancellationTokenSource? _codexLoginCts, _codexReadCts;
    private DispatcherTimer? _codexTimer;
    private DateTime _codexLastRead = DateTime.MinValue;
    private bool _codexLoading, _codexReading, _codexLoginClicked, _codexLoginFailed, _codexLoggingOut, _codexFilling;
    private string? _codexError, _codexAlert;
    private int _codexRev;

    /// <summary>카드 시작: 첫 읽기, 5분 주기(가려졌으면 건너뜀), 창이 다시 활성이면 5분이 지났을 때 읽음</summary>
    private void InitCodexCard()
    {
        _codexLoading = true;
        RefreshCodexCard();
        _codexTimer = new DispatcherTimer { Interval = CodexReadEvery };
        _codexTimer.Tick += (_, _) => { if (IsVisible && WindowState != WindowState.Minimized) _ = ReadCodexAsync(); };
        _codexTimer.Start();
        Activated += (_, _) =>
        {
            RefreshCodexCard();   // 다른 일이 문을 놓았으면 단추를 다시 켬
            if (DateTime.UtcNow - _codexLastRead >= CodexReadEvery) _ = ReadCodexAsync();
        };
        _ = ReadCodexAsync();
    }

    /// <summary>창이 닫힐 때: 주기를 멈추고 진행 중인 읽기·로그인을 취소함 (로그인은 codex.exe를 바로 끔)</summary>
    private void StopCodexCard()
    {
        _codexTimer?.Stop();
        _codexReadCts?.Cancel();
        _codexLoginCts?.Cancel();
    }

    private static CodexAccount NewCodexAccount() => new(App.Settings, OpenInBrowser);

    private static bool OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>계정을 읽음 — 읽는 중·로그인·로그아웃 중이면 건너뜀, 이 앱의 다른 Codex 일(번역)을 기다리지 않고 바쁨 경고, 늦게 온 답은 버림, 실패면 앞 상태 그대로 + 경고</summary>
    private async Task ReadCodexAsync()
    {
        if (_codexReading || _codexLoginCts != null || _codexLoggingOut) return;
        _codexReading = true;
        int rev = ++_codexRev;
        using var cts = _codexReadCts = new CancellationTokenSource();
        try
        {
            var state = await Task.Run(() => NewCodexAccount().ReadAsync(cts.Token, waitForGate: false));
            if (rev == _codexRev)
            {
                _codexState = state;
                _codexAlert = null;
            }
        }
        catch (OperationCanceledException) { }   // 창을 닫음
        catch (CodexBusyException ex) { if (rev == _codexRev) _codexAlert = ex.Message; }
        catch (Exception) { if (rev == _codexRev) _codexAlert = Loc.T("Codex 인증 상태를 확인하지 못했다냥."); }   // 설정 창은 계정 읽기 실패로 닫히지 않게
        finally
        {
            _codexReadCts = null;
            _codexReading = false;
            _codexLoading = false;
            _codexLastRead = DateTime.UtcNow;
            if (!cts.IsCancellationRequested) RefreshCodexCard();
        }
    }

    private async void BtnCodexAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_codexState is { LoggedIn: true }) await LogoutCodexAsync();
        else await LoginCodexAsync();
    }

    private void BtnCodexCancel_Click(object sender, RoutedEventArgs e) => _codexLoginCts?.Cancel();

    /// <summary>로그인 — 진행을 카드에 보이고, 취소는 글 없이, 실패면 안내 칸, 로그인이 안 됐으면 다시 읽음 (Carrot)</summary>
    private async Task LoginCodexAsync()
    {
        if (_codexLoginCts != null) return;
        var cts = _codexLoginCts = new CancellationTokenSource();
        _codexLoginClicked = true;
        _codexLoginFailed = false;
        _codexError = _codexAlert = null;
        ++_codexRev;   // 읽던 답은 버림
        RefreshCodexCard();
        var progress = new Progress<CodexLoginProgress>(p =>
        {
            _codexActivity = p;
            RefreshCodexCard();
        });
        try { _codexState = await Task.Run(() => NewCodexAccount().LoginAsync(progress, cts.Token)); }
        catch (OperationCanceledException) { }   // 취소는 글 없음
        catch (Exception ex)
        {
            _codexLoginFailed = true;
            _codexError = ex.Message;
        }
        finally
        {
            _codexLoginCts = null;
            cts.Dispose();
            _codexActivity = null;
            _codexLoginClicked = false;
            RefreshCodexCard();
        }
        if (_codexState is not { LoggedIn: true } && IsLoaded) await ReadCodexAsync();
    }

    /// <summary>로그아웃 (확인 창 없음 — Carrot) 뒤 상태</summary>
    private async Task LogoutCodexAsync()
    {
        _codexLoggingOut = true;
        _codexAlert = null;
        ++_codexRev;
        RefreshCodexCard();
        try { _codexState = await Task.Run(() => NewCodexAccount().LogoutAsync(CancellationToken.None)); }
        catch (CodexBusyException ex) { _codexAlert = ex.Message; }
        catch (Exception) { _codexAlert = Loc.T("Codex 로그아웃에 실패했다냥."); }
        finally
        {
            _codexLoggingOut = false;
            RefreshCodexCard();
        }
    }

    /// <summary>카드를 지금 상태로 그림 (글은 CodexCard)</summary>
    private void RefreshCodexCard()
    {
        var st = _codexState;
        bool loggingIn = _codexLoginCts != null;
        bool othersBusy = CodexGate.Busy && !_codexReading && !loggingIn && !_codexLoggingOut;   // 다른 Codex 일이 문을 쥠
        var stage = CodexCard.Stage(st, _codexActivity, _codexLoginClicked, _codexLoginFailed);
        TxtCodexStatus.Text = CodexCard.Status(st, _codexLoading && st == null);
        TxtCodexPlan.Text = CodexCard.Plan(st) ?? "";
        DotCodex.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, st is { LoggedIn: true } ? "NekoPink" : "NekoHint");   // 테마를 바꾸면 따라감
        BtnCodexAccount.Content = CodexCard.Button(st, stage, _codexLoggingOut);
        BtnCodexAccount.IsEnabled = !loggingIn && !_codexLoggingOut && !(_codexLoading && st == null) && !othersBusy;
        BtnCodexCancel.Visibility = loggingIn ? Visibility.Visible : Visibility.Collapsed;
        var prog = CodexCard.Progress(_codexActivity);
        TxtCodexProgress.Text = prog ?? "";
        TxtCodexProgress.Visibility = prog != null ? Visibility.Visible : Visibility.Collapsed;
        BarCodex.Visibility = _codexActivity != null ? Visibility.Visible : Visibility.Collapsed;
        BarCodex.IsIndeterminate = _codexActivity is not { Phase: CodexLoginPhase.Downloading, Total: > 0 };
        if (_codexActivity is { Phase: CodexLoginPhase.Downloading, Total: > 0 } a)
        {
            BarCodex.Maximum = a.Total;
            BarCodex.Value = a.Bytes;
        }
        var lines = new[] { CodexCard.Panel(st, loggingIn, _codexLoginFailed, _codexError), _codexAlert, st?.AuthError }
            .Where(l => !string.IsNullOrEmpty(l)).Distinct().ToList();
        TxtCodexPanel.Text = string.Join("\n", lines);
        TxtCodexPanel.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FillCodexModels(st);
        RefreshFeatures();   // 계정이 드는 기능들의 줄도 따라감
    }

    /// <summary>모델·강도 칸 — 로그인됐고 목록이 있을 때만, 저장값이 목록에 없으면 흐린 첫 항목 + 경고</summary>
    private void FillCodexModels(CodexAccountState? st)
    {
        bool show = st is { LoggedIn: true, Models.Count: > 0 };
        PnlCodexModels.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var current = ComboTag(CmbCodexModel, App.Settings.SfxCodexModel);
        var effort = ComboTag(CmbCodexEffort, App.Settings.SfxCodexEffort);
        _codexFilling = true;
        try
        {
            CmbCodexModel.Items.Clear();
            bool listed = st!.Models.Any(m => m.Id == current);
            if (!listed) CmbCodexModel.Items.Add(new ComboBoxItem { Content = current, Tag = current, IsEnabled = false });
            foreach (var m in st.Models) CmbCodexModel.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.Id });
            SelectComboByTag(CmbCodexModel, current);
            TxtCodexModelWarn.Visibility = listed ? Visibility.Collapsed : Visibility.Visible;
            FillCodexEfforts(st, current, effort);
        }
        finally { _codexFilling = false; }
    }

    /// <summary>강도 칸 — 그 모델의 강도(모르는 모델이면 전부), 못 쓰는 값이면 모델의 기본, 목록에 없는 모델이면 막음</summary>
    private void FillCodexEfforts(CodexAccountState st, string modelId, string effort)
    {
        var model = st.Models.FirstOrDefault(m => m.Id == modelId);
        IReadOnlyList<string> efforts = model?.Efforts ?? AllEfforts;
        CmbCodexEffort.Items.Clear();
        foreach (var e in efforts) CmbCodexEffort.Items.Add(new ComboBoxItem { Content = CodexCard.EffortLabel(e), Tag = e });
        SelectComboByTag(CmbCodexEffort, efforts.Contains(effort) ? effort : model?.DefaultEffort ?? "low");
        CmbCodexEffort.IsEnabled = model != null;
    }

    /// <summary>모델을 바꾸면 강도 칸을 그 모델에 맞춤 (못 쓰는 강도면 모델의 기본 — Carrot)</summary>
    private void CmbCodexModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_codexFilling || _codexState is not { LoggedIn: true } st) return;
        var id = ComboTag(CmbCodexModel, App.Settings.SfxCodexModel);
        _codexFilling = true;
        try
        {
            FillCodexEfforts(st, id, ComboTag(CmbCodexEffort, App.Settings.SfxCodexEffort));
            TxtCodexModelWarn.Visibility = st.Models.Any(m => m.Id == id) ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _codexFilling = false; }
    }
}
