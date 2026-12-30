using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Library;

/// <summary>작품마다 읽은 글자 수의 캐시 (설정 파일 옆 cache\languages.json — 지워도 됨, 다시 읽음)</summary>
/// <remarks>열쇠는 작품 경로, 맞는지는 읽은 쪽들의 이름·길이·수정 시각으로 봄. 읽는 법이 바뀌면 Version을 올려 통째로 버림. 못 읽거나 못 써도 작업은 감</remarks>
internal sealed class LanguageCache
{
    /// <summary>읽는 법의 판 (모델·블록 상한·뽑는 쪽 수, 쪽을 세는 문턱 PageLetters·TextLetters·HangulShare가 바뀌면 올림)</summary>
    internal const string Version = "nm1-hayai2.7-ctd-16b-bubble-4";   // loc:none

    private sealed record Entry(string Sig, int Hangul, int Kana, int Han, int Latin, int TextPages, int HangulPages, int Read);

    private readonly string _path;
    private readonly Dictionary<string, Entry> _entries;
    private bool _dirty;
    /// <summary>파일이 쥐여 있어 못 읽은 채로 시작함 (저장하면 남의 기록을 지우니 이번엔 안 씀)</summary>
    private bool _unread;

    private LanguageCache(string path, Dictionary<string, Entry> entries) => (_path, _entries) = (path, entries);

    /// <summary>캐시를 읽음 (없거나 깨졌으면 빈 캐시, 쥐여 있어 못 읽었으면 빈 캐시로 돌되 저장은 안 함)</summary>
    public static LanguageCache Load(string path)
    {
        bool unread = false;
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) is { } read)
                return new LanguageCache(path, new Dictionary<string, Entry>(read.Where(e => e.Value?.Sig != null), StringComparer.OrdinalIgnoreCase));
        }
        catch (JsonException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unread = true; }
        return new LanguageCache(path, new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase)) { _unread = unread };
    }

    /// <summary>그 작품의 그 쪽들을 읽어 둔 것 (없거나 쪽이 바뀌었으면 null)</summary>
    /// <returns>읽은 것과 그때 읽은 쪽 수 (일찍 멈췄으면 뽑은 쪽보다 적음)</returns>
    public (ReadTally Tally, int Read)? Get(ArtistBook book, IReadOnlyList<int> pages) =>
        _entries.TryGetValue(book.Path, out var e) && e.Sig == SigOf(book, pages)
            ? (new ReadTally(new LetterCounts(e.Hangul, e.Kana, e.Han, e.Latin), e.TextPages, e.HangulPages), e.Read) : null;

    /// <summary>읽은 것을 적어 둠 (못 읽은 쪽이 없을 때만 부름)</summary>
    public void Put(ArtistBook book, IReadOnlyList<int> pages, ReadTally tally, int read)
    {
        var letters = tally.Letters;
        _entries[book.Path] = new Entry(SigOf(book, pages), letters.Hangul, letters.Kana, letters.Han, letters.Latin, tally.TextPages, tally.HangulPages, read);
        _dirty = true;
    }

    /// <summary>옮긴 작품의 읽은 결과를 새 자리로 옮겨 적음 (쪽은 그대로라 다시 안 읽어도 됨)</summary>
    public void Rename(string from, string to)
    {
        if (!_entries.Remove(from, out var entry)) return;
        _entries[to] = entry;
        _dirty = true;
    }

    /// <summary>바뀐 것이 있으면 씀 (못 써도 던지지 않음 — 다음에 다시 읽을 뿐)</summary>
    public void Save()
    {
        if (!_dirty || _unread) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            ImgIo.WriteAllTextAtomic(_path, JsonSerializer.Serialize(_entries));
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>읽은 쪽들의 꼴 (이름·길이·수정 시각 + 읽는 법의 판)</summary>
    private static string SigOf(ArtistBook book, IReadOnlyList<int> pages)
    {
        var text = Version + "|" + string.Join(";", pages.Select(i => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{book.Pages[i].Name}:{book.Pages[i].Length}:{book.Pages[i].WriteTicks}")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }
}
