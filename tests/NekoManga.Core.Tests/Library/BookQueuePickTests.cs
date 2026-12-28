using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>번역 줄에 무엇이 들 수 있는지·어떤 언어로 도는지·무엇이 모자란지 (창이 줄을 짓기 전에 보는 것). 파일은 TempDir 안에서만.
/// 언어를 잘못 고르면 그 작품의 글자 읽기 엔진이 틀려 번역이 통째로 엉망이 됨</summary>
public class BookQueuePickTests
{
    private const string A = @"C:\lib\작가";

    private static SortItem Item(string relative, LanguageVerdict verdict, ArtistZone zone = ArtistZone.Loose, params string[] pages)
    {
        var root = zone == ArtistZone.Loose ? A : Path.Combine(A, zone switch
        {
            ArtistZone.Raw => "미번역", ArtistZone.Translated => "번역", ArtistZone.Uncensored => "무검열", _ => "완료",
        });
        var book = new ArtistBook(Path.Combine(root, relative), A, zone, root, [.. (pages.Length > 0 ? pages : ["001.jpg"]).Select(p => new BookPage(p, 10, 1))]);
        return new SortItem(book, default, 8, 0, verdict, SortAction.Stay, null, SortNote.None);
    }

    private static LanguageVerdict Sure(BookLanguage language) => new(language, true);
    private static LanguageVerdict Unsure(BookLanguage language = BookLanguage.Unknown) => new(language, false);

    [Theory]
    [InlineData(BookLanguage.Japanese, BookLanguage.Japanese)]
    [InlineData(BookLanguage.Chinese, BookLanguage.Chinese)]
    [InlineData(BookLanguage.Korean, null)]
    [InlineData(BookLanguage.English, null)]
    [InlineData(BookLanguage.Unknown, null)]
    public void LanguageOf_SureVerdict_OnlyJapaneseAndChineseQueue(BookLanguage read, BookLanguage? expected) =>
        Assert.Equal(expected, BookQueue.LanguageOf(Item("작품", Sure(read))));

    [Fact]
    public void LanguageOf_UnsureLooseBook_DoesNotQueue() =>
        Assert.Null(BookQueue.LanguageOf(Item("작품", Unsure(BookLanguage.Japanese))));

    [Theory]
    [InlineData(@"일본어\작품", BookLanguage.Japanese)]
    [InlineData(@"중국어\작품", BookLanguage.Chinese)]
    [InlineData(@"중국어\시리즈\1권", BookLanguage.Chinese)]
    [InlineData(@"영어\작품", null)]
    [InlineData(@"작품", null)]          // 언어 폴더 밖
    [InlineData(@"일본어", null)]        // 언어 폴더 자신 (쪽이 바로 듦)
    public void LanguageOf_UnsureBookInALanguageFolder_TakesTheFoldersLanguage(string relative, BookLanguage? expected) =>
        // 글을 충분히 못 읽은 작품을 사용자가 손으로 미번역\<언어>에 둔 것 — 그 폴더의 언어로 번역함
        Assert.Equal(expected, BookQueue.LanguageOf(Item(relative, Unsure(), ArtistZone.Raw)));

    [Fact]
    public void LanguageOf_SureVerdict_WinsOverTheFolder()
    {
        Assert.Equal(BookLanguage.Chinese, BookQueue.LanguageOf(Item(@"일본어\작품", Sure(BookLanguage.Chinese), ArtistZone.Raw)));
        Assert.Null(BookQueue.LanguageOf(Item(@"일본어\작품", Sure(BookLanguage.Korean), ArtistZone.Raw)));   // 미번역 폴더에 든 한국어판은 번역 안 함
    }

    [Fact]
    public void LanguageOf_LanguageFolderElsewhere_DoesNotCount() =>
        // 무검열\일본어\작품의 '일본어'는 미번역의 언어 폴더가 아님
        Assert.Null(BookQueue.LanguageOf(Item(@"일본어\작품", Unsure(), ArtistZone.Uncensored)));

    [Fact]
    public void LanguageOf_DoneZone_NeverQueues() =>
        Assert.Null(BookQueue.LanguageOf(Item("작품", Sure(BookLanguage.Japanese), ArtistZone.Done)));

    [Fact]
    public void LanguageOf_UncensoredZone_Queues() =>
        Assert.Equal(BookLanguage.Japanese, BookQueue.LanguageOf(Item("작품", Sure(BookLanguage.Japanese), ArtistZone.Uncensored)));

    [Fact]
    public void LanguageOf_BookWithNoPageThePipelineTakes_DoesNotQueue()
    {
        Assert.Null(BookQueue.LanguageOf(Item("작품", Sure(BookLanguage.Japanese), ArtistZone.Loose, "001.avif", "002.avif")));
        Assert.Equal(BookLanguage.Japanese, BookQueue.LanguageOf(Item("작품", Sure(BookLanguage.Japanese), ArtistZone.Loose, "001.avif", "002.png")));
    }

    [Fact]
    public void Recorded_CountsFinishedAndUnfinishedBooksThatStillExist()
    {
        using var t = new TempDir();
        string At(string name) => MakeBook(t.At("작가", name), 2);
        var (a, b, c, gone) = (At("가"), At("나"), At("다"), At("라"));
        var books = Scan(t.At("작가")).Books;
        var log = QueueLog.Load(t.At("작가"));
        log.Put(books.BookAt(a), ["001.jpg", "002.jpg"], BookRunState.Done, DateTime.Now, "ko");
        log.Put(books.BookAt(b), ["001.jpg"], BookRunState.Partial, DateTime.Now, "ko");
        log.Put(books.BookAt(c), [], BookRunState.Stopped, DateTime.Now, "ko");
        log.Put(books.BookAt(gone), ["001.jpg", "002.jpg"], BookRunState.Done, DateTime.Now, "ko");
        log.Save();
        Directory.Delete(gone, true);

        Assert.Equal((1, 2), BookQueue.Recorded(t.At("작가")));
    }

    [Fact]
    public void Recorded_NoRecord_IsZero_AndWritesNothing()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "가"), 2);

        Assert.Equal((0, 0), BookQueue.Recorded(t.At("작가")));
        Assert.False(Directory.Exists(t.At("작가", ".nekoorg")));
    }

    [Fact]
    public void MissingModels_EmptyRuntime_NamesTheReaderOfEachLanguageInTheQueue()
    {
        using var t = new TempDir();
        var user = new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = "NarSmall", TranslateSource = "ja" };

        var ja = BookQueue.MissingModels(user, [BookLanguage.Japanese]);
        var both = BookQueue.MissingModels(user, [BookLanguage.Japanese, BookLanguage.Chinese]);

        Assert.Contains(ja, c => c.Ocr == "NarSmall");
        Assert.DoesNotContain(ja, c => c.Ocr == "PpOcr");
        Assert.Contains(both, c => c.Ocr == "NarSmall");
        Assert.Contains(both, c => c.Ocr == "PpOcr");
        Assert.Equal(both.Count, both.Distinct().Count());   // 두 언어가 같이 쓰는 것(글자 감지·지우기)은 한 번만
        Assert.True(both.Count > ja.Count);
    }

    [Fact]
    public void MissingModels_InstalledParts_AreNotNamed()
    {
        using var t = new TempDir();
        var user = new AppSettings { RuntimeRoot = t.At("rt"), OcrEngine = "NarSmall" };
        var all = BookQueue.MissingModels(user, [BookLanguage.Japanese]);
        // 하나를 깔아 둔 것처럼 그 자리에 파일을 둠
        var probe = Path.Combine(user.RuntimeRoot, all[0].Probe);
        Directory.CreateDirectory(Path.GetDirectoryName(probe)!);
        File.WriteAllText(probe, "x");

        var after = BookQueue.MissingModels(user, [BookLanguage.Japanese]);

        Assert.Equal(all.Skip(1), after);
    }

    [Fact]
    public void MissingModels_NoBooks_IsEmpty()
    {
        using var t = new TempDir();

        Assert.Empty(BookQueue.MissingModels(new AppSettings { RuntimeRoot = t.At("rt") }, []));
    }
}
