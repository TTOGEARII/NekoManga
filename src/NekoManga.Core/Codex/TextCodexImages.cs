using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>제목·그림 속 글 Codex 번역에 보내는 두 그림 (불투명 PNG)</summary>
/// <param name="CropPng">자리 조각 (그림 1 — 여백 없음, OpenAI 한도로만 줄임)</param>
/// <param name="SentW">보내는 조각 폭</param>
/// <param name="SentH">보내는 조각 높이</param>
/// <param name="Crop">조각이 온 쪽 픽셀 자리 (줄이기 전 크기)</param>
/// <param name="PagePng">쪽 원래 크기 그림 (그림 2)</param>
/// <param name="PageW">쪽 폭</param>
/// <param name="PageH">쪽 높이</param>
public sealed record TextCodexImageSet(byte[] CropPng, int SentW, int SentH, Rect Crop, byte[] PagePng, int PageW, int PageH);

/// <summary>제목·그림 속 글 번역 그림 짓기 (Carrot 영역 번역 — createRegionCropPage·openai-vision-variant·full-page-context)</summary>
public static class TextCodexImages
{
    private const int CropMinSide = 8;

    /// <summary>입력: 원고 그림·글 상자(쪽 0~1000)·가리기 마스크 / 반환: 여백 없는 자리 조각(최소 8px, OpenAI 한도로만 줄임)과 원래 크기의 쪽 그림</summary>
    /// <param name="mask">보내기 전 가리기 (8UC1, 쪽 크기) — 늘리거나 줄이기 전에 가린 픽셀을 흰색으로, 없으면 null</param>
    /// <exception cref="InvalidOperationException">그림이 비었거나 PNG를 못 지었거나 마스크 크기가 쪽과 다를 때</exception>
    public static TextCodexImageSet Build(Mat page, SfxBox box, Mat? mask = null)
    {
        if (page.Empty()) throw new InvalidOperationException(Loc.T("제목·글 번역 원본 그림을 읽지 못했다냥."));
        using var bgr = SfxCodexImages.ToBgr(page);
        if (mask != null && mask.Size() != bgr.Size()) throw new InvalidOperationException(Loc.T("가리기 그림의 크기가 다르다냥."));
        // 원래 크기에서 칠하니 줄인 조각의 둘레로 가린 그림이 섞여 나가지 않음
        if (mask != null) SfxMask.ApplyWhite(bgr, mask);

        var rect = SfxCodexImages.ToPixels(box, bgr.Width, bgr.Height, CropMinSide);
        var (sw, sh) = SfxCodexImages.VisionSize(rect.Width, rect.Height);
        using var crop = new Mat(bgr, rect);
        using var sent = new Mat();
        // OpenAI 한도로 줄이기만 함 (한도 안이면 같은 크기라 그대로 베낌)
        Cv2.Resize(crop, sent, new Size(sw, sh), 0, 0, InterpolationFlags.Area);
        return new TextCodexImageSet(Png(sent), sw, sh, rect, Png(bgr), bgr.Width, bgr.Height);
    }

    private static byte[] Png(Mat m) =>
        Cv2.ImEncode(".png", m, out var buf) ? buf : throw new InvalidOperationException(Loc.T("제목·글 번역 그림을 만들지 못했다냥."));
}
