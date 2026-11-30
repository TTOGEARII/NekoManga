using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FlowDirection = System.Windows.FlowDirection;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using FontFamily = System.Windows.Media.FontFamily;
using NekoManga.Core;

namespace NekoManga.App;

/// <summary>설치·업데이트 적용 스플래시 프레임을 그림 (앱과 같은 만화 원고풍)</summary>
/// <remarks>생성: `NekoManga.exe --gen-splash &lt;출력폴더&gt;` → update/·setup/ 프레임 PNG → `tools/make-splash-gif.py`로 GIF 조립</remarks>
public static class SplashArt
{
    public const int W = 480, H = 300, Frames = 24;
    private static readonly Color InkC = (Color)ColorConverter.ConvertFromString("#111111");
    private static readonly Color HintC = (Color)ColorConverter.ConvertFromString("#595959");
    private static readonly Brush Ink = new SolidColorBrush(InkC);
    private static readonly Brush Paper = Brushes.White;
    private static readonly Brush Hint = new SolidColorBrush(HintC);
    private static readonly FontFamily Font = new("Malgun Gothic");

    /// <summary>스플래시 프레임 PNG를 update/ 와 setup/ 두 세트로 저장함</summary>
    /// <param name="outDir">출력 폴더</param>
    /// <remarks>update/는 marquee 바 포함, setup/은 Setup.exe용 (아래 54px는 Velopack의 진행바 자리라 비움)</remarks>
    public static void WriteFrames(string outDir)
    {
        foreach (var setup in new[] { false, true })
        {
            var dir = Path.Combine(outDir, setup ? "setup" : "update");
            Directory.CreateDirectory(dir);
            for (int i = 0; i < Frames; i++)
            {
                var rtb = Render(i / (double)Frames, setup);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var f = File.Create(Path.Combine(dir, $"frame{i:d2}.png"));
                enc.Save(f);
            }
        }
    }

    /// <summary>프레임 한 장을 그림</summary>
    /// <param name="t">루프 위치 (0~1)</param>
    /// <param name="setup">true면 Setup.exe용 (아래 진행바 자리를 비움)</param>
    /// <returns>그려진 비트맵</returns>
    private static RenderTargetBitmap Render(double t, bool setup)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // 종이 + 톤망점
            dc.DrawRectangle(Paper, null, new Rect(0, 0, W, H));
            dc.DrawRectangle(Dots(), null, new Rect(0, 0, W, H));

            // 트림 마크: 네 귀퉁이 ㄱ자 먹선
            var thin = new Pen(Ink, 1);
            foreach (var (x, y, sx, sy) in new[] { (10, 10, 1, 1), (W - 10, 10, -1, 1), (10, H - 10, 1, -1), (W - 10, H - 10, -1, -1) })
            {
                dc.DrawLine(thin, new Point(x, y + sy * 4), new Point(x, y + sy * 22));
                dc.DrawLine(thin, new Point(x + sx * 4, y), new Point(x + sx * 22, y));
            }

            // 원고 패널: 먹선 3px (설치용은 아래 진행바 자리를 비움)
            var panel = new Rect(22, 22, W - 44, (setup ? H - 54 : H - 56) - 22);
            dc.DrawRectangle(Paper, new Pen(Ink, 3), panel);

            // 고양이 로고 (한 루프에 한 번 위아래로 둥실)
            double bob = -4 * Math.Sin(2 * Math.PI * t);
            const double logoSize = 78;
            dc.PushTransform(new TranslateTransform(W / 2.0 - logoSize / 2, 44 + bob));
            dc.PushTransform(new ScaleTransform(logoSize / 112.0, logoSize / 112.0));
            dc.PushTransform(new TranslateTransform(6, 6));
            dc.DrawDrawing(LogoArt.Build(Ink, Paper));
            dc.Pop(); dc.Pop(); dc.Pop();

            // 글귀
            // 번역 안 함: 개발 때 --gen-splash로 한 번 만들어 assets에 넣는 그림이라 실행 중엔 안 그려짐
            string title = setup ? "NekoManga 설치하는 중이에요..." : "새 버전으로 갈아입는 중...";   // loc:none
            string sub = setup ? "☆ 만화에 마법을 부릴 준비 ☆" : "☆ 금방 끝나요, 잠시만 기다려 주세요 ☆";   // loc:none
            DrawText(dc, title, 17, FontWeights.Bold, Ink, W / 2.0, 138);
            DrawText(dc, sub, 12, FontWeights.Normal, Hint, W / 2.0, 166);

            // 먹색 라벨 태그 (앱의 MangaTag)
            var tag = new FormattedText("NekoManga", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Font, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 11.5, Paper, 1.0);
            double tagW = tag.Width + 18, tagH = tag.Height + 6, tagY = setup ? 200 : 198;
            dc.DrawRectangle(Ink, null, new Rect(W / 2.0 - tagW / 2, tagY, tagW, tagH));
            dc.DrawText(tag, new Point(W / 2.0 - tag.Width / 2, tagY + 3));

            // 먹색 반짝이 (위상차 깜빡임), 글귀 줄(138~180)과 안 겹치게 위·아래 귀퉁이에만
            var sparks = new[] { (62.0, 60.0, 18.0, 0.0), (396.0, 52.0, 14.0, 0.2), (54.0, 184.0, 12.0, 0.45), (426.0, 186.0, 16.0, 0.65), (236.0, 30.0, 12.0, 0.85) };
            foreach (var (x, y, size, ph) in sparks)
            {
                double op = 0.12 + 0.88 * (0.5 + 0.5 * Math.Sin(2 * Math.PI * (t + ph)));
                DrawSpark(dc, x, y, size, op);
            }

            // 집중선: 패널 귀퉁이의 짧은 먹선
            var sl = new Pen(new SolidColorBrush(InkC) { Opacity = 0.35 }, 1.2);
            for (int k = 0; k < 5; k++)
            {
                double o = 8 + k * 7;
                dc.DrawLine(sl, new Point(panel.Left + 6, panel.Top + o + 20), new Point(panel.Left + 6 + 18 - k * 2, panel.Top + o));
                dc.DrawLine(sl, new Point(panel.Right - 6, panel.Top + o + 20), new Point(panel.Right - 6 - 18 + k * 2, panel.Top + o));
            }

            if (!setup)
            {
                // marquee 진행바: 먹선 트랙 + 흐르는 먹색 토막
                var track = new Rect(22, H - 34, W - 44, 10);
                dc.DrawRectangle(new SolidColorBrush(InkC) { Opacity = 0.08 }, new Pen(Ink, 1.5), track);
                dc.PushClip(new RectangleGeometry(track));
                double segW = 110, x0 = track.Left - segW + (track.Width + segW) * t;
                dc.DrawRectangle(Ink, null, new Rect(x0, track.Top, segW, track.Height));
                dc.Pop();
            }
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        return rtb;
    }

    /// <summary>가운데 정렬로 글을 그림</summary>
    /// <param name="cx">글의 가운데 x</param>
    /// <param name="y">글의 위쪽 y</param>
    private static void DrawText(DrawingContext dc, string text, double size, FontWeight weight, Brush brush, double cx, double y)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Font, FontStyles.Normal, weight, FontStretches.Normal), size, brush, 1.0);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, y));
    }

    /// <summary>네 꼭짓점 별 모양 반짝이(✦)를 먹색으로 그림</summary>
    /// <param name="opacity">농담 (투명도)</param>
    private static void DrawSpark(DrawingContext dc, double cx, double cy, double size, double opacity)
    {
        double r = size / 2, k = size / 7;
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(cx, cy - r), true, true);
            c.LineTo(new Point(cx + k, cy - k), true, false);
            c.LineTo(new Point(cx + r, cy), true, false);
            c.LineTo(new Point(cx + k, cy + k), true, false);
            c.LineTo(new Point(cx, cy + r), true, false);
            c.LineTo(new Point(cx - k, cy + k), true, false);
            c.LineTo(new Point(cx - r, cy), true, false);
            c.LineTo(new Point(cx - k, cy - k), true, false);
        }
        dc.DrawGeometry(new SolidColorBrush(InkC) { Opacity = opacity }, null, g);
    }

    /// <summary>톤망점 타일 브러시 (앱 MangaTextures.Dots와 같은 규격)</summary>
    private static DrawingBrush Dots()
    {
        const double cell = 9, radius = 1.1;
        var dot = new GeometryDrawing
        {
            Brush = new SolidColorBrush(InkC) { Opacity = 0.08 },
            Geometry = new EllipseGeometry(new Point(cell / 2, cell / 2), radius, radius),
        };
        return new DrawingBrush(dot)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, cell, cell),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
    }
}
