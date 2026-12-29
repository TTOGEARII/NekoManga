using System.Collections.Concurrent;
using System.Text.Json;
using NekoManga.Core.Library;

namespace NekoManga.Core.Gallery;

/// <summary>받는 중인 작품의 기록 (받던 자리 옆의 &lt;번호&gt;.json — 다 받으면 지워 작품 폴더에는 쪽만 남음)</summary>
/// <param name="Id">작품 번호</param>
/// <param name="Title">제목</param>
/// <param name="Language">언어 이름 (사이트의 글)</param>
/// <param name="Pages">쪽마다의 해시 (차례대로 — 이어 받을 때 사이트의 쪽이 바뀌었는지 봄)</param>
/// <param name="Translate">받은 뒤 번역할 작품인지</param>
/// <param name="AddedAt">줄에 넣은 때 (ISO 8601)</param>
public sealed record GalleryRecord(int Id, string Title, string Language, IReadOnlyList<string> Pages, bool Translate, string AddedAt)
{
    /// <summary>기록 파일의 확장자 (받던 자리의 이름 뒤에 붙음)</summary>
    internal const string Extension = ".json";   // loc:none

    /// <summary>기록을 읽어 고쳐 쓰는 동안 잡는 자물쇠 (받는 쪽과 '번역' 표시를 다는 쪽이 같은 기록을 고침)</summary>
    internal static readonly object Gate = new();

    /// <summary>입력: 작품·번역할지·지금 / 반환: 받기 시작하는 작품의 기록</summary>
    internal static GalleryRecord Of(GalleryInfo info, bool translate, DateTime now) =>
        new(info.Id, info.Title, info.Language, [.. info.Pages.Select(p => p.Hash)], translate, now.ToString("o"));

    /// <summary>입력: 받던 자리 / 반환: 그 기록 (없거나 깨졌으면 null — 고치지도 지우지도 않음)</summary>
    /// <exception cref="IOException">다른 프로그램이 쥐고 있음 (없는 셈 치면 받아 둔 쪽을 버리게 됨)</exception>
    internal static GalleryRecord? Read(string work)
    {
        if (!File.Exists(work + Extension)) return null;
        string json = "";
        BookMover.Retrying(() => json = File.ReadAllText(work + Extension));
        try
        {
            return JsonSerializer.Deserialize<GalleryRecord>(json, GalleryStore.JsonOpts)
                is { Id: > 0, Title: not null, Language: not null, Pages: not null, AddedAt: not null } record ? record : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return null; }
    }

    /// <summary>입력: 받던 자리 / 기능: 그 옆에 기록을 씀 (임시 파일 뒤 교체, 못 쓰면 던짐)</summary>
    internal void Write(string work) => ImgIo.WriteAllTextAtomic(work + Extension, JsonSerializer.Serialize(this, GalleryStore.JsonOpts));
}

/// <summary>받는 폴더에 있는 작품 하나</summary>
/// <param name="Id">작품 번호</param>
/// <param name="Path">지금 있는 폴더 (받다 만 작품이면 받던 자리)</param>
/// <param name="Artist">작가 폴더</param>
/// <param name="Complete">다 받아 제자리에 있는지</param>
/// <param name="PagesDone">받은 쪽 수</param>
/// <param name="PageNames">쪽 파일의 이름들 (차례대로 — 받다 만 작품이면 앞으로 받을 쪽까지)</param>
/// <param name="Translated">번역이 끝났는지</param>
/// <param name="Title">제목 (다 받은 작품은 폴더 이름에서 읽은 것일 수 있음)</param>
/// <param name="Language">언어 이름 (사이트의 글 — 폴더에는 안 적으니 모르면 빈 글)</param>
/// <param name="Translate">받은 뒤 번역할 작품인지 (번역 줄이 한 번 돌고 나면 꺼짐)</param>
/// <param name="AddedAt">줄에 넣은 때 (ISO 8601, 모르면 빈 글)</param>
public sealed record GalleryHeld(int Id, string Path, string Artist, bool Complete, int PagesDone, IReadOnlyList<string> PageNames, bool Translated, string Title, string Language, bool Translate, string AddedAt)
{
    /// <summary>전체 쪽 수</summary>
    public int PagesTotal => PageNames.Count;

    /// <summary>아직 할 일이 남았는지 (다 못 받았거나, 받아 놓고 번역을 안 돌렸음)</summary>
    public bool Unfinished => !Complete || (Translate && !Translated);

    /// <summary>입력: 받던 자리·그 기록 / 반환: 받다 만 작품</summary>
    internal static GalleryHeld Halfway(string work, GalleryRecord record) => new(record.Id, work, GalleryReceiver.ArtistOf(work), false,
        GalleryReceiver.PagesIn(work).Count(n => n <= record.Pages.Count), GalleryNames.PageFiles(record.Pages.Count), false, record.Title, record.Language, record.Translate, record.AddedAt);
}

/// <summary>받은 작품들 — 받는 폴더를 훑어 앎 (작품 폴더 이름 끝의 번호, 받다 만 것은 받던 자리 옆의 기록)</summary>
/// <remarks>받는 폴더의 작품에는 기록 파일을 안 남김 (사용자 결정) — 받아 놓고 번역이 남은 작품만 앱의 설정 폴더에 적음</remarks>
public sealed class GalleryStore
{
    /// <summary>기록 파일의 꼴</summary>
    internal static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>받아 놓고 번역이 남은 작품 하나 (폴더만으로는 모르는 것까지)</summary>
    private sealed record Waiting(int Id, string Title, string Language, string AddedAt);

    private readonly ConcurrentDictionary<int, GalleryHeld> _held = new();
    private readonly string _toTranslate;

    private GalleryStore(string toTranslate) => _toTranslate = toTranslate;

    /// <summary>받는 폴더를 훑음 (다 받은 작품이 남긴 받던 기록만 치우고, 그 밖에는 아무것도 쓰지도 만들지도 않음)</summary>
    /// <param name="root">받는 폴더 (없으면 빈 것)</param>
    /// <param name="toTranslate">번역이 남은 작품의 목록 파일 (받는 폴더 밖 — 받는 폴더를 바꿔 써도 하나)</param>
    /// <remarks>작가 폴더의 훑기(BookScanner)를 그대로 써서, 작가 폴더 창이나 사용자가 다른 자리로 옮긴 작품도 찾음. 못 읽는 폴더는 건너뜀</remarks>
    public static GalleryStore Load(string root, string toTranslate, CancellationToken ct = default)
    {
        var store = new GalleryStore(toTranslate);
        List<DirectoryInfo> artists;
        try { artists = Directory.Exists(root) ? [.. new DirectoryInfo(root).EnumerateDirectories().Where(BookScanner.Enters)] : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return store; }
        var waiting = (store.ReadList() ?? []).ToLookup(w => w.Id);
        var halfway = new List<GalleryHeld>();
        foreach (var artist in artists)
        {
            ct.ThrowIfCancellationRequested();
            halfway.AddRange(HalfwayIn(artist.FullName));
            foreach (var held in ReceivedIn(artist.FullName, ct))
                store._held.TryAdd(held.Id, waiting[held.Id].FirstOrDefault() is { } w ? held with { Title = w.Title, Language = w.Language, Translate = true, AddedAt = w.AddedAt } : held);
        }
        foreach (var held in halfway)
        {
            // 같은 번호가 둘이면 다 받은 것이 맞음
            var known = store._held.GetOrAdd(held.Id, held);
            if (!known.Complete || Directory.Exists(held.Path)) continue;
            // 제자리로 옮긴 바로 뒤에 앱이 죽었거나 목록에 못 적어 남은 기록 — 번역할 작품이었으면 목록으로 옮겨 적은 뒤에 치움
            if (held.Translate && !known.Translate)
            {
                store.Put(known with { Title = held.Title, Language = held.Language, AddedAt = held.AddedAt });
                if (!store.Mark(held.Id, translate: true)) continue;
            }
            GalleryReceiver.ForgetRecord(held.Path);
        }
        return store;
    }

    /// <summary>입력: 작품 번호 / 반환: 받았거나 받다 만 작품 (없으면 null)</summary>
    public GalleryHeld? Of(int id) => _held.GetValueOrDefault(id);

    /// <summary>할 일이 남은 작품들 (줄에 먼저 넣은 것부터)</summary>
    public IReadOnlyList<GalleryHeld> Unfinished =>
        [.. _held.Values.Where(h => h.Unfinished).OrderBy(h => h.AddedAt, StringComparer.Ordinal).ThenBy(h => h.Id)];

    /// <summary>작품의 지금 상태를 바꿔 적음 (받기·번역이 끝날 때)</summary>
    internal void Put(GalleryHeld held) => _held[held.Id] = held;

    /// <summary>작품을 뺌 (받다 만 것을 버렸을 때)</summary>
    internal void Remove(int id) => _held.TryRemove(id, out _);

    /// <summary>입력: 작품 번호·번역할지 / 기능: '번역할 작품' 표시를 바꾸고 파일에 씀 — 받는 중이면 그 기록에, 다 받았으면 목록에</summary>
    /// <returns>적었으면 true (못 쓰면 false — 이번 실행 동안만 바뀜)</returns>
    internal bool Mark(int id, bool translate)
    {
        if (Of(id) is not { } held) return true;
        Put(held with { Translate = translate });
        try
        {
            if (held.Complete) return Remember(held, translate);
            lock (GalleryRecord.Gate)
                if (GalleryRecord.Read(held.Path) is { } record && record.Translate != translate) (record with { Translate = translate }).Write(held.Path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>번역이 남은 작품의 목록에 넣거나 뺌 (다른 받는 폴더의 작품은 그대로 둠)</summary>
    /// <returns>적었으면 true (잠겨서 못 읽었으면 false — 적힌 것을 잃지 않게 안 씀)</returns>
    private bool Remember(GalleryHeld held, bool translate)
    {
        if (ReadList() is not { } list) return false;
        if (list.RemoveAll(w => w.Id == held.Id) > 0 == translate) return true;
        if (translate) list.Add(new Waiting(held.Id, held.Title, held.Language, held.AddedAt));
        ImgIo.WriteAllTextAtomic(_toTranslate, JsonSerializer.Serialize(list, JsonOpts));
        return true;
    }

    /// <summary>반환: 번역이 남은 작품의 목록 (없거나 깨졌으면 빈 것, 못 읽으면 null)</summary>
    private List<Waiting>? ReadList()
    {
        try
        {
            if (!File.Exists(_toTranslate)) return [];
            return [.. (JsonSerializer.Deserialize<List<Waiting?>>(File.ReadAllText(_toTranslate), JsonOpts) ?? []).OfType<Waiting>()
                .Where(w => w is { Id: > 0, Title: not null, Language: not null, AddedAt: not null })];
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>입력: 작가 폴더 / 반환: 받다 만 작품들 (기록이 쥐여 있는 작품은 이번 훑기에서만 빠짐)</summary>
    private static List<GalleryHeld> HalfwayIn(string artist)
    {
        var found = new List<GalleryHeld>();
        try
        {
            var incoming = GalleryReceiver.IncomingOf(artist);
            if (!Directory.Exists(incoming)) return found;
            foreach (var file in Directory.GetFiles(incoming, "*" + GalleryRecord.Extension))
            {
                string work = file[..^GalleryRecord.Extension.Length];
                try { if (GalleryRecord.Read(work) is { } record) found.Add(GalleryHeld.Halfway(work, record)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return found;
    }

    /// <summary>입력: 작가 폴더 / 반환: 이름 끝에 번호가 있는 작품들과 번역이 끝났는지</summary>
    private static IEnumerable<GalleryHeld> ReceivedIn(string artist, CancellationToken ct)
    {
        var scan = BookScanner.Scan(artist, ct);
        var works = scan.Books.Where(b => GalleryNames.IdOf(b.Name) > 0).ToList();
        if (works.Count == 0) yield break;
        var translated = TranslatedIn(scan, works, artist, ct);
        foreach (var book in works)
            yield return new GalleryHeld(GalleryNames.IdOf(book.Name), book.Path, artist, true, book.Pages.Count, [.. book.Pages.Select(p => p.Name)], translated.Contains(book.Path),
                GalleryNames.TitleOf(book.Name), "", false, "");
    }

    /// <summary>입력: 작가 폴더를 훑은 것·볼 작품들 / 반환: 번역이 끝난 작품 폴더들 (작가 폴더 창과 같은 판정 — 결과가 작품 안에 있는 것만, 파일의 지문은 안 냄)</summary>
    internal static HashSet<string> TranslatedIn(ScanResult scan, IReadOnlyList<ArtistBook> books, string artist, CancellationToken ct = default)
    {
        var log = QueueLog.Load(artist);
        var done = books.Where(log.IsDone).Select(b => b.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 번역 줄의 기록으로 못 가린 작품만 결과 폴더를 읽음 (쪽마다 주인 기록이 하나라 작품이 많으면 느림)
        var unknown = books.Where(b => !done.Contains(b.Path) && !log.IsUnfinished(b)).Select(b => b.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = scan.ResultFolders.Where(r => unknown.Contains(Path.GetDirectoryName(r)!)).ToList();
        done.UnionWith(TranslatedBooks.Find(scan with { ResultFolders = results }, ct, _ => "").Where(unknown.Contains));
        return done;
    }
}
