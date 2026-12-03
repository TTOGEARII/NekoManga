using NekoManga.Core.Decensor;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;
using static NekoManga.Core.Tests.SeeThroughTests;

namespace NekoManga.Core.Tests;

/// <summary>재생성 계획이 비치는 덧칠을 다루는 법(RegenRegion.BuildRegions·Build·LiftOf, PipelineRunner.RegenPlanFor) —
/// 덧칠 조각은 지우지 않고 부위로 넓히지도 않으며 걷을 자리와 세기를 들고 간다. 곁의 막대·손으로 칠한 자리는 전처럼 지운다.</summary>
public class RegenSeeThroughPlanTests
{
    private const int W = 1000, H = 1400;
    private static readonly Point Center = new(500, 700);
    private static readonly Size Radii = new(120, 76);

    private static Mat Veil() => EllipseMask(W, H, Center, Radii, 15);
    private static Mat Grown(Mat m, int px)
    {
        var g = new Mat();
        using var k = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * px + 1, 2 * px + 1));
        Cv2.Dilate(m, g, k);
        return g;
    }
    private static int Count(Mat a, Mat b) { using var x = new Mat(); Cv2.BitwiseAnd(a, b, x); return Cv2.CountNonZero(x); }
    private static List<RegenRegionInfo> Plan(Mat mask, IReadOnlyList<BodyPart>? parts = null, Mat? lift = null, Mat? detected = null, int liftGrow = 0, int splitReach = -1) =>
        RegenRegion.BuildRegions(mask, parts ?? [], 0.10, 0.6, new Size(W, H), 1024, 0.12, splitReach: splitReach, lift: lift, liftK: 0.52, detected: detected, liftGrow: liftGrow);
    private static void Drop(List<RegenRegionInfo> plan) { foreach (var r in plan) r.Dispose(); }

    [Fact]
    public void BuildRegions_PieceThatIsTheLift_IsSeeThrough_RegionStaysTight_NothingErased()
    {
        using var veil = Veil(); using var mask = Grown(veil, 1);
        var part = new BodyPart(BodyPartDetector.ClsPenis, 0.9f, new Rect(300, 500, 400, 400));   // 조각과 겹치는 큰 부위 상자 — 보통은 이만큼 넓혀 그림
        var plan = Plan(mask, [part], veil);
        try
        {
            var r = Assert.Single(plan);
            Assert.True(r.SeeThrough);
            Assert.Equal(0, Cv2.CountNonZero(r.Erase));
            Assert.NotNull(r.Lift);
            Assert.Equal(Cv2.CountNonZero(veil), Count(r.Lift!, veil));
            Assert.Equal(0.52, r.LiftK);
            using var tight = Grown(mask, RegenRegion.SeeThroughMargin + 1);
            Assert.True(Cv2.CountNonZero(r.Region) <= Cv2.CountNonZero(tight), "덧칠 조각이 부위 상자로 넓어짐");
            Assert.Equal(Cv2.CountNonZero(mask), Count(r.Region, mask));
            Assert.Equal(RegenKind.Male, r.Sex);   // 태그는 전처럼 부위 감지로
        }
        finally { Drop(plan); }
    }

    [Fact]
    public void BuildRegions_LiftOnOnePiece_LeavesTheOtherPieceAsBefore()
    {
        var bar = new Rect(150, 200, 160, 30);
        using var veil = Veil(); using var mask = Grown(veil, 1);
        mask.Rectangle(bar, Scalar.White, -1);
        using var onlyBar = RectMask(W, H, bar);
        var withLift = Plan(mask, lift: veil, splitReach: 16); var alone = Plan(onlyBar, splitReach: 16);   // 떨어진 자리는 따로(붙이는 범위가 안 겹침)
        try
        {
            Assert.Equal(2, withLift.Count);
            var b = withLift.Single(r => !r.SeeThrough); var a = Assert.Single(alone);
            using var dr = new Mat(); Cv2.BitwiseXor(b.Region, a.Region, dr);
            using var de = new Mat(); Cv2.BitwiseXor(b.Erase, a.Erase, de);
            Assert.Equal(0, Cv2.CountNonZero(dr)); Assert.Equal(0, Cv2.CountNonZero(de));
            Assert.Null(b.Lift);
        }
        finally { Drop(withLift); Drop(alone); }
    }

    [Fact]
    public void BuildRegions_LooseRingAroundTheLift_IsNotErased_ButAPieceReachingFarBeyondIsErasedFromTheMarginOut()
    {
        // 헐렁한 손칠·여유(px)로 덧칠 둘레에 생긴 테는 멀쩡한 그림 — 안 지움. 덧칠에서 멀리(붓 반지름쯤 넘게) 뻗은 조각은 일부러 칠한 자리라 전처럼 지움
        using var veil = Veil();
        using var ring = Grown(veil, 20);
        var loose = Plan(ring, lift: veil);
        using var far = Grown(veil, 20);
        far.Rectangle(new Rect(600, 680, 180, 40), Scalar.White, -1);   // 덧칠 오른쪽으로 100px 넘게 뻗은 손칠
        var reaching = Plan(far, lift: veil);
        using var wide = Grown(veil, 60);
        var known = Plan(wide, lift: veil, liftGrow: 60);                // 결과 창의 여유(px)로 넓어진 것은 그만큼 더 봐줌
        var unknown = Plan(wide, lift: veil);                            // 넓힌 줄 모르면 멀리 칠한 자리로 봄
        try
        {
            var l = Assert.Single(loose);
            Assert.True(l.SeeThrough); Assert.Equal(0, Cv2.CountNonZero(l.Erase));
            var r = Assert.Single(reaching);
            Assert.False(r.SeeThrough);
            using var keep = Grown(veil, RegenRegion.SeeThroughMargin);
            Assert.Equal(0, Count(r.Erase, keep));                       // 덧칠과 그 둘레 8px은 안 지움
            using var tail = RectMask(W, H, new Rect(700, 680, 80, 40));
            Assert.Equal(Cv2.CountNonZero(tail), Count(r.Erase, tail));   // 멀리 뻗은 자리는 지움
            var k = Assert.Single(known);
            Assert.True(k.SeeThrough); Assert.Equal(0, Cv2.CountNonZero(k.Erase));
            var u = Assert.Single(unknown);
            Assert.False(u.SeeThrough); Assert.True(Cv2.CountNonZero(u.Erase) > 0);
        }
        finally { Drop(loose); Drop(reaching); Drop(known); Drop(unknown); }
    }

    [Fact]
    public void BuildRegions_DetectedBarTouchingTheVeil_IsErased_TheVeilIsNot()
    {
        var bar = new Rect(600, 690, 120, 26);   // 덧칠 오른쪽 끝에 걸친 막대 — 한 조각으로 이어짐
        using var veil = Veil(); using var mask = Grown(veil, 1);
        mask.Rectangle(bar, Scalar.White, -1);
        using var detected = RectMask(W, H, bar);
        using var liftOnly = new Mat(); using var notBar = new Mat();
        Cv2.BitwiseNot(detected, notBar); Cv2.BitwiseAnd(veil, notBar, liftOnly);   // 종류 지도에서는 막대 자리가 막대로 적힘
        var plan = Plan(mask, lift: liftOnly, detected: detected);
        try
        {
            var r = Assert.Single(plan);
            Assert.False(r.SeeThrough);
            Assert.Equal(0, Count(r.Erase, liftOnly));
            Assert.True(Count(r.Erase, detected) >= 0.95 * Cv2.CountNonZero(detected), "덧칠에 닿은 막대가 덜 지워짐");
            Assert.Equal(Cv2.CountNonZero(liftOnly), Count(r.Lift!, liftOnly));
        }
        finally { Drop(plan); }
    }

    [Fact]
    public void BuildRegions_MergedRegions_CarryEveryLift_AndAreSeeThroughOnlyWhenAllPiecesAre()
    {
        using var a = EllipseMask(W, H, new Point(420, 700), new Size(60, 40)); using var b = EllipseMask(W, H, new Point(600, 700), new Size(60, 40));
        using var both = new Mat(); Cv2.BitwiseOr(a, b, both);
        var twoVeils = Plan(both, lift: both);          // 가까운 두 조각은 한 영역으로 합쳐짐(창이 서로를 덮음)
        var veilAndBar = Plan(both, lift: a);
        try
        {
            var v = Assert.Single(twoVeils);
            Assert.True(v.SeeThrough);
            Assert.Equal(Cv2.CountNonZero(both), Count(v.Lift!, both));
            var m = Assert.Single(veilAndBar);
            Assert.False(m.SeeThrough);
            Assert.Equal(Cv2.CountNonZero(a), Cv2.CountNonZero(m.Lift!));
            Assert.Equal(Cv2.CountNonZero(b), Count(m.Erase, b));
        }
        finally { Drop(twoVeils); Drop(veilAndBar); }
        // 걷을 자리가 뒤 조각에만 있어도 합친 영역이 들고 감
        var barAndVeil = Plan(both, lift: b);
        try
        {
            var m = Assert.Single(barAndVeil);
            Assert.False(m.SeeThrough);
            Assert.NotNull(m.Lift);
            Assert.Equal(Cv2.CountNonZero(b), Count(m.Lift!, b));
            Assert.Equal(0.52, m.LiftK);
        }
        finally { Drop(barAndVeil); }
    }

    [Fact]
    public void Build_SeeThroughPiece_IsNotWidenedToThePart()
    {
        using var veil = Veil(); using var mask = Grown(veil, 1);
        var part = new Rect(300, 500, 400, 400);
        using var plain = RegenRegion.Build(mask, [part], 0.10, 0.6);
        using var seeThrough = RegenRegion.Build(mask, [part], 0.10, 0.6, veil);
        using var tight = Grown(mask, RegenRegion.SeeThroughMargin + 1);
        Assert.True(Cv2.CountNonZero(plain) > 2 * Cv2.CountNonZero(tight));
        Assert.True(Cv2.CountNonZero(seeThrough) <= Cv2.CountNonZero(tight));
        Assert.Equal(Cv2.CountNonZero(mask), Count(seeThrough, mask));
    }

    [Fact]
    public void LiftOf_IsTheVeilKindInsideTheMask()
    {
        using var kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        kinds.Rectangle(new Rect(100, 100, 200, 100), new Scalar(CensorKind.SeeThrough), -1);
        kinds.Rectangle(new Rect(500, 100, 200, 100), new Scalar(CensorKind.Bar), -1);
        using var mask = RectMask(W, H, new Rect(100, 100, 100, 100));   // 사용자가 덧칠 조각의 오른쪽 반을 지움
        mask.Rectangle(new Rect(500, 100, 200, 100), Scalar.White, -1);
        using var lift = RegenRegion.LiftOf(mask, kinds);
        Assert.NotNull(lift);
        Assert.Equal(100 * 100, Cv2.CountNonZero(lift!));
        Assert.Equal(255, lift.At<byte>(150, 150)); Assert.Equal(0, lift.At<byte>(150, 250)); Assert.Equal(0, lift.At<byte>(150, 600));
        Assert.Null(RegenRegion.LiftOf(mask, null));
        using var onlyBar = RectMask(W, H, new Rect(500, 100, 200, 100));
        Assert.Null(RegenRegion.LiftOf(onlyBar, kinds));
        // 종류 지도의 크기가 다르면(마스크를 그림 크기로 맞춘 경우) 마스크 크기로 맞춰 봄
        using var half = new Mat(); Cv2.Resize(kinds, half, new Size(W / 2, H / 2), 0, 0, InterpolationFlags.Nearest);
        using var lift2 = RegenRegion.LiftOf(mask, half);
        Assert.NotNull(lift2);
        Assert.InRange(Cv2.CountNonZero(lift2!), 9600, 10400);
    }

    // ── 러너: 종류 지도·찾기로 걷을 자리를 정하고 세기를 잼 ──

    private static PipelineRunner Runner(TempDir t, string mode = "ComfyRegen", bool on = true)
    {
        var s = EnginelessSettings(t);
        s.DecensorMode = mode; s.RegenSeeThrough = on;
        return new PipelineRunner(s);
    }

    private static Mat KindsWith(Mat veil)
    {
        var kinds = new Mat(H, W, MatType.CV_8UC1, Scalar.Black);
        kinds.SetTo(new Scalar(CensorKind.SeeThrough), veil);
        return kinds;
    }

    [Fact]
    public void RegenPlanFor_KindsMarkTheVeil_PlanCarriesTheLiftAndItsMeasuredStrength()
    {
        using var t = new TempDir(); using var runner = Runner(t);
        using var page = Page(); using var veil = Veil(); using var img = Veiled(page, veil, 0.52);
        using var mask = Grown(veil, 1); using var kinds = KindsWith(mask);
        var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
        try
        {
            var r = Assert.Single(plan);
            Assert.True(r.SeeThrough);
            Assert.InRange(r.LiftK, 0.49, 0.55);
            Assert.Equal(0, Cv2.CountNonZero(r.Erase));
            Assert.Equal(Cv2.CountNonZero(mask), Cv2.CountNonZero(r.Lift!));
        }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_VeilTheUserRemovedFromTheMask_IsNotLifted()
    {
        using var t = new TempDir(); using var runner = Runner(t);
        using var page = Page(); using var veil = Veil(); using var img = Veiled(page, veil, 0.52);
        using var kinds = KindsWith(veil);
        using var mask = RectMask(W, H, new Rect(150, 200, 160, 30));   // 검토에서 덧칠 조각을 지우고 다른 자리만 남김
        var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
        try { var r = Assert.Single(plan); Assert.Null(r.Lift); Assert.False(r.SeeThrough); Assert.True(Cv2.CountNonZero(r.Erase) > 0); }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_NoKinds_FindsTheVeilUnderAPaintedPiece_AndErasesOnlyWhatIsPaintedBeyondIt()
    {
        // 종류 지도가 없는 길(결과물에 직접 칠한 마스크): 칠한 조각 안에서 덧칠을 찾아 걷고, 덧칠 밖으로 넉넉히 칠한 데는 전처럼 지움
        using var t = new TempDir(); using var runner = Runner(t);
        using var page = Page(); using var veil = Veil(); using var img = Veiled(page, veil, 0.52);
        using var painted = EllipseMask(W, H, Center, new Size(160, 110), 15);
        var plan = runner.RegenPlanFor(img, painted, null);
        try
        {
            var r = Assert.Single(plan);
            Assert.NotNull(r.Lift);
            Assert.True(IoU(r.Lift!, veil) >= 0.85, $"IoU {IoU(r.Lift, veil):F3}");
            Assert.InRange(r.LiftK, 0.49, 0.55);
            Assert.False(r.SeeThrough);
            Assert.Equal(0, Count(r.Erase, r.Lift));
        }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_PaintedPieceThatOnlyTouchesAVeil_DoesNotLiftIt()
    {
        // 종류 지도 없는 길: 칠한 조각이 곁의 덧칠에 살짝 걸쳤을 뿐이면(덧칠의 절반도 안 덮음) 그 덧칠은 사용자가 고른 것이 아님
        using var t = new TempDir(); using var runner = Runner(t);
        using var page = Page(); using var veil = Veil(); using var img = Veiled(page, veil, 0.52);
        using var painted = RectMask(W, H, new Rect(600, 690, 120, 40));
        var plan = runner.RegenPlanFor(img, painted, null);
        try { var r = Assert.Single(plan); Assert.Null(r.Lift); Assert.Equal(Cv2.CountNonZero(painted), Cv2.CountNonZero(r.Erase)); }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_SettingOff_HasNoLift_AndErasesThePieceAsBefore()
    {
        using var t = new TempDir(); using var runner = Runner(t, on: false);
        using var page = Page(); using var veil = Veil(); using var img = Veiled(page, veil, 0.52);
        using var mask = Grown(veil, 1); using var kinds = KindsWith(mask);
        var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds);
        try { var r = Assert.Single(plan); Assert.Null(r.Lift); Assert.False(r.SeeThrough); Assert.Equal(Cv2.CountNonZero(mask), Cv2.CountNonZero(r.Erase)); }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_PictureAlreadyLifted_KeepsThePieceSeeThrough_WithNoStrengthToLiftBy()
    {
        // 채색 뒤 그림에서 시작한 다시 렌더링: 덧칠은 이미 걷혔다 — 조각을 통째로 지우지 않되(비치는 조각) 또 걷지는 않게 세기 0
        using var t = new TempDir(); using var runner = Runner(t);
        using var page = Page(); using var veil = Veil();
        using var mask = Grown(veil, 1); using var kinds = KindsWith(mask);
        var plan = runner.RegenPlanFor(page, mask, null, kinds: kinds);
        try { var r = Assert.Single(plan); Assert.True(r.SeeThrough); Assert.NotNull(r.Lift); Assert.Equal(0, r.LiftK); }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_NoKinds_LooselyPaintedVeil_IsLifted_AndNothingIsErased()
    {
        // 감지가 놓친 덧칠을 손으로 헐렁하게 칠한 경우: 덧칠만 걷고 둘레의 멀쩡한 그림은 안 지움
        using var t = new TempDir(); using var runner = Runner(t);
        using var page = Page(); using var veil = Veil(); using var img = Veiled(page, veil, 0.52);
        using var painted = EllipseMask(W, H, Center, new Size(140, 96), 15);   // 덧칠보다 사방 20px 넓게
        var plan = runner.RegenPlanFor(img, painted, null);
        try
        {
            var r = Assert.Single(plan);
            Assert.True(r.SeeThrough);
            Assert.Equal(0, Cv2.CountNonZero(r.Erase));
            Assert.True(IoU(r.Lift!, veil) >= 0.85, $"IoU {IoU(r.Lift!, veil):F3}");
            Assert.InRange(r.LiftK, 0.49, 0.55);
        }
        finally { Drop(plan); }
    }

    [Fact]
    public void RegenPlanFor_BarMarkedInsideTheVeil_StaysToBeErased_EvenWhenTheVeilIsFoundAgain()
    {
        // 감지가 덧칠 안의 불투명 막대를 막대로 적어 둔 쪽: 계획 단계가 그 막대 조각을 씨앗으로 덧칠을 다시 찾아도(앞서 잰 세기가 있을 때) 막대는 걷을 자리가 아니라 지울 자리
        using var t = new TempDir();
        var s = EnginelessSettings(t);
        s.DecensorMode = "ComfyRegen"; s.RegenSeeThrough = true;
        using var runner = new PipelineRunner(s) { DetectorOverride = (_, _) => null, VeilSeedsOverride = _ => [new Rect(380, 600, 240, 200)] };
        using var page = Page(); using var veil = Veil(); using var clean = Veiled(page, veil, 0.52);
        for (int i = 0; i < 3; i++)   // 그 폴더에서 덧칠이 세 쪽 확인됨 → 앞서 잰 세기가 생김
        {
            using var m = runner.DetectCensorMask(clean, null, out _, out var k0, veilGroup: "G");
            k0?.Dispose();
        }
        Assert.NotNull(runner.VeilTopFor("G"));
        using var img = clean.Clone();
        var bar = new Rect(440, 690, 120, 30);
        img.Rectangle(bar, Scalar.Black, -1);
        using var mask = Grown(veil, 1);
        using var kinds = KindsWith(mask);
        kinds.Rectangle(bar, new Scalar(CensorKind.Bar), -1);
        var plan = runner.RegenPlanFor(img, mask, null, kinds: kinds, veilGroup: "G");
        try
        {
            var r = Assert.Single(plan);
            using var barMask = RectMask(W, H, bar);
            Assert.True(Count(r.Erase, barMask) >= 0.95 * bar.Width * bar.Height, $"덧칠 안의 막대가 지울 자리에서 빠짐: {Count(r.Erase, barMask)}px");
            Assert.Equal(0, r.Lift == null ? 0 : Count(r.Lift, barMask));
        }
        finally { Drop(plan); }
    }
}
