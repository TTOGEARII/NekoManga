using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>쪽 그림에서 말풍선 안의 글자 블록을 찾아 읽고, 읽은 글의 글자 수를 문자 종류별로 셈 (모델 둘: 글자 블록 찾기 + 글 읽기). 효과음은 안 읽음</summary>
public sealed class PageTextReader(OnnxEnv env)
{
    /// <summary>한 쪽에서 읽는 블록 수의 상한 (큰 것부터 — 글이 빽빽한 쪽에서 시간이 끝없이 늘지 않게)</summary>
    internal const int MaxBlocks = 16;

    private readonly TextDetector _detector = new(env);
    private readonly HayaiOcr _ocr = new(env);

    private string? _error;

    /// <summary>모델 파일이 다 있는지</summary>
    public bool IsReady => _detector.IsReady && _ocr.IsReady;

    /// <summary>반환: 마지막 Read가 읽다 난 오류로 실패했으면 그 글 (돌려주고 비움). 그림을 못 연 것은 오류가 아님</summary>
    public string? TakeError()
    {
        var error = _error;
        _error = null;
        return error;
    }

    /// <summary>쪽 하나의 글자 수를 셈</summary>
    /// <param name="path">쪽 그림 파일</param>
    /// <returns>문자 종류별 글자 수 (글이 없으면 0). 그림을 못 읽었거나 읽다 실패하면 null</returns>
    public LetterCounts? Read(string path)
    {
        bool opened = false;
        try
        {
            using var img = ImgIo.Read(path, ImreadModes.Color);
            if (img.Empty()) return null;
            opened = true;
            var found = _detector.Detect(img);
            List<DetectedBlock> blocks;
            using (found.TextMask)
            using (var gray = new Mat())
            {
                Cv2.CvtColor(img, gray, ColorConversionCodes.BGR2GRAY);
                // 말풍선(고른 바탕) 안의 글만 읽음 — 그림 위에 얹힌 효과음은 뺌
                blocks = [.. found.Blocks.Where(b => InBubble(gray, found.TextMask, b))
                    .OrderByDescending(b => (long)(b.X2 - b.X1) * (b.Y2 - b.Y1)).Take(MaxBlocks)];
            }
            if (blocks.Count == 0) return new LetterCounts();
            var crops = blocks.Select(b => new Mat(img, new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1))).ToList();
            try
            {
                var total = new LetterCounts();
                foreach (var text in _ocr.RecognizeBatch(crops)) total += LanguageJudge.Count(text);
                return total;
            }
            finally
            {
                foreach (var crop in crops) crop.Dispose();
            }
        }
        // 쪽 하나를 읽다 난 어떤 예외든 그 쪽만 못 읽음 (찾기가 파일 하나로 멈추지 않게)
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 그림을 연 뒤에 난 것만 읽기 오류 (파일이 없거나 잠긴 것은 그 쪽의 문제)
            if (opened) _error = ex.Message;
            return null;
        }
    }

    /// <summary>블록이 말풍선 안의 글인지 (블록 자리의 그림·획 마스크로 봄)</summary>
    private static bool InBubble(Mat gray, Mat textMask, DetectedBlock block)
    {
        var rect = new Rect(block.X1, block.Y1, block.X2 - block.X1, block.Y2 - block.Y1);
        using var g = new Mat(gray, rect);
        using var m = new Mat(textMask, rect);
        return FlatBubbleFilter.InBubble(g, m);
    }
}
