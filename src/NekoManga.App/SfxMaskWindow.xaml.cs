using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using NekoManga.Core;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using WinPoint = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using MouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Path = System.IO.Path;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using RadioButton = System.Windows.Controls.RadioButton;

namespace NekoManga.App;

/// <summary>보내기 전 가리기 창 — Codex로 보내는 쪽마다 가릴 곳을 칠하고 확인함 (Carrot ManualRedactionWorkspace)
/// 도구: 사각형(R)·브러시(B)·가림 지우개(E)·선택(V)·이동(H). 쪽마다 '이 페이지 확인'을 해야 [작업 재개]가 열림 (가림을 고치면 다시 미확인)
/// 가림은 설정 파일 곁의 저장소에 그림 지문과 함께 남고(고치던 것은 저절로), 원고 파일은 안 고침. 작업 모드의 DialogResult true면 Approved가 참
/// 여러 장 작업(다른 쪽에 복사·프리셋·이전 가림 가져오기)과 물음 창은 SfxMaskWindow.Dialogs.cs</summary>
public partial class SfxMaskWindow
{
    /// <summary>쪽 목록의 한 칸</summary>
    public sealed class PageRow : INotifyPropertyChanged
    {
        private BitmapSource? _thumb;
        private string _status = "", _problem = "";
        private double _cellWidth = 160;

        /// <summary>쪽 번호 (1부터)</summary>
        public required int Number { get; init; }
        public required string Source { get; init; }
        public string Label => $"{Number} · {Path.GetFileName(Source)}";
        /// <summary>쪽 크기 (원고 px, 읽기 전에는 0)</summary>
        public int W, H;
        /// <summary>읽은 때의 파일 지문, 읽기 전에는 null</summary>
        public string? Fingerprint;
        public bool Failed, Reviewed, Dirty;
        public IReadOnlyList<SfxMaskStroke> Strokes = [], AtOpen = [], ConfirmedAtOpen = [];
        public readonly List<IReadOnlyList<SfxMaskStroke>> Undo = [], Redo = [];
        /// <summary>이 쪽의 확대 (0 = 맞춤, 아니면 %), 안 본 쪽은 null</summary>
        public double? Zoom;
        public bool Loaded => Fingerprint != null && W > 0 && !Failed;

        public BitmapSource? Thumb { get => _thumb; set { _thumb = value; Changed(nameof(Thumb)); Changed(nameof(CellHeight)); } }
        public string Status { get => _status; set { _status = value; Changed(nameof(Status)); } }
        public string Problem { get => _problem; set { _problem = value; Changed(nameof(Problem)); } }
        public double CellWidth { get => _cellWidth; set { _cellWidth = value; Changed(nameof(CellWidth)); Changed(nameof(CellHeight)); } }
        public double CellHeight => W > 0 ? Math.Min(_cellWidth * 1.6, _cellWidth * H / W) : _cellWidth * 1.4;
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    }

    private enum Drag { None, Draw, Move, Resize, Pan }

    private const int DisplayMax = 2000, ThumbMax = 260, UndoDepth = 100;
    private const double HandleReach = 12;
    private static readonly SemaphoreSlim LoadGate = new(3);
    private static readonly Brush Accent = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D)), Veil = Frozen(Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));

    private readonly bool _job;
    private readonly string _storePath;
    private readonly SfxMaskStore _store;
    private readonly List<PageRow> _rows = [];
    private readonly ObservableCollection<PageRow> _view = [];
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly CancellationTokenSource _cts = new();
    private SfxMaskPrefs _prefs;
    private PageRow? _cur;
    private BitmapSource? _disp;              // 지금 쪽의 표시용 그림
    private int _shownGen;
    private int _selected = -1;               // 고른 획 (지금 쪽), 없으면 -1
    private Drag _drag;
    private WinPoint _dragFrom, _panFrom;     // 끌기 시작 (쪽 px) · 이동 시작 (화면 px)
    private double _panX, _panY;
    private List<SfxMaskPoint>? _drawing;     // 그리는 중인 획의 점
    private SfxMaskStroke? _dragStroke;       // 옮기거나 크기를 바꾸기 전의 획
    private bool _spacePan, _syncing, _busy, _done, _saveFailed, _closing;
    private List<(PageRow Row, IReadOnlyList<SfxMaskStroke> Before, bool Reviewed)>? _batchUndo;

    /// <summary>[작업 재개]로 확인한 쪽들 (원고 전체 경로 → 가림) — 작업 모드에서 DialogResult가 true일 때</summary>
    public IReadOnlyDictionary<string, SfxApprovedMask>? Approved { get; private set; }

    /// <param name="sources">가릴 곳을 볼 원고들 (작업이 보낼 쪽, 사전 편집이면 목록의 쪽)</param>
    /// <param name="job">작업 모드 — 모든 쪽을 확인해야 [작업 재개]가 열림. 아니면 사전 편집 (저장만)</param>
    /// <param name="storePath">저장소 파일, 없으면 설정 파일 곁</param>
    public SfxMaskWindow(IReadOnlyList<string> sources, bool job, string? storePath = null)
    {
        InitializeComponent();
        UiText.Apply(this);   // XAML에 적힌 글을 지금 화면 언어로 — 뜨기 전에
        _job = job;
        _storePath = storePath ?? SfxMaskStore.DefaultPath;
        try { _store = SfxMaskStore.Load(_storePath); }
        catch (Exception ex)
        {
            // 깨진 저장소는 덮지 않음 — 빈 것으로 보여 주되 저장을 막고 알림
            _store = new SfxMaskStore();
            _storeBroken = true;
            TxtNote.Text = ex.Message;
        }
        _prefs = _store.Prefs.Sane();
        for (int i = 0; i < sources.Count; i++) _rows.Add(new PageRow { Number = i + 1, Source = Path.GetFullPath(sources[i]), CellWidth = _prefs.ThumbnailSize });
        LstPages.ItemsSource = _view;
        _syncing = true;
        SldThumb.Value = _prefs.ThumbnailSize;
        (RbRound.IsChecked, RbSquare.IsChecked) = (_prefs.Shape != SfxMask.Square, _prefs.Shape == SfxMask.Square);
        foreach (var rb in new[] { RbRect, RbBrush, RbErase, RbSelect, RbPan }) rb.IsChecked = (string)rb.Tag == _prefs.Tool;
        TxtSize.Text = ((int)_prefs.Size).ToString();
        _syncing = false;
        if (!job)
        {
            // 사전 편집은 저장만 함 (보내기를 시작하지 않음)
            UiText.Bind(BtnDone, ContentProperty, () => Loc.T("저장 후 닫기"));
            UiText.Bind(BtnClose, ContentProperty, () => Loc.T("닫기"));
            Bar.Title = Title = Loc.T("가리기 사전 편집");
        }
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); Flush(); };
        RebuildView();
        foreach (var row in _rows) { RefreshRow(row); _ = LoadRowAsync(row); }
        Open(_rows.FirstOrDefault());
        Closed += (_, _) => { _saveTimer.Stop(); _cts.Cancel(); };
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private string ToolNow => _prefs.Tool;

    // ── 쪽 읽기·목록 ──

    /// <summary>쪽의 지문·크기·썸네일을 뒤에서 읽고 저장된 가림을 얹음</summary>
    private async Task LoadRowAsync(PageRow row)
    {
        try
        {
            await LoadGate.WaitAsync(_cts.Token);
            try
            {
                var (fp, w, h, thumb) = await Task.Run(() =>
                {
                    string f = SfxMaskStore.Fingerprint(row.Source);
                    using var img = ImgIo.Read(row.Source, ImreadModes.Color);
                    if (img.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(row.Source)}"));
                    return (f, img.Width, img.Height, ToBitmap(img, ThumbMax));
                }, _cts.Token);
                (row.Fingerprint, row.W, row.H, row.Thumb) = (fp, w, h, thumb);
                row.ConfirmedAtOpen = _store.StrokesFor(row.Source, fp, draft: false);
                row.Strokes = row.AtOpen = _store.StrokesFor(row.Source, fp, draft: true);
            }
            finally { LoadGate.Release(); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            row.Failed = true;
            row.Problem = Loc.T("미리보기 오류") + "\n" + ex.Message;
        }
        RefreshRow(row);
        if (row == _cur) ShowCurrent();
        UpdateState();
    }

    /// <summary>그림을 긴 변 한도로 줄인 비트맵</summary>
    private static BitmapSource ToBitmap(Mat img, int maxSide)
    {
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

    private void RefreshRow(PageRow row)
    {
        string state = row.Failed ? Loc.T("미리보기 오류") : row.Reviewed ? Loc.T("확인 완료") : Loc.T("미확인");
        row.Status = row.Strokes.Count > 0 ? state + " · " + Loc.T("가림 편집 있음") : state;
    }

    private string FilterNow => (CmbFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

    /// <summary>거르기 조건에 맞는 쪽으로 목록을 다시 채움 (고른 쪽은 남김)</summary>
    private void RebuildView()
    {
        string filter = FilterNow;
        var chosen = LstPages.SelectedItems.Cast<PageRow>().ToHashSet();
        _syncing = true;
        _view.Clear();
        foreach (var r in _rows)
            if (filter switch { "unreviewed" => !r.Reviewed, "reviewed" => r.Reviewed, "masked" => r.Strokes.Count > 0, "error" => r.Failed, _ => true })
                _view.Add(r);
        foreach (var r in _view.Where(chosen.Contains)) LstPages.SelectedItems.Add(r);
        _syncing = false;
        TxtEmptyFilter.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateState();
    }

    private void CmbFilter_Changed(object sender, SelectionChangedEventArgs e) { if (IsInitialized && !_syncing) RebuildView(); }

    private void SldThumb_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || !IsInitialized) return;
        _prefs = _prefs with { ThumbnailSize = (int)SldThumb.Value };
        foreach (var r in _rows) r.CellWidth = _prefs.ThumbnailSize;
        ScheduleSave();
    }

    private void LstPages_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        // 한 장만 고르면 그 쪽을 엶 — 여러 장을 고르는 중(Ctrl·Shift)에는 보던 쪽을 그대로 둠 (그 쪽의 가림을 고른 쪽들에 복사하게)
        if (LstPages.SelectedItems.Count == 1 && LstPages.SelectedItem is PageRow row && row != _cur) Open(row, select: false);
        UpdateState();
    }

    private void BtnSelectAll_Click(object sender, RoutedEventArgs e) { _syncing = true; LstPages.SelectAll(); _syncing = false; UpdateState(); }

    private void BtnSelectNone_Click(object sender, RoutedEventArgs e) { _syncing = true; LstPages.UnselectAll(); _syncing = false; UpdateState(); }

    /// <summary>여러 장 작업의 대상 — 고른 쪽들, 없으면 지금 쪽</summary>
    private List<PageRow> Targets()
    {
        var chosen = LstPages.SelectedItems.Cast<PageRow>().OrderBy(r => r.Number).ToList();
        return chosen.Count > 0 ? chosen : _cur != null ? [_cur] : [];
    }

    // ── 지금 쪽 ──

    /// <summary>그 쪽을 엶</summary>
    /// <param name="select">목록에서도 그 쪽 하나만 고름</param>
    private void Open(PageRow? row, bool select = true)
    {
        EndDrag();
        if (_cur != null) _cur.Zoom ??= 0;
        var previous = _cur;
        _cur = row;
        _selected = -1;
        if (row != null && row.Zoom == null && _prefs.KeepZoom && previous?.Zoom is { } z) row.Zoom = z;   // 확대율 유지
        if (select && row != null)
        {
            _syncing = true;
            LstPages.SelectedItems.Clear();
            if (_view.Contains(row)) { LstPages.SelectedItem = row; LstPages.ScrollIntoView(row); }
            _syncing = false;
        }
        ShowCurrent();
        UpdateState();
    }

    /// <summary>지금 쪽의 그림과 가림을 화면에 올림</summary>
    private async void ShowCurrent()
    {
        int gen = ++_shownGen;
        var row = _cur;
        _disp = null;
        ImgView.Source = ImgMask.Source = null;
        Overlay.Children.Clear();
        TxtPageNo.Text = row?.Number.ToString() ?? "";
        TxtPageTotal.Text = $"/ {_rows.Count}";
        TxtPageName.Text = row == null ? "" : Path.GetFileName(row.Source);
        ImageHost.Visibility = Visibility.Collapsed;
        if (row == null) { TxtCanvasNote.Text = ""; return; }
        if (row.Failed) { TxtCanvasNote.Text = row.Problem; return; }
        TxtCanvasNote.Text = Loc.T("불러오는 중…");
        if (!row.Loaded) return;   // 읽기가 끝나면 다시 부름
        try
        {
            var disp = await Task.Run(() =>
            {
                using var img = ImgIo.Read(row.Source, ImreadModes.Color);
                return img.Empty() ? null : ToBitmap(img, DisplayMax);
            });
            if (gen != _shownGen) return;
            if (disp == null) { TxtCanvasNote.Text = Loc.T("미리보기 오류"); return; }
            _disp = disp;
            ImgView.Source = disp;
            TxtCanvasNote.Text = "";
            ImageHost.Visibility = Visibility.Visible;
            ApplyZoom();
            RenderMask();
            UpdateState();
        }
        catch (Exception ex)
        {
            if (gen == _shownGen) TxtCanvasNote.Text = Loc.T("미리보기 오류") + "\n" + ex.Message;
        }
    }

    /// <summary>쪽 px → 화면 px 배율</summary>
    private double Factor()
    {
        if (_cur is not { W: > 0 } row) return 1;
        double zoom = row.Zoom ?? 0;
        if (zoom > 0) return zoom / 100;
        double fit = Math.Min((Scroller.ActualWidth - 44) / row.W, (Scroller.ActualHeight - 44) / row.H);
        return fit > 0 && double.IsFinite(fit) ? fit : 1;
    }

    private void ApplyZoom()
    {
        if (_cur is not { W: > 0 } row) return;
        double f = Factor();
        (ImageHost.Width, ImageHost.Height) = (Math.Max(1, row.W * f), Math.Max(1, row.H * f));
        (Overlay.Width, Overlay.Height) = (ImageHost.Width, ImageHost.Height);
        if (!TxtZoom.IsKeyboardFocused) TxtZoom.Text = ((int)Math.Round(f * 100)).ToString();
        DrawSelection();
    }

    private void SetZoom(double percent)
    {
        if (_cur == null) return;
        _cur.Zoom = percent <= 0 ? 0 : Math.Clamp(percent, 1, 800);
        ApplyZoom();
    }

    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e) { if ((_cur?.Zoom ?? 0) == 0) ApplyZoom(); }

    private void BtnFit_Click(object sender, RoutedEventArgs e) => SetZoom(0);

    private void BtnActual_Click(object sender, RoutedEventArgs e) => SetZoom(100);

    private void TxtZoom_Committed(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(TxtZoom.Text.Trim().TrimEnd('%'), out var z) && z >= 1) SetZoom(z);
        else ApplyZoom();
    }

    private void TxtSize_Committed(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(TxtSize.Text.Trim(), out var v)) SetBrushSize(v);
        else TxtSize.Text = ((int)_prefs.Size).ToString();
    }

    private void SetBrushSize(double size)
    {
        _prefs = _prefs with { Size = Math.Clamp(Math.Round(size), 1, 1000) };
        TxtSize.Text = ((int)_prefs.Size).ToString();
        ScheduleSave();
    }

    private void TxtPageNo_Committed(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TxtPageNo.Text.Trim(), out int n) && n >= 1 && n <= _rows.Count) Open(_rows[n - 1]);
        else TxtPageNo.Text = _cur?.Number.ToString() ?? "";
    }

    /// <summary>칸에서 Enter를 누르면 값을 받고 그림으로 돌아감 (Enter가 쪽 확인으로 새지 않게)</summary>
    private void Field_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Keyboard.ClearFocus();
        Focus();
    }

    private void Scroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        SetZoom(Factor() * 100 * (e.Delta > 0 ? 1.15 : 1 / 1.15));
        e.Handled = true;
    }

    /// <summary>지금 쪽의 가림을 흰 겹으로 그림 (보내질 모습 — 표시용 크기로)</summary>
    private void RenderMask()
    {
        if (_cur is not { Loaded: true } row || _disp == null) { ImgMask.Source = null; return; }
        if (row.Strokes.Count == 0) { ImgMask.Source = null; DrawSelection(); return; }
        int w = _disp.PixelWidth, h = _disp.PixelHeight;
        using var mask = SfxMask.Rasterize(w, h, SfxMask.Scaled(row.Strokes, row.W, w, h));
        using var bgra = new Mat(h, w, MatType.CV_8UC4, Scalar.All(0));
        bgra.SetTo(new Scalar(255, 255, 255, 235), mask);
        // 흰 원고 위에서도 보이게 가장자리에 빨간 테
        using var edge = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(3, 3));
        Cv2.MorphologyEx(mask, edge, MorphTypes.Gradient, kernel);
        bgra.SetTo(new Scalar(0x4D, 0x48, 0xE5, 255), edge);
        int stride = w * 4;
        var buf = new byte[stride * h];
        System.Runtime.InteropServices.Marshal.Copy(bgra.Data, buf, 0, buf.Length);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, buf, stride);
        bmp.Freeze();
        ImgMask.Source = bmp;
        DrawSelection();
    }

    /// <summary>고른 획의 테와 손잡이, 그리는 중인 획의 미리보기를 그림</summary>
    private void DrawSelection()
    {
        Overlay.Children.Clear();
        if (_cur is not { Loaded: true } row) return;
        double f = Factor();
        if (_selected >= 0 && _selected < row.Strokes.Count)
        {
            var s = row.Strokes[_selected];
            var (x1, y1, x2, y2) = SfxMask.Bounds(s);
            var frame = new Rectangle { Width = Math.Max(1, (x2 - x1) * f), Height = Math.Max(1, (y2 - y1) * f), Stroke = Accent, StrokeThickness = 2, StrokeDashArray = [3, 2] };
            Put(frame, x1 * f, y1 * f);
            if (s.Shape == SfxMask.Rectangle) Put(new Rectangle { Width = 10, Height = 10, Fill = Accent, Stroke = Brushes.White, StrokeThickness = 1 }, x2 * f - 5, y2 * f - 5);
        }
        if (_drag != Drag.Draw || _drawing == null || _drawing.Count == 0) return;
        bool erase = ToolNow == "erase";
        if (ToolNow == "rectangle")
        {
            var (a, b) = (_drawing[0], _drawing[^1]);
            Put(new Rectangle { Width = Math.Max(1, Math.Abs(a.X - b.X) * f), Height = Math.Max(1, Math.Abs(a.Y - b.Y) * f), Fill = Veil, Stroke = Accent, StrokeThickness = 1 },
                Math.Min(a.X, b.X) * f, Math.Min(a.Y, b.Y) * f);
            return;
        }
        // 붓: 굵은 선으로 (지우개는 빨간 반투명)
        var cap = _prefs.Shape == SfxMask.Square ? PenLineCap.Square : PenLineCap.Round;
        var line = new Polyline
        {
            Stroke = erase ? Accent : Veil, Opacity = erase ? 0.45 : 1, StrokeThickness = Math.Max(1, _prefs.Size * f),
            StrokeStartLineCap = cap, StrokeEndLineCap = cap, StrokeLineJoin = _prefs.Shape == SfxMask.Square ? PenLineJoin.Miter : PenLineJoin.Round,
        };
        foreach (var p in _drawing) line.Points.Add(new WinPoint(p.X * f, p.Y * f));
        if (_drawing.Count == 1) line.Points.Add(new WinPoint(_drawing[0].X * f + 0.01, _drawing[0].Y * f));
        Overlay.Children.Add(line);
    }

    private void Put(UIElement el, double x, double y)
    {
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        Overlay.Children.Add(el);
    }

    // ── 편집 ──

    /// <summary>지금 쪽의 가림을 바꿈 — 한 걸음으로 되돌릴 수 있고, 값이 달라지면 그 쪽은 다시 미확인</summary>
    private void Commit(PageRow row, IReadOnlyList<SfxMaskStroke> next, bool undoable = true)
    {
        if (row.Strokes.SequenceEqual(next)) return;
        if (undoable)
        {
            row.Undo.Add(row.Strokes);
            if (row.Undo.Count > UndoDepth) row.Undo.RemoveAt(0);
            row.Redo.Clear();
        }
        (row.Strokes, row.Reviewed, row.Dirty) = (next, false, true);
        // 여러 장 복사 뒤에 그 쪽을 고쳤으면 한꺼번에 되돌리기를 거둠 (되돌리면 방금 고친 것이 말없이 사라짐)
        if (_batchUndo != null && _batchUndo.Any(b => b.Row == row)) _batchUndo = null;
        RefreshRow(row);
        if (row == _cur) RenderMask();
        ScheduleSave();
        UpdateState();
    }

    private void BtnUndo_Click(object sender, RoutedEventArgs e) => Step(undo: true);

    private void BtnRedo_Click(object sender, RoutedEventArgs e) => Step(undo: false);

    /// <summary>지금 쪽의 실행 취소·다시 실행 (고름은 풂)</summary>
    private void Step(bool undo)
    {
        if (_cur is not { } row || _busy || _drag != Drag.None) return;
        var (from, to) = undo ? (row.Undo, row.Redo) : (row.Redo, row.Undo);
        if (from.Count == 0) return;
        var next = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(row.Strokes);
        _selected = -1;
        Commit(row, next, undoable: false);
        UpdateState();
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_cur is not { } row || _selected < 0 || _selected >= row.Strokes.Count || _busy || _drag != Drag.None) return;
        var next = row.Strokes.ToList();
        next.RemoveAt(_selected);
        _selected = -1;
        Commit(row, next);
    }

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsInitialized || sender is not RadioButton { Tag: string tool }) return;
        EndDrag();   // 도구를 바꾸면 하던 끌기는 그만둠
        _prefs = _prefs with { Tool = tool };
        if (tool != "select") _selected = -1;
        ImageHost.Cursor = tool == "pan" ? Cursors.Hand : tool == "select" ? Cursors.Arrow : Cursors.Cross;
        DrawSelection();
        ScheduleSave();
        UpdateState();
    }

    private void SetTool(string tool)
    {
        foreach (var rb in new[] { RbRect, RbBrush, RbErase, RbSelect, RbPan })
            if ((string)rb.Tag == tool) rb.IsChecked = true;
    }

    private void Shape_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncing || !IsInitialized) return;
        _prefs = _prefs with { Shape = RbSquare.IsChecked == true ? SfxMask.Square : SfxMask.Round };
        ScheduleSave();
    }

    // ── 마우스 ──

    /// <summary>화면 자리를 쪽 px로 (쪽 안으로)</summary>
    private SfxMaskPoint ToPage(WinPoint p)
    {
        double f = Factor();
        return new(Math.Clamp(p.X / f, 0, _cur?.W ?? 0), Math.Clamp(p.Y / f, 0, _cur?.H ?? 0));
    }

    private void Host_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_cur is not { Loaded: true } || _busy || _disp == null || _drag != Drag.None) return;   // 끄는 중의 다른 단추는 안 받음
        Focus();
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && (_spacePan || ToolNow == "pan")))
        {
            (_drag, _panFrom, _panX, _panY) = (Drag.Pan, e.GetPosition(Scroller), Scroller.HorizontalOffset, Scroller.VerticalOffset);
            ImageHost.CaptureMouse();
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left) return;
        if (StrokeDown(ToPage(e.GetPosition(ImageHost)))) ImageHost.CaptureMouse();
        e.Handled = true;
    }

    private void Host_MouseMove(object sender, MouseEventArgs e)
    {
        if (_drag == Drag.Pan)
        {
            var p = e.GetPosition(Scroller);
            Scroller.ScrollToHorizontalOffset(_panX - (p.X - _panFrom.X));
            Scroller.ScrollToVerticalOffset(_panY - (p.Y - _panFrom.Y));
            return;
        }
        if (_drag != Drag.None) StrokeMove(ToPage(e.GetPosition(ImageHost)));
    }

    private void Host_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == Drag.None) return;
        if (_drag == Drag.Pan) _drag = Drag.None;
        else StrokeUp();
        ImageHost.ReleaseMouseCapture();
    }

    private void Host_MouseLeave(object sender, MouseEventArgs e) { }

    private void Host_LostCapture(object sender, MouseEventArgs e) { if (_drag is Drag.Draw or Drag.Move or Drag.Resize) StrokeUp(); else _drag = Drag.None; }

    private void EndDrag()
    {
        // 놓기 전에 끊긴 옮기기·크기 바꾸기는 되돌림 (화면에만 반영해 둔 것이 그 쪽의 가림으로 남지 않게)
        if (_previewBase != null)
        {
            if (_cur != null) _cur.Strokes = _previewBase;
            _previewBase = null;
            RenderMask();
        }
        (_drag, _drawing, _dragStroke) = (Drag.None, null, null);
        if (ImageHost.IsMouseCaptured) ImageHost.ReleaseMouseCapture();
    }

    /// <summary>누름 — 도구에 따라 새 획을 시작하거나 획을 골라 옮기기·크기 바꾸기를 시작 (하네스도 부름)</summary>
    /// <param name="at">쪽 px</param>
    /// <returns>끌기가 시작됐으면 true</returns>
    private bool StrokeDown(SfxMaskPoint at)
    {
        if (_cur is not { Loaded: true } row || _busy) return false;
        _dragFrom = new WinPoint(at.X, at.Y);
        if (ToolNow == "select")
        {
            // 고른 사각형의 오른쪽 아래 손잡이가 먼저
            if (_selected >= 0 && _selected < row.Strokes.Count && row.Strokes[_selected] is { Shape: SfxMask.Rectangle } rect)
            {
                var (_, _, x2, y2) = SfxMask.Bounds(rect);
                double reach = HandleReach / Factor();
                if ((at.X - x2) * (at.X - x2) + (at.Y - y2) * (at.Y - y2) <= reach * reach)
                {
                    (_drag, _dragStroke) = (Drag.Resize, rect);
                    return true;
                }
            }
            _selected = SfxMask.HitTest(row.Strokes, at.X, at.Y);
            DrawSelection();
            UpdateState();
            if (_selected < 0) return false;
            (_drag, _dragStroke) = (Drag.Move, row.Strokes[_selected]);
            return true;
        }
        if (ToolNow is not ("rectangle" or "brush" or "erase") || row.Strokes.Count >= SfxMask.MaxStrokes) return false;
        (_drag, _drawing) = (Drag.Draw, [at]);
        DrawSelection();
        return true;
    }

    private void StrokeMove(SfxMaskPoint at)
    {
        if (_cur is not { } row) return;
        switch (_drag)
        {
            case Drag.Draw when _drawing != null:
                if (ToolNow == "rectangle") { if (_drawing.Count == 1) _drawing.Add(at); else _drawing[1] = at; }
                else if (_drawing.Count < SfxMask.MaxPoints) _drawing.Add(at);
                else _drawing[^1] = at;   // 한도를 넘으면 끝 점만 옮김
                DrawSelection();
                break;
            case Drag.Move when _dragStroke != null && _selected >= 0:
                Preview(row, SfxMask.Moved(_dragStroke, at.X - _dragFrom.X, at.Y - _dragFrom.Y, row.W, row.H));
                break;
            case Drag.Resize when _dragStroke != null && _selected >= 0:
                Preview(row, SfxMask.Resized(_dragStroke, at.X, at.Y, row.W, row.H));
                break;
        }
    }

    private IReadOnlyList<SfxMaskStroke>? _previewBase;   // 옮기기·크기 바꾸기 전의 획들

    /// <summary>옮기는 중인 획을 화면에만 반영 (놓을 때 한 걸음으로 확정)</summary>
    private void Preview(PageRow row, SfxMaskStroke moved)
    {
        _previewBase ??= row.Strokes;
        var next = _previewBase.ToList();
        next[_selected] = moved;
        row.Strokes = next;
        RenderMask();
    }

    private void StrokeUp()
    {
        if (_cur is not { } row) { EndDrag(); return; }
        if (_drag == Drag.Draw && _drawing is { Count: > 0 } pts)
        {
            SfxMaskStroke? stroke = null;
            if (ToolNow == "rectangle")
            {
                // 폭과 높이가 있어야 사각형
                if (pts.Count > 1 && pts[0].X != pts[^1].X && pts[0].Y != pts[^1].Y) stroke = new SfxMaskStroke(SfxMask.Rectangle, [pts[0], pts[^1]]);
            }
            else stroke = new SfxMaskStroke(_prefs.Shape, [.. pts], _prefs.Size, ToolNow == "erase" ? SfxMask.Restore : SfxMask.Hide);
            EndDrag();
            if (stroke != null) Commit(row, [.. row.Strokes, stroke]);
            else DrawSelection();
            return;
        }
        if (_drag is Drag.Move or Drag.Resize && _previewBase != null)
        {
            // 미리보기를 걷고 한 걸음으로 확정
            var done = row.Strokes;
            row.Strokes = _previewBase;
            _previewBase = null;
            EndDrag();
            Commit(row, done);
            RenderMask();
            return;
        }
        _previewBase = null;
        EndDrag();
    }

    // ── 확인·이동 ──

    private void BtnPrev_Click(object sender, RoutedEventArgs e) => Go(-1);

    private void BtnNext_Click(object sender, RoutedEventArgs e) => Go(+1);

    private void Go(int delta)
    {
        if (_cur == null || _busy || _drag != Drag.None) return;   // 끄는 중에는 쪽을 안 넘김
        int at = _cur.Number - 1 + delta;
        if (at >= 0 && at < _rows.Count) Open(_rows[at]);
    }

    private void BtnReview_Click(object sender, RoutedEventArgs e) => ReviewCurrent(advance: false);

    /// <summary>지금 쪽을 확인함 (그림이 보인 뒤에만)</summary>
    /// <param name="advance">다음 미확인 쪽으로 넘어감 (Enter)</param>
    private void ReviewCurrent(bool advance)
    {
        if (_cur is not { Loaded: true } row || _busy || _drag != Drag.None || _disp == null) return;
        if (!row.Reviewed)
        {
            row.Reviewed = true;
            RefreshRow(row);
        }
        if (advance && NextUnreviewed(row) is { } next) Open(next);
        else if (FilterNow != "all") RebuildView();
        UpdateState();
    }

    /// <summary>그 쪽 뒤의 첫 미확인 쪽 (끝까지 없으면 앞에서부터)</summary>
    private PageRow? NextUnreviewed(PageRow? after)
    {
        int start = after == null ? 0 : after.Number;
        return _rows.Skip(start).Concat(_rows.Take(start)).FirstOrDefault(r => !r.Reviewed && !r.Failed && r != after);
    }

    private void BtnNextUnreviewed_Click(object sender, RoutedEventArgs e) { if (NextUnreviewed(_cur) is { } next) Open(next); }

    private void BtnReviewSelected_Click(object sender, RoutedEventArgs e)
    {
        var targets = Targets().Where(r => r.Loaded && !r.Reviewed).ToList();
        if (targets.Count == 0 || _busy) return;
        if (targets.Count > 1 && !Ask(Loc.T("선택한 쪽 확인"), Loc.F($"선택한 {targets.Count}장을 지금 가리기 상태로 확인할까냥?\n· 열어 보지 않은 쪽도 확인으로 친다냥"), Loc.F($"선택 {targets.Count}장 확인"))) return;
        foreach (var r in targets) { r.Reviewed = true; RefreshRow(r); }
        if (FilterNow != "all") RebuildView();
        UpdateState();
    }

    // ── 저장 ──

    private void ScheduleSave()
    {
        if (_storeBroken) return;   // 깨진 저장소는 덮지 않음
        _saveTimer.Stop();
        _saveTimer.Start();
        TxtSaved.Text = Loc.T("초안 저장 중…");
    }

    /// <summary>고치던 가림과 창의 선택을 저장소에 씀</summary>
    /// <returns>썼으면 true</returns>
    private bool Flush()
    {
        if (_storeBroken) return false;
        try
        {
            foreach (var r in _rows.Where(r => r.Dirty && r.Loaded))
            {
                _store.SetDraft(r.Source, r.Fingerprint!, r.Strokes);
                r.Dirty = false;
            }
            _store.Prefs = _prefs;
            _store.Save(_storePath);
            (_saveFailed, TxtSaved.Text, BtnRetrySave.Visibility) = (false, Loc.T("초안 저장됨"), Visibility.Collapsed);
            return true;
        }
        catch (Exception ex)
        {
            (_saveFailed, TxtSaved.Text, BtnRetrySave.Visibility) = (true, Loc.T("저장 실패 · 편집 내용 유지"), Visibility.Visible);
            TxtSaved.ToolTip = ex.Message;
            foreach (var r in _rows.Where(r => r.Loaded && !r.Strokes.SequenceEqual(_store.StrokesFor(r.Source, r.Fingerprint!, draft: true)))) r.Dirty = true;
            return false;
        }
    }

    private void BtnRetrySave_Click(object sender, RoutedEventArgs e) => Flush();

    /// <summary>요약·단추를 지금 상태로 맞춤</summary>
    private void UpdateState()
    {
        int total = _rows.Count, reviewed = _rows.Count(r => r.Reviewed), failed = _rows.Count(r => r.Failed);
        TxtProgress.Text = failed > 0
            ? Loc.F($"검토 {reviewed}/{total} · 남음 {total - reviewed} · 불러오기 오류 {failed}장")
            : Loc.F($"검토 {reviewed}/{total} · 남음 {total - reviewed}");
        BtnNextUnreviewed.Visibility = total - reviewed - failed > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool idle = !_busy && _drag == Drag.None;
        // 작업 모드는 모든 쪽을 확인하고 못 읽은 쪽이 없어야 재개
        BtnDone.IsEnabled = idle && (!_job || (reviewed == total && failed == 0));
        var row = _cur;
        bool shown = row is { Loaded: true } && _disp != null;
        (BtnReview.Visibility, TxtReviewed.Visibility) = row?.Reviewed == true ? (Visibility.Collapsed, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);
        BtnReview.IsEnabled = idle && shown;
        BtnPrev.IsEnabled = idle && row is { Number: > 1 };
        BtnNext.IsEnabled = idle && row != null && row.Number < _rows.Count;
        BtnUndo.IsEnabled = idle && row is { Undo.Count: > 0 };
        BtnRedo.IsEnabled = idle && row is { Redo.Count: > 0 };
        BtnDelete.IsEnabled = idle && row != null && _selected >= 0 && _selected < row.Strokes.Count;
        BtnUndoBatch.Visibility = _batchUndo != null ? Visibility.Visible : Visibility.Collapsed;
        MnuPrevious.IsEnabled = idle && row is { Number: > 1 } && _rows[row.Number - 2] is { Loaded: true, Strokes.Count: > 0 };
        int chosen = LstPages.SelectedItems.Count;
        TxtSelection.Text = chosen > 0 ? Loc.F($"{chosen}장 선택") : "";
        BtnCopy.IsEnabled = idle && row is { Loaded: true, Strokes.Count: > 0 };
        BtnReviewSelected.IsEnabled = idle && Targets().Any(r => r.Loaded && !r.Reviewed);
        PnlTools.IsEnabled = !_busy;
    }

    // ── 글쇠 ──

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_busy || Keyboard.FocusedElement is TextBox) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Space) { _spacePan = true; e.Handled = true; return; }
        if (e.IsRepeat && key is not (Key.OemOpenBrackets or Key.OemCloseBrackets)) return;
        if (ctrl)
        {
            switch (key)
            {
                case Key.Z: Step(undo: true); break;
                case Key.Y: Step(undo: false); break;
                case Key.D0 or Key.NumPad0: SetZoom(0); break;
                case Key.D1 or Key.NumPad1: SetZoom(100); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        switch (key)
        {
            case Key.Enter: ReviewCurrent(advance: true); break;   // 확인하고 다음 미확인 쪽 — 끝 쪽에서도 보내지는 않음
            case Key.Delete: BtnDelete_Click(this, e); break;
            case Key.OemOpenBrackets: SetBrushSize(_prefs.Size - Math.Max(1, _prefs.Size * 0.1)); break;
            case Key.OemCloseBrackets: SetBrushSize(_prefs.Size + Math.Max(1, _prefs.Size * 0.1)); break;
            default:
                if (!_prefs.LetterShortcuts || key is < Key.A or > Key.Z) return;
                char c = (char)('a' + (key - Key.A));
                if (c == _prefs.PreviousKey[0]) Go(-1);
                else if (c == _prefs.NextKey[0]) Go(+1);
                else if (c == 'r') SetTool("rectangle");
                else if (c == 'b') SetTool("brush");
                else if (c == 'e') SetTool("erase");
                else if (c == 'v') SetTool("select");
                else if (c == 'h') SetTool("pan");
                else return;
                break;
        }
        e.Handled = true;
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) _spacePan = false;
    }
}
