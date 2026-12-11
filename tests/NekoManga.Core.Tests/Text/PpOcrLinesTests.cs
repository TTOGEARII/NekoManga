using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>PP-OCRv6_manga(중국어 원고의 글자 읽기 — 줄 감지 + 줄 인식)의 모델 밖 계산(<see cref="PpOcrLines"/>): 감지 배율·흰 캔버스·줄 상자 뽑기·읽는 차례·줄 입력·CTC 풀기.
/// 기준은 모델 저장소의 examples/onnx_openvino.py와, 실제 원고 72조각으로 고른 짜임(조각을 쪽 크기에 맞춘 배율로 줄여 흰 캔버스 가운데에 — 작업 노트 translate-letter.md).
/// 여기가 원본과 어긋나면 모델은 학습 때와 다른 입력을 받는다 — 오류 없이 읽기만 나빠진다.</summary>
public class PpOcrLinesTests
{
    // ── 감지 배율: 쪽의 긴 변이 960이 되게 (쪽의 일부가 아닌 조각은 제 크기) ──

    [Theory]
    [InlineData(149, 260, 2040, 2880, 960.0 / 2880)]   // 실제 원고의 블록 조각
    [InlineData(300, 200, 1000, 700, 0.96)]
    [InlineData(100, 100, 640, 800, 1.2)]              // 작은 쪽은 키움 (원본과 같게)
    [InlineData(149, 260, 149, 260, 1.0)]              // 쪽의 일부가 아닌 조각: 줄이지도 키우지도 않음
    [InlineData(2000, 1200, 2000, 1200, 0.48)]         // 쪽 전체를 조각으로 준 것: 긴 변 960
    public void DetRatio_FitsThePageLongSideTo960(int cropW, int cropH, int wholeW, int wholeH, double expected)
    {
        Assert.Equal(expected, PpOcrLines.DetRatio(new Size(cropW, cropH), new Size(wholeW, wholeH)), 9);
    }

    [Fact]
    public void DetRatio_ReadsThePageSizeFromACropThatIsAViewOfThePage()
    {
        using var page = new Mat(2880, 2040, MatType.CV_8UC3, Scalar.All(255));
        using var view = new Mat(page, new Rect(500, 600, 149, 260));
        using var alone = view.Clone();

        Assert.Equal(960.0 / 2880, PpOcrLines.DetRatio(view), 9);
        Assert.Equal(1.0, PpOcrLines.DetRatio(alone), 9);   // 복사본은 쪽을 모름
    }

    // ── 흰 캔버스: 같은 비율로 줄인 조각을 가운데에, 테는 16px 이상, 크기는 32의 배수 ──

    [Theory]
    [InlineData(149, 260, 1.0 / 3, 50, 87, 96, 128, 23, 20)]
    [InlineData(600, 90, 0.5, 300, 45, 352, 96, 26, 25)]
    [InlineData(2, 1, 1.0, 2, 1, 64, 64, 31, 31)]
    [InlineData(64, 64, 1.0, 64, 64, 96, 96, 16, 16)]     // 테가 딱 16
    [InlineData(65, 64, 1.0, 65, 64, 128, 96, 31, 16)]
    public void CanvasFor_ScalesEvenly_AndCentresOnAMultipleOf32(int w, int h, double ratio, int sw, int sh, int cw, int ch, int ox, int oy)
    {
        var c = PpOcrLines.CanvasFor(w, h, ratio);

        Assert.Equal(new PpOcrLines.Canvas(sw, sh, cw, ch, ox, oy), c);
        Assert.True(c.OffX >= PpOcrLines.Border && c.OffY >= PpOcrLines.Border);
        Assert.Equal(0, c.Width % 32);
        Assert.Equal(0, c.Height % 32);
    }

    [Fact]
    public void DetInput_PutsTheCropOnWhite_NormalizedPerChannelInBgrOrder()
    {
        // 조각 2×1: (B,G,R) = (0,128,255) · (255,255,255)
        using var crop = new Mat(1, 2, MatType.CV_8UC3, Scalar.All(255));
        crop.Set(0, 0, new Vec3b(0, 128, 255));
        var c = PpOcrLines.CanvasFor(2, 1, 1.0);

        var x = PpOcrLines.DetInput(crop, c);

        int plane = c.Width * c.Height;
        Assert.Equal(3 * plane, x.Length);
        float At(int ch, int px, int py) => x[ch * plane + py * c.Width + px];
        // 채널 0·1·2 = B·G·R 그대로 (원본은 BGR 그림에 평균 0.485·0.456·0.406, 표준편차 0.229·0.224·0.225를 차례로 검)
        Assert.Equal((0f / 255f - 0.485f) / 0.229f, At(0, 31, 31), 5);
        Assert.Equal((128f / 255f - 0.456f) / 0.224f, At(1, 31, 31), 5);
        Assert.Equal((255f / 255f - 0.406f) / 0.225f, At(2, 31, 31), 5);
        // 조각 밖은 흰 바탕
        foreach (var (px, py) in new[] { (0, 0), (30, 31), (33, 31), (31, 30), (63, 63), (32, 31) })
        {
            Assert.Equal((1f - 0.485f) / 0.229f, At(0, px, py), 5);
            Assert.Equal((1f - 0.456f) / 0.224f, At(1, px, py), 5);
            Assert.Equal((1f - 0.406f) / 0.225f, At(2, px, py), 5);
        }
    }

    // ── 확률 지도 → 줄 상자 ──

    private static readonly PpOcrLines.Canvas BlockCanvas = PpOcrLines.CanvasFor(149, 260, 1.0 / 3);   // 50×87 → 96×128, (23, 20)

    private static Mat Prob(params (Rect Area, double Value)[] blobs)
    {
        var prob = new Mat(BlockCanvas.Height, BlockCanvas.Width, MatType.CV_32FC1, Scalar.All(0));
        foreach (var (area, value) in blobs) Cv2.Rectangle(prob, area, Scalar.All(value), -1);
        return prob;
    }

    [Fact]
    public void Boxes_GrowsTheBlobByItsAreaOverPerimeter_AndMapsItBackToTheCrop()
    {
        // 덩어리 x 30~39, y 30~89 (모서리 넷의 다각형 넓이 9×59 = 531, 둘레 136) → 넓히기 d = 531 × 1.4 ÷ 136 = 5.466
        // 캔버스 상자 (24.53, 24.53)~(44.47, 94.47) → 조각 좌표: (x − 23) ÷ 50 × 149, (y − 20) ÷ 87 × 260
        using var prob = Prob((new Rect(30, 30, 10, 60), 0.9));

        var boxes = PpOcrLines.Boxes(prob, BlockCanvas, 149, 260, 1.0 / 3);

        Assert.Equal([Rect.FromLTRB(5, 14, 64, 223)], boxes);
    }

    [Fact]
    public void Boxes_DropsFaintBlobs_TinyBlobs_AndSinglePixels()
    {
        using var prob = Prob(
            (new Rect(30, 30, 10, 60), 0.9),     // 남는 줄
            (new Rect(60, 30, 10, 60), 0.2),     // 문턱(0.15)은 넘지만 평균이 0.25에 못 미침
            (new Rect(10, 100, 2, 2), 0.9),      // 넓혀도 3px이 안 됨
            (new Rect(80, 110, 1, 1), 0.9));     // 점 하나

        var boxes = PpOcrLines.Boxes(prob, BlockCanvas, 149, 260, 1.0 / 3);

        Assert.Equal([Rect.FromLTRB(5, 14, 64, 223)], boxes);
    }

    [Fact]
    public void Boxes_MayReachIntoTheWhiteBorder_ButNoFurtherThanIt()
    {
        // 캔버스의 왼쪽 끝부터 조각 안까지 걸친 덩어리: 조각 좌표로는 흰 테 쪽(음수)까지 나감 — 테(16 ÷ 배율 = 48px)까지만
        using var prob = Prob((new Rect(0, 30, 40, 60), 0.9));

        var box = Assert.Single(PpOcrLines.Boxes(prob, BlockCanvas, 149, 260, 1.0 / 3));

        Assert.Equal(-48, box.Left);
        Assert.True(box.Right > 0 && box.Right < 149);
    }

    [Fact]
    public void Boxes_KeepsSeparateBlobsApart()
    {
        using var prob = Prob((new Rect(30, 30, 8, 60), 0.9), (new Rect(55, 30, 8, 40), 0.8));

        var boxes = PpOcrLines.Boxes(prob, BlockCanvas, 149, 260, 1.0 / 3);

        Assert.Equal(2, boxes.Count);
        Assert.Contains(boxes, b => b.Left < 60 && b.Height > 180);
        Assert.Contains(boxes, b => b.Left > 60 && b.Height < 180);
    }

    [Fact]
    public void Boxes_KeepsAFaintButSteadyBlob()
    {
        // 확률 0.3: 지도 문턱(0.15)과 평균 하한(0.25)을 다 넘음 — 옅게 잡힌 줄(손글씨·작은 글)도 줄
        using var prob = Prob((new Rect(30, 30, 10, 60), 0.3));

        Assert.Equal([Rect.FromLTRB(5, 14, 64, 223)], PpOcrLines.Boxes(prob, BlockCanvas, 149, 260, 1.0 / 3));
    }

    // ── 읽는 차례: 세로 줄은 오른쪽 → 왼쪽, 위아래로 갈린 묶음은 위 묶음부터. 가로 줄은 위 → 아래 ──

    [Fact]
    public void Order_VerticalColumns_ReadRightToLeft()
    {
        Rect right = Rect.FromLTRB(200, 10, 260, 300), mid = Rect.FromLTRB(120, 10, 180, 250), left = Rect.FromLTRB(40, 10, 100, 200);

        Assert.Equal([right, mid, left], PpOcrLines.Order([left, right, mid]));
    }

    [Fact]
    public void Order_TwoStackedGroups_ReadTheUpperGroupFirst_EvenIfTheLowerOneReachesFurtherRight()
    {
        Rect t1 = Rect.FromLTRB(150, 10, 200, 120), t2 = Rect.FromLTRB(90, 10, 140, 110);
        Rect b1 = Rect.FromLTRB(160, 200, 210, 330), b2 = Rect.FromLTRB(100, 200, 150, 320), b3 = Rect.FromLTRB(40, 200, 90, 300);

        Assert.Equal([t1, t2, b1, b2, b3], PpOcrLines.Order([b3, t2, b1, t1, b2]));
    }

    [Fact]
    public void Order_AShortColumnBesideALongOne_StaysInItsGroup()
    {
        Rect longCol = Rect.FromLTRB(100, 10, 150, 300), shortCol = Rect.FromLTRB(160, 120, 210, 170);

        Assert.Equal([shortCol, longCol], PpOcrLines.Order([longCol, shortCol]));
    }

    [Theory]
    [InlineData(25, true)]     // 겹침이 짧은 쪽 높이(100)의 3할 미만: 다른 띠 — 위 묶음 먼저
    [InlineData(35, false)]    // 3할 이상: 같은 띠 — 오른쪽 먼저
    public void Order_ColumnsThatOverlapOnlyALittle_AreSeparateGroups(int overlap, bool upperFirst)
    {
        // 위 묶음은 왼쪽, 아래 묶음은 오른쪽: 같은 띠로 묶이면 오른쪽(아래 묶음)이 먼저 읽힘
        Rect upper = Rect.FromLTRB(40, 10, 90, 110), lower = Rect.FromLTRB(120, 110 - overlap, 170, 260);

        Assert.Equal(upperFirst ? [upper, lower] : [lower, upper], PpOcrLines.Order([lower, upper]));
    }

    [Fact]
    public void Order_DoesNotDependOnTheOrderTheLinesCameIn()
    {
        // 겹침이 사슬처럼 이어진 세 줄: 받은 차례(윤곽이 나온 차례)에 따라 띠가 달리 묶이면 안 됨
        Rect a = Rect.FromLTRB(40, 0, 90, 100), b = Rect.FromLTRB(120, 60, 170, 160), c = Rect.FromLTRB(200, 130, 250, 230);

        Assert.Equal([c, b, a], PpOcrLines.Order([a, b, c]));
        Assert.Equal([c, b, a], PpOcrLines.Order([c, a, b]));
        Assert.Equal([c, b, a], PpOcrLines.Order([b, c, a]));
    }

    [Fact]
    public void Order_HorizontalLines_ReadTopToBottom()
    {
        Rect first = Rect.FromLTRB(10, 10, 200, 40), second = Rect.FromLTRB(10, 50, 180, 80), third = Rect.FromLTRB(10, 90, 120, 120);

        Assert.Equal([first, second, third], PpOcrLines.Order([third, first, second]));
    }

    [Fact]
    public void Order_HorizontalPiecesOnOneRow_ReadLeftToRight_EvenIfTheRightOneSitsALittleHigher()
    {
        // 한 줄이 둘로 잡힌 가로 글: 오른쪽 조각이 2px 위에 있어도 왼쪽부터
        Rect left = Rect.FromLTRB(10, 12, 150, 42), right = Rect.FromLTRB(170, 10, 300, 40), below = Rect.FromLTRB(10, 60, 200, 90);

        Assert.Equal([left, right, below], PpOcrLines.Order([below, right, left]));
    }

    [Fact]
    public void Order_HalfOrMoreTallLines_CountsAsVertical()
    {
        // 세로 줄 하나 + 정사각 줄 하나(글자 하나): 세로쓰기로 봄 — 오른쪽 것부터
        Rect tall = Rect.FromLTRB(40, 10, 90, 200), square = Rect.FromLTRB(100, 10, 150, 60);

        Assert.Equal([square, tall], PpOcrLines.Order([tall, square]));
        Assert.Empty(PpOcrLines.Order([]));
    }

    // ── 줄 인식 입력: 세로 줄은 왼쪽으로 눕히고, 높이 48에 맞춤 ──

    [Fact]
    public void RecInput_TallLine_IsTurnedCounterClockwise_SoItsTopBecomesTheLeftEnd()
    {
        // 세로 줄 48×96(너비×높이): 눕히면 96×48이라 크기는 그대로 — 원본의 오른쪽 위 모서리가 왼쪽 위로 옴
        using var line = new Mat(96, 48, MatType.CV_8UC3, Scalar.All(255));
        line.Set(0, 47, new Vec3b(0, 51, 102));     // 오른쪽 위
        line.Set(95, 0, new Vec3b(255, 0, 0));      // 왼쪽 아래

        var (x, width) = PpOcrLines.RecInput(line);

        Assert.Equal(96, width);
        Assert.Equal(3 * 48 * 96, x.Length);
        float At(int ch, int px, int py) => x[ch * 48 * 96 + py * 96 + px];
        Assert.Equal((0f / 255f - 0.5f) / 0.5f, At(0, 0, 0), 5);
        Assert.Equal((51f / 255f - 0.5f) / 0.5f, At(1, 0, 0), 5);
        Assert.Equal((102f / 255f - 0.5f) / 0.5f, At(2, 0, 0), 5);
        Assert.Equal(1f, At(0, 95, 47), 5);          // 왼쪽 아래 → 오른쪽 아래: B = 255
        Assert.Equal(-1f, At(1, 95, 47), 5);
        Assert.Equal(1f, At(1, 50, 20), 5);          // 나머지는 흰 바탕
    }

    [Theory]
    [InlineData(200, 50, 192)]     // 가로 줄: 48 × 200 ÷ 50
    [InlineData(48, 48, 48)]       // 정사각(글자 하나)은 안 눕힘
    [InlineData(50, 200, 192)]     // 세로 줄: 눕힌 뒤 같은 식
    [InlineData(31, 30, 50)]       // round(48 × 31 ÷ 30 = 49.6)
    [InlineData(1000, 20, 2400)]
    public void RecInput_Width_KeepsTheAspectAtHeight48(int w, int h, int expected)
    {
        using var line = new Mat(h, w, MatType.CV_8UC3, Scalar.All(255));

        var (x, width) = PpOcrLines.RecInput(line);

        Assert.Equal(expected, width);
        Assert.Equal(3 * 48 * expected, x.Length);
    }

    // ── CTC 풀기 ──

    private static readonly string[] Vocab = ["blank", "가", "나", "다", "라", " "];

    private static float[] Scores(params int[] best)
    {
        var s = new float[best.Length * Vocab.Length];
        for (int t = 0; t < best.Length; t++) s[t * Vocab.Length + best[t]] = 1f;
        return s;
    }

    [Fact]
    public void Decode_DropsBlanks_AndMergesRepeats_ButKeepsALetterRepeatedAcrossABlank()
    {
        Assert.Equal("가가나다 ", PpOcrLines.Decode(Scores(1, 1, 0, 1, 2, 2, 0, 0, 3, 5), 10, Vocab.Length, Vocab));
        Assert.Equal("", PpOcrLines.Decode(Scores(0, 0, 0), 3, Vocab.Length, Vocab));
        Assert.Equal("라", PpOcrLines.Decode(Scores(4), 1, Vocab.Length, Vocab));
    }

    [Fact]
    public void Decode_SkipsAnIndexOutsideTheVocabulary()
    {
        // 사전과 모델의 글자 수가 어긋난 파일(잘못 받은 사전)에서도 죽지 않음
        var s = new float[2 * 8];
        s[0 * 8 + 7] = 1f; s[1 * 8 + 2] = 1f;

        Assert.Equal("나", PpOcrLines.Decode(s, 2, 8, Vocab));
    }

    [Fact]
    public void LoadVocab_AddsTheBlankInFrontAndTheSpaceAtTheEnd()
    {
        using var t = new TempDir();
        File.WriteAllText(t.At("dict.txt"), "가\r\n나\n 다\n");   // 줄 끝만 떼고 글자 앞의 빈칸은 그대로

        Assert.Equal(["blank", "가", "나", " 다", " "], PpOcrLines.LoadVocab(t.At("dict.txt")));
    }

    [Fact]
    public void Join_SkipsEmptyLines_AndPutsASpaceOnlyBetweenLatinWords()
    {
        Assert.Equal("不过这话就该从情感角度", PpOcrLines.Join(["不过这话", " ", "就该从情感角度", ""]));
        Assert.Equal("OK了", PpOcrLines.Join(["OK", "了"]));
        Assert.Equal("LOVE YOU", PpOcrLines.Join(["LOVE", "YOU"]));
    }
}
