using System.Text;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>PP-OCR 줄 감지·줄 인식의 모델 밖 계산: 감지 입력(흰 캔버스), 확률 지도 → 줄 상자, 읽는 차례, 줄 입력, CTC 풀기</summary>
/// <remarks>기준은 모델 저장소(Kellenok/PP-OCRv6_manga)의 examples/onnx_openvino.py. 여기가 어긋나면 오류 없이 읽기만 나빠짐</remarks>
internal static class PpOcrLines
{
    /// <summary>감지기가 보는 쪽의 긴 변 (모델 권장값, 쪽 그림을 이 크기로 줄여 학습함)</summary>
    internal const double DetLongSide = 960;
    /// <summary>감지 입력에서 조각 둘레에 두는 흰 테의 최소 너비 (감지 배율의 px). 테가 없으면 줄을 거의 못 찾음</summary>
    internal const int Border = 16;
    /// <summary>감지 입력의 가로·세로가 맞춰야 하는 배수</summary>
    internal const int Stride = 32;
    /// <summary>확률 지도를 글자 자리로 보는 문턱</summary>
    internal const float Thresh = 0.15f;
    /// <summary>덩어리 안 확률의 평균 하한 (못 미치면 줄이 아님)</summary>
    internal const float BoxThresh = 0.25f;
    /// <summary>덩어리를 넓히는 비율 (감지기는 줄을 줄여서 내므로 넓이 × 이 값 ÷ 둘레만큼 불림)</summary>
    internal const double Unclip = 1.4;
    /// <summary>넓힌 줄의 짧은 변 하한 (감지 배율의 px)</summary>
    internal const double MinSide = 3;
    /// <summary>줄 인식 입력의 높이 (너비는 줄의 비율대로 — 세로 줄은 눕힌 뒤라 늘 높이 이상)</summary>
    internal const int RecHeight = 48;
    /// <summary>같은 띠로 묶는 세로 겹침의 하한 (짧은 쪽 높이 대비)</summary>
    internal const double BandOverlap = 0.3;

    private static readonly float[] DetMean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] DetStd = [0.229f, 0.224f, 0.225f];

    /// <summary>감지 입력의 짜임: 줄인 조각 크기, 캔버스 크기, 조각을 놓는 자리</summary>
    internal readonly record struct Canvas(int ScaledW, int ScaledH, int Width, int Height, int OffX, int OffY);

    /// <summary>조각의 감지 배율을 정함. 조각이 쪽 그림의 일부면 쪽 크기를 읽어 씀</summary>
    /// <param name="crop">블록 조각 (쪽 그림의 일부인 Mat이면 쪽 크기를 앎)</param>
    /// <returns>조각에 곱할 배율</returns>
    internal static double DetRatio(Mat crop)
    {
        crop.LocateROI(out var whole, out _);
        return DetRatio(crop.Size(), whole);
    }

    /// <summary>감지 배율: 쪽의 긴 변이 DetLongSide가 되게. 쪽을 모르는 조각은 제 크기 (큰 것만 줄임)</summary>
    /// <param name="crop">조각 크기</param>
    /// <param name="whole">조각이 든 쪽의 크기 (쪽의 일부가 아니면 조각 크기와 같음)</param>
    /// <returns>조각에 곱할 배율</returns>
    internal static double DetRatio(Size crop, Size whole) => whole == crop
        ? Math.Min(1.0, DetLongSide / Math.Max(crop.Width, crop.Height))
        : DetLongSide / Math.Max(whole.Width, whole.Height);

    /// <summary>흰 테가 조각 좌표로 몇 px인지 (줄 상자가 조각 밖으로 나갈 수 있는 한도)</summary>
    internal static int PadFor(double ratio) => (int)Math.Ceiling(Border / ratio);

    /// <summary>감지 입력의 캔버스를 정함: 조각을 같은 비율로 줄여 가운데에, 테는 Border 이상, 크기는 Stride의 배수</summary>
    /// <returns>줄인 크기·캔버스 크기·놓는 자리</returns>
    internal static Canvas CanvasFor(int w, int h, double ratio)
    {
        int sw = Math.Max(1, (int)Math.Round(w * ratio)), sh = Math.Max(1, (int)Math.Round(h * ratio));
        int cw = (int)Math.Ceiling((sw + 2 * Border) / (double)Stride) * Stride, ch = (int)Math.Ceiling((sh + 2 * Border) / (double)Stride) * Stride;
        return new Canvas(sw, sh, cw, ch, (cw - sw) / 2, (ch - sh) / 2);
    }

    /// <summary>감지 입력을 만듦: 흰 캔버스 가운데에 줄인 조각을 놓고 채널마다 평균·표준편차로 맞춤</summary>
    /// <param name="crop">블록 조각 (BGR)</param>
    /// <returns>CHW 차례의 값 (채널은 B·G·R 그대로 — 원본이 BGR 그림에 그대로 검)</returns>
    internal static float[] DetInput(Mat crop, Canvas c)
    {
        using var canvas = new Mat(c.Height, c.Width, MatType.CV_8UC3, Scalar.All(255));
        using (var small = new Mat())
        {
            Cv2.Resize(crop, small, new Size(c.ScaledW, c.ScaledH));
            using var slot = new Mat(canvas, new Rect(c.OffX, c.OffY, c.ScaledW, c.ScaledH));
            small.CopyTo(slot);
        }
        int plane = c.Width * c.Height;
        var x = new float[3 * plane];
        unsafe
        {
            for (int y = 0; y < c.Height; y++)
            {
                byte* row = (byte*)canvas.Ptr(y);
                int o = y * c.Width;
                for (int px = 0; px < c.Width; px++, o++)
                    for (int ch = 0; ch < 3; ch++)
                        x[ch * plane + o] = (row[px * 3 + ch] / 255f - DetMean[ch]) / DetStd[ch];
            }
        }
        return x;
    }

    /// <summary>감지기의 확률 지도에서 줄 상자를 뽑음</summary>
    /// <param name="prob">확률 지도 (캔버스 크기, CV_32FC1)</param>
    /// <param name="cropW">조각 너비</param>
    /// <param name="cropH">조각 높이</param>
    /// <param name="ratio">감지 배율 (흰 테가 조각 좌표로 몇 px인지 셈하는 데 씀)</param>
    /// <returns>줄 상자들 (조각 좌표. 흰 테 쪽으로 조각 밖까지 나갈 수 있음)</returns>
    internal static List<Rect> Boxes(Mat prob, Canvas c, int cropW, int cropH, double ratio)
    {
        var boxes = new List<Rect>();
        using var mask = new Mat();
        Cv2.Threshold(prob, mask, Thresh, 255, ThresholdTypes.Binary);
        using var mask8 = new Mat();
        mask.ConvertTo(mask8, MatType.CV_8UC1);
        Cv2.FindContours(mask8, out Point[][] contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
        int pad = PadFor(ratio);
        foreach (var pts in contours)
        {
            // 점 넷 미만은 줄이 될 수 없음 (점·가는 선)
            if (pts.Length < 4) continue;
            int xmin = pts.Min(p => p.X), xmax = pts.Max(p => p.X), ymin = pts.Min(p => p.Y), ymax = pts.Max(p => p.Y);
            if (Score(prob, pts, xmin, ymin, xmax, ymax) < BoxThresh) continue;
            double area = Cv2.ContourArea(pts), peri = Cv2.ArcLength(pts, true);
            if (area <= 0 || peri <= 0) continue;
            double d = area * Unclip / peri;
            var around = Cv2.MinAreaRect(pts);
            // 넓혀도 너무 가는 것은 버림
            if (Math.Min(around.Size.Width, around.Size.Height) + 2 * d < MinSide) continue;
            // 둥글게 불린 다각형의 감싼 네모 = 감싼 네모를 d만큼 키운 것. 캔버스 → 조각 좌표
            int x1 = (int)Math.Round((xmin - d - c.OffX) / c.ScaledW * cropW), x2 = (int)Math.Round((xmax + d - c.OffX) / c.ScaledW * cropW);
            int y1 = (int)Math.Round((ymin - d - c.OffY) / c.ScaledH * cropH), y2 = (int)Math.Round((ymax + d - c.OffY) / c.ScaledH * cropH);
            x1 = Math.Max(-pad, x1); y1 = Math.Max(-pad, y1); x2 = Math.Min(cropW + pad, x2); y2 = Math.Min(cropH + pad, y2);
            if (x2 - x1 < 2 || y2 - y1 < 2) continue;
            boxes.Add(Rect.FromLTRB(x1, y1, x2, y2));
        }
        return boxes;
    }

    /// <summary>덩어리(윤곽 다각형) 안 확률의 평균</summary>
    private static double Score(Mat prob, Point[] pts, int xmin, int ymin, int xmax, int ymax)
    {
        using var inside = new Mat(ymax - ymin + 1, xmax - xmin + 1, MatType.CV_8UC1, Scalar.All(0));
        Cv2.FillPoly(inside, [pts.Select(p => new Point(p.X - xmin, p.Y - ymin)).ToArray()], Scalar.All(1));
        using var roi = new Mat(prob, new Rect(xmin, ymin, xmax - xmin + 1, ymax - ymin + 1));
        return Cv2.Mean(roi, inside).Val0;
    }

    /// <summary>줄 상자를 읽는 차례로 늘어놓음</summary>
    /// <remarks>높이가 겹치는 줄끼리 띠로 묶어 위 띠부터. 띠 안은 세로쓰기(세로 줄이 절반 이상)면 오른쪽 → 왼쪽, 가로쓰기면 왼쪽 → 오른쪽</remarks>
    /// <returns>읽는 차례의 줄 상자</returns>
    internal static List<Rect> Order(IReadOnlyList<Rect> lines)
    {
        if (lines.Count == 0) return [];
        bool vertical = lines.Count(b => b.Height > b.Width) * 2 >= lines.Count;
        var bands = new List<List<Rect>>();
        foreach (var b in lines.OrderBy(b => b.Top).ThenBy(b => b.Left).ThenBy(b => b.Bottom).ThenBy(b => b.Right))
        {
            // 높이가 충분히 겹치는 첫 띠에 넣고, 없으면 새 띠
            var home = bands.FirstOrDefault(band =>
            {
                int top = band.Min(x => x.Top), bottom = band.Max(x => x.Bottom);
                return Math.Min(bottom, b.Bottom) - Math.Max(top, b.Top) >= BandOverlap * Math.Min(b.Height, bottom - top);
            });
            if (home != null) home.Add(b); else bands.Add([b]);
        }
        return [.. bands.OrderBy(band => band.Min(x => x.Top))
            .SelectMany(band => vertical ? band.OrderByDescending(x => x.Left + x.Right) : band.OrderBy(x => x.Left + x.Right))];
    }

    /// <summary>줄 인식 입력을 만듦: 세로 줄은 왼쪽으로 눕히고 높이 RecHeight에 맞춰 줄임</summary>
    /// <param name="line">줄 조각 (BGR)</param>
    /// <returns>CHW 차례의 값(-1~1, 채널은 B·G·R 그대로)과 입력 너비</returns>
    internal static (float[] Chw, int Width) RecInput(Mat line)
    {
        Mat? turned = null;
        // 세로 줄이면 반시계로 90도 (줄의 위가 왼쪽 끝이 됨 — 원본과 같은 약속)
        if (line.Height > line.Width)
        {
            turned = new Mat();
            Cv2.Rotate(line, turned, RotateFlags.Rotate90Counterclockwise);
        }
        try
        {
            var src = turned ?? line;
            int width = (int)Math.Round((double)RecHeight * src.Width / src.Height);
            using var sized = new Mat();
            Cv2.Resize(src, sized, new Size(width, RecHeight));
            int plane = width * RecHeight;
            var x = new float[3 * plane];
            unsafe
            {
                for (int y = 0; y < RecHeight; y++)
                {
                    byte* row = (byte*)sized.Ptr(y);
                    int o = y * width;
                    for (int px = 0; px < width; px++, o++)
                        for (int ch = 0; ch < 3; ch++)
                            x[ch * plane + o] = (row[px * 3 + ch] / 255f - 0.5f) / 0.5f;
                }
            }
            return (x, width);
        }
        finally { turned?.Dispose(); }
    }

    /// <summary>줄 인식 출력을 글로 풂 (CTC: 자리마다 가장 높은 글자, 빈칸 0과 이어진 같은 글자는 뺌)</summary>
    /// <param name="scores">자리 × 글자 수의 점수 (행 우선)</param>
    /// <param name="steps">자리 수</param>
    /// <param name="classes">글자 수 (사전 + 빈칸 + 띄어쓰기)</param>
    /// <returns>읽은 글. 사전 밖 번호는 건너뜀</returns>
    internal static string Decode(ReadOnlySpan<float> scores, int steps, int classes, IReadOnlyList<string> vocab)
    {
        var sb = new StringBuilder();
        int previous = -1;
        for (int t = 0; t < steps; t++)
        {
            var row = scores.Slice(t * classes, classes);
            int best = 0;
            for (int k = 1; k < classes; k++) if (row[k] > row[best]) best = k;
            if (best != 0 && best != previous && best < vocab.Count) sb.Append(vocab[best]);
            previous = best;
        }
        return sb.ToString();
    }

    /// <summary>글자 사전을 읽음 (맨 앞에 빈칸 자리, 맨 뒤에 띄어쓰기 — 모델의 글자 차례)</summary>
    /// <returns>번호 → 글자</returns>
    internal static string[] LoadVocab(string dictPath) =>
        ["blank", .. File.ReadAllLines(dictPath, Encoding.UTF8).Select(l => l.TrimEnd('\r', '\n')), " "];

    /// <summary>읽는 차례의 줄 글들을 한 글로 이음. 빈 줄은 빼고, 로마자·숫자끼리 맞닿을 때만 띄움</summary>
    /// <returns>이은 글</returns>
    internal static string Join(IReadOnlyList<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (sb.Length > 0 && IsLatin(sb[^1]) && IsLatin(line[0])) sb.Append(' ');
            sb.Append(line);
        }
        return sb.ToString();
    }

    private static bool IsLatin(char c) => c < 128 && char.IsLetterOrDigit(c);
}
