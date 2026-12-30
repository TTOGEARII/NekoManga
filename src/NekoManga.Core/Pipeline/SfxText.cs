#pragma warning disable CA1416   // GDI+는 Windows 전용 (앱이 Windows 전용)
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using OpenCvSharp;
using Point = OpenCvSharp.Point;

namespace NekoManga.Core.Pipeline;

/// <summary>글꼴로 그리는 효과음 블록 — 쓸 생성 그림이 없는 블록의 번역 글을 상자에 맞춰 투명 조각으로 그림 (Carrot OverlayText의 효과음 기본값)</summary>
/// <remarks>가운데 정렬·줄 간격 1.18·안쪽 여백 0·상자에 들어가는 가장 큰 크기(10~256px)·글자 #111111·외곽선 #ffffff. 글꼴은 식자 글꼴 설정, 굵기는 보통</remarks>
internal static class SfxText
{
    /// <summary>읽을 수 있는 최소 크기 — 이 크기로도 안 들어가면 넘친 채 그림</summary>
    internal const int MinSize = 10;
    /// <summary>맞춤 크기의 상한</summary>
    internal const int MaxSize = 256;
    /// <summary>줄 높이 ÷ 글자 크기</summary>
    internal const double LineHeight = 1.18;
    /// <summary>세로 열 폭 ÷ 글자 크기 (열 수 어림·크기 상한)</summary>
    internal const double ColumnPitch = 1.15;
    private const string DefaultFont = "Malgun Gothic";
    private static readonly Color Ink = Color.FromArgb(0x11, 0x11, 0x11), Halo = Color.White;

    /// <summary>글 크기 어림 (Carrot estimateFontSizePx) — 세로로 그릴지 정할 때만 씀</summary>
    /// <returns>12~40px</returns>
    internal static int EstimateSize(string text, double widthPx, double heightPx)
    {
        int len = Math.Max(1, text.Length);
        int perLine = Math.Max(4, (int)Math.Floor(widthPx / 20));
        int lines = (int)Math.Ceiling(len / (double)perLine);
        double byHeight = Math.Floor(heightPx / (lines * 1.2)), byWidth = Math.Floor(widthPx / Math.Min(12, Math.Max(4, len)));
        return (int)Math.Clamp(Math.Min(Math.Min(byHeight, byWidth), 40), 12, 72);
    }

    /// <summary>세로로 그릴지 (Carrot resolveInitialRenderDirection: 원문이 세로이고 어림한 열이 둘 이하)</summary>
    internal static bool IsVertical(SfxBlock b, string text, double widthPx, double heightPx) =>
        b.Direction == "vertical" && Math.Max(1, Math.Floor(widthPx / Math.Max(1, EstimateSize(text, widthPx, heightPx) * ColumnPitch) + 0.5)) <= 2;

    /// <summary>외곽선이 글자 밖으로 보이는 폭 (Carrot: 크기의 5.5%, 0.35~4px, 0.1 단위)</summary>
    internal static double OutlinePx(double size) => Math.Floor(Math.Min(4, Math.Max(0.35, size * 0.055)) * 10 + 0.5) / 10;

    /// <summary>상자에 들어가는 가장 큰 글자 크기</summary>
    /// <returns>10~256px (10px로도 안 들어가면 10)</returns>
    internal static int FitSize(string text, bool vertical, double w, double h, string? fontFamily)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        return FitSize(g, TextRenderer.ResolveFamily(fontFamily ?? DefaultFont), text, vertical, w, h);
    }

    private static int FitSize(Graphics g, FontFamily family, string text, bool vertical, double w, double h)
    {
        int hi = (int)Math.Clamp(Math.Max(Math.Max(MinSize, Math.Floor(h / LineHeight)), vertical ? Math.Floor(w / ColumnPitch) : MaxSize), MinSize, MaxSize);
        int lo = MinSize;
        if (!Fits(g, family, text, vertical, lo, w, h)) return MinSize;
        // 들어가는 가장 큰 크기를 반씩 좁혀 찾음
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Fits(g, family, text, vertical, mid, w, h)) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    private static bool Fits(Graphics g, FontFamily family, string text, bool vertical, int size, double w, double h)
    {
        const double slack = 0.01;
        if (vertical)
        {
            var columns = Columns(text, size, h);
            return columns != null && columns.Count * size * LineHeight <= w + slack;
        }
        using var font = FontOf(family, size);
        // 낱말을 끊지 않고 들어가야 맞는 크기 (끊어서 키우지 않음)
        var lines = Wrap(g, font, text, w, breakWords: false);
        return lines.Count * size * LineHeight <= h + slack && lines.All(l => Width(g, font, l) <= w + slack);
    }

    /// <summary>블록의 번역 글을 투명 조각으로 그림</summary>
    /// <param name="pageW">식자 전 원고의 폭 (px)</param>
    /// <param name="fontFamily">글꼴 이름, 없으면 맑은 고딕</param>
    /// <returns>조각(BGRA, 호출자가 해제)과 그 왼쪽 위 (쪽 좌표, 쪽 안쪽만), 글이 비었거나 쪽 밖이면 null</returns>
    internal static (Mat Piece, Point At)? Render(SfxBlock b, int pageW, int pageH, string? fontFamily)
    {
        string text = (b.Translation ?? "").Replace("\r\n", "\n").Trim();
        double x = b.Box.X * pageW / 1000, y = b.Box.Y * pageH / 1000, w = b.Box.W * pageW / 1000, h = b.Box.H * pageH / 1000;
        if (text.Length == 0 || !new[] { x, y, w, h }.All(v => double.IsFinite(v) && Math.Abs(v) <= 1e7) || w <= 0 || h <= 0) return null;
        var family = TextRenderer.ResolveFamily(fontFamily ?? DefaultFont);
        bool vertical = IsVertical(b, text, w, h);
        using var path = new GraphicsPath();
        int size;
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
        {
            size = FitSize(g, family, text, vertical, w, h);
            using var font = FontOf(family, size);
            var style = font.Style;
            // 글자 칸(오름 + 내림)을 줄 가운데에 둠
            float cell = (float)size * (family.GetCellAscent(style) + family.GetCellDescent(style)) / family.GetEmHeight(style);
            if (vertical)
            {
                // 글자를 위에서 아래로 쌓고 열은 오른쪽에서 왼쪽으로
                var columns = Columns(text, size, h) ?? Columns(text, size, double.MaxValue)!;
                double pitch = size * LineHeight, right = x + (w + columns.Count * pitch) / 2;
                for (int c = 0; c < columns.Count; c++)
                {
                    double center = right - (c + 0.5) * pitch, top = y + (h - columns[c].Length * (double)size) / 2;
                    for (int i = 0; i < columns[c].Length; i++)
                    {
                        string ch = columns[c][i];
                        path.AddString(ch, family, (int)style, size, new PointF((float)(center - Width(g, font, ch) / 2), (float)(top + i * (double)size + (size - cell) / 2)), Typo);
                    }
                }
            }
            else
            {
                // 가장 작은 크기로도 낱말이 폭을 넘으면 그때만 글자에서 끊음
                var lines = Wrap(g, font, text, w, breakWords: false);
                if (lines.Any(l => Width(g, font, l) > w)) lines = Wrap(g, font, text, w, breakWords: true);
                double advance = size * LineHeight, top = y + (h - lines.Count * advance) / 2;
                for (int i = 0; i < lines.Count; i++)
                    path.AddString(lines[i], family, (int)style, size,
                        new PointF((float)(x + (w - Width(g, font, lines[i])) / 2), (float)(top + i * advance + (advance - cell) / 2)), Typo);
            }
        }
        float ring = (float)OutlinePx(size);
        var bounds = path.GetBounds();
        if (bounds.Width <= 0 || bounds.Height <= 0) return null;
        bounds.Inflate(ring + 2, ring + 2);
        // 쪽 안쪽만 그림
        int left = Math.Max(0, (int)Math.Floor(bounds.Left)), top2 = Math.Max(0, (int)Math.Floor(bounds.Top));
        int rightPx = Math.Min(pageW, (int)Math.Ceiling(bounds.Right)), bottom = Math.Min(pageH, (int)Math.Ceiling(bounds.Bottom));
        if (rightPx <= left || bottom <= top2) return null;
        using var bmp = new Bitmap(rightPx - left, bottom - top2, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(-left, -top2);
            // 펜은 윤곽에 걸쳐 절반만 밖으로 보이므로 2배
            using (var halo = new Pen(Halo, 2 * ring) { LineJoin = LineJoin.Round }) g.DrawPath(halo, path);
            using var ink = new SolidBrush(Ink);
            g.FillPath(ink, path);
        }
        return (ToMat(bmp), new Point(left, top2));
    }

    private static StringFormat Typo => t_typo ??= StringFormat.GenericTypographic;   // 스레드마다 하나 (GDI+ 객체는 두 스레드가 같이 못 씀)
    [ThreadStatic] private static StringFormat? t_typo;

    /// <summary>그 크기의 글꼴 (보통 굵기, 그 글꼴에 없으면 있는 것)</summary>
    private static Font FontOf(FontFamily family, int size)
    {
        var style = new[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }.First(family.IsStyleAvailable);
        return new Font(family, size, style, GraphicsUnit.Pixel);
    }

    private static float Width(Graphics g, Font font, string t) => g.MeasureString(t, font, PointF.Empty, Typo).Width;

    /// <summary>폭에 맞춰 줄을 나눔 — 어절(공백)에서 꺾고, breakWords면 폭을 넘는 어절만 글자에서 꺾음</summary>
    private static List<string> Wrap(Graphics g, Font font, string text, double maxWidth, bool breakWords)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            string line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string joined = line.Length == 0 ? word : line + " " + word;
                if (Width(g, font, joined) <= maxWidth) { line = joined; continue; }
                if (line.Length > 0) lines.Add(line);
                line = word;
                // 어절 하나가 줄보다 길면 들어가는 만큼씩 끊음 (줄마다 한 글자는 둠)
                while (breakWords && line.Length > 1 && Width(g, font, line) > maxWidth)
                {
                    int take = line.Length - 1;
                    while (take > 1 && Width(g, font, line[..take]) > maxWidth) take--;
                    lines.Add(line[..take]);
                    line = line[take..];
                }
            }
            lines.Add(line);
        }
        return lines;
    }

    /// <summary>세로 열로 나눔 — 줄바꿈마다 새 열, 열마다 높이에 들어가는 글자 수만큼 (공백은 뺌)</summary>
    /// <returns>열마다의 글자들, 한 글자도 안 들어가면 null</returns>
    private static List<string[]>? Columns(string text, int size, double h)
    {
        int perColumn = h == double.MaxValue ? int.MaxValue : (int)Math.Floor(h / size);
        if (perColumn < 1) return null;
        var columns = new List<string[]>();
        foreach (var segment in text.Split('\n'))
        {
            var glyphs = Glyphs(segment);
            for (int i = 0; i < glyphs.Count; i += perColumn) columns.Add([.. glyphs.Skip(i).Take(perColumn)]);
        }
        return columns.Count > 0 ? columns : null;
    }

    /// <summary>글자 낱개 (서로게이트 쌍·결합 문자는 한 덩이, 공백은 뺌)</summary>
    private static List<string> Glyphs(string s)
    {
        var list = new List<string>();
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext())
            if (!string.IsNullOrWhiteSpace((string)e.Current)) list.Add((string)e.Current);
        return list;
    }

    /// <summary>GDI+ Bitmap(32bppArgb)을 Mat(BGRA)으로 바꿈</summary>
    private static unsafe Mat ToMat(Bitmap bmp)
    {
        var mat = new Mat(bmp.Height, bmp.Width, MatType.CV_8UC4);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            long step = mat.Step();
            int rowBytes = bmp.Width * 4;
            for (int y = 0; y < bmp.Height; y++)
                Buffer.MemoryCopy((void*)(data.Scan0 + y * data.Stride), (void*)(mat.DataPointer + y * step), rowBytes, rowBytes);
        }
        finally { bmp.UnlockBits(data); }
        return mat;
    }
}
