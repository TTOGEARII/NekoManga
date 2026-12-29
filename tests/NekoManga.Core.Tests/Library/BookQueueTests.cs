using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>BookQueue — 번역 줄의 차례·멈춤 규칙·기록. 작품 하나를 도는 일은 대역(쪽마다 정해 준 대로 답함)이라 모델·번역기 없이 돎.
/// 줄이 멈춰야 할 때 안 멈추면 번역기 한도를 헛되이 쓰고, 기록이 틀리면 끝난 쪽을 다시 돌거나 안 끝난 쪽을 건너뜀</summary>
public class BookQueueTests
{
    private sealed class Collect : IProgress<QueueProgress>
    {
        public readonly List<QueueProgress> Seen = [];
        public void Report(QueueProgress value) { lock (Seen) Seen.Add(value); }
    }

    private static readonly DateTime Now = new(2026, 12, 28, 22, 0, 0, DateTimeKind.Local);

    private static QueueBook Book(TempDir t, string name, int pages = 3, BookLanguage language = BookLanguage.Japanese)
    {
        var dir = MakeBook(t.At("작가", name), pages);
        return new QueueBook(Scan(t.At("작가")).Books.BookAt(dir), language);
    }

    /// <summary>대역: 돌린 쪽을 전부 번역한 것으로 답함 (fail에 든 쪽 이름은 실패)</summary>
    private static Func<BookJob, IProgress<BookStep>, CancellationToken, Task<BookRunResult>> AllDone(List<BookJob>? jobs = null, params string[] fail) => (job, step, ct) =>
    {
        jobs?.Add(job);
        var names = job.Files.Select(Path.GetFileName).ToList();
        var done = names.Where(n => !fail.Contains(n)).Select(n => n!).ToList();
        step.Report(new BookStep(names.Count, "끝", 100));
        return Task.FromResult(new BookRunResult(done.Count == names.Count ? BookRunState.Done : BookRunState.Partial, names.Count, done, names.Count - done.Count, 0, []));
    };

    private static BookQueue Queue(Func<BookJob, IProgress<BookStep>, CancellationToken, Task<BookRunResult>> run, AppSettings? user = null) =>
        new(user ?? new AppSettings()) { RunBook = run, NowOverride = () => Now };

    private static Task<QueueOutcome> Run(TempDir t, BookQueue queue, IReadOnlyList<QueueBook> books, Collect? progress = null, CancellationToken ct = default, bool titleAuto = false) =>
        queue.RunAsync(t.At("작가"), books, titleAuto, progress ?? new Collect(), ct);

    [Fact]
    public async Task Run_GoesInNaturalOrder_EachBookWithItsOwnSettings()
    {
        using var t = new TempDir();
        var ten = Book(t, "10권");
        var two = Book(t, "2권", language: BookLanguage.Chinese);
        var jobs = new List<BookJob>();

        var outcome = await Run(t, Queue(AllDone(jobs), new AppSettings { OutputRoot = @"D:\out", TranslateSource = "auto" }), [ten, two]);

        Assert.Equal([two.Book.Path, ten.Book.Path], jobs.Select(j => j.Book.Book.Path));
        Assert.Equal(["zh", "ja"], jobs.Select(j => j.Settings.TranslateSource));
        Assert.All(jobs, j => Assert.Equal("", j.Settings.OutputRoot));
        Assert.NotSame(jobs[0].Settings, jobs[1].Settings);
        Assert.Equal(3, jobs[0].Files.Count);
        Assert.False(outcome.Stopped);
        Assert.All(outcome.Books, b => Assert.Equal(BookRunState.Done, b.Result.State));
    }

    [Fact]
    public async Task Run_FinishedBook_IsRecorded()
    {
        using var t = new TempDir();
        var book = Book(t, "작품");

        await Run(t, Queue(AllDone()), [book]);

        var entry = QueueLog.Load(t.At("작가")).Get(book.Book.Path)!;
        Assert.Equal(("Done", 3, Now.ToString("o")), (entry.State, entry.Pages, entry.FinishedAt));
        Assert.Equal(["001.jpg", "002.jpg", "003.jpg"], entry.Done);
    }

    [Fact]
    public async Task Run_BookWithAFailedPage_IsPartial_AndTheNextBookStillRuns()
    {
        using var t = new TempDir();
        var a = Book(t, "가");
        var b = Book(t, "나");
        var jobs = new List<BookJob>();

        var outcome = await Run(t, Queue(AllDone(jobs, "002.jpg")), [a, b]);

        Assert.Equal(2, jobs.Count);
        Assert.Equal([BookRunState.Partial, BookRunState.Partial], outcome.Books.Select(x => x.Result.State));
        Assert.False(outcome.Stopped);
        var entry = QueueLog.Load(t.At("작가")).Get(a.Book.Path)!;
        Assert.Equal(("Partial", 2), (entry.State, entry.Done.Count));   // 실패한 쪽은 끝난 쪽으로 안 적음
    }

    [Fact]
    public async Task Run_BookThatCannotStart_StopsTheQueue_AndTellsWhy()
    {
        // 준비 단계의 오류(모델 없음·엔진이 안 뜸)는 다음 작품에서도 같음
        using var t = new TempDir();
        var a = Book(t, "가");
        var b = Book(t, "나");
        int calls = 0;

        var outcome = await Run(t, Queue((_, _, _) => { calls++; throw new InvalidOperationException("엔진이 안 뜬다"); }), [a, b]);

        Assert.Equal(1, calls);
        Assert.True(outcome.Stopped);
        Assert.Contains("엔진이 안 뜬다", outcome.StopReason);
        Assert.Equal([BookRunState.Failed, BookRunState.Waiting], outcome.Books.Select(x => x.Result.State));
        Assert.Null(QueueLog.Load(t.At("작가")).Get(a.Book.Path));
    }

    [Fact]
    public async Task Run_TwoBooksInARowWithNothingTranslated_StopsTheQueue()
    {
        // 번역기의 키·한도 문제로 보고 남은 작품을 헛되이 돌지 않음
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나"), Book(t, "다") };
        int calls = 0;
        Task<BookRunResult> Blocked(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(new BookRunResult(BookRunState.Partial, job.Files.Count, [], 0, job.Files.Count, []));
        }

        var outcome = await Run(t, Queue(Blocked), books);

        Assert.Equal(2, calls);
        Assert.True(outcome.Stopped);
        Assert.NotNull(outcome.StopReason);
        Assert.Equal(BookRunState.Waiting, outcome.Books[2].Result.State);
    }

    [Fact]
    public async Task Run_BooksWhoseOnlyFinishedPagesHadNoText_CountAsNothingTranslated()
    {
        // 번역기가 막혀도 글 없는 쪽(표지·제목 쪽·빈 쪽)은 끝남 — 그 쪽 때문에 '번역된 작품'으로 세면 줄이 영영 안 멈춤
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나"), Book(t, "다") };
        int calls = 0;
        Task<BookRunResult> CoverOnly(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(new BookRunResult(BookRunState.Partial, job.Files.Count, ["001.jpg"], job.Files.Count - 1, 0, [], Lettered: 0));
        }

        var outcome = await Run(t, Queue(CoverOnly), books);

        Assert.Equal(2, calls);
        Assert.True(outcome.Stopped);
        Assert.NotNull(outcome.StopReason);
    }

    [Fact]
    public async Task Run_BookWithNoTextAtAll_NeitherCountsNorClearsTheCount()
    {
        // 글이 하나도 없는 작품(그림집)은 번역기가 막혔다는 근거도 살아 있다는 근거도 아님
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나"), Book(t, "다"), Book(t, "라") };
        int calls = 0;
        Task<BookRunResult> BlockedArtBlocked(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            var names = job.Files.Select(f => Path.GetFileName(f)!).ToList();
            return Task.FromResult(calls++ == 1
                ? new BookRunResult(BookRunState.Done, names.Count, names, 0, 0, [], Lettered: 0)
                : new BookRunResult(BookRunState.Partial, names.Count, [], names.Count, 0, [], Lettered: 0));
        }

        var outcome = await Run(t, Queue(BlockedArtBlocked), books);

        Assert.Equal(3, calls);   // 막힘 · 그림집 · 막힘 → 멈춤
        Assert.True(outcome.Stopped);
        Assert.Equal(BookRunState.Waiting, outcome.Books[3].Result.State);
    }

    [Fact]
    public async Task Run_BookPartlyTranslatedElsewhere_NoRecord_IsRecordedDoneForEveryPage()
    {
        // 메인 창에서 앞쪽만 번역해 둔 작품: 줄은 결과물이 없는 쪽만 돌고, 기록은 작품 전체가 끝난 것으로 남아야 함
        // (이번에 돈 쪽만 적으면 다음 찾기가 '덜 끝남'으로 보고 이미 끝난 쪽까지 다시 번역함)
        using var t = new TempDir();
        var book = Book(t, "작품");
        TranslateInto(Path.Combine(book.Book.Path, "작품_neko"), book.Book.Path, skip: name => name == "003.jpg");
        var jobs = new List<BookJob>();

        await Run(t, Queue(AllDone(jobs)), [book]);

        Assert.Equal(["003.jpg"], jobs.Single().Files.Select(Path.GetFileName));
        var entry = QueueLog.Load(t.At("작가")).Get(book.Book.Path)!;
        Assert.Equal(("Done", 3), (entry.State, entry.Done.Count));
    }

    [Fact]
    public async Task Run_RecordWrittenBeforeThePagesChanged_IsNotCarriedOver()
    {
        // 기록 뒤에 쪽이 늘어난 작품: 옛 기록의 끝난 쪽이 아니라 결과물이 있는 쪽을 앞서 끝난 쪽으로 봄
        using var t = new TempDir();
        var book = Book(t, "작품");
        var log = QueueLog.Load(t.At("작가"));
        log.Put(book.Book, ["001.jpg"], BookRunState.Partial, Now, "ko");
        log.Save();
        TranslateInto(Path.Combine(book.Book.Path, "작품_neko"), book.Book.Path);   // 그 뒤에 메인 창에서 세 쪽을 다 번역함
        File.WriteAllBytes(Path.Combine(book.Book.Path, "004.jpg"), new byte[21]);   // 그리고 쪽이 하나 늘어남
        book = new QueueBook(Scan(t.At("작가")).Books.BookAt(book.Book.Path), book.Language);
        var jobs = new List<BookJob>();

        await Run(t, Queue(AllDone(jobs)), [book]);

        Assert.Equal(["004.jpg"], jobs.Single().Files.Select(Path.GetFileName));
        var entry = QueueLog.Load(t.At("작가")).Get(book.Book.Path)!;
        Assert.Equal(("Done", 4), (entry.State, entry.Done.Count));
    }

    [Fact]
    public async Task Run_StoppedBookThatHadResults_NoRecord_KeepsThosePagesAsDone()
    {
        using var t = new TempDir();
        var book = Book(t, "작품");
        TranslateInto(Path.Combine(book.Book.Path, "작품_neko"), book.Book.Path, skip: name => name != "001.jpg");
        Task<BookRunResult> StopsAtOnce(BookJob job, IProgress<BookStep> step, CancellationToken ct) =>
            Task.FromResult(new BookRunResult(BookRunState.Stopped, job.Files.Count, [], 0, 0, []));

        await Run(t, Queue(StopsAtOnce), [book]);

        var entry = QueueLog.Load(t.At("작가")).Get(book.Book.Path)!;
        Assert.Equal("Stopped", entry.State);
        Assert.Equal(["001.jpg"], entry.Done);
    }

    [Fact]
    public async Task Run_Jobs_CarryTheQueuesColorTagCallback()
    {
        using var t = new TempDir();
        var book = Book(t, "작품");
        var told = new List<string>();
        var jobs = new List<BookJob>();
        var queue = Queue(AllDone(jobs));
        queue.ColorRefTagsCached = told.Add;

        await Run(t, queue, [book]);

        jobs.Single().ColorTagsCached!("태그");
        Assert.Equal(["태그"], told);
    }

    [Fact]
    public async Task Run_EmptyBooksThatAreNotInARow_DoNotStopTheQueue()
    {
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나"), Book(t, "다"), Book(t, "라") };
        int calls = 0;
        Task<BookRunResult> EveryOther(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            bool empty = calls++ % 2 == 0;
            var done = empty ? [] : job.Files.Select(f => Path.GetFileName(f)!).ToList();
            return Task.FromResult(new BookRunResult(empty ? BookRunState.Partial : BookRunState.Done, job.Files.Count, done, 0, empty ? job.Files.Count : 0, []));
        }

        var outcome = await Run(t, Queue(EveryOther), books);

        Assert.Equal(4, calls);
        Assert.False(outcome.Stopped);
    }

    [Fact]
    public async Task Run_CalledOneBookAtATime_CountsOnAcrossTheCalls_AndStartsOverAfterStopping()
    {
        // 갤러리 창은 받는 대로 작품 하나씩 부름 — 부를 때마다 0부터 세면 번역기가 막혀도 영영 안 멈춤
        using var t = new TempDir();
        var books = Enumerable.Range(1, 6).Select(n => Book(t, $"{n}권")).ToList();
        bool works = false;
        var queue = Queue((job, _, _) => Task.FromResult(works
            ? new BookRunResult(BookRunState.Done, 3, ["001.jpg", "002.jpg", "003.jpg"], 0, 0, [])
            : new BookRunResult(BookRunState.Partial, 3, [], 0, 3, [])));
        async Task<QueueOutcome> One(int n) => await Run(t, queue, [books[n - 1]]);

        Assert.False((await One(1)).Stopped);
        var second = await One(2);
        Assert.True(second.Stopped);
        Assert.NotNull(second.StopReason);
        // 멈춘 뒤 사용자가 다시 시키면 처음부터 셈
        Assert.False((await One(3)).Stopped);
        works = true;
        Assert.False((await One(4)).Stopped);
        works = false;
        Assert.False((await One(5)).Stopped);   // 그사이 된 작품이 있으면 잇달은 것이 아님
        Assert.True((await One(6)).Stopped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Stopped_MarksThatBook_LeavesTheRestWaiting_AndKeepsWhatWasDone(bool throws)
    {
        using var t = new TempDir();
        var a = Book(t, "가");
        var b = Book(t, "나");
        using var cts = new CancellationTokenSource();
        Task<BookRunResult> StopMidway(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            cts.Cancel();
            if (throws) throw new OperationCanceledException(ct);
            return Task.FromResult(new BookRunResult(BookRunState.Stopped, 1, ["001.jpg"], 0, 0, []));
        }

        var outcome = await Run(t, Queue(StopMidway), [a, b], ct: cts.Token);

        Assert.True(outcome.Stopped);
        Assert.Null(outcome.StopReason);   // 사용자가 멈춘 것은 까닭을 안 적음
        Assert.Equal([BookRunState.Stopped, BookRunState.Waiting], outcome.Books.Select(x => x.Result.State));
        var entry = QueueLog.Load(t.At("작가")).Get(a.Book.Path);
        if (throws) Assert.Null(entry);   // 무엇이 끝났는지 모르면 안 적음 (다음에 결과물이 없는 쪽으로 가림)
        else Assert.Equal(("Stopped", 1), (entry!.State, entry.Done.Count));
    }

    [Fact]
    public async Task Run_AlreadyStopped_RunsNothing()
    {
        // 로그인 확인을 기다리는 사이에 멈춘 줄: 첫 작품도 시작하지 않음
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나") };
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var jobs = new List<BookJob>();

        var outcome = await Run(t, Queue(AllDone(jobs)), books, ct: cts.Token);

        Assert.Empty(jobs);
        Assert.True(outcome.Stopped);
        Assert.All(outcome.Books, b => Assert.Equal(BookRunState.Waiting, b.Result.State));
    }

    [Fact]
    public async Task Run_StoppedBetweenBooks_DoesNotStartTheNext()
    {
        // 작품이 끝난 바로 뒤에 멈춤: 그 작품은 끝난 대로 적히고 다음 작품은 시작하지 않음
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나") };
        using var cts = new CancellationTokenSource();
        var jobs = new List<BookJob>();
        Task<BookRunResult> DoneThenStop(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            var result = AllDone(jobs)(job, step, ct);
            cts.Cancel();
            return result;
        }

        var outcome = await Run(t, Queue(DoneThenStop), books, ct: cts.Token);

        Assert.Single(jobs);
        Assert.True(outcome.Stopped);
        Assert.Equal([BookRunState.Done, BookRunState.Waiting], outcome.Books.Select(x => x.Result.State));
        Assert.Equal("Done", QueueLog.Load(t.At("작가")).Get(books[0].Book.Path)!.State);
    }

    [Fact]
    public async Task Run_BookThatSaysItStopped_StopsTheQueue_EvenIfNobodyAsked()
    {
        // 작품을 도는 일이 '멈춤'을 돌려주면 줄은 다음 작품으로 가지 않음 (멈춤 신호를 따로 못 받았어도)
        using var t = new TempDir();
        var books = new[] { Book(t, "가"), Book(t, "나") };
        int calls = 0;
        Task<BookRunResult> Stops(BookJob job, IProgress<BookStep> step, CancellationToken ct)
        {
            calls++;
            return Task.FromResult(new BookRunResult(BookRunState.Stopped, job.Files.Count, ["001.jpg"], 0, 0, []));
        }

        var outcome = await Run(t, Queue(Stops), books);

        Assert.Equal(1, calls);
        Assert.True(outcome.Stopped);
        Assert.Equal([BookRunState.Stopped, BookRunState.Waiting], outcome.Books.Select(x => x.Result.State));
    }

    [Fact]
    public async Task Run_BookWhoseFolderIsGone_IsSkipped_AndTheQueueGoesOn()
    {
        using var t = new TempDir();
        var gone = Book(t, "가");
        var here = Book(t, "나");
        Directory.Delete(gone.Book.Path, true);
        var jobs = new List<BookJob>();

        var outcome = await Run(t, Queue(AllDone(jobs)), [gone, here]);

        Assert.Equal([here.Book.Path], jobs.Select(j => j.Book.Book.Path));
        Assert.Equal([BookRunState.Skipped, BookRunState.Done], outcome.Books.Select(x => x.Result.State));
        Assert.NotEmpty(outcome.Books[0].Result.Notes);
        Assert.False(outcome.Stopped);
    }

    [Fact]
    public async Task Run_SkippedBooks_DoNotCountTowardsStoppingTheQueue()
    {
        using var t = new TempDir();
        var a = Book(t, "가");
        var b = Book(t, "나");
        var c = Book(t, "다");
        Directory.Delete(a.Book.Path, true);
        Directory.Delete(b.Book.Path, true);
        var jobs = new List<BookJob>();

        var outcome = await Run(t, Queue(AllDone(jobs)), [a, b, c]);

        Assert.Single(jobs);
        Assert.False(outcome.Stopped);
    }

    [Fact]
    public async Task Run_PartlyDoneBook_RunsOnlyTheRest_AndTheRecordAddsUp()
    {
        using var t = new TempDir();
        var book = Book(t, "작품");
        await Run(t, Queue(AllDone(null, "002.jpg", "003.jpg")), [book]);
        var jobs = new List<BookJob>();

        await Run(t, Queue(AllDone(jobs)), [book]);

        Assert.Equal(["002.jpg", "003.jpg"], jobs.Single().Files.Select(Path.GetFileName));
        Assert.Equal(3, jobs.Single().AllFiles.Count);
        var entry = QueueLog.Load(t.At("작가")).Get(book.Book.Path)!;
        Assert.Equal(("Done", 3), (entry.State, entry.Done.Count));
    }

    [Fact]
    public async Task Run_RedoingAFinishedBook_ReplacesItsRecord()
    {
        // 다 끝난 작품을 다시 돌렸는데 이번에 실패한 쪽은 끝난 쪽이 아님 (옛 기록을 더하지 않음)
        using var t = new TempDir();
        var book = Book(t, "작품");
        await Run(t, Queue(AllDone()), [book]);

        await Run(t, Queue(AllDone(null, "002.jpg")), [book]);

        var entry = QueueLog.Load(t.At("작가")).Get(book.Book.Path)!;
        Assert.Equal(("Partial", 2), (entry.State, entry.Done.Count));
    }

    [Fact]
    public async Task Run_RecordThatCannotBeWritten_IsNoted_AndTheQueueGoesOn()
    {
        using var t = new TempDir();
        var a = Book(t, "가");
        var b = Book(t, "나");
        Directory.CreateDirectory(t.At("작가", ".nekoorg", "translated.json"));   // 기록 파일 자리에 폴더가 있어 못 씀

        var outcome = await Run(t, Queue(AllDone()), [a, b]);

        Assert.False(outcome.Stopped);
        Assert.All(outcome.Books, x => Assert.Equal(BookRunState.Done, x.Result.State));
        Assert.All(outcome.Books, x => Assert.NotEmpty(x.Result.Notes));
    }

    [Fact]
    public async Task Run_ReportsEachBook_Running_ItsSteps_ThenItsResult()
    {
        using var t = new TempDir();
        var a = Book(t, "가");
        var b = Book(t, "나", pages: 5);
        var progress = new Collect();

        await Run(t, Queue(AllDone()), [a, b], progress);

        var ofB = progress.Seen.Where(p => p.BookPath == b.Book.Path).ToList();
        Assert.Equal((1, 2, BookRunState.Running, 0, 5), (ofB[0].Index, ofB[0].Count, ofB[0].State, ofB[0].PagesDone, ofB[0].PagesTotal));
        Assert.Contains(ofB, p => p is { State: BookRunState.Running, PagesDone: 5, Percent: 100 });
        Assert.Equal((BookRunState.Done, 5), (ofB[^1].State, ofB[^1].Result!.Translated));
        Assert.Null(ofB[0].Result);
    }

    [Fact]
    public async Task Run_TitleAuto_ReachesTheBooksSettings_OnlyWhenTheUserHasItOn()
    {
        using var t = new TempDir();
        var book = Book(t, "작품");
        var on = new List<BookJob>();
        var off = new List<BookJob>();

        await Run(t, Queue(AllDone(on), new AppSettings { TitleAutoTranslate = true }), [book], titleAuto: true);
        await Run(t, Queue(AllDone(off), new AppSettings { TitleAutoTranslate = false }), [book], titleAuto: true);

        Assert.True(on.Single().Settings.TitleAutoOn);
        Assert.False(off.Single().Settings.TitleAutoOn);
    }

    [Fact]
    public async Task Run_NoBooks_IsAnEmptyOutcome()
    {
        using var t = new TempDir();
        Directory.CreateDirectory(t.At("작가"));

        var outcome = await Run(t, Queue(AllDone()), []);

        Assert.Empty(outcome.Books);
        Assert.False(outcome.Stopped);
    }
}
