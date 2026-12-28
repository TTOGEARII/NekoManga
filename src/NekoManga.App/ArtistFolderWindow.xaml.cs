using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using NekoManga.Core;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using NekoManga.Core.Pipeline;
using NekoManga.Core.Runtime;
using OpenCvSharp;
using DragEventArgs = System.Windows.DragEventArgs;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using MessageBox = System.Windows.MessageBox;
using Path = System.IO.Path;

namespace NekoManga.App;

/// <summary>작가 폴더 창 — 작가 폴더를 고르면 작품마다 언어를 읽어 묶음으로 보이고, 고른 작품을 번역·미번역\언어 폴더로 옮긴 뒤 미번역본을 하나씩 번역함</summary>
/// <remarks>세 걸음(폴더 고르기 → 목록 확인 → 번역). 찾기는 아무것도 안 옮기고, 옮기기는 지우지 않고 덮지 않음 (Core의 ArtistSorter).
/// 번역 줄은 작품 하나를 작업 하나로 차례로 돎 (Core의 BookQueue — 사용자 설정의 사본으로, 물음 창 없이).
/// 메인 창의 목록·[시작]과는 따로 돎 — 메인 창은 이 창을 띄우기만 함</remarks>
public partial class ArtistFolderWindow
{
    /// <summary>시험용: 정리기를 만드는 자리 (하네스가 가짜 읽기를 꽂음 — 있으면 모델 확인도 건너뜀)</summary>
    private static Func<AppSettings, ArtistSorter>? SorterFactory { get; set; }

    /// <summary>시험용: 번역 줄을 만드는 자리 (하네스가 작품을 도는 대역을 꽂음 — 있으면 번역 모델 확인도 건너뜀)</summary>
    private static Func<AppSettings, BookQueue>? QueueFactory { get; set; }

    /// <summary>시험용: ChatGPT 로그인 확인 (하네스가 대역을 꽂음 — 있으면 Codex 파일도 안 봄)</summary>
    private static Func<CancellationToken, Task<bool>>? QueueLoginCheck { get; set; }

    /// <summary>ChatGPT 로그인 읽기를 기다리는 한도 (넘으면 제목 자동 번역 없이 시작)</summary>
    private static readonly TimeSpan LoginLimit = TimeSpan.FromSeconds(10);

    /// <summary>첫 쪽 그림을 한꺼번에 읽는 수</summary>
    private static readonly SemaphoreSlim ThumbGate = new(3);

    private readonly AppSettings _settings;
    private readonly ObservableCollection<ArtistGroupRow> _groups = [];
    private readonly ObservableCollection<ArtistRunRow> _runRows = [];                                    // 번역 줄의 작품들 (도는 차례)
    private readonly Dictionary<string, ArtistBookRow> _rows = new(StringComparer.OrdinalIgnoreCase);   // 작품 경로 → 줄
    private Dictionary<string, string> _failures = new(StringComparer.OrdinalIgnoreCase);                 // 방금 못 옮긴 작품 → 까닭
    private ArtistSorter? _sorter;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource _thumbCts = new();   // 줄의 첫 쪽 그림 읽기 (목록을 갈아 끼우면 멈춤)
    private SortPlan? _plan;
    private string? _folder;
    private bool _busy;          // 모델 준비·찾기·옮기기·번역 줄 가운데 하나가 도는 중
    private bool _moving;        // 옮기는 중 (창을 못 닫음)
    private bool _running;       // 번역 줄이 도는 중 (닫으려면 묻고 멈춤)
    private bool _stopping;      // 번역 줄을 멈추는 중
    private bool _closeWhenIdle; // 도는 일이 끝나면 닫음

    /// <summary>입력: 설정 (최근 폴더를 여기에 적고 저장함) / 기능: 첫 걸음을 보임</summary>
    public ArtistFolderWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        UiText.Apply(this);   // XAML 글을 화면 언어로 (뜨기 전에)
        // 화면보다 크면 줄임 (아래 줄의 [옮기기]가 화면 밖에 뜨지 않게)
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 16));
        ListGroups.ItemsSource = _groups;
        ListRun.ItemsSource = _runRows;
        FillRecent();
        ShowStep(1);
    }

    /// <summary>이 창이 옮긴 작품들 (메인 창이 닫힌 뒤에 봄)</summary>
    public List<MovedRecord> Moved { get; } = [];

    /// <summary>이 창의 번역 줄이 번역한 작품 수 (한 쪽이라도 번역까지 끝난 작품 — 메인 창이 닫힌 뒤에 봄)</summary>
    public int Translated { get; private set; }

    // ── ① 폴더 고르기 ──

    /// <summary>[폴더 고르기…]</summary>
    private async void BtnPick_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = Loc.T("작가 폴더 (안에 작품 폴더들이 든 폴더)"), UseDescriptionForTitle = true };
        if (Directory.Exists(_folder)) dlg.SelectedPath = _folder;
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        await PickFolder(dlg.SelectedPath);
    }

    /// <summary>최근 폴더의 [다시 살펴보기]</summary>
    private async void BtnRecent_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string folder) await PickFolder(folder);
    }

    /// <summary>폴더를 끌어다 놓을 수 있음을 알림</summary>
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>끌어다 놓은 폴더를 고름</summary>
    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) await DropPaths(paths);
    }

    /// <summary>끌어다 놓은 것을 받음 — 폴더 하나만 (여럿이면 어느 것을 볼지 몰라 안 받음)</summary>
    internal async Task DropPaths(string[] paths)
    {
        if (_busy) return;
        if (paths.Length > 1)
        {
            ShowStep(1);
            PickNote(Loc.T("작가 폴더는 한 번에 하나만 받는다냥 — 폴더 하나만 끌어다 놓아 줘냥"));
            return;
        }
        await PickFolder(paths[0]);
    }

    /// <summary>작가 폴더를 고름: 쓸 수 있는지 보고, 읽기 모델을 챙기고, 찾기를 시작함</summary>
    /// <param name="folder">고른 폴더</param>
    internal async Task PickFolder(string folder)
    {
        if (_busy) return;
        PickNote(null);
        // 폴더가 아니면 (파일을 끌어다 놓음·없어진 최근 폴더) 안 받음
        if (!Directory.Exists(folder))
        {
            ShowStep(1);
            PickNote(File.Exists(folder) ? Loc.T("폴더가 아니다냥 — 작품 폴더들이 든 작가 폴더를 골라 줘냥") : Loc.F($"폴더가 없다냥 — {folder}"));
            return;
        }
        // 번역 언어가 한국어가 아니면 못 씀
        if (ArtistSorter.Refusal(_settings) is { } refusal) { ShowStep(1); PickNote(refusal); return; }
        // 작가 폴더 안의 자리 폴더를 고른 것이면 안 받음 (모델을 챙기기 전에)
        if (ArtistSorter.WrongLevel(folder) is { } wrong) { ShowStep(1); PickNote(wrong); return; }
        // 모델을 챙기는 사이 창을 닫았으면 찾기를 시작하지 않음
        if (!await EnsureModelsAsync() || _closeWhenIdle) return;
        await FindAsync(folder);
    }

    /// <summary>언어 읽기 모델을 챙김 — NekoOrganize가 받아 둔 것을 가져오고, 모자라면 물어보고 받음</summary>
    /// <returns>다 있으면 true</returns>
    private async Task<bool> EnsureModelsAsync()
    {
        // 시험용 정리기는 모델을 안 씀
        if (SorterFactory != null || ReadingModels.Missing(_settings).Count == 0) return true;
        _busy = true;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            ShowStep(1);
            PickNote(Loc.T("언어를 읽는 모델을 준비하는 중이다냥…"));
            // 큰 파일의 해시를 재니 뒤에서
            await Task.Run(() => ReadingModels.CopyFromNekoOrganize(_settings));
            var missing = ReadingModels.Missing(_settings);
            if (missing.Count == 0) { PickNote(null); return true; }
            long mb = Math.Max(1, ReadingModels.Bytes(missing) / 1_000_000);
            if (MessageBox.Show(this, Loc.F($"언어를 읽는 모델 {missing.Count}개(약 {mb}MB)를 받아야 한다냥. 지금 받을까냥?"), Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                PickNote(Loc.T("모델이 없어 언어를 읽을 수 없다냥 — 받은 뒤에 다시 골라 줘냥"));
                return false;
            }
            var installer = new ComponentInstaller(_settings);
            foreach (var part in missing)
            {
                var name = Loc.T(part.DisplayName);
                var progress = new Progress<InstallProgress>(p => PickNote(Loc.F($"모델을 받는 중이다냥… {name} {p.Percent:0}%")));
                await installer.InstallAsync(part, progress, cts.Token);
            }
            PickNote(null);
            return ReadingModels.Missing(_settings).Count == 0;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            PickNote(Loc.T("모델 받기를 멈췄다냥"));
            return false;
        }
        catch (Exception ex)
        {
            PickNote(Loc.F($"모델을 받지 못했다냥 — {ex.Message}"));
            return false;
        }
        finally { Idle(); }
    }

    // ── ② 목록 확인 ──

    /// <summary>작가 폴더의 작품을 읽어 목록을 채움 (아무것도 옮기지 않음)</summary>
    private async Task FindAsync(string folder)
    {
        _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        _plan = null;
        _groups.Clear();
        _rows.Clear();
        ShowStep(2);
        TxtFolder.Text = _folder;
        TxtJob.Text = ArtistTexts.JobLine(_settings);
        Notice(null);
        UpdateCounts();
        _busy = true;
        var cts = _cts = new CancellationTokenSource();
        PnlFind.Visibility = Visibility.Visible;
        TxtFind.Text = Loc.T("작품을 훑는 중이다냥…");
        BarFind.Value = 0;
        UpdateFoot();
        _sorter?.Dispose();
        _sorter = SorterFactory?.Invoke(_settings) ?? new ArtistSorter(_settings);
        // 안 옮기는 작품(무검열·완료 자리, NekoManga 결과가 얽힌 작품)도 읽음 — 번역된 판·같은 작품을 가리고 번역 줄이 언어를 아는 데 듦.
        // 번역이 끝난 작품만 안 읽음 (언어를 몰라도 번역된 판으로 씀)
        _sorter.ReadFixedZones = true;
        _sorter.ReadHeld = true;
        _sorter.ReadTranslated = false;
        // 앞 목록의 첫 쪽 그림 읽기는 그만둠
        _thumbCts.Cancel();
        _thumbCts = new CancellationTokenSource();
        var progress = new Progress<SortProgress>(p =>
        {
            // 끝난 뒤에 늦게 온 보고는 버림
            if (_plan != null) return;
            TxtFind.Text = p.Message;
            BarFind.Value = p.Percent;
            if (p.Read is { } item) AddRow(item);
        });
        string? stopped = null;
        try
        {
            var plan = await _sorter.FindAsync(_folder, progress, cts.Token);
            _plan = plan;
            // 늦게 올 보고를 안 기다리고 계획의 줄로 채움 (번역된 판·같은 작품 꼬리표는 계획에만 실려 옴)
            foreach (var item in plan.Items)
            {
                AddRow(item);
                _rows[item.Book.Path].ShowEdition(item.Edition);
            }
            ShowPlanNotes(plan);
            _settings.PushArtistRecent(_folder);
            // 설정 파일을 못 써도(잠김) 찾은 목록은 그대로 보임 — 최근 폴더는 이번 실행 동안만 남음
            try { _settings.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            FillRecent();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { stopped = Loc.T("멈췄다냥 — 읽어 둔 작품은 다음에 바로 뜬다냥"); }
        catch (InvalidOperationException ex) { stopped = ex.Message; }
        catch (Exception ex) { stopped = Loc.F($"작품을 읽지 못했다냥 — {ex.Message}"); }
        finally
        {
            PnlFind.Visibility = Visibility.Collapsed;
            Idle();
        }
        // 못 끝냈으면 첫 걸음으로 돌아가 까닭을 보임
        if (stopped != null)
        {
            ShowStep(1);
            PickNote(stopped);
            return;
        }
        UpdateCounts();
        UpdateFoot();
    }

    /// <summary>읽은 작품을 제 묶음에 줄로 넣음 (이미 있으면 안 넣음)</summary>
    private void AddRow(SortItem item)
    {
        if (_rows.ContainsKey(item.Book.Path)) return;
        var row = new ArtistBookRow(item);
        // 방금 못 옮긴 작품이면 까닭을 꼬리표로
        if (_failures.TryGetValue(item.Book.Path, out var reason)) row.Fail(reason);
        row.PropertyChanged += Row_Changed;
        _rows[item.Book.Path] = row;
        var key = ArtistTexts.GroupOf(item);
        var group = _groups.FirstOrDefault(g => g.Key == key);
        if (group == null)
        {
            group = new ArtistGroupRow(key);
            // 묶음은 정해진 차례로 끼움
            int at = _groups.TakeWhile(g => Array.IndexOf(ArtistTexts.Order, g.Key) < Array.IndexOf(ArtistTexts.Order, key)).Count();
            _groups.Insert(at, group);
        }
        group.Rows.Add(row);
        group.Refresh();
        UpdateCounts();
        _ = LoadThumbAsync(row, _thumbCts.Token);
    }

    /// <summary>옮김·번역 체크가 바뀌면 묶음 머리와 아래 요약을 다시 지음</summary>
    private void Row_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ArtistBookRow.Move) or nameof(ArtistBookRow.Translate))) return;
        foreach (var group in _groups) group.Refresh();
        UpdateCounts();
        UpdateFoot();
    }

    /// <summary>찾기가 알린 것을 알림 띠에 보임 (모음 폴더로 보임·작품 폴더를 고름·훑다 만난 문제)</summary>
    private void ShowPlanNotes(SortPlan plan)
    {
        var lines = new List<string>();
        if (plan.LooksLikeCollection) lines.Add(Loc.T("작가 폴더가 아니라 작가 폴더 여럿이 든 폴더 같다냥 — 옮김·번역 체크를 전부 풀어 뒀다냥. 작가 폴더 하나를 골라 줘냥"));
        if (plan.ArtistHasPages) lines.Add(Loc.T("고른 폴더에 그림이 바로 들어 있다냥 — 작품 폴더를 고른 것 같아 옮김·번역 체크를 전부 풀어 뒀다냥. 작품 폴더들이 든 작가 폴더를 골라 줘냥"));
        // 한 단계 위나 아래를 고른 것으로 보이면 아무것도 옮기지도 번역하지도 않게 둠 (사용자가 다시 체크할 수는 있음)
        if (plan.LooksLikeCollection || plan.ArtistHasPages)
            foreach (var row in _rows.Values) row.Move = row.Translate = false;
        if (plan.Items.Count == 0 && !plan.ArtistHasPages) lines.Add(Loc.T("작품(그림이 든 폴더)을 찾지 못했다냥"));
        // 윗폴더 안에 든 작품은 윗폴더 이름째 옮겨짐 — 그 윗폴더가 다른 작가의 폴더일 수도 있어 알림 (판정으로는 못 가림)
        var nested = plan.Moves.Where(i => i.Book.Zone == ArtistZone.Loose && i.Book.Depth >= 2).ToList();
        if (nested.Count > 0 && !plan.LooksLikeCollection && !plan.ArtistHasPages)
            lines.Add(Loc.F($"윗폴더 안에 든 작품 {nested.Count}권은 윗폴더 이름째 옮겨진다냥 (예: {Path.GetRelativePath(plan.Artist, nested[0].Target!)}) — 윗폴더가 다른 작가의 폴더면 체크를 풀어 줘냥"));
        lines.AddRange(plan.Problems);
        Notice(lines.Count == 0 ? null : string.Join("\n", lines));
    }

    /// <summary>[멈추기] (찾는 중)</summary>
    private void BtnStopFind_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    /// <summary>[다른 폴더…] — 첫 걸음으로</summary>
    private void BtnOther_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        PickNote(null);
        ShowStep(1);
    }

    /// <summary>[옮기기]·[옮기기만]</summary>
    private async void BtnMove_Click(object sender, RoutedEventArgs e) => await MoveOnly();

    /// <summary>체크한 작품을 옮기고 목록을 다시 찾아 갈아 끼움</summary>
    internal async Task MoveOnly()
    {
        if (_busy || _plan == null || _sorter == null || _folder == null) return;
        var chosen = _rows.Values.Where(r => r.CanMove && r.Move).Select(r => r.Path).ToList();
        if (chosen.Count == 0) return;
        await MoveAsync(chosen);
    }

    /// <summary>고른 작품을 옮기고 목록을 다시 찾아 갈아 끼움</summary>
    /// <param name="chosen">옮길 작품의 경로</param>
    /// <returns>옮긴 결과 (옮기다 멈췄거나 그사이 창을 닫았으면 null)</returns>
    private async Task<SortOutcome?> MoveAsync(List<string> chosen)
    {
        _busy = _moving = true;
        UpdateFoot();
        TxtSummary.Text = Loc.F($"작품 {chosen.Count}권을 옮기는 중이다냥…");
        SortOutcome outcome;
        var (plan, sorter, folder) = (_plan!, _sorter!, _folder!);
        try { outcome = await Task.Run(() => sorter.Apply(plan, chosen, CancellationToken.None)); }
        catch (Exception ex)
        {
            Notice(Loc.F($"옮기다 멈췄다냥 — {ex.Message}"));
            _moving = false;
            Idle();
            UpdateFoot();
            return null;
        }
        // 옮긴 것은 창이 닫히는 중이어도 메인 창에 전함
        Moved.AddRange(outcome.Moved);
        _moving = false;
        Idle();
        if (_closeWhenIdle) return null;
        _failures = outcome.Failed.ToDictionary(f => f.Item.Book.Path, f => f.Reason, StringComparer.OrdinalIgnoreCase);
        // 옮긴 뒤의 폴더를 다시 찾음 (읽은 것은 캐시에 있어 바로)
        await FindAsync(folder);
        var lines = new List<string> { Loc.F($"작품 {outcome.Moved.Count}권을 옮겼다냥") };
        if (outcome.Failed.Count > 0) lines.Add(Loc.F($"못 옮긴 작품 {outcome.Failed.Count}권은 줄의 꼬리표에 까닭이 있다냥"));
        if (outcome.RecordProblem != null) lines.Add(outcome.RecordProblem);
        // 다시 찾으며 뜬 알림(모음 폴더 등) 앞에 옮긴 결과를 둠
        Notice(string.Join("\n", TxtNotice.Text.Length > 0 && BoxNotice.Visibility == Visibility.Visible ? [.. lines, TxtNotice.Text] : lines));
        _failures = new(StringComparer.OrdinalIgnoreCase);
        return outcome;
    }

    // ── ③ 번역 ──

    /// <summary>[옮기고 번역 시작 ▶]·[번역 시작 ▶]</summary>
    private async void BtnGo_Click(object sender, RoutedEventArgs e) => await GoAsync();

    /// <summary>[옮김]을 체크한 작품을 옮긴 뒤 [번역]을 체크한 작품을 하나씩 번역함</summary>
    internal async Task GoAsync()
    {
        if (_busy || _plan == null || _sorter == null || _folder == null) return;
        // 번역할 작품과 그 언어 (옮기기 전의 경로로)
        var picked = _rows.Values.Where(r => r.CanTranslate && r.Translate).ToDictionary(r => r.Path, r => r.Language!.Value, StringComparer.OrdinalIgnoreCase);
        if (picked.Count == 0) return;
        // 번역에 꼭 있어야 하는 모델은 옮기기 전에 챙김 (없으면 아무것도 안 옮기고 그만둠)
        if (!await EnsureTranslateModelsAsync([.. picked.Values.Distinct()]) || _closeWhenIdle) return;
        var moving = _rows.Values.Where(r => r.CanMove && r.Move).Select(r => r.Path).ToList();
        var at = picked.Keys.ToDictionary(p => p, p => p, StringComparer.OrdinalIgnoreCase);   // 옮기기 전의 경로 → 지금 경로
        var notes = new List<string>();
        if (moving.Count > 0)
        {
            var outcome = await MoveAsync(moving);
            // 옮기다 멈췄거나 다시 찾지 못했으면 번역을 시작하지 않음
            if (outcome == null || _closeWhenIdle || _plan == null) return;
            foreach (var moved in outcome.Moved)
                if (at.ContainsKey(moved.From)) at[moved.From] = moved.To;
            // 못 옮긴 작품은 제자리에서 번역함 (번역이 빠지지 않게) — 까닭은 셋째 걸음에서도 보이게 알림에 적음
            if (outcome.Failed.Count > 0)
            {
                notes.Add(Loc.F($"작품 {outcome.Failed.Count}권을 못 옮겼다냥 — 번역할 작품이면 제자리에서 번역한다냥"));
                notes.AddRange(outcome.Failed.Take(3).Select(f => $"· {f.Item.Book.Name} — {f.Reason}"));
            }
        }
        // 줄의 작품은 (옮긴 뒤) 다시 찾은 목록의 것으로
        var items = _plan.Items.ToDictionary(i => i.Book.Path, StringComparer.OrdinalIgnoreCase);
        var books = new List<QueueBook>();
        int lost = 0;
        foreach (var (was, now) in at)
        {
            if (items.TryGetValue(now, out var item)) books.Add(new QueueBook(item.Book, picked[was]));
            else lost++;
        }
        if (lost > 0) notes.Add(Loc.F($"작품 {lost}권은 옮긴 뒤에 찾지 못해 번역하지 않았다냥"));
        if (books.Count == 0)
        {
            Notice(string.Join("\n", TxtNotice.Text.Length > 0 && BoxNotice.Visibility == Visibility.Visible ? [.. notes, TxtNotice.Text] : notes));
            return;
        }
        await RunQueueAsync(_folder, BookQueue.Order(books), notes);
    }

    /// <summary>번역에 꼭 있어야 하는 모델(글자 감지·지우기 + 작품 언어의 글자 읽기)을 챙김 — 모자라면 물어보고 받음</summary>
    /// <param name="languages">줄에 든 작품들의 언어</param>
    /// <returns>다 있으면 true</returns>
    private async Task<bool> EnsureTranslateModelsAsync(IReadOnlyList<BookLanguage> languages)
    {
        // 시험용 번역 줄은 모델을 안 씀
        if (QueueFactory != null) return true;
        var missing = BookQueue.MissingModels(_settings, languages);
        if (missing.Count == 0) return true;
        long mb = Math.Max(1, ReadingModels.Bytes(missing) / 1_000_000);
        if (MessageBox.Show(this, Loc.F($"번역에 쓰는 모델 {missing.Count}개(약 {mb}MB)를 받아야 한다냥. 지금 받을까냥?"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            Notice(Loc.T("번역에 쓰는 모델이 없어 번역을 시작하지 않았다냥"));
            return false;
        }
        _busy = true;
        var cts = _cts = new CancellationTokenSource();
        UpdateFoot();
        try
        {
            var installer = new ComponentInstaller(_settings);
            foreach (var part in missing)
            {
                var name = Loc.T(part.DisplayName);
                var progress = new Progress<InstallProgress>(p => TxtSummary.Text = Loc.F($"모델을 받는 중이다냥… {name} {p.Percent:0}%"));
                await installer.InstallAsync(part, progress, cts.Token);
            }
            return BookQueue.MissingModels(_settings, languages).Count == 0;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            Notice(Loc.T("모델 받기를 멈췄다냥"));
            return false;
        }
        catch (Exception ex)
        {
            Notice(Loc.F($"모델을 받지 못했다냥 — {ex.Message}"));
            return false;
        }
        finally
        {
            Idle();
            UpdateFoot();
        }
    }

    /// <summary>번역 줄을 돌리고 작품마다의 진행을 셋째 걸음에 보임</summary>
    /// <param name="artist">작가 폴더</param>
    /// <param name="books">번역할 작품 (도는 차례)</param>
    /// <param name="notes">줄을 짓다 생긴 알림 (못 옮겨 뺀 작품 등)</param>
    private async Task RunQueueAsync(string artist, IReadOnlyList<QueueBook> books, List<string> notes)
    {
        _busy = _running = true;
        _stopping = false;
        var cts = _cts = new CancellationTokenSource();
        _runRows.Clear();
        foreach (var book in books) _runRows.Add(new ArtistRunRow(book));
        var rows = _runRows.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
        ShowStep(3);
        TxtRunHead.Text = Loc.F($"번역 줄 · {books.Count}권");
        BarRun.Value = 0;
        RunNote(notes);
        BtnStopRun.Visibility = Visibility.Visible;
        BtnStopRun.IsEnabled = true;
        BtnBack.IsEnabled = false;
        // ChatGPT 로그인은 줄을 시작할 때 한 번만 봄 (제목 자동 번역) — 켜 뒀는데 못 봤으면 알림 (제목이 원문으로 남는 까닭)
        bool? login = await TitleAutoAsync(cts.Token);
        bool titleAuto = login == true;
        if (login == null && !cts.IsCancellationRequested)
        {
            notes.Add(Loc.T("ChatGPT 로그인을 확인하지 못해 제목 자동 번역 없이 돈다냥 — 남은 제목은 메인 창의 🔊 창에서 보낼 수 있다냥"));
            RunNote(notes);
        }
        if (!_stopping) TxtRunFoot.Text = Loc.T("멈춰도 끝난 작품은 그대로다냥 — 같은 폴더를 다시 고르면 남은 작품부터 한다냥");

        bool ended = false;
        var queue = QueueFactory?.Invoke(_settings) ?? new BookQueue(_settings);
        // 러너가 새로 뽑은 표지 색 태그는 살아 있는 설정에 적음 (다음 작품이 다시 안 뽑게) — 작품마다의 설정 사본은 저장하지 않음
        queue.ColorRefTagsCached = tags => Dispatcher.BeginInvoke(() =>
        {
            if (_settings.ColorRefTags.Trim().Length > 0) return;
            _settings.ColorRefTags = tags;
            try { _settings.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        });
        var progress = new Progress<QueueProgress>(p =>
        {
            // 끝난 뒤에 늦게 온 보고는 버림 (끝 상태는 줄의 결과로 맞춤)
            if (ended || !rows.TryGetValue(p.BookPath, out var row)) return;
            bool starts = row.State == BookRunState.Waiting;
            row.Update(p);
            double done = p.Result != null ? p.Index + 1 : p.Index + Math.Clamp(p.Percent, 0, 100) / 100;
            BarRun.Value = 100.0 * done / Math.Max(1, p.Count);
            TxtRunHead.Text = p.Result != null ? Loc.F($"번역 줄 · {p.Index + 1} / {p.Count}권") : Loc.F($"번역 줄 · {p.Index + 1} / {p.Count}권 · 지금: {row.Name}");
            // 차례가 온 작품이 보이게 굴림
            if (starts) (ListRun.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement)?.BringIntoView();
        });
        QueueOutcome? outcome = null;
        string? error = null;
        try { outcome = await Task.Run(() => queue.RunAsync(artist, books, titleAuto, progress, cts.Token)); }
        catch (Exception ex) { error = ex.Message; }
        ended = true;

        // 늦게 올 보고를 안 기다리고 줄의 결과로 줄마다 끝 상태를 맞춤. 줄이 던졌으면 줄마다 그때까지 받은 끝 상태를 그대로 둠 (끝난 작품을 '돌지 않음'으로 안 덮음)
        var results = outcome?.Books ?? [.. _runRows.Select(r => (r.Book, Result: r.Result ?? new BookRunResult(BookRunState.Waiting, 0, [], 0, 0, [])))];
        for (int i = 0; i < results.Count; i++)
        {
            var (book, result) = results[i];
            if (rows.TryGetValue(book.Book.Path, out var row))
                row.Update(new QueueProgress(i, results.Count, book.Book.Path, result.State, result.Pages, result.Pages, "", 100, result), ended: true);
        }
        int Count(BookRunState state) => results.Count(r => r.Result.State == state);
        bool stopped = outcome is not { Stopped: false };
        int left = Count(BookRunState.Waiting) + Count(BookRunState.Stopped) + Count(BookRunState.Failed);
        TxtRunHead.Text = stopped
            ? Loc.F($"번역 줄이 멈췄다냥 — 완료 {Count(BookRunState.Done)}권 · 일부만 됨 {Count(BookRunState.Partial)}권 · 남은 작품 {left}권")
            : Loc.F($"번역 줄이 끝났다냥 — 완료 {Count(BookRunState.Done)}권 · 일부만 됨 {Count(BookRunState.Partial)}권 · 건너뜀 {Count(BookRunState.Skipped)}권");
        if (!stopped) BarRun.Value = 100;
        if (error != null) notes.Insert(0, Loc.F($"번역 줄이 오류로 멈췄다냥 — {error}"));
        else if (outcome?.StopReason is { } reason) notes.Insert(0, reason);
        else if (stopped) notes.Insert(0, Loc.T("멈췄다냥 — 같은 폴더를 다시 고르면 남은 작품부터 한다냥"));
        RunNote(notes);
        TxtRunFoot.Text = Loc.T("번역된 작품은 [결과 보기]로 바로 볼 수 있다냥");
        BtnStopRun.Visibility = Visibility.Collapsed;
        BtnBack.IsEnabled = true;
        Translated += results.Count(r => r.Result.Translated > 0);
        _running = _stopping = false;
        Idle();
    }

    /// <summary>제목 자동 번역을 할지: 설정이 켜져 있고 Codex가 있고 ChatGPT에 로그인돼 있을 때만 (한도까지만 기다림 — 못 읽으면 자동 없이 시작)</summary>
    /// <returns>true = 함 · false = 안 함(설정을 껐거나 Codex가 없거나 멈춤) · null = 하려 했는데 로그인을 못 봄(로그아웃·한도 넘음·읽기 실패)</returns>
    private async Task<bool?> TitleAutoAsync(CancellationToken ct)
    {
        if (!_settings.TitleAutoTranslate) return false;
        try
        {
            var s = _settings;
            // Codex가 없으면 띄우지 않음 (파일만 봄)
            if (QueueLoginCheck == null && (CodexLaunch.Home() == null || CodexCli.FindExe(s.RuntimeRoot) == null)) return false;
            TxtRunFoot.Text = Loc.T("ChatGPT 로그인을 확인하는 중이다냥…");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(LoginLimit);
            var token = limit.Token;
            var read = QueueLoginCheck?.Invoke(token)
                       ?? Task.Run(async () => (await new CodexAccount(s, _ => false).ReadAsync(token, waitForGate: false, withModels: false)).LoggedIn, token);
            // 한도 안에 읽었으면 로그인돼 있는지대로
            if (await Task.WhenAny(read, Task.Delay(Timeout.Infinite, token)) == read) return await read ? true : null;
            // 취소를 늦게 듣는 읽기는 버림 (뒤늦은 오류는 삼킴)
            _ = read.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return null;
        }
        catch (Exception) { return ct.IsCancellationRequested ? false : null; }   // 바쁨·읽기 실패·한도 넘음은 제목 자동 번역 없이 (멈춘 것이면 알릴 것도 없음)
    }

    /// <summary>[멈추기] (번역 줄)</summary>
    private void BtnStopRun_Click(object sender, RoutedEventArgs e) => StopQueue();

    /// <summary>번역 줄을 멈춤 — 지금 작품이 걸음의 경계에서 멈추고 줄도 멈춤</summary>
    internal void StopQueue()
    {
        if (!_running || _stopping) return;
        _stopping = true;
        _cts?.Cancel();
        BtnStopRun.IsEnabled = false;
        TxtRunFoot.Text = Loc.T("멈추는 중이다냥 — 지금 걸음이 끝나면 멈춘다냥…");
    }

    /// <summary>[목록으로] — 폴더를 다시 살펴 지금 상태의 목록을 보임</summary>
    private async void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _folder == null) return;
        await FindAsync(_folder);
    }

    /// <summary>줄의 [결과 보기] — 그 작품의 결과 창 (줄이 쉴 때만)</summary>
    private void BtnView_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as FrameworkElement)?.Tag is not ArtistRunRow row) return;
        var s = InPlace();
        // 창 안에서 ◀ ▶로 넘겨 보게 작품의 쪽을 다 넘김
        var pages = row.Book.Book.Pages.Where(p => ImgIo.IsImageFile(p.Name)).Select(p =>
        {
            string source = Path.Combine(row.Path, p.Name), result = PipelineRunner.OutputPathFor(s, source);
            return new ResultWindow.PageRef(PipelineRunner.ResolveResultPath(result, source), result, source);
        }).ToList();
        if (pages.Count == 0) return;
        new ResultWindow(pages, 0) { Owner = this }.ShowDialog();
        MemoryTrim.App.Request();   // 결과 창이 쥐던 그림·모델의 몫을 돌려줌
    }

    /// <summary>줄의 [폴더 열기] — 결과 폴더가 있으면 그것, 없으면 작품 폴더</summary>
    private void BtnFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ArtistRunRow row) return;
        try
        {
            string dir = row.Path;
            if (row.Book.Book.Pages.FirstOrDefault(p => ImgIo.IsImageFile(p.Name)) is { } first
                && PipelineRunner.OutputDirFor(InPlace(), Path.Combine(row.Path, first.Name)) is { } results && Directory.Exists(results)) dir = results;
            if (!Directory.Exists(dir)) { TxtRunFoot.Text = Loc.F($"폴더가 없다냥 — {dir}"); return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });   // loc:none
        }
        catch (Exception ex) { TxtRunFoot.Text = Loc.F($"폴더를 열지 못했다냥 — {ex.Message}"); }
    }

    /// <summary>반환: 결과 자리를 셈할 설정 사본 (번역 줄은 늘 작품 폴더 안에 씀 — 고정 출력 폴더를 안 씀)</summary>
    private AppSettings InPlace()
    {
        var s = _settings.ShallowClone();
        s.OutputRoot = "";
        return s;
    }

    // ── 화면 ──

    /// <summary>입력: 걸음 번호(1·2·3) / 기능: 그 걸음의 화면을 보이고 머리 띠를 맞춤</summary>
    private void ShowStep(int step)
    {
        PnlPick.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        PnlList.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        PnlRun.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        BarFoot.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        BarRunFoot.Visibility = step == 3 ? Visibility.Visible : Visibility.Collapsed;
        StepPick.Tag = TxtStepPick.Tag = step == 1 ? "on" : "done";                          // loc:none
        StepList.Tag = TxtStepList.Tag = step == 2 ? "on" : step == 3 ? "done" : null;       // loc:none
        StepRun.Tag = TxtStepRun.Tag = step == 3 ? "on" : null;                              // loc:none
    }

    /// <summary>첫 걸음의 알림 줄 (null이면 숨김)</summary>
    private void PickNote(string? text)
    {
        TxtPickNote.Text = text ?? "";
        TxtPickNote.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>둘째 걸음의 알림 띠 (null이면 숨김)</summary>
    private void Notice(string? text)
    {
        TxtNotice.Text = text ?? "";
        BoxNotice.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>셋째 걸음의 알림 띠 (줄이 없으면 숨김)</summary>
    private void RunNote(IReadOnlyList<string> lines)
    {
        TxtRunNote.Text = string.Join("\n", lines);
        BoxRunNote.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>수 타일을 다시 셈</summary>
    private void UpdateCounts()
    {
        int Count(string key) => _groups.FirstOrDefault(g => g.Key == key)?.Rows.Count ?? 0;
        TileKorean.Text = Count(ArtistTexts.Korean).ToString();
        TileRaw.Text = (Count(ArtistTexts.Japanese) + Count(ArtistTexts.Chinese) + Count(ArtistTexts.English)).ToString();
        TileMove.Text = _rows.Values.Count(r => r.CanMove && r.Move).ToString();
        TileTranslate.Text = _rows.Values.Count(r => r.CanTranslate && r.Translate).ToString();
        TileLeave.Text = Count(ArtistTexts.Leave).ToString();
    }

    /// <summary>아래 요약과 단추의 글·켬·끔을 맞춤 — 번역할 것이 없으면 [옮기기] 하나, 옮길 것이 없으면 [번역 시작 ▶] 하나</summary>
    private void UpdateFoot()
    {
        int moving = _rows.Values.Count(r => r.CanMove && r.Move);
        var translate = _rows.Values.Where(r => r.CanTranslate && r.Translate).ToList();
        bool ready = !_busy && _plan != null;
        BtnOther.IsEnabled = !_busy;
        BtnMove.Visibility = translate.Count == 0 || moving > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnMove.Content = translate.Count == 0 ? Loc.T("옮기기") : Loc.T("옮기기만");
        BtnMove.Appearance = translate.Count == 0 ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        BtnMove.IsEnabled = ready && moving > 0;
        BtnGo.Visibility = translate.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnGo.Content = moving > 0 ? Loc.T("옮기고 번역 시작 ▶") : Loc.T("번역 시작 ▶");
        BtnGo.IsEnabled = ready && translate.Count > 0;
        if (_moving) return;   // 옮기는 중의 글은 그대로
        TxtSummary.Text = _plan == null ? ""
            : moving == 0 && translate.Count == 0 ? Loc.T("옮길 작품도 번역할 작품도 없다냥")
            : Loc.F($"옮길 작품 {moving}권 · 번역할 작품 {translate.Count}권 ({translate.Sum(r => r.TranslatePages)}쪽)");
    }

    /// <summary>최근에 고른 폴더를 채움 — 지난 번역 줄의 상태는 뒤에서 읽어 덧붙임 (없어진 드라이브에서 화면이 멎지 않게)</summary>
    private async void FillRecent()
    {
        var folders = _settings.ArtistRecentList.ToList();
        void Show(IReadOnlyList<string> status)
        {
            ListRecent.ItemsSource = folders.Select((f, i) => new ArtistRecentRow(Path.GetFileName(f) is { Length: > 0 } name ? name : f, f, status.Count > i ? status[i] : "")).ToList();
            TxtNoRecent.Visibility = folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Show([]);
        if (folders.Count == 0) return;
        try
        {
            var recorded = await Task.Run(() => folders.Select(BookQueue.Recorded).ToList());
            // 그사이 목록이 바뀌었으면 그쪽 채우기가 맡음
            if (!folders.SequenceEqual(_settings.ArtistRecentList)) return;
            Show([.. recorded.Select(ArtistTexts.RecentStatus)]);
        }
        catch (Exception) { }   // 상태를 못 읽어도 최근 폴더는 그대로 보임
    }

    /// <summary>도는 일이 끝남 — 닫기를 기다리던 중이면 닫음</summary>
    private void Idle()
    {
        _busy = false;
        if (_closeWhenIdle) Close();
    }

    /// <summary>줄의 첫 쪽 그림을 뒤에서 읽어 채움</summary>
    private static async Task LoadThumbAsync(ArtistBookRow row, CancellationToken ct)
    {
        if (row.Item.Book.Pages.Count == 0) return;
        var path = row.Item.Book.PagePath(0);
        try
        {
            await ThumbGate.WaitAsync(ct);
            try { row.Thumb = await Task.Run(() => ct.IsCancellationRequested ? null : ThumbOf(path), ct); }
            finally { ThumbGate.Release(); }
        }
        catch (OperationCanceledException) { }   // 목록을 갈아 끼웠거나 창을 닫음
    }

    /// <summary>입력: 쪽 그림 / 반환: 작게 줄인 그림 (못 읽으면 null — webp도 읽게 OpenCV로 읽음)</summary>
    private static BitmapSource? ThumbOf(string path)
    {
        try
        {
            using var img = ImgIo.Read(path, ImreadModes.ReducedColor2);   // 절반 크기로 풂 (작게 보일 그림)
            if (img.Empty()) return null;
            const int height = 108;
            using var small = new Mat();
            Cv2.Resize(img, small, new OpenCvSharp.Size(Math.Max(1, (int)Math.Round((double)img.Width * height / img.Height)), height), 0, 0, InterpolationFlags.Area);
            Cv2.ImEncode(".png", small, out var bytes);   // loc:none
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }   // 그림 하나를 못 읽어도 줄은 그대로 보임
    }

    /// <summary>닫기: 번역 줄이 도는 중이면 묻고 멈춘 뒤에, 옮기는 중이면 끝난 뒤에, 찾는 중·모델 받는 중이면 멈춘 뒤에 닫음</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        // 번역 줄: 멈출지 묻고, 멈춘 뒤에 닫음 (이미 닫기로 했으면 다시 묻지 않음)
        if (_running && !_closeWhenIdle)
        {
            var answer = MessageBox.Show(this, Loc.T("번역 줄이 도는 중이다냥. 멈추고 닫을까냥?\n· 끝난 작품과 끝난 쪽은 그대로 남는다냥"), Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
            // 묻는 사이 줄이 끝났으면 이 닫기를 그대로 통과시킴 (아래의 _busy가 꺼져 있음)
            if (_running)
            {
                e.Cancel = true;
                _closeWhenIdle = true;
                StopQueue();
                return;
            }
        }
        if (_busy)
        {
            e.Cancel = true;
            _closeWhenIdle = true;
            if (!_moving && !_running) _cts?.Cancel();
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>닫힌 뒤 읽기 모델을 놓음</summary>
    protected override void OnClosed(EventArgs e)
    {
        _thumbCts.Cancel();
        _sorter?.Dispose();
        _sorter = null;
        base.OnClosed(e);
    }
}
