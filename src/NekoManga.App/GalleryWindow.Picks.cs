using System.Windows;
using System.Windows.Input;
using NekoManga.Core;
using NekoManga.Core.Gallery;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace NekoManga.App;

// 갤러리 창 — 여러 작품 고르기: 카드의 고르기 칸으로 골라 한 번에 받거나 받고 번역함 (무엇을 받을지는 Core GalleryPicks)
public partial class GalleryWindow
{
    private GalleryCard? _lastPick;   // 마지막으로 고르거나 푼 카드 (Shift로 여기부터 고름)
    private GalleryPicks _picks = new([], [], []);

    /// <summary>고르기 칸 누름 (묶음이 카드의 값을 이미 바꿈) — Shift면 앞서 누른 카드부터 여기까지 같은 값으로</summary>
    private void Pick_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;   // 칸은 카드 단추 안에 있음 — 누름이 올라가면 작품까지 열림
        if ((sender as FrameworkElement)?.Tag is GalleryCard card) Pick(card, card.Picked, range: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    /// <summary>입력: 카드·고를지·앞서 누른 카드부터인지 / 기능: 카드를 고르거나 풂</summary>
    internal void Pick(GalleryCard card, bool on, bool range)
    {
        int to = _cards.IndexOf(card), from = range && _lastPick != null && _cards.IndexOf(_lastPick) is >= 0 and var last ? last : to;
        for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++) _cards[i].Picked = on;
        _lastPick = card;
        ShowPicks();
    }

    private void BtnPickAll_Click(object sender, RoutedEventArgs e) => PickAll(true);
    private void BtnPickNone_Click(object sender, RoutedEventArgs e) => PickAll(false);

    private void PickAll(bool on)
    {
        foreach (var card in _cards) card.Picked = on;
        _lastPick = null;
        ShowPicks();
    }

    /// <summary>고른 작품들의 줄을 지금 상태에 맞춤 (하나도 안 골랐으면 숨김)</summary>
    private void ShowPicks()
    {
        var chosen = _cards.Where(c => c.Picked).Select(c => c.Info).ToList();
        BarPicks.Visibility = chosen.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (chosen.Count == 0) return;
        _picks = GalleryPicks.Of(chosen, _settings, id => _line?.JobOf(id), id => _store?.Of(id));
        var text = _picks.Receive.Count > 0 ? Loc.F($"{chosen.Count}권 고름 · 새로 받을 쪽 {_picks.Pages:N0}쪽") : Loc.F($"{chosen.Count}권 고름");
        if (_picks.Translate.Count > 0 && _picks.OnlyReceive.Count > 0) text += "\n" + Loc.F($"번역할 수 없는 작품 {_picks.OnlyReceive.Count}권은 받기만 한다냥");
        else if (_picks.Works.Count == 0) text += "\n" + Loc.T("고른 작품은 이미 다 받았거나 줄에 있다냥");
        TxtPicks.Text = text;
        bool can = _line != null && !_gettingModels && !_closeWhenIdle;
        // 단추의 수 = 실제로 줄에 드는 수
        BtnGetPicks.Content = Loc.F($"{_picks.Receive.Count}권 받기");
        BtnGetPicks.IsEnabled = can && _picks.Receive.Count > 0;
        BtnGetTranslatePicks.Content = Loc.F($"{_picks.Translate.Count}권 받고 번역 ▶");
        BtnGetTranslatePicks.IsEnabled = can;
        BtnGetTranslatePicks.Visibility = _picks.Translate.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnGetPicks_Click(object sender, RoutedEventArgs e) => await AddPicksAsync(translate: false);
    private async void BtnGetTranslatePicks_Click(object sender, RoutedEventArgs e) => await AddPicksAsync(translate: true);

    /// <summary>입력: 번역까지 할지 / 기능: 고른 작품을 줄에 넣고 고른 것을 풂 (많으면 묻고, 번역까지면 번역 모델부터 챙김)</summary>
    internal async Task AddPicksAsync(bool translate)
    {
        ShowPicks();   // 그사이 다 받아진 작품이 있을 수 있음
        if (_line is not { } line || (translate ? _picks.Works : _picks.Receive).Count == 0) return;
        var (picks, chosen) = (_picks, _cards.Where(c => c.Picked).ToList());
        if (picks.Receive.Count > GalleryPicks.AskOver && MessageBox.Show(this, Loc.F($"작품 {picks.Receive.Count}권(쪽 {picks.Pages:N0}장)을 차례대로 받을까냥?\n· 도중에 언제든 멈출 수 있다냥"),
                "NekoManga", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (translate && !await EnsureModelsAsync([.. picks.Translate.Select(i => i.BookLanguage).Distinct()])) return;
        if (_closed.IsCancellationRequested || _line != line) return;   // 모델을 받는 사이 창을 닫았거나 받는 폴더를 바꿈
        foreach (var card in chosen) card.Picked = false;   // 모델을 받는 사이 더 고른 것은 그대로
        ShowPicks();
        int added = await Task.Run(() => line.Add(picks, translate));
        Notice(Loc.F($"{added}권을 줄에 넣었다냥 — 아래에서 하나씩 받는다냥"));
        ShowDetailState();
    }

    /// <summary>창의 글쇠: Ctrl+F 찾기 칸 · F5 새로 고침 · Ctrl+A 모두 고르기 · Esc 고른 것 풀기 (글을 치는 중이면 뒤의 둘은 칸의 것)</summary>
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool typing = Keyboard.FocusedElement is TextBoxBase, ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.F)
        {
            TxtQuery.Focus();
            TxtQuery.SelectAll();
        }
        else if (e.Key == Key.F5) { e.Handled = true; await SearchAsync(); return; }
        else if (ctrl && e.Key == Key.A && !typing && _cards.Count > 0) PickAll(true);
        else if (e.Key == Key.Escape && !typing && BarPicks.IsVisible) PickAll(false);
        else return;
        e.Handled = true;
    }
}
