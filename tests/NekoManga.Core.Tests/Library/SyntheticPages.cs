using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>합성 만화 쪽 — 칸 틀, 칸마다 다른 톤·덩어리·선, 글자가 든 말풍선을 씨앗으로 그린다(실제 원고를 쓰지 않는다).
/// 그림(art)·칸 틀(layout)·글자(text)의 씨앗이 따로라 "같은 그림에 글자만 다른 쪽"(번역본), "칸 틀만 같은 다른 쪽"을 만들 수 있다.</summary>
internal static class SyntheticPages
{
    /// <summary>쪽 하나를 그린다. layout을 안 주면 art를 따른다.</summary>
    /// <param name="density">그림의 빽빽함(1 = 보통, 0.3쯤이면 선만 있는 성긴 쪽)</param>
    public static Mat Draw(int art, int? layout = null, int text = 0, bool verticalText = true, int width = 600, int height = 850, double density = 1.0)
    {
        var img = new Mat(height, width, MatType.CV_8UC1, new Scalar(255));
        var panels = layout == FourKoma ? FourKomaPanels(width, height) : Panels(layout ?? art, width, height);
        var rnd = new Random(art * 7919 + 13);
        foreach (var p in panels)
        {
            using var roi = new Mat(img, p);
            // 톤 바탕(스크린톤)이 깔린 칸
            if (rnd.NextDouble() < 0.35 * density) roi.SetTo(new Scalar(150 + rnd.Next(80)));
            // 어두운 덩어리(머리카락·옷·그림자)
            int blobs = (int)Math.Round((1 + rnd.Next(4)) * density);
            for (int i = 0; i < blobs; i++)
            {
                var center = new Point(rnd.Next(p.Width), rnd.Next(p.Height));
                var axes = new Size(p.Width / 10 + rnd.Next(Math.Max(1, p.Width / 4)), p.Height / 10 + rnd.Next(Math.Max(1, p.Height / 4)));
                Cv2.Ellipse(roi, center, axes, rnd.Next(180), 0, 360, new Scalar(rnd.Next(140)), -1);
            }
            // 선(윤곽·효과선)
            int lines = 3 + rnd.Next(6);
            for (int i = 0; i < lines; i++)
                Cv2.Line(roi, new Point(rnd.Next(p.Width), rnd.Next(p.Height)), new Point(rnd.Next(p.Width), rnd.Next(p.Height)), new Scalar(rnd.Next(60)), 1 + rnd.Next(3));
            Cv2.Rectangle(img, p, new Scalar(0), 3);
        }
        // 말풍선: 자리와 크기는 그림 씨앗, 글자는 글자 씨앗 (번역본은 글자만 다르다)
        var bubbleRnd = new Random(art * 104729 + 7);
        var textRnd = new Random(text * 31337 + 5);
        foreach (var p in panels)
        {
            int bubbles = bubbleRnd.Next(3);
            for (int i = 0; i < bubbles; i++)
            {
                int bw = Math.Max(24, p.Width / 5 + bubbleRnd.Next(Math.Max(1, p.Width / 6))), bh = Math.Max(30, p.Height / 4 + bubbleRnd.Next(Math.Max(1, p.Height / 6)));
                var center = new Point(p.X + bw / 2 + bubbleRnd.Next(Math.Max(1, p.Width - bw)), p.Y + bh / 2 + bubbleRnd.Next(Math.Max(1, p.Height - bh)));
                Cv2.Ellipse(img, center, new Size(bw / 2, bh / 2), 0, 0, 360, new Scalar(255), -1);
                Cv2.Ellipse(img, center, new Size(bw / 2, bh / 2), 0, 0, 360, new Scalar(0), 2);
                Lettering(img, new Rect(center.X - bw / 3, center.Y - bh / 3, bw * 2 / 3, bh * 2 / 3), textRnd, verticalText);
            }
        }
        return img;
    }

    /// <summary>layout 인자에 주면 네 칸 만화 틀(2열 × 4행, 모든 쪽이 똑같은 틀)로 그린다.</summary>
    public const int FourKoma = -4;

    /// <summary>글만 있는 쪽(후기·소설) — 같은 틀의 글 덩어리에 글자만 씨앗마다 다르다.</summary>
    public static Mat TextPage(int text, int width = 600, int height = 850)
    {
        var img = new Mat(height, width, MatType.CV_8UC1, new Scalar(255));
        Lettering(img, new Rect(width / 8, height / 10, width * 3 / 4, height * 4 / 5), new Random(text * 31337 + 5), vertical: false, step: 14);
        return img;
    }

    /// <summary>위 절반은 top, 아래 절반은 bottom인 쪽.</summary>
    public static Mat HalfAndHalf(Mat top, Mat bottom)
    {
        var img = top.Clone();
        var lower = new Rect(0, top.Rows / 2, top.Cols, top.Rows - top.Rows / 2);
        using var from = new Mat(bottom, lower);
        using var to = new Mat(img, lower);
        from.CopyTo(to);
        return img;
    }

    /// <summary>모자이크 검열(칸 평균으로 뭉갬).</summary>
    public static Mat Mosaic(Mat src, Rect area, int block = 14)
    {
        var img = src.Clone();
        using var roi = new Mat(img, area);
        using var small = new Mat();
        Cv2.Resize(roi, small, new Size(Math.Max(1, area.Width / block), Math.Max(1, area.Height / block)), 0, 0, InterpolationFlags.Area);
        using var back = new Mat();
        Cv2.Resize(small, back, area.Size, 0, 0, InterpolationFlags.Nearest);
        back.CopyTo(roi);
        return img;
    }

    /// <summary>검은 막대 검열 몇 개.</summary>
    public static Mat Bars(Mat src, int seed, int count = 4)
    {
        var img = src.Clone();
        var rnd = new Random(seed * 271 + 3);
        for (int i = 0; i < count; i++)
        {
            int w = src.Cols / 40 + rnd.Next(src.Cols / 40), h = src.Rows / 16 + rnd.Next(src.Rows / 16);
            Cv2.Rectangle(img, new Rect(rnd.Next(src.Cols - w), rnd.Next(src.Rows - h), w, h), new Scalar(0), -1);
        }
        return img;
    }

    /// <summary>크기를 바꾼 사본.</summary>
    public static Mat Resized(Mat src, double scale)
    {
        var img = new Mat();
        Cv2.Resize(src, img, new Size(), scale, scale, scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Cubic);
        return img;
    }

    /// <summary>JPEG으로 다시 압축했다 푼 사본.</summary>
    public static Mat Jpeg(Mat src, int quality)
    {
        Cv2.ImEncode(".jpg", src, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, quality));
        Assert.NotEmpty(bytes);
        return Cv2.ImDecode(bytes, ImreadModes.Grayscale);
    }

    /// <summary>밝기·대비를 바꾼 사본(gain × 값 + offset).</summary>
    public static Mat Toned(Mat src, double gain, double offset)
    {
        var img = new Mat();
        src.ConvertTo(img, MatType.CV_8UC1, gain, offset);
        return img;
    }

    /// <summary>앱과 같은 길로 지문을 뽑는다: 파일 바이트(기본 PNG) → 회색조로 풀기 → 지문.</summary>
    public static PageHash Hash(Mat img, string ext = ".png")
    {
        Assert.True(Cv2.ImEncode(ext, img, out var bytes));
        using var gray = ImgIo.DecodeGray(bytes, out int width, out int height);
        return PageHash.Compute(gray, width, height)!;
    }

    /// <summary>그리고 바로 지문을 뽑는다.</summary>
    public static PageHash HashOf(int art, int? layout = null, int text = 0, bool verticalText = true, double density = 1.0)
    {
        using var img = Draw(art, layout, text, verticalText, density: density);
        return Hash(img);
    }

    // ── 칸 틀 ──

    private static List<Rect> Panels(int seed, int width, int height)
    {
        var rnd = new Random(seed * 48271 + 11);
        int margin = width / 22, gutter = width / 45;
        int rows = 2 + rnd.Next(3);
        var panels = new List<Rect>();
        int top = margin, usable = height - 2 * margin - (rows - 1) * gutter;
        var weights = Enumerable.Range(0, rows).Select(_ => 0.6 + rnd.NextDouble()).ToArray();
        double total = weights.Sum();
        for (int r = 0; r < rows; r++)
        {
            int h = r == rows - 1 ? height - margin - top : (int)(usable * weights[r] / total);
            int cols = 1 + rnd.Next(3);
            int left = margin, usableW = width - 2 * margin - (cols - 1) * gutter;
            var cw = Enumerable.Range(0, cols).Select(_ => 0.6 + rnd.NextDouble()).ToArray();
            double cwTotal = cw.Sum();
            for (int c = 0; c < cols; c++)
            {
                int w = c == cols - 1 ? width - margin - left : (int)(usableW * cw[c] / cwTotal);
                panels.Add(new Rect(left, top, w, h));
                left += w + gutter;
            }
            top += h + gutter;
        }
        return panels;
    }

    private static List<Rect> FourKomaPanels(int width, int height)
    {
        int margin = width / 16, gutter = width / 30;
        int w = (width - 2 * margin - gutter) / 2, h = (height - 2 * margin - 3 * gutter) / 4;
        var panels = new List<Rect>();
        for (int c = 0; c < 2; c++)
            for (int r = 0; r < 4; r++)
                panels.Add(new Rect(margin + c * (w + gutter), margin + r * (h + gutter), w, h));
        return panels;
    }

    /// <summary>글자 흉내: 세로쓰기는 위에서 아래로 내려가는 줄들, 가로쓰기는 옆으로 가는 줄들에 작은 획을 찍는다.</summary>
    private static void Lettering(Mat img, Rect area, Random rnd, bool vertical, int step = 9)
    {
        area = area.Intersect(new Rect(0, 0, img.Cols, img.Rows));
        if (area.Width < step || area.Height < step) return;
        int lines = (vertical ? area.Width : area.Height) / step, cells = (vertical ? area.Height : area.Width) / step;
        for (int line = 0; line < lines; line++)
        {
            int length = cells / 2 + rnd.Next(cells / 2 + 1);
            for (int k = 0; k < length; k++)
            {
                if (rnd.Next(6) == 0) continue;   // 띄어쓰기
                int x = vertical ? area.Right - (line + 1) * step : area.X + k * step;
                int y = vertical ? area.Y + k * step : area.Y + line * step;
                var glyph = new Rect(x + 1 + rnd.Next(2), y + 1 + rnd.Next(2), step - 4 + rnd.Next(2), step - 4 + rnd.Next(2));
                Cv2.Rectangle(img, glyph, new Scalar(0), rnd.Next(2) == 0 ? -1 : 1);
            }
        }
    }
}
