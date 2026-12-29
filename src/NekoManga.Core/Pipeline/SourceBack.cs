using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>글 하나의 원문을 되살릴 자리 — 글자를 지우며 바뀐 픽셀 가운데 그 글의 것</summary>
/// <remarks>되살린 그림은 손질 레이어에 얹음 (식자 전 원고 파일은 안 고침)</remarks>
public sealed class SourceBack : IDisposable
{
    /// <summary>글 상자 둘레에서 같이 되살릴 폭 (px) — 흰 테·채우기의 번짐까지</summary>
    internal const int Around = 24;
    /// <summary>다른 글 상자 둘레에서 비켜 둘 폭 (px)</summary>
    private const int Beside = 4;

    private readonly Mat _mask;

    /// <summary>자리 (그림 px)</summary>
    public Rect At { get; }

    private SourceBack(Rect at, Mat mask) => (At, _mask) = (at, mask);

    /// <summary>되살릴 자리를 구함</summary>
    /// <param name="erased">식자 전 원고 (글을 지운 그림, BGR)</param>
    /// <param name="original">원고 (같은 크기)</param>
    /// <param name="box">되살릴 글의 상자</param>
    /// <param name="others">지운 그대로 둘 다른 글의 상자들</param>
    /// <param name="keep">안 건드릴 자리 (검열 마스크 둘레, 8U 그림 크기), 없으면 null</param>
    /// <returns>자리 (호출자가 해제), 그 둘레에서 지워진 것이 없으면 null (옮겨 놓은 글이면 원문 자리를 모름)</returns>
    /// <exception cref="ArgumentException">두 그림의 크기나 꼴이 다름</exception>
    public static SourceBack? AreaOf(Mat erased, Mat original, Rect box, IReadOnlyList<Rect> others, Mat? keep)
    {
        if (erased.Size() != original.Size() || erased.Type() != MatType.CV_8UC3 || original.Type() != MatType.CV_8UC3)
            throw new ArgumentException("both pictures must be BGR and the same size");   // loc:none
        var around = Grow(box, Around) & new Rect(0, 0, erased.Width, erased.Height);
        if (around.Width <= 0 || around.Height <= 0) return null;
        using var now = new Mat(erased, around);
        using var was = new Mat(original, around);
        using var diff = new Mat();
        using var changed = new Mat();
        Cv2.Absdiff(now, was, diff);
        Cv2.InRange(diff, Scalar.All(0), Scalar.All(0), changed);
        Cv2.BitwiseNot(changed, changed);
        if (keep != null)
            using (var part = new Mat(keep, around)) changed.SetTo(Scalar.Black, part);
        return Own(changed, around, others);
    }

    /// <summary>원고 없이 되살린 원문을 걷을 자리를 구함 (채색한 장·원고를 옮긴 장) — 그 글 둘레에 칠해져 있는 손질 전부</summary>
    /// <param name="layerBgra">손질 레이어 (BGRA)</param>
    /// <param name="box">되살린 글의 상자</param>
    /// <param name="others">그대로 둘 다른 글의 상자들</param>
    /// <returns>자리 (호출자가 해제), 칠해진 것이 없으면 null</returns>
    public static SourceBack? PaintedOf(Mat layerBgra, Rect box, IReadOnlyList<Rect> others)
    {
        var around = Grow(box, Around) & new Rect(0, 0, layerBgra.Width, layerBgra.Height);
        if (around.Width <= 0 || around.Height <= 0) return null;
        using var part = new Mat(layerBgra, around);
        using var alpha = part.ExtractChannel(3);
        using var painted = new Mat();
        Cv2.InRange(alpha, new Scalar(1), new Scalar(255), painted);
        return Own(painted, around, others);
    }

    /// <summary>입력: 글·원본에서 그 그림으로의 배율 / 반환: 글의 상자 (그림 px)</summary>
    public static Rect PlaceOf(TextBlockInfo b, double scaleX, double scaleY) =>
        new((int)Math.Round(b.X1 * scaleX), (int)Math.Round(b.Y1 * scaleY), (int)Math.Round((b.X2 - b.X1) * scaleX), (int)Math.Round((b.Y2 - b.Y1) * scaleY));

    /// <summary>입력: 쪽의 글들·그 가운데 차례·배율 / 반환: 지운 그대로 둘 다른 글의 상자들 (직접 넣은 글과 원문으로 되돌린 글은 아님)</summary>
    public static List<Rect> OthersOf(IReadOnlyList<TextBlockInfo> blocks, int index, double scaleX, double scaleY) =>
        [.. blocks.Where((b, i) => i != index && !b.Added && !b.KeptSource).Select(b => PlaceOf(b, scaleX, scaleY))];

    private static Rect Grow(Rect r, int d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    /// <summary>입력: 둘레의 마스크 (직접 고침)·둘레·다른 글의 상자들 / 반환: 다른 글의 몫을 뺀 자리 (남는 것이 없으면 null)</summary>
    private static SourceBack? Own(Mat mask, Rect around, IReadOnlyList<Rect> others)
    {
        foreach (var o in others)
        {
            var part = Grow(o, Beside) & around;
            if (part.Width > 0 && part.Height > 0) mask.Rectangle(new Rect(part.X - around.X, part.Y - around.Y, part.Width, part.Height), Scalar.Black, -1);
        }
        var at = Cv2.BoundingRect(mask);
        return at.Width == 0 ? null : new SourceBack(new Rect(around.X + at.X, around.Y + at.Y, at.Width, at.Height), new Mat(mask, at).Clone());
    }

    /// <summary>원문을 되살림 (손질 레이어의 한 걸음)</summary>
    /// <param name="tag">걸음에 달아 둘 것 (어느 글의 걸음인지)</param>
    /// <returns>바뀐 자리</returns>
    public Rect Put(RetouchLayer layer, Mat original, object? tag = null)
    {
        using var part = new Mat(original, At);
        return layer.ApplyPatch(part, _mask, At, tag);
    }

    /// <summary>되살린 원문을 다시 걷음 (손질 레이어의 한 걸음)</summary>
    /// <param name="tag">걸음에 달아 둘 것 (어느 글의 걸음인지)</param>
    /// <returns>바뀐 자리, 걷을 것이 없으면 빈 Rect</returns>
    public Rect Take(RetouchLayer layer, object? tag = null) => layer.ClearAt(_mask, At, tag);

    /// <summary>그림 크기의 마스크(8U)나 레이어(BGRA)에서 이 자리를 비움</summary>
    public void Leave(Mat mask)
    {
        using var part = new Mat(mask, At);
        part.SetTo(Scalar.Black, _mask);
    }

    public void Dispose() => _mask.Dispose();
}
