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
            throw new InvalidOperationException(Loc.F($"DeepL 오류 (HTTP {(int)resp.StatusCode}) — 설정의 API 키를 확인해 줘냥."));
        var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));
        return (root?["translations"] as JsonArray)?
            .Select(t => t?["text"]?.GetValue<string>() ?? "").ToList() ?? new List<string>();
    }
}

/// <summary>지시문과 글을 보내면 글로 답하는 모델 (OpenAI 호환 chat). 번역 말고 화 전체 검수(<see cref="Pipeline.ChapterReview"/>) 같은 일에 씀</summary>
/// <remarks><see cref="LlmTranslator"/>(DeepSeek·Grok)만 구현함. Google·DeepL을 고르면 이 일을 못 한다고 화면이 알림. 못 답하면 던짐 (반쯤 받은 답은 안 돌려줌)</remarks>
public interface IChatModel
{
    /// <summary>지시문과 글을 보내 답의 본문을 받음</summary>
    /// <param name="system">시스템 지시문</param>
    /// <param name="user">사용자 글</param>
    /// <param name="maxTokens">답의 토큰 상한</param>
    /// <returns>답의 본문</returns>
    Task<string> AskAsync(string system, string user, int maxTokens, CancellationToken ct);
}

/// <summary>OpenAI 호환 chat API를 쓰는 LLM 번역기 (DeepSeek·Grok 등). 한 쪽의 풍선을 번호로 묶어 한 번에 번역하고 번호로 되돌림</summary>
/// <remarks>추론 모델은 추론 토큰도 max_tokens에 들어가서 상한이 작으면 추론만 하다 끊겨(finish_reason=length) 본문이 빔 → 원문이 그대로 들어감.
/// 대책: ① DeepSeek은 thinking을 끔 ② 상한을 넉넉히 ③ 그래도 비면 상한을 키워 한 번 더 ④ 끝내 못 받은 줄은 Google로 메움</remarks>
/// <param name="engineName">화면에 보일 엔진 이름</param>
/// <param name="disableThinking">true면 thinking을 끄는 파라미터를 같이 보냄</param>
public class LlmTranslator(string endpoint, string apiKey, string model, string engineName, bool disableThinking = false) : ITranslator, IChatModel
{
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
        var sys = BuildSystemPrompt(srcName, tgtName, options);

        // 본문은 수백 토큰이지만 추론 모델은 추론 토큰도 쓰므로 넉넉히 잡고, 모자라면 키워서 한 번 더
        int maxTokens = Math.Clamp(1024 + nonEmpty.Count * 200, 2048, 8192);
        bool thinkingOff = disableThinking;
        string[] parsed = new string[nonEmpty.Count];
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var body = BuildRequestBody(model, sys, numbered, maxTokens, thinkingOff, options.PageImage);

            HttpResponseMessage resp;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                req.Headers.Add("Authorization", $"Bearer {apiKey}");
                req.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
                resp = await Http.SendAsync(req, ct);
            }
            catch (HttpRequestException) when (attempt == 0)
            {
                // 일시적 네트워크 오류면 잠깐 쉬고 한 번 더
                await Task.Delay(2000, ct);
                continue;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // HttpClient 타임아웃은 취소 예외로 와서 사용자 취소와 구분이 안 됨 (그대로 던지면 러너가 '멈춤'으로 보고 작업 전체가 조용히 끝남)
                // 한 번 더 보내고, 또 넘기면 이 쪽은 Google로 메움
                if (attempt == 0) continue;
                break;
            }
            using var _ = resp;
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                // thinking 파라미터를 모르는 모델이면 그것 없이 한 번 더
                if (thinkingOff && (int)resp.StatusCode == 400) { thinkingOff = false; continue; }
                // 그림을 못 받는 모델임. 그림 없이 몰래 다시 보내지 않음 (고른 대로 안 된 걸 사용자가 알아야 함)
                if (options.PageImage != null && (int)resp.StatusCode == 400)
                    throw new InvalidOperationException(Loc.F($"{engineName}가 쪽 그림을 받지 못했다냥 (HTTP 400) — 그림을 읽는 모델이 아니면 설정 → 번역 지침에서 '쪽 그림도 같이 보낸다'를 꺼 줘냥."));
                throw new InvalidOperationException(Loc.F($"{engineName} 오류 (HTTP {(int)resp.StatusCode}) — 설정의 API 키를 확인해 줘냥."));
            }

            var choice = JsonNode.Parse(text)?["choices"]?[0];
            var content = choice?["message"]?["content"]?.GetValue<string>() ?? "";
            var finish = choice?["finish_reason"]?.GetValue<string>() ?? "";
            parsed = ParseNumbered(content, nonEmpty.Count);
            // NEKO_TRANSLATE_DBG=<파일>이면 보낸 지시문·글과 받은 답을 그대로 적음 (프롬프트 고칠 때 확인용)
            if (Environment.GetEnvironmentVariable("NEKO_TRANSLATE_DBG") is { Length: > 0 } dbg)
                try { File.AppendAllText(dbg, $"=== {engineName} {model} (attempt {attempt}, finish {finish})\n--- system\n{sys}\n--- user\n{numbered}\n--- answer\n{content}\n\n"); } catch { }   // loc:none
            int got = parsed.Count(p => !string.IsNullOrWhiteSpace(p));
            if (got == nonEmpty.Count) break;
            // 추론만 하다 끊겼으면 상한을 키워 한 번 더 (최대 32k, 모델이 거부하면 400 → 예외)
            if (finish == "length" && maxTokens < 32768) { maxTokens = Math.Min(32768, maxTokens * 4); continue; }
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
        if (missing.Count > 0)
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
        bool thinkingOff = disableThinking, resent = false, grown = false;
        while (true)
        {
            var body = BuildRequestBody(model, system, user, maxTokens, thinkingOff, null);
            HttpResponseMessage resp;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                req.Headers.Add("Authorization", $"Bearer {apiKey}");
                req.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
                resp = SendOverride != null ? await SendOverride(req, ct) : await LongHttp.SendAsync(req, ct);
            }
            catch (HttpRequestException) when (!resent)   // 네트워크 오류는 한 번만 다시 보냄
            {
                resent = true;
                await Task.Delay(ResendWait, ct);
                continue;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)   // HttpClient 제한 시간 (사용자 취소 아님)
            {
                throw new TimeoutException(Loc.F($"{engineName}의 답이 너무 늦다냥 — 잠시 뒤에 다시 해 줘냥."));
            }
            using var _ = resp;
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                if (thinkingOff && (int)resp.StatusCode == 400) { thinkingOff = false; continue; }   // thinking을 모르는 모델이면 끄고 다시
                throw new InvalidOperationException(Loc.F($"{engineName} 오류 (HTTP {(int)resp.StatusCode}) — 설정의 API 키를 확인해 줘냥."));
            }
            var choice = JsonNode.Parse(text)?["choices"]?[0];
            var content = choice?["message"]?["content"]?.GetValue<string>() ?? "";
            var finish = choice?["finish_reason"]?.GetValue<string>() ?? "";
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
    /// <summary>답 앞의 효과음 표시 (&lt;SFX&gt;, 괄호 모양·대소문자는 안 가림)</summary>
    private static readonly Regex SfxMark = new(@"^\s*[<＜\[［(（【]\s*SFX\s*[>＞\]］)）】]\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>소리 글씨 줄에 표시를 붙이라는 지시 (목소리는 안 붙임 — 신음·비명은 대사처럼 번역)</summary>
    private const string SfxMarkRule = "- A line may be a sound effect: an onomatopoeia or mimetic word for a sound, an impact or a motion, drawn on the artwork rather than said by anyone. " +
        "It is usually a short katakana word such as ドン, バタン, ドキ, ドキドキ, ザッ, バッ, ギッ, グググ, ゴゴゴ, or even a single fragment of one such as バ or タ. " +
        "Start such a line with <SFX> and then give its translation as usual: [n] <SFX> translation. Speech, thoughts, narration and every voice — moans, gasps, screams, laughter, panting " +
        "(such as あっ, はぁ, んっ, キャッ) — are never <SFX>, and neither is any line with a sentence in it.\n";

    /// <summary>답 앞의 효과음 표시를 뗌 (뒤에 따라 적은 풍선 자리 꼬리표도)</summary>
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
        // 중국어 원문이면 일본어에만 맞는 대목(가나·장음·っ, 일본어 감탄사 보기)을 중국어의 것으로 바꿈. 다른 원문의 글은 그대로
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
        // 중국어 원문의 보기 (흔한 감탄사 몇 개만)
        ("Korean", true) => " For example: 欸 → 어?, 哇 → 우와, 啊啊 → 아아, 哈啊 → 하아, 嗯 → 응 or 읏.",   // loc:none
        ("English", true) => " For example: 欸 → Huh?, 哇 → Whoa!, 哈啊 → Hah..., 嗯 → Mm or Nngh.",
        _ => "",
    };

    /// <summary>원문이 중국어일 때 더하는 지시 한 줄: 일본 만화의 중국어판이라는 것과, 이름 뒤 꼬리표(酱·桑·君…)가 일본어 경칭이라는 것</summary>
    /// <remarks>번역과 화 전체 검수가 같은 글을 씀 (다른 기준이면 서로 되돌림). 다른 원문 언어는 빈 글.
    /// 이름을 일본어 읽기로 적으라고는 시키지 않음: 읽기를 모르는 이름에 없는 이름을 지어내서 (모델이 아는 이름은 시키지 않아도 일본어 읽기로 옮김)</remarks>
    /// <returns>지시 한 줄 (끝에 줄바꿈), 중국어 원문이 아니면 ""</returns>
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

    /// <summary>설정에 따라 번역기를 만듦. 고른 번역기의 키가 없으면 Google</summary>
    /// <returns>번역기</returns>
    public static ITranslator Create(AppSettings s) => s.TranslateEngine switch
    {
        "DeepL" when !string.IsNullOrWhiteSpace(s.DeepLApiKey) => new DeepLTranslator(s.DeepLApiKey),
        // DeepSeek은 thinking을 끔 (켜면 추론 토큰이 max_tokens를 먹어 본문이 빔)
        "DeepSeek" when !string.IsNullOrWhiteSpace(s.DeepSeekApiKey) =>
            new LlmTranslator(DeepSeekEndpoint, s.DeepSeekApiKey,
                Model(s.DeepSeekModel, DeepSeekDefaultModel), "DeepSeek", disableThinking: true),
        "Grok" when !string.IsNullOrWhiteSpace(s.GrokApiKey) =>
            new LlmTranslator(GrokEndpoint, s.GrokApiKey,
                Model(s.GrokModel, GrokDefaultModel), "Grok"),
        _ => new GoogleTranslator(),
    };

    /// <summary>설정으로 만들 번역기가 LLM인지 (지시문을 받아 효과음을 표시할 수 있음)</summary>
    /// <returns>DeepSeek·Grok에 키가 있으면 true (<see cref="Create"/>와 같은 갈래)</returns>
    public static bool IsLlm(AppSettings s) => s.TranslateEngine switch
    {
        "DeepSeek" => !string.IsNullOrWhiteSpace(s.DeepSeekApiKey),
        "Grok" => !string.IsNullOrWhiteSpace(s.GrokApiKey),
        _ => false,
    };

    /// <summary>설정한 모델 이름을 돌려줌 (비면 기본 모델)</summary>
    private static string Model(string configured, string fallback) =>
        string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();

    /// <summary>진행 줄에 보일 엔진 이름을 만듦 (키가 없어 Google로 떨어지면 Google)</summary>
    /// <returns>엔진 이름 (DeepSeek·Grok은 모델 이름도 붙음)</returns>
    public static string EngineLabel(AppSettings s) => s.TranslateEngine switch
    {
        "DeepL" when !string.IsNullOrWhiteSpace(s.DeepLApiKey) => "DeepL",
        "DeepSeek" when !string.IsNullOrWhiteSpace(s.DeepSeekApiKey) => "DeepSeek " + Model(s.DeepSeekModel, DeepSeekDefaultModel),
        "Grok" when !string.IsNullOrWhiteSpace(s.GrokApiKey) => "Grok " + Model(s.GrokModel, GrokDefaultModel),
        _ => "Google",
    };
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

    /// <summary>쪽의 풍선을 오른쪽에서 왼쪽으로 읽는 원문인지 (일본어, 그리고 중국어)</summary>
    /// <remarks>중국어도 오른쪽부터인 것은 받는 원고가 일본 만화의 중국어 번역본이라서 (사용자 결정). 중국 만화·웹툰이면 번역 문맥의 차례가 어긋남</remarks>
    internal static bool ReadsRightToLeft(string? code) => IsJapanese(code) || IsChinese(code);

    /// <summary>일본어인지</summary>
    internal static bool IsJapanese(string? code) => Primary(code) == "ja";
}
