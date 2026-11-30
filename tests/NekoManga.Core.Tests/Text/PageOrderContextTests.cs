using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>앞 쪽 문맥(TranslateCarryContext)은 **쪽의 차례가 앞인 쪽**의 대사에서 고른다 — 마지막에 번역한 쪽이 아니다.
/// 검열을 지운 뒤에 번역하게 되면서(2026-11-29) 번역이 쪽 차례대로 돌지 않는다: 검토를 기다린 3쪽이 20쪽 뒤에 번역되면,
/// '마지막에 번역한 줄'은 19·20쪽의 대사다 — 그것을 "앞 쪽의 문맥"이라고 번역기에 주면 틀린 말이 된다(검토 2026-11-29).</summary>
public class PageOrderContextTests
{
    private static SortedList<int, List<(string Source, string Translation)>> Pages(params (int Order, string[] Lines)[] pages)
    {
        var all = new SortedList<int, List<(string Source, string Translation)>>();
        foreach (var (order, lines) in pages) all[order] = [.. lines.Select(l => (l, l + "'"))];
        return all;
    }

    private static string[] Sources(IEnumerable<(string Source, string Translation)> lines) => [.. lines.Select(l => l.Source)];

    [Fact]
    public void ContextBefore_TakesTheLinesOfEarlierPages_InPageOrder()
    {
        var pages = Pages((2, ["c"]), (0, ["a1", "a2"]), (1, ["b"]));

        Assert.Equal(["a1", "a2", "b"], Sources(EmbeddedTranslator.ContextBefore(pages, order: 2, max: 30)));
    }

    [Fact]
    public void ContextBefore_LeavesOutLaterPages_EvenIfTheyWereTranslatedFirst()
    {
        // 3쪽(차례 2)을 늦게 번역한다 — 그 사이 19·20쪽이 먼저 번역돼 있다
        var pages = Pages((0, ["a"]), (1, ["b"]), (18, ["s"]), (19, ["t"]));

        Assert.Equal(["a", "b"], Sources(EmbeddedTranslator.ContextBefore(pages, order: 2, max: 30)));
    }

    [Fact]
    public void ContextBefore_OfTheFirstPage_IsEmpty()
    {
        var pages = Pages((1, ["b"]), (2, ["c"]));

        Assert.Empty(EmbeddedTranslator.ContextBefore(pages, order: 0, max: 30));
    }

    [Fact]
    public void ContextBefore_KeepsOnlyTheNearestLines()
    {
        var pages = Pages((0, ["a1", "a2", "a3"]), (1, ["b1", "b2"]));

        Assert.Equal(["a3", "b1", "b2"], Sources(EmbeddedTranslator.ContextBefore(pages, order: 5, max: 3)));
    }

    [Fact]
    public void ContextBefore_DoesNotCountThePageItself()
    {
        // 같은 차례의 쪽을 다시 번역할 때(그 쪽의 지난 대사가 적혀 있다) 제 대사를 문맥으로 받지 않는다
        var pages = Pages((0, ["a"]), (1, ["b"]));

        Assert.Equal(["a"], Sources(EmbeddedTranslator.ContextBefore(pages, order: 1, max: 30)));
    }
}
