using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>번역본(주는 쪽)의 쪽들: 받는 쪽의 쪽마다 같은 쪽을 찾음</summary>
/// <remarks>파일 이름·쪽 수가 판마다 달라 그림(축소 그림의 닮음)으로 짝을 지음. 이번 작업의 원고는 쪽의 차례를 지키며 한꺼번에 짝지음 (<see cref="EditionOverlay.Pair"/>).
/// 축소 그림과 짝은 한 번만 만듦 (두 판의 쪽을 다 읽으므로 몇 초 — 작업을 준비할 때 <see cref="Pair"/>). 못 여는 그림은 없는 셈 (그 쪽만 짝이 없음)</remarks>
internal sealed class EditionDonors
{
    private readonly string[] _files;
    private readonly object _gate = new();
    private string[] _expected = [];
    private float[]?[]? _thumbs;
    private Dictionary<string, int>? _pairs;
    /// <summary>표지로 보는 받는 쪽 쪽의 차례 한도 (앞 두 쪽 — 받는 쪽에만 있는 안내 쪽이 맨 앞에 하나 있어도)</summary>
    private const int CoverPages = 2;

    private EditionDonors(string[] files) => _files = files;

    /// <summary>번역본 폴더를 엶</summary>
    /// <param name="dir">번역본 폴더 (그 폴더 바로 아래의 그림만 봄)</param>
    /// <returns>그 폴더의 쪽들 (이름의 숫자 차례). 폴더가 없거나 그림이 없으면 던짐</returns>
    public static EditionDonors Open(string dir)
    {
        dir = dir.Trim();
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(Loc.F($"번역본 폴더가 없다냥: {dir}"));
        var files = Directory.GetFiles(dir).Where(ImgIo.IsImageFile).OrderBy(f => f, EditionOverlay.NaturalOrder).ToArray();
        if (files.Length == 0) throw new InvalidDataException(Loc.F($"번역본 폴더에 그림이 없다냥: {dir}"));
        return new EditionDonors(files);
    }

    /// <summary>이번 작업의 받는 쪽 원고들을 알려 둠 (쪽의 차례 = 경로의 숫자 차례)</summary>
    public void Expect(IEnumerable<string> files) =>
        _expected = files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, EditionOverlay.NaturalOrder).ToArray();

    /// <summary>알려 둔 원고들을 번역본의 쪽들과 짝지음 (한 번만 — 두 판의 쪽을 다 읽음)</summary>
    /// <returns>짝을 찾은 원고의 수</returns>
    public int Pair(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_pairs == null)
            {
                _thumbs ??= ThumbsOf(_files, ct);
                var matched = EditionOverlay.Pair(ThumbsOf(_expected, ct), _thumbs);
                var pairs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < _expected.Length; i++) pairs[_expected[i]] = matched[i];
                _pairs = pairs;
            }
            return _pairs.Values.Count(at => at >= 0);
        }
    }

    /// <summary>받는 쪽 한 쪽과 같은 쪽의 번역본 파일을 찾음</summary>
    /// <param name="file">받는 쪽 원고의 경로 (Expect로 알려 둔 것)</param>
    /// <returns>번역본의 파일 경로. 같은 쪽이 없으면 null</returns>
    public string? Find(string file)
    {
        lock (_gate)
        {
            if (_pairs == null) Pair(CancellationToken.None);
            return _pairs!.TryGetValue(file, out int at) && at >= 0 ? _files[at] : null;
        }
    }

    /// <summary>받는 쪽 한 쪽이 표지인지: 번역본의 첫 쪽과 짝지은 앞쪽(CoverPages 안) 쪽</summary>
    /// <param name="file">받는 쪽 원고의 경로 (Expect로 알려 둔 것)</param>
    public bool IsCover(string file)
    {
        lock (_gate)
        {
            if (_pairs == null) Pair(CancellationToken.None);
            if (!_pairs!.TryGetValue(file, out int at) || at != 0) return false;
            int order = Array.FindIndex(_expected, f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
            return order is >= 0 and < CoverPages;
        }
    }

    /// <summary>쪽마다의 축소 그림 (못 읽는 그림은 null)</summary>
    private static float[]?[] ThumbsOf(string[] files, CancellationToken ct) =>
        files.AsParallel().AsOrdered().WithCancellation(ct).Select(f =>
        {
            try
            {
                using var img = ImgIo.Read(f, ImreadModes.Grayscale);
                return img.Empty() ? null : EditionOverlay.Thumb(img);
            }
            // 없어졌거나 잠긴 그림: 그 쪽만 짝이 없음 (여기서 던지면 모든 쪽의 짝짓기가 실패함). 그 원고는 제 차례에 읽다가 그 장의 실패로 끝남
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }).ToArray();
}

// 번역본에서 말풍선 가져오기: 번역 걸음(글자 읽기·번역·지우기) 대신 같은 원고의 번역된 판에서 풍선의 글 자리를 그림째 옮김
public partial class PipelineRunner
{
    /// <summary>번역본에서 같은 쪽을 찾아 겹쳐 맞추고, 풍선의 글 자리를 그쪽 그림으로 바꿈 (번역 걸음 대신)</summary>
    /// <remarks>못 옮긴 쪽(번역본에 없는 쪽·못 맞춘 쪽·옮길 자리가 없는 쪽)은 받은 그림 그대로 두고 그 장의 경고로 남김. 글 블록은 없음 (식자하지 않음)</remarks>
    /// <param name="work">검열을 지운 그림 (검열이 없던 장은 원고)</param>
    /// <returns>글을 옮긴 그림의 경로. 옮긴 것이 없으면 받은 경로 그대로</returns>
    private async Task<string> OverlayAsync(RunContext cx, ReviewPage pg, string work)
    {
        cx.Progress.Report(new(pg.File, Loc.T("번역본에서 말풍선을 옮기는 중이다냥"), 55));
        // 전에 결과 창에서 손으로 넣은 글([새 글 넣기])은 다시 가져와도 남김 (사용자 결정 "넣은 글도 남김"). 번역 블록은 안 옮김 (글은 그림째 옴).
        // 식자 정보가 잠겨 있으면 여기서 던져 그 장을 멈춤 (식자 걸음이 그 json을 덮으면 넣은 글이 사라짐), 깨졌으면 알리고 없이 감
        var earlier = PreviousBlocks(pg.OutPath, pg.File, settings.TranslateTarget, out bool unreadable);
        if (unreadable) Warn(cx, pg, Loc.T("전에 손으로 넣은 글을 읽지 못했다냥(식자 정보가 깨졌다냥) — 이 장은 그 글 없이 간다냥"));
        pg.Blocks = earlier == null ? [] : TextBlockInfo.CarryAdded([], earlier, out _);
        return await Task.Run(() =>
        {
            using var page = ImgIo.Read(work, ImreadModes.Color);
            if (page.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(work)}"));
            (pg.SrcW, pg.SrcH) = (page.Width, page.Height);
            var donorFile = cx.Donors!.Find(pg.File);
            // 받는 쪽에만 있는 쪽 (번역자 안내 쪽 등)
            if (donorFile == null) { Warn(cx, pg, Loc.T("번역본에 같은 쪽이 없어 그대로 뒀다냥")); return work; }
            using var donorRaw = ReadOrEmpty(donorFile);
            // 짝을 지은 뒤 없어졌거나 잠긴 그림·깨진 그림: 이 장은 글을 못 옮긴 채 감 (검열을 지운 그림은 버리지 않음)
            if (donorRaw.Empty()) { Warn(cx, pg, Loc.T("번역본의 같은 쪽을 읽지 못해 그대로 뒀다냥")); return work; }
            using var donor = EditionOverlay.Align(page, donorRaw, out var valid);
            using var cover = valid;
            if (donor == null) { Warn(cx, pg, Loc.T("번역본의 같은 쪽을 겹쳐 맞추지 못해 그대로 뒀다냥")); return work; }
            cx.Ct.ThrowIfCancellationRequested();
            // 표지(번역본 첫 쪽과 짝지은 앞쪽 쪽, 두 판 다 컬러)는 번역본 표지를 통째로 씀 (사용자 결정 — 색 있는 큰 제목은 조각으로 못 옮김). 번역본 그림이 없는 자리는 받는 쪽 그대로
            if (cx.Donors!.IsCover(pg.File) && EditionOverlay.IsColorPage(page) && EditionOverlay.IsColorPage(donorRaw))
            {
                // 번역본 표지 아래 귀퉁이의 연령 표시 마크(번역본에만 있는 글 든 덩어리)는 옮긴 뒤 둘레 그림으로 메움
                var (_, donorText) = OverlayDetectOverride != null ? OverlayDetectOverride(donor) : DetectText(cx.OverlayDetector!, donor);
                using (donorText)
                using (var marks = EditionOverlay.CoverMarks(page, donor, donorText))
                {
                    using (var all = cover?.Clone() ?? new Mat(page.Size(), MatType.CV_8UC1, Scalar.All(255)))
                        EditionOverlay.Paste(page, donor, all);
                    // 메우기는 LaMa로 (없으면 둘레 번짐으로)
                    var lama = new Engine.LamaInpainter(_onnx, unfusedOnGpu: true);
                    if (lama.IsReady) lama.Inpaint(page, marks);
                    else EditionOverlay.Mend(page, marks);
                }
                Warn(cx, pg, Loc.T("표지는 번역본 표지를 통째로 썼다냥"));
                return SaveOverlaid(cx, pg, page);
            }
            var (blocks, textMask) = OverlayDetectOverride != null ? OverlayDetectOverride(page) : DetectText(cx.OverlayDetector!, page);
            using var mask = textMask;
            using var plan = PlanTraced(pg, page, donor, mask, blocks, cover, CensorFor(cx, pg, donor));
            DumpPlan(pg, plan, mask);
            // 두 판이 다른데 못 옮긴 자리 (검열 자국이 낀 자리, 반쯤만 맞는 자리). 그림 위의 글이 두 판에 같으면(안 옮긴 효과음) 못 옮긴 것이 아님
            int left = plan.Sites.Count(s => s.Outcome is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece or OverlayOutcome.SameInBoth or OverlayOutcome.NoInk)
                && s.Piece != PieceCheck.SameText);
            if (plan.Moved == 0)
            {
                // 옮길 글이 없는 쪽(글 없는 쪽·두 판이 같은 쪽)은 말없이 그대로, 못 옮긴 글이 있으면 알림
                if (left > 0) Warn(cx, pg, Loc.F($"글 {left}곳을 옮기지 못해 그대로 뒀다냥 (번역본의 검열 자국이 닿은 글 등)"));
                return work;
            }
            EditionOverlay.Paste(page, donor, plan.CopyMask);
            // 도려낸 검열 자리 밑에 남는 받는 쪽 글의 획은 둘레 그림으로 메움
            EditionOverlay.Mend(page, plan.Fill);
            if (left > 0) Warn(cx, pg, Loc.F($"글 {plan.Moved}곳을 옮기고 {left}곳은 그대로 뒀다냥 (번역본의 검열 자국이 닿은 글 등)"));
            return SaveOverlaid(cx, pg, page);
        }, cx.Ct);
    }

    /// <summary>글을 옮긴 그림을 작업 폴더에 씀</summary>
    /// <returns>그 그림의 경로</returns>
    private static string SaveOverlaid(RunContext cx, ReviewPage pg, Mat page)
    {
        Directory.CreateDirectory(cx.WorkDir);
        var moved = Path.Combine(cx.WorkDir, pg.WorkKey + ".overlaid.png");
        ImgIo.Write(moved, page);
        pg.Overlaid = true;
        return moved;
    }


    /// <summary>번역본 한 쪽의 검열 마스크를 구할 함수 (규칙이 그만두려는 조각이 나올 때 그 쪽에서 한 번만 부름)</summary>
    /// <param name="donor">겹쳐 맞춘 번역본 쪽</param>
    /// <returns>검열 마스크(막대·모자이크, 받는 쪽 좌표)를 돌려주는 함수. 감지기가 없으면 null(규칙만), 감지기가 실패하면 그 쪽은 null을 돌려주고 알림</returns>
    private Func<Mat?>? CensorFor(RunContext cx, ReviewPage pg, Mat donor)
    {
        // 시험 대역이 있으면 그것, 감지기가 없으면 규칙만
        Func<Mat?>? find = OverlayCensorOverride != null ? () => OverlayCensorOverride(donor)
            : cx.OverlayCensor is { } detector ? () => CensorMaskOf(detector, donor, cx.OverlayCensorGate) : null;
        if (find == null) return null;
        return () =>
        {
            try { return find(); }
            // 감지기 오류(모델·그래픽카드)는 그 쪽만 감지기 없이 (작업은 계속)
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Warn(cx, pg, Loc.T("검열 감지가 실패해 이 장은 감지기 없이 봤다냥"));
                return null;
            }
        };
    }

    /// <summary>번역본 한 쪽의 검열 자리 (감지기의 막대·모자이크 검출을 다 칠함)</summary>
    /// <param name="donor">겹쳐 맞춘 번역본 쪽 (1·3·4채널)</param>
    /// <param name="gate">감지기를 쪽끼리 같이 쓰는 잠금</param>
    /// <returns>검열 마스크 (받는 쪽 크기 CV_8UC1, 호출자가 해제)</returns>
    private static Mat CensorMaskOf(AletheiaDetector detector, Mat donor, object gate)
    {
        var mask = new Mat(donor.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var bgr = new Mat();
        // 감지기는 BGR만 받음
        if (donor.Channels() == 3) donor.CopyTo(bgr);
        else Cv2.CvtColor(donor, bgr, donor.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
        List<AletheiaDetector.Instance> found;
        lock (gate) found = detector.Detect(bgr);
        foreach (var inst in found)
            using (inst)
            using (var roi = new Mat(mask, inst.Box))
                Cv2.BitwiseOr(roi, inst.Mask, roi);
        return mask;
    }

    /// <summary>그림을 읽되 못 열면(없어짐·잠김) 빈 Mat</summary>
    private static Mat ReadOrEmpty(string path)
    {
        try { return ImgIo.Read(path, ImreadModes.Color); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Mat(); }
    }

    /// <summary>쪽의 옮길 자리를 구함. 진단용: NEKO_OVERLAY_DBG=&lt;폴더&gt;면 조각을 본 자리마다의 갈래 그림(&lt;이름&gt;.piece&lt;블록 번호&gt;.png — 차이만 그림)도 남김</summary>
    private static OverlayPlan PlanTraced(ReviewPage pg, Mat page, Mat donor, Mat mask, IReadOnlyList<Rect> blocks, Mat? cover, Func<Mat?>? censor)
    {
        // 진단 폴더가 없으면 그대로 구함
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is not { Length: > 0 } dir) return EditionOverlay.PlanFor(page, donor, mask, blocks, cover, censor);
        var stem = Path.GetFileNameWithoutExtension(pg.File);
        EditionOverlay.PieceTrace = (i, img) =>
        {
            try
            {
                Directory.CreateDirectory(dir);
                ImgIo.Write(Path.Combine(dir, $"{stem}.piece{i}.png"), img);
            }
            catch { }   // 진단 파일을 못 써도 작업은 그대로
        };
        try { return EditionOverlay.PlanFor(page, donor, mask, blocks, cover, censor); }
        finally { EditionOverlay.PieceTrace = null; }
    }

    /// <summary>진단용: NEKO_OVERLAY_DBG=&lt;폴더&gt;면 쪽마다 옮긴 자리의 마스크(&lt;이름&gt;.copy.png)·받는 쪽 글 마스크(&lt;이름&gt;.text.png)·자리별 결과(&lt;이름&gt;.sites.txt)를 남김</summary>
    private static void DumpPlan(ReviewPage pg, OverlayPlan plan, Mat textMask)
    {
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is not { Length: > 0 } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            var stem = Path.GetFileNameWithoutExtension(pg.File);
            ImgIo.Write(Path.Combine(dir, stem + ".copy.png"), plan.CopyMask);
            ImgIo.Write(Path.Combine(dir, stem + ".text.png"), textMask);
            // 메운 자리 (도려낸 검열 자리 밑에 남은 받는 쪽 획) — 있을 때만
            if (Cv2.CountNonZero(plan.Fill) > 0) ImgIo.Write(Path.Combine(dir, stem + ".fill.png"), plan.Fill);
            // 다시 볼 때 쓴 검열 마스크 — 구했을 때만
            if (plan.Censor != null) ImgIo.Write(Path.Combine(dir, stem + ".censor.png"), plan.Censor);
            File.WriteAllLines(Path.Combine(dir, stem + ".sites.txt"),   // loc:none
                plan.Sites.Select(s => $"{s.Box.X},{s.Box.Y},{s.Box.Width},{s.Box.Height} {s.Outcome} closed={s.Closed} piece={s.Piece} cut={s.Cut} mark={s.Mark} second={s.Second}"));
        }
        catch { }   // 진단 파일을 못 써도 작업은 그대로
    }

    /// <summary>쪽의 글 블록과 획 마스크를 감지함 (번역 단계와 같은 블록 다듬기: 풍선 나누기 → 기둥 합치기 → 큰 손글씨 떼기)</summary>
    /// <returns>글 블록들과 획 마스크 (마스크는 받는 쪽이 치움)</returns>
    private static (IReadOnlyList<Rect> Blocks, Mat TextMask) DetectText(Engine.TextDetector detector, Mat page)
    {
        var det = detector.Detect(page);
        var split = new List<DetectedBlock>();
        foreach (var b in det.Blocks) split.AddRange(BubbleSplitter.Split(page, det.TextMask, b, det.Blocks));
        if (split.Count > det.Blocks.Count) split.Sort((p, q) => p.Y1 != q.Y1 ? p.Y1.CompareTo(q.Y1) : q.X1.CompareTo(p.X1));
        var merged = BubbleSplitter.MergeSiblings(page, det.TextMask, split);
        var blocks = BubbleSplitter.SplitOffGiants(page, det.TextMask, merged);
        return (blocks.Select(b => new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1)).ToList(), det.TextMask);
    }
}
