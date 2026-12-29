using System.Text.Json;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>식자 탭의 [원문으로 되돌리기]: 그 글의 지워진 픽셀만 원고에서 되살리고(SourceBack), 다시 돌린 뒤에도 그 자리에 번역이 겹치지 않게 함(CarryKeptSource)</summary>
public class SourceBackTests
{
    private const int W = 400, H = 300;

    /// <summary>글 상자들에 검은 글을 그린 원고와, 그 글을 둘레 6px까지 지운 그림</summary>
    private static (Mat Original, Mat Erased) Pages(params Rect[] texts)
    {
        var original = new Mat(H, W, MatType.CV_8UC3, new Scalar(200, 200, 200));
        foreach (var r in texts) original.Rectangle(r, Scalar.Black, 6);
        var erased = original.Clone();
        foreach (var r in texts) erased.Rectangle(new Rect(r.X - 6, r.Y - 6, r.Width + 12, r.Height + 12), new Scalar(240, 240, 240), -1);
        return (original, erased);
    }

    private static byte At(Mat m, int x, int y) => m.At<Vec3b>(y, x).Item0;

    [Fact]
    public void AreaOf_IsWhatWasErasedAroundThatText_AndPuttingItBackIsTheOriginal()
    {
        var a = new Rect(60, 60, 60, 80);
        var (original, erased) = Pages(a, new Rect(260, 60, 60, 80));
        using (original)
        using (erased)
        using (var area = SourceBack.AreaOf(erased, original, a, [new Rect(260, 60, 60, 80)], null))
        using (var layer = new RetouchLayer(erased))
        {
            Assert.NotNull(area);
            Assert.Equal(new Rect(54, 54, 72, 92), area!.At);   // 글 + 지운 둘레

            area.Put(layer, original);

            using var diff = new Mat();
            using (var now = new Mat(layer.View, new Rect(0, 0, 200, H)))
            using (var was = new Mat(original, new Rect(0, 0, 200, H)))
                Cv2.Absdiff(now, was, diff);
            Assert.Equal(0, Cv2.Sum(diff).Val0);
            Assert.Equal(240, At(layer.View, 262, 62));         // 다른 글은 지운 그대로

            using (var all = new Mat(H, W, MatType.CV_8UC1, Scalar.White))
            {
                area.Leave(all);   // [손질 모두 지우기]가 남길 자리
                Assert.Equal(0, all.At<byte>(61, 61));
                Assert.Equal(255, all.At<byte>(10, 10));
            }
            area.Take(layer);
            Assert.True(layer.IsEmpty);
        }
    }

    [Fact]
    public void AreaOf_LeavesTheNeighbourInsideTheMarginErased()
    {
        Rect a = new(60, 60, 60, 80), next = new(140, 60, 60, 80);
        var (original, erased) = Pages(a, next);
        using (original)
        using (erased)
        using (var area = SourceBack.AreaOf(erased, original, a, [next], null))
        using (var layer = new RetouchLayer(erased))
        {
            area!.Put(layer, original);
            Assert.Equal(0, At(layer.View, 61, 61));
            Assert.Equal(240, At(layer.View, 141, 61));
        }
    }

    [Fact]
    public void AreaOf_StaysOutOfTheKeptMask()
    {
        // 검열 마스크 자리는 원고의 검열이 되살아나지 않게 안 건드림
        var a = new Rect(60, 60, 60, 80);
        var (original, erased) = Pages(a);
        using (original)
        using (erased)
        using (var keep = new Mat(H, W, MatType.CV_8UC1, Scalar.Black))
        {
            keep.Rectangle(new Rect(0, 0, W, 100), Scalar.White, -1);
            using var area = SourceBack.AreaOf(erased, original, a, [], keep);
            using var layer = new RetouchLayer(erased);
            area!.Put(layer, original);
            Assert.Equal(240, At(layer.View, 61, 90));
            Assert.Equal(0, At(layer.View, 61, 120));
        }
    }

    [Fact]
    public void AreaOf_NothingWasErasedThere_IsNothing()
    {
        var a = new Rect(60, 60, 60, 80);
        var (original, erased) = Pages(a);
        using (original)
        using (erased)
        {
            Assert.Null(SourceBack.AreaOf(erased, original, new Rect(260, 180, 60, 60), [], null));   // 옮겨 놓은 글 — 원문 자리를 모름
            Assert.Null(SourceBack.AreaOf(original, original, a, [], null));
        }
    }

    [Fact]
    public void AreaOf_AtThePageEdge_IsCutThere()
    {
        var a = new Rect(0, 0, 50, 50);
        var (original, erased) = Pages(a);
        using (original)
        using (erased)
        using (var area = SourceBack.AreaOf(erased, original, a, [], null))
            Assert.Equal(new Rect(0, 0, 56, 56), area!.At);
    }

    [Fact]
    public void AreaOf_PicturesOfDifferentSizes_Throws()
    {
        using var a = new Mat(10, 10, MatType.CV_8UC3, Scalar.Black);
        using var b = new Mat(10, 12, MatType.CV_8UC3, Scalar.Black);
        Assert.Throws<ArgumentException>(() => SourceBack.AreaOf(a, b, new Rect(0, 0, 5, 5), [], null));
    }

    // ── 손질 레이어의 그 자리를 통째로 바꾸기 (식자 탭의 되돌리기가 함께 바꾼 손질을 되돌림) ──

    /// <summary>빈 레이어의 at에 검은 조각을 얹고, 얹기 전·뒤의 조각을 돌려줌</summary>
    private static (Mat Before, Mat After) PutBlack(RetouchLayer layer, Rect at, object? tag = null)
    {
        var before = new Mat(layer.Layer, at).Clone();
        using (var black = new Mat(at.Size, MatType.CV_8UC3, Scalar.Black))
        using (var full = new Mat(at.Size, MatType.CV_8UC1, Scalar.White))
            layer.ApplyPatch(black, full, at, tag);
        return (before, new Mat(layer.Layer, at).Clone());
    }

    [Fact]
    public void Swap_PutsThePieceBackExactly_InOneStep()
    {
        using var page = new Mat(H, W, MatType.CV_8UC3, new Scalar(200, 200, 200));
        using var layer = new RetouchLayer(page);
        var at = new Rect(20, 20, 40, 40);
        var (before, after) = PutBlack(layer, at);
        using (before)
        using (after)
        {
            Assert.Equal(at, layer.Swap(after, before, at));
            Assert.True(layer.IsEmpty);
            Assert.Equal(200, At(layer.View, 30, 30));
            layer.Swap(before, after, at);
            Assert.Equal(0, At(layer.View, 30, 30));
            layer.Undo();
            Assert.Equal(200, At(layer.View, 30, 30));
            Assert.Throws<ArgumentException>(() => layer.Swap(after, before, new Rect(W - 10, 0, 40, 40)));
            Assert.Throws<ArgumentException>(() => layer.Swap(after, page, at));
        }
    }

    [Fact]
    public void Swap_LeavesWhatWasPaintedThereSince()
    {
        // 원문을 되살린 뒤 그 위에 손질한 획은 식자 탭에서 Ctrl+Z를 눌러도 남음
        using var page = new Mat(H, W, MatType.CV_8UC3, new Scalar(200, 200, 200));
        using var layer = new RetouchLayer(page);
        var at = new Rect(20, 20, 40, 40);
        var (before, after) = PutBlack(layer, at);
        using (before)
        using (after)
        using (var red = new Mat(10, 10, MatType.CV_8UC3, new Scalar(0, 0, 255)))
        using (var full = new Mat(10, 10, MatType.CV_8UC1, Scalar.White))
        {
            layer.ApplyPatch(red, full, new Rect(25, 25, 10, 10));

            layer.Swap(after, before, at);

            Assert.Equal(200, At(layer.View, 50, 50));
            Assert.Equal(new Vec3b(0, 0, 255), layer.View.At<Vec3b>(30, 30));
        }
    }

    [Fact]
    public void UndoAndRedo_TellWhatTheStepWasFor()
    {
        // 손질 탭에서 '원문으로 되돌리기'의 걸음을 되돌리면 그 글의 표시도 따라가야 함 — 안 그러면 빈 풍선이 됨
        using var page = new Mat(H, W, MatType.CV_8UC3, new Scalar(200, 200, 200));
        using var layer = new RetouchLayer(page);
        Assert.Null(layer.Moved);
        var (b1, a1) = PutBlack(layer, new Rect(20, 20, 40, 40), tag: "text 3");
        var (b2, a2) = PutBlack(layer, new Rect(100, 20, 40, 40));

        layer.Undo();
        Assert.Null(layer.Moved!.Value.Tag);
        layer.Undo();
        Assert.Equal(("text 3", new Rect(20, 20, 40, 40)), (layer.Moved!.Value.Tag, layer.Moved.Value.At));
        AssertSamePiece(a1, layer.Moved.Value.Before);   // 옮기기 앞의 조각 — 글을 버리고 떠날 때 이것으로 되돌림
        layer.Undo();
        Assert.Null(layer.Moved);   // 되돌릴 것이 없으면 옮긴 것도 없음
        layer.Redo();
        Assert.Equal("text 3", layer.Moved!.Value.Tag);
        AssertSamePiece(b1, layer.Moved.Value.Before);
        layer.Redo();
        Assert.Null(layer.Moved!.Value.Tag);

        using (var mask = new Mat(40, 40, MatType.CV_8UC1, Scalar.White)) layer.ClearAt(mask, new Rect(20, 20, 40, 40), "text 3");
        layer.Swap(b2, a2, new Rect(20, 20, 40, 40), "swap");
        Assert.Null(layer.Moved);   // 새로 칠했으면 옮긴 것이 아님
        layer.Undo();
        Assert.Equal("swap", layer.Moved!.Value.Tag);
        layer.Undo();
        Assert.Equal("text 3", layer.Moved!.Value.Tag);
        foreach (var m in new[] { b1, a1, b2, a2 }) m.Dispose();
    }

    private static void AssertSamePiece(Mat expected, Mat actual)
    {
        using var diff = new Mat();
        Cv2.Absdiff(expected, actual, diff);
        var sum = Cv2.Sum(diff);
        Assert.Equal(0, sum.Val0 + sum.Val1 + sum.Val2 + sum.Val3);
    }

    [Fact]
    public void PaintedOf_IsWhatLiesOnTheTextNow_WithoutTheOriginalPage()
    {
        // 원고가 없거나 채색한 장: 되살린 원문을 걷을 자리를 손질 레이어에서 읽음
        using var page = new Mat(H, W, MatType.CV_8UC3, new Scalar(200, 200, 200));
        using var layer = new RetouchLayer(page);
        Rect text = new(60, 60, 60, 80), other = new(140, 60, 60, 80);
        foreach (var at in new[] { text, other, new Rect(300, 200, 20, 20) }) { var (b, a) = PutBlack(layer, at); b.Dispose(); a.Dispose(); }

        using (var area = SourceBack.PaintedOf(layer.Layer, text, [other]))
        {
            Assert.Equal(text, area!.At);
            area.Take(layer);
        }

        Assert.Equal(200, At(layer.View, 70, 70));
        Assert.Equal(0, At(layer.View, 150, 70));
        Assert.Equal(0, At(layer.View, 310, 210));
        Assert.Null(SourceBack.PaintedOf(layer.Layer, text, [other]));
    }

    // ── 다시 돌린 뒤 ──

    private static TextBlockInfo Block(int x, int y, string source, string translation = "번역", bool kept = false, bool hidden = false) =>
        new(x, y, x + 60, y + 80, source, translation, 12, true, "#000000", Hidden: hidden || kept, KeptSource: kept);

    [Fact]
    public void CarryKeptSource_HidesTheNewTranslationWhereTheSourceWasPutBack()
    {
        // 손질 레이어에는 되살린 원문이 남아 있으니 그 자리에 번역을 또 그리면 겹쳐 보임 — 글을 달리 읽었어도 자리로 가림
        var old = new[] { Block(10, 10, "あ", kept: true), Block(200, 10, "い"), Block(200, 150, "う", hidden: true) };
        var fresh = new[] { Block(14, 12, "お"), Block(200, 10, "い"), Block(200, 150, "う"), Block(100, 200, "え") };

        var result = TextBlockInfo.CarryKeptSource(fresh, old, out int kept);

        Assert.Equal(1, kept);
        Assert.Equal([true, false, false, false], result.Select(b => b.Hidden));
        Assert.Equal([true, false, false, false], result.Select(b => b.KeptSource));
        Assert.Equal("お", result[0].SourceText);
        Assert.Equal(fresh[1..], result[1..]);
    }

    [Fact]
    public void CarryKeptSource_DoesNotTouchTextAddedByHand()
    {
        // 되살린 원문 위에 사용자가 직접 넣은 글은 그대로 보임
        var hand = Block(10, 10, "", "손글") with { Added = true };
        Assert.Equal([hand], TextBlockInfo.CarryKeptSource([hand], [Block(10, 10, "あ", kept: true)], out int kept));
        Assert.Equal(0, kept);
    }

    [Fact]
    public void OthersOf_AreTheTextsThatStayErased_InThePictureSize()
    {
        // 직접 넣은 글은 원고에 없고, 원문으로 되돌린 글은 지운 그대로가 아님
        TextBlockInfo[] blocks = [Block(10, 10, "あ"), Block(100, 20, "い"), Block(200, 10, "う", kept: true), Block(10, 150, "") with { Added = true }];
        var (w, h) = (blocks[1].X2 - blocks[1].X1, blocks[1].Y2 - blocks[1].Y1);

        Assert.Equal([new Rect(200, 10, w * 2, h / 2)], SourceBack.OthersOf(blocks, 0, 2, 0.5));
        Assert.Equal(2, SourceBack.OthersOf(blocks, 2, 1, 1).Count);
    }

    [Fact]
    public void DropKeptSource_ShowsTheTranslationsAgain()
    {
        TextBlockInfo[] blocks = [Block(10, 10, "あ", kept: true), Block(200, 10, "い"), Block(200, 150, "う", hidden: true)];

        var result = TextBlockInfo.DropKeptSource(blocks, out int shown);

        Assert.Equal(1, shown);
        Assert.Equal([false, false, true], result.Select(b => b.Hidden));   // 숨긴 글은 그대로
        Assert.DoesNotContain(result, b => b.KeptSource);
        TextBlockInfo[] plain = [Block(1, 2, "あ")];
        Assert.Same(plain, TextBlockInfo.DropKeptSource(plain, out _));   // 할 일이 없으면 그대로
    }

    [Fact]
    public void KeptSource_IsWrittenOnlyWhenItIsOn()
    {
        // 되돌린 적 없는 쪽의 식자 정보는 전과 글자까지 같음
        Assert.DoesNotContain("KeptSource", JsonSerializer.Serialize(Block(1, 2, "あ")));
        var json = JsonSerializer.Serialize(Block(1, 2, "あ", kept: true));
        Assert.True(JsonSerializer.Deserialize<TextBlockInfo>(json)!.KeptSource);
        Assert.False(JsonSerializer.Deserialize<TextBlockInfo>(JsonSerializer.Serialize(Block(1, 2, "あ")))!.KeptSource);
    }
}
