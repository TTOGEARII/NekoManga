using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>글 자리끼리 갈아 끼울 한 자리 (전의 방식이 못 옮긴 자리)</summary>
/// <param name="Site">자리 번호 (옮길 자리 계획의 차례)</param>
/// <param name="Window">갈아 끼울 픽셀이 든 창 (쪽 좌표)</param>
/// <param name="Shift">그 자리만의 어긋남: 받는 쪽 (x, y)에 주는 쪽 (x + Shift.X, y + Shift.Y)를 얹음</param>
/// <param name="Mask">번역본으로 바꿀 픽셀 (Window 크기)</param>
/// <param name="Erase">흰 바탕에서 둘레 바탕색으로 지울 받는 쪽 글 (Window 크기, null이면 없음 — 원문 자리도 번역본으로 바꿈)</param>
internal sealed record RegionSwap(int Site, Rect Window, Point Shift, Mat Mask, Mat? Erase = null) : IDisposable
{
    public void Dispose()
    {
        Mask.Dispose();
        Erase?.Dispose();
    }
}

// 번역본의 말풍선 옮기기: 글 자리 짝짓기 — 전의 방식이 못 옮긴 자리만, 두 판의 글자 감지 자리끼리 갈아 끼움 (조각을 크게 안 잡음)
internal static partial class EditionOverlay
{
    /// <summary>자리마다 어긋남을 재는 둘레 (px)</summary>
    private const int SwapPad = 160;
    /// <summary>둘레의 윤곽이 이만큼 맞아야 갈아 끼움, 옮겨 맞출 때는 안 옮긴 것보다 이만큼 더 맞아야 함</summary>
    private const double SwapMatch = 0.3, SwapGain = 0.1;
    /// <summary>윤곽으로 세는 세기와 판정에 필요한 윤곽 픽셀 수, 위상 상관 후보 둘레에서 더 찾는 폭 (px)</summary>
    private const float SwapEdgeOn = 4;
    private const int SwapEdgePixels = 1500, SwapSearch = 2;
    /// <summary>번역본 글로 보는 거리 (블록 상자에서 px), 갈아 끼울 때 글 자리를 넓히는 폭 (px), 받는 쪽 글로 보는 블록 상자 둘레 (px)</summary>
    private const int SwapGrab = 24, SwapGrow = 6, SwapOwn = 8;
    /// <summary>번역본 새 글이 검열 감지 자리에 이 몫 넘게 들면 그 자리는 그대로, 다른 블록 상자에 이 몫 넘게 걸친 덩어리는 그 블록의 글</summary>
    private const double SwapCensor = 0.05, SwapOther = 1 / 3.0;
    /// <summary>그 자리만 어긋난 블록: 그대로가 이만큼 맞으면 안 잼, 다른 어긋남이 이만큼 맞고 이 px 넘게 옮겨져야 함</summary>
    private const double MovedStill = 0.5, MovedMatch = 0.4;
    private const int MovedMin = 3;
    /// <summary>번역본 새 글이 받는 쪽 글의 이 몫은 돼야 함 (적으면 다른 자리를 당겨 온 것), 받는 쪽 먹이 번역본에 이 몫 넘게 남으면 두 판에 같은 글</summary>
    private const double SwapEvidence = 0.3, SwapSame = 0.6;
    /// <summary>바탕을 견줄 때 이만큼 다른 픽셀을 다른 것으로 셈</summary>
    private const int SwapBackgroundDiff = 40;
    /// <summary>비침: 번역본이 밝은 픽셀이 이 몫, 어느 쪽으로든 다른 픽셀이 이 몫을 넘으면 원문 꼴로 다른 바탕이 비침</summary>
    private const double SwapLighter = 0.1, SwapChanged = 0.25;
    /// <summary>풍선 테두리로 보는 글 곁 (px), 받는 쪽 글 가장자리 (px), 번역본 글의 테 (px — 흰 테·그림자), 번역본 글 둘레로 보는 폭 (px)</summary>
    private const int SwapNear = 40, SwapRim = 2, SwapDonorRim = 9, SwapAround = 4;
    /// <summary>흰 바탕: 받는 쪽 글 둘레가 이 몫, 번역본 글 둘레가 이 몫 넘게 SwapWhite 이상이면 원문은 둘레 바탕색으로 지우고 번역본 글 획만 얹음</summary>
    private const double SwapPlain = 0.95, SwapPlainDonor = 0.9;
    private const int SwapWhite = 235;
    /// <summary>굵은 검은 덩어리: 이 반 굵기(px)보다 가는 것은 글 획, 남은 것이 이 넓이(px)면 막대·칠</summary>
    private const int SwapThick = 7, SwapThickArea = 150;

    /// <summary>전의 방식이 못 옮긴 자리를 두 판의 글자 감지 자리끼리 갈아 끼울 자리로 정함</summary>
    /// <remarks>자리마다 두 판의 글을 뺀 둘레 윤곽으로 그 자리만의 어긋남을 재고(칸이 옮겨진 판), 맞을 때만
    /// 받는 쪽 글 자리 ∪ 그 곁의 번역본 글 자리(어긋남만큼 당긴 것)를 조금 넓혀 번역본으로 바꿈.
    /// 번역본 글이 없거나, 다른 블록에 걸치거나, 창 끝까지 이어지거나, 검열 감지 자리에 들면 그 자리는 그대로 (막대 꼴 덩어리는 글로 안 봄)</remarks>
    /// <param name="basePage">받는 쪽</param>
    /// <param name="donorPage">겹쳐 맞춘 주는 쪽 (같은 크기)</param>
    /// <param name="valid">주는 쪽 그림이 있는 자리 (null이면 전부)</param>
    /// <param name="baseMask">받는 쪽 글 마스크</param>
    /// <param name="sites">옮길 자리 계획의 자리 상자 (전부)</param>
    /// <param name="left">갈아 끼워 볼 자리 번호</param>
    /// <param name="donorMask">주는 쪽 글 마스크 (주는 쪽 그림에 글자 감지기를 돌린 것)</param>
    /// <param name="censor">주는 쪽 검열 감지 마스크 (없으면 null)</param>
    /// <param name="why">진단용: 자리마다 그만둔 까닭을 여기에 적음 (null이면 안 적음)</param>
    /// <param name="bars">옮길 자리 계획이 막대로 본 자리 (겹쳐 맞춘 번역본 좌표, 없으면 null — 어느 걸음으로도 안 옮김)</param>
    /// <returns>갈아 끼울 자리 (못 한 자리는 빠짐)</returns>
    internal static List<RegionSwap> SwapRegions(Mat basePage, Mat donorPage, Mat? valid, Mat baseMask, IReadOnlyList<Rect> sites, IEnumerable<int> left, Mat donorMask, Mat? censor,
        List<string>? why = null, Mat? bars = null)
    {
        var swaps = new List<RegionSwap>();
        using var a = ToGray(basePage);
        using var b = ToGray(donorPage);
        if (a.Size() != b.Size() || donorMask.Size() != a.Size()) return swaps;
        var page = new Rect(0, 0, a.Width, a.Height);
        using var ea = EdgeOf(a);
        using var eb = EdgeOf(b);
        // 두 판 다 글 자리가 아닌 픽셀 (어긋남은 그림으로만 잼)
        using var notBase = new Mat();
        using var notDonor = new Mat();
        using (var k15 = Ellipse(15))
        {
            Cv2.Dilate(baseMask, notBase, k15);
            Cv2.Dilate(donorMask, notDonor, k15);
        }
        Cv2.BitwiseNot(notBase, notBase);
        Cv2.BitwiseNot(notDonor, notDonor);
        try
        {
            foreach (int i in left)
            {
                var r = sites[i] & page;
                if (r.Width < 2 || r.Height < 2) continue;
                var win = Grow(r, SwapPad) & page;
                if (FitShift(ea, eb, notBase, notDonor, r, win) is not { } s) { why?.Add($"skip {i} no fit"); continue; }   // loc:none
                if (SwapMask(a, b, valid, baseMask, donorMask, censor, bars, sites, i, win, s, page, out var erase, out var reason) is { } mask) swaps.Add(new RegionSwap(i, win, s, mask, erase));
                else why?.Add($"skip {i} shift={s.X},{s.Y} {reason}");   // loc:none
            }
        }
        // 도중에 실패하면 지은 것을 놓고 넘김
        catch
        {
            foreach (var w in swaps) w.Dispose();
            throw;
        }
        return swaps;
    }

    /// <summary>갈아 끼울 자리를 얹음: 창마다 주는 쪽을 그 자리의 어긋남만큼 당겨 마스크 안쪽만</summary>
    /// <param name="basePage">받는 쪽 (여기에 얹음)</param>
    /// <param name="donorPage">얹을 주는 쪽 (겹쳐 맞추고 밝기 틀을 맞춘 것)</param>
    /// <param name="keep">덮지 않을 픽셀 (이미 옮긴 자리, 쪽 크기 — null이면 없음)</param>
    internal static void PasteSwaps(Mat basePage, Mat donorPage, IEnumerable<RegionSwap> swaps, Mat? keep = null)
    {
        var all = swaps.ToList();
        // 흰 바탕의 원문은 둘레 바탕색으로 지움 — 다 지운 뒤에 얹음 (뒤 자리의 지우기가 앞 자리에 얹은 글을 지우지 않게)
        foreach (var w in all)
        {
            if (w.Erase == null) continue;
            using var baseWin = new Mat(basePage, w.Window);
            using var erase = w.Erase.Clone();
            if (keep != null)
                using (var kept = new Mat(keep, w.Window)) erase.SetTo(Scalar.All(0), kept);
            FillFromSurround(baseWin, erase);
        }
        foreach (var w in all)
        {
            using var baseWin = new Mat(basePage, w.Window);
            using var donorWin = PulledWindow(donorPage, w.Window, w.Shift, 255);
            using var mask = w.Mask.Clone();
            if (keep != null)
                using (var kept = new Mat(keep, w.Window)) mask.SetTo(Scalar.All(0), kept);
            Paste(baseWin, donorWin, mask);
        }
    }

    /// <summary>mask 자리를 그 둘레(4px 고리)의 밝은 픽셀 평균색으로 칠함 (둘레에 밝은 픽셀이 없으면 흰색)</summary>
    private static void FillFromSurround(Mat img, Mat mask)
    {
        if (Cv2.CountNonZero(mask) == 0) return;
        using var ring = new Mat();
        using (var k = Ellipse(9)) Cv2.Dilate(mask, ring, k);
        using (var inner = new Mat())
        {
            Cv2.BitwiseNot(mask, inner);
            Cv2.BitwiseAnd(ring, inner, ring);
        }
        using (var gray = ToGray(img))
        using (var light = new Mat())
        {
            Cv2.Threshold(gray, light, 199, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(ring, light, ring);
        }
        img.SetTo(Cv2.CountNonZero(ring) > 0 ? Cv2.Mean(img, ring) : Scalar.All(255), mask);
    }

    /// <summary>한 자리의 어긋남: 둘레(두 판의 글 자리 뺌) 윤곽이 위상 상관으로 찾은 이동에서 뚜렷이 더 맞으면 그 이동, 그대로가 맞으면 그대로</summary>
    /// <returns>어긋남 (맞는 것이 없으면 null)</returns>
    private static Point? FitShift(Mat ea, Mat eb, Mat notBase, Mat notDonor, Rect r, Rect win)
    {
        double still = SwapAgreement(ea, eb, notBase, notDonor, win, new Point(0, 0), out bool judged);
        // 둘레에 윤곽이 적으면 못 맞춤
        if (!judged) return null;
        var best = BestMove(ea, eb, notBase, notDonor, win);
        var wide = best.Agree >= SwapMatch && best.Agree >= still + SwapGain ? best.Move : still >= SwapMatch ? new Point(0, 0) : (Point?)null;
        // 글 바로 곁(풍선 테두리)이 뚜렷이 다른 쪽을 가리키면 그쪽 — 칸은 옮겨졌어도 풍선은 제자리인 판이 있음 (곁이 애매하면 둘레를 따름)
        var near = Grow(r, SwapNear) & new Rect(0, 0, ea.Width, ea.Height);
        double nearStill = SwapAgreement(ea, eb, notBase, notDonor, near, new Point(0, 0), out bool nearJudged);
        if (!nearJudged || best.Agree <= -1) return wide;
        double nearMoved = SwapAgreement(ea, eb, notBase, notDonor, near, best.Move, out bool movedJudged);
        if (!movedJudged) return wide;
        if (nearStill >= SwapMatch && nearStill >= nearMoved + SwapGain) return new Point(0, 0);
        if (nearMoved >= SwapMatch && nearMoved >= nearStill + SwapGain) return best.Move;
        return wide;
    }


    /// <summary>창에서 위상 상관으로 찾은 어긋남 둘레(±SwapSearch)의 가장 맞는 이동 (두 판의 글 자리는 지우고 봄, 안 옮김은 빼고)</summary>
    /// <returns>가장 맞는 이동과 그 상관 계수 (잴 수 없으면 -1)</returns>
    private static (double Agree, Point Move) BestMove(Mat ea, Mat eb, Mat notBase, Mat notDonor, Rect win)
    {
        Point center;
        using (var pa = new Mat())
        using (var pb = new Mat())
        using (var hann = new Mat())
        {
            using (var ra = new Mat(ea, win)) ra.CopyTo(pa);
            using (var rb = new Mat(eb, win)) rb.CopyTo(pb);
            using (var ma = new Mat(notBase, win))
            using (var off = new Mat())
            {
                Cv2.BitwiseNot(ma, off);
                pa.SetTo(Scalar.All(0), off);
            }
            using (var mb = new Mat(notDonor, win))
            using (var off = new Mat())
            {
                Cv2.BitwiseNot(mb, off);
                pb.SetTo(Scalar.All(0), off);
            }
            Cv2.CreateHanningWindow(hann, win.Size, MatType.CV_32F);
            var d = Cv2.PhaseCorrelate(pa, pb, hann, out _);
            center = new Point((int)Math.Round(d.X), (int)Math.Round(d.Y));
        }
        var best = (Agree: -1.0, Move: new Point(0, 0));
        for (int dy = -SwapSearch; dy <= SwapSearch; dy++)
            for (int dx = -SwapSearch; dx <= SwapSearch; dx++)
            {
                var s = new Point(center.X + dx, center.Y + dy);
                if (s.X == 0 && s.Y == 0) continue;
                double c = SwapAgreement(ea, eb, notBase, notDonor, win, s, out bool ok);
                if (ok && c > best.Agree) best = (c, s);
            }
        return best;
    }

    /// <summary>쪽 전체로는 맞아도 그 자리만 어긋난 블록 (한국어판이 칸을 옮겨 앉힘): 둘레 윤곽이 그대로는 덜 맞고 다른 어긋남에서 뚜렷이 맞는 블록</summary>
    /// <remarks>그대로 잘 맞는 블록(MovedStill 이상)은 재지 않음 — 전에 옮기던 자리는 그대로. 글 곁(풍선 테두리)이 그대로에서 맞으면(SwapMatch 이상) 아님</remarks>
    /// <param name="basePage">받는 쪽</param>
    /// <param name="donorPage">겹쳐 맞춘 주는 쪽 (같은 크기)</param>
    /// <param name="baseMask">받는 쪽 글 마스크</param>
    /// <param name="blocks">받는 쪽 글 블록 (감지기가 준 것 — 마스크에만 있는 글은 여기서 더함)</param>
    /// <returns>(자리 번호 — 옮길 자리 계획의 차례, 블록 상자, 어긋남)</returns>
    internal static List<(int Site, Rect Box, Point Shift)> ShiftedBlocks(Mat basePage, Mat donorPage, Mat baseMask, IReadOnlyList<Rect> blocks)
    {
        var found = new List<(int, Rect, Point)>();
        using var a = ToGray(basePage);
        using var b = ToGray(donorPage);
        if (a.Size() != b.Size()) return found;
        var page = new Rect(0, 0, a.Width, a.Height);
        var all = WithMissedBlocks(baseMask, blocks);
        using var ea = EdgeOf(a);
        using var eb = EdgeOf(b);
        using var notBase = new Mat();
        using (var k15 = Ellipse(15)) Cv2.Dilate(baseMask, notBase, k15);
        Cv2.BitwiseNot(notBase, notBase);
        // 번역본 글은 아직 모름 (그 글 자리도 둘레로 봄)
        using var notDonor = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(255));
        for (int i = 0; i < all.Count; i++)
        {
            var r = all[i] & page;
            if (r.Width < 2 || r.Height < 2) continue;
            var win = Grow(r, SwapPad) & page;
            double still = SwapAgreement(ea, eb, notBase, notDonor, win, new Point(0, 0), out bool judged);
            if (!judged || still >= MovedStill) continue;
            var best = BestMove(ea, eb, notBase, notDonor, win);
            if (Math.Max(Math.Abs(best.Move.X), Math.Abs(best.Move.Y)) < MovedMin || best.Agree < MovedMatch || best.Agree < still + SwapGain) continue;
            // 글 곁(풍선 테두리)이 그대로를 가리키면 아님 (곁이 그대로도 안 맞으면 둘레를 따름 — 번역본이 글 곁을 다시 그린 판)
            var near = Grow(r, SwapNear) & page;
            double nearStill = SwapAgreement(ea, eb, notBase, notDonor, near, new Point(0, 0), out bool nearJudged);
            double nearMoved = SwapAgreement(ea, eb, notBase, notDonor, near, best.Move, out bool movedJudged);
            if (nearJudged && movedJudged && nearStill >= SwapMatch && nearStill >= nearMoved) continue;
            // 두 판에 같은 글이면 할 일이 없음 (전의 방식 그대로)
            using (var own = OwnText(baseMask, all, i, win, page))
                if (InkStays(a, b, own, win, best.Move)) continue;
            found.Add((i, r, best.Move));
        }
        return found;
    }

    /// <summary>마스크에서 상자들(SwapOwn 둘레)을 비운 사본 (null이면 쪽 전체가 켜진 것으로 봄)</summary>
    internal static Mat Blanked(Mat? valid, Size size, IEnumerable<Rect> boxes)
    {
        var o = valid?.Clone() ?? new Mat(size, MatType.CV_8UC1, Scalar.All(255));
        var page = new Rect(0, 0, size.Width, size.Height);
        foreach (var r in boxes) o.Rectangle(Grow(r, SwapOwn) & page, Scalar.All(0), -1);
        return o;
    }


    /// <summary>옮길 자리에서 빼는 블록들만 가져온 덩어리를 뺀 사본 (계속 옮기는 블록의 상자에도 닿는 덩어리는 그대로 — 그 블록은 전과 같게)</summary>
    /// <param name="copyMask">옮길 자리 (쪽 크기)</param>
    /// <param name="sites">옮길 자리 계획의 자리</param>
    /// <param name="drop">빼는 자리 번호 (그 자리만 어긋난 블록)</param>
    /// <param name="joined">덩어리를 가를 마스크 (copyMask를 품음 — 조각에서 떠돌이 먹을 빼기 전 꼴, null이면 copyMask)</param>
    internal static Mat WithoutSites(Mat copyMask, IReadOnlyList<OverlaySite> sites, IReadOnlySet<int> drop, Mat? joined = null)
    {
        var o = copyMask.Clone();
        if (drop.Count == 0) return o;
        var page = new Rect(0, 0, copyMask.Width, copyMask.Height);
        using var labels = new Mat();
        int n = Cv2.ConnectedComponents(joined ?? copyMask, labels, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return o;
        // 덩어리마다 빼는 블록·계속 옮기는 블록의 상자(SwapOwn 둘레)에 닿는지
        var dropped = new bool[n];
        var kept = new bool[n];
        for (int k = 0; k < sites.Count; k++)
        {
            bool out_ = drop.Contains(k);
            if (!out_ && sites[k].Outcome is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece)) continue;
            var box = Grow(sites[k].Box & page, SwapOwn) & page;
            if (box.Width <= 0 || box.Height <= 0) continue;
            using var here = new Mat(labels, box);
            unsafe
            {
                for (int y = 0; y < box.Height; y++)
                {
                    int* l = (int*)here.Ptr(y);
                    for (int x = 0; x < box.Width; x++)
                        if (l[x] > 0) { if (out_) dropped[l[x]] = true; else kept[l[x]] = true; }
                }
            }
        }
        unsafe
        {
            int rows = o.Rows, cols = o.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labels.Ptr(y);
                byte* m = (byte*)o.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && dropped[l[x]] && !kept[l[x]]) m[x] = 0;
            }
        }
        return o;
    }

    /// <summary>어긋남만큼 당겨 갈아 끼운 자리마다 번역본에서 그 글을 가져온 원래 자리(얹을 자리 + 어긋남)와 얹을 자리를 옮길 자리에서 뺀 사본</summary>
    /// <remarks>전의 방식(획·조각)은 어긋난 번역본을 그대로 옮겨 원래 자리에 같은 글이 어긋난 채 들어 있고(두면 두 겹), 얹을 자리에 깐 픽셀은 갈아 끼우기가 덮지 않아 바른 획이 막힘.
    /// 갈아 끼우지 않은 옮긴 자리(계속 옮기는 블록)의 상자 둘레(SwapOwn)는 그대로</remarks>
    /// <param name="copyMask">옮길 자리 (쪽 크기)</param>
    /// <param name="sites">옮길 자리 계획의 자리</param>
    /// <param name="swaps">갈아 끼울 자리</param>
    internal static Mat WithoutStale(Mat copyMask, IReadOnlyList<OverlaySite> sites, IReadOnlyList<RegionSwap> swaps)
    {
        var o = copyMask.Clone();
        var page = new Rect(0, 0, o.Width, o.Height);
        var swapped = swaps.Select(w => w.Site).ToHashSet();
        using var guard = new Mat(o.Size(), MatType.CV_8UC1, Scalar.All(0));
        for (int k = 0; k < sites.Count; k++)
        {
            if (swapped.Contains(k) || sites[k].Outcome is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece)) continue;
            var box = Grow(sites[k].Box & page, SwapOwn) & page;
            if (box.Width <= 0 || box.Height <= 0) continue;
            using var slot = new Mat(guard, box);
            slot.SetTo(Scalar.All(255));
        }
        using var drop = new Mat();
        // at 자리에 놓은 마스크 m 아래를 옮길 자리에서 뺌 (계속 옮기는 블록 둘레는 그대로)
        void Drop(Rect at, Mat m)
        {
            var cut = at & page;
            if (cut.Width <= 0 || cut.Height <= 0) return;
            using var part = new Mat(m, new Rect(cut.X - at.X, cut.Y - at.Y, cut.Width, cut.Height));
            using (var g = new Mat(guard, cut)) Cv2.BitwiseNot(g, drop);
            Cv2.BitwiseAnd(drop, part, drop);
            using var here = new Mat(o, cut);
            here.SetTo(Scalar.All(0), drop);
        }
        using var lay = new Mat();
        foreach (var w in swaps)
        {
            if (w.Shift.X == 0 && w.Shift.Y == 0) continue;
            // 번역본의 글 자리 = 얹을 자리를 어긋남만큼 옮긴 것 (두 겹)
            Drop(new Rect(w.Window.X + w.Shift.X, w.Window.Y + w.Shift.Y, w.Window.Width, w.Window.Height), w.Mask);
            // 얹을 자리(지울 원문 포함): 전의 방식이 깐 어긋난 번역본은 덮지 않는 자리라 바른 획을 막음
            if (w.Erase == null) Drop(w.Window, w.Mask);
            else
            {
                Cv2.BitwiseOr(w.Mask, w.Erase, lay);
                Drop(w.Window, lay);
            }
        }
        return o;
    }

    /// <summary>갈아 끼우기와 같이 얹을 옮길 자리: 전의 방식이 옮긴 블록을 갈아 끼웠으면 그 블록만 가져온 덩어리를 빼고, 어긋남만큼 당겨 갈아 끼운 자리는 그 글을 가져온 원래 자리도 뺌</summary>
    /// <param name="plan">옮길 자리 계획</param>
    /// <param name="swaps">갈아 끼울 자리</param>
    /// <param name="redone">갈아 끼운 자리 가운데 전의 방식이 옮긴 자리 번호</param>
    /// <returns>쪽 크기 마스크 (호출자가 해제)</returns>
    internal static Mat CopyBeforeSwaps(OverlayPlan plan, IReadOnlyList<RegionSwap> swaps, IReadOnlySet<int> redone)
    {
        // 덩어리 주인은 떠돌이를 빼기 전 꼴로 봄 (뺀 자리로 끊긴 조각을 다른 블록 것으로 버리지 않게)
        using var joined = redone.Count == 0 ? null : Joined(plan);
        using var copy = WithoutSites(plan.CopyMask, plan.Sites, redone, joined);
        return WithoutStale(copy, plan.Sites, swaps);
    }


    /// <summary>한 자리에 갈아 끼우기를 쓸지: 전의 방식이 옮긴 자리는 그 어긋남만큼 당겨 갈아 끼울 때만 (제자리로 갈아 끼우면 전의 결과 그대로)</summary>
    internal static bool UsesSwap(OverlaySite site, RegionSwap swap) =>
        site.Outcome is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece) || Math.Max(Math.Abs(swap.Shift.X), Math.Abs(swap.Shift.Y)) >= MovedMin;

    /// <summary>창(두 판의 글 자리 뺌)의 윤곽이 주는 쪽을 s만큼 당겨 봤을 때 얼마나 맞나</summary>
    /// <param name="judged">윤곽 픽셀이 넉넉해 잴 수 있었는지</param>
    /// <returns>상관 계수 (못 재면 0)</returns>
    private static double SwapAgreement(Mat ea, Mat eb, Mat notBase, Mat notDonor, Rect win, Point s, out bool judged)
    {
        judged = false;
        var page = new Rect(0, 0, ea.Width, ea.Height);
        var from = new Rect(win.X + s.X, win.Y + s.Y, win.Width, win.Height) & page;
        if (from.Width < 2 || from.Height < 2) return 0;
        var at = new Rect(from.X - s.X, from.Y - s.Y, from.Width, from.Height);
        using var here = new Mat(ea, at);
        using var there = new Mat(eb, from);
        using var edgeA = new Mat();
        using var edgeB = new Mat();
        Cv2.Threshold(here, edgeA, SwapEdgeOn, 255, ThresholdTypes.Binary);
        Cv2.Threshold(there, edgeB, SwapEdgeOn, 255, ThresholdTypes.Binary);
        edgeA.ConvertTo(edgeA, MatType.CV_8UC1);
        edgeB.ConvertTo(edgeB, MatType.CV_8UC1);
        using var sel = new Mat();
        Cv2.BitwiseOr(edgeA, edgeB, sel);
        using (var nb = new Mat(notBase, at)) Cv2.BitwiseAnd(sel, nb, sel);
        using (var nd = new Mat(notDonor, from)) Cv2.BitwiseAnd(sel, nd, sel);
        if (Cv2.CountNonZero(sel) < SwapEdgePixels) return 0;
        judged = true;
        return Agreement(here, there, sel);
    }

    /// <summary>한 자리에서 갈아 끼울 픽셀: 받는 쪽 글 자리 ∪ 곁의 번역본 글 자리를 넓힌 것 (못 하면 null).
    /// 흰 바탕이면 받는 쪽 글은 지울 자리(erase)로 따로 주고 번역본 글 획만 바꿈</summary>
    /// <param name="i">자리 번호</param>
    /// <param name="win">창 (쪽 좌표)</param>
    /// <param name="s">그 자리의 어긋남</param>
    /// <param name="erase">흰 바탕에서 둘레 바탕색으로 지울 받는 쪽 글 (아니면 null)</param>
    private static Mat? SwapMask(Mat a, Mat b, Mat? valid, Mat baseMask, Mat donorMask, Mat? censor, Mat? bars, IReadOnlyList<Rect> sites, int i, Rect win, Point s, Rect page,
        out Mat? erase, out string? reason)
    {
        reason = null;
        erase = null;
        var r = sites[i] & page;
        var whole = new Rect(0, 0, win.Width, win.Height);
        Rect InWin(Rect q) => new Rect(q.X - win.X, q.Y - win.Y, q.Width, q.Height) & whole;
        // 주는 쪽을 s만큼 당긴 창 (쪽 밖에서 올 자리는 비움)
        using var donorAll = PulledWindow(donorMask, win, s, 0);
        using var donorText = donorAll.Clone();
        using var have = PulledWindow(valid, win, s, 0, page.Size);
        using var censorHere = censor == null ? null : PulledWindow(censor, win, s, 0);
        // 막대 꼴 덩어리는 글이 아님 (글과 잇기 전에 뺌 — 글 곁에 붙은 막대가 글과 한 덩어리가 되지 않게)
        DropBars(donorText);
        // 블록 곁의 번역본 글 덩어리
        var grab = InWin(Grow(r, SwapGrab));
        using var joined = new Mat();
        using (var k5 = Ellipse(5)) Cv2.Dilate(donorText, joined, k5);
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(joined, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
        using var newText = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        for (int k = 1; k < n; k++)
        {
            var box = new Rect(stats.At<int>(k, 0), stats.At<int>(k, 1), stats.At<int>(k, 2), stats.At<int>(k, 3));
            if (!box.IntersectsWith(grab)) continue;
            // 창 끝(쪽 끝 말고)까지 이어진 글은 끝을 모름
            if ((box.Left == 0 && win.Left > 0) || (box.Top == 0 && win.Top > 0) || (box.Right == win.Width && win.Right < page.Right) || (box.Bottom == win.Height && win.Bottom < page.Bottom)) { reason = "window edge"; return null; }   // loc:none
            using var comp = new Mat();
            using (var lb = new Mat(labels, box)) Cv2.InRange(lb, new Scalar(k), new Scalar(k), comp);
            using var text = new Mat();
            using (var dt = new Mat(donorText, box)) Cv2.BitwiseAnd(dt, comp, text);
            int textPx = Cv2.CountNonZero(text);
            if (textPx == 0) continue;
            // 다른 블록의 상자에 걸친 덩어리는 그 블록의 글 — 이 자리는 그대로
            for (int j = 0; j < sites.Count; j++)
            {
                if (j == i) continue;
                var other = InWin(sites[j] & page) & box;
                if (other.Width <= 0 || other.Height <= 0) continue;
                using var part = new Mat(text, new Rect(other.X - box.X, other.Y - box.Y, other.Width, other.Height));
                if (Cv2.CountNonZero(part) > SwapOther * textPx) { reason = "other block"; return null; }   // loc:none
            }
            using (var nt = new Mat(newText, box)) Cv2.BitwiseOr(nt, text, nt);
        }
        // 번역본에 새 글이 없으면 받는 쪽 글을 지우기만 하지 않음
        if (Cv2.CountNonZero(newText) < MinInk) { reason = "no new text"; return null; }   // loc:none
        // 검열 감지 자리에 든 새 글이면 그대로
        if (censorHere != null)
        {
            using var hit = new Mat();
            Cv2.BitwiseAnd(newText, censorHere, hit);
            if (Cv2.CountNonZero(hit) > SwapCensor * Cv2.CountNonZero(newText)) { reason = "censor"; return null; }   // loc:none
        }
        using var baseText = OwnText(baseMask, sites, i, win, page);
        // 번역본 새 글이 받는 쪽 글에 견줘 너무 적으면 (다른 자리를 당겨 온 것) 그대로
        if (Cv2.CountNonZero(newText) < SwapEvidence * Cv2.CountNonZero(baseText)) { reason = "little new text"; return null; }   // loc:none
        // 받는 쪽 글이 번역본에도 그대로 있으면 (두 판에 같은 글) 갈아 끼울 까닭이 없음
        if (InkStays(a, b, baseText, win, s)) { reason = "same text"; return null; }   // loc:none
        using var baseAll = new Mat(baseMask, win);
        using var bw = PulledWindow(b, win, s, 255);
        // 흰 바탕(풍선·종이)이면 원문은 둘레 바탕색으로 지우고 번역본 글 획만 얹음 — 번역본의 바탕(다시 그린 풍선 테두리·꼬리·톤)은 안 가져옴
        using (var aw = new Mat(a, win))
        {
            bool plain = WhiteShare(aw, baseText, baseAll, SwapGrow, SwapRim) >= SwapPlain && WhiteShare(bw, newText, donorAll, SwapAround, 1) >= SwapPlainDonor;
            if (plain)
                using (var k = Ellipse(2 * SwapRim + 1))
                {
                    erase = new Mat();
                    Cv2.Dilate(baseText, erase, k);
                }
        }
        var mask = new Mat();
        if (erase != null)
            using (var k3 = Ellipse(3)) Cv2.Dilate(newText, mask, k3);
        else
            using (var union = new Mat())
            using (var grow = Ellipse(2 * SwapGrow + 1))
            {
                Cv2.BitwiseOr(baseText, newText, union);
                Cv2.Dilate(union, mask, grow);
            }
        // 다른 블록의 글 자리는 건드리지 않음
        for (int j = 0; j < sites.Count; j++)
        {
            if (j == i) continue;
            var other = sites[j] & page;
            var otherWin = InWin(other);
            if (otherWin.Width <= 0 || otherWin.Height <= 0) continue;
            using var otherText = new Mat(baseMask, new Rect(otherWin.X + win.X, otherWin.Y + win.Y, otherWin.Width, otherWin.Height));
            using (var hole = new Mat(mask, otherWin)) hole.SetTo(Scalar.All(0), otherText);
            if (erase != null)
                using (var hole = new Mat(erase, otherWin)) hole.SetTo(Scalar.All(0), otherText);
        }
        // 주는 쪽 그림이 없거나 검열 감지·막대로 본 자리는 빼고, 그래서 받는 쪽 글이 남으면 그대로
        Cv2.BitwiseAnd(mask, have, mask);
        if (censorHere != null)
        {
            using var notCensor = new Mat();
            Cv2.BitwiseNot(censorHere, notCensor);
            Cv2.BitwiseAnd(mask, notCensor, mask);
        }
        if (bars != null)
        {
            using var barsHere = PulledWindow(bars, win, s, 0);
            using var notBar = new Mat();
            Cv2.BitwiseNot(barsHere, notBar);
            Cv2.BitwiseAnd(mask, notBar, mask);
        }
        using (var uncovered = new Mat())
        {
            Cv2.BitwiseNot(mask, uncovered);
            if (erase != null)
                using (var notErased = new Mat())
                {
                    Cv2.BitwiseNot(erase, notErased);
                    Cv2.BitwiseAnd(uncovered, notErased, uncovered);
                }
            Cv2.BitwiseAnd(uncovered, baseText, uncovered);
            if (Cv2.CountNonZero(uncovered) > MinBlob) reason = "base text left";   // loc:none
        }
        // 흰 바탕이 아니면: 원문을 지운 자리에 비칠 번역본 바탕이 받는 쪽 바탕과 다르면 그대로
        if (reason == null && erase == null && !SameBackground(a, bw, baseText, baseAll, donorAll, have, censorHere, mask, win)) reason = "background";   // loc:none
        // 번역본만 가진 굵은 검은 덩어리(글 곁·위의 막대·칠)가 따라오면 그대로
        if (reason == null && NewThickDark(a, b, mask, win, s)) reason = "thick dark";   // loc:none
        if (reason == null) return mask;
        mask.Dispose();
        erase?.Dispose();
        erase = null;
        return null;
    }

    /// <summary>한 자리의 받는 쪽 글 자리 (창 크기): 블록 상자 둘레 SwapOwn 안의 글 마스크 — 둘레에 걸친 다른 블록 상자 안은 그 블록의 글이라 뺌</summary>
    private static Mat OwnText(Mat baseMask, IReadOnlyList<Rect> sites, int i, Rect win, Rect page)
    {
        var whole = new Rect(0, 0, win.Width, win.Height);
        Rect InWin(Rect q) => new Rect(q.X - win.X, q.Y - win.Y, q.Width, q.Height) & whole;
        var r = sites[i] & page;
        var text = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        var own = Grow(r, SwapOwn) & page;
        using (var src = new Mat(baseMask, own))
        using (var dst = new Mat(text, InWin(own))) src.CopyTo(dst);
        for (int j = 0; j < sites.Count; j++)
            if (j != i && InWin(sites[j] & page) is { Width: > 0, Height: > 0 } other)
                using (var hole = new Mat(text, other)) hole.SetTo(Scalar.All(0));
        using (var src = new Mat(baseMask, r))
        using (var dst = new Mat(text, InWin(r))) src.CopyTo(dst);
        return text;
    }


    /// <summary>마스크에서 막대 꼴 덩어리를 지움</summary>
    private static void DropBars(Mat mask)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
        for (int k = 1; k < n; k++)
        {
            if (stats.At<int>(k, 4) < MinBlob) continue;
            var box = new Rect(stats.At<int>(k, 0), stats.At<int>(k, 1), stats.At<int>(k, 2), stats.At<int>(k, 3));
            using var comp = new Mat();
            using (var lb = new Mat(labels, box)) Cv2.InRange(lb, new Scalar(k), new Scalar(k), comp);
            if (!IsGeometricBar(comp)) continue;
            using var at = new Mat(mask, box);
            at.SetTo(Scalar.All(0), comp);
        }
    }


    /// <summary>원문을 지운 자리(번역본 글의 테 밖)에 비칠 번역본 바탕이 받는 쪽 바탕과 같은지 — 번역본이 밝은 픽셀이 SwapLighter 몫, 다른 픽셀이 SwapChanged 몫을 넘으면 원문 꼴로 다른 바탕이 비침</summary>
    /// <remarks>두 판 다 글 획을 뺀 둘레 평균으로 견줌 (망점이 달라도 같은 톤으로, 획 먹이 번지지 않게). 번역본이 어두운 쪽은 덜 엄하게 봄 (감지기가 놓친 번역본 글 획일 때가 많음)</remarks>
    /// <param name="bw">당긴 번역본 (창 크기)</param>
    /// <param name="baseText">이 자리의 받는 쪽 글 (창 크기)</param>
    /// <param name="baseAll">받는 쪽 글 마스크 (창 크기, 모든 블록)</param>
    /// <param name="donorAll">당긴 번역본 글 마스크 (창 크기, 막대 꼴도 그대로)</param>
    /// <param name="have">당긴 번역본 그림이 있는 자리</param>
    /// <param name="censorHere">당긴 검열 감지 자리 (없으면 null)</param>
    private static bool SameBackground(Mat a, Mat bw, Mat baseText, Mat baseAll, Mat donorAll, Mat have, Mat? censorHere, Mat mask, Rect win)
    {
        using var band = new Mat();
        using (var grow = Ellipse(2 * SwapGrow + 1)) Cv2.Dilate(baseText, band, grow);
        Cv2.BitwiseAnd(band, mask, band);
        Cv2.BitwiseAnd(band, have, band);
        using (var off = new Mat())
        {
            // 받는 쪽 글 획(가장자리 포함)과 번역본 글·그 테는 바탕이 아님
            using (var k = Ellipse(2 * SwapRim + 1)) Cv2.Dilate(baseAll, off, k);
            Cv2.BitwiseNot(off, off);
            Cv2.BitwiseAnd(band, off, band);
            using (var k = Ellipse(2 * SwapDonorRim + 1)) Cv2.Dilate(donorAll, off, k);
            Cv2.BitwiseNot(off, off);
            Cv2.BitwiseAnd(band, off, band);
            // 검열 감지 자리는 견주지 않음
            if (censorHere != null)
            {
                Cv2.BitwiseNot(censorHere, off);
                Cv2.BitwiseAnd(band, off, band);
            }
        }
        int total = Cv2.CountNonZero(band);
        if (total < MinBlob) return true;
        using var aw = new Mat(a, win);
        using var la = LocalMean(aw, baseAll);
        using var lb = LocalMean(bw, donorAll);
        using var diff = new Mat();
        Cv2.Subtract(lb, la, diff);
        int Count(Mat d, bool brighter)
        {
            using var over = new Mat();
            Cv2.Threshold(d, over, brighter ? SwapBackgroundDiff : -SwapBackgroundDiff, 255, brighter ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
            using var over8 = new Mat();
            over.ConvertTo(over8, MatType.CV_8UC1);
            Cv2.BitwiseAnd(over8, band, over8);
            return Cv2.CountNonZero(over8);
        }
        int lighter = Count(diff, true), darker = Count(diff, false);
        bool lit = lighter >= MinBlob && lighter > SwapLighter * total;
        bool changed = lighter + darker >= MinBlob && lighter + darker > SwapChanged * total;
        return !lit && !changed;
    }

    /// <summary>글 획(1px 넓힘)을 뺀 둘레 평균 (2.5px 가우스 — 둘레가 거의 다 글이면 그냥 흐린 값)</summary>
    /// <param name="gray">회색 그림</param>
    /// <param name="text">글 마스크 (같은 크기)</param>
    /// <returns>평균 (CV_32F, 호출자가 해제)</returns>
    private static Mat LocalMean(Mat gray, Mat text)
    {
        using var w = new Mat();
        using (var k = Ellipse(3)) Cv2.Dilate(text, w, k);
        Cv2.BitwiseNot(w, w);
        using var wf = new Mat();
        w.ConvertTo(wf, MatType.CV_32F, 1 / 255.0);
        using var f = new Mat();
        gray.ConvertTo(f, MatType.CV_32F);
        using var blurred = new Mat();
        Cv2.GaussianBlur(f, blurred, new Size(0, 0), 2.5);
        Cv2.Multiply(f, wf, f);
        Cv2.GaussianBlur(f, f, new Size(0, 0), 2.5);
        Cv2.GaussianBlur(wf, wf, new Size(0, 0), 2.5);
        using var den = new Mat();
        Cv2.Max(wf, 1e-3, den);
        var mean = new Mat();
        Cv2.Divide(f, den, mean);
        // 둘레가 거의 다 글이면 그냥 흐린 값
        using var thin = new Mat();
        Cv2.Threshold(wf, thin, 0.2, 255, ThresholdTypes.BinaryInv);
        using var thin8 = new Mat();
        thin.ConvertTo(thin8, MatType.CV_8UC1);
        blurred.CopyTo(mean, thin8);
        return mean;
    }

    /// <summary>글 둘레(grow px, 모든 글 rim px 밖)에서 흰 픽셀(SwapWhite 이상)의 몫</summary>
    /// <param name="gray">회색 그림 (창 크기)</param>
    /// <param name="text">이 자리의 글</param>
    /// <param name="all">모든 글 (둘레에서 뺌)</param>
    /// <returns>몫 (둘레가 MinBlob 미만이면 -1)</returns>
    private static double WhiteShare(Mat gray, Mat text, Mat all, int grow, int rim)
    {
        using var band = new Mat();
        using (var k = Ellipse(2 * grow + 1)) Cv2.Dilate(text, band, k);
        using (var off = new Mat())
        using (var k = Ellipse(2 * rim + 1))
        {
            Cv2.Dilate(all, off, k);
            Cv2.BitwiseNot(off, off);
            Cv2.BitwiseAnd(band, off, band);
        }
        int total = Cv2.CountNonZero(band);
        if (total < MinBlob) return -1;
        using var light = new Mat();
        Cv2.Threshold(gray, light, SwapWhite - 1, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(light, band, light);
        return Cv2.CountNonZero(light) / (double)total;
    }


    /// <summary>받는 쪽 글의 먹이 번역본의 같은 자리에도 대부분(SwapSame 넘게) 남아 있는지 (두 판에 같은 글)</summary>
    /// <remarks>검은 글은 어두운 먹, 먹이 적으면 흰 글로 보고 밝은 먹을 견줌</remarks>
    private static bool InkStays(Mat a, Mat b, Mat baseText, Rect win, Point s)
    {
        using var aw = new Mat(a, win);
        using var bw = PulledWindow(b, win, s, 255);
        foreach (bool dark in new[] { true, false })
        {
            using var ink = new Mat();
            using var kept = new Mat();
            Cv2.Threshold(aw, ink, dark ? 100 : 155, 255, dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
            Cv2.BitwiseAnd(ink, baseText, ink);
            int inkPx = Cv2.CountNonZero(ink);
            if (inkPx < MinInk) continue;
            Cv2.Threshold(bw, kept, dark ? 130 : 125, 255, dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
            Cv2.BitwiseAnd(kept, ink, kept);
            return Cv2.CountNonZero(kept) >= SwapSame * inkPx;
        }
        return false;
    }


    /// <summary>갈아 끼울 자리에 번역본만 가진 굵은 검은 덩어리가 있는지 (글 획보다 굵은 것 — 글과 붙은 막대도 잡음)</summary>
    private static bool NewThickDark(Mat a, Mat b, Mat mask, Rect win, Point s)
    {
        using var bw = PulledWindow(b, win, s, 255);
        using var dark = new Mat();
        Cv2.Threshold(bw, dark, Black, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(dark, mask, dark);
        // 글 획 굵기보다 가는 것은 지움
        using (var core = Ellipse(2 * SwapThick + 1)) Cv2.MorphologyEx(dark, dark, MorphTypes.Open, core);
        // 받는 쪽도 어두운 자리는 (같은 굵은 그림·글) 뺌
        using var baseDark = new Mat();
        using (var aw = new Mat(a, win)) Cv2.Threshold(aw, baseDark, 100, 255, ThresholdTypes.BinaryInv);
        using (var k7 = Ellipse(7)) Cv2.Dilate(baseDark, baseDark, k7);
        Cv2.BitwiseNot(baseDark, baseDark);
        Cv2.BitwiseAnd(dark, baseDark, dark);
        return Cv2.CountNonZero(dark) >= SwapThickArea;
    }

    /// <summary>쪽 그림에서 창을 s만큼 당겨 떠 옴 (쪽 밖에서 올 자리는 fill). src가 null이면 pageSize 크기의 255로 봄</summary>
    private static Mat PulledWindow(Mat? src, Rect win, Point s, double fill, Size pageSize = default)
    {
        var size = src?.Size() ?? pageSize;
        var page = new Rect(0, 0, size.Width, size.Height);
        var o = new Mat(win.Size, src?.Type() ?? MatType.CV_8UC1, Scalar.All(fill));
        var from = new Rect(win.X + s.X, win.Y + s.Y, win.Width, win.Height) & page;
        if (from.Width <= 0 || from.Height <= 0) return o;
        var at = new Rect(from.X - win.X - s.X, from.Y - win.Y - s.Y, from.Width, from.Height);
        using var dst = new Mat(o, at);
        if (src == null) dst.SetTo(Scalar.All(255));
        else
            using (var part = new Mat(src, from)) part.CopyTo(dst);
        return o;
    }

    /// <summary>상자를 둘레 px만큼 넓힘</summary>
    private static Rect Grow(Rect r, int px) => new(r.X - px, r.Y - px, r.Width + 2 * px, r.Height + 2 * px);

    /// <summary>흐린 그림의 윤곽 세기 (망점에 안 흔들리게 2px 흐림)</summary>
    private static Mat EdgeOf(Mat gray)
    {
        using var f = new Mat();
        gray.ConvertTo(f, MatType.CV_32F);
        Cv2.GaussianBlur(f, f, new Size(0, 0), 2.0);
        using var gx = new Mat();
        using var gy = new Mat();
        Cv2.Sobel(f, gx, MatType.CV_32F, 1, 0);
        Cv2.Sobel(f, gy, MatType.CV_32F, 0, 1);
        var mag = new Mat();
        Cv2.Magnitude(gx, gy, mag);
        return mag;
    }

    /// <summary>두 그림이 얼마나 같이 움직이나 (상관 계수, -1~1). mask가 있으면 그 픽셀만</summary>
    private static double Agreement(Mat p, Mat q, Mat? mask = null)
    {
        Scalar mp, sp, mq, sq;
        if (mask == null)
        {
            Cv2.MeanStdDev(p, out mp, out sp);
            Cv2.MeanStdDev(q, out mq, out sq);
        }
        else
        {
            Cv2.MeanStdDev(p, out mp, out sp, mask);
            Cv2.MeanStdDev(q, out mq, out sq, mask);
        }
        if (sp.Val0 <= 1e-6 || sq.Val0 <= 1e-6) return 0;
        using var dp = new Mat();
        using var dq = new Mat();
        using var prod = new Mat();
        Cv2.Subtract(p, mp, dp);
        Cv2.Subtract(q, mq, dq);
        Cv2.Multiply(dp, dq, prod);
        double cov = mask == null ? Cv2.Mean(prod).Val0 : Cv2.Mean(prod, mask).Val0;
        return cov / (sp.Val0 * sq.Val0);
    }
}
