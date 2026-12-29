using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>늘 거르는 태그·제목 낱말 맞추기 (진짜 목록의 낱말은 안 적음 — 지은 낱말로만 봄).
/// 맞추는 꼴이 어긋나면 걸러야 할 작품이 목록·받기·번역에 그대로 나가거나 상관없는 작품이 빠짐</summary>
public class GalleryBanTests
{
    // 지은 낱말 (진짜 목록과 상관없음): 태그 둘 · 라틴 낱말 하나와 이웃한 두 낱말 · 조각 셋 (가림표 든 것, 가장 긴 것)
    private static IDisposable Made() => GalleryTestHelpers.Banned(
        tags: ["zz ban", "qqx"],
        words: ["zq", "vex lot"],
        pieces: ["ぞぞ", "ぬ○ね", "あいうえおか"]);

    [Theory]
    [InlineData("zz ban", true)]
    [InlineData("ZZ Ban", true)]          // 큰 글자
    [InlineData("zz_ban", true)]          // 찾기 칸·목록 파일의 꼴
    [InlineData("  zz   ban ", true)]     // 이어진 빈칸
    [InlineData("qqx", true)]
    [InlineData("zz", false)]             // 태그는 통째로만
    [InlineData("zz bans", false)]
    [InlineData("zzban", false)]
    [InlineData("", false)]
    public void Tag_MatchesTheWholeName_InAnyWriting(string name, bool banned)
    {
        using var _ = Made();
        Assert.Equal(banned, GalleryBan.Tag(name));
    }

    [Theory]
    [InlineData("a zq story", true)]
    [InlineData("ZQ!", true)]
    [InlineData("the zq-girl", true)]     // 붙임표는 빈칸
    [InlineData("ｚｑ", true)]             // 전각
    [InlineData("猫ZQの話", true)]         // 다른 글자에 붙은 라틴 낱말
    [InlineData("zqx story", false)]      // 낱말의 일부는 아님
    [InlineData("xzq", false)]
    [InlineData("z q", false)]
    public void Title_LatinWord_MustBeAWholeWord(string title, bool banned)
    {
        using var _ = Made();
        Assert.Equal(banned, GalleryBan.Title(title));
    }

    [Theory]
    [InlineData("vex lot", true)]
    [InlineData("Vex-Lot", true)]
    [InlineData("vex_lot", true)]
    [InlineData("a vex  lot b", true)]
    [InlineData("vexlot", false)]
    [InlineData("vex the lot", false)]    // 이웃해야 함
    [InlineData("lot vex", false)]        // 차례도 맞아야 함
    [InlineData("vex", false)]
    public void Title_TwoWords_AreSeenAsNeighbours(string title, bool banned)
    {
        using var _ = Made();
        Assert.Equal(banned, GalleryBan.Title(title));
    }

    [Theory]
    [InlineData("ぞぞ", true)]
    [InlineData("かぞぞい", true)]        // 글 가운데
    [InlineData("abcぞぞ", true)]         // 글 끝
    [InlineData("ぬ●ね", true)]           // 가림표의 여러 꼴은 하나로
    [InlineData("ぬ◎ね", true)]
    [InlineData("ぬ〇ね", true)]
    [InlineData("ぬ◯ね", true)]
    [InlineData("xあいうえおかx", true)]  // 가장 긴 조각
    [InlineData("ぞ ぞ", false)]          // 빈칸을 넘지 않음
    [InlineData("ぞaぞ", false)]
    [InlineData("あいうえお", false)]
    [InlineData("ぞ", false)]
    public void Title_OtherScripts_MatchAPieceAnywhere(string title, bool banned)
    {
        using var _ = Made();
        Assert.Equal(banned, GalleryBan.Title(title));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Plain Title 2")]
    public void Title_Nothing_IsNotBanned(string title)
    {
        using var _ = Made();
        Assert.False(GalleryBan.Title(title));
    }

    [Fact]
    public void Hash_IsTheFirstEightBytesOfSha256_BigEnd() =>
        Assert.Equal(0xB9EAB57DFD70B934UL, GalleryBan.Hash("nekomanga"));   // 목록이 이 꼴로 지어져 있음

    [Fact]
    public void Built_HasEveryKind_WithoutRepeats()
    {
        foreach (var list in new[] { GalleryBan.BuiltTags, GalleryBan.BuiltWords, GalleryBan.BuiltPieces })
        {
            Assert.NotEmpty(list);
            Assert.Equal(list.Length, list.Distinct().Count());
        }
    }
}
