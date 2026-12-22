using System.Security.Cryptography;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>제목·그림 속 글 기록(.text.json)을 효과음 얹기에 합침 — 식자의 세 길(작업 LetterAndSave·경로판 RenderBlocks·결과 창 ForPage)이
/// base → 효과음 조각 → 글 조각 → 손질 → 대사 → 효과음 그림 → 글 그림 차례로 얹고, 글 기록이 없는 쪽은 전과 바이트까지 같음</summary>
public class TextLayersTests
{
    private const int W = 200, H = 200;

    private static AppSettings Arial() => new() { LetterFontFamily = "Arial", TranslateTarget = "ko" };

    private static Mat Solid(int w, int h, byte v) => new(h, w, MatType.CV_8UC3, Scalar.All(v));

    private static Mat Opaque(int w, int h, byte v) => new(h, w, MatType.CV_8UC4, new Scalar(v, v, v, 255));

    /// <summary>왼쪽 절반과 오른쪽 절반의 밝기·알파가 다른 BGRA 조각</summary>
    private static Mat Halves(int w, int h, (byte V, byte A) left, (byte V, byte A) right)
    {
        var m = new Mat(h, w, MatType.CV_8UC4, new Scalar(left.V, left.V, left.V, left.A));
        m.Rectangle(new Rect(w / 2, 0, w - w / 2, h), new Scalar(right.V, right.V, right.V, right.A), -1);
        return m;
    }

    private static int B(Mat m, int x, int y) => m.At<Vec3b>(y, x).Item0;

    private static string Sha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>원고(src\p.png, 회색 200)·작업 그림(흰 바탕)·결과 자리(out\p.png)</summary>
    private static (string Src, string Work, string Out) Page(TempDir dir)
    {
        var src = dir.At("src", "p.png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = Solid(W, H, 200)) Assert.True(ImgIo.Write(src, img));
        var work = dir.At("work", "p.inpainted.png");
        Directory.CreateDirectory(Path.GetDirectoryName(work)!);
        using (var img = Solid(W, H, 255)) Assert.True(ImgIo.Write(work, img));
        return (src, work, dir.At("out", "p.png"));
    }

    /// <summary>결과 자리에 글 기록(판 1)과 그 파일을 씀 — 지운 조각 te1, 제목 후보 T001의 결과 블록 txt-T001과 그 그림 (상자는 base 크기로 0~1000)</summary>
    internal static TextSidecar WriteText(string outPath, string src, Mat baseImg, Point? patchAt, Mat? patch, Point? layerAt, Mat? layer, bool off = false)
    {
        var files = SfxFiles.ForOut(outPath, TextSidecar.FilesKind);
        Directory.CreateDirectory(files.Dir);
        var patches = new List<SfxErasePatch>();
        if (patch != null)
        {
            var at = patchAt!.Value;
            Assert.True(ImgIo.Write(files.Erase("te1"), patch));
            patches.Add(new SfxErasePatch("te1", at.X, at.Y, patch.Width, patch.Height, baseImg.Width, baseImg.Height));
        }
        var regions = new List<TextRegion>();
        var resolved = new List<TextResolved>();
        var blocks = new List<SfxBlock>();
        if (layer != null)
        {
            var at = layerAt!.Value;
            Assert.True(ImgIo.Write(files.Layer("txt-T001"), layer));
            var box = SfxBox.FromPixels(at.X, at.Y, at.X + layer.Width, at.Y + layer.Height, baseImg.Width, baseImg.Height);
            regions.Add(new TextRegion("T001", TextKind.Title, box));
            resolved.Add(new TextResolved("T001", "txt-T001", true, DateTime.UnixEpoch));
            blocks.Add(new SfxBlock("txt-T001", "T001", box, "タイトル", "제목", new SfxLayer(true, "タイトル", "제목")));
        }
        var record = TextSidecar.For(src) with { Regions = regions, ResolvedRegions = resolved, Blocks = blocks, ErasePatches = patches, Off = off };
        TextSidecar.Write(outPath, record);
        return record;
    }

    /// <summary>얹는 것들과 안 겹치는 대사 블록</summary>
    private static TextBlockInfo Far() => new(120, 20, 190, 60, "あ", "가나", 20, false, "#000000");

    /// <summary>그 자리에서 그 밝기가 아닌 픽셀 수</summary>
    private static int NotOf(Mat img, Rect at, int v)
    {
        using var roi = new Mat(img, at);
        using var gray = roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var other = new Mat();
        Cv2.Compare(gray, Scalar.All(v), other, CmpTypes.NE);
        return Cv2.CountNonZero(other);
    }

    /// <summary>폴더 아래 파일마다의 내용 (상대 경로 → 지문)</summary>
    private static Dictionary<string, string> Snapshot(string root) =>
        PipelineTestHelpers.FilesUnder(root).ToDictionary(f => f, f => Sha(Path.Combine(root, f)));

    [Fact]
    public void Render_SfxOnly_BytesSame()
    {
        // 글 기록이 없는 쪽은 작업·경로판의 결과물이 전과 바이트까지 같음 — 해시는 글 기록을 합치기 전 코드로 뜬 값
        // (반투명 지운 조각·생성 그림·손질을 섞되 글꼴·늘리기는 안 씀 — 어느 PC에서나 같은 바이트)
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using (var banded = Solid(W, H, 255))
        {
            banded.Rectangle(new Rect(0, 90, W, 20), Scalar.All(180), -1);
            Assert.True(ImgIo.Write(work, banded));
        }
        using var white = Solid(W, H, 255);
        using var patch = Halves(40, 30, (90, 255), (30, 128));
        using var layer = Halves(40, 40, (60, 200), (0, 0));
        var sfx = SfxLayersTests.WriteDone(outPath, src, white, new Point(20, 80), patch, new Point(100, 60), layer);
        using (var retouch = new Mat(H, W, MatType.CV_8UC4, Scalar.All(0)))
        {
            retouch.Rectangle(new Rect(40, 70, 80, 40), new Scalar(0, 0, 255, 100), -1);
            RetouchSidecar.Save(outPath, src, retouch);
        }
        var again = dir.At("again", "p.png");

        PipelineRunner.LetterAndSave(work, src, [], outPath, Arial(), 0, W, H, false, sfx);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [], again, Arial());

        Assert.Equal("4FE4FD63B3BA716748CEC58F1D540E185B673E28323B6E9D4DD6D07C4C47CB7E", Sha(outPath));
        Assert.Equal("4FE4FD63B3BA716748CEC58F1D540E185B673E28323B6E9D4DD6D07C4C47CB7E", Sha(again));
    }

    [Fact]
    public void Render_LayerOrder()
    {
        // 겹친 자리 넷: 효과음 조각 < 글 조각 < 손질, 효과음 그림 < 글 그림, 대사 < 글 그림 (작업·경로판이 같은 그림)
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxPatch = Opaque(50, 50, 100);
        using var sfxLayer = Opaque(40, 40, 60);
        var sfx = SfxLayersTests.WriteDone(outPath, src, white, new Point(10, 10), sfxPatch, new Point(95, 95), sfxLayer);
        using (var retouch = new Mat(H, W, MatType.CV_8UC4, Scalar.All(0)))
        {
            retouch.Rectangle(new Rect(80, 80, 20, 20), new Scalar(30, 30, 30, 255), -1);
            RetouchSidecar.Save(outPath, src, retouch);
        }
        var dialogue = new TextBlockInfo(140, 140, 195, 195, "あ", "가나다", 20, false, "#000000");
        var spot = new Rect(140, 140, 55, 55);
        PipelineRunner.LetterAndSave(work, src, [dialogue], outPath, Arial(), 0, W, H, false, sfx);
        using (var before = ImgIo.Read(outPath)) Assert.NotEqual(0, NotOf(before, spot, 255));   // 글 기록 전엔 대사가 그 자리에 보임
        using var textPatch = Opaque(50, 50, 150);
        using var textLayer = Opaque(80, 80, 220);
        WriteText(outPath, src, white, new Point(40, 40), textPatch, new Point(120, 120), textLayer);
        var again = dir.At("again", "p.png");

        PipelineRunner.LetterAndSave(work, src, [dialogue], outPath, Arial(), 0, W, H, false, sfx);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [dialogue], again, Arial());

        using var r = ImgIo.Read(outPath);
        Assert.Equal(100, B(r, 20, 20));      // 효과음 조각
        Assert.Equal(150, B(r, 50, 50));      // 글 조각이 효과음 조각 위
        Assert.Equal(30, B(r, 85, 85));       // 손질이 글 조각 위
        Assert.Equal(60, B(r, 97, 97));       // 효과음 그림이 손질 위
        Assert.Equal(220, B(r, 127, 127));    // 글 그림이 효과음 그림 위
        Assert.Equal(0, NotOf(r, spot, 220)); // 글 그림이 대사 위
        Assert.Equal(File.ReadAllBytes(outPath), File.ReadAllBytes(again));
    }

    [Fact]
    public void Render_TextOnlyPage_DrawsLayers()
    {
        // 효과음 기록 없이 제목만 끝난 쪽 — 작업·경로판·결과 창이 다 얹고, 식자 전 원고 파일엔 안 굽음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var patch = Opaque(30, 30, 128);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, new Point(10, 10), patch, new Point(150, 150), layer);
        var again = dir.At("again", "p.png");

        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [Far()], again, Arial());

        using var r = ImgIo.Read(outPath);
        Assert.Equal(128, B(r, 20, 20));
        Assert.Equal(0, B(r, 160, 160));
        Assert.Equal(File.ReadAllBytes(outPath), File.ReadAllBytes(again));
        using var baseAfter = ImgIo.Read(LetterSidecar.BasePathFor(outPath));
        Assert.Equal(255, B(baseAfter, 20, 20));
        using var o = SfxOverlay.ForPage(outPath, src, white);
        Assert.Equal(2, o!.Count);
    }

    [Fact]
    public void Render_SfxOff_TextStillDrawn()
    {
        // 효과음 기록을 끈 쪽(다른 방식으로 다시 번역)이어도 끝난 제목은 얹음 — 효과음만 빠짐
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxPatch = Opaque(20, 20, 100);
        using var sfxLayer = Opaque(20, 20, 60);
        var sfx = SfxLayersTests.WriteDone(outPath, src, white, new Point(10, 10), sfxPatch, new Point(40, 10), sfxLayer, off: true);
        using var textPatch = Opaque(20, 20, 150);
        using var textLayer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, new Point(10, 100), textPatch, new Point(40, 100), textLayer);
        var again = dir.At("again", "p.png");

        PipelineRunner.LetterAndSave(work, src, [], outPath, Arial(), 0, W, H, false, sfx);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [], again, Arial());

        foreach (var file in new[] { outPath, again })
        {
            using var r = ImgIo.Read(file);
            Assert.Equal(255, B(r, 15, 15));    // 효과음 조각 없음
            Assert.Equal(255, B(r, 45, 15));    // 효과음 그림 없음
            Assert.Equal(150, B(r, 15, 105));   // 글 조각
            Assert.Equal(0, B(r, 45, 105));     // 글 그림
        }
    }

    [Fact]
    public void Render_BrokenSfxRecord_TextStillDrawn()
    {
        // 깨진 효과음 기록은 그리는 길에선 없는 셈 — 글 기록은 따로 봄 (경로판·결과 창)
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxLayer = Opaque(20, 20, 60);
        SfxLayersTests.WriteDone(outPath, src, white, null, null, new Point(40, 10), sfxLayer);
        File.WriteAllText(SfxSidecar.JsonPathFor(outPath), "{ broken");
        using var textLayer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, null, null, new Point(40, 100), textLayer);
        PipelineRunner.LetterAndSave(work, src, [], outPath, Arial(), 0, W, H, false);
        var again = dir.At("again", "p.png");

        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [], again, Arial());

        using var r = ImgIo.Read(again);
        Assert.Equal(255, B(r, 45, 15));    // 효과음 그림 없음
        Assert.Equal(0, B(r, 45, 105));     // 글 그림
        using var o = SfxOverlay.ForPage(outPath, src, white);
        Assert.Equal(1, o!.Count);
    }

    [Fact]
    public void Render_TextOff_NotDrawn()
    {
        // 꺼진 글 기록(번역본 가져오기 작업이 켬)은 어느 길로도 안 얹음 — 기록 없는 쪽과 바이트까지 같음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var patch = Opaque(20, 20, 150);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, new Point(10, 100), patch, new Point(40, 100), layer, off: true);
        var plainOut = dir.At("plain", "p.png");
        var again = dir.At("again", "p.png");

        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        PipelineRunner.LetterAndSave(work, src, [Far()], plainOut, Arial(), 0, W, H, false);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [Far()], again, Arial());

        Assert.Equal(File.ReadAllBytes(plainOut), File.ReadAllBytes(outPath));
        Assert.Equal(File.ReadAllBytes(plainOut), File.ReadAllBytes(again));
        Assert.Null(SfxOverlay.ForPage(outPath, src, white));
    }

    [Fact]
    public void Render_BrokenTextRecord_SameAsNone()
    {
        // 깨진 글 기록은 그리는 길에선 없는 셈 (식자는 안 멈추고 파일도 안 덮음) — 효과음만 있는 쪽과 바이트까지 같음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxPatch = Opaque(20, 20, 100);
        using var sfxLayer = Opaque(20, 20, 60);
        var sfx = SfxLayersTests.WriteDone(outPath, src, white, new Point(10, 10), sfxPatch, new Point(40, 10), sfxLayer);
        using var textLayer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, null, null, new Point(40, 100), textLayer);
        var textJson = TextSidecar.JsonPathFor(outPath);
        File.WriteAllText(textJson, "{ broken");
        var again = dir.At("again", "p.png");

        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false, sfx);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [Far()], again, Arial());
        var (job, path) = (File.ReadAllBytes(outPath), File.ReadAllBytes(again));
        int count;
        using (var o = SfxOverlay.ForPage(outPath, src, white)) count = o!.Count;
        Assert.Equal("{ broken", File.ReadAllText(textJson));   // 덮지 않음
        File.Delete(textJson);
        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false, sfx);
        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [Far()], again, Arial());

        Assert.Equal(File.ReadAllBytes(outPath), job);
        Assert.Equal(File.ReadAllBytes(again), path);
        using (var o = SfxOverlay.ForPage(outPath, src, white)) Assert.Equal(o!.Count, count);
    }

    [Fact]
    public void ForPage_MergesBoth()
    {
        // 결과 창이 쪽을 읽을 때: 지운 조각은 효과음 → 글, 그림도 효과음 → 글 차례 (손질 탭 바탕·글 겹도 둘 다)
        using var dir = new TempDir();
        var (src, _, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxPatch = Opaque(40, 40, 100);
        using var sfxLayer = Opaque(40, 40, 60);
        SfxLayersTests.WriteDone(outPath, src, white, new Point(10, 10), sfxPatch, new Point(100, 100), sfxLayer);
        using var textPatch = Opaque(40, 40, 150);
        using var textLayer = Opaque(40, 40, 0);
        WriteText(outPath, src, white, new Point(30, 30), textPatch, new Point(120, 120), textLayer);

        using var o = SfxOverlay.ForPage(outPath, src, white);

        Assert.Equal(4, o!.Count);
        using var draw = white.Clone();
        o.ApplyPatches(draw);
        Assert.Equal(100, B(draw, 20, 20));
        Assert.Equal(150, B(draw, 40, 40));     // 글 조각이 위
        Assert.Equal(255, B(draw, 110, 110));   // 그림은 아직
        o.ApplyLayers(draw);
        Assert.Equal(60, B(draw, 110, 110));
        Assert.Equal(0, B(draw, 130, 130));     // 글 그림이 위
        using var layers = o.CloneLayers();
        Assert.Equal(2, layers.Count);
    }

    [Fact]
    public void LetterAndSave_TextsFalse_IgnoresRecord()
    {
        // 번역본 가져오기 작업은 글 기록을 읽지도 않음 (쥐여 있어도 안 멈춤) — 기록 없는 쪽과 바이트까지 같음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, null, null, new Point(40, 100), layer);
        var plainOut = dir.At("plain", "p.png");

        using (new FileStream(TextSidecar.JsonPathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
            PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false, texts: false);
        PipelineRunner.LetterAndSave(work, src, [Far()], plainOut, Arial(), 0, W, H, false);

        Assert.Equal(File.ReadAllBytes(plainOut), File.ReadAllBytes(outPath));
    }

    [Fact]
    public void LetterAndSave_LockedTextRecord_FailsBeforeWritingAnything()
    {
        // 쥐인 글 기록을 '없음'으로 치면 끝난 제목이 빠진 결과물로 덮음 — 아무것도 쓰기 전에 던짐
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, null, null, new Point(40, 100), layer);

        using (new FileStream(TextSidecar.JsonPathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false));

        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
    }


    /// <summary>제목 T001의 지운 조각(te1)·그림(txt-T001)이 든 글 기록을 쓰고 고른 쪽 파일의 경로를 돌려줌</summary>
    private static string TextPiece(string outPath, string src, Mat white, string which)
    {
        using var patch = Opaque(20, 20, 150);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, new Point(10, 100), patch, new Point(40, 100), layer);
        var files = SfxFiles.ForOut(outPath, TextSidecar.FilesKind);
        return which == "layer" ? files.Layer("txt-T001") : files.Erase("te1");
    }

    // 쥐인 제목·글 그림도 기다렸다 던짐 — 알림은 효과음이 아니라 제목·글 얘기 (아무것도 쓰기 전)
    [Theory]
    [InlineData("layer")]
    [InlineData("erase")]
    public void LetterAndSave_HeldTextPiece_FailsBeforeWritingAnything(string which)
    {
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        var piece = TextPiece(outPath, src, white, which);

        IOException ex;
        using (new FileStream(piece, FileMode.Open, FileAccess.Read, FileShare.None))
            ex = Assert.Throws<IOException>(() => PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false));

        Assert.Equal($"제목·글 그림(.neko 폴더의 {Path.GetFileName(piece)})을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 제목·글이 빠진 결과물로 덮지 않도록 멈췄다냥. 잠시 뒤 다시 해 줘냥.", ex.Message);
        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
    }


    // 쥐인 효과음 그림의 알림은 전과 같은 효과음 얘기
    [Fact]
    public void LetterAndSave_HeldSfxPiece_SaysSoundEffect()
    {
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxLayer = Opaque(20, 20, 60);
        var sfx = SfxLayersTests.WriteDone(outPath, src, white, null, null, new Point(40, 10), sfxLayer);
        var piece = SfxFiles.ForOut(outPath).Layer("b1");

        IOException ex;
        using (new FileStream(piece, FileMode.Open, FileAccess.Read, FileShare.None))
            ex = Assert.Throws<IOException>(() => PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false, sfx));

        Assert.Equal("효과음 그림(.neko 폴더의 p.sfx-layer-b1.png)을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 효과음이 빠진 결과물로 덮지 않도록 멈췄다냥. 잠시 뒤 다시 해 줘냥.", ex.Message);
    }

    // 잠금이 아닌 까닭(클라우드 전용·권한)으로 못 읽는 제목·글 그림도 없는 셈 치지 않고 던짐 — 끝난 제목이 든 결과물을 제목 없이 덮지 않음 (작업·경로판·결과 창)
    [Theory]
    [InlineData("layer")]
    [InlineData("erase")]
    public void Lettering_UnreadableTextPiece_ThrowsAndKeepsTheResult(string which)
    {
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        var piece = TextPiece(outPath, src, white, which);
        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        var before = Snapshot(dir.Root);
        var again = dir.At("again", "p.png");

        using (new PipelineTestHelpers.DenyRead(piece))
        {
            var job = Assert.Throws<IOException>(() => PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false));
            Assert.StartsWith($"제목·글 그림(.neko 폴더의 {Path.GetFileName(piece)})을 읽지 못했다냥: ", job.Message);
            Assert.Throws<IOException>(() => TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, W, H, [Far()], again, Arial()));
            Assert.Throws<IOException>(() => SfxOverlay.ForPage(outPath, src, white));
        }

        Assert.Equal(before, Snapshot(dir.Root));
    }

    // 효과음 그림은 실패 경우까지 전과 같음 — 못 읽는 조각·그림은 없는 셈 (그것만 빠지고 식자는 됨)
    [Theory]
    [InlineData("layer")]
    [InlineData("erase")]
    public void LetterAndSave_UnreadableSfxPiece_SameAsMissing(string which)
    {
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        using var white = Solid(W, H, 255);
        using var sfxPatch = Opaque(20, 20, 100);
        using var sfxLayer = Opaque(20, 20, 60);
        var sfx = SfxLayersTests.WriteDone(outPath, src, white, new Point(10, 10), sfxPatch, new Point(40, 10), sfxLayer);
        var piece = which == "layer" ? SfxFiles.ForOut(outPath).Layer("b1") : SfxFiles.ForOut(outPath).Erase("e1");

        using (new PipelineTestHelpers.DenyRead(piece))
            PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false, sfx);
        var denied = File.ReadAllBytes(outPath);
        File.Delete(piece);
        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false, sfx);

        Assert.Equal(File.ReadAllBytes(outPath), denied);
    }

    [Fact]
    public void EnsureForLayers_Existing_ReturnsIt()
    {
        // 식자 정보가 이미 있으면 그대로 씀 (블록·base 안 건드림, 치울 복사본 없음)
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        var before = Snapshot(dir.Root);

        var (record, asIs) = LetterSidecar.EnsureForLayers(outPath, src, "en");

        Assert.Null(asIs);
        Assert.Equal(new[] { Far() }, record.Blocks);
        Assert.Equal(("ko", LetterSidecar.BasePathFor(outPath)), (record.Target, record.BasePath));
        Assert.Equal(before, Snapshot(dir.Root));
    }

    [Fact]
    public void EnsureForLayers_NoSidecar_BaseFromPng()
    {
        // 식자 없이 png로 끝난 쪽(글 없음·번역 실패): 그 png가 base, 블록 없는 식자 정보 — 크기는 그 그림의 것
        using var dir = new TempDir();
        var (src, _, outPath) = Page(dir);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        using (var done = Solid(120, 90, 255))
        {
            done.Rectangle(new Rect(10, 10, 20, 20), Scalar.All(40), -1);
            Assert.True(ImgIo.Write(outPath, done));
        }

        var (record, asIs) = LetterSidecar.EnsureForLayers(outPath, src, "ko");

        Assert.Null(asIs);
        Assert.Empty(record.Blocks);
        Assert.Equal((src, 120, 90, MaskSidecar.LengthOf(src), "ko"), (record.Source, record.SrcW, record.SrcH, record.SrcLen, record.Target));
        Assert.Equal(LetterSidecar.BasePathFor(outPath), record.BasePath);
        using (var b = ImgIo.Read(record.BasePath))
        using (var d = ImgIo.Read(outPath))
            PipelineTestHelpers.AssertSamePixels(d, b);
        var saved = LetterSidecar.Load(outPath)!;
        Assert.Equal((record.Source, record.SrcW, record.SrcH, record.SrcLen, record.Target), (saved.Source, saved.SrcW, saved.SrcH, saved.SrcLen, saved.Target));
        Assert.Empty(saved.Blocks);
    }

    [Fact]
    public void EnsureForLayers_AsIsCopy_MakesPngAndDropsCopy()
    {
        // 글을 하나도 안 지워 '원본 그대로' 복사본뿐인 제목 쪽: 복사본이 base → 다시 그려 png → 복사본은 치우고 주인을 적음
        using var dir = new TempDir();
        var src = dir.At("src", "p.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = Solid(W, H, 230)) Assert.True(ImgIo.Write(src, img));
        var outPath = dir.At("out", "p_jpg.png");
        var copy = PipelineRunner.AsIsPathFor(outPath, src);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(src, copy);
        using var white = Solid(W, H, 255);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, null, null, new Point(40, 100), layer);
        var srcBytes = File.ReadAllBytes(src);

        var (record, asIs) = LetterSidecar.EnsureForLayers(outPath, src, "ko");
        using (var b = ImgIo.Read(record.BasePath))
        using (var c = ImgIo.Read(copy))
            PipelineTestHelpers.AssertSamePixels(c, b);
        record.SaveAndRender(outPath, Arial());
        Assert.Null(LetterSidecar.FinishLayers(outPath, src, asIs));   // 주인 기록 경고 없음

        Assert.Equal(copy, asIs);
        Assert.False(File.Exists(copy));
        Assert.Equal(srcBytes, File.ReadAllBytes(src));
        using var r = ImgIo.Read(outPath);
        using var plain = ImgIo.Read(src);
        Assert.Equal(0, B(r, 45, 105));                 // 제목 그림이 얹힌 png
        Assert.Equal(B(plain, 10, 10), B(r, 10, 10));   // 나머지는 원본 그대로
        Assert.True(ResultOwner.Load(outPath)!.MatchesSource(src));
        Assert.Equal(outPath, PipelineRunner.ResolveResultPath(outPath, src));
    }

    [Fact]
    public void EnsureForLayers_AsIsIsSource_KeepsSource()
    {
        // 출력 폴더가 원고 폴더면 '원본 그대로'는 원고 자신 — base는 짓되 원고는 절대 안 지움
        using var dir = new TempDir();
        var src = dir.At("vol", "p.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = Solid(W, H, 230)) Assert.True(ImgIo.Write(src, img));
        var outPath = dir.At("vol", "p_jpg.png");
        using var white = Solid(W, H, 255);
        using var layer = Opaque(20, 20, 0);
        WriteText(outPath, src, white, null, null, new Point(40, 100), layer);
        var srcBytes = File.ReadAllBytes(src);

        var (record, asIs) = LetterSidecar.EnsureForLayers(outPath, src, "ko");
        record.SaveAndRender(outPath, Arial());
        Assert.Null(LetterSidecar.FinishLayers(outPath, src, asIs));

        Assert.Equal(src, asIs);
        Assert.Equal(srcBytes, File.ReadAllBytes(src));
        using var r = ImgIo.Read(outPath);
        Assert.Equal(0, B(r, 45, 105));
        Assert.True(ResultOwner.Load(outPath)!.MatchesSource(src));
    }

    [Theory]
    [InlineData("added")]
    [InlineData("edited")]
    [InlineData("rect")]
    [InlineData("lines")]
    public void EnsureForLayers_SetAsideWithCarriedBlocks_RefusesAndKeepsPrev(string kind)
    {
        // 번역이 실패해 치워 둔 식자 정보(.json.prev만 있음)에 다음 번역이 되살릴 블록이 있으면 블록 없는 식자 정보로 가리지 않음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        var carried = kind switch
        {
            "added" => Far() with { Added = true },
            "edited" => Far() with { Machine = "기계 번역" },
            "rect" => Far() with { ManualRect = true },
            _ => Far() with { ManualLines = true },
        };
        PipelineRunner.LetterAndSave(work, src, [carried], outPath, Arial(), 0, W, H, false);
        Assert.True(LetterSidecar.SetAside(outPath, src));
        var before = Snapshot(dir.Root);

        Assert.Throws<InvalidOperationException>(() => LetterSidecar.EnsureForLayers(outPath, src, "ko"));

        Assert.Equal(before, Snapshot(dir.Root));
        Assert.True(File.Exists(LetterSidecar.AsidePathFor(outPath)));
    }

    [Fact]
    public void EnsureForLayers_StalePrev_DropsItAndProceeds()
    {
        // 치워 둔 식자 정보에 되살릴 블록이 없으면(대사 없는 제목 쪽의 옛 식자 정보) 낡은 .prev를 지우고 블록 없는 식자 정보를 지음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        Assert.True(LetterSidecar.SetAside(outPath, src));

        var (record, asIs) = LetterSidecar.EnsureForLayers(outPath, src, "ko");

        Assert.Null(asIs);
        Assert.Empty(record.Blocks);
        Assert.False(File.Exists(LetterSidecar.AsidePathFor(outPath)));
        Assert.Empty(LetterSidecar.Load(outPath)!.Blocks);
        using (var b = ImgIo.Read(record.BasePath))
        using (var d = ImgIo.Read(outPath))
            PipelineTestHelpers.AssertSamePixels(d, b);
    }

    [Fact]
    public void FinishLayers_NoPng_KeepsAsIsCopy()
    {
        // png 결과가 없으면(다시 그리기 전·실패) '원본 그대로' 복사본이 유일한 결과라 안 지움
        using var dir = new TempDir();
        var src = dir.At("src", "p.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = Solid(W, H, 230)) Assert.True(ImgIo.Write(src, img));
        var outPath = dir.At("out", "p_jpg.png");
        var copy = PipelineRunner.AsIsPathFor(outPath, src);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(src, copy);

        LetterSidecar.FinishLayers(outPath, src, copy);

        Assert.True(File.Exists(copy));
        Assert.False(File.Exists(outPath));
    }

    [Fact]
    public void FinishLayers_OwnerRecordFails_ReturnsWarning()
    {
        // 주인 기록을 못 남기면 그 경고 글을 돌려줌 (러너처럼 알리게 — 버리지 않음)
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        var other = dir.At("other", "q.png");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        using (var img = Solid(W, H, 10)) Assert.True(ImgIo.Write(other, img));
        ResultOwner.Write(outPath, other);

        string? warning;
        using (new FileStream(ResultOwner.PathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
            warning = LetterSidecar.FinishLayers(outPath, src, null);

        Assert.NotNull(warning);
        Assert.Contains(Path.GetFileName(ResultOwner.PathFor(outPath)), warning);
    }

    [Theory]
    [InlineData("broken", typeof(InvalidDataException))]
    [InlineData("other", typeof(InvalidOperationException))]
    [InlineData("nobase", typeof(FileNotFoundException))]
    [InlineData("noresult", typeof(InvalidDataException))]
    public void EnsureForLayers_CannotUse_ThrowsAndWritesNothing(string why, Type thrown)
    {
        // 못 읽는·남의·base 없는 식자 정보는 블록 없는 것으로 덮지 않음 (고친 번역·남의 결과를 지킴), 결과 그림이 없으면 지을 base가 없음
        using var dir = new TempDir();
        var (src, work, outPath) = Page(dir);
        if (why != "noresult") PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, W, H, false);
        var json = LetterSidecar.JsonPathFor(outPath);
        if (why == "broken") File.WriteAllText(json, "{ broken");
        if (why == "nobase") File.Delete(LetterSidecar.BasePathFor(outPath));
        if (why == "other")
        {
            var other = dir.At("src", "q.png");
            using (var img = Solid(W, H, 10)) Assert.True(ImgIo.Write(other, img));
            (LetterSidecar.Load(outPath)! with { Source = other, SrcLen = MaskSidecar.LengthOf(other) }).Save(outPath);
        }
        var before = Snapshot(dir.Root);

        Assert.Throws(thrown, () => LetterSidecar.EnsureForLayers(outPath, src, "ko"));

        Assert.Equal(before, Snapshot(dir.Root));
    }
}
