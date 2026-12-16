// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/textDetection/hayaiRegionGeometry.ts를 옮김 — 겹친 영역 바로잡기
namespace NekoManga.Core.Engine;

internal static partial class KoharuRegions
{
    /// <summary>겹친 영역 짝을 잃는 것 없이 가르고, 못 가르면 합침 (대사끼리는 둘 다 둠). 바뀌면 처음부터 다시, 500번까지</summary>
    /// <param name="regions">고칠 영역 목록 (안에서 바뀜)</param>
    /// <param name="width">쪽 폭</param>
    /// <param name="height">쪽 높이</param>
    /// <param name="separationMargin">가른 두 상자 사이 여백</param>
    /// <returns>가른 수, 합친 수, 둘 다 둔 짝 수</returns>
    private static (int Cuts, int Merges, int OwnershipSkips) RectifyOverlaps(List<MutableRegion> regions, int width, int height, double separationMargin)
    {
        int cuts = 0, merges = 0;
        var ownershipSkips = new HashSet<string>();
        for (int pass = 0; pass < 500; pass++)
        {
            bool changed = false;
            for (int left = 0; left < regions.Count && !changed; left++)
                for (int right = left + 1; right < regions.Count; right++)
                {
                    if (BoxIntersection(regions[left].Bbox, regions[right].Bbox) <= 0) continue;
                    var cut = FindLosslessCut(regions[left], regions[right], width, height, separationMargin);
                    if (cut != null)
                    {
                        regions[left].Bbox = cut.Value.First;
                        regions[right].Bbox = cut.Value.Second;
                        cuts++;
                    }
                    else if (ShouldPreserveDistinctDialogueRegions(regions[left], regions[right]))
                    {
                        var pair = new[]
                        {
                            string.Join("+", regions[left].SourceDetectionIds.OrderBy(s => s, StringComparer.Ordinal)),
                            string.Join("+", regions[right].SourceDetectionIds.OrderBy(s => s, StringComparer.Ordinal)),
                        };
                        ownershipSkips.Add(string.Join("|", pair.OrderBy(s => s, StringComparer.Ordinal)));
                        continue;
                    }
                    else
                    {
                        regions[left] = MergeRegions(regions[left], regions[right]);
                        regions.RemoveAt(right);
                        merges++;
                    }
                    changed = true;
                    break;
                }
            if (!changed) break;
        }
        return (cuts, merges, ownershipSkips.Count);
    }

    /// <summary>둘 다 대사 영역이면 합치지 않음 (효과음은 합침)</summary>
    private static bool ShouldPreserveDistinctDialogueRegions(MutableRegion first, MutableRegion second) =>
        first.Kind == "dialogue" && second.Kind == "dialogue";

    /// <summary>무게중심 사이를 0.5px 간격으로 훑어, 보호 픽셀을 다 지키는 가르기 가운데 가장 나은 것</summary>
    /// <returns>(첫 영역 상자, 둘째 영역 상자), 없으면 null</returns>
    private static (double[] First, double[] Second)? FindLosslessCut(MutableRegion first, MutableRegion second, int width, int height, double separationMargin)
    {
        var candidates = new List<(double[] Score, double[] First, double[] Second)>();
        foreach (int axis in new[] { 0, 1 })
        {
            int low = axis, high = axis + 2;
            double firstAnchor = first.Centroid[axis], secondAnchor = second.Centroid[axis];
            if (Math.Abs(firstAnchor - secondAnchor) < 0.01) continue;
            bool firstIsLower = firstAnchor < secondAnchor;
            var lower = firstIsLower ? first.Bbox : second.Bbox;
            var upper = firstIsLower ? second.Bbox : first.Bbox;
            double overlapLow = Math.Max(lower[low], upper[low]);
            double overlapHigh = Math.Min(lower[high], upper[high]);
            if (overlapHigh <= overlapLow) continue;
            double halfMargin = separationMargin / 2;
            for (double coordinate = Math.Ceiling(overlapLow * 2) / 2; coordinate <= overlapHigh; coordinate += 0.5)
            {
                var proposedLower = (double[])lower.Clone();
                var proposedUpper = (double[])upper.Clone();
                proposedLower[high] = Math.Min(proposedLower[high], coordinate - halfMargin);
                proposedUpper[low] = Math.Max(proposedUpper[low], coordinate + halfMargin);
                if (proposedLower[high] <= proposedLower[low] || proposedUpper[high] <= proposedUpper[low] ||
                    Math.Min(firstAnchor, secondAnchor) >= proposedLower[high] || Math.Max(firstAnchor, secondAnchor) < proposedUpper[low])
                    continue;
                var proposedFirst = firstIsLower ? proposedLower : proposedUpper;
                var proposedSecond = firstIsLower ? proposedUpper : proposedLower;
                if (!AllProtectedPixelsRetained(first, second, proposedFirst, proposedSecond, width, height)) continue;
                double firstRetention = MaskRetention(first.SourceMasks, proposedFirst, width, height);
                double secondRetention = MaskRetention(second.SourceMasks, proposedSecond, width, height);
                double oldArea = BoxArea(first.Bbox) + BoxArea(second.Bbox);
                double newArea = BoxArea(proposedFirst) + BoxArea(proposedSecond);
                candidates.Add(([-Math.Min(firstRetention, secondRetention), Math.Max(0, oldArea - newArea), Math.Abs(coordinate - (firstAnchor + secondAnchor) / 2)],
                    proposedFirst, proposedSecond));
            }
        }
        if (candidates.Count == 0) return null;
        var best = candidates.Order(Comparer<(double[] Score, double[] First, double[] Second)>.Create((l, r) => CompareTuple(l.Score, r.Score))).First();
        return (best.First, best.Second);
    }

    /// <summary>두 영역의 보호 마스크 칸이 모두 새 상자 둘 가운데 하나 안에 드는지 (격자는 정사각으로 봄 — 원본 그대로)</summary>
    private static bool AllProtectedPixelsRetained(MutableRegion first, MutableRegion second, double[] firstBox, double[] secondBox, int width, int height)
    {
        var protectedMask = UnionMasks([first.ProtectedMask, second.ProtectedMask]);
        double maskWidth = KoharuPrep.JsRound(Math.Sqrt(protectedMask.Length));
        double maskHeight = protectedMask.Length / maskWidth;
        int columns = (int)maskWidth;
        for (int i = 0; i < protectedMask.Length; i++)
        {
            if (protectedMask[i] == 0) continue;
            double x = (i % columns + 0.5) * (width / maskWidth);
            double y = (i / columns + 0.5) * (height / maskHeight);
            if (!PointInBox(x, y, firstBox) && !PointInBox(x, y, secondBox)) return false;
        }
        return true;
    }

    /// <summary>마스크 칸 가운데 상자 안에 남는 비율 (격자는 정사각으로 봄 — 원본 그대로)</summary>
    private static double MaskRetention(List<byte[]> masks, double[] box, int width, int height)
    {
        var mask = UnionMasks(masks);
        double maskWidth = KoharuPrep.JsRound(Math.Sqrt(mask.Length));
        double maskHeight = mask.Length / maskWidth;
        int columns = (int)maskWidth;
        int total = 0, retained = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0) continue;
            total++;
            double x = (i % columns + 0.5) * (width / maskWidth);
            double y = (i / columns + 0.5) * (height / maskHeight);
            if (PointInBox(x, y, box)) retained++;
        }
        return (double)retained / Math.Max(1, total);
    }

    /// <summary>두 영역을 하나로 (상자 합집합, 신뢰도 큰 쪽, 무게중심은 넓이 가중)</summary>
    private static MutableRegion MergeRegions(MutableRegion first, MutableRegion second)
    {
        int area = first.MaskArea + second.MaskArea;
        return new MutableRegion
        {
            Kind = first.Kind,
            Bbox = UnionBoxes([first.Bbox, second.Bbox]),
            DetectorConfidence = Math.Max(first.DetectorConfidence, second.DetectorConfidence),
            SourceDetectionIds = [.. first.SourceDetectionIds, .. second.SourceDetectionIds],
            SourceMasks = [.. first.SourceMasks, .. second.SourceMasks],
            ProtectedMask = UnionMasks([first.ProtectedMask, second.ProtectedMask]),
            Centroid =
            [
                (first.Centroid[0] * first.MaskArea + second.Centroid[0] * second.MaskArea) / Math.Max(1, area),
                (first.Centroid[1] * first.MaskArea + second.Centroid[1] * second.MaskArea) / Math.Max(1, area),
            ],
            MaskArea = area,
            OwnershipKeys = first.OwnershipKeys.Concat(second.OwnershipKeys).Distinct().ToList(),
            RecognitionBboxes = [.. first.RecognitionBboxes, .. second.RecognitionBboxes],
        };
    }
}
