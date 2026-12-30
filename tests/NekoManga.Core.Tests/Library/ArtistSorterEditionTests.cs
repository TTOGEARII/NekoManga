using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.HashTestHelpers;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>ArtistSorter의 번역된 판·같은 작품 꼬리표 — 언어를 읽은 뒤 쪽 지문을 뽑아 줄에 싣는 길. 읽기·지문은 대역(쪽 파일 이름의 번호가 그림 번호)이라 모델·그림 없이 돎.
/// 지문 캐시가 사용자 폴더를 건드리거나, 캐시가 깨졌다고 목록이 안 나오면 안 됨</summary>
public class ArtistSorterEditionTests
{
    private sealed class Collect : IProgress<SortProgress>
    {
        public readonly List<SortProgress> Seen = [];
        public void Report(SortProgress value) { lock (Seen) Seen.Add(value); }
    }

    /// <summary>읽기 대역: 작품 폴더 이름의 앞머리로 언어를 지어 줌</summary>
    private static LetterCounts? ByPrefix(string pagePath) => Path.GetFileName(Path.GetDirectoryName(pagePath)!).Split('-')[0] switch
    {
        "ko" => new LetterCounts(60, 5, 0, 5),
        "ja" => new LetterCounts(0, 60, 40, 0),
        "zh" => new LetterCounts(0, 0, 100, 0),
        "en" => new LetterCounts(0, 0, 0, 100),
        _ => new LetterCounts(),
    };

    /// <summary>지문 대역: 쪽 파일 이름의 번호가 그림 번호 (같은 번호 = 같은 그림, 작품마다 조금 고친 판)</summary>
    private static PageHash? ByNumber(string pagePath) =>
        Picture(int.Parse(Path.GetFileNameWithoutExtension(pagePath)), edit: Path.GetDirectoryName(pagePath)!.Length);

    /// <summary>그림 번호 from부터 count쪽인 작품</summary>
    private static string Work(string folder, int from = 1, int count = 20) =>
        MakeBook(folder, [.. Enumerable.Range(from, count).Select(i => $"{i:000}.jpg")]);

    /// <summary>작품 안의 결과 폴더에 모든 쪽의 결과와 주인 기록·식자 정보를 둠 (번역이 끝난 작품)</summary>
    private static void Translate(string book, Func<string, bool>? skip = null) =>
        TranslateInto(Path.Combine(book, Path.GetFileName(book) + "_neko"), book, skip: skip);

    private static ArtistSorter Sorter(TempDir t, List<string>? hashed = null, List<string>? reads = null, Func<string, PageHash?>? hash = null) =>
        new(new AppSettings { RuntimeRoot = t.At("runtime") })
        {
            CacheDirOverride = t.At("cache"),
            ReadPageOverride = p => { if (reads != null) lock (reads) reads.Add(p); return ByPrefix(p); },
            HashPageOverride = p => { if (hashed != null) lock (hashed) hashed.Add(p); return (hash ?? ByNumber)(p); },
        };

    private static async Task<SortPlan> Find(TempDir t, List<string>? hashed = null, List<string>? reads = null)
    {
        using var sorter = Sorter(t, hashed, reads);
        return await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
    }

    private static SortItem ItemAt(SortPlan plan, string path) => plan.Items.Single(i => string.Equals(i.Book.Path, path, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task Find_RawWithAKoreanEdition_IsNoted_AndStillMoves()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "번역", "ko-한국어판"));
        var other = Work(t.At("작가", "ja-다른 작품"), from: 500);

        var plan = await Find(t);

        Assert.Equal(new EditionNote(EditionKind.HasTranslation, korean), ItemAt(plan, raw).Edition);
        Assert.Equal(SortAction.Move, ItemAt(plan, raw).Action);   // 꼬리표는 옮기기를 안 바꿈
        Assert.Null(ItemAt(plan, korean).Edition);
        Assert.Null(ItemAt(plan, other).Edition);
    }

    [Fact]
    public async Task Find_TwoRawCopiesOfOneWork_TheLaterOneIsNotedAsTheSameWork()
    {
        using var t = new TempDir();
        var japanese = Work(t.At("작가", "ja-가"));
        var chinese = Work(t.At("작가", "zh-나"));

        var plan = await Find(t);

        Assert.Null(ItemAt(plan, japanese).Edition);
        Assert.Equal(new EditionNote(EditionKind.SameWork, japanese), ItemAt(plan, chinese).Edition);
    }

    [Fact]
    public async Task Find_UncensoredFolder_LeadsOverTheCensoredCopy()
    {
        using var t = new TempDir();
        var censored = Work(t.At("작가", "ja-검열판"));
        var uncensored = Work(t.At("작가", "무검열", "ja-무검열판"));

        var plan = await Find(t);

        Assert.Null(ItemAt(plan, uncensored).Edition);
        Assert.Equal(new EditionNote(EditionKind.SameWork, uncensored), ItemAt(plan, censored).Edition);
    }

    [Fact]
    public async Task Find_BookTranslatedByNekoManga_IsNoted_AndIsTheTranslationOfItsCopies()
    {
        using var t = new TempDir();
        var done = Work(t.At("작가", "무검열", "ja-끝난 작품"));
        Translate(done);
        var copy = Work(t.At("작가", "ja-검열판"));

        var plan = await Find(t);

        Assert.Equal(new EditionNote(EditionKind.Translated, null), ItemAt(plan, done).Edition);
        Assert.Equal(new EditionNote(EditionKind.HasTranslation, done), ItemAt(plan, copy).Edition);
    }

    [Fact]
    public async Task Find_TranslatedBook_IsNotRead_WhenAskedNotTo_ButIsStillNoted()
    {
        using var t = new TempDir();
        var done = Work(t.At("작가", "ja-끝난 작품"));
        Translate(done);
        var copy = Work(t.At("작가", "ja-검열판"));
        var reads = new List<string>();
        using var sorter = Sorter(t, reads: reads);
        sorter.ReadTranslated = false;

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.All(reads, r => Assert.StartsWith(copy, r));
        Assert.Equal(EditionKind.Translated, ItemAt(plan, done).Edition!.Kind);
        Assert.Equal(new EditionNote(EditionKind.HasTranslation, done), ItemAt(plan, copy).Edition);
    }

    [Fact]
    public async Task Find_TranslatedBookWithNothingToCompare_IsStillNoted()
    {
        // 견줄 짝이 없어 지문을 안 뽑는 폴더에서도 번역이 끝난 작품의 꼬리표는 붙음
        using var t = new TempDir();
        var done = Work(t.At("작가", "ja-끝난 작품"));
        Translate(done);
        var hashed = new List<string>();

        var plan = await Find(t, hashed);

        Assert.Empty(hashed);
        Assert.Equal(new EditionNote(EditionKind.Translated, null), ItemAt(plan, done).Edition);
    }

    [Fact]
    public async Task Find_HalfTranslatedBook_IsNotTranslated_AndIsRead()
    {
        // 결과가 일부만 있는 작품은 번역이 끝난 것이 아님 — 읽고(언어가 있어야 이어서 번역), 꼬리표 없음
        using var t = new TempDir();
        var half = Work(t.At("작가", "ja-반만"));
        Translate(half, skip: page => page == "020.jpg");
        var reads = new List<string>();
        using var sorter = Sorter(t, reads: reads);
        sorter.ReadTranslated = false;

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.NotEmpty(reads);
        Assert.Null(ItemAt(plan, half).Edition);
        Assert.Equal(BookLanguage.Japanese, ItemAt(plan, half).Verdict.Language);
    }

    [Fact]
    public async Task Find_NothingThatCouldPair_HashesNoPages()
    {
        // 미번역본 하나뿐(번역된 판 없음) · 한국어 작품뿐 · 영어 작품: 견줄 짝이 없으니 지문을 안 뽑음
        using var t = new TempDir();
        Work(t.At("작가", "ja-하나뿐"));
        Work(t.At("작가", "en-영어"), from: 300);
        var hashed = new List<string>();

        var plan = await Find(t, hashed);

        Assert.Empty(hashed);
        Assert.All(plan.Items, i => Assert.Null(i.Edition));
        Assert.False(File.Exists(t.At("cache", "pages.bin")));
    }

    [Fact]
    public async Task Find_OnlyBooksThatCanPair_AreHashed()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "ko-한국어판"));
        var english = Work(t.At("작가", "en-영어"), from: 300);
        var unsure = Work(t.At("작가", "none-글 없음"), from: 400);
        var hashed = new List<string>();

        await Find(t, hashed);

        Assert.Equal(40, hashed.Count);
        Assert.All(hashed, p => Assert.True(p.StartsWith(raw, StringComparison.Ordinal) || p.StartsWith(korean, StringComparison.Ordinal), p));
    }

    [Fact]
    public async Task Find_SecondRun_TakesTheFingerprintsFromTheCache()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "ko-한국어판"));
        await Find(t);
        var hashed = new List<string>();

        var plan = await Find(t, hashed);

        Assert.Empty(hashed);
        Assert.Equal(new EditionNote(EditionKind.HasTranslation, korean), ItemAt(plan, raw).Edition);
    }

    [Fact]
    public async Task Find_ChangedPage_IsHashedAgain_TheRestComesFromTheCache()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        Work(t.At("작가", "ko-한국어판"));
        await Find(t);
        File.WriteAllBytes(Path.Combine(raw, "007.jpg"), new byte[99]);
        var hashed = new List<string>();

        await Find(t, hashed);

        Assert.Equal([Path.Combine(raw, "007.jpg")], hashed);
    }

    [Fact]
    public async Task Find_UnreadablePageFormat_IsNotHashed_AndTheBookIsNotCompared()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        File.WriteAllBytes(Path.Combine(raw, "021.avif"), [1]);
        Work(t.At("작가", "ko-한국어판"));
        var hashed = new List<string>();

        var plan = await Find(t, hashed);

        Assert.DoesNotContain(hashed, p => p.EndsWith(".avif", StringComparison.Ordinal));
        Assert.All(plan.Items, i => Assert.Null(i.Edition));
    }

    [Fact]
    public async Task Find_CancelledWhileFingerprinting_KeepsWhatWasHashed()
    {
        using var t = new TempDir();
        Work(t.At("작가", "ja-원본"));
        Work(t.At("작가", "ko-한국어판"));
        using var cts = new CancellationTokenSource();
        int calls = 0;
        using (var sorter = Sorter(t, hash: p => { if (Interlocked.Increment(ref calls) == 25) cts.Cancel(); return ByNumber(p); }))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sorter.FindAsync(t.At("작가"), new Collect(), cts.Token));
        var hashed = new List<string>();

        await Find(t, hashed);

        Assert.InRange(hashed.Count, 1, 39);   // 멈추기 전에 뽑은 작품의 지문은 캐시에 남아 다시 안 뽑음
    }

    [Fact]
    public async Task Find_FingerprintCacheThatCannotBeWritten_StillGivesThePlan_AndSaysSo()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "ko-한국어판"));
        Directory.CreateDirectory(t.At("cache", "pages.bin"));   // 캐시 파일 자리에 폴더가 있어 못 씀

        var plan = await Find(t);

        Assert.Equal(new EditionNote(EditionKind.HasTranslation, korean), ItemAt(plan, raw).Edition);
        Assert.Single(plan.Problems);
    }

    [Fact]
    public async Task Find_BrokenFingerprintCache_IsThrownAway()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "ko-한국어판"));
        Directory.CreateDirectory(t.At("cache"));
        File.WriteAllBytes(t.At("cache", "pages.bin"), [1, 2, 3, 4, 5]);
        var hashed = new List<string>();

        var plan = await Find(t, hashed);

        Assert.Equal(40, hashed.Count);
        Assert.Equal(new EditionNote(EditionKind.HasTranslation, korean), ItemAt(plan, raw).Edition);
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public async Task Find_RawInTheDoneFolder_IsNotAReasonToSkipItsCopy()
    {
        // 완료 자리의 작품은 번역 줄에 안 들어감 — 그 판 때문에 새 판에 '같은 작품'이 붙으면 그 작품은 번역이 안 됨
        using var t = new TempDir();
        Work(t.At("작가", "완료", "ja-완료판"), count: 22);
        var fresh = Work(t.At("작가", "ja-새 판"));

        var plan = await Find(t);

        Assert.All(plan.Items, i => Assert.Null(i.Edition));
        Assert.Equal(SortAction.Move, ItemAt(plan, fresh).Action);
    }

    [Fact]
    public async Task Find_RawWithNoPageTheTranslatorTakes_IsNotAReasonToSkipItsCopy()
    {
        // 쪽이 전부 .gif인 작품은 번역 줄이 받을 쪽이 없음 — 그 판 때문에 다른 벌을 건너뛰지 않음
        using var t = new TempDir();
        MakeBook(t.At("작가", "ja-gif판"), [.. Enumerable.Range(1, 22).Select(i => $"{i:000}.gif")]);
        var fresh = Work(t.At("작가", "ja-새 판"));

        var plan = await Find(t);

        Assert.All(plan.Items, i => Assert.Null(i.Edition));
        Assert.Equal(SortAction.Move, ItemAt(plan, fresh).Action);
    }

    [Fact]
    public async Task Find_BookThatIsGone_IsDroppedFromTheFingerprintCache()
    {
        using var t = new TempDir();
        Work(t.At("작가", "ja-원본"));
        Work(t.At("작가", "ko-한국어판"));
        var gone = Work(t.At("작가", "ko-지울 작품"), from: 300);
        await Find(t);
        Assert.Equal(60, FingerprintCache.Load(t.At("cache", "pages.bin")).Count);
        Directory.Delete(gone, true);

        await Find(t);

        Assert.Equal(40, FingerprintCache.Load(t.At("cache", "pages.bin")).Count);   // 없어진 작품의 지문이 쌓이지 않음
    }

    [Fact]
    public async Task Find_TranslatedBookWhoseRecordsPointAtItsOldPlace_IsHashedOnce_ThenRemembered()
    {
        // 번역한 뒤 옮긴 작품: 주인 기록과 내용 지문으로 맞대는데, 찾을 때마다 모든 쪽을 다시 읽지 않음
        using var t = new TempDir();
        var done = Work(t.At("작가", "ja-끝난 작품"), count: 5);
        TranslateInto(Path.Combine(done, "ja-끝난 작품_neko"), done, sourceAs: page => Path.Combine(t.At("옛 자리"), Path.GetFileName(page)));
        var first = new List<string>();
        var second = new List<string>();
        using (var sorter = Sorter(t))
        {
            sorter.HashSourceOverride = file => { lock (first) first.Add(file); return NekoResults.HashOf(file); };
            var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
            Assert.Equal(EditionKind.Translated, ItemAt(plan, done).Edition!.Kind);
        }
        using (var sorter = Sorter(t))
        {
            sorter.HashSourceOverride = file => { lock (second) second.Add(file); return NekoResults.HashOf(file); };
            var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
            Assert.Equal(EditionKind.Translated, ItemAt(plan, done).Edition!.Kind);
        }

        Assert.Equal(5, first.Count);
        Assert.Empty(second);
    }

    [Fact]
    public async Task Apply_FingerprintCacheLockedAtTheEnd_StillReturnsWhatMoved()
    {
        // 옮긴 뒤 지문 캐시를 못 써도 옮긴 것은 그대로 알림 (못 알리면 창이 목록을 안 고치고 메인 창이 옮긴 것을 모름)
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "ko-한국어판"));
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        FileStream? held = null;
        // 옮기는 때에 다른 프로그램이 캐시 파일을 쥠
        sorter.NowOverride = () => { held ??= new FileStream(t.At("cache", "pages.bin"), FileMode.Open, FileAccess.Read, FileShare.None); return DateTime.Now; };
        try
        {
            var outcome = sorter.Apply(plan, [raw, korean], CancellationToken.None);

            Assert.Equal(2, outcome.Moved.Count);
            Assert.Empty(outcome.Failed);
        }
        finally { held?.Dispose(); }
    }

    [Fact]
    public async Task Find_BookTheQueueFinished_IsTranslated_ThoughFewOfItsPagesAreLettered()
    {
        // 글 없는 쪽이 많은 작품은 결과만으로는 끝났는지 못 가림 — 번역 줄의 기록이 끝났다고 하면 끝난 작품
        using var t = new TempDir();
        var book = Work(t.At("작가", "ja-화집"), count: 6);
        TranslateInto(Path.Combine(book, "ja-화집_neko"), book, letteredPages: 1);
        Assert.Null(ItemAt(await Find(t), book).Edition);   // 기록이 없으면 식자 정보가 모자라 끝난 것으로 안 봄
        var log = QueueLog.Load(t.At("작가"));
        log.Put(Scan(t.At("작가")).Books.BookAt(book), Directory.GetFiles(book).Select(f => Path.GetFileName(f)!), BookRunState.Done, DateTime.Now, "ko");
        log.Save();

        var plan = await Find(t);

        Assert.Equal(new EditionNote(EditionKind.Translated, null), ItemAt(plan, book).Edition);
    }

    [Fact]
    public async Task Find_BookTheQueueLeftUnfinished_IsNotTranslated_ThoughEveryPageHasAResult()
    {
        // 번역기가 막혀 뒤쪽이 검열 제거만 저장된 작품: 결과는 쪽마다 있고 식자 정보도 절반을 넘지만 번역 줄의 기록은 덜 끝났다고 함
        using var t = new TempDir();
        var book = Work(t.At("작가", "ja-막힌 작품"), count: 6);
        TranslateInto(Path.Combine(book, "ja-막힌 작품_neko"), book, letteredPages: 4);
        Assert.Equal(new EditionNote(EditionKind.Translated, null), ItemAt(await Find(t), book).Edition);   // 기록이 없으면 끝난 작품으로 보임
        var log = QueueLog.Load(t.At("작가"));
        log.Put(Scan(t.At("작가")).Books.BookAt(book), ["001.jpg", "002.jpg", "003.jpg", "004.jpg"], BookRunState.Partial, DateTime.Now, "ko");
        log.Save();

        var plan = await Find(t);

        Assert.Null(ItemAt(plan, book).Edition);
    }

    [Fact]
    public async Task Find_UnfinishedRecordForADifferentPageCount_IsIgnored()
    {
        // 기록을 쓴 뒤에 작품의 쪽이 바뀌었으면 그 기록을 안 믿고 결과만으로 가림 (안 그러면 다 번역된 작품이 통째로 다시 돎)
        using var t = new TempDir();
        var book = Work(t.At("작가", "ja-바뀐 작품"), count: 6);
        var log = QueueLog.Load(t.At("작가"));
        log.Put(Scan(t.At("작가")).Books.BookAt(book), ["001.jpg"], BookRunState.Partial, DateTime.Now, "ko");
        log.Save();
        File.WriteAllBytes(Path.Combine(book, "007.jpg"), new byte[17]);   // 쪽이 늘어남
        Translate(book);   // 그 뒤에 메인 창에서 전부 번역함

        var plan = await Find(t);

        Assert.Equal(new EditionNote(EditionKind.Translated, null), ItemAt(plan, book).Edition);
    }

    [Fact]
    public async Task Apply_MovedBook_KeepsItsQueueRecord()
    {
        // 멈춘 작품(결과가 아직 없음)을 옮겨도 기록이 새 자리를 따라가 다음에 남은 쪽부터 함
        using var t = new TempDir();
        var book = Work(t.At("작가", "ja-멈춘 작품"), count: 4);
        var log = QueueLog.Load(t.At("작가"));
        log.Put(Scan(t.At("작가")).Books.BookAt(book), ["001.jpg"], BookRunState.Stopped, DateTime.Now, "ko");
        log.Save();
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.Single(sorter.Apply(plan, [book], CancellationToken.None).Moved);

        var after = QueueLog.Load(t.At("작가"));
        Assert.Null(after.Get(book));
        Assert.Equal(["001.jpg"], after.Get(t.At("작가", "미번역", "일본어", "ja-멈춘 작품"))!.Done);
    }


    [Fact]
    public void QueueLog_FileHeldWhileLoading_KeepsTheOtherBooksWhenItSaves()
    {
        // 읽는 순간 기록 파일이 쥐여 있으면(동기화·백신) 빈 기록으로 시작함 — 그대로 저장하면 다른 작품의 기록이 다 사라졌음
        using var t = new TempDir();
        var first = Work(t.At("작가", "ja-먼저 끝난 작품"), count: 2);
        var second = Work(t.At("작가", "ja-이번 작품"), count: 2);
        var books = Scan(t.At("작가")).Books;
        var log = QueueLog.Load(t.At("작가"));
        log.Put(books.BookAt(first), ["001.jpg", "002.jpg"], BookRunState.Done, DateTime.Now, "ko");
        log.Save();
        var file = Path.Combine(t.At("작가"), ArtistNames.RecordFolder, QueueLog.FileName);

        QueueLog held;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            held = QueueLog.Load(t.At("작가"));
            Assert.Null(held.Get(first));   // 못 읽은 채로 시작
            held.Put(books.BookAt(second), ["001.jpg"], BookRunState.Partial, DateTime.Now, "ko");
            Assert.ThrowsAny<IOException>(held.Save);   // 아직 쥐여 있으면 덮지 않고 던짐
        }
        held.Save();   // 풀린 뒤에는 디스크의 기록과 합쳐 씀

        var after = QueueLog.Load(t.At("작가"));
        Assert.Equal(["001.jpg", "002.jpg"], after.Get(first)!.Done);
        Assert.Equal(["001.jpg"], after.Get(second)!.Done);
    }

    [Fact]
    public async Task Find_MatchEditionsOff_HashesNothing()
    {
        using var t = new TempDir();
        Work(t.At("작가", "ja-원본"));
        Work(t.At("작가", "ko-한국어판"));
        var hashed = new List<string>();
        using var sorter = Sorter(t, hashed);
        sorter.MatchEditions = false;

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.Empty(hashed);
        Assert.All(plan.Items, i => Assert.Null(i.Edition));
    }

    [Fact]
    public async Task Find_ReportsTheFingerprintPhase_AfterTheReading()
    {
        using var t = new TempDir();
        Work(t.At("작가", "ja-원본"));
        Work(t.At("작가", "ko-한국어판"));
        var progress = new Collect();
        using var sorter = Sorter(t);

        await sorter.FindAsync(t.At("작가"), progress, CancellationToken.None);

        var reading = progress.Seen.Where(p => p.Read != null).ToList();
        Assert.Equal(2, reading.Count);
        Assert.All(reading, p => Assert.InRange(p.Percent, 0.1, 80));   // 읽기는 앞의 여든
        Assert.Contains(progress.Seen, p => p.Read == null && p.Percent is > 80 and < 100.1 && p.Message.Contains("2/2"));
        Assert.Equal(100, progress.Seen[^1].Percent);
    }

    [Fact]
    public async Task Apply_MovedBook_KeepsItsFingerprints()
    {
        using var t = new TempDir();
        var raw = Work(t.At("작가", "ja-원본"));
        var korean = Work(t.At("작가", "ko-한국어판"));
        using (var sorter = Sorter(t))
        {
            var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
            Assert.Equal(2, sorter.Apply(plan, [raw, korean], CancellationToken.None).Moved.Count);
        }
        var hashed = new List<string>();

        var again = await Find(t, hashed);

        Assert.Empty(hashed);   // 옮긴 작품의 지문은 새 자리로 따라감
        Assert.Equal(EditionKind.HasTranslation, ItemAt(again, t.At("작가", "미번역", "일본어", "ja-원본")).Edition!.Kind);
    }
}
