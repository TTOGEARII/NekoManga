using System.Net;
using NekoManga.Core.Engine;
using NekoManga.Core.Gallery;
using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>GalleryLine — 받기와 번역의 줄 (가짜 사이트, 작품을 도는 일은 대역, 임시 폴더).
/// 같은 작품을 두 번 받거나, 하나가 막혀 나머지가 멈추거나, 번역기가 막혔는데 계속 돌면 안 됨</summary>
public class GalleryLineTests : IDisposable
{
    private readonly TempDir _t = new();
    private readonly FakeGallerySite _fake = new();
    private readonly List<BookJob> _ran = [];   // 번역 줄이 돈 작품들
    private readonly List<GalleryJob> _seen = [];
    private AppSettings _settings = new() { TranslateTarget = "ko" };

    public void Dispose() => _t.Dispose();

    private string Root => _t.At("nekono_hitomi");
    private string ToTranslate => _t.At("app", "gallery-translate.json");

    /// <summary>받는 폴더를 새로 훑은 것 (창을 다시 연 것과 같음)</summary>
    private GalleryStore Store() => GalleryStore.Load(Root, ToTranslate);

    /// <summary>줄 하나 (run = 작품을 도는 대역, 기본은 전부 번역한 것으로 답함)</summary>
    private GalleryLine Line(Func<BookJob, CancellationToken, Task<BookRunResult>>? run = null, Func<CancellationToken, Task<bool>>? titleAuto = null)
    {
        var line = new GalleryLine(GalleryTestHelpers.Site(_fake), _settings, Root, Store())
        {
            Queue = new BookQueue(_settings)
            {
                RunBook = async (job, step, ct) =>
                {
                    lock (_ran) _ran.Add(job);
                    step.Report(new BookStep(1, "번역 중", 50));
                    return run == null ? AllDone(job) : await run(job, ct);
                },
            },
            TitleAuto = titleAuto,
        };
        line.Changed += job => _seen.Add(job);
        return line;
    }

    private static BookRunResult AllDone(BookJob job) => new(BookRunState.Done, job.Files.Count, [.. job.Files.Select(f => Path.GetFileName(f)!)], 0, 0, []);
    /// <summary>번역기가 막힌 작품 (글을 하나도 못 냄)</summary>
    private static BookRunResult Nothing(BookJob job) => new(BookRunState.Partial, job.Files.Count, [], 0, job.Files.Count, ["번역 실패"]);

    private GalleryInfo Info(int id) => GalleryTestHelpers.Site(_fake).InfoAsync(id, default).GetAwaiter().GetResult();

    /// <summary>줄이 쉴 때까지 기다림 (멈추지 않는 줄이면 시험을 실패시킴)</summary>
    private static async Task Idle(GalleryLine line)
    {
        var idle = line.WhenIdle();
        Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(30))));
    }

    /// <summary>조건이 될 때까지 기다림</summary>
    private static async Task Until(Func<bool> ready)
    {
        for (int i = 0; i < 1500 && !ready(); i++) await Task.Delay(10);
        Assert.True(ready());
    }

    private static GalleryJobState StateOf(GalleryLine line, int id) => line.JobOf(id)!.State;
    private int PageRequests => _fake.Count("/1700000000/");

    [Fact]
    public async Task Add_ReceivesTheWorksOneAfterAnother()
    {
        var works = new[] { 11, 12, 13 }.Select(id => _fake.Add(id, pages: 6, artists: ["foo"])).ToList();
        var line = Line();

        foreach (var work in works) Assert.True(line.Add(Info(work.Id), translate: false));
        await Idle(line);

        Assert.Equal([GalleryJobState.Received, GalleryJobState.Received, GalleryJobState.Received], line.Jobs.Select(j => j.State));
        Assert.Equal(3, line.Received);
        Assert.Empty(_ran);
        // 앞 작품의 쪽이 다 온 뒤에 다음 작품
        var order = _fake.Requests.Where(r => r.StartsWith('w')).Select(r => works.FindIndex(w => w.Pages.Any(p => r.Contains(p.Hash)))).ToList();
        Assert.Equal(order.Order(), order);
        Assert.Equal([GalleryJobState.Waiting, GalleryJobState.Receiving, GalleryJobState.Received], _seen.Where(j => j.Id == 11).Select(j => j.State).Distinct());
        Assert.Equal((6, 6), (line.JobOf(11)!.PagesDone, line.JobOf(11)!.PagesTotal));
    }

    [Fact]
    public async Task Add_AgainWhileItRuns_OrAfterItIsHere_ReceivesNothingMore()
    {
        _fake.Add(11, pages: 5);
        _fake.Delay = TimeSpan.FromMilliseconds(5);
        var info = Info(11);
        var line = Line();

        Assert.True(line.Add(info, false));
        Assert.False(line.Add(info, false));
        await Idle(line);
        Assert.False(line.Add(info, false));
        Assert.False(Line().Add(info, false));   // 창을 다시 연 뒤에도
        await Idle(line);

        Assert.Equal(5, PageRequests);
        Assert.Single(line.Jobs);
    }

    [Fact]
    public async Task Translate_AfterReceiving_RunsTheQueueOnThatWork()
    {
        _fake.Add(11, "chinese", pages: 4, artists: ["foo"]);
        var line = Line();

        Assert.True(line.Add(Info(11), translate: true));
        await Idle(line);

        var job = _ran.Single();
        Assert.Equal(BookLanguage.Chinese, job.Book.Language);
        Assert.Equal(Path.Combine(Root, "foo", "미번역", "중국어", "Work 11 (11)"), job.Book.Book.Path);
        Assert.Equal((ArtistZone.Raw, 4), (job.Book.Book.Zone, job.Files.Count));
        Assert.Equal("zh", job.Settings.TranslateSource);
        Assert.Equal((GalleryJobState.Done, 4, 1), (StateOf(line, 11), line.JobOf(11)!.PagesDone, line.Translated));
        Assert.Contains(_seen, j => j is { State: GalleryJobState.Translating, Percent: 50, Stage: "번역 중" });
        Assert.Empty(Store().Unfinished);   // 다음에 열어도 할 일로 안 뜸
        // 받아서 번역까지 하고 나도 받는 폴더에는 쪽 그림뿐 (번역 줄의 기록도 앱의 설정 폴더에 — 사용자 결정)
        Assert.All(Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories), f => Assert.Equal(".webp", Path.GetExtension(f)));
        Assert.Equal(["미번역"], Directory.GetFileSystemEntries(Path.Combine(Root, "foo")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Translate_AWorkThatIsHere_DoesNotReceiveIt()
    {
        _fake.Add(11, "chinese");
        var first = Line();
        first.Add(Info(11), false);
        await Idle(first);
        int before = PageRequests;
        var line = Line();

        Assert.True(line.Add(Info(11), translate: true));
        await Idle(line);

        Assert.Equal(before, PageRequests);
        Assert.Equal(GalleryJobState.Done, StateOf(line, 11));
        Assert.Equal(BookLanguage.Chinese, _ran.Single().Book.Language);   // 폴더에는 언어를 안 적으니 사이트의 정보로
    }

    [Fact]
    public async Task Received_WithoutTranslating_IsForgottenAsAWorkToTranslate()
    {
        // 번역할 작품으로 적어 뒀던 것을 사용자가 지우고 받기만 다시 함 — 다음에 할 일로 뜨면 안 됨
        _fake.Add(11);
        var first = Line(run: async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        first.Add(Info(11), translate: true);
        await Until(() => StateOf(first, 11) == GalleryJobState.Translating);
        first.StopAll();
        await Idle(first);
        Directory.Delete(first.JobOf(11)!.Path!, recursive: true);

        var line = Line();
        Assert.Empty(line.Jobs);
        line.Add(Info(11), translate: false);
        await Idle(line);

        Assert.Empty(Store().Unfinished);
    }

    [Fact]
    public async Task AWorkReceivedByAnotherProgram_IsKnownByItsNumber()
    {
        // 이름 끝의 번호가 같은 작품 폴더가 있으면 다시 안 받고 그 폴더를 번역함 (쪽의 이름·확장자는 제각각)
        _fake.Add(11, pages: 3);
        var mine = LibraryTestHelpers.MakeBook(Path.Combine(Root, "foo", "[foo] 받아 둔 것 (11)"), "a1.jpg", "a2.jpg", "a10.png");
        var line = Line();

        Assert.False(line.Add(Info(11), translate: false));
        Assert.True(line.Add(Info(11), translate: true));
        await Idle(line);

        Assert.Equal(0, PageRequests);
        Assert.Equal((mine, 3), (_ran.Single().Book.Book.Path, _ran.Single().Files.Count));
        Assert.Equal(GalleryJobState.Done, StateOf(line, 11));
    }

    [Fact]
    public async Task Translate_AskedWhileReceiving_IsAddedOn()
    {
        _fake.Add(11, pages: 3);
        var hold = new TaskCompletionSource();
        var line = Line();
        var info = Info(11);
        _fake.Hold = _ => hold.Task;
        line.Add(info, translate: false);
        await Until(() => StateOf(line, 11) == GalleryJobState.Receiving);

        Assert.True(line.Add(info, translate: true));
        Assert.False(line.Add(info, translate: true));   // 이미 덧붙음
        hold.SetResult();
        await Idle(line);

        Assert.Equal(GalleryJobState.Done, StateOf(line, 11));
        Assert.Equal(3, PageRequests);
        Assert.Single(_ran);
    }

    [Theory]
    [InlineData(GalleryJobState.Receiving)]
    [InlineData(GalleryJobState.Translating)]
    public async Task Translate_AskedWhileReceiving_IsRemembered_WhereverItIsStopped(GalleryJobState at)
    {
        // 받기만 시켰다가 받는 중에 번역까지 시키고 창을 닫음 — 다음에 열면 번역까지 할 작품이어야 함
        _fake.Add(11, pages: 3);
        var hold = new TaskCompletionSource();
        var line = Line(run: async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        var info = Info(11);
        _fake.Hold = _ => hold.Task;
        line.Add(info, translate: false);
        await Until(() => StateOf(line, 11) == GalleryJobState.Receiving);
        line.Add(info, translate: true);
        if (at == GalleryJobState.Translating) hold.SetResult();
        await Until(() => StateOf(line, 11) == at);

        line.StopAll();
        await Idle(line);

        Assert.True(Store().Of(11)!.Translate);
        Assert.Equal((GalleryJobState.Stopped, true), (StateOf(Line(), 11), Line().JobOf(11)!.Translate));
    }

    [Fact]
    public async Task Translate_AskedWhileItWaits_IsWrittenDownAtOnce()
    {
        // 차례를 기다리던 작품에 [번역]을 누르고 바로 창을 닫음 — 받기만 할 작품으로 남으면 안 됨
        _fake.Add(11);
        _fake.Add(12);
        var hold = new TaskCompletionSource();
        var line = Line();
        var (first, second) = (Info(11), Info(12));
        _fake.Hold = _ => hold.Task;
        line.Add(first, translate: false);
        line.Add(second, translate: false);
        await Until(() => StateOf(line, 11) == GalleryJobState.Receiving);

        Assert.True(line.Add(first, translate: true));
        Assert.True(line.Add(second, translate: true));

        // 앱이 그대로 죽어도 다음에 앎
        Assert.Equal([true, true], new[] { 11, 12 }.Select(id => Store().Of(id)!.Translate));
        line.Shut();
        hold.SetResult();
        await Idle(line);
        Assert.Equal((GalleryJobState.Stopped, true), (StateOf(Line(), 12), Line().JobOf(12)!.Translate));
    }

    [Fact]
    public async Task ReceivedToTranslate_WhenTheListCannotBeWritten_IsNotForgotten()
    {
        // 번역이 남은 작품의 목록을 못 쓰는 순간에 다 받음 — 받던 기록이라도 남아야 다음에 앎
        _fake.Add(11, "chinese", artists: ["foo"]);
        Directory.CreateDirectory(ToTranslate);
        var line = Line(run: async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        line.Add(Info(11), translate: true);
        await Until(() => StateOf(line, 11) == GalleryJobState.Translating);
        line.StopAll();
        await Idle(line);
        Assert.Equal([11], Store().Unfinished.Select(h => h.Id));   // 아직 못 쓰면 받던 기록을 그대로 두고
        Assert.True(File.Exists(Path.Combine(Root, "foo", ".nekoorg", "incoming", "11.json")));
        Directory.Delete(ToTranslate);

        var held = Store().Unfinished.Single();

        Assert.Equal((11, true, "chinese"), (held.Id, held.Complete, held.Language));
        Assert.Equal([11], Store().Unfinished.Select(h => h.Id));   // 목록으로 옮겨 적음
        Assert.False(Directory.Exists(Path.Combine(Root, "foo", ".nekoorg")));
    }

    [Fact]
    public async Task OneThatFails_DoesNotStopTheNext_AndCanBeTriedAgain()
    {
        var bad = _fake.Add(11, pages: 4);
        _fake.Add(12, pages: 2);
        var line = Line();
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains(bad.Pages[2].Hash) ? FakeGallerySite.Status(HttpStatusCode.InternalServerError) : null;

        line.Add(Info(11), true);
        line.Add(Info(12), false);
        await Idle(line);

        Assert.Equal((GalleryJobState.Failed, GalleryJobState.Received), (StateOf(line, 11), StateOf(line, 12)));
        Assert.False(string.IsNullOrWhiteSpace(line.JobOf(11)!.Error));
        _fake.Instead = null;
        line.Continue(11);
        await Idle(line);
        Assert.Equal((GalleryJobState.Done, null), (StateOf(line, 11), line.JobOf(11)!.Error));
        Assert.Single(_ran);
    }

    [Fact]
    public async Task Stop_TheOneThatIsReceived_KeepsItsPages_AndTheNextGoesOn()
    {
        _fake.Add(11, pages: 30);
        _fake.Add(12, pages: 2);
        _fake.Delay = TimeSpan.FromMilliseconds(5);
        var line = Line();
        line.Add(Info(11), false);
        line.Add(Info(12), false);
        await Until(() => line.JobOf(11)!.PagesDone >= 3);

        line.Stop(11);
        await Idle(line);

        Assert.Equal((GalleryJobState.Stopped, GalleryJobState.Received), (StateOf(line, 11), StateOf(line, 12)));
        int have = line.JobOf(11)!.PagesDone, before = PageRequests;
        Assert.InRange(have, 3, 29);
        line.Continue(11);
        await Idle(line);
        Assert.Equal(GalleryJobState.Received, StateOf(line, 11));
        Assert.InRange(PageRequests - before, 30 - have - 4, 30 - have);   // 이미 받은 쪽은 다시 안 청함 (멈출 때 오던 것이 더 있을 수 있음)
    }

    [Fact]
    public async Task Stop_OneThatWaits_IsNeverAsked()
    {
        _fake.Add(11);
        var waiting = _fake.Add(12);
        var hold = new TaskCompletionSource();
        var line = Line();
        var (first, second) = (Info(11), Info(12));
        _fake.Hold = _ => hold.Task;
        line.Add(first, false);
        line.Add(second, false);

        line.Stop(12);
        Assert.Equal(GalleryJobState.Stopped, StateOf(line, 12));
        hold.SetResult();
        await Idle(line);

        Assert.Equal(0, _fake.Count(waiting.Pages[0].Hash));
        Assert.Equal(GalleryJobState.Received, StateOf(line, 11));
    }

    [Fact]
    public async Task Leftovers_AreShownStopped_AndAskNothingUntilToldTo()
    {
        // 창을 여는 것만으로는 요청이 안 나감
        _fake.Add(11, pages: 20);
        _fake.Add(12);
        _fake.Delay = TimeSpan.FromMilliseconds(5);
        var first = Line();
        first.Add(Info(11), translate: true);
        first.Add(Info(12), translate: false);
        await Until(() => first.JobOf(11)!.PagesDone >= 2);
        first.StopAll();
        await Idle(first);
        _fake.Requests.Clear();

        var line = Line();

        Assert.Equal([(11, GalleryJobState.Stopped, true), (12, GalleryJobState.Stopped, false)], line.Jobs.Select(j => (j.Id, j.State, j.Translate)));
        Assert.Equal((20, "Work 11"), (line.JobOf(11)!.PagesTotal, line.JobOf(11)!.Title));
        Assert.InRange(line.JobOf(11)!.PagesDone, 2, 19);
        await Task.Delay(50);
        Assert.Empty(_fake.Requests);
        line.ContinueAll();
        await Idle(line);
        Assert.Equal([GalleryJobState.Done, GalleryJobState.Received], line.Jobs.Select(j => j.State));   // '받고 번역'이었던 것은 번역까지
    }

    [Fact]
    public async Task Leftovers_ReceivedButNotTranslated_OnlyTranslate()
    {
        _fake.Add(11, "chinese");
        var first = Line(run: async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        first.Add(Info(11), translate: true);
        await Until(() => StateOf(first, 11) == GalleryJobState.Translating);
        first.StopAll();
        await Idle(first);
        Assert.Equal(GalleryJobState.Stopped, StateOf(first, 11));
        _ran.Clear();
        _fake.Requests.Clear();

        var line = Line();
        Assert.Equal((GalleryJobState.Stopped, "Work 11"), (StateOf(line, 11), line.JobOf(11)!.Title));
        line.Continue(11);
        await Idle(line);

        Assert.Equal(GalleryJobState.Done, StateOf(line, 11));
        Assert.Equal(BookLanguage.Chinese, _ran.Single().Book.Language);
        Assert.Empty(_fake.Requests);
    }

    [Fact]
    public async Task Leftovers_ReceivedBeforeTitlesWereLookedAt_AreNotTranslated()
    {
        // 제목을 거르기 전에 받아 놓은 작품: 폴더는 그대로 두고 줄에는 안 넣음
        using var ban = GalleryTestHelpers.Banned(words: ["zq"]);
        _fake.Add(11);
        _fake.Add(12);
        var first = Line(run: async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; });
        first.Add(Info(11), translate: true);
        first.Add(Info(12), translate: true);
        await Until(() => StateOf(first, 11) == GalleryJobState.Translating && StateOf(first, 12) == GalleryJobState.Queued);
        first.StopAll();
        await Idle(first);
        string folder = Store().Of(11)!.Path;
        File.WriteAllText(ToTranslate, File.ReadAllText(ToTranslate).Replace("Work 11", "Work 11 (zq)"));

        var line = Line();

        Assert.Equal(12, Assert.Single(line.Jobs).Id);
        Assert.Equal(3, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task Translating_IsOneWorkAtATime_WhileReceivingGoesOn()
    {
        _fake.Add(11);
        _fake.Add(12);
        _fake.Add(13);
        var go = new TaskCompletionSource();
        int now = 0, most = 0;
        var line = Line(run: async (job, _) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref now));
            await go.Task;
            Interlocked.Decrement(ref now);
            return AllDone(job);
        });

        foreach (int id in new[] { 11, 12, 13 }) line.Add(Info(id), translate: true);
        // 첫 작품을 번역하는 동안 나머지를 다 받음
        await Until(() => StateOf(line, 13) == GalleryJobState.Queued);
        Assert.Equal((GalleryJobState.Translating, GalleryJobState.Queued), (StateOf(line, 11), StateOf(line, 12)));
        go.SetResult();
        await Idle(line);

        Assert.Equal(1, most);
        Assert.Equal([11, 12, 13], _ran.Select(j => int.Parse(j.Book.Book.Name.Split('(')[1].TrimEnd(')'))));
        Assert.All(line.Jobs, j => Assert.Equal(GalleryJobState.Done, j.State));
    }

    [Fact]
    public async Task TranslatorStuck_TwoWorksInARow_StopsTranslating_ButNotReceiving()
    {
        for (int id = 11; id <= 14; id++) _fake.Add(id);
        var last = _fake.Works[3];
        bool stuck = true;
        var go = new TaskCompletionSource();
        var late = new TaskCompletionSource();
        var infos = Enumerable.Range(11, 4).Select(Info).ToList();
        _fake.Hold = r => last.Pages.Any(p => r.RequestUri!.AbsolutePath.Contains(p.Hash)) ? late.Task : Task.CompletedTask;
        var line = Line(run: async (job, _) => { await go.Task; return stuck ? Nothing(job) : AllDone(job); });

        foreach (var info in infos) line.Add(info, translate: true);
        // 13은 번역을 기다리고 14는 아직 받는 중일 때 번역 줄이 멈춤
        await Until(() => StateOf(line, 13) == GalleryJobState.Queued && StateOf(line, 14) == GalleryJobState.Receiving);
        go.SetResult();
        await Until(() => StateOf(line, 13) == GalleryJobState.Stopped);
        late.SetResult();
        await Idle(line);

        Assert.Equal(2, _ran.Count);
        Assert.Equal([GalleryJobState.Partial, GalleryJobState.Partial, GalleryJobState.Stopped, GalleryJobState.Stopped], line.Jobs.Select(j => j.State));
        Assert.All(line.Jobs.Skip(2), j => Assert.False(string.IsNullOrWhiteSpace(j.Error)));   // 왜 멈췄는지
        Assert.All(line.Jobs, j => Assert.True(Directory.Exists(j.Path)));   // 받기는 끝까지
        // 사용자가 이어 하면 다시 돎
        stuck = false;
        line.Continue(13);
        await Idle(line);
        Assert.Equal((GalleryJobState.Done, GalleryJobState.Stopped), (StateOf(line, 13), StateOf(line, 14)));
        line.ContinueAll();
        await Idle(line);
        Assert.Equal(GalleryJobState.Done, StateOf(line, 14));
    }

    [Fact]
    public async Task TranslationThatCannotRun_IsAFailure_AndTheRestWait()
    {
        _fake.Add(11);
        _fake.Add(12);
        var line = Line(run: (_, _) => throw new InvalidOperationException("모델이 없음"));

        line.Add(Info(11), true);
        await Idle(line);
        line.Add(Info(12), true);   // 사용자가 새로 시킨 것은 다시 해 봄
        await Idle(line);

        Assert.Equal([GalleryJobState.Failed, GalleryJobState.Failed], line.Jobs.Select(j => j.State));
        Assert.Contains("모델이 없음", line.JobOf(11)!.Error);
        Assert.Equal(2, _ran.Count);
    }

    [Theory]
    [InlineData("korean", "ko")]
    [InlineData("french", "ko")]
    [InlineData("english", "ko")]
    [InlineData("japanese", "en")]
    public async Task WorksThatCannotBeTranslated_AreOnlyReceived(string language, string target)
    {
        _settings = new AppSettings { TranslateTarget = target };
        _fake.Add(11, language);
        var line = Line();

        Assert.False(string.IsNullOrWhiteSpace(GalleryLine.WhyNotTranslate(language, _settings)));
        Assert.True(line.Add(Info(11), translate: true));
        await Idle(line);

        Assert.Equal((GalleryJobState.Received, false), (StateOf(line, 11), line.JobOf(11)!.Translate));
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task StopAll_LeavesNothingRunning()
    {
        _fake.Add(11, pages: 40);
        _fake.Add(12, pages: 40);
        _fake.Delay = TimeSpan.FromMilliseconds(5);
        var line = Line();
        line.Add(Info(11), true);
        line.Add(Info(12), true);
        await Until(() => line.JobOf(11)!.PagesDone >= 2);

        line.StopAll();
        await Idle(line);

        Assert.All(line.Jobs, j => Assert.Equal((GalleryJobState.Stopped, false), (j.State, j.Stopping)));
        int requests = _fake.Requests.Count;
        await Task.Delay(50);
        Assert.Equal(requests, _fake.Requests.Count);
        Assert.False(line.Busy);
    }

    [Fact]
    public async Task Stop_JustAsTheWorkIsAllHere_DoesNotStartTranslating()
    {
        // 다 받아 제자리로 옮기는 사이에 멈추라고 함(창을 닫음) — 번역이 시작되면 창이 그 작품이 다 될 때까지 안 닫힘
        _fake.Add(11);
        var line = Line();
        line.Receiver.BeforeMove = line.StopAll;

        line.Add(Info(11), translate: true);
        await Idle(line);

        Assert.Equal((GalleryJobState.Stopped, false), (StateOf(line, 11), line.JobOf(11)!.Stopping));
        Assert.True(Directory.Exists(line.JobOf(11)!.Path));
        Assert.Empty(_ran);
        Assert.Equal([11], Store().Unfinished.Select(h => h.Id));   // 다음에 이어 번역
    }

    [Fact]
    public async Task Shut_StopsEverything_AndTakesNothingMore()
    {
        // 창을 닫는 중에 눌린 것이 들어가면 그 작품이 다 될 때까지 창이 안 닫히거나, 닫힌 뒤에 요청이 나감
        _fake.Add(11, pages: 40);
        _fake.Add(12);
        _fake.Delay = TimeSpan.FromMilliseconds(5);
        var (first, second) = (Info(11), Info(12));
        var line = Line();
        line.Add(first, translate: true);
        await Until(() => line.JobOf(11)!.PagesDone >= 2);

        line.Shut();
        Assert.False(line.Add(second, translate: true));
        await Idle(line);
        line.Continue(11);
        line.ContinueAll();
        await Idle(line);

        Assert.Equal([(11, GalleryJobState.Stopped)], line.Jobs.Select(j => (j.Id, j.State)));
        int requests = _fake.Requests.Count;
        await Task.Delay(50);
        Assert.Equal(requests, _fake.Requests.Count);
        Assert.Null(Store().Of(12));
    }

    [Fact]
    public async Task Translating_DoesNotStartByItself_WhileItIsHeld()
    {
        // 결과 창이 떠 있는 동안 받던 작품이 다 와도 번역을 시작하지 않음 — 결과 창과 같은 모델을 다툼
        _fake.Add(11);
        var line = Line();

        Assert.True(line.TryHoldTranslating());
        line.Add(Info(11), translate: true);
        await Idle(line);
        Assert.Equal(GalleryJobState.Queued, StateOf(line, 11));
        Assert.Empty(_ran);

        line.ReleaseTranslating();
        await Idle(line);
        Assert.Equal(GalleryJobState.Done, StateOf(line, 11));
    }

    [Fact]
    public async Task Translating_CannotBeHeld_OnceItRuns()
    {
        _fake.Add(11);
        var go = new TaskCompletionSource();
        var line = Line(run: async (job, _) => { await go.Task; return AllDone(job); });
        line.Add(Info(11), translate: true);
        await Until(() => StateOf(line, 11) == GalleryJobState.Translating);

        Assert.False(line.TryHoldTranslating());
        go.SetResult();
        await Idle(line);
        Assert.True(line.TryHoldTranslating());
    }

    [Fact]
    public async Task Discard_ClearsAHalfReceivedWork_ButKeepsAReceivedOne()
    {
        _fake.Add(11, pages: 40, artists: ["foo"]);
        _fake.Add(12, artists: ["foo"]);
        var line = Line(run: (_, _) => throw new InvalidOperationException("x"));
        line.Add(Info(12), true);
        await Idle(line);
        _fake.Delay = TimeSpan.FromMilliseconds(5);
        line.Add(Info(11), true);
        await Until(() => line.JobOf(11)!.PagesDone >= 2);
        line.Discard(11);   // 도는 중에는 안 버림
        Assert.NotNull(line.JobOf(11));
        line.Stop(11);
        await Idle(line);

        line.Discard(11);
        line.Discard(12);

        Assert.Empty(line.Jobs);
        Assert.False(Directory.Exists(Path.Combine(Root, "foo", ".nekoorg", "incoming")));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(Root, "foo", "미번역", "일본어", "Work 12 (12)"), "*.webp").Length);
        Assert.Empty(Store().Unfinished);   // 다음에 다시 안 뜸
    }

    [Fact]
    public async Task AWorkWithNoRoomForIt_FailsInTheLine_WithTheReason()
    {
        _fake.Add(11, artists: ["foo"]);
        // 그림이 없는 폴더라 받은 작품은 아님 — 덮지도 섞지도 않음
        LibraryTestHelpers.MakeBook(Path.Combine(Root, "foo", "미번역", "일본어", "Work 11 (11)"), "note.txt");
        var line = Line();

        line.Add(Info(11), false);
        await Idle(line);

        Assert.Equal(GalleryJobState.Failed, StateOf(line, 11));
        Assert.False(string.IsNullOrWhiteSpace(line.JobOf(11)!.Error));
        Assert.Equal(0, PageRequests);
    }

    [Fact]
    public void ARefusedWork_IsNotAdded()
    {
        using var ban = GalleryTestHelpers.Banned(tags: ["zzban"]);
        _fake.Add(11, tags: ["male:zzban"]);
        var line = Line();

        Assert.False(line.Add(Info(11), true));
        Assert.Empty(line.Jobs);
    }

    [Fact]
    public async Task TitleAuto_IsAskedOncePerRun_AndReachesTheWorks()
    {
        _settings = new AppSettings { TranslateTarget = "ko", TitleAutoTranslate = true };
        _fake.Add(11);
        _fake.Add(12);
        _fake.Add(13);
        int asked = 0;
        GalleryLine line = null!;
        // 첫 작품의 번역은 둘째가 차례를 기다릴 때까지 안 끝남 (한 번 이어 도는 사이에 둘을 번역)
        line = Line(titleAuto: _ => { asked++; return Task.FromResult(true); },
            run: async (job, _) => { if (job.Book.Book.Name.Contains("(11)")) await Until(() => StateOf(line, 12) == GalleryJobState.Queued); return AllDone(job); });

        line.Add(Info(13), false);
        await Idle(line);
        Assert.Equal(0, asked);   // 번역할 것이 없으면 안 물음
        line.Add(Info(11), true);
        line.Add(Info(12), true);
        await Idle(line);

        Assert.Equal(1, asked);
        Assert.All(_ran, j => Assert.True(j.Settings.TitleAutoOn));
    }

    [Fact]
    public async Task PartlyTranslated_KeepsItsNotes_AndCanGoOn()
    {
        _fake.Add(11, pages: 3);
        int run = 0;
        var line = Line(run: (job, _) => Task.FromResult(run++ == 0
            ? new BookRunResult(BookRunState.Partial, 3, ["001.webp", "002.webp"], 0, 1, ["3쪽을 번역하지 못함"])
            : AllDone(job)));

        line.Add(Info(11), true);
        await Idle(line);

        var job = line.JobOf(11)!;
        Assert.Equal((GalleryJobState.Partial, 2, 3), (job.State, job.PagesDone, job.PagesTotal));
        Assert.Equal(["3쪽을 번역하지 못함"], job.Notes);
        line.Continue(11);
        await Idle(line);
        Assert.Equal(GalleryJobState.Done, StateOf(line, 11));
        Assert.Equal(["003.webp"], _ran[1].Files.Select(Path.GetFileName));   // 남은 쪽만
    }
}
