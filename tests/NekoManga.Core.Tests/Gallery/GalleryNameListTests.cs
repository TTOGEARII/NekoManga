using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>GalleryNameList — 찾기 칸의 자동 완성 (이름은 시험용으로 지은 것).
/// 고른 제안이 찾기 칸에서 다른 말로 풀리면 엉뚱한 목록이 나오고, 입력금지 태그가 제안에 뜨면 안 됨</summary>
public class GalleryNameListTests : IDisposable
{
    private readonly TempDir _t = new();

    public void Dispose() => _t.Dispose();

    private static readonly string Json = """
        {
          "artist": [{"s": "aoi mikuni", "t": 30}, {"s": "aoi", "t": 5}, {"s": "glass house", "t": 3}, {"s": "hana bira", "t": 2}],
          "group": [{"s": "a-b.c club", "t": 4}],
          "series": [{"s": "re:zero", "t": 7}, {"s": "big sky", "t": 90}],
          "character": [{"s": "aoi kunieda", "t": 20}, {"s": "banana nao", "t": 1}],
          "tag": [{"s": "full color", "t": 900}, {"s": "story arc", "t": 700}],
          "female": [{"s": "glasses", "t": 500}, {"s": "big hat", "t": 300}],
          "male": [{"s": "glasses", "t": 200}, {"s": "shota", "t": 9999}],
          "language": [{"s": "japanese", "t": 1}, {"s": null, "t": 1}]
        }
        """;

    private static readonly GalleryNameList Names = GalleryNameList.Parse(Json);

    /// <summary>글의 끝에 커서가 있을 때 뜨는 제안들</summary>
    private static string[] At(string text, int most = 12) => [.. Names.Suggest(text, text.Length, most).Select(s => s.Text)];

    [Theory]
    [InlineData("gla", "female:glasses", "male:glasses", "artist:glass_house")]   // 종류를 안 적으면 모든 종류에서, 작품이 많은 것부터
    [InlineData("GLASS", "female:glasses", "male:glasses", "artist:glass_house")]
    [InlineData("female:big", "female:big_smile", "female:big_hat")]
    [InlineData("-male:gla", "-male:glasses")]                                     // 빼는 말
    [InlineData("-gla", "-female:glasses", "-male:glasses", "-artist:glass_house")]
    [InlineData("artist:", "artist:aoi_mikuni", "artist:aoi", "artist:glass_house", "artist:hana_bira")]
    [InlineData("artist:aoi", "artist:aoi", "artist:aoi_mikuni")]                  // 똑같은 이름이 맨 앞
    [InlineData("mik", "artist:aoi_mikuni")]                                       // 둘째 낱말부터 쳐도
    [InlineData("lasses", "female:glasses", "male:glasses")]                       // 낱말 가운데 (세 글자부터)
    [InlineData("na", "character:banana_nao")]                                      // 앞의 낱말 가운데에도 있지만 뒤 낱말의 처음이라
    [InlineData("series:re:z", "series:re:zero")]
    [InlineData("club", "group:a-b.c_club")]
    [InlineData("type:man", "type:manga")]
    [InlineData("big_sm", "female:big_smile")]
    public void Suggest_TheNamesThatFit(string typed, params string[] expected) => Assert.Equal(expected, At(typed));

    [Theory]
    [InlineData("female:big sm", "female:big_smile", 0)]               // 이름의 빈칸을 그대로 쳐도
    [InlineData("artist:\"aoi mi", "artist:aoi_mikuni", 0)]
    [InlineData("female:glasses fu", "tag:full_color", 15)]            // 앞의 말은 두고 새 낱말만
    [InlineData("  female:glasses -male:gl", "-male:glasses", 17)]
    [InlineData("artist:aoi mikuni big s", "female:big_smile", 18)]
    [InlineData("artist:hana a b", null, 0)]                           // 'han[a b]ira'처럼 낱말 가운데에 걸치는 것은 아님
    public void Suggest_KnowsWhereTheTermStarts(string text, string? first, int start)
    {
        var got = Names.Suggest(text, text.Length).FirstOrDefault();

        Assert.Equal(first, got?.Text);
        if (got != null) Assert.Equal(start, got.Start);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("g", 1)]                     // 한 글자로는 모든 종류를 안 훑음
    [InlineData("la", 2)]                    // 두 글자로는 낱말 가운데까지 안 봄
    [InlineData("female:glasses ", 15)]      // 말을 끝냄
    [InlineData("glasses", 3)]               // 낱말 가운데
    [InlineData("nothing-like-this", 17)]
    [InlineData("foo:gla", 7)]               // 모르는 종류
    [InlineData("안경", 2)]
    [InlineData("glasses", 99)]
    public void Suggest_NothingToSay(string text, int caret) => Assert.Empty(Names.Suggest(text, caret));

    [Fact]
    public void Suggest_InTheMiddleOfTheBox_LooksAtTheWordBeforeTheCaret()
    {
        var got = Names.Suggest("artist:aoi gla type:manga", 14);

        Assert.Equal(["female:glasses", "male:glasses", "artist:glass_house"], got.Select(s => s.Text));
        Assert.Equal(("artist:aoi female:glasses type:manga", 26), GalleryNameList.Put("artist:aoi gla type:manga", 14, got[0]));
    }

    [Fact]
    public void Put_LeavesTheCaretReadyForTheNextWord()
    {
        Assert.Equal(("female:big_smile ", 17), GalleryNameList.Put("female:big sm", 13, Names.Suggest("female:big sm", 13)[0]));
    }

    [Fact]
    public void Suggest_EveryName_IsReadBackAsItself()
    {
        foreach (var kind in Enum.GetValues<GalleryTermKind>())
            foreach (var s in Names.Suggest(kind.ToString().ToLowerInvariant() + ":", kind.ToString().Length + 1, 100))
                Assert.Equal([new GalleryTerm(s.Name.Kind, s.Name.Name, false)], GalleryQuery.Parse(s.Text).Terms);
    }

    [Theory]
    [InlineData("\"    x\":\"")]
    [InlineData("\"")]
    [InlineData(":")]
    [InlineData("-")]
    [InlineData("-:")]
    [InlineData("\" : \"a")]
    [InlineData("a:b:\"c d")]
    public void Suggest_OddText_IsNoTrouble(string text)
    {
        // 치는 동안에는 어떤 글이든 거쳐 감
        for (int caret = 0; caret <= text.Length; caret++) Assert.NotNull(Names.Suggest(text, caret));
        Assert.NotNull(GalleryQuery.Parse(text));
    }

    [Fact]
    public void Suggest_GivesAtMostAsManyAsAsked() => Assert.Equal(["female:big_smile", "female:big_hat"], At("big", 2));

    [Fact]
    public void Parse_CountsTheNames_AndSkipsWhatCannotBeTyped()
    {
        // 16 = 위의 이름에서 언어와 입력금지 태그를 뺀 것
        Assert.Equal(16, Names.Count);
        var odd = GalleryNameList.Parse("""{"tag": [{"s": "a_b", "t": 1}, {"s": "the \"best\"", "t": 1}, {"s": "two  spaces", "t": 1}, {"s": " Trim Me ", "t": 1}, {"s": "", "t": 1}, {"t": 1}, 5, {"s": "\ud800"}, {"s": "no count"}], "more": 3}""");
        Assert.Equal(["tag:trim_me", "tag:no_count"], odd.Suggest("tag:", 4).Select(s => s.Text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"tag": []}""")]
    [InlineData("""{"tag": {"s": "a"}}""")]
    [InlineData("""{"language": [{"s": "japanese", "t": 1}]}""")]
    public void Parse_AFileWithoutNames_IsRefused(string json) => Assert.False(string.IsNullOrWhiteSpace(Assert.Throws<InvalidDataException>(() => GalleryNameList.Parse(json)).Message));

    [Fact]
    public void Import_KeepsACopy_SoTheChosenFileMayGo()
    {
        string from = _t.At("tags.txt"), kept = _t.At("app", "names.json");
        File.WriteAllText(from, Json);

        Assert.Equal(16, GalleryNameList.Import(from, kept).Count);
        File.Delete(from);

        Assert.Equal(16, GalleryNameList.Load(kept)!.Count);
    }

    [Fact]
    public void Import_ABadFile_KeepsTheListInUse()
    {
        string from = _t.At("other.txt"), kept = _t.At("names.json");
        File.WriteAllText(kept, Json);
        File.WriteAllText(from, "not a list");

        Assert.Throws<InvalidDataException>(() => GalleryNameList.Import(from, kept));

        Assert.Equal(Json, File.ReadAllText(kept));
    }

    [Fact]
    public void Load_NoFileOrABrokenOne_IsNoList()
    {
        Assert.Null(GalleryNameList.Load(_t.At("none.json")));
        File.WriteAllText(_t.At("broken.json"), "{");
        Assert.Null(GalleryNameList.Load(_t.At("broken.json")));
    }
}
