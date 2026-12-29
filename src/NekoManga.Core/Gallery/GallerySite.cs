using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using OpenCvSharp;

namespace NekoManga.Core.Gallery;

/// <summary>갤러리 사이트 하나를 읽음 — 목록·작품 정보·쪽 그림·표지. 사이트의 자료 꼴과 주소 규칙은 여기와 ImageRules·GalleryInfo만 앎</summary>
/// <remarks>
/// 주소는 사용자가 설정에 넣은 것만 씀 (앱에 들어 있는 주소는 없음). 사이트의 웹 화면이 읽는 자료 파일을 같은 방식으로 읽고, 막힌 것을 돌아가지 않음.
/// 요청은 그림 넷·그 밖 넷까지만 한꺼번에, 실패는 간격을 늘려 세 번까지. 읽은 정보·표지는 메모리에만 두고 파일은 안 씀
/// </remarks>
public sealed class GallerySite
{
    /// <summary>한꺼번에 나가는 요청의 수 (그림과 그 밖을 따로 셈)</summary>
    private const int AtOnce = 4;
    /// <summary>주소 규칙을 쥐는 시간 (사이트가 자주 바꿈)</summary>
    private static readonly TimeSpan RulesLife = TimeSpan.FromMinutes(30);
    /// <summary>이 안에 받은 규칙은 그림을 못 찾아도 새로 안 받음 (받아도 같음 — 표지가 없는 작품이 이어질 때)</summary>
    private static readonly TimeSpan RulesFresh = TimeSpan.FromMinutes(1);
    /// <summary>통째로 읽은 목록을 쥐는 시간</summary>
    private static readonly TimeSpan ListLife = TimeSpan.FromMinutes(10);
    /// <summary>답을 기다리는 시간 (자료·그림)</summary>
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(30), PictureLimit = TimeSpan.FromSeconds(60);
    /// <summary>다시 하기 전에 쉬는 시간 (보통 실패·잦다고 막혔을 때)</summary>
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)], BusyWaits = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];
    /// <summary>사이트가 이보다 오래 쉬라고 하면 기다리지 않고 알림</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);
    /// <summary>쪽 그림과 정보의 가로세로 비가 이만큼 달라도 같은 그림으로 봄 (줄이며 생긴 끝수)</summary>
    private const double ShapeSlack = 0.02;
    /// <summary>메모리에 두는 표지의 수와 통째로 읽은 목록의 수 (목록 하나가 수십만 개일 수 있음)</summary>
    private const int CoversKept = 300, ListsKept = 8;

    private static readonly HttpClient Http = CreateClient();
    private readonly string _site, _data, _images;
    private readonly SemaphoreSlim _reads = new(AtOnce), _pictures = new(AtOnce), _rulesGate = new(1);
    private readonly ConcurrentDictionary<int, GalleryInfo> _infos = new();
    private readonly ConcurrentDictionary<int, byte[]> _covers = new();
    private readonly ConcurrentDictionary<string, (DateTime At, HashSet<int>? Ids)> _lists = new();
    private ImageRules? _rules;
    private DateTime _rulesAt;
    private Tuple<string, DateTime>? _index;   // 낱말 찾아보기의 판과 읽은 때

    /// <summary>입력: 사이트 주소·자료 주소 (호스트 이름 — GalleryAddress.Host를 거친 것)</summary>
    public GallerySite(string siteHost, string dataHost) => (_site, _data, _images) = (siteHost, dataHost, GalleryAddress.ImageDomain(dataHost));

    /// <summary>보내는 자리를 바꿔 끼우는 시험용 이음새. 비면 실제로 보냄</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SendOverride { get; set; }
    /// <summary>시험용: 다시 하기 전에 쉬는 일</summary>
    internal Func<TimeSpan, CancellationToken, Task> Wait { get; set; } = Task.Delay;
    /// <summary>시험용: 지금 시각</summary>
    internal Func<DateTime>? NowOverride { get; set; }

    private DateTime Now => NowOverride?.Invoke() ?? DateTime.UtcNow;

    /// <summary>찾은 작품의 목록을 엶 (아직 아무것도 안 청함)</summary>
    /// <param name="query">찾는 말 (비면 새 작품)</param>
    /// <param name="languages">언어 이름들 (사이트의 글, null이면 전체)</param>
    /// <param name="hide">목록에서 숨길 태그들 (찾는 말에 든 것은 안 숨김)</param>
    public GalleryList Open(GalleryQuery query, IReadOnlyList<string>? languages, IReadOnlyList<GalleryHide>? hide = null) => new(this, query, languages) { Hide = hide ?? [] };

    /// <summary>입력: 작품 번호 / 반환: 작품 정보 (한 번 읽은 것은 다시 안 청함)</summary>
    public async Task<GalleryInfo> InfoAsync(int id, CancellationToken ct)
    {
        if (_infos.TryGetValue(id, out var known)) return known;
        byte[] bytes;
        try { bytes = (await GetAsync($"https://{_data}/galleries/{id}.js", $"https://{_site}/", picture: false, null, ct).ConfigureAwait(false)).Bytes; }   // loc:none
        catch (GalleryException ex) when (ex.Problem == GalleryProblem.NotFound) { throw new GalleryException(GalleryProblem.NotFound, Loc.F($"그 번호의 작품이 없다냥 ({id})"), ex); }
        var info = GalleryInfo.Parse(System.Text.Encoding.UTF8.GetString(bytes));
        // 다른 작품의 정보가 오면 그 번호의 폴더에 다른 작품이 들어감
        if (info.Id != id) throw GalleryException.Shape(Loc.T("작품 정보"));
        return _infos[id] = info;
    }

    /// <summary>입력: 작품 / 반환: 표지의 바이트 (첫 쪽을 줄인 webp)</summary>
    public async Task<byte[]> CoverAsync(GalleryInfo info, CancellationToken ct)
    {
        if (_covers.TryGetValue(info.Id, out var known)) return known;
        var page = info.Pages[0];
        var bytes = await PictureAsync(rules => rules.CoverUrl(page.Hash), $"https://{_site}/", b => IsPicture(b, null), 1, ct).ConfigureAwait(false);   // loc:none
        if (_covers.Count >= CoversKept) _covers.Clear();
        return _covers[info.Id] = bytes;
    }

    /// <summary>입력: 작품·쪽 차례 (0부터) / 반환: 쪽 그림의 바이트 (webp — 그 쪽의 그림인지 본 것)</summary>
    public Task<byte[]> PageAsync(GalleryInfo info, int index, CancellationToken ct) =>
        PictureAsync(rules => rules.PageUrl(info.Pages[index].Hash), $"https://{_site}/reader/{info.Id}.html", b => IsPicture(b, info.Pages[index]), index + 1, ct);   // loc:none

    /// <summary>설정에 넣은 주소로 읽히는지 봄 (목록 → 작품 정보 → 그림 하나)</summary>
    /// <returns>다 읽히면 null, 아니면 까닭 (화면 글)</returns>
    public async Task<string?> CheckAsync(CancellationToken ct)
    {
        try
        {
            var ids = await Open(new GalleryQuery([], null, null), null).NextAsync(10, ct).ConfigureAwait(false);
            if (ids.Count == 0) return Loc.T("작품 목록을 찾지 못했다냥 — 자료 주소를 확인해 줘냥");
            GalleryException? unread = null;
            int read = 0;
            foreach (int id in ids)
            {
                GalleryInfo info;
                // 막 지워진 작품 하나 때문에 주소가 틀렸다고 하지 않음 — 하나도 못 읽을 때만 문제
                try { info = await InfoAsync(id, ct).ConfigureAwait(false); }
                catch (GalleryException ex) when (ex.Problem is GalleryProblem.NotFound or GalleryProblem.Format) { unread ??= ex; continue; }
                read++;
                // 보여 주지 않는 작품의 표지는 안 받음
                if (info.Refusal != GalleryRefusal.None) continue;
                await CoverAsync(info, ct).ConfigureAwait(false);
                return null;
            }
            if (read == 0) return unread!.Message;
            await RulesAsync(null, ct).ConfigureAwait(false);
            return null;
        }
        catch (GalleryException ex) { return ex.Message; }
    }

    // ── 목록 (GalleryList가 씀) ──

    /// <summary>목록 파일의 일부를 읽음</summary>
    /// <param name="path">목록 파일의 길</param>
    /// <param name="from">몇째 번호부터 (0부터)</param>
    /// <param name="count">읽을 번호 수</param>
    /// <returns>번호들과 목록 전체의 수. 목록이 없으면 (빈 목록, 0)</returns>
    internal async Task<(int[] Ids, int Total)> ListPartAsync(string path, int from, int count, CancellationToken ct)
    {
        try
        {
            var (bytes, total) = await GetAsync($"https://{_data}/{path}", $"https://{_site}/", picture: false, (from * 4L, (from + count) * 4L - 1), ct).ConfigureAwait(false);   // loc:none
            var ids = GalleryIds.Decode(bytes);
            // 범위를 모르는 서버가 통째로 주면 앞서 읽은 것을 뺀 나머지를 한 번에 읽은 것으로 침
            if (total == null) ids = [.. ids.Skip(from)];
            return (ids, (int)((total ?? bytes.Length) / 4));
        }
        catch (GalleryException ex) when (ex.Problem == GalleryProblem.NotFound) { return ([], 0); }
    }

    /// <summary>입력: 목록 파일의 길 / 반환: 목록의 모든 번호 (목록이 없으면 null) — 잠깐 쥐어 둠</summary>
    internal async Task<HashSet<int>?> WholeListAsync(string path, CancellationToken ct)
    {
        if (_lists.TryGetValue(path, out var known) && Now - known.At < ListLife) return known.Ids;
        HashSet<int>? ids;
        try { ids = [.. GalleryIds.Decode((await GetAsync($"https://{_data}/{path}", $"https://{_site}/", picture: false, null, ct).ConfigureAwait(false)).Bytes)]; }   // loc:none
        catch (GalleryException ex) when (ex.Problem == GalleryProblem.NotFound) { ids = null; }
        Keep(path, ids);
        return ids;
    }

    /// <summary>통째로 읽은 목록을 쥐어 둠 (너무 많으면 앞의 것은 놓음)</summary>
    private void Keep(string name, HashSet<int>? ids)
    {
        if (_lists.Count >= ListsKept) _lists.Clear();
        _lists[name] = (Now, ids);
    }

    // ── 낱말 (GalleryList가 씀) ──

    /// <summary>입력: 낱말 (작은 글자) / 반환: 제목·작가·시리즈·등장인물·태그에 그 낱말이 든 작품들 (없으면 빈 묶음) — 잠깐 쥐어 둠</summary>
    internal async Task<HashSet<int>> WordIdsAsync(string word, CancellationToken ct)
    {
        string name = $"word:{word}";   // loc:none
        if (_lists.TryGetValue(name, out var known) && Now - known.At < ListLife) return known.Ids!;
        while (true)
        {
            var index = _index;
            bool kept = index != null && Now - index.Item2 < ListLife;
            try
            {
                if (!kept) _index = index = Tuple.Create(await WordVersionAsync(ct).ConfigureAwait(false), Now);
                var ids = await FindWordAsync(index!.Item1, WordNode.KeyOf(word), ct).ConfigureAwait(false);
                Keep(name, ids);
                return ids;
            }
            // 쥔 판의 파일이 없으면 그사이 새 판으로 바뀐 것
            catch (GalleryException ex) when (ex.Problem == GalleryProblem.NotFound && kept) { _index = null; }
            catch (GalleryException ex) when (ex.Problem == GalleryProblem.NotFound)
            {
                throw new GalleryException(GalleryProblem.NotFound, Loc.T("이 사이트에서는 낱말로 못 찾는다냥 — artist:이름처럼 종류를 붙여 줘냥"), ex);
            }
        }
    }

    /// <summary>낱말 찾아보기의 지금 판 (파일 이름에 듦 — 사이트가 자주 새로 지음)</summary>
    private async Task<string> WordVersionAsync(CancellationToken ct)
    {
        var bytes = (await GetAsync($"https://{_data}/galleriesindex/version?_={Now.Ticks}", $"https://{_site}/", picture: false, null, ct).ConfigureAwait(false)).Bytes;   // loc:none
        var version = System.Text.Encoding.UTF8.GetString(bytes).Trim();
        return version.Length is > 0 and <= 40 && version.All(char.IsAsciiLetterOrDigit) ? version : throw WordNode.Shape();
    }

    /// <summary>입력: 찾아보기의 판·낱말의 열쇠 / 반환: 그 낱말의 작품들 — 나무의 꼭대기부터 필요한 마디만 청함</summary>
    private async Task<HashSet<int>> FindWordAsync(string version, byte[] key, CancellationToken ct)
    {
        long at = 0;
        for (int depth = 0; depth < WordNode.Deepest; depth++)
        {
            var node = WordNode.Decode(await PartAsync("index", at, WordNode.MostBytes).ConfigureAwait(false));   // loc:none
            var (index, found) = node.Find(key);
            if (found)
            {
                var (from, length) = node.Places[index];
                return WordNode.CanRead(length) ? [.. WordNode.Ids(await PartAsync("data", from, length).ConfigureAwait(false))] : throw WordNode.Shape();   // loc:none
            }
            at = node.Below[index];
            if (at == 0) return [];
        }
        throw WordNode.Shape();

        async Task<byte[]> PartAsync(string file, long from, int length)
        {
            var (bytes, total) = await GetAsync($"https://{_data}/galleriesindex/galleries.{version}.{file}", $"https://{_site}/", picture: false, (from, from + length - 1), ct).ConfigureAwait(false);   // loc:none
            // 범위를 모르는 서버가 통째로 줌
            return total == null && bytes.Length > length ? bytes.AsSpan((int)Math.Min(from, bytes.Length), (int)Math.Min(length, Math.Max(0, bytes.Length - from))).ToArray() : bytes;
        }
    }

    // ── 그림 ──

    /// <summary>그림 하나를 받음 — 없거나 다른 것이 오면 주소 규칙을 새로 받아 한 번 더</summary>
    /// <param name="url">규칙으로 주소를 짓는 법</param>
    /// <param name="referer">어디서 왔는지</param>
    /// <param name="right">온 것이 맞는 그림인지</param>
    /// <param name="number">쪽 번호 (알림 글에 씀)</param>
    private async Task<byte[]> PictureAsync(Func<ImageRules, string> url, string referer, Func<byte[], bool> right, int number, CancellationToken ct)
    {
        ImageRules? failed = null;
        GalleryException? why = null;
        for (int attempt = 0; ; attempt++)
        {
            var rules = await RulesAsync(failed, ct).ConfigureAwait(false);
            if (why != null && ReferenceEquals(rules, failed)) throw why;   // 규칙이 그대로면 다시 청해도 같음
            try
            {
                var bytes = (await GetAsync(url(rules), referer, picture: true, null, ct).ConfigureAwait(false)).Bytes;
                if (right(bytes)) return bytes;
                why = new GalleryException(GalleryProblem.BadImage, Loc.F($"{number}쪽 자리에 다른 것이 왔다냥 — 사이트의 주소 규칙이 바뀐 것 같다냥"));
            }
            catch (GalleryException ex) when (ex.Problem == GalleryProblem.NotFound)
            {
                why = new GalleryException(GalleryProblem.NotFound, Loc.F($"{number}쪽의 그림을 찾지 못했다냥 — 사이트의 주소 규칙이 바뀐 것 같다냥"), ex);
            }
            if (attempt > 0) throw why;
            failed = rules;
        }
    }

    /// <summary>지금의 주소 규칙 (쥔 것이 없거나 오래됐거나, failed로 준 것인데 방금 받은 것이 아니면 새로 받음 — 나란히 물어도 한 번만)</summary>
    private async Task<ImageRules> RulesAsync(ImageRules? failed, CancellationToken ct)
    {
        await _rulesGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_rules != null && Now - _rulesAt < (ReferenceEquals(_rules, failed) ? RulesFresh : RulesLife)) return _rules;
            var text = System.Text.Encoding.UTF8.GetString((await GetAsync($"https://{_data}/gg.js", $"https://{_site}/", picture: false, null, ct).ConfigureAwait(false)).Bytes);   // loc:none
            (_rules, _rulesAt) = (ImageRules.Parse(text, _images), Now);
            return _rules;
        }
        finally { _rulesGate.Release(); }
    }

    /// <summary>입력: 받은 바이트·쪽 (모르면 null) / 반환: 풀리는 webp이고 가로세로 비가 쪽의 것과 맞는지</summary>
    internal static bool IsPicture(byte[] bytes, GalleryPage? page)
    {
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return false;
        try
        {
            using var img = ImgIo.Decode(bytes, ImreadModes.Grayscale);
            if (img.Empty()) return false;
            // 원본의 크기를 모르면 비를 안 봄
            if (page is not { Width: > 0, Height: > 0 }) return true;
            double got = (double)img.Width / img.Height, want = (double)page.Width / page.Height;
            return Math.Abs(got / want - 1) <= ShapeSlack;
        }
        catch (OpenCVException) { return false; }
    }

    // ── 보내기 ──

    /// <summary>주소 하나를 읽음 (실패하면 간격을 늘려 세 번까지)</summary>
    /// <param name="picture">그림인지 (따로 세고, 막힌 것도 '없음'으로 봄 — 주소 규칙이 바뀌면 그렇게 답함)</param>
    /// <param name="range">읽을 바이트 범위 (처음과 끝 — null이면 통째로)</param>
    /// <returns>몸의 바이트와 전체 길이 (범위로 읽었을 때만)</returns>
    private async Task<(byte[] Bytes, long? Total)> GetAsync(string url, string referer, bool picture, (long From, long To)? range, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            GalleryException why;
            TimeSpan? wait = null;   // 다시 하기 전에 쉴 시간 (null이면 다시 안 함)
            var gate = picture ? _pictures : _reads;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(picture ? PictureLimit : ReadLimit);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Referrer = new Uri(referer);
                if (range is { } r) request.Headers.Range = new RangeHeaderValue(r.From, r.To);
                using var answer = SendOverride != null ? await SendOverride(request, limit.Token).ConfigureAwait(false) : await Http.SendAsync(request, limit.Token).ConfigureAwait(false);
                if (answer.IsSuccessStatusCode)
                    return (await answer.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false), answer.StatusCode == HttpStatusCode.PartialContent ? answer.Content.Headers.ContentRange?.Length : null);
                // 목록의 끝을 넘겨 청함
                if (answer.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return ([], answer.Content.Headers.ContentRange?.Length ?? 0);
                (why, wait) = Refused(answer, picture, attempt);
            }
            // 제한 시간도 취소 예외로 옴 (사용자가 멈춘 것이 아님)
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { (why, wait) = (Unreachable(null), Next(Waits, attempt)); }
            catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.NameResolutionError)
            {
                why = new GalleryException(GalleryProblem.Address, Loc.F($"주소를 찾지 못했다냥 ({new Uri(url).Host}) — 설정 → 추가 기능의 갤러리 찾기에 넣은 주소를 확인해 줘냥"), ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException) { (why, wait) = (Unreachable(ex), Next(Waits, attempt)); }
            finally { gate.Release(); }
            if (wait is not { } rest) throw why;
            await Wait(rest, ct).ConfigureAwait(false);
        }

        static GalleryException Unreachable(Exception? ex) =>
            new(GalleryProblem.Connect, Loc.T("사이트에 연결하지 못했다냥 — 인터넷 연결을 확인하고 잠시 뒤에 다시 해 줘냥"), ex);
    }

    /// <summary>입력: 거절한 답·몇째 시도인지 / 반환: 까닭과 다시 하기 전에 쉴 시간 (다시 안 하면 null)</summary>
    private (GalleryException Why, TimeSpan? Wait) Refused(HttpResponseMessage answer, bool picture, int attempt)
    {
        int code = (int)answer.StatusCode;
        if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone || (picture && answer.StatusCode == HttpStatusCode.Forbidden))
            return (new GalleryException(GalleryProblem.NotFound, Loc.F($"사이트에 없다냥 ({code})")), null);
        if (answer.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            // 사이트가 알려 준 시간만큼 쉼 (너무 길면 안 기다림)
            var told = answer.Headers.RetryAfter?.Delta ?? answer.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow;
            var wait = Next(BusyWaits, attempt);
            if (wait != null && told is { } t && t > TimeSpan.Zero) wait = t > LongestWait ? null : t;
            return (new GalleryException(GalleryProblem.Busy, Loc.T("사이트가 요청을 잠시 막았다냥 — 조금 뒤에 다시 해 줘냥")), wait);
        }
        return (new GalleryException(GalleryProblem.Server, Loc.F($"사이트가 오류로 답했다냥 ({code})")), code >= 500 ? Next(Waits, attempt) : null);
    }

    /// <summary>입력: 쉬는 시간들·몇째 시도인지 / 반환: 이번에 쉴 시간 (다 썼으면 null)</summary>
    private static TimeSpan? Next(TimeSpan[] waits, int attempt) => attempt < waits.Length ? waits[attempt] : null;

    /// <summary>HTTP 연결을 만듦 (쿠키 없음, 압축은 안 청함 — 범위로 읽는 것과 섞이면 못 풂)</summary>
    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AutomaticDecompression = DecompressionMethods.None, PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = Timeout.InfiniteTimeSpan,   // 제한 시간은 요청마다 따로 잼
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) NekoManga");   // loc:none
        return client;
    }
}
