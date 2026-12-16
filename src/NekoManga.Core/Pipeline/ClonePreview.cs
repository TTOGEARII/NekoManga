using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>복제 도장을 그 자리에 찍으면 옮겨질 그림 (붓 커서 안 미리보기) — 전부 그림 좌표라 확대와 무관</summary>
/// <param name="Source">가져올 원본 네모 (그림 안으로 자름)</param>
/// <param name="Target">그 네모가 찍힐 자리 (Source와 같은 크기, 붓 네모 안)</param>
/// <param name="SourceCenter">붓 한가운데로 올 원본 자리 (십자 표시)</param>
public readonly record struct ClonePreview(Rect Source, Rect Target, Point SourceCenter)
{
    /// <summary>붓을 그 자리에 댔을 때의 미리보기를 구함</summary>
    /// <param name="cursor">붓 한가운데 (그림 좌표)</param>
    /// <param name="radius">붓 반지름 (붓 네모는 한 변 2r+1)</param>
    /// <param name="source">찍어 둔 원본 자리, 없으면 null</param>
    /// <param name="anchored">간격이 정해졌는지 (첫 획 뒤)</param>
    /// <param name="delta">정해진 간격 (원본 자리 − 칠하는 자리)</param>
    /// <param name="page">그림 크기</param>
    /// <returns>미리보기. 원본을 안 찍었거나 붓이 그림 밖이거나 가져올 픽셀이 없으면 null</returns>
    public static ClonePreview? At(Point cursor, int radius, Point? source, bool anchored, Point delta, Size page)
    {
        if (source is not { } s) return null;
        var all = new Rect(0, 0, page.Width, page.Height);
        if (!all.Contains(cursor)) return null;
        // 간격이 아직 없으면 첫 획이 정할 간격 (찍어 둔 자리가 붓 한가운데로)
        var d = anchored ? delta : new Point(s.X - cursor.X, s.Y - cursor.Y);
        // 붓 네모도 원본 네모도 그림 안의 부분만 (도장이 칠하는 픽셀과 같음)
        var brush = new Rect(cursor.X - radius, cursor.Y - radius, 2 * radius + 1, 2 * radius + 1) & all;
        var from = new Rect(brush.X + d.X, brush.Y + d.Y, brush.Width, brush.Height) & all;
        if (from.Width <= 0 || from.Height <= 0) return null;
        return new(from, new Rect(from.X - d.X, from.Y - d.Y, from.Width, from.Height), new Point(cursor.X + d.X, cursor.Y + d.Y));
    }
}
