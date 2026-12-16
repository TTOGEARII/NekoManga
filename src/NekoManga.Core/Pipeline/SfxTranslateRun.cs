using NekoManga.Core.Codex;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 번역 실행의 선택</summary>
/// <param name="EraseSource">번역한 효과음의 원문을 작업 끝에 지울지</param>
/// <param name="Masks">보내기 전 가리기에서 확인한 쪽들 (원고 경로 → 가림), 가리기를 안 쓰면 null</param>
public sealed record SfxRunOptions(bool EraseSource, IReadOnlyDictionary<string, SfxApprovedMask>? Masks = null);

/// <summary>보내기 전 가리기에서 확인한 쪽 하나</summary>
/// <param name="Fingerprint">확인한 때의 원고 파일 지문</param>
/// <param name="Strokes">가림 획 (쪽 픽셀)</param>
public sealed record SfxApprovedMask(string Fingerprint, IReadOnlyList<SfxMaskStroke> Strokes);

/// <summary>효과음 번역의 끝 상태 (Carrot completed·partial·failed·cancelled)</summary>
public enum SfxRunState { Completed, Partial, Failed, Cancelled }

/// <summary>효과음 번역의 결과</summary>
/// <param name="Translated">번역해 저장한 후보 수</param>
/// <param name="Remaining">화에 남은 대기 후보 수</param>
/// <param name="Error">멈춘 까닭 (실패·부분 완료일 때), 없으면 null</param>
/// <param name="Warnings">경고 (앞 500줄)</param>
public sealed record SfxRunOutcome(SfxRunState State, int Translated, int Remaining, string? Error, IReadOnlyList<string> Warnings);

/// <summary>효과음 번역의 진행</summary>
/// <param name="Page">끝난 쪽 수 (번역 중이면 지금 쪽의 차례, 0부터)</param>
/// <param name="PageTotal">번역할 쪽 수</param>
/// <param name="File">지금 쪽의 원고</param>
/// <param name="Done">이 쪽이 끝났는지</param>
/// <param name="Translated">이 쪽에서 번역한 수 (끝났을 때)</param>
/// <param name="Erasing">번역을 마치고 원문을 지우는 중</param>
public sealed record SfxRunProgress(int Page, int PageTotal, string File, bool Done, int Translated, bool Erasing = false);

/// <summary>효과음 번역 실행 — 고른 후보를 쪽 차례대로 번역하고 쪽마다 곧바로 결과 블록과 확정을 저장함 (Carrot runSoundEffectTranslationJob의 글자 출력 길)</summary>
/// <remarks>번역 요청이 실패하면 남은 쪽을 멈추고 이미 저장한 쪽은 그대로 둠. 답을 못 받은 후보는 대기로 남음</remarks>
public sealed class SfxTranslateRun
{
    /// <summary>경고를 담는 한도</summary>
    internal const int WarningLimit = 500;

    /// <summary>번역이 하나도 안 됐을 때의 까닭</summary>
    public static string NothingTranslated => Loc.T("확인할 수 있는 효과음 번역을 못 얻었다냥 — 후보는 그대로 뒀다냥. 경고를 보고 다시 해 줘냥.");

    /// <summary>번역기를 갈아 끼움 (시험·하네스) — 없으면 Codex 세션</summary>
    internal Func<AppSettings, CancellationToken, Task<ISfxPageTranslator>>? TranslatorOverride { get; init; }

    /// <summary>원문 지우개를 갈아 끼움 (시험) — 없으면 내장 엔진</summary>
    internal Func<AppSettings, ISfxEraser>? EraserOverride { get; init; }

    /// <summary>고른 후보를 번역해 저장함</summary>
    /// <param name="chapter">화의 모든 쪽 (앞 쪽 문맥과 남은 수를 봄)</param>
    /// <param name="commit">효과음 창이 저장하고 돌려준 대상</param>
    /// <returns>끝 상태 (던지지 않음 — 실패·취소도 결과로)</returns>
    public async Task<SfxRunOutcome> RunAsync(AppSettings s, IReadOnlyList<SfxPageRef> chapter, SfxCommit commit, SfxRunOptions options,
        IProgress<SfxRunProgress>? progress, CancellationToken ct)
    {
        var warnings = new List<string>();
        int requested = commit.Selected.Sum(p => p.Targets.Count), translated = 0;
        string? error = null;
        bool cancelled = false;
        var created = new List<(SfxCommitPage Page, IReadOnlyList<SfxBlock> Blocks)>();
        // 고른 것이 없으면 번역기를 띄우지 않음 ([검토 완료])
        if (requested > 0)
            try
            {
                ct.ThrowIfCancellationRequested();
                // 가리기를 켰는데 확인 없이 온 작업은 아무것도 안 보냄
                if (s.SfxSendMask && options.Masks == null) throw new InvalidOperationException(Loc.T("그림을 보내기 전에 가릴 곳을 먼저 확인해야 한다냥 — 다시 시작해 줘냥."));
                await using var translator = await (TranslatorOverride?.Invoke(s, ct) ?? StartSession(s, ct));
                warnings.AddRange(translator.StartWarnings);
                var sources = chapter.Select(p => p.Source).ToList();
                for (int i = 0; i < commit.Selected.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = commit.Selected[i];
                    string name = Path.GetFileName(page.Source);
                    CheckRevision(page, name);
                    progress?.Report(new(i, commit.Selected.Count, page.Source, false, 0));
                    int at = sources.FindIndex(f => string.Equals(f, page.Source, StringComparison.OrdinalIgnoreCase));
                    if (at < 0) at = page.PageIndex;
                    var (strokes, targets) = Masked(options, page, name, warnings);
                    if (targets.Count == 0)
                    {
                        // 가린 자리와 다 겹친 쪽은 안 보냄
                        progress?.Report(new(i + 1, commit.Selected.Count, page.Source, true, 0));
                        continue;
                    }
                    var context = SfxCodexContext.From(s, sources, at, source => DialogueOf(chapter, source));
                    var result = await translator.TranslatePageAsync(new SfxCodexPage(page.Source, name, at, context, strokes),
                        [.. targets.Select(c => new SfxCodexTarget(c.RegionId, c.Box, c.Confidence, c.RecognizedText))], ct);
                    warnings.AddRange(result.Warnings);
                    var saved = Save(s, page, name, result.Items, warnings);
                    if (saved.Count > 0) created.Add((page, saved));
                    translated += saved.Count;
                    progress?.Report(new(i + 1, commit.Selected.Count, page.Source, true, saved.Count));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; }
            catch (Exception ex) { error = ex.Message; }   // 요청 오류·제한 시간·저장 실패는 남은 쪽을 멈춤 (저장한 쪽은 그대로)

        // 원문 지우기는 번역·저장이 다 된 뒤에만 (Carrot: 오류면 안 지움)
        if (options.EraseSource && error == null && !cancelled && created.Count > 0)
            try { await Task.Run(() => Erase(s, created, warnings, progress, ct), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; }

        SfxRunState state;
        if (cancelled) state = SfxRunState.Cancelled;
        else if (error != null) state = translated > 0 ? SfxRunState.Partial : SfxRunState.Failed;
        else if (requested - translated <= 0) state = SfxRunState.Completed;
        else if (translated > 0) state = SfxRunState.Partial;
        else (state, error) = (SfxRunState.Failed, NothingTranslated);
        return new SfxRunOutcome(state, translated, SfxReviewDraft.Build(chapter).CandidateCount, error, [.. warnings.Take(WarningLimit)]);
    }

    private static async Task<ISfxPageTranslator> StartSession(AppSettings s, CancellationToken ct) => await SfxCodexSession.StartAsync(s, ct);

    /// <summary>가리기를 쓰는 작업이면 그 쪽의 확인을 보고, 가린 자리에 닿은 후보를 빼 대기로 남김 (Carrot: 번역 때 보류)</summary>
    /// <returns>보낼 가림 획(가리기를 안 쓰면 null)과 보낼 후보</returns>
    /// <exception cref="InvalidOperationException">확인하지 않은 쪽, 확인한 뒤 바뀐 원고</exception>
    private static (IReadOnlyList<SfxMaskStroke>? Strokes, IReadOnlyList<SfxCandidate> Targets) Masked(SfxRunOptions options, SfxCommitPage page, string name, List<string> warnings)
    {
        if (options.Masks == null) return (null, page.Targets);
        if (!options.Masks.TryGetValue(page.Source, out var approved))
            throw new InvalidOperationException(Loc.F($"{name}: 보내기 전에 확인하지 않은 그림이다냥 — 다시 시작해 줘냥."));
        if (!string.Equals(SfxMaskStore.Fingerprint(page.Source), approved.Fingerprint, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.F($"{name}: 확인한 뒤에 원고 그림이 바뀌었다냥 — 다시 시작해 줘냥."));
        if (approved.Strokes.Count == 0) return (approved.Strokes, page.Targets);
        var (w, h) = SizeOf(page);
        using var mask = SfxMask.Rasterize(w, h, approved.Strokes);
        var held = page.Targets.Where(c => SfxMask.Touches(mask, c.Box)).ToList();
        if (held.Count > 0) warnings.Add(Loc.F($"{name}: 가린 자리와 겹친 효과음 {held.Count}개는 보내지 않고 남겼다냥."));
        return (approved.Strokes, [.. page.Targets.Except(held)]);
    }

    /// <summary>원고의 픽셀 크기 (식자 정보에 적힌 값, 없으면 그림을 읽음)</summary>
    private static (int W, int H) SizeOf(SfxCommitPage page)
    {
        if (SfxPending.LetterOf(page.OutPath, page.Source) is { SrcW: > 0, SrcH: > 0 } sc) return (sc.SrcW, sc.SrcH);
        using var img = ImgIo.Read(page.Source);
        if (img.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(page.Source)}"));
        return (img.Width, img.Height);
    }

    /// <summary>이번 실행이 만든 블록의 원문을 쪽마다 지우고 결과물을 다시 그림 (실패는 경고만)</summary>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private void Erase(AppSettings s, List<(SfxCommitPage Page, IReadOnlyList<SfxBlock> Blocks)> created, List<string> warnings,
        IProgress<SfxRunProgress>? progress, CancellationToken ct)
    {
        ISfxEraser eraser;
        try { eraser = EraserOverride?.Invoke(s) ?? new SfxOnnxEraser(s); }
        catch (Exception ex)
        {
            warnings.Add(Loc.F($"효과음 번역은 저장했지만 원문 지우기를 준비하지 못했다냥: {ex.Message}"));
            return;
        }
        using (eraser)
            for (int i = 0; i < created.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (page, blocks) = created[i];
                progress?.Report(new(i, created.Count, page.Source, false, 0, Erasing: true));
                if (SfxEraseStage.ErasePage(eraser, page.OutPath, page.Source, blocks, warnings, ct))
                    Redraw(s, page.OutPath, Path.GetFileName(page.Source), warnings);
            }
    }

    /// <summary>결과물을 식자 정보대로 다시 그림 (못 그리면 경고)</summary>
    private static void Redraw(AppSettings s, string outPath, string name, List<string> warnings)
    {
        try
        {
            var letter = LetterSidecar.Load(outPath) ?? throw new FileNotFoundException(Loc.T("식자 정보나 식자 전 원고가 없다냥."));
            letter.SaveAndRender(outPath, s);
        }
        catch (Exception ex)
        {
            // 블록은 저장됐으니 결과물은 결과 창에서 다시 식자하면 됨
            warnings.Add(Loc.F($"{name}: 효과음은 저장했지만 결과물을 다시 그리지 못했다냥 — 결과 창에서 다시 식자해 줘냥: {ex.Message}"));
        }
    }

    /// <summary>쪽이 효과음 창이 저장한 뒤로 바뀌었으면 던짐</summary>
    private static void CheckRevision(SfxCommitPage page, string name)
    {
        if (SfxPending.Revision(page.OutPath) != page.Revision)
            throw new InvalidOperationException(Loc.F($"{name}: 효과음 후보가 바뀌었다냥 — 효과음 창을 다시 열어 줘냥."));
    }

    /// <summary>그 원고의 대사 번역들 (앞 쪽 문맥용)</summary>
    /// <returns>보이는 블록의 번역, 식자 정보가 없으면 null</returns>
    private static IReadOnlyList<string>? DialogueOf(IReadOnlyList<SfxPageRef> chapter, string source)
    {
        var page = chapter.FirstOrDefault(p => string.Equals(p.Source, source, StringComparison.OrdinalIgnoreCase));
        if (page == null || SfxPending.LetterOf(page.OutPath, source) is not { } sc) return null;
        return [.. sc.Blocks.Where(b => !b.Hidden && !string.IsNullOrWhiteSpace(b.Translation)).Select(b => b.Translation)];
    }

    /// <summary>번역한 후보를 결과 블록과 확정으로 저장하고 결과물을 다시 그림</summary>
    /// <returns>저장한 블록</returns>
    /// <exception cref="IOException">기록을 못 읽거나 못 씀</exception>
    private static IReadOnlyList<SfxBlock> Save(AppSettings s, SfxCommitPage page, string name, IReadOnlyList<SfxCodexItem> items, List<string> warnings)
    {
        if (items.Count == 0) return [];
        CheckRevision(page, name);   // 번역하는 사이에 바뀐 쪽은 덮지 않음
        var record = SfxSidecar.Load(page.OutPath, page.Source) ?? throw new InvalidDataException(Loc.F($"{name}: 효과음 기록을 찾지 못했다냥."));
        var targets = page.Targets.ToDictionary(c => c.RegionId, StringComparer.Ordinal);
        var blocks = new Dictionary<string, SfxBlock>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!targets.TryGetValue(item.RegionId, out var c))
                throw new InvalidDataException(Loc.F($"{name}: 번역 답에 모르는 효과음 후보({item.RegionId})가 있다냥."));
            // 방향은 Carrot overlay item과 같게 (높이가 폭의 1.5배를 넘으면 세로)
            blocks[c.RegionId] = new SfxBlock("sfx-" + c.RegionId, c.RegionId, c.Box, item.ConfirmedSource, item.Translation, null,
                item.Verdict, item.Confidence, c.Box.H > c.Box.W * 1.5 ? "vertical" : "horizontal");
        }
        var ids = blocks.Values.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var now = DateTime.UtcNow;
        SfxSidecar.Write(page.OutPath, record with
        {
            Blocks = [.. record.Blocks.Where(b => !ids.Contains(b.Id)), .. blocks.Values],
            ResolvedRegions = [.. record.ResolvedRegions.Where(d => !blocks.ContainsKey(d.RegionId)), .. blocks.Values.Select(b => new SfxResolved(b.RegionId, b.Id, now))],
            Off = false,   // 다른 모드로 꺼 둔 쪽도 효과음 창이 쓰면 다시 얹음
        });
        Redraw(s, page.OutPath, name, warnings);
        return [.. blocks.Values];
    }
}
