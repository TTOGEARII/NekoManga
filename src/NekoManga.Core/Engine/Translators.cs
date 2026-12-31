using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Engine;

/// <summary>번역기 공통 인터페이스 (Google·DeepL·LLM)</summary>
public interface ITranslator
{
    /// <summary>원문들을 번역함</summary>
    /// <param name="texts">원문들</param>
    /// <param name="sourceLang">원문 언어 코드</param>
    /// <param name="targetLang">번역 언어 코드</param>
    /// <returns>같은 차례의 번역문들</returns>
    Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct);

    /// <summary>옵션(<see cref="TranslateOptions"/>)을 같이 넘겨 번역함. 옵션을 안 받는 번역기는 옵션 없는 쪽으로 감</summary>
    /// <param name="options">번역 옵션 (용어집·앞 쪽 문맥·효과음 여부)</param>
    Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
        => TranslateAsync(texts, sourceLang, targetLang, ct);

    /// <summary>같은 글에 다른 답이 올 수 있는지 (LLM만 true)</summary>
    bool AnswersVary => false;
}

/// <summary>지시문을 못 받는 번역기(Google·DeepL) 공통 틀. 용어집은 원문에 바꿔 넣고 보냄</summary>
public abstract class PlainTranslator : ITranslator
{
    /// <summary>원문들을 번역함</summary>
    /// <param name="texts">원문들</param>
    /// <param name="sourceLang">원문 언어 코드</param>
    /// <param name="targetLang">번역 언어 코드</param>
    /// <returns>같은 차례의 번역문들</returns>
    public abstract Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct);

    /// <summary>용어집만 원문에 바꿔 넣고 번역함. 문맥·효과음 지시는 못 씀</summary>
    /// <param name="options">번역 옵션 (용어집만 씀)</param>
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
        => TranslateAsync(texts.Select(t => Glossary.ApplySource(t, options.Glossary)).ToList(), sourceLang, targetLang, ct);
}

/// <summary>구글 웹 번역 (무료 엔드포인트, 키 불필요). 기본 엔진</summary>
public class GoogleTranslator : PlainTranslator
{
    private static readonly HttpClient SharedHttp = CreateClient(null);
    private readonly HttpClient Http = SharedHttp;

    public GoogleTranslator() { }

    /// <summary>시험용 이음새. 네트워크 없이 가짜 응답기로 요청·응답을 봄</summary>
    /// <param name="handler">가짜 응답기</param>
    internal GoogleTranslator(HttpMessageHandler handler) => Http = CreateClient(handler);

    /// <summary>번역용 HTTP 클라이언트를 만듦</summary>
    /// <param name="handler">가짜 응답기 (null이면 기본)</param>
    /// <returns>User-Agent를 지정한 클라이언트</returns>
    private static HttpClient CreateClient(HttpMessageHandler? handler)
    {
        var c = handler == null ? new HttpClient() : new HttpClient(handler);
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
        return c;
    }

    /// <summary>말풍선마다 요청을 보내 번역함 (무료 엔드포인트라 요청 사이에 쉼)</summary>
    /// <returns>같은 차례의 번역문들 (빈 글은 "")</returns>
    public override async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
    {
        var results = new List<string>(texts.Count);
        foreach (var text in texts)
        {
            if (string.IsNullOrWhiteSpace(text)) { results.Add(""); continue; }
            var json = await GetAsync(RequestUrl(text, sourceLang, targetLang), ct);
            // 응답: [[[번역문, 원문, ...], [조각2...]], ...]
            var sb = new System.Text.StringBuilder();
            try
            {
                if (JsonNode.Parse(json)?[0] is JsonArray segs)
                    foreach (var seg in segs)
                        if (seg?[0] != null) sb.Append(seg[0]!.GetValue<string>());
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or ArgumentOutOfRangeException or FormatException)
            {
                // JSON이 아니거나(막는 쪽의 안내 쪽) 번역 꼴이 아닌 답. 파서·런타임의 영어 글이 쪽의 실패 까닭으로 뜨지 않게 함
                throw new InvalidOperationException(Loc.T("Google 번역의 답을 읽지 못했다냥. 조금 뒤 다시 해 줘냥."));
            }
            results.Add(sb.ToString().Trim());
            await Task.Delay(120, ct); // 무료 엔드포인트라 과속 금지
        }
        return results;
    }

    /// <summary>요청 하나를 보내고 답의 글을 받음. 못 받으면 화면에 뜰 글로 바꿔 던짐 (쪽의 실패 까닭으로 그대로 뜸)</summary>
    /// <remarks>무료 끝점은 요청이 잦았던 PC를 한동안 통째로 막음 (HTTP 429). 막힌 동안은 다시 물어도 안 풀리고 요청만 쌓여서 다시 안 보냄.
    /// 사용자의 멈춤·제한 시간(취소 예외)은 그대로 둠 (러너가 그것으로 멈춤을 가림)</remarks>
    /// <returns>답의 글</returns>
    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try { resp = await Http.GetAsync(url, ct); }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(Loc.F($"Google 번역에 연결하지 못했다냥 — 인터넷 연결을 확인해 줘냥. ({ex.Message})"), ex);
        }
        using (resp)
        {
            int code = (int)resp.StatusCode;
            if (code == 429)
                throw new InvalidOperationException(Loc.T("Google 번역이 요청이 많다며 막았다냥 (HTTP 429). 한참 뒤에 다시 하거나, 설정 → 번역에서 다른 번역기를 골라 줘냥."));
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(Loc.F($"Google 번역 오류다냥 (HTTP {code}). 조금 뒤 다시 해 줘냥."));
            return await resp.Content.ReadAsStringAsync(ct);
        }
    }

    /// <summary>말풍선 하나를 번역해 달라는 요청 주소를 만듦 (언어 코드는 <see cref="RequestCode"/>를 거침)</summary>
    /// <returns>요청 주소</returns>
    internal static string RequestUrl(string text, string sourceLang, string targetLang) =>
        "https://translate.googleapis.com/translate_a/single?client=gtx&dt=t" +
        $"&sl={RequestCode(sourceLang)}&tl={RequestCode(targetLang)}&q={Uri.EscapeDataString(text)}";

    /// <summary>Google에 보낼 언어 코드를 만듦. 무료 엔드포인트가 못 알아듣는 세 글자 코드만 두 글자로 바꿈 (zho·chi·cmn → zh-CN, jpn → ja, kor → ko, eng → en)</summary>
    /// <remarks>세 글자 코드를 그대로 보내면 목표 코드는 오류 없이 영어로 답하고 원문 코드는 원문을 못 알아봄. 그러면 뒷손질이 영어 번역문을 중국어 규칙으로 손질하게 됨.
    /// 그 밖의 코드(zh-TW 등)는 그대로. LLM이 못 준 줄을 메우는 Google 호출에도 적용되고 DeepL·LLM 요청은 안 바꿈</remarks>
    /// <param name="code">설정의 언어 코드 (앞뒤 공백·대소문자는 가리지 않음)</param>
    /// <returns>Google이 받는 언어 코드</returns>
    internal static string RequestCode(string code) => (code ?? "").Trim().ToLowerInvariant() switch
    {
        "zho" or "chi" or "cmn" => "zh-CN",
        "jpn" => "ja",
        "kor" => "ko",
        "eng" => "en",
        _ => code!,
    };
}

/// <summary>DeepL API 번역기. 키가 :fx로 끝나면 무료 호스트 씀. 용어집 API는 안 씀 (키마다 따로 올려야 해서)</summary>
public class DeepLTranslator(string apiKey) : PlainTranslator
{
    private static readonly HttpClient Http = new();

    /// <summary>DeepL API에 한 번에 보내 번역함</summary>
    public override async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
    {
        var host = apiKey.TrimEnd().EndsWith(":fx") ? "api-free.deepl.com" : "api.deepl.com";
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v2/translate");
        req.Headers.Add("Authorization", $"DeepL-Auth-Key {apiKey}");
        req.Content = JsonContent.Create(new
        {
            text = texts,
            source_lang = sourceLang.ToUpperInvariant(),
            // 대문자로만 바꿔 보냄. DeepL 문서의 중국어 목표는 ZH·ZH-HANS·ZH-HANT뿐이라
            // zh-CN·zh-TW 같은 꼴은 문서에 없음 (거절될지는 키가 없어 미확인, 코드는 안 고침)
            target_lang = targetLang.ToUpperInvariant(),
        });
        using var resp = await Http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            // 키 문제가 아닌 실패는 그렇게 알림 (요청이 많음·한도·서버 오류)
            int code = (int)resp.StatusCode;
            throw new InvalidOperationException(code == 456 ? Loc.T("DeepL의 이번 달 사용 한도를 다 썼다냥 (HTTP 456).")
                : code == 429 || code >= 500 ? Loc.F($"DeepL이 잠깐 답하지 못했다냥 (HTTP {code}) — 조금 뒤 다시 해 줘냥.")
                : Loc.F($"DeepL 오류 (HTTP {code}) — 설정의 API 키를 확인해 줘냥."));
        }
        var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        return (root?["translations"] as JsonArray)?
            .Select(t => t?["text"]?.GetValue<string>() ?? "").ToList() ?? new List<string>();
    }
}

/// <summary>지시문과 글을 보내면 글로 답하는 모델 (OpenAI 호환 chat). 번역 말고 화 전체 검수(<see cref="Pipeline.ChapterReview"/>) 같은 일에 씀</summary>
/// <remarks>LLM 번역기(<see cref="LlmTranslator"/>·<see cref="RotatingTranslator"/>)만 구현함. Google·DeepL을 고르면 이 일을 못 한다고 화면이 알림. 못 답하면 던짐 (반쯤 받은 답은 안 돌려줌)</remarks>
public interface IChatModel
{
    /// <summary>지시문과 글을 보내 답의 본문을 받음</summary>
    /// <param name="system">시스템 지시문</param>
    /// <param name="user">사용자 글</param>
    /// <param name="maxTokens">답의 토큰 상한</param>
    /// <returns>답의 본문</returns>
    Task<string> AskAsync(string system, string user, int maxTokens, CancellationToken ct);
}

/// <summary>번역 요청에 글과 함께 딸려 보낸 것 — 서비스가 거절하면 하나씩 빼 봄</summary>
/// <param name="Image">쪽 그림</param>
/// <param name="ThinkingOff">추론 끄기</param>
/// <param name="Extra">서비스별 값</param>
internal readonly record struct RequestParts(bool Image, bool ThinkingOff, bool Extra)
{
    /// <summary>거절당한 요청에서 다음에 보내 볼 꼴을 정함</summary>
    /// <remarks>답이 그림을 말하면 그림부터 뺌. 까닭을 안 적은 400은 추론 끄기·서비스별 값을 먼저 빼 보고, 그래도 안 되면 그 둘을 되살리고 그림을 뺌
    /// (그림 탓인데 추론이 켜진 채 남아 작업 내내 느려지지 않게). 그림은 한 번 빼면 되살리지 않아 되풀이가 끝남</remarks>
    /// <param name="first">처음 보낸 꼴</param>
    /// <param name="status">HTTP 상태 코드</param>
    /// <param name="body">응답 본문</param>
    /// <param name="model">모델 이름 (이름 속의 vision을 그림 얘기로 안 읽게)</param>
    /// <returns>다음 꼴, 빼 볼 것이 없으면 null</returns>
    public RequestParts? Without(RequestParts first, int status, string body, string model)
    {
        bool imageMaybe = Image && LlmRefusal.RefusesImage(status, body, model);
        if (imageMaybe && LlmRefusal.SaysImage(body, model)) return first with { Image = false };
        // 모델이 없다는 답에는 다시 안 보냄, 서비스별 값은 내용 거절이면 안 뺌
        if (status == 400 && !LlmRefusal.IsModelMissing(400, body))
        {
            if (ThinkingOff) return this with { ThinkingOff = false };
            if (Extra && !LlmRefusal.IsContentBlock(400, body)) return this with { Extra = false };
        }
        return imageMaybe ? first with { Image = false } : null;
    }
}

/// <summary>OpenAI 호환 chat API를 쓰는 LLM 번역기 (DeepSeek·Grok·Ollama·무료 서비스). 한 쪽의 풍선을 번호로 묶어 한 번에 번역하고 번호로 되돌림</summary>
/// <remarks>추론 모델은 추론 토큰도 max_tokens에 들어가서 상한이 작으면 추론만 하다 끊겨(finish_reason=length) 본문이 빔 → 원문이 그대로 들어감.
/// 대책: ① DeepSeek은 thinking을 끔 ② 상한을 넉넉히 ③ 그래도 비면 상한을 키워 한 번 더 ④ 끝내 못 받은 줄은 Google로 메움</remarks>
/// <param name="engineName">화면에 보일 엔진 이름</param>
/// <param name="disableThinking">true면 thinking을 끄는 파라미터를 같이 보냄</param>
/// <param name="timeout">요청 제한 시간. null이면 번역 150초·화 전체 검수 300초</param>
/// <param name="local">true면 내 PC에서 도는 서버 (Ollama). 연결·HTTP 오류의 안내가 달라짐</param>
public class LlmTranslator(string endpoint, string apiKey, string model, string engineName, bool disableThinking = false, TimeSpan? timeout = null, bool local = false) : ITranslator, IChatModel, ITranslationReport
{
    /// <summary>알릴 곳 (진행 줄) — 쪽 그림을 못 읽는 모델일 때 한 번</summary>
    public Action<string>? Notify { get; set; }
    /// <summary>쪽 그림을 못 읽는다는 답을 받았는지 (이 번역기의 수명 = 작업 동안 글만 보냄)</summary>
    internal bool ImageRefused { get; private set; }

    public bool NeedsALook => ImageRefused;

    public string? Summary() => ImageRefused ? Loc.F($"{engineName}의 모델이 쪽 그림을 읽지 못해 글만 보냈다냥") : null;

    /// <summary>번역 요청의 제한 시간</summary>
    internal TimeSpan RequestTimeout => timeout ?? Http.Timeout;
    /// <summary>429 뒤 다시 보내기 전에 쉬는 시간. null이면 서버가 알려 준 시간(Retry-After)이나 기본값 (시험에서는 0)</summary>
    internal TimeSpan? RateLimitWait { get; init; }
    /// <summary>true면 못 준 줄을 Google로 안 메우고 비워 돌려줌, 제한 시간도 던짐 (무료 돌려쓰기가 다음 서비스로 넘김)</summary>
    internal bool NoFill { get; init; }
    /// <summary>true면 연결 확인용: 답 상한을 작게 잡고, 한도·연결 실패·제한 시간에 다시 보내지 않음 (요청 한 번으로 가름)</summary>
    internal bool Probe { get; init; }
    /// <summary>연결 확인 요청의 답 상한</summary>
    internal const int ProbeMaxTokens = 1024;
    /// <summary>요청 본문에 더 넣을 값 (서비스마다 다른 추론 끄기 등). 400이 오면 이 번역기는 그 뒤로 안 넣음</summary>
    internal JsonObject? ExtraBody { get; init; }
    private bool _extraRefused;
    /// <summary>돌려쓰기 안에서 429 뒤 한 번 다시 보내기 전에 쉬는 시간의 상한 (길게 쉬는 것은 돌려쓰기가 맡음)</summary>
    internal static readonly TimeSpan RotationResendCap = TimeSpan.FromSeconds(5);
    /// <summary>429를 받고 다시 보내는 횟수</summary>
    private const int RateLimitRetries = 2;
    /// <summary>제한 시간을 따로 준 번역기의 HttpClient (제한 시간마다 하나)</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<TimeSpan, HttpClient> TimedHttp = new();

    /// <summary>요청을 보냄. 키가 비면 Authorization 없이 보내고, 429면 잠깐 쉬고 다시 보냄 (두 번까지)</summary>
    /// <param name="body">요청 본문</param>
    /// <param name="shared">제한 시간을 따로 안 줬을 때 쓸 HttpClient</param>
    /// <returns>응답 (429가 끝까지 이어지면 그 응답)</returns>
    private async Task<HttpResponseMessage> PostAsync(JsonObject body, HttpClient shared, CancellationToken ct)
    {
        var http = timeout is { } limit ? TimedHttp.GetOrAdd(limit, t => new HttpClient { Timeout = t }) : shared;
        var json = body.ToJsonString();
        for (int tries = 0; ; tries++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
            // 키 없는 서버(Ollama)에는 Authorization을 안 붙임
            if (!string.IsNullOrWhiteSpace(apiKey)) req.Headers.Add("Authorization", $"Bearer {apiKey}");
            req.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            var resp = SendOverride != null ? await SendOverride(req, ct) : await http.SendAsync(req, ct);
            // 돌려쓰기 안(NoFill)에서는 한 번만 짧게 다시 보냄, 연결 확인은 안 보냄
            if ((int)resp.StatusCode != 429 || tries >= (Probe ? 0 : NoFill ? 1 : RateLimitRetries)) return resp;
            // 요청이 잦다고 막힘: 서버가 알려 준 시간(30초까지)이나 5초·10초 쉬고 다시
            var wait = RateLimitWait ?? resp.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5 * (tries + 1));
            resp.Dispose();
            var cap = NoFill ? RotationResendCap : TimeSpan.FromSeconds(30);
            if (wait > cap) wait = cap;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        }
    }

    /// <summary>HTTP 오류의 화면 글을 만들고 실패 갈래(<see cref="LlmFailKind"/>)를 닮</summary>
    /// <param name="status">HTTP 상태 코드</param>
    /// <param name="body">응답 본문 (내용 거절인지 봄)</param>
    /// <returns>던질 예외</returns>
    /// <param name="retryAfter">서버가 알려 준 기다릴 시간 (Retry-After)</param>
    private InvalidOperationException HttpError(int status, string? body = null, TimeSpan? retryAfter = null)
    {
        var kind = LlmRefusal.IsContentBlock(status, body) ? LlmFailKind.Refusal
            : LlmRefusal.IsModelMissing(status, body) ? LlmFailKind.ModelMissing : LlmFailure.KindOf(status, body);
        return LlmFailure.TagRetry(LlmFailure.Tag(Plain(), kind), retryAfter);

        InvalidOperationException Plain()
        {
            // 다시 보내도 막힌 429
            if (status == 429) return new(Loc.F($"{engineName}가 요청이 너무 잦다고 막았다냥 (HTTP 429) — 잠시 뒤에 다시 해 줘냥."));
            // 받기만 하고 답은 아직 없음 (NVIDIA)
            if (status == 202) return new(Loc.F($"{engineName}가 아직 답을 준비하지 못했다냥 (HTTP 202) — 잠시 뒤에 다시 해 줘냥."));
            // 무료 한도·크레딧이 바닥남
            if (status == 402) return new(Loc.F($"{engineName}의 무료 한도나 크레딧이 다 됐다냥 (HTTP 402)."));
            // 내 PC의 서버는 키가 없음. 모델을 안 받았을 때가 흔함
            if (local) return new(Loc.F($"{engineName} 오류 (HTTP {status}) — 모델을 받아 뒀는지 확인해 줘냥 (ollama pull {model})."));
            // 고른 모델이 그 서비스에 없음 (목록이 바뀌었거나 이름을 잘못 적음)
            if (kind == LlmFailKind.ModelMissing) return new(Loc.F($"{engineName}에 {model} 모델이 없다냥 — 설정에서 다시 골라 줘냥."));
            return new(Loc.F($"{engineName} 오류 (HTTP {status}) — 설정의 API 키를 확인해 줘냥."));
        }
    }

    /// <summary>응답을 읽어 답의 본문과 끝난 까닭을 꺼냄. 202나 본문의 error(choices 없음)는 그 서비스의 실패로 던짐</summary>
    /// <param name="status">HTTP 상태 코드 (성공 계열)</param>
    /// <param name="text">응답 본문</param>
    /// <returns>답의 본문과 finish_reason. 내용 거절이면 본문이 빔</returns>
    private (string Content, string Finish) ReadAnswer(int status, string text)
    {
        if (status == 202) throw HttpError(202);
        JsonNode? root;
        // JSON이 아닌 답(막는 쪽의 안내 쪽 등)은 잠깐 막힌 것으로 (날것의 파서 오류로 그 서비스가 작업에서 빠지지 않게)
        try { root = JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { throw HttpError(502, text); }
        if (LlmRefusal.BodyError(root) is { } err)
        {
            // 내용 거절은 빈 답으로 (줄이 다른 번역기로 넘어감), 나머지는 그 코드의 오류로
            if (err.Refusal) return ("", "content_filter");
            throw HttpError(err.Status, text);
        }
        // 답이 하나도 없으면(빈 choices) 내용 거절처럼 빈 답으로 (줄이 다른 번역기로 넘어감)
        if (root?["choices"] is not JsonArray { Count: > 0 } choices) return ("", "content_filter");
        var choice = choices[0];
        // 본문(content)만 읽음: 생각 칸(reasoning·reasoning_content)은 안 쓰고, 본문 머리에 섞인 생각 블록은 뗌. 조각 배열로 온 본문은 글 조각만 이음
        string content = choice?["message"]?["content"] switch
        {
            JsonValue value when value.TryGetValue<string>(out var whole) => whole,
            JsonArray parts => string.Concat(parts.Select(p => p?["text"] is JsonValue t && t.TryGetValue<string>(out var piece) ? piece : "")),
            _ => "",
        };
        return (StripThinking(content), choice?["finish_reason"] is JsonValue reason && reason.TryGetValue<string>(out var finish) ? finish : "");
    }

    private static readonly Regex LeadingThought = new(@"^\s*<(think|thought)>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>답 머리의 생각 블록(&lt;thought&gt;…&lt;/thought&gt;·&lt;think&gt;…&lt;/think&gt;)을 뗌</summary>
    /// <returns>남은 답. 블록이 안 닫혔거나 남는 것이 없으면 "" (빈 답으로 다룸)</returns>
    internal static string StripThinking(string content)
    {
        var m = LeadingThought.Match(content ?? "");
        if (!m.Success) return content ?? "";
        int end = content!.IndexOf($"</{m.Groups[1].Value}>", m.Length, StringComparison.OrdinalIgnoreCase);
        return end < 0 ? "" : content[(end + m.Groups[1].Length + 3)..].Trim();
    }

    /// <summary>요청 본문에 서비스별 값을 더함</summary>
    private JsonObject WithExtra(JsonObject body, bool on)
    {
        if (on)
            foreach (var (k, v) in ExtraBody!) body[k] = v?.DeepClone();
        return body;
    }

    /// <summary>이 번역기가 처음 보낼 꼴 (거절당했던 것은 뺌)</summary>
    private RequestParts FirstParts(bool image) => new(image && !ImageRefused, disableThinking, ExtraBody != null && !_extraRefused);

    /// <summary>빼고 보내서 답을 받은 것은 이 번역기의 수명(= 작업) 동안 안 보냄 — 빼도 안 됐으면 그 탓이 아니라 아무것도 안 적음</summary>
    private void Learn(RequestParts first, RequestParts sent)
    {
        if (first.Extra && !sent.Extra) _extraRefused = true;
        if (!first.Image || sent.Image) return;
        ImageRefused = true;
        Notify?.Invoke(Loc.F($"{engineName}의 모델이 쪽 그림을 읽지 못해 이번 작업은 글만 보낸다냥"));
    }

    /// <summary>내 PC의 서버에 연결이 안 될 때의 화면 글</summary>
    private static InvalidOperationException ServerDown(Exception inner) =>
        new(Loc.T("Ollama 서버가 꺼져 있다냥 — Ollama를 실행한 뒤 다시 해 줘냥."), inner);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(150) };
    /// <summary>화 전체 검수용 (한 화를 한 번에 보내서 답이 늦음, 제한 시간 300초)</summary>
    private static readonly HttpClient LongHttp = new() { Timeout = TimeSpan.FromSeconds(300) };
    /// <summary>보내는 자리를 바꿔 끼우는 시험용 이음새 (서버 없이 <see cref="AskAsync"/>의 오류 길을 봄). 비면 실제로 보냄</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SendOverride { get; init; }
    /// <summary>네트워크 오류 뒤 다시 보내기 전에 쉬는 시간 (시험에서는 0)</summary>
    internal TimeSpan ResendWait { get; init; } = TimeSpan.FromSeconds(2);

    public bool AnswersVary => true;

    /// <summary>옵션 없이 번역함</summary>
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        => TranslateAsync(texts, sourceLang, targetLang, TranslateOptions.None, ct);

    /// <summary>한 쪽의 풍선을 번호 붙여 한 번에 번역함. LLM이 못 준 줄은 Google로 메움</summary>
    /// <param name="options">번역 옵션 (용어집·앞 쪽 문맥·효과음·풍선 자리·쪽 그림·작품 지침)</param>
    /// <returns>texts와 같은 차례의 번역문 (빈 글은 "")</returns>
    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
    {
        var nonEmpty = texts.Select((t, i) => (t, i)).Where(x => !string.IsNullOrWhiteSpace(x.t)).ToList();
        if (nonEmpty.Count == 0) return texts.Select(_ => "").ToList();

        var srcName = LangName(sourceLang);
        var tgtName = LangName(targetLang);
        // 풍선 자리는 줄 수와 같을 때만 쓰고 빈 줄을 뺀 차례에 맞춰 고름
        var places = options.Places is { } all && all.Count == texts.Count ? nonEmpty.Select(x => all[x.i]).ToList() : null;
        if (places == null && options.Places != null) options = options with { Places = null };   // 프롬프트의 자리 설명도 뺌
        var numbered = BuildUserText(nonEmpty.Select(x => x.t).ToList(), places);

        // 본문은 수백 토큰이지만 추론 모델은 추론 토큰도 쓰므로 넉넉히 잡고, 모자라면 키워서 한 번 더
        int maxTokens = Probe ? ProbeMaxTokens : Math.Clamp(1024 + nonEmpty.Count * 200, 2048, 8192);
        var first = FirstParts(options.PageImage != null);
        var sent = first;
        string[] parsed = new string[nonEmpty.Count];
        bool timedOut = false;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var asked = sent.Image ? options : options with { PageImage = null };
            var sys = BuildSystemPrompt(srcName, tgtName, asked);   // 그림을 빼면 지시문의 그림 얘기도 빠짐
            var body = WithExtra(BuildRequestBody(model, sys, numbered, maxTokens, sent.ThinkingOff, asked.PageImage), sent.Extra);

            HttpResponseMessage resp;
            try
            {
                resp = await PostAsync(body, Http, ct);
            }
            catch (HttpRequestException) when (attempt == 0 && !Probe)
            {
                // 일시적 네트워크 오류면 잠깐 쉬고 한 번 더
                await Task.Delay(ResendWait, ct);
                continue;
            }
            catch (HttpRequestException ex) when (local)   // 다시 보내도 연결이 안 됨: 서버가 꺼져 있음
            {
                throw ServerDown(ex);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // HttpClient 타임아웃은 취소 예외로 와서 사용자 취소와 구분이 안 됨 (그대로 던지면 러너가 '멈춤'으로 보고 작업 전체가 조용히 끝남)
                // 한 번 더 보내고, 또 넘기면 이 쪽은 Google로 메움 (연결 확인은 한 번에 가름)
                if (attempt == 0 && !Probe && !NoFill) continue;
                timedOut = true;
                break;
            }
            using var _ = resp;
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                // 딸려 보낸 것을 모르는 모델이면 하나씩 빼고 다시 물음 (그 쪽이 통째로 실패하지 않게)
                if (sent.Without(first, (int)resp.StatusCode, text, model) is not { } next)
                    throw HttpError((int)resp.StatusCode, text, LlmFailure.RetryAfterOf(resp));
                sent = next;
                attempt--;   // 뺄 것을 가리는 되물음은 횟수에 안 셈
                continue;
            }

            var (content, finish) = ReadAnswer((int)resp.StatusCode, text);
            if (sent != first) { Learn(first, sent); first = sent; }
            parsed = ParseNumbered(content, nonEmpty.Count);
            // NEKO_TRANSLATE_DBG=<파일>이면 보낸 지시문·글과 받은 답을 그대로 적음 (프롬프트 고칠 때 확인용)
            if (Environment.GetEnvironmentVariable("NEKO_TRANSLATE_DBG") is { Length: > 0 } dbg)
                try { File.AppendAllText(dbg, $"=== {engineName} {model} (attempt {attempt}, finish {finish})\n--- system\n{sys}\n--- user\n{numbered}\n--- answer\n{content}\n\n"); } catch { }   // loc:none
            int got = parsed.Count(p => !string.IsNullOrWhiteSpace(p));
            if (got == nonEmpty.Count) break;
            // 추론만 하다 끊겼으면 상한을 키워 한 번 더 (최대 32k, 모델이 거부하면 400 → 예외)
            if (finish == "length" && maxTokens < 32768 && !Probe) { maxTokens = Math.Min(32768, maxTokens * 4); continue; }
            break;
        }

        // 번호를 원래 인덱스로 되돌림. LLM이 못 준 줄은 Google로 메움 (실패하면 원문)
        var result = texts.Select(_ => "").ToArray();
        var missing = new List<int>();
        for (int k = 0; k < nonEmpty.Count; k++)
        {
            if (string.IsNullOrWhiteSpace(parsed[k])) missing.Add(k);
            else result[nonEmpty[k].i] = parsed[k];
        }
        // 돌려쓰기 안에서는 못 준 줄을 비워 돌려줌 (제한 시간으로 한 줄도 못 받았으면 던짐)
        if (NoFill && timedOut && missing.Count == nonEmpty.Count)
            throw LlmFailure.Tag(new TimeoutException(Loc.F($"{engineName}의 답이 너무 늦다냥 — 잠시 뒤에 다시 해 줘냥.")), LlmFailKind.Limit);
        if (missing.Count > 0 && !NoFill)
        {
            IReadOnlyList<string> fb = Array.Empty<string>();
            try { fb = await new GoogleTranslator().TranslateAsync(missing.Select(k => nonEmpty[k].t).ToList(), sourceLang, targetLang, options, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }   // Google 타임아웃·오류 → 원문으로 둠
            for (int m = 0; m < missing.Count; m++)
            {
                var k = missing[m];
                var v = m < fb.Count ? fb[m] : "";
                result[nonEmpty[k].i] = string.IsNullOrWhiteSpace(v) ? nonEmpty[k].t : v;
            }
        }
        return result;
    }

    /// <summary>지시문과 글을 그대로 보내고 답의 본문을 돌려줌 (화 전체 검수용, 다른 번역기로는 안 넘어감)</summary>
    /// <remarks>네트워크 오류는 한 번 다시 보내고, thinking을 모르는 모델이면 그것 없이 다시 보내고, 답이 길이로 끊기면 상한을 한 번 키워 다시 묻음.
    /// 그래도 끊기면 받은 데까지 안 쓰고 던짐 (끊긴 마지막 줄이 번역으로 안 들어가게). 제한 시간(300초)을 넘기면 <see cref="TimeoutException"/> (사용자 취소와 가름)</remarks>
    /// <param name="system">시스템 지시문</param>
    /// <param name="user">사용자 글</param>
    /// <param name="maxTokens">답의 토큰 상한 (끊기면 한 번 키움)</param>
    /// <returns>답의 본문</returns>
    public async Task<string> AskAsync(string system, string user, int maxTokens, CancellationToken ct)
    {
        bool resent = false, grown = false;
        var first = FirstParts(image: false);
        var sent = first;
        while (true)
        {
            var body = WithExtra(BuildRequestBody(model, system, user, maxTokens, sent.ThinkingOff, null), sent.Extra);
            HttpResponseMessage resp;
            try
            {
                resp = await PostAsync(body, LongHttp, ct);
            }
            catch (HttpRequestException) when (!resent)   // 네트워크 오류는 한 번만 다시 보냄
            {
                resent = true;
                await Task.Delay(ResendWait, ct);
                continue;
            }
            catch (HttpRequestException ex) when (local)   // 다시 보내도 연결이 안 됨: 서버가 꺼져 있음
            {
                throw ServerDown(ex);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)   // HttpClient 제한 시간 (사용자 취소 아님)
            {
                throw new TimeoutException(Loc.F($"{engineName}의 답이 너무 늦다냥 — 잠시 뒤에 다시 해 줘냥."));
            }
            using var _ = resp;
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                // 추론 끄기·서비스별 값을 모르는 모델이면 빼고 다시
                if (sent.Without(first, (int)resp.StatusCode, text, model) is not { } next)
                    throw HttpError((int)resp.StatusCode, text, LlmFailure.RetryAfterOf(resp));
                sent = next;
                continue;
            }
            var (content, finish) = ReadAnswer((int)resp.StatusCode, text);
            Learn(first, sent);
            if (Environment.GetEnvironmentVariable("NEKO_TRANSLATE_DBG") is { Length: > 0 } dbg)
                try { File.AppendAllText(dbg, $"=== {engineName} {model} (ask, max {maxTokens}, finish {finish})\n--- system\n{system}\n--- user\n{user}\n--- answer\n{content}\n\n"); } catch { }   // loc:none
            // 답이 길이로 끊김: 상한을 한 번 키워 다시 묻고, 또 끊기면 던짐
            if (finish == "length")
            {
                if (!grown && maxTokens < 32768) { grown = true; maxTokens = Math.Min(32768, maxTokens * 4); continue; }
                throw new InvalidOperationException(Loc.F($"{engineName}의 답이 너무 길어 끝까지 받지 못했다냥."));
            }
            return content;
        }
    }

    private static readonly Regex ThinkTag = new(@"<think>[\s\S]*?</think>", RegexOptions.Compiled);
    /// <summary>번호 붙은 줄: "[n] 글" 또는 "n. 글"·"n) 글"·"n: 글"</summary>
    private static readonly Regex NumberedLine = new(@"^(?:\[(\d+)\]|(\d+)[\.\):])\s*(.*)$", RegexOptions.Compiled);
    private static readonly Regex PlaceTag = new(@"^\s*<\d{1,3}\s*,\s*\d{1,3}>\s*", RegexOptions.Compiled);
    /// <summary>답 앞의 효과음 표시 (괄호 모양·대소문자 안 가림)</summary>
    private static readonly Regex SfxMark = new(@"^\s*[<＜\[［(（【]\s*SFX\s*[>＞\]］)）】]\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>소리 글씨 줄에 표시를 붙이라는 지시 (목소리는 대사로)</summary>
    private const string SfxMarkRule = "- A line may be a sound effect: an onomatopoeia or mimetic word for a sound, an impact or a motion, drawn on the artwork rather than said by anyone. " +
        "It is usually a short katakana word such as ドン, バタン, ドキ, ドキドキ, ザッ, バッ, ギッ, グググ, ゴゴゴ, or even a single fragment of one such as バ or タ. " +
        "Start such a line with <SFX> and then give its translation as usual: [n] <SFX> translation. Speech, thoughts, narration and every voice — moans, gasps, screams, laughter, panting " +
        "(such as あっ, はぁ, んっ, キャッ) — are never <SFX>, and neither is any line with a sentence in it.\n";

    /// <summary>답 앞의 효과음 표시와 자리 꼬리표를 뗌</summary>
    /// <param name="answer">번역기의 답 한 줄</param>
    /// <param name="marked">표시가 있었는지</param>
    /// <returns>표시를 뗀 번역문</returns>
    internal static string StripSfxTag(string answer, out bool marked)
    {
        var m = SfxMark.Match(answer ?? "");
        marked = m.Success;
        // 표시가 없으면 답 그대로
        if (!marked) return answer ?? "";
        return PlaceTag.Replace(answer![m.Length..], "").Trim();
    }

    /// <summary>번역할 줄을 "[n] 글" 꼴로 번호 붙여 한 덩어리로 만듦</summary>
    /// <param name="places">풍선 자리 (x,y %). 줄 수만큼 있을 때만 "[n] &lt;x,y&gt; 글"로 붙임 (수가 다르면 엉뚱한 줄에 붙으니 안 붙임)</param>
    /// <returns>번호 붙인 글 덩어리</returns>
    internal static string BuildUserText(IReadOnlyList<string> lines, IReadOnlyList<(int X, int Y)>? places)
    {
        bool tagged = places != null && places.Count == lines.Count;
        return string.Join("\n", lines.Select((t, k) => tagged ? $"[{k + 1}] <{places![k].X},{places[k].Y}> {t.Replace("\n", " ")}" : $"[{k + 1}] {t.Replace("\n", " ")}"));
    }

    /// <summary>요청 본문을 만듦 (OpenAI 호환 chat completions). 그림이 있으면 user content가 [글, 그림(JPEG data URL)] 두 조각이 됨 (그림을 읽는 모델만 받음)</summary>
    /// <param name="thinkingOff">true면 thinking을 끄는 파라미터를 넣음</param>
    /// <param name="pageImage">쪽 그림 JPEG (없으면 null)</param>
    /// <returns>요청 본문 JSON</returns>
    internal static JsonObject BuildRequestBody(string model, string system, string userText, int maxTokens, bool thinkingOff, byte[]? pageImage)
    {
        JsonNode user = pageImage == null
            ? JsonValue.Create(userText)
            : new JsonArray(
                new JsonObject { ["type"] = "text", ["text"] = userText },
                new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(pageImage) } });
        var body = new JsonObject
        {
            ["model"] = model,
            ["temperature"] = 0.3,
            ["max_tokens"] = maxTokens,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
        };
        if (thinkingOff) body["thinking"] = new JsonObject { ["type"] = "disabled" };
        return body;
    }

    /// <summary>"[n] 번역" 줄을 번호대로 배열에 담음. &lt;think&gt; 블록을 끼우거나 여러 줄을 한 줄에 이어 붙이는 모델(" [1] … [2] …")도 받아 줌</summary>
    /// <remarks>번호 없는 줄은 무시. 숫자로 시작하는 번역문("3명이…")을 번호로 오인하지 않게 대괄호 또는 구분 기호(. ) :)를 요구함</remarks>
    /// <param name="content">답의 본문</param>
    /// <param name="count">줄 수</param>
    /// <returns>번호 차례의 번역문 (못 받은 자리는 null)</returns>
    internal static string[] ParseNumbered(string content, int count)
    {
        var outp = new string[count];
        content = ThinkTag.Replace(content ?? "", "");
        foreach (var raw in Regex.Split(content, @"\n|(?=\[\d+\]\s)"))
        {
            var line = raw.Trim();
            var m = NumberedLine.Match(line);
            if (!m.Success) continue;
            var num = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (int.TryParse(num, out int n) && n >= 1 && n <= count && string.IsNullOrEmpty(outp[n - 1]))
                outp[n - 1] = PlaceTag.Replace(m.Groups[3].Value, "").Trim();   // 줄 앞에 붙여 보낸 풍선 자리를 따라 적은 답도 받음
        }
        return outp;
    }

    /// <summary>시스템 프롬프트를 만듦. 대사는 지시 + 용어집 + 앞 쪽 대사(참고용, 출력 금지), 효과음은 짧은 의성어·의태어 지시 (CarrotMangaTranslator 참고)</summary>
    /// <param name="srcName">원문 언어 이름 (영어)</param>
    /// <param name="tgtName">목표 언어 이름 (영어)</param>
    /// <returns>시스템 프롬프트</returns>
    internal static string BuildSystemPrompt(string srcName, string tgtName, TranslateOptions o)
    {
        var sb = new System.Text.StringBuilder();
        // 중국어 원문이면 일본어 전용 대목을 중국어 것으로 바꿈
        bool chinese = srcName == "Chinese";
        if (o.Sfx)
        {
            sb.Append($"You are a professional manga translator. Each numbered line is a sound effect or onomatopoeia drawn on the artwork, in {srcName}. ")
              .Append($"Translate each into the {tgtName} sound-effect expression a manga letterer would use: short (at most {TranslationCheck.SfxMaxChars} characters), no explanation, no quotation marks. ")
              .Append(chinese
                  ? $"Write the output entirely in {tgtName}: never leave Chinese characters in it (render stretched sounds with ~ or {tgtName} letters). "
                  : $"Write the output entirely in {tgtName}: never leave {srcName} characters such as kana, kanji or the prolonged-sound mark ー in it (render stretched sounds with ~ or {tgtName} letters). ")
              .Append("Output ONLY the translations, each prefixed with its number in [n] form, one per line. Do not add notes.");
        }
        else
        {
            // 대사: 화 전체 문맥으로 번역하고 공손함·위계·인물 말투를 지키게 함 (Carrot 지침)
            var g = o.Guide;
            sb.Append($"You are a professional manga translator. Translate the numbered lines from {srcName} to {tgtName}. ")
              .Append("They are the speech bubbles of one manga page, listed roughly in reading order.\n\nRules:\n")
              .Append("- A sentence often runs across consecutive bubbles. Read the whole page first, then translate so the bubbles read as one continuous, natural conversation. ")
              .Append("Keep every bubble on its own line: the same numbers and the same number of lines — never merge, split, drop or reorder lines.\n")
              .Append($"- Write natural spoken {tgtName}, the way a published {tgtName} edition of a manga reads, not a word-for-word rendering. ")
              .Append("Keep each speaker's tone, politeness level and personality consistent across the page and with the earlier pages. ")
              .Append("Match the register of each line: never make it cruder, more explicit, more formal or more polite than the original — soft or cute wording stays soft or cute.\n")
              .Append($"- Translate every word by its meaning. Never carry a {srcName} word into {tgtName} by its sound — slang, mimetic words and loanwords included; only the names of people and places, and glossary terms, keep their sound.\n")
              .Append($"- Render interjections, gasps, cries and moans with the expressions a {tgtName} reader would actually use, not a letter-by-letter transliteration.{InterjectionExamples(tgtName, chinese)}\n")
              .Append(chinese
                  ? $"- Write the output entirely in {tgtName}: never leave Chinese characters in it (render stretched sounds such as 啊—— with ~ or {tgtName} letters).\n"
                  : $"- Write the output entirely in {tgtName}: never leave {srcName} characters such as kana, kanji or the prolonged-sound mark ー in it (render stretched sounds with ~ or {tgtName} letters; drop a cut-off small っ, or show the cut-off with ! or …).\n")
              .Append("- The source text was read by OCR, so a line may contain a misread character or be only a fragment. When the surrounding bubbles make the intended words clear, translate those; ")
              .Append("otherwise translate what is written as plainly as you can. Never invent new content, and never spell out a line sound by sound: for an unreadable scrap, write the short natural reaction that fits the scene.\n")
              .Append(HonorificRule(g.Honorifics, tgtName))
              .Append(SourceEditionRule(srcName, tgtName));
            if (o.MarkSfx) sb.Append(SfxMarkRule);
            if (g.Tone == "Literal") sb.Append("- Stay close to the wording of the original: do not embellish or localize beyond what the grammar needs.\n");
            if (o.Places is { Count: > 0 })
                sb.Append("- Each line starts with the bubble's position on the page as <x,y> in percent (0,0 is the top-left corner, 100,100 the bottom-right). ")
                  .Append("Manga pages are read right to left, top to bottom: use the positions to tell which bubbles belong to the same exchange. Never output the positions.\n");
            if (o.PageImage != null)
                sb.Append("- The page image is attached: use it to see who is speaking, to whom, and in what mood. Translate only the numbered lines.\n");
            sb.Append("\nOutput ONLY the translations, each prefixed with its number in [n] form, one per line. Do not add notes.");
            if (g.Characters.Count > 0)
            {
                sb.Append("\n\nCharacters (who they are and how they speak — keep it consistent):");
                foreach (var (name, voice) in g.Characters.Take(TranslateGuide.MaxCharacters)) sb.Append('\n').Append(name).Append(": ").Append(voice);
            }
            if (!string.IsNullOrWhiteSpace(g.Notes))
                sb.Append("\n\nNotes for this work (follow them):\n").Append(g.Notes.Length > TranslateGuide.MaxNotesChars ? g.Notes[..TranslateGuide.MaxNotesChars] : g.Notes);
        }
        if (o.Glossary.Count > 0)
        {
            sb.Append("\n\nGlossary (always translate these terms exactly as given):");
            foreach (var (src, tgt) in o.Glossary) sb.Append('\n').Append(src).Append(" => ").Append(tgt);
        }
        if (o.Context.Count > 0)
        {
            sb.Append("\n\nContext from the previous pages, already translated — for reference only, do not translate or output these lines:");
            foreach (var (src, tr) in o.Context) sb.Append('\n').Append(src.Replace("\n", " ")).Append(" => ").Append(tr.Replace("\n", " "));
        }
        return sb.ToString();
    }

    /// <summary>감탄사·신음을 목표 언어 표현으로 옮기라는 줄에 붙이는 보기 (한국어·영어만, 보기가 없으면 소리를 글자대로 옮김)</summary>
    /// <param name="tgtName">목표 언어 이름 (영어)</param>
    /// <returns>보기 문장. 없으면 ""</returns>
    private static string InterjectionExamples(string tgtName, bool chinese = false) => (tgtName, chinese) switch
    {
        ("Korean", false) => " For example: えっ → 어?, わっ → 앗 or 우왓, うあ → 으앗, はぁはぁ → 하아 하아, んっ → 읏.",   // loc:none
        ("English", false) => " For example: えっ → Huh?, わっ → Whoa!, はぁはぁ → Hah... hah..., んっ → Nngh.",
        // 중국어 원문의 감탄사 보기
        ("Korean", true) => " For example: 欸 → 어?, 哇 → 우와, 啊啊 → 아아, 哈啊 → 하아, 嗯 → 응 or 읏.",   // loc:none
        ("English", true) => " For example: 欸 → Huh?, 哇 → Whoa!, 哈啊 → Hah..., 嗯 → Mm or Nngh.",
        _ => "",
    };

    /// <summary>중국어 원문일 때 더하는 지시 (일본 만화의 중국어판·일본어 경칭)</summary>
    /// <remarks>번역과 화 전체 검수가 같이 씀 (기준이 다르면 서로 되돌림). 이름 읽기 지시는 이름을 지어내 안 넣음</remarks>
    /// <returns>지시 한 줄, 중국어 원문이 아니면 ""</returns>
    internal static string SourceEditionRule(string srcName, string tgtName) => srcName != "Chinese" ? ""
        : "- The source is most likely the Chinese edition of a Japanese manga: the suffixes 酱, 桑, 君, 前辈 and 大人 after a name stand for the Japanese honorifics -chan, -san, -kun, senpai and -sama.\n";

    /// <summary>이름 뒤 경칭의 지침 한 줄을 만듦 (Keep·Natural·Drop). 번역과 화 전체 검수(<see cref="Pipeline.ChapterReview"/>)가 같은 글을 씀</summary>
    /// <param name="honorifics">설정 TranslateHonorifics</param>
    /// <param name="tgtName">목표 언어 이름 (영어)</param>
    /// <returns>프롬프트에 넣을 지침 줄</returns>
    internal static string HonorificRule(string honorifics, string tgtName) => honorifics switch
    {
        "Natural" => $"- Adapt name honorifics (-chan, -kun, -san, -sama, senpai …) to the way natural {tgtName} addresses the person: drop them where a {tgtName} speaker would just use the name, and use native terms of address where they fit.\n",
        "Drop" => "- Leave out name honorifics (-chan, -kun, -san, -sama …): use the bare name.\n",
        _ => $"- Keep name honorifics (-chan, -kun, -san, -sama, senpai …) in their customary {tgtName} form right after the name.\n",
    };

    /// <summary>프롬프트에 넣을 언어 이름 (언어 판정이 아님: zh-TW·zh-Hans 같은 꼴은 코드 그대로 넘어가 간체·번체 구분이 프롬프트에 남음)</summary>
    /// <returns>영어 이름. 모르는 코드는 그대로</returns>
    internal static string LangName(string code) => code switch
    {
        "ja" => "Japanese", "ko" => "Korean", "en" => "English", "zh" => "Chinese", _ => code,
    };
}

/// <summary>설정에 맞는 번역기를 만드는 곳</summary>
public static class TranslatorFactory
{
    // OpenAI 호환 엔드포인트·기본 모델 (설정에서 바꿀 수 있음)
    public const string DeepSeekEndpoint = "https://api.deepseek.com/chat/completions";
    /// <summary>저렴하고 빠른 기본 모델 (옛 deepseek-chat은 폐기됨)</summary>
    public const string DeepSeekDefaultModel = "deepseek-flash";
    public const string GrokEndpoint = "https://api.x.ai/v1/chat/completions";
    /// <summary>번역엔 저비용 모델로 충분 (더 좋은 품질은 grok-4.7)</summary>
    public const string GrokDefaultModel = "grok-4.3";
    /// <summary>Ollama의 OpenAI 호환 주소 (내 PC)</summary>
    public const string OllamaDefaultEndpoint = "http://localhost:11434/v1/chat/completions";
    /// <summary>Ollama가 기본으로 듣는 포트</summary>
    public const int OllamaDefaultPort = 11434;
    public const string OllamaDefaultModel = "gemma4:e4b";
    /// <summary>내 그래픽카드로 도는 모델은 느려서 넉넉히 기다림</summary>
    public static readonly TimeSpan OllamaTimeout = TimeSpan.FromMinutes(10);
    /// <summary>쓸 Ollama 주소를 돌려줌 (비면 기본 주소)</summary>
    internal static string OllamaEndpointInUse(AppSettings s) => Model(s.OllamaEndpoint, OllamaDefaultEndpoint);

    /// <summary>쓸 Ollama 모델 이름 (비면 기본 모델)</summary>
    public static string OllamaModelInUse(AppSettings s) => Model(s.OllamaModel, OllamaDefaultModel);

    /// <summary>설정에 따라 번역기를 만듦 (방식: 로컬·무료·유료). 유료의 키가 없거나 무료에 쓸 LLM이 없으면 Google</summary>
    /// <returns>번역기</returns>
    public static ITranslator Create(AppSettings s) => s.EngineInUse switch
    {
        "DeepL" => new DeepLTranslator(s.DeepLApiKey),
        // DeepSeek은 thinking을 끔 (켜면 추론 토큰이 max_tokens를 먹어 본문이 빔)
        "DeepSeek" or "Grok" => ForPaidLlm(s, s.EngineInUse)!,
        "Ollama" => Ollama(s, noFill: false),
        "Free" => Rotating(s),
        _ => new GoogleTranslator(),
    };

    /// <summary>유료 LLM 번역기 (DeepSeek·Grok)</summary>
    /// <param name="engine">"DeepSeek" | "Grok"</param>
    /// <param name="send">보내는 자리를 바꿔 끼우는 시험용 이음새</param>
    /// <param name="check">true면 연결 확인용 (다시 보내기 전에 안 쉬고 못 준 줄을 Google로 안 메움)</param>
    /// <returns>LLM이 아닌 번역기 이름이면 null</returns>
    internal static LlmTranslator? ForPaidLlm(AppSettings s, string engine, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null, bool check = false) => engine switch
    {
        "DeepSeek" => new LlmTranslator(DeepSeekEndpoint, s.DeepSeekApiKey.Trim(), Model(s.DeepSeekModel, DeepSeekDefaultModel), "DeepSeek", disableThinking: true, timeout: check ? ProbeTimeout : null)
        { SendOverride = send, NoFill = check, Probe = check },
        "Grok" => new LlmTranslator(GrokEndpoint, s.GrokApiKey.Trim(), Model(s.GrokModel, GrokDefaultModel), "Grok", timeout: check ? ProbeTimeout : null)
        { SendOverride = send, NoFill = check, Probe = check },
        _ => null,
    };

    /// <summary>연결 확인 요청의 제한 시간</summary>
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    /// <summary>Ollama 연결 확인의 제한 시간 (모델을 처음 올리는 데 1분 넘게 걸리기도 해서 넉넉히. 설정 창은 그동안 취소를 받음)</summary>
    internal static readonly TimeSpan OllamaProbeTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Ollama 번역기 (키가 없고 느려서 오래 기다림)</summary>
    /// <param name="noFill">true면 못 준 줄을 Google로 안 메움 (돌려쓰기의 메우기용)</param>
    private static LlmTranslator Ollama(AppSettings s, bool noFill) =>
        new(OllamaEndpointInUse(s), "", OllamaModelInUse(s), "Ollama", timeout: OllamaTimeout, local: true) { NoFill = noFill };

    /// <summary>연결 확인용 Ollama 번역기 (요청 한 번으로 가름)</summary>
    /// <param name="send">보내는 자리를 바꿔 끼우는 시험용 이음새</param>
    internal static LlmTranslator OllamaProbe(AppSettings s, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send) =>
        new(OllamaEndpointInUse(s), "", OllamaModelInUse(s), "Ollama", timeout: OllamaProbeTimeout, local: true) { NoFill = true, Probe = true, SendOverride = send };

    /// <summary>무료 서비스 하나의 번역기 (LLM은 못 준 줄을 비워 돌려주는 것, Google은 Google 번역)</summary>
    /// <param name="send">보내는 자리를 바꿔 끼우는 시험용 이음새</param>
    /// <param name="quick">true면 연결 확인용 (제한 시간 30초, 요청 한 번으로 가름)</param>
    internal static ITranslator ForFreeService(FreeLlmService f, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null, bool quick = false)
    {
        var e = FreeLlmCatalog.Find(f.Id);
        if (e is not { IsLlm: true }) return new GoogleTranslator();
        // 무료 방식은 무료 모델로만 보냄: 아니면 보내지 않는 자리로 (사용자 결정)
        if (FreeLlmCatalog.NotFreeNote(f) is { } notFree) return new BlockedTranslator(notFree);
        return new LlmTranslator(e.Endpoint, f.ApiKey.Trim(), FreeLlmCatalog.ModelInUse(f), e.Name, timeout: quick ? ProbeTimeout : null)
        {
            NoFill = true, SendOverride = send, Probe = quick,
            ExtraBody = e.ReasoningEffort.Length > 0 ? new JsonObject { ["reasoning_effort"] = e.ReasoningEffort } : null,
        };
    }

    /// <summary>무료 방식의 돌려쓰기 번역기 (쓸 수 있는 서비스를 목록 차례로, 고르면 Ollama로 메우기)</summary>
    private static RotatingTranslator Rotating(AppSettings s) =>
        new(FreeLlmCatalog.Usable(s).Select(f => new RotatingSlot(f.Id, FreeLlmCatalog.Find(f.Id)!.Name, ForFreeService(f))).ToList(),
            s.FreeFallbackLocal ? Ollama(s, noFill: true) : null);

    /// <summary>설정으로 만들 번역기가 LLM인지 (<see cref="AppSettings.UsesLlmTranslator"/>)</summary>
    public static bool IsLlm(AppSettings s) => s.UsesLlmTranslator;

    /// <summary>만든 번역기가 지시문을 받는 LLM인지 (효과음 표시 부탁·쪽 그림 보내기가 봄)</summary>
    /// <remarks>대사를 ChatGPT로 번역하는 번역기는 감싼 번역기를 따름 (판정이 감싼 번역기만 쓸 때와 같게)</remarks>
    public static bool IsLlm(ITranslator translator) => translator is LlmTranslator or RotatingTranslator || (translator is ChatGptTranslator chat && IsLlm(chat.Inner));

    /// <summary>설정한 모델 이름을 돌려줌 (비면 기본 모델)</summary>
    private static string Model(string configured, string fallback) =>
        string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();

    /// <summary>진행 줄에 보일 엔진 이름을 만듦 (키가 없어 Google로 떨어지면 Google)</summary>
    /// <param name="chatGpt">대사를 ChatGPT로 번역하는 설정일 때 그 이름을 앞에 붙일지 (작업이 더 안 묻게 됐으면 false)</param>
    /// <returns>방식 · 번역기 (로컬·유료는 모델 이름도, 무료는 첫 서비스와 나머지 수). 유료의 키가 없으면 Google 번역</returns>
    public static string EngineLabel(AppSettings s, bool chatGpt = true) => s.TranslateDialogueChatGpt && chatGpt ? "ChatGPT + " + ChosenLabel(s) : ChosenLabel(s);

    /// <summary>설정에서 고른 번역기의 이름</summary>
    private static string ChosenLabel(AppSettings s) => s.EngineInUse switch
    {
        "DeepL" => PaidLabel("DeepL"),
        "DeepSeek" => PaidLabel("DeepSeek " + Model(s.DeepSeekModel, DeepSeekDefaultModel)),
        "Grok" => PaidLabel("Grok " + Model(s.GrokModel, GrokDefaultModel)),
        "Ollama" => LocalLabel(OllamaModelInUse(s)),
        // 무료 방식에서 쓸 수 있는 것이 Google뿐일 때도 방식 이름을 붙임
        _ when s.TranslateMode == "Free" && FreeLlmCatalog.Usable(s) is { Count: > 0 } usable => FreeLabel(usable),
        _ => Loc.T("Google 번역"),
    };

    private static string PaidLabel(string name) => Loc.F($"유료 LLM · {name}");
    private static string LocalLabel(string model) => Loc.F($"로컬 LLM · {model}");

    /// <summary>무료 방식의 이름 (첫 서비스 + 나머지 수)</summary>
    private static string FreeLabel(IReadOnlyList<FreeLlmService> usable)
    {
        var first = Loc.T(FreeLlmCatalog.Find(usable[0].Id)!.Name);
        return usable.Count == 1 ? Loc.F($"무료 LLM · {first}") : Loc.F($"무료 LLM · {first} 외 {usable.Count - 1}곳");
    }
}

/// <summary>설정의 언어 코드가 어느 언어인지 판정하는 곳 (판정은 여기 한 군데서만)</summary>
/// <remarks>코드는 settings.json 값 그대로 옴 (설정 창에는 ja / ko·en뿐이지만 손으로 고치면 무엇이든 옴).
/// 여기서 고른 값은 판정에만 쓰고, 번역기에 보내는 코드는 번역기마다 따로 정함 (Primary 결과를 그대로 보내면 zh-TW가 zh로 바뀜).
/// Google은 세 글자 코드를 조용히 영어로 답해서 그것만 두 글자로 바꿔 보냄 (<see cref="GoogleTranslator.RequestCode"/>)</remarks>
internal static class LangCode
{
    /// <summary>언어 코드를 소문자 두 글자 코드로 정규화함. 지역·문자 꼬리표(- 또는 _ 뒤)를 떼고 ISO 639-2/3 세 글자 코드도 받음</summary>
    /// <param name="code">언어 코드 (예: zh-Hans·zho·jpn·ko-KR)</param>
    /// <returns>"zh"·"ja"·"ko"·"en" 등. 모르는 코드는 꼬리표만 뗀 소문자 그대로</returns>
    internal static string Primary(string? code)
    {
        var c = (code ?? "").Trim().ToLowerInvariant();
        int cut = c.IndexOfAny(Separators);
        if (cut >= 0) c = c[..cut];
        return c switch
        {
            "zho" or "chi" or "cmn" => "zh",   // 중국어(639-2 T·B), 표준 중국어(639-3)
            "jpn" => "ja",
            "kor" => "ko",
            "eng" => "en",
            _ => c,
        };
    }

    private static readonly char[] Separators = ['-', '_'];

    /// <summary>중국어인지 (간체·번체·지역 구분 없음, 문장부호와 글자 집합이 같아서)</summary>
    internal static bool IsChinese(string? code) => Primary(code) == "zh";

    /// <summary>풍선을 오른쪽부터 읽는 원문인지 (일본어·중국어)</summary>
    /// <remarks>중국어는 일본 만화 번역본으로 봄 (사용자 결정)</remarks>
    internal static bool ReadsRightToLeft(string? code) => IsJapanese(code) || IsChinese(code);

    /// <summary>일본어인지</summary>
    internal static bool IsJapanese(string? code) => Primary(code) == "ja";

    /// <summary>원문 언어를 작업마다 가리는 값 (설정의 '자동')</summary>
    internal const string Auto = "auto";

    /// <summary>원문 언어를 작업마다 가리는 값인지</summary>
    internal static bool IsAuto(string? code) => Primary(code) == Auto;
}
