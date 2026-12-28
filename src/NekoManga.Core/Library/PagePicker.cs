namespace NekoManga.Core.Library;

/// <summary>작품에서 글을 읽을 쪽을 고름</summary>
public static class PagePicker
{
    /// <summary>표지·후기 쪽(앞뒤 10%)을 피해 고르게 퍼진 쪽 번호</summary>
    /// <param name="pageCount">작품의 쪽 수</param>
    /// <param name="want">읽을 쪽 수</param>
    /// <returns>쪽 번호 (0부터, 차례대로). 쪽이 want 이하면 전부</returns>
    public static IReadOnlyList<int> Spread(int pageCount, int want)
    {
        if (pageCount <= want) return [.. Enumerable.Range(0, pageCount)];
        // 앞뒤를 빼되 뺀 뒤에도 want쪽은 남김
        int skip = Math.Min(Math.Max(1, pageCount / 10), (pageCount - want) / 2);
        int first = skip, last = pageCount - 1 - skip;
        return [.. Enumerable.Range(0, want).Select(i => first + (int)Math.Round((double)i * (last - first) / (want - 1))).Distinct()];
    }

    /// <summary>뽑은 쪽을 읽는 차례: 서로 먼 쪽부터 (앞의 두 쪽만 읽고 멈춰도 한쪽에 안 몰림)</summary>
    /// <param name="count">뽑은 쪽 수</param>
    /// <returns>0..count-1을 한 번씩 (0, 가운데, 1/4, 3/4 … 차례)</returns>
    public static IReadOnlyList<int> ReadOrder(int count)
    {
        int bits = 0;
        while ((1 << bits) < count) bits++;
        // 번호의 비트를 뒤집은 값의 차례 = 절반씩 갈라 가는 차례
        int Reversed(int i) => Enumerable.Range(0, bits).Aggregate(0, (acc, b) => acc | (((i >> b) & 1) << (bits - 1 - b)));
        return [.. Enumerable.Range(0, count).OrderBy(Reversed)];
    }
}
