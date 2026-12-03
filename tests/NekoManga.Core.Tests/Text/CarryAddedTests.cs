using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>다시 번역할 때 손으로 넣은 글([새 글 넣기])을 옮김 (TextBlockInfo.CarryAdded). 안 옮기면 손질 탭에서 지운 자리가 글 없는 빈자리로 남음</summary>
public class CarryAddedTests
{
    private static TextBlockInfo Auto(int x1, int y1, int x2, int y2, string text) =>
        new(x1, y1, x2, y2, "あ", text, 20, false, "#000000", Machine: text);

    private static TextBlockInfo Manual(int x1, int y1, int x2, int y2, string text, bool hidden = false) =>
        new(x1, y1, x2, y2, "", text, 24, false, "#000000", ManualRect: true, Hidden: hidden, Added: true);

    [Fact]
    public void NoAddedBlocks_ReturnsFreshUnchanged()
    {
        var old = new[] { Auto(0, 0, 100, 100, "옛 글"), Auto(200, 0, 300, 100, "옛 글 둘") };
        var fresh = new[] { Auto(0, 0, 100, 100, "새 글"), Auto(200, 0, 300, 100, "새 글 둘") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out int carried);

        Assert.Equal(0, carried);
        Assert.Equal(fresh, result);
    }

    [Fact]
    public void AddedBlocks_AreAppendedAsTheyWere()
    {
        var shown = Manual(300, 300, 400, 380, "손으로 넣은 글");
        var hidden = Manual(500, 500, 600, 580, "숨긴 글", hidden: true);
        var old = new[] { Auto(0, 0, 100, 100, "하나"), shown, Auto(200, 0, 300, 100, "둘"), hidden };
        var fresh = new[] { Auto(0, 0, 100, 100, "새 하나"), Auto(200, 0, 300, 100, "새 둘") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out int carried);

        Assert.Equal(2, carried);
        Assert.Equal([fresh[0], fresh[1], shown, hidden], result);   // 자동 글 뒤에, 전의 차례로, 숨김까지 그대로
    }

    [Fact]
    public void ANewlyFoundBlockUnderAnAddedBlock_IsHidden()
    {
        // 감지기가 놓쳐 손으로 넣었던 자리의 글이 이번엔 잡힘: 글이 둘 겹쳐 그려지지 않게 새 글을 숨김
        var manual = Manual(300, 300, 400, 380, "손으로 넣은 글");
        var old = new[] { Auto(0, 0, 100, 100, "하나"), manual };
        var fresh = new[] { Auto(0, 0, 100, 100, "새 하나"), Auto(310, 305, 395, 375, "새로 잡힌 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out _);

        Assert.False(result[0].Hidden);
        Assert.True(result[1].Hidden);
        Assert.Equal("새로 잡힌 글", result[1].Translation);   // 지우지 않고 숨김 (식자 탭에서 풀 수 있음)
        Assert.Equal(manual, result[2]);
    }

    [Fact]
    public void ABlockThatWasThereBefore_StaysVisibleEvenIfItOverlaps()
    {
        // 전에도 자동 글 옆에 손으로 넣은 글이 겹쳐 있었음: 그때와 같게 둘 다 보임
        var old = new[] { Auto(300, 300, 400, 380, "풍선 글"), Manual(310, 310, 390, 370, "덧붙인 글") };
        var fresh = new[] { Auto(302, 301, 401, 379, "새 풍선 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out _);

        Assert.False(result[0].Hidden);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void ANewBlockElsewhere_StaysVisible()
    {
        var old = new[] { Auto(0, 0, 100, 100, "하나"), Manual(300, 300, 400, 380, "손으로 넣은 글") };
        var fresh = new[] { Auto(0, 0, 100, 100, "새 하나"), Auto(600, 600, 700, 680, "다른 자리의 새 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out _);

        Assert.All(result, b => Assert.False(b.Hidden));
    }

    [Fact]
    public void ASlightOverlap_DoesNotHide()
    {
        // 모서리만 걸침 (작은 상자의 절반 미만)
        var old = new[] { Manual(300, 300, 400, 380, "손으로 넣은 글") };
        var fresh = new[] { Auto(380, 360, 480, 440, "옆 풍선의 새 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out _);

        Assert.False(result[0].Hidden);
    }

    [Fact]
    public void AHiddenAddedBlock_DoesNotHideTheNewOne()
    {
        // 사용자가 숨겨 둔 손글 자리에 새 글이 잡힘: 보이는 글이 하나도 없게 되면 안 됨
        var old = new[] { Manual(300, 300, 400, 380, "숨긴 글", hidden: true) };
        var fresh = new[] { Auto(310, 305, 395, 375, "새로 잡힌 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out _);

        Assert.False(result[0].Hidden);
    }

    [Fact]
    public void AFreshBlockWhereAHiddenBlockWasReplacedByHand_IsHidden()
    {
        // 자동 글을 숨기고 그 자리에 손으로 글을 넣은 쪽을 다시 돌림: 다시 잡힌 자동 글은 숨긴 글의 자리라 '전에도 보이던 글'이 아님 → 손글과 겹쳐 그려지지 않게 숨김
        var replaced = Auto(300, 300, 400, 380, "숨긴 자동 글") with { Hidden = true };
        var hand = Manual(305, 302, 398, 378, "손으로 넣은 글");
        var old = new[] { Auto(0, 0, 100, 100, "하나"), replaced, hand };
        var fresh = new[] { Auto(0, 0, 100, 100, "새 하나"), Auto(300, 300, 400, 380, "다시 잡힌 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out int carried);

        Assert.Equal(1, carried);
        Assert.False(result[0].Hidden);
        Assert.True(result[1].Hidden);
        Assert.Equal(hand, result[2]);
    }

    [Fact]
    public void AFreshBlockWhereABlockWasHidden_WithNoHandBlockOnIt_StaysVisible()
    {
        // 숨겨 둔 자동 글만 있던 자리 (손글 없음): 다시 돌리면 전처럼 다시 보임 (숨김은 다시 돌릴 때 안 옮김 — 이 규칙이 바꾸지 않음)
        var old = new[] { Auto(300, 300, 400, 380, "숨긴 자동 글") with { Hidden = true }, Manual(600, 600, 700, 680, "딴 자리의 손글") };
        var fresh = new[] { Auto(300, 300, 400, 380, "다시 잡힌 글") };

        var result = TextBlockInfo.CarryAdded(fresh, old, out _);

        Assert.False(result[0].Hidden);
    }
}
