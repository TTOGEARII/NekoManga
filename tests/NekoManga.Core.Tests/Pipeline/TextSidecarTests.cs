using System.Text.Json;
using System.Text.Json.Nodes;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>제목·그림 속 글 기록 판 1(TextSidecar): <c>.neko\&lt;이름&gt;.text.json</c> — 후보·고침·결과 블록·지운 조각·거절·숨긴 대사.
/// 효과음 기록(.sfx.json)과 따로 둠 (효과음 기록의 판·Off·다시 찾기가 글 결과를 건드리지 않게). 같은 경로라도 원고 내용이 바뀌면 남의 것</summary>
public class TextSidecarTests
{
    /// <summary>원고 파일(길이가 있는 png)과 결과 자리를 임시 폴더에 지음</summary>
    private static (string Source, string Out) Page(TempDir dir, string name = "p", int size = 60)
    {
        var src = dir.At("src", name + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = new Mat(size, size, MatType.CV_8UC3, new Scalar(200, 200, 200))) Assert.True(ImgIo.Write(src, img));
        return (src, dir.At("out", name + ".png"));
    }

    private static readonly DateTime At = new(2026, 12, 19, 9, 0, 0, DateTimeKind.Utc);

    private static SfxBox Box(double x, double w = 300) => new(x, 100, w, 100);

    /// <summary>기록에 든 후보 (x를 달리해 자리를 가름)</summary>
    private static TextRegion Region(string id, string kind, double x, bool auto = false) => new(id, kind, Box(x), "글", "auto", auto);

    /// <summary>이번 작업이 찾은 후보 (id는 합칠 때 정해짐)</summary>
    private static TextRegion Found(string kind, double x, bool auto = false) => new("", kind, Box(x), Auto: auto);

    private static string Json(object r) => JsonSerializer.Serialize(r);

    /// <summary>칸마다 값이 든 기록</summary>
    private static TextSidecar Full(string src) => TextSidecar.For(src) with
    {
        Regions =
        [
            new TextRegion("T001", TextKind.Title, new SfxBox(10, 20, 300, 80), "ろーちゃん", "auto", Auto: true, TitlePage: true,
                Hints: [new TextRegionHint(new SfxBox(10, 20, 150, 80), "ろーちゃん"), new TextRegionHint(new SfxBox(170, 20, 140, 80), "FUN BOOK")]),
            new TextRegion("T002", TextKind.Art, Box(500, 100)),
        ],
        ManualRegions = [new TextRegion("TM001", TextKind.Art, new SfxBox(700, 700, 100, 50), "", "sfx:FX003")],
        RegionOverrides = [new("T002", new SfxBox(510, 510, 90, 40), At)],
        KindOverrides = [new("T002", TextKind.Title, At)],
        DismissedRegionIds = ["T009"],
        ResolvedRegions = [new("T001", "txt-T001", true, At, "ko")],
        Blocks = [new SfxBlock("txt-T001", "T001", new SfxBox(10, 20, 300, 80), "ろーちゃん", "로짱", new SfxLayer(Enabled: false))],
        ErasePatches = [new SfxErasePatch("e1", 5, 6, 20, 25, 60, 60)],
        Refused = [new TextRefusal(new SfxBox(300, 300, 60, 40), "읽을 글이 없다냥", At)],
        HiddenDialogue = [new TextHiddenDialogue("b7", new SfxBox(20, 30, 100, 40), "こんにちは")],
        SfxMoves = [new TextSfxMove("T002", "manual-1a2b3c4d")],
        UserTranslations = [new TextUserTranslation("T002", "직접 적은 번역", At)],
        Off = true,
        Target = "en",
    };

    // ───────── 읽기·쓰기 ─────────

    [Fact]
    public void RoundTrip_AllFields()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        var record = Full(src);

        TextSidecar.Write(outPath, record);
        var got = TextSidecar.Load(outPath, src);

        Assert.NotNull(got);
        Assert.Equal(Json(record), Json(got));
        Assert.Equal(1, TextSidecar.CurrentVersion);
        Assert.Equal(TextSidecar.CurrentVersion, got.Version);
        // 칸이 통째로 빠지면 위 비교는 두 쪽이 같이 빠져 통과하므로 값으로도 봄
        Assert.Equal(["T001", "T002"], got.Regions.Select(g => g.Id));
        Assert.Equal(["ろーちゃん", "FUN BOOK"], got.Regions[0].Hints!.Select(h => h.Text));
        Assert.True(got.Regions[0].Auto);
        Assert.True(got.Regions[0].TitlePage);
        Assert.Equal("sfx:FX003", got.ManualRegions.Single().Origin);
        Assert.Equal(new SfxBox(510, 510, 90, 40), got.RegionOverrides.Single().Box);
        Assert.Equal(TextKind.Title, got.KindOverrides.Single().Kind);
        Assert.Equal(["T009"], got.DismissedRegionIds);
        Assert.Equal(("txt-T001", true, "ko"), (got.ResolvedRegions.Single().BlockId, got.ResolvedRegions.Single().Auto, got.ResolvedRegions.Single().Target));
        Assert.Equal("로짱", got.Blocks.Single().Translation);
        Assert.Equal("e1", got.ErasePatches.Single().Id);
        Assert.Equal("읽을 글이 없다냥", got.Refused.Single().Reason);
        Assert.Equal("こんにちは", got.HiddenDialogue.Single().SourceText);
        Assert.Equal(new TextSfxMove("T002", "manual-1a2b3c4d"), got.SfxMoves.Single());
        Assert.Equal(("T002", "직접 적은 번역"), (got.UserTranslations.Single().RegionId, got.UserTranslations.Single().Text));
        Assert.True(got.Off);
        Assert.Equal("en", got.Target);
        var path = TextSidecar.JsonPathFor(outPath);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(outPath)!, ".neko", "p.text.json"), path);
        Assert.DoesNotContain("HasLayers", File.ReadAllText(path));   // 파생 값은 안 적음
    }

    [Fact]
    public void Load_RecordWithoutUserTranslations_ReadsAsNone()
    {
        // 손으로 넣은 번역 칸이 없던 기록은 빈 목록으로 읽힘 (판을 안 올림)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var path = TextSidecar.JsonPathFor(outPath);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(node.Remove("UserTranslations"));
        File.WriteAllText(path, node.ToJsonString());

        var got = TextSidecar.Load(outPath, src);

        Assert.NotNull(got);
        Assert.Empty(got.UserTranslations);
        Assert.Equal(["T001", "T002"], got.Regions.Select(g => g.Id));
    }

    [Fact]
    public void For_FillsTheOwnerOfTheSource()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);

        var r = TextSidecar.For(src);

        Assert.Equal(1, r.Version);
        Assert.Equal(Path.GetFullPath(src), r.Source);
        Assert.Equal(new FileInfo(src).Length, r.SrcLen);
        Assert.Equal(ResultOwner.HashOf(src), r.SrcHash);
        Assert.NotEqual("", r.SrcHash);
        Assert.Empty(r.Regions);
        Assert.False(r.Off);
        Assert.False(r.HasLayers);
    }

    [Fact]
    public void Load_Missing_ReturnsNull()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);

        Assert.Null(TextSidecar.Load(outPath, src));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"Version\":2,\"Regions\":[]}")]
    [InlineData("{\"Version\":3,\"Regions\":[]}")]                                                      // 효과음 기록 꼴
    [InlineData("{\"Source\":\"x\",\"Blocks\":[]}")]                                                    // 이름이 겹친 식자 정보
    [InlineData("{\"Version\":\"1\",\"Regions\":[]}")]                                                   // 판이 수가 아님
    [InlineData("[1]")]
    public void Load_OtherVersion_ReturnsNull(string json)
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(TextSidecar.JsonPathFor(outPath))!);
        File.WriteAllText(TextSidecar.JsonPathFor(outPath), json);

        Assert.Null(TextSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_OurRecordOfAnotherVersion_ReturnsNull()
    {
        // 주인이 맞아도 판이 1이 아니면 이 기록이 아님 (다른 판의 칸 뜻을 짐작하지 않음)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var json = TextSidecar.JsonPathFor(outPath);
        File.WriteAllText(json, File.ReadAllText(json).Replace("\"Version\":1", "\"Version\":2"));

        Assert.Null(TextSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_OtherManuscript_ReturnsNull()
    {
        // 고정 출력 폴더에 다른 원고 — 남의 기록을 제 것으로 읽으면 안 됨
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var (other, _) = Page(dir, "q", 80);

        Assert.Null(TextSidecar.Load(outPath, other));
    }

    [Fact]
    public void Load_SourceContentChanged_ReturnsNull()
    {
        // 같은 자리에 다른 내용으로 다시 저장한 원고 — 끝난 제목이 엉뚱한 자리에 얹히지 않게 남의 것으로 봄 (효과음 기록은 이어 씀)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        SfxSidecar.Write(outPath, SfxSidecar.For(src));
        Assert.NotNull(TextSidecar.Load(outPath, src));   // 그대로면 이어 씀

        using (var img = new Mat(90, 70, MatType.CV_8UC3, new Scalar(10, 20, 30))) Assert.True(ImgIo.Write(src, img));

        Assert.Null(TextSidecar.Load(outPath, src));
        Assert.NotNull(SfxSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_SourceSameLengthOtherBytes_ReturnsNull()
    {
        // 길이가 같아도 내용이 다르면 (해상도 같은 bmp)
        using var dir = new TempDir();
        var src = dir.At("src", "p.bmp");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        File.WriteAllBytes(src, [1, 2, 3, 4]);
        var outPath = dir.At("out", "p.png");
        TextSidecar.Write(outPath, TextSidecar.For(src));
        Assert.NotNull(TextSidecar.Load(outPath, src));

        File.WriteAllBytes(src, [9, 9, 9, 9]);

        Assert.Null(TextSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_RecordWithoutHash_StaysOursAtTheSamePath()
    {
        // 지문을 못 낸 채 적힌 기록은 견줄 것이 없음 — 같은 경로면 이어 씀
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src) with { SrcHash = "" });
        using (var img = new Mat(90, 70, MatType.CV_8UC3, new Scalar(10, 20, 30))) Assert.True(ImgIo.Write(src, img));

        Assert.NotNull(TextSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_SourceMissingNow_StaysOursAtTheSamePath()
    {
        // 지금 지문을 못 내면(원고가 없어짐·잠김) 같은 경로로만 봄
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        File.Delete(src);

        Assert.NotNull(TextSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_MovedFolderSameBytes_IsOurs()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var moved = dir.At("moved", "p.png");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Copy(src, moved);

        Assert.NotNull(TextSidecar.Load(outPath, moved));
    }

    [Fact]
    public void Load_SameNameSameLengthOtherContent_ReturnsNull()
    {
        // 다른 폴더의 같은 이름·같은 길이 원고 — 지문이 다르면 남의 것
        using var dir = new TempDir();
        var src = dir.At("a", "p.bmp");
        var other = dir.At("b", "p.bmp");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(src, [1, 2, 3, 4]);
        File.WriteAllBytes(other, [9, 9, 9, 9]);
        var outPath = dir.At("out", "p.png");
        TextSidecar.Write(outPath, TextSidecar.For(src));

        Assert.Null(TextSidecar.Load(outPath, other));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_OtherNameSameBytes_ReturnsNull(bool withoutHash)
    {
        // 경로·이름이 다른 원고는 내용이 같아도 남의 것 — 지문 없는 기록도 (지문보다 경로·이름·길이를 먼저 봄)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, withoutHash ? Full(src) with { SrcHash = "" } : Full(src));
        var copy = dir.At("src", "q.png");
        File.Copy(src, copy);

        Assert.Null(TextSidecar.Load(outPath, copy));
    }

    [Fact]
    public void Load_RecordWithoutSfxMoves_ReadsAsBefore()
    {
        // 효과음으로 옮긴 것의 칸이 생기기 전의 기록 — 그 칸 없이 그대로 읽힘
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        var record = Full(src) with { SfxMoves = [] };
        var old = JsonNode.Parse(Json(record))!.AsObject();
        Assert.True(old.Remove(nameof(TextSidecar.SfxMoves)));
        Directory.CreateDirectory(Path.GetDirectoryName(TextSidecar.JsonPathFor(outPath))!);
        File.WriteAllText(TextSidecar.JsonPathFor(outPath), old.ToJsonString());

        var got = TextSidecar.Load(outPath, src);

        Assert.NotNull(got);
        Assert.Empty(got.SfxMoves);
        Assert.Equal(Json(record), Json(got));
    }

    [Fact]
    public void Load_RecordWithoutTarget_ReadsAsBefore()
    {
        // 목표 언어 칸(기록·결과마다)이 생기기 전의 기록 — 그 칸 없이 빈 값(지금 목표 언어와 같은 것으로 보는 옛 기록)으로 읽힘
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        var full = Full(src);
        var record = full with { Target = "", ResolvedRegions = [.. full.ResolvedRegions.Select(d => d with { Target = "" })] };
        var old = JsonNode.Parse(Json(record))!.AsObject();
        Assert.True(old.Remove(nameof(TextSidecar.Target)));
        foreach (var d in old[nameof(TextSidecar.ResolvedRegions)]!.AsArray()) Assert.True(d!.AsObject().Remove(nameof(TextResolved.Target)));
        Directory.CreateDirectory(Path.GetDirectoryName(TextSidecar.JsonPathFor(outPath))!);
        File.WriteAllText(TextSidecar.JsonPathFor(outPath), old.ToJsonString());

        var got = TextSidecar.Load(outPath, src);

        Assert.NotNull(got);
        Assert.Equal("", got.Target);
        Assert.Equal([""], got.ResolvedRegions.Select(d => d.Target));
        Assert.Equal(Json(record), Json(got));
    }

    [Fact]
    public void Load_NotJson_Throws()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(TextSidecar.JsonPathFor(outPath))!);
        File.WriteAllText(TextSidecar.JsonPathFor(outPath), "{ broken");

        var ex = Assert.Throws<InvalidDataException>(() => TextSidecar.Load(outPath, src));
        Assert.Contains("깨졌다냥", ex.Message);
        Assert.Contains("p.text.json", ex.Message);
    }

    /// <summary>손으로 고쳐 깨진 기록 (빈 칸·빈 원소·파일 이름이 될 id에 경로 문자·크기 0)</summary>
    private static TextSidecar Broken(TextSidecar r, int which) => which switch
    {
        0 => r with { Regions = null! },
        1 => r with { Regions = [null!] },
        2 => r with { Regions = [Region("T001", TextKind.Art, 1) with { Id = null! }] },
        3 => r with { Regions = [Region("T001", TextKind.Art, 1) with { Box = null! }] },
        4 => r with { Regions = [Region("T001", TextKind.Art, 1) with { Kind = null! }] },
        5 => r with { Regions = [Region("T001", TextKind.Art, 1) with { RecognizedText = null! }] },
        6 => r with { Regions = [Region("T001", TextKind.Art, 1) with { Origin = null! }] },
        7 => r with { Regions = [Region("T001", TextKind.Title, 1) with { Hints = [null!] }] },
        8 => r with { Regions = [Region("T001", TextKind.Title, 1) with { Hints = [new TextRegionHint(null!, "x")] }] },
        9 => r with { Regions = [Region("T001", TextKind.Title, 1) with { Hints = [new TextRegionHint(Box(1), null!)] }] },
        10 => r with { ManualRegions = null! },
        11 => r with { ManualRegions = [Region("TM001", TextKind.Art, 1) with { Box = null! }] },
        12 => r with { RegionOverrides = null! },
        13 => r with { RegionOverrides = [new("T001", null!, At)] },
        14 => r with { KindOverrides = null! },
        15 => r with { KindOverrides = [new(null!, TextKind.Art, At)] },
        16 => r with { KindOverrides = [new("T001", null!, At)] },
        17 => r with { DismissedRegionIds = null! },
        18 => r with { DismissedRegionIds = [null!] },
        19 => r with { ResolvedRegions = null! },
        20 => r with { ResolvedRegions = [new("T001", null!, true, At)] },
        21 => r with { Blocks = null! },
        22 => r with { Blocks = [new SfxBlock("../b1", "T001", Box(1))] },
        23 => r with { Blocks = [new SfxBlock("", "T001", Box(1))] },
        24 => r with { Blocks = [new SfxBlock("b1", "T001", null!)] },
        25 => r with { ErasePatches = null! },
        26 => r with { ErasePatches = [new SfxErasePatch("a\\b", 0, 0, 1, 1, 60, 60)] },
        27 => r with { ErasePatches = [new SfxErasePatch("e1", 0, 0, 0, 1, 60, 60)] },
        28 => r with { ErasePatches = [new SfxErasePatch("e1", 0, 0, 1, 1, 0, 60)] },
        29 => r with { ErasePatches = [null!] },
        30 => r with { Refused = null! },
        31 => r with { Refused = [new TextRefusal(null!, "x", At)] },
        32 => r with { Refused = [new TextRefusal(Box(1), null!, At)] },
        33 => r with { HiddenDialogue = null! },
        34 => r with { HiddenDialogue = [new TextHiddenDialogue("b1", null!, "x")] },
        35 => r with { HiddenDialogue = [new TextHiddenDialogue("b1", Box(1), null!)] },
        36 => r with { SrcHash = null! },
        37 => r with { SfxMoves = null! },
        38 => r with { SfxMoves = [null!] },
        39 => r with { SfxMoves = [new TextSfxMove(null!, "manual-1a2b3c4d")] },
        40 => r with { SfxMoves = [new TextSfxMove("T002", null!)] },
        41 => r with { UserTranslations = null! },
        42 => r with { UserTranslations = [null!] },
        43 => r with { UserTranslations = [new TextUserTranslation(null!, "번역", At)] },
        44 => r with { UserTranslations = [new TextUserTranslation("T001", null!, At)] },
        _ => throw new ArgumentOutOfRangeException(nameof(which)),
    };

    public static IEnumerable<object[]> BrokenCases => Enumerable.Range(0, 45).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(BrokenCases))]
    public void Load_Broken_Throws(int which)
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Broken(Full(src), which));

        Assert.Throws<InvalidDataException>(() => TextSidecar.Load(outPath, src));
    }

    [Fact]
    public void Load_BrokenRecordOfAnotherManuscript_ReturnsNull()
    {
        // 남의 기록은 깨졌어도 없는 셈 (그 자리의 새 원고가 새로 지음)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Broken(Full(src), 1));
        var (other, _) = Page(dir, "q", 80);

        Assert.Null(TextSidecar.Load(outPath, other));
    }

    [Fact]
    public void Load_UnreadableButNotLocked_Throws()
    {
        // 클라우드 전용 파일·권한처럼 잠금이 아닌 까닭으로 못 읽은 기록을 '없음'으로 치면 다시 찾아 끝난 제목을 덮음
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));

        using (new PipelineTestHelpers.DenyRead(TextSidecar.JsonPathFor(outPath)))
            Assert.Throws<IOException>(() => TextSidecar.Load(outPath, src));

        Assert.NotNull(TextSidecar.Load(outPath, src));   // 풀리면 다시 읽힘
    }

    [Fact]
    public void Load_HeldBriefly_WaitsAndReads()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var json = TextSidecar.JsonPathFor(outPath);
        // 다른 프로그램처럼 쥐었다가 0.15초 뒤에 놓음 — 전용 스레드로
        var held = new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() => { Thread.Sleep(150); held.Dispose(); }) { IsBackground = true };
        release.Start();

        var got = TextSidecar.Load(json, src, retries: 60, waitMs: 25);
        release.Join();

        Assert.NotNull(got);
    }

    [Fact]
    public void Load_HeldThroughout_Throws()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var json = TextSidecar.JsonPathFor(outPath);

        using (new FileStream(json, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var ex = Assert.Throws<IOException>(() => TextSidecar.Load(json, src, retries: 1, waitMs: 20));
            Assert.Contains("잠시 뒤", ex.Message);
        }
        Assert.NotNull(TextSidecar.Load(outPath, src));   // 놓이면 다시 읽힘
    }

    [Fact]
    public void Write_LeavesNoPart()
    {
        // 같은 기록이면 바이트까지 같음 — 하네스·시험의 해시 대조, 임시 파일 안 남음
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        TextSidecar.Write(outPath, Full(src));
        var first = File.ReadAllBytes(TextSidecar.JsonPathFor(outPath));

        TextSidecar.Write(outPath, Full(src));

        Assert.Equal(first, File.ReadAllBytes(TextSidecar.JsonPathFor(outPath)));
        PipelineTestHelpers.AssertNoTempFiles(dir.Root);
    }

    [Fact]
    public void HasLayers_NeedsAResultAndNotOff()
    {
        var empty = new TextSidecar();

        Assert.False(empty.HasLayers);
        Assert.True((empty with { Blocks = [new SfxBlock("b1", "T001", Box(1))] }).HasLayers);
        Assert.True((empty with { ErasePatches = [new SfxErasePatch("e1", 0, 0, 1, 1, 60, 60)] }).HasLayers);
        Assert.False((empty with { Regions = [Region("T001", TextKind.Title, 1)], ManualRegions = [Region("TM001", TextKind.Art, 1)] }).HasLayers);   // 후보만으론 얹을 것이 없음
        Assert.False((empty with { Blocks = [new SfxBlock("b1", "T001", Box(1))], ErasePatches = [new SfxErasePatch("e1", 0, 0, 1, 1, 60, 60)], Off = true }).HasLayers);
    }

    [Theory]
    [InlineData(0, 0, 100, 100, 0, 0, 100, 100, 1.0)]          // 같은 상자
    [InlineData(0, 0, 100, 100, 100, 0, 100, 100, 0.0)]        // 변만 닿음
    [InlineData(0, 0, 100, 100, 500, 500, 100, 100, 0.0)]      // 떨어짐
    [InlineData(0, 0, 100, 100, 200, 0, 100, 100, 0.0)]        // 가로로만 떨어짐
    [InlineData(0, 0, 100, 100, 0, 200, 100, 100, 0.0)]        // 세로로만 떨어짐
    [InlineData(0, 0, 100, 100, 110, 110, 1, 1, 0.0)]          // 두 방향으로 떨어진 작은 상자
    [InlineData(0, 0, 300, 100, 100, 0, 300, 100, 0.5)]        // 가로로 1/3 밀림
    [InlineData(0, 0, 100, 100, 50, 0, 100, 100, 1.0 / 3)]     // 반 겹침
    [InlineData(0, 0, 100, 100, 0, 0, 50, 50, 0.25)]           // 안에 듦
    public void Iou_IsIntersectionOverUnion(double ax, double ay, double aw, double ah, double bx, double by, double bw, double bh, double expected)
    {
        var a = new SfxBox(ax, ay, aw, ah);
        var b = new SfxBox(bx, by, bw, bh);

        Assert.Equal(expected, TextSidecar.Iou(a, b), 9);
        Assert.Equal(TextSidecar.Iou(a, b), TextSidecar.Iou(b, a));
    }

    // ───────── 합치기 ─────────

    [Fact]
    public void WithFound_FromNothing_NumbersFromT001AndOwnsTheSource()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);

        var got = TextSidecar.WithFound(null, src, [Found(TextKind.Title, 0), Found(TextKind.Art, 400)]);

        Assert.Equal(["T001", "T002"], got.Regions.Select(g => g.Id));
        Assert.Equal(Json(TextSidecar.For(src)), Json(got with { Regions = [] }));
        Assert.Equal(1, got.Version);
    }

    [Theory]
    [InlineData(100, true)]      // 교집합 200 ÷ 합집합 400 = 0.5
    [InlineData(101, false)]
    public void WithFound_ReusesIdByOverlap(double shift, bool reused)
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Regions = [Region("T001", TextKind.Title, 0)] };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, shift)]);

        Assert.Equal(reused ? "T001" : "T002", got.Regions.Single().Id);
        Assert.Equal(Box(shift), got.Regions.Single().Box);   // 상자는 이번에 찾은 것
    }

    [Fact]
    public void WithFound_ReusesIdByOverlap_AnyOrder_SameKindOnly()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Regions = [Region("T001", TextKind.Title, 0), Region("T002", TextKind.Art, 600)] };

        // 찾은 순서가 달라도 · 상자가 조금 움직여도 이어받고, 자리가 같아도 종류가 다르면 새 id
        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Art, 605), Found(TextKind.Title, 10), Found(TextKind.Title, 600)]);

        Assert.Equal(["T002", "T001", "T003"], got.Regions.Select(g => g.Id));
    }

    [Fact]
    public void WithFound_ReusesIdByOverlap_BestOverlapWinsAndOldIdGoesOnce()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Regions = [Region("T001", TextKind.Title, 0)] };

        // 둘 다 옛 후보와 겹쳐도 더 겹친 쪽만 옛 id를 받고, 다른 쪽은 새 id
        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 100), Found(TextKind.Title, 20)]);

        Assert.Equal(["T002", "T001"], got.Regions.Select(g => g.Id));
    }

    [Theory]
    [InlineData("dismissed")]
    [InlineData("box")]
    [InlineData("kind")]
    [InlineData("sfx")]
    [InlineData("typed")]
    public void WithFound_UserMarkedFoundAsOtherKind_KeepsIdAndMark(string mark)
    {
        // 사용자가 손댄 후보는 제목 쪽 판정이 바뀌어 다른 종류로 찾혀도 옛 id와 표시를 이어받음 (뺀 것이 다음 작업에서 자동으로 안 가게)
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with
        {
            Regions = [Region("T001", TextKind.Art, 0)],
            DismissedRegionIds = mark == "dismissed" ? ["T001"] : [],
            RegionOverrides = mark == "box" ? [new("T001", Box(5), At)] : [],
            KindOverrides = mark == "kind" ? [new("T001", TextKind.Title, At)] : [],
            SfxMoves = mark == "sfx" ? [new("T001", "manual-00000001")] : [],
            UserTranslations = mark == "typed" ? [new("T001", "번역", At)] : [],
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 10, auto: true)]);

        var region = Assert.Single(got.Regions);
        Assert.Equal(("T001", TextKind.Title, true), (region.Id, region.Kind, region.Auto));   // 종류·Auto는 이번에 찾은 값
        Assert.Equal(Json(old.DismissedRegionIds), Json(got.DismissedRegionIds));
        Assert.Equal(Json(old.RegionOverrides), Json(got.RegionOverrides));
        Assert.Equal(Json(old.KindOverrides), Json(got.KindOverrides));
        Assert.Equal(Json(old.SfxMoves), Json(got.SfxMoves));
        Assert.Equal(Json(old.UserTranslations), Json(got.UserTranslations));
    }

    [Fact]
    public void WithFound_UntouchedFoundAsOtherKind_GetsANewId()
    {
        // 손대지 않은 후보는 지금처럼 같은 종류끼리만 이어받음 — 다른 종류로 찾히면 새 id
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Regions = [Region("T001", TextKind.Art, 0)] };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 10)]);

        Assert.Equal(["T002"], got.Regions.Select(g => g.Id));
    }

    [Fact]
    public void WithFound_SameKindPairsFirst_ThenUserMarkedOfOtherKind()
    {
        // 같은 종류의 짝이 먼저 — 손댄 다른 종류 후보가 더 겹쳐도 같은 종류가 id를 가져가고, 남은 찾은 것만 다른 종류의 손댄 후보를 이어받음
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with
        {
            Regions = [Region("T001", TextKind.Title, 0), Region("T002", TextKind.Art, 10), Region("T003", TextKind.Art, 600)],
            DismissedRegionIds = ["T002", "T003"],
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 10), Found(TextKind.Title, 605)]);

        Assert.Equal(["T001", "T003"], got.Regions.Select(g => g.Id));
        Assert.Equal(["T003"], got.DismissedRegionIds);
    }

    [Fact]
    public void WithFound_FinishedFoundAsOtherKind_StaysInItsPlace()
    {
        // 끝난 후보는 다른 종류로 찾혀도 이어받지 않고 옛 자리에 남음 — 새로 찾은 것은 새 id
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var finished = Region("T001", TextKind.Art, 0);
        var old = TextSidecar.For(src) with
        {
            Regions = [finished],
            RegionOverrides = [new("T001", Box(5), At)],
            ResolvedRegions = [new("T001", "txt-T001", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", Box(0))],
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 10)]);

        Assert.Equal(["T001", "T002"], got.Regions.Select(g => g.Id));
        Assert.Equal(Json(finished), Json(got.Regions[0]));
        Assert.Equal(TextKind.Title, got.Regions[1].Kind);
    }

    [Fact]
    public void WithFound_NewIdsContinue()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var first = TextSidecar.WithFound(null, src, [Found(TextKind.Title, 0), Found(TextKind.Art, 400), Found(TextKind.Art, 800)]);
        Assert.Equal(["T001", "T002", "T003"], first.Regions.Select(g => g.Id));

        // T002는 사라지고 새 후보 둘 — 새 번호는 옛 번호 뒤로 이어 붙음 (빠진 번호를 되쓰지 않음)
        var second = TextSidecar.WithFound(first, src, [Found(TextKind.Title, 0), Found(TextKind.Art, 800), Found(TextKind.Art, 600), Found(TextKind.Art, 100)]);

        Assert.Equal(["T001", "T003", "T004", "T005"], second.Regions.Select(g => g.Id));
    }

    [Fact]
    public void WithFound_NewIdsContinue_PastTheIdsOfKeptResults()
    {
        // 끝난 후보는 못 찾아도 남으므로 그 번호를 새 후보에 주면 새 후보가 '끝난 것'으로 보임
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var first = TextSidecar.WithFound(null, src, [Found(TextKind.Title, 0), Found(TextKind.Title, 500)]) with
        {
            ResolvedRegions = [new("T002", "txt-T002", false, At)],
            Blocks = [new SfxBlock("txt-T002", "T002", Box(500))],
        };
        var second = TextSidecar.WithFound(first, src, [Found(TextKind.Title, 0)]);   // T002가 안 찾아짐 — 끝난 것이라 남음
        Assert.Equal(["T001", "T002"], second.Regions.Select(g => g.Id));

        var third = TextSidecar.WithFound(second, src, [Found(TextKind.Title, 0), Found(TextKind.Art, 700)]);

        Assert.Equal(["T001", "T002", "T003"], third.Regions.Select(g => g.Id));
    }

    [Theory]
    [InlineData("resolved")]
    [InlineData("block")]
    [InlineData("manual")]
    public void WithFound_NewIdsContinue_PastEveryIdTheKeptPartsPointAt(string via)
    {
        // 끝난 표시·결과 블록·손 상자가 가리키는 번호는 (찾은 후보에 없어도) 새 후보가 이어받지 않음
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Regions = [Region("T001", TextKind.Title, 0)] };
        old = via switch
        {
            "resolved" => old with { ResolvedRegions = [new("T007", "txt-T007", false, At)] },
            "block" => old with { Blocks = [new SfxBlock("txt-T007", "T007", Box(500))] },
            _ => old with { ManualRegions = [Region("T007", TextKind.Art, 500)] },
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0), Found(TextKind.Art, 700)]);

        Assert.Equal(["T001", "T008"], got.Regions.Select(g => g.Id));
    }

    [Fact]
    public void WithFound_NewIdsContinue_ManualIdsAreAnotherSeries()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { ManualRegions = [Region("TM007", TextKind.Art, 800)] };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0)]);

        Assert.Equal(["T001"], got.Regions.Select(g => g.Id));
        Assert.Equal(["TM007"], got.ManualRegions.Select(g => g.Id));
    }

    [Fact]
    public void NextId_ContinuesAfterTheHighestOfThatHead()
    {
        Assert.Equal("T001", TextSidecar.NextId(TextSidecar.FoundIdHead, []));
        Assert.Equal("TM001", TextSidecar.NextId(TextSidecar.ManualIdHead, []));
        Assert.Equal("T004", TextSidecar.NextId("T", ["T001", "T003", "TM009", "txt-T020", "T", "Tx5"]));   // 다른 머리말·수가 아닌 것은 안 셈
        Assert.Equal("TM010", TextSidecar.NextId("TM", ["T001", "TM009", "TM002"]));
        Assert.Equal("T1000", TextSidecar.NextId("T", ["T999"]));
    }

    [Fact]
    public void WithFound_NewIdsContinue_PastThreeDigits()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Regions = [Region("T999", TextKind.Art, 0)] };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 500)]);

        Assert.Equal("T1000", got.Regions.Single().Id);
    }

    [Fact]
    public void WithFound_DropsEditsOfVanished()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with
        {
            Regions = [Region("T001", TextKind.Title, 0), Region("T002", TextKind.Art, 400)],
            ManualRegions = [Region("TM001", TextKind.Art, 800)],
            RegionOverrides = [new("T001", Box(1), At), new("T002", Box(2), At), new("TM001", Box(3), At), new("T009", Box(4), At)],
            KindOverrides = [new("T001", TextKind.Art, At), new("T002", TextKind.Title, At), new("TM001", TextKind.Title, At)],
            DismissedRegionIds = ["T001", "T002", "TM001", "T009"],
            UserTranslations = [new("T001", "가", At), new("T002", "나", At), new("TM001", "다", At), new("T009", "라", At)],
        };

        // T002가 사라짐 (T009는 처음부터 없던 번호)
        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0)]);

        Assert.Equal(["T001", "TM001"], got.RegionOverrides.Select(o => o.RegionId));
        Assert.Equal(["T001", "TM001"], got.KindOverrides.Select(o => o.RegionId));
        Assert.Equal(["T001", "TM001"], got.DismissedRegionIds);
        Assert.Equal(["가", "다"], got.UserTranslations.Select(o => o.Text));
        Assert.Equal(Box(1), got.RegionOverrides[0].Box);   // 남는 고침은 값 그대로
        Assert.Equal(["TM001"], got.ManualRegions.Select(m => m.Id));   // 손 상자는 늘 남음
    }

    [Fact]
    public void WithFound_KeepsResolvedRegionNotFoundAgain()
    {
        // 끝난 후보는 이번에 못 찾아도 값·고침 그대로 남음 (번역기가 끝난 자리를 비켜 두어 안 찾아짐 — 지우면 창이 그 결과를 못 되돌림), 안 끝난 후보는 전처럼 사라짐
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var finished = Region("T001", TextKind.Art, 0, auto: true) with { TitlePage = true, Hints = [new TextRegionHint(Box(0), "글")] };
        var old = TextSidecar.For(src) with
        {
            Regions = [finished, Region("T002", TextKind.Art, 400), Region("T003", TextKind.Art, 800)],
            RegionOverrides = [new("T001", Box(1), At), new("T002", Box(2), At)],
            KindOverrides = [new("T001", TextKind.Title, At), new("T002", TextKind.Title, At)],
            ResolvedRegions = [new("T001", "txt-T001", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", Box(0))],
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Art, 800)]);   // T003만 다시 찾음

        Assert.Equal(["T001", "T003"], got.Regions.Select(g => g.Id));
        Assert.Equal(Json(finished), Json(got.Regions[0]));   // 값 그대로 (Auto·TitlePage·Hints도)
        Assert.Equal(["T001"], got.RegionOverrides.Select(o => o.RegionId));
        Assert.Equal(["T001"], got.KindOverrides.Select(o => o.RegionId));
        Assert.Equal(Json(old.ResolvedRegions), Json(got.ResolvedRegions));
        Assert.Equal(Json(old.Blocks), Json(got.Blocks));
    }

    [Fact]
    public void WithFound_ResolvedRegionFoundAgain_IsNotKeptTwice()
    {
        // 끝난 후보를 이번에도 찾으면 전처럼 id를 이어받음 — 옛 것이 하나 더 남지 않고 칸은 이번에 찾은 값
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with
        {
            Regions = [Region("T001", TextKind.Title, 0)],
            ResolvedRegions = [new("T001", "txt-T001", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", Box(0))],
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0, auto: true)]);

        var region = Assert.Single(got.Regions);
        Assert.Equal(("T001", true), (region.Id, region.Auto));
    }

    [Fact]
    public void WithFound_ResolvedRegionNotFound_KeepsItsPlaceAndTheSameJson()
    {
        // 끝난 후보는 옛 자리에 남아, 같은 것을 또 찾으면 같은 기록 — 러너가 다시 쓰지 않음
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var first = TextSidecar.WithFound(null, src, [Found(TextKind.Art, 0), Found(TextKind.Art, 400), Found(TextKind.Art, 800)]) with
        {
            ResolvedRegions = [new("T001", "txt-T001", false, At), new("T003", "txt-T003", false, At)],
            Blocks = [new SfxBlock("txt-T001", "T001", Box(0)), new SfxBlock("txt-T003", "T003", Box(800))],
        };

        var second = TextSidecar.WithFound(first, src, [Found(TextKind.Art, 400)]);   // 끝난 첫째·셋째는 못 찾음
        var third = TextSidecar.WithFound(second, src, [Found(TextKind.Art, 400)]);

        Assert.Equal(["T001", "T002", "T003"], second.Regions.Select(g => g.Id));
        Assert.Equal(Json(first), Json(second));
        Assert.Equal(Json(second), Json(third));
    }

    [Fact]
    public void WithFound_KeepsResultsAndRefusals()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = Full(src);

        // 아무것도 못 찾아도 끝난 일은 그대로 (끝난 후보 T001도 남고 T002는 사라짐)
        var got = TextSidecar.WithFound(old, src, []);

        Assert.Equal(Json(old.ResolvedRegions), Json(got.ResolvedRegions));
        Assert.Equal(Json(old.Blocks), Json(got.Blocks));
        Assert.Equal(Json(old.ErasePatches), Json(got.ErasePatches));
        Assert.Equal(Json(old.Refused), Json(got.Refused));
        Assert.Equal(Json(old.HiddenDialogue), Json(got.HiddenDialogue));
        Assert.Equal(Json(old.ManualRegions), Json(got.ManualRegions));
        Assert.True(got.Off);
        Assert.Equal("en", got.Target);   // 결과를 넣은 언어도 그대로
        Assert.Equal(Json(old.Regions[0]), Json(Assert.Single(got.Regions)));
    }

    [Fact]
    public void WithFound_KeepsSfxMovesOfAlive()
    {
        // 효과음으로 옮긴 후보가 사라지면 그 흔적도 버림 (그 그린 영역은 보통 효과음 후보로 남음)
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with
        {
            Regions = [Region("T001", TextKind.Title, 0), Region("T002", TextKind.Art, 400)],
            ManualRegions = [Region("TM001", TextKind.Art, 800)],
            DismissedRegionIds = ["T001", "T002", "TM001"],
            SfxMoves = [new("T001", "manual-00000001"), new("T002", "manual-00000002"), new("TM001", "manual-00000003")],
        };

        var got = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0)]);

        Assert.Equal([new TextSfxMove("T001", "manual-00000001"), new TextSfxMove("TM001", "manual-00000003")], got.SfxMoves);
    }

    [Fact]
    public void WithFound_ResetsAutoFlags()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with
        {
            Regions =
            [
                Region("T001", TextKind.Title, 0, auto: true) with { TitlePage = true, Hints = [new TextRegionHint(Box(0), "x")] },
                Region("T002", TextKind.Art, 400, auto: true),
            ],
        };

        // 이번에 안 고른 것은 꺼지고, 칸은 전부 이번에 찾은 값
        var off = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0), Found(TextKind.Art, 400)]);
        var on = TextSidecar.WithFound(old, src, [Found(TextKind.Title, 0, auto: true), Found(TextKind.Art, 400)]);

        Assert.Equal(["T001", "T002"], off.Regions.Select(g => g.Id));
        Assert.All(off.Regions, g => Assert.False(g.Auto));
        Assert.False(off.Regions[0].TitlePage);
        Assert.Null(off.Regions[0].Hints);
        Assert.Equal([true, false], on.Regions.Select(g => g.Auto));
    }

    [Fact]
    public void WithFound_SameFoundAgain_SameJson()
    {
        // 러너가 '옛 것과 다를 때만' 쓰려고 견줌 — 같은 것을 또 찾으면 같은 기록이어야 함
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var found = new[] { Found(TextKind.Title, 0, auto: true), Found(TextKind.Art, 400), Found(TextKind.Art, 400) };
        var first = TextSidecar.WithFound(null, src, found);

        var again = TextSidecar.WithFound(first, src, found);

        Assert.Equal(Json(first), Json(again));
    }

    [Fact]
    public void WithFound_RefreshesTheOwner()
    {
        using var dir = new TempDir();
        var (src, _) = Page(dir);
        var old = TextSidecar.For(src) with { Source = "D:\\moved\\p.png", SrcLen = 1, SrcHash = "stale" };

        var got = TextSidecar.WithFound(old, src, []);

        Assert.Equal(Json(TextSidecar.For(src)), Json(got));
    }

    // ───────── 파일 이름 ─────────

    [Fact]
    public void Files_TextKind_Names()
    {
        using var dir = new TempDir();
        var outPath = dir.At("out", "p.png");

        var files = SfxFiles.ForOut(outPath, "text");

        Assert.EndsWith(Path.Combine(".neko", "p.text-erase-e3.png"), files.Erase("e3"));
        Assert.EndsWith(Path.Combine(".neko", "p.text-layer-b3.png"), files.Layer("b3"));
        Assert.EndsWith(Path.Combine(".neko", "p.text.json"), files.Json);
        Assert.Equal(TextSidecar.JsonPathFor(outPath), files.Json);
        Assert.Equal(files, SfxFiles.Beside(LetterSidecar.BasePathFor(outPath), "text"));
        Assert.NotEqual(SfxFiles.ForOut(outPath), files);
        Assert.Null(SfxFiles.Beside(dir.At("x", "p.png"), "text"));
    }

    [Fact]
    public void SfxFiles_DefaultKind_SameNames()
    {
        // 효과음 쪽 이름은 하나도 안 바뀜
        using var dir = new TempDir();
        var outPath = dir.At("out", "p.png");

        var files = SfxFiles.ForOut(outPath);

        Assert.EndsWith(Path.Combine(".neko", "p.sfx-erase-e3.png"), files.Erase("e3"));
        Assert.EndsWith(Path.Combine(".neko", "p.sfx-layer-b3.png"), files.Layer("b3"));
        Assert.EndsWith(Path.Combine(".neko", "p.sfx.json"), files.Json);
        Assert.Equal(SfxSidecar.JsonPathFor(outPath), files.Json);
        Assert.Equal(files, SfxFiles.ForOut(outPath, "sfx"));
        Assert.Equal(files, new SfxFiles(Path.Combine(dir.At("out"), ".neko"), "p"));
        Assert.Equal(files, SfxFiles.Beside(LetterSidecar.BasePathFor(outPath)));
        Assert.Equal(files, SfxFiles.Beside(LetterSidecar.BasePathFor(outPath), "sfx"));
    }

    // ───────── 손으로 넣은 번역 ─────────

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" \t\n", null)]
    [InlineData("  유료 소녀 \n", "유료 소녀")]
    [InlineData("제목\n부제", "제목\n부제")]   // 가운데 줄바꿈은 그대로
    public void UserTranslation_Clean_TrimsAndDropsBlank(string? typed, string? want) => Assert.Equal(want, TextUserTranslation.Clean(typed));

    [Fact]
    public void UserTranslation_Clean_CutsAtTheLimit()
    {
        Assert.Equal(300, TextUserTranslation.MaxChars);
        Assert.Equal(new string('가', 300), TextUserTranslation.Clean(new string('가', 301)));
        Assert.Equal(new string('가', 300), TextUserTranslation.Clean(" " + new string('가', 300) + " "));   // 뗀 뒤의 길이로 봄
        // 한도에 걸친 짝 글자(서로게이트)는 반으로 안 자름
        string pair = char.ConvertFromUtf32(0x1F600);
        Assert.Equal(new string('가', 299), TextUserTranslation.Clean(new string('가', 299) + pair));
        // 자른 끝의 빈칸도 뗌
        Assert.Equal(new string('가', 299), TextUserTranslation.Clean(new string('가', 299) + " 나"));
    }
}
