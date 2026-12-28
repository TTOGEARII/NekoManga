using System.Text.Json;
using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>ArtistSorter — 작가 폴더의 작품마다 글을 읽어 갈 자리를 정하고(찾기), 고른 줄을 옮김(옮기기). 읽기는 대역(폴더 이름 앞머리로 글자 수를 지어 줌)이라 모델·그림 없음.
/// 찾기가 무엇이든 옮기거나, 옮기기가 덮거나 반만 옮기면 사용자의 작품이 상함</summary>
public class ArtistSorterTests
{
    /// <summary>진행 보고를 부른 자리에서 바로 모음 (Progress&lt;T&gt;는 늦게 옴)</summary>
    private sealed class Collect : IProgress<SortProgress>
    {
        public readonly List<SortProgress> Seen = [];
        public void Report(SortProgress value) { lock (Seen) Seen.Add(value); }
    }

    /// <summary>읽기 대역: 작품 폴더 이름의 앞머리로 쪽의 글자 수를 지어 줌 (bad-는 못 읽은 쪽)</summary>
    private static LetterCounts? ByPrefix(string pagePath) => Path.GetFileName(Path.GetDirectoryName(pagePath)!).Split('-')[0] switch
    {
        "ko" => new LetterCounts(60, 5, 0, 5),
        "ja" => new LetterCounts(0, 60, 40, 0),
        "zh" => new LetterCounts(0, 0, 100, 0),
        "en" => new LetterCounts(0, 0, 0, 100),
        "mix" => new LetterCounts(10, 45, 45, 0),
        "none" => new LetterCounts(),
        "bad" => null,
        var other => throw new InvalidOperationException("시험의 작품 이름 앞머리를 모름: " + other),
    };

    private static ArtistSorter Sorter(TempDir t, List<string>? reads = null, Func<string, LetterCounts?>? read = null) =>
        new(new AppSettings { RuntimeRoot = t.At("runtime") })
        {
            CacheDirOverride = t.At("cache"),
            NowOverride = () => new DateTime(2026, 12, 28, 10, 20, 30, DateTimeKind.Local),
            ReadPageOverride = path =>
            {
                if (reads != null) lock (reads) reads.Add(path);
                return (read ?? ByPrefix)(path);
            },
        };

    private static async Task<SortPlan> Find(TempDir t, List<string>? reads = null, Collect? progress = null)
    {
        using var sorter = Sorter(t, reads);
        return await sorter.FindAsync(t.At("작가"), progress ?? new Collect(), CancellationToken.None);
    }

    private static SortItem ItemAt(SortPlan plan, string path) => plan.Items.Single(i => string.Equals(i.Book.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>폴더 아래의 모든 파일·폴더와 수정 시각 (찾기가 아무것도 안 바꿨는지 보려고)</summary>
    private static string[] Snapshot(string dir) =>
        [.. Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(p => $"{p}|{File.GetLastWriteTimeUtc(p).Ticks}|{(File.Exists(p) ? new FileInfo(p).Length : -1)}")];

    // ── 찾기 ──

    [Fact]
    public async Task Find_MixedLooseBooks_PlansEachByLanguage()
    {
        using var t = new TempDir();
        var ko = MakeBook(t.At("작가", "ko-A"), 5);
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        var zh = MakeBook(t.At("작가", "zh-C"), 5);
        var en = MakeBook(t.At("작가", "en-D"), 5);
        var none = MakeBook(t.At("작가", "none-E"), 5);
        var mix = MakeBook(t.At("작가", "mix-F"), 5);

        var plan = await Find(t);

        Assert.Equal(t.At("작가"), plan.Artist);
        Assert.Equal((SortAction.Move, t.At("작가", "번역", "ko-A"), BookLanguage.Korean), (ItemAt(plan, ko).Action, ItemAt(plan, ko).Target, ItemAt(plan, ko).Verdict.Language));
        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "일본어", "ja-B")), (ItemAt(plan, ja).Action, ItemAt(plan, ja).Target));
        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "중국어", "zh-C")), (ItemAt(plan, zh).Action, ItemAt(plan, zh).Target));
        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "영어", "en-D")), (ItemAt(plan, en).Action, ItemAt(plan, en).Target));
        Assert.Equal((SortAction.Leave, SortNote.Unsure, BookLanguage.Unknown), (ItemAt(plan, none).Action, ItemAt(plan, none).Note, ItemAt(plan, none).Verdict.Language));
        Assert.Equal((SortAction.Leave, SortNote.Unsure, BookLanguage.Japanese), (ItemAt(plan, mix).Action, ItemAt(plan, mix).Note, ItemAt(plan, mix).Verdict.Language));
        Assert.Equal(4, plan.Moves.Count());
        Assert.False(plan.LooksLikeCollection);
        Assert.False(plan.ArtistHasPages);
    }

    [Fact]
    public async Task Find_WritesNothingButTheCache()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "ko-A"), 5);
        MakeBook(t.At("작가", "ja-B"), 5);
        MakeBook(t.At("작가", "미번역", "ja-C"), 5);
        var before = Snapshot(t.At("작가"));

        await Find(t);

        Assert.Equal(before, Snapshot(t.At("작가")));
        Assert.True(File.Exists(t.At("cache", "languages.json")));
    }

    [Fact]
    public async Task Find_UnreadablePage_MakesTheBookUnsure_AndIsNotCached()
    {
        using var t = new TempDir();
        var bad = MakeBook(t.At("작가", "bad-A"), 3);
        var reads = new List<string>();

        var plan = await Find(t, reads);

        var item = ItemAt(plan, bad);
        Assert.Equal((SortAction.Leave, SortNote.Unsure, 3, 0), (item.Action, item.Note, item.PagesFailed, item.PagesRead));
        Assert.False(item.Verdict.Sure);
        int first = reads.Count;
        await Find(t, reads);
        Assert.Equal(first * 2, reads.Count);   // 못 읽은 쪽이 있던 작품은 다음에 다시 읽음
    }

    [Fact]
    public async Task Find_OneUnreadablePage_IsUnsure_EvenWhenTheRestIsClear()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-A"), 8);
        using var sorter = Sorter(t, read: path => path.EndsWith("001.jpg", StringComparison.Ordinal) ? null : ByPrefix(path));

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var item = ItemAt(plan, ja);
        Assert.Equal((BookLanguage.Japanese, false, SortNote.Unsure, 1), (item.Verdict.Language, item.Verdict.Sure, item.Note, item.PagesFailed));
    }

    [Fact]
    public async Task Find_StopsEarly_WhenClear()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "ja-A"), 20);
        var reads = new List<string>();

        var plan = await Find(t, reads);

        Assert.Equal(2, reads.Count);   // 두 쪽에서 뚜렷해 남은 여섯 쪽은 안 읽음
        Assert.Equal(2, plan.Items[0].PagesRead);
        Assert.NotEqual("001.jpg", Path.GetFileName(reads[0]));   // 표지는 안 읽음
    }

    [Fact]
    public async Task Find_SecondRun_ReadsFromTheCache()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "ja-A"), 5);
        MakeBook(t.At("작가", "ko-B"), 5);
        await Find(t);
        var reads = new List<string>();

        var plan = await Find(t, reads);

        Assert.Empty(reads);
        Assert.Equal(2, plan.Moves.Count());
        Assert.All(plan.Items, i => Assert.True(i.PagesRead > 0));
    }

    [Fact]
    public async Task Find_HeldBook_IsReadButLeft()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-A"), 5);
        MakeBook(Path.Combine(ja, "ja-A_neko"), "001.png");

        var item = ItemAt(await Find(t), ja);

        Assert.Equal((SortAction.Leave, SortNote.Held, null), (item.Action, item.Note, item.Target));
        Assert.Equal(new LanguageVerdict(BookLanguage.Japanese, true), item.Verdict);   // 번역 줄이 언어를 알게 읽기는 함
    }

    [Fact]
    public async Task Find_FixedZones_AreLeft_AndReadOnlyWhenAsked()
    {
        using var t = new TempDir();
        var done = MakeBook(t.At("작가", "완료", "ja-A"), 5);
        var uncensored = MakeBook(t.At("작가", "무검열", "ja-B"), 5);
        var reads = new List<string>();
        using var sorter = Sorter(t, reads);

        var read = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.All([ItemAt(read, done), ItemAt(read, uncensored)], i => Assert.Equal((SortAction.Leave, SortNote.FixedZone, BookLanguage.Japanese), (i.Action, i.Note, i.Verdict.Language)));
        Assert.NotEmpty(reads);

        // 읽지 않게 하면 그 자리의 작품은 글을 안 읽음 (정리만 할 때 — 시간을 아낌)
        using var t2 = new TempDir();
        MakeBook(t2.At("작가", "완료", "ja-A"), 5);
        var reads2 = new List<string>();
        using var quick = Sorter(t2, reads2);
        quick.ReadFixedZones = false;

        var skipped = await quick.FindAsync(t2.At("작가"), new Collect(), CancellationToken.None);

        Assert.Empty(reads2);
        Assert.Equal((SortAction.Leave, SortNote.FixedZone, 0), (skipped.Items[0].Action, skipped.Items[0].Note, skipped.Items[0].PagesRead));
    }

    [Fact]
    public async Task Find_TwoBooksForOneTarget_SecondIsACollision()
    {
        // 바로 아래의 ja-A와 미번역\ja-A가 둘 다 미번역\일본어\ja-A로 감 — 먼저 온 것만 옮길 줄
        using var t = new TempDir();
        var loose = MakeBook(t.At("작가", "ja-A"), 5);
        var raw = MakeBook(t.At("작가", "미번역", "ja-A"), 4);

        var plan = await Find(t);

        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "일본어", "ja-A")), (ItemAt(plan, loose).Action, ItemAt(plan, loose).Target));
        Assert.Equal((SortAction.Leave, SortNote.Collision), (ItemAt(plan, raw).Action, ItemAt(plan, raw).Note));
    }

    [Fact]
    public async Task Find_TargetAlreadyOnDisk_IsACollision()
    {
        using var t = new TempDir();
        var loose = MakeBook(t.At("작가", "ko-A"), 5);
        MakeBook(t.At("작가", "번역", "ko-A"), 3);

        var plan = await Find(t);

        Assert.Equal((SortAction.Leave, SortNote.Collision), (ItemAt(plan, loose).Action, ItemAt(plan, loose).Note));
        Assert.Equal(SortAction.Stay, ItemAt(plan, t.At("작가", "번역", "ko-A")).Action);
    }

    [Fact]
    public async Task Find_UsesAnExistingTranslatedAlias()
    {
        using var t = new TempDir();
        var ko = MakeBook(t.At("작가", "ko-A"), 5);
        Directory.CreateDirectory(t.At("작가", "번역완료"));

        Assert.Equal(t.At("작가", "번역완료", "ko-A"), ItemAt(await Find(t), ko).Target);
    }

    [Fact]
    public async Task Find_ReportsEachBookAsItIsRead()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "ja-A"), 5);
        MakeBook(t.At("작가", "ko-B"), 5);
        MakeBook(t.At("작가", "none-C"), 5);
        var progress = new Collect();

        var plan = await Find(t, progress: progress);

        var read = progress.Seen.Where(p => p.Read != null).Select(p => p.Read!).ToList();
        Assert.Equal(plan.Items, read);                       // 작품마다 한 번, 계획의 줄 그대로
        Assert.Equal(100, progress.Seen[^1].Percent);
    }

    [Fact]
    public async Task Find_Cancelled_KeepsWhatWasRead()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "ja-A"), 5);
        MakeBook(t.At("작가", "ja-B"), 5);
        using var cts = new CancellationTokenSource();
        var reads = new List<string>();
        using (var sorter = Sorter(t, reads, path =>
               {
                   // 둘째 작품의 첫 쪽을 읽는 사이에 멈춤
                   if (path.Contains("ja-B", StringComparison.Ordinal)) cts.Cancel();
                   return ByPrefix(path);
               }))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sorter.FindAsync(t.At("작가"), new Collect(), cts.Token));

        var again = new List<string>();
        await Find(t, again);

        Assert.DoesNotContain(again, p => p.Contains("ja-A", StringComparison.Ordinal));   // 읽어 둔 것은 캐시에 남음
        Assert.Contains(again, p => p.Contains("ja-B", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Find_CollectionRoot_IsFlagged()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "작가X", "미번역", "ja-A"), 5);
        MakeBook(t.At("작가", "작가Y", "ja-B"), 5);
        MakeBook(t.At("작가", "작가Y", "ko-C"), 5);

        Assert.True((await Find(t)).LooksLikeCollection);
    }

    [Fact]
    public async Task Find_ArtistFolderThatIsABook_IsFlagged()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가"), 5);

        var plan = await Find(t);

        Assert.True(plan.ArtistHasPages);
        Assert.Empty(plan.Items);
    }

    [Fact]
    public async Task Find_MissingFolderOrModels_Refuses()
    {
        using var t = new TempDir();
        using (var sorter = Sorter(t))
            await Assert.ThrowsAsync<InvalidOperationException>(() => sorter.FindAsync(t.At("없는 폴더"), new Collect(), CancellationToken.None));

        // 읽기 대역이 없고 런타임이 비어 있으면 모델이 없다고 거절 (아무것도 안 훑음)
        MakeBook(t.At("작가", "ja-A"), 5);
        using var real = new ArtistSorter(new AppSettings { RuntimeRoot = t.At("runtime") }) { CacheDirOverride = t.At("cache") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => real.FindAsync(t.At("작가"), new Collect(), CancellationToken.None));
    }

    [Theory]
    [InlineData("미번역")]
    [InlineData("번역완")]
    [InlineData("무수정")]
    [InlineData("완료")]
    [InlineData("중복")]
    [InlineData("학습")]
    [InlineData("일본어")]
    [InlineData("영어")]
    [InlineData(".nekoorg")]
    public async Task Find_PickedFolderIsOneOfTheSortFolders_Refuses(string name)
    {
        // 작가 폴더 안의 자리 폴더를 고르면 그 안에 미번역\일본어가 또 생김 — 읽기 전에 거절
        using var t = new TempDir();
        MakeBook(t.At("작가", name, "ja-A"), 5);
        var reads = new List<string>();
        using var sorter = Sorter(t, reads);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sorter.FindAsync(t.At("작가", name), new Collect(), CancellationToken.None));

        Assert.Contains(name, ex.Message);
        Assert.Empty(reads);
    }

    [Fact]
    public async Task Find_TargetIsAnExistingFile_IsACollision()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-A"), 5);
        Directory.CreateDirectory(t.At("작가", "미번역", "일본어"));
        File.WriteAllBytes(t.At("작가", "미번역", "일본어", "ja-A"), [1]);   // 가는 자리에 같은 이름의 파일

        var item = ItemAt(await Find(t), ja);

        Assert.Equal((SortAction.Leave, null, SortNote.Collision), (item.Action, item.Target, item.Note));
    }

    [Fact]
    public async Task Find_HeldBook_IsNotRead_WhenAskedNotTo()
    {
        using var t = new TempDir();
        var held = MakeBook(t.At("작가", "ja-A"), 5);
        MakeBook(Path.Combine(held, "ja-A_neko"), "001.png");
        var free = MakeBook(t.At("작가", "ja-B"), 5);
        var reads = new List<string>();
        using var sorter = Sorter(t, reads);
        sorter.ReadHeld = false;

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        // 어차피 못 옮기는 작품에 읽는 시간을 안 씀
        Assert.All(reads, r => Assert.StartsWith(free, r));
        Assert.Equal((SortAction.Leave, SortNote.Held, 0), (ItemAt(plan, held).Action, ItemAt(plan, held).Note, ItemAt(plan, held).PagesRead));
        Assert.Equal(SortAction.Move, ItemAt(plan, free).Action);
    }

    [Fact]
    public async Task Find_ReaderFailsOnEveryPageFromTheStart_StopsAndTellsWhy()
    {
        // 읽기 모델이 통째로 고장이면 모든 작품을 '확인 필요'로 채우지 않고 까닭을 알림
        using var t = new TempDir();
        MakeBook(t.At("작가", "ja-A"), 5);
        MakeBook(t.At("작가", "ja-B"), 5);
        var reads = new List<string>();
        using var sorter = Sorter(t, reads, _ => throw new InvalidOperationException("모델이 깨졌다"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None));

        Assert.Contains("모델이 깨졌다", ex.Message);
        Assert.Equal(ArtistSorter.EngineFailuresToStop, reads.Count);   // 몇 쪽만 해 보고 멈춤
    }

    [Fact]
    public async Task Find_ReaderFailsOnce_AfterItWorked_IsJustAnUnreadablePage()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "ja-A"), 5);
        var b = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t, null, p => p.StartsWith(b, StringComparison.Ordinal) ? throw new InvalidOperationException("이 쪽만") : ByPrefix(p));

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.Equal(SortAction.Move, ItemAt(plan, a).Action);
        Assert.Equal((SortAction.Leave, SortNote.Unsure), (ItemAt(plan, b).Action, ItemAt(plan, b).Note));
    }

    [Fact]
    public async Task Find_ReaderFailsOnEveryPage_IsNoticed_EvenWhenTheFirstPageIsABrokenImage()
    {
        // 첫 쪽이 깨진 그림(읽기가 null)이어도 그 뒤로 읽기 오류만 이어지면 모델의 고장 — 깨진 그림 하나가 고장을 가리지 않음
        using var t = new TempDir();
        var broken = MakeBook(t.At("작가", "bad-가"), 1);
        MakeBook(t.At("작가", "ja-나"), 5);
        using var sorter = Sorter(t, null, p => p.StartsWith(broken, StringComparison.Ordinal) ? null : throw new InvalidOperationException("모델이 깨졌다"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None));

        Assert.Contains("모델이 깨졌다", ex.Message);
    }

    [Fact]
    public async Task Find_UnreadableImagesFromTheStart_DoNotStopTheFind()
    {
        // 그림이 깨진 것(읽기가 null)은 모델 고장이 아님 — 그 작품만 확인 필요
        using var t = new TempDir();
        var bad = MakeBook(t.At("작가", "bad-A"), 5);
        var ja = MakeBook(t.At("작가", "ja-B"), 5);

        var plan = await Find(t);

        Assert.Equal(SortNote.Unsure, ItemAt(plan, bad).Note);
        Assert.Equal(SortAction.Move, ItemAt(plan, ja).Action);
    }

    [Fact]
    public async Task Find_BookThatWouldLandInsideAnotherMovingBook_IsACollision()
    {
        // 미번역\히-시리즈(작품)가 미번역\일본어\히-시리즈로 가는데, 섞인 히-시리즈\1권(다른 폴더의 것)이 그 안으로 들어가면 섞임
        using var t = new TempDir();
        var zoned = MakeBook(t.At("작가", "미번역", "히-시리즈"), 5);   // 이름 차례로 이쪽이 먼저 읽힘
        var inner = MakeBook(t.At("작가", "히-시리즈", "1권"), 4);
        using var sorter = Sorter(t, null, _ => new LetterCounts(0, 60, 40, 0));

        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "일본어", "히-시리즈")), (ItemAt(plan, zoned).Action, ItemAt(plan, zoned).Target));
        Assert.Equal((SortAction.Leave, null, SortNote.Collision), (ItemAt(plan, inner).Action, ItemAt(plan, inner).Target, ItemAt(plan, inner).Note));
    }

    [Fact]
    public async Task Find_BookWhoseTargetWouldSwallowAnotherBooksSpot_IsACollision()
    {
        // 차례가 거꾸로여도 마찬가지: 섞인 ja-시리즈\ja-1권이 먼저 미번역\일본어\ja-시리즈\ja-1권을 차지하면, 미번역\ja-시리즈(작품)는 그 윗자리로 못 감
        using var t = new TempDir();
        var zoned = MakeBook(t.At("작가", "미번역", "ja-시리즈"), 5);
        var inner = MakeBook(t.At("작가", "ja-시리즈", "ja-1권"), 4);   // 이름 차례로 이쪽이 먼저 읽힘

        var plan = await Find(t);

        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "일본어", "ja-시리즈", "ja-1권")), (ItemAt(plan, inner).Action, ItemAt(plan, inner).Target));
        Assert.Equal((SortAction.Leave, null, SortNote.Collision), (ItemAt(plan, zoned).Action, ItemAt(plan, zoned).Target, ItemAt(plan, zoned).Note));
    }

    [Fact]
    public async Task Find_BookThatWouldLandInsideAnExistingForeignBook_IsACollision()
    {
        using var t = new TempDir();
        MakeBook(t.At("작가", "미번역", "일본어", "ja-시리즈"), 5);   // 이미 자리에 있는 다른 작품
        var inner = MakeBook(t.At("작가", "ja-시리즈", "ja-1권"), 4);

        var item = ItemAt(await Find(t), inner);

        Assert.Equal((SortAction.Leave, null, SortNote.Collision), (item.Action, item.Target, item.Note));
    }

    [Fact]
    public async Task Find_InnerBookLeftBehind_FollowsItsOuterBook_KnownFromTheRecord()
    {
        // 바깥 작품만 먼저 옮긴 뒤(기록에 남음) 안쪽 작품을 찾으면 바깥이 간 폴더 안으로 감 — 같은 작품이라 섞임이 아님
        using var t = new TempDir();
        var movedOuter = MakeBook(t.At("작가", "미번역", "일본어", "ja-시리즈"), 3);   // 앞서 쪽만 옮겨진 바깥 작품
        var inner = MakeBook(t.At("작가", "ja-시리즈", "ja-1권"), 4);                   // 원래 자리에 남은 안쪽 작품
        MovedLog.Append(t.At("작가"), [new MovedRecord(t.At("작가", "ja-시리즈"), movedOuter, "", 3, "Files", "2026-12-28T10:00:00.0000000+09:00")]);

        var item = ItemAt(await Find(t), inner);

        Assert.Equal((SortAction.Move, Path.Combine(movedOuter, "ja-1권")), (item.Action, item.Target));
    }

    [Fact]
    public async Task Find_BookJoiningAPlainFolderOfItsSiblings_Moves()
    {
        // 가는 자리의 윗폴더가 작품이 아니라 그냥 폴더(앞서 옮긴 권들이 든 시리즈 폴더)면 그 안으로 감
        using var t = new TempDir();
        MakeBook(t.At("작가", "미번역", "일본어", "시리즈", "ja-2권"), 5);
        var one = MakeBook(t.At("작가", "시리즈", "ja-1권"), 4);

        var item = ItemAt(await Find(t), one);

        Assert.Equal((SortAction.Move, t.At("작가", "미번역", "일본어", "시리즈", "ja-1권")), (item.Action, item.Target));
    }

    [Theory]
    [InlineData("ko", true)]
    [InlineData("ko-KR", true)]
    [InlineData("kor", true)]
    [InlineData("en", false)]
    [InlineData("ja", false)]
    public void Refusal_OnlyKoreanTargets(string target, bool allowed) =>
        Assert.Equal(allowed, ArtistSorter.Refusal(new AppSettings { TranslateTarget = target }) == null);

    // ── 옮기기 ──

    [Fact]
    public async Task Apply_MovesOnlyTheChosenBooks()
    {
        using var t = new TempDir();
        var ko = MakeBook(t.At("작가", "ko-A"), 5);
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        var none = MakeBook(t.At("작가", "none-C"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var outcome = sorter.Apply(plan, [ko, none], CancellationToken.None);   // 옮길 줄이 아닌 none-C는 섞여 와도 건너뜀

        Assert.Equal([(ko, t.At("작가", "번역", "ko-A"))], outcome.Moved.Select(m => (m.From, m.To)));
        Assert.Empty(outcome.Failed);
        Assert.True(Directory.Exists(t.At("작가", "번역", "ko-A")));
        Assert.True(Directory.Exists(ja));
        Assert.True(Directory.Exists(none));
    }

    [Fact]
    public async Task Apply_WritesMovedJson()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var outcome = sorter.Apply(plan, [ja], CancellationToken.None);

        Assert.Null(outcome.RecordProblem);
        using var doc = JsonDocument.Parse(File.ReadAllText(t.At("작가", ".nekoorg", "moved.json")));
        var row = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal((ja, t.At("작가", "미번역", "일본어", "ja-B"), "", 5, "Folder", new DateTime(2026, 12, 28, 10, 20, 30, DateTimeKind.Local).ToString("o")),
            (row.GetProperty("From").GetString(), row.GetProperty("To").GetString(), row.GetProperty("Keeper").GetString(), row.GetProperty("Pages").GetInt32(),
                row.GetProperty("Mode").GetString(), row.GetProperty("MovedAt").GetString()));
    }

    [Fact]
    public async Task Apply_BookChangedSinceFind_IsNotMoved()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        File.WriteAllBytes(Path.Combine(ja, "006.jpg"), [1, 2, 3]);   // 찾은 뒤 쪽이 늘어남 (내려받는 중)

        var outcome = sorter.Apply(plan, [ja], CancellationToken.None);

        Assert.Empty(outcome.Moved);
        Assert.Equal(ja, Assert.Single(outcome.Failed).Item.Book.Path);
        Assert.True(Directory.Exists(ja));
        Assert.False(Directory.Exists(t.At("작가", ".nekoorg")));   // 옮긴 것이 없으면 기록도 없음
    }

    [Fact]
    public async Task Apply_ResultAppearedSinceFind_IsNotMoved()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        MakeBook(Path.Combine(ja, "ja-B_neko"), "001.png");   // 찾은 뒤 번역을 시작함

        var outcome = sorter.Apply(plan, [ja], CancellationToken.None);

        Assert.Empty(outcome.Moved);
        Assert.Single(outcome.Failed);
        Assert.True(Directory.Exists(ja));
    }

    [Fact]
    public async Task Apply_TargetAppearedSinceFind_IsNotOverwritten()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        var there = MakeBook(t.At("작가", "미번역", "일본어", "ja-B"), "x.jpg");   // 찾은 뒤 그 자리에 다른 것이 생김

        var outcome = sorter.Apply(plan, [ja], CancellationToken.None);

        Assert.Single(outcome.Failed);
        Assert.Equal(5, Directory.GetFiles(ja).Length);
        Assert.Equal(["x.jpg"], Directory.GetFiles(there).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Apply_FolderAlreadyAtTheTarget_IsNotFilled()
    {
        // 그 자리에 폴더가 있으면(안에 파일이 없어도) 넣지 않음 — 남의 것과 섞이지 않게
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        Directory.CreateDirectory(t.At("작가", "미번역", "일본어", "ja-B", "남의 폴더"));

        Assert.Single(sorter.Apply(plan, [ja], CancellationToken.None).Failed);
        Assert.Equal(5, Directory.GetFiles(ja).Length);
    }

    [Fact]
    public async Task Apply_OuterBookAfterItsInnerBook_GoesIntoTheSpotThisRunMade()
    {
        // 바깥 작품(쪽 + 안쪽 작품)과 안쪽 작품을 같이 옮김 — 자리가 겹쳐도 둘 다 제자리에
        using var t = new TempDir();
        var outer = MakeBook(t.At("작가", "ja-시리즈"), 3);
        var inner = MakeBook(Path.Combine(outer, "ja-1권"), 4);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var outcome = sorter.Apply(plan, [outer, inner], CancellationToken.None);

        Assert.Empty(outcome.Failed);
        Assert.Equal(3, Directory.GetFiles(t.At("작가", "미번역", "일본어", "ja-시리즈")).Length);
        Assert.Equal(4, Directory.GetFiles(t.At("작가", "미번역", "일본어", "ja-시리즈", "ja-1권")).Length);
    }

    [Fact]
    public async Task Apply_OneFailure_DoesNotStopTheOthers()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "ja-A"), 5);
        var b = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        File.WriteAllBytes(Path.Combine(a, "006.jpg"), [1]);   // A는 찾은 뒤 바뀜

        var outcome = sorter.Apply(plan, [a, b], CancellationToken.None);

        Assert.Equal([b], outcome.Moved.Select(m => m.From));
        Assert.Equal(a, Assert.Single(outcome.Failed).Item.Book.Path);
        Assert.NotEmpty(outcome.Failed[0].Reason);
    }

    [Fact]
    public async Task Apply_MovedBook_KeepsItsCache_AndStaysNextTime()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using (var sorter = Sorter(t))
        {
            var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
            sorter.Apply(plan, [ja], CancellationToken.None);
        }
        var reads = new List<string>();

        var again = await Find(t, reads);

        Assert.Empty(reads);   // 옮긴 작품은 다시 안 읽음
        var item = Assert.Single(again.Items);
        Assert.Equal((t.At("작가", "미번역", "일본어", "ja-B"), SortAction.Stay), (item.Book.Path, item.Action));
    }

    [Fact]
    public async Task Apply_LeavesEmptiedParentFolders()
    {
        using var t = new TempDir();
        var inner = MakeBook(t.At("작가", "시리즈", "ja-1권"), 4);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        sorter.Apply(plan, [inner], CancellationToken.None);

        Assert.True(Directory.Exists(t.At("작가", "시리즈")));   // 비게 된 윗폴더는 안 지움
        Assert.True(Directory.Exists(t.At("작가", "미번역", "일본어", "시리즈", "ja-1권")));
    }

    [Fact]
    public async Task Apply_ChosenPathsAreMatchedIgnoringCase_AndUnknownPathsAreIgnored()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var outcome = sorter.Apply(plan, [ja.ToUpperInvariant(), t.At("작가", "없는 작품")], CancellationToken.None);

        Assert.Single(outcome.Moved);
        Assert.Empty(outcome.Failed);
    }

    [Fact]
    public async Task Apply_CancelledBetweenRows_StillWritesTheRecordOfWhatMoved()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "ja-A"), 5);
        var b = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        using var cts = new CancellationTokenSource();
        // 첫 줄을 옮기는 때에 멈춤을 걺 (둘째 줄 앞에서 멈춤)
        sorter.NowOverride = () => { cts.Cancel(); return new DateTime(2026, 12, 28, 10, 20, 30, DateTimeKind.Local); };

        var outcome = sorter.Apply(plan, [a, b], cts.Token);

        // 던지지 않고 그때까지 옮긴 것을 돌려줌
        Assert.True(outcome.Stopped);
        Assert.Equal(a, Assert.Single(outcome.Moved).From);
        Assert.Empty(outcome.Failed);
        Assert.True(Directory.Exists(t.At("작가", "미번역", "일본어", "ja-A")));
        Assert.True(Directory.Exists(b));
        using var doc = JsonDocument.Parse(File.ReadAllText(t.At("작가", ".nekoorg", "moved.json")));
        Assert.Equal(a, Assert.Single(doc.RootElement.EnumerateArray()).GetProperty("From").GetString());
    }

    [Fact]
    public async Task Apply_CancelledBeforeItStarts_MovesNothing_AndSaysItStopped()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "ja-A"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var outcome = sorter.Apply(plan, [a], cts.Token);

        Assert.True(outcome.Stopped);
        Assert.Empty(outcome.Moved);
        Assert.True(Directory.Exists(a));
        Assert.False(Directory.Exists(t.At("작가", ".nekoorg")));
    }

    [Fact]
    public async Task Apply_NotStopped_SaysSo()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "ja-A"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        Assert.False(sorter.Apply(plan, [a], CancellationToken.None).Stopped);
    }

    [Fact]
    public async Task Apply_InnerBook_IsNotMoved_WhenItsOuterBookFailed()
    {
        // 바깥 작품이 못 옮겨졌는데 안쪽만 가면 바깥의 자리가 차서 다음부터 바깥을 못 옮김
        using var t = new TempDir();
        var outer = MakeBook(t.At("작가", "ja-시리즈"), 3);
        var inner = MakeBook(Path.Combine(outer, "ja-1권"), 4);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        SortOutcome outcome;
        // 바깥 작품의 쪽 하나를 다른 프로그램이 쥐고 있음
        using (new FileStream(Path.Combine(outer, "002.jpg"), FileMode.Open, FileAccess.Read, FileShare.None))
            outcome = sorter.Apply(plan, [outer, inner], CancellationToken.None);

        Assert.Empty(outcome.Moved);
        Assert.Equal([outer, inner], outcome.Failed.Select(f => f.Item.Book.Path));
        Assert.Equal(3, Directory.GetFiles(outer).Length);
        Assert.Equal(4, Directory.GetFiles(inner).Length);
        Assert.False(Directory.Exists(t.At("작가", "미번역", "일본어", "ja-시리즈")));
    }

    [Fact]
    public async Task Apply_InnerBook_IsNotMoved_WhenItsOuterBookWasNotChosen()
    {
        using var t = new TempDir();
        var outer = MakeBook(t.At("작가", "ja-시리즈"), 3);
        var inner = MakeBook(Path.Combine(outer, "ja-1권"), 4);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var outcome = sorter.Apply(plan, [inner], CancellationToken.None);

        Assert.Empty(outcome.Moved);
        Assert.Equal(inner, Assert.Single(outcome.Failed).Item.Book.Path);
        Assert.Equal(4, Directory.GetFiles(inner).Length);
    }

    [Fact]
    public async Task Apply_InnerBook_MovesAlone_WhenItsOuterBookIsNotAMovingRow()
    {
        // 바깥이 옮길 줄이 아니면(글이 모자란 표지 폴더 등) 안쪽은 혼자 감
        using var t = new TempDir();
        var outer = MakeBook(t.At("작가", "none-작품"), 1);
        var inner = MakeBook(Path.Combine(outer, "ja-1화"), 4);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

        var outcome = sorter.Apply(plan, [inner], CancellationToken.None);

        Assert.Equal(inner, Assert.Single(outcome.Moved).From);
        Assert.True(Directory.Exists(t.At("작가", "미번역", "일본어", "none-작품", "ja-1화")));
    }

    [Fact]
    public async Task Apply_InnerBook_MovesAlone_WhenItDoesNotGoInsideItsOuterBooksNewPlace()
    {
        // 바깥(영어로 읽힌 표지 폴더)과 안쪽(일본어)이 서로 다른 자리로 가면 안쪽이 먼저 가도 바깥의 자리가 안 참 — 묶지 않음
        using var t = new TempDir();
        var outer = MakeBook(t.At("작가", "en-표지 폴더"), 3);
        var inner = MakeBook(Path.Combine(outer, "ja-1권"), 4);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        Assert.Equal(SortAction.Move, ItemAt(plan, outer).Action);

        var outcome = sorter.Apply(plan, [inner], CancellationToken.None);

        Assert.Equal(inner, Assert.Single(outcome.Moved).From);
        Assert.True(Directory.Exists(t.At("작가", "미번역", "일본어", "en-표지 폴더", "ja-1권")));
    }

    [Fact]
    public async Task Apply_RecordFileLocked_KeepsTheOutcome_AndReportsTheProblem()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        Directory.CreateDirectory(t.At("작가", ".nekoorg"));
        File.WriteAllText(t.At("작가", ".nekoorg", "moved.json"), "[]");
        SortOutcome outcome;
        // 다른 프로그램이 기록 파일을 쥐고 있음
        using (new FileStream(t.At("작가", ".nekoorg", "moved.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            outcome = sorter.Apply(plan, [ja], CancellationToken.None);

        Assert.Equal(ja, Assert.Single(outcome.Moved).From);
        Assert.NotNull(outcome.RecordProblem);
        Assert.True(Directory.Exists(t.At("작가", "미번역", "일본어", "ja-B")));
        Assert.Equal("[]", File.ReadAllText(t.At("작가", ".nekoorg", "moved.json")));   // 쥐인 기록은 안 건드림
    }

    [Fact]
    public async Task Apply_ArtistFolderGoneSinceFind_FailsEveryRow_AndCreatesNothing()
    {
        using var t = new TempDir();
        var a = MakeBook(t.At("작가", "ja-A"), 5);
        var b = MakeBook(t.At("작가", "ko-B"), 5);
        using var sorter = Sorter(t);
        var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);
        Directory.Move(t.At("작가"), t.At("옮긴 작가"));   // 찾은 뒤 작가 폴더의 이름이 바뀜

        var outcome = sorter.Apply(plan, [a, b], CancellationToken.None);

        Assert.Empty(outcome.Moved);
        Assert.Equal(2, outcome.Failed.Count);
        Assert.Null(outcome.RecordProblem);
        Assert.False(Directory.Exists(t.At("작가")));   // 없어진 폴더를 되살리지 않음
        Assert.False(Directory.Exists(t.At("옮긴 작가", ".nekoorg")));
        Assert.Equal(5, Directory.GetFiles(t.At("옮긴 작가", "ja-A")).Length);
    }

    [Fact]
    public async Task Apply_BookWithOtherFiles_MovesOnlyThePages_AndRecordsFilesMode()
    {
        using var t = new TempDir();
        var ja = MakeBook(t.At("작가", "ja-B"), 5);
        File.WriteAllText(Path.Combine(ja, "메모.txt"), "작품의 것이 아닌 파일");
        using (var sorter = Sorter(t))
        {
            var plan = await sorter.FindAsync(t.At("작가"), new Collect(), CancellationToken.None);

            var outcome = sorter.Apply(plan, [ja], CancellationToken.None);

            var moved = Assert.Single(outcome.Moved);
            Assert.Equal(("Files", 5, t.At("작가", "미번역", "일본어", "ja-B")), (moved.Mode, moved.Pages, moved.To));
        }
        // 쪽만 가고 다른 파일은 제자리에 남음 (지우지 않음)
        Assert.Equal(5, Directory.GetFiles(t.At("작가", "미번역", "일본어", "ja-B")).Length);
        Assert.Equal(["메모.txt"], Directory.GetFiles(ja).Select(Path.GetFileName));
        var reads = new List<string>();

        var again = await Find(t, reads);

        // 옮긴 작품은 읽은 것이 따라가 다시 안 읽고, 쪽이 없는 남은 폴더는 작품이 아님
        Assert.Empty(reads);
        Assert.Equal((t.At("작가", "미번역", "일본어", "ja-B"), SortAction.Stay), (Assert.Single(again.Items).Book.Path, again.Items[0].Action));
    }
}
