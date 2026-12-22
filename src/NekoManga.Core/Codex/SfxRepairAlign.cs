using System.Runtime.InteropServices;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>받은 지우기 답을 보낸 조각에 맞춤 — 안 바뀐 둘레로 밀림·배율과 둘레마다의 작은 어긋남을 찾음 (Carrot codexTypesettingRegistration·PixelSampling·SeamRegistration)</summary>
/// <remarks>회색 값은 Carrot처럼 float에 담고 계산은 double. 반올림은 JS Math.round (반은 올림)</remarks>
internal static class SfxRepairAlign
{
    private const double ContextLimit = 0.06, BoundaryLimit = 0.12;
    /// <summary>받아들이려면 둘레 표본이 이만큼은 있어야 함 (Carrot 그대로) — 맞지 않아도 넣기도 이만큼 못 모은 틀은 안 넣음</summary>
    internal const int MinSamples = 32;

    /// <summary>조각 픽셀을 받은 그림 자리로 옮기는 틀 (가운데 기준 배율 + 밀림 + 둘레 어긋남)</summary>
    internal sealed record Transform(double Dx, double Dy, double Scale, Seams? Seams = null);

    /// <summary>격자 마디마다 따로 맞춘 작은 어긋남 (못 맞춘 마디는 null)</summary>
    internal sealed record Seams(int Spacing, int Columns, int Rows, (double Dx, double Dy)?[] Offsets);

    /// <summary>지울 네모 둘레 네 쪽(왼·오·위·아래)의 오차, 표본 없는 쪽은 null</summary>
    internal sealed record Boundary(double?[] Sides, double Worst);

    /// <summary>맞출 때 뺀 자리에 닿은 보존 픽셀의 오차 (칸마다 가장 나쁜 것)</summary>
    internal sealed record MaskBoundary(int Samples, double Mean, double Worst);

    /// <summary>자리 맞추기 결과</summary>
    /// <param name="Accepted">둘레 표본이 넉넉하고 덮고 오차들이 문턱 안</param>
    /// <param name="ContextErrorBefore">맞추기 전 둘레 오차</param>
    /// <param name="ContextErrorAfter">맞춘 뒤 둘레 오차</param>
    /// <param name="Supported">지울 네모가 받은 그림 안으로 옮겨짐</param>
    /// <param name="Opaque">지울 네모 자리가 받은 그림에서 다 불투명</param>
    internal sealed record Registration(bool Accepted, Transform Transform, double ContextErrorBefore, double ContextErrorAfter, Boundary Boundary,
        MaskBoundary? MaskBoundary, int Samples, bool Supported, bool Opaque, string Reason);

    /// <summary>회색 그림 (0~1)</summary>
    private sealed record Gray(int Width, int Height, float[] Data);

    private readonly record struct Sample(int X, int Y, double Value, double Weight);

    /// <summary>받은 그림을 보낸 조각에 맞춤 (Carrot registerTypesettingPatch)</summary>
    /// <param name="source">보낸 조각 (BGR)</param>
    /// <param name="generated">받은 틀 (BGR, 같은 크기)</param>
    /// <param name="generatedAlpha">받은 틀의 알파 (8UC1), 없으면 다 불투명</param>
    /// <param name="erase">지울 네모 (조각 자리)</param>
    /// <param name="permission">맞출 때 뺄 자리 (8UC1, 0 아니면 뺌), 없으면 지울 네모와 그 곁을 뺌</param>
    /// <param name="unknown">근거로 안 쓸 자리 (8UC1, 0 아니면 뺌 — 둘레·경계·어긋남 표본에서 뺌), 없으면 null</param>
    /// <exception cref="ArgumentException">크기가 다름</exception>
    internal static Registration Register(Mat source, Mat generated, Mat? generatedAlpha, Rect erase, Mat? permission, Mat? unknown = null)
    {
        if (source.Size() != generated.Size() || (generatedAlpha != null && generatedAlpha.Size() != source.Size()) || (permission != null && permission.Size() != source.Size())
            || (unknown != null && unknown.Size() != source.Size()))
            throw new ArgumentException("registration inputs differ in size");   // loc:none
        var original = Grayscale(source);
        var candidate = Grayscale(generated);
        var mask = permission == null ? null : Bytes(permission);
        var hidden = unknown == null ? null : Bytes(unknown);
        var samples = ContextSamples(original, erase, mask, hidden);
        var fitSamples = ContextSamples(Smooth(original), erase, mask, hidden);
        var fitCandidate = Smooth(candidate);
        var identity = new Transform(0, 0, 1);
        double before = SampleError(candidate, samples, identity);
        var transform = identity;
        double error = SampleError(fitCandidate, fitSamples, identity);
        foreach (double step in new[] { 2, 0.5, 0.125 })
        {
            var (found, foundError) = SearchTransform(fitCandidate, fitSamples, transform, step, erase);
            if (foundError < error) (transform, error) = (found, foundError);
        }
        transform = RefineSeams(original, fitCandidate, mask, transform, hidden);
        error = SampleError(candidate, samples, transform);
        var boundary = BoundaryErrors(candidate, original, erase, transform, hidden);
        var maskBoundary = mask == null ? null : PermissionBoundaryErrors(candidate, original, mask, transform, hidden);
        bool enoughContext = samples.Count >= MinSamples;
        bool supported = SupportsErase(candidate.Width, candidate.Height, erase, transform);
        bool opaque = OpaqueBackground(generatedAlpha == null ? null : Bytes(generatedAlpha), source.Width, source.Height, erase, transform);
        bool accepted = enoughContext && supported && opaque && error <= ContextLimit && boundary.Worst <= BoundaryLimit && MaskBoundaryAccepted(maskBoundary);
        return new Registration(accepted, transform, before, error, boundary, maskBoundary, samples.Count, supported, opaque, Reason(enoughContext, supported && opaque, accepted));
    }

    /// <summary>맞춘 틀로 받은 그림을 조각 자리마다 이중 선형으로 뽑아 옮김 (Carrot compositeRegisteredPatch — 조각 전체, 알파 1)</summary>
    /// <param name="generated">받은 틀 (BGR)</param>
    /// <returns>옮긴 그림 (BGR, 같은 크기, 호출자가 해제)</returns>
    internal static Mat Composite(Mat generated, Transform transform)
    {
        int w = generated.Width, h = generated.Height;
        var src = Bytes(generated);
        var dst = new byte[src.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (px, py) = TransformedPoint(w, h, x, y, transform);
                int at = (y * w + x) * 3;
                for (int c = 0; c < 3; c++) dst[at + c] = (byte)JsRound(SampleChannel(src, w, h, 3, px, py, c));
            }
        var aligned = new Mat(h, w, MatType.CV_8UC3);
        Marshal.Copy(dst, 0, aligned.Data, dst.Length);
        return aligned;
    }

    /// <summary>틀을 안 옮긴 채 잰 둘레 (Carrot registerTypesettingPatch의 맞추기 전 수)</summary>
    /// <param name="Samples">둘레 표본 수</param>
    /// <param name="ContextError">둘레 오차</param>
    /// <param name="BoundaryWorst">지울 네모 경계 최악</param>
    internal sealed record Identity(int Samples, double ContextError, double BoundaryWorst);

    /// <summary>받은 틀을 옮기지 않고 둘레 표본·둘레 오차·경계 최악을 잼</summary>
    /// <param name="source">보낸 조각 (BGR)</param>
    /// <param name="generated">받은 틀 (BGR, 같은 크기)</param>
    /// <param name="erase">지울 네모 (조각 자리)</param>
    /// <param name="permission">맞출 때 뺄 자리 (8UC1, 0 아니면 뺌), 없으면 지울 네모와 그 곁을 뺌</param>
    internal static Identity AtIdentity(Mat source, Mat generated, Rect erase, Mat? permission)
    {
        var original = Grayscale(source);
        var candidate = Grayscale(generated);
        var samples = ContextSamples(original, erase, permission == null ? null : Bytes(permission), null);
        var identity = new Transform(0, 0, 1);
        return new Identity(samples.Count, SampleError(candidate, samples, identity), BoundaryErrors(candidate, original, erase, identity, null).Worst);
    }

    /// <summary>틀을 옮기지 않은 채 지울 네모 자리가 다 불투명한지 (알파 없으면 불투명)</summary>
    internal static bool OpaqueAtIdentity(Mat? alpha, Rect erase) =>
        alpha == null || OpaqueBackground(Bytes(alpha), alpha.Width, alpha.Height, erase, new Transform(0, 0, 1));

    // ── 자리 맞추기 ──

    /// <summary>밀림·배율을 한 걸음 크기로 훑어 둘레 오차가 가장 작은 틀 (지울 네모를 받은 그림 밖으로 내보내는 틀은 안 봄)</summary>
    private static (Transform Transform, double Error) SearchTransform(Gray image, List<Sample> samples, Transform initial, double step, Rect erase)
    {
        var transform = initial;
        double error = SampleError(image, samples, initial);
        int radius = step == 2 ? 5 : 3;
        int side = radius * 2 + 1;
        for (int scale = -2; scale <= 2; scale++)
            for (int position = 0; position < side * side; position++)
            {
                int x = position % side - radius;
                int y = position / side - radius;
                var proposal = new Transform(initial.Dx + x * step, initial.Dy + y * step, initial.Scale + scale * step * 0.01);
                if (!SupportsErase(image.Width, image.Height, erase, proposal)) continue;
                double next = SampleError(image, samples, proposal);
                if (next < error)
                {
                    error = next;
                    transform = proposal;
                }
            }
        return (transform, error);
    }

    /// <summary>뺀 자리 곁의 둘레만으로 격자 마디마다 작은 어긋남을 맞춤 — 하나도 안 움직이면 그대로</summary>
    private static Transform RefineSeams(Gray source, Gray candidate, byte[]? permission, Transform transform, byte[]? hidden)
    {
        if (permission == null) return transform;
        var seams = RegisterSeams(Smooth(source), permission, hidden, (x, y, dx, dy) =>
        {
            var (px, py) = TransformedPoint(candidate.Width, candidate.Height, x, y, transform);
            return SampleGray(candidate, px + dx, py + dy);
        });
        return seams == null ? transform : transform with { Seams = seams };
    }

    /// <summary>둘레 표본의 무게 붙은 평균 오차 (표본이 없으면 1)</summary>
    private static double SampleError(Gray image, List<Sample> samples, Transform transform)
    {
        double total = 0, weights = 0;
        foreach (var sample in samples)
        {
            var (x, y) = TransformedPoint(image.Width, image.Height, sample.X, sample.Y, transform);
            double value = SampleGray(image, x, y);
            total += sample.Weight * Math.Abs(value - sample.Value);
            weights += sample.Weight;
        }
        return weights != 0 ? total / weights : 1;
    }

    /// <summary>뺀 자리 곁 밖의 둘레 표본 (뺀 자리가 없으면 지울 네모 곁 밖, 모르는 자리는 뺌)</summary>
    private static List<Sample> ContextSamples(Gray image, Rect erase, byte[]? permission, byte[]? hidden)
    {
        var samples = new List<Sample>();
        int stride = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)image.Width * image.Height / 6000)));
        for (int y = 2; y < image.Height - 2; y += stride)
            for (int x = 2; x < image.Width - 2; x += stride)
            {
                // 글자 사이 빈 곳도 보존된 둘레로 씀
                if (permission != null ? NearPermission(image, permission, x, y) : Inside(x, y, erase, 4)) continue;
                if (hidden != null && hidden[y * image.Width + x] != 0) continue;
                samples.Add(MakeSample(image, x, y));
            }
        return samples;
    }

    private static bool NearPermission(Gray image, byte[] permission, int x, int y)
    {
        int top = Math.Max(0, y - 4), bottom = Math.Min(image.Height - 1, y + 4);
        int left = Math.Max(0, x - 4), right = Math.Min(image.Width - 1, x + 4);
        for (int row = top; row <= bottom; row++)
            for (int col = left; col <= right; col++)
                if (permission[row * image.Width + col] != 0) return true;
        return false;
    }

    /// <summary>표본 하나 — 기울기가 있는 픽셀일수록 무게가 큼</summary>
    private static Sample MakeSample(Gray image, int x, int y)
    {
        int at = y * image.Width + x;
        var d = image.Data;
        double gradient = Math.Abs((double)d[at + 1] - d[at - 1]) + Math.Abs((double)d[at + image.Width] - d[at - image.Width]);
        return new Sample(x, y, d[at], 1 + 6 * Math.Min(1, gradient));
    }

    /// <summary>지울 네모 둘레 띠의 쪽마다 오차 (모르는 자리는 뺌)</summary>
    private static Boundary BoundaryErrors(Gray generated, Gray source, Rect erase, Transform transform, byte[]? hidden)
    {
        var sides = new List<Sample>[] { [], [], [], [] };
        for (int y = Math.Max(2, erase.Y - 5); y < Math.Min(source.Height - 2, erase.Y + erase.Height + 5); y++)
            for (int x = Math.Max(2, erase.X - 5); x < Math.Min(source.Width - 2, erase.X + erase.Width + 5); x++)
            {
                if (Inside(x, y, erase, 0) || (hidden != null && hidden[y * source.Width + x] != 0)) continue;
                int side = x < erase.X ? 0 : x >= erase.X + erase.Width ? 1 : y < erase.Y ? 2 : 3;
                sides[side].Add(MakeSample(source, x, y));
            }
        var errors = sides.Select(s => s.Count > 0 ? SampleError(generated, s, transform) : (double?)null).ToArray();
        double worst = 0;
        foreach (var e in errors)
            if (e is double v) worst = Math.Max(worst, v);
        return new Boundary(errors, worst);
    }

    /// <summary>뺀 자리에 상하좌우로 닿은 보존 픽셀의 오차 — 칸마다 묶어 가장 나쁜 칸을 봄 (모르는 자리는 뺌)</summary>
    private static MaskBoundary PermissionBoundaryErrors(Gray generated, Gray source, byte[] permission, Transform transform, byte[]? hidden)
    {
        int w = source.Width;
        var order = new List<(int, int)>();
        var groups = new Dictionary<(int, int), List<Sample>>();
        for (int y = 1; y < source.Height - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int at = y * w + x;
                if (permission[at] != 0 || (hidden != null && hidden[at] != 0) || (permission[at - 1] == 0 && permission[at + 1] == 0 && permission[at - w] == 0 && permission[at + w] == 0)) continue;
                var key = (x / 16, y / 16);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = [];
                    groups[key] = group;
                    order.Add(key);
                }
                group.Add(MakeSample(source, x, y));
            }
        var all = order.SelectMany(k => groups[k]).ToList();
        double worst = 0;
        foreach (var key in order) worst = Math.Max(worst, SampleError(generated, groups[key], transform));
        return new MaskBoundary(all.Count, SampleError(generated, all, transform), worst);
    }

    private static bool MaskBoundaryAccepted(MaskBoundary? boundary) =>
        boundary == null || (boundary.Samples > 0 && boundary.Mean <= ContextLimit && boundary.Worst <= BoundaryLimit);

    /// <summary>결과의 까닭 (Carrot 원문 — 덤프에만 씀)</summary>
    private static string Reason(bool context, bool coverage, bool accepted)
    {
        if (!context) return "정합을 검증할 주변 문맥이 부족합니다.";   // loc:none
        if (!coverage) return "생성 배경이 제거 영역 전체를 불투명하게 덮지 못합니다.";   // loc:none
        return accepted ? "주변 문맥과 합성 경계의 기하 검사 통과; 시각 검수는 별도입니다." : "생성 배경과 원본의 선·명암 경계가 맞지 않습니다.";   // loc:none
    }

    /// <summary>지울 네모의 두 모서리가 받은 그림 안으로 옮겨지는지</summary>
    private static bool SupportsErase(int width, int height, Rect erase, Transform transform)
    {
        var (sx, sy) = TransformedPoint(width, height, erase.X, erase.Y, transform);
        var (ex, ey) = TransformedPoint(width, height, erase.X + erase.Width - 1, erase.Y + erase.Height - 1, transform);
        return sx >= 0 && sy >= 0 && ex < width && ey < height;
    }

    /// <summary>지울 네모 자리가 받은 그림에서 다 불투명한지 (알파 없으면 불투명)</summary>
    private static bool OpaqueBackground(byte[]? alpha, int width, int height, Rect erase, Transform transform)
    {
        if (alpha == null) return true;
        for (int y = erase.Y; y < erase.Y + erase.Height; y++)
            for (int x = erase.X; x < erase.X + erase.Width; x++)
            {
                var (px, py) = TransformedPoint(width, height, x, y, transform);
                if (SampleChannel(alpha, width, height, 1, px, py, 0) < 254.5) return false;
            }
        return true;
    }

    private static bool Inside(int x, int y, Rect r, int padding) =>
        x >= r.X - padding && x < r.X + r.Width + padding && y >= r.Y - padding && y < r.Y + r.Height + padding;

    /// <summary>조각 픽셀 (x, y)가 받은 그림에서 놓일 자리</summary>
    private static (double X, double Y) TransformedPoint(int width, int height, double x, double y, Transform transform)
    {
        double cx = (width - 1) / 2.0, cy = (height - 1) / 2.0;
        double px = (x - cx) * transform.Scale + cx + transform.Dx;
        double py = (y - cy) * transform.Scale + cy + transform.Dy;
        if (transform.Seams != null)
        {
            var (dx, dy) = SeamOffset(transform.Seams, x, y);
            px = Math.Max(0, Math.Min(width - 1, px + dx));
            py = Math.Max(0, Math.Min(height - 1, py + dy));
        }
        return (px, py);
    }

    // ── 둘레 어긋남 (Carrot codexTypesettingSeamRegistration) ──

    /// <summary>격자 마디마다 둘레 표본으로 어긋남을 맞춤 — 움직인 마디가 없으면 null</summary>
    /// <param name="candidate">(x, y, dx, dy) → 받은 그림의 회색 값</param>
    private static Seams? RegisterSeams(Gray source, byte[] permission, byte[]? hidden, Func<int, int, double, double, double> candidate)
    {
        int spacing = Math.Max(24, (int)Math.Ceiling(Math.Sqrt(source.Data.Length / 256.0)));
        int columns = (int)Math.Ceiling((source.Width - 1) / (double)spacing) + 1;
        int rows = (int)Math.Ceiling((source.Height - 1) / (double)spacing) + 1;
        var offsets = new (double Dx, double Dy)?[rows * columns];
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < columns; column++)
                offsets[row * columns + column] = FitSeam(SeamContext(source, permission, hidden, column * spacing, row * spacing), candidate);
        if (!offsets.Any(o => o is { } v && (v.Dx != 0 || v.Dy != 0))) return null;
        return new Seams(spacing, columns, rows, offsets);
    }

    /// <summary>마디 둘레의 성긴 격자 표본 — 뺀 자리·그 곁·모르는 자리는 빼고, 뺀 자리가 하나도 없거나 표본이 모자라면 없음</summary>
    private static List<Sample> SeamContext(Gray source, byte[] permission, byte[]? hidden, int cx, int cy)
    {
        var samples = new List<Sample>();
        int masked = 0, w = source.Width;
        var d = source.Data;
        for (int y = Math.Max(2, cy - 16); y <= Math.Min(source.Height - 3, cy + 16); y += 2)
            for (int x = Math.Max(2, cx - 16); x <= Math.Min(w - 3, cx + 16); x += 2)
            {
                int at = y * w + x;
                if (permission[at] != 0)
                {
                    masked++;
                    continue;
                }
                if (permission[at - 1] != 0 || permission[at + 1] != 0 || permission[at - w] != 0 || permission[at + w] != 0) continue;
                if (hidden != null && hidden[at] != 0) continue;
                double gradient = Math.Abs((double)d[at + 1] - d[at - 1]) + Math.Abs((double)d[at + w] - d[at - w]);
                samples.Add(new Sample(x, y, d[at], 1 + 6 * Math.Min(1, gradient)));
            }
        // 비었거나 다 가린 칸은 어긋남의 근거가 없음
        return masked > 0 && samples.Count >= 48 ? samples : [];
    }

    /// <summary>마디 하나의 어긋남 — 밋밋하면 null, 이미 맞으면 0, 크게 나아지면 찾은 값, 아니면 조금 틀려도 0이나 null</summary>
    private static (double Dx, double Dy)? FitSeam(List<Sample> samples, Func<int, int, double, double, double> candidate)
    {
        (double Dx, double Dy) zero = (0, 0);
        if (samples.Count == 0) return null;
        if (samples.Max(s => s.Value) - samples.Min(s => s.Value) < 0.25) return null;
        double before = SeamError(samples, candidate, zero);
        if (before < 0.005) return zero;
        var best = (Offset: zero, Error: before);
        foreach (double step in new[] { 1, 0.25 }) best = SearchSeam(samples, candidate, best, step);
        return best.Error < before * 0.8 && before - best.Error > 0.003 ? best.Offset : before < 0.015 ? zero : null;
    }

    private static ((double Dx, double Dy) Offset, double Error) SearchSeam(List<Sample> samples, Func<int, int, double, double, double> candidate,
        ((double Dx, double Dy) Offset, double Error) initial, double step)
    {
        var best = initial;
        var center = initial.Offset;
        int radius = step == 1 ? 6 : 3;
        for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
            {
                (double Dx, double Dy) offset = (center.Dx + x * step, center.Dy + y * step);
                if (Math.Sqrt(offset.Dx * offset.Dx + offset.Dy * offset.Dy) > 6) continue;
                double error = SeamError(samples, candidate, offset);
                if (error < best.Error) best = (offset, error);
            }
        return best;
    }

    /// <summary>무게 붙은 평균 오차 + 움직임 벌점 (모호한 곧은 선·되풀이 무늬에서는 덜 움직인 쪽)</summary>
    private static double SeamError(List<Sample> samples, Func<int, int, double, double, double> candidate, (double Dx, double Dy) offset)
    {
        double error = 0, weights = 0;
        foreach (var sample in samples)
        {
            error += sample.Weight * Math.Abs(candidate(sample.X, sample.Y, offset.Dx, offset.Dy) - sample.Value);
            weights += sample.Weight;
        }
        return error / weights + 0.0004 * (offset.Dx * offset.Dx + offset.Dy * offset.Dy);
    }

    /// <summary>(x, y)의 둘레 어긋남 — 둘레 네 마디를 이중 선형으로 섞음 (못 맞춘 마디는 빼고 무게로 나눔)</summary>
    private static (double Dx, double Dy) SeamOffset(Seams warp, double x, double y)
    {
        int column = Math.Min(warp.Columns - 2, Math.Max(0, (int)Math.Floor(x / warp.Spacing)));
        int row = Math.Min(warp.Rows - 2, Math.Max(0, (int)Math.Floor(y / warp.Spacing)));
        double fx = Math.Min(1, Math.Max(0, x / warp.Spacing - column));
        double fy = Math.Min(1, Math.Max(0, y / warp.Spacing - row));
        double dx = 0, dy = 0, weights = 0;
        for (int corner = 0; corner < 4; corner++)
        {
            int right = corner % 2, bottom = corner / 2;
            double weight = (right != 0 ? fx : 1 - fx) * (bottom != 0 ? fy : 1 - fy);
            int at = (row + bottom) * warp.Columns + column + right;
            if (at < 0 || at >= warp.Offsets.Length || warp.Offsets[at] is not { } value) continue;
            dx += value.Dx * weight;
            dy += value.Dy * weight;
            weights += weight;
        }
        return (dx / Math.Max(0.25, weights), dy / Math.Max(0.25, weights));
    }

    // ── 픽셀 뽑기 (Carrot codexTypesettingPixelSampling) ──

    /// <summary>BGR → 회색 (BT.709 무게, 0~1)</summary>
    private static Gray Grayscale(Mat bgr)
    {
        var raw = Bytes(bgr);
        var data = new float[bgr.Width * bgr.Height];
        for (int i = 0; i < data.Length; i++)
        {
            int from = i * 3;
            data[i] = (float)((raw[from + 2] * 0.2126 + raw[from + 1] * 0.7152 + raw[from] * 0.0722) / 255);
        }
        return new Gray(bgr.Width, bgr.Height, data);
    }

    /// <summary>안쪽 픽셀만 이웃과 섞어 흐림 (가운데일수록 무게가 큼, 가장자리는 그대로)</summary>
    private static Gray Smooth(Gray image)
    {
        var data = (float[])image.Data.Clone();
        int w = image.Width;
        for (int y = 1; y < image.Height - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int at = y * w + x;
                double value = 0;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        value += (double)image.Data[at + dy * w + dx] * (dx == 0 ? 2 : 1) * (dy == 0 ? 2 : 1);
                data[at] = (float)(value / 16);
            }
        return image with { Data = data };
    }

    /// <summary>회색 값을 이중 선형으로 뽑음 — 그림 밖은 가운데 회색</summary>
    private static double SampleGray(Gray image, double x, double y)
    {
        if (x < 0 || y < 0 || x > image.Width - 1 || y > image.Height - 1) return 0.5;
        int left = (int)Math.Floor(x), top = (int)Math.Floor(y);
        int right = Math.Min(left + 1, image.Width - 1), bottom = Math.Min(top + 1, image.Height - 1);
        double fx = x - left, fy = y - top;
        var d = image.Data;
        int w = image.Width;
        return (d[top * w + left] * (1 - fx) + d[top * w + right] * fx) * (1 - fy) + (d[bottom * w + left] * (1 - fx) + d[bottom * w + right] * fx) * fy;
    }

    /// <summary>채널 값을 이중 선형으로 뽑음 — 그림 밖은 가장자리로 붙임</summary>
    /// <param name="channels">픽셀당 채널 수</param>
    private static double SampleChannel(byte[] data, int width, int height, int channels, double x, double y, int channel)
    {
        int left = Math.Max(0, Math.Min(width - 1, (int)Math.Floor(x)));
        int top = Math.Max(0, Math.Min(height - 1, (int)Math.Floor(y)));
        int right = Math.Min(left + 1, width - 1), bottom = Math.Min(top + 1, height - 1);
        double fx = Math.Max(0, Math.Min(1, x - left)), fy = Math.Max(0, Math.Min(1, y - top));
        double At(int px, int py) => data[(py * width + px) * channels + channel];
        return (At(left, top) * (1 - fx) + At(right, top) * fx) * (1 - fy) + (At(left, bottom) * (1 - fx) + At(right, bottom) * fx) * fy;
    }

    /// <summary>JS Math.round — 반은 +쪽으로</summary>
    internal static double JsRound(double v)
    {
        double floor = Math.Floor(v);
        return v - floor >= 0.5 ? floor + 1 : floor;
    }

    /// <summary>그림의 픽셀 바이트 (줄 사이 틈 없이)</summary>
    internal static byte[] Bytes(Mat m)
    {
        using var copy = m.IsContinuous() ? null : m.Clone();
        var flat = copy ?? m;
        var raw = new byte[flat.Total() * flat.ElemSize()];
        Marshal.Copy(flat.Data, raw, 0, raw.Length);
        return raw;
    }
}
