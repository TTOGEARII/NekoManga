using OpenCvSharp;

namespace NekoManga.Core.Decensor;

/// <summary>비치는 덧칠(반투명한 검은 검열) 찾기·걷어 내기 — 모델 없이 그림만으로</summary>
/// <remarks>덧칠 = 검정을 일정한 세기로 덮은 것: 보이는 값 = k × 밑그림.
/// 문턱은 실제 두 책(덧칠 있는 233쪽·없는 229쪽)으로 맞춘 값 — 바꾸면 둘 다 다시 잼(notes/decensor-restore.md)</remarks>
public static class SeeThrough
{
    /// <summary>확인된 덧칠 하나의 잰 값 (Box는 쪽 좌표)</summary>
    public sealed record Veil(Rect Box, int Area, double K, int Top, double Lined, double Flat, double StepBefore, double StepAfter, int Cells, int WhiteCells);

    /// <summary>한 쪽에서 찾은 덧칠 — Mask는 쪽 크기 8U(255 = 덧칠), K는 세기, Top은 덧칠 아래 흰 살의 밝기</summary>
    public sealed class Found(Mat mask, double k, int top, IReadOnlyList<Veil> items) : IDisposable
    {
        public Mat Mask { get; } = mask;
        public double K { get; } = k;
        public int Top { get; } = top;
        public IReadOnlyList<Veil> Items { get; } = items;
        public void Dispose() => Mask.Dispose();
    }

    private const double BaseWidth = 1762;          // 문턱을 맞춘 쪽의 너비 — 크기 값은 이 비율로(0.6~2.0)
    private const int TopMin = 50, TopMax = 215;    // 꼭대기 밝기(덧칠 아래 흰 살) 후보의 범위
    private const int TopSlack = 10;                // 덩어리 = 꼭대기 + 이만큼 이하인 픽셀
    private const int BandLow = 12, BandHigh = 6;   // 꼭대기 언저리 = 꼭대기 -12 ~ +6
    private const double KMin = 0.25, KMax = 0.70;  // 이보다 옅으면 그늘·톤과 못 가름
    private const double SeedGrow = 0.3;            // 찾는 범위 = 씨앗 상자를 사방 이 비율만큼 넓힌 것
    private const int MaxGrow = 8;                  // 범위 가장자리에 닿은 덩어리를 따라 범위를 넓히는 횟수 (한 번에 1.6배쯤 — 가장자리만 스친 덧칠도 통째로 잡게. 그래도 잘리면 안 잡음)
    private const double LinedMax = 0.55;           // 경계에 선이 이보다 많이 깔리면 톤을 깐 물체
    private const double FlatMin = 0.03;            // 꼭대기 밝기가 면으로 깔린 몫 — 잔무늬 톤은 0에 가까움
    private const double TopShareMin = 0.08;
    private const double TopShareMax = 0.95;        // 꼭대기 밝기뿐인 면 = 안이 안 비치는 회색 막대 (비치는 그림이 5%는 있어야 덧칠)
    private const int VeilTol = 16;                 // 세기 × 255와 꼭대기 밝기가 어긋나도 되는 폭 (찾기·'아직 덮였나'가 같이 씀)
    private const int IslandGap = 30;               // 덧칠 안에서 꼭대기보다 이만큼 넘게 밝으면 그 위에 그린 것(흰 글)
    private const double IslandMax = 0.02;          // 그런 밝은 섬이 덧칠 넓이의 이 몫을 넘으면 글 상자
    private const double ChannelSpread = 0.06;      // 채널끼리 세기가 이보다 다르면 색 그림자·색 덮개 (검은 덧칠은 세 채널이 같음)

    /// <summary>쪽 너비에 맞춘 크기 비례 (문턱을 맞춘 너비 대비, 0.6~2.0)</summary>
    internal static double ScaleFor(int width) => Math.Clamp(width / BaseWidth, 0.6, 2.0);

    /// <summary>쪽에서 비치는 덧칠을 찾음</summary>
    /// <param name="img">쪽 그림 (BGR·BGRA·회색 8비트)</param>
    /// <param name="seeds">찾을 자리의 씨앗 상자들(부위 상자·검열 조각 상자, 쪽 좌표)</param>
    /// <param name="priorTop">같은 작업의 앞쪽들에서 잰 꼭대기 밝기 — 한 작품의 덧칠 세기는 같음</param>
    /// <returns>확인된 덧칠, 없으면 null</returns>
    public static Found? Find(Mat img, IReadOnlyList<Rect> seeds, int? priorTop = null)
    {
        if (img.Empty() || seeds.Count == 0) return null;
        using var gray = ToGray(img);
        int w = gray.Cols, h = gray.Rows;
        var page = new Rect(0, 0, w, h);
        double s = Math.Clamp(w / BaseWidth, 0.6, 2.0);

        // 씨앗 창마다 봉우리를 모아 넓이로 무게를 줌
        var order = new List<int>(); var weight = new Dictionary<int, double>();
        using var search = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        foreach (var seed in seeds)
        {
            var win = seed & page;
            if (win.Width > 0 && win.Height > 0)
                foreach (var (t, mass) in Peaks(gray, win))
                {
                    if (!weight.ContainsKey(t)) { order.Add(t); weight[t] = 0; }
                    weight[t] += mass * seed.Width * seed.Height;
                }
            var around = Grown(seed, SeedGrow) & page;
            if (around.Width > 0 && around.Height > 0) search.Rectangle(around, Scalar.White, -1);
        }
        var tops = new List<int>();
        foreach (int t in order.OrderByDescending(t => weight[t]))
        {
            if (tops.All(u => Math.Abs(t - u) > 4)) tops.Add(t);
            if (tops.Count >= 3) break;
        }
        // 앞서 잰 값은 봉우리가 없어도 후보 (톤 위의 덧칠은 흰 살이 없어 봉우리가 안 섬)
        if (priorTop is int p0 && tops.All(u => Math.Abs(p0 - u) > 4)) tops.Insert(0, p0);

        List<(Veil V, Mat Part, Rect Crop)>? best = null; long bestArea = -1; int bestTop = 0;
        foreach (int top in tops)
        {
            var items = Candidates(gray, img.Channels() >= 3 ? img : null, search, top, s, priorTop);
            long area = items.Sum(i => (long)i.V.Area);
            if (area > bestArea) { Drop(best); best = items; bestArea = area; bestTop = top; }
            else Drop(items);
        }
        if (best == null || bestArea <= 0) { Drop(best); return null; }

        var mask = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        foreach (var (_, part, crop) in best)
        {
            using var roi = new Mat(mask, crop);
            Cv2.BitwiseOr(roi, part, roi);
        }
        var veils = best.Select(b => b.V).ToList();
        Drop(best);
        return new Found(mask, Median(veils.Select(v => v.K).ToList()), bestTop, veils);
    }

    /// <summary>덧칠을 걷어 냄 — 그림을 그 자리에서 고침</summary>
    /// <param name="img">쪽 그림 (BGR 또는 회색 8비트)</param>
    /// <param name="mask">덧칠 자리 (img 크기 8U, 0이 아닌 곳)</param>
    /// <param name="k">덧칠의 세기 (보이는 값 = k × 밑그림)</param>
    /// <remarks>마스크 안은 값 ÷ k. 경계 띠(마스크 안팎 두어 픽셀 — 반쯤 덮인 가장자리)는 값 ÷ k를 둘레 바깥의 밝기로 눌러 어두운 테도 밝은 테도 안 남김. 그 밖은 안 건드림</remarks>
    public static void Lift(Mat img, Mat mask, double k)
    {
        if (img.Channels() is not (1 or 3)) throw new ArgumentException("1·3채널 그림만 걷는다", nameof(img));   // loc:none
        if (k <= 0 || k >= 1 || Cv2.CountNonZero(mask) == 0) return;
        double s = Math.Clamp(img.Cols / BaseWidth, 0.6, 2.0);
        int rim = Math.Max(2, (int)Math.Round(2 * s));
        var box = Cv2.BoundingRect(mask);
        int pad = 3 * rim + 4;
        var crop = new Rect(box.X - pad, box.Y - pad, box.Width + 2 * pad, box.Height + 2 * pad) & new Rect(0, 0, img.Cols, img.Rows);
        using var roi = new Mat(img, crop); using var m = new Mat(mask, crop);
        using var inside = new Mat();
        Cv2.Threshold(m, inside, 0, 255, ThresholdTypes.Binary);

        var lut = new byte[256];
        for (int v = 0; v < 256; v++) lut[v] = (byte)Math.Min(255, (int)Math.Round(v / k));
        using var lifted = new Mat();
        Cv2.LUT(roi, lut, lifted);

        // 경계 띠 = 마스크 밖 rim픽셀 + 마스크 안 rim픽셀. 누르는 값 = 띠 밖(진짜 바깥) 픽셀의 둘레 최댓값, 둘레에 바깥이 없으면 안 누름
        using var grown = new Mat(); using var shrunk = new Mat(); using var edge = new Mat(); using var outside = new Mat();
        using (var ell = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * rim + 1, 2 * rim + 1)))
        {
            Cv2.Dilate(inside, grown, ell);
            Cv2.Erode(inside, shrunk, ell);
        }
        Cv2.Subtract(grown, shrunk, edge);
        Cv2.BitwiseNot(grown, outside);
        using var cap = new Mat(roi.Size(), roi.Type(), Scalar.All(0));
        roi.CopyTo(cap, outside);
        using (var win = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(4 * rim + 3, 4 * rim + 3))) Cv2.Dilate(cap, cap, win);
        using (var none = new Mat())
        {
            using var capGray = cap.Channels() == 1 ? cap.Clone() : cap.CvtColor(ColorConversionCodes.BGR2GRAY);
            Cv2.Threshold(capGray, none, 0, 255, ThresholdTypes.BinaryInv);
            cap.SetTo(Scalar.All(255), none);
        }
        using var held = new Mat();
        Cv2.Min(lifted, cap, held);

        lifted.CopyTo(roi, inside);
        held.CopyTo(roi, edge);
    }

    private static void Drop(List<(Veil V, Mat Part, Rect Crop)>? items)
    {
        if (items != null) foreach (var i in items) i.Part.Dispose();
    }

    private static Mat ToGray(Mat img) => img.Channels() switch
    {
        1 => img.Clone(),
        4 => img.CvtColor(ColorConversionCodes.BGRA2GRAY),
        _ => img.CvtColor(ColorConversionCodes.BGR2GRAY),
    };

    private static Rect Grown(Rect r, double ratio)
    {
        int x0 = (int)(r.X - ratio * r.Width), y0 = (int)(r.Y - ratio * r.Height);
        int x1 = (int)(r.X + (1 + ratio) * r.Width), y1 = (int)(r.Y + (1 + ratio) * r.Height);
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>지름 n(홀수로 올림, 3 이상)의 둥근 커널</summary>
    private static Mat Ell(double n)
    {
        int k = Math.Max(3, (int)Math.Round(n) | 1);
        return Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(k, k));
    }

    /// <summary>창의 히스토그램에서 덧칠 아래 흰 살의 후보 봉우리 — 좁고 위쪽이 뚝 끊기는 것 둘까지</summary>
    private static List<(int Top, double Mass)> Peaks(Mat gray, Rect win)
    {
        var hist = new double[256];
        unsafe
        {
            for (int y = win.Y; y < win.Bottom; y++)
            {
                byte* p = (byte*)gray.Ptr(y);
                for (int x = win.X; x < win.Right; x++) hist[p[x]]++;
            }
        }
        double n = (double)win.Width * win.Height;
        var sm = new double[256];
        for (int t = 0; t < 256; t++)
        {
            double sum = 0;
            for (int u = Math.Max(0, t - 2); u <= Math.Min(255, t + 2); u++) sum += hist[u];
            sm[t] = sum / 5;
        }
        double Sum(int a, int b) { double v = 0; for (int u = Math.Max(0, a); u <= Math.Min(255, b); u++) v += hist[u]; return v; }
        var found = new List<(int Top, double Mass)>();
        for (int t = TopMin; t <= TopMax; t++)
        {
            bool peak = true;
            for (int u = t - 6; u <= t + 6 && peak; u++) if (sm[u] > sm[t]) peak = false;
            if (!peak) continue;
            double mass = Sum(t - 4, t + 4);
            if (mass < 0.02 * n) continue;
            if (Sum(t + 8, t + 28) > 0.5 * Sum(t - 8, t + 8)) continue;   // 위쪽이 안 끊김 = 그냥 밝기가 퍼진 그림
            found.Add((t, mass / n));
        }
        return found.OrderByDescending(f => f.Mass).Take(2).ToList();
    }

    /// <summary>꼭대기 밝기 하나로 덩어리를 뽑아 다듬고 확인된 것만 돌려줌 (Part는 Crop 크기의 0/255 마스크 — 받은 쪽이 치움)</summary>
    /// <param name="color">색 그림 (3·4채널, 채널별 세기를 견줌) — 회색 입력이면 null</param>
    private static List<(Veil V, Mat Part, Rect Crop)> Candidates(Mat gray, Mat? color, Mat search0, int top, double s, int? prior)
    {
        var result = new List<(Veil, Mat, Rect)>();
        var page = new Rect(0, 0, gray.Cols, gray.Rows);
        int minArea = (int)(400 * s * s);
        using var nbAll = new Mat();
        Cv2.Threshold(gray, nbAll, top + TopSlack, 255, ThresholdTypes.BinaryInv);
        using var search = search0.Clone();
        using var open = Ell(9 * s);
        using var three = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var op = new Mat(); using var labels = new Mat(); using var stats = new Mat(); using var cents = new Mat();
        using var beyond = new Mat();   // 덧칠 밝기인데 범위 밖인 픽셀
        // 덩어리 j가 범위 가장자리에서 잘렸는가 (범위 밖의 같은 밝기 픽셀과 맞닿음)
        bool Cut(int j, Rect box)
        {
            var near = new Rect(box.X - 1, box.Y - 1, box.Width + 2, box.Height + 2) & page;
            using var lab = new Mat(labels, near); using var comp = new Mat();
            Cv2.InRange(lab, new Scalar(j), new Scalar(j), comp);
            Cv2.Dilate(comp, comp, three);
            using var bey = new Mat(beyond, near);
            Cv2.BitwiseAnd(comp, bey, comp);
            return Cv2.CountNonZero(comp) >= 12;
        }
        int n = 0;
        bool cutLeft = false;   // 끝까지 넓히고도 범위 밖으로 이어지는 덩어리가 남았는가
        for (int round = 0; ; round++)
        {
            using (var nb = new Mat())
            {
                Cv2.BitwiseAnd(nbAll, search, nb);
                Cv2.MorphologyEx(nb, op, MorphTypes.Open, open);
            }
            n = Cv2.ConnectedComponentsWithStats(op, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
            using (var notSearch = new Mat())
            {
                Cv2.BitwiseNot(search, notSearch);
                Cv2.BitwiseAnd(nbAll, notSearch, beyond);
            }
            if (Cv2.CountNonZero(beyond) == 0) break;
            if (round >= MaxGrow) { cutLeft = true; break; }
            // 범위 가장자리에서 잘린 덩어리: 범위 밖으로 이어지면 그 상자를 넓혀 다시 뽑음
            bool grew = false;
            for (int j = 1; j < n; j++)
            {
                if (stats.At<int>(j, (int)ConnectedComponentsTypes.Area) < minArea) continue;
                var box = BoxOf(stats, j);
                if (!Cut(j, box)) continue;
                var wider = Grown(box, 0.6) & page;
                search.Rectangle(wider, Scalar.White, -1);
                grew = true;
            }
            if (!grew) break;
        }

        int pad = (int)(12 * s);
        using var k3 = Ell(3); using var hullGrow = Ell(11 * s); using var open7 = Ell(7 * s);
        for (int j = 1; j < n; j++)
        {
            if (stats.At<int>(j, (int)ConnectedComponentsTypes.Area) < minArea) continue;
            var box = BoxOf(stats, j);
            if (cutLeft && Cut(j, box)) continue;   // 아직도 잘린 덩어리: 반쪽만 걷게 되니 안 잡음 (씨앗보다 훨씬 큰 덧칠)
            var crop = new Rect(box.X - pad, box.Y - pad, box.Width + 2 * pad, box.Height + 2 * pad) & page;
            using var lab = new Mat(labels, crop); using var comp = new Mat();
            Cv2.InRange(lab, new Scalar(j), new Scalar(j), comp);
            using var g0 = new Mat(gray, crop);
            using var c0 = color != null ? new Mat(color, crop) : null;
            // 다듬기: 꼭대기 밝기 픽셀들의 볼록 껍질 안만 — 덧칠 안의 톤 깔린 자리는 살리고 가장자리에 붙은 머리카락·먹칠은 뗌
            using var tp = new Mat();
            Cv2.InRange(g0, new Scalar(top - BandLow), new Scalar(top + BandHigh), tp);
            Cv2.BitwiseAnd(tp, comp, tp);
            Cv2.MorphologyEx(tp, tp, MorphTypes.Open, k3);
            using var pts = new Mat();
            Cv2.FindNonZero(tp, pts);
            if (pts.Rows < 20) continue;
            using var core = new Mat(comp.Size(), MatType.CV_8UC1, Scalar.Black);
            using (var hull = new Mat())
            {
                Cv2.ConvexHull(pts, hull);
                hull.GetArray(out Point[] corners);
                Cv2.FillConvexPoly(core, corners, Scalar.White);
            }
            Cv2.Dilate(core, core, hullGrow);
            using var refined = new Mat();
            Cv2.BitwiseAnd(comp, core, refined);
            Cv2.MorphologyEx(refined, refined, MorphTypes.Open, open7);
            using var l2 = new Mat(); using var s2 = new Mat(); using var c2 = new Mat();
            int n2 = Cv2.ConnectedComponentsWithStats(refined, l2, s2, c2, PixelConnectivity.Connectivity8, MatType.CV_32S);
            for (int q = 1; q < n2; q++)
            {
                if (s2.At<int>(q, (int)ConnectedComponentsTypes.Area) < minArea) continue;
                var part = new Mat();
                Cv2.InRange(l2, new Scalar(q), new Scalar(q), part);
                var pb = BoxOf(s2, q);
                var v = Verify(g0, part, top, s, prior, new Rect(crop.X + pb.X, crop.Y + pb.Y, pb.Width, pb.Height));
                if (v != null && c0 != null && !ChannelsAgree(c0, part, s)) v = null;   // 채널마다 세기가 다름 — 색 그림자·색 덮개
                if (v != null) result.Add((v, part, crop));
                else part.Dispose();
            }
        }
        return result;
    }

    private static Rect BoxOf(Mat stats, int i) => new(stats.At<int>(i, (int)ConnectedComponentsTypes.Left), stats.At<int>(i, (int)ConnectedComponentsTypes.Top),
        stats.At<int>(i, (int)ConnectedComponentsTypes.Width), stats.At<int>(i, (int)ConnectedComponentsTypes.Height));

    /// <summary>덩어리 하나가 덧칠인지: 경계 안팎의 밝은 값의 비가 고른가(같은 그림이 일정하게 어두워짐), 경계가 그린 선이 아닌가, 꼭대기 밝기가 면으로 깔렸는가</summary>
    /// <returns>덧칠이면 잰 값, 아니면 null</returns>
    private static Veil? Verify(Mat gray, Mat part, int top, double s, int? prior, Rect box)
    {
        int w = gray.Cols, h = gray.Rows;
        var pairs = CellPairs(gray, part, part, s, out var dout);
        using var doutOwner = dout;
        if (pairs.Count < 3) return null;
        using var darkNear = new Mat();
        using (var five = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5))) Cv2.Erode(gray, darkNear, five);
        using var band = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        long partN = 0, bandN = 0, edgeN = 0, edgeDark = 0;
        unsafe
        {
            for (int y = 0; y < h; y++)
            {
                byte* pg = (byte*)gray.Ptr(y), pp = (byte*)part.Ptr(y), pd = (byte*)darkNear.Ptr(y), pb = (byte*)band.Ptr(y);
                float* po = (float*)dout.Ptr(y);
                for (int x = 0; x < w; x++)
                {
                    if (pp[x] != 0)
                    {
                        partN++;
                        if (pg[x] >= top - BandLow && pg[x] <= top + BandHigh) { bandN++; pb[x] = 255; }
                    }
                    else if (po[x] > 0 && po[x] <= 2) { edgeN++; if (pd[x] <= 40) edgeDark++; }
                }
            }
        }
        if (partN == 0) return null;

        var ratios = pairs.Select(p => p.A / p.B).ToList();
        var white = pairs.Where(p => p.B >= 200).Select(p => p.A / p.B).ToList();
        double k, spread;
        if (white.Count >= 3)
        {
            // 흰 둘레 칸만으로: 가운데값 둘레(±0.06)에 든 칸이 셋 이상이고 6할 이상 — 톤·어두운 둘레 칸은 비가 흔들려도 안 셈
            k = Median(white);
            int agree = white.Count(r => Math.Abs(r - k) <= 0.06);
            spread = agree >= 3 && agree >= 0.6 * white.Count ? 0 : 1;
        }
        else
        {
            k = Median(ratios);
            spread = Percentile(ratios, 75) - Percentile(ratios, 25);
        }
        double lined = edgeN > 0 ? edgeDark / (double)edgeN : 1.0;
        double stepBefore = Median(pairs.Select(p => p.B - p.A).ToList()), stepAfter = Median(pairs.Select(p => p.B - Math.Min(255.0, p.A / k)).ToList());
        double topShare = bandN / (double)partN;
        double flat;
        using (var face = Ell(Math.Max(5, 5 * s)))   // 낮은 해상도에서도 5 아래로 안 줄임 — 3px 잔무늬가 면으로 세어짐
        {
            Cv2.MorphologyEx(band, band, MorphTypes.Open, face);
            flat = Cv2.CountNonZero(band) / (double)partN;
        }
        bool nearPrior = prior is int p && Math.Abs(top - p) <= 5;

        bool ok = k >= KMin && k <= KMax && spread <= 0.10 && lined <= LinedMax && stepBefore >= 35 && Math.Abs(stepAfter) <= 20;
        // 흰 둘레가 있으면 경계의 비와 히스토그램의 꼭대기가 맞아야 함, 없으면 앞서 잰 세기와 맞을 때만
        if (white.Count >= 2) ok = ok && Math.Abs(k * 255.0 - top) <= VeilTol;
        else ok = ok && nearPrior;
        if (prior is int p1 && Math.Abs(k * 255.0 - p1) > VeilTol) ok = false;   // 한 작품의 덧칠 세기는 같음 — 앞에서 잰 값과 다르면 그늘·톤
        if (topShare < TopShareMin && !nearPrior) ok = false;
        if (topShare > TopShareMax) ok = false;   // 안에 그림이 안 비침 — 걷으면 흰 면만 남고 다시 그려지지도 않음
        if (flat < FlatMin && !(nearPrior && white.Count >= 2)) ok = false;   // 톤 위의 덧칠(면이 적음)은 앞서 잰 세기와 맞을 때만
        if (ok && BrightIslandShare(gray, part, top) > IslandMax) ok = false;   // 덧칠 위에 뜬 밝은 것(흰 글) — 글 상자의 바탕
        return ok ? new Veil(box, (int)partN, k, top, lined, flat, stepBefore, stepAfter, ratios.Count, white.Count) : null;
    }

    /// <summary>덧칠 안에 갇힌 밝은 섬의 몫 — 덧칠은 아래의 무엇도 꼭대기보다 밝게 두지 않으므로, 밝은 섬은 덧칠 위에 그린 것(글 상자의 흰 글)</summary>
    /// <param name="gray">회색 그림 (part와 같은 크기)</param>
    /// <param name="part">덩어리 (0/255)</param>
    /// <param name="top">꼭대기 밝기</param>
    /// <returns>바깥 윤곽 안의 구멍 가운데 꼭대기 + 30보다 밝은 픽셀 수 ÷ 덩어리 넓이</returns>
    private static double BrightIslandShare(Mat gray, Mat part, int top)
    {
        int area = Cv2.CountNonZero(part);
        if (area == 0) return 0;
        using var filled = new Mat(part.Size(), MatType.CV_8UC1, Scalar.Black);
        using (var copy = part.Clone())   // FindContours는 입력을 고침
        {
            Cv2.FindContours(copy, out Point[][] outer, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            Cv2.DrawContours(filled, outer, -1, Scalar.White, -1);
        }
        using var holes = new Mat(); using var bright = new Mat();
        Cv2.Subtract(filled, part, holes);
        Cv2.Threshold(gray, bright, Math.Min(254, top + IslandGap), 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(bright, holes, bright);
        return Cv2.CountNonZero(bright) / (double)area;
    }

    /// <summary>세 채널이 같은 세기로 어두워졌는가 — 검은 덧칠은 같고, 색 그림자·색 덮개는 채널마다 다름</summary>
    /// <param name="color">색 그림 (3·4채널, part와 같은 크기)</param>
    /// <param name="part">덩어리 (0/255)</param>
    /// <returns>잴 수 있는 채널이 둘 이상이고 세기의 차가 0.06을 넘으면 false, 아니면 true</returns>
    private static bool ChannelsAgree(Mat color, Mat part, double s)
    {
        Cv2.Split(color, out Mat[] channels);
        try
        {
            var ks = new List<double>();
            foreach (var ch in channels.Take(3))
            {
                var pairs = CellPairs(ch, part, part, s, out var dout);
                dout.Dispose();
                var white = pairs.Where(p => p.B >= 200).Select(p => p.A / p.B).ToList();
                if (white.Count >= 2) ks.Add(Median(white));
                else if (pairs.Count >= 2) ks.Add(Median(pairs.Select(p => p.A / p.B).ToList()));
            }
            return ks.Count < 2 || ks.Max() - ks.Min() <= ChannelSpread;
        }
        finally { foreach (var ch in channels) ch.Dispose(); }
    }

    /// <summary>경계를 칸으로 나눠 칸마다 안쪽 띠·바깥 띠의 밝은 값(80번째 백분위) 한 쌍 — 바깥이 너무 어두운 칸(100 미만)과 픽셀이 모자란 칸은 뺌</summary>
    /// <param name="inside">안쪽 띠를 재는 자리 (이 마스크의 경계에서 안으로 2~6px)</param>
    /// <param name="shape">바깥 띠를 재는 자리 (이 마스크의 경계에서 밖으로 2~6px) — 보통 inside와 같고, 저장된 자리를 깎아 잴 때만 다름</param>
    /// <param name="dout">shape 밖 픽셀의 shape까지 거리(32F) — 받은 쪽이 치움</param>
    private static List<(double A, double B)> CellPairs(Mat gray, Mat inside, Mat shape, double s, out Mat dout) =>
        CellPairs(gray, inside, shape, s, out dout, out _);

    /// <summary>칸마다의 쌍 + 둘레 전체를 한 칸으로 본 쌍</summary>
    /// <param name="ring">띠 전체의 안쪽·바깥 밝은 값 한 쌍 — 띠의 픽셀이 30개에 못 미치거나 바깥이 너무 어두우면(100 미만) null</param>
    private static List<(double A, double B)> CellPairs(Mat gray, Mat inside, Mat shape, double s, out Mat dout, out (double A, double B)? ring)
    {
        int w = gray.Cols, h = gray.Rows;
        using var din = new Mat(); using var inv = new Mat();
        dout = new Mat();
        Cv2.DistanceTransform(inside, din, DistanceTypes.L2, DistanceTransformMasks.Mask5);
        Cv2.BitwiseNot(shape, inv);
        Cv2.DistanceTransform(inv, dout, DistanceTypes.L2, DistanceTransformMasks.Mask5);
        float lo = (float)(2 * s), hi = (float)(5 * s + 1);
        int cell = Math.Max(16, (int)Math.Round(32 * s));
        int cols = (w + cell - 1) / cell, rows = (h + cell - 1) / cell;
        var inner = new List<double>?[rows * cols]; var outer = new List<double>?[rows * cols];
        unsafe
        {
            for (int y = 0; y < h; y++)
            {
                byte* pg = (byte*)gray.Ptr(y), pin = (byte*)inside.Ptr(y), psh = (byte*)shape.Ptr(y);
                float* pi = (float*)din.Ptr(y), po = (float*)dout.Ptr(y);
                int row = y / cell * cols;
                for (int x = 0; x < w; x++)
                {
                    if (pin[x] != 0 && pi[x] >= lo && pi[x] <= hi) (inner[row + x / cell] ??= []).Add(pg[x]);
                    if (psh[x] == 0 && po[x] >= lo && po[x] <= hi) (outer[row + x / cell] ??= []).Add(pg[x]);
                }
            }
        }
        var pairs = new List<(double A, double B)>();
        for (int c = 0; c < inner.Length; c++)
        {
            if (inner[c] is not { Count: >= 30 } i || outer[c] is not { Count: >= 30 } o) continue;
            double a = Percentile(i, 80), b = Percentile(o, 80);
            if (b >= 100) pairs.Add((a, b));
        }
        var allIn = inner.Where(l => l != null).SelectMany(l => l!).ToList(); var allOut = outer.Where(l => l != null).SelectMany(l => l!).ToList();
        ring = null;
        if (allIn.Count >= 30 && allOut.Count >= 30)
        {
            double a = Percentile(allIn, 80), b = Percentile(allOut, 80);
            if (b >= 100) ring = (a, b);
        }
        return pairs;
    }

    /// <summary>덧칠 자리의 경계에서 세기를 다시 잼 — 재생성이 저장된 덧칠 자리를 걷을 때 씀</summary>
    /// <param name="img">쪽 그림</param>
    /// <param name="mask">덧칠 자리 (img 크기 8U)</param>
    /// <returns>세기 k (보이는 값 = k × 밑그림). 덮인 것이 아니거나(비가 0.2~0.8 밖) 잴 픽셀이 모자라면 null</returns>
    public static double? Measure(Mat img, Mat mask)
    {
        if (img.Empty() || Cv2.CountNonZero(mask) == 0) return null;
        double s = ScaleFor(img.Cols);
        var box = Cv2.BoundingRect(mask);
        int pad = (int)(12 * s);
        var crop = new Rect(box.X - pad, box.Y - pad, box.Width + 2 * pad, box.Height + 2 * pad) & new Rect(0, 0, img.Cols, img.Rows);
        using var roi = new Mat(img, crop); using var gray = ToGray(roi);
        using var part = new Mat();
        using (var m = new Mat(mask, crop)) Cv2.Threshold(m, part, 0, 255, ThresholdTypes.Binary);
        // 저장된 덧칠 자리는 가장자리의 번진 픽셀(반쯤 덮인 것)까지 덮음 — 그대로 재면 안쪽 띠가 밝게 잡혀 세기가 옅게 나옴. 두어 픽셀 깎아 다 덮인 데서 잼
        using var core = Shaved(part, s, 100);
        var pairs = CellPairs(gray, core, part, s, out var dout, out var ring);
        dout.Dispose();
        var white = pairs.Where(p => p.B >= 200).Select(p => p.A / p.B).ToList();
        // 흰 둘레 칸이 둘 이상이면 그것만(톤·어두운 둘레는 비가 흔들림), 아니면 칸 셋 이상의 가운데값. 칸이 모자란 작은 덧칠은 둘레 전체를 한 칸으로
        double k;
        if (white.Count >= 2) k = Median(white);
        else if (pairs.Count >= 3) k = Median(pairs.Select(p => p.A / p.B).ToList());
        else if (ring is var (a, b)) k = a / b;
        else return null;
        return k is >= 0.2 and <= 0.8 ? k : null;
    }

    /// <summary>그 자리가 아직 덮여 있는가 — 이미 걷힌 그림(채색 뒤에서 시작한 다시 렌더링)을 두 번 걷지 않게</summary>
    /// <returns>마스크를 두어 픽셀 깎은 자리의 85% 이상이 k × 255 + 16 이하면 true</returns>
    public static bool StillVeiled(Mat img, Mat mask, double k)
    {
        if (img.Empty() || Cv2.CountNonZero(mask) == 0) return false;
        var box = Cv2.BoundingRect(mask);
        using var roi = new Mat(img, box); using var gray = ToGray(roi);
        using var part = new Mat();
        using (var m = new Mat(mask, box)) Cv2.Threshold(m, part, 0, 255, ThresholdTypes.Binary);
        // 적어 둔 덧칠 자리는 1px 불린 것 — 불린 테는 안 덮인 밝은 픽셀이라 작은·가는 덧칠에서는 몫이 큼. 두어 픽셀 깎은 데서 셈
        using var core = Shaved(part, ScaleFor(img.Cols), 30);
        using var under = new Mat();
        Cv2.Threshold(gray, under, k * 255.0 + VeilTol, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(under, core, under);
        return Cv2.CountNonZero(under) >= 0.85 * Cv2.CountNonZero(core);
    }

    /// <summary>덧칠 자리를 두어 픽셀(2·s, 2 이상) 깎은 것 — 가장자리의 번진·불린 픽셀을 뺀 다 덮인 자리</summary>
    /// <param name="keepAbove">깎고 남은 픽셀이 이보다 적으면(가는 덧칠) 깎지 않은 것을 돌려줌</param>
    /// <returns>part 크기의 0/255 마스크 — 받은 쪽이 치움</returns>
    private static Mat Shaved(Mat part, double s, int keepAbove)
    {
        int shave = Math.Max(2, (int)Math.Round(2 * s));
        var core = new Mat();
        // 상자 밖은 덧칠이 아님(0)으로 보고 깎음 — 기본값은 상자 가장자리를 안 깎아, 상자를 꽉 채운 반듯한 띠가 그대로 남음
        using (var ell = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(2 * shave + 1, 2 * shave + 1)))
            Cv2.Erode(part, core, ell, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        if (Cv2.CountNonZero(core) < keepAbove) part.CopyTo(core);
        return core;
    }

    /// <summary>백분위 (선형 보간 — numpy와 같게)</summary>
    private static double Percentile(List<double> values, double q)
    {
        var v = values.OrderBy(x => x).ToList();
        if (v.Count == 0) return 0;
        double pos = (v.Count - 1) * q / 100.0;
        int lo = (int)Math.Floor(pos);
        return lo + 1 < v.Count ? v[lo] + (pos - lo) * (v[lo + 1] - v[lo]) : v[lo];
    }

    private static double Median(List<double> values) => Percentile(values, 50);
}
