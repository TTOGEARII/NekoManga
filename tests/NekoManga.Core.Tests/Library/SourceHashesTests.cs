using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>SourceHashes — 원고 쪽 파일의 내용 지문 캐시. 낡은 지문을 되쓰면 바뀐 원고가 '번역이 끝난 작품'으로 남고, 매번 다시 내면 찾기가 느려짐</summary>
public class SourceHashesTests
{
    private static (SourceHashes Cache, List<string> Hashed) Load(TempDir t)
    {
        var hashed = new List<string>();
        return (SourceHashes.Load(t.At("cache", "sources.json"), file => { hashed.Add(file); return "H" + new FileInfo(file).Length; }), hashed);
    }

    private static string Page(TempDir t, string name, int length)
    {
        Directory.CreateDirectory(t.At("작가", "작품"));
        File.WriteAllBytes(t.At("작가", "작품", name), new byte[length]);
        return t.At("작가", "작품", name);
    }

    [Fact]
    public void Of_SameFile_IsHashedOnce_AndAgainAfterALoadItIsNotHashedAtAll()
    {
        using var t = new TempDir();
        var page = Page(t, "001.jpg", 10);
        var (cache, hashed) = Load(t);

        Assert.Equal("H10", cache.Of(page));
        Assert.Equal("H10", cache.Of(page));
        cache.Save(t.At("작가"));
        var (again, hashedAgain) = Load(t);

        Assert.Equal("H10", again.Of(page));
        Assert.Single(hashed);
        Assert.Empty(hashedAgain);
    }

    [Fact]
    public void Of_ChangedFile_IsHashedAgain()
    {
        using var t = new TempDir();
        var page = Page(t, "001.jpg", 10);
        var (cache, _) = Load(t);
        cache.Of(page);
        cache.Save(t.At("작가"));
        File.WriteAllBytes(page, new byte[25]);
        var (again, hashed) = Load(t);

        Assert.Equal("H25", again.Of(page));
        Assert.Single(hashed);
    }

    [Fact]
    public void Of_MissingFile_IsEmpty_AndIsNotRemembered()
    {
        using var t = new TempDir();
        var (cache, hashed) = Load(t);

        Assert.Equal("", cache.Of(t.At("작가", "없는 쪽.jpg")));
        cache.Save(t.At("작가"));

        Assert.Empty(hashed);
        Assert.Equal(0, cache.Count);
        Assert.False(File.Exists(t.At("cache", "sources.json")));   // 적을 것이 없으면 파일도 안 만듦
    }

    [Fact]
    public void Save_DropsWhatWasNotAskedUnderTheArtist_AndKeepsOtherArtists()
    {
        using var t = new TempDir();
        var here = Page(t, "001.jpg", 10);
        var gone = Page(t, "002.jpg", 11);
        Directory.CreateDirectory(t.At("다른 작가", "작품"));
        File.WriteAllBytes(t.At("다른 작가", "작품", "001.jpg"), new byte[12]);
        var (cache, _) = Load(t);
        cache.Of(here);
        cache.Of(gone);
        cache.Of(t.At("다른 작가", "작품", "001.jpg"));
        cache.Save(t.At("작가"));
        var (next, _) = Load(t);
        next.Of(here);   // 이번에는 이 쪽만 물음

        next.Save(t.At("작가"));

        Assert.Equal(2, SourceHashes.Load(t.At("cache", "sources.json")).Count);   // 안 물은 002는 버리고, 다른 작가의 것은 둠
    }

    [Fact]
    public void Load_BrokenFile_IsAnEmptyCache()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("cache"));
        File.WriteAllText(t.At("cache", "sources.json"), "{깨진 글");

        Assert.Equal(0, SourceHashes.Load(t.At("cache", "sources.json")).Count);
    }
    [Fact]
    public void Load_FileHeldByAnotherProgram_DoesNotOverwriteItWhenSaving()
    {
        // 쥐여 있어 못 읽은 캐시를 빈 것으로 치고 저장하면 다른 작가 폴더의 지문까지 사라짐 — 못 읽었으면 이번엔 안 씀
        using var t = new TempDir();
        var page = Page(t, "001.jpg", 10);
        var (cache, _) = Load(t);
        cache.Of(page);
        cache.Save(t.At("작가"));

        SourceHashes held;
        var hashedHeld = new List<string>();
        using (new FileStream(t.At("cache", "sources.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            held = SourceHashes.Load(t.At("cache", "sources.json"), file => { hashedHeld.Add(file); return "X"; });
        Directory.CreateDirectory(t.At("다른 작가", "작품"));
        File.WriteAllBytes(t.At("다른 작가", "작품", "001.jpg"), new byte[5]);
        Assert.Equal("X", held.Of(t.At("다른 작가", "작품", "001.jpg")));
        held.Save(t.At("다른 작가"));

        var (again, hashedAgain) = Load(t);
        Assert.Equal("H10", again.Of(page));
        Assert.Empty(hashedAgain);   // 먼저 적어 둔 지문이 그대로 남음
    }
}
