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
    internal sealed record Patch(Mat Toned, Mat Opacity, int Changed) : IDisposable
    {
        public void Dispose() { Toned.Dispose(); Opacity.Dispose(); }
    }

    /// <summary>받은 그림을 원본과 견줘 허용한 자리 안에서 바뀐 곳만 고름</summary>
    /// <param name="original">보낸 조각 (BGR)</param>
    /// <param name="received">받은 조각 (BGR, 같은 크기)</param>
    /// <param name="allowed">바꿔도 되는 자리 (8UC1, 255)</param>
    /// <returns>붙일 것 (바뀐 곳이 없어도 돌려줌 — Changed 0)</returns>
    internal static Patch Compose(Mat original, Mat received, Mat allowed)
    {
        var toned = MatchTone(original, received, allowed);
        try
        {
            using var diff = MaxDiff(original, toned);
            using var fine = new Mat();
            using var coarse = new Mat();
            Cv2.Blur(diff, fine, new Size(3, 3));
            Cv2.Blur(diff, coarse, new Size(7, 7));
            double fineCut = Threshold(fine, allowed, FineFloor), coarseCut = Threshold(coarse, allowed, CoarseFloor);
            using var overFine = new Mat();
            using var overCoarse = new Mat();
            Cv2.Threshold(fine, overFine, fineCut, 255, ThresholdTypes.Binary);
            Cv2.Threshold(coarse, overCoarse, coarseCut, 255, ThresholdTypes.Binary);
            using var changed = new Mat();
            Cv2.BitwiseAnd(overFine, overCoarse, changed);
            changed.ConvertTo(changed, MatType.CV_8UC1);
            Cv2.BitwiseAnd(changed, allowed, changed);
            int count = Cv2.CountNonZero(changed);
            return new Patch(toned, Feather(changed, allowed), count);
        }
        catch
        {
            toned.Dispose();
            throw;
        }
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

    /// <summary>허용 밖 표본으로 차이 문턱을 정함 — max(바닥, 중앙값 + 3 × (75분위 − 중앙값))</summary>
    private static double Threshold(Mat value, Mat allowed, int floor)
    {
        var samples = new List<float>();
        int rows = value.Rows, cols = value.Cols;
        int step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)rows * cols / SampleBudget)));
        for (int y = 0; y < rows; y += step)
            for (int x = 0; x < cols; x += step)
                if (allowed.At<byte>(y, x) == 0) samples.Add(value.At<float>(y, x));
        if (samples.Count < MinSamples) return floor;
        samples.Sort();
        double median = samples[samples.Count / 2], upper = samples[samples.Count * 3 / 4];
        return Math.Max(floor, median + 3 * (upper - median));
    }

    /// <summary>받은 그림의 밝기를 허용 밖의 원본에 맞춤 (채널마다 밝기 띠 셋의 중앙값을 잇는 꺾은선)</summary>
    private static Mat MatchTone(Mat original, Mat received, Mat allowed)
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
                if (allowed.At<byte>(y, x) != 0) continue;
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

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
