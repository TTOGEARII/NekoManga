using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace NekoManga.App;

// 번역 탭의 번역 방식(로컬·무료·유료) 카드: 방식 고르기, 무료 서비스 줄(켬·키·모델 고르기·차례·확인 결과), 모델 목록 받기, 연결 확인, 키 받는 쪽 열기
public partial class SettingsWindow
{
    /// <summary>창에서 고치는 무료 서비스 목록 (적용할 때 설정에 복사)</summary>
    private FreeServiceList _free = [];
    /// <summary>무료 서비스 줄마다의 마지막 연결 확인 결과 (키·모델을 고치면 그 줄 것을 지움)</summary>
    private readonly Dictionary<string, TranslatorCheck.FreeLine> _freeResults = [];
    /// <summary>무료 서비스 줄의 오른쪽 알림 글 (확인 결과·키 없음)</summary>
    private readonly Dictionary<string, TextBlock> _freeNotes = [];
    /// <summary>서비스마다 받아 둔 모델 목록 (모델 콤보의 항목)</summary>
    private readonly Dictionary<string, IReadOnlyList<string>> _freeModels = [];
    /// <summary>무료 서비스 줄의 잠깐 알림 (모델을 바꿨다·목록을 못 받았다). 글과 툴팁</summary>
    private readonly Dictionary<string, (string Text, string? Tip)> _freeInfo = [];
    /// <summary>무료 서비스 줄의 모델 콤보</summary>
    private readonly Dictionary<string, System.Windows.Controls.ComboBox> _freeCombos = [];
    /// <summary>서비스마다 가장 나중에 보낸 목록 요청의 번호 (늦게 온 옛 답을 버림)</summary>
    private readonly Dictionary<string, int> _listTickets = [];
    /// <summary>키를 다 칠 때까지 기다렸다 목록을 받는 타이머</summary>
    private readonly Dictionary<string, System.Windows.Threading.DispatcherTimer> _keyTimers = [];
    /// <summary>코드가 모델 콤보의 글을 바꾸는 중 (사용자가 고친 것으로 안 봄)</summary>
    private bool _settingModel;
    /// <summary>서비스의 모델 목록을 받는 곳 (확인용으로 바꿔 끼울 수 있음)</summary>
    internal IModelList ModelListSource { get; set; } = new HttpModelList();
    /// <summary>이 PC의 전용 VRAM (MB). 아직 안 읽었으면 0</summary>
    private int _vramMb;
    private bool _translatorHooked;
    /// <summary>Ollama의 설치 모델을 읽는 곳 (확인용으로 바꿔 끼울 수 있음)</summary>
    internal IOllamaTags OllamaTagsSource { get; set; } = new OllamaTags();
    /// <summary>도는 중인 Ollama [연결 확인] (다시 누르면 이것을 그만둠). 안 돌면 null</summary>
    private CancellationTokenSource? _localCheck;
    /// <summary>뒤에서 도는 Ollama 찾기. 안 돌면 null</summary>
    private CancellationTokenSource? _ollamaFind;

    /// <summary>설정 → 번역 방식 카드에 채움</summary>
    private void LoadTranslator(AppSettings s)
    {
        (s.TranslateMode switch { "Local" => RbModeLocal, "Paid" => RbModePaid, _ => RbModeFree }).IsChecked = true;
        SelectComboByTag(CmbTranslator, s.PaidEngine);
        _free = s.FreeServices.Clone();
        _freeResults.Clear();
        ChkFreeFallbackLocal.IsChecked = s.FreeFallbackLocal;
        BuildFreeRows();
        SetOllamaModels([], TranslatorFactory.OllamaModelInUse(s));
        // 키가 든 줄은 창을 열 때 모델 목록을 받아 둠
        foreach (var f in _free.Where(f => !string.IsNullOrWhiteSpace(f.ApiKey))) _ = FetchModelsAsync(f);
        _ = ShowVramAdviceAsync();
        UpdateTranslatorPanels();
        if (_translatorHooked) return;
        _translatorHooked = true;
        // 주소 칸이 채워진 뒤(창이 뜬 뒤)에 이 PC의 Ollama를 찾음
        Loaded += (_, _) => _ = FindOllamaAsync();
        Closed += (_, _) => { _localCheck?.Cancel(); _ollamaFind?.Cancel(); };
        // 주소·키·모델을 고치면 그 카드의 지난 확인 결과를 지움
        TxtOllamaEndpoint.TextChanged += (_, _) => ClearCheck(TxtLocalCheck);
        CmbOllamaModel.SelectionChanged += (_, _) => ClearCheck(TxtLocalCheck);
        TxtDeepSeekKey.PasswordChanged += (_, _) => ClearCheck(TxtPaidCheck);
        TxtGrokKey.PasswordChanged += (_, _) => ClearCheck(TxtPaidCheck);
        CmbDeepSeekModel.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ClearCheck(TxtPaidCheck)));
        CmbGrokModel.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ClearCheck(TxtPaidCheck)));
    }

    /// <summary>Ollama 모델 콤보를 채우고 고름 (목록에서만 고름). 받은 목록이 없으면 지금 모델 하나만 둠</summary>
    /// <param name="models">설치된 모델 이름</param>
    /// <param name="chosen">고를 모델 (목록에 없어도 보이게 넣음)</param>
    private void SetOllamaModels(IReadOnlyList<string> models, string chosen)
    {
        UiText.SetKeep(CmbOllamaModel, true);   // 모델 이름은 번역하지 않음
        CmbOllamaModel.Items.Clear();
        foreach (var m in models) CmbOllamaModel.Items.Add(m);
        if (!models.Contains(chosen, StringComparer.OrdinalIgnoreCase)) CmbOllamaModel.Items.Insert(0, chosen);
        CmbOllamaModel.SelectedItem = CmbOllamaModel.Items.OfType<string>().First(m => m.Equals(chosen, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>고른 Ollama 모델</summary>
    private string OllamaModelChosen() => (CmbOllamaModel.SelectedItem as string ?? "").Trim();

    /// <summary>번역 방식 카드 → 설정</summary>
    private void SaveTranslator(AppSettings s)
    {
        s.OllamaModel = OllamaModelChosen();
        s.TranslateMode = TranslateModeChosen();
        s.PaidEngine = ComboTag(CmbTranslator, s.PaidEngine);
        s.FreeServices = _free.Clone();
        s.FreeFallbackLocal = ChkFreeFallbackLocal.IsChecked == true;
    }

    /// <summary>고른 번역 방식 (Local·Free·Paid)</summary>
    private string TranslateModeChosen() => RbModeLocal.IsChecked == true ? "Local" : RbModePaid.IsChecked == true ? "Paid" : "Free";

    /// <summary>번역 방식을 바꾸면 그 방식의 카드만 보임</summary>
    private void TranslateMode_Changed(object sender, RoutedEventArgs e) => UpdateTranslatorPanels();

    /// <summary>고른 방식의 설명 한 줄 (화면 언어가 바뀌어도 따라감)</summary>
    private void ShowModeNote(string mode) => UiText.Bind(TxtModeNote, TextBlock.TextProperty, () => mode switch
    {
        "Local" => Loc.T("내 그래픽카드로 번역한다냥 — 무료이고 대사가 밖으로 안 나간다냥"),
        "Paid" => Loc.T("고른 서비스 하나로 번역한다냥 (API 요금이 든다냥)"),
        _ => Loc.T("무료 서비스를 위에서부터 차례로 쓰고, 막히면 다음으로 넘어간다냥"),
    });

    /// <summary>전용 VRAM을 뒤에서 읽어 로컬 카드에 알맞은 모델 크기를 알림</summary>
    private async Task ShowVramAdviceAsync()
    {
        try { _vramMb = await Task.Run(SystemCheck.BestAdapterVramMb); }
        catch { _vramMb = 0; }   // 못 읽으면 안내 없이 둠
        var advice = TranslatorCheck.VramAdvice(_vramMb);
        // 화면 언어가 바뀌어도 따라가게 묶어 둠
        UiText.Bind(TxtVramAdvice, TextBlock.TextProperty, () => TranslatorCheck.VramAdvice(_vramMb));
        TxtVramAdvice.Visibility = advice.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>무료 서비스 줄을 목록 차례대로 다시 지음 (차례를 바꾸거나 화면 언어가 바뀌면 다시 부름)</summary>
    /// <param name="dropResults">true면 지난 확인 결과를 버림 (화면 언어가 바뀌면 글이 옛 언어라서)</param>
    private void BuildFreeRows(bool dropResults = false)
    {
        if (dropResults) { _freeResults.Clear(); _freeInfo.Clear(); }
        PanelFreeRows.Children.Clear();
        _freeNotes.Clear();
        _freeCombos.Clear();
        for (int i = 0; i < _free.Count; i++)
        {
            var f = _free[i];
            if (FreeLlmCatalog.Find(f.Id) is not { } entry) continue;
            int at = i;
            var name = Loc.T(entry.Name);
            var grid = new Grid { Margin = new Thickness(0, i == 0 ? 0 : 8, 12, 0) };
            foreach (var w in new[] { new GridLength(134), new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            for (int r = 0; r < 4; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 키 줄 · 모델 줄 · 안내 · 주의

            var on = new CheckBox { Content = name, IsChecked = f.Enabled, VerticalAlignment = VerticalAlignment.Center };
            UiText.SetKeep(on, true);   // 이름은 이미 이 언어의 글
            on.Checked += (_, _) => { f.Enabled = true; ShowFreeNote(f); };
            on.Unchecked += (_, _) => { f.Enabled = false; ShowFreeNote(f); };
            Place(grid, on, 0, 0);
            if (!entry.NeedsKey) Grid.SetColumnSpan(on, 2);

            // 키가 필요한 서비스만 키·모델 칸과 키 받기 단추
            if (entry.NeedsKey)
            {
                // 키는 가려서 보이고 칸 안의 눈 단추로 봄
                var key = new Wpf.Ui.Controls.PasswordBox { Password = f.ApiKey, PlaceholderText = Loc.T("API 키 붙여 넣기"), ToolTip = Loc.F($"{name} API 키"), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                key.PasswordChanged += (_, _) =>
                {
                    // 빈 칸에 처음 키가 들어오면 그 서비스를 켬
                    if (FreeLlmCatalog.KeyEdited(f, key.Password)) on.IsChecked = true;
                    _freeResults.Remove(f.Id);
                    _freeInfo.Remove(f.Id);
                    ShowFreeNote(f);
                    FetchModelsSoon(f);
                };
                Place(grid, key, 0, 1);
                // 모델은 받은 목록에서만 고름 (손으로 못 적음 — 사용자 결정)
                var model = new System.Windows.Controls.ComboBox { IsEditable = false, VerticalAlignment = VerticalAlignment.Center, ToolTip = Loc.T("그 서비스의 무료 모델에서 고른다냥. 목록은 키를 넣거나 ⟳를 누르면 받는다냥") };
                UiText.SetKeep(model, true);   // 모델 이름은 번역하지 않음
                FillModelCombo(model, f, _freeModels.GetValueOrDefault(f.Id, []));
                void ModelPicked()
                {
                    if (_settingModel) return;
                    // 기본 모델 그대로면 비워 저장 (기본값이 바뀌면 따라가게)
                    var text = (model.SelectedItem as string ?? "").Trim();
                    if (text.Length == 0) return;
                    f.Model = text == entry.DefaultModel ? "" : text;
                    _freeResults.Remove(f.Id);
                    _freeInfo.Remove(f.Id);
                    ShowFreeNote(f);
                }
                model.SelectionChanged += (_, _) => ModelPicked();
                _freeCombos[f.Id] = model;
                // 둘째 줄: 모델 콤보와 목록 다시 받기
                model.MinWidth = 300;
                var second = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                second.Children.Add(model);
                var reload = new Wpf.Ui.Controls.Button { Content = "⟳", ToolTip = Loc.T("모델 목록을 다시 받는다냥"), Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(4, 0, 0, 0) };
                reload.Click += (_, _) => _ = FetchModelsAsync(f, asked: true);
                second.Children.Add(reload);
                Place(grid, second, 1, 1);
                Grid.SetColumnSpan(second, 4);
                var page = new Wpf.Ui.Controls.Button { Content = Loc.T("키 받기 ↗"), Tag = f.Id, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0) };
                page.Click += BtnKeyPage_Click;
                Place(grid, page, 0, 2);
            }
            var up = new Wpf.Ui.Controls.Button { Content = "↑", ToolTip = Loc.T("먼저 쓰게 위로 올린다냥"), IsEnabled = i > 0, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(6, 0, 0, 0) };
            up.Click += (_, _) => MoveFree(at, -1);
            Place(grid, up, 0, 3);
            var down = new Wpf.Ui.Controls.Button { Content = "↓", ToolTip = Loc.T("나중에 쓰게 아래로 내린다냥"), IsEnabled = i < _free.Count - 1, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(4, 0, 0, 0) };
            down.Click += (_, _) => MoveFree(at, +1);
            Place(grid, down, 0, 4);

            // 안내 줄: 왼쪽에 안내, 오른쪽에 확인 결과나 '키 없음' 알림
            var line = new DockPanel { Margin = new Thickness(26, 2, 0, 0) };
            var note = new TextBlock { Style = (Style)FindResource("HintText"), Margin = new Thickness(12, 0, 0, 0), TextWrapping = TextWrapping.NoWrap };
            DockPanel.SetDock(note, Dock.Right);
            line.Children.Add(note);
            line.Children.Add(new TextBlock { Text = Loc.T(entry.Hint), Style = (Style)FindResource("HintText") });
            Place(grid, line, 2, 0);
            Grid.SetColumnSpan(line, 5);
            // 서비스의 주의 한 줄 (Gemini의 무료 등급 키)
            if (entry.Warning.Length > 0)
            {
                var warn = new TextBlock { Text = Loc.T(entry.Warning), Style = (Style)FindResource("HintText"), Margin = new Thickness(26, 1, 0, 0) };
                Place(grid, warn, 3, 0);
                Grid.SetColumnSpan(warn, 5);
            }
            _freeNotes[f.Id] = note;
            ShowFreeNote(f);
            PanelFreeRows.Children.Add(grid);
        }
    }

    /// <summary>키를 다 칠 때까지 잠깐 기다렸다가 그 서비스의 모델 목록을 받음</summary>
    private void FetchModelsSoon(FreeLlmService f)
    {
        if (!_keyTimers.TryGetValue(f.Id, out var timer))
        {
            timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                // 그사이 차례가 바뀌었어도 같은 서비스의 지금 줄로
                if (_free.FirstOrDefault(x => x.Id == f.Id) is { } now && !string.IsNullOrWhiteSpace(now.ApiKey)) _ = FetchModelsAsync(now);
            };
            _keyTimers[f.Id] = timer;
        }
        timer.Stop();
        if (!string.IsNullOrWhiteSpace(f.ApiKey)) timer.Start();
    }

    /// <summary>서비스의 모델 목록을 받아 그 줄의 콤보에 채움. 못 받으면 줄에 까닭을 보이고 적어 둔 모델은 그대로 둠</summary>
    /// <param name="asked">true면 ⟳를 누른 것 (키가 없어 못 받는 것도 알림)</param>
    private async Task FetchModelsAsync(FreeLlmService f, bool asked = false)
    {
        if (FreeLlmCatalog.Find(f.Id) is not { IsLlm: true } entry) return;
        // 키가 있어야 목록을 주는 서비스는 키가 들어온 뒤에
        if (entry.ListNeedsKey && string.IsNullOrWhiteSpace(f.ApiKey))
        {
            if (asked) ShowFreeInfo(f, "✖ " + Loc.T("키 없음"), Loc.T("이 서비스는 키를 넣어야 모델 목록을 준다냥"));
            return;
        }
        int ticket = _listTickets[f.Id] = _listTickets.GetValueOrDefault(f.Id) + 1;
        try
        {
            var probe = f with { };
            var source = ModelListSource;
            var list = await Task.Run(() => source.ListAsync(probe, CancellationToken.None));
            if (_listTickets.GetValueOrDefault(f.Id) != ticket) return;   // 더 나중의 요청이 있음
            ApplyModelList(f.Id, list);
        }
        catch (Exception ex)
        {
            if (_listTickets.GetValueOrDefault(f.Id) != ticket) return;
            if (_free.FirstOrDefault(x => x.Id == f.Id) is { } now) ShowFreeInfo(now, "✖ " + TranslatorCheck.ShortReason(ex), ex.Message);
        }
    }

    /// <summary>받은 모델 목록을 그 서비스의 줄에 넣음. 적어 둔 모델이 목록에 없으면 있는 것으로 바꾸고 알림</summary>
    internal void ApplyModelList(string id, IReadOnlyList<string> list)
    {
        if (_free.FirstOrDefault(x => x.Id == id) is not { } f || FreeLlmCatalog.Find(id) is not { } entry) return;
        if (list.Count == 0) { ShowFreeInfo(f, "✖ " + Loc.T("쓸 모델을 못 찾았다냥"), null); return; }
        _freeModels[id] = list;
        var (model, changed) = FreeModels.Pick(entry, f.Model, list);
        f.Model = model == entry.DefaultModel ? "" : model;
        if (_freeCombos.TryGetValue(id, out var combo))
        {
            FillModelCombo(combo, f, list);
        }
        if (changed)
        {
            _freeResults.Remove(id);
            ShowFreeInfo(f, Loc.T("모델을 목록에 있는 것으로 바꿨다냥"), null);
        }
        else { _freeInfo.Remove(id); ShowFreeNote(f); }
    }

    /// <summary>모델 콤보를 채우고 줄의 모델을 고름. 받은 목록이 없으면 지금 모델 하나만 둠</summary>
    private void FillModelCombo(System.Windows.Controls.ComboBox combo, FreeLlmService f, IReadOnlyList<string> list)
    {
        var now = FreeLlmCatalog.ModelInUse(f);
        _settingModel = true;
        try
        {
            combo.Items.Clear();
            foreach (var m in list) combo.Items.Add(m);
            // 목록에 없는 지금 모델도 보이게 (무료가 아니면 줄에 ✖가 뜸)
            if (!list.Contains(now, StringComparer.OrdinalIgnoreCase)) combo.Items.Insert(0, now);
            var item = combo.Items.OfType<string>().First(m => m.Equals(now, StringComparison.OrdinalIgnoreCase));
            combo.SelectedItem = item;
        }
        finally { _settingModel = false; }
    }

    /// <summary>무료 서비스 줄에 잠깐 알림을 보임</summary>
    private void ShowFreeInfo(FreeLlmService f, string text, string? tip)
    {
        _freeInfo[f.Id] = (text, tip);
        ShowFreeNote(f);
    }

    /// <summary>무료 서비스 줄의 오른쪽 알림을 맞춤: 확인 결과 → 모델 목록 알림 → 켰는데 키가 없을 때의 알림</summary>
    private void ShowFreeNote(FreeLlmService f)
    {
        if (!_freeNotes.TryGetValue(f.Id, out var note)) return;
        // 무료가 아닌 모델이 적힌 줄은 그 서비스로 안 보냄
        if (FreeLlmCatalog.NotFreeNote(f) is { } notFree)
        {
            note.Text = "✖ " + notFree;
            note.ToolTip = null;
            note.FontWeight = FontWeights.SemiBold;
            return;
        }
        if (_freeResults.TryGetValue(f.Id, out var r))
        {
            note.Text = TranslatorCheck.RowText(r);
            note.ToolTip = r.Message;
            note.FontWeight = FontWeights.SemiBold;
            return;
        }
        if (_freeInfo.TryGetValue(f.Id, out var info))
        {
            note.Text = info.Text;
            note.ToolTip = info.Tip;
            note.FontWeight = FontWeights.Normal;
            return;
        }
        note.Text = FreeLlmCatalog.SkippedForKey(f) ? Loc.T("키가 없어 건너뛴다냥") : "";
        note.ToolTip = null;
        note.FontWeight = FontWeights.Normal;
    }

    /// <summary>요소를 격자의 칸에 놓음</summary>
    private static void Place(Grid grid, UIElement child, int row, int column)
    {
        Grid.SetRow(child, row); Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    /// <summary>무료 서비스 한 줄의 차례를 옮김</summary>
    /// <param name="at">옮길 줄</param>
    /// <param name="step">-1이면 위로, +1이면 아래로</param>
    private void MoveFree(int at, int step)
    {
        int to = at + step;
        if (at < 0 || at >= _free.Count || to < 0 || to >= _free.Count) return;
        (_free[at], _free[to]) = (_free[to], _free[at]);
        BuildFreeRows();
    }

    /// <summary>키 받는 쪽(또는 Ollama 받는 곳)을 기본 브라우저로 엶. 목록에 적힌 https 주소만</summary>
    private void BtnKeyPage_Click(object sender, RoutedEventArgs e)
    {
        var url = FreeLlmCatalog.KeyUrl((sender as FrameworkElement)?.Tag as string ?? "");
        if (!FreeLlmCatalog.CanOpen(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }   // 브라우저가 없으면 그냥 둠
    }

    /// <summary>카드의 지난 확인 결과를 지움</summary>
    private static void ClearCheck(TextBlock result)
    {
        result.Text = "";
        result.ToolTip = null;
        result.Visibility = Visibility.Collapsed;
    }

    /// <summary>카드의 확인 결과를 보임 (✔·✖ + 글)</summary>
    private static void ShowCheck(TextBlock result, bool ok, string text, string? tip = null)
    {
        result.Text = (ok ? "✔ " : "✖ ") + text;
        result.ToolTip = tip;
        result.Visibility = Visibility.Visible;
    }

    /// <summary>확인하는 동안 단추를 끄고 '확인 중' 글로 바꿨다가 되돌림</summary>
    private static async Task CheckingAsync(System.Windows.Controls.Button button, Func<Task> work)
    {
        button.IsEnabled = false;
        UiText.Bind(button, ContentControl.ContentProperty, () => Loc.T("확인 중이다냥…"));
        try { await work(); }
        finally
        {
            UiText.Bind(button, ContentControl.ContentProperty, () => Loc.T("연결 확인"));
            button.IsEnabled = true;
        }
    }

    /// <summary>카드의 확인 줄에 표시 없는 알림을 보임 (기다리는 중·찾은 것)</summary>
    private static void ShowNote(TextBlock result, string text)
    {
        result.Text = text;
        result.ToolTip = null;
        result.Visibility = Visibility.Visible;
    }

    /// <summary>Ollama에 닿는지 보고 설치된 모델을 콤보에 채움. 도는 중에 다시 누르면 그만둠</summary>
    /// <remarks>처음 묻는 모델은 Ollama가 올리느라 1분 넘게 걸림 → 그동안 무엇을 기다리는지와 지난 초를 보이고 단추는 취소로 둠</remarks>
    private async void BtnLocalCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_localCheck is { } running) { running.Cancel(); return; }
        _ollamaFind?.Cancel();   // 찾는 중이던 것은 이 확인이 갈음함
        using var cts = _localCheck = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        bool asking = false;
        void Waiting()
        {
            int sec = (int)clock.Elapsed.TotalSeconds;
            ShowNote(TxtLocalCheck, asking ? Loc.F($"모델을 올리고 답을 기다리는 중이다냥 — 처음엔 1~2분 걸릴 수 있다냥 ({sec}초)") : Loc.T("Ollama 서버를 찾는 중이다냥…"));
        }
        var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => Waiting();
        UiText.Bind(BtnLocalCheck, ContentControl.ContentProperty, () => Loc.T("확인 취소"));
        Waiting();
        tick.Start();
        try
        {
            var chosen = OllamaModelChosen();
            var probe = new AppSettings { OllamaEndpoint = TxtOllamaEndpoint.Text, OllamaModel = chosen };
            var tags = OllamaTagsSource;
            var token = cts.Token;
            var r = await Task.Run(() => TranslatorCheck.LocalAsync(probe, tags, token, asking: () => Dispatcher.BeginInvoke(() => { asking = true; if (tick.IsEnabled) Waiting(); })));
            tick.Stop();
            // 고른 모델은 그대로 두고 목록만 설치된 것으로 바꿈
            if (r.Models.Count > 0) SetOllamaModels(r.Models, chosen);
            ShowCheck(TxtLocalCheck, r.Ok, r.Message);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { tick.Stop(); ClearCheck(TxtLocalCheck); }   // 그만둠
        catch (Exception ex) { tick.Stop(); ShowCheck(TxtLocalCheck, false, ex.Message); }
        finally
        {
            tick.Stop();
            _localCheck = null;
            UiText.Bind(BtnLocalCheck, ContentControl.ContentProperty, () => Loc.T("연결 확인"));
        }
    }

    /// <summary>이 PC의 Ollama를 뒤에서 찾아 주소 칸을 맞추고 설치된 모델을 콤보에 채움 (창을 열 때 한 번)</summary>
    /// <remarks>적어 둔 주소가 답하면 주소는 안 건드림. 찾는 사이 주소를 고쳤거나 [연결 확인]을 눌렀으면 아무것도 안 바꿈</remarks>
    private async Task FindOllamaAsync()
    {
        _ollamaFind?.Cancel();
        var cts = _ollamaFind = new CancellationTokenSource();
        string typed = TxtOllamaEndpoint.Text;
        try
        {
            var tags = OllamaTagsSource;
            var token = cts.Token;
            var found = await Task.Run(() => OllamaLocator.FindAsync(typed, tags, OllamaLocator.EnvHost(), token));
            if (token.IsCancellationRequested || _localCheck != null || TxtOllamaEndpoint.Text != typed) return;
            if (found == null)
            {
                // 깔려 있는데 꺼져 있으면 켜 달라고만 알림
                if (await Task.Run(OllamaLocator.IsInstalled) && !token.IsCancellationRequested && _localCheck == null)
                    ShowNote(TxtLocalCheck, Loc.T("Ollama가 깔려 있지만 꺼져 있다냥 — 실행한 뒤 [연결 확인]을 눌러 줘냥"));
                return;
            }
            if (found.Moved) TxtOllamaEndpoint.Text = found.Endpoint;
            if (found.Models.Count > 0) SetOllamaModels(found.Models, OllamaModelChosen());
            int count = found.Models.Count;
            ShowNote(TxtLocalCheck, found.Moved ? Loc.F($"Ollama를 찾아 주소를 맞췄다냥 (설치된 모델 {count}개)") : Loc.F($"Ollama를 찾았다냥 (설치된 모델 {count}개)"));
        }
        catch (OperationCanceledException) { }   // 창을 닫았거나 [연결 확인]이 갈음함
        catch (Exception) { }   // 찾기는 덤이라 못 찾아도 조용히 둠
        finally { if (_ollamaFind == cts) _ollamaFind = null; cts.Dispose(); }
    }

    /// <summary>켜 둔 무료 서비스마다 되는지 물어 그 줄에 결과를 보임</summary>
    private async void BtnFreeCheck_Click(object sender, RoutedEventArgs e)
    {
        ClearCheck(TxtFreeCheck);
        await CheckingAsync(BtnFreeCheck, async () =>
        {
            try
            {
                var probe = new AppSettings { FreeServices = _free.Clone() };
                // 받아 둔 모델 목록이 있으면 고른 모델이 그 안에 있는지도 봄
                var known = new Dictionary<string, IReadOnlyList<string>>(_freeModels);
                var lines = await Task.Run(() => TranslatorCheck.FreeAsync(probe, CancellationToken.None, known: known));
                ShowFreeResults(lines);
            }
            catch (Exception ex) { ShowCheck(TxtFreeCheck, false, ex.Message); }
        });
    }

    /// <summary>켜 둔 무료 서비스를 빠른 차례로 놓음. 아직 안 잰 줄은 먼저 연결 확인으로 잼</summary>
    private async void BtnFreeSort_Click(object sender, RoutedEventArgs e)
    {
        ClearCheck(TxtFreeCheck);
        BtnFreeSort.IsEnabled = false;
        BtnFreeCheck.IsEnabled = false;
        UiText.Bind(BtnFreeSort, ContentControl.ContentProperty, () => Loc.T("재는 중이다냥…"));
        try
        {
            var untimed = FreeLlmCatalog.Untimed(_free, FreeChecks()).Select(f => f.Id).ToHashSet();
            if (untimed.Count > 0)
            {
                // 안 잰 줄만 켠 사본으로 물어봄 (이미 잰 줄에는 다시 안 보냄)
                var only = _free.Clone();
                foreach (var f in only) f.Enabled = untimed.Contains(f.Id);
                var probe = new AppSettings { FreeServices = only };
                var known = new Dictionary<string, IReadOnlyList<string>>(_freeModels);
                var lines = await Task.Run(() => TranslatorCheck.FreeAsync(probe, CancellationToken.None, known: known));
                foreach (var l in lines) { _freeResults[l.Id] = l; _freeInfo.Remove(l.Id); }
            }
            SortFreeBySpeed();
        }
        catch (Exception ex) { ShowCheck(TxtFreeCheck, false, ex.Message); }
        finally
        {
            UiText.Bind(BtnFreeSort, ContentControl.ContentProperty, () => Loc.T("빠른 순서로 정렬"));
            BtnFreeSort.IsEnabled = true;
            BtnFreeCheck.IsEnabled = true;
        }
    }

    /// <summary>줄마다의 확인 결과를 차례 규칙이 읽는 꼴로</summary>
    private Dictionary<string, (bool Ok, double Seconds)> FreeChecks() => _freeResults.ToDictionary(r => r.Key, r => (r.Value.Ok, r.Value.Seconds));

    /// <summary>지금의 확인 결과로 줄을 빠른 차례로 놓고 알림</summary>
    internal void SortFreeBySpeed()
    {
        var sorted = FreeLlmCatalog.SortBySpeed(_free, FreeChecks());
        _free = new FreeServiceList(sorted);
        BuildFreeRows();
        ShowCheck(TxtFreeCheck, true, Loc.T("빠른 순서로 놓았다냥"));
    }

    /// <summary>무료 서비스의 확인 결과를 줄마다 보임 (켜 둔 것이 없으면 그 말을 아래에)</summary>
    internal void ShowFreeResults(IReadOnlyList<TranslatorCheck.FreeLine> lines)
    {
        _freeResults.Clear();
        _freeInfo.Clear();
        foreach (var l in lines) _freeResults[l.Id] = l;
        foreach (var f in _free) ShowFreeNote(f);
        if (lines.Count == 0) ShowCheck(TxtFreeCheck, false, Loc.T("켜 둔 서비스가 없다냥"));
    }

    /// <summary>유료 카드에서 고른 LLM(DeepSeek·Grok)이 되는지 물어 단추 옆에 보임</summary>
    private async void BtnPaidCheck_Click(object sender, RoutedEventArgs e)
    {
        ClearCheck(TxtPaidCheck);
        await CheckingAsync(BtnPaidCheck, async () =>
        {
            try
            {
                var probe = new AppSettings
                {
                    PaidEngine = ComboTag(CmbTranslator, "DeepSeek"),
                    DeepSeekApiKey = TxtDeepSeekKey.Password, DeepSeekModel = (CmbDeepSeekModel.Text ?? "").Trim(),
                    GrokApiKey = TxtGrokKey.Password, GrokModel = (CmbGrokModel.Text ?? "").Trim(),
                };
                if (await Task.Run(() => TranslatorCheck.PaidAsync(probe, CancellationToken.None)) is { } line)
                    ShowCheck(TxtPaidCheck, line.Ok, line.Short, line.Message);
            }
            catch (Exception ex) { ShowCheck(TxtPaidCheck, false, ex.Message); }
        });
    }
}
