using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>번역본에서 그 자리 가져오기의 끝</summary>
public enum BringOutcome
{
    /// <summary>가져옴 (번역본이 받는 쪽과 같으면 조각 없음)</summary>
    Done,
    /// <summary>번역본 쪽 파일을 못 읽음</summary>
    Unreadable,
    /// <summary>번역본 쪽을 겹쳐 맞추지 못함</summary>
    NotAligned,
    /// <summary>상자 안에 번역본 그림이 없음</summary>
    Outside,
}

/// <summary>번역본에서 상자 하나를 가져온 결과. Done이고 바뀐 픽셀이 있을 때만 조각이 있음</summary>
/// <param name="Patch">가져온 그림 (BGR, Area 크기)</param>
/// <param name="Alpha">가져온 픽셀 (CV_8UC1, 255 = 바뀜, Area 크기)</param>
/// <param name="Area">조각의 자리 (넘겨받은 그림의 px)</param>
public sealed record BringResult(BringOutcome Outcome, Mat? Patch, Mat? Alpha, Rect Area) : IDisposable
{
    /// <summary>조각·알파를 해제</summary>
    public void Dispose()
    {
        Patch?.Dispose();
        Alpha?.Dispose();
    }
}

/// <summary>번역본에서 그 자리 가져오기의 순수 부품: 겹쳐 맞추고 상자 안만 떼어 옴</summary>
internal static class RegionBring
{
    /// <summary>얹을 때 둘러 두는 폭 (px — 가장자리 흐림이 상자 안쪽으로만 들게)</summary>
    private const int PasteRim = 3;

    /// <summary>번역본 쪽을 겹쳐 맞추고 상자 안을 그 그림으로 가져옴 (그림은 안 고침)</summary>
    /// <remarks>흑백 쪽은 번역본 밝기를 받는 쪽 틀로 옮김. 한국어판이 그 칸만 옮겨 앉혔으면 그 어긋남만큼 당겨 가져옴. 번역본 그림이 없는 자리는 안 가져옴</remarks>
    /// <param name="view">받는 쪽 그림 (BGR)</param>
    /// <param name="donor">번역본 쪽 (크기·여백이 달라도 됨)</param>
    /// <param name="box">상자 (view px)</param>
    /// <returns>결과 (호출자가 해제)</returns>
    internal static BringResult Bring(Mat view, Mat donor, Rect box)
    {
        var page = new Rect(0, 0, view.Width, view.Height);
        var area = box & page;
        // 상자가 쪽 밖이면 가져올 것이 없음
        if (area.Width <= 0 || area.Height <= 0) return new BringResult(BringOutcome.Outside, null, null, area);
        using var donorBgr = ToBgr(donor);
        using var aligned = EditionOverlay.Align(view, donorBgr, out var validRaw);
        using var valid = validRaw;
        if (aligned == null) return new BringResult(BringOutcome.NotAligned, null, null, area);
        // 밝기 틀이 다른 판: 어긋남은 받는 쪽을 번역본 틀로 옮겨 재고, 가져올 그림은 번역본을 받는 쪽 틀로 옮김
        var tone = EditionOverlay.ToneCurve(view, aligned, valid);
        using var seen = tone == null ? null : EditionOverlay.WithTone(view, EditionOverlay.InverseTone(tone));
        using var toned = tone == null ? null : EditionOverlay.WithTone(aligned, tone);
        var shift = LocalShift(view, seen ?? view, aligned, area);
        // 가져올 자리 = 상자 ∩ 번역본 그림이 있는 자리 (어긋남만큼 당겨 봄)
        var win = Grow(area, PasteRim) & page;
        var inWin = new Rect(area.X - win.X, area.Y - win.Y, area.Width, area.Height);
        using var take = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        take.Rectangle(inWin, Scalar.All(255), -1);
        using (var have = PulledValid(valid, win, shift, page.Size)) Cv2.BitwiseAnd(take, have, take);
        if (Cv2.CountNonZero(take) == 0) return new BringResult(BringOutcome.Outside, null, null, area);
        // 받는 쪽 사본에 얹고 달라진 픽셀만 뜸
        using var before = new Mat(view, win).Clone();
        using var after = before.Clone();
        using (var from = Pulled(toned ?? aligned, win, shift)) EditionOverlay.Paste(after, from, take);
        // 번역본이 그 자리와 같으면 조각 없음
        if (RegionTranslate.Changed(before, after, inWin, []) is not { } c) return new BringResult(BringOutcome.Done, null, null, area);
        return new BringResult(BringOutcome.Done, c.Patch, c.Alpha, new Rect(c.Area.X + win.X, c.Area.Y + win.Y, c.Area.Width, c.Area.Height));
    }

    /// <summary>상자 둘레가 번역본에서 그 자리만 어긋난 만큼 (쪽 전체로 맞춘 뒤 — 한국어판이 칸을 옮겨 앉힌 판)</summary>
    /// <param name="view">받는 쪽 (글 먹을 찾음)</param>
    /// <param name="seen">번역본 밝기 틀로 옮긴 받는 쪽</param>
    /// <param name="aligned">겹쳐 맞춘 번역본</param>
    /// <returns>어긋남 (받는 쪽 (x, y)에 번역본 (x + X, y + Y)), 제자리면 (0, 0)</returns>
    private static Point LocalShift(Mat view, Mat seen, Mat aligned, Rect area)
    {
        // 글 자리: 평평한 바탕의 먹, 못 찾으면 상자 전체
        using var text = RegionTranslate.InkStrokes(view, area) ?? BoxMask(view.Size(), area);
        var found = EditionOverlay.ShiftedBlocks(seen, aligned, text, [area]);
        return found.FirstOrDefault(f => f.Site == 0).Shift;   // 고른 상자(자리 0)의 것만, 없으면 (0, 0)
    }

    /// <summary>상자만 켠 쪽 크기 마스크</summary>
    private static Mat BoxMask(Size size, Rect box)
    {
        var m = new Mat(size, MatType.CV_8UC1, Scalar.All(0));
        m.Rectangle(box, Scalar.All(255), -1);
        return m;
    }

    /// <summary>쪽 그림에서 창을 s만큼 당겨 떠 옴 (쪽 밖에서 올 자리는 흰색)</summary>
    private static Mat Pulled(Mat src, Rect win, Point s)
    {
        var o = new Mat(win.Size, src.Type(), Scalar.All(255));
        var from = new Rect(win.X + s.X, win.Y + s.Y, win.Width, win.Height) & new Rect(0, 0, src.Width, src.Height);
        if (from.Width <= 0 || from.Height <= 0) return o;
        using var dst = new Mat(o, new Rect(from.X - win.X - s.X, from.Y - win.Y - s.Y, from.Width, from.Height));
        using var part = new Mat(src, from);
        part.CopyTo(dst);
        return o;
    }

    /// <summary>번역본 그림이 있는 자리를 창 크기로 s만큼 당겨 떠 옴 (쪽 밖은 없음, valid가 null이면 쪽 안 전부)</summary>
    private static Mat PulledValid(Mat? valid, Rect win, Point s, Size page)
    {
        var o = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        var from = new Rect(win.X + s.X, win.Y + s.Y, win.Width, win.Height) & new Rect(0, 0, page.Width, page.Height);
        if (from.Width <= 0 || from.Height <= 0) return o;
        using var dst = new Mat(o, new Rect(from.X - win.X - s.X, from.Y - win.Y - s.Y, from.Width, from.Height));
        if (valid == null) dst.SetTo(Scalar.All(255));
        else
            using (var part = new Mat(valid, from)) part.CopyTo(dst);
        return o;
    }

    /// <summary>BGR 사본 (회색·BGRA면 바꿈)</summary>
    private static Mat ToBgr(Mat img)
    {
        if (img.Channels() == 3) return img.Clone();
        var o = new Mat();
        Cv2.CvtColor(img, o, img.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
        return o;
    }

    /// <summary>상자를 둘레 px만큼 넓힘</summary>
    private static Rect Grow(Rect r, int px) => new(r.X - px, r.Y - px, r.Width + 2 * px, r.Height + 2 * px);
}
