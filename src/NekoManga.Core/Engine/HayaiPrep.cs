namespace NekoManga.Core.Engine;

/// <summary>Hayai OCR 입력 만들기. 원본(inference_onnx.py)과 어긋나면 오류 없이 읽기만 나빠짐 (HayaiPrepTests)</summary>
internal static class HayaiPrep
{
    public const int Patch = 16;
    /// <summary>패치 하나의 값 수 (16 × 16 × RGB)</summary>
    public const int PatchDim = Patch * Patch * 3;
    /// <summary>패치 수 하한 (아주 작은 조각은 이만큼까지 키움)</summary>
    public const int MinPatches = 64;
    /// <summary>확대 배율 상한</summary>
    public const double MaxScale = 4.0;
    /// <summary>한 묶음의 패치 수는 이 배수로 올림 (원본 pad_to_multiple_of)</summary>
    public const int PadMultiple = 8;

    /// <summary>축 하나의 크기를 배율로 키워 패치 배수로 올림 (최소 1패치)</summary>
    private static int Side(int px, double scale) => Math.Max(Patch, (int)Math.Ceiling(px * scale / Patch) * Patch);

    /// <summary>패치 한도 안에서 가장 크게(4배까지) 맞춘 크기를 구함 (너무 작은 조각은 64패치까지 더 키움)</summary>
    /// <param name="height">조각 높이(px)</param>
    /// <param name="width">조각 너비(px)</param>
    /// <param name="maxPatches">패치 수 한도</param>
    /// <returns>목표 크기 (높이, 너비)와 패치 격자 (행, 열)</returns>
    public static (int Th, int Tw, int Nh, int Nw) TargetSize(int height, int width, int maxPatches)
    {
        // 원본처럼 이분 탐색 (같은 배정밀도로 경계 오차 없게)
        double lo = 1e-5, hi = MaxScale;
        while (hi - lo >= 1e-5)
        {
            double scale = 0.5 * (lo + hi);
            if (Side(height, scale) / Patch * (Side(width, scale) / Patch) <= maxPatches) lo = scale;
            else hi = scale;
        }
        int th = Side(height, lo), tw = Side(width, lo);
        // 패치가 너무 적은 아주 작은 조각은 더 키움
        if (th / Patch * (tw / Patch) < MinPatches)
        {
            double sLo = lo, sHi = 100.0;
            int target = Math.Min(MinPatches, maxPatches);
            while (sHi - sLo >= 1e-5)
            {
                double s = 0.5 * (sLo + sHi);
                if (Side(height, s) / Patch * (Side(width, s) / Patch) <= target) sLo = s;
                else sHi = s;
            }
            th = Side(height, sLo);
            tw = Side(width, sLo);
        }
        return (th, tw, th / Patch, tw / Patch);
    }

    /// <summary>패치 한도를 조각 모양에 맞게 고름 (원본 max_patches="auto"). 글자가 충분히 크면 작게, 길쭉하거나 큰 조각은 크게</summary>
    /// <param name="height">조각 높이(px)</param>
    /// <param name="width">조각 너비(px)</param>
    /// <returns>한도, 그 한도의 패치 수, 시각 토큰 수 (패치를 2×2로 줄인 뒤의 수, 묶음 짤 때 씀)</returns>
    public static (int Budget, int Patches, int VisTokens) SelectBudget(int height, int width)
    {
        // 한도별 (패치 수, 배율, 시각 토큰 수)
        (int N, double S, int M) Info(int budget)
        {
            var (th, tw, nh, nw) = TargetSize(height, width, budget);
            return (nh * nw, Math.Min(th / (double)Math.Max(1, height), tw / (double)Math.Max(1, width)), (nh + 1) / 2 * ((nw + 1) / 2));
        }
        var (n128, s128, m128) = Info(128);
        var (n192, s192, m192) = Info(192);
        var (n256, s256, m256) = Info(256);
        var (n384, _, m384) = Info(384);
        // 한도를 올려도 패치 수가 같으면 가장 작은 한도
        if (n128 == n384) return (128, n128, m128);

        int h = Math.Max(1, height), w = Math.Max(1, width);
        double aspect = Math.Max(h, w) / (double)Math.Min(h, w), wOverH = w / (double)h;
        bool square = wOverH is >= 0.77 and <= 1.30, horizontal = wOverH > 1.30;   // 정사각에 가까운지, 가로로 긴지
        // 128로도 글자가 충분히 커지고 너무 길쭉하지 않으면 128
        if (!square)
        {
            if (!horizontal && s128 >= 1.65 && aspect < 3.8) return (128, n128, m128);
            if (horizontal && s128 >= 2.35 && aspect < 3.2) return (128, n128, m128);
        }
        // 256으로는 글자가 덜 커지거나 길쭉하면 384
        if (n384 > n256
            && (s256 < 1.28 || (square && s256 < 2.20) || (horizontal && s256 < 1.45) || (aspect >= 3.8 && s256 < 1.75) || (aspect >= 5.0 && s256 < 2.20)))
            return (384, n384, m384);
        // 한도를 올려도 패치 수가 같으면 작은 쪽
        if (n192 == n128) return (128, n128, m128);
        if (n256 == n192) return (192, n192, m192);
        // 192로도 충분하면 192
        if (!square)
        {
            if (!horizontal && s192 >= 1.55 && aspect < 3.6) return (192, n192, m192);
            if (horizontal && s192 >= 1.85 && aspect < 3.0) return (192, n192, m192);
        }
        return (256, n256, m256);
    }

    // Pillow BILINEAR 이식 (삼각 필터, 줄일 때는 배율만큼 넓힘, 22비트 고정소수점)
    // OpenCV INTER_LINEAR는 줄일 때 필터를 안 넓혀 큰 조각을 줄이면 획이 끊김
    // BICUBIC판은 PilResample에 있음 (검열 제거 쪽 파일이라 여기 따로 둠)

    /// <summary>고정소수점 소수 비트 수 (Pillow와 같음)</summary>
    private const int PrecisionBits = 32 - 8 - 2;

    /// <summary>축 하나의 리사이즈 가중치를 구함 (삼각 필터, 고정소수점)</summary>
    /// <returns>Bounds=픽셀마다 (시작, 개수), Kk=가중치 표, Ksize=픽셀당 가중치 칸 수</returns>
    private static (int[] Bounds, int[] Kk, int Ksize) Coeffs(int inSize, int outSize)
    {
        double scale = (double)inSize / outSize;
        double filterscale = scale < 1.0 ? 1.0 : scale;
        double support = 1.0 * filterscale;
        int ksize = (int)Math.Ceiling(support) * 2 + 1;
        var kk = new int[outSize * ksize];
        var bounds = new int[outSize * 2];
        var k = new double[ksize];
        double ss = 1.0 / filterscale;
        for (int xx = 0; xx < outSize; xx++)
        {
            double center = (xx + 0.5) * scale, ww = 0.0;
            int xmin = (int)(center - support + 0.5);
            if (xmin < 0) xmin = 0;
            int xmax = (int)(center + support + 0.5);
            if (xmax > inSize) xmax = inSize;
            xmax -= xmin;
            for (int x = 0; x < xmax; x++)
            {
                double d = Math.Abs((x + xmin - center + 0.5) * ss);
                double w = d < 1.0 ? 1.0 - d : 0.0;
                k[x] = w;
                ww += w;
            }
            for (int x = 0; x < xmax; x++)
            {
                double v = ww != 0.0 ? k[x] / ww : k[x];
                kk[xx * ksize + x] = v < 0 ? (int)(-0.5 + v * (1 << PrecisionBits)) : (int)(0.5 + v * (1 << PrecisionBits));
            }
            bounds[xx * 2] = xmin;
            bounds[xx * 2 + 1] = xmax;
        }
        return (bounds, kk, ksize);
    }

    /// <summary>고정소수점 합을 0~255 바이트로 되돌림</summary>
    private static byte Clip8(int v)
    {
        v >>= PrecisionBits;
        return v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v;
    }

    /// <summary>RGB 8비트를 Pillow resize(BILINEAR)와 같은 바이트로 리사이즈함 (가로 패스 뒤 세로 패스)</summary>
    /// <param name="src">RGB 8비트 (행 우선, 픽셀당 3바이트)</param>
    /// <returns>리사이즈한 RGB 바이트 (크기가 같으면 복사본)</returns>
    public static byte[] Bilinear(byte[] src, int w, int h, int outW, int outH)
    {
        byte[] cur = src;
        int cw = w;
        // 가로 패스
        if (outW != w)
        {
            var (bounds, kk, ksize) = Coeffs(w, outW);
            var tmp = new byte[h * outW * 3];
            for (int y = 0; y < h; y++)
            for (int xx = 0; xx < outW; xx++)
            {
                int xmin = bounds[xx * 2], cnt = bounds[xx * 2 + 1], ko = xx * ksize;
                int s0 = 1 << (PrecisionBits - 1), s1 = s0, s2 = s0;
                for (int x = 0; x < cnt; x++)
                {
                    int p = (y * w + x + xmin) * 3, c = kk[ko + x];
                    s0 += cur[p] * c;
                    s1 += cur[p + 1] * c;
                    s2 += cur[p + 2] * c;
                }
                int o = (y * outW + xx) * 3;
                tmp[o] = Clip8(s0);
                tmp[o + 1] = Clip8(s1);
                tmp[o + 2] = Clip8(s2);
            }
            cur = tmp;
            cw = outW;
        }
        // 세로 패스
        if (outH != h)
        {
            var (bounds, kk, ksize) = Coeffs(h, outH);
            var tmp = new byte[outH * cw * 3];
            for (int yy = 0; yy < outH; yy++)
            {
                int ymin = bounds[yy * 2], cnt = bounds[yy * 2 + 1], ko = yy * ksize;
                for (int x = 0; x < cw; x++)
                {
                    int s0 = 1 << (PrecisionBits - 1), s1 = s0, s2 = s0;
                    for (int y = 0; y < cnt; y++)
                    {
                        int p = ((y + ymin) * cw + x) * 3, c = kk[ko + y];
                        s0 += cur[p] * c;
                        s1 += cur[p + 1] * c;
                        s2 += cur[p + 2] * c;
                    }
                    int o = (yy * cw + x) * 3;
                    tmp[o] = Clip8(s0);
                    tmp[o + 1] = Clip8(s1);
                    tmp[o + 2] = Clip8(s2);
                }
            }
            cur = tmp;
        }
        return ReferenceEquals(cur, src) ? (byte[])src.Clone() : cur;   // 크기가 같으면 복사본
    }

    /// <summary>목표 크기의 RGB 그림을 패치로 폄 (패치는 왼쪽 위부터, 안은 줄 → 칸 → RGB 순, 값은 v × 2/255 − 1)</summary>
    /// <param name="rgb">RGB 그림 (가로세로가 16의 배수)</param>
    /// <param name="dest">패치 값을 쓸 자리</param>
    public static void WritePatches(byte[] rgb, int tw, int th, Span<float> dest)
    {
        int nh = th / Patch, nw = tw / Patch, o = 0;
        for (int pr = 0; pr < nh; pr++)
        for (int pc = 0; pc < nw; pc++)
        for (int y = 0; y < Patch; y++)
        {
            int p = ((pr * Patch + y) * tw + pc * Patch) * 3;
            for (int x = 0; x < Patch * 3; x++) dest[o++] = rgb[p + x] * (2f / 255f) - 1f;
        }
    }

    /// <summary>축 길이를 inSize → outSize로 다시 뽑는 가중치 (out × in, 줄마다 합 1, 삼각 필터, 원본 _aa_1d)</summary>
    /// <returns>가중치 표 (행 우선)</returns>
    public static float[] AaWeights(int outSize, int inSize)
    {
        float scale = (float)((double)inSize / outSize);
        float invscale = scale > 1f ? (float)(1.0 / ((double)inSize / outSize)) : 1f;
        var weights = new float[outSize * inSize];
        for (int i = 0; i < outSize; i++)
        {
            float center = scale * (i + 0.5f), sum = 0f;
            for (int j = 0; j < inSize; j++)
            {
                float v = Math.Max(0f, 1f - Math.Abs(j + 0.5f - center) * invscale);
                weights[i * inSize + j] = v;
                sum += v;
            }
            sum = Math.Max(sum, 1e-12f);   // 0으로 나누기 방지
            for (int j = 0; j < inSize; j++) weights[i * inSize + j] /= sum;
        }
        return weights;
    }

    /// <summary>위치 표(side × side × dim)를 패치 격자(nh × nw)로 다시 뽑음 (원본의 einsum)</summary>
    /// <param name="grid">위치 표 (행 우선)</param>
    /// <param name="side">표 한 변의 길이</param>
    /// <param name="dim">위치 값 차원</param>
    /// <returns>(nh·nw) × dim 위치 값</returns>
    public static float[] PosEmbed(float[] grid, int side, int dim, int nh, int nw)
    {
        var wh = AaWeights(nh, side);
        var ww = AaWeights(nw, side);
        // 세로 먼저: rows[i, w, d] = Σ_h wh[i, h] · grid[h, w, d]
        var rows = new float[nh * side * dim];
        for (int i = 0; i < nh; i++)
        for (int hh = 0; hh < side; hh++)
        {
            float a = wh[i * side + hh];
            if (a == 0f) continue;
            int src = hh * side * dim, dst = i * side * dim;
            for (int k = 0; k < side * dim; k++) rows[dst + k] += a * grid[src + k];
        }
        var result = new float[nh * nw * dim];
        for (int i = 0; i < nh; i++)
        for (int j = 0; j < nw; j++)
        for (int w = 0; w < side; w++)
        {
            float a = ww[j * side + w];
            if (a == 0f) continue;
            int src = (i * side + w) * dim, dst = (i * nw + j) * dim;
            for (int d = 0; d < dim; d++) result[dst + d] += a * rows[src + d];
        }
        return result;
    }
}
