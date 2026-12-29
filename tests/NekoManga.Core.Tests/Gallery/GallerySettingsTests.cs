using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>갤러리 찾기의 설정 — 켬/끔·주소 맞추기·받는 폴더. 주소는 사용자가 붙여 넣은 꼴 그대로 들어오니 호스트 이름만 남겨야 하고,
/// 켜지 않았거나 주소가 없으면 '쓸 수 있음'이 아니어야 함 (그래야 아무 요청도 안 나감)</summary>
public class GallerySettingsTests
{
    [Theory]
    [InlineData(@"D:\get\nekono_hitomi\foo", true)]
    [InlineData(@"D:\get\NEKONO_Hitomi\foo\", true)]
    [InlineData(@"D:\get\nekono_hitomi", false)]            // 받는 폴더 자체
    [InlineData(@"D:\get\nekono_hitomi\foo\미번역", false)]   // 작가 폴더의 안쪽
    [InlineData(@"D:\get\foo", false)]
    [InlineData(@"D:\", false)]
    public void TranslatedLogOf_OnlyArtistsInTheReceivingFolder_HaveTheirRecordInTheApp(string artist, bool here)
    {
        var log = GalleryFolders.TranslatedLogOf(artist);

        Assert.Equal(here, log != null);
        if (log != null) Assert.StartsWith(GalleryFolders.Records, log, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TranslatedLogOf_IsOneFilePerArtistFolder()
    {
        // 받는 폴더를 바꿔 쓰면 같은 이름의 작가 폴더가 둘일 수 있음
        string log = GalleryFolders.TranslatedLogOf(@"D:\get\nekono_hitomi\foo")!;

        Assert.NotEqual(log, GalleryFolders.TranslatedLogOf(@"E:\get\nekono_hitomi\foo"));
        Assert.NotEqual(log, GalleryFolders.TranslatedLogOf(@"D:\get\nekono_hitomi\bar"));
        Assert.Equal(log, GalleryFolders.TranslatedLogOf(@"d:\GET\nekono_hitomi\Foo\"), ignoreCase: true);
    }

    [Theory]
    [InlineData("https://Gallery.example/x?y#z", "gallery.example")]
    [InlineData(" //data.img.example/ ", "data.img.example")]
    [InlineData("gallery.example.", "gallery.example")]
    [InlineData("gallery.example:8443", "gallery.example")]
    [InlineData(@"gallery.example\x", "gallery.example")]
    [InlineData("data-1.img.example", "data-1.img.example")]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("gallery", "")]             // 마디가 하나뿐이면 주소가 아님
    [InlineData("a b.example", "")]
    [InlineData("127.0.0.1", "")]
    [InlineData("http://", "")]
    [InlineData("https://user@gallery.example/", "gallery.example")]
    public void Host_KeepsOnlyTheHostName(string? typed, string expected) => Assert.Equal(expected, GalleryAddress.Host(typed));

    [Theory]
    [InlineData("data.img.example", "img.example")]
    [InlineData("a.b.img.example", "b.img.example")]
    [InlineData("img.example", "img.example")]   // 뗄 마디가 없으면 그대로
    [InlineData("", "")]
    public void ImageDomain_IsTheDataHostWithoutItsFirstLabel(string dataHost, string expected) => Assert.Equal(expected, GalleryAddress.ImageDomain(dataHost));

    [Theory]
    [InlineData(false, "gallery.example", "data.img.example", false)]
    [InlineData(true, "", "data.img.example", false)]
    [InlineData(true, "gallery.example", "", false)]
    [InlineData(true, "gallery.example", "data.img.example", true)]
    public void Ready_NeedsTheSwitchAndBothAddresses(bool on, string site, string data, bool expected) =>
        Assert.Equal(expected, new AppSettings { GalleryEnabled = on, GallerySite = site, GalleryData = data }.GalleryReady);

    [Fact]
    public void Defaults_OffAndNoAddress()
    {
        // 공개 배포물에는 사이트 주소가 안 들어 있음 (사용자 결정)
        var s = new AppSettings();

        Assert.False(s.GalleryEnabled);
        Assert.Equal(("", "", ""), (s.GallerySite, s.GalleryData, s.GalleryRoot));
        Assert.Equal("ja,zh", s.GalleryLanguages);
        Assert.False(s.GalleryReady);
    }

    [Theory]
    [InlineData(@"D:\받는 곳", @"D:\받는 곳\nekono_hitomi")]
    [InlineData(@"D:\받는 곳\", @"D:\받는 곳\nekono_hitomi")]
    [InlineData(@"D:\받는 곳\Nekono_Hitomi", @"D:\받는 곳\Nekono_Hitomi")]   // 그 폴더 자신을 골랐으면 겹겹이 안 만듦
    [InlineData(@"D:\", @"D:\nekono_hitomi")]
    public void RootIn_IsTheNamedFolderInsideThePickedOne(string picked, string expected) => Assert.Equal(expected, GalleryFolders.RootIn(picked));

    [Fact]
    public void InUse_TheChosenFolder_OrTheOneInDownloads()
    {
        Assert.Equal(@"D:\고른 곳\nekono_hitomi", GalleryFolders.InUse(new AppSettings { GalleryRoot = @"D:\고른 곳\nekono_hitomi" }));
        var fallback = GalleryFolders.InUse(new AppSettings());
        Assert.Equal(GalleryFolders.Name, Path.GetFileName(fallback));
        Assert.True(Path.IsPathFullyQualified(fallback));
        Assert.False(string.IsNullOrEmpty(Path.GetFileName(Path.GetDirectoryName(fallback))));   // 드라이브 뿌리가 아니라 내려받기 폴더 안
    }
}
