using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Library;

/// <summary>번역 줄의 작품 하나를 진짜로 돎: 쪽 처리(검열 제거 → 번역·식자 → 채색) → 화 전체 검수 → 제목 자동 번역</summary>
/// <remarks>
/// 메인 창의 한 권 작업과 같은 부품(PipelineRunner·ChapterReview·TextSendRun)을 같은 차례로 부름 — 메인 창의 코드는 안 건드림.
/// 물음 창을 띄우지 않음: 검열이 감지된 쪽은 검토 대기에 서자마자 넘기고, 끝 걸음의 경고는 알림으로 모아 돌려줌.
/// 쪽 처리를 시작하지 못하면(모델 없음·엔진이 안 뜸·번역기 설정 없음) 던짐 — 줄이 멈춤
/// </remarks>
internal static class BookRunner
{
    /// <summary>알림에 적는 쪽 실패의 수 (넘으면 수만 적음)</summary>
    private const int ErrorNotes = 3;

    /// <summary>작품 하나를 돎</summary>
    /// <param name="job">작품과 그 설정·돌 쪽</param>
    /// <param name="progress">쪽이 끝날 때마다와 걸음이 바뀔 때의 진행</param>
    /// <param name="ct">멈춤 — 던지지 않고 그때까지 끝난 쪽을 돌려줌 (Stopped)</param>
    internal static Task<BookRunResult> RunAsync(BookJob job, IProgress<BookStep> progress, CancellationToken ct) => RunAsync(job, progress, ct, null);

    /// <summary>작품 하나를 돎 (시험이 러너의 감지·복원·번역 단계를 대역으로 갈아 끼울 수 있는 꼴)</summary>
    /// <param name="configure">러너를 다 꾸민 뒤에 부름 (시험용)</param>
    internal static async Task<BookRunResult> RunAsync(BookJob job, IProgress<BookStep> progress, CancellationToken ct, Action<PipelineRunner>? configure)
    {
        var s = job.Settings;
        var notes = new List<string>();
        var last = new Dictionary<string, PageProgress>(StringComparer.OrdinalIgnoreCase);   // 쪽마다 끝 보고
        bool stopped = false;
        // 쪽 처리가 끝나면 쓰고 남은 메모리를 돌려줌 (러너보다 먼저 잡아야 러너가 놓인 뒤에 모음 — 끝 걸음이 답을 기다리는 동안 안 쥐게)
        using (MemoryTrim.App.Hold())
        using (var runner = new PipelineRunner(s))
        {
            // 원본 언어·앞 쪽 문맥은 작품 전체에서 (남은 쪽만 도는 작업도 같은 판정)
            runner.SourceBook = [.. job.AllFiles];
            // 검열이 감지된 쪽은 검토 대기에 서는데 줄은 기다리지 않고 바로 넘김 (마스크 기록은 남아 나중에 결과 창에서 고칠 수 있음)
            runner.PageWaiting += page => runner.ConfirmPage(page.File);
            // 표지 색 태그를 새로 뽑으면 부른 쪽에 알림 — 알릴 곳이 비면 러너가 제 설정(이 작업의 사본)을 저장해 사용자의 설정 파일을 덮음
            runner.ColorRefTagsCached = job.ColorTagsCached ?? (_ => { });
            configure?.Invoke(runner);
            var percent = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);   // 쪽마다의 진행률
            var pages = new Relay(p =>
            {
                int finished;
                double sum;
                lock (last)
                {
                    if (p.Done) last[p.File] = p;
                    finished = last.Count;
                    // 끝난 쪽은 100, 도는 쪽은 그 쪽이 알린 만큼 (경고 보고는 안 바꿈, 뒤로 가지 않음) — 검열 제거 걸음에도 막대가 움직임
                    if (p.Done) percent[p.File] = 100;
                    else if (p.Percent >= 0) percent[p.File] = Math.Max(percent.GetValueOrDefault(p.File), Math.Min(p.Percent, 99));
                    sum = percent.Values.Sum();
                }
                if (p.Percent < 0 && !p.Done) return;
                progress.Report(new BookStep(finished, $"{Path.GetFileName(p.File)} — {p.Stage}", Math.Clamp(sum / job.Files.Count, 0, 100)));
            });
            try { await Task.Run(() => runner.RunAsync(job.Files, pages, ct), CancellationToken.None).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { stopped = true; }
            if (runner.TranslatorNote is { } rotated) notes.Add(rotated);
        }

        // 쪽마다의 끝: 번역까지 끝남 · 실패 · 번역에 실패해 검열 제거만 저장함 (멈춰서 검열 제거만 남은 쪽은 안 끝난 쪽)
        var done = new List<string>();
        int failed = 0, untranslated = 0, lettered = 0;
        foreach (var file in job.Files)
        {
            if (!last.TryGetValue(file, out var end)) continue;
            if (end.Error != null)
            {
                if (++failed <= ErrorNotes) notes.Add(Loc.F($"{Path.GetFileName(file)}: 실패 — {end.Error}"));
            }
            else if (end.TranslateFailed) untranslated++;
            else if (!end.DecensorOnly)
            {
                done.Add(Path.GetFileName(file));
                // 식자 정보가 있는 쪽 = 번역기가 글을 낸 쪽 (글 없는 쪽·제목 쪽은 번역기를 안 불러도 끝남)
                if (File.Exists(LetterSidecar.JsonPathFor(PipelineRunner.OutputPathFor(s, file)))) lettered++;
            }
        }
        if (failed > ErrorNotes) notes.Add(Loc.F($"그 밖에 {failed - ErrorNotes}쪽이 더 실패했다냥"));
        if (untranslated > 0) notes.Add(Loc.F($"{untranslated}쪽은 번역에 실패해 검열 제거만 저장했다냥"));

        // 끝 걸음은 번역까지 끝난 쪽이 있을 때만, 멈췄으면 안 함. 끝 걸음의 오류·멈춤은 알림으로만 (쪽 처리는 끝났음)
        if (!stopped && done.Count > 0)
        {
            var status = new Status(text => progress.Report(new BookStep(job.Files.Count, text, 100)));
            await ChapterReviewAsync(job, status, notes, ct).ConfigureAwait(false);
            await TitleAutoAsync(job, done, status, notes, ct).ConfigureAwait(false);
            // 끝 걸음이 다시 식자하며 쓴 메모리
            if (s.TranslateChapterReview || s.TitleAutoOn) MemoryTrim.App.Request();
        }
        var state = stopped ? BookRunState.Stopped : done.Count == job.Files.Count ? BookRunState.Done : BookRunState.Partial;
        return new BookRunResult(state, job.Files.Count, done, failed, untranslated, notes, Lettered: lettered);
    }

    /// <summary>화 전체 검수 (설정에서 켰을 때만): 결과물이 있는 작품의 쪽 전부를 한 화로 봄</summary>
    private static async Task ChapterReviewAsync(BookJob job, IProgress<string> status, List<string> notes, CancellationToken ct)
    {
        var s = job.Settings;
        if (!s.TranslateChapterReview || s.UsesTranslatedEdition || ct.IsCancellationRequested) return;
        try
        {
            // 지시문을 받는 LLM 번역기만 가능
            if (TranslatorFactory.Create(s) is not IChatModel model)
            {
                notes.Add(Loc.T("화 전체 검수는 LLM 번역기로만 돼서 건너뛰었다냥"));
                return;
            }
            var outPaths = job.AllFiles.Select(f => PipelineRunner.OutputPathFor(s, f)).Where(File.Exists).ToList();
            var r = await ChapterReview.RunOnResultsAsync(model, outPaths, s, status, ct).ConfigureAwait(false);
            if (r.Changed > 0) notes.Add(Loc.F($"화 전체 검수: {r.Changed}줄을 고쳐 다시 식자했다냥"));
            if (r.Stopped) notes.Add(Loc.T("화 전체 검수를 멈췄다냥"));
            else if (r.Unread || r.TooMany || r.Failures.Count > 0) notes.Add(Loc.T("화 전체 검수를 다 하지 못했다냥 — 결과는 그대로다냥"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { notes.Add(Loc.T("화 전체 검수를 멈췄다냥")); }
        catch (Exception ex) { notes.Add(Loc.F($"화 전체 검수를 못 했다냥 — 결과는 그대로다냥: {ex.Message}")); }
    }

    /// <summary>제목 자동 번역 (줄을 시작할 때 로그인돼 있었을 때만): 이번에 번역까지 끝난 쪽의 자동 후보를 그림으로 넣음</summary>
    private static async Task TitleAutoAsync(BookJob job, List<string> done, IProgress<string> status, List<string> notes, CancellationToken ct)
    {
        var s = job.Settings;
        if (!s.TitleAutoOn || ct.IsCancellationRequested) return;
        try
        {
            // 앞 쪽 문맥은 작품 전체에서, 보낼 후보는 이번에 끝난 쪽에서
            var chapter = job.AllFiles.Select((f, i) => new SfxPageRef(PipelineRunner.OutputPathFor(s, f), f, i)).ToList();
            var finished = done.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var sends = TextSendRun.AutoSends([.. chapter.Where(p => finished.Contains(Path.GetFileName(p.Source)))]);
            if (sends.Count == 0) return;
            var options = TextRunOptions.From(s, image: true, eraseSource: true, TextSendRun.StoreMasks(s, sends.Select(x => x.Page.Source).Distinct(StringComparer.OrdinalIgnoreCase)));
            var outcome = await new TextSendRun().RunAsync(s, chapter, sends, options, status, ct).ConfigureAwait(false);
            if (outcome.Done > 0) notes.Add(Loc.F($"제목 {outcome.Done}개를 번역해 넣었다냥"));
            if (outcome.Error != null) notes.Add(Loc.F($"제목 자동 번역을 다 하지 못했다냥 — {outcome.Error}"));
            notes.AddRange(outcome.Warnings);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { notes.Add(Loc.T("제목 번역을 멈췄다냥 — 남은 제목은 🔊 창에서 보낼 수 있다냥")); }
        catch (Exception ex) { notes.Add(Loc.F($"제목 자동 번역을 하지 못했다냥 — {ex.Message}")); }
    }

    /// <summary>쪽 진행을 부른 스레드에서 바로 넘기는 받이 (Progress&lt;T&gt;는 차례가 섞임)</summary>
    private sealed class Relay(Action<PageProgress> on) : IProgress<PageProgress>
    {
        public void Report(PageProgress value) => on(value);
    }

    /// <summary>걸음 글을 바로 넘기는 받이</summary>
    private sealed class Status(Action<string> on) : IProgress<string>
    {
        public void Report(string value) => on(value);
    }
}
