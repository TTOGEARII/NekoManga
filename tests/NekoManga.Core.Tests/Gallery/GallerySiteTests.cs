using System.Net;
using System.Net.Http;
using NekoManga.Core.Gallery;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>GallerySite — 작품 정보·쪽 그림·표지를 읽고, 막히면 다시 하고, 온 것이 그 쪽의 그림인지 봄 (가짜 사이트, 네트워크 없음).
/// 200으로 온 안내 글이나 다른 그림을 쪽으로 받으면 깨진 작품이 '받음'으로 남음</summary>
public class GallerySiteTests
{
    private readonly FakeGallerySite _fake = new();
    private readonly List<double> _waits = [];   // 다시 하기 전에 쉰 시간들 (초)

    private DateTime _now = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);

    private GallerySite Site() => new(FakeGallerySite.Site, FakeGallerySite.Data)
    {
        SendOverride = _fake.SendAsync,
        NowOverride = () => _now,
        Wait = (time, ct) => { ct.ThrowIfCancellationRequested(); lock (_waits) _waits.Add(time.TotalSeconds); return Task.CompletedTask; },
    };

    private static async Task<GalleryException> Fails(Func<Task> act) => await Assert.ThrowsAsync<GalleryException>(act);

    [Fact]
    public async Task Info_ReadsTheWork_AndAsksOnlyOnce()
    {
        _fake.Add(1234567, pages: 2, tags: ["female:glasses"], artists: ["foo"]);
        var site = Site();

        var info = await site.InfoAsync(1234567, default);
        await site.InfoAsync(1234567, default);

        Assert.Equal(("Work 1234567", 2, "foo"), (info.Title, info.Pages.Count, info.Artists.Single()));
        Assert.Equal(["data.img.example/galleries/1234567.js"], _fake.Requests);
    }

    [Fact]
    public async Task Info_NoSuchNumber_IsNotFound_WithoutAskingAgain()
    {
        var ex = await Fails(() => Site().InfoAsync(5, default));

        Assert.Equal(GalleryProblem.NotFound, ex.Problem);
        Assert.Single(_fake.Requests);
    }

    [Fact]
    public async Task Info_OfAnotherWork_IsAFormatProblem()
    {
        // 다른 작품의 정보가 오면 그 번호의 폴더에 다른 작품이 들어감
        _fake.Add(5);
        _fake.Instead = r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("var galleryinfo = {\"id\":\"6\",\"title\":\"t\",\"files\":[]};") };

        Assert.Equal(GalleryProblem.Format, (await Fails(() => Site().InfoAsync(5, default))).Problem);
    }

    [Fact]
    public async Task Page_IsThePicture_AskedFromTheReadersAddress()
    {
        var work = _fake.Add(5, pages: 3);
        var referrers = new List<string>();
        _fake.Instead = r => { lock (referrers) referrers.Add($"{r.RequestUri!.Host} {r.Headers.Referrer}"); return null; };
        var site = Site();

        var bytes = await site.PageAsync(await site.InfoAsync(5, default), 1, default);

        Assert.Equal(work.Pages[1].Picture, bytes);
        Assert.Contains(referrers, r => r.StartsWith("w") && r.EndsWith(" https://gallery.example/reader/5.html"));
    }

    [Fact]
    public async Task Page_SomethingElseAnswered200_IsABadImage_AfterOneFreshLookAtTheRules()
    {
        var work = _fake.Add(5);
        var site = Site();
        var info = await site.InfoAsync(5, default);
        await site.PageAsync(info, 1, default);
        _now = _now.AddMinutes(2);
        _fake.Instead = r => r.RequestUri!.Host.StartsWith('w') ? FakeGallerySite.Html() : null;

        var ex = await Fails(() => site.PageAsync(info, 0, default));

        Assert.Equal(GalleryProblem.BadImage, ex.Problem);
        Assert.Equal(2, _fake.Count("gg.js"));
        Assert.Equal(2, _fake.Count(work.Pages[0].Hash));
    }

    [Fact]
    public async Task Pictures_ThatAreMissing_DoNotReadTheRulesOverAndOver()
    {
        // 표지가 없는 작품이 이어지면 그때마다 규칙을 새로 받게 됨 — 방금 받은 규칙은 다시 받아도 같음
        for (int id = 1; id <= 5; id++) _fake.Add(id);
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains("webpbigtn") ? FakeGallerySite.Status(HttpStatusCode.NotFound) : null;
        var site = Site();

        for (int id = 1; id <= 5; id++)
        {
            var info = await site.InfoAsync(id, default);
            Assert.Equal(GalleryProblem.NotFound, (await Fails(() => site.CoverAsync(info, default))).Problem);
        }

        Assert.Equal(1, _fake.Count("gg.js"));
        Assert.Equal(5, _fake.Count("webpbigtn"));
    }

    [Fact]
    public async Task Page_APictureOfAnotherShape_IsABadImage()
    {
        // 정보는 1200×1700인데 가로로 긴 그림이 옴 (줄인 그림이라 크기는 안 맞고 비율로 가림)
        _fake.Add(5);
        var site = Site();
        var info = await site.InfoAsync(5, default);
        var wide = FakeGallerySite.Page("x", 1, width: 170, height: 120).Picture;
        _fake.Instead = r => r.RequestUri!.Host.StartsWith('w') ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(wide) } : null;

        Assert.Equal(GalleryProblem.BadImage, (await Fails(() => site.PageAsync(info, 0, default))).Problem);
    }

    [Fact]
    public async Task Page_APngInstead_IsABadImage()
    {
        // 풀리는 그림이라도 webp가 아니면 .webp로 저장할 수 없음
        _fake.Add(5);
        var site = Site();
        var info = await site.InfoAsync(5, default);
        using var img = new Mat(170, 120, MatType.CV_8UC3, Scalar.All(200));
        Cv2.ImEncode(".png", img, out var png);
        _fake.Instead = r => r.RequestUri!.Host.StartsWith('w') ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) } : null;

        Assert.Equal(GalleryProblem.BadImage, (await Fails(() => site.PageAsync(info, 0, default))).Problem);
    }

    [Fact]
    public async Task Page_UnknownSize_IsTakenWithoutComparingTheShape()
    {
        var work = _fake.Add(5, pages: 0);
        work.Pages.Add(FakeGallerySite.Page("x", 1) with { Width = 0, Height = 0 });
        var site = Site();

        Assert.NotEmpty(await site.PageAsync(await site.InfoAsync(5, default), 0, default));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]   // 옛 길을 막힌 것으로 답하는 일도 있음
    public async Task Page_WhenTheSiteChangedItsRules_FetchesThemOnce_AndGoesOn(HttpStatusCode oldAddress)
    {
        _fake.Add(5, pages: 4);
        _fake.Instead = r => r.RequestUri!.Host.StartsWith('w') && !r.RequestUri.AbsolutePath.StartsWith("/" + _fake.PathHead) ? FakeGallerySite.Status(oldAddress) : null;
        var site = Site();
        var info = await site.InfoAsync(5, default);
        await site.PageAsync(info, 0, default);
        _now = _now.AddMinutes(2);
        _fake.PathHead = "1800000000/";
        _fake.SecondHost = [.. Enumerable.Range(0, 4096).Where(n => n % 3 != 0)];

        await Task.WhenAll(Enumerable.Range(1, 3).Select(i => site.PageAsync(info, i, default)));

        Assert.Equal(2, _fake.Count("gg.js"));
        await site.PageAsync(info, 0, default);
        Assert.Equal(2, _fake.Count("gg.js"));   // 그 뒤로는 새 규칙을 씀
    }

    [Fact]
    public async Task Rules_AreKeptForHalfAnHour()
    {
        _fake.Add(5);
        var site = Site();
        var info = await site.InfoAsync(5, default);

        await site.PageAsync(info, 0, default);
        _now = _now.AddMinutes(29);
        await site.PageAsync(info, 1, default);
        Assert.Equal(1, _fake.Count("gg.js"));
        _now = _now.AddMinutes(2);
        await site.PageAsync(info, 2, default);
        Assert.Equal(2, _fake.Count("gg.js"));
    }

    [Fact]
    public async Task Pictures_FourAtOnceAtMost()
    {
        _fake.Add(5, pages: 12);
        _fake.Delay = TimeSpan.FromMilliseconds(30);
        var site = Site();
        var info = await site.InfoAsync(5, default);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => site.PageAsync(info, i, default)));

        Assert.InRange(_fake.MostAtOnce, 2, 4);
        Assert.Equal(1, _fake.Count("gg.js"));   // 나란히 청해도 규칙은 한 번만
    }

    [Fact]
    public async Task Busy_WaitsAsLongAsTheSiteSays_ThenWorks()
    {
        _fake.Add(5);
        int asked = 0;
        _fake.Instead = _ =>
        {
            if (asked++ > 0) return null;
            var busy = FakeGallerySite.Status(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return busy;
        };

        Assert.Equal(5, (await Site().InfoAsync(5, default)).Id);
        Assert.Equal([7.0], _waits);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, GalleryProblem.Busy, new[] { 5.0, 15.0 })]
    [InlineData(HttpStatusCode.ServiceUnavailable, GalleryProblem.Busy, new[] { 5.0, 15.0 })]
    [InlineData(HttpStatusCode.InternalServerError, GalleryProblem.Server, new[] { 1.0, 3.0 })]
    [InlineData(HttpStatusCode.Forbidden, GalleryProblem.Server, new double[0])]   // 막힌 것은 다시 해도 같음
    public async Task Refused_TriesThreeTimes_ThenSaysWhy(HttpStatusCode status, GalleryProblem problem, double[] waits)
    {
        _fake.Instead = _ => FakeGallerySite.Status(status);

        var ex = await Fails(() => Site().InfoAsync(5, default));

        Assert.Equal(problem, ex.Problem);
        Assert.Equal(waits, _waits);
        Assert.Equal(waits.Length + 1, _fake.Requests.Count);
    }

    [Fact]
    public async Task Busy_AnHourLongWait_IsNotWaitedFor()
    {
        // 한 시간 뒤에 오라는 답까지 기다리면 멈춘 것처럼 보임 — 바로 까닭을 알림
        _fake.Instead = _ =>
        {
            var busy = FakeGallerySite.Status(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return busy;
        };

        Assert.Equal(GalleryProblem.Busy, (await Fails(() => Site().InfoAsync(5, default))).Problem);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task Network_DroppedThreeTimes_IsAConnectProblem()
    {
        _fake.Instead = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "reset");

        Assert.Equal(GalleryProblem.Connect, (await Fails(() => Site().InfoAsync(5, default))).Problem);
        Assert.Equal([1.0, 3.0], _waits);
    }

    [Fact]
    public async Task Network_DroppedOnce_TriesAgain()
    {
        _fake.Add(5);
        int asked = 0;
        _fake.Instead = _ => asked++ == 0 ? throw new IOException("reset while reading") : null;

        Assert.Equal(5, (await Site().InfoAsync(5, default)).Id);
    }

    [Fact]
    public async Task Network_NoSuchAddress_SaysSo_AtOnce()
    {
        _fake.Instead = _ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "no such host");

        Assert.Equal(GalleryProblem.Address, (await Fails(() => Site().InfoAsync(5, default))).Problem);
        Assert.Empty(_waits);
    }

    [Fact]
    public async Task Network_NoAnswerInTime_IsAConnectProblem_NotACancel()
    {
        // 제한 시간도 취소 예외로 옴 — 사용자가 멈춘 것과 섞이면 줄이 말없이 멈춤
        _fake.Instead = _ => throw new TaskCanceledException("time out");

        Assert.Equal(GalleryProblem.Connect, (await Fails(() => Site().InfoAsync(5, default))).Problem);
    }

    [Fact]
    public async Task Cancel_IsACancel()
    {
        _fake.Add(5);
        using var cts = new CancellationTokenSource();
        _fake.Instead = _ => { cts.Cancel(); throw new OperationCanceledException(cts.Token); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Site().InfoAsync(5, cts.Token));
        Assert.Single(_fake.Requests);
    }

    [Fact]
    public async Task Cover_IsTheFirstPagesSmallPicture_AskedOnce()
    {
        var work = _fake.Add(5);
        var site = Site();
        var info = await site.InfoAsync(5, default);

        Assert.Equal(work.Pages[0].Picture, await site.CoverAsync(info, default));
        await site.CoverAsync(info, default);
        Assert.Equal(1, _fake.Count("webpbigtn"));
    }

    [Fact]
    public async Task Check_AllRight_IsNull()
    {
        _fake.Add(5);

        Assert.Null(await Site().CheckAsync(default));
        Assert.Equal(1, _fake.Count("webpbigtn"));   // 그림 주소의 규칙까지 봄
    }

    [Fact]
    public async Task Check_AWorkThatIsGone_IsNotAWrongAddress()
    {
        // 목록에는 있는데 막 지워진 작품·정보의 꼴이 이상한 작품이 맨 앞에 있을 수 있음
        for (int id = 5; id > 0; id--) _fake.Add(id);
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains("/5.js") ? FakeGallerySite.Status(HttpStatusCode.NotFound) : r.RequestUri.AbsolutePath.Contains("/4.js") ? FakeGallerySite.Html() : null;

        Assert.Null(await Site().CheckAsync(default));
        Assert.Equal(1, _fake.Count("webpbigtn"));
    }

    [Theory]
    [InlineData("nozomi")]
    [InlineData("galleries/")]
    [InlineData("gg.js")]
    [InlineData("webpbigtn")]
    public async Task Check_SaysWhatIsWrong(string broken)
    {
        _fake.Add(5);
        _fake.Instead = r => r.RequestUri!.AbsolutePath.Contains(broken) ? FakeGallerySite.Html() : null;

        Assert.False(string.IsNullOrWhiteSpace(await Site().CheckAsync(default)));
    }
}
