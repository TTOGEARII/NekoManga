using System.IO;
using System.Windows;
using NekoManga.Core;
using Path = System.IO.Path;

namespace NekoManga.App;

// 🗂 작가 폴더: 전용 창을 띄움 — 정리와 번역 줄은 그 창 안에서 돌고 메인 창의 목록·[시작]은 안 건드림
public partial class MainWindow
{
    /// <summary>🗂 작가 폴더 단추: 작가 폴더 창을 엶 (작업 중·결과 창이 열려 있으면 안 받음)</summary>
    private void BtnArtist_Click(object sender, RoutedEventArgs e)
    {
        // 다른 일이 도는 동안은 안 엶 (🔊와 같은 규칙)
        if (_updating) { TxtStatus.Text = Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥"); return; }
        if (_cts != null || !BtnRun.IsEnabled || _sfxOpening || _sfxRunning || _titleRunning)
        {
            TxtStatus.Text = Loc.T("다른 작업이 도는 중이다냥 — 끝난 뒤에 작가 폴더를 열어 줘냥");
            return;
        }
        if (OwnedWindows.OfType<ResultWindow>().Any()) { TxtStatus.Text = Loc.T("결과 창이 열려 있다냥 — 닫고 작가 폴더를 열어 줘냥"); return; }
        var window = new ArtistFolderWindow(App.Settings) { Owner = this };
        window.ShowDialog();
        NekoManga.Core.Runtime.MemoryTrim.App.Request();   // 창이 놓은 읽기 모델·그림의 몫을 돌려줌
        int moved = window.Moved.Count, translated = window.Translated;
        if (moved == 0 && translated == 0) return;
        string done = moved > 0 && translated > 0 ? Loc.F($"작가 폴더에서 작품 {moved}권을 옮기고 {translated}권을 번역했다냥")
            : translated > 0 ? Loc.F($"작가 폴더에서 작품 {translated}권을 번역했다냥")
            : Loc.F($"작가 폴더에서 작품 {moved}권을 옮겼다냥");
        // 목록에 올려 둔 쪽이 옮겨진 작품의 것이면 그 경로가 이제 없음
        bool stale = _rows.Any(r => window.Moved.Any(m => IsInside(r.Path, m.From)));
        TxtStatus.Text = stale ? Loc.F($"{done} — 목록의 쪽 가운데 옮겨진 것이 있으니 목록을 비우고 다시 올려 줘냥") : done;
    }

    /// <summary>입력: 파일 경로·폴더 / 반환: 그 폴더 안의 파일인지 (대소문자 무시)</summary>
    private static bool IsInside(string file, string folder) =>
        Path.GetFullPath(file).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
