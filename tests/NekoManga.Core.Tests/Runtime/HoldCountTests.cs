using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>HoldCount — 오래 도는 일이 겹칠 때 절전 막기를 처음에 켜고 마지막에 끔.
/// 먼저 끝난 일이 풀어 버리면 남은 일이 도는 도중에 PC가 절전에 들고, 안 풀리면 일이 끝나도 PC가 잠들지 않음</summary>
public class HoldCountTests
{
    private readonly List<string> _log = [];
    private HoldCount Make() => new(() => _log.Add("켬"), () => _log.Add("끔"));

    [Fact]
    public void Hold_OnAtTheFirst_OffAtTheLast()
    {
        var count = Make();
        var first = count.Hold();
        var second = count.Hold();
        Assert.Equal(["켬"], _log);

        first.Dispose();
        Assert.Equal(["켬"], _log);   // 하나가 끝나도 남은 일이 있으면 그대로
        Assert.True(count.Held);

        second.Dispose();
        Assert.Equal(["켬", "끔"], _log);
        Assert.False(count.Held);
    }

    [Fact]
    public void Hold_TheSameHandleTwice_CountsOnce()
    {
        // 끝에서 놓고 using이 또 놓음 — 남의 몫까지 놓으면 안 됨
        var count = Make();
        var other = count.Hold();
        var mine = count.Hold();
        mine.Dispose();
        mine.Dispose();

        Assert.True(count.Held);
        other.Dispose();
        Assert.Equal(["켬", "끔"], _log);
    }

    [Fact]
    public void Hold_AgainAfterTheLast_TurnsOnAgain()
    {
        var count = Make();
        count.Hold().Dispose();
        count.Hold().Dispose();

        Assert.Equal(["켬", "끔", "켬", "끔"], _log);
    }
}
