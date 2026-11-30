using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>글만 다시 지울 때(다시 렌더링 — 검열을 다시 지운 그림에서, 2026-11-29) 무엇을 지울지는 그 장의 식자 정보가 정한다: 처음 돌 때 식자한 블록 = 지운 블록.
/// 지금의 설정이나 이번 읽기로 다시 고르면, 그 사이 '풍선 안만 번역'·글자 읽기 엔진을 바꿨거나 이번에 글이 달리 읽힌 블록에서 번역이 원문 위에 식자되거나
/// 식자하지 않은 글이 지워진다(검토 2026-11-29). 감지한 블록을 식자 정보의 블록에 맞추는 규칙만 본다(모델 없이).</summary>
public class EraseAgainRecordTests
{
    private static TextBlockInfo Block(Rect at, string source = "あ", bool manual = false, bool added = false) =>
        new(at.X, at.Y, at.Right, at.Bottom, source, "아", 12, false, "#000000", ManualRect: manual, Added: added);

    private static readonly Rect Here = new(100, 100, 60, 120);

    [Fact]
    public void LetteredAs_FindsTheBlockAtTheSamePlace()
    {
        var lettered = new[] { Block(new Rect(400, 50, 60, 120)), Block(Here) };

        Assert.Equal(1, EmbeddedTranslator.LetteredAs(Here, "あ", lettered));
    }

    [Fact]
    public void LetteredAs_FindsItThoughTheBoxMovedALittle_AndThoughTheTextReadsDifferentlyNow()
    {
        // 검열을 다시 지운 그림에서는 상자가 몇 px 달리 잡히고 글이 달리(또는 안) 읽힐 수 있다 — 그래도 같은 글이다
        var lettered = new[] { Block(Here, "こんにちは") };

        Assert.Equal(0, EmbeddedTranslator.LetteredAs(new Rect(104, 97, 58, 126), "", lettered));
    }

    [Fact]
    public void LetteredAs_PicksTheBestFit_WhenLetteredBoxesOverlap()
    {
        // 큰 블록 안에 작은 블록이 들어 있다(실제 쪽에서 본 꼴) — 작은 글을 큰 블록의 것으로 맞추면 작은 블록이 '원문을 못 찾은 블록'으로 남는다(헛경고)
        var big = new Rect(100, 100, 200, 300);
        var small = new Rect(120, 150, 60, 80);
        var lettered = new[] { Block(big), Block(small) };

        Assert.Equal(1, EmbeddedTranslator.LetteredAs(small, "あ", lettered));
        Assert.Equal(0, EmbeddedTranslator.LetteredAs(big, "あ", lettered));
    }

    [Fact]
    public void LetteredAs_DoesNotTakeANeighbourThatOnlyTouches()
    {
        // 옆 풍선의 상자가 모서리에서 조금 겹친다 — 식자하지 않은 글(그대로 둔 효과음)을 지우지 않는다
        var lettered = new[] { Block(Here) };

        Assert.Equal(-1, EmbeddedTranslator.LetteredAs(new Rect(150, 200, 80, 100), "ドン", lettered));
    }

    [Fact]
    public void LetteredAs_FindsABlockTheUserMoved_ByItsSourceText()
    {
        // 손으로 옮긴 블록(ManualRect)의 자리는 원문의 자리가 아니다 — 읽은 글이 그 블록의 원문과 같으면 그 글이다
        var lettered = new[] { Block(new Rect(700, 900, 60, 120), "こんにちは", manual: true) };

        Assert.Equal(0, EmbeddedTranslator.LetteredAs(Here, " こんにちは\n", lettered));
        Assert.Equal(-1, EmbeddedTranslator.LetteredAs(Here, "さようなら", lettered));
    }

    [Fact]
    public void LetteredAs_DoesNotMatchByPlace_ABlockTheUserMoved()
    {
        // 옮겨 놓은 자리에 다른 글(그대로 둔 효과음)이 있어도 그것은 이 블록의 원문이 아니다
        var lettered = new[] { Block(Here, "こんにちは", manual: true) };

        Assert.Equal(-1, EmbeddedTranslator.LetteredAs(Here, "ドン", lettered));
    }

    [Fact]
    public void LetteredAs_DoesNotMatchByText_ABlockLeftWhereItWas()
    {
        // 같은 글이 쪽에 둘 있다(대사 하나는 식자했고, 풍선 밖의 같은 글자는 그대로 두었다) — 자리가 다른 것은 다른 글이다
        var lettered = new[] { Block(Here, "あっ") };

        Assert.Equal(-1, EmbeddedTranslator.LetteredAs(new Rect(600, 700, 60, 120), "あっ", lettered));
    }

    [Fact]
    public void LetteredAs_NothingLettered_IsNoMatch()
    {
        Assert.Equal(-1, EmbeddedTranslator.LetteredAs(Here, "あ", []));
    }
}
