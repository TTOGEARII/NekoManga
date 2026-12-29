using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>원문으로 되돌린 글의 표시 — 손질 레이어에 되살린 원문과 늘 맞아야 함 (어긋나면 빈 풍선이나 겹친 글이 됨)</summary>
public class KeptTextsTests
{
    private static TextBlockInfo Block(string source, bool kept = false, bool hidden = false, bool added = false) =>
        new(10, 10, 60, 60, source, "글", 20, false, "#000000", Hidden: hidden || kept, KeptSource: kept, Added: added);

    private static string State(IEnumerable<TextBlockInfo> blocks) => string.Join(" ", blocks.Select(b => $"{b.SourceText}{(b.KeptSource ? "K" : "")}{(b.Hidden ? "H" : "")}"));

    [Fact]
    public void ATurn_ShowsTheSource_AndItsUndoTheTranslation()
    {
        List<TextBlockInfo> blocks = [Block("a"), Block("b"), Block("c")];
        var kept = new KeptTexts(blocks);
        Assert.False(kept.Sync(blocks));
        var turn = KeptTexts.TurnOf(blocks, 1, kept: true);

        kept.Note(turn);
        Assert.True(kept.Sync(blocks));
        Assert.Equal("a bKH c", State(blocks));
        Assert.True(kept.Has(turn));

        kept.Note(turn.Undone());
        Assert.True(kept.Sync(blocks));
        Assert.Equal("a b c", State(blocks));
        Assert.False(kept.Has(turn));
    }

    [Fact]
    public void AnOldListOfTexts_IsMadeToFitThePicture()
    {
        // 손질 탭에서 먼저 되돌렸으면 식자 탭의 옛 목록에는 아직 원문으로 적혀 있음
        List<TextBlockInfo> old = [Block("a", kept: true), Block("b"), Block("c", hidden: true)];
        var kept = new KeptTexts(old);
        kept.Note(new KeptTexts.Turn(0, false));
        kept.Note(new KeptTexts.Turn(1, true));

        kept.Sync(old);

        Assert.Equal("a bKH cH", State(old));   // 사용자가 숨긴 글(c)은 그대로
    }

    [Fact]
    public void TextsAddedByHand_DoNotMoveTheCount()
    {
        // 넣은 글은 지우면 목록에서 빠짐 — 차례로 세면 다른 글이 원문으로 바뀜
        List<TextBlockInfo> blocks = [Block("a"), Block("", added: true), Block("b"), Block("c")];
        var kept = new KeptTexts(blocks);
        kept.Note(KeptTexts.TurnOf(blocks, 2, kept: true));
        kept.Sync(blocks);
        Assert.Equal("a  bKH c", State(blocks));

        blocks.RemoveAt(1);

        Assert.False(kept.Sync(blocks));
        Assert.Equal("a bKH c", State(blocks));
        blocks.Insert(0, Block("", added: true));
        Assert.False(kept.Sync(blocks));
        Assert.Equal(" a bKH c", State(blocks));
    }

    [Fact]
    public void ItStartsFromWhatWasSaved()
    {
        List<TextBlockInfo> saved = [Block("", added: true), Block("a", kept: true), Block("b", hidden: true)];

        Assert.False(new KeptTexts(saved).Sync(saved));
        Assert.Equal(" aKH bH", State(saved));
    }
}
