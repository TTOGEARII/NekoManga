using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>TranslatedBooks — NekoManga 번역이 끝난 작품을 결과 폴더의 주인 기록으로 찾음(파일이 있는지·기록만 봄 — 그림·모델 없음).
/// 덜 끝난 작품을 끝났다고 보면 '번역된 판'의 근거가 되어 다른 벌의 번역까지 빠짐</summary>
public class TranslatedBooksTests
{
    private static HashSet<string> Done(TempDir t) => TranslatedBooks.Find(Scan(t.At("작가")));

    [Fact]
    public void Find_ResultInsideTheBook_WithEveryPage_AndLettering_IsDone()
    {
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), "001.jpg", "002.png", "003.webp");
        TranslateInto(Path.Combine(book, "작품_neko"), book);

        Assert.Equal([book], Done(t));
    }

    [Fact]
    public void Find_ResultMovedElsewhere_StillBelongsToTheBookItsRecordsPointAt()
    {
        // 결과 폴더를 다른 데 모아 둔 짜임 (무검열\번역완료\작품_neko): 주인 기록이 원고를 가리킴
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "무검열", "작품"), 5);
        var other = MakeBook(t.At("작가", "무검열", "다른 작품"), 5);
        TranslateInto(t.At("작가", "무검열", "번역완료", "작품_neko"), book);

        Assert.Equal([book], Done(t));
        Assert.DoesNotContain(other, Done(t));
    }

    [Fact]
    public void Find_OnePageWithoutAResult_IsNotDone()
    {
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 5);
        TranslateInto(Path.Combine(book, "작품_neko"), book, skip: page => page == "004.jpg");

        Assert.Empty(Done(t));
    }

    [Fact]
    public void Find_ResultsWithoutAnyLettering_AreNotATranslation()
    {
        // 검열 제거만 돌린 결과(식자 정보 없음)
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 5);
        TranslateInto(Path.Combine(book, "작품_neko"), book, lettered: false);

        Assert.Empty(Done(t));
    }

    [Fact]
    public void Find_PageKeptAsItIs_CountsAsAResult()
    {
        // 글이 없거나 제목 쪽이라 원본 그대로 둔 쪽은 결과가 png가 아니라 원고의 확장자 — 그래도 그 쪽의 결과
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), "001.webp", "002.webp", "003.webp");
        TranslateInto(Path.Combine(book, "작품_neko"), book, asIs: page => page == "001.webp");

        Assert.Equal([book], Done(t));
        Assert.True(File.Exists(Path.Combine(book, "작품_neko", "001_webp.webp")));
    }

    [Fact]
    public void Find_RecordThatCannotBeRead_IsNotDone()
    {
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 3);
        var result = Path.Combine(book, "작품_neko");
        TranslateInto(result, book);
        File.WriteAllText(Path.Combine(result, ".neko", "002_jpg.owner"), "{깨진 기록");

        Assert.Empty(Done(t));
    }

    [Fact]
    public void Find_MostPagesWithoutLettering_IsNotDone()
    {
        // 번역기가 중간에 막혀 뒤쪽은 검열 제거만 저장된 작품: 결과는 쪽마다 있지만 식자 정보가 절반에 못 미침 → 덜 끝난 것
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 10);
        TranslateInto(Path.Combine(book, "작품_neko"), book, letteredPages: 4);

        Assert.Empty(Done(t));
    }

    [Fact]
    public void Find_HalfThePagesLettered_IsDone()
    {
        // 글 없는 쪽이 많은 작품도 절반이 식자됐으면 번역한 것
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 10);
        TranslateInto(Path.Combine(book, "작품_neko"), book, letteredPages: 5);

        Assert.Equal([book], Done(t));
    }

    [Fact]
    public void Find_BookWithAPageNekoMangaDoesNotTake_IsNotDone()
    {
        // .gif는 작품의 쪽이지만 번역 줄이 못 받아 결과가 안 생김 — 끝났다고 보지 않음 (조심스러운 쪽)
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), "001.jpg", "002.jpg", "003.gif");
        TranslateInto(Path.Combine(book, "작품_neko"), book, skip: page => page.EndsWith(".gif", StringComparison.Ordinal));

        Assert.Empty(Done(t));
    }

    [Fact]
    public void Find_TwoResultFolders_NeitherComplete_DoNotAddUp()
    {
        // 검열 제거만 다 돌린 결과 + 반만 번역한 결과: 합쳐서 끝난 것으로 치지 않음
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 6);
        TranslateInto(Path.Combine(book, "작품_neko"), book, lettered: false);
        TranslateInto(t.At("작가", "따로 둔 결과", "작품_neko"), book, skip: page => string.CompareOrdinal(page, "003.jpg") > 0);

        Assert.Empty(Done(t));
    }

    [Fact]
    public void Find_MovedBook_IsMatchedByContent_ThroughTheGivenHashFunction()
    {
        // 번역한 뒤 작품 폴더를 옮기면 주인 기록의 경로가 안 맞음 — 이름·길이·내용 지문으로 맞댐 (지문은 받은 함수로 — 정리기가 캐시를 꽂음)
        using var t = new TempDir();
        var book = MakeBook(t.At("작가", "작품"), 4);
        TranslateInto(Path.Combine(book, "작품_neko"), book, sourceAs: page => Path.Combine(t.At("옛 자리", "작품"), Path.GetFileName(page)));
        var hashed = new List<string>();

        var done = TranslatedBooks.Find(Scan(t.At("작가")), default, file => { hashed.Add(file); return NekoResults.HashOf(file); });

        Assert.Equal([book], done);
        Assert.Equal(4, hashed.Count);
    }

    [Fact]
    public void Find_NoResults_IsEmpty()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "작품"), 3);

        Assert.Empty(Done(t));
    }
}
