using NekoManga.Core.Engine;
using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>SortPlanner — 읽은 언어로 작품이 갈 자리를 정함. 경로 글만 다룸(파일·모델 없음).
/// 자리를 잘못 지으면 번역본이 미번역 폴더로 가거나, 다 옮긴 뒤 다시 찾았을 때 또 옮기려 듦</summary>
public class SortPlannerTests
{
    private const string A = @"C:\lib\작가";
    private static readonly string Translated = Path.Combine(A, "번역");

    private static ArtistBook Book(string relative, ArtistZone zone = ArtistZone.Loose, string? zoneFolder = null, params string[] pages)
    {
        var root = zone == ArtistZone.Loose ? A : Path.Combine(A, zoneFolder ?? zone switch
        {
            ArtistZone.Raw => "미번역", ArtistZone.Translated => "번역", ArtistZone.Uncensored => "무검열", _ => "완료",
        });
        return new ArtistBook(Path.Combine(root, relative), A, zone, root, [.. (pages.Length > 0 ? pages : ["001.jpg"]).Select(p => new BookPage(p, 10, 1))]);
    }

    private static LanguageVerdict Sure(BookLanguage language) => new(language, true);

    private static (SortAction Action, string? Target, SortNote Note) Decide(ArtistBook book, LanguageVerdict verdict, bool held = false, Func<string, bool>? taken = null) =>
        SortPlanner.Decide(book, verdict, held, Translated, taken ?? (_ => false));

    [Theory]
    [InlineData(BookLanguage.Korean, @"번역\작품A")]
    [InlineData(BookLanguage.Japanese, @"미번역\일본어\작품A")]
    [InlineData(BookLanguage.Chinese, @"미번역\중국어\작품A")]
    [InlineData(BookLanguage.English, @"미번역\영어\작품A")]
    public void Decide_LooseSureBook_MovesByLanguage(BookLanguage language, string relativeTarget)
    {
        Assert.Equal((SortAction.Move, Path.Combine(A, relativeTarget), SortNote.None), Decide(Book("작품A"), Sure(language)));
    }

    [Fact]
    public void Decide_NestedLoose_KeepsTheRelativePath() =>
        Assert.Equal(Path.Combine(A, @"미번역\일본어\시리즈\1권"), Decide(Book(@"시리즈\1권"), Sure(BookLanguage.Japanese)).Target);

    [Fact]
    public void Decide_Unsure_Leaves() =>
        Assert.Equal((SortAction.Leave, null, SortNote.Unsure), Decide(Book("작품A"), new LanguageVerdict(BookLanguage.Japanese, false)));

    [Fact]
    public void Decide_UnknownLanguage_Leaves() =>
        // 모르는 언어는 확실하다고 와도 옮길 자리가 없음
        Assert.Equal((SortAction.Leave, null, SortNote.Unsure), Decide(Book("작품A"), Sure(BookLanguage.Unknown)));

    [Fact]
    public void Decide_Held_Leaves_EvenWhenSure() =>
        Assert.Equal((SortAction.Leave, null, SortNote.Held), Decide(Book("작품A"), Sure(BookLanguage.Japanese), held: true));

    [Theory]
    [InlineData(ArtistZone.Uncensored)]
    [InlineData(ArtistZone.Done)]
    public void Decide_FixedZones_Leave(ArtistZone zone) =>
        Assert.Equal((SortAction.Leave, null, SortNote.FixedZone), Decide(Book("작품A", zone), Sure(BookLanguage.Korean)));

    [Fact]
    public void Decide_RawBookAlreadyInItsLanguageFolder_Stays() =>
        Assert.Equal((SortAction.Stay, null, SortNote.None), Decide(Book(@"일본어\작품A", ArtistZone.Raw), Sure(BookLanguage.Japanese)));

    [Fact]
    public void Decide_RawBookInTheWrongLanguageFolder_Moves_WithoutStackingLanguageFolders() =>
        Assert.Equal((SortAction.Move, Path.Combine(A, @"미번역\중국어\작품A"), SortNote.None), Decide(Book(@"일본어\작품A", ArtistZone.Raw), Sure(BookLanguage.Chinese)));

    [Fact]
    public void Decide_RawBookWithoutALanguageFolder_MovesIntoOne() =>
        Assert.Equal(Path.Combine(A, @"미번역\일본어\작품A"), Decide(Book("작품A", ArtistZone.Raw), Sure(BookLanguage.Japanese)).Target);

    [Fact]
    public void Decide_KoreanInRaw_MovesToTranslated() =>
        Assert.Equal((SortAction.Move, Path.Combine(A, @"번역\작품A"), SortNote.None), Decide(Book(@"일본어\작품A", ArtistZone.Raw), Sure(BookLanguage.Korean)));

    [Fact]
    public void Decide_JapaneseInTranslated_MovesToRaw() =>
        Assert.Equal(Path.Combine(A, @"미번역\일본어\작품A"), Decide(Book("작품A", ArtistZone.Translated), Sure(BookLanguage.Japanese)).Target);

    [Fact]
    public void Decide_KoreanAlreadyInATranslatedAlias_Stays()
    {
        // 번역완 폴더에 있는 한국어 작품은 그 폴더가 번역 자리일 때 제자리
        var book = Book("작품A", ArtistZone.Translated, "번역완");

        Assert.Equal(SortAction.Stay, SortPlanner.Decide(book, Sure(BookLanguage.Korean), false, Path.Combine(A, "번역완"), _ => false).Action);
    }

    [Theory]
    [InlineData("일본어", BookLanguage.Japanese)]
    [InlineData("중국어", BookLanguage.Japanese)]
    public void Decide_LanguageFolderThatIsItselfABook_IsLeft(string folder, BookLanguage read)
    {
        // 미번역\일본어에 쪽이 바로 들어 있으면 옮길 이름이 없음 (미번역\일본어\일본어를 만들지 않음)
        Assert.Equal((SortAction.Leave, null, SortNote.FixedZone), Decide(Book(folder, ArtistZone.Raw), Sure(read)));
    }

    [Fact]
    public void Decide_TargetInsideAnotherBooksFolder_IsACollision()
    {
        // 같은 이름의 다른 시리즈 폴더(작품) 안으로 들어가게 되면 섞임
        var foreign = Path.Combine(A, @"미번역\일본어\시리즈");
        var asked = new List<string>();

        var decided = SortPlanner.Decide(Book(@"시리즈\1권"), Sure(BookLanguage.Japanese), false, Translated, _ => false, dir => { asked.Add(dir); return dir == foreign; });

        Assert.Equal((SortAction.Leave, null, SortNote.Collision), decided);
        Assert.Equal([foreign], asked);   // 가는 자리의 윗폴더만 묻고, 언어 폴더(미번역\일본어) 자신은 안 물음
    }

    [Fact]
    public void Decide_DeepTarget_AsksEveryFolderBetweenTheLanguageFolderAndTheBook()
    {
        var asked = new List<string>();

        var decided = SortPlanner.Decide(Book(@"가\나\1권"), Sure(BookLanguage.Korean), false, Translated, _ => false, dir => { asked.Add(dir); return false; });

        Assert.Equal(SortAction.Move, decided.Action);
        Assert.Equal([Path.Combine(Translated, @"가\나"), Path.Combine(Translated, "가")], asked);
    }

    [Fact]
    public void Decide_KoreanInASecondTranslatedAlias_StaysWhereItIs()
    {
        // 번역·번역완이 같이 있어도 번역완의 한국어 작품을 번역으로 옮기지 않음 (제 폴더가 번역 자리)
        var book = Book("작품A", ArtistZone.Translated, "번역완");

        Assert.Equal((SortAction.Stay, null, SortNote.None), Decide(book, Sure(BookLanguage.Korean)));
    }

    [Fact]
    public void Decide_LanguageFolderNameAsALooseBook_IsNotStripped()
    {
        // 언어 폴더를 떼는 것은 미번역 자리에서만 — 섞인 작품의 윗폴더 이름이 '일본어'여도 그대로 지킴
        Assert.Equal(Path.Combine(A, @"미번역\일본어\일본어\작품A"), Decide(Book(@"일본어\작품A"), Sure(BookLanguage.Japanese)).Target);
    }

    [Fact]
    public void Decide_ZoneFolderItselfIsTheBook_Leaves()
    {
        // 미번역 폴더에 쪽이 바로 들어 있으면 옮길 이름이 없음
        var book = new ArtistBook(Path.Combine(A, "미번역"), A, ArtistZone.Raw, Path.Combine(A, "미번역"), [new BookPage("001.jpg", 10, 1)]);

        Assert.Equal((SortAction.Leave, null, SortNote.FixedZone), Decide(book, Sure(BookLanguage.Japanese)));
    }

    [Fact]
    public void Decide_TargetTaken_LeavesAsCollision()
    {
        var target = Path.Combine(A, @"미번역\일본어\작품A");

        Assert.Equal((SortAction.Leave, null, SortNote.Collision), Decide(Book("작품A"), Sure(BookLanguage.Japanese), taken: p => p == target));
    }

    [Fact]
    public void Decide_TargetOver260_LeavesAsTooLong()
    {
        // 지금은 260자 안인데 옮기면 넘게 되는 작품은 안 옮김 (탐색기로 못 열게 됨)
        var name = new string('가', 236);
        var book = Book(name, pages: "001.jpg");
        Assert.True(book.PagePath(0).Length < 260);

        Assert.Equal((SortAction.Leave, null, SortNote.TooLong), Decide(book, Sure(BookLanguage.Japanese)));
    }

    [Fact]
    public void Decide_AlreadyTooLong_StillMoves()
    {
        // 원래부터 넘던 작품은 옮겨도 더 나빠지지 않음
        var book = Book(new string('가', 250), pages: "001.jpg");
        Assert.True(book.PagePath(0).Length >= 260);

        Assert.Equal(SortAction.Move, Decide(book, Sure(BookLanguage.Korean)).Action);
    }

    [Fact]
    public void TranslatedDir_UsesAnExistingAlias_OrTheFirstName()
    {
        Assert.Equal(Path.Combine(A, "번역완"), SortPlanner.TranslatedDir(A, d => d == Path.Combine(A, "번역완")));
        Assert.Equal(Path.Combine(A, "번역"), SortPlanner.TranslatedDir(A, d => d == Path.Combine(A, "번역") || d == Path.Combine(A, "번역완료")));
        Assert.Equal(Path.Combine(A, "번역"), SortPlanner.TranslatedDir(A, _ => false));
    }

    private static ScanResult ScanOf(bool childHoldsZone, params ArtistBook[] books) =>
        new(books, [], false, childHoldsZone, [], new HashSet<string>());

    [Fact]
    public void LooksLikeCollection_WhenHalfTheLooseBooksAreNested()
    {
        // 섞인 작품의 절반 이상(둘 이상)이 한 겹 더 안쪽 = 작가 폴더가 아니라 모음 폴더를 고른 것
        Assert.True(SortPlanner.LooksLikeCollection(ScanOf(false, Book(@"작가X\작품1"), Book(@"작가X\작품2"), Book(@"작가Y\작품3"), Book("작품4"))));
        Assert.False(SortPlanner.LooksLikeCollection(ScanOf(false, Book(@"시리즈\1권"), Book("작품2"), Book("작품3"))));   // 안쪽은 하나뿐
        Assert.False(SortPlanner.LooksLikeCollection(ScanOf(false, Book(@"시리즈\1권"), Book(@"시리즈\2권"), Book("작품3"), Book("작품4"), Book("작품5"))));   // 절반 미만
        Assert.False(SortPlanner.LooksLikeCollection(ScanOf(false, Book(@"시리즈\1권"), Book("작품2"))));   // 절반이어도 안쪽이 하나뿐이면 아님
        Assert.False(SortPlanner.LooksLikeCollection(ScanOf(false)));
    }

    [Fact]
    public void LooksLikeCollection_WhenAChildHoldsAZoneFolder() =>
        Assert.True(SortPlanner.LooksLikeCollection(ScanOf(true, Book("작품1"))));

    [Fact]
    public void LooksLikeCollection_IgnoresNestedBooksInsideZoneFolders() =>
        // 자리 폴더 안의 안쪽 작품(미번역\일본어\작품)은 모음 폴더의 표시가 아님
        Assert.False(SortPlanner.LooksLikeCollection(ScanOf(false, Book(@"일본어\작품1", ArtistZone.Raw), Book(@"일본어\작품2", ArtistZone.Raw))));
}
