using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Gallery;
using NekoManga.Core.Library;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;

namespace NekoManga.App;

/// <summary>갤러리 창 — 설정에 넣은 갤러리 사이트에서 작품을 찾아 작가 폴더 꼴로 받고, 받는 대로 번역함</summary>
/// <remarks>위 = 찾는 말, 가운데 = 작품 카드와 고른 작품, 아래 = 받기·번역 줄 (Core의 GalleryLine). 메인 창의 목록·[시작]과는 따로 돎.
/// 창을 열면 목록 한 쪽과 그 표지만 청함. 받다 만 작품은 '멈춤'으로 보이고 눌러야 이어 함. 창을 닫으면 요청이 안 나감</remarks>
public partial class GalleryWindow
{
    /// <summary>시험용: 사이트를 읽는 어댑터를 만드는 자리 (하네스가 가짜 사이트를 꽂음 — 설정 창의 [연결 확인]도 씀)</summary>
    private static Func<string, string, GallerySite>? SiteFactory { get; set; }

    /// <summary>시험용: 번역 줄을 만드는 자리 (하네스가 작품을 도는 대역을 꽂음 — 있으면 번역 모델 확인도 건너뜀)</summary>
    private static Func<AppSettings, BookQueue>? QueueFactory { get; set; }

    /// <summary>시험용: ChatGPT 로그인 확인 (하네스가 대역을 꽂음 — 있으면 Codex 파일도 안 봄)</summary>
    private static Func<CancellationToken, Task<bool>>? QueueLoginCheck { get; set; }

    /// <summary>한 번에 읽는 작품 수와 이어 붙이는 횟수의 한도 (그 뒤로는 찾는 말을 좁히라고 알림)</summary>
    private const int PageSize = 24, MostPages = 40;
    /// <summary>카드의 표지·상세의 표지를 푸는 높이 (px)</summary>
    private const int CardCover = 280, DetailCover = 600;
    /// <summary>목록의 끝에 이만큼 가까워지면 다음 작품을 읽음 (px)</summary>
    private const double NearEnd = 400;

    private readonly AppSettings _settings;
    private readonly GallerySite _site;
    private readonly ObservableCollection<GalleryCard> _cards = [];
    private readonly ObservableCollection<GalleryJobRow> _jobs = [];
    private readonly CancellationTokenSource _closed = new();   // 창을 닫으면 도는 요청을 다 거둠
    private CancellationTokenSource _listCts = new(), _detailCts = new();
    private GalleryList? _list;
    private GalleryLine? _line;
    private GalleryStore? _store;
    private (int Received, int Translated) _before;   // 받는 폴더를 바꾸기 전의 줄이 한 것
    private GalleryInfo? _selected;
    private GalleryQuery _query = GalleryQuery.Parse("");   // 지금 목록의 찾는 말 (비면 새 작품)
    private int _pages;              // 지금 목록에서 읽은 쪽 수
    private bool _loading;           // 다음 작품을 읽는 중
    private bool _auto;              // 굴리면 저절로 이어 읽음 (끝났거나 막혔으면 단추로만)
    private bool _ended;             // 지금 목록을 끝까지 읽음
    private bool _gettingModels;     // 번역 모델을 받는 중
    private bool _translatingShown;  // 줄들이 번역이 도는 중인 것으로 맞춰져 있음
    private bool _closeWhenIdle;     // 도는 일이 멈추면 닫음
    private bool _stopped;           // 닫으려고 멈춘 줄이 다 멎음

    /// <summary>입력: 설정 (목록의 언어·받는 폴더를 여기에 적고 저장함) / 기능: 창을 짓고, 뜨면 새 작품을 읽음</summary>
    public GalleryWindow(AppSettings settings)
    {
        _settings = settings;
        _site = NewSite(settings.GallerySite, settings.GalleryData);
        InitializeComponent();
        UiText.Apply(this);   // XAML 글을 화면 언어로 (뜨기 전에)
        // 화면보다 크면 줄임 (아래 줄이 화면 밖에 뜨지 않게)
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 16));
        Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 16));
        ListWorks.ItemsSource = _cards;
        ListJobs.ItemsSource = _jobs;
        foreach (ComboBoxItem item in CmbLanguage.Items) item.IsSelected = (string)item.Tag == settings.GalleryLanguages;
        ShowHidden();
        ShowSaved();
        ShowLine();
        // 받는 폴더를 훑는 동안 목록부터 보임 (받은 작품이 많으면 몇 초 걸림 — 다 훑으면 카드의 꼬리표를 맞춤)
        Loaded += async (_, _) => await Task.WhenAll(LoadLineAsync(), SearchAsync(), LoadNamesAsync());
        // 뜬 이름들은 창을 안 따라다님
        LocationChanged += (_, _) => HideNames();
        SizeChanged += (_, _) => HideNames();
        Deactivated += (_, _) => HideNames();
    }

    /// <summary>이 창이 다 받은 작품 수 (메인 창이 닫힌 뒤에 봄)</summary>
    public int Received => _before.Received + (_line?.Received ?? 0);

    /// <summary>이 창이 번역한 작품 수 (메인 창이 닫힌 뒤에 봄)</summary>
    public int Translated => _before.Translated + (_line?.Translated ?? 0);

    /// <summary>입력: 사이트 주소·자료 주소 / 반환: 그 사이트를 읽는 어댑터</summary>
    internal static GallerySite NewSite(string site, string data) => SiteFactory?.Invoke(site, data) ?? new GallerySite(site, data);

    // ── 찾기 ──

    private async void BtnSearch_Click(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void BtnMore_Click(object sender, RoutedEventArgs e) => await MoreAsync();

    /// <summary>찾기 칸에서 Enter = 찾기</summary>
    private async void TxtQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync();
    }

    /// <summary>언어를 바꾸면 설정에 적고 같은 말로 다시 찾음</summary>
    private async void CmbLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || (CmbLanguage.SelectedItem as ComboBoxItem)?.Tag is not string languages || languages == _settings.GalleryLanguages) return;
        _settings.GalleryLanguages = languages;
        SaveSettings();
        await SearchAsync();
    }

    /// <summary>찾기 칸의 말로 목록을 처음부터 읽음 (작품 번호나 주소면 그 작품을 엶)</summary>
    internal async Task SearchAsync()
    {
        PopNames.IsOpen = false;
        var query = GalleryQuery.Parse(TxtQuery.Text);
        if (query.Problem is { } problem) { Notice(problem); return; }
        Notice(null);
        if (query.OpenId is { } id) { await OpenAsync(id); return; }
        await ShowAsync(query);
    }

    /// <summary>입력: 찾는 말 / 기능: 그 목록을 처음부터 읽음</summary>
    private async Task ShowAsync(GalleryQuery query)
    {
        // 앞 목록의 요청은 거둠
        _listCts.Cancel();
        _listCts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        _cards.Clear();
        ScrCards.ScrollToTop();
        _pages = 0;
        _loading = false;
        _query = query;
        _hiddenCards = 0;
        _list = _site.Open(query, GalleryLanguages.Names(_settings.GalleryLanguages), _hide);
        ShowPicks();
        await MoreAsync();
    }

    /// <summary>목록을 끝까지 굴리면 다음 작품을 읽음 (첫 쪽이 창을 다 못 채웠을 때도)</summary>
    private async void ScrCards_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_auto && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - NearEnd) await MoreAsync();
    }

    /// <summary>다음 작품들을 읽어 카드로 붙임</summary>
    internal async Task MoreAsync()
    {
        if (_loading || _list is not { } list) return;
        var ct = _listCts.Token;
        _loading = true;
        _auto = _ended = false;
        ShowMore(Loc.T("작품을 불러오는 중이다냥…"), null);
        ShowHead();
        try
        {
            var (works, ended) = await Task.Run(() => list.NextWorksAsync(PageSize, ct), ct);
            if (list != _list) return;   // 그사이 새로 찾음
            _pages++;
            foreach (var info in works)
            {
                // 읽는 사이 새 작품이 올라오면 앞에서 본 작품이 한 번 더 나옴
                if (_cards.Any(c => c.Info.Id == info.Id)) continue;
                // 읽는 사이 숨기기로 한 태그가 붙음
                if (list.Hides(info)) { _hiddenCards++; continue; }
                var card = new GalleryCard(info);
                card.Show(_line?.JobOf(info.Id), _store?.Of(info.Id));
                card.Selected = info.Id == _selected?.Id;
                _cards.Add(card);
                _ = LoadCoverAsync(card, ct);
            }
            // 찾은 것이 있는 말만 최근 것으로 남김
            if (_pages == 1 && works.Count > 0 && _query.Text.Length > 0)
            {
                GalleryPast.Searched(_settings, _query.Text);
                SaveSettings();
            }
            _ended = ended;
            if (ended) ShowMore(_cards.Count == 0 ? NothingFound() : Loc.T("여기가 끝이다냥"), null);
            else if (_pages >= MostPages) ShowMore(Loc.F($"작품 {_cards.Count}권까지 보였다냥 — 더 보려면 찾는 말을 좁혀 줘냥"), null);
            // 보여 줄 수 없는 작품만 이어진 자리 — 저절로 이어 읽으면 요청이 쏟아져서 눌러야 더 읽음
            else if (works.Count == 0) ShowMore(Loc.T("이 자리에는 보여 줄 수 있는 작품이 없다냥"), Loc.T("더 찾아보기"));
            else
            {
                ShowMore("", null);
                _auto = true;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            if (list == _list) ShowMore(ex.Message, Loc.T("다시 해 보기"));
        }
        finally
        {
            if (list == _list) _loading = false;
        }
        if (list == _list) ShowHead();
    }

    /// <summary>찾은 작품이 없을 때의 글 — 넓혀 볼 만한 것이 있으면 함께</summary>
    private string NothingFound()
    {
        if (_list!.Hidden + _hiddenCards > 0) return Loc.T("보여 줄 작품이 없다냥 — 찾은 작품이 전부 숨길 태그에 걸렸다냥");
        var lines = new List<string> { Loc.T("찾은 작품이 없다냥") };
        if (_query.Terms.Any(t => t is { Kind: GalleryTermKind.Word, Exclude: false })) lines.Add(Loc.T("· 낱말은 제목에 띄어 쓴 만큼 통째로 적어야 나온다냥"));
        if (_query.Terms.Count > 0 && _settings.GalleryLanguages != "all") lines.Add(Loc.T("· 언어를 '전체 언어'로 바꾸면 더 나올 수 있다냥"));
        return string.Join("\n", lines);
    }

    /// <summary>카드의 표지를 읽어 채움 (못 읽으면 빈 칸으로 둠)</summary>
    private async Task LoadCoverAsync(GalleryCard card, CancellationToken ct)
    {
        try
        {
            var bytes = await Task.Run(() => _site.CoverAsync(card.Info, ct), ct);
            card.Cover = await Task.Run(() => Pictures.FromBytes(bytes, CardCover), ct);
        }
        catch (OperationCanceledException) { }   // 새로 찾았거나 창을 닫음
        catch (GalleryException) { }
    }

    /// <summary>목록의 이름과 수 (숨길 태그에 걸린 수까지 — 작품이 적어 보이는 까닭)</summary>
    private void ShowHead()
    {
        string name = _query.Text.Length > 0 ? Loc.F($"찾은 작품 · {_query.Text}") : Loc.T("새 작품");
        if (_list?.Total is { } total) name = Loc.F($"{name} · 모두 {total:N0}권");
        TxtHead.Text = (_list?.Hidden ?? 0) + _hiddenCards is > 0 and var hidden ? Loc.F($"{name} · 숨긴 작품 {hidden:N0}권") : name;
    }

    /// <summary>입력: 목록 끝의 글·단추의 글 (없으면 null)</summary>
    private void ShowMore(string text, string? button)
    {
        TxtMore.Text = text;
        BtnMore.Content = button;
        BtnMore.Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── 고른 작품 ──

    /// <summary>카드를 누르면 자세히 보임 (Ctrl이면 고르거나 풀고, Shift면 앞서 고른 카드부터 여기까지 고름)</summary>
    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not GalleryCard card) return;
        if (Keyboard.Modifiers == ModifierKeys.Control) Pick(card, !card.Picked, range: false);
        else if (Keyboard.Modifiers == ModifierKeys.Shift) Pick(card, on: true, range: true);
        else Select(card.Info);
    }

    /// <summary>상세의 작가·태그를 누르면 그 말로 찾고, 다른 언어판을 누르면 그 작품을 엶</summary>
    private async void Chip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not GalleryChip chip) return;
        if (chip.OpenId is { } id) { await OpenAsync(id); return; }
        TxtQuery.Text = chip.Query;
        await SearchAsync();
    }

    private async void BtnKorean_Click(object sender, RoutedEventArgs e)
    {
        if (_selected?.KoreanEdition is { } korean) await OpenAsync(korean.Id);
    }

    /// <summary>입력: 작품 번호 / 기능: 그 작품을 상세에 엶 (목록은 그대로)</summary>
    internal async Task OpenAsync(int id)
    {
        Notice(null);
        var ct = NewDetail();
        try
        {
            var info = await Task.Run(() => _site.InfoAsync(id, ct), ct);
            if (ct.IsCancellationRequested) return;
            if (info.RefusalText is { } refusal) { Notice(refusal); return; }
            Select(info);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }   // 다른 작품을 엶·창을 닫음
        catch (Exception ex) { Notice(ex.Message); }
    }

    /// <summary>앞 작품의 요청을 거두고 새 표를 줌</summary>
    private CancellationToken NewDetail()
    {
        _detailCts.Cancel();
        _detailCts = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
        return _detailCts.Token;
    }

    /// <summary>입력: 작품 / 기능: 상세에 보이고 카드를 고른 것으로 표시함</summary>
    private async void Select(GalleryInfo info)
    {
        var ct = NewDetail();
        _selected = info;
        foreach (var card in _cards) card.Selected = card.Info.Id == info.Id;
        TxtNoDetail.Visibility = Visibility.Collapsed;
        PnlDetail.Visibility = Visibility.Visible;
        ScrDetail.ScrollToTop();
        TxtTitle.Text = GalleryTexts.TitleOf(info);
        TxtOriginal.Text = info.JapaneseTitle == TxtTitle.Text ? "" : info.JapaneseTitle;
        TxtOriginal.Visibility = TxtOriginal.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtFacts.Text = GalleryTexts.FactsOf(info);
        ListFacts.ItemsSource = GalleryTexts.FactsListOf(info);
        ShowDetailState();
        // 큰 표지가 올 때까지 카드의 작은 표지를 보임
        ImgDetail.Source = _cards.FirstOrDefault(c => c.Info.Id == info.Id)?.Cover;
        try
        {
            var bytes = await Task.Run(() => _site.CoverAsync(info, ct), ct);
            var cover = await Task.Run(() => Pictures.FromBytes(bytes, DetailCover), ct);
            if (!ct.IsCancellationRequested) ImgDetail.Source = cover;
        }
        catch (OperationCanceledException) { }
        catch (GalleryException) { }   // 표지가 없어도 받을 수는 있음
    }

    /// <summary>고른 작품의 단추와 안내를 지금 상태에 맞춤</summary>
    private void ShowDetailState()
    {
        if (_selected is not { } info) return;
        var job = _line?.JobOf(info.Id);
        var held = _store?.Of(info.Id);
        bool here = held is { Complete: true }, active = job is { Active: true };
        string? cannot = GalleryLine.WhyNotTranslate(info.Language, _settings);
        BtnGet.Visibility = here || active ? Visibility.Collapsed : Visibility.Visible;
        BtnGet.IsEnabled = BtnGetTranslate.IsEnabled = _line != null && !_gettingModels && !_closeWhenIdle;
        // 이미 번역됐거나 번역까지 시킨 작품은 더 시킬 것이 없음
        BtnGetTranslate.Visibility = cannot != null || (active && job!.Translate) || (here && held!.Translated) ? Visibility.Collapsed : Visibility.Visible;
        BtnGetTranslate.Content = here || active ? Loc.T("번역 ▶") : Loc.T("받고 번역 ▶");
        BtnFolder.Visibility = here ? Visibility.Visible : Visibility.Collapsed;
        BtnView.Visibility = _jobs.FirstOrDefault(r => r.Id == info.Id) is { CanView: true } || (here && held!.Translated && _line?.Translating == false) ? Visibility.Visible : Visibility.Collapsed;
        BtnKorean.Visibility = info.KoreanEdition != null ? Visibility.Visible : Visibility.Collapsed;
        var lines = new List<string>();
        var (state, _) = GalleryTexts.CardState(job, held);
        if (state.Length > 0) lines.Add(state);
        if (info.KoreanEdition != null) lines.Add(Loc.T("이 작품은 한국어판이 있다냥"));
        if (cannot != null && !(here && held!.Translated)) lines.Add(cannot);
        TxtDetailNote.Text = string.Join("\n", lines);
        TxtDetailNote.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── 받기·번역 줄 ──

    private async void BtnGet_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } info) await AddAsync(info, translate: false);
    }

    private async void BtnGetTranslate_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } info) await AddAsync(info, translate: true);
    }

    /// <summary>작품을 줄에 넣음 (번역까지면 번역 모델부터 챙김 — 못 챙기면 넣지 않음)</summary>
    internal async Task AddAsync(GalleryInfo info, bool translate)
    {
        // 모델을 받는 사이 창을 닫았거나 받는 폴더를 바꿨으면 안 넣음 (옛 폴더의 줄에 들어가면 화면에 안 보이는 채로 돎)
        if (_line is not { } line || (translate && !await EnsureModelsAsync([info.BookLanguage])) || _closed.IsCancellationRequested || _line != line) return;
        await Task.Run(() => line.Add(info, translate));
        ShowDetailState();
    }

    private async void BtnJobContinue_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryJobRow row) await ContinueAsync([row.Id]);
    }

    private async void BtnContinueAll_Click(object sender, RoutedEventArgs e) =>
        await ContinueAsync(_line?.Jobs.Where(j => j.State is GalleryJobState.Stopped or GalleryJobState.Failed).Select(j => j.Id).ToList() ?? []);

    /// <summary>입력: 작품 번호들 / 기능: 멈췄거나 못 한 작품을 이어 함 (번역할 작품이 있으면 번역 모델부터 챙김)</summary>
    internal async Task ContinueAsync(IReadOnlyList<int> ids)
    {
        if (_line is not { } line || ids.Count == 0) return;
        var languages = ids.Where(id => line.JobOf(id) is { Translate: true }).Select(id => _store?.Of(id)?.Language).Where(l => l != null).Select(l => GalleryLanguages.BookOf(l!)).Distinct().ToList();
        bool ready = languages.Count == 0 || await EnsureModelsAsync(languages);
        if (_closed.IsCancellationRequested || _line != line) return;
        // 번역 모델이 없으면 받기만 하는 작품만 이어 함
        await Task.Run(() => { foreach (int id in ids.Where(id => ready || line.JobOf(id) is { Translate: false })) line.Continue(id); });
    }

    private void BtnJobStop_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryJobRow row) _line?.Stop(row.Id);
    }

    private void BtnStopAll_Click(object sender, RoutedEventArgs e) => _line?.StopAll();

    /// <summary>줄의 [치우기]·[버리기]</summary>
    private async void BtnJobDiscard_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryJobRow row) await DiscardAsync(row.Id);
    }

    /// <summary>입력: 작품 번호 / 기능: 쉬는 작품을 줄에서 뺌 (받다 만 것은 받던 쪽도 지움)</summary>
    internal async Task DiscardAsync(int id)
    {
        if (_line is not { } line) return;
        await Task.Run(() => line.Discard(id));
        if (line.JobOf(id) == null && _jobs.FirstOrDefault(r => r.Id == id) is { } row) _jobs.Remove(row);
        ShowJob(id);
    }

    private void BtnJobView_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryJobRow row) ShowResults(row.Id);
    }

    private void BtnView_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } info) ShowResults(info.Id);
    }

    /// <summary>입력: 작품 번호 / 기능: 그 작품의 결과 창을 엶 (번역이 도는 동안은 안 엶 — 같은 모델을 다툼. 떠 있는 동안 받아진 작품의 번역은 닫은 뒤에 시작함)</summary>
    private void ShowResults(int id)
    {
        if (_line is not { } line || _store?.Of(id) is not { Complete: true } held || !line.TryHoldTranslating()) return;
        try { BookTools.ShowResults(this, _settings, held.Path, held.PageNames); }
        finally { line.ReleaseTranslating(); }
    }

    private void BtnJobFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryJobRow row) OpenFolder(row.Id);
    }

    private void BtnFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { } info) OpenFolder(info.Id);
    }

    /// <summary>입력: 작품 번호 / 기능: 탐색기로 그 작품의 폴더를 엶 (번역 결과가 있으면 결과 폴더)</summary>
    private void OpenFolder(int id)
    {
        if (_store?.Of(id) is { Complete: true } held && BookTools.OpenFolder(_settings, held.Path, held.PageNames[0]) is { } problem) Notice(problem);
    }

    /// <summary>받는 폴더를 훑어 받은 작품을 알고, 그 폴더의 줄을 만듦 (앞서 못 끝낸 작품은 멈춘 채로 보임)</summary>
    private async Task LoadLineAsync()
    {
        string root = GalleryFolders.InUse(_settings);
        TxtRoot.Text = Loc.F($"받는 폴더: {root}");
        // 훑는 동안은 받을 수 없음 (앞 폴더의 줄에 들어가지 않게)
        _before = (Received, Translated);
        (_store, _line) = (null, null);
        _jobs.Clear();
        ShowDetailState();
        ShowLine();
        try
        {
            var store = await Task.Run(() => GalleryStore.Load(root, GalleryFolders.ToTranslate, _closed.Token), _closed.Token);
            var queue = QueueFactory?.Invoke(_settings) ?? new BookQueue(_settings);
            BookTools.KeepColorTags(queue, _settings, Dispatcher);
            var line = new GalleryLine(_site, _settings, root, store) { Queue = queue, TitleAuto = TitleAutoAsync };
            line.Changed += job => Dispatcher.BeginInvoke(() => { if (_line == line) ShowJob(job.Id); });
            (_store, _line) = (store, line);
        }
        catch (OperationCanceledException) { return; }   // 창을 닫음
        foreach (var job in _line.Jobs) ShowJob(job.Id);
        foreach (var card in _cards) card.Show(_line.JobOf(card.Info.Id), _store.Of(card.Info.Id));
        ShowDetailState();
        ShowPicks();
        ShowLine();
    }

    private bool _keptAwake;   // 줄이 도는 동안 PC를 깨워 두는 중

    /// <summary>받기·번역이 도는 동안 PC를 깨워 둠 — 줄이 다 쉬면 놓고, 앱이 뒤에 있으면 끝났다고 깜빡임</summary>
    private async void KeepAwakeWhileBusy(GalleryLine line)
    {
        if (_keptAwake) return;
        _keptAwake = true;
        using (LongWork.Start())
        {
            try { do await line.WhenIdle(); while (line.Busy); }
            catch (Exception) { }   // 일꾼이 뜻밖의 오류로 죽어도 놓음
        }
        _keptAwake = false;
    }

    /// <summary>입력: 작품 번호 / 기능: 그 작품의 줄·카드·상세를 지금 상태로 맞춤</summary>
    private void ShowJob(int id)
    {
        if (_line is not { } line || _store is not { } store) return;
        var job = line.JobOf(id);
        if (job is { Active: true } && line.Busy) KeepAwakeWhileBusy(line);
        if (job != null && _jobs.All(r => r.Id != id))
        {
            _jobs.Add(new GalleryJobRow(id));
            ScrJobs.ScrollToBottom();
        }
        // 번역이 돌기 시작하거나 끝나면 다른 줄의 [결과 보기]도 바뀜 — 그때만 전부 맞춤 (수백 권이 든 줄에서 화면이 굳지 않게)
        bool translating = line.Translating, all = translating != _translatingShown;
        _translatingShown = translating;
        foreach (var row in _jobs.Where(r => all || r.Id == id))
            if (line.JobOf(row.Id) is { } its) row.Show(its, store.Of(row.Id), translating);
        _cards.FirstOrDefault(c => c.Info.Id == id)?.Show(job, store.Of(id));
        ShowDetailState();
        ShowPicks();
        ShowLine();
    }

    /// <summary>아래 줄의 머리: 남은 작품 수와 단추</summary>
    private void ShowLine()
    {
        var jobs = _line?.Jobs ?? [];
        int active = jobs.Count(j => j.Active);
        TxtLine.Text = jobs.Count == 0 ? Loc.T("받기·번역 줄이 비었다냥") : active == 0 ? Loc.F($"받기·번역 줄 · {jobs.Count}권") : Loc.F($"받기·번역 줄 · {jobs.Count}권 가운데 {active}권 남음");
        BtnStopAll.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnContinueAll.Visibility = jobs.Any(j => j.State is GalleryJobState.Stopped or GalleryJobState.Failed) ? Visibility.Visible : Visibility.Collapsed;
        BtnRoot.IsEnabled = _line is { Busy: false };
        ScrJobs.Visibility = jobs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>번역을 시작할 때 제목 자동 번역을 할지 봄 (로그인을 못 봤으면 알림 — 제목이 원문으로 남는 까닭)</summary>
    private async Task<bool> TitleAutoAsync(CancellationToken ct)
    {
        bool? login = await BookTools.TitleAutoAsync(_settings, QueueLoginCheck, () => { }, ct);
        if (login == null)
            _ = Dispatcher.BeginInvoke(() => Notice(Loc.T("ChatGPT 로그인을 확인하지 못해 제목 자동 번역 없이 돈다냥 — 남은 제목은 메인 창의 🔊 창에서 보낼 수 있다냥")));
        return login == true;
    }

    /// <summary>번역에 꼭 있어야 하는 모델을 챙김 — 모자라면 물어보고 받음</summary>
    /// <returns>다 있으면 true</returns>
    private async Task<bool> EnsureModelsAsync(IReadOnlyList<BookLanguage> languages)
    {
        // 시험용 번역 줄은 모델을 안 씀
        if (QueueFactory != null) return true;
        if (_gettingModels) return false;
        var missing = BookQueue.MissingModels(_settings, languages);
        if (missing.Count == 0) return true;
        if (!BookTools.AskModels(this, missing))
        {
            Notice(Loc.T("번역에 쓰는 모델이 없어 번역을 시작하지 않았다냥"));
            return false;
        }
        _gettingModels = true;
        ShowDetailState();
        ShowPicks();
        try
        {
            await BookTools.GetModelsAsync(_settings, missing, Notice, _closed.Token);
            Notice(null);
            return BookQueue.MissingModels(_settings, languages).Count == 0;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            Notice(Loc.F($"모델을 받지 못했다냥 — {ex.Message}"));
            return false;
        }
        finally
        {
            _gettingModels = false;
            ShowDetailState();
            ShowPicks();
        }
    }

    // ── 받는 폴더 ──

    /// <summary>[바꾸기…]</summary>
    private async void BtnRoot_Click(object sender, RoutedEventArgs e)
    {
        if (PickRoot(_settings) is { } picked) await UseRootAsync(picked);
    }

    /// <summary>입력: 설정 / 반환: 사용자가 고른, 받는 폴더를 둘 곳 (그만뒀으면 null) — 설정 창도 씀</summary>
    internal static string? PickRoot(AppSettings settings)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = Loc.T("받는 폴더를 둘 곳 (그 안에 nekono_hitomi 폴더를 만든다냥)"), UseDescriptionForTitle = true };
        var now = Path.GetDirectoryName(GalleryFolders.InUse(settings));
        if (Directory.Exists(now)) dlg.SelectedPath = now;
        return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
    }

    /// <summary>입력: 고른 폴더 / 기능: 그 안의 받는 폴더를 쓰게 하고 줄을 다시 만듦 (줄이 도는 동안은 안 바꿈)</summary>
    internal async Task UseRootAsync(string picked)
    {
        if (_line is not { Busy: false }) return;
        _settings.GalleryRoot = GalleryFolders.RootIn(picked);
        SaveSettings();
        await LoadLineAsync();
    }

    /// <summary>설정을 저장함 (못 쓰면 이번 실행 동안만 바뀜)</summary>
    private void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>알림 띠 (null이면 숨김)</summary>
    private void Notice(string? text)
    {
        TxtNotice.Text = text ?? "";
        BoxNotice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>닫기: 받기·번역이 도는 중이면 묻고, 멈춘 뒤에 닫음</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_stopped && _line is { Busy: true } line)
        {
            // 이미 닫기로 했으면 멈추기를 기다림
            if (_closeWhenIdle) { e.Cancel = true; return; }
            var answer = MessageBox.Show(this, Loc.T("받기·번역이 도는 중이다냥. 멈추고 닫을까냥?\n· 받은 쪽과 번역이 끝난 쪽은 그대로 남고, 다음에 이어 할 수 있다냥"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
            // 묻는 사이 다 끝났으면 이 닫기를 그대로 통과시킴
            if (line.Busy)
            {
                e.Cancel = true;
                _closeWhenIdle = true;
                line.Shut();   // 기다리는 사이 눌린 것이 들어가 닫기가 늦어지지 않게
                ShowDetailState();
                _ = CloseWhenIdleAsync(line);
                return;
            }
        }
        base.OnClosing(e);
    }

    /// <summary>줄이 다 멈추면 창을 닫음</summary>
    private async Task CloseWhenIdleAsync(GalleryLine line)
    {
        try { await line.WhenIdle(); }
        catch (Exception) { }   // 일꾼이 뜻밖의 오류로 죽었어도 창은 닫힘
        _stopped = true;
        // 줄이 바로 멎으면 여기는 아직 앞의 닫기 안임 — 그 닫기가 끝난 뒤에 닫음 (닫는 중의 창을 또 닫으면 WPF가 던짐)
        await Dispatcher.InvokeAsync(() => { if (IsVisible) Close(); });
    }

    /// <summary>닫힌 뒤 도는 요청을 거두고 줄을 닫음</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed.Cancel();
        _line?.Shut();
        base.OnClosed(e);
    }
}
