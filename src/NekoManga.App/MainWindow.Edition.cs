// 메인 창: 번역본 폴더를 정하면 번역 대신 그 판의 말풍선을 그림째 옮김
// 폴더는 이 실행 동안만 듦 (설정에 안 남김). 번역 스위치가 이 기능의 스위치
using System.IO;
using System.Windows;
using NekoManga.Core;

namespace NekoManga.App;

public partial class MainWindow
{
    /// <summary>번역본 폴더. 비면 보통의 번역</summary>
    private string _editionDir = "";

    /// <summary>지금 정해 둔 번역본 폴더 (결과 창의 영역 다시 번역이 읽음), 없으면 null</summary>
    internal static string? EditionDirNow { get; private set; }

    /// <summary>[📚] 단추: 왼쪽 클릭에도 메뉴를 엶 (ContextMenu는 오른쪽 클릭 전용)</summary>
    private void BtnEdition_Click(object sender, RoutedEventArgs e)
    {
        MnuEditionOff.IsEnabled = _editionDir.Length > 0;
        if (sender is FrameworkElement { ContextMenu: { } menu } el) { menu.PlacementTarget = el; menu.IsOpen = true; }
    }

    /// <summary>[번역본 폴더 고르기…]: 폴더를 골라 번역본으로 정함</summary>
    private void EditionPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = Loc.T("번역본 폴더 (같은 만화의 번역된 판)"), UseDescriptionForTitle = true };
        if (Directory.Exists(_editionDir)) dlg.SelectedPath = _editionDir;
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        SetEdition(dlg.SelectedPath);
    }

    /// <summary>[가져오기 끄기]: 보통의 번역으로 되돌림</summary>
    private void EditionOff_Click(object sender, RoutedEventArgs e) => SetEdition("");

    /// <summary>번역본 폴더를 정하고 카드 안내·단추·상태 줄을 맞춤</summary>
    /// <param name="dir">번역본 폴더 ("" = 끔, 그림 없는 폴더는 안 받음)</param>
    internal void SetEdition(string dir)
    {
        dir = dir.Trim();
        int pages = 0;
        if (dir.Length > 0)
        {
            try { pages = Directory.GetFiles(dir).Count(ImgIo.IsImageFile); } catch { }
            // 그림이 없는 폴더(상위 폴더 등)는 안 받음
            if (pages == 0) { TxtStatus.Text = Loc.T("그 폴더에는 그림이 없다냥 — 번역본의 쪽이 든 폴더를 골라 줘냥"); return; }
        }
        _editionDir = dir;
        bool on = dir.Length > 0;
        EditionDirNow = on ? dir : null;
        UiText.Bind(HintTranslate, System.Windows.Controls.TextBlock.TextProperty, () => _editionDir.Length > 0
            ? Loc.F($"번역본에서 말풍선을 가져온다냥: {Path.GetFileName(Path.TrimEndingDirectorySeparator(_editionDir))}")
            : Loc.T("말풍선을 읽고 한국어로 식자까지 한다냥 · 내장 AI"));
        HintTranslate.ToolTip = on ? dir : null;
        BtnEdition.Appearance = on ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        if (!on) { TxtStatus.Text = Loc.T("번역본에서 가져오기를 껐다냥 — 번역은 보통대로 돈다냥"); return; }
        // 번역 스위치가 꺼져 있으면 켬 (Feature_Changed가 설정에 남김)
        if (SwTranslate.IsChecked != true) SwTranslate.IsChecked = true;
        TxtStatus.Text = Loc.F($"번역본 폴더를 정했다냥 ({pages}장) — [시작]하면 그 말풍선을 원고에 옮긴다냥");
    }
}
