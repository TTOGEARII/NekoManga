using NekoManga.Core.Engine;
using NekoManga.Core.Library;

namespace NekoManga.Core.Gallery;

/// <summary>줄에 든 작품의 상태</summary>
public enum GalleryJobState
{
    /// <summary>받을 차례를 기다림</summary>
    Waiting,
    /// <summary>받는 중</summary>
    Receiving,
    /// <summary>다 받음 (번역은 안 시킴)</summary>
    Received,
    /// <summary>번역할 차례를 기다림</summary>
    Queued,
    /// <summary>번역 중</summary>
    Translating,
    /// <summary>번역까지 끝남</summary>
    Done,
    /// <summary>번역하지 못한 쪽이 있음</summary>
    Partial,
    /// <summary>멈춤 (이어 할 수 있음)</summary>
    Stopped,
    /// <summary>못 함 (까닭은 Error — 다시 할 수 있음)</summary>
    Failed,
}

/// <summary>줄에 든 작품 하나 (바뀔 때마다 새로 만듦)</summary>
/// <param name="Id">작품 번호</param>
/// <param name="Title">제목</param>
/// <param name="Translate">받은 뒤 번역할지</param>
/// <param name="State">상태</param>
/// <param name="PagesDone">끝난 쪽 수 (받는 중이면 받은 쪽, 번역 중이면 끝난 쪽)</param>
/// <param name="PagesTotal">전체 쪽 수 (번역 중이면 돌 쪽)</param>
/// <param name="Percent">지금 하는 일의 진행률 0~100</param>
/// <param name="Stage">지금 걸음의 글 (번역 중일 때)</param>
/// <param name="Path">받은 작품의 폴더 (다 못 받았으면 null)</param>
/// <param name="Notes">알림·경고 (화면 글)</param>
/// <param name="Error">못 했거나 멈춘 까닭 (화면 글 — 사용자가 멈춘 것이면 null)</param>
/// <param name="Stopping">멈추라고 했고 멈추기를 기다리는 중인지</param>
public sealed record GalleryJob(int Id, string Title, bool Translate, GalleryJobState State, int PagesDone, int PagesTotal, double Percent, string Stage, string? Path,
    IReadOnlyList<string> Notes, string? Error, bool Stopping)
{
    /// <summary>줄에서 아직 돌거나 차례를 기다리는지</summary>
    public bool Active => State is GalleryJobState.Waiting or GalleryJobState.Receiving or GalleryJobState.Queued or GalleryJobState.Translating;

    /// <summary>다시 시킬 수 있는지 (멈춤·실패·일부만 번역됨)</summary>
    public bool CanContinue => State is GalleryJobState.Stopped or GalleryJobState.Failed or GalleryJobState.Partial;
}

/// <summary>갤러리 찾기의 줄 — 작품을 하나씩 받고, 번역까지 시킨 작품은 받는 대로 하나씩 번역함 (받기와 번역은 나란히)</summary>
/// <remarks>
/// 번역은 작가 폴더의 번역 줄(BookQueue)을 작품 하나씩 부름 — 작품마다의 설정·기록·멈춤 규칙이 거기 있음.
/// 번역 줄이 스스로 멈추면(번역기가 막힘·오류) 남은 번역은 까닭과 함께 멈추고 받기는 계속함. 사용자가 다시 시키면 풀림.
/// 앞서 못 끝낸 작품은 멈춘 채로 듦 — 시키기 전에는 아무 요청도 안 나감
/// </remarks>
public sealed class GalleryLine
{
    /// <summary>줄의 작품 하나와 그 일감</summary>
    private sealed class Item(GalleryJob job)
    {
        internal GalleryJob Job = job;
        internal GalleryInfo? Info;               // 사이트의 정보 (앞서 못 끝낸 작품은 받을 때 읽음)
        internal CancellationTokenSource? Cts;    // 도는 중일 때만
    }

    private readonly object _gate = new();
    private readonly GallerySite _site;
    private readonly AppSettings _settings;
    private readonly GalleryStore _store;
    private readonly GalleryReceiver _receiver;
    private readonly List<Item> _items = [];   // 넣은 차례
    private Task _receiving = Task.CompletedTask, _translating = Task.CompletedTask;
    private bool _receiveBusy, _translateBusy;
    private string? _halted;                   // 번역 줄이 스스로 멈춘 까닭 (사용자가 다시 시킬 때까지)
    private bool _shut;                        // 창이 닫힘 (더는 안 받음)
    private bool _held;                        // 번역을 시작하지 않고 기다림 (결과 창이 떠 있음)

    /// <summary>줄을 만듦 — 앞서 못 끝낸 작품을 멈춘 채로 넣어 둠</summary>
    /// <param name="site">사이트</param>
    /// <param name="settings">사용자 설정 (번역이 작품마다 사본을 씀)</param>
    /// <param name="root">받는 폴더</param>
    /// <param name="store">받은 작품들</param>
    public GalleryLine(GallerySite site, AppSettings settings, string root, GalleryStore store)
    {
        (_site, _settings, _store, _receiver) = (site, settings, store, new GalleryReceiver(site, root));
        Queue = new BookQueue(settings);
        foreach (var held in store.Unfinished)
        {
            bool translate = held.Translate && WhyNotTranslate(held.Language, settings) == null;
            // 받아 놓고 번역만 남았는데 지금은 번역할 수 없으면 할 일이 없음 (제목을 거르기 전에 받은 작품도 — 받다 만 것은 받기가 막고, 줄에서 치울 수 있게 둠)
            if (held.Complete && (!translate || GalleryInfo.IsMinorTitle(held.Title))) continue;
            _items.Add(new Item(new GalleryJob(held.Id, held.Title, translate, GalleryJobState.Stopped, held.PagesDone, held.PagesTotal, 0, "", held.Complete ? held.Path : null, [], null, false)));
        }
    }

    /// <summary>번역 줄 (작가 폴더의 것 — 시험·하네스가 작품을 도는 대역을 꽂음)</summary>
    public BookQueue Queue { get; init; }

    /// <summary>시험용: 받는 부품 (받기가 끝나는 때를 붙듦)</summary>
    internal GalleryReceiver Receiver => _receiver;

    /// <summary>제목 자동 번역을 할지 묻는 일 (번역을 시작할 때마다 한 번 — ChatGPT 로그인을 봄). 비면 안 함</summary>
    public Func<CancellationToken, Task<bool>>? TitleAuto { get; init; }

    /// <summary>작품의 상태가 바뀔 때 (일하는 스레드에서 차례대로 옴 — 오래 걸리는 일을 하지 말 것)</summary>
    public event Action<GalleryJob>? Changed;

    /// <summary>줄의 작품들 (넣은 차례)</summary>
    public IReadOnlyList<GalleryJob> Jobs { get { lock (_gate) return [.. _items.Select(i => i.Job)]; } }

    /// <summary>입력: 작품 번호 / 반환: 줄에 든 그 작품 (없으면 null)</summary>
    public GalleryJob? JobOf(int id) { lock (_gate) return Find(id)?.Job; }

    /// <summary>받기나 번역이 도는 중인지</summary>
    public bool Busy { get { lock (_gate) return _receiveBusy || _translateBusy; } }

    /// <summary>번역이 도는 중인지</summary>
    public bool Translating { get { lock (_gate) return _translateBusy; } }

    /// <summary>이 줄이 다 받은 작품 수</summary>
    public int Received { get; private set; }

    /// <summary>이 줄이 번역한 작품 수 (한 쪽이라도 번역까지 끝난 작품)</summary>
    public int Translated { get; private set; }

    /// <summary>입력: 작품의 언어 이름 (사이트의 글)·설정 / 반환: 번역할 수 없는 까닭 (화면 글, 할 수 있으면 null)</summary>
    public static string? WhyNotTranslate(string language, AppSettings settings) =>
        ArtistSorter.Refusal(settings) != null ? Loc.T("번역 언어가 한국어일 때만 받은 작품을 바로 번역할 수 있다냥")
        : GalleryLanguages.BookOf(language) switch
        {
            BookLanguage.Japanese or BookLanguage.Chinese => null,
            BookLanguage.Korean => Loc.T("이미 한국어 작품이다냥"),
            _ => Loc.T("일본어·중국어 작품만 번역할 수 있다냥"),
        };

    /// <summary>작품을 줄에 넣음 (이미 도는 작품이면 번역만 덧붙이고, 이미 받은 작품이면 번역만 함)</summary>
    /// <param name="info">작품</param>
    /// <param name="translate">받은 뒤 번역할지 (번역할 수 없는 작품이면 받기만)</param>
    /// <returns>새로 할 일이 생겼으면 true</returns>
    /// <remarks>자리를 잡느라 파일을 쓰니 화면 스레드에서 부르지 말 것. 자리를 못 잡으면 까닭과 함께 실패한 줄로 넣음</remarks>
    public bool Add(GalleryInfo info, bool translate)
    {
        if (info.Refusal != GalleryRefusal.None) return false;
        translate &= WhyNotTranslate(info.Language, _settings) == null;
        lock (_gate)
        {
            if (_shut) return false;
            var item = Find(info.Id);
            var held = _store.Of(info.Id);
            if (item is { Job.Active: true })
            {
                if (!translate || item.Job.Translate) return false;
                Set(item, item.Job with { Translate = true });
                _store.Mark(info.Id, translate: true);   // 차례가 오기 전에 창을 닫아도 다음에 알게
                return true;
            }
            // 이미 받은 작품은 다시 안 받음
            if (held is { Complete: true } && !translate) return false;
            if (item == null) _items.Add(item = new Item(new GalleryJob(info.Id, info.Title, translate, GalleryJobState.Waiting, 0, info.Pages.Count, 0, "", null, [], null, false)));
            item.Info = info;
            Start(item, translate);
            return true;
        }
    }

    /// <summary>고른 작품들을 목록의 차례대로 줄에 넣음</summary>
    /// <param name="picks">고른 작품들로 할 수 있는 일</param>
    /// <param name="translate">받은 뒤 번역까지 할지 (번역할 수 없는 작품은 받기만)</param>
    /// <returns>새로 할 일이 생긴 작품 수</returns>
    /// <remarks>파일을 쓰니 화면 스레드에서 부르지 말 것</remarks>
    public int Add(GalleryPicks picks, bool translate) => (translate ? picks.Works : picks.Receive).Count(info => Add(info, translate));

    /// <summary>입력: 작품 번호 / 기능: 멈췄거나 못 한 작품을 이어 함 (다 받은 작품이면 번역만)</summary>
    public void Continue(int id)
    {
        lock (_gate)
            if (!_shut && Find(id) is { Job.CanContinue: true } item) Start(item, item.Job.Translate);
    }

    /// <summary>멈췄거나 못 한 작품을 전부 이어 함</summary>
    public void ContinueAll()
    {
        // 번역을 하다 만 것(일부만 됨)은 까닭이 그대로일 수 있어 하나씩만 이어 함
        foreach (var job in Jobs.Where(j => j.State is GalleryJobState.Stopped or GalleryJobState.Failed)) Continue(job.Id);
    }

    /// <summary>입력: 작품 번호 / 기능: 그 작품을 멈춤 (차례를 기다리던 것은 바로, 도는 중이면 걸음의 경계에서)</summary>
    public void Stop(int id)
    {
        lock (_gate)
            if (Find(id) is { } item) Stop(item);
    }

    /// <summary>줄 전부를 멈춤 (다 멈추는 것은 WhenIdle로 기다림)</summary>
    public void StopAll()
    {
        lock (_gate)
            foreach (var item in _items) Stop(item);
    }

    /// <summary>줄을 닫음 — 전부 멈추고 더는 아무것도 안 받음 (창을 닫을 때. 다 멈추는 것은 WhenIdle로 기다림)</summary>
    public void Shut()
    {
        lock (_gate)
        {
            _shut = true;
            foreach (var item in _items) Stop(item);
        }
    }

    /// <summary>번역이 저절로 시작되지 않게 붙듦 (결과 창이 떠 있는 동안 — 같은 모델을 다툼. 받기는 계속함)</summary>
    /// <returns>붙들었으면 true, 이미 번역이 도는 중이면 false</returns>
    public bool TryHoldTranslating()
    {
        lock (_gate) return !_translateBusy && (_held = true);
    }

    /// <summary>붙든 번역을 놓음 — 그사이 받은 작품의 번역을 시작함</summary>
    public void ReleaseTranslating()
    {
        lock (_gate)
        {
            _held = false;
            Pump();
        }
    }

    /// <summary>입력: 작품 번호 / 기능: 쉬는 작품을 줄에서 뺌 — 받다 만 것은 받던 자리도 치우고, 다 받은 것은 폴더를 두고 할 일 표시만 지움</summary>
    public void Discard(int id)
    {
        lock (_gate)
        {
            if (Find(id) is not { Job.Active: false } item) return;
            if (_store.Of(id) is { } held)
            {
                if (held.Complete) _store.Mark(id, translate: false);
                else
                {
                    try { GalleryReceiver.Discard(held); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Set(item, item.Job with { State = GalleryJobState.Failed, Error = Loc.F($"받던 것을 치우지 못했다냥 — {ex.Message}") });
                        return;
                    }
                    _store.Remove(id);
                }
            }
            _items.Remove(item);
        }
    }

    /// <summary>반환: 받기와 번역이 다 쉴 때 끝나는 일</summary>
    public async Task WhenIdle()
    {
        while (true)
        {
            Task receiving, translating;
            lock (_gate)
            {
                if (!_receiveBusy && !_translateBusy) return;
                (receiving, translating) = (_receiving, _translating);
            }
            await Task.WhenAll(receiving, translating).ConfigureAwait(false);
        }
    }

    // ── 자물쇠 안에서 부르는 것 ──

    private Item? Find(int id) => _items.FirstOrDefault(i => i.Job.Id == id);

    /// <summary>작품의 상태를 바꾸고 알림</summary>
    private void Set(Item item, GalleryJob job)
    {
        item.Job = job;
        Changed?.Invoke(job);
    }

    /// <summary>작품을 차례에 세움 — 다 받은 작품은 번역 차례로, 아니면 받을 차례로 (사용자가 시킨 것이라 번역 줄의 멈춤도 풂)</summary>
    private void Start(Item item, bool translate)
    {
        var held = _store.Of(item.Job.Id);
        var job = item.Job with { Translate = translate, Error = null, Notes = [], Stage = "", Percent = 0, Stopping = false };
        if (translate) _halted = null;
        if (held is { Complete: true })
        {
            if (!translate) return;
            // 폴더만으로는 모르는 것(온 제목·언어)을 사이트의 정보로 채워 적음
            if (item.Info is { } known) _store.Put(held with { Title = known.Title, Language = known.Language });
            _store.Mark(held.Id, translate: true);
            Set(item, job with { State = GalleryJobState.Queued, PagesDone = 0, PagesTotal = held.PagesDone, Path = held.Path });
        }
        else
        {
            // 차례가 오기 전에 창을 닫아도 다음에 줄에 보이게 자리부터 잡음
            try
            {
                if (item.Info is { } info) _store.Put(held = _receiver.Reserve(info, translate, held));
                Set(item, job with { State = GalleryJobState.Waiting, PagesDone = held?.PagesDone ?? 0, Path = null });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Set(item, job with { State = GalleryJobState.Failed, Error = ex.Message });
                return;
            }
        }
        Pump();
    }

    private void Stop(Item item)
    {
        switch (item.Job.State)
        {
            case GalleryJobState.Waiting or GalleryJobState.Queued:
                Set(item, item.Job with { State = GalleryJobState.Stopped });
                break;
            case GalleryJobState.Receiving or GalleryJobState.Translating when !item.Job.Stopping:
                Set(item, item.Job with { Stopping = true });
                item.Cts?.Cancel();
                break;
        }
    }

    /// <summary>쉬는 일꾼에게 할 일이 있으면 깨움</summary>
    private void Pump()
    {
        if (!_receiveBusy && _items.Any(i => i.Job.State == GalleryJobState.Waiting))
        {
            _receiveBusy = true;
            _receiving = Task.Run(ReceiveLoop);
        }
        if (!_translateBusy && !_held && _items.Any(i => i.Job.State == GalleryJobState.Queued))
        {
            _translateBusy = true;
            _translating = Task.Run(TranslateLoop);
        }
    }

    /// <summary>입력: 고를 상태·바꿀 상태 / 반환: 그 상태의 첫 작품 (없으면 null — 이때 done으로 일꾼이 쉰다고 적음)</summary>
    private Item? Take(GalleryJobState waiting, GalleryJobState running, Action done)
    {
        lock (_gate)
        {
            var item = _items.FirstOrDefault(i => i.Job.State == waiting);
            if (item == null) { done(); return null; }
            item.Cts = new CancellationTokenSource();
            Set(item, item.Job with { State = running, Percent = 0 });
            return item;
        }
    }

    // ── 일꾼 ──

    /// <summary>받을 작품이 없어질 때까지 하나씩 받음</summary>
    private async Task ReceiveLoop()
    {
        while (Take(GalleryJobState.Waiting, GalleryJobState.Receiving, () => _receiveBusy = false) is { } item)
        {
            using var cts = item.Cts!;
            GalleryHeld? held = null;
            string? error = null;
            try
            {
                var info = item.Info ??= await _site.InfoAsync(item.Job.Id, cts.Token).ConfigureAwait(false);
                held = await _receiver.ReceiveAsync(info, item.Job.Translate, _store.Of(item.Job.Id),
                    (done, total) => { lock (_gate) Set(item, item.Job with { PagesDone = done, PagesTotal = total, Percent = 100.0 * done / Math.Max(1, total) }); }, cts.Token,
                    // 번역이 남은 작품으로 적음 (받는 사이에 번역이 덧붙은 것까지, 받기만 한 작품이면 앞서 적어 둔 것을 지움)
                    arrived => { lock (_gate) { _store.Put(arrived); return _store.Mark(arrived.Id, item.Job.Translate); } }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.Message; }
            lock (_gate)
            {
                item.Cts = null;
                if (held != null)
                {
                    Received++;
                    var job = item.Job with { Path = held.Path, Stopping = false, Percent = 100 };
                    Set(item, !job.Translate ? job with { State = GalleryJobState.Received }
                        // 다 받은 뒤에 멈춤이 온 것은 번역을 시작하지 않음
                        : item.Job.Stopping ? job with { State = GalleryJobState.Stopped }
                        : _halted != null ? job with { State = GalleryJobState.Stopped, Error = _halted }
                        : job with { State = GalleryJobState.Queued, PagesDone = 0, Percent = 0 });
                    Pump();
                }
                else
                {
                    // 다음에 창을 열 때도 번역할 작품인지 알게
                    if (_store.Of(item.Job.Id) != null) _store.Mark(item.Job.Id, item.Job.Translate);
                    Set(item, item.Job with { State = error == null ? GalleryJobState.Stopped : GalleryJobState.Failed, Error = error, Stopping = false });
                }
            }
        }
    }

    /// <summary>번역할 작품이 없어질 때까지 하나씩 번역함</summary>
    private async Task TranslateLoop()
    {
        bool? titleAuto = null;
        while (Take(GalleryJobState.Queued, GalleryJobState.Translating, () => _translateBusy = false) is { } item)
        {
            using var cts = item.Cts!;
            var held = _store.Of(item.Job.Id)!;
            QueueOutcome? outcome = null;
            string? error = null;
            try
            {
                titleAuto ??= TitleAuto != null && await TitleAuto(cts.Token).ConfigureAwait(false);
                var book = BookScanner.Scan(held.Artist, cts.Token).Books.FirstOrDefault(b => string.Equals(b.Path, held.Path, StringComparison.OrdinalIgnoreCase))
                           ?? throw new IOException(Loc.F($"작품 폴더를 찾지 못했다냥 — 받은 뒤에 옮겼거나 지웠다냥 ({held.Path})"));
                outcome = await Queue.RunAsync(held.Artist, [new QueueBook(book, GalleryLanguages.BookOf(held.Language))], titleAuto.Value,
                    new Relay(p => { lock (_gate) if (p.Result == null) Set(item, item.Job with { PagesDone = p.PagesDone, PagesTotal = p.PagesTotal, Percent = p.Percent, Stage = p.Stage }); }), cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.Message; }
            lock (_gate)
            {
                item.Cts = null;
                var result = outcome?.Books[0].Result;
                if (result is { Translated: > 0 }) Translated++;
                var state = error != null ? GalleryJobState.Failed : result?.State switch
                {
                    BookRunState.Done => GalleryJobState.Done,
                    BookRunState.Partial or BookRunState.Skipped => GalleryJobState.Partial,
                    BookRunState.Failed => GalleryJobState.Failed,
                    _ => GalleryJobState.Stopped,
                };
                if (state == GalleryJobState.Done) _store.Put(_store.Of(held.Id)! with { Translated = true });
                // 한 번 돌고 난 작품은 다음에 할 일로 안 뜸 (멈췄거나 못 돈 것은 뜸)
                if (state is GalleryJobState.Done or GalleryJobState.Partial) _store.Mark(held.Id, translate: false);
                Set(item, item.Job with
                {
                    State = state, Stage = "", Stopping = false, Error = error ?? result?.Error, Notes = result?.Notes ?? [],
                    PagesDone = result?.Translated ?? item.Job.PagesDone, PagesTotal = result?.Pages ?? item.Job.PagesTotal, Percent = state == GalleryJobState.Done ? 100 : item.Job.Percent,
                });
                // 번역 줄이 스스로 멈췄으면(번역기가 막힘·오류) 남은 번역도 까닭과 함께 멈춤
                if (outcome is { Stopped: true, StopReason: { } reason })
                {
                    _halted = reason;
                    foreach (var other in _items.Where(i => i.Job.State == GalleryJobState.Queued)) Set(other, other.Job with { State = GalleryJobState.Stopped, Error = reason });
                }
            }
        }
    }

    /// <summary>부른 스레드에서 바로 넘기는 진행 받이</summary>
    private sealed class Relay(Action<QueueProgress> on) : IProgress<QueueProgress>
    {
        public void Report(QueueProgress value) => on(value);
    }
}
