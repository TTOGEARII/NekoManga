using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoManga.Core;
using OpenCvSharp;

namespace NekoManga.App;

/// <summary>목록에 보일 작은 그림을 만듦 (webp도 읽게 OpenCV로 풂 — 뒤 스레드에서 불러도 됨)</summary>
internal static class Pictures
{
    /// <summary>입력: 그림 파일·보일 높이 / 반환: 그 높이로 줄인 그림 (못 읽으면 null)</summary>
    internal static BitmapSource? FromFile(string path, int height)
    {
        try
        {
            using var img = ImgIo.Read(path, ImreadModes.ReducedColor2);   // 절반 크기로 풂 (작게 보일 그림)
            return Sized(img, height);
        }
        catch { return null; }   // 그림 하나를 못 읽어도 줄은 그대로 보임
    }

    /// <summary>입력: 그림 파일의 바이트·가장 큰 높이 / 반환: 그 높이 안으로 줄인 그림 (작은 그림은 그대로, 못 풀면 null)</summary>
    internal static BitmapSource? FromBytes(byte[] bytes, int maxHeight)
    {
        try
        {
            using var img = ImgIo.Decode(bytes);
            return Sized(img, Math.Min(maxHeight, img.Height));
        }
        catch { return null; }
    }

    /// <summary>입력: 그림·높이 / 반환: 그 높이의 그림 (빈 그림이면 null)</summary>
    private static BitmapSource? Sized(Mat img, int height)
    {
        if (img.Empty()) return null;
        using var sized = new Mat();
        Cv2.Resize(img, sized, new OpenCvSharp.Size(Math.Max(1, (int)Math.Round((double)img.Width * height / img.Height)), height), 0, 0, InterpolationFlags.Area);
        int stride = (int)sized.Step();
        var pixels = new byte[stride * sized.Height];
        Marshal.Copy(sized.Data, pixels, 0, pixels.Length);
        var bmp = BitmapSource.Create(sized.Width, sized.Height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }
}
