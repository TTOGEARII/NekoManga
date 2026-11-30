using NekoManga.Core.Decensor;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>SDXL에 보낼 창 하나 (그림 좌표의 창 + 이 창이 맡은 구멍)</summary>
/// <remarks>창이 1024라 다른 묶음의 구멍이 걸쳐 들어오는데, 그것까지 그리면 구멍 한가운데에 이음매가 생기므로 구멍을 창마다 따로 듦</remarks>
/// <param name="Hole">이 창이 맡은 구멍 (창 크기 마스크, 255 = 다시 그릴 자리)</param>
internal sealed record TextRegenWindow(RegenWindow Window, Mat Hole) : IDisposable
{
    /// <summary>구멍 마스크를 해제함</summary>
    public void Dispose() => Hole.Dispose();
}

/// <summary>글자 지운 자리 다시 그리기의 계산 쪽: 대상 마스크를 SDXL에 보낼 창으로 묶고 컬러 쪽을 가림</summary>
/// <remarks>대상 마스크는 EmbeddedTranslator가 남긴 <c>.textregen.png</c>. 그리는 길은 <see cref="PipelineRunner.TextRegenAsync"/>, 대상을 고르는 기준은 <see cref="Engine.BubbleSolver.RegenStats"/></remarks>
internal static class TextRegenPlan
{
    /// <summary>마스크를 이 px만큼 (2×+1 타원) 불려 한 블록의 획을 한 덩어리로 봄 (글자마다 창을 안 만들려고)</summary>
    /// <remarks>불린 상자를 그대로 묶음의 상자로 씀 (여유)</remarks>
    internal const int MergePx = 15;
    /// <summary>쪽 평균 채도(B·G·R 최대−최소)가 이보다 크면 컬러 쪽 (흑백 스캔 0~2, 채색 결과 12 이상 사이)</summary>
    /// <remarks>기본 프롬프트가 흑백용이라 컬러 쪽엔 회색 조각이 생김</remarks>
    internal const double ColorPageChroma = 6.0;

    /// <summary>대상 마스크를 보낼 창들로 묶음 (위에서 아래, 왼쪽에서 오른쪽)</summary>
    /// <remarks>합친 상자의 긴 변이 <c>cropSize / 1.6</c> 이하면 한 창으로 묶음 (창이 cropSize로 유지돼 줄이지 않고 감).
    /// 혼자서 넘는 블록은 제 창을 갖고 줄여 보냄 (재생성과 같은 규칙). 창 수가 곧 시간임.
    /// 창마다 제 묶음의 구멍만 듦 (<see cref="TextRegenWindow"/>), 호출자가 해제</remarks>
    /// <param name="regenMask">대상 마스크 (255 = 다시 그릴 자리)</param>
    /// <param name="img">그림 크기</param>
    /// <param name="cropSize">창 한 변 (px)</param>
    /// <returns>창 목록, 빈 마스크면 빈 목록</returns>
    internal static List<TextRegenWindow> WindowsFor(Mat regenMask, Size img, int cropSize)
    {
        var windows = new List<TextRegenWindow>();
        if (regenMask.Empty() || Cv2.CountNonZero(regenMask) == 0) return windows;
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * MergePx + 1, 2 * MergePx + 1));
        using var grown = new Mat();
        Cv2.Dilate(regenMask, grown, kernel);
        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(grown, labels, stats, cent, PixelConnectivity.Connectivity8);
        var boxes = new List<(int Label, Rect Box)>();
        for (int i = 1; i < n; i++)
            boxes.Add((i, new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height))));

        int limit = (int)(cropSize / 1.6);   // 한 묶음 상자의 긴 변 한도
        var groups = new List<(Rect Box, List<int> Labels)>();
        // 위에서 아래로 훑으며 합친 상자가 한도 안이면 같은 묶음
        foreach (var (label, b) in boxes.OrderBy(b => b.Box.Y).ThenBy(b => b.Box.X))
        {
            int at = groups.FindIndex(g => { var u = g.Box.Union(b); return Math.Max(u.Width, u.Height) <= limit; });
            if (at >= 0) { groups[at].Labels.Add(label); groups[at] = (groups[at].Box.Union(b), groups[at].Labels); }
            else groups.Add((b, [label]));
        }
        foreach (var (box, labelsOfGroup) in groups)
        {
            var w = RegenCrop.WindowFor(box, img, cropSize);
            // 구멍 = 창 안에서 이 묶음의 덩어리(불린 성분)에 드는, 불리기 전 마스크의 픽셀
            var hole = new Mat(w.Window.Height, w.Window.Width, MatType.CV_8UC1, Scalar.Black);
            using (var lab = new Mat(labels, w.Window)) using (var one = new Mat())
                foreach (int label in labelsOfGroup)
                {
                    Cv2.InRange(lab, new Scalar(label), new Scalar(label), one);
                    Cv2.BitwiseOr(hole, one, hole);
                }
            using (var src = new Mat(regenMask, w.Window)) Cv2.BitwiseAnd(hole, src, hole);
            windows.Add(new TextRegenWindow(w, hole));
        }
        return windows;
    }

    /// <summary>컬러 쪽인지 (한 채널 그림은 아님)</summary>
    /// <returns>컬러 쪽이면 true</returns>
    internal static bool IsColorPage(Mat bgr) => bgr.Channels() >= 3 && PipelineRunner.MeanChroma(bgr, null) > ColorPageChroma;
}

/// <summary>글자 자리를 그린 결과의 '빈 조각' 판정 (구멍의 조각이 제 둘레보다 눈에 띄게 흰지)</summary>
/// <remarks>재생성의 흰 조각 검사(<see cref="RegenWhiteCheck"/>: 흰 비율 ≥ 0.6 = 실패)를 그대로 쓰지 않음: 글자 자리 바탕은 속도선·빗금처럼 원래 흰 종이가 대부분이라
/// 제대로 그려도 0.6을 넘어 헛되이 다시 그리고, '덜 흰 것 고르기'가 먹칠 많은 결과를 고름. 그래서 조각 바로 밖(원본 그대로인 자리)과 견줌</remarks>
internal static class TextRegenCheck
{
    /// <summary>조각의 흰 비율이 둘레의 흰 비율보다 이만큼 넘게 크면 빈 조각 (그림 있는 바탕인데 흰 칠로 메워진 것)</summary>
    internal const double BlankExcess = 0.15;
    /// <summary>둘레 = 조각 밖 (붙이는 범위 + 이 거리) px 사이의 고리</summary>
    internal const int RimInner = 2, RimOuter = 10;
    /// <summary>다시 그린 것이 낫다고 보려면 흰 초과분의 합이 이만큼은 작아야 함 (소수점 차이로 먹칠 많은 결과로 갈아타지 않게)</summary>
    internal const double ExcessMargin = 0.02;

    /// <summary>구멍의 조각마다 (그린 결과에서 조각 안의 흰 비율, 그리기 전 그림에서 조각 둘레 고리의 흰 비율)을 잼</summary>
    /// <remarks>조각은 8연결, <see cref="RegenWhiteCheck.MinPiecePx"/> 이상. 흰 = 회색 ≥ <see cref="RegenWhiteCheck.WhiteLevel"/>. 세 그림은 같은 크기 (창 크기)여야 함.
    /// 고리는 조각에서 skip + <see cref="RimInner"/>~<see cref="RimOuter"/>px 떨어진 자리 (구멍 바로 밖은 SDXL이 같이 다시 그려 흰 칠이 번지므로 결과와 견주면 빈 조각을 못 잡음).
    /// 고리에서 다른 조각은 뺌. 고리가 없으면 (그림을 꽉 채운 조각) 둘레 = 조각 값 (빈 조각으로 안 침)</remarks>
    /// <param name="result">그린 결과</param>
    /// <param name="original">그리기 전 그림</param>
    /// <param name="skip">조각 바로 밖에서 건너뛸 거리 (붙이는 범위, <c>PipelineRunner.TextRegenPasteReach</c>)</param>
    /// <returns>조각마다 (Hole, Rim) 흰 비율, 라벨 순</returns>
    internal static List<(double Hole, double Rim)> PieceStats(Mat result, Mat original, Mat hole, int skip)
    {
        using var gray = result.Channels() == 1 ? result.Clone() : result.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var grayBefore = original.Channels() == 1 ? original.Clone() : original.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var bin = hole.Threshold(127, 255, ThresholdTypes.Binary);
        using var notHole = new Mat();
        Cv2.BitwiseNot(bin, notHole);
        using var white = gray.Threshold(RegenWhiteCheck.WhiteLevel - 1, 255, ThresholdTypes.Binary);   // Threshold는 초과만 흰으로 쳐서 -1
        using var whiteBefore = grayBefore.Threshold(RegenWhiteCheck.WhiteLevel - 1, 255, ThresholdTypes.Binary);
        using var labels = new Mat(); using var stats = new Mat(); using var cent = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(bin, labels, stats, cent, PixelConnectivity.Connectivity8);
        skip = Math.Max(0, skip);
        using var outerKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * (skip + RimOuter) + 1, 2 * (skip + RimOuter) + 1));
        using var innerKernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * (skip + RimInner) + 1, 2 * (skip + RimInner) + 1));
        var bounds = new Rect(0, 0, bin.Cols, bin.Rows);
        var list = new List<(double Hole, double Rim)>();
        for (int i = 1; i < n; i++)
        {
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Area) < RegenWhiteCheck.MinPiecePx) continue;
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            int pad = skip + RimOuter + 1;
            var roi = new Rect(box.X - pad, box.Y - pad, box.Width + 2 * pad, box.Height + 2 * pad) & bounds;
            using var lab = new Mat(labels, roi); using var piece = new Mat();
            Cv2.InRange(lab, new Scalar(i), new Scalar(i), piece);
            using var far = new Mat(); using var near = new Mat(); using var rim = new Mat();
            Cv2.Dilate(piece, far, outerKernel);
            Cv2.Dilate(piece, near, innerKernel);
            Cv2.Subtract(far, near, rim);
            using (var others = new Mat(notHole, roi)) Cv2.BitwiseAnd(rim, others, rim);   // 고리에서 다른 조각은 뺌
            using var w = new Mat(white, roi); using var hit = new Mat();
            Cv2.BitwiseAnd(w, piece, hit);
            double inHole = Cv2.CountNonZero(hit) / (double)Cv2.CountNonZero(piece);
            int rimPx = Cv2.CountNonZero(rim);
            double around = inHole;
            // 고리가 없으면 (꽉 찬 조각) 둘레 = 조각 값
            if (rimPx > 0)
            {
                using var wb = new Mat(whiteBefore, roi);
                Cv2.BitwiseAnd(wb, rim, hit);
                around = Cv2.CountNonZero(hit) / (double)rimPx;
            }
            list.Add((inHole, around));
        }
        return list;
    }

    /// <summary>빈 조각의 수를 셈</summary>
    /// <param name="stats">조각별 (Hole, Rim) 흰 비율</param>
    /// <returns>빈 조각 수</returns>
    internal static int BlankCount(IReadOnlyList<(double Hole, double Rim)> stats) => stats.Count(p => p.Hole - p.Rim > BlankExcess && p.Hole >= BlankMinWhite);

    /// <summary>빈 조각의 하한 흰 비율: 구멍이 거의 다 흰 것 (흰 칠로 메워짐), 이보다 낮으면 둘레보다 희어도 뭔가 그린 것</summary>
    /// <remarks>걸친 구멍 (흰 풍선과 먹칠 사이, 제대로 그려도 반쯤 흼)은 둘레가 먹 쪽에 치우치기만 해도 걸려 헛되이 다시 그리게 됨</remarks>
    internal const double BlankMinWhite = 0.85;

    /// <summary>다시 그린 결과가 지금 것보다 나은지 (빈 조각이 적거나, 같으면 흰 초과분의 합이 <see cref="ExcessMargin"/> 넘게 작으면)</summary>
    /// <remarks>둘레보다 검게 그린 것은 점수가 안 됨 (초과분 0), 먹칠 많은 쪽을 안 고르게</remarks>
    /// <param name="candidate">다시 그린 결과의 조각 통계</param>
    /// <param name="best">지금까지 최선의 조각 통계</param>
    /// <returns>다시 그린 쪽이 낫다면 true</returns>
    internal static bool IsBetter(IReadOnlyList<(double Hole, double Rim)> candidate, IReadOnlyList<(double Hole, double Rim)> best)
    {
        int bc = BlankCount(candidate), bb = BlankCount(best);
        if (bc != bb) return bc < bb;   // 빈 조각 수가 다르면 적은 쪽
        // 초과분은 거의 다 흰 조각에서만 셈 (걸친 구멍처럼 반쯤 흰 조각이 더 검게 그려졌다고 점수를 주지 않게)
        static double Excess(IReadOnlyList<(double Hole, double Rim)> s) => s.Where(p => p.Hole >= BlankMinWhite).Sum(p => Math.Max(0, p.Hole - p.Rim));
        return Excess(candidate) < Excess(best) - ExcessMargin;
    }
}
