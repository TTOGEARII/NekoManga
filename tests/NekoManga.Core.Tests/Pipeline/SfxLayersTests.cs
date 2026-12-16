using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>식자 바탕 짓기(LetterLayers)와 그리는 그림(drawOn): base → 효과음 지운 조각 → 손질 → 대사 → 효과음 생성 그림, 풍선은 조각 없는 그림으로 잼 (2026-12-12 B단계, 기록 판 3은 A3, 차례는 B2)</summary>
public class SfxLayersTests
{
    private static AppSettings Arial() => new() { LetterFontFamily = "Arial" };

    private static Mat Solid(int w, int h, byte v) => new(h, w, MatType.CV_8UC3, Scalar.All(v));

    private static Mat Opaque(int w, int h, byte v) => new(h, w, MatType.CV_8UC4, new Scalar(v, v, v, 255));

    private static TextBlockInfo Block(int x1, int y1, int x2, int y2) => new(x1, y1, x2, y2, "あ", "가나다", 20, false, "#000000");

    /// <summary>흰 400×300에 타원 풍선 (중심 (200,150), 반지름 (110,80), 굵기 3)</summary>
    private static Mat Bubble()
    {
        var m = Solid(400, 300, 255);
        Cv2.Ellipse(m, new Point(200, 150), new Size(110, 80), 0, 0, 360, Scalar.All(0), 3);
        return m;
    }

    /// <summary>위 테두리를 세 세로 재기 줄(x 180·200·220)이 다 지나게 끊는 자리</summary>
    private static readonly Rect Gap = new(170, 60, 60, 20);

    /// <summary>풍선 안 블록 — 풍선을 못 재면 줄 나눔·자리가 달라지는 글 (짧은 글은 배치가 달라도 픽셀이 같을 수 있음)</summary>
    private static TextBlockInfo InBubble() => new(160, 120, 240, 180, "あ", "오늘은 정말로 좋은 날씨라서 밖에 나가고 싶은데 너는 어때?", 20, false, "#000000");

    private static string WriteSource(TempDir dir, int w, int h)
    {
        var src = dir.At("src", "p.png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        using (var img = Solid(w, h, 200)) Assert.True(ImgIo.Write(src, img));
        return src;
    }

    /// <summary>결과 자리에 지운 조각 e1·블록 b1의 레이어 파일과 기록(판 3)을 씀 — 레이어 상자는 base 크기로 0~1000</summary>
    internal static SfxSidecar WriteDone(string outPath, string src, Mat baseImg, Point? patchAt, Mat? patch, Point layerAt, Mat layer, bool off = false)
    {
        var files = SfxFiles.ForOut(outPath);
        Directory.CreateDirectory(files.Dir);
        var patches = new List<SfxErasePatch>();
        if (patch != null)
        {
            var at = patchAt!.Value;
            Assert.True(ImgIo.Write(files.Erase("e1"), patch));
            patches.Add(new SfxErasePatch("e1", at.X, at.Y, patch.Width, patch.Height, baseImg.Width, baseImg.Height));
        }
        Assert.True(ImgIo.Write(files.Layer("b1"), layer));
        var box = SfxBox.FromPixels(layerAt.X, layerAt.Y, layerAt.X + layer.Width, layerAt.Y + layer.Height, baseImg.Width, baseImg.Height);
        var record = SfxSidecar.For(src) with
        {
            Regions = [new SfxRegion("FX001", box, 0.9)],
            ResolvedRegions = [new SfxResolved("FX001", "b1", DateTime.UnixEpoch)],
            Blocks = [new SfxBlock("b1", "FX001", box, "ドン", "쾅", new SfxLayer(true, "ドン", "쾅"))],
            ErasePatches = patches,
            Off = off,
        };
        SfxSidecar.Write(outPath, record);
        return record;
    }

    /// <summary>식자 전 원고(.neko\p.base.png)와 그 옆의 완료 기록 — 패치 (10,10) 20×20 회색 128, 레이어 (50,50) 10×10 검정</summary>
    private static (string Src, string Out, string BasePath) LetteredWithSfx(TempDir dir, Mat baseImg, bool off = false)
    {
        var src = WriteSource(dir, baseImg.Width, baseImg.Height);
        var outPath = dir.At("out", "p.png");
        var basePath = LetterSidecar.BasePathFor(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
        Assert.True(ImgIo.Write(basePath, baseImg));
        using var patch = Opaque(20, 20, 128);
        using var layer = Opaque(10, 10, 0);
        WriteDone(outPath, src, baseImg, new Point(10, 10), patch, new Point(50, 50), layer, off);
        return (src, outPath, basePath);
    }

    private static int B(Mat m, int x, int y) => m.At<Vec3b>(y, x).Item0;

    [Fact]
    public void Render_DrawOn_TextGoesOnTheDrawPicture()
    {
        using var img = Solid(300, 200, 255);
        using var draw = img.Clone();
        draw.Rectangle(new Rect(10, 10, 30, 30), Scalar.All(128), -1);
        var blocks = new[] { Block(100, 60, 200, 140) };

        using var plain = TextRenderer.Render(img, blocks, 1, 1, Arial(), out _, out _);
        using var drawn = TextRenderer.Render(img, blocks, 1, 1, Arial(), out _, out _, drawOn: draw);

        Assert.Equal(128, B(drawn, 20, 20));
        using var diff = new Mat();
        Cv2.Absdiff(plain, drawn, diff);
        using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
        gray.Rectangle(new Rect(10, 10, 30, 30), Scalar.All(0), -1);
        Assert.Equal(0, Cv2.CountNonZero(gray));
    }

    [Fact]
    public void Render_MeasuresOnImg_NotOnDrawOn()
    {
        // 효과음 패치가 풍선 테두리를 지워도 대사 배치는 그대로 — 재기는 패치 없는 그림으로
        using var img = Bubble();
        using var draw = img.Clone();
        draw.Rectangle(Gap, Scalar.All(255), -1);
        var blocks = new[] { InBubble() };

        using var a = TextRenderer.Render(img, blocks, 1, 1, Arial(), out _, out var plain);
        using var b = TextRenderer.Render(img, blocks, 1, 1, Arial(), out _, out var drawn, drawOn: draw);

        Assert.Equal(plain, drawn);
    }

    private static int Count(Mat img, Scalar lo, Scalar hi) { using var m = new Mat(); Cv2.InRange(img, lo, hi, m); return Cv2.CountNonZero(m); }

    [Fact]
    public void Render_DarkDrawPicture_KeepsTheTextColor()
    {
        // 어두움 판정(글자색·외곽선색 자동 반전)도 재는 그림으로 — 효과음이 글 아래를 어둡게 해도 글자 색은 그대로
        // 빨강 글·파랑 외곽선으로 어느 색이 그려졌는지 셈 (TextRendererAutoContrastTests와 같은 요령)
        var s = new AppSettings { LetterFontFamily = "Arial", LetterColorHex = "#FF0000", LetterOutlineColorHex = "#0000FF", LetterOutlineScale = 0, LetterAutoContrast = true };
        var block = new TextBlockInfo(100, 600, 500, 900, "", "HHHH", 20, false, "#FF0000", ManualRect: true, SizePx: 60);
        using var img = Solid(600, 1457, 255);
        using var draw = Solid(600, 1457, 60);

        using var r = TextRenderer.Render(img, [block], 1, 1, s, out _, out _, drawOn: draw);

        Assert.True(Count(r, new Scalar(0, 0, 200), new Scalar(70, 70, 255)) > 100);    // 빨강 글
        Assert.Equal(0, Count(r, new Scalar(200, 0, 0), new Scalar(255, 70, 70)));      // 파랑 없음
    }

    [Fact]
    public void Render_DrawOnOfAnotherSize_Throws()
    {
        using var img = Solid(300, 200, 255);
        using var draw = Solid(301, 200, 255);

        Assert.Throws<ArgumentException>(() => TextRenderer.Render(img, [Block(100, 60, 200, 140)], 1, 1, Arial(), out _, out _, drawOn: draw).Dispose());
    }

    [Fact]
    public void Compose_NoSfx_ReturnsNull_AndRetouchesTheBase()
    {
        using var b = Solid(60, 60, 255);
        using var retouch = new Mat(60, 60, MatType.CV_8UC4, Scalar.All(0));
        retouch.Rectangle(new Rect(10, 10, 5, 5), new Scalar(0, 0, 0, 255), -1);

        using var draw = LetterLayers.Compose(b, retouch, null);

        Assert.Null(draw);
        Assert.Equal(0, B(b, 12, 12));
    }

    [Fact]
    public void Compose_DrawHasPatchAndRetouch_LayerComesAfterTheDialogue()
    {
        using var dir = new TempDir();
        var src = WriteSource(dir, 60, 60);
        var outPath = dir.At("out", "p.png");
        using var b = Solid(60, 60, 255);
        using var patch = Opaque(20, 20, 128);
        using var layer = Opaque(5, 5, 60);
        var record = WriteDone(outPath, src, b, new Point(10, 10), patch, new Point(40, 40), layer);
        using var sfx = SfxOverlay.Load(SfxFiles.ForOut(outPath), record, b);
        using var retouch = new Mat(60, 60, MatType.CV_8UC4, Scalar.All(0));
        retouch.Rectangle(new Rect(15, 15, 5, 5), new Scalar(0, 0, 0, 255), -1);
        retouch.Rectangle(new Rect(40, 40, 5, 5), new Scalar(0, 0, 0, 255), -1);

        using var draw = LetterLayers.Compose(b, retouch, sfx);

        Assert.NotNull(draw);
        Assert.Equal(128, B(draw, 12, 12));    // 지운 조각
        Assert.Equal(0, B(draw, 16, 16));       // 손질이 조각 위
        Assert.Equal(0, B(draw, 41, 41));       // 생성 그림은 아직 — 대사를 그린 뒤에 얹음
        sfx!.ApplyLayers(draw);
        Assert.Equal(60, B(draw, 41, 41));      // 얹으면 손질 위
        Assert.Equal(255, B(b, 12, 12));        // 재는 그림엔 조각 없음
        Assert.Equal(0, B(b, 16, 16));          // 손질은 있음
    }

    /// <summary>대사 자리(20,20)-(180,120)를 덮는 불투명 회색 90 생성 그림이 있는 쪽 — 작업 그림·결과 자리·대사 블록·기록</summary>
    private static (string Src, string Work, string Out, TextBlockInfo Text, SfxSidecar Record) CoveredDialogue(TempDir dir)
    {
        var src = WriteSource(dir, 200, 200);
        var work = dir.At("work", "p.inpainted.png");
        Directory.CreateDirectory(Path.GetDirectoryName(work)!);
        using var white = Solid(200, 200, 255);
        Assert.True(ImgIo.Write(work, white));
        var outPath = dir.At("out", "p.png");
        using var cover = Opaque(160, 100, 90);
        var record = WriteDone(outPath, src, white, null, null, new Point(20, 20), cover);
        return (src, work, outPath, new TextBlockInfo(20, 20, 180, 120, "あ", "가나다라마바사", 40, false, "#000000"), record);
    }

    /// <summary>그 자리가 다 생성 그림 색(회색 90)인지 — 대사 글·외곽선이 위에 보이면 아님</summary>
    private static int NotCovered(string file)
    {
        using var result = ImgIo.Read(file);
        using var roi = new Mat(result, new Rect(20, 20, 160, 100));
        using var gray = roi.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var other = new Mat();
        Cv2.Compare(gray, Scalar.All(90), other, CmpTypes.NE);
        return Cv2.CountNonZero(other);
    }

    [Fact]
    public void LetterAndSave_SfxLayerIsDrawnAboveTheDialogue()
    {
        // Carrot: 만든 효과음은 쪽 블록 목록 끝이라 대사(외곽선 포함) 위에 그려짐 (generate-2)
        using var dir = new TempDir();
        var (src, work, outPath, text, record) = CoveredDialogue(dir);

        PipelineRunner.LetterAndSave(work, src, [text], outPath, Arial(), 0, 200, 200, false, record);

        Assert.Equal(0, NotCovered(outPath));
    }

    [Fact]
    public void RenderBlocks_SfxLayerIsDrawnAboveTheDialogue_SameAsTheJob()
    {
        // 경로판(결과 창 [다시 식자]·번역 표·화 전체 검수·--reletter)도 대사 위에 — 작업과 같은 그림
        using var dir = new TempDir();
        var (src, work, outPath, text, record) = CoveredDialogue(dir);
        PipelineRunner.LetterAndSave(work, src, [text], outPath, Arial(), 0, 200, 200, false, record);
        var again = dir.At("again", "p.png");

        TextRenderer.RenderBlocks(LetterSidecar.BasePathFor(outPath), src, 200, 200, [text], again, Arial());

        Assert.Equal(0, NotCovered(again));
        Assert.Equal(File.ReadAllBytes(outPath), File.ReadAllBytes(again));
    }

    [Fact]
    public void RenderBlocks_DonePieceBesideTheBase_IsDrawn()
    {
        // 결과 창 [다시 식자]·번역 표 들여오기·화 전체 검수·--reletter가 다 이 길
        using var dir = new TempDir();
        using var b = Solid(120, 100, 255);
        var (src, outPath, basePath) = LetteredWithSfx(dir, b);

        TextRenderer.RenderBlocks(basePath, src, 120, 100, [], outPath, Arial());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(128, B(result, 15, 15));
        Assert.Equal(0, B(result, 55, 55));
        using var baseAfter = ImgIo.Read(basePath);
        Assert.Equal(255, B(baseAfter, 15, 15));   // base 파일엔 안 굽음
    }

    [Fact]
    public void RenderBlocks_OffRecord_IsNotDrawn()
    {
        using var dir = new TempDir();
        using var b = Solid(120, 100, 255);
        var (src, outPath, basePath) = LetteredWithSfx(dir, b, off: true);

        TextRenderer.RenderBlocks(basePath, src, 120, 100, [], outPath, Arial());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(255, B(result, 15, 15));
        Assert.Equal(255, B(result, 55, 55));
    }

    [Fact]
    public void RenderBlocks_RecordOfAnotherSource_IsNotDrawn()
    {
        using var dir = new TempDir();
        using var b = Solid(120, 100, 255);
        var (_, outPath, basePath) = LetteredWithSfx(dir, b);
        var other = dir.At("other", "q.png");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        using (var img = Solid(120, 100, 10)) Assert.True(ImgIo.Write(other, img));

        TextRenderer.RenderBlocks(basePath, other, 120, 100, [], outPath, Arial());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(255, B(result, 55, 55));
    }

    [Fact]
    public void RenderBlocks_SourceResavedAtTheSamePath_IsStillDrawn()
    {
        // 기록의 주인은 결과 쪽 — 원고를 고쳐 같은 자리에 다시 저장해도 그 쪽의 효과음 (detect-m9)
        using var dir = new TempDir();
        using var b = Solid(120, 100, 255);
        var (src, outPath, basePath) = LetteredWithSfx(dir, b);
        using (var img = Solid(130, 90, 10)) Assert.True(ImgIo.Write(src, img));

        TextRenderer.RenderBlocks(basePath, src, 120, 100, [], outPath, Arial());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(0, B(result, 55, 55));
    }

    [Fact]
    public void RenderBlocks_CorruptRecord_RendersWithoutSfx()
    {
        // 깨진 기록은 그리는 길에선 없는 셈 (식자는 전과 같이)
        using var dir = new TempDir();
        using var b = Solid(120, 100, 255);
        var (src, outPath, basePath) = LetteredWithSfx(dir, b);
        File.WriteAllText(SfxSidecar.JsonPathFor(outPath), "{ broken");

        TextRenderer.RenderBlocks(basePath, src, 120, 100, [], outPath, Arial());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(255, B(result, 55, 55));
    }

    [Fact]
    public void RenderBlocks_LockedRecord_Throws()
    {
        // 백신·동기화가 쥔 기록을 '없음'으로 치면 효과음 빠진 결과물로 덮음
        using var dir = new TempDir();
        using var b = Solid(120, 100, 255);
        var (src, outPath, basePath) = LetteredWithSfx(dir, b);

        using (new FileStream(SfxSidecar.JsonPathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => TextRenderer.RenderBlocks(basePath, src, 120, 100, [], outPath, Arial()));

        Assert.False(File.Exists(outPath));
    }

    /// <summary>작업의 식자 걸음 재료: 원고·작업 그림(흰 200×200)·결과 자리와 완료 기록 (패치 (10,10) 회색 128, 레이어 (50,50) 검정)</summary>
    private static (string Src, string Work, string Out, SfxSidecar Record) JobPage(TempDir dir)
    {
        var src = WriteSource(dir, 200, 200);
        var work = dir.At("work", "p.inpainted.png");
        Directory.CreateDirectory(Path.GetDirectoryName(work)!);
        using var white = Solid(200, 200, 255);
        Assert.True(ImgIo.Write(work, white));
        var outPath = dir.At("out", "p.png");
        using var patch = Opaque(20, 20, 128);
        using var layer = Opaque(10, 10, 0);
        return (src, work, outPath, WriteDone(outPath, src, white, new Point(10, 10), patch, new Point(50, 50), layer));
    }

    private static TextBlockInfo Far() => new(120, 120, 180, 160, "あ", "가", 20, false, "#000000");

    [Fact]
    public void LetterAndSave_WithDoneRecord_DrawsPieces_BaseFileStaysPlain()
    {
        // 작업·[지우기]·묶음 다시 렌더링의 식자 걸음
        using var dir = new TempDir();
        var (src, work, outPath, record) = JobPage(dir);

        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, 200, 200, false, record);

        using var result = ImgIo.Read(outPath);
        Assert.Equal(128, B(result, 15, 15));
        Assert.Equal(0, B(result, 55, 55));
        using var baseAfter = ImgIo.Read(LetterSidecar.BasePathFor(outPath));
        Assert.Equal(255, B(baseAfter, 15, 15));   // 식자 전 원고 파일은 효과음 없는 그림
        Assert.NotNull(LetterSidecar.Load(outPath));
    }

    [Fact]
    public void LetterAndSave_RegionsOnlyRecord_SameBytesAsNoRecord()
    {
        // 감지만 한 쪽(A3의 기록)은 결과물·식자 전 원고가 기록 없는 쪽과 바이트까지 같음
        using var dir = new TempDir();
        var (src, work, outPath, _) = JobPage(dir);
        var plainOut = dir.At("plain", "p.png");
        var regionsOnly = SfxSidecar.For(src) with { Regions = [new SfxRegion("FX001", new SfxBox(250, 250, 50, 50), 0.9)] };

        PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, 200, 200, false, regionsOnly);
        PipelineRunner.LetterAndSave(work, src, [Far()], plainOut, Arial(), 0, 200, 200, false, null);

        Assert.Equal(File.ReadAllBytes(plainOut), File.ReadAllBytes(outPath));
        Assert.Equal(File.ReadAllBytes(LetterSidecar.BasePathFor(plainOut)), File.ReadAllBytes(LetterSidecar.BasePathFor(outPath)));
    }

    [Fact]
    public void LetterAndSave_LockedPiece_FailsBeforeWritingAnything()
    {
        using var dir = new TempDir();
        var (src, work, outPath, record) = JobPage(dir);

        using (new FileStream(SfxFiles.ForOut(outPath).Layer("b1"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => PipelineRunner.LetterAndSave(work, src, [Far()], outPath, Arial(), 0, 200, 200, false, record));

        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
    }

    [Fact]
    public void RenderBlocks_PatchThatOpensTheBubble_KeepsTheTextLayout()
    {
        // 패치가 풍선 테두리를 지워도 대사는 그대로 — 달라진 픽셀은 패치·레이어 자리 안뿐
        using var dir = new TempDir();
        using var b = Bubble();
        var src = WriteSource(dir, 400, 300);
        var outPath = dir.At("out", "p.png");
        var basePath = LetterSidecar.BasePathFor(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
        Assert.True(ImgIo.Write(basePath, b));
        using var gap = Opaque(Gap.Width, Gap.Height, 255);
        using var layer = Opaque(20, 20, 0);
        WriteDone(outPath, src, b, Gap.Location, gap, new Point(20, 20), layer);
        var plainOut = dir.At("plain", "p.png");
        var blocks = new[] { InBubble() };

        TextRenderer.RenderBlocks(basePath, src, 400, 300, blocks, outPath, Arial());
        File.Delete(SfxSidecar.JsonPathFor(outPath));
        TextRenderer.RenderBlocks(basePath, src, 400, 300, blocks, plainOut, Arial());

        using var with = ImgIo.Read(outPath);
        using var without = ImgIo.Read(plainOut);
        using var diff = new Mat();
        Cv2.Absdiff(with, without, diff);
        using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
        Assert.NotEqual(0, Cv2.CountNonZero(gray));   // 효과음은 얹힘
        gray.Rectangle(Gap, Scalar.All(0), -1);
        gray.Rectangle(new Rect(20, 20, 20, 20), Scalar.All(0), -1);
        Assert.Equal(0, Cv2.CountNonZero(gray));
    }
}
