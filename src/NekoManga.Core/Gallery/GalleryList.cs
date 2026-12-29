namespace NekoManga.Core.Gallery;

/// <summary>찾은 작품의 목록 — 새것부터 앞에서 조금씩 읽음 (한 번에 하나씩 부를 것)</summary>
/// <remarks>
/// 사이트의 목록은 이름·언어마다 파일 하나(최신순)라, 하나로 되는 찾기는 그 파일의 필요한 앞부분만 청함.
/// 언어 여럿은 전체 목록의 차례를 따라가며 언어 목록들에 든 것만 남김 — 언어 목록은 전체 목록의 부분이고 차례가 같아서, 같은 길이만큼 읽으면 놓치는 것이 없음.
/// 말이 여럿이거나 빼는 말이 있으면 그 목록들은 통째로 읽어 거름.
/// 낱말은 차례가 든 목록이 없어, 낱말로만 찾으면 그 낱말이 든 작품을 한 번에 다 거르고 번호가 큰 것부터 줌
/// </remarks>
public sealed class GalleryList
{
    /// <summary>보여 줄 작품이 안 나올 때 한 번에 더 넘겨 보는 쪽 수 (뺄 작품만 이어져도 요청이 쏟아지지 않게)</summary>
    internal const int MostPagesAtOnce = 4;
    /// <summary>걸러 읽을 때 한 번에 읽는 번호 수의 처음과 끝 (읽을 때마다 두 배)</summary>
    private const int FirstPart = 500, LargestPart = 50_000;

    private readonly GallerySite _site;
    private readonly string _language;                    // 거를 목록들의 언어 (사이트의 글, 여럿이면 all)
    private readonly Part? _order;                        // 차례를 정하는 목록 (낱말로만 찾으면 없음)
    private readonly List<Part> _languages = [];          // 이 가운데 하나에 들어야 함 (언어 여럿일 때 — 비면 안 봄)
    private readonly IReadOnlyList<string>? _wordLanguages;   // 낱말로만 찾을 때의 언어들 (null이면 전체)
    private readonly List<GalleryTerm> _with = [], _without = [];   // 통째로 읽어 거를 말들
    private readonly HashSet<int> _spoken = [];           // 지금까지 읽은 언어 목록들의 번호
    private int? _wordTotal;                             // 낱말로만 찾은 작품의 수
    private readonly IReadOnlyList<GalleryTerm> _wanted;  // 찾는 말들
    private volatile IReadOnlyList<GalleryHide> _hide = [];
    private List<HashSet<int>>? _withIds, _withoutIds;
    private readonly List<int> _found = [];               // 걸러 뒀지만 아직 안 돌려준 번호
    private readonly List<GalleryInfo> _works = [];       // 읽어 뒀지만 아직 안 돌려준 작품
    private int _size = FirstPart;
    private bool _ended;

    /// <summary>입력: 사이트·찾는 말·언어 이름들 (null이면 전체)</summary>
    internal GalleryList(GallerySite site, GalleryQuery query, IReadOnlyList<string>? languages)
    {
        (_site, _wanted) = (site, query.Terms);
        // 언어가 하나면 그 언어의 목록들만, 여럿이면 전체 목록 + 언어 목록들
        _language = languages is { Count: 1 } ? languages[0] : "all";   // loc:none
        _with.AddRange(query.Terms.Where(t => !t.Exclude));
        _without.AddRange(query.Terms.Where(t => t.Exclude));
        var first = _with.Find(t => t.Kind != GalleryTermKind.Word);
        if (first == null && _with.Count > 0) { _wordLanguages = languages; return; }
        if (first != null) _with.Remove(first);
        string PathOf(string of) => first?.ListPath(of) ?? NewWorks(of);
        _order = new Part(site, PathOf(_language));
        if (languages is { Count: > 1 }) _languages.AddRange(languages.Select(l => new Part(site, PathOf(l))));
    }

    /// <summary>입력: 언어 이름 / 반환: 그 언어의 모든 작품이 든 목록 파일의 길</summary>
    private static string NewWorks(string language) => $"index-{language}.nozomi";   // loc:none

    /// <summary>찾은 작품의 수 (첫 번호를 읽은 뒤에, 거르는 말이 없거나 낱말로만 찾을 때 앎)</summary>
    public int? Total => _order == null ? _wordTotal : _with.Count + _without.Count > 0 ? null
        : _languages.Count > 0 ? (_languages.All(p => p.Total != null) ? _languages.Sum(p => p.Total) : null) : _order.Total;

    /// <summary>숨길 태그들 (찾는 말에 든 것은 안 숨김) — 바꾸면 아직 안 돌려준 작품부터 먹음 (읽는 중에 바꿔도 됨)</summary>
    public IReadOnlyList<GalleryHide> Hide { get => _hide; set => _hide = [.. value.Where(h => !_wanted.Any(h.IsWantedBy))]; }

    /// <summary>숨길 태그 때문에 지금까지 뺀 작품 수</summary>
    public int Hidden { get; private set; }

    /// <summary>입력: 작품 / 반환: 숨길 태그 때문에 이 목록에 안 나오는 작품인지</summary>
    public bool Hides(GalleryInfo info) => _hide.Any(h => h.Hits(info));

    /// <summary>입력: 바라는 수 / 반환: 다음 작품 번호들 (끝에 닿았으면 모자라거나 빈 목록)</summary>
    public async Task<IReadOnlyList<int>> NextAsync(int count, CancellationToken ct)
    {
        while (_found.Count < count && !_ended)
        {
            // 거를 목록들을 통째로 읽음 (한 번만)
            _withIds ??= await WholeAsync(_with, ct).ConfigureAwait(false);
            _withoutIds ??= await WholeAsync(_without, ct).ConfigureAwait(false);
            // 다 붙어야 하는 말 가운데 목록이 없는 것이 있으면 찾은 것이 없음
            if (_withIds.Count < _with.Count) { _ended = true; break; }
            if (_order == null) { await FindWordsAsync(ct).ConfigureAwait(false); break; }

            // 하나로 되는 찾기는 바라는 만큼만, 거르는 찾기는 넉넉히 (점점 크게)
            bool plain = _languages.Count + _with.Count + _without.Count == 0;
            int size = plain ? count - _found.Count : _size;
            foreach (var part in _languages) _spoken.UnionWith(await part.NextAsync(size, ct).ConfigureAwait(false));
            var ids = await _order.NextAsync(size, ct).ConfigureAwait(false);
            if (!plain) _size = Math.Min(_size * 2, LargestPart);
            _ended = _order.Ended;
            _found.AddRange(ids.Where(id => (_languages.Count == 0 || _spoken.Contains(id)) && Passes(id)));
        }
        var next = _found.Take(count).ToList();
        _found.RemoveRange(0, next.Count);
        return next;
    }

    /// <summary>입력: 작품 번호 / 반환: 다 붙어야 하는 말이 다 붙고 빼는 말은 안 붙었는지</summary>
    private bool Passes(int id) => _withIds!.All(s => s.Contains(id)) && !_withoutIds!.Any(s => s.Contains(id));

    /// <summary>낱말로만 찾기: 낱말이 든 작품 가운데 고른 언어의 것을 한 번에 다 거름</summary>
    private async Task FindWordsAsync(CancellationToken ct)
    {
        foreach (var language in _wordLanguages ?? [])
            if (await _site.WholeListAsync(NewWorks(language), ct).ConfigureAwait(false) is { } ids) _spoken.UnionWith(ids);
        _found.AddRange(_withIds!.MinBy(s => s.Count)!.Where(id => (_wordLanguages == null || _spoken.Contains(id)) && Passes(id)).OrderDescending());
        _wordTotal = _found.Count;
        _ended = true;
    }

    /// <summary>다음 작품들을 정보까지 읽음 — 보여 줄 수 있고(GalleryInfo.Refusal) 숨길 태그가 없는 작품만</summary>
    /// <param name="count">바라는 수</param>
    /// <returns>작품들 (목록의 차례)과 목록이 끝났는지. 뺄 작품만 이어지면 몇 쪽 보고 모자란 채로 돌려줌</returns>
    /// <remarks>연결이 안 되면 던지고, 읽던 작품은 다음에 다시 나옴. 지워졌거나 정보의 꼴이 이상한 작품 하나는 건너뜀 (한 쪽이 전부 그러면 던짐 — 사이트가 바뀐 것)</remarks>
    public async Task<(IReadOnlyList<GalleryInfo> Works, bool Ended)> NextWorksAsync(int count, CancellationToken ct)
    {
        bool ended = false;
        Hidden += _works.RemoveAll(Hides);   // 읽어 둔 뒤에 숨기기로 한 것
        for (int page = 0; page < MostPagesAtOnce && _works.Count < count && !ended; page++)
        {
            var ids = await NextAsync(count, ct).ConfigureAwait(false);
            if (ids.Count == 0) { ended = true; break; }
            GalleryException? shape = null;
            try
            {
                var infos = await Task.WhenAll(ids.Select(async id =>
                {
                    try { return await _site.InfoAsync(id, ct).ConfigureAwait(false); }
                    catch (GalleryException ex) when (ex.Problem is GalleryProblem.NotFound or GalleryProblem.Format)
                    {
                        if (ex.Problem == GalleryProblem.Format) shape = ex;
                        return null;
                    }
                })).ConfigureAwait(false);
                if (shape != null && infos.All(i => i == null)) throw shape;
                var shown = infos.OfType<GalleryInfo>().Where(i => i.Refusal == GalleryRefusal.None).ToLookup(Hides);
                Hidden += shown[true].Count();
                _works.AddRange(shown[false]);
            }
            catch
            {
                _found.InsertRange(0, ids);
                // 읽어 둔 작품이 있으면 그것부터 돌려줌 (다음에 다시 해 보고 그때 알림)
                if (_works.Count == 0 || ct.IsCancellationRequested) throw;
                break;
            }
        }
        var works = _works.Take(count).ToList();
        _works.RemoveRange(0, works.Count);
        return (works, ended && _works.Count == 0);
    }

    /// <summary>말마다 그 말이 붙은 작품을 통째로 읽음 (없는 목록은 뺌)</summary>
    private async Task<List<HashSet<int>>> WholeAsync(List<GalleryTerm> terms, CancellationToken ct)
    {
        var lists = new List<HashSet<int>>();
        foreach (var term in terms)
        {
            var ids = term.Kind == GalleryTermKind.Word ? await _site.WordIdsAsync(term.Name, ct).ConfigureAwait(false) : await _site.WholeListAsync(term.ListPath(_language), ct).ConfigureAwait(false);
            if (ids != null) lists.Add(ids);
        }
        return lists;
    }

    /// <summary>목록 파일 하나를 앞에서부터 나눠 읽음 (못 읽으면 자리가 그대로라 다시 부르면 이어짐)</summary>
    private sealed class Part(GallerySite site, string path)
    {
        private int _at;

        /// <summary>목록 전체의 수 (한 번 읽은 뒤에 앎, 목록이 없으면 0)</summary>
        internal int? Total { get; private set; }
        /// <summary>끝까지 읽었는지</summary>
        internal bool Ended => Total is { } total && _at >= total;

        /// <summary>입력: 읽을 수 / 반환: 다음 번호들 (끝에 닿았으면 모자라거나 빈 목록)</summary>
        internal async Task<int[]> NextAsync(int count, CancellationToken ct)
        {
            if (Ended) return [];
            var (ids, total) = await site.ListPartAsync(path, _at, count, ct).ConfigureAwait(false);
            _at += ids.Length;
            Total = ids.Length == 0 ? _at : total;   // 빈 답이면 거기가 끝
            return ids;
        }
    }
}
