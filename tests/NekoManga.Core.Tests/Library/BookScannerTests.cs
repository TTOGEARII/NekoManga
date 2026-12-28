using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>BookScanner — 작가 폴더에서 작품(쪽 그림이 바로 든 폴더)을 찾고 든 자리(바로 아래·미번역·번역·무검열·완료)를 매김. 가짜 쪽 파일만 씀.
/// 자리를 잘못 매기면 완료·중복의 작품이 섞인 작품으로 읽혀 옮겨짐</summary>
public class BookScannerTests
{
    [Fact]
    public void Scan_LooseBooksDirectlyUnderTheArtist_AreLoose()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 3);

        var scan = Scan(t.At("작가"));

        var book = Assert.Single(scan.Books);
        Assert.Equal((a, t.At("작가"), ArtistZone.Loose, t.At("작가")), (book.Path, book.Artist, book.Zone, book.ZoneRoot));
        Assert.Equal(("작품A", "작품A", 1), (book.Name, book.RelativePath, book.Depth));
        Assert.Empty(scan.Problems);
        Assert.False(scan.ArtistHasPages);
        Assert.False(scan.ChildHoldsZone);
    }

    [Fact]
    public void Scan_NestedLooseBooks_KeepTheirRelativePath()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "시리즈", "1권"), 2);
        MakeBook(t.At("작가", "시리즈", "2권"), 2);

        var books = Scan(t.At("작가")).Books;

        Assert.Equal([@"시리즈\1권", @"시리즈\2권"], books.Select(b => b.RelativePath));
        Assert.All(books, b => Assert.Equal((ArtistZone.Loose, 2), (b.Zone, b.Depth)));
    }

    [Fact]
    public void Scan_Books_AreInNaturalOrder_OuterBeforeInner()
    {
        // 2권이 10권 앞에 오고(목록이 사람이 세는 차례), 바깥 작품은 제 안쪽 작품보다 먼저(옮기는 차례)
        using var t = new TempDir();
        MakeBook(t.At("작가", "10권"), 2);
        MakeBook(t.At("작가", "2권"), 2);
        MakeBook(t.At("작가", "1권"), 2);
        MakeBook(t.At("작가", "1권", "부록 10"), 2);
        MakeBook(t.At("작가", "1권", "부록 9"), 2);
        MakeBook(t.At("작가", "1권 특별판"), 2);

        var books = Scan(t.At("작가")).Books;

        Assert.Equal(["1권", @"1권\부록 9", @"1권\부록 10", "1권 특별판", "2권", "10권"], books.Select(b => b.RelativePath));
    }

    [Theory]
    [InlineData("미번역", ArtistZone.Raw)]
    [InlineData("번역", ArtistZone.Translated)]
    [InlineData("번역완", ArtistZone.Translated)]
    [InlineData("번역완료", ArtistZone.Translated)]
    [InlineData("무검열", ArtistZone.Uncensored)]
    [InlineData("무삭제", ArtistZone.Uncensored)]
    [InlineData("무수정", ArtistZone.Uncensored)]
    [InlineData("완료", ArtistZone.Done)]
    public void Scan_BooksInZoneFolders_GetTheZone(string folder, ArtistZone zone)
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", folder, "작품A"), 2);

        var book = Assert.Single(Scan(t.At("작가")).Books);

        Assert.Equal((zone, t.At("작가", folder), "작품A"), (book.Zone, book.ZoneRoot, book.RelativePath));
    }

    [Fact]
    public void Scan_ZoneNames_MatchTheWholeNameOnly()
    {
        // 이름 전체가 같을 때만 자리 폴더 — '번역 대기'·'완료된 것'은 섞인 작품의 윗폴더일 뿐
        using var t = new TempDir();
        MakeBook(t.At("작가", "번역 대기", "작품A"), 2);
        MakeBook(t.At("작가", "완료된 것"), 2);

        Assert.All(Scan(t.At("작가")).Books, b => Assert.Equal(ArtistZone.Loose, b.Zone));
    }

    [Fact]
    public void Scan_LanguageFolderUnderRaw_IsPartOfTheRelativePath()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "미번역", "일본어", "작품A"), 2);

        var book = Assert.Single(Scan(t.At("작가")).Books);

        Assert.Equal((ArtistZone.Raw, @"일본어\작품A"), (book.Zone, book.RelativePath));
    }

    [Theory]
    [InlineData(".nekoorg")]
    [InlineData("_nekoorg")]
    [InlineData("__MACOSX")]
    [InlineData("$RECYCLE.BIN")]
    [InlineData(".neko")]
    public void Scan_SidecarTrashAndLitterFolders_AreNeverScanned(string folder)
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", folder, "작품A"), 2);            // 작가 폴더 바로 아래
        MakeBook(t.At("작가", "작품B"), 2);
        MakeBook(t.At("작가", "작품B", folder, "안쪽"), 2);    // 작품 안쪽에서도

        Assert.Equal(["작품B"], Scan(t.At("작가")).Books.Select(b => b.RelativePath));
    }

    [Theory]
    [InlineData("중복")]
    [InlineData("학습")]
    public void Scan_DuplicateAndTrainingFolders_AreSkippedOnlyDirectlyUnderTheArtist(string folder)
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", folder, "작품A"), 2);            // NekoOrganize가 모아 둔 것 — 안 봄
        MakeBook(t.At("작가", "작품B", folder), 2);            // 작품 안의 같은 이름은 그냥 폴더

        Assert.Equal([$@"작품B\{folder}"], Scan(t.At("작가")).Books.Select(b => b.RelativePath));
    }

    [Fact]
    public void Scan_ResultFolders_AreNotBooks_AndAreCollected()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);
        var result = MakeBook(Path.Combine(a, "작품A_neko"), "001.png", "002.png");
        MakeBook(Path.Combine(result, ".neko"), "001.base.png");

        var scan = Scan(t.At("작가"));

        Assert.Equal([a], scan.Books.Select(b => b.Path));
        Assert.Equal([result], scan.ResultFolders);
    }

    [Fact]
    public void Scan_ResultFolderWithoutTheSuffix_IsKnownByItsOwnerRecords()
    {
        // 이름에서 _neko를 뗀 결과 폴더도 주인 기록으로 알아봄 — 작품이 아님
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "001.jpg");
        var renamed = MakeBook(t.At("작가", "작품A 번역"), "001.png");
        Own(renamed, "001.png", Path.Combine(a, "001.jpg"), 10);

        var scan = Scan(t.At("작가"));

        Assert.Equal([a], scan.Books.Select(b => b.Path));
        Assert.Equal([renamed], scan.ResultFolders);
    }

    [Fact]
    public void Scan_ArtistFolderWithPages_IsReported_AndIsNotABook()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가"), 3);
        MakeBook(t.At("작가", "작품A"), 2);

        var scan = Scan(t.At("작가"));

        Assert.True(scan.ArtistHasPages);
        Assert.Equal(["작품A"], scan.Books.Select(b => b.RelativePath));
    }

    [Fact]
    public void Scan_ChildHoldingAZoneFolder_IsReported()
    {
        // 바로 아래 폴더가 '미번역' 같은 자리 폴더를 품고 있음 = 작가 폴더가 아니라 모음 폴더를 고른 것
        using var t = new TempDir();
        MakeBook(t.At("모음", "작가X", "미번역", "작품A"), 2);
        MakeBook(t.At("모음", "작가Y", "작품B"), 2);

        Assert.True(Scan(t.At("모음")).ChildHoldsZone);
        Assert.False(Scan(t.At("모음", "작가X")).ChildHoldsZone);
    }

    [Fact]
    public void Scan_Pages_AreInNaturalOrder_WithLengthAndWriteTime()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "10.jpg", "2.jpg", "1.png");
        File.WriteAllText(Path.Combine(a, "읽어 보세요.txt"), "x");
        File.WriteAllBytes(Path.Combine(a, "._1.png"), [1]);

        var book = Assert.Single(Scan(t.At("작가")).Books);

        Assert.Equal(["1.png", "2.jpg", "10.jpg"], book.Pages.Select(p => p.Name));
        Assert.Equal([12L, 11L, 10L], book.Pages.Select(p => p.Length));
        Assert.Equal(File.GetLastWriteTimeUtc(Path.Combine(a, "2.jpg")).Ticks, book.Pages[1].WriteTicks);
        Assert.Equal(Path.Combine(a, "2.jpg"), book.PagePath(1));
        Assert.False(book.HasUnreadablePages);
    }

    [Fact]
    public void Scan_FolderWithoutPages_IsNotABook()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가", "빈 폴더"));
        File.WriteAllText(t.At("작가", "빈 폴더", "메모.txt"), "x");

        Assert.Empty(Scan(t.At("작가")).Books);
    }

    [Fact]
    public void Scan_FormatsThatCannotBeRead_StillCountAsPages()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "작품A"), "001.avif", "002.jpg", "003.gif");

        var book = Assert.Single(Scan(t.At("작가")).Books);

        Assert.Equal(3, book.Pages.Count);
        Assert.True(book.HasUnreadablePages);
    }

    [Fact]
    public void Scan_JunctionAndHiddenSystemFolders_AreNotEntered()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "작품A"), 2);
        MakeBook(t.At("다른 곳", "작품Z"), 2);
        MakeJunction(t.At("작가", "이어 붙임"), t.At("다른 곳"));
        var hidden = MakeBook(t.At("작가", "지킨 폴더"), 2);
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden | FileAttributes.System);
        try
        {
            Assert.Equal(["작품A"], Scan(t.At("작가")).Books.Select(b => b.RelativePath));
        }
        finally
        {
            Directory.Delete(t.At("작가", "이어 붙임"));
            File.SetAttributes(hidden, FileAttributes.Directory);
        }
    }

    [Fact]
    public void Scan_MissingFolder_IsAProblem()
    {
        using var t = new TempDir();

        var scan = Scan(t.At("없는 폴더"));

        Assert.Empty(scan.Books);
        Assert.Single(scan.Problems);
    }

    [Fact]
    public void Scan_BooksComeSortedByPath_AndFoundIsToldTheRunningCount()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "b"), 1);
        MakeBook(t.At("작가", "A"), 1);
        MakeBook(t.At("작가", "c"), 1);
        var counts = new List<int>();

        var scan = BookScanner.Scan(t.At("작가"), default, counts.Add);

        Assert.Equal(["A", "b", "c"], scan.Books.Select(b => b.Name));
        Assert.Equal([1, 2, 3], counts);
    }

    [Fact]
    public void Scan_Cancelled_Throws()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "작품A"), 1);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => BookScanner.Scan(t.At("작가"), cts.Token));
    }

    [Fact]
    public void HasOtherContent_IsAnythingBesidesPagesSidecarsAndLitter()
    {
        using var t = new TempDir();
        var plain = MakeBook(t.At("plain"), 2);
        File.WriteAllBytes(Path.Combine(plain, "Thumbs.db"), [1]);
        Directory.CreateDirectory(Path.Combine(plain, ".neko"));
        Directory.CreateDirectory(Path.Combine(plain, "빈 폴더"));
        var withFile = MakeBook(t.At("withFile"), 2);
        File.WriteAllText(Path.Combine(withFile, "후기.txt"), "x");
        var withBook = MakeBook(t.At("withBook"), 2);
        MakeBook(Path.Combine(withBook, "특전"), 1);

        Assert.False(BookScanner.HasOtherContent(plain));
        Assert.True(BookScanner.HasOtherContent(withFile));
        Assert.True(BookScanner.HasOtherContent(withBook));
    }
}

/// <summary>HeldBooks — NekoManga 결과가 얽힌 작품(옮기면 결과와 원고의 짝이 끊김)을 가림</summary>
public class HeldBooksTests
{
    [Fact]
    public void Find_NoResults_HoldsNothing()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), 2);

        var held = HeldBooks.Find(Scan(t.At("작가")));

        Assert.False(held.All);
        Assert.False(held.Holds(a));
        Assert.Empty(held.Problems);
    }

    [Fact]
    public void Find_BookWithAResultInside_IsHeld()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "001.jpg");
        var b = MakeBook(t.At("작가", "작품B"), "001.jpg");
        var result = MakeBook(Path.Combine(a, "작품A_neko"), "001_jpg.png");
        Own(result, "001_jpg.png", Path.Combine(a, "001.jpg"), 10);

        var held = HeldBooks.Find(Scan(t.At("작가")));

        Assert.True(held.Holds(a));
        Assert.False(held.Holds(b));
    }

    [Fact]
    public void Find_BookAnOwnerPointsAt_IsHeld_WhereverTheResultIs()
    {
        // 결과가 다른 폴더(고정 출력 폴더처럼)에 있어도 주인 기록이 가리키는 원고는 붙듦
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "001.jpg");
        var result = MakeBook(t.At("작가", "번역", "작품A_neko"), "001_jpg.png");
        Own(result, "001_jpg.png", Path.Combine(a, "001.jpg"), 10);

        Assert.True(HeldBooks.Find(Scan(t.At("작가"))).Holds(a));
    }

    [Fact]
    public void Find_ResultWithoutAnyOwnerRecord_HoldsOnlyTheBookAroundIt()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "001.jpg");
        var b = MakeBook(t.At("작가", "작품B"), "001.jpg");
        MakeBook(Path.Combine(a, "작품A_neko"), "001_jpg.png");

        var held = HeldBooks.Find(Scan(t.At("작가")));

        Assert.True(held.Holds(a));
        Assert.False(held.Holds(b));
        Assert.False(held.All);
    }

    [Fact]
    public void Find_UnreadableOwner_HoldsEveryBookOfTheArtist()
    {
        // 주인 기록을 못 읽으면 어느 작품의 결과인지 몰라 그 작가의 작품을 다 붙듦
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "작품A"), "001.jpg");
        var b = MakeBook(t.At("작가", "작품B"), "001.jpg");
        var result = MakeBook(Path.Combine(a, "작품A_neko"), "001_jpg.png");
        Directory.CreateDirectory(Path.Combine(result, ".neko"));
        File.WriteAllText(Path.Combine(result, ".neko", "001_jpg.owner"), "{ 깨진 json");

        var held = HeldBooks.Find(Scan(t.At("작가")));

        Assert.True(held.All);
        Assert.True(held.Holds(b));
        Assert.Single(held.Problems);
    }
}
