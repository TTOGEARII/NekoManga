using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>가리기 획의 점 (쪽 픽셀)</summary>
public sealed record SfxMaskPoint(double X, double Y);

/// <summary>가리기 획 하나 (Carrot ImageRedactionStroke)</summary>
/// <param name="Shape">rectangle(첫 점·끝 점이 모서리) | round | square (붓 모양)</param>
/// <param name="Points">쪽 픽셀 자리</param>
/// <param name="Size">붓 크기 (px, 사각형은 안 씀)</param>
/// <param name="Operation">hide(가림) | restore(가림 지우개)</param>
/// <param name="Isolation">묶음 번호의 길 — 복사해 온 획의 지우개가 제 묶음 안에서만 지우게</param>
public sealed record SfxMaskStroke(string Shape, IReadOnlyList<SfxMaskPoint> Points, double Size = 1, string Operation = SfxMask.Hide,
    IReadOnlyList<int>? Isolation = null)
{
    /// <summary>값으로 견줌 (목록 칸은 내용으로)</summary>
    public bool Equals(SfxMaskStroke? o) =>
        o != null && Shape == o.Shape && Size.Equals(o.Size) && Operation == o.Operation && Points.SequenceEqual(o.Points)
        && (Isolation ?? []).SequenceEqual(o.Isolation ?? []);

    public override int GetHashCode() => HashCode.Combine(Shape, Size, Operation, Points.Count);
}

/// <summary>보내기 전 가리기 — 획을 쪽 마스크로 그리고, 보내는 사본만 흰색으로 가림 (Carrot imageRedaction: 그리기·복사 규칙·겹침 판정)</summary>
public static class SfxMask
{
    public const string Rectangle = "rectangle", Round = "round", Square = "square", Hide = "hide", Restore = "restore";
    /// <summary>쪽마다 획 수 한도</summary>
    public const int MaxStrokes = 1000;
    /// <summary>획마다 점 수 한도</summary>
    public const int MaxPoints = 20000;
    /// <summary>붓 크기 한도 (편집기는 1000까지, 비율로 복사하면 4000까지)</summary>
    public const int MaxBrush = 4000;
    /// <summary>쪽 한 변 한도</summary>
    public const int MaxSide = 200000;
    /// <summary>묶음 깊이 한도</summary>
    internal const int MaxIsolationDepth = 8;
    /// <summary>줄이거나 자른 그림의 픽셀이 가려지는 둘레 (원고 px) — 늘릴 때 보간이 읽는 이웃(4px)까지 덮어 가린 그림이 둘레에 섞여 나가지 않게</summary>
    internal const int DerivedGrow = 4;

    /// <summary>획들을 차례대로 쪽 마스크로 그림 — 가림은 255, 지우개는 0, 묶음은 따로 그려 합침</summary>
    /// <returns>마스크 (8UC1, 쪽 크기 — 호출자가 해제)</returns>
    public static Mat Rasterize(int width, int height, IReadOnlyList<SfxMaskStroke> strokes)
    {
        var mask = new Mat(Math.Max(1, height), Math.Max(1, width), MatType.CV_8UC1, Scalar.All(0));
        try { Paint(mask, strokes, 0, strokes.Count, 0); }
        catch { mask.Dispose(); throw; }
        return mask;
    }

    /// <summary>획 구간을 그림 — 이 깊이에서 묶음 번호가 같은 이어진 획들은 빈 층에 그려 합침 (그 안의 지우개는 제 묶음만 지움)</summary>
    private static void Paint(Mat target, IReadOnlyList<SfxMaskStroke> strokes, int from, int to, int depth)
    {
        for (int i = from; i < to;)
        {
            var iso = strokes[i].Isolation;
            if (iso == null || iso.Count <= depth || depth >= MaxIsolationDepth)
            {
                PaintStroke(target, strokes[i]);
                i++;
                continue;
            }
            int j = i + 1;
            while (j < to && strokes[j].Isolation is { } other && other.Count > depth && other[depth] == iso[depth]) j++;
            using var layer = new Mat(target.Size(), MatType.CV_8UC1, Scalar.All(0));
            Paint(layer, strokes, i, j, depth + 1);
            Cv2.BitwiseOr(target, layer, target);
            i = j;
        }
    }

    private static void PaintStroke(Mat mask, SfxMaskStroke s)
    {
        if (s.Points.Count == 0) return;
        byte value = s.Operation == Restore ? (byte)0 : (byte)255;
        if (s.Shape == Rectangle)
        {
            // 첫 점과 끝 점이 모서리, 걸친 픽셀까지 채움
            var (a, b) = (s.Points[0], s.Points[^1]);
            FillSpan(mask, Math.Floor(Math.Min(a.X, b.X)), Math.Floor(Math.Min(a.Y, b.Y)), Math.Ceiling(Math.Max(a.X, b.X)), Math.Ceiling(Math.Max(a.Y, b.Y)), value);
            return;
        }
        // 붓: 마디마다 크기의 1/4 간격으로 찍음
        double step = Math.Max(1, s.Size / 4);
        Stamp(mask, s, s.Points[0], value);
        for (int i = 1; i < s.Points.Count; i++)
        {
            var (p, q) = (s.Points[i - 1], s.Points[i]);
            double len = Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
            int n = (int)Math.Ceiling(len / step);
            for (int k = 1; k <= n; k++)
            {
                double t = (double)k / n;
                Stamp(mask, s, new SfxMaskPoint(p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t), value);
            }
        }
    }

    /// <summary>붓 한 번 — 네모는 상자, 원형은 픽셀 가운데가 반지름 안인 것</summary>
    private static unsafe void Stamp(Mat mask, SfxMaskStroke s, SfxMaskPoint at, byte value)
    {
        double r = s.Size / 2;
        if (s.Shape == Square)
        {
            FillSpan(mask, Math.Floor(at.X - r), Math.Floor(at.Y - r), Math.Ceiling(at.X + r), Math.Ceiling(at.Y + r), value);
            return;
        }
        int y1 = (int)Math.Max(0, Math.Floor(at.Y - r)), y2 = (int)Math.Min(mask.Height, Math.Ceiling(at.Y + r));
        for (int y = y1; y < y2; y++)
        {
            double dy = y + 0.5 - at.Y, rest = r * r - dy * dy;
            if (rest < 0) continue;
            double half = Math.Sqrt(rest);
            int x1 = (int)Math.Max(0, Math.Ceiling(at.X - half - 0.5)), x2 = (int)Math.Min(mask.Width - 1, Math.Floor(at.X + half - 0.5));
            if (x2 >= x1) new Span<byte>((byte*)mask.Ptr(y) + x1, x2 - x1 + 1).Fill(value);
        }
    }

    /// <summary>[x1, x2) × [y1, y2)를 채움 (쪽 안쪽만)</summary>
    private static unsafe void FillSpan(Mat mask, double x1, double y1, double x2, double y2, byte value)
    {
        int l = (int)Math.Clamp(x1, 0, mask.Width), t = (int)Math.Clamp(y1, 0, mask.Height);
        int r = (int)Math.Clamp(x2, 0, mask.Width), b = (int)Math.Clamp(y2, 0, mask.Height);
        if (r <= l) return;
        for (int y = t; y < b; y++) new Span<byte>((byte*)mask.Ptr(y) + l, r - l).Fill(value);
    }

    /// <summary>효과음 상자가 가린 자리에 닿는지 (상자의 픽셀 자리에 가린 픽셀이 하나라도)</summary>
    public static bool Touches(Mat mask, SfxBox box)
    {
        using var part = new Mat(mask, SfxCodexImages.ToPixels(box, mask.Width, mask.Height));
        return Cv2.CountNonZero(part) > 0;
    }

    /// <summary>가린 자리를 흰색으로 칠함 (보내는 사본에만 씀)</summary>
    /// <param name="bgr">그림 (BGR, 마스크와 같은 크기, 직접 고침)</param>
    public static void ApplyWhite(Mat bgr, Mat mask)
    {
        if (bgr.Size() != mask.Size()) throw new ArgumentException(Loc.T("가리기 그림의 크기가 다르다냥."));
        bgr.SetTo(Scalar.All(255), mask);
    }

    /// <summary>쪽에서 잘라 늘리거나 줄인 그림의 마스크 — 그 픽셀이 온 원고 자리를 사방 4px 넓혀 가린 픽셀에 닿으면 가림</summary>
    /// <param name="mask">쪽 마스크</param>
    /// <param name="source">그 그림이 온 쪽의 자리</param>
    /// <param name="width">그림의 폭</param>
    /// <returns>마스크 (8UC1, 그림 크기 — 호출자가 해제)</returns>
    public static unsafe Mat Derived(Mat mask, Rect source, int width, int height)
    {
        using var ones = new Mat();
        Cv2.Threshold(mask, ones, 0, 1, ThresholdTypes.Binary);
        using var sum = new Mat();
        Cv2.Integral(ones, sum, MatType.CV_32S);
        var derived = new Mat(height, width, MatType.CV_8UC1, Scalar.All(0));
        // 픽셀의 열·행이 덮는 원고 범위 (넓힌 뒤 쪽 안으로)
        (int A, int B)[] Ranges(int n, int start, int extent, int limit)
        {
            var r = new (int, int)[n];
            for (int i = 0; i < n; i++)
                r[i] = (Math.Clamp((int)Math.Floor(start + (double)i * extent / n) - DerivedGrow, 0, limit),
                        Math.Clamp((int)Math.Ceiling(start + (double)(i + 1) * extent / n) + DerivedGrow, 0, limit));
            return r;
        }
        var xs = Ranges(width, source.X, source.Width, mask.Width);
        var ys = Ranges(height, source.Y, source.Height, mask.Height);
        for (int j = 0; j < height; j++)
        {
            var (y1, y2) = ys[j];
            if (y2 <= y1) continue;
            int* top = (int*)sum.Ptr(y1), bottom = (int*)sum.Ptr(y2);
            byte* row = (byte*)derived.Ptr(j);
            for (int i = 0; i < width; i++)
            {
                var (x1, x2) = xs[i];
                if (x2 > x1 && bottom[x2] - bottom[x1] - top[x2] + top[x1] > 0) row[i] = 255;
            }
        }
        return derived;
    }

    // ── 편집 (선택 도구) ──

    /// <summary>획을 감싼 상자 (붓은 반 크기만큼 넓힘)</summary>
    public static (double X1, double Y1, double X2, double Y2) Bounds(SfxMaskStroke s)
    {
        if (s.Points.Count == 0) return (0, 0, 0, 0);
        var pts = s.Shape == Rectangle ? [s.Points[0], s.Points[^1]] : s.Points;
        double pad = s.Shape == Rectangle ? 0 : s.Size / 2;
        return (pts.Min(p => p.X) - pad, pts.Min(p => p.Y) - pad, pts.Max(p => p.X) + pad, pts.Max(p => p.Y) + pad);
    }

    /// <summary>그 자리의 획 (위에 놓인 것 먼저)</summary>
    /// <returns>획 번호, 없으면 -1</returns>
    public static int HitTest(IReadOnlyList<SfxMaskStroke> strokes, double x, double y)
    {
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            var (x1, y1, x2, y2) = Bounds(strokes[i]);
            if (x >= x1 && x <= x2 && y >= y1 && y <= y2) return i;
        }
        return -1;
    }

    /// <summary>획을 옮김 — 모든 점이 쪽 안에 남게 움직임을 줄임</summary>
    public static SfxMaskStroke Moved(SfxMaskStroke s, double dx, double dy, int width, int height)
    {
        if (s.Points.Count == 0) return s;
        dx = Math.Clamp(dx, -s.Points.Min(p => p.X), width - s.Points.Max(p => p.X));
        dy = Math.Clamp(dy, -s.Points.Min(p => p.Y), height - s.Points.Max(p => p.Y));
        return s with { Points = [.. s.Points.Select(p => new SfxMaskPoint(p.X + dx, p.Y + dy))] };
    }

    /// <summary>사각형의 오른쪽 아래 모서리를 그 자리로 (왼쪽 위는 그대로, 1×1 이상, 쪽 안)</summary>
    public static SfxMaskStroke Resized(SfxMaskStroke s, double x, double y, int width, int height)
    {
        if (s.Shape != Rectangle || s.Points.Count == 0) return s;
        var (x1, y1, _, _) = Bounds(s);
        return s with { Points = [new(x1, y1), new(Math.Clamp(x, x1 + 1, Math.Max(x1 + 1, width)), Math.Clamp(y, y1 + 1, Math.Max(y1 + 1, height)))] };
    }

    // ── 다른 쪽에 복사 (Carrot imageRedactionCopyPolicy·Editing) ──

    /// <summary>복사할 수 없는 까닭</summary>
    /// <param name="proportional">크기가 달라도 같은 비율이면 맞춰 복사</param>
    /// <returns>null(됨) | dimensions(크기 한도 밖) | size(크기가 다름) | aspect(비율이 다름) | brush(맞춘 붓이 한도 밖)</returns>
    public static string? CopyProblem(int sourceW, int sourceH, IReadOnlyList<SfxMaskStroke> strokes, int targetW, int targetH, bool proportional)
    {
        if (new[] { sourceW, sourceH, targetW, targetH }.Any(v => v is <= 0 or > MaxSide)) return "dimensions";
        if (!proportional && (sourceW != targetW || sourceH != targetH)) return "size";
        if ((long)sourceW * targetH != (long)targetW * sourceH) return "aspect";
        double factor = (double)targetW / sourceW;
        return strokes.Any(s => s.Shape != Rectangle && s.Size * factor is not (>= 1 and <= MaxBrush)) ? "brush" : null;
    }

    /// <summary>획을 다른 크기의 쪽에 맞춤 (폭 비율 하나로 — 점은 쪽 안으로, 붓 크기도 같이)</summary>
    public static IReadOnlyList<SfxMaskStroke> Scaled(IReadOnlyList<SfxMaskStroke> strokes, int sourceW, int targetW, int targetH)
    {
        double f = (double)targetW / sourceW;
        return [.. strokes.Select(s => s with
        {
            Points = [.. s.Points.Select(p => new SfxMaskPoint(Math.Min(targetW, p.X * f), Math.Min(targetH, p.Y * f)))],
            Size = s.Shape == Rectangle ? s.Size : s.Size * f,
        })];
    }

    /// <summary>복사해 온 획을 그 쪽의 획에 합침 — 지우개가 든 복사본은 묶음으로 넣어 제 안에서만 지우게 함</summary>
    /// <param name="replace">있던 획을 버리고 바꿈</param>
    /// <exception cref="InvalidOperationException">획 수·묶음 깊이 한도를 넘음</exception>
    public static IReadOnlyList<SfxMaskStroke> Merged(IReadOnlyList<SfxMaskStroke> existing, IReadOnlyList<SfxMaskStroke> copied, bool replace)
    {
        IReadOnlyList<SfxMaskStroke> merged;
        if (replace || existing.Count == 0) merged = copied;
        else if (copied.Count == 0) merged = existing;
        else if (!copied.Any(s => s.Operation == Restore)) merged = [.. existing, .. copied];
        else
        {
            // 복사본 모두에 공통인 앞머리는 떼고 새 묶음 번호를 앞에 붙임
            int common = copied.Min(s => s.Isolation?.Count ?? 0);
            for (int d = 0; d < common; d++)
                if (copied.Any(s => s.Isolation![d] != copied[0].Isolation![d])) { common = d; break; }
            int group = existing.Max(s => s.Isolation is { Count: > 0 } iso ? iso[0] : 0) + 1;
            merged = [.. existing, .. copied.Select(s => s with { Isolation = [group, .. (s.Isolation ?? []).Skip(common)] })];
            if (merged.Any(s => s.Isolation is { Count: > MaxIsolationDepth })) throw new InvalidOperationException(Loc.T("가림 묶음이 너무 깊다냥."));
        }
        if (merged.Count > MaxStrokes) throw new InvalidOperationException(Loc.F($"한 쪽에 가림을 {MaxStrokes}개까지만 둘 수 있다냥."));
        return merged;
    }
}
