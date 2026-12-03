using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
// UseWindowsForms 때문에 Brush·MouseEventArgs 등이 WinForms와 겹침 → 별칭 유지해야 함
using WinPoint = System.Windows.Point;
using CvPoint = OpenCvSharp.Point;
using CvRect = OpenCvSharp.Rect;
using Size = OpenCvSharp.Size;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using MouseButtonEventArgs = System.Windows.Input.MouseButtonEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextRenderer = NekoManga.Core.Pipeline.TextRenderer;
using TextBox = System.Windows.Controls.TextBox;
using Cursors = System.Windows.Input.Cursors;
using MessageBox = System.Windows.MessageBox;

namespace NekoManga.App;

// 손질 탭 — 식자 전 원고 위의 손질 레이어(RetouchLayer)에 붓·복제 도장·채우기·원본 되살리기로 칠함
// 화면은 WriteableBitmap에 바뀐 자리만 다시 쓰고 (쪽 전체를 다시 만들면 붓을 못 따라옴), 식자한 글은 따로 겹(ImgLetter)으로 얹음
// 손질은 사이드카(RetouchSidecar)로 저장돼 식자할 때마다 얹힘 (다시 렌더링해도 남음). base 파일은 안 고침
public partial class ResultWindow
{
    /// <summary>손질 탭의 도구</summary>
    private enum RTool { Brush, Clone, Fill, Lasso, Restore, Pick }

    private bool RetouchMode => TabMode.SelectedItem == TabRetouch;
    private RetouchLayer? _retouch;               // 이 쪽의 손질 (레이어 파일이 없던 쪽은 손질 탭에 처음 들어올 때 만듦)
    private bool _retouchDirty;                   // 이번에 한 손질이 아직 결과 그림에 안 들어감 (넘기거나 닫을 때 물음)
    private bool _retouchFileStale;               // 손질을 아직 레이어 파일로 안 씀
    private bool _retouchUnreadable;              // 이 쪽의 레이어 파일이 쥐여 있어 못 읽음 (빈 레이어로 덮어쓰지 않게 손질 탭을 막음)
    private WriteableBitmap? _retouchBmp;         // 손질 탭의 그림 (바뀐 자리만 다시 씀)
    private Mat? _retouchSel;                     // 채우기로 고른 자리 (8U, base 크기)
    private CvRect _selBox;                       // 고른 자리를 감싸는 상자 (빈 Rect = 고른 것 없음)
    private readonly List<CvPoint> _lasso = [];   // 올가미로 끄는 중인 점들
    private bool _retouchStroke;                  // 누른 채 끄는 중
    private RTool _strokeTool;                    // 그 획의 도구 (끄는 중에 단축키로 도구가 바뀌어도 그대로)
    private CvPoint _retouchLast;
    private CvPoint? _cloneSource;                // 복제 원본 자리 (Alt+클릭)
    private CvPoint _cloneDelta;                  // 원본 자리 − 칠하는 자리
    private bool _cloneAnchored;                  // 간격이 정해짐 (다음 획도 같은 간격, 포토샵의 '정렬')
    private Mat? _retouchOriginal;                // 원본 되살리기의 원고 (base 크기, 처음 쓸 때 읽음)
    private bool _retouchOriginalTried;           // 원고를 읽어 봤음 (못 읽었으면 다시 안 읽음)
    private Mat? _retouchKeep;                    // 되살리기가 안 칠할 자리 (저장된 검열 마스크)
    private bool _retouchTextStale = true;        // 글 겹을 다시 만들어야 함
    private int _retouchTextVer;                  // 손질·블록이 바뀐 횟수 (만드는 사이 또 바뀌었는지 가림)
    private bool _retouchTextBusy;                // 글 겹을 뒤에서 만드는 중
    private bool _retouchTextAgain;               // 만드는 사이 또 부름 (끝나면 한 번 더)
    private System.Windows.Threading.DispatcherTimer? _retouchTextTimer;

    /// <summary>식자의 바탕 (손질이 있으면 손질을 얹은 그림)</summary>
    private Mat? LetterBase => _retouch?.View ?? _baseImg;

    /// <summary>지금 고른 도구</summary>
    private RTool Tool => RbRClone.IsChecked == true ? RTool.Clone : RbRFill.IsChecked == true ? RTool.Fill : RbRLasso.IsChecked == true ? RTool.Lasso
        : RbRRestore.IsChecked == true ? RTool.Restore : RbRPick.IsChecked == true ? RTool.Pick : RTool.Brush;

    /// <summary>칸의 값으로 붓을 만듦</summary>
    private RetouchBrush BrushNow() => new((int)SldRSize.Value, SldRHard.Value / 100.0, SldROpacity.Value / 100.0);

    /// <summary>색 칸의 색 (BGR). 색이 아닌 글이면 흰색</summary>
    private Scalar ColorNow() => ColorSwatch.TryParse(TxtRColor.Text, out var c) ? new Scalar(c.B, c.G, c.R) : Scalar.All(255);

    /// <summary>손질 탭 컨트롤의 초기값·이벤트를 맞춤 (생성자에서 한 번)</summary>
    private void InitRetouchUi()
    {
        SldRSize.ValueChanged += (_, _) => { TxtRSize.Text = $"{(int)SldRSize.Value}px"; if (IsLoaded) UpdateBrushCursor(); };
        SldRHard.ValueChanged += (_, _) => TxtRHard.Text = $"{(int)SldRHard.Value}%";
        SldROpacity.ValueChanged += (_, _) => TxtROpacity.Text = $"{(int)SldROpacity.Value}%";
        ColorSwatch.Paint(SwRColor, TxtRColor);
        // 긋던 중에 마우스를 뺏김 (다른 창으로 넘어감): 뗀 것으로 치고 획을 마무리함 (안 하면 그 획이 표시 없이 남아 넘길 때 사라짐)
        ImageHost.LostMouseCapture += (_, _) => { if (_retouchStroke) RetouchUp(); };
    }

    /// <summary>이 쪽의 손질 상태를 버림 (쪽을 넘기거나 창을 닫을 때, base를 해제하기 전에)</summary>
    private void ResetRetouch()
    {
        _retouchTextTimer?.Stop();
        // 긋던 중이면 마우스를 놓음 (표시를 먼저 꺼서 놓는 사이 획을 마무리하지 않게)
        bool stroking = _retouchStroke;
        _retouchStroke = false;
        if (stroking && ImageHost.IsMouseCaptured) ImageHost.ReleaseMouseCapture();
        _retouch?.Dispose(); _retouch = null;
        _retouchBmp = null;
        _retouchDirty = false; _retouchFileStale = false; _retouchUnreadable = false; _retouchTextStale = true;
        _retouchTextVer++; _retouchTextAgain = false;
        _retouchSel?.Dispose(); _retouchSel = null;
        _selBox = default; _lasso.Clear();
        _retouchOriginal?.Dispose(); _retouchOriginal = null; _retouchOriginalTried = false;
        _retouchKeep?.Dispose(); _retouchKeep = null;
        _cloneSource = null; _cloneAnchored = false;
        ImgLetter.Source = null; ImgLetter.Visibility = Visibility.Collapsed;
    }

    /// <summary>손질 레이어가 없으면 빈 레이어를 만듦</summary>
    /// <returns>쓸 수 있으면 true (식자 전 원고가 없으면 false)</returns>
    private bool EnsureRetouch()
    {
        if (_retouch != null) return true;
        if (_baseImg == null || _baseImg.Empty() || _baseImg.Type() != MatType.CV_8UC3) return false;
        _retouch = new RetouchLayer(_baseImg);
        _retouchBmp = null;
        return true;
    }

    // ── 표시 ────────────────────────────────────────────────

    /// <summary>손질 탭의 그림을 그림 (그림 자리의 크기 맞춤·글 겹·오버레이)</summary>
    private void RedrawRetouch()
    {
        if (!EnsureRetouch()) return;
        var view = _retouch!.View;
        if (_retouchBmp == null || _retouchBmp.PixelWidth != view.Width || _retouchBmp.PixelHeight != view.Height)
        {
            _retouchBmp = new WriteableBitmap(view.Width, view.Height, 96, 96, PixelFormats.Bgr24, null);
            Push(new CvRect(0, 0, view.Width, view.Height));
        }
        ImgView.Source = _retouchBmp;
        ImageHost.Width = ImgView.Width = ImgLetter.Width = Overlay.Width = EditLayer.Width = view.Width * _scale;
        ImageHost.Height = ImgView.Height = ImgLetter.Height = Overlay.Height = EditLayer.Height = view.Height * _scale;
        TxtZoom.Text = $"{_scale * 100:0}%";
        EditLayer.Visibility = Visibility.Collapsed;
        SexLayer.Visibility = Visibility.Collapsed;
        if (_retouchTextStale || ChkRShowText.IsChecked != true) RefreshRetouchText();
        else ImgLetter.Visibility = Visibility.Visible;
        DrawShapes();
        UpdateRetouchInfo();
    }

    /// <summary>그림의 바뀐 자리를 화면 비트맵에 다시 씀 (고른 자리는 빨갛게 섞어서)</summary>
    private void Push(CvRect at)
    {
        if (_retouch == null || _retouchBmp == null) return;
        var view = _retouch.View;
        at &= new CvRect(0, 0, view.Width, view.Height);
        if (at.Width <= 0 || at.Height <= 0) return;
        bool tinted = _retouchSel != null && _selBox.Width > 0 && (at & _selBox).Width > 0;
        if (!tinted)
        {
            _retouchBmp.WritePixels(new Int32Rect(at.X, at.Y, at.Width, at.Height), view.Data, (int)(view.Step() * view.Rows), (int)view.Step(), at.X, at.Y);
            return;
        }
        using var part = new Mat(view, at).Clone();
        using var sel = new Mat(_retouchSel!, at);
        using var red = new Mat(part.Size(), MatType.CV_8UC3, new Scalar(40, 40, 230));
        using var mixed = new Mat();
        Cv2.AddWeighted(part, 0.5, red, 0.5, 0, mixed);
        mixed.CopyTo(part, sel);
        _retouchBmp.WritePixels(new Int32Rect(0, 0, at.Width, at.Height), part.Data, (int)(part.Step() * part.Rows), (int)part.Step(), at.X, at.Y);
    }

    /// <summary>글 겹을 다시 만듦 (식자한 그림과 바탕이 다른 픽셀만 담은 그림). 글 보기를 껐으면 숨김</summary>
    /// <remarks>식자는 뒤에서 그림 (화면 스레드에서 그리면 그동안 다음 붓질이 굼뜸). 한 번에 하나만 돌고, 도는 사이 또 부르면 끝난 뒤 한 번 더 돎</remarks>
    private async void RefreshRetouchText()
    {
        _retouchTextTimer?.Stop();
        if (!RetouchMode || _retouch == null || _sidecar == null || _baseImg == null || ChkRShowText.IsChecked != true)
        {
            ImgLetter.Visibility = Visibility.Collapsed;
            return;
        }
        if (_retouchTextBusy) { _retouchTextAgain = true; return; }
        _retouchTextBusy = true;
        var layer = _retouch;
        int ver = _retouchTextVer;
        try
        {
            // 지금의 그림·블록·글꼴을 떠서 넘김 (그리는 사이에도 붓질이 그림을 바꿈)
            var under = layer.View.Clone();
            var blocks = _letterBlocks.ToList();
            var bs = LetterScaleNow(_sidecar, _baseImg);
            var style = LetterStyle();
            double common = LetterCommon();
            var text = await Task.Run(() =>
            {
                using (under)
                using (var lettered = TextRenderer.Render(under, blocks, bs.X, bs.Y, style, out _, out _, -1, common))
                    return TextLayer(lettered, under);
            });
            if (_closed || !ReferenceEquals(layer, _retouch)) return;   // 쪽을 넘겼거나 창을 닫음
            ImgLetter.Source = text;
            ImgLetter.Visibility = RetouchMode && ChkRShowText.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (ver == _retouchTextVer) _retouchTextStale = false;
        }
        catch (Exception ex) { if (!_closed) TxtStatus.Text = Loc.T("식자 미리보기 실패: ") + ex.Message; }
        finally
        {
            _retouchTextBusy = false;
            // 도는 사이 또 불렸으면 지금 것으로 한 번 더
            if (_retouchTextAgain) { _retouchTextAgain = false; if (!_closed) RefreshRetouchText(); }
        }
    }

    /// <summary>글 겹을 조금 뒤에 다시 만듦 (획마다 다시 식자하지 않게)</summary>
    private void QueueRetouchText()
    {
        _retouchTextStale = true;
        _retouchTextVer++;
        if (!RetouchMode || ChkRShowText.IsChecked != true) return;
        if (_retouchTextTimer == null)
        {
            _retouchTextTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _retouchTextTimer.Tick += (_, _) => { if (!_retouchStroke) RefreshRetouchText(); };
        }
        _retouchTextTimer.Stop();
        _retouchTextTimer.Start();
    }

    /// <summary>식자한 그림에서 바탕과 다른 픽셀만 불투명하게 담은 그림을 만듦</summary>
    /// <param name="lettered">식자한 그림 (BGR)</param>
    /// <param name="under">식자 전 바탕 (BGR, 같은 크기)</param>
    /// <returns>글만 든 그림 (BGRA)</returns>
    private static BitmapSource TextLayer(Mat lettered, Mat under)
    {
        using var diff = new Mat();
        Cv2.Absdiff(lettered, under, diff);
        using var gray = new Mat();
        Cv2.CvtColor(diff, gray, ColorConversionCodes.BGR2GRAY);
        using var alpha = new Mat();
        Cv2.Threshold(gray, alpha, 0, 255, ThresholdTypes.Binary);
        using var bgra = new Mat();
        Cv2.CvtColor(lettered, bgra, ColorConversionCodes.BGR2BGRA);
        Cv2.InsertChannel(alpha, bgra, 3);
        int width = bgra.Width, height = bgra.Height, stride = width * 4;
        var buf = new byte[stride * height];
        for (int y = 0; y < height; y++) System.Runtime.InteropServices.Marshal.Copy(bgra.Ptr(y), buf, y * stride, stride);
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, buf, stride);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>올가미로 끄는 길과 복제 원본 자리를 오버레이에 그림</summary>
    private void DrawRetouchShapes()
    {
        if (_lasso.Count > 1)
        {
            var line = new System.Windows.Shapes.Polyline { Stroke = Brushes.Gold, StrokeThickness = 2, StrokeDashArray = [4, 2] };
            foreach (var p in _lasso) line.Points.Add(new WinPoint(p.X * _scale, p.Y * _scale));
            Overlay.Children.Add(line);
        }
        if (Tool == RTool.Clone && _cloneSource is { } s)
        {
            // 원본 자리: 긋는 중이면 붓을 따라감
            var at = _retouchStroke && _cloneAnchored ? new CvPoint(_retouchLast.X + _cloneDelta.X, _retouchLast.Y + _cloneDelta.Y) : s;
            double x = at.X * _scale, y = at.Y * _scale;
            foreach (var (dx, dy) in new[] { (9.0, 0.0), (0.0, 9.0) })
            {
                Overlay.Children.Add(new System.Windows.Shapes.Line { X1 = x - dx, Y1 = y - dy, X2 = x + dx, Y2 = y + dy, Stroke = Brushes.White, StrokeThickness = 3 });
                Overlay.Children.Add(new System.Windows.Shapes.Line { X1 = x - dx, Y1 = y - dy, X2 = x + dx, Y2 = y + dy, Stroke = Brushes.DeepSkyBlue, StrokeThickness = 1.5 });
            }
        }
    }

    /// <summary>손질 카드의 한 줄 안내를 맞춤</summary>
    private void UpdateRetouchInfo()
    {
        TxtRInfo.Text = _retouchUnreadable ? Loc.T("손질 파일을 다른 프로그램이 쥐고 있어 못 읽었다냥 — 쪽을 다시 열어 줘냥")
            : _retouch == null || (_retouch.IsEmpty && !_retouchDirty && !_retouchFileStale) ? Loc.T("이 장은 손질한 곳이 없다냥")
            : RetouchUnapplied() ? Loc.T("결과물에 아직 안 들어간 손질이 있다냥 — [저장]을 누르면 들어간다냥")
            : Loc.T("손질이 결과물에 들어가 있다냥 — 다시 렌더링해도 남는다냥");
    }

    // ── 입력 ────────────────────────────────────────────────

    /// <summary>손질 탭에서 그림을 누름: 그림 좌표로 바꿔 넘기고, 끄는 동안 마우스를 붙듦</summary>
    private void RetouchLeftDown(MouseButtonEventArgs e)
    {
        RetouchDown(ToImage(e.GetPosition(ImageHost)), Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
        if (!_retouchStroke) return;
        ImageHost.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>끌던 것을 그만둠 (탭을 떠날 때): 긋던 획은 레이어에 얹고, 고르던 올가미는 버림</summary>
    private void EndRetouchDrag()
    {
        _lasso.Clear();
        if (!_retouchStroke) return;
        _retouchStroke = false;
        if (ImageHost.IsMouseCaptured) ImageHost.ReleaseMouseCapture();   // 누른 채 탭·쪽을 바꿈: 붙든 마우스를 놓음
        if (_retouch?.InStroke != true) return;
        var changed = _retouch.EndStroke();
        if (changed.Width > 0) { Push(changed); RetouchChanged(); }
    }

    /// <summary>그림을 누름 (그림 좌표)</summary>
    /// <param name="alt">Alt를 누른 채인지 (복제 원본 찍기 · 브러시면 색 따기)</param>
    private void RetouchDown(CvPoint p, bool alt)
    {
        if (_busy || _loading || !EnsureRetouch()) return;
        if (_retouchStroke) RetouchUp();   // 앞 획이 안 끝났으면 (마우스를 놓친 경우) 먼저 마무리
        var tool = Tool;
        if (tool == RTool.Pick || (tool == RTool.Brush && alt)) { PickColor(p); return; }
        if (tool == RTool.Clone && alt)
        {
            (_cloneSource, _cloneAnchored) = (p, false);
            TxtStatus.Text = Loc.T("원본 자리를 찍었다냥 — 이제 칠하면 그 그림을 옮긴다냥");
            DrawShapes();
            return;
        }
        switch (tool)
        {
            case RTool.Brush: _retouch!.BeginBrush(BrushNow(), ColorNow()); break;
            case RTool.Clone:
                if (_cloneSource is not { } source) { TxtStatus.Text = Loc.T("먼저 Alt+클릭으로 원본 자리를 찍어 줘냥"); return; }
                // 첫 획에서 간격을 정하고 다음 획도 그 간격으로 (정렬)
                if (!_cloneAnchored) { _cloneDelta = new CvPoint(source.X - p.X, source.Y - p.Y); _cloneAnchored = true; }
                _retouch!.BeginClone(BrushNow(), _cloneDelta);
                break;
            case RTool.Restore:
                if (!EnsureOriginal()) return;
                _retouch!.BeginRestore(BrushNow(), _retouchOriginal!, _retouchKeep);
                break;
            case RTool.Fill:
                (_retouchStroke, _strokeTool, _retouchLast) = (true, tool, p);
                SelectDab(p, p);
                return;
            case RTool.Lasso:
                _lasso.Clear(); _lasso.Add(p);
                (_retouchStroke, _strokeTool, _retouchLast) = (true, tool, p);
                DrawShapes();
                return;
        }
        (_retouchStroke, _strokeTool, _retouchLast) = (true, tool, p);
        Push(_retouch!.StrokeTo(p));
    }

    /// <summary>누른 채 끎 (그림 좌표)</summary>
    private void RetouchMove(CvPoint p)
    {
        if (!_retouchStroke || _retouch == null) return;
        switch (_strokeTool)
        {
            case RTool.Fill: SelectDab(_retouchLast, p); break;
            case RTool.Lasso:
                if (Math.Abs(p.X - _retouchLast.X) + Math.Abs(p.Y - _retouchLast.Y) < 2) return;   // 거의 안 움직임
                _lasso.Add(p);
                break;
            default: if (_retouch.InStroke) Push(_retouch.StrokeTo(p)); break;
        }
        _retouchLast = p;
        if (_strokeTool is RTool.Lasso or RTool.Clone) DrawShapes();   // 끄는 길·원본 자리 표시가 따라감
    }

    /// <summary>뗌: 획을 레이어에 얹거나 고른 자리를 마무리함</summary>
    private void RetouchUp()
    {
        if (!_retouchStroke || _retouch == null) return;
        _retouchStroke = false;
        switch (_strokeTool)
        {
            case RTool.Fill:
                if (ChkRFillNow.IsChecked == true) _ = RetouchFillAsync();
                break;
            case RTool.Lasso:
                CloseLasso();
                if (ChkRFillNow.IsChecked == true) _ = RetouchFillAsync();
                break;
            default:
                var changed = _retouch.InStroke ? _retouch.EndStroke() : default;
                if (changed.Width > 0) { Push(changed); RetouchChanged(); }
                DrawShapes();
                break;
        }
    }

    /// <summary>손질이 바뀜: 저장 안 함 표시·식자 화면 무효·글 겹 다시·버튼 상태</summary>
    private void RetouchChanged()
    {
        _retouchDirty = true;
        _retouchFileStale = true;
        _letterStale = true;
        QueueRetouchText();
        UpdateModeButtons();
        UpdateRetouchInfo();
    }

    /// <summary>그림의 그 자리 색을 붓 색으로 땀</summary>
    private void PickColor(CvPoint p)
    {
        if (_retouch == null) return;
        var c = _retouch.View.At<Vec3b>(p.Y, p.X);
        TxtRColor.Text = $"#{c.Item2:X2}{c.Item1:X2}{c.Item0:X2}";
        TxtStatus.Text = Loc.F($"색을 땄다냥: {TxtRColor.Text}");
    }

    /// <summary>채우기 붓: 두 점을 이은 굵은 선을 고른 자리에 더함</summary>
    private void SelectDab(CvPoint a, CvPoint b)
    {
        if (_retouch == null) return;
        var view = _retouch.View;
        _retouchSel ??= new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(0));
        int r = Math.Max(1, (int)SldRSize.Value);
        Cv2.Line(_retouchSel, a, b, Scalar.All(255), r * 2 + 1, LineTypes.Link8);
        Cv2.Circle(_retouchSel, b, r, Scalar.All(255), -1);
        var box = new CvRect(Math.Min(a.X, b.X) - r - 2, Math.Min(a.Y, b.Y) - r - 2, Math.Abs(a.X - b.X) + 2 * r + 5, Math.Abs(a.Y - b.Y) + 2 * r + 5)
                  & new CvRect(0, 0, view.Width, view.Height);
        if (box.Width <= 0 || box.Height <= 0) return;
        _selBox = _selBox.Width == 0 ? box : _selBox | box;
        Push(box);
    }

    /// <summary>올가미를 닫아 둘러싼 자리를 고른 자리에 더함 (점이 셋 미만이면 버림)</summary>
    private void CloseLasso()
    {
        if (_retouch != null && _lasso.Count >= 3)
        {
            var view = _retouch.View;
            _retouchSel ??= new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.All(0));
            Cv2.FillPoly(_retouchSel, [_lasso.ToArray()], Scalar.All(255));
            var box = Cv2.BoundingRect(_lasso) & new CvRect(0, 0, view.Width, view.Height);
            if (box.Width > 0 && box.Height > 0)
            {
                _selBox = _selBox.Width == 0 ? box : _selBox | box;
                Push(box);
            }
        }
        _lasso.Clear();
        DrawShapes();
    }

    /// <summary>고른 자리를 비움</summary>
    private void ClearSelection()
    {
        _lasso.Clear();
        if (_retouchSel != null && _selBox.Width > 0)
        {
            var box = _selBox;
            using (var part = new Mat(_retouchSel, box)) part.SetTo(Scalar.All(0));
            _selBox = default;
            Push(box);
        }
        if (IsLoaded) DrawShapes();
    }

    /// <summary>원본 되살리기에 쓸 원고를 base 크기로 준비함 (처음 한 번 읽음). 저장된 검열 마스크 자리는 안 칠할 자리로 둠</summary>
    /// <returns>쓸 수 있으면 true, 못 쓰면 상태 줄에 까닭을 남기고 false</returns>
    private bool EnsureOriginal()
    {
        if (_retouchOriginal != null) return true;
        if (_retouchOriginalTried || _baseImg == null) { TxtStatus.Text = Loc.T("이 장은 원고를 쓸 수 없어 되살리기를 못 한다냥"); return false; }
        _retouchOriginalTried = true;
        Mat? original = null;
        try
        {
            var r = _refs[_index];
            string source = !string.IsNullOrEmpty(r.Source) ? r.Source : _sidecar?.Source ?? "";
            if (File.Exists(source)) original = ImgIo.Read(source, ImreadModes.Color);
            // 원고가 없으면 검열 제거 전 원고(원고 그대로)에서
            if ((original == null || original.Empty()) && MaskSidecar.HasPre(r.OutPath))
            {
                original?.Dispose();
                original = ImgIo.Read(MaskSidecar.PrePathFor(r.OutPath), ImreadModes.Color);
            }
            if (original == null || original.Empty()) throw new FileNotFoundException(Loc.T("원고를 찾지 못했다냥"));
            if (original.Size() != _baseImg.Size())
            {
                // 가로세로 비율이 1% 넘게 다르면 같은 그림이 아님
                double a = (double)original.Width / original.Height, b = (double)_baseImg.Width / _baseImg.Height;
                if (Math.Abs(a - b) > 0.01 * b) throw new InvalidDataException(Loc.T("원고와 결과의 모양이 다르다냥"));
                var resized = new Mat();
                Cv2.Resize(original, resized, _baseImg.Size(), 0, 0, original.Width > _baseImg.Width ? InterpolationFlags.Area : InterpolationFlags.Cubic);
                original.Dispose();
                original = resized;
            }
            // 채색한 장: 원고는 흑백이라 되칠하면 색이 안 맞음
            if (RetouchLayer.HasColor(_baseImg) && !RetouchLayer.HasColor(original)) throw new InvalidDataException(Loc.T("채색한 장은 원고와 색이 달라 못 쓴다냥"));
            // 저장된 검열 마스크 자리는 되칠하지 않음 (원고의 그 자리는 검열을 지우기 전 그림)
            if (_maskSc != null && _maskMat != null && Cv2.CountNonZero(_maskMat) > 0)
            {
                var keep = new Mat();
                Cv2.Resize(_maskMat, keep, _baseImg.Size(), 0, 0, InterpolationFlags.Nearest);
                using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(25, 25));
                Cv2.Dilate(keep, keep, kernel);
                _retouchKeep = keep;
            }
            _retouchOriginal = original;
            return true;
        }
        catch (Exception ex)
        {
            original?.Dispose();
            TxtStatus.Text = Loc.T("되살리기를 못 한다냥: ") + ex.Message;
            return false;
        }
    }

    // ── 채우기 ──────────────────────────────────────────────

    /// <summary>고른 자리를 둘레에 맞춰 메워 레이어에 얹음 (백그라운드에서 메우는 동안 창을 막음)</summary>
    private async Task RetouchFillAsync()
    {
        if (_retouch == null || _busy || _loading) return;
        if (_retouchSel == null || _selBox.Width == 0) { TxtStatus.Text = Loc.T("채울 자리를 먼저 골라 줘냥 — 채우기 붓(J)으로 칠하거나 올가미(L)로 둘러싸라냥"); return; }
        if (JobRunning) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 채우기는 작업이 끝난 뒤에 해 줘냥"); return; }
        var method = Enum.TryParse<FillMethod>((CmbRFill.SelectedItem as ComboBoxItem)?.Tag as string, out var m) ? m : FillMethod.Auto;
        var layer = _retouch;
        var box = _selBox;
        using var work = layer.View.Clone();
        using var hole = _retouchSel.Clone();
        var cursor = ImageHost.Cursor;
        _busy = true;
        ImageHost.Cursor = Cursors.Wait;
        CmbPages.IsEnabled = BtnPrev.IsEnabled = BtnNext.IsEnabled = false;   // 메우는 동안 쪽을 못 넘김 (넘김은 _busy가 막는데 콤보만 새 쪽을 가리키게 됨)
        TxtStatus.Text = Loc.T("채우는 중이다냥...");
        try
        {
            _runner ??= new PipelineRunner(App.Settings);   // 러너(내장 AI 세션)는 창 수명 동안 다시 씀
            var runner = _runner;
            var outcome = await runner.RetouchFillAsync(work, hole, method, CancellationToken.None);
            if (_closed || !ReferenceEquals(layer, _retouch)) return;   // 창이 닫힘 (쪽 넘김은 _busy가 막음)
            using var patch = new Mat(work, box).Clone();
            using var alpha = new Mat(hole, box).Clone();
            // 고른 자리 가운데 실제로 바뀐 픽셀 (세 채널 가운데 하나라도 다름)
            using var changed = new Mat();
            using (var before = new Mat(layer.View, box))
            using (var diff = new Mat())
            using (var same = new Mat())
            {
                Cv2.Absdiff(patch, before, diff);
                Cv2.InRange(diff, Scalar.All(0), Scalar.All(0), same);
                Cv2.BitwiseNot(same, changed);
                Cv2.BitwiseAnd(changed, alpha, changed);
            }
            if (Cv2.CountNonZero(changed) == 0)
            {
                // 하나도 안 바뀜 (무늬 잇기는 칸 테두리 같은 긴 선을 일부러 남김): 걸음도 저장할 것도 안 남기고 알림
                ClearSelection();
                TxtStatus.Text = outcome.LeftPx == 0 ? Loc.T("바뀐 곳이 없다냥 — 칸 테두리 같은 긴 선은 그대로 둔다냥 (지우려면 방식을 AI로 바꾸라냥)")
                    : method == FillMethod.Texture ? Loc.T("무늬로 못 이은 자리가 남았다냥 — 방식을 자동이나 AI로 바꿔 보라냥")
                    : Loc.T("AI 채우기 모델(LaMa)이 없어 못 메운 자리가 남았다냥 — 설정 → 구성요소에서 설치해 줘냥");
                return;
            }
            // 못 메운 자리가 있으면 그 자리는 안 얹음 (메운 그림이 바탕과 같은 픽셀)
            if (outcome.LeftPx > 0) changed.CopyTo(alpha);
            ClearSelection();
            var at = layer.ApplyPatch(patch, alpha, box);
            if (at.Width > 0) { Push(at); RetouchChanged(); }
            TxtStatus.Text = outcome.LeftPx == 0 ? Loc.T("채웠다냥 — 마음에 안 들면 Ctrl+Z 뒤 방식을 바꿔 보라냥")
                : method == FillMethod.Texture ? Loc.T("무늬로 못 이은 자리가 남았다냥 — 방식을 자동이나 AI로 바꿔 보라냥")
                : Loc.T("AI 채우기 모델(LaMa)이 없어 못 메운 자리가 남았다냥 — 설정 → 구성요소에서 설치해 줘냥");
        }
        catch (Exception ex) { TxtStatus.Text = Loc.T("채우기 실패다냥: ") + ex.Message; }
        finally
        {
            _busy = false;
            ImageHost.Cursor = cursor;
            if (!_closed)
            {
                CmbPages.IsEnabled = true;
                BtnPrev.IsEnabled = _index > 0;
                BtnNext.IsEnabled = _index < _refs.Count - 1;
                UpdateModeButtons();
            }
            DisposeRunnerIfClosed();
        }
    }

    // ── 저장·되돌리기·버튼 ────────────────────────────────────

    /// <summary>아직 파일로 안 쓴 손질을 레이어 파일로 씀 ([다시 식자]·[지우기] 직전, 저장할 때, 떠날 때)</summary>
    /// <remarks>결과물에 들어갔는지(_retouchDirty)는 안 건드림 (그건 다시 식자가 끝나야 풀림)</remarks>
    /// <returns>썼거나 쓸 게 없으면 true, 실패면 상태 줄에 까닭을 남기고 false</returns>
    private bool SaveRetouchSidecar()
    {
        if (_retouch == null || _sidecar == null || !_retouchFileStale) return true;
        if (_loading) return false;   // 화면의 손질은 떠난 장 것
        try
        {
            if (_retouch.InStroke) _retouch.EndStroke();
            // 원고 길이는 식자 정보에 적힌 것도 넘김 (폴더를 옮겨 그 경로에 원고가 없으면 못 잼 — 러너가 새 자리의 원고로 알아보게). 길이 없는 옛 식자 정보면 지금 원고에서 잼
            long srcLen = _sidecar.SrcLen > 0 ? _sidecar.SrcLen : MaskSidecar.LengthOf(_refs[_index].Source);
            RetouchSidecar.Save(_refs[_index].OutPath, _sidecar.Source, _retouch.Layer, srcLen);
            _retouchFileStale = false;
            UpdateRetouchInfo();
            return true;
        }
        catch (Exception ex) { TxtStatus.Text = Loc.T("손질 저장 실패다냥: ") + ex.Message; return false; }
    }

    /// <summary>손질 탭의 [저장]: 손질 레이어 저장 → 다시 식자 → 결과물 쓰기</summary>
    /// <returns>저장했으면 true</returns>
    private bool RetouchSave()
    {
        if (_busy || _loading) return false;
        // 결과 그림에 안 들어간 손질·고친 글이 있으면 다시 식자부터 (ApplyLettering이 손질 레이어와 식자 정보를 먼저 씀)
        if (_retouchDirty || _letterDirty || RetouchUnapplied())
        {
            bool handEdited = _dirty;   // 결과 그림에 저장 안 한 손 편집이 있었음
            if (!ApplyLettering()) return false;
            // 다시 식자가 되돌리기에 쌓은 앞 그림은 버림 (손질 탭의 되돌리기는 손질의 것이라 저장할 때마다 쪽 하나씩 쌓이기만 함). 저장 안 한 손 편집이 든 그림은 남김
            if (!handEdited && _undo.Count > 0) _undo.Pop().Dispose();
        }
        bool saved = Save();
        UpdateModeButtons();
        UpdateRetouchInfo();
        return saved;
    }

    /// <summary>저장된 결과물에 지금의 손질이 안 들어갔는지 (레이어를 결과물보다 뒤에 썼거나 아직 파일로도 안 씀)</summary>
    /// <remarks>손질은 떠날 때 버리지 않고 레이어 파일로 남기므로 '레이어는 있는데 결과물에는 없는' 장이 생김 — 그때 [저장]을 켜 두고 알림</remarks>
    /// <returns>안 들어갔으면 true</returns>
    private bool RetouchUnapplied()
    {
        if (_retouch == null || _sidecar == null) return false;
        if (_retouchDirty || _retouchFileStale) return true;
        if (_retouch.IsEmpty) return false;
        try
        {
            var r = _refs[_index];
            string result = File.Exists(r.OutPath) ? r.OutPath : r.ViewPath;
            return File.GetLastWriteTimeUtc(RetouchSidecar.JsonPathFor(r.OutPath)) > File.GetLastWriteTimeUtc(result);
        }
        catch { return false; }
    }

    /// <summary>손질을 한 걸음 되돌리거나 다시 함</summary>
    private void RetouchUndo(bool redo)
    {
        if (_retouch == null || _busy || _retouchStroke) return;
        var changed = redo ? _retouch.Redo() : _retouch.Undo();
        if (changed.Width == 0) return;
        Push(changed);
        RetouchChanged();
        TxtStatus.Text = redo ? Loc.T("다시 했다냥") : Loc.T("되돌렸다냥");
    }

    /// <summary>탭이 손질일 때 아래 버튼 바를 맞춤</summary>
    private void UpdateRetouchButtons()
    {
        BtnApply.Content = Loc.T("✨ 채우기");
        BtnApply.ToolTip = Loc.T("고른 자리를 둘레에 맞춰 메운다냥 (Enter)");
        BtnSave.Content = Loc.T("💾 저장");
        BtnSave.Visibility = Visibility.Visible;
        BtnSave.IsEnabled = _retouchDirty || _letterDirty || _dirty || RetouchUnapplied();
        BtnUndo.IsEnabled = _retouch?.CanUndo == true;
        BtnRedo.Visibility = Visibility.Visible;
        BtnRedo.IsEnabled = _retouch?.CanRedo == true;
        UpdateRerenderButton();
    }

    /// <summary>손질 탭의 단축키 (포토샵 맞춤)</summary>
    /// <returns>받았으면 true</returns>
    private bool RetouchShortcut(Key key, bool ctrl, KeyEventArgs e)
    {
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool inList = Keyboard.FocusedElement is System.Windows.Controls.ComboBox or ComboBoxItem;   // 콤보를 고르는 중이면 Enter·Esc는 콤보의 것
        switch (key)
        {
            case Key.B when !ctrl: RbRBrush.IsChecked = true; return true;
            case Key.S when !ctrl: RbRClone.IsChecked = true; return true;
            case Key.J when !ctrl: RbRFill.IsChecked = true; return true;
            case Key.L when !ctrl: RbRLasso.IsChecked = true; return true;
            case Key.Y when !ctrl: RbRRestore.IsChecked = true; return true;
            case Key.I when !ctrl: RbRPick.IsChecked = true; return true;
            case Key.OemOpenBrackets when !ctrl && shift: SldRHard.Value = Math.Max(SldRHard.Minimum, SldRHard.Value - 10); return true;
            case Key.OemCloseBrackets when !ctrl && shift: SldRHard.Value = Math.Min(SldRHard.Maximum, SldRHard.Value + 10); return true;
            case Key.Z when ctrl && shift: if (!_busy) BtnRedo_Click(this, e); return true;
            case Key.Y when ctrl: if (!_busy) BtnRedo_Click(this, e); return true;
            case Key.Enter when !inList: _ = RetouchFillAsync(); return true;
            case Key.Escape when !inList: if (!_busy) ClearSelection(); return true;
        }
        return false;
    }

    // ── 컨트롤 이벤트 ───────────────────────────────────────

    /// <summary>도구를 바꾸면 끌던 올가미를 버리고 커서·안내를 맞춤</summary>
    private void RetouchTool_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        _lasso.Clear();
        DrawShapes();
        TxtStatus.Text = Tool switch
        {
            RTool.Clone => _cloneSource == null ? Loc.T("복제 도장이다냥 — Alt+클릭으로 원본 자리를 찍고 칠하라냥") : Loc.T("복제 도장이다냥 — 칠하면 찍어 둔 자리의 그림을 옮긴다냥"),
            RTool.Fill => Loc.T("채우기 붓이다냥 — 지울 글 위를 칠하면 둘레에 맞춰 메운다냥"),
            RTool.Lasso => Loc.T("올가미다냥 — 지울 글을 끌어서 둘러싸라냥"),
            RTool.Restore => Loc.T("되살리기다냥 — 칠한 자리에 원고의 그림이 돌아온다냥"),
            RTool.Pick => Loc.T("스포이트다냥 — 그림을 누르면 그 색이 붓 색이 된다냥"),
            _ => Loc.T("브러시다냥 — 고른 색으로 칠한다냥 (Alt+클릭은 색 따기)"),
        };
    }

    /// <summary>색 칸이 바뀌면 색 조각을 다시 칠함</summary>
    private void RetouchColor_Changed(object sender, TextChangedEventArgs e)
    {
        if (SwRColor != null) ColorSwatch.Paint(SwRColor, TxtRColor);
    }

    /// <summary>[흰색] — 붓 색을 흰색으로</summary>
    private void BtnRWhite_Click(object sender, MouseButtonEventArgs e) => TxtRColor.Text = "#FFFFFF";

    /// <summary>[검정] — 붓 색을 검정으로</summary>
    private void BtnRBlack_Click(object sender, MouseButtonEventArgs e) => TxtRColor.Text = "#000000";

    /// <summary>[식자한 글 보기] 체크를 바꾸면 글 겹을 켜거나 끔</summary>
    private void RetouchShowText_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || !RetouchMode) return;
        _retouchTextStale = true;
        RefreshRetouchText();
    }

    /// <summary>[손질 모두 지우기] — 레이어를 비움 (되돌릴 수 있음)</summary>
    private void BtnRClear_Click(object sender, RoutedEventArgs e)
    {
        if (_retouch == null || _busy || _loading || _retouchStroke) return;
        var changed = _retouch.Clear();
        if (changed.Width == 0) { TxtStatus.Text = Loc.T("이 장은 손질한 곳이 없다냥"); return; }
        Push(changed);
        RetouchChanged();
        TxtStatus.Text = Loc.T("손질을 다 지웠다냥 — [저장]을 누르면 자동 결과로 돌아간다냥 (Ctrl+Z로 되돌린다냥)");
    }
}
