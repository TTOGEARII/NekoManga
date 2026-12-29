using System.Windows;
using NekoManga.Core;

namespace NekoManga.App;

// 🔎 갤러리: 전용 창을 띄움 (설정에서 켰을 때만 단추가 보임) — 찾기·받기·번역은 그 창 안에서 돌고 메인 창의 목록·[시작]은 안 건드림
public partial class MainWindow
{
    /// <summary>설정에서 켰을 때만 단추를 보임</summary>
    private void RefreshGalleryButton() => BtnGallery.Visibility = App.Settings.GalleryEnabled ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>🔎 갤러리 단추: 갤러리 창을 엶 (주소를 안 넣었거나 작업 중·결과 창이 열려 있으면 안 엶)</summary>
    private void BtnGallery_Click(object sender, RoutedEventArgs e)
    {
        // 앱에는 주소가 안 들어 있음 — 사용자가 넣어야 동작함
        if (!App.Settings.GalleryReady) { TxtStatus.Text = Loc.T("갤러리의 주소를 넣어야 쓸 수 있다냥 — ⚙ 설정 → 추가 기능의 갤러리 찾기에 넣어 줘냥"); return; }
        if (OtherWorkRuns() is { } busy) { TxtStatus.Text = busy; return; }
        var window = new GalleryWindow(App.Settings) { Owner = this };
        window.ShowDialog();
        NekoManga.Core.Runtime.MemoryTrim.App.Request();   // 창이 놓은 그림·번역 모델의 몫을 돌려줌
        int received = window.Received, translated = window.Translated;
        if (received > 0 || translated > 0)
            TxtStatus.Text = translated == 0 ? Loc.F($"갤러리에서 작품 {received}권을 받았다냥")
                : received == 0 ? Loc.F($"갤러리에서 받은 작품 {translated}권을 번역했다냥")
                : Loc.F($"갤러리에서 작품 {received}권을 받고 {translated}권을 번역했다냥");
    }

    /// <summary>반환: 전용 창(작가 폴더·갤러리)을 지금 못 여는 까닭 (업데이트·작업 중·결과 창이 열림 — 없으면 null)</summary>
    private string? OtherWorkRuns() =>
        _updating ? Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥")
        : _cts != null || !BtnRun.IsEnabled || _sfxOpening || _sfxRunning || _titleRunning ? Loc.T("다른 작업이 도는 중이다냥 — 끝난 뒤에 다시 눌러 줘냥")
        : OwnedWindows.OfType<ResultWindow>().Any() ? Loc.T("결과 창이 열려 있다냥 — 닫고 다시 눌러 줘냥")
        : null;
}
