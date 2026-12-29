using System.Text.Json;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>글자 지운 자리를 SDXL로 다시 그린 쪽 — 그리기 전의 그림을 자리마다 들고, 손질 레이어로 되돌리거나 다시 그린 것으로 바꿈</summary>
/// <remarks>파일은 <c>.neko\&lt;이름&gt;.redrawn.png</c>(BGRA, 알파 = 다시 그린 자리·색 = 그리기 전) + <c>.redrawn.json</c>(그때의 식자 전 원고 지문).
/// 고른 것은 따로 안 적음: 손질 레이어에 그리기 전 그림이 얹혀 있으면 되돌린 자리임</remarks>
public sealed class RedrawnPage : IDisposable
{
    private const string InpaintedTail = ".inpainted.png", PngTail = ".redrawn.png", JsonTail = ".redrawn.json";
    /// <summary>같은 글의 조각으로 보는 틈 (px, 쪽 높이의 몫과 큰 쪽)</summary>
    private const int NearPx = 16, NearShare = 60;
    /// <summary>눈에 띄게 달라졌다고 볼 밝기 차 · 그런 픽셀의 몫</summary>
    private const int SeenLevel = 16;
    private const double SeenShare = 0.01;
    /// <summary>그리기 전 그림이 얹혀 있다고 볼 밝기 차 (다시 돌린 쪽의 지운 그림은 조금 다를 수 있음)</summary>
    private const int SameLevel = 12;

    private sealed record Stamp(int Width, int Height, string BaseHash);

    private readonly List<(Rect At, Mat Before, Mat Mask)> _spots = [];

    /// <summary>다시 그린 자리들 (위에서 아래로)</summary>
    public IReadOnlyList<Rect> Spots => [.. _spots.Select(s => s.At)];

    /// <summary>결과 파일에 대응하는 그리기 전 그림의 경로</summary>
    public static string PngPathFor(string outPath) => Beside(outPath, PngTail);
    /// <summary>결과 파일에 대응하는 기록(json)의 경로</summary>
    public static string JsonPathFor(string outPath) => Beside(outPath, JsonTail);
    private static string Beside(string outPath, string tail) => Path.Combine(Path.GetDirectoryName(outPath)!, ".neko", Path.GetFileNameWithoutExtension(outPath) + tail);

    /// <summary>글 지운 그림 옆(작업 폴더)에 둘 그리기 전 그림의 경로</summary>
    private static string WorkPathFor(string inpaintedPath) =>
        (inpaintedPath.EndsWith(InpaintedTail, StringComparison.OrdinalIgnoreCase) ? inpaintedPath[..^InpaintedTail.Length] : Path.ChangeExtension(inpaintedPath, null)) + PngTail;

    /// <summary>작업 폴더에 그리기 전의 그림을 남김</summary>
    /// <param name="inpaintedPath">글 지운 그림의 경로 (다시 그린 것이 여기 쓰였음)</param>
    /// <param name="before">그리기 전의 그림 (BGR)</param>
    /// <param name="touched">다시 그린 자리 (8U, 그림 크기)</param>
    /// <returns>남겼으면 true</returns>
    internal static bool Write(string inpaintedPath, Mat before, Mat touched)
    {
        using var kept = new Mat(before.Size(), MatType.CV_8UC4, Scalar.All(0));
        using var full = before.CvtColor(ColorConversionCodes.BGR2BGRA);
        full.CopyTo(kept, touched);
        return ImgIo.TryWrite(WorkPathFor(inpaintedPath), kept);
    }

    /// <summary>작업 폴더의 그리기 전 그림을 결과 옆으로 옮겨 적음, 없으면 지난 기록을 지움</summary>
    /// <remarks>식자 전 원고를 쓴 뒤에 부름 (그 지문을 같이 적음)</remarks>
    /// <param name="inpaintedPath">이번에 쓴 글 지운 그림 (채색한 그림이면 이름이 달라 남긴 것이 없음)</param>
    /// <returns>남겼으면 true</returns>
    /// <exception cref="IOException">못 씀</exception>
    internal static bool Keep(string inpaintedPath, string outPath)
    {
        string work = WorkPathFor(inpaintedPath);
        if (!File.Exists(work)) { Delete(outPath); return false; }
        using var kept = ImgIo.Read(work, ImreadModes.Unchanged);
        string hash = ResultOwner.HashOf(LetterSidecar.BasePathFor(outPath));
        if (kept.Empty() || hash.Length == 0) { Delete(outPath); return false; }
        // 그림 먼저 — 기록이 있으면 그림이 온전함
        ImgIo.CopyAtomic(work, PngPathFor(outPath));
        ImgIo.WriteAllTextAtomic(JsonPathFor(outPath), JsonSerializer.Serialize(new Stamp(kept.Width, kept.Height, hash)));
        return true;
    }

    /// <summary>기록을 지움 (못 지워도 지문이 달라 안 쓰임)</summary>
    internal static void Delete(string outPath)
    {
        foreach (var path in new[] { JsonPathFor(outPath), PngPathFor(outPath) })
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>그 결과의 기록을 읽음</summary>
    /// <param name="basePath">식자 전 원고의 경로</param>
    /// <param name="baseImg">식자 전 원고 (BGR)</param>
    /// <returns>고를 자리가 있으면 그 쪽 (호출자가 해제), 없거나 그 뒤에 쪽을 새로 만들었거나 깨졌으면 null</returns>
    public static RedrawnPage? Load(string outPath, string basePath, Mat baseImg)
    {
        try
        {
            var json = JsonPathFor(outPath);
            if (!File.Exists(json) || JsonSerializer.Deserialize<Stamp>(File.ReadAllText(json)) is not { BaseHash.Length: > 0 } stamp) return null;
            if (stamp.Width != baseImg.Width || stamp.Height != baseImg.Height || ResultOwner.HashOf(basePath) != stamp.BaseHash) return null;
            using var kept = ImgIo.Read(PngPathFor(outPath), ImreadModes.Unchanged);
            if (kept.Empty() || kept.Type() != MatType.CV_8UC4 || kept.Size() != baseImg.Size() || baseImg.Type() != MatType.CV_8UC3) return null;
            var page = new RedrawnPage(kept, baseImg);
            if (page._spots.Count > 0) return page;
            page.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OpenCVException) { return null; }
    }

    private RedrawnPage(Mat kept, Mat baseImg)
    {
        using var touched = kept.ExtractChannel(3);
        using var before = kept.CvtColor(ColorConversionCodes.BGRA2BGR);
        // 가까운 조각은 한 글의 것으로 묶음
        int near = Math.Max(NearPx, kept.Height / NearShare) | 1;
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(near, near));
        using var joined = new Mat();
        Cv2.Dilate(touched, joined, kernel);
        using var labels = new Mat();
        using var stats = new Mat();
        using var centers = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(joined, labels, stats, centers);
        for (int i = 1; i < n; i++)
        {
            var around = new Rect(stats.At<int>(i, 0), stats.At<int>(i, 1), stats.At<int>(i, 2), stats.At<int>(i, 3));
            using var label = new Mat(labels, around);
            using var mask = new Mat();
            Cv2.InRange(label, new Scalar(i), new Scalar(i), mask);
            using (var part = new Mat(touched, around)) Cv2.BitwiseAnd(mask, part, mask);
            var box = Cv2.BoundingRect(mask);
            if (box.Width == 0) continue;
            var at = new Rect(around.X + box.X, around.Y + box.Y, box.Width, box.Height);
            var own = new Mat(mask, box).Clone();
            using var now = new Mat(baseImg, at);
            var was = new Mat(before, at).Clone();
            // 눈에 안 띄게 달라진 자리는 고를 것이 없음
            using var close = Within(was, now, SeenLevel);   // 남긴 그림은 다시 그린 자리(own)에만 색이 있어 그 안만 봄
            using var seen = new Mat();
            Cv2.BitwiseNot(close, seen);
            Cv2.BitwiseAnd(seen, own, seen);
            if (Cv2.CountNonZero(seen) < SeenShare * Cv2.CountNonZero(own)) { was.Dispose(); own.Dispose(); continue; }
            _spots.Add((at, was, own));
        }
        _spots.Sort((a, b) => a.At.Y != b.At.Y ? a.At.Y.CompareTo(b.At.Y) : b.At.X.CompareTo(a.At.X));
    }

    /// <summary>두 그림의 차가 그 안인 픽셀 (8U, 255 = 그 안)</summary>
    private static Mat Within(Mat a, Mat b, int level)
    {
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        var close = new Mat();
        Cv2.InRange(diff, Scalar.All(0), Scalar.All(level), close);
        return close;
    }

    /// <summary>그 자리의 미리보기 (BGR, 호출자가 해제)</summary>
    /// <param name="before">true면 그리기 전 그림을 얹은 것, false면 다시 그린 그대로</param>
    /// <param name="baseImg">식자 전 원고</param>
    /// <param name="around">같이 보일 둘레 (px, 쪽 밖은 자름)</param>
    public Mat Preview(int spot, bool before, Mat baseImg, int around)
    {
        var (at, was, mask) = _spots[spot];
        var seen = new Rect(at.X - around, at.Y - around, at.Width + 2 * around, at.Height + 2 * around) & new Rect(0, 0, baseImg.Width, baseImg.Height);
        var view = new Mat(baseImg, seen).Clone();
        if (!before) return view;
        using var to = new Mat(view, new Rect(at.X - seen.X, at.Y - seen.Y, at.Width, at.Height));
        was.CopyTo(to, mask);
        return view;
    }

    /// <summary>자리의 마스크 가운데 건드려도 되는 몫 (호출자가 해제)</summary>
    private static Mat Open(Mat mask, Rect at, Mat? free)
    {
        var open = mask.Clone();
        if (free != null)
            using (var part = new Mat(free, at)) Cv2.BitwiseAnd(open, part, open);
        return open;
    }

    /// <summary>입력: 자리, 건드려도 되는 곳 (8U 쪽 크기, null이면 전부) / 반환: 절반 넘게 못 건드리는 자리인지 (원문으로 되돌린 글의 자리 — 그 글은 식자 탭에서 바꿈)</summary>
    public bool IsTaken(int spot, Mat? free)
    {
        if (free == null) return false;
        using var open = Open(_spots[spot].Mask, _spots[spot].At, free);
        return Cv2.CountNonZero(open) * 2 < Cv2.CountNonZero(_spots[spot].Mask);
    }

    /// <summary>입력: 자리, 손질 레이어, 건드려도 되는 곳 / 반환: 지금 그 자리를 그리기 전 그림으로 되돌려 두었는지 (절반 넘게 그 그림이 얹혀 있음)</summary>
    public bool IsBefore(int spot, RetouchLayer layer, Mat? free = null)
    {
        if (IsTaken(spot, free)) return false;
        var (at, before, whole) = _spots[spot];
        using var mask = Open(whole, at, free);
        using var part = new Mat(layer.Layer, at);
        using var alpha = part.ExtractChannel(3);
        using var color = part.CvtColor(ColorConversionCodes.BGRA2BGR);
        using var same = Within(color, before, SameLevel);
        using var solid = new Mat();
        Cv2.InRange(alpha, new Scalar(250), new Scalar(255), solid);
        Cv2.BitwiseAnd(same, solid, same);
        Cv2.BitwiseAnd(same, mask, same);
        return Cv2.CountNonZero(same) * 2 >= Cv2.CountNonZero(mask);
    }

    /// <summary>그 자리를 그리기 전 그림이나 다시 그린 그림으로 바꿈 (한 걸음)</summary>
    /// <remarks>다시 그린 것으로 바꾸면 그 자리의 손질도 걷힘 (밑의 식자 전 원고가 다시 그린 그림임)</remarks>
    /// <param name="free">건드려도 되는 곳 (8U 쪽 크기, null이면 전부)</param>
    /// <returns>바뀐 자리, 이미 그렇게 골라 두었거나 못 건드리는 자리면 빈 Rect</returns>
    public Rect Put(int spot, bool before, RetouchLayer layer, Mat? free = null)
    {
        if (IsTaken(spot, free) || IsBefore(spot, layer, free) == before) return default;
        var (at, was, whole) = _spots[spot];
        using var mask = Open(whole, at, free);
        return before ? layer.ApplyPatch(was, mask, at) : layer.ClearAt(mask, at);
    }

    /// <summary>모든 자리를 한꺼번에 바꿈 (한 걸음, 못 건드리는 자리는 둠)</summary>
    /// <param name="free">건드려도 되는 곳 (8U 쪽 크기, null이면 전부)</param>
    /// <returns>바뀐 자리, 바꿀 것이 없으면 빈 Rect</returns>
    public Rect PutAll(bool before, RetouchLayer layer, Mat? free = null)
    {
        var turn = Enumerable.Range(0, _spots.Count).Where(i => !IsTaken(i, free) && IsBefore(i, layer, free) != before).Select(i => _spots[i]).ToList();
        if (turn.Count == 0) return default;
        var all = turn.Select(s => s.At).Aggregate((a, b) => a | b);
        using var patch = new Mat(all.Size, MatType.CV_8UC3, Scalar.All(0));
        using var mask = new Mat(all.Size, MatType.CV_8UC1, Scalar.All(0));
        foreach (var (at, was, whole) in turn)
        {
            using var own = Open(whole, at, free);
            var inside = new Rect(at.X - all.X, at.Y - all.Y, at.Width, at.Height);
            using (var to = new Mat(patch, inside)) was.CopyTo(to, own);
            using (var to = new Mat(mask, inside)) Cv2.BitwiseOr(to, own, to);
        }
        return before ? layer.ApplyPatch(patch, mask, all) : layer.ClearAt(mask, all);
    }

    /// <summary>쥔 그림을 놓음</summary>
    public void Dispose()
    {
        foreach (var (_, before, mask) in _spots) { before.Dispose(); mask.Dispose(); }
        _spots.Clear();
    }
}
