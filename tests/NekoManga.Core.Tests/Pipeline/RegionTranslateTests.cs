using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>영역 다시 번역 — 상자 자르기·지울 획 고르기·바뀐 조각, 러너의 읽기 → 번역 → 지우기 (대역 셋으로 모델 없이)</summary>
public class RegionTranslateTests
{
    /// <summary>받은 옵션을 적고 정한 답을 주는 번역기</summary>
    private sealed class Answering(string answer) : ITranslator
    {
        public readonly List<TranslateOptions> Options = [];
        public int Calls;

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct) =>
            TranslateAsync(texts, sourceLang, targetLang, TranslateOptions.None, ct);

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
        {
            Calls++;
            Options.Add(options);
            return Task.FromResult<IReadOnlyList<string>>([.. texts.Select(_ => answer)]);
        }
    }

    private static Mat White(int w, int h) => new(h, w, MatType.CV_8UC3, Scalar.All(255));

    private static Mat MaskWith(int w, int h, Rect fill)
    {
        var m = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        m.Rectangle(fill, Scalar.White, -1);
        return m;
    }

    private static int Count(Mat m) => Cv2.CountNonZero(m);

    // ── 순수 부품 ─────────────────────────────────────────────

    [Fact]
    public void Clamp_KeepsThePartInsideThePage()
    {
        var page = new Size(200, 300);
        Assert.Equal(new Rect(0, 0, 80, 70), RegionTranslate.Clamp(new Rect(-20, -10, 100, 80), page));
        Assert.Null(RegionTranslate.Clamp(new Rect(190, 0, 40, 40), page));   // 폭 10
        Assert.Null(RegionTranslate.Clamp(new Rect(500, 500, 40, 40), page));
    }

    [Fact]
    public void StrokesOrBox_EnoughInk_UsesTheMaskAndItsBounds()
    {
        var box = new Rect(50, 50, 100, 100);
        using var det = MaskWith(200, 200, new Rect(60, 70, 30, 50));
        det.Rectangle(new Rect(10, 10, 20, 20), Scalar.White, -1);   // 상자 밖
        var (mask, textBox, whole) = RegionTranslate.StrokesOrBox(det, null, box, new Size(200, 200));
        using (mask)
        {
            Assert.False(whole);
            Assert.Equal(new Rect(60, 70, 30, 50), textBox);
            Assert.Equal(30 * 50, Count(mask));
            Assert.Equal(0, mask.At<byte>(15, 15));
        }
    }

    [Fact]
    public void StrokesOrBox_TooLittleInk_FillsTheWholeBox()
    {
        var box = new Rect(50, 50, 100, 100);
        using var det = MaskWith(200, 200, new Rect(60, 60, 5, 3));   // 15px
        foreach (var given in new[] { det, null })
        {
            var (mask, textBox, whole) = RegionTranslate.StrokesOrBox(given, null, box, new Size(200, 200));
            using (mask)
            {
                Assert.True(whole);
                Assert.Equal(box, textBox);
                Assert.Equal(100 * 100, Count(mask));
            }
        }
    }

    [Fact]
    public void StrokesOrBox_NoDetection_UsesTheInk()
    {
        var box = new Rect(50, 50, 100, 100);
        using var ink = MaskWith(200, 200, new Rect(80, 90, 20, 10));
        var (mask, textBox, whole) = RegionTranslate.StrokesOrBox(null, ink, box, new Size(200, 200));
        using (mask)
        {
            Assert.False(whole);
            Assert.Equal(new Rect(80, 90, 20, 10), textBox);
            Assert.Equal(200, Count(mask));
        }
    }

    [Fact]
    public void Changed_OnlyDifferingPixelsInsideReach_AndNotUnderKeptBoxes()
    {
        using var before = White(200, 200);
        using var after = before.Clone();
        after.Rectangle(new Rect(40, 40, 40, 40), Scalar.All(0), -1);
        after.Rectangle(new Rect(150, 150, 10, 10), Scalar.All(0), -1);   // reach 밖
        var reach = new Rect(20, 20, 100, 100);
        var got = RegionTranslate.Changed(before, after, reach, [new Rect(60, 60, 20, 20)]);
        Assert.NotNull(got);
        var (patch, alpha, area) = got.Value;
        using (patch)
        using (alpha)
        {
            Assert.Equal(area, area & reach);
            Assert.Equal(40 * 40 - 20 * 20, Count(alpha));
            Assert.Equal(area.Size, patch.Size());
            Assert.Equal(area.Size, alpha.Size());
        }
        Assert.Null(RegionTranslate.Changed(before, before.Clone(), reach, []));
    }

    [Fact]
    public void InkStrokes_DarkGlyphsOnFlatPaper_AreFound()
    {
        using var view = White(200, 200);
        var box = new Rect(40, 40, 120, 120);
        view.Circle(new Point(70, 100), 6, Scalar.All(20), -1);
        view.Circle(new Point(100, 100), 6, Scalar.All(20), -1);
        view.Circle(new Point(130, 100), 6, Scalar.All(20), -1);
        using var ink = RegionTranslate.InkStrokes(view, box);
        Assert.NotNull(ink);
        Assert.Equal(255, ink!.At<byte>(100, 70));
        Assert.Equal(255, ink.At<byte>(100, 100));
        Assert.Equal(255, ink.At<byte>(100, 130));
        Assert.Equal(0, ink.At<byte>(60, 60));
        Assert.Equal(0, ink.At<byte>(10, 10));
    }

    [Fact]
    public void InkStrokes_OutlineInsideTheBox_IsNotInk()
    {
        using var view = White(200, 200);
        var box = new Rect(20, 20, 160, 160);
        view.Ellipse(new Point(100, 100), new Size(70, 70), 0, 0, 360, Scalar.All(0), 2);   // 지름 140 = 상자의 87%
        view.Circle(new Point(90, 100), 6, Scalar.All(0), -1);
        view.Circle(new Point(115, 100), 6, Scalar.All(0), -1);
        using var ink = RegionTranslate.InkStrokes(view, box);
        Assert.NotNull(ink);
        Assert.Equal(255, ink!.At<byte>(100, 90));
        Assert.Equal(255, ink.At<byte>(100, 115));
        Assert.Equal(0, ink.At<byte>(100, 30));   // 테두리 왼쪽 끝
        Assert.Equal(0, ink.At<byte>(30, 100));
    }

    [Fact]
    public void InkStrokes_InkTouchingTheBoxEdge_IsDropped()
    {
        using var view = White(200, 200);
        var box = new Rect(40, 40, 120, 120);
        view.Rectangle(new Rect(30, 90, 30, 8), Scalar.All(0), -1);   // 상자 왼쪽 변에 걸침
        view.Circle(new Point(110, 100), 6, Scalar.All(0), -1);
        using var ink = RegionTranslate.InkStrokes(view, box);
        Assert.NotNull(ink);
        Assert.Equal(0, ink!.At<byte>(94, 50));
        Assert.Equal(255, ink.At<byte>(100, 110));
    }

    [Fact]
    public void InkStrokes_BoxEdgeOnTone_IsNull()
    {
        using var view = White(200, 200);
        var box = new Rect(40, 40, 120, 120);
        // 상자 변 안쪽 6px 띠만 톤 (검은 점 40%), 가운데는 흰 종이 위 글
        for (int y = box.Y; y < box.Bottom; y++)
            for (int x = box.X; x < box.Right; x++)
            {
                bool band = x < box.X + 6 || x >= box.Right - 6 || y < box.Y + 6 || y >= box.Bottom - 6;
                if (band && (x * 7 + y * 3) % 5 < 2) view.Set(y, x, new Vec3b(0, 0, 0));
            }
        view.Circle(new Point(100, 100), 6, Scalar.All(0), -1);
        Assert.Null(RegionTranslate.InkStrokes(view, box));
    }

    [Fact]
    public void InkStrokes_TooMuchInk_IsNull()
    {
        using var view = White(200, 200);
        var box = new Rect(40, 40, 120, 120);
        view.Rectangle(new Rect(45, 70, 110, 70), Scalar.All(0), -1);   // 상자 넓이의 53%, 높이는 70% 못 됨
        Assert.Null(RegionTranslate.InkStrokes(view, box));
    }

    [Fact]
    public void Qualifying_OnlyBlocksMostlyInsideTheBox()
    {
        var box = new Rect(100, 100, 100, 100);
        Assert.Equal([0], RegionTranslate.Qualifying([new Rect(120, 120, 30, 40)], box));
        Assert.Empty(RegionTranslate.Qualifying([new Rect(40, 120, 100, 20)], box));   // 40%만 안
        Assert.Empty(RegionTranslate.Qualifying([], box));
        Assert.Equal([0, 2], RegionTranslate.Qualifying([new Rect(110, 110, 20, 20), new Rect(0, 0, 50, 50), new Rect(170, 130, 40, 20)], box));   // 셋째는 75% 안
    }

    [Fact]
    public void BlockStrokes_OnlyMaskInsideQualifyingBlocks_ClippedToTheBox()
    {
        var box = new Rect(100, 100, 100, 100);
        using var mask = new Mat(300, 300, MatType.CV_8UC1, Scalar.Black);
        mask.Rectangle(new Rect(120, 120, 20, 30), Scalar.White, -1);   // 블록 안 글
        mask.Rectangle(new Rect(170, 170, 15, 15), Scalar.White, -1);   // 상자 안이지만 어느 블록 밖 (풍선 테두리 따위)
        mask.Rectangle(new Rect(190, 120, 30, 10), Scalar.White, -1);   // 블록은 상자 밖으로 나가지만 상자 밖은 안 듦
        // 첫 블록은 획보다 2px 좁음 (감지 마스크는 블록 상자 밖으로 조금 번짐 — 넓혀 받음)
        using var got = RegionTranslate.BlockStrokes(mask, box, [new Rect(122, 122, 16, 26), new Rect(188, 118, 34, 14)]);
        Assert.NotNull(got);
        Assert.Equal(20 * 30 + 10 * 10, Count(got!));
        Assert.Equal(0, got!.At<byte>(175, 175));
        Assert.Equal(0, got.At<byte>(125, 205));
        Assert.Null(RegionTranslate.BlockStrokes(mask, box, []));
    }

    [Fact]
    public void JoinInOrder_VerticalColumns_RightColumnFirst()
    {
        var right = new Rect(200, 100, 40, 200);
        var left = new Rect(140, 100, 40, 120);
        Assert.Equal("右の列左の列", RegionTranslate.JoinInOrder(["左の列", "右の列"], [left, right], rightToLeft: true));
        Assert.Equal("左の列右の列", RegionTranslate.JoinInOrder(["左の列", "右の列"], [left, right], rightToLeft: false));
        Assert.Equal("ひとつ", RegionTranslate.JoinInOrder(["ひとつ"], [left], rightToLeft: true));
    }

    [Fact]
    public void ContextWindow_GivesTheDetectorAtLeastItsInputSize()
    {
        var page = new Size(1400, 2000);
        var w = RegionTranslate.ContextWindow(new Rect(1300, 100, 80, 60), page, 1024);
        Assert.Equal(new Rect(376, 0, 1024, 1024), w);   // 쪽 안으로 밀림
        Assert.Equal(new Rect(0, 0, 600, 500), RegionTranslate.ContextWindow(new Rect(100, 100, 50, 50), new Size(600, 500), 1024));   // 쪽이 작으면 쪽 전체
        var big = RegionTranslate.ContextWindow(new Rect(100, 100, 1200, 1500), page, 1024);
        Assert.True(big.Contains(new Rect(100, 100, 1200, 1500)));
        Assert.Equal(big, big & new Rect(0, 0, 1400, 2000));   // 쪽 안
    }

    [Fact]
    public void Takes_EmptyEchoedOrRefused_IsRejected()
    {
        Assert.True(RegionTranslate.Takes("こんにちは", "안녕"));
        Assert.False(RegionTranslate.Takes("OK", "OK"));   // 가나·한자 없는 원문 그대로
        Assert.False(RegionTranslate.Takes("こんにちは", " "));
    }

    [Fact]
    public void InkStrokes_WhiteTextOnBlack_IsFound()
    {
        using var view = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
        view.Circle(new Point(80, 100), 6, Scalar.All(250), -1);
        view.Circle(new Point(120, 100), 6, Scalar.All(250), -1);
        using var ink = RegionTranslate.InkStrokes(view, new Rect(40, 40, 120, 120));
        Assert.NotNull(ink);
        Assert.Equal(255, ink!.At<byte>(100, 80));
        Assert.Equal(255, ink.At<byte>(100, 120));
        Assert.Equal(0, ink.At<byte>(60, 60));
    }

    [Fact]
    public void Blank_FlatPaperOrFlatToneWithNoise_IsBlank_AFewGlyphsAreNot()
    {
        var box = new Rect(40, 40, 120, 120);
        using var paper = White(200, 200);
        paper.Rectangle(new Rect(60, 60, 3, 3), Scalar.All(0), -1);   // 먼지 한 점 (획 하나에 못 미침)
        Assert.True(RegionTranslate.Blank(paper, box));
        using var tone = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(165));
        using var noise = new Mat(200, 200, MatType.CV_8UC3);
        Cv2.Randu(noise, Scalar.All(0), Scalar.All(20));
        Cv2.Add(tone, noise, tone);
        Assert.True(RegionTranslate.Blank(tone, box));
        using var glyphs = White(200, 200);
        glyphs.Line(new Point(80, 70), new Point(80, 130), Scalar.All(0), 4);
        glyphs.Line(new Point(70, 100), new Point(120, 100), Scalar.All(0), 4);
        Assert.False(RegionTranslate.Blank(glyphs, box));
        using var white = new Mat(200, 200, MatType.CV_8UC3, Scalar.All(0));
        white.Circle(new Point(100, 100), 6, Scalar.All(250), -1);
        Assert.False(RegionTranslate.Blank(white, box));   // 검은 바탕의 흰 글
    }

    // ── 러너 ─────────────────────────────────────────────────

    private static readonly Rect Box = new(100, 100, 120, 160);
    private static readonly Rect Ink = new(110, 110, 40, 100);

    /// <summary>대역 셋을 건 러너. 지우기 대역은 받은 마스크 자리를 회색으로 칠한 사본을 돌려주고 받은 마스크를 적어 둠</summary>
    private static PipelineRunner Runner(AppSettings s, (string, Mat?) read, ITranslator translator, List<Mat>? erasedMasks = null, Action? onErase = null) => new(s)
    {
        RegionReadOverride = (_, _) => (read.Item1, read.Item2?.Clone()),
        RegionTranslatorOverride = translator,
        RegionEraseOverride = (view, mask, _) =>
        {
            onErase?.Invoke();
            erasedMasks?.Add(mask.Clone());
            var copy = view.Clone();
            copy.SetTo(Scalar.All(128), mask);
            return copy;
        },
    };

    [Fact]
    public async Task TranslateRegion_ReadsTranslatesErases_ReturnsThePatchAndAnAddedBlock()
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        var bytes = view.ToBytes(".png");
        using var runner = Runner(new AppSettings(), ("こんにちは", strokes), new Answering("안녕"));
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        Assert.Equal("こんにちは", r.Read);
        var b = r.Block!;
        Assert.True(b.Added);
        Assert.False(b.ManualRect);   // 획을 찾았으면 작업의 블록처럼 (식자가 풍선을 잼)
        Assert.Equal("こんにちは", b.SourceText);
        Assert.Equal("안녕", b.Translation);
        Assert.Equal("안녕", b.Machine);
        Assert.Equal((Ink.X, Ink.Y, Ink.Right, Ink.Bottom), (b.X1, b.Y1, b.X2, b.Y2));
        Assert.Equal(40 * 100, Count(r.Alpha!));
        Assert.Equal(bytes, view.ToBytes(".png"));
    }

    [Fact]
    public async Task TranslateRegion_NothingRead_IsNoText_AndAsksNoTranslator()
    {
        using var view = White(400, 600);
        var tr = new Answering("안녕");
        bool erased = false;
        using var runner = Runner(new AppSettings(), ("  ", null), tr, onErase: () => erased = true);
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.NoText, r.Outcome);
        Assert.Equal(0, tr.Calls);
        Assert.False(erased);
        Assert.Null(r.Block);
        Assert.Null(r.Patch);
    }

    [Theory]
    [InlineData("")]
    [InlineData("こんにちは")]
    [InlineData("As an AI language model, I cannot produce this translation because it violates the content policy of the service.")]
    public async Task TranslateRegion_EmptyOrRefusedOrEchoedAnswer_IsNoTranslation(string answer)
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        bool erased = false;
        using var runner = Runner(new AppSettings(), ("こんにちは", strokes), new Answering(answer), onErase: () => erased = true);
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.NoTranslation, r.Outcome);
        Assert.Equal("こんにちは", r.Read);
        Assert.False(erased);
        Assert.Null(r.Block);
    }

    [Fact]
    public async Task TranslateRegion_OtherBlocksStayUntouched()
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        var shown = new TextBlockInfo(100, 100, 130, 140, "あ", "아", 20, false, "#000000");   // 마스크와 (110,110)~(130,140)에서 겹침
        var hidden = new TextBlockInfo(130, 180, 160, 220, "い", "이", 20, false, "#000000", Hidden: true);
        using var runner = Runner(new AppSettings(), ("こんにちは", strokes), new Answering("안녕"));
        using var r = await runner.TranslateRegionAsync(view, Box, [shown, hidden], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        int AlphaAt(int x, int y) => r.Alpha!.At<byte>(y - r.Area.Y, x - r.Area.X);
        Assert.Equal(0, AlphaAt(120, 120));       // 보이는 블록 자리
        Assert.Equal(255, AlphaAt(140, 200));     // 숨긴 블록 자리는 안 지킴
        Assert.Equal(40 * 100 - 20 * 30, Count(r.Alpha!));
    }

    [Fact]
    public async Task TranslateRegion_StrokesUnderAVisibleBlock_IsCovered_WithNoBlockOrPatch()
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        var over = new TextBlockInfo(105, 105, 160, 220, "あ", "아", 20, false, "#000000");   // 획을 거의 다 덮는 보이는 블록
        using var runner = Runner(new AppSettings(), ("こんにちは", strokes), new Answering("안녕"));
        using var r = await runner.TranslateRegionAsync(view, Box, [over], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Covered, r.Outcome);
        Assert.Null(r.Block);
        Assert.Null(r.Patch);
        Assert.Null(r.Alpha);
    }

    [Fact]
    public async Task TranslateRegion_AHiddenBlockOverTheStrokes_DoesNotCount()
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        var hidden = new TextBlockInfo(105, 105, 160, 220, "あ", "아", 20, false, "#000000", Hidden: true);
        using var runner = Runner(new AppSettings(), ("こんにちは", strokes), new Answering("안녕"));
        using var r = await runner.TranslateRegionAsync(view, Box, [hidden], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        Assert.NotNull(r.Block);
        Assert.NotNull(r.Patch);
        // 숨긴 블록의 상자도 식자의 벽이라 사용자 상자의 손 블록으로 넣음
        Assert.True(r.Block!.ManualRect);
        var want = LetterScale.One.CommitBox(default, new LetterBox(Box.X, Box.Y, Box.Width, Box.Height))!.Value;
        Assert.Equal(want, (r.Block.X1, r.Block.Y1, r.Block.X2, r.Block.Y2));
    }

    [Fact]
    public async Task TranslateRegion_EraseChangesNothing_IsCovered()
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        using var runner = Runner(new AppSettings(), ("こんにちは", strokes), new Answering("안녕"));
        runner.RegionEraseOverride = (v, _, _) => v.Clone();
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Covered, r.Outcome);
        Assert.Null(r.Block);
        Assert.Null(r.Patch);
    }

    [Fact]
    public async Task TranslateRegion_WholeBoxErased_KeepsTheUsersBoxAsAHandPlacedBlock()
    {
        using var view = White(400, 600);   // 획도 먹도 없음 → 상자 전체
        using var runner = Runner(new AppSettings(), ("こんにちは", null), new Answering("안녕"));
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        var b = r.Block!;
        Assert.True(b.ManualRect);
        var want = LetterScale.One.CommitBox(default, new LetterBox(Box.X, Box.Y, Box.Width, Box.Height))!.Value;
        Assert.Equal(want, (b.X1, b.Y1, b.X2, b.Y2));
    }

    [Fact]
    public async Task TranslateRegion_ModelsMissing_ThrowsAReadableError()
    {
        using var t = new TempDir();
        using var view = White(400, 600);
        using var runner = new PipelineRunner(new AppSettings { RuntimeRoot = t.Root }) { RegionTranslatorOverride = new Answering("안녕") };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None));
        Assert.Equal(Loc.T("내장 엔진 모델이 없다냥. 설정 → 구성요소에서 설치해 줘냥."), ex.Message);
    }

    /// <summary>기존 블록 셋(재어 둔 굵은 글 · 잰 값 없는 글 · 재어 둔 보통 글)이 있는 쪽, A 바로 옆 빈 풍선에 놓친 글</summary>
    private static (Mat View, Mat Ink, TextBlockInfo[] Existing, Rect Box) PageWithAMissedBubble()
    {
        var view = TextTestHelpers.SolidPage(1000, 1400, 255);
        TextTestHelpers.DrawBubble(view, 300, 300, 160, 110);    // A
        TextTestHelpers.DrawBubble(view, 700, 300, 160, 110);    // 놓친 글이 든 풍선 (A 바로 옆)
        TextTestHelpers.DrawBubble(view, 300, 800, 160, 110);    // B
        TextTestHelpers.DrawBubble(view, 700, 1100, 160, 110);   // C
        var ink = TextTestHelpers.EmptyMask(view);
        TextTestHelpers.DrawGlyphs(view, ink, 650, 240, 4, 3, glyph: 20, gap: 6);
        TextTestHelpers.DilateLikeDetector(ink);
        var a = new TextBlockInfo(230, 250, 370, 350, "あいう", "가나다라 마바사아 자차카타 파하", 20, false, "#000000") with { SrcEm = 40, SrcThick = 0.13, SrcStroke = 0.12, SrcContrast = 1.2 };
        var b = new TextBlockInfo(230, 750, 370, 850, "えお", "가나다라 마바사", 20, false, "#000000");
        var c = new TextBlockInfo(630, 1050, 770, 1150, "かき", "가나다라 마바사아 자차", 20, false, "#000000") with { SrcEm = 40, SrcThick = 0.09, SrcStroke = 0.08, SrcContrast = 1.2 };
        return (view, ink, [a, b, c], new Rect(560, 210, 280, 180));
    }

    /// <summary>두 그림이 그 자리(넓혀 쪽 안으로)에서 다른 픽셀 수</summary>
    private static int PixelsDiffer(Mat a, Mat b, System.Drawing.RectangleF at)
    {
        var r = new Rect((int)at.X - 4, (int)at.Y - 4, (int)at.Width + 8, (int)at.Height + 8) & new Rect(0, 0, a.Width, a.Height);
        using var ra = new Mat(a, r);
        using var rb = new Mat(b, r);
        using var d = new Mat();
        Cv2.Absdiff(ra, rb, d);
        using var gray = new Mat();
        Cv2.CvtColor(d, gray, ColorConversionCodes.BGR2GRAY);
        return Cv2.CountNonZero(gray);
    }

    /// <summary>러너로 영역 블록을 지어 조각을 얹은 쪽과 함께 돌려줌</summary>
    private static async Task<(TextBlockInfo Block, Mat Patched)> RegionBlockOn(Mat view, Mat ink, TextBlockInfo[] existing, Rect box, AppSettings s)
    {
        using var runner = Runner(s, ("こんにちは", ink), new Answering("새로 넣은 글이다"));
        runner.RegionEraseOverride = (v, m, _) => { var o = v.Clone(); o.SetTo(Scalar.All(255), m); return o; };
        using var r = await runner.TranslateRegionAsync(view, box, existing, LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        var patched = view.Clone();
        using (var slot = new Mat(patched, r.Area)) r.Patch!.CopyTo(slot, r.Alpha!);
        return (r.Block!, patched);
    }

    [Fact]
    public async Task RegionBlock_AddedToAPage_LeavesEveryExistingBlocksSizePlaceAndLinesAlone()
    {
        var s = new AppSettings { LetterFontFamily = "Arial" };
        var (view, ink, existing, box) = PageWithAMissedBubble();
        using (view) using (ink)
        {
            var (block, patched) = await RegionBlockOn(view, ink, existing, box, s);
            using (patched)
            {
                Assert.Equal(LateBlocks.Found, block.Late);
                using var before = TextRenderer.Render(view, existing, 1, 1, s, out var sizes0, out var lay0, out _, out var lines0);
                using var after = TextRenderer.Render(patched, [.. existing, block], 1, 1, s, out var sizes1, out var lay1, out _, out var lines1);
                for (int i = 0; i < existing.Length; i++)
                {
                    Assert.Equal(lay0[i], lay1[i]);
                    Assert.Equal(sizes0[i], sizes1[i]);
                    Assert.Equal(lines0[i], lines1[i]);
                    Assert.Equal(0, PixelsDiffer(before, after, lay0[i].Rect));   // 그려진 글도 한 픽셀 안 다름 (새 글은 다른 풍선)
                }
                Assert.True(sizes1[existing.Length] > 0, "the region block is lettered too");
            }
        }
    }

    [Fact]
    public async Task RegionBlock_InsideANeighboursBubble_LeavesThatNeighbourAlone_WhichItWouldNotWithoutTheLateMark()
    {
        // 벽: 영역 블록 상자가 이웃 A의 풍선 안 (A 글 바로 옆) — 보통 블록이면 A가 벽에 막혀 줄·크기가 바뀜
        var s = new AppSettings { LetterFontFamily = "Arial" };
        var (view, ink, existing, box) = PageWithAMissedBubble();
        using (view) using (ink)
        {
            var (block, patched) = await RegionBlockOn(view, ink, existing, box, s);
            using (patched)
            {
                var near = block with { X1 = 372, Y1 = 260, X2 = 440, Y2 = 340 };
                using var before = TextRenderer.Render(view, existing, 1, 1, s, out var sizes0, out var lay0, out _, out var lines0);
                using var late = TextRenderer.Render(patched, [.. existing, near], 1, 1, s, out var sizes1, out var lay1, out _, out var lines1);
                using var plain = TextRenderer.Render(patched, [.. existing, near with { Late = 0 }], 1, 1, s, out var sizes2, out var lay2, out _, out var lines2);
                for (int i = 0; i < existing.Length; i++)
                {
                    Assert.Equal(lay0[i], lay1[i]);
                    Assert.Equal(sizes0[i], sizes1[i]);
                    Assert.Equal(lines0[i], lines1[i]);
                }
                Assert.True(sizes0[0] != sizes2[0] || !lines0[0].SequenceEqual(lines2[0]), $"without the mark A should move: {sizes0[0]} -> {sizes2[0]}");
            }
        }
    }

    [Fact]
    public async Task RegionBlock_IsCarriedAtTheEndOfAReRun_StaysLate_AndCountsAsDialogueInTheReviewSheet()
    {
        var s = new AppSettings { LetterFontFamily = "Arial" };
        var (view, ink, existing, box) = PageWithAMissedBubble();
        using (view) using (ink)
        {
            var (block, patched) = await RegionBlockOn(view, ink, existing, box, s);
            patched.Dispose();
            var fresh = existing.Select(b => b with { Translation = b.Translation + "!" }).ToList();
            var carried = TextBlockInfo.CarryAdded(fresh, [.. existing, block], out int n);
            Assert.Equal(1, n);
            Assert.Same(block, carried[^1]);
            Assert.Equal(LateBlocks.Found, carried[^1].Late);
            Assert.False(ReviewSheet.IsOutsideSound(block));
        }
    }

    [Fact]
    public void Dominant_OneBlockHoldingMostOfTheStrokesInTheBox_IsPicked()
    {
        var box = new Rect(100, 100, 200, 200);
        using var mask = MaskWith(600, 600, new Rect(120, 120, 60, 60));   // 3600px, 블록 A 안
        mask.Rectangle(new Rect(250, 250, 20, 20), Scalar.White, -1);      // 400px, 블록 B 안
        Rect a = new(110, 110, 300, 300), b = new(240, 240, 40, 40);
        Assert.Equal(0, RegionTranslate.Dominant(mask, box, [a, b]));
        Assert.Null(RegionTranslate.Dominant(mask, box, [b]));             // 절반이 안 됨
        using var even = MaskWith(600, 600, new Rect(120, 120, 20, 20));
        even.Rectangle(new Rect(250, 250, 20, 20), Scalar.White, -1);
        Assert.Null(RegionTranslate.Dominant(even, box, [new Rect(115, 115, 30, 30), b]));   // 반반이면 없음
        using var none = new Mat(600, 600, MatType.CV_8UC1, Scalar.Black);
        Assert.Null(RegionTranslate.Dominant(none, box, [a]));
    }

    [Fact]
    public void LooseStrokes_NoBlockTouchingTheBox_KeepsTheStrokesInsideTheBox()
    {
        var box = new Rect(100, 100, 200, 200);
        using var mask = MaskWith(600, 600, new Rect(150, 150, 40, 40));   // 상자 안 1600px
        mask.Rectangle(new Rect(400, 400, 30, 30), Scalar.White, -1);      // 상자 밖
        using var loose = RegionTranslate.LooseStrokes(mask, box, [new Rect(390, 390, 60, 60)]);
        Assert.NotNull(loose);
        Assert.Equal(mask.Size(), loose!.Size());
        Assert.Equal(1600, Cv2.CountNonZero(loose));
        using var inBox = new Mat(loose, box);
        Assert.Equal(1600, Cv2.CountNonZero(inBox));
    }

    [Fact]
    public void LooseStrokes_ABlockTouchingTheBoxOrTooFewStrokes_IsNull()
    {
        var box = new Rect(100, 100, 200, 200);
        using var mask = MaskWith(600, 600, new Rect(150, 150, 40, 40));
        Assert.Null(RegionTranslate.LooseStrokes(mask, box, [new Rect(280, 280, 100, 100)]));   // 블록이 상자에 걸침
        using var few = MaskWith(600, 600, new Rect(150, 150, 3, 3));
        Assert.Null(RegionTranslate.LooseStrokes(few, box, []));                                // 획이 모자람
        using var outside = MaskWith(600, 600, new Rect(400, 400, 40, 40));
        Assert.Null(RegionTranslate.LooseStrokes(outside, box, []));                            // 획이 상자 밖
    }

    [Fact]
    public void NearArea_TheBoxTwiceItsSize_InWindowCoordinates()
    {
        var window = new Rect(100, 100, 1024, 1024);
        Assert.Equal(new Rect(350, 388, 200, 250), RegionTranslate.NearArea(new Rect(500, 550, 100, 125), window));
        Assert.Equal(new Rect(0, 0, 160, 130), RegionTranslate.NearArea(new Rect(110, 110, 100, 80), window));   // 창 밖은 자름
    }

    [Fact]
    public async Task TranslateRegion_PassesTheGlossaryAndTheOtherLinesAsContext()
    {
        using var view = White(400, 600);
        using var strokes = MaskWith(400, 600, Ink);
        var s = new AppSettings { TranslateGlossary = "猫=고양이", TranslateCarryContext = true, TranslateBubbleOnly = true, SfxMode = "Keep" };
        var other = new TextBlockInfo(300, 400, 350, 450, "ねこだ", "고양이다", 20, false, "#000000");
        var hidden = new TextBlockInfo(300, 500, 350, 550, "かくれ", "숨김", 20, false, "#000000", Hidden: true);
        var tr = new Answering("안녕");
        using var runner = Runner(s, ("こんにちは", strokes), tr);
        using var r = await runner.TranslateRegionAsync(view, Box, [other, hidden], LetterScale.One, null, CancellationToken.None);
        var opts = Assert.Single(tr.Options);
        Assert.Contains(("猫", "고양이"), opts.Glossary);
        Assert.Contains(("ねこだ", "고양이다"), opts.Context);
        Assert.DoesNotContain(("かくれ", "숨김"), opts.Context);
        Assert.False(opts.MarkSfx);
    }

    [Fact]
    public async Task TranslateRegion_NothingDetected_ErasesOnlyTheInk()
    {
        using var view = White(400, 600);
        view.Circle(new Point(160, 180), 8, Scalar.All(0), -1);
        var masks = new List<Mat>();
        using var runner = Runner(new AppSettings(), ("こんにちは", null), new Answering("안녕"), masks);
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        using var mask = Assert.Single(masks);
        Assert.Equal(255, mask.At<byte>(180, 160));
        Assert.True(Count(mask) < Box.Width * Box.Height / 4);
        Assert.Equal(0, mask.At<byte>(110, 110));
    }

    [Fact]
    public async Task TranslateRegion_InkOnly_MeasuresTheColourOnTheInkItself()
    {
        using var view = White(400, 600);
        view.Circle(new Point(160, 180), 10, new Scalar(0, 0, 128), -1);   // 진한 빨강 (BGR)
        using var runner = Runner(new AppSettings(), ("こんにちは", null), new Answering("안녕"));
        using var r = await runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, CancellationToken.None);
        Assert.Equal(RegionOutcome.Done, r.Outcome);
        Assert.Equal("#800000", r.Block!.FontColorHex);
    }

    [Fact]
    public async Task TranslateRegion_CancelledDuringTheRead_Throws()
    {
        using var view = White(400, 600);
        using var cts = new CancellationTokenSource();
        using var runner = Runner(new AppSettings(), ("  ", null), new Answering("안녕"));
        runner.RegionReadOverride = (_, _) => { cts.Cancel(); return ("  ", null); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, cts.Token));
    }

    [Fact]
    public async Task TranslateRegion_BoxOutsideThePage_Throws()
    {
        using var view = White(400, 600);
        using var runner = Runner(new AppSettings(), ("こんにちは", null), new Answering("안녕"));
        await Assert.ThrowsAsync<ArgumentException>(() => runner.TranslateRegionAsync(view, new Rect(1000, 1000, 50, 50), [], LetterScale.One, null, CancellationToken.None));
    }

    [Fact]
    public async Task TranslateRegion_Cancelled_Throws()
    {
        using var view = White(400, 600);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool read = false;
        using var runner = Runner(new AppSettings(), ("  ", null), new Answering("안녕"));
        runner.RegionReadOverride = (_, _) => { read = true; return ("  ", null); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.TranslateRegionAsync(view, Box, [], LetterScale.One, null, cts.Token));
        Assert.False(read);
    }
}
