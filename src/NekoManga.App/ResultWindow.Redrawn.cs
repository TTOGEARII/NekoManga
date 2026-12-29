using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoManga.Core;
using NekoManga.Core.Pipeline;
using Brushes = System.Windows.Media.Brushes;
using CvRect = OpenCvSharp.Rect;
using Mat = OpenCvSharp.Mat;

namespace NekoManga.App;

/// <summary>다시 그린 자리 하나의 줄 — 두 그림 가운데 고름</summary>
public sealed class RedrawnRow(int spot, ImageSource before, ImageSource after) : INotifyPropertyChanged
{
    private bool _usesBefore, _taken;

    public int Spot => spot;
    public string Number => $"{spot + 1}";
    public ImageSource Before => before;
    public ImageSource After => after;
    // 목록 틀 안의 글은 화면 언어로 안 바뀌어 (UiText는 틀이 넣은 값을 못 바꿈) 여기서 지음
    public string BeforeText => Loc.T("지운 그대로");
    public string AfterText => Loc.T("다시 그린 것");
    public string BeforeTip => Loc.T("지운 그대로 둔다냥 (다시 그리기 전)");
    public string AfterTip => Loc.T("SDXL이 다시 그린 것을 쓴다냥 (그 자리의 손질은 걷힌다냥)");
    /// <summary>지운 그대로를 골랐는지 · 다시 그린 것을 골랐는지 (원문으로 되돌린 글의 자리는 둘 다 아님)</summary>
    public bool UsesBefore => !_taken && _usesBefore;
    public bool UsesAfter => !_taken && !_usesBefore;
    /// <summary>고를 수 있는 자리인지</summary>
    public bool Free => !_taken;
    public string TakenText => Loc.T("원문으로 되돌린 글의 자리다냥 — 식자 탭에서 바꿔 줘냥");
    public Visibility TakenVisible => _taken ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>고른 쪽을 맞춤 (같아도 알림 — 누른 단추의 눌림을 되돌리게)</summary>
    /// <param name="taken">원문으로 되돌린 글의 자리인지</param>
    public void Pick(bool before, bool taken)
    {
        (_usesBefore, _taken) = (before, taken);
        PropertyChanged?.Invoke(this, new(null));   // 모든 칸
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

// 결과 창 손질 탭 — '다시 그린 자리' 카드: 자리마다 지운 그대로 | 다시 그린 것 (고른 것은 손질 레이어에 얹힘, 규칙은 Core RedrawnPage)
public partial class ResultWindow
{
    /// <summary>미리보기에 같이 보일 둘레 (px)</summary>
    private const int SpotAround = 24;

    private RedrawnPage? _redrawn;
    private readonly ObservableCollection<RedrawnRow> _redrawnRows = [];
    private int _spotShown = -1;   // 그림에 테두리로 짚어 보일 자리 (-1 = 없음)

    /// <summary>손질 탭부터 열라는 요청 (메인 창 요약의 [골라 보기] — 첫 쪽을 읽으면 내림)</summary>
    private bool _startOnRetouch;
    public bool StartOnRetouch { init => _startOnRetouch = value; }

    /// <summary>입력: 이 쪽의 다시 그린 자리 (없으면 null) / 기능: 앞 쪽 것을 놓고 카드를 채움</summary>
    private void ShowRedrawn(RedrawnPage? page)
    {
        _redrawn?.Dispose();
        _redrawn = page;
        _spotShown = -1;
        _redrawnRows.Clear();
        ListRedrawn.ItemsSource ??= _redrawnRows;
        if (page != null && _baseImg != null)
            for (int i = 0; i < page.Spots.Count; i++)
            {
                using var before = page.Preview(i, before: true, _baseImg, SpotAround);
                using var after = page.Preview(i, before: false, _baseImg, SpotAround);
                _redrawnRows.Add(new RedrawnRow(i, ToBitmap(before), ToBitmap(after)));
            }
        CardRedrawn.Visibility = _redrawnRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtRedrawnTitle.Text = Loc.F($"다시 그린 자리 {_redrawnRows.Count}곳");
        RefreshRedrawn();
    }

    /// <summary>줄마다 지금 고른 쪽을 손질 레이어에서 읽음 (되돌리기·모두 지우기 뒤에도 맞게)</summary>
    private void RefreshRedrawn()
    {
        if (_redrawn == null) return;
        using var free = ClearableMask();
        foreach (var row in _redrawnRows) row.Pick(_retouch != null && _redrawn.IsBefore(row.Spot, _retouch, free), _redrawn.IsTaken(row.Spot, free));
    }

    /// <summary>두 그림 가운데 하나를 누름 — 그 자리를 그 그림으로</summary>
    private void RedrawnPick_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: RedrawnRow row, Tag: string side }) return;
        PutRedrawn((l, free) => _redrawn!.Put(row.Spot, side == "before", l, free), side == "before" ? Loc.T("지운 그대로 뒀다냥 — [저장]을 누르면 결과물에 들어간다냥") : Loc.T("다시 그린 것으로 바꿨다냥 — [저장]을 누르면 결과물에 들어간다냥"));
        ShowSpot(row.Spot, scroll: true);
    }

    /// <summary>[모두 지운 그대로]·[모두 다시 그린 것]</summary>
    private void RedrawnAll_Click(object sender, RoutedEventArgs e)
    {
        bool before = (sender as FrameworkElement)?.Tag as string == "before";
        PutRedrawn((l, free) => _redrawn!.PutAll(before, l, free), before ? Loc.T("모두 지운 그대로 뒀다냥 — [저장]을 누르면 결과물에 들어간다냥") : Loc.T("모두 다시 그린 것으로 바꿨다냥 — [저장]을 누르면 결과물에 들어간다냥"));
    }

    /// <summary>입력: 레이어를 바꾸는 일 (둘째 = 건드려도 되는 곳), 바뀌었을 때의 안내 / 기능: 바꾸고 화면·저장 표시를 맞춤 (Ctrl+Z로 되돌릴 수 있음)</summary>
    private void PutRedrawn(Func<RetouchLayer, Mat?, CvRect> put, string said)
    {
        if (_redrawn == null || _busy || _loading || _retouchStroke || !EnsureRetouch()) { RefreshRedrawn(); return; }
        using var free = ClearableMask();   // 원문으로 되돌린 글은 안 건드림
        var at = put(_retouch!, free);
        if (at.Width == 0) { RefreshRedrawn(); return; }
        Push(at);
        RetouchChanged();
        TxtStatus.Text = said;
    }

    private void RedrawnRow_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RedrawnRow row }) ShowSpot(row.Spot, scroll: false);
    }

    private void RedrawnRow_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => ShowSpot(-1, scroll: false);

    /// <summary>그림에서 그 자리를 테두리로 짚음</summary>
    /// <param name="scroll">그 자리가 화면에 안 보이면 가운데로 옮길지</param>
    private void ShowSpot(int spot, bool scroll)
    {
        _spotShown = spot;
        if (RetouchMode) DrawShapes();
        if (!scroll || spot < 0 || _redrawn == null) return;
        var at = _redrawn.Spots[spot];
        // 그림의 자리 → 스크롤 자리 (그림 둘레 여백 포함)
        var middle = ImageHost.TranslatePoint(new System.Windows.Point((at.X + at.Width / 2.0) * _scale, (at.Y + at.Height / 2.0) * _scale), Scroller);
        if (middle.X > 0 && middle.Y > 0 && middle.X < Scroller.ViewportWidth && middle.Y < Scroller.ViewportHeight) return;
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + middle.X - Scroller.ViewportWidth / 2);
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + middle.Y - Scroller.ViewportHeight / 2);
    }

    /// <summary>짚은 자리의 테두리를 오버레이에 그림 (밝은 그림·어두운 그림 어디서나 보이게 두 겹)</summary>
    private void DrawSpotShape()
    {
        if (_redrawn == null || _spotShown < 0 || _spotShown >= _redrawn.Spots.Count) return;
        var at = _redrawn.Spots[_spotShown];
        foreach (var (brush, thick) in new[] { (Brushes.White, 5.0), (Brushes.DeepSkyBlue, 2.5) })
        {
            var box = new System.Windows.Shapes.Rectangle { Stroke = brush, StrokeThickness = thick, Width = at.Width * _scale + 8, Height = at.Height * _scale + 8, RadiusX = 4, RadiusY = 4 };
            Canvas.SetLeft(box, at.X * _scale - 4);
            Canvas.SetTop(box, at.Y * _scale - 4);
            Overlay.Children.Add(box);
        }
    }
}
