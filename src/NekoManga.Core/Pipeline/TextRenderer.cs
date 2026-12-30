using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using NekoManga.Core.Engine;
using OpenCvSharp;
using Point = System.Drawing.Point;
using Rect = OpenCvSharp.Rect;

namespace NekoManga.Core.Pipeline;

/// <summary>번역문을 쪽 그림 위에 식자함 (글 자리·크기 계산과 GDI+ 그리기)</summary>
/// <remarks>좌표는 원본 크기 기준이라 결과 그림 크기로 환산함.
/// 이미지 입출력은 OpenCV로만 함 (GDI+는 webp를 못 읽음).</remarks>
public static class TextRenderer
{
    /// <summary>그림 파일에 블록들을 식자해 저장함</summary>
    /// <param name="imagePath">식자 전 그림 경로</param>
    /// <param name="sourceSizeRefPath">원본 크기를 읽을 참조 파일</param>
    public static void RenderBlocks(string imagePath, string sourceSizeRefPath,
        IReadOnlyList<TextBlockInfo> blocks, string outPath, AppSettings? settings = null) =>
        RenderBlocks(imagePath, sourceSizeRefPath, 0, 0, blocks, outPath, settings);

    /// <summary>원본 크기(srcW×srcH)를 알면 그 값으로 환산해 식자·저장함</summary>
    /// <remarks>블록 좌표는 번역 때의 원본 기준이라 박제한 크기가 정확함. 0이면 참조 파일 크기, 못 읽으면 비율 1.</remarks>
    /// <param name="sourceSizeRefPath">원본 크기를 읽을 참조 파일 (srcW·srcH가 0일 때만 씀)</param>
    /// <param name="srcW">원본 너비 (사이드카에 박제한 값, 0이면 모름)</param>
    /// <param name="srcH">원본 높이 (0이면 모름)</param>
    /// <param name="commonSize">붙든 쪽 공통 글자 크기 (<see cref="CommonSize"/>), 0이면 블록들에서 구함</param>
    public static void RenderBlocks(string imagePath, string sourceSizeRefPath, int srcW, int srcH,
        IReadOnlyList<TextBlockInfo> blocks, string outPath, AppSettings? settings = null, double commonSize = 0)
    {
        using var mat = ImgIo.Read(imagePath, ImreadModes.Color);
        // 이 원고의 손질·효과음이 있으면 얹고 식자함 (풍선은 효과음 없는 그림으로 잼, 생성 그림은 대사 위에)
        using var under = LetterLayers.ApplyBeside(imagePath, sourceSizeRefPath, mat, settings?.LetterFontFamily);
        RenderBlocks(mat, Path.GetFileName(imagePath), sourceSizeRefPath, srcW, srcH, blocks, outPath, settings, commonSize, under.Draw, under.Sfx is { } sfx ? sfx.ApplyLayers : null);
    }

    /// <summary>이미 읽은 그림에 식자해 저장함 (다시 디코드하지 않음)</summary>
    /// <param name="mat">식자 전 그림 (BGR, 안 건드림) — 풍선을 잼</param>
    /// <param name="imageName">그림을 못 읽었을 때(빈 Mat) 오류에 쓸 이름</param>
    /// <param name="drawOn">글을 그릴 그림 (효과음 지운 조각을 얹은 것), null이면 mat</param>
    /// <param name="onTop">대사를 그린 그림에 얹기 (효과음 생성 그림 — 저장 전), 없으면 null</param>
    public static void RenderBlocks(Mat mat, string imageName, string sourceSizeRefPath, int srcW, int srcH,
        IReadOnlyList<TextBlockInfo> blocks, string outPath, AppSettings? settings = null, double commonSize = 0, Mat? drawOn = null, Action<Mat>? onTop = null)
    {
        settings ??= new AppSettings();
        if (mat.Empty())
            throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {imageName}"));

        // 박제한 원본 크기로 환산 (원본 파일에 기대면 옮기거나 지운 뒤 비율 1이 됨)
        // 축별 비율, 결과 창 편집 미리보기와 같은 계산 (LetterScale.Resolve)
        var scale = LetterScale.Resolve(mat.Cols, mat.Rows, srcW, srcH, sourceSizeRefPath);

        using var outMat = Render(mat, blocks, scale.X, scale.Y, settings, out _, out _, commonSize: commonSize, drawOn: drawOn);
        onTop?.Invoke(outMat);

        // 저장 폴더는 ImgIo.Write가 만듦 (GetDirectoryName을 쓰면 파일 이름만 줄 때 ""라 던짐)
        if (!ImgIo.Write(outPath, outMat))
            throw new IOException(Loc.F($"결과 저장에 실패했다냥: {outPath}"));
    }

    /// <summary>식자 전 그림에 블록들을 그려 새 그림으로 돌려줌 (파일 안 거침)</summary>
    /// <param name="scaleX">원본 → 결과 그림 가로 비율</param>
    /// <param name="scaleY">원본 → 결과 그림 세로 비율</param>
    /// <param name="drawnSizes">블록마다 실제로 그린 글자 크기(px, PlanLayout보다 줄 수 있음), 안 그린 블록은 0</param>
    /// <param name="skip">그리지 않을 블록 번호 (자리·크기 계산엔 낌), 없으면 -1</param>
    /// <param name="commonSize">붙든 쪽 공통 글자 크기, 0이면 블록들에서 구함</param>
    /// <returns>블록을 그린 새 그림 (BGR)</returns>
    public static Mat Render(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY, AppSettings settings,
        out float[] drawnSizes, int skip = -1, double commonSize = 0) =>
        Render(img, blocks, scaleX, scaleY, settings, out drawnSizes, out _, skip, commonSize);

    /// <summary>위와 같고 블록마다의 글 자리·크기(layouts)도 돌려줌</summary>
    /// <param name="layouts">블록마다 글을 놓은 자리와 정한 크기 (결과 창이 선택 상자를 띄움)</param>
    /// <param name="drawOn">글을 그릴 그림 (효과음 지운 조각을 얹은 것, img와 같은 크기), null이면 img — 풍선 재기·어두움 판정은 늘 img로</param>
    /// <exception cref="ArgumentException">drawOn의 크기가 img와 다름</exception>
    public static Mat Render(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY, AppSettings settings,
        out float[] drawnSizes, out List<BlockLayout> layouts, int skip = -1, double commonSize = 0, Mat? drawOn = null) =>
        Render(img, blocks, scaleX, scaleY, settings, out drawnSizes, out layouts, out _, skip, commonSize, drawOn);

    /// <summary>위와 같고 블록마다 실제로 그린 글의 자리(textRects)도 돌려줌</summary>
    /// <param name="textRects">블록마다 그린 글(외곽선 포함)을 감싼 사각형 — 돌린 글은 돌리기 전 자리 (자리 가운데 기준으로 같이 돌리면 됨).
    /// 안 그린 블록(숨김·빈 글·skip)은 글 자리(layouts의 Rect) 그대로 (결과 창이 글에 붙는 선택 상자를 띄움)</param>
    /// <exception cref="ArgumentException">drawOn의 크기가 img와 다름</exception>
    public static Mat Render(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY, AppSettings settings,
        out float[] drawnSizes, out List<BlockLayout> layouts, out RectangleF[] textRects, int skip = -1, double commonSize = 0, Mat? drawOn = null) =>
        Render(img, blocks, scaleX, scaleY, settings, out drawnSizes, out layouts, out textRects, out _, skip, commonSize, drawOn);

    /// <summary>위와 같고 블록마다 그려진 줄(lines)도 돌려줌</summary>
    /// <param name="lines">블록마다 그려진 줄들 (<see cref="DrawnLines"/>와 같음 — skip 블록도, 안 그리는 숨김·빈 글은 빈 배열)</param>
    /// <exception cref="ArgumentException">drawOn의 크기가 img와 다름</exception>
    public static Mat Render(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY, AppSettings settings,
        out float[] drawnSizes, out List<BlockLayout> layouts, out RectangleF[] textRects, out string[][] lines, int skip = -1, double commonSize = 0, Mat? drawOn = null)
    {
        if (drawOn != null && drawOn.Size() != img.Size()) throw new ArgumentException("drawOn must be the size of img", nameof(drawOn));   // loc:none
        blocks = WithSourceStyle(blocks, settings);   // 원문 굵기·글꼴 판정을 블록 속성으로 풀어 둠
        using var bmp = ToBitmap(drawOn ?? img);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        // 풍선마다 글 자리·크기를 먼저 정함 (결과 창의 상자도 같은 PlanLayout 계산)
        layouts = PlanCore(img, blocks, scaleX, scaleY, settings, g, commonSize, out _);
        drawnSizes = new float[blocks.Count];
        textRects = layouts.Select(l => l.Rect).ToArray();
        lines = layouts.Select(_ => Array.Empty<string>()).ToArray();
        var drawn = new List<RectangleF>(1);
        var written = new List<string>();
        // 외곽선을 전부 그린 뒤 글자를 그림 (블록별로 그리면 뒤 블록 외곽선이 앞 글자를 덮음)
        foreach (var part in new[] { DrawPart.Outline, DrawPart.Ink })
        for (int bi = 0; bi < blocks.Count; bi++)
        {
            var b = blocks[bi];
            if (layouts[bi].Size <= 0) continue;

            // 글자 색: 블록 지정 > 설정 (기본 검정, "auto"면 원문 색)
            var color = !string.IsNullOrWhiteSpace(b.ColorOverride) ? ParseColor(b.ColorOverride)
                : AppSettings.IsAutoColor(settings.LetterColorHex) ? ParseColor(b.FontColorHex)
                : ParseColor(settings.LetterColorHex);
            // 글 자리 아래가 어두우면(투명 풍선·검은 바탕) 글자 색과 외곽선 색을 맞바꿈 (사용자 결정)
            // 블록에 색을 적었거나 글자 색이 원문 자동이면 그대로
            Color? outline = null;
            if (settings.LetterAutoContrast && string.IsNullOrWhiteSpace(b.ColorOverride) && string.IsNullOrWhiteSpace(b.OutlineColor)
                && !AppSettings.IsAutoColor(settings.LetterColorHex) && DarkBehind(img, layouts[bi].Rect))
                (color, outline) = (ParseColor(settings.LetterOutlineColorHex, Color.White), color);
            drawn.Clear();
            written.Clear();
            drawnSizes[bi] = DrawBlock(g, b, layouts[bi], color, settings, draw: bi != skip, linesOut: written, outlineColor: outline, part: part, boundsOut: drawn);
            lines[bi] = [.. written];
            // 그린 글이 있으면 그 자리를 적음 (글자 단계에서 한 번)
            if (part == DrawPart.Ink && drawn.Count > 0 && drawn[0].Width > 0 && drawn[0].Height > 0) textRects[bi] = drawn[0];
        }
        return ToMat(bmp);
    }

    /// <summary>쪽 설정(자동 두께)이 그 크기 글자에 그리는 외곽선 두께(px), 글자 밖으로 보이는 폭</summary>
    /// <returns>외곽선 두께(px, 펜 폭의 절반)</returns>
    public static double AutoOutlinePx(double sizePx, AppSettings s) => OutlineOf(null, s, (float)sizePx).Pen / 2;

    /// <summary>외곽선의 펜 폭(px)과 색을 구함 (블록에 적은 값이 쪽 설정을 이김)</summary>
    /// <param name="b">블록 (null이면 쪽 설정만)</param>
    /// <param name="colorOverride">자동 반전이 넘기는 색, 있으면 블록·쪽 설정의 외곽선 색 대신 씀</param>
    /// <returns>펜 폭과 색</returns>
    private static (float Pen, Color Color) OutlineOf(TextBlockInfo? b, AppSettings s, float size, Color? colorOverride = null)
    {
        float pen = b is { OutlinePx: >= 0 } ? (float)(2 * Math.Min(b.OutlinePx, 100))   // 펜은 윤곽에 걸쳐 절반만 보이므로 2배
            : s.LetterOutlineScale > 0 ? (float)(Math.Max(2.5f, size / 7f) * Math.Clamp(s.LetterOutlineScale, 0, 4)) : 0;
        return (pen, colorOverride ?? ParseColor(b?.OutlineColor ?? "", ParseColor(s.LetterOutlineColorHex, Color.White)));
    }

    /// <summary>자동 반전 기준: 글 자리 아래 평균 밝기(B·G·R)가 이 값 미만이면 어두운 바탕 (흰 풍선·보통 톤은 위)</summary>
    internal const int DarkBehindMax = 128;

    /// <summary>글 자리 아래 그림이 어두운지 잼 (그림 안에 걸친 부분의 평균 밝기)</summary>
    /// <param name="rect">글 자리 (결과 그림 좌표)</param>
    /// <returns>어두우면 true, 자리가 그림 밖이거나 비면 false</returns>
    internal static bool DarkBehind(Mat img, RectangleF rect)
    {
        int x1 = Math.Clamp((int)Math.Floor(rect.Left), 0, img.Cols), x2 = Math.Clamp((int)Math.Ceiling(rect.Right), 0, img.Cols);
        int y1 = Math.Clamp((int)Math.Floor(rect.Top), 0, img.Rows), y2 = Math.Clamp((int)Math.Ceiling(rect.Bottom), 0, img.Rows);
        if (x2 - x1 < 1 || y2 - y1 < 1) return false;
        using var roi = new Mat(img, new Rect(x1, y1, x2 - x1, y2 - y1));
        var m = Cv2.Mean(roi);
        double gray = img.Channels() >= 3 ? (m.Val0 + m.Val1 + m.Val2) / 3 : m.Val0;
        return gray < DarkBehindMax;
    }

    /// <summary>세로쓰기 블록을 말풍선의 실제 흰 폭까지 가로로 넓힘</summary>
    /// <remarks>높이 25·50·75% 세 줄에서 밝은 구간(225 이상)을 재고 최소 폭을 씀 (꼬리로 한 줄만 새는 것 방지).
    /// 한쪽 최대 2.5배, 측정 폭의 86%만 씀 (테두리 여유).
    /// 다른 블록(avoid)에 닿으면 멈춤: 결합 풍선은 안이 이어져 이웃 풍선까지 넓히면 글이 겹침.</remarks>
    /// <param name="r">블록 자리</param>
    /// <param name="avoid">다른 블록 자리들</param>
    /// <param name="walls">겹친 풍선의 목 벽들</param>
    /// <returns>넓힌 자리 (못 넓히면 r 그대로)</returns>
    public static RectangleF WidenToBubble(Mat img, RectangleF r, IReadOnlyList<RectangleF>? avoid = null, IReadOnlyList<NeckWall>? walls = null)
    {
        int cx = Math.Clamp((int)(r.X + r.Width / 2), 0, img.Cols - 1);
        int capL = (int)Math.Max(8, r.Width * 2.5f);

        bool Bright(int x, int y)
        {
            var p = img.At<Vec3b>(y, x);
            return (p.Item0 + p.Item1 + p.Item2) / 3 >= 225;
        }

        bool Blocked(int x, int y)
        {
            if (NeckWall.Blocks(walls, x, y)) return true;
            if (avoid == null) return false;
            foreach (var a in avoid)
                if (x >= a.Left - 4 && x <= a.Right + 4 && y >= a.Top - 4 && y <= a.Bottom + 4)
                    return true;
            return false;
        }

        float minRun = float.MaxValue;
        float runMid = cx;   // 가장 좁게 잰 줄의 흰 구간 중심 (넓힌 블록은 풍선 중심에 맞춤)
        foreach (var fy in new[] { 0.25f, 0.5f, 0.75f })
        {
            int y = Math.Clamp((int)(r.Y + r.Height * fy), 0, img.Rows - 1);
            if (!Bright(cx, y)) { if (r.Width < minRun) { minRun = r.Width; runMid = cx; } continue; }
            int xl = cx, xr = cx;
            while (xl - 1 >= 0 && cx - xl < capL && Bright(xl - 1, y) && !Blocked(xl - 1, y)) xl--;
            while (xr + 1 < img.Cols && xr - cx < capL && Bright(xr + 1, y) && !Blocked(xr + 1, y)) xr++;
            if (xr - xl < minRun) { minRun = xr - xl; runMid = (xl + xr) / 2f; }
        }

        float newW = minRun * 0.86f;
        if (newW <= r.Width) return r;
        // 기둥 중심이 아니라 흰 구간 중심에 둠 (기둥 기준이면 글이 쏠려 테두리를 넘음)
        // 원래 블록은 반드시 안에 들게 함 (블록이 그림 안일 때만 성립, 그래서 PlanLayout은 안쪽 부분만 넘김)
        // 반올림으로 최솟값 > 최댓값이면 Math.Clamp가 던지므로 원래 자리(r.X)에서 시작
        float lo = Math.Max(0, r.Right - newW), hi = Math.Max(0, r.X);
        float nx = Math.Clamp(runMid - newW / 2, Math.Min(lo, hi), hi);
        return new RectangleF(nx, r.Y, Math.Min(newW, img.Cols - nx), r.Height);
    }

    /// <summary>세로쓰기 블록의 높이를 풍선의 실제 흰 높이까지 늘림 (WidenToBubble의 세로판)</summary>
    /// <remarks>풍선이 기둥보다 길쭉하면 글자를 덜 줄여도 돼 쪽 공통 크기가 좁은 풍선에서도 유지됨.</remarks>
    /// <returns>늘린 자리 (못 늘리면 r 그대로)</returns>
    public static RectangleF HeightenToBubble(Mat img, RectangleF r, IReadOnlyList<RectangleF>? avoid = null, IReadOnlyList<NeckWall>? walls = null)
    {
        int cy = Math.Clamp((int)(r.Y + r.Height / 2), 0, img.Rows - 1);
        int capL = (int)Math.Max(8, r.Height * 1.8f);

        bool Bright(int x, int y)
        {
            var p = img.At<Vec3b>(y, x);
            return (p.Item0 + p.Item1 + p.Item2) / 3 >= 225;
        }

        bool Blocked(int x, int y)
        {
            if (NeckWall.Blocks(walls, x, y)) return true;
            if (avoid == null) return false;
            foreach (var a in avoid)
                if (x >= a.Left - 4 && x <= a.Right + 4 && y >= a.Top - 4 && y <= a.Bottom + 4)
                    return true;
            return false;
        }

        float minRun = float.MaxValue;
        float runMid = cy;
        foreach (var fx in new[] { 0.25f, 0.5f, 0.75f })
        {
            int x = Math.Clamp((int)(r.X + r.Width * fx), 0, img.Cols - 1);
            if (!Bright(x, cy)) { if (r.Height < minRun) { minRun = r.Height; runMid = cy; } continue; }
            int yt = cy, yb = cy;
            while (yt - 1 >= 0 && cy - yt < capL && Bright(x, yt - 1) && !Blocked(x, yt - 1)) yt--;
            while (yb + 1 < img.Rows && yb - cy < capL && Bright(x, yb + 1) && !Blocked(x, yb + 1)) yb++;
            if (yb - yt < minRun) { minRun = yb - yt; runMid = (yt + yb) / 2f; }
        }

        float newH = minRun * 0.86f;
        if (newH <= r.Height) return r;
        // 반올림으로 최솟값 > 최댓값이면 원래 자리(r.Y)에서 시작 (Widen과 같은 함정)
        float lo = Math.Max(0, r.Bottom - newH), hi = Math.Max(0, r.Y);
        float ny = Math.Clamp(runMid - newH / 2, Math.Min(lo, hi), hi);
        return new RectangleF(r.X, ny, r.Width, Math.Min(newH, img.Rows - ny));
    }

    // ───────── 자리와 글자 크기 정하기 ─────────
    // 풍선마다 들어가는 가장 큰 크기를 구하고, 쪽 공통 크기는 그 중앙값으로 맞춤 (좁은 풍선만 더 줄어듦)

    /// <summary>블록 하나를 그릴 자리(결과 그림 좌표)와 글자 크기(px), Size가 0이면 안 그림</summary>
    /// <param name="MaxWrap">이웃과 안 겹치려면 넘지 말아야 할 줄 폭</param>
    /// <param name="Round">풍선(타원) 모양에 맞출지 (손으로 잡은 블록은 사각형)</param>
    /// <param name="Fixed">크기를 블록에 적음(SizePx): 안 들어가도 줄이지 않음</param>
    public readonly record struct BlockLayout(RectangleF Rect, float Size, float MaxWrap, bool Round, bool Fixed = false);

    // 아래 상수는 사람이 식자한 원고를 잰 값에 맞춤 (측정: D:\NekoManga-train\letter_survey\ survey.py·summarize_korean.py·narrow.py)
    // 맑은 고딕 굵게의 글자 높이는 em의 0.95쯤이라 em 단위 상수는 그걸로 환산한 값

    /// <summary>글자 크기 상한 (쪽 높이에 대한 비율), 강조된 큰 대사 수준</summary>
    private const float MaxSizeOfPage = 0.026f;
    /// <summary>쪽 공통 크기 상한 (쪽 높이 비율), 풍선이 다 널찍해도 한없이 커지지 않게</summary>
    private const float CommonSizeOfPage = 0.019f;
    private const float MinSize = 9;
    /// <summary>원문 크기를 따라 상한 넘게 그릴 때 풍선 맞춤 크기의 몇 할까지 쓸지 (뾰족한 풍선에서 테두리에 안 닿게)</summary>
    internal const float BigFitShare = 0.8f;
    /// <summary>원문이 크게 쓴 글을 맞춰 볼 때 상한 배율 (<see cref="MaxSizeOfPage"/> 기준, 이 안에선 어절을 안 꺾음)</summary>
    private const float BigCapOfPageCap = 2.5f;
    /// <summary>가로쓰기 블록을 넓히는 한도(배), 해설문이 흰 바탕으로 번지지 않게 조금만</summary>
    private const float HorizontalGrowth = 1.35f;
    /// <summary>Widen/HeightenToBubble이 측정 한도까지 가서야 멈춘 걸로 볼 배율 (한도 결과의 90%)</summary>
    private const float OpenWidth = 0.86f * 5.0f * 0.9f, OpenHeight = 0.86f * 3.6f * 0.9f;
    /// <summary>줄 간격 1.0일 때 줄 사이 거리(em), 글자 높이의 1.4배쯤</summary>
    private const float LineAdvanceEm = 1.33f;
    /// <summary>손으로 잡은 블록의 글 자리를 안으로 들이는 양 (한쪽에 폭 5%, 높이 3%)</summary>
    internal const float ManualInsetX = 0.05f, ManualInsetY = 0.03f;

    /// <summary>글 자리가 주어진 사각형이 되는 손으로 잡은 블록의 사각형을 구함 (PlanLayout 들임의 역)</summary>
    /// <remarks>상자 자리를 그대로 저장하면 다시 띄울 때 또 들여져 블록이 계속 줄어듦.
    /// 저장할 때 넓혀 두면 상자·최종 식자가 놓은 자리에 옴.
    /// PlanLayout의 들임은 이미 저장된 블록의 식자 결과가 달라져서 못 없앰.</remarks>
    /// <returns>저장할 블록 사각형 (Left, Top, Width, Height)</returns>
    public static (double Left, double Top, double Width, double Height) ManualBlockFor(double left, double top, double width, double height)
    {
        double w = width / (1 - 2 * ManualInsetX), h = height / (1 - 2 * ManualInsetY);
        return (left - w * ManualInsetX, top - h * ManualInsetY, w, h);
    }

    /// <summary>블록마다 글이 놓일 자리와 글자 크기를 정함 (결과 창의 선택 상자도 같은 계산)</summary>
    /// <param name="scaleX">원본 → 결과 그림 가로 비율</param>
    /// <param name="scaleY">원본 → 결과 그림 세로 비율</param>
    /// <param name="g">글 측정용 Graphics (없으면 임시로 만듦)</param>
    /// <param name="commonSize">붙든 쪽 공통 글자 크기 (<see cref="CommonSize"/>), 0이면 블록들에서 구함</param>
    /// <returns>블록마다의 자리·크기</returns>
    public static List<BlockLayout> PlanLayout(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY,
        AppSettings settings, Graphics? g = null, double commonSize = 0) =>
        PlanCore(img, WithSourceStyle(blocks, settings), scaleX, scaleY, settings, g, commonSize, out _);

    /// <summary>이 블록들의 쪽 공통 글자 크기(px)를 구함 (크기 배율 곱하기 전, 풍선별 맞춤 크기의 중앙값)</summary>
    /// <remarks>풍선 하나를 고치면 중앙값이 움직여 손 안 댄 풍선도 변함.
    /// 고치기 전에 구해 붙들고(<see cref="LetterSidecar.CommonSize"/>) 넘기면 고친 풍선만 바뀜.</remarks>
    /// <returns>쪽 공통 글자 크기(px)</returns>
    public static double CommonSize(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY, AppSettings settings)
    {
        PlanCore(img, WithSourceStyle(blocks, settings), scaleX, scaleY, settings, null, 0, out float common);
        return common;
    }

    /// <summary>그 블록이 지금 그려지는 줄들을 구함 (결과 창의 제자리 글 고치기가 텍스트박스에 띄움)</summary>
    /// <param name="index">블록 번호</param>
    /// <returns>그려지는 줄들, 안 그려지는 블록(숨김·쪽 밖·빈 글)이면 빈 배열</returns>
    public static string[] DrawnLines(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY, AppSettings settings,
        int index, double commonSize = 0)
    {
        blocks = WithSourceStyle(blocks, settings);
        using var scratch = new Bitmap(8, 8, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(scratch);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        var layouts = PlanCore(img, blocks, scaleX, scaleY, settings, g, commonSize, out _);
        if (index < 0 || index >= blocks.Count || layouts[index].Size <= 0) return [];
        var lines = new List<string>();
        DrawBlock(g, blocks[index], layouts[index], Color.Black, settings, draw: false, lines);
        return [.. lines];
    }

    /// <summary>블록마다 글 자리와 글자 크기를 정함 (식자와 결과 창이 같이 쓰는 계산)</summary>
    /// <remarks>늦은 블록이 섞이면 기존 블록끼리 먼저, 그다음 기존 글 자리를 벽으로 늦은 블록</remarks>
    /// <param name="g">글 측정용 Graphics (null이면 임시로 만들고 끝에 해제)</param>
    /// <param name="commonSize">붙든 쪽 공통 글자 크기, 0이면 블록들에서 구함</param>
    /// <param name="commonBase">구한 쪽 공통 글자 크기 (배율 곱하기 전)</param>
    /// <returns>블록마다의 자리·크기 (Size 0이면 안 그림)</returns>
    private static List<BlockLayout> PlanCore(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY,
        AppSettings settings, Graphics? g, double commonSize, out float commonBase)
    {
        var keep = new List<int>();
        for (int i = 0; i < blocks.Count; i++)
            if (blocks[i].Late == 0) keep.Add(i);
        // 늦은 블록이 없거나 늦은 블록뿐이면 한 번에 계산
        if (keep.Count == blocks.Count || keep.Count == 0) return PlanOnce(img, blocks, scaleX, scaleY, settings, g, commonSize, out commonBase, null);
        var first = PlanOnce(img, keep.Select(i => blocks[i]).ToList(), scaleX, scaleY, settings, g, commonSize, out commonBase, null);
        var textAreas = first.Where(l => l.Size > 0).Select(l => l.Rect).ToList();
        var all = PlanOnce(img, blocks, scaleX, scaleY, settings, g, commonBase, out _, textAreas);
        for (int k = 0; k < keep.Count; k++) all[keep[k]] = first[k];
        return all;
    }

    /// <summary>블록 목록 하나의 자리·크기를 계산함</summary>
    /// <param name="extraWalls">풍선을 잴 때 더할 벽 (없으면 null)</param>
    /// <returns>블록마다의 자리·크기 (Size 0이면 안 그림)</returns>
    private static List<BlockLayout> PlanOnce(Mat img, IReadOnlyList<TextBlockInfo> blocks, double scaleX, double scaleY,
        AppSettings settings, Graphics? g, double commonSize, out float commonBase, IReadOnlyList<RectangleF>? extraWalls)
    {
        commonBase = 0;
        Bitmap? scratch = null;
        if (g == null)
        {
            scratch = new Bitmap(8, 8, PixelFormat.Format24bppRgb);
            g = Graphics.FromImage(scratch);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }
        try
        {
            blocks = blocks.Select(ClampText).ToList();
            int n = blocks.Count;
            var allRects = blocks.Select(b => new RectangleF(
                (float)(b.X1 * scaleX), (float)(b.Y1 * scaleY),
                (float)((b.X2 - b.X1) * scaleX), (float)((b.Y2 - b.Y1) * scaleY))).ToList();
            var rects = new RectangleF[n];
            var wraps = new float[n];
            var round = new bool[n];
            var fits = new float[n];
            var partial = new bool[n];   // 그림 밖에 걸쳐 절반도 안 보이는 블록 (쪽 공통 크기에서 뺌)
            float cap = Math.Max(MinSize, img.Rows * MaxSizeOfPage);
            var neckWalls = NeckWalls(img, blocks, allRects, out var lobes);

            // 원문 글자 크기: 번역 때 잰 SrcEm(원본 px)을 결과 그림 px로 옮긴 값이 그 블록의 바탕 크기(wanted)
            // 못 잰 블록은 그 쪽 잰 값의 가운뎃값(짝수면 작은 쪽)을 따름
            // 단 쪽 공통 크기 상한 이하 (외치는 글만 잰 쪽에서 풍선이 가득 차는 것 방지)
            // 가운뎃값은 잰 값이 있는 블록 전부로 셈 (풍선 하나를 숨기거나 바꿔도 다른 풍선은 그대로)
            // 잰 블록이 없는 쪽(옛 식자 정보)·LetterSizeMode=Fit은 wanted가 전부 0 → 쪽 공통 크기로 돎
            float sizeScale = (float)Math.Clamp(settings.LetterSizeScale, 0.3, 3.0);
            var wanted = new float[n];
            if (settings.LetterSizeMode != "Fit")
            {
                double toResult = Math.Sqrt(Math.Max(1e-9, scaleX * scaleY));
                for (int i = 0; i < n; i++)
                    if (!blocks[i].Sfx && blocks[i].SrcEm > 0) wanted[i] = (float)(blocks[i].SrcEm * toResult);
                var measured = blocks.Where(b => b.SrcEm > 0).Select(b => (float)(b.SrcEm * toResult)).Order().ToList();
                if (measured.Count > 0)
                {
                    float pageSource = Math.Min(measured[(measured.Count - 1) / 2], img.Rows * CommonSizeOfPage);
                    for (int i = 0; i < n; i++)
                        if (!blocks[i].Sfx && wanted[i] <= 0) wanted[i] = pageSource;
                }
            }

            for (int i = 0; i < n; i++)
            {
                var b = blocks[i];
                var rect = rects[i] = allRects[i];
                // 그림 밖으로 걸친 감지 블록은 안쪽 부분만 원래 블록으로 삼음 (안 그러면 LimitGrowth가 던짐)
                // 보이는 부분이 4px 미만이면 안 그림, 반 픽셀 넘침은 걸친 걸로 안 침 (소수 비율 오차)
                // 손으로 잡은 블록은 좌표 그대로 (넓히지 않아 안 던짐)
                if (!b.ManualRect && Overhangs(rect, img))
                {
                    var visible = RectangleF.Intersect(rect, new RectangleF(0, 0, img.Cols, img.Rows));
                    partial[i] = visible.Width * visible.Height < rect.Width * rect.Height * 0.5f;
                    rect = visible;
                }
                if (b.Hidden || rect.Width < 4 || rect.Height < 4 || string.IsNullOrWhiteSpace(b.Translation)) continue;   // 숨김·너무 작음·빈 글은 Size 0 (안 그림)
                if (b.Sfx)
                {
                    // 효과음: 블록 자리 그대로, SfxCap부터 맞는 가장 큰 크기로 고정 (공통 크기 규칙 밖)
                    rects[i] = rect; wraps[i] = rect.Width; round[i] = false;
                    fits[i] = LargestFit(g, SfxStyle(b), new BlockLayout(rect, SfxCap(rect, b), rect.Width, false), settings);
                    continue;
                }

                // 감지 블록은 글자 자리라 풍선보다 작음 (세로쓰기는 기둥만 잡혀 아주 좁기도 함)
                // 풍선의 흰 폭·높이를 재서 넓힘, 다른 블록 영역은 벽 (결합 풍선은 측정이 이웃까지 새므로)
                // 손으로 잡은 블록(ManualRect)은 좌표를 존중함
                if (!b.ManualRect)
                {
                    var others = allRects.Where((_, j) => j != i).ToList();
                    if (extraWalls != null) others.AddRange(extraWalls);
                    var walls = neckWalls[i];
                    if (lobes[i] is { } lobe && RectangleF.Intersect(lobe, rect) is { Width: > 0, Height: > 0 } shared
                        && shared.Width * shared.Height >= 0.3f * rect.Width * rect.Height)   // 풍선 조각이 블록과 30% 이상 겹칠 때
                    {
                        // 겹친 풍선: 목으로 가른 제 풍선 조각의 안쪽이 글 자리 (블록에서 재면 테두리에 걸림)
                        rect = lobe;
                        round[i] = true;
                    }
                    else if (MeasureBubble(img, rect, others, walls) is { } bubble)
                    {
                        // 닫힌 풍선: 흰 안쪽 한가운데에 글 덩어리를 둠 (타원에 맞춤)
                        // 가운데는 원래 글 자리에서 15%까지만 벗어남 (이어진 풍선은 잰 구간이 치우침)
                        // 자리는 그 가운데에서 양쪽으로 같은 거리만 씀
                        float bx = rect.X + rect.Width / 2, by = rect.Y + rect.Height / 2;
                        float cx = Math.Clamp(bubble.X + bubble.Width / 2, bx - rect.Width * 0.15f, bx + rect.Width * 0.15f);
                        float cy = Math.Clamp(bubble.Y + bubble.Height / 2, by - rect.Height * 0.15f, by + rect.Height * 0.15f);
                        float hw = Math.Min(cx - bubble.Left, bubble.Right - cx), hh = Math.Min(cy - bubble.Top, bubble.Bottom - cy);
                        rect = new RectangleF(cx - hw, cy - hh, 2 * hw, 2 * hh);
                        round[i] = true;
                    }
                    else
                    {
                        // 테두리 없는 해설문·여백: 세로쓰기는 잰 만큼, 가로쓰기는 조금만 넓힘
                        var grown = HeightenToBubble(img, WidenToBubble(img, rect, others, walls), others, walls);
                        rect = b.Vertical ? WidenColumn(rect, grown, b, allRects, i, img) : LimitGrowth(rect, grown, HorizontalGrowth);
                        rect.Inflate(-rect.Width * 0.05f, -rect.Height * 0.03f);
                    }
                }
                else
                    // 손으로 잡은 블록: 가장자리까지 채우면 테두리에 닿으므로 안으로 들임
                    // (결과 창이 저장할 때 ManualBlockFor로 되돌림)
                    rect.Inflate(-rect.Width * ManualInsetX, -rect.Height * ManualInsetY);

                // 줄 폭 넘침 허용치를 이웃까지의 여유로 깎음 (붙은 형제 블록끼리 넘친 글이 안 겹치게)
                float maxWrap = rect.Width * WordOverflowAllow;
                float sideFree = float.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (j == i) continue;
                    var o = allRects[j];
                    if (o.Bottom <= rect.Top || o.Top >= rect.Bottom) continue;   // 세로 안 겹침
                    if (o.Right <= rect.Left) sideFree = Math.Min(sideFree, rect.Left - o.Right);
                    else if (o.Left >= rect.Right) sideFree = Math.Min(sideFree, o.Left - rect.Right);
                    else sideFree = 0;   // 가로로도 겹치면 넘침 금지
                }
                if (sideFree != float.MaxValue)
                    maxWrap = Math.Min(maxWrap, rect.Width + 2 * Math.Max(0, sideFree - 4));

                rects[i] = rect;
                wraps[i] = maxWrap;
                fits[i] = LargestFit(g, b, new BlockLayout(rect, cap, maxWrap, round[i]), settings);
                // 원문이 상한보다 크게 쓴 글(외치는 글): 상한에서 들어가면 더 큰 상한에서 다시 맞춤
                // 상한에서 안 들어가는 글은 그대로 (큰 상한에선 WholeIsEnough 기준이 달라져 결과가 바뀜)
                if (wanted[i] > 0 && fits[i] >= cap)
                {
                    float bigCap = Math.Min(cap * BigCapOfPageCap, wanted[i] * sizeScale * (float)Math.Max(1, Math.Clamp(b.StyleScale, 0.3, 3.0)) / BigFitShare);
                    if (bigCap > cap) fits[i] = Math.Max(fits[i], LargestFit(g, b, new BlockLayout(rect, bigCap, maxWrap, round[i]), settings));
                }
            }

            // 쪽 공통 크기: 풍선별 최대 크기의 중앙값 (널찍한 풍선은 같은 크기, 좁거나 글 긴 풍선만 줄어듦)
            // 더 낮은 백분위는 글 긴 풍선 한두 개가 쪽 전체를 작게 만듦
            // 그림 밖에 걸쳐 절반도 안 보이는 블록은 뺌 (좁은 띠에 맞춘 작은 크기가 중앙값을 끌어내림)
            // 효과음도 뺌 (작은 효과음이 중앙값을 끌어내리면 대사가 깨알 글씨가 됨)
            var sorted = fits.Where((f, i) => f > 0 && !partial[i] && !blocks[i].Sfx).OrderBy(f => f).ToList();
            if (sorted.Count == 0) sorted = fits.Where((f, i) => f > 0 && !blocks[i].Sfx).OrderBy(f => f).ToList();
            float common = sorted.Count == 0 ? 16 : sorted[sorted.Count / 2];
            common = Math.Min(common, img.Rows * CommonSizeOfPage);
            if (commonSize > 0) common = (float)commonSize;   // 붙든 값은 블록이 바뀌어도 그대로 (CommonSize 참고)
            commonBase = common;
            common *= sizeScale;

            var result = new List<BlockLayout>(n);
            for (int i = 0; i < n; i++)
            {
                float size = 0;
                // 블록에 적은 크기(px)는 그대로 씀 (배율은 풍선 맞춤 크기가 상한이라 키워도 줄어듦)
                bool fixedSize = fits[i] > 0 && (blocks[i].SizePx > 0 || blocks[i].Sfx);
                if (fixedSize)
                    size = blocks[i].SizePx > 0 ? (float)Math.Clamp(blocks[i].SizePx, 4, 1000) : fits[i];   // 효과음은 자리에 맞춘 크기 그대로
                else if (fits[i] > 0)
                {
                    // 블록별 배율은 공통 크기에 곱함 (크게 한 블록은 풍선 맞춤 크기도 그만큼 넘게 둠)
                    float scale = (float)Math.Clamp(blocks[i].StyleScale, 0.3, 3.0);
                    // 바탕 크기 = 원문 글자 크기(있으면) 또는 쪽 공통 크기, 풍선 맞춤 크기 이하 (글이 길면 줄어듦)
                    // 원문 크기를 따를 땐 쪽 공통 크기 상한까지는 맞춤 크기 그대로, 그 위는 맞춤 크기의 BigFitShare까지만
                    // (맞춤 크기는 풍선을 타원으로 본 값이라 뾰족한 풍선의 큰 글이 테두리에 닿음)
                    float basis = wanted[i] > 0 ? wanted[i] * sizeScale : common;
                    float room = wanted[i] > 0 ? Math.Max(Math.Min(fits[i], img.Rows * CommonSizeOfPage * sizeScale), fits[i] * BigFitShare) : fits[i];
                    size = Math.Max(MinSize, Math.Min(room * Math.Max(1, scale), basis * scale));
                }
                result.Add(new BlockLayout(rects[i], size, wraps[i], round[i], fixedSize));
            }
            // NEKO_LETTER_DBG=<파일>이면 블록별 자리·크기를 파일에 적음 (글 내용은 안 적음)
            if (Environment.GetEnvironmentVariable("NEKO_LETTER_DBG") is { Length: > 0 } dbg)
                File.AppendAllLines(dbg, Enumerable.Range(0, n).Select(i =>
                    $"[{i}] v={blocks[i].Vertical} manual={blocks[i].ManualRect} chars={blocks[i].Translation?.Length ?? 0} " +
                    $"block={allRects[i].Width:0}x{allRects[i].Height:0} place={rects[i].Width:0}x{rects[i].Height:0} round={round[i]} " +
                    $"fit={fits[i]:0.0} src={wanted[i]:0.0} size={result[i].Size:0.0}").Append($"common={common:0.0} cap={cap:0.0} page={img.Cols}x{img.Rows}"));
            return result;
        }
        finally
        {
            if (scratch != null) { g.Dispose(); scratch.Dispose(); }
        }
    }

    /// <summary>겹친 풍선의 목을 지나는 벽: 점 (Px, Py)를 지나는 선에서 법선 (Nx, Ny) 쪽은 이웃 풍선이라 못 넘음</summary>
    public readonly record struct NeckWall(float Px, float Py, float Nx, float Ny)
    {
        /// <summary>(x, y)가 벽 너머(이웃 풍선 쪽)인지</summary>
        /// <param name="walls">그 블록의 벽들 (없으면 null)</param>
        /// <returns>어느 벽이든 넘었으면 true</returns>
        public static bool Blocks(IReadOnlyList<NeckWall>? walls, int x, int y)
        {
            if (walls == null) return false;
            foreach (var w in walls)
                if ((x - w.Px) * w.Nx + (y - w.Py) * w.Ny >= 0) return true;
            return false;
        }
    }

    /// <summary>블록마다 이웃 풍선 쪽을 막는 벽과 제 풍선 안쪽을 구함</summary>
    /// <remarks>안이 이어진 겹친 풍선(BubbleSplitter.NeckLine)은 흰 구간이 목을 지나 이웃으로 새서 벽으로 막음.
    /// 목이 없으면 벽 없음. 손으로 잡은·숨긴·효과음 블록, 서로 먼 블록(틈이 긴 변의 2배 초과)은 제외.</remarks>
    /// <param name="rects">블록 자리들 (결과 그림 좌표)</param>
    /// <param name="lobes">블록이 놓인 풍선 조각의 안쪽 (목이 여럿이면 겹치는 부분), 목이 없으면 null</param>
    /// <returns>블록마다 벽들 (없으면 null)</returns>
    private static List<NeckWall>?[] NeckWalls(Mat img, IReadOnlyList<TextBlockInfo> blocks, IReadOnlyList<RectangleF> rects, out RectangleF?[] lobes)
    {
        var walls = new List<NeckWall>?[blocks.Count];
        lobes = new RectangleF?[blocks.Count];
        var found = lobes;
        void Lobe(int k, Rect r)   // 블록 k의 풍선 조각에 r을 더함 (이미 있으면 교집합)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            var f = new RectangleF(r.X, r.Y, r.Width, r.Height);
            found[k] = found[k] is { } old ? RectangleF.Intersect(old, f) : f;
        }
        Mat? gray = null;
        try
        {
            static DetectedBlock Box(RectangleF r) => new((int)r.Left, (int)r.Top, (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom), 1f, false);
            // 벽을 구할 수 있는 블록 (그림 안에 온전히 든 감지 블록)
            bool Usable(int i) => !blocks[i].ManualRect && !blocks[i].Hidden && !blocks[i].Sfx && rects[i].Width >= 4 && rects[i].Height >= 4   // 효과음은 풍선이 아님
                && rects[i].Left >= 0 && rects[i].Top >= 0 && rects[i].Right <= img.Cols && rects[i].Bottom <= img.Rows;
            // 가까운 블록 짝을 먼저 모음
            var pairs = new List<(int I, int J)>();
            for (int i = 0; i < blocks.Count; i++)
            {
                if (!Usable(i)) continue;
                for (int j = i + 1; j < blocks.Count; j++)
                {
                    if (!Usable(j)) continue;
                    RectangleF a = rects[i], b = rects[j];
                    float gap = Math.Max(Math.Max(a.Left, b.Left) - Math.Min(a.Right, b.Right), Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom));
                    if (gap > 2 * Math.Max(Math.Max(a.Width, a.Height), Math.Max(b.Width, b.Height))) continue;
                    pairs.Add((i, j));
                }
            }
            if (pairs.Count == 0) return walls;
            gray = new Mat();
            if (img.Channels() == 1) img.CopyTo(gray);
            else Cv2.CvtColor(img, gray, img.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            // 목 판정이 식자 시간의 대부분이라 짝을 나란히 잼 (짝끼리 기대지 않고 그림만 읽음)
            // 벽·풍선 안쪽은 아래에서 전과 같은 차례로 쌓아 결과는 같음
            var source = gray;
            var necks = pairs.AsParallel().AsOrdered().Select(p => BubbleSplitter.NeckLobes(source, Box(rects[p.I]), Box(rects[p.J]))).ToArray();
            for (int k = 0; k < pairs.Count; k++)
            {
                if (necks[k] is not { } neck) continue;
                var (i, j) = pairs[k];
                var b = rects[j];
                Lobe(i, neck.LobeA);
                Lobe(j, neck.LobeB);
                // 목의 법선 (블록 j 쪽을 향하게)
                float dx = neck.Q.X - neck.P.X, dy = neck.Q.Y - neck.P.Y, len = MathF.Sqrt(dx * dx + dy * dy);
                if (len < 1) continue;
                float nx = -dy / len, ny = dx / len;
                float toJ = (b.X + b.Width / 2 - neck.P.X) * nx + (b.Y + b.Height / 2 - neck.P.Y) * ny;
                if (toJ < 0) { nx = -nx; ny = -ny; }
                (walls[i] ??= new()).Add(new NeckWall(neck.P.X, neck.P.Y, nx, ny));
                (walls[j] ??= new()).Add(new NeckWall(neck.P.X, neck.P.Y, -nx, -ny));
            }
        }
        catch
        {
            // 벽은 덤이라 실패하면 전처럼 잼
        }
        finally { gray?.Dispose(); }
        return walls;
    }

    /// <summary>블록이 든 말풍선의 흰 안쪽을 잼 (세 줄씩 재서 가장 좁은 값을 씀, 꼬리로 새는 것 방지)</summary>
    /// <remarks>다른 블록 영역은 벽. 측정 한도(가로 한쪽 2.5배, 세로 한쪽 1.8배)까지 이어지면 풍선이 아니라고 보고 null.</remarks>
    /// <param name="r">블록 자리</param>
    /// <param name="avoid">다른 블록 자리들 (벽)</param>
    /// <param name="walls">겹친 풍선의 목 벽들</param>
    /// <returns>풍선 안쪽 사각형, 풍선이 아니면 null</returns>
    private static RectangleF? MeasureBubble(Mat img, RectangleF r, IReadOnlyList<RectangleF> avoid, IReadOnlyList<NeckWall>? walls = null)
    {
        // 블록 안과 둘레 조금은 밝기를 안 따짐
        // (글자 지운 자리는 순백이 아니라 옅은 회색이라 거기서 재면 바로 막힘)
        float rim = Math.Max(8, Math.Min(r.Width, r.Height) * 0.08f);
        var own = RectangleF.Inflate(r, rim, rim);
        int Gray(int x, int y)
        {
            var p = img.At<Vec3b>(y, x);
            return (p.Item0 + p.Item1 + p.Item2) / 3;
        }

        // 풍선 바탕 밝기는 원고마다 다름 (스캔본은 종이색이 어두워 고정 기준 225는 안 맞음)
        // 블록 둘레 밝기의 중앙값을 바탕색으로 보고, 거기서 조금 어두운 데까지를 풍선 안으로 침
        var ring = new List<int>();
        int ox1 = Math.Clamp((int)own.Left, 0, img.Cols - 1), ox2 = Math.Clamp((int)own.Right, 0, img.Cols - 1);
        int oy1 = Math.Clamp((int)own.Top, 0, img.Rows - 1), oy2 = Math.Clamp((int)own.Bottom, 0, img.Rows - 1);
        for (int x = ox1; x <= ox2; x += 2) { ring.Add(Gray(x, oy1)); ring.Add(Gray(x, oy2)); }
        for (int y = oy1; y <= oy2; y += 2) { ring.Add(Gray(ox1, y)); ring.Add(Gray(ox2, y)); }
        ring.Sort();
        int tone = ring[ring.Count / 2];
        if (tone < 185) return null;   // 둘레가 어두우면 흰 풍선이 아니라 그림·망점 위의 글
        int threshold = Math.Min(225, tone - 18);

        bool Bright(int x, int y) => own.Contains(x, y) || Gray(x, y) >= threshold;
        bool Blocked(int x, int y)
        {
            if (NeckWall.Blocks(walls, x, y)) return true;
            foreach (var a in avoid)
                if (x >= a.Left - 4 && x <= a.Right + 4 && y >= a.Top - 4 && y <= a.Bottom + 4) return true;
            return false;
        }

        int cx = Math.Clamp((int)(r.X + r.Width / 2), 0, img.Cols - 1), cy = Math.Clamp((int)(r.Y + r.Height / 2), 0, img.Rows - 1);
        int capX = (int)Math.Max(8, r.Width * 2.5f), capY = (int)Math.Max(8, r.Height * 1.8f);
        float left = float.MinValue, right = float.MaxValue, top = float.MinValue, bottom = float.MaxValue;
        foreach (var f in new[] { 0.25f, 0.5f, 0.75f })
        {
            int y = Math.Clamp((int)(r.Y + r.Height * f), 0, img.Rows - 1);
            int xl = cx, xr = cx;
            while (xl - 1 >= 0 && Bright(xl - 1, y) && !Blocked(xl - 1, y)) { xl--; if (cx - xl >= capX) return null; }
            while (xr + 1 < img.Cols && Bright(xr + 1, y) && !Blocked(xr + 1, y)) { xr++; if (xr - cx >= capX) return null; }
            left = Math.Max(left, xl); right = Math.Min(right, xr);

            int x = Math.Clamp((int)(r.X + r.Width * f), 0, img.Cols - 1);
            int yt = cy, yb = cy;
            while (yt - 1 >= 0 && Bright(x, yt - 1) && !Blocked(x, yt - 1)) { yt--; if (cy - yt >= capY) return null; }
            while (yb + 1 < img.Rows && Bright(x, yb + 1) && !Blocked(x, yb + 1)) { yb++; if (yb - cy >= capY) return null; }
            top = Math.Max(top, yt); bottom = Math.Min(bottom, yb);
        }
        // 흰 구간이 블록 둘레를 못 넘으면 풍선이 아님 (그림·망점 위의 글)
        if (right - left <= own.Width + 6 && bottom - top <= own.Height + 6) return null;
        return RectangleF.FromLTRB(left, top, right, bottom);
    }

    /// <summary>넓힌 사각형을 원래 크기의 limit배까지만 받아들임 (넓힌 쪽의 중심은 유지)</summary>
    /// <param name="limit">원래 크기에 대한 한도 배율</param>
    /// <returns>한도 안으로 줄인 사각형 (원래 사각형은 반드시 안에 듦)</returns>
    private static RectangleF LimitGrowth(RectangleF original, RectangleF grown, float limit)
    {
        float w = Math.Min(grown.Width, original.Width * limit), h = Math.Min(grown.Height, original.Height * limit);
        float cx = grown.X + grown.Width / 2, cy = grown.Y + grown.Height / 2;
        // 원래 블록은 반드시 안에 들게 함. 반올림으로 최솟값 > 최댓값이면 Math.Clamp가 던지므로
        // 그때는 원래 자리(original.X)에서 시작 (높이도 같음)
        float x = Math.Clamp(cx - w / 2, Math.Min(original.Right - w, original.X), original.X),
              y = Math.Clamp(cy - h / 2, Math.Min(original.Bottom - h, original.Y), original.Y);
        return new RectangleF(x, y, w, h);
    }

    /// <summary>풍선을 못 잰 세로쓰기 한 기둥 블록의 자리를 양쪽으로 글자 반 자씩 넓힘</summary>
    /// <remarks>감지 블록은 글 기둥만 잡아 한 자 폭이라 가로 번역문이 한 자씩 꺾임. 옆 블록(4px 띄움)·그림 끝까지만 넓히고,
    /// 이미 반 자 넘게 넓어진 자리는 잰 그대로 둠.</remarks>
    /// <param name="block">원래 블록 자리</param>
    /// <param name="grown">흰 바탕을 재서 넓힌 자리</param>
    /// <param name="all">모든 블록 자리</param>
    /// <param name="self">이 블록의 번호 (all 안)</param>
    /// <returns>넓힌 자리 (대상이 아니면 grown 그대로)</returns>
    private static RectangleF WidenColumn(RectangleF block, RectangleF grown, TextBlockInfo b, IReadOnlyList<RectangleF> all, int self, Mat img)
    {
        var r = block;
        if (r.Height <= r.Width) return grown;   // 세로로 긴 기둥만 대상
        // 글자 크기는 블록 넓이 ÷ 원문 글자 수로 어림 (기둥이 여럿이면 블록 폭보다 작음)
        int letters = b.SourceText?.Count(c => !char.IsWhiteSpace(c)) ?? 0;
        float glyph = letters > 0 ? Math.Min(r.Width, MathF.Sqrt(r.Width * r.Height / letters)) : r.Width;
        if (grown.Width >= r.Width + glyph / 2) return grown;   // 이미 반 자 넘게 넓었으면 그대로 (흰 곳의 끝이 풍선의 끝)
        // 한 기둥(폭이 글자 1.6자 이하)만 넓힘
        // (둘 이상이면 어절 폭이 이미 있고, 넓히면 글이 테두리 밖으로 나감)
        if (r.Width > 1.6f * glyph) return grown;
        float left = Math.Max(0, r.Left - glyph / 2), right = Math.Min(img.Cols, r.Right + glyph / 2);
        for (int j = 0; j < all.Count; j++)
        {
            if (j == self) continue;
            var o = all[j];
            if (o.Bottom <= r.Top || o.Top >= r.Bottom) continue;
            if (o.Right <= r.Left) left = Math.Max(left, Math.Min(r.Left, o.Right + 4));
            else if (o.Left >= r.Right) right = Math.Min(right, Math.Max(r.Right, o.Left - 4));
        }
        return RectangleF.FromLTRB(Math.Min(left, grown.Left), grown.Top, Math.Max(right, grown.Right), grown.Bottom);
    }

    /// <summary>블록이 그림 밖으로 반 픽셀 넘게 나갔으면 true</summary>
    private static bool Overhangs(RectangleF r, Mat img) =>
        r.Left < -0.5f || r.Top < -0.5f || r.Right > img.Cols + 0.5f || r.Bottom > img.Rows + 0.5f;

    /// <summary>자리에 들어가는 가장 큰 글자 크기를 찾음 (어절째 우선, 너무 작아지면 글자 단위 꺾기를 허용)</summary>
    /// <param name="box">자리와 줄 폭 한도 (box.Size가 시작 크기)</param>
    /// <returns>글자 크기(px), 어떤 크기로도 안 들어가면 최소 크기</returns>
    private static float LargestFit(Graphics g, TextBlockInfo b, BlockLayout box, AppSettings s)
    {
        b = SfxStyle(NormalizeNewlines(b));
        var (family, style) = ResolveStyle(b, s);
        var words = new WordMetrics(g, family, style, b.Translation, s);
        float spacing = LineSpacing(b, s);
        if (b.ManualLines)
        {
            // 줄 직접 나눈 블록: 그 줄들이 들어가는 가장 큰 크기
            var typed = TypedLines(b.Translation);
            for (float size = box.Size; size >= MinSize; size *= 0.95f)
                if (TypedLinesFit(g, typed, family, style, size, box, spacing, words.SpaceAt(size))) return size;
            return MinSize;
        }
        float whole = 0;
        for (float size = box.Size; size >= MinSize; size *= 0.95f)
            if (words.Fits(size, box, spacing)) { whole = size; break; }
        if (whole >= box.Size * WholeIsEnough) return whole;

        // 어절째로는 아주 작아야 들어가면(띄어쓰기 없는 긴 글) 글자 단위로 꺾은 더 큰 크기를 씀
        // 작은 값을 그대로 쓰면 쪽 공통 크기까지 끌려 내려가 쪽 전체가 깨알 글씨가 됨
        for (float size = box.Size; size > Math.Max(MinSize, whole); size *= 0.92f)
            if (BrokenLines(g, b.Translation, family, style, size, box, spacing) != null) return size;
        return Math.Max(MinSize, whole);
    }

    /// <summary>WPF 텍스트박스의 줄바꿈(\r\n)을 \n으로 바꿈 (\r이 글자로 남으면 □로 그려짐)</summary>
    private static TextBlockInfo NormalizeNewlines(TextBlockInfo b) =>
        b.Translation.Contains('\r') ? b with { Translation = b.Translation.Replace("\r\n", "\n").Replace('\r', '\n') } : b;

    /// <summary>직접 나눈 줄들(ManualLines)을 적은 그대로 나눔 (줄 끝 공백·맨 끝 빈 줄만 버림, 줄 앞 공백은 들여쓰기)</summary>
    private static string[] TypedLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return [.. lines];
    }

    /// <summary>적은 줄들이 이 크기로 자리에 들어가는지 (여유는 BrokenLines와 같고 줄 폭은 DrawLines와 같은 식)</summary>
    /// <param name="wordGap">어절 사이 간격(px)</param>
    /// <returns>들어가면 true</returns>
    private static bool TypedLinesFit(Graphics g, string[] lines, FontFamily family, FontStyle style, float size, BlockLayout box, float spacing, float wordGap)
    {
        var rect = box.Rect;
        float wrapWidth = Math.Min(rect.Width * WordOverflowAllow, Math.Max(rect.Width, box.MaxWrap));
        using var font = new Font(family, size, style, GraphicsUnit.Pixel);
        float maxW = 0;
        foreach (var line in lines)
        {
            int lead = line.Length - line.TrimStart(' ').Length;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            maxW = Math.Max(maxW, lead * wordGap + parts.Sum(w => g.MeasureString(w, font, PointF.Empty, Typographic).Width) + Math.Max(0, parts.Length - 1) * wordGap);
        }
        float totalH = font.GetHeight(g) + (lines.Length - 1) * size * LineAdvanceEm * spacing;
        return totalH <= rect.Height * 1.08f + 2 && maxW <= wrapWidth * 1.05f + 2;
    }

    /// <summary>어절째로 들어가는 크기가 상한의 이 비율 이상이면 글자 단위 꺾기를 안 해 봄</summary>
    private const float WholeIsEnough = 0.35f;
    /// <summary>그릴 때 어절을 통째로 두려고 줄이는 한도 (정한 크기의 이 비율까지, 넘으면 글자 단위로 꺾음)</summary>
    private const float ShrinkBeforeBreak = 0.75f;

    /// <summary>긴 어절을 글자 단위로 꺾어도 되는 줄 나눔을 찾음</summary>
    /// <param name="box">자리와 줄 폭 한도</param>
    /// <param name="spacing">줄 간격 배율</param>
    /// <returns>이 크기로 자리에 들어가는 줄들, 안 들어가면 null</returns>
    private static string[]? BrokenLines(Graphics g, string text, FontFamily family, FontStyle style, float size, BlockLayout box, float spacing)
    {
        var rect = box.Rect;
        float wrapWidth = Math.Min(rect.Width * WordOverflowAllow, Math.Max(rect.Width, box.MaxWrap));
        using var font = new Font(family, size, style, GraphicsUnit.Pixel);
        var lines = WrapByWords(g, text, font, wrapWidth, out _, out float pieceLetters).Split('\n');
        // 어절을 두 자 안팎으로 잘게 꺾어야 들어가는 크기는 버림 (더 작은 크기에서 조각을 길게 씀)
        if (pieceLetters < MinPieceLetters) return null;
        float totalH = font.GetHeight(g) + (lines.Length - 1) * size * LineAdvanceEm * spacing;
        float maxW = lines.Max(l => l.Length == 0 ? 0 : g.MeasureString(l, font, PointF.Empty, Typographic).Width);
        // 한 줄에 한두 자씩 쌓이는 크기는 버림 (Arrange와 같은 규칙)
        if (text.Count(c => !char.IsWhiteSpace(c)) > 6 && lines.Length > 2 && maxW < size * WordMetrics.NarrowestLine) return null;
        return totalH <= rect.Height * 1.08f + 2 && maxW <= wrapWidth * 1.05f + 2 ? lines : null;   // 높이 8%·폭 5% 여유
    }

    // ───────── 원문의 굵기·글꼴 따라가기 ─────────
    // 번역 때 블록마다 잰 획 굵기·대비(SrcThick·SrcContrast)로 식자할 때 정함
    // 문턱은 한 책에서 잰 잠정값이라 다른 책·해상도에선 다시 재야 함 (하네스 translate의 glyph 기록, lettercmp)

    /// <summary>글자 크기(원본 px)가 이보다 작으면 획 굵기·대비를 안 믿음 (획이 2~3px뿐이라 굵게 재짐)</summary>
    internal const double StrokeMinEm = 28;
    /// <summary>굵은 획 ÷ 글자 크기가 이 이하면 보통, <see cref="BoldMin"/> 이상이면 굵게 (사이는 쪽의 다수를 따름)</summary>
    internal const double RegularMax = 0.107, BoldMin = 0.118;
    /// <summary>세로 획 ÷ 가로 획이 이 이상이면 명조 (표본이 적은 잠정값)</summary>
    internal const double SerifMin = 1.75;

    /// <summary>원문의 굵기·글꼴 판정을 블록 속성(BoldOverride·FontFamily)으로 풀어 넣은 목록을 만듦 (식자 진입점마다 먼저 거침)</summary>
    /// <remarks>
    /// 굵기(LetterAutoWeight): 원문 획이 뚜렷이 가늘면 보통, 굵으면 굵게, 불분명하면 쪽의 다수 (없으면 그대로).
    /// 글꼴(LetterAutoFamily): 명조로 읽힌 블록은 LetterSerifFamily (그 글꼴이 PC에 있을 때만).
    /// 블록에 적은 값·효과음·잰 값 없는 옛 식자 정보는 안 바뀜.
    /// </remarks>
    /// <param name="blocks">식자할 블록들</param>
    /// <param name="s">식자 설정</param>
    /// <returns>판정을 반영한 블록들 (바뀐 게 없으면 받은 목록 그대로)</returns>
    public static IReadOnlyList<TextBlockInfo> WithSourceStyle(IReadOnlyList<TextBlockInfo> blocks, AppSettings s)
    {
        if (!s.LetterAutoWeight && !s.LetterAutoFamily) return blocks;
        // 뚜렷한 굵기: 굵게 true, 보통 false, 불분명하거나 못 잼 null
        static bool? ClearWeight(TextBlockInfo b) =>
            b.SrcThick <= 0 || b.SrcEm < StrokeMinEm ? null : b.SrcThick <= RegularMax ? false : b.SrcThick >= BoldMin ? true : null;
        // 쪽의 다수 굵기: 잰 값이 있는 블록 전부로 셈 (풍선 하나를 숨기거나 바꿔도 다른 풍선은 그대로)
        bool? majority = null;
        if (s.LetterAutoWeight)
        {
            // 늦은 블록은 다수에 안 낌 (기존 굵기가 안 바뀌게)
            int bold = blocks.Count(b => b.Late == 0 && ClearWeight(b) == true), regular = blocks.Count(b => b.Late == 0 && ClearWeight(b) == false);
            majority = bold > regular ? true : regular > bold ? false : null;
        }
        bool serif = s.LetterAutoFamily && FamilyExists(s.LetterSerifFamily);
        List<TextBlockInfo>? result = null;
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (b.Sfx) continue;
            var next = b;
            // 굵기를 안 적은 블록만
            if (s.LetterAutoWeight && b.BoldOverride is not (0 or 1) && (ClearWeight(b) ?? majority) is { } bold)
                next = next with { BoldOverride = bold ? 1 : 0 };
            // 글꼴을 안 적은 블록 중 명조로 읽힌 것만
            if (serif && string.IsNullOrWhiteSpace(b.FontFamily) && b.SrcContrast >= SerifMin && b.SrcEm >= StrokeMinEm)
                next = next with { FontFamily = s.LetterSerifFamily };
            if (ReferenceEquals(next, b)) continue;
            result ??= [.. blocks];
            result[i] = next;
        }
        return result ?? blocks;
    }

    /// <summary>그릴 것: 외곽선+글자 | 외곽선만 | 글자만</summary>
    private enum DrawPart { Both, Outline, Ink }

    /// <summary>글꼴 이름 → PC에 있는지 (한 번 알아본 결과를 기억)</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> KnownFamilies = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>그 이름의 글꼴이 이 PC에 있는지 (한 번 알아본 건 기억함)</summary>
    /// <remarks>없는 글꼴을 블록에 적으면 맑은 고딕으로 떨어져 쪽 글꼴과 달라지므로 먼저 확인함.</remarks>
    /// <returns>있으면 true</returns>
    internal static bool FamilyExists(string? name) =>
        !string.IsNullOrWhiteSpace(name) && KnownFamilies.GetOrAdd(name.Trim(), n => TryFamily(n) != null);

    /// <summary>블록·쪽 설정으로 글꼴과 스타일(굵게·기울임)을 정함</summary>
    /// <returns>글꼴과 스타일 (그 글꼴에 없는 스타일이면 가능한 것으로 보정)</returns>
    private static (FontFamily Family, FontStyle Style) ResolveStyle(TextBlockInfo b, AppSettings s)
    {
        // 굵기는 블록 지정 > 쪽 설정, 기울임은 블록·쪽 중 하나라도 켜면 적용
        var style = b.BoldOverride switch { 0 => FontStyle.Regular, 1 => FontStyle.Bold, _ => s.LetterBold ? FontStyle.Bold : FontStyle.Regular };
        if (b.Italic || s.LetterItalic) style |= FontStyle.Italic;
        var family = ResolveFamily(string.IsNullOrWhiteSpace(b.FontFamily) ? s.LetterFontFamily : b.FontFamily);
        // 일부 글꼴은 일부 스타일만 있음 (없는 스타일로 Font를 만들면 던지므로 보정)
        if (!family.IsStyleAvailable(style))
        {
            foreach (var cand in new[] { style & ~FontStyle.Italic, FontStyle.Regular, FontStyle.Bold })
                if (family.IsStyleAvailable(cand)) { style = cand; break; }
        }
        return (family, style);
    }

    /// <summary>효과음 블록(Sfx)의 그리기 꼴로 바꿈: 기본 굵게, 세로면 글자를 한 줄에 하나씩 쌓음 (빈칸은 뺌)</summary>
    /// <remarks>직접 나눈 줄이 있으면 그 줄 그대로. PlanCore(크기 재기)와 DrawBlock(그리기)이 같이 써서 두 번 거쳐도 같음.</remarks>
    /// <returns>바꾼 블록 (효과음이 아니면 그대로)</returns>
    internal static TextBlockInfo SfxStyle(TextBlockInfo b)
    {
        if (!b.Sfx) return b;
        int bold = b.BoldOverride < 0 ? 1 : b.BoldOverride;   // 굵기를 안 적었으면 굵게
        if (b.Vertical && !b.ManualLines)
        {
            var chars = b.Translation.Where(c => !char.IsWhiteSpace(c)).Select(c => c.ToString());
            return b with { Translation = string.Join("\n", chars), ManualLines = true, BoldOverride = bold };
        }
        return bold == b.BoldOverride ? b : b with { BoldOverride = bold };
    }

    /// <summary>효과음 글자 크기의 상한 (풍선이 없어 블록 자리에 맞춤, 여기서부터 LargestFit이 줄여 감)</summary>
    /// <remarks>가로는 자리 높이의 85%와 글자당 폭, 세로는 자리 폭의 90%와 글자당 높이 중 작은 쪽.</remarks>
    /// <returns>상한 크기(px)</returns>
    private static float SfxCap(RectangleF rect, TextBlockInfo b)
    {
        // 직접 나눈 줄은 줄 수·가장 긴 줄로 잼 (글자 수로 재면 "두근\n두근"의 상한이 반으로 줆)
        var lines = b.ManualLines ? b.Translation.Split('\n').Select(l => l.Count(c => !char.IsWhiteSpace(c))).ToList() : null;
        int chars = Math.Max(1, b.Translation.Count(c => !char.IsWhiteSpace(c)));
        float cap;
        if (b.Vertical)
        {
            int n = Math.Max(1, lines?.Count ?? chars);   // 세로는 한 줄에 한 글자
            cap = Math.Min(rect.Width * 0.9f, rect.Height / n * 0.95f);
        }
        else
        {
            int n = Math.Max(1, lines?.Count ?? 1);
            int widest = Math.Max(1, lines?.Max() ?? chars);
            cap = Math.Min(rect.Height * 0.85f / n, rect.Width / widest * 1.05f);
        }
        return Math.Clamp(cap, MinSize, 1000);
    }

    /// <summary>줄 간격 배율 (블록에 안 적었으면(0) 쪽 설정을 따름)</summary>
    private static float LineSpacing(TextBlockInfo b, AppSettings s) =>
        (float)Math.Clamp(b.LineSpacing > 0 ? b.LineSpacing : s.LetterLineSpacing, 0.6, 3.0);

    /// <summary>여백 없는 글 측정·그리기 형식 (기본 형식은 글자 양옆 여백 때문에 폭이 부풀려짐)</summary>
    /// <remarks>스레드마다 하나 (GDI+ 객체는 두 스레드가 같이 쓰면 던짐 — 결과 창의 미리보기와 작업의 식자가 겹침)</remarks>
    private static StringFormat Typographic => t_typographic ??= new(StringFormat.GenericTypographic)
    {
        FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap,
    };
    [ThreadStatic] private static StringFormat? t_typographic;

    /// <summary>한 블록의 글을 어절 단위로 재 둔 것 (기준 크기로 한 번만 재고 크기마다 곱해 씀)</summary>
    private sealed class WordMetrics
    {
        /// <summary>측정에 쓴 기준 글자 크기(px)</summary>
        private const float Reference = 100;
        private readonly string[][] _words;     // 줄바꿈으로 나뉜 문단마다의 어절
        private readonly float[][] _unit;       // 어절 폭 (글자 크기 1px 기준)
        private readonly float _space;          // 어절 사이 간격 (글자 크기 1px 기준, 사용자 배율 적용)
        private readonly float _lineHeight;     // 한 줄의 높이 (글자 크기 1px 기준)
        private readonly int _letters;          // 공백을 뺀 글자 수

        public WordMetrics(Graphics g, FontFamily family, FontStyle style, string text, AppSettings s)
        {
            using var font = new Font(family, Reference, style, GraphicsUnit.Pixel);
            float W(string t) => g.MeasureString(t, font, PointF.Empty, Typographic).Width / Reference;
            _words = text.Split('\n').Select(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();   // 직접 넣은 줄바꿈은 존중
            _unit = _words.Select(p => p.Select(W).ToArray()).ToArray();
            _space = W(" ") * (float)Math.Clamp(s.LetterWordSpacing, 0.3, 2.0);
            _lineHeight = font.GetHeight(g) / Reference;
            _letters = _words.Sum(p => p.Sum(w => w.Length));
        }

        /// <summary>그 크기에서 어절 사이 간격(px)</summary>
        public float SpaceAt(float size) => _space * size;

        /// <summary>그 크기에서 한 줄 높이(px)</summary>
        public float LineHeightAt(float size) => _lineHeight * size;

        /// <summary>그 크기에서 줄과 다음 줄 사이의 거리(px)</summary>
        private static float AdvanceAt(float size, float spacing) => size * LineAdvanceEm * spacing;

        /// <summary>줄 폭 maxWidth로 어절을 줄에 담음 (줄 수는 그대로 두고 줄 폭을 좁혀 줄 길이를 고르게 함)</summary>
        /// <remarks>"세상엔 길거리에서 / 코스프레" 대신 "세상엔 / 길거리에서 / 코스프레"가 되게 함.</remarks>
        /// <param name="widest">가장 긴 줄의 폭(px)</param>
        /// <returns>줄들, 어절 하나가 줄보다 길면 null</returns>
        private List<string>? Wrap(float size, float maxWidth, out float widest)
        {
            widest = 0;
            float longestWord = _unit.SelectMany(p => p).DefaultIfEmpty(0).Max() * size;
            if (longestWord > maxWidth) return null;

            int target = Count(size, maxWidth);
            float lo = longestWord, hi = maxWidth;
            for (int i = 0; i < 8 && hi - lo > 1; i++)
            {
                float mid = (lo + hi) / 2;
                if (Count(size, mid) <= target) hi = mid; else lo = mid;
            }

            var lines = new List<string>();
            float space = _space * size;
            for (int p = 0; p < _words.Length; p++)
            {
                var line = new List<string>();
                float width = 0;
                for (int k = 0; k < _words[p].Length; k++)
                {
                    float w = _unit[p][k] * size;
                    if (line.Count > 0 && width + space + w > hi)
                    {
                        lines.Add(string.Join(' ', line)); widest = Math.Max(widest, width);
                        line.Clear(); width = 0;
                    }
                    width += (line.Count > 0 ? space : 0) + w;
                    line.Add(_words[p][k]);
                }
                lines.Add(string.Join(' ', line)); widest = Math.Max(widest, width);
            }
            return lines;
        }

        /// <summary>그 줄 폭으로 담을 때 필요한 줄 수</summary>
        private int Count(float size, float maxWidth)
        {
            int lines = 0;
            float space = _space * size;
            foreach (var paragraph in _unit)
            {
                lines++;
                float width = 0;
                bool any = false;
                foreach (float unit in paragraph)
                {
                    float w = unit * size;
                    if (any && width + space + w > maxWidth) { lines++; width = 0; any = false; }
                    width += (any ? space : 0) + w;
                    any = true;
                }
            }
            return lines;
        }

        /// <summary>이 크기로 풍선 안에 넣을 줄 나눔을 고름</summary>
        /// <remarks>들어가는지는 <see cref="Classic"/>이 정함 (글자 크기는 줄 나눔 규칙을 안 탐).
        /// 들어가면 어절 사이의 모든 나눔에서 값이 가장 싼 것을 고르고(<see cref="LineBreaks.Choose"/>), 문단이 여럿이거나 못 고르면 Classic의 줄 그대로.</remarks>
        /// <param name="box">글이 놓일 자리와 모양</param>
        /// <param name="spacing">줄 간격 배율</param>
        /// <param name="choose">false면 고르지 않고 Classic의 줄 그대로 (효과음)</param>
        /// <returns>줄들, 어절을 꺾지 않고는 안 들어가면 null</returns>
        public List<string>? Arrange(float size, BlockLayout box, float spacing, bool choose = true)
        {
            var classic = Classic(size, box, spacing);
            if (classic == null || !choose || _words.Length != 1) return classic;
            var words = _words[0];
            var widths = new double[words.Length];
            for (int k = 0; k < words.Length; k++) widths[k] = _unit[0][k] * size;
            var place = new LineBreaks.Place(box.Rect.Width, box.Rect.Height, box.Round, LineHeightAt(size), AdvanceAt(size, spacing), size, _letters);
            if (LineBreaks.Choose(words, widths, SpaceAt(size), place) is not { } cuts) return classic;
            var lines = new List<string>(cuts.Length);
            for (int i = 0; i < cuts.Length; i++)
                lines.Add(string.Join(' ', words, cuts[i], (i + 1 < cuts.Length ? cuts[i + 1] : words.Length) - cuts[i]));
            return lines;
        }

        /// <summary>이 크기로 풍선 안에 어절째 들어가는지</summary>
        public bool Fits(float size, BlockLayout box, float spacing) => Classic(size, box, spacing) != null;

        /// <summary>줄 폭을 여러 가지로 잡아 가장 여유 있는 줄 나눔을 찾음 (들어가는지의 판정)</summary>
        /// <returns>줄들, 어절을 꺾지 않고는 안 들어가면 null</returns>
        private List<string>? Classic(float size, BlockLayout box, float spacing)
        {
            float lineH = LineHeightAt(size), advance = AdvanceAt(size, spacing);
            var rect = box.Rect;
            List<string>? best = null;
            float bestScore = 1.0001f;
            foreach (float part in box.Round ? RoundWidths : BoxWidths)
            {
                float wrap = Math.Min(rect.Width * part, box.Round ? rect.Width : Math.Max(rect.Width, box.MaxWrap));
                if (Wrap(size, wrap, out float widest) is not { } lines) continue;
                // 좁은 풍선에서 한 줄에 한 자씩 쌓이는 크기는 버림
                // 한 줄 두 자까지는 받아들임: 사람 식자도 좁은 풍선은 줄당 두 자쯤 (사용자 결정)
                if (_letters > 6 && lines.Count > 2 && widest < size * NarrowestLine) continue;
                float height = lineH + (lines.Count - 1) * advance;
                float score;
                if (box.Round)
                {
                    // 글 덩어리의 네 귀가 풍선 안에 들어가야 함 (풍선은 타원~둥근 사각형 중간이라 지수 2.6 곡선으로 봄)
                    // 자리는 이미 실제보다 13%쯤 작게 잰 값이라 그만큼이 테두리 여유임
                    // 세로 한도 0.50보다 조이면 글자가 사람 식자보다 작아짐
                    float a = rect.Width * 0.50f, b = rect.Height * 0.50f;
                    score = MathF.Pow(widest / 2 / a, 2.6f) + MathF.Pow(height / 2 / b, 2.6f);
                }
                else
                    score = Math.Max(widest / (rect.Width * 1.05f + 2), height / (rect.Height + 2));
                if (score < bestScore) { bestScore = score; best = lines; }
            }
            return best;
        }

        /// <summary>글이 길 때 가장 긴 줄의 최소 폭(em), 두 자 폭 (한 자씩 쌓이는 것만 막음)</summary>
        public const float NarrowestLine = 1.7f;

        /// <summary>시험할 줄 폭 비율 (자리 폭 기준), 둥근 풍선용</summary>
        private static readonly float[] RoundWidths = [0.92f, 0.80f, 0.68f, 0.56f, 0.44f];
        /// <summary>시험할 줄 폭 비율 (자리 폭 기준), 네모 자리용</summary>
        private static readonly float[] BoxWidths = [1.00f, 0.85f, 0.70f];
    }

    /// <summary>OpenCV Mat(BGR 8UC3)을 GDI+ Bitmap(24bppRgb)으로 바꿈 (stride가 달라 행 단위로 복사)</summary>
    /// <param name="mat">BGR 또는 gray 그림</param>
    /// <returns>새 Bitmap (호출한 쪽이 해제)</returns>
    private static unsafe Bitmap ToBitmap(Mat mat)
    {
        using var bgr = mat.Channels() == 3 ? mat.Clone() : mat.CvtColor(ColorConversionCodes.GRAY2BGR);
        var bmp = new Bitmap(bgr.Width, bgr.Height, PixelFormat.Format24bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
        try
        {
            long srcStep = (long)bgr.Step();
            int rowBytes = bgr.Width * 3;
            for (int y = 0; y < bgr.Height; y++)
            {
                var src = bgr.DataPointer + y * srcStep;
                var dst = data.Scan0 + y * data.Stride;
                Buffer.MemoryCopy((void*)src, (void*)dst, rowBytes, rowBytes);
            }
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }

    /// <summary>GDI+ Bitmap(24bppRgb)을 OpenCV Mat(BGR 8UC3)으로 바꿈 (행 단위로 복사)</summary>
    /// <returns>새 Mat (호출한 쪽이 해제)</returns>
    private static unsafe Mat ToMat(Bitmap bmp)
    {
        var mat = new Mat(bmp.Height, bmp.Width, MatType.CV_8UC3);
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            long dstStep = (long)mat.Step();
            int rowBytes = bmp.Width * 3;
            for (int y = 0; y < bmp.Height; y++)
            {
                var src = data.Scan0 + y * data.Stride;
                var dst = mat.DataPointer + y * dstStep;
                Buffer.MemoryCopy((void*)src, (void*)dst, rowBytes, rowBytes);
            }
        }
        finally { bmp.UnlockBits(data); }
        return mat;
    }

    /// <summary>블록 글 길이 상한 (자리 계산과 그리기 둘 다 같은 길이로 자름)</summary>
    /// <remarks>GDI+ 글 API는 문자열이 32K자쯤 넘으면 "generic error"로 던짐. 풍선 글은 수백 자라 정상 글은 안 바뀜.</remarks>
    internal const int MaxTextChars = 4000;

    /// <summary>글이 상한(MaxTextChars)보다 길면 잘라서 돌려줌</summary>
    /// <returns>잘라낸 블록 (짧으면 그대로)</returns>
    private static TextBlockInfo ClampText(TextBlockInfo b)
    {
        if (b.Translation is not { Length: > MaxTextChars }) return b;   // null이면 그대로 (PlanCore가 건너뜀, 여기서 던지면 장 전체가 실패함)
        int cut = char.IsHighSurrogate(b.Translation[MaxTextChars - 1]) ? MaxTextChars - 1 : MaxTextChars;   // 서로게이트 쌍은 안 쪼갬
        return b with { Translation = b.Translation[..cut] };
    }

    /// <summary>블록 하나를 그리고 그린 글자 크기를 돌려줌</summary>
    /// <param name="plan">자리·크기 계획 (PlanCore 결과)</param>
    /// <param name="draw">false면 안 그리고 크기·줄만 구함</param>
    /// <param name="linesOut">그린(그릴) 줄을 담을 목록, 없으면 null</param>
    /// <param name="outlineColor">외곽선 색 덮어쓰기 (자동 반전이 넘김)</param>
    /// <param name="part">그릴 것: 외곽선+글자 / 외곽선만 / 글자만 (줄 나눔·크기는 같음)</param>
    /// <param name="boundsOut">그린 글의 자리(돌리기 전, 외곽선 포함)를 담을 목록, 없으면 null. 안 그리면 안 담음</param>
    /// <returns>그린 글자 크기(px)</returns>
    private static float DrawBlock(Graphics g, TextBlockInfo b, BlockLayout plan, Color color, AppSettings s, bool draw = true, List<string>? linesOut = null,
        Color? outlineColor = null,
        DrawPart part = DrawPart.Both, List<RectangleF>? boundsOut = null)
    {
        b = SfxStyle(NormalizeNewlines(ClampText(b)));
        var (family, style) = ResolveStyle(b, s);
        // 블록 지정이 없으면(빈 문자열) 쪽 설정을 따름
        var alignName = string.IsNullOrEmpty(b.Align) ? s.LetterAlign : b.Align;
        var align = alignName switch { "Left" => StringAlignment.Near, "Right" => StringAlignment.Far, _ => StringAlignment.Center };
        float spacing = LineSpacing(b, s);
        var words = new WordMetrics(g, family, style, b.Translation, s);

        // 세로쓰기 원문도 한국어는 가로로 그림 (국내 식자 관행)
        // 줄은 어절 단위로 직접 짬 (GDI+ 기본 래핑은 CJK를 아무 글자에서나 꺾음)
        float Draw(IReadOnlyList<string> lines, float size)   // 줄들을 그리고(draw면) 크기를 돌려줌
        {
            linesOut?.AddRange(lines);
            if (draw)
            {
                var box = DrawLines(g, lines, family, style, size, size * LineAdvanceEm * spacing, words.SpaceAt(size), plan.Rect, align, color,
                    OutlineOf(b, s, size, outlineColor), (float)b.RotationDeg, plan.Fixed, part);
                boundsOut?.Add(box);
            }
            return size;
        }
        float wrapWidth = Math.Min(plan.Rect.Width * WordOverflowAllow, Math.Max(plan.Rect.Width, plan.MaxWrap));

        if (b.ManualLines)
        {
            // 줄 직접 나눈 블록: 크기를 적었으면 그대로(넘쳐도), 자동이면 들어갈 때까지 줄임
            var typed = TypedLines(b.Translation);
            if (plan.Fixed) return Draw(typed, plan.Size);
            for (float size = plan.Size; size >= MinSize; size *= 0.95f)
                if (TypedLinesFit(g, typed, family, style, size, plan, spacing, words.SpaceAt(size))) return Draw(typed, size);
            return Draw(typed, MinSize);
        }

        if (plan.Fixed)
        {
            // 크기를 적은 블록: 줄이지도 어절을 꺾지도 않음 (자리에 안 들어가면 어절 단위로 넘치게 둠)
            if (words.Arrange(plan.Size, plan, spacing, !b.Sfx) is { } fit) return Draw(fit, plan.Size);
            using var font = new Font(family, plan.Size, style, GraphicsUnit.Pixel);
            float widest = b.Translation.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => g.MeasureString(w, font, PointF.Empty, Typographic).Width).DefaultIfEmpty(0).Max();
            return Draw(WrapByWords(g, b.Translation, font, Math.Max(wrapWidth, widest + 1), out _).Split('\n'), plan.Size);
        }

        // ① 75%까지 줄여 어절째 → ② 긴 어절을 글자 단위로 꺾음 → ③ 최소 크기로 넘쳐도 그림
        for (float size = plan.Size; size >= Math.Max(MinSize, plan.Size * ShrinkBeforeBreak); size *= 0.95f)
            if (words.Arrange(size, plan, spacing, !b.Sfx) is { } lines) return Draw(lines, size);
        for (float size = plan.Size; size >= MinSize; size *= 0.92f)
            if (BrokenLines(g, b.Translation, family, style, size, plan, spacing) is { } lines) return Draw(lines, size);

        using var smallest = new Font(family, MinSize, style, GraphicsUnit.Pixel);
        return Draw(WrapByWords(g, b.Translation, smallest, wrapWidth, out _).Split('\n'), MinSize);
    }

    /// <summary>줄마다 어절을 경로로 쌓아 외곽선+채움으로 그림 (줄 간격·어절 간격·정렬·회전을 직접 제어)</summary>
    /// <remarks>왼쪽·오른쪽 정렬도 글 덩어리를 자리 한가운데 두고 그 안에서 맞춤 (사람 식자 관행).</remarks>
    /// <param name="lines">그릴 줄들 (줄 앞 공백은 들여쓰기)</param>
    /// <param name="lineAdvance">줄 시작에서 다음 줄 시작까지 거리(px)</param>
    /// <param name="wordGap">어절 사이 간격(px)</param>
    /// <param name="outline">외곽선 펜 폭(px)과 색</param>
    /// <param name="rotationDeg">자리 중심 기준 회전각(도)</param>
    /// <param name="overflowBothWays">true면 자리보다 높은 글을 가운데 두고 위아래로 넘침 (크기를 적은 블록)</param>
    /// <param name="part">그릴 것 (외곽선 / 글자 / 둘 다)</param>
    /// <returns>글(외곽선 포함)을 감싼 사각형, 돌리기 전 자리. 그릴 글자가 없으면 빈 사각형</returns>
    private static RectangleF DrawLines(Graphics g, IReadOnlyList<string> lines, FontFamily family, FontStyle style, float size,
        float lineAdvance, float wordGap, RectangleF rect, StringAlignment align, Color color, (float Pen, Color Color) outline, float rotationDeg,
        bool overflowBothWays = false, DrawPart part = DrawPart.Both)
    {
        using var font = new Font(family, size, style, GraphicsUnit.Pixel);
        float lineH = font.GetHeight(g);
        float totalH = lines.Count == 0 ? 0 : lineAdvance * (lines.Count - 1) + lineH;
        // 자리보다 높은 글은 위에서부터 아래로 넘침 (overflowBothWays면 위아래로 고르게)
        float y = rect.Y + (overflowBothWays ? (rect.Height - totalH) / 2 : Math.Max(0, (rect.Height - totalH) / 2));

        float Width(string t) => g.MeasureString(t, font, PointF.Empty, Typographic).Width;

        // 줄마다 (앞 들여쓰기, 어절들, 어절 폭들, 줄 폭)
        var laid = new List<(float Indent, string[] Words, float[] Widths, float Total)>();
        foreach (var line in lines)
        {
            int lead = line.Length - line.TrimStart(' ').Length;      // 줄 앞 공백 = 들여쓰기
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var widths = parts.Select(Width).ToArray();
            float indent = lead * wordGap;
            laid.Add((indent, parts, widths, indent + widths.Sum() + Math.Max(0, parts.Length - 1) * wordGap));
        }
        float blockW = laid.Count == 0 ? 0 : laid.Max(l => l.Total);
        float center = rect.X + rect.Width / 2;

        using var path = new GraphicsPath();
        foreach (var (indent, parts, widths, total) in laid)
        {
            float x = align switch
            {
                StringAlignment.Near => center - blockW / 2,
                StringAlignment.Far => center + blockW / 2 - total,
                _ => center - total / 2,
            } + indent;
            for (int i = 0; i < parts.Length; i++)
            {
                path.AddString(parts[i], family, (int)style, size, new PointF(x, y), Typographic);
                x += widths[i] + wordGap;
            }
            y += lineAdvance;
        }

        // 돌리기 전의 글 자리 (외곽선이 밖으로 나가는 만큼 넓힘)
        var bounds = OperatingSystem.IsWindowsVersionAtLeast(6, 1) && path.PointCount > 0 ? path.GetBounds() : RectangleF.Empty;
        if (!bounds.IsEmpty && outline.Pen > 0) bounds.Inflate(outline.Pen / 2, outline.Pen / 2);

        if (Math.Abs(rotationDeg) > 0.05f)
        {
            using var m = new Matrix();
            m.RotateAt(rotationDeg, new PointF(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            path.Transform(m);
        }

        // 외곽선(halo)으로 어떤 배경에서도 읽히게 함
        if (outline.Pen > 0 && part != DrawPart.Ink)
        {
            using var halo = new Pen(outline.Color, outline.Pen) { LineJoin = LineJoin.Round };
            g.DrawPath(halo, path);
        }
        if (part == DrawPart.Outline) return bounds;   // 글자는 모든 블록의 외곽선 뒤에 그림 (Render)
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        return bounds;
    }

    /// <summary>어절(공백) 단위로 줄을 나눔 (어절이 중간에 꺾이지 않음)</summary>
    /// <remarks>어절 하나가 줄 폭을 넘으면 그 어절만 글자 단위로 고르게 쪼갬 (들여쓰기 없음).</remarks>
    /// <param name="maxWidth">줄 폭 상한(px)</param>
    /// <param name="brokeWord">어절을 글자 단위로 쪼갰으면 true</param>
    /// <returns>줄바꿈(\n)으로 이은 줄들</returns>
    private static string WrapByWords(Graphics g, string text, Font font, float maxWidth, out bool brokeWord) =>
        WrapByWords(g, text, font, maxWidth, out brokeWord, out _);

    /// <summary>꺾인 어절 조각의 최소 평균 글자 수 (이보다 잘게 꺾이는 크기는 안 씀, BrokenLines)</summary>
    private const float MinPieceLetters = 2.5f;

    /// <summary>위와 같고 가장 잘게 꺾인 어절의 조각당 글자 수도 돌려줌</summary>
    /// <param name="pieceLetters">가장 잘게 꺾인 어절의 조각당 평균 글자 수 (꺾인 어절이 없으면 아주 큰 값)</param>
    private static string WrapByWords(Graphics g, string text, Font font, float maxWidth, out bool brokeWord, out float pieceLetters)
    {
        float W(string t) => t.Length == 0 ? 0 : g.MeasureString(t, font).Width;

        brokeWord = false;
        pieceLetters = float.MaxValue;
        var lines = new List<string>();
        foreach (var rawLine in text.Split('\n'))   // 직접 넣은 줄바꿈은 존중
        {
            string line = "";
            foreach (var word in rawLine.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (W(candidate) <= maxWidth) { line = candidate; continue; }

                if (line.Length > 0) { lines.Add(line); line = ""; }
                if (W(word) <= maxWidth) { line = word; continue; }

                // 어절이 줄보다 길어도 WordOverflowAllow배까지는 통째로 둠: 꺾기보다 읽기 좋음 (사용자 결정)
                if (W(word) <= maxWidth * WordOverflowAllow) { line = word; continue; }

                // 그래도 넘으면 글자 단위로 쪼갬 (조각 수는 줄에 들어가는 최소로, 길이는 고르게)
                // 쪼갠 줄을 들여 쓰면 좁은 풍선에서 한두 자씩 쌓이므로 들이지 않음
                brokeWord = true;
                var runes = word.EnumerateRunes().Select(r => r.ToString()).ToArray();
                string[] pieces = [word];
                for (int n = 2; n <= runes.Length; n++)
                {
                    // n조각으로 고르게 (앞 조각부터 한 자씩 더 줌)
                    var cut = new string[n];
                    for (int k = 0, at = 0; k < n; k++)
                    {
                        int take = runes.Length / n + (k < runes.Length % n ? 1 : 0);
                        cut[k] = string.Concat(runes.Skip(at).Take(take));
                        at += take;
                    }
                    pieces = cut;
                    if (cut.All(c => W(c) <= maxWidth)) break;
                }
                pieceLetters = Math.Min(pieceLetters, (float)runes.Length / pieces.Length);
                lines.AddRange(pieces.Take(pieces.Length - 1));
                line = pieces[^1];
            }
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    /// <summary>긴 어절을 통째로 둘 때 허용하는 줄 폭 초과 배율: 꺾는 것보다 읽기 좋음 (사용자 결정)</summary>
    public const float WordOverflowAllow = 1.3f;

    /// <summary>글꼴 이름을 FontFamily로 바꿈 (PC에 없으면 맑은 고딕, 그것도 없으면 기본 산세리프)</summary>
    internal static FontFamily ResolveFamily(string name) => TryFamily(name) ?? TryFamily("Malgun Gothic") ?? FontFamily.GenericSansSerif;

    /// <summary>그 이름의 글꼴 (PC에 없으면 null, GDI+가 던지는 걸 잡음)</summary>
    private static FontFamily? TryFamily(string name)
    {
        try { return new FontFamily(name); }
        catch { return null; }
    }

    /// <summary>"#RRGGBB"를 색으로 바꿈 (꼴이 틀리면 fallback)</summary>
    private static Color ParseColor(string hex, Color fallback) =>
        hex.StartsWith('#') && hex.Length == 7 ? ParseColor(hex) : fallback;

    /// <summary>"#RRGGBB"를 색으로 바꿈 (꼴이 틀리거나 읽기 실패면 검정)</summary>
    private static Color ParseColor(string hex)
    {
        try
        {
            if (hex.StartsWith('#') && hex.Length == 7)
                return Color.FromArgb(
                    Convert.ToInt32(hex[1..3], 16),
                    Convert.ToInt32(hex[3..5], 16),
                    Convert.ToInt32(hex[5..7], 16));
        }
        catch { }
        return Color.Black;
    }
}
