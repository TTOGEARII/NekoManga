using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

// 번역본의 말풍선 옮기기: 두 판의 밝기 틀 맞추기 (검정이 뜬 판 ↔ 새까만 판)
internal static partial class EditionOverlay
{
    /// <summary>밝기 틀을 잴 때 같은 그림으로 보는 밝기 차 (이보다 다르면 글·검열 자국)</summary>
    private const int ToneSpan = 64;
    /// <summary>밝기 칸을 믿는 최소 픽셀 수</summary>
    private const int ToneSamples = 200;
    /// <summary>밝기 틀이 다르다고 보는 평균 밝기 차 (이 아래면 같은 틀)</summary>
    internal const double ToneMin = 6;

    /// <summary>주는 쪽 밝기를 받는 쪽 밝기로 옮기는 표를 구함</summary>
    /// <remarks>판마다 검정·흰색의 높이가 다르면 같은 그림도 차이로 보임. 글이 달라도 흔들리지 않게 같은 그림인 픽셀만 봄</remarks>
    /// <param name="basePage">받는 쪽</param>
    /// <param name="donorPage">겹쳐 맞춘 주는 쪽 (같은 크기)</param>
    /// <param name="valid">주는 쪽 그림이 있는 자리 (null이면 전부)</param>
    /// <returns>밝기 256칸의 표. 틀이 같거나 컬러 쪽이면 null</returns>
    internal static byte[]? ToneCurve(Mat basePage, Mat donorPage, Mat? valid)
    {
        // 컬러 쪽은 밝기 하나로 못 옮김
        if (IsColorPage(basePage) || IsColorPage(donorPage)) return null;
        using var a = ToGray(basePage);
        using var b = ToGray(donorPage);
        if (a.Size() != b.Size()) return null;
        Cv2.GaussianBlur(a, a, new Size(0, 0), 1.0);
        Cv2.GaussianBlur(b, b, new Size(0, 0), 1.0);
        // 밝기가 ToneSpan 안으로 가까운 픽셀(같은 그림)만으로 밝기 칸마다 받는 쪽 밝기를 모음
        var histB = new long[256];
        var joint = new int[256, 256];
        int rows = a.Rows, cols = a.Cols;
        unsafe
        {
            for (int y = 0; y < rows; y++)
            {
                byte* pa = (byte*)a.Ptr(y);
                byte* pb = (byte*)b.Ptr(y);
                byte* pv = valid == null ? null : (byte*)valid.Ptr(y);
                for (int x = 0; x < cols; x++)
                {
                    if (pv != null && pv[x] == 0) continue;
                    histB[pb[x]]++;
                    if (Math.Abs(pa[x] - pb[x]) <= ToneSpan) joint[pb[x], pa[x]]++;
                }
            }
        }
        long total = histB.Sum();
        if (total == 0) return null;
        // 칸마다 가운뎃값 (표본이 적은 칸은 건너뜀)
        var median = new double[256];
        var known = new List<int>();
        for (int v = 0; v < 256; v++)
        {
            long count = 0;
            for (int u = 0; u < 256; u++) count += joint[v, u];
            if (count < ToneSamples) continue;
            long half = 0;
            for (int u = 0; u < 256; u++)
            {
                half += joint[v, u];
                if (half * 2 >= count) { median[v] = u; break; }
            }
            known.Add(v);
        }
        if (known.Count < 2) return null;
        // 표본이 적은 칸은 이웃 칸 사이를 곧게 잇고, 끝 밖은 끝 칸의 차이를 그대로 씀
        var curve = new double[256];
        for (int v = 0, at = 0; v < 256; v++)
        {
            while (at + 1 < known.Count && known[at + 1] <= v) at++;
            int lo = known[at];
            if (v <= known[0]) curve[v] = v + (median[known[0]] - known[0]);
            else if (at + 1 >= known.Count) curve[v] = v + (median[lo] - lo);
            else
            {
                int hi = known[at + 1];
                curve[v] = median[lo] + (median[hi] - median[lo]) * (v - lo) / (hi - lo);
            }
        }
        // 칸마다의 흔들림을 고르고 (이웃 ±3칸 평균) 뒤집히지 않게 함
        var lut = new byte[256];
        double last = 0, apartSum = 0;
        for (int v = 0; v < 256; v++)
        {
            double sum = 0;
            int n = 0;
            for (int k = Math.Max(0, v - 3); k <= Math.Min(255, v + 3); k++) { sum += curve[k]; n++; }
            last = Math.Max(last, Math.Clamp(sum / n, 0, 255));
            lut[v] = (byte)Math.Round(last);
            apartSum += histB[v] * Math.Abs(lut[v] - v);
        }
        // 틀이 거의 같으면 안 건드림
        return apartSum / total < ToneMin ? null : lut;
    }

    /// <summary>밝기 표를 거꾸로 뒤집음 (받는 쪽 밝기 → 주는 쪽 밝기)</summary>
    /// <param name="lut">뒤집히지 않는 밝기 표</param>
    /// <returns>거꾸로 된 표</returns>
    internal static byte[] InverseTone(byte[] lut)
    {
        var inv = new byte[256];
        for (int u = 0, v = 0; u < 256; u++)
        {
            // 그 밝기에 가장 가까운 칸
            while (v < 255 && Math.Abs(lut[v + 1] - u) <= Math.Abs(lut[v] - u)) v++;
            inv[u] = (byte)v;
        }
        return inv;
    }

    /// <summary>그림의 밝기를 표대로 옮긴 사본을 만듦</summary>
    /// <param name="img">그림 (1·3·4채널)</param>
    /// <param name="lut">밝기 표</param>
    /// <returns>새 그림 (호출자가 해제)</returns>
    internal static Mat WithTone(Mat img, byte[] lut)
    {
        var o = new Mat();
        Cv2.LUT(img, lut, o);
        return o;
    }
}
