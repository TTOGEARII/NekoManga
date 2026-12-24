using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>글 보내기(TextSendRun): 제목·그림 속 글을 번역 → 지우기 → 그림 한 뒤 다 됐을 때만 기록·파일·결과물에 넣음 — 거절 기억·멈춤·창에서 보낸 것의 겹침·되돌리기 (가짜 번역기·그림 도구·지우개)</summary>
public class TextSendRunTests
{
    internal const int W = 200, H = 300;
    /// <summary>제목 상자 — 쪽 픽셀 (20,30)–(180,120)</summary>
    internal static readonly SfxBox TitleBox = new(100, 100, 800, 300);
    /// <summary>제목 글 흉내 — 짙은 회색 획 자리 (쪽 픽셀)</summary>
    private static readonly Rect Strokes = new(40, 40, 120, 30);
    private const byte Ink = 40;
    /// <summary>제목과 먼 대사</summary>
    private static readonly TextBlockInfo Far = new(150, 250, 190, 290, "あ", "대사", 12, false, "#000000");
    /// <summary>제목 상자 안의 대사 — 0~1000 (250, 116.7, 500, 116.7)</summary>
    private static readonly TextBlockInfo Over = new(50, 35, 150, 70, "あ", "대사", 12, false, "#000000");
    /// <summary>길쭉한 제목 상자 (180×30px — 나누기 단계가 듦)</summary>
    private static readonly SfxBox WideBox = new(50, 100, 900, 100);

    /// <summary>입력: 보낸 상자 / 반환: 그림 대역의 글자가 놓이는 상자 — 받은 64×64 그림에서 네모에 사방 4픽셀을 둔 (12,12,40,40)만 레이어로 남음</summary>
    internal static SfxBox Lettered(SfxBox box)
    {
        var rect = SfxDrawPlan.PixelRect(box, W, H);
        var whole = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, W, H, SfxDrawPlan.TextCanvasRatio).Render;
        double sx = whole.W / 64, sy = whole.H / 64;
        return new SfxBox(whole.X + 12 * sx, whole.Y + 12 * sy, 40 * sx, 40 * sy);
    }

    /// <summary>글 번역 대역 — 대상마다 받은 것을 적고 정해 둔 답을 돌려줌</summary>
    internal sealed class FakeTexts : ISfxPageTranslator
    {
        public readonly List<(SfxCodexPage Page, TextCodexTarget Target)> Calls = [];
        public Func<SfxCodexPage, TextCodexTarget, TextCodexPageResult>? Answer;
        public IReadOnlyList<string> StartWarnings { get; init; } = [];
        public int Starts;
        public bool Disposed;

        public Task<SfxCodexPageResult> TranslatePageAsync(SfxCodexPage page, IReadOnlyList<SfxCodexTarget> targets, CancellationToken ct) =>
            throw new InvalidOperationException("효과음 번역을 부르면 안 됨");

        public Task<TextCodexPageResult> TranslateTextsAsync(SfxCodexPage page, IReadOnlyList<TextCodexTarget> targets, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var items = new List<(string, TextCodexItem)>();
            var misses = new List<TextCodexMiss>();
            var warnings = new List<string>();
            foreach (var t in targets)
            {
                Calls.Add((page, t));
                var r = (Answer ?? Good)(page, t);
                items.AddRange(r.Items);
                misses.AddRange(r.Misses);
                warnings.AddRange(r.Warnings);
            }
            return Task.FromResult(new TextCodexPageResult(items, misses, warnings));
        }

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }

        /// <summary>번역한 항목 — 답의 조각 상자는 일부러 보낸 상자와 다르게</summary>
        public static TextCodexItem Item(string ko = "제목", string direction = "horizontal") =>
            new("タイトル", ko, direction, 0.9, new SfxBox(100, 100, 300, 300), 20, "ordinary");

        public static TextCodexPageResult Good(SfxCodexPage page, TextCodexTarget t) => new([(t.RegionId, Item())], [], []);

        /// <summary>못 받은 답 (경고 줄도 같이 — 실행은 경고 줄을 안 씀)</summary>
        public static TextCodexPageResult Miss(TextCodexTarget t, bool refused, string reason) =>
            new([], [new TextCodexMiss(t.RegionId, refused, reason)], [$"세션 경고 / {t.RegionId}: {reason}"]);
    }

    /// <summary>그림 도구 대역 — 그림 청은 지시문이 말한 단색 바탕에 짙은 네모, 지우기 청은 허용한 자리를 흰색으로, 나누기는 정해 둔 답, 다시 읽기는 그리라고 한 글 그대로</summary>
    internal sealed class FakeImages : ISfxImageClient
    {
        public readonly List<(string Prompt, byte[] Png)> Draws = [];
        public readonly List<(string Prompt, byte[] Crop, byte[] Mask)> Erases = [];
        public readonly List<(string Instructions, string Prompt, byte[] Png)> Plans = [];
        public readonly List<(string Instructions, string Prompt, byte[] Png, string? Effort)> Readbacks = [];
        public Func<int, Exception?>? DrawFails;
        public Func<byte[], byte[], byte[]>? Erased;
        public Func<string>? PlanAnswer;
        /// <summary>n번째 다시 읽기의 답 — null이면 그리라고 한 글 그대로</summary>
        public Func<int, string?>? Readback;
        public Func<int, Exception?>? ReadbackFails;
        public Action<int>? OnDraw;
        public int Starts;
        public bool Disposed, AfterTranslator;

        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
        {
            if (pngs.Count == 2)
            {
                Erases.Add((prompt, pngs[0], pngs[1]));
                return Task.FromResult((Erased ?? WhiteWhereAllowed)(pngs[0], pngs[1]));
            }
            Draws.Add((prompt, pngs.Single()));
            OnDraw?.Invoke(Draws.Count);
            ct.ThrowIfCancellationRequested();
            if (DrawFails?.Invoke(Draws.Count) is { } ex) throw ex;
            return Task.FromResult(Lettering(prompt));
        }

        public Task<string> InspectAsync(string instructions, string prompt, byte[] png, CancellationToken ct) => Inspect(instructions, prompt, png, null, ct);

        public Task<string> InspectAsync(string instructions, string prompt, byte[] png, string effort, CancellationToken ct) => Inspect(instructions, prompt, png, effort, ct);

        private Task<string> Inspect(string instructions, string prompt, byte[] png, string? effort, CancellationToken ct)
        {
            if (prompt.StartsWith("Each supplied image shows only stylized lettering", StringComparison.Ordinal))
            {
                Readbacks.Add((instructions, prompt, png, effort));
                ct.ThrowIfCancellationRequested();
                if (ReadbackFails?.Invoke(Readbacks.Count) is { } ex) throw ex;
                string id = prompt[(prompt.LastIndexOf("Image ID: ", StringComparison.Ordinal) + 10)..];
                return Task.FromResult(Readback?.Invoke(Readbacks.Count) ?? Read(id, Asked(Draws[^1].Prompt)));
            }
            Plans.Add((instructions, prompt, png));
            return Task.FromResult(PlanAnswer?.Invoke() ?? "not json");
        }

        /// <summary>입력: 그림 id·읽힌 글 / 반환: 다시 읽기의 답</summary>
        public static string Read(string id, string text) => new JsonObject { ["regions"] = new JsonArray(new JsonObject { ["regionId"] = id, ["text"] = text }) }.ToJsonString();

        /// <summary>입력: 그림 지시문 / 반환: 그리라고 한 글</summary>
        private static string Asked(string drawPrompt)
        {
            const string head = "Render exactly ";
            int at = drawPrompt.IndexOf(head, StringComparison.Ordinal) + head.Length;
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(drawPrompt[at..]));
            reader.Read();
            return reader.GetString()!;
        }

        public static byte[] WhiteWhereAllowed(byte[] crop, byte[] mask)
        {
            using var c = Cv2.ImDecode(crop, ImreadModes.Color);
            using var m = Cv2.ImDecode(mask, ImreadModes.Grayscale);
            c.SetTo(Scalar.All(255), m);
            Cv2.ImEncode(".png", c, out var png);
            return png;
        }

        /// <summary>지시문이 말한 단색 바탕(빨강·초록·파랑)에 짙은 네모를 그린 64×64 그림</summary>
        private static byte[] Lettering(string prompt)
        {
            var matte = prompt.Contains("flat #ff0000") ? new Scalar(0, 0, 255) : prompt.Contains("flat #0000ff") ? new Scalar(255, 0, 0) : new Scalar(0, 255, 0);
            using var m = new Mat(64, 64, MatType.CV_8UC3, matte);
            Cv2.Rectangle(m, new Rect(16, 16, 32, 32), new Scalar(17, 17, 17), -1);
            Cv2.ImEncode(".png", m, out var png);
            return png;
        }

        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    /// <summary>내장 지우개 대역 — 정해 둔 자리를 글자로 찾고 초록으로 메움</summary>
    private sealed class FakeEraser(params Rect[] text) : ISfxEraser
    {
        public bool Disposed;

        public Mat FindText(Mat page)
        {
            var mask = new Mat(page.Size(), MatType.CV_8UC1, Scalar.All(0));
            foreach (var r in text) mask.Rectangle(r, Scalar.All(255), -1);
            return mask;
        }

        public void Fill(Mat page, Mat mask) => page.SetTo(new Scalar(0, 255, 0), mask);

        public void Dispose() => Disposed = true;
    }

    internal static AppSettings Settings(TempDir t) => new() { RuntimeRoot = t.At("runtime"), TranslateSource = "ja", TranslateTarget = "ko", LetterFontFamily = "Arial" };

    /// <summary>번역이 끝난 쪽 하나: 원고(흰 바탕 + 제목 자리의 짙은 획)·결과물·식자 전 원고·식자 정보(대사 하나)·글 기록(자동 제목 후보 T001)</summary>
    /// <param name="fill">글 기록을 고침, 없으면 그대로</param>
    /// <param name="dialogue">대사 블록, 없으면 제목과 먼 것</param>
    /// <param name="letter">식자 정보·식자 전 원고를 둘지 (대사 없는 제목 쪽이면 false)</param>
    /// <param name="ink">제목 획의 색, 없으면 짙은 회색</param>
    /// <param name="blocks">대사 블록들 (dialogue 대신), 없으면 dialogue 하나</param>
    /// <param name="paint">원고에 더 그릴 것, 없으면 제목 획만</param>
    /// <param name="size">쪽 크기, 없으면 W×H</param>
    internal static SfxPageRef Page(TempDir t, int index, Func<TextSidecar, TextSidecar>? fill = null, TextBlockInfo? dialogue = null, bool letter = true, Scalar? ink = null,
        TextBlockInfo[]? blocks = null, Action<Mat>? paint = null, Size? size = null)
    {
        var (w, h) = size is { } z ? (z.Width, z.Height) : (W, H);
        var src = t.At("vol", $"{index:00}.png");
        Directory.CreateDirectory(t.At("vol"));
        using (var img = new Mat(h, w, MatType.CV_8UC3, Scalar.All(255)))
        {
            img.Rectangle(Strokes, ink ?? Scalar.All(Ink), -1);
            paint?.Invoke(img);
            Assert.True(ImgIo.Write(src, img));
        }
        var outPath = t.At("out", $"{index:00}.png");
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, outPath);
        if (letter)
        {
            File.Copy(src, LetterSidecar.BasePathFor(outPath));
            new LetterSidecar(src, w, h, LetterSidecar.BasePathFor(outPath), [.. blocks ?? [dialogue ?? Far]], MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
        }
        var record = TextSidecar.For(src) with
        {
            Regions = [new TextRegion("T001", TextKind.Title, TitleBox, "タイトル", "seed", Auto: true, TitlePage: true, Hints: [new TextRegionHint(new SfxBox(200, 200, 600, 100), "タイトル")])],
        };
        TextSidecar.Write(outPath, fill?.Invoke(record) ?? record);
        return new SfxPageRef(outPath, src, index);
    }

    /// <summary>창에서 보낸 제목 T001</summary>
    private static TextSend Window(SfxPageRef p, bool redo = false) => new(p, "T001", TextKind.Title, TitleBox, "タイトル", false, redo);

    /// <summary>큰 쪽(1000×1500)의 제목 상자 — 쪽 픽셀 (150,120)–(850,345)</summary>
    private static readonly SfxBox TallTitle = new(150, 80, 700, 150);

    /// <summary>쪽 공통 글자 크기를 보는 큰 쪽: 제목 상자 안의 긴 대사(가장 작게 맞음)·중간 대사·짧은 대사 — 보이는 풍선이 셋이라 하나를 숨기면 가운뎃값이 움직임</summary>
    /// <returns>쪽 (제목 상자 안 대사는 블록 0)</returns>
    private static SfxPageRef TallPage(TempDir t)
    {
        const int w = 1000, h = 1500;
        var src = t.At("vol", "tall.png");
        Directory.CreateDirectory(t.At("vol"));
        using (var img = new Mat(h, w, MatType.CV_8UC3, Scalar.All(255)))
        {
            img.Rectangle(new Rect(200, 150, 600, 100), Scalar.All(Ink), -1);
            Assert.True(ImgIo.Write(src, img));
        }
        var outPath = t.At("out", "tall.png");
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, outPath);
        File.Copy(src, LetterSidecar.BasePathFor(outPath));
        TextBlockInfo[] blocks =
        [
            new(300, 160, 500, 260, "あ", "This is a very long line of dialogue that fills the whole small bubble to the brim and then some more", 12, false, "#000000"),
            new(100, 600, 250, 650, "い", "A medium line of words that wraps", 12, false, "#000000"),
            new(550, 600, 950, 1000, "う", "Hi", 12, false, "#000000"),
        ];
        new LetterSidecar(src, w, h, LetterSidecar.BasePathFor(outPath), [.. blocks], MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
        TextSidecar.Write(outPath, TextSidecar.For(src) with { Regions = [new TextRegion("T001", TextKind.Title, TallTitle, "タイトル")] });
        return new SfxPageRef(outPath, src, 0);
    }

    /// <summary>식자 정보의 블록마다 글자 크기 (식자와 같은 계산 — 식자 전 원고로 재고 붙든 쪽 공통 크기를 넘김)</summary>
    private static float[] Sizes(LetterSidecar letter, IReadOnlyList<TextBlockInfo> blocks, double common, AppSettings s)
    {
        using var measure = ImgIo.Read(letter.BasePath, ImreadModes.Color);
        return [.. TextRenderer.PlanLayout(measure, blocks, 1, 1, s, null, common).Select(l => l.Size)];
    }

    /// <summary>큰 쪽을 Fit 크기로 식자하는 설정</summary>
    private static AppSettings FitSettings(TempDir t)
    {
        var s = Settings(t);
        s.LetterSizeMode = "Fit";
        return s;
    }

    private sealed record Ran(TextRunOutcome Outcome, FakeTexts Texts, FakeImages Images, List<string> Status);

    /// <summary>대역을 물려 돌림 — 보낼 것을 안 주면 기록의 자동 후보, 선택을 안 주면 그림 + 지우기</summary>
    private static async Task<Ran> Run(TempDir t, IReadOnlyList<SfxPageRef> chapter, IReadOnlyList<TextSend>? sends = null, TextRunOptions? options = null,
        FakeTexts? texts = null, FakeImages? images = null, ISfxEraser? eraser = null, Action<string, TextSidecar>? write = null, AppSettings? settings = null,
        CancellationToken ct = default)
    {
        texts ??= new FakeTexts();
        images ??= new FakeImages();
        var fakeTexts = texts;
        var fakeImages = images;
        var status = new List<string>();
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => { fakeTexts.Starts++; return Task.FromResult<ISfxPageTranslator>(fakeTexts); },
            ImageOverride = (_, _) =>
            {
                fakeImages.Starts++;
                fakeImages.AfterTranslator = fakeTexts.Disposed;
                return Task.FromResult<ISfxImageClient>(fakeImages);
            },
            EraserOverride = _ => eraser ?? throw new InvalidOperationException("내장 지우개를 부르면 안 됨"),
            WriteOverride = write,
        };
        var outcome = await run.RunAsync(settings ?? Settings(t), chapter, sends ?? TextSendRun.AutoSends(chapter), options ?? new TextRunOptions(true, true),
            new SyncProgress<string>(status.Add), ct);
        return new Ran(outcome, texts, images, status);
    }

    private static (int, int, int, bool, string?) Counts(TextRunOutcome o) => (o.Done, o.Refused, o.Failed, o.Stopped, o.Error);

    private static TextSidecar Record(SfxPageRef p) => TextSidecar.Load(p.OutPath, p.Source)!;

    private static string LayerPath(SfxPageRef p) => SfxFiles.ForOut(p.OutPath, TextSidecar.FilesKind).Layer("txt-T001");

    private static string PatchPath(SfxPageRef p) => SfxFiles.ForOut(p.OutPath, TextSidecar.FilesKind).Erase("txt-T001");

    /// <summary>그림의 (x, y) 픽셀의 파랑 값</summary>
    private static byte Blue(string png, int x, int y)
    {
        using var m = ImgIo.Read(png);
        return m.At<Vec3b>(y, x).Item0;
    }

    private static byte Blue(byte[] png, int x, int y)
    {
        using var m = Cv2.ImDecode(png, ImreadModes.Color);
        return m.At<Vec3b>(y, x).Item0;
    }

    private static string Sha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>폴더 아래 파일마다의 내용 (상대 경로 → 지문)</summary>
    private static Dictionary<string, string> Snapshot(string root) => PipelineTestHelpers.FilesUnder(root).ToDictionary(f => f, f => Sha(Path.Combine(root, f)));

    /// <summary>한 파일을 뺀 것</summary>
    private static Dictionary<string, string> Without(Dictionary<string, string> files, TempDir t, string path)
    {
        var copy = new Dictionary<string, string>(files);
        copy.Remove(Path.GetRelativePath(t.Root, path));
        return copy;
    }

    // ── 자동 기본 ──

    [Fact]
    public async Task Run_NothingToSend_StartsNoSession()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a], sends: []);

        Assert.Equal((0, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(ran.Outcome.Warnings);
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Empty(ran.Status);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_Auto_TranslateDrawErase_CommitsAll()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        Assert.Equal(Ink, Blue(a.OutPath, 48, 60));   // 결과물에 원문 제목

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        // 보낸 대상 — 기록의 상자와 힌트(쪽 픽셀)
        var (page, target) = Assert.Single(ran.Texts.Calls);
        Assert.Equal((a.Source, "00.png", 0, null), (page.ImagePath, page.Name, page.PageIndex, page.Mask));
        Assert.Equal(("T001", TextKind.Title, TitleBox), (target.RegionId, target.Kind, target.Box));
        Assert.Equal([new TextOcrHint(new Rect(40, 60, 120, 30), "タイトル")], target.Hints);
        Assert.True(ran.Texts.Disposed);
        // 기록 — 그린 글자가 놓인 상자와 보낸 상자(답의 상자가 아님)의 블록·그림 켬·자동으로 끝남·지운 조각
        var saved = Record(a);
        Assert.Equal(new SfxBlock("txt-T001", "T001", Lettered(TitleBox), "タイトル", "제목", new SfxLayer(true, "タイトル", "제목"), "ordinary", 0.9, "horizontal", TitleBox), saved.Blocks.Single());
        Assert.Equal([("T001", "txt-T001", true)], saved.ResolvedRegions.Select(d => (d.RegionId, d.BlockId, d.Auto)));
        var patch = saved.ErasePatches.Single();
        Assert.Equal(("txt-T001", W, H), (patch.Id, patch.BaseW, patch.BaseH));
        Assert.True(File.Exists(LayerPath(a)));
        Assert.True(File.Exists(PatchPath(a)));
        Assert.False(File.Exists(SfxSidecar.JsonPathFor(a.OutPath)));   // 효과음 기록이 없던 쪽은 안 지음
        // 결과물 — 가운데는 그림, 그림 밖의 원문 획은 지워짐
        Assert.Equal(17, Blue(a.OutPath, 100, 75));
        Assert.Equal(255, Blue(a.OutPath, 48, 60));
        Assert.True(ran.Images.Disposed);
        Assert.Equal(["제목·글을 번역하는 중이다냥 (1/1)", "제목·글을 그리는 중이다냥 (1/1)"], ran.Status);
    }

    [Fact]
    public async Task Run_TwoSessionsOnly()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);

        var ran = await Run(t, [a, b]);

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 1), (ran.Texts.Starts, ran.Images.Starts));
        Assert.True(ran.Images.AfterTranslator);   // 번역기를 놓은 뒤에 그림 도구를 엶 (Codex 문은 한 번에 하나)
        Assert.Equal([a.Source, b.Source], ran.Texts.Calls.Select(c => c.Page.ImagePath));
        Assert.Equal((2, 2), (ran.Images.Draws.Count, ran.Images.Erases.Count));
        Assert.Equal(["제목·글을 번역하는 중이다냥 (1/2)", "제목·글을 번역하는 중이다냥 (2/2)", "제목·글을 그리는 중이다냥 (1/2)", "제목·글을 그리는 중이다냥 (2/2)"], ran.Status);
        Assert.Single(Record(b).Blocks);
    }

    // ── 실패와 멈춤 ──

    [Fact]
    public async Task Run_DrawFails_NothingWrittenButRefused()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var json = TextSidecar.JsonPathFor(a.OutPath);
        var before = Snapshot(t.Root);
        var images = new FakeImages { DrawFails = _ => new SfxImageRefusedException("그림 도구가 거절했다", false) };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Single(images.Erases);   // 지우기가 먼저 — 그림이 안 되면 지운 조각은 버림
        var saved = Record(a);
        Assert.Empty(saved.Blocks);
        Assert.Empty(saved.ResolvedRegions);
        Assert.Empty(saved.ErasePatches);
        var refusal = saved.Refused.Single();
        Assert.Equal((TitleBox, "그림 도구가 거절했다"), (refusal.Box, refusal.Reason));
        Assert.Equal(Without(before, t, json), Without(Snapshot(t.Root), t, json));   // 기록 말고는 그대로
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: ChatGPT가 그림을 내지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_DrawAnswerUnusable_RefusedWithThePlainReason()
    {
        // 받은 그림을 쓸 수 없는 그림 걸음의 실패(까닭 없는 효과음 글)는 경고에 글 길의 까닭으로 — 기록에는 원래 글
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { DrawFails = _ => new SfxDrawException("효과음 그림의 단색 바탕을 못 찾았다냥.") };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal("효과음 그림의 단색 바탕을 못 찾았다냥.", Record(a).Refused.Single().Reason);
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 받은 그림을 쓸 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_EraseFails_NothingWrittenButRefused()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var json = TextSidecar.JsonPathFor(a.OutPath);
        var before = Snapshot(t.Root);
        var images = new FakeImages { Erased = (crop, _) => crop };   // 받은 그림이 그대로 — 안 지워짐

        var ran = await Run(t, [a], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(images.Draws);   // 못 지우면 나누기·그림 요청을 안 씀
        Assert.False(File.Exists(LayerPath(a)));
        var saved = Record(a);
        Assert.Empty(saved.Blocks);
        // 글자 자리를 둔 제목은 맞춤을 확인해야 붙임 — 바뀐 자리가 없는 답은 확인할 경계가 없어 못 맞춤
        Assert.Equal((TitleBox, "생성된 배경을 작업 영역에 맞춰도 원본 경계가 맞지 않아 보류했다냥."), (saved.Refused.Single().Box, saved.Refused.Single().Reason));
        Assert.Equal(Without(before, t, json), Without(Snapshot(t.Root), t, json));
    }

    [Fact]
    public async Task Run_EraseAnswerThatCannotBeFitted_RefusedWithThatReason()
    {
        // 지우기 답의 꼴이 다르고 어느 틀로도 원본 둘레에 안 맞으면 거절로 남기고 경고에 그 까닭을 적음
        using var t = new TempDir();
        var a = Page(t, 0);
        var json = TextSidecar.JsonPathFor(a.OutPath);
        var before = Snapshot(t.Root);
        var images = new FakeImages
        {
            Erased = (crop, _) =>
            {
                using var c = Cv2.ImDecode(crop, ImreadModes.Color);
                using var blank = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(128));
                Cv2.ImEncode(".png", blank, out var png);
                return png;
            },
        };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.False(File.Exists(LayerPath(a)));
        var saved = Record(a);
        Assert.Empty(saved.Blocks);
        Assert.Equal((TitleBox, "생성된 배경을 작업 영역에 맞춰도 원본 경계가 맞지 않아 보류했다냥."), (saved.Refused.Single().Box, saved.Refused.Single().Reason));
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
        Assert.Equal(Without(before, t, json), Without(Snapshot(t.Root), t, json));
    }

    // ── 맞지 않아도 넣기 (사용자 요청, 기본 끔) ──

    /// <summary>꼴이 다르고 어느 틀로도 안 맞는 지우기 답 — 조각보다 넓은 회색 판</summary>
    private static FakeImages Unfittable() => new()
    {
        Erased = (crop, _) =>
        {
            using var c = Cv2.ImDecode(crop, ImreadModes.Color);
            using var blank = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(128));
            Cv2.ImEncode(".png", blank, out var png);
            return png;
        },
    };

    /// <summary>보낸 조각의 바꿔도 되는 자리를 희게 지우고 어둡게 해 조각보다 넓은 같은 밝기 판 가운데에 둔 지우기 답 — 꼴이 달라 어느 틀로도 안 맞고 어둡게 한 만큼 맞춘 뒤 둘레 오차가 큼</summary>
    private static FakeImages Dimmed(int by) => new()
    {
        Erased = (crop, mask) =>
        {
            using var c = Cv2.ImDecode(crop, ImreadModes.Color);
            using var m = Cv2.ImDecode(mask, ImreadModes.Grayscale);
            c.SetTo(Scalar.All(255), m);
            Cv2.Subtract(c, Scalar.All(by), c);
            using var board = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(255 - by));
            using (var at = new Mat(board, new Rect(30, 0, c.Width, c.Height))) c.CopyTo(at);
            Cv2.ImEncode(".png", board, out var png);
            return png;
        },
    };

    /// <summary>얇은 줄 상자 하나의 제목 — 줄 끝을 늘려도 글자 자리가 지울 네모 안이라 조각에 보이는 둘레가 없음</summary>
    private static SfxPageRef ThinHint(TempDir t) =>
        Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = [new TextRegionHint(new SfxBox(200, 200, 600, 25), "タイトル")] }] });

    /// <summary>무늬 쪽의 제목 — 줄 상자의 글자 자리가 2:3·3:2 조각을 다 덮어 조각 안에 가린 픽셀이 없음 (줄 상자는 일부러 제목 상자 위아래로 삐져나옴 — 글자 자리는 읽는 방향만 상자에 맞추고 위아래는 줄 상자를 따름)</summary>
    private static SfxPageRef TexturedTitle(TempDir t) =>
        Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = [new TextRegionHint(new SfxBox(110, 30, 780, 440), "タイトル")] }] },
            paint: m =>
            {
                using var clean = SfxEraseAlignTests.Clean();
                clean.CopyTo(m);
                m.Rectangle(Strokes, Scalar.All(15), -1);
            });

    /// <summary>글 없는 무늬 쪽을 오른쪽으로 밀어 제목 지우기 조각 자리에서 자른 답</summary>
    private static FakeImages ShiftedErase() => new()
    {
        Erased = (_, _) =>
        {
            using var clean = SfxEraseAlignTests.Clean();
            using var padded = new Mat();
            Cv2.CopyMakeBorder(clean, padded, 0, 0, 30, 30, BorderTypes.Replicate);
            using var cut = new Mat(padded, TitleCrop);
            Cv2.ImEncode(".png", cut, out var png);
            return png;
        },
    };

    [Theory]
    [InlineData(false, 40, 0, 1, "00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData(true, 40, 1, 0, "00.png: 제목 「タイトル」 — 원본과 잘 맞지 않지만 넣었다냥 — 글자 둘레에 이음새가 보일 수 있다냥.")]
    [InlineData(true, 70, 0, 1, "00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    public async Task Run_ZoneTitleThatDoesNotFit_PlacedWithASeamWarningOnlyWhenAskedAndNearEnough(bool place, int dim, int done, int refused, string warning)
    {
        // 글자 자리가 있는 제목의 못 맞춤: 끄면 거절로 남기고, 켜면 가장 덜 틀린 틀로 넣고 오차가 뚜렷하면 이음새를 알림 — 그 틀도 둘레 오차가 한도를 넘으면 끈 것과 같은 거절
        using var t = new TempDir();
        var a = Page(t, 0);

        var ran = await Run(t, [a], images: Dimmed(dim), options: new TextRunOptions(true, true, PlaceUnfitted: place));

        Assert.Equal((done, refused, 0, false, null), Counts(ran.Outcome));
        Assert.Equal([warning], ran.Outcome.Warnings);
        Assert.Equal(done == 1, File.Exists(PatchPath(a)));
    }

    /// <summary>이음새 경고 글 (쪽 이름과 종류·읽은 글이 든 꼴)</summary>
    private const string SeamWarning = "00.png: 제목 「タイトル」 — 원본과 잘 맞지 않지만 넣었다냥 — 글자 둘레에 이음새가 보일 수 있다냥.";

    [Theory]
    [InlineData(10, false)]
    [InlineData(20, false)]
    [InlineData(25, false)]
    [InlineData(26, true)]
    [InlineData(40, true)]
    public async Task Run_ZoneTitlePlacedUnfitted_SeamWarningOnlyWhenTheMisfitIsClear(int dim, bool warns)
    {
        // 어둡게 한 만큼이 둘레 오차 — 맞는 답(첫 줄)은 안 알리고 맞지 않아도 넣은 답은 알림 한도를 넘을 때만 알림 (한도 바로 밑·위)
        using var t = new TempDir();
        var a = Page(t, 0);

        var ran = await Run(t, [a], images: Dimmed(dim), options: new TextRunOptions(true, true, PlaceUnfitted: true));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.True(File.Exists(PatchPath(a)));
        string[] want = warns ? [SeamWarning] : [];
        Assert.Equal(want, ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_ZoneTitleWithNothingAroundToCompare_RefusedEvenWhenAsked()
    {
        // 조각에 보이는 둘레가 없는 글자 자리 제목은 맞춘 뒤 둘레 오차를 못 재 한도를 넘는 셈 — 넣기를 켜도 끈 것과 같은 못 맞춤 거절
        using var t = new TempDir();
        var a = ThinHint(t);

        var ran = await Run(t, [a], images: Unfittable(), options: new TextRunOptions(true, true, PlaceUnfitted: true));

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
        Assert.False(File.Exists(PatchPath(a)));
    }

    [Theory]
    [InlineData(false, 0, 1, "00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData(true, 1, 0, "00.png: 제목 「タイトル」 — 원본과 잘 맞지 않지만 넣었다냥 — 글자 둘레에 이음새가 보일 수 있다냥.")]
    public async Task Run_ZoneTitleMisaligned_PlacedWithASeamWarningOnlyWhenAsked(bool place, int done, int refused, string warning)
    {
        // 조각 안에 가린 픽셀이 없는 글자 자리 제목에 많이 밀린 답: 끄면 어긋남으로 거절, 켜면 넣고 이음새를 알림
        using var t = new TempDir();
        var a = TexturedTitle(t);

        var ran = await Run(t, [a], images: ShiftedErase(), options: new TextRunOptions(true, true, PlaceUnfitted: place));

        using (var sent = Cv2.ImDecode(ran.Images.Erases.Single().Crop, ImreadModes.Color)) Assert.Equal(TitleCrop.Size, sent.Size());
        Assert.Equal((done, refused, 0, false, null), Counts(ran.Outcome));
        Assert.Equal([warning], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_ZoneTitleThatFits_SamePatchWithPlaceUnfittedOn()
    {
        // 맞는 답은 넣기를 켜도 그대로 — 이음새 경고 없이 끈 실행과 같은 지운 조각
        using var t = new TempDir();
        var off = Page(t, 0);
        var on = Page(t, 1);

        var ranOff = await Run(t, [off]);
        var ranOn = await Run(t, [on], options: new TextRunOptions(true, true, PlaceUnfitted: true));

        Assert.Equal((1, 0, 0, false, null), Counts(ranOff.Outcome));
        Assert.Equal((1, 0, 0, false, null), Counts(ranOn.Outcome));
        Assert.Empty(ranOn.Outcome.Warnings);
        Assert.Equal(Sha(PatchPath(off)), Sha(PatchPath(on)));
    }

    [Theory]
    [InlineData("noHints", false, 0, 1, "00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("noHints", true, 1, 0, SeamWarning)]
    [InlineData("moved", false, 0, 1, "00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("moved", true, 1, 0, SeamWarning)]
    public async Task Run_WholeBoxZoneTitleThatDoesNotFit_FollowsThePlacingChoice(string kind, bool place, int done, int refused, string warning)
    {
        // 줄 상자 없는 제목도 보낸 상자가 글자 자리라 넣기 선택을 따름 — 끄면 설정을 알리며 거절, 켜면 넣고 이음새를 알림
        using var t = new TempDir();
        var a = Page(t, 0, NoLines(kind));

        var ran = await Run(t, [a], images: Dimmed(40), options: new TextRunOptions(true, true, PlaceUnfitted: place));

        Assert.Equal((done, refused, 0, false, null), Counts(ran.Outcome));
        Assert.Equal([warning], ran.Outcome.Warnings);
        Assert.Equal(done == 1, File.Exists(PatchPath(a)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_NoLetteringZone_PlaceUnfittedChangesNothing(bool place)
    {
        // 그림 속 글은 글자 자리가 없어 넣기 선택을 안 봄 — 같은 답이 그대로 못 맞춤으로 거절되고, 설정을 켜도 안 넣으니 설정 안내도 없음
        using var t = new TempDir();
        const string shown = "그림 속 글";
        var a = Page(t, 0, NoLines("art"));

        var ran = await Run(t, [a], images: Unfittable(), options: new TextRunOptions(true, true, PlaceUnfitted: place));

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal([$"00.png: {shown} 「タイトル」 — 원문 그대로 뒀다냥: 지운 바탕이 원본과 안 맞아 넣지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
        Assert.Equal("생성된 배경을 작업 영역에 맞춰도 원본 경계가 맞지 않아 보류했다냥.", Record(a).Refused.Single().Reason);   // 기록에는 원래 까닭
        Assert.False(File.Exists(PatchPath(a)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Options_FromSettings_CarryTheTitlePlaceUnfittedChoice(bool place)
    {
        // 실제 실행의 선택은 설정에서 지음 — 맞지 않아도 넣기는 설정 값, 나머지는 넘긴 그대로
        var masks = new Dictionary<string, SfxApprovedMask>();

        var o = TextRunOptions.From(new AppSettings { TitlePlaceUnfitted = place }, image: false, eraseSource: true, masks);

        Assert.Equal((false, true, place), (o.Image, o.EraseSource, o.PlaceUnfitted));
        Assert.Same(masks, o.Masks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Options_FromSettings_CarryTheTitleReadbackChoice(bool read)
    {
        // 그린 글자 수 확인도 설정 값 — 손으로 지은 선택은 켬이 기본
        var o = TextRunOptions.From(new AppSettings { TitleReadback = read }, image: true, eraseSource: true, null);

        Assert.Equal(read, o.ReadBack);
        Assert.True(new TextRunOptions(true, true).ReadBack);
    }

    [Fact]
    public async Task Run_ReadBackTurnedOff_PlacedWithoutReading()
    {
        // 확인을 끈 실행은 그린 그림을 다시 읽히지 않고 그대로 넣음 (경고도 없음)
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { Readback = _ => FakeImages.Read("T001", "제목목") };

        var ran = await Run(t, [a], options: new TextRunOptions(true, true, ReadBack: false), images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 0), (images.Draws.Count, images.Readbacks.Count));
        Assert.Empty(ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_TooLongToErase_RefusedBeforeAnyRequest()
    {
        // 그림 + Codex 지우기에서 너무 길쭉해 못 지울 상자는 번역을 묻기 전에 거절로 남김 (지우기 걸음과 같은 판정 — 요청을 쓴 뒤에 알지 않게) — 그림 속 글은 기본 규칙(2:1 안)이라 이 띠가 길쭉함
        using var t = new TempDir();
        var strip = new SfxBox(0, 0, 1000, 20);
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", TextKind.Art, strip, "タイトル", Auto: true, TitlePage: true)] });

        var ran = await Run(t, [a]);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        var refusal = Record(a).Refused.Single();
        Assert.Equal((strip, "너무 길쭉해 Codex로 못 지웠다냥."), (refusal.Box, refusal.Reason));
        Assert.Equal(["00.png: 그림 속 글 「タイトル」 — 원문 그대로 뒀다냥: 상자가 너무 길쭉해 지울 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_NoRoomToErase_RefusedBeforeAnyRequest()
    {
        // 가림이 지울 자리를 다 덮어 지울 자리가 없는 상자도 번역을 묻기 전에 거절로 남김
        using var t = new TempDir();
        var a = Page(t, 0);
        var s = Settings(t);
        s.SfxSendMask = true;
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(0, 0), new SfxMaskPoint(W, H)])];
        var masks = new Dictionary<string, SfxApprovedMask> { [a.Source] = new(SfxMaskStore.Fingerprint(a.Source), strokes) };

        var ran = await Run(t, [a], [Window(a)], new TextRunOptions(true, true, masks), settings: s);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Equal("지울 수 있는 자리가 없다냥.", Record(a).Refused.Single().Reason);
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 가림·다른 결과를 빼면 지울 자리가 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
    }

    /// <summary>쪽 가운데의 세로 상자</summary>
    private static readonly SfxBox TallBox = new(400, 100, 100, 600);

    [Theory]
    [InlineData(TextKind.Title, 155, 232)]
    [InlineData(TextKind.Art, 116, 232)]
    public async Task Run_TallBox_TitleErasesIn2x3_ArtKeepsTheDefaultCrop(string kind, int w, int h)
    {
        // 제목 지우기는 그림 모델이 제 꼴로 내는 2:3 조각을 보내고, 그림 속 글은 기본 규칙(2:1 안)대로
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", kind, TallBox, "タイトル", Auto: true, TitlePage: true)] },
            paint: m => m.Rectangle(new Rect(84, 80, 12, 100), Scalar.All(Ink), -1));

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        using var sent = Cv2.ImDecode(ran.Images.Erases.Single().Crop, ImreadModes.Color);
        Assert.Equal((w, h), (sent.Width, sent.Height));
    }

    [Fact]
    public async Task Run_TallTitleAtThePageEdge_FitsOnceShifted_NotRefusedBeforehand()
    {
        // 쪽 오른쪽 끝의 세로 제목 — 기본 규칙은 쪽 끝에 막혀 3:1을 넘지만, 2:3 조각은 왼쪽으로 더 넓혀 맞으니 미리 거르기도 거절하지 않음
        using var t = new TempDir();
        var column = new SfxBox(900, 100, 100, 800);
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", TextKind.Title, column, "タイトル", Auto: true, TitlePage: true)] },
            paint: m => m.Rectangle(new Rect(184, 60, 12, 160), Scalar.All(Ink), -1));

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(Record(a).Refused);
        using var sent = Cv2.ImDecode(ran.Images.Erases.Single().Crop, ImreadModes.Color);
        Assert.Equal((195, 292), (sent.Width, sent.Height));
    }

    // ── 제목은 글자 자리만 지우기로 보냄 ──

    /// <summary>제목 획 가운데 줄 상자 안의 점 — 글자 자리 안</summary>
    private static readonly Point InZone = new(100, 60);
    /// <summary>제목 획 가운데 줄 상자의 여백 밖인 점 — 지울 네모 안이지만 글자 자리 밖</summary>
    private static readonly Point AboveZone = new(100, 44);
    /// <summary>지울 네모 안이지만 글자 자리 아래인 빈 점</summary>
    private static readonly Point BelowZone = new(100, 110);
    /// <summary>제목 상자를 지울 때 보내는 조각의 쪽 자리 — 줄 상자가 있어도 2:3·3:2</summary>
    private static readonly Rect TitleCrop = new(0, 4, 200, 142);

    /// <summary>줄 상자가 있는 제목의 지우기 그림(조각 크기)에서 쪽 픽셀 p의 파랑 값</summary>
    private static byte At(byte[] png, Point p) => Blue(png, p.X - TitleCrop.X, p.Y - TitleCrop.Y);

    [Fact]
    public async Task Run_TitleWithHints_SendsOnlyTheLetteringZoneToErase()
    {
        // 제목 지우기는 줄 상자로 지은 글자 자리 밖을 보내는 조각에서 흰색으로 가리고 바꿀 자리에서도 뺌 — 글자 자리 안은 원고 그대로
        using var t = new TempDir();
        var a = Page(t, 0);

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        var erase = ran.Images.Erases.Single();
        Assert.Equal((255, Ink), (At(erase.Crop, AboveZone), At(erase.Crop, InZone)));
        Assert.Equal((0, 0, 255), (At(erase.Mask, AboveZone), At(erase.Mask, BelowZone), At(erase.Mask, InZone)));
    }

    [Fact]
    public async Task Run_TitleWithHints_UserMaskJoinsTheZone()
    {
        // 사용자 가림은 글자 자리 안에서도 가림 — 두 가림을 합쳐 보냄
        using var t = new TempDir();
        var a = Page(t, 0);
        var s = Settings(t);
        s.SfxSendMask = true;
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(100, 55), new SfxMaskPoint(120, 65)])];
        var masks = new Dictionary<string, SfxApprovedMask> { [a.Source] = new(SfxMaskStore.Fingerprint(a.Source), strokes) };
        var masked = new Point(110, 60);   // 글자 자리 안의 사용자 가림
        var stroke = new Point(60, 60);   // 글자 자리 안의 가리지 않은 획

        var ran = await Run(t, [a], options: new TextRunOptions(true, true, masks), settings: s);

        Assert.Equal(1, ran.Outcome.Done);
        var erase = ran.Images.Erases.Single();
        Assert.Equal((255, 255, Ink), (At(erase.Crop, masked), At(erase.Crop, AboveZone), At(erase.Crop, stroke)));
        Assert.Equal((0, 0, 255), (At(erase.Mask, masked), At(erase.Mask, AboveZone), At(erase.Mask, stroke)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // 지울 네모 밖의 사용자 가림이 있어도 합친 가림으로 봄
    public async Task Run_TitleZoneMissesTheEraseWindow_RefusedBeforeAnyRequest(bool userMask)
    {
        // 글자 자리가 지울 네모에 하나도 안 닿으면 미리 거르기도 지우기와 같은 가림으로 봐 번역을 묻기 전에 거절로 남김
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = [new TextRegionHint(new SfxBox(100, 800, 200, 50), "タイトル")] }] });
        var s = Settings(t);
        s.SfxSendMask = userMask;
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(150, 250), new SfxMaskPoint(170, 270)])];
        var masks = userMask ? new Dictionary<string, SfxApprovedMask> { [a.Source] = new(SfxMaskStore.Fingerprint(a.Source), strokes) } : null;

        var ran = await Run(t, [a], options: new TextRunOptions(true, true, masks), settings: s);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Equal("지울 수 있는 자리가 없다냥.", Record(a).Refused.Single().Reason);
    }


    /// <summary>글 기록을 줄 상자 없는 제목 꼴로 고침 (힌트 없음·빈 힌트 목록·고친 상자·손 상자), 그림 속 글은 art</summary>
    /// <param name="box">제목 상자, 없으면 TitleBox</param>
    private static Func<TextSidecar, TextSidecar> NoLines(string kind, SfxBox? box = null) => kind switch
    {
        "art" => r => r with { Regions = [r.Regions[0] with { Kind = TextKind.Art }] },
        "noHints" => r => r with { Regions = [r.Regions[0] with { Box = box ?? TitleBox, Hints = null }] },
        "emptyHints" => r => r with { Regions = [r.Regions[0] with { Box = box ?? TitleBox, Hints = [] }] },
        "moved" => r => r with { RegionOverrides = [new SfxRegionOverride("T001", box ?? TitleBox, DateTime.UnixEpoch)] },
        _ => r => r with { Regions = [], ManualRegions = [r.Regions[0] with { Id = "TM001", Box = box ?? TitleBox, Auto = false }] },
    };

    [Theory]
    [InlineData("noHints")]
    [InlineData("emptyHints")]
    [InlineData("moved")]
    [InlineData("manual")]
    public async Task Run_TitleWithoutLineHints_SendsOnlyItsBoxToErase(string kind)
    {
        // 줄 상자가 없는 제목(힌트 없음·고친 상자·손 상자)은 보낸 상자를 글자 자리로 — 그 밖의 그림은 흰색으로 가려 보냄
        using var t = new TempDir();
        // 회색 쪽 (600×900)의 세로 제목 상자 — 쪽 픽셀 (240,90)–(360,720)
        var tall = new SfxBox(400, 100, 200, 700);
        var a = Page(t, 0, NoLines(kind, tall), paint: img => img.SetTo(Scalar.All(200)), size: new Size(600, 900));
        IReadOnlyList<TextSend>? sends = kind == "manual" ? [new TextSend(a, "TM001", TextKind.Title, tall, null, false, false)] : null;

        var ran = await Run(t, [a], sends);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        using var sent = Cv2.ImDecode(ran.Images.Erases.Single().Crop, ImreadModes.Grayscale);
        using var shown = new Mat();
        Cv2.InRange(sent, new Scalar(200), new Scalar(200), shown);
        int visible = Cv2.CountNonZero(shown);
        // 보이는 그림은 상자와 그 둘레 여백(32px)까지, 나머지는 흰색 — 2:3 조각의 절반 넘게 가려짐
        Assert.InRange(visible, 120 * 630, (120 + 2 * 32) * (630 + 2 * 32));
        Assert.True(visible < sent.Width * sent.Height / 2, $"visible {visible} of {sent.Width}x{sent.Height}");
    }

    [Fact]
    public async Task Run_ArtText_ErasesTheWholeWindowAsBefore()
    {
        // 그림 속 글은 지울 네모를 통째로 원고 그대로 보냄 (상자 밖 그림도 보임)
        using var t = new TempDir();
        var a = Page(t, 0, NoLines("art"));

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        var erase = ran.Images.Erases.Single();
        using var sent = Cv2.ImDecode(erase.Crop, ImreadModes.Color);
        using var source = ImgIo.Read(a.Source, ImreadModes.Color);
        using var crop = new Mat(source, TitleCrop);
        Assert.Equal(0.0, Cv2.Norm(sent, crop, NormTypes.INF));
        using var mask = Cv2.ImDecode(erase.Mask, ImreadModes.Grayscale);
        Assert.Equal(164 * 94, Cv2.CountNonZero(mask));   // 지울 네모 전체
    }

    [Fact]
    public async Task Run_TitleWithHints_DrawRequestSameAsWithoutHints()
    {
        // 그리기는 글자 자리와 상관없이 같게 보냄 — 참고 조각·바탕 채널이 같음 (지우기만 다르게)
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1, r => r with { Regions = [r.Regions[0] with { Hints = null }] });

        var ran = await Run(t, [a, b]);

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        var (zoned, plain) = (ran.Images.Draws[0], ran.Images.Draws[1]);
        Assert.Equal(plain.Prompt, zoned.Prompt);
        Assert.Equal(plain.Png, zoned.Png);
        Assert.NotEqual(ran.Images.Erases[1].Mask, ran.Images.Erases[0].Mask);
    }

    [Fact]
    public async Task Run_TitleWithUnboxedInk_ShowsARingAroundTheBoxToCompare()
    {
        // 상자 없는 글자 덩어리(빈 글 힌트)가 낀 제목은 상자 둘레의 띠도 보이게 보냄 (견줄 둘레 — 바꿀 자리는 아님), 상자 안의 글자 자리 밖은 그대로 가림. 글 있는 힌트뿐이면 띠도 가림
        // 답은 덩어리의 글자까지 읽은 것 (제목 줄만 읽은 답이면 덩어리를 빼고 보냄 — 아래 '줄에 안 이어지는 덩어리' 시험)
        using var t = new TempDir();
        var inRing = new Point(100, 15);   // 제목 상자 위쪽 띠 안 (줄 상자의 글자 자리 밖)
        Action<Mat> paint = img =>
        {
            img.Rectangle(new Rect(inRing.X - 2, inRing.Y - 2, 6, 6), Scalar.All(128), -1);
            img.Rectangle(new Rect(BelowZone.X - 2, BelowZone.Y - 2, 6, 6), Scalar.All(128), -1);
        };
        var ink = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = [.. r.Regions[0].Hints!, new TextRegionHint(new SfxBox(200, 400.0 / 3, 100, 50), "")] }] }, paint: paint);
        var plain = Page(t, 1, paint: paint);

        var ran = await Run(t, [ink, plain], texts: Reads(_ => "タイトル副題"));

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        var (ringed, masked) = (ran.Images.Erases[0], ran.Images.Erases[1]);
        Assert.Equal((128, 255), (At(ringed.Crop, inRing), At(masked.Crop, inRing)));
        Assert.Equal((255, 255), (At(ringed.Crop, BelowZone), At(masked.Crop, BelowZone)));
        Assert.Equal((0, 0), (At(ringed.Mask, inRing), At(ringed.Mask, BelowZone)));
    }

    // ── ChatGPT가 번역하지 않은 줄은 지우지도 덮지도 않음 ──

    /// <summary>제목 줄(획 자리 — 쪽 픽셀 (40,40,120,30))과 그 아래 부제 줄((40,105,120,15)) — 한 줄로 안 이어지게 띄움</summary>
    private static readonly SfxBox LineA = new(200, 400.0 / 3, 600, 100), LineB = new(200, 350, 600, 50);
    /// <summary>부제 줄의 획 (쪽 픽셀)</summary>
    private static readonly Rect SubInk = new(60, 108, 80, 9);

    /// <summary>제목 줄과 부제 줄을 줄 상자로 둔 쪽</summary>
    private static SfxPageRef TwoLines(TempDir t, int index, bool auto = true, TextBlockInfo[]? blocks = null) => Page(t, index,
        r => r with { Regions = [r.Regions[0] with { Auto = auto, Hints = [new TextRegionHint(LineA, "タイトル"), new TextRegionHint(LineB, "ふくだい")] }] },
        blocks: blocks, paint: img => img.Rectangle(SubInk, Scalar.All(Ink), -1));

    /// <summary>입력: 답의 원문 / 반환: 그 원문을 읽었다고 답하는 번역 대역</summary>
    private static FakeTexts Reads(Func<SfxCodexPage, string> source) =>
        new() { Answer = (page, x) => new([(x.RegionId, FakeTexts.Item() with { Source = source(page) })], [], []) };

    /// <summary>그림에서 획(짙은 회색) 픽셀 수</summary>
    private static int InkPixels(byte[] png)
    {
        using var m = Cv2.ImDecode(png, ImreadModes.Grayscale);
        using var dark = new Mat();
        Cv2.Threshold(m, dark, Ink + 10, 255, ThresholdTypes.BinaryInv);
        return Cv2.CountNonZero(dark);
    }

    [Fact]
    public async Task Run_TitlePartlyTranslated_ErasesOnlyTheTranslatedLine()
    {
        // ChatGPT가 큰 글자만 번역함 — 부제 줄은 보내는 조각에서 가리고 원문으로 남김, 두 줄 다 번역한 답은 둘 다 지움
        using var t = new TempDir();
        var (a, b) = (TwoLines(t, 0), TwoLines(t, 1));

        var ran = await Run(t, [a, b], texts: Reads(page => page.PageIndex == 0 ? "タイトル" : "タイトルふくだい"));

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        var (part, whole) = (ran.Images.Erases[0], ran.Images.Erases[1]);
        Assert.Equal(Strokes.Width * Strokes.Height, InkPixels(part.Crop));
        Assert.Equal(Strokes.Width * Strokes.Height + SubInk.Width * SubInk.Height, InkPixels(whole.Crop));
        // 지우기 조각도 번역된 줄의 상자로 자름 (보낸 상자 전체보다 작음)
        using (Mat partCrop = Cv2.ImDecode(part.Crop, ImreadModes.Color), wholeCrop = Cv2.ImDecode(whole.Crop, ImreadModes.Color))
            Assert.True(partCrop.Height < wholeCrop.Height, $"{partCrop.Size()} vs {wholeCrop.Size()}");
        // 결과물: 부제 획은 일부만 번역된 쪽에만 남음
        Assert.Equal((Ink, 255), (Blue(a.OutPath, 65, 115), Blue(b.OutPath, 65, 115)));
        // 일부만 넣었다고 따로 알리지 않음 (사용자 결정 — 그냥 원문으로 둠)
        Assert.DoesNotContain(ran.Outcome.Warnings, w => w.Contains("원문 그대로"));
        // 기록의 보낸 상자는 후보 상자 그대로 (끝난 자리·다음 고르기가 전과 같게)
        Assert.Equal([TitleBox, TitleBox], new[] { a, b }.Select(p => Record(p).Blocks.Single().SourceBox));
    }

    [Fact]
    public async Task Run_TitleWithUnboxedInkApart_NotInTheAnswer_IsLeftAsItIs()
    {
        // 제목 줄만 읽은 답 — 줄에 안 이어지는 상자 없는 덩어리(아랫줄 부제)는 조각에서 가리고 원문으로 남김, 답이 그 글자도 읽었으면 전처럼 둘 다 지움
        using var t = new TempDir();
        SfxPageRef InkBelow(int index) => Page(t, index,
            r => r with { Regions = [r.Regions[0] with { Hints = [new TextRegionHint(LineA, "タイトル"), new TextRegionHint(LineB, "")] }] },
            paint: img => img.Rectangle(SubInk, Scalar.All(Ink), -1));
        var (a, b) = (InkBelow(0), InkBelow(1));

        var ran = await Run(t, [a, b], texts: Reads(page => page.PageIndex == 0 ? "タイトル" : "タイトルふくだいです"));

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        var (part, whole) = (ran.Images.Erases[0], ran.Images.Erases[1]);
        Assert.Equal(Strokes.Width * Strokes.Height, InkPixels(part.Crop));
        Assert.Equal(Strokes.Width * Strokes.Height + SubInk.Width * SubInk.Height, InkPixels(whole.Crop));
        // 결과물: 부제 획은 제목 줄만 읽은 쪽에만 남음
        Assert.Equal((Ink, 255), (Blue(a.OutPath, 65, 115), Blue(b.OutPath, 65, 115)));
    }

    [Fact]
    public async Task Run_TitlePartlyTranslated_UnreadBoxOverTheReadLine_DoesNotKeepItsLetters()
    {
        // 안 번역된 힌트 상자(무늬를 읽은 넓은 상자)가 번역된 줄에 걸쳐 있어도 그 줄의 글자는 지움 — 원문으로 남길 자리에서 번역된 줄의 상자는 뺌
        using var t = new TempDir();
        var wide = new TextRegionHint(new SfxBox(100, 100, 250, 250.0 / 3), "かきくけこ");   // 쪽 픽셀 (20,30,50,25) — 제목 줄의 왼쪽 위에 걸침
        // 넓은 상자에만 든 획 — 지울 네모(제목 줄 +2px) 안이지만 안 번역된 글
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = [new TextRegionHint(LineA, "タイトル"), wide] }] },
            paint: img => img.Rectangle(new Rect(44, 38, 22, 2), Scalar.All(Ink), -1));

        var ran = await Run(t, [a], texts: Reads(_ => "タイトル"));

        Assert.Equal(1, ran.Outcome.Done);
        // 두 상자가 겹친 자리의 획은 지워지고 (그린 글자 자리 밖), 넓은 상자에만 든 획은 원문으로 남음
        Assert.Equal((255, Ink), (Blue(a.OutPath, 50, 48), Blue(a.OutPath, 50, 38)));
    }

    [Fact]
    public async Task Run_FontTextPartlyTranslated_PlacesTheTextOnTheTranslatedLineOnly()
    {
        // 글꼴 글로 넣을 때도 일부만 번역된 제목의 글은 번역된 줄의 상자에 — 보낸 상자 전체에 쓰면 원문으로 남긴 줄을 덮음. 내장 지우기도 그 줄만
        using var t = new TempDir();
        var a = TwoLines(t, 0);

        var ran = await Run(t, [a], options: new TextRunOptions(false, true), texts: Reads(_ => "タイトル"), eraser: new FakeEraser(Strokes, SubInk));

        Assert.Equal(1, ran.Outcome.Done);
        var block = Record(a).Blocks.Single();
        Assert.Equal((LineA.X, LineA.Y, LineA.W, LineA.H), (block.Box.X, block.Box.Y, block.Box.W, block.Box.H), new BoxNear());
        Assert.Equal(TitleBox, block.SourceBox);
        Assert.Equal(Ink, Blue(a.OutPath, 65, 115));
    }

    [Fact]
    public async Task Run_TitlePartlyTranslated_DrawsOnTheTranslatedLineOnly()
    {
        // 그림도 번역된 줄의 상자로 청함 — 보낸 상자 전체에 그리면 원문으로 남긴 줄을 덮음
        using var t = new TempDir();
        var a = TwoLines(t, 0);

        var ran = await Run(t, [a], texts: Reads(_ => "タイトル"));

        Assert.Equal(1, ran.Outcome.Done);
        var box = Record(a).Blocks.Single().Box;
        var lettered = Lettered(LineA);
        Assert.Equal((lettered.X, lettered.Y, lettered.W, lettered.H), (box.X, box.Y, box.W, box.H), new BoxNear());
    }

    [Fact]
    public async Task Run_TitlePartlyTranslated_DismissesOnlySfxUnderTheTranslatedLine()
    {
        // 겹친 효과음 후보도 번역된 줄의 상자로 봄 — 원문으로 남는 줄 위의 후보는 그대로 둠
        using var t = new TempDir();
        var a = TwoLines(t, 0);
        SfxSidecar.Write(a.OutPath, SfxSidecar.For(a.Source) with
        {
            Regions = [new SfxRegion("FX001", new SfxBox(250, 150, 200, 60), 0.9), new SfxRegion("FX002", new SfxBox(250, 355, 200, 40), 0.9)],
        });

        var ran = await Run(t, [a], texts: Reads(_ => "タイトル"));

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal(["FX001"], SfxSidecar.Load(a.OutPath, a.Source)!.DismissedRegionIds);
    }

    [Fact]
    public async Task Run_RedoPartlyTranslated_KeepsAGoneHiddenDialogueOnlyUnderTheTranslatedLine()
    {
        // 다시 보낸 제목이 일부만 번역되면 식자 정보에서 사라진 옛 숨김도 번역된 줄이 덮을 때만 남김 — 원문으로 남는 줄 위의 것은 버림
        using var t = new TempDir();
        var onSub = new TextBlockInfo(45, 104, 155, 119, "い", "대사2", 12, false, "#000000");
        var a = TwoLines(t, 0, auto: false, blocks: [onSub]);
        // 다 번역돼 부제 위의 대사를 숨김
        await Run(t, [a], sends: [new TextSend(a, "T001", TextKind.Title, TitleBox, "タイトル", Auto: false, Redo: false)], texts: Reads(_ => "タイトルふくだい"));
        Assert.Single(Record(a).HiddenDialogue);
        (LetterSidecar.Load(a.OutPath)! with { Blocks = [] }).Save(a.OutPath);   // 숨긴 대사가 식자 정보에서 사라짐

        var ran = await Run(t, [a], sends: [new TextSend(a, "T001", TextKind.Title, TitleBox, "タイトル", Auto: false, Redo: true)], texts: Reads(_ => "タイトル"));

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Empty(Record(a).HiddenDialogue);
    }

    [Fact]
    public async Task Run_TitlePartlyTranslated_DrawNotToldAboutBlankingOutsideTheTranslatedLine()
    {
        // 가림이 원문으로 남는 줄에만 걸리면 그림 지시문에 가림 문장을 안 넣음 — 그리는 조각(번역된 줄)에는 가린 자리가 없음
        using var t = new TempDir();
        var a = TwoLines(t, 0);
        var s = Settings(t);
        s.SfxSendMask = true;
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(60, 107), new SfxMaskPoint(140, 118)])];
        var masks = new Dictionary<string, SfxApprovedMask> { [a.Source] = new(SfxMaskStore.Fingerprint(a.Source), strokes) };

        var ran = await Run(t, [a], options: new TextRunOptions(true, true, masks), settings: s, texts: Reads(_ => "タイトル"));

        Assert.Equal(1, ran.Outcome.Done);
        Assert.DoesNotContain("User-excluded reference pixels have been blanked white.", ran.Images.Draws.Single().Prompt);
    }

    [Fact]
    public void Minus_CutsTheOverlapOut_LeavingTheFourSides()
    {
        // 겹친 자리의 위·아래 띠와 그 사이의 왼쪽·오른쪽 조각
        Assert.Equal([new Rect(0, 0, 10, 4), new Rect(0, 7, 10, 3), new Rect(0, 4, 3, 3), new Rect(5, 4, 5, 3)], TextSendRun.Minus(new Rect(0, 0, 10, 10), [new Rect(3, 4, 2, 3)]));
        // 안 겹치면 그대로, 다 덮이면 없음, 걸치면 남은 쪽만
        Assert.Equal([new Rect(0, 0, 10, 10)], TextSendRun.Minus(new Rect(0, 0, 10, 10), [new Rect(20, 20, 5, 5)]));
        Assert.Empty(TextSendRun.Minus(new Rect(0, 0, 10, 10), [new Rect(-1, -1, 12, 12)]));
        Assert.Equal([new Rect(0, 6, 10, 4), new Rect(6, 0, 4, 6)], TextSendRun.Minus(new Rect(0, 0, 10, 10), [new Rect(-5, -5, 11, 11)]));
        // 여럿은 차례로 뺌
        Assert.Equal([new Rect(0, 4, 10, 2)], TextSendRun.Minus(new Rect(0, 0, 10, 10), [new Rect(0, 0, 10, 4), new Rect(0, 6, 10, 4)]));
    }

    /// <summary>상자 값을 0.5 안에서 같게 봄 (픽셀 ↔ 0~1000 반올림)</summary>
    private sealed class BoxNear : IEqualityComparer<(double, double, double, double)>
    {
        public bool Equals((double, double, double, double) a, (double, double, double, double) b) =>
            Math.Abs(a.Item1 - b.Item1) < 0.5 && Math.Abs(a.Item2 - b.Item2) < 0.5 && Math.Abs(a.Item3 - b.Item3) < 0.5 && Math.Abs(a.Item4 - b.Item4) < 0.5;
        public int GetHashCode((double, double, double, double) v) => 0;
    }

    [Fact]
    public async Task Run_TitlePartlyTranslated_LinesNotSeparable_LeftAsOriginal()
    {
        // 번역된 두 줄 사이에 안 번역된 줄이 낌 — 그 줄만 남길 수 없어 지우기·그림 요청 없이 원문 그대로, 거절로 기억
        using var t = new TempDir();
        SfxBox top = new(200, 350.0 / 3, 600, 100.0 / 3), mid = new(200, 700.0 / 3, 600, 100.0 / 3), bottom = new(200, 350, 600, 100.0 / 3);
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = [new TextRegionHint(top, "タイトル"), new TextRegionHint(mid, "ふくだい"), new TextRegionHint(bottom, "かんぜん")] }] });
        var before = Sha(a.OutPath);

        var ran = await Run(t, [a], texts: Reads(_ => "タイトルかんぜん"));

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(ran.Images.Erases);
        Assert.Empty(ran.Images.Draws);
        Assert.Equal(before, Sha(a.OutPath));
        Assert.Single(Record(a).Refused);
        Assert.Contains("그 줄만 떼어 넣을 수 없었다냥", Assert.Single(ran.Outcome.Warnings));
    }

    [Fact]
    public async Task Run_WindowSendPartlyTranslated_HidesOnlyDialogueUnderTheTranslatedLine()
    {
        // 창에서 보낸 제목이 일부만 번역되면 번역된 줄에 덮인 대사만 숨김 — 원문으로 남는 줄 위의 대사는 그대로
        using var t = new TempDir();
        var onTitle = new TextBlockInfo(45, 42, 155, 68, "あ", "대사", 12, false, "#000000");
        var onSub = new TextBlockInfo(45, 104, 155, 119, "い", "대사2", 12, false, "#000000");
        var a = TwoLines(t, 0, auto: false, blocks: [onTitle, onSub]);

        var ran = await Run(t, [a], sends: [new TextSend(a, "T001", TextKind.Title, TitleBox, "タイトル", Auto: false, Redo: false)], texts: Reads(_ => "タイトル"));

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal([true, false], LetterSidecar.Load(a.OutPath)!.Blocks.Select(b => b.Hidden));
    }

    // ── 줄 상자가 있는 제목도 2:3·3:2 조각으로 지움 ──

    /// <summary>쪽 가운데 세로 상자 안의 세로 줄 상자</summary>
    private static readonly SfxBox TallHint = new(420, 120, 60, 560);

    [Theory]
    [InlineData("hints", 155, 232)]    // 글자 자리가 있어도 2:3
    [InlineData("noHints", 155, 232)]  // 2:3
    [InlineData("moved", 155, 232)]
    [InlineData("manual", 155, 232)]
    [InlineData("art", 116, 232)]      // 그림 속 글은 기본 규칙
    public async Task Run_TallTitle_ErasesIn2x3WithOrWithoutHints_ArtKeepsTheDefaultCrop(string kind, int w, int h)
    {
        // 찾은 그대로의 줄 상자 있는 제목도 줄 상자 없는·고친·손 상자 제목처럼 2:3, 그림 속 글은 기본 조각 그대로
        using var t = new TempDir();
        var region = new TextRegion("T001", kind == "art" ? TextKind.Art : TextKind.Title, TallBox, "タイトル", Auto: true, TitlePage: true,
            Hints: kind == "noHints" ? null : [new TextRegionHint(TallHint, "タイトル")]);
        Func<TextSidecar, TextSidecar> fill = kind switch
        {
            "moved" => r => r with { Regions = [region], RegionOverrides = [new SfxRegionOverride("T001", TallBox, DateTime.UnixEpoch)] },
            "manual" => r => r with { Regions = [], ManualRegions = [region with { Id = "TM001", Auto = false }] },
            _ => r => r with { Regions = [region] },
        };
        var a = Page(t, 0, fill, paint: m => m.Rectangle(new Rect(84, 80, 12, 100), Scalar.All(Ink), -1));
        IReadOnlyList<TextSend>? sends = kind == "manual" ? [new TextSend(a, "TM001", TextKind.Title, TallBox, null, false, false)] : null;

        var ran = await Run(t, [a], sends);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        using var sent = Cv2.ImDecode(ran.Images.Erases.Single().Crop, ImreadModes.Color);
        Assert.Equal((w, h), (sent.Width, sent.Height));
    }

    [Fact]
    public async Task Run_TallTitleWithHints_PaddingSentWhiteAndNotErasable()
    {
        // 2:3까지 넓힌 폭은 글자 자리 밖이라 보내는 조각에서 흰색이고 바꿀 자리도 아님 — 글자 자리 안의 획은 원고 그대로
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", TextKind.Title, TallBox, "タイトル", Auto: true, TitlePage: true, Hints: [new TextRegionHint(TallHint, "タイトル")])] },
            paint: m => m.Rectangle(new Rect(84, 80, 12, 100), Scalar.All(Ink), -1));
        var crop = new Rect(12, 4, 155, 232);
        Point left = new(45, 55), right = new(150, 55), inZone = new(90, 55);   // 넓힌 양옆과 글자 자리 안 — 모두 제목 획 위

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        var erase = ran.Images.Erases.Single();
        using (var sent = Cv2.ImDecode(erase.Crop, ImreadModes.Color)) Assert.Equal((crop.Width, crop.Height), (sent.Width, sent.Height));
        // 정한 조각과 함께 그 규칙도 봄 — 둘레를 더한 지울 네모가 2:3보다 길어 폭만 2:3으로 넓히고 글자 자리도 그 안
        var zone = TitleZone.Bounds([TallHint], TallBox, W, H)!.Value;
        var bounds = Regex.Match(erase.Prompt, @"""bounds"":\{""x"":(\d+),""y"":(\d+),""w"":(\d+),""h"":(\d+)\}");
        Assert.True(bounds.Success);
        int At(int i) => int.Parse(bounds.Groups[i].Value);
        var window = new Rect(crop.X + At(1), crop.Y + At(2), At(3), At(4));
        Assert.Equal((crop, crop), (crop | window, crop | zone));
        Assert.Equal((int)Math.Round(crop.Height * 2 / 3.0), crop.Width);
        Assert.True(crop.Height <= 3 * crop.Width);
        byte Sent(Point p) => Blue(erase.Crop, p.X - crop.X, p.Y - crop.Y);
        byte Allowed(Point p) => Blue(erase.Mask, p.X - crop.X, p.Y - crop.Y);
        Assert.Equal((Ink, Ink, Ink), (Blue(a.Source, left.X, left.Y), Blue(a.Source, right.X, right.Y), Blue(a.Source, inZone.X, inZone.Y)));
        Assert.Equal((255, 255, Ink), (Sent(left), Sent(right), Sent(inZone)));
        Assert.Equal((0, 0, 255), (Allowed(left), Allowed(right), Allowed(inZone)));
    }

    [Fact]
    public async Task Run_ZoneTitleOnANarrowPage_SentIn2x3_NotRefusedBeforehand()
    {
        // 좁은 쪽의 세로로 긴 글자 자리 — 바짝 자르면 쪽 폭 전체로 넓혀도 3:1을 넘지만 미리 거르기도 지우기와 같은 2:3 조각으로 보고 보냄
        using var t = new TempDir();
        var box = new SfxBox(100, 100, 800, 200);
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", TextKind.Title, box, "タイトル", Auto: true, TitlePage: true, Hints: [new TextRegionHint(new SfxBox(300, 100, 400, 866), "タイトル")])] },
            size: new Size(60, 300));

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 1), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Empty(Record(a).Refused);
        using var sent = Cv2.ImDecode(ran.Images.Erases.Single().Crop, ImreadModes.Color);
        Assert.Equal((60, 112), (sent.Width, sent.Height));
    }

    [Fact]
    public async Task Run_LetteringSetAside_SkippedBeforeAnyRequest()
    {
        // 식자 정보를 치워 둔 쪽(다음 번역이 되살릴 글이 있음)은 넣을 때 거절되니 번역을 묻기 전에 건너뜀 — 아무 파일도 안 고침
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Far with { Added = true });
        Assert.True(LetterSidecar.SetAside(a.OutPath, a.Source));
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a]);

        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Equal(before, Snapshot(t.Root));
        Assert.Equal(["00.png: 제목·글을 보내지 못했다냥: 식자 정보가 치워져 있다냥 — 번역을 켜고 다시 돌린 뒤 보내 줘냥"], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_EraseBaseUnreadable_EachSendCountedOnce()
    {
        // 지울 바탕을 못 읽으면 미리 거르기는 판정을 안 내고 지우기 걸음이 전처럼 실패로 셈 — 앞서 거른 후보를 또 세지 않음
        using var t = new TempDir();
        var spot = new SfxBox(150, 150, 200, 100);
        var a = Page(t, 0, r => r with
        {
            Regions = [.. r.Regions, new TextRegion("T002", TextKind.Art, spot, "看板")],
            ResolvedRegions = [new TextResolved("T002", "txt-T002", false, DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("txt-T002", "T002", new SfxBox(100, 800, 200, 100), "看板", "간판")],
        });
        File.Delete(LetterSidecar.BasePathFor(a.OutPath));
        TextSend done = new(a, "T002", TextKind.Art, spot, "看板", false, false);

        var ran = await Run(t, [a], [done, Window(a)]);

        Assert.Equal((0, 0, 2, false, null), Counts(ran.Outcome));
        Assert.Equal("00.png: 그림 속 글 「看板」 — 이미 끝나 다시 보내지 않았다냥.", ran.Outcome.Warnings[0]);
        Assert.Equal(2, ran.Outcome.Warnings.Count);
    }

    [Fact]
    public async Task Run_TranslationRefused_Remembered()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var json = TextSidecar.JsonPathFor(a.OutPath);
        var before = Snapshot(t.Root);
        var texts = new FakeTexts { Answer = (_, x) => FakeTexts.Miss(x, true, "ChatGPT가 글이 아니라고 답했다냥.") };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(0, ran.Images.Starts);   // 번역된 것이 없으면 그림 도구를 안 엶
        var refusal = Record(a).Refused.Single();
        Assert.Equal((TitleBox, "ChatGPT가 글이 아니라고 답했다냥."), (refusal.Box, refusal.Reason));
        Assert.Equal(Without(before, t, json), Without(Snapshot(t.Root), t, json));
    }

    [Fact]
    public async Task Run_UsageLimit_StopsAndRemembersNothing()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i)).ToList();
        var before = Snapshot(t.Root);
        // 첫 쪽은 번역되고 둘째 쪽에서 한도
        var texts = new FakeTexts { Answer = (page, x) => page.PageIndex == 1 ? throw new CodexException("사용 한도에 걸렸다", usageLimit: true) : FakeTexts.Good(page, x) };

        var ran = await Run(t, pages, texts: texts);

        Assert.Equal((0, 0, 0, true, "사용 한도에 걸렸다"), Counts(ran.Outcome));
        Assert.Equal(2, texts.Calls.Count);   // 셋째 쪽은 안 보냄
        Assert.True(texts.Disposed);
        Assert.Equal(0, ran.Images.Starts);   // 번역한 첫 쪽도 안 그림 — 모두 멈춤
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_Timeout_NotRemembered()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var before = Snapshot(t.Root);
        var texts = new FakeTexts { Answer = (_, x) => FakeTexts.Miss(x, false, "Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(0, ran.Images.Starts);
        Assert.Equal(before, Snapshot(t.Root));   // 거절로 안 남김
        // 세션의 경고 줄은 안 쓰고 못 받은 까닭만 한 번
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: Codex 답을 기다리다 시간을 넘겼다냥."], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_TwoPlainFailuresInARow_StopsSending()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i)).ToList();
        var texts = new FakeTexts { Answer = (_, x) => FakeTexts.Miss(x, false, "Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, texts: texts);

        Assert.Equal(2, texts.Calls.Count);   // 셋째는 안 보냄
        Assert.Equal((0, 0, 2, true), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed, ran.Outcome.Stopped));
        Assert.NotNull(ran.Outcome.Error);
        Assert.Contains(ran.Outcome.Error, ran.Outcome.Warnings);
        Assert.Empty(Record(pages[2]).Refused);
    }

    [Fact]
    public async Task Run_PlainFailuresApart_KeepsSending()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 4).Select(i => Page(t, i)).ToList();
        // 시간 초과 → 거절 → 시간 초과 → 번역: 거절은 답이 온 것이라 잇단 실패를 끊음
        var texts = new FakeTexts
        {
            Answer = (page, x) => page.PageIndex switch
            {
                1 => FakeTexts.Miss(x, true, "ChatGPT가 읽을 글이 없다고 답했다냥."),
                3 => FakeTexts.Good(page, x),
                _ => FakeTexts.Miss(x, false, "Codex 답을 기다리다 시간을 넘겼다냥."),
            },
        };

        var ran = await Run(t, pages, texts: texts, options: new TextRunOptions(false, false));

        Assert.Equal(4, texts.Calls.Count);
        Assert.Equal((1, 1, 2, false, null), Counts(ran.Outcome));
    }

    [Fact]
    public async Task Run_ImagesTimeOutTwice_StopsDrawing()
    {
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i)).ToList();
        var images = new FakeImages { DrawFails = _ => new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, images: images, options: new TextRunOptions(true, false));   // 그림만 (지우기를 켜면 지우기가 먼저 — Run_ErasesTimeOutTwice_StopsBeforeDrawing)

        Assert.Equal(2, images.Draws.Count);   // 셋째는 안 그림
        Assert.Equal((0, 0, 2, true), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed, ran.Outcome.Stopped));
        Assert.NotNull(ran.Outcome.Error);
        Assert.Contains(ran.Outcome.Error, ran.Outcome.Warnings);
        Assert.All(pages, p => Assert.Empty(Record(p).Refused));   // 시간 초과는 거절로 안 남김
    }

    [Fact]
    public async Task Run_ErasesTimeOutTwice_StopsBeforeDrawing()
    {
        // 지우기가 그림보다 먼저 — 멈춘 그림 서버는 지우기 답이 잇달아 안 와 남은 것을 안 보내고, 못 지운 것은 그리지도 않음
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i)).ToList();
        var images = new FakeImages { Erased = (_, _) => throw new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, images: images);

        Assert.Equal(2, images.Erases.Count);   // 셋째는 안 보냄
        Assert.Empty(images.Draws);
        Assert.Equal((0, 0, 2, true), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed, ran.Outcome.Stopped));
        Assert.Contains(ran.Outcome.Error, ran.Outcome.Warnings);
        Assert.All(pages, p => Assert.Empty(Record(p).Refused));
    }

    [Fact]
    public async Task Run_ErasedButDrawsTimeOutTwice_StopsDrawing()
    {
        // 지우기는 되고 그림만 시간을 넘기는 서버도 잇단 실패로 셈 — 지운 답은 잇단 실패를 안 끊음 (그림이 끝나야 끊음)
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i)).ToList();
        var images = new FakeImages { DrawFails = _ => new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, images: images);

        Assert.Equal((2, 2), (images.Erases.Count, images.Draws.Count));   // 셋째는 안 보냄
        Assert.Equal((0, 0, 2, true), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed, ran.Outcome.Stopped));
        Assert.Contains(ran.Outcome.Error, ran.Outcome.Warnings);
        Assert.All(pages, p => Assert.Empty(Record(p).Refused));   // 시간 초과는 거절로 안 남김
    }

    [Fact]
    public async Task Run_ErasedAndPlannedButDrawsTimeOutTwice_StopsDrawing()
    {
        // 나누기를 거치는 긴 제목도 — 나누기 답은 잇단 실패를 안 끊음 (그림이 끝나야 끊음)
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 3).Select(i => Page(t, i, r => r with { Regions = [r.Regions[0] with { Box = WideBox }] })).ToList();
        var images = new FakeImages { DrawFails = _ => new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, images: images);

        Assert.Equal((2, 2, 2), (images.Erases.Count, images.Plans.Count, images.Draws.Count));   // 셋째는 안 보냄
        Assert.Equal((0, 0, 2, true), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed, ran.Outcome.Stopped));
        Assert.Contains(ran.Outcome.Error, ran.Outcome.Warnings);
        Assert.All(pages, p => Assert.Empty(Record(p).Refused));
    }

    [Fact]
    public async Task Run_ImageTimeoutsApart_KeepDrawing()
    {
        // 시간 초과 → 그림 → 시간 초과 → 그림: 그려진 답이 잇단 실패를 끊음 (지우기 없이 — 그림만으로)
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 4).Select(i => Page(t, i)).ToList();
        var images = new FakeImages { DrawFails = n => n % 2 == 1 ? new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") : null };

        var ran = await Run(t, pages, images: images, options: new TextRunOptions(true, false));

        Assert.Equal(4, images.Draws.Count);
        Assert.Equal((2, 0, 2, false, null), Counts(ran.Outcome));
    }

    [Fact]
    public async Task Run_ImageToolCannotStart_NothingCommitted()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var before = Snapshot(t.Root);
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new FakeTexts()),
            ImageOverride = (_, _) => throw new CodexException("다른 NekoManga 창이 Codex를 쓰는 중이다냥 — 그 일이 끝난 뒤 다시 해 줘냥."),
        };

        var outcome = await run.RunAsync(Settings(t), [a], TextSendRun.AutoSends([a]), new TextRunOptions(true, true), null, default);

        // 그릴 수 없으면 번역한 것도 안 넣음 (다 되거나 하나도 안 됨)
        Assert.Equal((0, 0, 1, true, "다른 NekoManga 창이 Codex를 쓰는 중이다냥 — 그 일이 끝난 뒤 다시 해 줘냥."), Counts(outcome));
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_UsageLimitWhileDrawing_StopsTheRest()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);
        var before = Snapshot(t.Root);
        var images = new FakeImages { DrawFails = _ => new CodexException("사용 한도에 걸렸다", usageLimit: true) };

        var ran = await Run(t, [a, b], images: images);

        Assert.Equal((0, 0, 0, true, "사용 한도에 걸렸다"), Counts(ran.Outcome));
        Assert.Single(images.Draws);   // 다음 것은 안 그림
        Assert.True(images.Disposed);
        Assert.Equal(before, Snapshot(t.Root));   // 거절로도 안 남김
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commit_RecordWriteFails_LeavesPageAsWas(bool stalePrev)
    {
        // 대사 없는 제목 쪽 — 식자 정보·식자 전 원고를 새로 지은 뒤 기록 쓰기가 실패하면 그것까지 걷음 (치워 둔 낡은 .prev를 지웠으면 되살림)
        using var t = new TempDir();
        var a = Page(t, 0, letter: stalePrev);
        if (stalePrev) Assert.True(LetterSidecar.SetAside(a.OutPath, a.Source));   // 식자 정보·식자 전 원고 없이 되살릴 블록 없는 .json.prev만 남음
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a], write: (_, _) => throw new IOException("기록을 쓰지 못함"));

        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(before, Snapshot(t.Root));
        Assert.Equal(stalePrev, File.Exists(LetterSidecar.AsidePathFor(a.OutPath)));
        Assert.Contains(ran.Outcome.Warnings, w => w.StartsWith("00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: ", StringComparison.Ordinal) && w.Contains("기록을 쓰지 못함"));
    }

    [Fact]
    public async Task Commit_RenderFails_LeavesPageAsWas()
    {
        // 창에서 보내 대사를 숨기던 중 결과물을 못 바꾸면 기록·식자 정보·그림 파일을 다 되돌림
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);
        var before = Snapshot(t.Root);

        TextRunOutcome outcome;
        using (new FileStream(a.OutPath, FileMode.Open, FileAccess.Read, FileShare.None))
            outcome = (await Run(t, [a], [Window(a)])).Outcome;

        Assert.Equal((0, 0, 1, false, null), Counts(outcome));
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_AsIsCopyPage_MakesPngAndDropsCopy()
    {
        // 글을 하나도 안 지워 '원본 그대로' 복사본뿐인 제목 쪽에서 창으로 보냄 — png 결과가 생기고 복사본은 치우고 주인을 적음
        using var t = new TempDir();
        var src = t.At("vol", "00.jpg");
        Directory.CreateDirectory(t.At("vol"));
        using (var img = new Mat(H, W, MatType.CV_8UC3, Scalar.All(255)))
        {
            img.Rectangle(Strokes, Scalar.All(Ink), -1);
            Assert.True(ImgIo.Write(src, img));
        }
        var outPath = t.At("out", "00_jpg.png");
        var copy = PipelineRunner.AsIsPathFor(outPath, src);
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, copy);
        TextSidecar.Write(outPath, TextSidecar.For(src) with { Regions = [new TextRegion("T001", TextKind.Title, TitleBox, "タイトル")] });
        var page = new SfxPageRef(outPath, src, 0);

        var ran = await Run(t, [page], [Window(page)]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.True(File.Exists(outPath));
        Assert.False(File.Exists(copy));
        Assert.True(ResultOwner.Load(outPath)!.MatchesSource(src));
        Assert.Equal(17, Blue(outPath, 100, 75));
        Assert.Empty(LetterSidecar.Load(outPath)!.Blocks);
    }

    [Fact]
    public async Task Run_DrawnTitleOnAsIsPageWithoutRecord_MakesPngAndLayers()
    {
        // 글을 못 찾아 글 기록도 식자 정보도 없는 '원본 그대로' 쪽에 창에서 그린 제목 상자를 보냄 — png 결과·그림·지운 조각이 생기고 복사본은 치움
        using var t = new TempDir();
        var src = t.At("vol", "00.jpg");
        Directory.CreateDirectory(t.At("vol"));
        using (var img = new Mat(H, W, MatType.CV_8UC3, Scalar.All(255)))
        {
            img.Rectangle(Strokes, Scalar.All(Ink), -1);
            Assert.True(ImgIo.Write(src, img));
        }
        var outPath = t.At("out", "00_jpg.png");
        var copy = PipelineRunner.AsIsPathFor(outPath, src);
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, copy);
        var page = new SfxPageRef(outPath, src, 0);
        var draft = SfxReviewDraft.Build([page], sfxKinds: false, codexReady: true);
        draft.AddKind = TextKind.Title;
        Assert.NotNull(draft.AddBox(0, TitleBox));
        var target = Assert.Single(draft.Commit().Selected.Single().Texts!);

        var ran = await Run(t, [page], [new TextSend(page, target.RegionId, target.Kind, target.Box, target.RecognizedText, false, target.Redo)]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.True(File.Exists(outPath));
        Assert.False(File.Exists(copy));
        var files = SfxFiles.ForOut(outPath, TextSidecar.FilesKind);
        Assert.True(File.Exists(files.Layer("txt-TM001")));
        Assert.True(File.Exists(files.Erase("txt-TM001")));
        Assert.Equal(["TM001"], Record(page).ResolvedRegions.Select(d => d.RegionId));
        Assert.Empty(LetterSidecar.Load(outPath)!.Blocks);
        Assert.Equal(17, Blue(outPath, 100, 75));   // 그린 제목이 결과물에
    }

    [Fact]
    public async Task Run_Stop_KeepsFinished()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);
        var bBefore = Snapshot(t.At("out"));
        using var cts = new CancellationTokenSource();
        var images = new FakeImages { OnDraw = n => { if (n == 2) cts.Cancel(); } };

        var ran = await Run(t, [a, b], images: images, ct: cts.Token);

        Assert.Equal((1, 0, 0, true, null), Counts(ran.Outcome));
        Assert.Single(Record(a).Blocks);
        Assert.Empty(Record(b).Blocks);
        Assert.Empty(Record(b).Refused);   // 멈춤은 거절로 안 남김
        Assert.Equal(bBefore["01.png"], Sha(b.OutPath));
        Assert.True(images.Disposed);
    }

    // ── 그 밖의 걸음 ──

    [Fact]
    public async Task Run_TextForm_FontBlockNoLayer()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var resultBefore = Sha(a.OutPath);

        var ran = await Run(t, [a], options: new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(0, ran.Images.Starts);
        var saved = Record(a);
        Assert.Equal(new SfxBlock("txt-T001", "T001", TitleBox, "タイトル", "제목", null, "ordinary", 0.9, "horizontal"), saved.Blocks.Single());
        Assert.Empty(saved.ErasePatches);
        Assert.False(File.Exists(LayerPath(a)));
        Assert.False(File.Exists(PatchPath(a)));
        Assert.NotEqual(resultBefore, Sha(a.OutPath));   // 글꼴 글이 얹힘
        Assert.Equal(["제목·글을 번역하는 중이다냥 (1/1)"], ran.Status);   // 그리지도 지우지도 않음
    }

    [Fact]
    public async Task Run_TextFormErase_UsesTheBuiltInEraser()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var eraser = new FakeEraser(Strokes);

        var ran = await Run(t, [a], options: new TextRunOptions(false, true), eraser: eraser);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(0, ran.Images.Starts);   // 그림이 아니면 Codex 지우기를 안 씀
        Assert.True(eraser.Disposed);
        var saved = Record(a);
        Assert.Null(saved.Blocks.Single().Layer);
        Assert.Equal("txt-T001", saved.ErasePatches.Single().Id);
        Assert.True(File.Exists(PatchPath(a)));
    }

    [Fact]
    public async Task Run_TextFormErase_LongBox_NotRefusedBeforehand()
    {
        // 글꼴 글의 내장 지우기는 Codex 지우기의 길쭉함 판정을 안 받음 — 미리 거르기는 그림 + Codex 지우기만 (그림 속 글이라 Codex 지우기로는 길쭉한 띠)
        using var t = new TempDir();
        var strip = new SfxBox(0, 0, 1000, 20);
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", TextKind.Art, strip, "タイトル", Auto: true, TitlePage: true)] },
            paint: m => m.Rectangle(new Rect(10, 1, 100, 4), Scalar.All(Ink), -1));

        var ran = await Run(t, [a], options: new TextRunOptions(false, true), eraser: new FakeEraser(new Rect(10, 1, 100, 4)));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Single(Record(a).ErasePatches);
    }

    [Fact]
    public async Task Run_BuiltInEraserFindsNoText_Refused()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var json = TextSidecar.JsonPathFor(a.OutPath);
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a], options: new TextRunOptions(false, true), eraser: new FakeEraser());

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(Record(a).Blocks);
        Assert.Equal(TitleBox, Record(a).Refused.Single().Box);
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 원문 글자를 찾지 못했다냥. — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);   // 지우기 걸음의 글은 그대로
        Assert.Equal(Without(before, t, json), Without(Snapshot(t.Root), t, json));
    }

    [Fact]
    public async Task Run_TwoTitlesOnAPage_RefusedOneStaysWhole()
    {
        // 같은 쪽의 곁 제목(T002)이 거절돼 원문으로 남으면, T001의 지우기가 T002 획을 건드리지 않음
        using var t = new TempDir();
        var below = new SfxBox(100, 390, 800, 200);   // 쪽 픽셀 (20,117)–(180,177) — T001 지울 자리(…121)에 걸침
        var a = Page(t, 0, r => r with { Regions = [.. r.Regions, new TextRegion("T002", TextKind.Title, below, "副題", Auto: true, TitlePage: true)] },
            paint: m => m.Rectangle(new Rect(40, 119, 120, 20), Scalar.All(Ink), -1));
        var texts = new FakeTexts { Answer = (page, x) => x.RegionId == "T002" ? FakeTexts.Miss(x, true, "ChatGPT가 읽을 글이 없다고 답했다냥.") : FakeTexts.Good(page, x) };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal((1, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(255, Blue(a.OutPath, 48, 60));   // T001 원문은 지워짐
        Assert.Equal(Ink, Blue(a.OutPath, 100, 120));   // T002 원문은 T001 지울 자리 안에서도 그대로
    }

    [Fact]
    public async Task Run_TwoTitlesOnAPage_NoLetteringZone_RefusedOneStaysWhole()
    {
        // 글자 자리 없이 지울 네모를 통째로 지우는 제목도 안 겹치는 곁 제목(T002)이 거절되면 그 획을 지울 네모 안에서도 건드리지 않음
        using var t = new TempDir();
        var below = new SfxBox(100, 390, 800, 200);   // 쪽 픽셀 (20,117)–(180,177) — T001 지울 자리(…121)에 걸침
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = null }, new TextRegion("T002", TextKind.Title, below, "副題", Auto: true, TitlePage: true)] },
            paint: m => m.Rectangle(new Rect(40, 119, 120, 20), Scalar.All(Ink), -1));
        var texts = new FakeTexts { Answer = (page, x) => x.RegionId == "T002" ? FakeTexts.Miss(x, true, "ChatGPT가 읽을 글이 없다고 답했다냥.") : FakeTexts.Good(page, x) };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal((1, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(255, Blue(a.OutPath, 48, 60));   // T001 원문은 지워짐
        Assert.Equal(Ink, Blue(a.OutPath, 100, 120));   // T002 원문은 T001 지울 자리 안에서도 그대로
    }

    [Fact]
    public async Task Run_TwoOverlappingAutoTitles_RefusedOneKeepsItsStrokesInTheOverlap()
    {
        // 자동끼리는 서로 겹쳐도 둘 다 보내니 곁 상자로 둠 — 거절된 제목(T002)의 원문은 넣은 제목(T001)과 겹친 자리에서도 그대로
        using var t = new TempDir();
        var below = new SfxBox(100, 350, 800, 200);   // 쪽 픽셀 (20,105)–(180,165) — T001(…120)과 서로 겹침
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = null }, new TextRegion("T002", TextKind.Title, below, "副題", Auto: true, TitlePage: true)] },
            paint: m => m.Rectangle(new Rect(40, 108, 120, 40), Scalar.All(Ink), -1));   // T002 원문 — 위쪽은 T001 상자 안
        var texts = new FakeTexts { Answer = (page, x) => x.RegionId == "T002" ? FakeTexts.Miss(x, true, "ChatGPT가 읽을 글이 없다고 답했다냥.") : FakeTexts.Good(page, x) };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal((1, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["T001"], Record(a).ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal(255, Blue(a.OutPath, 48, 60));   // T001 원문은 지워짐
        Assert.Equal(Ink, Blue(a.OutPath, 100, 112));   // T002 원문은 겹친 자리에서도 그대로
    }

    [Fact]
    public async Task Run_MaskFingerprintChanged_SkipsPage()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);
        var c = Page(t, 2);
        var aBefore = Sha(TextSidecar.JsonPathFor(a.OutPath));
        var s = Settings(t);
        s.SfxSendMask = true;
        var masks = new Dictionary<string, SfxApprovedMask>
        {
            [a.Source] = new("0000", []),   // 확인한 뒤 바뀐 원고
            [c.Source] = new(SfxMaskStore.Fingerprint(c.Source), []),   // b는 확인 안 함
        };

        var ran = await Run(t, [a, b, c], options: new TextRunOptions(true, true, masks), settings: s);

        Assert.Equal([c.Source], ran.Texts.Calls.Select(x => x.Page.ImagePath));
        Assert.Equal((1, 0, 2, false, null), Counts(ran.Outcome));
        Assert.Equal(aBefore, Sha(TextSidecar.JsonPathFor(a.OutPath)));   // 거절로 안 남김
        Assert.Empty(Record(b).Refused);
        Assert.Contains(ran.Outcome.Warnings, w => w.StartsWith("00.png", StringComparison.Ordinal));
        Assert.Contains(ran.Outcome.Warnings, w => w.StartsWith("01.png", StringComparison.Ordinal));
        Assert.Single(Record(c).Blocks);
    }

    [Fact]
    public async Task Run_EveryPageSkipped_StartsNoSession()
    {
        // 가림을 확인 안 한 쪽·확인 뒤 바뀐 쪽뿐이면 번역기도 그림 도구도 안 띄움
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);
        var before = Snapshot(t.Root);
        var s = Settings(t);
        s.SfxSendMask = true;
        var masks = new Dictionary<string, SfxApprovedMask> { [a.Source] = new("0000", []) };

        var ran = await Run(t, [a, b], options: new TextRunOptions(true, true, masks), settings: s);

        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Equal((0, 0, 2, false, null), Counts(ran.Outcome));
        Assert.Equal(2, ran.Outcome.Warnings.Count);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_MaskOnButNotConfirmed_SendsNothing()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var before = Snapshot(t.Root);
        var s = Settings(t);
        s.SfxSendMask = true;

        var ran = await Run(t, [a], settings: s);   // 가리기를 켰는데 확인한 가림 없이 옴

        Assert.True(ran.Outcome.Stopped);
        Assert.NotNull(ran.Outcome.Error);
        Assert.Equal(0, ran.Texts.Starts);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_Masked_WhitensAllThreeRequests()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var s = Settings(t);
        s.SfxSendMask = true;
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(100, 45), new SfxMaskPoint(120, 60)])];
        var masks = new Dictionary<string, SfxApprovedMask> { [a.Source] = new(SfxMaskStore.Fingerprint(a.Source), strokes) };

        var ran = await Run(t, [a], options: new TextRunOptions(true, true, masks), settings: s);

        Assert.Equal(1, ran.Outcome.Done);
        // 번역: 가림 획을 넘김 (세션이 보내는 그림에서 흰색으로)
        Assert.Equal(strokes, ran.Texts.Calls.Single().Page.Mask);
        // 그림: 제목 상자 조각 (20,30)을 캔버스(160×107)의 위에서 8에 놓아 보냄 — 가린 자리는 흰색, 나머지 획은 그대로
        var reference = ran.Images.Draws.Single().Png;
        Assert.Equal(255, Blue(reference, 110 - 20, 52 - 30 + 8));
        Assert.Equal(Ink, Blue(reference, 48 - 20, 55 - 30 + 8));
        // 지우기: 보내는 조각(2:3·3:2)에서 가린 자리는 흰색
        var crop = TitleCrop;
        var sent = ran.Images.Erases.Single().Crop;
        Assert.Equal(255, Blue(sent, 110 - crop.X, 52 - crop.Y));
        Assert.Equal(Ink, Blue(sent, 48 - crop.X, 55 - crop.Y));
        // 원고는 안 고침
        Assert.Equal(Ink, Blue(a.Source, 110, 52));
    }

    [Theory]
    [InlineData(true)]    // 가림이 상자 안
    [InlineData(false)]   // 가림이 상자 밖
    public async Task Run_MaskedSend_DrawToldAboutTheBlanking(bool inBox)
    {
        // 보내는 조각 안에 가린(흰) 픽셀이 있으면 그림 지시문에 Carrot의 가림 문장을 넣음 — 상자 밖 가림이면 안 넣음
        using var t = new TempDir();
        var a = Page(t, 0);
        var s = Settings(t);
        s.SfxSendMask = true;
        SfxMaskPoint[] corners = inBox ? [new(100, 45), new(120, 60)] : [new(150, 250), new(170, 270)];
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, corners)];
        var masks = new Dictionary<string, SfxApprovedMask> { [a.Source] = new(SfxMaskStore.Fingerprint(a.Source), strokes) };

        var ran = await Run(t, [a], [Window(a)], new TextRunOptions(true, false, masks), settings: s);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal(inBox, ran.Images.Draws.Single().Prompt.Contains("User-excluded reference pixels have been blanked white."));
    }

    [Fact]
    public async Task Run_PlanFailure_DrawsWithoutGroup()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Box = WideBox }] });
        var images = new FakeImages { PlanAnswer = () => "{\"regions\":[]}" };   // 꼴이 틀린 답

        var ran = await Run(t, [a], images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));   // 나누기 실패는 거절이 아님
        Assert.Single(images.Plans);
        Assert.DoesNotContain("Additional observed family characteristics", images.Draws.Single().Prompt);
        Assert.Contains(ran.Outcome.Warnings, w => w.StartsWith("00.png: 제목 「タイトル」 — 모양 나누기를 못 해 묶음 설명 없이 그린다냥: ", StringComparison.Ordinal));
        Assert.Empty(Record(a).Refused);
    }

    [Fact]
    public async Task Run_Plan_StyleGoesIntoTheDraw()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Box = WideBox }] });
        var images = new FakeImages
        {
            PlanAnswer = () => "{\"regions\":[{\"parentRegionId\":\"T001\",\"sourceText\":\"タイトル\",\"translatedText\":\"제목\",\"sourceBbox\":{\"x\":0,\"y\":0,\"w\":1000,\"h\":1000},\"styleGroupId\":\"g1\",\"styleDescription\":\"굵은 붓글씨\"}]}",
        };

        var ran = await Run(t, [a], images: images);

        Assert.Equal(1, ran.Outcome.Done);
        var plan = images.Plans.Single();
        // 나누기는 여백 없는 제목 상자 조각(180×30) 하나로 물음
        Assert.Equal(SfxRegionPlan.Instructions, plan.Instructions);
        Assert.Equal(SfxRegionPlan.Prompt(180, 30, "T001", "タイトル", "제목", new SfxBox(0, 0, 1000, 1000)), plan.Prompt);
        using (var sent = Cv2.ImDecode(plan.Png, ImreadModes.Color)) Assert.Equal((180, 30), (sent.Width, sent.Height));
        Assert.Contains("Additional observed family characteristics: \"굵은 붓글씨\"", images.Draws.Single().Prompt);
        Assert.Empty(ran.Outcome.Warnings);
        // 그릴 상자는 넓힌 캔버스에서 글자가 그려진 자리, 원문 상자는 보낸 상자
        var block = Record(a).Blocks.Single();
        Assert.Equal(WideBox, block.SourceBox);
        Assert.Equal(Lettered(WideBox), block.Box);
    }

    [Theory]
    [InlineData(ArtBlock.NotSource, false, true)]
    [InlineData(ArtBlock.NotSource, true, true)]   // 종류를 제목으로 고쳐도 원문 언어가 아닌 글
    [InlineData("seed", false, false)]
    public async Task Run_CandidateNotInTheSourceLanguage_AskedWithAutoSource(string origin, bool asTitle, bool auto)
    {
        // 원문 언어가 아니라 남은 글(YES·다른 언어 안내문·작가 표기)은 언어를 못 박지 않고 물음
        using var t = new TempDir();
        var a = Page(t, 0, r => r with
        {
            Regions = [r.Regions[0] with { Kind = TextKind.Art, Origin = origin }],
            KindOverrides = asTitle ? [new TextKindOverride("T001", TextKind.Title, DateTime.UnixEpoch)] : [],
        });
        string kind = asTitle ? TextKind.Title : TextKind.Art;

        var ran = await Run(t, [a], [new TextSend(a, "T001", kind, TitleBox, "YES", false, false)]);

        Assert.Equal(auto, ran.Texts.Calls.Single().Target.AutoSource);
    }

    [Fact]
    public async Task Run_DrawnTextReadsAsTheTranslation_PlacedAfterOneDraw()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages();

        var ran = await Run(t, [a], images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Single(images.Draws);
        var asked = Assert.Single(images.Readbacks);
        // 가로 글은 줄마다 글자 하나씩 읽히고 effort는 high (low는 글자 수를 틀리게 셈)
        Assert.Equal((SfxRegionPlan.Instructions, TextReadback.Prompt("Korean", "T001", vertical: false), "high"), (asked.Instructions, asked.Prompt, asked.Effort));
        // 읽힐 그림은 그린 레이어를 회색에 얹은 것 (투명 없음)
        using (var sent = Cv2.ImDecode(asked.Png, ImreadModes.Unchanged)) Assert.Equal(3, sent.Channels());
        Assert.DoesNotContain("Observed defects", images.Draws[0].Prompt);
        Assert.DoesNotContain(ran.Outcome.Warnings, w => w.Contains("그린 글자"));
    }

    [Fact]
    public async Task Run_DrawnTextDiffers_RedrawnWithWhatWasRead_ThenPlaced()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { Readback = n => n <= 2 ? FakeImages.Read("T001", "제목목") : null };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 2, 3), (images.Erases.Count, images.Draws.Count, images.Readbacks.Count));   // 지우기는 한 번만, 다르면 한 번 더 읽힘
        Assert.DoesNotContain("Observed defects", images.Draws[0].Prompt);
        Assert.Contains("\nObserved defects: " + TextReadback.Defect("T001", "제목목", "제목") + "\n", images.Draws[1].Prompt);
        Assert.Contains("글자가 달라 다시 그리는 중이다냥 (1/1 · 2번째)", ran.Status);
        Assert.True(File.Exists(LayerPath(a)));
        Assert.Empty(Record(a).Refused);
        Assert.DoesNotContain(ran.Outcome.Warnings, w => w.Contains("그린 글자"));
    }

    [Fact]
    public async Task Run_FirstReadDiffersButTheSecondAgrees_PlacedWithoutRedrawing()
    {
        // 읽는 쪽이 가끔 글자 수를 틀리게 세므로 다르게 읽히면 한 번 더 읽힘 — 둘 중 하나라도 같으면 그 그림을 씀
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { Readback = n => n == 1 ? FakeImages.Read("T001", "제목목") : null };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 1, 2), (images.Erases.Count, images.Draws.Count, images.Readbacks.Count));
        Assert.DoesNotContain("Observed defects", images.Draws[0].Prompt);
        Assert.Empty(ran.Outcome.Warnings);
        Assert.DoesNotContain(ran.Status, x => x.Contains("다시 그리는"));
    }

    [Fact]
    public async Task Run_FirstReadDiffersAndTheSecondReadFails_PlacedWithAWarning()
    {
        // 다시 읽기가 안 되면 다르다는 것을 확인 못 한 것 — 그림을 그대로 쓰고 알림
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages
        {
            Readback = _ => FakeImages.Read("T001", "제목목"),
            ReadbackFails = n => n == 2 ? new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") : null,
        };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 2), (images.Draws.Count, images.Readbacks.Count));
        Assert.Equal(["00.png: 제목 「タイトル」 — 그린 글자를 확인하지 못해 그대로 넣는다냥: Codex 답을 기다리다 시간을 넘겼다냥."], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_VerticalTitle_ReadBackColumnByColumn()
    {
        // 세로 글은 단마다 읽힘 (번역 답의 방향을 따름)
        using var t = new TempDir();
        var a = Page(t, 0);
        var texts = new FakeTexts { Answer = (_, tg) => new([(tg.RegionId, FakeTexts.Item(direction: "vertical"))], [], []) };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal(TextReadback.Prompt("Korean", "T001", vertical: true), ran.Images.Readbacks.Single().Prompt);
    }

    [Fact]
    public async Task Run_DrawnTextStillDiffersAfterTwoRedraws_OriginalKept_RefusedWithWhatWasRead()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { Readback = _ => FakeImages.Read("T001", "제목목") };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((1, 3, 6), (images.Erases.Count, images.Draws.Count, images.Readbacks.Count));   // 그림마다 두 번 읽힘
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 그린 글자가 번역과 달라 넣지 않았다냥 (읽힌 글: 제목목) — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
        var saved = Record(a);
        Assert.Equal((TitleBox, "그린 글자가 번역과 달랐다냥: 제목목"), (saved.Refused.Single().Box, saved.Refused.Single().Reason));
        Assert.Empty(saved.Blocks);
        Assert.Empty(saved.ErasePatches);
        Assert.False(File.Exists(LayerPath(a)));
        Assert.False(File.Exists(PatchPath(a)));
        Assert.Equal(File.ReadAllBytes(a.Source), File.ReadAllBytes(a.OutPath));   // 결과물은 그대로
    }

    [Fact]
    public async Task Run_NothingReadableInTheDrawnImage_RefusedWithADashForWhatWasRead()
    {
        // 그린 그림에서 글자가 하나도 안 읽히면 읽힌 글 자리에 줄표
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { Readback = _ => FakeImages.Read("T001", " ") };

        var ran = await Run(t, [a], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 그린 글자가 번역과 달라 넣지 않았다냥 (읽힌 글: —) — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_ReadbackAnswerUnusable_PlacedWithAWarning_AndNotAskedAgainThisRun()
    {
        using var t = new TempDir();
        var pages = new[] { Page(t, 0), Page(t, 1) };
        var images = new FakeImages { Readback = _ => "not json" };

        var ran = await Run(t, pages, images: images);

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((2, 1), (images.Draws.Count, images.Readbacks.Count));   // 둘째는 안 물음
        Assert.Equal(["00.png: 제목 「タイトル」 — 그린 글자를 확인하지 못해 그대로 넣는다냥: 그린 글자를 읽은 답의 꼴이 틀렸다냥."], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_ReadbackTurnFails_PlacedWithAWarning_AndTheRunGoesOn()
    {
        using var t = new TempDir();
        var pages = new[] { Page(t, 0), Page(t, 1), Page(t, 2) };
        var images = new FakeImages { ReadbackFails = _ => new CodexException("Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, images: images);

        // 확인 실패는 잇단 실패로 안 세고 그 뒤로는 안 물음
        Assert.Equal((3, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((3, 1), (images.Draws.Count, images.Readbacks.Count));
        Assert.Equal(["00.png: 제목 「タイトル」 — 그린 글자를 확인하지 못해 그대로 넣는다냥: Codex 답을 기다리다 시간을 넘겼다냥."], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_ReadbackHitsTheUsageLimit_StopsWithoutPlacing()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);
        var before = Snapshot(t.Root);
        var images = new FakeImages { ReadbackFails = _ => new CodexException("사용 한도에 걸렸다", usageLimit: true) };

        var ran = await Run(t, [a, b], images: images);

        Assert.Equal((0, 0, 0, true, "사용 한도에 걸렸다"), Counts(ran.Outcome));
        Assert.Single(images.Draws);
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_TranslationWithoutLettersOrDigits_NotReadBack()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var texts = new FakeTexts { Answer = (_, tg) => new([(tg.RegionId, FakeTexts.Item(ko: "…!?"))], [], []) };

        var ran = await Run(t, [a], texts: texts);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Empty(ran.Images.Readbacks);
    }

    [Theory]
    [InlineData("유료소녀녀", false)]
    [InlineData("유료 소녀", true)]
    public async Task ReadBackOne_ReadsTheLayerOnGray_AndComparesWithTheTranslation(string seen, bool same)
    {
        // 그린 레이어 하나만 다시 읽힘 (진단) — 회색에 얹은 그림과 Carrot 다시 읽기 글로 묻고 받은 답·읽힌 글·번역과 같은지를 돌려줌
        using var t = new TempDir();
        using var layer = new Mat(8, 8, MatType.CV_8UC4, new Scalar(0, 0, 0, 0));
        layer.Rectangle(new Rect(2, 2, 4, 4), new Scalar(17, 17, 17, 255), -1);
        Cv2.ImEncode(".png", layer, out var png);
        string answer = FakeImages.Read("T001", seen);
        var images = new FakeImages { Readback = _ => answer };
        var run = new TextSendRun { ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images) };

        var probe = await run.ReadBackOneAsync(Settings(t), png, "T001", "유료소녀", vertical: true, default);

        Assert.Equal((answer, seen, same), (probe.Answer, probe.Read, probe.Matches));
        var asked = images.Readbacks.Single();
        Assert.Equal((SfxRegionPlan.Instructions, TextReadback.Prompt("Korean", "T001", vertical: true), "high"), (asked.Instructions, asked.Prompt, asked.Effort));
        Assert.Equal(TextReadback.Flatten(png), asked.Png);
        Assert.Equal(asked.Png, probe.Sent);
        Assert.True(images.Disposed);
    }

    [Fact]
    public async Task ReadBackOne_UnusableAnswer_ReturnedAsIs()
    {
        // 못 쓰는 답은 받은 그대로 돌려주고 읽힌 글은 비움
        using var t = new TempDir();
        using var layer = new Mat(8, 8, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        Cv2.ImEncode(".png", layer, out var png);
        var images = new FakeImages { Readback = _ => "not json" };
        var run = new TextSendRun { ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images) };

        var probe = await run.ReadBackOneAsync(Settings(t), png, "T001", "제목", vertical: false, default);

        Assert.Equal(("not json", null, false), (probe.Answer, probe.Read, probe.Matches));
    }

    [Fact]
    public async Task Run_ColorTitle_MatteFromItsOwnCrop()
    {
        // 초록 획의 제목은 효과음 기준(초록)이 아니라 조각이 안 쓰는 파랑 바탕으로 그리게 함
        using var t = new TempDir();
        var a = Page(t, 0, ink: new Scalar(0, 255, 0));

        var ran = await Run(t, [a]);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Contains("flat #0000ff chroma-key", ran.Images.Draws.Single().Prompt);
    }

    // ── 창에서 보낸 것 ──

    [Fact]
    public async Task Run_WindowSend_HidesOverlappingDialogue()
    {
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);

        var ran = await Run(t, [a], [Window(a)]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.True(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        var saved = Record(a);
        var hidden = saved.HiddenDialogue.Single();
        Assert.Equal(("txt-T001", "あ"), (hidden.BlockId, hidden.SourceText));
        Assert.Equal(new SfxBox(250, 35 * 1000.0 / 300, 500, 35 * 1000.0 / 300), hidden.Box);
        Assert.False(saved.ResolvedRegions.Single().Auto);
    }

    [Fact]
    public async Task Run_WindowSend_DismissesPendingSfx()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        SfxSidecar.Write(a.OutPath, SfxSidecar.For(a.Source) with
        {
            Regions = [new SfxRegion("FX001", new SfxBox(150, 150, 200, 100), 0.9), new SfxRegion("FX002", new SfxBox(100, 800, 100, 100), 0.9)],
        });

        var ran = await Run(t, [a], [Window(a)]);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal(["FX001"], SfxSidecar.Load(a.OutPath, a.Source)!.DismissedRegionIds);
    }

    [Fact]
    public async Task Run_WindowSend_OverlapsFinishedSfx_Skipped()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var fx = new SfxBox(150, 150, 200, 100);
        SfxSidecar.Write(a.OutPath, SfxSidecar.For(a.Source) with
        {
            Regions = [new SfxRegion("FX001", fx, 0.9)],
            ResolvedRegions = [new SfxResolved("FX001", "sfx-FX001", DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("sfx-FX001", "FX001", fx, "ドン", "쾅")],
        });
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a], [Window(a)]);

        Assert.Empty(ran.Texts.Calls);   // 번역 전에 건너뜀
        Assert.Equal(0, ran.Texts.Starts);   // 보낼 것이 없으니 세션도 안 띄움
        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(before, Snapshot(t.Root));
        Assert.Equal(["00.png: 제목 「タイトル」 — 끝난 효과음과 겹쳐 보내지 않았다냥."], ran.Outcome.Warnings);
    }

    [Theory]
    [InlineData(false)]   // 끝난 글 블록의 상자가 겹침
    [InlineData(true)]    // 넓힌 캔버스의 원문 상자만 겹침
    public async Task Run_WindowSend_OverlapsFinishedText_Skipped(bool sourceOnly)
    {
        // 창에서 보낸 것은 다른 후보의 끝난 글 결과와 겹치면 보내지 않음 (두 그림이 포개지지 않게) — 블록 상자와 원문 상자를 다 봄
        using var t = new TempDir();
        var spot = new SfxBox(150, 150, 200, 100);
        var block = sourceOnly
            ? new SfxBlock("txt-T002", "T002", new SfxBox(100, 800, 200, 100), "看板", "간판", SourceBox: spot)
            : new SfxBlock("txt-T002", "T002", spot, "看板", "간판");
        var a = Page(t, 0, r => r with
        {
            Regions = [.. r.Regions, new TextRegion("T002", TextKind.Art, spot, "看板")],
            ResolvedRegions = [new TextResolved("T002", "txt-T002", false, DateTime.UnixEpoch)],
            Blocks = [block],
        });
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a], [Window(a)]);

        Assert.Empty(ran.Texts.Calls);   // 번역 전에 건너뜀
        Assert.Equal(0, ran.Texts.Starts);
        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(before, Snapshot(t.Root));
        Assert.Equal(["00.png: 제목 「タイトル」 — 끝난 제목·글과 겹쳐 보내지 않았다냥."], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_WindowSend_TwoOverlappingInOneBatch_SecondSkipped()
    {
        // 한 번에 보낸 것끼리도 같은 쪽에서 앞서 받은 것과 겹치면 뒤의 것은 안 보냄 — 안 겹치는 것과 다른 쪽의 것은 보냄
        using var t = new TempDir();
        var over = new SfxBox(150, 150, 200, 100);
        var far = new SfxBox(100, 800, 200, 100);
        Func<TextSidecar, TextSidecar> fill = r => r with { ManualRegions = [new TextRegion("TM001", TextKind.Title, over), new TextRegion("TM002", TextKind.Title, far)] };
        var a = Page(t, 0, fill);
        var b = Page(t, 1, fill);
        static TextSend Drawn(SfxPageRef p, string id, SfxBox box) => new(p, id, TextKind.Title, box, null, false, false);

        var ran = await Run(t, [a, b], [Window(a), Drawn(a, "TM001", over), Drawn(a, "TM002", far), Drawn(b, "TM001", over)], new TextRunOptions(true, false));

        Assert.Equal((3, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(["T001", "TM002", "TM001"], ran.Texts.Calls.Select(c => c.Target.RegionId));
        Assert.Equal(["T001", "TM002"], Record(a).ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal(["TM001"], Record(b).ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal(["00.png: 제목 「손으로 그린 상자」 — 같이 고른 다른 제목·글과 겹쳐 보내지 않았다냥."], ran.Outcome.Warnings);
    }

    [Theory]
    [InlineData(false, "T001", "제목 「손으로 그린 상자」")]   // 찾은 상자가 앞
    [InlineData(true, "TM001", "제목 「タイ」")]   // 손 상자가 앞
    public async Task Run_WindowSend_DrawnBoxOverFoundBox_NoStrayRefusal_OverlapErased(bool drawnFirst, string sent, string skipped)
    {
        // 같이 보내 겹쳐 빠진 상자는 남은 것의 지우기가 비켜 둘 곁 상자가 아님 — 앞의 것이 '지울 자리 없음'으로 거절되지 않고, 받은 쪽이 겹친 자리의 원문까지 지움
        using var t = new TempDir();
        var part = new SfxBox(200, 400 / 3.0, 300, 100);   // 쪽 픽셀 (40,40)–(100,70) — 제목 획의 왼쪽 일부
        var a = Page(t, 0, r => r with { Regions = [new TextRegion("T001", TextKind.Title, part, "タイ")], ManualRegions = [new TextRegion("TM001", TextKind.Title, TitleBox)] });
        TextSend found = new(a, "T001", TextKind.Title, part, "タイ", false, false), drawn = new(a, "TM001", TextKind.Title, TitleBox, null, false, false);

        var ran = await Run(t, [a], drawnFirst ? [drawn, found] : [found, drawn]);

        Assert.Equal((1, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Empty(Record(a).Refused);
        Assert.Equal([sent], Record(a).ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal([$"00.png: {skipped} — 같이 고른 다른 제목·글과 겹쳐 보내지 않았다냥."], ran.Outcome.Warnings);
        Assert.Equal(255, Blue(a.OutPath, 44, 66));   // 겹친 자리의 원문 획도 지워짐
    }

    [Fact]
    public async Task Run_WindowSend_PartlyOverlappingSkippedBox_DoesNotShieldTheOriginal()
    {
        // 뒤에 고른 작은 상자가 앞의 큰 상자에 일부만 걸쳐 빠져도(작은 상자 쪽에서만 겹침) 큰 상자의 지우기가 그 자리를 비켜 가지 않음
        using var t = new TempDir();
        var corner = new SfxBox(750, 1000 / 3.0, 200, 400 / 3.0);   // 쪽 픽셀 (150,100)–(190,140) — 제목 상자(…180, …120)에 일부만 걸침
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = null }], ManualRegions = [new TextRegion("TM001", TextKind.Art, corner)] },
            paint: m => m.Rectangle(new Rect(155, 102, 20, 15), Scalar.All(Ink), -1));   // 두 상자가 겹친 자리의 원문 획

        var ran = await Run(t, [a], [Window(a), new TextSend(a, "TM001", TextKind.Art, corner, null, false, false)]);

        Assert.Equal((1, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(["T001"], Record(a).ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal(255, Blue(a.OutPath, 165, 110));   // 겹친 자리의 원문 획도 지워짐
    }

    [Fact]
    public async Task Run_WindowSend_SmallBoxFirstThenRefusedBigBox_OverlapStillErased()
    {
        // 같이 보내 서로 겹친 것은 곁 상자로 안 둠 — 먼저 받은 작은 상자의 지우기가 뒤에 거절된 큰 상자의 원문도 겹친 자리에서 지움 (알고 둔 맞바꿈: 비켜 두면 작은 상자가 지울 자리를 잃고 거절됨)
        using var t = new TempDir();
        var corner = new SfxBox(750, 1000 / 3.0, 200, 400 / 3.0);   // 쪽 픽셀 (150,100)–(190,140) — 제목 상자(…180, …120)에 일부만 걸침
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Hints = null }], ManualRegions = [new TextRegion("TM001", TextKind.Art, corner)] },
            paint: m => m.Rectangle(new Rect(155, 102, 20, 15), Scalar.All(Ink), -1));   // 두 상자가 겹친 자리의 원문 획
        var texts = new FakeTexts { Answer = (page, x) => x.RegionId == "T001" ? FakeTexts.Miss(x, true, "ChatGPT가 읽을 글이 없다고 답했다냥.") : FakeTexts.Good(page, x) };

        var ran = await Run(t, [a], [new TextSend(a, "TM001", TextKind.Art, corner, null, false, false), Window(a)], texts: texts);

        Assert.Equal((1, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["TM001"], Record(a).ResolvedRegions.Select(d => d.RegionId));
        Assert.Equal(255, Blue(a.OutPath, 156, 104));   // 거절된 제목의 겹친 자리 원문도 지워짐 (그린 네모 밖)
    }

    [Fact]
    public async Task Run_WindowSendOfRefused_ClearsTheRefusal()
    {
        // 거절된 자리를 창에서 다시 보내 넣으면 그 자리의 거절 기록은 지움 (다른 자리의 것은 둠)
        using var t = new TempDir();
        var a = Page(t, 0, r => r with
        {
            Refused = [new TextRefusal(TitleBox, "거절", DateTime.UnixEpoch), new TextRefusal(new SfxBox(100, 800, 200, 100), "다른 자리", DateTime.UnixEpoch)],
        });

        var ran = await Run(t, [a], [Window(a)]);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal(["다른 자리"], Record(a).Refused.Select(f => f.Reason));
    }

    [Fact]
    public async Task Run_WindowSend_OnTurnedOffRecord_TurnsItOn()
    {
        // 꺼 둔 글 기록(번역본 가져오기)도 창에서 보내면 다시 얹음
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Off = true });

        var ran = await Run(t, [a], [Window(a)]);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.False(Record(a).Off);
        Assert.Equal(17, Blue(a.OutPath, 100, 75));
    }

    [Fact]
    public async Task Run_Redo_ReplacesOld()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        await Run(t, [a]);   // 자동으로 끝남 — 그림·지운 조각
        Assert.True(File.Exists(LayerPath(a)) && File.Exists(PatchPath(a)));
        var texts = new FakeTexts { Answer = (_, x) => new([(x.RegionId, FakeTexts.Item("새 제목"))], [], []) };

        var ran = await Run(t, [a], [Window(a, redo: true)], new TextRunOptions(false, false), texts);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        var saved = Record(a);
        var block = saved.Blocks.Single();
        Assert.Equal(("txt-T001", "새 제목", null), (block.Id, block.Translation, block.Layer));
        Assert.Equal([("T001", false)], saved.ResolvedRegions.Select(d => (d.RegionId, d.Auto)));
        Assert.Empty(saved.ErasePatches);
        Assert.False(File.Exists(LayerPath(a)));
        Assert.False(File.Exists(PatchPath(a)));
    }

    [Fact]
    public async Task Run_RedoThatFails_KeepsTheEarlierResult_AndSaysSo()
    {
        // 끝난 제목을 다시 보냈는데 그린 글자가 끝내 다르면 앞 결과가 그대로 남음 — 경고도 원문이 아니라 앞 결과를 뒀다고 함
        using var t = new TempDir();
        var a = Page(t, 0);
        await Run(t, [a]);   // 자동으로 끝남 — 그림·지운 조각
        byte[] layer = File.ReadAllBytes(LayerPath(a)), patch = File.ReadAllBytes(PatchPath(a)), result = File.ReadAllBytes(a.OutPath);
        var images = new FakeImages { Readback = _ => FakeImages.Read("T001", "제목목") };

        var ran = await Run(t, [a], [Window(a, redo: true)], images: images);

        Assert.Equal((0, 1, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["00.png: 제목 「タイトル」 — 앞 결과를 그대로 뒀다냥: 그린 글자가 번역과 달라 넣지 않았다냥 (읽힌 글: 제목목) — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
        Assert.Equal("txt-T001", Record(a).Blocks.Single().Id);
        Assert.Equal(layer, File.ReadAllBytes(LayerPath(a)));
        Assert.Equal(patch, File.ReadAllBytes(PatchPath(a)));
        Assert.Equal(result, File.ReadAllBytes(a.OutPath));
    }

    [Fact]
    public async Task Run_Redo_OldLayerHeldByAnotherProgram_StillReplaced()
    {
        // 다시 보내기가 옛 그림 파일을 갈아 끼울 때 다른 프로그램(동기화·백신)이 그 파일을 쥐어 바꿔치기가 막혀도 다시 해 보고 제자리에 써서 넣음 — 번역·그림·지우기를 버리지 않게
        using var t = new TempDir();
        var a = Page(t, 0);
        await Run(t, [a]);   // 자동으로 끝남 — 그림·지운 조각

        TextRunOutcome outcome;
        using (new FileStream(LayerPath(a), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            outcome = (await Run(t, [a], [Window(a, redo: true)])).Outcome;

        Assert.Equal((1, 0, 0, false, null), Counts(outcome));
        Assert.Equal([("T001", false)], Record(a).ResolvedRegions.Select(d => (d.RegionId, d.Auto)));
    }

    [Fact]
    public async Task Run_RedoWithSmallerBox_UnhidesTheDialogueItNoLongerCovers()
    {
        // 큰 상자로 보내 숨긴 대사는 그 대사와 안 겹치는 작은 상자로 다시 보내면 되살아남 — 옛 결과가 숨긴 기록도 빠짐
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);
        await Run(t, [a], [Window(a)]);   // 큰 상자로 보내 대사를 숨김
        Assert.True(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        var lower = new SfxBox(100, 300, 800, 100);   // 쪽 픽셀 (20,90)–(180,120) — 대사(…70)와 안 겹침

        var ran = await Run(t, [a], [new TextSend(a, "T001", TextKind.Title, lower, "タイトル", false, true)], new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.False(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        Assert.Empty(Record(a).HiddenDialogue);
        Assert.Equal(lower, Record(a).Blocks.Single().Box);
    }

    [Fact]
    public async Task Run_RedoStillOverTheDialogue_KeepsItHiddenOnce()
    {
        // 다시 보낸 상자가 여전히 대사를 덮으면 그대로 숨기고 그 결과의 숨긴 기록은 하나로 갈아 끼움
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);
        await Run(t, [a], [Window(a)]);

        var ran = await Run(t, [a], [Window(a, redo: true)], new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.True(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        var hidden = Record(a).HiddenDialogue.Single();
        Assert.Equal(("txt-T001", "あ"), (hidden.BlockId, hidden.SourceText));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Run_RedoWithTheHiddenDialogueGoneFromTheLettering_KeepsItsRecordOnlyWhileTheBoxStillCoversIt(bool stillOver)
    {
        // 숨긴 대사를 지금 식자 정보에서 못 찾은 다시 보내기(번역 실패로 블록 없이 다시 지은 식자 정보 등)는 새 상자가 그 자리를 여전히 덮을 때만 숨긴 기록을 남김 — 다음 번역이 다시 숨기게
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);
        await Run(t, [a], [Window(a)]);   // 큰 상자로 보내 대사를 숨김
        (LetterSidecar.Load(a.OutPath)! with { Blocks = [] }).Save(a.OutPath);   // 숨긴 대사가 식자 정보에서 사라짐
        var box = stillOver ? TitleBox : new SfxBox(100, 300, 800, 100);   // 아래 상자는 쪽 픽셀 (20,90)–(180,120) — 대사(…70)와 안 겹침

        var ran = await Run(t, [a], [new TextSend(a, "T001", TextKind.Title, box, "タイトル", false, true)], new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        (string, string)[] want = stillOver ? [("txt-T001", "あ")] : [];
        Assert.Equal(want, Record(a).HiddenDialogue.Select(h => (h.BlockId, h.SourceText)));
    }

    [Fact]
    public async Task Run_RedoUnhiding_UnpinnedPage_KeepsOtherBubbleSizes()
    {
        // 다시 보내 숨긴 대사를 되살릴 때도 쪽 공통 글자 크기를 먼저 붙듦 — 손대지 않은 풍선 크기가 안 바뀌게
        using var t = new TempDir();
        var page = TallPage(t);
        var s = FitSettings(t);
        await Run(t, [page], [new TextSend(page, "T001", TextKind.Title, TallTitle, "タイトル", false, false)], settings: s);
        var hidden = LetterSidecar.Load(page.OutPath)! with { CommonSize = 0 };
        hidden.Save(page.OutPath);
        var before = Sizes(hidden, hidden.Blocks, 0, s);
        // 붙들지 않고 되살리면 다른 풍선이 바뀌는 쪽인지 먼저 봄
        var unpinned = Sizes(hidden, [hidden.Blocks[0] with { Hidden = false }, .. hidden.Blocks.Skip(1)], 0, s);
        Assert.NotEqual(before.Skip(1), unpinned.Skip(1));
        var away = new SfxBox(150, 300, 700, 50);   // 쪽 픽셀 (150,450)–(850,525) — 어느 대사와도 안 겹침

        var ran = await Run(t, [page], [new TextSend(page, "T001", TextKind.Title, away, "タイトル", false, true)], new TextRunOptions(false, false), settings: s);

        Assert.Equal(1, ran.Outcome.Done);
        var redone = LetterSidecar.Load(page.OutPath)!;
        Assert.False(redone.Blocks[0].Hidden);
        Assert.True(redone.CommonSize > 0);
        Assert.Equal(before.Skip(1), Sizes(redone, redone.Blocks, redone.CommonSize, s).Skip(1));
    }

    [Fact]
    public async Task Run_RedoWithNothingHiddenOrToHide_LeavesTheLetteringAsItWas()
    {
        // 옛 결과가 숨긴 것도 새로 숨길 것도 없는 다시 보내기는 식자 정보를 그대로 둠 (쪽 공통 크기를 붙들지 않음)
        using var t = new TempDir();
        var a = Page(t, 0);
        await Run(t, [a]);   // 자동으로 끝남 — 대사를 안 숨김
        var json = LetterSidecar.JsonPathFor(a.OutPath);
        var before = Sha(json);

        var ran = await Run(t, [a], [Window(a, redo: true)], new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(0, LetterSidecar.Load(a.OutPath)!.CommonSize);
        Assert.Equal(before, Sha(json));
    }

    [Fact]
    public async Task Run_DoneWithoutRedo_NotSentAgain()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        await Run(t, [a]);
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a], [Window(a)]);   // 끝난 것을 다시 보내기 표시 없이

        Assert.Empty(ran.Texts.Calls);
        Assert.Equal(0, ran.Texts.Starts);
        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(before, Snapshot(t.Root));
    }

    [Theory]
    [InlineData(TextKind.Title, "タイトル", null, "제목 「タイトル」")]
    [InlineData(TextKind.Art, "看板", "別の字", "그림 속 글 「看板」")]   // 읽은 글이 답의 원문보다 먼저
    [InlineData(TextKind.Title, "魔王城の勇者と七人の仲間たち", null, "제목 「魔王城の勇者と七人の仲間…」")]   // 앞 12자만
    [InlineData(TextKind.Title, "𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷", null, "제목 「𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷𠮷…」")]   // 글자를 반으로 가르지 않음
    [InlineData(TextKind.Title, " 魔王\n城　の ", null, "제목 「魔王 城 の」")]   // 줄바꿈·빈칸은 한 칸
    [InlineData(TextKind.Title, null, "タイトル", "제목 「タイトル」")]   // 읽은 글이 없으면 답의 원문
    [InlineData(TextKind.Art, " ", null, "그림 속 글 「손으로 그린 상자」")]   // 둘 다 없으면 손 상자
    public void Label_KindAndTheFirstCharsOfTheText(string kind, string? recognized, string? source, string want)
    {
        // 경고는 창에 안 보이는 후보 id 대신 종류와 읽은 글로 대상을 가리킴
        var send = new TextSend(new SfxPageRef("out.png", "src.png", 0), "TM001", kind, TitleBox, recognized, false, false);

        Assert.Equal(want, TextSendRun.Label(send, source));
    }

    [Fact]
    public async Task Run_MovedFoundBox_WarningsBeforeTranslatingNameTheFoundText()
    {
        // 사용자가 옮긴 찾은 상자는 보낸 것에 읽은 글이 없어도 번역 전 경고가 기록의 후보 글로 가리킴 (손으로 그린 상자로 안 부름 — 창에서 찾을 수 있게)
        using var t = new TempDir();
        var done = Page(t, 0, r => r with
        {
            ResolvedRegions = [new TextResolved("T001", "txt-T001", false, DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("txt-T001", "T001", TitleBox, "タイトル", "제목")],
        });
        var strip = new SfxBox(0, 0, 1000, 20);
        var tooLong = Page(t, 1, r => r with { Regions = [new TextRegion("T001", TextKind.Art, new SfxBox(100, 100, 800, 100), "看板")] });
        var moved = new SfxBox(150, 120, 700, 280);

        var ran = await Run(t, [done, tooLong], [new TextSend(done, "T001", TextKind.Title, moved, null, false, false), new TextSend(tooLong, "T001", TextKind.Art, strip, null, false, false)]);

        Assert.Equal((0, 1, 1, false, null), Counts(ran.Outcome));
        Assert.Equal(["00.png: 제목 「タイトル」 — 이미 끝나 다시 보내지 않았다냥.", "01.png: 그림 속 글 「看板」 — 원문 그대로 뒀다냥: 상자가 너무 길쭉해 지울 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥"],
            ran.Outcome.Warnings);
    }

    [Theory]
    [InlineData("sexual", false, false, "ChatGPT가 성인 내용이라 그림을 막았다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("refused", true, false, "ChatGPT가 그림을 내지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("NoFit", true, false, "지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("NoFit", false, false, "지운 바탕이 원본과 안 맞아 넣지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("Misaligned", true, false, "지운 바탕이 원본과 안 맞아 넣지 않았다냥 — ⚙ 설정의 '지운 바탕이 원본과 어긋나도 제목 넣기'를 켜면 넣는다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("Misaligned", false, false, "지운 바탕이 원본과 안 맞아 넣지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("Unchanged", true, false, "ChatGPT가 원문을 지우지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("Uncovered", false, false, "받은 그림을 쓸 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("ShapeMismatch", false, false, "받은 그림을 쓸 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("TooLong", true, false, "상자가 너무 길쭉해 지울 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("NoRoom", false, false, "가림·다른 결과를 빼면 지울 자리가 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥")]
    [InlineData("none", false, false, "건너뛴 까닭 — 🔊 창에서 다시 보낼 수 있다냥")]     // 지우기 걸음의 까닭 없는 실패는 그 글 그대로 (내장 지우기의 글자 못 찾음 등)
    [InlineData("none", false, true, "받은 그림을 쓸 수 없었다냥 — 🔊 창에서 다시 보낼 수 있다냥")]   // 그림 걸음의 까닭 없는 실패는 효과음 글 대신
    public void Why_RefusalShownWithTheNextStep(string what, bool offerPlacing, bool drawing, string want)
    {
        // 그림·지우기 거절의 경고는 효과음 글·서버 로그 대신 글 길의 까닭과 다음 할 일 — 설정 안내는 그 설정이 넣어 줄 대상에만
        Exception ex = what switch
        {
            "sexual" => new SfxImageRefusedException("그림 도구가 효과음 그림을 내지 않았다냥: moderation_blocked sexual …", true),
            "refused" => new SfxImageRefusedException("그림 도구가 효과음 그림을 내지 않았다냥: server log …", false),
            "none" => new SfxDrawException("건너뛴 까닭"),
            _ => new SfxDrawException("건너뛴 까닭") { Skip = Enum.Parse<SfxEraseSkip>(what) },
        };

        Assert.Equal(want, TextSendRun.Why(ex, offerPlacing, drawing));
    }

    // ── 자동 ──

    [Fact]
    public async Task Run_Auto_DismissesPendingSfx()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        SfxSidecar.Write(a.OutPath, SfxSidecar.For(a.Source) with
        {
            Regions = [new SfxRegion("FX001", new SfxBox(150, 150, 200, 100), 0.9), new SfxRegion("FX002", new SfxBox(100, 800, 100, 100), 0.9)],
        });

        var ran = await Run(t, [a]);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal(["FX001"], SfxSidecar.Load(a.OutPath, a.Source)!.DismissedRegionIds);
    }

    [Fact]
    public async Task Run_Auto_DoesNotHideDialogue()
    {
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);

        var ran = await Run(t, [a]);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.False(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        Assert.Empty(Record(a).HiddenDialogue);
    }

    [Theory]
    [InlineData("added")]
    [InlineData("edited")]
    [InlineData("moved")]
    public async Task Run_Auto_OverDialogueEditedSinceTranslating_SkippedWithoutRefusal(string edit)
    {
        // 번역 뒤에 결과 창에서 넣거나 고친 대사가 자동 제목과 겹치면 자동으로 안 넣음 — 거절로도 안 남겨 🔊 창 후보로 둠 (번역 때 고르기와 같은 규칙)
        using var t = new TempDir();
        var block = edit switch
        {
            "edited" => Over with { Machine = "기계 번역" },
            "moved" => Over with { ManualRect = true },
            _ => Over with { Added = true },
        };
        var a = Page(t, 0, dialogue: block);
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a]);

        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Equal(before, Snapshot(t.Root));
        Assert.Equal(["00.png: 제목 「タイトル」 — 고치거나 넣은 대사와 겹쳐 자동으로 넣지 않았다냥 — 🔊 창에서 보낼 수 있다냥"], ran.Outcome.Warnings);
        Assert.Single(TextSendRun.AutoSends([a]));   // 거절로 안 남아 후보 그대로
    }

    [Theory]
    [InlineData("hidden", false)]   // 숨긴 대사는 안 봄
    [InlineData("sfx", false)]   // 효과음 블록은 안 봄
    [InlineData("added", true)]   // 창에서 보낸 것은 그 대사를 숨기고 넣음
    public async Task Run_EditedDialogueThatDoesNotBlock_Placed(string edit, bool window)
    {
        // 숨긴 대사·효과음 블록은 자동을 안 막고, 창에서 보낸 것은 겹친 대사를 숨기고 넣음
        using var t = new TempDir();
        var block = edit switch
        {
            "hidden" => Over with { Added = true, Hidden = true },
            "sfx" => Over with { Added = true, Sfx = true },
            _ => Over with { Added = true },
        };
        var a = Page(t, 0, dialogue: block);

        var ran = await Run(t, [a], window ? [Window(a)] : null);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["T001"], Record(a).ResolvedRegions.Select(d => d.RegionId));
    }

    [Theory]
    [InlineData("sfx")]
    [InlineData("text")]
    public async Task Run_Auto_OverFinishedSfxOrText_SkippedWithoutRefusal(string what)
    {
        // 자동 제목도 끝난 효과음·다른 후보의 끝난 글 결과와 겹치면 안 넣음 (두 그림이 포개지지 않게) — 거절로 안 남겨 🔊 창 후보로 둠
        using var t = new TempDir();
        var spot = new SfxBox(150, 150, 200, 100);
        var a = what == "text"
            ? Page(t, 0, r => r with
            {
                Regions = [.. r.Regions, new TextRegion("T002", TextKind.Art, spot, "看板")],
                ResolvedRegions = [new TextResolved("T002", "txt-T002", false, DateTime.UnixEpoch)],
                Blocks = [new SfxBlock("txt-T002", "T002", spot, "看板", "간판")],
            })
            : Page(t, 0);
        if (what == "sfx")
            SfxSidecar.Write(a.OutPath, SfxSidecar.For(a.Source) with
            {
                Regions = [new SfxRegion("FX001", spot, 0.9)],
                ResolvedRegions = [new SfxResolved("FX001", "sfx-FX001", DateTime.UnixEpoch)],
                Blocks = [new SfxBlock("sfx-FX001", "FX001", spot, "ドン", "쾅")],
            });
        var before = Snapshot(t.Root);

        var ran = await Run(t, [a]);

        Assert.Equal((0, 0, 1, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        Assert.Equal(before, Snapshot(t.Root));
        Assert.Equal([what == "sfx" ? "00.png: 제목 「タイトル」 — 끝난 효과음과 겹쳐 보내지 않았다냥." : "00.png: 제목 「タイトル」 — 끝난 제목·글과 겹쳐 보내지 않았다냥."],
            ran.Outcome.Warnings);
        Assert.Single(TextSendRun.AutoSends([a]));   // 거절로 안 남아 후보 그대로
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_OverOnlyTheWidenedCanvasOfAFinishedText_AutoSentWindowSkipped(bool window)
    {
        // 자동은 고를 때(TitleSend.Choose)처럼 끝난 글을 원문 상자로 봄 — 넓힌 캔버스의 빈 띠에만 걸친 제목도 보냄, 창에서 보내면 그린 상자도 봄
        using var t = new TempDir();
        var a = Page(t, 0, r => r with
        {
            Regions = [.. r.Regions, new TextRegion("T002", TextKind.Art, new SfxBox(100, 500, 800, 200), "看板")],
            ResolvedRegions = [new TextResolved("T002", "txt-T002", false, DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("txt-T002", "T002", new SfxBox(100, 300, 800, 400), "看板", "간판", SourceBox: new SfxBox(100, 500, 800, 200))],
        });

        var ran = await Run(t, [a], window ? [Window(a)] : null);

        Assert.Equal(window ? 0 : 1, ran.Texts.Calls.Count);
        Assert.Equal(window, ran.Outcome.Warnings.Contains("00.png: 제목 「タイトル」 — 끝난 제목·글과 겹쳐 보내지 않았다냥."));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_OverOnlyTheSourceBoxOfAFinishedSfx_AutoSentWindowSkipped(bool window)
    {
        // 자동은 고를 때처럼 끝난 효과음을 그린 상자로만 봄, 창에서 보내면 원문 상자도 봄
        using var t = new TempDir();
        var a = Page(t, 0);
        var spot = new SfxBox(150, 150, 200, 100);
        SfxSidecar.Write(a.OutPath, SfxSidecar.For(a.Source) with
        {
            Regions = [new SfxRegion("FX001", spot, 0.9)],
            ResolvedRegions = [new SfxResolved("FX001", "sfx-FX001", DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("sfx-FX001", "FX001", new SfxBox(100, 800, 200, 100), "ドン", "쾅", SourceBox: spot)],
        });

        var ran = await Run(t, [a], window ? [Window(a)] : null);

        Assert.Equal(window ? 0 : 1, ran.Texts.Calls.Count);
        Assert.Equal(window, ran.Outcome.Warnings.Contains("00.png: 제목 「タイトル」 — 끝난 효과음과 겹쳐 보내지 않았다냥."));
    }

    // ── 되돌리기와 자동 목록 ──

    [Fact]
    public async Task Revert_RemovesResultUnhidesDialogueAndBlocksAuto()
    {
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);
        await Run(t, [a], [Window(a)]);   // 창에서 보내 겹친 대사를 숨김
        Assert.True(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        Assert.Equal(255, Blue(a.OutPath, 44, 66));   // 지워진 원문 획

        TextSendRun.Revert(a.OutPath, a.Source, "T001", Settings(t));

        var saved = Record(a);
        Assert.Empty(saved.Blocks);
        Assert.Empty(saved.ResolvedRegions);
        Assert.Empty(saved.ErasePatches);
        Assert.Empty(saved.HiddenDialogue);
        var refusal = saved.Refused.Single();
        Assert.Equal((TitleBox, "되돌림"), (refusal.Box, refusal.Reason));
        Assert.False(File.Exists(LayerPath(a)));
        Assert.False(File.Exists(PatchPath(a)));
        Assert.False(LetterSidecar.Load(a.OutPath)!.Blocks.Single().Hidden);
        Assert.Empty(TextSendRun.AutoSends([a]));   // 자동 후보였지만 다음부터 안 보냄
        Assert.Equal(Ink, Blue(a.OutPath, 44, 66));   // 결과물에 원문이 돌아옴
    }

    [Fact]
    public async Task Revert_UnhidesOnlyTheDialogueItHid()
    {
        // 사용자가 따로 숨긴 같은 원문의 대사(앞 차례)는 그대로 숨김 — 상자가 같은 것만 되살림
        using var t = new TempDir();
        var a = Page(t, 0, blocks: [Far with { Hidden = true }, Over]);
        await Run(t, [a], [Window(a)]);

        TextSendRun.Revert(a.OutPath, a.Source, "T001", Settings(t));

        Assert.Equal([true, false], LetterSidecar.Load(a.OutPath)!.Blocks.Select(b => b.Hidden));
    }

    [Fact]
    public async Task Revert_RenderFails_LeavesPageAsWas()
    {
        // 되돌리던 중 결과물을 못 바꾸면 글 기록·식자 정보·층 그림·조각을 다 전 그대로 둠 — 기록에서만 결과가 빠지고 결과물에는 제목이 남는 어긋남이 없게
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Over);
        await Run(t, [a], [Window(a)]);   // 창에서 보내 겹친 대사를 숨김
        var before = Snapshot(t.Root);

        using (new FileStream(a.OutPath, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => TextSendRun.Revert(a.OutPath, a.Source, "T001", Settings(t)));

        Assert.Equal(before, Snapshot(t.Root));
    }

    [Fact]
    public async Task Run_WindowSendHidingDialogue_KeepsOtherBubbleSizes()
    {
        // 겹친 대사를 숨겨도(되돌려 되살려도) 손대지 않은 풍선의 글자 크기는 그대로 — 숨기기 전에 쪽 공통 크기를 붙듦
        using var t = new TempDir();
        var page = TallPage(t);
        var s = FitSettings(t);
        var letter = LetterSidecar.Load(page.OutPath)!;
        var before = Sizes(letter, letter.Blocks, 0, s);
        // 붙들지 않고 숨기면 다른 풍선이 바뀌는 쪽인지 먼저 봄 (이 시험이 뜻이 있게)
        var unpinned = Sizes(letter, [letter.Blocks[0] with { Hidden = true }, .. letter.Blocks.Skip(1)], 0, s);
        Assert.NotEqual(before.Skip(1), unpinned.Skip(1));

        var ran = await Run(t, [page], [new TextSend(page, "T001", TextKind.Title, TallTitle, "タイトル", false, false)], settings: s);

        Assert.Equal(1, ran.Outcome.Done);
        var sent = LetterSidecar.Load(page.OutPath)!;
        Assert.True(sent.Blocks[0].Hidden);
        Assert.True(sent.CommonSize > 0);
        Assert.Equal(before.Skip(1), Sizes(sent, sent.Blocks, sent.CommonSize, s).Skip(1));

        TextSendRun.Revert(page.OutPath, page.Source, "T001", s);

        var reverted = LetterSidecar.Load(page.OutPath)!;
        Assert.False(reverted.Blocks[0].Hidden);
        Assert.Equal(before, Sizes(reverted, reverted.Blocks, reverted.CommonSize, s));
    }

    [Fact]
    public async Task Revert_UnpinnedPage_KeepsOtherBubbleSizes()
    {
        // 쪽 공통 크기가 안 붙들린 쪽(0)에서 숨긴 대사를 되살려도 손대지 않은 풍선은 그대로 — 되살리기 전에 붙듦
        using var t = new TempDir();
        var page = TallPage(t);
        var s = FitSettings(t);
        await Run(t, [page], [new TextSend(page, "T001", TextKind.Title, TallTitle, "タイトル", false, false)], settings: s);
        var hidden = LetterSidecar.Load(page.OutPath)! with { CommonSize = 0 };
        hidden.Save(page.OutPath);
        var before = Sizes(hidden, hidden.Blocks, 0, s);
        // 붙들지 않고 되살리면 다른 풍선이 바뀌는 쪽인지 먼저 봄
        var unpinned = Sizes(hidden, [hidden.Blocks[0] with { Hidden = false }, .. hidden.Blocks.Skip(1)], 0, s);
        Assert.NotEqual(before.Skip(1), unpinned.Skip(1));

        TextSendRun.Revert(page.OutPath, page.Source, "T001", s);

        var reverted = LetterSidecar.Load(page.OutPath)!;
        Assert.False(reverted.Blocks[0].Hidden);
        Assert.True(reverted.CommonSize > 0);
        Assert.Equal(before.Skip(1), Sizes(reverted, reverted.Blocks, reverted.CommonSize, s).Skip(1));
    }

    [Fact]
    public void AutoSends_OnlyAutoNotDoneNotRefused()
    {
        using var t = new TempDir();
        var edited = new SfxBox(500, 850, 300, 100);
        var a = Page(t, 0, r => r with
        {
            Regions =
            [
                new TextRegion("T001", TextKind.Title, TitleBox, "タイトル", Auto: true, TitlePage: true),
                new TextRegion("T002", TextKind.Title, new SfxBox(100, 500, 300, 100), "済み", Auto: true),
                new TextRegion("T003", TextKind.Title, new SfxBox(500, 500, 300, 100), "拒否", Auto: true),
                new TextRegion("T004", TextKind.Art, new SfxBox(100, 700, 300, 100), "看板"),
                new TextRegion("T005", TextKind.Title, new SfxBox(500, 700, 300, 100), "除外", Auto: true),
                new TextRegion("T006", TextKind.Title, new SfxBox(500, 800, 300, 100), "直した", Auto: true),
            ],
            RegionOverrides = [new SfxRegionOverride("T006", edited, DateTime.UnixEpoch)],
            ResolvedRegions = [new TextResolved("T002", "txt-T002", true, DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("txt-T002", "T002", new SfxBox(100, 500, 300, 100), "済み", "끝")],
            Refused = [new TextRefusal(new SfxBox(500, 500, 300, 100), "거절", DateTime.UnixEpoch)],
            DismissedRegionIds = ["T005"],
        });
        var b = Page(t, 1, r => r with { Regions = [r.Regions[0] with { Auto = false }] });
        var broken = Page(t, 2);
        File.WriteAllText(TextSidecar.JsonPathFor(broken.OutPath), "{ broken");

        var sends = TextSendRun.AutoSends([a, b, broken]);

        Assert.Equal(
        [
            new TextSend(a, "T001", TextKind.Title, TitleBox, "タイトル", true, false),
            new TextSend(a, "T006", TextKind.Title, edited, null, true, false),
        ], sends);
    }

    [Fact]
    public void AutoSends_SkipsTurnedOffRecord()
    {
        // 번역본 가져오기가 꺼 둔 기록은 자동으로 안 보냄 (넣으면 그 쪽의 글 층이 다 다시 켜짐)
        using var t = new TempDir();
        var off = Page(t, 0, r => r with { Off = true });
        var on = Page(t, 1);

        var sends = TextSendRun.AutoSends([off, on]);

        Assert.Equal([on], sends.Select(x => x.Page));
    }

    [Fact]
    public async Task Commit_WritesTheTargetLanguage()
    {
        // 넣은 결과의 목표 언어를 기록에 적음 (다음 작업이 다른 언어로 넣은 것을 알게)
        using var t = new TempDir();
        var a = Page(t, 0);
        var s = Settings(t);
        s.TranslateTarget = "en";

        var ran = await Run(t, [a], settings: s);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Equal("en", Record(a).Target);
        Assert.Equal(["en"], Record(a).ResolvedRegions.Select(d => d.Target));   // 결과마다도 적음
    }

    [Fact]
    public async Task Run_ResendOneOfTwoInTheNewLanguage_TheOtherStaysMarked()
    {
        // 한국어로 넣은 제목 둘 가운데 하나만 영어로 다시 넣어도 남은 하나는 '다른 언어' 그대로 (결과마다 넣은 언어를 적음)
        using var t = new TempDir();
        var sub = new SfxBox(100, 700, 300, 100);
        var a = Page(t, 0, r => r with { Regions = [.. r.Regions, new TextRegion("T002", TextKind.Title, sub, "副題")] });
        var en = Settings(t);
        en.TranslateTarget = "en";
        var first = await Run(t, [a], [Window(a), new TextSend(a, "T002", TextKind.Title, sub, "副題", false, false)], new TextRunOptions(false, false));
        Assert.Equal(2, first.Outcome.Done);

        var ran = await Run(t, [a], [Window(a, redo: true)], new TextRunOptions(false, false), settings: en);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal([("T001", false), ("T002", true)], TextPending.Of(Record(a), [], "en").Select(c => (c.RegionId, c.OtherLanguage)));
        Assert.Equal(1, TextSendRun.JobNotes([a], "en", false).OtherLanguage);
    }

    [Fact]
    public async Task Commit_OldResultWithoutItsLanguage_StaysMarkedAfterAnotherLanguageIsCommitted()
    {
        // 결과마다 언어 칸이 없던 옛 결과(T001)는 기록의 언어(ko)로 읽힘 — 같은 쪽에 다른 언어(en)로 하나를 넣어도 옛 결과의 '다른 언어' 표시가 안 바뀜 (그 결과에 그때 기록의 언어를 적어 둠)
        using var t = new TempDir();
        var sub = new SfxBox(100, 700, 300, 100);
        var third = new SfxBox(600, 700, 300, 100);
        var a = Page(t, 0, r => r with
        {
            Regions = [.. r.Regions, new TextRegion("T002", TextKind.Title, sub, "副題"), new TextRegion("T003", TextKind.Title, third, "作者")],
            ResolvedRegions = [new TextResolved("T001", "txt-T001", true, DateTime.UnixEpoch), new TextResolved("T002", "txt-T002", false, DateTime.UnixEpoch, "ko")],
            Blocks = [new SfxBlock("txt-T001", "T001", TitleBox, "タイトル", "제목"), new SfxBlock("txt-T002", "T002", sub, "副題", "부제")],
            Target = "ko",
        });
        var en = Settings(t);
        en.TranslateTarget = "en";
        Assert.Equal(2, TextSendRun.JobNotes([a], "en", false).OtherLanguage);

        var ran = await Run(t, [a], [new TextSend(a, "T003", TextKind.Title, third, "作者", false, false)], new TextRunOptions(false, false), settings: en);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal([("T001", true), ("T002", true), ("T003", false)], TextPending.Of(Record(a), [], "en").Select(c => (c.RegionId, c.OtherLanguage)));
        Assert.Equal(2, TextSendRun.JobNotes([a], "en", false).OtherLanguage);
        Assert.Equal(["ko", "ko", "en"], Record(a).ResolvedRegions.Select(d => d.Target));
    }

    [Fact]
    public void JobNotes_OtherLanguage_FinishedResultsOfAnotherLanguage_NotSentAgain()
    {
        // 작업 끝 알림용 — 다른 언어로 끝난 결과만 셈 (옛 기록·꺼진 기록·깨진 기록·안 끝난 후보는 안 셈), 자동으로 다시 보내지는 않음
        using var t = new TempDir();
        static TextSidecar FinishedIn(TextSidecar r, string target) => r with
        {
            ResolvedRegions = [new TextResolved("T001", "txt-T001", true, DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("txt-T001", "T001", TitleBox, "タイトル", "제목")],
            Target = target,
        };
        var ko = Page(t, 0, r => FinishedIn(r, "ko") with { Regions = [.. r.Regions, new TextRegion("T002", TextKind.Title, new SfxBox(100, 700, 300, 100), "副題", Auto: true)] });
        var en = Page(t, 1, r => FinishedIn(r, "en"));
        var old = Page(t, 2, r => FinishedIn(r, ""));
        var off = Page(t, 3, r => FinishedIn(r, "ko") with { Off = true });
        var broken = Page(t, 4);
        File.WriteAllText(TextSidecar.JsonPathFor(broken.OutPath), "{ broken");
        var pages = new[] { ko, en, old, off, broken };

        Assert.Equal(1, TextSendRun.JobNotes(pages, "en", false).OtherLanguage);
        Assert.Equal(2, TextSendRun.JobNotes(pages, "ja", false).OtherLanguage);   // ko·en 둘 다 다른 언어
        Assert.Equal(["T002"], TextSendRun.AutoSends(pages).Select(x => x.RegionId));   // 다른 언어로 끝난 T001은 자동으로 안 보냄
    }

    [Fact]
    public void JobNotes_TitleCandidates_FoundTitlesOnTitlePagesUpToTheJobLimit()
    {
        // 로그인이 안 된 작업의 끝 알림용 — 자동 걸음이 고를 수 있는 것만 셈: 제목 쪽에서 찾은 안 끝나고 안 거절되고 안 뺀 제목 (손 상자·종류를 제목으로 고친 그림 속 글·제목 쪽이 아닌 것·꺼진 기록·깨진 기록은 안 셈), 한 작업의 자동 상한까지
        using var t = new TempDir();
        var chosen = Page(t, 0);
        var notChosen = Page(t, 1, r => r with { Regions = [r.Regions[0] with { Auto = false }] });
        var finished = Page(t, 2, r => r with
        {
            ResolvedRegions = [new TextResolved("T001", "txt-T001", true, DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("txt-T001", "T001", TitleBox, "タイトル", "제목")],
        });
        var refused = Page(t, 3, r => r with { Refused = [new TextRefusal(TitleBox, "거절", DateTime.UnixEpoch)] });
        var dismissed = Page(t, 4, r => r with { DismissedRegionIds = ["T001"] });
        var toArt = Page(t, 5, r => r with { Regions = [r.Regions[0] with { Auto = false }], KindOverrides = [new TextKindOverride("T001", TextKind.Art, DateTime.UnixEpoch)] });
        var art = Page(t, 6, r => r with { Regions = [r.Regions[0] with { Kind = TextKind.Art, Auto = false, TitlePage = false }] });
        var off = Page(t, 7, r => r with { Off = true });
        var broken = Page(t, 8);
        File.WriteAllText(TextSidecar.JsonPathFor(broken.OutPath), "{ broken");
        var drawn = Page(t, 9, r => r with { Regions = [], ManualRegions = [new TextRegion("TM001", TextKind.Title, TitleBox)] });
        var artToTitle = Page(t, 10, r => r with
        {
            Regions = [r.Regions[0] with { Kind = TextKind.Art, Auto = false, TitlePage = false }],
            KindOverrides = [new TextKindOverride("T001", TextKind.Title, DateTime.UnixEpoch)],
        });
        var notTitlePage = Page(t, 11, r => r with { Regions = [r.Regions[0] with { Auto = false, TitlePage = false }] });
        var pages = new[] { chosen, notChosen, finished, refused, dismissed, toArt, art, off, broken, drawn, artToTitle, notTitlePage };

        Assert.Equal(2, TextSendRun.JobNotes(pages, "ko", true).TitleCandidates);
        Assert.Equal(0, TextSendRun.JobNotes(pages, "ko", false).TitleCandidates);   // 셀 때만
        Assert.Equal([chosen.OutPath], TextSendRun.AutoSends(pages).Select(x => x.Page.OutPath));   // 자동 걸음은 고른 것만 보냄
        // 한 작업에 자동으로 보낼 만큼까지
        var many = Enumerable.Range(20, TitleBudget.PerJob + 2).Select(i => Page(t, i, r => r with { Regions = [r.Regions[0] with { Auto = false }] })).ToArray();
        Assert.Equal(TitleBudget.PerJob, TextSendRun.JobNotes(many, "ko", true).TitleCandidates);
    }

    // ── 손으로 넣은 번역 ──

    /// <summary>창에서 보낸 제목 T001 — 번역을 손으로 넣음</summary>
    private static TextSend Typed(SfxPageRef p, string translation = "유료 소녀") => Window(p) with { Translation = translation };

    [Fact]
    public async Task Run_TypedTranslation_NoTranslator_DrawsAndCommitsThatText()
    {
        using var t = new TempDir();
        var a = Page(t, 0);

        var ran = await Run(t, [a], [Typed(a, "  유료 소녀 ")]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(ran.Outcome.Warnings);
        Assert.Equal(0, ran.Texts.Starts);   // 번역 세션을 안 엶
        Assert.Empty(ran.Texts.Calls);
        Assert.Equal((1, 1, 1), (ran.Images.Starts, ran.Images.Erases.Count, ran.Images.Draws.Count));
        // 지시문 — 손으로 넣은 글을 그리고 원문 글은 비움
        Assert.Contains("Render exactly \"유료 소녀\".", ran.Images.Draws[0].Prompt);
        Assert.Contains("; horizontal; sourceText=\"\";", ran.Images.Draws[0].Prompt);
        Assert.Contains("[{\"sourceText\":\"\",\"bounds\":", ran.Images.Erases[0].Prompt);
        // 그린 글자 수 확인도 손으로 넣은 글과 견줌
        Assert.Contains("written horizontally", Assert.Single(ran.Images.Readbacks).Prompt);
        // 기록 — 원문 없는 블록에 그 번역, 창에서 보낸 것
        var saved = Record(a);
        Assert.Equal(new SfxBlock("txt-T001", "T001", Lettered(TitleBox), "", "유료 소녀", new SfxLayer(true, "", "유료 소녀"), "ordinary", 1, "horizontal", TitleBox), saved.Blocks.Single());
        Assert.Equal([("T001", "txt-T001", false)], saved.ResolvedRegions.Select(d => (d.RegionId, d.BlockId, d.Auto)));
        Assert.Equal(17, Blue(a.OutPath, 100, 75));
        Assert.Equal(["제목·글을 그리는 중이다냥 (1/1)"], ran.Status);   // 번역 걸음의 상태 글이 없음
    }

    [Fact]
    public async Task Run_TypedAndUntyped_AsksTheTranslatorOnlyForTheUntyped()
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);

        var ran = await Run(t, [a, b], [Typed(a), Window(b)]);

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(1, ran.Texts.Starts);
        Assert.Equal([b.Source], ran.Texts.Calls.Select(c => c.Page.ImagePath));
        Assert.Equal(("유료 소녀", "제목"), (Record(a).Blocks.Single().Translation, Record(b).Blocks.Single().Translation));
        Assert.Equal(["제목·글을 번역하는 중이다냥 (2/2)", "제목·글을 그리는 중이다냥 (1/2)", "제목·글을 그리는 중이다냥 (2/2)"], ran.Status);
    }

    [Fact]
    public async Task Run_TypedTranslation_FontText_NeedsNoSessionAtAll()
    {
        using var t = new TempDir();
        var a = Page(t, 0);

        var ran = await Run(t, [a], [Typed(a)], new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((0, 0), (ran.Texts.Starts, ran.Images.Starts));
        var block = Record(a).Blocks.Single();
        Assert.Equal(("", "유료 소녀", null), (block.SourceText, block.Translation, block.Layer));
    }

    [Fact]
    public async Task Run_BlankTypedTranslation_AsksTheTranslator()
    {
        using var t = new TempDir();
        var a = Page(t, 0);

        var ran = await Run(t, [a], [Typed(a, " \n ")]);

        Assert.Single(ran.Texts.Calls);
        Assert.Equal("제목", Record(a).Blocks.Single().Translation);
    }

    [Theory]
    [InlineData(400, 100, 100, 600, "vertical")]     // 쪽 픽셀 20×180
    [InlineData(100, 100, 800, 300, "horizontal")]   // 160×90
    [InlineData(100, 100, 600, 400, "horizontal")]   // 120×120 — 같으면 가로
    [InlineData(100, 100, 600, 500, "vertical")]     // 0~1000으로는 가로가 길지만 쪽 픽셀로는 120×150
    public async Task Run_TypedTranslation_DirectionFromTheBoxShapeInPagePixels(double x, double y, double w, double h, string direction)
    {
        using var t = new TempDir();
        var a = Page(t, 0);
        var box = new SfxBox(x, y, w, h);

        var ran = await Run(t, [a], [Typed(a) with { Box = box }], new TextRunOptions(true, false));

        Assert.Equal((1, 0, 0), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed));
        Assert.Equal(direction, Record(a).Blocks.Single().Direction);
        Assert.Contains($"; {direction}; sourceText=\"\";", ran.Images.Draws[0].Prompt);
        Assert.Contains(direction == "vertical" ? "written vertically" : "written horizontally", ran.Images.Readbacks[0].Prompt);
    }

    [Fact]
    public async Task Run_TypedTranslation_DrawnWithAnExtraGlyph_RedrawnAgainstTheTypedText()
    {
        // 손으로 넣은 번역도 그린 글자 수를 확인함 — 다르게 읽히면 그 글을 결함으로 알려 다시 그림
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { Readback = n => n <= 2 ? FakeImages.Read("T001", "유료 소녀녀") : null };

        var ran = await Run(t, [a], [Typed(a)], images: images);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal((2, 3), (images.Draws.Count, images.Readbacks.Count));
        Assert.Contains("Observed defects: ", images.Draws[1].Prompt);
        Assert.Contains(@"필요한 문구: \""유료 소녀\""", images.Draws[1].Prompt);   // 견주는 글은 손으로 넣은 번역
        Assert.Empty(ran.Texts.Calls);
    }

    [Fact]
    public void AutoSends_CarryTheTypedTranslation()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { UserTranslations = [new("T001", " 유료 소녀 ", DateTime.UnixEpoch)] });
        var b = Page(t, 1);

        var sends = TextSendRun.AutoSends([a, b]);

        Assert.Equal(["유료 소녀", null], sends.Select(x => x.Translation));
    }

    [Fact]
    public async Task Run_Auto_UsesTheSavedTypedTranslation()
    {
        // 작업 끝 자동 걸음도 적어 둔 번역이 있으면 번역을 안 묻고 그 글로 그림
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { UserTranslations = [new("T001", "유료 소녀", DateTime.UnixEpoch)] });

        var ran = await Run(t, [a]);

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(0, ran.Texts.Starts);
        Assert.Equal(("유료 소녀", true), (Record(a).Blocks.Single().Translation, Record(a).ResolvedRegions.Single().Auto));
        Assert.Equal("유료 소녀", Record(a).UserTranslations.Single().Text);   // 적어 둔 번역은 기록에 남음
    }

    [Fact]
    public async Task Run_TypedAndUntyped_OnTheSamePage()
    {
        // 같은 쪽에 손 번역과 번역기에 물을 것이 같이 있으면 번역기는 물을 것만 받고 둘 다 넣음
        using var t = new TempDir();
        var sign = new SfxBox(100, 600, 300, 200);   // 제목 상자·대사와 안 겹침 — 쪽 픽셀 (20,180)–(80,240)
        var a = Page(t, 0, r => r with { ManualRegions = [new TextRegion("TM001", TextKind.Art, sign)] });

        var ran = await Run(t, [a], [new TextSend(a, "TM001", TextKind.Art, sign, null, false, false, "간판"), Window(a)], new TextRunOptions(false, false));

        Assert.Equal((2, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Equal(["T001"], ran.Texts.Calls.Select(c => c.Target.RegionId));
        Assert.Equal([("T001", "제목"), ("TM001", "간판")], Record(a).Blocks.Select(b => (b.RegionId, b.Translation)).OrderBy(b => b.RegionId));
        Assert.Equal(["제목·글을 번역하는 중이다냥 (2/2)"], ran.Status);
    }

    [Fact]
    public async Task Run_TranslatorStopsAnswering_TypedTargetsStillGoOn()
    {
        // 번역기가 잇달아 답이 없어 멈춰도 손으로 넣은 번역은 번역기를 안 쓰니 그대로 넣음 (물을 것만 안 보냄)
        using var t = new TempDir();
        var pages = Enumerable.Range(0, 5).Select(i => Page(t, i)).ToList();
        var texts = new FakeTexts { Answer = (_, x) => FakeTexts.Miss(x, false, "Codex 답을 기다리다 시간을 넘겼다냥.") };

        var ran = await Run(t, pages, [Window(pages[0]), Window(pages[1]), Window(pages[2]), Typed(pages[3]), Window(pages[4])], new TextRunOptions(false, false), texts: texts);

        Assert.Equal(2, texts.Calls.Count);   // 셋째부터는 안 물음
        Assert.Equal((1, 0, 2, true), (ran.Outcome.Done, ran.Outcome.Refused, ran.Outcome.Failed, ran.Outcome.Stopped));
        Assert.Single(ran.Outcome.Warnings, w => w == ran.Outcome.Error);   // 멈춘 까닭은 한 번만
        Assert.Equal("유료 소녀", Record(pages[3]).Blocks.Single().Translation);
        Assert.Empty(Record(pages[2]).Blocks);
        Assert.Empty(Record(pages[4]).Blocks);
    }

    [Fact]
    public async Task Run_TranslatorCannotStart_TypedTargetsNotSentEither()
    {
        // 번역기를 못 띄우면(로그인·설치) 그림 도구도 같은 문이라 손 번역도 안 보냄
        using var t = new TempDir();
        var a = Page(t, 0);
        var b = Page(t, 1);
        var before = Snapshot(t.Root);
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => throw new CodexException("ChatGPT 로그인이 필요하다냥"),
            ImageOverride = (_, _) => throw new InvalidOperationException("그림 도구를 열면 안 됨"),
        };

        var outcome = await run.RunAsync(Settings(t), [a, b], [Typed(a), Window(b)], new TextRunOptions(true, true), null, default);

        Assert.Equal((0, 0, 0, true, "ChatGPT 로그인이 필요하다냥"), Counts(outcome));
        Assert.Equal(before, Snapshot(t.Root));
    }

    // ── 원본 언어 '자동': 그 화를 읽었던 언어를 식자 정보의 원문으로 가려 요청을 엶 ──

    [Theory]
    [InlineData("auto", "なにしてるの", "ja")]      // 일본어 책은 일본어를 직접 고른 것과 같은 요청
    [InlineData("auto", "你在干什么啊", "zh")]
    [InlineData("auto", "ABC", "auto")]            // 못 가리면 그대로 (ChatGPT가 글자를 보고 가림)
    [InlineData("zh", "なにしてるの", "zh")]        // 직접 고른 설정은 그대로
    public async Task Run_AutoSource_StartsTheTranslatorWithTheLanguageTheChapterWasReadIn(string source, string read, string expected)
    {
        using var t = new TempDir();
        var a = Page(t, 0, dialogue: Far with { SourceText = read });
        var s = Settings(t);
        s.TranslateSource = source;
        AppSettings? given = null;
        var run = new TextSendRun { TranslatorOverride = (got, _) => { given = got; throw new CodexException("여기까지"); } };

        await run.RunAsync(s, [a], [Window(a)], new TextRunOptions(true, true), null, CancellationToken.None);

        Assert.Equal(expected, given!.TranslateSource);
        Assert.Equal(source, s.TranslateSource);
    }

    [Fact]
    public async Task Run_TypedRedo_ReplacesTheEarlierResult()
    {
        // 끝난 제목에 번역을 적어 다시 보내면 앞 결과를 그 글로 갈아 끼움
        using var t = new TempDir();
        var a = Page(t, 0);
        Assert.Equal(1, (await Run(t, [a], [Window(a)], new TextRunOptions(false, false))).Outcome.Done);
        Assert.Equal("제목", Record(a).Blocks.Single().Translation);

        var ran = await Run(t, [a], [Typed(a) with { Redo = true }], new TextRunOptions(false, false));

        Assert.Equal((1, 0, 0, false, null), Counts(ran.Outcome));
        Assert.Empty(ran.Texts.Calls);
        var block = Record(a).Blocks.Single();
        Assert.Equal(("", "유료 소녀"), (block.SourceText, block.Translation));
        Assert.Single(Record(a).ResolvedRegions);
    }

    [Theory]
    [InlineData(null, null, "제목 「유료 소녀」")]        // 읽은 글도 답의 원문도 없으면 손으로 넣은 번역
    [InlineData("タイトル", null, "제목 「タイトル」")]    // 읽은 글이 먼저
    [InlineData(null, "別の字", "제목 「別の字」")]        // 답의 원문이 그다음
    public void Label_TypedTranslationNamesABoxWithoutAReading(string? recognized, string? source, string want)
    {
        var send = new TextSend(new SfxPageRef("out.png", "src.png", 0), "TM001", TextKind.Title, TitleBox, recognized, false, false, " 유료 소녀 ");

        Assert.Equal(want, TextSendRun.Label(send, source));
    }

    [Fact]
    public async Task Run_TypedOnABoxWithoutAReading_WarningNamesTheTypedText()
    {
        // 읽은 글이 없는 상자(고친 상자·손 상자)의 경고는 '손으로 그린 상자' 대신 적어 둔 번역으로 대상을 가리킴
        using var t = new TempDir();
        var a = Page(t, 0);
        var images = new FakeImages { DrawFails = _ => new SfxImageRefusedException("그림 도구가 거절했다", false) };

        var ran = await Run(t, [a], [Typed(a) with { RecognizedText = null }], images: images);

        Assert.Equal(["00.png: 제목 「유료 소녀」 — 원문 그대로 뒀다냥: ChatGPT가 그림을 내지 않았다냥 — 🔊 창에서 다시 보낼 수 있다냥"], ran.Outcome.Warnings);
    }

    [Fact]
    public async Task Run_PageFailsInTheTranslator_TypedTargetsOfThatPageNotSentEither()
    {
        // 번역기가 쪽 전체를 못 다루면(원고를 못 읽음 등) 그 쪽의 남은 것은 손 번역이어도 안 보냄 — 그림 걸음도 같은 원고를 읽음
        using var t = new TempDir();
        var sign = new SfxBox(100, 600, 300, 200);
        var a = Page(t, 0, r => r with { ManualRegions = [new TextRegion("TM001", TextKind.Art, sign)] });
        var texts = new FakeTexts { Answer = (_, _) => throw new InvalidOperationException("이미지를 읽지 못했다냥: 00.png") };

        var ran = await Run(t, [a], [Window(a), new TextSend(a, "TM001", TextKind.Art, sign, null, false, false, "간판")], new TextRunOptions(false, false), texts: texts);

        Assert.Equal((0, 0, 2, false, null), Counts(ran.Outcome));
        Assert.Single(texts.Calls);
        Assert.Equal(
        [
            "00.png: 제목 「タイトル」 — 원문 그대로 뒀다냥: 이미지를 읽지 못했다냥: 00.png",
            "00.png: 그림 속 글 「간판」 — 원문 그대로 뒀다냥: 이미지를 읽지 못했다냥: 00.png",
        ], ran.Outcome.Warnings);
        Assert.Empty(Record(a).Blocks);
    }

    [Fact]
    public async Task Run_PlanSplitsTheTitle_DrawPromptTellsEachGroupItsText()
    {
        // 나누기 단계가 조각을 둘 이상으로 보면 그림 지시문이 묶음마다의 자리와 글을 알림 (긴 제목의 큰 글자 줄에 글자가 더 그려지지 않게)
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Box = WideBox }] });
        var images = new FakeImages
        {
            PlanAnswer = () => "{\"regions\":["
                + "{\"parentRegionId\":\"T001\",\"sourceText\":\"タイ\",\"translatedText\":\"제\",\"sourceBbox\":{\"x\":0,\"y\":0,\"w\":500,\"h\":1000},\"styleGroupId\":\"g1\",\"styleDescription\":\"굵은 붓글씨\"},"
                + "{\"parentRegionId\":\"T001\",\"sourceText\":\"トル\",\"translatedText\":\"목\",\"sourceBbox\":{\"x\":500,\"y\":0,\"w\":500,\"h\":1000},\"styleGroupId\":\"g2\",\"styleDescription\":\"가는 글\"}]}",
        };

        var ran = await Run(t, [a], images: images);

        Assert.Equal(1, ran.Outcome.Done);
        Assert.Empty(ran.Outcome.Warnings);
        string prompt = images.Draws.Single().Prompt;
        // 조각 180×30px을 180×120 캔버스 가운데(위 45)에 놓아 보냄
        Assert.Contains("TEXT GROUPS: ", prompt);
        Assert.Contains("attached reference image (180x120; the boxes scale with the output canvas): [{\"box\":{\"x\":0,\"y\":45,\"w\":90,\"h\":30},\"sourceText\":\"タイ\",\"text\":\"제\",\"characters\":1},"
            + "{\"box\":{\"x\":90,\"y\":45,\"w\":90,\"h\":30},\"sourceText\":\"トル\",\"text\":\"목\",\"characters\":1}]", prompt);
        Assert.DoesNotContain("Additional observed family characteristics", prompt);   // 묶음이 둘이라 묶음 설명은 없음
    }

    [Fact]
    public async Task Run_PlanKeepsTheTitleWhole_NoTextGroups()
    {
        using var t = new TempDir();
        var a = Page(t, 0, r => r with { Regions = [r.Regions[0] with { Box = WideBox }] });
        var images = new FakeImages
        {
            PlanAnswer = () => "{\"regions\":[{\"parentRegionId\":\"T001\",\"sourceText\":\"タイトル\",\"translatedText\":\"제목\",\"sourceBbox\":{\"x\":0,\"y\":0,\"w\":1000,\"h\":1000},\"styleGroupId\":\"g1\",\"styleDescription\":\"굵은 붓글씨\"}]}",
        };

        await Run(t, [a], images: images);

        Assert.DoesNotContain("TEXT GROUPS", images.Draws.Single().Prompt);
    }
}

/// <summary>글 보내기를 진짜 Codex 세션(가짜 app-server)으로 — 세션이 ISfxPageTranslator로 제목·글 번역을 받는지, 설치 안 된 Codex를 몰래 받지 않는지, 확인된 가림 읽기 (환경 변수·정적 이음새를 바꿈)</summary>
[Collection(EnvCollection.Name)]
public class TextSendRunCodexTests : IDisposable
{
    private const string ChatGpt = "{\"account\":{\"type\":\"chatgpt\",\"email\":\"neko@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}";
    private const string ModelList = "{\"data\":[{\"id\":\"gpt-5.6-sol\",\"model\":\"gpt-5.6-sol\",\"displayName\":\"GPT-5.6-Sol\",\"hidden\":false,\"defaultReasoningEffort\":\"low\",\"supportedReasoningEfforts\":[{\"reasoningEffort\":\"low\"}],\"isDefault\":true}],\"nextCursor\":null}";

    private readonly TempDir _dir = new();
    private readonly string? _home = Environment.GetEnvironmentVariable("NEKO_CODEX_HOME");
    private readonly string? _settings = Environment.GetEnvironmentVariable("NEKO_SETTINGS");
    private readonly FakeCodexServer _server = new();
    private int _threads, _processes, _downloads;

    public TextSendRunCodexTests()
    {
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", null);
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _dir.At("home"));
        CodexServer.WorkRootOverride = _dir.At("work");
        CodexServer.ProcessOverride = (_, _) =>
        {
            Interlocked.Increment(ref _processes);
            var p = new FakeCodexProcess();
            _ = _server.RunAsync(p);
            return p;
        };
        CodexCli.FreeSpaceOverride = _ => long.MaxValue;
        CodexCli.DownloadOverride = (dest, _, _) =>
        {
            Interlocked.Increment(ref _downloads);
            CodexTestKit.WriteTgz(dest);
            return Task.CompletedTask;
        };
        _server.On("account/read", ChatGpt).On("model/list", ModelList)
            .On("thread/start", (_, _) => Task.FromResult<string?>($"{{\"thread\":{{\"id\":\"th{Interlocked.Increment(ref _threads)}\"}}}}"))
            .On("turn/start", TurnAsync);
    }

    public void Dispose()
    {
        CodexServer.AppExiting(TimeSpan.FromMilliseconds(100));
        CodexServer.ProcessOverride = null;
        CodexServer.WorkRootOverride = null;
        CodexCli.FreeSpaceOverride = null;
        CodexCli.DownloadOverride = null;
        Environment.SetEnvironmentVariable("NEKO_CODEX_HOME", _home);
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _settings);
        _dir.Dispose();
    }

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    /// <summary>turn/start에 답하고 영역 번역 답 하나(보낸 조각 160×90 안의 자리)로 턴을 끝냄</summary>
    private static async Task<string?> TurnAsync(JsonElement msg, FakeCodexPipe pipe)
    {
        var thread = msg.GetProperty("params").GetProperty("threadId").GetString()!;
        var turnId = "tu-" + thread;
        var answer = "{\"item\":" + JsonSerializer.Serialize(new { type = "nonsolid", textRole = "ordinary", x1 = 10, y1 = 5, x2 = 110, y2 = 25, direction = "horizontal", angle = 0, fontSize = 20, confidence = 0.9, jp = "魔王城", ko = "마왕성" }) + "}";
        await pipe.SendAsync(new JsonObject { ["id"] = JsonNode.Parse(msg.GetProperty("id").GetRawText()), ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = turnId } } }.ToJsonString());
        var turn = new JsonObject { ["id"] = turnId, ["status"] = "completed", ["items"] = new JsonArray(new JsonObject { ["type"] = "agentMessage", ["id"] = "m", ["text"] = answer, ["phase"] = "final_answer" }) };
        await pipe.SendAsync(new JsonObject { ["method"] = "turn/completed", ["params"] = new JsonObject { ["threadId"] = thread, ["turn"] = turn } }.ToJsonString());
        return null;
    }

    [Fact]
    public async Task Run_RealSession_TranslatesThroughTheInterface()
    {
        // 세션의 글 번역 서명이 어긋나 인터페이스 기본(못 씀)으로 떨어지면 여기서 잡힘
        var page = TextSendRunTests.Page(_dir, 0);
        var run = new TextSendRun { TranslatorOverride = async (s, ct) => await SfxCodexSession.StartAsync(s, ct) };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_dir), [page], TextSendRun.AutoSends([page]), new TextRunOptions(false, false), null, Ct);

        Assert.Equal((1, 0, 0, false, null), (outcome.Done, outcome.Refused, outcome.Failed, outcome.Stopped, outcome.Error));
        var block = TextSidecar.Load(page.OutPath, page.Source)!.Blocks.Single();
        Assert.Equal(("txt-T001", "魔王城", "마왕성", TextSendRunTests.TitleBox), (block.Id, block.SourceText, block.Translation, block.Box));
        Assert.Single(_server.Methods, m => m == "turn/start");
    }

    [Fact]
    public async Task Run_CodexNotInstalled_InstallsNothing()
    {
        // 설치 안 된 Codex는 몰래 받지 않음 (세션 시작은 없으면 받으므로 그 전에 막음)
        var page = TextSendRunTests.Page(_dir, 0);
        var before = File.ReadAllBytes(TextSidecar.JsonPathFor(page.OutPath));

        var outcome = await new TextSendRun().RunAsync(TextSendRunTests.Settings(_dir), [page], TextSendRun.AutoSends([page]), new TextRunOptions(true, true), null, Ct);

        Assert.Equal((0, 0, 0, true, "Codex 실행 파일이 아직 없다냥"), (outcome.Done, outcome.Refused, outcome.Failed, outcome.Stopped, outcome.Error));
        Assert.Equal((0, 0), (_downloads, _processes));
        Assert.Equal(before, File.ReadAllBytes(TextSidecar.JsonPathFor(page.OutPath)));
    }

    [Fact]
    public void StoreMasks_OnlyConfirmedPages_NullWhenMaskingOff()
    {
        var p1 = PipelineTestHelpers.WriteImageFile(_dir.At("vol", "01.png"), seed: 1);
        var p2 = PipelineTestHelpers.WriteImageFile(_dir.At("vol", "02.png"), seed: 2);
        var p3 = PipelineTestHelpers.WriteImageFile(_dir.At("vol", "03.png"), seed: 3);
        IReadOnlyList<SfxMaskStroke> strokes = [new SfxMaskStroke(SfxMask.Rectangle, [new SfxMaskPoint(2, 2), new SfxMaskPoint(9, 9)])];
        Environment.SetEnvironmentVariable("NEKO_SETTINGS", _dir.At("settings.json"));   // 가림 저장소는 설정 파일 곁
        var store = new SfxMaskStore();
        store.SetConfirmed(p1, SfxMaskStore.Fingerprint(p1), strokes);
        store.SetConfirmed(p2, SfxMaskStore.Fingerprint(p2), strokes);
        store.SetDraft(p2, SfxMaskStore.Fingerprint(p2), [.. strokes, .. strokes]);   // 고치던 가림이 있으면 확인 안 된 것
        store.Save(SfxMaskStore.DefaultPath);

        var masks = TextSendRun.StoreMasks(new AppSettings { SfxSendMask = true }, [p1, p2, p3]);

        var only = Assert.Single(masks!);
        Assert.Equal(p1, only.Key);
        Assert.Equal(SfxMaskStore.Fingerprint(p1), only.Value.Fingerprint);
        Assert.Equal(strokes, only.Value.Strokes);
        Assert.Null(TextSendRun.StoreMasks(new AppSettings { SfxSendMask = false }, [p1]));
    }
}
