using System.Net;
using System.Net.Http;
using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>낱말 찾아보기 — 사이트의 큰 파일에서 필요한 마디만 청해 낱말이 든 작품을 찾음 (가짜 사이트).
/// 나무를 잘못 내려가면 있는 낱말을 '없다'고 하고, 꼴이 바뀐 파일을 그냥 읽으면 엉뚱한 작품이 나오거나 끝없이 청함</summary>
public class GalleryWordIndexTests
{
    private readonly FakeGallerySite _fake = new();
    private DateTime _now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private GallerySite Site() => new(FakeGallerySite.Site, FakeGallerySite.Data) { SendOverride = _fake.SendAsync, Wait = (_, _) => Task.CompletedTask, NowOverride = () => _now };

    [Fact]
    public async Task EveryWord_IsFoundInADeepTree()
    {
        // 낱말 401개 = 세 층 (마디 하나에 열여섯, 두 층까지는 288)
        for (int i = 1; i <= 400; i++) _fake.Add(i, pages: 0).Title = i % 2 == 0 ? $"w{i} even" : $"w{i}";
        var site = Site();

        for (int i = 1; i <= 400; i++) Assert.Equal([i], await site.WordIdsAsync($"w{i}", default));
        Assert.Equal(Enumerable.Range(1, 200).Select(n => n * 2), (await site.WordIdsAsync("even", default)).Order());
        Assert.Empty(await site.WordIdsAsync("w401", default));
        Assert.Empty(await site.WordIdsAsync("odd", default));
    }

    [Fact]
    public async Task OneWord_ReadsOnlyTheNodesOnTheWay()
    {
        for (int i = 1; i <= 400; i++) _fake.Add(i, pages: 0).Title = $"w{i}";

        await Site().WordIdsAsync("w77", default);

        Assert.All(_fake.Requests.Where(r => !r.EndsWith("/version")), r => Assert.Matches(@" \d+-\d+$", r));   // 통째로 청하지 않음
        Assert.Equal(1, _fake.Count("/version"));
        Assert.InRange(_fake.Count(".index "), 1, 3);
        Assert.Equal(1, _fake.Count(".data "));
    }

    [Fact]
    public async Task TheSameWord_IsNotAskedAgain_ForAWhile()
    {
        _fake.Add(1).Title = "dragon";
        var site = Site();
        await site.WordIdsAsync("dragon", default);
        int asked = _fake.Requests.Count;

        _now += TimeSpan.FromMinutes(5);
        Assert.Equal([1], await site.WordIdsAsync("dragon", default));
        Assert.Equal(asked, _fake.Requests.Count);

        _now += TimeSpan.FromMinutes(6);
        _fake.Add(2).Title = "dragon";
        _fake.WordVersion = "1700000002";
        Assert.Equal([1, 2], (await site.WordIdsAsync("dragon", default)).Order());   // 새 판까지 새로 읽음
    }

    [Fact]
    public async Task WhenTheIndexWasRenewed_TheNewOneIsRead()
    {
        _fake.Add(1).Title = "dragon";
        var site = Site();
        await site.WordIdsAsync("nothing", default);
        _fake.WordVersion = "1700000002";   // 쥔 판의 파일은 이제 없음

        Assert.Equal([1], await site.WordIdsAsync("dragon", default));
    }

    [Fact]
    public async Task ASiteWithoutAnIndex_SaysHowElseToSearch()
    {
        _fake.WordVersion = null;

        var ex = await Assert.ThrowsAsync<GalleryException>(() => Site().WordIdsAsync("dragon", default));

        Assert.Equal(GalleryProblem.NotFound, ex.Problem);
        Assert.Contains("artist:", ex.Message);
    }

    /// <summary>찾아보기의 한 마디 (열쇠의 바이트가 전부 key)</summary>
    private static byte[] Node(byte key, long at, int length, long below, int keySize = 4, int count = 1, int dataCount = 1)
    {
        static IEnumerable<byte> Big(long n, int bytes) => Enumerable.Range(0, bytes).Select(i => (byte)(n >> ((bytes - 1 - i) * 8)));
        return [.. Big(count, 4), .. Big(keySize, 4), .. Enumerable.Repeat(key, Math.Clamp(keySize, 0, 64)), .. Big(dataCount, 4), .. Big(at, 8), .. Big(length, 4), .. Enumerable.Range(0, 17).SelectMany(_ => Big(below, 8))];
    }

    private void Serve(byte[] index, byte[]? data = null) => _fake.Instead = r =>
        r.RequestUri!.AbsolutePath.EndsWith(".index") ? new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(index) }
        : r.RequestUri.AbsolutePath.EndsWith(".data") ? new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(data ?? []) } : null;

    /// <summary>입력: 꼴의 이름 / 반환: 그렇게 어긋난 마디</summary>
    private static byte[] Bad(string what) => what switch
    {
        "another page" => System.Text.Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body>not here</body></html>"),
        "cut short" => Node(0, 0, 8, 0)[..40],
        "nothing" => [],
        "a key without a size" => Node(0, 0, 8, 0, keySize: 0),
        "a key too long" => Node(0, 0, 8, 0, keySize: 33),
        "too many keys" => Node(0, 0, 8, 0, count: 17),
        "keys without their places" => Node(0, 0, 8, 0, dataCount: 0),
        "a node below itself" => Node(0, 0, 8, below: 464),   // 끝없이 내려감
        "a place before the file" => Node(0, 0, 8, below: -5),
        _ => throw new ArgumentException(what),
    };

    [Theory]
    [InlineData("another page")]
    [InlineData("cut short")]
    [InlineData("nothing")]
    [InlineData("a key without a size")]
    [InlineData("a key too long")]
    [InlineData("too many keys")]
    [InlineData("keys without their places")]
    [InlineData("a node below itself")]
    [InlineData("a place before the file")]
    public async Task AnotherShape_IsAFormatProblem(string what)
    {
        Serve(Bad(what));

        Assert.Equal(GalleryProblem.Format, (await Assert.ThrowsAsync<GalleryException>(() => Site().WordIdsAsync("dragon", default))).Problem);
        Assert.InRange(_fake.Requests.Count, 1, 60);
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 2, 0, 0, 0, 5 }, 8)]           // 둘이라면서 하나
    [InlineData(new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 }, 8)]           // 번호가 아님
    [InlineData(new byte[] { 0, 0 }, 8)]
    [InlineData(new byte[] { 0, 0, 0, 1, 0, 0, 0, 5 }, 0)]           // 길이가 없음
    [InlineData(new byte[] { 0, 0, 0, 1, 0, 0, 0, 5 }, 1_000_000_000)]
    public async Task BadNumbersOfWorks_AreAFormatProblem(byte[] data, int length)
    {
        // 낱말의 열쇠와 똑같은 열쇠를 둔 마디
        byte[] key = System.Security.Cryptography.SHA256.HashData("dragon"u8)[..4], index = Node(0, 0, length, 0);
        key.CopyTo(index, 8);
        Serve(index, data);

        Assert.Equal(GalleryProblem.Format, (await Assert.ThrowsAsync<GalleryException>(() => Site().WordIdsAsync("dragon", default))).Problem);
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html></html>")]
    [InlineData("")]
    [InlineData("../../other")]
    public async Task AVersionThatIsNotOne_IsAFormatProblem(string version)
    {
        _fake.WordVersion = version;

        Assert.Equal(GalleryProblem.Format, (await Assert.ThrowsAsync<GalleryException>(() => Site().WordIdsAsync("dragon", default))).Problem);
    }

    [Fact]
    public async Task AServerThatIgnoresRanges_StillGivesTheRightPart()
    {
        for (int i = 1; i <= 100; i++) _fake.Add(i, pages: 0).Title = $"w{i}";
        var site = new GallerySite(FakeGallerySite.Site, FakeGallerySite.Data)
        {
            SendOverride = (r, ct) => { r.Headers.Range = null; return _fake.SendAsync(r, ct); }, Wait = (_, _) => Task.CompletedTask,
        };

        foreach (int i in new[] { 1, 50, 100 }) Assert.Equal([i], await site.WordIdsAsync($"w{i}", default));
    }
}
