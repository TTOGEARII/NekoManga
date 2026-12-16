using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>대기 후보(SfxPending): 유효 영역 − 삭제 − 확정, 손대지 않은 후보는 대사 블록과 겹치면 숨김 (Carrot resolvePendingSoundEffectReviewRegions), 쪽 판</summary>
public class SfxPendingTests
{
    private static readonly DateTime At = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    /// <summary>원고 파일과 결과 자리를 임시 폴더에 지음</summary>
    private static (string Source, string Out) Page(TempDir dir, string name = "p")
    {
        var src = dir.At("src", name + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = new Mat(60, 60, MatType.CV_8UC3, new Scalar(200, 200, 200))) Assert.True(ImgIo.Write(src, img));
        Directory.CreateDirectory(dir.At("out", ".neko"));
        return (src, dir.At("out", name + ".png"));
    }

    private static SfxSidecar Record(params SfxRegion[] regions) => new() { Version = SfxSidecar.CurrentVersion, Regions = regions };

    private static TextBlockInfo Block(int x1, int y1, int x2, int y2, bool sfx = false) =>
        new(x1, y1, x2, y2, "원문", "번역", 20, false, "#000000", Sfx: sfx);

    [Theory]
    [InlineData(116, true)]      // 교집합 1600 ÷ 후보 10000 = 0.16
    [InlineData(115.99, false)]
    public void Of_HidesAtRegionRatio(double blockRight, bool hidden)
    {
        var r = Record(new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9));
        var blocks = new[] { new SfxBox(0, 100, blockRight, 100) };   // 블록 몫은 0.14쯤이라 후보 몫만 걸림

        Assert.Equal(hidden ? 0 : 1, SfxPending.Of(r, blocks).Count);
    }

    [Theory]
    [InlineData(94, true)]       // 교집합 40 ÷ 블록 100 = 0.4
    [InlineData(93.99, false)]
    public void Of_HidesAtBlockRatio(double blockX, bool hidden)
    {
        var r = Record(new SfxRegion("FX001", new SfxBox(100, 100, 400, 400), 0.9));
        var blocks = new[] { new SfxBox(blockX, 100, 10, 10) };   // 후보 몫은 0.0003쯤이라 블록 몫만 걸림

        Assert.Equal(hidden ? 0 : 1, SfxPending.Of(r, blocks).Count);
    }

    [Fact]
    public void Of_TouchingEdgesOnly_NotHidden()
    {
        var r = Record(new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9));

        Assert.Single(SfxPending.Of(r, [new SfxBox(200, 100, 5, 5), new SfxBox(100, 200, 5, 5)]));
    }

    [Fact]
    public void Of_UserTouched_NeverHidden()
    {
        var r = Record(new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9), new SfxRegion("FX002", new SfxBox(300, 300, 50, 50), 0.9)) with
        {
            RegionOverrides = [new("FX001", new SfxBox(110, 110, 80, 80), At)],
            ManualRegions = [new("manual-1a2b3c4d", new SfxBox(500, 500, 50, 50), At)],
        };
        var cover = new[] { new SfxBox(0, 0, 1000, 1000) };

        var got = SfxPending.Of(r, cover);

        Assert.Equal(["FX001", "manual-1a2b3c4d"], got.Select(c => c.RegionId));   // 손대지 않은 FX002만 숨음
        Assert.All(got, c => Assert.True(c.UserTouched));
    }

    [Fact]
    public void Effective_Override_DropsReading()
    {
        var r = Record(new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.8, ["F1"], "ドン"),
                       new SfxRegion("FX002", new SfxBox(300, 300, 50, 50), 0.7, ["F2"], "バン")) with
        {
            RegionOverrides = [new("FX001", new SfxBox(1, 2, 3, 4), At), new("FX001", new SfxBox(110, 120, 80, 70), At)],
            ManualRegions = [new("manual-1a2b3c4d", new SfxBox(500, 500, 50, 50), At)],
        };

        var got = SfxPending.Effective(r);

        Assert.Equal(
        [
            new SfxCandidate("FX001", new SfxBox(110, 120, 80, 70), 0.8, null, true),   // 뒤의 고친 상자, 판독 버림
            new SfxCandidate("FX002", new SfxBox(300, 300, 50, 50), 0.7, "バン", false),
            new SfxCandidate("manual-1a2b3c4d", new SfxBox(500, 500, 50, 50), 1, null, true),
        ], got);
    }

    [Fact]
    public void Of_ExcludesDismissedAndResolved()
    {
        var r = Record(new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9), new SfxRegion("FX002", new SfxBox(300, 300, 50, 50), 0.9),
                       new SfxRegion("FX003", new SfxBox(600, 600, 50, 50), 0.9)) with
        {
            ManualRegions = [new("manual-1a2b3c4d", new SfxBox(500, 500, 50, 50), At), new("manual-5e6f7a8b", new SfxBox(800, 800, 50, 50), At)],
            DismissedRegionIds = ["FX001", "manual-1a2b3c4d"],
            ResolvedRegions = [new("FX002", "sfx-FX002", At)],
        };

        Assert.Equal(["FX003", "manual-5e6f7a8b"], SfxPending.Of(r, []).Select(c => c.RegionId));
    }

    [Fact]
    public void DialogueBoxes_ScalesToThousand_SkipsSfxBlocks()
    {
        var sc = new LetterSidecar("a.png", 2000, 4000, "b.png", [Block(200, 400, 400, 1200), Block(0, 0, 100, 100, sfx: true)]);

        Assert.Equal([new SfxBox(100, 100, 100, 200)], SfxPending.DialogueBoxes(sc));
        Assert.Empty(SfxPending.DialogueBoxes(null));
    }

    [Fact]
    public void OfPage_ReadsRecordAndLetterBlocks()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with
        {
            Regions = [new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9), new SfxRegion("FX002", new SfxBox(600, 600, 100, 100), 0.9)],
        });
        new LetterSidecar(src, 60, 60, "none.png", [Block(6, 6, 12, 12)]).Save(outPath);   // 0~1000으로 (100,100)~(200,200) — FX001을 덮음

        Assert.Equal(["FX002"], SfxPending.OfPage(outPath, src).Select(c => c.RegionId));
        Assert.Empty(SfxPending.OfPage(dir.At("out", "none.png"), src));   // 기록 없는 쪽
    }

    [Fact]
    public void OfPage_LetterOfAnotherSource_DoesNotHideCandidates()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        var (other, _) = Page(dir, "q");
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with { Regions = [new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9)] });
        new LetterSidecar(other, 60, 60, "none.png", [Block(6, 6, 12, 12)]).Save(outPath);   // 그 자리에 남의 원고의 식자 정보

        Assert.Equal(["FX001"], SfxPending.OfPage(outPath, src).Select(c => c.RegionId));
    }

    [Fact]
    public void Revision_ChangesWithLetterOrRecord_NotWithRevisionField()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        var record = SfxSidecar.For(src) with { Regions = [new SfxRegion("FX001", new SfxBox(100, 100, 100, 100), 0.9)] };
        SfxSidecar.Write(outPath, record);
        var letter = new LetterSidecar(src, 60, 60, "none.png", [Block(6, 6, 12, 12)]);
        letter.Save(outPath);
        var r0 = SfxPending.Revision(outPath);

        Assert.StartsWith("page-v1:", r0);
        Assert.Equal(r0, SfxPending.Revision(outPath));

        SfxSidecar.Write(outPath, record with { Revision = "x" });
        Assert.Equal(r0, SfxPending.Revision(outPath));   // 판 칸만 다르면 같은 판

        SfxSidecar.Write(outPath, record with { DismissedRegionIds = ["FX001"] });
        var r1 = SfxPending.Revision(outPath);
        Assert.NotEqual(r0, r1);

        (letter with { Blocks = [Block(6, 6, 12, 13)] }).Save(outPath);
        var r2 = SfxPending.Revision(outPath);
        Assert.NotEqual(r1, r2);

        File.WriteAllBytes(LetterSidecar.BasePathFor(outPath), [1, 2, 3]);
        var r3 = SfxPending.Revision(outPath);
        Assert.NotEqual(r2, r3);

        File.WriteAllBytes(Path.Combine(dir.At("out", ".neko"), "p.pre.png"), [1]);
        var r4 = SfxPending.Revision(outPath);
        Assert.NotEqual(r3, r4);

        File.WriteAllText(Path.Combine(dir.At("out", ".neko"), "p.mask.json"), "{}");
        Assert.NotEqual(r4, SfxPending.Revision(outPath));
    }

    [Fact]
    public void Revision_NoFiles_StillAnswers()
    {
        using var dir = new TempDir();

        Assert.StartsWith("page-v1:", SfxPending.Revision(dir.At("out", "p.png")));
    }
}
