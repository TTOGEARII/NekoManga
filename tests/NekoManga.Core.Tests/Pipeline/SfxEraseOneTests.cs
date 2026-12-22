using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>효과음 원문 지우기: 쪽 단위 함수(Codex 그림 도구·내장)가 내는 파일·기록·경고의 특성과, 상자 하나만 지우는 함수(EraseOneAsync·EraseOne)</summary>
public class SfxEraseOneTests
{
    private const int W = 200, H = 300;

    // ── 도우미 ──

    /// <summary>무늬 있는 바탕 — 색이 가로·세로로 변하고 자잘한 격자가 있어 톤 맞춤·차이 문턱이 평평한 그림처럼 퇴화하지 않음</summary>
    private static Mat Ground(int w = W, int h = H)
    {
        var m = new Mat(h, w, MatType.CV_8UC3);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                m.Set(y, x, new Vec3b((byte)(40 + x * 150 / w), (byte)(60 + y * 120 / h), (byte)(90 + ((x ^ y) & 31))));
        return m;
    }

    private static SfxBlock Block(string id, SfxBox box, SfxBox? source = null) => new(id, id[4..], box, "ドン", "쾅", SourceBox: source);

    /// <summary>쪽 하나를 지음: 원고 = 식자 전 원고 = 결과물, 식자 정보(대사 하나), 효과음 기록(블록·지운 조각)</summary>
    private static SfxPageRef Page(TempDir t, IReadOnlyList<SfxBlock> blocks, IReadOnlyList<SfxErasePatch>? patches = null, int w = W, int h = H)
    {
        var src = t.At("vol", "00.png");
        Directory.CreateDirectory(t.At("vol"));
        using (var m = Ground(w, h)) Assert.True(ImgIo.Write(src, m));
        var outPath = t.At("out", "00.png");
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, LetterSidecar.BasePathFor(outPath));
        File.Copy(src, outPath);
        new LetterSidecar(src, w, h, LetterSidecar.BasePathFor(outPath),
            [new TextBlockInfo(150, 250, 190, 290, "あ", "대사", 12, false, "#000000")], MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with { Blocks = blocks, ErasePatches = patches ?? [] });
        return new SfxPageRef(outPath, src, 0);
    }

    /// <summary>이 쪽의 검열 자리 (저장 마스크)</summary>
    private static void WriteCensor(SfxPageRef p, Rect at, int w = W, int h = H)
    {
        using var m = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        m.Rectangle(at, Scalar.All(255), -1);
        Assert.True(ImgIo.Write(MaskSidecar.MaskPathFor(p.OutPath), m));
    }

    private static SfxSidecar Saved(SfxPageRef p) => SfxSidecar.Load(p.OutPath, p.Source)!;

    /// <summary>그림의 모양과 픽셀 전부의 지문</summary>
    private static string Digest(Mat m)
    {
        using var flat = m.Clone();
        var raw = new byte[flat.Total() * flat.ElemSize()];
        Marshal.Copy(flat.Data, raw, 0, raw.Length);
        var head = Encoding.ASCII.GetBytes($"{m.Cols}x{m.Rows} type {m.Type().Value}:");
        return Convert.ToHexString(SHA256.HashData(head.Concat(raw).ToArray()))[..20];
    }

    private static string TextDigest(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..20];

    private static Mat Decode(byte[] png) => Cv2.ImDecode(png, ImreadModes.Unchanged);

    /// <summary>폴더 아래 파일마다의 내용 지문 (상대 경로 → 지문)</summary>
    private static Dictionary<string, string> Snapshot(string root) =>
        FilesUnder(root).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, f))))[..20]);

    /// <summary>그림 도구 대역 — 받은 것을 적고, 지우기 청에는 허용한 자리를 한 가지 색으로 칠한 조각을 돌려줌</summary>
    private sealed class FakeClient : ISfxImageClient
    {
        public readonly List<(string Prompt, byte[] Crop, byte[] Mask)> Calls = [];
        /// <summary>돌려줄 그림 (조각, 마스크, 몇 번째 청인지 1부터) — 기본은 허용한 자리를 평평하게 칠함</summary>
        public Func<byte[], byte[], int, byte[]>? Reply;
        /// <summary>몇 번째 청(1부터)에 던질 것</summary>
        public Func<int, Exception?>? Fail;

        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
        {
            Calls.Add((prompt, pngs[0], pngs[1]));
            if (Fail?.Invoke(Calls.Count) is { } ex) return Task.FromException<byte[]>(ex);
            return Task.FromResult((Reply ?? Flat)(pngs[0], pngs[1], Calls.Count));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>허용한 자리를 한 색으로 칠함</summary>
        public static byte[] Flat(byte[] crop, byte[] mask, int _) => Paint(crop, mask, new Scalar(235, 235, 235));

        /// <summary>마스크가 흰 자리를 그 색으로 칠함</summary>
        public static byte[] Paint(byte[] crop, byte[] mask, Scalar color)
        {
            using var c = Cv2.ImDecode(crop, ImreadModes.Color);
            using var m = Cv2.ImDecode(mask, ImreadModes.Grayscale);
            c.SetTo(color, m);
            Cv2.ImEncode(".png", c, out var png);
            return png;
        }
    }

    /// <summary>내장 지우기 대역 — 글자 마스크는 정해 둔 자리, 메우기는 초록으로 칠하고 받은 마스크를 적음</summary>
    private sealed class FakeEraser(params Rect[] text) : ISfxEraser
    {
        public int Finds, Fills;
        public readonly List<Mat> Masks = [];
        public Action? OnFind;
        public Exception? FillThrows;
        /// <summary>글자 마스크를 이 크기로 돌려줌 (쪽과 다르게 — 틀린 꼴 흉내)</summary>
        public Size? MaskSize;

        public Mat FindText(Mat page)
        {
            Finds++;
            OnFind?.Invoke();
            var mask = new Mat(MaskSize ?? page.Size(), MatType.CV_8UC1, Scalar.All(0));
            foreach (var r in text) mask.Rectangle(r, Scalar.All(255), -1);
            return mask;
        }

        public void Fill(Mat page, Mat mask)
        {
            Fills++;
            Masks.Add(mask.Clone());
            if (FillThrows != null) throw FillThrows;
            page.SetTo(new Scalar(0, 255, 0), mask);
        }

        public void Dispose() { foreach (var m in Masks) m.Dispose(); }
    }

    private static string PieceFile(SfxPageRef p, string id) => SfxFiles.ForOut(p.OutPath).Erase(id);

    /// <summary>쪽 폴더에 있어야 할 파일들 (전 + 지운 조각)</summary>
    private static string[] PlusPieces(Dictionary<string, string> before, params string[] ids) =>
        [.. before.Keys.Concat(ids.Select(id => Path.Combine("out", ".neko", $"00.sfx-erase-{id}.png"))).Order(StringComparer.Ordinal)];

    // ── 특성: Codex 쪽 단위 (고치기 전 코드에서 통과해야 함) ──

    /// <summary>조각·마스크·지시문의 지문, 지운 조각 파일, 기록의 지운 조각</summary>
    private static string[] CodexFingerprint(FakeClient client, SfxPageRef p, params string[] ids)
    {
        var lines = new List<string>();
        for (int i = 0; i < client.Calls.Count; i++)
        {
            var c = client.Calls[i];
            using var crop = Decode(c.Crop);
            using var mask = Decode(c.Mask);
            lines.Add($"call{i} prompt={TextDigest(c.Prompt)} crop={crop.Width}x{crop.Height}:{Digest(crop)} mask={Digest(mask)}");
        }
        foreach (var id in ids)
        {
            using var piece = ImgIo.Read(PieceFile(p, id), ImreadModes.Unchanged);
            lines.Add($"piece {id} {piece.Width}x{piece.Height}x{piece.Channels()}:{Digest(piece)}");
        }
        lines.AddRange(Saved(p).ErasePatches.Select(x => $"patch {x.Id} {x.X},{x.Y},{x.W},{x.H} base {x.BaseW}x{x.BaseH}"));
        return [.. lines];
    }

    /// <summary>고치기 전 코드가 낸 값 — 지시문·조각·마스크는 보낸 그림의 픽셀 지문, 조각은 파일의 픽셀 지문</summary>
    private static readonly string[] CodexGolden =
    [
        "call0 prompt=64BDD306405E564B9524 crop=106x127:F35577A533FB0D5E5DB0 mask=02C1C9F19A0DD38C9796",
        "call1 prompt=F854AE9A4A89EE4DC44D crop=102x127:21784BE9E7A5E1A44A2C mask=6A38B955B08C56C2A140",
        "piece sfx-FX001 106x127x4:569A6F3AF16BBD42DC40",
        "piece sfx-FX002 102x127x4:30722ECAB737B2A1D1B6",
        "patch other 3,3,2,2 base 200x300",
        "patch sfx-FX001 0,4,106,127 base 200x300",
        "patch sfx-FX002 50,19,102,127 base 200x300",
    ];

    [Fact]
    public async Task ErasePage_Codex_SameFilesAndRecord()
    {
        using var t = new TempDir();
        // 둘째 블록은 그릴 상자를 넓힌 것 — 지울 자리·다른 블록 빼기는 원문 상자(SourceBox)로 정함
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 250)), Block("sfx-FX002", new SfxBox(340, 150, 330, 250), new SfxBox(380, 150, 250, 250))],
            [new SfxErasePatch("sfx-FX001", 1, 1, 2, 2, W, H), new SfxErasePatch("other", 3, 3, 2, 2, W, H)]);
        WriteCensor(a, new Rect(30, 40, 20, 15));
        var before = Snapshot(t.Root);
        var record = Saved(a);
        var client = new FakeClient();
        var warnings = new List<string>();

        var done = await SfxCodexEraseStage.ErasePageAsync(client, a.OutPath, a.Source, record.Blocks, warnings, default);

        Assert.Equal((true, false), done);
        Assert.Empty(warnings);
        Assert.Equal(CodexGolden, CodexFingerprint(client, a, "sfx-FX001", "sfx-FX002"));
        // 파일: 지운 조각 둘만 늘고, 효과음 기록 말고는 바이트 그대로 (결과물·식자 전 원고·식자 정보·검열 마스크)
        var after = Snapshot(t.Root);
        Assert.Equal(PlusPieces(before, "sfx-FX001", "sfx-FX002"), after.Keys.Order(StringComparer.Ordinal));
        foreach (var (file, digest) in before.Where(f => !f.Key.EndsWith(".sfx.json"))) Assert.Equal(digest, after[file]);
        // 기록: 지운 조각 말고는 그대로, 옛 조각은 같은 id만 갈아 끼움
        Assert.Equal(["other", "sfx-FX001", "sfx-FX002"], Saved(a).ErasePatches.Select(p => p.Id));
        Assert.Equal(JsonSerializer.Serialize(record with { ErasePatches = Saved(a).ErasePatches }), JsonSerializer.Serialize(Saved(a)));
        Assert.Equal(record.Blocks, Saved(a).Blocks);
    }

    // 블록 넷을 서로 닿지 않게 놓은 쪽 — 60×90px 상자가 (10,15)(110,15)(10,165)(110,165)에 (둘레 조각이 다른 블록 상자에 안 닿음)
    private static readonly SfxBox[] Spots = [new(50, 50, 300, 300), new(550, 50, 300, 300), new(50, 550, 300, 300), new(550, 550, 300, 300)];

    private static readonly SfxBox One = new(100, 100, 300, 250);   // 쪽 (20,30,60,75) — 지울 네모 (18,28,64,79), 보낼 조각 (0,4,106,127)

    private static readonly Rect BigCover = new(0, 108, 106, 22);   // One의 보낼 조각 아래쪽, 지울 네모 밖 둘레(8,406px)의 약 28%

    private static readonly Rect ThirtyPercent = new(0, 107, 106, 24);   // 같은 자리, 지울 네모 밖 둘레(8,406px)의 30%

    private static SfxBlock[] Spotted(int count) => [.. Spots.Take(count).Select((box, i) => Block($"sfx-FX{i + 1:000}", box))];

    private static async Task<((bool Any, bool Stop) Done, List<string> Warnings)> CodexPage(SfxPageRef a, FakeClient client, CancellationToken ct = default)
    {
        var warnings = new List<string>();
        var done = await SfxCodexEraseStage.ErasePageAsync(client, a.OutPath, a.Source, Saved(a).Blocks, warnings, ct);
        return (done, warnings);
    }

    /// <summary>받은 조각의 폭을 두 배로 늘린 그림 (꼴이 다름)</summary>
    private static byte[] Widened(byte[] png)
    {
        using var c = Cv2.ImDecode(png, ImreadModes.Color);
        using var wide = new Mat();
        Cv2.Resize(c, wide, new Size(c.Width * 2, c.Height));
        Cv2.ImEncode(".png", wide, out var bytes);
        return bytes;
    }

    [Fact]
    public async Task ErasePage_Codex_TooLong_WarnsAndSendsNothing()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(0, 100, 1000, 700))], w: 50, h: 400);   // 폭 50px 쪽을 가로지르는 긴 상자 — 2:1~3:1 조각을 못 맞춤
        var before = Snapshot(t.Root);
        var client = new FakeClient();

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((false, false), done);
        Assert.Equal(["00.png: 효과음 sfx-FX001은 너무 길쭉해 Codex로 못 지웠다냥 — 원문은 그대로다냥."], warnings);
        Assert.Empty(client.Calls);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task ErasePage_Codex_TallBox_KeepsTheDefaultShape()
    {
        // 효과음 쪽 지우기는 기본 규칙(2:1 안) 그대로 — 세로 상자 (쪽 픽셀 (80,30,20,180))의 조각은 2:3으로 넓히지 않음
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(400, 100, 100, 600))]);
        var client = new FakeClient();

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((true, false), done);
        Assert.Empty(warnings);
        using (var sent = Decode(Assert.Single(client.Calls).Crop)) Assert.Equal((116, 232), (sent.Width, sent.Height));
        var patch = Saved(a).ErasePatches.Single();
        Assert.Equal((32, 4, 116, 232), (patch.X, patch.Y, patch.W, patch.H));
    }

    [Fact]
    public async Task ErasePage_Codex_NoRoomLeft_WarnsAndSendsNothing()
    {
        using var t = new TempDir();
        var box = new SfxBox(100, 100, 300, 250);   // 같은 자리의 두 블록은 서로의 상자(+2px)가 지울 네모를 다 덮음
        var a = Page(t, [Block("sfx-FX001", box), Block("sfx-FX002", box)]);
        var before = Snapshot(t.Root);
        var client = new FakeClient();

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((false, false), done);
        Assert.Equal(
        [
            "00.png: 효과음 sfx-FX001은 지울 수 있는 자리가 없어 그대로 뒀다냥.",
            "00.png: 효과음 sfx-FX002은 지울 수 있는 자리가 없어 그대로 뒀다냥.",
        ], warnings);
        Assert.Empty(client.Calls);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task ErasePage_Codex_WrongShapeBack_Warns()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(2));
        var before = Snapshot(t.Root);
        // 첫 청에는 그림이 아닌 바이트, 둘째에는 폭을 두 배로 늘린 그림 (어느 틀로도 둘레가 안 맞음)
        var client = new FakeClient { Reply = (crop, _, n) => n == 1 ? [1, 2, 3] : Widened(crop) };

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((false, false), done);
        Assert.Equal(
        [
            "00.png: 효과음 sfx-FX001은 받은 그림을 못 읽어 못 지웠다냥 — 원문은 그대로다냥.",
            "00.png: 효과음 sfx-FX002은 생성된 배경을 작업 영역에 맞춰도 원본 경계가 맞지 않아 보류했다냥 — 원문은 그대로다냥.",
        ], warnings);
        Assert.Equal(2, client.Calls.Count);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task ErasePage_Codex_NothingChanged_WarnsAndWritesNothing()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(1));
        var before = Snapshot(t.Root);
        var client = new FakeClient { Reply = (crop, _, _) => crop };

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((false, false), done);
        Assert.Equal(["00.png: 효과음 sfx-FX001의 원문이 지워지지 않았다냥 — 결과를 확인해 줘냥."], warnings);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task ErasePage_Codex_BigCensorBesideTheBox_ReadsAsNotErased()
    {
        // 알려진 한계(고치기 전 동작을 붙듦): 검열 자리가 허용 밖 둘레의 4분의 1쯤을 넘으면, 거기서 원본과 받은 그림(보낼 때 흰색)의 차이가
        // 바뀐 자리를 가르는 기준 소음으로 잡혀 바뀐 자리가 하나도 안 남는다 — 비교 바탕은 가리기 전 원본이다
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", One)]);
        WriteCensor(a, BigCover);
        var before = Snapshot(t.Root);
        var client = new FakeClient();

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((false, false), done);
        Assert.Equal(["00.png: 효과음 sfx-FX001의 원문이 지워지지 않았다냥 — 결과를 확인해 줘냥."], warnings);
        Assert.Single(client.Calls);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task ErasePage_Codex_ClientFailures_WarnPerBlockAndGoOn()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(4));
        var client = new FakeClient
        {
            Fail = n => n switch
            {
                1 => new CodexException("boom"),
                2 => new SfxImageRefusedException("거절", sexual: false),
                3 => new SfxDrawException("그림 실패"),
                _ => null,
            },
        };

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((true, false), done);
        Assert.Equal(
        [
            "00.png: 효과음 sfx-FX001의 원문을 Codex로 못 지웠다냥 — 원문은 그대로다냥: boom",
            "00.png: 효과음 sfx-FX002의 원문을 Codex로 못 지웠다냥 — 원문은 그대로다냥: 거절",
            "00.png: 효과음 sfx-FX003의 원문을 Codex로 못 지웠다냥 — 원문은 그대로다냥: 그림 실패",
        ], warnings);
        Assert.Equal(["sfx-FX004"], Saved(a).ErasePatches.Select(p => p.Id));
        Assert.True(File.Exists(PieceFile(a, "sfx-FX004")));
        Assert.False(File.Exists(PieceFile(a, "sfx-FX001")));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task ErasePage_Codex_LimitOrExpiry_StopsAndKeepsTheEarlierPieces(int failAt, bool authExpired)
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(3));
        var client = new FakeClient { Fail = n => n == failAt ? new CodexException("한도", authExpired: authExpired, usageLimit: !authExpired) : null };

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((failAt > 1, true), done);
        Assert.Equal(["효과음 원문 지우기를 멈췄다냥 — 한도"], warnings);
        Assert.Equal(failAt, client.Calls.Count);   // 그 뒤 블록은 안 보냄
        Assert.Equal(Enumerable.Range(1, failAt - 1).Select(i => $"sfx-FX{i:000}"), Saved(a).ErasePatches.Select(p => p.Id));
    }

    [Fact]
    public async Task ErasePage_Codex_OtherFailure_EndsThePageKeepingTheEarlierPiece()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(3));
        var client = new FakeClient { Fail = n => n == 2 ? new InvalidOperationException("boom") : null };

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((true, false), done);
        Assert.Equal(["00.png: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: boom"], warnings);
        Assert.Equal(2, client.Calls.Count);   // 셋째는 안 보냄
        Assert.Equal(["sfx-FX001"], Saved(a).ErasePatches.Select(p => p.Id));
        Assert.True(File.Exists(PieceFile(a, "sfx-FX001")));
    }

    [Fact]
    public async Task ErasePage_Codex_NoLetterRecord_WarnsOnce()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(2));
        File.Delete(LetterSidecar.JsonPathFor(a.OutPath));
        var client = new FakeClient();

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((false, false), done);
        Assert.Equal(["00.png: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: 식자 정보나 식자 전 원고가 없다냥."], warnings);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task ErasePage_Codex_PieceWriteFails_KeepsTheEarlierPieceAndRecord()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(2));
        Directory.CreateDirectory(PieceFile(a, "sfx-FX002"));   // 둘째 조각 자리를 폴더가 막음
        var client = new FakeClient();

        var (done, warnings) = await CodexPage(a, client);

        Assert.Equal((true, false), done);
        Assert.StartsWith("00.png: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: ", Assert.Single(warnings));
        Assert.Equal(["sfx-FX001"], Saved(a).ErasePatches.Select(p => p.Id));
        Assert.True(File.Exists(PieceFile(a, "sfx-FX001")));
        AssertNoTempFiles(t.Root);
    }

    [Fact]
    public async Task ErasePage_Codex_Cancel_RethrowsKeepingTheEarlierPiece()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(3));
        using var cts = new CancellationTokenSource();
        var client = new FakeClient { Fail = n => { if (n != 2) return null; cts.Cancel(); return new OperationCanceledException(cts.Token); } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CodexPage(a, client, cts.Token));

        Assert.Equal(2, client.Calls.Count);
        Assert.Equal(["sfx-FX001"], Saved(a).ErasePatches.Select(p => p.Id));
    }

    // ── 특성: 내장 지우기 쪽 단위 ──

    /// <summary>메우기에 넘긴 마스크, 지운 조각 파일, 기록의 지운 조각</summary>
    private static string[] LocalFingerprint(FakeEraser eraser, SfxPageRef p, params string[] ids)
    {
        var lines = new List<string> { $"finds={eraser.Finds} fills={eraser.Fills}" };
        lines.AddRange(eraser.Masks.Select((m, i) => $"fill{i} mask={m.Width}x{m.Height}:{Digest(m)} on={Cv2.CountNonZero(m)}"));
        foreach (var id in ids)
        {
            using var piece = ImgIo.Read(PieceFile(p, id), ImreadModes.Unchanged);
            lines.Add($"piece {id} {piece.Width}x{piece.Height}x{piece.Channels()}:{Digest(piece)}");
        }
        lines.AddRange(Saved(p).ErasePatches.Select(x => $"patch {x.Id} {x.X},{x.Y},{x.W},{x.H} base {x.BaseW}x{x.BaseH}"));
        return [.. lines];
    }

    /// <summary>고치기 전 코드가 낸 값 — 메우기에 넘긴 마스크(쪽 전체 한 장)·조각은 픽셀 지문. 둘째 글자가 낸 불린 자리가 첫 조각의 불투명한 자리에도 들어 있음</summary>
    private static readonly string[] LocalGolden =
    [
        "finds=1 fills=1",
        "fill0 mask=200x300:A55BBEFF87CB4AD75894 on=508",
        "piece sfx-FX001 72x102x4:4DB3CAB14C3A2317BAB9",
        "piece sfx-FX002 72x102x4:769F5696C0EE342E2C25",
        "patch other 3,3,2,2 base 200x300",
        "patch sfx-FX001 14,24,72,102 base 200x300",
        "patch sfx-FX002 70,39,72,102 base 200x300",
    ];

    [Fact]
    public void ErasePage_Local_SameFilesAndRecord()
    {
        using var t = new TempDir();
        // 상자 (20,30,60,90)·(76,45,60,90)의 둘레(상자 + 여백 6px)가 가로로 겹침 — 둘째 글자는 첫째 둘레 바로 밖이라 불린 자리만 첫째 둘레로 들어옴
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300)), Block("sfx-FX002", new SfxBox(380, 150, 300, 300))],
            [new SfxErasePatch("sfx-FX001", 1, 1, 2, 2, W, H), new SfxErasePatch("other", 3, 3, 2, 2, W, H)]);
        var before = Snapshot(t.Root);
        var record = Saved(a);
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10), new Rect(86, 60, 10, 10));
        var warnings = new List<string>();

        var written = SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, record.Blocks, warnings, default);

        Assert.True(written);
        Assert.Empty(warnings);
        Assert.Equal(LocalGolden, LocalFingerprint(eraser, a, "sfx-FX001", "sfx-FX002"));
        // 메우기는 쪽 전체를 한 번에 하고 조각은 그 마스크를 잘라 씀 — 첫 조각에도 둘째 글자를 왼쪽으로 불린 자리(x 84)가 불투명하게 든다
        using (var first = ImgIo.Read(PieceFile(a, "sfx-FX001"), ImreadModes.Unchanged))
            Assert.Equal(new Vec4b(0, 255, 0, 255), first.At<Vec4b>(65 - 24, 84 - 14));
        var after = Snapshot(t.Root);
        Assert.Equal(PlusPieces(before, "sfx-FX001", "sfx-FX002"), after.Keys.Order(StringComparer.Ordinal));
        foreach (var (file, digest) in before.Where(f => !f.Key.EndsWith(".sfx.json"))) Assert.Equal(digest, after[file]);
        Assert.Equal(["other", "sfx-FX001", "sfx-FX002"], Saved(a).ErasePatches.Select(p => p.Id));
        Assert.Equal(JsonSerializer.Serialize(record with { ErasePatches = Saved(a).ErasePatches }), JsonSerializer.Serialize(Saved(a)));
    }

    [Fact]
    public void ErasePage_Local_WarnsOnlyWhereTextWasNotFound_AndSkipsAnOffPageBox()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300)), Block("sfx-FX002", new SfxBox(550, 550, 300, 300)), Block("sfx-FX003", new SfxBox(999, 999, 1, 1))]);
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10));   // 글자는 첫째 상자에만
        var warnings = new List<string>();

        var written = SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, Saved(a).Blocks, warnings, default);

        Assert.True(written);
        Assert.Equal(["00.png: 효과음 sfx-FX002의 원문 글자를 못 찾아 그대로 뒀다냥 — 번역 블록은 그대로다냥."], warnings);   // 쪽 밖 상자는 알림 없이 건너뜀
        Assert.Equal(["sfx-FX001"], Saved(a).ErasePatches.Select(p => p.Id));
        Assert.True(File.Exists(PieceFile(a, "sfx-FX001")));
        Assert.False(File.Exists(PieceFile(a, "sfx-FX002")));
        Assert.False(File.Exists(PieceFile(a, "sfx-FX003")));
    }

    [Fact]
    public void ErasePage_Local_NoTextAnywhere_WritesNothing()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300)), Block("sfx-FX002", new SfxBox(550, 550, 300, 300))]);
        var before = Snapshot(t.Root);
        using var eraser = new FakeEraser(new Rect(170, 5, 20, 10));   // 어느 상자 둘레에도 안 듦
        var warnings = new List<string>();

        var written = SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, Saved(a).Blocks, warnings, default);

        Assert.False(written);
        Assert.Equal(
        [
            "00.png: 효과음 sfx-FX001의 원문 글자를 못 찾아 그대로 뒀다냥 — 번역 블록은 그대로다냥.",
            "00.png: 효과음 sfx-FX002의 원문 글자를 못 찾아 그대로 뒀다냥 — 번역 블록은 그대로다냥.",
        ], warnings);
        Assert.Equal(0, eraser.Fills);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public void ErasePage_Local_FillFails_WarnsOnce_WritesNothing()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300))]);
        var before = Snapshot(t.Root);
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10)) { FillThrows = new InvalidOperationException("메우기 실패") };
        var warnings = new List<string>();

        var written = SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, Saved(a).Blocks, warnings, default);

        Assert.False(written);
        Assert.Equal(["00.png: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: 메우기 실패"], warnings);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public void ErasePage_Local_WrongTextMaskShape_WarnsOnce_WritesNothing()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300))]);
        var before = Snapshot(t.Root);
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10)) { MaskSize = new Size(W - 1, H) };
        var warnings = new List<string>();

        var written = SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, Saved(a).Blocks, warnings, default);

        Assert.False(written);
        Assert.Equal(["00.png: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: 글자 마스크의 꼴이 쪽과 다르다냥."], warnings);
        Assert.Equal(0, eraser.Fills);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public void ErasePage_Local_PieceWriteFails_LeavesTheEarlierPieceFileButNoRecord()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300)), Block("sfx-FX002", new SfxBox(550, 550, 300, 300))],
            [new SfxErasePatch("other", 3, 3, 2, 2, W, H)]);
        Directory.CreateDirectory(PieceFile(a, "sfx-FX002"));   // 둘째 조각 자리를 폴더가 막음
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10), new Rect(120, 180, 20, 10));
        var warnings = new List<string>();

        var written = SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, Saved(a).Blocks, warnings, default);

        Assert.False(written);
        Assert.StartsWith("00.png: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: ", Assert.Single(warnings));
        Assert.True(File.Exists(PieceFile(a, "sfx-FX001")));   // 조각은 차례로 쓰고 기록은 마지막에 한 번 — 둘째가 못 써지면 기록은 그대로
        Assert.Equal(["other"], Saved(a).ErasePatches.Select(p => p.Id));
        AssertNoTempFiles(t.Root);
    }

    [Fact]
    public void ErasePage_Local_Cancel_RethrowsAndWritesNothing()
    {
        using var t = new TempDir();
        var a = Page(t, [Block("sfx-FX001", new SfxBox(100, 100, 300, 300))]);
        var before = Snapshot(t.Root);
        using var cts = new CancellationTokenSource();
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10)) { OnFind = cts.Cancel };

        Assert.ThrowsAny<OperationCanceledException>(() => SfxEraseStage.ErasePage(eraser, a.OutPath, a.Source, Saved(a).Blocks, [], cts.Token));

        Assert.Equal(0, eraser.Fills);
        Assert.Equal(before, Snapshot(t.Root));
    }

    // ── 상자 하나 지우기: Codex 그림 도구 ──

    private static async Task<ErasedPiece> EraseOne(FakeClient client, Mat page, SfxBox? box = null, Mat? censor = null, Mat? sendMask = null,
        IReadOnlyList<SfxBox>? keep = null, CancellationToken ct = default) =>
        await SfxCodexEraseStage.EraseOneAsync(client, page, censor, sendMask, box ?? One, "ドン", keep ?? [], ct);

    /// <summary>쪽 크기의 마스크 — 주어진 자리만 255</summary>
    private static Mat MaskOf(params Rect[] at)
    {
        var m = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        foreach (var r in at) m.Rectangle(r, Scalar.All(255), -1);
        return m;
    }

    /// <summary>조각의 알파 채널 (8UC1)</summary>
    private static Mat AlphaOf(ErasedPiece piece)
    {
        var alpha = new Mat();
        Cv2.ExtractChannel(piece.Bgra, alpha, 3);
        return alpha;
    }

    [Fact]
    public async Task EraseOne_ReturnsPieceAtPlanCrop()
    {
        using var page = Ground();
        var before = Digest(page);
        var client = new FakeClient();
        var plan = SfxCodexEraseStage.PlanFor(One, W, H)!;

        using var piece = await EraseOne(client, page);

        Assert.Equal(plan.Crop, piece.At);
        Assert.Equal((plan.Crop.Width, plan.Crop.Height, MatType.CV_8UC4), (piece.Bgra.Width, piece.Bgra.Height, piece.Bgra.Type()));
        // 지울 네모 한가운데는 받은 색이 불투명, 보낸 조각의 모서리(지울 네모 밖)는 투명
        var mid = piece.Bgra.At<Vec4b>(plan.Window.Y + plan.Window.Height / 2 - plan.Crop.Y, plan.Window.X + plan.Window.Width / 2 - plan.Crop.X);
        Assert.True(mid.Item3 == 255 && Math.Abs(mid.Item0 - 235) <= 3 && Math.Abs(mid.Item1 - 235) <= 3 && Math.Abs(mid.Item2 - 235) <= 3, mid.ToString());
        Assert.Equal(0, piece.Bgra.At<Vec4b>(0, 0).Item3);
        // 보낸 것: 지시문 · 쪽 그림 조각 · 허용 마스크 (2장)
        var call = Assert.Single(client.Calls);
        Assert.Equal(SfxCodexEraseStage.Prompt("ドン", plan), call.Prompt);
        using (var sent = Decode(call.Crop)) Assert.Equal((plan.Crop.Width, plan.Crop.Height), (sent.Width, sent.Height));
        using (var allowed = Decode(call.Mask)) Assert.Equal((plan.Crop.Width, plan.Crop.Height), (allowed.Width, allowed.Height));
        Assert.Equal(before, Digest(page));   // 쪽 그림은 안 고침
    }

    /// <summary>가린 자리는 보내는 조각에서 흰색이 되고 허용 마스크·받은 조각에서 빠짐 (검열 자리와 가림 둘 다 — 다른 것은 비교 바탕뿐)</summary>
    private static async Task AssertMaskedAreaIsWhiteAndNotAllowed(bool viaCensor)
    {
        using var page = Ground();
        var before = Digest(page);
        var covered = new Rect(30, 45, 16, 12);   // 지울 네모 (18,28,64,79) 안
        using var mask = MaskOf(covered);
        var plan = SfxCodexEraseStage.PlanFor(One, W, H)!;
        var coveredInCrop = new Rect(covered.X - plan.Crop.X, covered.Y - plan.Crop.Y, covered.Width, covered.Height);
        // 그림 도구가 가린 자리까지 칠해 돌려줘도 가린 자리는 조각에 안 남아야 함
        var client = new FakeClient
        {
            Reply = (crop, allowedPng, _) =>
            {
                using var c = Cv2.ImDecode(crop, ImreadModes.Color);
                using var m = Cv2.ImDecode(allowedPng, ImreadModes.Grayscale);
                c.SetTo(new Scalar(235, 235, 235), m);
                c.Rectangle(coveredInCrop, new Scalar(235, 235, 235), -1);
                Cv2.ImEncode(".png", c, out var png);
                return png;
            },
        };

        using var piece = await EraseOne(client, page, censor: viaCensor ? mask : null, sendMask: viaCensor ? null : mask);

        var call = Assert.Single(client.Calls);
        using var sent = Decode(call.Crop);
        using var allowed = Decode(call.Mask);
        int dx = plan.Crop.X, dy = plan.Crop.Y;
        foreach (var (x, y) in new[] { (covered.X, covered.Y), (covered.Right - 1, covered.Bottom - 1), (covered.X + 8, covered.Y + 6) })
        {
            Assert.Equal(new Vec3b(255, 255, 255), sent.At<Vec3b>(y - dy, x - dx));
            Assert.Equal(0, allowed.At<Vec3b>(y - dy, x - dx).Item0);
            Assert.Equal(0, piece.Bgra.At<Vec4b>(y - dy, x - dx).Item3);
        }
        // 가린 자리 밖은 쪽 그림 그대로, 지울 네모 안은 허용·불투명
        Assert.Equal(page.At<Vec3b>(60, 70), sent.At<Vec3b>(60 - dy, 70 - dx));
        Assert.Equal(new Vec3b(255, 255, 255), allowed.At<Vec3b>(60 - dy, 70 - dx));
        Assert.Equal(255, piece.Bgra.At<Vec4b>(60 - dy, 70 - dx).Item3);
        Assert.Equal(before, Digest(page));   // 쪽 그림도 가림도 안 고침
        Assert.Equal(covered.Width * covered.Height * 255, (int)Cv2.Sum(mask).Val0);
    }

    [Fact]
    public Task EraseOne_SendMask_WhitensSentAndBlocksAllowed() => AssertMaskedAreaIsWhiteAndNotAllowed(viaCensor: false);

    [Fact]
    public Task EraseOne_Censor_WhitensSentAndBlocksAllowed() => AssertMaskedAreaIsWhiteAndNotAllowed(viaCensor: true);

    [Fact]
    public async Task EraseOne_CensorAndSendMaskTogether_BothWhiteAndBothBlocked()
    {
        using var page = Ground();
        var (a, b) = (new Rect(26, 40, 10, 10), new Rect(50, 70, 10, 10));
        using var censor = MaskOf(a);
        using var send = MaskOf(b);
        var client = new FakeClient();
        var plan = SfxCodexEraseStage.PlanFor(One, W, H)!;

        using var piece = await EraseOne(client, page, censor: censor, sendMask: send);

        using var sent = Decode(Assert.Single(client.Calls).Crop);
        foreach (var r in new[] { a, b })
        {
            Assert.Equal(new Vec3b(255, 255, 255), sent.At<Vec3b>(r.Y + 5 - plan.Crop.Y, r.X + 5 - plan.Crop.X));
            Assert.Equal(0, piece.Bgra.At<Vec4b>(r.Y + 5 - plan.Crop.Y, r.X + 5 - plan.Crop.X).Item3);
        }
    }

    [Fact]
    public async Task EraseOne_BigSendMask_StillErases()
    {
        // 가림이 허용 밖 둘레의 3할이어도 지워짐 — 보낸 조각(가린 사본)이 비교 바탕이라 가린 자리의 흰색이 바뀐 자리의 문턱을 올리지 않음
        using var page = Ground();
        using var big = MaskOf(ThirtyPercent);
        var client = new FakeClient();
        var plan = SfxCodexEraseStage.PlanFor(One, W, H)!;

        using var piece = await EraseOne(client, page, sendMask: big);

        using var alpha = AlphaOf(piece);
        Assert.True(Cv2.CountNonZero(alpha) > 0);
        var mid = piece.Bgra.At<Vec4b>(plan.Window.Y + plan.Window.Height / 2 - plan.Crop.Y, plan.Window.X + plan.Window.Width / 2 - plan.Crop.X);
        Assert.True(mid.Item3 == 255 && Math.Abs(mid.Item0 - 235) <= 3 && Math.Abs(mid.Item1 - 235) <= 3 && Math.Abs(mid.Item2 - 235) <= 3, mid.ToString());
        using var sent = Decode(Assert.Single(client.Calls).Crop);
        Assert.Equal(new Vec3b(255, 255, 255), sent.At<Vec3b>(ThirtyPercent.Y + 5 - plan.Crop.Y, ThirtyPercent.X + 5 - plan.Crop.X));   // 가림은 보낸 조각에서 흰색
    }

    [Fact]
    public async Task EraseOne_BigSendMask_NoPatchPixelInsideTheMask()
    {
        using var page = Ground();
        var cover = new Rect(0, 95, 106, 36);   // 지울 네모 아래쪽 12줄 + 그 밖 24줄 (허용 밖 둘레의 3할 넘게)
        using var big = MaskOf(cover);
        var plan = SfxCodexEraseStage.PlanFor(One, W, H)!;
        var inCrop = new Rect(cover.X - plan.Crop.X, cover.Y - plan.Crop.Y, cover.Width, cover.Height);
        // 그림 도구가 가린 자리 안(지울 네모 안쪽 · 밖)에 어두운 점을 찍어 돌려줘도 조각에는 안 남아야 함
        var client = new FakeClient
        {
            Reply = (crop, allowedPng, _) =>
            {
                using var c = Cv2.ImDecode(crop, ImreadModes.Color);
                using var m = Cv2.ImDecode(allowedPng, ImreadModes.Grayscale);
                c.SetTo(new Scalar(235, 235, 235), m);
                c.Rectangle(new Rect(30 - plan.Crop.X, 98 - plan.Crop.Y, 10, 6), new Scalar(40, 40, 40), -1);
                c.Rectangle(new Rect(60 - plan.Crop.X, 115 - plan.Crop.Y, 10, 6), new Scalar(40, 40, 40), -1);
                Cv2.ImEncode(".png", c, out var png);
                return png;
            },
        };

        using var piece = await EraseOne(client, page, sendMask: big);

        using var alpha = AlphaOf(piece);
        using (var inside = new Mat(alpha, inCrop)) Assert.Equal(0, Cv2.CountNonZero(inside));
        Assert.True(Cv2.CountNonZero(alpha) > 0);   // 가림 위쪽의 지울 자리는 그대로 남음
        Assert.Equal(255, alpha.At<byte>(60 - plan.Crop.Y, 40 - plan.Crop.X));
    }

    [Fact]
    public async Task EraseOne_BigCensorWithoutSendMask_KeepsTheOldBaseline()
    {
        // sendMask가 없으면(효과음이 그렇다) 비교 바탕은 가리기 전 원본 그대로 — 큰 검열 자리 곁은 '안 지워짐'으로 읽힘
        using var page = Ground();
        using var big = MaskOf(ThirtyPercent);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => EraseOne(new FakeClient(), page, censor: big));

        Assert.Equal(SfxEraseSkip.Unchanged, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_BigCensorWithASendMask_BaselineIsTheWholeSentCrop()
    {
        // sendMask가 있으면 보낸 조각(검열 자리도 가림도 흰색)이 비교 바탕 — 큰 검열 자리도 문턱을 안 올림
        using var page = Ground();
        using var big = MaskOf(ThirtyPercent);
        using var tiny = MaskOf(new Rect(100, 120, 4, 4));

        using var piece = await EraseOne(new FakeClient(), page, censor: big, sendMask: tiny);

        using var alpha = AlphaOf(piece);
        Assert.True(Cv2.CountNonZero(alpha) > 0);
    }

    [Fact]
    public async Task EraseOne_Keep_ExcludesTheOtherBoxGrownByTwoPixels()
    {
        using var page = Ground();
        var other = new SfxBox(380, 150, 250, 250);   // 쪽 (76,45,50,75) — +2px 넓히면 x 74부터, 지울 네모(x 18..82)와 8px 겹침
        var client = new FakeClient();
        var plan = SfxCodexEraseStage.PlanFor(One, W, H)!;

        using var piece = await EraseOne(client, page, keep: [other]);

        using var allowed = Decode(Assert.Single(client.Calls).Mask);
        int y = 60 - plan.Crop.Y, dx = plan.Crop.X;
        Assert.Equal(255, allowed.At<Vec3b>(y, 73 - dx).Item0);   // 곁 상자에서 3px 밖은 허용
        Assert.Equal(0, allowed.At<Vec3b>(y, 74 - dx).Item0);     // 2px 넓힌 자리부터는 뺌
        Assert.Equal(0, allowed.At<Vec3b>(y, 81 - dx).Item0);
        Assert.Equal(255, piece.Bgra.At<Vec4b>(y, 40 - dx).Item3);
        Assert.Equal(0, piece.Bgra.At<Vec4b>(y, 78 - dx).Item3);
    }

    [Fact]
    public async Task EraseOne_TooLong_Throws()
    {
        using var narrow = Ground(50, 400);
        var client = new FakeClient();

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => SfxCodexEraseStage.EraseOneAsync(client, narrow, null, null, new SfxBox(0, 100, 1000, 700), "ドン", [], default));

        Assert.Equal("너무 길쭉해 Codex로 못 지웠다냥.", ex.Message);
        Assert.Equal(SfxEraseSkip.TooLong, ex.Skip);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task EraseOne_NoRoomLeft_Throws()
    {
        using var page = Ground();
        using var coversWindow = MaskOf(new Rect(10, 20, 80, 95));   // 지울 네모 (18,28,64,79)를 다 덮음
        var client = new FakeClient();

        // 곁 상자 · 검열 자리 · 가림 어느 쪽으로든 지울 자리가 없으면 보내지 않음
        foreach (var (censor, send, keep) in new (Mat?, Mat?, SfxBox[])[] { (null, null, [One]), (coversWindow, null, []), (null, coversWindow, []) })
        {
            var ex = await Assert.ThrowsAsync<SfxDrawException>(() => EraseOne(client, page, censor: censor, sendMask: send, keep: keep));
            Assert.Equal("지울 수 있는 자리가 없다냥.", ex.Message);
            Assert.Equal(SfxEraseSkip.NoRoom, ex.Skip);
        }
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task EraseOne_MaskOfAnotherSize_Throws()
    {
        using var page = Ground();
        using var small = new Mat(H - 1, W, MatType.CV_8UC1, Scalar.All(0));
        var client = new FakeClient();

        await Assert.ThrowsAsync<ArgumentException>(() => EraseOne(client, page, censor: small));
        await Assert.ThrowsAsync<ArgumentException>(() => EraseOne(client, page, sendMask: small));

        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task EraseOne_UnreadableAnswer_Throws()
    {
        using var page = Ground();
        var client = new FakeClient { Reply = (_, _, _) => [1, 2, 3] };

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => EraseOne(client, page));

        Assert.Equal("받은 그림을 못 읽었다냥.", ex.Message);
        Assert.Equal(SfxEraseSkip.ShapeMismatch, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_StretchedUnerasedAnswerOnLowContrast_PlacedAsJunk_KnownLimit()
    {
        // 알려진 한계(Carrot 그대로): 대비가 낮은 바탕에서는 안 지운 채 가로로 두 배 늘린 답도 가운데 자른 틀이 맞은 것으로 받아들여져, 늘림이 남긴 자잘한 차가 조각으로 붙음
        using var page = Ground();
        var client = new FakeClient { Reply = (crop, _, _) => Widened(crop) };

        using var piece = await EraseOne(client, page);

        using var alpha = AlphaOf(piece);
        Assert.Equal((882, "87EE670C81D4A18EDF2F"), (Cv2.CountNonZero(alpha), Digest(piece.Bgra)));
    }

    [Fact]
    public async Task EraseOne_NothingChanged_Throws()
    {
        using var page = Ground();
        var client = new FakeClient { Reply = (crop, _, _) => crop };

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => EraseOne(client, page));

        Assert.Equal("원문이 지워지지 않았다냥.", ex.Message);
        Assert.Equal(SfxEraseSkip.Unchanged, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_ClientFailures_PassThroughAsTheyAre()
    {
        using var page = Ground();
        var codex = new CodexException("boom");
        var refused = new SfxImageRefusedException("거절", sexual: true);
        var draw = new SfxDrawException("그림 실패");
        var other = new InvalidOperationException("boom");

        foreach (Exception thrown in new Exception[] { codex, refused, draw, other })
        {
            var client = new FakeClient { Fail = _ => thrown };
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => EraseOne(client, page));
            Assert.Same(thrown, ex);
        }
        Assert.Null(draw.Skip);   // 그림 도구가 낸 오류는 '건너뜀'이 아님
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EraseOne(new FakeClient { Fail = _ => new OperationCanceledException(cts.Token) }, page, ct: cts.Token));
    }

    [Fact]
    public async Task EraseOne_WritesNoFileAndTouchesNoRecord()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(2));
        var before = Snapshot(t.Root);
        using var page = ImgIo.Read(LetterSidecar.BasePathFor(a.OutPath), ImreadModes.Color);

        using var piece = await EraseOne(new FakeClient(), page, Spots[0]);

        Assert.Equal(before, Snapshot(t.Root));
    }

    // ── 제목 조각 모양 (모델이 잘 내는 2:3·3:2 — 제목 지우기만 씀) ──

    /// <summary>쪽 오른쪽 끝에 붙은 세로 제목 기둥 (실제 표지의 글 기록 상자)</summary>
    private static readonly SfxBox CoverColumn = new(704.088704088704, 0.48851978505129456, 269.5772695772696, 626.7708842208109);

    [Fact]
    public void PlanFor_NativeShape_TallBoxMidPage_WidenedTo2x3AroundTheWindow()
    {
        // 쪽 가운데의 세로 상자
        var box = new SfxBox(450, 200, 100, 600);

        var today = SfxCodexEraseStage.PlanFor(box, 600, 900)!;
        var native = SfxCodexEraseStage.PlanFor(box, 600, 900, nativeShape: true)!;

        Assert.Equal(new Rect(147, 145, 306, 610), today.Crop);
        // 2:3으로 넓혀 지울 네모 가운데에 두어 둘레까지의 조각을 품음
        Assert.Equal(new Rect(96, 145, 407, 610), native.Crop);
        Assert.Equal(new Rect(268, 178, 64, 544), native.Window);
    }

    [Fact]
    public void PlanFor_NativeShape_TallColumnAtTheRightEdge_WidenedLeftTo2x3()
    {
        // 기본 규칙은 쪽 끝에 막혀 왼쪽으로만 조금 넓어짐 — 2:3은 오른쪽 끝에 붙여 왼쪽으로 넓힘
        var today = SfxCodexEraseStage.PlanFor(CoverColumn, 1443, 2047)!;
        var native = SfxCodexEraseStage.PlanFor(CoverColumn, 1443, 2047, nativeShape: true)!;

        Assert.Equal((new Rect(844, 0, 599, 1370), new Rect(1008, 0, 405, 1292)), (today.Crop, today.Window));
        Assert.Equal((new Rect(530, 0, 913, 1370), new Rect(1008, 0, 405, 1292)), (native.Crop, native.Window));
    }

    [Fact]
    public void PlanFor_NativeShape_TallBoxAtTheLeftEdge_ExtendsRight()
    {
        // 왼쪽 끝에 붙은 세로 상자 — 기본 규칙은 왼쪽으로 못 넓혀 3:1을 넘지만, 2:3은 오른쪽으로 더 넓혀 맞춤
        var box = new SfxBox(0, 200, 100, 600);

        Assert.Null(SfxCodexEraseStage.PlanFor(box, 600, 900));
        var native = SfxCodexEraseStage.PlanFor(box, 600, 900, nativeShape: true);

        Assert.Equal((new Rect(0, 145, 407, 610), new Rect(0, 178, 62, 544)), (native?.Crop, native?.Window));
    }

    [Fact]
    public void PlanFor_NativeShape_WideBox_HeightenedTo3x2()
    {
        // 가로로 긴 상자 — 높이를 3:2로 반올림해 지울 네모 가운데에 둠
        var box = new SfxBox(200, 400, 600, 100);

        var today = SfxCodexEraseStage.PlanFor(box, 600, 900)!;
        var native = SfxCodexEraseStage.PlanFor(box, 600, 900, nativeShape: true)!;

        Assert.Equal(new Rect(94, 302, 412, 206), today.Crop);
        Assert.Equal(new Rect(94, 267, 412, 275), native.Crop);
        Assert.Equal(new Rect(118, 358, 364, 94), native.Window);
    }

    [Theory]
    [InlineData(300, 300, 300, 300, 152, 242, 236, 326)]
    [InlineData(250, 350, 500, 250, 121, 286, 358, 283)]
    [InlineData(200, 150, 170, 200, 93, 108, 157, 234)]   // 2:3 문턱 바로 안쪽
    [InlineData(200, 150, 170, 60, 94, 109, 155, 106)]    // 3:2 문턱 바로 안쪽
    public void PlanFor_NativeShape_CropAlreadyBetween2x3And3x2_SameAsDefault(double x, double y, double w, double h, int cx, int cy, int cw, int ch)
    {
        // 둘레까지의 조각이 2:3과 3:2 사이
        var box = new SfxBox(x, y, w, h);

        var today = SfxCodexEraseStage.PlanFor(box, 600, 900)!;
        var native = SfxCodexEraseStage.PlanFor(box, 600, 900, nativeShape: true)!;

        Assert.Equal(new Rect(cx, cy, cw, ch), native.Crop);
        Assert.Equal(today, native);
    }

    [Theory]
    [InlineData(350, 300, 200, 300, 162, 243, 216, 324)]
    [InlineData(250, 400, 502, 150, 123, 309, 356, 237)]
    [InlineData(200, 150, 60, 90, 93, 109, 89, 133)]      // 2:3 문턱 바로 바깥
    [InlineData(200, 150, 210, 70, 94, 107, 178, 119)]    // 3:2 문턱 바로 바깥
    public void PlanFor_NativeShape_CropWithin2To1ButPast2x3Or3x2_StillReshaped(double x, double y, double w, double h, int cx, int cy, int cw, int ch)
    {
        // 둘레까지의 조각이 2:1 안이지만 2:3·3:2 밖 — 기본 규칙은 그대로 두고 2:3·3:2로는 넓힘
        var box = new SfxBox(x, y, w, h);

        var today = SfxCodexEraseStage.PlanFor(box, 600, 900)!;
        var native = SfxCodexEraseStage.PlanFor(box, 600, 900, nativeShape: true)!;

        Assert.NotEqual(today.Crop, native.Crop);
        Assert.Equal(new Rect(cx, cy, cw, ch), native.Crop);
    }

    [Fact]
    public void PlanFor_NativeShape_PageNarrowerThanTheTarget_WholePageWidth()
    {
        // 2:3·3:2 크기가 쪽보다 크면 그 방향은 쪽 전체 (폭 150 쪽의 세로 상자 · 높이 150 쪽의 가로 상자)
        Assert.Equal(new Rect(0, 0, 150, 300), SfxCodexEraseStage.PlanFor(new SfxBox(100, 0, 200, 1000), 150, 300, nativeShape: true)!.Crop);
        Assert.Equal(new Rect(0, 0, 300, 150), SfxCodexEraseStage.PlanFor(new SfxBox(0, 100, 1000, 200), 300, 150, nativeShape: true)!.Crop);
    }

    [Fact]
    public void PlanFor_NativeShape_WholePageStillPast3To1_TooLongAsBefore()
    {
        // 폭 90 쪽: 쪽 폭 전체도 3:1을 넘어 기본 규칙처럼 못 보냄
        var box = new SfxBox(100, 0, 200, 1000);

        Assert.Null(SfxCodexEraseStage.PlanFor(box, 90, 300));
        Assert.Null(SfxCodexEraseStage.PlanFor(box, 90, 300, nativeShape: true));
    }

    [Fact]
    public async Task EraseOne_NativeShape_SendsThe2x3CropAndAsksForA2x3Canvas()
    {
        // 쪽 오른쪽 끝의 세로 제목: 보내는 조각과 청하는 캔버스가 2:3 — 지시문 글은 그대로이고 참고 상자·크기 꼬리만 조각을 따름
        using var page = new Mat(2047, 1443, MatType.CV_8UC3, Scalar.All(200));
        var native = new FakeClient();
        var plain = new FakeClient();

        using var piece = await SfxCodexEraseStage.EraseOneAsync(native, page, null, null, CoverColumn, "タイトル", [], default, nativeShape: true);
        using var today = await SfxCodexEraseStage.EraseOneAsync(plain, page, null, null, CoverColumn, "タイトル", [], default);

        Assert.Equal(new Rect(530, 0, 913, 1370), piece.At);
        var call = Assert.Single(native.Calls);
        using (var sent = Decode(call.Crop)) Assert.Equal((913, 1370), (sent.Width, sent.Height));
        Assert.Contains("\"bounds\":{\"x\":478,\"y\":0,\"w\":405,\"h\":1292}", call.Prompt);
        Assert.Contains("native destination 913x1370px;", call.Prompt);
        Assert.Contains("Generate on a 992x1488px canvas", call.Prompt);
        // 기본 규칙의 청은 그대로
        Assert.Equal(new Rect(844, 0, 599, 1370), today.At);
        var before = Assert.Single(plain.Calls);
        using (var sent = Decode(before.Crop)) Assert.Equal((599, 1370), (sent.Width, sent.Height));
        Assert.Contains("Generate on a 656x1504px canvas", before.Prompt);
        int a = call.Prompt.IndexOf("\nReference readings", StringComparison.Ordinal), b = before.Prompt.IndexOf("\nReference readings", StringComparison.Ordinal);
        Assert.True(a > 0);
        Assert.Equal(before.Prompt[..b], call.Prompt[..a]);
    }

    [Fact]
    public void SkipBeforeSending_NativeShape_UsesTheSamePlan()
    {
        // 왼쪽 끝의 세로 상자: 기본 규칙으로는 길쭉해 못 보내고 2:3 규칙으로는 보낼 만함
        var box = new SfxBox(0, 200, 100, 600);

        Assert.Equal(SfxEraseSkip.TooLong, SfxCodexEraseStage.SkipBeforeSending(box, null, null, [], 600, 900)?.Skip);
        Assert.Null(SfxCodexEraseStage.SkipBeforeSending(box, null, null, [], 600, 900, nativeShape: true));
    }

    // ── 글자 자리가 있는 제목은 그 상자로 바짝 자름 (3:1을 넘을 때만 짧은 쪽을 넓힘) ──

    [Theory]
    [InlineData(0, 200, 50, 600, 0, 170, 40, 560, 0, 170, 187, 560)]        // 왼쪽 끝 — 오른쪽으로만 넓힘
    [InlineData(950, 200, 50, 600, 560, 170, 40, 560, 413, 170, 187, 560)]  // 오른쪽 끝 — 왼쪽으로만
    [InlineData(100, 10, 800, 40, 50, 0, 500, 55, 50, 0, 500, 167)]         // 위 끝 — 아래로만
    [InlineData(100, 950, 800, 40, 50, 845, 500, 55, 50, 733, 500, 167)]    // 아래 끝 — 위로만
    public void PlanFor_Zone_StripAtThePageEdge_PaddedInwardTo3To1(double bx, double by, double bw, double bh, int zx, int zy, int zw, int zh, int cx, int cy, int cw, int ch)
    {
        // 쪽 끝에 붙은 길쭉한 글자 자리 — 짧은 쪽을 3:1까지만 넓히되 쪽 끝에 막히면 다른 쪽으로 더 감
        var plan = SfxCodexEraseStage.PlanFor(new SfxBox(bx, by, bw, bh), 600, 900, zone: new Rect(zx, zy, zw, zh));

        Assert.Equal(new Rect(cx, cy, cw, ch), plan?.Crop);
    }

    [Theory]
    [InlineData(120, 120, 60, 260, 100, 100, 100, 300, 100, 100, 100, 300)]   // 꼭 3:1이면 그대로
    [InlineData(120, 120, 60, 260, 100, 100, 100, 301, 99, 100, 101, 301)]    // 넘으면 폭을 올림해 넓힘
    [InlineData(120, 120, 260, 60, 100, 100, 300, 100, 100, 100, 300, 100)]
    [InlineData(120, 120, 260, 60, 100, 100, 301, 100, 100, 99, 301, 101)]
    public void PlanFor_Zone_KeptUpTo3To1_PaddedPastIt(double bx, double by, double bw, double bh, int zx, int zy, int zw, int zh, int cx, int cy, int cw, int ch)
    {
        // 3:1 안의 글자 자리 상자는 2:3·2:1로 안 바꾸고 그대로 보냄
        var plan = SfxCodexEraseStage.PlanFor(new SfxBox(bx, by, bw, bh), 1000, 1000, zone: new Rect(zx, zy, zw, zh));

        Assert.Equal(new Rect(cx, cy, cw, ch), plan?.Crop);
    }

    [Fact]
    public void PlanFor_Zone_WindowStickingOut_CropCoversBoth()
    {
        // 지울 네모가 글자 자리 밖으로 나오면 조각은 둘을 다 품음 — 지울 네모는 그대로
        var plan = SfxCodexEraseStage.PlanFor(new SfxBox(100, 100, 200, 100), 1000, 1000, zone: new Rect(150, 120, 200, 60))!;

        Assert.Equal(new Rect(98, 98, 252, 104), plan.Crop);
        Assert.Equal(new Rect(98, 98, 204, 104), plan.Window);
    }

    [Fact]
    public void PlanFor_Zone_PastThePage_Clamped()
    {
        var plan = SfxCodexEraseStage.PlanFor(new SfxBox(900, 100, 100, 200), 1000, 1000, zone: new Rect(880, 90, 200, 220))!;

        Assert.Equal(new Rect(880, 90, 120, 220), plan.Crop);
    }

    [Fact]
    public void PlanFor_Zone_StillPast3To1OnANarrowPage_TooLong()
    {
        // 좁은 쪽의 긴 글자 자리 — 쪽 폭 전체로 넓혀도 3:1을 넘어 못 보냄 (같은 상자의 2:3 조각은 맞음)
        var box = new SfxBox(100, 100, 800, 200);

        Assert.NotNull(SfxCodexEraseStage.PlanFor(box, 60, 300, nativeShape: true));
        Assert.Null(SfxCodexEraseStage.PlanFor(box, 60, 300, nativeShape: true, zone: new Rect(6, 18, 48, 282)));
    }

    [Fact]
    public async Task EraseOne_Zone_SendsTheTightCropAndAsksForItsCanvas()
    {
        // 쪽 오른쪽 끝의 세로 제목을 글자 자리 상자로 보냄: 조각과 청하는 캔버스가 그 상자를 따르고 지시문 글은 그대로
        using var page = new Mat(2047, 1443, MatType.CV_8UC3, Scalar.All(200));
        var tight = new FakeClient();
        var plain = new FakeClient();

        using var piece = await SfxCodexEraseStage.EraseOneAsync(tight, page, null, null, CoverColumn, "タイトル", [], default, nativeShape: true, zone: new Rect(984, 0, 448, 1296), tight: true);
        using var today = await SfxCodexEraseStage.EraseOneAsync(plain, page, null, null, CoverColumn, "タイトル", [], default);

        Assert.Equal(new Rect(984, 0, 448, 1296), piece.At);
        var call = Assert.Single(tight.Calls);
        using (var sent = Decode(call.Crop)) Assert.Equal((448, 1296), (sent.Width, sent.Height));
        using (var allowed = Decode(call.Mask)) Assert.Equal((448, 1296), (allowed.Width, allowed.Height));
        Assert.Contains("\"bounds\":{\"x\":24,\"y\":0,\"w\":405,\"h\":1292}", call.Prompt);
        Assert.Contains("native destination 448x1296px;", call.Prompt);
        Assert.Contains("Generate on a 496x1440px canvas", call.Prompt);
        var before = Assert.Single(plain.Calls).Prompt;
        int a = call.Prompt.IndexOf("\nReference readings", StringComparison.Ordinal), b = before.IndexOf("\nReference readings", StringComparison.Ordinal);
        Assert.True(a > 0);
        Assert.Equal(before[..b], call.Prompt[..a]);
    }

    [Fact]
    public void SkipBeforeSending_Zone_UsesTheTightPlan()
    {
        // 미리 거르기도 지우기와 같은 바짝 자른 계획으로 봄 — 2:3 조각은 맞는데 글자 자리 조각은 길쭉한 상자와 그 거꾸로인 상자
        var narrow = new SfxBox(100, 100, 800, 200);
        var column = new SfxBox(100, 50, 800, 880);

        Assert.Null(SfxCodexEraseStage.SkipBeforeSending(narrow, null, null, [], 60, 300, nativeShape: true));
        Assert.Equal(SfxEraseSkip.TooLong, SfxCodexEraseStage.SkipBeforeSending(narrow, null, null, [], 60, 300, nativeShape: true, zone: new Rect(6, 18, 48, 282), tight: true)?.Skip);
        Assert.Equal(SfxEraseSkip.TooLong, SfxCodexEraseStage.SkipBeforeSending(column, null, null, [], 100, 330, nativeShape: true)?.Skip);
        Assert.Null(SfxCodexEraseStage.SkipBeforeSending(column, null, null, [], 100, 330, nativeShape: true, zone: new Rect(8, 14, 84, 295), tight: true));
    }

    [Fact]
    public void SkipBeforeSending_ZoneWithoutTheTightPlan_JudgesTheShapeCrop()
    {
        // 바짝 자르기 스위치를 끄면 미리 거르기도 글자 자리가 있어도 2:3 조각으로 봄 — 지우기와 같은 계획
        var narrow = new SfxBox(100, 100, 800, 200);
        var column = new SfxBox(100, 50, 800, 880);

        Assert.Null(SfxCodexEraseStage.SkipBeforeSending(narrow, null, null, [], 60, 300, nativeShape: true, zone: new Rect(6, 18, 48, 282)));
        Assert.Equal(SfxEraseSkip.TooLong, SfxCodexEraseStage.SkipBeforeSending(column, null, null, [], 100, 330, nativeShape: true, zone: new Rect(8, 14, 84, 295))?.Skip);
    }

    // ── 상자 하나 지우기: 내장 ──

    [Fact]
    public void EraseOneLocal_ReturnsPieceAroundTheBox()
    {
        using var page = Ground();
        var before = Digest(page);
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10));
        var box = new SfxBox(100, 100, 300, 300);   // 쪽 (20,30,60,90) — 둘레(여백 6px) (14,24,72,102)

        using var piece = SfxEraseStage.EraseOne(eraser, page, box, []);

        Assert.NotNull(piece);
        Assert.Equal(new Rect(14, 24, 72, 102), piece.At);
        Assert.Equal(MatType.CV_8UC4, piece.Bgra.Type());
        Assert.Equal(new Vec4b(0, 255, 0, 255), piece.Bgra.At<Vec4b>(55 - 24, 40 - 14));   // 글자 자리는 메운 색이 불투명
        Assert.Equal(255, piece.Bgra.At<Vec4b>(48 - 24, 40 - 14).Item3);                  // 글자 둘레 2px까지
        Assert.Equal(0, piece.Bgra.At<Vec4b>(47 - 24, 40 - 14).Item3);
        Assert.Equal(0, piece.Bgra.At<Vec4b>(0, 0).Item3);
        Assert.Equal((1, 1), (eraser.Finds, eraser.Fills));
        Assert.Equal(before, Digest(page));   // 쪽 그림은 안 고침 (메우기는 사본에)
    }

    [Fact]
    public void EraseOneLocal_NoStrokes_Null()
    {
        using var page = Ground();
        using var eraser = new FakeEraser(new Rect(170, 5, 20, 10));   // 상자 둘레 밖의 글자뿐

        var piece = SfxEraseStage.EraseOne(eraser, page, new SfxBox(100, 100, 300, 300), []);

        Assert.Null(piece);
        Assert.Equal(0, eraser.Fills);
    }

    [Fact]
    public void EraseOneLocal_BoxOutsideThePage_Null()
    {
        using var page = Ground();
        using var eraser = new FakeEraser(new Rect(170, 5, 20, 10));

        Assert.Null(SfxEraseStage.EraseOne(eraser, page, new SfxBox(999, 999, 1, 1), []));
        Assert.Equal(0, eraser.Fills);
    }

    [Fact]
    public void EraseOneLocal_Keep_ExcludesTheOtherBoxText()
    {
        using var page = Ground();
        var box = new SfxBox(100, 100, 300, 300);     // 둘레 x 14..86
        var other = new SfxBox(380, 150, 300, 300);   // 쪽 (76,45,60,90) — +2px (74,43,64,94)
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10), new Rect(78, 60, 6, 6));   // 둘째 글자는 곁 상자 안

        using var piece = SfxEraseStage.EraseOne(eraser, page, box, [other]);

        Assert.NotNull(piece);
        var mask = Assert.Single(eraser.Masks);
        using (var kept = new Mat(mask, new Rect(74, 43, 64, 94))) Assert.Equal(0, Cv2.CountNonZero(kept));   // 곁 상자(+2px) 안은 메우지 않음
        Assert.True(Cv2.CountNonZero(mask) > 0);
        Assert.Equal(255, piece.Bgra.At<Vec4b>(55 - 24, 40 - 14).Item3);
        Assert.Equal(0, piece.Bgra.At<Vec4b>(62 - 24, 80 - 14).Item3);
    }

    [Fact]
    public void EraseOneLocal_OnlyTextInsideTheOtherBox_Null()
    {
        using var page = Ground();
        using var eraser = new FakeEraser(new Rect(78, 60, 6, 6));   // 글자가 곁 상자 안에만 있음

        var piece = SfxEraseStage.EraseOne(eraser, page, new SfxBox(100, 100, 300, 300), [new SfxBox(380, 150, 300, 300)]);

        Assert.Null(piece);
        Assert.Equal(0, eraser.Fills);
    }

    [Fact]
    public void EraseOneLocal_WrongTextMaskShape_Throws()
    {
        using var page = Ground();
        using var eraser = new FakeEraser(new Rect(30, 50, 20, 10)) { MaskSize = new Size(W - 1, H) };

        var ex = Assert.Throws<InvalidDataException>(() => SfxEraseStage.EraseOne(eraser, page, new SfxBox(100, 100, 300, 300), []));

        Assert.Equal("글자 마스크의 꼴이 쪽과 다르다냥.", ex.Message);
        Assert.Equal(0, eraser.Fills);
    }

    [Fact]
    public void EraseOneLocal_WritesNoFileAndTouchesNoRecord()
    {
        using var t = new TempDir();
        var a = Page(t, Spotted(2));
        var before = Snapshot(t.Root);
        using var page = ImgIo.Read(LetterSidecar.BasePathFor(a.OutPath), ImreadModes.Color);
        using var eraser = new FakeEraser(new Rect(20, 30, 20, 10));

        using var piece = SfxEraseStage.EraseOne(eraser, page, Spots[0], []);

        Assert.NotNull(piece);
        Assert.Equal(before, Snapshot(t.Root));
    }
}
