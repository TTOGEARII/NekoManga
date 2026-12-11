using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>손질 탭의 채우기 방식</summary>
public enum FillMethod
{
    /// <summary>무늬 잇기를 먼저 하고 못 메운 자리만 LaMa</summary>
    Auto,
    /// <summary>무늬 잇기만, 못 메운 자리는 그대로 둠</summary>
    Texture,
    /// <summary>전부 LaMa</summary>
    Lama,
}

/// <summary>채우기의 결과</summary>
/// <param name="TexturePx">무늬 잇기로 메운 픽셀</param>
/// <param name="LamaPx">LaMa로 메운 픽셀</param>
/// <param name="LeftPx">못 메워 그대로 둔 픽셀</param>
public readonly record struct FillOutcome(int TexturePx, int LamaPx, int LeftPx);

/// <summary>고른 자리를 둘레 그림에 맞춰 메움 (손질 탭 채우기)</summary>
/// <remarks>평평한 둘레는 그 색, 무늬는 <see cref="TextureFill"/>, 나머지는 LaMa. 고른 자리 밖은 안 바뀜</remarks>
internal static class RegionFill
{
    /// <summary>그림의 고른 자리를 메움 (제자리)</summary>
    /// <param name="img">쪽 그림 (BGR, 직접 고침)</param>
    /// <param name="hole">메울 자리 (8U, img와 같은 크기)</param>
    /// <param name="lama">LaMa 함수. null이면 그 자리는 못 메움</param>
    /// <returns>방식별 메운 픽셀 수·못 메운 픽셀 수</returns>
    /// <exception cref="ArgumentException">그림·마스크의 꼴이 안 맞음</exception>
    internal static FillOutcome Fill(Mat img, Mat hole, FillMethod method, Action<Mat, Mat>? lama, CancellationToken ct = default)
    {
        if (img.Type() != MatType.CV_8UC3 || hole.Type() != MatType.CV_8UC1 || img.Size() != hole.Size())
            throw new ArgumentException("img must be BGR and hole an 8-bit mask of the same size");   // loc:none
        using var want = new Mat();
        Cv2.Threshold(hole, want, 0, 255, ThresholdTypes.Binary);
        int total = Cv2.CountNonZero(want);
        if (total == 0) return default;

        using var work = img.Clone();
        using var lamaMask = new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.All(0));
        if (method == FillMethod.Lama) want.CopyTo(lamaMask);
        else
        {
            // 덩어리마다 무늬를 이음, 못 이은 곳은 lamaMask로 감
            var groups = TextureFill.Groups(want);
            try { EmbeddedTranslator.FillTextures(work, [.. groups.Select(g => (g.Window, g.Hole))], want, lamaMask, ct); }
            finally { foreach (var (_, own) in groups) own.Dispose(); }
        }
        int handed = Cv2.CountNonZero(lamaMask), lamaPx = 0, left = 0;
        if (handed > 0)
        {
            ct.ThrowIfCancellationRequested();
            // 무늬 잇기만 고르면 LaMa로 안 넘김
            if (lama != null && method != FillMethod.Texture) { lama(work, lamaMask); lamaPx = handed; }
            else left = handed;
        }
        // 메운 자리만 그림에 옮김
        if (left > 0) want.SetTo(Scalar.All(0), lamaMask);
        work.CopyTo(img, want);
        return new FillOutcome(total - handed, lamaPx, left);
    }
}
