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
    /// <summary>바탕에서 본 두 팔레트 색의 방향이 이 코사인 이상이면 같은 색으로 봄 (잡음이 한 색을 이웃 묶음으로 가름)</summary>
    private const double SameColourCos = 0.99;
    /// <summary>갇힌 틈의 씨앗이 되는 Carrot 걷기 알파의 한도 — 바탕 기운이 잡음보다 뚜렷해야 함 (칠에 낀 잡음 몇 단계로는 씨앗이 안 됨)</summary>
    private const double SeedAlpha = 0.9;
    /// <summary>갇힌 틈의 씨앗이 되려면 섞임이 Carrot 걷기의 알파보다 이만큼은 옅어야 함 (흰 칠 속의 얼룩은 섞임이 알파와 거의 같아 그대로 둠)</summary>
    private const double SeedGap = 0.1;
    /// <summary>글자 자리만 남길 때 둘레에 두는 여백 (레이어 픽셀)</summary>
    private const int TrimMargin = 4;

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

    /// <summary>입력: 바탕을 걷은 레이어 (BGRA) / 반환: 보이는 픽셀이 있는 자리에 여백을 둔 조각 (사본 — 부르는 쪽이 해제), 보이는 것이 없으면 통째</summary>
    /// <param name="kept">남긴 자리 (레이어 픽셀)</param>
    internal static Mat Trim(Mat bgra, out Rect kept)
    {
        using var alpha = new Mat();
        Cv2.ExtractChannel(bgra, alpha, 3);
        var seen = Cv2.BoundingRect(alpha);
        kept = new Rect(0, 0, bgra.Width, bgra.Height);
        // 보이는 것이 있으면 그 자리에 여백만 (레이어 밖으로는 안 나감)
        if (seen.Width > 0 && seen.Height > 0)
        {
            int x1 = Math.Max(0, seen.X - TrimMargin), y1 = Math.Max(0, seen.Y - TrimMargin);
            int x2 = Math.Min(bgra.Width, seen.X + seen.Width + TrimMargin), y2 = Math.Min(bgra.Height, seen.Y + seen.Height + TrimMargin);
            kept = new Rect(x1, y1, x2 - x1, y2 - y1);
        }
        using var view = new Mat(bgra, kept);
        return view.Clone();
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

    /// <summary>바탕 채널이 낮은 글자색이 바탕과 섞인 가장자리를 다시 풂 — 안쪽의 불투명한 색들로 팔레트를 짓고, 투명 픽셀 곁에서 같은 팔레트 색의 선을 따라 섞임이 옅어지지 않게 이어진 띠의 픽셀만 팔레트 색과 바탕의 섞임으로 보는 설명 가운데 가장 옅은 섞임으로 풂 (띠에 안 닿은 안쪽 칠·다른 색의 섞임으로만 풀리는 칠은 그대로)</summary>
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
        // 픽셀마다 팔레트 색과 바탕을 잇는 선 가까이 있고 지금 알파보다 옅은 섞임 가운데 가장 옅은 것 (없으면 무한)과 그 팔레트 색
        double mm = (double)matte[0] * matte[0] + (double)matte[1] * matte[1] + (double)matte[2] * matte[2];
        var mix = new double[w * h];
        var pick = new int[w * h];
        for (int y = 0; y < h; y++)
        {
            byte* k = kd + y * ks, o = od + y * os;
            for (int x = 0; x < w; x++, k += 4, o += 4)
            {
                double best = double.PositiveInfinity;
                int picked = -1;
                if (k[3] != 0)
                {
                    double p0 = o[0] - matte[0], p1 = o[1] - matte[1], p2 = o[2] - matte[2], limit = k[3] / 255.0;
                    for (int n = 0; n < palette.Length; n++)
                    {
                        var q = palette[n];
                        if (q.Norm == 0) continue;
                        double t = (p0 * q.Q0 + p1 * q.Q1 + p2 * q.Q2) / q.Norm;
                        if (t <= 0 || t >= limit || t >= best) continue;
                        double r0 = p0 - t * q.Q0, r1 = p1 - t * q.Q1, r2 = p2 - t * q.Q2;
                        if (r0 * r0 + r1 * r1 + r2 * r2 <= MaxResidual * MaxResidual) (best, picked) = (t, n);
                    }
                    // 바탕이 비친(반투명으로 걷힌) 픽셀은 팔레트 색이 어두워진 것과 바탕의 섞임으로도 봄 (그림자가 낀 테·가운데가 어두운 빛 — 선으로만 보면 더 어두운 팔레트 색에 맞춰져 섞임이 짙게 나옴)
                    if (k[3] < 255)
                        for (int n = 0; n < palette.Length; n++)
                        {
                            // p = a·(팔레트 색 − 바탕) − b·바탕 → 섞임 a + b, 밝기 a / (a + b)
                            var q = palette[n];
                            double qm = -(q.Q0 * matte[0] + q.Q1 * matte[1] + q.Q2 * matte[2]), det = q.Norm * mm - qm * qm;
                            if (det <= 1e-9 * q.Norm * mm) continue;
                            double pq = p0 * q.Q0 + p1 * q.Q1 + p2 * q.Q2, pm = -(p0 * matte[0] + p1 * matte[1] + p2 * matte[2]);
                            double a = (pq * mm - pm * qm) / det, b = (pm * q.Norm - pq * qm) / det, t = a + b;
                            if (a <= 0 || b <= 0 || t >= limit || t >= best) continue;
                            double r0 = p0 - a * q.Q0 + b * matte[0], r1 = p1 - a * q.Q1 + b * matte[1], r2 = p2 - a * q.Q2 + b * matte[2];
                            if (r0 * r0 + r1 * r1 + r2 * r2 <= MaxResidual * MaxResidual) (best, picked) = (t, n);
                        }
                }
                mix[y * w + x] = best;
                pick[y * w + x] = picked;
            }
        }
        // 바탕에서 본 방향이 거의 같은 팔레트 색끼리는 같은 색 (잡음이 한 색을 이웃 묶음으로 가름)
        var same = new bool[palette.Length, palette.Length];
        for (int a = 0; a < palette.Length; a++)
            for (int b = 0; b < palette.Length; b++)
            {
                var (qa, qb) = (palette[a], palette[b]);
                same[a, b] = a == b || qa.Norm > 0 && qb.Norm > 0 && (qa.Q0 * qb.Q0 + qa.Q1 * qb.Q1 + qa.Q2 * qb.Q2) >= SameColourCos * Math.Sqrt(qa.Norm * qb.Norm);
            }
        // 픽셀이 그 팔레트 색과 바탕을 잇는 선 위의 지금 알파보다 옅은 섞임으로도 풀리는지
        bool OnLine(int i, int n)
        {
            byte* k = kd + i / w * ks + i % w * 4L, o = od + i / w * os + i % w * 4L;
            var q = palette[n];
            double p0 = o[0] - matte[0], p1 = o[1] - matte[1], p2 = o[2] - matte[2];
            double t = (p0 * q.Q0 + p1 * q.Q1 + p2 * q.Q2) / q.Norm;
            if (t <= 0 || t >= k[3] / 255.0) return false;
            double r0 = p0 - t * q.Q0, r1 = p1 - t * q.Q1, r2 = p2 - t * q.Q2;
            return r0 * r0 + r1 * r1 + r2 * r2 <= MaxResidual * MaxResidual;
        }
        // 투명 픽셀 곁·바탕이 비친 갇힌 틈에서 시작해 섞임이 옅어지지 않고 같은 팔레트 색의 선 위에 있는 이웃(8방향)으로만 번진 띠 — 띠에 안 닿은 안쪽 칠·다른 색의 섞임으로만 풀리는 칠은 섞임으로 안 봄
        var band = new bool[w * h];
        var queue = new Queue<int>();
        for (int y = 0; y < h; y++)
        {
            byte* n = nd + y * ns, k = kd + y * ks;
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (double.IsPositiveInfinity(mix[i])) continue;
                // 투명 픽셀 곁이 아니면 바탕 기운이 뚜렷하고 Carrot 걷기의 알파보다 훨씬 옅은 섞임으로 풀리는 픽셀에서만 시작함 (글자 속에 갇힌 틈은 빛이 겹쳐 투명한 이웃이 없음)
                int a = k[x * 4L + 3];
                if (n[x] == 0 && (a > 255 * SeedAlpha || mix[i] > a / 255.0 - SeedGap)) continue;
                band[i] = true;
                queue.Enqueue(i);
            }
        }
        while (queue.TryDequeue(out int i))
        {
            int cx = i % w, cy = i / w;
            for (int y = Math.Max(0, cy - 1); y <= Math.Min(h - 1, cy + 1); y++)
                for (int x = Math.Max(0, cx - 1); x <= Math.Min(w - 1, cx + 1); x++)
                {
                    int j = y * w + x;
                    if (band[j] || double.IsPositiveInfinity(mix[j]) || mix[j] < mix[i]) continue;
                    // 두 픽셀이 같은 (거의 같은) 팔레트 색으로 풀리거나 바깥 픽셀이 안쪽 픽셀의 팔레트 색으로도 풀릴 때만 (빛의 옅은 바깥 끝은 여러 색의 선이 겹침)
                    if (!same[pick[i], pick[j]] && !OnLine(i, pick[j])) continue;
                    band[j] = true;
                    queue.Enqueue(j);
                }
        }
        for (int y = 0; y < h; y++)
        {
            byte* k = kd + y * ks, o = od + y * os;
            for (int x = 0; x < w; x++, k += 4, o += 4)
            {
                if (!band[y * w + x]) continue;
                double best = mix[y * w + x];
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
