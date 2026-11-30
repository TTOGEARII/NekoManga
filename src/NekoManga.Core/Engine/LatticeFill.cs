using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>되풀이 무늬(줄무늬·망점·곧은 빗금) 위의 구멍을 무늬의 격자만큼 옮겨 메움 (<see cref="TextureFill"/>이 shift-map보다 먼저 시도)</summary>
/// <remarks>구멍 둘레에서 격자 벡터 둘을 재고, 구멍 픽셀마다 가장 가까운 격자점의 픽셀을 그대로 가져옴 (줄 굵기·간격·위상이 안 어긋남).
/// 무늬가 아니거나 재료가 안 닿으면 null → 호출부가 shift-map으로 감. 구멍을 지나던 가는 선은 못 이음 (얼룩진 메움보다 끊긴 선이 덜 눈에 띔)</remarks>
internal static class LatticeFill
{
    /// <summary>구멍 둘레 고리 범위 (구멍 밖 px). 안쪽은 획 가장자리가 흐려서 띄움</summary>
    internal const int RimInnerPx = 3, RimOuterPx = 12;
    /// <summary>둘레 평균·표준편차를 재는 상자 (px). 줄무늬 간격보다 커야 줄 위상에 값이 안 출렁임</summary>
    internal const int BoxPx = 15;
    /// <summary>재료 후보 허용치 (평균 밝기 차 · 표준편차 비율/최소폭 · 상자 안 재료 비율 하한)</summary>
    internal const double MeanTol = 28, StdTolRatio = 0.35, StdTolMin = 12, MinSupport = 0.3;
    /// <summary>고리에서 재료 후보가 이 비율은 돼야 한 가지 무늬 위의 구멍으로 봄 (아니면 둘레가 섞임)</summary>
    internal const double MinRimShare = 0.6;
    /// <summary>둘레 표준편차 가운뎃값이 이보다 작으면 평평한 바탕 (무늬 아님)</summary>
    internal const double MinContrast = 12;
    /// <summary>격자 찾는 옮김 범위 (±px) · 한 옮김에 필요한 겹침 픽셀 수 · 구멍 상자 둘레로 더 보는 폭 (px)</summary>
    internal const int ShiftRadius = 16, MinOverlapPx = 200, ProbeMarginPx = 48;
    /// <summary>옮긴 것과의 평균 차가 보통 옮김의 이 비율 아래면 무늬가 겹치는 옮김</summary>
    internal const double GoodShiftRatio = 0.3;
    /// <summary>무늬 아닌 것 거르기용 최소 옮김 길이 (px). 가는 테두리 선은 6px 옮기면 벗어남</summary>
    internal const int MemberStepPx = 6;
    /// <summary>옮겼을 때 이만큼 넘게 달라지는 픽셀(3×3 평균)은 무늬가 아니라 재료에서 뺌</summary>
    internal const double MemberTol = 48;
    /// <summary>재료 깎는 폭 (px, 우연히 값이 맞은 가는 띠 제거) · 격자점 찾는 최대 거리 (px)</summary>
    internal const int SourceErodePx = 2, MaxReachPx = 170;
    /// <summary>다듬기: 벡터를 늘리는 최대 배수 · 이 거리(px)를 넘으면 그만둠 (겹쳐 잴 픽셀 모자람)</summary>
    internal const int RefineSteps = 8, RefineReachPx = 64;
    /// <summary>다듬기 허용 차 (보통 옮김 대비). 찾을 때보다 느슨함: 정수 아닌 간격은 2배에서 차가 커서 여기서 끊으면 4배에서 못 고침</summary>
    internal const double RefineRatio = 0.7;
    /// <summary>옆 자리로 옮기려면 예상한 자리보다 이만큼(보통 옮김 대비) 나아야 함 (아니면 벡터가 쪼그라듦)</summary>
    internal const double RefineGain = 0.05;

    /// <summary>구멍을 되풀이 무늬로 메운 그림을 만듦 (구멍 밖은 그대로)</summary>
    /// <param name="patch">BGR 창</param>
    /// <param name="usable">255 = 재료로 써도 되는 자리 (구멍·글자 밖)</param>
    /// <param name="hole">255 = 메울 자리</param>
    /// <returns>메운 그림 (되풀이 무늬 위가 아니면 null)</returns>
    internal static Mat? TryFill(Mat patch, Mat usable, Mat hole) => TryFill(patch, usable, hole, out _);

    /// <summary><see cref="TryFill(Mat, Mat, Mat)"/> + 진단 글</summary>
    /// <param name="patch">BGR 창</param>
    /// <param name="usable">255 = 재료로 써도 되는 자리</param>
    /// <param name="hole">255 = 메울 자리</param>
    /// <param name="note">찾은 격자 벡터(다듬은 값)나 그만둔 까닭 (NEKO_TEXFILL_DBG가 창마다 적음)</param>
    /// <returns>메운 그림 (되풀이 무늬 위가 아니면 null)</returns>
    internal static Mat? TryFill(Mat patch, Mat usable, Mat hole, out string note)
    {
        note = "입력";   // loc:none
        if (patch.Type() != MatType.CV_8UC3 || usable.Size() != patch.Size() || hole.Size() != patch.Size()) return null;
        int w = patch.Cols, h = patch.Rows, n = w * h;
        if (Cv2.CountNonZero(hole) == 0 || Cv2.CountNonZero(usable) == 0) return null;

        // 둘레 평균·표준편차 (재료 픽셀만 무게로 줘서 글자·구멍이 값을 안 끌어내림)
        using var gray = patch.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var g = new Mat(); gray.ConvertTo(g, MatType.CV_32F);
        using var weight = new Mat(); usable.ConvertTo(weight, MatType.CV_32F, 1.0 / 255);
        var box = new Size(BoxPx, BoxPx);
        using var support = new Mat(); Cv2.Blur(weight, support, box);
        using var gw = new Mat(); Cv2.Multiply(g, weight, gw);
        using var mean = new Mat(); Cv2.Blur(gw, mean, box);
        using var sq = new Mat(); Cv2.Multiply(gw, g, sq); Cv2.Blur(sq, sq, box);
        using var rimMat = new Mat();
        using (var outer = new Mat())
        using (var kOuter = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * RimOuterPx + 1, 2 * RimOuterPx + 1)))
        using (var kInner = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * RimInnerPx + 1, 2 * RimInnerPx + 1)))
        {
            Cv2.Dilate(hole, outer, kOuter);
            Cv2.Dilate(hole, rimMat, kInner);
            Cv2.Subtract(outer, rimMat, rimMat);
        }
        float[] G = Floats(g), Sup = Floats(support), Mean = Floats(mean), Sq = Floats(sq);
        byte[] U = Bytes(usable), H = Bytes(hole), Rim = Bytes(rimMat);
        var sd = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (Sup[i] <= MinSupport) continue;
            Mean[i] /= Sup[i];
            sd[i] = MathF.Sqrt(MathF.Max(Sq[i] / Sup[i] - Mean[i] * Mean[i], 0));
        }

        // ① 으뜸 바탕: 고리의 가운뎃값과 닮은 곳
        var rimMeans = new List<float>();
        for (int i = 0; i < n; i++)
            if (Rim[i] != 0 && U[i] != 0 && Sup[i] > MinSupport) rimMeans.Add(Mean[i]);
        note = "고리가 작다";   // loc:none
        if (rimMeans.Count < 50) return null;
        float m = Median(rimMeans);
        var cons = new bool[n];
        var rimStds = new List<float>();
        for (int i = 0; i < n; i++)
        {
            if (U[i] == 0 || Sup[i] <= MinSupport || MathF.Abs(Mean[i] - m) > MeanTol) continue;
            cons[i] = true;
            if (Rim[i] != 0) rimStds.Add(sd[i]);
        }
        if (rimStds.Count < 50) return null;
        float sdm = Median(rimStds);
        note = $"평평하다(둘레 표준편차 {sdm:0})";   // loc:none
        if (sdm < MinContrast) return null;   // ② 평평한 바탕
        float sdTol = MathF.Max((float)StdTolMin, (float)StdTolRatio * sdm);
        int rimCons = 0;
        for (int i = 0; i < n; i++)
        {
            if (!cons[i]) continue;
            if (MathF.Abs(sd[i] - sdm) > sdTol) cons[i] = false;
            else if (Rim[i] != 0) rimCons++;
        }
        note = $"둘레가 섞였다(으뜸 바탕 {rimCons / (double)rimMeans.Count:0.00})";   // loc:none
        if (rimCons < MinRimShare * rimMeans.Count) return null;
        note = "되풀이가 없다";   // loc:none

        // ③ 격자: 옮김마다 평균 차를 잼 (반평면만 재고 맞은편에 같은 값을 넣음)
        using var holePoints = new Mat();
        Cv2.FindNonZero(hole, holePoints);
        var hb = Cv2.BoundingRect(holePoints);
        var probe = new Rect(hb.X - ProbeMarginPx, hb.Y - ProbeMarginPx, hb.Width + 2 * ProbeMarginPx, hb.Height + 2 * ProbeMarginPx) & new Rect(0, 0, w, h);
        // (dx,dy) 옮김의 평균 차 (둘 다 재료인 픽셀만, 겹침이 모자라면 NaN). (-dx,-dy)와 같은 값
        double ShiftError(int dx, int dy)
        {
            if (dy < 0 || (dy == 0 && dx < 0)) (dx, dy) = (-dx, -dy);
            int y0 = probe.Top, y1 = Math.Min(probe.Bottom, h - dy);
            int x0 = Math.Max(probe.Left, -dx), x1 = Math.Min(probe.Right, w - dx);
            double sum = 0; int count = 0;
            for (int y = y0; y < y1; y++)
            {
                int a = y * w, b = (y + dy) * w + dx;
                for (int x = x0; x < x1; x++)
                    if (cons[a + x] && cons[b + x]) { sum += MathF.Abs(G[a + x] - G[b + x]); count++; }
            }
            return count < MinOverlapPx ? double.NaN : sum / count;
        }
        int R = ShiftRadius, side = 2 * R + 1;
        var err = new double[side * side];
        Array.Fill(err, double.NaN);
        for (int dy = 0; dy <= R; dy++)
            for (int dx = -R; dx <= R; dx++)
            {
                if (dy == 0 && dx <= 0) continue;
                err[(dy + R) * side + dx + R] = err[(-dy + R) * side + (-dx + R)] = ShiftError(dx, dy);
            }
        var measured = err.Where(e => !double.IsNaN(e)).OrderBy(e => e).ToList();
        if (measured.Count == 0) return null;
        double typical = measured[measured.Count / 2];
        if (typical <= 0) return null;   // 보통 차가 0이면 견줄 기준이 없음
        var good = new List<(int Dx, int Dy, double Err)>();
        for (int dy = -R; dy <= R; dy++)
            for (int dx = -R; dx <= R; dx++)
            {
                double e = err[(dy + R) * side + dx + R];
                if ((dx != 0 || dy != 0) && !double.IsNaN(e) && e <= GoodShiftRatio * typical) good.Add((dx, dy, e));
            }
        if (good.Count == 0) return null;   // 겹치는 옮김이 없음 = 되풀이 없음
        good.Sort((p, q) =>
        {
            int c = (p.Dx * p.Dx + p.Dy * p.Dy).CompareTo(q.Dx * q.Dx + q.Dy * q.Dy);
            if (c != 0) return c;
            c = p.Err.CompareTo(q.Err);
            if (c != 0) return c;
            c = p.Dy.CompareTo(q.Dy);   // 길이·차가 같으면 늘 같은 것을 골라 결과가 같게 함
            return c != 0 ? c : p.Dx.CompareTo(q.Dx);
        });
        var v1 = good[0];
        int second = good.FindIndex(c => v1.Dx * c.Dy - v1.Dy * c.Dx != 0);
        if (second < 0) return null;   // 나란하지 않은 둘째 벡터가 없음
        var v2 = good[second];
        // 격자 한 칸 넓이가 1 이하면 되풀이가 아니라 매끈한 명암임
        // (격자로 삼으면 가장 가까운 픽셀 베끼기가 되고 큰 구멍에서 한참 돎)
        note = "되풀이가 없다(매끈한 명암)";   // loc:none
        if (Math.Abs(v1.Dx * v2.Dy - v1.Dy * v2.Dx) <= 1) return null;
        // 격자 다듬기: 망점 간격은 정수가 아니라서 (예: 4.2px) 벡터를 그대로 곱하면 몇 칸 뒤 점이 어긋남
        // → 2·4·8배 자리 ±1px에서 가장 잘 겹치는 옮김으로 벡터를 소수로 고침
        // 예상한 자리보다 RefineGain만큼 나을 때만 옮김 (아니면 줄무늬 가로 벡터가 쪼그라들어 재료에 못 닿음)
        (double X, double Y) Refine((int Dx, int Dy, double Err) v)
        {
            double vx = v.Dx, vy = v.Dy;
            for (int k = 2; k <= RefineSteps; k *= 2)
            {
                int px = (int)Math.Round(vx * k), py = (int)Math.Round(vy * k);
                if (Math.Max(Math.Abs(px), Math.Abs(py)) > RefineReachPx) break;
                double best = ShiftError(px, py);
                int bx = px, by = py;
                if (double.IsNaN(best)) break;
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        if (ox == 0 && oy == 0) continue;
                        double e = ShiftError(px + ox, py + oy);
                        if (!double.IsNaN(e) && e < best - RefineGain * typical) (best, bx, by) = (e, px + ox, py + oy);
                    }
                if (best > RefineRatio * typical) break;   // 여기부터는 무늬가 안 겹쳐 더 안 고침
                (vx, vy) = (bx / (double)k, by / (double)k);
            }
            return (vx, vy);
        }
        var (r1x, r1y) = Refine(v1);
        var (r2x, r2y) = Refine(v2);
        note = $"격자 ({v1.Dx},{v1.Dy})→({r1x:0.##},{r1y:0.##}) ({v2.Dx},{v2.Dy})→({r2x:0.##},{r2y:0.##}) 차 {v1.Err:0.0}·{v2.Err:0.0}/보통 {typical:0.0}";   // loc:none

        // ④ 재료에서 무늬 아닌 것 빼기: 격자만큼 옮겼을 때 달라지는 픽셀
        var steps = new (int Dx, int Dy)[4];
        (steps[0], steps[2]) = (Stretch(v1.Dx, v1.Dy), Stretch(v2.Dx, v2.Dy));
        (steps[1], steps[3]) = ((-steps[0].Dx, -steps[0].Dy), (-steps[2].Dx, -steps[2].Dy));
        var change = new float[n];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (!cons[i]) continue;
                float worst = 0;
                foreach (var (sx, sy) in steps)
                {
                    int x2 = x + sx, y2 = y + sy;
                    if (x2 < 0 || y2 < 0 || x2 >= w || y2 >= h) continue;
                    int j = y2 * w + x2;
                    if (cons[j]) worst = MathF.Max(worst, MathF.Abs(G[i] - G[j]));   // 옮긴 자리가 재료가 아니면 안 견줌
                }
                change[i] = worst;
            }
        using var changeMat = new Mat(h, w, MatType.CV_32F);
        changeMat.SetArray(change);
        Cv2.Blur(changeMat, changeMat, new Size(3, 3));
        float[] smooth = Floats(changeMat);
        var srcBytes = new byte[n];
        for (int i = 0; i < n; i++) if (cons[i] && smooth[i] <= MemberTol) srcBytes[i] = 255;
        using var srcMat = new Mat(h, w, MatType.CV_8UC1);
        srcMat.SetArray(srcBytes);
        using (var kErode = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * SourceErodePx + 1, 2 * SourceErodePx + 1)))
            Cv2.Erode(srcMat, srcMat, kErode, borderType: BorderTypes.Constant, borderValue: Scalar.White);   // 그림 가장자리는 안 깎음
        byte[] S = Bytes(srcMat);

        // ⑤ 격자점(가까운 것부터)을 돌며 재료인 첫 자리를 가져옴
        var seen = new HashSet<(int Dx, int Dy)>();
        int reach2 = MaxReachPx * MaxReachPx;
        for (int k1 = -MaxReachPx; k1 <= MaxReachPx; k1++)
            for (int k2 = -MaxReachPx; k2 <= MaxReachPx; k2++)
            {
                int dx = (int)Math.Round(k1 * r1x + k2 * r2x), dy = (int)Math.Round(k1 * r1y + k2 * r2y);
                if ((dx != 0 || dy != 0) && dx * dx + dy * dy <= reach2) seen.Add((dx, dy));
            }
        var points = seen.ToList();
        points.Sort((p, q) =>
        {
            int c = (p.Dx * p.Dx + p.Dy * p.Dy).CompareTo(q.Dx * q.Dx + q.Dy * q.Dy);
            if (c != 0) return c;
            c = p.Dy.CompareTo(q.Dy);
            return c != 0 ? c : p.Dx.CompareTo(q.Dx);
        });
        using var continuous = patch.IsContinuous() ? null : patch.Clone();
        (continuous ?? patch).GetArray(out Vec3b[] pixels);
        var filled = (Vec3b[])pixels.Clone();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (H[i] == 0) continue;
                bool found = false;
                foreach (var (dx, dy) in points)
                {
                    int x2 = x + dx, y2 = y + dy;
                    if (x2 < 0 || y2 < 0 || x2 >= w || y2 >= h) continue;
                    int j = y2 * w + x2;
                    if (S[j] == 0) continue;
                    filled[i] = pixels[j];
                    found = true;
                    break;
                }
                if (!found) { note += " — 닿는 거리 안에 재료가 없다"; return null; }   // loc:none
            }
        var result = new Mat(h, w, MatType.CV_8UC3);
        result.SetArray(filled);
        return result;
    }

    /// <summary>격자 벡터를 MemberStepPx 이상이 되는 가장 작은 배수로 늘림</summary>
    /// <returns>늘린 벡터</returns>
    private static (int Dx, int Dy) Stretch(int dx, int dy)
    {
        int k = 1;
        while ((dx * k) * (dx * k) + (dy * k) * (dy * k) < MemberStepPx * MemberStepPx) k++;
        return (dx * k, dy * k);
    }

    /// <summary>가운뎃값을 냄 (목록을 제자리에서 정렬함)</summary>
    private static float Median(List<float> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>Mat을 float 배열로 꺼냄</summary>
    private static float[] Floats(Mat m)
    {
        using var c = m.IsContinuous() ? null : m.Clone();
        (c ?? m).GetArray(out float[] data);
        return data;
    }

    /// <summary>Mat을 byte 배열로 꺼냄</summary>
    private static byte[] Bytes(Mat m)
    {
        using var c = m.IsContinuous() ? null : m.Clone();
        (c ?? m).GetArray(out byte[] data);
        return data;
    }
}
