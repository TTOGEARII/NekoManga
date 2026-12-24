using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>제목 지우기에 보낼 글자 자리 — OCR 줄 상자 + 같은 단 두 줄 사이의 틈 메우기 + 여백만 열고 나머지는 가림 · 그 자리를 품는 상자와 그 상자로 바짝 자른 지우기 조각</summary>
public class TitleZoneTests
{
    /// <summary>실제 표지 쪽의 크기 (아래 제목들의 글 기록이 잰 쪽)</summary>
    private const int CoverW = 1443, CoverH = 2047;

    /// <summary>오른쪽 끝 세로 제목의 줄 상자들 — 넓게 퍼진 엉뚱한 읽기 · 井 · 有料少 · 부제 단 · 完全版】 (女는 OCR이 놓침)</summary>
    private static readonly SfxBox[] Z001 =
    [
        new(704.09, 0.49, 216.91, 101.61),
        new(933.47, 33.22, 32.57, 33.71),
        new(851.00, 85.00, 122.66, 298.49),
        new(816.35, 266.73, 31.19, 233.02),
        new(900.21, 520.76, 34.65, 106.50),
    ];

    /// <summary>글자마다 상자 하나인 세로 제목 — 有 · 料 · 少</summary>
    private static readonly SfxBox[] Z003 =
    [
        new(67.22, 79.63, 124.74, 84.03),
        new(72.77, 214.46, 119.20, 81.09),
        new(76.92, 345.38, 115.04, 77.19),
    ];

    /// <summary>쪽 아래쪽 가로 제목의 줄 상자들 (글 기록 그대로) — 井 · 有 · 料 · 少 · 女</summary>
    private static readonly SfxBox[] Z135 =
    [
        new(38.11503811503812, 890.0830483634587, 67.91406791406791, 62.530532486565704),
        new(146.22314622314622, 871.5192965315096, 130.977130977131, 81.0942843185149),
        new(304.2273042273042, 868.5881778212018, 141.37214137214139, 84.02540302882267),
        new(476.0914760914761, 872.4963361016122, 115.73111573111574, 74.25500732779678),
        new(616.7706167706167, 867.6111382510992, 138.6001386001386, 84.02540302882267),
    ];

    /// <summary>이름으로 고른 실제 제목의 줄 상자들</summary>
    private static SfxBox[] Real(string title) => title switch { "z001" => Z001, "z003" => Z003, _ => Z135 };

    /// <summary>쪽 픽셀 (x, y)가 열린 글자 자리인지</summary>
    private static bool Open(Mat mask, int x, int y) => mask.At<byte>(y, x) == 0;

    /// <summary>0~1000 점이 표지 쪽에서 열린 글자 자리인지</summary>
    private static bool OpenAt(Mat mask, double x, double y) => Open(mask, (int)(x * CoverW / 1000), (int)(y * CoverH / 1000));

    /// <summary>상자 값이 곧 픽셀인 정사각 쪽의 줄 상자들로 지은 가림 — 제목 상자는 줄 상자들을 다 품는 상자 (찾은 그대로의 제목처럼)</summary>
    private static Mat Square(params SfxBox[] hints) => TitleZone.Mask(hints, UnionOf(hints), 1000, 1000)!;

    /// <summary>줄 상자들을 다 품는 0~1000 상자</summary>
    private static SfxBox UnionOf(SfxBox[] hints)
    {
        double x = hints.Min(h => h.X), y = hints.Min(h => h.Y);
        return new SfxBox(x, y, hints.Max(h => h.X + h.W) - x, hints.Max(h => h.Y + h.H) - y);
    }

    [Fact]
    public void Mask_NoHints_Null()
    {
        Assert.Null(TitleZone.Mask([], RegionBox("z001"), CoverW, CoverH));
    }

    [Fact]
    public void Mask_OneThinLine_GrownByTheFloorMargin()
    {
        // 짧은 변이 작은 줄은 바닥 여백만큼 열고 나머지는 다 가림
        using var mask = Square(new SfxBox(100, 100, 40, 200));

        Assert.Equal((1000, 1000, MatType.CV_8UC1), (mask.Width, mask.Height, mask.Type()));
        Assert.Equal((false, true, true, false), (Open(mask, 87, 200), Open(mask, 88, 200), Open(mask, 151, 200), Open(mask, 152, 200)));
        Assert.Equal((false, true, true, false), (Open(mask, 120, 87), Open(mask, 120, 88), Open(mask, 120, 311), Open(mask, 120, 312)));
        Assert.Equal(64 * 224, 1000 * 1000 - Cv2.CountNonZero(mask));
    }

    [Fact]
    public void Mask_OneThickLine_GrownByItsShortSideShareRoundedUp()
    {
        // 굵은 줄의 여백은 짧은 변에 비례하고 올림
        using var mask = Square(new SfxBox(300, 300, 190, 300));

        Assert.Equal((false, true, true, false), (Open(mask, 270, 400), Open(mask, 271, 400), Open(mask, 518, 400), Open(mask, 519, 400)));
        Assert.Equal((false, true, true, false), (Open(mask, 400, 270), Open(mask, 400, 271), Open(mask, 400, 628), Open(mask, 400, 629)));
    }

    [Fact]
    public void Mask_LineAtThePageCorner_ClampedToThePage()
    {
        using var mask = Square(new SfxBox(0, 0, 100, 100));

        Assert.True(Open(mask, 0, 0));
        Assert.Equal((true, false), (Open(mask, 114, 50), Open(mask, 115, 50)));
    }

    [Fact]
    public void Mask_Z001_GapInTheMainColumnCoversTheMissedGlyph()
    {
        // 女는 '有料少'와 '完全版】' 사이 틈에 있음 — 같은 단 두 줄 사이를 메움
        using var mask = TitleZone.Mask(Z001, RegionBox("z001"), CoverW, CoverH)!;

        Assert.True(OpenAt(mask, 912, 450));
    }

    [Fact]
    public void Mask_Z001_ArtLeftOfTheSubtitleHidden()
    {
        // 부제 단 왼쪽의 그림은 가림
        using var mask = TitleZone.Mask(Z001, RegionBox("z001"), CoverW, CoverH)!;

        Assert.False(OpenAt(mask, 720, 450));
    }

    [Fact]
    public void Mask_Z001_SubtitleOpen_NoFillerToTheMainColumn()
    {
        // 부제 단은 열지만 부제 아래·完全版】 왼쪽은 가림 — 옆으로 안 겹치는 부제 단과 큰 단은 안 이음
        using var mask = TitleZone.Mask(Z001, RegionBox("z001"), CoverW, CoverH)!;

        Assert.True(OpenAt(mask, 831, 380));
        Assert.False(OpenAt(mask, 830, 600));
    }

    [Fact]
    public void Mask_Z001_JunkLineOpen_ButFillsNoGap()
    {
        // 넓게 퍼진 엉뚱한 읽기도 제 자리는 열지만 그 아래 부제 단까지 틈을 메우지는 않음
        using var mask = TitleZone.Mask(Z001, RegionBox("z001"), CoverW, CoverH)!;

        Assert.True(OpenAt(mask, 800, 20));
        Assert.False(OpenAt(mask, 760, 200));
    }

    [Fact]
    public void Mask_Z003_GapsBetweenGlyphBoxesFilled()
    {
        // 글자마다 상자인 세로 제목 — 거의 정사각형인 상자도 세로 줄로 쳐 글자 사이를 메움
        using var mask = TitleZone.Mask(Z003, RegionBox("z003"), CoverW, CoverH)!;

        Assert.True(OpenAt(mask, 130, 190));
        Assert.True(OpenAt(mask, 130, 330));
    }

    [Fact]
    public void Mask_HorizontalRow_SmallGapFilled_WideGapHidden()
    {
        // 가로 제목 — 가까운 두 줄 사이는 메우고 한도보다 먼 줄 사이는 가림
        using var mask = Square(new SfxBox(100, 500, 200, 60), new SfxBox(380, 505, 200, 50), new SfxBox(720, 500, 200, 60));

        Assert.True(Open(mask, 340, 530));
        Assert.False(Open(mask, 650, 530));
    }

    [Theory]
    [InlineData(180, 490, 40, 100, 190, 425, true)]     // 옆으로 좁은 줄 폭의 절반 겹침 (틈이 두 줄의 끝 늘리기보다 김)
    [InlineData(181, 490, 40, 100, 190, 425, false)]    // 절반에 못 미침 — 다른 단이라 두 끝은 늘려도 틈 가운데는 가림
    [InlineData(100, 500, 100, 200, 150, 400, true)]    // 틈이 굵은 줄 폭의 두 배
    [InlineData(100, 501, 100, 200, 150, 400, false)]   // 두 배를 넘음
    public void Mask_TwoColumns_FillOnlyWhenOverlappedAndClose(double x, double y, double w, double h, int px, int py, bool open)
    {
        // 위 줄은 늘 같음 — 아래 줄의 자리에 따라 틈을 메우는지
        using var mask = Square(new SfxBox(100, 100, 100, 200), new SfxBox(x, y, w, h));

        Assert.Equal(open, Open(mask, px, py));
    }

    [Theory]
    [InlineData(80, true)]    // 문턱 그대로의 높이면 세로 줄
    [InlineData(79, false)]   // 그보다 납작하면 틈을 안 메움 — 아래 줄의 위 끝만 늘어 틈 위쪽은 가림
    public void Mask_ColumnLikeMeansHeightAtLeastFourFifthsOfWidth(double h, bool open)
    {
        using var mask = Square(new SfxBox(100, 100, 100, h), new SfxBox(100, 370, 100, 80));

        Assert.Equal(open, Open(mask, 150, 225));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // 가는 줄이 먼저 와도 같음
    public void Mask_Filler_UsesTheLargerMarginOfItsPair(bool thinFirst)
    {
        // 굵은 줄과 가는 줄 사이의 메움은 굵은 줄의 여백으로 넓힘 — 줄 차례와 상관없음
        SfxBox thick = new(400, 100, 200, 300), thin = new(470, 500, 60, 200);
        using var mask = thinFirst ? Square(thin, thick) : Square(thick, thin);

        Assert.Equal((false, true), (Open(mask, 369, 450), Open(mask, 370, 450)));
    }

    [Fact]
    public void Mask_Filler_SpansBothLinesWidthsOnlyInTheGap()
    {
        // 옆으로 어긋난 두 줄 사이의 메움은 두 줄 폭을 다 덮되 틈 높이만 — 각 줄 곁은 그대로 가림
        using var mask = Square(new SfxBox(100, 100, 100, 200), new SfxBox(150, 400, 100, 200));

        Assert.Equal((true, true), (Open(mask, 90, 350), Open(mask, 260, 350)));
        Assert.Equal((false, false), (Open(mask, 260, 150), Open(mask, 90, 550)));
    }

    [Fact]
    public void Mask_TouchingLines_NoFiller()
    {
        // 맞붙은 두 줄은 메울 틈이 없음 — 여백 큰 줄 밖으로 비어져 나온 작은 줄 곁도 그대로 가림
        using var mask = Square(new SfxBox(100, 100, 100, 200), new SfxBox(80, 300, 60, 60));

        Assert.Equal((false, false), (Open(mask, 66, 300), Open(mask, 70, 286)));
    }

    [Fact]
    public void Mask_SquareUnion_ReadAsHorizontal()
    {
        // 모인 꼴이 정사각형이면 가로쓰기로 봄 — 옆 줄 사이를 메움
        using var mask = Square(new SfxBox(100, 100, 300, 100), new SfxBox(500, 100, 300, 100), new SfxBox(100, 700, 100, 100));

        Assert.True(Open(mask, 450, 150));
    }

    // ── 줄 끝 늘리기: 세로 줄(가로 줄)의 빈 끝을 제 폭(높이)만큼 늘림 — 제목 상자 안까지만, 줄 상자는 안 깎음 ──

    /// <summary>상자 값이 곧 픽셀인 정사각 쪽에서 제목 상자를 따로 준 가림</summary>
    private static Mat InBox(SfxBox box, params SfxBox[] hints) => TitleZone.Mask(hints, box, 1000, 1000)!;

    [Fact]
    public void Mask_Z001_SubtitleLeadingMarkAboveItsLineOpens()
    {
        // 부제 줄 상자 바로 위 글자 하나 자리 (줄 상자가 놓친 앞 표시) — 부제 단의 위 끝이 비어 제 폭만큼 늘림
        using var mask = TitleZone.Mask(Z001, RegionBox("z001"), CoverW, CoverH)!;

        Assert.True(OpenAt(mask, 831, 250));
    }

    [Fact]
    public void Mask_Z003_GlyphColumnSameAsWithoutLineEnds()
    {
        // 글자마다 상자인 단 — 안쪽 끝은 옆 글자에 막히고 바깥 끝은 제목 상자에 막혀 글자 자리가 그대로 (줄 셋을 여백만큼 넓힌 것 + 틈 메움 둘)
        using var mask = TitleZone.Mask(Z003, RegionBox("z003"), CoverW, CoverH)!;
        using var expected = new Mat(CoverH, CoverW, MatType.CV_8UC1, Scalar.All(255));
        foreach (var r in new Rect[] { new(70, 137, 232, 225), new(80, 413, 223, 216), new(86, 682, 215, 207), new(70, 310, 234, 154), new(80, 579, 223, 152) })
            Cv2.Rectangle(expected, r, Scalar.All(0), -1);

        Assert.Equal(0.0, Cv2.Norm(mask, expected, NormTypes.INF));
        // 제목 상자 밖으로 조금 나간 料의 오른쪽도 깎이지 않음
        Assert.Equal((true, false), (Open(mask, 302, 500), Open(mask, 303, 500)));
    }

    [Fact]
    public void Mask_GlyphColumn_OnlyTheTwoOuterEndsExtend()
    {
        // 글자마다 상자인 세로 단 — 맨 위·맨 아래 끝만 늘리고, 옆 글자를 마주한 안쪽 끝은 그대로 (넓은 가운데 글자가 위아래 글자 곁으로 안 번짐)
        using var mask = InBox(new SfxBox(290, 50, 120, 750), new SfxBox(300, 200, 100, 100), new SfxBox(290, 380, 120, 100), new SfxBox(300, 560, 100, 100));

        Assert.Equal((true, false), (Open(mask, 350, 85), Open(mask, 350, 84)));
        Assert.Equal((true, false), (Open(mask, 350, 774), Open(mask, 350, 775)));
        Assert.Equal((false, false), (Open(mask, 280, 270), Open(mask, 280, 610)));
    }

    [Fact]
    public void Mask_GlyphRow_OnlyTheTwoOuterEndsExtend()
    {
        // 가로 제목도 같음 — 맨 왼쪽·맨 오른쪽 끝만 제 높이만큼 늘림
        using var mask = InBox(new SfxBox(50, 290, 750, 120), new SfxBox(200, 300, 100, 100), new SfxBox(380, 290, 100, 120), new SfxBox(560, 300, 100, 100));

        Assert.Equal((true, false), (Open(mask, 85, 350), Open(mask, 84, 350)));
        Assert.Equal((true, false), (Open(mask, 774, 350), Open(mask, 775, 350)));
        Assert.Equal((false, false), (Open(mask, 270, 280), Open(mask, 610, 280)));
    }

    [Fact]
    public void Mask_WideLinePastAColumnEnd_DoesNotBlockIt()
    {
        // 넓게 퍼진 줄(세로 줄 꼴 아님)이 같은 단 위에 있어도 세로 줄의 위 끝은 비어 있음 — 제 폭만큼 늘림
        using var mask = Square(new SfxBox(100, 100, 400, 100), new SfxBox(250, 400, 60, 300));

        Assert.Equal((true, false), (Open(mask, 280, 328), Open(mask, 280, 327)));
    }

    [Fact]
    public void Mask_WideLine_NotExtended()
    {
        // 세로 제목에서 세로 줄 꼴이 아닌 줄은 두 끝이 비어도 안 늘림
        using var mask = Square(new SfxBox(100, 400, 400, 100), new SfxBox(600, 100, 60, 700));

        Assert.Equal((false, true), (Open(mask, 150, 384), Open(mask, 150, 385)));
        Assert.Equal((true, false), (Open(mask, 150, 514), Open(mask, 150, 515)));
    }

    [Fact]
    public void Mask_LineEnd_ExtendsOnlyUpToTheTitleBox()
    {
        // 늘린 끝은 제목 상자를 안 넘음 — 위 끝은 상자 끝까지만, 아래 끝은 제 폭만큼 다
        using var mask = InBox(new SfxBox(100, 100, 100, 400), new SfxBox(120, 150, 60, 200));

        Assert.Equal((true, false), (Open(mask, 150, 88), Open(mask, 150, 87)));
        Assert.Equal((true, false), (Open(mask, 150, 421), Open(mask, 150, 422)));
    }

    [Fact]
    public void Mask_LineEnd_HintPokingPastTheTitleBoxNotShaved()
    {
        // 제목 상자 밖으로 조금 나간 줄 상자는 깎지 않음 — 늘린 자리도 그 줄 폭 그대로
        using var mask = InBox(new SfxBox(100, 100, 58, 400), new SfxBox(100, 100, 60, 200));

        Assert.Equal((true, false), (Open(mask, 171, 150), Open(mask, 172, 150)));
        Assert.Equal((true, true, false), (Open(mask, 171, 330), Open(mask, 171, 371), Open(mask, 171, 372)));
    }

    [Fact]
    public void Mask_LineEnd_HintPokingPastTheTitleBoxEndsNotShaved()
    {
        // 줄 상자가 제목 상자 위아래로 조금 나가도 그 끝은 안 깎음 — 늘릴 자리가 없을 뿐
        using var mask = InBox(new SfxBox(100, 110, 60, 180), new SfxBox(100, 100, 60, 200));

        Assert.Equal((true, false), (Open(mask, 130, 88), Open(mask, 130, 87)));
        Assert.Equal((true, false), (Open(mask, 130, 311), Open(mask, 130, 312)));
    }

    [Fact]
    public void Bounds_NoHints_Null()
    {
        Assert.Null(TitleZone.Bounds([], RegionBox("z001"), CoverW, CoverH));
    }

    [Theory]
    [InlineData("z001", 984, 0, 447, 1296)]
    [InlineData("z003", 70, 137, 234, 752)]
    [InlineData("z135", 30, 1750, 1086, 226)]
    public void Bounds_HugTheOpenZone(string title, int x, int y, int w, int h)
    {
        // 열린 글자 자리를 빠짐없이 바짝 품는 상자
        var hints = Real(title);
        using var mask = TitleZone.Mask(hints, RegionBox(title), CoverW, CoverH)!;
        using var open = new Mat();
        Cv2.BitwiseNot(mask, open);

        Assert.Equal(new Rect(x, y, w, h), TitleZone.Bounds(hints, RegionBox(title), CoverW, CoverH));
        Assert.Equal(new Rect(x, y, w, h), Cv2.BoundingRect(open));
    }

    /// <summary>실제 제목들의 글 기록 상자 (z135는 기록 그대로)</summary>
    private static SfxBox RealBox(string title) => title switch
    {
        "z001" => new(704.09, 0.49, 269.58, 626.77),
        "z003" => new(67.22, 79.63, 124.74, 342.94),
        _ => new(38.11503811503812, 867.6111382510992, 717.2557172557173, 85.00244259892526),
    };

    /// <summary>글자 자리를 지을 때 넘기는 실제 제목 상자 (z001은 글 기록 값을 더 자세히)</summary>
    private static SfxBox RegionBox(string title) => title == "z001" ? new(704.0887, 0.4885, 269.5773, 626.7709) : RealBox(title);

    /// <summary>실제 제목의 지우기 계획 — 글자 자리 상자로 바짝 자름 (제목이라 제 꼴 모양도 켬)</summary>
    private static SfxCodexEraseStage.Plan Tight(string title) =>
        SfxCodexEraseStage.PlanFor(RealBox(title), CoverW, CoverH, nativeShape: true, zone: TitleZone.Bounds(Real(title), RealBox(title), CoverW, CoverH))!;

    [Fact]
    public void TightPlan_Z001_CropIsTheZoneBoundsUnpadded()
    {
        // 글자 자리 상자가 3:1 안이라 그대로 보냄 — 지울 네모는 그 안
        var plan = Tight("z001");

        Assert.Equal(new Rect(984, 0, 447, 1296), plan.Crop);
        Assert.Equal(new Rect(1008, 0, 406, 1292), plan.Window);
    }

    [Fact]
    public void TightPlan_Z003_WidthPaddedTo3To1AroundTheZone()
    {
        // 글자 자리 상자가 3:1보다 길어 폭만 3:1까지 넓힘 — 쪽 끝에 안 닿아 가운데에 둠
        var plan = Tight("z003");

        Assert.Equal(new Rect(61, 137, 251, 752), plan.Crop);
        Assert.Equal(new Rect(92, 159, 188, 710), plan.Window);
    }

    [Fact]
    public void TightPlan_Z135_HeightPaddedTo3To1AroundTheZone()
    {
        // 가로 제목의 글자 자리 상자가 3:1보다 넓어 높이만 3:1까지 높임 — 쪽 아래 끝에 안 닿아 가운데에 둠
        var plan = Tight("z135");

        Assert.Equal(new Rect(30, 1682, 1086, 362), plan.Crop);
        Assert.Equal(new Rect(51, 1772, 1043, 182), plan.Window);
    }

    [Fact]
    public void Mask_WithAWiderMarginFloor_OpensThatMuchAroundASmallBox()
    {
        // 보낸 상자를 통째로 글자 자리로 쓸 때 — 작은 상자(60×30px)도 바닥만큼 둘레를 엶
        var box = new SfxBox(300, 300, 300, 100);   // 200×300 쪽의 (60,90)–(120,120)

        using var narrow = TitleZone.Mask([box], box, 200, 300)!;
        using var wide = TitleZone.Mask([box], box, 200, 300, 32)!;

        Assert.Equal((60 + 2 * 12) * (30 + 2 * 12), 200 * 300 - Cv2.CountNonZero(narrow));
        Assert.Equal((60 + 2 * 32) * (30 + 2 * 32), 200 * 300 - Cv2.CountNonZero(wide));
        Assert.Equal(new Rect(28, 58, 124, 94), TitleZone.Bounds([box], box, 200, 300, 32));
        Assert.Equal(new Rect(48, 78, 84, 54), TitleZone.Bounds([box], box, 200, 300));
    }

    [Fact]
    public void OpenRing_OpensABandAroundTheBox_AndNothingElse()
    {
        // 다 가린 200×300 쪽에서 상자 (60,90)–(120,120) 둘레 10px 띠만 엶 (모서리까지) — 상자 안과 띠 밖은 그대로
        var box = new SfxBox(300, 300, 300, 100);
        using var mask = new Mat(300, 200, MatType.CV_8UC1, Scalar.All(255));

        var outer = TitleZone.OpenRing(mask, box, 200, 300, 10);

        Assert.Equal(new Rect(50, 80, 80, 50), outer);
        Assert.Equal(80 * 50 - 60 * 30, 200 * 300 - Cv2.CountNonZero(mask));
        // 네 변과 네 모서리
        Assert.All(new[] { (55, 100), (125, 100), (90, 85), (90, 125), (52, 82), (128, 82), (52, 128), (128, 128) }, p => Assert.True(Open(mask, p.Item1, p.Item2), $"{p}"));
        // 상자 안·띠 밖
        Assert.All(new[] { (60, 90), (119, 119), (90, 105), (49, 100), (130, 100), (90, 79), (90, 130) }, p => Assert.False(Open(mask, p.Item1, p.Item2), $"{p}"));
    }

    [Fact]
    public void OpenRing_AtThePageCorner_ClampedToThePage()
    {
        var box = new SfxBox(0, 0, 300, 100);   // 200×300 쪽의 (0,0)–(60,30)
        using var mask = new Mat(300, 200, MatType.CV_8UC1, Scalar.All(255));

        Assert.Equal(new Rect(0, 0, 70, 40), TitleZone.OpenRing(mask, box, 200, 300, 10));
        Assert.Equal(70 * 40 - 60 * 30, 200 * 300 - Cv2.CountNonZero(mask));
    }
}
