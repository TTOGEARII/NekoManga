using NekoManga.Core.Gallery;
using NekoManga.Core.Library;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>GalleryStore — 받는 폴더를 훑어 무엇을 받았는지 앎. 작품 폴더에는 기록을 안 남기고(사용자 결정) 폴더 이름 끝의 번호로 알아봄 (임시 폴더).
/// 받은 작품을 못 알아보면 또 받고, 안 받은 것을 받았다고 하면 못 받음</summary>
public class GalleryStoreTests : IDisposable
{
    private readonly TempDir _t = new();
    private string Root => _t.At("nekono_hitomi");
    private string ToTranslate => _t.At("app", "gallery-translate.json");

    public void Dispose() => _t.Dispose();

    private GalleryStore Load() => GalleryStore.Load(Root, ToTranslate);

    private string Place(string artist, params string[] parts) => Path.Combine([Root, artist, .. parts]);

    /// <summary>다 받은 작품 폴더 (쪽만 듦)</summary>
    private static string Work(string folder, int pages = 3) => MakeBook(folder, [.. Enumerable.Range(1, pages).Select(GalleryNames.PageFile)]);

    /// <summary>받다 만 작품: 받던 자리의 쪽과 그 옆의 기록</summary>
    private void Halfway(string artist, int id, bool translate = false, int pages = 5, int there = 2, string added = "2026-12-28T20:00:00")
    {
        var work = Place(artist, ".nekoorg", "incoming", id.ToString());
        if (there > 0) Work(work, there);
        new GalleryRecord(id, $"Work {id}", "japanese", [.. Enumerable.Range(1, pages).Select(i => FakeGallerySite.HashOf($"{id}-{i}"))], translate, added).Write(work);
    }

    [Fact]
    public void Load_KnowsReceivedWorksByTheNumberInTheirName_WhereverTheyAreNow()
    {
        // 작가 폴더 창으로 옮기거나 손으로 옮겨도, 다른 프로그램으로 받은 것도 이름 끝의 번호가 같으면 그 작품
        var one = Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        var two = Work(Place("foo", "완료", "[foo] 손으로 이름을 바꿈 (1000002)"));
        var three = Work(Place("bar", "무검열", "Work 3 (1000003)"), 5);
        Work(Place("bar", "미번역", "일본어", "번호 없는 작품"));
        Work(Place("bar", "미번역", "일본어", "번호가 가운데 (1000009) 있는 작품"));

        var store = Load();

        Assert.Equal((two, Place("foo"), true, 3), (store.Of(1000002)!.Path, store.Of(1000002)!.Artist, store.Of(1000002)!.Complete, store.Of(1000002)!.PagesDone));
        Assert.Equal((three, 5, "Work 3"), (store.Of(1000003)!.Path, store.Of(1000003)!.PagesTotal, store.Of(1000003)!.Title));
        Assert.Equal(["001.webp", "002.webp", "003.webp"], store.Of(1000001)!.PageNames);
        Assert.Equal(one, store.Of(1000001)!.Path);
        Assert.Null(store.Of(1000009));
        Assert.Null(store.Of(0));   // 번호 없는 작품은 받은 작품이 아님
        Assert.Empty(store.Unfinished);
    }

    [Fact]
    public void Load_FindsWhatWasLeftHalfway_OldestFirst()
    {
        Halfway("foo", 1000007, translate: true);
        Halfway("bar", 1000006, there: 0, added: "2026-12-28T19:00:00");

        var store = Load();

        Assert.Equal([1000006, 1000007], store.Unfinished.Select(h => h.Id));
        var seven = store.Of(1000007)!;
        Assert.Equal((false, 2, 5, true, "japanese", "Work 1000007", Place("foo")), (seven.Complete, seven.PagesDone, seven.PagesTotal, seven.Translate, seven.Language, seven.Title, seven.Artist));
        Assert.Equal(0, store.Of(1000006)!.PagesDone);
    }

    [Fact]
    public void AReceivedWorkStillToTranslate_IsRememberedInTheAppsFolder_NotInTheWorks()
    {
        // '받고 번역'으로 받아 놓고 번역 전에 창을 닫은 작품 — 받는 폴더에는 아무 파일도 안 남김
        var work = Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        Work(Place("foo", "미번역", "일본어", "Work 2 (1000002)"));
        var store = Load();
        store.Put(store.Of(1000001)! with { Title = "Work 1: the whole title", Language = "japanese" });

        store.Mark(1000001, translate: true);

        var again = Load();
        Assert.Equal([1000001], again.Unfinished.Select(h => h.Id));
        Assert.Equal(("Work 1: the whole title", "japanese", true), (again.Of(1000001)!.Title, again.Of(1000001)!.Language, again.Of(1000001)!.Translate));
        Assert.Equal(3, Directory.GetFileSystemEntries(work).Length);
        Assert.Empty(Directory.EnumerateFiles(Root, "*.json", SearchOption.AllDirectories));

        again.Mark(1000001, translate: false);
        Assert.Empty(again.Unfinished);
        Assert.Empty(Load().Unfinished);
    }

    [Fact]
    public void Mark_AHalfwayWork_ChangesItsRecord()
    {
        Halfway("foo", 1000007, translate: true);
        var store = Load();

        store.Mark(1000007, translate: false);

        Assert.False(store.Of(1000007)!.Translate);
        Assert.False(Load().Of(1000007)!.Translate);
        Assert.False(File.Exists(ToTranslate));   // 받는 중인 작품의 일은 그 기록에
    }

    [Fact]
    public void Mark_KeepsWhatIsRememberedForAnotherFolder()
    {
        // 받는 폴더를 바꿔 쓰는 사용자: 앞 폴더에 남긴 할 일을 잊지 않음
        Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        Load().Mark(1000001, translate: true);
        string other = _t.At("other", "nekono_hitomi");
        Work(Path.Combine(other, "foo", "미번역", "일본어", "Work 2 (1000002)"));
        var there = GalleryStore.Load(other, ToTranslate);
        Assert.Empty(there.Unfinished);

        there.Mark(1000002, translate: true);
        there.Mark(1000002, translate: false);

        Assert.Equal([1000001], Load().Unfinished.Select(h => h.Id));
    }

    [Fact]
    public void Load_TheSameWorkTwice_TheReceivedOneCounts()
    {
        Halfway("foo", 1000001);
        Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        // 사이트가 작가 이름을 고치면 두 작가의 폴더에 하나씩 있을 수 있음 — 어느 쪽을 먼저 보든
        Work(Place("aaa", "미번역", "일본어", "Work 2 (1000002)"));
        Halfway("zzz", 1000002);

        var store = Load();

        Assert.True(store.Of(1000001)!.Complete);
        Assert.True(store.Of(1000002)!.Complete);
        Assert.Empty(store.Unfinished);
        Assert.True(File.Exists(Place("foo", ".nekoorg", "incoming", "1000001.json")));   // 받다 만 쪽이 있으면 안 건드림
    }

    [Fact]
    public void Load_ARecordLeftBehindByAWorkThatIsHere_IsCleared()
    {
        // 제자리로 옮긴 바로 뒤에 앱이 죽으면 받던 기록만 남음
        Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        Halfway("foo", 1000001, there: 0);

        Assert.True(Load().Of(1000001)!.Complete);

        Assert.False(Directory.Exists(Place("foo", ".nekoorg")));
    }

    [Fact]
    public void Load_ARecordLeftBehindByAWorkToTranslate_KeepsItToTranslate()
    {
        // '받고 번역'으로 받던 작품을 제자리로 옮긴 바로 뒤에 앱이 죽음 — 번역할 작품이라는 것은 남은 기록에만 있음
        Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        Halfway("foo", 1000001, translate: true, there: 0);

        Assert.Equal([1000001], Load().Unfinished.Select(h => h.Id));

        Assert.False(Directory.Exists(Place("foo", ".nekoorg")));
        var again = Load().Of(1000001)!;
        Assert.Equal((true, true, "Work 1000001", "japanese"), (again.Complete, again.Translate, again.Title, again.Language));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"Id\":1000001}")]
    [InlineData("{\"Id\":0,\"Title\":\"a\",\"Pages\":[]}")]
    public void Load_ABrokenRecord_IsNotOurs(string text)
    {
        var work = Work(Place("foo", ".nekoorg", "incoming", "1000001"), 2);
        File.WriteAllText(work + ".json", text);

        Assert.Null(Load().Of(1000001));
        Assert.Equal(text, File.ReadAllText(work + ".json"));   // 고치지도 지우지도 않음
        Assert.Equal(2, Directory.GetFiles(work).Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[null, {\"Id\":0}, {}]")]
    public void Load_ABrokenListOfWorksToTranslate_IsEmpty(string text)
    {
        Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        Directory.CreateDirectory(Path.GetDirectoryName(ToTranslate)!);
        File.WriteAllText(ToTranslate, text);

        var store = Load();

        Assert.Empty(store.Unfinished);
        store.Mark(1000001, translate: true);
        Assert.Equal([1000001], Load().Unfinished.Select(h => h.Id));
    }

    [Fact]
    public void Load_WhenThereIsNoFolderYet_IsEmpty_AndMakesNothing()
    {
        Assert.Empty(Load().Unfinished);
        Assert.False(Directory.Exists(Root));
        Assert.False(File.Exists(ToTranslate));
    }

    [Fact]
    public void Load_ATranslatedWork_IsMarked()
    {
        // 메인 창에서 번역함: 결과 폴더의 주인 기록과 식자 정보로 앎
        var byHand = Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        TranslateInto(Path.Combine(byHand, "Work 1 (1000001)_neko"), byHand);
        // 번역 줄이 끝냄: 기록으로 앎 (글 없는 쪽이 많아 식자 정보가 적음)
        var byQueue = Work(Place("foo", "미번역", "일본어", "Work 2 (1000002)"));
        TranslateInto(Path.Combine(byQueue, "Work 2 (1000002)_neko"), byQueue, lettered: false);
        // 번역 줄이 덜 끝냄: 결과가 쪽마다 있어도 안 끝난 것
        var half = Work(Place("foo", "미번역", "일본어", "Work 3 (1000003)"));
        TranslateInto(Path.Combine(half, "Work 3 (1000003)_neko"), half);
        // 검열 제거만 돌림
        var plain = Work(Place("foo", "미번역", "일본어", "Work 4 (1000004)"));
        TranslateInto(Path.Combine(plain, "Work 4 (1000004)_neko"), plain, lettered: false);
        var log = QueueLog.Load(Place("foo"));
        var books = Scan(Place("foo")).Books;
        log.Put(books.BookAt(byQueue), ["001.webp", "002.webp", "003.webp"], BookRunState.Done, DateTime.Now, "ko");
        log.Put(books.BookAt(half), ["001.webp"], BookRunState.Partial, DateTime.Now, "ko");
        log.Save();

        var store = Load();

        Assert.Equal([true, true, false, false], new[] { 1000001, 1000002, 1000003, 1000004 }.Select(id => store.Of(id)!.Translated));
    }

    [Fact]
    public void Unfinished_ATranslatedWork_IsDone_ThoughItWasToBeTranslated()
    {
        // 받아 둔 뒤 메인 창에서 번역함 — 할 일이 남지 않음
        var work = Work(Place("foo", "미번역", "일본어", "Work 1 (1000001)"));
        Load().Mark(1000001, translate: true);
        TranslateInto(Path.Combine(work, "Work 1 (1000001)_neko"), work);

        Assert.Empty(Load().Unfinished);
    }
}
