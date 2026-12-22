using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>Codex에 보내는 두 그림 (불투명 PNG)</summary>
/// <param name="CropPng">대상 크롭 (그림 1)</param>
/// <param name="CropW">보내는 크롭 폭 (OpenAI 한도로 줄인 뒤)</param>
/// <param name="CropH">보내는 크롭 높이</param>
/// <param name="CropSrcW">줄이기 전 크롭 폭 (Carrot이 그림 1 설명의 'Original page size'에 넣는 값)</param>
/// <param name="CropSrcH">줄이기 전 크롭 높이</param>
/// <param name="PagePng">대상을 표시한 쪽 그림 (그림 2)</param>
/// <param name="PageW">쪽 그림 폭</param>
/// <param name="PageH">쪽 그림 높이</param>
public sealed record SfxCodexImageSet(byte[] CropPng, int CropW, int CropH, int CropSrcW, int CropSrcH, byte[] PagePng, int PageW, int PageH)
{
    public string CropDataUrl => "data:image/png;base64," + Convert.ToBase64String(CropPng);
    public string PageDataUrl => "data:image/png;base64," + Convert.ToBase64String(PagePng);
}

/// <summary>효과음 번역 그림 짓기 (Carrot soundEffectTranslationImages + openai-vision-variant의 크기 규칙)</summary>
public static class SfxCodexImages
{
    private const int ContextPixels = 1280 * 720, ContextMaxSide = 1600, CropMinShort = 384, CropMaxLong = 1024, CropMaxUpscale = 12;
    private const int PatchSize = 32, PatchBudget = 10000, VisionMaxSide = 6000;
    private const double TintAlpha = 0.14;
    private static readonly Vec3b Tint = new(255, 218, 0), Outline = new(143, 45, 255);   // BGR — 하늘색 물들임·자홍 테

    /// <summary>입력: 원고 그림·효과음 상자·가리기 마스크 / 반환: 크롭(늘린 뒤 OpenAI 한도로 줄임)과 대상을 표시한 쪽 그림</summary>
    /// <param name="mask">보내기 전 가리기 (8UC1, 쪽 크기) — 두 그림을 원고로 지은 뒤 가린 자리에서 온 픽셀을 흰색으로 (Carrot registerImageRedactionCrop), 없으면 null</param>
    /// <exception cref="InvalidOperationException">그림이 비었거나 PNG를 못 지었거나 마스크 크기가 쪽과 다를 때</exception>
    public static SfxCodexImageSet Build(Mat page, SfxBox box, Mat? mask = null)
    {
        if (page.Empty()) throw new InvalidOperationException(Loc.T("효과음 번역 원본 그림을 읽지 못했다냥."));
        using var bgr = ToBgr(page);
        int w = bgr.Width, h = bgr.Height;

        var (cw, ch) = ContextSize(w, h);
        using var context = Resize(bgr, cw, ch);
        Highlight(context, ToPixels(box, cw, ch));
        if (mask != null && mask.Size() != bgr.Size()) throw new InvalidOperationException(Loc.T("가리기 그림의 크기가 다르다냥."));
        if (mask != null) Whiten(context, mask, new Rect(0, 0, w, h));

        var rect = Expand(ToPixels(box, w, h), w, h);
        using var raw = new Mat(bgr, rect);
        var (sw, sh) = CropSize(rect.Width, rect.Height);
        using var crop = Resize(raw, sw, sh);
        if (mask != null) Whiten(crop, mask, rect);   // 가린 뒤에 OpenAI 한도로 줄임
        var (vw, vh) = VisionSize(sw, sh);
        using var sent = Resize(crop, vw, vh);
        return new SfxCodexImageSet(Png(sent), vw, vh, sw, sh, Png(context), cw, ch);
    }

    /// <summary>입력: 쪽에서 지은 그림·쪽 마스크·그 그림이 온 쪽의 자리 / 기능: 가린 자리에서 온 픽셀을 흰색으로</summary>
    private static void Whiten(Mat derived, Mat mask, Rect source)
    {
        using var own = SfxMask.Derived(mask, source, derived.Width, derived.Height);
        SfxMask.ApplyWhite(derived, own);
    }

    /// <summary>입력: 0~1000 상자·그림 크기 / 반환: 픽셀 자리 — 왼쪽 위는 내림, 폭·높이는 올림, 2px 이상 (Carrot normalizedRegionToPixelRect)</summary>
    internal static Rect ToPixels(SfxBox box, int width, int height, int minSize = 2)
    {
        var b = box.Clamped();
        int pw = Math.Max(1, width), ph = Math.Max(1, height);
        int x = Math.Max(0, Math.Min(pw - 1, (int)Math.Floor(b.X / 1000 * pw)));
        int y = Math.Max(0, Math.Min(ph - 1, (int)Math.Floor(b.Y / 1000 * ph)));
        int rw = Math.Max(minSize, Math.Min(pw - x, (int)Math.Ceiling(b.W / 1000 * pw)));
        int rh = Math.Max(minSize, Math.Min(ph - y, (int)Math.Ceiling(b.H / 1000 * ph)));
        return new Rect(x, y, Math.Max(1, Math.Min(pw - x, rw)), Math.Max(1, Math.Min(ph - y, rh)));
    }

    /// <summary>입력: 대상 자리·쪽 크기 / 반환: 여백 max(12, 짧은 변 × 0.12)을 둔 크롭 자리 (쪽 안으로)</summary>
    internal static Rect Expand(Rect r, int pageW, int pageH)
    {
        int margin = Math.Max(12, (int)JsText.Round(Math.Min(r.Width, r.Height) * 0.12));
        int x = Math.Max(0, r.X - margin), y = Math.Max(0, r.Y - margin);
        int right = Math.Min(pageW, r.X + r.Width + margin), bottom = Math.Min(pageH, r.Y + r.Height + margin);
        return new Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
    }

    /// <summary>입력: 쪽 크기 / 반환: 쪽 그림 크기 — 1280×720 넓이·긴 변 1600 안으로 줄임 (안 늘림)</summary>
    internal static (int W, int H) ContextSize(int width, int height)
    {
        int w = Math.Max(1, width), h = Math.Max(1, height);
        double scale = Math.Min(1, Math.Min(Math.Sqrt(ContextPixels / ((double)w * h)), (double)ContextMaxSide / Math.Max(w, h)));
        return (Math.Max(1, (int)JsText.Round(w * scale)), Math.Max(1, (int)JsText.Round(h * scale)));
    }

    /// <summary>입력: 크롭 크기 / 반환: 짧은 변 384까지 늘림 (긴 변 1024·12배 한도, 안 줄임)</summary>
    internal static (int W, int H) CropSize(int width, int height)
    {
        int w = Math.Max(1, width), h = Math.Max(1, height);
        double scale = Math.Max(1, Math.Min(CropMaxUpscale, Math.Min((double)CropMinShort / Math.Min(w, h), (double)CropMaxLong / Math.Max(w, h))));
        return (Math.Max(1, (int)JsText.Round(w * scale)), Math.Max(1, (int)JsText.Round(h * scale)));
    }

    /// <summary>입력: 크롭 크기 / 반환: OpenAI 'original' 한도(32px 조각 1만 개·한 변 6000) 안의 크기 (Carrot calculateOpenAIOriginalDetailSize)</summary>
    internal static (int W, int H) VisionSize(int width, int height)
    {
        if (width == 0 || height == 0) return (width, height);
        double scale = Math.Min(1, Math.Min(Math.Min((double)VisionMaxSide / width, (double)VisionMaxSide / height),
            Math.Sqrt((double)PatchBudget * PatchSize * PatchSize / ((double)width * height))));
        int tw = Math.Max(1, (int)Math.Floor(width * scale)), th = Math.Max(1, (int)Math.Floor(height * scale));
        // 내림한 크기가 조각 수를 넘으면 0.1%씩 줄임
        while (tw > VisionMaxSide || th > VisionMaxSide || Patches(tw, th) > PatchBudget)
        {
            scale *= 0.999;
            tw = Math.Max(1, (int)Math.Floor(width * scale));
            th = Math.Max(1, (int)Math.Floor(height * scale));
        }
        return (tw, th);
    }

    private static long Patches(int w, int h) => (long)Math.Ceiling(w / (double)PatchSize) * (long)Math.Ceiling(h / (double)PatchSize);

    /// <summary>입력: 쪽 그림(BGR)·대상 자리 / 기능: 안을 하늘색 14%로 물들이고 바깥으로 자홍 테 (두께 max(4, 짧은 변 × 0.006))</summary>
    internal static unsafe void Highlight(Mat m, Rect target)
    {
        int w = m.Width, h = m.Height;
        int left = Clamp(target.X, 0, w - 1), top = Clamp(target.Y, 0, h - 1);
        int right = Clamp(target.X + target.Width - 1, left, w - 1), bottom = Clamp(target.Y + target.Height - 1, top, h - 1);
        for (int y = top; y <= bottom; y++)
        {
            byte* row = (byte*)m.Ptr(y);
            for (int x = left; x <= right; x++)
            {
                byte* q = row + x * 3;
                q[0] = Blend(q[0], Tint.Item0);
                q[1] = Blend(q[1], Tint.Item1);
                q[2] = Blend(q[2], Tint.Item2);
            }
        }
        int thick = Math.Max(4, (int)JsText.Round(Math.Min(w, h) * 0.006));
        for (int inset = 0; inset < thick; inset++)
            Border(m, w, h, left - inset, top - inset, right - left + 1 + inset * 2, bottom - top + 1 + inset * 2);
    }

    /// <summary>테 한 줄 (그림 밖은 가장자리로 당김 — Carrot paintBorder)</summary>
    private static unsafe void Border(Mat m, int w, int h, int x, int y, int rw, int rh)
    {
        int l = Clamp(x, 0, w - 1), t = Clamp(y, 0, h - 1);
        int r = Clamp(x + rw - 1, l, w - 1), b = Clamp(y + rh - 1, t, h - 1);
        byte* top = (byte*)m.Ptr(t), bottom = (byte*)m.Ptr(b);
        for (int i = l; i <= r; i++)
        {
            Paint(top + i * 3);
            Paint(bottom + i * 3);
        }
        for (int j = t; j <= b; j++)
        {
            byte* row = (byte*)m.Ptr(j);
            Paint(row + l * 3);
            Paint(row + r * 3);
        }
    }

    private static unsafe void Paint(byte* q)
    {
        q[0] = Outline.Item0;
        q[1] = Outline.Item1;
        q[2] = Outline.Item2;
    }

    private static int Clamp(int v, int min, int max) => Math.Min(max, Math.Max(min, v));
    private static byte Blend(byte b, byte o) => (byte)JsText.Round(b * (1 - TintAlpha) + o * TintAlpha);

    internal static Mat ToBgr(Mat page)
    {
        var bgr = new Mat();
        // 회색·투명도 있는 그림도 색 3채널로 (보내는 PNG는 불투명)
        if (page.Channels() == 1) Cv2.CvtColor(page, bgr, ColorConversionCodes.GRAY2BGR);
        else if (page.Channels() == 4) Cv2.CvtColor(page, bgr, ColorConversionCodes.BGRA2BGR);
        else page.CopyTo(bgr);
        return bgr;
    }

    /// <summary>입력: 그림·크기 / 반환: 그 크기의 새 그림 (늘릴 땐 Lanczos4, 줄일 땐 Area — Carrot의 'best'와 크기만 같음)</summary>
    private static Mat Resize(Mat src, int w, int h)
    {
        if (src.Width == w && src.Height == h) return src.Clone();
        var dst = new Mat();
        bool up = (long)w * h > (long)src.Width * src.Height;
        Cv2.Resize(src, dst, new Size(w, h), 0, 0, up ? InterpolationFlags.Lanczos4 : InterpolationFlags.Area);
        return dst;
    }

    private static byte[] Png(Mat m) =>
        Cv2.ImEncode(".png", m, out var buf) ? buf : throw new InvalidOperationException(Loc.T("효과음 번역 그림을 만들지 못했다냥."));
}
