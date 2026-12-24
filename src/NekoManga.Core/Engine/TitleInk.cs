using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>글자 감지 마스크에는 있는데 상자가 없는 글자 덩어리 찾기 — 감지기가 꾸민 제목 글자에 상자를 안 낼 때 제목 묶음에 붙일 것</summary>
internal static class TitleInk
{
    /// <summary>덩어리로 볼 먹의 바닥 = (쪽 짧은 변의 이 비율)² px — 그 아래는 부스러기</summary>
    internal const double MinInkShare = 0.03;
    /// <summary>한 덩어리로 이어 볼 틈의 절반 = 쪽 짧은 변의 이 비율 (획 사이·작은 글자 사이)</summary>
    internal const double CloseShare = 0.008;
    /// <summary>블록 상자 둘레에서 그 블록의 먹으로 치는 여백 (px)</summary>
    internal const int BlockPad = 4;

    /// <summary>입력: 글자 마스크 (쪽 크기 8UC1 — 128 이상이 먹)·블록 상자들 (쪽 픽셀) / 반환: 블록 상자 밖 먹 덩어리의 상자 (위 → 아래, 왼 → 오른)</summary>
    internal static List<Rect> Blobs(Mat mask, IReadOnlyList<Rect> blocks)
    {
        int shortSide = Math.Min(mask.Width, mask.Height);
        int side = (int)Math.Round(MinInkShare * shortSide), minInk = side * side;
        int reach = Math.Max(6, (int)Math.Round(CloseShare * shortSide));
        var page = new Rect(0, 0, mask.Width, mask.Height);
        using var free = new Mat();
        Cv2.Threshold(mask, free, 127, 255, ThresholdTypes.Binary);
        // 블록 상자 안의 먹은 그 블록의 글자
        foreach (var b in blocks)
        {
            var own = new Rect(b.X - BlockPad, b.Y - BlockPad, b.Width + 2 * BlockPad, b.Height + 2 * BlockPad) & page;
            if (own.Width > 0 && own.Height > 0) Cv2.Rectangle(free, own, Scalar.All(0), -1);
        }
        // 가까운 획·작은 글자는 한 덩어리로 이음
        using var closed = new Mat();
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * reach + 1, 2 * reach + 1)))
            Cv2.MorphologyEx(free, closed, MorphTypes.Close, kernel);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(closed, labels, stats, centroids, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var blobs = new List<Rect>();
        for (int i = 1; i < n; i++)
        {
            // 이은 넓이가 바닥보다 작으면 먹도 모자람
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Area) < minInk) continue;
            var box = new Rect(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
            using var own = new Mat();
            using (var part = new Mat(labels, box)) Cv2.InRange(part, new Scalar(i), new Scalar(i), own);
            using (var ink = new Mat(free, box)) Cv2.BitwiseAnd(own, ink, own);
            if (Cv2.CountNonZero(own) < minInk) continue;
            // 상자는 이은 자리가 아니라 먹에 바짝
            var tight = Cv2.BoundingRect(own);
            blobs.Add(new Rect(box.X + tight.X, box.Y + tight.Y, tight.Width, tight.Height));
        }
        return [.. blobs.OrderBy(r => r.Y).ThenBy(r => r.X)];
    }
}
