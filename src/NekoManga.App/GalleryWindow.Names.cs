using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NekoManga.Core;
using NekoManga.Core.Gallery;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace NekoManga.App;

// 갤러리 창 — 찾기 칸 아래에 뜨는 줄들: 치는 말에 맞는 이름(설정에서 태그 목록 파일을 고른 사용자만), 칸이 비었으면 저장한 말과 최근에 찾은 말
public partial class GalleryWindow
{
    private GalleryNameList? _names;             // 태그 목록의 이름들 (없으면 자동 완성이 안 뜸)
    private (string Text, int Caret) _namesAt;   // 지금 뜬 줄들이 맞춰진 글과 커서

    /// <summary>태그 목록의 사본을 뒤에서 읽음 (이름이 12만 개면 반 초쯤)</summary>
    private async Task LoadNamesAsync()
    {
        _names = await Task.Run(() => GalleryNameList.Load(GalleryFolders.Names));
        ShowNames();
    }

    private void TxtQuery_TextChanged(object sender, TextChangedEventArgs e)
    {
        ShowNames();
        ShowSaved();
    }

    private void TxtQuery_SelectionChanged(object sender, RoutedEventArgs e) => ShowNames();
    private void TxtQuery_Entered(object sender, KeyboardFocusChangedEventArgs e) => ShowNames();
    private void TxtQuery_Left(object sender, KeyboardFocusChangedEventArgs e) => HideNames();

    /// <summary>이미 쓰는 중인 빈 칸을 또 누르면 저장한 말들을 다시 보임</summary>
    private void TxtQuery_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!PopNames.IsOpen && string.IsNullOrWhiteSpace(TxtQuery.Text)) ShowNamesAgain();
    }

    /// <summary>닫은 줄들을 같은 자리에서 다시 보임</summary>
    private void ShowNamesAgain()
    {
        _namesAt = default;
        ShowNames();
    }

    /// <summary>찾기 칸에서 치던 말에 맞는 줄들을 칸 아래에 보임 (맞는 것이 없거나 칸을 안 쓰는 중이면 닫음)</summary>
    private void ShowNames()
    {
        if (!TxtQuery.IsKeyboardFocusWithin) { HideNames(); return; }
        // 글이 바뀔 때와 커서가 움직일 때 다 옴 — 같은 자리면 그대로 (Esc로 닫은 것도 다시 안 엶)
        var at = (TxtQuery.Text, TxtQuery.CaretIndex);
        if (at == _namesAt) return;
        _namesAt = at;
        if (string.IsNullOrWhiteSpace(at.Text)) { ShowPast(); return; }
        ListNames.ItemsSource = _names?.Suggest(at.Text, at.CaretIndex).Select(s => new GallerySuggestRow(s)).ToList();
        PopNames.IsOpen = ListNames.Items.Count > 0;
        BtnForgetRecent.Visibility = Visibility.Collapsed;
        TxtNamesHint.Text = Loc.T("↑↓로 고르고 Enter나 Tab으로 넣는다냥");
        // 종류 없이 친 낱말은 고르지 않으면 낱말로 찾음
        if (GalleryQuery.Parse(at.Text).Terms is [.., { Kind: GalleryTermKind.Word }]) TxtNamesHint.Text += "\n" + Loc.T("· 고르지 않고 Enter를 누르면 제목·작가·태그에 이 낱말이 든 작품을 찾는다냥");
    }

    /// <summary>저장한 말과 최근에 찾은 말을 보임 (없으면 안 뜸)</summary>
    private void ShowPast()
    {
        var rows = GalleryPast.Rows(_settings).Select(r => new GalleryPastRow(r.Text, r.Saved)).ToList();
        ListNames.ItemsSource = rows;
        TxtNamesHint.Text = Loc.T("누르면 바로 찾고, ☆를 누르면 저장해 둔다냥");
        BtnForgetRecent.Visibility = rows.Any(r => !r.Saved) ? Visibility.Visible : Visibility.Collapsed;
        PopNames.IsOpen = rows.Count > 0;
    }

    private void HideNames()
    {
        PopNames.IsOpen = false;
        _namesAt = default;
    }

    /// <summary>줄들이 떠 있을 때의 글쇠: ↑↓ 고르기 · Enter 고른 것 넣기 (안 골랐으면 그대로 찾기) · Tab 고른 것이나 첫 것 넣기 · Esc 닫기. 닫혀 있으면 ↓로 엶</summary>
    private async void TxtQuery_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!PopNames.IsOpen)
        {
            if (e.Key != Key.Down) return;
            ShowNamesAgain();
            e.Handled = PopNames.IsOpen;
            return;
        }
        int chosen = ListNames.SelectedIndex;
        bool past = ListNames.Items[0] is GalleryPastRow;
        switch (e.Key)
        {
            case Key.Down: ListNames.SelectedIndex = Math.Min(chosen + 1, ListNames.Items.Count - 1); break;
            case Key.Up: ListNames.SelectedIndex = Math.Max(chosen - 1, -1); break;
            case Key.Enter when chosen >= 0:
                e.Handled = true;   // 기다리는 동안 이 글쇠가 찾기로 넘어가지 않게
                await UseRowAsync(chosen);
                return;
            case Key.Tab when Keyboard.Modifiers == ModifierKeys.None && !past:
                e.Handled = true;
                await UseRowAsync(Math.Max(chosen, 0));
                return;
            case Key.Escape: PopNames.IsOpen = false; break;
            default: return;
        }
        if (ListNames.SelectedItem != null) ListNames.ScrollIntoView(ListNames.SelectedItem);
        e.Handled = true;
    }

    /// <summary>줄을 누르면 넣거나 찾음 — 저장한 말의 줄은 별표와 ✕도 받음 (글쇠 초점은 찾기 칸에 그대로)</summary>
    private async void ListNames_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement at || ListNames.Items.IndexOf(at.DataContext) is not (>= 0 and var index)) return;   // 스크롤 막대
        e.Handled = true;
        if (at.DataContext is GalleryPastRow past && at.Tag is "mark" or "drop")
        {
            if (at.Tag is "mark") GalleryPast.Save(_settings, past.Text, on: !past.Saved);
            else GalleryPast.Forget(_settings, past.Text);
            KeepPast();
            return;
        }
        await UseRowAsync(index);
    }

    private void BtnForgetRecent_Click(object sender, RoutedEventArgs e)
    {
        GalleryPast.ForgetRecent(_settings);
        KeepPast();
    }

    /// <summary>바꾼 찾는 말들을 저장하고 화면을 맞춤</summary>
    private void KeepPast()
    {
        SaveSettings();
        ShowPast();
        ShowSaved();
    }

    /// <summary>입력: 뜬 줄의 차례 / 기능: 이름이면 치던 말을 그 이름으로 바꿔 넣고, 저장한 말이면 그 말로 찾음</summary>
    private async Task UseRowAsync(int index)
    {
        if (index < 0 || index >= ListNames.Items.Count) return;
        if (ListNames.Items[index] is GalleryPastRow past)
        {
            TxtQuery.Text = past.Text;
            TxtQuery.CaretIndex = past.Text.Length;
            await SearchAsync();
        }
        else if (ListNames.Items[index] is GallerySuggestRow row)
        {
            var (text, caret) = GalleryNameList.Put(TxtQuery.Text, TxtQuery.CaretIndex, row.Suggestion);
            TxtQuery.Text = text;
            TxtQuery.CaretIndex = caret;
        }
    }

    // ── 저장하기 ──

    /// <summary>찾기 칸의 말 (못 풀었거나 비었거나 작품 번호면 빈 글)</summary>
    private string TypedQuery => GalleryQuery.Parse(TxtQuery.Text) is { Problem: null } query ? query.Text : "";

    /// <summary>[☆] — 찾기 칸의 말을 저장하거나 저장을 풂</summary>
    private void BtnSaveQuery_Click(object sender, RoutedEventArgs e)
    {
        GalleryPast.Save(_settings, TypedQuery, on: !GalleryPast.IsSaved(_settings, TypedQuery));
        SaveSettings();
        ShowSaved();
    }

    /// <summary>별표 단추를 찾기 칸의 말에 맞춤</summary>
    private void ShowSaved()
    {
        BtnSaveQuery.IsEnabled = TypedQuery.Length > 0;
        BtnSaveQuery.Content = GalleryPast.IsSaved(_settings, TypedQuery) ? "★" : "☆";
    }
}
