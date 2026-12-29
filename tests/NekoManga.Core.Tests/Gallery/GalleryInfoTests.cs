using NekoManga.Core.Engine;
using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>사이트의 작품 정보·번호 목록 풀기 (손으로 지은 자료 — 사이트에서 받은 것은 안 씀).
/// 꼴이 바뀌었는데 조용히 빈 값으로 읽으면 엉뚱한 폴더에 받거나 쪽이 빠진 작품을 '받음'으로 적음</summary>
public class GalleryInfoTests
{
    private static readonly string Hash = new string('0', 61) + "1ab";

    private static string Js(string fields) => "var galleryinfo = {" + fields + "};";

    /// <summary>쪽 하나짜리 작품 (fields가 앞의 칸을 덮음)</summary>
    private static GalleryInfo Work(string fields = "") =>
        GalleryInfo.Parse(Js("\"id\":\"1234567\",\"title\":\"제목\",\"language\":\"japanese\",\"type\":\"manga\",\"files\":[{\"hash\":\"" + Hash + "\",\"width\":1200,\"height\":1700}]" + (fields.Length > 0 ? "," + fields : "")));

    [Fact]
    public void Parse_ReadsEveryPart()
    {
        var info = GalleryInfo.Parse(Js(
            "\"id\":\"1234567\",\"title\":\"A Title\",\"japanese_title\":\"원제\",\"language\":\"japanese\",\"type\":\"doujinshi\",\"date\":\"2026-12-01 03:04:00-06\"," +
            "\"artists\":[{\"artist\":\"foo\",\"url\":\"/a\"},{\"artist\":\"bar\",\"url\":\"/b\"}],\"groups\":[{\"group\":\"circle\",\"url\":\"/g\"}]," +
            "\"parodys\":[{\"parody\":\"original\",\"url\":\"/p\"}],\"characters\":[{\"character\":\"hero\",\"url\":\"/c\"}]," +
            "\"tags\":[{\"tag\":\"dark skin\",\"female\":\"1\",\"male\":\"\",\"url\":\"/t\"},{\"tag\":\"glasses\",\"female\":\"\",\"male\":1,\"url\":\"/t\"},{\"tag\":\"full color\",\"url\":\"/t\"}]," +
            "\"files\":[{\"name\":\"a.jpg\",\"hash\":\"" + Hash + "\",\"width\":1200,\"height\":1700,\"hasavif\":1},{\"name\":\"b.jpg\",\"hash\":\"" + new string('f', 64) + "\",\"width\":\"800\",\"height\":\"1000\"}]," +
            "\"languages\":[{\"galleryid\":\"1234567\",\"name\":\"japanese\"},{\"galleryid\":\"7654321\",\"name\":\"korean\"},{\"galleryid\":777,\"name\":\"chinese\"}],\"blocked\":0"));

        Assert.Equal((1234567, "A Title", "원제", "japanese", "doujinshi", "2026-12-01"), (info.Id, info.Title, info.JapaneseTitle, info.Language, info.Type, info.Date));
        Assert.Equal(["foo", "bar"], info.Artists);
        Assert.Equal(["circle"], info.Groups);
        Assert.Equal(["original"], info.Series);
        Assert.Equal(["hero"], info.Characters);
        Assert.Equal([new GalleryTag("dark skin", GallerySex.Female), new GalleryTag("glasses", GallerySex.Male), new GalleryTag("full color", GallerySex.None)], info.Tags);
        Assert.Equal([new GalleryPage(Hash, 1200, 1700), new GalleryPage(new string('f', 64), 800, 1000)], info.Pages);
        Assert.Equal([new GalleryEdition(7654321, "korean"), new GalleryEdition(777, "chinese")], info.Editions);   // 이 작품 자신은 뺌
        Assert.Equal(7654321, info.KoreanEdition!.Id);
        Assert.False(info.Blocked);
        Assert.Equal(GalleryRefusal.None, info.Refusal);
    }

    [Fact]
    public void Parse_MissingLists_AreEmpty()
    {
        // 작가·태그가 없는 작품은 칸이 null로 옴
        var info = Work("\"artists\":null,\"groups\":null,\"tags\":null,\"characters\":null,\"parodys\":null,\"japanese_title\":null,\"languages\":[]");

        Assert.Empty(info.Artists);
        Assert.Empty(info.Tags);
        Assert.Empty(info.Editions);
        Assert.Equal("", info.JapaneseTitle);
        Assert.Null(info.KoreanEdition);
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>blocked</body></html>")]
    [InlineData("")]
    [InlineData("var galleryinfo = {};")]
    [InlineData("var galleryinfo = {\"id\":\"abc\",\"title\":\"t\",\"files\":[]};")]
    [InlineData("var galleryinfo = {\"id\":\"5\",\"title\":\"t\",\"files\":[{\"hash\":\"1234\"}]};")]          // 해시의 꼴이 바뀜
    [InlineData("var galleryinfo = {\"id\":\"5\",\"title\":\"t\",\"files\":[{\"width\":3}]};")]
    [InlineData("var galleryinfo = {\"id\":\"5\",\"title\":\"t\",\"files\":\"none\"};")]
    [InlineData("var galleryinfo = {\"id\":\"5\",\"title\":\"t\"};")]                                        // 쪽 목록이 아예 없음
    [InlineData("var galleryinfo = {\"id\":\"5\",\"title\":\"\\" + "ud83d\",\"files\":[]};")]                 // 짝 잃은 반쪽 글자 (json은 맞는데 글로 못 풂)
    public void Parse_AnotherShape_IsAFormatProblem(string text) =>
        Assert.Equal(GalleryProblem.Format, Assert.Throws<GalleryException>(() => GalleryInfo.Parse(text)).Problem);

    [Fact]
    public void Refusal_BlockedVideoAndEmptyWorks()
    {
        Assert.Equal(GalleryRefusal.Blocked, Work("\"blocked\":1").Refusal);
        Assert.Equal(GalleryRefusal.Blocked, Work("\"blocked\":\"1\"").Refusal);
        Assert.Equal(GalleryRefusal.Blocked, Work("\"blocked\":true").Refusal);
        Assert.Equal(GalleryRefusal.None, Work("\"blocked\":\"0\"").Refusal);
        Assert.Equal(GalleryRefusal.Video, GalleryInfo.Parse(Js("\"id\":5,\"title\":\"t\",\"type\":\"anime\",\"files\":[]")).Refusal);
        Assert.Equal(GalleryRefusal.NoPages, GalleryInfo.Parse(Js("\"id\":5,\"title\":\"t\",\"type\":\"manga\",\"files\":[]")).Refusal);
    }

    [Theory]
    [InlineData("\"tags\":[{\"tag\":\"zz ban\",\"female\":\"1\"}]")]
    [InlineData("\"tags\":[{\"tag\":\"full color\"},{\"tag\":\"zz ban\",\"male\":1}]")]
    [InlineData("\"tags\":[{\"tag\":\"zz ban\"}]")]
    [InlineData("\"japanese_title\":\"かぞぞい\"")]
    public void Refusal_ABannedTagOrJapaneseTitle_IsNeitherShownNorReceived(string fields)
    {
        using var ban = GalleryTestHelpers.Banned(tags: ["zz ban"], pieces: ["ぞぞ"]);
        var info = Work(fields);

        Assert.Equal(GalleryRefusal.Banned, info.Refusal);
        Assert.Equal(GalleryBan.Text, info.RefusalText);
    }

    [Fact]
    public void Refusal_ABannedWordInTheTitle_IsNeitherShownNorReceived()
    {
        using var ban = GalleryTestHelpers.Banned(words: ["zq"]);

        Assert.Equal(GalleryRefusal.Banned, GalleryInfo.Parse(Js("\"id\":5,\"title\":\"My ZQ Days\",\"type\":\"manga\",\"files\":[{\"hash\":\"" + Hash + "\",\"width\":1,\"height\":1}]")).Refusal);
        Assert.Equal(GalleryRefusal.None, Work().Refusal);   // 낱말이 없는 작품은 그대로
    }

    [Theory]
    [InlineData("japanese", BookLanguage.Japanese)]
    [InlineData("chinese", BookLanguage.Chinese)]
    [InlineData("english", BookLanguage.English)]
    [InlineData("korean", BookLanguage.Korean)]
    [InlineData("spanish", BookLanguage.Unknown)]
    public void BookLanguage_IsTheLibrarysLanguage(string site, BookLanguage expected) =>
        Assert.Equal(expected, GalleryInfo.Parse(Js("\"id\":5,\"title\":\"t\",\"language\":\"" + site + "\",\"files\":[]")).BookLanguage);

    [Fact]
    public void Uncensored_ByItsTag()
    {
        Assert.True(Work("\"tags\":[{\"tag\":\"uncensored\"}]").Uncensored);
        Assert.False(Work("\"tags\":[{\"tag\":\"full censorship\"}]").Uncensored);
    }

    [Fact]
    public void KoreanEdition_OfAKoreanWork_IsNone() =>
        Assert.Null(GalleryInfo.Parse(Js("\"id\":5,\"title\":\"t\",\"language\":\"korean\",\"files\":[],\"languages\":[{\"galleryid\":\"9\",\"name\":\"korean\"}]")).KoreanEdition);

    [Fact]
    public void Ids_AreBigEndianNumbers()
    {
        Assert.Equal([1234567, 5], GalleryIds.Decode([0x00, 0x12, 0xD6, 0x87, 0, 0, 0, 5]));
        Assert.Empty(GalleryIds.Decode([]));
    }

    [Theory]
    [InlineData("<!DOCTYPE html>.")]   // 막힘 안내 같은 다른 글이 200으로 옴
    [InlineData("\0\0\0\0")]
    [InlineData("\0\0\0")]             // 네 바이트의 배수가 아님
    public void Ids_SomethingElse_IsAFormatProblem(string text) =>
        Assert.Equal(GalleryProblem.Format, Assert.Throws<GalleryException>(() => GalleryIds.Decode(System.Text.Encoding.ASCII.GetBytes(text))).Problem);
}
