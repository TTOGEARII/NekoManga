using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>NaturalSort — 쪽 파일 이름의 차례(숫자는 값으로). 쪽 차례가 어긋나면 같은 작품끼리도 쪽이 안 맞는다.</summary>
public class NaturalSortTests
{
    private static string[] Sorted(params string[] names) => [.. names.Order(NaturalSort.Comparer)];

    [Fact]
    public void Numbers_AreComparedByValue_NotByCharacter()
    {
        Assert.Equal(["1.jpg", "2.jpg", "10.jpg", "11.jpg", "100.jpg"], Sorted("10.jpg", "100.jpg", "2.jpg", "11.jpg", "1.jpg"));
    }

    [Fact]
    public void NumbersInsideNames_AreComparedByValue()
    {
        Assert.Equal(["page9.png", "page10.png", "page10_b.png", "page11.png"], Sorted("page10_b.png", "page11.png", "page9.png", "page10.png"));
    }

    [Fact]
    public void ZeroPaddedNumbers_SortWithUnpaddedOnes()
    {
        Assert.Equal(["001.jpg", "002.jpg", "3.jpg", "010.jpg", "11.jpg"], Sorted("11.jpg", "010.jpg", "3.jpg", "002.jpg", "001.jpg"));
    }

    [Fact]
    public void SameValueWithDifferentPadding_HasAStableOrder()
    {
        // 값이 같으면 0이 많은 쪽이 먼저(탐색기와 같다) — 어느 쪽이든 늘 같은 차례여야 한다
        Assert.Equal(["01.jpg", "1.jpg"], Sorted("1.jpg", "01.jpg"));
        Assert.Equal(["01.jpg", "1.jpg"], Sorted("01.jpg", "1.jpg"));
    }

    [Fact]
    public void LettersIgnoreCase_ButNeverCompareEqualUnlessIdentical()
    {
        Assert.Equal(["a1.jpg", "B1.jpg", "c1.jpg"], Sorted("c1.jpg", "B1.jpg", "a1.jpg"));
        Assert.NotEqual(0, NaturalSort.Compare("Cover.jpg", "cover.jpg"));   // 차례가 실행마다 달라지지 않게
        Assert.Equal(0, NaturalSort.Compare("cover.jpg", "cover.jpg"));
    }

    [Fact]
    public void DigitsComeBeforeLetters()
    {
        Assert.Equal(["000.jpg", "001.jpg", "cover.jpg", "표지.jpg"], Sorted("표지.jpg", "cover.jpg", "001.jpg", "000.jpg"));
    }

    [Fact]
    public void VeryLongNumbers_DoNotOverflow()
    {
        var a = "p" + new string('9', 40) + ".jpg";
        var b = "p1" + new string('0', 40) + ".jpg";

        Assert.True(NaturalSort.Compare(a, b) < 0);
        Assert.True(NaturalSort.Compare(b, a) > 0);
    }

    [Fact]
    public void PrefixSortsFirst()
    {
        Assert.Equal(["1", "1a", "1b"], Sorted("1b", "1a", "1"));
    }
}
