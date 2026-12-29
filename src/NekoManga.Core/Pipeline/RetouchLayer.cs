using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>손질 붓의 꼴</summary>
/// <param name="Radius">반지름 (px, 1 이상)</param>
/// <param name="Hardness">단단함 (0~1, 1이면 가장자리까지 꽉 참)</param>
/// <param name="Opacity">불투명도 (0~1)</param>
public readonly record struct RetouchBrush(int Radius, double Hardness, double Opacity);

/// <summary>손질 레이어: base 위에 얹는 BGRA 그림·얹은 결과(View)·되돌리기 기록</summary>
/// <remarks>손질 탭의 모든 도구가 여기에 얹음, base는 안 고침.
/// 한 획 안에선 알파 최댓값만 써서 겹쳐 칠해도 안 쌓임</remarks>
public sealed class RetouchLayer : IDisposable
{
    /// <summary>되돌릴 수 있는 걸음 수의 상한</summary>
    public const int MaxSteps = 50;
    /// <summary>되돌리기 기록의 바이트 상한 (넘으면 오래된 것부터 버림)</summary>
    public const long MaxUndoBytes = 256L << 20;

    private enum Kind { None, Brush, Clone, Restore }

    private readonly Mat _base;   // 빌린 것 (해제 안 함)
    private readonly Mat? _plain; // 효과음 패치 없는 바탕 (빌린 것, 없으면 Measure = View)
    private readonly int _w, _h;
    private readonly List<(Rect At, Mat Before, object? Tag)> _undo = [], _redo = [];
    private long _historyBytes;

    // 긋는 중인 획
    private Kind _kind;
    private RetouchBrush _brush;
    private byte[] _dab = [];
    private int _opacity;         // 0~255
    private Vec3b _color;
    private Point _delta;
    private Mat? _start;          // 획을 시작할 때의 View (복제 원본·미리보기 바탕)
    private Mat? _source;         // 되살리기의 원고 (빌린 것)
    private Mat? _keep;           // 안 칠할 자리 (빌린 것)
    private Mat? _alpha;          // 이 획의 알파 (찍힌 자국의 최댓값)
    private Point? _last;
    private Rect _strokeBox;

    /// <summary>base에 레이어를 얹은 그림 (BGR, 획 중엔 미리보기)</summary>
    public Mat View { get; }
    /// <summary>패치 없는 바탕에 레이어를 얹은 그림 (식자의 풍선 재기용, 획 중엔 안 바뀜), 바탕이 하나면 View와 같은 Mat</summary>
    public Mat Measure { get; }
    /// <summary>손질 레이어 (BGRA, base와 같은 크기)</summary>
    public Mat Layer { get; }
    /// <summary>획을 긋는 중인지</summary>
    public bool InStroke => _kind != Kind.None;
    /// <summary>되돌릴 걸음이 있는지</summary>
    public bool CanUndo => _undo.Count > 0;
    /// <summary>다시 실행할 걸음이 있는지</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>레이어에 칠한 것이 없는지 (알파가 전부 0)</summary>
    public bool IsEmpty
    {
        get
        {
            using var a = new Mat();
            Cv2.ExtractChannel(Layer, a, 3);
            return Cv2.CountNonZero(a) == 0;
        }
    }

    /// <summary>base 위의 손질 레이어를 만듦</summary>
    /// <param name="baseImg">식자 전 원고 (BGR, 빌림 — 이 객체보다 오래 살아야 함)</param>
    /// <param name="layer">레이어 (BGRA, 넘겨받음), null이면 빈 레이어</param>
    /// <param name="plain">효과음 패치를 얹기 전 바탕 (BGR, base 크기, 빌림), null이면 Measure가 View와 같음</param>
    /// <exception cref="ArgumentException">크기·채널이 안 맞음</exception>
    public RetouchLayer(Mat baseImg, Mat? layer = null, Mat? plain = null)
    {
        if (baseImg.Empty() || baseImg.Type() != MatType.CV_8UC3) throw new ArgumentException("base must be 8-bit BGR", nameof(baseImg));   // loc:none
        if (layer != null && (layer.Type() != MatType.CV_8UC4 || layer.Size() != baseImg.Size()))
            throw new ArgumentException("layer must be BGRA of the base size", nameof(layer));   // loc:none
        if (plain != null && (plain.Type() != MatType.CV_8UC3 || plain.Size() != baseImg.Size()))
            throw new ArgumentException("plain must be 8-bit BGR of the base size", nameof(plain));   // loc:none
        _base = baseImg;
        _plain = plain;
        (_w, _h) = (baseImg.Width, baseImg.Height);
        Layer = layer ?? new Mat(_h, _w, MatType.CV_8UC4, Scalar.All(0));
        View = baseImg.Clone();
        if (layer != null) Composite(View, Layer);
        // 패치 없는 바탕이 따로 있으면 재는 그림도 따로 듦
        Measure = View;
        if (plain == null) return;
        Measure = plain.Clone();
        if (layer != null) Composite(Measure, Layer);
    }

    /// <summary>HasColor의 색 채널 차 하한·색 픽셀 몫 하한·줄여 볼 긴 변(px)</summary>
    private const int ColorChroma = 24, ColorProbeSide = 256;
    private const double ColorShare = 0.02;

    /// <summary>그림에 색이 있는지 (흑백·컬러 가림)</summary>
    /// <param name="bgr">그림 (BGR)</param>
    /// <returns>색 픽셀이 ColorShare를 넘으면 true</returns>
    /// <exception cref="ArgumentException">BGR 그림이 아님</exception>
    public static bool HasColor(Mat bgr)
    {
        if (bgr.Empty()) return false;
        if (bgr.Type() != MatType.CV_8UC3) throw new ArgumentException("image must be BGR");   // loc:none
        // 큰 쪽은 줄여서 봄
        double scale = (double)ColorProbeSide / Math.Max(bgr.Width, bgr.Height);
        using var small = new Mat();
        if (scale < 1) Cv2.Resize(bgr, small, default, scale, scale, InterpolationFlags.Area);
        else bgr.CopyTo(small);
        var ch = Cv2.Split(small);
        try
        {
            // 픽셀마다 가장 큰 채널 − 가장 작은 채널
            using var hi = new Mat();
            using var lo = new Mat();
            using var chroma = new Mat();
            using var vivid = new Mat();
            Cv2.Max(ch[0], ch[1], hi);
            Cv2.Max(hi, ch[2], hi);
            Cv2.Min(ch[0], ch[1], lo);
            Cv2.Min(lo, ch[2], lo);
            Cv2.Subtract(hi, lo, chroma);
            Cv2.Threshold(chroma, vivid, ColorChroma, 255, ThresholdTypes.Binary);
            return Cv2.CountNonZero(vivid) > ColorShare * small.Rows * small.Cols;
        }
        finally { foreach (var c in ch) c.Dispose(); }
    }

    /// <summary>base에 레이어를 얹음 (제자리)</summary>
    /// <param name="baseBgr">바탕 (BGR, 직접 고침)</param>
    /// <param name="layerBgra">레이어 (BGRA, 같은 크기)</param>
    /// <exception cref="ArgumentException">크기·채널이 안 맞음</exception>
    public static void Composite(Mat baseBgr, Mat layerBgra)
    {
        if (baseBgr.Type() != MatType.CV_8UC3 || layerBgra.Type() != MatType.CV_8UC4 || baseBgr.Size() != layerBgra.Size())
            throw new ArgumentException("base (BGR) and layer (BGRA) must have the same size");   // loc:none
        Composite(baseBgr, layerBgra, new Rect(0, 0, baseBgr.Width, baseBgr.Height));
    }

    /// <summary>그림의 한 자리에 레이어를 얹음</summary>
    private static unsafe void Composite(Mat target, Mat layer, Rect at)
    {
        for (int y = at.Y; y < at.Bottom; y++)
        {
            byte* t = (byte*)target.Ptr(y).ToPointer() + at.X * 3, l = (byte*)layer.Ptr(y).ToPointer() + at.X * 4;
            for (int x = 0; x < at.Width; x++, t += 3, l += 4)
            {
                int a = l[3];
                if (a == 0) continue;
                if (a == 255) { t[0] = l[0]; t[1] = l[1]; t[2] = l[2]; continue; }
                t[0] = Mix(t[0], l[0], a); t[1] = Mix(t[1], l[1], a); t[2] = Mix(t[2], l[2], a);
            }
        }
    }

    /// <summary>조각(x, y, w×h)이 그림(width×height) 안에 다 드는지 (덧셈이 넘치지 않게 뺄셈으로 견줌)</summary>
    internal static bool Inside(int x, int y, int w, int h, int width, int height) =>
        x >= 0 && y >= 0 && w >= 0 && h >= 0 && w <= width && h <= height && x <= width - w && y <= height - h;

    /// <summary>작은 BGRA 조각을 그림의 그 자리에 얹음 (Composite와 같은 섞기)</summary>
    /// <param name="targetBgr">얹을 그림 (BGR, 직접 고침)</param>
    /// <param name="pieceBgra">조각 (BGRA)</param>
    /// <param name="at">조각의 왼쪽 위 (그림 좌표)</param>
    /// <exception cref="ArgumentException">채널이 틀리거나 조각이 그림 밖으로 나감</exception>
    internal static unsafe void CompositeAt(Mat targetBgr, Mat pieceBgra, Point at)
    {
        if (targetBgr.Type() != MatType.CV_8UC3 || pieceBgra.Type() != MatType.CV_8UC4
            || !Inside(at.X, at.Y, pieceBgra.Width, pieceBgra.Height, targetBgr.Width, targetBgr.Height))
            throw new ArgumentException("piece (BGRA) must lie inside the target (BGR)");   // loc:none
        int pw = pieceBgra.Width, ph = pieceBgra.Height;
        for (int y = 0; y < ph; y++)
        {
            byte* t = (byte*)targetBgr.Ptr(at.Y + y).ToPointer() + at.X * 3, l = (byte*)pieceBgra.Ptr(y).ToPointer();
            for (int x = 0; x < pw; x++, t += 3, l += 4)
            {
                int a = l[3];
                if (a == 0) continue;
                if (a == 255) { t[0] = l[0]; t[1] = l[1]; t[2] = l[2]; continue; }
                t[0] = Mix(t[0], l[0], a); t[1] = Mix(t[1], l[1], a); t[2] = Mix(t[2], l[2], a);
            }
        }
    }

    /// <summary>아래 색 위에 위 색을 알파만큼 섞음</summary>
    /// <param name="a">위 색의 알파 (0~255)</param>
    private static byte Mix(int under, int over, int a) => (byte)((over * a + under * (255 - a) + 127) / 255);

    /// <summary>붓 자국 하나의 알파를 만듦 (단단함×반지름까지 꽉 참)</summary>
    /// <param name="radius">반지름 (px)</param>
    /// <param name="hardness">단단함 (0~1)</param>
    /// <returns>(2r+1)×(2r+1) 알파 (줄 차례)</returns>
    internal static byte[] Dab(int radius, double hardness)
    {
        int r = Math.Max(1, radius), n = 2 * r + 1;
        double core = Math.Clamp(hardness, 0, 1) * r, edge = r + 0.5;
        var dab = new byte[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                double d = Math.Sqrt((x - r) * (x - r) + (y - r) * (y - r));
                double v;
                if (d <= core) v = 1;
                else if (d >= edge) v = 0;
                else { double t = (d - core) / (edge - core); v = 1 - t * t * (3 - 2 * t); }   // 부드럽게 줄어듦
                dab[y * n + x] = (byte)Math.Round(v * 255);
            }
        return dab;
    }

    /// <summary>고른 색으로 칠하는 획을 시작함</summary>
    /// <param name="bgr">칠할 색 (BGR)</param>
    public void BeginBrush(RetouchBrush brush, Scalar bgr)
    {
        Begin(Kind.Brush, brush);
        _color = new Vec3b((byte)Math.Clamp(bgr.Val0, 0, 255), (byte)Math.Clamp(bgr.Val1, 0, 255), (byte)Math.Clamp(bgr.Val2, 0, 255));
    }

    /// <summary>복제 도장 획을 시작함 (시작 때 그림의 자리+delta 색)</summary>
    /// <param name="delta">원본 자리 − 칠하는 자리</param>
    public void BeginClone(RetouchBrush brush, Point delta)
    {
        Begin(Kind.Clone, brush);
        _delta = delta;
    }

    /// <summary>원본 되살리기 획을 시작함 (원고 픽셀을 얹음)</summary>
    /// <param name="original">원고 (BGR, 획 끝까지 살아 있어야 함)</param>
    /// <param name="keep">안 칠할 자리 (8U), 없으면 null</param>
    /// <exception cref="ArgumentException">크기·채널이 base와 안 맞음</exception>
    public void BeginRestore(RetouchBrush brush, Mat original, Mat? keep = null)
    {
        if (original.Type() != MatType.CV_8UC3 || original.Width != _w || original.Height != _h) throw new ArgumentException("original must be BGR of the base size", nameof(original));   // loc:none
        if (keep != null && (keep.Type() != MatType.CV_8UC1 || keep.Width != _w || keep.Height != _h)) throw new ArgumentException("keep must be 8-bit of the base size", nameof(keep));   // loc:none
        Begin(Kind.Restore, brush);
        (_source, _keep) = (original, keep);
    }

    /// <summary>획을 시작함 (앞 획이 안 끝났으면 먼저 끝냄)</summary>
    private void Begin(Kind kind, RetouchBrush brush)
    {
        if (InStroke) EndStroke();
        _brush = brush with { Radius = Math.Max(1, brush.Radius) };
        _opacity = (int)Math.Round(Math.Clamp(brush.Opacity, 0, 1) * 255);
        _dab = Dab(_brush.Radius, _brush.Hardness);
        _start = View.Clone();
        _alpha ??= new Mat(_h, _w, MatType.CV_8UC1, Scalar.All(0));
        (_kind, _last, _strokeBox, _source, _keep) = (kind, null, default, null, null);
    }

    /// <summary>획을 그 점까지 이음 (첫 부름은 점 하나)</summary>
    /// <param name="p">그림 좌표 (그림 밖이어도 됨)</param>
    /// <returns>바뀐 자리, 없으면 빈 Rect</returns>
    public Rect StrokeTo(Point p)
    {
        if (!InStroke) return default;
        var changed = default(Rect);
        if (_last is not { } from) changed = Stamp(p);
        else
        {
            // 앞 점에서 간격마다 찍음 (끝점은 늘 찍힘)
            double dx = p.X - from.X, dy = p.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
            int steps = (int)Math.Ceiling(length / Math.Max(1, _brush.Radius / 4.0));
            for (int k = 1; k <= steps; k++)
                changed = Union(changed, Stamp(new Point((int)Math.Round(from.X + dx * k / steps), (int)Math.Round(from.Y + dy * k / steps))));
        }
        _last = p;
        if (changed.Width == 0) return default;
        Preview(changed);
        _strokeBox = Union(_strokeBox, changed);
        return changed;
    }

    /// <summary>붓 자국 하나를 이 획의 알파에 찍음 (최댓값)</summary>
    /// <returns>알파가 오른 자리, 없으면 빈 Rect</returns>
    private unsafe Rect Stamp(Point center)
    {
        int r = _brush.Radius, n = 2 * r + 1;
        var at = new Rect(center.X - r, center.Y - r, n, n) & new Rect(0, 0, _w, _h);
        if (at.Width <= 0 || at.Height <= 0) return default;
        int x1 = int.MaxValue, y1 = int.MaxValue, x2 = -1, y2 = -1;
        for (int y = at.Y; y < at.Bottom; y++)
        {
            byte* a = (byte*)_alpha!.Ptr(y).ToPointer() + at.X;
            byte* keep = _keep == null ? null : (byte*)_keep.Ptr(y).ToPointer() + at.X;
            int row = (y - (center.Y - r)) * n + (at.X - (center.X - r));
            for (int x = 0; x < at.Width; x++)
            {
                byte v = _dab[row + x];
                if (v <= a[x]) continue;
                if (keep != null && keep[x] != 0) continue;   // 안 칠할 자리
                if (_kind == Kind.Clone)
                {
                    // 원본 자리가 그림 밖이면 가져올 것이 없음
                    int sx = at.X + x + _delta.X, sy = y + _delta.Y;
                    if (sx < 0 || sy < 0 || sx >= _w || sy >= _h) continue;
                }
                a[x] = v;
                if (at.X + x < x1) x1 = at.X + x;
                if (at.X + x > x2) x2 = at.X + x;
                if (y < y1) y1 = y;
                if (y > y2) y2 = y;
            }
        }
        return x2 < 0 ? default : new Rect(x1, y1, x2 - x1 + 1, y2 - y1 + 1);
    }

    /// <summary>긋는 중인 획을 View에 미리 그림</summary>
    private unsafe void Preview(Rect at)
    {
        for (int y = at.Y; y < at.Bottom; y++)
        {
            byte* a = (byte*)_alpha!.Ptr(y).ToPointer() + at.X;
            byte* v = (byte*)View.Ptr(y).ToPointer() + at.X * 3, s = (byte*)_start!.Ptr(y).ToPointer() + at.X * 3;
            for (int x = 0; x < at.Width; x++, v += 3, s += 3)
            {
                int sa = (a[x] * _opacity + 127) / 255;
                if (sa == 0) continue;
                Color(at.X + x, y, out byte b, out byte g, out byte r);
                v[0] = Mix(s[0], b, sa); v[1] = Mix(s[1], g, sa); v[2] = Mix(s[2], r, sa);
            }
        }
    }

    /// <summary>이 획이 그 자리에 얹을 색</summary>
    private unsafe void Color(int x, int y, out byte b, out byte g, out byte r)
    {
        byte* from;
        switch (_kind)
        {
            case Kind.Clone: from = (byte*)_start!.Ptr(y + _delta.Y).ToPointer() + (x + _delta.X) * 3; break;
            case Kind.Restore: from = (byte*)_source!.Ptr(y).ToPointer() + x * 3; break;
            default: (b, g, r) = (_color.Item0, _color.Item1, _color.Item2); return;
        }
        (b, g, r) = (from[0], from[1], from[2]);
    }

    /// <summary>획을 끝냄: 레이어에 얹고 한 걸음으로 기록함</summary>
    /// <returns>바뀐 자리, 칠한 것이 없으면 빈 Rect</returns>
    public unsafe Rect EndStroke()
    {
        if (!InStroke) return default;
        var box = _strokeBox;
        try
        {
            if (box.Width == 0 || _opacity == 0)
            {
                if (box.Width > 0) Recompose(box);   // 불투명도 0이면 미리보기만 되돌림
                return default;
            }
            PushUndo(box);
            for (int y = box.Y; y < box.Bottom; y++)
            {
                byte* a = (byte*)_alpha!.Ptr(y).ToPointer() + box.X, l = (byte*)Layer.Ptr(y).ToPointer() + box.X * 4;
                for (int x = 0; x < box.Width; x++, l += 4)
                {
                    int sa = (a[x] * _opacity + 127) / 255;
                    if (sa == 0) continue;
                    Color(box.X + x, y, out byte b, out byte g, out byte r);
                    Over(l, b, g, r, sa);
                }
            }
            Recompose(box);
            return box;
        }
        finally
        {
            if (box.Width > 0) { using var used = new Mat(_alpha!, box); used.SetTo(Scalar.All(0)); }
            _start?.Dispose();
            (_kind, _start, _source, _keep, _last, _strokeBox) = (Kind.None, null, null, null, null, default);
        }
    }

    /// <summary>레이어 픽셀 위에 색을 알파만큼 얹음 (비프리멀티 over)</summary>
    /// <param name="layer">레이어 픽셀 (BGRA, 직접 고침)</param>
    /// <param name="sa">얹을 색의 알파 (1~255)</param>
    private static unsafe void Over(byte* layer, byte b, byte g, byte r, int sa)
    {
        int la = layer[3];
        if (sa == 255 || la == 0)
        {
            // 아래가 비었거나 위가 꽉 차면 위 색 그대로
            layer[0] = b; layer[1] = g; layer[2] = r; layer[3] = (byte)sa;
            return;
        }
        int under = (la * (255 - sa) + 127) / 255, outA = sa + under;   // 아래 겹이 비치는 몫
        layer[0] = (byte)((b * sa + layer[0] * under + outA / 2) / outA);
        layer[1] = (byte)((g * sa + layer[1] * under + outA / 2) / outA);
        layer[2] = (byte)((r * sa + layer[2] * under + outA / 2) / outA);
        layer[3] = (byte)outA;
    }

    /// <summary>채우기 결과 조각을 레이어에 얹음 (한 걸음)</summary>
    /// <param name="patchBgr">얹을 그림 (BGR, at 크기)</param>
    /// <param name="alpha">얹을 알파 (8U, at 크기)</param>
    /// <param name="at">얹을 자리 (그림 안)</param>
    /// <param name="tag">걸음에 달아 둘 것 (<see cref="Moved"/>)</param>
    /// <returns>바뀐 자리, 알파가 전부 0이면 빈 Rect</returns>
    /// <exception cref="ArgumentException">크기·채널이 안 맞거나 자리가 그림 밖</exception>
    public unsafe Rect ApplyPatch(Mat patchBgr, Mat alpha, Rect at, object? tag = null)
    {
        if (patchBgr.Type() != MatType.CV_8UC3 || alpha.Type() != MatType.CV_8UC1 || patchBgr.Size() != at.Size || alpha.Size() != at.Size
            || at.X < 0 || at.Y < 0 || at.Right > _w || at.Bottom > _h || at.Width <= 0 || at.Height <= 0)
            throw new ArgumentException("patch (BGR) and alpha (8-bit) must match a rect inside the image");   // loc:none
        if (InStroke) EndStroke();
        if (Cv2.CountNonZero(alpha) == 0) return default;
        PushUndo(at, tag);
        for (int y = 0; y < at.Height; y++)
        {
            byte* a = (byte*)alpha.Ptr(y).ToPointer(), c = (byte*)patchBgr.Ptr(y).ToPointer(), l = (byte*)Layer.Ptr(at.Y + y).ToPointer() + at.X * 4;
            for (int x = 0; x < at.Width; x++, c += 3, l += 4)
                if (a[x] != 0) Over(l, c[0], c[1], c[2], a[x]);
        }
        Recompose(at);
        return at;
    }

    /// <summary>레이어의 그 픽셀들을 비움 (한 걸음) — 밑의 그림이 다시 보임</summary>
    /// <param name="mask">비울 픽셀 (8U, at 크기)</param>
    /// <param name="at">자리 (그림 안)</param>
    /// <returns>바뀐 자리, 이미 비었으면 빈 Rect</returns>
    /// <exception cref="ArgumentException">크기가 안 맞거나 자리가 그림 밖</exception>
    public Rect ClearAt(Mat mask, Rect at, object? tag = null)
    {
        if (mask.Type() != MatType.CV_8UC1 || mask.Size() != at.Size || at.X < 0 || at.Y < 0 || at.Right > _w || at.Bottom > _h || at.Width <= 0 || at.Height <= 0)
            throw new ArgumentException("mask (8-bit) must match a rect inside the image");   // loc:none
        if (InStroke) EndStroke();
        using var part = new Mat(Layer, at);
        using (var painted = part.ExtractChannel(3))
        {
            Cv2.BitwiseAnd(painted, mask, painted);
            if (Cv2.CountNonZero(painted) == 0) return default;
        }
        PushUndo(at, tag);
        part.SetTo(Scalar.All(0), mask);
        Recompose(at);
        return at;
    }

    /// <summary>레이어의 그 자리에서 아직 from인 픽셀만 to로 바꿈 (한 걸음) — 식자 탭의 되돌리기가 함께 바꾼 손질을 되돌릴 때 씀. 그 뒤에 칠한 것은 남음</summary>
    /// <param name="from">그 자리의 앞 조각 (BGRA, at 크기)</param>
    /// <param name="to">바꿔 넣을 조각 (BGRA, at 크기)</param>
    /// <param name="at">자리 (그림 안)</param>
    /// <param name="tag">걸음에 달아 둘 것 (<see cref="Moved"/>)</param>
    /// <returns>바뀐 자리</returns>
    /// <exception cref="ArgumentException">크기·꼴이 안 맞거나 자리가 그림 밖</exception>
    public Rect Swap(Mat from, Mat to, Rect at, object? tag = null)
    {
        if (from.Type() != MatType.CV_8UC4 || from.Size() != at.Size || to.Type() != MatType.CV_8UC4 || to.Size() != at.Size
            || at.X < 0 || at.Y < 0 || at.Right > _w || at.Bottom > _h || at.Width <= 0 || at.Height <= 0)
            throw new ArgumentException("pieces (BGRA) must match a rect inside the image");   // loc:none
        if (InStroke) EndStroke();
        PushUndo(at, tag);
        using (var part = new Mat(Layer, at))
        using (var diff = new Mat())
        using (var same = new Mat())
        {
            Cv2.Absdiff(part, from, diff);
            Cv2.InRange(diff, Scalar.All(0), Scalar.All(0), same);
            to.CopyTo(part, same);
        }
        Recompose(at);
        return at;
    }

    /// <summary>레이어를 비움 (한 걸음)</summary>
    /// <returns>바뀐 자리, 이미 비었으면 빈 Rect</returns>
    public Rect Clear()
    {
        if (InStroke) EndStroke();
        Rect painted;
        using (var a = new Mat())
        {
            Cv2.ExtractChannel(Layer, a, 3);
            using var points = new Mat();
            Cv2.FindNonZero(a, points);
            if (points.Empty()) return default;
            painted = Cv2.BoundingRect(points);
        }
        PushUndo(painted);
        using (var part = new Mat(Layer, painted)) part.SetTo(Scalar.All(0));
        Recompose(painted);
        return painted;
    }

    /// <summary>방금 되돌리거나 다시 한 걸음 — 달려 있던 것·자리·그 앞의 레이어 조각 (빌려 줌: 다음 걸음까지만). 옮긴 것이 없거나 그 뒤에 새로 칠했으면 null</summary>
    public (object? Tag, Rect At, Mat Before)? Moved { get; private set; }

    /// <summary>한 걸음 되돌림</summary>
    /// <returns>바뀐 자리, 되돌릴 것이 없으면 빈 Rect</returns>
    public Rect Undo() => Step(_undo, _redo);

    /// <summary>되돌린 걸음을 다시 함</summary>
    /// <returns>바뀐 자리, 다시 할 것이 없으면 빈 Rect</returns>
    public Rect Redo() => Step(_redo, _undo);

    /// <summary>한쪽 기록의 마지막 조각을 되돌리고 지금 조각을 다른 쪽에 넘김</summary>
    private Rect Step(List<(Rect At, Mat Before, object? Tag)> from, List<(Rect At, Mat Before, object? Tag)> to)
    {
        Moved = null;
        if (InStroke || from.Count == 0) return default;
        var (at, saved, tag) = from[^1];
        from.RemoveAt(from.Count - 1);
        using (var part = new Mat(Layer, at))
        {
            to.Add((at, part.Clone(), tag));
            saved.CopyTo(part);
        }
        Moved = (tag, at, to[^1].Before);
        saved.Dispose();
        Recompose(at);
        return at;
    }

    /// <summary>그 자리 조각을 되돌리기 기록에 쌓음 (다시 실행 기록은 버림)</summary>
    private void PushUndo(Rect at, object? tag = null)
    {
        Moved = null;
        foreach (var (_, patch, _) in _redo) { _historyBytes -= Bytes(patch); patch.Dispose(); }
        _redo.Clear();
        using (var part = new Mat(Layer, at))
        {
            var kept = part.Clone();
            _undo.Add((at, kept, tag));
            _historyBytes += Bytes(kept);
        }
        while (_undo.Count > 1 && (_undo.Count > MaxSteps || _historyBytes > MaxUndoBytes))
        {
            _historyBytes -= Bytes(_undo[0].Before);
            _undo[0].Before.Dispose();
            _undo.RemoveAt(0);
        }
    }

    /// <summary>조각이 쥔 바이트 수</summary>
    private static long Bytes(Mat m) => (long)m.Rows * m.Cols * m.ElemSize();

    /// <summary>View의 그 자리를 base+레이어로 다시 씀 (재는 그림이 따로면 그것도)</summary>
    private void Recompose(Rect at)
    {
        using (var from = new Mat(_base, at))
        using (var to = new Mat(View, at))
            from.CopyTo(to);
        Composite(View, Layer, at);
        if (_plain == null) return;
        using (var from = new Mat(_plain, at))
        using (var to = new Mat(Measure, at))
            from.CopyTo(to);
        Composite(Measure, Layer, at);
    }

    /// <summary>두 자리를 감싸는 자리 (빈 Rect는 없는 셈)</summary>
    private static Rect Union(Rect a, Rect b) => a.Width == 0 ? b : b.Width == 0 ? a : a | b;

    /// <summary>쥔 그림을 놓음 (base는 빌린 것이라 안 놓음)</summary>
    public void Dispose()
    {
        if (!ReferenceEquals(Measure, View)) Measure.Dispose();
        View.Dispose();
        Layer.Dispose();
        _start?.Dispose();
        _alpha?.Dispose();
        foreach (var (_, patch, _) in _undo) patch.Dispose();
        foreach (var (_, patch, _) in _redo) patch.Dispose();
        _undo.Clear(); _redo.Clear();
    }
}
