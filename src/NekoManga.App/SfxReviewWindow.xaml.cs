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
using MessageBox = System.Windows.MessageBox;
using WinRect = System.Windows.Rect;
using WinSize = System.Windows.Size;

namespace NekoManga.App;

/// <summary>효과음·글 창 — 화의 효과음·제목·그림 속 글 후보를 쪽마다 보고 이번 번역에 넣을 것을 고름 (Carrot SoundEffectReviewModal)
/// 상자 테는 종류 색, 꼬리표를 누르면 종류가 바뀌고 그 상자가 골라짐. 칩으로 한 종류만 보고, 끝난 글은 원문으로 되돌릴 수 있음
/// 상자를 누르면 고르고, 고른 상자를 다시 누르면 포함↔제외, Delete·Backspace·Esc로 지우고, 끌어 옮기고 손잡이로 크기를 바꾸고, 빈 곳을 끌어 새 상자를 그림
/// 편집은 초안(SfxReviewDraft)에만 있다가 [번역]·[검토 완료] 때 한 번에 저장됨 (되돌리기는 곧바로 씀). DialogResult true면 Commit·Options가 참</summary>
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

    /// <summary>칩 — 보이는 종류 (모두·효과음·제목과 그림 속 글)</summary>
    private enum Chip { All, Sfx, Text }

    // 종류 색 (효과음 빨강·제목 보라·그림 속 글 파랑), 뺀 것 회색, 끝난 글의 꼬리표 초록
    private static readonly Brush SfxBrush = Frozen(Color.FromRgb(0xE5, 0x48, 0x4D)), TitleBrush = Frozen(Color.FromRgb(0x8E, 0x4E, 0xC6)), ArtBrush = Frozen(Color.FromRgb(0x3E, 0x63, 0xDD)),
        ExcludedBrush = Frozen(Color.FromRgb(0x8B, 0x8D, 0x98)), DoneBrush = Frozen(Color.FromRgb(0x30, 0xA4, 0x6C));
    private const double MoveSlop = 2;        // 이만큼(0~1000) 넘게 움직이면 누르기가 아니라 끌기
    private const double HandleReach = 12;    // 손잡이를 잡는 거리 (화면 px)
    private const int DisplayMax = 2400;      // 미리보기 그림의 긴 변 한도
    private const int BusyRecheckEvery = 5;   // 다른 Codex 일에 막힌 로그인을 다시 확인하는 Poll 간격 (번)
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
    private bool _loginChecked, _resetting, _syncing, _reverting;
    private bool _loginBusy, _loginReading;   // 로그인 확인이 다른 Codex 일에 막혔는지·확인이 도는 중인지
    private int _busyTicks;                   // 로그인 확인이 막힌 동안의 Poll 수
    private string? _loginProblem;
    private readonly Func<CancellationToken, Task<string?>> _loginCheck;
    private Drag _drag;
    private WinPoint _dragFrom;               // 끌기 시작 자리 (0~1000)
    private SfxBox? _dragBox;                 // 끌기 시작 때의 상자
    private int _handle = -1;                 // 잡은 손잡이 (0 = 왼쪽 위부터 시계 방향)
    private bool _wasSelected, _moved;
    private Rectangle? _preview;              // 새 상자 미리보기
    private readonly bool _sfxKinds;          // 효과음 후보도 보는 창 (Review)
    private Chip _chip;                       // 고른 칩
    private readonly List<(string Id, WinRect Area)> _tags = [];   // 그린 꼬리표 자리 (0~1000, 그린 차례)

    /// <summary>[번역]·[검토 완료]로 저장한 결과 (닫힌 뒤 DialogResult가 true일 때)</summary>
    public SfxCommit? Commit { get; private set; }

    /// <summary>고른 실행 선택</summary>
    public SfxRunOptions Options { get; private set; } = new(false);

    /// <summary>창에서 결과물을 바꿨는지 (원문으로 되돌림) — 메인 창이 썸네일·미리보기를 다시 읽음</summary>
    public bool ChangedResults { get; private set; }

    /// <param name="draft">화의 쪽들로 지은 초안</param>
    /// <param name="sfxKinds">효과음 후보도 보는 창인지 (효과음 방식이 Review — 초안을 지은 값과 같게), 아니면 효과음 칩·범례를 숨김</param>
    /// <param name="settings">살아 있는 설정 (기본값 저장에 씀)</param>
    /// <param name="busyReason">지금 번역을 시작할 수 없는 까닭 (도는 작업 등), 없으면 null — 열려 있는 동안 다시 물음</param>
    /// <param name="loginCheck">ChatGPT 로그인을 확인해 문제의 까닭을 돌려줌 (없으면 null)</param>
    public SfxReviewWindow(SfxReviewDraft draft, bool sfxKinds, AppSettings settings, Func<string?> busyReason, Func<CancellationToken, Task<string?>> loginCheck)
    {
        InitializeComponent();
        UiText.Apply(this);   // XAML에 적힌 글을 지금 화면 언어로 — 뜨기 전에
        (_draft, _sfxKinds, _settings, _busyReason) = (draft, sfxKinds, settings, busyReason);
        // 효과음을 안 보는 창은 이름도 제목·글만 (다른 방식의 런처와 같게)
        if (!sfxKinds) Title = BarTitle.Title = Loc.T("제목·글 번역 실행");
        // 범례 칸은 상자 붓 그대로, 효과음 칩·범례는 Review 창에만
        Swatch(LegSfx, SfxBrush);
        Swatch(LegTitle, TitleBrush);
        Swatch(LegArt, ArtBrush);
        Swatch(LegOff, ExcludedBrush);
        PnlLegSfx.Visibility = ChipSfx.Visibility = sfxKinds ? Visibility.Visible : Visibility.Collapsed;
        foreach (var chip in new[] { ChipAll, ChipSfx, ChipText }) chip.Checked += Chip_Checked;
        LstPages.ItemsSource = _rows;
        TxtTranslation.MaxLength = TextUserTranslation.MaxChars;
        // 효과음을 안 보는 창은 자동 걸음과 같은 그림 + 원문 지우기로 시작 (효과음 기본값을 안 따르니 기본값 저장도 숨김), Review 창은 효과음 기본값 그대로
        if (!sfxKinds) (RbImage.IsChecked, SwErase.IsChecked, ChkSaveDefault.Visibility) = (true, true, Visibility.Collapsed);
        else SwErase.IsChecked = settings.SfxEraseSourceDefault;
        RebuildRows();
        _poll.Tick += (_, _) => Poll();
        _poll.Start();
        // 되돌리기·저장이 파일을 쓰는 동안은 안 닫힘 (메인 창이 그 뒤에 결과를 읽음)
        Closing += (_, e) => { if (_reverting || _committing) e.Cancel = true; };
        Closed += (_, _) => { _poll.Stop(); _cts.Cancel(); };
        _loginCheck = loginCheck;
        _ = CheckLoginAsync();
    }

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>범례 칸을 그 붓으로 칠함 (테 + 옅은 바탕)</summary>
    private static void Swatch(Border b, Brush brush)
    {
        var c = ((SolidColorBrush)brush).Color;
        b.BorderBrush = brush;
        b.Background = Frozen(Color.FromArgb(0x30, c.R, c.G, c.B));
    }

    /// <summary>로그인을 뒤에서 확인해 [번역]을 풀거나 까닭을 보임 — 다른 Codex 일이 쥐었으면 그 표시를 남김 (그 일이 끝나면 다시 확인)</summary>
    private async Task CheckLoginAsync()
    {
        _loginReading = true;
        try { (_loginProblem, _loginBusy) = (await _loginCheck(_cts.Token), false); }
        catch (OperationCanceledException) { return; }
        catch (NekoManga.Core.Codex.CodexBusyException ex) { (_loginProblem, _loginBusy) = (ex.Message, true); }
        catch (Exception ex) { (_loginProblem, _loginBusy) = (ex.Message, false); }
        finally { _loginReading = false; }
        _loginChecked = true;
        UpdateState();
    }

    /// <summary>주기마다 — 로그인 확인이 다른 Codex 일에 막혔으면 그 일이 끝난 뒤 다시 확인하고, 상태를 맞춤</summary>
    private void Poll()
    {
        // 바쁨이 풀릴 때까지는 까닭 글을 그대로 둠 (다시 확인하는 동안 글이 깜박이지 않게) — 다른 NekoManga가 쥔 바쁨은 이 앱이 못 보니 몇 번에 한 번만 다시 확인
        if (_loginBusy && !_loginReading && ++_busyTicks % BusyRecheckEvery == 0 && _busyReason() == null && !NekoManga.Core.Codex.CodexGate.Busy) _ = CheckLoginAsync();
        UpdateState();
    }

    // ── 쪽 목록 ──

    /// <summary>입력: 초안의 쪽 번호 / 기능: 그 쪽을 먼저 보임 (목록에 없으면 모든 쪽 보기를 켬) — 뜨기 전에 부름</summary>
    internal void StartAt(int page)
    {
        if (page < 0 || page >= _draft.Pages.Count) return;
        if (!_rowOf.ContainsKey(page)) { SwAllPages.IsChecked = true; RebuildRows(); }
        if (_rowOf.TryGetValue(page, out var row)) LstPages.SelectedItem = row;
    }

    /// <summary>보이는 쪽을 다시 추림 — 상자(효과음·글, 끝난 글 포함)가 있는 쪽만, '전체 페이지 표시'면 모든 쪽 (상자가 하나도 없으면 저절로 켬)</summary>
    private void RebuildRows()
    {
        if (!AnyBox && SwAllPages.IsChecked != true) SwAllPages.IsChecked = true;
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
        row.CountText = p.Problem ?? (p.Ready ? KindCounts(row.Index) : Loc.T("먼저 번역해야 한다냥"));
    }

    /// <summary>입력: 쪽 번호 / 반환: 종류별 상자 수 ('효과음 2 · 제목 1 ✓ · 글 1' — 다 끝난 종류에 ✓), 상자가 없으면 '후보 없음'</summary>
    private string KindCounts(int page)
    {
        var boxes = _draft.Pages[page].Boxes;
        var parts = new List<string>();
        foreach (var kind in new[] { SfxKind.Sfx, TextKind.Title, TextKind.Art })
        {
            int n = _draft.CountOf(page, kind);
            if (n == 0) continue;
            string part = kind switch { SfxKind.Sfx => Loc.F($"효과음 {n}"), TextKind.Title => Loc.F($"제목 {n}"), _ => Loc.F($"글 {n}") };
            // 그 종류가 다 끝났으면 ✓
            parts.Add(boxes.Where(b => !b.Deleted && b.Kind == kind).All(b => b.Done) ? part + " ✓" : part);
        }
        return parts.Count == 0 ? Loc.T("후보 없음") : string.Join(" · ", parts);
    }

    /// <summary>화에 지우지 않은 상자(효과음·글, 끝난 글 포함)가 있는지</summary>
    private bool AnyBox => _draft.Pages.Any(p => p.Boxes.Any(b => !b.Deleted));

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

    /// <summary>지금 쪽에서 보이는 상자 — 지우지 않았고 칩이 보이는 종류</summary>
    private IEnumerable<SfxDraftBox> Shown => _page < 0 ? [] : _draft.Pages[_page].Boxes.Where(b => !b.Deleted && InChip(b));

    private SfxDraftBox? BoxOf(string? id) => id == null ? null : Shown.FirstOrDefault(b => b.RegionId == id);

    /// <summary>지금 쪽의 보이는 상자와 꼬리표를 다시 그림 — 테는 종류 색(뺀 것은 회색 점선, 이번에 안 보낼 끝난 글은 흐리게), 고른 상자에는 테와 손잡이</summary>
    private void DrawBoxes()
    {
        SyncTranslation();
        Boxes.Children.Clear();
        _tags.Clear();
        _preview = null;
        double w = ImageHost.Width, h = ImageHost.Height;
        if (_page < 0 || double.IsNaN(w) || double.IsNaN(h)) return;
        foreach (var b in Shown.OrderBy(b => b.RegionId == _selected))   // 고른 상자를 맨 위에
        {
            bool picked = b.RegionId == _selected;
            var brush = BoxBrush(b);
            double x = b.Box.X * w / 1000, y = b.Box.Y * h / 1000, bw = Math.Max(1, b.Box.W * w / 1000), bh = Math.Max(1, b.Box.H * h / 1000);
            if (picked) Add(new Rectangle { Width = bw + 8, Height = bh + 8, Stroke = Brushes.White, StrokeThickness = 1 }, x - 4, y - 4);
            // 이름표(Tag)는 후보 id (하네스가 봄)
            var rect = new Rectangle { Width = bw, Height = bh, Stroke = brush, StrokeThickness = 3, Opacity = b.Included || picked ? 1 : 0.72, Tag = b.RegionId };
            // 뺀 후보만 점선 (끝난 글은 안 골라도 실선)
            if (!b.Included && !b.Done) rect.StrokeDashArray = [2, 1.5];
            Add(rect, x, y);
            AddTag(b, x, y, w, h);
            if (!picked) continue;
            foreach (var (hx, hy) in Handles(b.Box))
                Add(new Rectangle { Width = 9, Height = 9, Fill = brush, Stroke = Brushes.White, StrokeThickness = 1 }, hx * w / 1000 - 4.5, hy * h / 1000 - 4.5);
        }
    }

    /// <summary>상자의 꼬리표를 그리고 그 자리(0~1000)를 적어 둠 — 상자 왼쪽 위 바로 위, 쪽 위 끝이면 상자 안쪽 위 (쪽 오른쪽 끝을 안 넘게)</summary>
    /// <param name="x">상자 왼쪽 (화면 px)</param>
    /// <param name="y">상자 위 (화면 px)</param>
    /// <param name="w">그림 너비 (화면 px)</param>
    /// <param name="h">그림 높이 (화면 px)</param>
    private void AddTag(SfxDraftBox b, double x, double y, double w, double h)
    {
        var tag = new Border
        {
            Background = TagBrush(b), CornerRadius = new CornerRadius(2, 2, 0, 0), Padding = new Thickness(4, 0, 4, 1), Tag = b.RegionId,
            Child = new TextBlock { Text = SfxReviewDraft.TagText(b), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold },
        };
        tag.Measure(new WinSize(double.PositiveInfinity, double.PositiveInfinity));
        double tw = tag.DesiredSize.Width, th = tag.DesiredSize.Height;
        // 위에 자리가 없으면 상자 안쪽 위
        double ty = y - th >= 0 ? y - th : y, tx = Math.Max(0, Math.Min(x, w - tw));
        Add(tag, tx, ty);
        _tags.Add((b.RegionId, new WinRect(tx / w * 1000, ty / h * 1000, tw / w * 1000, th / h * 1000)));
    }

    /// <summary>입력: 종류 / 반환: 그 종류의 색 (효과음 빨강·제목 보라·그림 속 글 파랑)</summary>
    private static Brush KindBrush(string kind) => kind switch { SfxKind.Sfx => SfxBrush, TextKind.Title => TitleBrush, _ => ArtBrush };

    /// <summary>입력: 상자 / 반환: 테 색 — 뺀 후보는 회색, 그 밖은 종류 색 (끝난 글은 안 골라도 종류 색)</summary>
    private static Brush BoxBrush(SfxDraftBox b) => !b.Included && !b.Done ? ExcludedBrush : KindBrush(b.Kind);

    /// <summary>입력: 상자 / 반환: 꼬리표 바탕 — 끝난 글은 초록, 뺀 후보는 회색, 그 밖은 종류 색</summary>
    private static Brush TagBrush(SfxDraftBox b) => b.Done ? DoneBrush : b.Included ? KindBrush(b.Kind) : ExcludedBrush;

    /// <summary>입력: 상자 / 반환: 지금 칩이 보이는 종류인지</summary>
    private bool InChip(SfxDraftBox b) => _chip switch { Chip.Sfx => b.Kind == SfxKind.Sfx, Chip.Text => b.Kind != SfxKind.Sfx, _ => true };

    /// <summary>칩 — 보이는 종류와 손 상자의 처음 종류를 바꿈 (모두면 Review는 효과음, 그 밖은 그림 속 글로 시작), 안 보이게 된 상자의 고름은 풂</summary>
    private void Chip_Checked(object sender, RoutedEventArgs e)
    {
        _chip = ReferenceEquals(sender, ChipSfx) ? Chip.Sfx : ReferenceEquals(sender, ChipText) ? Chip.Text : Chip.All;
        _draft.AddKind = AddKindHere();
        EndDrag(cancel: false);
        if (BoxOf(_selected) == null) _selected = null;
        DrawBoxes();
        UpdateState();
    }

    /// <summary>반환: 지금 칩과 쪽의 손 상자 처음 종류 — 모두 칩은 Review면 효과음이되 그 쪽에 효과음을 못 두면 그림 속 글</summary>
    private string AddKindHere() => _chip switch
    {
        Chip.Sfx => SfxKind.Sfx,
        Chip.Text => TextKind.Art,
        _ => _sfxKinds && (_page < 0 || _draft.CanAdd(_page, SfxKind.Sfx)) ? SfxKind.Sfx : TextKind.Art,
    };

    /// <summary>상자의 종류를 다음으로 (효과음 → 제목 → 그림 속 글) — 그 쪽에 둘 수 없는 종류는 건너뜀 (끝난 글은 효과음으로 못 감)</summary>
    private void CycleKind(string id)
    {
        if (KindOf(id) is not { } kind) return;
        var next = kind;
        for (int i = 0; i < 3; i++)
        {
            // 제목·글 칩에서는 제목 ↔ 그림 속 글만 (효과음이 되면 칩에서 사라짐)
            next = SfxReviewDraft.NextKind(next, _sfxKinds && _chip != Chip.Text);
            // 한 바퀴 돌면 그대로
            if (next == kind) return;
            _draft.SetKind(_page, id, next);
            if (KindOf(id) == next) return;
        }
    }

    /// <summary>입력: 후보 id / 반환: 지금 쪽의 그 상자의 종류 (칩과 상관없이), 없으면 null</summary>
    private string? KindOf(string id) => _page < 0 ? null : _draft.Pages[_page].Boxes.FirstOrDefault(b => b.RegionId == id && !b.Deleted)?.Kind;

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

    private bool Busy => _resetting || _committing || _reverting || _busyReason() != null;

    /// <summary>화면 자리를 쪽의 0~1000으로</summary>
    private WinPoint ToNorm(WinPoint p) =>
        new(Math.Clamp(p.X / Math.Max(1, ImageHost.ActualWidth) * 1000, 0, 1000), Math.Clamp(p.Y / Math.Max(1, ImageHost.ActualHeight) * 1000, 0, 1000));

    private void Host_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // 그림을 누르면 번역 칸에서 나감 (글쇠가 다시 상자의 것)
        if (TxtTranslation.IsKeyboardFocusWithin) LeaveTranslation();
        if (BoxDown(ToNorm(e.GetPosition(ImageHost)))) ImageHost.CaptureMouse();
        e.Handled = true;
    }

    private void Host_MouseMove(object sender, MouseEventArgs e)
    {
        var at = ToNorm(e.GetPosition(ImageHost));
        if (_drag == Drag.None)
        {
            // 꼬리표 위에서는 누르는 법(거절·되돌린 글은 자동으로 다시 안 보낸다는 것까지)을, 상자 위에서는 읽은 글과 손으로 넣은 번역을 알려 줌 — 꼬리표는 위에 그린 것부터
            int tag = _tags.FindLastIndex(t => t.Area.Contains(at));
            if (tag >= 0) { ImageHost.ToolTip = BoxOf(_tags[tag].Id) is { } tagged ? SfxReviewDraft.TagTip(tagged) : null; return; }
            var over = Hit(at);
            ImageHost.ToolTip = over == null ? null : SfxReviewDraft.BoxTip(over);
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

    /// <summary>누름 — 꼬리표면 종류 바꾸고 고르기, 손잡이면 크기 바꾸기, 상자면 고르고 옮기기, 빈 곳이면 새 상자 그리기 (하네스도 부름)</summary>
    /// <param name="at">쪽의 0~1000 자리</param>
    /// <returns>끌기가 시작됐으면 true</returns>
    private bool BoxDown(WinPoint at)
    {
        if (_page < 0 || Busy || !_draft.Pages[_page].Ready) return false;
        _moved = false;
        // 꼬리표를 누르면 종류를 바꾸고 그 상자를 고름 — 손잡이·상자보다 먼저, 위에 그린 것부터 (끌기 없음 — 작은 상자는 꼬리표가 손잡이 자리와 겹침)
        for (int i = _tags.Count - 1; i >= 0; i--)
        {
            if (!_tags[i].Area.Contains(at)) continue;
            CycleKind(_tags[i].Id);
            _selected = _tags[i].Id;   // 칩에서 빠지는 종류가 됐으면 AfterEdit가 풂
            AfterEdit();
            return false;
        }
        if (BoxOf(_selected) is { } cur)
        {
            // 그다음 고른 상자의 손잡이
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
        // 빈 곳: 고름을 풀고 새 상자 (종류는 칩과 이 쪽에 둘 수 있는 것을 따름)
        _selected = null;
        _draft.AddKind = AddKindHere();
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
                    _preview = new Rectangle { Stroke = KindBrush(_draft.AddKind), StrokeThickness = 3, StrokeDashArray = [2, 1.5] };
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
        else if (_drag == Drag.Draw && _dragBox is { } r)
        {
            if (_draft.AddBox(_page, r) is { } id)
            {
                _selected = id;
                ShowError(null);   // 그려졌으면 앞의 '제목·글만' 알림을 지움
            }
            // 효과음 칩인데 이 쪽에 효과음을 못 두면 알림 (그린 상자가 말없이 사라지지 않게)
            else if (_moved && _draft.AddKind == SfxKind.Sfx && !_draft.CanAdd(_page, SfxKind.Sfx)) ShowError(Loc.T("이 쪽에는 제목·글만 그릴 수 있다냥"));
        }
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

    // ── 번역 직접 입력 ──

    private (int Page, string? Id) _typing = (-1, null);   // 번역 칸이 보이는 글 상자 (없으면 Id가 null)

    /// <summary>번역 칸을 고른 상자에 맞춤 — 제목·그림 속 글 상자를 골랐고 편집할 수 있을 때만 켜고 그 상자의 손 번역을 보임 (적는 중인 글은 안 덮음)</summary>
    private void SyncTranslation()
    {
        var box = BoxOf(_selected) is { Kind: not SfxKind.Sfx } picked ? picked : null;
        TxtTranslation.IsEnabled = box != null && !Busy;
        TxtTranslation.PlaceholderText = box == null ? Loc.T("제목·그림 속 글 상자를 고르면 번역을 직접 적을 수 있다냥") : Loc.T("비워 두면 ChatGPT가 번역한다냥");
        var shown = (_page, box?.RegionId);
        // 같은 상자이고 칸의 글이 그 번역과 같으면(앞뒤 빈칸만 다르면) 그대로 둠
        bool same = TextUserTranslation.Clean(TxtTranslation.Text) == box?.Translation;
        if (same && shown == _typing) return;
        _typing = shown;
        // 다른 상자로 바뀌면 되돌리기 기록을 비움 (Ctrl+Z가 앞 상자의 글을 이 상자에 넣지 않게)
        TxtTranslation.IsUndoEnabled = false;
        if (!same) TxtTranslation.Text = box?.Translation ?? "";
        TxtTranslation.IsUndoEnabled = true;
    }

    /// <summary>번역 칸의 글이 바뀜 — 칸이 보이는 제목·글 상자의 손 번역으로 적어 둠 (저장은 [번역]·[검토 완료] 때)</summary>
    private void TxtTranslation_Changed(object sender, TextChangedEventArgs e)
    {
        if (_typing.Page != _page || _typing.Id is not { } id || Busy) return;
        if (_draft.SetTranslation(_page, id, TxtTranslation.Text)) AfterEdit();
    }

    /// <summary>번역 칸에서 나감 — 글쇠 초점을 창으로 옮김 (초점이 비면 창의 글쇠 처리가 안 불림)</summary>
    private void LeaveTranslation()
    {
        // 창의 논리 초점이 칸에 남아 있으면 창에 준 초점이 칸으로 되돌아옴 — 먼저 비움
        FocusManager.SetFocusedElement(this, null);
        Keyboard.ClearFocus();
        Focus();
    }

    // ── 글쇠·단추 ──

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 번역 칸에 적는 중이면 글쇠는 그 칸의 것 (Delete·Backspace·Esc가 고른 상자를 안 지움) — Enter는 칸에서 나감
        if (TxtTranslation.IsKeyboardFocusWithin)
        {
            if (e.Key != Key.Enter) return;
            LeaveTranslation();
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Delete or Key.Back or Key.Escape) || e.IsRepeat) return;
        if (_selected != null && !Busy)
        {
            // 고른 상자를 지움 (저장은 [번역]·[검토 완료] 때)
            _draft.Delete(_page, _selected);
            _selected = null;
            AfterEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !_resetting && !_committing && !_reverting)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    /// <summary>초안이 바뀐 뒤 — 목록·요약·상자를 맞춤</summary>
    private void AfterEdit()
    {
        bool all = SwAllPages.IsChecked == true;
        // 칩이 거르는 종류로 바뀐 상자는 고름을 풂
        if (BoxOf(_selected) == null) _selected = null;
        // 보이는 쪽이 달라졌으면 목록을 다시 추림 (상자가 다 없어진 쪽은 빠짐)
        if (!AnyBox && !all || _rows.Any(r => !all && !_draft.Pages[r.Index].Boxes.Any(b => !b.Deleted))) RebuildRows();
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
        SyncTranslation();
        // 요약은 화 전체, 고른 수는 칩이 보이는 종류만 (끝난 글도 상자로 셈)
        var boxes = _draft.Pages.SelectMany(p => p.Boxes).Where(b => !b.Deleted).ToList();
        var shown = boxes.Where(InChip).ToList();
        int picked = shown.Count(b => b.Included), done = shown.Count(b => b.Done), sending = boxes.Count(b => b.Included);
        TxtSummary.Text = Loc.F($"{_rows.Count}개 페이지 · 후보 {boxes.Count}개");
        TxtSelected.Text = Loc.F($"후보 {shown.Count}개 중 {picked}개 포함") + (done > 0 ? Loc.F($" · 번역 끝남 {done}개") : "");
        // 보낼 것은 모든 종류의 고른 상자
        BtnStart.Content = sending > 0 ? Loc.F($"선택한 {sending}개 번역") : Loc.T("검토 완료");
        string? busy = _busyReason();
        bool blocked = _resetting || _reverting || busy != null;
        // 번역할 것이 있을 때만 로그인을 봄 ([검토 완료]는 Codex를 안 씀)
        string? login = sending == 0 ? null : !_loginChecked ? Loc.T("ChatGPT 로그인을 확인하는 중이다냥…") : _loginProblem;
        BtnStart.IsEnabled = !blocked && login == null && _draft.SendablePageCount > 0;
        BtnAll.IsEnabled = !blocked && shown.Any(b => !b.Included && !b.Done);
        BtnNone.IsEnabled = !blocked && picked > 0;
        // 되돌리기는 고른 상자가 끝난 글일 때만
        BtnRevert.IsEnabled = !blocked && BoxOf(_selected) is { Done: true } sel && sel.Kind != SfxKind.Sfx;
        BtnReset.IsEnabled = !blocked && _draft.CanReset;
        BtnCancel.IsEnabled = !_resetting && !_reverting;
        PnlView.IsEnabled = !blocked;
        LstPages.IsEnabled = !_reverting;
        string? why = _reverting ? Loc.T("원문으로 되돌리는 중이다냥…") : busy ?? login;
        (TxtBlocked.Text, TxtBlocked.Visibility) = (why ?? "", why == null ? Visibility.Collapsed : Visibility.Visible);
    }

    private void BtnAll_Click(object sender, RoutedEventArgs e) { SetShown(true); AfterEdit(); }

    private void BtnNone_Click(object sender, RoutedEventArgs e) { SetShown(false); AfterEdit(); }

    /// <summary>칩이 보이는 종류의 상자를 화 전체에서 모두 넣거나 뺌 — 모두면 초안 전체 (넣을 때 끝난 글은 안 고름)</summary>
    private void SetShown(bool included)
    {
        if (_chip == Chip.All) { _draft.SetAll(included); return; }
        for (int i = 0; i < _draft.Pages.Count; i++)
            foreach (var b in _draft.Pages[i].Boxes.Where(b => !b.Deleted && InChip(b) && b.Included != included && !(included && b.Done)).ToList())
                _draft.Toggle(i, b.RegionId);
    }

    /// <summary>[원문으로 되돌리기] — 물어본 뒤 고른 끝난 글의 결과를 빼고 그 쪽을 디스크에서 다시 지음 (도는 동안 창을 막음, 바쁨·바뀐 쪽은 [초기화]처럼)</summary>
    private async void BtnRevert_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || BoxOf(_selected) is not { Done: true } box || box.Kind == SfxKind.Sfx) return;
        int page = _page;
        var p = _draft.Pages[page];
        if (MessageBox.Show(this, Loc.T("고른 제목·글을 원문으로 되돌릴까냥?\n넣은 번역을 빼고, 다음 작업부터는 자동으로 다시 보내지 않는다냥."), Loc.T("원문으로 되돌리기"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        // 물어보는 사이 다른 일이 시작됐으면 그만둠
        if (Busy || page != _page) return;
        ShowError(null);
        // 그사이 바뀐 쪽은 안 고침 (창을 다시 열게)
        if (SfxPending.Revision(p.OutPath) != p.Revision) { ShowError(StaleText([page])); return; }
        _reverting = true;
        UpdateState();
        try
        {
            var settings = _settings.ShallowClone();
            await Task.Run(() => TextSendRun.Revert(p.OutPath, p.Source, box.RegionId, settings));
            ChangedResults = true;
        }
        catch (Exception ex) { ShowError(Loc.T("원문으로 되돌리지 못했다냥: ") + ex.Message); }
        // 됐든 못 됐든 그 쪽을 디스크에서 다시 지음 (그 쪽의 저장 안 한 편집은 얹음) — 못 지어도 창은 풂
        try { _draft.RebuildPage(page); }
        catch (Exception ex) { ShowError(Loc.T("원문으로 되돌리지 못했다냥: ") + ex.Message); }
        finally { _reverting = false; }
        // 결과물이 바뀌었으니 '번역문 표시'의 그림을 다시 읽음
        _result = null;
        if (page == _page && SwShowResult.IsChecked == true)
            try { await ShowImageAsync(_shownGen); }
            catch { ImgView.Source = _source; }   // 결과물을 못 읽으면 원고 그대로
        AfterEdit();
    }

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
        catch (Exception ex) { ShowError(Loc.T("후보를 되살리지 못했다냥 — 다시 해 줘냥: ") + ex.Message); }
        finally { _resetting = false; }
        RebuildRows();
        DrawBoxes();
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        UpdateState();
        if (!BtnStart.IsEnabled || _committing) return;
        bool image = RbImage.IsChecked == true, erase = SwErase.IsChecked == true;
        // 끝난 글의 그림·지운 조각을 버리면 먼저 물음 — 처음 보내는 글에 원문이 비칠 수 있으면 그 물음에 덧붙음 (아니요면 창에 머묾)
        if (_draft.SendQuestion(image, erase) is { } ask)
        {
            if (MessageBox.Show(this, ask, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            // 물어보는 사이 다른 일이 시작됐으면 그만둠
            UpdateState();
            if (!BtnStart.IsEnabled || _committing) return;
        }
        ShowError(null);
        SfxCommit commit;
        // 쪽마다 기록을 읽고 쓰는 일은 뒤에서 (쪽이 많은 화에서 창이 멈추지 않게) — 그동안 편집·단추를 막음
        _committing = true;
        BtnStart.IsEnabled = BtnCancel.IsEnabled = BtnAll.IsEnabled = BtnNone.IsEnabled = BtnReset.IsEnabled = TxtTranslation.IsEnabled = false;
        try { commit = await Task.Run(_draft.Commit); }
        catch (Exception ex)
        {
            _committing = false;
            UpdateState();
            ShowError(Loc.T("후보를 저장하지 못했다냥: ") + ex.Message);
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
        if (ChkSaveDefault.IsChecked == true && _settings.SfxEraseSourceDefault != erase)
        {
            _settings.SfxEraseSourceDefault = erase;
            try { _settings.Save(); }
            catch { /* 기본값을 못 적어도 번역은 함 */ }
        }
        (Commit, Options) = (commit, new SfxRunOptions(erase, Image: image, CodexErase: image));
        DialogResult = true;
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>입력: 판이 달라진 쪽들 / 반환: '바뀐 쪽' 알림 — 효과음·글·[초기화]·되돌리기에 같은 글</summary>
    private string StaleText(IReadOnlyList<int> pages) =>
        Loc.F($"{string.Join(", ", pages.Select(i => Path.GetFileName(_draft.Pages[i].Source)))}: 후보가 바뀌었다냥 — 창을 다시 열어 줘냥.");

    private void ShowError(string? text) =>
        (TxtError.Text, TxtError.Visibility) = (text ?? "", text == null ? Visibility.Collapsed : Visibility.Visible);
}
