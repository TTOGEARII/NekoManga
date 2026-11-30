using System.Net;
using System.Text;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>Google 번역(기본 번역기)이 못 답할 때 쪽의 실패 까닭으로 뜨는 글 — 가짜 응답기로 본다(네트워크 없음).
/// 전에는 HttpClient의 영어 예외 글("Response status code does not indicate success: 429 (Too Many Requests).")이 그대로 떴다:
/// 무료 끝점이 막으면 무엇을 할지 알 수 없었다(2026-11-29 실측 — 이 PC에서는 첫 요청부터 429 "Sorry...", Retry-After 없음).</summary>
public class GoogleTranslatorErrorTests
{
    /// <summary>가짜 Google — 받은 요청 수를 센다. 처음 <paramref name="okFirst"/>번은 번역 하나("가")로 답하고 그 뒤로 정해 둔 답을 한다.</summary>
    private sealed class Reply(HttpStatusCode status, string body = "", bool down = false, bool hang = false, int okFirst = 0) : HttpMessageHandler
    {
        private int _requests;
        public int Requests => Volatile.Read(ref _requests);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _requests) <= okFirst)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[[[\"가\",\"一\",null,null,1]],null,\"ja\"]", Encoding.UTF8, "application/json") };
            if (down) throw new HttpRequestException("No such host is known.");
            if (hang) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static Task<IReadOnlyList<string>> Ask(Reply google, CancellationToken ct = default, params string[] texts) =>
        new GoogleTranslator(google).TranslateAsync(texts.Length > 0 ? texts : ["おはよう"], "ja", "ko", ct);

    [Fact]
    public async Task Answer_IsPutTogetherFromItsPieces()
    {
        // 응답: [[[번역문, 원문, …], [조각 2 …]], …] — 조각을 이어 붙인다
        var google = new Reply(HttpStatusCode.OK, "[[[\"좋은 \",\"おは\",null,null,1],[\"아침\",\"よう\",null,null,1]],null,\"ja\"]");

        var answer = await Ask(google);

        Assert.Equal(new[] { "좋은 아침" }, answer);
        Assert.Equal(1, google.Requests);
    }

    [Fact]
    public async Task Blocked_SaysSo_AndWhatToDo_WithoutAskingAgain()
    {
        var google = new Reply(HttpStatusCode.TooManyRequests, "<html><title>Sorry...</title></html>");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(google));

        Assert.Contains("Google", ex.Message);
        Assert.Contains("429", ex.Message);
        Assert.Contains("다른 번역기", ex.Message);                      // 할 일을 알린다
        Assert.DoesNotContain("Response status code", ex.Message);       // HttpClient의 영어 글이 아니다
        // 다시 보내지 않는다 — 막힌 동안에는 다시 물어도 풀리지 않고(Retry-After도 없다) 요청만 더 쌓인다
        Assert.Equal(1, google.Requests);
    }

    [Fact]
    public async Task Blocked_OnALaterBubble_FailsThePage_AndStopsAsking()
    {
        // 말풍선마다 요청 하나다 — 첫 말풍선은 옮겼고 둘째에서 막혔다: 남은 말풍선을 더 보내지 않고 쪽은 실패로(반만 옮긴 쪽을 돌려주지 않는다)
        var google = new Reply(HttpStatusCode.TooManyRequests, okFirst: 1);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(google, default, "一", "二", "三"));

        Assert.Contains("429", ex.Message);
        Assert.Equal(2, google.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    [InlineData(HttpStatusCode.Forbidden, "403")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "503")]
    public async Task OtherHttpError_NamesTheCode(HttpStatusCode status, string code)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(new Reply(status)));

        Assert.Contains("Google", ex.Message);
        Assert.Contains(code, ex.Message);
        Assert.DoesNotContain("Response status code", ex.Message);
    }

    [Fact]
    public async Task NoConnection_SaysToCheckTheInternet_AndKeepsTheCause()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(new Reply(HttpStatusCode.OK, down: true)));

        Assert.Contains("Google", ex.Message);
        Assert.Contains("인터넷", ex.Message);
        Assert.Contains("No such host is known.", ex.Message);   // 까닭은 남긴다(프록시·DNS·방화벽을 가릴 단서)
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Theory]
    [InlineData("<html><title>Sorry...</title></html>")]   // 막는 쪽이 200으로 안내 쪽을 줄 때
    [InlineData("")]
    [InlineData("{\"error\":{\"code\":403}}")]             // JSON이지만 번역의 꼴이 아니다 — 꼴이 다른 답의 런타임 예외 글도 그대로 띄우지 않는다
    [InlineData("[]")]
    [InlineData("[[[5,\"一\"]]]")]
    public async Task UnreadableAnswer_IsNotShownAsAParserMessage(string body)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Ask(new Reply(HttpStatusCode.OK, body)));

        Assert.Contains("Google", ex.Message);
        Assert.Contains("읽지 못했다", ex.Message);
    }

    [Fact]
    public async Task Stopped_WhileWaitingForGoogle_StaysACancellation()
    {
        // 사용자가 멈춘 것은 오류가 아니다 — 러너는 취소 예외일 때만 작업 전체를 멈춘 것으로 다룬다
        using var stop = new CancellationTokenSource();
        var asking = Ask(new Reply(HttpStatusCode.OK, hang: true), stop.Token);

        stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asking);
    }
}
