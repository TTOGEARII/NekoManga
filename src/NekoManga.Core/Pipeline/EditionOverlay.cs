using System.Runtime.InteropServices;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>옮길 자리(받는 쪽 글 블록) 하나가 어떻게 됐는지</summary>
internal enum OverlayOutcome
{
    /// <summary>주는 쪽 것으로 바꿈 (글의 획만)</summary>
    Moved,
    /// <summary>주는 쪽 것으로 바꿈 (그림 조각째: 글과 그 바탕)</summary>
    MovedAsPiece,
    /// <summary>블록에 글자 색 먹이 없음</summary>
    NoInk,
    /// <summary>종이 위(흰 바탕·검은 바탕)가 아님: 톤·그림 위의 글</summary>
    NotOnPaper,
    /// <summary>두 판이 같음 (옮길 것이 없음)</summary>
    SameInBoth,
    /// <summary>받을 차이 덩어리가 없음</summary>
    NothingToTake,
    /// <summary>글의 일부만 모임 (반쯤 옮기지 않음)</summary>
    PartOnly,
    /// <summary>둘레에 못 받은 차이가 남음 (반쯤 옮기지 않음)</summary>
    DifferencesLeft,
    /// <summary>주는 쪽에 글이 없음</summary>
    NoDonorInk,
}

/// <summary>옮길 자리 하나의 결과</summary>
/// <param name="Box">받는 쪽 글 블록</param>
/// <param name="Closed">닫힌 풍선으로 봤는지</param>
/// <param name="Piece">그림 조각째 가져올지 본 결과 (획으로 못 옮긴 자리에만, 안 봤으면 null)</param>
/// <param name="Cut">조각에서 도려낸 검열 자국 픽셀 수</param>
/// <param name="Mark">조각을 그만둔 자국의 갈래</param>
/// <param name="Second">검열 감지기로 다시 봤는지</param>
internal sealed record OverlaySite(Rect Box, OverlayOutcome Outcome, bool Closed, PieceCheck? Piece = null, int Cut = 0, PieceMark Mark = PieceMark.None, bool Second = false);

/// <summary>한 쪽의 옮길 자리: 주는 쪽 것으로 바꿀 픽셀 마스크와 자리마다의 결과</summary>
internal sealed class OverlayPlan(Mat copyMask, IReadOnlyList<OverlaySite> sites, Mat? fill = null, Mat? censor = null, Mat? bars = null, bool censorAsked = false, Mat? stray = null) : IDisposable
{
    /// <summary>주는 쪽 것으로 바꿀 픽셀 (CV_8UC1, 0·255)</summary>
    public Mat CopyMask { get; } = copyMask;
    public IReadOnlyList<OverlaySite> Sites { get; } = sites;
    /// <summary>얹은 뒤 둘레 그림으로 메울 픽셀: 도려낸 검열 자리 밑에 남은 받는 쪽 획</summary>
    public Mat Fill { get; } = fill ?? new Mat(copyMask.Size(), MatType.CV_8UC1, Scalar.All(0));
    /// <summary>다시 볼 때 쓴 검열 마스크 (진단용, 안 구했으면 null)</summary>
    public Mat? Censor { get; } = censor;
    /// <summary>검열 감지기에 물었는지 (물었는데 Censor가 null이면 감지기가 없거나 실패함 — 다시 묻지 않음)</summary>
    public bool CensorAsked { get; } = censorAsked;
    /// <summary>막대로 본 자리 (어느 걸음으로도 안 옮김)</summary>
    public Mat Bars { get; } = bars ?? new Mat(copyMask.Size(), MatType.CV_8UC1, Scalar.All(0));
    /// <summary>조각에서 뺀 떠돌이 먹: 번역본의 글·바탕·효과음 자리 밖에서 새로 어두워진 픽셀 (어느 걸음으로도 안 옮김)</summary>
    public Mat Stray { get; } = stray ?? new Mat(copyMask.Size(), MatType.CV_8UC1, Scalar.All(0));
    /// <summary>옮긴 자리 수 (획으로 옮긴 것과 조각째 옮긴 것)</summary>
    public int Moved => Sites.Count(s => s.Outcome is OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece);
    public void Dispose()
    {
        CopyMask.Dispose();
        Fill.Dispose();
        Censor?.Dispose();
        Bars.Dispose();
        Stray.Dispose();
    }
}

/// <summary>번역본의 말풍선 옮기기: 번역본(주는 쪽)의 글 자리만 받는 쪽에 그림째 얹음</summary>
/// <remarks>짝짓기 → 겹쳐 맞추기 → 옮길 자리 → 얹기. 검열 자국이 안 따라오게 받는 쪽 글 자리의 종이 면 안에서만 옮김</remarks>
internal static partial class EditionOverlay
{
    // ── 쪽 짝짓기 ──
    internal const int ThumbW = 64, ThumbH = 90;
    /// <summary>짝으로 보는 닮음의 하한</summary>
    internal const double MatchMin = 0.6;
    /// <summary>컬러 쪽 잣대: 채도·밝기를 넘는 픽셀이 ColorShare 몫 이상</summary>
    private const int ColorSat = 60, ColorVal = 40;
    private const double ColorShare = 0.05;

    // ── 겹쳐 맞추기 ──
    private const double FeatureSide = 1400;
    private const int MinInliers = 40;
    /// <summary>맞춘 뒤 크게 다른 픽셀의 몫 상한 (넘으면 다른 그림)</summary>
    private const double AlignedMax = 0.2;
    /// <summary>특징점이 넉넉히·고루 맞은 쪽: 맞은 점 수, 맞은 점이 든 칸 수(쪽을 3×3으로, 칸마다 SpreadMin개 이상), 그때의 다른 픽셀 몫 상한</summary>
    /// <remarks>칸 몇이 다시 그려진 같은 쪽. 한 칸만 같은 다른 쪽은 맞은 점이 몰려 있음</remarks>
    private const int SureInliers = 150, SureSpread = 5, SpreadMin = 4;
    private const double AlignedMaxSure = 0.3;

    // ── 옮길 자리 ──
    /// <summary>두 판이 다르다고 보는 밝기 차 (1px 흐린 뒤)</summary>
    private const int Tau = 30;
    /// <summary>표지 마크: 아래 귀퉁이 칸 크기(쪽의 몫), 마크 덩어리 넓이 상한(칸의 몫)</summary>
    private const double CoverZoneW = 0.3, CoverZoneH = 0.2, CoverMarkShare = 0.6;
    private const int CoverDiff = 40, CoverMarkNear = 40;
    private const int MinInk = 40, MinBlob = 30;
    /// <summary>종이 위: 먹 둘레 띠(3~10px)의 종이 몫 하한</summary>
    private const double PaperShare = 0.75;
    /// <summary>닫힌 풍선: 종이 면 넓이 상한(블록 상자 배수·쪽의 몫), 면 안 그림 선 몫 상한</summary>
    private const double ClosedBoxes = 12, ClosedPage = 0.15, ClosedStray = 0.02;
    /// <summary>가는 목으로 이어진 풍선: 종이 면을 여는 크기와 되살리는 걸음 (px), 볼 창 = 블록 ± 긴 변 × NeckWindow</summary>
    private const int NeckOpen = 9, NeckRegrow = 4, NeckWindow = 2;
    /// <summary>검은 말풍선: 안쪽에서 이 밝기 이하인 픽셀이 DarkBubbleShare 몫을 넘고(흰 풍선의 검은 테를 메운 안쪽은 흼), 블록의 흰 글 픽셀의 DarkBubbleHold 몫을 품음 (글 마스크는 풍선 밖 흰 테까지 덮기도 함)</summary>
    private const int DarkBubbleBlack = 60;
    private const double DarkBubbleShare = 0.5, DarkBubbleHold = 0.3;
    /// <summary>검은 말풍선 안쪽을 닫는 크기(px) — 풍선 끝에 닿은 흰 획이 낸 틈까지 안쪽으로</summary>
    private const int DarkBubbleClose = 15;
    /// <summary>검은 말풍선 바탕: 두 판의 흰 글·풍선 끝에서 이만큼(px) 떨어진 받는 쪽 검정이 번역본에서도 DarkBubbleDonor 몫 넘게 검어야 함 (모자이크·덧칠이 든 검은 그림을 풍선으로 안 봄)</summary>
    private const int DarkBubbleBody = 3;
    private const double DarkBubbleDonor = 0.9;
    /// <summary>검은 말풍선 밖의 새 흰 글: 블록 글 마스크 안, 풍선에서 NewWhiteAway(px) 넘게 떨어진 자리에서 번역본이 NewWhite 이상이고 받는 쪽보다 NewWhiteGap 넘게 밝은 픽셀</summary>
    private const int NewWhite = 200, NewWhiteGap = 80, NewWhiteAway = 6;
    /// <summary>열린 종이: 받는 쪽 먹 가운데 글 마스크 안의 몫 하한</summary>
    private const double Explained = 0.6;
    /// <summary>열린 종이: 자라는 거리 = 글자 조각 크기 × 이 값</summary>
    private const double Reach = 0.8;
    /// <summary>열린 종이의 막대 꼴: 획 굵기 배수(바닥 BarThickMin)보다 굵거나 글자 조각 배수보다 긴 꽉 찬 띠</summary>
    private const double BarThick = 2.5, BarThickMin = 4, BarLength = 1.5;
    /// <summary>그 자리의 받는 쪽 먹 가운데 모여야 하는 몫</summary>
    private const double OwnCover = 0.9;
    /// <summary>주는 쪽 먹이 받는 쪽 먹의 이만큼은 있어야 옮김</summary>
    private const double Evidence = 0.08;
    /// <summary>남는 자리 획이 이 몫 넘게(OwnCover 미만) 받아졌으면 반쯤 바뀐 것</summary>
    private const double PartLow = 0.1;
    /// <summary>옮기는 자리 상자 둘레 이만큼(px)은 그 자리의 글로 봄</summary>
    private const int OwnMargin = 8;
    /// <summary>블록 없는 글 마스크를 이을 지름(px)과 블록으로 볼 최소 픽셀</summary>
    private const int MissedGap = 31, MissedMin = 300;

    /// <summary>짝짓기용 축소 그림 (회색 64×90, 평균 0·분산 1)</summary>
    /// <param name="page">쪽 그림 (회색·BGR·BGRA)</param>
    /// <returns>행 우선의 값</returns>
    internal static float[] Thumb(Mat page)
    {
        using var gray = ToGray(page);
        using var small = new Mat();
        Cv2.Resize(gray, small, new Size(ThumbW, ThumbH), 0, 0, InterpolationFlags.Area);
        using var f = new Mat();
        small.ConvertTo(f, MatType.CV_32FC1);
        Cv2.GaussianBlur(f, f, new Size(0, 0), 1.0);
        Cv2.MeanStdDev(f, out var mean, out var std);
        var t = new float[ThumbW * ThumbH];
        Marshal.Copy(f.Data, t, 0, t.Length);
        float m = (float)mean.Val0, s = (float)Math.Max(1e-6, std.Val0);
        for (int i = 0; i < t.Length; i++) t[i] = (t[i] - m) / s;
        return t;
    }

    /// <summary>두 축소 그림의 닮음 (상관 계수, 같으면 1)</summary>
    internal static double Likeness(float[] a, float[] b)
    {
        double dot = 0;
        for (int i = 0; i < a.Length; i++) dot += a[i] * (double)b[i];
        return dot / a.Length;
    }


    /// <summary>컬러 쪽인지 (표지 가리기용)</summary>
    /// <param name="page">쪽 그림 (회색이면 늘 false)</param>
    internal static bool IsColorPage(Mat page)
    {
        if (page.Channels() < 3) return false;
        double k = Math.Min(1.0, 256.0 / Math.Max(1, page.Width));
        using var small = new Mat();
        Cv2.Resize(page, small, new Size(), k, k, InterpolationFlags.Area);
        using var bgr = new Mat();
        if (small.Channels() == 4) Cv2.CvtColor(small, bgr, ColorConversionCodes.BGRA2BGR); else small.CopyTo(bgr);
        using var hsv = new Mat();
        Cv2.CvtColor(bgr, hsv, ColorConversionCodes.BGR2HSV);
        using var colored = new Mat();
        Cv2.InRange(hsv, new Scalar(0, ColorSat + 1, ColorVal + 1), new Scalar(180, 255, 255), colored);
        return Cv2.CountNonZero(colored) >= ColorShare * colored.Rows * colored.Cols;
    }


    /// <summary>표지 아래 두 귀퉁이에서 번역본에만 있는 글 든 덩어리(연령 표시 마크 등)를 찾음</summary>
    /// <param name="basePage">받는 쪽 표지</param>
    /// <param name="donorPage">겹쳐 맞춘 번역본 표지 (같은 크기)</param>
    /// <param name="donorText">번역본 표지의 글 마스크 (CV_8UC1)</param>
    /// <returns>메울 자리 (CV_8UC1 255, 호출자가 해제)</returns>
    internal static Mat CoverMarks(Mat basePage, Mat donorPage, Mat donorText)
    {
        var marks = new Mat(basePage.Size(), MatType.CV_8UC1, Scalar.All(0));
        // 크기가 다르면 못 견줌
        if (donorPage.Size() != basePage.Size() || donorText.Size() != basePage.Size()) return marks;
        using var diff = new Mat();
        // 두 판 다 컬러면 채널별 최대 색 차이로 (밝기가 비슷한 색 아이콘도 잡게)
        if (basePage.Channels() == 3 && donorPage.Channels() == 3)
        {
            using var d3 = new Mat();
            Cv2.Absdiff(basePage, donorPage, d3);
            var ch = Cv2.Split(d3);
            Cv2.Max(ch[0], ch[1], diff);
            Cv2.Max(diff, ch[2], diff);
            foreach (var c in ch) c.Dispose();
        }
        else
        {
            using var a = ToGray(basePage);
            using var b = ToGray(donorPage);
            Cv2.Absdiff(a, b, diff);
        }
        Cv2.Threshold(diff, diff, CoverDiff, 255, ThresholdTypes.Binary);
        using (var k = Ellipse(15)) Cv2.MorphologyEx(diff, diff, MorphTypes.Close, k);
        int zw = (int)(basePage.Width * CoverZoneW), zh = (int)(basePage.Height * CoverZoneH);
        foreach (var zone in new[] { new Rect(0, basePage.Height - zh, zw, zh), new Rect(basePage.Width - zw, basePage.Height - zh, zw, zh) })
        {
            using var d = new Mat(diff, zone);
            using var t = new Mat(donorText, zone);
            using var lab = new Mat();
            using var st = new Mat();
            using var ce = new Mat();
            int n = Cv2.ConnectedComponentsWithStats(d, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
            using var slot = new Mat(marks, zone);
            var taken = new bool[n];
            for (int k = 1; k < n; k++)
            {
                // 귀퉁이를 넓게 덮는 차이는 그림이 다른 것
                if (st.At<int>(k, 4) > CoverMarkShare * zone.Width * zone.Height) continue;
                using var comp = new Mat();
                Cv2.InRange(lab, new Scalar(k), new Scalar(k), comp);
                using var withText = new Mat();
                Cv2.BitwiseAnd(comp, t, withText);
                // 번역본 글이 안 든 차이(받는 쪽에만 있는 로고 등)는 둠
                if (Cv2.CountNonZero(withText) < MinBlob) continue;
                Cv2.BitwiseOr(slot, comp, slot);
                taken[k] = true;
            }
            // 마크 곁의 다른 차이 덩어리도 마크의 일부 (테·선·아이콘)
            if (!taken.Any(x => x)) continue;
            using var near = new Mat();
            using (var k2 = Ellipse(2 * CoverMarkNear + 1)) Cv2.Dilate(slot, near, k2);
            for (int k = 1; k < n; k++)
            {
                if (taken[k] || st.At<int>(k, 4) > CoverMarkShare * zone.Width * zone.Height) continue;
                using var comp = new Mat();
                Cv2.InRange(lab, new Scalar(k), new Scalar(k), comp);
                using var touch = new Mat();
                Cv2.BitwiseAnd(comp, near, touch);
                if (Cv2.CountNonZero(touch) > 0) Cv2.BitwiseOr(slot, comp, slot);
            }
        }
        using (var k = Ellipse(9)) Cv2.Dilate(marks, marks, k);
        return marks;
    }

    /// <summary>두 판의 쪽을 차례를 지키며 짝지음</summary>
    /// <remarks>닮음 합이 가장 큰 짝짓기. 한쪽에만 있는 쪽은 건너뜀. 쪽마다 따로 고르면 그림만 같은 엉뚱한 쪽에 맞음</remarks>
    /// <param name="pages">받는 쪽 쪽들의 축소 그림 (쪽의 차례, 못 읽은 쪽은 null)</param>
    /// <param name="donors">주는 쪽 쪽들의 축소 그림 (쪽의 차례, 못 읽은 쪽은 null)</param>
    /// <returns>받는 쪽 쪽마다 주는 쪽의 차례. 짝이 없으면 -1</returns>
    internal static int[] Pair(IReadOnlyList<float[]?> pages, IReadOnlyList<float[]?> donors)
    {
        int n = pages.Count, m = donors.Count;
        var like = new double[n, m];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < m; j++)
                like[i, j] = pages[i] is { } p && donors[j] is { } d ? Likeness(p, d) : -1;
        // best = 앞 i·j쪽으로 얻는 닮음 합 최대, step = 고른 걸음 (2 짝지음·1 받는 쪽 건너뜀·0 주는 쪽 건너뜀)
        var best = new double[n + 1, m + 1];
        var step = new byte[n + 1, m + 1];
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
            {
                double skipPage = best[i - 1, j], skipDonor = best[i, j - 1];
                double take = like[i - 1, j - 1] >= MatchMin ? best[i - 1, j - 1] + like[i - 1, j - 1] : double.MinValue;
                // 같으면 짝짓는 쪽
                if (take >= skipPage && take >= skipDonor) { best[i, j] = take; step[i, j] = 2; }
                else if (skipPage >= skipDonor) { best[i, j] = skipPage; step[i, j] = 1; }
                else best[i, j] = skipDonor;
            }
        var pair = new int[n];
        Array.Fill(pair, -1);
        // 고른 걸음을 거꾸로 따라감
        for (int i = n, j = m; i > 0 && j > 0;)
        {
            if (step[i, j] == 2) { pair[i - 1] = j - 1; i--; j--; }
            else if (step[i, j] == 1) i--;
            else j--;
        }
        return pair;
    }

    /// <summary>파일 이름의 차례: 숫자는 수로 견줌 (2 &lt; 10), 글자는 대소문자 없이</summary>
    internal static readonly IComparer<string> NaturalOrder = Comparer<string>.Create(CompareNatural);

    private static int CompareNatural(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            // 둘 다 숫자면 이어진 숫자를 통째로 수로 견줌
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0');
                var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                int byNumber = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : na.SequenceCompareTo(nb);
                if (byNumber != 0) return byNumber;
            }
            else
            {
                int byLetter = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                if (byLetter != 0) return byLetter;
                i++; j++;
            }
        }
        int rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }

    /// <summary>주는 쪽 그림을 받는 쪽에 겹쳐 맞춤 (크기·여백이 다른 판)</summary>
    /// <param name="basePage">받는 쪽</param>
    /// <param name="donorPage">주는 쪽</param>
    /// <param name="valid">주는 쪽 그림이 있는 자리 (CV_8UC1). 전부 있으면 null</param>
    /// <returns>받는 쪽 크기로 맞춘 주는 쪽 (새 Mat). 못 맞추면 null</returns>
    internal static Mat? Align(Mat basePage, Mat donorPage, out Mat? valid)
    {
        valid = null;
        using var a = ToGray(basePage);
        using var b = ToGray(donorPage);
        bool sameSize = a.Size() == b.Size();
        using var m = Transform(a, b, out int inliers, out int spread);
        if (m == null)
            // 특징점으로 못 맞추면 크기가 같고 거의 같은 그림일 때만 그대로
            return sameSize && Apart(a, b, null) <= AlignedMax ? donorPage.Clone() : null;
        var warped = new Mat();
        Cv2.WarpAffine(donorPage, warped, m, a.Size(), InterpolationFlags.Cubic, BorderTypes.Constant, Scalar.All(255));
        using var full = new Mat(b.Size(), MatType.CV_8UC1, Scalar.All(255));
        var cover = new Mat();
        Cv2.WarpAffine(full, cover, m, a.Size(), InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.All(0));
        using (var k = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5))) Cv2.Erode(cover, cover, k);
        using var wg = ToGray(warped);
        double moved = Apart(a, wg, cover);
        // 크기가 같으면 안 옮긴 것과 견줌 (특징점 오차로 어긋나지 않게)
        if (sameSize && Apart(a, b, null) <= moved)
        {
            warped.Dispose(); cover.Dispose();
            return Apart(a, b, null) <= AlignedMax ? donorPage.Clone() : null;
        }
        // 밝기 틀이 다른 판은 틀을 맞춘 뒤 다시 견줌 (검정이 뜬 판은 먹 면이 전부 차이로 보임)
        if (moved > AlignedMax && ToneCurve(a, wg, cover) is { } tone)
            using (var toned = WithTone(wg, tone)) moved = Apart(a, toned, cover);
        if (moved > (inliers >= SureInliers && spread >= SureSpread ? AlignedMaxSure : AlignedMax))
        {
            warped.Dispose(); cover.Dispose();
            return null;
        }
        valid = cover;
        return warped;
    }

    /// <summary>주는 쪽 → 받는 쪽의 닮음 변환을 특징점으로 구함</summary>
    /// <param name="a">받는 쪽 (회색)</param>
    /// <param name="b">주는 쪽 (회색)</param>
    /// <param name="inliers">맞아떨어진 특징점 수</param>
    /// <param name="spread">맞은 점이 SpreadMin개 이상 든 칸 수 (받는 쪽을 3×3으로 나눔)</param>
    /// <returns>2×3 변환. 못 구하면 null</returns>
    private static Mat? Transform(Mat a, Mat b, out int inliers, out int spread)
    {
        inliers = 0; spread = 0;
        double ka = Math.Min(1.0, FeatureSide / Math.Max(a.Width, a.Height)), kb = Math.Min(1.0, FeatureSide / Math.Max(b.Width, b.Height));
        using var sa = new Mat();
        using var sb = new Mat();
        Cv2.Resize(a, sa, new Size(), ka, ka, InterpolationFlags.Area);
        Cv2.Resize(b, sb, new Size(), kb, kb, InterpolationFlags.Area);
        using var orb = ORB.Create(4000);
        using var da = new Mat();
        using var db = new Mat();
        orb.DetectAndCompute(sa, null, out var pa, da);
        orb.DetectAndCompute(sb, null, out var pb, db);
        if (pa.Length < MinInliers || pb.Length < MinInliers || da.Empty() || db.Empty()) return null;
        using var matcher = new BFMatcher(NormTypes.Hamming, crossCheck: true);
        var matches = matcher.Match(db, da);
        if (matches.Length < MinInliers) return null;
        var from = new Point2f[matches.Length];
        var to = new Point2f[matches.Length];
        for (int i = 0; i < matches.Length; i++)
        {
            var q = pb[matches[i].QueryIdx].Pt; var t = pa[matches[i].TrainIdx].Pt;
            from[i] = new Point2f((float)(q.X / kb), (float)(q.Y / kb));
            to[i] = new Point2f((float)(t.X / ka), (float)(t.Y / ka));
        }
        using var agreed = new Mat();
        var m = Cv2.EstimateAffinePartial2D(InputArray.Create(from), InputArray.Create(to), agreed, RobustEstimationAlgorithms.RANSAC, 2.0, 5000, 0.999, 10);
        if (m == null || m.Empty()) { m?.Dispose(); return null; }
        inliers = Cv2.CountNonZero(agreed);
        // 맞은 점이 적으면 다른 그림 (흰 바탕이 많으면 어긋나도 비슷해 보임)
        if (inliers < MinInliers) { m.Dispose(); return null; }
        var cells = new int[9];
        for (int i = 0; i < to.Length; i++)
        {
            if (agreed.At<byte>(i) == 0) continue;
            int cx = Math.Clamp((int)(to[i].X * 3 / a.Width), 0, 2), cy = Math.Clamp((int)(to[i].Y * 3 / a.Height), 0, 2);
            cells[cy * 3 + cx]++;
        }
        spread = cells.Count(c => c >= SpreadMin);
        return m;
    }

    /// <summary>두 그림이 크게(40 넘게) 다른 픽셀의 몫 (절반 크기로 봄)</summary>
    /// <param name="cover">볼 자리 (null이면 전부)</param>
    /// <returns>다른 픽셀의 몫 (0~1)</returns>
    private static double Apart(Mat a, Mat b, Mat? cover)
    {
        using var sa = new Mat();
        using var sb = new Mat();
        Cv2.Resize(a, sa, new Size(), 0.5, 0.5, InterpolationFlags.Area);
        Cv2.Resize(b, sb, sa.Size(), 0, 0, InterpolationFlags.Area);
        using var d = new Mat();
        Cv2.Absdiff(sa, sb, d);
        Cv2.Threshold(d, d, 40, 255, ThresholdTypes.Binary);
        if (cover == null) return Cv2.CountNonZero(d) / (double)Math.Max(1, d.Rows * d.Cols);
        using var sc = new Mat();
        Cv2.Resize(cover, sc, sa.Size(), 0, 0, InterpolationFlags.Nearest);
        Cv2.BitwiseAnd(d, sc, d);
        return Cv2.CountNonZero(d) / (double)Math.Max(1, Cv2.CountNonZero(sc));
    }

    /// <summary>회색 그림으로 (이미 회색이면 사본)</summary>
    private static Mat ToGray(Mat img)
    {
        if (img.Channels() == 1) return img.Clone();
        var g = new Mat();
        Cv2.CvtColor(img, g, img.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        return g;
    }

    /// <summary>바탕 하나(흰 종이의 검은 글 · 검은 바탕의 흰 글)에서 본 차이 덩어리들의 속성</summary>
    private sealed class Side(bool light, int n) : IDisposable
    {
        /// <summary>검은 바탕의 흰 글이면 true</summary>
        public readonly bool Light = light;
        public readonly Mat Paper = new(), PaperLabels = new(), PaperStats = new();
        /// <summary>덩어리마다 받는 쪽에만·주는 쪽에만 글자 색인 픽셀 수</summary>
        public readonly int[] BaseInk = new int[n], DonorInk = new int[n];
        /// <summary>덩어리마다 받는 쪽 먹이 글인지, 든 종이 면 번호(0 = 없음)</summary>
        public readonly bool[] Good = new bool[n];
        public readonly int[] Home = new int[n];
        public void Dispose() { Paper.Dispose(); PaperLabels.Dispose(); PaperStats.Dispose(); }
    }

    /// <summary>한 쪽에서 주는 쪽 것으로 바꿀 자리를 정함</summary>
    /// <remarks>닫힌 풍선은 안쪽 차이를 전부, 열린 종이는 글에서 자라며 글 꼴만 모으고 반쯤은 안 옮김. 검은 바탕의 흰 글은 뒤집어 봄</remarks>
    /// <param name="basePage">받는 쪽 (무검열판)</param>
    /// <param name="donorPage">주는 쪽 (번역본, 겹쳐 맞춘 같은 크기)</param>
    /// <param name="textMask">받는 쪽의 글 획 마스크 (CV_8UC1)</param>
    /// <param name="blocks">받는 쪽의 글 블록</param>
    /// <param name="valid">주는 쪽 그림이 있는 자리 (null이면 전부)</param>
    /// <param name="censor">번역본 검열 마스크를 구할 함수 (감지기 없으면 null)</param>
    /// <param name="textZone">번역본 글 자리(쪽 크기, 새로 만든 것 — 여기서 해제)를 구할 함수. null이거나 null을 주면 조각의 떠돌이 먹을 안 뺌</param>
    /// <param name="sfxZone">번역본 효과음 자리(쪽 크기, 새로 만든 것 — 여기서 해제)를 구할 함수. 조각에 굵은 떠돌이 먹이 남을 때만 물음</param>
    /// <returns>바꿀 픽셀 마스크와 블록마다의 결과 (더한 블록은 뒤에)</returns>
    internal static OverlayPlan PlanFor(Mat basePage, Mat donorPage, Mat textMask, IReadOnlyList<Rect> blocks, Mat? valid = null, Func<Mat?>? censor = null,
        Func<Mat?>? textZone = null, Func<Mat?>? sfxZone = null)
    {
        int given = blocks.Count;
        blocks = WithMissedBlocks(textMask, blocks);
        using var a = ToGray(basePage);
        using var b = ToGray(donorPage);
        int width = a.Width, height = a.Height;
        var page = new Rect(0, 0, width, height);
        // 일부만 바뀐 블록의 바뀐 곳도 엄한 블록으로 더함 (partOf = 그 블록의 번호, 아니면 -1)
        var parts = ChangedParts(a, b, textMask, blocks, page);
        var partOf = new int[blocks.Count + parts.Count];
        Array.Fill(partOf, -1);
        if (parts.Count > 0)
        {
            var all = new List<Rect>(blocks);
            foreach (var (box, parent) in parts)
            {
                partOf[all.Count] = parent;
                all.Add(box);
            }
            blocks = all;
        }
        using var diff = Differences(a, b, valid);
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(diff, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var outcome = new OverlayOutcome?[blocks.Count];
        var closedAt = new bool[blocks.Count];
        var hadInk = new bool[blocks.Count];
        var took = new HashSet<int>?[blocks.Count];
        var taken = new bool[n];
        var area = new int[n];
        using var pieces = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        var bars = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        var checks = new PieceCheck?[blocks.Count];
        var cut = new int[blocks.Count];
        var why = new PieceMark[blocks.Count];
        var second = new bool[blocks.Count];
        var own = new (Rect Win, Mat Piece, Mat? Fill)?[blocks.Count];
        var fill = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        // 번역본의 글·효과음 자리 (처음 필요할 때 구함) — 모르면 조각의 떠돌이 먹을 안 뺌
        using var zones = textZone == null ? null : new DonorZones(textZone, sfxZone);
        var stray = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        // 조각마다 제 떠돌이 먹만 뺀 몫 (떠돌이를 볼 때만)
        using var kept = zones == null ? null : new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        // 번역본 검열 마스크: 처음 필요할 때 한 번만 구해 OracleGrow px 넓힘 (없으면 null)
        Mat? oracle = null;
        bool asked = false;
        Mat? OracleOf()
        {
            if (asked) return oracle;
            asked = true;
            return oracle = CensorMask(censor?.Invoke(), a.Size());
        }
        // 덩어리의 반 이상이 감지 검출 안이면 검열 자리 (처음 물을 때 한 번만 셈)
        int[]? inCensor = null;
        bool Censored(int k)
        {
            if (inCensor == null)
            {
                inCensor = new int[n];
                // 감지기가 없으면 어느 덩어리도 아님
                if (OracleOf() is { } o)
                {
                    using var found = new Mat();
                    using (var kGrow = Ellipse(2 * OracleGrow + 1)) Cv2.Erode(o, found, kGrow);
                    unsafe
                    {
                        int rows = labels.Rows, cols = labels.Cols;
                        for (int y = 0; y < rows; y++)
                        {
                            int* l = (int*)labels.Ptr(y);
                            byte* f = (byte*)found.Ptr(y);
                            for (int x = 0; x < cols; x++)
                                if (l[x] > 0 && f[x] != 0) inCensor[l[x]]++;
                        }
                    }
                }
            }
            return inCensor[k] * 2 >= area[k];
        }
        if (n > 1)
        {
            var boxOf = new Rect[n];
            for (int k = 0; k < n; k++)
            {
                area[k] = stats.At<int>(k, 4);
                boxOf[k] = new Rect(stats.At<int>(k, 0), stats.At<int>(k, 1), stats.At<int>(k, 2), stats.At<int>(k, 3));
            }
            var thick = Thickness(diff, labels, n);
            using var k3 = Ellipse(3);
            using var k7 = Ellipse(7);
            using var k15 = Ellipse(15);
            using var k21 = Ellipse(21);
            using var maskNear = new Mat();
            Cv2.Dilate(textMask, maskNear, k7);
            // 픽셀마다 덮은 블록 상자 수 (겹친 자리의 글은 주인을 모름)
            using var shared = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
            foreach (var block in blocks.Take(given))
            {
                var br = block & page;
                if (br.Width < 1 || br.Height < 1) continue;
                using var slot = new Mat(shared, br);
                Cv2.Add(slot, Scalar.All(1), slot);
            }
            foreach (bool light in new[] { false, true })
            {
                using var side = Measure(a, b, labels, maskNear, area, light, n);
                for (int i = 0; i < given; i++)
                {
                    if (outcome[i] != null) continue;
                    var r = blocks[i] & page;
                    if (r.Width < 2 || r.Height < 2) continue;
                    var site = Decide(a, diff, labels, textMask, shared, side, r, area, boxOf, thick, k3, k7, k15, k21, censor == null ? null : new Func<int, bool>(Censored), out bool closed, out bool ink, out var cur);
                    hadInk[i] |= ink;
                    if (site == null) continue;   // 이 바탕의 글이 아니면 다른 바탕에서 봄
                    outcome[i] = site;
                    closedAt[i] = closed;
                    took[i] = cur;
                }
            }
            // 더한 블록은 획으로 안 옮김 (흰 살을 풍선으로 볼 수 있음). 두 판이 같으면 그대로
            for (int i = given; i < blocks.Count; i++)
            {
                var r = blocks[i] & page;
                if (r.Width < 2 || r.Height < 2) continue;
                using var near = new Mat(maskNear, r);
                using var changed = new Mat();
                using (var d = new Mat(diff, r)) Cv2.BitwiseAnd(near, d, changed);
                if (Cv2.CountNonZero(changed) < MinBlob) outcome[i] = OverlayOutcome.SameInBoth;
                else hadInk[i] = HasInk(a, textMask, r);
            }
            // 남는 자리의 획을 가져간 자리는 같이 둠 (옮기는 덩어리 표도 채움)
            LeaveEntangled(a, labels, textMask, blocks.Take(given).ToList(), page, outcome, took, taken);
            // 획으로 못 옮긴 자리는 그림 조각째 가져옴 (검열 자국은 도려냄)
            TakePieces(a, b, diff, labels, area, boxOf, textMask, valid, blocks, given, page, outcome, hadInk, checks, cut, why, second, pieces, bars, fill, censor == null ? null : new Func<Mat?>(OracleOf), partOf, own,
                zones, stray, kept);
            // 효과음 자리를 물었으면 그 안은 어느 조각에서도 안 뺌 (조각 차례와 상관없음)
            if (kept != null && zones!.SfxIfAsked is { } sfx)
            {
                using var inSfx = new Mat();
                Cv2.BitwiseAnd(pieces, sfx, inSfx);
                Cv2.BitwiseOr(kept, inSfx, kept);
                using var notSfx = new Mat();
                Cv2.BitwiseNot(sfx, notSfx);
                Cv2.BitwiseAnd(stray, notSfx, stray);
            }
            // 획·조각으로 못 옮긴 자리: 쪽 여백·칸 사이와 가는 목으로 이어진 풍선이면 닫힌 풍선으로 다시 봄 (전에 옮겨지던 자리는 그대로).
            // 조각 걸음이 검열 자국을 보고 그만둔 자리는 안 봄
            var retry = Enumerable.Range(0, given).Where(i => outcome[i] is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece or OverlayOutcome.SameInBoth or OverlayOutcome.NoInk)
                && hadInk[i] && checks[i] != PieceCheck.SameText
                && !(checks[i] == PieceCheck.MarkOverText && why[i] is not (PieceMark.None or PieceMark.Far))).ToList();
            if (retry.Count > 0)
                foreach (bool light in new[] { false, true })
                {
                    using var side = Measure(a, b, labels, maskNear, area, light, n);
                    foreach (int i in retry)
                    {
                        if (outcome[i] == OverlayOutcome.Moved) continue;
                        var r = blocks[i] & page;
                        if (r.Width < 2 || r.Height < 2) continue;
                        if (Decide(a, diff, labels, textMask, shared, side, r, area, boxOf, thick, k3, k7, k15, k21, censor == null ? null : new Func<int, bool>(Censored),
                            out bool closed, out _, out var cur, neckOnly: true) != OverlayOutcome.Moved) continue;
                        // 남는 블록을 반쯤 바꾸면 그대로
                        if (HalvesOthers(a, labels, textMask, blocks, page, outcome, taken, i, cur!)) continue;
                        outcome[i] = OverlayOutcome.Moved;
                        closedAt[i] = closed;
                        took[i] = cur;
                        foreach (int k in cur!) taken[k] = true;
                    }
                }
            // 그래도 못 옮긴 자리: 작은 검은 말풍선 속 흰 글이면 닫힌 검은 풍선으로 다시 봄 (전에 옮겨지던 자리는 그대로).
            // 블록 상자가 풍선보다 넓으면 글 둘레 띠가 풍선 밖 흰 테로 넘어가 종이로 안 보였고, 조각 걸음은 흰 글을 검은 글로 보거나 새 흰 글이 옛 자리에 겹쳐 '같은 글'로 봄.
            // 감지기가 마스크만 낸 글(더한 블록)도 봄 — 검은 풍선의 흰 글이 흔히 그럼 (블록의 바뀐 곳만 떼어 본 상자는 뺌)
            var darkRetry = Enumerable.Range(0, blocks.Count).Where(i => partOf[i] < 0
                && outcome[i] is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece or OverlayOutcome.SameInBoth or OverlayOutcome.NoInk)
                && hadInk[i] && !(checks[i] == PieceCheck.MarkOverText && why[i] is not (PieceMark.None or PieceMark.Far))).ToList();
            if (darkRetry.Count > 0)
            {
                using var side = Measure(a, b, labels, maskNear, area, true, n);
                foreach (int i in darkRetry)
                {
                    var r = blocks[i] & page;
                    if (r.Width < 2 || r.Height < 2) continue;
                    if (Decide(a, diff, labels, textMask, shared, side, r, area, boxOf, thick, k3, k7, k15, k21, censor == null ? null : new Func<int, bool>(Censored),
                        out bool closed, out _, out var cur, darkBubble: true, donor: b) != OverlayOutcome.Moved) continue;
                    // 남는 블록을 반쯤 바꾸면 그대로
                    if (HalvesOthers(a, labels, textMask, blocks, page, outcome, taken, i, cur!)) continue;
                    outcome[i] = OverlayOutcome.Moved;
                    closedAt[i] = closed;
                    took[i] = cur;
                    foreach (int k in cur!) taken[k] = true;
                }
            }
        }
        foreach (var o in own) { o?.Piece.Dispose(); o?.Fill?.Dispose(); }
        var sites = new OverlaySite[blocks.Count];
        for (int i = 0; i < blocks.Count; i++)
            sites[i] = new OverlaySite(blocks[i], outcome[i] ?? (n <= 1 && HasInk(a, textMask, blocks[i] & page) ? OverlayOutcome.SameInBoth : hadInk[i] ? OverlayOutcome.NotOnPaper : OverlayOutcome.NoInk), closedAt[i], checks[i], cut[i], why[i], second[i]);
        // 조각은 획 마스크 뒤에 더함 (조각 안은 제 떠돌이 먹만 빼고 통째로). 막대 자리는 어느 걸음으로도 안 옮김
        var copy = CopyMaskOf(diff, labels, taken, area);
        Cv2.BitwiseOr(copy, kept ?? pieces, copy);
        using (var noBars = new Mat())
        {
            Cv2.BitwiseNot(bars, noBars);
            Cv2.BitwiseAnd(copy, noBars, copy);
        }
        // 떠돌이 먹은 획으로도 안 옮긴 자리만 적음
        using (var notCopied = new Mat())
        {
            Cv2.BitwiseNot(copy, notCopied);
            Cv2.BitwiseAnd(stray, notCopied, stray);
        }
        // 메울 자리는 받는 쪽 그대로 둔 픽셀만
        using (var notCopied = new Mat())
        {
            Cv2.BitwiseNot(copy, notCopied);
            Cv2.BitwiseAnd(fill, notCopied, fill);
        }
        return new OverlayPlan(copy, sites, fill, oracle, bars, asked, stray);
    }


    /// <summary>검열 감지 마스크를 쓸 꼴로 고침: 0·255로 OracleGrow px 넓힘 (검출이 막대 안쪽에 앉음)</summary>
    /// <param name="m">감지기의 마스크 (넘긴 것을 고쳐 돌려줌)</param>
    /// <param name="size">쪽 크기</param>
    /// <returns>고친 마스크 (감지기가 없거나 크기·형식이 다르면 해제하고 null)</returns>
    internal static Mat? CensorMask(Mat? m, Size size)
    {
        if (m == null || m.Empty() || m.Size() != size || m.Type() != MatType.CV_8UC1) { m?.Dispose(); return null; }
        Cv2.Threshold(m, m, 0, 255, ThresholdTypes.Binary);
        using (var k = Ellipse(2 * OracleGrow + 1)) Cv2.Dilate(m, m, k);
        return m;
    }


    /// <summary>어느 블록 상자에도 안 든 글 마스크에 블록을 줌</summary>
    /// <remarks>감지기가 상자를 안 낸 글(상자 안 대사·효과음·제목)도 옮기게. 이어진 마스크를 한 블록으로, 잔 점은 뺌</remarks>
    /// <param name="textMask">받는 쪽의 글 획 마스크</param>
    /// <param name="blocks">감지기의 글 블록</param>
    /// <returns>받은 블록 뒤에 더한 블록을 붙인 것</returns>
    internal static List<Rect> WithMissedBlocks(Mat textMask, IReadOnlyList<Rect> blocks)
    {
        var all = new List<Rect>(blocks);
        var page = new Rect(0, 0, textMask.Width, textMask.Height);
        using var rest = new Mat();
        Cv2.Threshold(textMask, rest, 0, 255, ThresholdTypes.Binary);
        foreach (var b in blocks)
        {
            var near = new Rect(b.X - OwnMargin, b.Y - OwnMargin, b.Width + 2 * OwnMargin, b.Height + 2 * OwnMargin) & page;
            if (near.Width < 1 || near.Height < 1) continue;
            using var slot = new Mat(rest, near);
            slot.SetTo(Scalar.All(0));
        }
        // 블록 밖 마스크가 글자 하나만큼도 없으면 더할 것 없음
        if (Cv2.CountNonZero(rest) < MissedMin) return all;
        using var joined = new Mat();
        using (var k = Ellipse(MissedGap)) Cv2.Dilate(rest, joined, k);
        using var lab = new Mat();
        int n = Cv2.ConnectedComponents(joined, lab, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var count = new int[n];
        var x0 = new int[n]; var y0 = new int[n]; var x1 = new int[n]; var y1 = new int[n];
        Array.Fill(x0, int.MaxValue); Array.Fill(y0, int.MaxValue); Array.Fill(x1, -1); Array.Fill(y1, -1);
        unsafe
        {
            int rows = rest.Rows, cols = rest.Cols;
            for (int y = 0; y < rows; y++)
            {
                byte* m = (byte*)rest.Ptr(y);
                int* l = (int*)lab.Ptr(y);
                for (int x = 0; x < cols; x++)
                {
                    if (m[x] == 0) continue;
                    int k = l[x];
                    count[k]++;
                    if (x < x0[k]) x0[k] = x;
                    if (x > x1[k]) x1[k] = x;
                    if (y < y0[k]) y0[k] = y;
                    if (y > y1[k]) y1[k] = y;
                }
            }
        }
        for (int k = 1; k < n; k++)
            if (count[k] >= MissedMin) all.Add(new Rect(x0[k], y0[k], x1[k] - x0[k] + 1, y1[k] - y0[k] + 1));
        return all;
    }

    /// <summary>두 판이 다른 픽셀 (1px 흐린 뒤 밝기 차가 Tau 초과)</summary>
    private static Mat Differences(Mat a, Mat b, Mat? valid)
    {
        using var fa = new Mat();
        using var fb = new Mat();
        Cv2.GaussianBlur(a, fa, new Size(0, 0), 1.0);
        Cv2.GaussianBlur(b, fb, new Size(0, 0), 1.0);
        var d = new Mat();
        Cv2.Absdiff(fa, fb, d);
        Cv2.Threshold(d, d, Tau, 255, ThresholdTypes.Binary);
        if (valid != null) Cv2.BitwiseAnd(d, valid, d);
        return d;
    }

    /// <summary>블록에 글자 먹이 있는지 (두 판이 같을 때의 구분)</summary>
    private static bool HasInk(Mat a, Mat textMask, Rect r)
    {
        if (r.Width < 2 || r.Height < 2) return false;
        using var s = new Mat(textMask, r);
        return Cv2.CountNonZero(s) >= MinInk;
    }

    /// <summary>덩어리마다 가장 굵은 곳의 반 굵기 (거리 변환의 최댓값)</summary>
    private static float[] Thickness(Mat diff, Mat labels, int n)
    {
        using var dist = new Mat();
        Cv2.DistanceTransform(diff, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        var thick = new float[n];
        unsafe
        {
            int rows = labels.Rows, cols = labels.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labels.Ptr(y);
                float* d = (float*)dist.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && d[x] > thick[l[x]]) thick[l[x]] = d[x];
            }
        }
        return thick;
    }

    /// <summary>한 바탕에서 종이 면을 나누고 덩어리마다 먹의 갈래·든 종이 면을 셈</summary>
    private static Side Measure(Mat a, Mat b, Mat labels, Mat maskNear, int[] area, bool light, int n)
    {
        var side = new Side(light, n);
        // 종이 = 두 판 가운데 밝은 쪽이 흰 자리 (검은 바탕이면 어두운 쪽이 검은 자리)
        if (light) { Cv2.Min(a, b, side.Paper); Cv2.Threshold(side.Paper, side.Paper, 55, 255, ThresholdTypes.BinaryInv); }
        else { Cv2.Max(a, b, side.Paper); Cv2.Threshold(side.Paper, side.Paper, 199, 255, ThresholdTypes.Binary); }
        using var cents = new Mat();
        Cv2.ConnectedComponentsWithStats(side.Paper, side.PaperLabels, side.PaperStats, cents, PixelConnectivity.Connectivity4, MatType.CV_32S);
        var inMask = new int[n];
        var under = new Dictionary<long, int>();
        unsafe
        {
            int rows = labels.Rows, cols = labels.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labels.Ptr(y);
                int* pl = (int*)side.PaperLabels.Ptr(y);
                byte* pa = (byte*)a.Ptr(y);
                byte* pb = (byte*)b.Ptr(y);
                byte* pm = (byte*)maskNear.Ptr(y);
                for (int x = 0; x < cols; x++)
                {
                    int k = l[x];
                    if (k == 0) continue;
                    // 이 바탕에서는 글자가 어둡고 종이가 밝게 (검은 바탕이면 뒤집음)
                    int av = light ? 255 - pa[x] : pa[x], bv = light ? 255 - pb[x] : pb[x];
                    if (av < bv - Tau)
                    {
                        side.BaseInk[k]++;
                        if (pm[x] != 0) inMask[k]++;
                    }
                    else if (bv < av - Tau) side.DonorInk[k]++;
                    if (pl[x] > 0)
                    {
                        long key = ((long)k << 32) | (uint)pl[x];
                        under[key] = under.GetValueOrDefault(key) + 1;
                    }
                }
            }
        }
        var best = new int[n];
        foreach (var (key, count) in under)
        {
            int k = (int)(key >> 32);
            if (count > best[k]) { best[k] = count; side.Home[k] = (int)(key & 0xFFFFFFFF); }
        }
        for (int k = 1; k < n; k++)
        {
            // 절반도 안 들면 어느 면의 것도 아님
            if (best[k] * 2 < area[k]) side.Home[k] = 0;
            // 받는 쪽 먹(주는 쪽에서 지워지는 것)은 글이어야 함
            side.Good[k] = side.BaseInk[k] * 20 < area[k] || inMask[k] >= Explained * side.BaseInk[k];
        }
        return side;
    }

    /// <summary>블록 하나를 이 바탕의 자리로 보고 옮길 덩어리를 정함</summary>
    /// <param name="r">블록 상자</param>
    /// <param name="censored">덩어리가 감지기의 검열 자리인지 (감지기 없으면 null)</param>
    /// <param name="closed">닫힌 풍선으로 봤는지</param>
    /// <param name="hadInk">이 바탕의 글자 색 먹이 있었는지</param>
    /// <param name="took">옮기기로 한 차이 덩어리 (옮길 때만, 아니면 null)</param>
    /// <returns>결과. 이 바탕의 글이 아니면 null</returns>
    private static OverlayOutcome? Decide(Mat a, Mat diff, Mat labels, Mat textMask, Mat shared, Side side, Rect r, int[] area, Rect[] boxOf, float[] thick,
        Mat k3, Mat k7, Mat k15, Mat k21, Func<int, bool>? censored, out bool closed, out bool hadInk, out HashSet<int>? took, bool neckOnly = false, bool darkBubble = false, Mat? donor = null)
    {
        closed = false; hadInk = false; took = null;
        int width = a.Width, height = a.Height, n = area.Length;
        using var av = new Mat(a, r);
        using var ink = new Mat();
        Cv2.Threshold(av, ink, 127, 255, side.Light ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
        using (var s = new Mat(textMask, r)) Cv2.BitwiseAnd(ink, s, ink);
        if (Cv2.CountNonZero(ink) < MinInk) return null;
        hadInk = true;
        // 검은 풍선 다시 보기: 풍선을 받는 쪽 그림에서 직접 찾고 (글 마스크가 풍선 밖 흰 테까지 덮어 종이 면으로는 못 가름), 글은 그 안의 흰 획만
        Rect darkBox = default;
        using var darkInside = darkBubble ? DarkBubbleOf(a, donor!, ink, r, out darkBox) : null;
        if (darkBubble)
        {
            if (darkInside == null) return null;
            KeepInside(ink, r, darkInside, darkBox);
            if (Cv2.CountNonZero(ink) < MinInk) return null;
            // 풍선 밖에 번역본의 새 흰 글이 남으면 반쯤 옮김이라 그만둠
            if (NewWhiteOutside(a, donor!, textMask, r, darkInside, darkBox)) return null;
        }
        using var near = new Mat();
        using var wide = new Mat();
        Cv2.Dilate(ink, near, k7);
        Cv2.Dilate(ink, wide, k21);
        using var paperHere = new Mat(side.Paper, r);
        // 종이 위인지: 먹 둘레 3~10px 띠의 종이 몫
        using var ring = new Mat();
        Cv2.BitwiseNot(near, ring);
        Cv2.BitwiseAnd(ring, wide, ring);
        int ringPx = Cv2.CountNonZero(ring);
        // 검은 풍선 다시 보기는 띠를 안 봄 (작은 검은 풍선은 띠가 풍선 밖 흰 테로 넘어감 — 대신 닫힌 풍선만 받음)
        if (!darkBubble)
            using (var onRing = new Mat())
            {
                Cv2.BitwiseAnd(ring, paperHere, onRing);
                if (ringPx == 0 || Cv2.CountNonZero(onRing) < PaperShare * ringPx) return null;
            }
        // 받는 쪽 획 굵기와 글자 조각 크기
        var (stroke, piece) = InkSize(ink);
        if (piece <= 0) return OverlayOutcome.NoInk;
        // 차이 덩어리는 흐린 그림에서 나와 1px쯤 굵어 맞춤
        double limit = Math.Max(BarThickMin, BarThick * (stroke + 1));
        int reach = Math.Max(10, (int)Math.Round(Reach * piece));
        // 이 자리의 종이 면 = 먹(3px 불림)에 닿은 면들, 씨앗 = 먹에 닿은 차이 덩어리
        var paperIds = new HashSet<int>();
        var seeds = new HashSet<int>();
        using var paperLabelsHere = new Mat(side.PaperLabels, r);
        using var labelsHere = new Mat(labels, r);
        unsafe
        {
            for (int y = 0; y < r.Height; y++)
            {
                byte* nr = (byte*)near.Ptr(y);
                int* pl = (int*)paperLabelsHere.Ptr(y);
                int* l = (int*)labelsHere.Ptr(y);
                for (int x = 0; x < r.Width; x++)
                {
                    if (nr[x] == 0) continue;
                    if (pl[x] > 0) paperIds.Add(pl[x]);
                    if (l[x] > 0) seeds.Add(l[x]);
                }
            }
        }
        // 검은 풍선 다시 보기: 그 풍선을 닫힌 풍선으로 봄 (바뀐 것이 없으면 전의 결과 그대로)
        if (darkBubble)
        {
            if (seeds.Count == 0) return null;
            closed = true;
            return Judge(true, darkInside, darkBox, out took);
        }
        if (paperIds.Count == 0) return OverlayOutcome.NotOnPaper;
        closed = IsBubble(a, textMask, side, paperIds, r, k15, out var interior, out var interiorBox);
        using var bubbleInside = interior;
        if (seeds.Count == 0) return OverlayOutcome.SameInBoth;

        bool BarLike(int k)
        {
            if (side.DonorInk[k] * 2 < area[k]) return false;
            var bx = boxOf[k];
            int longSide = Math.Max(bx.Width, bx.Height), shortSide = Math.Min(bx.Width, bx.Height);
            return thick[k] > limit || (area[k] >= 0.8 * bx.Width * bx.Height && longSide > BarLength * piece && shortSide >= 4);
        }
        bool Ok(int k) => paperIds.Contains(side.Home[k]) && side.Good[k] && !BarLike(k);
        // 감지기에 물을 굵은 덩어리 (주는 쪽 먹이 반 넘고 굵음, 대사 획은 제외)
        bool HeavyInk(int k) => side.DonorInk[k] * 2 >= area[k] && thick[k] > BarThickMin;

        // 닫힌 풍선(asClosed)이면 inside가 그 안쪽, 아니면 열린 종이로 봄
        OverlayOutcome Judge(bool asClosed, Mat? inside, Rect insideBox, out HashSet<int>? taken)
        {
            taken = null;
            // 닫힌 풍선: 안쪽에 든 차이는 멀어도 같은 풍선의 글 (테두리 밖 막대는 안 받음)
            // 열린 종이: 규칙을 지키는 덩어리와 종이 위 잔 부스러기만 씨앗
            var cur = asClosed ? InsideBubble(labels, inside!, insideBox, area)
                : new HashSet<int>(seeds.Where(k => Ok(k) || (area[k] < MinBlob && paperIds.Contains(side.Home[k]))));
            // 닫힌 풍선 안이라도 감지기가 검열로 본 굵은 덩어리는 안 받음 (풍선에 걸친 막대)
            if (asClosed && censored != null) cur.RemoveWhere(k => HeavyInk(k) && censored(k));
            if (cur.Count == 0) return OverlayOutcome.NothingToTake;
            var win = new Rect(r.X - 5 * reach, r.Y - 5 * reach, r.Width + 10 * reach, r.Height + 10 * reach) & new Rect(0, 0, width, height);
            using var labelsWin = new Mat(labels, win);
            var inSet = new bool[n];
            if (!asClosed)
                // 자라기: 둘레 reach 안의 받을 수 있는 덩어리를 되풀이해 더함
                for (int round = 0; round < 16; round++)
                {
                    var around = Around(labelsWin, cur, inSet, reach);
                    var more = around.Where(k => !cur.Contains(k) && Ok(k)).ToList();
                    if (more.Count == 0) break;
                    cur.UnionWith(more);
                }
            // 반쯤은 안 옮김: 받는 쪽 먹이 거의 다 모여야 함 (닫힌 풍선도)
            Array.Clear(inSet);
            foreach (int k in cur) inSet[k] = true;
            int own = 0, got = 0;
            using var diffHere = new Mat(diff, r);
            using var sharedHere = new Mat(shared, r);
            unsafe
            {
                for (int y = 0; y < r.Height; y++)
                {
                    byte* ik = (byte*)ink.Ptr(y);
                    byte* df = (byte*)diffHere.Ptr(y);
                    byte* sh = (byte*)sharedHere.Ptr(y);
                    int* l = (int*)labelsHere.Ptr(y);
                    for (int x = 0; x < r.Width; x++)
                    {
                        if (ik[x] == 0 || df[x] == 0) continue;
                        bool mine = inSet[l[x]];
                        // 닫힌 풍선: 다른 상자와 겹친 자리의 못 받은 먹은 옆 블록 것으로 봄
                        if (!mine && asClosed && sh[x] > 1) continue;
                        own++;
                        if (mine) got++;
                    }
                }
            }
            if (got < OwnCover * own) return OverlayOutcome.PartOnly;
            // 열린 종이: 둘레에 못 받은 차이가 없어야 함
            if (!asClosed && Around(labelsWin, cur, inSet, reach).Any(k => !cur.Contains(k) && area[k] >= MinBlob && paperIds.Contains(side.Home[k]))) return OverlayOutcome.DifferencesLeft;
            long donorPx = 0, basePx = 0;
            foreach (int k in cur) { donorPx += side.DonorInk[k]; basePx += side.BaseInk[k]; }
            if (donorPx < Evidence * Math.Max(1, basePx)) return OverlayOutcome.NoDonorInk;
            taken = cur;
            return OverlayOutcome.Moved;
        }

        if (!neckOnly) return Judge(closed, bubbleInside, interiorBox, out took);
        // 다시 보기: 쪽 여백·칸 사이와 가는 목으로 이어진 풍선이면 닫힌 풍선으로 봄 (그냥 닫힌 풍선이면 이미 본 것)
        if (closed || !IsNeckedBubble(a, textMask, side, r, near, k15, out var necked, out var neckedBox)) return null;
        using (necked)
        {
            if (Judge(true, necked, neckedBox, out took) != OverlayOutcome.Moved) { took = null; return null; }
            closed = true;
            return OverlayOutcome.Moved;
        }
    }

    /// <summary>남는 자리의 획을 가져가 반쯤 바꾸는 자리는 같이 그대로 둠</summary>
    /// <remarks>남는 자리의 제 획이 PartLow 넘게 OwnCover 미만으로 받아졌으면 가져간 자리와 덩어리를 나눈 자리를 물림. 물리면 다른 자리가 걸릴 수 있어 되풀이함</remarks>
    /// <param name="a">받는 쪽 (회색)</param>
    /// <param name="blocks">받는 쪽의 글 블록</param>
    /// <param name="outcome">블록마다의 결과 (물린 자리는 DifferencesLeft로 고침)</param>
    /// <param name="took">블록마다 옮기기로 한 덩어리</param>
    /// <param name="taken">덩어리마다 옮기는지 (끝난 뒤의 값을 채움)</param>
    internal static void LeaveEntangled(Mat a, Mat labels, Mat textMask, IReadOnlyList<Rect> blocks, Rect page, OverlayOutcome?[] outcome, HashSet<int>?[] took, bool[] taken)
    {
        while (true)
        {
            Array.Clear(taken);
            using var movedBoxes = new Mat(labels.Size(), MatType.CV_8UC1, Scalar.All(0));
            for (int i = 0; i < blocks.Count; i++)
            {
                if (outcome[i] != OverlayOutcome.Moved) continue;
                foreach (int k in took[i]!) taken[k] = true;
                // 옮기는 자리의 상자(OwnMargin 넓힘) 안은 그 자리의 글
                var own = blocks[i] & page;
                Cv2.Rectangle(movedBoxes, new Rect(own.X - OwnMargin, own.Y - OwnMargin, own.Width + 2 * OwnMargin, own.Height + 2 * OwnMargin) & page, Scalar.All(255), -1);
            }
            var blame = new HashSet<int>();
            for (int j = 0; j < blocks.Count; j++)
            {
                if (outcome[j] == OverlayOutcome.Moved) continue;
                var r = blocks[j] & page;
                if (r.Width < 2 || r.Height < 2) continue;
                var hit = new HashSet<int>();
                var (own, got) = OwnStrokes(a, labels, textMask, movedBoxes, r, taken, null, hit);
                // 반쯤 받아진 남는 자리면 그 획을 가져간 덩어리를 적어 둠 (적게 걸친 것은 안 물림)
                if (got >= MinBlob && got >= PartLow * own && got < OwnCover * own) blame.UnionWith(hit);
            }
            if (blame.Count == 0) return;
            // 덩어리를 나눠 가진 자리도 같이 물림 (한 블록만 남으면 새 글이 반만 옴)
            for (bool more = true; more;)
            {
                more = false;
                for (int i = 0; i < blocks.Count; i++)
                {
                    if (outcome[i] != OverlayOutcome.Moved || !took[i]!.Overlaps(blame)) continue;
                    outcome[i] = OverlayOutcome.DifferencesLeft;
                    blame.UnionWith(took[i]!);
                    more = true;
                }
            }
        }
    }


    /// <summary>한 블록의 제 획(받는 쪽 글자 색, 옮기는 자리 상자 밖) 수와 그 가운데 옮기는 덩어리에 든 수</summary>
    /// <param name="movedBoxes">옮기는 자리 상자 (OwnMargin 넓힘 — 그 안은 그 자리의 글)</param>
    /// <param name="r">블록 상자 (쪽 안)</param>
    /// <param name="taken">덩어리마다 옮기는지</param>
    /// <param name="extra">더 옮길 덩어리 (없으면 null)</param>
    /// <param name="hit">걸린 옮기는 덩어리 (여기에 더함, null이면 안 모음)</param>
    private static (int Own, int Got) OwnStrokes(Mat a, Mat labels, Mat textMask, Mat movedBoxes, Rect r, bool[] taken, HashSet<int>? extra, HashSet<int>? hit)
    {
        int own = 0, got = 0;
        using var maskHere = new Mat(textMask, r);
        using var movedHere = new Mat(movedBoxes, r);
        using var labelsHere = new Mat(labels, r);
        using var baseHere = new Mat(a, r);
        bool darkText = DarkText(baseHere, maskHere);
        unsafe
        {
            for (int y = 0; y < r.Height; y++)
            {
                byte* mk = (byte*)maskHere.Ptr(y);
                byte* mv = (byte*)movedHere.Ptr(y);
                byte* pa = (byte*)baseHere.Ptr(y);
                int* l = (int*)labelsHere.Ptr(y);
                for (int x = 0; x < r.Width; x++)
                {
                    if (mk[x] == 0 || mv[x] != 0 || l[x] == 0) continue;
                    // 받는 쪽의 글자 색 픽셀만 (마스크에 걸친 주는 쪽 획은 뺌)
                    if (pa[x] > 127 == darkText) continue;
                    own++;
                    if (taken[l[x]] || extra?.Contains(l[x]) == true) { got++; hit?.Add(l[x]); }
                }
            }
        }
        return (own, got);
    }

    /// <summary>다시 본 자리 i가 덩어리 cur를 더 가져가면 남는 블록(획·조각으로 안 옮긴 블록)을 반쯤 바꾸는지</summary>
    /// <param name="taken">덩어리마다 이미 옮기는지</param>
    private static bool HalvesOthers(Mat a, Mat labels, Mat textMask, IReadOnlyList<Rect> blocks, Rect page, OverlayOutcome?[] outcome, bool[] taken, int i, HashSet<int> cur)
    {
        // 옮기는 자리(i 포함)의 상자 안은 그 자리의 글
        using var movedBoxes = new Mat(labels.Size(), MatType.CV_8UC1, Scalar.All(0));
        for (int k = 0; k < blocks.Count; k++)
        {
            if (k != i && outcome[k] is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece)) continue;
            var own = blocks[k] & page;
            Cv2.Rectangle(movedBoxes, new Rect(own.X - OwnMargin, own.Y - OwnMargin, own.Width + 2 * OwnMargin, own.Height + 2 * OwnMargin) & page, Scalar.All(255), -1);
        }
        for (int j = 0; j < blocks.Count; j++)
        {
            if (j == i || outcome[j] is OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece) continue;
            var r = blocks[j] & page;
            if (r.Width < 2 || r.Height < 2) continue;
            var (own, got) = OwnStrokes(a, labels, textMask, movedBoxes, r, taken, cur, null);
            if (got >= MinBlob && got >= PartLow * own && got < OwnCover * own) return true;
        }
        return false;
    }

    /// <summary>블록의 글이 어두운 글인지 (마스크 아래가 둘레보다 어두우면, 둘레 없으면 true)</summary>
    private static bool DarkText(Mat baseHere, Mat maskHere)
    {
        using var around = new Mat();
        using (var k = Ellipse(15)) Cv2.Dilate(maskHere, around, k);
        using var inner = new Mat();
        Cv2.BitwiseNot(maskHere, inner);
        Cv2.BitwiseAnd(around, inner, around);
        if (Cv2.CountNonZero(around) == 0 || Cv2.CountNonZero(maskHere) == 0) return true;
        return Cv2.Mean(baseHere, maskHere).Val0 <= Cv2.Mean(baseHere, around).Val0;
    }

    /// <summary>먹 조각들의 획 굵기(반 굵기 가운뎃값)와 조각 크기(긴 변 9할 자리)</summary>
    /// <returns>잴 조각이 없으면 (0, 0)</returns>
    private static (double Stroke, double Piece) InkSize(Mat ink)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(ink, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        using var dist = new Mat();
        Cv2.DistanceTransform(ink, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        var max = new float[n];
        unsafe
        {
            int rows = lab.Rows, cols = lab.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)lab.Ptr(y);
                float* d = (float*)dist.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && d[x] > max[l[x]]) max[l[x]] = d[x];
            }
        }
        var strokes = new List<double>();
        var sizes = new List<double>();
        for (int k = 1; k < n; k++)
        {
            if (st.At<int>(k, 4) < 8) continue;
            strokes.Add(max[k]);
            sizes.Add(Math.Max(st.At<int>(k, 2), st.At<int>(k, 3)));
        }
        return strokes.Count == 0 ? (0, 0) : (Quantile(strokes, 0.5), Quantile(sizes, 0.9));
    }

    /// <summary>분위수 (사이 값은 곧게 이음)</summary>
    private static double Quantile(List<double> values, double q)
    {
        values.Sort();
        double at = q * (values.Count - 1);
        int lo = (int)Math.Floor(at), hi = (int)Math.Ceiling(at);
        return values[lo] + (values[hi] - values[lo]) * (at - lo);
    }

    /// <summary>자리의 종이 면이 닫힌 풍선인지 (넓이가 작고 안에 그림 선이 거의 없음)</summary>
    /// <param name="interior">닫힌 풍선이면 구멍을 메운 안쪽 (box 크기, 호출자가 해제), 아니면 null</param>
    /// <param name="box">interior가 놓인 자리</param>
    /// <returns>닫힌 풍선이면 true</returns>
    private static bool IsBubble(Mat a, Mat textMask, Side side, HashSet<int> paperIds, Rect r, Mat k15, out Mat? interior, out Rect box)
    {
        interior = null; box = default;
        long paperArea = 0;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = 0, y1 = 0;
        foreach (int id in paperIds)
        {
            paperArea += side.PaperStats.At<int>(id, 4);
            int left = side.PaperStats.At<int>(id, 0), top = side.PaperStats.At<int>(id, 1);
            x0 = Math.Min(x0, left); y0 = Math.Min(y0, top);
            x1 = Math.Max(x1, left + side.PaperStats.At<int>(id, 2)); y1 = Math.Max(y1, top + side.PaperStats.At<int>(id, 3));
        }
        if (paperArea > ClosedBoxes * r.Width * r.Height || paperArea > ClosedPage * a.Width * a.Height) return false;
        var bb = new Rect(x0, y0, x1 - x0, y1 - y0);
        using var region = new Mat(bb.Size, MatType.CV_8UC1, Scalar.All(0));
        using var paperLabelsBox = new Mat(side.PaperLabels, bb);
        unsafe
        {
            for (int y = 0; y < bb.Height; y++)
            {
                int* pl = (int*)paperLabelsBox.Ptr(y);
                byte* rg = (byte*)region.Ptr(y);
                for (int x = 0; x < bb.Width; x++)
                    if (pl[x] > 0 && paperIds.Contains(pl[x])) rg[x] = 255;
            }
        }
        interior = FilledBubble(a, textMask, side, region, bb, k15);
        if (interior == null) return false;
        box = bb;
        return true;
    }

    /// <summary>블록의 흰 글을 품은 검은 말풍선을 받는 쪽 그림에서 찾음</summary>
    /// <remarks>블록 ± 긴 변 창의 검은 덩어리마다 구멍을 메운 안쪽을 보고 흰 글을 가장 많이 품은 것 — 창 끝에 안 닿고, 블록 상자의 ClosedBoxes 배를 안 넘고, 안쪽이 절반 넘게 검고, 흰 글의 DarkBubbleHold 몫을 품을 때만</remarks>
    /// <param name="a">받는 쪽 (회색)</param>
    /// <param name="ink">블록의 흰 글 픽셀 (r 크기)</param>
    /// <param name="r">블록 상자 (쪽 좌표)</param>
    /// <param name="box">풍선의 상자 (쪽 좌표)</param>
    /// <returns>풍선 안쪽 (box 크기, 호출자가 해제 — 없으면 null)</returns>
    internal static Mat? DarkBubbleOf(Mat a, Mat b, Mat ink, Rect r, out Rect box)
    {
        box = default;
        var page = new Rect(0, 0, a.Width, a.Height);
        int side = Math.Max(r.Width, r.Height);
        var win = new Rect(r.X - side, r.Y - side, r.Width + 2 * side, r.Height + 2 * side) & page;
        using var dark = new Mat();
        using (var aw = new Mat(a, win)) Cv2.Threshold(aw, dark, DarkBubbleBlack, 255, ThresholdTypes.BinaryInv);
        Cv2.FindContours(dark, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        // 블록의 흰 글 (창 좌표)
        using var inkWin = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using (var slot = new Mat(inkWin, new Rect(r.X - win.X, r.Y - win.Y, r.Width, r.Height))) ink.CopyTo(slot);
        int inkAll = Cv2.CountNonZero(inkWin);
        if (inkAll == 0) return null;
        // 번역본 창과 두 판의 흰 글 둘레 (풍선 바탕을 볼 때 뺌)
        using var donorWin = new Mat(b, win);
        using var whiteNear = new Mat();
        using (var aw = new Mat(a, win))
        using (var lightB = new Mat())
        {
            Cv2.Threshold(aw, whiteNear, 127, 255, ThresholdTypes.Binary);
            Cv2.Threshold(donorWin, lightB, 127, 255, ThresholdTypes.Binary);
            Cv2.BitwiseOr(whiteNear, lightB, whiteNear);
        }
        using (var k = Ellipse(2 * DarkBubbleBody + 1)) Cv2.Dilate(whiteNear, whiteNear, k);
        // 블록의 흰 글을 품은 검은 풍선들 (한 블록에 풍선이 여럿이거나 흰 획에 갈린 풍선은 같이 봄)
        using var bubbles = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var both = new Mat();
        using var kClose = Ellipse(DarkBubbleClose);
        bool any = false;
        for (int k = 0; k < contours.Length; k++)
        {
            var cb = Cv2.BoundingRect(contours[k]);
            // 창 끝에 닿으면 닫히지 않은 검은 면, 너무 크면 그림
            if (cb.X <= 0 || cb.Y <= 0 || cb.Right >= win.Width || cb.Bottom >= win.Height) continue;
            if ((double)cb.Width * cb.Height > ClosedBoxes * r.Width * r.Height) continue;
            using var inkIn = new Mat(inkWin, cb);
            // 안쪽은 제 상자를 못 벗어남: 상자 안 흰 글이 모자란 덩어리(망점 등)는 안 그림
            if (Cv2.CountNonZero(inkIn) < MinInk) continue;
            using var filled = DarkInside(contours[k], cb, kClose);
            Cv2.BitwiseAnd(filled, inkIn, both);
            if (Cv2.CountNonZero(both) < MinInk) continue;
            // 안쪽이 절반 넘게 검어야 검은 풍선 (흰 풍선의 검은 테를 메우면 흰 안쪽)
            using (var darkIn = new Mat(dark, cb)) Cv2.BitwiseAnd(filled, darkIn, both);
            if (Cv2.CountNonZero(both) <= DarkBubbleShare * Cv2.CountNonZero(filled)) continue;
            // 번역본에서도 풍선 바탕이 검어야 함 (모자이크·덧칠·옮겨진 그림이면 블록째 그만둠)
            using (var darkIn = new Mat(dark, cb))
            using (var nearIn = new Mat(whiteNear, cb))
            using (var donorIn = new Mat(donorWin, cb))
                if (!DonorStaysDark(filled, darkIn, nearIn, donorIn)) return null;
            using (var slot = new Mat(bubbles, cb)) Cv2.BitwiseOr(slot, filled, slot);
            any = true;
        }
        if (!any) return null;
        // 블록의 흰 글을 넉넉히 품어야 함
        Cv2.BitwiseAnd(bubbles, inkWin, both);
        int held = Cv2.CountNonZero(both);
        if (held < MinInk || held < DarkBubbleHold * inkAll) return null;
        var at = Cv2.BoundingRect(bubbles);
        box = new Rect(at.X + win.X, at.Y + win.Y, at.Width, at.Height);
        using var cut = new Mat(bubbles, at);
        return cut.Clone();
    }

    /// <summary>검은 덩어리의 안쪽: 윤곽을 메우고 풍선 끝에 닿은 흰 획 틈까지 닫은 것</summary>
    /// <param name="contour">볼 윤곽</param>
    /// <param name="cb">그 윤곽의 상자 (창 좌표)</param>
    /// <param name="kClose">닫기 꼴</param>
    /// <returns>상자 크기 마스크 (닫기는 상자를 못 벗어나 상자 밖은 안 셈 — 둘레를 닫기 반지름만큼 띄워 창 전체에서 닫은 것과 같음)</returns>
    private static Mat DarkInside(Point[] contour, Rect cb, Mat kClose)
    {
        int pad = kClose.Width / 2 + 1;
        using var wide = new Mat(cb.Height + 2 * pad, cb.Width + 2 * pad, MatType.CV_8UC1, Scalar.All(0));
        Cv2.DrawContours(wide, new[] { contour }, 0, Scalar.All(255), -1, offset: new Point(pad - cb.X, pad - cb.Y));
        Cv2.MorphologyEx(wide, wide, MorphTypes.Close, kClose);
        using var inBox = new Mat(wide, new Rect(pad, pad, cb.Width, cb.Height));
        return inBox.Clone();
    }

    /// <summary>번역본에서도 검은 바탕에 흰 글인 풍선인지: 바탕(받는 쪽이 검고 두 판의 흰 글·풍선 끝에서 떨어진 픽셀)이 검게 남고 안쪽에 흰 글이 있음</summary>
    /// <param name="filled">풍선 안쪽 (상자 크기)</param>
    /// <param name="darkIn">받는 쪽 검정 (상자 크기)</param>
    /// <param name="whiteNear">두 판의 흰 글 둘레 (상자 크기)</param>
    /// <param name="donorIn">번역본 (상자 크기)</param>
    /// <returns>번역본에서 바탕의 1할 넘게 밝아졌거나(다시 칠한 풍선·덧칠), 번역본 안쪽에 흰 글이 없으면(모자이크로 뭉갠 그림) false</returns>
    private static bool DonorStaysDark(Mat filled, Mat darkIn, Mat whiteNear, Mat donorIn)
    {
        using var body = new Mat();
        using (var k = Ellipse(2 * DarkBubbleBody + 1)) Cv2.Erode(filled, body, k);
        Cv2.BitwiseAnd(body, darkIn, body);
        using (var notNear = new Mat())
        {
            Cv2.BitwiseNot(whiteNear, notNear);
            Cv2.BitwiseAnd(body, notNear, body);
        }
        // 바탕이 넉넉하면 번역본에서도 검게 남아야 함 (글이 빽빽한 작은 풍선은 흰 글만 봄)
        int all = Cv2.CountNonZero(body);
        using var stays = new Mat();
        Cv2.Threshold(donorIn, stays, DarkBubbleBlack, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(stays, body, stays);
        if (all >= MinInk && Cv2.CountNonZero(stays) < DarkBubbleDonor * all) return false;
        using var lit = new Mat();
        Cv2.Threshold(donorIn, lit, NewWhite - 1, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(lit, filled, lit);
        return Cv2.CountNonZero(lit) >= MinInk;
    }

    /// <summary>글 픽셀을 풍선 안쪽 것만 남김</summary>
    /// <param name="ink">글 픽셀 (r 크기, 여기서 고침)</param>
    /// <param name="r">블록 상자 (쪽 좌표)</param>
    /// <param name="inside">풍선 안쪽 (box 크기)</param>
    /// <param name="box">안쪽의 상자 (쪽 좌표)</param>
    private static void KeepInside(Mat ink, Rect r, Mat inside, Rect box)
    {
        using var keep = new Mat(r.Size, MatType.CV_8UC1, Scalar.All(0));
        var both = r & box;
        if (both.Width > 0 && both.Height > 0)
            using (var from = new Mat(inside, new Rect(both.X - box.X, both.Y - box.Y, both.Width, both.Height)))
            using (var to = new Mat(keep, new Rect(both.X - r.X, both.Y - r.Y, both.Width, both.Height)))
                from.CopyTo(to);
        Cv2.BitwiseAnd(ink, keep, ink);
    }

    /// <summary>블록의 글 마스크 안, 검은 풍선에서 떨어진 자리에 번역본의 새 흰 글이 있는지</summary>
    /// <param name="a">받는 쪽 (쪽)</param>
    /// <param name="b">번역본 (쪽)</param>
    /// <param name="textMask">받는 쪽 글 마스크 (쪽)</param>
    /// <param name="r">블록 상자</param>
    /// <param name="inside">검은 풍선 안쪽 (box 크기)</param>
    /// <param name="box">그 상자 (쪽 좌표)</param>
    /// <returns>번역본이 받는 쪽보다 크게 밝아진 흰 픽셀 가운데 획만 한 덩어리(MinBlob 이상)가 MinInk 이상이면 true</returns>
    private static bool NewWhiteOutside(Mat a, Mat b, Mat textMask, Rect r, Mat inside, Rect box)
    {
        using var av = new Mat(a, r);
        using var bv = new Mat(b, r);
        using var lit = new Mat();
        Cv2.Threshold(bv, lit, NewWhite - 1, 255, ThresholdTypes.Binary);
        using (var up = new Mat())
        {
            Cv2.Subtract(bv, av, up);
            Cv2.Threshold(up, up, NewWhiteGap - 1, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(lit, up, lit);
        }
        using (var m = new Mat(textMask, r)) Cv2.BitwiseAnd(lit, m, lit);
        // 풍선 둘레는 뺌
        using var near = new Mat(r.Size, MatType.CV_8UC1, Scalar.All(0));
        var both = r & box;
        if (both.Width > 0 && both.Height > 0)
            using (var from = new Mat(inside, new Rect(both.X - box.X, both.Y - box.Y, both.Width, both.Height)))
            using (var to = new Mat(near, new Rect(both.X - r.X, both.Y - r.Y, both.Width, both.Height)))
                from.CopyTo(to);
        using (var k = Ellipse(2 * NewWhiteAway + 1)) Cv2.Dilate(near, near, k);
        Cv2.BitwiseNot(near, near);
        Cv2.BitwiseAnd(lit, near, lit);
        // 점·가는 줄(두 스캔의 망점 결 차이)은 걷고 획만 한 덩어리만 셈
        using (var k2 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 2))) Cv2.MorphologyEx(lit, lit, MorphTypes.Open, k2);
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(lit, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        int px = 0;
        for (int i = 1; i < n; i++)
        {
            int area = st.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (area >= MinBlob) px += area;
        }
        return px >= MinInk;
    }


    /// <summary>종이 면을 채운 안쪽에 글 아닌 받는 쪽 먹(몸의 흰 면이면 그림 선)이 적으면 풍선</summary>
    /// <param name="region">종이 면 (bb 크기)</param>
    /// <param name="bb">면의 자리</param>
    /// <returns>풍선이면 채운 안쪽 (bb 크기), 아니면 null</returns>
    private static Mat? FilledBubble(Mat a, Mat textMask, Side side, Mat region, Rect bb, Mat k15)
    {
        Cv2.FindContours(region, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var filled = new Mat(bb.Size, MatType.CV_8UC1, Scalar.All(0));
        bool bubble = false;
        try
        {
            Cv2.DrawContours(filled, contours, -1, Scalar.All(255), -1);
            int inside = Cv2.CountNonZero(filled);
            if (inside == 0) return null;
            // 안쪽에서 글 마스크 밖의 받는 쪽 글자 색 픽셀을 셈 (몸의 흰 면이면 그림 선이 많음)
            using var inkBox = new Mat();
            using (var aBox = new Mat(a, bb)) Cv2.Threshold(aBox, inkBox, 127, 255, side.Light ? ThresholdTypes.Binary : ThresholdTypes.BinaryInv);
            using var maskBox = new Mat();
            using (var m = new Mat(textMask, bb)) Cv2.Dilate(m, maskBox, k15);
            Cv2.BitwiseNot(maskBox, maskBox);
            Cv2.BitwiseAnd(inkBox, maskBox, inkBox);
            Cv2.BitwiseAnd(inkBox, filled, inkBox);
            bubble = Cv2.CountNonZero(inkBox) <= ClosedStray * inside;
            return bubble ? filled : null;
        }
        finally { if (!bubble) filled.Dispose(); }
    }

    /// <summary>쪽 여백·칸 사이와 가는 목으로 이어진 풍선인지 (쪽 끝에 걸친 풍선 등)</summary>
    /// <remarks>목이 이어진 채로는 면이 여백까지 하나라 넓이·그림 선 몫을 못 넘음.
    /// 종이 면을 열어 가는 목을 끊고, 끊을 때 깎인 글 곁의 좁은 종이는 원래 종이를 따라 조금 되살려 다시 봄. 면이 볼 창 끝(쪽 끝 말고)에 닿으면 끝을 모르니 아님</remarks>
    /// <param name="r">블록 상자</param>
    /// <param name="near">블록 상자 안의 받는 쪽 먹 (3px 불림, r 크기)</param>
    /// <param name="interior">풍선이면 채운 안쪽 (box 크기)</param>
    /// <param name="box">안쪽의 자리</param>
    private static bool IsNeckedBubble(Mat a, Mat textMask, Side side, Rect r, Mat near, Mat k15, out Mat? interior, out Rect box)
    {
        interior = null; box = default;
        var page = new Rect(0, 0, a.Width, a.Height);
        int grow = NeckWindow * Math.Max(r.Width, r.Height);
        var win = new Rect(r.X - grow, r.Y - grow, r.Width + 2 * grow, r.Height + 2 * grow) & page;
        using var paper = new Mat(side.Paper, win);
        using var core = new Mat();
        // 쪽 밖은 종이가 아닌 것으로 침 (쪽 끝의 가는 흰 테도 끊기게)
        using (var k = Ellipse(NeckOpen)) Cv2.MorphologyEx(paper, core, MorphTypes.Open, k, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        using var labels = new Mat();
        if (Cv2.ConnectedComponents(core, labels, PixelConnectivity.Connectivity4, MatType.CV_32S) <= 1) return false;
        // 블록 먹에 닿은 면
        var ids = new HashSet<int>();
        var at = new Rect(r.X - win.X, r.Y - win.Y, r.Width, r.Height);
        using (var labelsHere = new Mat(labels, at))
            unsafe
            {
                for (int y = 0; y < at.Height; y++)
                {
                    byte* nr = (byte*)near.Ptr(y);
                    int* l = (int*)labelsHere.Ptr(y);
                    for (int x = 0; x < at.Width; x++)
                        if (nr[x] != 0 && l[x] > 0) ids.Add(l[x]);
                }
            }
        if (ids.Count == 0) return false;
        using var region = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        unsafe
        {
            for (int y = 0; y < win.Height; y++)
            {
                int* l = (int*)labels.Ptr(y);
                byte* rg = (byte*)region.Ptr(y);
                for (int x = 0; x < win.Width; x++)
                    if (l[x] > 0 && ids.Contains(l[x])) rg[x] = 255;
            }
        }
        using (var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3)))
            for (int i = 0; i < NeckRegrow; i++)
            {
                Cv2.Dilate(region, region, k3);
                Cv2.BitwiseAnd(region, paper, region);
            }
        if (TouchesInnerEdge(region, win, page)) return false;
        int area = Cv2.CountNonZero(region);
        if (area > ClosedBoxes * r.Width * r.Height || area > ClosedPage * a.Width * a.Height) return false;
        interior = FilledBubble(a, textMask, side, region, win, k15);
        if (interior == null) return false;
        box = win;
        return true;
    }

    /// <summary>닫힌 풍선의 안쪽에 절반 넘게 든 차이 덩어리들</summary>
    /// <remarks>종이 면이 아니라 풍선 안쪽으로 가림 (엇갈린 획의 회색 부스러기는 받고 테두리 밖 막대는 안 받음)</remarks>
    private static HashSet<int> InsideBubble(Mat labels, Mat interior, Rect box, int[] area)
    {
        var count = new Dictionary<int, int>();
        using var labelsBox = new Mat(labels, box);
        unsafe
        {
            for (int y = 0; y < box.Height; y++)
            {
                int* l = (int*)labelsBox.Ptr(y);
                byte* inside = (byte*)interior.Ptr(y);
                for (int x = 0; x < box.Width; x++)
                    if (l[x] > 0 && inside[x] != 0) count[l[x]] = count.GetValueOrDefault(l[x]) + 1;
            }
        }
        return [.. count.Where(kv => kv.Value * 2 >= area[kv.Key]).Select(kv => kv.Key)];
    }

    /// <summary>모은 덩어리들의 둘레 reach 안에 있는 다른 덩어리들</summary>
    /// <param name="labelsWin">볼 창의 덩어리 번호</param>
    /// <param name="inSet">작업용 표 (덩어리 수 크기)</param>
    private static HashSet<int> Around(Mat labelsWin, HashSet<int> cur, bool[] inSet, int reach)
    {
        Array.Clear(inSet);
        foreach (int k in cur) inSet[k] = true;
        using var apart = new Mat(labelsWin.Size(), MatType.CV_8UC1, Scalar.All(255));
        bool any = false;
        unsafe
        {
            int rows = labelsWin.Rows, cols = labelsWin.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labelsWin.Ptr(y);
                byte* ap = (byte*)apart.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (inSet[l[x]] && l[x] > 0) { ap[x] = 0; any = true; }
            }
        }
        var found = new HashSet<int>();
        if (!any) return found;
        using var dist = new Mat();
        Cv2.DistanceTransform(apart, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        unsafe
        {
            int rows = labelsWin.Rows, cols = labelsWin.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labelsWin.Ptr(y);
                float* d = (float*)dist.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && !inSet[l[x]] && d[x] <= reach) found.Add(l[x]);
            }
        }
        return found;
    }

    /// <summary>바꿀 픽셀 마스크: 받은 덩어리를 3px 불려 좁은 틈을 메우고, 못 받은 차이 덩어리의 둘레 1px은 뺌</summary>
    /// <remarks>못 받은 잔 부스러기(MinBlob 미만)는 빼지 않음 (받은 획에 붙으면 같이 듦)</remarks>
    private static Mat CopyMaskOf(Mat diff, Mat labels, bool[] taken, int[] area)
    {
        var keep = new Mat(diff.Size(), MatType.CV_8UC1, Scalar.All(0));
        if (!taken.Any(t => t)) return keep;
        using var left = new Mat(diff.Size(), MatType.CV_8UC1, Scalar.All(0));
        unsafe
        {
            int rows = labels.Rows, cols = labels.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labels.Ptr(y);
                byte* kp = (byte*)keep.Ptr(y);
                byte* lf = (byte*)left.Ptr(y);
                for (int x = 0; x < cols; x++)
                {
                    int k = l[x];
                    if (k == 0) continue;
                    if (taken[k]) kp[x] = 255;
                    else if (area[k] >= MinBlob) lf[x] = 255;
                }
            }
        }
        using var k7 = Ellipse(7);
        using var k5 = Ellipse(5);
        using var k3 = Ellipse(3);
        Cv2.Dilate(keep, keep, k7);
        // 불린 자리 사이 좁은 틈을 메움 (틈 픽셀만 받는 쪽 것으로 안 남게)
        Cv2.MorphologyEx(keep, keep, MorphTypes.Close, k5);
        Cv2.Dilate(left, left, k3);
        Cv2.BitwiseNot(left, left);
        Cv2.BitwiseAnd(keep, left, keep);
        return keep;
    }

    private static Mat Ellipse(int size) => Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(size, size));

    /// <summary>받는 쪽 그림에 주는 쪽 그림을 마스크 자리만 얹음 (가장자리는 마스크 안쪽으로 1px 흐림)</summary>
    /// <param name="basePage">받는 쪽 (제자리에서 고침)</param>
    /// <param name="donorPage">주는 쪽 (같은 크기)</param>
    /// <param name="copyMask">바꿀 픽셀 (CV_8UC1)</param>
    internal static void Paste(Mat basePage, Mat donorPage, Mat copyMask)
    {
        if (Cv2.CountNonZero(copyMask) == 0) return;
        Mat? converted = null;
        // 채널 수가 다르면 받는 쪽에 맞춤
        if (donorPage.Channels() != basePage.Channels())
        {
            converted = new Mat();
            Cv2.CvtColor(donorPage, converted, (donorPage.Channels(), basePage.Channels()) switch
            {
                (1, 3) => ColorConversionCodes.GRAY2BGR, (1, 4) => ColorConversionCodes.GRAY2BGRA, (3, 1) => ColorConversionCodes.BGR2GRAY,
                (3, 4) => ColorConversionCodes.BGR2BGRA, (4, 1) => ColorConversionCodes.BGRA2GRAY, _ => ColorConversionCodes.BGRA2BGR,
            });
        }
        try
        {
            var donor = converted ?? donorPage;
            using var alpha = new Mat();
            Cv2.GaussianBlur(copyMask, alpha, new Size(0, 0), 1.0);
            // 흐림은 마스크 안쪽으로만 (마스크 밖은 안 바꿈)
            Cv2.Min(alpha, copyMask, alpha);
            int ch = basePage.Channels();
            unsafe
            {
                int rows = basePage.Rows, cols = basePage.Cols;
                for (int y = 0; y < rows; y++)
                {
                    byte* al = (byte*)alpha.Ptr(y);
                    byte* pa = (byte*)basePage.Ptr(y);
                    byte* pb = (byte*)donor.Ptr(y);
                    for (int x = 0; x < cols; x++)
                    {
                        int w = al[x];
                        if (w == 0) continue;
                        for (int c = 0; c < ch; c++)
                        {
                            int i = x * ch + c;
                            pa[i] = (byte)((pb[i] * w + pa[i] * (255 - w) + 127) / 255);
                        }
                    }
                }
            }
        }
        finally { converted?.Dispose(); }
    }


    /// <summary>메울 때 둘레를 보는 반지름(px)</summary>
    private const int MendRadius = 5;

    /// <summary>메울 자리를 둘레 그림으로 메움 (Telea, 좁은 자리라 모델 없이)</summary>
    /// <param name="page">얹은 그림 (제자리에서 고침)</param>
    /// <param name="fill">메울 픽셀 (CV_8UC1)</param>
    internal static void Mend(Mat page, Mat fill)
    {
        // 메울 자리가 없거나 1·3채널 8비트가 아니면 그대로
        if (fill.Empty() || Cv2.CountNonZero(fill) == 0 || page.Depth() != MatType.CV_8U || page.Channels() is not (1 or 3)) return;
        using var hole = new Mat();
        using (var k5 = Ellipse(5)) Cv2.Dilate(fill, hole, k5);
        using var mended = new Mat();
        Cv2.Inpaint(page, hole, mended, MendRadius, InpaintTypes.Telea);
        mended.CopyTo(page, hole);
    }
}
