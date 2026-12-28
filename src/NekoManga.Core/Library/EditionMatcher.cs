using NekoManga.Core.Engine;

namespace NekoManga.Core.Library;

/// <summary>번역된 판·같은 작품의 판정에 넣는 작품 하나</summary>
/// <param name="Path">작품 폴더</param>
/// <param name="Language">읽은 언어</param>
/// <param name="Sure">언어가 확실한지</param>
/// <param name="Uncensored">무검열 표시가 있는지 (자리·이름의 낱말)</param>
/// <param name="Translated">NekoManga 번역이 끝난 작품인지</param>
/// <param name="Pages">쪽 지문 (쪽 차례, 못 읽은 쪽은 null)</param>
/// <param name="Queued">번역 줄에 들어갈 수 있는 작품인지 (완료 자리의 작품·번역 줄이 받는 쪽이 없는 작품은 아님)</param>
internal sealed record EditionBook(string Path, BookLanguage Language, bool Sure, bool Uncensored, bool Translated, IReadOnlyList<PageHash?> Pages, bool Queued = true);

/// <summary>쪽 지문으로 '번역된 판이 있는 미번역본'과 '같은 원고의 미번역본 여러 벌'을 가림 (순수 — 파일을 안 봄)</summary>
/// <remarks>
/// 번역된 판 = 확실한 한국어 작품이거나 NekoManga 번역이 끝난 작품. 미번역본 = 확실한 일본어·중국어 작품(번역이 안 끝난 것).
/// 못 맞추면 꼬리표를 안 붙임 (번역이 한 번 더 도는 쪽 — 번역이 빠지는 쪽이 아님)
/// </remarks>
internal static class EditionMatcher
{
    /// <summary>같은 쪽의 비율 기본값 (%) — NekoOrganize의 기본값</summary>
    internal const int SharedPercent = 90;

    /// <summary>이름에 들어 있으면 무검열로 보는 낱말 (NekoOrganize의 이름 낱말 기본값)</summary>
    private static readonly string[] UncensoredWords = ["무검열", "무수정", "노모자이크", "uncensored", "decensored", "無修正"];   // loc:none

    /// <summary>입력: 읽은 언어·확실 여부·번역이 끝났는지 / 반환: 판정에 드는 작품인지 (지문을 뽑을 작품)</summary>
    internal static bool Takes(BookLanguage language, bool sure, bool translated) =>
        translated || (sure && language is BookLanguage.Korean or BookLanguage.Japanese or BookLanguage.Chinese);

    /// <summary>입력: 작품 / 반환: 무검열 표시가 있는지 (무검열 자리이거나 작가 폴더 아래 경로에 무검열 낱말이 듦)</summary>
    internal static bool IsUncensored(ArtistBook book) =>
        book.Zone == ArtistZone.Uncensored
        || UncensoredWords.Any(word => System.IO.Path.GetRelativePath(book.Artist, book.Path).Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>작품마다의 꼬리표를 정함</summary>
    /// <param name="books">판정에 넣을 작품들</param>
    /// <param name="minSharedPercent">'들어 있다'고 보는 같은 쪽의 비율 (%)</param>
    /// <returns>작품 폴더 → 꼬리표 (꼬리표가 없는 작품은 안 듦)</returns>
    internal static Dictionary<string, EditionNote> Match(IReadOnlyList<EditionBook> books, int minSharedPercent = SharedPercent)
    {
        var notes = new Dictionary<string, EditionNote>(StringComparer.OrdinalIgnoreCase);
        foreach (var book in books.Where(b => b.Translated)) notes[book.Path] = new EditionNote(EditionKind.Translated, null);

        // 견줄 수 있는 작품만 (못 읽은 쪽이 없고 그림 쪽이 넉넉함)
        var able = Enumerable.Range(0, books.Count).Where(i => Comparable(books[i])).ToList();
        var editions = able.Where(i => IsEdition(books[i])).ToList();
        var raws = able.Where(i => IsRaw(books[i])).ToList();
        if (raws.Count == 0 || (editions.Count == 0 && raws.Count < 2)) return notes;

        // 같은 쪽을 가진 쌍만 맞댐
        var index = new HashIndex();
        foreach (int i in editions.Concat(raws))
            foreach (var page in books[i].Pages) index.Add(i, page!);
        var candidates = index.Candidates(i => Pictures(books[i])).ToHashSet();
        var inside = new Dictionary<(int, int), bool>();

        // x의 쪽이 y 안에 (거의) 다 있는지
        bool Inside(int x, int y)
        {
            if (!candidates.Contains(x < y ? (x, y) : (y, x))) return false;
            if (inside.TryGetValue((x, y), out bool known)) return known;
            var hashes = books[x].Pages;
            var match = BookMatcher.Align([.. hashes.Select(p => p!)], [.. books[y].Pages.Select(p => p!)]);
            return inside[(x, y)] = BookMatcher.Contains(match, hashes.Count, Pictures(books[x]), minSharedPercent);
        }

        // 번역된 판 안에 든 미번역본 (한국어판을 먼저 대고, 그다음 이름 차례)
        var editionOrder = editions.OrderBy(i => books[i].Language == BookLanguage.Korean ? 0 : 1).ThenBy(i => books[i].Path, Comparer<string>.Create(BookScanner.ByFolderNames)).ToList();
        foreach (int raw in raws)
        {
            // 무검열 표시의 미번역본은 무검열 표시가 없는(검열된) 번역본 때문에 건너뛰지 않음 — 번역해야 무검열 번역본이 생김
            int found = editionOrder.FindIndex(e => (!books[raw].Uncensored || books[e].Uncensored) && Inside(raw, e));
            if (found >= 0) notes[books[raw].Path] = new EditionNote(EditionKind.HasTranslation, books[editionOrder[found]].Path);
        }

        // 남은 미번역본끼리: 앞선 것부터 훑으며, 이미 남긴(번역할) 판 안에 들어 있으면 건너뜀
        var kept = new List<int>();
        foreach (int raw in raws.Where(i => !notes.ContainsKey(books[i].Path)).OrderBy(i => i, Comparer<int>.Create((a, b) => Lead(books[a], books[b]))))
        {
            int reason = kept.FindIndex(k => Inside(raw, k));
            if (reason >= 0) notes[books[raw].Path] = new EditionNote(EditionKind.SameWork, books[kept[reason]].Path);
            else kept.Add(raw);
        }
        return notes;
    }

    /// <summary>번역된 판인지 (확실한 한국어이거나 번역이 끝남)</summary>
    private static bool IsEdition(EditionBook b) => b.Translated || (b.Sure && b.Language == BookLanguage.Korean);

    /// <summary>미번역본인지 (확실한 일본어·중국어이고 번역이 안 끝났고 번역 줄에 들어갈 수 있음)</summary>
    /// <remarks>번역 줄에 안 드는 작품(완료 자리)은 '같은 작품'의 근거가 못 됨 — 그것 때문에 다른 벌을 건너뛰면 그 작품은 영영 번역이 안 됨</remarks>
    private static bool IsRaw(EditionBook b) => b.Queued && !b.Translated && b.Sure && b.Language is BookLanguage.Japanese or BookLanguage.Chinese;

    /// <summary>견줄 수 있는 작품인지 (못 읽은 쪽이 없고 그림 쪽이 맞춤의 증거 수만큼은 있음)</summary>
    private static bool Comparable(EditionBook b) => b.Pages.All(p => p != null) && Pictures(b) >= BookMatcher.MinEvidencePages;

    /// <summary>그림 쪽(빈 쪽이 아닌 쪽) 수</summary>
    private static int Pictures(EditionBook b) => b.Pages.Count(p => p is { IsBlank: false });

    /// <summary>그림 크기의 대푯값 (쪽 넓이의 중앙값)</summary>
    private static long Size(EditionBook b)
    {
        var areas = b.Pages.Where(p => p != null).Select(p => (long)p!.Width * p.Height).Order().ToList();
        return areas.Count == 0 ? 0 : areas[areas.Count / 2];
    }

    /// <summary>두 미번역본 가운데 앞선(남길) 것: 무검열 표시 → 일본어 → 쪽이 많음 → 그림이 큼 → 이름 차례</summary>
    /// <returns>a가 앞서면 음수</returns>
    private static int Lead(EditionBook a, EditionBook b)
    {
        if (a.Uncensored != b.Uncensored) return a.Uncensored ? -1 : 1;
        bool ja = a.Language == BookLanguage.Japanese, jb = b.Language == BookLanguage.Japanese;
        if (ja != jb) return ja ? -1 : 1;
        if (a.Pages.Count != b.Pages.Count) return b.Pages.Count.CompareTo(a.Pages.Count);
        long sa = Size(a), sb = Size(b);
        if (sa != sb) return sb.CompareTo(sa);
        return BookScanner.ByFolderNames(a.Path, b.Path);
    }
}
