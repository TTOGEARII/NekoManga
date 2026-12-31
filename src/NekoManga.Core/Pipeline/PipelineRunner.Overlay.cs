using System.Runtime.ExceptionServices;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>번역본(주는 쪽)의 쪽들: 받는 쪽의 쪽마다 같은 쪽을 찾음</summary>
/// <remarks>판마다 파일 이름·쪽 수가 달라 축소 그림의 닮음으로 짝지음. 짝짓기는 한 번만 함 (두 판의 쪽을 다 읽음). 못 여는 그림은 그 쪽만 짝이 없음</remarks>
internal sealed class EditionDonors
{
    private readonly string[] _files;
    private readonly object _gate = new();
    private string[] _expected = [];
    private float[]?[]? _thumbs;
    private Dictionary<string, int>? _pairs;
    /// <summary>표지로 보는 받는 쪽 앞쪽 수 (맨 앞에 안내 쪽이 하나 있어도 되게)</summary>
    private const int CoverPages = 2;

    private EditionDonors(string[] files) => _files = files;

    /// <summary>번역본 폴더를 엶</summary>
    /// <param name="dir">번역본 폴더 (그 폴더 바로 아래의 그림만 봄)</param>
    /// <returns>그 폴더의 쪽들 (이름의 숫자 차례). 없거나 그림이 없으면 던짐</returns>
    public static EditionDonors Open(string dir)
    {
        dir = dir.Trim();
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(Loc.F($"번역본 폴더가 없다냥: {dir}"));
        var files = Directory.GetFiles(dir).Where(ImgIo.IsImageFile).OrderBy(f => f, EditionOverlay.NaturalOrder).ToArray();
        if (files.Length == 0) throw new InvalidDataException(Loc.F($"번역본 폴더에 그림이 없다냥: {dir}"));
        return new EditionDonors(files);
    }

    /// <summary>이번 작업의 받는 쪽 원고들을 알려 둠</summary>
    /// <param name="files">받는 쪽 원고 경로들 (경로의 숫자 차례가 쪽 차례)</param>
    public void Expect(IEnumerable<string> files) =>
        _expected = files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, EditionOverlay.NaturalOrder).ToArray();

    /// <summary>알려 둔 원고들을 번역본 쪽들과 짝지음 (한 번만 함)</summary>
    /// <param name="ct">취소 토큰</param>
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

    /// <summary>받는 쪽 한 쪽이 표지인지 (번역본 첫 쪽과 짝지은 앞쪽 쪽)</summary>
    /// <param name="file">받는 쪽 원고의 경로 (Expect로 알려 둔 것)</param>
    /// <returns>표지면 true</returns>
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
            // 없어졌거나 잠긴 그림은 그 쪽만 짝 없음 (던지면 짝짓기 전체가 실패함)
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }).ToArray();
}

// 번역본에서 말풍선 가져오기: 번역 걸음 대신 번역본의 글 자리를 그림째 옮김
public partial class PipelineRunner
{
    /// <summary>번역본의 같은 쪽을 겹쳐 맞추고 글 자리를 그 그림으로 바꿈 (번역 걸음 대신)</summary>
    /// <remarks>못 옮긴 쪽은 받은 그림 그대로 두고 경고함. 글 블록은 안 만듦</remarks>
    /// <param name="pg">처리할 쪽</param>
    /// <param name="work">검열을 지운 그림 (검열이 없던 장은 원고)</param>
    /// <returns>글을 옮긴 그림의 경로. 옮긴 것이 없으면 받은 경로 그대로</returns>
    private async Task<string> OverlayAsync(RunContext cx, ReviewPage pg, string work)
    {
        cx.Progress.Report(new(pg.File, Loc.T("번역본에서 말풍선을 옮기는 중이다냥"), 55));
        // 손으로 넣은 글은 다시 가져와도 남김, 번역 블록은 안 옮김 (사용자 결정)
        // 식자 정보가 잠겨 있으면 던져 그 장을 멈춤 (넣은 글을 지킴), 깨졌으면 알리고 없이 감
        var earlier = PreviousBlocks(pg.OutPath, pg.File, settings.TranslateTarget, out bool unreadable);
        if (unreadable) Warn(cx, pg, Loc.T("전에 손으로 넣은 글을 읽지 못했다냥(식자 정보가 깨졌다냥) — 이 장은 그 글 없이 간다냥"));
        pg.Blocks = earlier == null ? [] : TextBlockInfo.CarryAdded([], earlier, out _);
        var done = await Task.Run(() =>
        {
            using var page = ImgIo.Read(work, ImreadModes.Color);
            if (page.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(work)}"));
            (pg.SrcW, pg.SrcH) = (page.Width, page.Height);
            var donorFile = cx.Donors!.Find(pg.File);
            // 받는 쪽에만 있는 쪽 (번역자 안내 쪽 등)
            if (donorFile == null) return new OverlayDone(work, 0, 0, null, OverlayLeft.NoPair);
            using var donorRaw = ReadOrEmpty(donorFile);
            // 짝지은 뒤 없어졌거나 깨진 그림이면 글 없이 감 (검열 지운 그림은 지킴)
            if (donorRaw.Empty()) return new OverlayDone(work, 0, 0, null, OverlayLeft.Unreadable);
            using var donor = EditionOverlay.Align(page, donorRaw, out var valid);
            using var cover = valid;
            if (donor == null) return new OverlayDone(work, 0, 0, null, OverlayLeft.NotAligned);
            cx.Ct.ThrowIfCancellationRequested();
            // 컬러 표지는 번역본 표지를 통째로 씀 (사용자 결정)
            if (cx.Donors!.IsCover(pg.File) && EditionOverlay.IsColorPage(page) && EditionOverlay.IsColorPage(donorRaw))
            {
                // 번역본 표지 귀퉁이의 마크(연령 표시 등)는 둘레 그림으로 메움
                var (_, donorText) = OverlayDetectOverride != null ? OverlayDetectOverride(donor) : DetectText(cx.OverlayDetector!, donor);
                using (donorText)
                using (var marks = EditionOverlay.CoverMarks(page, donor, donorText))
                {
                    using (var all = cover?.Clone() ?? new Mat(page.Size(), MatType.CV_8UC1, Scalar.All(255)))
                        EditionOverlay.Paste(page, donor, all);
                    // LaMa로 메우고 없으면 둘레 번짐으로
                    var lama = new Engine.LamaInpainter(_onnx, unfusedOnGpu: true);
                    if (lama.IsReady) lama.Inpaint(page, marks);
                    else EditionOverlay.Mend(page, marks);
                }
                Warn(cx, pg, Loc.T("표지는 번역본 표지를 통째로 썼다냥"));
                return new OverlayDone(SaveOverlaid(cx, pg, page), 0, 0, null, OverlayLeft.Nothing);
            }
            var (blocks, textMask) = OverlayDetectOverride != null ? OverlayDetectOverride(page) : DetectText(cx.OverlayDetector!, page);
            using var mask = textMask;
            // 밝기 틀이 다른 판: 옮길 자리는 받는 쪽을 번역본 틀로 옮겨 보고, 얹는 그림은 번역본을 받는 쪽 틀로 옮김
            var tone = EditionOverlay.ToneCurve(page, donor, cover);
            using var seen = tone == null ? null : EditionOverlay.WithTone(page, EditionOverlay.InverseTone(tone));
            using var toned = tone == null ? null : EditionOverlay.WithTone(donor, tone);
            DumpDonor(pg, seen ?? page, donor, toned ?? donor);
            var censor = CensorFor(cx, pg, donor);
            // 번역본 글자 감지는 쪽마다 한 번만 (계획의 글 자리와 갈아 끼우기가 같이 씀)
            using var donorDetection = new DonorDetection(() => OverlayDetectOverride != null ? OverlayDetectOverride(donor).TextMask : cx.OverlayDetector!.Detect(donor).TextMask);
            using var plan = PlanTraced(pg, seen ?? page, donor, mask, blocks, cover, censor, TextZoneFor(cx, pg, donor, donorDetection), SfxZoneFor(cx, pg, donor));
            DumpPlan(pg, plan, mask);
            bool PlanMoved(int k) => plan.Sites[k].Outcome is OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece;
            // 두 판이 다른데 못 옮긴 자리 (두 판에 같은 글은 안 셈)
            var left = Enumerable.Range(0, plan.Sites.Count).Where(k => plan.Sites[k].Outcome is not (OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece or OverlayOutcome.SameInBoth or OverlayOutcome.NoInk)
                && plan.Sites[k].Piece != PieceCheck.SameText).ToList();
            var swaps = new List<RegionSwap>();
            try
            {
                // 한국어판이 칸을 옮겨 앉혀 그 자리만 어긋난 블록 (전의 방식이 옮긴 블록도 그 어긋남만큼 당겨 갈아 끼워 봄)
                var shifted = EditionOverlay.ShiftedBlocks(seen ?? page, donor, mask, blocks);
                // 갈아 끼워 볼 자리: 못 옮긴 자리(규칙이 새 글 없음을 보고 그만둔 자리는 빼고)와 어긋난 블록 — 규칙이 검열 자국을 보고 그만둔 자리는 안 봄
                var tryAgain = Enumerable.Range(0, plan.Sites.Count).Where(k =>
                    !(plan.Sites[k].Piece == PieceCheck.MarkOverText && plan.Sites[k].Mark is not (PieceMark.None or PieceMark.Far))
                    && (shifted.Any(m => m.Site == k) ? plan.Sites[k].Outcome != OverlayOutcome.NoInk : left.Contains(k) && plan.Sites[k].Piece != PieceCheck.NoNewText)).ToList();
                if (tryAgain.Count > 0) swaps = SwapLeft(cx, pg, seen ?? page, donor, cover, mask, plan, tryAgain, censor, shifted, donorDetection);
            }
            // 덧붙인 걸음이 실패하면 전의 방식의 결과만 씀
            catch (Exception ex) when (ex is not OperationCanceledException || !cx.Ct.IsCancellationRequested)
            {
                foreach (var w in swaps) w.Dispose();
                swaps = [];
                Warn(cx, pg, Loc.T("글 자리 짝짓기가 실패해 이 장은 전의 방식으로만 옮겼다냥"));
            }
            try
            {
                // 전의 방식이 옮긴 블록을 갈아 끼웠으면 그 블록만 가져온 덩어리는 버리고 (그 상자 안은 덮어씀), 당겨 갈아 끼운 글의 원래 자리도 버림 (두 겹 방지)
                var redone = swaps.Select(w => w.Site).Where(PlanMoved).ToHashSet();
                using var copied = EditionOverlay.CopyBeforeSwaps(plan, swaps, redone);
                var leftAt = left.Where(k => !swaps.Any(w => w.Site == k)).Select(k => plan.Sites[k].Box).ToList();
                int moved = plan.Moved + swaps.Count(w => !PlanMoved(w.Site));
                // 옮길 글이 없으면 받은 그림 그대로
                if (moved == 0) return new OverlayDone(work, 0, leftAt.Count, leftAt, OverlayLeft.Sites);
                EditionOverlay.Paste(page, toned ?? donor, copied);
                // 도려낸 검열 자리 밑에 남은 받는 쪽 획은 둘레 그림으로 메움
                EditionOverlay.Mend(page, plan.Fill);
                // 전의 방식이 옮긴 픽셀은 덮지 않음 (갈아 끼운 어긋난 블록의 상자 안은 덮음)
                using var keep = redone.Count == 0 ? null : EditionOverlay.Blanked(copied, page.Size(), redone.Select(k => plan.Sites[k].Box));
                EditionOverlay.PasteSwaps(page, toned ?? donor, swaps, keep ?? copied);
                return new OverlayDone(SaveOverlaid(cx, pg, page), moved, leftAt.Count, leftAt, OverlayLeft.Sites);
            }
            finally { foreach (var w in swaps) w.Dispose(); }
        }, cx.Ct);
        // 번역본에서 가져온 쪽은 짝이 된 번역본 쪽을 식자 정보에 적음 (결과 창이 그 자리를 다시 가져올 때 씀)
        if (pg.Overlaid && cx.Donors!.Find(pg.File) is { } brought) pg.Edition = Path.GetFullPath(brought);
        return await FillLeftAsync(cx, pg, done, earlier);
    }

    /// <summary>번역본에서 못 가져온 글이 어떤 것인지</summary>
    private enum OverlayLeft
    {
        /// <summary>없음 (표지 등)</summary>
        Nothing,
        /// <summary>몇 자리 (검열이 닿은 글·자를 선 없는 글 등)</summary>
        Sites,
        /// <summary>쪽 전체: 번역본에 같은 쪽이 없음</summary>
        NoPair,
        /// <summary>쪽 전체: 번역본의 같은 쪽을 못 읽음</summary>
        Unreadable,
        /// <summary>쪽 전체: 겹쳐 맞추지 못함</summary>
        NotAligned,
    }

    /// <summary>한 쪽을 옮긴 결과</summary>
    /// <param name="Path">옮긴 그림 (옮긴 것이 없으면 받은 그림)</param>
    /// <param name="Moved">가져온 자리 수</param>
    /// <param name="Left">못 가져온 자리 수</param>
    /// <param name="At">못 가져온 자리의 상자 (쪽 전체면 null)</param>
    private sealed record OverlayDone(string Path, int Moved, int Left, IReadOnlyList<Rect>? At, OverlayLeft Kind);

    /// <summary>번역본에서 못 가져온 대사를 번역해 넣음 (효과음은 그대로 — 사용자 결정). 못 하면 원문으로 두고 알림</summary>
    /// <param name="earlier">전에 손으로 넣은 글 (없으면 null)</param>
    /// <returns>식자할 그림의 경로 (번역해 넣었으면 그 글을 지운 그림)</returns>
    private async Task<string> FillLeftAsync(RunContext cx, ReviewPage pg, OverlayDone done, IReadOnlyList<TextBlockInfo>? earlier)
    {
        // 번역 없이 둘 때의 알림 (전과 같은 글)
        void SayLeft()
        {
            if (done.Kind == OverlayLeft.NoPair) Warn(cx, pg, Loc.T("번역본에 같은 쪽이 없어 그대로 뒀다냥"));
            else if (done.Kind == OverlayLeft.Unreadable) Warn(cx, pg, Loc.T("번역본의 같은 쪽을 읽지 못해 그대로 뒀다냥"));
            else if (done.Kind == OverlayLeft.NotAligned) Warn(cx, pg, Loc.T("번역본의 같은 쪽을 겹쳐 맞추지 못해 그대로 뒀다냥"));
            else if (done.Left > 0 && done.Moved == 0) Warn(cx, pg, Loc.F($"글 {done.Left}곳을 옮기지 못해 그대로 뒀다냥 (번역본의 검열 자국이 닿은 글 등)"));
            else if (done.Left > 0) Warn(cx, pg, Loc.F($"글 {done.Moved}곳을 옮기고 {done.Left}곳은 그대로 뒀다냥 (번역본의 검열 자국이 닿은 글 등)"));
        }
        bool whole = done.Kind is OverlayLeft.NoPair or OverlayLeft.Unreadable or OverlayLeft.NotAligned;
        // 번역할 글이 없거나 꺼 두었으면 전과 같음
        if (!settings.EditionFillTranslate || !(whole || done.Left > 0)) { SayLeft(); return done.Path; }
        if (TranslatePageOverride == null && cx.Translator == null)
        {
            SayLeft();
            // 엔진이 없으면 작업에 한 번만 알림
            if (!cx.FillWarned) Warn(cx, pg, Loc.F($"못 옮긴 글을 번역하지 못해 원문으로 뒀다냥 — {cx.FillMissing}"));
            cx.FillWarned = true;
            return done.Path;
        }
        cx.Progress.Report(new(pg.File, Loc.T("번역본에서 못 가져온 대사를 번역하는 중이다냥"), 58));
        var status = new Progress<string>(m => cx.Progress.Report(new(pg.File, m, 58)));
        PageTranslation tr;
        try
        {
            tr = TranslatePageOverride != null
                ? TranslatePageOverride(new TranslateCall(done.Path, cx.WorkDir, pg.WorkKey, null, null, false, Only: whole ? null : done.At, Fill: true, Source: cx.Source))
                : await cx.Translator!.TranslatePageAsync(done.Path, cx.WorkDir, status, cx.Ct, pg.WorkKey + ".fill", only: whole ? null : done.At);   // loc:none
        }
        catch (OperationCanceledException) when (cx.Ct.IsCancellationRequested) { throw; }
        // 번역 실패는 그 쪽만 원문으로 둠 (가져온 글은 지킴)
        catch (Exception ex)
        {
            SayLeft();
            Warn(cx, pg, Loc.F($"못 옮긴 글을 번역하지 못해 원문으로 뒀다냥 — {ex.Message}"));
            return done.Path;
        }
        int filled = tr.Blocks.Count;
        if (filled == 0) { SayLeft(); return done.Path; }
        pg.Blocks = earlier == null ? tr.Blocks.ToList() : TextBlockInfo.CarryAdded(tr.Blocks, earlier, out _);
        if (done.Kind == OverlayLeft.NoPair) Warn(cx, pg, Loc.F($"번역본에 같은 쪽이 없어 대사 {filled}곳을 번역해 넣었다냥"));
        else if (done.Kind == OverlayLeft.Unreadable) Warn(cx, pg, Loc.F($"번역본의 같은 쪽을 읽지 못해 대사 {filled}곳을 번역해 넣었다냥"));
        else if (done.Kind == OverlayLeft.NotAligned) Warn(cx, pg, Loc.F($"번역본의 같은 쪽을 겹쳐 맞추지 못해 대사 {filled}곳을 번역해 넣었다냥"));
        else Warn(cx, pg, Loc.F($"가져온 글 {done.Moved}곳 · 번역해 넣은 글 {filled}곳 · 그대로 둔 글 {Math.Max(0, done.Left - filled)}곳"));
        return tr.InpaintedPath;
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


    /// <summary>번역본 한 쪽의 검열 마스크를 구할 함수를 만듦 (필요할 때 한 번만 부름)</summary>
    /// <param name="donor">겹쳐 맞춘 번역본 쪽</param>
    /// <returns>검열 마스크 함수. 감지기가 없으면 null, 감지 실패면 알리고 null을 돌려줌</returns>
    private Func<Mat?>? CensorFor(RunContext cx, ReviewPage pg, Mat donor)
    {
        // 시험 대역이 있으면 그것, 감지기가 없으면 규칙만
        Func<Mat?>? find = OverlayCensorOverride != null ? () => OverlayCensorOverride(donor)
            : cx.OverlayCensor is { } detector ? () => CensorMaskOf(detector, donor, cx.OverlayCensorGate) : null;
        if (find == null) return null;
        return () =>
        {
            try { return find(); }
            // 감지기 오류는 그 쪽만 감지기 없이 봄 (작업은 계속)
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Warn(cx, pg, Loc.T("검열 감지가 실패해 이 장은 감지기 없이 봤다냥"));
                return null;
            }
        };
    }

    /// <summary>번역본 쪽의 글자 감지 마스크 (처음 물을 때 한 번만 구함, 실패는 기억해 물을 때마다 다시 던짐)</summary>
    /// <param name="detect">감지 (쪽 크기 마스크를 새로 만들어 돌려줌)</param>
    internal sealed class DonorDetection(Func<Mat> detect) : IDisposable
    {
        private Mat? _mask;
        private ExceptionDispatchInfo? _failed;

        /// <summary>글 획 마스크 (여기서 해제)</summary>
        public Mat Mask
        {
            get
            {
                _failed?.Throw();
                if (_mask != null) return _mask;
                try { return _mask = detect(); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _failed = ExceptionDispatchInfo.Capture(ex);
                    throw;
                }
            }
        }

        public void Dispose() => _mask?.Dispose();
    }

    /// <summary>계획이 물을 번역본 글 자리: 글자 감지 마스크를 넓힌 것 + 글줄 상자</summary>
    /// <remarks>감지가 실패하면 알리고 null (그 쪽 조각은 전처럼 가져옴)</remarks>
    private Func<Mat?> TextZoneFor(RunContext cx, ReviewPage pg, Mat donor, DonorDetection donorText) => () =>
    {
        try
        {
            IReadOnlyList<Rect> lines = OverlayLinesOverride != null ? OverlayLinesOverride(donor) : cx.OverlayLines?.FindLines(donor) ?? [];
            var zone = EditionOverlay.TextZone(donorText.Mask, lines);
            DumpZone(pg, "dzone", zone);   // loc:none
            return zone;
        }
        catch (OperationCanceledException) when (cx.Ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            Warn(cx, pg, Loc.T("번역본 글자 감지가 실패해 이 장은 조각을 전처럼 가져왔다냥"));
            return null;
        }
    };

    /// <summary>계획이 물을 번역본 효과음 자리 (Koharu가 효과음으로 본 글자 마스크를 넓힌 것)</summary>
    /// <remarks>찾기가 없으면 null. 실패하면 알리고 null (그 쪽은 효과음 자리 없이 봄)</remarks>
    private Func<Mat?>? SfxZoneFor(RunContext cx, ReviewPage pg, Mat donor)
    {
        if (OverlaySfxOverride == null && cx.Koharu == null) return null;
        return () =>
        {
            try
            {
                Mat? zone;
                if (OverlaySfxOverride != null)
                {
                    using var glyphs = OverlaySfxOverride(donor);
                    zone = glyphs == null ? null : EditionOverlay.SfxZone(glyphs);
                }
                else zone = EditionOverlay.SfxZone(cx.Koharu!.Detect(donor, cx.Ct));
                if (zone != null) DumpZone(pg, "sfxzone", zone);   // loc:none
                return zone;
            }
            catch (OperationCanceledException) when (cx.Ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                Warn(cx, pg, Loc.T("효과음 자리 찾기가 실패해 이 장은 효과음 자리 없이 봤다냥"));
                return null;
            }
        };
    }

    /// <summary>진단용: NEKO_OVERLAY_DBG면 번역본의 글·효과음 자리를 남김</summary>
    private static void DumpZone(ReviewPage pg, string kind, Mat zone)
    {
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is not { Length: > 0 } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            ImgIo.Write(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(pg.File)}.{kind}.png"), zone);   // loc:none
        }
        catch { }   // 진단 파일을 못 써도 작업은 그대로
    }

    /// <summary>번역본 한 쪽의 검열 자리 (감지기의 막대·모자이크 검출 전부)</summary>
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

    /// <summary>쪽의 옮길 자리를 구함 (NEKO_OVERLAY_DBG면 조각마다 갈래 그림도 남김)</summary>
    private static OverlayPlan PlanTraced(ReviewPage pg, Mat page, Mat donor, Mat mask, IReadOnlyList<Rect> blocks, Mat? cover, Func<Mat?>? censor, Func<Mat?>? textZone, Func<Mat?>? sfxZone)
    {
        // 진단 폴더가 없으면 그대로 구함
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is not { Length: > 0 } dir) return EditionOverlay.PlanFor(page, donor, mask, blocks, cover, censor, textZone, sfxZone);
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
        try { return EditionOverlay.PlanFor(page, donor, mask, blocks, cover, censor, textZone, sfxZone); }
        finally { EditionOverlay.PieceTrace = null; }
    }

    /// <summary>진단용: NEKO_OVERLAY_DBG_DONOR면 옮길 자리를 본 두 그림과 얹은 번역본 쪽을 그 폴더에 남김</summary>
    /// <param name="seen">옮길 자리를 볼 때의 받는 쪽</param>
    /// <param name="donor">겹쳐 맞춘 번역본 쪽</param>
    /// <param name="pasted">얹는 번역본 쪽 (밝기 틀을 맞춘 것)</param>
    private static void DumpDonor(ReviewPage pg, Mat seen, Mat donor, Mat pasted)
    {
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG_DONOR") is not { Length: > 0 } dir) return;
        try
        {
            var stem = Path.GetFileNameWithoutExtension(pg.File);
            foreach (var (sub, img) in new[] { ("base", seen), ("donor", donor), ("paste", pasted) })   // loc:none
            {
                Directory.CreateDirectory(Path.Combine(dir, sub));
                ImgIo.Write(Path.Combine(dir, sub, stem + ".png"), img);
            }
        }
        catch { }   // 진단 파일을 못 써도 작업은 그대로
    }

    /// <summary>진단용: NEKO_OVERLAY_DBG면 쪽마다 옮긴 자리·글 마스크·자리별 결과를 남김</summary>
    private static void DumpPlan(ReviewPage pg, OverlayPlan plan, Mat textMask)
    {
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is not { Length: > 0 } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            var stem = Path.GetFileNameWithoutExtension(pg.File);
            ImgIo.Write(Path.Combine(dir, stem + ".copy.png"), plan.CopyMask);
            ImgIo.Write(Path.Combine(dir, stem + ".text.png"), textMask);
            // 메운 자리 (있을 때만)
            if (Cv2.CountNonZero(plan.Fill) > 0) ImgIo.Write(Path.Combine(dir, stem + ".fill.png"), plan.Fill);
            // 다시 볼 때 쓴 검열 마스크 (구했을 때만)
            if (plan.Censor != null) ImgIo.Write(Path.Combine(dir, stem + ".censor.png"), plan.Censor);
            // 조각에서 뺀 떠돌이 먹 (있을 때만)
            if (Cv2.CountNonZero(plan.Stray) > 0) ImgIo.Write(Path.Combine(dir, stem + ".stray.png"), plan.Stray);
            File.WriteAllLines(Path.Combine(dir, stem + ".sites.txt"),   // loc:none
                plan.Sites.Select(s => $"{s.Box.X},{s.Box.Y},{s.Box.Width},{s.Box.Height} {s.Outcome} closed={s.Closed} piece={s.Piece} cut={s.Cut} mark={s.Mark} second={s.Second}"));
        }
        catch { }   // 진단 파일을 못 써도 작업은 그대로
    }

    /// <summary>못 옮긴 자리를 두 판의 글자 감지 자리끼리 갈아 끼울 자리로 정함 (번역본 쪽 글자 감지는 계획과 같이 씀)</summary>
    /// <param name="basePage">옮길 자리를 본 받는 쪽</param>
    /// <param name="donor">겹쳐 맞춘 번역본 쪽</param>
    /// <param name="left">못 옮긴 자리 번호</param>
    /// <param name="censor">번역본 검열 감지 (계획이 안 구했으면 여기서 구함, 없으면 null)</param>
    /// <param name="shifted">그 자리만 어긋난 블록 (진단 덤프에 적음)</param>
    /// <param name="donorText">번역본 글자 감지 (계획과 같이 씀)</param>
    private List<RegionSwap> SwapLeft(RunContext cx, ReviewPage pg, Mat basePage, Mat donor, Mat? cover, Mat mask, OverlayPlan plan, List<int> left, Func<Mat?>? censor,
        List<(int Site, Rect Box, Point Shift)> shifted, DonorDetection donorText)
    {
        // 번역본은 글 마스크만 씀 (블록은 안 나눔)
        var donorMask = donorText.Mask;
        // 계획이 검열 감지기에 안 물었으면 여기서 한 번 (계획과 같은 꼴로 고침)
        var found = plan.CensorAsked ? null : EditionOverlay.CensorMask(censor?.Invoke(), donor.Size());
        try
        {
            var why = Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is { Length: > 0 } ? shifted.Select(m => $"shifted {m.Site} {m.Shift.X},{m.Shift.Y}").ToList() : null;   // loc:none
            var swaps = EditionOverlay.SwapRegions(basePage, donor, cover, mask, plan.Sites.Select(s => s.Box).ToList(), left, donorMask, plan.Censor ?? found, why, plan.Bars);
            // 전의 방식이 옮긴 블록은 그 어긋남만큼 당겨 갈아 끼울 때만 바꿈 (제자리로 갈아 끼우면 전의 결과 그대로)
            foreach (var w in swaps.Where(w => !EditionOverlay.UsesSwap(plan.Sites[w.Site], w)).ToList())
            {
                why?.Add($"skip {w.Site} shift={w.Shift.X},{w.Shift.Y} kept earlier");   // loc:none
                swaps.Remove(w);
                w.Dispose();
            }
            DumpSwaps(pg, swaps, donorMask, why);
            return swaps;
        }
        finally { found?.Dispose(); }
    }

    /// <summary>진단용: NEKO_OVERLAY_DBG면 갈아 끼운 자리(자리 번호·어긋남·픽셀 수)와 번역본 글 마스크를 남김</summary>
    private static void DumpSwaps(ReviewPage pg, List<RegionSwap> swaps, Mat donorMask, List<string>? why)
    {
        if (Environment.GetEnvironmentVariable("NEKO_OVERLAY_DBG") is not { Length: > 0 } dir) return;
        try
        {
            Directory.CreateDirectory(dir);
            var stem = Path.GetFileNameWithoutExtension(pg.File);
            ImgIo.Write(Path.Combine(dir, stem + ".donortext.png"), donorMask);
            using var all = new Mat(donorMask.Size(), MatType.CV_8UC1, Scalar.All(0));
            foreach (var w in swaps)
                using (var at = new Mat(all, w.Window))
                {
                    Cv2.BitwiseOr(at, w.Mask, at);
                    if (w.Erase != null) Cv2.BitwiseOr(at, w.Erase, at);
                }
            ImgIo.Write(Path.Combine(dir, stem + ".swap.png"), all);
            File.WriteAllLines(Path.Combine(dir, stem + ".swaps.txt"),   // loc:none
                swaps.Select(w => $"{w.Site} shift={w.Shift.X},{w.Shift.Y} px={Cv2.CountNonZero(w.Mask)}" + (w.Erase != null ? $" erase={Cv2.CountNonZero(w.Erase)}" : "")).Concat(why ?? []));   // loc:none
        }
        catch { }   // 진단 파일을 못 써도 작업은 그대로
    }

    /// <summary>쪽의 글 블록과 획 마스크를 감지함 (번역 단계와 같은 블록 다듬기)</summary>
    /// <returns>글 블록들과 획 마스크 (마스크는 호출자가 해제)</returns>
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
