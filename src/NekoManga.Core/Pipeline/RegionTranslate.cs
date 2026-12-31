using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>영역 다시 번역의 끝</summary>
public enum RegionOutcome
{
    /// <summary>읽고 번역하고 지움</summary>
    Done,
    /// <summary>글을 못 읽음</summary>
    NoText,
    /// <summary>번역을 못 받음 (빈 글·거절·원문 그대로)</summary>
    NoTranslation,
    /// <summary>글이 이미 있는 보이는 글 상자 안이라 지울 수 없음</summary>
    Covered,
}

/// <summary>영역 하나를 다시 번역한 결과. Done일 때만 조각·블록이 있음</summary>
/// <param name="Patch">바뀐 자리의 그림 (BGR, Area 크기)</param>
/// <param name="Alpha">바뀐 픽셀 (CV_8UC1, 255 = 바뀜, Area 크기)</param>
/// <param name="Area">조각의 자리 (넘겨받은 그림의 px)</param>
/// <param name="Block">식자할 블록 (원본 좌표, Added, Late = 다시 찾은 글 — 기존 블록의 식자에 안 낌, Machine = 번역) — 획을 찾았으면 작업의 블록처럼, 상자 전체였거나 획이 남의 블록 상자 안이면 사용자 상자의 손 블록(ManualRect)</param>
/// <param name="Read">읽은 원문 (실패해도 채움 — 알림에 씀)</param>
public sealed record RegionResult(RegionOutcome Outcome, Mat? Patch, Mat? Alpha, Rect Area, TextBlockInfo? Block, string Read) : IDisposable
{
    /// <summary>조각·알파를 해제</summary>
    public void Dispose()
    {
        Patch?.Dispose();
        Alpha?.Dispose();
    }
}

/// <summary>영역 다시 번역의 순수 부품: 상자 자르기·지울 획 고르기·바뀐 조각 떼기</summary>
internal static class RegionTranslate
{
    /// <summary>받을 상자의 가장 짧은 변 (px)</summary>
    internal const int MinSide = 12;
    /// <summary>지울 획으로 믿을 가장 적은 픽셀 수</summary>
    internal const int MinStrokePx = 16;
    /// <summary>먹 찾기: 바탕을 재는 상자 안쪽 테 (px)</summary>
    internal const int RingPx = 4;
    /// <summary>먹 찾기: 테가 바탕색 ±RingTolerance 안이어야 하는 몫</summary>
    internal const double RingFlatShare = 0.7;
    internal const int RingTolerance = 24;
    /// <summary>먹 찾기: 바탕과 이만큼 넘게 다르면 먹</summary>
    internal const int InkContrast = 60;
    /// <summary>먹 찾기: 상자 폭·높이의 이 몫을 다 넘는 덩어리는 풍선 테두리</summary>
    internal const double OutlineSpan = 0.7;
    /// <summary>먹 찾기: 남은 먹이 상자 넓이의 이 몫을 넘으면 못 믿음</summary>
    internal const double MaxInkShare = 0.45;

    /// <summary>상자를 쪽 안으로 자름</summary>
    /// <param name="box">고른 상자 (그림 px)</param>
    /// <param name="page">쪽 크기</param>
    /// <returns>쪽과 겹친 부분. 폭·높이 중 하나라도 MinSide 미만이면 null</returns>
    internal static Rect? Clamp(Rect box, Size page)
    {
        var r = box & new Rect(0, 0, page.Width, page.Height);
        return r.Width < MinSide || r.Height < MinSide ? null : r;
    }

    /// <summary>상자 안이 고른 면인지 (빈 종이·민 톤 — 글자 읽기가 없는 글을 지어내지 않게)</summary>
    /// <param name="view">쪽 그림 (BGR)</param>
    /// <param name="box">상자</param>
    /// <returns>평균에서 48 넘게 다른 픽셀이 MinStrokePx 미만이면 true</returns>
    internal static bool Blank(Mat view, Rect box)
    {
        var r = box & new Rect(0, 0, view.Width, view.Height);
        if (r.Width <= 0 || r.Height <= 0) return true;
        using var part = new Mat(view, r);
        using var gray = new Mat();
        Cv2.CvtColor(part, gray, ColorConversionCodes.BGR2GRAY);
        using var off = new Mat();
        Cv2.Absdiff(gray, Scalar.All(Cv2.Mean(gray).Val0), off);
        Cv2.Threshold(off, off, 48, 255, ThresholdTypes.Binary);
        return Cv2.CountNonZero(off) < MinStrokePx;
    }

    /// <summary>마스크의 상자 안에 믿을 만큼 획이 있는지</summary>
    /// <returns>MinStrokePx 이상이면 true</returns>
    internal static bool Usable(Mat? mask, Rect box)
    {
        if (mask == null || mask.Empty()) return false;
        var r = box & new Rect(0, 0, mask.Width, mask.Height);
        if (r.Width <= 0 || r.Height <= 0) return false;
        using var roi = new Mat(mask, r);
        return Cv2.CountNonZero(roi) >= MinStrokePx;
    }

    /// <summary>지울 획을 고름: 감지한 획 → 찾은 먹 → 상자 전체 차례</summary>
    /// <param name="detected">글자 감지 마스크 (쪽 크기, 없으면 null)</param>
    /// <param name="ink">먹 찾기 마스크 (<see cref="InkStrokes"/>, 없으면 null)</param>
    /// <param name="box">상자 (쪽 안)</param>
    /// <returns>지울 마스크 (쪽 크기, 상자 밖 0, 호출자가 해제)·글 상자·상자 전체를 메우는지</returns>
    internal static (Mat Mask, Rect TextBox, bool Whole) StrokesOrBox(Mat? detected, Mat? ink, Rect box, Size page)
    {
        var mask = new Mat(page.Height, page.Width, MatType.CV_8UC1, Scalar.Black);
        var source = Usable(detected, box) ? detected : Usable(ink, box) ? ink : null;
        // 둘 다 못 쓰면 상자 전체
        if (source == null)
        {
            mask.Rectangle(box, Scalar.White, -1);
            return (mask, box, true);
        }
        using (var src = new Mat(source, box))
        using (var dst = new Mat(mask, box))
            Cv2.Threshold(src, dst, 0, 255, ThresholdTypes.Binary);
        using var points = new Mat();
        Cv2.FindNonZero(mask, points);
        return (mask, Cv2.BoundingRect(points), false);
    }

    /// <summary>평평한 바탕 위의 먹을 찾음 (글자 감지가 놓친 글)</summary>
    /// <remarks>바탕 = 상자 안쪽 테의 회색 가운뎃값. 테가 고르지 않으면 그림·톤 위라 안 찾음.
    /// 상자 변에 닿은 덩어리와 상자를 거의 다 두른 덩어리(풍선 테두리)는 뺌</remarks>
    /// <param name="view">쪽 그림 (BGR)</param>
    /// <param name="box">상자 (쪽 안)</param>
    /// <returns>먹 마스크 (쪽 크기, 255 = 먹, 호출자가 해제), 못 찾으면 null</returns>
    internal static Mat? InkStrokes(Mat view, Rect box)
    {
        int w = box.Width, h = box.Height;
        if (w <= 2 * RingPx || h <= 2 * RingPx) return null;
        using var roi = new Mat(view, box);
        using var gray = new Mat();
        if (roi.Channels() == 1) roi.CopyTo(gray); else Cv2.CvtColor(roi, gray, ColorConversionCodes.BGR2GRAY);

        // 안쪽 테의 가운뎃값과 고른 몫
        using var ring = new Mat(h, w, MatType.CV_8UC1, Scalar.White);
        ring.Rectangle(new Rect(RingPx, RingPx, w - 2 * RingPx, h - 2 * RingPx), Scalar.Black, -1);
        var hist = new int[256];
        int total = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (ring.At<byte>(y, x) != 0) { hist[gray.At<byte>(y, x)]++; total++; }
        int median = 0;
        for (int acc = 0; median < 256; median++) { acc += hist[median]; if (acc * 2 >= total) break; }
        int near = 0;
        for (int v = Math.Max(0, median - RingTolerance); v <= Math.Min(255, median + RingTolerance); v++) near += hist[v];
        // 테가 그림·톤 위면 못 찾음
        if (near < total * RingFlatShare) return null;

        using var diff = new Mat();
        Cv2.Absdiff(gray, Scalar.All(median), diff);
        using var ink = new Mat();
        Cv2.Threshold(diff, ink, InkContrast, 255, ThresholdTypes.Binary);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.Dilate(ink, ink, kernel);

        using var labels = new Mat();
        using var stats = new Mat();
        using var centroids = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, centroids, PixelConnectivity.Connectivity8);
        var keep = new bool[n];
        for (int i = 1; i < n; i++)
        {
            int left = stats.At<int>(i, 0), top = stats.At<int>(i, 1), cw = stats.At<int>(i, 2), ch = stats.At<int>(i, 3);
            bool edge = left == 0 || top == 0 || left + cw == w || top + ch == h;
            bool outline = cw >= w * OutlineSpan && ch >= h * OutlineSpan;
            keep[i] = !edge && !outline;
        }
        using var kept = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        int count = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (keep[labels.At<int>(y, x)]) { kept.Set<byte>(y, x, 255); count++; }
        // 너무 적거나 많으면 못 믿음
        if (count < MinStrokePx || count > w * h * MaxInkShare) return null;
        var mask = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.Black);
        using (var dst = new Mat(mask, box)) kept.CopyTo(dst);
        return mask;
    }


    /// <summary>먹 마스크를 넓히기 전 꼴로 되돌림 (3×3 깎기) — 글자 색·크기를 잴 때 씀</summary>
    /// <returns>깎은 마스크 (호출자가 해제)</returns>
    internal static Mat Undilated(Mat ink)
    {
        var eroded = new Mat();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        Cv2.Erode(ink, eroded, kernel);
        return eroded;
    }

    /// <summary>든 블록으로 칠 상자 안 몫 (블록 넓이에 견줘)</summary>
    internal const double QualifyShare = 0.5;
    /// <summary>든 블록 상자를 넓혀 획을 받는 폭 (px)</summary>
    internal const int BlockGrow = 4;

    /// <summary>상자 안에 절반 이상 든 감지 블록을 고름 (옆 풍선에 걸치기만 한 블록은 안 셈)</summary>
    /// <param name="detected">감지 블록 상자들 (쪽 px)</param>
    /// <param name="box">고른 상자</param>
    /// <returns>든 블록의 번호 (차례대로)</returns>
    internal static List<int> Qualifying(IReadOnlyList<Rect> detected, Rect box)
    {
        var picked = new List<int>();
        for (int i = 0; i < detected.Count; i++)
        {
            var r = detected[i];
            var inside = r & box;
            if (r.Width <= 0 || r.Height <= 0 || inside.Width <= 0 || inside.Height <= 0) continue;
            if ((long)inside.Width * inside.Height >= (long)r.Width * r.Height * QualifyShare) picked.Add(i);
        }
        return picked;
    }

    /// <summary>든 블록이 없을 때 상자 안 감지 획의 절반 넘게를 쥔 블록을 고름</summary>
    /// <param name="mask">감지 마스크 (쪽 크기)</param>
    /// <param name="box">고른 상자</param>
    /// <param name="blocks">감지 블록 상자들 (쪽 px)</param>
    /// <returns>그 블록의 번호, 없으면 null</returns>
    internal static int? Dominant(Mat mask, Rect box, IReadOnlyList<Rect> blocks)
    {
        var page = new Rect(0, 0, mask.Width, mask.Height);
        var b = box & page;
        if (b.Width <= 0 || b.Height <= 0) return null;
        using (var roi = new Mat(mask, b))
        {
            int total = Cv2.CountNonZero(roi);
            if (total < MinStrokePx) return null;
            for (int i = 0; i < blocks.Count; i++)
            {
                var r = blocks[i];
                var c = new Rect(r.X - BlockGrow, r.Y - BlockGrow, r.Width + 2 * BlockGrow, r.Height + 2 * BlockGrow) & b;
                if (c.Width <= 0 || c.Height <= 0) continue;
                using var part = new Mat(mask, c);
                if (Cv2.CountNonZero(part) * 2 > total) return i;
            }
        }
        return null;
    }

    /// <summary>블록이 하나도 안 닿은 상자의 감지 획 (감지기가 획만 찾고 블록은 못 지은 글)</summary>
    /// <param name="mask">감지 마스크 (쪽 크기)</param>
    /// <param name="box">고른 상자</param>
    /// <param name="blocks">감지 블록 상자들 (쪽 px)</param>
    /// <returns>상자 안 획만 남긴 마스크 (호출자가 해제), 블록이 닿았거나 획이 모자라면 null</returns>
    internal static Mat? LooseStrokes(Mat mask, Rect box, IReadOnlyList<Rect> blocks)
    {
        var b = box & new Rect(0, 0, mask.Width, mask.Height);
        if (b.Width <= 0 || b.Height <= 0 || blocks.Any(r => r.IntersectsWith(b))) return null;
        using var roi = new Mat(mask, b);
        if (Cv2.CountNonZero(roi) < MinStrokePx) return null;
        var strokes = new Mat(mask.Rows, mask.Cols, MatType.CV_8UC1, Scalar.Black);
        using (var dst = new Mat(strokes, b)) roi.CopyTo(dst);
        return strokes;
    }

    /// <summary>상자를 가운데 그대로 두 배로 넓힌 자리를 창 좌표로 (그 밖의 감지 블록은 나누기·합치기 전에 뺌)</summary>
    /// <param name="box">고른 상자 (쪽 px)</param>
    /// <param name="window">감지 창 (쪽 px)</param>
    /// <returns>창 안 좌표의 자리</returns>
    internal static Rect NearArea(Rect box, Rect window)
    {
        var grown = new Rect(box.X - box.Width / 2, box.Y - box.Height / 2, box.Width * 2, box.Height * 2) & window;
        return new Rect(grown.X - window.X, grown.Y - window.Y, grown.Width, grown.Height);
    }

    /// <summary>지울 획 가운데 남의 보이는 글 상자 안에 든 몫</summary>
    /// <param name="mask">지울 마스크 (쪽 크기)</param>
    /// <param name="keep">보이는 블록의 상자들</param>
    /// <returns>0~1, 획이 없으면 0</returns>
    internal static double CoveredShare(Mat mask, IReadOnlyList<Rect> keep)
    {
        int total = Cv2.CountNonZero(mask);
        if (total == 0 || keep.Count == 0) return 0;
        using var under = new Mat(mask.Rows, mask.Cols, MatType.CV_8UC1, Scalar.Black);
        var page = new Rect(0, 0, mask.Width, mask.Height);
        foreach (var k in keep)
        {
            var c = k & page;
            if (c.Width > 0 && c.Height > 0) under.Rectangle(c, Scalar.White, -1);
        }
        Cv2.BitwiseAnd(under, mask, under);
        return (double)Cv2.CountNonZero(under) / total;
    }

    /// <summary>감지 마스크에서 지울 획만 남김: 상자 안이고 든 블록(BlockGrow만큼 넓힘) 안인 것</summary>
    /// <param name="mask">감지 마스크 (쪽 크기)</param>
    /// <param name="box">고른 상자</param>
    /// <param name="blocks">든 블록 상자들 (쪽 px)</param>
    /// <returns>획 마스크 (쪽 크기, 호출자가 해제), 든 블록이 없으면 null</returns>
    internal static Mat? BlockStrokes(Mat mask, Rect box, IReadOnlyList<Rect> blocks)
    {
        if (blocks.Count == 0) return null;
        var page = new Rect(0, 0, mask.Width, mask.Height);
        using var allowed = new Mat(mask.Rows, mask.Cols, MatType.CV_8UC1, Scalar.Black);
        foreach (var b in blocks)
        {
            var r = new Rect(b.X - BlockGrow, b.Y - BlockGrow, b.Width + 2 * BlockGrow, b.Height + 2 * BlockGrow) & box & page;
            if (r.Width > 0 && r.Height > 0) allowed.Rectangle(r, Scalar.White, -1);
        }
        var strokes = new Mat(mask.Rows, mask.Cols, MatType.CV_8UC1, Scalar.Black);
        mask.CopyTo(strokes, allowed);
        return strokes;
    }

    /// <summary>블록마다 읽은 글을 읽는 차례로 이음 (작업과 같은 차례 — 세로 일본어·중국어는 오른쪽 기둥부터)</summary>
    /// <param name="texts">블록마다 읽은 글</param>
    /// <param name="boxes">그 블록 상자들 (texts와 같은 차례)</param>
    /// <param name="rightToLeft">줄 안에서 오른쪽부터인지</param>
    /// <returns>빈칸 없이 이은 글</returns>
    internal static string JoinInOrder(IReadOnlyList<string> texts, IReadOnlyList<Rect> boxes, bool rightToLeft) =>
        string.Concat(EmbeddedTranslator.ReadingOrder(boxes, rightToLeft).Select(i => texts[i]));

    /// <summary>글자 감지에 넘길 창: 상자 둘레를 넉넉히 넣어 감지기가 상자를 키워 보지 않게</summary>
    /// <remarks>상자 1.1배와 감지기 입력 크기 가운데 큰 것, 쪽 안으로 밀고 쪽보다 크면 쪽 전체</remarks>
    /// <param name="box">고른 상자</param>
    /// <param name="page">쪽 크기</param>
    /// <param name="input">감지기 입력 한 변 (px)</param>
    /// <returns>창 (쪽 안)</returns>
    internal static Rect ContextWindow(Rect box, Size page, int input)
    {
        int w = Math.Min(page.Width, Math.Max(input, (int)Math.Ceiling(box.Width * 1.1)));
        int h = Math.Min(page.Height, Math.Max(input, (int)Math.Ceiling(box.Height * 1.1)));
        int x = Math.Clamp(box.X + box.Width / 2 - w / 2, 0, page.Width - w);
        int y = Math.Clamp(box.Y + box.Height / 2 - h / 2, 0, page.Height - h);
        return new Rect(x, y, w, h);
    }

    /// <summary>바뀐 자리만 떼어 조각으로 만듦</summary>
    /// <param name="before">지우기 전 그림</param>
    /// <param name="after">지운 그림 (같은 크기)</param>
    /// <param name="reach">바뀌어도 되는 자리</param>
    /// <param name="keep">안 바꿀 자리 (다른 보이는 블록의 상자)</param>
    /// <returns>조각 그림·알파·자리 (호출자가 해제), 바뀐 픽셀이 없으면 null</returns>
    internal static (Mat Patch, Mat Alpha, Rect Area)? Changed(Mat before, Mat after, Rect reach, IReadOnlyList<Rect> keep)
    {
        var r = reach & new Rect(0, 0, before.Width, before.Height);
        if (r.Width <= 0 || r.Height <= 0) return null;
        using var a = new Mat(before, r);
        using var b = new Mat(after, r);
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        using var moved = new Mat(r.Height, r.Width, MatType.CV_8UC1, Scalar.Black);
        foreach (var ch in diff.Split())
            using (ch)
            using (var hit = new Mat())
            {
                Cv2.Threshold(ch, hit, 0, 255, ThresholdTypes.Binary);
                Cv2.BitwiseOr(moved, hit, moved);
            }
        // 다른 블록 자리는 안 바꿈
        foreach (var k in keep)
        {
            var c = k & r;
            if (c.Width > 0 && c.Height > 0) moved.Rectangle(new Rect(c.X - r.X, c.Y - r.Y, c.Width, c.Height), Scalar.Black, -1);
        }
        if (Cv2.CountNonZero(moved) == 0) return null;
        using var points = new Mat();
        Cv2.FindNonZero(moved, points);
        var local = Cv2.BoundingRect(points);
        var area = new Rect(local.X + r.X, local.Y + r.Y, local.Width, local.Height);
        using var patchView = new Mat(after, area);
        using var alphaView = new Mat(moved, local);
        return (patchView.Clone(), alphaView.Clone(), area);
    }

    /// <summary>번역을 받아들일지</summary>
    /// <returns>빈 글·원문 그대로·거절이 아니면 true</returns>
    internal static bool Takes(string source, string translation) =>
        !string.IsNullOrWhiteSpace(translation)
        && Squeeze(translation) != Squeeze(source)
        && !LlmRefusal.Looks(source, translation);

    /// <summary>빈칸을 뺀 글</summary>
    private static string Squeeze(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>같은 쪽 블록의 원문·번역 (숨긴 것·번역 없는 것은 뺌) — 번역 문맥</summary>
    internal static List<(string Source, string Translation)> ContextOf(IReadOnlyList<TextBlockInfo> blocks) =>
        [.. blocks.Where(b => !b.Hidden && !string.IsNullOrWhiteSpace(b.Translation)).Select(b => (b.SourceText ?? "", b.Translation))];

    /// <summary>획 자리의 가운데가 그 쪽 다른 블록(숨긴 것도)의 상자 안인지 (식자가 그 상자를 벽으로 써 풍선을 못 잼)</summary>
    /// <param name="strokes">획을 감싼 상자 (그림 px)</param>
    /// <param name="blocks">그 쪽의 식자 블록 (원본 좌표)</param>
    /// <param name="scale">원본 → 그림 비율</param>
    /// <returns>어느 블록의 상자 안이면 true</returns>
    internal static bool CentreInOther(Rect strokes, IReadOnlyList<TextBlockInfo> blocks, LetterScale scale)
    {
        double sx = scale.X > 0 ? scale.X : 1, sy = scale.Y > 0 ? scale.Y : 1;
        double cx = strokes.X + strokes.Width / 2.0, cy = strokes.Y + strokes.Height / 2.0;
        return blocks.Any(b => cx >= b.X1 * sx && cx <= b.X2 * sx && cy >= b.Y1 * sy && cy <= b.Y2 * sy);
    }

    /// <summary>안 바꿀 자리: 보이는 블록의 상자를 그림 px로</summary>
    /// <param name="scale">원본 → 그림 비율</param>
    /// <returns>쪽 안으로 자른 상자들</returns>
    internal static List<Rect> KeptBoxes(IReadOnlyList<TextBlockInfo> blocks, LetterScale scale, Size page)
    {
        double sx = scale.X > 0 ? scale.X : 1, sy = scale.Y > 0 ? scale.Y : 1;
        var bounds = new Rect(0, 0, page.Width, page.Height);
        var list = new List<Rect>();
        foreach (var b in blocks.Where(b => !b.Hidden))
        {
            int x1 = (int)Math.Floor(b.X1 * sx), y1 = (int)Math.Floor(b.Y1 * sy);
            int x2 = (int)Math.Ceiling(b.X2 * sx), y2 = (int)Math.Ceiling(b.Y2 * sy);
            var r = new Rect(x1, y1, x2 - x1, y2 - y1) & bounds;
            if (r.Width > 0 && r.Height > 0) list.Add(r);
        }
        return list;
    }
}
