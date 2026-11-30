using System.Globalization;
using System.Windows;
using NekoManga.Core;

namespace NekoManga.App;

// 번역 탭 '지운 자리 다시 그리기'(TextRegen) 카드의 칸, 검열 재생성(Regen*)과 값을 안 나눔 (사용자 결정)
public partial class SettingsWindow
{
    /// <summary>설정 → 카드 칸에 채움</summary>
    /// <param name="withToggle">false면 켬/끔 체크는 그대로 둠 ([기본값 복원]용)</param>
    private void LoadTextRegen(AppSettings s, bool withToggle = true)
    {
        if (withToggle) ChkTextRegen.IsChecked = s.TextRegen;
        TxtTextRegenCkpt.Text = s.TextRegenCheckpoint;
        TxtTextRegenCn.Text = s.TextRegenControlNet;
        TxtTextRegenPrompt.Text = s.TextRegenPrompt;
        TxtTextRegenNeg.Text = s.TextRegenNegative;
        TxtTextRegenSteps.Text = s.TextRegenSteps.ToString();
        TxtTextRegenCfg.Text = s.TextRegenCfg.ToString(CultureInfo.InvariantCulture);
        TxtTextRegenSampler.Text = s.TextRegenSampler;
        TxtTextRegenScheduler.Text = s.TextRegenScheduler;
        TxtTextRegenSeed.Text = s.TextRegenSeed.ToString();
        TxtTextRegenGrow.Text = s.TextRegenInpaintGrow.ToString();
        TxtTextRegenCnStr.Text = s.TextRegenCnStrength.ToString(CultureInfo.InvariantCulture);
        TxtTextRegenCnEnd.Text = s.TextRegenCnEnd.ToString(CultureInfo.InvariantCulture);
        TxtTextRegenDenoise.Text = s.TextRegenDenoise.ToString(CultureInfo.InvariantCulture);
        TxtTextRegenCrop.Text = s.TextRegenCropSize.ToString();
        TxtTextRegenRetries.Text = s.TextRegenWhiteRetries.ToString();
        SelectComboByTag(CmbTextRegenControl, s.TextRegenControl);
    }

    /// <summary>카드 칸 → 설정 (범위 밖 숫자는 잘라 넣고, 못 읽는 글은 이전 값 유지)</summary>
    private void SaveTextRegen(AppSettings s)
    {
        s.TextRegen = ChkTextRegen.IsChecked == true;
        s.TextRegenCheckpoint = TxtTextRegenCkpt.Text.Trim();   // 비우면 재생성의 체크포인트를 씀 (TextRegenCheckpointInUse)
        s.TextRegenControlNet = TxtTextRegenCn.Text.Trim();   // 비우면 재생성의 ControlNet을 씀
        s.TextRegenPrompt = TxtTextRegenPrompt.Text.Trim();
        s.TextRegenNegative = TxtTextRegenNeg.Text.Trim();
        s.TextRegenSteps = ParseI(TxtTextRegenSteps.Text, s.TextRegenSteps, 1, 150);
        s.TextRegenCfg = ParseD(TxtTextRegenCfg.Text, s.TextRegenCfg, 0, 30);
        if (!string.IsNullOrWhiteSpace(TxtTextRegenSampler.Text)) s.TextRegenSampler = TxtTextRegenSampler.Text.Trim();
        if (!string.IsNullOrWhiteSpace(TxtTextRegenScheduler.Text)) s.TextRegenScheduler = TxtTextRegenScheduler.Text.Trim();
        if (long.TryParse(TxtTextRegenSeed.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed)) s.TextRegenSeed = Math.Max(-1, seed);
        s.TextRegenInpaintGrow = ParseI(TxtTextRegenGrow.Text, s.TextRegenInpaintGrow, 0, 64);
        s.TextRegenCnStrength = ParseD(TxtTextRegenCnStr.Text, s.TextRegenCnStrength, 0, 2);
        s.TextRegenCnEnd = ParseD(TxtTextRegenCnEnd.Text, s.TextRegenCnEnd, 0, 1);
        s.TextRegenDenoise = ParseD(TxtTextRegenDenoise.Text, s.TextRegenDenoise, 0.05, 1);
        s.TextRegenCropSize = ParseI(TxtTextRegenCrop.Text, s.TextRegenCropSize, 512, 2048);
        s.TextRegenWhiteRetries = ParseI(TxtTextRegenRetries.Text, s.TextRegenWhiteRetries, 0, 5);
        s.TextRegenControl = ComboTag(CmbTextRegenControl, s.TextRegenControl);
    }

    /// <summary>글자용 체크포인트 파일 고르기</summary>
    private void BtnTextRegenCkptPick_Click(object sender, RoutedEventArgs e) => PickModelFile(TxtTextRegenCkpt, "checkpoints", Loc.T("SDXL 체크포인트"));
    /// <summary>글자용 ControlNet 파일 고르기</summary>
    private void BtnTextRegenCnPick_Click(object sender, RoutedEventArgs e) => PickModelFile(TxtTextRegenCn, "controlnet", "ControlNet");
    /// <summary>체크포인트 칸 비우기</summary>
    private void BtnTextRegenCkptClear_Click(object sender, RoutedEventArgs e) => TxtTextRegenCkpt.Text = "";
    /// <summary>ControlNet 칸 비우기</summary>
    private void BtnTextRegenCnClear_Click(object sender, RoutedEventArgs e) => TxtTextRegenCn.Text = "";

    /// <summary>고급 옵션을 기본값으로 되돌림 (켬/끔은 그대로)</summary>
    private void BtnTextRegenReset_Click(object sender, RoutedEventArgs e) => LoadTextRegen(new AppSettings(), withToggle: false);
}
