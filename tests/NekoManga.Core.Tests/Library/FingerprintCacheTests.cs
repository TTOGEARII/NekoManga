using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.HashTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>FingerprintCache — 쪽 지문을 파일에 적어 두고 다음 실행에서 되쓴다(바뀐 쪽만 다시 읽는다). 전부 임시 폴더 안에서 돈다.
/// 옛 지문이 바뀐 그림에 붙으면 다른 그림을 같다고 본다 — 이름·크기·수정 시각이 다 같을 때만 되쓴다.</summary>
public class FingerprintCacheTests
{
    private static BookPage Page(string name, long length = 1000, long ticks = 5000) => new(name, length, ticks);

    private static void AssertSameHash(PageHash expected, PageHash? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Bits, actual.Bits);
        Assert.Equal(expected.Mask, actual.Mask);
        Assert.Equal((expected.CoarseH, expected.CoarseV, expected.Width, expected.Height, expected.Info),
                     (actual.CoarseH, actual.CoarseV, actual.Width, actual.Height, actual.Info));
    }

    [Fact]
    public void StoreSaveLoad_BringsBackEveryFieldOfEveryPage()
    {
        using var t = new TempDir();
        var path = t.At("cache", "pages.bin");
        var cache = FingerprintCache.Load(path);
        PageHash one = Sized(Picture(1), 1201, 1702), two = Sized(Picture(2), 800, 1130), blank = Blank();
        cache.Store(@"D:\만화\작품 テスト", [(Page("001.jpg"), one), (Page("002.png", 22, 33), two), (Page("003.jpg"), blank)]);
        cache.Store(@"E:\다른 곳\b", [(Page("a.webp"), two)]);

        Assert.True(cache.Save());
        var back = FingerprintCache.Load(path);

        Assert.Equal(4, back.Count);
        AssertSameHash(one, back.Find(@"D:\만화\작품 テスト", Page("001.jpg")));
        AssertSameHash(two, back.Find(@"D:\만화\작품 テスト", Page("002.png", 22, 33)));
        AssertSameHash(blank, back.Find(@"D:\만화\작품 テスト", Page("003.jpg")));
        Assert.True(back.Find(@"D:\만화\작품 テスト", Page("003.jpg"))!.IsBlank);
        AssertSameHash(two, back.Find(@"E:\다른 곳\b", Page("a.webp")));
    }

    [Fact]
    public void Find_OnlyWhenTheNameSizeAndWriteTimeAreAllTheSame()
    {
        using var t = new TempDir();
        var cache = FingerprintCache.Load(t.At("pages.bin"));
        cache.Store(@"D:\a", [(Page("001.jpg", 1000, 5000), Picture(1))]);

        Assert.NotNull(cache.Find(@"D:\a", Page("001.jpg", 1000, 5000)));
        Assert.NotNull(cache.Find(@"d:\A", Page("001.JPG", 1000, 5000)));   // Windows의 이름은 대소문자를 안 가린다
        Assert.Null(cache.Find(@"D:\a", Page("001.jpg", 1001, 5000)));      // 다시 저장된 그림
        Assert.Null(cache.Find(@"D:\a", Page("001.jpg", 1000, 5001)));
        Assert.Null(cache.Find(@"D:\a", Page("002.jpg", 1000, 5000)));
        Assert.Null(cache.Find(@"D:\b", Page("001.jpg", 1000, 5000)));
    }

    [Fact]
    public void Store_ReplacesTheBook_AndForgetsPagesThatAreGone()
    {
        using var t = new TempDir();
        var cache = FingerprintCache.Load(t.At("pages.bin"));
        cache.Store(@"D:\a", [(Page("001.jpg"), Picture(1)), (Page("002.jpg"), Picture(2))]);

        cache.Store(@"D:\a", [(Page("002.jpg"), Picture(2)), (Page("003.jpg"), Picture(3))]);

        Assert.Equal(2, cache.Count);
        Assert.Null(cache.Find(@"D:\a", Page("001.jpg")));
        Assert.NotNull(cache.Find(@"D:\a", Page("003.jpg")));
    }

    [Fact]
    public void Load_MissingFile_IsAnEmptyCache_ThatSavesNothing()
    {
        using var t = new TempDir();
        var path = t.At("없는 폴더", "pages.bin");

        var cache = FingerprintCache.Load(path);

        Assert.Equal(0, cache.Count);
        Assert.False(cache.Save());
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("empty")]
    [InlineData("cut")]
    [InlineData("signature")]
    public void Load_FileItCannotTrust_IsAnEmptyCache(string how)
    {
        // 깨진 캐시·다른 방식으로 만든 지문을 믿으면 엉뚱한 지문으로 판정한다 — 버리고 다시 뽑는다
        using var t = new TempDir();
        var path = t.At("pages.bin");
        var good = FingerprintCache.Load(path);
        good.Store(@"D:\a", [(Page("001.jpg"), Picture(1)), (Page("002.jpg"), Picture(2))]);
        Assert.True(good.Save());
        var bytes = File.ReadAllBytes(path);
        File.WriteAllBytes(path, how switch
        {
            "garbage" => [.. Enumerable.Range(0, 300).Select(i => (byte)(i * 7))],
            "empty" => [],
            "cut" => bytes[..(bytes.Length - 40)],
            _ => Replace(bytes, System.Text.Encoding.UTF8.GetBytes(PageHash.Signature), System.Text.Encoding.UTF8.GetBytes(new string('x', PageHash.Signature.Length))),
        });

        var cache = FingerprintCache.Load(path);

        Assert.Equal(0, cache.Count);
        Assert.Null(cache.Find(@"D:\a", Page("001.jpg")));

        static byte[] Replace(byte[] data, byte[] from, byte[] to)
        {
            int at = data.AsSpan().IndexOf(from);
            Assert.True(at >= 0, "전제: 캐시 파일에 지문 방식의 이름이 적혀 있다");
            var copy = (byte[])data.Clone();
            to.CopyTo(copy, at);
            return copy;
        }
    }

    [Fact]
    public void Save_WritesOnlyWhenSomethingChanged()
    {
        using var t = new TempDir();
        var path = t.At("pages.bin");
        var cache = FingerprintCache.Load(path);
        cache.Store(@"D:\a", [(Page("001.jpg"), Picture(1))]);
        Assert.True(cache.Save());
        Assert.False(cache.Save());                                       // 그사이 바뀐 것이 없다

        var again = FingerprintCache.Load(path);
        again.Store(@"D:\a", [(Page("001.jpg"), again.Find(@"D:\a", Page("001.jpg"))!)]);   // 전부 캐시에서 찾은 작품
        Assert.False(again.Save());

        again.Store(@"D:\a", [(Page("001.jpg", 1234), Picture(1))]);      // 쪽이 다시 저장됐다
        Assert.True(again.Save());
        Assert.NotNull(FingerprintCache.Load(path).Find(@"D:\a", Page("001.jpg", 1234)));
    }

    [Fact]
    public void Rename_MovesTheBooksPrints_AndSaveWritesThem()
    {
        // 정리가 작품을 옮기면 쪽 이름·크기·수정 시각은 그대로라 지문을 새 자리로 옮겨 적기만 하면 됨
        using var t = new TempDir();
        var path = t.At("pages.bin");
        var cache = FingerprintCache.Load(path);
        PageHash one = Picture(1), two = Picture(2);
        cache.Store(@"D:\a\번역\X", [(Page("001.jpg"), one), (Page("002.jpg"), two)]);
        Assert.True(cache.Save());

        cache.Rename(@"D:\a\번역\X", @"D:\a\완료\X");

        AssertSameHash(two, cache.Find(@"D:\a\완료\X", Page("002.jpg")));
        Assert.Null(cache.Find(@"D:\a\번역\X", Page("001.jpg")));
        Assert.True(cache.Save());
        var back = FingerprintCache.Load(path);
        AssertSameHash(one, back.Find(@"D:\a\완료\X", Page("001.jpg")));
        Assert.Equal(2, back.Count);
    }

    [Fact]
    public void Rename_AnUnknownBookOrTheSamePlace_ChangesNothing()
    {
        using var t = new TempDir();
        var cache = FingerprintCache.Load(t.At("pages.bin"));
        cache.Store(@"D:\a\X", [(Page("001.jpg"), Picture(1))]);
        Assert.True(cache.Save());

        cache.Rename(@"D:\a\없음", @"D:\a\완료\없음");
        cache.Rename(@"D:\a\X", @"d:\A\x");                               // 대소문자만 다른 같은 자리

        Assert.False(cache.Save());
        Assert.NotNull(cache.Find(@"D:\a\X", Page("001.jpg")));
    }

    [Fact]
    public void MoveFiles_RenamesPagesAcrossBooks_AndDropsEmptiedBooks()
    {
        // 시리즈 합치기: 권 둘의 쪽이 한 폴더로 가며 이름이 권-쪽 번호로 바뀜
        using var t = new TempDir();
        var cache = FingerprintCache.Load(t.At("pages.bin"));
        PageHash p1 = Picture(1), p2 = Picture(2), p9 = Picture(9);
        cache.Store(@"D:\a\Title 1", [(Page("p1.jpg"), p1), (Page("p2.jpg"), p2)]);
        cache.Store(@"D:\a\Title 2", [(Page("p9.jpg", 77, 88), p9)]);
        Assert.True(cache.Save());

        cache.MoveFiles([(@"D:\a\Title 1\p1.jpg", @"D:\a\Title\1-001.jpg"), (@"D:\a\Title 1\p2.jpg", @"D:\a\Title\1-002.jpg"),
                         (@"D:\a\Title 2\p9.jpg", @"D:\a\Title\2-001.jpg")]);

        AssertSameHash(p1, cache.Find(@"D:\a\Title", Page("1-001.jpg")));
        AssertSameHash(p9, cache.Find(@"D:\a\Title", Page("2-001.jpg", 77, 88)));
        Assert.Null(cache.Find(@"D:\a\Title 1", Page("p1.jpg")));
        Assert.Null(cache.Find(@"D:\a\Title 2", Page("p9.jpg", 77, 88)));
        Assert.Equal(3, cache.Count);
        Assert.True(cache.Save());
    }

    [Fact]
    public void MoveFiles_APageWithNoPrint_IsSkipped()
    {
        using var t = new TempDir();
        var cache = FingerprintCache.Load(t.At("pages.bin"));
        cache.Store(@"D:\a\V", [(Page("p1.jpg"), Picture(1))]);

        cache.MoveFiles([(@"D:\a\V\없는 쪽.jpg", @"D:\a\T\1-001.jpg"), (@"D:\a\V\p1.jpg", @"D:\a\T\1-002.jpg")]);

        Assert.NotNull(cache.Find(@"D:\a\T", Page("1-002.jpg")));
        Assert.Null(cache.Find(@"D:\a\T", Page("1-001.jpg")));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Prune_DropsBooksUnderTheScannedFoldersThatWereNotSeen_AndKeepsTheRest()
    {
        // 훑은 폴더 아래인데 이번에 안 보인 작품은 없어진 것이다. 훑지 않은 폴더(꺼 둔 드라이브)의 지문은 남긴다
        using var t = new TempDir();
        var path = t.At("pages.bin");
        var cache = FingerprintCache.Load(path);
        cache.Store(@"D:\만화\남은 작품", [(Page("001.jpg"), Picture(1))]);
        cache.Store(@"D:\만화\없어진 작품", [(Page("001.jpg"), Picture(2))]);
        cache.Store(@"D:\만화2\이름이 비슷한 폴더의 작품", [(Page("001.jpg"), Picture(3))]);
        cache.Store(@"E:\꺼 둔 드라이브\작품", [(Page("001.jpg"), Picture(4))]);
        cache.Save();

        cache.Prune([@"D:\만화"], new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"d:\만화\남은 작품" });

        Assert.NotNull(cache.Find(@"D:\만화\남은 작품", Page("001.jpg")));
        Assert.Null(cache.Find(@"D:\만화\없어진 작품", Page("001.jpg")));
        Assert.NotNull(cache.Find(@"D:\만화2\이름이 비슷한 폴더의 작품", Page("001.jpg")));
        Assert.NotNull(cache.Find(@"E:\꺼 둔 드라이브\작품", Page("001.jpg")));
        Assert.True(cache.Save());   // 지운 것이 있으니 다시 쓴다
    }

    [Fact]
    public void ManyThreads_FindAndStoreAtOnce_WithoutLosingBooks()
    {
        using var t = new TempDir();
        var cache = FingerprintCache.Load(t.At("pages.bin"));

        Parallel.For(0, 200, i =>
        {
            cache.Store($@"D:\lib\{i}", [(Page("001.jpg"), Picture(i))]);
            cache.Find($@"D:\lib\{(i * 7) % 200}", Page("001.jpg"));
        });

        Assert.Equal(200, cache.Count);
    }
    [Fact]
    public void Load_FileHeldByAnotherProgram_DoesNotOverwriteItWhenSaving()
    {
        // 쥐여 있어 못 읽은 캐시를 빈 것으로 치고 저장하면 다른 작품의 지문이 다 사라짐 (다시 뽑는 데 작품마다 몇 초) — 못 읽었으면 이번엔 안 씀
        using var t = new TempDir();
        var path = t.At("cache", "pages.bin");
        var first = FingerprintCache.Load(path);
        first.Store(@"D:\a", [(Page("001.jpg"), Picture(1))]);
        Assert.True(first.Save());

        FingerprintCache held;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            held = FingerprintCache.Load(path);
        held.Store(@"D:\b", [(Page("001.jpg"), Picture(2))]);
        Assert.False(held.Save());

        Assert.NotNull(FingerprintCache.Load(path).Find(@"D:\a", Page("001.jpg")));
    }

    [Fact]
    public void Load_TruncatedFile_IsABrokenCache_AndIsWrittenOver()
    {
        // 잘린 파일은 쥐인 것이 아니라 깨진 것 — 새로 뽑은 지문으로 덮어야 다음부터 되씀
        using var t = new TempDir();
        var path = t.At("cache", "pages.bin");
        var first = FingerprintCache.Load(path);
        first.Store(@"D:\a", [(Page("001.jpg"), Picture(1))]);
        Assert.True(first.Save());
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..40]);

        var cut = FingerprintCache.Load(path);
        cut.Store(@"D:\b", [(Page("001.jpg"), Picture(2))]);
        Assert.True(cut.Save());

        Assert.NotNull(FingerprintCache.Load(path).Find(@"D:\b", Page("001.jpg")));
    }
}
