using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
// UseWindowsForms 때문에 겹치는 이름은 별칭으로
using CvPoint = OpenCvSharp.Point;
using CvRect = OpenCvSharp.Rect;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace NekoManga.App;

// 결과 창 식자 탭 — [⬚ 영역 다시 번역]: 끌어 잡은 상자만 읽어 번역·지우기·식자하거나 번역본의 그 자리를 가져옴 (Core PipelineRunner.Region)
// 지운 자리·가져온 그림은 손질 레이어에 얹고, 넣은 글과 같이 되돌리기 한 걸음으로 묶음
public partial class ResultWindow
{
    /// <summary>시험용: 영역 다시 번역의 러너 (null이면 창의 러너 — 여기서 만든 러너는 창이 안 놓음)</summary>
    internal static Func<PipelineRunner>? RegionRunnerFactory { get; private set; }

    private const int RegionMinPx = 12;   // 이보다 작은 상자는 안 받음 (그림 px)

    private bool _pickingRegion;          // 상자를 잡을 차례
    private CvPoint? _regionStart;        // 끄는 중이면 누른 자리 (그림 px)
    private Rectangle? _regionBox;        // 끄는 동안의 점선 상자
    private bool _regionHooked;           // 마우스 뺏김 처리를 달았음

    private readonly List<RegionMark> _regionMarks = [];   // 이 쪽에서 영역 다시 번역으로 넣은 글들 (쪽을 떠나면 놓음)

    /// <summary>영역 다시 번역으로 넣은 글 하나와 그 조각 (손질 걸음의 꼬리표 — 글이 있을지는 레이어에 조각이 있는지로 정함)</summary>
    private sealed class RegionMark(TextBlockInfo block) : IDisposable
    {
        /// <summary>글의 지금 모습 (고친 글을 뺐다 넣을 때 그 모습으로)</summary>
        public TextBlockInfo Block { get; set; } = block;
        /// <summary>조각 자리 (레이어 px)</summary>
        public CvRect At { get; set; }
        /// <summary>조각을 얹기 전·뒤의 레이어 (BGRA)</summary>
        public Mat? Before { get; set; }
        public Mat? After { get; set; }
        /// <summary>조각이 바꾼 픽셀 (8U)</summary>
        public Mat? Changed { get; set; }
        /// <summary>따라가기가 뺀 글 (사용자가 지운 글은 다시 안 넣음)</summary>
        public bool Taken { get; set; }

        public void Dispose() { Before?.Dispose(); After?.Dispose(); Changed?.Dispose(); }
    }

    /// <summary>[⬚ 영역 다시 번역] — 상자 고르기를 켜거나 끔</summary>
    private void BtnRegionTranslate_Click(object sender, RoutedEventArgs e)
    {
        if (_pickingRegion) { CancelRegionPick(); return; }
        if (_busy || _loading || _sidecar == null || _baseImg == null) return;
        if (JobRunning) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 끝난 뒤에 해 줘냥"); return; }
        // 손질 파일을 못 읽은 쪽은 빈 레이어로 덮지 않게 막음
        if (_retouchUnreadable) { TxtStatus.Text = Loc.T("손질 파일을 다른 프로그램이 쥐고 있어 못 읽었다냥 — 쪽을 다시 열어 줘냥"); return; }
        if (_letterPreview) { _letterPreview = false; Redraw(); }
        EndLetterEdit();
        _addingBlock = false;
        HookRegion();
        _pickingRegion = true;
        EditLayer.IsHitTestVisible = false;   // 풍선 상자 위에서 눌러도 그림이 받게
        ImageHost.Cursor = Cursors.Cross;
        BtnRegionTranslate.Appearance = Wpf.Ui.Controls.ControlAppearance.Primary;
        TxtStatus.Text = Loc.T("다시 번역할 말풍선을 끌어서 잡아 줘냥 (Esc = 그만두기)");
    }

    /// <summary>상자 고르기를 그만둠 (Esc·오른쪽 클릭·단추 다시 누름·탭 바꿈·쪽 넘김·마우스 뺏김)</summary>
    /// <param name="quiet">true면 상태 줄을 안 바꿈</param>
    private void CancelRegionPick(bool quiet = false)
    {
        if (!_pickingRegion && _regionStart == null) return;
        EndRegionPick();
        if (!quiet) TxtStatus.Text = Loc.T("영역 다시 번역을 그만뒀다냥");
    }

    /// <summary>고르기 상태를 끄고 커서·상자 층·단추를 되돌림</summary>
    private void EndRegionPick()
    {
        _pickingRegion = false;
        ClearRegionDrag();
        EditLayer.IsHitTestVisible = true;
        ImageHost.Cursor = null;
        BtnRegionTranslate.Appearance = Wpf.Ui.Controls.ControlAppearance.Secondary;
    }

    /// <summary>끄던 상자를 버림 (고르기는 그대로)</summary>
    private void ClearRegionDrag()
    {
        bool dragging = _regionStart != null;
        _regionStart = null;   // 먼저 비움 (마우스를 놓을 때 뺏김 처리가 다시 안 들어오게)
        if (_regionBox != null) { EditLayer.Children.Remove(_regionBox); _regionBox = null; }
        if (dragging && ImageHost.IsMouseCaptured) ImageHost.ReleaseMouseCapture();
    }

    /// <summary>끄는 중에 마우스를 뺏기면 그만두게 함 (한 번만 담)</summary>
    private void HookRegion()
    {
        if (_regionHooked) return;
        _regionHooked = true;
        ImageHost.LostMouseCapture += (_, _) => { if (_regionStart != null) CancelRegionPick(); };
    }

    /// <summary>상자 끌기 시작</summary>
    /// <param name="p">누른 자리 (그림 px)</param>
    internal void RegionDown(CvPoint p)
    {
        if (!_pickingRegion || _busy || _loading || _baseImg == null) return;
        HookRegion();
        _regionStart = p;
        ShowRegionPreview(p, p);
        ImageHost.CaptureMouse();
    }

    /// <summary>끄는 동안 점선 상자를 따라 그림</summary>
    /// <param name="p">지금 자리 (그림 px)</param>
    internal void RegionMove(CvPoint p)
    {
        if (_regionStart is not { } start) return;
        ShowRegionPreview(start, p);
    }

    /// <summary>놓으면 고르기를 끄고 그 상자로 돎 (작은 상자면 고르기를 이어 감)</summary>
    /// <param name="p">놓은 자리 (그림 px)</param>
    internal async Task RegionUp(CvPoint p)
    {
        if (_regionStart is not { } start) return;
        var box = RegionBoxOf(start, p);
        ClearRegionDrag();
        // 너무 작으면 상자만 버리고 다시 잡게 함
        if (box.Width < RegionMinPx || box.Height < RegionMinPx)
        {
            TxtStatus.Text = Loc.T("다시 번역할 말풍선을 끌어서 잡아 줘냥 (Esc = 그만두기)");
            return;
        }
        EndRegionPick();
        await RunRegionAsync(box);
    }

    /// <summary>입력: 두 점 (그림 px) / 반환: 둘을 감싼 상자</summary>
    private static CvRect RegionBoxOf(CvPoint a, CvPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X) + 1, Math.Abs(a.Y - b.Y) + 1);

    /// <summary>점선 상자를 그 자리에 둠 (상자 층을 다시 지어 빠졌으면 다시 넣음)</summary>
    private void ShowRegionPreview(CvPoint a, CvPoint b)
    {
        var r = RegionBoxOf(a, b);
        _regionBox ??= new Rectangle
        {
            Stroke = Brushes.OrangeRed,
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0x45, 0x00)),
            IsHitTestVisible = false,
        };
        if (_regionBox.Parent == null) EditLayer.Children.Add(_regionBox);
        Canvas.SetZIndex(_regionBox, 10);
        Canvas.SetLeft(_regionBox, r.X * _scale);
        Canvas.SetTop(_regionBox, r.Y * _scale);
        _regionBox.Width = Math.Max(1, r.Width * _scale);
        _regionBox.Height = Math.Max(1, r.Height * _scale);
    }

    /// <summary>고른 상자를 번역하거나 번역본에서 가져와 손질 레이어·글 목록에 넣음 (도는 동안 창을 막음)</summary>
    /// <param name="box">고른 상자 (식자 전 원고 px)</param>
    private async Task RunRegionAsync(CvRect box)
    {
        if (_busy || _loading || _closed || _sidecar == null || _baseImg == null) return;
        if (JobRunning) { TxtStatus.Text = Loc.T("작업이 도는 중이다냥 — 끝난 뒤에 해 줘냥"); return; }
        if (_retouchUnreadable) { TxtStatus.Text = Loc.T("손질 파일을 다른 프로그램이 쥐고 있어 못 읽었다냥 — 쪽을 다시 열어 줘냥"); return; }
        _busy = true;
        CancellationTokenSource? cts = null;
        CancellationToken ct = default;
        Mat? view = null;
        string? status = null;
        // 준비부터 끝까지 한 try 안에서 (어디서 실패해도 아래 finally가 바쁨을 풀고 상태 줄에 까닭을 남김)
        try
        {
            if (!EnsureRetouch()) { status = Loc.T("이 쪽은 손질 레이어를 쓸 수 없어 못 한다냥"); return; }
            var layer = _retouch!;
            var sidecar = _sidecar;
            var blocks = _letterBlocks.ToList();
            var scale = LetterScaleNow(sidecar, _baseImg);
            string source = !string.IsNullOrEmpty(_refs[_index].Source) ? _refs[_index].Source : sidecar.Source ?? "";
            var sources = _refs.Select(r => r.Source).Where(s => !string.IsNullOrEmpty(s)).ToList();

            // 번역본 쪽 고르기: 식자 정보의 짝 → 메인 창의 📚 폴더에서 찾기 → 못 찾으면 짝 표시가 없을 때만 번역
            bool marked = !string.IsNullOrEmpty(sidecar.Edition);
            string? donor = null, editionDir = null;
            if (marked && File.Exists(sidecar.Edition)) donor = sidecar.Edition;
            else if (MainWindow.EditionDirNow is { Length: > 0 } dir) editionDir = dir;
            // 짝 표시는 있는데 파일도 📚 폴더도 없음
            else if (marked) { status = Loc.T("번역본 쪽 파일을 못 찾았다냥 — 메인 창의 📚로 번역본 폴더를 다시 골라 줘냥"); return; }

            view = LetterDrawBase() ?? layer.View.Clone();   // 식자 전 그림 + 지운 조각 + 손질
            _redoCts?.Dispose();
            cts = _redoCts = new CancellationTokenSource();
            ct = cts.Token;
            ShowLoading(true, donor != null || editionDir != null ? Loc.T("번역본에서 가져오는 중이다냥…") : Loc.T("고른 자리의 글을 읽는 중이다냥"));
            using var alive = LongWork.Start();
            using var work = NekoManga.Core.Runtime.MemoryTrim.App.Hold();
            var runner = RegionRunnerFactory?.Invoke() ?? (_runner ??= new PipelineRunner(App.Settings));   // 러너는 창 수명 동안 다시 씀
            // 짝 표시가 없거나 파일이 없으면 이 창의 쪽들로 책 전체를 짝지어 이 쪽의 번역본 쪽을 찾음 (짝은 폴더마다 한 번)
            if (donor == null && editionDir != null && source.Length > 0)
                donor = await EditionPageAsync(editionDir, sources, source, ct);
            bool translate = donor == null && !marked;
            if (donor != null)
            {
                using var got = await runner.BringRegionAsync(view, box, donor, ct);
                // 창이 닫혔거나 쪽이 바뀌었으면 조각을 버림
                if (_closed || !ReferenceEquals(layer, _retouch)) return;
                // 표시 없는 쪽에서 못 가져왔으면 번역으로 넘어감
                if (!marked && got.Outcome != BringOutcome.Done) translate = true;
                else status = ApplyBring(got);
            }
            // 짝 표시가 있던 쪽인데 번역본 쪽을 못 찾음
            else if (marked) status = Loc.T("번역본 쪽 파일을 못 찾았다냥 — 메인 창의 📚로 번역본 폴더를 다시 골라 줘냥");
            // 번역본에서 만든 쪽이 아니거나 번역본에서 못 가져옴 → 번역
            if (translate)
            {
                if (editionDir != null) ShowLoading(true, Loc.T("고른 자리의 글을 읽는 중이다냥"));
                var progress = new Progress<string>(t => { if (!_closed && _busy) ShowLoading(true, t); });
                using var got = await runner.TranslateRegionAsync(view, box, blocks, scale, progress, ct);
                if (_closed || !ReferenceEquals(layer, _retouch)) return;
                status = ApplyRegion(got);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { status = Loc.T("취소했다냥 — 결과물은 그대로다냥"); }   // 고르기 안내가 남지 않게
        catch (Exception ex) { status = Loc.T("실패다냥: ") + ex.Message; }
        finally
        {
            _busy = false;
            ShowLoading(false);
            UpdateModeButtons();
            if (cts != null)
            {
                if (ReferenceEquals(_redoCts, cts)) _redoCts = null;
                cts.Dispose();
            }
            view?.Dispose();
            DisposeRunnerIfClosed();
            if (!_closed && status != null) TxtStatus.Text = status;
        }
    }

    private string? _pairsDir;                       // 짝지어 둔 번역본 폴더
    private Dictionary<string, string>? _pairs;      // 원고 → 번역본 쪽 (그 폴더로 짝지은 것)
    private HashSet<string>? _pairsAsked;            // 짝지을 때 넣은 원고들

    /// <summary>번역본 폴더에서 이 원고의 쪽을 찾음 (폴더마다 책 전체를 한 번만 짝짓고 창이 닫힐 때까지 기억)</summary>
    /// <returns>번역본 쪽 경로, 없으면 null</returns>
    private async Task<string?> EditionPageAsync(string dir, List<string> sources, string source, CancellationToken ct)
    {
        // 폴더가 바뀌었거나 짝지을 때 없던 원고면 다시 짝지음
        if (_pairsDir != dir || _pairs == null || _pairsAsked == null || !_pairsAsked.Contains(source))
        {
            var all = sources.Append(source).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var map = await Task.Run(() => PipelineRunner.PairEdition(dir, all, ct), ct);
            _pairsDir = dir;
            _pairs = new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
            _pairsAsked = new HashSet<string>(all, StringComparer.OrdinalIgnoreCase);
        }
        return _pairs.TryGetValue(source, out var donor) ? donor : null;
    }

    /// <summary>번역 결과를 레이어·글 목록에 넣음 (레이어와 새 글은 되돌리기 한 걸음)</summary>
    /// <returns>상태 줄 글</returns>
    private string ApplyRegion(RegionResult r)
    {
        // 번역을 못 받았거나 글을 못 읽었으면 아무것도 안 바꿈
        if (r.Outcome == RegionOutcome.NoTranslation)
        {
            var read = r.Read.ReplaceLineEndings(" ");
            return Loc.F($"번역을 못 받았다냥 (읽은 글: {read})");
        }
        if (r.Outcome == RegionOutcome.NoText) return Loc.T("그 자리에서 글을 못 읽었다냥 — 상자를 글자에 맞춰 다시 잡아 줘냥");
        string covered = Loc.T("그 자리는 이미 있는 글 상자 안이다냥 — 그 글을 숨기거나 지운 뒤 다시 잡아 줘냥");
        // 이미 있는 글 상자 아래라 지울 것이 없으면 아무것도 안 바꿈
        if (r.Outcome == RegionOutcome.Covered || r.Block == null || r.Patch == null) return covered;
        LetterCommon();   // 바꾸기 전 블록·바탕으로 공통 크기를 고정 (다른 풍선 크기가 안 바뀌게)
        var swap = PatchLayer(r.Patch, r.Alpha, r.Area, r.Block);
        // 레이어에 얹힌 것이 없으면 글도 안 넣음
        if (swap == null) return covered;
        PushLetterUndo("", swap);
        _letterBlocks.Add(r.Block);
        _letterDirty = true;
        int i = _letterBlocks.Count - 1;
        RefreshBlockCombo();
        SelectBlock(i);
        RefreshLetter();
        return Loc.T("한 곳을 번역해 넣었다냥 — 마음에 안 들면 Ctrl+Z");
    }

    /// <summary>번역본에서 가져온 조각을 레이어에 넣음 (글 목록은 그대로)</summary>
    /// <returns>상태 줄 글</returns>
    private string ApplyBring(BringResult r)
    {
        switch (r.Outcome)
        {
            case BringOutcome.Unreadable: return Loc.T("번역본 쪽 파일을 못 읽었다냥");
            case BringOutcome.NotAligned: return Loc.T("번역본 쪽과 겹쳐 맞추지 못했다냥");
            case BringOutcome.Outside: return Loc.T("그 자리는 번역본에 없다냥");
        }
        LetterCommon();
        var swap = PatchLayer(r.Patch, r.Alpha, r.Area, null);
        // 바뀐 픽셀이 없으면 걸음을 안 남김
        if (swap == null) return Loc.T("그 자리는 이미 번역본과 같다냥");
        PushLetterUndo("", swap);
        RefreshLetter();
        return Loc.T("번역본에서 한 곳을 가져왔다냥 — 마음에 안 들면 Ctrl+Z");
    }

    /// <summary>조각을 손질 레이어에 얹고 그 변화를 되돌리기 조각으로 떠 둠</summary>
    /// <param name="block">같이 넣는 글 (손질 탭의 되돌리기가 따라가게 걸음에 닮), 번역본 가져오기는 null</param>
    /// <returns>바뀐 조각, 얹을 것이 없으면 null</returns>
    private LayerSwap? PatchLayer(Mat? patch, Mat? alpha, CvRect area, TextBlockInfo? block)
    {
        if (patch == null || alpha == null || _retouch == null) return null;
        using var before = new Mat(_retouch.Layer, area).Clone();
        var mark = block == null ? null : new RegionMark(block);
        var at = _retouch.ApplyPatch(patch, alpha, area, mark);
        if (at.Width <= 0) { mark?.Dispose(); return null; }
        var after = new Mat(_retouch.Layer, at).Clone();
        if (mark != null)
        {
            // 조각이 바꾼 픽셀을 떠 둠 (레이어에 조각이 있는지 가리는 데 씀)
            mark.At = at;
            mark.Before = before.Clone();
            mark.After = after.Clone();
            mark.Changed = ChangedPixels(before, after);
            // 바꾼 픽셀이 없으면 따라갈 것도 없음
            if (Cv2.CountNonZero(mark.Changed) > 0) _regionMarks.Add(mark);
            else { mark.Dispose(); mark = null; }
        }
        var swap = new LayerSwap(at, before.Clone(), after, null, Text: block != null, Region: mark);
        // 글과 같이 바뀐 조각은 고친 글을 버리고 떠날 때 같이 되돌림
        if (block != null) _layerSinceSave.Add(new LayerSwap(swap.At, swap.Before.Clone(), swap.After.Clone(), null));
        LayerChanged(at);
        return swap;
    }

    /// <summary>입력: 같은 크기의 BGRA 둘 / 반환: 다른 픽셀 (8U, 호출자가 해제)</summary>
    private static Mat ChangedPixels(Mat a, Mat b)
    {
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        var changed = new Mat();
        Cv2.InRange(diff, Scalar.All(0), Scalar.All(0), changed);
        Cv2.BitwiseNot(changed, changed);
        return changed;
    }

    /// <summary>입력: 넣은 글 / 반환: 그 조각이 지금 레이어에 있는지 (조각이 바꾼 픽셀이 얹은 뒤 모습에 더 많이 맞으면)</summary>
    private bool OnLayer(RegionMark mark)
    {
        if (_retouch == null || mark.Before == null || mark.After == null || mark.Changed == null) return false;
        using var now = new Mat(_retouch.Layer, mark.At);
        using var asAfter = ChangedPixels(now, mark.After);
        using var asBefore = ChangedPixels(now, mark.Before);
        // 같은 픽셀 = 다른 픽셀의 반대, 조각이 바꾼 자리만 셈
        Cv2.BitwiseNot(asAfter, asAfter);
        Cv2.BitwiseNot(asBefore, asBefore);
        Cv2.BitwiseAnd(asAfter, mark.Changed, asAfter);
        Cv2.BitwiseAnd(asBefore, mark.Changed, asBefore);
        return Cv2.CountNonZero(asAfter) > Cv2.CountNonZero(asBefore);
    }

    /// <summary>손질 탭의 되돌리기·다시 하기가 영역 다시 번역의 걸음이었으면 넣은 글을 레이어에 맞춤</summary>
    /// <returns>알릴 글, 그 걸음이 아니거나 글이 안 바뀌었으면 null</returns>
    private string? FollowRegion()
    {
        if (_retouch?.Moved is not { Tag: RegionMark mark } moved || !_regionMarks.Contains(mark)) return null;
        int change = SyncRegion(mark, stepOwns: false, restored: false);
        if (change == 0) return null;
        _layerSinceSave.Add(new LayerSwap(moved.At, moved.Before.Clone(), new Mat(_retouch.Layer, moved.At).Clone(), null));
        return change > 0 ? Loc.T("넣은 글도 다시 넣었다냥") : Loc.T("넣은 글도 같이 뺐다냥");
    }

    /// <summary>넣은 글이 목록에 있을지를 레이어의 조각으로 맞춤 (조각이 있으면 글도 있고, 없으면 글도 없음)</summary>
    /// <param name="mark">넣은 글</param>
    /// <param name="stepOwns">식자 탭이 그 걸음을 되돌림 (글이 빠진 것을 따라가기가 뺀 것으로 침)</param>
    /// <param name="restored">식자 탭이 글 목록을 옛 모습으로 갈아 끼움 (글을 옛 레코드에서 다시 찾음)</param>
    /// <returns>+1 = 다시 넣음, −1 = 뺌, 0 = 그대로</returns>
    private int SyncRegion(RegionMark mark, bool stepOwns, bool restored)
    {
        if (!_regionMarks.Contains(mark)) return 0;
        bool present = OnLayer(mark);
        int i = restored ? FindRestoredBlock(mark) : _letterBlocks.FindIndex(b => ReferenceEquals(b, mark.Block));
        if (i >= 0) mark.Block = _letterBlocks[i];   // 지금 목록의 레코드를 따라감
        int change;
        if (present && i < 0)
        {
            // 사용자가 지운 글은 다시 안 넣음
            if (!mark.Taken) return 0;
            _letterBlocks.Add(mark.Block);
            mark.Taken = false;
            i = _letterBlocks.Count - 1;
            change = 1;
        }
        else if (!present && i >= 0)
        {
            mark.Block = _letterBlocks[i];   // 고친 글이면 그 모습으로 다시 넣게
            _letterBlocks.RemoveAt(i);
            mark.Taken = true;
            _editBlock = -1;
            i = Math.Min(i, _letterBlocks.Count - 1);
            change = -1;
        }
        else
        {
            // 둘 다 있으면 다음에 빠질 때 다시 셈, 식자 탭이 그 걸음을 되돌려 둘 다 빠졌으면 따라가기가 뺀 것으로 침
            if (present) mark.Taken = false;
            else if (stepOwns) mark.Taken = true;
            return 0;
        }
        _letterDirty = true;
        _letterStale = true;
        RefreshBlockCombo();
        if (i >= 0) SelectBlock(i);
        return change;
    }

    /// <summary>쪽을 떠남 — 넣은 글들의 조각을 놓음</summary>
    private void ForgetRegions()
    {
        foreach (var mark in _regionMarks) mark.Dispose();
        _regionMarks.Clear();
    }

    /// <summary>식자 탭의 되돌리기·다시 하기 뒤 — 넣은 글마다 레이어에 맞춤</summary>
    /// <param name="own">되돌린 걸음이 바꾼 조각의 글 (없으면 null)</param>
    private void SyncRegionsAfterRestore(RegionMark? own)
    {
        foreach (var mark in _regionMarks.ToList()) SyncRegion(mark, stepOwns: ReferenceEquals(mark, own), restored: true);
    }

    /// <summary>옛 목록으로 갈아 끼운 뒤 넣은 글을 찾음: 같은 레코드 → 같은 원문·상자의 넣은 글 → 같은 원문의 넣은 글이 하나뿐이면 그것 (다른 글이 쥔 레코드는 뺌)</summary>
    /// <returns>목록에서의 차례, 없으면 -1</returns>
    private int FindRestoredBlock(RegionMark mark)
    {
        var block = mark.Block;
        int i = _letterBlocks.FindIndex(b => ReferenceEquals(b, block));
        if (i >= 0) return i;
        bool Free(TextBlockInfo b) => b.Added && b.SourceText == block.SourceText && !_regionMarks.Any(m => m != mark && ReferenceEquals(m.Block, b));
        i = _letterBlocks.FindIndex(b => Free(b) && b.X1 == block.X1 && b.Y1 == block.Y1 && b.X2 == block.X2 && b.Y2 == block.Y2);
        if (i >= 0) return i;
        var same = Enumerable.Range(0, _letterBlocks.Count).Where(k => Free(_letterBlocks[k])).ToList();
        return same.Count == 1 ? same[0] : -1;
    }

    /// <summary>식자 탭이 글 레코드를 바꿈 — 넣은 글이면 새 레코드를 따라감</summary>
    private void RegionBlockReplaced(TextBlockInfo old, TextBlockInfo now)
    {
        foreach (var mark in _regionMarks)
            if (ReferenceEquals(mark.Block, old)) mark.Block = now;
    }

    /// <summary>사용자가 넣은 글을 지움 — 다시 안 넣음 (따라가기가 뺀 글만 다시 넣음)</summary>
    private void RegionBlockRemoved(TextBlockInfo block)
    {
        foreach (var mark in _regionMarks)
            if (ReferenceEquals(mark.Block, block)) mark.Taken = false;
    }
}
