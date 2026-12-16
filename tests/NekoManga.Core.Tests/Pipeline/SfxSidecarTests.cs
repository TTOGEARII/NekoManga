using System.Text.Json;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>효과음 기록 판 3(SfxSidecar): <c>.neko\&lt;이름&gt;.sfx.json</c> — Carrot soundEffectReview v3 꼴(감지 영역·고친 상자·손 상자·완료·삭제) + 결과 블록·지운 조각·Off·revision.
/// 주인은 결과 쪽(ResultOwner 규칙 — 같은 경로면 원고를 다시 저장해도 이어 씀), 식자 정보와 따로 (2026-12-12 A3)</summary>
public class SfxSidecarTests
{
    /// <summary>원고 파일(길이가 있는 png)과 결과 자리를 임시 폴더에 지음</summary>
    private static (string Source, string Out) Page(TempDir dir, string name = "p", int size = 60)
    {
        var src = dir.At("src", name + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = new Mat(size, size, MatType.CV_8UC3, new Scalar(200, 200, 200))) Assert.True(ImgIo.Write(src, img));
        return (src, dir.At("out", name + ".png"));
    }

    private static readonly DateTime At = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

    private static SfxRegion Region(string id, double x) => new(id, new SfxBox(x, 100, 50, 60), 0.9, ["F001"]);

    /// <summary>칸마다 값이 든 기록</summary>
    private static SfxSidecar Full(string src) => SfxSidecar.For(src) with
    {
        Regions = [Region("FX001", 10), Region("FX002", 300)],
        RegionOverrides = [new("FX001", new SfxBox(12, 100, 40, 60), At)],
        ManualRegions = [new("manual-1a2b", new SfxBox(700, 700, 100, 50), At)],
        ResolvedRegions = [new("FX002", "b1", At)],
        DismissedRegionIds = ["FX009"],
        Blocks = [new SfxBlock("b1", "FX002", new SfxBox(300, 100, 50, 60), "ドン", "쾅", new SfxLayer(Enabled: false))],
        ErasePatches = [new SfxErasePatch("e1", 5, 6, 20, 25, 60, 60)],
        Off = true,
        Revision = "r1",
    };

    private static string Json(SfxSidecar r) => JsonSerializer.Serialize(r);

    [Fact]
    public void WriteThenLoad_RoundTripsEveryField()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        var record = Full(src);

        SfxSidecar.Write(outPath, record);
        var got = SfxSidecar.Load(outPath, src);

        Assert.NotNull(got);
        Assert.Equal(Json(record), Json(got));
        Assert.Equal(SfxSidecar.CurrentVersion, got.Version);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(outPath)!, ".neko", "p.sfx.json"), SfxSidecar.JsonPathFor(outPath));
    }

    [Fact]
    public void For_FillsTheOwnerOfTheSource()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);

        var r = SfxSidecar.For(src);

        Assert.Equal(3, r.Version);
        Assert.Equal("hayai-regions-v1", r.Producer);
        Assert.Equal(Path.GetFullPath(src), r.Source);
        Assert.Equal(new FileInfo(src).Length, r.SrcLen);
        Assert.Equal(ResultOwner.HashOf(src), r.SrcHash);
        Assert.Empty(r.Regions);
        Assert.False(r.Off);
        Assert.Equal("", r.Revision);
    }

    [Fact]
    public void Load_NoFile_IsNull()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);

        Assert.Null(SfxSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_OtherManuscript_IsNull()
    {
        // 고정 출력 폴더에 다른 원고 — 남의 기록을 제 것으로 읽으면 안 됨
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        var (other, _) = Page(dir, "q", 80);

        Assert.Null(SfxSidecar.Load(outPath, other));
    }

    [Fact]
    public void Load_SamePathResavedSource_IsOurs()
    {
        // 원고를 고쳐 같은 자리에 다시 저장 — Carrot처럼 쪽 기준으로 이어 씀 (detect-m9)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        using (var img = new Mat(90, 70, MatType.CV_8UC3, new Scalar(10, 20, 30))) Assert.True(ImgIo.Write(src, img));

        Assert.NotNull(SfxSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_MovedFolderSameBytes_IsOurs()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        var moved = dir.At("moved", "p.png");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Copy(src, moved);

        Assert.NotNull(SfxSidecar.Load(outPath, moved));
    }

    [Fact]
    public void Load_SameNameSameLengthOtherContent_IsNull()
    {
        // 다른 폴더의 같은 이름·같은 길이 원고 — 지문이 다르면 남의 것 (해상도 같은 bmp)
        using var dir = new TempDir();
        var src = dir.At("a", "p.bmp");
        var other = dir.At("b", "p.bmp");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(src, [1, 2, 3, 4]);
        File.WriteAllBytes(other, [9, 9, 9, 9]);
        var outPath = dir.At("out", "p.png");
        SfxSidecar.Write(outPath, SfxSidecar.For(src));

        Assert.Null(SfxSidecar.Load(outPath, other));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Source\":\"x\",\"Blocks\":[]}")]                                                    // 이름이 겹친 식자 정보
    [InlineData("{\"Source\":\"x\",\"SrcLen\":1,\"SrcW\":60,\"SrcH\":60,\"Candidates\":[],\"NextId\":1}")]   // 배포 안 한 A·B 꼴
    [InlineData("{\"Version\":2,\"Regions\":[]}")]
    public void Load_NotVersion3_IsNull(string json)
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(SfxSidecar.JsonPathFor(outPath))!);
        File.WriteAllText(SfxSidecar.JsonPathFor(outPath), json);

        Assert.Null(SfxSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_OurRecordOfAnotherVersion_IsNull()
    {
        // 주인이 맞아도 판이 3이 아니면 효과음 기록이 아님 (다른 판의 칸 뜻을 짐작하지 않음)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        var json = SfxSidecar.JsonPathFor(outPath);
        File.WriteAllText(json, File.ReadAllText(json).Replace("\"Version\":3", "\"Version\":4"));

        Assert.Null(SfxSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_NotJson_Throws()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(SfxSidecar.JsonPathFor(outPath))!);
        File.WriteAllText(SfxSidecar.JsonPathFor(outPath), "{ broken");

        var ex = Assert.Throws<InvalidDataException>(() => SfxSidecar.Load(outPath, src));
        Assert.Contains("깨졌다냥", ex.Message);
    }

    /// <summary>손으로 고쳐 깨진 기록 (빈 칸·빈 원소·파일 이름이 될 id에 경로 문자·크기 0)</summary>
    private static SfxSidecar Broken(SfxSidecar r, int which) => which switch
    {
        0 => r with { Regions = null! },
        1 => r with { Regions = [null!] },
        2 => r with { Regions = [Region("FX001", 1) with { Id = null! }] },
        3 => r with { Regions = [Region("FX001", 1) with { Box = null! }] },
        4 => r with { RegionOverrides = [new("FX001", null!, At)] },
        5 => r with { ManualRegions = [new(null!, new SfxBox(1, 1, 1, 1), At)] },
        6 => r with { ResolvedRegions = [new("FX001", null!, At)] },
        7 => r with { DismissedRegionIds = null! },
        8 => r with { DismissedRegionIds = [null!] },
        9 => r with { Blocks = [new SfxBlock("../b1", "FX001", new SfxBox(1, 1, 1, 1))] },
        10 => r with { Blocks = [new SfxBlock("b1", "FX001", null!)] },
        11 => r with { ErasePatches = [new SfxErasePatch("a\\b", 0, 0, 1, 1, 60, 60)] },
        12 => r with { ErasePatches = [new SfxErasePatch("e1", 0, 0, 1, 1, 0, 60)] },
        13 => r with { ErasePatches = [new SfxErasePatch("e1", 0, 0, 0, 1, 60, 60)] },
        14 => r with { ErasePatches = [null!] },
        15 => r with { Blocks = [new SfxBlock("", "FX001", new SfxBox(1, 1, 1, 1))] },
        _ => throw new ArgumentOutOfRangeException(nameof(which)),
    };

    [Theory]
    [InlineData(0)][InlineData(1)][InlineData(2)][InlineData(3)][InlineData(4)][InlineData(5)][InlineData(6)][InlineData(7)]
    [InlineData(8)][InlineData(9)][InlineData(10)][InlineData(11)][InlineData(12)][InlineData(13)][InlineData(14)][InlineData(15)]
    public void Load_BrokenRecord_Throws(int which)
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Broken(Full(src), which));

        Assert.Throws<InvalidDataException>(() => SfxSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_BrokenRecordOfAnotherManuscript_IsNull()
    {
        // 남의 기록은 깨졌어도 없는 셈 (그 자리의 새 원고가 새로 지음)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Broken(Full(src), 1));
        var (other, _) = Page(dir, "q", 80);

        Assert.Null(SfxSidecar.Load(outPath, other));
    }

    [Fact]
    public void Load_UnreadableButNotLocked_Throws()
    {
        // 클라우드 전용 파일·권한처럼 잠금이 아닌 까닭으로 못 읽은 기록을 '없음'으로 치면 다시 감지해 결정·결과를 덮음
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));

        using (new PipelineTestHelpers.DenyRead(SfxSidecar.JsonPathFor(outPath)))
            Assert.Throws<IOException>(() => SfxSidecar.Load(outPath, src));

        Assert.NotNull(SfxSidecar.Load(outPath, src));   // 풀리면 다시 읽힘
    }

    [Fact]
    public void Load_HeldBriefly_WaitsAndReads()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        var json = SfxSidecar.JsonPathFor(outPath);
        // 다른 프로그램처럼 쥐었다가 0.15초 뒤에 놓음 — 전용 스레드로
        var held = new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() => { Thread.Sleep(150); held.Dispose(); }) { IsBackground = true };
        release.Start();

        var got = SfxSidecar.Load(json, src, retries: 60, waitMs: 25);
        release.Join();

        Assert.NotNull(got);
    }

    [Fact]
    public void Load_HeldThroughout_Throws()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        var json = SfxSidecar.JsonPathFor(outPath);

        using (new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var ex = Assert.Throws<IOException>(() => SfxSidecar.Load(json, src, retries: 1, waitMs: 20));
            Assert.Contains("잠시 뒤", ex.Message);
        }
        Assert.NotNull(SfxSidecar.Load(outPath, src));   // 놓이면 다시 읽힘
    }

    [Fact]
    public void Write_LeavesNoPartFiles_SameRecordSameBytes()
    {
        // 같은 기록이면 바이트까지 같음 — 하네스·시험의 해시 대조
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        SfxSidecar.Write(outPath, Full(src));
        var first = File.ReadAllBytes(SfxSidecar.JsonPathFor(outPath));

        SfxSidecar.Write(outPath, Full(src));

        Assert.Equal(first, File.ReadAllBytes(SfxSidecar.JsonPathFor(outPath)));
        PipelineTestHelpers.AssertNoTempFiles(dir.Root);
    }

    private static KoharuManifest Found(params KoharuRegion[] effects) => new(200, 100, effects, 0, 0, 0);

    [Fact]
    public void Detected_BuildsTheCarrotRecord()
    {
        // Carrot pageWorkflowOcr: regions = 효과음 영역 (id·0~1000 상자·점수·출처), 고친 상자·손 상자·완료는 빔
        using var dir = new TempDir();
        var (src, _) = Page(dir);

        var r = SfxSidecar.Detected(Found(
            new KoharuRegion(1, "FX001", [10, 20, 70, 50], 0.91, null, ["F000", "F003"]),
            new KoharuRegion(2, "FX002", [100, 0, 199.5, 99], 0.4, [[1, 2, 3, 4]], ["F007"])), src, null);

        Assert.Equal(Json(SfxSidecar.For(src) with
        {
            Regions =
            [
                new SfxRegion("FX001", SfxBox.FromPixels(10, 20, 70, 50, 200, 100), 0.91, ["F000", "F003"]),
                new SfxRegion("FX002", SfxBox.FromPixels(100, 0, 199.5, 99, 200, 100), 0.4, ["F007"]),
            ],
        }), Json(r));
    }

    [Fact]
    public void Detected_NoEffects_IsAnEmptyRecord()
    {
        // 영역 0개도 기록 — 돌았다는 표시 (Carrot도 빈 regions를 씀)
        using var dir = new TempDir();
        var (src, _) = Page(dir);

        Assert.Equal(Json(SfxSidecar.For(src)), Json(SfxSidecar.Detected(Found(), src, null)));
    }

    [Fact]
    public void Detected_WithOld_KeepsErasePatchesAndOff_DropsTheRest()
    {
        // '효과음 다시 찾기' — 지운 자리는 그림에 남고(Carrot), 결정·결과 블록은 새 감지로 다시 시작 (detect-23)
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = Full(src);

        var r = SfxSidecar.Detected(Found(new KoharuRegion(1, "FX001", [10, 20, 70, 50], 0.5, null, ["F001"])), src, old);

        Assert.Equal(Json(SfxSidecar.For(src) with
        {
            Regions = [new SfxRegion("FX001", SfxBox.FromPixels(10, 20, 70, 50, 200, 100), 0.5, ["F001"])],
            ErasePatches = old.ErasePatches,
            Off = true,
        }), Json(r));
    }

    [Fact]
    public void SplitBoxes_EffectiveRegionsMinusDismissed()
    {
        // 고친 상자는 감지 상자를 바꾸고, 손 상자를 더하고, 삭제한 것은 뺌 (완료는 남음 — 효과음 흐름이 맡은 자리)
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var r = SfxSidecar.For(src) with
        {
            Regions = [Region("FX001", 10), Region("FX002", 300), Region("FX003", 600)],
            RegionOverrides = [new("FX001", new SfxBox(12, 100, 40, 60), At)],
            ManualRegions = [new("manual-a", new SfxBox(700, 700, 100, 50), At), new("manual-b", new SfxBox(1, 1, 5, 5), At)],
            ResolvedRegions = [new("FX003", "b1", At)],
            DismissedRegionIds = ["FX002", "manual-b"],
        };

        Assert.Equal(new[] { new Rect2d(12, 100, 40, 60), new Rect2d(600, 100, 50, 60), new Rect2d(700, 700, 100, 50) }, r.SplitBoxes());
    }

    [Fact]
    public void Files_NameEraseAndLayerById()
    {
        using var dir = new TempDir();
        var outPath = dir.At("out", "p.png");
        var files = SfxFiles.ForOut(outPath);

        Assert.EndsWith(Path.Combine(".neko", "p.sfx-erase-e3.png"), files.Erase("e3"));
        Assert.EndsWith(Path.Combine(".neko", "p.sfx-layer-b3.png"), files.Layer("b3"));
        Assert.Equal(SfxSidecar.JsonPathFor(outPath), files.Json);
        Assert.Equal(files, SfxFiles.Beside(LetterSidecar.BasePathFor(outPath)));
        Assert.Null(SfxFiles.Beside(dir.At("x", "p.png")));
    }
}
