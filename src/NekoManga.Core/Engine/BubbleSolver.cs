using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>말풍선 휴리스틱: 단색 풍선 칠하기, 흰 테·풍선 안쪽·무늬 판정 등 글자 지우기용 판단 모음</summary>
/// <remarks>BT의 extract_ballon_mask/check_need_inpaint 이식에서 출발. 글을 전부 감싸는 가장 작은 닫힌 컨투어를 풍선으로 봄.
/// 주요 판단: <see cref="TrySolidFill"/>(단색 칠하기) · <see cref="TextHalo"/>(흰 테) · <see cref="DrawnOutlineInterior"/>(풍선 안쪽) ·
/// <see cref="RegenStats"/>(무늬 판정) · <see cref="AddMissedStrokes"/>(놓친 획) · <see cref="IsInBubble"/>(풍선 안/밖)</remarks>
public static class BubbleSolver
{
    /// <summary>블록이 단색 풍선 안이면 글 획을 배경색으로 칠함</summary>
    /// <param name="img">쪽 그림 (BGR, 제자리에서 고침)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="block">글자 블록 상자</param>
    /// <returns>칠했거나 지울 게 없으면 true, 단색 풍선이 아니면 false (호출자가 LaMa로 처리)</returns>
    public static bool TrySolidFill(Mat img, Mat textMask, Rect block)
    {
        // 블록을 1.7배 넓혀 풍선 테두리가 들어오게
        var roi = Enlarge(block, SolidRoiRatio, img.Width, img.Height);
        using var im = new Mat(img, roi);
        using var msk = new Mat(textMask, roi);
        if (Cv2.CountNonZero(msk) == 0) return true; // 지울 게 없음

        if (SolidPlan(im, msk) is not { } plan) return false;
        using var ballonMask = plan.Mask;
        im.SetTo(plan.Mean, ballonMask);
        return true;
    }

    /// <summary>글 획에 두른 흰 테(フチ)와 테에 갇힌 흰 틈의 마스크를 만듦 (지울 자리에 더할 것)</summary>
    /// <remarks>감지기 마스크는 획만 덮어서 흰 테가 허연 글자 모양 얼룩으로 남는 것을 막음.
    /// 테 = 획 밖 <see cref="HaloPx"/>px 안의 흰 픽셀, 안팎을 견줘서 판정 (획 바로 밖이 바깥 띠보다 <see cref="HaloContrast"/> 넘게 흴 때만).
    /// 흰 풍선·줄무늬 풍선은 안팎이 같아 테가 아니고, 테두리 있는 풍선에 글이 꽉 찬 경우도 아님 (<see cref="DrawnOutlineInterior"/>).
    /// 다른 블록의 획은 빼고 봄 (칸 테두리 너머 다른 칸의 효과음이 구멍에 안 들어오게).
    /// 호출부는 구멍 모으는 자리도 테가 닿는 데까지 넓혀야 함 (1.15배 창은 좁은 줄에서 테 바깥을 놓침)</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="block">글자 블록 상자</param>
    /// <param name="window">마스크가 놓인 창 (쪽 좌표)</param>
    /// <param name="pageBlocks">쪽의 모든 블록 상자</param>
    /// <returns>더할 마스크 (창 크기, 호출자가 해제), 없으면 null</returns>
    internal static Mat? TextHalo(Mat img, Mat textMask, Rect block, out Rect window, IReadOnlyList<Rect>? pageBlocks = null)
    {
        // 창: 블록의 1.3배, 좁은 줄에서도 테·바깥 띠·그 너머가 다 들어오게 적어도 그만큼은 넓힘
        var roi = window = Enlarge(block, 1.3, img.Width, img.Height) | Pad(block, HaloPx + HaloRingPx + HaloFarGapPx + HaloFarPx + 2, img.Width, img.Height);
        using var im = new Mat(img, roi);
        using var all = new Mat(textMask, roi);
        using var msk = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.Black);
        var own = Enlarge(block, 1.15, img.Width, img.Height) & roi;
        var ownHere = new Rect(own.X - roi.X, own.Y - roi.Y, own.Width, own.Height);
        using (var from = new Mat(all, ownHere)) using (var to = new Mat(msk, ownHere)) from.CopyTo(to);
        if (pageBlocks != null)
        {
            // 다른 블록 상자에 든 획은 그 블록 것 (제 상자와 겹친 자리는 제 것, EraseBlock과 같은 규칙)
            // 옆 블록 획에 테를 두르면 그쪽 흰 풍선이 이 구멍에 들어와 엉뚱한 무늬로 메워짐
            using var theirs = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.Black);
            foreach (var other in pageBlocks)
            {
                if (other == block) continue;
                var cut = other & roi;
                if (cut.Width > 0 && cut.Height > 0) theirs.Rectangle(new Rect(cut.X - roi.X, cut.Y - roi.Y, cut.Width, cut.Height), Scalar.White, -1);
            }
            var mine = block & roi;
            if (mine.Width > 0 && mine.Height > 0) theirs.Rectangle(new Rect(mine.X - roi.X, mine.Y - roi.Y, mine.Width, mine.Height), Scalar.Black, -1);
            msk.SetTo(Scalar.Black, theirs);
        }
        if (Cv2.CountNonZero(msk) == 0) return null;
        using var others = new Mat();
        Cv2.Subtract(all, msk, others);
        using var gray = im.Channels() == 1 ? im.Clone() : im.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var white = new Mat();
        Cv2.Threshold(gray, white, HaloWhite, 255, ThresholdTypes.Binary);

        using var nearKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * HaloPx + 1, 2 * HaloPx + 1));
        using var near = new Mat();
        Cv2.Dilate(msk, near, nearKernel);
        using var farKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * (HaloPx + HaloRingPx) + 1, 2 * (HaloPx + HaloRingPx) + 1));
        using var far = new Mat();
        Cv2.Dilate(msk, far, farKernel);
        using var ring = new Mat();
        Cv2.Subtract(far, near, ring);   // 테 바깥의 띠
        using var closeKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * HaloNearPx + 1, 2 * HaloNearPx + 1));
        using var close = new Mat();
        Cv2.Dilate(msk, close, closeKernel);
        Cv2.Subtract(close, msk, close);   // 획 바로 밖
        using var hit = new Mat();
        // 띠의 흰 비율 (띠가 비면 -1). 다른 글의 자리는 안 셈: 그 검은 획이 덜 흰 띠로 읽히기 때문
        double WhiteShare(Mat band)
        {
            band.SetTo(Scalar.Black, others);
            int px = Cv2.CountNonZero(band);
            if (px == 0) return -1;
            Cv2.BitwiseAnd(band, white, hit);
            return Cv2.CountNonZero(hit) / (double)px;
        }
        double ringWhite = WhiteShare(ring), closeWhite = WhiteShare(close);
        if (ringWhite < 0 || closeWhite < 0) return null;   // 띠가 비어 잴 수 없음
        if (closeWhite - ringWhite < HaloContrast) return null;   // 안팎이 비슷하면 테가 아님
        // 흰 테는 거기서 끝나야 함: 띠 너머가 다시 희면 띠에 걸린 건 테의 끝이 아니라 그림의 선 (흰 종이 위 글 옆의 선·테두리 있는 풍선)
        using (var beyondKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * (HaloPx + HaloRingPx + HaloFarGapPx + HaloFarPx) + 1, 2 * (HaloPx + HaloRingPx + HaloFarGapPx + HaloFarPx) + 1)))
        using (var gapKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * (HaloPx + HaloRingPx + HaloFarGapPx) + 1, 2 * (HaloPx + HaloRingPx + HaloFarGapPx) + 1)))
        using (var outer = new Mat()) using (var gap = new Mat())
        {
            Cv2.Dilate(msk, outer, beyondKernel);
            Cv2.Dilate(msk, gap, gapKernel);
            Cv2.Subtract(outer, gap, outer);
            double outerWhite = WhiteShare(outer);
            if (outerWhite >= 0 && closeWhite - outerWhite < HaloContrast) return null;   // 너머도 희면 테가 아님
        }
        // 글이 꽉 찬 풍선은 바로 밖이 희고 바깥 띠(테두리·밖에 걸침)는 덜 희어 테로 오인됨 → 풍선 안쪽에서 다시 견줌
        // 안쪽의 바깥 띠도 희거나 띠가 없으면 테가 아니고, 덜 희면 무늬 든 풍선 안의 흰 테 글 (무늬는 뒤에서 이어 메움)
        // 무늬 비율이나 흰 자리가 창 끝에 닿는지로는 못 가름 (빗금 몇 줄로도 비율이 넘고, 꼬리 달린 풍선·쪽 끝에 잘린 풍선은 다 닿음)
        using (var interior = DrawnOutlineInterior(gray, msk, others))
            if (interior != null)
            {
                Cv2.BitwiseAnd(ring, interior, ring);
                double insideWhite = WhiteShare(ring);
                if (insideWhite < 0 || closeWhite - insideWhite < HaloContrast) return null;   // 풍선 안쪽에서도 안팎이 비슷하면 테가 아님
            }

        var added = new Mat();
        try
        {
            Cv2.BitwiseAnd(near, white, added);   // 획 바로 밖의 흰 픽셀 (마스크 안쪽은 이미 들어 있음)

            // 테에 갇힌 흰 틈 (줄 사이·글 둘레에 구름처럼 깐 흰 판): HaloPx씩만 더하면 판 모양 흰 얼룩이 남음
            // 꽉 찬 흰 면(둘레 7×7이 전부 흰 픽셀) 덩어리 중 테에 닿고 통째로 획에서 PocketReachPx 안인 것만, 멀리 이어진 흰 면은 그림
            using var solidKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * PocketSolidPx + 1, 2 * PocketSolidPx + 1));
            using var rest = new Mat();
            Cv2.Erode(white, rest, solidKernel);
            using (var covered = new Mat())
            {
                Cv2.BitwiseOr(all, added, covered);
                rest.SetTo(Scalar.Black, covered);
            }
            if (Cv2.CountNonZero(rest) > 0)
            {
                using var reachKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * PocketReachPx + 1, 2 * PocketReachPx + 1));
                using var beyond = new Mat();
                Cv2.Dilate(msk, beyond, reachKernel);
                Cv2.BitwiseNot(beyond, beyond);
                using var byHalo = new Mat();
                using (var touchKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * PocketTouchPx + 1, 2 * PocketTouchPx + 1)))
                    Cv2.Dilate(added, byHalo, touchKernel);
                using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
                int n = Cv2.ConnectedComponentsWithStats(rest, labels, stats, cent, PixelConnectivity.Connectivity8);
                using var pockets = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.Black);
                using var comp = new Mat(); using var outside = new Mat();
                bool any = false;
                for (int i = 1; i < n; i++)
                {
                    var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                        stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
                    if (box.X <= 0 || box.Y <= 0 || box.Right >= roi.Width || box.Bottom >= roi.Height) continue;   // 창 밖으로 이어짐
                    using var lab = new Mat(labels, box); using var away = new Mat(beyond, box); using var touch = new Mat(byHalo, box);
                    Cv2.InRange(lab, new Scalar(i), new Scalar(i), comp);
                    Cv2.BitwiseAnd(comp, away, outside);
                    if (Cv2.CountNonZero(outside) > 0) continue;
                    Cv2.BitwiseAnd(comp, touch, outside);
                    if (Cv2.CountNonZero(outside) == 0) continue;   // 테에서 떨어져 있음
                    using var pocket = new Mat(pockets, box);
                    Cv2.BitwiseOr(pocket, comp, pocket);
                    any = true;
                }
                if (any)
                {
                    Cv2.Dilate(pockets, pockets, solidKernel);   // 깎아서 본 만큼 되돌림 (흰 픽셀로만)
                    Cv2.BitwiseAnd(pockets, white, pockets);
                    Cv2.BitwiseOr(added, pockets, added);
                }
            }
            added.SetTo(Scalar.Black, others);   // 남의 글자 자리는 그 글의 것이라 이 블록의 구멍에 안 넣음
            if (Cv2.CountNonZero(added) == 0) { added.Dispose(); return null; }
            return added;
        }
        catch { added.Dispose(); throw; }
    }

    /// <summary>글 둘레의 흰 자리가 그려진 테두리 선으로 둘러싸였으면 (테두리 있는 풍선 안의 글) 그 안쪽을 구함</summary>
    /// <remarks>흰 테(フチ)는 선 없이 톤·그림·먹칠에 바로 닿는다는 점으로 가름. 순서는 본문의 ①~④.
    /// 흰 문턱은 글 바로 밖 종이 밝기에서 잼 (띠의 <see cref="OutlinePaperRank"/> 분위 − <see cref="OutlinePaperTol"/>): 누런 스캔·옅은 회색 풍선도 풍선으로 봄.
    /// 가운뎃값은 안 씀 (글이 테두리를 넘으면 띠 절반이 테두리·풍선 밖). others(다른 글의 획)는 흰 종이로 봄 (그 글자의 검은 획이 선으로 안 세어지게).
    /// 한계: 먹칠·짙은 톤 위의 꽉 찬 풍선은 흰 테와 못 가르고, 이중 테(흰 테 바깥의 가는 검은 선)는 풍선으로 읽혀 테가 남음 (풍선 안쪽을 통째로 지우는 게 더 큰 사고)</remarks>
    /// <param name="gray">그레이 창</param>
    /// <param name="msk">글 마스크 (창 크기)</param>
    /// <param name="others">다른 글의 획 마스크</param>
    /// <returns>풍선 안쪽 마스크 (창 크기, 호출자가 해제), 풍선이 아니면 null</returns>
    internal static Mat? DrawnOutlineInterior(Mat gray, Mat msk, Mat? others = null)
    {
        int w = gray.Cols, h = gray.Rows;
        using var plain = others == null ? null : gray.Clone();
        plain?.SetTo(new Scalar(255), others!);
        var page = plain ?? gray;
        using var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var e3 = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7));
        using var e4 = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9));
        using var touch = new Mat();
        Cv2.Dilate(msk, touch, e3);

        // 종이 밝기 = 글 바로 밖 3px 띠의 밝은 쪽 (잉크·테두리·풍선 밖이 띠 대부분이어도 종이가 한 줌은 있음)
        int paper;
        using (var beside = new Mat())
        {
            Cv2.Subtract(touch, msk, beside);
            if (others != null) beside.SetTo(Scalar.Black, others);
            paper = LevelAt(page, beside, OutlinePaperRank);
        }
        if (paper < 0) return null;   // 글 바로 밖에 잴 자리가 없음
        using var white = new Mat(); using var dark = new Mat();
        Cv2.Threshold(page, white, paper - OutlinePaperTol, 255, ThresholdTypes.Binary);
        Cv2.Threshold(page, dark, OutlineDark - 1, 255, ThresholdTypes.BinaryInv);
        using var solid = new Mat();
        using (var k5 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5))) Cv2.MorphologyEx(white, solid, MorphTypes.Open, k5);
        solid.SetTo(Scalar.Black, msk);

        // ① 글에 닿은 흰 면
        using var labels = new Mat();
        int n = Cv2.ConnectedComponents(solid, labels, PixelConnectivity.Connectivity8);
        if (n <= 1) return null;
        labels.GetArray(out int[] lab);
        using var touchFlat = touch.Clone();   // msk는 ROI일 수 있어서 이어진 메모리로
        touchFlat.GetArray(out byte[] near);
        // 글에 제대로 닿은 흰 면만 모음 (가장 많이 닿은 면의 OutlineContactShare 이상): 테두리를 넘은 마스크가 풍선 밖 흰 종이에 몇 px 닿는 것까지 넣으면 닫힘이 테두리를 묻어 풍선이 안 보임
        // 한계: 글까지 이어진 빗금 사이의 흰 칸은 조금만 닿아 빠짐 (RegenStats 고리에 안 세어져 LaMa로 감). 창 안에 갇힌 칸을 넣으면 풍선 밖 속도선 사이 틈까지 들어와서 안 함
        var contact = new int[n];
        for (int i = 0; i < lab.Length; i++) if (lab[i] != 0 && near[i] != 0) contact[lab[i]]++;
        int most = contact.Max();
        if (most == 0) return null;
        var zoneBytes = new byte[lab.Length];
        for (int i = 0; i < lab.Length; i++) if (lab[i] != 0 && contact[lab[i]] >= OutlineContactShare * most) zoneBytes[i] = 255;
        using var zone = new Mat(h, w, MatType.CV_8UC1);
        zone.SetArray(zoneBytes);
        // 안쪽 = 흰 면 + 그 사이를 지나는 가는 것 (양쪽이 다 흰 면인 줄: 풍선 안의 빗금, 줄무늬·속도선의 줄)
        var inside = new Mat();
        try
        {
            using (var k7 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(7, 7))) Cv2.MorphologyEx(zone, inside, MorphTypes.Close, k7);

            // ② 안쪽의 가장자리에 선이 둘러 있는가
            using var z = new Mat();
            Cv2.BitwiseOr(inside, msk, z);
            using var edge = new Mat();
            Cv2.Dilate(inside, edge, k3);
            edge.SetTo(Scalar.Black, z);
            int edgePx = Cv2.CountNonZero(edge);
            if (edgePx < 40) { inside.Dispose(); return null; }   // 안쪽 가장자리가 너무 짧음
            using var band = new Mat();
            Cv2.Dilate(z, band, e4);
            band.SetTo(Scalar.Black, z);
            Cv2.BitwiseAnd(band, dark, band);
            using var bl = new Mat(); using var bs = new Mat(); using var bc = new Mat();
            int bn = Cv2.ConnectedComponentsWithStats(band, bl, bs, bc, PixelConnectivity.Connectivity8);
            using var line = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
            using var comp = new Mat(); using var beside = new Mat();
            using var k5 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
            for (int i = 1; i < bn; i++)
            {
                int cw = bs.At<int>(i, (int)ConnectedComponentsTypes.Width), ch = bs.At<int>(i, (int)ConnectedComponentsTypes.Height);
                if (bs.At<int>(i, (int)ConnectedComponentsTypes.Area) < 12 || Math.Max(cw, ch) < 8) continue;   // 망점·줄무늬 끝의 작은 조각
                // ③ 선 양쪽이 다 안쪽이면 테두리가 아니라 무늬의 줄 (굵은 줄무늬는 닫힘에 안 묻힘), 테두리는 한쪽만 안쪽 (선 옆 2px의 절반쯤)
                // 선마다 따로 봄: 줄무늬 흰 자리의 맨 위·아래 줄은 한쪽만 안쪽이라 한데 재면 문턱에 걸침
                var box = new Rect(bs.At<int>(i, (int)ConnectedComponentsTypes.Left) - 2, bs.At<int>(i, (int)ConnectedComponentsTypes.Top) - 2, cw + 4, ch + 4) & new Rect(0, 0, w, h);
                using var l = new Mat(bl, box); using var dst = new Mat(line, box); using var zHere = new Mat(z, box);
                Cv2.InRange(l, new Scalar(i), new Scalar(i), comp);
                Cv2.Dilate(comp, beside, k5);
                beside.SetTo(Scalar.Black, comp);
                int besidePx = Cv2.CountNonZero(beside);
                Cv2.BitwiseAnd(beside, zHere, beside);
                if (besidePx > 0 && Cv2.CountNonZero(beside) >= OutlineBothSides * besidePx) continue;
                Cv2.BitwiseOr(dst, comp, dst);
            }
            Cv2.Dilate(line, line, e3);
            Cv2.BitwiseAnd(line, edge, line);
            if (Cv2.CountNonZero(line) < OutlineCover * edgePx) { inside.Dispose(); return null; }   // 가장자리에 선이 덜 둘러 있으면 풍선이 아님
            // ④ 선 너머가 어두우면 선이 아니라 면(먹칠 위의 흰 테)
            using var farOuter = new Mat(); using var farInner = new Mat();
            using (var e12 = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(25, 25)))
            using (var e8 = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(17, 17)))
            {
                Cv2.Dilate(z, farOuter, e12);
                Cv2.Dilate(z, farInner, e8);
            }
            Cv2.Subtract(farOuter, farInner, farOuter);
            int farPx = Cv2.CountNonZero(farOuter);
            Cv2.BitwiseAnd(farOuter, dark, farOuter);
            if (farPx > 0 && Cv2.CountNonZero(farOuter) >= OutlineFarDark * farPx) { inside.Dispose(); return null; }
            return inside;
        }
        catch { inside.Dispose(); throw; }
    }

    /// <summary>마스크 안 픽셀의 밝기 가운뎃값을 구함</summary>
    /// <returns>0~255, 마스크가 비었으면 -1</returns>
    internal static int MedianOf(Mat gray, Mat mask) => LevelAt(gray, mask, 0.5);

    /// <summary>마스크 안 픽셀을 어두운 것부터 줄 세웠을 때 rank 자리의 밝기를 구함</summary>
    /// <param name="rank">0~1 (0.5 = 가운뎃값)</param>
    /// <returns>0~255, 마스크가 비었으면 -1</returns>
    private static int LevelAt(Mat gray, Mat mask, double rank)
    {
        int n = Cv2.CountNonZero(mask);
        if (n == 0) return -1;
        using var hist = new Mat();
        Cv2.CalcHist(new[] { gray }, new[] { 0 }, mask, hist, 1, new[] { 256 }, new[] { new Rangef(0, 256) });
        float seen = 0;
        for (int v = 0; v < 256; v++)
        {
            seen += hist.At<float>(v);
            if (seen >= rank * n) return v;
        }
        return 255;
    }

    /// <summary>DrawnOutlineInterior: 선으로 보는 밝기 (미만) · 흰 자리 허용 폭 (종이보다 이만큼 어두운 데까지, 종이 255면 225)</summary>
    internal const int OutlineDark = 110, OutlinePaperTol = 30;
    /// <summary>DrawnOutlineInterior: 안쪽 가장자리를 선이 두른 비율 하한 · 선 너머가 어두우면 면으로 보는 비율 · 글에 닿은 흰 면의 최소 접촉 비율 ·
    /// 선 양쪽이 흰 면이면 무늬의 줄로 보는 비율 · 종이 밝기를 읽는 분위</summary>
    internal const double OutlineCover = 0.85, OutlineFarDark = 0.5, OutlineContactShare = 0.2, OutlineBothSides = 0.75, OutlinePaperRank = 0.9;

    /// <summary>TextHalo: 테로 보는 거리 (획 밖 px) · 바깥 띠 폭 · 흰 문턱 · 획 바로 밖으로 재는 거리</summary>
    internal const int HaloPx = 8, HaloRingPx = 6, HaloWhite = 225, HaloNearPx = 4;
    /// <summary>바깥 띠 너머: 띠에서 HaloFarGapPx 띄운 HaloFarPx px 폭의 띠. 여기가 다시 희면 흰 테가 아님</summary>
    internal const int HaloFarGapPx = 2, HaloFarPx = 8;
    /// <summary>획 바로 밖의 흰 비율이 바깥 띠보다 이만큼 넘게 커야 흰 테</summary>
    internal const double HaloContrast = 0.15;
    /// <summary>TextHalo의 갇힌 흰 틈: 꽉 찬 흰 면의 둘레 반지름 (7×7) · 획에서 이 안(px)에 통째로 있어야 틈 · 테에 닿았다고 보는 거리</summary>
    internal const int PocketSolidPx = 3, PocketReachPx = 40, PocketTouchPx = 4;

    /// <summary>글자 지운 자리 둘레에 무늬·그림이 있어 LaMa 대신 무늬 메우기·다시 그리기(TextRegen) 대상인지 판정</summary>
    /// <remarks>구멍 바로 밖 좁은 고리(<see cref="RegenRimInner"/>~<see cref="RegenRimOuter"/>px)가 평평하면 (흰 풍선 안·빈 종이·먹 바탕·옅은 회색 풍선) LaMa로 충분함.
    /// 선·톤·빗금이 구멍에 맞닿은 자리가 대상 (LaMa 만화판은 구멍을 지나는 가는 선을 못 이음).
    /// 넓은 띠(<see cref="BandPx"/>)로 재면 흰 풍선 테두리·밖 그림이 들어와 빗금 든 풍선과 점수가 같아져서 안 씀. 다른 블록의 글자는 고리에서 뺌. img는 지우기 전 그림이어야 함. 흰·검은 비율은 진단용</remarks>
    /// <param name="img">지우기 전 쪽 그림 (BGR)</param>
    /// <param name="eraseMask">쪽 전체의 지울 마스크 (고리에서 다른 글자를 빼는 데만 씀)</param>
    /// <param name="area">구멍 창 (쪽 좌표)</param>
    /// <param name="own">area 크기의 구멍 마스크 (EraseBlock이 지음: 1.15배 창의 지울 마스크 + 창 밖으로 나간 제 흰 테)</param>
    /// <returns>Wanted = 대상이면 true, White·Black = 고리의 흰·검은 비율 (진단용)</returns>
    internal static (bool Wanted, double White, double Black) RegenStats(Mat img, Mat eraseMask, Rect area, Mat own)
    {
        var bounds = new Rect(0, 0, img.Width, img.Height);
        var inner = area;
        if (inner.Width <= 0 || inner.Height <= 0 || (inner & bounds) != inner || own.Size() != inner.Size) return (false, 0, 0);
        int pad = RegenRimOuter + 2;
        var roi = new Rect(inner.X - pad, inner.Y - pad, inner.Width + 2 * pad, inner.Height + 2 * pad) & bounds;
        using var hole = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.Black);
        using (var dst = new Mat(hole, new Rect(inner.X - roi.X, inner.Y - roi.Y, inner.Width, inner.Height)))
            own.CopyTo(dst);
        if (Cv2.CountNonZero(hole) == 0) return (false, 0, 0);

        using var outerKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * RegenRimOuter + 1, 2 * RegenRimOuter + 1));
        using var innerKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * RegenRimInner + 1, 2 * RegenRimInner + 1));
        using var far = new Mat(); using var near = new Mat();
        Cv2.Dilate(hole, far, outerKernel);
        Cv2.Dilate(hole, near, innerKernel);
        using var rim = new Mat();
        Cv2.Subtract(far, near, rim);
        using var others = new Mat();   // 이 블록의 구멍이 아닌 지울 자리 (다른 글)
        using (var every = new Mat(eraseMask, roi)) using (var notText = new Mat())
        {
            Cv2.BitwiseNot(every, notText);
            Cv2.BitwiseAnd(rim, notText, rim);
            Cv2.Subtract(every, hole, others);
        }
        int n = Cv2.CountNonZero(rim);
        if (n < 32) return (false, 0, 0);   // 고리가 거의 없음

        using var im = new Mat(img, roi);
        using var gray = im.Channels() == 1 ? im.Clone() : im.CvtColor(ColorConversionCodes.BGR2GRAY);
        // 테두리 있는 풍선 안의 글이면 고리를 풍선 안쪽에서만 잼 (글이 테두리에 닿은 풍선은 고리에 테두리·풍선 밖이 들어와 그림으로 읽힘)
        // 풍선 안 흰 자리를 지나는 빗금은 셈 (글까지 이어진 빗금은 못 셈). 안쪽 고리가 거의 없으면 (글이 풍선을 꽉 채움) 평평한 바탕으로 봄
        using (var inside = DrawnOutlineInterior(gray, hole, others))
            if (inside != null)
            {
                Cv2.BitwiseAnd(rim, inside, rim);
                n = Cv2.CountNonZero(rim);
                if (n < 32) return (false, 1, 0);   // 글이 풍선을 꽉 채움 → 평평한 바탕
            }
        using var white = new Mat(); using var black = new Mat();
        Cv2.Threshold(gray, white, RegenWhite - 1, 255, ThresholdTypes.Binary);      // > 224 = ≥ 225
        Cv2.Threshold(gray, black, RegenBlack, 255, ThresholdTypes.BinaryInv);       // ≤ 30
        Cv2.BitwiseAnd(white, rim, white);
        Cv2.BitwiseAnd(black, rim, black);
        double w = Cv2.CountNonZero(white) / (double)n, b = Cv2.CountNonZero(black) / (double)n;
        // 평평 = 고리 거의 전부가 한 가지 밝기 (가운뎃값 ± RegenFlatTol). 흰 종이는 225 이상, 먹은 30 이하와 같은 말
        // 절대 문턱만 보면 누런 스캔·옅은 회색 풍선의 고리(31~224)가 흰색도 검정도 아니라 LaMa로 충분한 블록까지 대상이 됨
        int level = MedianOf(gray, rim);
        using var same = new Mat();
        Cv2.InRange(gray, new Scalar(level - RegenFlatTol), new Scalar(level + RegenFlatTol), same);
        Cv2.BitwiseAnd(same, rim, same);
        return (Cv2.CountNonZero(same) < RegenFlatRatio * n, w, b);
    }

    /// <summary>감지기가 놓친 글 획을 지울 글의 획 마스크에 더함</summary>
    /// <remarks>상자 안의 굵고 어두운 성분(밝기 &lt; <see cref="MissedDark"/>) 중 마스크에 닿은 글자 꼴을 <see cref="MissedGrowPx"/> 넓혀 더함.
    /// 더한 것에 닿은 것도 이어서 더하고 상자 밖은 안 건드림. 상자에 글 아닌 것이 섞였으면 (너무 크거나 굵음·변에 잘림·잔 성분이 많음) 그 블록은 손대지 않음 (그림 조각을 지우느니 놓친 글자를 남김).
    /// 한 칸 틈으로 이어진 것까지 더하는 규칙은 안 씀 (풍선 테두리의 호·속도선 조각을 글로 잡음).
    /// 온전히 덮인 글자(<see cref="MissedCovered"/>)가 없으면 어두운 성분이 전부 <see cref="MissedUnderCovered"/> 넘게 덮였을 때만 글자로 보고 마저 덮음</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="strokes">지울 글의 획 마스크 (쪽 크기, 제자리에서 더함)</param>
    /// <param name="block">글자 블록 상자</param>
    /// <returns>더한 획의 픽셀 수 (넓히기 전), 없으면 0</returns>
    internal static int AddMissedStrokes(Mat img, Mat strokes, Rect block)
    {
        block &= new Rect(0, 0, img.Width, img.Height);
        if (block.Width < 4 || block.Height < 4) return 0;
        using var msk = new Mat(strokes, block);
        if (Cv2.CountNonZero(msk) == 0) return 0;
        using var im = new Mat(img, block);
        using var gray = im.Channels() == 1 ? im.Clone() : im.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var thick = new Mat();
        Cv2.Threshold(gray, thick, MissedDark - 1, 255, ThresholdTypes.BinaryInv);
        using var openKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.MorphologyEx(thick, thick, MorphTypes.Open, openKernel);

        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(thick, labels, stats, cent, PixelConnectivity.Connectivity8);
        if (n <= 1) return 0;
        using var dist = new Mat();
        Cv2.DistanceTransform(thick, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);

        // 성분을 둘로: 마스크가 덮은 것(글자, 굵기·크기의 기준)과 덮지 않은 것(후보)
        var glyphs = new List<(double Thick, double Dim, double Area, Rect Box)>();
        var extras = new List<(int Label, Rect Box, int Area, double Thick, int Covered)>();
        using var comp = new Mat(); using var hit = new Mat();
        for (int i = 1; i < n; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (area < MissedMinArea) continue;
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            using var lab = new Mat(labels, box); using var d = new Mat(dist, box); using var m = new Mat(msk, box);
            Cv2.InRange(lab, new Scalar(i), new Scalar(i), comp);
            Cv2.MinMaxLoc(d, out _, out double half, out _, out _, comp);
            Cv2.BitwiseAnd(comp, m, hit);
            int covered = Cv2.CountNonZero(hit);
            if (covered >= MissedCovered * area) glyphs.Add((half * 2, Math.Max(box.Width, box.Height), area, box));
            else extras.Add((i, box, area, half * 2, covered));
        }
        if (extras.Count == 0) return 0;
        // 온전히 덮인 글자가 없음: 굵은 글자는 마스크가 획의 속만 덮어 남은 획이 구멍을 둘러싸고 먹이 번짐
        // 견줄 글자가 없어 글자다운지 못 따지므로, 어두운 것이 전부 절반 넘게 덮였을 때만 글자로 봄 (먹 바탕의 흰 글은 2~3할만 덮임)
        bool underCovered = glyphs.Count == 0;
        if (underCovered && extras.Any(e => e.Covered < MissedUnderCovered * e.Area)) return 0;
        if (!underCovered && extras.Count > Math.Max(MissedMaxCount, MissedMaxPerGlyph * glyphs.Count)) return 0;   // 톤 점처럼 잔 것이 깔린 상자 (장음 꼴까지 셈)

        // 기준은 넓이로 무게를 준 가운뎃값 (마스크에 든 잔 조각이 기준을 끌어내리지 않게)
        double stroke = underCovered ? 0 : WeightedMedian(glyphs.Select(g => (g.Thick, g.Area)));
        double dim = underCovered ? 0 : WeightedMedian(glyphs.Select(g => (g.Dim, g.Area)));
        int bw = block.Width, bh = block.Height;
        using var add = new Mat(bh, bw, MatType.CV_8UC1, Scalar.Black);
        using var growKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * MissedGrowPx + 1, 2 * MissedGrowPx + 1));
        int added = 0;
        // 장음은 글자 꼴 규칙에 안 맞아 남으니 그림이 섞여도 먼저 더함
        // 세로로 긴 상자면 세로쓰기
        bool vertical = bh >= bw;
        var glyphBoxes = glyphs.Select(g => g.Box).ToList();
        if (!underCovered)
            for (int k = extras.Count - 1; k >= 0; k--)
            {
                var e = extras[k];
                if (!IsDash(e.Box, e.Thick, glyphBoxes, stroke, dim, bw, bh, vertical)) continue;
                using var lab = new Mat(labels, e.Box); using var addRoi = new Mat(add, e.Box);
                Cv2.InRange(lab, new Scalar(e.Label), new Scalar(e.Label), comp);
                Cv2.BitwiseOr(addRoi, comp, addRoi);
                added += e.Area;
                extras.RemoveAt(k);
            }
        // 더한 것을 감지기 마스크만큼 넓혀 넣음
        int Finish()
        {
            if (added == 0) return 0;
            Cv2.Dilate(add, add, growKernel);
            Cv2.BitwiseOr(msk, add, msk);
            return added;
        }
        if (extras.Count == 0) return Finish();

        bool SideTouched(Rect side) { using var s = new Mat(msk, side); return Cv2.CountNonZero(s) > 0; }
        bool left = SideTouched(new Rect(0, 0, 2, bh)), right = SideTouched(new Rect(bw - 2, 0, 2, bh)),
             top = SideTouched(new Rect(0, 0, bw, 2)), bottom = SideTouched(new Rect(0, bh - 2, bw, 2));
        foreach (var e in underCovered ? [] : extras)
        {
            bool cutL = e.Box.X <= 0, cutT = e.Box.Y <= 0, cutR = e.Box.Right >= bw, cutB = e.Box.Bottom >= bh;
            int cuts = (cutL ? 1 : 0) + (cutT ? 1 : 0) + (cutR ? 1 : 0) + (cutB ? 1 : 0);
            bool onMaskSide = (!cutL || left) && (!cutT || top) && (!cutR || right) && (!cutB || bottom);
            bool glyphLike = Math.Max(e.Box.Width, e.Box.Height) <= MissedSizeMax * dim && e.Thick <= MissedThickMax * stroke
                && (cuts == 0 || (cuts == 1 && onMaskSide && e.Thick >= MissedCutThickMin * stroke));
            if (!glyphLike) return Finish();   // 글 아닌 것이 있으면 장음만 더함
        }

        // 마스크에 닿은 것부터 더하고 더한 것에 닿은 것을 이어서 더함 (반만 덮인 줄의 아래 글자들)
        using var cur = msk.Clone();
        if (added > 0)
        {
            using var grown = new Mat();
            Cv2.Dilate(add, grown, growKernel);
            Cv2.BitwiseOr(cur, grown, cur);
        }
        using var near = new Mat();
        using var touchKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * MissedTouchPx + 1, 2 * MissedTouchPx + 1));
        for (bool changed = true; changed && extras.Count > 0;)
        {
            changed = false;
            Cv2.Dilate(cur, near, touchKernel);
            for (int k = extras.Count - 1; k >= 0; k--)
            {
                var e = extras[k];
                using var lab = new Mat(labels, e.Box); using var nearRoi = new Mat(near, e.Box);
                Cv2.InRange(lab, new Scalar(e.Label), new Scalar(e.Label), comp);
                Cv2.BitwiseAnd(comp, nearRoi, hit);
                if (Cv2.CountNonZero(hit) == 0) continue;
                using var addRoi = new Mat(add, e.Box);
                Cv2.BitwiseOr(addRoi, comp, addRoi);
                added += e.Area;
                extras.RemoveAt(k);
                changed = true;
            }
            if (!changed) break;
            Cv2.Dilate(add, cur, growKernel);
            Cv2.BitwiseOr(cur, msk, cur);
        }
        return Finish();
    }

    /// <summary>장음 판정: 길이/폭 비 하한 · 길이 상한 · 글자와의 틈 상한 (글자 크기 배)</summary>
    internal const double DashAspectMin = 2.0, DashLengthMax = 8.0, DashGapMax = 1.0;

    /// <summary>마스크 밖 성분이 글자와 한 줄로 이어진 장음인지 봄</summary>
    /// <remarks>기둥 옆 머리카락·변에 잘린 테두리 조각은 아님</remarks>
    /// <param name="box">성분 상자 (블록 좌표)</param>
    /// <param name="thick">성분 굵기</param>
    /// <param name="glyphs">마스크가 덮은 글자 상자들</param>
    /// <param name="stroke">글 획 굵기</param>
    /// <param name="dim">글자 크기</param>
    /// <param name="bw">블록 폭</param>
    /// <param name="bh">블록 높이</param>
    /// <param name="vertical">세로쓰기인지</param>
    /// <returns>장음이면 true</returns>
    private static bool IsDash(Rect box, double thick, IReadOnlyList<Rect> glyphs, double stroke, double dim, int bw, int bh, bool vertical)
    {
        if (box.X <= 0 || box.Y <= 0 || box.Right >= bw || box.Bottom >= bh) return false;   // 상자 변에 잘림
        if (thick > MissedThickMax * stroke || Math.Max(box.Width, box.Height) > DashLengthMax * dim) return false;
        // 쓰는 방향으로 길쭉해야 함
        if (vertical ? box.Height < DashAspectMin * box.Width : box.Width < DashAspectMin * box.Height) return false;
        int cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2;
        foreach (var g in glyphs)
        {
            // 글자 폭(높이) 안에서 쓰는 방향으로 이어져야 함
            int gap = vertical ? Math.Max(0, Math.Max(g.Y - box.Bottom, box.Y - g.Bottom)) : Math.Max(0, Math.Max(g.X - box.Right, box.X - g.Right));
            bool inLine = vertical ? cx >= g.X && cx < g.Right : cy >= g.Y && cy < g.Bottom;
            if (inLine && gap <= DashGapMax * dim) return true;
        }
        return false;
    }

    /// <summary>어느 지울 블록의 것도 아닌 획을 지울 글의 획 마스크에서 비움</summary>
    /// <remarks>감지기는 상자로 안 잡은 글(손글씨 효과음)의 획도 마스크에 넣어서, 대사 지우기 창에 걸리면 반 토막만 지워짐.
    /// 상자 밖으로 나간 조각만 따짐 (상자 안 획은 늘 그 블록 것): 어느 상자의 1.15배 창에 통째로 들거나 딸린 획 성분의 <see cref="OwnShare"/> 이상이 상자 안이면 남기고, 아니면 남의 획이라 비움.
    /// 번역하지 않는 글은 지우지도 않음. 대사와 효과음이 한 덩어리여도 안의 대사는 남고 밖의 효과음만 빠짐</remarks>
    /// <param name="strokes">지울 글의 획 마스크 (쪽 크기, 제자리에서 비움)</param>
    /// <param name="owners">지울 블록마다 그 블록의 상자들 (<see cref="EmbeddedTranslator.OwnBoxes"/>: 합친 블록은 감지기 상자들, 아니면 블록 자신)</param>
    /// <returns>비운 픽셀 수</returns>
    internal static int DropUnownedStrokes(Mat strokes, IReadOnlyList<IReadOnlyList<Rect>> owners)
    {
        if (owners.Count == 0) return 0;   // 지울 블록이 없으면 가릴 것도 없음
        int w = strokes.Cols, h = strokes.Rows;
        var bounds = new Rect(0, 0, w, h);
        // 지울 블록들의 상자 (전부 합쳐서: 두 블록에 반씩 걸친 성분도 누군가의 것)와 창
        using var boxes = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        var windows = new List<Rect>();
        foreach (var parts in owners)
            foreach (var p in parts)
            {
                var box = p & bounds;
                if (box.Width <= 0 || box.Height <= 0) continue;
                boxes.Rectangle(box, Scalar.White, -1);
                windows.Add(Enlarge(p, 1.15, w, h));
            }
        // 따질 것은 상자 밖으로 나간 조각뿐
        using var outside = new Mat();
        using (var notBoxes = new Mat())
        {
            Cv2.BitwiseNot(boxes, notBoxes);
            Cv2.BitwiseAnd(strokes, notBoxes, outside);
        }
        if (Cv2.CountNonZero(outside) == 0) return 0;

        using var whole = new Mat(); using var wholeStats = new Mat(); using var cent = new Mat();
        int wholeCount = Cv2.ConnectedComponentsWithStats(strokes, whole, wholeStats, cent, PixelConnectivity.Connectivity8);
        using var pieces = new Mat(); using var pieceStats = new Mat();
        int pieceCount = Cv2.ConnectedComponentsWithStats(outside, pieces, pieceStats, cent, PixelConnectivity.Connectivity8);
        whole.GetArray(out int[] wholeOf);
        pieces.GetArray(out int[] pieceOf);
        boxes.GetArray(out byte[] inBox);
        var inside = new int[wholeCount];    // 성분마다 상자 안에 든 픽셀 수
        var parent = new int[pieceCount];    // 조각이 딸린 성분
        for (int i = 0; i < wholeOf.Length; i++)
        {
            if (wholeOf[i] == 0) continue;
            if (inBox[i] != 0) inside[wholeOf[i]]++;
            else parent[pieceOf[i]] = wholeOf[i];
        }

        var drop = new bool[pieceCount];
        bool any = false;
        for (int i = 1; i < pieceCount; i++)
        {
            var box = new Rect(pieceStats.At<int>(i, (int)ConnectedComponentsTypes.Left), pieceStats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                pieceStats.At<int>(i, (int)ConnectedComponentsTypes.Width), pieceStats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            if (windows.Any(win => win.Contains(box))) continue;   // 창 안에 통째로 든 조각은 남김
            if (inside[parent[i]] >= OwnShare * wholeStats.At<int>(parent[i], (int)ConnectedComponentsTypes.Area)) continue;   // 딸린 획 성분이 대부분 상자 안이면 남김
            drop[i] = any = true;
        }
        if (!any) return 0;
        var clear = new byte[pieceOf.Length];
        int dropped = 0;
        for (int i = 0; i < pieceOf.Length; i++) if (drop[pieceOf[i]]) { clear[i] = 255; dropped++; }
        using var clearMask = new Mat(h, w, MatType.CV_8UC1);
        clearMask.SetArray(clear);
        strokes.SetTo(Scalar.Black, clearMask);
        return dropped;
    }

    /// <summary>DropUnownedStrokes: 획 성분 넓이의 이만큼이 상자 안이면 상자 밖으로 나간 부분도 그 블록의 글</summary>
    internal const double OwnShare = 0.5;

    /// <summary>AddMissedStrokes: 어두운 밝기 (미만) · 성분 최소 넓이 · 마스크에 닿았다고 보는 거리 · 더할 때 넓히는 폭 (감지기 불림과 같은 3px)</summary>
    internal const int MissedDark = 110, MissedMinArea = 12, MissedTouchPx = 2, MissedGrowPx = 3;
    /// <summary>AddMissedStrokes: 이 비율 넘게 덮이면 글자 · 후보 크기·굵기 상한 (글자 크기·글 획의 배) · 변에 잘린 후보의 굵기 하한 (가는 테두리 선을 거름)</summary>
    internal const double MissedCovered = 0.9, MissedSizeMax = 1.3, MissedThickMax = 1.7, MissedCutThickMin = 0.6;
    /// <summary>AddMissedStrokes: 온전히 덮인 글자가 없을 때 어두운 성분이 전부 이 비율 넘게 덮였으면 덜 덮인 굵은 글자로 봄</summary>
    internal const double MissedUnderCovered = 0.5;
    /// <summary>AddMissedStrokes: 후보가 이 수와 글자 수 × 비율 중 큰 쪽을 넘으면 톤으로 봄</summary>
    internal const int MissedMaxCount = 3;
    internal const double MissedMaxPerGlyph = 0.6;

    /// <summary>무게를 준 가운뎃값을 구함 (값으로 줄 세워 무게의 누적이 절반을 넘는 첫 값)</summary>
    /// <returns>가운뎃값 (비었으면 0)</returns>
    internal static double WeightedMedian(IEnumerable<(double Value, double Weight)> items)
    {
        var sorted = items.OrderBy(v => v.Value).ToList();
        double total = sorted.Sum(v => v.Weight), run = 0;
        foreach (var v in sorted)
        {
            run += v.Weight;
            if (run >= total / 2) return v.Value;
        }
        return sorted.Count > 0 ? sorted[^1].Value : 0;
    }

    /// <summary>RegenStats: 고리 안·바깥 거리 (구멍 밖 px) · 흰/검은 문턱 (진단용) · 평평하다고 보는 밝기 폭 (고리 가운뎃값 ± 이만큼)</summary>
    internal const int RegenRimInner = 2, RegenRimOuter = 8, RegenWhite = 225, RegenBlack = 30, RegenFlatTol = 30;
    /// <summary>고리에서 한 가지 밝기(가운뎃값 ± <see cref="RegenFlatTol"/>)인 비율이 이 이상이면 평평한 바탕 (LaMa 그대로)</summary>
    /// <remarks>낮추면 빗금 든 풍선(가는 선이 고리의 5~7%뿐)이 LaMa에 남고, 올리면 압축 잡음 한두 픽셀에 흰 풍선이 SDXL로 감 (창 하나에 1분)</remarks>
    internal const double RegenFlatRatio = 0.98;
    /// <summary>단색 판정: 글 둘레 띠 가운데 잴 수 있는(풍선 안) 자리가 이 몫에 못 미치면 단색 풍선이 아님</summary>
    internal const double SolidBandMin = 0.05;

    /// <summary>TrySolidFill이 블록을 넓히는 배율 (풍선 테두리가 들어오게)</summary>
    public const double SolidRoiRatio = 1.7;

    /// <summary>단색 바탕인지 판정해 칠할 자리와 평균색을 구함 (BT check_need_inpaint에서 출발)</summary>
    /// <remarks>지우기(<see cref="TrySolidFill"/>): 글 획 둘레 띠(<see cref="BandPx"/>)의 글 밖 픽셀이 한 색이면 칠할 자리 (획 둘레 <see cref="FillPx"/> + 띠에 갇힌 얼룩).
    /// 풍선 판정(<see cref="IsInBubble"/>, wholeBalloon): 글을 감싸는 테두리 안 전체가 한 색이면 그 영역</remarks>
    /// <param name="im">창 그림 (BGR)</param>
    /// <param name="msk">글 마스크 (창 크기)</param>
    /// <param name="wholeBalloon">true면 풍선 판정 방식</param>
    /// <returns>(칠할 자리 마스크 (호출자가 해제), 평균색), 단색이 아니면 null</returns>
    private static (Mat Mask, Scalar Mean)? SolidPlan(Mat im, Mat msk, bool wholeBalloon = false)
    {
        var ballonMask = ExtractBallonMask(im, msk);
        if (ballonMask == null) return null;
        if (wholeBalloon)
        {
            // 풍선 판정은 영역 전체로 잼: 띠만 보면 그림 위의 글도 둘레 15px만 평평하면 풍선으로 오인되어 풍선 밖 효과음이 번역·삭제됨
            using var all = new Mat();
            Cv2.BitwiseNot(msk, all);
            Cv2.BitwiseAnd(ballonMask, all, all);
            if (Cv2.CountNonZero(all) < 32) { ballonMask.Dispose(); return null; }
            Cv2.MeanStdDev(im, out var m0, out var s0, all);
            double max0 = Math.Max(s0.Val0, Math.Max(s0.Val1, s0.Val2));
            if (max0 >= (StdOf(s0.Val0, s0.Val1, s0.Val2) > 1 ? 7 : 10)) { ballonMask.Dispose(); return null; }
            return (ballonMask, new Scalar(m0.Val0, m0.Val1, m0.Val2));
        }

        // 바탕이 한 색인지는 글 둘레 띠(획에서 BandPx 안, 풍선 안쪽에서 테두리 선 RimPx는 뺀 곳)의 글 아닌 픽셀로만 잼
        // 풍선 전체로 재면 글 옆의 머리카락·옅은 톤이 묻혀 통과하고, 통째로 칠한 흰 자리가 테두리·밖 그림을 덮음
        using var bandKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * BandPx + 1, 2 * BandPx + 1));
        using var band = new Mat();
        Cv2.Dilate(msk, band, bandKernel);
        using var rimKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * RimPx + 1, 2 * RimPx + 1));
        using var inner = new Mat();
        Cv2.Erode(ballonMask, inner, rimKernel);
        using var nonText = new Mat();
        Cv2.BitwiseNot(msk, nonText);
        Cv2.BitwiseAnd(nonText, band, nonText);
        Cv2.BitwiseAnd(nonText, inner, nonText);
        if (Cv2.CountNonZero(nonText) < 32) { ballonMask.Dispose(); return null; }
        // 잴 자리가 띠의 한 줌뿐이면 풍선을 글의 흰 테로 잘못 잡은 것 (망점 풍선 위 흰 테 글 — 칠하면 흰 네모가 남음)
        using (var ring = new Mat())
        {
            Cv2.Subtract(band, msk, ring);
            if (Cv2.CountNonZero(nonText) < SolidBandMin * Cv2.CountNonZero(ring)) { ballonMask.Dispose(); return null; }
        }

        // 감지기가 놓친 작은 얼룩(후리가나·점)은 바탕에서 빼고 잰 뒤 글과 같이 칠함
        using var marks = EnclosedMarks(im, nonText, band, inner);
        if (marks != null) Cv2.Subtract(nonText, marks, nonText);

        Cv2.MeanStdDev(im, out var mean, out var std, nonText);
        double stdMax = Math.Max(std.Val0, Math.Max(std.Val1, std.Val2));
        double stdSpread = StdOf(std.Val0, std.Val1, std.Val2);
        double thresh = stdSpread > 1 ? 7 : 10; // BT와 같은 문턱: 채널별 편차가 다르면(컬러) 7, 아니면 10 (재는 자리만 띠로 좁힘)
        if (stdMax >= thresh) { ballonMask.Dispose(); return null; }

        // 칠할 자리 = 글 획 마스크(7px쯤 불림)를 FillPx 더 넓힌 것 ∩ 풍선 안 (안티에일리어싱까지 덮고 풍선 밖은 안 건드림)
        using var fillKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * FillPx + 1, 2 * FillPx + 1));
        var fill = new Mat();
        Cv2.Dilate(msk, fill, fillKernel);
        if (marks != null) Cv2.BitwiseOr(fill, marks, fill);
        Cv2.BitwiseAnd(fill, ballonMask, fill);
        ballonMask.Dispose();
        return (fill, new Scalar(mean.Val0, mean.Val1, mean.Val2));
    }

    /// <summary>글 둘레 띠 안에 갇힌 작은 얼룩(감지기가 놓친 후리가나·점)의 자리를 구함</summary>
    /// <remarks>얼룩 = 띠의 글 아닌 픽셀 중 바탕(가운뎃값)에서 <see cref="MarkDeviation"/> 넘게 벗어난 것의 성분. 띠 가장자리에 닿은 성분은 밖에서 들어온 선(머리카락)이라 빼지도 칠하지도 않음.
    /// 갇힌 것의 합이 띠의 <see cref="MarkMaxRatio"/>를 넘으면 얼룩이 아니라 그림·놓친 글자 줄. 이 처리가 없으면 24px짜리 얼룩 하나가 편차를 넘겨 깨끗한 흰 풍선이 LaMa로 넘어감</remarks>
    /// <param name="im">창 그림</param>
    /// <param name="nonText">띠의 글 아닌 픽셀</param>
    /// <param name="band">글 둘레 띠</param>
    /// <param name="inner">풍선 안쪽 (테두리 선을 뺀 것)</param>
    /// <returns>얼룩 자리 (넓힘, 호출자가 해제), 없으면 null</returns>
    private static Mat? EnclosedMarks(Mat im, Mat nonText, Mat band, Mat inner)
    {
        int total = Cv2.CountNonZero(nonText);
        using var gray = im.Channels() == 1 ? im.Clone() : im.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var hist = new Mat();
        Cv2.CalcHist(new[] { gray }, new[] { 0 }, nonText, hist, 1, new[] { 256 }, new[] { new Rangef(0, 256) });
        int median = 0;
        for (double run = 0; median < 256; median++)
        {
            run += hist.At<float>(median);
            if (run >= total / 2.0) break;
        }
        using var off = new Mat();
        Cv2.Absdiff(gray, new Scalar(median), off);
        Cv2.Threshold(off, off, MarkDeviation, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(off, nonText, off);
        int offPx = Cv2.CountNonZero(off);
        if (offPx == 0 || offPx > MarkScanRatio * total) return null;   // 톤·그림 위라 성분을 셀 것도 없음

        // 띠 가장자리 = 띠∩풍선 안쪽의 바깥 (1px 안쪽까지). 여기에 닿은 성분은 밖에서 들어온 것
        using var edge = new Mat();
        Cv2.BitwiseAnd(band, inner, edge);
        Cv2.BitwiseNot(edge, edge);
        using var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.Dilate(edge, edge, k3);

        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(off, labels, stats, cent, PixelConnectivity.Connectivity8);
        var marks = new Mat(im.Rows, im.Cols, MatType.CV_8UC1, Scalar.Black);
        int kept = 0;
        using var comp = new Mat(); using var hit = new Mat();
        for (int i = 1; i < n; i++)
        {
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            using var lab = new Mat(labels, box); using var e = new Mat(edge, box);
            Cv2.InRange(lab, new Scalar(i), new Scalar(i), comp);
            Cv2.BitwiseAnd(comp, e, hit);
            if (Cv2.CountNonZero(hit) > 0) continue;   // 띠 가장자리에 닿으면 밖에서 들어온 선
            using var dst = new Mat(marks, box);
            Cv2.BitwiseOr(dst, comp, dst);
            kept += stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
        }
        if (kept == 0 || kept > MarkMaxRatio * total) { marks.Dispose(); return null; }   // 얼룩이 없거나 너무 많으면 (그림·놓친 글자 줄) 안 씀
        using var grow = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * MarkGrowPx + 1, 2 * MarkGrowPx + 1));
        Cv2.Dilate(marks, marks, grow);
        return marks;
    }

    /// <summary>EnclosedMarks: 바탕에서 이만큼 넘게 벗어나면 얼룩 픽셀 · 칠할 때 넓히는 폭</summary>
    internal const int MarkDeviation = 40, MarkGrowPx = 2;
    /// <summary>EnclosedMarks: 갇힌 얼룩 합이 띠의 이 비율을 넘으면 얼룩이 아님 · 벗어난 픽셀이 이 비율을 넘으면 세지도 않음 (톤)</summary>
    internal const double MarkMaxRatio = 0.015, MarkScanRatio = 0.10;

    /// <summary>SolidPlan: 바탕색 재는 띠의 폭 (획에서 px) · 풍선 안쪽에서 빼는 테두리 선 폭 · 칠하는 자리를 획에서 넓히는 폭</summary>
    internal const int BandPx = 15, RimPx = 4, FillPx = 5;

    /// <summary>IsInBubble의 창: 블록을 이 배율로 넓히되 쪽 너비·높이의 이 비율보다는 작지 않게 (짧은 글은 풍선이 글의 몇 배라서)</summary>
    public const double BubbleRoiRatio = 3.0, BubbleRoiMinWidthOfPage = 0.4, BubbleRoiMinHeightOfPage = 0.3;
    /// <summary>풍선 안(글 밖) 픽셀의 표준편차 상한: 이보다 어지러우면 그림 선이 우연히 닫힌 것(칸·몸 윤곽)</summary>
    public const double BubbleInsideStdMax = 40;

    /// <summary>블록의 글이 말풍선 안에 있는지 판정</summary>
    /// <remarks>글을 감싸는 닫힌 테두리가 창(<see cref="BubbleRoiRatio"/>) 안쪽에서 닫히고 그 안이 어지럽지 않으면 풍선 (창 가장자리에 닿으면 억지로 닫은 테두리나 큰 칸이라 아님).
    /// 테두리 없는 흰 바탕의 글·그림 위의 효과음·칸 테두리만 감싸는 글은 false.
    /// 번역을 풍선 안의 글로 좁히는 데 씀 (AppSettings.TranslateBubbleOnly, 사용자 결정): 그런 글은 번역기가 폭주하기 쉽고 식자해도 그림을 가림</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="block">글자 블록 상자</param>
    /// <returns>풍선 안이면 true</returns>
    public static bool IsInBubble(Mat img, Mat textMask, Rect block) => IsInBubble(img, textMask, block, out _);

    /// <summary>IsInBubble의 판정 사유 (진단·하네스용)</summary>
    public enum BubbleVerdict { NoText, NoOutline, TouchesWindow, Busy, Bubble, PlainBackground }

    /// <summary>IsInBubble + 판정 사유</summary>
    /// <param name="why">판정 사유</param>
    /// <returns>풍선 안이면 true</returns>
    public static bool IsInBubble(Mat img, Mat textMask, Rect block, out BubbleVerdict why)
    {
        why = BubbleVerdict.NoText;
        var roi = Enlarge(block, BubbleRoiRatio, img.Width, img.Height);
        int minW = (int)(img.Width * BubbleRoiMinWidthOfPage), minH = (int)(img.Height * BubbleRoiMinHeightOfPage);   // 비율이 1 미만이라 늘 쪽 안
        if (roi.Width < minW || roi.Height < minH)
        {
            int cw = Math.Max(roi.Width, minW), ch = Math.Max(roi.Height, minH);
            int x = Math.Clamp(block.X + block.Width / 2 - cw / 2, 0, img.Width - cw), y = Math.Clamp(block.Y + block.Height / 2 - ch / 2, 0, img.Height - ch);
            roi = new Rect(x, y, cw, ch);
        }
        using var im = new Mat(img, roi);
        // 이 블록의 글만 남김 (이웃 풍선의 글이 들어오면 그 글까지 감싸는 테두리를 못 찾고, 창 가장자리에 걸린 글은 억지로 닫는 사각형을 끊음)
        using var view = new Mat(textMask, roi);   // ROI 머리도 해제 (finalizer에 맡기지 않게)
        using var msk = view.Clone();
        // 블록을 15% 넓힌 자리 (이웃 풍선 글은 밖). 좁은 세로 기둥은 15%가 1~2px뿐이라 불린 획이 잘리므로 적어도 8px
        var own = (Enlarge(block, 1.15, img.Width, img.Height) | Pad(block, 8, img.Width, img.Height)) & roi;
        using (var keep = new Mat(msk.Size(), MatType.CV_8UC1, Scalar.Black))
        {
            Cv2.Rectangle(keep, new Rect(own.X - roi.X, own.Y - roi.Y, own.Width, own.Height), Scalar.White, -1);
            Cv2.BitwiseAnd(msk, keep, msk);
        }
        if (Cv2.CountNonZero(msk) == 0) return true;   // 판정할 획이 없으면 모르는 것이라 번역 쪽으로 (조용히 빼지 않음)
        if (ClosedOutline(im, msk, roi, img.Size(), out why)) return true;

        // 닫힌 테두리가 없어도 바탕이 단색이면 (SolidPlan) 테두리를 못 읽은 풍선이거나 흰 바탕의 글이라 번역함. 그림 위에 그려진 글만 남음
        var near = Enlarge(block, SolidRoiRatio, img.Width, img.Height);
        using var imNear = new Mat(img, near);
        using var mskNear = new Mat(textMask, near);
        if (Cv2.CountNonZero(mskNear) > 0 && SolidPlan(imNear, mskNear, wholeBalloon: true) is { } plain)
        {
            plain.Mask.Dispose();
            why = BubbleVerdict.PlainBackground;
            return true;
        }
        return false;
    }

    /// <summary>OnWhitePaper: 둘레 띠 안쪽·바깥 px · 흰 비율 하한 · 띠 최소 픽셀</summary>
    internal const int PaperRingInner = 4, PaperRingOuter = 14, PaperRingMinPx = 30;
    internal const double PaperWhiteMin = 0.6;

    /// <summary>블록 글이 흰 바탕 위에 쓰였는지 봄</summary>
    /// <remarks>풍선 판정이 놓친 가시 풍선 속 신음을 잡으려 씀</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="textMask">감지기 글자 마스크 (쪽 크기)</param>
    /// <param name="block">글자 블록 상자</param>
    /// <returns>흰 바탕이면 true (띠가 작으면 false)</returns>
    public static bool OnWhitePaper(Mat img, Mat textMask, Rect block)
    {
        block &= new Rect(0, 0, img.Width, img.Height);
        if (block.Width < 2 || block.Height < 2) return false;
        var win = Enlarge(block, 1.3, img.Width, img.Height);
        using var im = new Mat(img, win);
        using var gray = im.Channels() == 1 ? im.Clone() : im.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var all = new Mat(textMask, win);
        // 이 블록의 획만 띠 중심으로 (이웃 글은 띠에서 뺌)
        using var own = new Mat(win.Height, win.Width, MatType.CV_8UC1, Scalar.Black);
        var local = new Rect(block.X - win.X, block.Y - win.Y, block.Width, block.Height);
        using (var src = new Mat(textMask, block))
        using (var dst = new Mat(own, local))
            src.CopyTo(dst);
        if (Cv2.CountNonZero(own) == 0) return false;
        using var outer = new Mat(); using var inner = new Mat();
        using (var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * PaperRingOuter + 1, 2 * PaperRingOuter + 1))) Cv2.Dilate(own, outer, k);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * PaperRingInner + 1, 2 * PaperRingInner + 1))) Cv2.Dilate(own, inner, k);
        using var ring = new Mat();
        Cv2.BitwiseOr(inner, all, inner);
        Cv2.BitwiseNot(inner, inner);
        Cv2.BitwiseAnd(outer, inner, ring);
        int total = Cv2.CountNonZero(ring);
        if (total < PaperRingMinPx) return false;
        using var white = new Mat();
        Cv2.Threshold(gray, white, 199, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(white, ring, white);
        return Cv2.CountNonZero(white) >= PaperWhiteMin * total;
    }

    /// <summary>ClosedOutline의 테두리 찾기 값 (글 마스크 깎기 · canny 문턱 · 잇는 폭 · 덮임 비율): BT 기본값보다 풍선을 더 찾음 (잇는 폭을 13px로 키우면 되레 줄어듦)</summary>
    public const int BubbleTextErode = 9, BubbleCanny1 = 40, BubbleCanny2 = 100, BubbleEdgeDilate = 9;
    public const double BubbleCover = 0.8;

    /// <summary>글을 감싸는 닫힌 테두리가 창 안쪽에서 닫히고 안이 어지럽지 않은지 (IsInBubble의 첫 규칙)</summary>
    /// <param name="im">창 그림 (BGR)</param>
    /// <param name="msk">글 마스크 (창 크기)</param>
    /// <param name="roi">창 (쪽 좌표)</param>
    /// <param name="img">쪽 크기</param>
    /// <param name="why">판정 사유</param>
    /// <returns>풍선이면 true</returns>
    private static bool ClosedOutline(Mat im, Mat msk, Rect roi, Size img, out BubbleVerdict why)
    {
        why = BubbleVerdict.NoOutline;
        using var core = new Mat();
        using var erodeKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(BubbleTextErode, BubbleTextErode));
        Cv2.Erode(msk, core, erodeKernel);
        using var ballonMask = ExtractBallonMask(im, msk, BubbleCanny1, BubbleCanny2, BubbleEdgeDilate, BubbleCover, Cv2.CountNonZero(core) > 0 ? core : null);
        if (ballonMask == null) return false;
        var bounds = Cv2.BoundingRect(ballonMask);
        why = BubbleVerdict.TouchesWindow;
        // 창에 닿음 = 닫힌 풍선이 아님 (억지로 닫은 사각형·칸). 창이 쪽 가장자리에 있는 쪽은 예외: 쪽 가장자리에 잘린 풍선도 풍선
        bool left = bounds.X <= 1 && roi.X > 0, top = bounds.Y <= 1 && roi.Y > 0;
        bool right = bounds.Right >= im.Cols - 1 && roi.Right < img.Width, bottom = bounds.Bottom >= im.Rows - 1 && roi.Bottom < img.Height;
        if (left || top || right || bottom) return false;

        why = BubbleVerdict.Busy;
        using var nonText = new Mat();
        Cv2.BitwiseNot(msk, nonText);
        Cv2.BitwiseAnd(ballonMask, nonText, nonText);
        if (Cv2.CountNonZero(nonText) < 32) return false;
        Cv2.MeanStdDev(im, out _, out var std, nonText);
        if (Math.Max(std.Val0, Math.Max(std.Val1, std.Val2)) > BubbleInsideStdMax) return false;   // 안이 그림으로 어지러움
        why = BubbleVerdict.Bubble;
        return true;
    }

    /// <summary>글을 감싸는 가장 작은 닫힌 컨투어로 풍선 마스크를 만듦 (255 = 풍선 내부, 글 포함)</summary>
    /// <remarks>기본값은 BT 그대로 (<see cref="TrySolidFill"/>이 씀, 바꾸면 지움 결과가 달라짐). <see cref="IsInBubble"/>은 테두리를 더 잘 잇는 값을 넘김:
    /// core로 글 상자·덮임을 재고 cover만큼만 덮여도 후보로 봄 (CTD 마스크가 풍선 테두리에 닿아 글을 전부 감싸는 테두리를 못 찾던 것)</remarks>
    /// <param name="im">창 그림 (BGR)</param>
    /// <param name="textMask">글 마스크 (창 크기)</param>
    /// <param name="canny1">Canny 낮은 문턱</param>
    /// <param name="canny2">Canny 높은 문턱</param>
    /// <param name="dilate">테두리 잇는 폭 (px)</param>
    /// <param name="cover">글이 이 비율 넘게 덮여야 후보</param>
    /// <param name="core">깎은 글 마스크 (없으면 textMask)</param>
    /// <returns>풍선 마스크 (호출자가 해제), 못 찾으면 null</returns>
    private static Mat? ExtractBallonMask(Mat im, Mat textMask, int canny1 = 70, int canny2 = 140, int dilate = 3, double cover = 1.0, Mat? core = null)
    {
        int h = im.Rows, w = im.Cols;
        var measured = core ?? textMask;
        long textSum = Cv2.Sum(measured).Val0 > 0 ? (long)(Cv2.Sum(measured).Val0) : 0;
        if (textSum == 0) return null;

        using var blur = new Mat();
        Cv2.GaussianBlur(im, blur, new Size(3, 3), 0);
        using var canny = new Mat();
        Cv2.Canny(blur, canny, canny1, canny2, 3, true);
        using var dilateKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(dilate, dilate));
        Cv2.Dilate(canny, canny, dilateKernel);

        // 텍스트 bbox
        using var nz = new Mat();
        Cv2.FindNonZero(measured, nz);
        if (nz.Empty()) return null;
        var br = Cv2.BoundingRect(nz);

        // 닫히지 않은 풍선 대비: 가장자리에 흰 사각형을 둘러 강제로 닫음
        Cv2.Rectangle(canny, new Rect(0, 0, w - 1, h - 1), Scalar.White, 1);
        using (var notText = new Mat())
        {
            if (dilate > 3)   // 기본 경로(TrySolidFill)는 3이라 아래를 안 탐. core가 비는 작은 글(9px 깎기에 다 깎인 글)도 띠는 빼야 함
            {
                // 글 획의 가장자리도 dilate만큼 번졌으므로 그 띠가 글을 감싸는 테두리로 잡히지 않게 같은 폭으로 넓혀 뺌
                using var wide = new Mat();
                using var wideKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(dilate, dilate));
                Cv2.Dilate(textMask, wide, wideKernel);
                Cv2.BitwiseNot(wide, notText);
            }
            else Cv2.BitwiseNot(textMask, notText);
            Cv2.BitwiseAnd(canny, notText, canny);
            // 글이 창 가장자리에 닿으면 위 AND가 억지로 닫은 사각형까지 지워 풍선 안이 밖과 이어져 FindContours가 구멍으로 못 봄 → 풍선 판정 경로에서만 사각형을 다시 그림
            if (dilate > 3) Cv2.Rectangle(canny, new Rect(0, 0, w - 1, h - 1), Scalar.White, 1);
        }

        Cv2.FindContours(canny, out var cons, out _, RetrievalModes.CComp, ContourApproximationModes.ApproxNone);
        double minArea = (double)w * h;
        Mat? best = null;
        foreach (var con in cons)
        {
            var cb = Cv2.BoundingRect(con);
            // 텍스트 bbox를 완전히 포함해야 풍선 후보
            if (cb.X > br.X || cb.Y > br.Y || cb.Right < br.Right || cb.Bottom < br.Bottom) continue;
            var tmp = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
            Cv2.DrawContours(tmp, new[] { con }, -1, Scalar.White, -1);
            using var overlap = new Mat();
            Cv2.BitwiseAnd(tmp, measured, overlap);
            if ((long)Cv2.Sum(overlap).Val0 >= cover * textSum)
            {
                double area = Cv2.ContourArea(con);
                if (area < minArea)
                {
                    minArea = area;
                    best?.Dispose();
                    best = tmp;
                    continue;
                }
            }
            tmp.Dispose();
        }
        return best;
    }

    /// <summary>사각형을 중심 기준으로 ratio배 넓힘 (그림 안으로 자름)</summary>
    /// <returns>넓힌 사각형</returns>
    public static Rect Enlarge(Rect r, double ratio, int imW, int imH)
    {
        int cw = (int)(r.Width * ratio), ch = (int)(r.Height * ratio);
        int x = r.X - (cw - r.Width) / 2, y = r.Y - (ch - r.Height) / 2;
        int x1 = Math.Max(0, x), y1 = Math.Max(0, y);
        int x2 = Math.Min(imW, x + cw), y2 = Math.Min(imH, y + ch);
        return new Rect(x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
    }

    /// <summary>사각형을 사방으로 px만큼 넓힘 (그림 안으로 자름)</summary>
    /// <returns>넓힌 사각형</returns>
    private static Rect Pad(Rect r, int px, int imW, int imH)
    {
        int x1 = Math.Max(0, r.X - px), y1 = Math.Max(0, r.Y - px);
        int x2 = Math.Min(imW, r.Right + px), y2 = Math.Min(imH, r.Bottom + px);
        return new Rect(x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
    }

    /// <summary>값들의 표준편차를 구함</summary>
    private static double StdOf(params double[] v)
    {
        double m = v.Average();
        return Math.Sqrt(v.Select(x => (x - m) * (x - m)).Average());
    }
}
