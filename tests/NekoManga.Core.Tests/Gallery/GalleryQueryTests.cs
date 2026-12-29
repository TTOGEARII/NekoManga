using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>찾기 칸의 글 풀기 — 종류:이름을 빈칸으로 늘어놓은 것, 작품 번호, 붙여 넣은 작품 주소.
/// 잘못 풀면 없는 이름의 목록을 청해 '찾은 작품이 없다'만 보이고 까닭을 모름</summary>
public class GalleryQueryTests
{
    private static GalleryTerm Term(GalleryTermKind kind, string name, bool exclude = false) => new(kind, name, exclude);

    [Fact]
    public void Parse_SeveralTerms_NamesMayHaveSpaces()
    {
        var q = GalleryQuery.Parse("  female:Dark_Skin artist:foo bar  -male:glasses series:\"re: zero\" type:manga ");

        Assert.Null(q.Problem);
        Assert.Null(q.OpenId);
        Assert.Equal([Term(GalleryTermKind.Female, "dark skin"), Term(GalleryTermKind.Artist, "foo bar"), Term(GalleryTermKind.Male, "glasses", exclude: true),
            Term(GalleryTermKind.Series, "re: zero"), Term(GalleryTermKind.Type, "manga")], q.Terms);
    }

    [Theory]
    [InlineData("artist: foo", "foo")]              // 쌍점 뒤에 빈칸을 넣음
    [InlineData("artist:foo   bar", "foo bar")]
    [InlineData("ARTIST:Foo", "foo")]
    [InlineData("artist:a:b", "a:b")]               // 이름 안의 쌍점
    [InlineData("artist:\"foo  bar\"", "foo bar")]
    public void Parse_OneArtist(string text, string name) => Assert.Equal([Term(GalleryTermKind.Artist, name)], GalleryQuery.Parse(text).Terms);

    [Fact]
    public void Parse_Nothing_IsTheNewWorks()
    {
        var q = GalleryQuery.Parse("   ");

        Assert.Empty(q.Terms);
        Assert.Null(q.Problem);
        Assert.Null(q.OpenId);
    }

    [Theory]
    [InlineData("1234567", 1234567)]
    [InlineData(" #1234567 ", 1234567)]
    [InlineData("https://gallery.example/doujinshi/제목-12-日本語-1234567.html#3", 1234567)]
    [InlineData("gallery.example/reader/1234567.html?x=1#2", 1234567)]
    [InlineData("https://gallery.example/galleries/1234567", 1234567)]
    public void Parse_NumberOrAddress_OpensThatWork(string text, int id)
    {
        var q = GalleryQuery.Parse(text);

        Assert.Equal(id, q.OpenId);
        Assert.Null(q.Problem);
        Assert.Empty(q.Terms);
    }

    [Fact]
    public void Parse_WordsWithoutAKind_AreSearchedAnywhere()
    {
        var q = GalleryQuery.Parse("Dragon  quest -elf rider female:dark_skin artist:foo bar -sequel");

        Assert.Null(q.Problem);
        Assert.Equal([Term(GalleryTermKind.Word, "dragon"), Term(GalleryTermKind.Word, "quest"), Term(GalleryTermKind.Word, "elf", exclude: true), Term(GalleryTermKind.Word, "rider"),
            Term(GalleryTermKind.Female, "dark skin"), Term(GalleryTermKind.Artist, "foo bar"),   // 종류 뒤의 낱말은 전처럼 그 이름의 것
            Term(GalleryTermKind.Word, "sequel", exclude: true)], q.Terms);
    }

    [Theory]
    [InlineData("\"dark elf\"")]          // 사이트의 찾아보기는 낱말 하나씩이라 묶어도 나뉨
    [InlineData("word:dark_elf")]
    [InlineData("word:\"dark elf\"")]
    [InlineData("WORD:Dark elf")]
    [InlineData("word: dark elf")]        // 쌍점 뒤에 빈칸을 넣음
    public void Parse_Words_AreTakenOneByOne(string text) =>
        Assert.Equal([Term(GalleryTermKind.Word, "dark"), Term(GalleryTermKind.Word, "elf")], GalleryQuery.Parse(text).Terms);

    [Theory]
    [InlineData("Dragon quest female:dark_skin", "dragon quest female:dark_skin")]
    [InlineData("artist:foo bar  word:dragon -elf", "dragon -elf artist:foo_bar")]   // 낱말을 앞으로 (뒤에 두면 앞 이름에 이어짐)
    [InlineData("word:12", "word:12")]                  // 그것만 적으면 작품 번호로 읽힘
    [InlineData("word:12 monkeys", "12 monkeys")]        // 다른 말과 같이면 그냥 적어도 됨
    [InlineData("dragon -12", "dragon -12")]
    [InlineData("-12", "-12")]
    [InlineData("word:re:zero", "word:re:zero")]        // 그냥 적으면 종류로 읽힘
    [InlineData("word:a.b/c", "word:a.b/c")]            // 그냥 적으면 주소로 읽힘
    [InlineData("word:--x", "word:--x")]
    [InlineData("-word:--x", "-word:--x")]
    [InlineData("artist:\"re:zero\"", "artist:re:zero")]
    [InlineData("  ", "")]
    public void Text_OfTheWholeSearch_ParsesBackToTheSame(string typed, string text)
    {
        var q = GalleryQuery.Parse(typed);

        Assert.Equal(text, q.Text);
        Assert.Equal(text, GalleryQuery.Parse(q.Text).Text);
        Assert.Equal(q.Terms.OrderBy(t => t.ToString()), GalleryQuery.Parse(q.Text).Terms.OrderBy(t => t.ToString()));
    }

    [Theory]
    [InlineData("-")]                                   // 뺄 낱말이 없음
    [InlineData("word:")]
    [InlineData("artst:foo")]                           // 종류의 오타
    [InlineData("female:foo artst:bar")]
    [InlineData("artist:")]                             // 이름이 없음
    [InlineData("artist: female:x")]
    [InlineData("https://gallery.example/index.html")]  // 작품의 주소가 아님
    [InlineData("99999999999")]                         // 번호라기엔 너무 김
    public void Parse_WhatItCannotRead_SaysWhy(string text)
    {
        var q = GalleryQuery.Parse(text);

        Assert.False(string.IsNullOrWhiteSpace(q.Problem));
        Assert.Null(q.OpenId);
        Assert.Empty(q.Terms);   // 풀다 만 말로 찾지 않음
    }

    [Theory]
    [InlineData("female:zz_ban")]
    [InlineData("male:zz_ban")]
    [InlineData("tag:zz_ban")]
    [InlineData("artist:aoi female:zz_ban")]
    [InlineData("zq")]
    [InlineData("word:zq")]
    [InlineData("vex lot")]           // 둘로 나눠 적은 낱말
    [InlineData("lot vex")]
    public void Parse_ABannedTagOrWord_IsNotSearched(string text)
    {
        using var ban = GalleryTestHelpers.Banned(tags: ["zz ban"], words: ["zq", "vex lot"]);
        var q = GalleryQuery.Parse(text);

        Assert.Equal(GalleryBan.Text, q.Problem);
        Assert.Empty(q.Terms);
    }

    [Theory]
    [InlineData("-female:zz_ban")]    // 빼는 말로는 씀
    [InlineData("artist:zz_ban")]     // 태그가 아닌 이름
    [InlineData("-zq")]
    public void Parse_ABannedName_LeftOutOrOfAnotherKind_IsSearched(string text)
    {
        using var ban = GalleryTestHelpers.Banned(tags: ["zz ban"], words: ["zq"]);
        var q = GalleryQuery.Parse(text);

        Assert.Null(q.Problem);
        Assert.NotEmpty(q.Terms);
    }

    [Theory]
    [InlineData("artist:foo bar", "artist/foo%20bar-japanese.nozomi")]
    [InlineData("group:foo", "group/foo-japanese.nozomi")]
    [InlineData("series:foo", "series/foo-japanese.nozomi")]
    [InlineData("character:foo", "character/foo-japanese.nozomi")]
    [InlineData("tag:foo", "tag/foo-japanese.nozomi")]
    [InlineData("female:dark skin", "tag/female%3Adark%20skin-japanese.nozomi")]
    [InlineData("male:foo", "tag/male%3Afoo-japanese.nozomi")]
    [InlineData("type:manga", "type/manga-japanese.nozomi")]
    public void ListPath_OfEachKind(string text, string expected) => Assert.Equal(expected, GalleryQuery.Parse(text).Terms.Single().ListPath("japanese"));

    [Theory]
    [InlineData("female:dark skin", "female:dark_skin")]
    [InlineData("-artist:\"foo bar\"", "-artist:foo_bar")]
    public void Text_CanBeTypedBack(string text, string expected)
    {
        var term = GalleryQuery.Parse(text).Terms.Single();

        Assert.Equal(expected, term.Text);
        Assert.Equal(term, GalleryQuery.Parse(term.Text).Terms.Single());   // 태그 단추가 찾기 칸에 넣는 글 — 다시 풀면 같은 말
    }

    [Theory]
    [InlineData("ja,zh", new[] { "japanese", "chinese" })]
    [InlineData("ja", new[] { "japanese" })]
    [InlineData("zh", new[] { "chinese" })]
    [InlineData("en", new[] { "english" })]
    [InlineData("ko", new[] { "korean" })]
    [InlineData("all", null)]
    public void Languages_AreTheSitesNames(string setting, string[]? expected) => Assert.Equal(expected, GalleryLanguages.Names(setting));
}
