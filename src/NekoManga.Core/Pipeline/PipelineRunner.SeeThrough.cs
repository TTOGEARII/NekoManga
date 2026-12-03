using NekoManga.Core.Decensor;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

// 비치는 덧칠(반투명한 검은 검열)을 감지 결과에 더함 — 재생성 모드에서만 (SeeThrough)
public partial class PipelineRunner
{
    /// <summary>시험용: 덧칠을 찾을 씨앗 상자를 부위 감지 모델 대신 줌</summary>
    internal Func<Mat, IReadOnlyList<Rect>>? VeilSeedsOverride { get; set; }

    /// <summary>납작한 검정(불투명 막대)의 밝기 상한</summary>
    internal const int SolidBlack = 16;

    /// <summary>원고 폴더마다 확인된 쪽들의 꼭대기 밝기 (한 작품의 덧칠 세기는 같음)</summary>
    private readonly Dictionary<string, List<int>> _veilTops = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>감지가 비치는 덧칠을 찾는가 (재생성 모드 + 설정 켬 + 검은 막대를 찾는 대상)</summary>
    internal bool SeeThroughOn()
    {
        // 비치는 검열은 검은 반투명 막대 — 흰 막대·색·모자이크만 고른 원고에서는 안 찾음
        return settings.DecensorMode == "ComfyRegen" && settings.RegenSeeThrough && settings.DecensorTarget is not ("WhiteBar" or "Color" or "Mosaic");
    }

    /// <summary>그 묶음(원고 폴더)에서 앞서 잰 꼭대기 밝기의 가운데값</summary>
    /// <returns>확인된 쪽이 셋 이상이면 가운데값, 아니면 null (첫 쪽이 오검출이어도 뒤 쪽을 막지 않게)</returns>
    internal int? VeilTopFor(string? group)
    {
        lock (_veilTops)
        {
            if (!_veilTops.TryGetValue(group ?? "", out var tops) || tops.Count < 3) return null;
            return tops.OrderBy(t => t).ElementAt(tops.Count / 2);
        }
    }

    private void NoteVeilTop(string? group, int top)
    {
        lock (_veilTops)
        {
            if (!_veilTops.TryGetValue(group ?? "", out var tops)) _veilTops[group ?? ""] = tops = [];
            tops.Add(top);
        }
    }

    /// <summary>덧칠을 찾을 씨앗: 임계 이상의 부위 상자 (모델이 없으면 빈 목록)</summary>
    private IReadOnlyList<Rect> VeilSeeds(Mat img)
    {
        if (VeilSeedsOverride != null) return VeilSeedsOverride(img);
        var detector = new BodyPartDetector(_onnx);
        if (!detector.IsReady) return [];
        return detector.Detect(img, (float)settings.RegenRegionConf)
            .Where(p => p.Cls is BodyPartDetector.ClsPenis or BodyPartDetector.ClsPussy).Select(p => p.Box).ToList();
    }

    /// <summary>감지 마스크에 비치는 덧칠을 더함</summary>
    /// <param name="mask">감지기가 준 마스크 (없으면 null) — 덧칠이 있으면 그 자리에서 고쳐 돌려줌</param>
    /// <param name="kinds">종류 지도 — 덧칠 자리를 <see cref="CensorKind.SeeThrough"/>로 적음 (없던 쪽은 새로 만들고 있던 자리는 막대로 둠)</param>
    /// <param name="extraSeeds">더 볼 자리 (감지기가 색조로 뺀 막대 인스턴스의 상자)</param>
    /// <param name="group">앞서 잰 세기를 나눠 쓰는 묶음 (원고 폴더)</param>
    /// <returns>덧칠을 더한 마스크, 덧칠이 없으면 받은 것 그대로</returns>
    internal Mat? AddSeeThrough(Mat img, Mat? mask, ref Mat? kinds, ref string summary, IReadOnlyList<Rect>? extraSeeds, string? group)
    {
        SeeThrough.Found? hit;
        try
        {
            var seeds = new List<Rect>(VeilSeeds(img));
            if (mask != null) seeds.AddRange(RegenRegion.Pieces(mask));
            if (extraSeeds != null) seeds.AddRange(extraSeeds);
            hit = SeeThrough.Find(img, seeds, VeilTopFor(group));
        }
        catch { hit = null; }   // 덧칠 찾기(부위 감지·그림 분석)의 실패는 치명적이지 않음 — 덧칠 없이 전처럼 진행
        using var found = hit;
        if (found == null) return mask;
        NoteVeilTop(group, found.Top);

        bool hadKinds = kinds != null;
        var result = mask ?? new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black);
        kinds ??= new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black);
        using var gray = img.Channels() == 1 ? img.Clone() : img.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var solid = new Mat();
        Cv2.Threshold(gray, solid, SolidBlack, 255, ThresholdTypes.BinaryInv);
        if (mask != null)
        {
            if (!hadKinds) kinds.SetTo(new Scalar(CensorKind.Bar), mask);   // 종류를 모르는 감지 자리는 막대로 (옛 사이드카와 같은 뜻)
            DropLoosePieces(result, kinds, found.Mask, solid, settings.DecensorMaskGrow);
        }
        // 가장자리의 번진 픽셀까지 덮게 1px 불림
        using var veil = new Mat();
        using (var three = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3))) Cv2.Dilate(found.Mask, veil, three);
        result.SetTo(Scalar.White, veil);
        // 덧칠 안에 감지기가 잡은 납작한 검정(불투명 막대)은 제 종류로 둠 — 걷어도 검정이라 지우고 그려야 함. 나머지 덧칠 자리는 덧칠로
        using var bar = new Mat();
        Cv2.InRange(kinds, new Scalar(CensorKind.Bar), new Scalar(CensorKind.Legacy), bar);
        Cv2.BitwiseAnd(bar, solid, bar);
        Cv2.BitwiseNot(bar, bar);
        Cv2.BitwiseAnd(veil, bar, veil);
        kinds.SetTo(new Scalar(CensorKind.SeeThrough), veil);
        summary += Loc.F($" + 비치는 검열 {found.Items.Count}");
        return result;
    }

    /// <summary>재생성이 걷을 자리와 세기를 정함 — 종류 지도에 덧칠로 적힌 자리(마스크에 남은 것) + 남은 조각에서 새로 찾은 덧칠</summary>
    /// <param name="kinds">종류 지도 (없으면 찾기에만 기댐: 결과물에 직접 칠한 마스크)</param>
    /// <returns>Lift: 걷을 자리(마스크 크기, 없으면 null), K: 세기(못 재면 0 — 걷지 않음), Detected: 감지기가 막대·모자이크·보완으로 적은 자리(종류 지도가 없으면 null). 받은 쪽이 치움</returns>
    private (Mat? Lift, double K, Mat? Detected) LiftFor(Mat img, Mat mask, Mat? kinds, string? group)
    {
        Mat? km = null;
        try
        {
            if (kinds != null && !kinds.Empty())
                km = kinds.Size() == mask.Size() ? kinds : kinds.Resize(mask.Size(), 0, 0, InterpolationFlags.Nearest);
            Mat? detected = null;
            if (km != null)
            {
                detected = new Mat();
                Cv2.InRange(km, new Scalar(CensorKind.Bar), new Scalar(CensorKind.Legacy), detected);
            }
            var lift = RegenRegion.LiftOf(mask, km);
            double foundK = 0, k = 0;
            try
            {
                // 종류 지도에 덧칠로 안 적힌 조각에서 더 찾음 (손으로 칠한 자리·종류 지도 없는 길)
                using (var rest = mask.Clone())
                {
                    if (lift != null) rest.SetTo(Scalar.Black, lift);
                    var seeds = RegenRegion.Pieces(rest).ToList();
                    using var found = seeds.Count > 0 ? SeeThrough.Find(img, seeds, VeilTopFor(group)) : null;
                    if (found != null)
                    {
                        foundK = found.K;
                        // 마스크에 든 덧칠만: 덩어리의 절반 이상이 마스크와 겹쳐야 함 (사용자가 검토에서 뺀 덧칠은 안 걷음)
                        foreach (var veil in found.Items)
                        {
                            using var blob = new Mat(found.Mask, veil.Box); using var m = new Mat(mask, veil.Box); using var both = new Mat();
                            Cv2.BitwiseAnd(blob, m, both);
                            if (Cv2.CountNonZero(both) < 0.5 * Cv2.CountNonZero(blob)) continue;
                            // 감지기가 막대·모자이크로 적은 픽셀은 걷을 자리가 아님 — 덩어리는 '꼭대기보다 어두운 것'이라 덧칠 안의 검은 막대도 들어 있음
                            if (detected != null)
                            {
                                using var d = new Mat(detected, veil.Box); using var notDetected = new Mat();
                                Cv2.BitwiseNot(d, notDetected);
                                Cv2.BitwiseAnd(both, notDetected, both);
                            }
                            if (Cv2.CountNonZero(both) == 0) continue;
                            lift ??= new Mat(mask.Size(), MatType.CV_8UC1, Scalar.Black);
                            using var dst = new Mat(lift, veil.Box);
                            Cv2.BitwiseOr(dst, both, dst);
                        }
                    }
                }
                // 세기는 그 자리의 경계에서 다시 잼 — 못 재면 찾기의 값, 그 묶음의 앞서 잰 값. 다 없으면 0(걷지 않음)
                if (lift != null) k = SeeThrough.Measure(img, lift) ?? (foundK > 0 ? foundK : VeilTopFor(group) is int top ? top / 255.0 : 0);
            }
            catch { lift?.Dispose(); lift = null; k = 0; }   // 그림 분석의 실패는 치명적이지 않음 — 걷을 자리 없이 전처럼(지우고 그림) 진행
            return (lift, lift != null ? k : 0, detected);
        }
        finally { if (km != null && !ReferenceEquals(km, kinds)) km.Dispose(); }
    }

    /// <summary>덧칠을 헐렁하게 덮은 감지 조각을 뺌 — 감지기는 덧칠을 실제보다 넓게 잡음 (덧칠 마스크가 갈음)</summary>
    /// <param name="solid">납작한 검정 픽셀 (회색 16 이하)</param>
    /// <param name="grow">감지기가 조각을 불린 px (설정의 마스크 여유) — 검정의 몫은 그만큼 깎은 자리에서 잼</param>
    /// <remarks>막대로 잡힌 조각이고, 절반 이상이 덧칠 둘레(12px) 안이고, 납작한 검정이 30% 미만일 때만: 곁의 진짜 막대·모자이크는 남김</remarks>
    private static void DropLoosePieces(Mat mask, Mat kinds, Mat veil, Mat solid, int grow)
    {
        using var near = new Mat();
        using (var ell = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(25, 25))) Cv2.Dilate(veil, near, ell);
        using var bars = new Mat();
        Cv2.InRange(kinds, new Scalar(CensorKind.Bar), new Scalar(CensorKind.Bar), bars);
        using var shave = grow > 0 ? Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * grow + 1, 2 * grow + 1)) : null;
        using var labels = new Mat(); using var stats = new Mat(); using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
        for (int i = 1; i < n; i++)
        {
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            int area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            using var lab = new Mat(labels, box); using var piece = new Mat();
            Cv2.InRange(lab, new Scalar(i), new Scalar(i), piece);
            using var inNear = new Mat(); using var asBar = new Mat();
            using (var nearRoi = new Mat(near, box)) Cv2.BitwiseAnd(piece, nearRoi, inNear);
            using (var barRoi = new Mat(bars, box)) Cv2.BitwiseAnd(piece, barRoi, asBar);
            // 막대로 잡힌 조각만 (모자이크·보완 조각은 덧칠이 갈음할 것이 아님), 절반 이상이 덧칠 둘레일 때만
            if (Cv2.CountNonZero(asBar) < 0.5 * area || Cv2.CountNonZero(inNear) < 0.5 * area) continue;
            // 납작한 검정의 몫은 감지기가 불린 만큼 깎은 자리에서 잼 — 가는 막대는 불린 조각에서 몫이 묽어짐
            using var core = new Mat();
            if (shave != null) Cv2.Erode(piece, core, shave, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));   // 상자 밖은 조각이 아님(0)으로 보고 깎음
            else piece.CopyTo(core);
            if (Cv2.CountNonZero(core) == 0) piece.CopyTo(core);
            using var inSolid = new Mat();
            using (var solidRoi = new Mat(solid, box)) Cv2.BitwiseAnd(core, solidRoi, inSolid);
            if (Cv2.CountNonZero(inSolid) >= 0.3 * Cv2.CountNonZero(core)) continue;
            using var maskRoi = new Mat(mask, box); using var kindsRoi = new Mat(kinds, box);
            maskRoi.SetTo(Scalar.Black, piece);
            kindsRoi.SetTo(Scalar.Black, piece);
        }
    }

    /// <summary>학습 재료로 쓸 마스크: 덧칠 자리를 뺀 사본 (전용 AI가 배우는 종류가 아님)</summary>
    internal static Mat WithoutSeeThrough(Mat mask, Mat? kinds)
    {
        var copy = mask.Clone();
        if (kinds == null || kinds.Empty() || kinds.Size() != mask.Size()) return copy;
        using var veil = new Mat();
        Cv2.InRange(kinds, new Scalar(CensorKind.SeeThrough), new Scalar(CensorKind.SeeThrough), veil);
        copy.SetTo(Scalar.Black, veil);
        return copy;
    }
}
