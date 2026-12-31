using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

// 결과 창의 영역 다시 번역: 고른 상자만 읽고 번역하고 지움 (작업 밖에서, 이 러너의 내장 AI 환경으로)
public partial class PipelineRunner
{
    /// <summary>시험용: 조각 읽기를 모델 없이 갈아 끼움 (그림, 상자 → 읽은 글, 상자 안 획 마스크 쪽 크기 또는 null)</summary>
    internal Func<Mat, Rect, (string Text, Mat? Strokes)>? RegionReadOverride { get; set; }
    /// <summary>시험용: 영역 번역의 번역기 (null이면 설정의 번역기)</summary>
    internal ITranslator? RegionTranslatorOverride { get; set; }
    /// <summary>시험용: 지우기를 모델 없이 갈아 끼움 (그림, 지울 마스크, 상자 → 지운 그림)</summary>
    internal Func<Mat, Mat, Rect, Mat>? RegionEraseOverride { get; set; }

    // 원문 언어마다 엔진 하나 (세션은 _onnx가 들고 Dispose가 놓음)
    private readonly Dictionary<string, EmbeddedTranslator> _regionEngines = [];

    /// <summary>그 언어의 영역 엔진 (없으면 만듦)</summary>
    private EmbeddedTranslator RegionEngine(AppSettings pinned)
    {
        lock (_regionEngines)
        {
            if (!_regionEngines.TryGetValue(pinned.TranslateSource, out var engine))
                _regionEngines[pinned.TranslateSource] = engine = new EmbeddedTranslator(pinned, _onnx);
            return engine;
        }
    }

    /// <summary>영역 번역의 설정: 그 쪽의 원문으로 박은 언어, 대사 ChatGPT 번역은 끔</summary>
    private AppSettings RegionSettings(IReadOnlyList<TextBlockInfo> blocks)
    {
        var copy = SourceLanguage.Pin(settings, blocks).ShallowClone();
        copy.TranslateDialogueChatGpt = false;
        return copy;
    }

    /// <summary>고른 상자 하나의 글을 읽고 번역하고 지움 (그림은 안 고침, 바뀐 조각을 돌려줌)</summary>
    /// <remarks>지울 획은 감지한 획 → 평평한 바탕의 먹 → 상자 전체 차례. 다른 보이는 블록 자리는 조각에서 뺌</remarks>
    /// <param name="view">식자 전 그림 + 지운 조각 + 손질 (BGR — 안 고침)</param>
    /// <param name="box">고른 상자 (view px)</param>
    /// <param name="blocks">그 쪽의 식자 블록 (원본 좌표)</param>
    /// <param name="scale">원본 → view 비율</param>
    /// <returns>결과 (Done일 때만 조각·블록)</returns>
    /// <exception cref="ArgumentException">그림이 BGR가 아니거나 상자가 쪽 밖</exception>
    /// <exception cref="OperationCanceledException">ct가 걸림</exception>
    public async Task<RegionResult> TranslateRegionAsync(Mat view, Rect box, IReadOnlyList<TextBlockInfo> blocks, LetterScale scale, IProgress<string>? status, CancellationToken ct)
    {
        if (view.Empty() || view.Type() != MatType.CV_8UC3) throw new ArgumentException("view must be a BGR image", nameof(view));   // loc:none
        var area = RegionTranslate.Clamp(box, view.Size()) ?? throw new ArgumentException("box is outside the page", nameof(box));   // loc:none
        ct.ThrowIfCancellationRequested();
        var pinned = RegionSettings(blocks);

        // 읽기 (진짜 엔진은 모델이 다 있어야 함)
        status?.Report(Loc.T("고른 자리의 글을 읽는 중이다냥"));
        if (RegionReadOverride == null && !RegionEngine(pinned).IsReady)
            throw new InvalidOperationException(Loc.T("내장 엔진 모델이 없다냥. 설정 → 구성요소에서 설치해 줘냥."));
        var (read, detected) = RegionReadOverride != null
            ? RegionReadOverride(view, area)
            : await Task.Run(() => RegionEngine(pinned).ReadRegion(view, area), ct);
        read ??= "";
        using var detectedMask = detected;
        ct.ThrowIfCancellationRequested();
        // 읽은 글이 없으면 그만
        if (string.IsNullOrWhiteSpace(read)) return new RegionResult(RegionOutcome.NoText, null, null, area, null, read);

        // 지울 획: 감지가 놓쳤으면 평평한 바탕의 먹, 그것도 없으면 상자 전체
        bool byDetection = RegionTranslate.Usable(detected, area);
        using var ink = byDetection ? null : RegionTranslate.InkStrokes(view, area);
        var (mask, textBox, whole) = RegionTranslate.StrokesOrBox(detected, ink, area, view.Size());
        using var eraseMask = mask;
        // 지울 획이 거의 남의 보이는 글 상자 안이면 그만 (조각에서 빠져 아무것도 안 지워짐)
        var keep = RegionTranslate.KeptBoxes(blocks, scale, view.Size());
        if (RegionTranslate.CoveredShare(eraseMask, keep) > 0.5) return new RegionResult(RegionOutcome.Covered, null, null, area, null, read);

        // 번역 (고른 번역기만, 효과음 표시는 안 부탁함)
        status?.Report(Loc.T("고른 자리의 글을 번역하는 중이다냥"));
        var translator = RegionTranslatorOverride ?? TranslatorFactory.Create(pinned);
        var opts = EmbeddedTranslator.DialogueOptions(pinned, Glossary.Parse(pinned.TranslateGlossary), RegionTranslate.ContextOf(blocks), [textBox], view.Size(), null) with { MarkSfx = false };
        string target = pinned.TranslateTarget;
        var marks = new string[1];
        var answers = await EmbeddedTranslator.TranslateCheckedAsync(translator, [read], opts, pinned.TranslateSourceInUse, target, ct, RegionTranslatorOverride, marks);
        var tr = EmbeddedTranslator.TameRunaway(EmbeddedTranslator.PolishTranslation(answers.Length > 0 ? answers[0] ?? "" : "", target), read);
        // 빈 글·원문 그대로·거절이면 그만
        if (!RegionTranslate.Takes(read, tr)) return new RegionResult(RegionOutcome.NoTranslation, null, null, area, null, read);
        ct.ThrowIfCancellationRequested();

        // 글자 색·크기는 지우기 전 그림에서 잼 (상자 전체를 메우면 못 잼, 먹은 넓히기 전 꼴로 잼)
        string color = "#000000";
        GlyphStats glyph = default;
        if (!whole)
        {
            using var measure = byDetection ? eraseMask.Clone() : RegionTranslate.Undilated(eraseMask);
            color = EmbeddedTranslator.SampleTextColor(view, measure, textBox);
            glyph = SourceGlyph.Measure(view, measure, textBox, read);
        }

        // 지우기 (view의 사본에서)
        status?.Report(Loc.T("고른 자리의 글을 지우는 중이다냥"));
        // 획을 찾았으면 작업처럼 글 자리를 블록 상자로 넘김 (넉넉히 잡은 상자에는 그림이 섞여 놓친 획을 못 더함)
        using var erased = RegionEraseOverride != null
            ? RegionEraseOverride(view, eraseMask, area)
            : await RegionEngine(pinned).EraseRegionAsync(view, eraseMask, whole ? area : textBox, whole, keep, ct);
        ct.ThrowIfCancellationRequested();
        var changed = RegionTranslate.Changed(view, erased, LateBlocks.Reach(area, view.Width, view.Height), keep);
        // 바뀐 픽셀이 없으면 넣을 것도 없음 (글이 남의 글 상자 아래)
        if (changed is not { } c) return new RegionResult(RegionOutcome.Covered, null, null, area, null, read);
        try
        {
            // 획을 찾았으면 작업의 블록처럼 (획 자리, 식자가 풍선을 잼)
            // 상자 전체였거나 획이 남의 블록 상자 안이면 (식자가 그 상자를 벽으로 써 풍선을 못 잼) 사용자 상자로 손으로 넣은 글처럼 (들임을 되돌린 원본 좌표)
            bool manual = whole || RegionTranslate.CentreInOther(textBox, blocks, scale);
            var (x1, y1, x2, y2) = manual
                ? scale.CommitBox(default, new LetterBox(area.X, area.Y, area.Width, area.Height)) ?? scale.ToSource(area.X, area.Y, area.Width, area.Height)
                : scale.ToSource(textBox.X, textBox.Y, textBox.Width, textBox.Height);
            // 늦게 넣는 블록(다시 찾은 글)으로 둠: 기존 블록끼리 먼저 자리·크기를 정하고 쪽 공통 크기·다수 굵기에도 안 낌 (기존 대사의 줄·크기가 안 바뀌게)
            var block = new TextBlockInfo(x1, y1, x2, y2, read, tr, 20, false, color, ManualRect: manual, Added: true, Late: LateBlocks.Found) with
            {
                Machine = tr,
                Review = marks[0] ?? "",
                SrcEm = Math.Round(glyph.Em, 1),
                SrcStroke = Math.Round(glyph.Stroke, 3),
                SrcThick = Math.Round(glyph.Thick, 3),
                SrcContrast = Math.Round(glyph.Contrast, 2),
            };
            return new RegionResult(RegionOutcome.Done, c.Patch, c.Alpha, c.Area, block, read);
        }
        catch
        {
            c.Patch.Dispose();
            c.Alpha.Dispose();
            throw;
        }
    }

    /// <summary>번역본의 같은 쪽을 겹쳐 맞추고 고른 상자 안을 그 그림으로 가져옴 (그림은 안 고침, 바뀐 조각을 돌려줌)</summary>
    /// <param name="view">식자 전 그림 + 손질 (BGR — 안 고침)</param>
    /// <param name="box">고른 상자 (view px)</param>
    /// <param name="donorPath">번역본의 그 쪽 파일</param>
    /// <returns>결과 (Done이고 바뀐 픽셀이 있을 때만 조각)</returns>
    /// <exception cref="ArgumentException">그림이 BGR가 아니거나 상자가 쪽 밖</exception>
    /// <exception cref="OperationCanceledException">ct가 걸림</exception>
    public async Task<BringResult> BringRegionAsync(Mat view, Rect box, string donorPath, CancellationToken ct)
    {
        if (view.Empty() || view.Type() != MatType.CV_8UC3) throw new ArgumentException("view must be a BGR image", nameof(view));   // loc:none
        var area = RegionTranslate.Clamp(box, view.Size()) ?? throw new ArgumentException("box is outside the page", nameof(box));   // loc:none
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() =>
        {
            using var donor = ReadOrEmpty(donorPath);
            // 없거나 못 읽는 파일
            if (donor.Empty()) return new BringResult(BringOutcome.Unreadable, null, null, area);
            ct.ThrowIfCancellationRequested();
            var r = RegionBring.Bring(view, donor, area);
            // 도는 사이 멈췄으면 조각을 버림
            if (ct.IsCancellationRequested) r.Dispose();
            ct.ThrowIfCancellationRequested();
            return r;
        }, ct);
    }

    /// <summary>번역본 폴더에서 이 원고의 쪽을 찾음 (책 전체를 차례대로 짝지음 — 쪽마다 따로 고르지 않음)</summary>
    /// <param name="editionDir">번역본 폴더</param>
    /// <param name="sources">이 책의 원고 전부 (차례는 안에서 맞춤)</param>
    /// <param name="source">찾을 원고</param>
    /// <returns>짝이 된 번역본 쪽의 전체 경로. 폴더가 없거나 그림이 없거나 짝이 없으면 null</returns>
    /// <exception cref="OperationCanceledException">ct가 걸림</exception>
    public static string? FindEditionPage(string editionDir, IReadOnlyList<string> sources, string source, CancellationToken ct) =>
        PairEdition(editionDir, [.. sources.Append(source)], ct).GetValueOrDefault(source);

    /// <summary>번역본 폴더와 이 책의 원고들을 한 번 짝지어 원고마다의 번역본 쪽을 돌려줌 (창이 쪽마다 다시 짝짓지 않게)</summary>
    /// <param name="editionDir">번역본 폴더</param>
    /// <param name="sources">이 책의 원고 전부 (차례는 안에서 맞춤)</param>
    /// <returns>원고 → 번역본 쪽 전체 경로 (짝이 없는 원고는 없음). 폴더가 없거나 그림이 없으면 빈 표</returns>
    /// <exception cref="OperationCanceledException">ct가 걸림</exception>
    public static IReadOnlyDictionary<string, string> PairEdition(string editionDir, IReadOnlyList<string> sources, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        EditionDonors donors;
        try { donors = EditionDonors.Open(editionDir); }
        // 폴더가 없거나 그림이 없거나 못 엶
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) { return map; }
        donors.Expect(sources);
        donors.Pair(ct);
        foreach (var s in sources.Distinct(StringComparer.OrdinalIgnoreCase))
            if (donors.Find(s) is { } found) map[s] = Path.GetFullPath(found);
        return map;
    }
}
