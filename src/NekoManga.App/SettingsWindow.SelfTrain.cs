using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;
using NekoManga.Core;

namespace NekoManga.App;

// 검열 제거 탭의 자가 학습 구역 — 재료 현황·폴더 열기, 학습 시작·중단, 결과 적용·되돌리기
public partial class SettingsWindow
{
    // ── 자가 학습 (2026-10-20) ──
    private CancellationTokenSource? _trainCts;

    private void ChkSelfTrain_Changed(object sender, RoutedEventArgs e)
    {
        if (PnlSelfTrain == null) return;
        PnlSelfTrain.Visibility = ChkSelfTrain.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ChkSelfTrain.IsChecked == true) RefreshTrainStatus();
    }

    private void RefreshTrainStatus()
    {
        var s = App.Settings;
        var tr = new NekoManga.Core.Training.SelfTrainer(s);
        var m = NekoManga.Core.Training.SelfTrainer.CountMaterial();
        TxtTrainMaterial.Text = m.Pages == 0
            ? Loc.T("모인 재료가 아직 없다냥 — 검토 창과 함께 돌리면 쌓인다냥.")
            : Loc.F($"모인 재료 {m.Pages}쪽 (마스크를 고친 쪽 {m.Changed}, 검열 없음 {m.Skipped}) · 마지막 {m.Last:MM-dd HH:mm}");
        bool busy = _trainCts != null;
        bool can = tr.CanTrain(out var why);
        BtnSelfTrain.IsEnabled = !busy && can;
        BtnSelfTrainStop.IsEnabled = busy;
        BtnSelfApply.IsEnabled = !busy && File.Exists(tr.CandidateOnnx);
        BtnSelfRollback.IsEnabled = !busy && tr.CanRollback;
        if (!busy)
        {
            var r = tr.LastResult();
            TxtTrainStatus.Text = r == null ? (BtnSelfTrain.IsEnabled ? Loc.T("학습할 수 있다냥.") : why)
                : r.Ok ? ResultText(r) : Loc.T("지난 학습 실패다냥: ") + r.Error;
        }
    }

    private static string ResultText(NekoManga.Core.Training.SelfTrainer.Result r) =>
        Loc.F($"지난 학습: 재료 {r.Pages}쪽 (학습 {r.TrainPages}·보류 {r.HoldoutPages}), 크롭 {r.Crops}장, {r.Minutes}분\n") +
        Loc.F($"  보류 페이지 전: {r.Before?.Text ?? "-"}\n  보류 페이지 후: {r.After?.Text ?? "-"}\n") +
        Loc.T("후가 전보다 좋으면 [적용], 아니면 그대로 두라냥.");

    private async void BtnSelfTrain_Click(object sender, RoutedEventArgs e)
    {
        if (_trainCts != null) return;
        Apply();   // 에폭·학습률 등 지금 칸의 값을 설정에 반영하고 저장
        var tr = new NekoManga.Core.Training.SelfTrainer(App.Settings);
        if (!tr.CanTrain(out var why)) { TxtTrainStatus.Text = why; return; }
        _trainCts = new CancellationTokenSource();
        RefreshTrainStatus();
        var status = new Progress<string>(m => TxtTrainStatus.Text = Loc.T("학습 중이다냥 — ") + m);
        // 끝나고 상태줄에 남길 말 — finally의 RefreshTrainStatus가 버튼을 되살리며 상태줄도 지난 결과(없으면 "학습할 수 있다냥.")로 다시 쓰므로 그 뒤에 적는다.
        // 예전에는 try 안에서 바로 적어서, 시작하지 않은 까닭·실패 원인·중단 안내가 곧바로 덮여 보이지 않았다
        string shown;
        try
        {
            // 학습은 채색 엔진을 끄고 시작한다 — 살아 있는 엔진을 쓰는 작업이 있으면 끄지 않고 까닭만 알린다(TrainAsync도 끄기 바로 앞에서 다시 본다).
            // _trainCts를 건 뒤에 묻는다 — 엔진이 살아 있는지 묻는 동안(await) 버튼을 한 번 더 눌러도 학습이 둘 돌지 않게
            if (await tr.EngineBusyAsync() is { } busy) shown = busy;
            else
            {
                using var alive = LongWork.Start();   // 수십 분 걸리니 PC를 깨워 둠
                var r = await tr.TrainAsync(status, _trainCts.Token);
                shown = r.Ok ? ResultText(r) : Loc.T("학습 실패: ") + r.Error + Loc.F($"\n(로그: {tr.LogPath})");
            }
        }
        catch (OperationCanceledException) { shown = Loc.T("학습을 중단했다냥."); }
        catch (Exception ex) { shown = Loc.T("학습 실패: ") + ex.Message; }
        finally { _trainCts?.Dispose(); _trainCts = null; RefreshTrainStatus(); }
        TxtTrainStatus.Text = shown;
    }

    private void BtnSelfTrainStop_Click(object sender, RoutedEventArgs e) => _trainCts?.Cancel();

    private void BtnSelfApply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new NekoManga.Core.Training.SelfTrainer(App.Settings).Apply();
            TxtTrainStatus.Text = Loc.T("적용했다냥 — 다음 검열 제거부터 새 모델을 쓴다냥. 이상하면 [이전 모델로 되돌리기].");
        }
        catch (Exception ex) { TxtTrainStatus.Text = Loc.T("적용 실패다냥: ") + ex.Message; }
        RefreshTrainStatus();
    }

    private void BtnSelfRollback_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new NekoManga.Core.Training.SelfTrainer(App.Settings).Rollback();
            TxtTrainStatus.Text = Loc.T("이전 모델로 되돌렸다냥.");
        }
        catch (Exception ex) { TxtTrainStatus.Text = Loc.T("되돌리기 실패다냥: ") + ex.Message; }
        RefreshTrainStatus();
    }

    private void BtnOpenCorrections_Click(object sender, RoutedEventArgs e)
    {
        var dir = NekoManga.Core.Pipeline.PipelineRunner.CorrectionsDir;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }
}
