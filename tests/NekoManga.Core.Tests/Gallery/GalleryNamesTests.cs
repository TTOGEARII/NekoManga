using NekoManga.Core.Gallery;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>GalleryNames — 사이트의 제목으로 폴더 이름을 짓고, 작가 폴더 꼴의 자리를 고름.
/// 못 쓰는 이름이면 받아 놓고 못 옮기고, 자리가 틀리면 작가 폴더 창이 다른 데로 옮기자고 하고, 이름이 길면 번역 결과를 탐색기로 못 엶</summary>
public class GalleryNamesTests
{
    private const string Root = @"D:\get\nekono_hitomi";

    private static GalleryInfo Work(string title = "Title", string language = "japanese", int id = 1234567, string[]? artists = null, string[]? groups = null, string[]? tags = null, int pages = 20, string japanese = "") =>
        new(id, title, japanese, language, "manga", "2026-12-01", artists ?? ["foo"], groups ?? [], [], [], [.. (tags ?? []).Select(t => new GalleryTag(t, GallerySex.None))],
            [.. Enumerable.Range(0, pages).Select(i => new GalleryPage(FakeGallerySite.HashOf($"{id}-{i}"), 1200, 1700))], [], false);

    private static GalleryPlace Place(GalleryInfo info, params string[] existing) =>
        GalleryNames.PlaceOf(info, Root, dir => existing.Contains(dir, StringComparer.OrdinalIgnoreCase));

    [Theory]
    [InlineData("a/b:c*d?e\"f<g>h|i\\j", "a／b：c＊d？e＂f＜g＞h｜i＼j")]   // 못 쓰는 글자는 모양이 닮은 전각으로
    [InlineData("  a \t\n b  ", "a b")]
    [InlineData("end... ", "end")]             // Windows가 떼어 버리는 끝
    [InlineData(".hack", "．hack")]            // 점으로 시작하는 폴더는 안 훑음
    [InlineData("con", "con_")]
    [InlineData("NUL.x", "NUL_.x")]            // 확장자가 붙어도 장치 이름
    [InlineData("com1", "com1_")]
    [InlineData("console", "console")]
    [InlineData("...", "")]
    [InlineData("한국어 제목 (1~3)", "한국어 제목 (1~3)")]
    public void Safe_IsANameWindowsTakes(string text, string expected) => Assert.Equal(expected, GalleryNames.Safe(text));

    [Fact]
    public void Safe_DropsWhatCannotBeSeen()
    {
        // 제어 글자, 글의 방향을 뒤집는 글자 (이름이 다르게 보임), 짝 잃은 반쪽 글자
        string text = $"a{(char)0x07}b{(char)0x202E}c{(char)0xFEFF}d{(char)0xD83D}e";

        var safe = GalleryNames.Safe(text);

        Assert.StartsWith("abcd", safe, StringComparison.Ordinal);   // 기본 견주기는 안 보이는 글자를 건너뜀
        Assert.DoesNotContain((char)0xD83D, safe);
    }

    [Theory]
    [InlineData("Title (1234567)", 1234567, "Title")]
    [InlineData("A (2) B (77)", 77, "A (2) B")]
    [InlineData("(1234567)", 1234567, "")]
    [InlineData("Title 1234567", 0, "Title 1234567")]
    [InlineData("Title (1234567) x", 0, "Title (1234567) x")]
    [InlineData("Title (0)", 0, "Title (0)")]
    [InlineData("Title (12345678901)", 0, "Title (12345678901)")]
    public void IdOf_ReadsTheNumberBack(string folder, int id, string title) => Assert.Equal((id, title), (GalleryNames.IdOf(folder), GalleryNames.TitleOf(folder)));

    [Fact]
    public void IdOf_ReadsEveryNameItMakes()
    {
        foreach (var title in new[] { "Title", "...", new string('가', 300), "a (5)", "끝이 숫자 12" })
            Assert.Equal(1234567, GalleryNames.IdOf(Path.GetFileName(Place(Work(title)).Folder)));
    }

    [Theory]
    [InlineData(1, "001.webp")]
    [InlineData(42, "042.webp")]
    [InlineData(1234, "1234.webp")]
    public void PageFile_IsTheNumber(int number, string expected) => Assert.Equal(expected, GalleryNames.PageFile(number));

    [Theory]
    [InlineData("japanese", @"미번역\일본어")]
    [InlineData("chinese", @"미번역\중국어")]
    [InlineData("english", @"미번역\영어")]
    [InlineData("korean", "번역")]
    [InlineData("french", "미번역")]
    [InlineData("", "미번역")]
    public void PlaceOf_ByLanguage(string language, string zone)
    {
        var place = Place(Work(language: language));

        Assert.Equal($@"{Root}\foo", place.Artist);
        Assert.Equal($@"{Root}\foo\{zone}\Title (1234567)", place.Folder);
    }

    [Theory]
    [InlineData("japanese", "무검열")]
    [InlineData("chinese", "무검열")]
    [InlineData("korean", "번역")]   // 한국어판은 번역할 것이 아님 — 무검열이어도 번역 폴더로
    public void PlaceOf_Uncensored(string language, string zone) =>
        Assert.Equal($@"{Root}\foo\{zone}\Title (1234567)", Place(Work(language: language, tags: ["uncensored"])).Folder);

    [Fact]
    public void PlaceOf_UsesTheFoldersThatAreThere()
    {
        // 사용자가 쓰던 이름의 폴더가 있으면 그리로 (같은 뜻의 폴더가 둘이 되지 않게)
        string[] there = [$@"{Root}\foo\번역완", $@"{Root}\foo\무수정"];

        Assert.Equal($@"{Root}\foo\번역완\Title (1234567)", Place(Work(language: "korean"), there).Folder);
        Assert.Equal($@"{Root}\foo\무수정\Title (1234567)", Place(Work(tags: ["uncensored"]), there).Folder);
    }

    [Theory]
    [InlineData(new[] { "one", "two" }, new[] { "team" }, "one")]
    [InlineData(new string[0], new[] { "team", "other" }, "team")]
    [InlineData(new string[0], new string[0], "작가 없음")]
    [InlineData(new[] { "..." }, new string[0], "작가 없음")]
    [InlineData(new[] { "a/b" }, new string[0], "a／b")]
    public void PlaceOf_TheArtistsFolder(string[] artists, string[] groups, string expected) =>
        Assert.Equal($@"{Root}\{expected}", Place(Work(artists: artists, groups: groups)).Artist);

    [Theory]
    [InlineData("", "原題", "原題 (1234567)")]
    [InlineData("...", "", "제목 없음 (1234567)")]
    public void PlaceOf_WithoutATitle(string title, string japanese, string expected) =>
        Assert.Equal(expected, Path.GetFileName(Place(Work(title, japanese: japanese)).Folder));

    [Theory]
    [InlineData(300, 20)]
    [InlineData(300, 1200)]   // 쪽이 천을 넘으면 쪽 이름도 길어짐
    [InlineData(5, 20)]
    public void PlaceOf_LeavesRoomForTheTranslationsFiles(int length, int pages)
    {
        var info = Work(new string('가', length), pages: pages);

        var folder = Place(info).Folder;

        // 번역 결과의 가장 긴 경로: 결과 폴더 이름에 작품 이름이 한 번 더 들어감
        string page = Path.Combine(folder, GalleryNames.PageFile(pages));
        string result = PipelineRunner.OutputPathFor(new AppSettings(), page);
        string longest = SfxFiles.ForOut(result, "text").Layer("t001") + ".01234567.part";
        Assert.True(longest.Length < 260, $"{longest.Length}: {longest}");
        Assert.EndsWith(" (1234567)", folder);
        if (length == 300) Assert.InRange(longest.Length, 250, 259);   // 쓸데없이 짧게 자르지 않음
        else Assert.Equal(new string('가', length) + " (1234567)", Path.GetFileName(folder));
    }

    [Fact]
    public void PlaceOf_DoesNotCutAnEmojiInHalf()
    {
        // 두 칸짜리 글자(이모지)만으로 된 제목을 여러 길이의 자리에서 잘라 봄 — 홀수 자리에서도 반쪽이 안 남음
        string title = string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x1F431), 150));
        foreach (string artist in new[] { "a", "ab", "abc", "abcd" })
        {
            string name = Path.GetFileName(Place(Work(title, artists: [artist])).Folder);

            Assert.Equal(name, new string([.. name.EnumerateRunes().SelectMany(r => r.ToString())]));
            Assert.DoesNotContain((char)0xFFFD, name);
            Assert.Contains("…", name);
        }
    }

    [Fact]
    public void PlaceOf_ALongArtistName_IsCutToo() =>
        Assert.InRange(Path.GetFileName(Place(Work(artists: [new string('a', 300)])).Artist).Length, 20, 60);

    [Fact]
    public void PlaceOf_NoRoomLeft_SaysSo()
    {
        // 받는 폴더가 너무 깊으면 이름을 아무리 줄여도 안 됨 — 받기 전에 알림
        string deep = @"D:\" + string.Join('\\', Enumerable.Repeat("0123456789", 19));

        Assert.Throws<IOException>(() => GalleryNames.PlaceOf(Work(), deep, _ => false));
    }
}
