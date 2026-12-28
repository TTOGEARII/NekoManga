using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>PagePicker — 작품에서 글을 읽을 쪽을 고름 (표지·후기를 피해 고르게, 서로 먼 쪽부터). 수만 다룸</summary>
public class PagePickerTests
{
    [Fact]
    public void Spread_FewPages_ReadsAll()
    {
        Assert.Equal([0, 1, 2], PagePicker.Spread(3, 8));
        Assert.Empty(PagePicker.Spread(0, 8));
    }

    [Fact]
    public void Spread_ManyPages_SkipsTheEnds_AndSpreadsEvenly()
    {
        var picked = PagePicker.Spread(100, 8);

        Assert.Equal(8, picked.Count);
        Assert.Equal(picked.Distinct().Order(), picked);          // 겹치지 않고 차례대로
        Assert.True(picked[0] >= 10 && picked[^1] <= 89);          // 표지·후기 쪽(앞뒤 10%)은 안 읽음
        Assert.True(picked[^1] - picked[0] >= 60);                 // 한쪽에 몰리지 않음
    }

    [Fact]
    public void Spread_JustOverTheWantedCount_StillReadsThatMany()
    {
        var picked = PagePicker.Spread(10, 8);

        Assert.Equal(8, picked.Count);
        Assert.DoesNotContain(0, picked);    // 표지는 뺌
        Assert.DoesNotContain(9, picked);
    }

    [Fact]
    public void ReadOrder_FarPagesFirst()
    {
        // 앞의 두 쪽만 읽고 멈춰도 한쪽에 몰리지 않게: 0, 가운데, 1/4, 3/4 …
        Assert.Equal([0, 4, 2, 6, 1, 5, 3, 7], PagePicker.ReadOrder(8));
        Assert.Equal([0, 1, 2], PagePicker.ReadOrder(3).Order());
        Assert.Empty(PagePicker.ReadOrder(0));
    }
}
