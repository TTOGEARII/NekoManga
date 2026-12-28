using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Library;

/// <summary>찾기의 진행</summary>
/// <param name="Message">화면 글</param>
/// <param name="Percent">진행률 (0~100)</param>
/// <param name="Read">방금 읽은 작품의 줄 (작품마다 한 번), 없으면 null</param>
public sealed record SortProgress(string Message, double Percent, SortItem? Read = null);

/// <summary>못 옮긴 줄과 까닭</summary>
public sealed record SortFailure(SortItem Item, string Reason);

/// <summary>옮기기의 결과</summary>
/// <param name="Moved">옮긴 것 (기록 파일에 적은 줄)</param>
/// <param name="Failed">못 옮긴 줄과 까닭</param>
/// <param name="RecordProblem">옮겼지만 기록 파일을 못 썼으면 그 까닭, 아니면 null</param>
/// <param name="Stopped">멈춤이 걸려 남은 줄을 안 옮겼는지 (그때까지 옮긴 것은 Moved에)</param>
public sealed record SortOutcome(IReadOnlyList<MovedRecord> Moved, IReadOnlyList<SortFailure> Failed, string? RecordProblem = null, bool Stopped = false);

/// <summary>작가 폴더 정리: 작품마다 말풍선의 글을 읽어 갈 자리를 정하고(찾기), 사용자가 고른 줄을 옮김(옮기기)</summary>
/// <remarks>찾기는 캐시 말고 아무것도 안 씀. 옮기기는 지우지 않고 덮지 않음. 읽기는 CPU로만 (NekoOrganize의 언어로 나누기와 같은 판정)</remarks>
public sealed class ArtistSorter(AppSettings settings) : IDisposable
{
    /// <summary>작품마다 글을 읽는 쪽 수 (표지·후기를 피해 고르게 뽑음)</summary>
    public const int PagesToRead = 8;
    /// <summary>읽은 것을 캐시 파일에 쓰는 간격 (작품 수 — 앱이 강제로 꺼져도 그만큼만 잃음)</summary>
    internal const int SaveEvery = 8;

    /// <summary>무검열·완료 자리의 작품도 글을 읽을지 (옮기지는 않음 — 번역 줄·번역된 판 찾기가 언어를 씀). 정리만 할 때는 꺼서 시간을 아낌</summary>
    public bool ReadFixedZones { get; set; } = true;
    /// <summary>NekoManga 결과가 얽힌 작품도 글을 읽을지 (옮기지는 않음). 정리만 할 때는 꺼서 시간을 아낌</summary>
    public bool ReadHeld { get; set; } = true;
    /// <summary>NekoManga 번역이 끝난 작품도 글을 읽을지 (끝난 작품은 언어를 몰라도 '번역된 판'으로 씀)</summary>
    public bool ReadTranslated { get; set; } = true;
    /// <summary>쪽 그림을 견줘 번역된 판이 있는 작품·같은 작품의 벌에 꼬리표를 붙일지</summary>
    public bool MatchEditions { get; set; } = true;
    /// <summary>처음부터 이만큼의 쪽이 잇달아 읽기 오류면 읽기 모델의 고장으로 보고 멈춤</summary>
    internal const int EngineFailuresToStop = 3;
    /// <summary>꼬리표를 붙일 때 글 읽기가 차지하는 진행률 (나머지는 쪽 그림 견주기)</summary>
    internal const double ReadShare = 80;

    /// <summary>시험용: 쪽의 글자 수를 모델 대신 이 함수가 줌 (null이면 못 읽은 쪽)</summary>
    internal Func<string, LetterCounts?>? ReadPageOverride { get; set; }
    /// <summary>시험용: 쪽 그림의 지문을 이 함수가 줌 (null이면 못 읽은 쪽)</summary>
    internal Func<string, PageHash?>? HashPageOverride { get; set; }
    /// <summary>시험용: 원고 쪽 파일의 내용 지문을 이 함수가 냄 (번역 결과의 주인 기록과 맞댈 때)</summary>
    internal Func<string, string>? HashSourceOverride { get; set; }
    /// <summary>시험용: 캐시 폴더 (사용자 폴더를 안 건드리게)</summary>
    internal string? CacheDirOverride { get; set; }
    /// <summary>시험용: 옮긴 시각</summary>
    internal Func<DateTime>? NowOverride { get; set; }

    private OnnxEnv? _env;
    private PageTextReader? _reader;

    /// <summary>입력: 설정 / 반환: 이 기능을 못 쓰는 까닭 (번역 목표 언어가 한국어가 아님), 쓸 수 있으면 null</summary>
    /// <remarks>나누기의 뜻(한국어 = 번역본)이 한국어 목표에 묶여 있음</remarks>
    public static string? Refusal(AppSettings s) =>
        LangCode.Primary(s.TranslateTarget) == "ko" ? null   // loc:none
            : Loc.T("작가 폴더 정리는 번역 언어가 한국어일 때만 쓸 수 있다냥 — 한국어 작품을 번역본으로 보고 나누기 때문이다냥");

    /// <summary>입력: 고른 폴더 / 반환: 작가 폴더가 아니라 정리가 쓰는 폴더(미번역·번역·완료·언어 폴더 등)를 고른 것이면 그 까닭, 아니면 null</summary>
    /// <remarks>그 안을 정리하면 자리 폴더 안에 미번역\일본어가 또 생김</remarks>
    public static string? WrongLevel(string artist)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(artist));
        bool sortFolder = ArtistNames.ZoneOf(name) != null || ArtistNames.IsSkipped(name) || ArtistNames.LanguageOf(name) != null || BookScanner.IsSkippedFolder(name);
        return sortFolder ? Loc.F($"고른 폴더({name})는 작가 폴더 안에서 정리에 쓰는 폴더다냥 — 그 위의 작가 폴더를 골라 줘냥") : null;
    }

    /// <summary>작가 폴더의 작품마다 글을 읽어 계획을 만듦 (아무것도 옮기지 않음)</summary>
    /// <param name="artist">작가 폴더</param>
    /// <param name="progress">진행 보고 (작품을 읽을 때마다 그 줄이 실림)</param>
    /// <returns>작품마다 읽은 언어와 갈 자리</returns>
    /// <exception cref="InvalidOperationException">시작할 수 없음 (폴더가 없음·글 읽는 모델이 없음) — 글은 화면 글</exception>
    /// <exception cref="OperationCanceledException">사용자가 멈춤 (읽어 둔 것은 캐시에 남음)</exception>
    public async Task<SortPlan> FindAsync(string artist, IProgress<SortProgress> progress, CancellationToken ct)
    {
        artist = Path.TrimEndingDirectorySeparator(Path.GetFullPath(artist));
        if (!Directory.Exists(artist)) throw new InvalidOperationException(Loc.F($"폴더가 없다냥 — {artist}"));
        // 자리 폴더를 고른 것이면 읽기 전에 거절
        if (WrongLevel(artist) is { } wrong) throw new InvalidOperationException(wrong);
        var read = ReaderOrRefuse();
        progress.Report(new SortProgress(Loc.T("작품을 훑는 중이다냥…"), 0));
        return await Task.Run(() =>
        {
            var scan = BookScanner.Scan(artist, ct, found => progress.Report(new SortProgress(Loc.F($"작품을 훑는 중이다냥… {found}편"), 0)));
            var held = HeldBooks.Find(scan, ct);
            var cache = LanguageCache.Load(CachePath);
            var run = new FindRun(SortPlanner.TranslatedDir(artist, Directory.Exists), read, cache,
                scan.Books.Select(b => b.Path).ToHashSet(StringComparer.OrdinalIgnoreCase), MovedLog.Origins(artist),
                MatchEditions || !ReadTranslated ? FindTranslated(scan, artist, ct) : new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                artist, scan.Problems.Count == 0);
            var items = new List<SortItem>();
            try
            {
                for (int n = 0; n < scan.Books.Count; n++)
                {
                    ct.ThrowIfCancellationRequested();
                    var book = scan.Books[n];
                    var item = ReadBook(book, held.Holds(book.Path), run, ct);
                    if (item.Target != null) run.Claimed[item.Target] = book.Path;
                    items.Add(item);
                    progress.Report(new SortProgress(Loc.F($"말풍선의 글을 읽는 중이다냥… {n + 1}/{scan.Books.Count}편"), (MatchEditions ? ReadShare : 100) * (n + 1) / scan.Books.Count, item));
                    // 앱이 강제로 꺼져도 읽은 만큼 남김
                    if ((n + 1) % SaveEvery == 0) cache.Save();
                }
            }
            finally
            {
                cache.Save();   // 멈춰도 읽은 만큼은 남김
            }
            var problems = new List<string>([.. scan.Problems, .. held.Problems]);
            // 번역된 판이 있는 작품·같은 작품의 벌 (쪽 그림을 견줌 — 옮기기와는 무관)
            if (MatchEditions) items = NoteEditions(items, run, problems, progress, ct);
            var plan = new SortPlan(artist, items, problems, SortPlanner.LooksLikeCollection(scan), scan.ArtistHasPages);
            progress.Report(new SortProgress(Loc.F($"다 읽었다냥 — 작품 {items.Count}편, 옮길 작품 {plan.Moves.Count()}편"), 100));
            return plan;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>찾기 한 번이 들고 다니는 것</summary>
    /// <param name="translatedDir">이 작가의 번역 폴더</param>
    /// <param name="read">쪽의 글을 읽는 함수</param>
    /// <param name="cache">읽은 것의 캐시</param>
    /// <param name="books">지금 디스크에 있는 작품 폴더들</param>
    /// <param name="origins">앞서 옮긴 기록 (옮긴 자리 → 원래 자리)</param>
    /// <param name="translated">NekoManga 번역이 끝난 작품들</param>
    /// <param name="artist">작가 폴더</param>
    /// <param name="scanClean">작가 폴더를 문제 없이 다 훑었는지 (아니면 안 보인 작품이 없어진 것이 아닐 수 있음)</param>
    private sealed class FindRun(string translatedDir, Func<string, LetterCounts?> read, LanguageCache cache, HashSet<string> books, Dictionary<string, string> origins, HashSet<string> translated,
        string artist, bool scanClean)
    {
        public string Artist => artist;
        public bool ScanClean => scanClean;
        public string TranslatedDir => translatedDir;
        public Func<string, LetterCounts?> Read => read;
        public LanguageCache Cache => cache;
        public HashSet<string> Books => books;
        public Dictionary<string, string> Origins => origins;
        /// <summary>앞 줄이 차지한 자리 → 그 작품의 지금 자리</summary>
        public Dictionary<string, string> Claimed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Translated => translated;
        /// <summary>읽어 본 쪽 수와 그 가운데 읽기 오류가 난 수</summary>
        public int Tried, Broken;
    }

    /// <summary>쪽 하나를 읽음 — 읽기 오류는 못 읽은 쪽으로 치되, 한 쪽도 못 읽은 채 처음부터 오류만 이어지면 모델의 고장으로 보고 멈춤</summary>
    /// <returns>글자 수 (못 읽었으면 null)</returns>
    /// <exception cref="InvalidOperationException">읽기 모델이 돌지 않음 — 글은 화면 글</exception>
    private LetterCounts? ReadPage(FindRun run, string path)
    {
        LetterCounts? counts = null;
        string? error = null;
        try
        {
            counts = run.Read(path);
            // 그림이 깨진 것(null)과 읽다 난 오류를 가림
            if (counts == null) error = _reader?.TakeError();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { error = ex.Message; }
        // 그림을 못 연 쪽은 모델이 돈 것이 아님 (깨진 그림 하나가 모델의 고장을 가리지 않게 안 셈)
        if (counts == null && error == null) return null;
        run.Tried++;
        if (error == null) return counts;
        run.Broken++;
        if (run.Broken == run.Tried && run.Broken >= EngineFailuresToStop)
            throw new InvalidOperationException(Loc.F($"글 읽는 모델이 돌지 않는다냥 — {error}"));
        return null;
    }

    /// <summary>작품 하나의 글을 읽어 한 줄을 만듦</summary>
    private SortItem ReadBook(ArtistBook book, bool held, FindRun run, CancellationToken ct)
    {
        var cache = run.Cache;
        var tally = new ReadTally();
        int failed = 0, readCount = 0;
        bool translated = run.Translated.Contains(book.Path);
        // 어차피 안 옮기는 작품(무검열·완료 자리, 결과가 얽힌 작품)·번역이 끝난 작품은 읽지 않게 했으면 안 읽음
        bool skip = (!ReadFixedZones && book.Zone is ArtistZone.Uncensored or ArtistZone.Done) || (!ReadHeld && held) || (!ReadTranslated && translated);
        if (!skip)
        {
            var pages = PagePicker.Spread(book.Pages.Count, PagesToRead);
            if (cache.Get(book, pages) is { } known) (tally, readCount) = known;
            else
            {
                foreach (int at in PagePicker.ReadOrder(pages.Count))
                {
                    ct.ThrowIfCancellationRequested();
                    if (ReadPage(run, book.PagePath(pages[at])) is { } counts) tally = tally.Add(counts);
                    else failed++;
                    readCount++;
                    // 두 쪽 넘게 읽었고 뚜렷하면 남은 쪽은 안 읽음 (쪽 하나에 몇 초)
                    if (readCount >= 2 && failed == 0 && LanguageJudge.Clear(tally)) break;
                }
                // 못 읽은 쪽이 있으면 다음에 다시 읽음
                if (failed == 0) cache.Put(book, pages, tally, readCount);
            }
        }
        var verdict = LanguageJudge.Judge(tally);
        // 못 읽은 쪽이 있으면 읽힌 쪽이 뚜렷해도 사용자가 봄
        if (failed > 0) verdict = verdict with { Sure = false };
        // 찬 자리: 앞 줄이 차지했거나, 앞 줄이 그 안쪽에 자리를 잡았거나(이 작품이 가면 그 줄을 삼킴), 디스크에 있음
        var (action, target, note) = SortPlanner.Decide(book, verdict, held, run.TranslatedDir,
            t => run.Claimed.ContainsKey(t) || run.Claimed.Keys.Any(c => FolderPaths.IsUnder(c, t)) || Directory.Exists(t) || File.Exists(t),
            dir => IsForeignBook(dir, book, run));
        return new SortItem(book, tally.Letters, readCount - failed, failed, verdict, action, target, note);
    }

    /// <summary>캐시 폴더 (설정 파일 옆 cache)</summary>
    private string CacheDir => CacheDirOverride ?? AppSettings.SidePath("cache");   // loc:none

    /// <summary>번역이 끝난 작품을 찾음 — 옮긴 작품을 주인 기록과 맞댈 때 드는 내용 지문은 캐시(sources.json)에 적어 다시 안 냄</summary>
    private HashSet<string> FindTranslated(ScanResult scan, string artist, CancellationToken ct)
    {
        var hashes = SourceHashes.Load(Path.Combine(CacheDir, "sources.json"), HashSourceOverride);   // loc:none
        try
        {
            var done = TranslatedBooks.Find(scan, ct, file =>
            {
                ct.ThrowIfCancellationRequested();   // 쪽마다 파일을 통째로 읽으니 사이사이 멈춤을 봄
                return hashes.Of(file);
            });
            // 번역 줄의 기록이 끝났다고 하고 결과물이 다 있는 작품도 끝난 작품 (글 없는 쪽이 많은 작품은 결과만으로는 못 가림)
            var log = QueueLog.Load(artist);
            done.UnionWith(scan.Books.Where(log.IsDone).Select(b => b.Path));
            // 기록이 덜 끝났다고 한 작품은 결과가 쪽마다 있어도 끝난 작품이 아님 (번역에 실패해 검열 제거만 저장된 쪽이 남음)
            done.ExceptWith(scan.Books.Where(log.IsUnfinished).Select(b => b.Path));
            return done;
        }
        finally
        {
            // 못 써도 찾기는 계속 감 (다음에 다시 낼 뿐)
            try { hashes.Save(artist); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
    }

    /// <summary>한꺼번에 지문을 뽑는 작품 수</summary>
    private static int Workers => Math.Clamp(Environment.ProcessorCount, 2, 8);

    /// <summary>쪽 지문의 캐시 파일 (읽은 것의 캐시와 같은 폴더)</summary>
    private string PrintsPath => Path.Combine(CacheDir, "pages.bin");   // loc:none

    /// <summary>줄마다 번역된 판·같은 작품 꼬리표를 붙임 (짝이 될 작품의 쪽 지문만 뽑음 — 캐시에 있으면 안 읽음)</summary>
    /// <param name="problems">지문 캐시를 못 쓰면 여기에 알림</param>
    /// <returns>꼬리표가 실린 줄들 (차례 그대로)</returns>
    /// <remarks>멈추면 그때까지 뽑은 지문을 캐시에 쓰고 던짐</remarks>
    private List<SortItem> NoteEditions(List<SortItem> items, FindRun run, List<string> problems, IProgress<SortProgress> progress, CancellationToken ct)
    {
        bool Done(SortItem i) => run.Translated.Contains(i.Book.Path);
        var takers = items.Where(i => EditionMatcher.Takes(i.Verdict.Language, i.Verdict.Sure, Done(i))).ToList();
        int raws = takers.Count(i => !Done(i) && i.Verdict.Language is BookLanguage.Japanese or BookLanguage.Chinese);
        // 짝이 될 수 없으면(미번역본이 없음, 또는 번역된 판 없이 미번역본 하나) 지문을 안 뽑고 번역이 끝난 작품만 표시
        if (raws == 0 || (takers.Count == raws && raws < 2))
            return [.. items.Select(i => Done(i) ? i with { Edition = new EditionNote(EditionKind.Translated, null) } : i)];

        var prints = FingerprintCache.Load(PrintsPath);
        var books = new EditionBook[takers.Count];
        int done = 0;
        try
        {
            Parallel.For(0, takers.Count, new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct }, n =>
            {
                books[n] = Fingerprint(takers[n], Done(takers[n]), prints, ct);
                int now = Interlocked.Increment(ref done);
                progress.Report(new SortProgress(Loc.F($"쪽 그림을 견주는 중이다냥… {now}/{takers.Count}편"), ReadShare + (100 - ReadShare) * now / takers.Count));
            });
            // 없어진 작품의 지문은 버림 (다 훑었을 때만 — 못 읽은 폴더가 있으면 안 보인 작품이 없어진 것이 아닐 수 있음)
            if (run.ScanClean) prints.Prune([run.Artist], run.Books);
        }
        finally
        {
            // 멈춰도 뽑은 만큼은 남김, 못 써도 찾기는 계속 감 (다음에 다시 뽑을 뿐)
            try { prints.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                problems.Add(Loc.F($"쪽 지문 캐시를 쓰지 못했다냥 — {ex.Message}"));
            }
        }
        var notes = EditionMatcher.Match(books);
        return [.. items.Select(i => notes.TryGetValue(i.Book.Path, out var note) ? i with { Edition = note } : i)];
    }

    /// <summary>작품 하나의 쪽 지문을 뽑고 캐시에 적어 둠 (못 읽는 형식의 쪽은 읽어 보지도 않음 — 그 쪽은 null이라 작품이 판정에서 빠짐)</summary>
    private EditionBook Fingerprint(SortItem item, bool translated, FingerprintCache prints, CancellationToken ct)
    {
        var book = item.Book;
        var hashes = new PageHash?[book.Pages.Count];
        var read = new List<(BookPage Page, PageHash Hash)>(book.Pages.Count);
        try
        {
            for (int p = 0; p < book.Pages.Count; p++)
            {
                ct.ThrowIfCancellationRequested();
                var page = book.Pages[p];
                if (BookScanner.IsUnreadablePage(page.Name)) continue;
                var hash = prints.Find(book.Path, page) ?? (HashPageOverride != null ? HashPageOverride(book.PagePath(p)) : PageHash.Read(book.PagePath(p)));
                hashes[p] = hash;
                if (hash != null) read.Add((page, hash));
            }
        }
        finally
        {
            // 멈춰도 이 작품에서 뽑은 쪽은 남김
            prints.Store(book.Path, read);
        }
        // 번역 줄에 들어갈 수 있는 작품인지: 완료 자리가 아니고 번역 줄이 받는 쪽이 있음
        bool queued = book.Zone != ArtistZone.Done && book.Pages.Any(p => ImgIo.IsImageFile(p.Name));
        return new EditionBook(book.Path, item.Verdict.Language, item.Verdict.Sure, EditionMatcher.IsUncensored(book), translated, hashes, queued);
    }

    /// <summary>입력: 가는 자리의 윗폴더 / 반환: 그 폴더가 이 작품과 남남인 작품(이 될 자리)인지 — 그 안으로 가면 같은 이름의 다른 작품과 섞임</summary>
    /// <remarks>이 작품의 바깥 작품이 가는(또는 앞서 간 — 기록으로 앎) 자리면 남남이 아님. 쪽이 없는 그냥 폴더는 작품이 아니라 안 가림</remarks>
    private static bool IsForeignBook(string dir, ArtistBook book, FindRun run)
    {
        // 이번에 다른 작품이 차지할 자리
        if (run.Claimed.TryGetValue(dir, out var source)) return !FolderPaths.IsUnder(book.Path, source);
        // 이미 그 자리에 있는 작품
        return run.Books.Contains(dir) && !(run.Origins.TryGetValue(dir, out var from) && FolderPaths.IsUnder(book.Path, from));
    }

    /// <summary>계획에서 사용자가 고른 줄을 옮김</summary>
    /// <param name="plan">찾기가 만든 계획</param>
    /// <param name="chosenBookPaths">옮길 작품 폴더들 (그 계획의 옮기는 줄이 아닌 것은 섞여 와도 건너뜀)</param>
    /// <param name="ct">멈춤 — 걸리면 던지지 않고 그때까지 옮긴 것을 돌려줌 (Stopped)</param>
    /// <returns>옮긴 것과 못 옮긴 줄 (한 줄의 실패가 다른 줄을 막지 않음 — 다만 바깥 작품이 안 옮겨지면 그 안쪽 작품도 둠)</returns>
    /// <remarks>옮기기 직전에 작가 폴더를 다시 훑어, 작품의 쪽이 찾았을 때 그대로이고 NekoManga 결과가 얽히지 않았고 자리가 비었을 때만 옮김.
    /// 기록은 끝에 한 번에 씀 (멈춰도 씀)</remarks>
    public SortOutcome Apply(SortPlan plan, IReadOnlyCollection<string> chosenBookPaths, CancellationToken ct)
    {
        var chosen = new HashSet<string>(chosenBookPaths, StringComparer.OrdinalIgnoreCase);
        var todo = plan.Items.Where(i => i.Moves && chosen.Contains(i.Book.Path)).ToList();
        var done = new List<MovedRecord>();
        var failed = new List<SortFailure>();
        if (todo.Count == 0) return new SortOutcome(done, failed);
        // 지금의 작품들 (찾은 뒤 바뀐 것을 가리려고)
        ScanResult scan;
        HeldSet held;
        try
        {
            scan = BookScanner.Scan(plan.Artist, ct);
            held = HeldBooks.Find(scan, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new SortOutcome(done, failed, null, Stopped: true); }
        var current = scan.Books.ToDictionary(b => b.Path, StringComparer.OrdinalIgnoreCase);
        var cache = LanguageCache.Load(CachePath);
        var prints = FingerprintCache.Load(PrintsPath);
        var queueLog = QueueLog.Load(plan.Artist);
        // 옮길 줄인 작품들과 이번에 옮긴 작품들 (안쪽 작품이 바깥 작품을 따라가는지 보려고)
        var movers = plan.Items.Where(i => i.Moves).ToList();
        var movedNow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? recordProblem = null;
        bool stopped = false;
        try
        {
            foreach (var item in todo)
            {
                // 멈춤이 걸리면 남은 줄은 두고 그때까지 옮긴 것을 돌려줌
                if (ct.IsCancellationRequested) { stopped = true; break; }
                try
                {
                    // 안쪽 작품이 바깥 작품이 갈 자리 안으로 가는데 바깥이 이번에 안 옮겨졌으면 안쪽만 보내지 않음 (바깥의 자리가 먼저 차서 다음부터 바깥을 못 옮김)
                    if (movers.Any(outer => FolderPaths.IsUnder(item.Book.Path, outer.Book.Path) && FolderPaths.IsUnder(item.Target!, outer.Target!) && !movedNow.Contains(outer.Book.Path)))
                        throw new IOException(Loc.T("바깥 작품이 옮겨지지 않아 같이 두었다냥 — 바깥 작품과 함께 옮겨 줘냥"));
                    var record = MoveItem(item, current, held);
                    done.Add(record);
                    movedNow.Add(item.Book.Path);
                    cache.Rename(record.From, record.To);
                    prints.Rename(record.From, record.To);
                    queueLog.Rename(record.From, record.To);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    failed.Add(new SortFailure(item, ex.Message));
                }
            }
        }
        finally
        {
            // 멈추거나 뜻밖의 예외여도 옮긴 것의 기록은 씀
            try { MovedLog.Append(plan.Artist, done); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                recordProblem = Loc.F($"옮겼지만 기록을 쓰지 못했다냥 — {ex.Message}");
            }
            cache.Save();
            // 지문 캐시·번역 줄의 기록을 못 써도 옮긴 것은 그대로 (다음 찾기가 다시 뽑고, 그 작품은 결과물이 없는 쪽부터 다시 돎)
            try { prints.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
            try { queueLog.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return new SortOutcome(done, failed, recordProblem, stopped);
    }

    /// <summary>줄 하나의 작품을 옮김</summary>
    /// <param name="current">방금 다시 훑은 작품들</param>
    /// <param name="held">방금 다시 본 붙든 작품들</param>
    /// <exception cref="IOException">찾은 뒤 바뀜·NekoManga 결과가 얽힘·그 자리에 같은 이름이 있음·경로가 너무 길어짐·파일이 잠김</exception>
    private MovedRecord MoveItem(SortItem item, Dictionary<string, ArtistBook> current, HeldSet held)
    {
        // 작품이 없어졌거나 쪽이 달라졌으면 읽은 언어를 못 믿음
        if (!current.TryGetValue(item.Book.Path, out var now) || !now.Pages.SequenceEqual(item.Book.Pages))
            throw new IOException(Loc.T("찾은 뒤에 작품이 바뀌었다냥 — 다시 찾아 줘냥"));
        // 찾은 뒤에 번역을 시작했으면 원고를 옮기지 않음
        if (held.Holds(item.Book.Path))
            throw new IOException(Loc.T("NekoManga 결과가 생긴 작품이라 옮기지 않는다냥"));
        var target = item.Target!;
        // 그 자리에 이미 있는 것은 덮지도 섞지도 않음 (바깥 작품이 안쪽 작품보다 먼저 옮겨져 안쪽의 자리는 늘 비어 있음)
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException(Loc.T("가는 자리에 같은 이름이 이미 있다냥 — 덮지 않는다냥"));
        return BookMover.MoveTo(item.Book, target, NowOverride?.Invoke() ?? DateTime.Now);
    }

    /// <summary>읽은 것의 캐시 파일 (설정 파일 옆 cache 폴더)</summary>
    private string CachePath => Path.Combine(CacheDir, "languages.json");   // loc:none

    /// <summary>쪽의 글을 읽는 함수를 돌려줌 (모델이 없으면 거절)</summary>
    private Func<string, LetterCounts?> ReaderOrRefuse()
    {
        if (ReadPageOverride != null) return ReadPageOverride;
        if (ReadingModels.Missing(settings).Count > 0)
            throw new InvalidOperationException(Loc.T("글 읽는 모델이 아직 없다냥 — 먼저 모델을 받아 줘냥"));
        // 읽기는 CPU로만 (다른 일과 그래픽카드를 안 다툼)
        _env ??= new OnnxEnv(ReadingModels.CpuSettings(settings));
        _reader ??= new PageTextReader(_env);
        return _reader.Read;
    }

    /// <summary>읽기 모델을 놓음</summary>
    public void Dispose()
    {
        _env?.Dispose();
        _env = null;
        _reader = null;
    }
}
