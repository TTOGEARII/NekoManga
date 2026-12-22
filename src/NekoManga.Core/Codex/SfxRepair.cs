using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>Codex가 지워 돌려준 조각에서 실제로 바뀐 자리만 골라 붙일 불투명도를 지음 (Carrot codexRepairTone·Difference의 톤 맞춤·차이 문턱·페더)</summary>
internal static class SfxRepair
{
    private const int FineFloor = 24, CoarseFloor = 14, ToneGap = 24, ToneMinSamples = 24, MinSamples = 32, SampleBudget = 12000;

    /// <summary>붙일 그림과 불투명도</summary>
    /// <param name="Toned">톤을 원본에 맞춘 받은 그림 (BGR)</param>
    /// <param name="Opacity">붙일 세기 (8UC1, 0 = 원본 그대로)</param>
    /// <param name="Changed">바뀐 픽셀 수</param>
    /// <param name="Fine">3×3 차의 소음 문턱</param>
    /// <param name="Coarse">7×7 차의 소음 문턱</param>
    internal sealed record Patch(Mat Toned, Mat Opacity, int Changed, double Fine, double Coarse) : IDisposable
    {
        public void Dispose() { Toned.Dispose(); Opacity.Dispose(); }
    }

    /// <summary>받은 그림을 원본과 견줘 허용한 자리 안에서 바뀐 곳만 고름</summary>
    /// <param name="original">보낸 조각 (BGR)</param>
    /// <param name="received">받은 조각 (BGR, 같은 크기)</param>
    /// <param name="allowed">바꿔도 되는 자리 (8UC1, 255)</param>
    /// <param name="excluded">톤 맞춤에서 뺄 자리 (8UC1, 0 아니면 뺌)</param>
    /// <param name="unknown">근거로 안 쓸 자리 (8UC1, 0 아니면 뺌 — 톤·소음 표본에서 빼고 그 자리의 차는 0으로 보고 불투명도도 그 자리로 안 번짐), 없으면 null</param>
    /// <returns>붙일 것 (바뀐 곳이 없어도 돌려줌 — Changed 0)</returns>
    internal static Patch Compose(Mat original, Mat received, Mat allowed, Mat excluded, Mat? unknown = null)
    {
        var toned = MatchTone(original, received, excluded, unknown);
        try
        {
            var (changed, fineCut, coarseCut) = Changes(original, toned, allowed, unknown);
            using (changed)
            {
                int count = Cv2.CountNonZero(changed);
                if (unknown == null) return new Patch(toned, Feather(changed, allowed), count, fineCut, coarseCut);
                // 모르는 자리는 허용 밖으로 봐 불투명도가 그 띠로 번지지 않게 함
                using var edge = allowed.Clone();
                edge.SetTo(Scalar.All(0), unknown);
                return new Patch(toned, Feather(changed, edge), count, fineCut, coarseCut);
            }
        }
        catch
        {
            toned.Dispose();
            throw;
        }
    }

    /// <summary>톤을 맞추지 않고 바뀐 자리만 (자리 맞추기에서 뺄 자리를 정할 때 — Carrot codexRepairDifference의 seed)</summary>
    /// <param name="unknown">근거로 안 쓸 자리 (8UC1, 0 아니면 뺌), 없으면 null</param>
    /// <returns>바뀐 자리 (8UC1, 255, 호출자가 해제)</returns>
    internal static Mat Seed(Mat original, Mat generated, Mat allowed, Mat? unknown = null) => Changes(original, generated, allowed, unknown).Changed;

    /// <summary>허용 자리 안에서 두 크기로 흐린 차가 둘 다 허용 밖 표본의 소음 문턱을 넘는 곳</summary>
    /// <returns>(바뀐 자리 8UC1 255, 3×3 문턱, 7×7 문턱)</returns>
    private static (Mat Changed, double Fine, double Coarse) Changes(Mat original, Mat generated, Mat allowed, Mat? unknown)
    {
        using var diff = MaxDiff(original, generated);
        // 모르는 자리의 차는 0으로 봄 — 문턱 표본과 곁의 바뀐 자리로 안 번지게
        if (unknown != null) diff.SetTo(Scalar.All(0), unknown);
        using var fine = new Mat();
        using var coarse = new Mat();
        Cv2.Blur(diff, fine, new Size(3, 3));
        Cv2.Blur(diff, coarse, new Size(7, 7));
        double fineCut = Threshold(fine, allowed, FineFloor, unknown), coarseCut = Threshold(coarse, allowed, CoarseFloor, unknown);
        using var overFine = new Mat();
        using var overCoarse = new Mat();
        Cv2.Threshold(fine, overFine, fineCut, 255, ThresholdTypes.Binary);
        Cv2.Threshold(coarse, overCoarse, coarseCut, 255, ThresholdTypes.Binary);
        var changed = new Mat();
        try
        {
            Cv2.BitwiseAnd(overFine, overCoarse, changed);
            changed.ConvertTo(changed, MatType.CV_8UC1);
            Cv2.BitwiseAnd(changed, allowed, changed);
        }
        catch
        {
            changed.Dispose();
            throw;
        }
        return (changed, fineCut, coarseCut);
    }

    /// <summary>채널마다 가장 큰 차 (32F)</summary>
    private static Mat MaxDiff(Mat a, Mat b)
    {
        using var abs = new Mat();
        Cv2.Absdiff(a, b, abs);
        var parts = abs.Split();
        try
        {
            using var most = new Mat();
            Cv2.Max(parts[0], parts[1], most);
            Cv2.Max(most, parts[2], most);
            var f = new Mat();
            most.ConvertTo(f, MatType.CV_32FC1);
            return f;
        }
        finally { foreach (var p in parts) p.Dispose(); }
    }

    /// <summary>허용 밖 표본(모르는 자리는 뺌)으로 차이 문턱을 정함 — max(바닥, 중앙값 + 3 × (75분위 − 중앙값))</summary>
    private static double Threshold(Mat value, Mat allowed, int floor, Mat? unknown)
    {
        var samples = new List<float>();
        int rows = value.Rows, cols = value.Cols;
        int step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)rows * cols / SampleBudget)));
        for (int y = 0; y < rows; y += step)
            for (int x = 0; x < cols; x += step)
                if (allowed.At<byte>(y, x) == 0 && (unknown == null || unknown.At<byte>(y, x) == 0)) samples.Add(value.At<float>(y, x));
        if (samples.Count < MinSamples) return floor;
        samples.Sort();
        double median = samples[samples.Count / 2], upper = samples[samples.Count * 3 / 4];
        return Math.Max(floor, median + 3 * (upper - median));
    }

    /// <summary>받은 그림의 밝기를 뺀 자리·모르는 자리 밖의 원본에 맞춤 (채널마다 밝기 띠 셋의 중앙값을 잇는 꺾은선)</summary>
    private static Mat MatchTone(Mat original, Mat received, Mat excluded, Mat? unknown)
    {
        int step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)original.Rows * original.Cols / SampleBudget)));
        var from = new List<byte>[3, 3];
        var to = new List<byte>[3, 3];
        for (int c = 0; c < 3; c++)
            for (int band = 0; band < 3; band++) (from[c, band], to[c, band]) = ([], []);
        int rows = original.Rows, cols = original.Cols;
        for (int y = 0; y < rows; y += step)
            for (int x = 0; x < cols; x += step)
            {
                if (excluded.At<byte>(y, x) != 0 || (unknown != null && unknown.At<byte>(y, x) != 0)) continue;
                var o = original.At<Vec3b>(y, x);
                var r = received.At<Vec3b>(y, x);
                for (int c = 0; c < 3; c++)
                {
                    if (Math.Abs(o[c] - r[c]) > ToneGap) continue;
                    int band = Math.Min(2, o[c] / 85);
                    from[c, band].Add(r[c]);
                    to[c, band].Add(o[c]);
                }
            }
        var channels = received.Split();
        try
        {
            for (int c = 0; c < 3; c++)
            {
                var knots = new List<(double X, double Y)> { (0, 0) };
                for (int band = 0; band < 3; band++)
                {
                    if (from[c, band].Count < ToneMinSamples) continue;
                    from[c, band].Sort();
                    to[c, band].Sort();
                    double x = from[c, band][from[c, band].Count / 2], y = to[c, band][to[c, band].Count / 2];
                    // 끝과 겹치거나 뒤로 가는 매듭은 뺌
                    if (x > knots[^1].X && x < 255) knots.Add((x, y));
                }
                knots.Add((255, 255));
                var lut = new byte[256];
                for (int v = 0, k = 0; v < 256; v++)
                {
                    while (k < knots.Count - 2 && v > knots[k + 1].X) k++;
                    var (x1, y1) = knots[k];
                    var (x2, y2) = knots[k + 1];
                    lut[v] = (byte)Math.Clamp(Math.Round(y1 + (y2 - y1) * (v - x1) / (x2 - x1)), 0, 255);
                }
                using var table = Mat.FromArray(lut);
                Cv2.LUT(channels[c], table, channels[c]);
            }
            var toned = new Mat();
            Cv2.Merge(channels, toned);
            return toned;
        }
        finally { foreach (var ch in channels) ch.Dispose(); }
    }

    /// <summary>바뀐 자리를 조금 넓혀 가장자리를 부드럽게 한 불투명도 (허용 밖으로는 안 번짐)</summary>
    private static Mat Feather(Mat changed, Mat allowed)
    {
        var opacity = new Mat(changed.Size(), MatType.CV_8UC1, Scalar.All(0));
        if (Cv2.CountNonZero(changed) == 0) return opacity;
        int radius = Math.Clamp((int)Math.Round(Math.Min(changed.Rows, changed.Cols) / 70.0), 4, 10);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5));
        using var core = new Mat();
        Cv2.Dilate(changed, core, kernel);
        using var notCore = new Mat();
        Cv2.BitwiseNot(core, notCore);
        using var toCore = new Mat();
        using var toEdge = new Mat();
        Cv2.DistanceTransform(notCore, toCore, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        // 허용 자리가 조각 끝까지 닿아도 끝에서부터 재도록 한 픽셀 테를 둠
        using var padded = new Mat();
        Cv2.CopyMakeBorder(allowed, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        using var edgeAll = new Mat();
        Cv2.DistanceTransform(padded, edgeAll, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        using (var inner = new Mat(edgeAll, new Rect(1, 1, allowed.Cols, allowed.Rows))) inner.CopyTo(toEdge);
        int rows = opacity.Rows, cols = opacity.Cols;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                if (allowed.At<byte>(y, x) == 0) continue;
                double a = Smooth(1 - toCore.At<float>(y, x) / radius) * Smooth(toEdge.At<float>(y, x) / radius);
                if (a > 0) opacity.Set(y, x, (byte)Math.Round(a * 255));
            }
        return opacity;
    }

    /// <summary>맞지 않아도 넣을 때의 불투명도 — 바꿔도 되는 자리에서 모르는 자리를 뺀 곳 전체를 칠하고 그 가장자리에서 안쪽으로 띠 폭만큼만 부드럽게 (그 밖은 0)</summary>
    /// <param name="allowed">바꿔도 되는 자리 (8UC1, 255)</param>
    /// <param name="unknown">근거로 안 쓸 자리 (8UC1, 0 아니면 뺌), 없으면 null</param>
    /// <param name="ramp">가장자리에서 다 불투명해지기까지의 폭 (px)</param>
    /// <param name="pageEdges">쪽 끝에 닿은 조각 끝 — 그쪽은 이을 원고가 없어 가장자리로 안 봄</param>
    /// <returns>불투명도 (8UC1, 호출자가 해제)와 칠할 자리의 픽셀 수</returns>
    internal static (Mat Opacity, int Area) Whole(Mat allowed, Mat? unknown, int ramp, (bool Left, bool Top, bool Right, bool Bottom) pageEdges = default)
    {
        using var area = allowed.Clone();
        if (unknown != null) area.SetTo(Scalar.All(0), unknown);
        var opacity = new Mat(area.Size(), MatType.CV_8UC1, Scalar.All(0));
        try
        {
            // 칠할 자리가 조각 끝까지 닿아도 끝에서부터 재도록 한 픽셀 테를 둠
            using var padded = new Mat();
            Cv2.CopyMakeBorder(area, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
            // 쪽 끝에 닿은 조각 끝은 칠할 자리가 이어지는 것으로 봄 (그쪽 테는 안 잼)
            if (pageEdges.Left) Cv2.Rectangle(padded, new Rect(0, 0, 1, padded.Rows), Scalar.All(255), -1);
            if (pageEdges.Top) Cv2.Rectangle(padded, new Rect(0, 0, padded.Cols, 1), Scalar.All(255), -1);
            if (pageEdges.Right) Cv2.Rectangle(padded, new Rect(padded.Cols - 1, 0, 1, padded.Rows), Scalar.All(255), -1);
            if (pageEdges.Bottom) Cv2.Rectangle(padded, new Rect(0, padded.Rows - 1, padded.Cols, 1), Scalar.All(255), -1);
            using var depth = new Mat();
            Cv2.DistanceTransform(padded, depth, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            int rows = area.Rows, cols = area.Cols;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                    if (area.At<byte>(y, x) != 0) opacity.Set(y, x, (byte)Math.Round(Smooth(depth.At<float>(y + 1, x + 1) / ramp) * 255));
            return (opacity, Cv2.CountNonZero(area));
        }
        catch
        {
            opacity.Dispose();
            throw;
        }
    }

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
