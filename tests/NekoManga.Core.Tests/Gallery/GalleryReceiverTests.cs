using System.Net;
using NekoManga.Core.Engine;
using NekoManga.Core.Gallery;
using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>GalleryReceiver — 작품 하나를 받아 작가 폴더 꼴로 둠 (가짜 사이트, 임시 폴더).
/// 받다 만 작품이 작품으로 보이면 쪽이 빠진 채 번역되고, 다른 것을 덮으면 사용자의 파일이 없어짐</summary>
public class GalleryReceiverTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly FakeGallerySite _fake = new();
    private readonly GallerySite _site;

    public GalleryReceiverTests() => _site = GalleryTestHelpers.Site(_fake);

    public void Dispose() => _t.Dispose();

    private string Root => _t.At("get", "nekono_hitomi");
    private string Artist => Path.Combine(Root, "foo");
    private string Place => Path.Combine(Artist, "미번역", "일본어", "Work 5 (5)");
    private string Incoming => Path.Combine(Artist, ".nekoorg", "incoming", "5");

    private async Task<GalleryHeld> Receive(bool translate = false, GalleryHeld? started = null, Action<int, int>? progress = null, CancellationToken ct = default)
    {
        return await new GalleryReceiver(_site, Root).ReceiveAsync(await _site.InfoAsync(5, default), translate, started, progress ?? ((_, _) => { }), ct);
    }

    /// <summary>둘째 쪽을 받은 뒤에 멈추는 받기 (받다 만 상태를 지음)</summary>
    private async Task StopAfterTwo(bool translate = true)
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Receive(translate, progress: (done, _) => { if (done == 2) cts.Cancel(); }, ct: cts.Token));
    }

    private GalleryStore Store() => GalleryStore.Load(Root, _t.At("app", "gallery-translate.json"));

    /// <summary>작가 폴더 창이 보는 작품들</summary>
    private IReadOnlyList<ArtistBook> Books => BookScanner.Scan(Artist).Books;

    [Fact]
    public async Task Receive_PutsTheWholeWorkInItsPlace()
    {
        var work = _fake.Add(5, pages: 12, artists: ["foo"], tags: ["female:glasses", "full color"]);
        var seen = new List<(int, int)>();

        var held = await Receive(translate: true, progress: (done, total) => seen.Add((done, total)));

        Assert.Equal((5, Place, Artist, true, 12, false), (held.Id, held.Path, held.Artist, held.Complete, held.PagesDone, held.Translated));
        Assert.Equal(("Work 5", "japanese", true), (held.Title, held.Language, held.Translate));
        // 작품 폴더에는 쪽만 남음 (기록 파일을 안 둠 — 사용자 결정)
        Assert.Equal(Enumerable.Range(1, 12).Select(n => $"{n:000}.webp"), Directory.GetFileSystemEntries(Place).Select(Path.GetFileName).Order());
        Assert.Equal(held.PageNames, Directory.GetFiles(Place).Select(Path.GetFileName).Order());
        for (int i = 0; i < 12; i++) Assert.Equal(work.Pages[i].Picture, File.ReadAllBytes(Path.Combine(Place, $"{i + 1:000}.webp")));
        Assert.Equal((12, 12), seen[^1]);
        Assert.Equal(seen.Order(), seen);   // 여럿이 나란히 받아도 센 수는 늘기만 함
        Assert.Equal(["미번역"], Directory.GetFileSystemEntries(Artist).Select(Path.GetFileName));   // 받던 자리와 그 기록도 안 남음
    }

    [Fact]
    public async Task Receive_IsAtHomeForTheArtistFolder()
    {
        // 작가 폴더 창이 '옮길 작품'으로 보면 받을 때마다 다시 옮겨짐
        _fake.Add(5, artists: ["foo"]);
        await Receive();

        var book = Books.Single();
        var (action, _, _) = SortPlanner.Decide(book, new LanguageVerdict(BookLanguage.Japanese, true), held: false, SortPlanner.TranslatedDir(Artist, Directory.Exists), _ => false);

        Assert.Equal(SortAction.Stay, action);
        Assert.Equal(3, book.Pages.Count);
    }

    [Fact]
    public async Task Stopped_IsNotAWork_AndGoesOnFromWhereItStopped()
    {
        _fake.Add(5, pages: 10, artists: ["foo"]);
        await StopAfterTwo();

        Assert.Empty(Books);
        Assert.False(Directory.Exists(Place));
        int have = Directory.GetFiles(Incoming, "*.webp").Length;
        Assert.InRange(have, 2, 5);   // 나란히 받던 것까지
        Assert.True(GalleryRecord.Read(Incoming)!.Translate);
        Assert.Equal(["5", "5.json"], Directory.GetFileSystemEntries(Path.GetDirectoryName(Incoming)!).Select(Path.GetFileName).Order());   // 기록은 받던 자리 옆에
        int before = _fake.Count("/1700000000/");

        var held = await Receive();

        Assert.True(held.Complete);
        Assert.Equal(10, Books.Single().Pages.Count);
        Assert.Equal(10 - have, _fake.Count("/1700000000/") - before);   // 있는 쪽은 다시 안 청함
    }

    [Fact]
    public async Task GoingOn_AChangedPage_IsFetchedAgain()
    {
        var work = _fake.Add(5, pages: 6, artists: ["foo"]);
        // '다 받았는데 못 옮긴' 상태를 지음: 다 받은 순간 그 자리에 다른 것이 있어 못 옮김 → 치움
        await Assert.ThrowsAsync<IOException>(() => Receive(progress: (done, total) => { if (done == total) Directory.CreateDirectory(Place); }));
        Directory.Delete(Place);
        work.Pages[2] = FakeGallerySite.Page("new", 33);
        work.Pages.RemoveAt(5);   // 마지막 쪽은 없어짐
        var site = GalleryTestHelpers.Site(_fake);
        int before = _fake.Count("/1700000000/");

        await new GalleryReceiver(site, Root).ReceiveAsync(await site.InfoAsync(5, default), false, null, (_, _) => { }, default);

        Assert.Equal(1, _fake.Count("/1700000000/") - before);
        Assert.Equal(work.Pages[2].Picture, File.ReadAllBytes(Path.Combine(Place, "003.webp")));
        Assert.Equal(5, Books.Single().Pages.Count);
    }

    [Fact]
    public async Task GoingOn_ABrokenPage_IsFetchedAgain()
    {
        _fake.Add(5, pages: 10, artists: ["foo"]);
        await StopAfterTwo();
        var file = Directory.GetFiles(Incoming, "*.webp")[0];
        File.WriteAllBytes(file, new byte[500]);   // 전원이 나가 0으로 채워진 파일

        await Receive();

        Assert.All(Directory.GetFiles(Place, "*.webp"), f => Assert.Equal((byte)'R', File.ReadAllBytes(f)[0]));
    }

    [Fact]
    public async Task Receiving_KeepsATranslateAskedForWhileItWasStarting()
    {
        // 받기가 막 시작되는 사이에 '번역'을 덧붙임 — 그 표시는 기록에만 있으니 받기가 제 기록을 쓰며 덮으면 안 됨
        _fake.Add(5, pages: 10, artists: ["foo"]);
        new GalleryReceiver(_site, Root).Reserve(await _site.InfoAsync(5, default), translate: true);

        await StopAfterTwo(translate: false);

        Assert.True(GalleryRecord.Read(Incoming)!.Translate);
    }

    [Fact]
    public async Task GoingOn_WhenAnotherProgramHoldsTheRecord_KeepsThePages()
    {
        // 기록을 못 읽는 것을 '기록이 없음'으로 보면 받아 둔 쪽을 다 버리고 처음부터 받음
        _fake.Add(5, pages: 10, artists: ["foo"]);
        await StopAfterTwo();
        int have = Directory.GetFiles(Incoming, "*.webp").Length, before = _fake.Count("/1700000000/");

        using (new FileStream(Incoming + ".json", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<IOException>(() => Receive());
            Assert.Null(Store().Of(5));   // 훑기는 그 작품만 건너뜀
        }

        Assert.Equal(have, Directory.GetFiles(Incoming, "*.webp").Length);
        await Receive();
        Assert.Equal(10 - have, _fake.Count("/1700000000/") - before);
    }

    [Fact]
    public async Task GoingOn_HalfWrittenFiles_DoNotComeAlong()
    {
        // 쓰던 중에 앱이 죽으면 임시 파일이 남음 — 작품 폴더에 딸려 가면 작가 폴더 창이 '다른 파일이 섞인 작품'으로 봄
        _fake.Add(5, pages: 6, artists: ["foo"]);
        await StopAfterTwo();
        File.WriteAllBytes(Path.Combine(Incoming, "005.webp.0a1b2c3d.part"), [1, 2]);
        File.WriteAllText(Incoming + ".json.0a1b2c3d.part", "{");

        await Receive();

        Assert.Equal(["001.webp", "002.webp", "003.webp", "004.webp", "005.webp", "006.webp"], Directory.GetFiles(Place).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(Artist, ".nekoorg")));
    }

    [Fact]
    public async Task GoingOn_WhereTheWorkWasStarted_ThoughTheArtistChanged()
    {
        // 사이트가 작가를 고쳤으면 새 작가의 폴더로 감 — 받아 둔 쪽은 그대로 씀
        var work = _fake.Add(5, pages: 8, artists: ["foo"]);
        await StopAfterTwo();
        var started = Store().Of(5);
        work.Artists = ["bar"];
        var site = GalleryTestHelpers.Site(_fake);
        int before = _fake.Count("/1700000000/"), have = started!.PagesDone;

        var held = await new GalleryReceiver(site, Root).ReceiveAsync(await site.InfoAsync(5, default), false, started, (_, _) => { }, default);

        Assert.Equal(Path.Combine(Root, "bar", "미번역", "일본어", "Work 5 (5)"), held.Path);
        Assert.Equal(8 - have, _fake.Count("/1700000000/") - before);
        Assert.False(Directory.Exists(Incoming));
    }

    [Fact]
    public async Task PlaceTaken_FailsBeforeAnyPage_AndTouchesNothing()
    {
        _fake.Add(5, artists: ["foo"]);
        LibraryTestHelpers.MakeBook(Place, "mine.jpg");

        await Assert.ThrowsAsync<IOException>(() => Receive());

        Assert.Equal(["mine.jpg"], Directory.GetFileSystemEntries(Place).Select(Path.GetFileName));
        Assert.Equal(0, _fake.Count("/1700000000/"));
    }

    [Fact]
    public async Task PlaceTakenMeanwhile_KeepsWhatWasReceived()
    {
        // 받는 사이 그 자리에 다른 것이 생김 — 덮지도 섞지도 않고, 받은 쪽은 남아 다시 하면 바로 끝남
        _fake.Add(5, pages: 5, artists: ["foo"]);

        await Assert.ThrowsAsync<IOException>(() => Receive(progress: (done, total) => { if (done == total) LibraryTestHelpers.MakeBook(Place, "mine.jpg"); }));

        Assert.Equal(["mine.jpg"], Directory.GetFileSystemEntries(Place).Select(Path.GetFileName));
        Assert.Equal(5, Directory.GetFiles(Incoming, "*.webp").Length);
    }

    [Fact]
    public async Task OnePageMissing_IsAFailure_NotAShortWork()
    {
        var work = _fake.Add(5, pages: 6, artists: ["foo"]);
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains(work.Pages[3].Hash) ? FakeGallerySite.Status(HttpStatusCode.NotFound) : null;

        var ex = await Assert.ThrowsAsync<GalleryException>(() => Receive());

        Assert.Equal(GalleryProblem.NotFound, ex.Problem);
        Assert.Contains("4", ex.Message);   // 몇째 쪽인지
        Assert.Empty(Books);
        Assert.NotEmpty(Directory.GetFiles(Incoming, "*.webp"));
    }

    [Fact]
    public async Task AFailure_StopsAskingForTheRest()
    {
        var work = _fake.Add(5, pages: 60, artists: ["foo"]);
        _fake.Instead = r => r.RequestUri!.Host.StartsWith('w') ? FakeGallerySite.Status(HttpStatusCode.InternalServerError) : null;

        await Assert.ThrowsAsync<GalleryException>(() => Receive());

        Assert.InRange(_fake.Requests.Count(r => r.StartsWith("w")), 1, 12);   // 넷이 세 번씩까지
        Assert.Equal(60, work.Pages.Count);
    }

    [Fact]
    public async Task Reserve_LeavesOnlyTheRecord_SoTheWorkIsThereNextTime()
    {
        // 차례를 기다리던 작품이 창을 닫으면 사라지지 않게
        _fake.Add(5, artists: ["foo"]);

        var held = new GalleryReceiver(_site, Root).Reserve(await _site.InfoAsync(5, default), translate: true);

        Assert.Equal((Incoming, false, 0, 3, true), (held.Path, held.Complete, held.PagesDone, held.PagesTotal, held.Translate));
        Assert.Equal(["5.json"], Directory.EnumerateFiles(Artist, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.Empty(Books);
        Assert.Equal(5, Store().Unfinished.Single().Id);
    }

    [Fact]
    public async Task Reserve_KeepsWhatWasAlreadyReceived()
    {
        _fake.Add(5, pages: 10, artists: ["foo"]);
        await StopAfterTwo();
        int have = Directory.GetFiles(Incoming, "*.webp").Length;

        var held = new GalleryReceiver(_site, Root).Reserve(await _site.InfoAsync(5, default), translate: false);

        Assert.Equal(have, held.PagesDone);
        Assert.False(GalleryRecord.Read(Incoming)!.Translate);
    }

    [Fact]
    public async Task Discard_ClearsOnlyWhatThisWorkLeft()
    {
        _fake.Add(5, artists: ["foo"]);
        _fake.Add(6, artists: ["foo"]);
        var receiver = new GalleryReceiver(_site, Root);
        var held = receiver.Reserve(await _site.InfoAsync(5, default), false);
        receiver.Reserve(await _site.InfoAsync(6, default), false);
        var mine = LibraryTestHelpers.MakeBook(Path.Combine(Artist, "mine"), 2);

        GalleryReceiver.Discard(held);

        Assert.False(Directory.Exists(Incoming));
        Assert.False(File.Exists(Incoming + ".json"));
        Assert.True(File.Exists(Path.Combine(Artist, ".nekoorg", "incoming", "6.json")));
        Assert.Equal(2, Directory.GetFiles(mine).Length);
    }

    [Fact]
    public async Task Discard_LeavesNoEmptyFolders_AndNeverAReceivedWork()
    {
        _fake.Add(5, artists: ["foo"]);
        var receiver = new GalleryReceiver(_site, Root);
        var reserved = receiver.Reserve(await _site.InfoAsync(5, default), false);
        File.WriteAllText(Incoming + ".json.0a1b2c3d.part", "{");   // 기록을 쓰다 앱이 죽은 자국
        GalleryReceiver.Discard(reserved);
        Assert.False(Directory.Exists(Artist));

        var held = await Receive();
        GalleryReceiver.Discard(held);   // 다 받은 작품은 지우지 않음
        Assert.Equal(3, Directory.GetFiles(Place, "*.webp").Length);
    }
}
