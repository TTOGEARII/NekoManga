using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>다시 고를 수 있는 찾는 말 — 저장한 것(별표)과 최근 것. 설정의 글 칸에 한 줄에 하나로 둠</summary>
public class GalleryPastTests
{
    private readonly AppSettings _s = new();

    private string[] Rows() => [.. GalleryPast.Rows(_s).Select(r => (r.Saved ? "★" : "") + r.Text)];

    [Fact]
    public void Nothing_AtFirst()
    {
        Assert.Equal(("", "", ""), (_s.GallerySaved, _s.GalleryRecent, _s.GalleryHidden));
        Assert.Empty(Rows());
    }

    [Fact]
    public void Searched_TheNewestFirst_OnceEach()
    {
        foreach (var q in new[] { "dragon", "artist:foo", "dragon", "" }) GalleryPast.Searched(_s, q);

        Assert.Equal(["dragon", "artist:foo"], Rows());
    }

    [Fact]
    public void Searched_KeepsOnlySoMany()
    {
        for (int i = 0; i < GalleryPast.MostRecent + 5; i++) GalleryPast.Searched(_s, $"w{i}");

        Assert.Equal(GalleryPast.MostRecent, Rows().Length);
        Assert.Equal($"w{GalleryPast.MostRecent + 4}", Rows()[0]);
    }

    [Fact]
    public void Save_ComesFirst_AndIsNotListedTwice()
    {
        foreach (var q in new[] { "a", "b", "c" }) GalleryPast.Searched(_s, q);
        GalleryPast.Save(_s, "b", on: true);
        GalleryPast.Save(_s, "z", on: true);
        GalleryPast.Save(_s, "b", on: true);

        Assert.Equal(["★b", "★z", "c", "a"], Rows());   // 저장한 차례 그대로 (자리가 안 바뀌게)
        Assert.True(GalleryPast.IsSaved(_s, "b"));
        Assert.False(GalleryPast.IsSaved(_s, "a"));
        Assert.False(GalleryPast.IsSaved(_s, ""));
    }

    [Fact]
    public void Save_Off_LeavesItAmongTheRecent()
    {
        GalleryPast.Searched(_s, "a");
        GalleryPast.Save(_s, "a", on: true);
        GalleryPast.Save(_s, "a", on: false);

        Assert.Equal(["a"], Rows());
    }

    [Fact]
    public void Forget_TakesItOutOfBoth()
    {
        GalleryPast.Searched(_s, "a");
        GalleryPast.Searched(_s, "b");
        GalleryPast.Save(_s, "a", on: true);

        GalleryPast.Forget(_s, "a");
        Assert.Equal(["b"], Rows());
        GalleryPast.ForgetRecent(_s);
        Assert.Empty(Rows());
    }

    [Fact]
    public void ForgetRecent_KeepsTheSaved()
    {
        GalleryPast.Searched(_s, "a");
        GalleryPast.Save(_s, "b", on: true);

        GalleryPast.ForgetRecent(_s);

        Assert.Equal(["★b"], Rows());
    }

    [Fact]
    public void Save_KeepsOnlySoMany_TheOldestGoes()
    {
        for (int i = 0; i < GalleryPast.MostSaved + 1; i++) GalleryPast.Save(_s, $"w{i}", on: true);

        Assert.Equal(GalleryPast.MostSaved, Rows().Length);
        Assert.False(GalleryPast.IsSaved(_s, "w0"));
        Assert.True(GalleryPast.IsSaved(_s, $"w{GalleryPast.MostSaved}"));
    }

    [Fact]
    public void Hidden_AddAndDrop()
    {
        Assert.True(GalleryHide.Add(_s, GalleryHide.Of("female:big hat")!));
        Assert.True(GalleryHide.Add(_s, GalleryHide.Of("suit")!));
        Assert.False(GalleryHide.Add(_s, GalleryHide.Of("FEMALE:big_hat")!));   // 이미 있음
        Assert.Equal(["female:big_hat", "suit"], GalleryHide.Parse(_s.GalleryHidden).Select(h => h.Text));

        GalleryHide.Drop(_s, GalleryHide.Of("female:big_hat")!);
        Assert.Equal(["suit"], GalleryHide.Parse(_s.GalleryHidden).Select(h => h.Text));
    }
}
