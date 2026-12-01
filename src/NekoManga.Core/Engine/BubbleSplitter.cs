using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>말풍선 블록을 풍선 단위로 나누고 합침 (Split · MergeSiblings · SplitOffGiants)</summary>
/// <remarks>CTD는 가까운 글을 한 블록으로 묶어서 테두리가 붙은 풍선 2~3개가 블록 하나로 잡히면 OCR·번역·식자가 한 덩어리가 됨.
/// 나누는 기준: 검출기가 마스크를 7px 불려 두므로 같은 풍선 안의 글 기둥은 5px만 더 불려도 붙고, 다른 풍선의 글 사이엔 테두리·여백이 있어 떨어짐.
/// 결합 풍선도 글 간격은 유지돼 통함 (흰 영역 분리나 침식은 결합 풍선에서 다 실패)</remarks>
public static class BubbleSplitter
{
    /// <summary>블록 안 글이 떨어진 덩어리 여럿이면 덩어리(풍선)별 블록으로 나눔</summary>
    /// <remarks>나눌지는 큰 덩어리(전체 글의 6% 이상)로 정하고, 흰 바탕의 작은 덩어리(기둥 끝·짧은 기둥)는 먹선 없이 글자 하나 거리 안의 대사 묶음에 붙임</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="block">나눌 블록</param>
    /// <param name="others">감지기가 낸 블록들 (자신 포함 가능, 이웃 블록 글을 가리는 데 씀)</param>
    /// <returns>풍선별 블록들 (나눌 게 없거나 실패하면 원래 블록 하나)</returns>
    public static List<DetectedBlock> Split(Mat img, Mat textMask, DetectedBlock block, IReadOnlyList<DetectedBlock>? others = null)
    {
        var one = new List<DetectedBlock> { block };
        Mat? pageGray = null;   // 쪽 그레이는 처음 쓸 때 한 번만 만듦
        try
        {
            var rect = new Rect(block.X1, block.Y1, block.X2 - block.X1, block.Y2 - block.Y1);
            // 1.25배면 가장자리 글이 잘려 덩어리 수를 틀리게 셈 → 1.6배
            var roi = BubbleSolver.Enlarge(rect, 1.6, img.Width, img.Height);
            using var tm = new Mat(textMask, roi);
            if (Cv2.CountNonZero(tm) < 300) return one;   // 글자 픽셀이 너무 적음

            using var tdil = new Mat();
            Cv2.Dilate(tm, tdil, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5)));
            using var tLabels = new Mat();
            using var tStats = new Mat();
            using var tCent = new Mat();
            int nText = Cv2.ConnectedComponentsWithStats(tdil, tLabels, tStats, tCent, PixelConnectivity.Connectivity8);
            if (nText <= 2) return one; // 덩어리 하나 = 풍선 하나

            long totalArea = 0;
            var comps = new List<(int Area, Rect Box)>();
            for (int ti = 1; ti < nText; ti++)
            {
                int area = tStats.At<int>(ti, (int)ConnectedComponentsTypes.Area);
                totalArea += area;
                comps.Add((area, new Rect(
                    tStats.At<int>(ti, (int)ConnectedComponentsTypes.Left),
                    tStats.At<int>(ti, (int)ConnectedComponentsTypes.Top),
                    tStats.At<int>(ti, (int)ConnectedComponentsTypes.Width),
                    tStats.At<int>(ti, (int)ConnectedComponentsTypes.Height))));
            }

            // 잡티(획 조각·테두리 잔상)는 나눌지 셀 때 빼고 덩어리가 둘 이상일 때만 나눔
            // ROI에 끌려 들어온 이웃 블록의 글(원래 박스 밖)은 제외 (중복 블록 방지)
            var origLocal = new Rect(rect.X - roi.X, rect.Y - roi.Y, rect.Width, rect.Height);
            double InsideShare(Rect box)   // 상자 넓이 중 원래 블록 안에 든 몫
            {
                var inter = box.Intersect(origLocal);
                return inter.Width > 0 && inter.Height > 0 ? (double)inter.Width * inter.Height / ((double)box.Width * box.Height) : 0;
            }
            // 덩어리(라벨) 중 원래 블록 안이고 이웃 블록 자리 밖인 몫의 넓이·상자, 없으면 null
            (int Area, Rect Box)? InsidePart(int label)
            {
                var inBox = origLocal & new Rect(0, 0, tLabels.Cols, tLabels.Rows);
                if (inBox.Width <= 0 || inBox.Height <= 0) return null;
                using var part = new Mat(tLabels.Size(), MatType.CV_8UC1, Scalar.Black);
                using (var src = new Mat(tLabels, inBox))
                using (var dst = new Mat(part, inBox))
                    Cv2.InRange(src, new Scalar(label), new Scalar(label), dst);
                foreach (var o in others ?? [])
                {
                    if (o == block) continue;
                    var r = new Rect(o.X1 - roi.X, o.Y1 - roi.Y, o.X2 - o.X1, o.Y2 - o.Y1) & new Rect(0, 0, part.Cols, part.Rows);
                    if (r.Width <= 0 || r.Height <= 0) continue;
                    using var hide = new Mat(part, r);
                    hide.SetTo(Scalar.Black);
                }
                int area = Cv2.CountNonZero(part);
                return area == 0 ? null : (area, Cv2.BoundingRect(part));
            }
            bool InBlock(Rect box) => InsideShare(box) >= 0.3;
            double noise = Math.Max(150, totalArea * 0.06);   // 이보다 작으면 나눌지 셈할 때 안 침
            var majors = comps.Where(c => c.Area >= noise && InBlock(c.Box)).ToList();
            if (majors.Count < 2) return one;
            var smalls = comps.Where(c => c.Area < noise && InBlock(c.Box)).Select(c => c.Box).ToList();

            // 세로로 띄어 쓴 덩어리는 다시 합침: 같은 글 기둥(x 겹침 큼)이고 사이에 먹선(풍선 테두리)이 없으면 한 풍선
            // 다른 풍선이면 x가 어긋나거나 (결합 풍선) 사이에 테두리 먹선이 지나감
            using var imRoi = new Mat(img, roi);
            using var gray = new Mat();
            Cv2.CvtColor(imRoi, gray, ColorConversionCodes.BGR2GRAY);
            Mat PageGray()
            {
                if (pageGray == null) { pageGray = new Mat(); Cv2.CvtColor(img, pageGray, ColorConversionCodes.BGR2GRAY); }
                return pageGray;
            }
            DetectedBlock At(Rect r) => new(roi.X + r.X, roi.Y + r.Y, roi.X + r.Right, roi.Y + r.Bottom, block.Confidence, block.LangJa);
            // 겹친 풍선(안이 이어진 풍선)은 위아래로 놓여도 사이에 먹선이 없으므로, 목이 가르면 다시 안 붙임 (NeckBetween)
            bool Neck(Rect a, Rect b) => NeckBetween(PageGray(), At(a), At(b));
            var parent = Enumerable.Range(0, majors.Count).ToArray();
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            for (int a = 0; a < majors.Count; a++)
                for (int b = a + 1; b < majors.Count; b++)
                    if (SameBubble(gray, majors[a].Box, majors[b].Box) && !Neck(majors[a].Box, majors[b].Box))
                        parent[Find(a)] = Find(b);
            var inBlock = majors;
            majors = majors
                .Select((c, i) => (Comp: c, Root: Find(i)))
                .GroupBy(t => t.Root)
                .Select(grp => grp.Select(t => t.Comp).Aggregate((x, y) => (x.Area + y.Area, x.Box.Union(y.Box))))
                .ToList();
            if (majors.Count < 2) return one;
            // 이웃 블록 글과 마스크로 닿아 상자 대부분이 블록 밖인 덩어리 (기둥 끝 ♡가 아래 블록 첫 글자에 닿음) — 블록이 갈릴 때 버리면 블록 안 기둥이 번역도 지우기도 안 됨
            // 블록 안 몫(이웃 블록 자리 뺌)이 크고 블록 안 다른 글과 같은 흰 바탕(풍선)이면 그 몫만 제 묶음으로 씀 (풍선 밖 그림 획은 안 살림)
            // 안 갈리는 블록은 원래 상자가 그 기둥까지 덮으므로 안 살림
            for (int ci = 0; ci < comps.Count; ci++)
                if (!InBlock(comps[ci].Box) && InsideShare(comps[ci].Box) > 0 && InsidePart(ci + 1) is { } part && part.Area >= noise
                    && inBlock.Any(m => SameWhiteRegion(PageGray(), textMask, At(part.Box), At(m.Box))))
                    majors.Add(part);

            // 흰 풍선 속의 작은 덩어리(떨어진 기둥 끝·짧은 기둥)는 먹선 없이 닿는 가장 가까운 묶음에 붙임: 버리면 읽지도 번역하지도 지우지도 않아 일본어가 남음
            // 톤·그림 위의 조각과 감지 상자 밖으로 대부분 삐져나간 묶음(효과음)은 안 씀: 효과음 상자가 넓어지면 대사와 합쳐져 효과음이 지워짐
            // 붙일 곳은 처음 묶음 상자로만 고름 (넓어진 상자로 고르면 조각을 타고 번짐)
            var boxes = majors.Select(g => g.Box).ToArray();
            var canTake = boxes.Select(b => InsideShare(b) >= 0.6).ToArray();
            var grown = (Rect[])boxes.Clone();
            var white = smalls.Select(sm => WhiteAround(gray, tdil, sm)).ToArray();
            var owner = Enumerable.Repeat(-1, smalls.Count).ToArray();   // 조각이 붙은 묶음 (-1 = 안 붙음)
            for (int k = 0; k < smalls.Count; k++)
            {
                var small = smalls[k];
                int side = Math.Min(small.Width, small.Height);
                double reach = 1.5 * side;   // 글자 크기(짧은 변)쯤 안에 있을 때만 — 멀리 붙이면 상자가 옆 효과음까지 번짐
                int best = -1; double bestGap = double.MaxValue;
                for (int i = 0; i < boxes.Length; i++)
                {
                    if (!canTake[i]) continue;   // 상자 밖으로 삐져나간 묶음
                    double gap = GapBetween(boxes[i], small);
                    // 톤·그림 위 조각은 세로쓰기 묶음 바로 옆에 나란히 놓여 머리를 맞춘 기둥만 (톤·검은 바탕에 걸친 대사의 첫 줄)
                    // 톤 위 효과음 조각·가로 글줄 옆 항목은 안 붙임
                    bool column = boxes[i].Height > boxes[i].Width;   // 세로쓰기 묶음 (짧은 첫 줄 조각은 거의 네모라 조각 모양은 안 봄)
                    bool near = white[k] ? gap <= reach : column && gap <= 0.5 * side && Math.Abs(small.Y - boxes[i].Y) <= 0.5 * side
                        && Math.Min(small.Bottom, boxes[i].Bottom) - Math.Max(small.Y, boxes[i].Y) >= 0.5 * small.Height;
                    if (near && gap < bestGap && NoInkBetween(gray, boxes[i], small)) { best = i; bestGap = gap; }
                }
                if (best >= 0) { grown[best] = grown[best].Union(small); owner[k] = best; }   // 먹선 너머뿐이면 전처럼 버림
            }
            // 붙은 글자와 이어진 줄(기둥 너머 기둥·기둥 끝 느낌표)도 같은 묶음에
            AttachRuns(gray, smalls, white, owner, grown, canTake);

            var result = new List<DetectedBlock>();
            foreach (var box in grown)
            {
                int x1 = Math.Max(0, roi.X + box.X - 2);
                int y1 = Math.Max(0, roi.Y + box.Y - 2);
                int x2 = Math.Min(img.Width, roi.X + box.Right + 2);
                int y2 = Math.Min(img.Height, roi.Y + box.Bottom + 2);
                if (x2 - x1 < 4 || y2 - y1 < 4) continue;
                result.Add(new DetectedBlock(x1, y1, x2, y2, block.Confidence, block.LangJa));
            }
            return result.Count >= 2 ? result : one;
        }
        catch
        {
            return one; // 분할은 보너스: 실패하면 원래 블록 그대로
        }
        finally { pageGray?.Dispose(); }
    }

    /// <summary>같은 풍선 안에서 따로 잡힌 이웃 블록을 하나로 합침 (Split의 반대 방향 보정)</summary>
    /// <remarks>세로쓰기 풍선의 글 기둥이 기둥마다 블록으로 갈라지면 번역문이 좁은 띠에 억지로 들어가 옆 기둥과 겹치고 문장도 끊김.
    /// 같은 풍선 기준: 두 블록이 나란히 (세로 겹침 ≥ 작은 쪽 높이의 35%) 또는 위아래로 (가로 겹침 ≥ 작은 쪽 폭의 절반) 글자 크기 이내 틈으로 붙어 있고, 사이에 먹선(풍선 테두리)이 없음.
    /// 글자 크기 = 블록의 짧은 변 (세로쓰기면 기둥 폭, 가로쓰기면 줄 높이). 다른 풍선끼리는 테두리가 사이를 지나가거나 틈이 글자 크기보다 훨씬 넓음.
    /// 작은 쪽 짧은 변보다 멀리 떨어진 짝은 먹으로 잰 글자 크기(<see cref="GlyphSize"/>)가 <see cref="SiblingGlyphRatioMax"/>배 넘게 다르면 안 합침</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="blocks">블록들</param>
    /// <returns>합친 블록들 (위→아래, 오른→왼 차례. 합칠 게 없거나 실패하면 그대로)</returns>
    public static List<DetectedBlock> MergeSiblings(Mat img, Mat textMask, IReadOnlyList<DetectedBlock> blocks)
    {
        if (blocks.Count < 2) return blocks.ToList();
        try
        {
            using var gray = new Mat();
            Cv2.CvtColor(img, gray, ColorConversionCodes.BGR2GRAY);

            // 짝마다 판정(같은 흰 영역인가·목이 가르는가)은 서로 무관하게 그림만 읽으므로 나란히 재고, 합치기는 차례대로 함
            // 목 판정은 흰 영역이 창에 다 들어올 때까지 창을 넓혀 가며 쪽 전체를 여러 번 훑기도 해서 느림
            var pairs = new List<(int A, int B)>();
            for (int a = 0; a < blocks.Count; a++)
                for (int b = a + 1; b < blocks.Count; b++)
                    if (Adjacent(blocks[a], blocks[b])) pairs.Add((a, b));
            // 작은 쪽 글자 크기보다 멀리 떨어진 짝은 글자 크기가 비슷해야 같은 풍선 (여러 기둥인 큰 손글씨 블록의 짧은 변으로 틈을 재면 멀리 떨어진 작은 대사도 이웃이 되고 테두리 틈으로 같은 흰 바탕이 됨)
            // 바짝 붙은 짝은 안 봄 (작은 "っ"·점은 글자 크기가 절반쯤)
            var far = pairs.Select(p => !Close(blocks[p.A], blocks[p.B])).ToArray();
            var size = new double[blocks.Count];
            foreach (var i in pairs.Where((p, k) => far[k]).SelectMany(p => new[] { p.A, p.B }).Distinct()) size[i] = GlyphSize(gray, textMask, blocks[i]);
            var same = pairs.AsParallel().AsOrdered()
                .Select((p, k) => (!far[k] || SimilarGlyphs(size[p.A], size[p.B])) && SameWhiteRegion(gray, textMask, blocks[p.A], blocks[p.B]) && !NeckBetween(gray, blocks[p.A], blocks[p.B]))
                .ToArray();

            var parent = Enumerable.Range(0, blocks.Count).ToArray();
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            for (int k = 0; k < pairs.Count; k++)
                if (same[k]) parent[Find(pairs[k].A)] = Find(pairs[k].B);

            var merged = blocks
                .Select((blk, i) => (Blk: blk, Root: Find(i)))
                .GroupBy(t => t.Root)
                .Select(grp => grp.Select(t => t.Blk).Aggregate((x, y) => new DetectedBlock(
                    Math.Min(x.X1, y.X1), Math.Min(x.Y1, y.Y1), Math.Max(x.X2, y.X2), Math.Max(x.Y2, y.Y2),
                    Math.Max(x.Confidence, y.Confidence), x.LangJa || y.LangJa)))
                .ToList();
            if (merged.Count == blocks.Count) return blocks.ToList();
            merged.Sort((a, b2) => a.Y1 != b2.Y1 ? a.Y1.CompareTo(b2.Y1) : b2.X1.CompareTo(a.X1)); // 위→아래, 오른→왼
            return merged;
        }
        catch
        {
            return blocks.ToList(); // 합치기는 보너스: 실패하면 그대로
        }
    }

    /// <summary>MergeSiblings: 두 블록의 글자 크기(<see cref="GlyphSize"/>)가 이 배를 넘으면 한 풍선의 기둥이 아님
    /// · 글자로 재는 먹 성분의 길이/폭 상한 (장음·느낌표는 안 잼) · 긴 변 하한 (점은 안 잼) · 먹으로 보는 밝기 (미만)</summary>
    internal const double SiblingGlyphRatioMax = 2.5, GlyphAspectMax = 3.0;
    internal const int GlyphMinPx = 12, GlyphInkDark = 110;

    /// <summary>블록의 글자 크기를 잼: 글자 마스크 안 먹 성분(8연결) 중 글자 꼴인 것의 긴 변을 넓이로 가중한 가운뎃값</summary>
    /// <param name="gray">쪽 그레이</param>
    /// <param name="textMask">감지기 글자 마스크 (쪽 크기)</param>
    /// <param name="b">블록</param>
    /// <returns>글자 크기 (px), 잴 글자가 없으면 0</returns>
    private static double GlyphSize(Mat gray, Mat textMask, DetectedBlock b)
    {
        var r = new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1) & new Rect(0, 0, gray.Cols, gray.Rows);
        if (r.Width < 2 || r.Height < 2) return 0;
        using var g = new Mat(gray, r);
        using var m = new Mat(textMask, r);
        using var ink = new Mat();
        Cv2.Threshold(g, ink, GlyphInkDark - 1, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(ink, m, ink);
        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, cent, PixelConnectivity.Connectivity8);
        var sizes = new List<(double Value, double Weight)>();
        for (int i = 1; i < n; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width), h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            int len = Math.Max(w, h);
            // 잡티·점·장음·느낌표는 글자 크기로 안 셈
            if (area < 12 || len < GlyphMinPx || len > GlyphAspectMax * Math.Max(1, Math.Min(w, h))) continue;
            sizes.Add((len, area));
        }
        return sizes.Count == 0 ? 0 : BubbleSolver.WeightedMedian(sizes);
    }

    /// <summary>두 블록의 글자 크기가 비슷한지 (못 잰 쪽이 있으면 비슷하다고 봄)</summary>
    /// <returns>큰 쪽이 작은 쪽의 <see cref="SiblingGlyphRatioMax"/>배 이하면 true</returns>
    private static bool SimilarGlyphs(double a, double b) => a <= 0 || b <= 0 || Math.Max(a, b) <= SiblingGlyphRatioMax * Math.Min(a, b);

    /// <summary>대사 블록에 붙은 손글씨 효과음 획을 떼어 냄 (뒤쪽 블록에 <see cref="DetectedBlock.HandLettered"/> 표시)</summary>
    /// <remarks>풍선 안의 글과 풍선 밖의 훨씬 굵고 큰 획이 마스크에서 이어져 한 블록이 되면 대사를 지울 때 효과음 획까지 LaMa로 지워짐. OCR은 글로는 효과음인지 알 수 없어서 그림으로 가름.
    /// 조건: 글을 가장 많이 품은 밝은 닫힌 영역(풍선)이 창 가장자리에 안 닿고, 풍선 밖에 풍선 안 글보다 훨씬 굵고 큰 덩어리가 있음 (문턱은 <see cref="GiantCoverMin"/> 등 Giant* 상수).
    /// 풍선 밖으로 벗어난 같은 크기의 대사는 안 갈라냄 (갈라내면 번역되지 않고 남음). 풍선이 없는 블록(그림 위의 글)은 가를 근거가 없어 그대로 둠</remarks>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="blocks">블록들</param>
    /// <returns>가른 블록들 (가른 블록은 대사 + 효과음 둘)</returns>
    public static List<DetectedBlock> SplitOffGiants(Mat img, Mat textMask, IReadOnlyList<DetectedBlock> blocks)
    {
        var result = new List<DetectedBlock>(blocks.Count + 1);
        Mat? gray = null;
        try
        {
            foreach (var b in blocks)
            {
                (DetectedBlock Text, DetectedBlock Giant)? parts = null;
                try
                {
                    if (gray == null) { gray = new Mat(); Cv2.CvtColor(img, gray, ColorConversionCodes.BGR2GRAY); }
                    parts = GiantOutsideBubble(gray, textMask, b);
                }
                catch { }   // 가르기는 보너스: 실패하면 원래 블록 그대로
                if (parts is { } p) { result.Add(p.Text); result.Add(p.Giant); }
                else result.Add(b);
            }
        }
        finally { gray?.Dispose(); }
        return result;
    }

    /// <summary>SplitOffGiants: 풍선이 품어야 할 블록 마스크 비율 범위 · 풍선 밖 덩어리 넓이·굵기 하한 (쪽 대비) · 풍선 안 글 굵기 대비 배율</summary>
    internal const double GiantCoverMin = 0.10, GiantCoverMax = 0.90, GiantAreaFrac = 0.001, GiantThickFrac = 0.025, GiantThickRatio = 2.0;
    /// <summary>SplitOffGiants: 밝은 성분을 이 비율 넘게 덮으면 풍선이 아니라 글자 · 가른 뒤 어느 블록에도 안 드는 풍선 밖 마스크가 이 픽셀 수·블록 비율 중 큰 쪽을 넘으면 안 가름</summary>
    internal const double GlyphLikeCover = 0.8, OrphanMaxShare = 0.05;
    internal const int OrphanMaxPx = 300;

    /// <summary>블록 하나에서 풍선 안의 글과 풍선 밖의 거대한 획을 가름</summary>
    /// <param name="gray">쪽 그림 (그레이)</param>
    /// <param name="textMask">감지기의 글자 마스크 (쪽 크기)</param>
    /// <param name="block">나눌 블록</param>
    /// <returns>(대사 블록, 효과음 블록), 가를 근거가 없으면 null</returns>
    private static (DetectedBlock Text, DetectedBlock Giant)? GiantOutsideBubble(Mat gray, Mat textMask, DetectedBlock block)
    {
        var page = new Rect(0, 0, gray.Width, gray.Height);
        var rect = new Rect(block.X1, block.Y1, block.X2 - block.X1, block.Y2 - block.Y1) & page;
        if (rect.Width < 8 || rect.Height < 8) return null;
        // 풍선 전체가 들어오게 넉넉한 창 (긴 변의 절반, 작은 블록은 150px)
        int pad = Math.Max(150, Math.Max(rect.Width, rect.Height) / 2);
        var win = new Rect(rect.X - pad, rect.Y - pad, rect.Width + 2 * pad, rect.Height + 2 * pad) & page;

        using var blockMask = new Mat(win.Height, win.Width, MatType.CV_8UC1, Scalar.Black);
        using (var src = new Mat(textMask, rect))
        using (var dst = new Mat(blockMask, new Rect(rect.X - win.X, rect.Y - win.Y, rect.Width, rect.Height)))
            src.CopyTo(dst);
        int total = Cv2.CountNonZero(blockMask);
        if (total < 300) return null;   // 글자 픽셀이 너무 적음

        // 밝은 영역: 톤의 가는 줄·점(1~2px)은 3×3 닫기로 지우고 봄 (줄무늬 풍선도 한 덩어리가 됨)
        using var g = new Mat(gray, win);
        using var closed = new Mat();
        using (var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3))) Cv2.MorphologyEx(g, closed, MorphTypes.Close, k3);
        using var bright = new Mat();
        Cv2.Threshold(closed, bright, 199, 255, ThresholdTypes.Binary);
        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(bright, labels, stats, cent, PixelConnectivity.Connectivity4);
        if (n <= 1) return null;

        // 풍선 후보 = 블록 마스크와 가장 많이 겹치는 밝은 성분 (속 빈 효과음 글자의 흰 속도 해당하므로 위에서 셋까지 봄)
        // "안은 가는 글, 밖은 굵은 획"이 성립하는 후보가 풍선 (효과음의 속을 풍선으로 잡으면 밖이 가는 글이라 안 성립함)
        var candidates = new List<(int Label, int Count)>();
        for (int i = 1; i < n; i++)
        {
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Area) < 400) continue;   // 작은 밝은 성분은 풍선이 아님
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            using var lab = new Mat(labels, box); using var comp = new Mat(); using var hit = new Mat();
            Cv2.InRange(lab, new Scalar(i), new Scalar(i), comp);
            using (var bm = new Mat(blockMask, box)) Cv2.BitwiseAnd(comp, bm, hit);
            int count = Cv2.CountNonZero(hit);
            // 마스크에 거의 다 덮인 밝은 성분은 글자 (먹 바탕의 흰 글, 속 빈 글자의 흰 속). 풍선의 흰 안쪽은 글 획 밖으로 넓게 퍼져 있음
            // 풍선으로 보면 흰 글의 큰 글자가 풍선 밖 거대한 획이 되어 효과음으로 떨어져 나감
            if (count >= GlyphLikeCover * stats.At<int>(i, (int)ConnectedComponentsTypes.Area)) continue;
            if (count > 0) candidates.Add((i, count));
        }
        foreach (var (label, _) in candidates.OrderByDescending(c => c.Count).Take(3))
            if (GiantOutside(labels, stats, label, blockMask, total, win, page, block) is { } parts)
                return parts;
        return null;
    }

    /// <summary>후보 밝은 성분 하나를 풍선으로 보고, 풍선 안의 글과 풍선 밖의 굵고 큰 획으로 갈리는지 봄</summary>
    /// <param name="bestLabel">풍선으로 볼 밝은 성분의 라벨</param>
    /// <param name="blockMask">블록의 글자 마스크 (창 크기)</param>
    /// <param name="total">블록 마스크의 글자 픽셀 수</param>
    /// <param name="win">창 (쪽 좌표)</param>
    /// <param name="page">쪽 전체 영역</param>
    /// <returns>(대사 블록, 효과음 블록), 안 갈리면 null</returns>
    private static (DetectedBlock Text, DetectedBlock Giant)? GiantOutside(Mat labels, Mat stats, int bestLabel, Mat blockMask, int total, Rect win, Rect page, DetectedBlock block)
    {
        var bb = new Rect(stats.At<int>(bestLabel, (int)ConnectedComponentsTypes.Left), stats.At<int>(bestLabel, (int)ConnectedComponentsTypes.Top),
            stats.At<int>(bestLabel, (int)ConnectedComponentsTypes.Width), stats.At<int>(bestLabel, (int)ConnectedComponentsTypes.Height));
        // 창 가장자리에 닿은 영역은 다 못 본 것 (쪽 가장자리는 예외), 닫힌 풍선인지 모름
        bool cut = (bb.X <= 0 && win.X > 0) || (bb.Y <= 0 && win.Y > 0) || (bb.Right >= win.Width && win.Right < page.Width) || (bb.Bottom >= win.Height && win.Bottom < page.Height);
        if (cut) return null;

        // 풍선 = 그 성분 + 둘러싸인 구멍(글자 획). 바깥에서 흘려 넣어 안 닿는 곳이 안
        using var bubble = new Mat();
        Cv2.InRange(labels, new Scalar(bestLabel), new Scalar(bestLabel), bubble);
        using (var padded = new Mat())
        {
            Cv2.CopyMakeBorder(bubble, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.Black);
            Cv2.FloodFill(padded, new Point(0, 0), new Scalar(128));
            using var inner = new Mat(padded, new Rect(1, 1, bubble.Width, bubble.Height));
            using var holes = new Mat();
            Cv2.InRange(inner, new Scalar(0), new Scalar(0), holes);
            Cv2.BitwiseOr(bubble, holes, bubble);
        }
        using (var k4 = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(9, 9))) Cv2.Dilate(bubble, bubble, k4);   // 테두리 선 위의 획 가장자리까지

        using var inside = new Mat(); using var outside = new Mat(); using var notBubble = new Mat();
        Cv2.BitwiseAnd(blockMask, bubble, inside);
        Cv2.BitwiseNot(bubble, notBubble);
        Cv2.BitwiseAnd(blockMask, notBubble, outside);
        double cover = Cv2.CountNonZero(inside) / (double)total;
        if (cover < GiantCoverMin || cover > GiantCoverMax) return null;   // 풍선 안팎에 다 글이 있어야 함

        var insideComps = Thicknesses(inside, minArea: 60);
        if (insideComps.Count == 0) return null;
        var sorted = insideComps.Select(c => c.Thick).OrderBy(t => t).ToList();
        double medianThick = sorted[sorted.Count / 2];
        double minArea = GiantAreaFrac * page.Width * page.Height;
        double minThick = Math.Max(GiantThickFrac * page.Width, GiantThickRatio * medianThick);
        var giants = Thicknesses(outside, minArea: 60).Where(c => c.Area >= minArea && c.Thick >= minThick).ToList();
        if (giants.Count == 0) return null;   // 풍선 밖에 거대한 획이 없음

        var giantBox = giants.Select(c => c.Box).Aggregate((a, b) => a.Union(b));
        var textBox = insideComps.Select(c => c.Box).Aggregate((a, b) => a.Union(b));
        // 거대한 획 말고도 풍선 밖에 글이 남으면 (밖으로 이어진 보통 크기의 대사) 안 가름: 그 글이 어느 블록에도 못 들어 안 읽히고 안 지워짐
        // 효과음에 딸린 작은 조각(탁점)은 효과음 상자 안이라 안 셈
        using (var orphans = outside.Clone())
        {
            var near = new Rect(giantBox.X - 8, giantBox.Y - 8, giantBox.Width + 16, giantBox.Height + 16) & new Rect(0, 0, orphans.Cols, orphans.Rows);
            orphans.Rectangle(near, Scalar.Black, -1);
            if (Cv2.CountNonZero(orphans) > Math.Max(OrphanMaxPx, OrphanMaxShare * total)) return null;
        }
        DetectedBlock At(Rect r, bool hand) => new(
            Math.Max(0, win.X + r.X - 2), Math.Max(0, win.Y + r.Y - 2), Math.Min(page.Width, win.X + r.Right + 2), Math.Min(page.Height, win.Y + r.Bottom + 2),
            block.Confidence, block.LangJa, hand);
        return (At(textBox, false), At(giantBox, true));
    }

    /// <summary>마스크의 덩어리(8연결)마다 상자·넓이·굵기를 잼</summary>
    /// <param name="minArea">이 넓이 미만 덩어리는 뺌</param>
    /// <returns>덩어리마다 (상자, 넓이, 굵기 = 거리 변환 최댓값의 두 배 = 가장 굵은 곳의 폭)</returns>
    private static List<(Rect Box, int Area, double Thick)> Thicknesses(Mat mask, int minArea)
    {
        var list = new List<(Rect Box, int Area, double Thick)>();
        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, cent, PixelConnectivity.Connectivity8);
        if (n <= 1) return list;
        using var dist = new Mat();
        Cv2.DistanceTransform(mask, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        for (int i = 1; i < n; i++)
        {
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (area < minArea) continue;
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            using var lab = new Mat(labels, box); using var comp = new Mat(); using var d = new Mat(dist, box);
            Cv2.InRange(lab, new Scalar(i), new Scalar(i), comp);
            Cv2.MinMaxLoc(d, out _, out double max, out _, out _, comp);
            list.Add((box, area, max * 2));
        }
        return list;
    }

    /// <summary>두 블록이 나란히 또는 위아래로 붙어 있는지 (틈이 글자 크기 이내)</summary>
    /// <returns>붙어 있으면 true</returns>
    private static bool Adjacent(DetectedBlock a, DetectedBlock b)
    {
        int wa = a.X2 - a.X1, ha = a.Y2 - a.Y1, wb = b.X2 - b.X1, hb = b.Y2 - b.Y1;
        double charSize = Math.Max(Math.Min(wa, ha), Math.Min(wb, hb)); // 글자 한 자 크기 ≈ 짧은 변
        double maxGap = Math.Max(12, charSize * 0.9);

        int oy = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        int gapX = Math.Max(a.X1, b.X1) - Math.Min(a.X2, b.X2);
        if (oy >= 0.35 * Math.Min(ha, hb) && gapX <= maxGap) return true;   // 나란한 기둥

        int ox = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        int gapY = Math.Max(a.Y1, b.Y1) - Math.Min(a.Y2, b.Y2);
        return ox >= 0.5 * Math.Min(wa, wb) && gapY <= maxGap;               // 위아래로 이어진 줄
    }

    /// <summary>두 블록이 작은 쪽 글자 크기(짧은 변) 안의 틈으로 붙어 있는지</summary>
    /// <remarks><see cref="Adjacent"/>는 큰 쪽 짧은 변으로 재서 여러 기둥 블록 옆이면 틈을 넉넉히 봄</remarks>
    /// <returns>틈이 작은 쪽 짧은 변의 0.9배(적어도 12px) 안이거나 겹치면 true</returns>
    private static bool Close(DetectedBlock a, DetectedBlock b)
    {
        int wa = a.X2 - a.X1, ha = a.Y2 - a.Y1, wb = b.X2 - b.X1, hb = b.Y2 - b.Y1;
        double maxGap = Math.Max(12, 0.9 * Math.Min(Math.Min(wa, ha), Math.Min(wb, hb)));
        int gapX = Math.Max(a.X1, b.X1) - Math.Min(a.X2, b.X2), gapY = Math.Max(a.Y1, b.Y1) - Math.Min(a.Y2, b.Y2);
        return Math.Max(gapX, gapY) <= maxGap;
    }

    /// <summary>두 블록이 같은 흰 영역(풍선 내부) 안에 있는지</summary>
    /// <remarks>밝은 픽셀(≥200)을 길로 보고 두 블록 주변을 4-연결 성분으로 나눠 같은 성분이면 같은 풍선 (테두리·이음선은 연속된 먹선이라 성분을 가름).
    /// 망점 톤은 점 사이가 밝아 이어짐 (프레임 없는 글이 톤 위에 나란히 있으면 합쳐지지만 틈이 글자 크기 이하라 한 대사일 가능성이 높음).
    /// 틈 사이만 훑으면 이음선이 블록 bbox 안쪽(글자 옆 여백)에 걸릴 때 놓쳐서 블록 주변 전체를 봄</remarks>
    /// <returns>같은 풍선이면 true</returns>
    private static bool SameWhiteRegion(Mat gray, Mat textMask, DetectedBlock a, DetectedBlock b)
    {
        const int Margin = 24;
        int x1 = Math.Max(0, Math.Min(a.X1, b.X1) - Margin), y1 = Math.Max(0, Math.Min(a.Y1, b.Y1) - Margin);
        int x2 = Math.Min(gray.Cols, Math.Max(a.X2, b.X2) + Margin), y2 = Math.Min(gray.Rows, Math.Max(a.Y2, b.Y2) + Margin);
        var roi = new Rect(x1, y1, x2 - x1, y2 - y1);
        if (roi.Width < 2 || roi.Height < 2) return false;

        // 밝은 픽셀만 통로: 글자 마스크(7px 불림)를 통로에 넣으면 글자 옆에 바짝 붙은 이음선까지 덮어 두 풍선이 이어짐
        // 글자 획은 벽이어도 자간의 흰 틈으로 풍선 안은 이어짐
        using var g = new Mat(gray, roi);
        using var passable = new Mat();
        Cv2.Threshold(g, passable, 199, 255, ThresholdTypes.Binary);
        using var labels = new Mat();
        int n = Cv2.ConnectedComponents(passable, labels, PixelConnectivity.Connectivity4);
        if (n < 2) return false;

        // 블록 안에서 가장 넓은 흰 성분 = 그 블록이 놓인 풍선 내부 (획 안 구멍 같은 작은 성분에 속지 않게)
        int DominantLabel(DetectedBlock blk)
        {
            var r = new Rect(blk.X1 - roi.X, blk.Y1 - roi.Y, blk.X2 - blk.X1, blk.Y2 - blk.Y1)
                .Intersect(new Rect(0, 0, labels.Cols, labels.Rows));
            if (r.Width <= 0 || r.Height <= 0) return 0;
            var count = new Dictionary<int, int>();
            for (int y = r.Y; y < r.Bottom; y++)
                for (int x = r.X; x < r.Right; x++)
                {
                    int lb = labels.At<int>(y, x);
                    if (lb == 0) continue;
                    count[lb] = count.TryGetValue(lb, out var c) ? c + 1 : 1;
                }
            return count.Count == 0 ? 0 : count.MaxBy(kv => kv.Value).Key;
        }

        int la = DominantLabel(a), lb2 = DominantLabel(b);
        return la != 0 && la == lb2;
    }

    /// <summary>두 블록이 겹친 풍선(안이 통째로 이어진 풍선 둘)의 서로 다른 풍선에 있는지 (같은 흰 영역이어도 합치지 않음)</summary>
    /// <remarks>겹친 풍선의 윤곽은 만나는 곳에서 양쪽이 마주 보고 패여 잘록한 목이 됨 (한 풍선의 윤곽은 볼록해서 그런 짝이 없음).
    /// 흰 영역 윤곽의 패임(convexity defect) 둘의 가장 깊은 점을 이은 선(목)이 두 블록 중심 사이를 가르고 흰 영역 안을 지나며, 패임이 깊고 넓고 (구름·외침 풍선의 촘촘한 패임과 꼬리 옆 패임은 좁아서 걸러짐) 목이 양쪽 풍선 폭의 90% 이하일 때만 겹친 풍선.
    /// 흰 영역이 살피는 범위 밖으로 나가면 (테두리 없는 글·열린 풍선) 따지지 않고 합침. 거리 변환의 잘록함만 보면 한 풍선 안의 글 기둥까지 갈라서 마주 보는 패임을 요구함</remarks>
    /// <returns>겹친 풍선의 서로 다른 풍선이면 true</returns>
    private static bool NeckBetween(Mat gray, DetectedBlock a, DetectedBlock b) => NeckLobes(gray, a, b) != null;

    /// <summary>NeckBetween의 목 (두 끝점, gray 좌표)</summary>
    /// <remarks>식자(TextRenderer.PlanLayout)가 풍선을 잴 때 이 선을 벽으로 삼음</remarks>
    /// <returns>목의 두 끝점, 겹친 풍선이 아니면 null</returns>
    internal static (Point P, Point Q)? NeckLine(Mat gray, DetectedBlock a, DetectedBlock b) =>
        NeckLobes(gray, a, b) is { } n ? (n.P, n.Q) : null;

    /// <summary>목과 목으로 가른 두 풍선의 안쪽 사각형을 구함 (gray 좌표)</summary>
    /// <remarks>LobeA = a가 놓인 풍선, LobeB = b가 놓인 풍선. 사각형은 조각의 무게중심을 지나는 가로·세로 구간과 그 반쯤 위아래·좌우 구간 중 가장 좁은 것 (TextRenderer.MeasureBubble과 같은 방식).
    /// 무게중심이 조각 밖이면 (심하게 굽은 풍선) 빈 사각형이라 식자가 블록에서 잼</remarks>
    /// <returns>목과 두 안쪽 사각형, 겹친 풍선이 아니면 null</returns>
    internal static (Point P, Point Q, Rect LobeA, Rect LobeB)? NeckLobes(Mat gray, DetectedBlock a, DetectedBlock b)
    {
        try
        {
            // 풍선 전체가 들어오게 넉넉히 (블록은 풍선보다 작음), 흰 영역이 가장자리에 닿으면 두 배씩 넓혀 다시 봄 (사슬 풍선은 훨씬 큼)
            int margin = Math.Max(24, 2 * Math.Max(Math.Max(a.X2 - a.X1, a.Y2 - a.Y1), Math.Max(b.X2 - b.X1, b.Y2 - b.Y1)));
            for (; ; margin *= 2)
            {
                int x1 = Math.Max(0, Math.Min(a.X1, b.X1) - margin), y1 = Math.Max(0, Math.Min(a.Y1, b.Y1) - margin);
                int x2 = Math.Min(gray.Cols, Math.Max(a.X2, b.X2) + margin), y2 = Math.Min(gray.Rows, Math.Max(a.Y2, b.Y2) + margin);
                var roi = new Rect(x1, y1, x2 - x1, y2 - y1);
                // null = 흰 영역이 창 가장자리에 닿아 다 못 본 것 → 창을 넓혀 다시
                if (NeckIn(gray, roi, a, b, out var neck) is { } found) return found ? neck : null;
                if (roi.Width >= gray.Cols && roi.Height >= gray.Rows) return null;
            }
        }
        catch
        {
            return null;   // 판정은 보너스: 실패하면 합치는 쪽으로
        }
    }

    /// <summary>roi 안에서 겹친 풍선의 목을 한 번 찾음</summary>
    /// <param name="roi">살필 범위 (gray 좌표)</param>
    /// <param name="neck">찾은 목과 두 풍선의 안쪽 사각형</param>
    /// <returns>겹친 풍선이면 true, 아니면 false, roi 가장자리에 닿아 다 못 봤으면 null</returns>
    private static bool? NeckIn(Mat gray, Rect roi, DetectedBlock a, DetectedBlock b, out (Point P, Point Q, Rect LobeA, Rect LobeB) neck)
    {
        neck = default;
        {
            if (roi.Width < 8 || roi.Height < 8) return false;

            using var g = new Mat(gray, roi);
            using var passable = new Mat();
            Cv2.Threshold(g, passable, 199, 255, ThresholdTypes.Binary);
            using var labels = new Mat();
            using var stats = new Mat();
            using var cents = new Mat();
            int n = Cv2.ConnectedComponentsWithStats(passable, labels, stats, cents, PixelConnectivity.Connectivity4);
            if (n < 2) return false;

            int Dominant(DetectedBlock blk)
            {
                var r = new Rect(blk.X1 - roi.X, blk.Y1 - roi.Y, blk.X2 - blk.X1, blk.Y2 - blk.Y1)
                    .Intersect(new Rect(0, 0, labels.Cols, labels.Rows));
                var count = new Dictionary<int, int>();
                for (int y = r.Y; y < r.Bottom; y++)
                    for (int x = r.X; x < r.Right; x++)
                    {
                        int lb = labels.At<int>(y, x);
                        if (lb != 0) count[lb] = count.TryGetValue(lb, out var c) ? c + 1 : 1;
                    }
                return count.Count == 0 ? 0 : count.MaxBy(kv => kv.Value).Key;
            }
            int la = Dominant(a);
            if (la == 0 || la != Dominant(b)) return false;   // 두 블록이 같은 흰 영역이 아님

            // 흰 영역이 살피는 범위 가장자리에 닿으면 다 못 본 것 (null). 그 가장자리가 쪽 끝이면 거기가 영역의 끝: 쪽 끝에 잘린 풍선도 풍선임
            // 다만 쪽 끝에 닿은 넓은 흰 영역은 풍선이 아니라 쪽 바탕(칸 밖 여백)이라 따지지 않음 (PageEdgeBubbleMax)
            int left = stats.At<int>(la, (int)ConnectedComponentsTypes.Left), top = stats.At<int>(la, (int)ConnectedComponentsTypes.Top);
            int w = stats.At<int>(la, (int)ConnectedComponentsTypes.Width), h = stats.At<int>(la, (int)ConnectedComponentsTypes.Height);
            if ((left <= 0 && roi.X > 0) || (top <= 0 && roi.Y > 0)
                || (left + w >= roi.Width && roi.Right < gray.Cols) || (top + h >= roi.Height && roi.Bottom < gray.Rows)) return null;
            if ((left <= 0 || top <= 0 || left + w >= roi.Width || top + h >= roi.Height)
                && stats.At<int>(la, (int)ConnectedComponentsTypes.Area) > PageEdgeBubbleMax * gray.Cols * gray.Rows) return false;

            using var region = new Mat();
            Cv2.InRange(labels, new Scalar(la), new Scalar(la), region);
            Cv2.FindContours(region, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxNone);
            if (contours.Length == 0) return false;
            var contour = contours.MaxBy(c => c.Length)!;
            if (contour.Length < 8) return false;
            using var filled = new Mat(region.Size(), MatType.CV_8UC1, Scalar.Black);   // 글자 획이 낸 구멍까지 메운 풍선 안
            Cv2.DrawContours(filled, new[] { contour }, 0, Scalar.White, -1);

            var hull = Cv2.ConvexHullIndices(contour);
            if (hull.Length < 3) return false;
            // 패임 하나에 뾰족한 곳(목의 끝)이 여럿일 수 있음: 풍선 셋이 사슬이면 껍질 변 하나가 목 둘을 한 패임으로 덮고 가장 깊은 점은 그중 하나뿐
            // 패임 자리(껍질 변과 윤곽 사이)의 볼록 껍질 꼭짓점이 그 뾰족한 곳들
            var defects = new List<(Point Start, Point End, Point Far, double Depth)>();   // Start·End = 패임이 걸친 껍질 변의 두 끝
            foreach (var d in Cv2.ConvexityDefects(contour, hull))
            {
                double depth = d.Item3 / 256.0;
                if (depth < 4) continue;
                Point s = contour[d.Item0], e = contour[d.Item1];
                int count = ((d.Item1 - d.Item0 + contour.Length) % contour.Length) + 1;
                var arc = Enumerable.Range(0, count).Select(k => contour[(d.Item0 + k) % contour.Length]).ToArray();
                double edge = s.DistanceTo(e);
                double DepthOf(Point p) => edge < 1 ? 0 : Math.Abs(Cross(e.X - s.X, e.Y - s.Y, p.X - s.X, p.Y - s.Y)) / edge;
                var tips = Cv2.ConvexHullIndices(arc).Where(k => k > 1 && k < count - 2 && DepthOf(arc[k]) >= Math.Max(4, 0.5 * depth))
                    .OrderBy(k => k).ToList();
                // 둥근 끝은 꼭짓점 여럿으로 잡히니 붙은 것끼리 묶어 가장 깊은 하나만
                int near = Math.Max(3, count / 30);
                for (int k = 0; k < tips.Count;)
                {
                    int m = k;
                    while (m + 1 < tips.Count && tips[m + 1] - tips[m] <= near) m++;
                    var best = tips.Skip(k).Take(m - k + 1).MaxBy(t => DepthOf(arc[t]));
                    defects.Add((s, e, arc[best], DepthOf(arc[best])));
                    k = m + 1;
                }
            }
            if (defects.Count < 2) return false;   // 마주 보는 패임이 있을 수 없음

            bool Inside(double x, double y)
            {
                int xi = (int)Math.Round(x), yi = (int)Math.Round(y);
                return xi >= 0 && yi >= 0 && xi < filled.Cols && yi < filled.Rows && filled.At<byte>(yi, xi) != 0;
            }
            // 중심을 지나 (ux, uy) 방향으로 풍선 안이 이어지는 길이
            double Chord(double cx, double cy, double ux, double uy)
            {
                if (!Inside(cx, cy)) return 0;
                int len = 0;
                foreach (int s in new[] { 1, -1 })
                    for (int k = 1; Inside(cx + s * ux * k, cy + s * uy * k); k++) len++;
                return len;
            }
            // 패임이 파고든 방향(껍질 변에서 그 점으로) 쪽에 q가 있는지: 마주 보는 짝만 목이고 같은 쪽에 나란한 둘은 아님
            bool Faces((Point Start, Point End, Point Far, double Depth) d, Point q)
            {
                double ex = d.End.X - d.Start.X, ey = d.End.Y - d.Start.Y, e2 = ex * ex + ey * ey;
                if (e2 < 1) return false;
                double t = ((d.Far.X - d.Start.X) * ex + (d.Far.Y - d.Start.Y) * ey) / e2;
                double nx = d.Far.X - (d.Start.X + t * ex), ny = d.Far.Y - (d.Start.Y + t * ey);
                return nx * (q.X - d.Far.X) + ny * (q.Y - d.Far.Y) > 0;
            }
            var necks = new List<(int I, int J, double Len)>();
            for (int i = 0; i < defects.Count; i++)
                for (int j = i + 1; j < defects.Count; j++)
                {
                    var (p, q) = (defects[i].Far, defects[j].Far);
                    double dx = q.X - p.X, dy = q.Y - p.Y, len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 8) continue;
                    if (defects[i].Depth < NeckDepth * len || defects[j].Depth < NeckDepth * len) continue;   // 패임이 목 길이에 견줘 얕음
                    if (defects[i].Start.DistanceTo(defects[i].End) < NeckSpan * len || defects[j].Start.DistanceTo(defects[j].End) < NeckSpan * len) continue;   // 패임이 걸친 껍질 변이 목 길이에 견줘 짧음
                    if (!Faces(defects[i], q) || !Faces(defects[j], p)) continue;   // 마주 보는 짝이 아님
                    int steps = (int)len, inside = 0;
                    for (int k = 1; k < steps; k++)
                        if (Inside(p.X + dx * k / steps, p.Y + dy * k / steps)) inside++;
                    if (inside < 0.9 * (steps - 1)) continue;   // 목이 풍선 안을 벗어남
                    necks.Add((i, j, len));
                }
            foreach (var (i, j, len) in necks)
            {
                // 같은 끝에서 더 짧은 후보가 있으면 엇갈린 짝 (사슬 풍선에서 양쪽 목의 위·아래 끝을 이은 대각선이 가운데 풍선의 두 기둥을 가름)
                if (necks.Any(o => o.Len < 0.9 * len && (o.I == i || o.J == i || o.I == j || o.J == j))) continue;
                var (p, q) = (defects[i].Far, defects[j].Far);
                double dx = q.X - p.X, dy = q.Y - p.Y;
                // 목이 두 블록을 가름: 풍선 안을 목에서 자르면 두 블록이 서로 다른 쪽에 있음
                // (중심선과 목의 교차로 보면 블록이 제 풍선 한쪽에 치우칠 때 중심선이 목을 비켜 지나가 겹친 풍선을 놓침)
                using var cut = filled.Clone();
                double ux = dx / len, uy = dy / len;
                Cv2.Line(cut, new Point((int)Math.Round(p.X - 3 * ux), (int)Math.Round(p.Y - 3 * uy)),
                    new Point((int)Math.Round(q.X + 3 * ux), (int)Math.Round(q.Y + 3 * uy)), Scalar.Black, 3);
                using var parts = new Mat();
                Cv2.ConnectedComponents(cut, parts, PixelConnectivity.Connectivity4);
                // 블록이 놓인 쪽(블록 자리의 풍선 안 픽셀이 가장 많은 조각)과 그 픽셀들의 무게중심, 조각 하나에 70% 넘게 있어야 그쪽으로 침
                (int Part, double X, double Y) SideOf(DetectedBlock blk)
                {
                    var r = new Rect(blk.X1 - roi.X, blk.Y1 - roi.Y, blk.X2 - blk.X1, blk.Y2 - blk.Y1).Intersect(new Rect(0, 0, parts.Cols, parts.Rows));
                    var sum = new Dictionary<int, (int N, long X, long Y)>();
                    int all = 0;
                    for (int y = r.Y; y < r.Bottom; y++)
                        for (int x = r.X; x < r.Right; x++)
                        {
                            int lb = parts.At<int>(y, x);
                            if (lb == 0) continue;
                            var s = sum.TryGetValue(lb, out var v) ? v : default;
                            sum[lb] = (s.N + 1, s.X + x, s.Y + y);
                            all++;
                        }
                    if (all == 0) return default;
                    var best = sum.MaxBy(kv => kv.Value.N);
                    return best.Value.N < 0.7 * all ? default : (best.Key, (double)best.Value.X / best.Value.N, (double)best.Value.Y / best.Value.N);
                }
                var sa = SideOf(a);
                var sb = SideOf(b);
                if (sa.Part == 0 || sb.Part == 0 || sa.Part == sb.Part) continue;   // 목이 두 블록을 못 가름
                double lobe = Math.Min(Chord(sa.X, sa.Y, ux, uy), Chord(sb.X, sb.Y, ux, uy));
                if (len <= NeckRatio * lobe)   // 목이 풍선 폭의 NeckRatio 이하일 때만
                {
                    // 조각의 안쪽 사각형: 무게중심을 지나는 구간과 중심~끝의 반쯤 되는 곳의 구간 중 가장 좁은 것
                    Rect LobeOf(int part)
                    {
                        using var m = new Mat();
                        Cv2.InRange(parts, new Scalar(part), new Scalar(part), m);
                        var mo = Cv2.Moments(m, true);
                        if (mo.M00 < 1) return default;
                        int cx = (int)Math.Round(mo.M10 / mo.M00), cy = (int)Math.Round(mo.M01 / mo.M00);
                        bool In(int x, int y) => x >= 0 && y >= 0 && x < m.Cols && y < m.Rows && m.At<byte>(y, x) != 0;
                        if (!In(cx, cy)) return default;
                        (int Lo, int Hi) RunX(int x0, int y) { int l = x0, r = x0; while (In(l - 1, y)) l--; while (In(r + 1, y)) r++; return (l, r); }
                        (int Lo, int Hi) RunY(int x, int y0) { int t = y0, d = y0; while (In(x, t - 1)) t--; while (In(x, d + 1)) d++; return (t, d); }
                        var (l0, r0) = RunX(cx, cy);
                        var (t0, d0) = RunY(cx, cy);
                        int left = l0, right = r0, top = t0, bottom = d0;
                        foreach (int y in new[] { cy - (cy - t0) / 2, cy + (d0 - cy) / 2 })
                        {
                            var (l, r) = RunX(cx, y);
                            left = Math.Max(left, l); right = Math.Min(right, r);
                        }
                        foreach (int x in new[] { cx - (cx - l0) / 2, cx + (r0 - cx) / 2 })
                        {
                            var (t, d) = RunY(x, cy);
                            top = Math.Max(top, t); bottom = Math.Min(bottom, d);
                        }
                        return right - left < 8 || bottom - top < 8 ? default : new Rect(left + roi.X, top + roi.Y, right - left + 1, bottom - top + 1);
                    }
                    neck = (new Point(p.X + roi.X, p.Y + roi.Y), new Point(q.X + roi.X, q.Y + roi.Y), LobeOf(sa.Part), LobeOf(sb.Part));
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>두 벡터의 외적</summary>
    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    /// <summary>겹친 풍선의 목: 풍선 폭 대비 목 길이 상한 · 목 길이 대비 패임 깊이 하한 · 목 길이 대비 패임이 걸친 껍질 변 하한</summary>
    private const double NeckRatio = 0.9, NeckDepth = 0.05, NeckSpan = 0.5;
    /// <summary>쪽 가장자리에 닿은 흰 영역을 풍선으로 보는 넓이의 상한 (쪽 넓이 대비), 넘으면 쪽 바탕</summary>
    private const double PageEdgeBubbleMax = 0.12;

    /// <summary>(안 씀, 보관) 두 블록 사이 틈에 먹선이 지나가는지: 마주 보는 변 사이만 훑어 bbox 안쪽 이음선을 놓침</summary>
    /// <returns>먹선이 지나가면 true</returns>
    private static bool InkBetween(Mat gray, Mat textMask, DetectedBlock a, DetectedBlock b)
    {
        int gapX = Math.Max(a.X1, b.X1) - Math.Min(a.X2, b.X2);
        int gapY = Math.Max(a.Y1, b.Y1) - Math.Min(a.Y2, b.Y2);
        var samples = new List<(Point From, Point To)>();
        if (gapX > 0 && gapX >= gapY)
        {
            // 나란히: 세로 겹침 구간을 따라 가로로 훑음
            var (l, r) = a.X2 <= b.X1 ? (a, b) : (b, a);
            int y1 = Math.Max(a.Y1, b.Y1), y2 = Math.Min(a.Y2, b.Y2);
            if (y2 <= y1) { y1 = Math.Min(a.Y1, b.Y1); y2 = Math.Max(a.Y2, b.Y2); }
            for (int k = 0; k < 9; k++)
            {
                int y = y1 + (y2 - y1) * (k + 1) / 10;
                samples.Add((new Point(l.X2, y), new Point(r.X1, y)));
            }
        }
        else if (gapY > 0)
        {
            var (t, d) = a.Y2 <= b.Y1 ? (a, b) : (b, a);
            int x1 = Math.Max(a.X1, b.X1), x2 = Math.Min(a.X2, b.X2);
            if (x2 <= x1) { x1 = Math.Min(a.X1, b.X1); x2 = Math.Max(a.X2, b.X2); }
            for (int k = 0; k < 9; k++)
            {
                int x = x1 + (x2 - x1) * (k + 1) / 10;
                samples.Add((new Point(x, t.Y2), new Point(x, d.Y1)));
            }
        }
        else
        {
            samples.Add((new Point((a.X1 + a.X2) / 2, (a.Y1 + a.Y2) / 2), new Point((b.X1 + b.X2) / 2, (b.Y1 + b.Y2) / 2)));
        }

        int inked = 0;
        foreach (var (p, q) in samples)
        {
            int steps = Math.Max(Math.Abs(q.X - p.X), Math.Abs(q.Y - p.Y));
            int darkRun = 0;
            bool hit = false;
            for (int s = 0; s <= steps && !hit; s++)
            {
                int x = p.X + (q.X - p.X) * s / Math.Max(1, steps);
                int y = p.Y + (q.Y - p.Y) * s / Math.Max(1, steps);
                if (x < 0 || y < 0 || x >= gray.Cols || y >= gray.Rows) continue;
                if (textMask.At<byte>(y, x) != 0) { darkRun = 0; continue; } // 글자 획은 먹선이 아님
                if (gray.At<byte>(y, x) < 160) { if (++darkRun >= 2) hit = true; }
                else darkRun = 0;
            }
            if (hit) inked++;
        }
        return inked * 2 >= samples.Count;
    }

    /// <summary>덩어리 둘레(2~8px 띠, 글자 마스크는 뺌)가 흰 풍선 속처럼 밝은지</summary>
    /// <param name="gray">그레이 그림 (덩어리와 같은 좌표)</param>
    /// <param name="textMask">글자 마스크 (같은 좌표)</param>
    /// <param name="box">덩어리 상자</param>
    /// <returns>띠의 80% 넘게 밝으면(200 이상) true, 띠가 너무 작으면 false</returns>
    private static bool WhiteAround(Mat gray, Mat textMask, Rect box)
    {
        var outer = new Rect(box.X - 8, box.Y - 8, box.Width + 16, box.Height + 16).Intersect(new Rect(0, 0, gray.Cols, gray.Rows));
        int white = 0, all = 0;
        for (int y = outer.Y; y < outer.Bottom; y++)
            for (int x = outer.X; x < outer.Right; x++)
            {
                if (x >= box.X - 2 && x < box.Right + 2 && y >= box.Y - 2 && y < box.Bottom + 2) continue;   // 덩어리 자리
                if (textMask.At<byte>(y, x) != 0) continue;   // 다른 글자
                all++;
                if (gray.At<byte>(y, x) >= 200) white++;
            }
        return all >= 30 && white >= 0.8 * all;
    }

    /// <summary>두 사각형 사이의 가장 짧은 거리 (겹치면 0)</summary>
    private static double GapBetween(Rect a, Rect b)
    {
        int dx = Math.Max(0, Math.Max(a.X - b.Right, b.X - a.Right));
        int dy = Math.Max(0, Math.Max(a.Y - b.Bottom, b.Y - a.Bottom));
        return Math.Sqrt((double)dx * dx + (double)dy * dy);
    }

    /// <summary>붙은 글자와 이어진 작은 덩어리 줄(기둥 너머 기둥·기둥 끝 느낌표)을 같은 묶음에 붙임</summary>
    /// <remarks>글자가 하나씩 따로 잡히는 풍선은 큰 덩어리 옆 기둥만 처음 묶음 상자로 붙고 그 너머 기둥이 빠졌음.
    /// 이어짐 = 흰 바탕 조각끼리 같은 기둥(위아래)이나 같은 줄(좌우)로 글자 크기의 절반 안이고 사이에 먹선 없음.
    /// 붙은 조각이 든 줄은 그 묶음으로. 안 붙은 줄은 두 조각 이상이고 넓어진 묶음 상자와 글자 1.5개 안·먹선 없을 때만 (한 조각짜리는 처음 규칙 그대로 — 흰 바탕 조각을 타고 번지지 않게)</remarks>
    /// <param name="gray">ROI 회색 그림</param>
    /// <param name="smalls">작은 덩어리 상자 (ROI 좌표)</param>
    /// <param name="white">작은 덩어리 둘레가 흰 바탕인지</param>
    /// <param name="owner">작은 덩어리가 붙은 묶음 (-1 = 안 붙음), 붙이면 고침</param>
    /// <param name="grown">묶음 상자, 붙이면 넓힘</param>
    /// <param name="canTake">묶음이 조각을 받을 수 있는지</param>
    private static void AttachRuns(Mat gray, IReadOnlyList<Rect> smalls, bool[] white, int[] owner, Rect[] grown, bool[] canTake)
    {
        int n = smalls.Count;
        var root = Enumerable.Range(0, n).ToArray();
        int Root(int i) { while (root[i] != i) i = root[i] = root[root[i]]; return i; }
        for (int a = 0; a < n; a++)
            for (int b = a + 1; b < n; b++)
                if (white[a] && white[b] && Continues(smalls[a], smalls[b]) && NoInkBetween(gray, smalls[a], smalls[b]))
                    root[Root(a)] = Root(b);
        foreach (var run in Enumerable.Range(0, n).Where(k => white[k]).GroupBy(Root))
        {
            var members = run.ToList();
            // 다 붙었으면 그대로
            if (members.All(k => owner[k] >= 0)) continue;
            // 붙은 조각이 든 줄은 가장 많이 붙은 묶음으로
            int to = members.Where(k => owner[k] >= 0).GroupBy(k => owner[k]).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault(-1);
            if (to < 0 && members.Count >= 2)
            {
                // 안 붙은 줄: 넓어진 묶음 상자와 글자 1.5개 안이고 먹선 없을 때만
                var box = members.Select(k => smalls[k]).Aggregate((x, y) => x.Union(y));
                double reach = 1.5 * members.Max(k => Math.Min(smalls[k].Width, smalls[k].Height));
                double bestGap = double.MaxValue;
                for (int i = 0; i < grown.Length; i++)
                {
                    if (!canTake[i]) continue;
                    double gap = GapBetween(grown[i], box);
                    if (gap <= reach && gap < bestGap && NoInkBetween(gray, grown[i], box)) { to = i; bestGap = gap; }
                }
            }
            if (to < 0) continue;
            foreach (var k in members.Where(k => owner[k] < 0)) { grown[to] = grown[to].Union(smalls[k]); owner[k] = to; }
        }
    }

    /// <summary>두 작은 덩어리가 같은 기둥(위아래)이나 같은 줄(좌우)로 이어지는지 — 겹침이 짧은 쪽의 절반 넘고 사이가 글자 크기의 절반 안</summary>
    private static bool Continues(Rect a, Rect b)
    {
        int xo = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X), yo = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        // 위아래로 놓였으면 위아래 사이, 좌우로 놓였으면 좌우 사이
        if (xo >= 0.5 * Math.Min(a.Width, b.Width)) return Math.Max(0, Math.Max(b.Y - a.Bottom, a.Y - b.Bottom)) <= 0.5 * Math.Max(a.Height, b.Height);
        if (yo >= 0.5 * Math.Min(a.Height, b.Height)) return Math.Max(0, Math.Max(b.X - a.Right, a.X - b.Right)) <= 0.5 * Math.Max(a.Width, b.Width);
        return false;
    }

    /// <summary>두 글 덩어리가 같은 풍선 안인지 (같은 글 기둥이고 중심을 잇는 길에 먹선이 없으면 같은 풍선)</summary>
    /// <remarks>같은 글 기둥 = x 겹침이 작은 쪽 폭의 절반 이상, 먹선 = 어두운 픽셀 2연속. 사이 먹이 기둥 안의 장음·점뿐이면 먹선이 아님 (<see cref="DashBetween"/>)</remarks>
    /// <returns>같은 풍선이면 true</returns>
    private static bool SameBubble(Mat gray, Rect a, Rect b)
    {
        int ox = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        if (ox < 0.5 * Math.Min(a.Width, b.Width)) return false; // 기둥이 어긋나면 딴 풍선
        return NoInkBetween(gray, a, b) || DashBetween(gray, a, b);
    }

    /// <summary>DashBetween: 사이 띠에서 먹(&lt; 160)이 이 몫을 넘으면 톤·그림 위 · 먹 성분 폭이 띠 폭의 이 몫을 넘으면 가로지르는 먹선
    /// · 세로 획으로 보는 높이/폭 하한 · 점으로 보는 긴 변 상한 · 안 셀 톤 점 넓이 (미만)</summary>
    internal const double DashInkShareMax = 0.3, DashWidthShareMax = 0.5, DashAspectMin = 2.0;
    internal const int DashDotMaxPx = 12, DashSpeckPx = 12;

    /// <summary>위아래로 놓인 두 덩어리 사이의 먹이 기둥 안의 가는 획(긴 장음 "ー"·점)뿐인지</summary>
    /// <remarks>장음은 감지기 마스크에 안 들어 중심 잇는 길의 먹선으로 잡혀 한 기둥이 둘로 갈렸음 (반쪽만 번역되고 반쪽은 일본어로 남음).
    /// 풍선 테두리·칸 선은 두 덩어리가 겹치는 폭을 가로지르고, 톤·그림 위면 사이가 먹으로 차 있어 장음으로 안 봄</remarks>
    /// <returns>사이 먹이 장음·점뿐이면 true</returns>
    private static bool DashBetween(Mat gray, Rect a, Rect b)
    {
        var (t, d) = a.Y <= b.Y ? (a, b) : (b, a);
        int x1 = Math.Max(a.X, b.X), x2 = Math.Min(a.Right, b.Right);
        var band = new Rect(x1, t.Bottom, x2 - x1, d.Y - t.Bottom) & new Rect(0, 0, gray.Cols, gray.Rows);
        if (band.Width < 6 || band.Height < 3) return false;   // 사이가 없거나 좁음
        using var g = new Mat(gray, band);
        using var dark = new Mat();
        Cv2.Threshold(g, dark, 159, 255, ThresholdTypes.BinaryInv);
        if (Cv2.CountNonZero(dark) > DashInkShareMax * band.Width * band.Height) return false;   // 톤·그림 위
        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(dark, labels, stats, cent, PixelConnectivity.Connectivity8);
        int left = int.MaxValue, right = int.MinValue;
        for (int i = 1; i < n; i++)
        {
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Area) < DashSpeckPx) continue;   // 톤 점
            int x = stats.At<int>(i, (int)ConnectedComponentsTypes.Left);
            int w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width), h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (w > DashWidthShareMax * band.Width) return false;   // 가로지르는 먹선
            if (Math.Max(w, h) > DashDotMaxPx && h < DashAspectMin * w) return false;   // 점도 세로 획도 아님
            left = Math.Min(left, x); right = Math.Max(right, x + w);
        }
        if (left > right) return false;   // 띠가 비었음 — 먹은 띠 밖 비스듬한 길에 걸린 다른 글
        return right - left <= DashWidthShareMax * band.Width;   // 장음·점은 한 기둥에 줄지음 (흩어진 글자 획이 아님)
    }

    /// <summary>두 덩어리의 중심을 잇는 길에 먹선(풍선 테두리·칸 선)이 없는지</summary>
    /// <remarks>먹선 = 어두운 픽셀 2연속, 덩어리 자신의 상자 안은 건너뜀</remarks>
    /// <returns>먹선이 없으면 true</returns>
    private static bool NoInkBetween(Mat gray, Rect a, Rect b)
    {
        var ca = new Point(a.X + a.Width / 2, a.Y + a.Height / 2);
        var cb = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        int steps = Math.Max(Math.Abs(cb.X - ca.X), Math.Abs(cb.Y - ca.Y));
        if (steps == 0) return true;
        int darkRun = 0;
        for (int s = 0; s <= steps; s++)
        {
            int x = ca.X + (cb.X - ca.X) * s / steps;
            int y = ca.Y + (cb.Y - ca.Y) * s / steps;
            if (x < 0 || y < 0 || x >= gray.Cols || y >= gray.Rows) continue;
            // 덩어리 자신의 글자 획은 먹선이 아니므로 박스 안은 건너뜀
            bool inA = x >= a.X - 2 && x <= a.Right + 2 && y >= a.Y - 2 && y <= a.Bottom + 2;
            bool inB = x >= b.X - 2 && x <= b.Right + 2 && y >= b.Y - 2 && y <= b.Bottom + 2;
            if (inA || inB) { darkRun = 0; continue; }
            if (gray.At<byte>(y, x) < 160) { if (++darkRun >= 2) return false; }
            else darkRun = 0;
        }
        return true;
    }
}
