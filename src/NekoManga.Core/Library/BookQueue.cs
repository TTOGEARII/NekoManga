using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Library;

/// <summary>번역 줄: 고른 작품을 하나씩 차례로 번역함 (작품 하나 = 작업 하나 — 설정·문맥·끝 걸음이 작품마다 따로)</summary>
/// <remarks>
/// 쪽의 실패는 그 작품을 '일부'로 적고 다음 작품으로 감. 작품을 시작하지 못했거나(준비 오류) 두 작품이 잇달아 한 쪽도 번역되지 않으면 줄을 멈춤.
/// 작품이 끝날 때마다 기록(QueueLog)을 써서 멈추거나 앱이 꺼져도 다음에 남은 것부터 함. 사용자의 설정 파일은 안 바꿈
/// </remarks>
public sealed class BookQueue(AppSettings user)
{
    /// <summary>잇달아 이만큼의 작품에서 번역기가 글을 하나도 못 내면 줄을 멈춤 (번역기의 키·한도 문제로 봄)</summary>
    public const int EmptyBooksToStop = 2;

    /// <summary>작품 하나를 도는 일 (기본은 진짜 파이프라인 — 시험·하네스가 대역을 꽂음). 던지면 준비 오류로 보고 줄을 멈춤</summary>
    public Func<BookJob, IProgress<BookStep>, CancellationToken, Task<BookRunResult>> RunBook { get; set; } = BookRunner.RunAsync;

    /// <summary>작품을 도는 러너가 표지 색 태그를 새로 뽑았을 때 알릴 곳 (창이 살아 있는 설정에 적고 저장함 — 다음 작품이 다시 안 뽑게)</summary>
    public Action<string>? ColorRefTagsCached { get; set; }

    /// <summary>시험용: 기록에 적을 시각</summary>
    internal Func<DateTime>? NowOverride { get; set; }

    /// <summary>번역기가 글을 하나도 못 낸 작품이 잇달아 나온 수 (작품을 하나씩 나눠 불러도 이어서 셈, 그 때문에 멈추면 0부터)</summary>
    private int _empty;

    /// <summary>입력: 목록의 줄 / 반환: 번역 줄에서 돌 언어 (줄에 못 드는 작품이면 null)</summary>
    /// <remarks>확실히 읽힌 일본어·중국어 작품, 또는 글을 충분히 못 읽었지만 사용자가 미번역\&lt;언어&gt; 폴더에 넣어 둔 작품(그 폴더의 언어).
    /// 완료 자리의 작품과 번역 줄이 받는 쪽이 없는 작품은 안 듦</remarks>
    public static BookLanguage? LanguageOf(SortItem item)
    {
        var book = item.Book;
        if (book.Zone == ArtistZone.Done || !book.Pages.Any(p => ImgIo.IsImageFile(p.Name))) return null;
        if (item.Verdict.Sure) return item.Verdict.Language is BookLanguage.Japanese or BookLanguage.Chinese ? item.Verdict.Language : null;
        // 못 가린 작품은 미번역의 언어 폴더 안에 있을 때만 그 언어로
        if (book.Zone != ArtistZone.Raw || book.Depth < 2) return null;
        string folder = book.RelativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return folder.Equals(ArtistNames.Japanese, StringComparison.OrdinalIgnoreCase) ? BookLanguage.Japanese
            : folder.Equals(ArtistNames.Chinese, StringComparison.OrdinalIgnoreCase) ? BookLanguage.Chinese
            : null;
    }

    /// <summary>입력: 작가 폴더 / 반환: 번역 줄의 기록에 끝났다고 적힌 작품 수와 덜 끝난 작품 수 (폴더가 아직 있는 것만 — 아무것도 안 씀)</summary>
    public static (int Done, int Unfinished) Recorded(string artist)
    {
        try
        {
            var entries = QueueLog.Load(artist).Entries.Where(e => Directory.Exists(e.Path)).ToList();
            int done = entries.Count(e => e.State == nameof(BookRunState.Done));
            return (done, entries.Count - done);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return (0, 0); }
    }

    /// <summary>입력: 사용자 설정·줄에 든 작품들의 언어 / 반환: 번역에 꼭 있어야 하는데 아직 없는 구성요소 (글자 감지·지우기 + 언어마다의 글자 읽기 모델)</summary>
    /// <remarks>줄은 작품마다 원본 언어를 못 박아서, 사용자가 일본어로만 써 왔으면 중국어 작품의 읽기 모델이 없을 수 있음 — 옮기기 전에 봄</remarks>
    public static IReadOnlyList<Component> MissingModels(AppSettings user, IEnumerable<BookLanguage> languages)
    {
        var installer = new ComponentInstaller(user);
        var need = languages.Distinct()
            .SelectMany(language => ComponentCatalog.ForFeature(InstallFeature.Translate, user.WithSource(language == BookLanguage.Chinese ? "zh" : "ja")))   // loc:none
            .ToHashSet();
        return [.. ComponentCatalog.All.Where(c => need.Contains(c) && !installer.IsInstalled(c))];
    }

    /// <summary>입력: 작품들 / 반환: 줄이 도는 차례 (폴더 이름마다 자연 정렬 — 2권이 10권 앞)</summary>
    public static IReadOnlyList<QueueBook> Order(IEnumerable<QueueBook> books) =>
        [.. books.OrderBy(b => b.Book.Path, Comparer<string>.Create(BookScanner.ByFolderNames))];

    /// <summary>줄을 돎</summary>
    /// <param name="artist">작가 폴더 (기록을 두는 곳)</param>
    /// <param name="books">번역할 작품들 (차례는 폴더 이름의 자연 정렬로 다시 맞춤)</param>
    /// <param name="titleAuto">제목 자동 번역을 할지 (줄을 시작할 때 ChatGPT 로그인을 본 값)</param>
    /// <param name="progress">작품마다의 진행</param>
    /// <param name="ct">멈춤 — 지금 작품을 멈추고 줄도 멈춤 (던지지 않고 그때까지의 결과를 돌려줌)</param>
    public async Task<QueueOutcome> RunAsync(string artist, IReadOnlyList<QueueBook> books, bool titleAuto, IProgress<QueueProgress> progress, CancellationToken ct)
    {
        var ordered = Order(books);
        var results = ordered.Select(b => (Book: b, Result: new BookRunResult(BookRunState.Waiting, 0, [], 0, 0, []))).ToList();
        var log = QueueLog.Load(artist);
        string? reason = null;
        bool stopped = false;
        for (int n = 0; n < ordered.Count; n++)
        {
            if (ct.IsCancellationRequested) { stopped = true; break; }
            var book = ordered[n];
            var (files, all) = QueuePages.For(book.Book, log);
            // 찾은 뒤에 없어진 쪽은 뺌 — 남은 것이 없으면 그 작품만 건너뜀
            files = [.. files.Where(File.Exists)];
            BookRunResult result;
            if (files.Count == 0)
            {
                result = new BookRunResult(BookRunState.Skipped, 0, [], 0, 0, [Loc.T("번역할 쪽을 찾지 못해 건너뛰었다냥 — 찾은 뒤에 작품이 바뀌었다냥")]);
                results[n] = (book, result);
                progress.Report(new QueueProgress(n, ordered.Count, book.Book.Path, result.State, 0, 0, "", 100, result));
                continue;
            }
            var job = new BookJob(book, BookJobSettings.For(user, book.Book, book.Language, titleAuto), files, all, ColorRefTagsCached);
            progress.Report(new QueueProgress(n, ordered.Count, book.Book.Path, BookRunState.Running, 0, files.Count, "", 0));
            int at = n;
            var steps = new Relay(step => progress.Report(new QueueProgress(at, ordered.Count, book.Book.Path, BookRunState.Running, step.PagesDone, files.Count, step.Stage, step.Percent)));
            bool unknown = false;
            try { result = await RunBook(job, steps, ct).ConfigureAwait(false); }
            // 멈췄는데 무엇이 끝났는지 못 받았으면 기록하지 않음 (다음에 결과물이 없는 쪽으로 가림)
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { result = new BookRunResult(BookRunState.Stopped, files.Count, [], 0, 0, []); unknown = true; }
            catch (Exception ex) { result = new BookRunResult(BookRunState.Failed, files.Count, [], 0, 0, [], ex.Message); }

            if (result.State is BookRunState.Done or BookRunState.Partial or BookRunState.Stopped && !unknown)
                result = Record(log, book, files, all, result);
            results[n] = (book, result);
            progress.Report(new QueueProgress(n, ordered.Count, book.Book.Path, result.State, result.Pages, files.Count, "", 100, result));

            if (result.State == BookRunState.Stopped) { stopped = true; break; }
            if (result.State == BookRunState.Failed)
            {
                stopped = true;
                reason = Loc.F($"작품을 돌다 오류가 나서 줄을 멈췄다냥 — {result.Error}");
                break;
            }
            // 번역기가 글을 낸 쪽이 있으면 살아 있는 것, 하나도 없는데 실패한 쪽이 있으면 막힌 것으로 셈.
            // 글 없는 쪽만 끝난 작품(표지·그림집)은 어느 쪽의 근거도 아님 — 번역기가 막혀도 그런 쪽은 끝남
            if (result.WithText > 0) _empty = 0;
            else if (result.Failed + result.Untranslated > 0) _empty++;
            if (_empty >= EmptyBooksToStop)
            {
                _empty = 0;
                stopped = true;
                reason = Loc.T("두 작품이 잇달아 한 쪽도 번역되지 않아 줄을 멈췄다냥 — 번역기의 키·한도를 확인해 줘냥");
                break;
            }
        }
        return new QueueOutcome(results, stopped, reason);
    }

    /// <summary>작품을 돈 결과를 기록에 적고 씀 (앞서 끝난 쪽 가운데 이번에 안 돌린 것은 그대로 더함). 못 쓰면 그 작품의 알림에 한 줄</summary>
    private BookRunResult Record(QueueLog log, QueueBook book, IReadOnlyList<string> files, IReadOnlyList<string> all, BookRunResult result)
    {
        var ran = files.Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 앞서 끝난 쪽: 믿을 기록이 있으면 그 끝난 쪽, 없으면 결과물이 있어 이번에 안 돌린 쪽 (이번 것만 적으면 다음에 '덜 끝난 작품'으로 보고 끝난 쪽까지 다시 번역함)
        var earlier = log.Get(book.Book.Path) is { } entry && QueueLog.Matches(entry, book.Book) ? entry.Done : all.Select(f => Path.GetFileName(f));
        var done = earlier.Where(name => !ran.Contains(name)).Concat(result.DonePages).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // 작품의 모든 쪽이 번역까지 끝났을 때만 끝난 작품
        var state = all.All(f => done.Contains(Path.GetFileName(f))) ? BookRunState.Done : result.State == BookRunState.Stopped ? BookRunState.Stopped : BookRunState.Partial;
        log.Put(book.Book, done, state, NowOverride?.Invoke() ?? DateTime.Now, user.TranslateTarget);
        try { log.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return result with { Notes = [.. result.Notes, Loc.F($"번역 기록을 쓰지 못했다냥 — 다음에 이 작품을 다시 돌 수 있다냥 ({ex.Message})")] };
        }
        return result;
    }

    /// <summary>부른 스레드에서 바로 넘기는 진행 받이</summary>
    private sealed class Relay(Action<BookStep> on) : IProgress<BookStep>
    {
        public void Report(BookStep value) => on(value);
    }
}
