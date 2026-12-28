namespace NekoManga.Core.Engine;

/// <summary>두 작품의 쪽을 맞댄 결과</summary>
/// <param name="Matched">짝이 된 쪽 수 (빈 쪽끼리의 짝 포함)</param>
/// <param name="Pictures">그 가운데 그림 쪽끼리의 짝 수</param>
/// <param name="Evidence">그림 쪽끼리의 짝 수 (함께 뚜렷한 자리가 넉넉한 짝만)</param>
/// <param name="DiffRate">그림 쪽 짝들의 거리 중앙값 (0 = 똑같음)</param>
/// <param name="NeighbourRate">짝의 이웃 쪽(상대 작품의 앞뒤 그림 쪽)과의 거리 중앙값. 견줄 이웃이 없으면 0</param>
/// <param name="Pairs">짝 (X의 쪽 번호, Y의 쪽 번호), 차례대로</param>
public sealed record PairMatch(int Matched, int Pictures, int Evidence, double DiffRate, double NeighbourRate, IReadOnlyList<(int X, int Y)> Pairs);

/// <summary>두 작품의 쪽을 차례대로 짝짓고 한쪽이 다른 쪽에 들어 있는지 판정</summary>
/// <remarks>
/// 차례를 지키는 가장 긴 짝짓기(LCS)라 끼어든 쪽(크레딧·광고)이 있어도 나머지가 맞고, 한 쪽은 한 번만 짝이 됨.
/// 쪽끼리 같다는 것만으로는 모자람 → 짝이 이웃 쪽보다 뚜렷이 더 닮았는지(대비)도 봄 (칸 틀이 같은 쪽·차분끼리는 아무 쪽과도 닮음)
/// </remarks>
public static class BookMatcher
{
    /// <summary>그림 쪽끼리의 짝이 이만큼은 있어야 포함으로 판정</summary>
    public const int MinEvidencePages = 3;
    /// <summary>짝의 거리가 이웃 쪽과의 거리의 이 배수 이하여야 함</summary>
    public const double ContrastFactor = 0.5;
    /// <summary>맞댈 수 있는 크기의 한도 (X의 쪽 수 × Y의 쪽 수)</summary>
    public const int MaxCells = 16_000_000;

    /// <summary>두 작품의 쪽을 차례대로 짝지음</summary>
    /// <param name="x">한 작품의 쪽 지문 (쪽 차례)</param>
    /// <param name="y">다른 작품의 쪽 지문</param>
    /// <returns>짝과 그 통계</returns>
    public static PairMatch Align(IReadOnlyList<PageHash> x, IReadOnlyList<PageHash> y)
    {
        int n = x.Count, m = y.Count;
        if (n == 0 || m == 0) return new PairMatch(0, 0, 0, 0, 0, []);
        if ((long)n * m > MaxCells) return new PairMatch(0, 0, 0, 0, 0, []);   // 너무 큰 짝은 판정 안 함 (표가 메모리를 넘침) → 둘 다 남음

        // 가장 긴 공통 부분열 (같은 그림인 쪽끼리만 짝)
        var same = new bool[n, m];
        var best = new int[n + 1, m + 1];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < m; j++)
            {
                same[i, j] = PageHash.Same(x[i], y[j]);
                best[i + 1, j + 1] = same[i, j] ? best[i, j] + 1 : Math.Max(best[i, j + 1], best[i + 1, j]);
            }

        // 뒤에서부터 짝을 되짚음
        var pairs = new List<(int X, int Y)>(best[n, m]);
        for (int i = n, j = m; i > 0 && j > 0;)
        {
            if (same[i - 1, j - 1] && best[i, j] == best[i - 1, j - 1] + 1) { pairs.Add((i - 1, j - 1)); i--; j--; }
            else if (best[i - 1, j] >= best[i, j - 1]) i--;
            else j--;
        }
        pairs.Reverse();

        // 그림 쪽 짝의 거리와, 그 짝의 이웃 그림 쪽과의 거리
        var pictures = Enumerable.Range(0, m).Where(j => !y[j].IsBlank).ToList();
        var distances = new List<double>();
        var neighbours = new List<double>();
        int evidence = 0, picturePairs = 0;
        foreach (var (i, j) in pairs)
        {
            if (x[i].IsBlank) continue;   // 빈 쪽끼리의 짝은 증거가 아님
            picturePairs++;
            if (PageHash.IsEvidence(x[i], y[j])) evidence++;
            distances.Add(PageHash.Distance(x[i], y[j]));
            int at = pictures.BinarySearch(j);
            if (at > 0) neighbours.Add(PageHash.Distance(x[i], y[pictures[at - 1]]));
            if (at >= 0 && at + 1 < pictures.Count) neighbours.Add(PageHash.Distance(x[i], y[pictures[at + 1]]));
        }
        return new PairMatch(pairs.Count, picturePairs, evidence, Median(distances), Median(neighbours), pairs);
    }

    /// <summary>X의 쪽이 Y 안에 (거의) 다 있는지</summary>
    /// <param name="match">X를 Y에 맞댄 결과</param>
    /// <param name="pagesOfX">X의 쪽 수</param>
    /// <param name="picturePagesOfX">X의 그림 쪽(빈 쪽이 아닌 쪽) 수</param>
    /// <param name="minSharedPercent">짝이 되어야 하는 쪽의 비율 (%)</param>
    /// <returns>짝이 넉넉하고(전체로도, 그림 쪽만으로도), 그림 쪽 증거가 있고, 짝이 이웃보다 뚜렷이 닮았으면 true</returns>
    /// <remarks>그림 쪽을 따로 보는 까닭: 빈 쪽끼리는 늘 짝이 돼서, 빈 쪽이 많으면 전체 비율만으로는 없는 그림 쪽이 가려짐</remarks>
    public static bool Contains(PairMatch match, int pagesOfX, int picturePagesOfX, int minSharedPercent) =>
        match.Matched >= Needed(pagesOfX, minSharedPercent)
        && match.Pictures >= Needed(picturePagesOfX, minSharedPercent)
        && match.Evidence >= MinEvidencePages
        && match.DiffRate <= ContrastFactor * match.NeighbourRate;

    /// <summary>쪽 수의 그 비율 (올림)</summary>
    private static int Needed(int pages, int percent) => (pages * percent + 99) / 100;

    /// <summary>X의 쪽마다 Y에서 가장 가까운 그림 쪽을 찾음 (진단용: 차례·문턱과 무관하게 거리만 잼)</summary>
    /// <returns>X의 쪽 차례대로 (Y의 쪽 번호, 거리). X의 쪽이 빈 쪽이거나 Y에 그림 쪽이 없으면 (-1, 1)</returns>
    public static IReadOnlyList<(int Y, double Distance)> Nearest(IReadOnlyList<PageHash> x, IReadOnlyList<PageHash> y)
    {
        var nearest = new (int Y, double Distance)[x.Count];
        for (int i = 0; i < x.Count; i++)
        {
            nearest[i] = (-1, 1);
            if (x[i].IsBlank) continue;
            for (int j = 0; j < y.Count; j++)
            {
                if (y[j].IsBlank) continue;
                double distance = PageHash.Distance(x[i], y[j]);
                if (nearest[i].Y < 0 || distance < nearest[i].Distance) nearest[i] = (j, distance);
            }
        }
        return nearest;
    }

    /// <summary>중앙값 (비었으면 0)</summary>
    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }
}
