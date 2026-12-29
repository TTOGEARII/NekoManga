using System.Net;
using System.Net.Http;
using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>GalleryList — 찾는 말과 언어로 작품 번호를 새것부터 읽고, 보여 줄 수 있는 작품만 쪽 단위로 채움 (가짜 사이트).
/// 사이트의 목록은 수십만 개라 필요한 앞부분만 청해야 하고, 뺄 작품이 많다고 요청이 끝없이 나가면 안 됨</summary>
public class GalleryListTests
{
    private readonly FakeGallerySite _fake = new();

    private GalleryList Open(string text, string languages = "all")
    {
        var query = GalleryQuery.Parse(text);
        Assert.Null(query.Problem);
        return Site().Open(query, GalleryLanguages.Names(languages));
    }

    private GallerySite Site() => new(FakeGallerySite.Site, FakeGallerySite.Data) { SendOverride = _fake.SendAsync, Wait = (_, _) => Task.CompletedTask };

    /// <summary>새것부터 여섯 작품: 언어·태그·작가가 섞임</summary>
    private void Six()
    {
        _fake.Add(60, "japanese", tags: ["female:glasses", "full color"], artists: ["foo bar"]);
        _fake.Add(12, "chinese", tags: ["female:glasses"]);                       // 번호가 작아도 새로 올라온 것이 앞
        _fake.Add(50, "english", tags: ["female:glasses", "full color"]);
        _fake.Add(40, "japanese", tags: ["male:glasses"], artists: ["foo bar"]);
        _fake.Add(30, "chinese", tags: ["female:glasses", "full color"], type: "doujinshi");
        _fake.Add(20, "japanese", tags: ["female:glasses", "full color"]);
    }

    private static async Task<List<int>> All(GalleryList list, int step = 2)
    {
        var ids = new List<int>();
        while (await list.NextAsync(step, default) is { Count: > 0 } next) ids.AddRange(next);
        return ids;
    }

    [Fact]
    public async Task NewWorks_OneLanguage_ReadsOnlyThePartItNeeds()
    {
        Six();
        var list = Open("", "ja");

        Assert.Equal([60, 40], await list.NextAsync(2, default));
        Assert.Equal(3, list.Total);
        Assert.Equal(["data.img.example/index-japanese.nozomi 0-7"], _fake.Requests);
        Assert.Equal([20], await list.NextAsync(2, default));
        Assert.Empty(await list.NextAsync(2, default));
    }

    [Theory]
    [InlineData("all", new[] { 60, 12, 50, 40, 30, 20 })]
    [InlineData("ja,zh", new[] { 60, 12, 40, 30, 20 })]
    [InlineData("zh", new[] { 12, 30 })]
    [InlineData("ko", new int[0])]
    public async Task NewWorks_KeepTheSitesOrder(string languages, int[] expected)
    {
        // 언어 둘을 같이 볼 때도 올라온 차례대로 (번호의 크기가 아니라)
        Six();

        Assert.Equal(expected, await All(Open("", languages)));
    }

    [Fact]
    public async Task NewWorks_TwoLanguages_TotalIsTheirSum()
    {
        Six();
        var list = Open("", "ja,zh");
        await list.NextAsync(1, default);

        Assert.Equal(5, list.Total);
    }

    [Theory]
    [InlineData("female:glasses", "all", new[] { 60, 12, 50, 30, 20 })]
    [InlineData("female:glasses", "ja,zh", new[] { 60, 12, 30, 20 })]
    [InlineData("female:glasses", "ja", new[] { 60, 20 })]
    [InlineData("female:glasses tag:full_color", "ja,zh", new[] { 60, 30, 20 })]
    [InlineData("female:glasses tag:full_color", "ja", new[] { 60, 20 })]
    [InlineData("tag:full_color female:glasses", "all", new[] { 60, 50, 30, 20 })]
    [InlineData("female:glasses -tag:full_color", "all", new[] { 12 })]
    [InlineData("-female:glasses", "all", new[] { 40 })]
    [InlineData("-female:glasses", "ja,zh", new[] { 40 })]
    [InlineData("artist:foo bar -male:glasses", "ja", new[] { 60 })]
    [InlineData("type:doujinshi", "ja,zh", new[] { 30 })]
    [InlineData("artist:nobody", "all", new int[0])]              // 없는 이름
    [InlineData("female:glasses artist:nobody", "all", new int[0])]
    [InlineData("female:glasses -artist:nobody", "zh", new[] { 12, 30 })]   // 없는 이름을 빼는 것은 아무것도 안 뺌
    [InlineData("artist:foo bar", "ja,zh", new[] { 60, 40 })]    // 그 이름의 작품이 없는 언어가 섞임
    public async Task Terms_AllOfThem_WithoutTheExcluded(string text, string languages, int[] expected)
    {
        Six();

        Assert.Equal(expected, await All(Open(text, languages)));
    }

    /// <summary>제목이 뜻있는 여섯 작품 (번호가 큰 것이 새것)</summary>
    private void Titled()
    {
        _fake.Add(60, "japanese", tags: ["female:glasses"]).Title = "Dragon Quest: Night";
        _fake.Add(50, "english", tags: ["female:glasses"]).Title = "Dragon Night";
        _fake.Add(40, "chinese", type: "doujinshi").Title = "Quest of a Dragon";
        _fake.Add(30, "japanese").Title = "Night Walk";
        _fake.Add(20, "japanese").Title = "dragon, dragon!";
        _fake.Add(10, "korean", tags: ["female:glasses"]).Title = "Dragon night 용";
    }

    [Theory]
    [InlineData("dragon", "all", new[] { 60, 50, 40, 20, 10 })]
    [InlineData("Dragon", "ja,zh", new[] { 60, 40, 20 })]
    [InlineData("dragon", "ja", new[] { 60, 20 })]
    [InlineData("dragon", "ko", new[] { 10 })]
    [InlineData("용", "all", new[] { 10 })]
    [InlineData("night dragon", "all", new[] { 60, 50, 10 })]
    [InlineData("dragon night", "ja,zh", new[] { 60 })]
    [InlineData("dragon -night", "all", new[] { 40, 20 })]
    [InlineData("-dragon", "ja", new[] { 30 })]
    [InlineData("-dragon", "ja,zh", new[] { 30 })]
    [InlineData("dragon female:glasses", "all", new[] { 60, 50, 10 })]
    [InlineData("dragon female:glasses", "ja,zh", new[] { 60 })]
    [InlineData("type:manga word:dragon -word:quest", "ja", new[] { 20 })]
    [InlineData("dragon -female:glasses", "all", new[] { 40, 20 })]
    [InlineData("dragon -female:glasses", "zh", new[] { 40 })]
    [InlineData("nowhere", "ja", new int[0])]               // 아무 제목에도 없는 낱말
    [InlineData("dragon nowhere", "all", new int[0])]
    [InlineData("glasses", "ja,zh", new[] { 60 })]          // 사이트의 찾아보기에는 태그·작가의 낱말도 듦
    [InlineData("female:glasses word:nowhere", "all", new int[0])]
    [InlineData("dragon -nowhere", "ja", new[] { 60, 20 })]
    public async Task Words_AllOfThem_InTheChosenLanguages(string text, string languages, int[] expected)
    {
        Titled();

        Assert.Equal(expected, await All(Open(text, languages)));
    }

    [Fact]
    public async Task Words_TheNewestFirst_AndTheTotalIsKnown()
    {
        Titled();
        _fake.Works.Reverse();   // 찾아보기 안의 차례가 어떻든
        var list = Open("dragon -female:glasses", "ja,zh");

        Assert.Equal([40], await list.NextAsync(1, default));
        Assert.Equal(2, list.Total);
        Assert.Equal([20], await list.NextAsync(5, default));
        Assert.Empty(await list.NextAsync(5, default));
    }

    [Fact]
    public async Task Words_WhenTheConnectionFails_NothingIsLostNextTime()
    {
        Titled();
        var list = Open("dragon", "ja");
        _fake.Instead = r => r.RequestUri!.AbsolutePath.EndsWith("index-japanese.nozomi") ? FakeGallerySite.Status(HttpStatusCode.InternalServerError) : null;

        await Assert.ThrowsAsync<GalleryException>(() => list.NextAsync(5, default));
        _fake.Instead = null;

        Assert.Equal([60, 20], await list.NextAsync(5, default));
    }

    [Fact]
    public async Task LongList_IsReadInParts_InOrder()
    {
        for (int id = 5000; id > 3000; id--) _fake.Add(id, id % 3 == 0 ? "english" : id % 2 == 0 ? "japanese" : "chinese", pages: 0);

        var ids = await All(Open("", "ja,zh"), step: 100);

        Assert.Equal(_fake.Works.Where(w => w.Language != "english").Select(w => w.Id), ids);
        Assert.All(_fake.Requests, r => Assert.Contains(".nozomi ", r));   // 통째로 청한 적이 없음
    }

    [Theory]
    [InlineData(1)]   // 처음부터 통째로 줌
    [InlineData(2)]   // 앞부분은 잘라 주다가 통째로 줌
    public async Task AServerThatIgnoresRanges_StillGivesEachWorkOnce(int from)
    {
        // 통째로 온 것을 청한 자리의 것으로 읽으면 앞의 작품이 되풀이됨. 한 번 다 받았으면 더 안 청함
        for (int id = 9; id > 0; id--) _fake.Add(id);
        var whole = _fake.Works.SelectMany(w => new byte[] { 0, 0, 0, (byte)w.Id }).ToArray();
        int asked = 0;
        _fake.Instead = r => r.RequestUri!.AbsolutePath.EndsWith(".nozomi") && ++asked >= from ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(whole) } : null;
        var list = Open("");

        Assert.Equal([9, 8, 7, 6], await list.NextAsync(4, default));
        Assert.Equal(9, list.Total);
        Assert.Equal([5, 4, 3, 2, 1], await All(list, step: 2));
        Assert.Equal(from, asked);
    }

    [Fact]
    public async Task Works_InTheListsOrder_ThoughTheAnswersComeInAnother()
    {
        for (int id = 9; id >= 1; id--) _fake.Add(id);
        var site = new GallerySite(FakeGallerySite.Site, FakeGallerySite.Data) { SendOverride = async (r, ct) => { await Task.Delay(r.RequestUri!.AbsolutePath.Contains("/9.js") ? 60 : 1, ct); return await _fake.SendAsync(r, ct); } };

        var (works, _) = await site.Open(GalleryQuery.Parse(""), null).NextWorksAsync(9, default);

        Assert.Equal([9, 8, 7, 6, 5, 4, 3, 2, 1], works.Select(w => w.Id));
    }

    [Fact]
    public async Task Works_NothingButHiddenOnes_StopsAfterAFewPages()
    {
        // 뺄 작품만 이어지는 목록에서 끝까지 작품 정보를 청하면 요청이 쏟아짐 — 몇 쪽 보고 돌려주고, 더 볼지는 사용자가 정함
        for (int id = 1000; id > 0; id--) _fake.Add(id, pages: 0);
        var list = Open("");

        var (works, ended) = await list.NextWorksAsync(24, default);

        Assert.Empty(works);
        Assert.False(ended);
        Assert.Equal(GalleryList.MostPagesAtOnce * 24, _fake.Count("galleries/"));
    }

    [Fact]
    public async Task Works_WhenTheConnectionFails_TheSameWorksComeNextTime()
    {
        for (int id = 6; id > 0; id--) _fake.Add(id);
        var list = Open("");
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains("/5.js") ? FakeGallerySite.Status(HttpStatusCode.InternalServerError) : null;

        await Assert.ThrowsAsync<GalleryException>(() => list.NextWorksAsync(3, default));
        _fake.Instead = null;

        Assert.Equal([6, 5, 4], (await list.NextWorksAsync(3, default)).Works.Select(w => w.Id));
    }

    [Fact]
    public async Task Works_OneThatIsGoneOrUnreadable_IsPassedOver()
    {
        // 목록에는 있는데 지워진 작품, 정보의 꼴이 이상한 작품 하나 때문에 목록이 멈추면 안 됨
        for (int id = 4; id > 0; id--) _fake.Add(id);
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains("/3.js") ? FakeGallerySite.Status(HttpStatusCode.NotFound) : r.RequestUri.AbsolutePath.Contains("/2.js") ? FakeGallerySite.Html() : null;

        Assert.Equal([4, 1], (await Open("").NextWorksAsync(4, default)).Works.Select(w => w.Id));
    }

    [Fact]
    public async Task Works_NoneCanBeRead_SaysTheSiteChanged()
    {
        for (int id = 4; id > 0; id--) _fake.Add(id);
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains("galleries/") ? FakeGallerySite.Html() : null;

        Assert.Equal(GalleryProblem.Format, (await Assert.ThrowsAsync<GalleryException>(() => Open("").NextWorksAsync(4, default))).Problem);
    }

}
