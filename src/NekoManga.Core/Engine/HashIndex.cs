namespace NekoManga.Core.Engine;

/// <summary>같은 쪽을 가진 작품 쌍을 추리는 색인 (모든 쌍을 맞대지 않으려고)</summary>
/// <remarks>
/// 쪽마다 거친 지문 둘(가로·세로)을 16비트 토막 여덟으로 나눠, 토막 값이 같은 쪽끼리만 "같은 그림인가"를 봄.
/// 토막은 쪽의 가로 띠 하나라 다른 띠의 글자·검열이 바뀌어도 그대로임.
/// 토막만 같고 그림은 다른 쪽은 세지 않음 (그것까지 세면 큰 라이브러리에서 쌍의 몇 %가 후보가 됨).
/// 추리기만 함 — 같은 작품인지는 BookMatcher가 정함
/// </remarks>
public sealed class HashIndex
{
    /// <summary>한 토막 값에 이보다 많은 작품이 몰리면 그 값으로는 안 추림 (여러 작품에 똑같이 든 크레딧 쪽)</summary>
    public const int BucketCap = 200;
    /// <summary>작은 쪽의 그림 쪽이 이보다 적으면 한 쪽만 겹쳐도 후보 (아니면 두 쪽)</summary>
    public const int SmallBookPages = 10;

    private readonly Dictionary<int, List<Entry>> _buckets = [];
    private readonly Dictionary<int, int> _pageCount = [];

    /// <summary>색인의 한 줄: 어느 작품의 몇째 쪽과 그 지문</summary>
    private readonly record struct Entry(int Book, int Page, PageHash Hash);

    /// <summary>작품의 쪽 하나를 색인에 넣음 (빈 쪽은 안 넣음)</summary>
    /// <param name="book">작품 번호</param>
    /// <param name="page">쪽 지문</param>
    public void Add(int book, PageHash page)
    {
        int number = _pageCount.GetValueOrDefault(book);
        _pageCount[book] = number + 1;
        if (page.IsBlank) return;
        foreach (int key in Keys(page))
        {
            if (!_buckets.TryGetValue(key, out var entries)) _buckets[key] = entries = [];
            entries.Add(new Entry(book, number, page));
        }
    }

    /// <summary>지문의 색인 열쇠들 (토막 번호 &lt;&lt; 16 | 토막 값, 값이 0인 토막은 뺌)</summary>
    /// <remarks>값이 0인 토막은 여백뿐인 띠라 어느 쪽에나 있음</remarks>
    public static IEnumerable<int> Keys(PageHash page)
    {
        for (int band = 0; band < 4; band++)
        {
            int h = (int)(page.CoarseH >> (band * 16) & 0xFFFF), v = (int)(page.CoarseV >> (band * 16) & 0xFFFF);
            if (h != 0) yield return band << 16 | h;
            if (v != 0) yield return (band + 4) << 16 | v;
        }
    }

    /// <summary>맞대 볼 작품 쌍을 고름</summary>
    /// <param name="picturePagesOf">작품 번호 → 그 작품의 그림 쪽 수</param>
    /// <returns>후보 쌍 (A &lt; B, 한 번씩, 차례대로)</returns>
    public IReadOnlyList<(int A, int B)> Candidates(Func<int, int> picturePagesOf)
    {
        // (작품 → 상대 작품) 마다 상대에 같은 그림이 있는 제 쪽들을 모음
        var hits = new Dictionary<(int From, int To), HashSet<int>>();
        var books = new HashSet<int>();
        foreach (var entries in _buckets.Values)
        {
            if (entries.Count < 2) continue;
            books.Clear();
            foreach (var entry in entries) books.Add(entry.Book);
            if (books.Count < 2 || books.Count > BucketCap) continue;   // 한 작품뿐이거나 너무 흔한 쪽
            for (int i = 0; i < entries.Count; i++)
                for (int j = i + 1; j < entries.Count; j++)
                {
                    Entry a = entries[i], b = entries[j];
                    if (a.Book == b.Book || !PageHash.Same(a.Hash, b.Hash)) continue;   // 토막만 같은 다른 그림은 안 셈
                    Hit(a.Book, b.Book, a.Page);
                    Hit(b.Book, a.Book, b.Page);
                }
        }

        var pairs = new SortedSet<(int A, int B)>();
        foreach (var ((from, to), pages) in hits)
        {
            int needed = Math.Min(picturePagesOf(from), picturePagesOf(to)) < SmallBookPages ? 1 : 2;
            if (pages.Count >= needed) pairs.Add(from < to ? (from, to) : (to, from));
        }
        return [.. pairs];

        void Hit(int from, int to, int page)
        {
            if (!hits.TryGetValue((from, to), out var pages)) hits[(from, to)] = pages = [];
            pages.Add(page);
        }
    }
}
