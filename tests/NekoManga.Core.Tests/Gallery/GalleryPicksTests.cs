using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>여러 작품을 골라 한 번에 받기 — 고른 것 가운데 무엇을 받고 무엇을 번역할지.
/// 이미 받은 작품을 또 받거나, 단추에 적힌 수와 줄에 드는 수가 다르면 안 됨</summary>
public class GalleryPicksTests
{
    private readonly FakeGallerySite _fake = new();
    private readonly Dictionary<int, GalleryJob> _jobs = [];
    private readonly Dictionary<int, GalleryHeld> _held = [];

    private GalleryInfo Work(int id, string language = "japanese", int pages = 3, string[]? tags = null)
    {
        _fake.Add(id, language, pages, tags);
        return GalleryTestHelpers.Site(_fake).InfoAsync(id, default).GetAwaiter().GetResult();
    }

    private void Job(int id, GalleryJobState state, bool translate) => _jobs[id] = new GalleryJob(id, "", translate, state, 0, 3, 0, "", null, [], null, false);

    private void Held(int id, bool complete, bool translated = false) => _held[id] = GalleryTestHelpers.Held(id, complete, translated);

    private GalleryPicks Of(params GalleryInfo[] works) => GalleryPicks.Of(works, new AppSettings { TranslateTarget = "ko" }, id => _jobs.GetValueOrDefault(id), id => _held.GetValueOrDefault(id));

    private static int[] Ids(IEnumerable<GalleryInfo> works) => [.. works.Select(w => w.Id)];

    [Fact]
    public void NewWorks_AreReceived_AndTranslatedWhenTheyCanBe()
    {
        var picks = Of(Work(1), Work(2, "chinese", pages: 5), Work(3, "korean", pages: 2), Work(4, "english"));

        Assert.Equal([1, 2, 3, 4], Ids(picks.Receive));
        Assert.Equal([1, 2], Ids(picks.Translate));
        Assert.Equal([3, 4], Ids(picks.OnlyReceive));   // [받고 번역]을 눌러도 받기만
        Assert.Equal(13, picks.Pages);
    }

    [Fact]
    public void WhatIsHereOrOnItsWay_IsLeftOut()
    {
        Held(1, complete: true);
        Held(2, complete: true, translated: true);
        Held(3, complete: false);                         // 받다 만 것은 마저 받음
        Job(4, GalleryJobState.Receiving, translate: false);
        Job(5, GalleryJobState.Queued, translate: true);
        Job(6, GalleryJobState.Failed, translate: true);
        Job(7, GalleryJobState.Waiting, translate: true);
        Held(8, complete: true);
        Job(8, GalleryJobState.Partial, translate: true);

        var picks = Of([.. Enumerable.Range(1, 8).Select(id => Work(id))]);

        Assert.Equal([3, 6], Ids(picks.Receive));
        Assert.Equal([1, 3, 4, 6, 8], Ids(picks.Translate));   // 받아 둔 것은 번역만, 받는 중인 것은 번역을 덧붙임
        Assert.Equal(6, picks.Pages);                          // 새로 받을 쪽만
    }

    [Fact]
    public void WhenTheTargetIsNotKorean_NothingIsTranslated()
    {
        var picks = GalleryPicks.Of([Work(1)], new AppSettings { TranslateTarget = "en" }, _ => null, _ => null);

        Assert.Equal([1], Ids(picks.Receive));
        Assert.Empty(picks.Translate);
    }

    [Fact]
    public async Task TheLineTakesExactlyThose()
    {
        // 단추에 적은 수 = 줄이 새로 맡은 수
        using var t = new TempDir();
        var site = GalleryTestHelpers.Site(_fake);
        GalleryInfo[] works = [Work(1), Work(2, "korean"), Work(3, "chinese")];
        _fake.Hold = _ => Task.Delay(Timeout.Infinite);   // 받기는 안 끝나게
        var settings = new AppSettings { TranslateTarget = "ko" };
        var store = GalleryStore.Load(t.At("nekono_hitomi"), t.At("to-translate.json"));
        var line = new GalleryLine(site, settings, t.At("nekono_hitomi"), store);
        line.Add(works[0], translate: false);

        var picks = GalleryPicks.Of(works, settings, line.JobOf, store.Of);
        Assert.Equal([2, 3], Ids(picks.Receive));
        Assert.Equal([1, 3], Ids(picks.Translate));

        Assert.Equal(3, line.Add(picks, translate: true));
        Assert.Equal([(1, true), (2, false), (3, true)], line.Jobs.Select(j => (j.Id, j.Translate)));   // 고른 차례(목록의 차례)대로
        Assert.Equal(0, line.Add(GalleryPicks.Of(works, settings, line.JobOf, store.Of), translate: true));
        line.Shut();
        await line.WhenIdle();
    }
}
