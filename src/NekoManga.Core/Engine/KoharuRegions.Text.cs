// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/textDetection/hayaiRegionGeometry.ts를 옮김 — 감지 준비와 text 다듬기
namespace NekoManga.Core.Engine;

internal static partial class KoharuRegions
{
    /// <summary>감지마다 0/1 마스크·쪽 상자·무게중심을 지음 (text는 마스크 꼬리를 다듬음). 마스크가 없거나 빈 것은 뺌</summary>
    /// <returns>감지 차례대로, id는 라벨 머리글자 + 전체 차례(T001·F002…)</returns>
    internal static List<MaskDetection> PrepareDetections(IReadOnlyList<KoharuDetection> detections, int pageWidth, int pageHeight)
    {
        var result = new List<MaskDetection>();
        for (int index = 0; index < detections.Count; index++)
        {
            var detection = detections[index];
            var source = detection.Mask;
            if (source == null) continue;
            var mask = new byte[source.Logits.Length];
            int area = 0;
            for (int pixel = 0; pixel < source.Logits.Length; pixel++)
                if (source.Logits[pixel] > 0)
                {
                    mask[pixel] = 1;
                    area++;
                }
            var rawGridBox = FindMaskBox(mask, source.Width, source.Height);
            if (rawGridBox == null || area == 0) continue;
            var refined = (Area: area, Box: rawGridBox, Mask: mask);
            // text만: 바깥 꼬리 → 감지 상자 밖 꼬리 → 쪽을 세로로 가로지르는 꼬리
            if (detection.LabelId == 0)
            {
                refined = TrimTextMaskOutliers(mask, source.Width, source.Height, rawGridBox);
                refined = TrimDetectorUnsupportedTextMaskTail(refined, detection.Box, source.Width, source.Height, pageWidth, pageHeight);
                refined = TrimPageSpanningVerticalTextTail(refined, source.Width, source.Height, pageWidth, pageHeight);
            }
            string prefix = detection.LabelId switch { 0 => "T", 1 => "F", 2 => "B", _ => "P" };
            result.Add(new MaskDetection
            {
                Detection = detection,
                DetectionId = prefix + (index + 1).ToString("D3"),
                Mask = refined.Mask,
                MaskWidth = source.Width,
                MaskHeight = source.Height,
                PageWidth = pageWidth,
                PageHeight = pageHeight,
                MaskArea = refined.Area,
                MaskBox = GridBoxToPageBox(refined.Box, source.Width, source.Height, pageWidth, pageHeight),
                Centroid = MaskCentroid(refined.Mask, source.Width, source.Height, pageWidth, pageHeight),
            });
        }
        return result;
    }

    /// <summary>위아래 0.5%씩 떼어 낸 분위 상자가 넓이를 1.25배 넘게 줄이면 그 밖을 지움</summary>
    private static (int Area, double[] Box, byte[] Mask) TrimTextMaskOutliers(byte[] source, int width, int height, double[] rawBox)
    {
        var robustBox = MaskQuantileBox(source, width, height, TextMaskOutlierTailRatio);
        if (robustBox == null || BoxArea(rawBox) / Math.Max(1, BoxArea(robustBox)) < TextMaskOutlierMinAreaGain)
            return (CountMaskPixels(source), rawBox, source);
        var mask = (byte[])source.Clone();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (x < robustBox[0] || x >= robustBox[2] || y < robustBox[1] || y >= robustBox[3]) mask[y * width + x] = 0;
        return (CountMaskPixels(mask), robustBox, mask);
    }

    /// <summary>칸 좌표의 분위 상자 (가로·세로 따로 정렬)</summary>
    private static double[]? MaskQuantileBox(byte[] mask, int width, int height, double tailRatio)
    {
        var xs = new List<int>();
        var ys = new List<int>();
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (mask[y * width + x] == 0) continue;
                xs.Add(x);
                ys.Add(y);
            }
        if (xs.Count == 0) return null;
        xs.Sort();
        ys.Sort();
        int lowIndex = (int)Math.Floor((xs.Count - 1) * tailRatio);
        int highIndex = (int)Math.Floor((xs.Count - 1) * (1 - tailRatio));
        return [xs[lowIndex], ys[lowIndex], xs[highIndex] + 1, ys[highIndex] + 1];
    }

    /// <summary>감지 상자 밖으로 뻗은 작은 꼬리(넓이 1% 이하)를 뗌 — 몸통은 상자 안 85% 이상, 꼬리는 10% 이하일 때만</summary>
    private static (int Area, double[] Box, byte[] Mask) TrimDetectorUnsupportedTextMaskTail(
        (int Area, double[] Box, byte[] Mask) refined, double[] detectorBox, int width, int height, int pageWidth, int pageHeight)
    {
        var mask = refined.Mask;
        bool changed = false;
        foreach (int axis in new[] { 0, 1 })
        {
            foreach (var candidate in FindMaskTailCandidates(mask, width, height, axis, TextUnsupportedTailMinGapRatio, TextUnsupportedTailMaxAreaRatio))
            {
                var bodyMask = KeepMaskAxisSide(mask, width, axis, candidate.Before, candidate.After, !candidate.WeakLow);
                var bodyBox = FindMaskBox(bodyMask, width, height);
                var fullBox = FindMaskBox(mask, width, height);
                if (bodyBox == null || fullBox == null || BoxArea(fullBox) / Math.Max(1, BoxArea(bodyBox)) < TextUnsupportedTailMinAreaGain)
                    continue;
                int bodyArea = 0, bodyInDetector = 0, tailInDetector = 0;
                for (int i = 0; i < mask.Length; i++)
                {
                    if (mask[i] == 0) continue;
                    int coordinate = axis == 0 ? i % width : i / width;
                    bool inTail = candidate.WeakLow ? coordinate <= candidate.Before : coordinate >= candidate.After;
                    double x = (i % width + 0.5) * ((double)pageWidth / width);
                    double y = (i / width + 0.5) * ((double)pageHeight / height);
                    bool inDetector = PointInBox(x, y, detectorBox);
                    if (inTail)
                    {
                        if (inDetector) tailInDetector++;
                    }
                    else
                    {
                        bodyArea++;
                        if (inDetector) bodyInDetector++;
                    }
                }
                if ((double)bodyInDetector / Math.Max(1, bodyArea) < TextUnsupportedTailMinBodyBoxSupport ||
                    (double)tailInDetector / Math.Max(1, candidate.WeakArea) > TextUnsupportedTailMaxTailBoxSupport)
                    continue;
                mask = bodyMask;
                changed = true;
                break;
            }
        }
        if (!changed) return refined;
        var box = FindMaskBox(mask, width, height);
        return box != null ? (CountMaskPixels(mask), box, mask) : refined;
    }

    /// <summary>한 축에서 빈 틈으로 갈린 꼬리 후보 — 틈이 넓은 차례, 같으면 꼬리가 작은 차례</summary>
    private static List<(int Before, int After, int Gap, int WeakArea, bool WeakLow)> FindMaskTailCandidates(
        byte[] mask, int width, int height, int axis, double minimumGapRatio, double maximumAreaRatio)
    {
        var areas = MaskAxisAreas(mask, width, height, axis);
        var occupied = new List<int>();
        for (int c = 0; c < areas.Length; c++) if (areas[c] > 0) occupied.Add(c);
        int minimumGap = (int)Math.Max(2, Math.Ceiling((axis == 0 ? width : height) * minimumGapRatio));
        var candidates = new List<(int Before, int After, int Gap, int WeakArea, bool WeakLow)>();
        for (int index = 1; index < occupied.Count; index++)
        {
            int before = occupied[index - 1], after = occupied[index];
            int gap = after - before - 1;
            if (gap < minimumGap) continue;
            int lowArea = 0, highArea = 0;
            for (int c = 0; c <= before; c++) lowArea += areas[c];
            for (int c = after; c < areas.Length; c++) highArea += areas[c];
            int weakArea = Math.Min(lowArea, highArea);
            if ((double)weakArea / Math.Max(1, lowArea + highArea) > maximumAreaRatio) continue;
            candidates.Add((before, after, gap, weakArea, lowArea <= highArea));
        }
        return candidates.OrderByDescending(c => c.Gap).ThenBy(c => c.WeakArea).ToList();
    }

    /// <summary>세로로 쪽을 가로지르는 띠 text의 먼 조각을 되풀이해 뗌</summary>
    private static (int Area, double[] Box, byte[] Mask) TrimPageSpanningVerticalTextTail(
        (int Area, double[] Box, byte[] Mask) refined, int width, int height, int pageWidth, int pageHeight)
    {
        var pageBox = GridBoxToPageBox(refined.Box, width, height, pageWidth, pageHeight);
        if (!IsPageSpanningVerticalStrip(pageBox, pageHeight)) return refined;
        var mask = (byte[])refined.Mask.Clone();
        int minimumGap = (int)Math.Max(2, Math.Ceiling(height * TextVerticalStripTailMinGapRatio));
        bool changed = false;
        while (true)
        {
            var rowAreas = new int[height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) rowAreas[y] += mask[y * width + x];
            var occupiedRows = new List<int>();
            for (int y = 0; y < height; y++) if (rowAreas[y] > 0) occupiedRows.Add(y);
            (int After, int Before, int Gap)? split = null;
            for (int index = 1; index < occupiedRows.Count; index++)
            {
                int previous = occupiedRows[index - 1], next = occupiedRows[index];
                int gap = next - previous - 1;
                if (split == null || gap > split.Value.Gap) split = (next, previous, gap);
            }
            if (split == null || split.Value.Gap < minimumGap) break;
            int beforeArea = 0, afterArea = 0;
            for (int y = 0; y <= split.Value.Before; y++) beforeArea += rowAreas[y];
            for (int y = split.Value.After; y < height; y++) afterArea += rowAreas[y];
            int totalArea = beforeArea + afterArea;
            int weakArea = Math.Min(beforeArea, afterArea);
            int weakLimit = (int)Math.Max(1, Math.Floor(totalArea * TextVerticalStripTailMaxAreaRatio));
            if (weakArea > weakLimit || (double)weakArea / Math.Max(1, totalArea) > TextVerticalStripTailMaxAreaRatio) break;
            bool removeBefore = beforeArea <= afterArea;
            int from = removeBefore ? 0 : split.Value.After;
            int to = removeBefore ? split.Value.Before + 1 : height;
            Array.Fill(mask, (byte)0, from * width, (to - from) * width);
            changed = true;
        }
        if (!changed) return refined;
        var box = FindMaskBox(mask, width, height);
        return box != null ? (CountMaskPixels(mask), box, mask) : refined;
    }

    /// <summary>쪽 높이의 40% 이상이고 높이가 폭의 12배 이상인 띠인지</summary>
    private static bool IsPageSpanningVerticalStrip(double[] box, int pageHeight)
    {
        double width = Math.Max(1, box[2] - box[0]);
        double height = Math.Max(1, box[3] - box[1]);
        return height / Math.Max(1, pageHeight) >= TextVerticalStripMinPageHeight && height / width >= TextVerticalStripMinAspectRatio;
    }

    /// <summary>다른 text가 가진 꼬리를 빌려 쓴 text의 그 꼬리를 뗌 (축마다 한 번)</summary>
    internal static List<MaskDetection> TrimBorrowedTextMaskTails(List<MaskDetection> text)
    {
        var original = text.ToList();
        return text.Select(item =>
        {
            if (item.Detection.Score < TextDetectorOwnedTailMinSubjectScore) return item;
            var current = item;
            foreach (int axis in new[] { 0, 1 })
            {
                var split = FindBorrowedTextMaskTail(current, original, axis);
                if (split == null) continue;
                var mask = KeepMaskAxisSide(current.Mask, current.MaskWidth, axis, split.Value.Before, split.Value.After, !split.Value.WeakLow);
                var gridBox = FindMaskBox(mask, current.MaskWidth, current.MaskHeight);
                if (gridBox == null) continue;
                current = current.Rebuilt(mask, gridBox);
            }
            return current;
        }).ToList();
    }

    /// <summary>subject의 한 축 꼬리가 다른 text(peer)의 것인지 — 빌린 꼬리 또는 감지기가 peer 쪽에 둔 꼬리</summary>
    private static (int Before, int After, bool WeakLow)? FindBorrowedTextMaskTail(MaskDetection subject, List<MaskDetection> text, int axis)
    {
        var candidates = FindMaskTailCandidates(subject.Mask, subject.MaskWidth, subject.MaskHeight, axis,
            TextBorrowedTailMinGapRatio, Math.Max(TextBorrowedTailMaxAreaRatio, TextDetectorOwnedTailMaxAreaRatio));
        foreach (var candidate in candidates)
        {
            var bodyMask = KeepMaskAxisSide(subject.Mask, subject.MaskWidth, axis, candidate.Before, candidate.After, !candidate.WeakLow);
            var bodyBox = FindMaskBox(bodyMask, subject.MaskWidth, subject.MaskHeight);
            var fullBox = FindMaskBox(subject.Mask, subject.MaskWidth, subject.MaskHeight);
            if (bodyBox == null || fullBox == null || BoxArea(fullBox) / Math.Max(1, BoxArea(bodyBox)) < TextMaskOutlierMinAreaGain)
                continue;
            double weakAreaRatio = (double)candidate.WeakArea / Math.Max(1, subject.MaskArea);
            int weakInsideSubjectDetector = 0, bodyInsideSubjectDetector = 0;
            for (int i = 0; i < subject.Mask.Length; i++)
            {
                if (subject.Mask[i] == 0) continue;
                int coordinate = axis == 0 ? i % subject.MaskWidth : i / subject.MaskWidth;
                bool inWeakSide = candidate.WeakLow ? coordinate <= candidate.Before : coordinate >= candidate.After;
                double x = (i % subject.MaskWidth + 0.5) * ((double)subject.PageWidth / subject.MaskWidth);
                double y = (i / subject.MaskWidth + 0.5) * ((double)subject.PageHeight / subject.MaskHeight);
                if (!PointInBox(x, y, subject.Detection.Box)) continue;
                if (inWeakSide) weakInsideSubjectDetector++;
                else bodyInsideSubjectDetector++;
            }
            foreach (var peer in text)
            {
                if (ReferenceEquals(peer, subject) || peer.Detection.Score < TextBorrowedTailMinOwnerScore || IsDuplicateText(subject, peer, false))
                    continue;
                int weakIntersection = 0, bodyIntersection = 0, weakInsidePeerDetector = 0;
                for (int i = 0; i < subject.Mask.Length; i++)
                {
                    if (subject.Mask[i] == 0) continue;
                    int coordinate = axis == 0 ? i % subject.MaskWidth : i / subject.MaskWidth;
                    bool inWeakSide = candidate.WeakLow ? coordinate <= candidate.Before : coordinate >= candidate.After;
                    if (peer.Mask[i] != 0)
                    {
                        if (inWeakSide) weakIntersection++;
                        else bodyIntersection++;
                    }
                    if (inWeakSide)
                    {
                        double x = (i % subject.MaskWidth + 0.5) * ((double)subject.PageWidth / subject.MaskWidth);
                        double y = (i / subject.MaskWidth + 0.5) * ((double)subject.PageHeight / subject.MaskHeight);
                        if (PointInBox(x, y, peer.Detection.Box)) weakInsidePeerDetector++;
                    }
                }
                double weakOwnership = (double)weakIntersection / Math.Max(1, candidate.WeakArea);
                double bodyOverlap = (double)bodyIntersection / Math.Max(1, Math.Min(subject.MaskArea - candidate.WeakArea, peer.MaskArea));
                double detectorGapGrid = axis == 0
                    ? AxisGap(subject.Detection.Box[0], subject.Detection.Box[2], peer.Detection.Box[0], peer.Detection.Box[2]) * ((double)subject.MaskWidth / subject.PageWidth)
                    : AxisGap(subject.Detection.Box[1], subject.Detection.Box[3], peer.Detection.Box[1], peer.Detection.Box[3]) * ((double)subject.MaskHeight / subject.PageHeight);
                bool borrowedTail =
                    subject.Detection.Score >= TextBorrowedTailMinSubjectScore &&
                    weakAreaRatio <= TextBorrowedTailMaxAreaRatio &&
                    weakOwnership >= TextBorrowedTailMinOwnership &&
                    bodyOverlap <= TextBorrowedTailMaxBodyOverlap &&
                    peer.MaskArea >= candidate.WeakArea * 2;
                bool detectorOwnedTail =
                    subject.Detection.Score >= TextDetectorOwnedTailMinSubjectScore &&
                    weakOwnership >= TextBorrowedTailMinOwnership &&
                    (double)weakInsidePeerDetector / Math.Max(1, candidate.WeakArea) >= TextDetectorOwnedTailMinPeerSupport &&
                    (double)weakInsideSubjectDetector / Math.Max(1, candidate.WeakArea) <= TextDetectorOwnedTailMaxSubjectSupport &&
                    (double)bodyInsideSubjectDetector / Math.Max(1, subject.MaskArea - candidate.WeakArea) >= TextDetectorOwnedTailMinBodySupport &&
                    detectorGapGrid >= TextDetectorOwnedTailMinBoxGapGrid &&
                    peer.MaskArea >= candidate.WeakArea * 2;
                if (borrowedTail || detectorOwnedTail) return (candidate.Before, candidate.After, candidate.WeakLow);
            }
        }
        return null;
    }

    /// <summary>두 text가 같은 글을 겹쳐 잡은 것인지</summary>
    private static bool IsDuplicateText(MaskDetection first, MaskDetection second, bool uncontained)
    {
        int intersection = MaskIntersection(first, second);
        int smallerMask = Math.Max(1, Math.Min(first.MaskArea, second.MaskArea));
        double maskOverlap = (double)intersection / smallerMask;
        double smallerBox = Math.Max(1, Math.Min(BoxArea(first.MaskBox), BoxArea(second.MaskBox)));
        double boxContainment = BoxIntersection(first.MaskBox, second.MaskBox) / smallerBox;
        double areaRatio = smallerBox / Math.Max(1, Math.Max(BoxArea(first.MaskBox), BoxArea(second.MaskBox)));
        if (BboxIou(first.MaskBox, second.MaskBox) >= 0.65 && maskOverlap >= MinDuplicateTextMaskOverlap) return true;
        // 한 칸 삐져나온 거의 같은 자식
        if (boxContainment >= 0.8 && maskOverlap >= ProtrudingChildMinMaskOverlap) return true;
        if (boxContainment >= 0.95 && areaRatio <= MaxNestedDuplicateTextAreaRatio && maskOverlap >= 0.25) return true;
        return uncontained && boxContainment >= 0.9 && maskOverlap >= MinDuplicateTextMaskOverlap;
    }

    /// <summary>넓고 성긴 text·쪽을 가로지르는 세로 띠 text를 버림</summary>
    internal static (List<MaskDetection> Kept, int Rejected) RejectBroadSparseText(List<MaskDetection> text, List<MaskDetection> bubbles, List<MaskDetection> panels)
    {
        var containers = bubbles.Concat(panels).ToList();
        var kept = new List<MaskDetection>();
        int rejected = 0;
        foreach (var item in text)
        {
            double pageArea = Math.Max(1, (double)item.PageWidth * item.PageHeight);
            double areaFraction = BoxArea(item.MaskBox) / pageArea;
            double density = item.MaskArea / Math.Max(1, BoxAreaInGrid(item.MaskBox, item, item.PageWidth, item.PageHeight));
            double containerSupport = Math.Max(0, containers.Count == 0 ? 0 : containers.Max(c => MaskContainment(item, c)));
            bool broadSparseProposal =
                areaFraction >= TextBroadSparseMinPageArea &&
                density <= TextBroadSparseMaxDensity &&
                containerSupport < TextBroadSparseMaxContainerMaskSupport;
            if (broadSparseProposal || IsPageSpanningVerticalStrip(item.MaskBox, item.PageHeight))
            {
                rejected++;
                continue;
            }
            kept.Add(item);
        }
        return (kept, rejected);
    }

    /// <summary>text마다 가장 잘 품는 풍선 (마스크 55% 이상, 또는 가운데가 안이고 상자 60% 이상)</summary>
    internal static Dictionary<MaskDetection, MaskDetection> AssignTextToBubbles(List<MaskDetection> text, List<MaskDetection> bubbles)
    {
        var assignments = new Dictionary<MaskDetection, MaskDetection>(ReferenceEqualityComparer.Instance);
        foreach (var item in text)
        {
            MaskDetection? bestBubble = null;
            double bestSupport = 0;
            foreach (var bubble in bubbles)
            {
                double containment = MaskContainment(item, bubble);
                double boxContainment = BoxIntersectionOverSubject(item.MaskBox, bubble.MaskBox);
                bool centered = CenterInMask(bubble, item.MaskBox);
                double support = Math.Max(containment, boxContainment * (centered ? 0.92 : 0.65));
                bool eligible = containment >= MinTextContainment || (centered && boxContainment >= 0.6);
                if (eligible && (bestBubble == null || support > bestSupport ||
                    (support == bestSupport && bubble.Detection.Score > bestBubble.Detection.Score)))
                {
                    bestBubble = bubble;
                    bestSupport = support;
                }
            }
            if (bestBubble != null) assignments[item] = bestBubble;
        }
        return assignments;
    }

    /// <summary>떨어진 작은 text 둘을 품은 합성 text에서, 같은 글 묶음이 아닌 쪽 조각을 잘라 냄</summary>
    internal static List<MaskDetection> IsolateDisjointChildCompositeMasks(List<MaskDetection> text, Dictionary<MaskDetection, MaskDetection> assignments)
    {
        var duplicateGroups = new DisjointSet(text.Count);
        for (int left = 0; left < text.Count; left++)
            for (int right = left + 1; right < text.Count; right++)
            {
                bool sameBubble = assignments.ContainsKey(text[left]) &&
                    ReferenceEquals(assignments[text[left]], assignments.GetValueOrDefault(text[right]));
                bool bothUncontained = !assignments.ContainsKey(text[left]) && !assignments.ContainsKey(text[right]);
                if ((sameBubble || bothUncontained) && IsDuplicateText(text[left], text[right], bothUncontained))
                    duplicateGroups.Union(left, right);
            }
        return text.Select((subject, subjectIndex) =>
        {
            int subjectRoot = duplicateGroups.Find(subjectIndex);
            var subjectGridBox = FindMaskBox(subject.Mask, subject.MaskWidth, subject.MaskHeight);
            if (subjectGridBox == null) return subject;
            (int Axis, int Before, int After, bool KeepLow, double Coverage)? best = null;
            for (int left = 0; left < text.Count; left++)
            {
                var first = text[left];
                if (ReferenceEquals(first, subject) || first.MaskArea >= subject.MaskArea) continue;
                for (int right = left + 1; right < text.Count; right++)
                {
                    var second = text[right];
                    if (ReferenceEquals(second, subject) || second.MaskArea >= subject.MaskArea) continue;
                    int firstRoot = duplicateGroups.Find(left), secondRoot = duplicateGroups.Find(right);
                    if (firstRoot == secondRoot) continue;
                    bool subjectWithFirst = subjectRoot == firstRoot, subjectWithSecond = subjectRoot == secondRoot;
                    if (subjectWithFirst == subjectWithSecond) continue;
                    var firstGridBox = FindMaskBox(first.Mask, first.MaskWidth, first.MaskHeight);
                    var secondGridBox = FindMaskBox(second.Mask, second.MaskWidth, second.MaskHeight);
                    if (firstGridBox == null || secondGridBox == null) continue;
                    double xGap = AxisGap(firstGridBox[0], firstGridBox[2], secondGridBox[0], secondGridBox[2]);
                    double yGap = AxisGap(firstGridBox[1], firstGridBox[3], secondGridBox[1], secondGridBox[3]);
                    int axis = xGap >= yGap ? 0 : 1;
                    if (Math.Max(xGap, yGap) < TextCompositeChildMinGapGrid) continue;
                    int peerIntersection = MaskIntersection(first, second);
                    if ((double)peerIntersection / Math.Max(1, Math.Min(first.MaskArea, second.MaskArea)) > TextCompositeChildMaxPeerOverlap) continue;
                    int firstIntersection = 0, secondIntersection = 0, subjectCovered = 0;
                    for (int i = 0; i < subject.Mask.Length; i++)
                    {
                        if (subject.Mask[i] == 0) continue;
                        bool inFirst = first.Mask[i] != 0, inSecond = second.Mask[i] != 0;
                        if (inFirst) firstIntersection++;
                        if (inSecond) secondIntersection++;
                        if (inFirst || inSecond) subjectCovered++;
                    }
                    double subjectCoverage = (double)subjectCovered / Math.Max(1, subject.MaskArea);
                    if (subjectCoverage < TextCompositeChildMinSubjectCoverage ||
                        (double)firstIntersection / Math.Max(1, first.MaskArea) < TextCompositeChildMinChildCoverage ||
                        (double)secondIntersection / Math.Max(1, second.MaskArea) < TextCompositeChildMinChildCoverage ||
                        (double)firstIntersection / Math.Max(1, subject.MaskArea) < TextCompositeChildMinContribution ||
                        (double)secondIntersection / Math.Max(1, subject.MaskArea) < TextCompositeChildMinContribution)
                        continue;
                    bool firstIsLow = firstGridBox[axis] < secondGridBox[axis];
                    var lowBox = firstIsLow ? firstGridBox : secondGridBox;
                    var highBox = firstIsLow ? secondGridBox : firstGridBox;
                    bool keepLow = subjectWithFirst ? firstIsLow : !firstIsLow;
                    var candidate = (axis, (int)lowBox[axis + 2] - 1, (int)highBox[axis], keepLow, subjectCoverage);
                    if (best == null || candidate.subjectCoverage > best.Value.Coverage) best = candidate;
                }
            }
            if (best == null) return subject;
            var mask = KeepMaskAxisSide(subject.Mask, subject.MaskWidth, best.Value.Axis, best.Value.Before, best.Value.After, best.Value.KeepLow);
            var gridBox = FindMaskBox(mask, subject.MaskWidth, subject.MaskHeight);
            return gridBox == null ? subject : subject.Rebuilt(mask, gridBox);
        }).ToList();
    }
}
