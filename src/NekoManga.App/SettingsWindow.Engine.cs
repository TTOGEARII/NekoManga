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

// 엔진 탭 (엔진 켜기/끄기·채색 모델·PC 맞춤·고급 옵션·워크플로). PickWorkflow는 검열 제거 탭도 씀
public partial class SettingsWindow
{

    // ── ComfyUI 화면 · 커스텀 워크플로 ──
    /// <summary>엔진을 켜고 ComfyUI 화면을 브라우저로 염</summary>
    private async void BtnOpenComfyUi_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            TxtWfStatus.Text = Loc.T("엔진을 켜는 중이다냥...");
            var status = new Progress<string>(m => TxtWfStatus.Text = m);
            if (!await NekoManga.Core.Comfy.EngineManager.IsAliveAsync(App.Settings))
                await NekoManga.Core.Comfy.EngineManager.StartAsync(App.Settings, status);
            NekoManga.Core.Comfy.CustomWorkflow.OpenUi(App.Settings);
            TxtWfStatus.Text = Loc.F($"브라우저에서 http://127.0.0.1:{App.Settings.ComfyPort}/ 를 열었다냥. 저장한 워크플로 파일을 커스텀으로 고르면 된다냥.");
        }
        catch (Exception ex) { TxtWfStatus.Text = Loc.T("열지 못했다냥: ") + ex.Message; }
    }

    private void BtnInstallBundledWf_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bundled = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "workflows", "NekoManga_decensor_regen.json");
            var dst = NekoManga.Core.Comfy.CustomWorkflow.InstallBundledWorkflow(App.Settings, bundled);
            TxtWfStatus.Text = Loc.F($"내장 재생성 레시피를 복사했다냥 → {dst}\nComfyUI 워크플로 탐색기에서 'NekoManga_decensor_regen'을 열어 고친 뒤 Export (API)로 저장하라냥.");
        }
        catch (Exception ex) { TxtWfStatus.Text = Loc.T("복사하지 못했다냥: ") + ex.Message; }
    }

    private void BtnExportRegenApi_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = Loc.T("ComfyUI API 워크플로 (*.json)") + "|*.json", FileName = "NekoManga_decensor_regen_api.json",
            InitialDirectory = System.IO.Path.Combine(App.Settings.ComfyRoot, "ComfyUI", "user", "default", "workflows"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            // 입력 자리 이름·출력 접두사는 실행 때 앱이 다시 채우므로 자리표시 값으로 둔다
            // 재생성 v3는 영역을 잘라 두 장(그림+영역 알파, 그림+조각 알파)을 넣는 두 단계 그래프 — 커스텀 규약(LoadImage 하나)과 달라 그대로 커스텀에 끼우면 지우기 마스크 입력이 빈다
            var wf = NekoManga.Core.Comfy.WorkflowBuilder.BuildRegenCrop(App.Settings, "nm_regen_input.png", "nm_regen_erase.png", "NekoManga_out",
                NekoManga.Core.Decensor.RegenTags.For(NekoManga.Core.Decensor.RegenKind.Both, false, App.Settings), 1024, 1024);
            System.IO.File.WriteAllText(dlg.FileName, wf.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            TxtWfStatus.Text = Loc.F($"저장했다냥 → {dlg.FileName} — 참고용이다냥. 그대로 커스텀으로 지정하면 실패한다냥");
        }
        catch (Exception ex) { TxtWfStatus.Text = Loc.T("저장하지 못했다냥: ") + ex.Message; }
    }

    /// <summary>채색 커스텀 워크플로 파일 고르기</summary>
    private void BtnColorCustomPick_Click(object sender, RoutedEventArgs e) => PickWorkflow(TxtColorCustom);
    /// <summary>채색 커스텀 워크플로 칸 비우기</summary>
    private void BtnColorCustomClear_Click(object sender, RoutedEventArgs e) => TxtColorCustom.Text = "";

    /// <summary>워크플로 파일을 골라 칸에 넣음 (API·화면 저장 포맷 둘 다 받음)</summary>
    /// <param name="target">고른 경로를 넣을 칸</param>
    /// <remarks>엔진이 켜져 있으면 없는 노드·모델 파일까지 점검해 바로 알림. 화면 포맷은 실행 직전에 변환</remarks>
    private async void PickWorkflow(System.Windows.Controls.TextBox target)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.T("ComfyUI 워크플로 (*.json)") + "|*.json",
            InitialDirectory = System.IO.Path.Combine(App.Settings.ComfyRoot, "ComfyUI", "user", "default", "workflows"),
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var workflow = NekoManga.Core.Comfy.CustomWorkflow.Load(dlg.FileName);   // 규약 검사 (LoadImage·SaveImage)
            bool screenFormat = NekoManga.Core.Comfy.WorkflowConverter.IsUiFormat(workflow);
            string kind = screenFormat ? Loc.T("화면 저장 포맷이라 실행할 때 자동으로 변환한다냥") : Loc.T("API 포맷");
            if (await NekoManga.Core.Comfy.EngineManager.IsAliveAsync(App.Settings))
            {
                var client = new NekoManga.Core.Comfy.ComfyClient($"http://127.0.0.1:{App.Settings.ComfyPort}");
                NekoManga.Core.Comfy.CustomWorkflow.Resolve(workflow, await client.GetObjectInfoAsync(CancellationToken.None));
                TxtWfStatus.Text = Loc.F($"워크플로를 확인했다냥 ({kind} · 노드와 모델 파일이 모두 있다냥).");
            }
            else
                TxtWfStatus.Text = Loc.F($"워크플로를 확인했다냥 ({kind}). 엔진이 꺼져 있어 노드·모델은 실행할 때 확인한다냥.");
            target.Text = dlg.FileName;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, Loc.T("워크플로 파일"), System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        }
    }

    /// <summary>고급 옵션 칸을 기본값으로 되돌림</summary>
    private void BtnEngineAdvReset_Click(object sender, RoutedEventArgs e)
    {
        var d = new NekoManga.Core.AppSettings();
        TxtAdvPort.Text = d.ComfyPort.ToString();
        TxtAdvExtraArgs.Text = d.ComfyExtraArgs;
        TxtAdvCnLineStr.Text = d.CnLineartStrength.ToString(CultureInfo.InvariantCulture);
        TxtAdvCnLineEnd.Text = d.CnLineartEnd.ToString(CultureInfo.InvariantCulture);
        TxtAdvCnScrStr.Text = d.CnScribbleStrength.ToString(CultureInfo.InvariantCulture);
        TxtAdvCnScrStart.Text = d.CnScribbleStart.ToString(CultureInfo.InvariantCulture);
        TxtAdvPreRes.Text = d.PreprocResolution.ToString();
        TxtAdvXdog.Text = d.ScribbleXdogThreshold.ToString();
        TxtAdvIpaEnd.Text = d.IpaEndAt.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>[이 PC에 맞게 조정]: AutoTune 계획을 보여 주고 확인하면 적용해 칸을 다시 채움</summary>
    private async void BtnAutoTune_Click(object sender, RoutedEventArgs e)
    {
        Apply();
        var s = App.Settings;
        var plan = await Task.Run(() => AutoTune.Build(s));
        if (plan.Changes.Count == 0)
        {
            MessageBox.Show(this, Loc.F($"감지: {plan.HardwareLine}") + "\n\n" + plan.Summary, Loc.T("이 PC에 맞게 조정"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var ok = MessageBox.Show(this, Loc.F($"감지: {plan.HardwareLine}\n\n이렇게 바꿀까냥?\n\n{plan.Summary}"),
                                 Loc.T("이 PC에 맞게 조정"), MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return;
        AutoTune.Apply(s, plan);
        s.Save();
        // 바뀐 칸만 다시 채움
        TxtMegapixels.Text = s.ColorMegapixels.ToString(CultureInfo.InvariantCulture);
        TxtAdvPreRes.Text = s.PreprocResolution.ToString();
        TxtAdvExtraArgs.Text = s.ComfyExtraArgs;
        ChkPrewarm.IsChecked = s.PrewarmComfyOnLaunch;
        ChkKeepWarm.IsChecked = s.KeepComfyWarm;
        ChkTextRegen.IsChecked = s.TextRegen;   // 조정이 끈 것을 창을 닫을 때 다시 켜지 않게
        ChkSelfTrain.IsChecked = s.EnableSelfTraining; ChkSelfTrain_Changed(ChkSelfTrain, null!);
        SelectComboByTag(CmbDecensorMode, s.DecensorMode); CmbDecensorMode_Changed(CmbDecensorMode, null!);
        UiText.Bind(TxtGpuDetected, System.Windows.Controls.TextBlock.TextProperty, () => Loc.T("조정 완료: ") + plan.HardwareLine);
    }

    // ── 엔진 탭 ──
    /// <summary>엔진 탭 칸을 설정으로 채우고 엔진 상태를 확인</summary>
    private void LoadEngineTab(NekoManga.Core.AppSettings s)
    {
        ChkPrewarm.IsChecked = s.PrewarmComfyOnLaunch;
        ChkKeepWarm.IsChecked = s.KeepComfyWarm;
        // [끄기]는 누가 띄웠든 그 폴더의 python을 죽임 (EngineManager.Stop) → 연결한 ComfyUI면 안내를 띄움
        bool linked = !string.IsNullOrWhiteSpace(s.LinkedComfyRoot);
        TxtEngineLinked.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        var linkedRoot = s.LinkedComfyRoot.Trim();
        UiText.Bind(TxtEngineLinked, System.Windows.Controls.TextBlock.TextProperty, () => linked
            ? Loc.F($"연결해 둔 ComfyUI({linkedRoot})를 엔진으로 쓴다냥 — [끄기]는 그 ComfyUI 자체를 닫는다냥.")
            : "");
        RefreshModelCombos(s);
        _ = RefreshEngineStateAsync();
    }

    /// <summary>체크포인트·ControlNet 목록을 다시 채움 (현재 값은 목록에 없어도 넣음)</summary>
    private void RefreshModelCombos(NekoManga.Core.AppSettings s)
    {
        CmbCheckpoint.Items.Clear();
        foreach (var m in NekoManga.Core.Comfy.EngineManager.ListModels(s, "checkpoints"))
            CmbCheckpoint.Items.Add(m);
        if (!CmbCheckpoint.Items.Contains(s.ColorCheckpoint)) CmbCheckpoint.Items.Add(s.ColorCheckpoint);
        CmbCheckpoint.SelectedItem = s.ColorCheckpoint;

        CmbControlNet.Items.Clear();
        foreach (var m in NekoManga.Core.Comfy.EngineManager.ListModels(s, "controlnet"))
            CmbControlNet.Items.Add(m);
        if (!CmbControlNet.Items.Contains(s.ColorControlNet)) CmbControlNet.Items.Add(s.ColorControlNet);
        CmbControlNet.SelectedItem = s.ColorControlNet;
    }

    /// <summary>엔진이 켜져 있는지 확인해 상태 표시와 버튼을 갱신</summary>
    private async Task RefreshEngineStateAsync()
    {
        TxtEngineState.Text = Loc.T("상태 확인 중이다냥...");
        DotEngine.Fill = System.Windows.Media.Brushes.Gray;
        bool alive = await NekoManga.Core.Comfy.EngineManager.IsAliveAsync(App.Settings);
        DotEngine.Fill = alive ? System.Windows.Media.Brushes.LimeGreen : System.Windows.Media.Brushes.IndianRed;
        TxtEngineState.Text = alive ? Loc.T("켜져 있다냥 — 바로 채색할 수 있다냥") : Loc.T("꺼져 있다냥");
        BtnEngineStart.IsEnabled = !alive;
        BtnEngineStop.IsEnabled = alive;
    }

    /// <summary>엔진 켜기</summary>
    private async void BtnEngineStart_Click(object sender, RoutedEventArgs e)
    {
        BtnEngineStart.IsEnabled = false;
        try
        {
            var status = new Progress<string>(m => TxtEngineState.Text = m);
            await NekoManga.Core.Comfy.EngineManager.StartAsync(App.Settings, status);
        }
        catch (Exception ex) { TxtEngineState.Text = Loc.T("켜기 실패다냥: ") + ex.Message; }
        await RefreshEngineStateAsync();
    }

    /// <summary>엔진 끄기 (연결해 둔 사용자의 ComfyUI도 그대로 닫힘)</summary>
    private async void BtnEngineStop_Click(object sender, RoutedEventArgs e)
    {
        // 이 앱의 작업이 쓰는 중이면 끄는 순간 그 작업이 실패하므로 먼저 물음 (기본 버튼은 '아니요')
        if (NekoManga.Core.Comfy.EngineManager.InUse)
        {
            var linked = string.IsNullOrWhiteSpace(App.Settings.LinkedComfyRoot) ? "" : Loc.T("\n(연결해 둔 ComfyUI 자체가 꺼진다냥.)");
            var r = MessageBox.Show(this,
                Loc.T("지금 이 엔진을 쓰는 작업이 있다냥 — 진행 중인 작업이거나 아직 도는 채색·검열 제거·표지 색 뽑기다냥.\n\n") +
                Loc.T("엔진을 끄면 그 작업은 실패한다냥. 끝난 뒤에 끄면 안전하다냥. 그래도 지금 끌까냥?") + linked,
                Loc.T("엔진 끄기"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return;
        }
        BtnEngineStop.IsEnabled = false;
        NekoManga.Core.Comfy.EngineManager.Stop(App.Settings);
        await Task.Delay(800);
        await RefreshEngineStateAsync();
    }

    /// <summary>모델 목록 새로고침</summary>
    private void BtnModelsRefresh_Click(object sender, RoutedEventArgs e) => RefreshModelCombos(App.Settings);

    /// <summary>그림 모델 파일을 엔진의 모델 폴더로 가져옴</summary>
    private void BtnCkptImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.OpenFileDialog
        {
            Title = Loc.T("그림 모델 고르기 (.safetensors)"),
            Filter = Loc.T("모델") + "|*.safetensors;*.ckpt|" + Loc.T("모든 파일") + "|*.*",
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        try
        {
            TxtCkptStatus.Text = Loc.T("가져오는 중이다냥... (파일이 크면 몇 분 걸린다냥)");
            var name = NekoManga.Core.Comfy.EngineManager.ImportModel(App.Settings, "checkpoints", dlg.FileName);
            RefreshModelCombos(App.Settings);
            CmbCheckpoint.SelectedItem = name;
            TxtCkptStatus.Text = Loc.F($"가져왔다냥: {name} — 이 모델이 선택됐다냥");
        }
        catch (Exception ex) { TxtCkptStatus.Text = Loc.T("가져오기 실패다냥: ") + ex.Message; }
    }

    /// <summary>주소에서 그림 모델을 받아 엔진의 모델 폴더에 넣음</summary>
    private async void BtnCkptDownload_Click(object sender, RoutedEventArgs e)
    {
        var url = TxtCkptUrl.Text.Trim();
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            TxtCkptStatus.Text = Loc.T("다운로드 주소(https://…)를 붙여넣어 줘냥");
            return;
        }
        BtnCkptDownload.IsEnabled = false;
        try
        {
            var status = new Progress<string>(m => TxtCkptStatus.Text = m);
            var name = await NekoManga.Core.Comfy.EngineManager.DownloadModelAsync(
                App.Settings, "checkpoints", url, status);
            RefreshModelCombos(App.Settings);
            CmbCheckpoint.SelectedItem = name;
            TxtCkptStatus.Text = Loc.F($"받았다냥: {name} — 이 모델이 선택됐다냥");
        }
        catch (Exception ex) { TxtCkptStatus.Text = Loc.T("받기 실패다냥: ") + ex.Message; }
        finally { BtnCkptDownload.IsEnabled = true; }
    }
}
