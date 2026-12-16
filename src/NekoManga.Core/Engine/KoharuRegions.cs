// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/textDetection/hayaiRegionGeometry.ts를 옮김 — 효과음 영역 갈래
namespace NekoManga.Core.Engine;

/// <summary>효과음 후보 영역 하나 (쪽 픽셀, 상자는 소수 셋째 자리까지)</summary>
/// <param name="Id">차례 (1부터)</param>
/// <param name="RegionId">FX001 꼴</param>
/// <param name="Box">x1,y1,x2,y2 (여백 포함)</param>
/// <param name="Confidence">묶인 조각의 가장 높은 점수</param>
/// <param name="RecognitionBoxes">판독 상자가 둘 이상일 때만, 아니면 null</param>
/// <param name="SourceDetectionIds">묶인 감지 id (F002 꼴)</param>
internal sealed record KoharuRegion(int Id, string RegionId, double[] Box, double Confidence, double[][]? RecognitionBoxes, IReadOnlyList<string> SourceDetectionIds);

/// <summary>쪽 하나의 효과음 영역과 진단 수</summary>
internal sealed record KoharuManifest(int Width, int Height, IReadOnlyList<KoharuRegion> Effects, int EffectOverlapMerges, int EffectOverlapCuts, int RejectedEffectCount);

/// <summary>Koharu 감지에서 효과음 후보 영역 짓기 (Carrot 영역 규칙 v11의 효과음 갈래 — 대사 영역은 짓지 않음)</summary>
internal static partial class KoharuRegions
{
    private const double MinTextContainment = 0.55;
    private const double MinDuplicateTextMaskOverlap = 0.75;
    private const double ProtrudingChildMinMaskOverlap = 0.85;
    private const double MaxNestedDuplicateTextAreaRatio = 0.01;
    private const double TextMaskOutlierTailRatio = 0.005;
    private const double TextMaskOutlierMinAreaGain = 1.25;
    private const double TextUnsupportedTailMinGapRatio = 0.02;
    private const double TextUnsupportedTailMaxAreaRatio = 0.01;
    private const double TextUnsupportedTailMinAreaGain = 1.15;
    private const double TextUnsupportedTailMinBodyBoxSupport = 0.85;
    private const double TextUnsupportedTailMaxTailBoxSupport = 0.1;
    private const double TextBorrowedTailMinGapRatio = 0.02;
    private const double TextBorrowedTailMaxAreaRatio = 0.08;
    private const double TextBorrowedTailMinOwnerScore = 0.75;
    private const double TextBorrowedTailMinSubjectScore = 0.85;
    private const double TextBorrowedTailMinOwnership = 0.9;
    private const double TextBorrowedTailMaxBodyOverlap = 0.1;
    private const double TextDetectorOwnedTailMinSubjectScore = 0.8;
    private const double TextDetectorOwnedTailMaxAreaRatio = 0.2;
    private const double TextDetectorOwnedTailMinBodySupport = 0.85;
    private const double TextDetectorOwnedTailMinPeerSupport = 0.9;
    private const double TextDetectorOwnedTailMaxSubjectSupport = 0.1;
    private const double TextDetectorOwnedTailMinBoxGapGrid = 2;
    private const double TextCompositeChildMinSubjectCoverage = 0.9;
    private const double TextCompositeChildMinChildCoverage = 0.4;
    private const double TextCompositeChildMinContribution = 0.15;
    private const double TextCompositeChildMaxPeerOverlap = 0.05;
    private const double TextCompositeChildMinGapGrid = 3;
    private const double TextBroadSparseMinPageArea = 0.055;
    private const double TextBroadSparseMaxDensity = 0.04;
    private const double TextBroadSparseMaxContainerMaskSupport = 0.25;
    private const double TextVerticalStripMinPageHeight = 0.4;
    private const double TextVerticalStripMinAspectRatio = 12;
    private const double TextVerticalStripTailMinGapRatio = 0.04;
    private const double TextVerticalStripTailMaxAreaRatio = 0.08;
    private const double FxMaxGroupGap = 42;
    private const double FxMinGroupGap = 8;
    private const double FxGapScale = 0.55;
    private const double FxMinAxisOverlap = 0.25;
    private const double FxOversizedProposalScore = 0.5;
    private const double FxTextPriorityBboxContainment = 0.82;
    private const double FxTextPriorityMaskContainment = 0.08;
    private const double FxTextPriorityBboxIou = 0.3;
    private const double FxBroadTextMinContainment = 0.75;
    private const double FxBroadTextMaxScore = 0.5;
    private const double FxPanelMinMaskContainment = 0.35;
    private const double FxPanelMinBboxContainment = 0.5;
    private const double FxPanelMaxAlignedGap = 96;
    private const double FxPanelAlignedGapScale = 1.6;
    private const double FxPanelMinAlignedOverlap = 0.5;

    /// <summary>Koharu 감지 목록에서 효과음 후보 영역을 지음</summary>
    /// <param name="imageWidth">쪽 폭</param>
    /// <param name="imageHeight">쪽 높이</param>
    /// <param name="detections">KoharuOutputs.Parse의 결과</param>
    /// <returns>위 → 오른쪽 차례의 효과음 영역과 진단</returns>
    internal static KoharuManifest Build(int imageWidth, int imageHeight, IReadOnlyList<KoharuDetection> detections)
    {
        var prepared = PrepareDetections(detections, imageWidth, imageHeight);
        var rawText = TrimBorrowedTextMaskTails(prepared.Where(d => d.Detection.LabelId == 0).ToList());
        var bubbles = prepared.Where(d => d.Detection.LabelId == 2).ToList();
        var panels = prepared.Where(d => d.Detection.LabelId == 3).ToList();
        var effects = prepared.Where(d => d.Detection.LabelId == 1).ToList();
        var text = RejectBroadSparseText(rawText, bubbles, panels).Kept;
        var assignments = AssignTextToBubbles(text, bubbles);
        var dialogueText = IsolateDisjointChildCompositeMasks(text, assignments);
        var (regions, rejected) = BuildEffectRegions(effects, dialogueText, panels, imageWidth, imageHeight);
        var (cuts, merges, _) = RectifyOverlaps(regions, imageWidth, imageHeight, 0);
        return new KoharuManifest(imageWidth, imageHeight, FinalizeRegions(regions, "effect"), merges, cuts, rejected);
    }

    /// <summary>효과음 감지를 거르고(띠·text를 품음·text와 겹침·중복) 같은 칸의 가까운 조각끼리 묶어 영역으로</summary>
    /// <returns>영역 목록과 버린 수</returns>
    private static (List<MutableRegion> Regions, int Rejected) BuildEffectRegions(List<MaskDetection> effects, List<MaskDetection> text,
        List<MaskDetection> panels, int width, int height)
    {
        var kept = new List<MaskDetection>();
        int rejected = 0;
        foreach (var candidate in effects.OrderByDescending(e => e.Detection.Score))
        {
            double candidateWidth = candidate.MaskBox[2] - candidate.MaskBox[0];
            double candidateHeight = candidate.MaskBox[3] - candidate.MaskBox[1];
            bool oversizedStrip = candidateHeight / height >= 0.45 && candidateWidth / width <= 0.35 && candidate.Detection.Score < FxOversizedProposalScore;
            int enclosedTextCount = text.Count(item => BoxIntersectionOverSubject(item.MaskBox, candidate.MaskBox) >= FxBroadTextMinContainment);
            // 세로로 긴 띠 · 점수 낮은데 text 둘 이상을 품음 · 대사와 같은 글 · 이미 남긴 효과음과 중복이면 버림
            if (oversizedStrip ||
                (candidate.Detection.Score < FxBroadTextMaxScore && enclosedTextCount >= 2) ||
                text.Any(item => EffectDuplicatesText(candidate, item)) ||
                kept.Any(item => IsDuplicateEffect(candidate, item)))
            {
                rejected++;
                continue;
            }
            kept.Add(candidate);
        }
        var panelByPiece = kept.Select(piece => OwningPanelId(piece, panels)).ToList();
        var groups = new DisjointSet(kept.Count);
        for (int left = 0; left < kept.Count; left++)
            for (int right = left + 1; right < kept.Count; right++)
            {
                if (panelByPiece[left] != panelByPiece[right]) continue;
                if (ShouldGroupEffects(kept[left], kept[right], panelByPiece[left])) groups.Union(left, right);
            }
        // 묶음은 뿌리가 처음 나온 차례로
        var roots = new List<int>();
        var membersByRoot = new Dictionary<int, List<MaskDetection>>();
        for (int index = 0; index < kept.Count; index++)
        {
            int root = groups.Find(index);
            if (!membersByRoot.TryGetValue(root, out var list))
            {
                membersByRoot[root] = list = [];
                roots.Add(root);
            }
            list.Add(kept[index]);
        }
        double padding = Math.Min(12, Math.Max(3, Math.Min(width, height) * 0.006));
        var regions = new List<MutableRegion>();
        foreach (var members in roots.Select(r => membersByRoot[r]))
        {
            var union = UnionBoxes(members.Select(m => m.MaskBox).ToList());
            int maskArea = members.Sum(m => m.MaskArea);
            double areaFraction = BoxArea(union) / Math.Max(1, (double)width * height);
            double density = maskArea / Math.Max(1, BoxAreaInGrid(union, members[0], width, height));
            // 홀로 넓고 성긴 조각(점수 낮음)은 버림
            if (members.Count == 1 && areaFraction >= 0.18 && density <= 0.18 && members[0].Detection.Score < 0.5)
            {
                rejected++;
                continue;
            }
            regions.Add(CreateRegion(members, "effect", width, height, padding));
        }
        return (regions, rejected);
    }

    /// <summary>효과음이 대사 text와 같은 글인지 (대사 우선)</summary>
    private static bool EffectDuplicatesText(MaskDetection effect, MaskDetection text)
    {
        double boxContainment = BoxIntersectionOverSubject(effect.MaskBox, text.MaskBox);
        double maskSupport = MaskContainment(effect, text);
        return (BboxIou(effect.MaskBox, text.MaskBox) >= 0.65 && maskSupport >= 0.75) ||
            (boxContainment >= FxTextPriorityBboxContainment &&
             (maskSupport >= FxTextPriorityMaskContainment || BboxIou(effect.MaskBox, text.MaskBox) >= FxTextPriorityBboxIou));
    }

    /// <summary>이미 남긴 효과음과 중복인지</summary>
    private static bool IsDuplicateEffect(MaskDetection candidate, MaskDetection existing)
    {
        double containment = BoxIntersectionOverSubject(candidate.MaskBox, existing.MaskBox);
        double reverseContainment = BoxIntersectionOverSubject(existing.MaskBox, candidate.MaskBox);
        double maskSupport = MaskContainment(candidate, existing);
        double reverseMaskSupport = MaskContainment(existing, candidate);
        return (containment >= 0.72 && maskSupport >= 0.42) ||
            (Math.Max(containment, reverseContainment) >= 0.9 && BboxIou(candidate.MaskBox, existing.MaskBox) >= 0.45) ||
            (reverseContainment >= 0.9 && reverseMaskSupport >= 0.55 && candidate.Detection.Score <= existing.Detection.Score);
    }

    /// <summary>조각이 든 칸의 id (가장 잘 품는 칸), 없으면 null</summary>
    private static string? OwningPanelId(MaskDetection piece, List<MaskDetection> panels)
    {
        string? bestId = null;
        double bestSupport = 0, bestScore = 0;
        foreach (var panel in panels)
        {
            double maskSupport = MaskContainment(piece, panel);
            double boxSupport = BoxIntersectionOverSubject(piece.MaskBox, panel.MaskBox);
            bool centered = CenterInMask(panel, piece.MaskBox);
            if (maskSupport < FxPanelMinMaskContainment && boxSupport < FxPanelMinBboxContainment && !(centered && boxSupport >= 0.35)) continue;
            double support = Math.Max(maskSupport, boxSupport * (centered ? 0.95 : 0.75));
            if (bestId == null || support > bestSupport || (support == bestSupport && panel.Detection.Score > bestScore))
            {
                bestId = panel.DetectionId;
                bestSupport = support;
                bestScore = panel.Detection.Score;
            }
        }
        return bestId;
    }

    /// <summary>같은 칸의 두 조각을 한 효과음으로 묶는지 (가로형·세로형끼리는 안 묶음, 칸 안에서 정렬되면 간격을 넓힘)</summary>
    private static bool ShouldGroupEffects(MaskDetection first, MaskDetection second, string? panelId)
    {
        double firstWidth = first.MaskBox[2] - first.MaskBox[0], firstHeight = first.MaskBox[3] - first.MaskBox[1];
        double secondWidth = second.MaskBox[2] - second.MaskBox[0], secondHeight = second.MaskBox[3] - second.MaskBox[1];
        double firstAspect = firstWidth / Math.Max(1, firstHeight), secondAspect = secondWidth / Math.Max(1, secondHeight);
        if ((firstAspect >= 2 && secondAspect <= 0.5) || (secondAspect >= 2 && firstAspect <= 0.5)) return false;
        double horizontalGap = AxisGap(first.MaskBox[0], first.MaskBox[2], second.MaskBox[0], second.MaskBox[2]);
        double verticalGap = AxisGap(first.MaskBox[1], first.MaskBox[3], second.MaskBox[1], second.MaskBox[3]);
        double horizontalOverlap = AxisOverlap(first.MaskBox[0], first.MaskBox[2], second.MaskBox[0], second.MaskBox[2]);
        double verticalOverlap = AxisOverlap(first.MaskBox[1], first.MaskBox[3], second.MaskBox[1], second.MaskBox[3]);
        double horizontalLimit = Math.Min(FxMaxGroupGap, Math.Max(FxMinGroupGap, FxGapScale * Math.Min(firstHeight, secondHeight)));
        double verticalLimit = Math.Min(FxMaxGroupGap, Math.Max(FxMinGroupGap, FxGapScale * Math.Min(firstWidth, secondWidth)));
        bool horizontal = horizontalGap <= horizontalLimit && verticalOverlap >= FxMinAxisOverlap;
        bool vertical = verticalGap <= verticalLimit && horizontalOverlap >= FxMinAxisOverlap;
        double scaleRatio = Math.Min(firstWidth * firstHeight, secondWidth * secondHeight) /
            Math.Max(1, Math.Max(firstWidth * firstHeight, secondWidth * secondHeight));
        // 칸이 있고 크기가 비슷하면 줄 맞춘 조각을 더 멀리까지 묶음
        if (!string.IsNullOrEmpty(panelId) && scaleRatio >= 0.35)
        {
            horizontalLimit = Math.Min(FxPanelMaxAlignedGap, FxPanelAlignedGapScale * Math.Min(firstHeight, secondHeight));
            verticalLimit = Math.Min(FxPanelMaxAlignedGap, FxPanelAlignedGapScale * Math.Min(firstWidth, secondWidth));
            horizontal = horizontal || (horizontalGap <= horizontalLimit && verticalOverlap >= FxPanelMinAlignedOverlap);
            vertical = vertical || (verticalGap <= verticalLimit && horizontalOverlap >= FxPanelMinAlignedOverlap);
        }
        return horizontal || vertical;
    }

    /// <summary>묶인 조각들로 영역 하나 (상자는 합집합 + 여백, 보호 마스크는 1칸 불림)</summary>
    private static MutableRegion CreateRegion(List<MaskDetection> members, string kind, int width, int height, double padding)
    {
        int maskArea = members.Sum(m => m.MaskArea);
        var sourceMasks = members.Select(m => m.Mask).ToList();
        // 무게중심은 넓이 가중 평균 (원본과 같은 차례로 더함)
        double sumX = 0, sumY = 0;
        foreach (var m in members)
        {
            sumX += m.Centroid[0] * m.MaskArea;
            sumY += m.Centroid[1] * m.MaskArea;
        }
        return new MutableRegion
        {
            Kind = kind,
            Bbox = PadBox(UnionBoxes(members.Select(m => m.MaskBox).ToList()), width, height, padding),
            DetectorConfidence = members.Max(m => m.Detection.Score),
            SourceDetectionIds = members.Select(m => m.DetectionId).ToList(),
            SourceMasks = sourceMasks,
            ProtectedMask = DilateMask(UnionMasks(sourceMasks), members[0].MaskWidth, members[0].MaskHeight, 1),
            Centroid = [sumX / Math.Max(1, maskArea), sumY / Math.Max(1, maskArea)],
            MaskArea = maskArea,
            OwnershipKeys = [],
            RecognitionBboxes = [],
        };
    }

    /// <summary>위(y1) 오름, 같으면 오른쪽 끝(x2) 내림으로 정렬해 번호를 매기고 상자·신뢰도를 반올림</summary>
    private static List<KoharuRegion> FinalizeRegions(List<MutableRegion> regions, string kind) =>
        regions
            .OrderBy(r => r, Comparer<MutableRegion>.Create((l, r) =>
            {
                double d = l.Bbox[1] - r.Bbox[1];
                if (d != 0 && !double.IsNaN(d)) return d < 0 ? -1 : 1;
                double e = r.Bbox[2] - l.Bbox[2];
                return e == 0 || double.IsNaN(e) ? 0 : e < 0 ? -1 : 1;
            }))
            .Select((region, index) => new KoharuRegion(
                index + 1,
                (kind == "dialogue" ? "D" : "FX") + (index + 1).ToString("D3"),
                region.Bbox.Select(v => KoharuPrep.JsRound(v * 1000) / 1000).ToArray(),
                KoharuPrep.JsRound(region.DetectorConfidence * 1_000_000) / 1_000_000,
                region.RecognitionBboxes.Count > 1
                    ? region.RecognitionBboxes.Select(b => b.Select(v => KoharuPrep.JsRound(v * 1000) / 1000).ToArray()).ToArray()
                    : null,
                region.SourceDetectionIds))
            .ToList();
}
