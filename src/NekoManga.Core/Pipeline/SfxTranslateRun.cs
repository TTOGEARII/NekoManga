using NekoManga.Core.Codex;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 번역 실행의 선택</summary>
/// <param name="EraseSource">번역한 효과음의 원문을 작업 끝에 지울지</param>
/// <param name="Masks">보내기 전 가리기에서 확인한 쪽들 (원고 경로 → 가림), 가리기를 안 쓰면 null</param>
/// <param name="Image">번역한 효과음을 그림으로 그릴지 (Codex 그림 도구)</param>
public sealed record SfxRunOptions(bool EraseSource, IReadOnlyDictionary<string, SfxApprovedMask>? Masks = null, bool Image = false, bool CodexErase = false);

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
/// <param name="Drawn">그림으로 그린 효과음 수</param>
public sealed record SfxRunOutcome(SfxRunState State, int Translated, int Remaining, string? Error, IReadOnlyList<string> Warnings, int Drawn = 0);

/// <summary>효과음 번역의 진행</summary>
/// <param name="Page">끝난 쪽 수 (번역 중이면 지금 쪽의 차례, 0부터)</param>
/// <param name="PageTotal">번역할 쪽 수</param>
/// <param name="File">지금 쪽의 원고</param>
/// <param name="Done">이 쪽이 끝났는지</param>
/// <param name="Translated">이 쪽에서 번역한 수 (끝났을 때)</param>
/// <param name="Erasing">번역을 마치고 원문을 지우는 중</param>
/// <param name="Drawing">효과음 그림을 그리는 중인지 (Page·PageTotal은 효과음 수)</param>
public sealed record SfxRunProgress(int Page, int PageTotal, string File, bool Done, int Translated, bool Erasing = false, bool Drawing = false);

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

    /// <summary>시험용: 그림 도구를 갈아 끼움</summary>
    internal Func<AppSettings, CancellationToken, Task<ISfxImageClient>>? ImageOverride { get; init; }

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
                // 원본 언어가 자동이면 이 화를 읽었던 언어로 요청함 (식자 정보의 원문으로 가림 — 못 가리면 ChatGPT가 글자를 보고 가림)
                s = SourceLanguage.Pin(s, chapter.Select(p => p.OutPath));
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
        bool eraseStopped = false;
        if (options.EraseSource && error == null && !cancelled && created.Count > 0)
            try
            {
                // Codex 지우기는 그림 도구로, 아니면 내장 엔진으로
                if (options.CodexErase) eraseStopped = await CodexEraseAsync(s, created, warnings, progress, ct);
                else await Task.Run(() => Erase(s, created, warnings, progress, ct), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; }

        // 그림은 번역·저장·지우기가 다 된 뒤에
        int drawn = 0;
        bool drawStopped = eraseStopped;
        if (options.Image && error == null && !cancelled && !eraseStopped && created.Count > 0)
            try { (drawn, drawStopped) = await DrawAsync(s, created, options, warnings, progress, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { cancelled = true; }
            catch (DrawSaveException ex) { (drawn, error) = (ex.Drawn, ex.Message); }
        // 그림 방식: 그림으로 못 바꾼 효과음은 번역 글자를 남기지 않고 원문 그대로 둠 (사용자 결정) — 멈췄거나 실패한 실행도
        if (options.Image && created.Count > 0)
        {
            int back = BackToSource(s, created, warnings);
            translated -= back;
            if (back > 0 && translated == 0 && error == null && !cancelled) error = Loc.T("효과음 그림을 하나도 못 그려 원문 그대로 뒀다냥 — 경고를 보고 다시 해 줘냥.");
        }

        SfxRunState state;
        if (cancelled) state = SfxRunState.Cancelled;
        else if (error != null) state = translated > 0 ? SfxRunState.Partial : SfxRunState.Failed;
        else if (drawStopped && translated > 0) state = SfxRunState.Partial;
        else if (requested - translated <= 0) state = SfxRunState.Completed;
        else if (translated > 0) state = SfxRunState.Partial;
        else (state, error) = (SfxRunState.Failed, NothingTranslated);
        return new SfxRunOutcome(state, translated, SfxReviewDraft.Build(chapter).CandidateCount, error, [.. warnings.Take(WarningLimit)], _drawn > drawn ? _drawn : drawn);
    }

    /// <summary>이번 실행이 만든 블록의 원문을 Codex 그림 도구로 쪽마다 지우고 결과물을 다시 그림 (실패는 경고만)</summary>
    /// <returns>로그인·한도·준비 실패로 그만뒀는지</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private async Task<bool> CodexEraseAsync(AppSettings s, List<(SfxCommitPage Page, IReadOnlyList<SfxBlock> Blocks)> created, List<string> warnings,
        IProgress<SfxRunProgress>? progress, CancellationToken ct)
    {
        ISfxImageClient client;
        try { client = await (ImageOverride?.Invoke(s, ct) ?? StartImages(s, ct)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            warnings.Add(Loc.F($"효과음 번역은 저장했지만 Codex 지우기를 준비하지 못했다냥: {ex.Message}"));
            return true;
        }
        await using (client)
            for (int i = 0; i < created.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (page, blocks) = created[i];
                progress?.Report(new(i, created.Count, page.Source, false, 0, Erasing: true));
                bool any = false, stop = false;
                try { (any, stop) = await SfxCodexEraseStage.ErasePageAsync(client, page.OutPath, page.Source, blocks, warnings, ct); }
                finally
                {
                    // 멈춰도 그때까지 지운 것은 결과물에 반영
                    if (any || ct.IsCancellationRequested) Redraw(s, page.OutPath, Path.GetFileName(page.Source), warnings);
                }
                if (stop) return true;
            }
        return false;
    }

    /// <summary>그리다 멈춰도 그때까지 그린 수를 알게 적어 둠</summary>
    private int _drawn;

    /// <summary>그린 그림·기록을 저장하지 못함 (그림 작업 전체를 멈춤)</summary>
    private sealed class DrawSaveException(string message, int drawn) : Exception(message)
    {
        public int Drawn { get; } = drawn;
    }

    /// <summary>이번 실행이 만든 블록을 하나씩 그림으로 그려 레이어로 저장하고 쪽마다 결과물을 다시 그림</summary>
    /// <returns>(그린 수, 로그인·한도·준비 실패로 도중에 그만뒀는지)</returns>
    /// <exception cref="OperationCanceledException">멈춤 (그린 것은 남음)</exception>
    /// <exception cref="DrawSaveException">저장 실패</exception>
    private async Task<(int Drawn, bool Stopped)> DrawAsync(AppSettings s, List<(SfxCommitPage Page, IReadOnlyList<SfxBlock> Blocks)> created, SfxRunOptions options,
        List<string> warnings, IProgress<SfxRunProgress>? progress, CancellationToken ct)
    {
        ISfxImageClient client;
        try { client = await (ImageOverride?.Invoke(s, ct) ?? StartImages(s, ct)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            warnings.Add(Loc.F($"효과음 번역은 저장했지만 그림 그리기를 준비하지 못했다냥: {ex.Message}"));
            return (0, true);
        }
        int total = created.Sum(c => c.Blocks.Count), at = 0;
        await using (client)
            foreach (var (page, blocks) in created)
            {
                string name = Path.GetFileName(page.Source);
                using var sheet = ReadSheet(page.Source);
                if (sheet.Empty())
                {
                    warnings.Add(Loc.F($"{name}: 원고를 읽지 못해 효과음 그림을 못 그렸다냥."));
                    at += blocks.Count;
                    continue;
                }
                // 가리기를 확인한 쪽은 가린 그림에서 자름
                if (options.Masks != null && options.Masks.TryGetValue(page.Source, out var approved) && approved.Strokes.Count > 0)
                {
                    using var mask = SfxMask.Rasterize(sheet.Width, sheet.Height, approved.Strokes);
                    SfxMask.ApplyWhite(sheet, mask);
                }
                // 한 쪽의 블록을 둘씩 같이 청함 (저장은 한 번에 하나)
                bool any = false, stopped = false;
                var gate = new object();
                using var slots = new SemaphoreSlim(DrawAtOnce);
                async Task One(SfxBlock block)
                {
                    await slots.WaitAsync(ct);
                    try
                    {
                        lock (gate)
                        {
                            if (stopped) return;
                            progress?.Report(new(at++, total, page.Source, false, 0, Drawing: true));
                        }
                        SfxImageRun.Drawn layer;
                        try
                        {
                            layer = await SfxImageRun.DrawAsync(client, sheet, block.SourceBox ?? block.Box, block.RegionId, block.SourceText, block.Translation, block.Direction, null, ct);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (CodexException ex) when (ex.AuthExpired || ex.UsageLimit)
                        {
                            // 로그인·한도는 다음 블록도 같으니 여기서 그만둠
                            lock (gate)
                            {
                                if (!stopped) warnings.Add(Loc.F($"효과음 그림 그리기를 멈췄다냥 — {ex.Message}"));
                                stopped = true;
                            }
                            return;
                        }
                        catch (Exception ex)
                        {
                            lock (gate) warnings.Add(Loc.F($"{name}: 효과음 그림을 못 그렸다냥 ({block.SourceText}) — 원문 그대로 둔다냥: {ex.Message}"));
                            return;
                        }
                        lock (gate)
                        {
                            try { SaveLayer(page, block, layer); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                            {
                                stopped = true;
                                throw new DrawSaveException(Loc.F($"효과음 그림을 저장하지 못했다냥: {ex.Message}"), _drawn);
                            }
                            _drawn++;
                            any = true;
                        }
                    }
                    finally { slots.Release(); }
                }
                var jobs = blocks.Select(One).ToList();
                try
                {
                    // 하나가 던져도 나머지가 끝난 뒤에 알림 (원고 그림을 쓰는 중에 놓지 않게)
                    try { await Task.WhenAll(jobs); }
                    catch
                    {
                        await Task.WhenAll(jobs.Select(j => j.ContinueWith(_ => { }, TaskScheduler.Default)));
                        if (jobs.FirstOrDefault(j => j.Exception?.InnerException is DrawSaveException) is { } failed) throw failed.Exception!.InnerException!;
                        throw;
                    }
                }
                finally
                {
                    if (any) Redraw(s, page.OutPath, name, warnings);
                }
                if (stopped) return (_drawn, true);
            }
        return (_drawn, false);
    }

    /// <summary>입력: 이번 실행이 만든 블록들 / 기능: 그림이 안 붙은 블록을 걷고(글꼴 글자·지운 조각) 후보로 되돌린 뒤 결과물을 다시 그림 / 반환: 되돌린 수</summary>
    /// <remarks>그림 방식에서만 부름 — 그림을 못 그린 효과음은 원문 그대로 남기고 다시 보낼 수 있게 함 (사용자 결정). 못 되돌린 쪽은 경고</remarks>
    private static int BackToSource(AppSettings s, List<(SfxCommitPage Page, IReadOnlyList<SfxBlock> Blocks)> created, List<string> warnings)
    {
        int back = 0;
        foreach (var (page, blocks) in created)
        {
            string name = Path.GetFileName(page.Source);
            try
            {
                if (SfxSidecar.Load(page.OutPath, page.Source) is not { } record) continue;
                var mine = blocks.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
                var undrawn = record.Blocks.Where(b => mine.Contains(b.Id) && b.Layer == null).Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
                if (undrawn.Count == 0) continue;
                SfxSidecar.Write(page.OutPath, record with
                {
                    Blocks = [.. record.Blocks.Where(b => !undrawn.Contains(b.Id))],
                    ResolvedRegions = [.. record.ResolvedRegions.Where(d => !undrawn.Contains(d.BlockId))],
                    ErasePatches = [.. record.ErasePatches.Where(p => !undrawn.Contains(p.Id))],
                });
                var files = SfxFiles.ForOut(page.OutPath);
                foreach (var id in undrawn)
                    try { File.Delete(files.Erase(id)); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 남아도 기록에 없어 안 얹힘
                Redraw(s, page.OutPath, name, warnings);
                back += undrawn.Count;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                warnings.Add(Loc.F($"{name}: 그림으로 못 바꾼 효과음을 원문으로 되돌리지 못했다냥 — 글자로 남았다냥: {ex.Message}"));
            }
        }
        return back;
    }

    /// <summary>한 번에 청하는 그림 수</summary>
    private const int DrawAtOnce = 2;

    private static async Task<ISfxImageClient> StartImages(AppSettings s, CancellationToken ct) =>
        await SfxCodexImage.StartAsync(s, s.SfxCodexModel, s.SfxCodexEffort, ct, CodexImageMode.Carrot);

    /// <summary>입력: 원고 경로 / 반환: 원고 그림, 못 읽으면(사라짐·쥐임) 빈 그림 (그 쪽은 그림을 못 그려 원문 그대로 남김)</summary>
    private static OpenCvSharp.Mat ReadSheet(string source)
    {
        try { return ImgIo.Read(source, OpenCvSharp.ImreadModes.Color); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new OpenCvSharp.Mat(); }
    }

    /// <summary>레이어 그림을 쓰고 그 블록의 기록에 그림과 그릴 상자를 적음</summary>
    /// <exception cref="IOException">못 씀</exception>
    private static void SaveLayer(SfxCommitPage page, SfxBlock block, SfxImageRun.Drawn layer)
    {
        var record = SfxSidecar.Load(page.OutPath, page.Source) ?? throw new IOException(Loc.T("효과음 기록이 사라졌다냥."));
        string path = SfxFiles.ForOut(page.OutPath).Layer(block.Id), temp = path + ".tmp";
        File.WriteAllBytes(temp, layer.Png);
        File.Move(temp, path, true);
        var source = block.SourceBox ?? block.Box;
        SfxSidecar.Write(page.OutPath, record with
        {
            Blocks = [.. record.Blocks.Select(b => b.Id != block.Id ? b : b with
            {
                Box = layer.Render, SourceBox = layer.Render == source ? b.SourceBox : source, Layer = new SfxLayer(true, b.SourceText, b.Translation),
            })],
        });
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
    internal static IReadOnlyList<string>? DialogueOf(IReadOnlyList<SfxPageRef> chapter, string source)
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
