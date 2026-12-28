using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using NekoManga.Core.Pipeline;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>번역 줄의 재료 — 작품마다의 설정 사본(BookJobSettings)·돌 쪽(QueuePages)·끝난 작품의 기록(QueueLog). 파일만 봄(모델·번역기 없음).
/// 설정이 새면 사용자의 출력 폴더에 결과가 섞이거나 무검열판에 검열 제거가 돌고, 기록이 틀리면 끝난 쪽을 다시 번역하거나 안 끝난 쪽을 건너뜀</summary>
public class BookJobSettingsTests
{
    private const string A = @"C:\lib\작가";

    private static ArtistBook Book(string relative, ArtistZone zone = ArtistZone.Loose) =>
        new(Path.Combine(A, relative), A, zone, zone == ArtistZone.Loose ? A : Path.Combine(A, relative.Split('\\')[0]), [new BookPage("001.jpg", 10, 1)]);

    [Theory]
    [InlineData(BookLanguage.Japanese, "ja")]
    [InlineData(BookLanguage.Chinese, "zh")]
    public void For_TurnsTranslationOn_AndPinsTheSourceLanguage(BookLanguage language, string code)
    {
        var user = new AppSettings { EnableTranslate = false, TranslateSource = "auto" };

        var s = BookJobSettings.For(user, Book("작품"), language, titleAuto: false);

        Assert.True(s.EnableTranslate);
        Assert.Equal(code, s.TranslateSource);
        // 사용자의 설정은 그대로
        Assert.False(user.EnableTranslate);
        Assert.Equal("auto", user.TranslateSource);
    }

    [Fact]
    public void For_ResultsGoInsideTheBook_CorrectionsAreNotCollected_AndNoEditionFolderIsUsed()
    {
        var user = new AppSettings { OutputRoot = @"D:\out", CollectCorrections = true, TranslatedEditionDir = @"D:\ko" };

        var s = BookJobSettings.For(user, Book("작품"), BookLanguage.Japanese, titleAuto: false);

        Assert.Equal(("", false, ""), (s.OutputRoot, s.CollectCorrections, s.TranslatedEditionDir));
        Assert.Equal(Path.Combine(A, "작품", "작품_neko", "001_jpg.png"), PipelineRunner.OutputPathFor(s, Path.Combine(A, "작품", "001.jpg")));
    }

    [Theory]
    [InlineData(@"무검열\작품", ArtistZone.Uncensored, false)]
    [InlineData(@"작품 [無修正]", ArtistZone.Loose, false)]
    [InlineData(@"작품", ArtistZone.Loose, true)]
    [InlineData(@"미번역\일본어\작품", ArtistZone.Raw, true)]
    public void For_UncensoredBook_TurnsDecensorOff_OthersKeepTheUsersSwitch(string relative, ArtistZone zone, bool expected)
    {
        var user = new AppSettings { EnableDecensor = true };

        Assert.Equal(expected, BookJobSettings.For(user, Book(relative, zone), BookLanguage.Japanese, titleAuto: false).EnableDecensor);
        // 꺼 둔 검열 제거를 켜지는 않음
        Assert.False(BookJobSettings.For(new AppSettings { EnableDecensor = false }, Book(relative, zone), BookLanguage.Japanese, titleAuto: false).EnableDecensor);
    }

    [Fact]
    public void For_DecensorOn_GoesThroughThePerPageReview_SoTheMasksAreKept()
    {
        // 검토를 끈 실행은 새로 감지한 쪽의 마스크 기록을 안 남김 — 쪽마다 검토 흐름을 타고 줄이 바로 확인함
        var user = new AppSettings { EnableDecensor = true, DecensorReview = false, DecensorReviewMode = "Window" };

        var s = BookJobSettings.For(user, Book("작품"), BookLanguage.Japanese, titleAuto: false);

        Assert.Equal((true, "PerPage"), (s.DecensorReview, s.DecensorReviewMode));
    }

    [Fact]
    public void For_KeepsTheRestOfTheUsersSettings()
    {
        var user = new AppSettings { EnableAutoColor = true, TranslateChapterReview = true, TranslateMode = "Paid", OcrEngine = "Hayai", DecensorMode = "ComfyRegen" };

        var s = BookJobSettings.For(user, Book("작품"), BookLanguage.Japanese, titleAuto: false);

        Assert.Equal((true, true, "Paid", "Hayai", "ComfyRegen"), (s.EnableAutoColor, s.TranslateChapterReview, s.TranslateMode, s.OcrEngine, s.DecensorMode));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void For_TitleAuto_OnlyWhenTheUserSwitchedItOn_AndTheLoginWasSeen(bool switchedOn, bool loggedIn, bool expected) =>
        Assert.Equal(expected, BookJobSettings.For(new AppSettings { TitleAutoTranslate = switchedOn }, Book("작품"), BookLanguage.Japanese, titleAuto: loggedIn).TitleAutoOn);
}

public class QueueLogTests
{
    private static ArtistBook BookAt(TempDir t, string name, params string[] pages)
    {
        var dir = MakeBook(t.At("작가", name), pages.Length > 0 ? pages : ["001.jpg", "002.jpg", "003.jpg"]);
        return Scan(t.At("작가")).Books.BookAt(dir);
    }

    private static readonly DateTime Now = new(2026, 12, 28, 21, 0, 0, DateTimeKind.Local);

    [Fact]
    public void Put_Save_Load_GivesTheEntryBack_AtItsPath()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg", "002.jpg"], BookRunState.Partial, Now, "ko");
        log.Save();

        var entry = QueueLog.Load(t.At("작가")).Get(book.Path.ToUpperInvariant());

        Assert.NotNull(entry);
        Assert.Equal((3, "Partial", "ko", Now.ToString("o")), (entry!.Pages, entry.State, entry.Target, entry.FinishedAt));
        Assert.Equal(["001.jpg", "002.jpg"], entry.Done);
        Assert.True(File.Exists(t.At("작가", ".nekoorg", "translated.json")));
        Assert.False(File.Exists(t.At("작가", ".nekoorg", "moved.json")));   // NekoOrganize의 기록과 다른 파일
    }

    [Fact]
    public void Save_NothingPut_WritesNoFile()
    {
        using var t = new TempDir();
        BookAt(t, "작품");

        QueueLog.Load(t.At("작가")).Save();

        Assert.False(Directory.Exists(t.At("작가", ".nekoorg")));
    }

    [Fact]
    public void Rename_MovesTheEntryToTheNewPath()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg"], BookRunState.Partial, Now, "ko");

        log.Rename(book.Path, t.At("작가", "미번역", "일본어", "작품"));

        Assert.Null(log.Get(book.Path));
        Assert.Equal(["001.jpg"], log.Get(t.At("작가", "미번역", "일본어", "작품"))!.Done);
    }

    [Fact]
    public void Load_BrokenFile_IsSetAside_NotOverwritten()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        Directory.CreateDirectory(t.At("작가", ".nekoorg"));
        File.WriteAllText(t.At("작가", ".nekoorg", "translated.json"), "{깨진 기록");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, [], BookRunState.Stopped, Now, "ko");

        log.Save();

        Assert.Single(Directory.GetFiles(t.At("작가", ".nekoorg"), "translated.json.broken-*"));
        Assert.NotNull(QueueLog.Load(t.At("작가")).Get(book.Path));
    }

    [Fact]
    public void IsDone_NeedsADoneEntry_TheSamePageCount_AndEveryResult()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg", "002.jpg", "003.jpg"], BookRunState.Done, Now, "ko");
        Assert.False(log.IsDone(book));   // 결과물이 없음
        TranslateInto(Path.Combine(book.Path, "작품_neko"), book.Path, letteredPages: 1);   // 글 없는 쪽이 많은 작품 — 기록이 끝났다고 함

        Assert.True(log.IsDone(Scan(t.At("작가")).Books.BookAt(book.Path)));

        File.Delete(Path.Combine(book.Path, "작품_neko", "002_jpg.png"));
        Assert.False(log.IsDone(book));   // 결과 하나가 없어짐
    }

    [Fact]
    public void IsDone_PagesThePipelineDoesNotTake_NeedNoResult()
    {
        // avif 쪽은 번역 줄이 안 받아 결과가 없음 — 그 쪽 때문에 덜 끝난 작품이 되면 안 됨
        using var t = new TempDir();
        var book = BookAt(t, "작품", "001.jpg", "002.jpg", "003.avif");
        TranslateInto(Path.Combine(book.Path, "작품_neko"), book.Path, skip: name => name.EndsWith(".avif", StringComparison.Ordinal));
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg", "002.jpg"], BookRunState.Done, Now, "ko");

        Assert.True(log.IsDone(book));
    }

    [Fact]
    public void IsDone_PartialEntry_OrChangedPageCount_IsNotDone()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        TranslateInto(Path.Combine(book.Path, "작품_neko"), book.Path);
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg"], BookRunState.Partial, Now, "ko");
        Assert.False(log.IsDone(book));

        log.Put(book, ["001.jpg", "002.jpg", "003.jpg"], BookRunState.Done, Now, "ko");
        File.WriteAllBytes(Path.Combine(book.Path, "004.jpg"), [1]);   // 쪽이 늘어남

        Assert.False(log.IsDone(Scan(t.At("작가")).Books.BookAt(book.Path)));
    }

    // ── 돌 쪽 ──

    [Fact]
    public void Pages_WithARecord_AreTheOnesNotDoneYet()
    {
        // 기록이 있으면 기록대로: 결과물이 있어도 번역까지 못 끝난 쪽(검열 제거만 저장됨)은 다시 돎
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        TranslateInto(Path.Combine(book.Path, "작품_neko"), book.Path);
        book = Scan(t.At("작가")).Books.BookAt(book.Path);
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg"], BookRunState.Partial, Now, "ko");

        var (files, all) = QueuePages.For(book, log);

        Assert.Equal([Path.Combine(book.Path, "002.jpg"), Path.Combine(book.Path, "003.jpg")], files);
        Assert.Equal(3, all.Count);
    }

    [Fact]
    public void Pages_WithoutARecord_AreTheOnesWithoutAResult()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        TranslateInto(Path.Combine(book.Path, "작품_neko"), book.Path, skip: page => page == "002.jpg");
        book = Scan(t.At("작가")).Books.BookAt(book.Path);

        var (files, _) = QueuePages.For(book, QueueLog.Load(t.At("작가")));

        Assert.Equal([Path.Combine(book.Path, "002.jpg")], files);
    }

    [Fact]
    public void Pages_RecordForADifferentPageCount_IsIgnored()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg", "002.jpg"], BookRunState.Partial, Now, "ko");
        File.WriteAllBytes(Path.Combine(book.Path, "004.jpg"), [1]);
        book = Scan(t.At("작가")).Books.BookAt(book.Path);

        var (files, _) = QueuePages.For(book, log);

        Assert.Equal(4, files.Count);   // 쪽이 바뀐 작품은 기록을 못 믿어 결과물로 봄 (결과물이 없으니 전부)
    }

    [Fact]
    public void Pages_RecordForPagesThatWereReplaced_IsIgnored()
    {
        // 같은 이름·같은 수로 그림을 갈아 끼운 작품: 기록의 '끝난 쪽'은 옛 그림의 것이라 못 믿음
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg", "002.jpg"], BookRunState.Partial, Now, "ko");
        File.WriteAllBytes(Path.Combine(book.Path, "002.jpg"), new byte[99]);   // 길이가 다른 새 그림
        book = Scan(t.At("작가")).Books.BookAt(book.Path);

        var (files, _) = QueuePages.For(book, log);

        Assert.Equal(3, files.Count);   // 기록을 안 믿고 결과물로 봄 (결과물이 없으니 전부)
        Assert.False(log.IsUnfinished(book));
    }

    [Fact]
    public void Pages_RecordSurvivesAMove_TheSignatureIsOfTheNamesAndLengths()
    {
        // 옮긴 작품(수정 시각이 바뀌어도)의 기록은 그대로 믿음
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book, ["001.jpg"], BookRunState.Partial, Now, "ko");
        var moved = t.At("작가", "미번역", "일본어", "작품");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        Directory.Move(book.Path, moved);
        foreach (var page in Directory.GetFiles(moved)) File.SetLastWriteTimeUtc(page, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        log.Rename(book.Path, moved);

        var (files, _) = QueuePages.For(Scan(t.At("작가")).Books.BookAt(moved), log);

        Assert.Equal(["002.jpg", "003.jpg"], files.Select(Path.GetFileName));
    }

    [Fact]
    public void Pages_NothingLeft_MeansAllOfThemAgain()
    {
        // 다 끝난 작품을 사용자가 체크했으면 전부 다시 돌리라는 뜻
        using var t = new TempDir();
        var book = BookAt(t, "작품");
        TranslateInto(Path.Combine(book.Path, "작품_neko"), book.Path);
        book = Scan(t.At("작가")).Books.BookAt(book.Path);

        Assert.Equal(3, QueuePages.For(book, QueueLog.Load(t.At("작가"))).Files.Count);
    }

    [Fact]
    public void Pages_OnlyThoseTheTranslatorTakes()
    {
        using var t = new TempDir();
        var book = BookAt(t, "작품", "001.jpg", "002.gif", "003.avif");

        var (files, all) = QueuePages.For(book, QueueLog.Load(t.At("작가")));

        Assert.Equal([Path.Combine(book.Path, "001.jpg")], files);
        Assert.Equal(files, all);
    }
}
