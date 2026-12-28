using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>글자 블록이 말풍선(고르게 밝거나 고르게 어두운 바탕) 안의 글인지 가름 — 그림 위에 얹힌 효과음은 언어 판정에서 뺌</summary>
internal static class FlatBubbleFilter
{
    /// <summary>이 밝기 이상이면 흰 바탕, BlackLevel 이하면 검은 바탕</summary>
    internal const int WhiteLevel = 215, BlackLevel = 40;
    /// <summary>글자 획을 뺀 바탕 가운데 흰(또는 검은) 화소가 이만큼이면 말풍선</summary>
    internal const double FlatShare = 0.75;
    /// <summary>바탕 화소가 블록의 이만큼은 보여야 판단함</summary>
    internal const double MinBackground = 0.2;

    /// <summary>블록의 바탕이 말풍선처럼 고른지</summary>
    /// <param name="gray">블록 조각 (8UC1)</param>
    /// <param name="textMask">같은 크기의 글자 획 마스크 (8UC1, 0이 아니면 획)</param>
    /// <returns>획을 뺀 바탕의 대부분이 흰색이거나 검은색이면 true</returns>
    internal static bool InBubble(Mat gray, Mat textMask)
    {
        using var background = new Mat();
        Cv2.BitwiseNot(textMask, background);   // 획이 아닌 자리
        int visible = Cv2.CountNonZero(background);
        // 바탕이 거의 안 보이면 근거가 없음
        if (visible < gray.Rows * gray.Cols * MinBackground) return false;
        using var white = new Mat();
        using var black = new Mat();
        Cv2.Threshold(gray, white, WhiteLevel - 1, 255, ThresholdTypes.Binary);
        Cv2.Threshold(gray, black, BlackLevel, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(white, background, white);
        Cv2.BitwiseAnd(black, background, black);
        return Math.Max(Cv2.CountNonZero(white), Cv2.CountNonZero(black)) >= visible * FlatShare;
    }
}
