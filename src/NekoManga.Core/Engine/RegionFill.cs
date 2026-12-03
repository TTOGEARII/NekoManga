using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>손질 탭의 채우기 방식</summary>
public enum FillMethod
{
    /// <summary>무늬 잇기를 먼저 하고 못 메운 자리만 LaMa</summary>
    Auto,
    /// <summary>무늬 잇기만 (못 메운 자리는 그대로 두고 알림)</summary>
    Texture,
    /// <summary>전부 LaMa</summary>
    Lama,
}

/// <summary>채우기의 결과</summary>
/// <param name="TexturePx">무늬 잇기(평평한 둘레는 그 색)로 메운 픽셀</param>
/// <param name="LamaPx">LaMa로 메운 픽셀</param>
/// <param name="LeftPx">못 메워 그대로 둔 픽셀</param>
public readonly record struct FillOutcome(int TexturePx, int LamaPx, int LeftPx);

/// <summary>사용자가 고른 자리를 둘레의 그림에 맞춰 메움 (결과 창 손질 탭의 내용 인식 채우기)</summary>
/// <remarks>자동 글자 지우기와 같은 부품을 씀: 둘레가 평평하면 그 색·무늬면 옮겨 잇기(<see cref="TextureFill"/>), 못 메운 자리는 LaMa.
/// 메우는 자리는 고른 자리 그대로 (자동 지우기의 흰 테 더하기 같은 넓히기는 안 함). 사본에서 메우고 고른 자리만 옮겨서 그 밖은 한 픽셀도 안 바뀜</remarks>
internal static class RegionFill
{
    /// <summary>그림의 고른 자리를 메움 (제자리)</summary>
    /// <param name="img">쪽 그림 (BGR, 직접 고침)</param>
    /// <param name="hole">고른 자리 (8U, 0이 아닌 곳 = 메울 자리, img와 같은 크기)</param>
    /// <param name="lama">LaMa로 메우는 함수 (그림, 마스크). null이면 LaMa로 넘어간 자리는 못 메움</param>
    /// <returns>방식별로 메운 픽셀 수와 못 메운 픽셀 수</returns>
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
            // 떨어진 덩어리마다 제 창에서 무늬를 이음 (못 이은 덩어리는 lamaMask로 넘어옴)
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
        // 메운 자리만 그림에 옮김 (못 메운 자리는 그대로)
        if (left > 0) want.SetTo(Scalar.All(0), lamaMask);
        work.CopyTo(img, want);
        return new FillOutcome(total - handed, lamaPx, left);
    }
}
