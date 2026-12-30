using NekoManga.Core.Engine;

namespace NekoManga.Core.Library;

/// <summary>쪽 지문의 캐시 (설정 폴더 옆 cache\pages.bin). 다음 실행은 바뀐 쪽만 다시 읽음</summary>
/// <remarks>
/// 쪽 파일의 이름·크기·수정 시각이 다 같을 때만 옛 지문을 되씀.
/// 파일이 깨졌거나 지문을 만드는 방식(PageHash.Signature)이 다르면 통째로 버림.
/// 여러 스레드가 같이 써도 됨
/// </remarks>
internal sealed class FingerprintCache
{
    private const uint Magic = 0x504F4B4E;   // "NKOP"
    private const int FormatVersion = 1;

    private sealed record Entry(long Length, long WriteTicks, PageHash Hash);

    private readonly string _path;
    private readonly Dictionary<string, Dictionary<string, Entry>> _books = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private int _changes, _saved;   // 바뀐 횟수와 마지막으로 쓴 때의 횟수 (다르면 쓸 것이 있음)
    /// <summary>파일이 쥐여 있어 못 읽은 채로 시작함 (저장하면 남의 지문을 지우니 이번엔 안 씀)</summary>
    private bool _unread;

    private FingerprintCache(string path) => _path = path;

    /// <summary>든 쪽 수</summary>
    public int Count
    {
        get { lock (_lock) return _books.Values.Sum(b => b.Count); }
    }

    /// <summary>캐시 파일을 읽음</summary>
    /// <returns>캐시. 파일이 없거나 깨졌거나 지문 방식이 다르면 빈 캐시 (쥐여 있어 못 읽은 것이면 빈 캐시로 돌되 저장은 안 함)</returns>
    public static FingerprintCache Load(string path)
    {
        var cache = new FingerprintCache(path);
        try
        {
            if (!File.Exists(path)) return cache;
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion || reader.ReadString() != PageHash.Signature) return cache;
            int books = reader.ReadInt32();
            for (int b = 0; b < books; b++)
            {
                var bookPath = reader.ReadString();
                int pages = reader.ReadInt32();
                var entries = new Dictionary<string, Entry>(pages, StringComparer.OrdinalIgnoreCase);
                for (int p = 0; p < pages; p++)
                {
                    var name = reader.ReadString();
                    long length = reader.ReadInt64(), ticks = reader.ReadInt64();
                    int width = reader.ReadInt32(), height = reader.ReadInt32();
                    ulong coarseH = reader.ReadUInt64(), coarseV = reader.ReadUInt64();
                    var bits = new ulong[PageHash.Words];
                    var mask = new ulong[PageHash.Words];
                    for (int w = 0; w < PageHash.Words; w++) bits[w] = reader.ReadUInt64();
                    for (int w = 0; w < PageHash.Words; w++) mask[w] = reader.ReadUInt64();
                    entries[name] = new Entry(length, ticks, new PageHash(bits, mask, coarseH, coarseV, width, height));
                }
                cache._books[bookPath] = entries;
            }
            return cache;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or OverflowException or OutOfMemoryException)
        {
            // 못 읽은 캐시는 없는 셈 침 (지문을 다시 뽑으면 됨). 잘린 파일은 깨진 것이라 덮어도 되지만 쥐여 있던 파일은 안 덮음
            return new FingerprintCache(path) { _unread = ex is UnauthorizedAccessException or (IOException and not EndOfStreamException) };
        }
    }

    /// <summary>쪽의 옛 지문을 찾음</summary>
    /// <returns>지문. 없거나 그 쪽의 크기·수정 시각이 달라졌으면 null</returns>
    public PageHash? Find(string bookPath, BookPage page)
    {
        lock (_lock)
            return _books.TryGetValue(bookPath, out var entries) && entries.TryGetValue(page.Name, out var e)
                   && e.Length == page.Length && e.WriteTicks == page.WriteTicks ? e.Hash : null;
    }

    /// <summary>작품의 지문들을 적어 둠 (그 작품의 옛 내용은 통째로 바뀜 → 없어진 쪽의 지문이 안 남음)</summary>
    /// <param name="bookPath">작품 폴더</param>
    /// <param name="pages">읽힌 쪽과 그 지문</param>
    public void Store(string bookPath, IReadOnlyList<(BookPage Page, PageHash Hash)> pages)
    {
        var entries = new Dictionary<string, Entry>(pages.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (page, hash) in pages) entries[page.Name] = new Entry(page.Length, page.WriteTicks, hash);
        lock (_lock)
        {
            // 쪽 목록이 그대로면(전부 캐시에서 찾은 작품) 바뀐 것으로 안 침
            bool same = _books.TryGetValue(bookPath, out var old) && old.Count == entries.Count
                        && entries.All(e => old.TryGetValue(e.Key, out var o) && o.Length == e.Value.Length && o.WriteTicks == e.Value.WriteTicks);
            if (same) return;
            _books[bookPath] = entries;
            _changes++;
        }
    }

    /// <summary>옮긴 작품의 지문을 새 자리로 옮겨 적음 (쪽 이름·크기·수정 시각은 그대로라 다시 안 뽑아도 됨)</summary>
    /// <param name="from">옮기기 전 작품 폴더</param>
    /// <param name="to">옮긴 뒤 작품 폴더</param>
    public void Rename(string from, string to)
    {
        lock (_lock)
        {
            // 같은 자리이거나 모르는 작품이면 그대로
            if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase) || !_books.Remove(from, out var entries)) return;
            _books[to] = entries;
            _changes++;
        }
    }

    /// <summary>옮긴 쪽 파일들의 지문을 새 자리·새 이름으로 옮겨 적음 (시리즈 합치기·풀기 — 쪽 이름이 바뀜)</summary>
    /// <param name="files">쪽마다 (옮기기 전 전체 경로, 옮긴 뒤 전체 경로)</param>
    /// <remarks>지문이 없는 쪽은 건너뜀. 쪽이 다 빠진 작품은 지움</remarks>
    public void MoveFiles(IEnumerable<(string From, string To)> files)
    {
        lock (_lock)
        {
            bool moved = false;
            foreach (var (from, to) in files)
            {
                var sourceBook = Path.GetDirectoryName(from)!;
                if (!_books.TryGetValue(sourceBook, out var source) || !source.Remove(Path.GetFileName(from), out var entry)) continue;   // 지문이 없는 쪽
                var targetBook = Path.GetDirectoryName(to)!;
                if (!_books.TryGetValue(targetBook, out var target)) _books[targetBook] = target = new(StringComparer.OrdinalIgnoreCase);
                target[Path.GetFileName(to)] = entry;
                if (source.Count == 0) _books.Remove(sourceBook);
                moved = true;
            }
            if (moved) _changes++;
        }
    }

    /// <summary>훑은 폴더 아래인데 이번에 안 보인 작품의 지문을 지움</summary>
    /// <param name="scannedRoots">이번에 훑은 라이브러리 폴더</param>
    /// <param name="seenBooks">이번에 찾은 작품 폴더 (대소문자 무시 집합)</param>
    /// <remarks>훑지 않은 폴더(꺼 둔 드라이브)의 지문은 남김</remarks>
    public void Prune(IEnumerable<string> scannedRoots, IReadOnlySet<string> seenBooks)
    {
        var roots = scannedRoots.Select(r => Path.TrimEndingDirectorySeparator(r)).ToList();
        lock (_lock)
        {
            var gone = _books.Keys.Where(book => !seenBooks.Contains(book) && roots.Any(r => IsUnder(book, r))).ToList();
            foreach (var book in gone) _books.Remove(book);
            if (gone.Count > 0) _changes++;
        }
    }

    /// <summary>바뀐 것이 있으면 파일에 씀 (임시 파일 뒤 교체)</summary>
    /// <returns>썼으면 true</returns>
    public bool Save()
    {
        byte[] bytes;
        int writing;
        lock (_lock)
        {
            if (_changes == _saved || _unread) return false;
            writing = _changes;
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write(PageHash.Signature);
                writer.Write(_books.Count);
                foreach (var (bookPath, entries) in _books)
                {
                    writer.Write(bookPath);
                    writer.Write(entries.Count);
                    foreach (var (name, e) in entries)
                    {
                        writer.Write(name);
                        writer.Write(e.Length);
                        writer.Write(e.WriteTicks);
                        writer.Write(e.Hash.Width);
                        writer.Write(e.Hash.Height);
                        writer.Write(e.Hash.CoarseH);
                        writer.Write(e.Hash.CoarseV);
                        foreach (var w in e.Hash.Bits) writer.Write(w);
                        foreach (var w in e.Hash.Mask) writer.Write(w);
                    }
                }
            }
            bytes = buffer.ToArray();
        }
        ImgIo.WriteAllBytesAtomic(_path, bytes);
        lock (_lock) _saved = writing;   // 못 썼으면(던짐) 다음 Save가 다시 씀
        return true;
    }

    /// <summary>path가 folder 자신이거나 그 아래인지</summary>
    private static bool IsUnder(string path, string folder) =>
        path.Length > folder.Length
            ? path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (folder.EndsWith(Path.DirectorySeparatorChar) || path[folder.Length] == Path.DirectorySeparatorChar)
            : string.Equals(path, folder, StringComparison.OrdinalIgnoreCase);
}
