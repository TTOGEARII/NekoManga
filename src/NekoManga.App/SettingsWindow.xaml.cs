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

/// <summary>설정 창: 칸에 현재 설정을 채우고, 닫을 때 저장함</summary>
public partial class SettingsWindow
{
    /// <summary>설정 값을 화면 칸에 채움</summary>
    public SettingsWindow()
    {
        InitializeComponent();
        UiText.Apply(this);   // XAML 글을 현재 화면 언어로 (뜨기 전에)
        UiText.FillLanguagePicker(CmbUiLanguage);
        Loc.Changed += OnLanguageChanged;
        var s = App.Settings;

        TxtMegapixels.Text = s.ColorMegapixels.ToString(CultureInfo.InvariantCulture);
        TxtSteps.Text = s.ColorSteps.ToString();
        TxtCfg.Text = s.ColorCfg.ToString(CultureInfo.InvariantCulture);
        TxtDenoise.Text = s.ColorDenoise.ToString(CultureInfo.InvariantCulture);
        SelectCombo(CmbSampler, s.ColorSampler);
        TxtLineart.Text = s.ColorLineartOpacity.ToString();
        TxtSeed.Text = s.ColorSeed.ToString();
        TxtManualTags.Text = s.ColorManualTags;
        TxtColorRefImage.Text = s.ColorRefImage;
        TxtColorRefTags.Text = s.ColorRefTags;
        TxtRefStrength.Text = s.ColorRefStrength.ToString(CultureInfo.InvariantCulture);
        LoadEngineTab(s);
        if (s.Theme == "Dark") RbThemeDark.IsChecked = true; else RbThemeLight.IsChecked = true;
        TxtExcludeTags.Text = s.ColorExcludeTags;
        TxtNegative.Text = s.ColorNegative;

        SelectComboByTag(CmbLegacyAssist, s.DecensorLegacyAssist);
        ChkAssistRepair.IsChecked = s.DecensorAssistRepair == "Aletheia";
        SelectComboByTag(CmbDecensorTarget, s.DecensorTarget);
        TxtBarAspect.Text = s.DecensorBarMinAspect.ToString(CultureInfo.InvariantCulture);
        TxtBarMinArea.Text = s.DecensorBarMinArea.ToString();
        TxtBlockSize.Text = s.DecensorBlockSize.ToString();
        TxtThreshold.Text = s.DecensorThreshold.ToString();
        TxtMaskGrow.Text = s.DecensorMaskGrow.ToString();
        ChkBubbleFilter.IsChecked = s.DecensorBubbleFilter;
        ChkReview.IsChecked = s.DecensorReview;
        SelectComboByTag(CmbReviewMode, s.DecensorReviewMode);
        ChkReuseMasks.IsChecked = s.ReuseStoredMasks;
        ChkCollect.IsChecked = s.CollectCorrections;
        ChkSelfTrain.IsChecked = s.EnableSelfTraining;
        TxtSelfEpochs.Text = s.SelfTrainEpochs.ToString();
        TxtSelfLr.Text = s.SelfTrainLr.ToString(CultureInfo.InvariantCulture);
        TxtSelfFreeze.Text = s.SelfTrainFreeze.ToString();
        TxtSelfMinPages.Text = s.SelfTrainMinPages.ToString();
        ChkSelfTrain_Changed(ChkSelfTrain, null!);
        SelectComboByTag(CmbDecensorMode, s.DecensorMode);
        CmbDecensorMode_Changed(CmbDecensorMode, null!);
        TxtCustomDecensor.Text = s.CustomDecensorWorkflow;
        TxtCustomReach.Text = s.CustomDecensorReach.ToString();
        TxtColorCustom.Text = s.ColorCustomWorkflow;
        BindRanges();

        // 고급 옵션 — 검열 제거
        LoadRegen(s);

        // 엔진: 그래픽카드 종류 (ComfyUI 빌드 선택)
        foreach (ComboBoxItem it in CmbGpuVendor.Items) if ((string)it.Tag == s.GpuVendor) { CmbGpuVendor.SelectedItem = it; break; }
        if (CmbGpuVendor.SelectedItem == null) CmbGpuVendor.SelectedIndex = 0;
        SelectComboByTag(CmbOnnxGpu, s.OnnxGpu);
        _ = Task.Run(() =>
        {
            var smi = SystemCheck.QueryNvidiaAll();   // 한 번만 물어 감지와 '너무 오래된 카드' 판정이 같은 목록을 씀
            var (v, name) = SystemCheck.DetectVendor(smi);
            return (v, name, tooOld: v is "nvidia" or "nvidia-old" && SystemCheck.NvidiaTooOld(smi));
        }).ContinueWith(t =>
        {
            var (v, name, tooOld) = t.Result;
            // 케플러·페르미는 nvidia-old로 잡히지만 구형 빌드도 못 돌려서 따로 안내
            string Label() => tooOld ? Loc.T("너무 오래된 그래픽카드다냥 (채색 엔진은 못 쓴다냥 — 번역·기본 검열 제거는 CPU로 된다냥)") : v switch { "nvidia" => Loc.T("NVIDIA (RTX 20 이상 → CUDA 13 빌드)"), "nvidia-old" => Loc.T("NVIDIA 구형 (GTX 10 이하 → CUDA 12.6 빌드)"), "amd" => Loc.T("AMD Radeon (→ ROCm 빌드, Windows 11 필요)"), _ => Loc.T("전용 그래픽카드 없음") };
            // Bind로 넣어 창을 띄운 채 언어를 바꿔도 따라감
            Dispatcher.Invoke(() => UiText.Bind(TxtGpuDetected, System.Windows.Controls.TextBlock.TextProperty, () => Loc.T("감지됨: ") + (name.Length > 0 ? name + " — " : "") + Label()));
        });

        // 고급 옵션: 엔진·채색 워크플로
        TxtAdvPort.Text = s.ComfyPort.ToString();
        TxtAdvExtraArgs.Text = s.ComfyExtraArgs;
        TxtAdvCnLineStr.Text = s.CnLineartStrength.ToString(CultureInfo.InvariantCulture);
        TxtAdvCnLineEnd.Text = s.CnLineartEnd.ToString(CultureInfo.InvariantCulture);
        TxtAdvCnScrStr.Text = s.CnScribbleStrength.ToString(CultureInfo.InvariantCulture);
        TxtAdvCnScrStart.Text = s.CnScribbleStart.ToString(CultureInfo.InvariantCulture);
        TxtAdvPreRes.Text = s.PreprocResolution.ToString();
        TxtAdvXdog.Text = s.ScribbleXdogThreshold.ToString();
        TxtAdvIpaEnd.Text = s.IpaEndAt.ToString(CultureInfo.InvariantCulture);

        SelectComboByTag(CmbSource, s.TranslateSource);
        SelectComboByTag(CmbOcrEngine, s.OcrEngine);
        SelectComboByTag(CmbTarget, s.TranslateTarget);
        SelectComboByTag(CmbSfxMode, s.TranslateBubbleOnly ? s.SfxMode : "Dialogue");   // Dialogue = TranslateBubbleOnly 끔 (풍선 밖 글도 전부 대사로)
        ChkSfxSendMask.IsChecked = s.SfxSendMask;
        ChkDialogueChatGpt.IsChecked = s.TranslateDialogueChatGpt;
        ChkTitleAuto.IsChecked = s.TitleAutoTranslate;
        ChkTitlePlaceUnfitted.IsChecked = s.TitlePlaceUnfitted;
        ChkTitleReadback.IsChecked = s.TitleReadback;
        TxtGlossary.Text = s.TranslateGlossary.Replace("\n", Environment.NewLine);
        ChkCarryContext.IsChecked = s.TranslateCarryContext;
        ChkKeepEdited.IsChecked = s.TranslateKeepEdited;
        ChkSkipTitlePages.IsChecked = s.TranslateSkipTitlePages;
        ChkEditionFill.IsChecked = s.EditionFillTranslate;
        ChkChapterReview.IsChecked = s.TranslateChapterReview;
        // 번역 지침: 호칭·말투·인물·작품 메모·쪽 그림 보내기
        SelectComboByTag(CmbHonorifics, s.TranslateHonorifics);
        SelectComboByTag(CmbTone, s.TranslateTone);
        TxtCharacters.Text = s.TranslateCharacters.Replace("\n", Environment.NewLine);
        TxtTranslateNotes.Text = s.TranslateNotes.Replace("\n", Environment.NewLine);
        ChkSendImage.IsChecked = s.TranslateSendImage;
        LoadTextRegen(s);

        // 식자 글꼴: 설치된 글꼴 목록을 채우고 현재 값을 고름 (직접 입력도 됨)
        foreach (var f in System.Drawing.FontFamily.Families.Select(f => f.Name).OrderBy(n => n))
        {
            CmbLetterFont.Items.Add(f);
            CmbLetterSerifFont.Items.Add(f);
        }
        CmbLetterFont.Text = s.LetterFontFamily;
        // 원문 글자 따라가기: 크기 정하는 법·굵기·명조 글꼴
        SelectComboByTag(CmbLetterSizeMode, s.LetterSizeMode);
        ChkLetterAutoWeight.IsChecked = s.LetterAutoWeight;
        ChkLetterAutoFamily.IsChecked = s.LetterAutoFamily;
        CmbLetterSerifFont.Text = s.LetterSerifFamily;
        ChkLetterBold.IsChecked = s.LetterBold;
        TxtLetterSize.Text = s.LetterSizeScale.ToString(CultureInfo.InvariantCulture);
        TxtLetterColor.Text = s.LetterColorHex;
        TxtLetterOutline.Text = s.LetterOutlineScale.ToString(CultureInfo.InvariantCulture);
        TxtLetterOutlineColor.Text = s.LetterOutlineColorHex;
        ChkLetterAutoContrast.IsChecked = s.LetterAutoContrast;
        SelectComboByTag(CmbLetterAlign, s.LetterAlign);
        TxtLetterLineSp.Text = s.LetterLineSpacing.ToString(CultureInfo.InvariantCulture);
        TxtLetterWordSp.Text = s.LetterWordSpacing.ToString(CultureInfo.InvariantCulture);
        ChkLetterItalic.IsChecked = s.LetterItalic;
        TxtDeepLKey.Password = s.DeepLApiKey;
        TxtDeepSeekKey.Password = s.DeepSeekApiKey;
        SetComboText(CmbDeepSeekModel, s.DeepSeekModel, TranslatorFactory.DeepSeekDefaultModel);
        TxtGrokKey.Password = s.GrokApiKey;
        SetComboText(CmbGrokModel, s.GrokModel, TranslatorFactory.GrokDefaultModel);
        TxtOllamaEndpoint.Text = string.IsNullOrWhiteSpace(s.OllamaEndpoint) ? TranslatorFactory.OllamaDefaultEndpoint : s.OllamaEndpoint;
        LoadTranslator(s);

        TxtRuntimeRoot.Text = s.RuntimeRoot;
        TxtOutputRoot.Text = s.OutputRoot;
        TxtLinkedComfy.Text = s.LinkedComfyRoot;
        TxtCivitaiKey.Text = s.CivitaiApiKey;
        LoadGallery(s);
        ChkKeepAwake.IsChecked = s.KeepAwake;

        TxtAboutVersion.Text = Loc.F($"버전 v{new UpdateService().CurrentVersion}");
        _decensorUiReady = true;
        RefreshDecensorUi();

        if ((Application.Current as App)?.DemoSettings == true)
            SettingsTabs.SelectedIndex = TranslateTab;   // UI 데모용
        InitFeatures();
        InitCodexCard();
        Closing += (_, e) =>
        {
            // 학습이 도는 채로 닫히면 진행도 멈출 단추도 없이 뒤에서 계속 돎 (그사이 작업이 같은 그래픽카드를 씀) → 묻고 멈춤
            if (_trainCts != null)
            {
                if (MessageBox.Show(this, Loc.T("자가 학습이 도는 중이다냥. 멈추고 닫을까냥?"), "NekoManga", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                _trainCts?.Cancel();
            }
            if (!_discardOnClose) Apply();
        };
    }

    /// <summary>true면 닫을 때 화면 값을 설정에 쓰지 않음 (준비 창이 설정을 바꾼 뒤 이 창을 다시 띄울 때)</summary>
    private bool _discardOnClose;

    /// <summary>화면 칸의 값을 설정에 쓰고 저장</summary>
    private void Apply()
    {
        Fill(App.Settings);
        App.Settings.Save();
    }

    /// <summary>입력: 채울 설정 / 기능: 화면 칸의 값을 씀 (저장은 안 함)</summary>
    private void Fill(AppSettings s)
    {
        s.ColorMegapixels = ParseD(TxtMegapixels.Text, s.ColorMegapixels, 0.3, 4.0);
        s.ColorSteps = ParseI(TxtSteps.Text, s.ColorSteps, 5, 100);
        s.ColorCfg = ParseD(TxtCfg.Text, s.ColorCfg, 1, 15);
        s.ColorDenoise = ParseD(TxtDenoise.Text, s.ColorDenoise, 0.1, 1.0);
        s.ColorSampler = ComboText(CmbSampler, s.ColorSampler);
        s.ColorLineartOpacity = ParseI(TxtLineart.Text, s.ColorLineartOpacity, 0, 100);
        s.ColorSeed = long.TryParse(TxtSeed.Text, out var seed) ? seed : -1;
        s.ColorManualTags = TxtManualTags.Text.Trim();
        s.ColorRefImage = TxtColorRefImage.Text.Trim();
        s.ColorRefTags = TxtColorRefTags.Text.Trim();
        s.ColorRefStrength = ParseD(TxtRefStrength.Text, s.ColorRefStrength, 0, 1.5);

        s.PrewarmComfyOnLaunch = ChkPrewarm.IsChecked == true;
        s.KeepComfyWarm = ChkKeepWarm.IsChecked == true;
        if (CmbCheckpoint.SelectedItem is string ckpt && ckpt.Length > 0) s.ColorCheckpoint = ckpt;
        if (CmbControlNet.SelectedItem is string cn && cn.Length > 0) s.ColorControlNet = cn;
        s.ColorExcludeTags = TxtExcludeTags.Text.Trim();
        s.ColorNegative = TxtNegative.Text.Trim();

        s.DecensorLegacyAssist = ComboTag(CmbLegacyAssist, s.DecensorLegacyAssist);
        s.DecensorAssistRepair = ChkAssistRepair.IsChecked == true ? "Aletheia" : "Lama";
        s.DecensorTarget = ComboTag(CmbDecensorTarget, s.DecensorTarget);
        s.DecensorBarMinAspect = ParseD(TxtBarAspect.Text, s.DecensorBarMinAspect, 1.0, 10.0);
        s.DecensorBarMinArea = ParseI(TxtBarMinArea.Text, s.DecensorBarMinArea, 50, 500_000);
        s.DecensorBlockSize = ParseI(TxtBlockSize.Text, s.DecensorBlockSize, 2, 64);
        s.DecensorThreshold = ParseI(TxtThreshold.Text, s.DecensorThreshold, 1, 80);
        s.DecensorMaskGrow = ParseI(TxtMaskGrow.Text, s.DecensorMaskGrow, 0, 64);
        s.DecensorBubbleFilter = ChkBubbleFilter.IsChecked == true;
        s.DecensorReview = ChkReview.IsChecked == true;
        s.DecensorReviewMode = ComboTag(CmbReviewMode, s.DecensorReviewMode);
        s.ReuseStoredMasks = ChkReuseMasks.IsChecked == true;
        s.CollectCorrections = ChkCollect.IsChecked == true;
        s.EnableSelfTraining = ChkSelfTrain.IsChecked == true;
        s.SelfTrainEpochs = ParseI(TxtSelfEpochs.Text, s.SelfTrainEpochs, 1, 50);
        s.SelfTrainLr = ParseD(TxtSelfLr.Text, s.SelfTrainLr, 0.00001, 0.01);
        s.SelfTrainFreeze = ParseI(TxtSelfFreeze.Text, s.SelfTrainFreeze, 0, 22);
        s.SelfTrainMinPages = ParseI(TxtSelfMinPages.Text, s.SelfTrainMinPages, 5, 500);
        s.DecensorMode = ComboTag(CmbDecensorMode, s.DecensorMode);
        s.CustomDecensorWorkflow = TxtCustomDecensor.Text.Trim();
        s.CustomDecensorReach = ParseI(TxtCustomReach.Text, s.CustomDecensorReach, 0, 512);
        s.ColorCustomWorkflow = TxtColorCustom.Text.Trim();

        // 고급 옵션 — 검열 제거
        s.RegenCheckpoint = string.IsNullOrWhiteSpace(TxtRegenCkpt.Text) ? s.RegenCheckpoint : TxtRegenCkpt.Text.Trim();
        s.RegenControlNet = string.IsNullOrWhiteSpace(TxtRegenCn.Text) ? s.RegenControlNet : TxtRegenCn.Text.Trim();
        s.RegenPrompt = TxtRegenPrompt.Text.Trim();
        s.RegenBodyTagsMale = TxtRegenBodyM.Text.Trim();
        s.RegenBodyTagsFemale = TxtRegenBodyF.Text.Trim();
        s.RegenBodyTagsCum = TxtRegenBodyCum.Text.Trim();
        s.RegenCumAuto = ChkRegenCumAuto.IsChecked == true;
        s.RegenTagsBySex = ChkRegenTagsBySex.IsChecked == true;
        s.RegenTagsPerPiece = ChkRegenTagsPerPiece.IsChecked == true;
        s.RegenSplitRegions = ChkRegenSplitRegions.IsChecked == true;
        s.RegenNegative = TxtRegenNeg.Text.Trim();
        s.RegenDenoise = ParseD(TxtRegenDenoise.Text, s.RegenDenoise, 0.05, 1.0);
        s.RegenSteps = ParseI(TxtRegenSteps.Text, s.RegenSteps, 1, 150);
        s.RegenCfg = ParseD(TxtRegenCfg.Text, s.RegenCfg, 0, 30);
        s.RegenCnStrength = ParseD(TxtRegenCnStr.Text, s.RegenCnStrength, 0, 2);
        s.RegenCnEnd = ParseD(TxtRegenCnEnd.Text, s.RegenCnEnd, 0, 1);
        s.RegenCropSize = ParseI(TxtRegenCrop.Text, s.RegenCropSize, 512, 2048);
        s.RegenInpaintGrow = ParseI(TxtRegenInpaintGrow.Text, s.RegenInpaintGrow, 0, 64);
        s.RegenInpaintControl = ComboTag(CmbRegenInpaintControl, s.RegenInpaintControl);
        s.RegenInpaintCnStrength = ParseD(TxtRegenInpaintCnStr.Text, s.RegenInpaintCnStrength, 0, 2);
        s.RegenEraseTight = ChkRegenEraseTight.IsChecked == true;
        s.RegenSeeThrough = ChkRegenSeeThrough.IsChecked == true;
        s.RegenSeeThroughDenoise = ParseD(TxtRegenSeeThroughDenoise.Text, s.RegenSeeThroughDenoise, 0, 1.0);
        s.RegenWhiteRetries = ParseI(TxtRegenWhiteRetries.Text, s.RegenWhiteRetries, 0, 5);
        s.RegenWholeRegion = ChkRegenWhole.IsChecked == true;
        s.RegenRegionConf = ParseD(TxtRegenRegionConf.Text, s.RegenRegionConf, 0.01, 0.9);
        s.RegenRegionPad = ParseD(TxtRegenRegionPad.Text, s.RegenRegionPad, 0, 1);
        s.RegenRegionGrow = ParseD(TxtRegenRegionGrow.Text, s.RegenRegionGrow, 0, 3);

        s.GpuVendor = CmbGpuVendor.SelectedItem is ComboBoxItem gv ? (string)gv.Tag : "auto";
        s.OnnxGpu = ComboTag(CmbOnnxGpu, s.OnnxGpu);

        // 고급 옵션: 엔진·채색 워크플로
        s.ComfyPort = ParseI(TxtAdvPort.Text, s.ComfyPort, 1024, 65535);
        s.ComfyExtraArgs = TxtAdvExtraArgs.Text.Trim();
        s.CnLineartStrength = ParseD(TxtAdvCnLineStr.Text, s.CnLineartStrength, 0, 2);
        s.CnLineartEnd = ParseD(TxtAdvCnLineEnd.Text, s.CnLineartEnd, 0, 1);
        s.CnScribbleStrength = ParseD(TxtAdvCnScrStr.Text, s.CnScribbleStrength, 0, 2);
        s.CnScribbleStart = ParseD(TxtAdvCnScrStart.Text, s.CnScribbleStart, 0, 1);
        s.PreprocResolution = ParseI(TxtAdvPreRes.Text, s.PreprocResolution, 256, 4096);
        s.ScribbleXdogThreshold = ParseI(TxtAdvXdog.Text, s.ScribbleXdogThreshold, 1, 128);
        s.IpaEndAt = ParseD(TxtAdvIpaEnd.Text, s.IpaEndAt, 0, 1);

        SaveTranslator(s);
        s.TranslateSource = ComboTag(CmbSource, s.TranslateSource);
        s.OcrEngine = ComboTag(CmbOcrEngine, s.OcrEngine);
        s.TranslateTarget = ComboTag(CmbTarget, s.TranslateTarget);
        var sfx = ComboTag(CmbSfxMode, s.TranslateBubbleOnly ? s.SfxMode : "Dialogue");
        s.TranslateBubbleOnly = sfx != "Dialogue";
        if (sfx != "Dialogue") s.SfxMode = sfx;   // '대사처럼'이면 SfxMode는 이전 값 유지 (구분을 안 하니 뜻이 없음)
        s.SfxSendMask = ChkSfxSendMask.IsChecked == true;
        s.TranslateDialogueChatGpt = ChkDialogueChatGpt.IsChecked == true;
        s.TitleAutoTranslate = ChkTitleAuto.IsChecked == true;
        s.TitlePlaceUnfitted = ChkTitlePlaceUnfitted.IsChecked == true;
        s.TitleReadback = ChkTitleReadback.IsChecked == true;
        // Codex 모델·강도는 칸이 보일 때만 (로그인 전엔 저장값 그대로)
        if (PnlCodexModels.Visibility == Visibility.Visible)
        {
            s.SfxCodexModel = ComboTag(CmbCodexModel, s.SfxCodexModel);
            s.SfxCodexEffort = ComboTag(CmbCodexEffort, s.SfxCodexEffort);
        }
        s.TranslateGlossary = TxtGlossary.Text.Replace("\r\n", "\n").Trim();
        s.TranslateCarryContext = ChkCarryContext.IsChecked == true;
        s.TranslateKeepEdited = ChkKeepEdited.IsChecked == true;
        s.TranslateSkipTitlePages = ChkSkipTitlePages.IsChecked == true;
        s.EditionFillTranslate = ChkEditionFill.IsChecked == true;
        s.TranslateChapterReview = ChkChapterReview.IsChecked == true;
        s.TranslateHonorifics = ComboTag(CmbHonorifics, s.TranslateHonorifics);
        s.TranslateTone = ComboTag(CmbTone, s.TranslateTone);
        s.TranslateCharacters = TxtCharacters.Text.Replace("\r\n", "\n").Trim();
        s.TranslateNotes = TxtTranslateNotes.Text.Replace("\r\n", "\n").Trim();
        s.TranslateSendImage = ChkSendImage.IsChecked == true;
        SaveTextRegen(s);
        s.DeepLApiKey = TxtDeepLKey.Password.Trim();
        s.DeepSeekApiKey = TxtDeepSeekKey.Password.Trim();
        s.DeepSeekModel = (CmbDeepSeekModel.Text ?? "").Trim();
        s.GrokApiKey = TxtGrokKey.Password.Trim();
        s.GrokModel = (CmbGrokModel.Text ?? "").Trim();
        s.OllamaEndpoint = TxtOllamaEndpoint.Text.Trim();

        if (!string.IsNullOrWhiteSpace(CmbLetterFont.Text)) s.LetterFontFamily = CmbLetterFont.Text.Trim();
        s.LetterBold = ChkLetterBold.IsChecked == true;
        s.LetterSizeScale = ParseD(TxtLetterSize.Text, s.LetterSizeScale, 0.3, 3.0);
        s.LetterColorHex = AppSettings.IsAutoColor(TxtLetterColor.Text) ? AppSettings.LetterColorAuto : NormalizeHex(TxtLetterColor.Text, "#000000");
        s.LetterOutlineScale = ParseD(TxtLetterOutline.Text, s.LetterOutlineScale, 0, 4.0);
        s.LetterOutlineColorHex = NormalizeHex(TxtLetterOutlineColor.Text, "#FFFFFF");
        s.LetterAutoContrast = ChkLetterAutoContrast.IsChecked == true;
        s.LetterSizeMode = ComboTag(CmbLetterSizeMode, s.LetterSizeMode);
        s.LetterAutoWeight = ChkLetterAutoWeight.IsChecked == true;
        s.LetterAutoFamily = ChkLetterAutoFamily.IsChecked == true;
        if (!string.IsNullOrWhiteSpace(CmbLetterSerifFont.Text)) s.LetterSerifFamily = CmbLetterSerifFont.Text.Trim();
        s.LetterAlign = ComboTag(CmbLetterAlign, s.LetterAlign);
        s.LetterLineSpacing = ParseD(TxtLetterLineSp.Text, s.LetterLineSpacing, 0.6, 3.0);
        s.LetterWordSpacing = ParseD(TxtLetterWordSp.Text, s.LetterWordSpacing, 0.3, 2.0);
        s.LetterItalic = ChkLetterItalic.IsChecked == true;

        s.OutputRoot = TxtOutputRoot.Text.Trim();
        s.LinkedComfyRoot = TxtLinkedComfy.Text.Trim();
        s.CivitaiApiKey = TxtCivitaiKey.Text.Trim();
        SaveGallery(s);
        s.KeepAwake = ChkKeepAwake.IsChecked == true;
    }

    /// <summary>숫자 칸을 벗어날 때 범위로 자르고, 숫자가 아니면 마지막 유효값으로 되돌림</summary>
    /// <remarks>범위는 저장 코드(ParseI/ParseD)와 같아야 함 (여기서 자른 값이 그대로 저장됨)</remarks>
    private void BindRanges()
    {
        void R(System.Windows.Controls.TextBox tb, double min, double max, bool isInt)
        {
            string Fmt(double v) => isInt ? ((int)Math.Round(v)).ToString() : v.ToString(CultureInfo.InvariantCulture);
            tb.ToolTip ??= $"{Fmt(min)} ~ {Fmt(max)}";   // XAML에 툴팁이 있으면 그대로 둠 (범위는 칸 이름 옆에 있음)
            tb.Tag = tb.Text;
            tb.LostFocus += (_, _) =>
            {
                if (!double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                { tb.Text = tb.Tag as string ?? Fmt(min); return; }
                tb.Text = Fmt(Math.Clamp(v, min, max));
                tb.Tag = tb.Text;
            };
        }
        // 채색
        R(TxtMegapixels, 0.3, 4.0, false); R(TxtSteps, 5, 100, true); R(TxtCfg, 1, 15, false); R(TxtDenoise, 0.1, 1.0, false);
        R(TxtLineart, 0, 100, true); R(TxtRefStrength, 0, 1.5, false);
        // 검열 제거
        R(TxtBarAspect, 1.0, 10.0, false); R(TxtBarMinArea, 50, 500_000, true); R(TxtBlockSize, 2, 64, true); R(TxtThreshold, 1, 80, true);
        R(TxtMaskGrow, 0, 64, true); R(TxtCustomReach, 0, 512, true);
        R(TxtRegenDenoise, 0.05, 1.0, false); R(TxtRegenSteps, 1, 150, true); R(TxtRegenCfg, 0, 30, false);
        R(TxtRegenCnStr, 0, 2, false); R(TxtRegenCnEnd, 0, 1, false); R(TxtRegenCrop, 512, 2048, true); R(TxtRegenInpaintGrow, 0, 64, true); R(TxtRegenInpaintCnStr, 0, 2, false); R(TxtRegenWhiteRetries, 0, 5, true); R(TxtRegenSeeThroughDenoise, 0, 1, false);
        R(TxtRegenRegionConf, 0.01, 0.9, false); R(TxtRegenRegionPad, 0, 1, false); R(TxtRegenRegionGrow, 0, 3, false);
        // 번역: 지운 자리 다시 그리기 (SaveTextRegen의 범위와 같음)
        R(TxtTextRegenSteps, 1, 150, true); R(TxtTextRegenCfg, 0, 30, false); R(TxtTextRegenGrow, 0, 64, true);
        R(TxtTextRegenCnStr, 0, 2, false); R(TxtTextRegenCnEnd, 0, 1, false); R(TxtTextRegenDenoise, 0.05, 1, false); R(TxtTextRegenCrop, 512, 2048, true); R(TxtTextRegenRetries, 0, 5, true);
        // 엔진
        R(TxtAdvPort, 1024, 65535, true); R(TxtAdvCnLineStr, 0, 2, false); R(TxtAdvCnLineEnd, 0, 1, false);
        R(TxtAdvCnScrStr, 0, 2, false); R(TxtAdvCnScrStart, 0, 1, false); R(TxtAdvPreRes, 256, 4096, true);
        R(TxtAdvXdog, 1, 128, true); R(TxtAdvIpaEnd, 0, 1, false);
        // 식자
        R(TxtLetterSize, 0.3, 3.0, false); R(TxtLetterOutline, 0, 4.0, false); R(TxtLetterLineSp, 0.6, 3.0, false); R(TxtLetterWordSp, 0.3, 2.0, false);
        // 자가 학습
        R(TxtSelfEpochs, 1, 50, true); R(TxtSelfLr, 0.00001, 0.01, false); R(TxtSelfFreeze, 0, 22, true); R(TxtSelfMinPages, 5, 500, true);
    }

    /// <summary>글을 실수로 읽어 min~max로 자름 (못 읽으면 fallback)</summary>
    private static double ParseD(string t, double fallback, double min, double max) =>
        double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? Math.Clamp(v, min, max) : fallback;

    /// <summary>글을 정수로 읽어 min~max로 자름 (못 읽으면 fallback)</summary>
    private static int ParseI(string t, int fallback, int min, int max) =>
        int.TryParse(t, out var v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>Content가 value인 항목을 고름 (없으면 글로 넣음)</summary>
    private static void SelectCombo(ComboBox cmb, string value)
    {
        foreach (ComboBoxItem it in cmb.Items)
            if ((string)it.Content == value) { cmb.SelectedItem = it; return; }
        cmb.Text = value;
    }

    /// <summary>편집 가능 콤보에 값을 넣음 (비었으면 기본 모델명을 채움)</summary>
    private static void SetComboText(ComboBox cmb, string value, string fallback)
        => cmb.Text = string.IsNullOrWhiteSpace(value) ? fallback : value;

    /// <summary>Tag가 tag인 항목을 고름 (없으면 첫 항목)</summary>
    private static void SelectComboByTag(ComboBox cmb, string tag)
    {
        foreach (ComboBoxItem it in cmb.Items)
            if ((string?)it.Tag == tag) { cmb.SelectedItem = it; return; }
        if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
    }

    /// <summary>빈 곳을 잡아도 창이 끌리게 함</summary>
    /// <remarks>버튼·입력칸·탭은 마우스 다운을 Handled로 처리해 여기 안 들어옴</remarks>
    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            try { DragMove(); } catch { /* 버튼을 뗀 뒤 도착한 이벤트 */ }
    }

    /// <summary>화면 언어 칸에서 고르면 바로 저장·적용</summary>
    private void UiLanguage_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        UiText.ApplyPicked(CmbUiLanguage, save: true);   // 테마처럼 즉시 저장·적용, 코드가 넣은 글은 OnLanguageChanged가 다시 채움
    }

    /// <summary>색 조각을 누르면 색 팔레트 창을 띄움 (결과 창 식자 탭과 같은 ColorSwatch)</summary>
    private void Swatch_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Controls.Border { Tag: System.Windows.Controls.TextBox box }) ColorSwatch.Pick(this, box);
    }

    /// <summary>색 칸의 글이 바뀌면 색 조각을 그 색으로 칠함 (auto·빈 칸·색이 아닌 글이면 비움)</summary>
    private void ColorBox_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (SwLetterColor == null || SwLetterOutlineColor == null) return;   // InitializeComponent 도중
        ColorSwatch.Paint(SwLetterColor, TxtLetterColor);
        ColorSwatch.Paint(SwLetterOutlineColor, TxtLetterOutlineColor);
    }

    /// <summary>화면 언어가 바뀌면 코드가 채운 글(요약·상태·펼침 단추)을 다시 채움 (XAML 글은 UiText 담당)</summary>
    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(OnLanguageChanged); return; }
        foreach (System.Windows.Controls.ComboBoxItem item in CmbUiLanguage.Items)
            if ((string)item.Tag == Loc.Lang && !item.IsSelected) item.IsSelected = true;   // 설치 창에서 바꿨을 때 이 칸도 맞춤
        TxtAboutVersion.Text = Loc.F($"버전 v{new UpdateService().CurrentVersion}");
        RefreshDecensorUi();
        RefreshTrainStatus();
        RefreshCodexCard();   // 카드 글은 코드가 채움 (도는 로그인의 진행 글도 지금 상태로 다시 그림)
        BuildFreeRows(dropResults: true);   // 무료 서비스 줄의 이름·안내·단추 글 (지난 확인 결과는 옛 언어라 버림)
        ShowGalleryNames();
        // 켜거나 끄는 중(두 버튼 다 비활성)이 아닐 때만 상태를 다시 물음 → [켜기]가 다시 눌리는 것 방지
        if (BtnEngineStart.IsEnabled || BtnEngineStop.IsEnabled) _ = RefreshEngineStateAsync();
    }

    /// <summary>닫히면 화면 언어 변경 구독을 뗌</summary>
    protected override void OnClosed(EventArgs e)
    {
        Loc.Changed -= OnLanguageChanged;   // 정적 이벤트라 안 떼면 닫힌 창이 남음
        StopCodexCard();
        _galleryCheck?.Cancel();
        base.OnClosed(e);
    }

    /// <summary>테마를 고르면 바로 저장하고 열린 창 전부에 적용</summary>
    private void Theme_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        var theme = RbThemeDark.IsChecked == true ? "Dark" : "Light";
        App.Settings.Theme = theme;
        App.Settings.Save();
        AppTheme.Apply(theme);       // 열린 모든 창에 즉시 반영
        MangaTextures.Refresh();     // 격자·톤망점도 새 테마 색으로 (DynamicResource라 자동 갱신)
        AppTheme.RefreshLogo();      // 로고는 스냅샷 브러시라 새로 그려야 함
    }

    /// <summary>"#RRGGBB"만 통과시킴 (아니거나 비면 fallback, 기본 "" = 자동)</summary>
    private static string NormalizeHex(string text, string fallback = "")
    {
        var t = text.Trim();
        if (t.Length == 0) return fallback == "" ? "" : fallback;
        if (!t.StartsWith('#')) t = "#" + t;
        return t.Length == 7 && t[1..].All(Uri.IsHexDigit) ? t.ToUpperInvariant() : fallback;
    }

    /// <summary>콤보에서 고른 항목의 Tag (없으면 fallback)</summary>
    private static string ComboTag(ComboBox cmb, string fallback) =>
        (cmb.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    /// <summary>콤보에서 고른 항목의 글 (없으면 입력한 글, 그것도 비면 fallback)</summary>
    private static string ComboText(ComboBox cmb, string fallback) =>
        (cmb.SelectedItem as ComboBoxItem)?.Content as string ?? (string.IsNullOrWhiteSpace(cmb.Text) ? fallback : cmb.Text);

    /// <summary>번역 엔진을 바꾸면 그 엔진의 키 칸만 보임</summary>
    private void CmbTranslator_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => UpdateTranslatorPanels();


    /// <summary>원본 언어에 맞춰 OCR 엔진 칸을 맞춤 (중국어면 막고 알림, 자동이면 켜 둔 채 가리는 법을 알림)</summary>
    private void CmbSource_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CmbOcrEngine == null || TxtOcrEngineNote == null || TxtSourceAutoNote == null) return;   // InitializeComponent 전 호출 방지
        string source = ComboTag(CmbSource, "ja");
        bool chinese = source == "zh";
        CmbOcrEngine.IsEnabled = !chinese;
        TxtOcrEngineNote.Visibility = chinese ? Visibility.Visible : Visibility.Collapsed;
        TxtSourceAutoNote.Visibility = source == "auto" ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>고른 번역 방식의 카드만, 유료 카드에서는 고른 번역기의 키 입력란만 보임</summary>
    private void UpdateTranslatorPanels()
    {
        if (PanelGrok == null || CardPaid == null) return; // InitializeComponent 전 호출 방지
        var mode = TranslateModeChosen();
        CardLocal.Visibility = mode == "Local" ? Visibility.Visible : Visibility.Collapsed;
        CardFree.Visibility = mode == "Free" ? Visibility.Visible : Visibility.Collapsed;
        CardPaid.Visibility = mode == "Paid" ? Visibility.Visible : Visibility.Collapsed;
        var engine = ComboTag(CmbTranslator, "DeepSeek");
        PanelDeepL.Visibility = engine == "DeepL" ? Visibility.Visible : Visibility.Collapsed;
        PanelDeepSeek.Visibility = engine == "DeepSeek" ? Visibility.Visible : Visibility.Collapsed;
        PanelGrok.Visibility = engine == "Grok" ? Visibility.Visible : Visibility.Collapsed;
        // DeepL은 연결 확인이 없음, 번역기를 바꾸면 지난 결과를 지움
        PanelPaidCheck.Visibility = engine == "DeepL" ? Visibility.Collapsed : Visibility.Visible;
        ClearCheck(TxtPaidCheck);
        ShowModeNote(mode);
    }

    /// <summary>결과물 저장 폴더 고르기</summary>
    private void BtnPickOutput_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = Loc.T("결과물 저장 폴더") };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            TxtOutputRoot.Text = dlg.SelectedPath;
    }

    /// <summary>구성요소 준비 창을 띄움 (그 창이 설정을 바꿨으면 이 창을 닫고 새 값으로 다시 띄움)</summary>
    private void BtnOpenSetup_Click(object sender, RoutedEventArgs e)
    {
        Apply();
        var before = System.Text.Json.JsonSerializer.Serialize(App.Settings);
        new SetupWindow { Owner = this }.ShowDialog();
        if (System.Text.Json.JsonSerializer.Serialize(App.Settings) == before) return;
        // 준비 창이 설정을 바꿨으면 이 창의 칸은 옛 값이라 닫을 때 덮어씀 → 저장 없이 닫고 새 값으로 다시 띄움
        var owner = Owner;
        _discardOnClose = true;
        Close();
        new SettingsWindow { Owner = owner }.ShowDialog();
    }

    /// <summary>GitHub의 이슈 쪽을 브라우저로 염 (버그 제보·기능 요청)</summary>
    private void BtnGitHub_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(UpdateService.IssuesUrl) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }   // 브라우저가 없으면 그냥 둠
    }

    /// <summary>NekoManga 삭제 (언인스톨러를 띄우고 앱을 끝냄)</summary>
    private void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        // Shutdown은 메인 창의 '멈추고 닫을까요?' 취소를 무시하므로 작업 중이면 먼저 막음
        if (Owner is MainWindow { IsJobRunning: true })
        {
            MessageBox.Show(Loc.T("작업이 도는 중이다냥 — 끝난 뒤에 삭제해 줘냥."), "NekoManga", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var r = MessageBox.Show(
            Loc.T("NekoManga를 삭제할까냥?\n(구성요소 폴더는 남는다냥 — 직접 지워 줘냥)"),
            Loc.T("삭제 확인"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (r != MessageBoxResult.Yes) return;
        try
        {
            UpdateService.LaunchUninstaller();
            // 언인스톨러가 앱을 먼저 끝내면 ProcessExit가 안 올 수 있어 엔진을 지금 끔
            // (남으면 python이 메모리를 쥐고 구성요소 폴더도 잠금)
            try { NekoManga.Core.Comfy.ComfyServer.AppExiting(force: true); }
            catch { }
            try { NekoManga.Core.Codex.CodexServer.AppExiting(); }
            catch { }
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Loc.F($"삭제 실행 실패다냥: {ex.Message}\n설치형(Setup.exe)으로 설치했을 때만 쓸 수 있다냥."),
                "NekoManga", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
