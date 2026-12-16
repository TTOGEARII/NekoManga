using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>받은 효과음 그림의 단색 바탕을 걷어 투명한 레이어로 만듦 (Carrot removeLetteringMatte·assertTransparentLettering 그대로)</summary>
internal static class SfxLayerKey
{
    /// <summary>레이어 PNG의 용량 한도</summary>
    internal const int MaxPngBytes = 5_999_980;

    private const int MinStrength = 96;
    private const double MinAlpha = 0.12;

    /// <summary>단색 바탕을 걷음</summary>
    /// <param name="image">받은 그림 (BGR 또는 BGRA)</param>
    /// <param name="matteChannel">바탕 채널 (0=R 1=G 2=B)</param>
    /// <returns>BGRA 레이어 (부르는 쪽이 해제)</returns>
    /// <exception cref="SfxDrawException">그림이 비었거나 바탕을 못 찾았거나 글자·투명 바탕 가운데 하나가 없음</exception>
    internal static Mat Key(Mat image, int matteChannel)
    {
        if (image.Empty()) throw new SfxDrawException(Loc.T("받은 효과음 그림이 비었다냥."));
        var bgra = new Mat();
        try
        {
            if (image.Channels() == 4) image.CopyTo(bgra);
            else Cv2.CvtColor(image, bgra, image.Channels() == 1 ? ColorConversionCodes.GRAY2BGRA : ColorConversionCodes.BGR2BGRA);
            if (bgra.Depth() != MatType.CV_8U) throw new SfxDrawException(Loc.T("받은 효과음 그림이 비었다냥."));
            Remove(bgra, matteChannel);
            return bgra;
        }
        catch
        {
            bgra.Dispose();
            throw;
        }
    }

    /// <summary>레이어를 PNG로 묶음</summary>
    /// <exception cref="SfxDrawException">용량 한도를 넘음</exception>
    internal static byte[] Encode(Mat bgra, int maxBytes = MaxPngBytes)
    {
        Cv2.ImEncode(".png", bgra, out var bytes);
        if (bytes.Length > maxBytes) throw new SfxDrawException(Loc.T("효과음 그림이 저장 한도를 넘었다냥."));
        return bytes;
    }

    /// <summary>바탕색을 귀퉁이에서 읽어 픽셀마다 알파를 매기고 섞인 바탕색을 뺌</summary>
    private static unsafe void Remove(Mat bgra, int matteChannel)
    {
        // BGRA에서의 채널 자리
        int c = 2 - matteChannel, o1 = c == 0 ? 1 : 0, o2 = c == 2 ? 1 : 2;
        int w = bgra.Cols, h = bgra.Rows;
        byte* data = bgra.DataPointer;
        long step = bgra.Step();
        byte* Px(int x, int y) => data + y * step + x * 4L;

        // 알파가 있는 귀퉁이 가운데 바탕 기운이 가장 센 것 (같으면 왼쪽 위부터)
        byte* corner = null;
        int best = int.MinValue;
        foreach (var (x, y) in new[] { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1) })
        {
            byte* p = Px(x, y);
            if (p[3] == 0) continue;
            int excess = p[c] - Math.Max(p[o1], p[o2]);
            if (excess > best) { best = excess; corner = p; }
        }
        int[] matte = corner == null ? [0, 0, 0] : [corner[0], corner[1], corner[2]];
        int strength = matte[c] - Math.Max(matte[o1], matte[o2]);

        bool transparent = false, visible = false;
        if (strength < MinStrength)
        {
            // 바탕색이 없으면 이미 투명한 그림일 때만 그대로 씀
            for (int y = 0; y < h; y++)
            {
                byte* p = Px(0, y);
                for (int x = 0; x < w; x++, p += 4) { transparent |= p[3] == 0; visible |= p[3] > 127; }
            }
            if (!transparent) throw new SfxDrawException(Loc.T("효과음 그림의 단색 바탕을 못 찾았다냥."));
        }
        else
        {
            for (int y = 0; y < h; y++)
            {
                byte* p = Px(0, y);
                for (int x = 0; x < w; x++, p += 4)
                {
                    int excess = Math.Max(0, p[c] - Math.Max(p[o1], p[o2]));
                    double raw = Math.Max(0, 1 - (double)excess / strength);
                    double alpha = raw < MinAlpha ? 0 : raw;
                    int a = (int)Math.Floor(p[3] * alpha + 0.5);
                    if (a == 0)
                    {
                        p[0] = p[1] = p[2] = p[3] = 0;
                        transparent = true;
                        continue;
                    }
                    p[3] = (byte)a;
                    // 섞여 든 바탕색을 빼 글자색을 되돌림
                    for (int k = 0; k < 3; k++)
                        p[k] = (byte)Math.Clamp((int)Math.Floor((p[k] - matte[k] * (1 - alpha)) / alpha + 0.5), 0, 255);
                    visible |= a > 127;
                }
            }
        }
        if (!transparent || !visible) throw new SfxDrawException(Loc.T("효과음 그림에 투명한 바탕과 글자가 둘 다 있어야 한다냥."));
    }
}
