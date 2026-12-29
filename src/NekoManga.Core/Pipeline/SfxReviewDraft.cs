namespace NekoManga.Core.Pipeline;

/// <summary>효과음 창에 올릴 쪽 하나</summary>
/// <param name="OutPath">결과 파일 경로</param>
/// <param name="Source">원고 경로</param>
/// <param name="PageIndex">화 안의 차례 (0부터)</param>
public sealed record SfxPageRef(string OutPath, string Source, int PageIndex);

/// <summary>효과음 후보의 종류 — 글 종류는 <see cref="TextKind"/></summary>
public static class SfxKind
{
    /// <summary>효과음</summary>
    public const string Sfx = "sfx";
}

/// <summary>초안의 후보 상자 하나</summary>
/// <param name="OriginalBox">창을 연 때의 상자</param>
/// <param name="Included">이번 번역에 넣을지 (저장 안 함)</param>
/// <param name="Deleted">지웠는지 ([시작] 때 삭제로 저장, 새 상자면 버림)</param>
/// <param name="New">이 창에서 그린 상자</param>
/// <param name="Manual">그린 영역 (저장된 것 포함)</param>
/// <param name="Touched">사용자가 그렸거나 상자를 고쳐 저장한 후보 (판독 없음)</param>
/// <param name="Kind">종류 — <see cref="SfxKind.Sfx"/>·<see cref="TextKind.Title"/>·<see cref="TextKind.Art"/></param>
/// <param name="Done">번역·그림이 끝난 글 (처음에 안 고름, 고르면 다시 보냄)</param>
/// <param name="Auto">끝난 글이면 자동으로 끝냈는지, 안 끝났으면 작업이 자동으로 보내려고 고른 것인지</param>
public sealed record SfxDraftBox(string RegionId, SfxBox Box, SfxBox OriginalBox, double Confidence, string? RecognizedText,
    bool Included, bool Deleted, bool New, bool Manual, bool Touched = false, string Kind = SfxKind.Sfx, bool Done = false, bool Auto = false)
{
    /// <summary>저장된 후보의 상자를 고쳤는지</summary>
    public bool Edited => !New && Box != OriginalBox;

    /// <summary>기록에 저장된 종류 — Kind와 다르면 [시작] 때 옮김 (새 상자는 안 봄)</summary>
    internal string StoredKind { get; init; } = Kind;

    /// <summary>거절·실패했거나 원문으로 되돌린 글 (지은 때의 값 — 대기 글 수에서 뺌)</summary>
    public bool Refused { get; init; }

    /// <summary>지금 목표 언어와 다른 언어로 끝난 글 (지은 때의 값 — 안 끝난 것처럼 처음에 고르고 대기 글로 셈)</summary>
    public bool OtherLanguage { get; init; }

    /// <summary>끝난 결과에 그림이 있는지 (지은 때의 값 — 글꼴 글로 다시 보내면 버림)</summary>
    internal bool ResultLayer { get; init; }

    /// <summary>끝난 결과에 지운 조각이 있는지 (지은 때의 값 — 원문 지우기 없이 다시 보내면 버림)</summary>
    internal bool ResultErase { get; init; }

    /// <summary>손으로 넣은 번역 (앞뒤 빈칸 뗌), 없으면 null — 글 상자만 씀 (보낼 때 ChatGPT 번역을 건너뜀)</summary>
    public string? Translation { get; init; }

    /// <summary>기록에 저장된 손 번역 — Translation과 다르면 [시작] 때 갈아 끼움</summary>
    internal string? StoredTranslation { get; init; }

    /// <summary>이 창에서 번역을 적어 한 번 골라 준 상자 (그 뒤로는 적어도 고름을 안 바꿈)</summary>
    internal bool TypedPick { get; init; }
}

/// <summary>초안의 쪽 하나</summary>
/// <param name="Revision">창을 연 때(또는 마지막 저장 뒤)의 쪽 판</param>
/// <param name="Ready">상자를 둘 수 있는 쪽 (효과음은 식자 정보, 글은 글 기록과 결과 그림이 있어야)</param>
/// <param name="Problem">기록을 못 읽은 까닭, 없으면 null (한 기록이면 그 종류 상자만 빠짐, 둘 다면 두 까닭을 줄로 이음)</param>
/// <param name="Revivable">저장된 삭제(효과음·글) 가운데 [초기화]로 되살릴 수 있는 수 (지은 때의 값)</param>
public sealed record SfxDraftPage(string OutPath, string Source, int PageIndex, string Revision, bool Ready, string? Problem, IReadOnlyList<SfxDraftBox> Boxes,
    int Revivable = 0)
{
    /// <summary>효과음 상자를 둘 수 있는지 (효과음을 보는 창이고 식자 정보가 있고 효과음 기록을 읽음)</summary>
    internal bool SfxReady { get; init; }
    /// <summary>글 상자를 둘 수 있는지 (식자 정보가 있거나 글 기록과 결과 그림이 있음)</summary>
    internal bool TextReady { get; init; }
    /// <summary>디스크에서 지은 때의 쪽 판 — Revivable은 이 판의 값 (저장하면 Revision만 바뀜)</summary>
    internal string BuiltRevision { get; init; } = "";
}

/// <summary>[시작]·[검토 완료]의 결과</summary>
/// <param name="Ok">저장했는지 (판이 다른 쪽이 있으면 아무것도 안 쓰고 false)</param>
/// <param name="StalePages">판이 달라진 쪽 (초안의 쪽 번호)</param>
/// <param name="Selected">번역할 후보가 있는 쪽들 (쪽 차례)</param>
public sealed record SfxCommit(bool Ok, IReadOnlyList<int> StalePages, IReadOnlyList<SfxCommitPage> Selected);

/// <summary>번역할 쪽 하나</summary>
/// <param name="Revision">저장한 뒤의 쪽 판</param>
/// <param name="Targets">포함한 효과음 후보 (고친 상자·그린 상자는 판독 없음)</param>
/// <param name="Texts">포함한 글 상자, 없으면 null</param>
public sealed record SfxCommitPage(string OutPath, string Source, int PageIndex, string Revision, IReadOnlyList<SfxCandidate> Targets, IReadOnlyList<TextTarget>? Texts = null);

/// <summary>보낼 글 상자 하나</summary>
/// <param name="RegionId">글 기록의 후보 id (옮긴 상자·새 상자는 저장할 때 받은 id)</param>
/// <param name="Kind"><see cref="TextKind"/></param>
/// <param name="RecognizedText">읽은 글 (고친 상자·옮긴 상자·그린 상자는 null)</param>
/// <param name="Redo">끝난 글을 다시 보내는지 (앞 결과를 갈아 끼움)</param>
/// <param name="Translation">손으로 넣은 번역, 없으면 null (있으면 ChatGPT 번역을 건너뜀)</param>
public sealed record TextTarget(string RegionId, string Kind, SfxBox Box, string? RecognizedText, bool Redo, string? Translation = null);

/// <summary>[초기화]의 결과</summary>
/// <param name="Ok">되살렸는지 (판이 다른 쪽이 있으면 아무것도 안 쓰고 false)</param>
/// <param name="Count">다시 고른 후보 수 (효과음·글 — 다시 보여도 처음에 안 고르는 글은 안 셈)</param>
/// <param name="StalePages">판이 달라진 쪽 (초안의 쪽 번호)</param>
public sealed record SfxRestore(bool Ok, int Count, IReadOnlyList<int> StalePages);

/// <summary>효과음 창의 초안 — 연 때의 대기 후보로 짓고 편집은 [시작]·[검토 완료] 때 한 번에 저장함 (Carrot SoundEffectReviewModal의 draftPages + prepare)</summary>
/// <remarks>한 스레드(창)에서만 씀. 제외는 저장하지 않아 다시 열면 처음 고르기로 (효과음은 모두, 글은 제목·글 창의 제목만 — 끝난 글·거절된 글은 빼고).
/// 효과음·제목·그림 속 글을 같이 다룸 — 종류를 바꾸면 [시작] 때 두 기록 사이로 옮기고 [초기화]가 되돌림</remarks>
public sealed class SfxReviewDraft
{
    /// <summary>새 상자의 최소 변 (0~1000)</summary>
    internal const double MinNewExtent = 4;
    /// <summary>고친 상자의 최소 변 (원래 더 작았으면 그 크기)</summary>
    internal const double MinExtent = 2;
    /// <summary>효과음에서 옮긴 글 손 상자의 온 곳 머리말 (뒤에 효과음 영역 id)</summary>
    internal const string SfxOrigin = "sfx:";

    private readonly List<SfxDraftPage> _pages;
    private readonly bool _sfxKinds, _codexReady;
    private readonly string? _target;

    private SfxReviewDraft(List<SfxDraftPage> pages, bool sfxKinds, bool codexReady, string? target)
    {
        _pages = pages;
        _sfxKinds = sfxKinds;
        _codexReady = codexReady;
        _target = target;
        // 손 상자는 Review 창이면 효과음, 그 밖은 그림 속 글로 시작
        AddKind = sfxKinds ? SfxKind.Sfx : TextKind.Art;
    }

    /// <summary>초안의 쪽들 (받은 차례)</summary>
    public IReadOnlyList<SfxDraftPage> Pages => _pages;

    /// <summary>효과음 기록 되돌리기를 갈아 끼움 (시험), 없으면 파일로 되돌림</summary>
    internal Action<string, string?>? RestoreOverride { get; set; }

    /// <summary>손 상자의 처음 종류 (창의 칩이 정함) — 그 쪽에 둘 수 없는 종류면 AddBox가 안 그림</summary>
    public string AddKind { get; set; }

    /// <summary>화 전체의 지우지 않은 효과음 후보 수 (글 상자는 안 셈)</summary>
    public int CandidateCount => _pages.Sum(p => p.Boxes.Count(b => b is { Deleted: false, Kind: SfxKind.Sfx }));

    /// <summary>그 가운데 포함한 수</summary>
    public int SelectedCount => _pages.Sum(p => p.Boxes.Count(b => b is { Deleted: false, Included: true, Kind: SfxKind.Sfx }));

    /// <summary>글 상자를 둘 수 있는 쪽이 하나라도 있는지 (상자가 없어도 손으로 그릴 수 있음 — 런처의 보임)</summary>
    public bool TakesText => _pages.Any(p => p.TextReady);

    /// <summary>화 전체의 대기 글 수 — 지우지 않은 글 상자 가운데 끝나지 않았고(다른 언어로 끝난 것은 셈) 거절되지 않은 것</summary>
    public int TextCandidateCount => _pages.Sum(p => p.Boxes.Count(b => b is { Deleted: false, Refused: false } && (!b.Done || b.OtherLanguage) && b.Kind != SfxKind.Sfx));

    /// <summary>저장할 것이 있을 수 있는 쪽 수 (저장된 후보나 지우지 않은 새 상자가 있는 쪽)</summary>
    public int SendablePageCount => _pages.Count(Sendable);

    /// <summary>[초기화]가 할 일이 있는지 (되살릴 삭제·되돌릴 옮김·초안에서 지웠거나 뺀 후보 — 처음부터 안 고른 글은 안 셈)</summary>
    public bool CanReset => _pages.Any(p => p.Revivable > 0 || p.Boxes.Any(b => b.Deleted || !b.Included && FirstPick(b, _sfxKinds)));

    /// <summary>화의 쪽들로 초안을 지음 (대기 효과음은 모두 고르고, 글은 제목·글 창의 제목만 고름 — 끝난 글·거절된 글은 안 고름, 다른 언어로 끝난 글은 안 끝난 것처럼)</summary>
    /// <param name="sfxKinds">효과음 후보도 볼지 (효과음 방식이 Review), 거짓이면 제목·그림 속 글만</param>
    /// <param name="codexReady">Codex가 준비됐는지 — 글 기록이 없는 쪽도 결과 그림이 있으면 글 상자를 둠</param>
    /// <param name="target">지금 목표 언어 — 주면 다른 언어로 끝난 글을 가림, 없으면 안 봄</param>
    public static SfxReviewDraft Build(IReadOnlyList<SfxPageRef> pages, bool sfxKinds = true, bool codexReady = false, string? target = null) =>
        new([.. pages.Select(p => BuildPage(p, sfxKinds, codexReady, target))], sfxKinds, codexReady, target);

    /// <summary>다음 종류 — 효과음 → 제목 → 그림 속 글 (효과음을 안 보면 제목 ↔ 그림 속 글)</summary>
    public static string NextKind(string kind, bool sfxKinds) => kind switch
    {
        SfxKind.Sfx => TextKind.Title,
        TextKind.Title => TextKind.Art,
        _ => sfxKinds ? SfxKind.Sfx : TextKind.Title,
    };

    /// <summary>입력: 종류 / 반환: 화면 이름 (효과음, 그 밖은 글 종류의 이름)</summary>
    private static string KindName(string kind) => kind == SfxKind.Sfx ? Loc.T("효과음") : TextKind.Shown(kind);

    /// <summary>입력: 상자 / 반환: 그 상자가 쓰는 손 번역 — 효과음이면 null (글로 바꿨다 되돌린 상자의 것은 안 씀)</summary>
    private static string? Typed(SfxDraftBox b) => b.Kind == SfxKind.Sfx ? null : b.Translation;

    /// <summary>입력: 상자 / 반환: 꼬리표 글 — 종류 이름(번역을 손으로 넣은 글은 ✎)에 끝남(다른 언어·골랐으면 다시 보냄·자동 ✓·✓), 거절·되돌린 글(안 고름·다시 보냄)이나 뺌을 붙임</summary>
    public static string TagText(SfxDraftBox b)
    {
        string name = KindName(b.Kind);
        // 번역을 손으로 넣은 글은 연필 표시
        if (Typed(b) != null) name += " ✎";
        // 끝난 글은 다른 언어로 넣었는지, 골라서 다시 보내는지, 자동으로 끝냈는지
        if (b.Done) return b.OtherLanguage ? Loc.F($"{name} · 다른 언어") : b.Included ? Loc.F($"{name} · 다시 보냄") : b.Auto ? Loc.F($"{name} · 자동 ✓") : name + " · ✓";
        // 거절·되돌린 글은 자동으로 안 보냄 — 골랐으면 다시 보냄
        if (b.Refused) return b.Included ? Loc.F($"{name} · 다시 보냄") : Loc.F($"{name} · 자동 안 보냄");
        return b.Included ? name : Loc.F($"{name} · 제외");
    }

    /// <summary>입력: 상자 / 반환: 꼬리표의 툴팁 — 누르는 법, 거절·되돌린 안 끝난 글이면 자동으로 다시 안 보낸다는 한 줄을 더함</summary>
    public static string TagTip(SfxDraftBox b) =>
        b.Refused && !b.Done ? Loc.T("누르면 종류가 바뀐다냥.\n· 자동으로는 다시 안 보낸다냥 — 고르면 다시 보낸다냥") : Loc.T("누르면 종류가 바뀐다냥");

    /// <summary>입력: 상자 / 반환: 상자의 툴팁 — 읽은 글(없으면 '읽기 불확실'), 번역을 손으로 넣었으면 다음 줄에 ✎와 그 글</summary>
    public static string BoxTip(SfxDraftBox b)
    {
        string read = string.IsNullOrWhiteSpace(b.RecognizedText) ? Loc.T("읽기 불확실") : b.RecognizedText;
        return Typed(b) is { } typed ? read + "\n✎ " + typed : read;
    }

    /// <summary>그 쪽의 지우지 않은 그 종류 상자 수 (끝난 글 포함)</summary>
    /// <returns>수, 없는 쪽이면 0</returns>
    public int CountOf(int page, string kind) => page < 0 || page >= _pages.Count ? 0 : _pages[page].Boxes.Count(b => !b.Deleted && b.Kind == kind);

    /// <summary>입력: 쪽·효과음을 보는 창인지·Codex 준비·목표 언어 / 반환: 그 쪽의 초안 — 한 기록을 못 읽으면 그 종류 상자만 빼고 까닭을 알림</summary>
    private static SfxDraftPage BuildPage(SfxPageRef p, bool sfxKinds, bool codexReady, string? target)
    {
        var revision = SfxPending.Revision(p.OutPath);
        // 식자 정보와 식자 전 원고가 있어야 효과음을 얹어 다시 그릴 수 있음
        bool lettered = File.Exists(p.OutPath) && LetterSidecar.Load(p.OutPath) is { } sc && sc.BelongsTo(p.Source);
        TextSidecar? text = null;
        string? textProblem = null;
        try { text = TextSidecar.Load(p.OutPath, p.Source); }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // 글 기록을 못 읽으면 글 상자만 뺌 (효과음은 그대로, 까닭은 알림)
            textProblem = ex.Message;
        }
        // 번역본 작업이 끈 글 기록은 글을 안 받음 (창에서 보내면 다시 켜짐)
        bool textOff = text is { Off: true };
        if (textOff) text = null;
        // 글은 결과 그림에 글 기록이 있거나 Codex가 준비됐으면 얹을 수 있음 (식자 정보는 보낼 때 지음)
        bool sfxReady = sfxKinds && lettered, textReady = !textOff && textProblem == null && (lettered || (text != null || codexReady) && HasPicture(p));
        SfxSidecar? sfx = null;
        string? sfxProblem = null;
        if (sfxReady)
        {
            try { sfx = SfxSidecar.Load(p.OutPath, p.Source); }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                // 효과음 기록을 못 읽으면 효과음 상자만 뺌 (글은 그대로, 까닭은 알림)
                sfxReady = false;
                sfxProblem = ex.Message;
            }
        }
        // 두 기록 다 못 읽었으면 까닭을 다 보임
        string? problem = textProblem == null ? sfxProblem : sfxProblem == null ? textProblem : textProblem + "\n" + sfxProblem;
        if (!sfxReady && !textReady) return new SfxDraftPage(p.OutPath, p.Source, p.PageIndex, revision, false, problem, []) { BuiltRevision = revision };
        var letter = sfx != null || text != null ? SfxPending.LetterOf(p.OutPath, p.Source) : null;
        var boxes = new List<SfxDraftBox>();
        if (sfx != null)
        {
            var manual = sfx.ManualRegions.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            boxes.AddRange(SfxPending.Of(sfx, SfxPending.DialogueBoxes(letter))
                .Select(c => new SfxDraftBox(c.RegionId, c.Box, c.Box, c.Confidence, c.RecognizedText, true, false, false, manual.Contains(c.RegionId), c.UserTouched)));
        }
        if (text != null)
        {
            var manual = text.ManualRegions.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            // 숨긴 대사는 글을 안 가림, 처음 고르기는 종류·창에 따름
            boxes.AddRange(TextPending.Of(text, SfxPending.ShownDialogueBoxes(letter), target)
                .Select(c =>
                {
                    var (layer, erase) = ResultOf(text, c.RegionId);
                    return new SfxDraftBox(c.RegionId, c.Box, c.Box, 1, string.IsNullOrEmpty(c.RecognizedText) ? null : c.RecognizedText, false, false, false,
                        manual.Contains(c.RegionId), c.UserTouched, c.Kind, c.Done, c.Auto)
                    {
                        Refused = c.Refused, OtherLanguage = c.OtherLanguage, ResultLayer = layer, ResultErase = erase,
                        Translation = c.UserTranslation, StoredTranslation = c.UserTranslation,
                    };
                })
                .Select(b => b with { Included = FirstPick(b, sfxKinds) }));
        }
        return new SfxDraftPage(p.OutPath, p.Source, p.PageIndex, revision, true, problem, boxes, UndoIn(sfx, text).Count) { SfxReady = sfxReady, TextReady = textReady, BuiltRevision = revision };
    }

    /// <summary>결과 그림이 있는지 — 결과 png나 '원본 그대로' 복사본 (원고 폴더에 내보냈으면 원고 자신)</summary>
    private static bool HasPicture(SfxPageRef p) => File.Exists(p.OutPath) || File.Exists(PipelineRunner.AsIsPathFor(p.OutPath, p.Source));

    /// <summary>입력: 글 기록·후보 id / 반환: 그 후보의 끝난 결과에 그림·지운 조각이 있는지 (같은 후보가 두 번 끝났으면 뒤의 것, 안 끝났으면 둘 다 거짓)</summary>
    private static (bool Layer, bool Erase) ResultOf(TextSidecar r, string regionId)
    {
        var block = r.ResolvedRegions.LastOrDefault(d => d.RegionId == regionId)?.BlockId;
        return block == null ? (false, false) : (r.Blocks.Any(k => k.Id == block && k.Layer != null), r.ErasePatches.Any(p => p.Id == block));
    }

    /// <summary>처음 고르기 — 효과음·새 상자는 고르고, 글은 제목·글 창의 제목만 고름 (끝난 글·거절된 글은 안 고름, 다른 언어로 끝난 글은 안 끝난 것처럼)</summary>
    /// <param name="sfxKinds">효과음 창인지</param>
    private static bool FirstPick(SfxDraftBox b, bool sfxKinds) => (!b.Done || b.OtherLanguage) && !b.Refused && (b.Kind == SfxKind.Sfx || b.New || !sfxKinds && b.Kind == TextKind.Title);

    /// <summary>후보의 포함↔제외를 뒤집음</summary>
    /// <returns>뒤집었으면 true (없는 후보·지운 후보는 false)</returns>
    public bool Toggle(int page, string id) => Change(page, id, b => b.Deleted ? null : b with { Included = !b.Included });

    /// <summary>후보를 지움 (화면과 수에서 빠짐) — 끝난 글은 못 지움 (되돌릴 길이 막힘)</summary>
    /// <returns>지웠으면 true</returns>
    public bool Delete(int page, string id) => Change(page, id, b => b.Deleted || b.Done ? null : b with { Deleted = true });

    /// <summary>후보의 상자를 옮기거나 크기를 바꿈 (쪽 안으로, 최소 변 지킴)</summary>
    /// <returns>바꿨으면 true</returns>
    public bool MoveBox(int page, string id, SfxBox box) =>
        Change(page, id, b => b.Deleted ? null : b with { Box = Fit(box, Math.Min(MinExtent, b.OriginalBox.W), Math.Min(MinExtent, b.OriginalBox.H)) });

    /// <summary>후보의 종류를 바꿈 ([시작] 때 옮김) — 그 쪽에 둘 수 없는 종류는 안 받고 끝난 글은 효과음으로 못 바꿈</summary>
    public void SetKind(int page, string regionId, string kind)
    {
        if (page < 0 || page >= _pages.Count || !KindAllowed(_pages[page], kind)) return;
        Change(page, regionId, b => b.Deleted || b.Kind == kind || b.Done && kind == SfxKind.Sfx ? null : b with { Kind = kind });
    }

    /// <summary>글 상자의 번역을 손으로 넣거나 고침 ([시작] 때 저장, 빈 글이면 뺌) — 이 창에서 처음 적은 상자는 한 번 골라 줌 (그 뒤 빼면 고쳐 적어도 다시 안 고름)</summary>
    /// <returns>바꿨으면 true (없는 후보·지운 후보·효과음·같은 글은 false)</returns>
    public bool SetTranslation(int page, string id, string? text)
    {
        var next = TextUserTranslation.Clean(text);
        return Change(page, id, b => b.Deleted || b.Kind == SfxKind.Sfx || b.Translation == next ? null
            : b with { Translation = next, Included = b.Included || next != null && !b.TypedPick, TypedPick = b.TypedPick || next != null });
    }

    /// <summary>새 상자를 그림 (포함으로 시작, 종류는 <see cref="AddKind"/>)</summary>
    /// <returns>새 id, 준비 안 된 쪽·그 종류를 둘 수 없는 쪽이거나 너무 작으면 null</returns>
    public string? AddBox(int page, SfxBox box)
    {
        if (page < 0 || page >= _pages.Count || !_pages[page].Ready || box.W < MinNewExtent || box.H < MinNewExtent) return null;
        var p = _pages[page];
        if (!KindAllowed(p, AddKind)) return null;
        var id = NewManualId(x => p.Boxes.Any(b => b.RegionId == x));
        var fit = Fit(box, MinNewExtent, MinNewExtent);
        _pages[page] = p with { Boxes = [.. p.Boxes, new SfxDraftBox(id, fit, fit, 1, null, true, false, true, true, true, AddKind)] };
        return id;
    }

    /// <summary>그 쪽에 그 종류의 손 상자를 둘 수 있는지 (AddBox의 쪽 판정 — 창이 칩의 처음 종류를 쪽마다 정함)</summary>
    /// <returns>둘 수 있으면 true, 없는 쪽·준비 안 된 쪽·모르는 종류면 false</returns>
    public bool CanAdd(int page, string kind) => page >= 0 && page < _pages.Count && KindAllowed(_pages[page], kind);

    /// <summary>그 쪽에 그 종류를 둘 수 있는지 (효과음은 효과음 창의 식자된 쪽, 글은 제목·그림 속 글만)</summary>
    private static bool KindAllowed(SfxDraftPage p, string kind) =>
        kind == SfxKind.Sfx ? p.SfxReady : (kind is TextKind.Title or TextKind.Art) && p.TextReady;

    /// <summary>새 그린 영역 id (manual- + 8자) — 글 후보 id(T…·TM…)와 머리말이 달라 안 겹침</summary>
    /// <param name="taken">이미 쓰인 id인지</param>
    private static string NewManualId(Func<string, bool> taken)
    {
        string id;
        do id = "manual-" + Guid.NewGuid().ToString("N")[..8];
        while (taken(id));
        return id;
    }

    /// <summary>화 전체의 지우지 않은 후보를 모두 포함하거나 뺌 — 포함은 끝난 글을 안 고름</summary>
    public void SetAll(bool included)
    {
        for (int i = 0; i < _pages.Count; i++)
            _pages[i] = _pages[i] with { Boxes = [.. _pages[i].Boxes.Select(b => b.Deleted || included && b.Done ? b : b with { Included = included })] };
    }

    /// <summary>[번역] 전에 물을 글 — 고른 끝난 글이 이번 선택으로 앞 그림·지운 조각을 버리면 묻고, 원문 지우기 없이 처음 보내는 제목·그림 속 글이 같이 있으면 그 물음에 덧붙임 (효과음은 안 봄)</summary>
    /// <param name="image">결과 형태가 그림인지 (아니면 글꼴 글 — 앞 그림을 버림)</param>
    /// <param name="eraseSource">원문을 지울지 (아니면 앞 지운 조각을 버림)</param>
    /// <returns>물을 글 (줄마다 한 문장), 버리는 것이 없으면 null</returns>
    public string? SendQuestion(bool image, bool eraseSource)
    {
        var picked = _pages.SelectMany(p => p.Boxes).Where(b => b is { Deleted: false, Included: true } && b.Kind != SfxKind.Sfx).ToList();
        // 버리는 것이 없으면 안 물음 (처음 보내는 글만이면 따로 안 물음)
        if (!picked.Any(b => b.Done && (b.ResultLayer && !image || b.ResultErase && !eraseSource))) return null;
        // 끝난 글을 갈아 끼우며 버리는 것 — 글꼴 글이면 그림까지, 그림이면 지운 조각
        var lines = new List<string> { image ? Loc.T("앞의 지운 조각을 버리고 원문 위에 새 그림을 얹을까냥?") : Loc.T("앞의 그림·지운 조각을 버리고 글꼴 글로 바꿀까냥?") };
        // 원문 지우기 없이 처음 보내는 글이 같이 있으면 원문이 비칠 수 있다고 덧붙임
        if (!eraseSource && picked.Any(b => !b.Done)) lines.Add(Loc.T("원문 지우기가 꺼져 있어 처음 보내는 제목·글은 원문이 비칠 수 있다냥"));
        return string.Join("\n", lines);
    }

    /// <summary>[초기화] — 저장된 삭제를 되살리고 옮긴 것을 되돌려 곧바로 쓰고, 초안의 삭제·제외를 풂 (고친 상자·종류와 새 상자는 남김)</summary>
    /// <returns>결과 (판이 다른 쪽이 있으면 아무것도 안 씀)</returns>
    /// <exception cref="IOException">기록을 못 읽거나 못 씀</exception>
    public SfxRestore RestoreDismissed()
    {
        // 지은 뒤로 판이 그대로이고 되살릴 것이 없던 쪽은 기록을 다시 안 읽음 (초안이 디스크와 같음 — 원고 지문을 다시 내지 않게)
        var same = _pages.Select(p => p.Ready && p.Revivable == 0 && p.BuiltRevision == p.Revision && SfxPending.Revision(p.OutPath) == p.Revision).ToList();
        var undo = _pages.Select((p, i) => same[i] ? new Undo([], [], [], [], []) : UndoOf(p)).ToList();
        var stale = Stale(i => undo[i].Count > 0);
        if (stale.Count > 0) return new SfxRestore(false, 0, stale);
        // 다시 보인 수를 세려고 지금 보이고 고른 상자를 떠 둠 (효과음·글 모두)
        var shown = _pages.Select(p => p.Boxes.Where(b => b is { Deleted: false, Included: true }).Select(b => b.RegionId).ToHashSet(StringComparer.Ordinal)).ToList();
        int written = 0;
        try
        {
            for (int i = 0; i < _pages.Count; i++, written = i)
            {
                if (undo[i].Count == 0) continue;
                var p = _pages[i];
                var u = undo[i];
                SfxSidecar? sfx = null;
                if (u.Sfx.Count > 0 || u.SfxDrop.Count > 0)
                {
                    var record = SfxSidecar.Load(p.OutPath, p.Source)!;
                    sfx = record with
                    {
                        DismissedRegionIds = [.. record.DismissedRegionIds.Where(id => !u.Sfx.Contains(id))],
                        ManualRegions = [.. record.ManualRegions.Where(m => !u.SfxDrop.Contains(m.Id))],
                    };
                }
                TextSidecar? text = null;
                if (u.Text.Count > 0 || u.Drop.Count > 0)
                {
                    var record = TextSidecar.Load(p.OutPath, p.Source)!;
                    // 거둔 손 상자는 그 고침·삭제도 뺌, 되돌린 옮김은 기록에서 뺌
                    text = record with
                    {
                        DismissedRegionIds = [.. record.DismissedRegionIds.Where(id => !u.Text.Contains(id) && !u.Drop.Contains(id))],
                        ManualRegions = [.. record.ManualRegions.Where(m => !u.Drop.Contains(m.Id))],
                        RegionOverrides = [.. record.RegionOverrides.Where(o => !u.Drop.Contains(o.RegionId))],
                        KindOverrides = [.. record.KindOverrides.Where(k => !u.Drop.Contains(k.RegionId))],
                        UserTranslations = [.. record.UserTranslations.Where(t => !u.Drop.Contains(t.RegionId))],
                        SfxMoves = [.. record.SfxMoves.Where(m => !u.MoveDrop.Contains(m.RegionId))],
                    };
                }
                WriteBoth(p, sfx, text);
            }
        }
        catch
        {
            // 중간에 못 쓰면 이미 쓴 쪽만 새 판으로 맞추고 던짐 (다음 [번역]이 그 쪽을 '바뀌었다'로 거절하지 않게)
            Rebuild(written, same);
            throw;
        }
        Rebuild(_pages.Count, same);
        int count = Enumerable.Range(0, _pages.Count).Sum(i => _pages[i].Boxes.Count(b => b is { Deleted: false, Included: true } && !shown[i].Contains(b.RegionId)));
        return new SfxRestore(true, count, []);
    }

    /// <summary>앞의 count쪽을 처음 고르기로 — 디스크와 같은 쪽은 초안에서, 나머지는 디스크에서 다시 지어 옛 편집을 얹음</summary>
    /// <param name="same">쪽마다 지은 뒤로 디스크가 그대로인지</param>
    private void Rebuild(int count, IReadOnlyList<bool> same)
    {
        for (int i = 0; i < count; i++) _pages[i] = same[i] ? Reset(_pages[i]) : Refreshed(_pages[i], reset: true);
    }

    /// <summary>디스크와 같은 쪽을 처음 고르기로 되돌림 — 지운 것도 풂 (다시 지은 것과 같은 결과 — 쪽이 그대로라 그린 상자의 종류도 그대로 둘 수 있음)</summary>
    private SfxDraftPage Reset(SfxDraftPage p) => p with { Boxes = [.. p.Boxes.Select(b => b with { Included = FirstPick(b, _sfxKinds), Deleted = false })] };

    /// <summary>한 쪽을 디스크에서 다시 지음 (되돌린 뒤) — 그 쪽의 저장 안 한 편집은 얹고 다른 쪽은 그대로</summary>
    /// <returns>지었으면 true, 없는 쪽이면 false</returns>
    public bool RebuildPage(int page)
    {
        if (page < 0 || page >= _pages.Count) return false;
        _pages[page] = Refreshed(_pages[page], reset: false);
        return true;
    }

    /// <summary>쪽을 디스크에서 다시 지어 옛 초안의 편집을 얹음</summary>
    /// <param name="reset">[초기화]면 처음 고르기로 (삭제 아님, 끝난 글·거절된 글은 안 고름)</param>
    private SfxDraftPage Refreshed(SfxDraftPage old, bool reset)
    {
        var fresh = BuildPage(new SfxPageRef(old.OutPath, old.Source, old.PageIndex), _sfxKinds, _codexReady, _target);
        var kept = old.Boxes.Where(b => !b.New).ToDictionary(b => b.RegionId, StringComparer.Ordinal);
        // 이 창에서 그린 상자는 그 종류를 아직 둘 수 있을 때만 붙임
        var boxes = fresh.Boxes.Select(b => kept.TryGetValue(b.RegionId, out var o) ? Carried(fresh, b, o) : b).Concat(old.Boxes.Where(b => b.New && KindAllowed(fresh, b.Kind)));
        if (reset) boxes = boxes.Select(b => b with { Included = FirstPick(b, _sfxKinds), Deleted = false });
        return fresh with { Boxes = [.. boxes] };
    }

    /// <summary>새로 지은 후보에 옛 편집을 얹음 — 종류 바꿈은 둘 수 있을 때만, 포함·삭제는 끝남·다른 언어 표시가 그대로일 때만, 저장 안 한 손 번역과 한 번 골라 준 표시는 늘</summary>
    private static SfxDraftBox Carried(SfxDraftPage page, SfxDraftBox fresh, SfxDraftBox old)
    {
        // 끝난 글은 효과음으로 못 바꿈
        bool kind = old.Kind != old.StoredKind && KindAllowed(page, old.Kind) && !(fresh.Done && old.Kind == SfxKind.Sfx);
        var b = fresh with { Box = old.Box, Kind = kind ? old.Kind : fresh.Kind, TypedPick = old.TypedPick };
        // 저장 안 한 손 번역은 얹음
        if (old.Translation != old.StoredTranslation) b = b with { Translation = old.Translation };
        return old.Done != fresh.Done || old.OtherLanguage != fresh.OtherLanguage ? b : b with { Included = old.Included, Deleted = old.Deleted };
    }

    /// <summary>[시작]·[검토 완료] — 편집을 쪽마다 저장하고 보낼 후보를 돌려줌 (효과음은 Targets, 글은 Texts)</summary>
    /// <returns>결과 (판이 다른 쪽이 있으면 아무것도 안 씀)</returns>
    /// <exception cref="IOException">기록을 못 읽거나 못 씀</exception>
    public SfxCommit Commit()
    {
        var stale = Stale(i => Sendable(_pages[i]));
        if (stale.Count > 0) return new SfxCommit(false, stale, []);
        var selected = new List<SfxCommitPage>();
        var now = DateTime.UtcNow;
        for (int i = 0; i < _pages.Count; i++)
        {
            var p = _pages[i];
            if (!Sendable(p)) continue;
            var renamed = Save(p, now);
            // 저장한 상자·종류가 다음 저장의 기준, 버린 새 상자는 초안에서도 뺌
            var boxes = p.Boxes.Where(b => !(b.New && b.Deleted)).Select(b => Stored(b, renamed)).ToList();
            var revision = SfxPending.Revision(p.OutPath);
            _pages[i] = p with { Revision = revision, Boxes = boxes };
            var picked = boxes.Where(b => b is { Deleted: false, Included: true }).ToList();
            var targets = picked.Where(b => b.Kind == SfxKind.Sfx).Select(b => new SfxCandidate(b.RegionId, b.Box, b.Confidence, b.Touched ? null : b.RecognizedText, b.Touched)).ToList();
            var texts = picked.Where(b => b.Kind != SfxKind.Sfx).Select(b => new TextTarget(b.RegionId, b.Kind, b.Box, b.RecognizedText, b.Done, b.Translation)).ToList();
            if (targets.Count > 0 || texts.Count > 0) selected.Add(new SfxCommitPage(p.OutPath, p.Source, p.PageIndex, revision, targets, texts.Count > 0 ? texts : null));
        }
        return new SfxCommit(true, [], selected);
    }

    /// <summary>한 쪽의 편집을 두 기록에 씀 (바뀐 기록만)</summary>
    /// <returns>새 기록 id를 받은 상자 (초안 id → 기록 id): 다른 기록으로 옮긴 상자·새 글 상자</returns>
    /// <exception cref="IOException">기록을 못 읽거나 못 씀</exception>
    private Dictionary<string, string> Save(SfxDraftPage p, DateTime now)
    {
        // 그 기록에 닿는 상자가 있을 때만 읽음
        var sfx = p.Boxes.Any(b => b.Kind == SfxKind.Sfx || !b.New && b.StoredKind == SfxKind.Sfx)
            ? SfxSidecar.Load(p.OutPath, p.Source) ?? SfxSidecar.Undetected(p.Source) : null;
        var text = p.Boxes.Any(b => b.Kind != SfxKind.Sfx || !b.New && b.StoredKind != SfxKind.Sfx)
            ? TextSidecar.Load(p.OutPath, p.Source) ?? TextSidecar.For(p.Source) : null;
        var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var b in p.Boxes.Where(b => !b.Deleted))
        {
            bool crossed = !b.New && b.Kind != b.StoredKind && (b.Kind == SfxKind.Sfx || b.StoredKind == SfxKind.Sfx);
            // 옮겨 온 효과음은 새 그린 영역 id, 새 글 상자·옮겨 온 글은 다음 손 상자 id
            if (crossed && b.Kind == SfxKind.Sfx)
                renamed[b.RegionId] = NewManualId(id => p.Boxes.Any(x => x.RegionId == id) || renamed.ContainsValue(id) || sfx!.Regions.Any(g => g.Id == id) || sfx!.ManualRegions.Any(m => m.Id == id));
            else if (b.Kind != SfxKind.Sfx && (b.New || crossed))
                renamed[b.RegionId] = TextSidecar.NextId(TextSidecar.ManualIdHead, UsedIds(text!).Concat(renamed.Values));
        }
        var sfxNext = sfx == null ? null : Saved(sfx, p, renamed, now);
        var textNext = text == null ? null : Saved(text, p, renamed, now);
        WriteBoth(p, sfxNext != null && !Same(sfxNext, sfx!) ? sfxNext : null, textNext != null && !Same(textNext, text!) ? textNext : null);
        return renamed;
    }

    /// <summary>글 기록이 가리키는 id 모두 (새 손 상자 id가 지운 것·끝난 것의 id와 안 겹치게)</summary>
    private static IEnumerable<string> UsedIds(TextSidecar r) =>
        r.Regions.Select(g => g.Id).Concat(r.ManualRegions.Select(m => m.Id)).Concat(r.RegionOverrides.Select(o => o.RegionId)).Concat(r.KindOverrides.Select(k => k.RegionId))
            .Concat(r.DismissedRegionIds).Concat(r.ResolvedRegions.Select(d => d.RegionId)).Concat(r.Blocks.Select(b => b.RegionId))
            .Concat(r.UserTranslations.Select(u => u.RegionId));

    /// <summary>저장한 뒤의 초안 상자 — 저장한 것이 다음 저장의 기준, 옮긴 상자·새 글 상자는 받은 id로</summary>
    private static SfxDraftBox Stored(SfxDraftBox b, IReadOnlyDictionary<string, string> renamed)
    {
        if (renamed.TryGetValue(b.RegionId, out var id))
        {
            // 효과음이 된 상자는 손 번역을 안 남김
            var moved = Typed(b);
            return b with
            {
                RegionId = id, OriginalBox = b.Box, Confidence = 1, RecognizedText = null, New = false, Manual = true, Touched = true, Done = false, Auto = false, StoredKind = b.Kind,
                Translation = moved, StoredTranslation = moved,
            };
        }
        // 지운 후보의 종류·손 번역 바꿈은 버림
        var kind = b.Deleted ? b.StoredKind : b.Kind;
        var typed = kind == SfxKind.Sfx ? null : b.Deleted ? b.StoredTranslation : b.Translation;
        return b with
        {
            OriginalBox = b.Box, New = false, Touched = b.Touched || b.Edited, RecognizedText = b.Edited ? null : b.RecognizedText, Kind = kind, StoredKind = kind,
            Translation = typed, StoredTranslation = typed,
        };
    }

    /// <summary>초안의 편집을 효과음 기록에 얹음</summary>
    /// <remarks>고친 감지 영역은 고친 상자로, 고친·새 손 상자와 글에서 온 상자는 그린 영역으로, 지운·글로 옮긴 후보는 삭제로</remarks>
    private static SfxSidecar Saved(SfxSidecar record, SfxDraftPage p, IReadOnlyDictionary<string, string> renamed, DateTime now)
    {
        var overrides = record.RegionOverrides.ToList();
        var manual = record.ManualRegions.ToList();
        var dismissed = record.DismissedRegionIds.ToList();
        foreach (var b in p.Boxes)
        {
            if (b.New)
            {
                // 뺀 새 상자도 그린 영역으로 남김, 지운 새 상자는 버림
                if (!b.Deleted && b.Kind == SfxKind.Sfx) manual.Add(new SfxManualRegion(b.RegionId, b.Box, now));
                continue;
            }
            if (b.StoredKind != SfxKind.Sfx)
            {
                // 글에서 옮겨 온 상자는 그린 영역으로
                if (!b.Deleted && b.Kind == SfxKind.Sfx) manual.Add(new SfxManualRegion(renamed[b.RegionId], b.Box, now));
                continue;
            }
            // 글로 옮겨 간 후보는 지운 것과 같음
            bool moved = b.Kind != SfxKind.Sfx;
            if ((b.Deleted || moved) && !dismissed.Contains(b.RegionId, StringComparer.Ordinal)) dismissed.Add(b.RegionId);
            if (!b.Edited || moved) continue;
            if (b.Manual)
            {
                int at = manual.FindIndex(m => m.Id == b.RegionId);
                if (at >= 0) manual[at] = manual[at] with { Box = b.Box };
            }
            else
            {
                overrides.RemoveAll(o => o.RegionId == b.RegionId);
                overrides.Add(new SfxRegionOverride(b.RegionId, b.Box, now));
            }
        }
        return record with { RegionOverrides = overrides, ManualRegions = manual, DismissedRegionIds = dismissed };
    }

    /// <summary>초안의 편집을 글 기록에 얹음</summary>
    /// <remarks>찾은 후보는 고친 상자로, 손 상자는 그 상자를 바로 고침 (자동 고르기가 저장된 상자를 봄).
    /// 지운·효과음으로 옮긴 후보는 삭제로 (옮긴 것은 그 자리도 적음), 제목 ↔ 그림 속 글은 종류 고침.
    /// 새 상자·효과음에서 온 상자는 손 상자로</remarks>
    private static TextSidecar Saved(TextSidecar record, SfxDraftPage p, IReadOnlyDictionary<string, string> renamed, DateTime now)
    {
        var overrides = record.RegionOverrides.ToList();
        var manual = record.ManualRegions.ToList();
        var kinds = record.KindOverrides.ToList();
        var dismissed = record.DismissedRegionIds.ToList();
        var moves = record.SfxMoves.ToList();
        var typed = record.UserTranslations.ToList();
        foreach (var b in p.Boxes)
        {
            if (b.New || b.StoredKind == SfxKind.Sfx)
            {
                // 새 상자·효과음에서 온 상자는 손 상자로 (지운 것은 버림, 온 곳은 [초기화]가 봄) — 손 번역은 받은 id로
                if (!b.Deleted && b.Kind != SfxKind.Sfx)
                {
                    manual.Add(new TextRegion(renamed[b.RegionId], b.Kind, b.Box, Origin: b.New ? "" : SfxOrigin + b.RegionId));
                    if (b.Translation != null) typed.Add(new TextUserTranslation(renamed[b.RegionId], b.Translation, now));
                }
                continue;
            }
            // 효과음으로 옮긴 후보는 삭제 + 옮긴 자리 기록 ([초기화]가 되돌림)
            bool moved = b.Kind == SfxKind.Sfx;
            if ((b.Deleted || moved) && !dismissed.Contains(b.RegionId, StringComparer.Ordinal)) dismissed.Add(b.RegionId);
            if (moved)
            {
                if (!b.Deleted) moves.Add(new TextSfxMove(b.RegionId, renamed[b.RegionId]));
                continue;
            }
            // 제목 ↔ 그림 속 글은 그 후보의 앞 고침을 갈아 끼움
            if (!b.Deleted && b.Kind != b.StoredKind)
            {
                kinds.RemoveAll(k => k.RegionId == b.RegionId);
                kinds.Add(new TextKindOverride(b.RegionId, b.Kind, now));
            }
            // 고친 손 번역도 갈아 끼움 (비웠으면 뺌, 지운 후보의 것은 그대로 둠)
            if (!b.Deleted && b.Translation != b.StoredTranslation)
            {
                typed.RemoveAll(u => u.RegionId == b.RegionId);
                if (b.Translation != null) typed.Add(new TextUserTranslation(b.RegionId, b.Translation, now));
            }
            if (!b.Edited) continue;
            if (b.Manual)
            {
                int at = manual.FindIndex(m => m.Id == b.RegionId);
                if (at >= 0) manual[at] = manual[at] with { Box = b.Box };
            }
            else
            {
                overrides.RemoveAll(o => o.RegionId == b.RegionId);
                overrides.Add(new SfxRegionOverride(b.RegionId, b.Box, now));
            }
        }
        return record with { RegionOverrides = overrides, ManualRegions = manual, KindOverrides = kinds, DismissedRegionIds = dismissed, SfxMoves = moves, UserTranslations = typed };
    }

    /// <summary>결정 칸 셋이 같은지 (같으면 다시 안 씀)</summary>
    private static bool Same(SfxSidecar a, SfxSidecar b) =>
        a.RegionOverrides.SequenceEqual(b.RegionOverrides) && a.ManualRegions.SequenceEqual(b.ManualRegions) && a.DismissedRegionIds.SequenceEqual(b.DismissedRegionIds);

    /// <summary>결정 칸 다섯이 같은지 (같으면 다시 안 씀 — 효과음으로 옮김은 늘 삭제와 같이 생김)</summary>
    private static bool Same(TextSidecar a, TextSidecar b) =>
        a.RegionOverrides.SequenceEqual(b.RegionOverrides) && a.ManualRegions.SequenceEqual(b.ManualRegions)
        && a.KindOverrides.SequenceEqual(b.KindOverrides) && a.DismissedRegionIds.SequenceEqual(b.DismissedRegionIds)
        && a.UserTranslations.SequenceEqual(b.UserTranslations);

    /// <summary>두 기록을 씀 — 효과음 기록을 먼저 쓰고 글 기록을 못 쓰면 효과음 기록을 전으로 되돌림</summary>
    /// <param name="sfx">쓸 효과음 기록, 안 쓰면 null</param>
    /// <param name="text">쓸 글 기록, 안 쓰면 null</param>
    /// <exception cref="IOException">못 씀 (되돌리기도 못 했으면 그 까닭도)</exception>
    private void WriteBoth(SfxDraftPage p, SfxSidecar? sfx, TextSidecar? text)
    {
        var json = SfxSidecar.JsonPathFor(p.OutPath);
        // 글 기록도 쓸 때만 되돌릴 글을 떠 둠 (없던 기록이면 null)
        string? before = sfx != null && text != null && File.Exists(json) ? File.ReadAllText(json) : null;
        if (sfx != null) SfxSidecar.Write(p.OutPath, sfx);
        if (text == null) return;
        try { TextSidecar.Write(p.OutPath, text); }
        catch (Exception failed) when (sfx != null)
        {
            try { (RestoreOverride ?? PutBack)(json, before); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 되돌리지도 못하면 알림 (효과음 기록만 새것으로 남음)
                throw new IOException(Loc.F($"{Path.GetFileName(p.Source)}: 제목·글 기록을 못 써 효과음 기록을 전으로 되돌리려 했지만 못 했다냥 — 창을 다시 열어 그 쪽을 확인해 줘냥: {ex.Message}"), failed);
            }
            throw;
        }
    }

    /// <summary>파일을 전 글로 되돌림 (임시 파일 뒤 바꿔치기, 전에 없었으면 지움)</summary>
    /// <exception cref="IOException">못 되돌림</exception>
    internal static void PutBack(string path, string? before)
    {
        if (before == null) File.Delete(path);
        else ImgIo.WriteAllTextAtomic(path, before);
    }

    /// <summary>저장된 후보나 지우지 않은 새 상자가 있는 쪽인지</summary>
    private static bool Sendable(SfxDraftPage p) => p.Boxes.Any(b => !b.New || !b.Deleted);

    /// <summary>[초기화]가 한 쪽에서 할 일</summary>
    /// <param name="Sfx">되살릴 효과음 삭제</param>
    /// <param name="Text">되살릴 글 삭제</param>
    /// <param name="Drop">거둘 글 손 상자 (효과음에서 옮겨 와 그 효과음이 되살아나는 것)</param>
    /// <param name="SfxDrop">거둘 효과음 그린 영역 (글에서 옮겨 와 그 글이 되살아나는 것)</param>
    /// <param name="MoveDrop">기록에서 뺄 '효과음으로 옮김' (되돌린 글 후보 id)</param>
    private sealed record Undo(HashSet<string> Sfx, HashSet<string> Text, HashSet<string> Drop, HashSet<string> SfxDrop, HashSet<string> MoveDrop)
    {
        /// <summary>되살릴 수 (0이면 할 일이 없음 — 거둘 것은 늘 되살릴 것과 같이 생김)</summary>
        public int Count => Sfx.Count + Text.Count;
    }

    /// <summary>한 쪽에서 [초기화]가 할 일 (기록을 새로 읽음)</summary>
    private static Undo UndoOf(SfxDraftPage p)
    {
        if (!p.Ready) return new([], [], [], [], []);
        // 못 읽는 기록은 던짐 — 아무 쪽도 쓰기 전에 멈춤 (몇 쪽만 되살린 채 끝나지 않게)
        return UndoIn(p.SfxReady ? SfxSidecar.Load(p.OutPath, p.Source) : null, p.TextReady ? TextSidecar.Load(p.OutPath, p.Source) : null);
    }

    /// <summary>두 기록에서 [초기화]가 할 일 — 되살릴 삭제와 거둘 옮김</summary>
    /// <remarks>끝난 것에 닿는 옮김은 사슬째 두고 끝난 글과 겹치는 효과음은 안 되살림 (그림이 두 번 얹히지 않게)</remarks>
    private static Undo UndoIn(SfxSidecar? sfx, TextSidecar? text)
    {
        var sfxIds = RevivableIn(sfx);
        if (text == null) return new(sfxIds, [], [], [], []);
        // 끝난 글과 겹치는 효과음 삭제는 둠 (글을 보낼 때 뺀 것)
        if (sfx != null && text.Blocks.Count > 0)
        {
            var boxes = new Dictionary<string, SfxBox>(StringComparer.Ordinal);
            foreach (var c in SfxPending.Effective(sfx)) boxes[c.RegionId] = c.Box;
            // 그린 글자의 상자와 보낸 상자 둘 다 봄 (그린 글자는 보낸 상자보다 작게 놓일 수 있음)
            sfxIds.RemoveWhere(id => boxes.TryGetValue(id, out var box)
                && text.Blocks.Any(k => SfxPending.Hides(box, k.Box) || k.SourceBox is { } sent && SfxPending.Hides(box, sent)));
        }
        var done = text.ResolvedRegions.Select(d => d.RegionId).ToHashSet(StringComparer.Ordinal);
        var moved = text.ManualRegions.Where(m => m.Origin.StartsWith(SfxOrigin, StringComparison.Ordinal)).Select(m => (m.Id, From: m.Origin[SfxOrigin.Length..])).ToList();
        HashSet<string> sfxDone = sfx == null ? [] : sfx.ResolvedRegions.Select(d => d.RegionId).ToHashSet(StringComparer.Ordinal);
        // 못 되돌리는 옮김을 사슬 따라 모음: 끝났거나 다음 옮김이 남는 글, 그린 영역이 끝났거나 남는 글의 온 곳인 옮김
        // 효과음 기록을 안 읽었으면 글 → 효과음 옮김은 다 둠
        var stuck = moved.Where(m => done.Contains(m.Id)).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var kept = text.SfxMoves.Where(l => sfx == null || sfxDone.Contains(l.SfxRegionId)).ToHashSet();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var l in text.SfxMoves)
                if (!kept.Contains(l) && moved.Any(m => m.From == l.SfxRegionId && stuck.Contains(m.Id))) grew |= kept.Add(l);
            foreach (var m in moved)
                if (!stuck.Contains(m.Id) && kept.Any(l => l.RegionId == m.Id)) grew |= stuck.Add(m.Id);
        }
        // 남는 글의 온 곳은 안 되살림 (그래서 그 글도 안 거둠)
        sfxIds.ExceptWith(moved.Where(m => stuck.Contains(m.Id)).Select(m => m.From));
        var drop = moved.Where(m => sfxIds.Contains(m.From)).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var undone = text.SfxMoves.Where(l => !kept.Contains(l)).ToList();
        var stay = kept.Select(l => l.RegionId).ToHashSet(StringComparer.Ordinal);
        var known = text.Regions.Select(g => g.Id).Concat(text.ManualRegions.Select(m => m.Id)).ToHashSet(StringComparer.Ordinal);
        var textIds = text.DismissedRegionIds.Where(id => known.Contains(id) && !stay.Contains(id)).ToHashSet(StringComparer.Ordinal);
        return new(sfxIds, textIds, drop, undone.Select(l => l.SfxRegionId).ToHashSet(StringComparer.Ordinal), undone.Select(l => l.RegionId).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>기록의 삭제 가운데 되살릴 수 있는 id</summary>
    private static HashSet<string> RevivableIn(SfxSidecar? record)
    {
        if (record == null || record.DismissedRegionIds.Count == 0) return [];
        var known = record.Regions.Select(g => g.Id).Concat(record.ManualRegions.Select(m => m.Id)).ToHashSet(StringComparer.Ordinal);
        var resolved = record.ResolvedRegions.Select(d => d.RegionId).ToHashSet(StringComparer.Ordinal);
        return [.. record.DismissedRegionIds.Where(id => known.Contains(id) && !resolved.Contains(id))];
    }

    /// <summary>고른 쪽 가운데 판이 달라진 쪽 번호</summary>
    private List<int> Stale(Func<int, bool> pick) =>
        [.. Enumerable.Range(0, _pages.Count).Where(i => pick(i) && SfxPending.Revision(_pages[i].OutPath) != _pages[i].Revision)];

    /// <summary>후보 하나를 바꿈</summary>
    /// <param name="edit">새 값, 못 바꾸면 null</param>
    private bool Change(int page, string id, Func<SfxDraftBox, SfxDraftBox?> edit)
    {
        if (page < 0 || page >= _pages.Count) return false;
        var boxes = _pages[page].Boxes.ToList();
        int at = boxes.FindIndex(b => b.RegionId == id);
        if (at < 0 || edit(boxes[at]) is not { } next) return false;
        boxes[at] = next;
        _pages[page] = _pages[page] with { Boxes = boxes };
        return true;
    }

    /// <summary>상자를 쪽 안으로 맞춤 (변은 최소~1000, 자리는 0~남은 칸)</summary>
    private static SfxBox Fit(SfxBox b, double minW, double minH)
    {
        double w = Clamp(b.W, minW, 1000), h = Clamp(b.H, minH, 1000);
        return new SfxBox(Clamp(b.X, 0, 1000 - w), Clamp(b.Y, 0, 1000 - h), w, h);
    }

    private static double Clamp(double v, double min, double max) => !double.IsFinite(v) ? min : Math.Min(max, Math.Max(min, v));
}
