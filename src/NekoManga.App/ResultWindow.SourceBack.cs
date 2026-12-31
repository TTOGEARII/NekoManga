using System.Windows;
using NekoManga.Core;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using CvRect = OpenCvSharp.Rect;

namespace NekoManga.App;

// 결과 창 식자 탭 — [원문으로 되돌리기] ↔ [번역으로 되돌리기]: 고른 글을 숨기고 원고의 글을 손질 레이어에 되살림 (자리를 고르는 규칙은 Core SourceBack)
public partial class ResultWindow
{
    /// <summary>글과 같이 바뀐 손질 조각 (되돌리기·다시 실행이 둘을 같이 옮기게)</summary>
    /// <param name="Turn">그 걸음이 바꾼 글 (null = 원문 되살리기와 상관없는 조각)</param>
    /// <param name="Text">글과 같이 바뀌는 조각 (고친 글을 버리고 떠나면 같이 되돌림)</param>
    /// <param name="Region">영역 다시 번역으로 넣은 글 (손질 탭의 되돌리기가 따라감), 아니면 null</param>
    private sealed record LayerSwap(CvRect At, Mat Before, Mat After, KeptTexts.Turn? Turn, bool Text = true, RegionMark? Region = null) : IDisposable
    {
        public void Dispose() { Before.Dispose(); After.Dispose(); }
    }

    /// <summary>식자 탭 되돌리기의 한 걸음 — 그때의 블록들과, 있으면 같이 바뀐 손질</summary>
    private sealed record LetterStep(TextBlockInfo[] Blocks, int Selected, LayerSwap? Swap = null);

    /// <summary>글을 마지막으로 저장한 뒤 글과 같이 바뀐 손질의 조각들 (글을 버리고 떠날 때 손질도 그때로 되돌림)</summary>
    private readonly List<LayerSwap> _layerSinceSave = [];

    /// <summary>원문으로 되돌린 글들 (쪽을 읽을 때 저장된 글에서 시작)</summary>
    private KeptTexts _kept = new([]);

    /// <summary>손질 탭의 되돌리기·다시 하기가 글의 걸음이었으면 그 글의 표시도 따라가게 함</summary>
    /// <returns>알릴 글 (글의 걸음이 아니면 null)</returns>
    private string? FollowKept(bool redo)
    {
        if (_retouch?.Moved is { Tag: RegionMark }) return FollowRegion();   // 영역 다시 번역의 걸음
        if (_retouch?.Moved is not { Tag: KeptTexts.Turn step } moved) return null;
        var turn = redo ? step : step.Undone();
        _layerSinceSave.Add(new LayerSwap(moved.At, moved.Before.Clone(), new Mat(_retouch.Layer, moved.At).Clone(), turn));
        _kept.Note(turn);
        if (!_kept.Sync(_letterBlocks)) return null;
        _letterDirty = true;
        int selected = CmbBlocks.SelectedIndex;
        RefreshBlockCombo();
        if (selected >= 0) SelectBlock(selected);
        return _kept.Has(turn) ? Loc.T("그 글은 다시 원문으로 보인다냥") : Loc.T("그 글은 다시 번역으로 보인다냥");
    }

    /// <summary>단추의 글과 보임을 고른 글에 맞춤 (직접 넣은 글은 원문이 없음)</summary>
    private void ShowSourceButton(TextBlockInfo? b)
    {
        BtnBlockSource.Visibility = b is { Added: false } ? Visibility.Visible : Visibility.Collapsed;
        BtnBlockHide.Visibility = b?.KeptSource == true ? Visibility.Collapsed : Visibility.Visible;   // 원문으로 되돌린 글은 [번역으로 되돌리기]로만
        BtnBlockSource.Content = b?.KeptSource == true ? Loc.T("번역으로 되돌리기") : Loc.T("원문으로 되돌리기");
        BtnBlockSource.ToolTip = b?.KeptSource == true ? Loc.T("되살린 원문을 걷고 번역을 다시 보인다냥") : Loc.T("이 글의 번역을 빼고 원고의 글을 그대로 되살린다냥 (다시 돌려도 원문으로 남는다냥)");
    }

    /// <summary>[원문으로 되돌리기]·[번역으로 되돌리기]</summary>
    private void BtnBlockSource_Click(object sender, RoutedEventArgs e)
    {
        int i = CmbBlocks.SelectedIndex;
        if (_busy || _loading || i < 0 || i >= _letterBlocks.Count || _letterBlocks[i].Added || _sidecar == null || _baseImg == null) return;
        // 손질 파일을 못 읽은 쪽은 빈 레이어로 덮지 않게 막음 (손질 탭과 같음)
        if (_retouchUnreadable) { TxtStatus.Text = Loc.T("손질 파일을 다른 프로그램이 쥐고 있어 못 읽었다냥 — 쪽을 다시 열어 줘냥"); return; }
        var b = _letterBlocks[i];
        bool back = !b.KeptSource;
        if (!EnsureRetouch() || (back && !EnsureOriginal())) return;   // 까닭은 상태 줄에
        using var area = back ? SourceAreaOf(i) : KeptAreaOf(i);
        if (area == null && back)
        {
            TxtStatus.Text = Loc.T("이 글의 원문 자리를 찾지 못했다냥 — 옮긴 글이면 손질 탭의 되살리기(Y)로 칠해 줘냥");
            return;
        }
        var turn = KeptTexts.TurnOf(_letterBlocks, i, back);
        LayerSwap? swap = null;   // 레이어에 걷을 것이 없으면 글만 바꿈
        if (area != null)
        {
            var before = new Mat(_retouch!.Layer, area.At).Clone();
            if (back) area.Put(_retouch, _retouchOriginal!, turn); else area.Take(_retouch, turn);
            swap = new LayerSwap(area.At, before, new Mat(_retouch.Layer, area.At).Clone(), turn);
            _layerSinceSave.Add(new LayerSwap(swap.At, swap.Before.Clone(), swap.After.Clone(), turn));
        }
        PushLetterUndo("", swap);
        _kept.Note(turn);
        _kept.Sync(_letterBlocks);
        _letterDirty = true;
        if (_editBlock == i) _editBlock = -1;
        if (area != null) LayerChanged(area.At);
        RefreshBlockCombo();
        SelectBlock(i);
        RefreshLetter();
        TxtStatus.Text = back ? Loc.T("원문으로 되돌렸다냥 — [번역으로 되돌리기]나 Ctrl+Z로 무른다냥") : Loc.T("번역으로 되돌렸다냥");
    }

    /// <summary>그 글의 원문을 되살릴 자리 (원고를 준비한 뒤에 부름, 호출자가 해제)</summary>
    /// <returns>자리, 지워진 것이 없으면 null</returns>
    private SourceBack? SourceAreaOf(int i) => SourceBack.AreaOf(_baseImg!, _retouchOriginal!, PlaceOf(i), OtherTexts(i), _retouchKeep);

    /// <summary>되살린 원문이 놓여 있는 자리 (호출자가 해제) — 원고를 못 쓰는 장(채색함·원고를 옮김)은 그 글 둘레에 칠해진 손질</summary>
    /// <returns>자리, 놓인 것이 없으면 null</returns>
    private SourceBack? KeptAreaOf(int i) =>
        (LoadOriginal() == null ? SourceAreaOf(i) : null) ?? (_retouch == null ? null : SourceBack.PaintedOf(_retouch.Layer, PlaceOf(i), OtherTexts(i)));

    /// <summary>입력: 글의 차례 / 반환: 그 상자 (식자 전 원고의 px)</summary>
    private CvRect PlaceOf(int i)
    {
        var scale = LetterScaleNow(_sidecar!, _baseImg!);
        return SourceBack.PlaceOf(_letterBlocks[i], scale.X, scale.Y);
    }

    /// <summary>입력: 글의 차례 / 반환: 지운 그대로 둘 다른 글의 상자들</summary>
    private List<CvRect> OtherTexts(int i)
    {
        var scale = LetterScaleNow(_sidecar!, _baseImg!);
        return SourceBack.OthersOf(_letterBlocks, i, scale.X, scale.Y);
    }

    /// <summary>되돌리기·다시 실행: 글과 같이 바뀐 손질도 옮김 (그 뒤에 덧칠한 것은 남음)</summary>
    private void SwapLayer(LayerSwap swap, bool redo)
    {
        if (!EnsureRetouch()) return;
        var (from, to) = redo ? (swap.Before, swap.After) : (swap.After, swap.Before);
        var turn = redo ? swap.Turn : swap.Turn?.Undone();
        if (swap.Text) _layerSinceSave.Add(new LayerSwap(swap.At, from.Clone(), to.Clone(), turn));
        // 레이어 걸음의 꼬리표: 원문 되살리기의 글, 아니면 영역 다시 번역의 글 (손질 탭의 되돌리기가 따라가게)
        object? tag = turn != null ? turn : swap.Region;
        _retouch!.Swap(from, to, swap.At, tag);
        if (turn != null) _kept.Note(turn);
        LayerChanged(swap.At);
    }

    /// <summary>식자 탭에서 손질이 바뀐 뒤 화면 비트맵과 저장 표시를 맞춤</summary>
    private void LayerChanged(CvRect at)
    {
        Push(at);
        RetouchChanged();
    }

    /// <summary>고친 글을 버릴 때 같이 바뀐 손질도 글을 저장한 때로 되돌림 (안 되돌리면 되살린 원문 위에 번역이 그려짐)</summary>
    private void RevertLayerSinceSave()
    {
        if (_retouch != null)
            for (int k = _layerSinceSave.Count - 1; k >= 0; k--)
            {
                var swap = _layerSinceSave[k];
                _retouch.Swap(swap.After, swap.Before, swap.At);
                if (swap.Turn != null) _kept.Note(swap.Turn.Undone());
                Push(swap.At);
            }
        _kept.Sync(_letterBlocks);   // 손질을 못 남겨 이 장에 머물 때도 글과 그림이 맞게
        if (_layerSinceSave.Count > 0) _retouchFileStale = _letterStale = true;
        ForgetLayerSinceSave();
    }

    /// <summary>글을 저장했거나 쪽을 떠남 — 지금까지의 손질은 저장된 글과 맞음</summary>
    private void ForgetLayerSinceSave()
    {
        foreach (var swap in _layerSinceSave) swap.Dispose();
        _layerSinceSave.Clear();
    }

    /// <summary>되돌리기 기록을 비움 (쥔 손질 조각을 놓음)</summary>
    private static void ClearSteps(List<LetterStep> steps)
    {
        foreach (var s in steps) s.Swap?.Dispose();
        steps.Clear();
    }

    /// <summary>[손질 모두 지우기]와 다시 그린 자리 고르기가 건드려도 되는 자리 — 원문으로 되돌린 글의 자리는 뺌 (그 글은 식자 탭에서 바꿈)</summary>
    /// <returns>마스크 (8U, 그림 크기, 호출자가 해제), 되돌린 글이 없으면 null (전부)</returns>
    private Mat? ClearableMask()
    {
        if (_baseImg == null || _sidecar == null || !_letterBlocks.Any(b => b.KeptSource)) return null;
        var mask = new Mat(_baseImg.Size(), MatType.CV_8UC1, Scalar.All(255));
        for (int i = 0; i < _letterBlocks.Count; i++)
        {
            if (!_letterBlocks[i].KeptSource) continue;
            using var area = KeptAreaOf(i);
            area?.Leave(mask);
        }
        return mask;
    }
}
