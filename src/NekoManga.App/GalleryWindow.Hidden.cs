using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NekoManga.Core;
using NekoManga.Core.Gallery;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace NekoManga.App;

// 갤러리 창 — 숨길 태그와 상세의 태그를 오른쪽 클릭했을 때의 메뉴 (무엇이 걸리는지는 Core GalleryHide)
public partial class GalleryWindow
{
    private const int HideNamesShown = 8;
    private IReadOnlyList<GalleryHide> _hide = [];
    private int _hiddenCards;       // 숨길 태그를 더해 지금 목록에서 걷은 카드 수
    private long _hiddenShutAt;     // 숨길 태그 칸이 닫힌 때

    private void PopHidden_Closed(object? sender, EventArgs e) => _hiddenShutAt = Environment.TickCount64;

    /// <summary>[숨길 태그] — 정해 둔 태그와 더하는 칸을 열거나 닫음</summary>
    private void BtnHidden_Click(object sender, RoutedEventArgs e)
    {
        // 열린 칸은 밖을 누르는 순간 닫힘 — 그 누름이 이 단추면 다시 열지 않음
        if (Environment.TickCount64 - _hiddenShutAt < 300) return;
        PopHidden.IsOpen = true;
        TxtHide.Focus();
    }

    /// <summary>단추의 수와 정해 둔 태그들을 설정에 맞춤</summary>
    private void ShowHidden()
    {
        _hide = GalleryHide.Parse(_settings.GalleryHidden);
        BtnHidden.Content = _hide.Count > 0 ? Loc.F($"숨길 태그 · {_hide.Count}") : Loc.T("숨길 태그");
        ListHidden.ItemsSource = _hide.Select(h => new GalleryHideRow(h)).ToList();
        TxtNoHidden.Visibility = _hide.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>입력: 숨길 말 / 기능: 설정에 더하고, 지금 목록에서도 그 작품들을 걷음</summary>
    internal void HideTag(GalleryHide hide)
    {
        if (!GalleryHide.Add(_settings, hide)) { Notice(Loc.F($"이미 숨기는 태그다냥: {hide.Text}")); return; }
        SaveSettings();
        ShowHidden();
        int gone = 0;
        bool asked = false;   // 지금 찾는 말에 든 태그
        if (_list is { } list)
        {
            list.Hide = _hide;
            foreach (var card in _cards.Where(c => list.Hides(c.Info)).ToList())
            {
                _cards.Remove(card);
                gone++;
            }
            _hiddenCards += gone;
            asked = !list.Hide.Contains(hide);
            if (_ended && _cards.Count == 0) ShowMore(NothingFound(), null);   // 더 읽을 것이 없어 글이 '끝'으로 남아 있음
        }
        Notice(gone > 0 ? Loc.F($"{hide.Text} — 지금 목록에서 {gone}권을 숨겼다냥. [숨길 태그]에서 되돌릴 수 있다냥")
            : asked ? Loc.F($"{hide.Text} — 지금은 찾는 말에 들어 있어 그대로 보이고, 다른 목록에서는 숨긴다냥") : Loc.F($"{hide.Text} — 이제 목록에 안 나온다냥"));
        ShowHead();
        ShowPicks();
    }

    /// <summary>정해 둔 태그를 누르면 숨기기를 풀고 목록을 새로 읽음 (걷은 작품이 다시 보이게)</summary>
    private async void HiddenChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not GalleryHideRow row) return;
        GalleryHide.Drop(_settings, row.Hide);
        SaveSettings();
        ShowHidden();
        await ShowAsync(_query);
    }

    private void BtnHideAdd_Click(object sender, RoutedEventArgs e) => HideTyped();

    /// <summary>친 이름을 숨길 태그로 더함</summary>
    private void HideTyped()
    {
        if (GalleryHide.Of(TxtHide.Text) is not { } hide) return;
        TxtHide.Text = "";
        HideTag(hide);
    }

    /// <summary>치는 말에 맞는 태그 목록의 이름들 (태그 목록 파일을 고른 사용자만)</summary>
    private void TxtHide_TextChanged(object sender, TextChangedEventArgs e) =>
        ListHideNames.ItemsSource = _names?.Suggest(TxtHide.Text, TxtHide.Text.Length, HideNamesShown).Select(s => new GallerySuggestRow(s)).ToList();

    private void HideName_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not GallerySuggestRow row) return;
        TxtHide.Text = row.Suggestion.Text;
        HideTyped();
    }

    private void TxtHide_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) HideTyped();
        else if (e.Key == Key.Escape) PopHidden.IsOpen = false;
        else return;
        e.Handled = true;
    }

    // ── 상세의 태그를 오른쪽 클릭 ──

    /// <summary>찾기 · 찾는 말에 더하기 · 빼기 · 숨기기 (다른 언어판에는 없음)</summary>
    private void Chip_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { Tag: GalleryChip { OpenId: null } chip } button) return;
        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = button };
        void Item(string text, Action does)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => does();
            menu.Items.Add(item);
        }
        Item(Loc.T("이 말로 찾기"), () => Chip_Click(button, new RoutedEventArgs()));
        Item(Loc.T("찾는 말에 더하기"), () => _ = SearchWithAsync(chip.Query));
        Item(Loc.T("이 말이 붙은 작품 빼고 찾기"), () => _ = SearchWithAsync("-" + chip.Query));
        menu.Items.Add(new Separator());
        Item(Loc.T("목록에서 늘 숨기기"), () => HideTag(GalleryHide.Of(chip.Query)!));
        menu.IsOpen = true;
    }

    /// <summary>입력: 더할 말 / 기능: 지금 목록의 찾는 말에 더해 다시 찾음</summary>
    internal async Task SearchWithAsync(string more)
    {
        TxtQuery.Text = $"{_query.Text} {more}".Trim();
        await SearchAsync();
    }
}
