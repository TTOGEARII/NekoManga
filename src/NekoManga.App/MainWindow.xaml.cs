using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using NekoManga.Core.Pipeline;
using Velopack;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using System.Windows.Media.Imaging;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using SelectionChangedEventArgs = System.Windows.Controls.SelectionChangedEventArgs;
using NekoManga.Core;

namespace NekoManga.App;

/// <summary>파일 목록의 한 행 (원고 경로·진행 상태·썸네일)</summary>
public class FileRow : INotifyPropertyChanged
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>결과 창에서 마스크를 고쳐 저장했고 아직 결과물에 반영하지 않은 장(MaskSidecar.Pending) — 목록의 이름 앞에 ✎로 보인다(결과 창 페이지 콤보와 같은 표시).</summary>
    private bool _edited;
    public bool Edited { get => _edited; set { if (_edited == value) return; _edited = value; Notify(nameof(Edited)); Notify(nameof(Label)); } }
    public string Label => (Edited ? "✎ " : "") + Name;

    private string _stage = Loc.T("대기");
    public string Stage { get => _stage; set { _stage = value; Notify(nameof(Stage)); } }
    /// <summary>진행 보고를 한 번이라도 받은 행 (멈췄을 때 '멈춤'으로 바꿀 행 구분용)</summary>
    /// <remarks>상태 글은 화면 언어를 따라 바뀌니 글로 견주지 말고 플래그를 쓸 것</remarks>
    public bool Started { get; set; }
    /// <summary>이번 작업에서 실패한 행 (끝 집계가 세고 '멈춤' 표시는 건너뜀)</summary>
    public bool Failed { get; set; }
    /// <summary>번역이 실패해 검열 제거 그림만 저장한 행 (실패는 아니라 끝 집계가 따로 셈)</summary>
    public bool Untranslated { get; set; }
    /// <summary>끝난 장에 달린 경고 (요약이 보임), 없으면 null</summary>
    public string? Warning { get; set; }
    /// <summary>실패한 까닭 (요약이 보임), 없으면 null</summary>
    public string? Error { get; set; }
    /// <summary>끝나기 전에 멈췄거나 역식이 실패해 검열 제거만 된 결과가 남은 행 (끝난 장이 아니라 다음 [시작]이 이어서 함, 끝 집계가 따로 셈)</summary>
    public bool DecensorOnly { get; set; }

    private double _percent;
    public double Percent { get => _percent; set { _percent = value; Notify(nameof(Percent)); } }

    /// <summary>이번 세션에서 끝난 장 (멈췄다 재시작할 때 건너뜀)</summary>
    /// <remarks>상태 글로 가리면 '검열 없음'·경고 달린 완료가 빠져서 플래그로 둠</remarks>
    public bool Done { get; set; }
    /// <summary>끝난 장의 결과물 경로 (출력 폴더 설정이 바뀌어도 이 장은 여기)</summary>
    public string? OutPath { get; set; }

    /// <summary>목록 썸네일 (결과물이 있으면 결과물, 없으면 원본)</summary>
    private BitmapSource? _thumb;
    public BitmapSource? Thumb { get => _thumb; set { _thumb = value; Notify(nameof(Thumb)); } }

    /// <summary>미리보기·수정 대상 경로 (결과물이 나오면 그쪽을 가리킴)</summary>
    private string? _viewPath;
    public string ViewPath { get => _viewPath ?? Path; set { _viewPath = value; Notify(nameof(ViewPath)); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    /// <summary>속성이 바뀐 것을 알림</summary>
    private void Notify(string n) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>메인 창: 파일 목록, 기능 토글, 작업 시작·멈춤, 결과 보기, 업데이트</summary>
public partial class MainWindow
{
    /// <summary>읽을 수 있는 이미지 확장자 (Core와 같은 목록)</summary>
    private static string[] ImageExts => NekoManga.Core.ImgIo.ImageExts;

    private readonly ObservableCollection<FileRow> _rows = [];
    private readonly UpdateService _update = new();
    private UpdateInfo? _pendingUpdate;
    private CancellationTokenSource? _cts;
    private string? _lastOutputDir;
    /// <summary>실행 중인 러너 — 페이지별 검토의 '진행' 확인(ConfirmPage/ConfirmAll)을 결과 창·툴바가 보낼 수 있게 (2026-10-21).</summary>
    private PipelineRunner? _runner;

    public MainWindow()
    {
        InitializeComponent();
        UiText.Apply(this);   // XAML 글을 화면 언어로 (창이 뜨기 전에)
        Loc.Changed += OnLanguageChanged;
        FileList.ItemsSource = _rows;
        _rows.CollectionChanged += (_, _) => RefreshSfxLauncher();   // 효과음 번역 런처의 보임·배지

        var s = App.Settings;
        SwColor.IsChecked = s.EnableAutoColor;
        SwDecensor.IsChecked = s.EnableDecensor;
        SwTranslate.IsChecked = s.EnableTranslate;

        TxtVersion.Text = $"v{_update.CurrentVersion}";
        RefreshComfyBadges();
        RefreshGalleryButton();
        Loaded += async (_, _) =>
        {
            if (((App)System.Windows.Application.Current).PreloadDir is { } dir && Directory.Exists(dir))
                AddPaths([dir]);   // --demo-files: UI 확인용 미리 채우기
            await CheckUpdateAsync();
        };
    }

    private bool _syncingSwitches;

    /// <summary>기능 스위치와 배지를 지금 설정으로 다시 채움 (다른 창이 설정을 바꿨을 때)</summary>
    /// <remarks>채우는 동안 Feature_Changed의 저장을 막음 (옛 화면 값이 설정을 덮는 것 방지)</remarks>
    internal void SyncFromSettings()
    {
        var s = App.Settings;
        _syncingSwitches = true;
        try
        {
            SwColor.IsChecked = s.EnableAutoColor;
            SwDecensor.IsChecked = s.EnableDecensor;
            SwTranslate.IsChecked = s.EnableTranslate;
        }
        finally { _syncingSwitches = false; }
        RefreshComfyBadges();
        RefreshGalleryButton();
    }

    /// <summary>ComfyUI가 필요한 기능(채색·재생성·커스텀 검열) 카드에 설치 필요 배지를 띄운다.</summary>
    private void RefreshComfyBadges()
    {
        var comfyOk = App.Settings.ComfyAvailable;
        BadgeColor.Visibility = comfyOk ? Visibility.Collapsed : Visibility.Visible;
        var comfyDecensor = App.Settings.DecensorMode is "ComfyRegen" or "ComfyCustom";
        BadgeDecensor.Visibility = !comfyOk && comfyDecensor ? Visibility.Visible : Visibility.Collapsed;
        // 전용 AI 유무·복원 방식에 맞춰 설명을 바꾼다 — 문구는 설정 창 요약과 같은 곳(DecensorLabels)에서
        bool censorNet = File.Exists(Path.Combine(App.Settings.RuntimeRoot, "models", NekoManga.Core.Engine.CensorNet.ModelFile));
        HintDecensor.Text = DecensorLabels.Card(App.Settings);
        var find = DecensorLabels.Find(App.Settings.DecensorTarget, App.Settings.DecensorLegacyAssist, censorNet);
        var fix = DecensorLabels.Fix(App.Settings.DecensorMode, App.Settings.DecensorTarget, App.Settings.DecensorLegacyAssist, App.Settings.DecensorAssistRepair);
        HintDecensor.ToolTip = Loc.F($"① 찾기: {find}\n② 지우기: {fix}\n(⚙ 설정 → 검열 제거에서 바꿀 수 있다냥)");
    }

    // 파일 추가
    /// <summary>파일을 끌어 올리면 복사 커서를 보임 (작업 중이면 막음)</summary>
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = _cts == null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>작업이 도는 중이면 원고를 더 받지 않고 알림 (받아도 이번 작업에 안 들어감)</summary>
    /// <returns>작업 중이라 거절했으면 true</returns>
    private bool RefuseWhileRunning()
    {
        if (_cts == null) return false;
        TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 원고는 끝난 뒤에 올려 줘냥");
        return true;
    }

    /// <summary>끌어다 놓은 파일·폴더를 목록에 더함</summary>
    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddPaths(paths);
    }

    /// <summary>[파일 고르기] 단추: 이미지 파일을 골라 목록에 더함</summary>
    private void BtnPick_Click(object sender, RoutedEventArgs e)
    {
        if (RefuseWhileRunning()) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = Loc.T("만화 이미지") + "|" + string.Join(";", ImageExts.Select(e => "*" + e)) + "|" + Loc.T("모든 파일") + "|*.*",
        };
        if (dlg.ShowDialog() == true) AddPaths(dlg.FileNames);
    }

    /// <summary>파일·폴더를 목록에 더함 (폴더는 하위까지, 앱이 만든 결과 폴더는 뺌)</summary>
    /// <param name="paths">끌어다 놓거나 고른 경로들</param>
    private void AddPaths(IEnumerable<string> paths)
    {
        if (RefuseWhileRunning()) return;
        var skipped = new List<string>();   // 받지 않은 파일 (.avif 등 못 읽는 그림이면 아래에서 알림)
        var skippedDirs = new List<string>();   // 건너뛴 결과 폴더
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                // 앱이 만든 폴더(<이름>_neko, .neko, 고정한 출력 폴더)는 뺌 (안 빼면 결과물·마스크 그림이 원고로 들어옴)
                // 결과 폴더를 직접 끌어다 놓으면 그 안의 결과물은 받음
                foreach (var f in PipelineRunner.EnumerateSourceFiles(p, App.Settings, skippedDirs))
                    if (NekoManga.Core.ImgIo.IsImageFile(f)) AddFile(f);
                    else skipped.Add(f);
            }
            else if (File.Exists(p))
            {
                if (NekoManga.Core.ImgIo.IsImageFile(p)) AddFile(p);
                else skipped.Add(p);
            }
        }
        SortRowsByName();   // 불러온 순서와 상관없이 늘 이름 오름차순 (사용자 결정)
        UpdateDropHint();
        // 못 읽는 그림(.avif 등)을 말없이 버리면 이유를 모르니 알림 (그림이 아닌 파일은 세지 않음)
        if (NekoManga.Core.ImgIo.UnreadableNotice(skipped) is { } notice)
            TxtStatus.Text = _rows.Count > 0 ? $"{TxtStatus.Text} — {notice}" : notice;
        if (skippedDirs.Count > 0)
        {
            var which = skippedDirs.Count == 1 ? Path.GetFileName(skippedDirs[0]) : Loc.F($"{Path.GetFileName(skippedDirs[0])} 등 {skippedDirs.Count}개");
            TxtStatus.Text += Loc.F($" — 결과 폴더({which})의 결과물은 건너뛰었다냥");
        }
    }

    /// <summary>정렬하며 목록을 다시 채우는 중 (미리보기가 깜빡이지 않게)</summary>
    private bool _sortingRows;
    /// <summary>탐색기와 같은 자연 정렬(2 &lt; 10)로 이름순 정렬 (행 객체를 재사용해 썸네일·상태 유지)</summary>
    private void SortRowsByName()
    {
        if (_cts != null || _rows.Count < 2) return;   // 작업 중엔 목록을 안 흔듦
        var sorted = _rows.OrderBy(r => r.Name, Comparer<string>.Create(StrCmpLogicalW)).ToList();
        if (sorted.SequenceEqual(_rows)) return;   // 이미 정렬돼 있음
        var selected = FileList.SelectedItems.Cast<FileRow>().ToList();
        _sortingRows = true;   // Clear/Add의 선택 변경으로 미리보기가 다시 디코딩되지 않게
        try
        {
            _rows.Clear();
            foreach (var r in sorted) _rows.Add(r);
            foreach (var r in selected) FileList.SelectedItems.Add(r);
        }
        finally { _sortingRows = false; }
    }

    /// <summary>목록에 파일을 더함 (이미 있으면 무시)</summary>
    private void AddFile(string path)
    {
        if (_rows.Any(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        var row = new FileRow { Path = path };
        _rows.Add(row);
        _ = LoadThumbAsync(row);
    }

    /// <summary>목록이 비었는지에 따라 드롭 안내와 목록을 바꿔 보임</summary>
    private void UpdateDropHint()
    {
        HideSummary();   // 띠가 말하던 목록이 아님
        var has = _rows.Count > 0;
        DropHint.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        ListPane.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Text = _idleStatus = IdleStatus();
        if (has && FileList.SelectedIndex < 0) FileList.SelectedIndex = 0;
        RefreshEditedUi();   // 목록이 바뀌었다 — 지난번에 마스크만 고쳐 둔 장이 들어왔을 수 있다
    }

    /// <summary>'준비됨' 상태 글</summary>
    private string IdleStatus() => _rows.Count > 0 ? Loc.F($"{_rows.Count}장 준비됐다냥 ♪") : Loc.T("준비 완료다냥 ♪");
    /// <summary>상태 줄에 마지막으로 넣은 '준비됨' 글 (언어가 바뀔 때 상태 줄이 아직 이 글이면 새 언어로 바꿈)</summary>
    private string? _idleStatus;

    /// <summary>화면 언어가 바뀌면 코드가 채운 글(행 상태·배지·상태 줄)을 새 언어로 다시 채움</summary>
    /// <remarks>XAML 글·Bind 글은 UiText가 바꿈. 도는 작업의 진행 글과 상태 줄의 작업 결과는 덮지 않음</remarks>
    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.InvokeAsync(OnLanguageChanged); return; }
        foreach (var r in _rows)
            if (!r.Started && !r.Done) r.Stage = Loc.T("대기");
        HideSummary();   // 앞 언어로 지은 줄
        RefreshComfyBadges();
        RefreshWaitingUi();
        RefreshEditedUi();
        if (TxtStatus.Text == _idleStatus) TxtStatus.Text = _idleStatus = IdleStatus();
        if (FileList.SelectedItem == null) TxtPreviewName.Text = Loc.T("미리보기");
    }

    /// <summary>창이 닫힐 때 언어 변경 구독을 뗌</summary>
    protected override void OnClosed(EventArgs e)
    {
        Loc.Changed -= OnLanguageChanged;   // 정적 이벤트라 안 떼면 닫힌 창이 남음
        base.OnClosed(e);
    }

    /// <summary>썸네일 동시 디코딩 제한 (3장, 큰 PNG를 한꺼번에 풀면 미리보기 디코딩이 밀림)</summary>
    private static readonly SemaphoreSlim ThumbGate = new(3);
    /// <summary>목록 썸네일을 백그라운드에서 축소 디코딩해 채움</summary>
    /// <param name="row">썸네일을 채울 행</param>
    private static async Task LoadThumbAsync(FileRow row)
    {
        var path = row.ViewPath;
        await ThumbGate.WaitAsync();
        try
        {
            if (row.ViewPath != path) return;   // 기다리는 사이 경로가 바뀌었으면 그쪽 요청이 다시 옴
            var thumb = await Task.Run(() => LoadBitmap(path, 160));
            if (row.ViewPath == path) row.Thumb = thumb;
        }
        finally { ThumbGate.Release(); }
    }

    /// <summary>이미지를 축소 디코딩해 읽음</summary>
    /// <param name="path">이미지 경로</param>
    /// <param name="decodeHeight">디코딩 높이 (0이면 원본 크기)</param>
    /// <returns>비트맵 (파일이 없거나 못 읽으면 null)</returns>
    private static BitmapSource? LoadBitmap(string path, int decodeHeight)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;      // 파일 잠금을 안 남김
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(path);
            if (decodeHeight > 0) bmp.DecodePixelHeight = decodeHeight;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }   // WPF가 못 읽는 포맷(webp 등)은 썸네일 없음
    }

    /// <summary>이 장의 결과물 경로 (없으면 원본, 검열이 없던 장은 원본이 확장자 그대로 복사됨)</summary>
    private string ResolveViewPath(FileRow row) => PipelineRunner.ResolveResultPath(OutPathOf(row), row.Path);

    /// <summary>행의 결과물 경로 (끝난 장·검열 제거만 저장한 장은 그때 기억한 경로, 아니면 지금 설정으로 계산)</summary>
    private string OutPathOf(FileRow row) =>
        (row.Done || row.DecensorOnly) && row.OutPath != null ? row.OutPath : PipelineRunner.OutputPathFor(_runPathSettings ?? App.Settings, row.Path);

    /// <summary>작업 중 결과 경로 계산용 설정 (시작 때 출력 폴더로 고정)</summary>
    private NekoManga.Core.AppSettings? _runPathSettings;

    /// <summary>끝난 장을 바로 결과물로 바꿔 보여줌 (전체가 끝나길 안 기다림)</summary>
    /// <param name="row">끝난 행</param>
    private void ShowResultFor(FileRow row)
    {
        // 경로가 같아도 다시 읽음 (먼저 저장된 자리를 최종본이 덮어쓴 경우 중간본이 안 남게)
        var path = ResolveViewPath(row);
        row.ViewPath = path;
        _ = LoadThumbAsync(row);
        if (ReferenceEquals(FileList.SelectedItem, row)) ShowPreview(row);
    }

    /// <summary>작업이 끝난 뒤 끝난 장의 썸네일·미리보기를 결과물로 갱신함 (놓친 장 보정)</summary>
    private void RefreshResultViews()
    {
        foreach (var row in _rows.Where(r => r.Done))   // 끝난 장만 (멈춤·실패·대기 행까지 풀면 지난 세션 결과물이 이번 결과처럼 보임)
        {
            var path = ResolveViewPath(row);
            if (path == row.ViewPath) continue;
            row.ViewPath = path;
            _ = LoadThumbAsync(row);
        }
        ShowPreview(FileList.SelectedItem as FileRow ?? _rows.FirstOrDefault());
    }

    /// <summary>목록에서 고른 장의 큰 미리보기를 보임</summary>
    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_sortingRows) return;
        ShowPreview(FileList.SelectedItem as FileRow);
    }

    /// <summary>미리보기 요청 세대 번호 (늦게 끝난 옛 요청을 버리려고)</summary>
    private int _previewGen;
    /// <summary>고른 장의 큰 미리보기를 백그라운드에서 디코딩해 보임</summary>
    /// <param name="row">대상 행 (null이면 비움)</param>
    private async void ShowPreview(FileRow? row)
    {
        int gen = ++_previewGen;
        if (row == null) { ImgPreview.Source = null; TxtPreviewName.Text = Loc.T("미리보기"); return; }
        var path = row.ViewPath;
        TxtPreviewName.Text = Path.GetFileName(path);
        // 패널 실제 높이 × DPI × 1.5 (확대 여유), 600~1600 사이
        double dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
        int h = (int)Math.Clamp((ImgPreview.ActualHeight > 50 ? ImgPreview.ActualHeight : 700) * dpi * 1.5, 600, 1600);
        var bmp = await Task.Run(() => LoadBitmap(path, h));
        if (gen != _previewGen) return;            // 그 사이 다른 장을 골랐거나 경로가 바뀜
        ImgPreview.Source = bmp;
    }

    /// <summary>[목록 비우기] 단추: 작업 중이 아니면 목록을 비움</summary>
    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        _rows.Clear();
        UpdateDropHint();
    }

    /// <summary>탐색기와 같은 자연 정렬 비교 ("2.png"가 "10.png"보다 앞에 옴)</summary>
    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    /// <summary>[이름순 정렬] 단추: 목록을 자연 정렬 순서로 정렬함</summary>
    private void BtnSort_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null || _rows.Count < 2) return;
        SortRowsByName();
        TxtStatus.Text = Loc.T("이름순으로 정렬했다냥");
    }

    /// <summary>선택한 항목을 목록에서 뺌 (디스크의 파일은 그대로, Delete 키와 공용)</summary>
    private void RemoveSelected()
    {
        if (_cts != null || FileList.SelectedItems.Count == 0) return;
        int idx = FileList.SelectedIndex;
        foreach (var row in FileList.SelectedItems.Cast<FileRow>().ToList())
            _rows.Remove(row);
        if (_rows.Count > 0) FileList.SelectedIndex = Math.Min(idx, _rows.Count - 1);
        UpdateDropHint();
    }

    /// <summary>[선택 삭제] 단추</summary>
    private void BtnRemoveSel_Click(object sender, RoutedEventArgs e) => RemoveSelected();

    /// <summary>Delete 키로 선택 삭제</summary>
    private void FileList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Delete) { RemoveSelected(); e.Handled = true; }
    }

    // 실행
    /// <summary>기능 스위치가 바뀌면 설정에 저장함</summary>
    private void Feature_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncingSwitches) return;   // 창이 뜨기 전이나 SyncFromSettings가 채우는 중에는 저장 안 함
        var s = App.Settings;
        s.EnableAutoColor = SwColor.IsChecked == true;
        s.EnableDecensor = SwDecensor.IsChecked == true;
        s.EnableTranslate = SwTranslate.IsChecked == true;
        try { s.Save(); }
        catch (Exception ex) { TxtStatus.Text = Loc.F($"설정 저장 실패: {ex.Message}"); return; }   // 디스크 가득·잠김: 스위치는 그대로 두고 알림 (다음 저장 때 같이 적힘)
        NoteSettingsApplyNextJob();
    }

    /// <summary>작업 중에 설정을 바꿨으면 다음 작업부터 적용된다고 알림</summary>
    private void NoteSettingsApplyNextJob()
    {
        if (_cts != null) TxtStatus.Text = Loc.T("바꾼 설정은 다음 작업부터다냥 — 도는 작업은 시작 때 설정 그대로다냥");
    }

    /// <summary>[시작] 단추: 켜진 기능으로 끝나지 않은 장을 작업함 (러너 실행, 진행 표시, 끝 집계)</summary>
    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0)
        {
            TxtStatus.Text = Loc.T("먼저 이미지를 올려 줘냥 (・ω・`)");
            return;
        }
        // 효과음 창을 여는 중이거나 그 흐름이 도는 중이면 시작하지 않음 (창이 도는 작업 위에 막힌 채 뜨지 않게)
        if (_sfxOpening || _sfxRunning) { TxtStatus.Text = _sfxFlowKinds ? Loc.T("효과음·글 창을 여는 중이다냥 — 닫은 뒤에 시작해 줘냥") : Loc.T("제목·글 창을 여는 중이다냥 — 닫은 뒤에 시작해 줘냥"); return; }
        if (_updating) { TxtStatus.Text = Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥"); return; }
        // 작업은 지금 설정의 사본으로 돎 (도는 중에 스위치를 바꿔도 남은 장에 안 먹게, 검열 제거의 검토·방식도 시작 때 값 그대로)
        // 표지 색 태그 캐시는 러너가 콜백으로 알려 주면 살아 있는 설정에 적음 (ColorRefTagsCached)
        var s = App.Settings.ShallowClone();
        s.TranslatedEditionDir = _editionDir;   // 이 실행에만 드는 값
        var pathSnapshot = s;   // 결과 경로도 같은 사본으로 (작업 중 출력 폴더를 바꿔도 시작 때 폴더에 씀)
        if (!s.EnableAutoColor && !s.EnableDecensor && !s.EnableTranslate)
        {
            TxtStatus.Text = Loc.T("켜진 기능이 없다냥 — 위 토글을 하나 이상 켜 줘냥");
            return;
        }
        // 옮긴 글이 채색에 뭉개져 같이 못 씀
        if (s.UsesTranslatedEdition && s.EnableAutoColor)
        {
            TxtStatus.Text = Loc.T("번역본에서 말풍선 가져오기는 채색과 같이 못 쓴다냥 — 채색을 끄고 다시 시작해 줘냥.");
            return;
        }

        // ComfyUI가 필요한 조합인데 미설치면 바로 안내
        bool needComfy = s.UsesComfy;   // 채색 · 재생성/커스텀 검열 제거 · 글자 자리 다시 그리기
        if (needComfy && !s.ComfyAvailable)
        {
            TxtStatus.Text = Loc.T("채색·재생성·커스텀·글자 자리 다시 그리기는 ComfyUI가 필요하다냥 — 설정 → 구성요소에서 설치해 줘냥");
            return;
        }

        // 멈췄다 재시작하면 이미 끝난 장(Done)은 건너뜀 ('검열 없음'으로 끝난 장도 포함)
        var pending = _rows.Where(r => !r.Done).ToList();
        int skipped = _rows.Count - pending.Count;
        if (pending.Count == 0)
        {
            // 전부 끝난 목록에서 다시 시작하면 전부 다시 돌리라는 뜻 (결과물을 덮어쓰니 한 번 물음)
            if (System.Windows.MessageBox.Show(Loc.F($"모든 장({_rows.Count}장)이 이미 완료됐다냥. 전부 다시 돌릴까냥?\n결과물과 저장된 마스크가 새 결과로 바뀐다냥."), Loc.T("다시 돌리기"),
                    System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes)
            {
                TxtStatus.Text = Loc.T("그대로 두었다냥");
                return;
            }
            foreach (var r in _rows)
            {
                r.Done = false; r.OutPath = null; r.Stage = Loc.T("대기"); r.Started = r.Failed = r.Untranslated = r.DecensorOnly = false; r.Percent = 0;
                if (r.ViewPath != r.Path) { r.ViewPath = r.Path; _ = LoadThumbAsync(r); }   // 실패·멈춘 장이 지난 결과를 이번 것처럼 보이지 않게
            }
            pending = _rows.ToList(); skipped = 0;
        }
        _cts = new CancellationTokenSource();
        var jobDone = _jobDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        BtnRun.IsEnabled = false;
        BtnStop.IsEnabled = true;
        HideSummary();   // 앞 작업의 요약
        var notes = new List<JobNote>();   // 이 작업의 기능마다 한 줄 (장 이야기는 끝에서 앞에 붙임)
        foreach (var r in pending)
        {
            (r.Error, r.Warning) = (null, null);
            // 지난 작업에서 실패한 장도 처음처럼 (이번에 차례가 안 오면 실패가 아니라 남은 장임)
            if (r.Failed) { r.Failed = r.Started = false; r.Stage = Loc.T("대기"); r.Percent = 0; }
        }
        RefreshEditedUi();   // 작업이 도는 동안에는 [고친 장 다시 렌더링]을 숨긴다
        TxtStatus.Text = skipped > 0 ? Loc.F($"완료된 {skipped}장은 건너뛰고 {pending.Count}장 작업 중이다냥...") : Loc.T("작업 중이다냥... (ฅ'ω'ฅ)");

        using var alive = LongWork.Start();   // 도는 동안 PC를 깨워 둠 (끝나면 finally에서 먼저 놓음)
        // 끝나면 쓰고 남은 메모리를 돌려줌 (MemoryTrim), 러너보다 먼저 선언해야 러너가 놓인 뒤에 모음
        using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();
        using var runner = new PipelineRunner(s);
        _runner = runner;
        // 원본 언어 자동은 목록 전체에서 가림 (이어서 하는 작업이 남은 쪽만으로 다시 가리지 않게)
        runner.SourceBook = _rows.Select(r => r.Path).ToList();
        // 새로 뽑은 표지 색 태그를 살아 있는 설정에 적음 (다음 작업이 안 뽑게), 표지가 바뀌었거나 태그가 있으면 그대로
        runner.ColorRefTagsCached = tags => Dispatcher.BeginInvoke(() =>
        {
            var live = App.Settings;
            if (live.ColorRefImage != s.ColorRefImage || live.ColorRefTags.Trim().Length > 0) return;
            live.ColorRefTags = tags;
            try { live.Save(); } catch { }
        });
        var files = pending.Select(r => r.Path).ToList();
        _jobFiles = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        _jobKeepsDecensorOnly = s.EnableTranslate && s.EnableDecensor;   // 두 단계: 멈추면 검열 제거만 된 결과가 남음
        _runPathSettings = pathSnapshot;
        _lastOutputDir = PipelineRunner.OutputDirFor(pathSnapshot, files[0]);

        var progress = new Progress<PageProgress>(p =>
        {
            // 전체 경로로 찾음 (이름만 보면 vol1의 01.jpg와 vol2의 01.jpg가 한 행에 겹침)
            var row = _rows.FirstOrDefault(r => string.Equals(r.Path, p.File, StringComparison.OrdinalIgnoreCase));
            if (row == null) return;
            row.Started = true; row.Failed = p.Error != null;
            if (p.Done) (row.Error, row.Warning) = (p.Error, p.Warning);
            if (p.Done) row.Untranslated = p.Error == null && p.TranslateFailed;
            row.DecensorOnly = p.Done && p.DecensorOnly;   // 다시 돌기 시작하면 내림 (이번 끝 줄이 정함 — 실패해도 검열 제거 결과가 남은 장 포함)
            row.Stage = p.Error != null ? Loc.F($"실패 — {p.Error}")
                      : p.ReviewSummary != null ? Loc.F($"검토 대기 (더블클릭해 고친다냥) · {p.ReviewSummary}")
                      : p.Stage;
            if (p.Percent >= 0) row.Percent = p.Percent;   // 경고 보고(-1)는 진행률을 안 건드림
            // 끝난 장은 바로 결과물로 (경로는 이 작업의 폴더로 고정), 검열 제거만 남은 장(멈춤·실패)도 그 결과물을 보이되 끝난 장으로는 안 셈 (다음 [시작]이 이어서 함)
            if (p.Done && (p.Error == null || p.DecensorOnly)) { row.Done = p.Error == null && !p.DecensorOnly; row.OutPath = PipelineRunner.OutputPathFor(pathSnapshot, row.Path); ShowResultFor(row); }
            alive.Report(pending.Average(r => r.Done || r.Failed ? 100 : r.Percent) / 100);
            RefreshWaitingUi();
        });

        runner.OnlyWaiting += only => Dispatcher.BeginInvoke(() => alive.Rest(only));   // 검토만 기다리는 동안은 절전에 들어도 됨
        // 페이지별 검토(DecensorReviewMode=PerPage): 감지된 장은 '검토 대기'로 남는다 — 더블클릭 → 결과 창 마스크 탭에서 고친 뒤 [검열 제거 시작](대기 중인 장 전부 진행, 창 닫힘)
        runner.PageWaiting += pg => Dispatcher.BeginInvoke(() =>
        {
            RefreshWaitingUi();   // 행 상태 글은 진행 보고(progress)가 쓴다 — 두 경로가 순서 없이 겹치지 않게
            TxtStatus.Text = Loc.T("검열이 감지된 장은 '검토 대기'다냥 — 더블클릭해 마스크를 고치고 진행하라냥");
            LongWork.CallUser();
        });

        // 검토 흐름(설정 DecensorReview): 러너가 1차(검열 감지 — 번역은 검열을 지운 뒤에 돈다)를 끝내면 UI 스레드에서 검토 창을 띄워 마스크를 고치게 한다
        runner.ReviewMasks = (pages, token) => Dispatcher.InvokeAsync(() =>
        {
            TxtStatus.Text = Loc.T("검열 마스크 검토 중이다냥 — 고친 뒤 [검열 제거 시작]을 누르라냥");
            LongWork.CallUser();
            var w = new MaskReviewWindow(pages) { Owner = this };
            alive.Rest(true);
            try { return w.ShowDialog() == true; }
            finally { alive.Rest(false); }
        }).Task;

        try
        {
            // 제목 자동 번역은 시작 때 한 번 로그인을 봄 (번역기가 보낼 제목을 원문 그대로 두는 것이 이 값에 달림), 바쁘거나 실패하면 이번 작업은 안 보냄, 로그인이 안 됐으면 작업 끝에 알림
            var titleGate = await TitleAutoAllowedAsync(s, _cts.Token);
            s.TitleAutoOn = titleGate == TitleGate.Send;
            await Task.Run(() => runner.RunAsync(files, progress, _cts.Token));
            RefreshResultViews();         // 목록 썸네일·미리보기를 결과물로
            var failed = _rows.Count(r => r.Failed);
            // 번역 실패로 검열 제거만 저장한 장은 '전부 완료'로 덮지 않음 (번역기가 막히면 모든 장이 이렇게 끝남)
            var untranslated = _rows.Count(r => r.Untranslated && !r.Failed);
            var done = failed == 0 && untranslated == 0
                ? Loc.F($"전부 완료다냥! 총 {_rows.Count}장 (ﾉ´ヮ`)ﾉ*:･ﾟ✧")
                : Loc.F($"완료 — 성공 {_rows.Count - failed}장 / 실패 {failed}장") + (untranslated > 0 ? Loc.F($" · 그 가운데 {untranslated}장은 번역에 실패해 검열 제거만 저장했다냥") : "");
            // 무료 돌려쓰기가 쓴 서비스·빠진 서비스
            if (runner.TranslatorNote is { } rotated) done += " · " + rotated;
            // 원본 언어가 자동이면 이번 작업이 가린 언어
            if (runner.SourceNote is { } sourceSeen) done += " · " + sourceSeen;
            TxtStatus.Text = done;
            // 화 전체 검수 (설정에서 켰을 때만): 끝난 장 전부를 한 화로 봄, [멈추기]로 그만두면 아래 catch로 감
            if (s.EnableTranslate && s.TranslateChapterReview && !s.UsesTranslatedEdition)   // 번역본 가져오기는 번역기 글이 없음
            {
                // 검수는 번역기 답을 몇 분 기다리니 먼저 러너를 놓음 (모델 메모리·VRAM, ComfyUI 사용이 풀림, 끝의 using이 또 놓아도 됨)
                runner.Dispose();
                _runner = null;
                work.Dispose();   // 번역·식자가 쓴 메모리도 지금 돌려줌 (답을 기다리는 동안 안 쥐게)
                JobNote note;
                try { note = await ChapterReviewAsync(_rows.Where(r => r.Done && !r.Failed).Select(OutPathOf).ToList(), s, _cts.Token); }
                catch (OperationCanceledException) { note = new(JobNoteKind.Info, Loc.T("화 전체 검수를 멈췄다냥 — 결과는 그대로다냥")); }   // 작업은 이미 끝났으니 '멈춤'으로 덮지 않음
                NekoManga.Core.Runtime.MemoryTrim.App.Request();   // 검수가 다시 식자하며 쓴 메모리 (위에서 이미 놓아 끝의 using은 안 모음)
                RefreshThumbsAfterReletter();
                ShowPreview(FileList.SelectedItem as FileRow);
                done += " · " + note.Text;
                TxtStatus.Text = done;
                notes.Add(note);
            }
            // 제목 자동 번역 (시작 때 로그인돼 있었을 때만): 끝난 쪽의 자동 후보를 그림으로 넣음, [멈추기]로 그만두면 알리기만 함 (작업 멈춤이 아님)
            if (s.TitleAutoOn)
            {
                // 답을 몇 분 기다리니 먼저 러너를 놓음 (화 전체 검수가 이미 놓았으면 그대로, 끝의 using이 또 놓아도 됨)
                if (_runner != null)
                {
                    runner.Dispose();
                    _runner = null;
                    work.Dispose();
                }
                if (await RunTitleAutoAsync(s, JobPages(), _cts.Token) is { } title)
                {
                    // 건너뛴 알림은 줄 앞에 (좁은 상태 줄에서 안 잘리게)
                    done = title.Skipped ? title.Note + " · " + done : done + " · " + title.Note;
                    TxtStatus.Text = done;
                    notes.Add(new(title.Look ? JobNoteKind.Look : JobNoteKind.Good, title.Note, title.Look ? JobNoteGo.Sounds : JobNoteGo.None));
                }
            }
            // 끝난 쪽의 제목 알림 (멈췄으면 안 셈) — 로그인이 안 돼 안 넣은 제목 후보·다른 언어로 들어가 있는 제목·그림 속 글
            if (!_cts.IsCancellationRequested)
                foreach (var note in await JobTitleNotesAsync(s, titleGate))
                {
                    done += " · " + note;
                    TxtStatus.Text = done;
                    notes.Add(new(JobNoteKind.Look, note, JobNoteGo.Sounds));
                }
        }
        catch (OperationCanceledException)
        {
            string end = Loc.T("멈췄다냥") + DecensorOnlyNote();
            TxtStatus.Text = end;
            // 진행 중이던 장이 '번역 중' 같은 상태로 안 남게 (끝난 장·검열 제거만 저장한 장은 그대로)
            foreach (var r in _rows)
                if (!r.Done && !r.Failed && !r.DecensorOnly && r.Started)
                    r.Stage = Loc.T("멈춤");
            // 끝난 쪽에서 고른 자동 제목이 원문으로 남았으면 그 수
            if (await UnsentTitlesNoteAsync(s) is { Length: > 0 } unsent) TxtStatus.Text = end + unsent;
        }
        catch (Exception ex)
        {
            string end = Loc.F($"오류: {ex.Message}") + DecensorOnlyNote();
            notes.Insert(0, new(JobNoteKind.Look, Loc.F($"오류: {ex.Message}")));
            TxtStatus.Text = end;
            // 작업 전체가 오류로 끝나면(엔진 안 뜸 등) 도는 중이던 행이 '엔진 깨우는 중 10%'로 안 남게
            foreach (var r in _rows)
                if (!r.Done && !r.Failed && !r.DecensorOnly && r.Started)
                { r.Stage = Loc.T("멈춤 — 오류로 작업이 끝났다냥"); r.Percent = 0; }
            // 끝난 쪽에서 고른 자동 제목이 원문으로 남았으면 그 수
            if (await UnsentTitlesNoteAsync(s) is { Length: > 0 } unsent) TxtStatus.Text = end + unsent;
        }
        finally
        {
            alive.Dispose();   // 아래의 경고 창을 닫을 때까지 PC를 깨워 두지 않게
            _cts = null;
            _runner = null;
            _runPathSettings = null;
            _jobFiles = null; _jobKeepsDecensorOnly = false;
            BtnRun.IsEnabled = true;
            BtnStop.IsEnabled = false;
            RefreshWaitingUi();
            RefreshEditedUi();   // 작업 도중 끝난 장의 마스크를 고쳐 둔 것이 있으면 이제 한꺼번에 돌릴 수 있다
            RefreshSfxLauncher();   // 번역이 새로 찾은 효과음 후보 수
            ShowSummary(RunnerNotes(runner).Concat(notes), pending);
            jobDone.TrySetResult();
        }
        // 제목 걸음의 경고는 작업을 다 끝낸 뒤에 보임 (멈췄거나 닫는 중이면 안 보임)
        ShowTitleWarnings();
    }

    /// <summary>멈춤·오류의 끝 줄 글에 붙일 꼬리: 끝나기 전에 멈춰 검열 제거만 저장한 장 수 (실패한 장은 빼고, 없으면 빈 글)</summary>
    private string DecensorOnlyNote()
    {
        int n = _rows.Count(r => r.DecensorOnly && !r.Failed);
        return n > 0 ? Loc.F($" · {n}장은 끝나기 전에 멈춰 검열 제거만 저장했다냥") : "";
    }

    // 작업 중에 닫기: 묻고, 멈춘 뒤 닫음
    // 프로세스만 끝내면 ComfyUI에 넣어 둔 생성이 끝까지 돌고, 서버 프롬프트는 [멈추기] 길에서만 거둠
    private TaskCompletionSource? _jobDone;   // 도는 작업([시작]·묶음 다시 렌더링)이 뒷정리까지 끝나면 완료된다
    private bool _closeAsking, _closeAfterStop;
    /// <summary>도는 작업의 장 (결과 창이 '작업 중인 장'을 알게), 작업이 없으면 null</summary>
    private HashSet<string>? _jobFiles;
    /// <summary>도는 작업이 멈추면 검열 제거만 된 결과가 남는지 ([시작]의 번역 + 검열 제거, 닫기 안내가 고름)</summary>
    private bool _jobKeepsDecensorOnly;

    /// <summary>작업([시작]·묶음 다시 렌더링)이 도는 중인가 — 설정 창의 [삭제]처럼 앱을 끝내는 길이 먼저 묻는다.</summary>
    internal bool IsJobRunning => _cts != null;

    /// <summary>작업이 도는 중이면 묻고, 멈춘 뒤 닫음</summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_cts == null || _closeAfterStop) { base.OnClosing(e); return; }
        e.Cancel = true;            // 첫 await 전에 해야 함 (그 뒤엔 창이 이미 닫힘)
        if (_closeAsking) return;   // 이미 묻는 중이거나 멈추는 중
        _closeAsking = true;
        try
        {
            // 번역 + 검열 제거 작업만 검열 제거만 된 결과를 남김 (묶음 다시 렌더링 등은 옛 안내)
            var question = _jobKeepsDecensorOnly
                ? Loc.T("작업이 도는 중이다냥. 멈추고 닫을까냥?\n\n끝난 장은 남고, 검열 제거까지 끝난 장은 검열 제거만 된 결과로 남는다냥. 남은 장은 다음에 이어서 할 수 있다냥.")
                : Loc.T("작업이 도는 중이다냥. 멈추고 닫을까냥?\n\n끝난 장은 남고, 남은 장은 다음에 이어서 할 수 있다냥.");
            var answer = System.Windows.MessageBox.Show(this, question, "NekoManga",
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
            if (_cts == null)
            {
                // 묻는 동안 작업이 끝났으면 멈출 것이 없음: 아직 닫기 요청 안이라 '예'면 그대로 닫히게 둠
                // 여기서 Close()를 또 부르면 닫히는 중의 창을 다시 닫는 것이라 WPF가 던짐
                if (answer == System.Windows.MessageBoxResult.Yes) { e.Cancel = false; base.OnClosing(e); }
                return;
            }
            if (answer != System.Windows.MessageBoxResult.Yes) return;
            var done = _jobDone?.Task;
            _cts.Cancel();
            TxtStatus.Text = Loc.T("멈추는 중이다냥 — 곧 닫힌다냥");
            IsEnabled = false;
            // 멈춤은 단계 경계에서 걸림 (돌기 시작한 추론은 끝까지 감), 15초 안에 안 끝나면 기다리지 않고 닫음
            // 이 await는 반드시 한 번 물러나므로 아래 Close()는 처음의 닫기 요청 밖에서 불림
            if (done != null) await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(15)));
            IsEnabled = true;   // 닫기가 안 돼도 꺼진 창으로 안 남게
            _closeAfterStop = true;
            Close();
        }
        finally
        {
            _closeAsking = false;
            ReleaseHeldSummary(closing: !e.Cancel || _closeAfterStop);
        }
    }

    /// <summary>[멈추기] 단추: 도는 작업을 취소함</summary>
    private void BtnStop_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    /// <summary>검토 대기 중인 장이 있을 때만 [대기 중 전부 진행] 버튼을 보인다.</summary>
    private void RefreshWaitingUi()
    {
        int n = _runner?.WaitingFiles.Count ?? 0;
        BtnProceedAll.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (n > 0) BtnProceedAll.Content = Loc.F($"대기 중 {n}장 전부 진행");
    }

    private void BtnProceedAll_Click(object sender, RoutedEventArgs e)
    {
        int n = _runner?.ConfirmAll() ?? 0;
        TxtStatus.Text = n > 0 ? Loc.F($"검토 대기 {n}장을 지금 마스크 그대로 검열 제거로 보냈다냥") : Loc.T("검토 대기 중인 장이 없다냥");
        RefreshWaitingUi();
    }

    private bool IsWaiting(string file) => _runner?.WaitingFiles.Contains(file, StringComparer.OrdinalIgnoreCase) == true;

    // ── 고친 장 모두 다시 렌더링 (2026-11-13 사용자 요청: "수정이 된 페이지들을 전체 한번에 다시 재랜더링", 끝나면 또 고쳐 반복) ──
    // 결과 창에서 끝난 장의 마스크를 고쳐 저장하면 사이드카에 표시(MaskSidecar.Pending)가 남는다. 그 장들만 검열 제거 → 식자를 다시 돌린다 —
    // ⚙ 설정의 검열 제거 방식 그대로(작업과 같게), 채색은 다시 하지 않는다(수정 창 결정 2026-11-11: 채색된 장은 채색된 그림 위에서 지운다).
    // 표시는 러너가 그 마스크로 결과물을 쓴 뒤에만 지우므로, 멈추거나 실패한 장은 다음에 다시 모인다.
    private int _editedGen;

    /// <summary>고친 마스크가 아직 결과물에 반영되지 않은 행들 — 행마다 사이드카 json을 읽으므로 백그라운드에서 찾는다.</summary>
    private async Task<List<(FileRow Row, string OutPath)>> FindEditedRowsAsync()
    {
        // 검열 제거만 남은 장은 빼고 셈: [시작]의 몫 (다시 렌더링하면 번역 없는 결과물이 '완료'로 남음)
        var slots = _rows.Where(r => !r.DecensorOnly).Select(r => (Row: r, OutPath: OutPathOf(r))).ToList();   // OutPathOf는 UI 스레드에서 불러야 함
        return await Task.Run(() => slots.Where(x => MaskSidecar.IsPendingFor(x.OutPath, x.Row.Path)).ToList());
    }

    /// <summary>고쳐 둔 장이 있고 작업이 돌지 않을 때만 [고친 N장 다시 렌더링] 버튼을 보이고, 그 행들에 ✎를 붙인다.
    /// 작업이 도는 동안에는 훑지 않는다(러너가 쓰는 사이드카를 읽다 잠깐이라도 쥐지 않게) — 끝나면 다시 센다.</summary>
    private async void RefreshEditedUi()
    {
        int gen = ++_editedGen;
        if (_cts != null) { BtnRerenderEdited.Visibility = Visibility.Collapsed; return; }
        HashSet<FileRow> edited;
        try { edited = (await FindEditedRowsAsync()).Select(x => x.Row).ToHashSet(); }
        catch { edited = []; }
        if (gen != _editedGen) return;   // 그사이 목록·작업 상태가 또 바뀌었다 — 그쪽 요청이 다시 센다
        foreach (var r in _rows) r.Edited = edited.Contains(r);
        BtnRerenderEdited.Visibility = edited.Count > 0 && _cts == null ? Visibility.Visible : Visibility.Collapsed;
        if (edited.Count > 0) BtnRerenderEdited.Content = Loc.F($"고친 {edited.Count}장 다시 렌더링");
    }

    private void BtnRerenderEdited_Click(object sender, RoutedEventArgs e) => _ = RerenderEditedAsync();

    /// <param name="handed">결과 창이 닫히며 넘겨 준 고친 장들 — 훑기가 못 읽은 장을 메운다.</param>
    private async Task RerenderEditedAsync(IReadOnlyList<(string Source, string OutPath)>? handed = null)
    {
        if (_cts != null) return;   // 작업이나 다른 묶음이 도는 중
        if (_updating) { TxtStatus.Text = Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥"); return; }
        var s = App.Settings.ShallowClone();   // 러너는 만들 때의 설정을 박제한다 — 전역 설정은 건드리지 않는다
        s.EnableAutoColor = false;             // 채색은 다시 하지 않는다 — 채색된 장은 Core가 base(채색 뒤·식자 전)에서 지운다(DecensorAndLetterOnly)
        s.EnableDecensor = true;
        if (s.DecensorMode is "ComfyRegen" or "ComfyCustom" && !s.ComfyAvailable)
        {
            TxtStatus.Text = Loc.T("재생성·커스텀은 ComfyUI가 필요하다냥 — 설정 → 구성요소에서 설치해 줘냥");
            RefreshEditedUi();   // 결과 창에서 방금 고친 장이 버튼·✎에 보이게
            return;
        }
        var cts = _cts = new CancellationTokenSource();   // 먼저 잡는다 — 아래에서 대상을 찾는 사이 [시작]이나 또 한 번의 클릭이 끼어들지 않게
        var jobDone = _jobDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runPathSettings = s;   // 도는 동안 설정 창에서 출력 폴더를 바꿔도 행의 결과 경로가 흔들리지 않게 ([시작]과 같다)
        ++_editedGen;
        BtnRun.IsEnabled = false;
        BtnStop.IsEnabled = true;
        BtnRerenderEdited.Visibility = Visibility.Collapsed;
        HideSummary();
        // 상태 글과 함께 플래그도 들었다 돌려놓는다 — 전에는 글로 가렸으니(Stage != "대기"·"실패"로 시작) 글이 바뀌면 판정도 같이 바뀌었다
        var before = new Dictionary<FileRow, (string Stage, double Percent, bool Started, bool Failed)>();
        var finished = new HashSet<FileRow>();
        // 끝나지 않은 장은 지난 결과물·상태 그대로 — 고친 마스크 표시가 남아 다시 누르면 이어서 한다
        int RestoreUnfinished()
        {
            int left = 0;
            foreach (var (row, was) in before)
                if (!finished.Contains(row)) { row.Stage = was.Stage; row.Percent = was.Percent; row.Started = was.Started; row.Failed = was.Failed; left++; }
            return left;
        }
        try
        {
            var edited = await FindEditedRowsAsync();
            if (handed is { Count: > 0 })
            {
                // 결과 창이 넘겨 준 장: 방금 저장한 사이드카를 백신·동기화가 잠깐 쥐고 있으면 위의 훑기가 못 읽어 그 장이 말없이 빠진다(2026-11-13 검수).
                // 읽어서 '표시 없음'이 확인된 장(그사이 다른 길로 반영됨)만 빼고 넣는다 — 못 읽은 장은 러너가 잠김을 기다렸다 읽고, 끝내 못 읽으면 그 장의 실패로 알린다
                var readable = await Task.Run(() => handed.Where(h => MaskSidecar.Load(h.OutPath) is not { Pending: false }).ToList());
                var have = edited.Select(x => x.Row).ToHashSet();
                foreach (var h in readable)
                    if (_rows.FirstOrDefault(r => string.Equals(r.Path, h.Source, StringComparison.OrdinalIgnoreCase)) is { DecensorOnly: false } row && have.Add(row))
                        edited.Add((row, h.OutPath));
                edited = [.. edited.OrderBy(x => _rows.IndexOf(x.Row))];
            }
            if (edited.Count == 0) { TxtStatus.Text = Loc.T("마스크를 고친 장이 없다냥"); return; }
            _jobFiles = new HashSet<string>(edited.Select(x => x.Row.Path), StringComparer.OrdinalIgnoreCase);   // 결과 창이 '작업 중인 장'을 알게
            // ✎는 여기서도 붙인다 — 결과 창 버튼으로 바로 온 장은 목록을 훑은 적이 없어 표시 없이 '다시 렌더링 대기'로 돌았다(2026-11-13 실제 흐름에서 봄)
            foreach (var (row, _) in edited)
            {
                before[row] = (row.Stage, row.Percent, row.Started, row.Failed);
                row.Stage = Loc.T("다시 렌더링 대기"); row.Started = true; row.Failed = false;   // 이제 '대기'도 '실패 — …'도 아닌 글이다
                row.Percent = 0; row.Edited = true;
            }
            TxtStatus.Text = Loc.F($"고친 {edited.Count}장 다시 렌더링 중이다냥... (검열 제거 + 식자)");   // 상태 줄은 기본 폭에서 앞 20자쯤만 보인다 — 중요한 말을 앞에

            using var alive = LongWork.Start();
            var progress = new Progress<PageProgress>(p =>
            {
                var hit = edited.FirstOrDefault(x => string.Equals(x.Row.Path, p.File, StringComparison.OrdinalIgnoreCase));
                if (hit.Row is not { } row) return;
                if (p.Error != null)
                {
                    row.Stage = Loc.F($"다시 렌더링 실패 — {p.Error} (지난 결과물은 그대로다냥)");
                    row.Percent = before[row].Percent;
                    finished.Add(row);
                    return;
                }
                row.Stage = p.Stage;
                if (p.Percent >= 0) row.Percent = p.Percent;   // 경고 보고(-1)는 진행률을 건드리지 않는다
                alive.Report(edited.Average(x => finished.Contains(x.Row) ? 100 : x.Row.Percent) / 100);
                if (p.Done)
                {
                    // 행의 Done은 건드리지 않는다 — '이번 [시작]이 끝낸 장'이라는 뜻이라, 지난 작업의 결과물을 고쳐 돌린 장을 Done으로 올리면 다음 [시작]이 그 장을 건너뛴다(낱장 [지우기]도 올리지 않는다)
                    row.Edited = false;
                    finished.Add(row);
                    ShowResultFor(row);
                }
            });

            using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();   // 끝나면 쓰고 남은 메모리를 돌려준다([시작]과 같다)
            using var runner = new PipelineRunner(s);
            var pages = edited.Select(x => (x.Row.Path, x.OutPath)).ToList();
            var options = new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true);
            var (done, failed) = await Task.Run(() => runner.RedoPagesAsync(pages, progress, cts.Token, options));
            TxtStatus.Text = failed == 0
                ? Loc.F($"고친 {done}장 다시 렌더링 완료다냥 — 더블클릭해 확인하라냥")
                : Loc.F($"다시 렌더링 — 성공 {done}장 / 실패 {failed}장 (실패한 장은 지난 결과물 그대로다냥)");
        }
        catch (OperationCanceledException)
        {
            int left = RestoreUnfinished();
            TxtStatus.Text = Loc.F($"멈췄다냥 — 남은 {left}장은 그대로다냥 ([고친 장 다시 렌더링]으로 이어서 한다냥)");
        }
        catch (Exception ex)
        {
            RestoreUnfinished();
            TxtStatus.Text = Loc.F($"오류: {ex.Message}");
        }
        finally
        {
            _cts = null;
            _runPathSettings = null;
            _jobFiles = null;
            BtnRun.IsEnabled = true;
            BtnStop.IsEnabled = false;
            RefreshWaitingUi();
            RefreshEditedUi();
            jobDone.TrySetResult();
        }
    }

    /// <summary>[결과 폴더] 단추: 출력 폴더(없으면 마지막 결과 폴더)를 탐색기로 엶</summary>
    private void BtnOpenOutput_Click(object sender, RoutedEventArgs e)
    {
        var dir = !string.IsNullOrWhiteSpace(App.Settings.OutputRoot) ? App.Settings.OutputRoot : _lastOutputDir;
        if (dir != null && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        else
            TxtStatus.Text = Loc.T("아직 결과물이 없다냥");
    }

    /// <summary>고른 원고의 결과 창을 엶 (결과 파일이 없으면 원본을 엶, 창에서 놓친 검열을 직접 지울 수 있음)</summary>
    /// <param name="row">열 행 (null이면 첫 행)</param>
    /// <param name="onRetouch">손질 탭부터 열지 (다시 그린 자리 고르기)</param>
    private void OpenResultFor(FileRow? row, bool onRetouch = false)
    {
        row ??= _rows.FirstOrDefault();
        if (row == null)
        {
            TxtStatus.Text = Loc.T("먼저 이미지를 올려 줘냥");
            return;
        }
        // 업데이트를 다 받으면 앱이 곧장 다시 시작되니 수정 창의 작업이 말없이 끊기지 않게 막음
        if (_updating) { TxtStatus.Text = Loc.T("업데이트를 받는 중이다냥 — 곧 앱이 다시 시작된다냥"); return; }
        // 화 전체 검수 중엔 열지 않음 (목록 더블클릭은 단추를 꺼도 여기로 옴, 창에서 고친 것과 검수의 고침이 서로 덮음)
        if (_chapterReviewing) { TxtStatus.Text = Loc.T("화 전체 검수 중이다냥 — 끝난 뒤에 열어 줘냥"); return; }
        // 검수 표를 적용하는 중에도 열지 않음 (창의 저장과 다시 식자가 같은 식자 정보·결과물을 씀)
        if (_sheetImporting) { TxtStatus.Text = Loc.T("검수 표를 적용하는 중이다냥 — 끝난 뒤에 열어 줘냥"); return; }
        // 제목 자동 번역 중에도 열지 않음 (창의 저장과 제목 결과가 쓰는 결과물·기록이 서로 덮음)
        if (_titleRunning) { TxtStatus.Text = Loc.T("제목 자동 번역 중이다냥 — 끝난 뒤에 열어 줘냥"); return; }
        // 효과음 번역 중에도 열지 않음 (창의 저장과 번역이 쓰는 결과물·기록이 서로 덮음)
        if (_sfxRunning || _sfxOpening) { TxtStatus.Text = _sfxFlowKinds ? Loc.T("효과음 번역 중이다냥 — 끝난 뒤에 열어 줘냥") : Loc.T("제목·글 번역 중이다냥 — 끝난 뒤에 열어 줘냥"); return; }

        // 창 안에서 ◀ ▶로 넘겨 보게 목록 전체를 넘김 (결과물 경로 = .neko 사이드카 위치도 함께)
        var pages = _rows.Select(r => new ResultWindow.PageRef(r.ViewPath, OutPathOf(r), r.Path)).ToList();
        var win = new ResultWindow(pages, Math.Max(0, _rows.IndexOf(row)),
            confirmPage: f => { var ok = _runner?.ConfirmPage(f) == true; if (ok) RefreshWaitingUi(); return ok; },
            isWaiting: IsWaiting,
            startOnMask: IsWaiting(row.Path),
            isDone: f => _rows.Any(r => r.Done && string.Equals(r.Path, f, StringComparison.OrdinalIgnoreCase)),
            confirmAll: () =>
            {
                int n = _runner?.ConfirmAll() ?? 0;
                RefreshWaitingUi();
                if (n > 0) TxtStatus.Text = Loc.F($"검열 제거를 시작했다냥 — {n}장 진행 중");
                return n;
            },
            isJobRunning: () => _cts != null,
            canRerenderEdited: true,
            inJob: f => _jobFiles?.Contains(f) == true,
            isPartial: f => _rows.Any(r => r.DecensorOnly && string.Equals(r.Path, f, StringComparison.OrdinalIgnoreCase))) { Owner = this, StartOnRetouch = onRetouch };
        win.ShowDialog();

        // 창에서 고친 내용이 목록에도 보이게 창이 저장하거나 다시 돌린 행만 결과물로 다시 읽음
        // (전 행을 읽으면 '대기' 행이 지난 세션 결과를 보이고 썸네일이 밀림)
        foreach (var r in _rows)
        {
            if (!win.ChangedSources.Contains(r.Path)) continue;
            var path = ResolveViewPath(r);
            if (path != r.ViewPath) r.ViewPath = path;
            _ = LoadThumbAsync(r);
        }
        ShowPreview(FileList.SelectedItem as FileRow ?? row);
        // 창에서 [고친 장 모두 다시 렌더링]을 눌렀으면 여기서 돌린다(창은 닫혔고 진행은 행이 보여 준다). 그냥 닫았으면 고쳐 둔 장 수만 버튼에 다시 센다
        if (win.RerenderEditedRequested) _ = RerenderEditedAsync(win.RerenderEditedPages);
        else RefreshEditedUi();
        RefreshSfxLauncher();   // 창에서 대사 블록을 고치면 숨던 효과음 후보가 달라짐
    }

    /// <summary>[결과 보기·수정] 단추</summary>
    private void BtnViewResult_Click(object sender, RoutedEventArgs e)
        => OpenResultFor(FileList.SelectedItem as FileRow);

    /// <summary>목록 더블클릭: 그 장의 결과 창을 엶</summary>
    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        => OpenResultFor(FileList.SelectedItem as FileRow);

    /// <summary>[설정] 단추: 설정 창을 열고, 닫으면 바뀐 설정을 스위치·배지에 반영함</summary>
    private void BtnSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    /// <summary>입력: 처음 보일 탭 (안 주면 첫 탭) / 기능: 설정 창을 열고, 닫으면 바뀐 설정을 스위치·배지에 반영함</summary>
    private void OpenSettings(int tab = 0)
    {
        var window = new SettingsWindow { Owner = this };
        window.SettingsTabs.SelectedIndex = tab;
        window.ShowDialog();
        RefreshSfxLauncher();   // 풍선 밖 효과음 방식이 바뀌었을 수 있음
        // 설정 창에서 토글·검열 모드·구성요소가 바뀌었을 수 있다
        var s = App.Settings;
        SwColor.IsChecked = s.EnableAutoColor;
        SwDecensor.IsChecked = s.EnableDecensor;
        SwTranslate.IsChecked = s.EnableTranslate;
        RefreshComfyBadges();
        RefreshGalleryButton();
        NoteSettingsApplyNextJob();
    }

    // 업데이트
    private bool _updating;   // 업데이트를 받는 중 (다 받으면 앱이 바로 다시 시작되므로 그사이 작업을 못 시작하게)
    /// <summary>새 버전이 있으면 [새 버전!] 단추를 보임</summary>
    private async Task CheckUpdateAsync()
    {
        try
        {
            _pendingUpdate = await _update.CheckAsync();
            if (_pendingUpdate != null)
            {
                BtnUpdate.Visibility = Visibility.Visible;
                var version = _pendingUpdate.TargetFullRelease.Version;
                UiText.Bind(BtnUpdate, System.Windows.Controls.ContentControl.ContentProperty, () => Loc.F($"🎀 v{version} 업데이트!"));
            }
        }
        catch { /* 오프라인 등은 무시 */ }
    }

    /// <summary>[새 버전!] 단추: 받아서 적용하고 앱을 다시 시작함 (작업 중이면 거절)</summary>
    private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate == null) return;
        // 적용하면 앱이 곧장 꺼졌다 켜져서 도는 작업이 말없이 끊기고 엔진의 생성은 끝까지 돎 (창 닫기와 같은 문제)
        if (_cts != null) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 업데이트는 끝난 뒤에 해 줘냥 (앱이 다시 시작된다냥)"); return; }
        BtnUpdate.IsEnabled = false;
        _updating = true;
        try
        {
            await _update.DownloadAndApplyAsync(_pendingUpdate,
                p => Dispatcher.Invoke(() => TxtStatus.Text = Loc.F($"업데이트 다운로드 {p}%")));
        }
        catch (Exception ex)
        {
            TxtStatus.Text = Loc.F($"업데이트 실패: {ex.Message}");
            BtnUpdate.IsEnabled = true;
        }
        finally { _updating = false; }
    }
}
