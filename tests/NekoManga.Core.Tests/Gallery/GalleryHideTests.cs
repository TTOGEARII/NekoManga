using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>숨길 태그 — 사용자가 안 보고 싶은 태그가 붙은 작품을 목록에서 뺌 (번호로 여는 것·받아 둔 것은 그대로).
/// 적은 글을 잘못 읽으면 아무것도 안 숨거나 다른 작품까지 사라짐</summary>
public class GalleryHideTests
{
    private readonly FakeGallerySite _fake = new();

    private static GalleryInfo Info(params string[] tags)
    {
        var fake = new FakeGallerySite();
        var work = fake.Add(1, tags: tags, artists: ["foo bar"]);
        work.Title = "Dragon Night";
        return GalleryTestHelpers.Site(fake).InfoAsync(1, default).GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData("female:Big_Hat", "female:big_hat")]
    [InlineData("  Big  Hat ", "big_hat")]              // 종류를 안 적은 것
    [InlineData("\"big hat\"", "big_hat")]
    [InlineData("-female:big hat", "female:big_hat")]   // 빼는 말처럼 적어도
    [InlineData("artist:\"foo bar\"", "artist:foo_bar")]
    [InlineData("re:zero", "re:zero")]                  // 종류가 아닌 앞말은 이름의 것
    [InlineData("", null)]
    [InlineData("female:", null)]
    [InlineData(" - ", null)]
    public void Of_ReadsWhatWasTyped(string typed, string? text)
    {
        Assert.Equal(text, GalleryHide.Of(typed)?.Text);
        if (text != null) Assert.Equal(GalleryHide.Of(typed), GalleryHide.Of(text));   // 적어 둔 글로 다시 읽어도 같음
    }

    [Theory]
    [InlineData("female:big_hat", true)]
    [InlineData("male:big_hat", false)]
    [InlineData("tag:big_hat", false)]        // 성별이 붙은 태그와 안 붙은 태그는 다른 태그
    [InlineData("big_hat", true)]             // 종류를 안 적으면 성별과 상관없이
    [InlineData("full_color", true)]
    [InlineData("tag:full_color", true)]
    [InlineData("hat", false)]                // 이름의 일부는 아님
    [InlineData("artist:foo_bar", true)]
    [InlineData("artist:foo", false)]
    [InlineData("foo_bar", false)]            // 종류를 안 적은 것은 태그만
    [InlineData("type:manga", true)]
    [InlineData("type:doujinshi", false)]
    [InlineData("word:dragon", true)]
    [InlineData("word:elf", false)]
    public void Hits_TheWorksItWasMeantFor(string hide, bool hit) => Assert.Equal(hit, GalleryHide.Of(hide)!.Hits(Info("female:big hat", "full color")));

    [Fact]
    public void Parse_OnePerLine_WithoutTheUnreadableAndTheRepeated() =>
        Assert.Equal(["female:big_hat", "suit"], GalleryHide.Parse("female:big_hat\n\n  suit \r\nfemale:\nFEMALE:big hat").Select(h => h.Text));

    private GalleryList Open(string text, params string[] hide) =>
        GalleryTestHelpers.Site(_fake).Open(GalleryQuery.Parse(text), null, GalleryHide.Parse(string.Join("\n", hide)));

    private void Eight()
    {
        for (int id = 8; id > 0; id--) _fake.Add(id, tags: id % 2 == 0 ? ["female:big hat"] : id == 5 ? ["suit"] : ["female:glasses"]);
    }

    [Fact]
    public async Task List_LeavesThemOut_FillsThePage_AndCounts()
    {
        Eight();
        var list = Open("", "female:big_hat", "suit");

        var (works, _) = await list.NextWorksAsync(3, default);

        Assert.Equal([7, 3, 1], works.Select(w => w.Id));
        Assert.Equal(5, list.Hidden);
    }

    [Theory]
    [InlineData("female:big_hat", "female:big_hat")]
    [InlineData("female:big_hat", "big_hat")]
    public async Task List_WhatWasSearchedFor_IsNotHidden(string search, string hide)
    {
        Eight();

        Assert.Equal([8, 6, 4, 2], (await Open(search, hide, "suit").NextWorksAsync(9, default)).Works.Select(w => w.Id));
    }

    [Theory]
    [InlineData("-suit female:big_hat", "male:big_hat")]     // 다른 태그
    [InlineData("-female:big_hat", "female:glasses")]        // 빼는 말은 찾는 말이 아님
    public async Task List_OtherHiddenOnes_StayHidden(string search, string hide)
    {
        Eight();
        _fake.Works[0].Tags.Add("male:big hat");

        var works = (await Open(search, hide).NextWorksAsync(9, default)).Works;

        Assert.DoesNotContain(works, w => GalleryHide.Of(hide)!.Hits(w));
        Assert.NotEmpty(works);
    }

    [Theory]
    [InlineData("-female:big_hat", 1)]   // 빼는 말은 '찾아서 보이는 것'이 아님
    [InlineData("female:big_hat", 0)]
    public void List_KnowsWhichHiddenOnesAreSearchedFor(string search, int hidden) => Assert.Equal(hidden, Open(search, "female:big_hat").Hide.Count);

    [Fact]
    public async Task List_HidingMoreHalfway_CountsForWhatIsStillToCome()
    {
        Eight();
        var list = Open("");
        Assert.Equal([8, 7], (await list.NextWorksAsync(2, default)).Works.Select(w => w.Id));

        list.Hide = GalleryHide.Parse("big_hat");

        Assert.Equal([5, 3, 1], (await list.NextWorksAsync(9, default)).Works.Select(w => w.Id));
        Assert.Equal(3, list.Hidden);
    }

    [Fact]
    public async Task List_HidingMoreHalfway_AlsoTakesWhatWasReadButNotShown()
    {
        // 쪽을 채우느라 미리 읽어 둔 작품이 숨긴 뒤에 나오면 안 됨
        for (int id = 6; id > 0; id--) _fake.Add(id, tags: id is 6 ? ["suit"] : ["female:big hat"]);
        var list = Open("", "suit");
        Assert.Equal([5, 4, 3], (await list.NextWorksAsync(3, default)).Works.Select(w => w.Id));   // 여섯째까지 읽음

        list.Hide = GalleryHide.Parse("suit\nbig_hat");

        Assert.Empty((await list.NextWorksAsync(3, default)).Works);
    }
}
