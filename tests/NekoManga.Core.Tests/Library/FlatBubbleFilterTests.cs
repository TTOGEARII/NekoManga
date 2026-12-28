using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>FlatBubbleFilter — 글자 블록이 말풍선(고른 바탕) 안의 글인지, 그림 위에 얹힌 효과음인지 가름. 손으로 만든 작은 그림만 씀(파일·모델 없음).
/// 효과음을 말풍선 글로 세면 번역본에 남은 일본어 효과음 때문에 언어가 섞인 것으로 읽힘.</summary>
public class FlatBubbleFilterTests
{
    /// <summary>바탕 밝기 fill의 조각에 글자 획(값 ink)을 몇 줄 그리고, 그 획 자리의 마스크를 같이 돌려줌</summary>
    private static (Mat Gray, Mat Mask) Block(byte fill, byte ink, Action<Mat>? paint = null)
    {
        var gray = new Mat(120, 200, MatType.CV_8UC1, new Scalar(fill));
        paint?.Invoke(gray);
        var mask = new Mat(120, 200, MatType.CV_8UC1, new Scalar(0));
        for (int row = 0; row < 3; row++)
        {
            var stroke = new Rect(30, 25 + row * 28, 140, 12);
            Cv2.Rectangle(gray, stroke, new Scalar(ink), -1);
            Cv2.Rectangle(mask, stroke, new Scalar(255), -1);
        }
        return (gray, mask);
    }

    private static bool InBubble((Mat Gray, Mat Mask) block)
    {
        using (block.Gray) using (block.Mask) return FlatBubbleFilter.InBubble(block.Gray, block.Mask);
    }

    [Fact]
    public void TextOnAWhiteBubble_IsBubbleText()
    {
        Assert.True(InBubble(Block(fill: 255, ink: 0)));
    }

    [Fact]
    public void TextOnAWhiteBubble_WithTheBubblesOutlineInTheCorners_IsStillBubbleText()
    {
        // 블록 상자의 귀퉁이에 풍선 테두리와 바깥 그림이 조금 걸침
        Assert.True(InBubble(Block(255, 0, g =>
        {
            Cv2.Rectangle(g, new Rect(0, 0, 18, 18), new Scalar(90), -1);
            Cv2.Rectangle(g, new Rect(182, 102, 18, 18), new Scalar(40), -1);
        })));
    }

    [Fact]
    public void WhiteTextOnABlackBubble_IsBubbleText()
    {
        Assert.True(InBubble(Block(fill: 8, ink: 250)));
    }

    [Fact]
    public void TextDrawnOverArtwork_IsNotBubbleText()
    {
        // 효과음: 바탕이 톤·그림이라 밝기가 고르지 않음
        Assert.False(InBubble(Block(128, 0, g =>
        {
            for (int x = 0; x < 200; x += 20) Cv2.Rectangle(g, new Rect(x, 0, 10, 120), new Scalar(x % 40 == 0 ? 60 : 200), -1);
        })));
    }

    [Fact]
    public void TextOnAFlatGrayTone_IsNotBubbleText()
    {
        // 회색 톤 위의 글자(효과음·배경 글)는 말풍선이 아님
        Assert.False(InBubble(Block(fill: 150, ink: 0)));
    }

    [Fact]
    public void TextHalfOnWhiteHalfOnArtwork_IsNotBubbleText()
    {
        // 흰 자리가 절반쯤이면 풍선 밖으로 걸친 글자(효과음) — 바탕의 대부분이 고르지 않음
        Assert.False(InBubble(Block(255, 0, g => Cv2.Rectangle(g, new Rect(0, 0, 110, 120), new Scalar(120), -1))));
    }

    [Fact]
    public void BlockThatIsAllText_IsNotBubbleText()
    {
        // 바탕이 안 보이면(마스크가 다 덮음) 판단할 근거가 없음 — 세지 않음
        using var gray = new Mat(40, 40, MatType.CV_8UC1, new Scalar(0));
        using var mask = new Mat(40, 40, MatType.CV_8UC1, new Scalar(255));

        Assert.False(FlatBubbleFilter.InBubble(gray, mask));
    }
}
