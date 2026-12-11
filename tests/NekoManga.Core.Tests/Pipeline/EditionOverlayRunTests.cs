using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.EditionOverlayTests;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>번역본에서 말풍선 가져오기를 러너의 작업으로 돌림 (번역을 켜고 번역본 폴더를 정한 작업):
/// 쪽마다 번역본에서 같은 쪽을 찾아 풍선의 글을 옮기고, 결과물과 글 없는 식자 정보를 남김. 글자 읽기·번역 모델은 안 씀 (감지는 대역).</summary>
public class EditionOverlayRunTests
{
    private static readonly Rect UpperBubble = new(300, 300, 400, 460), UpperText = new(440, 410, 120, 240), UpperInside = new(360, 380, 280, 300);
    private static readonly Rect LowerBubble = new(250, 800, 400, 460), LowerText = new(390, 910, 120, 240), LowerInside = new(310, 880, 280, 300);

    /// <summary>쪽 A: 풍선이 위에, 그림이 아래에. 쪽 B: 그림이 위에, 풍선이 아래에 (축소 그림으로 가려지게 다른 짜임)</summary>
    private static Mat PageA(int textSeed)
    {
        var img = White();
        Art(img, new Rect(100, 900, 800, 400), seed: 5);
        Bubble(img, UpperBubble);
        Glyphs(img, UpperText, textSeed);
        return img;
    }

    private static Mat PageB(int textSeed)
    {
        var img = White();
        Art(img, new Rect(100, 100, 800, 500), seed: 6);
        Bubble(img, LowerBubble);
        Glyphs(img, LowerText, textSeed);
        return img;
    }

    /// <summary>쪽 C: 풍선이 위에, 톤 위의 글이 아래에 (풍선 밖의 글). barX면 그 글 곁 톤 위의 그 자리에 검은 막대 (BarAt)</summary>
    private static Mat PageC(int textSeed, int? barX = null)
    {
        var img = White();
        Cv2.Rectangle(img, new Rect(100, 850, 800, 450), Scalar.All(140), -1);
        Bubble(img, UpperBubble);
        Glyphs(img, UpperText, textSeed);
        Glyphs(img, LowerText, textSeed + 100);
        if (barX is int x) Cv2.Rectangle(img, BarAt(x), Scalar.All(0), -1);
        return img;
    }

    /// <summary>쪽 C의 막대 자리 (톤 위 글의 곁, 120×22)</summary>
    private static Rect BarAt(int x) => new(x, LowerText.Y + 90, 120, 22);

    private static string Save(string path, Mat img)
    {
        using (img) Assert.True(ImgIo.Write(path, img));
        return path;
    }

    /// <summary>글자 감지 대역: 두 풍선의 글 자리를 블록으로, 그 안의 어두운 픽셀을 3px 불려 마스크로</summary>
    private static (IReadOnlyList<Rect>, Mat) Detect(Mat page)
    {
        using var gray = new Mat();
        if (page.Channels() == 1) page.CopyTo(gray); else Cv2.CvtColor(page, gray, ColorConversionCodes.BGR2GRAY);
        using var upper = MaskOf(gray, UpperText);
        var mask = MaskOf(gray, LowerText);
        Cv2.BitwiseOr(mask, upper, mask);
        return ([UpperText, LowerText], mask);
    }

    private static AppSettings Settings(TempDir t, string donorDir)
    {
        var s = EnginelessSettings(t);
        s.EnableTranslate = true;
        s.TranslatedEditionDir = donorDir;
        return s;
    }

    private static PipelineRunner Runner(AppSettings s, TempDir t) => new(s) { WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect };

    [Fact]
    public async Task Run_PutsTheTranslatedEditionsBubbleTextOnEachPage_FoundByThePictureInOrder()
    {
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var b = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        // 번역본은 파일 이름도 쪽 수도 다름(앞에 표지가 하나 더) — 이름이 아니라 그림으로, 쪽의 차례를 지키며 짝을 찾음 (이름의 숫자는 수로: 2 < 10)
        using (var cover = White()) { Art(cover, new Rect(50, 50, 900, 1300), seed: 9); ImgIo.Write(t.At("ko", "1.png"), cover); }
        Save(t.At("ko", "2.png"), PageA(textSeed: 11));
        Save(t.At("ko", "10.png"), PageB(textSeed: 12));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a, b], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Null(log.FinalOf(b).Error);
        using var donorA = PageA(11); using var donorB = PageB(12);
        using var baseA = PageA(1); using var baseB = PageB(2);
        using var outA = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var outB = ImgIo.Read(PipelineRunner.OutputPathFor(s, b), ImreadModes.Grayscale);
        Assert.Equal(0, Differ(outA, donorA, UpperInside));                        // 풍선 안은 번역본의 글
        Assert.Equal(0, Differ(outB, donorB, LowerInside));
        Assert.True(Differ(outA, baseA, UpperInside) > 2000);
        Assert.Equal(0, Differ(outA, baseA, new Rect(0, 800, W, H - 800)));        // 풍선 밖(그림)은 받는 쪽 그대로
        Assert.Equal(0, Differ(outB, baseB, new Rect(0, 0, W, 700)));
    }


    /// <summary>표지(컬러): 넓은 그림 위에 큰 제목. 번역본 표지는 같은 그림에 다른 제목(과 덧칠한 띠)</summary>
    private static Mat Cover(int titleSeed, bool band = false)
    {
        using var gray = White();
        Art(gray, new Rect(50, 50, 900, 1300), seed: 9);
        Glyphs(gray, new Rect(200, 200, 600, 300), titleSeed, ink: 250, cell: 100, thickness: 12);
        if (band) Cv2.Rectangle(gray, new Rect(300, 900, 300, 40), Scalar.All(0), -1);
        var img = new Mat();
        Cv2.CvtColor(gray, img, ColorConversionCodes.GRAY2BGR);
        // 그림에 색을 입힘 (파랑을 반으로 — 채도 있는 표지)
        using var art = new Mat(img, new Rect(50, 50, 900, 1300));
        var ch = art.Split();
        ch[0].ConvertTo(ch[0], -1, 0.5);
        Cv2.Merge(ch, art);
        foreach (var c in ch) c.Dispose();
        return img;
    }

    /// <summary>컬러 그림을 회색으로 (견주기용)</summary>
    private static Mat GrayOf(Mat img)
    {
        var g = new Mat();
        Cv2.CvtColor(img, g, ColorConversionCodes.BGR2GRAY);
        return g;
    }

    [Fact]
    public async Task Run_TheCover_IsTheTranslatedEditionsCoverWhole_AndSaysSo()
    {
        // 표지(번역본 첫 쪽과 짝지은 앞쪽 쪽)는 번역본 표지를 통째로 씀 (사용자 결정 2026-12-10 "표지는 그냥 번역본 표지를 통째로") — 색 있는 큰 제목은 조각으로 못 옮김.
        // 통째로라 번역본 표지의 것(덧칠한 띠도)이 다 옴. 다른 쪽은 전처럼 글 자리만
        using var t = new TempDir();
        var cover = Save(t.At("vol1", "01.png"), Cover(titleSeed: 1));
        var a = Save(t.At("vol1", "02.png"), PageA(textSeed: 1));
        Save(t.At("ko", "1.png"), Cover(titleSeed: 11, band: true));
        Save(t.At("ko", "2.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([cover, a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(cover).Error);
        Assert.Contains("표지는 번역본 표지를 통째로", log.FinalOf(cover).Stage);
        using var donorCover = Cover(11, band: true);
        using var donorGray = GrayOf(donorCover);
        using var outCover = ImgIo.Read(PipelineRunner.OutputPathFor(s, cover), ImreadModes.Grayscale);
        Assert.Equal(0, Differ(outCover, donorGray, new Rect(0, 0, W, H)));
        Assert.DoesNotContain("표지는", log.FinalOf(a).Stage);
        using var baseA = PageA(1);
        using var outA = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        Assert.Equal(0, Differ(outA, baseA, new Rect(0, 800, W, H - 800)));        // 다른 쪽의 그림은 받는 쪽 그대로
    }

    [Fact]
    public async Task Run_APageFarIntoTheWork_IsNotTakenForTheCover_EvenIfItMatchesTheTranslatedEditionsFirstPage()
    {
        // 번역본의 첫 쪽(컬러)이 받는 쪽의 셋째 쪽(컬러)과 짝지어짐(번역본이 앞 두 쪽이 없는 판): 앞쪽이 아니면 표지로 안 봄 — 통째로 안 덮음
        using var t = new TempDir();
        var p1 = Save(t.At("vol1", "01.png"), PageB(textSeed: 1));
        var p2 = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        var p3 = Save(t.At("vol1", "03.png"), Cover(titleSeed: 3));
        Save(t.At("ko", "1.png"), Cover(titleSeed: 13, band: true));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([p1, p2, p3], log, CancellationToken.None);

        Assert.DoesNotContain("표지는", log.FinalOf(p3).Stage);
        using var base3 = Cover(3);
        using var base3Gray = GrayOf(base3);
        using var out3 = ImgIo.Read(PipelineRunner.OutputPathFor(s, p3), ImreadModes.Grayscale);
        Assert.Equal(0, Differ(out3, base3Gray, new Rect(300, 900, 300, 40)));      // 번역본의 띠가 안 옴
    }

    [Fact]
    public async Task Run_LeavesALetterRecordWithoutBlocks_SoTheResultWindowCanStillAddTextAndRetouch()
    {
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);

        await runner.RunAsync([a], new ProgressLog(), CancellationToken.None);

        var outPath = PipelineRunner.OutputPathFor(s, a);
        var record = LetterSidecar.Load(outPath);
        Assert.NotNull(record);
        Assert.Empty(record.Blocks);
        using var basePng = ImgIo.Read(LetterSidecar.BasePathFor(outPath), ImreadModes.Grayscale);
        using var result = ImgIo.Read(outPath, ImreadModes.Grayscale);
        AssertSamePixels(result, basePng);                                         // 식자 전 원고 = 옮긴 그림 (글 블록이 없어 결과물과 같음)
        Assert.Empty(FilesUnder(t.At("work")));                                    // 작업 폴더는 치움
    }

    [Fact]
    public async Task Run_TextOutsideTheBubbleOverTone_ComesAsAPiece_AndNothingIsReportedLeft()
    {
        // 풍선 밖 톤 위의 글: 획으로는 못 옮겨도 그림 조각째 가져옴 — 그대로 둔 글이 없으니 알림도 없음
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), PageC(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageC(11);
        Assert.Equal(0, Differ(result, donor, new Rect(0, 0, W, H)));              // 풍선의 글도 톤 위의 글도 번역본의 것
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task Run_ATextWithACensorBarBesideIt_ComesWithoutTheBar()
    {
        // 톤 위의 글 곁에 번역본의 검은 막대: 조각에 딸려 들어도 막대 자리만 도려내 받는 쪽 그대로 두고 글은 가져옴 — 그대로 둔 글이 없으니 알림도 없음
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), PageC(textSeed: 11, barX: LowerText.Right + 14));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageC(11);
        using var mine = PageC(1);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 풍선의 글은 옴
        Assert.Equal(0, Differ(result, donor, LowerText));                         // 톤 위의 글도 옴
        Assert.Equal(0, Differ(result, mine, BarAt(LowerText.Right + 14)));        // 막대 자리는 받은 그림 그대로
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task Run_ATextWithACensorBarOverItsPlace_IsLeftAsItWas_AndTheRowSaysSo()
    {
        // 번역본의 검은 막대가 톤 위 글 자리까지 들어옴: 그 글은 그대로 두고(막대도 안 옴) 그 장에 알림
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), PageC(textSeed: 11, barX: LowerText.Right - 15));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageC(11);
        using var mine = PageC(1);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 풍선의 글은 옴
        Assert.Equal(0, Differ(result, mine, new Rect(100, 850, 800, 450)));       // 톤 위는 받은 그림 그대로 (글도 막대 자리도)
        Assert.Contains("글 1곳을 옮기고 1곳은 그대로 뒀다냥", log.FinalOf(a).Stage);
    }


    [Fact]
    public async Task Run_WithTheCensorDetector_ATextWithABarOverItsPlace_ComesWithoutTheBar_AndTheBaseStrokesUnderItAreMended()
    {
        // 검열 감지기(대역)가 막대를 찾으면: 막대는 도려내고(받는 쪽 그대로) 그 밑에 남는 받는 쪽 획은 메우고 글은 가져옴 — 그대로 둔 글이 없으니 알림도 없음
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), PageC(textSeed: 11, barX: LowerText.Right - 15));
        var s = Settings(t, t.At("ko"));
        int asked = 0;
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect,
            OverlayCensorOverride = donor => { asked++; return RectMask(donor.Width, donor.Height, BarAt(LowerText.Right - 15)); },
        };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Equal(1, asked);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageC(11, barX: LowerText.Right - 15);
        using var mine = PageC(1);
        Assert.Equal(0, CopiedBlack(result, mine, donor, Grow(BarAt(LowerText.Right - 15), 3)));   // 막대는 안 옴
        Assert.Equal(0, Differ(result, donor, new Rect(LowerText.X, LowerText.Y, 80, LowerText.Height)));   // 톤 위의 글은 옴
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 풍선의 글도
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task Run_WhenTheCensorDetectorFails_ThatPageGoesOnWithoutIt()
    {
        // 감지기가 던지면(모델·그래픽카드 오류) 그 쪽은 감지기 없이 전처럼 — 막대가 글 자리에 든 글은 그대로 두고 알림, 작업은 안 멈춤
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), PageC(textSeed: 11, barX: LowerText.Right - 15));
        var s = Settings(t, t.At("ko"));
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect,
            OverlayCensorOverride = _ => throw new InvalidOperationException("gpu"),   // loc:none
        };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageC(11);
        using var mine = PageC(1);
        Assert.Equal(0, Differ(result, donor, UpperInside));
        Assert.Equal(0, Differ(result, mine, new Rect(100, 850, 800, 450)));       // 톤 위는 받은 그림 그대로
        Assert.Contains("글 1곳을 옮기고 1곳은 그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task Run_ATextThatIsTheSameInBothEditions_IsNotReportedAsLeft()
    {
        // 쪽 A의 아래 블록은 그림 위의 것이고 두 판에 같음 (안 옮긴 효과음 꼴): 못 옮긴 글이 아니니 알리지 않음
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task Run_WithCensorRemovalOn_RemovesFirst_ThenBringsTheBubbleTextOntoThatPicture()
    {
        // 검열 제거 + 번역본에서 가져오기: 화 전체의 검열 제거가 먼저 돌고, 글은 검열을 지운 그림 위에 옮김
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.EnableDecensor = true; s.DecensorMode = "Basic"; s.DecensorReview = false; s.CollectCorrections = false; s.OnnxGpu = "Off";
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", NekoManga.Core.Engine.LamaInpainter.ActiveModelFile), 64);
        var censored = new Rect(300, 1000, 120, 40);                               // 그림 위의 한 자리를 '검열'로 잡아 회색으로 고침
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect,
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, censored),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask),
        };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageA(11);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 글은 번역본의 것
        using var gray = new Mat(result, new Rect(censored.X + 4, censored.Y + 4, censored.Width - 8, censored.Height - 8));
        Cv2.MinMaxLoc(gray, out double lo, out double hi);
        Assert.Equal((128, 128), (lo, hi));                                        // 검열 자리는 고친 그림 그대로
    }

    [Fact]
    public async Task Redo_OfAPageWhoseTextCameFromATranslatedEdition_KeepsThatText_AndTheLetterRecordFollows()
    {
        // 검열 제거 + 번역본에서 가져오기로 끝난 장을 결과 창의 [지우기]로 다시 돌림: 옮긴 글은 식자 전 원고에만 있음 —
        // 검열 제거 전 원고에서 시작하면 옮긴 글을 잃음. 식자 전 원고에서 시작하고, 블록 없는 식자 정보도 새 그림을 따라감
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.EnableDecensor = true; s.DecensorMode = "Basic"; s.DecensorReview = true; s.CollectCorrections = false; s.OnnxGpu = "Off";
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", NekoManga.Core.Engine.LamaInpainter.ActiveModelFile), 64);
        var censored = new Rect(300, 1000, 120, 40);
        var inside = new Rect(censored.X + 4, censored.Y + 4, censored.Width - 8, censored.Height - 8);
        var outPath = PipelineRunner.OutputPathFor(s, a);
        using (var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect,
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, censored),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask),
        })
        {
            runner.PageWaiting += pg => runner.ConfirmPage(pg.File);
            var log = new ProgressLog();
            await runner.RunAsync([a], log, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Null(log.FinalOf(a).Error);
        }

        // 결과 창의 러너: 번역본 폴더를 모름 (그 실행에만 쓰는 값). 다시 지운 자리는 200으로 칠해 처음 것(128)과 가림
        s.TranslatedEditionDir = "";
        using var redo = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work2"),
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, censored),   // (감지 모델 없이 준비를 지나가게 — 다시 렌더링은 저장한 마스크를 씀)
            RepairOverride = (img, mask) => img.SetTo(new Scalar(200, 200, 200), mask),
        };
        var again = new ProgressLog();
        await redo.RedoPageAsync(a, again, CancellationToken.None, options: new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));

        Assert.Null(again.FinalOf(a).Error);
        using var donor = PageA(11);
        using var result = ImgIo.Read(outPath, ImreadModes.Grayscale);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 옮긴 글이 그대로
        using (var spot = new Mat(result, inside))
        {
            Cv2.MinMaxLoc(spot, out double lo, out double hi);
            Assert.Equal((200, 200), (lo, hi));                                    // 검열 자리는 다시 지운 그림
        }
        var record = LetterSidecar.Load(outPath);
        Assert.NotNull(record);
        Assert.Empty(record!.Blocks);
        using var before = ImgIo.Read(record.BasePath, ImreadModes.Grayscale);
        Assert.Equal(0, Differ(before, donor, UpperInside));                       // 식자 전 원고에도 옮긴 글
        using (var spot = new Mat(before, inside))
        {
            Cv2.MinMaxLoc(spot, out double lo, out double hi);
            Assert.Equal((200, 200), (lo, hi));                                    // 식자 전 원고도 새 그림 (결과 창에서 글을 넣어도 다시 지운 것이 남음)
        }
    }

    [Fact]
    public async Task Redo_ThatStartsFromThePictureBeforeCensorRemoval_LeavesABlocklessLetterRecordAlone()
    {
        // 블록 없는 식자 정보가 있어도 검열 제거 전 원고에서 시작한 다시 렌더링은 그 식자 정보를 안 건드림 (그 식자 전 원고에서 시작한 장만 새 그림으로 다시 남김)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.EnableDecensor = true; s.DecensorMode = "Basic"; s.DecensorReview = true; s.CollectCorrections = false; s.OnnxGpu = "Off";
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", NekoManga.Core.Engine.LamaInpainter.ActiveModelFile), 64);
        var censored = new Rect(300, 1000, 120, 40);
        var inside = new Rect(censored.X + 4, censored.Y + 4, censored.Width - 8, censored.Height - 8);
        var outPath = PipelineRunner.OutputPathFor(s, a);
        using (var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect,
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, censored),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask),
        })
        {
            runner.PageWaiting += pg => runner.ConfirmPage(pg.File);
            await runner.RunAsync([a], new ProgressLog(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        }
        // 이 장의 기록을 '검열 제거 전 원고에서 다시 시작하는 장'으로 고쳐 둠
        (MaskSidecar.Load(outPath)! with { Colorized = false }).Save(outPath);
        s.TranslatedEditionDir = "";
        using var redo = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work2"),
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, censored),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(200, 200, 200), mask),
        };

        await redo.RedoPageAsync(a, new ProgressLog(), CancellationToken.None, options: new PipelineRunner.RedoPageOptions(DecensorAndLetterOnly: true));

        using var donor = PageA(11);
        using var before = ImgIo.Read(LetterSidecar.BasePathFor(outPath), ImreadModes.Grayscale);
        Assert.Equal(0, Differ(before, donor, UpperInside));                       // 식자 전 원고는 그대로 (옮긴 글)
        using var spot = new Mat(before, inside);
        Cv2.MinMaxLoc(spot, out double lo, out double hi);
        Assert.Equal((128, 128), (lo, hi));                                        // 처음 지운 그림 그대로
    }

    [Fact]
    public async Task Run_APageTheTranslatedEditionDoesNotHave_IsKeptAsItIs_AndSaysSo()
    {
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var lone = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a, lone], log, CancellationToken.None);

        var end = log.FinalOf(lone);
        Assert.Null(end.Error);
        Assert.Contains("번역본에 같은 쪽이 없어", end.Stage);
        Assert.Contains("옮길 글 없음", end.Stage);                                // 검열 얘기가 아님 ('검열 없음 — 원본 그대로'가 아니라)
        using var baseB = PageB(2);
        using var kept = ImgIo.Read(PipelineRunner.AsIsPathFor(PipelineRunner.OutputPathFor(s, lone), lone), ImreadModes.Grayscale);
        AssertSamePixels(baseB, kept);
        Assert.DoesNotContain("번역본에 같은 쪽이 없어", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task RunAgain_KeepsTheTextAddedByHandInTheResultWindow()
    {
        // 번역본에서 가져온 뒤 결과 창에서 손으로 넣은 글([새 글 넣기])은 번역본 폴더를 정한 채 다시 돌려도 남음 (사용자 결정 "넣은 글도 남김")
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        var outPath = PipelineRunner.OutputPathFor(s, a);
        using (var first = Runner(s, t)) await first.RunAsync([a], new ProgressLog(), CancellationToken.None);
        var record = LetterSidecar.Load(outPath)!;
        var byHand = new NekoManga.Core.Engine.TextBlockInfo(120, 1000, 260, 1080, "", "손글", 12, false, "#000000", Added: true);
        (record with { Blocks = [byHand] }).Save(outPath);
        using var again = Runner(s, t);
        var log = new ProgressLog();

        await again.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        var kept = Assert.Single(LetterSidecar.Load(outPath)!.Blocks);
        Assert.True(kept.Added);
        Assert.Equal("손글", kept.Translation);
        using var result = ImgIo.Read(outPath, ImreadModes.Grayscale);
        using var donor = PageA(11);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 풍선의 글은 다시 번역본의 것
    }

    [Fact]
    public async Task RunAgain_WithADamagedLetterRecord_SaysSo_AndStillBringsTheBubbles()
    {
        // 전의 식자 정보가 깨져 손으로 넣은 글을 못 읽음: 그 장을 멈추지 않고(영영 다시 못 돌림) 알리고 감
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        var outPath = PipelineRunner.OutputPathFor(s, a);
        using (var first = Runner(s, t)) await first.RunAsync([a], new ProgressLog(), CancellationToken.None);
        File.WriteAllText(LetterSidecar.JsonPathFor(outPath), "{ 깨진 json");
        using var again = Runner(s, t);
        var log = new ProgressLog();

        await again.RunAsync([a], log, CancellationToken.None);

        var end = log.FinalOf(a);
        Assert.Null(end.Error);
        Assert.Contains("손으로 넣은 글을 읽지 못했다냥", end.Stage);
        using var result = ImgIo.Read(outPath, ImreadModes.Grayscale);
        using var donor = PageA(11);
        Assert.Equal(0, Differ(result, donor, UpperInside));
    }

    [Fact]
    public async Task Run_APageThatCannotBeOpened_FailsAlone_TheOthersStillGetTheirBubbles()
    {
        // 목록에는 있는데 열 수 없는 쪽(돌리기 전에 지워짐·옮겨짐·잠김): 쪽 짝짓기가 그 쪽 하나 때문에 통째로 실패하면 모든 쪽이 실패함
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var gone = t.At("vol1", "02.png");
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a, gone], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.NotNull(log.FinalOf(gone).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageA(11);
        Assert.Equal(0, Differ(result, donor, UpperInside));
    }

    [Fact]
    public async Task Run_ATranslatedPageThatVanishesAfterPairing_LeavesThatPageAsItIs_AndSaysSo()
    {
        // 짝은 작업을 시작할 때 지어 둠. 그 뒤(검토를 기다리는 사이) 번역본의 그 쪽이 없어지면 그 장은 글을 못 옮긴 채 저장하고 알림 (검열을 지운 그림은 버리지 않음)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var k = Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.EnableDecensor = true; s.DecensorMode = "Basic"; s.DecensorReview = true; s.CollectCorrections = false; s.OnnxGpu = "Off";
        WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", NekoManga.Core.Engine.LamaInpainter.ActiveModelFile), 64);
        var censored = new Rect(300, 1000, 120, 40);
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"), OverlayDetectOverride = Detect,
            DetectorOverride = (img, _) => RectMask(img.Width, img.Height, censored),
            RepairOverride = (img, mask) => img.SetTo(new Scalar(128, 128, 128), mask),
        };
        runner.PageWaiting += pg => { File.Delete(k); runner.ConfirmPage(pg.File); };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        var end = log.FinalOf(a);
        Assert.Null(end.Error);
        Assert.Contains("읽지 못해", end.Stage);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var basePage = PageA(1);
        Assert.Equal(0, Differ(result, basePage, UpperInside));                    // 글은 받는 쪽 것 그대로
        using var spot = new Mat(result, new Rect(censored.X + 4, censored.Y + 4, censored.Width - 8, censored.Height - 8));
        Cv2.MinMaxLoc(spot, out double lo, out double hi);
        Assert.Equal((128, 128), (lo, hi));                                        // 검열을 지운 그림은 저장됨
    }

    [Fact]
    public async Task Run_WhenNoPageOfTheJobIsInTheTranslatedEdition_DoesNotStart_AndSaysSo()
    {
        // 다른 책의 번역본 폴더가 정해진 채 [시작]: 쪽마다 '그대로 둠'으로 끝나 '전부 완료'라고 하면 아무것도 안 옮겨진 걸 모름 → 시작하지 않고 알림
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageB(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync([a], new ProgressLog(), CancellationToken.None));

        Assert.Contains("같은 쪽이 하나도 없다냥", ex.Message);
        Assert.False(File.Exists(PipelineRunner.OutputPathFor(s, a)));
    }

    [Fact]
    public async Task Run_WithColorizationOn_DoesNotStart()
    {
        // 옮긴 글이 채색에 뭉개짐 — 시작할 때 알림 (ComfyUI가 없다는 안내보다 먼저)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.EnableAutoColor = true;
        using var runner = Runner(s, t);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync([a], new ProgressLog(), CancellationToken.None));

        Assert.Contains("채색과 같이 못 쓴다냥", ex.Message);
        Assert.False(File.Exists(PipelineRunner.OutputPathFor(s, a)));
    }

    [Theory]
    [InlineData(false)]   // 폴더가 없음
    [InlineData(true)]    // 폴더에 그림이 없음
    public async Task Run_TranslatedEditionFolderMissingOrEmpty_DoesNotStart(bool exists)
    {
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        if (exists) WriteBytesFile(t.At("ko", "notes.txt"), 8);
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => runner.RunAsync([a], new ProgressLog(), CancellationToken.None));

        Assert.Contains("번역본 폴더", ex.Message);
        Assert.False(File.Exists(PipelineRunner.OutputPathFor(s, a)));
    }

    [Fact]
    public async Task Run_NeedsOnlyTheTextDetector_NotTheReadingOrErasingModels()
    {
        // 모델이 하나도 없는 런타임: 감지 대역이 있으면 돌고, 없으면 글자 감지 모델을 받으라고 알림 (글자 읽기·번역 모델 얘기가 아님)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var bare = new PipelineRunner(s) { WorkRootOverride = t.At("work") };

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => bare.RunAsync([a], new ProgressLog(), CancellationToken.None));

        Assert.Contains("글자 감지 모델", ex.Message);
        using var runner = Runner(s, t);
        var log = new ProgressLog();
        await runner.RunAsync([a], log, CancellationToken.None);
        Assert.Null(log.FinalOf(a).Error);
    }

    [Fact]
    public async Task Run_WithoutAFolder_IsTheOrdinaryTranslation()
    {
        // 번역본 폴더를 안 정했으면 전과 같은 번역 작업 (모델이 없으니 번역 엔진 모델을 받으라는 안내)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var s = Settings(t, "");
        using var runner = Runner(s, t);

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() => runner.RunAsync([a], new ProgressLog(), CancellationToken.None));

        Assert.Contains("번역 엔진 모델", ex.Message);
    }

    [Fact]
    public void TranslatedEditionDir_IsForThisSessionOnly()
    {
        // 책마다 다른 폴더라 설정 파일에 안 적음. 작업용 사본(ShallowClone)에는 따라감
        using var t = new TempDir();
        var s = new AppSettings { EnableTranslate = true, TranslatedEditionDir = @"D:\books\ko" };

        Assert.True(s.UsesTranslatedEdition);
        Assert.Equal(@"D:\books\ko", s.ShallowClone().TranslatedEditionDir);
        Assert.DoesNotContain("TranslatedEdition", System.Text.Json.JsonSerializer.Serialize(s));
        Assert.False(new AppSettings { EnableTranslate = false, TranslatedEditionDir = @"D:\books\ko" }.UsesTranslatedEdition);
        Assert.False(new AppSettings { EnableTranslate = true, TranslatedEditionDir = "  " }.UsesTranslatedEdition);
    }

    [Fact]
    public void TextRegen_IsNotUsedWhenTheTextComesFromATranslatedEdition()
    {
        // 글자 자리 다시 그리기(ComfyUI)는 글을 지우는 번역 작업의 것 — 번역본에서 가져올 때는 엔진을 깨우지 않음
        var s = new AppSettings { EnableTranslate = true, TextRegen = true, EnableAutoColor = false, EnableDecensor = false };
        Assert.True(s.UsesTextRegen);
        Assert.True(s.UsesComfy);
        s.TranslatedEditionDir = @"D:\books\ko";
        Assert.False(s.UsesTextRegen);
        Assert.False(s.UsesComfy);
    }
}
