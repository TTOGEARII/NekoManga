using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>손질 레이어의 사이드카(RetouchSidecar): 파일로 쓰고 읽기, 어느 원고의 것인지 가리기, 식자 걸음이 base에 얹기</summary>
public class RetouchSidecarTests
{
    private static Mat Solid(int w, int h, byte gray) => new(h, w, MatType.CV_8UC3, new Scalar(gray, gray, gray));

    /// <summary>(x1,y1)-(x2,y2)에 검정을 꽉 채운 레이어</summary>
    private static Mat LayerWithBlackBox(int w, int h, Rect box)
    {
        var layer = new Mat(h, w, MatType.CV_8UC4, Scalar.All(0));
        layer.Rectangle(box, new Scalar(0, 0, 0, 255), -1);
        return layer;
    }

    private static void WritePng(string path, Mat img)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Assert.True(ImgIo.Write(path, img));
    }

    private static Vec3b Px(Mat m, int x, int y) => m.At<Vec3b>(y, x);

    /// <summary>원고 파일(길이가 있는 png)과 결과 자리를 임시 폴더에 지음</summary>
    private static (string Source, string Out) Page(TempDir dir, string name = "p")
    {
        var src = dir.At("src", name + ".png");
        using var img = Solid(60, 60, 200);
        WritePng(src, img);
        return (src, dir.At("out", name + ".png"));
    }

    [Fact]
    public void SaveThenLoad_RoundTripsTheLayer()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using var layer = new Mat(60, 60, MatType.CV_8UC4, Scalar.All(0));
        layer.Set(10, 20, new Vec4b(1, 2, 3, 255));
        layer.Set(11, 20, new Vec4b(200, 150, 100, 77));   // 반투명도 그대로

        RetouchSidecar.Save(outPath, src, layer);
        using var loaded = RetouchSidecar.Load(outPath, src, 60, 60);

        Assert.NotNull(loaded);
        Assert.Equal(new Vec4b(1, 2, 3, 255), loaded!.At<Vec4b>(10, 20));
        Assert.Equal(new Vec4b(200, 150, 100, 77), loaded.At<Vec4b>(11, 20));
        Assert.Equal(0, loaded.At<Vec4b>(30, 30).Item3);
        Assert.True(File.Exists(RetouchSidecar.PngPathFor(outPath)));
        Assert.EndsWith(Path.Combine(".neko", "p.retouch.png"), RetouchSidecar.PngPathFor(outPath));
        Assert.EndsWith(Path.Combine(".neko", "p.retouch.json"), RetouchSidecar.JsonPathFor(outPath));
    }

    [Fact]
    public void Save_EmptyLayer_DeletesBothFiles()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var painted = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, painted);
        Assert.True(File.Exists(RetouchSidecar.JsonPathFor(outPath)));
        using var empty = new Mat(60, 60, MatType.CV_8UC4, Scalar.All(0));

        RetouchSidecar.Save(outPath, src, empty);

        Assert.False(File.Exists(RetouchSidecar.PngPathFor(outPath)));
        Assert.False(File.Exists(RetouchSidecar.JsonPathFor(outPath)));
        Assert.Null(RetouchSidecar.Load(outPath, src, 60, 60));
    }

    [Fact]
    public void Load_OtherSource_ReturnsNull()
    {
        // 고정 출력 폴더에서 다른 원고가 같은 결과 자리에 옴: 그 레이어를 얹으면 안 됨
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        var other = dir.At("other", "q.png");
        using (var img = Solid(60, 60, 10)) WritePng(other, img);
        var sameNameOtherPicture = dir.At("other", "p.png");
        using (var img = Solid(80, 90, 10)) WritePng(sameNameOtherPicture, img);   // 이름은 같고 길이가 다름

        Assert.Null(RetouchSidecar.Load(outPath, other, 60, 60));
        Assert.Null(RetouchSidecar.Load(outPath, sameNameOtherPicture, 60, 60));
    }

    [Fact]
    public void Load_MovedSourceWithSameNameAndLength_Loads()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        var moved = dir.At("moved", "p.png");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.Move(src, moved);

        using var loaded = RetouchSidecar.Load(outPath, moved, 60, 60);

        Assert.NotNull(loaded);
    }

    [Fact]
    public void Load_SizeMismatch_ReturnsNull()
    {
        // 채색을 켜고 다시 돌려 식자 전 원고의 크기가 달라짐
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);

        Assert.Null(RetouchSidecar.Load(outPath, src, 120, 120));
    }

    [Fact]
    public void Load_NotBgra_ReturnsNull()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        using (var bgr = Solid(60, 60, 0)) WritePng(RetouchSidecar.PngPathFor(outPath), bgr);   // 알파가 없는 그림이 그 자리에

        Assert.Null(RetouchSidecar.Load(outPath, src, 60, 60));

        File.WriteAllBytes(RetouchSidecar.PngPathFor(outPath), [1, 2, 3, 4, 5]);   // 깨진 파일

        Assert.Null(RetouchSidecar.Load(outPath, src, 60, 60));
    }

    [Fact]
    public void Load_PngWithoutJson_ReturnsNull()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        File.Delete(RetouchSidecar.JsonPathFor(outPath));

        Assert.Null(RetouchSidecar.Load(outPath, src, 60, 60));
    }

    /// <summary>식자 전 원고(.neko\p.base.png, 흰 판)와 그 옆의 손질 레이어를 지음</summary>
    private static (string Source, string Out, string BasePath) LetteredPage(TempDir dir, bool withLayer)
    {
        var (src, outPath) = Page(dir);
        var basePath = LetterSidecar.BasePathFor(outPath);
        using (var white = Solid(60, 60, 255)) WritePng(basePath, white);
        if (withLayer)
        {
            using var layer = LayerWithBlackBox(60, 60, new Rect(10, 10, 20, 20));
            RetouchSidecar.Save(outPath, src, layer);
        }
        return (src, outPath, basePath);
    }

    [Fact]
    public void RenderBlocks_AppliesTheLayerBesideTheBase()
    {
        // 결과 창 [다시 식자]·번역 표 들여오기·화 전체 검수·--reletter가 다 이 길: base 파일을 읽어 식자함
        using var dir = new TempDir();
        var (src, outPath, basePath) = LetteredPage(dir, withLayer: true);

        TextRenderer.RenderBlocks(basePath, src, 60, 60, [], outPath, new AppSettings());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(0, Px(result, 15, 15).Item0);
        Assert.Equal(255, Px(result, 40, 40).Item0);
        using var baseAfter = ImgIo.Read(basePath);
        Assert.Equal(255, Px(baseAfter, 15, 15).Item0);   // base 파일은 자동 결과 그대로
    }

    [Fact]
    public void RenderBlocks_NoLayer_SameAsBefore()
    {
        using var dir = new TempDir();
        var (src, outPath, basePath) = LetteredPage(dir, withLayer: false);

        TextRenderer.RenderBlocks(basePath, src, 60, 60, [], outPath, new AppSettings());

        using var result = ImgIo.Read(outPath);
        using var white = Solid(60, 60, 255);
        using var diff = new Mat();
        Cv2.Absdiff(result, white, diff);
        using var flat = diff.Reshape(1);
        Assert.Equal(0, Cv2.CountNonZero(flat));
    }

    [Fact]
    public void RenderBlocks_LayerOfAnotherSource_IsNotApplied()
    {
        using var dir = new TempDir();
        var (src, outPath, basePath) = LetteredPage(dir, withLayer: true);
        var other = dir.At("other", "q.png");
        using (var img = Solid(60, 60, 10)) WritePng(other, img);

        TextRenderer.RenderBlocks(basePath, other, 60, 60, [], outPath, new AppSettings());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(255, Px(result, 15, 15).Item0);
    }

    [Fact]
    public void RenderBlocks_BrokenLayer_StillRenders()
    {
        using var dir = new TempDir();
        var (src, outPath, basePath) = LetteredPage(dir, withLayer: true);
        File.WriteAllBytes(RetouchSidecar.PngPathFor(outPath), [9, 9, 9]);

        TextRenderer.RenderBlocks(basePath, src, 60, 60, [], outPath, new AppSettings());

        using var result = ImgIo.Read(outPath);
        Assert.Equal(255, Px(result, 15, 15).Item0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LetterAndSave_AppliesTheLayer_AndLeavesTheBaseFileUnretouched(bool workIsOurPng)
    {
        // 작업·[지우기]·묶음 다시 렌더링의 식자 걸음: 새로 만든 base에도 손질이 다시 얹힘
        using var dir = new TempDir();
        var src = dir.At("src", "p.png");
        var work = dir.At("work", "p.inpainted.png");
        var outPath = dir.At("out", "p.png");
        using (var white = Solid(200, 200, 255)) { WritePng(src, white); WritePng(work, white); }
        using (var layer = LayerWithBlackBox(200, 200, new Rect(10, 10, 30, 30))) RetouchSidecar.Save(outPath, src, layer);
        var block = new TextBlockInfo(120, 120, 180, 160, "あ", "가", 20, false, "#000000");

        PipelineRunner.LetterAndSave(work, src, [block], outPath, new AppSettings { LetterFontFamily = "Arial" }, 0, 200, 200, workIsOurPng);

        using var result = ImgIo.Read(outPath);
        Assert.Equal(0, Px(result, 20, 20).Item0);        // 결과물에는 손질이 얹힘
        Assert.Equal(255, Px(result, 60, 60).Item0);
        using var baseAfter = ImgIo.Read(LetterSidecar.BasePathFor(outPath));
        Assert.Equal(255, Px(baseAfter, 20, 20).Item0);   // 식자 전 원고 파일은 손질 없는 그림
        Assert.NotNull(LetterSidecar.Load(outPath));
    }

    [Fact]
    public void LetterAndSave_NoLayer_ResultIsTheLetteredBase()
    {
        using var dir = new TempDir();
        var src = dir.At("src", "p.png");
        var work = dir.At("work", "p.inpainted.png");
        var outPath = dir.At("out", "p.png");
        using (var white = Solid(200, 200, 255)) { WritePng(src, white); WritePng(work, white); }
        var block = new TextBlockInfo(120, 120, 180, 160, "あ", "가", 20, false, "#000000");

        PipelineRunner.LetterAndSave(work, src, [block], outPath, new AppSettings { LetterFontFamily = "Arial" }, 0, 200, 200, false);

        using var result = ImgIo.Read(outPath);
        Assert.Equal(255, Px(result, 20, 20).Item0);
        Assert.False(File.Exists(RetouchSidecar.PngPathFor(outPath)));
    }

    [Fact]
    public void Save_WithTheRecordedLength_StillBelongsAfterTheSourceMoved()
    {
        // 폴더를 옮긴 뒤 손질을 저장하는 결과 창: 아는 원고 경로가 옛 자리(없는 파일)라 길이를 못 잼 → 식자 정보에 적힌 길이를 받아 적음.
        // 러너는 새 자리의 원고로 묻고, 창은 식자 정보의 옛 경로로 물음 — 둘 다 제 것으로 알아봐야 함
        using var dir = new TempDir();
        var (now, outPath) = Page(dir);
        var gone = dir.At("old", "p.png");
        using var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10));

        RetouchSidecar.Save(outPath, gone, layer, new FileInfo(now).Length);

        using var forRunner = RetouchSidecar.Load(outPath, now, 60, 60);
        Assert.NotNull(forRunner);
        using var forWindow = RetouchSidecar.Load(outPath, gone, 60, 60);
        Assert.NotNull(forWindow);
    }

    [Fact]
    public void Load_SamePathButTheFileWasReplaced_ReturnsNull()
    {
        // 같은 자리에 다른 그림이 옴 (다음 화를 같은 이름으로 덮어씀): 앞 화의 손질을 얹으면 안 됨
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        long before = new FileInfo(src).Length;
        using (var other = Solid(60, 60, 90))
        {
            other.Rectangle(new Rect(3, 7, 31, 17), Scalar.All(255), -1);
            other.Line(new Point(0, 59), new Point(59, 0), Scalar.All(0), 3);
            WritePng(src, other);
        }
        Assert.NotEqual(before, new FileInfo(src).Length);   // 크기(60×60)는 같고 파일 길이가 다름

        Assert.Null(RetouchSidecar.Load(outPath, src, 60, 60));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_FileStaysLocked_ThrowsInsteadOfSayingThereIsNoLayer(bool lockThePng)
    {
        // 다른 프로그램(백신·동기화)이 쥔 레이어를 '없음'으로 치면 손질이 빠진 결과물로 덮음
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        string png = RetouchSidecar.PngPathFor(outPath), json = RetouchSidecar.JsonPathFor(outPath);

        using (new FileStream(lockThePng ? png : json, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var ex = Assert.Throws<IOException>(() => RetouchSidecar.Load(png, json, src, 60, 60, retries: 1, waitMs: 20));
            Assert.Contains("잠시 뒤", ex.Message);
        }

        using var after = RetouchSidecar.Load(outPath, src, 60, 60);   // 놓이면 다시 읽힘
        Assert.NotNull(after);
    }

    [Fact]
    public void Load_FileBrieflyLocked_WaitsAndLoads()
    {
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        string png = RetouchSidecar.PngPathFor(outPath), json = RetouchSidecar.JsonPathFor(outPath);
        // 다른 프로그램처럼 쥐었다가 0.15초 뒤에 놓음 — 전용 스레드로 (스레드풀로 놓으면 느린 CI에서 다시 읽기보다 늦음)
        var held = new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = new Thread(() => { Thread.Sleep(150); held.Dispose(); }) { IsBackground = true };
        release.Start();

        using var loaded = RetouchSidecar.Load(png, json, src, 60, 60, retries: 60, waitMs: 25);
        release.Join();

        Assert.NotNull(loaded);
    }

    [Fact]
    public void Load_BrokenJson_ReturnsNull()
    {
        // 깨진 기록은 쥐인 것과 달리 없는 셈 (식자는 전과 같이 돎)
        using var dir = new TempDir();
        var (src, outPath) = Page(dir);
        using (var layer = LayerWithBlackBox(60, 60, new Rect(5, 5, 10, 10))) RetouchSidecar.Save(outPath, src, layer);
        File.WriteAllText(RetouchSidecar.JsonPathFor(outPath), "{ not json");

        Assert.Null(RetouchSidecar.Load(outPath, src, 60, 60));
    }

    [Fact]
    public void LetterAndSave_LayerStaysLocked_FailsThePageBeforeWritingAnything()
    {
        // 식자 걸음: 쥐여 있는 손질 레이어를 없는 셈 치고 그리면 손질이 빠진 결과물이 '완료'로 남음 → 그 장의 실패, 식자 전 원고·식자 정보·결과물은 손대지 않음
        using var dir = new TempDir();
        var src = dir.At("src", "p.png");
        var work = dir.At("work", "p.inpainted.png");
        var outPath = dir.At("out", "p.png");
        using (var white = Solid(200, 200, 255)) { WritePng(src, white); WritePng(work, white); }
        using (var layer = LayerWithBlackBox(200, 200, new Rect(10, 10, 30, 30))) RetouchSidecar.Save(outPath, src, layer);
        var block = new TextBlockInfo(120, 120, 180, 160, "あ", "가", 20, false, "#000000");

        using (new FileStream(RetouchSidecar.PngPathFor(outPath), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => PipelineRunner.LetterAndSave(work, src, [block], outPath, new AppSettings { LetterFontFamily = "Arial" }, 0, 200, 200, false));

        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(LetterSidecar.BasePathFor(outPath)));
        Assert.False(File.Exists(LetterSidecar.JsonPathFor(outPath)));
    }
}
