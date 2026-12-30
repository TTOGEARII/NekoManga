using System.Text.Json;

namespace NekoManga.Core.Library;

/// <summary>원고 쪽 파일의 내용 지문 캐시 (캐시 폴더의 sources.json)</summary>
/// <remarks>
/// 번역한 뒤 옮기거나 이름을 바꾼 작품은 결과의 주인 기록과 경로가 안 맞아 내용 지문(파일 전체의 SHA-256)으로 맞댐 — 찾을 때마다 모든 쪽을 다시 읽지 않게 적어 둠.
/// 파일의 길이·수정 시각이 같을 때만 옛 지문을 되씀. 경로가 맞는 작품은 지문을 안 내므로 여기에 안 들어옴
/// </remarks>
internal sealed class SourceHashes
{
    private sealed record Entry(long Length, long WriteTicks, string Hash);

    private readonly string _path;
    private readonly Func<string, string> _hash;
    private readonly Dictionary<string, Entry> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);
    private bool _changed;
    /// <summary>파일이 쥐여 있어 못 읽은 채로 시작함 (저장하면 남의 지문을 지우니 이번엔 안 씀)</summary>
    private bool _unread;

    private SourceHashes(string path, Func<string, string> hash) => (_path, _hash) = (path, hash);

    /// <summary>적어 둔 지문 수</summary>
    public int Count => _known.Count;

    /// <summary>캐시 파일을 읽음</summary>
    /// <param name="hash">파일의 지문을 내는 함수 (기본은 NekoResults.HashOf — 시험이 대신 줌)</param>
    /// <returns>캐시. 파일이 없거나 못 읽으면 빈 캐시 (지문을 다시 내면 됨 — 쥐여 있어 못 읽은 것이면 저장은 안 함)</returns>
    public static SourceHashes Load(string path, Func<string, string>? hash = null)
    {
        var cache = new SourceHashes(path, hash ?? NekoResults.HashOf);
        try
        {
            if (!File.Exists(path)) return cache;
            foreach (var (file, entry) in JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? [])
                if (entry is { Hash.Length: > 0 }) cache._known[file] = entry;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            cache._known.Clear();
            cache._unread = ex is IOException or UnauthorizedAccessException;
        }
        return cache;
    }

    /// <summary>입력: 원고 쪽 파일 / 반환: 내용 지문 (적어 둔 것이 있고 파일이 그대로면 그것). 못 읽으면 빈 글</summary>
    public string Of(string file)
    {
        long length, ticks;
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return "";
            (length, ticks) = (info.Length, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            return "";
        }
        _asked.Add(file);
        if (_known.TryGetValue(file, out var entry) && entry.Length == length && entry.WriteTicks == ticks) return entry.Hash;
        var hash = _hash(file);
        // 못 낸 지문은 안 적음 (다음에 다시 해 봄)
        if (hash.Length > 0)
        {
            _known[file] = new Entry(length, ticks, hash);
            _changed = true;
        }
        return hash;
    }

    /// <summary>바뀐 것이 있으면 파일에 씀 — root 아래인데 이번에 안 물은 지문은 버림 (없어진 작품·다시 경로가 맞게 된 작품)</summary>
    /// <param name="root">이번에 훑은 작가 폴더</param>
    public void Save(string root)
    {
        var stale = _known.Keys.Where(file => !_asked.Contains(file) && FolderPaths.IsUnder(file, root)).ToList();
        foreach (var file in stale) _known.Remove(file);
        if ((!_changed && stale.Count == 0) || _unread) return;
        ImgIo.WriteAllTextAtomic(_path, JsonSerializer.Serialize(_known));
        _changed = false;
    }
}
