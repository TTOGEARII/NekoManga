namespace NekoManga.Core.Tests;

/// <summary>AppSettings.ArtistRecent — 작가 폴더 창이 기억하는 최근 폴더 (새것이 위, 다섯 개까지, 겹침 없이)</summary>
public class ArtistRecentTests
{
    [Fact]
    public void Default_IsEmpty()
    {
        var s = new AppSettings();

        Assert.Equal("", s.ArtistRecent);
        Assert.Empty(s.ArtistRecentList);
    }

    [Fact]
    public void Push_PutsTheNewestFirst()
    {
        var s = new AppSettings();

        s.PushArtistRecent(@"D:\만화\작가 가");
        s.PushArtistRecent(@"D:\만화\작가 나");

        Assert.Equal([@"D:\만화\작가 나", @"D:\만화\작가 가"], s.ArtistRecentList);
    }

    [Fact]
    public void Push_SameFolderAgain_MovesItToTheFront_WithoutADuplicate()
    {
        var s = new AppSettings();
        s.PushArtistRecent(@"D:\a");
        s.PushArtistRecent(@"D:\b");

        s.PushArtistRecent(@"d:\A\");   // 대소문자·끝 구분자만 다른 같은 폴더

        Assert.Equal([@"d:\A", @"D:\b"], s.ArtistRecentList);
    }

    [Fact]
    public void Push_KeepsOnlyFive()
    {
        var s = new AppSettings();
        foreach (var n in Enumerable.Range(1, 7)) s.PushArtistRecent($@"D:\{n}");

        Assert.Equal([@"D:\7", @"D:\6", @"D:\5", @"D:\4", @"D:\3"], s.ArtistRecentList);
    }

    [Fact]
    public void Push_EmptyFolder_IsIgnored()
    {
        var s = new AppSettings();

        s.PushArtistRecent("  ");

        Assert.Empty(s.ArtistRecentList);
    }

    [Fact]
    public void List_SkipsBlankLines()
    {
        var s = new AppSettings { ArtistRecent = "D:\\a\r\n\r\n  D:\\b  \n" };

        Assert.Equal([@"D:\a", @"D:\b"], s.ArtistRecentList);
    }
}
