using NekoManga.Core.Engine;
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


    private static readonly Rect PanelText = new(390, 1000, 120, 240);

    /// <summary>칸 옮긴 쪽: 위에 그림 띠와 풍선, 아래에 옅은 선이 지나가는 톤 칸과 그 위의 글 (글 둘레 80px은 선 없는 톤 — 어긋나도 조각째 가져가짐).
    /// shift면 아래 칸(글째)만 오른쪽으로 그만큼 옮겨 앉힘 (한국어판이 칸을 옮긴 판)</summary>
    private static Mat PanelPage(int textSeed, int shift = 0)
    {
        var img = White();
        Art(img, new Rect(50, 50, 900, 200), seed: 5);
        Bubble(img, UpperBubble);
        Glyphs(img, UpperText, textSeed);
        using var panel = new Mat(450, 800, MatType.CV_8UC1, Scalar.All(140));
        var rnd = new Random(8);
        for (int k = 0; k < 30; k++)
            Cv2.Line(panel, new Point(rnd.Next(800), rnd.Next(450)), new Point(rnd.Next(800), rnd.Next(450)), Scalar.All(210), 2, LineTypes.AntiAlias);
        Cv2.Rectangle(panel, Grow(new Rect(PanelText.X - 100, PanelText.Y - 820, PanelText.Width, PanelText.Height), 80), Scalar.All(140), -1);
        using (var slot = new Mat(img, new Rect(100 + shift, 820, 800, 450))) panel.CopyTo(slot);
        Glyphs(img, new Rect(PanelText.X + shift, PanelText.Y, PanelText.Width, PanelText.Height), textSeed + 100);
        return img;
    }

    /// <summary>칸 옮긴 쪽의 글자 감지 대역: 아래 글은 옮겨진 판도 잡게 블록 둘레 40px까지의 어두운 픽셀을 마스크로</summary>
    private static (IReadOnlyList<Rect>, Mat) DetectPanel(Mat page)
    {
        using var gray = new Mat();
        if (page.Channels() == 1) page.CopyTo(gray); else Cv2.CvtColor(page, gray, ColorConversionCodes.BGR2GRAY);
        using var upper = MaskOf(gray, UpperText);
        var mask = MaskOf(gray, Grow(PanelText, 40));
        Cv2.BitwiseOr(mask, upper, mask);
        return ([UpperText, PanelText], mask);
    }

    [Fact]
    public async Task Run_ATextInAPanelTheTranslatedEditionMoved_IsTakenFromWhereItMoved_AndTheBubbleInPlaceIsAsBefore()
    {
        // 한국어판이 아래 칸만 오른쪽으로 30px 옮겨 앉힘: 그 칸의 글은 옮긴 만큼 당겨 가져오고, 제자리 풍선은 전의 방식 그대로 — 그대로 둔 글이 없으니 알림도 없음
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PanelPage(textSeed: 1));
        Save(t.At("ko", "k.png"), PanelPage(textSeed: 11, shift: 30));
        var s = Settings(t, t.At("ko"));
        using var runner = new PipelineRunner(s) { WorkRootOverride = t.At("work"), OverlayDetectOverride = DetectPanel };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PanelPage(11);
        using var mine = PanelPage(1);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 제자리 풍선은 번역본의 글
        Assert.Equal(0, Differ(result, donor, Grow(PanelText, 40)));               // 옮겨진 칸의 글은 옮긴 만큼 당겨 온 번역본의 글 (어긋난 채 가져온 전의 조각은 버림)
        Assert.Equal(0, Differ(result, mine, new Rect(0, 0, W, 280)));             // 그림 띠는 받은 그림 그대로
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
    }


    [Fact]
    public async Task Run_WhenMatchingTextRegionsFails_ThePageKeepsWhatTheEarlierWayMoved_AndSaysSo()
    {
        // 번역본 쪽의 글자 감지가 던짐(모델·그래픽카드 오류): 그 쪽은 전의 방식으로 옮긴 것만 저장하고 알림, 작업은 안 멈춤
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PanelPage(textSeed: 1));
        Save(t.At("ko", "k.png"), PanelPage(textSeed: 11, shift: 30));
        var s = Settings(t, t.At("ko"));
        int calls = 0;
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"),
            OverlayDetectOverride = p => ++calls == 1 ? DetectPanel(p) : throw new InvalidOperationException("gpu"),   // loc:none
        };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PanelPage(11);
        using var mine = PanelPage(1);
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 전의 방식이 옮긴 풍선은 그대로 옴
        Assert.Contains("글 자리 짝짓기가 실패해", log.FinalOf(a).Stage);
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

    /// <summary>쪽 C 톤 위 글 곁의 가는 사선 자리 (조각에 딸려 듦)</summary>
    private static readonly Rect LineAt = new(LowerText.Right + 10, LowerText.Y + 90, 48, 40);
    /// <summary>쪽 C 톤 위 글 곁의 굵은 획 묶음 자리 (효과음 흉내)</summary>
    private static readonly Rect SfxAt = new(LowerText.Right + 8, LowerText.Y + 30, 90, 60);

    /// <summary>쪽 C에 번역본만 가는 사선(검열선 흉내)을 그음</summary>
    private static Mat WithLine(Mat page)
    {
        Cv2.Line(page, new Point(LineAt.Left + 2, LineAt.Top + 2), new Point(LineAt.Right - 3, LineAt.Bottom - 3), Scalar.All(0), 3, LineTypes.AntiAlias);
        return page;
    }

    /// <summary>쪽 C에 번역본만 흰 테 두른 굵은 획 묶음(효과음 흉내)을 그림</summary>
    private static Mat WithSoundEffect(Mat page)
    {
        Glyphs(page, SfxAt, seed: 9, ink: 255, thickness: 16);
        Glyphs(page, SfxAt, seed: 9, thickness: 10);
        return page;
    }

    /// <summary>효과음 글자 찾기 대역의 결과: 네모 하나를 효과음 글자로</summary>
    private static Mat GlyphsAt(Rect r)
    {
        var m = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(m, r, Scalar.All(255), -1);
        return m;
    }

    [Fact]
    public async Task Run_AThinLineBesideTheText_OutsideTheTranslatedEditionsTextPlace_StaysAsTheBase()
    {
        // 톤 위의 글 곁에 번역본만 가는 사선(검열선): 번역본 글자 감지가 글로 안 잡은 새 먹이라 받은 그림 그대로 두고 글은 가져옴
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), WithLine(PageC(textSeed: 11)));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = WithLine(PageC(11));
        using var mine = PageC(1);
        Assert.True(Differ(mine, donor, LineAt) > 50);                             // (번역본에 실제로 사선이 있음)
        Assert.Equal(0, Differ(result, mine, LineAt));                             // 사선 자리는 받은 그림 그대로
        Assert.Equal(0, Differ(result, donor, LowerText));                         // 톤 위의 글은 옴
        Assert.Equal(0, Differ(result, donor, UpperInside));                       // 풍선의 글도 옴
    }

    [Fact]
    public async Task Run_InkInsideALineTheLineFinderFound_ComesAlong()
    {
        // 글줄 감지(PP-OCR)가 그 사선 자리를 글줄로 잡으면 번역본 글 자리라 가져옴
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), WithLine(PageC(textSeed: 11)));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        runner.OverlayLinesOverride = _ => [Grow(LineAt, 4)];
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = WithLine(PageC(11));
        Assert.Equal(0, Differ(result, donor, LineAt));
    }

    [Fact]
    public async Task Run_ThickInkBesideTheText_AsksTheSoundEffectFinderOnce_AndComesWhereItSeesOne()
    {
        // 톤 위의 글 곁에 굵은 획 묶음: 그 쪽의 효과음 자리를 한 번 물어 그 안이면 통째로 가져옴 (번역본 그림으로 물음)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), WithSoundEffect(PageC(textSeed: 11)));
        var s = Settings(t, t.At("ko"));
        int asked = 0;
        bool sawDonor = false;
        using var runner = Runner(s, t);
        runner.OverlaySfxOverride = page =>
        {
            asked++;
            using var gray = new Mat();
            if (page.Channels() == 1) page.CopyTo(gray); else Cv2.CvtColor(page, gray, ColorConversionCodes.BGR2GRAY);
            using var donorPage = WithSoundEffect(PageC(11));
            sawDonor = Differ(gray, donorPage, SfxAt) == 0;
            return GlyphsAt(SfxAt);
        };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Equal(1, asked);
        Assert.True(sawDonor);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = WithSoundEffect(PageC(11));
        Assert.Equal(0, Differ(result, donor, SfxAt));
    }

    [Fact]
    public async Task Run_WhenTheSoundEffectFinderFails_ThatPageGoesOnWithoutSoundEffects_AndSaysSo()
    {
        // 효과음 자리 찾기가 던지면 그 쪽은 효과음 자리 없이 보고 알림 (작업은 안 멈춤)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), WithSoundEffect(PageC(textSeed: 11)));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        runner.OverlaySfxOverride = _ => throw new InvalidOperationException("gpu");   // loc:none
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Contains("효과음 자리 찾기가 실패해", log.FinalOf(a).Stage);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = WithSoundEffect(PageC(11));
        using var mine = PageC(1);
        Assert.Equal(0, Differ(result, donor, LowerText));                         // 글은 옴
        Assert.Equal(0, Differ(result, mine, SfxAt));                              // 효과음 자리를 모르니 굵은 획은 받은 그림 그대로
    }

    [Fact]
    public async Task Run_WhenTheTranslatedEditionsTextDetectionFails_PiecesComeAsBefore_AndSaysSo()
    {
        // 번역본 쪽의 글자 감지가 던지면 그 쪽의 조각은 전처럼 가져오고 알림
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), WithLine(PageC(textSeed: 11)));
        var s = Settings(t, t.At("ko"));
        int calls = 0;
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"),
            OverlayDetectOverride = p => ++calls == 1 ? Detect(p) : throw new InvalidOperationException("gpu"),   // loc:none
        };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Contains("번역본 글자 감지가 실패해", log.FinalOf(a).Stage);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = WithLine(PageC(11));
        Assert.Equal(0, Differ(result, donor, LineAt));                            // 전처럼 사선도 옴
        Assert.Equal(0, Differ(result, donor, LowerText));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_BringingFromATranslatedEdition_GetsTheLineAndSoundEffectModelsWithoutAsking(bool installed)
    {
        // 진짜 감지기로 도는 작업: 글줄 감지·효과음 자리 찾기 모델이 없으면 준비가 묻지 않고 받음 (있으면 안 받음)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        string Model(string file) => Path.Combine(s.RuntimeRoot, "models", file);
        WriteBytesFile(Model(Engine.TextDetector.ModelFile), 64);
        if (installed) { WriteBytesFile(Model(PpOcr.DetFile), 64); WriteBytesFile(Model(KoharuLayout.ModelFile), 64); }
        var installs = new List<Runtime.Component>();
        using var runner = new PipelineRunner(s)
        {
            WorkRootOverride = t.At("work"),
            InstallOverride = (c, p, ct) =>
            {
                installs.Add(c);
                p.Report(new Runtime.InstallProgress(c.Id, "1 / 2 MB", 50, 1, 2));
                WriteBytesFile(Path.Combine(s.RuntimeRoot, c.Probe), 64);
                return Task.CompletedTask;
            },
        };
        // 쪽 걸음에 들어서면 멈춤 (가짜 모델 파일을 불러 보지 않게)
        using var stop = new CancellationTokenSource();
        var log = new StopAtPage(stop);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync([a], log, stop.Token));

        Assert.True(log.Reached);                                                  // (준비는 다 지나감)
        if (installed) Assert.Empty(installs);
        else
        {
            Assert.Equal([Runtime.ComponentCatalog.ModelPpOcrDet, Runtime.ComponentCatalog.ModelKoharuLayout], installs);
            Assert.Contains(log.Items, p => p.Stage == "글줄 감지 모델 받는 중이다냥 — 1 / 2 MB");
        }
    }

    /// <summary>진행을 적다가 번역본에서 옮기는 걸음(55%)에 들어서면 멈추게 함</summary>
    private sealed class StopAtPage(CancellationTokenSource stop) : IProgress<PageProgress>
    {
        public readonly List<PageProgress> Items = [];
        public bool Reached;

        public void Report(PageProgress p)
        {
            lock (Items) Items.Add(p);
            if (p.Percent != 55) return;
            Reached = true;
            stop.Cancel();
        }
    }

    [Fact]
    public void DonorDetection_DetectsOncePerPage_AndRemembersAFailure()
    {
        // 번역본 글자 감지는 쪽마다 한 번 (계획의 글 자리와 갈아 끼우기가 같이 씀), 실패도 한 번만 돌리고 물을 때마다 같은 오류
        int calls = 0;
        using (var ok = new PipelineRunner.DonorDetection(() => { calls++; return new Mat(4, 4, MatType.CV_8UC1, Scalar.All(0)); }))
            Assert.Same(ok.Mask, ok.Mask);
        Assert.Equal(1, calls);

        calls = 0;
        using var bad = new PipelineRunner.DonorDetection(() => { calls++; throw new InvalidOperationException("gpu"); });   // loc:none
        Assert.Throws<InvalidOperationException>(() => bad.Mask);
        Assert.Throws<InvalidOperationException>(() => bad.Mask);
        Assert.Equal(1, calls);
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
        Assert.Equal(Path.GetFullPath(t.At("ko", "k.png")), record.Edition);       // 번역본 쪽 표시도 따라감 (다시 렌더링의 러너는 번역본 폴더를 모름)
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

    /// <summary>쪽 D: 풍선이 위에, 톤 위의 글이 아래에, 그 글 양옆에 바짝 붙은 넓은 새까만 먹 면 둘 (합치면 조각 넓이 한도를 넘음)</summary>
    private static Mat PageD(int textSeed)
    {
        var img = White();
        Cv2.Rectangle(img, new Rect(100, 850, 800, 450), Scalar.All(140), -1);
        Cv2.Rectangle(img, new Rect(135, 660, LowerText.Left - 10 - 135, 730), Scalar.All(0), -1);
        Cv2.Rectangle(img, new Rect(LowerText.Right + 12, 660, 765 - LowerText.Right - 12, 730), Scalar.All(0), -1);
        Bubble(img, UpperBubble);
        Glyphs(img, UpperText, textSeed);
        Glyphs(img, LowerText, textSeed + 100);
        return img;
    }

    [Fact]
    public async Task Run_AReceiverWithLiftedBlacks_StillGetsTheTextOverTone_OnItsOwnLevels()
    {
        // 받는 쪽은 검정이 뜬 판(38 + 0.85v), 번역본은 새까만 판: 글 곁의 먹 면이 통째로 차이로 보이면 조각이 그 면들을 삼켜 너무 커짐(자를 선 없음) —
        // 밝기 틀을 맞춰 보고, 얹는 글은 받는 쪽 틀로 옮김 (먹 면은 받는 쪽 그대로)
        using var t = new TempDir();
        using (var clean = PageD(textSeed: 1)) Save(t.At("vol1", "01.png"), Lifted(clean));
        var a = t.At("vol1", "01.png");
        Save(t.At("ko", "k.png"), PageD(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageD(11);
        using var expected = Lifted(donor);
        Assert.Equal(0, Differ(result, expected, new Rect(0, 0, W, H)));           // 두 글 다 번역본의 것, 밝기는 받는 쪽 틀
        Cv2.MinMaxLoc(result, out double darkest, out _);
        Assert.True(darkest >= 30, $"darkest {darkest}");                          // 새까만 픽셀이 안 들어옴
    }

    // ── 못 가져온 대사는 번역해 넣음 (사용자 결정 2026-12-16 — 효과음은 그대로) ──

    /// <summary>번역 대역: 정해 준 자리(쪽 전체면 글이 있는 자리)의 글을 흰색으로 지우고 그 자리마다 번역 블록 하나. sfx로 준 자리는 효과음이라 건드리지 않음</summary>
    private static PageTranslation FillStub(PipelineRunner.TranslateCall call, List<PipelineRunner.TranslateCall> seen, params Rect[] sfx)
    {
        lock (seen) seen.Add(call);
        using var img = ImgIo.Read(call.Work, ImreadModes.Grayscale);
        IEnumerable<Rect> places = call.Only ?? new[] { UpperText, LowerText }.Where(r => { using var roi = new Mat(img, r); using var ink = new Mat(); Cv2.Threshold(roi, ink, 127, 255, ThresholdTypes.BinaryInv); return Cv2.CountNonZero(ink) > 50; }).ToList();
        var blocks = new List<TextBlockInfo>();
        foreach (var r in places)
        {
            if (sfx.Any(x => (x & r).Width > 0 && (x & r).Height > 0)) continue;
            Cv2.Rectangle(img, r, Scalar.All(255), -1);
            blocks.Add(new TextBlockInfo(r.X, r.Y, r.Right, r.Bottom, "原文", "번역", 22, false, "#000000"));
        }
        var path = Path.Combine(call.WorkDir, call.Key + ".fill.png");
        Directory.CreateDirectory(call.WorkDir);
        Assert.True(ImgIo.Write(path, img));
        return new PageTranslation(path, blocks, Width: img.Width, Height: img.Height);
    }

    /// <summary>톤 위 글 자리에 번역본의 막대가 걸친 쌍 (그 글은 못 가져옴, 풍선의 글은 가져옴)</summary>
    private static string BarPair(TempDir t)
    {
        var a = Save(t.At("vol1", "01.png"), PageC(textSeed: 1));
        Save(t.At("ko", "k.png"), PageC(textSeed: 11, barX: LowerText.Right - 15));
        return a;
    }

    [Fact]
    public async Task Run_ATextThatCouldNotBeBrought_IsTranslatedAndLettered_TheBroughtTextIsLeftAlone()
    {
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        var seen = new List<PipelineRunner.TranslateCall>();
        Mat? given = null;
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = call => { given = ImgIo.Read(call.Work, ImreadModes.Grayscale); return FillStub(call, seen); };
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        var call = Assert.Single(seen);
        Assert.True(call.Fill);
        Assert.False(call.EraseOnly);
        Assert.Equal(LowerText, Assert.Single(call.Only!));                         // 못 가져온 자리만 번역함
        using var donor = PageC(11, barX: LowerText.Right - 15);
        using var mine = PageC(1);
        using (given) Assert.Equal(0, Differ(given!, donor, UpperInside));           // 번역은 글을 옮긴 그림에서
        var outPath = PipelineRunner.OutputPathFor(s, a);
        using var result = ImgIo.Read(outPath, ImreadModes.Grayscale);
        Assert.Equal(0, Differ(result, donor, UpperInside));                        // 가져온 글은 그대로
        Assert.Equal(0, CopiedBlack(result, mine, donor, Grow(BarAt(LowerText.Right - 15), 3)));   // 막대는 안 옴
        var record = LetterSidecar.Load(outPath)!;
        var block = Assert.Single(record.Blocks);
        Assert.Equal("번역", block.Translation);
        Assert.Equal((LowerText.X, LowerText.Y), (block.X1, block.Y1));
        using var before = ImgIo.Read(record.BasePath, ImreadModes.Grayscale);
        using var gone = new Mat(before, LowerText);
        Assert.True(Cv2.Mean(gone).Val0 > 250);                                    // 식자 전 원고에서 그 원문은 지워짐
        Assert.Contains("가져온 글 1곳 · 번역해 넣은 글 1곳 · 그대로 둔 글 0곳", log.FinalOf(a).Stage);
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public async Task Run_ALeftoverTheEngineTakesForASoundEffect_StaysUntouched()
    {
        // 못 가져온 글이 효과음이면(번역 엔진이 대사로 안 봄) 번역도 지우기도 안 함: 받는 쪽 그대로, 식자 블록 없음
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        var seen = new List<PipelineRunner.TranslateCall>();
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = call => FillStub(call, seen, LowerText);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Single(seen);
        var outPath = PipelineRunner.OutputPathFor(s, a);
        using var result = ImgIo.Read(outPath, ImreadModes.Grayscale);
        using var mine = PageC(1);
        Assert.Equal(0, Differ(result, mine, new Rect(100, 850, 800, 450)));       // 톤 위는 받은 그림 그대로
        Assert.Empty(LetterSidecar.Load(outPath)!.Blocks);
        Assert.Contains("1곳은 그대로 뒀다냥", log.FinalOf(a).Stage);
    }

    [Fact]
    public void FillSettings_KeepSoundEffectsAsTheyAre_WhateverTheUsersSoundEffectMode()
    {
        // 못 가져온 글 번역은 대사만: 사용자의 효과음 설정이 무엇이든 풍선 밖 효과음은 번역·지우기 대상이 아님
        foreach (var mode in new[] { "Keep", "Replace", "Review" })
        {
            var user = new AppSettings { EnableTranslate = true, SfxMode = mode, TranslateBubbleOnly = false };
            var fill = PipelineRunner.FillSettings(user);
            Assert.Equal(NekoManga.Core.Engine.BlockRole.Drop, NekoManga.Core.Engine.EmbeddedTranslator.Decide(looksSfx: true, inBubble: false, fill));
            Assert.Equal(NekoManga.Core.Engine.BlockRole.Dialogue, NekoManga.Core.Engine.EmbeddedTranslator.Decide(looksSfx: false, inBubble: false, fill));   // 풍선 밖 대사는 대사
            Assert.False(fill.SfxFlowInUse);
            Assert.Equal(mode, user.SfxMode);                                      // 사용자의 설정은 안 건드림
        }
    }

    [Theory]
    [InlineData(100, 100, 50, 80, true)]      // 같은 자리
    [InlineData(110, 120, 20, 20, true)]      // 자리 안의 작은 블록
    [InlineData(60, 60, 200, 200, true)]      // 자리를 품은 큰 블록
    [InlineData(140, 100, 50, 80, false)]     // 조금 걸침 (작은 쪽의 절반 아래)
    [InlineData(300, 300, 50, 50, false)]     // 딴 자리
    public void InAny_TellsWhetherABlockBelongsToAPlace(int x, int y, int w, int h, bool expected) =>
        Assert.Equal(expected, NekoManga.Core.Engine.EmbeddedTranslator.InAny(new Rect(x, y, w, h), [new Rect(100, 100, 50, 80)]));

    [Fact]
    public async Task Run_ATextThatIsTheSameInBothEditions_IsNotTranslated()
    {
        // 두 판에 같은 글(번역본도 그대로 둔 효과음)은 못 가져온 글이 아님: 번역을 부르지도 않음
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        var seen = new List<PipelineRunner.TranslateCall>();
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = call => FillStub(call, seen);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Empty(seen);
        Assert.Empty(LetterSidecar.Load(PipelineRunner.OutputPathFor(s, a))!.Blocks);
    }

    [Fact]
    public async Task Run_APageTheTranslatedEditionDoesNotHave_IsTranslatedWhole()
    {
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var lone = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        var seen = new List<PipelineRunner.TranslateCall>();
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = call => FillStub(call, seen);
        var log = new ProgressLog();

        await runner.RunAsync([a, lone], log, CancellationToken.None);

        var call = Assert.Single(seen);                                            // 가져온 쪽은 번역 안 부름
        Assert.Equal(lone, call.Work);
        Assert.Null(call.Only);                                                    // 쪽 전체
        Assert.True(call.Fill);
        Assert.Null(log.FinalOf(lone).Error);
        var blocks = LetterSidecar.Load(PipelineRunner.OutputPathFor(s, lone))!.Blocks;
        Assert.NotEmpty(blocks);
        Assert.All(blocks, b => Assert.Equal("번역", b.Translation));
        Assert.Contains($"번역본에 같은 쪽이 없어 대사 {blocks.Count}곳을 번역해 넣었다냥", log.FinalOf(lone).Stage);
        Assert.DoesNotContain("그대로 뒀다냥", log.FinalOf(lone).Stage);
    }

    [Fact]
    public async Task OverlaidPage_RecordsTheEditionPage_FilledPageDoesNot()
    {
        // 번역본에서 가져온 쪽의 식자 정보에만 짝이 된 번역본 쪽을 적음 (결과 창이 그 자리를 다시 가져올 때 씀) — 번역해 넣은 쪽·보통 번역 쪽은 칸이 안 생김
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var lone = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        var donorFile = Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using (var runner = Runner(s, t))
        {
            runner.TranslatePageOverride = call => FillStub(call, []);
            await runner.RunAsync([a, lone], new ProgressLog(), CancellationToken.None);
        }

        Assert.Equal(Path.GetFullPath(donorFile), LetterSidecar.Load(PipelineRunner.OutputPathFor(s, a))!.Edition);
        var loneOut = PipelineRunner.OutputPathFor(s, lone);
        Assert.NotEmpty(LetterSidecar.Load(loneOut)!.Blocks);
        Assert.DoesNotContain("\"Edition\"", File.ReadAllText(LetterSidecar.JsonPathFor(loneOut)));

        // 짝은 있지만 겹쳐 맞추지 못해 번역해 넣은 쪽도 칸이 안 생김
        using var t2 = new TempDir();
        var unaligned = Save(t2.At("vol1", "01.png"), PageA(textSeed: 1));
        using (var blotted = PageA(textSeed: 11))
        {
            Cv2.Rectangle(blotted, new Rect(0, 850, W, H - 850), Scalar.All(0), -1);
            Save(t2.At("ko", "k.png"), blotted.Clone());
        }
        var s2 = Settings(t2, t2.At("ko"));
        var log2 = new ProgressLog();
        using (var runner = Runner(s2, t2))
        {
            runner.TranslatePageOverride = call => FillStub(call, []);
            await runner.RunAsync([unaligned], log2, CancellationToken.None);
        }
        Assert.Contains("겹쳐 맞추지 못해", log2.FinalOf(unaligned).Stage);
        var unalignedOut = PipelineRunner.OutputPathFor(s2, unaligned);
        Assert.NotEmpty(LetterSidecar.Load(unalignedOut)!.Blocks);
        Assert.DoesNotContain("\"Edition\"", File.ReadAllText(LetterSidecar.JsonPathFor(unalignedOut)));

        // 번역본 폴더 없는 보통 번역
        var plain = Save(t.At("vol2", "01.png"), PageA(textSeed: 1));
        var normal = Settings(t, "");
        using (var runner = new PipelineRunner(normal) { WorkRootOverride = t.At("work2"), TranslatePageOverride = call => FillStub(call, []) })
            await runner.RunAsync([plain], new ProgressLog(), CancellationToken.None);
        var plainOut = PipelineRunner.OutputPathFor(normal, plain);
        Assert.NotEmpty(LetterSidecar.Load(plainOut)!.Blocks);
        Assert.DoesNotContain("\"Edition\"", File.ReadAllText(LetterSidecar.JsonPathFor(plainOut)));
    }

    [Fact]
    public async Task Run_WithoutATranslationEngine_LeavesTheTextInItsLanguage_AndSaysSoOnce()
    {
        // 번역 엔진(모델)이 없어도 작업은 돎: 못 가져온 글은 원문으로 두고 작업에 한 번만 알림
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var lone1 = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        var lone2 = Save(t.At("vol1", "03.png"), PageC(textSeed: 3));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a, lone1, lone2], log, CancellationToken.None);

        var ends = new[] { log.FinalOf(lone1), log.FinalOf(lone2) };
        Assert.All(ends, e => Assert.Null(e.Error));
        Assert.All(ends, e => Assert.Contains("번역본에 같은 쪽이 없어 그대로 뒀다냥", e.Stage));
        Assert.Single(ends, e => e.Stage.Contains("못 옮긴 글을 번역하지 못해 원문으로 뒀다냥 — 번역 엔진 모델이 아직 없다냥"));
        using var baseB = PageB(2);
        using var kept = ImgIo.Read(PipelineRunner.AsIsPathFor(PipelineRunner.OutputPathFor(s, lone1), lone1), ImreadModes.Grayscale);
        AssertSamePixels(baseB, kept);
    }

    [Fact]
    public async Task Run_WithTheFillTurnedOff_LeavesTheTextAsBefore()
    {
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        s.EditionFillTranslate = false;
        var seen = new List<PipelineRunner.TranslateCall>();
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = call => FillStub(call, seen);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Empty(seen);
        Assert.Contains("글 1곳을 옮기고 1곳은 그대로 뒀다냥", log.FinalOf(a).Stage);
        Assert.DoesNotContain("번역하지 못해", log.FinalOf(a).Stage);
        Assert.Empty(LetterSidecar.Load(PipelineRunner.OutputPathFor(s, a))!.Blocks);
    }

    // ── 원본 언어 '자동': 번역본 가져오기는 못 가져온 글을 번역해 넣을 때만 글자를 읽음 — 그때만 가림 ──

    [Fact]
    public async Task Run_AutoSource_TheLeftoverIsTranslatedInTheLanguageTheJobSaw()
    {
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        s.TranslateSource = "auto";
        var seen = new List<PipelineRunner.TranslateCall>();
        var read = new List<string>();
        using var runner = Runner(s, t);
        runner.SourceReadOverride = f => { read.Add(f); return ["你在干什么啊", "我不知道你在说什么"]; };
        runner.TranslatePageOverride = call => FillStub(call, seen);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Equal([a], read);
        Assert.Equal("zh", Assert.Single(seen).Source);
        Assert.Equal("원본 언어를 중국어로 봤다냥", runner.SourceNote);
        Assert.Equal("auto", s.TranslateSource);
    }

    [Fact]
    public async Task Run_AutoSource_WithTheFillTurnedOff_ReadsNothing()
    {
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        s.TranslateSource = "auto";
        s.EditionFillTranslate = false;
        using var runner = Runner(s, t);
        runner.SourceReadOverride = _ => throw new InvalidOperationException("읽으면 안 됨");
        runner.TranslatePageOverride = call => FillStub(call, []);
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        Assert.Null(log.FinalOf(a).Error);
        Assert.Null(runner.SourceNote);
    }

    [Fact]
    public async Task Run_AutoSource_WithoutTheReadingModels_LeavesTheTextInItsLanguage_LikeWithoutAnEngine()
    {
        // 가릴 엔진의 모델이 없어도 가져오기는 돎 (못 가져온 글은 원문으로 두고 알림 — 엔진이 없을 때와 같게)
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var lone = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.TranslateSource = "auto";
        using var runner = Runner(s, t);
        var log = new ProgressLog();

        await runner.RunAsync([a, lone], log, CancellationToken.None);

        Assert.Null(log.FinalOf(lone).Error);
        Assert.Contains("못 옮긴 글을 번역하지 못해 원문으로 뒀다냥 — 원본 언어 '자동'에 쓸 글자 읽기 모델이 아직 없다냥", log.FinalOf(lone).Stage);
        Assert.Null(runner.SourceNote);
    }

    [Fact]
    public async Task Run_AutoSource_TheFillEngineIsTheOneOfTheLanguageTheJobSaw()
    {
        // 중국어로 가린 작업은 중국어용 엔진이 있으면 못 가져온 글을 번역하러 감 (고른 일본어 엔진의 모델이 없어도) — 가짜 모델이라 그 쪽의 번역은 실패
        using var t = new TempDir();
        var a = Save(t.At("vol1", "01.png"), PageA(textSeed: 1));
        var lone = Save(t.At("vol1", "02.png"), PageB(textSeed: 2));
        Save(t.At("ko", "k.png"), PageA(textSeed: 11));
        var s = Settings(t, t.At("ko"));
        s.TranslateSource = "auto";
        s.OnnxGpu = "Off";
        foreach (var file in new[] { NekoManga.Core.Engine.TextDetector.ModelFile, LamaInpainter.ModelFile }.Concat(PpOcr.Files))
            WriteBytesFile(Path.Combine(s.RuntimeRoot, "models", file), 64);
        using var runner = Runner(s, t);
        runner.SourceReadOverride = _ => ["你在干什么啊", "我不知道你在说什么"];
        var log = new ProgressLog();

        await runner.RunAsync([a, lone], log, CancellationToken.None);

        // 엔진을 만들어 번역하러 갔다가 (가짜 모델이라) 그 쪽의 번역만 실패 — 엔진이 없다는 알림이 아님
        Assert.Contains("못 옮긴 글을 번역하지 못해 원문으로 뒀다냥", log.FinalOf(lone).Stage);
        Assert.DoesNotContain(log.Items, p => (p.Stage + p.Error).Contains("모델이 아직 없다냥"));
    }

    [Fact]
    public async Task Run_WhenTheTranslationOfTheLeftoverFails_ThatPageKeepsTheBroughtText_AndSaysWhy()
    {
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = _ => throw new InvalidOperationException("번역기 오류");
        var log = new ProgressLog();

        await runner.RunAsync([a], log, CancellationToken.None);

        var end = log.FinalOf(a);
        Assert.Null(end.Error);                                                    // 그 쪽의 실패가 아님
        Assert.Contains("못 옮긴 글을 번역하지 못해 원문으로 뒀다냥 — 번역기 오류", end.Stage);
        Assert.Contains("글 1곳을 옮기고 1곳은 그대로 뒀다냥", end.Stage);
        using var result = ImgIo.Read(PipelineRunner.OutputPathFor(s, a), ImreadModes.Grayscale);
        using var donor = PageC(11, barX: LowerText.Right - 15);
        Assert.Equal(0, Differ(result, donor, UpperInside));                        // 가져온 글은 지킴
    }

    [Fact]
    public async Task Run_StoppedWhileTranslatingTheLeftover_Stops()
    {
        // [멈추기]는 번역 실패로 삼키지 않음 (작업이 멈춤)
        using var t = new TempDir();
        var a = BarPair(t);
        var s = Settings(t, t.At("ko"));
        using var stop = new CancellationTokenSource();
        using var runner = Runner(s, t);
        runner.TranslatePageOverride = _ => { stop.Cancel(); throw new OperationCanceledException(stop.Token); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync([a], new ProgressLog(), stop.Token));
    }
}
