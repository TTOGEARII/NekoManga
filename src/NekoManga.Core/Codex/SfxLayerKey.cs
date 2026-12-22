using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>받은 효과음 그림의 단색 바탕을 걷어 투명한 레이어로 만듦 (Carrot removeLetteringMatte·assertTransparentLettering 그대로 — 제목·그림 속 글 레이어만 섞인 가장자리를 더 풂)</summary>
internal static class SfxLayerKey
{
    /// <summary>레이어 PNG의 용량 한도</summary>
    internal const int MaxPngBytes = 5_999_980;

    private const int MinStrength = 96;
    private const double MinAlpha = 0.12;
    /// <summary>가장자리를 풀 때 팔레트로 쓸 가장 흔한 색 묶음 수</summary>
    private const int PaletteSize = 12;
    /// <summary>팔레트 색과 바탕을 잇는 선에서 이만큼(RGB 거리) 안이면 그 섞임으로 봄</summary>
    private const double MaxResidual = 18;

    /// <summary>단색 바탕을 걷음</summary>
    /// <param name="image">받은 그림 (BGR 또는 BGRA)</param>
    /// <param name="matteChannel">바탕 채널 (0=R 1=G 2=B)</param>
    /// <param name="unmixEdges">바탕 채널이 낮은 글자색(분홍 등)이 바탕과 섞인 가장자리도 다시 풀지 (제목·그림 속 글 레이어 — 효과음은 안 풂)</param>
    /// <returns>BGRA 레이어 (부르는 쪽이 해제)</returns>
    /// <exception cref="SfxDrawException">그림이 비었거나 바탕을 못 찾았거나 글자·투명 바탕 가운데 하나가 없음</exception>
    internal static Mat Key(Mat image, int matteChannel, bool unmixEdges = false)
    {
        if (image.Empty()) throw new SfxDrawException(Loc.T("받은 효과음 그림이 비었다냥."));
        var bgra = new Mat();
        try
        {
            if (image.Channels() == 4) image.CopyTo(bgra);
            else Cv2.CvtColor(image, bgra, image.Channels() == 1 ? ColorConversionCodes.GRAY2BGRA : ColorConversionCodes.BGR2BGRA);
            if (bgra.Depth() != MatType.CV_8U) throw new SfxDrawException(Loc.T("받은 효과음 그림이 비었다냥."));
            // 섞인 비율은 걷기 전의 색으로 셈
            using var observed = unmixEdges ? bgra.Clone() : null;
            var matte = Remove(bgra, matteChannel);
            if (observed != null && matte != null) Unmix(bgra, observed, matte, matteChannel);
            return bgra;
        }
        catch
        {
            bgra.Dispose();
            throw;
        }
    }

    /// <summary>레이어를 PNG로 묶음</summary>
    /// <exception cref="SfxDrawException">용량 한도를 넘음</exception>
    internal static byte[] Encode(Mat bgra, int maxBytes = MaxPngBytes)
    {
        Cv2.ImEncode(".png", bgra, out var bytes);
        if (bytes.Length > maxBytes) throw new SfxDrawException(Loc.T("효과음 그림이 저장 한도를 넘었다냥."));
        return bytes;
    }

    /// <summary>바탕색을 귀퉁이에서 읽어 픽셀마다 알파를 매기고 섞인 바탕색을 뺌</summary>
    /// <returns>걷은 바탕색 (BGR), 바탕색이 없어 그대로 둔 그림이면 null</returns>
    private static unsafe int[]? Remove(Mat bgra, int matteChannel)
    {
        // BGRA에서의 채널 자리
        int c = 2 - matteChannel, o1 = c == 0 ? 1 : 0, o2 = c == 2 ? 1 : 2;
        int w = bgra.Cols, h = bgra.Rows;
        byte* data = bgra.DataPointer;
        long step = bgra.Step();
        byte* Px(int x, int y) => data + y * step + x * 4L;

        // 알파가 있는 귀퉁이 가운데 바탕 기운이 가장 센 것 (같으면 왼쪽 위부터)
        byte* corner = null;
        int best = int.MinValue;
        foreach (var (x, y) in new[] { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1) })
        {
            byte* p = Px(x, y);
            if (p[3] == 0) continue;
            int excess = p[c] - Math.Max(p[o1], p[o2]);
            if (excess > best) { best = excess; corner = p; }
        }
        int[] matte = corner == null ? [0, 0, 0] : [corner[0], corner[1], corner[2]];
        int strength = matte[c] - Math.Max(matte[o1], matte[o2]);

        bool transparent = false, visible = false;
        if (strength < MinStrength)
        {
            // 바탕색이 없으면 이미 투명한 그림일 때만 그대로 씀
            for (int y = 0; y < h; y++)
            {
                byte* p = Px(0, y);
                for (int x = 0; x < w; x++, p += 4) { transparent |= p[3] == 0; visible |= p[3] > 127; }
            }
            if (!transparent) throw new SfxDrawException(Loc.T("효과음 그림의 단색 바탕을 못 찾았다냥."));
        }
        else
        {
            for (int y = 0; y < h; y++)
            {
                byte* p = Px(0, y);
                for (int x = 0; x < w; x++, p += 4)
                {
                    int excess = Math.Max(0, p[c] - Math.Max(p[o1], p[o2]));
                    double raw = Math.Max(0, 1 - (double)excess / strength);
                    double alpha = raw < MinAlpha ? 0 : raw;
                    int a = (int)Math.Floor(p[3] * alpha + 0.5);
                    if (a == 0)
                    {
                        p[0] = p[1] = p[2] = p[3] = 0;
                        transparent = true;
                        continue;
                    }
                    p[3] = (byte)a;
                    // 섞여 든 바탕색을 빼 글자색을 되돌림
                    for (int k = 0; k < 3; k++)
                        p[k] = (byte)Math.Clamp((int)Math.Floor((p[k] - matte[k] * (1 - alpha)) / alpha + 0.5), 0, 255);
                    visible |= a > 127;
                }
            }
        }
        if (!transparent || !visible) throw new SfxDrawException(Loc.T("효과음 그림에 투명한 바탕과 글자가 둘 다 있어야 한다냥."));
        return strength < MinStrength ? null : matte;
    }

    /// <summary>바탕 채널이 낮은 글자색이 바탕과 섞인 가장자리를 다시 풂 — 안쪽의 불투명한 색들로 팔레트를 짓고, 픽셀마다 팔레트 색과 바탕의 섞임으로 보는 설명 가운데 가장 옅은 섞임을 씀</summary>
    /// <param name="bgra">바탕을 걷은 레이어 (고침)</param>
    /// <param name="observed">걷기 전의 같은 그림 (BGRA)</param>
    /// <param name="matte">걷은 바탕색 (BGR)</param>
    /// <param name="matteChannel">바탕 채널 (0=R 1=G 2=B)</param>
    private static unsafe void Unmix(Mat bgra, Mat observed, int[] matte, int matteChannel)
    {
        int c = 2 - matteChannel, o1 = c == 0 ? 1 : 0, o2 = c == 2 ? 1 : 2;
        int w = bgra.Cols, h = bgra.Rows;
        // 투명 픽셀 바로 곁은 아직 섞였을 수 있어 팔레트에서 뺌
        using var near = new Mat();
        using (var alpha = new Mat())
        using (var clear = new Mat())
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)))
        {
            Cv2.ExtractChannel(bgra, alpha, 3);
            Cv2.Compare(alpha, Scalar.All(0), clear, CmpTypes.EQ);
            Cv2.Dilate(clear, near, kernel);
        }
        byte* kd = bgra.DataPointer, od = observed.DataPointer, nd = near.DataPointer;
        long ks = bgra.Step(), os = observed.Step(), ns = near.Step();
        // 불투명하고 바탕 기운이 없는 걷기 전 색을 채널마다 거칠게 묶어 셈
        var count = new int[4096];
        var sum = new long[4096 * 3];
        for (int y = 0; y < h; y++)
        {
            byte* k = kd + y * ks, o = od + y * os, n = nd + y * ns;
            for (int x = 0; x < w; x++, k += 4, o += 4, n++)
            {
                if (k[3] != 255 || *n != 0 || o[c] > Math.Max(o[o1], o[o2])) continue;
                int bin = (o[0] >> 4) << 8 | (o[1] >> 4) << 4 | o[2] >> 4;
                count[bin]++;
                for (int j = 0; j < 3; j++) sum[bin * 3 + j] += o[j];
            }
        }
        // 가장 흔한 묶음들의 평균색 (바탕색에서 본 방향)과 그 길이의 제곱
        var palette = Enumerable.Range(0, count.Length).Where(b => count[b] > 0).OrderByDescending(b => count[b]).ThenBy(b => b).Take(PaletteSize)
            .Select(b =>
            {
                double q0 = (double)sum[b * 3] / count[b] - matte[0], q1 = (double)sum[b * 3 + 1] / count[b] - matte[1], q2 = (double)sum[b * 3 + 2] / count[b] - matte[2];
                return (Q0: q0, Q1: q1, Q2: q2, Norm: q0 * q0 + q1 * q1 + q2 * q2);
            })
            .ToArray();
        for (int y = 0; y < h; y++)
        {
            byte* k = kd + y * ks, o = od + y * os;
            for (int x = 0; x < w; x++, k += 4, o += 4)
            {
                if (k[3] == 0) continue;
                double p0 = o[0] - matte[0], p1 = o[1] - matte[1], p2 = o[2] - matte[2], limit = k[3] / 255.0, best = double.PositiveInfinity;
                // 팔레트 색과 바탕을 잇는 선 가까이 있고 지금 알파보다 옅은 섞임 가운데 가장 옅은 것
                foreach (var q in palette)
                {
                    if (q.Norm == 0) continue;
                    double t = (p0 * q.Q0 + p1 * q.Q1 + p2 * q.Q2) / q.Norm;
                    if (t <= 0 || t >= limit || t >= best) continue;
                    double r0 = p0 - t * q.Q0, r1 = p1 - t * q.Q1, r2 = p2 - t * q.Q2;
                    if (r0 * r0 + r1 * r1 + r2 * r2 <= MaxResidual * MaxResidual) best = t;
                }
                if (double.IsPositiveInfinity(best)) continue;
                int a = (int)Math.Floor(o[3] * best + 0.5);
                // 아주 옅은 섞임은 투명
                if (best < MinAlpha || a == 0)
                {
                    k[0] = k[1] = k[2] = k[3] = 0;
                    continue;
                }
                k[3] = (byte)a;
                for (int j = 0; j < 3; j++)
                    k[j] = (byte)Math.Clamp((int)Math.Floor((o[j] - matte[j] * (1 - best)) / best + 0.5), 0, 255);
            }
        }
    }
}
