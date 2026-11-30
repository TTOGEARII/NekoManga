using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>글자 읽기 엔진 공통 꼴. 조각들을 받아 같은 차례로 글을 돌려줌 (못 읽은 조각은 "")</summary>
public interface ITextRecognizer
{
    /// <summary>모델 파일이 다 있는지</summary>
    bool IsReady { get; }

    /// <summary>조각들을 한 번에 읽음</summary>
    /// <param name="crops">말풍선 블록 조각들 (BGR)</param>
    /// <returns>조각마다 읽은 글</returns>
    string[] RecognizeBatch(IReadOnlyList<Mat> crops);
}

/// <summary>엔진들이 같이 쓰는 조각 풀기. BGR·회색·BGRA 조각을 RGB 바이트(행 우선)로 바꿈 (쪽 그림의 일부일 수 있어 줄마다 읽음)</summary>
internal static class OcrCrop
{
    /// <summary>조각 하나를 RGB 바이트로 바꿈</summary>
    /// <param name="crop">조각 (BGR·회색·BGRA)</param>
    /// <returns>RGB 바이트(행 우선)와 너비·높이</returns>
    public static (byte[] Rgb, int W, int H) ToRgb(Mat crop)
    {
        Mat? converted = null;
        // 회색·BGRA면 BGR로 바꿔 둠
        if (crop.Type() != MatType.CV_8UC3)
        {
            converted = new Mat();
            Cv2.CvtColor(crop, converted, crop.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
        }
        try
        {
            var bgr = converted ?? crop;
            int w = bgr.Width, h = bgr.Height;
            var rgb = new byte[w * h * 3];
            unsafe
            {
                for (int y = 0; y < h; y++)
                {
                    byte* row = (byte*)bgr.Ptr(y);
                    int o = y * w * 3;
                    for (int x = 0; x < w; x++, o += 3)
                    {
                        rgb[o] = row[x * 3 + 2];
                        rgb[o + 1] = row[x * 3 + 1];
                        rgb[o + 2] = row[x * 3];
                    }
                }
            }
            return (rgb, w, h);
        }
        finally
        {
            converted?.Dispose();
        }
    }
}
