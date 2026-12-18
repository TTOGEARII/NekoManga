using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>번역본의 말풍선 옮기기(<see cref="EditionOverlay"/>): 같은 원고의 두 판에서 주는 쪽(번역본)의 글 자리만 받는 쪽(무검열판)에 얹음.
/// 지키는 것: 풍선 안의 글은 통째로 바뀌고, 검열 자국(그림 위의 검은 막대·그림 선을 지운 흰 막대)은 따라오지 않고, 반쯤 옮긴 자리가 없음.
/// 규칙의 값은 실제 한 쌍(중국어판 68쪽 ↔ 한국어판 67쪽)으로 정함 — 작업 노트 translate-letter.md 끝.</summary>
public class EditionOverlayTests
{
    internal const int W = 1000, H = 1400;

    internal static Mat White() => new(H, W, MatType.CV_8UC1, Scalar.All(255));

    /// <summary>글자 흉내: 칸마다 짧은 선 넷 (seed가 다르면 다른 글)</summary>
    internal static void Glyphs(Mat img, Rect area, int seed, int ink = 0, int cell = 30, int thickness = 3)
    {
        var rnd = new Random(seed);
        for (int y = area.Top; y + cell <= area.Bottom; y += cell)
            for (int x = area.Left; x + cell <= area.Right; x += cell)
                for (int k = 0; k < 4; k++)
                {
                    var p = new Point(x + 4 + rnd.Next(cell - 8), y + 4 + rnd.Next(cell - 8));
                    var q = new Point(x + 4 + rnd.Next(cell - 8), y + 4 + rnd.Next(cell - 8));
                    Cv2.Line(img, p, q, Scalar.All(ink), thickness, LineTypes.AntiAlias);
                }
    }

    /// <summary>풍선: 타원을 칠하고 테두리를 두름</summary>
    internal static void Bubble(Mat img, Rect r, int fill = 255, int line = 0)
    {
        var c = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        var axes = new Size(r.Width / 2, r.Height / 2);
        Cv2.Ellipse(img, c, axes, 0, 0, 360, Scalar.All(fill), -1, LineTypes.AntiAlias);
        Cv2.Ellipse(img, c, axes, 0, 0, 360, Scalar.All(line), 5, LineTypes.AntiAlias);
    }

    /// <summary>그림 흉내: 회색 얼룩에 선이 지나가는 면 (두 판에 같은 seed로 그림)</summary>
    internal static void Art(Mat img, Rect r, int seed = 7)
    {
        var rnd = new Random(seed);
        using var roi = new Mat(img, r);
        using var noise = new Mat(r.Height / 8 + 1, r.Width / 8 + 1, MatType.CV_8UC1);
        var bytes = new byte[noise.Rows * noise.Cols];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(90 + rnd.Next(80));
        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, noise.Data, bytes.Length);
        using var big = new Mat();
        Cv2.Resize(noise, big, r.Size, 0, 0, InterpolationFlags.Cubic);
        big.CopyTo(roi);
        for (int k = 0; k < 30; k++)
            Cv2.Line(roi, new Point(rnd.Next(r.Width), rnd.Next(r.Height)), new Point(rnd.Next(r.Width), rnd.Next(r.Height)), Scalar.All(30), 2, LineTypes.AntiAlias);
    }

    /// <summary>감지기 마스크 흉내: 블록 안의 글자 색 픽셀을 3px 불린 것</summary>
    internal static Mat MaskOf(Mat page, Rect block, bool lightInk = false)
    {
        var mask = new Mat(page.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var roi = new Mat(page, block);
        using var ink = new Mat();
        Cv2.Threshold(roi, ink, 127, 255, lightInk ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
        using var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7));
        using var fat = new Mat();
        Cv2.Dilate(ink, fat, k);
        using var slot = new Mat(mask, block);
        fat.CopyTo(slot);
        return mask;
    }

    private static Mat Overlay(Mat basePage, Mat donor, Mat mask, IReadOnlyList<Rect> blocks, out IReadOnlyList<OverlaySite> sites, Mat? valid = null, Func<Mat?>? censor = null)
    {
        using var plan = EditionOverlay.PlanFor(basePage, donor, mask, blocks, valid, censor);
        sites = plan.Sites;
        var result = basePage.Clone();
        EditionOverlay.Paste(result, donor, plan.CopyMask);
        EditionOverlay.Mend(result, plan.Fill);
        return result;
    }

    /// <summary>두 그림이 크게(by 넘게, 기본 60) 다른 픽셀 수 (area 안에서)</summary>
    internal static int Differ(Mat a, Mat b, Rect area, int by = 60)
    {
        using var ra = new Mat(a, area);
        using var rb = new Mat(b, area);
        using var d = new Mat();
        Cv2.Absdiff(ra, rb, d);
        using var big = new Mat();
        Cv2.Threshold(d, big, by, 255, ThresholdTypes.Binary);
        return Cv2.CountNonZero(big);
    }

    private static readonly Rect BubbleAt = new(300, 300, 400, 460);
    private static readonly Rect BubbleInside = new(360, 380, 280, 300);     // 풍선 안쪽 (테두리에서 떨어진 네모)
    private static readonly Rect BaseText = new(440, 410, 120, 240);         // 받는 쪽 글 (세로 두 줄쯤)
    private static readonly Rect DonorText = new(380, 450, 240, 150);        // 주는 쪽 글 (가로로 넓게)

    // ── 닫힌 풍선: 그 안의 글은 통째로 주는 쪽 것이 됨 ──

    [Fact]
    public void ClosedBubble_TheTextBecomesTheDonors_AndNothingOutsideChanges()
    {
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [BaseText], out var sites);

        Assert.Equal(OverlayOutcome.Moved, Assert.Single(sites).Outcome);
        Assert.True(sites[0].Closed);
        Assert.Equal(0, Differ(result, b, BubbleInside));                          // 풍선 안은 주는 쪽과 같음 (받는 쪽 글은 지워지고 주는 쪽 글이 옴)
        Assert.True(Differ(a, b, BubbleInside) > 2000);                            // (두 판의 글이 실제로 달랐음)
        Assert.Equal(0, Differ(result, a, new Rect(0, 0, W, 280)));                // 풍선 밖은 그대로
        Assert.Equal(0, Differ(result, a, new Rect(0, 780, W, H - 780)));
    }

    [Fact]
    public void ClosedBubble_TakesTheDonorsTextEvenFarFromTheBaseText()
    {
        // 받는 쪽 글은 풍선 왼쪽에 조금, 주는 쪽 글은 오른쪽 멀리: 같은 풍선이면 거리와 상관없이 옮김
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        var left = new Rect(370, 440, 90, 150); var right = new Rect(560, 440, 90, 180);
        Glyphs(a, left, seed: 1); Glyphs(b, right, seed: 2);
        using var mask = MaskOf(a, left);

        using var result = Overlay(a, b, mask, [left], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, BubbleInside));
    }

    [Fact]
    public void WhiteTextInABlackBubble_IsReplacedToo()
    {
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt, fill: 0, line: 0); Bubble(b, BubbleAt, fill: 0, line: 0);
        Glyphs(a, BaseText, seed: 1, ink: 255); Glyphs(b, DonorText, seed: 2, ink: 255);
        using var mask = MaskOf(a, BaseText, lightInk: true);

        using var result = Overlay(a, b, mask, [BaseText], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, BubbleInside));
    }

    // ── 검열 자국은 따라오지 않음 ──

    [Fact]
    public void BlackBarOnTheArtRightOutsideTheBubble_IsNotMoved()
    {
        // 풍선 바로 밖의 그림에 주는 쪽만 검은 막대: 풍선 테두리가 울타리 — 글은 옮기고 막대는 안 옮김
        using var a = White(); using var b = White();
        var art = new Rect(100, 250, 800, 600);
        Art(a, art); Art(b, art);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        var bar = new Rect(705, 420, 30, 220);                                     // 풍선 오른쪽 테두리에 붙은 세로 막대
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [BaseText], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, BubbleInside));
        Assert.Equal(0, Differ(result, a, new Rect(712, 430, 16, 200)));           // 막대 자리는 받는 쪽 그림 그대로
    }

    [Fact]
    public void ABarRightOutsideTheOutline_DoesNotLeakIn_WhereTheDonorsTextTouchesTheInside()
    {
        // 주는 쪽 글의 획이 안쪽에서 테두리에 닿고 바로 바깥 그림에는 검은 막대: 옮길 자리를 불려도 막대 쪽으로 번지지 않음
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        var centre = new Point(500, 530);
        foreach (var img in new[] { a, b })
        {
            Cv2.Ellipse(img, centre, new Size(200, 230), 0, 0, 360, Scalar.All(255), -1);
            Cv2.Ellipse(img, centre, new Size(200, 230), 0, 0, 360, Scalar.All(0), 4);
        }
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        Cv2.Rectangle(b, new Rect(630, 527, 67, 6), Scalar.All(0), -1);            // 오른쪽 테두리 안쪽까지 닿는 긴 획
        var bar = new Rect(703, 500, 40, 60);                                      // 테두리 바로 밖의 막대
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [BaseText], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(640, 524, 50, 12)));            // 긴 획은 옴
        Assert.Equal(0, Differ(result, a, new Rect(bar.X, bar.Y + 4, bar.Width - 4, bar.Height - 8)));   // 막대는 한 픽셀도 안 옴
    }

    [Fact]
    public void ClosedBubble_ABarHuggingTheOutline_IsNotMoved_EvenWhenTheTextMaskReachesTheOutline()
    {
        // 빽빽한 풍선: 글 블록과 글 마스크가 테두리까지 닿음 (테두리의 어두운 픽셀도 받는 쪽 먹에 듦).
        // 테두리 바로 밖 그림 위의 검은 막대는 그 먹에 닿아도 이 풍선의 종이 면의 것이 아님 — 안 옮김
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        var bar = new Rect(704, 500, 40, 60);                                      // 오른쪽 테두리(x≈700) 바로 밖
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        var block = new Rect(440, 410, 270, 240);                                  // 글에서 오른쪽 테두리 너머까지
        using var mask = MaskOf(a, block);

        using var result = Overlay(a, b, mask, [block], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.True(sites[0].Closed);
        Assert.Equal(0, Differ(result, b, BubbleInside));                          // 풍선의 글은 옴
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 4, bar.Y + 4, bar.Width - 8, bar.Height - 8)));   // 막대는 안 옴
    }


    [Fact]
    public void ClosedBubble_ACensorBarReachingIntoTheBubble_FoundByTheDetector_IsNotMoved_TheTextIs()
    {
        // 번역본이 풍선 안쪽까지 비스듬히 그은 검열 막대: 받는 쪽 글이 굵어 막대 꼴 잣대에 안 걸려도, 감지기가 막대를 찾으면 풍선의 글만 옮기고 막대는 안 옮김 (실제 2권 11·17쪽). 감지기 없이는 풍선 안의 차이라 옮김
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1, thickness: 7); Glyphs(b, DonorText, seed: 2);
        Cv2.Line(b, new Point(555, 668), new Point(635, 638), Scalar.All(0), 18);  // 풍선 안쪽 아래 (글과 떨어짐)
        var bar = new Rect(540, 622, 110, 62);
        using var mask = MaskOf(a, BaseText);

        using var plain = Overlay(a, b, mask, [BaseText], out var before);
        var found = new FakeCensor(bar);
        using var result = Overlay(a, b, mask, [BaseText], out var sites, censor: found.Of(a));

        Assert.Equal(OverlayOutcome.Moved, before[0].Outcome);
        Assert.True(CopiedBlack(plain, a, b, bar) > 0);                            // (감지기 없이는 막대가 옴)
        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.True(sites[0].Closed);
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(bar, 2)));                  // 막대는 안 옴
        Assert.Equal(0, Differ(result, b, DonorText));                             // 풍선의 글은 옴
        Assert.Equal(1, found.Calls);
    }

    [Fact]
    public void ClosedBubble_WhenPartOfTheBlocksTextLiesOutsideOverTone_ItIsNotHalfMoved_TheWholeBlockComesAsAPiece()
    {
        // 블록 하나가 풍선 안의 글과 풍선 밖 톤 위의 글 한 줄을 같이 잡음: 밖의 글은 이 풍선의 면에 못 들어 획으로는 못 받음 → 풍선 안만 바꾸지 않고, 그림 조각째 통째로 가져옴
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        var outside = new Rect(720, 410, 30, 240);                                 // 풍선 밖 톤 위의 세로 한 줄 (받는 쪽에만 — 주는 쪽은 다른 글)
        Glyphs(a, outside, seed: 3); Glyphs(b, outside, seed: 4);
        var block = new Rect(440, 410, 310, 240);
        using var mask = MaskOf(a, BaseText);
        using (var m2 = MaskOf(a, outside)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [block], out var sites);

        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));
    }

    [Fact]
    public void ClosedBubble_ABarJoinedToTheInsideThroughABreakInTheDonorsOutline_IsNotMoved()
    {
        // 주는 쪽의 테두리가 한 군데 끊겨(받는 쪽에는 테두리가 있음) 그 차이가 바로 밖의 막대와 한 덩어리로 이어짐: 안쪽에 조금 걸쳤을 뿐 대부분 밖 — 이 풍선의 것이 아님
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        Cv2.Rectangle(b, new Rect(692, 522, 14, 16), Scalar.All(255), -1);         // 주는 쪽 테두리의 끊긴 자리 (오른쪽 끝, 안쪽 흰 면까지)
        var bar = new Rect(706, 500, 40, 60);                                      // 그 바로 밖의 막대
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [BaseText], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, BubbleInside));                          // 풍선의 글은 옴
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 4, bar.Y + 4, bar.Width - 8, bar.Height - 8)));   // 막대는 안 옴
    }

    [Theory]
    [InlineData(584, false)]   // 글 바로 아래(8px): 글에서 자라는 거리 안에 못 받은 차이가 있음 → 글도 안 옮김 (반쯤 옮기지 않음)
    [InlineData(606, true)]    // 조금 떨어짐(30px): 글은 옮기고 막대는 그대로
    public void OpenPaper_ABlackBarOnWhiteSkinNearTheText_IsNeverMoved(int barTop, bool textMoves)
    {
        // 풍선 없이 흰 바탕에 적힌 글, 그 아래 흰 살결의 가는 선을 주는 쪽은 검은 막대로 덮음
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        Cv2.Line(a, new Point(380, barTop + 12), new Point(560, barTop + 16), Scalar.All(0), 2, LineTypes.AntiAlias);
        Cv2.Line(b, new Point(380, barTop + 12), new Point(560, barTop + 16), Scalar.All(0), 2, LineTypes.AntiAlias);
        Cv2.Rectangle(b, new Rect(370, barTop, 200, 26), Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.False(sites[0].Closed);
        Assert.Equal(textMoves, sites[0].Outcome == OverlayOutcome.Moved);
        Assert.Equal(0, Differ(result, a, new Rect(372, barTop + 3, 196, 20)));    // 막대 자리는 받는 쪽 그대로
        if (!textMoves) Assert.Equal(0, Differ(result, a, new Rect(0, 0, W, H)));
        else Assert.Equal(0, Differ(result, b, new Rect(380, 380, 160, 200)));
    }

    [Fact]
    public void OpenPaper_TextIsMoved_WhenNothingElseDiffersNearby()
    {
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        // 멀리 떨어진 흰 바탕의 막대는 이 글과 상관없음 — 안 옮겨짐
        Cv2.Rectangle(b, new Rect(380, 1000, 200, 26), Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(380, 380, 160, 220)));
        Assert.Equal(0, Differ(result, a, new Rect(0, 900, W, 300)));
    }

    [Fact]
    public void OpenPaper_TheDonorsTextReachingBeyondTheBaseText_IsFollowed()
    {
        // 주는 쪽 글이 받는 쪽 글보다 한 줄 더 넓음: 받는 쪽 글에 닿지 않은 획도 둘레에서 이어 모음
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180); var wider = new Rect(400, 400, 150, 180);
        Glyphs(a, text, seed: 1); Glyphs(b, wider, seed: 2);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.True(Differ(a, b, new Rect(522, 400, 28, 180)) > 200);              // (넓어진 줄에 실제로 주는 쪽 글이 있음)
        Assert.Equal(0, Differ(result, b, new Rect(522, 400, 28, 180)));           // 넓어진 줄까지 주는 쪽과 같음
        Assert.InRange(Differ(result, b, new Rect(380, 380, 190, 220)), 0, 5);     // (두 판의 획이 엇갈린 자리의 한두 픽셀은 남을 수 있음)
    }

    [Fact]
    public void OpenPaper_ALongStrokeInTheBaseText_GoesWithTheText()
    {
        // 받는 쪽 글의 긴 줄표(곧고 긴 네모)는 막대가 아니라 지워질 글 — 막대 꼴은 주는 쪽 먹에만 따짐
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180); var rows = new Rect(400, 400, 120, 150);
        Glyphs(a, rows, seed: 1); Glyphs(b, rows, seed: 2);
        Cv2.Rectangle(a, new Rect(410, 560, 100, 6), Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(380, 380, 160, 220)));
    }

    [Fact]
    public void OpenPaper_AMarkLyingMostlyOverArt_IsNotTaken_ThoughItsEndIsOnThePaper()
    {
        // 글 옆의 톤에 얹힌 작은 주는 쪽 먹: 끝이 흰 종이에 조금 걸쳐도 종이 면의 것이 아님 (절반 넘게 든 면이 없음) — 글만 옮김
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180);
        var tone = new Rect(536, 400, 200, 180);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        Cv2.Rectangle(b, new Rect(528, 480, 30, 8), Scalar.All(0), -1);            // 8px은 종이 위, 22px은 톤 위
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, new Rect(540, 481, 16, 6)));             // 톤 위의 먹은 안 옴
    }

    [Fact]
    public void OpenPaper_AMarkOverTone_ADotAwayFromTheDonorsStroke_DoesNotComeAlong()
    {
        // 옮기는 획에서 서너 픽셀 떨어진 톤 위의 주는 쪽 먹(못 받는 차이): 옮길 자리를 불릴 때 그 첫 줄이 딸려 오면 안 됨
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180);
        var tone = new Rect(539, 380, 200, 220);
        Cv2.Rectangle(a, tone, Scalar.All(180), -1); Cv2.Rectangle(b, tone, Scalar.All(180), -1);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        Cv2.Rectangle(b, new Rect(522, 480, 14, 4), Scalar.All(0), -1);            // 흰 종이 위의 주는 쪽 획 (x 522~535)
        var mark = new Rect(539, 479, 20, 6);                                      // 톤 위의 먹 (x 539~)
        Cv2.Rectangle(b, mark, Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(522, 480, 13, 4)));             // 획은 옴
        Assert.Equal(0, Differ(result, a, mark));                                  // 톤 위의 먹은 첫 줄도 안 옴
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(12, true)]
    public void OpenPaper_LineArtWhitedOutNearTheText_IsNeverWhitedOut(int gap, bool cutOut)
    {
        // 글 옆의 그림 선(글 마스크 밖)을 주는 쪽은 하얗게 지움(흰 막대): 그 선은 글이 아니라 획으로는 글도 안 옮김. 글은 조각째 옴.
        // 선이 글에서 떨어져 있으면 조각 밖이라 그대로, 가까우면 조각에 딸려 들지만 지워진 선은 도려내 그대로
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        int top = text.Bottom + gap;
        for (int k = 0; k < 6; k++) Cv2.Line(a, new Point(380 + k * 30, top), new Point(400 + k * 30, top + 40), Scalar.All(0), 2, LineTypes.AntiAlias);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(PieceCheck.Taken, sites[0].Piece);
        Assert.Equal(cutOut, sites[0].Cut > 0);
        Assert.Equal(0, Differ(result, a, new Rect(360, top - 2, 240, 46)));        // 그림 선은 어느 쪽이든 그대로
        Assert.Equal(0, Differ(result, b, text));
    }

    [Fact]
    public void AWhiteAreaWithLineArtInside_IsNotTakenForABubble()
    {
        // 테두리로 둘러싸인 흰 면이지만 안에 글 아닌 선이 많음(몸의 흰 면): 닫힌 풍선으로 보지 않음 — 그 안의 검은 막대는 안 옮김
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        var text = new Rect(440, 380, 120, 120);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        var rnd = new Random(3);
        for (int k = 0; k < 40; k++)
        {
            var p = new Point(380 + rnd.Next(240), 540 + rnd.Next(150)); var q = new Point(p.X + rnd.Next(60) - 30, p.Y + rnd.Next(60) - 30);
            Cv2.Line(a, p, q, Scalar.All(0), 3, LineTypes.AntiAlias); Cv2.Line(b, p, q, Scalar.All(0), 3, LineTypes.AntiAlias);
        }
        var bar = new Rect(400, 520, 200, 24);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.False(sites[0].Closed);
        Assert.Equal(0, Differ(result, a, new Rect(410, 524, 180, 16)));           // 막대 자리는 받는 쪽 그대로
    }

    [Fact]
    public void ALargeWhiteAreaAroundASmallText_IsNotABubble_AFarDifferenceInItStays()
    {
        // 둘러싸인 흰 면이 글 상자에 견줘 아주 넓음(열두 배 초과 — 몸의 흰 면에 적힌 짧은 글): 풍선이 아니라 열린 종이로 다룸 — 같은 면의 먼 차이(검은 막대)는 안 옮김
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        var text = new Rect(370, 480, 60, 90);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        var bar = new Rect(540, 520, 110, 22);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.False(sites[0].Closed);
        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);                      // 글은 옮김
        Assert.Equal(0, Differ(result, b, new Rect(360, 470, 80, 110)));
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 3, bar.Y + 3, bar.Width - 6, bar.Height - 6)));   // 막대는 안 옮김
    }


    /// <summary>쪽 가장자리의 흰 테(border px)만 남기고 톤을 깐 쪽: 위 끝에 걸친 풍선과 왼쪽 아래 끝에 걸친 큰 풍선이 그 테로 한 면이 됨</summary>
    private static Mat EdgeBubbles(int border, int tone = 140)
    {
        var img = White();
        Cv2.Rectangle(img, new Rect(0, 0, W, H), Scalar.All(tone), -1);
        Bubble(img, new Rect(280, -140, 440, 400));
        Bubble(img, new Rect(-150, 1090, 600, 520));
        // 인쇄 밖 종이의 흰 테는 풍선 테두리도 끊음
        Cv2.Rectangle(img, new Rect(0, 0, W, H), Scalar.All(255), 2 * border);
        return img;
    }

    private static readonly Rect EdgeText = new(440, 50, 120, 120);

    [Fact]
    public void ABubbleCutByThePageEdge_JoinedToOthersByAThinBorder_IsStillAClosedBubble()
    {
        // 쪽 끝에 걸친 풍선은 쪽 가장자리의 가는 흰 테로 다른 풍선과 한 면이 되어 넓이를 못 넘음. 새 글이 옛 글에서 멀어 열린 종이로는 못 옮김:
        // 가는 목을 끊고 보면 닫힌 풍선이라 안쪽의 새 글을 통째로 가져옴
        using var a = EdgeBubbles(4); using var b = EdgeBubbles(4);
        Glyphs(a, EdgeText, seed: 1); Glyphs(b, new Rect(300, 30, 100, 60), seed: 2);
        using var mask = MaskOf(a, EdgeText);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [EdgeText]);
        using var result = a.Clone();
        EditionOverlay.Paste(result, b, plan.CopyMask);

        Assert.Equal(OverlayOutcome.Moved, plan.Sites[0].Outcome);
        Assert.True(plan.Sites[0].Closed);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void ABubbleJoinedToAWidePageMargin_IsNotTakenForAClosedBubble()
    {
        // 넓은 여백(30px)으로 이어진 면은 가는 목이 아님: 닫힌 풍선으로 안 봄
        using var a = EdgeBubbles(30); using var b = EdgeBubbles(30);
        Glyphs(a, EdgeText, seed: 1); Glyphs(b, EdgeText, seed: 2);
        using var mask = MaskOf(a, EdgeText);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [EdgeText]);

        Assert.False(plan.Sites[0].Closed);
    }


    [Fact]
    public void ABubbleSeenAgainThroughItsNeck_DoesNotLeaveABlockBesideItHalfChanged()
    {
        // 목을 끊고 다시 본 풍선의 안쪽에 곁 블록(풍선 테두리를 넘어 톤 위까지 걸친 글)의 획 일부가 듦: 그 블록이 반쯤 바뀌면 다시 보기를 그만둠
        using var a = EdgeBubbles(4); using var b = EdgeBubbles(4, tone: 95);
        var beside = new Rect(330, 140, 90, 120);
        Glyphs(a, EdgeText, seed: 1); Glyphs(b, new Rect(300, 30, 100, 60), seed: 2);
        Glyphs(a, beside, seed: 5); Glyphs(b, beside, seed: 6, cell: 40);
        using var mask = MaskOf(a, EdgeText);
        using (var more = MaskOf(a, beside)) Cv2.BitwiseOr(mask, more, mask);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [EdgeText, beside]);

        // 곁 블록의 바뀐 받는 쪽 획 가운데 옮길 자리에 든 몫이 없거나 거의 다
        using var changed = new Mat();
        Cv2.Absdiff(a, b, changed);
        Cv2.Threshold(changed, changed, 30, 255, ThresholdTypes.Binary);
        using var ink = new Mat();
        Cv2.Threshold(a, ink, 127, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(ink, changed, ink);
        using var own = new Mat(ink, beside);
        using var copied = new Mat();
        using (var c = new Mat(plan.CopyMask, beside)) Cv2.BitwiseAnd(own, c, copied);
        double part = Cv2.CountNonZero(copied) / (double)Cv2.CountNonZero(own);
        Assert.True(part < 0.1 || part > 0.9, $"{part:0.00}");
    }


    [Fact]
    public void OpenPaper_ABigBlockOfText_IsStillOpenPaper_AFarDifferenceStays()
    {
        // 쪽의 흰 바탕 전체가 종이 면(쪽의 15% 초과): 글 상자가 커도 풍선으로 안 봄 — 멀리 떨어진 차이(검은 막대)는 안 옮김
        using var a = White(); using var b = White();
        var text = new Rect(300, 300, 390, 480);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        var bar = new Rect(350, 1150, 220, 24);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.False(sites[0].Closed);
        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 3, bar.Y + 3, bar.Width - 6, bar.Height - 6)));
    }

    [Theory]
    [InlineData(true)]     // 굵은 점 (글 획보다 훨씬 굵음)
    [InlineData(false)]    // 가늘고 곧은 긴 줄 (줄표·밑줄 꼴)
    public void OpenPaper_ADotOrADashRightAtTheText_IsNotTakenByStrokes_ButComesWithTheTextAsAPiece(bool thick)
    {
        // 글 바로 아래 흰 종이 위의 주는 쪽 먹: 획으로는 막대 꼴이라 안 받지만, 조각에서는 막대 꼴(흰 테 없이 굵고 곧고 긴 띠·새 글의 획보다 훨씬 굵은 곧은 띠)이 아니니 글과 같이 옴
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 180);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        if (thick) Cv2.Circle(b, new Point(460, 600), 14, Scalar.All(0), -1, LineTypes.AntiAlias);
        else Cv2.Rectangle(b, new Rect(390, 586, 150, 6), Scalar.All(0), -1);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));
    }

    [Fact]
    public void OpenPaper_TextThatPartlyLiesOverArt_IsNotHalfMoved_ItComesWholeAsAPiece()
    {
        // 글의 마지막 줄이 회색 톤 위에 걸침: 그 줄은 종이 면에 못 들어 획으로는 못 받음 → 위쪽만 옮기지 않고, 그림 조각째 통째로 가져옴
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 240);
        var tone = new Rect(380, 610, 160, 60);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        using var mask = MaskOf(a, text);

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));
    }

    [Fact]
    public void OpenPaper_ABlockPartlyOverTone_AndTheClearBlockBesideIt_ComeTogether_NeitherHalfDone()
    {
        // 같은 흰 면의 두 블록: 왼쪽 블록은 마지막 줄이 톤 위에 걸쳐 획으로는 못 옮김. 바로 옆 블록이 자라며 왼쪽 블록의 종이 위 획을 가져가면 왼쪽이 반쯤 바뀌니
        // 획으로는 둘 다 두고(Entangled 시험), 그림 조각째 둘을 같이 가져옴
        using var a = White(); using var b = White();
        var left = new Rect(400, 400, 120, 240);
        var tone = new Rect(380, 610, 136, 60);                                    // 왼쪽 블록의 마지막 줄 밑만
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        var right = new Rect(524, 400, 120, 180);                                  // 왼쪽 블록 바로 옆
        Glyphs(a, left, seed: 1); Glyphs(b, left, seed: 2);
        Glyphs(a, right, seed: 3); Glyphs(b, right, seed: 4);
        using var mask = MaskOf(a, left);
        using (var m2 = MaskOf(a, right)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [left, right], out var sites);

        Assert.All(sites, st => Assert.Equal(OverlayOutcome.MovedAsPiece, st.Outcome));
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));                  // 어느 블록도 반쯤 바뀌지 않음
    }

    [Fact]
    public void OpenPaper_TwoClearBlocksSideBySide_AreBothMoved()
    {
        // 옆 블록의 획을 같이 모아도 둘 다 옮길 수 있으면 둘 다 옮김 (옆 블록이 남을 때만 같이 둠)
        using var a = White(); using var b = White();
        var left = new Rect(400, 400, 120, 180);
        var right = new Rect(524, 400, 120, 180);
        Glyphs(a, left, seed: 1); Glyphs(b, left, seed: 2);
        Glyphs(a, right, seed: 3); Glyphs(b, right, seed: 4);
        using var mask = MaskOf(a, left);
        using (var m2 = MaskOf(a, right)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [left, right], out var sites);

        Assert.All(sites, st => Assert.Equal(OverlayOutcome.Moved, st.Outcome));
        Assert.InRange(Differ(result, b, new Rect(380, 380, 284, 220)), 0, 5);     // (두 판의 획이 엇갈린 자리의 한두 픽셀은 남을 수 있음)
    }

    [Fact]
    public void ABlockOverTone_WhoseBoxOverlapsABubblesText_DoesNotStopTheBubbleFromMoving()
    {
        // 톤 위의 글 블록(획으로는 못 옮김)의 상자가 옆 풍선의 글까지 덮음: 그 상자 안의 풍선 글은 풍선 것 — 남는 블록의 글이 반쯤 바뀐 것이 아님.
        // 풍선은 획으로 옮기고 톤 위의 글은 그림 조각째 옴
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        var overTone = new Rect(720, 410, 60, 240);                                // 풍선 밖 톤 위의 글 (두 판이 다름)
        Glyphs(a, overTone, seed: 3); Glyphs(b, overTone, seed: 4);
        var wide = new Rect(500, 410, 280, 240);                                   // 그 블록의 상자가 풍선의 글 절반을 덮음
        using var mask = MaskOf(a, BaseText);
        using (var m2 = MaskOf(a, overTone)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [BaseText, wide], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[1].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));                  // 풍선의 글도 톤 위의 글도 옴
    }

    /// <summary>남는 자리와 옮기는 자리가 얽힌 꼴을 손으로 지음: 왼쪽 블록(남음)의 글 마스크 아래에 덩어리 둘, 오른쪽 블록(옮김)이 그 가운데 하나(덩어리 2)를 가져감</summary>
    /// <param name="takenPx">오른쪽 블록이 가져간 왼쪽 블록의 획 (px)</param>
    /// <param name="leftPx">왼쪽 블록에 남은 획 (px)</param>
    /// <param name="takenAtX">가져간 획이 놓인 x (오른쪽 블록의 상자는 x 60부터)</param>
    /// <param name="takenIsBaseInk">가져간 덩어리가 받는 쪽의 획인지 (아니면 주는 쪽의 새 글이 왼쪽 블록의 글 마스크 아래에 걸친 것)</param>
    /// <param name="whiteText">검은 바탕의 흰 글인지</param>
    /// <param name="takenInMask">가져간 덩어리가 글 마스크 아래인지 (아니면 감지기가 글로 안 잡은 자국)</param>
    private static OverlayOutcome? Entangled(int takenPx, int leftPx, int takenAtX = 20, bool takenIsBaseInk = true, bool whiteText = false, bool takenInMask = true)
    {
        byte paper = (byte)(whiteText ? 0 : 255), ink = (byte)(whiteText ? 255 : 0);
        using var basePage = new Mat(220, 120, MatType.CV_8UC1, Scalar.All(paper));
        using var labels = new Mat(220, 120, MatType.CV_32SC1, Scalar.All(0));
        using var mask = new Mat(220, 120, MatType.CV_8UC1, Scalar.All(0));
        var page = new Rect(0, 0, 120, 220);
        Rect left = new(10, 10, 48, 200), right = new(60, 10, 50, 200);
        void Blob(int id, int x, int y, int px, bool baseInk = true, bool inMask = true)
        {
            for (int i = 0; i < px; i++)
            {
                labels.Set(y + i / 5, x + i % 5, id);
                if (inMask) mask.Set(y + i / 5, x + i % 5, (byte)255);
                if (baseInk) basePage.Set(y + i / 5, x + i % 5, ink);
            }
        }
        Blob(1, 70, 20, 100);                           // 오른쪽 블록의 제 획
        Blob(2, takenAtX, 20, takenPx, takenIsBaseInk, takenInMask);   // 왼쪽 블록의 상자 안에서 오른쪽 블록이 가져간 것
        Blob(3, 32, 20, leftPx);                        // 왼쪽 블록에 남은 획
        var outcome = new OverlayOutcome?[] { OverlayOutcome.PartOnly, OverlayOutcome.Moved };
        var took = new HashSet<int>?[] { null, [1, 2] };
        var taken = new bool[4];

        EditionOverlay.LeaveEntangled(basePage, labels, mask, [left, right], page, outcome, took, taken);

        Assert.Equal(outcome[1] == OverlayOutcome.Moved, taken[1]);                // (옮기는 덩어리 표는 끝난 뒤의 결과를 따름)
        return outcome[1];
    }

    [Fact]
    public void Entangled_ANeighboursStrokeTaken_WhileTheRestOfItStays_LeavesBoth() =>
        Assert.Equal(OverlayOutcome.DifferencesLeft, Entangled(takenPx: 40, leftPx: 200));

    [Fact]
    public void Entangled_OnlyASpeckOfTheNeighbourTaken_DoesNotHoldTheSiteBack() =>
        Assert.Equal(OverlayOutcome.Moved, Entangled(takenPx: 29, leftPx: 200));

    [Fact]
    public void Entangled_ASmallShareOfABigNeighbourTaken_DoesNotHoldTheSiteBack() =>
        // 옆 블록의 획 한 조각(1할 미만)이 딸려 온 것으로 멀쩡한 풍선을 통째로 남기지 않음 (실제 책에서 43px 때문에 한 풍선이 남고 그 글만 지워진 적이 있음)
        Assert.Equal(OverlayOutcome.Moved, Entangled(takenPx: 40, leftPx: 500));

    [Fact]
    public void Entangled_ASiteThatSharesBlobsWithOneLeftAlone_IsLeftToo()
    {
        // 한 풍선의 두 블록(가운데·오른쪽)이 덩어리를 나눠 가짐: 가운데가 왼쪽 블록의 획을 가져가 물리면 오른쪽도 물림
        // (오른쪽만 옮기면 가운데 블록의 글은 지워지고 새 글은 반만 옴)
        using var basePage = new Mat(220, 200, MatType.CV_8UC1, Scalar.All(255));
        using var labels = new Mat(220, 200, MatType.CV_32SC1, Scalar.All(0));
        using var mask = new Mat(220, 200, MatType.CV_8UC1, Scalar.All(0));
        void Blob(int id, int x, int y, int px)
        {
            for (int i = 0; i < px; i++)
            {
                labels.Set(y + i / 5, x + i % 5, id);
                mask.Set(y + i / 5, x + i % 5, (byte)255);
                basePage.Set(y + i / 5, x + i % 5, (byte)0);
            }
        }
        Rect left = new(10, 10, 40, 200), middle = new(70, 10, 40, 200), right = new(130, 10, 50, 200);
        Blob(1, 80, 20, 100);     // 가운데 블록의 획 (가운데·오른쪽이 같이 가져감)
        Blob(2, 20, 20, 60);      // 왼쪽 블록의 획 가운데 가운데 블록이 가져간 것
        Blob(3, 32, 20, 200);     // 왼쪽 블록에 남은 획
        Blob(4, 150, 20, 100);    // 오른쪽 블록의 획
        var outcome = new OverlayOutcome?[] { OverlayOutcome.PartOnly, OverlayOutcome.Moved, OverlayOutcome.Moved };
        var took = new HashSet<int>?[] { null, [1, 2], [1, 4] };
        var taken = new bool[5];

        EditionOverlay.LeaveEntangled(basePage, labels, mask, [left, middle, right], new Rect(0, 0, 200, 220), outcome, took, taken);

        Assert.Equal(OverlayOutcome.DifferencesLeft, outcome[1]);
        Assert.Equal(OverlayOutcome.DifferencesLeft, outcome[2]);
        Assert.DoesNotContain(true, taken);
    }

    [Fact]
    public void Entangled_TheNeighbourTakenAlmostWhole_DoesNotHoldTheSiteBack() =>
        Assert.Equal(OverlayOutcome.Moved, Entangled(takenPx: 190, leftPx: 10));

    [Fact]
    public void Entangled_StrokesRightAtTheMovedBlocksBox_CountAsItsOwn() =>
        // 옮기는 블록의 상자(x 60~) 둘레 8px 안의 획은 그 블록의 글 (글 마스크가 상자 밖으로 조금 나감)
        Assert.Equal(OverlayOutcome.Moved, Entangled(takenPx: 40, leftPx: 200, takenAtX: 53));

    [Fact]
    public void Entangled_TheMovedSitesNewTextLyingUnderTheNeighboursMask_IsNotTheNeighboursStroke() =>
        // 옆 풍선의 새 글(주는 쪽 획)이 남는 블록의 글 마스크 아래에 걸쳤을 뿐 — 남는 블록의 획은 하나도 안 바뀜
        Assert.Equal(OverlayOutcome.Moved, Entangled(takenPx: 40, leftPx: 200, takenIsBaseInk: false));

    [Fact]
    public void Entangled_WhiteTextOnBlack_IsCountedByItsLightStrokes() =>
        Assert.Equal(OverlayOutcome.DifferencesLeft, Entangled(takenPx: 40, leftPx: 200, whiteText: true));

    [Fact]
    public void Entangled_AMarkTheDetectorDidNotTakeForText_IsNotTheNeighboursStroke() =>
        // 남는 블록의 상자 안에 있어도 글 마스크 밖의 자국(감지기가 글로 안 잡은 것)은 그 블록의 획이 아님
        Assert.Equal(OverlayOutcome.Moved, Entangled(takenPx: 40, leftPx: 200, takenInMask: false));

    [Fact]
    public void ClosedBubble_WhoseBoxAlsoCoversANeighbourBlocksText_IsStillMoved()
    {
        // 풍선 블록의 상자가 옆(풍선 밖 톤 위)의 다른 블록의 글까지 덮음: 그 글은 옆 블록의 것 — 이 풍선의 못 받은 글로 세지 않음
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        var overTone = new Rect(720, 410, 30, 240);                                // 풍선 밖 톤 위의 세로 한 줄 — 제 블록이 따로 있음
        Glyphs(a, overTone, seed: 3); Glyphs(b, overTone, seed: 4);
        var bubbleBlock = new Rect(440, 410, 310, 240);                            // 풍선의 글 + 옆 블록의 글까지
        using var mask = MaskOf(a, BaseText);
        using (var m2 = MaskOf(a, overTone)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [bubbleBlock, overTone], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[1].Outcome);               // 톤 위의 글은 제 블록이 그림 조각째 가져옴
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));
    }

    // ── 획으로 못 옮긴 자리는 그림 조각째 가져옴 (퍼즐 조각처럼): 두 판이 같은 선을 따라 잘라 주는 쪽 그림을 바탕째 얹음 ──
    // 조각 안의 검열 자국(막대·톤이 바뀐 면·흰 막대·지워진 선·뭉갠 그림)은 도려내 받는 쪽 그대로 둠.
    // 자국이 받는 쪽 글 자리에 닿거나, 글이 바뀌는 자리가 아니거나, 깨끗이 자를 선이 없으면 그 자리는 그대로 둠

    private static readonly Rect ToneAt = new(200, 300, 600, 500);
    private static readonly Rect ToneText = new(440, 410, 120, 240);
    private static readonly Rect Everywhere = new(0, 0, W, H);
    private static readonly Rect WideText = new(440, 410, 180, 240);          // 새 글이 받는 쪽 글보다 오른쪽으로 넓게 놓임
    private static readonly Rect Beside = new(632, 500, 120, 22);            // 새 글 바로 곁 (받는 쪽 글에서 70px쯤 — 조각에 딸려 드는 자리)
    private static readonly Rect NewTextArea = new(420, 390, 205, 280);       // 받는 쪽 글과 새 글을 다 덮는 네모 (곁의 자국 자리와 안 겹침)

    internal static Rect Grow(Rect r, int px) => new(r.X - px, r.Y - px, r.Width + 2 * px, r.Height + 2 * px);

    /// <summary>톤 위의 글: 두 판의 톤은 같고 글만 다름</summary>
    /// <param name="boldBase">받는 쪽 글만 굵게 (새 글은 가는 획 그대로)</param>
    private static (Mat Base, Mat Donor) OverTone(bool donorText = true, bool boldBase = false)
    {
        var a = White(); var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        if (boldBase) Glyphs(a, ToneText, seed: 1, cell: 60, thickness: 6); else Glyphs(a, ToneText, seed: 1);
        if (donorText) Glyphs(b, ToneText, seed: 2);
        return (a, b);
    }

    /// <summary>톤 위의 글: 새 글이 받는 쪽 글보다 오른쪽으로 넓게 놓여 그 곁(Beside)의 자국이 조각에 딸려 듦</summary>
    private static (Mat Base, Mat Donor) WideOverTone()
    {
        var a = White(); var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        Glyphs(b, WideText, seed: 2);
        return (a, b);
    }

    /// <summary>흰 테를 두른 네모 (rim = 테의 너비, 0이면 테 없음)</summary>
    private static void Slab(Mat img, Rect r, int rim, int ink = 0)
    {
        if (rim > 0) Cv2.Rectangle(img, new Rect(r.X - rim, r.Y - rim, r.Width + 2 * rim, r.Height + 2 * rim), Scalar.All(255), -1);
        Cv2.Rectangle(img, r, Scalar.All(ink), -1);
    }

    /// <summary>글 한 자리를 옮겨 봄</summary>
    /// <returns>그 자리의 결과와 얹은 그림 (그림은 받는 쪽이 치움)</returns>
    private static (OverlaySite Site, Mat Result) TryPiece(Mat a, Mat b, Rect text, Mat? valid = null, Mat? textMask = null, Func<Mat?>? censor = null)
    {
        using var mask = textMask ?? MaskOf(a, text);
        var result = Overlay(a, b, mask, [text], out var sites, valid, censor);
        return (sites[0], result);
    }

    private static readonly Rect ArtAt = new(200, 300, 600, 500);

    /// <summary>그림 위의 글: 두 판의 그림은 같고 글만 다름 (새 글은 다른 칸 짜임). 마스크는 글의 획만 (감지기는 그림의 어두운 면을 글로 안 잡음)</summary>
    /// <param name="sameText">두 판의 글이 같게 (안 옮긴 효과음)</param>
    /// <param name="wide">새 글이 오른쪽으로 넓게 놓임 (그 곁의 자국이 조각에 딸려 듦)</param>
    private static (Mat Base, Mat Donor, Mat Mask) OverArt(bool sameText = false, bool wide = false)
    {
        var a = White(); var b = White();
        Art(a, ArtAt); Art(b, ArtAt);
        Glyphs(a, ToneText, seed: 1);
        if (sameText) Glyphs(b, ToneText, seed: 1); else Glyphs(b, wide ? WideText : ToneText, seed: 2, cell: wide ? 30 : 40);
        using var inkOnly = White();
        Glyphs(inkOnly, ToneText, seed: 1);
        return (a, b, MaskOf(inkOnly, ToneText));
    }

    [Fact]
    public void TextOverTone_IsBroughtOverAsAPiece_AndADifferenceElsewhereStays()
    {
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        var elsewhere = new Rect(250, 700, 60, 30);                                // 글에서 먼 톤 위의 주는 쪽 막대
        Cv2.Rectangle(b, elsewhere, Scalar.All(0), -1);
        using var mask = MaskOf(a, ToneText);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [ToneText]);
        using var result = a.Clone();
        EditionOverlay.Paste(result, b, plan.CopyMask);

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(PieceCheck.Taken, plan.Sites[0].Piece);
        Assert.Equal(1, plan.Moved);                                               // 조각째 옮긴 자리도 옮긴 것으로 셈
        Assert.True(Differ(a, b, ToneText) > 1000);                                // (두 판의 글이 실제로 달랐음)
        Assert.Equal(0, Differ(result, b, new Rect(400, 380, 200, 300)));          // 글 둘레가 주는 쪽과 같음
        Assert.Equal(0, Differ(result, a, new Rect(230, 680, 100, 70)));           // 먼 막대는 안 옴
    }

    [Fact]
    public void TextOnArt_IsBroughtOverAsAPiece()
    {
        var (a, b, mask) = OverArt();
        using var _a = a; using var _b = b; using var _m = mask;

        using var result = Overlay(a, b, mask, [ToneText], out var sites);

        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_WhenTheTextIsTheSameInBothEditions_ADifferenceBesideItIsNotBroughtOver()
    {
        // 두 판에 같은 글(안 옮긴 효과음): 글이 바뀌는 자리가 아님 — 옆의 다른 차이(막대가 아닌 검열 자국·달라진 그림)를 조각으로 끌어오지 않음
        var (a, b, mask) = OverArt(sameText: true);
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(566, 480, 90, 60), Scalar.All(128), -1);         // 주는 쪽만 그림 한 자리가 밋밋하게 고쳐짐

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.SameText, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Theory]
    [InlineData(120, 22)]  // 긴 막대
    [InlineData(54, 20)]   // 짧아도 굵은 막대
    public void Piece_ABarBesideTheNewText_IsCutOut_AndTheTextStillComes(int length, int thickness)
    {
        // 새 글 곁 그림 위의 검은 막대(흰 테 없이 곧음): 조각에 딸려 들어도 그 자리만 도려내 받는 쪽 그대로 두고 글은 가져옴
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        var bar = new Rect(Beside.X, Beside.Y, length, thickness);
        Slab(b, bar, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, site.Outcome);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.True(site.Cut >= bar.Width * bar.Height);                           // 막대와 그 둘레를 도려냄
        Assert.Equal(0, Differ(result, b, NewTextArea));                           // 글은 옴
        Assert.Equal(0, Differ(result, a, Grow(bar, 3)));                          // 막대 자리는 받는 쪽 그대로 (번진 가장자리까지)
    }


    [Fact]
    public void Piece_ABarTouchingTheTextsPlace_KeepsThePlaceAsItWas()
    {
        // 막대가 받는 쪽 글 자리까지 들어옴: 도려내면 받는 쪽 글이 남고 안 도려내면 막대가 따라오니 그 자리는 통째로 둠
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Slab(b, new Rect(545, 500, 140, 22), rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.Bar, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_ABarWithAWhiteEdge_ThickerThanTheNewTextsStrokes_IsCutOut()
    {
        // 흰 종이 위의 막대처럼 둘레가 흰 곧은 띠: 새 글의 획보다 훨씬 굵으면 막대로 봄
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        Slab(b, Beside, rim: 4);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, NewTextArea));
        Assert.Equal(0, Differ(result, a, Beside));
    }


    [Fact]
    public void Piece_ABoldGlyphInsideAWhiteRim_IsNotTakenForAWhiteEdgedBar()
    {
        // 흰 테를 두른 굵은 글자(ㅐ 꼴 — 굵은 세로획 둘을 짧은 가로획이 이음): 곧고 굵어도 꽉 찬 띠가 아니라 글 — 막대로 잘리지 않음 (실제 4권 z011 '개'의 ㅐ).
        // 다른 새 글은 가는 획뿐 (새 글의 획 굵기 가운뎃값이 낮음 — 실제로는 둘레 속도선의 가는 차이가 끌어내림)
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        Glyphs(b, WideText, seed: 2, thickness: 1);
        var rim = new Rect(626, 470, 80, 130);
        Cv2.Rectangle(b, rim, Scalar.All(255), -1);
        Cv2.Rectangle(b, new Rect(640, 480, 12, 110), Scalar.All(0), -1);
        Cv2.Rectangle(b, new Rect(664, 480, 12, 110), Scalar.All(0), -1);
        Cv2.Rectangle(b, new Rect(652, 529, 12, 12), Scalar.All(0), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, rim));
    }

    [Fact]
    public void Piece_AWideBlackBlockBesideTheNewText_IsCutOut()
    {
        // 곧은 띠는 아니어도(긴 변이 짧은 변의 2.5배 미만) 통으로 굵고 큰 검은 덩어리는 막대
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        var block = new Rect(632, 470, 130, 60);
        Slab(b, block, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, NewTextArea));
        Assert.Equal(0, Differ(result, a, block));
    }

    [Fact]
    public void Piece_ANewStrokeRightBesideABar_IsNotNibbled()
    {
        // 막대 바로 곁(2px)의 새 글 획: 막대를 둘레까지 도려내도 새 글의 획은 남김
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        Slab(b, Beside, rim: 0);
        var stroke = new Rect(Beside.X + 20, Beside.Bottom + 2, 40, 3);
        Slab(b, stroke, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, stroke));
        Assert.Equal(0, Differ(result, a, Beside));
    }

    [Fact]
    public void Piece_ABlackBoxWithWhiteTextInIt_IsTheNewTextsBed_AndComesAlong()
    {
        // 번역본이 글 곁에 검은 상자를 깔고 흰 글을 씀: 흰 글을 품은 검은 면은 새 글의 바탕 — 막대로 보지 않음
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;
        var box = new Rect(566, 430, 150, 200);
        Cv2.Rectangle(b, box, Scalar.All(0), -1);
        Glyphs(b, new Rect(576, 440, 130, 60), seed: 5, ink: 255);               // 글은 위쪽에만 (아래는 통으로 검은 면)

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }


    /// <summary>흰 종이 위 검은 상자의 흰 글: 번역본 상자는 오른쪽으로 extend px 넓음 (letters면 넓어진 쪽까지 흰 글, 아니면 통으로 검은 면)</summary>
    private static (Mat Base, Mat Donor, Rect BaseBox, Rect DonorBox) WiderBlackBox(int extend, bool letters = true)
    {
        var baseBox = new Rect(430, 400, 140, 260);
        var donorBox = new Rect(430, 400, 140 + extend, 260);
        var a = White(); var b = White();
        Cv2.Rectangle(a, baseBox, Scalar.All(0), -1);
        Cv2.Rectangle(b, donorBox, Scalar.All(0), -1);
        Glyphs(a, new Rect(440, 410, 120, 240), seed: 1, ink: 255);
        Glyphs(b, new Rect(440, 410, letters ? 120 + extend : 120, 120), seed: 2, ink: 255, cell: 40);
        return (a, b, baseBox, donorBox);
    }

    [Fact]
    public void Piece_ATranslatedBlackBoxWiderThanTheBaseOne_OverWhitePaper_ComesWhole()
    {
        // 번역본의 검은 상자가 흰 종이 쪽으로 90px 넓고 흰 글이 거기까지 이어짐: 원고가 이미 희던 자리의 흰 글자도 검은 면 속 글자 꼴 구멍이라 상자는 새 글의 바탕 — 막대로 잘라 글자를 끊지 않음
        var (a, b, _, donorBox) = WiderBlackBox(90);
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, new Rect(440, 410, 120, 240), lightInk: true);

        var (site, result) = TryPiece(a, b, new Rect(440, 410, 120, 240), textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Grow(donorBox, 2)));
    }

    [Fact]
    public void Piece_ATranslatedBlackBoxWiderWithoutLettersInTheWiderPart_ComesWhole()
    {
        // 번역본 상자가 흰 종이 쪽으로 90px 넓지만 넓어진 쪽엔 글자가 없음: 그래도 새 글을 품은 네모난 검은 글 상자의 일부라 같이 옴 (상자 테가 끊기지 않게)
        var (a, b, _, donorBox) = WiderBlackBox(90, letters: false);
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, new Rect(440, 410, 120, 240), lightInk: true);

        var (site, result) = TryPiece(a, b, new Rect(440, 410, 120, 240), textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Grow(donorBox, 2)));
    }

    [Fact]
    public void Piece_ABlackBarStickingOutOfTheBox_OverWhitePaper_IsStillCutAsABar()
    {
        // 번역본 상자 옆구리에 굵은 검은 막대(120×30)가 붙어 삐져나옴: 상자와 합친 꼴이 네모가 아니라 글 상자로 안 봄 — 막대는 안 가져옴
        var (a, b, baseBox, _) = WiderBlackBox(0);
        using var _a = a; using var _b = b;
        var bar = new Rect(baseBox.Right, baseBox.Y + 110, 120, 30);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var mask = MaskOf(a, new Rect(440, 410, 120, 240), lightInk: true);

        var (_, result) = TryPiece(a, b, new Rect(440, 410, 120, 240), textMask: mask);
        using var _r = result;

        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 12, bar.Y, bar.Width - 12, bar.Height)));
    }


    [Fact]
    public void Piece_ATranslatedBlackBoxWiderThanTheBaseOne_WithLettersAcrossTheOldEdge_ComesWhole()
    {
        // 넓어진 쪽(40px)의 흰 글자가 모두 원래 상자 끝을 가로지름 (막힌 구멍이 아님): 원래 상자 쪽의 새 흰 글과 이어진 글자라 넓어진 쪽도 새 글의 바탕
        var (a, b, _, donorBox) = WiderBlackBox(40);
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, new Rect(440, 410, 120, 240), lightInk: true);

        var (site, result) = TryPiece(a, b, new Rect(440, 410, 120, 240), textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Grow(donorBox, 2)));
    }

    /// <summary>검은 글 상자 판정에 손으로 지은 창 (400×300): draw가 번역본 검정·흰 글을 그림, newText면 '원래 상자'(50~150) 안의 흰 획은 새 흰 먹.
    /// 점 (100, 60)이 든 검정 면을 봄</summary>
    private static bool IsTextBox(Action<Mat> draw, bool newText = true)
    {
        using var donor = new Mat(300, 400, MatType.CV_8UC1, Scalar.All(255));
        draw(donor);
        using var white = new Mat();
        Cv2.Threshold(donor, white, 214, 255, ThresholdTypes.Binary);
        using var newLight = new Mat(donor.Size(), MatType.CV_8UC1, Scalar.All(0));
        if (newText)
            using (var w = new Mat(white, new Rect(50, 50, 100, 150)))
            using (var n = new Mat(newLight, new Rect(50, 50, 100, 150))) w.CopyTo(n);
        using var blackLab = EditionOverlay.BlackRegions(donor);
        using var inside = EditionOverlay.TextBoxArea(blackLab, blackLab.At<int>(60, 100), newLight);
        return inside != null;
    }

    /// <summary>원래 상자(50~150)와 넓어진 쪽(150~300)이 이어진 네모 검은 상자, 원래 상자 쪽에 흰 글</summary>
    private static void WideBox(Mat d)
    {
        d.Rectangle(new Rect(50, 50, 250, 150), Scalar.All(0), -1);
        Glyphs(d, new Rect(60, 60, 80, 120), seed: 3, ink: 255);
    }

    [Fact]
    public void TextBox_ARectangularBlackBoxWithNewWhiteLetters_IsATextBox()
    {
        // 네모난 검은 상자(흰 글자는 구멍)에 새 흰 글 — 넓어진 쪽까지 상자
        Assert.True(IsTextBox(WideBox));
    }

    [Fact]
    public void TextBox_WithoutNewWhiteText_IsNotATextBox()
    {
        // 새 흰 먹이 없음 (원고도 그 흰 글) — 번역본이 새 글을 쓴 상자가 아님
        Assert.False(IsTextBox(WideBox, newText: false));
    }

    [Fact]
    public void TextBox_WithABarStickingOut_IsNotATextBox()
    {
        // 상자 옆구리에 붙어 삐져나온 굵은 막대: 합친 꼴이 네모가 아님
        Assert.False(IsTextBox(d =>
        {
            d.Rectangle(new Rect(50, 50, 100, 150), Scalar.All(0), -1);
            Glyphs(d, new Rect(60, 60, 80, 120), seed: 3, ink: 255);
            d.Rectangle(new Rect(150, 110, 150, 30), Scalar.All(0), -1);
        }));
    }

    [Fact]
    public void TextBox_AMosaicLikeGrid_IsNotATextBox()
    {
        // 상자에 이어진 촘촘한 격자(작은 네모 구멍 10px — 모자이크 꼴): 검정이 꽉 차지 않음
        Assert.False(IsTextBox(d =>
        {
            WideBox(d);
            for (int y = 54; y < 196; y += 16)
                for (int x = 154; x < 296; x += 16) d.Rectangle(new Rect(x, y, 10, 10), Scalar.All(255), -1);
            d.Rectangle(new Rect(50, 50, 100, 150), Scalar.All(0), 4);
        }));
    }

    [Fact]
    public void Piece_TheEndOfABarCutOffByALineInTheArt_IsCutOutWithTheBar()
    {
        // 그림 선이 막대 끝 가까이를 가로지름: 두 판 모두 검은 선 자리는 차이가 아니라 막대의 가는 끝이 떨어져 나옴 — 막대에 붙은 끝도 막대로 봄
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        int lineX = Beside.Right - 6;
        Cv2.Line(a, new Point(lineX, 440), new Point(lineX, 580), Scalar.All(20), 2);
        Cv2.Line(b, new Point(lineX, 440), new Point(lineX, 580), Scalar.All(20), 2);
        Slab(b, Beside, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, NewTextArea));
        Assert.Equal(0, Differ(result, a, Beside));
    }

    [Fact]
    public void Piece_ASmallBlackPieceRightBesideABar_IsCutOutWithIt()
    {
        // 막대 곁(24px 안)의 흰 테 없는 검은 조각은 막대가 갈라진 것: 막대와 같이 도려냄. 그 조각 곁의 조각도 (막대에서는 24px 넘게 떨어져도)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        Slab(b, Beside, rim: 0);
        var crumb = new Rect(Beside.X + 2, Beside.Bottom + 12, 18, 18);
        var next = new Rect(crumb.X, crumb.Bottom + 12, 18, 18);
        Slab(b, crumb, rim: 0);
        Slab(b, next, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, NewTextArea));
        Assert.Equal(0, Differ(result, a, crumb));
        Assert.Equal(0, Differ(result, a, next));
    }


    [Fact]
    public void Piece_ABarsTailBrokenIntoThinBitsByTheArt_IsCutOutWhole()
    {
        // 그림 선에 끊긴 막대 꼬리(블록 상자 안, 글 자리 밖): 막대 끝(4px 떨어짐)의 조각과 그 뒤의 가는 검은 조각들.
        // 가는 조각을 새 글로 보면 그 곁의 조각이 '글에 더 가까워' 막대로 안 잡혀 따라옴
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        var bar = new Rect(600, 500, 70, 22);
        var tail = new[] { new Rect(674, 503, 28, 16), new Rect(705, 506, 12, 7), new Rect(720, 505, 18, 9) };
        Slab(b, bar, rim: 0);
        foreach (var t in tail) Slab(b, t, rim: 0);
        using var mask = MaskOf(a, ToneText);
        var block = new Rect(440, 410, 300, 240);                                  // 감지기의 블록 상자가 막대 자리까지 덮음

        var (site, result) = TryPiece(a, b, block, textMask: mask.Clone());
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, a, new Rect(590, 490, 160, 42)));          // 막대도 꼬리도 안 옴
        Assert.Equal(0, Differ(result, b, new Rect(420, 390, 170, 280)));         // 글은 옴
    }


    [Fact]
    public void Piece_ATinyBitOffABarsEnd_IsCutOutWithTheBar()
    {
        // 막대 끝에서 4px 떨어진 아주 작은 검은 점(30px 미만 — 번진 끝): 막대와 같이 도려냄
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Slab(b, new Rect(600, 500, 70, 22), rim: 0);
        Slab(b, new Rect(674, 508, 4, 4), rim: 0);
        using var mask = MaskOf(a, ToneText);

        var (site, result) = TryPiece(a, b, new Rect(440, 410, 300, 240), textMask: mask.Clone());
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, a, new Rect(590, 490, 100, 42)));
    }


    [Fact]
    public void Piece_WhenTheNewTextIsOnlyTinyDots_StillGivesAnAnswer()
    {
        // 번역본의 새 글이 글 자리 밖의 작은 점(말줄임표)뿐: 새 획의 굵기를 잴 덩어리(30px 이상)가 없어도 판정함 (전에는 예외로 그 쪽 전체가 실패)
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        foreach (int y in new[] { 666, 680 })
            for (int x = 444; x < 556; x += 8) Cv2.Rectangle(b, new Rect(x, y, 5, 5), Scalar.All(0), -1);
        using var mask = MaskOf(a, ToneText);
        var block = new Rect(440, 410, 120, 280);                                  // 블록 상자가 점까지 덮음 (점은 글 자리 밖)

        var (site, result) = TryPiece(a, b, block, textMask: mask.Clone());
        using var _r = result;

        Assert.NotNull(site.Piece);
    }

    [Theory]
    [InlineData(205, 14)]  // 밝아진 띠 (흰 막대만큼 넓지 않음)
    [InlineData(75, 40)]   // 어두워진 띠 (비치는 덧칠)
    public void Piece_ABandOfChangedToneBesideTheText_IsCutOut(int tone, int height)
    {
        // 새 글 곁의 톤이 바뀐 띠: 검지도 희지도 않은 굵은 면은 도려냄
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        var band = new Rect(628, 470, 160, height);
        Cv2.Rectangle(b, band, Scalar.All(tone), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, NewTextArea));
        Assert.Equal(0, Differ(result, a, new Rect(band.X + 8, band.Y, band.Width - 8, band.Height)));   // 새 글의 획 곁(6px)만 빼고
    }

    [Fact]
    public void Piece_AWhitedOutPatchBesideTheText_IsCutOut()
    {
        // 새 글 곁 그림 위의 흰 덩어리(흰 막대): 그 흰 면 안에 새 글이 없음 (잔 점 하나는 글이 아님)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        var patch = new Rect(632, 480, 70, 40);
        Cv2.Rectangle(b, patch, Scalar.All(255), -1);
        Cv2.Circle(b, new Point(patch.X + 35, patch.Y + 20), 3, Scalar.All(90), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, NewTextArea));
        Assert.Equal(0, Differ(result, a, new Rect(patch.X, patch.Y, 28, patch.Height)));     // 흰 자리는 받는 쪽 그대로 (점 둘레는 뺌)
        Assert.Equal(0, Differ(result, a, new Rect(patch.X + 42, patch.Y, 28, patch.Height)));
    }

    [Fact]
    public void Piece_AWhitedOutPatchTouchingTheTextsPlace_KeepsThePlaceAsItWas()
    {
        // 큰 흰 덩어리가 받는 쪽 글 자리에 붙음: 그 자리는 통째로 둠
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(552, 480, 90, 50), Scalar.All(255), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.White, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_WhereTheTranslatedEditionOnlyWhitesOutABaseGlyphTheDetectorMissed_ThePlaceStays()
    {
        // 감지기가 못 잡은 받는 쪽의 굵은 글자(블록 상자 안)를 번역본은 새 글 없이 하얗게 지움: 도려내면 그 글자만 조각나 남으니 그 자리는 통째로 둠
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var block = new Rect(ToneText.X, ToneText.Y, ToneText.Width, ToneText.Height + 70);   // 감지기의 블록 상자는 그 글자까지 덮음
        Cv2.Circle(a, new Point(500, 688), 20, Scalar.All(20), -1);              // 마스크에 없는 받는 쪽의 굵은 글자
        Cv2.Circle(b, new Point(500, 688), 24, Scalar.All(255), -1);

        var (site, result) = TryPiece(a, b, block, textMask: mask.Clone());
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.White, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }


    /// <summary>톤 위의 글과 그 곁의 굵은 받는 쪽 먹(블록 상자 안, 마스크 밖으로 나감): 글은 왼쪽, 굵은 먹은 오른쪽 (서로 안 닿음)</summary>
    /// <param name="drawBold">받는 쪽에 굵은 먹을 그림 (블록 상자 안)</param>
    /// <param name="donorBold">주는 쪽의 그 자리 (번역본이 고친 것)</param>
    private static (Mat Base, Mat Donor, Mat Mask, Rect Block) WithBoldInk(Action<Mat> drawBold, Action<Mat> donorBold)
    {
        var a = White(); var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, new Rect(440, 410, 60, 240), seed: 1);
        Glyphs(b, ToneText, seed: 2);
        drawBold(a); donorBold(b);
        var mask = MaskOf(a, ToneText);                                            // 감지기 마스크는 y 650까지
        return (a, b, mask, new Rect(440, 410, 120, 310));                         // 블록 상자는 y 720까지
    }

    [Fact]
    public void Piece_TheTipOfABoldBaseStrokeTheDetectorMissed_GoesWithTheText()
    {
        // 감지기 마스크가 굵은 획의 끝(블록 상자 안)을 못 덮음. 번역본은 그 획을 끝까지 지우고 그림으로 메움:
        // 획의 거의 다가 마스크 안이면 그 끝도 받는 쪽 글 — 도려내지 않고 번역본의 메운 그림을 가져옴
        var (a, b, mask, block) = WithBoldInk(p => Cv2.Line(p, new Point(540, 500), new Point(540, 690), Scalar.All(0), 20), _ => { });
        using var _a = a; using var _b = b;

        var (site, result) = TryPiece(a, b, block, textMask: mask);
        using var _r = result;

        Assert.True(Differ(a, b, new Rect(520, 662, 40, 40)) > 500);             // (마스크 밖의 획 끝이 실제로 지워졌음)
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_ABigDarkAreaJoinedToAStroke_IsNotTakenForTheStrokesTip()
    {
        // 마스크 안의 획 끝에 붙은 큰 검은 면(덩어리의 대부분이 마스크 밖)을 번역본이 회색으로 뭉갬: 글의 끝이 아님 — 뭉갠 자국으로 봐 그 자리는 그대로
        var (a, b, mask, block) = WithBoldInk(p =>
        {
            Cv2.Line(p, new Point(540, 560), new Point(540, 650), Scalar.All(0), 20);
            Cv2.Rectangle(p, new Rect(505, 650, 50, 70), Scalar.All(0), -1);
        }, p => Cv2.Rectangle(p, new Rect(505, 650, 50, 70), Scalar.All(100), -1));
        using var _a = a; using var _b = b;

        var (site, result) = TryPiece(a, b, block, textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.NotEqual(PieceMark.None, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_ASmallMarkAtTheEdgeOfTheTextsPlace_IsCutOut_ButDoesNotStopThePiece()
    {
        // 글 자리 끝에 걸친 작은 흰 자국: 큰 덩어리가 아니면 도려내기만 하고 글은 가져옴
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(550, 496, 60, 34), Scalar.All(255), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.True(site.Cut > 0);
        Assert.Equal(0, Differ(result, b, new Rect(440, 410, 100, 240)));          // 글은 옴 (자국 곁 상자 끝은 빼고)
        Assert.Equal(0, Differ(result, a, new Rect(588, 498, 20, 30)));            // 글 자리에서 먼 쪽은 받는 쪽 그대로
    }

    [Fact]
    public void Piece_AMosaicPatchBesideTheText_KeepsThePlaceAsItWas()
    {
        // 새 글 곁 그림이 모자이크로 바뀜 (12px 칸): 넓게 뭉갠 그림은 칸 사이로 새어 나오니 깨끗이 도려낼 수 없음 — 그 자리는 통째로 둠
        var (a, b, mask) = OverArt(wide: true);
        using var _a = a; using var _b = b; using var _m = mask;
        var patch = new Rect(632, 470, 96, 96);
        using (var roi = new Mat(b, patch))
        using (var small = new Mat())
        {
            Cv2.Resize(roi, small, new Size(8, 8), 0, 0, InterpolationFlags.Area);
            using var blocky = new Mat();
            Cv2.Resize(small, blocky, patch.Size, 0, 0, InterpolationFlags.Nearest);
            blocky.CopyTo(roi);
        }

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.Greyed, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Theory]
    [InlineData(0)]        // 흰 테를 두른 굵은 획 (그림 위의 글)
    [InlineData(1)]        // 흰 테 없는 짧고 굵은 획 (손글씨 효과음)
    [InlineData(2)]        // 흰 테를 두른 굵은 기역 꼴
    [InlineData(3)]        // 가는 줄표
    [InlineData(4)]        // 글 곁에서 멀리 뻗는 가는 자국
    [InlineData(5)]        // 굵고 구불한 획 (곧은 네모를 꽉 채우지 않음)
    [InlineData(6)]        // 흰 테 없는 굵은 점 (짧음)
    [InlineData(7)]        // 흰 테를 두른 굵은 띠 — 새 글의 획도 굵음
    public void Piece_DarkShapesThatLookLikeText_AreNewText_AndComeAlong(int shape)
    {
        // 막대 꼴(흰 테 없이 굵고 곧고 긴 띠, 통으로 굵은 덩어리, 새 글의 획보다 훨씬 굵은 곧은 띠)이 아닌 어두운 덩어리는 새 글로 봄
        var (a, b) = OverTone(donorText: shape != 7, boldBase: shape == 0);
        using var _a = a; using var _b = b;
        switch (shape)
        {
            case 0: Slab(b, new Rect(568, 500, 50, 12), rim: 4); break;
            case 1: Slab(b, new Rect(568, 500, 50, 12), rim: 0); break;
            case 2:
                Cv2.Rectangle(b, new Rect(564, 476, 76, 36), Scalar.All(255), -1);
                Cv2.Rectangle(b, new Rect(604, 476, 36, 76), Scalar.All(255), -1);
                Cv2.Rectangle(b, new Rect(568, 480, 68, 28), Scalar.All(0), -1);
                Cv2.Rectangle(b, new Rect(608, 480, 28, 68), Scalar.All(0), -1);
                break;
            case 3: Slab(b, new Rect(568, 500, 64, 6), rim: 0); break;
            case 4:
                var points = Enumerable.Range(0, 15).Select(i => new Point(568 + i * 15, i % 2 == 0 ? 470 : 500)).ToArray();
                Cv2.Polylines(b, [points], false, Scalar.All(0), 5, LineTypes.AntiAlias);
                break;
            case 5:
                var zigzag = Enumerable.Range(0, 7).Select(i => new Point(574 + i * 20, i % 2 == 0 ? 470 : 510)).ToArray();
                Cv2.Polylines(b, [zigzag], false, Scalar.All(0), 9);
                break;
            case 6: Cv2.Circle(b, new Point(584, 520), 15, Scalar.All(0), -1); break;
            default:
                Glyphs(b, ToneText, seed: 2, cell: 60, thickness: 12);
                Slab(b, new Rect(570, 500, 80, 12), rim: 4);
                break;
        }

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, site.Cut);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    private static readonly Rect ToneTextTop = new(440, 410, 120, 120);       // 새 글은 받는 쪽 글의 위쪽 절반에만 (아래쪽은 톤이 드러남)

    /// <summary>톤 위의 글에 주는 쪽만 흰 바탕(획을 12px 불린 구름)을 깖. 새 글이 짧아 받는 쪽 글의 아래쪽 절반은 톤 그대로</summary>
    private static (Mat Base, Mat Donor) CloudOverTone()
    {
        var a = White(); var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        Glyphs(b, ToneTextTop, seed: 2, ink: 255, thickness: 27);
        Glyphs(b, ToneTextTop, seed: 2);
        return (a, b);
    }

    [Fact]
    public void Piece_BlackStrokesOverABandOfDarkerTone_AreNotCutOutWithTheBand()
    {
        // 어두워진 띠(톤이 바뀐 면) 위에 검은 획: 띠는 도려내도 그 안의 검은 획은 새 글이라 남김
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        var band = new Rect(628, 470, 160, 40);
        Cv2.Rectangle(b, band, Scalar.All(75), -1);
        Glyphs(b, new Rect(634, 476, 140, 28), seed: 7, cell: 28, thickness: 2);
        int Black(Mat img)
        {
            using var roi = new Mat(img, band);
            using var black = new Mat();
            Cv2.InRange(roi, Scalar.All(0), Scalar.All(30), black);
            return Cv2.CountNonZero(black);
        }

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.True(Black(b) > 300);                                               // (띠 위에 실제로 검은 획이 있음)
        Assert.Equal(Black(b), Black(result));                                     // 검은 획은 다 옴
    }

    [Fact]
    public void Piece_ADarkGlowAroundTheNewStrokes_ComesAlong()
    {
        // 새 글의 획에 짙은 회색 테(그림자)를 두름: 검지 않은 굵은 면이라도 새 글의 획 바로 곁이면 톤이 바뀐 면으로 보지 않음 (새 글은 받는 쪽 글 자리 밖)
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;
        var beside = new Rect(566, 410, 120, 240);
        Glyphs(b, beside, seed: 2, ink: 70, thickness: 13);
        Glyphs(b, beside, seed: 2, thickness: 5);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_AWhiteCloudAroundTheNewText_ComesAlong()
    {
        // 번역본이 글 둘레의 그림을 희게 덮음 (흰 구름): 새 글의 바탕이니 같이 가져옴
        var (a, b) = CloudOverTone();
        using var _a = a; using var _b = b;

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, site.Cut);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_AWhiteBarStickingOutOfTheNewTextsWhiteBed_IsCutOutWhereItIsFarFromTheText()
    {
        // 흰 바탕에 이어진 흰 막대가 새 글에서 멀리 뻗음: 새 글 곁은 바탕이라 가져오고, 먼 자리는 도려냄
        var (a, b) = CloudOverTone();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(560, 450, 190, 24), Scalar.All(255), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, ToneTextTop));                           // 새 글은 옴
        Assert.Equal(0, Differ(result, a, new Rect(610, 450, 140, 24)));           // 먼 흰 자리는 받는 쪽 톤 그대로
    }

    [Fact]
    public void Piece_AWhiteTextBoxOverTheArt_IsBroughtOver()
    {
        // 번역본이 그림 위에 흰 글 상자를 깔고 글을 씀 (받는 쪽은 그림 위에 바로 글): 흰 면 안에 새 글이 있으니 글 상자 — 통째로 가져옴
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        var box = new Rect(428, 398, 144, 144);                                    // 새 글이 짧아 상자도 위쪽 절반만
        Cv2.Rectangle(b, box, Scalar.All(255), -1);
        Cv2.Rectangle(b, box, Scalar.All(0), 3);
        Glyphs(b, ToneTextTop, seed: 2);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_WhiteTextOnDarkArt_BecomingDarkTextInAWhiteBox_ComesAlong()
    {
        // 받는 쪽은 어두운 그림 위의 흰 글, 번역본은 흰 상자에 검은 글: 새 글의 색(검은 글)으로 보니 흰 상자는 글의 바탕 — 막대로 보지 않음
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(40), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(40), -1);
        Glyphs(a, ToneText, seed: 1, ink: 255);
        var box = new Rect(424, 394, 152, 272);
        Cv2.Rectangle(b, box, Scalar.All(255), -1);
        Glyphs(b, ToneText, seed: 2);
        using var mask = MaskOf(a, ToneText, lightInk: true);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_WhenTheTranslatedEditionHasNoTextThere_TheBaseTextStays()
    {
        // 번역본의 그 자리에 글이 없음: 받는 쪽 글을 지우기만 하지 않음 (번역본이 글을 안 넣은 자리)
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.NoNewText, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_WhiteTextOnBlack_WhenTheTranslatedEditionHasNoTextThere_TheBaseTextStays()
    {
        // 검은 바탕의 흰 글을 번역본은 지우기만 함(검게 메움): 어두워진 자리(사라진 받는 쪽 글)를 새 글로 세지 않음
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var dark = new Rect(400, 370, 200, 320);
        Cv2.Rectangle(a, dark, Scalar.All(20), -1); Cv2.Rectangle(b, dark, Scalar.All(20), -1);
        Glyphs(a, ToneText, seed: 1, ink: 255);
        using var mask = MaskOf(a, ToneText, lightInk: true);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.NoNewText, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }


    [Fact]
    public void Piece_WhiteTextTheTranslatedEditionOnlyErased_WithGlyphsTheDetectorMissed_StaysAsItWas()
    {
        // 어두운 그림 위의 흰 글: 감지기는 아래 절반만 잡음. 번역본은 새 글 없이 지우기만 함 — 마스크 밖의 흰 글자가 사라진 것은 새 글의 근거가 아님
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(60), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(60), -1);
        Glyphs(a, ToneText, seed: 1, ink: 255, thickness: 5);
        var lower = new Rect(ToneText.X, ToneText.Y + 120, ToneText.Width, 120);
        using var mask = MaskOf(a, lower, lightInk: true);

        var (site, result) = TryPiece(a, b, lower, textMask: mask.Clone());
        using var _r = result;

        Assert.Equal(PieceCheck.NoNewText, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }


    [Fact]
    public void Piece_WhiteTextWithABlackRim_TheTranslatedEditionOnlyErased_StaysAsItWas()
    {
        // 밝은 그림 위의 검은 테를 두른 흰 글: 번역본은 새 글 없이 지우고 그림만 남김 — 사라진 테 자리에 드러난 밋밋한 그림은 새 글의 근거가 아님
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(190), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(190), -1);
        Glyphs(a, ToneText, seed: 1, ink: 0, cell: 40, thickness: 9);
        Glyphs(a, ToneText, seed: 1, ink: 255, cell: 40, thickness: 5);
        using var inkOnly = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Glyphs(inkOnly, ToneText, seed: 1, ink: 255, cell: 40, thickness: 5);
        using var mask = new Mat();
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7))) Cv2.Dilate(inkOnly, mask, k);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone());
        using var _r = result;

        Assert.Equal(PieceCheck.NoNewText, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_WhenTheEditionsDifferAllAroundTheText_ThereIsNoCleanCut_AndThePlaceStays()
    {
        // 두 판의 톤이 넓게 다름(다시 그린 그림·다른 농도): 두 판이 같은 선을 따라 자를 수 없음
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(95), -1);
        Glyphs(a, ToneText, seed: 1); Glyphs(b, ToneText, seed: 2);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.NoCleanCut, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_ThatWouldReachWhereTheTranslatedEditionHasNoPicture_IsNotTaken()
    {
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var valid = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        Cv2.Rectangle(valid, new Rect(0, 0, 450, H), Scalar.All(0), -1);           // 번역본의 왼쪽 450px이 없음 — 글의 왼쪽 끝이 걸침

        var (site, result) = TryPiece(a, b, ToneText, valid);
        using var _r = result;

        Assert.Equal(PieceCheck.OutsideDonor, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_ReachingWhereTheTranslatedEditionHasNoPicture_AwayFromTheText_IsTakenWithoutThatPart()
    {
        // 번역본 그림이 없는 자리(칸을 다시 맞춰 비게 된 아래 띠)가 조각 끝에만 걸리고 받는 쪽 글 자리에는 안 닿음: 그 띠만 빼고 가져옴
        // (글은 블록 상자의 위쪽에만 있어 상자 아래 끝까지 자란 조각만 띠에 걸림)
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var glyphs = new Rect(440, 410, 120, 180);
        Glyphs(a, glyphs, seed: 1); Glyphs(b, glyphs, seed: 2);
        using var valid = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        var none = new Rect(0, 640, W, H - 640);
        Cv2.Rectangle(valid, none, Scalar.All(0), -1);

        var (site, result) = TryPiece(a, b, ToneText, valid);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, new Rect(420, 390, 160, 240)));          // 글 자리는 주는 쪽
        Assert.Equal(0, Differ(result, a, none));                                  // 그림이 없는 띠는 받는 쪽 그대로
    }

    [Fact]
    public void Piece_TakesTheNeighbouringBlocksTextAlong_SoNeitherIsLeftHalfDone()
    {
        // 톤 위의 두 블록이 붙어 있음: 한 조각에 같이 들어 둘 다 주는 쪽 것이 됨
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var left = new Rect(380, 410, 120, 240); var right = new Rect(508, 410, 120, 240);
        Glyphs(a, left, seed: 1); Glyphs(b, left, seed: 2);
        Glyphs(a, right, seed: 3); Glyphs(b, right, seed: 4);
        using var mask = MaskOf(a, left);
        using (var m2 = MaskOf(a, right)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [left, right], out var sites);

        Assert.All(sites, st => Assert.Equal(OverlayOutcome.MovedAsPiece, st.Outcome));
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_ABlockTooSmallForItsPiece_ThatEndsUpInsideALaterBlocksPiece_IsReportedAsBroughtOver()
    {
        // 번역본이 두 블록을 한 흰 상자로 덮음: 작은 블록은 제 넓이 한도로는 상자를 못 자르지만(NoCleanCut), 큰 블록의 조각이 작은 블록까지 덮음 → 작은 블록도 가져온 자리로 알림
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var small = new Rect(380, 400, 60, 60); var big = new Rect(470, 400, 120, 240);
        Glyphs(a, small, seed: 1); Glyphs(a, big, seed: 3);
        var box = new Rect(360, 380, 260, 280);
        Cv2.Rectangle(b, box, Scalar.All(255), -1);
        Glyphs(b, new Rect(370, 390, 240, 260), seed: 4);
        using var mask = MaskOf(a, small);
        using (var m2 = MaskOf(a, big)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [small, big], out var sites);

        Assert.All(sites, st => Assert.Equal(OverlayOutcome.MovedAsPiece, st.Outcome));
        Assert.All(sites, st => Assert.Equal(PieceCheck.Taken, st.Piece));
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_ATextBoxReachingPastTheUsualWindow_IsStillSeenWhole()
    {
        // 번역본의 흰 글 상자가 블록 둘레 260px 너머까지 길게 이어짐: 글에 이어진 차이는 볼 창을 넓혀 통째로 봄 (창 끝에서 잘리지 않음)
        using var a = White(); using var b = White();
        var tone = new Rect(200, 300, 600, 900);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        var box = new Rect(452, 400, 96, 540);                                     // 받는 쪽 글의 양옆은 톤 위에 남음 (획으로는 못 받음). 아래 끝(940)이 블록 둘레 260px(910) 너머
        Cv2.Rectangle(b, box, Scalar.All(255), -1);
        Glyphs(b, new Rect(456, 405, 88, 530), seed: 2);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }


    [Fact]
    public void Piece_ATitleBlockBiggerThanTheUsualPieceLimit_IsStillTaken()
    {
        // 표지 제목·후기처럼 블록 상자가 쪽의 6%보다 큼: 조각은 상자에서 시작하니 상자의 두 배까지는 자를 수 있게 봄
        using var a = White(); using var b = White();
        var tone = new Rect(150, 250, 700, 700);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        var title = new Rect(300, 380, 400, 300);                                  // 120,000px — 쪽(1,400,000px)의 6%(84,000px)보다 큼
        Glyphs(a, title, seed: 1, cell: 60, thickness: 4); Glyphs(b, title, seed: 2, cell: 60, thickness: 4);

        var (site, result) = TryPiece(a, b, title);
        using var _r = result;

        Assert.True(title.Width * title.Height > 0.06 * W * H);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_ADifferenceFarFromTheBaseText_IsNotTakenAlong()
    {
        // 새 글 곁이라도 받는 쪽 글에서 먼(글자 조각 크기 × 2.5 넘게) 차이는 조각에 안 넣음: 글 모양이어도 받는 쪽 그대로
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        Glyphs(b, new Rect(440, 410, 240, 240), seed: 2);                          // 새 글이 오른쪽으로 120px 더 놓임
        var far = new Rect(684, 500, 50, 12);                                      // 받는 쪽 글에서 120px쯤 — 새 글 바로 곁(조각 끝에 걸침)
        Slab(b, far, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, ToneText));
        Assert.Equal(0, Differ(result, a, far));
    }

    [Fact]
    public void Piece_AHugeDifferenceRunningOutOfSightFromTheTextsPlace_KeepsThePlaceAsItWas()
    {
        // 글 자리에 붙은 넓은 차이(톤이 바뀐 면 — 조각 한도보다 큼)가 볼 창 밖까지 뻗음: 어디까지인지 못 보니 그 자리는 통째로 둠
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(562, 380, 438, 320), Scalar.All(95), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.Far, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_WhereTheEditionsDifferBySpecksAllOver_HasNoCleanCut()
    {
        // 두 판이 잔 점으로 온통 다름(다른 스캔·다른 망점): 점 하나하나는 부스러기라도 띠에 많이 걸리면 깨끗한 자를 선이 없음
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        for (int y = 6; y + 3 < H; y += 12)
            for (int x = 6; x + 3 < W; x += 12)
                Cv2.Rectangle(b, new Rect(x, y, 3, 3), Scalar.All(200), -1);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.NoCleanCut, site.Piece);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }


    // ── 5판: 규칙이 그만두려는 조각은 검열 감지기로 다시 봄 (감지기는 대역) ──

    /// <summary>감지기 대역: 정해 둔 네모를 검열로 칠한 마스크를 돌려주고 불린 수를 셈 (네모가 없으면 빈 마스크 — 검열을 못 찾음)</summary>
    private sealed class FakeCensor(params Rect[] marks)
    {
        public int Calls { get; private set; }

        public Func<Mat?> Of(Mat page) => () =>
        {
            Calls++;
            var m = new Mat(page.Size(), MatType.CV_8UC1, Scalar.All(0));
            foreach (var r in marks) Cv2.Rectangle(m, r, Scalar.All(255), -1);
            return m;
        };
    }

    /// <summary>번역본의 검정(≤ 40)이 받는 쪽이 검지 않던 자리(> 60)에 그대로 옮겨진 픽셀 수 (area 안에서)</summary>
    internal static int CopiedBlack(Mat result, Mat a, Mat b, Rect area)
    {
        int n = 0;
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
                if (result.At<byte>(y, x) <= 40 && b.At<byte>(y, x) <= 40 && a.At<byte>(y, x) > 60) n++;
        return n;
    }

    [Fact]
    public void Second_ABareShortStrokeByTheTextsPlace_WithNoCensorFound_IsTaken()
    {
        // 번역본 글의 흰 테 없는 굵고 짧은 곧은 획(탁점 꼴)이 받는 쪽 글 둘레 띠에 닿음: 규칙만으로는 막대로 보고 그만두지만 감지기가 검열을 못 찾으면 글로 보고 가져옴 (실제 1권 42쪽 'ダ')
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        Cv2.Line(b, new Point(ink.X + 20, ink.Bottom + 12), new Point(ink.X + 62, ink.Bottom + 18), Scalar.All(0), 15);
        var stroke = new Rect(ink.X + 5, ink.Bottom + 2, 80, 30);
        var none = new FakeCensor();

        var (before, r0) = TryPiece(a, b, ToneText, textMask: mask.Clone());
        r0.Dispose();
        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: none.Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, before.Piece);                       // (감지기 없이는 막대로 보고 그만둠)
        Assert.Equal(PieceMark.Bar, before.Mark);
        Assert.False(before.Second);
        Assert.Equal(OverlayOutcome.MovedAsPiece, site.Outcome);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.True(site.Second);
        Assert.Equal(1, none.Calls);
        Assert.Equal(0, Differ(result, b, stroke));                                // 획도 옴
        Assert.Equal(0, Differ(result, b, ToneText));                              // 글도 옴
    }

    [Fact]
    public void Second_ARealBarBesideTheText_FoundByTheDetector_IsCutOut_EvenInTheRingAroundTheText()
    {
        // 그림 위의 검은 막대가 받는 쪽 글 둘레 띠까지 들어옴(글 획과는 안 겹침): 규칙만으로는 그만두지만 감지기가 막대를 찾으면 막대만(띠 안의 끝까지) 도려내고 글은 가져옴
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var bar = new Rect(ink.Right + 4, 500, 120, 22);
        Slab(b, bar, rim: 0);
        var found = new FakeCensor(bar);

        var (before, r0) = TryPiece(a, b, ToneText, textMask: mask.Clone());
        r0.Dispose();
        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: found.Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, before.Piece);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.True(site.Cut >= bar.Width * bar.Height);
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(bar, 3)));                  // 막대는 안 옴 (글 둘레 띠 안의 끝까지)
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 6, bar.Y, bar.Width - 6, bar.Height)));
        Assert.Equal(0, Differ(result, b, new Rect(ToneText.X, ToneText.Y, ink.Right - ToneText.X - 8, ToneText.Height)));   // 글은 옴
    }

    [Fact]
    public void Second_AStraightFullLongBarTheDetectorMisses_IsStillCutOut()
    {
        // 감지기가 못 본 막대라도 흰 테 없이 꽉 찬 곧은 긴 띠면 막대로 보고 도려냄 (감지기가 막대 둘을 놓친 실제 쪽 — 4권 77쪽)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var bar = new Rect(ink.Right + 4, 500, 120, 22);
        Slab(b, bar, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor().Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, a, new Rect(bar.X + 6, bar.Y, bar.Width - 6, bar.Height)));
        Assert.InRange(CopiedBlack(result, a, b, Grow(bar, 3)), 0, 6);               // (새 글 획 곁 3px는 글로 남김 — 막대 가장자리 몇 px)
    }


    [Fact]
    public void Second_AShortBarBesideABarTheDetectorFound_IsCutOutToo()
    {
        // 나란히 그은 막대 가운데 감지기가 하나만 찾음: 그 곁(40px)의 짧은 막대도 같은 검열로 보고 도려냄 (실제 4권 77쪽 — 55×20 막대를 감지기가 놓침)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var found = new Rect(ink.Right + 4, 470, 120, 22);
        var missed = new Rect(ink.Right + 10, 532, 55, 20);
        Slab(b, found, rim: 0);
        Slab(b, missed, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor(found).Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(found, 3)));
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(missed, 3)));               // 놓친 막대도 안 옴
    }


    [Fact]
    public void Second_AShortBarOnWhiteBesideABarTheDetectorFound_IsCutOutToo()
    {
        // 감지기가 놓친 짧은 막대가 흰 바탕(밝은 살) 위에 있음: 흰 테를 두른 짧은 검은 띠는 규칙만으로는 글로 보지만, 감지 검열 곁의 막대 꼴이면 같은 검열로 보고 도려냄 (실제 4권 77쪽)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var found = new Rect(ink.Right + 4, 470, 120, 22);
        var missed = new Rect(ink.Right + 10, 532, 40, 14);                       // 긴 변 40px (실제 44.9px — 감지기 곁이 아니면 막대로 안 볼 길이)
        foreach (var img in new[] { a, b }) Cv2.Rectangle(img, Grow(missed, 14), Scalar.All(255), -1);
        Slab(b, found, rim: 0);
        Slab(b, missed, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor(found).Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(found, 3)));
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(missed, 3)));               // 흰 바탕 위의 놓친 막대도 안 옴
    }


    [Fact]
    public void Second_AShortBarReachingIntoTheRingAroundTheText_BesideADetectedBar_IsCutOutWhole()
    {
        // 감지기가 놓친 짧은 막대의 끝이 받는 쪽 글 둘레 띠 안으로 들어옴: 띠 밖의 부분만 보면 짧아 막대 꼴이 아니지만 띠 안의 검정을 붙여 재면 막대 — 띠 안의 끝까지 도려냄 (실제 4권 77쪽)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var found = new Rect(ink.Right + 4, 470, 120, 22);
        var missed = new Rect(ink.Right + 1, 532, 50, 20);
        foreach (var img in new[] { a, b }) Cv2.Rectangle(img, new Rect(ink.Right, 518, 70, 48), Scalar.All(255), -1);
        Slab(b, found, rim: 0);
        Slab(b, missed, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor(found).Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, CopiedBlack(result, a, b, Grow(missed, 3)));               // 띠 안의 끝까지 안 옴
    }


    [Fact]
    public void Second_AHatchedBarSeries_TheDetectorFoundOneBar_IsCutOutWhole()
    {
        // 나란히 그은 빗금 막대 가운데 감지기가 첫째 하나만 찾음: 곁의 막대가 그 막대와 나란하면 같은 묶음으로 이어 도려냄 — 감지 곁 밖의 막대, 막대 꼴 잣대에 안 걸리는 짧고 굵은 끝 줄까지 (실제 4권 65쪽)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        int x = ink.Right + 6;
        // 짧은(56px — 틀림없는 막대 꼴 아님) 나란한 막대 넷, 44px 간격. 감지기는 첫째만 찾음 → 셋째·넷째는 감지 곁 밖
        var bars = Enumerable.Range(0, 4).Select(k => (new Point(x, 470 + 44 * k), new Point(x + 52, 450 + 44 * k))).ToArray();
        foreach (var (p, q) in bars) Cv2.Line(b, p, q, Scalar.All(0), 16);
        // 끝 줄: 짧고 굵음 (긴 변 39·짧은 변 16 — 비 2.5 아래라 규칙도 감지 곁 막대 잣대도 글로 봄)
        var last = (new Point(x + 10, 470 + 44 * 4), new Point(x + 32, 462 + 44 * 4));
        Cv2.Line(b, last.Item1, last.Item2, Scalar.All(0), 16);
        var first = new Rect(x - 8, 442, 68, 36);
        var areas = bars.Append(last).Select(t => new Rect(t.Item1.X - 10, t.Item2.Y - 10, 72, 40)).ToArray();

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor(first).Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        foreach (var area in areas) Assert.Equal(0, CopiedBlack(result, a, b, area));   // 묶음의 막대가 하나도 안 옴
    }

    [Fact]
    public void Second_ABarWhoseEndRunsIntoALetter_IsCutOutAlongItsLength()
    {
        // 감지기가 찾은 막대의 끝이 곁의 새 글 획에 붙음: 규칙은 막대째 글로 보지만 감지기가 찾은 막대가 옮겨지니 다시 보고, 막대를 길이 방향으로 이어 끝까지 도려냄
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        int x = ink.Right + 6;
        Cv2.Line(b, new Point(x, 600), new Point(x + 150, 560), Scalar.All(0), 16);   // 막대
        Cv2.Line(b, new Point(x + 154, 520), new Point(x + 154, 640), Scalar.All(0), 6);   // 막대 끝에 붙은 새 글 획 (세로)
        var found = new Rect(x - 6, 568, 120, 40);                                // 감지기는 막대의 앞쪽만 찾음
        var tail = new Rect(x + 132, 552, 18, 26);                               // 막대의 끝 (감지 밖, 글 획 곁)

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor(found).Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.True(site.Second);                                                  // (규칙은 막대를 글 획과 한 덩어리의 글로 봄 — 감지기가 찾은 막대가 옮겨지니 다시 봄)
        Assert.Equal(0, CopiedBlack(result, a, b, found));                         // 막대는 안 옴
        Assert.Equal(0, CopiedBlack(result, a, b, tail));                          // 막대 끝도 안 옴
        Assert.Equal(0, Differ(result, b, new Rect(x + 151, 520, 7, 22)));         // 막대 밖의 글 획은 옴
    }


    [Fact]
    public void Second_ThickWhiteLettersWithoutAnOutline_WithNoCensorFound_AreTaken()
    {
        // 어두운 그림 위의 테 없는 굵은 흰 글자(번역본 효과음)가 받는 쪽 흰 글과 다른 자리(블록 상자 아래쪽)에 있음: 규칙만으로는 새 글 없는 흰 덩어리(흰 막대)로 보지만
        // 감지기가 검열을 못 찾으면 글로 보고 가져옴 (실제 2권 36·38·40쪽)
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(60), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(60), -1);
        Glyphs(a, new Rect(ToneText.X, ToneText.Y, ToneText.Width, 120), seed: 1, ink: 255);
        Glyphs(b, new Rect(ToneText.X, ToneText.Y + 120, ToneText.Width, 120), seed: 2, ink: 255, cell: 60, thickness: 17);
        using var mask = MaskOf(a, ToneText, lightInk: true);

        var (before, r0) = TryPiece(a, b, ToneText, textMask: mask.Clone());
        r0.Dispose();
        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor().Of(a));
        using var _r = result;

        Assert.NotEqual(PieceCheck.Taken, before.Piece);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Grow(ToneText, 6)));
    }

    [Fact]
    public void Second_TheDetectorIsAskedOncePerPage_AndAPieceItFindsNoCensorInStaysAsTheRulesTookIt()
    {
        // 규칙이 옮기는 조각도 감지기에 물음(글 획에 붙어 글로 본 막대를 찾게) — 검열이 없으면 규칙대로. 조각이 여럿이어도 쪽마다 한 번
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        var asked = new FakeCensor();
        var (plain, r1) = TryPiece(a, b, ToneText, censor: asked.Of(a));
        r1.Dispose();
        Assert.Equal(PieceCheck.Taken, plain.Piece);
        Assert.False(plain.Second);
        Assert.Equal(1, asked.Calls);

        using var c = White(); using var d = White();
        var upper = new Rect(300, 200, 120, 240); var lower = new Rect(300, 800, 120, 240);
        foreach (var img in new[] { c, d }) Cv2.Rectangle(img, new Rect(150, 100, 700, 1100), Scalar.All(140), -1);
        Glyphs(c, upper, seed: 1); Glyphs(c, lower, seed: 3);
        Glyphs(d, upper, seed: 2); Glyphs(d, lower, seed: 4);
        using var mu = MaskOf(c, upper); using var ml = MaskOf(c, lower);
        using var mask = new Mat();
        Cv2.BitwiseOr(mu, ml, mask);
        var bu = Cv2.BoundingRect(mu); var bl = Cv2.BoundingRect(ml);
        Slab(d, new Rect(bu.Right + 4, 300, 120, 22), rim: 0);
        Slab(d, new Rect(bl.Right + 4, 900, 120, 22), rim: 0);
        var twice = new FakeCensor();
        using var result = Overlay(c, d, mask, [upper, lower], out var sites, censor: twice.Of(c));

        Assert.All(sites, st => Assert.True(st.Second));
        Assert.Equal(1, twice.Calls);
    }

    [Fact]
    public void Second_ANoteOnlyTheBaseEditionHas_WithNoCensorFound_IsErased()
    {
        // 받는 쪽에만 있는 글(역자 주석·덧붙인 줄): 규칙만으로는 새 글이 없어 그대로 두지만, 감지기가 검열을 못 찾으면 번역본 그대로 가져옴 (사용자 2026-12-11 "전부 번역본에서 가져와서")
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;

        var (before, r0) = TryPiece(a, b, ToneText);
        r0.Dispose();
        var (site, result) = TryPiece(a, b, ToneText, censor: new FakeCensor().Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.NoNewText, before.Piece);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Second_ANoteOnlyTheBaseEditionHas_UnderAThickBlackPatchTheDetectorMisses_DoesNotBringThePatch()
    {
        // 받는 쪽 글 자리 위에 번역본이 칠한 굵은 검은 덩어리(글 둘레 띠 밖으로 안 나옴)를 감지기가 못 봄: 새 글이 없는 자리의 굵은 검은 덩어리는 자국으로 봄 — 검정이 안 옴
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;
        var patch = new Rect(460, 480, 80, 44);
        Slab(b, patch, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText, censor: new FakeCensor().Of(a));
        using var _r = result;

        Assert.Equal(0, CopiedBlack(result, a, b, Grow(patch, 4)));
    }

    [Fact]
    public void Second_ATextWhoseNewTextRunsBeyondTheWindow_GetsAWiderPiece()
    {
        // 번역본의 큰 효과음(이어진 획 하나)이 볼 창(±260px)보다 넓고 조각 넓이 한도보다 큼: 규칙만으로는 창 밖으로 이어진 차이라 그만두지만
        // 감지기로 다시 볼 때는 넓은 창·한도로 자름 (실제 1권 7쪽)
        using var a = White(); using var b = White();
        var tone = new Rect(100, 150, 800, 1150);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1); Glyphs(b, ToneText, seed: 2);
        Point[] tail = [.. Enumerable.Range(0, 20).Select(k => new Point(k % 2 == 0 ? 350 : 650, 300 + k * 40))];
        Cv2.Polylines(b, [tail], false, Scalar.All(0), 9, LineTypes.AntiAlias);

        var (before, r0) = TryPiece(a, b, ToneText);
        r0.Dispose();
        var (site, result) = TryPiece(a, b, ToneText, censor: new FakeCensor().Of(a));
        using var _r = result;

        Assert.NotEqual(PieceCheck.Taken, before.Piece);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, new Rect(340, 290, 320, 800)));          // 글과 효과음이 다 옴
    }

    [Fact]
    public void Second_ACensorTheDetectorFindsOverMuchOfTheBaseText_TakesTheDonorsPieceAsItIs()
    {
        // 감지기가 받는 쪽 글을 넓게 덮는 자리를 검열로 봄(글을 덮은 막대·붓 획 오탐): 도려내면 받는 쪽 글이 많이 남으니 번역본 조각을 그대로 씀
        // (사용자 결정 — 번역 우선, 띠가 와도 됨. 2026-12-16 하루 '안 옮김'으로 바꿨다가 거둠)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var bar = new Rect(ink.Right + 4, 500, 120, 22);                           // (규칙이 먼저 그만두게 하는 막대)
        Slab(b, bar, rim: 0);
        var over = new Rect(ToneText.X - 10, ToneText.Y + 40, ToneText.Width + 20, 160);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask.Clone(), censor: new FakeCensor(over, bar).Of(a));
        using var _r = result;

        Assert.True(site.Second);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, site.Cut);
        Assert.Equal(0, Differ(result, b, Grow(ToneText, 4)));                     // 글 자리는 번역본 그대로 (감지 자리도)
    }


    [Fact]
    public void CoverMarks_FindsADonorOnlyBadgeWithTextInABottomCorner_NotABaseOnlyLogoOrTheTitle()
    {
        // 번역본 표지에만 있는 아래 귀퉁이 연령 표시 마크(글 든 상자)는 메울 자리, 받는 쪽에만 있는 로고·위쪽 제목은 아님 (사용자 "해당 마크는 안가져왔으면")
        using var a = new Mat(1100, 800, MatType.CV_8UC3, new Scalar(200, 160, 120));
        using var b = a.Clone();
        foreach (var img in new[] { a, b }) Cv2.Line(img, new Point(0, 300), new Point(800, 900), new Scalar(60, 60, 60), 9);   // 두 판에 같은 그림 선
        var badge = new Rect(30, 950, 200, 110);
        Cv2.Rectangle(b, badge, Scalar.All(250), -1);
        Glyphs(b, new Rect(50, 970, 160, 70), seed: 3);
        var bracket = new Rect(195, 1072, 30, 6);                                  // 마크 곁의 글 없는 모서리 선
        Cv2.Rectangle(b, bracket, Scalar.All(250), -1);
        var logo = new Rect(660, 980, 80, 80);
        Cv2.Circle(a, new Point(700, 1020), 40, new Scalar(80, 20, 120), -1);
        var title = new Rect(100, 60, 400, 90);
        Glyphs(a, title, seed: 5); Glyphs(b, title, seed: 6);
        using var text = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(text, new Rect(50, 970, 160, 70), Scalar.All(255), -1);
        Cv2.Rectangle(text, title, Scalar.All(255), -1);

        using var marks = EditionOverlay.CoverMarks(a, b, text);

        using (var on = new Mat(marks, badge)) Assert.True(Cv2.CountNonZero(on) >= 0.9 * badge.Width * badge.Height);
        using (var on = new Mat(marks, bracket)) Assert.Equal(bracket.Width * bracket.Height, Cv2.CountNonZero(on));
        using (var on = new Mat(marks, logo)) Assert.Equal(0, Cv2.CountNonZero(on));
        using (var on = new Mat(marks, title)) Assert.Equal(0, Cv2.CountNonZero(on));
    }

    [Fact]
    public void Second_ABaseStrokeLeftUnderTheCutOutCensor_IsMended()
    {
        // 막대의 끝이 받는 쪽 글 획 몇 개를 덮음: 막대는 도려내고(받는 쪽 그대로) 그 밑에 남는 받는 쪽 획은 둘레 그림으로 메움 — 막대도 받는 쪽 글 조각도 안 남음
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, ToneText);
        var ink = Cv2.BoundingRect(mask);
        var bar = new Rect(ink.Right - 14, 500, 130, 22);
        Slab(b, bar, rim: 0);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [ToneText], null, new FakeCensor(bar).Of(a));
        using var result = a.Clone();
        EditionOverlay.Paste(result, b, plan.CopyMask);
        EditionOverlay.Mend(result, plan.Fill);

        Assert.Equal(PieceCheck.Taken, plan.Sites[0].Piece);
        Assert.InRange(Cv2.CountNonZero(plan.Fill), 1, 1500);
        using (var spot = new Mat(result, new Rect(bar.X + 4, bar.Y + 4, bar.Width - 8, bar.Height - 8)))
        using (var dark = new Mat())
        {
            Cv2.Threshold(spot, dark, 60, 255, ThresholdTypes.BinaryInv);
            Assert.Equal(0, Cv2.CountNonZero(dark));                               // 막대도 받는 쪽 획도 안 남음 (톤으로 메움)
        }
    }


    [Fact]
    public void Piece_AThickBlackPatchTheDonorPaintedOverTheTextsPlace_IsNotCopied()
    {
        // 번역본이 받는 쪽 글 자리 안에 굵은 검은 덩어리만 칠하고 글은 없음: 받는 쪽 획과 겹친 곳이 빠져 가는 획처럼 보여도 새 글로 세지 않음 — 감지기 없이는 그 자리를 그대로 둠
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;
        var patch = new Rect(460, 480, 80, 44);
        Slab(b, patch, rim: 0);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.Bar, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void Piece_AFilledHeartInTheNewText_OverTheTextsPlace_ComesAsText()
    {
        // 새 글 곁의 꽉 찬 하트(굵고 볼록한 검은 덩어리)가 받는 쪽 글 자리 안에 있음: 새 글이 따로 있으니 그 글의 일부 — 감지기가 있든 없든 가져옴
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Cv2.Circle(b, new Point(500, 560), 24, Scalar.All(0), -1);

        var (plain, r0) = TryPiece(a, b, ToneText);
        r0.Dispose();
        var asked = new FakeCensor();
        var (site, result) = TryPiece(a, b, ToneText, censor: asked.Of(a));
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, plain.Piece);
        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.False(site.Second);                                                 // (감지기가 검열을 못 찾아 규칙대로)
        Assert.Equal(0, Differ(result, b, Grow(ToneText, 4)));
    }

    [Fact]
    public void Piece_ThatCoversPartOfAMovedBubblesText_DoesNotPullInThatBlocksBox()
    {
        // 톤 위 글 블록의 상자가 옆 풍선의 글 두 줄 가운데 한 줄만 덮음. 풍선은 획으로 옮기는 자리라 그 블록의 상자까지 조각에 넣지 않음
        // (풍선 블록의 상자는 풍선 밖 왼쪽 톤 위의 짧은 검은 덩어리까지 덮음 — 넣었다면 그것이 새 글로 딸려 옴)
        using var a = White(); using var b = White();
        var tone = new Rect(100, 250, 800, 600);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        var col1 = new Rect(390, 410, 60, 240); var col2 = new Rect(520, 410, 60, 240);   // 풍선 안의 두 줄 (사이가 뜸)
        Glyphs(a, col1, seed: 1); Glyphs(b, col1, seed: 2);
        Glyphs(a, col2, seed: 5); Glyphs(b, col2, seed: 6);
        var overTone = new Rect(720, 410, 60, 240);                                // 풍선 밖 톤 위의 글
        Glyphs(a, overTone, seed: 3); Glyphs(b, overTone, seed: 4);
        Slab(b, new Rect(220, 500, 50, 12), rim: 0);                               // 풍선 밖 왼쪽 톤 위의 짧은 검은 덩어리 (주는 쪽만)
        var bubbleBlock = new Rect(200, 410, 380, 240);                            // 풍선의 글 + 왼쪽의 덩어리 자리까지
        var wide = new Rect(510, 410, 270, 240);                                   // 톤 위 글의 블록이 풍선의 둘째 줄까지 덮음
        using var mask = MaskOf(a, col1);
        using (var m2 = MaskOf(a, col2)) Cv2.BitwiseOr(mask, m2, mask);
        using (var m3 = MaskOf(a, overTone)) Cv2.BitwiseOr(mask, m3, mask);

        using var result = Overlay(a, b, mask, [bubbleBlock, wide], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[1].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(300, 300, 600, 500)));          // 풍선의 글도 톤 위의 글도 옴
        Assert.Equal(0, Differ(result, a, new Rect(200, 480, 90, 50)));            // 덩어리는 안 옴
    }

    [Fact]
    public void Piece_AWhiteCloudWithASoftEdgeOverDarkArt_ComesAlong()
    {
        // 어두운 그림 위의 흰 글을 번역본은 흰 구름 + 검은 글로 바꿈. 구름의 가장자리는 회색으로 번짐: 흰 바탕의 곁이니 뭉갠 그림·톤으로 보지 않음
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(100), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(100), -1);
        Glyphs(a, ToneText, seed: 1, ink: 255);
        Glyphs(b, ToneTextTop, seed: 2, ink: 180, thickness: 51);                  // 번진 가장자리 (12px)
        Glyphs(b, ToneTextTop, seed: 2, ink: 255, thickness: 27);
        Glyphs(b, ToneTextTop, seed: 2);
        using var mask = MaskOf(a, ToneText, lightInk: true);

        var (site, result) = TryPiece(a, b, ToneText, textMask: mask);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Piece_AtTheCornerOfThePage_IsStillTaken(bool topLeft)
    {
        // 쪽의 끝에 붙은 글: 볼 창이 쪽의 끝에서 잘려도 그 너머는 없는 것이니 조각을 자를 수 있음
        using var a = White(); using var b = White();
        var tone = topLeft ? new Rect(0, 0, 400, 500) : new Rect(W - 400, H - 500, 400, 500);
        var text = topLeft ? new Rect(0, 0, 120, 240) : new Rect(W - 120, H - 240, 120, 240);
        Cv2.Rectangle(a, tone, Scalar.All(140), -1); Cv2.Rectangle(b, tone, Scalar.All(140), -1);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);

        var (site, result) = TryPiece(a, b, text);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_DoesNotPullInAStayingBlockItDoesNotTouch()
    {
        // 떨어져 있는 옆 블록(막대가 글 자리에 닿아 남는 자리)은 이 조각과 상관없음: 이 글은 가져오고 옆 블록은 그대로
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var other = new Rect(250, 410, 60, 240);
        Glyphs(a, ToneText, seed: 1); Glyphs(b, ToneText, seed: 2);
        Glyphs(a, other, seed: 5); Glyphs(b, other, seed: 6);
        Slab(b, new Rect(296, 500, 110, 22), rim: 0);
        using var mask = MaskOf(a, ToneText);
        using (var m2 = MaskOf(a, other)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [ToneText, other], out var sites);

        Assert.Equal(PieceCheck.Taken, sites[0].Piece);
        Assert.Equal(PieceCheck.MarkOverText, sites[1].Piece);
        Assert.Equal(PieceMark.Bar, sites[1].Mark);
        Assert.Equal(0, Differ(result, b, new Rect(420, 390, 160, 280)));          // 이 글은 옴
        Assert.Equal(0, Differ(result, a, new Rect(230, 390, 180, 280)));          // 옆 블록과 막대 자리는 그대로
    }

    [Fact]
    public void Piece_SmallStrokesOfTheNewTextLyingFarFromTheOldText_AreStillText()
    {
        // 새 글이 받는 쪽 글보다 넓게 놓임: 멀리 놓인 획도 막대만 하지 않으면(작은 조각) 글의 획
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1);
        Glyphs(b, new Rect(440, 410, 200, 240), seed: 2, cell: 20, thickness: 2);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_AWhiteTextBoxLaidOverLineArt_IsBroughtOver_ThoughNoStrokeCouldBeTaken()
    {
        // 번역본이 그림 선이 지나가는 톤 위에 흰 글 상자를 깔고 글을 씀: 흰 면이라 종이 위로 보이지만, 차이가 한 덩어리(상자 + 지워진 선 + 글)라
        // 획으로는 받을 것이 없음(받는 쪽 먹의 대부분이 글 밖) → 그림 조각째 가져옴
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        for (int k = 0; k < 24; k++)                                               // 두 판에 같은 그림 선 (상자 자리를 가로지름)
        {
            var from = new Point(380, 390 + k * 12); var to = new Point(620, 400 + k * 12);
            Cv2.Line(a, from, to, Scalar.All(30), 2, LineTypes.AntiAlias); Cv2.Line(b, from, to, Scalar.All(30), 2, LineTypes.AntiAlias);
        }
        Glyphs(a, ToneText, seed: 1);
        var box = new Rect(415, 385, 170, 290);                                    // 받는 쪽 글보다 넉넉한 상자 (새 글이 상자를 채움)
        Cv2.Rectangle(b, box, Scalar.All(255), -1);
        Cv2.Rectangle(b, box, Scalar.All(0), 3);
        Glyphs(b, new Rect(425, 395, 150, 270), seed: 2);
        using var inkOnly = White();
        Glyphs(inkOnly, ToneText, seed: 1);
        using var mask = MaskOf(inkOnly, ToneText);

        using var result = Overlay(a, b, mask, [ToneText], out var sites);

        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    // ── 조각의 떠돌이 먹: 번역본의 글·바탕·효과음 자리 밖에서 새로 어두워진 먹은 받는 쪽 그대로 ──

    private static readonly Rect StrayLine = new(626, 505, 48, 40);             // 새 글 곁의 가는 사선이 드는 네모 (조각에 딸려 듦)
    private static readonly Rect SfxAt = new(624, 440, 90, 60);                 // 새 글 곁의 굵은 획 묶음 (효과음 흉내)

    /// <summary>새 글 곁(조각 띠 안)에 번역본만 가는 사선을 그음 (검열선 흉내 — 규칙은 가는 줄을 글로 봄)</summary>
    private static void ThinLine(Mat donor) =>
        Cv2.Line(donor, new Point(StrayLine.Left + 2, StrayLine.Top + 2), new Point(StrayLine.Right - 3, StrayLine.Bottom - 3), Scalar.All(0), 3, LineTypes.AntiAlias);

    /// <summary>새 글 곁에 번역본만 흰 테 두른 굵은 획 묶음을 그림 (효과음 흉내)</summary>
    private static void SoundEffect(Mat donor)
    {
        Glyphs(donor, SfxAt, seed: 9, ink: 255, thickness: 16);
        Glyphs(donor, SfxAt, seed: 9, thickness: 10);
    }

    /// <summary>번역본 글 자리 흉내: 새 글만 그린 판의 감지 마스크 (곁의 다른 먹은 글로 안 잡음)</summary>
    private static Mat WideTextZone()
    {
        using var ink = White();
        Glyphs(ink, WideText, seed: 2);
        return MaskOf(ink, WideText);
    }

    /// <summary>쪽 크기 판에 네모들을 칠함</summary>
    private static Mat Boxes(params Rect[] boxes)
    {
        var m = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        foreach (var r in boxes) Cv2.Rectangle(m, r, Scalar.All(255), -1);
        return m;
    }

    /// <summary>글 한 자리를 번역본 글·효과음 자리와 함께 옮겨 봄</summary>
    /// <returns>계획과 얹은 그림 (둘 다 받는 쪽이 치움)</returns>
    private static (OverlayPlan Plan, Mat Result) TryWithZones(Mat a, Mat b, Rect text, Func<Mat?>? textZone, Func<Mat?>? sfxZone = null)
    {
        using var mask = MaskOf(a, text);
        var plan = EditionOverlay.PlanFor(a, b, mask, [text], textZone: textZone, sfxZone: sfxZone);
        var result = a.Clone();
        EditionOverlay.Paste(result, b, plan.CopyMask);
        EditionOverlay.Mend(result, plan.Fill);
        return (plan, result);
    }

    [Fact]
    public void Piece_AThinDarkLine_WithoutTheTranslatedTextsPlace_ComesAlongAsBefore()
    {
        // 번역본 글 자리를 모르면 전과 같음: 가는 사선은 새 글로 보고 가져옴
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, site.Outcome);
        Assert.True(Differ(a, b, StrayLine) > 50);                                 // (번역본에 실제로 사선이 있음)
        Assert.Equal(0, Differ(result, b, StrayLine));
    }

    [Fact]
    public void Piece_AThinDarkLineOutsideTheTranslatedTextsPlace_StaysAsTheBase()
    {
        // 번역본만 새 글 곁에 가는 사선(검열선)을 그음: 번역본 글 자리 밖의 새 먹이니 받는 쪽 그대로 두고 새 글은 가져옴
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, StrayLine));                             // 사선 자리는 받는 쪽 그대로
        Assert.Equal(0, Differ(result, a, Grow(StrayLine, 3), by: 30));            // 옅게 번진 가장자리까지
        Assert.Equal(0, Differ(result, b, NewTextArea));                           // 새 글은 옴 (받는 쪽 글 자리보다 넓게 놓인 획까지)
        Assert.True(Cv2.CountNonZero(plan.Stray) > 0);
    }

    [Fact]
    public void Piece_StrayInk_DoesNotChangeWhatIsDecidedForTheSite()
    {
        // 떠돌이 먹은 얹을 때만 빠짐: 자리의 결과·도려낸 수는 번역본 글 자리를 알든 모르든 같음
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);
        using var mask = MaskOf(a, ToneText);

        using var before = EditionOverlay.PlanFor(a, b, mask, [ToneText]);
        using var after = EditionOverlay.PlanFor(a, b, mask, [ToneText], textZone: WideTextZone);

        Assert.Equal(before.Sites, after.Sites);
        Assert.Equal(0, Cv2.CountNonZero(before.Stray));
    }

    [Fact]
    public void Piece_DarkInkInsideTheTranslatedTextsPlace_ComesAlong()
    {
        // 같은 사선이라도 번역본 글 자리 안이면 글로 보고 가져옴
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);
        Mat Zone()
        {
            var zone = WideTextZone();
            Cv2.Rectangle(zone, StrayLine, Scalar.All(255), -1);
            return zone;
        }

        var (plan, result) = TryWithZones(a, b, ToneText, Zone);
        using var _p = plan; using var _r = result;

        Assert.Equal(0, Differ(result, b, StrayLine));
    }

    [Fact]
    public void Piece_TheOutlineOfTheNewTextsWhiteCloud_ComesAlong()
    {
        // 번역본이 받는 쪽 글 곁에 검은 테두리 두른 흰 구름과 새 글을 놓음: 테두리는 번역본 글 자리 밖이어도 새 글 바탕의 테라 같이 가져옴
        var (a, b) = OverTone(donorText: false);
        using var _a = a; using var _b = b;
        var beside = new Rect(566, 410, 120, 240);
        Glyphs(b, beside, seed: 2, thickness: 33);
        Glyphs(b, beside, seed: 2, ink: 255, thickness: 27);
        Glyphs(b, beside, seed: 2);
        Mat Zone()
        {
            using var ink = White();
            Glyphs(ink, beside, seed: 2);
            return MaskOf(ink, beside);
        }

        var (plan, result) = TryWithZones(a, b, ToneText, Zone);
        using var _p = plan; using var _r = result;

        Assert.Equal(PieceCheck.Taken, plan.Sites[0].Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void Piece_ThickInkOutsideTheTextsPlace_IsKeptWhereTheSoundEffectFinderSeesOne()
    {
        // 글 자리 밖의 굵은 획 묶음: 효과음 자리를 물어 그 안이면 통째로 가져옴
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        SoundEffect(b);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(Grow(SfxAt, 6)); }

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone, Sfx);
        using var _p = plan; using var _r = result;

        Assert.Equal(1, asked);
        Assert.True(Differ(a, b, SfxAt) > 500);                                    // (번역본에 실제로 굵은 획이 있음)
        Assert.Equal(0, Differ(result, b, SfxAt));
        Assert.Equal(0, Differ(result, b, NewTextArea));
    }

    [Fact]
    public void Piece_ThickInkOutsideTheTextsPlace_StaysAsTheBaseWhereTheSoundEffectFinderSeesNone()
    {
        // 효과음 자리가 아니라고 하면 굵은 획도 받는 쪽 그대로
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        SoundEffect(b);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(); }

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone, Sfx);
        using var _p = plan; using var _r = result;

        Assert.Equal(1, asked);
        Assert.Equal(0, Differ(result, a, SfxAt));                                 // 굵은 획과 두른 흰 테는 받는 쪽 그대로
        Assert.Equal(0, Differ(result, b, WideText));
    }

    [Fact]
    public void Piece_OnlyThinStrayInk_DoesNotAskTheSoundEffectFinder()
    {
        // 가는 떠돌이 먹만 있으면 효과음 자리를 묻지 않고 받는 쪽 그대로 (효과음 찾기는 느림)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(StrayLine); }

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone, Sfx);
        using var _p = plan; using var _r = result;

        Assert.Equal(0, asked);
        Assert.Equal(0, Differ(result, a, StrayLine));
    }

    [Fact]
    public void Plan_WithNoPieceTaken_NeverAsksForTheZones()
    {
        // 닫힌 풍선의 글은 획으로 옮김: 조각이 없으니 번역본 글·효과음 자리를 안 구함 (감지기를 안 돌림)
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        using var mask = MaskOf(a, BaseText);
        int text = 0, sfx = 0;

        using var plan = EditionOverlay.PlanFor(a, b, mask, [BaseText], textZone: () => { text++; return Boxes(); }, sfxZone: () => { sfx++; return Boxes(); });

        Assert.Equal(OverlayOutcome.Moved, plan.Sites[0].Outcome);
        Assert.Equal(0, text);
        Assert.Equal(0, sfx);
    }


    [Fact]
    public void Plan_TwoPiecesWithStrayInk_AskForTheTranslatedTextsPlaceOnce()
    {
        // 번역본 글 자리는 조각마다 묻지 않고 쪽에서 한 번만 구함 (글자 감지는 느림)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);
        var second = new Rect(240, 330, 90, 90);
        Glyphs(a, second, seed: 3);
        Glyphs(b, second, seed: 4);
        Cv2.Line(b, new Point(second.Right + 12, second.Top + 10), new Point(second.Right + 50, second.Top + 50), Scalar.All(0), 3, LineTypes.AntiAlias);
        using var mask = MaskOf(a, ToneText);
        using (var mask2 = MaskOf(a, second)) Cv2.BitwiseOr(mask, mask2, mask);
        int asked = 0;
        Mat Zone()
        {
            asked++;
            var zone = WideTextZone();
            using var ink = White();
            Glyphs(ink, second, seed: 4);
            using var more = MaskOf(ink, second);
            Cv2.BitwiseOr(zone, more, zone);
            return zone;
        }

        using var plan = EditionOverlay.PlanFor(a, b, mask, [ToneText, second], textZone: Zone);

        Assert.Equal(2, plan.Sites.Count(s => s.Outcome == OverlayOutcome.MovedAsPiece));
        Assert.Equal(1, asked);
        Assert.True(Cv2.CountNonZero(plan.Stray) > 0);
    }

    [Fact]
    public void TextZone_ReachesALittleBeyondTheDetectedStrokes_AndCoversTheLineBoxes()
    {
        // 번역본 글 자리 = 글자 감지 마스크의 곁(획 끝·번진 가장자리)까지 + 글줄 상자
        using var detected = new Mat(100, 100, MatType.CV_8UC1, Scalar.All(0));
        detected.Set<byte>(50, 50, 255);

        using var zone = EditionOverlay.TextZone(detected, [new Rect(5, 5, 10, 8)]);

        Assert.Equal(255, zone.At<byte>(50, 54));                                   // 감지 곁 4px은 글 자리
        Assert.Equal(0, zone.At<byte>(50, 70));                                     // 20px 떨어진 곳은 아님
        Assert.Equal(255, zone.At<byte>(12, 14));                                   // 글줄 상자 안
        Assert.Equal(0, zone.At<byte>(12, 15));                                     // 글줄 상자 밖
    }


    [Fact]
    public void SfxZone_IsTheSoundEffectMasksGrown_NotTheirBoxes()
    {
        // 효과음 자리 = Koharu가 효과음으로 본 글자 마스크를 조금 넓힌 것 — 영역 상자 전체가 아님 (큰 상자는 쪽의 절반을 덮어 그 안의 검열선이 따라옴). 글(라벨 0) 마스크는 안 셈
        const int w = 400, h = 200, gw = 480, gh = 240;                          // 마스크 격자 = 쪽 비율, 긴 변 480
        static float[] Grid(Rect on)
        {
            var g = new float[gw * gh];
            Array.Fill(g, -5f);
            for (int y = on.Top; y < on.Bottom; y++)
                for (int x = on.Left; x < on.Right; x++) g[y * gw + x] = 5f;
            return g;
        }
        var sfx = new Engine.KoharuDetection { LabelId = 1, Box = [0, 0, w, h], Score = 0.9, Mask = new Engine.KoharuMask { Logits = Grid(new Rect(100, 100, 40, 20)), Width = gw, Height = gh } };
        var text = new Engine.KoharuDetection { LabelId = 0, Box = [0, 0, w, h], Score = 0.9, Mask = new Engine.KoharuMask { Logits = Grid(new Rect(300, 40, 40, 20)), Width = gw, Height = gh } };

        using var zone = EditionOverlay.SfxZone(new Engine.KoharuPage(w, h, [sfx, text], false));

        Assert.Equal(new Size(w, h), zone.Size());
        Assert.Equal(255, zone.At<byte>(91, 100));                                  // 효과음 글자 안 (격자 100~140 → 쪽 83~117)
        Assert.Equal(255, zone.At<byte>(91, 121));                                  // 글자 곁 4px
        Assert.Equal(0, zone.At<byte>(91, 160));                                    // 먼 곳
        Assert.Equal(0, zone.At<byte>(41, 266));                                    // 글(라벨 0) 마스크 자리
        Assert.Equal(0, zone.At<byte>(5, 5));                                       // 상자 안이어도 글자 밖
    }


    private static readonly Rect SecondText = new(240, 680, 90, 90);            // 톤 위 둘째 글 (첫 글의 조각과 안 겹침)
    private static readonly Rect SecondSfx = new(SecondText.Right + 8, SecondText.Y + 10, 70, 50);

    /// <summary>톤 위 둘째 글 자리: 받는 쪽 글과 다른 새 글, 곁(조각 띠 안)에 번역본만 흰 테 두른 굵은 획 묶음</summary>
    private static void SecondTextWithSoundEffect(Mat a, Mat b)
    {
        Glyphs(a, SecondText, seed: 3);
        Glyphs(b, SecondText, seed: 4);
        Glyphs(b, SecondSfx, seed: 9, ink: 255, thickness: 16);
        Glyphs(b, SecondSfx, seed: 9, thickness: 10);
    }

    /// <summary>두 글 자리의 받는 쪽 글 마스크</summary>
    private static Mat TwoMasks(Mat a)
    {
        var mask = MaskOf(a, ToneText);
        using (var second = MaskOf(a, SecondText)) Cv2.BitwiseOr(mask, second, mask);
        return mask;
    }

    /// <summary>두 글 자리의 번역본 글 자리</summary>
    private static Mat TwoZones()
    {
        var zone = WideTextZone();
        using var ink = White();
        Glyphs(ink, SecondText, seed: 4);
        using (var second = MaskOf(ink, SecondText)) Cv2.BitwiseOr(zone, second, zone);
        return zone;
    }

    [Fact]
    public void Piece_AThinLineInsideASoundEffectsBox_ComesAlong_WhicheverPieceAskedForIt()
    {
        // 효과음 자리는 쪽에서 한 번 구하면 모든 조각에 씀: 굵은 획 없는 앞 조각의 가는 사선도 그 효과음 상자 안이면 옴 (조각 차례와 상관없음)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        ThinLine(b);
        SecondTextWithSoundEffect(a, b);
        using var mask = TwoMasks(a);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(Grow(SecondSfx, 6), Grow(StrayLine, 4)); }

        using var plan = EditionOverlay.PlanFor(a, b, mask, [ToneText, SecondText], textZone: TwoZones, sfxZone: Sfx);
        using var result = a.Clone();
        EditionOverlay.Paste(result, b, plan.CopyMask);

        Assert.Equal(1, asked);
        Assert.Equal(2, plan.Sites.Count(s => s.Outcome == OverlayOutcome.MovedAsPiece));
        Assert.Equal(0, Differ(result, b, StrayLine));                             // 앞 조각의 사선도 효과음 상자 안이라 옴
        Assert.Equal(0, Differ(result, b, SecondSfx));
    }

    [Fact]
    public void Piece_TwoPiecesWithThickInk_AskForTheSoundEffectsOnce()
    {
        // 굵은 떠돌이 먹이 조각 둘에 있어도 효과음 자리는 쪽에서 한 번만 물음 (효과음 찾기는 쪽당 수십 초)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        SoundEffect(b);
        SecondTextWithSoundEffect(a, b);
        using var mask = TwoMasks(a);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(); }

        using var plan = EditionOverlay.PlanFor(a, b, mask, [ToneText, SecondText], textZone: TwoZones, sfxZone: Sfx);

        Assert.Equal(2, plan.Sites.Count(s => s.Outcome == OverlayOutcome.MovedAsPiece));
        Assert.Equal(1, asked);
    }

    [Fact]
    public void Piece_StrayInkRunningOutOfTheReceiversTextPlace_LeavesThatPlaceAsTheDonors()
    {
        // 받는 쪽 글 자리 안에서 밖으로 이어진 사선: 밖의 떠돌이만 받는 쪽 그대로, 글 자리 안은 한 픽셀도 안 깎음 (받는 쪽 글이 드러나지 않게)
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Cv2.Line(b, new Point(ToneText.Right - 40, ToneText.Y + 190), new Point(ToneText.Right + 40, ToneText.Y + 230), Scalar.All(0), 3, LineTypes.AntiAlias);
        Mat Zone()
        {
            using var ink = White();
            Glyphs(ink, ToneText, seed: 2);
            return MaskOf(ink, ToneText);
        }
        using var place = MaskOf(a, ToneText);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(15, 15))) Cv2.Dilate(place, place, k);

        var (plan, result) = TryWithZones(a, b, ToneText, Zone);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.True(Cv2.CountNonZero(plan.Stray) > 0);                             // (밖의 사선은 떠돌이로 뺌)
        using var differ = new Mat();
        Cv2.Absdiff(result, b, differ);
        Cv2.Threshold(differ, differ, 60, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(differ, place, differ);
        Assert.Equal(0, Cv2.CountNonZero(differ));                                 // 받는 쪽 글 자리 안은 번역본 그대로
    }


    [Fact]
    public void Piece_ALongThickLineOutsideTheTextsPlace_IsTakenOutWithoutAskingTheSoundEffectFinder()
    {
        // 글 자리 밖의 곧고 굵은 긴 줄(굵은 검열선): 효과음 글자 꼴이 아니라 효과음 자리를 묻지 않고 받는 쪽 그대로 (효과음 찾기는 쪽당 수십 초)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        var line = new Rect(626, 505, 90, 70);
        Cv2.Line(b, new Point(line.Left + 4, line.Top + 4), new Point(line.Right - 5, line.Bottom - 5), Scalar.All(0), 8, LineTypes.AntiAlias);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(); }

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone, Sfx);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.True(Differ(a, b, line) > 500);                                     // (번역본에 실제로 굵은 줄이 있음)
        Assert.Equal(0, asked);
        Assert.Equal(0, Differ(result, a, line));                                  // 줄 자리는 받는 쪽 그대로
    }

    [Fact]
    public void Piece_ThinCurvyStrayInk_DoesNotAskTheSoundEffectFinder()
    {
        // 가는 굽은 획(테두리·잔선)은 길어도 굵은 덩어리가 아니라 효과음 자리를 안 물음
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        Cv2.Ellipse(b, new Point(664, 542), new Size(40, 34), 0, 0, 300, Scalar.All(0), 2, LineTypes.AntiAlias);
        int asked = 0;
        Mat Sfx() { asked++; return Boxes(); }

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone, Sfx);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.True(Differ(a, b, new Rect(622, 506, 84, 72)) > 500);              // (번역본에 실제로 긴 굽은 획이 있음)
        Assert.Equal(0, asked);
    }

    [Fact]
    public void Piece_ASoftEdgedStrayLine_LeavesNoFaintHalo()
    {
        // 번진 가장자리가 옅은 사선: 진한 속만이 아니라 옅게 번진 둘레까지 받는 쪽 그대로 (옅은 잔상이 안 남게)
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        using var ink = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        Cv2.Line(ink, new Point(StrayLine.Left + 2, StrayLine.Top + 2), new Point(StrayLine.Right - 3, StrayLine.Bottom - 3), Scalar.All(0), 3, LineTypes.AntiAlias);
        Cv2.GaussianBlur(ink, ink, new Size(0, 0), 1.2);
        using (var roi = new Mat(b, Grow(StrayLine, 8)))
        using (var inkRoi = new Mat(ink, Grow(StrayLine, 8)))
        using (var shade = new Mat())
        {
            inkRoi.ConvertTo(shade, MatType.CV_8UC1, 140.0 / 255);
            Cv2.Min(roi, shade, roi);
        }

        var (plan, result) = TryWithZones(a, b, ToneText, WideTextZone);
        using var _p = plan; using var _r = result;

        Assert.True(Differ(a, b, Grow(StrayLine, 4), by: 10) > 300);               // (번진 둘레가 실제로 있음)
        Assert.Equal(0, Differ(result, a, Grow(StrayLine, 4), by: 10));
    }

    // ── 번역본이 다시 그린 풍선: 원고 풍선과 모양·자리가 다르면 두 풍선 자리는 번역본 그대로 (테두리를 떠돌이로 빼면 글이 원고 풍선 밖으로 걸침) ──

    private static readonly Rect OldBubble = new(380, 380, 240, 320);          // 원고 풍선
    private static readonly Rect NewBubble = new(300, 420, 300, 280);          // 번역본이 다시 그린 풍선 (넓고 왼쪽 아래로 옮김)
    private static readonly Rect OldBubbleText = new(450, 450, 100, 180);      // 원고 글 (세로)
    private static readonly Rect NewBubbleText = new(360, 500, 180, 120);      // 번역본 글 (가로, 새 풍선 가운데)
    private static readonly Rect OldBubbleTop = new(475, 392, 50, 12);         // 원고 풍선 안이고 번역본 풍선 밖인 자리 (번역본은 톤)
    private static readonly Rect FarFromBubbles = new(262, 522, 24, 26);       // 두 풍선의 둘레 띠(8px) 밖 톤 위 (풍선에서 12~25px)

    /// <summary>톤 위의 풍선을 번역본이 다른 모양·자리로 다시 그리고 가로 글을 넣음</summary>
    private static (Mat Base, Mat Donor) RedrawnBubble()
    {
        var a = White(); var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Bubble(a, OldBubble);
        Bubble(b, NewBubble);
        Glyphs(a, OldBubbleText, seed: 1);
        Glyphs(b, NewBubbleText, seed: 2, cell: 40);
        return (a, b);
    }

    /// <summary>번역본 글 자리 흉내: 번역본 글만 그린 판의 감지 마스크</summary>
    private static Mat NewBubbleTextZone()
    {
        using var ink = White();
        Glyphs(ink, NewBubbleText, seed: 2, cell: 40);
        return MaskOf(ink, NewBubbleText);
    }

    /// <summary>번역본에만 있는 먹(번역본 검정·받는 쪽 밝음) 가운데 결과에 안 온 픽셀 수</summary>
    private static int DonorInkLeftBehind(Mat result, Mat a, Mat b)
    {
        using var donorOnly = new Mat();
        using (var dark = new Mat())
        using (var light = new Mat())
        {
            Cv2.Threshold(b, dark, 60, 255, ThresholdTypes.BinaryInv);
            Cv2.Threshold(a, light, 120, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(dark, light, donorOnly);
        }
        using var off = new Mat();
        Cv2.Absdiff(result, b, off);
        Cv2.Threshold(off, off, 60, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(off, donorOnly, off);
        return Cv2.CountNonZero(off);
    }

    [Fact]
    public void Piece_ABubbleTheTranslationRedrew_ComesWithItsOutline()
    {
        // 번역본이 풍선을 넓혀 다시 그림: 새 테두리를 떠돌이로 빼면 테두리 없는 흰 면에 글이 원고 풍선 밖으로 걸침 — 테두리와 글이 다 옴
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;

        var (plan, result) = TryWithZones(a, b, OldBubbleText, NewBubbleTextZone);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(0, DonorInkLeftBehind(result, a, b));
    }

    [Fact]
    public void Piece_ABubbleTheTranslationRedrew_LeavesNoPieceOfTheOldBubble()
    {
        // 원고 풍선 가운데 번역본 풍선 밖으로 남는 자리는 번역본 그림(톤)으로 — 흰 조각이 새 테두리 밖에 안 남음
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;

        var (plan, result) = TryWithZones(a, b, OldBubbleText, NewBubbleTextZone);
        using var _p = plan; using var _r = result;

        Assert.True(Differ(a, b, OldBubbleTop) == OldBubbleTop.Width * OldBubbleTop.Height);   // (원고는 흰 풍선 안, 번역본은 톤)
        Assert.Equal(0, Differ(result, b, OldBubbleTop));
    }

    [Fact]
    public void Piece_AThinLineRunningAwayFromARedrawnBubble_StaysAsTheBaseOutsideIt()
    {
        // 다시 그린 풍선의 테두리에 붙어 톤 위로 뻗은 가는 사선(검열선): 풍선 둘레를 벗어난 곳은 전처럼 받는 쪽 그대로
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        Cv2.Line(b, new Point(298, 560), new Point(240, 500), Scalar.All(0), 3, LineTypes.AntiAlias);

        var (plan, result) = TryWithZones(a, b, OldBubbleText, NewBubbleTextZone);
        using var _p = plan; using var _r = result;

        Assert.True(Differ(a, b, FarFromBubbles) > 50);                            // (번역본에 실제로 사선이 있음)
        Assert.Equal(0, Differ(result, a, FarFromBubbles));
    }

    // ── 다시 그린 풍선 자리 찾기 (RedrawnBubble): 두 판 다 글을 품은 닫힌 풍선이 있고 모양·자리가 다를 때만 ──

    private static readonly Rect StripText = new(440, 480, 120, 120);          // 흰 띠·같은 풍선 안의 번역본 글
    private static readonly Rect NarrowText = new(490, 440, 20, 200);          // 큰 풍선 안의 좁은 세로 글 (블록 상자 × 12 < 풍선)

    /// <summary>다시 그린 풍선 자리를 쪽 크기로 구함</summary>
    private static Mat? RedrawnZone(Mat a, Mat b, Rect text, Func<Mat> donorText)
    {
        using var mask = MaskOf(a, text);
        using var zone = donorText();
        if (EditionOverlay.RedrawnBubble(a, b, mask, zone, text, new Rect(0, 0, W, H)) is not { } found) return null;
        var full = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        using (found.Zone)
        using (var slot = new Mat(full, found.Win))
            found.Zone.CopyTo(slot);
        return full;
    }

    /// <summary>번역본 글만 그린 판의 감지 마스크</summary>
    private static Func<Mat> ZoneOfText(Rect text, int cell = 40) => () =>
    {
        using var ink = White();
        Glyphs(ink, text, seed: 2, cell: cell);
        return MaskOf(ink, text);
    };

    /// <summary>판의 검은 픽셀(테두리·글) 가운데 자리 밖의 수</summary>
    private static int DarkOutside(Mat img, Mat zone)
    {
        using var dark = new Mat();
        Cv2.Threshold(img, dark, 60, 255, ThresholdTypes.BinaryInv);
        using var off = new Mat();
        Cv2.BitwiseNot(zone, off);
        Cv2.BitwiseAnd(dark, off, dark);
        return Cv2.CountNonZero(dark);
    }

    [Fact]
    public void RedrawnBubble_CoversBothBubblesAndTheirOutlines()
    {
        // 두 풍선의 안쪽과 테두리가 다 들고, 풍선에서 먼 톤은 안 듦
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;

        using var zone = RedrawnZone(a, b, OldBubbleText, NewBubbleTextZone);

        Assert.NotNull(zone);
        Assert.Equal(0, DarkOutside(a, zone!));
        Assert.Equal(0, DarkOutside(b, zone!));
        using var far = new Mat(zone!, FarFromBubbles);
        Assert.Equal(0, Cv2.CountNonZero(far));
    }

    [Fact]
    public void RedrawnBubble_TheSameBubbleInBoth_IsNone()
    {
        // 풍선은 그대로 두고 글만 바꾼 번역본: 다시 그린 것이 아님 (떠돌이는 전처럼 뺌)
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Bubble(a, OldBubble); Bubble(b, OldBubble);
        Glyphs(a, OldBubbleText, seed: 1);
        Glyphs(b, StripText, seed: 2, cell: 40);

        using var zone = RedrawnZone(a, b, OldBubbleText, ZoneOfText(StripText));

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_AWhiteStripRunningOutOfTheWindow_IsNone()
    {
        // 톤 사이의 흰 띠(칸 사이) 위의 글: 번역본이 띠를 넓혔어도 볼 창 끝까지 이어진 면은 풍선이 아님
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        // 쪽 전체가 톤이라 띠는 볼록한 네모 그대로 창 밖까지 이어짐 (넓이·볼록함으로는 안 걸림)
        Cv2.Rectangle(a, new Rect(0, 0, W, H), Scalar.All(140), -1); Cv2.Rectangle(b, new Rect(0, 0, W, H), Scalar.All(140), -1);
        Cv2.Rectangle(a, new Rect(440, 50, 120, 1300), Scalar.All(255), -1);
        Cv2.Rectangle(b, new Rect(420, 50, 160, 1300), Scalar.All(255), -1);
        Cv2.Rectangle(a, new Rect(440, 50, 120, 1300), Scalar.All(0), 5);              // 검은 테두리 (테두리 거름은 통과)
        Cv2.Rectangle(b, new Rect(420, 50, 160, 1300), Scalar.All(0), 5);
        Glyphs(a, OldBubbleText, seed: 1);
        Glyphs(b, StripText, seed: 2, cell: 40);

        using var zone = RedrawnZone(a, b, OldBubbleText, ZoneOfText(StripText));

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_AWhiteAreaWithLinesInside_IsNone()
    {
        // 번역본의 흰 면 안에 글 아닌 선(그림·검열선)이 많으면 풍선이 아님
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        for (int k = 0; k < 8; k++)
        {
            Cv2.Line(b, new Point(360 + 25 * k, 465), new Point(380 + 25 * k, 485), Scalar.All(0), 4, LineTypes.AntiAlias);
            Cv2.Line(b, new Point(360 + 25 * k, 640), new Point(380 + 25 * k, 660), Scalar.All(0), 4, LineTypes.AntiAlias);
        }

        using var zone = RedrawnZone(a, b, OldBubbleText, NewBubbleTextZone);

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_ABubbleMuchWiderThanItsTextBlock_IsNone()
    {
        // 좁은 글 블록에 견줘 너무 넓은 면(블록 상자 × 12 넘게)은 안 봄 — 받는 쪽 닫힌 풍선 판정과 같은 한도
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Bubble(a, OldBubble);
        Bubble(b, NewBubble);
        Glyphs(a, NarrowText, seed: 1, cell: 20);
        Glyphs(b, NewBubbleText, seed: 2, cell: 40);

        using var zone = RedrawnZone(a, b, NarrowText, NewBubbleTextZone);

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_ABubbleWhoseOutlineHasANarrowGap_IsStillFound()
    {
        // 번역본 풍선 테두리의 가는 틈이 쪽 여백으로 이어져도 목을 끊고 풍선으로 봄
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(ToneAt.X, 555, 310 - ToneAt.X, 6), Scalar.All(255), -1);

        using var zone = RedrawnZone(a, b, OldBubbleText, NewBubbleTextZone);

        Assert.NotNull(zone);
    }

    [Fact]
    public void RedrawnBubble_AnotherBubbleNearby_IsNotPartOfIt()
    {
        // 곁의 다른 풍선(두 판에 같은 풍선, 글만 다름)은 다시 그린 풍선 자리에 안 듦 — 번역본 풍선은 원고 풍선 안의 번역본 글로만 고름
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        var other = new Rect(640, 320, 150, 110);
        var otherText = new Rect(675, 345, 80, 60);
        Bubble(a, other); Bubble(b, other);
        Glyphs(a, otherText, seed: 3, cell: 20);
        Glyphs(b, otherText, seed: 4, cell: 20);
        Mat Zone()
        {
            using var ink = White();
            Glyphs(ink, NewBubbleText, seed: 2, cell: 40);
            Glyphs(ink, otherText, seed: 4, cell: 20);
            using var both = new Mat();
            Cv2.Threshold(ink, both, 127, 255, ThresholdTypes.BinaryInv);
            var mask = new Mat();
            using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7))) Cv2.Dilate(both, mask, k);
            return mask;
        }

        using var zone = RedrawnZone(a, b, OldBubbleText, Zone);

        Assert.NotNull(zone);
        using var at = new Mat(zone!, Grow(other, 4));
        Assert.Equal(0, Cv2.CountNonZero(at));
    }

    [Fact]
    public void Piece_ABarInsideARedrawnBubble_StaysAsTheBase()
    {
        // 다시 그린 풍선 자리라도 막대 꼴 검정은 번진 둘레까지 받는 쪽 그대로 (톤과 이어져 떠돌이 덩어리로는 막대 꼴이 아니어도)
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        var bar = new Rect(450, 392, 100, 20);
        using (var ink = White())
        {
            Cv2.Rectangle(ink, bar, Scalar.All(0), -1);
            Cv2.GaussianBlur(ink, ink, new Size(0, 0), 1.2);
            Cv2.Min(b, ink, b);
        }

        var (plan, result) = TryWithZones(a, b, OldBubbleText, NewBubbleTextZone);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, Grow(bar, 3), by: 10));
    }

    [Fact]
    public void Piece_ACensorDetectionInsideARedrawnBubble_StaysAsTheBase()
    {
        // 다시 그린 풍선 자리라도 검열 감지기가 찾은 자리는 전처럼 (도려낸 옛 풍선 조각을 안 풂)
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, OldBubbleText);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [OldBubbleText], censor: () => Boxes(OldBubbleTop), textZone: NewBubbleTextZone);
        using var result = a.Clone();
        EditionOverlay.Paste(result, b, plan.CopyMask);
        EditionOverlay.Mend(result, plan.Fill);

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, OldBubbleTop));
    }

    [Fact]
    public void RedrawnBubble_ASmallBubbleDrawnAFewPixelsWider_IsNone()
    {
        // 같은 작은 풍선을 번역본이 몇 px 크게(테두리 굵기·스캔 차) 그림: 넓이 차는 커도 경계가 몇 px만 달라 다시 그린 것이 아님
        var small = new Rect(440, 450, 120, 110);
        var text = new Rect(470, 475, 60, 60);
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Bubble(a, small);
        Bubble(b, Grow(small, 5));
        Glyphs(a, text, seed: 1, cell: 20);
        Glyphs(b, text, seed: 2, cell: 30);                                      // 다른 칸 짜임 (글이 바뀜)

        using var zone = RedrawnZone(a, b, text, ZoneOfText(text, cell: 30));

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_AJaggedWhiteArea_IsNone()
    {
        // 칸 사이·몸 사이의 들쭉날쭉한 흰 면(볼록하지 않음)은 글을 품고 닫혀 있어도 풍선이 아님 — 번역본 흰 면이 달라도 안 건드림
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        // 흰 면에 검은 테두리를 두름 (테두리 거름은 통과 — 볼록함으로만 가름)
        void Cross(Mat img, bool extra)
        {
            using var m = new Mat(img.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.Rectangle(m, new Rect(440, 330, 120, 440), Scalar.All(255), -1);
            Cv2.Rectangle(m, new Rect(260, 500, 480, 110), Scalar.All(255), -1);
            if (extra) Cv2.Rectangle(m, new Rect(560, 610, 140, 120), Scalar.All(255), -1);
            img.SetTo(Scalar.All(255), m);
            Cv2.FindContours(m, out Point[][] cs, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            Cv2.DrawContours(img, cs, -1, Scalar.All(0), 5);
        }
        Cross(a, false);
        Cross(b, true);
        Glyphs(a, OldBubbleText, seed: 1);
        Glyphs(b, OldBubbleText, seed: 2, cell: 40);

        using var zone = RedrawnZone(a, b, OldBubbleText, ZoneOfText(OldBubbleText));

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_AWhiteAreaWithoutADarkOutline_IsNone()
    {
        // 테두리 없는 흰 면(셔츠·하늘 같은 그림의 흰 자리)은 글을 품어도 풍선이 아님 — 두 판의 흰 면 모양이 달라도 안 건드림
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Bubble(a, OldBubble, line: 255);
        Bubble(b, NewBubble, line: 255);
        Glyphs(a, OldBubbleText, seed: 1);
        Glyphs(b, NewBubbleText, seed: 2, cell: 40);

        using var zone = RedrawnZone(a, b, OldBubbleText, NewBubbleTextZone);

        Assert.Null(zone);
    }

    [Fact]
    public void RedrawnBubble_TheSameTextInBoth_IsNone()
    {
        // 두 판에 같은 글(옮기지 않는 글)이면 풍선 모양이 달라도 다시 그린 풍선으로 안 봄
        var a = White(); var b = White();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var shared = new Rect(420, 470, 140, 160);                              // 두 풍선 안쪽에 다 드는 자리
        Bubble(a, OldBubble);
        Bubble(b, NewBubble);
        Glyphs(a, shared, seed: 2, cell: 40);
        Glyphs(b, shared, seed: 2, cell: 40);

        using var zone = RedrawnZone(a, b, shared, ZoneOfText(shared));

        Assert.Null(zone);
    }

    // ── 쪽 귀퉁이 글 상자를 번역본이 좁게 다시 그림: 번역본 글이 쪽 끝에 닿거나 곁에 작은 흰 조각이 있어도 번역본 상자를 찾음 ──

    private static readonly Rect CornerBox = new(0, 0, 170, 330);              // 원고 글 상자 (쪽 왼쪽 위 귀퉁이 — 오른쪽·아래에만 테두리)
    private static readonly Rect CornerNewBox = new(0, 0, 110, 275);           // 번역본이 좁게 다시 그린 상자
    private static readonly Rect CornerText = new(125, 60, 35, 210);           // 원고 글 (번역본에서는 상자 밖 톤 자리)
    private static readonly Rect CornerSpeck = new(10, 290, 60, 34);           // 원고 상자 안·번역본 상자 밖의 작은 흰 조각 (테두리 없음)
    private static readonly Rect EdgeCaption = new(0, 380, 70, 30);            // 두 상자 밖 쪽 끝의 다른 번역본 글

    /// <summary>톤 위 쪽 귀퉁이에 원고 상자와 번역본 상자를 그리고 원고 글을 씀 (번역본 글은 따로)</summary>
    private static (Mat Base, Mat Donor) CornerBoxes()
    {
        var a = White(); var b = White();
        foreach (var (img, box) in new[] { (a, CornerBox), (b, CornerNewBox) })
        {
            Cv2.Rectangle(img, new Rect(0, 0, 600, 700), Scalar.All(140), -1);
            Cv2.Rectangle(img, box, Scalar.All(255), -1);
            Cv2.Line(img, new Point(box.Right, 0), new Point(box.Right, box.Bottom), Scalar.All(0), 5);
            Cv2.Line(img, new Point(0, box.Bottom), new Point(box.Right, box.Bottom), Scalar.All(0), 5);
        }
        Glyphs(a, CornerText, seed: 1);
        return (a, b);
    }

    /// <summary>번역본 글: 쪽 왼쪽 끝에 붙은 속 빈 굵은 글자 다섯 (줄 사이 흰 틈만 쪽 끝에 닿고, 글자 속은 따로 떨어진 흰 조각)</summary>
    private static void EdgeLines(Mat img)
    {
        for (int k = 0; k < 5; k++)
        {
            Cv2.Rectangle(img, new Rect(0, 20 + 50 * k, 80, 30), Scalar.All(0), -1);
            Cv2.Rectangle(img, new Rect(12, 28 + 50 * k, 56, 14), Scalar.All(255), -1);
        }
    }

    /// <summary>번역본 글만 그린 판의 감지 마스크</summary>
    private static Func<Mat> ZoneOf(Action<Mat> draw) => () =>
    {
        using var ink = White();
        draw(ink);
        return MaskOf(ink, new Rect(0, 0, W, H));
    };

    [Fact]
    public void RedrawnBubble_ABoxWhoseTranslatedTextTouchesThePageEdge_IsFound()
    {
        // 번역본 글이 쪽 끝에 닿아 흰 면이 글자 자리마다 홈으로 패여도(쪽 밖은 종이가 아닌 것으로 침) 번역본 상자로 봄 — 두 상자와 테두리가 다 듦
        var (a, b) = CornerBoxes();
        using var _a = a; using var _b = b;
        EdgeLines(b);

        using var zone = RedrawnZone(a, b, CornerText, ZoneOf(EdgeLines));

        Assert.NotNull(zone);
        Assert.Equal(0, DarkOutside(b, zone!));
        // 원고 상자와 테두리 (풍선을 찾을 때 여는 단계가 네모 귀를 둥글게 깎아 테두리 귀의 바깥 모서리는 뺌)
        foreach (var strip in new[] { new Rect(0, 0, CornerBox.Right + 3, CornerBox.Bottom), new Rect(0, 0, CornerBox.Right, CornerBox.Bottom + 3) })
        {
            using var at = new Mat(zone!, strip);
            Assert.Equal(strip.Width * strip.Height, Cv2.CountNonZero(at));
        }
    }

    /// <summary>쪽(W×H)을 돌릴 때 상자가 가는 자리</summary>
    private static Rect Turn(Rect r, RotateFlags turn) => turn switch
    {
        RotateFlags.Rotate90Clockwise => new Rect(H - r.Bottom, r.X, r.Height, r.Width),
        RotateFlags.Rotate180 => new Rect(W - r.Right, H - r.Bottom, r.Width, r.Height),
        _ => new Rect(r.Y, W - r.Right, r.Height, r.Width),
    };

    [Theory]
    [InlineData(RotateFlags.Rotate90Clockwise)]                              // 위 끝
    [InlineData(RotateFlags.Rotate180)]                                      // 오른쪽 끝
    [InlineData(RotateFlags.Rotate90Counterclockwise)]                       // 아래 끝
    public void RedrawnBubble_ABoxWhoseTranslatedTextTouchesAnyPageEdge_IsFound(RotateFlags turn)
    {
        // 쪽의 다른 끝에 닿은 번역본 글도 같음 — 왼쪽 위 귀퉁이 장면을 돌려 봄
        var (a0, b0) = CornerBoxes();
        using var _a0 = a0; using var _b0 = b0;
        EdgeLines(b0);
        using var zone0 = ZoneOf(EdgeLines)();
        using var a = new Mat(); using var b = new Mat(); using var donorText = new Mat();
        Cv2.Rotate(a0, a, turn); Cv2.Rotate(b0, b, turn); Cv2.Rotate(zone0, donorText, turn);
        var text = Turn(CornerText, turn);
        using var mask = MaskOf(a, text);

        var found = EditionOverlay.RedrawnBubble(a, b, mask, donorText, text, new Rect(0, 0, a.Width, a.Height));

        Assert.NotNull(found);
        found!.Value.Zone.Dispose();
    }

    [Fact]
    public void RedrawnBubble_ABoxWithASmallWhiteSpeckNearby_IsStillFound()
    {
        // 원고 상자 안에 든 번역본의 작은 흰 조각(글 한 점을 품음, 테두리 없음)이 테두리 몫을 깎아도 번역본 상자 하나로 다시 재 찾음
        var (a, b) = CornerBoxes();
        using var _a = a; using var _b = b;
        static void Draw(Mat img)
        {
            Glyphs(img, new Rect(15, 30, 60, 210), seed: 2, cell: 30);
            Cv2.Line(img, new Point(25, 300), new Point(50, 312), Scalar.All(0), 3);
        }
        Cv2.Rectangle(b, CornerSpeck, Scalar.All(255), -1);
        Draw(b);

        using var zone = RedrawnZone(a, b, CornerText, ZoneOf(Draw));

        Assert.NotNull(zone);
    }

    [Fact]
    public void RedrawnBubble_AnotherTranslatedTextAtThePageEdge_IsNotPartOfIt()
    {
        // 상자 밖에서 쪽 끝에 닿은 다른 번역본 글(쪽 번호·덧말)은 번역본 상자에 안 넣음 — 흰 면의 볼록 껍질 안의 글만
        var (a, b) = CornerBoxes();
        using var _a = a; using var _b = b;
        static void Draw(Mat img)
        {
            EdgeLines(img);
            Cv2.Rectangle(img, EdgeCaption, Scalar.All(0), -1);
        }
        Draw(b);

        using var zone = RedrawnZone(a, b, CornerText, ZoneOf(Draw));

        Assert.NotNull(zone);
        using var at = new Mat(zone!, EdgeCaption);
        Assert.Equal(0, Cv2.CountNonZero(at));
    }

    [Fact]
    public void RedrawnBubble_ABoxWhoseTranslatedTextTouchesOnlyItsOutline_StaysAsBefore()
    {
        // 글이 쪽 끝이 아니라 제 테두리에 닿아 패인 번역본 상자는 다시 재지 않음 (쪽 끝 글만 메움 — 전에 정해지던 자리를 넓혀 바꾸지 않음)
        var (a, b) = CornerBoxes();
        using var _a = a; using var _b = b;
        static void Draw(Mat img)
        {
            for (int k = 0; k < 5; k++) Cv2.Rectangle(img, new Rect(30, 20 + 50 * k, 80, 30), Scalar.All(0), -1);
        }
        Draw(b);

        using var zone = RedrawnZone(a, b, CornerText, ZoneOf(Draw));

        Assert.Null(zone);
    }

    /// <summary>덩어리 번호 그림: 상자마다 번호를 칠함 (뒤 상자가 앞을 덮음)</summary>
    private static Mat Labels(params (int Id, Rect Box)[] parts)
    {
        var labels = new Mat(200, 200, MatType.CV_32SC1, Scalar.All(0));
        foreach (var (id, box) in parts)
            using (var at = new Mat(labels, box)) at.SetTo(Scalar.All(id));
        return labels;
    }

    [Fact]
    public void OneBody_ASmallPieceBesideTheBody_KeepsTheBody()
    {
        // 곁의 딴 조각이 1할 미만(가장 큰 덩어리 10,000 · 딴 조각 800 — 몫 0.93)이면 가장 큰 덩어리 하나
        using var labels = Labels((1, new Rect(10, 10, 100, 100)), (2, new Rect(150, 10, 40, 20)));

        Assert.Equal(new[] { 1 }, EditionOverlay.OneBody(labels, [1, 2]));
    }

    [Fact]
    public void OneBody_ALargerPieceBesideTheBody_IsEmpty()
    {
        // 곁의 딴 조각이 1할을 넘으면(10,000 · 1,500 — 몫 0.87) 조각난 흰 면 — 빈 것
        using var labels = Labels((1, new Rect(10, 10, 100, 100)), (2, new Rect(150, 10, 30, 50)));

        Assert.Empty(EditionOverlay.OneBody(labels, [1, 2]));
    }

    [Fact]
    public void OneBody_PiecesInsideTheBodyHull_CountAsTheBody()
    {
        // 가장 큰 덩어리의 볼록 껍질 안에 든 조각(글자 속 같은 구멍 — 'ㄷ' 꼴 덩어리의 안 1,800)은 몸으로 셈 — 껍질 밖 작은 조각(400)만 딴 조각
        using var labels = Labels((1, new Rect(10, 10, 100, 100)), (0, new Rect(40, 40, 70, 40)), (2, new Rect(45, 45, 60, 30)), (3, new Rect(150, 150, 20, 20)));

        Assert.Equal(new[] { 1 }, EditionOverlay.OneBody(labels, [1, 2, 3]));
    }

    [Fact]
    public void OneBody_APieceMostlyOutsideTheBodyHull_IsNotTheBody()
    {
        // 껍질에 일부만 걸친 조각(1,500 가운데 1/3만 'ㄷ' 꼴 덩어리의 껍질 안)은 딴 조각 — 몸 7,200 · 몫 0.83이라 빈 것
        using var labels = Labels((1, new Rect(10, 10, 100, 100)), (0, new Rect(40, 40, 70, 40)), (2, new Rect(90, 50, 60, 25)));

        Assert.Empty(EditionOverlay.OneBody(labels, [1, 2]));
    }

    [Fact]
    public void RedrawnBubble_TranslatedTextInSeveralWhitePieces_IsNone()
    {
        // 번역본 흰 면이 비슷한 크기의 조각으로 갈림(흰 속을 둔 효과음 글자 등): 가장 큰 조각(곧은 막대) 하나로 다시 재 풍선으로 보지 않음
        var (a, b) = CornerBoxes();
        using var _a = a; using var _b = b;
        Cv2.Rectangle(b, new Rect(0, 0, 600, 700), Scalar.All(140), -1);
        using var white = new Mat(b.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(white, new Rect(10, 15, 40, 150), Scalar.All(255), -1);    // 곧은 막대 (가장 큼)
        Cv2.Rectangle(white, new Rect(60, 15, 20, 120), Scalar.All(255), -1);    // 'ㄴ' 꼴 둘
        Cv2.Rectangle(white, new Rect(60, 115, 60, 20), Scalar.All(255), -1);
        Cv2.Rectangle(white, new Rect(10, 180, 20, 120), Scalar.All(255), -1);
        Cv2.Rectangle(white, new Rect(10, 280, 110, 20), Scalar.All(255), -1);
        b.SetTo(Scalar.All(255), white);
        Cv2.FindContours(white, out Point[][] cs, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        Cv2.DrawContours(b, cs, -1, Scalar.All(0), 4);                           // 흰 속을 두른 검은 테 (글자 획)

        using var zone = RedrawnZone(a, b, CornerText, () => MaskOf(b, new Rect(0, 0, 125, 310)));

        Assert.Null(zone);
    }

    [Fact]
    public void Piece_ABlackBoxInsideARedrawnBubble_StaysAsTheBase()
    {
        // 다시 그린 풍선 자리라도 길쭉하지 않은 검정 상자(검열 상자)는 번진 둘레까지 받는 쪽 그대로
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        var box = new Rect(480, 388, 40, 28);
        using (var ink = White())
        {
            Cv2.Rectangle(ink, box, Scalar.All(0), -1);
            Cv2.GaussianBlur(ink, ink, new Size(0, 0), 1.2);
            Cv2.Min(b, ink, b);
        }

        var (plan, result) = TryWithZones(a, b, OldBubbleText, NewBubbleTextZone);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, Grow(box, 3), by: 10));
    }

    [Fact]
    public void Piece_ANotchedBarInsideARedrawnBubble_StaysAsTheBase()
    {
        // 가장자리가 이 빠진 막대(채움 0.8 — 검정 상자 꼴보다 덜 참)도 막대 꼴이면 받는 쪽 그대로
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        var bar = new Rect(460, 386, 100, 28);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        for (int k = 0; k < 6; k++)
        {
            Cv2.Rectangle(b, new Rect(bar.X + 4 + 16 * k, bar.Y, 7, 8), Scalar.All(140), -1);
            Cv2.Rectangle(b, new Rect(bar.X + 4 + 16 * k, bar.Bottom - 8, 7, 8), Scalar.All(140), -1);
        }

        var (plan, result) = TryWithZones(a, b, OldBubbleText, NewBubbleTextZone);
        using var _p = plan; using var _r = result;

        Assert.Equal(OverlayOutcome.MovedAsPiece, plan.Sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, bar));
    }

    [Fact]
    public void RedrawnIn_GathersTheBubblesOfEveryBlockInThePiece()
    {
        // 조각의 주인 블록(톤 위의 글)에는 풍선이 없어도, 조각에 든 다른 블록의 다시 그린 풍선 자리를 모음 (그 블록이 남의 조각에 들어 옮겨진 경우)
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        var toneText = new Rect(220, 720, 120, 60);
        Glyphs(a, toneText, seed: 5, cell: 20);
        Glyphs(b, toneText, seed: 6, cell: 20);
        using var mask = MaskOf(a, OldBubbleText);
        using (var more = MaskOf(a, toneText)) Cv2.BitwiseOr(mask, more, mask);
        using var zone = NewBubbleTextZone();
        var page = new Rect(0, 0, W, H);
        using var piece = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        var found = new Dictionary<int, (Mat Zone, Rect Win)?>();
        try
        {
            using var got = EditionOverlay.RedrawnIn(a, b, mask, zone, [toneText, OldBubbleText], piece, page, page, found);

            Assert.NotNull(got);
            Assert.Equal(DarkIn(b, toneText), DarkOutside(b, got!));
        }
        finally { foreach (var f in found.Values) f?.Zone.Dispose(); }
    }

    [Fact]
    public void RedrawnIn_SkipsBlocksOutsideThePiece()
    {
        // 조각에 안 든 블록의 풍선은 안 모음
        var (a, b) = RedrawnBubble();
        using var _a = a; using var _b = b;
        using var mask = MaskOf(a, OldBubbleText);
        using var zone = NewBubbleTextZone();
        var page = new Rect(0, 0, W, H);
        using var piece = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(piece, new Rect(0, 1000, W, 400), Scalar.All(255), -1);
        var found = new Dictionary<int, (Mat Zone, Rect Win)?>();
        try
        {
            using var got = EditionOverlay.RedrawnIn(a, b, mask, zone, [OldBubbleText], piece, page, page, found);

            Assert.Null(got);
        }
        finally { foreach (var f in found.Values) f?.Zone.Dispose(); }
    }

    /// <summary>판의 검은 픽셀 가운데 상자 안의 수</summary>
    private static int DarkIn(Mat img, Rect box)
    {
        using var roi = new Mat(img, box);
        using var dark = new Mat();
        Cv2.Threshold(roi, dark, 60, 255, ThresholdTypes.BinaryInv);
        return Cv2.CountNonZero(dark);
    }


    // ── 검은 말풍선의 흰 글: 글 둘레 띠가 풍선 밖 흰 테로 넘어가도 닫힌 검은 풍선이면 통째로 바꿈 ──

    private static readonly Rect DarkBubbleAt = new(400, 400, 90, 100);
    private static readonly Rect DarkBubbleText = new(400, 405, 90, 90);      // 풍선에 꽉 참 — 굵은 획이 풍선 끝까지 옴
    private static readonly Rect DarkBubbleBlock = new(370, 370, 150, 160);   // 감지 블록 상자는 풍선보다 넓음 — 상자 안 글 둘레 3~10px 띠가 흰 테·톤으로 넘어감

    /// <summary>톤 위에 흰 테(6px) 두른 작은 검은 말풍선과 그 안의 굵은 흰 글 (seed가 다르면 다른 글 — 칸 짜임은 같아 새 획이 옛 획 자리에 겹침)</summary>
    private static Mat DarkBubblePage(int seed)
    {
        var img = White();
        Cv2.Rectangle(img, new Rect(250, 250, 400, 400), Scalar.All(140), -1);
        Cv2.Rectangle(img, Grow(DarkBubbleAt, 6), Scalar.All(255), -1);
        Cv2.Rectangle(img, DarkBubbleAt, Scalar.All(0), -1);
        Glyphs(img, DarkBubbleText, seed, ink: 255, cell: 30, thickness: 6);
        return img;
    }

    /// <summary>검은 말풍선 흰 글의 감지 마스크 흉내: 흰 획 둘레의 검은 면까지 넓게 덮음 (풍선 밖 흰 테는 안 잡음)</summary>
    private static Mat DarkBubbleMask(int seed)
    {
        using var ink = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Glyphs(ink, DarkBubbleText, seed, ink: 255, cell: 30, thickness: 6);
        var mask = MaskOf(ink, DarkBubbleText, lightInk: true);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(11, 11))) Cv2.Dilate(mask, mask, k);
        return mask;
    }


    /// <summary>번역본의 풍선 바깥 톤을 옅게 (다른 스캔 — 둘레가 온통 차이라 조각을 자를 선이 없어 검은 풍선 다시 보기까지 옴)</summary>
    private static void LighterToneAround(Mat b, Rect? tone = null)
    {
        using var toneB = new Mat(b, tone ?? new Rect(250, 250, 400, 400));
        using var lighter = new Mat();
        Cv2.InRange(toneB, Scalar.All(130), Scalar.All(150), lighter);
        toneB.SetTo(Scalar.All(175), lighter);
    }

    [Fact]
    public void DarkBubble_SmallWithWhiteText_TheTextBecomesTheDonors()
    {
        // 작은 검은 말풍선 속 흰 글: 글이 풍선에 꽉 차 둘레 띠가 풍선 밖으로 넘어가도 닫힌 검은 풍선이라 안쪽을 통째로 번역본 것으로
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        using var mask = DarkBubbleMask(1);

        using var result = Overlay(a, b, mask, [DarkBubbleBlock], out var sites);

        Assert.True(Differ(a, b, DarkBubbleText) > 500);                          // (두 판의 흰 글이 실제로 다름)
        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.True(sites[0].Closed);
        Assert.Equal(0, Differ(result, b, DarkBubbleAt));                         // 풍선 안은 번역본 글
        Assert.Equal(0, Differ(result, a, new Rect(0, 0, W, 380)));               // 풍선 밖은 그대로
    }

    [Fact]
    public void DarkBubble_WithTheSameTextInBothEditions_StaysAsItWas()
    {
        // 두 판의 흰 글이 같은 검은 말풍선은 그대로 (번역본 둘레 톤만 옅어 다시 보기까지 옴)
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(1);
        LighterToneAround(b);
        using var mask = DarkBubbleMask(1);

        using var result = Overlay(a, b, mask, [DarkBubbleBlock], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, new Rect(0, 0, W, H)));
    }


    [Fact]
    public void DarkBubbleOf_TakesAClosedBlackShape_NotABlackAreaRunningPastTheWindow()
    {
        // 같은 흰 글: 닫힌 검은 풍선 안이면 그 풍선, 볼 창 밖까지 이어진 검은 면(검은 칸 바탕·머리칼)이면 아님 — 창에 잘린 네모를 풍선으로 가져가지 않게
        using var bubble = DarkBubblePage(1);
        using var area = DarkBubblePage(1);
        Cv2.Rectangle(area, new Rect(0, DarkBubbleAt.Y, W, H - DarkBubbleAt.Y), Scalar.All(0), -1);
        Glyphs(area, DarkBubbleText, 1, ink: 255, cell: 30, thickness: 6);
        using var ink = new Mat();
        using (var at = new Mat(bubble, DarkBubbleText)) Cv2.Threshold(at, ink, 127, 255, ThresholdTypes.Binary);

        using var inside = EditionOverlay.DarkBubbleOf(bubble, bubble, ink, DarkBubbleText, out var box);
        using var none = EditionOverlay.DarkBubbleOf(area, area, ink, DarkBubbleText, out _);

        Assert.NotNull(inside);
        Assert.Equal(DarkBubbleAt, box);
        Assert.Null(none);
    }


    [Fact]
    public void DarkBubbleOf_OnDottedTone_DoesNotLookAtEachDotOnItsOwn()
    {
        // 망점 톤 위의 글: 창 안의 검은 점 수천 개를 하나씩 창 크기로 그려 닫으면 자리마다 몇 초 — 흰 글을 품을 수 없는 덩어리는 먼저 거름
        using var a = White();
        for (int y = 300; y < 700; y += 5)
            for (int x = 300; x < 700; x += 5)
                Cv2.Circle(a, new Point(x, y), 1, Scalar.All(0), -1);
        var r = new Rect(450, 450, 100, 100);
        using var ink = new Mat();
        using (var at = new Mat(a, r)) Cv2.Threshold(at, ink, 127, 255, ThresholdTypes.Binary);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        using var none = EditionOverlay.DarkBubbleOf(a, a, ink, r, out _);

        Assert.Null(none);
        Assert.True(clock.ElapsedMilliseconds < 1500, $"{clock.ElapsedMilliseconds} ms");
    }


    [Fact]
    public void DarkBubbleOf_TheInsideOfARoundBubble_IsTheBubbleItself()
    {
        // 둥근 검은 풍선: 메우고 닫은 안쪽이 풍선 꼴 그대로 — 상자만 잘라 닫아도 닫기가 상자 끝 쪽 풍선 밖을 안 메움
        using var a = White();
        var c = new Point(500, 500);
        var axes = new Size(70, 50);
        Cv2.Ellipse(a, c, axes, 0, 0, 360, Scalar.All(0), -1);
        var r = new Rect(460, 480, 80, 40);
        Glyphs(a, r, 1, ink: 255, cell: 20, thickness: 4);
        using var ink = new Mat();
        using (var at = new Mat(a, r)) Cv2.Threshold(at, ink, 127, 255, ThresholdTypes.Binary);
        using var round = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        Cv2.Ellipse(round, c, axes, 0, 0, 360, Scalar.All(255), -1);
        using (var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3))) Cv2.Dilate(round, round, k3);

        using var inside = EditionOverlay.DarkBubbleOf(a, a, ink, r, out var box);

        Assert.NotNull(inside);
        using var roundHere = new Mat(round, box);
        using var outside = new Mat();
        Cv2.BitwiseNot(roundHere, outside);
        Cv2.BitwiseAnd(outside, inside!, outside);
        Assert.Equal(0, Cv2.CountNonZero(outside));
    }


    [Fact]
    public void DarkBubble_TextTheDetectorGaveNoBoxFor_IsStillTaken()
    {
        // 검은 풍선의 흰 글은 감지기가 마스크만 내고 블록 상자는 안 내기 일쑤 (풍선 곁 흰 하트까지 한 묶음): 마스크로 더한 블록도 닫힌 검은 풍선으로 봄
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        LighterToneAround(b);
        var heart = new Point(DarkBubbleAt.Right + 22, DarkBubbleAt.Y + 60);
        Cv2.Circle(a, heart, 9, Scalar.All(255), -1);
        Cv2.Circle(b, heart, 9, Scalar.All(255), -1);
        using var mask = DarkBubbleMask(1);
        Cv2.Circle(mask, heart, 12, Scalar.All(255), -1);

        using var result = Overlay(a, b, mask, [], out var sites);

        var site = Assert.Single(sites);
        Assert.Equal(OverlayOutcome.Moved, site.Outcome);
        Assert.Equal(0, Differ(result, b, DarkBubbleAt));
    }


    [Fact]
    public void DarkBubble_WhiteInkBesideIt_ThatOnlyTheBaseHas_DoesNotStopIt()
    {
        // 블록 상자·글 마스크가 풍선 곁 흰 하트까지 덮었는데 번역본에는 그 하트가 없음: 풍선 다시 보기는 풍선 안의 흰 획만 글로 셈 — 곁의 하트 때문에 반쯤 옮김으로 안 봄 (하트는 받는 쪽 그대로)
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        LighterToneAround(b);
        var heart = new Point(DarkBubbleAt.Right + 19, DarkBubbleAt.Y + 50);
        Cv2.Circle(a, heart, 13, Scalar.All(255), -1);
        using var mask = DarkBubbleMask(1);
        Cv2.Circle(mask, heart, 16, Scalar.All(255), -1);

        using var result = Overlay(a, b, mask, [DarkBubbleBlock], out var sites);

        Assert.True(Differ(a, b, new Rect(heart.X - 6, heart.Y - 6, 12, 12)) > 100);   // (번역본에는 하트가 없음)
        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, DarkBubbleAt));                         // 풍선 안은 번역본 글
        Assert.Equal(0, Differ(result, a, new Rect(heart.X - 12, heart.Y - 12, 25, 25)));   // 곁의 하트는 받는 쪽 그대로
    }


    /// <summary>검은 풍선 시험의 넓은 톤 칸 (풍선 둘·긴 풍선이 들어감)</summary>
    private static readonly Rect DarkTone = new(250, 250, 450, 400);

    [Fact]
    public void DarkBubble_TwoInOneBlock_AreBothTaken()
    {
        // 감지기가 붙은 검은 풍선 둘을 한 블록으로 묶음: 둘 다 번역본 글로 — 하나만 바꾸고 옮겼다고 치면 남은 풍선이 원문인 채 번역으로도 안 넘어감
        var bubA = new Rect(400, 400, 90, 100);
        var bubB = new Rect(520, 400, 90, 100);
        var txtA = new Rect(400, 405, 90, 90);
        var txtB = new Rect(520, 405, 90, 90);
        Mat Page(int seed)
        {
            var img = White();
            Cv2.Rectangle(img, DarkTone, Scalar.All(140), -1);
            foreach (var r in new[] { bubA, bubB }) Cv2.Rectangle(img, Grow(r, 6), Scalar.All(255), -1);
            foreach (var r in new[] { bubA, bubB }) Cv2.Rectangle(img, r, Scalar.All(0), -1);
            Glyphs(img, txtA, seed, ink: 255, cell: 30, thickness: 6);
            Glyphs(img, txtB, seed + 100, ink: 255, cell: 30, thickness: 6);
            return img;
        }
        using var a = Page(1);
        using var b = Page(2);
        LighterToneAround(b, DarkTone);
        using var glyphs = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Glyphs(glyphs, txtA, 1, ink: 255, cell: 30, thickness: 6);
        Glyphs(glyphs, txtB, 101, ink: 255, cell: 30, thickness: 6);
        using var mask = MaskOf(glyphs, new Rect(txtA.X, txtA.Y, txtB.Right - txtA.X, txtA.Height), lightInk: true);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(11, 11))) Cv2.Dilate(mask, mask, k);

        using var result = Overlay(a, b, mask, [new Rect(370, 370, 270, 160)], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, bubA));
        Assert.Equal(0, Differ(result, b, bubB));
    }

    [Fact]
    public void DarkBubble_SplitByAWhiteStroke_IsTakenWhole()
    {
        // 흰 획이 가로질러 둘로 갈린 검은 풍선: 두 덩어리를 한 풍선으로 봐 위아래 글을 다 번역본 것으로
        var bub = new Rect(400, 400, 120, 110);
        var top = new Rect(400, 405, 120, 30);
        var bottom = new Rect(400, 470, 120, 30);
        Mat Page(int seed)
        {
            var img = White();
            Cv2.Rectangle(img, DarkTone, Scalar.All(140), -1);
            Cv2.Rectangle(img, Grow(bub, 6), Scalar.All(255), -1);
            Cv2.Rectangle(img, bub, Scalar.All(0), -1);
            Cv2.Line(img, new Point(bub.X - 2, 452), new Point(bub.Right + 2, 452), Scalar.All(255), 6);
            Glyphs(img, top, seed, ink: 255, cell: 30, thickness: 6);
            Glyphs(img, bottom, seed + 100, ink: 255, cell: 30, thickness: 6);
            return img;
        }
        using var a = Page(1);
        using var b = Page(2);
        LighterToneAround(b, DarkTone);
        using var mask = MaskOf(a, bub, lightInk: true);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(11, 11))) Cv2.Dilate(mask, mask, k);
        using (var inBubble = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0)))
        {
            Cv2.Rectangle(inBubble, Grow(bub, 2), Scalar.All(255), -1);
            Cv2.BitwiseAnd(mask, inBubble, mask);
        }

        using var result = Overlay(a, b, mask, [new Rect(370, 370, 180, 170)], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, top));
        Assert.Equal(0, Differ(result, b, bottom));
    }

    [Fact]
    public void DarkArt_TheDetectorMistookForText_IsNotTaken_WhenTheTranslatedEditionMosaickedIt()
    {
        // 흰 결이 든 검은 그림(머리칼 흉내)을 감지기가 마스크로만 글로 잡음 + 번역본은 그 안을 모자이크로 가림: 검은 풍선으로 보고 모자이크를 무검열 원고에 붙이면 안 됨
        var blob = new Rect(415, 410, 110, 80);
        var center = new Point(blob.X + blob.Width / 2, blob.Y + blob.Height / 2);
        Mat Art()
        {
            var img = White();
            Cv2.Rectangle(img, DarkTone, Scalar.All(140), -1);
            Cv2.Ellipse(img, center, new Size(blob.Width / 2, blob.Height / 2), 0, 0, 360, Scalar.All(20), -1);
            var rnd = new Random(5);
            for (int k = 0; k < 14; k++)
            {
                int x0 = blob.X + 20 + rnd.Next(blob.Width - 40), y0 = blob.Y + 15 + rnd.Next(blob.Height - 30);
                Cv2.Line(img, new Point(x0, y0), new Point(x0 + rnd.Next(-15, 15), y0 + rnd.Next(-10, 10)), Scalar.All(255), 2, LineTypes.AntiAlias);
            }
            return img;
        }
        using var a = Art();
        using var b = Art();
        LighterToneAround(b, DarkTone);
        using (var inside = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0)))
        using (var roi = new Mat(b, blob))
        using (var small = new Mat())
        using (var big = new Mat())
        {
            Cv2.Ellipse(inside, center, new Size(blob.Width / 2 - 6, blob.Height / 2 - 6), 0, 0, 360, Scalar.All(255), -1);
            Cv2.Resize(roi, small, new Size(blob.Width / 8, blob.Height / 8), 0, 0, InterpolationFlags.Area);
            Cv2.Resize(small, big, blob.Size, 0, 0, InterpolationFlags.Nearest);
            using var inRoi = new Mat(inside, blob);
            big.CopyTo(roi, inRoi);
        }
        using var mask = MaskOf(a, new Rect(435, 425, 70, 50), lightInk: true);

        using var result = Overlay(a, b, mask, [], out _);

        Assert.True(Differ(a, b, blob) > 300);                                    // (번역본에 모자이크가 실제로 있음)
        Assert.Equal(0, Differ(result, a, blob));
    }


    [Fact]
    public void DarkBubble_ThatTheTranslatedEditionRepaintedGrey_IsNotTaken()
    {
        // 번역본은 같은 자리 풍선을 회색으로 칠하고 흰 글을 씀(덧칠·다시 칠함): 검은 풍선 안쪽을 통째로 옮기면 원고 풍선이 회색이 됨 — 그대로 둠
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        LighterToneAround(b);
        using (var inside = new Mat(b, DarkBubbleAt))
        using (var body = new Mat())
        {
            Cv2.InRange(inside, Scalar.All(0), Scalar.All(60), body);
            inside.SetTo(Scalar.All(110), body);
        }
        using var mask = DarkBubbleMask(1);

        using var result = Overlay(a, b, mask, [DarkBubbleBlock], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, DarkBubbleAt));
    }

    [Fact]
    public void DarkBubble_WithTheSameText_AndAMarkOnlyTheTranslatedEditionHas_StaysAsItWas()
    {
        // 두 판의 흰 글이 같고 번역본에만 풍선 안 글 아래 흰 줄이 있음: 글이 안 바뀐 풍선은 옮기지 않음 — 흰 줄을 원고에 붙이면 안 됨
        var bub = new Rect(400, 400, 120, 130);
        var text = new Rect(410, 410, 90, 60);
        Mat Page()
        {
            var img = White();
            Cv2.Rectangle(img, DarkTone, Scalar.All(140), -1);
            Cv2.Rectangle(img, Grow(bub, 6), Scalar.All(255), -1);
            Cv2.Rectangle(img, bub, Scalar.All(0), -1);
            Glyphs(img, text, 1, ink: 255, cell: 30, thickness: 6);
            return img;
        }
        using var a = Page();
        using var b = Page();
        LighterToneAround(b, DarkTone);
        Cv2.Rectangle(b, new Rect(430, 500, 40, 8), Scalar.All(255), -1);
        using var glyphs = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Glyphs(glyphs, text, 1, ink: 255, cell: 30, thickness: 6);
        using var mask = MaskOf(glyphs, text, lightInk: true);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(11, 11))) Cv2.Dilate(mask, mask, k);

        using var result = Overlay(a, b, mask, [new Rect(380, 380, 160, 170)], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, bub));
    }

    [Fact]
    public void DarkBubble_WhereTheTranslatedEditionDrewABarAcrossIt_IsNotLookedAtAgain()
    {
        // 번역본이 검은 풍선을 가로질러 톤 위까지 검은 막대를 그음: 조각 걸음이 검열 자국으로 그만둔 자리는 검은 풍선으로도 다시 안 봄
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        Cv2.Rectangle(b, new Rect(DarkBubbleAt.X - 60, DarkBubbleAt.Y + 40, DarkBubbleAt.Width + 120, 16), Scalar.All(0), -1);
        using var mask = DarkBubbleMask(1);

        using var result = Overlay(a, b, mask, [DarkBubbleBlock], out var sites);

        Assert.Equal(PieceCheck.MarkOverText, sites[0].Piece);                    // (조각 걸음이 막대를 봄)
        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, DarkBubbleAt));
    }

    [Fact]
    public void DarkBubble_WithTranslatedWhiteTextBesideItOnTheTone_IsNotHalfTaken()
    {
        // 블록이 검은 풍선 곁 톤 위의 흰 글까지 덮었고 번역본은 그 자리에 새 흰 글을 씀: 풍선만 바꾸면 곁의 글이 원문인 채 남음 — 블록째 그대로 둠
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        LighterToneAround(b);
        var beside = new Rect(DarkBubbleAt.Right + 14, DarkBubbleAt.Y + 10, 56, 80);
        Glyphs(a, beside, 7, ink: 255, cell: 20, thickness: 4);
        Glyphs(b, beside, 8, ink: 255, cell: 40, thickness: 6);                     // 번역본 글은 다른 칸 짜임 (옛 획과 덜 겹침)
        using var mask = DarkBubbleMask(1);
        using (var more = new Mat(mask, beside)) more.SetTo(Scalar.All(255));        // 감지기 마스크는 곁 글 자리를 덮음

        using var result = Overlay(a, b, mask, [new Rect(370, 370, 200, 160)], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, DarkBubbleAt));
    }


    [Fact]
    public void DarkBubble_BesideDottedToneThatScansDifferently_IsStillTaken()
    {
        // 블록 상자·글 마스크가 풍선 곁 망점 톤까지 덮었고 두 판의 망점 결이 다름(번역본은 점 사이가 흼): 점 하나하나의 차이는 새 흰 글이 아님 — 풍선은 옮김
        using var a = DarkBubblePage(1);
        using var b = DarkBubblePage(2);
        LighterToneAround(b);
        var dots = new Rect(DarkBubbleAt.Right + 10, DarkBubbleAt.Y, 40, 100);
        using (var paperA = new Mat(a, dots)) paperA.SetTo(Scalar.All(255));
        using (var paperB = new Mat(b, dots)) paperB.SetTo(Scalar.All(255));
        for (int y = dots.Y; y < dots.Bottom; y += 4)
            for (int x = dots.X; x < dots.Right; x += 4)
            {
                a.Set(y, x, (byte)0);                                                // 받는 쪽 점
                b.Set(y + 2, x + 2, (byte)0);                                        // 번역본 점은 반 칸 어긋남
            }
        using var mask = DarkBubbleMask(1);
        using (var more = new Mat(mask, dots)) more.SetTo(Scalar.All(255));

        using var result = Overlay(a, b, mask, [new Rect(370, 370, 200, 160)], out var sites);

        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, DarkBubbleAt));
    }


    [Fact]
    public void DarkBubble_ASmallBlackShapeHoldingLittleOfTheBlocksText_DoesNotTakeTheBlock()
    {
        // 블록의 흰 글은 거의 톤 위에 있고 작은 검은 덩어리 하나가 그 글 몇 획만 품음 (번역본은 톤 위 글을 검은 글로 바꿈 — 새 흰 글 없음): 덩어리만 바꾸고 옮겼다고 치면 반쯤 옮김
        var art = new Rect(400, 400, 160, 100);
        var shape = new Rect(410, 410, 40, 40);
        Mat Page(int seed, bool darkOutside)
        {
            var img = White();
            Cv2.Rectangle(img, DarkTone, Scalar.All(140), -1);
            Glyphs(img, art, seed, ink: darkOutside ? 0 : 255, cell: 30, thickness: 6);
            Cv2.Rectangle(img, Grow(shape, 4), Scalar.All(255), -1);
            Cv2.Rectangle(img, shape, Scalar.All(0), -1);
            Glyphs(img, shape, seed + 50, ink: 255, cell: 20, thickness: 6);
            return img;
        }
        using var a = Page(1, darkOutside: false);
        using var b = Page(2, darkOutside: true);
        LighterToneAround(b, DarkTone);
        using var mask = MaskOf(a, art, lightInk: true);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(11, 11))) Cv2.Dilate(mask, mask, k);

        using var result = Overlay(a, b, mask, [Grow(art, 20)], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, shape));
    }


    [Fact]
    public void DarkBubble_SeenAgain_DoesNotLeaveABlockReachingIntoItHalfChanged()
    {
        // 검은 풍선 아래 끝을 넘어 톤 위까지 걸친 곁 블록의 흰 글: 풍선 다시 보기가 그 블록의 풍선 안 획만 가져가면 반쯤 바뀌니 그만둠
        var bub = new Rect(400, 400, 120, 130);
        var text = new Rect(410, 410, 90, 60);
        var beside = new Rect(420, 495, 60, 70);
        Mat Page(int seed)
        {
            var img = White();
            Cv2.Rectangle(img, DarkTone, Scalar.All(140), -1);
            Cv2.Rectangle(img, Grow(bub, 6), Scalar.All(255), -1);
            Cv2.Rectangle(img, bub, Scalar.All(0), -1);
            Glyphs(img, text, seed, ink: 255, cell: 30, thickness: 6);
            Glyphs(img, beside, seed + 10, ink: 255, cell: 20, thickness: 4);
            return img;
        }
        using var a = Page(1);
        using var b = Page(2);
        LighterToneAround(b, DarkTone);
        using var glyphs = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Glyphs(glyphs, text, 1, ink: 255, cell: 30, thickness: 6);
        using var mask = MaskOf(glyphs, text, lightInk: true);
        using (var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(11, 11))) Cv2.Dilate(mask, mask, k);
        using (var more = MaskOf(a, beside, lightInk: true)) Cv2.BitwiseOr(mask, more, mask);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [new Rect(390, 390, 140, 90), beside]);

        // 곁 블록의 바뀐 받는 쪽 흰 획 가운데 옮길 자리에 든 몫이 없거나 거의 다
        using var changed = new Mat();
        Cv2.Absdiff(a, b, changed);
        Cv2.Threshold(changed, changed, 30, 255, ThresholdTypes.Binary);
        using var ink = new Mat();
        Cv2.Threshold(a, ink, 127, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(ink, changed, ink);
        using (var m = new Mat()) { Cv2.Threshold(mask, m, 0, 255, ThresholdTypes.Binary); Cv2.BitwiseAnd(ink, m, ink); }
        using var own = new Mat(ink, beside);
        using var copied = new Mat();
        using (var c = new Mat(plan.CopyMask, beside)) Cv2.BitwiseAnd(own, c, copied);
        double part = Cv2.CountNonZero(copied) / (double)Cv2.CountNonZero(own);
        Assert.True(part < 0.1 || part > 0.9, $"{part:0.00}");
    }

    [Fact]
    public void DarkBubbleOf_ABlackAreaFarBiggerThanAThinBlock_IsArt()
    {
        // 세로로 긴 블록의 흰 글이 블록 상자 열두 배보다 큰 검은 면(칸 바탕·그림) 안: 창 끝에 안 닿아도 풍선으로 안 봄
        using var a = White();
        var r = new Rect(480, 300, 30, 150);
        Cv2.Rectangle(a, new Rect(355, 225, 250, 300), Scalar.All(0), -1);
        Glyphs(a, r, 1, ink: 255, cell: 30, thickness: 6);
        using var ink = new Mat();
        using (var at = new Mat(a, r)) Cv2.Threshold(at, ink, 127, 255, ThresholdTypes.Binary);

        using var none = EditionOverlay.DarkBubbleOf(a, a, ink, r, out _);

        Assert.Null(none);
    }

    [Fact]
    public void Piece_AStrokeJustTouchingTheCutLine_IsTakenWhole_NotCutOff()
    {
        // 새 글의 획 하나가 상자에서 15px쯤 떨어져 자를 선(띠)에 몇 픽셀만 닿음: 띠의 차이 수로는 깨끗해도 획만 한 덩어리는 통째로 삼켜 조각에 넣음
        var (a, b) = OverTone();
        using var _a = a; using var _b = b;
        Cv2.Polylines(b, [new[] { new Point(575, 500), new Point(595, 500), new Point(595, 520) }], false, Scalar.All(0), 2, LineTypes.AntiAlias);

        var (site, result) = TryPiece(a, b, ToneText);
        using var _r = result;

        Assert.Equal(PieceCheck.Taken, site.Piece);
        Assert.Equal(0, Differ(result, b, Everywhere));                            // 그 획도 옴
    }

    [Fact]
    public void Piece_ThatWouldTakeOnlyPartOfAStayingBlocksText_TakesNothing()
    {
        // 옆 블록(두 줄, 사이가 뜸)의 가까운 줄만 조각에 닿음. 옆 블록은 먼 줄에 막대가 닿아 남는 자리:
        // 가까운 줄만 가져가면 옆 블록이 반쯤 바뀌니, 옆 블록을 통째로 넣어 보고 (막대가 따라 들어와 글 자리에 닿아) 둘 다 그대로 둠
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        var mine = new Rect(350, 410, 120, 240);
        var near = new Rect(480, 410, 60, 240); var far = new Rect(580, 410, 60, 240);
        var other = new Rect(480, 410, 160, 240);                                  // 옆 블록 = 두 줄
        Glyphs(a, mine, seed: 1); Glyphs(b, mine, seed: 2);
        Glyphs(a, near, seed: 3); Glyphs(b, near, seed: 4);
        Glyphs(a, far, seed: 5); Glyphs(b, far, seed: 6);
        Slab(b, new Rect(626, 500, 110, 22), rim: 0);
        using var mask = MaskOf(a, mine);
        using (var m2 = MaskOf(a, other)) Cv2.BitwiseOr(mask, m2, mask);

        using var result = Overlay(a, b, mask, [mine, other], out var sites);

        Assert.All(sites, st => Assert.Equal(PieceCheck.MarkOverText, st.Piece));
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    // ── 옮기지 않는 자리 ──

    [Fact]
    public void SameTextInBothEditions_ChangesNothing()
    {
        using var a = White();
        Bubble(a, BubbleAt);
        Glyphs(a, BaseText, seed: 1);
        using var b = a.Clone();
        using var mask = MaskOf(a, BaseText);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [BaseText]);

        Assert.Equal(OverlayOutcome.SameInBoth, plan.Sites[0].Outcome);
        Assert.Null(plan.Sites[0].Piece);                                          // 두 판이 같은 자리는 조각으로도 안 봄
        Assert.Equal(0, Cv2.CountNonZero(plan.CopyMask));
        Assert.Equal(0, plan.Moved);
    }

    [Fact]
    public void DonorBubbleIsEmpty_TheBaseTextStays()
    {
        // 주는 쪽에 글이 없는 풍선: 받는 쪽 글을 지우기만 하지 않음
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [BaseText], out var sites);

        Assert.Equal(OverlayOutcome.NoDonorInk, sites[0].Outcome);
        Assert.Equal(0, Differ(result, a, new Rect(0, 0, W, H)));
    }

    [Fact]
    public void OpenPaper_WhenTheDetectorMissesPartOfTheText_ItIsNotHalfMoved_ItComesWholeAsAPiece()
    {
        // 감지기 마스크가 글의 위쪽 절반만 덮음: 아래 절반의 먹은 '글'이라는 근거가 없어 획으로는 못 받음 → 반쯤 옮기지 않고 그림 조각째 통째로 가져옴
        // (블록 상자 안의 가는 먹이 사라진 것은 받는 쪽 글로 봄 — 지워진 그림 선으로 도려내지 않음)
        using var a = White(); using var b = White();
        var text = new Rect(400, 400, 120, 240);
        Glyphs(a, text, seed: 1); Glyphs(b, text, seed: 2);
        using var mask = MaskOf(a, new Rect(400, 400, 120, 120));

        using var result = Overlay(a, b, mask, [text], out var sites);

        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[0].Outcome);
        Assert.Equal(0, Differ(result, b, new Rect(0, 0, W, H)));
    }

    [Fact]
    public void BlockWithoutInk_IsNotASite()
    {
        using var a = White(); using var b = White();
        Glyphs(b, BaseText, seed: 2);
        using var mask = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));

        using var plan = EditionOverlay.PlanFor(a, b, mask, [BaseText]);

        Assert.Equal(OverlayOutcome.NoInk, plan.Sites[0].Outcome);
        Assert.Null(plan.Sites[0].Piece);                                          // 먹 없는 블록은 조각으로도 안 봄
        Assert.Equal(0, Cv2.CountNonZero(plan.CopyMask));
    }


    // ── 감지기가 블록을 안 만든 글: 글 마스크에만 있는 글은 제 블록을 받음 ──

    [Fact]
    public void ATextOnlyTheMaskCaught_GetsItsOwnBlock_AndIsMoved()
    {
        // 감지기가 글 마스크는 냈는데 블록 상자를 안 냄(상자 안의 세로 대사·떼어 낸 큰 효과음·표지 제목): 그 글은 제 블록을 받아 옮겨짐
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [], out var sites);

        var site = Assert.Single(sites);
        Assert.Equal(OverlayOutcome.MovedAsPiece, site.Outcome);                   // 마스크에만 있는 글은 그림 조각째로만 봄
        Assert.True(site.Box.Contains(new Point(BaseText.X + 10, BaseText.Y + 10)));
        Assert.Equal(0, Differ(result, b, BubbleInside));
    }

    [Fact]
    public void ATextOnlyTheMaskCaught_WithACensorBarBesideIt_IsLeftAsItWas()
    {
        // 블록이 있으면 곁의 막대만 도려내고 가져오지만(Piece_ABarBesideTheNewText_…), 마스크에만 있는 글(그림 위 효과음이 대부분)은 근거가 약하니
        // 조각에 자국이 하나라도 보이면 통째로 둠
        var (a, b) = WideOverTone();
        using var _a = a; using var _b = b;
        Slab(b, Beside, rim: 0);
        using var mask = MaskOf(a, ToneText);

        using var result = Overlay(a, b, mask, [], out var sites);

        var site = Assert.Single(sites);
        Assert.Equal(PieceCheck.MarkOverText, site.Piece);
        Assert.Equal(PieceMark.Bar, site.Mark);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }

    [Fact]
    public void ATextOnlyTheMaskCaught_InAWhiteFaceHoldingABar_IsNotTakenAsABubble()
    {
        // 그림의 흰 면(살) 안의 효과음을 감지기가 마스크로만 잡음. 번역본은 그 면에 새 글과 막대를 둠: 흰 면을 풍선으로 보고 안의 차이를 다 가져오면 막대가 따라옴
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Bubble(a, BubbleAt, fill: 250, line: 60); Bubble(b, BubbleAt, fill: 250, line: 60);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, BaseText, seed: 2);
        var bar = new Rect(440, 680, 120, 22);
        Slab(b, bar, rim: 0);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [], out var sites);

        Assert.NotEqual(OverlayOutcome.Moved, Assert.Single(sites).Outcome);
        Assert.Equal(0, Differ(result, a, Grow(bar, 3)));
    }


    [Fact]
    public void ATextOnlyTheMaskCaught_TheSameInBothEditions_IsReportedSameInBoth()
    {
        // 마스크에만 있는 글이 두 판에 같음(안 옮긴 효과음): 조각을 볼 것 없이 두 판에 같은 글로 알림
        using var a = White(); using var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, ToneText, seed: 1); Glyphs(b, ToneText, seed: 1);
        Cv2.Rectangle(b, new Rect(250, 700, 60, 30), Scalar.All(0), -1);           // 쪽의 다른 곳은 다름
        using var mask = MaskOf(a, ToneText);

        using var result = Overlay(a, b, mask, [], out var sites);

        Assert.Equal(OverlayOutcome.SameInBoth, Assert.Single(sites).Outcome);
        Assert.Equal(0, Differ(result, a, Everywhere));
    }


    [Fact]
    public void ATextOnlyTheMaskCaught_WithAThinLineTheTranslatedEditionErased_IsMoved_AndTheLineStays()
    {
        // 마스크에만 있는 글 바로 아래의 가는 그림 선을 번역본이 지움(지운 그림 선): 도려내면 받는 쪽 선이 그대로 남을 뿐이라 검열이 따라올 일이 없음 — 엄하게 안 보고 도려내 가져옴
        using var a = White(); using var b = White();
        Glyphs(a, BaseText, seed: 1); Glyphs(b, BaseText, seed: 2);
        Cv2.Line(a, new Point(500, 660), new Point(500, 760), Scalar.All(0), 2);
        using var mask = MaskOf(a, BaseText);

        using var result = Overlay(a, b, mask, [], out var sites);

        var site = Assert.Single(sites);
        Assert.Equal(OverlayOutcome.MovedAsPiece, site.Outcome);
        Assert.True(site.Cut > 0);
        Assert.Equal(0, Differ(result, b, new Rect(430, 400, 140, 252)));          // 글은 번역본 것
        Assert.Equal(0, Differ(result, a, new Rect(494, 664, 12, 96)));            // 지운 선은 받는 쪽 그대로
    }

    [Fact]
    public void MaskSpecks_AndTheMaskReachingJustPastABlocksBox_GetNoBlockOfTheirOwn()
    {
        // 마스크의 잔 점(글자보다 작음)과 블록 상자 끝을 몇 px 넘은 그 블록의 마스크는 제 블록을 안 받음
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        using var mask = MaskOf(a, BaseText);
        foreach (var at in new[] { new Point(150, 150), new Point(850, 150), new Point(150, 1250), new Point(850, 1250) })
            Cv2.Circle(mask, at, 6, Scalar.All(255), -1);                          // 잔 점 넷 (합치면 글자 하나만큼은 됨)
        var tight = new Rect(BaseText.X + 5, BaseText.Y + 5, BaseText.Width - 10, BaseText.Height - 10);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [tight]);

        Assert.Equal(OverlayOutcome.Moved, Assert.Single(plan.Sites).Outcome);
    }

    [Fact]
    public void SameTextInTheBubble_WithADifferenceElsewhereOnThePage_IsNotTriedAsAPiece()
    {
        // 풍선의 글은 두 판에 같고, 쪽의 다른 곳(먼 그림 위)에 주는 쪽만 막대가 있음: 그 풍선은 옮길 것이 없는 자리 — 조각으로도 안 봄
        using var a = White();
        Bubble(a, BubbleAt);
        Glyphs(a, BaseText, seed: 1);
        using var b = a.Clone();
        Cv2.Rectangle(b, new Rect(200, 1000, 200, 20), Scalar.All(0), -1);
        using var mask = MaskOf(a, BaseText);

        using var plan = EditionOverlay.PlanFor(a, b, mask, [BaseText]);

        Assert.Equal(OverlayOutcome.SameInBoth, plan.Sites[0].Outcome);
        Assert.Null(plan.Sites[0].Piece);
        Assert.Equal(0, Cv2.CountNonZero(plan.CopyMask));
    }

    [Fact]
    public void WhereTheDonorHasNoPicture_NothingIsMoved()
    {
        // 겹쳐 맞춘 주는 쪽이 받는 쪽보다 작아 비는 자리(valid 0): 거기의 차이는 차이로 안 봄
        using var a = White(); using var b = White();
        Bubble(a, BubbleAt); Bubble(b, BubbleAt);
        Glyphs(a, BaseText, seed: 1); Glyphs(b, DonorText, seed: 2);
        using var mask = MaskOf(a, BaseText);
        using var valid = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));

        using var plan = EditionOverlay.PlanFor(a, b, mask, [BaseText], valid);

        Assert.Equal(0, Cv2.CountNonZero(plan.CopyMask));
        Assert.Equal(0, plan.Moved);
    }

    // ── 얹기 ──

    [Fact]
    public void Paste_PutsTheDonorInsideTheMask_AndKeepsTheBaseOutside()
    {
        using var a = new Mat(200, 300, MatType.CV_8UC3, new Scalar(200, 200, 200));
        using var b = new Mat(200, 300, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var mask = new Mat(200, 300, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(100, 50, 80, 60), Scalar.All(255), -1);

        EditionOverlay.Paste(a, b, mask);

        Assert.Equal(new Vec3b(10, 20, 30), a.At<Vec3b>(80, 140));                 // 자리 안쪽
        Assert.Equal(new Vec3b(200, 200, 200), a.At<Vec3b>(20, 20));               // 먼 바깥
        Assert.Equal(new Vec3b(200, 200, 200), a.At<Vec3b>(80, 90));               // 가장자리에서 10px 밖
        var edge = a.At<Vec3b>(80, 100);                                           // 가장자리는 섞임
        Assert.InRange(edge.Item0, 11, 199);
    }

    [Fact]
    public void Paste_ChangesNoPixelOutsideTheMask()
    {
        // 가장자리 흐림은 마스크 안쪽으로만: 마스크 밖은 한 픽셀도 안 바뀜 (못 받은 막대의 첫 줄에 주는 쪽 그림이 옅게 섞이지 않게)
        using var a = new Mat(200, 300, MatType.CV_8UC3, new Scalar(200, 200, 200));
        using var before = a.Clone();
        using var b = new Mat(200, 300, MatType.CV_8UC3, new Scalar(10, 20, 30));
        using var mask = new Mat(200, 300, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(mask, new Rect(100, 50, 80, 60), Scalar.All(255), -1);
        Cv2.Circle(mask, new Point(60, 150), 17, Scalar.All(255), -1);

        EditionOverlay.Paste(a, b, mask);

        using var changed = new Mat();
        Cv2.Absdiff(a, before, changed);
        Cv2.CvtColor(changed, changed, ColorConversionCodes.BGR2GRAY);
        using var outside = new Mat();
        Cv2.BitwiseNot(mask, outside);
        Cv2.BitwiseAnd(changed, outside, changed);
        Assert.Equal(0, Cv2.CountNonZero(changed));
        Assert.Equal(new Vec3b(10, 20, 30), a.At<Vec3b>(80, 140));                 // (안쪽은 주는 쪽 것)
    }

    // ── 쪽 짝짓기 ──

    /// <summary>쪽 흉내: seed마다 다른 칸 나눔·그림·풍선</summary>
    private static Mat Page(int seed, int textSeed, bool bar = false)
    {
        var rnd = new Random(seed);
        var img = new Mat(700, 500, MatType.CV_8UC1, Scalar.All(255));
        for (int k = 0; k < 4; k++)
        {
            var r = new Rect(20 + rnd.Next(200), 20 + rnd.Next(400), 120 + rnd.Next(140), 120 + rnd.Next(140));
            Art(img, r, seed * 10 + k);
            Cv2.Rectangle(img, r, Scalar.All(0), 3);
        }
        var bubble = new Rect(60 + rnd.Next(250), 60 + rnd.Next(400), 150, 180);
        Bubble(img, bubble);
        Glyphs(img, new Rect(bubble.X + 40, bubble.Y + 40, 60, 90), textSeed);
        if (bar) Cv2.Rectangle(img, new Rect(50 + rnd.Next(300), 100 + rnd.Next(400), 90, 14), Scalar.All(0), -1);
        return img;
    }

    [Fact]
    public void Thumb_DoesNotDependOnSizeOrColour()
    {
        using var page = Page(1, 100);
        using var small = new Mat(); Cv2.Resize(page, small, new Size(250, 350), 0, 0, InterpolationFlags.Area);
        using var colour = new Mat(); Cv2.CvtColor(page, colour, ColorConversionCodes.GRAY2BGR);

        Assert.True(EditionOverlay.Likeness(EditionOverlay.Thumb(page), EditionOverlay.Thumb(small)) > 0.95);
        Assert.True(EditionOverlay.Likeness(EditionOverlay.Thumb(page), EditionOverlay.Thumb(colour)) > 0.999);
    }


    [Fact]
    public void IsColorPage_TellsAColourCoverFromAGreyPage()
    {
        // 표지 가리기: 흑백 원고의 본문 쪽은 채도 있는 픽셀이 거의 없음
        using var grey = White();
        Art(grey, new Rect(50, 50, 900, 1300));
        using var greyBgr = new Mat();
        Cv2.CvtColor(grey, greyBgr, ColorConversionCodes.GRAY2BGR);
        using var colour = greyBgr.Clone();
        Cv2.Rectangle(colour, new Rect(100, 100, 600, 600), new Scalar(200, 80, 220), -1);   // 분홍 (쪽의 4분의 1쯤)

        Assert.False(EditionOverlay.IsColorPage(grey));
        Assert.False(EditionOverlay.IsColorPage(greyBgr));
        Assert.True(EditionOverlay.IsColorPage(colour));
    }

    // ── 쪽 짝짓기 (화 전체): 두 판의 쪽은 차례가 같음 — 차례를 지키며 닮은 쪽끼리, 한쪽에만 있는 쪽은 건너뜀 ──

    private static List<float[]?> Thumbs(params Mat[] pages)
    {
        try { return pages.Select(p => (float[]?)EditionOverlay.Thumb(p)).ToList(); }
        finally { foreach (var p in pages) p.Dispose(); }
    }

    [Fact]
    public void Pair_SamePagesInOrder_AreMatched_ThoughTextAndCensoringDiffer()
    {
        var pages = Thumbs(Page(1, 100), Page(2, 100), Page(3, 100));
        var donors = Thumbs(Page(1, 200, bar: true), Page(2, 200, bar: true), Page(3, 200, bar: true));

        Assert.Equal([0, 1, 2], EditionOverlay.Pair(pages, donors));
    }

    [Fact]
    public void Pair_APageOnlyOneEditionHas_IsSkipped_AndTheRestStillMatch()
    {
        // 받는 쪽에만 있는 쪽(번역자 안내 쪽)은 짝 없음, 주는 쪽에만 있는 쪽은 건너뜀
        var pages = Thumbs(Page(1, 100), Page(9, 100), Page(2, 100), Page(3, 100));
        var donors = Thumbs(Page(8, 200), Page(1, 200), Page(2, 200), Page(7, 200), Page(3, 200));

        Assert.Equal([1, -1, 2, 4], EditionOverlay.Pair(pages, donors));
    }

    [Fact]
    public void Pair_TwoPagesWithTheSamePicture_AreMatchedInOrder()
    {
        // 그림이 같은 쪽이 둘(글만 다름): 그림만 보면 둘째 주는 쪽이 첫 받는 쪽과 가장 닮았지만(글까지 같음) 차례를 지켜 짝지음
        var pages = Thumbs(Page(1, 100), Page(1, 101), Page(3, 100));
        var donors = Thumbs(Page(1, 200, bar: true), Page(1, 100), Page(3, 200));

        Assert.Equal([0, 1, 2], EditionOverlay.Pair(pages, donors));
    }

    [Fact]
    public void Pair_DifferentBooks_OrPagesThatCannotBeRead_HaveNoCounterpart()
    {
        var pages = Thumbs(Page(1, 100), Page(2, 100));
        var other = Thumbs(Page(7, 200), Page(8, 200));

        Assert.Equal([-1, -1], EditionOverlay.Pair(pages, other));
        Assert.Equal([-1, -1], EditionOverlay.Pair(pages, []));
        Assert.Equal([-1, 0], EditionOverlay.Pair([null, pages[1]], [pages[1], null]));   // 못 읽은 쪽(null)은 짝이 없음
    }

    [Theory]
    [InlineData("2.png", "10.png")]          // 숫자는 수로 (글자 차례로는 10이 2보다 앞)
    [InlineData("p2.jpg", "p10.jpg")]
    [InlineData("01.webp", "2.webp")]
    [InlineData("a9.png", "B1.png")]         // 글자는 대소문자 없이
    [InlineData("ch1_2.png", "ch1_10.png")]
    public void NaturalOrder_ComparesNumbersAsNumbers(string first, string second)
    {
        Assert.True(EditionOverlay.NaturalOrder.Compare(first, second) < 0);
        Assert.True(EditionOverlay.NaturalOrder.Compare(second, first) > 0);
        Assert.Equal(0, EditionOverlay.NaturalOrder.Compare(first, first));
    }

    // ── 겹쳐 맞추기 ──

    /// <summary>특징점이 잡힐 만큼 무늬가 많은 쪽</summary>
    private static Mat BusyPage(int seed)
    {
        var rnd = new Random(seed);
        var img = new Mat(1000, 720, MatType.CV_8UC1, Scalar.All(255));
        for (int k = 0; k < 9; k++) Art(img, new Rect(20 + rnd.Next(450), 20 + rnd.Next(700), 120 + rnd.Next(100), 120 + rnd.Next(120)), seed * 31 + k);
        for (int k = 0; k < 60; k++)
        {
            var c = new Point(rnd.Next(720), rnd.Next(1000));
            if (k % 3 == 0) Cv2.Circle(img, c, 6 + rnd.Next(20), Scalar.All(rnd.Next(120)), 2, LineTypes.AntiAlias);
            else Cv2.Rectangle(img, new Rect(c.X, c.Y, 10 + rnd.Next(40), 10 + rnd.Next(40)), Scalar.All(rnd.Next(160)), k % 2 == 0 ? -1 : 2);
        }
        return img;
    }

    [Fact]
    public void Align_SamePlacement_GivesTheDonorAsItIs()
    {
        using var a = BusyPage(1);
        using var b = a.Clone();
        Cv2.Rectangle(b, new Rect(300, 400, 120, 20), Scalar.All(0), -1);            // 검열 막대 하나쯤 달라도 같은 자리

        using var aligned = EditionOverlay.Align(a, b, out var valid);

        Assert.NotNull(aligned);
        Assert.Null(valid);
        Assert.Equal(0, Differ(aligned!, b, new Rect(0, 0, b.Width, b.Height)));
    }

    [Fact]
    public void Align_APageWithNothingToMatchOn_IsTakenAsItIs_OnlyIfItIsTheSameSizeAndNearlyTheSamePicture()
    {
        // 특징점이 없는 쪽(빈 쪽·속표지): 특징점으로는 못 맞춤 — 크기가 같고 거의 같은 그림이면 그대로 겹치고, 아니면 안 받음
        using var blank = new Mat(1000, 720, MatType.CV_8UC1, Scalar.All(255));
        using var dotted = blank.Clone();
        Cv2.Circle(dotted, new Point(360, 500), 3, Scalar.All(0), -1);
        using var black = new Mat(1000, 720, MatType.CV_8UC1, Scalar.All(0));
        using var smaller = new Mat(800, 576, MatType.CV_8UC1, Scalar.All(255));

        using var same = EditionOverlay.Align(blank, dotted, out var valid);
        using var different = EditionOverlay.Align(blank, black, out _);
        using var otherSize = EditionOverlay.Align(blank, smaller, out _);

        Assert.NotNull(same);
        Assert.Null(valid);
        Assert.Equal(0, Differ(same!, dotted, new Rect(0, 0, 720, 1000)));
        Assert.Null(different);
        Assert.Null(otherSize);
    }

    [Fact]
    public void Align_ASmallerCroppedDonor_ComesBackIntoPlace()
    {
        // 주는 쪽이 0.8배로 작고 왼쪽·위가 조금 잘림: 받는 쪽 크기로 되돌려 겹침
        using var a = BusyPage(2);
        using var shrunk = new Mat(); Cv2.Resize(a, shrunk, new Size(), 0.8, 0.8, InterpolationFlags.Area);
        using var b = new Mat(shrunk, new Rect(9, 6, shrunk.Width - 9, shrunk.Height - 6));

        using var aligned = EditionOverlay.Align(a, b, out var valid);

        Assert.NotNull(aligned);
        Assert.Equal(a.Size(), aligned!.Size());
        using var d = new Mat(); Cv2.Absdiff(a, aligned, d);
        using var inner = new Mat(d, new Rect(40, 40, a.Width - 80, a.Height - 80));
        Assert.True(Cv2.Mean(inner).Val0 < 12, $"mean difference {Cv2.Mean(inner).Val0:0.0}");
        valid?.Dispose();
    }

    [Fact]
    public void Align_UnrelatedPictures_CannotBeAligned()
    {
        using var a = BusyPage(3);
        using var other = BusyPage(4);
        using var b = new Mat(); Cv2.Resize(other, b, new Size(), 0.8, 0.8, InterpolationFlags.Area);

        using var aligned = EditionOverlay.Align(a, b, out var valid);

        Assert.Null(aligned);
        Assert.Null(valid);
    }

    [Theory]
    [InlineData(false)]   // 같은 크기
    [InlineData(true)]    // 주는 쪽이 0.8배
    public void Align_APageThatSharesOnlyPartOfThePicture_IsNotTaken(bool smaller)
    {
        // 위쪽 칸만 같고 나머지는 다른 쪽: 특징점은 맞지만 같은 쪽이 아님 — 맞춘 뒤에도 크게 다르면 안 받음
        using var a = BusyPage(5);
        using var other = BusyPage(6);
        using var mixed = a.Clone();
        var rest = new Rect(0, 300, 720, 700);
        using (var from = new Mat(other, rest))
        using (var to = new Mat(mixed, rest)) from.CopyTo(to);
        using var b = new Mat();
        if (smaller) Cv2.Resize(mixed, b, new Size(), 0.8, 0.8, InterpolationFlags.Area); else mixed.CopyTo(b);

        using var aligned = EditionOverlay.Align(a, b, out var valid);

        Assert.Null(aligned);
        Assert.Null(valid);
    }

    /// <summary>무늬가 드문 쪽 (흰 바탕에 작은 도형 몇십 개)</summary>
    private static Mat SparsePage(int seed)
    {
        var rnd = new Random(seed);
        var img = new Mat(1000, 720, MatType.CV_8UC1, Scalar.All(255));
        for (int k = 0; k < 80; k++)
        {
            var c = new Point(20 + rnd.Next(680), 20 + rnd.Next(960));
            if (k % 2 == 0) Cv2.Circle(img, c, 4 + rnd.Next(10), Scalar.All(0), 2, LineTypes.AntiAlias);
            else Cv2.Rectangle(img, new Rect(c.X, c.Y, 6 + rnd.Next(18), 6 + rnd.Next(18)), Scalar.All(0), k % 4 == 1 ? -1 : 2);
        }
        return img;
    }

    [Fact]
    public void Align_ADifferentSparsePageOfAnotherSize_IsNotTaken()
    {
        // 흰 바탕이 대부분인 다른 쪽: 어긋나게 겹쳐도 다른 픽셀이 적어 '거의 같음'으로 보임 — 특징점이 맞아떨어진 수로 가림
        for (int seed = 1; seed <= 8; seed++)
        {
            using var a = SparsePage(seed);
            using var other = SparsePage(seed + 100);
            using var b = new Mat(); Cv2.Resize(other, b, new Size(), 0.8, 0.8, InterpolationFlags.Area);

            using var aligned = EditionOverlay.Align(a, b, out var valid);

            Assert.True(aligned == null, $"seed {seed}");
            valid?.Dispose();
        }
    }

    // ── 밝기 틀 맞추기 (검정이 뜬 판 ↔ 새까만 판) ──

    /// <summary>검정이 뜬 판 흉내: 밝기를 lift + gain × 값으로 옮김</summary>
    internal static Mat Lifted(Mat img, int lift = 38, double gain = 0.85)
    {
        var o = new Mat();
        img.ConvertTo(o, MatType.CV_8UC1, gain, lift);
        return o;
    }

    /// <summary>먹 면이 넓은 쪽: 무늬 많은 쪽에 새까만 면 셋</summary>
    private static Mat InkyPage(int seed)
    {
        var img = BusyPage(seed);
        Cv2.Rectangle(img, new Rect(40, 60, 300, 260), Scalar.All(0), -1);
        Cv2.Rectangle(img, new Rect(380, 420, 300, 240), Scalar.All(0), -1);
        Cv2.Rectangle(img, new Rect(60, 700, 360, 240), Scalar.All(0), -1);
        return img;
    }

    [Fact]
    public void ToneCurve_EditionsOnTheSameLevels_NeedNone()
    {
        // 글만 다른 두 판: 밝기 틀이 같으면 표를 안 만듦 (전의 결과 그대로)
        using var a = InkyPage(21);
        using var b = a.Clone();
        Glyphs(a, new Rect(430, 100, 240, 240), seed: 1);
        Glyphs(b, new Rect(430, 100, 240, 240), seed: 2);

        Assert.Null(EditionOverlay.ToneCurve(a, b, null));
    }

    [Fact]
    public void ToneCurve_AReceiverWithLiftedBlacks_MapsTheDonorsLevelsOntoIt()
    {
        // 받는 쪽은 검정이 38로 뜬 판, 번역본은 새까만 판: 번역본 밝기 v → 38 + 0.85v
        using var clean = InkyPage(22);
        using var b = clean.Clone();
        Glyphs(clean, new Rect(430, 100, 240, 240), seed: 1);
        Glyphs(b, new Rect(430, 100, 240, 240), seed: 2);
        using var a = Lifted(clean);

        var lut = EditionOverlay.ToneCurve(a, b, null);

        Assert.NotNull(lut);
        Assert.InRange(lut![0], 35, 41);
        Assert.InRange(lut[30], 60, 68);
        Assert.InRange(lut[255], 251, 255);
        for (int v = 1; v < 256; v++) Assert.True(lut[v] >= lut[v - 1], $"level {v}");
    }

    [Fact]
    public void ToneCurve_IsNotFooledByBlackThatOnlyTheDonorHas()
    {
        // 번역본에만 있는 넓은 검정(검열 막대·새 글)이 두 판에 같은 검정보다 넓어도, 검정은 받는 쪽의 뜬 검정으로 감 (흰색으로 안 감)
        using var clean = White();
        Cv2.Rectangle(clean, new Rect(100, 100, 300, 300), Scalar.All(0), -1);           // 두 판에 같은 먹 면
        Cv2.Rectangle(clean, new Rect(100, 500, 800, 300), Scalar.All(128), -1);         // 두 판에 같은 톤
        using var b = clean.Clone();
        Cv2.Rectangle(b, new Rect(500, 900, 400, 400), Scalar.All(0), -1);               // 번역본에만 있는 검정 (더 넓음)
        using var a = Lifted(clean);

        var lut = EditionOverlay.ToneCurve(a, b, null);

        Assert.NotNull(lut);
        Assert.InRange(lut![0], 35, 41);
        Assert.InRange(lut[128], 143, 151);
    }

    [Fact]
    public void ToneCurve_LooksOnlyWhereTheDonorHasAPicture()
    {
        // 번역본 그림이 없는 자리(겹쳐 맞춘 뒤의 흰 여백)는 안 봄: 그 자리의 받는 쪽 옅은 톤이 표를 흔들지 않음
        using var clean = White();
        Cv2.Rectangle(clean, new Rect(100, 50, 300, 300), Scalar.All(0), -1);
        Cv2.Rectangle(clean, new Rect(450, 50, 450, 300), Scalar.All(128), -1);
        using var a = Lifted(clean);
        using var b = clean.Clone();
        var gone = new Rect(0, 400, W, 1000);
        Cv2.Rectangle(a, gone, Scalar.All(215), -1);                                     // 받는 쪽에만 있는 넓은 옅은 톤 (번역본의 흰 여백보다 넓음)
        using var valid = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        Cv2.Rectangle(valid, gone, Scalar.All(0), -1);

        var lut = EditionOverlay.ToneCurve(a, b, valid);

        Assert.NotNull(lut);
        Assert.InRange(lut![255], 253, 255);                                             // 흰색이 그 톤으로 끌려가지 않음 (끌리면 252 아래)
    }

    [Fact]
    public void ToneCurve_NeverTurnsBack_EvenWhenTwoLevelsDisagree()
    {
        // 번역본의 밝은 칸(110)이 받는 쪽에서는 어두운 칸(100)보다 어둡게 나온 판: 표는 뒤집히지 않음 (어두운 것이 더 밝아지지 않게)
        using var a = White(); using var b = White();
        Cv2.Rectangle(b, new Rect(100, 100, 800, 300), Scalar.All(0), -1); Cv2.Rectangle(a, new Rect(100, 100, 800, 300), Scalar.All(40), -1);
        Cv2.Rectangle(b, new Rect(100, 500, 800, 300), Scalar.All(100), -1); Cv2.Rectangle(a, new Rect(100, 500, 800, 300), Scalar.All(150), -1);
        Cv2.Rectangle(b, new Rect(100, 900, 800, 300), Scalar.All(110), -1); Cv2.Rectangle(a, new Rect(100, 900, 800, 300), Scalar.All(120), -1);

        var lut = EditionOverlay.ToneCurve(a, b, null);

        Assert.NotNull(lut);
        for (int v = 1; v < 256; v++) Assert.True(lut![v] >= lut[v - 1], $"level {v}: {lut[v - 1]} → {lut[v]}");
    }

    [Fact]
    public void ToneCurve_AColourPage_GetsNone()
    {
        using var grey = InkyPage(23);
        using var lifted = Lifted(grey);
        using var a = new Mat(); Cv2.CvtColor(lifted, a, ColorConversionCodes.GRAY2BGR);
        using var b = new Mat(); Cv2.CvtColor(grey, b, ColorConversionCodes.GRAY2BGR);
        Assert.NotNull(EditionOverlay.ToneCurve(a, b, null));                            // 회색 그림은 채널 수와 상관없이 맞춤
        Cv2.Rectangle(b, new Rect(0, 0, 720, 400), new Scalar(40, 60, 220), -1);         // 컬러 면이 넓은 쪽

        Assert.Null(EditionOverlay.ToneCurve(a, b, null));
    }

    [Fact]
    public void InverseTone_TakesTheReceiversLevelsBackToTheDonors()
    {
        var lut = new byte[256];
        for (int v = 0; v < 256; v++) lut[v] = (byte)Math.Round(38 + 0.85 * v);

        var inv = EditionOverlay.InverseTone(lut);

        for (int v = 0; v < 256; v++) Assert.InRange(inv[lut[v]], v - 1, v + 1);
        Assert.Equal(0, inv[0]);                                                         // 표에 없는 어두운 값은 검정으로
        for (int u = 1; u < 256; u++) Assert.True(inv[u] >= inv[u - 1], $"level {u}");
    }

    [Fact]
    public void WithTone_ChangesEveryChannelByTheTable_AndLeavesTheSourceAlone()
    {
        var lut = new byte[256];
        for (int v = 0; v < 256; v++) lut[v] = (byte)Math.Min(255, v + 10);
        using var img = new Mat(4, 4, MatType.CV_8UC3, new Scalar(0, 100, 250));

        using var toned = EditionOverlay.WithTone(img, lut);

        Assert.Equal(new Vec3b(10, 110, 255), toned.At<Vec3b>(1, 1));
        Assert.Equal(new Vec3b(0, 100, 250), img.At<Vec3b>(1, 1));
    }

    [Fact]
    public void Align_AnEditionWithLiftedBlacks_IsStillTheSamePage()
    {
        // 받는 쪽의 검정이 뜬 판: 먹 면이 전부 크게 다른 픽셀로 보여도, 밝기 틀을 맞추면 같은 쪽
        using var clean = InkyPage(24);
        using var a = Lifted(clean, lift: 60, gain: 0.76);
        using var b = new Mat(); Cv2.Resize(clean, b, new Size(), 0.8, 0.8, InterpolationFlags.Area);

        using var aligned = EditionOverlay.Align(a, b, out var valid);

        Assert.NotNull(aligned);
        Assert.Equal(a.Size(), aligned!.Size());
        valid?.Dispose();
    }

    [Fact]
    public void Align_ThePageWithOnePanelRedrawn_IsStillTheSamePage()
    {
        // 아래쪽 칸들(쪽의 6할 가까이)이 다시 그려진 같은 쪽: 특징점이 넉넉히·고루 맞으면 다른 픽셀이 2할을 넘어도 받음
        // (위 칸 하나만 같으면 맞은 점이 몰려 있어 안 받음 — 위 시험)
        using var a = BusyPage(5);
        using var other = BusyPage(6);
        using var mixed = a.Clone();
        var panel = new Rect(0, 420, 720, 580);
        using (var from = new Mat(other, panel))
        using (var to = new Mat(mixed, panel)) from.CopyTo(to);
        using var b = new Mat(); Cv2.Resize(mixed, b, new Size(), 0.8, 0.8, InterpolationFlags.Area);

        using var aligned = EditionOverlay.Align(a, b, out var valid);

        Assert.NotNull(aligned);
        valid?.Dispose();
    }

    // ── 일부만 바뀐 블록 (큰 효과음 + 작은 글이 한 블록) ──

    private static readonly Rect MixedBlock = new(400, 380, 240, 380);        // 감지기가 한 블록으로 묶은 자리
    private static readonly Rect SmallText = new(440, 390, 150, 90);          // 그 안의 작은 글 (두 판이 다름)
    private static readonly Rect BigSound = new(400, 540, 240, 180);          // 그 안의 큰 효과음 (두 판이 같음)

    /// <summary>톤 위의 한 블록: 큰 효과음은 두 판이 같고 작은 글만 다름. 마스크는 글의 획만</summary>
    /// <param name="donorSmall">번역본의 작은 글 (null이면 그 자리를 톤으로 지움, 받는 쪽과 같은 seed면 같은 글)</param>
    private static (Mat Base, Mat Donor, Mat Mask) SoundWithSmallText(int? donorSmall = 2)
    {
        var a = White(); var b = White();
        Cv2.Rectangle(a, ToneAt, Scalar.All(140), -1); Cv2.Rectangle(b, ToneAt, Scalar.All(140), -1);
        Glyphs(a, BigSound, seed: 5, cell: 60, thickness: 9); Glyphs(b, BigSound, seed: 5, cell: 60, thickness: 9);
        Glyphs(a, SmallText, seed: 1, thickness: 5);
        if (donorSmall is int seed) Glyphs(b, SmallText, seed, cell: seed == 1 ? 30 : 37, thickness: 5);
        using var inkOnly = White();
        Glyphs(inkOnly, BigSound, seed: 5, cell: 60, thickness: 9);
        Glyphs(inkOnly, SmallText, seed: 1, thickness: 5);
        return (a, b, MaskOf(inkOnly, MixedBlock));
    }

    [Fact]
    public void ChangedParts_ASmallTextThatChangesBesideABigSoundEffect_IsFoundOnItsOwn()
    {
        var (a, b, mask) = SoundWithSmallText();
        using var _a = a; using var _b = b; using var _m = mask;

        var parts = EditionOverlay.ChangedParts(a, b, mask, [MixedBlock], Everywhere);

        var (box, parent) = Assert.Single(parts);
        Assert.Equal(0, parent);
        Assert.True(Grow(SmallText, 12).Contains(box), $"{box}");                  // 작은 글만 (큰 효과음은 안 듦)
        Assert.True(box.Width > 100 && box.Height > 50, $"{box}");
    }

    [Fact]
    public void ABlockWhoseSmallTextChanges_GetsThatTextAsAPiece_AndTheSoundEffectStays()
    {
        // 블록째로는 같은 글(큰 효과음이 대부분)이라 그대로 두던 자리: 바뀐 작은 글만 조각째 가져옴
        var (a, b, mask) = SoundWithSmallText();
        using var _a = a; using var _b = b; using var _m = mask;
        var beside = new Rect(650, 600, 90, 60);
        Cv2.Rectangle(b, beside, Scalar.All(100), -1);                             // 효과음 곁에서 번역본만 달라진 그림 (따라오면 안 됨)
        Cv2.Rectangle(b, new Rect(400, 630, 130, 90), Scalar.All(140), -1);        // 번역본이 효과음 한 귀퉁이를 지움 (블록의 다른 차이 — 조각이 블록을 끌어들이면 안 됨)

        using var result = Overlay(a, b, mask, [MixedBlock], out var sites);

        Assert.Equal(2, sites.Count);
        Assert.Equal(PieceCheck.SameText, sites[0].Piece);                         // 블록은 전처럼 같은 글
        Assert.Equal(OverlayOutcome.MovedAsPiece, sites[1].Outcome);               // 바뀐 곳은 더한 자리로
        Assert.True(Differ(a, b, SmallText) > 1000);
        Assert.Equal(0, Differ(result, b, Grow(SmallText, 4)));                    // 작은 글은 번역본의 것
        Assert.Equal(0, Differ(result, a, Grow(beside, 10)));                      // 효과음 곁의 다른 차이는 안 옴
    }

    [Fact]
    public void ChangedParts_TheSameTextWithACensorBarDrawnBesideIt_HasNone()
    {
        // 두 판에 같은 글 곁에 번역본만 막대를 그음: 새 먹은 있어도 사라진 글이 없으니 바뀐 곳이 아님
        var (a, b, mask) = SoundWithSmallText(donorSmall: 1);
        using var _a = a; using var _b = b; using var _m = mask;
        Cv2.Rectangle(b, new Rect(430, 484, 180, 24), Scalar.All(0), -1);
        Cv2.Rectangle(b, new Rect(596, 390, 24, 90), Scalar.All(0), -1);

        Assert.Empty(EditionOverlay.ChangedParts(a, b, mask, [MixedBlock], Everywhere));
    }

    [Fact]
    public void ChangedParts_ACensorBarBetweenTheChangedTextAndTheSoundEffect_DoesNotStretchTheBox()
    {
        // 바뀐 작은 글과 같은 효과음 사이에 번역본만 막대를 그음: 효과음 쪽은 새 먹(막대)만 있고 사라진 글이 없어 바뀐 곳에 안 듦
        var (a, b, mask) = SoundWithSmallText();
        using var _a = a; using var _b = b; using var _m = mask;
        Cv2.Rectangle(b, new Rect(410, 500, 220, 26), Scalar.All(0), -1);

        var parts = EditionOverlay.ChangedParts(a, b, mask, [MixedBlock], Everywhere);

        var (box, _) = Assert.Single(parts);
        Assert.True(Grow(SmallText, 12).Contains(box), $"{box}");
    }

    [Fact]
    public void ChangedParts_ATextThatIsOnlyWipedAway_HasNone()
    {
        // 번역본이 작은 글을 지우기만 함(새 글 없음): 받는 쪽 글을 지우기만 하는 조각을 만들지 않음
        var (a, b, mask) = SoundWithSmallText(donorSmall: null);
        using var _a = a; using var _b = b; using var _m = mask;

        Assert.Empty(EditionOverlay.ChangedParts(a, b, mask, [MixedBlock], Everywhere));
    }

    [Fact]
    public void ChangedParts_ABlockThatChangesWhole_IsLeftToTheBlock()
    {
        var (a, b, mask) = OverArt();
        using var _a = a; using var _b = b; using var _m = mask;

        Assert.Empty(EditionOverlay.ChangedParts(a, b, mask, [ToneText], Everywhere));
    }

    [Fact]
    public void AChangedPart_OfABlockThatIsMovedWhole_IsNotTakenAgain()
    {
        // 닫힌 풍선 안의 블록(큰 효과음 + 바뀐 작은 글): 획으로 통째로 옮겨지니 바뀐 곳을 조각으로 또 보지 않음
        using var a = White(); using var b = White();
        var bubble = new Rect(330, 320, 380, 500);
        Bubble(a, bubble); Bubble(b, bubble);
        Glyphs(a, BigSound, seed: 5, cell: 60, thickness: 9); Glyphs(b, BigSound, seed: 5, cell: 60, thickness: 9);
        Glyphs(a, SmallText, seed: 1, thickness: 5); Glyphs(b, SmallText, seed: 2, cell: 37, thickness: 5);
        using var mask = MaskOf(a, MixedBlock);

        using var result = Overlay(a, b, mask, [MixedBlock], out var sites);

        Assert.True(sites.Count > 1);                                              // 바뀐 곳이 자리로 더해졌고
        Assert.Equal(OverlayOutcome.Moved, sites[0].Outcome);
        Assert.All(sites.Skip(1), s => Assert.Equal(OverlayOutcome.SameInBoth, s.Outcome));
        Assert.All(sites.Skip(1), s => Assert.Null(s.Piece));                      // 조각으로는 안 봄
        Assert.Equal(0, Differ(result, b, Everywhere));
    }

    [Fact]
    public void AChangedPart_BesideACensorBarOverTheSoundEffect_ComesWithoutTheBar_AndTheSoundEffectUnderItStays()
    {
        // 바뀐 작은 글 곁에서 번역본의 막대가 (두 판에 같은) 큰 효과음을 덮음: 막대 밑의 효과음은 남는 글 —
        // 그 획이 넓다고 번역본 조각을 그대로 쓰지 않고(막대가 따라옴), 메우지도 않음
        var (a, b, mask) = SoundWithSmallText();
        using var _a = a; using var _b = b; using var _m = mask;
        var bar = new Rect(420, 492, 200, 120);
        Cv2.Rectangle(b, bar, Scalar.All(0), -1);
        using var censor = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Rectangle(censor, bar, Scalar.All(255), -1);

        using var result = Overlay(a, b, mask, [MixedBlock], out var sites, censor: () => censor.Clone());

        Assert.Contains(sites.Skip(1), s => s.Outcome == OverlayOutcome.MovedAsPiece);
        Assert.Equal(0, Differ(result, b, new Rect(SmallText.X, SmallText.Y, SmallText.Width, 80)));   // 작은 글은 번역본의 것
        using var d = new Mat(); using var ra = new Mat(a, bar); using var rr = new Mat(result, bar);
        Cv2.Absdiff(ra, rr, d);
        Assert.Equal(0, Cv2.CountNonZero(d));                                      // 막대 자리는 받는 쪽 그대로 (막대도 안 오고 효과음도 안 뭉개짐)
    }
}
