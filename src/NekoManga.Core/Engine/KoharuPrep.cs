// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/bubbleLayout/preprocess.ts를 옮김
namespace NekoManga.Core.Engine;

/// <summary>Koharu 쪽 구성 감지기의 입력 만들기 — 긴 변을 1920에 맞춰 흰 캔버스 왼쪽 위에 붙이고 ImageNet 정규화</summary>
internal static class KoharuPrep
{
    /// <summary>모델 입력 한 변</summary>
    public const int InputSize = 1920;

    private static readonly double[] Mean = [0.485, 0.456, 0.406];
    private static readonly double[] Std = [0.229, 0.224, 0.225];

    /// <summary>B,G,R(,A) 픽셀을 RGB CHW 텐서로 (줄이면 면적 적분, 키우면 픽셀 중심 선형)</summary>
    /// <param name="pixels">B,G,R(,A) 차례의 연속 바이트</param>
    /// <param name="width">쪽 폭</param>
    /// <param name="height">쪽 높이</param>
    /// <param name="bytesPerPixel">3(BGR) 또는 4(BGRA)</param>
    /// <param name="canvasSide">정사각 캔버스 한 변</param>
    /// <returns>3 × canvasSide² (R,G,B 면), 쪽 밖은 흰색</returns>
    internal static float[] ToRgbChw(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, int canvasSide)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException(Loc.T("Koharu 입력 그림 크기가 올바르지 않다냥."));
        if (bytesPerPixel is not (3 or 4) || pixels.Length < (long)width * height * bytesPerPixel)
            throw new ArgumentException(Loc.T("Koharu 입력 그림 크기가 올바르지 않다냥."));
        double scale = (double)canvasSide / Math.Max(width, height);
        int resizedWidth = Math.Max(1, (int)RoundEven(width * scale));
        int resizedHeight = Math.Max(1, (int)RoundEven(height * scale));
        int plane = canvasSide * canvasSide;
        var output = new float[plane * 3];
        var columns = ResizeWeights(width, resizedWidth);
        var rows = ResizeWeights(height, resizedHeight);
        var horizontal = new float[resizedWidth * height];
        for (int channel = 0; channel < 3; channel++)
        {
            double mean = Mean[channel], std = Std[channel];
            int offset = channel * plane;
            Array.Fill(output, (float)((1 - mean) / std), offset, plane);
            // 가로로 먼저 (원본은 Float32Array에 담음)
            for (int y = 0; y < height; y++)
                for (int x = 0; x < resizedWidth; x++)
                {
                    var (first, weights) = columns[x];
                    double value = 0;
                    int at = (y * width + first) * bytesPerPixel + 2 - channel;
                    for (int i = 0; i < weights.Length; i++) value += weights[i] * pixels[at + i * bytesPerPixel];
                    horizontal[y * resizedWidth + x] = (float)value;
                }
            // 세로로, 바이트 값으로 짝수 반올림한 뒤 정규화
            for (int y = 0; y < resizedHeight; y++)
            {
                var (first, weights) = rows[y];
                for (int x = 0; x < resizedWidth; x++)
                {
                    double value = 0;
                    int at = first * resizedWidth + x;
                    for (int i = 0; i < weights.Length; i++) value += weights[i] * horizontal[at + i * resizedWidth];
                    output[offset + y * canvasSide + x] = (float)((RoundEven(value) / 255 - mean) / std);
                }
            }
        }
        return output;
    }

    /// <summary>출력 칸마다 기여하는 입력 칸 (첫 칸, 무게들) — 줄이면 면적, 키우면 중심 선형</summary>
    /// <param name="input">입력 길이</param>
    /// <param name="output">출력 길이</param>
    /// <returns>출력 칸 수만큼의 (첫 칸, 무게)</returns>
    private static (int First, double[] Weights)[] ResizeWeights(int input, int output)
    {
        double scale = (double)input / output;
        var result = new (int, double[])[output];
        for (int destination = 0; destination < output; destination++)
        {
            // 키우기(같은 크기 포함): 픽셀 중심 선형
            if (scale <= 1)
            {
                double point = Math.Max(0, Math.Min(input - 1, (destination + 0.5) * scale - 0.5));
                int first = (int)Math.Floor(point);
                double fraction = point - first;
                result[destination] = (first, fraction != 0 ? [1 - fraction, fraction] : [1]);
                continue;
            }
            // 줄이기: 덮는 넓이
            double start = destination * scale;
            double end = Math.Min(input, (destination + 1) * scale);
            int from = (int)Math.Floor(start);
            var weights = new double[(int)Math.Ceiling(end) - from];
            for (int offset = 0; offset < weights.Length; offset++)
                weights[offset] = (Math.Min(end, from + offset + 1) - Math.Max(start, from + offset)) / scale;
            result[destination] = (from, weights);
        }
        return result;
    }

    /// <summary>반이면 짝수로, 아니면 가까운 정수로 (원본 roundEven)</summary>
    /// <param name="value">값</param>
    /// <returns>반올림한 값</returns>
    internal static double RoundEven(double value)
    {
        double lower = Math.Floor(value);
        return value - lower == 0.5 ? lower + (lower % 2) : JsRound(value);
    }

    /// <summary>JS Math.round — 반은 +∞ 쪽으로</summary>
    /// <param name="value">값</param>
    /// <returns>반올림한 값</returns>
    internal static double JsRound(double value)
    {
        double floor = Math.Floor(value);
        return value - floor >= 0.5 ? floor + 1 : floor;
    }
}
