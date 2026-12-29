using System.Windows;
using System.Windows.Threading;
using NekoManga.Core;
using NekoManga.Core.Pipeline;
using NekoManga.Core.Runtime;

namespace NekoManga.App;

/// <summary>설정 창 — '추가 기능' 탭: 카드마다 '지금 쓸 수 있는지'(FeatureReadiness)를 보이고, 모자란 것을 고치는 곳으로 데려감</summary>
public partial class SettingsWindow
{
    /// <summary>탭의 자리 (다른 창이 그 탭으로 열 때)</summary>
    internal const int TranslateTab = 2, FeaturesTab = 3, ComponentsTab = 5;

    /// <summary>탭을 열거나 관계있는 칸을 바꾸면 줄들을 다시 맞춤</summary>
    private void InitFeatures()
    {
        foreach (var line in new[] { LineDialogue, LineTitles, LineSounds, LineImage, LineReview, LineRedraw, LineGallery }) line.Fix += FixFeature;
        // 안쪽 콤보의 고르기도 여기로 올라오니 탭의 것만 받음
        SettingsTabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, SettingsTabs)) RefreshFeatures(); };
        CmbSfxMode.SelectionChanged += (_, _) => Dispatcher.BeginInvoke(RefreshFeatures, DispatcherPriority.Background);
        foreach (var box in new[] { TxtGallerySite, TxtGalleryData }) box.TextChanged += (_, _) => RefreshFeatures();
        RefreshFeatures();
    }

    /// <summary>화면 칸의 지금 값(아직 저장 전)과 계정 상태로 줄들을 맞춤 — 이 탭이 보일 때만</summary>
    private void RefreshFeatures()
    {
        if (!_decensorUiReady || SettingsTabs.SelectedIndex != FeaturesTab) return;
        var s = App.Settings.ShallowClone();
        Fill(s);
        var account = _codexState switch
        {
            { LoggedIn: true } => ChatGptAccount.LoggedIn,
            not null => ChatGptAccount.LoggedOut,
            null when _codexLoading || _codexReading => ChatGptAccount.Checking,
            _ => ChatGptAccount.Unknown,
        };
        LineDialogue.Show(FeatureReadiness.Dialogue(s, account));
        LineTitles.Show(FeatureReadiness.Titles(account));
        LineSounds.Show(FeatureReadiness.Sounds(s, account));
        LineImage.Show(FeatureReadiness.PageImage(s));
        LineReview.Show(FeatureReadiness.ChapterReview(s));
        LineRedraw.Show(FeatureReadiness.Redraw(s.ComfyAvailable, s.ComfyAvailable ? PipelineRunner.MissingTextRegenModel(s, out _)?.Path : null));
        LineGallery.Show(FeatureReadiness.Gallery(s));
    }

    /// <summary>줄의 단추 — 로그인을 시작하거나 그 탭으로 감</summary>
    private async void FixFeature(FeatureFix fix)
    {
        switch (fix)
        {
            case FeatureFix.Login:
                CardChatGpt.BringIntoView();   // 진행과 실패 글이 계정 카드에 보임
                if (_codexState is not { LoggedIn: true }) await LoginCodexAsync();
                break;
            case FeatureFix.Translate:
                SettingsTabs.SelectedIndex = TranslateTab;
                break;
            case FeatureFix.Components:
                SettingsTabs.SelectedIndex = ComponentsTab;
                break;
        }
    }
}
