using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NekoManga.Core;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using WinPoint = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Path = System.IO.Path;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace NekoManga.App;

/// <summary>효과음 창 — 화의 효과음 후보를 쪽마다 보고 이번 번역에 넣을 것을 고름 (Carrot SoundEffectReviewModal)
/// 상자를 누르면 고르고, 고른 상자를 다시 누르면 포함↔제외, Delete·Backspace·Esc로 지우고, 끌어 옮기고 손잡이로 크기를 바꾸고, 빈 곳을 끌어 새 상자를 그림
/// 편집은 초안(SfxReviewDraft)에만 있다가 [번역]·[검토 완료] 때 한 번에 저장됨. DialogResult true면 Commit·Options가 참</summary>
public partial class SfxReviewWindow
{
    /// <summary>쪽 목록의 한 줄</summary>
    public sealed class PageRow : INotifyPropertyChanged
    {
        private BitmapSource? _thumb;
        private string _countText = "";

        /// <summary>초안의 쪽 번호</summary>
        public required int Index { get; init; }
        public required string Name { get; init; }
        public required double RowOpacity { get; init; }
        public BitmapSource? Thumb { get => _thumb; set { _thumb = value; PropertyChanged?.Invoke(this, new(nameof(Thumb))); } }
        public string CountText { get => _countText; set { _countText = value; PropertyChanged?.Invoke(this, new(nameof(CountText))); } }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>끌기의 종류</summary>
    private enum Drag { None, Move, Resize, Draw }

    private static readonly Brush IncludedBrush = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D)), ExcludedBrush = Frozen(Color.FromRgb(0x8B, 0x8D, 0x98));
    private const double MoveSlop = 2;        // 이만큼(0~1000) 넘게 움직이면 누르기가 아니라 끌기
    private const double HandleReach = 12;    // 손잡이를 잡는 거리 (화면 px)
    private const int DisplayMax = 2400;      // 미리보기 그림의 긴 변 한도
    private static readonly SemaphoreSlim ThumbGate = new(3);

    private readonly SfxReviewDraft _draft;
    private readonly AppSettings _settings;
    private readonly Func<string?> _busyReason;
    private readonly ObservableCollection<PageRow> _rows = [];
    private readonly Dictionary<int, PageRow> _rowOf = [];
    private readonly Dictionary<int, PageRow> _rowCache = [];   // 한 번 지은 줄 (목록을 다시 추려도 썸네일을 새로 안 읽게)
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _cts = new();
    private int _page = -1;                   // 지금 쪽 (초안의 쪽 번호), 없으면 -1
    private string? _selected;                // 고른 상자
    private BitmapSource? _source, _result;   // 지금 쪽의 원고·결과물
    private int _shownGen;                    // 쪽 그림 읽기 번호 (늦게 온 옛 그림을 버림)
    private bool _loginChecked, _resetting, _syncing;
    private string? _loginProblem;
    private Drag _drag;
    private WinPoint _dragFrom;               // 끌기 시작 자리 (0~1000)
    private SfxBox? _dragBox;                 // 끌기 시작 때의 상자
    private int _handle = -1;                 // 잡은 손잡이 (0 = 왼쪽 위부터 시계 방향)
    private bool _wasSelected, _moved;
    private Rectangle? _preview;              // 새 상자 미리보기

    /// <summary>[번역]·[검토 완료]로 저장한 결과 (닫힌 뒤 DialogResult가 true일 때)</summary>
    public SfxCommit? Commit { get; private set; }

    /// <summary>고른 실행 선택</summary>
    public SfxRunOptions Options { get; private set; } = new(false);

    /// <param name="draft">화의 쪽들로 지은 초안</param>
    /// <param name="settings">살아 있는 설정 (기본값 저장에 씀)</param>
    /// <param name="busyReason">지금 번역을 시작할 수 없는 까닭 (도는 작업 등), 없으면 null — 열려 있는 동안 다시 물음</param>
    /// <param name="loginCheck">ChatGPT 로그인을 확인해 문제의 까닭을 돌려줌 (없으면 null)</param>
    public SfxReviewWindow(SfxReviewDraft draft, AppSettings settings, Func<string?> busyReason, Func<CancellationToken, Task<string?>> loginCheck)
    {
        InitializeComponent();
        UiText.Apply(this);   // XAML에 적힌 글을 지금 화면 언어로 — 뜨기 전에
        (_draft, _settings, _busyReason) = (draft, settings, busyReason);
        LstPages.ItemsSource = _rows;
        SwErase.IsChecked = settings.SfxEraseSourceDefault;
        RebuildRows();
        _poll.Tick += (_, _) => UpdateState();
        _poll.Start();
        Closed += (_, _) => { _poll.Stop(); _cts.Cancel(); };
        _ = CheckLoginAsync(loginCheck);
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>로그인을 뒤에서 확인해 [번역]을 풀거나 까닭을 보임</summary>
    private async Task CheckLoginAsync(Func<CancellationToken, Task<string?>> check)
    {
        try { _loginProblem = await check(_cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { _loginProblem = ex.Message; }
        _loginChecked = true;
        UpdateState();
    }

    // ── 쪽 목록 ──

    /// <summary>보이는 쪽을 다시 추림 — 후보가 있는 쪽만, '전체 페이지 표시'면 모든 쪽 (후보가 하나도 없으면 저절로 켬)</summary>
    private void RebuildRows()
    {
        if (_draft.CandidateCount == 0 && SwAllPages.IsChecked != true) SwAllPages.IsChecked = true;
        bool all = SwAllPages.IsChecked == true;
        _syncing = true;
        _rows.Clear();
        _rowOf.Clear();
        for (int i = 0; i < _draft.Pages.Count; i++)
        {
            var p = _draft.Pages[i];
            if (!all && !p.Boxes.Any(b => !b.Deleted)) continue;
            if (!_rowCache.TryGetValue(i, out var row))
            {
                row = _rowCache[i] = new PageRow { Index = i, Name = Path.GetFileName(p.Source), RowOpacity = p.Ready ? 1 : 0.5 };
                _ = LoadThumbAsync(row, p.Source);
            }
            _rows.Add(row);
            _rowOf[i] = row;
        }
        _syncing = false;
        foreach (var row in _rows) UpdateRow(row);
        // 지금 쪽이 목록에서 빠지면 첫 쪽으로
        var keep = _rowOf.GetValueOrDefault(_page) ?? _rows.FirstOrDefault();
        LstPages.SelectedItem = keep;
        if (keep == null) ShowPage(-1);
        else if (keep.Index != _page) ShowPage(keep.Index);
        UpdateState();
    }

    private void UpdateRow(PageRow row)
    {
        var p = _draft.Pages[row.Index];
        int total = p.Boxes.Count(b => !b.Deleted), selected = p.Boxes.Count(b => b is { Deleted: false, Included: true });
        row.CountText = p.Problem ?? (p.Ready ? Loc.F($"{total}개 중 {selected}개 포함") : Loc.T("먼저 번역해야 한다냥"));
    }

    private static async Task LoadThumbAsync(PageRow row, string source)
    {
        await ThumbGate.WaitAsync();
        try { row.Thumb = await Task.Run(() => ReadBitmap(source, 132)); }
        catch { /* 썸네일은 없어도 됨 */ }
        finally { ThumbGate.Release(); }
    }

    /// <summary>그림을 읽어 긴 변을 한도로 줄인 비트맵</summary>
    /// <returns>비트맵, 못 읽으면 null</returns>
    private static BitmapSource? ReadBitmap(string path, int maxSide)
    {
        if (!File.Exists(path)) return null;
        using var img = ImgIo.Read(path, ImreadModes.Color);
        if (img.Empty()) return null;
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(img.Width, img.Height));
        using var small = scale < 1 ? img.Resize(new OpenCvSharp.Size(Math.Max(1, (int)(img.Width * scale)), Math.Max(1, (int)(img.Height * scale))), interpolation: InterpolationFlags.Area) : img.Clone();
        using var bgra = new Mat();
        Cv2.CvtColor(small, bgra, ColorConversionCodes.BGR2BGRA);
        int stride = bgra.Width * 4;
        var buf = new byte[stride * bgra.Height];
        System.Runtime.InteropServices.Marshal.Copy(bgra.Data, buf, 0, buf.Length);
        var bmp = BitmapSource.Create(bgra.Width, bgra.Height, 96, 96, PixelFormats.Bgra32, null, buf, stride);
        bmp.Freeze();
        return bmp;
    }

    private void LstPages_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LstPages.SelectedItem is not PageRow row || row.Index == _page) return;
        ShowPage(row.Index);
    }

    /// <summary>그 쪽을 미리보기에 올림 (고른 상자는 풂)</summary>
    private async void ShowPage(int page)
    {
        EndDrag(cancel: true);
        _page = page;
        _selected = null;
        _source = _result = null;
        int gen = ++_shownGen;
        bool none = page < 0;
        TxtEmpty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        TxtNoPreview.Visibility = Visibility.Collapsed;
        ImageHost.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        ImgView.Source = null;
        TxtPageName.Text = none ? "" : Path.GetFileName(_draft.Pages[page].Source);
        DrawBoxes();
        if (none) return;
        var p = _draft.Pages[page];
        try
        {
            var source = await Task.Run(() => ReadBitmap(p.Source, DisplayMax));
            if (gen != _shownGen) return;
            _source = source;
            if (source == null)
            {
                // 그림을 못 읽은 쪽
                (TxtNoPreview.Text, TxtNoPreview.Visibility, ImageHost.Visibility) = (Loc.T("미리보기 실패"), Visibility.Visible, Visibility.Collapsed);
                return;
            }
            await ShowImageAsync(gen);
        }
        catch (Exception ex)
        {
            if (gen != _shownGen) return;
            (TxtNoPreview.Text, TxtNoPreview.Visibility, ImageHost.Visibility) = (Loc.T("미리보기 실패") + "\n" + ex.Message, Visibility.Visible, Visibility.Collapsed);
        }
    }

    /// <summary>원고나 결과물('번역문 표시')을 그림 자리에 넣고 상자를 다시 그림</summary>
    private async Task ShowImageAsync(int gen)
    {
        if (_page < 0 || _source == null) return;
        if (SwShowResult.IsChecked == true && _result == null)
        {
            var path = _draft.Pages[_page].OutPath;
            var result = await Task.Run(() => ReadBitmap(path, DisplayMax));
            if (gen != _shownGen) return;
            _result = result;
        }
        ImgView.Source = SwShowResult.IsChecked == true && _result != null ? _result : _source;
        FitImage();
    }

    /// <summary>그림을 보이는 자리에 꼭 맞게 넣음 (비율 유지)</summary>
    private void FitImage()
    {
        if (_source == null || Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        double scale = Math.Min(Viewport.ActualWidth / _source.PixelWidth, Viewport.ActualHeight / _source.PixelHeight);
        ImageHost.Width = Math.Max(1, _source.PixelWidth * scale);
        ImageHost.Height = Math.Max(1, _source.PixelHeight * scale);
        DrawBoxes();
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => FitImage();

    private async void SwShowResult_Click(object sender, RoutedEventArgs e)
    {
        try { await ShowImageAsync(_shownGen); }
        catch { ImgView.Source = _source; }   // 결과물을 못 읽으면 원고 그대로
    }

    private void SwAllPages_Click(object sender, RoutedEventArgs e) => RebuildRows();

    // ── 후보 상자 그리기 ──

    private IEnumerable<SfxDraftBox> Shown => _page < 0 ? [] : _draft.Pages[_page].Boxes.Where(b => !b.Deleted);

    private SfxDraftBox? BoxOf(string? id) => id == null ? null : Shown.FirstOrDefault(b => b.RegionId == id);

    /// <summary>지금 쪽의 후보 상자를 다시 그림 — 포함은 빨간 실선, 제외는 회색 점선, 고른 상자에는 테와 손잡이</summary>
    private void DrawBoxes()
    {
        Boxes.Children.Clear();
        _preview = null;
        double w = ImageHost.Width, h = ImageHost.Height;
        if (_page < 0 || double.IsNaN(w) || double.IsNaN(h)) return;
        foreach (var b in Shown.OrderBy(b => b.RegionId == _selected))   // 고른 상자를 맨 위에
        {
            bool picked = b.RegionId == _selected;
            var brush = b.Included ? IncludedBrush : ExcludedBrush;
            double x = b.Box.X * w / 1000, y = b.Box.Y * h / 1000, bw = Math.Max(1, b.Box.W * w / 1000), bh = Math.Max(1, b.Box.H * h / 1000);
            if (picked) Add(new Rectangle { Width = bw + 8, Height = bh + 8, Stroke = Brushes.White, StrokeThickness = 1 }, x - 4, y - 4);
            var rect = new Rectangle { Width = bw, Height = bh, Stroke = brush, StrokeThickness = 3, Opacity = b.Included || picked ? 1 : 0.72 };
            if (!b.Included) rect.StrokeDashArray = [2, 1.5];
            Add(rect, x, y);
            if (!picked) continue;
            foreach (var (hx, hy) in Handles(b.Box))
                Add(new Rectangle { Width = 9, Height = 9, Fill = brush, Stroke = Brushes.White, StrokeThickness = 1 }, hx * w / 1000 - 4.5, hy * h / 1000 - 4.5);
        }
    }

    private void Add(UIElement el, double x, double y)
    {
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        Boxes.Children.Add(el);
    }

    /// <summary>손잡이 여덟의 자리 (0~1000, 왼쪽 위부터 시계 방향)</summary>
    private static (double X, double Y)[] Handles(SfxBox b) =>
    [
        (b.X, b.Y), (b.X + b.W / 2, b.Y), (b.X + b.W, b.Y), (b.X + b.W, b.Y + b.H / 2),
        (b.X + b.W, b.Y + b.H), (b.X + b.W / 2, b.Y + b.H), (b.X, b.Y + b.H), (b.X, b.Y + b.H / 2),
    ];

    // ── 마우스: 고르기·옮기기·크기·새 상자 ──

    private bool _committing;

    private bool Busy => _resetting || _committing || _busyReason() != null;

    /// <summary>화면 자리를 쪽의 0~1000으로</summary>
    private WinPoint ToNorm(WinPoint p) =>
        new(Math.Clamp(p.X / Math.Max(1, ImageHost.ActualWidth) * 1000, 0, 1000), Math.Clamp(p.Y / Math.Max(1, ImageHost.ActualHeight) * 1000, 0, 1000));

    private void Host_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (BoxDown(ToNorm(e.GetPosition(ImageHost)))) ImageHost.CaptureMouse();
        e.Handled = true;
    }

    private void Host_MouseMove(object sender, MouseEventArgs e)
    {
        var at = ToNorm(e.GetPosition(ImageHost));
        if (_drag == Drag.None)
        {
            // 상자 위에서는 읽은 글을 알려 줌
            var over = Hit(at);
            ImageHost.ToolTip = over == null ? null : string.IsNullOrWhiteSpace(over.RecognizedText) ? Loc.T("읽기 불확실") : over.RecognizedText;
            return;
        }
        BoxMove(at);
    }

    private void Host_MouseUp(object sender, MouseButtonEventArgs e)
    {
        BoxUp();
        ImageHost.ReleaseMouseCapture();
    }

    private void Host_LostCapture(object sender, MouseEventArgs e) => EndDrag(cancel: _drag == Drag.Draw);

    /// <summary>그 자리의 상자 (고른 상자 먼저, 그다음 작은 상자부터)</summary>
    private SfxDraftBox? Hit(WinPoint at) =>
        Shown.Where(b => at.X >= b.Box.X && at.X <= b.Box.X + b.Box.W && at.Y >= b.Box.Y && at.Y <= b.Box.Y + b.Box.H)
            .OrderByDescending(b => b.RegionId == _selected).ThenBy(b => b.Box.W * b.Box.H).FirstOrDefault();

    /// <summary>누름 — 손잡이면 크기 바꾸기, 상자면 고르고 옮기기, 빈 곳이면 새 상자 그리기 (하네스도 부름)</summary>
    /// <param name="at">쪽의 0~1000 자리</param>
    /// <returns>끌기가 시작됐으면 true</returns>
    private bool BoxDown(WinPoint at)
    {
        if (_page < 0 || Busy || !_draft.Pages[_page].Ready) return false;
        _moved = false;
        if (BoxOf(_selected) is { } cur)
        {
            // 고른 상자의 손잡이가 먼저
            double rx = HandleReach / Math.Max(1, ImageHost.ActualWidth) * 1000, ry = HandleReach / Math.Max(1, ImageHost.ActualHeight) * 1000;
            var handles = Handles(cur.Box);
            for (int i = 0; i < handles.Length; i++)
                if (Math.Abs(at.X - handles[i].X) <= rx && Math.Abs(at.Y - handles[i].Y) <= ry)
                {
                    (_drag, _handle, _dragFrom, _dragBox) = (Drag.Resize, i, at, cur.Box);
                    return true;
                }
        }
        if (Hit(at) is { } hit)
        {
            _wasSelected = hit.RegionId == _selected;
            _selected = hit.RegionId;
            (_drag, _dragFrom, _dragBox) = (Drag.Move, at, hit.Box);
            DrawBoxes();
            return true;
        }
        // 빈 곳: 고름을 풀고 새 상자
        _selected = null;
        (_drag, _dragFrom, _dragBox) = (Drag.Draw, at, null);
        DrawBoxes();
        return true;
    }

    private void BoxMove(WinPoint at)
    {
        double dx = at.X - _dragFrom.X, dy = at.Y - _dragFrom.Y;
        if (Math.Abs(dx) > MoveSlop || Math.Abs(dy) > MoveSlop) _moved = true;
        switch (_drag)
        {
            case Drag.Move when _moved && _dragBox is { } b:
                // 상자를 쪽 안에서 옮김
                _draft.MoveBox(_page, _selected!, new SfxBox(Math.Clamp(b.X + dx, 0, 1000 - b.W), Math.Clamp(b.Y + dy, 0, 1000 - b.H), b.W, b.H));
                DrawBoxes();
                break;
            case Drag.Resize when _dragBox is { } b:
                _draft.MoveBox(_page, _selected!, Resized(b, _handle, at));
                DrawBoxes();
                break;
            case Drag.Draw:
                var r = Between(_dragFrom, at);
                if (_preview == null)
                {
                    _preview = new Rectangle { Stroke = IncludedBrush, StrokeThickness = 3, StrokeDashArray = [2, 1.5] };
                    Boxes.Children.Add(_preview);
                }
                double w = ImageHost.Width, h = ImageHost.Height;
                (_preview.Width, _preview.Height) = (Math.Max(1, r.W * w / 1000), Math.Max(1, r.H * h / 1000));
                Canvas.SetLeft(_preview, r.X * w / 1000);
                Canvas.SetTop(_preview, r.Y * h / 1000);
                _dragBox = r;
                break;
        }
    }

    private void BoxUp()
    {
        if (_drag == Drag.Move && !_moved && _wasSelected && _selected != null)
            _draft.Toggle(_page, _selected);   // 이미 고른 상자를 다시 누르면 포함↔제외
        else if (_drag == Drag.Draw && _dragBox is { } r && _draft.AddBox(_page, r) is { } id)
            _selected = id;
        EndDrag(cancel: false);
        AfterEdit();
    }

    private void EndDrag(bool cancel)
    {
        if (_drag == Drag.None) return;
        _drag = Drag.None;
        _handle = -1;
        _dragBox = null;
        if (cancel) DrawBoxes();
    }

    private static SfxBox Between(WinPoint a, WinPoint b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>손잡이를 그 자리로 끈 상자 (맞은편 변은 그대로)</summary>
    private static SfxBox Resized(SfxBox b, int handle, WinPoint at)
    {
        double l = b.X, t = b.Y, r = b.X + b.W, bt = b.Y + b.H;
        if (handle is 0 or 6 or 7) l = Math.Min(at.X, r - 1);
        if (handle is 2 or 3 or 4) r = Math.Max(at.X, l + 1);
        if (handle is 0 or 1 or 2) t = Math.Min(at.Y, bt - 1);
        if (handle is 4 or 5 or 6) bt = Math.Max(at.Y, t + 1);
        return new SfxBox(l, t, r - l, bt - t);
    }

    // ── 글쇠·단추 ──

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Delete or Key.Back or Key.Escape) || e.IsRepeat) return;
        if (_selected != null && !Busy)
        {
            // 고른 상자를 지움 (저장은 [번역]·[검토 완료] 때)
            _draft.Delete(_page, _selected);
            _selected = null;
            AfterEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !_resetting && !_committing)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    /// <summary>초안이 바뀐 뒤 — 목록·요약·상자를 맞춤</summary>
    private void AfterEdit()
    {
        bool all = SwAllPages.IsChecked == true;
        // 보이는 쪽이 달라졌으면 목록을 다시 추림 (후보가 다 없어진 쪽은 빠짐)
        if (_draft.CandidateCount == 0 && !all || _rows.Any(r => !all && !_draft.Pages[r.Index].Boxes.Any(b => !b.Deleted))) RebuildRows();
        else
        {
            foreach (var row in _rows) UpdateRow(row);
            DrawBoxes();
            UpdateState();
        }
    }

    /// <summary>요약·단추·막힌 까닭을 지금 상태로 맞춤</summary>
    private void UpdateState()
    {
        if (_committing) return;   // 저장이 뒤에서 초안을 고치는 중
        int total = _draft.CandidateCount, selected = _draft.SelectedCount;
        TxtSummary.Text = Loc.F($"{_rows.Count}개 페이지 · 후보 {total}개");
        TxtSelected.Text = Loc.F($"후보 {total}개 중 {selected}개 포함");
        BtnStart.Content = selected > 0 ? Loc.F($"선택한 효과음 {selected}개 번역") : Loc.T("검토 완료");
        string? busy = _busyReason();
        bool blocked = _resetting || busy != null;
        // 번역할 것이 있을 때만 로그인을 봄 ([검토 완료]는 Codex를 안 씀)
        string? login = selected == 0 ? null : !_loginChecked ? Loc.T("ChatGPT 로그인을 확인하는 중이다냥…") : _loginProblem;
        BtnStart.IsEnabled = !blocked && login == null && _draft.SendablePageCount > 0;
        BtnAll.IsEnabled = !blocked && total > selected;
        BtnNone.IsEnabled = !blocked && selected > 0;
        BtnReset.IsEnabled = !blocked && _draft.CanReset;
        BtnCancel.IsEnabled = !_resetting;
        PnlView.IsEnabled = !blocked;
        string? why = busy ?? login;
        (TxtBlocked.Text, TxtBlocked.Visibility) = (why ?? "", why == null ? Visibility.Collapsed : Visibility.Visible);
    }

    private void BtnAll_Click(object sender, RoutedEventArgs e) { _draft.SetAll(true); AfterEdit(); }

    private void BtnNone_Click(object sender, RoutedEventArgs e) { _draft.SetAll(false); AfterEdit(); }

    private void BtnReset_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        _resetting = true;
        ShowError(null);
        try
        {
            var restore = _draft.RestoreDismissed();
            if (!restore.Ok) ShowError(StaleText(restore.StalePages));
            _selected = null;
        }
        catch (Exception ex) { ShowError(Loc.T("효과음 후보를 되살리지 못했다냥 — 다시 해 줘냥: ") + ex.Message); }
        finally { _resetting = false; }
        RebuildRows();
        DrawBoxes();
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        UpdateState();
        if (!BtnStart.IsEnabled || _committing) return;
        ShowError(null);
        SfxCommit commit;
        // 쪽마다 기록을 읽고 쓰는 일은 뒤에서 (쪽이 많은 화에서 창이 멈추지 않게) — 그동안 편집·단추를 막음
        _committing = true;
        BtnStart.IsEnabled = BtnCancel.IsEnabled = BtnAll.IsEnabled = BtnNone.IsEnabled = BtnReset.IsEnabled = false;
        try { commit = await Task.Run(_draft.Commit); }
        catch (Exception ex)
        {
            _committing = false;
            UpdateState();
            ShowError(Loc.T("효과음 후보를 저장하지 못했다냥: ") + ex.Message);
            return;
        }
        _committing = false;
        UpdateState();
        if (!commit.Ok)
        {
            // 그사이 바뀐 쪽이 있으면 아무것도 저장하지 않고 창을 둠 (편집은 그대로)
            ShowError(StaleText(commit.StalePages));
            return;
        }
        bool erase = SwErase.IsChecked == true;
        if (ChkSaveDefault.IsChecked == true && _settings.SfxEraseSourceDefault != erase)
        {
            _settings.SfxEraseSourceDefault = erase;
            try { _settings.Save(); }
            catch { /* 기본값을 못 적어도 번역은 함 */ }
        }
        (Commit, Options) = (commit, new SfxRunOptions(erase, Image: RbImage.IsChecked == true, CodexErase: RbImage.IsChecked == true));
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private string StaleText(IReadOnlyList<int> pages) =>
        Loc.F($"{string.Join(", ", pages.Select(i => Path.GetFileName(_draft.Pages[i].Source)))}: 효과음 후보가 바뀌었다냥 — 효과음 창을 다시 열어 줘냥.");

    private void ShowError(string? text) =>
        (TxtError.Text, TxtError.Visibility) = (text ?? "", text == null ? Visibility.Collapsed : Visibility.Visible);
}
