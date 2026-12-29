using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using NekoManga.Core.Library;

namespace NekoManga.Core.Gallery;

/// <summary>작품 하나를 받아 작가 폴더 꼴로 둠</summary>
/// <remarks>받는 동안은 작가 폴더의 .nekoorg\incoming\&lt;번호&gt;에 두고 기록은 그 옆에 둠 (작가 폴더의 훑기가 안 보는 자리 — 받다 만 것이 작품으로 안 보임). 모든 쪽을 확인한 뒤 폴더째 한 번에 제자리로 옮기고 기록은 지움.
/// 있는 것은 덮지 않고, 지우는 것은 제가 받던 자리의 것뿐</remarks>
public sealed class GalleryReceiver(GallerySite site, string root)
{
    /// <summary>나란히 받는 쪽 수 (사이트에 나가는 요청의 한도와 같음)</summary>
    private const int AtOnce = 4;

    /// <summary>시험용: 쪽이 다 와서 제자리로 옮기기 바로 앞에 부름</summary>
    internal Action? BeforeMove { get; set; }

    /// <summary>입력: 작가 폴더 / 반환: 받는 중인 작품들을 두는 자리</summary>
    internal static string IncomingOf(string artist) => Path.Combine(artist, ArtistNames.RecordFolder, "incoming");   // loc:none

    /// <summary>입력: 받던 자리 / 반환: 그 안에 있는 쪽의 번호들 (못 읽으면 빈 목록)</summary>
    internal static IReadOnlyList<int> PagesIn(string work)
    {
        try { return [.. Directory.EnumerateFiles(work).Select(f => NumberOf(Path.GetFileName(f))).Where(n => n > 0)]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    /// <summary>줄에 넣은 작품의 자리를 잡아 둠 — 기록만 씀 (차례가 오기 전에 창을 닫아도 다음에 줄에 보이게)</summary>
    /// <param name="info">작품</param>
    /// <param name="translate">받은 뒤 번역할지</param>
    /// <param name="started">앞서 받다 만 것 (없으면 null)</param>
    /// <exception cref="IOException">그 자리에 같은 이름이 있음·경로가 너무 김·못 씀</exception>
    public GalleryHeld Reserve(GalleryInfo info, bool translate, GalleryHeld? started = null)
    {
        var (_, work) = Prepare(info, started);
        lock (GalleryRecord.Gate)
        {
            // 앞서 받던 것이 있으면 쪽 목록은 그대로 둠 (사이트가 바꾼 쪽을 가리는 일은 받을 때 함)
            var record = GalleryRecord.Read(work) is { } before ? before with { Translate = translate } : GalleryRecord.Of(info, translate, DateTime.Now);
            record.Write(work);
            return GalleryHeld.Halfway(work, record);
        }
    }

    /// <summary>작품을 받음 (받다 둔 쪽이 있으면 남은 쪽만)</summary>
    /// <param name="info">작품</param>
    /// <param name="translate">받은 뒤 번역할지 (기록에 적음)</param>
    /// <param name="started">앞서 받다 만 것 (없으면 null)</param>
    /// <param name="progress">받은 쪽 수와 전체 쪽 수 (여러 스레드에서 오지만 차례대로, 수는 늘기만 함)</param>
    /// <param name="ct">멈춤 (받은 쪽은 남음)</param>
    /// <param name="arrived">제자리로 옮긴 바로 뒤에 부름 — 받은 작품을 적어 둘 곳. 못 적었으면 false (그러면 받던 기록을 남겨 다음에 훑을 때 옮겨 적음)</param>
    /// <exception cref="GalleryException">사이트에서 못 받음 (한 쪽이라도 못 받으면 작품 전체가 실패 — 받은 쪽은 남음)</exception>
    /// <exception cref="IOException">그 자리에 같은 이름이 있음·경로가 너무 김·못 씀</exception>
    public async Task<GalleryHeld> ReceiveAsync(GalleryInfo info, bool translate, GalleryHeld? started, Action<int, int> progress, CancellationToken ct, Func<GalleryHeld, bool>? arrived = null)
    {
        var (place, work) = Prepare(info, started);
        var record = GalleryRecord.Of(info, translate, DateTime.Now);
        lock (GalleryRecord.Gate)
        {
            var before = GalleryRecord.Read(work);
            ClearStale(info, before, work);
            // 받기가 시작되는 사이에 덧붙은 번역 표시는 기록에만 있음
            if (before != null) record = record with { AddedAt = before.AddedAt, Translate = translate || before.Translate };
            record.Write(work);
        }

        int total = info.Pages.Count, done = 0;
        var left = new List<int>();
        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (IsWhole(Path.Combine(work, GalleryNames.PageFile(i + 1)), info.Pages[i])) done++;
            else left.Add(i);
        }
        progress(done, total);
        await FetchAsync(info, left, work, () => { lock (left) progress(++done, total); }, ct).ConfigureAwait(false);

        // 다 받았으면 폴더째 제자리로 (그사이 그 자리에 생긴 것이 있으면 덮지 않음)
        BeforeMove?.Invoke();
        RefuseTaken(place.Folder);
        Directory.CreateDirectory(Path.GetDirectoryName(place.Folder)!);
        BookMover.Retrying(() => Directory.Move(work, place.Folder));
        var held = new GalleryHeld(info.Id, place.Folder, place.Artist, true, total, GalleryNames.PageFiles(total), false, info.Title, info.Language, record.Translate, record.AddedAt);
        if (arrived == null || arrived(held)) ForgetRecord(work);
        return held;
    }

    /// <summary>입력: 받다 만 작품 / 기능: 받던 자리를 치움 (다 받은 작품은 안 건드림)</summary>
    public static void Discard(GalleryHeld held)
    {
        if (held.Complete || !string.Equals(Path.GetDirectoryName(held.Path), IncomingOf(held.Artist), StringComparison.OrdinalIgnoreCase)) return;
        if (Directory.Exists(held.Path)) BookMover.Retrying(() => Directory.Delete(held.Path, recursive: true));
        ForgetRecord(held.Path);
    }

    /// <summary>입력: 치운 받던 자리 / 기능: 그 옆의 기록(쓰다 만 것까지)과 그래서 비게 된 윗폴더를 치움 (못 치우면 그대로 둠 — 다음에 훑을 때 치움)</summary>
    internal static void ForgetRecord(string work)
    {
        try
        {
            string name = Regex.Escape(Path.GetFileName(work) + GalleryRecord.Extension);
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(work)!))
                if (Regex.IsMatch(Path.GetFileName(file), $@"^{name}(\.[0-9a-f]{{8}}\.part)?$")) BookMover.Retrying(() => File.Delete(file));   // loc:none
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ClearEmptyAbove(work);
    }

    /// <summary>받아도 되는 작품인지·갈 자리가 비었는지 보고 받는 자리를 만듦</summary>
    /// <returns>다 받은 뒤의 자리와 받는 동안의 자리</returns>
    private (GalleryPlace Place, string Work) Prepare(GalleryInfo info, GalleryHeld? started)
    {
        if (info.RefusalText is { } refusal) throw new InvalidOperationException(refusal);
        var place = GalleryNames.PlaceOf(info, root, Directory.Exists);
        RefuseTaken(place.Folder);
        // 받다 만 것이 있으면 그 자리에서 이음 (사이트가 작가 이름을 고쳤으면 새 작가의 자리와 다름)
        string work = started is { Complete: false } && Directory.Exists(started.Path) ? started.Path
            : Path.Combine(IncomingOf(place.Artist), info.Id.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(work);
        return (place, work);
    }

    /// <summary>입력: 다 받은 뒤의 자리 / 기능: 이미 무엇이 있으면 던짐 (덮지도 섞지도 않음)</summary>
    private static void RefuseTaken(string folder)
    {
        if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException(Loc.F($"그 자리에 같은 이름이 이미 있다냥 — 덮지 않는다냥 ({folder})"));
    }

    /// <summary>받던 자리에서 못 쓸 것을 치움 — 사이트가 바꾸거나 없앤 쪽, 쓰다 만 임시 파일</summary>
    /// <remarks>기록을 새로 쓰기 전에 부름 (먼저 쓰면 옛 쪽이 새 쪽으로 보임)</remarks>
    private static void ClearStale(GalleryInfo info, GalleryRecord? before, string work)
    {
        foreach (int number in PagesIn(work))
            if (before == null || number > info.Pages.Count || number > before.Pages.Count || before.Pages[number - 1] != info.Pages[number - 1].Hash)
                File.Delete(Path.Combine(work, GalleryNames.PageFile(number)));
        foreach (var file in Directory.GetFiles(work, "*.part"))   // loc:none
            if (Regex.IsMatch(Path.GetFileName(file), @"^\d{3,6}\.webp\.[0-9a-f]{8}\.part$")) File.Delete(file);
    }

    /// <summary>남은 쪽을 나란히 받아 씀 — 하나라도 실패하면 나머지를 그만두고 그 까닭을 던짐</summary>
    private async Task FetchAsync(GalleryInfo info, List<int> left, string work, Action done, CancellationToken ct)
    {
        using var halt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? first = null;
        int next = -1;
        async Task Take()
        {
            while (!halt.IsCancellationRequested && Interlocked.Increment(ref next) is var at && at < left.Count)
            {
                try
                {
                    var bytes = await site.PageAsync(info, left[at], halt.Token).ConfigureAwait(false);
                    ImgIo.WriteAllBytesAtomic(Path.Combine(work, GalleryNames.PageFile(left[at] + 1)), bytes);
                    done();
                }
                catch (Exception ex)
                {
                    // 첫 까닭만 남김 (그 뒤의 것은 그만두게 해서 난 취소)
                    Interlocked.CompareExchange(ref first, ex, null);
                    halt.Cancel();
                    return;
                }
            }
        }
        await Task.WhenAll(Enumerable.Range(0, Math.Min(AtOnce, left.Count)).Select(_ => Task.Run(Take, CancellationToken.None))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (first != null) ExceptionDispatchInfo.Throw(first);
    }

    /// <summary>입력: 쪽 파일·쪽 / 반환: 앞서 받은 그 쪽이 온전한지 (없거나 깨졌으면 false)</summary>
    private static bool IsWhole(string file, GalleryPage page)
    {
        try { return File.Exists(file) && GallerySite.IsPicture(File.ReadAllBytes(file), page); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>입력: 파일 이름 / 반환: 쪽 번호 (쪽 파일이 아니면 0)</summary>
    private static int NumberOf(string name) =>
        Regex.Match(name, @"^(\d{3,6})\.webp$") is { Success: true } m && int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is var n && GalleryNames.PageFile(n) == name ? n : 0;

    /// <summary>입력: 받던 자리 (…\&lt;작가&gt;\.nekoorg\incoming\&lt;번호&gt;) / 반환: 작가 폴더</summary>
    internal static string ArtistOf(string work) => Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(work)))!;

    /// <summary>입력: 치운 받던 자리 / 기능: 그래서 비게 된 incoming·.nekoorg·작가 폴더를 치움 (안 비었거나 못 치우면 그대로 둠)</summary>
    private static void ClearEmptyAbove(string work)
    {
        try
        {
            for (string dir = Path.GetDirectoryName(work)!, last = ArtistOf(work); !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir)!)
            {
                Directory.Delete(dir);
                if (dir == last) return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
