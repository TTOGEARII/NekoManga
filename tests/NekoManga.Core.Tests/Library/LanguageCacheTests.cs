using NekoManga.Core.Engine;
using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>LanguageCache — 작품마다 읽은 글자 수를 적어 두고, 쪽이 그대로일 때만 다시 씀. 캐시가 낡은 값을 주면 바뀐 작품이 옛 언어로 옮겨짐</summary>
public class LanguageCacheTests
{
    private static ArtistBook Book(string path, long length = 10, long ticks = 100) =>
        new(path, @"C:\작가", ArtistZone.Loose, @"C:\작가", [new BookPage("001.jpg", length, ticks), new BookPage("002.jpg", length + 1, ticks), new BookPage("003.jpg", length + 2, ticks)]);

    private static readonly ReadTally Tally = new(new LetterCounts(1, 20, 30, 4), 2, 1);

    [Fact]
    public void PutSaveLoad_GivesTheSameTallyBack()
    {
        using var t = new TempDir();
        var path = t.At("cache", "languages.json");
        var cache = LanguageCache.Load(path);
        cache.Put(Book(@"C:\작가\작품A"), [0, 2], Tally, 2);
        cache.Save();

        var again = LanguageCache.Load(path).Get(Book(@"C:\작가\작품A"), [0, 2]);

        Assert.Equal((Tally, 2), again);
    }

    [Fact]
    public void Get_PageChangedOrOtherPagesPicked_IsNull()
    {
        using var t = new TempDir();
        var cache = LanguageCache.Load(t.At("languages.json"));
        cache.Put(Book(@"C:\작가\작품A"), [0, 2], Tally, 2);

        Assert.Null(cache.Get(Book(@"C:\작가\작품A", length: 11), [0, 2]));   // 길이가 바뀜
        Assert.Null(cache.Get(Book(@"C:\작가\작품A", ticks: 101), [0, 2]));    // 수정 시각이 바뀜
        Assert.Null(cache.Get(Book(@"C:\작가\작품A"), [0, 1]));               // 뽑은 쪽이 다름
        Assert.Null(cache.Get(Book(@"C:\작가\작품B"), [0, 2]));               // 다른 작품
        Assert.NotNull(cache.Get(Book(@"c:\작가\작품a"), [0, 2]));            // 경로의 대소문자는 안 가림
    }

    [Fact]
    public void Load_BrokenOrMissingFile_IsAnEmptyCache()
    {
        using var t = new TempDir();
        File.WriteAllText(t.At("broken.json"), "{ 깨진");

        Assert.Null(LanguageCache.Load(t.At("broken.json")).Get(Book(@"C:\작가\작품A"), [0]));
        Assert.Null(LanguageCache.Load(t.At("없음", "languages.json")).Get(Book(@"C:\작가\작품A"), [0]));
    }

    [Fact]
    public void Load_EntryFromAnotherReadingVersion_IsNull()
    {
        // 읽는 법이 바뀌면(Version) 옛 줄은 안 맞음 — 서명에 판이 들어 있음
        using var t = new TempDir();
        var path = t.At("languages.json");
        var cache = LanguageCache.Load(path);
        cache.Put(Book(@"C:\작가\작품A"), [0], Tally, 1);
        cache.Save();
        var text = File.ReadAllText(path);
        var sig = System.Text.Json.JsonDocument.Parse(text).RootElement.EnumerateObject().Single().Value.GetProperty("Sig").GetString()!;
        File.WriteAllText(path, text.Replace(sig, new string('0', sig.Length)));

        Assert.Null(LanguageCache.Load(path).Get(Book(@"C:\작가\작품A"), [0]));
    }

    [Fact]
    public void Rename_MovesTheEntryToTheNewPath()
    {
        using var t = new TempDir();
        var cache = LanguageCache.Load(t.At("languages.json"));
        cache.Put(Book(@"C:\작가\작품A"), [0], Tally, 1);

        cache.Rename(@"C:\작가\작품A", @"C:\작가\미번역\일본어\작품A");

        Assert.Null(cache.Get(Book(@"C:\작가\작품A"), [0]));
        Assert.Equal((Tally, 1), cache.Get(Book(@"C:\작가\미번역\일본어\작품A"), [0]));
    }

    [Fact]
    public void Save_NothingChanged_DoesNotTouchTheFile()
    {
        using var t = new TempDir();
        var path = t.At("languages.json");
        var cache = LanguageCache.Load(path);
        cache.Put(Book(@"C:\작가\작품A"), [0], Tally, 1);
        cache.Save();
        var stamp = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, stamp.AddHours(-1));

        cache.Save();                          // 바뀐 것이 없음
        LanguageCache.Load(path).Save();       // 읽기만 한 캐시

        Assert.Equal(stamp.AddHours(-1), File.GetLastWriteTimeUtc(path));
    }
    [Fact]
    public void Load_FileHeldByAnotherProgram_DoesNotOverwriteItWhenSaving()
    {
        // 읽는 순간 쥐여 있던 캐시(동기화·백신)를 빈 것으로 읽고 저장하면 다른 작품의 읽은 결과가 다 사라짐 — 못 읽었으면 이번엔 안 씀
        using var t = new TempDir();
        var path = t.At("cache", "languages.json");
        var first = LanguageCache.Load(path);
        first.Put(Book(@"C:\작가\작품A"), [0, 2], Tally, 2);
        first.Save();

        LanguageCache held;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            held = LanguageCache.Load(path);
        held.Put(Book(@"C:\작가\작품B"), [0, 1], Tally, 2);
        held.Save();

        Assert.NotNull(LanguageCache.Load(path).Get(Book(@"C:\작가\작품A"), [0, 2]));
    }
}
