using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.HashTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>EditionMatcher — 쪽 지문으로 '번역된 판이 있는 미번역본'과 '같은 원고의 미번역본 여러 벌'을 가림. 지문은 손으로 지음(그림·모델 없음).
/// 잘못 묶으면 번역이 빠지고(건너뛴 벌에만 있는 쪽), 못 묶으면 같은 작품을 두 번 번역함</summary>
public class EditionMatcherTests
{
    private const string A = @"C:\lib\작가";

    /// <summary>번호 범위의 그림 쪽 (edit를 주면 같은 그림의 다른 판 — 글·검열이 다른 것)</summary>
    private static List<PageHash?> Pages(Range ids, int edit = 0)
    {
        var (start, length) = ids.GetOffsetAndLength(int.MaxValue);
        return [.. Enumerable.Range(start, length).Select(id => (PageHash?)Picture(id, edit))];
    }

    private static EditionBook Book(string name, BookLanguage language, List<PageHash?> pages, bool sure = true, bool uncensored = false, bool translated = false, bool queued = true) =>
        new(Path.Combine(A, name), language, sure, uncensored, translated, pages, queued);

    private static EditionNote? NoteOf(Dictionary<string, EditionNote> notes, string name) => notes.GetValueOrDefault(Path.Combine(A, name));

    private static EditionNote Has(string name) => new(EditionKind.HasTranslation, Path.Combine(A, name));
    private static EditionNote Same(string name) => new(EditionKind.SameWork, Path.Combine(A, name));

    // ── 번역된 판이 있는 미번역본 ──

    [Fact]
    public void Match_RawInsideAKoreanEdition_HasTranslation()
    {
        var notes = EditionMatcher.Match([
            Book("원본", BookLanguage.Japanese, Pages(1..21)),
            Book("한국어판", BookLanguage.Korean, Pages(1..21, edit: 1)),
        ]);

        Assert.Equal(Has("한국어판"), NoteOf(notes, "원본"));
        Assert.Null(NoteOf(notes, "한국어판"));   // 번역본 자신에는 꼬리표 없음
    }

    [Fact]
    public void Match_EditionWithExtraPages_StillContainsTheRaw()
    {
        // 번역본에 크레딧 쪽이 더 있어도 원본의 쪽이 다 들어 있으면 번역된 판
        var edition = Pages(1..21, edit: 1);
        edition.Insert(0, Picture(900));
        edition.Add(Picture(901));

        var notes = EditionMatcher.Match([Book("원본", BookLanguage.Japanese, Pages(1..21)), Book("한국어판", BookLanguage.Korean, edition)]);

        Assert.Equal(Has("한국어판"), NoteOf(notes, "원본"));
    }

    [Fact]
    public void Match_EditionHoldingOnlyPartOfTheRaw_IsNotATranslationOfIt()
    {
        // 한국어판 20쪽·원본 26쪽: 원본의 여섯 쪽은 번역본에 없음 → 번역해야 함
        var notes = EditionMatcher.Match([Book("원본", BookLanguage.Japanese, Pages(1..27)), Book("한국어판", BookLanguage.Korean, Pages(1..21, edit: 1))]);

        Assert.Null(NoteOf(notes, "원본"));
    }

    [Fact]
    public void Match_BookTranslatedByNekoManga_IsMarked_AndCountsAsAnEdition()
    {
        // 번역이 끝난 무검열 일본어판 + 같은 원고의 검열 일본어판: 검열판은 번역된 판이 있음
        var notes = EditionMatcher.Match([
            Book("무검열판", BookLanguage.Japanese, Pages(1..21), uncensored: true, translated: true),
            Book("검열판", BookLanguage.Japanese, Pages(1..21, edit: 2)),
        ]);

        Assert.Equal(new EditionNote(EditionKind.Translated, null), NoteOf(notes, "무검열판"));
        Assert.Equal(Has("무검열판"), NoteOf(notes, "검열판"));
    }

    [Fact]
    public void Match_TranslatedBookOfUnknownLanguage_IsStillMarked()
    {
        // 번역이 끝난 작품은 글을 안 읽었어도(언어 모름) 번역된 판
        var notes = EditionMatcher.Match([
            Book("끝난 작품", BookLanguage.Unknown, Pages(1..21), sure: false, translated: true),
            Book("원본", BookLanguage.Chinese, Pages(1..21, edit: 2)),
        ]);

        Assert.Equal(EditionKind.Translated, NoteOf(notes, "끝난 작품")!.Kind);
        Assert.Equal(Has("끝난 작품"), NoteOf(notes, "원본"));
    }

    [Fact]
    public void Match_UncensoredRaw_IsNotSkippedBecauseOfACensoredKoreanEdition()
    {
        // 무검열 원본 + 검열된 한국어판: 무검열판을 검열판 때문에 건너뛰지 않음 (번역해야 무검열 한국어판이 생김)
        var notes = EditionMatcher.Match([
            Book("무검열 원본", BookLanguage.Chinese, Pages(1..21), uncensored: true),
            Book("한국어판", BookLanguage.Korean, Pages(1..21, edit: 1)),
        ]);

        Assert.Empty(notes);
    }

    [Fact]
    public void Match_UncensoredRaw_WithAnUncensoredEdition_HasTranslation()
    {
        // 번역된 판도 무검열 표시면 그 원본은 번역할 필요가 없음
        var notes = EditionMatcher.Match([
            Book("무검열 원본", BookLanguage.Chinese, Pages(1..21), uncensored: true),
            Book("무검열 한국어판", BookLanguage.Korean, Pages(1..21, edit: 1), uncensored: true),
            Book("검열 한국어판", BookLanguage.Korean, Pages(1..21, edit: 2)),
        ]);

        Assert.Equal(Has("무검열 한국어판"), NoteOf(notes, "무검열 원본"));
    }

    [Fact]
    public void Match_TwoEditions_NamesTheKoreanOneFirst()
    {
        var notes = EditionMatcher.Match([
            Book("가 번역 끝", BookLanguage.Japanese, Pages(1..21, edit: 3), translated: true),
            Book("나 한국어판", BookLanguage.Korean, Pages(1..21, edit: 1)),
            Book("원본", BookLanguage.Japanese, Pages(1..21)),
        ]);

        Assert.Equal(Has("나 한국어판"), NoteOf(notes, "원본"));
    }

    [Theory]
    [InlineData(BookLanguage.English)]
    [InlineData(BookLanguage.Korean)]
    [InlineData(BookLanguage.Unknown)]
    public void Match_OnlyJapaneseAndChineseBooksGetNotes(BookLanguage language)
    {
        var notes = EditionMatcher.Match([Book("이 작품", language, Pages(1..21)), Book("한국어판", BookLanguage.Korean, Pages(1..21, edit: 1))]);

        Assert.Null(NoteOf(notes, "이 작품"));
    }

    [Fact]
    public void Match_UnsureBooks_AreNeitherRawNorEdition()
    {
        var notes = EditionMatcher.Match([
            Book("확실하지 않은 원본", BookLanguage.Japanese, Pages(1..21), sure: false),
            Book("확실하지 않은 한국어판", BookLanguage.Korean, Pages(1..21, edit: 1), sure: false),
            Book("원본", BookLanguage.Japanese, Pages(1..21, edit: 2)),
        ]);

        Assert.Empty(notes);
    }

    // ── 같은 원고의 미번역본 여러 벌 ──

    [Fact]
    public void Match_TwoCopiesOfTheSameRaw_KeepsTheJapaneseOne()
    {
        // 이름 차례로는 중국어판이 앞서지만 일본어가 먼저
        var notes = EditionMatcher.Match([
            Book("가 중국어판", BookLanguage.Chinese, Pages(1..21, edit: 1)),
            Book("나 일본어판", BookLanguage.Japanese, Pages(1..21)),
        ]);

        Assert.Null(NoteOf(notes, "나 일본어판"));
        Assert.Equal(Same("나 일본어판"), NoteOf(notes, "가 중국어판"));
    }

    [Fact]
    public void Match_UncensoredCopy_IsKeptOverTheCensoredOne()
    {
        // 무검열 표시가 일본어·쪽 수보다 앞섬
        var notes = EditionMatcher.Match([
            Book("일본어 검열판", BookLanguage.Japanese, Pages(1..21)),
            Book("중국어 무검열판", BookLanguage.Chinese, Pages(1..21, edit: 1), uncensored: true),
        ]);

        Assert.Null(NoteOf(notes, "중국어 무검열판"));
        Assert.Equal(Same("중국어 무검열판"), NoteOf(notes, "일본어 검열판"));
    }

    [Fact]
    public void Match_SameLanguageCopies_KeepTheOneWithMorePages_ThenTheBiggerPictures_ThenTheName()
    {
        var more = Pages(1..21);
        more.Add(Picture(700));
        var small = Pages(1..21, edit: 2).Select(p => (PageHash?)Sized(p!, 800, 1100)).ToList();

        var byPages = EditionMatcher.Match([Book("스무 쪽", BookLanguage.Japanese, Pages(1..21, edit: 1)), Book("스물한 쪽", BookLanguage.Japanese, more)]);
        var bySize = EditionMatcher.Match([Book("작은 그림", BookLanguage.Japanese, small), Book("큰 그림", BookLanguage.Japanese, Pages(1..21))]);
        var byName = EditionMatcher.Match([Book("판 10", BookLanguage.Japanese, Pages(1..21, edit: 1)), Book("판 2", BookLanguage.Japanese, Pages(1..21))]);

        Assert.Equal(Same("스물한 쪽"), NoteOf(byPages, "스무 쪽"));
        Assert.Equal(Same("큰 그림"), NoteOf(bySize, "작은 그림"));
        Assert.Equal(Same("판 2"), NoteOf(byName, "판 10"));   // 자연 정렬로 앞선 이름
    }

    [Fact]
    public void Match_SmallerUncensoredCopy_DoesNotSkipTheBiggerCensoredOne()
    {
        // 무검열판 20쪽 ⊂ 검열판 26쪽: 검열판에는 무검열판에 없는 쪽이 있고, 무검열판은 검열판 때문에 건너뛰지 않음 → 둘 다 번역
        var notes = EditionMatcher.Match([
            Book("검열판", BookLanguage.Japanese, Pages(1..27)),
            Book("무검열판", BookLanguage.Japanese, Pages(1..21, edit: 1), uncensored: true),
        ]);

        Assert.Empty(notes);
    }

    [Fact]
    public void Match_SmallerCopyInsideABiggerOne_IsSkipped()
    {
        var notes = EditionMatcher.Match([Book("앞 스무 쪽", BookLanguage.Japanese, Pages(1..21, edit: 1)), Book("전체", BookLanguage.Japanese, Pages(1..27))]);

        Assert.Equal(Same("전체"), NoteOf(notes, "앞 스무 쪽"));
        Assert.Null(NoteOf(notes, "전체"));
    }

    [Fact]
    public void Match_ChainOfCopies_OnlyABookThatIsTranslatedCanBeTheReason()
    {
        // 가 = 1~30 (30쪽) · 나 = 1~27 + 다른 세 쪽 (30쪽 — 27쪽이 가에 있어 가 때문에 건너뜀)
        // 다 = 1~17 + 그 세 쪽 (20쪽 — 나 안에는 다 있지만 가에는 17쪽뿐이라 85%)
        var na = Pages(1..28, edit: 1);
        na.AddRange(Pages(100..103));
        var da = Pages(1..18, edit: 2);
        da.AddRange(Pages(100..103, edit: 2));

        var notes = EditionMatcher.Match([Book("가", BookLanguage.Japanese, Pages(1..31)), Book("나", BookLanguage.Japanese, na), Book("다", BookLanguage.Japanese, da)]);

        Assert.Null(NoteOf(notes, "가"));
        Assert.Equal(Same("가"), NoteOf(notes, "나"));
        Assert.Null(NoteOf(notes, "다"));   // 다를 품은 나는 번역되지 않는 판이라 근거가 못 됨 (다에만 있는 쪽이 번역에서 빠지면 안 됨)
    }

    [Fact]
    public void Match_ThreeCopies_AllButTheLeaderPointAtTheLeader()
    {
        var notes = EditionMatcher.Match([
            Book("중국어판", BookLanguage.Chinese, Pages(1..21, edit: 1)),
            Book("일본어판 가", BookLanguage.Japanese, Pages(1..21)),
            Book("일본어판 나", BookLanguage.Japanese, Pages(1..21, edit: 2)),
        ]);

        Assert.Null(NoteOf(notes, "일본어판 가"));
        Assert.Equal(Same("일본어판 가"), NoteOf(notes, "일본어판 나"));
        Assert.Equal(Same("일본어판 가"), NoteOf(notes, "중국어판"));
    }

    [Fact]
    public void Match_CopyOfABookThatHasATranslation_IsAlsoTranslated_NotJustTheSameWork()
    {
        // 한국어판이 있는 원고의 두 벌: 둘 다 '한국어판 있음'
        var notes = EditionMatcher.Match([
            Book("일본어판", BookLanguage.Japanese, Pages(1..21)),
            Book("중국어판", BookLanguage.Chinese, Pages(1..21, edit: 2)),
            Book("한국어판", BookLanguage.Korean, Pages(1..21, edit: 1)),
        ]);

        Assert.Equal(Has("한국어판"), NoteOf(notes, "일본어판"));
        Assert.Equal(Has("한국어판"), NoteOf(notes, "중국어판"));
    }

    [Fact]
    public void Match_RawThatWillNeverBeTranslated_IsNotAReasonToSkipItsCopy()
    {
        // 완료 폴더의 일본어판은 번역 줄에 안 들어감 — 그것 때문에 새로 받은 같은 작품을 건너뛰면 그 작품은 영영 번역이 안 됨
        var notes = EditionMatcher.Match([
            Book("완료 폴더의 판", BookLanguage.Japanese, Pages(1..23), queued: false),
            Book("새로 받은 판", BookLanguage.Japanese, Pages(1..21, edit: 1)),
        ]);

        Assert.Empty(notes);
    }

    [Fact]
    public void Match_KoreanEditionThatIsNotQueued_StillCountsAsATranslation()
    {
        // 번역 줄에 안 드는 자리(완료)의 한국어판도 번역된 판
        var notes = EditionMatcher.Match([
            Book("완료 폴더의 한국어판", BookLanguage.Korean, Pages(1..21, edit: 1), queued: false),
            Book("원본", BookLanguage.Japanese, Pages(1..21)),
        ]);

        Assert.Equal(Has("완료 폴더의 한국어판"), NoteOf(notes, "원본"));
    }

    [Fact]
    public void Match_UncensoredRaw_IsNotSkippedBecauseOfACensoredBookTranslatedByNekoManga()
    {
        // 번역이 끝난 검열판 + 무검열 원본: 무검열판은 그것 때문에 건너뛰지 않음
        var notes = EditionMatcher.Match([
            Book("번역이 끝난 검열판", BookLanguage.Japanese, Pages(1..21, edit: 1), translated: true),
            Book("무검열 원본", BookLanguage.Japanese, Pages(1..21), uncensored: true),
        ]);

        Assert.Null(NoteOf(notes, "무검열 원본"));
        Assert.Equal(EditionKind.Translated, NoteOf(notes, "번역이 끝난 검열판")!.Kind);
    }

    // ── 못 견주는 작품 ──

    [Fact]
    public void Match_BookWithAnUnreadablePage_IsNotCompared()
    {
        var broken = Pages(1..21);
        broken[5] = null;

        var notes = EditionMatcher.Match([Book("못 읽는 쪽이 있는 원본", BookLanguage.Japanese, broken), Book("한국어판", BookLanguage.Korean, Pages(1..21, edit: 1))]);

        Assert.Empty(notes);
    }

    [Fact]
    public void Match_BooksWithFewerThanThreePicturePages_AreNotCompared()
    {
        List<PageHash?> two = [Picture(1), Picture(2), Blank(), Blank()];
        List<PageHash?> twoKorean = [Picture(1, 1), Picture(2, 1), Blank(), Blank()];

        var notes = EditionMatcher.Match([Book("두 쪽 원본", BookLanguage.Japanese, two), Book("두 쪽 한국어판", BookLanguage.Korean, twoKorean)]);

        Assert.Empty(notes);
    }

    [Fact]
    public void Match_DifferentWorks_GetNoNotes()
    {
        var notes = EditionMatcher.Match([
            Book("작품 가", BookLanguage.Japanese, Pages(1..21)),
            Book("작품 나", BookLanguage.Japanese, Pages(300..321)),
            Book("다른 작품의 한국어판", BookLanguage.Korean, Pages(500..521)),
        ]);

        Assert.Empty(notes);
    }

    [Fact]
    public void Match_NoBooks_IsEmpty() => Assert.Empty(EditionMatcher.Match([]));

    // ── 지문을 뽑을 작품·무검열 표시 ──

    [Theory]
    [InlineData(BookLanguage.Japanese, true, false, true)]
    [InlineData(BookLanguage.Chinese, true, false, true)]
    [InlineData(BookLanguage.Korean, true, false, true)]
    [InlineData(BookLanguage.English, true, false, false)]
    [InlineData(BookLanguage.Japanese, false, false, false)]
    [InlineData(BookLanguage.Unknown, false, true, true)]
    public void Takes_OnlyBooksThatCanBeARawOrAnEdition(BookLanguage language, bool sure, bool translated, bool expected) =>
        Assert.Equal(expected, EditionMatcher.Takes(language, sure, translated));

    [Theory]
    [InlineData(@"무검열\작품", ArtistZone.Uncensored, true)]
    [InlineData(@"무삭제\작품", ArtistZone.Uncensored, true)]   // 낱말 목록에 없는 자리 이름 — 자리로만 앎
    [InlineData(@"작품 [무수정]", ArtistZone.Loose, true)]
    [InlineData(@"작품 (Uncensored)", ArtistZone.Loose, true)]
    [InlineData(@"미번역\일본어\作品 無修正版", ArtistZone.Raw, true)]
    [InlineData(@"노모자이크 모음\작품", ArtistZone.Loose, true)]
    [InlineData(@"작품 decensored", ArtistZone.Loose, true)]
    [InlineData(@"작품", ArtistZone.Loose, false)]
    [InlineData(@"미번역\작품", ArtistZone.Raw, false)]
    public void IsUncensored_ByZoneOrByAWordInThePath(string relative, ArtistZone zone, bool expected)
    {
        var book = new ArtistBook(Path.Combine(A, relative), A, zone, zone == ArtistZone.Loose ? A : Path.Combine(A, relative.Split('\\')[0]), [new BookPage("001.jpg", 10, 1)]);

        Assert.Equal(expected, EditionMatcher.IsUncensored(book));
    }
}
