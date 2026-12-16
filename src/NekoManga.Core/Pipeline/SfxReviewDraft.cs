namespace NekoManga.Core.Pipeline;

/// <summary>효과음 창에 올릴 쪽 하나</summary>
/// <param name="OutPath">결과 파일 경로</param>
/// <param name="Source">원고 경로</param>
/// <param name="PageIndex">화 안의 차례 (0부터)</param>
public sealed record SfxPageRef(string OutPath, string Source, int PageIndex);

/// <summary>초안의 후보 상자 하나</summary>
/// <param name="OriginalBox">창을 연 때의 상자</param>
/// <param name="Included">이번 번역에 넣을지 (저장 안 함)</param>
/// <param name="Deleted">지웠는지 ([시작] 때 삭제로 저장, 새 상자면 버림)</param>
/// <param name="New">이 창에서 그린 상자</param>
/// <param name="Manual">그린 영역 (저장된 것 포함)</param>
/// <param name="Touched">사용자가 그렸거나 상자를 고쳐 저장한 후보 (판독 없음)</param>
public sealed record SfxDraftBox(string RegionId, SfxBox Box, SfxBox OriginalBox, double Confidence, string? RecognizedText,
    bool Included, bool Deleted, bool New, bool Manual, bool Touched = false)
{
    /// <summary>저장된 후보의 상자를 고쳤는지</summary>
    public bool Edited => !New && Box != OriginalBox;
}

/// <summary>초안의 쪽 하나</summary>
/// <param name="Revision">창을 연 때(또는 마지막 저장 뒤)의 쪽 판</param>
/// <param name="Ready">결과물·식자 정보·식자 전 원고가 있어 효과음을 얹을 수 있는 쪽</param>
/// <param name="Problem">기록을 못 읽은 까닭, 없으면 null</param>
/// <param name="Revivable">저장된 삭제 가운데 [초기화]로 되살릴 수 있는 수 (지은 때의 값)</param>
public sealed record SfxDraftPage(string OutPath, string Source, int PageIndex, string Revision, bool Ready, string? Problem, IReadOnlyList<SfxDraftBox> Boxes,
    int Revivable = 0);

/// <summary>[시작]·[검토 완료]의 결과</summary>
/// <param name="Ok">저장했는지 (판이 다른 쪽이 있으면 아무것도 안 쓰고 false)</param>
/// <param name="StalePages">판이 달라진 쪽 (초안의 쪽 번호)</param>
/// <param name="Selected">번역할 후보가 있는 쪽들 (쪽 차례)</param>
public sealed record SfxCommit(bool Ok, IReadOnlyList<int> StalePages, IReadOnlyList<SfxCommitPage> Selected);

/// <summary>번역할 쪽 하나</summary>
/// <param name="Revision">저장한 뒤의 쪽 판</param>
/// <param name="Targets">포함한 후보 (고친 상자·그린 상자는 판독 없음)</param>
public sealed record SfxCommitPage(string OutPath, string Source, int PageIndex, string Revision, IReadOnlyList<SfxCandidate> Targets);

/// <summary>[초기화]의 결과</summary>
/// <param name="Ok">되살렸는지 (판이 다른 쪽이 있으면 아무것도 안 쓰고 false)</param>
/// <param name="Count">다시 보이게 된 후보 수</param>
/// <param name="StalePages">판이 달라진 쪽 (초안의 쪽 번호)</param>
public sealed record SfxRestore(bool Ok, int Count, IReadOnlyList<int> StalePages);

/// <summary>효과음 창의 초안 — 연 때의 대기 후보로 짓고 편집은 [시작]·[검토 완료] 때 한 번에 저장함 (Carrot SoundEffectReviewModal의 draftPages + prepare)</summary>
/// <remarks>한 스레드(창)에서만 씀. 제외는 저장하지 않아 다시 열면 모두 포함</remarks>
public sealed class SfxReviewDraft
{
    /// <summary>새 상자의 최소 변 (0~1000)</summary>
    internal const double MinNewExtent = 4;
    /// <summary>고친 상자의 최소 변 (원래 더 작았으면 그 크기)</summary>
    internal const double MinExtent = 2;

    private readonly List<SfxDraftPage> _pages;

    private SfxReviewDraft(List<SfxDraftPage> pages) => _pages = pages;

    /// <summary>초안의 쪽들 (받은 차례)</summary>
    public IReadOnlyList<SfxDraftPage> Pages => _pages;

    /// <summary>화 전체의 지우지 않은 후보 수</summary>
    public int CandidateCount => _pages.Sum(p => p.Boxes.Count(b => !b.Deleted));

    /// <summary>그 가운데 포함한 수</summary>
    public int SelectedCount => _pages.Sum(p => p.Boxes.Count(b => b is { Deleted: false, Included: true }));

    /// <summary>저장할 것이 있을 수 있는 쪽 수 (저장된 후보나 지우지 않은 새 상자가 있는 쪽)</summary>
    public int SendablePageCount => _pages.Count(Sendable);

    /// <summary>[초기화]가 할 일이 있는지 (초안에 지웠거나 뺀 후보, 또는 저장된 삭제 가운데 되살릴 수 있는 것)</summary>
    public bool CanReset => _pages.Any(p => p.Revivable > 0 || p.Boxes.Any(b => b.Deleted || !b.Included));

    /// <summary>화의 쪽들로 초안을 지음 (대기 후보는 모두 포함)</summary>
    public static SfxReviewDraft Build(IReadOnlyList<SfxPageRef> pages) => new([.. pages.Select(BuildPage)]);

    private static SfxDraftPage BuildPage(SfxPageRef p)
    {
        var revision = SfxPending.Revision(p.OutPath);
        // 식자 정보와 식자 전 원고가 있어야 효과음을 얹어 다시 그릴 수 있음
        bool ready = File.Exists(p.OutPath) && LetterSidecar.Load(p.OutPath) is { } sc && sc.BelongsTo(p.Source);
        if (!ready) return new SfxDraftPage(p.OutPath, p.Source, p.PageIndex, revision, false, null, []);
        try
        {
            var record = SfxSidecar.Load(p.OutPath, p.Source);
            var manual = record?.ManualRegions.Select(m => m.Id).ToHashSet(StringComparer.Ordinal) ?? [];
            List<SfxDraftBox> boxes = record == null ? [] :
                [.. SfxPending.Of(record, SfxPending.DialogueBoxes(SfxPending.LetterOf(p.OutPath, p.Source)))
                    .Select(c => new SfxDraftBox(c.RegionId, c.Box, c.Box, c.Confidence, c.RecognizedText, true, false, false, manual.Contains(c.RegionId), c.UserTouched))];
            return new SfxDraftPage(p.OutPath, p.Source, p.PageIndex, revision, true, null, boxes, RevivableIn(record).Count);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            // 기록을 못 읽은 쪽은 까닭만 들고 비움
            return new SfxDraftPage(p.OutPath, p.Source, p.PageIndex, revision, false, ex.Message, []);
        }
    }

    /// <summary>후보의 포함↔제외를 뒤집음</summary>
    /// <returns>뒤집었으면 true (없는 후보·지운 후보는 false)</returns>
    public bool Toggle(int page, string id) => Change(page, id, b => b.Deleted ? null : b with { Included = !b.Included });

    /// <summary>후보를 지움 (화면과 수에서 빠짐)</summary>
    /// <returns>지웠으면 true</returns>
    public bool Delete(int page, string id) => Change(page, id, b => b.Deleted ? null : b with { Deleted = true });

    /// <summary>후보의 상자를 옮기거나 크기를 바꿈 (쪽 안으로, 최소 변 지킴)</summary>
    /// <returns>바꿨으면 true</returns>
    public bool MoveBox(int page, string id, SfxBox box) =>
        Change(page, id, b => b.Deleted ? null : b with { Box = Fit(box, Math.Min(MinExtent, b.OriginalBox.W), Math.Min(MinExtent, b.OriginalBox.H)) });

    /// <summary>새 상자를 그림 (포함으로 시작)</summary>
    /// <returns>새 id, 준비 안 된 쪽이거나 너무 작으면 null</returns>
    public string? AddBox(int page, SfxBox box)
    {
        if (page < 0 || page >= _pages.Count || !_pages[page].Ready || box.W < MinNewExtent || box.H < MinNewExtent) return null;
        var p = _pages[page];
        string id;
        do id = "manual-" + Guid.NewGuid().ToString("N")[..8];
        while (p.Boxes.Any(b => b.RegionId == id));
        var fit = Fit(box, MinNewExtent, MinNewExtent);
        _pages[page] = p with { Boxes = [.. p.Boxes, new SfxDraftBox(id, fit, fit, 1, null, true, false, true, true, true)] };
        return id;
    }

    /// <summary>화 전체의 지우지 않은 후보를 모두 포함하거나 뺌</summary>
    public void SetAll(bool included)
    {
        for (int i = 0; i < _pages.Count; i++)
            _pages[i] = _pages[i] with { Boxes = [.. _pages[i].Boxes.Select(b => b.Deleted ? b : b with { Included = included })] };
    }

    /// <summary>[초기화] — 저장된 삭제를 되살려 곧바로 쓰고, 초안의 삭제·제외를 풂 (고친 상자와 새 상자는 남김)</summary>
    /// <returns>결과 (판이 다른 쪽이 있으면 아무것도 안 씀)</returns>
    /// <exception cref="IOException">기록을 못 읽거나 못 씀</exception>
    public SfxRestore RestoreDismissed()
    {
        var revive = _pages.Select(Revivable).ToList();
        var stale = Stale(i => revive[i].Count > 0);
        if (stale.Count > 0) return new SfxRestore(false, 0, stale);
        int before = SelectedCount, written = 0;
        try
        {
            for (int i = 0; i < _pages.Count; i++, written = i)
            {
                if (revive[i].Count == 0) continue;
                var p = _pages[i];
                var record = SfxSidecar.Load(p.OutPath, p.Source)!;
                SfxSidecar.Write(p.OutPath, record with { DismissedRegionIds = [.. record.DismissedRegionIds.Where(id => !revive[i].Contains(id))] });
            }
        }
        catch
        {
            // 중간에 못 쓰면 이미 쓴 쪽만 새 판으로 맞추고 던짐 (다음 [번역]이 그 쪽을 '바뀌었다'로 거절하지 않게)
            Rebuild(written);
            throw;
        }
        Rebuild(_pages.Count);
        return new SfxRestore(true, Math.Max(0, CandidateCount - before), []);
    }

    /// <summary>앞의 count쪽을 디스크에서 다시 지어 옛 초안의 고친 상자·새 상자를 얹음 (모두 포함·삭제 아님으로)</summary>
    private void Rebuild(int count)
    {
        for (int i = 0; i < count; i++)
        {
            var old = _pages[i];
            var fresh = BuildPage(new SfxPageRef(old.OutPath, old.Source, old.PageIndex));
            var kept = old.Boxes.Where(b => !b.New).ToDictionary(b => b.RegionId, StringComparer.Ordinal);
            // 새로 지은 후보에 옛 초안의 상자를 얹고, 이 창에서 그린 상자를 뒤에 붙임
            var boxes = fresh.Boxes.Select(b => kept.TryGetValue(b.RegionId, out var o) ? b with { Box = o.Box } : b)
                .Concat(old.Boxes.Where(b => b.New))
                .Select(b => b with { Included = true, Deleted = false });
            _pages[i] = fresh with { Boxes = [.. boxes] };
        }
    }

    /// <summary>[시작]·[검토 완료] — 편집을 쪽마다 저장하고 번역할 후보를 돌려줌</summary>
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
            var record = SfxSidecar.Load(p.OutPath, p.Source) ?? SfxSidecar.Undetected(p.Source);
            var next = Saved(record, p, now);
            if (!Same(next, record)) SfxSidecar.Write(p.OutPath, next);
            // 저장한 상자가 다음 저장의 기준, 버린 새 상자는 초안에서도 뺌
            var boxes = p.Boxes.Where(b => !(b.New && b.Deleted))
                .Select(b => b with { OriginalBox = b.Box, New = false, Touched = b.Touched || b.Edited, RecognizedText = b.Edited ? null : b.RecognizedText }).ToList();
            var revision = SfxPending.Revision(p.OutPath);
            _pages[i] = p with { Revision = revision, Boxes = boxes };
            var targets = p.Boxes.Where(b => b is { Deleted: false, Included: true })
                .Select(b => new SfxCandidate(b.RegionId, b.Box, b.Confidence, b.Touched || b.Edited ? null : b.RecognizedText, b.Touched || b.Edited)).ToList();
            if (targets.Count > 0) selected.Add(new SfxCommitPage(p.OutPath, p.Source, p.PageIndex, revision, targets));
        }
        return new SfxCommit(true, [], selected);
    }

    /// <summary>초안의 편집을 기록에 얹음 — 고친 감지 영역은 고친 상자로, 고친·새 손 상자는 그린 영역으로, 지운 저장 후보는 삭제로</summary>
    private static SfxSidecar Saved(SfxSidecar record, SfxDraftPage p, DateTime now)
    {
        var overrides = record.RegionOverrides.ToList();
        var manual = record.ManualRegions.ToList();
        var dismissed = record.DismissedRegionIds.ToList();
        foreach (var b in p.Boxes)
        {
            if (b.New)
            {
                // 뺀 새 상자도 그린 영역으로 남김, 지운 새 상자는 버림
                if (!b.Deleted) manual.Add(new SfxManualRegion(b.RegionId, b.Box, now));
                continue;
            }
            if (b.Deleted && !dismissed.Contains(b.RegionId, StringComparer.Ordinal)) dismissed.Add(b.RegionId);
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
        return record with { RegionOverrides = overrides, ManualRegions = manual, DismissedRegionIds = dismissed };
    }

    /// <summary>결정 칸 셋이 같은지 (같으면 다시 안 씀)</summary>
    private static bool Same(SfxSidecar a, SfxSidecar b) =>
        a.RegionOverrides.SequenceEqual(b.RegionOverrides) && a.ManualRegions.SequenceEqual(b.ManualRegions) && a.DismissedRegionIds.SequenceEqual(b.DismissedRegionIds);

    /// <summary>저장된 후보나 지우지 않은 새 상자가 있는 쪽인지</summary>
    private static bool Sendable(SfxDraftPage p) => p.Boxes.Any(b => !b.New || !b.Deleted);

    /// <summary>저장된 삭제 가운데 되살릴 수 있는 id (아는 영역이고 확정이 아닌 것)</summary>
    private static HashSet<string> Revivable(SfxDraftPage p)
    {
        if (!p.Ready) return [];
        // 못 읽는 기록은 던짐 — 아무 쪽도 쓰기 전에 멈춤 (몇 쪽만 되살린 채 끝나지 않게)
        return RevivableIn(SfxSidecar.Load(p.OutPath, p.Source));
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
