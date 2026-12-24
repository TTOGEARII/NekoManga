using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>제목 지우기에 보낼 글자 자리 — OCR 줄 상자(빈 줄 끝을 늘린 것)와 같은 단 두 줄 사이의 틈을 여백만큼 넓혀 열고 나머지는 가림 (그림 거름이 볼 그림을 줄이고 글자만 바뀌게 — 사용자 결정)</summary>
internal static class TitleZone
{
    /// <summary>줄 상자 둘레 여백의 바닥 (px)</summary>
    internal const int MinMargin = 12;
    private const double MarginShare = 0.15;

    /// <summary>입력: 줄 상자·제목 상자 (0~1000)·쪽 크기 / 반환: 쪽 크기 8UC1 가림 (255 = 가림, 0 = 글자 자리), 줄 상자가 없으면 null</summary>
    /// <param name="minMargin">둘레 여백의 바닥 (px)</param>
    internal static Mat? Mask(IReadOnlyList<SfxBox> hints, SfxBox box, int pageW, int pageH, int minMargin = MinMargin)
    {
        if (hints.Count == 0) return null;
        var parts = Parts(hints, box, pageW, pageH, minMargin);
        var mask = new Mat(pageH, pageW, MatType.CV_8UC1, Scalar.All(255));
        try { foreach (var r in parts) Cv2.Rectangle(mask, r, Scalar.All(0), -1); }
        catch { mask.Dispose(); throw; }
        return mask;
    }

    /// <summary>입력: 가림 (쪽 크기 8UC1 — 고침)·제목 상자 (0~1000)·쪽 크기·띠 폭 (px) / 기능: 제목 상자 둘레의 띠를 엶 (견줄 둘레 — 지울 네모는 상자에서 몇 px만 나가니 띠의 바깥쪽은 안 바뀜) / 반환: 띠를 품는 쪽 픽셀 상자</summary>
    /// <remarks>줄 상자가 상자 끝의 작은 글자뿐이면 여백이 좁아 받은 그림을 원본에 맞춰 볼 둘레가 모자람</remarks>
    internal static Rect OpenRing(Mat mask, SfxBox box, int pageW, int pageH, int width)
    {
        var r = SfxDrawPlan.PixelRect(box, pageW, pageH);
        var outer = new Rect(r.X - width, r.Y - width, r.Width + 2 * width, r.Height + 2 * width) & new Rect(0, 0, pageW, pageH);
        // 상자 위·아래·왼쪽·오른쪽 띠
        Rect[] strips =
        [
            new(outer.X, outer.Y, outer.Width, r.Y - outer.Y), new(outer.X, r.Bottom, outer.Width, outer.Bottom - r.Bottom),
            new(outer.X, r.Y, r.X - outer.X, r.Height), new(r.Right, r.Y, outer.Right - r.Right, r.Height),
        ];
        foreach (var s in strips)
            if (s.Width > 0 && s.Height > 0) Cv2.Rectangle(mask, s, Scalar.All(0), -1);
        return outer;
    }

    /// <summary>입력: 줄 상자·제목 상자 (0~1000)·쪽 크기 / 반환: 열린 글자 자리를 다 품는 쪽 픽셀 상자, 줄 상자가 없으면 null</summary>
    /// <param name="minMargin">둘레 여백의 바닥 (px)</param>
    internal static Rect? Bounds(IReadOnlyList<SfxBox> hints, SfxBox box, int pageW, int pageH, int minMargin = MinMargin) =>
        hints.Count == 0 ? null : Parts(hints, box, pageW, pageH, minMargin).Aggregate((a, b) => a | b);

    /// <summary>입력: 줄 상자·제목 상자 (0~1000)·쪽 크기 / 반환: 열 네모들 — 줄 상자(빈 끝을 늘린 것)와 같은 단 두 줄 사이의 틈을 여백만큼 넓혀 쪽 안으로 자름</summary>
    private static List<Rect> Parts(IReadOnlyList<SfxBox> hints, SfxBox box, int pageW, int pageH, int minMargin)
    {
        var lines = hints.Select(h => SfxDrawPlan.PixelRect(h, pageW, pageH)).ToList();
        // 줄들이 모인 꼴이 세로로 길면 세로쓰기
        var all = lines.Aggregate((a, b) => a | b);
        bool vertical = all.Height > all.Width;
        var title = SfxDrawPlan.PixelRect(box, pageW, pageH);
        // 줄 상자가 놓친 줄 끝의 작은 표시까지 열게 빈 끝을 늘림 — 여백은 늘리기 전 줄 상자로 잼
        var parts = lines.Select((r, i) => (Rect: Stretch(i, lines, vertical, title), Margin: Margin(r, minMargin))).ToList();
        // 두 줄씩 봐 같은 단의 틈을 메움 (OCR이 놓친 글자) — 늘리기 전 줄 상자로, 메움의 여백은 둘 가운데 큰 것
        for (int i = 0; i < lines.Count; i++)
            for (int j = i + 1; j < lines.Count; j++)
                if (Filler(lines[i], lines[j], vertical) is { } gap) parts.Add((gap, Math.Max(Margin(lines[i], minMargin), Margin(lines[j], minMargin))));
        var page = new Rect(0, 0, pageW, pageH);
        return [.. parts.Select(p => new Rect(p.Rect.X - p.Margin, p.Rect.Y - p.Margin, p.Rect.Width + 2 * p.Margin, p.Rect.Height + 2 * p.Margin) & page)];
    }

    /// <summary>입력: 줄 상자 (픽셀)·여백의 바닥 / 반환: 둘레 여백 — 짧은 변에 비례(올림), 바닥 있음</summary>
    private static int Margin(Rect r, int minMargin) => Math.Max(minMargin, (int)Math.Ceiling(Math.Min(r.Width, r.Height) * MarginShare));

    /// <summary>입력: 두 줄 상자·세로쓰기인지 / 반환: 두 줄 사이 틈을 메울 네모 — 둘 다 읽는 방향으로 긴 줄이고 옆으로 좁은 줄 폭의 절반 이상 겹치고 틈이 굵은 줄 폭의 두 배 안일 때만, 아니면 null</summary>
    private static Rect? Filler(Rect a, Rect b, bool vertical)
    {
        // 가로쓰기는 축을 바꿔 세로쓰기처럼 봄
        if (!vertical) return Filler(Flip(a), Flip(b), true) is { } f ? Flip(f) : null;
        // 넓게 퍼진 상자(엉뚱한 읽기 등)는 틈을 안 메움 — 엮이면 다른 단까지 이어짐
        if (!Column(a) || !Column(b)) return null;
        // 옆으로 덜 겹치면 다른 단
        if (!SameColumn(a, b)) return null;
        int top = Math.Min(a.Bottom, b.Bottom), bottom = Math.Max(a.Y, b.Y);
        // 붙었거나 겹쳤거나 너무 멀면 안 메움
        if (bottom <= top || bottom - top > 2 * Math.Max(a.Width, b.Width)) return null;
        int x = Math.Min(a.X, b.X);
        return new Rect(x, top, Math.Max(a.Right, b.Right) - x, bottom - top);
    }

    /// <summary>입력: 줄 번호·줄 상자들·세로쓰기인지·제목 상자 (픽셀) / 반환: 읽는 방향의 빈 끝을 줄 폭만큼 늘린 상자 — 늘린 끝은 제목 상자 안까지만, 줄 상자 자체는 안 줄임, 세로 줄 꼴이 아니면 그대로</summary>
    private static Rect Stretch(int i, List<Rect> lines, bool vertical, Rect title)
    {
        // 가로쓰기는 축을 바꿔 세로쓰기처럼 봄
        if (!vertical) return Flip(Stretch(i, [.. lines.Select(Flip)], true, Flip(title)));
        var r = lines[i];
        // 넓게 퍼진 상자는 안 늘림
        if (!Column(r)) return r;
        // 같은 단의 다른 세로 줄 가운데가 그 끝 너머에 있으면 막힌 끝 (그 사이는 틈 메우기가 맡음) — 넓게 퍼진 상자는 안 막음
        var column = lines.Where((o, j) => j != i && Column(o) && SameColumn(r, o)).ToList();
        bool upFree = !column.Any(o => o.Y + o.Bottom < 2 * r.Y);
        bool downFree = !column.Any(o => o.Y + o.Bottom > 2 * r.Bottom);
        int top = upFree ? Math.Min(r.Y, Math.Max(r.Y - r.Width, title.Y)) : r.Y;
        int bottom = downFree ? Math.Max(r.Bottom, Math.Min(r.Bottom + r.Width, title.Bottom)) : r.Bottom;
        return new Rect(r.X, top, r.Width, bottom - top);
    }

    /// <summary>입력: 두 줄 상자 / 반환: 같은 단인지 (옆으로 좁은 줄 폭의 절반 이상 겹침)</summary>
    private static bool SameColumn(Rect a, Rect b) => 2 * (Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) >= Math.Min(a.Width, b.Width);

    /// <summary>입력: 줄 상자 / 반환: 세로 줄 꼴인지 (높이가 폭보다 많이 짧지 않음)</summary>
    private static bool Column(Rect r) => 5 * r.Height >= 4 * r.Width;

    /// <summary>입력: 네모 / 반환: x·y 축을 바꾼 네모</summary>
    private static Rect Flip(Rect r) => new(r.Y, r.X, r.Height, r.Width);
}
