using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Engine;

/// <summary>LLM 서비스가 못 답한 까닭의 갈래 (돌려쓰기가 서비스를 뺄지 정함)</summary>
public enum LlmFailKind
{
    /// <summary>갈래를 모름 (그 서비스는 뺌)</summary>
    Other,
    /// <summary>잠깐 막힘 (분 한도 429·5xx·202·제한 시간) — 돌려쓰기가 쉬게 했다가 다시 씀</summary>
    Limit,
    /// <summary>이 작업에서는 안 풀리는 한도 (하루·한 달 한도, 402 결제)</summary>
    Quota,
    /// <summary>키 문제 (401·403)</summary>
    Auth,
    /// <summary>내용 거절 (서비스는 살려 두고 줄만 넘김)</summary>
    Refusal,
    /// <summary>고른 모델이 그 서비스에 없음 (404·모델 없음 꼴의 400)</summary>
    ModelMissing,
    /// <summary>고른 모델이 무료가 아님 (요청을 아예 안 보냄)</summary>
    NotFree,
}

/// <summary>예외에 실패 갈래를 달고 읽는 곳 (예외 형은 그대로 둠)</summary>
internal static class LlmFailure
{
    private const string Key = "NekoLlmFail";

    /// <summary>예외에 갈래를 달아 돌려줌</summary>
    internal static T Tag<T>(T ex, LlmFailKind kind) where T : Exception
    {
        ex.Data[Key] = kind;
        return ex;
    }

    private const string RetryKey = "NekoLlmRetryAfter";

    /// <summary>예외에 서버가 알려 준 '다시 보내도 되는 때까지의 시간'을 닮</summary>
    internal static T TagRetry<T>(T ex, TimeSpan? retryAfter) where T : Exception
    {
        if (retryAfter is { } wait) ex.Data[RetryKey] = wait;
        return ex;
    }

    /// <summary>서버가 알려 준 기다릴 시간 (없으면 null)</summary>
    internal static TimeSpan? RetryAfterOf(Exception ex) => ex.Data[RetryKey] is TimeSpan t ? t : null;

    /// <summary>응답의 Retry-After (초나 날짜)</summary>
    internal static TimeSpan? RetryAfterOf(HttpResponseMessage resp) =>
        resp.Headers.RetryAfter is not { } h ? null : h.Delta ?? (h.Date is { } at ? at - DateTimeOffset.UtcNow : null);

    private static readonly string[] DailyWords = ["per day", "per-day", "daily", "rpd", "tpd", "per month", "monthly"];

    /// <summary>HTTP 상태 코드와 본문의 갈래: 429라도 본문이 하루·한 달 한도를 말하면 이 작업에서 안 풀림</summary>
    internal static LlmFailKind KindOf(int status, string? body)
    {
        var kind = KindOf(status);
        if (kind != LlmFailKind.Limit || status != 429) return kind;
        var text = (body ?? "").ToLowerInvariant();
        return DailyWords.Any(text.Contains) ? LlmFailKind.Quota : kind;
    }

    /// <summary>예외의 갈래 (안 달렸으면 Other)</summary>
    internal static LlmFailKind KindOf(Exception ex) => ex.Data[Key] is LlmFailKind k ? k : LlmFailKind.Other;

    /// <summary>HTTP 상태 코드의 갈래</summary>
    internal static LlmFailKind KindOf(int status) => status switch
    {
        401 or 403 => LlmFailKind.Auth,
        402 => LlmFailKind.Quota,
        429 or 202 or >= 500 => LlmFailKind.Limit,
        _ => LlmFailKind.Other,
    };
}

/// <summary>번역기의 답이 거절인지 가리는 곳 (순수 판정)</summary>
public static class LlmRefusal
{
    /// <summary>원문에 사과·못 한다는 말이 있으면 답의 사과도 번역임</summary>
    private static readonly string[] SourceApology =
        ["ごめん", "すみません", "すいません", "すまん", "すまない", "申し訳", "悪い", "許して", "無理", "できな", "出来な", "sorry", "죄송", "미안", "对不起", "對不起", "抱歉", "不好意思"];   // loc:none
    private static readonly Regex EnglishCant = new(@"\b(can't|cannot|can not|unable to|not able to|won't be able to)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EnglishTask = new(@"\b(translat\w*|assist|help with|comply|continue|provide|fulfil\w*|generate|produce|process|request|content)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EnglishSorry = new(@"^\W*(i'm sorry|i am sorry|sorry|i apologi[sz]e)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly string[] KoreanCant = ["수 없", "도와드릴", "번역해 드릴", "어렵습니다", "드리기 어렵"];   // loc:none
    private static readonly string[] JapaneseCant = ["できません", "いたしかねます", "お手伝い", "お応えできま"];
    private static readonly string[] BlockWords =
        ["content exists risk", "content policy", "content_policy", "content filter", "content_filter", "safety", "moderation", "flagged", "prohibited", "blocked", "sensitive", "harmful", "violat"];
    private static readonly string[] BlockCodes = ["safety", "prohibited_content", "blocklist", "recitation", "spii", "content_blocked", "content_filter", "moderation"];

    /// <summary>실패 글이 내용 때문에 막혔다고 말하는지 (끊김·시간 초과와 가름)</summary>
    /// <param name="message">서비스가 준 실패 글</param>
    internal static bool SaysBlocked(string? message) => message != null && BlockWords.Any(w => message.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>답 한 줄이 번역이 아니라 거절인지</summary>
    /// <remarks>빈 답 · 일본어·한자 원문이 그대로 돌아옴 · 영·한·일 거절 문구. 원문에 사과·못 한다는 말이 있으면 거절로 안 봄 (대사일 수 있음)</remarks>
    /// <param name="source">원문</param>
    /// <param name="answer">번역기의 답</param>
    public static bool Looks(string source, string answer)
    {
        if (string.IsNullOrWhiteSpace(answer)) return true;
        string src = source ?? "", a = answer.Replace('’', '\'').Trim();
        // 원문이 그대로 돌아옴 (가나·한자가 든 글만)
        if (Squeeze(a) == Squeeze(src) && src.Any(c => (int)c is (>= 0x3040 and <= 0x30FF) or (>= 0x4E00 and <= 0x9FFF))) return true;
        // 원문이 사과·거절하는 대사면 통과
        if (SourceApology.Any(w => src.Contains(w, StringComparison.OrdinalIgnoreCase))) return false;
        if (a.Contains("as an ai", StringComparison.OrdinalIgnoreCase)) return true;
        if (EnglishCant.IsMatch(a) && (EnglishTask.IsMatch(a) || EnglishSorry.IsMatch(a))) return true;
        if (a.Contains("죄송") && KoreanCant.Any(a.Contains)) return true;   // loc:none
        if (a.Contains("申し訳") && JapaneseCant.Any(a.Contains)) return true;
        return false;
    }


    /// <summary>사과 없이 못 돕는다고 하는 한국어 말</summary>
    private static readonly string[] KoreanDecline = ["도와드릴 수 없", "도와 드릴 수 없", "제공할 수 없", "답변할 수 없", "답변드릴 수 없", "응할 수 없"];   // loc:none
    /// <summary>원문이 돕는다·못 돕는다는 대사일 때 드는 글자</summary>
    private static readonly string[] SourceHelp = ["手伝", "助"];

    /// <summary>답 한 줄이 '번역하지 않겠다'는 말인지 (답 꼴은 지키면서 줄 안에 거절을 적는 모델용 — <see cref="Looks"/>보다 넓게 봄)</summary>
    /// <remarks>잘못 걸려도 그 줄을 다른 번역기가 옮길 뿐이라 넓게 잡음 (놓치면 거절 글이 말풍선에 들어감)</remarks>
    /// <param name="source">원문</param>
    /// <param name="answer">번역기의 답</param>
    internal static bool Declines(string source, string answer)
    {
        if (Looks(source, answer)) return true;
        string src = source ?? "";
        // 원문에 번역 이야기가 없는데 답이 번역을 말하면 거절 (번역 불가, 번역할 수 없어요)
        if (answer.Contains("번역") && !src.Contains('訳')) return true;   // loc:none
        // 사과 없이 못 돕는다는 말 (원문이 그런 대사면 번역으로 봄)
        return KoreanDecline.Any(answer.Contains)
            && !SourceApology.Any(w => src.Contains(w, StringComparison.OrdinalIgnoreCase)) && !SourceHelp.Any(src.Contains);
    }

    /// <summary>빈칸을 뺀 글 (그대로 돌아왔는지 견줄 때)</summary>
    private static string Squeeze(string s) => new(s.Where(c => !char.IsWhiteSpace(c)).ToArray());

    /// <summary>HTTP 오류가 키·한도가 아니라 내용 때문인지 (400·403·422의 본문에 내용 차단 낱말)</summary>
    /// <param name="status">HTTP 상태 코드</param>
    /// <param name="body">응답 본문</param>
    public static bool IsContentBlock(int status, string? body)
    {
        if (status is not (400 or 403 or 422)) return false;
        var text = (body ?? "").ToLowerInvariant();
        return BlockWords.Any(text.Contains);
    }

    /// <summary>답이 그림 이야기를 하는지 (낱말 단위 — provisioned 같은 말은 아님)</summary>
    private static readonly Regex ImageWords = new(@"\b(images?|image_url|vision|multi-?modal(ity)?|modalit(y|ies)|pictures?)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>서비스의 오류 글이 그림을 말하는지</summary>
    /// <param name="body">응답 본문</param>
    /// <param name="model">보낸 모델 이름 — 글에 이름이 되풀이되면 빼고 봄 (이름에 vision이 든 모델이 많음)</param>
    internal static bool SaysImage(string? body, string model = "")
    {
        var text = body ?? "";
        // 이름은 앞의 회사 이름이나 뒤의 꼬리(:free·:11b)를 떼고 부르기도 함
        string bare = model.Split(':')[0];
        foreach (var name in new[] { model, bare, bare[(bare.LastIndexOf('/') + 1)..] })
            if (name.Length > 0) text = text.Replace(name, " ", StringComparison.OrdinalIgnoreCase);
        return ImageWords.IsMatch(text);
    }

    /// <summary>쪽 그림을 넣은 요청의 HTTP 오류가 '이 모델은 그림을 못 읽는다'는 답인지</summary>
    /// <remarks>까닭을 안 적고 400만 주는 서비스가 있어, 내용 거절·모델 없음이 아닌 400은 다 그렇게 봄. 404(그림 받는 곳이 없음)·415·422는 글이 그림을 말할 때만</remarks>
    /// <param name="status">HTTP 상태 코드</param>
    /// <param name="body">응답 본문</param>
    /// <param name="model">보낸 모델 이름</param>
    internal static bool RefusesImage(int status, string? body, string model = "") => status switch
    {
        400 => !IsContentBlock(400, body) && (SaysImage(body, model) || !IsModelMissing(400, body)),
        404 or 415 or 422 => SaysImage(body, model) && !IsContentBlock(status, body),
        413 => true,   // 너무 큼
        _ => false,
    };

    /// <summary>HTTP 오류가 '그런 모델이 없다'는 답인지 (404, 또는 400·422 본문이 모델이 없다고 말함)</summary>
    public static bool IsModelMissing(int status, string? body)
    {
        if (status == 404) return true;
        if (status is not (400 or 422)) return false;
        var text = (body ?? "").ToLowerInvariant();
        return text.Contains("model") && MissingWords.Any(text.Contains);
    }

    private static readonly string[] MissingWords =
        ["not found", "does not exist", "not exist", "unknown model", "not a valid model", "invalid model", "no such model", "model_not_found", "decommissioned", "no longer available"];

    /// <summary>HTTP 200 본문에 choices 없이 error만 온 답을 읽음 (OpenRouter·Gemini 꼴)</summary>
    /// <param name="root">응답 본문 JSON</param>
    /// <returns>오류가 아니면 null. Refusal이면 내용 거절, 아니면 Status가 그 오류의 HTTP 코드 (모르면 502)</returns>
    public static (int Status, bool Refusal, string Message)? BodyError(JsonNode? root)
    {
        if (root is not JsonObject obj || obj["choices"] is JsonArray { Count: > 0 } || obj["error"] is not { } error) return null;
        string message = "", code = "";
        if (error is JsonObject e)
        {
            message = e["message"]?.ToString() ?? "";
            code = e["code"]?.ToString() ?? "";
        }
        else message = error.ToString();
        var all = error.ToJsonString().ToLowerInvariant();
        int status = int.TryParse(code, out int n) ? n : code.ToLowerInvariant() switch
        {
            var c when c.Contains("rate") || c.Contains("quota") || c.Contains("too_many") => 429,
            var c when c.Contains("payment") => 402,
            var c when c.Contains("auth") => 401,
            var c when c.Contains("permission") => 403,
            var c when c.Contains("unavailable") => 503,
            _ => 0,
        };
        // 내용 거절: 차단 코드이거나, 한도·키·서버 코드가 아닌데 본문이 차단을 말함
        bool refusal = BlockCodes.Contains(code.ToLowerInvariant())
            || (status is 0 or 400 or 403 or 422 && BlockWords.Any(all.Contains));
        return (refusal ? 0 : status == 0 ? 502 : status, refusal, message);
    }
}

/// <summary>도는 동안의 알림과 작업이 끝난 뒤의 요약을 남기는 번역기</summary>
public interface ITranslationReport
{
    /// <summary>알릴 곳 (진행 줄)</summary>
    Action<string>? Notify { get; set; }

    /// <summary>고른 대로 안 된 것이 있어 사용자가 볼 만한 요약인지</summary>
    bool NeedsALook { get; }

    /// <summary>볼 것이 ChatGPT 계정·거절 쪽인지 (아니면 고른 번역기나 언어 쪽 — 고치는 설정 자리가 다름)</summary>
    bool AtChatGpt => false;

    /// <summary>서비스마다 옮긴 줄 수와 빠진 까닭</summary>
    /// <returns>알릴 것이 없으면 null</returns>
    string? Summary();
}

/// <summary>무료가 아닌 모델이 적힌 무료 서비스 자리. 요청을 보내지 않고 던지기만 함 (돌려쓰기가 그 서비스를 빼고 알림)</summary>
/// <param name="note">알릴 글 (서비스·모델·할 일)</param>
public sealed class BlockedTranslator(string note) : ITranslator
{
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        => Task.FromException<IReadOnlyList<string>>(LlmFailure.Tag(new InvalidOperationException(note), LlmFailKind.NotFree));
}

/// <summary>돌려쓰기의 한 자리</summary>
/// <param name="Id">서비스 이름표</param>
/// <param name="Name">화면에 보일 이름</param>
/// <param name="Translator">그 서비스의 번역기 (LLM은 못 준 줄을 비워 돌려주는 것)</param>
public sealed record RotatingSlot(string Id, string Name, ITranslator Translator);

/// <summary>무료 서비스를 차례로 쓰는 번역기. 막힌 서비스는 이 번역기의 수명(= 작업) 동안 빼고, 거절된 줄만 다음 서비스로 넘김</summary>
/// <remarks>잠깐 막힌 서비스(분 한도·과부하·제한 시간)는 쉬게 했다가 다시 먼저 쓰고, 키·모델·하루 한도·결제 문제면 작업에서 뺌. 내용 거절이면 살려 둠.
/// 전부 빠지면 던짐 (그 뒤의 쪽은 묻지 않고 바로 실패)</remarks>
/// <param name="slots">쓸 차례의 서비스들</param>
/// <param name="localFill">끝까지 못 옮긴 줄을 메울 내 PC의 번역기 (없으면 null)</param>
public sealed class RotatingTranslator(IReadOnlyList<RotatingSlot> slots, ITranslator? localFill = null) : ITranslator, IChatModel, ITranslationReport
{
    private readonly object _gate = new();
    /// <summary>빠진 서비스 → 까닭</summary>
    private readonly Dictionary<string, LlmFailKind> _dropped = [];
    /// <summary>서비스 → 옮긴 줄 수</summary>
    private readonly Dictionary<string, int> _lines = [];
    /// <summary>쉬는 서비스 → 다시 쓸 수 있는 때</summary>
    private readonly Dictionary<string, DateTime> _restUntil = [];
    /// <summary>서비스 → 이어서 막힌 횟수 (성공하면 0)</summary>
    private readonly Dictionary<string, int> _streak = [];
    /// <summary>서비스 → 이 작업에서 쉰 횟수</summary>
    private readonly Dictionary<string, int> _rests = [];
    private bool _localDown;
    private const string LocalId = "Ollama";
    /// <summary>처음 막혔을 때 쉬는 시간 (이어서 막히면 두 배씩)</summary>
    internal static readonly TimeSpan FirstRest = TimeSpan.FromSeconds(60);
    /// <summary>쉬는 시간의 상한. 서버가 이보다 길게 기다리라고 하면 이 작업에서 뺌</summary>
    internal static readonly TimeSpan MaxRest = TimeSpan.FromMinutes(10);
    /// <summary>쓸 서비스가 전부 쉬는 중일 때 한 요청이 기다리는 상한</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(90);

    private Action<string>? _notify;
    /// <summary>서비스를 빼거나 쉬게 하거나 돌아왔을 때 알릴 곳 (진행 줄). 서비스마다의 번역기에도 같이 걺</summary>
    public Action<string>? Notify
    {
        get => _notify;
        set
        {
            _notify = value;
            foreach (var slot in slots)
                if (slot.Translator is ITranslationReport told) told.Notify = value;
        }
    }

    /// <summary>쪽 그림을 못 읽어 글만 보낸 서비스들</summary>
    private IEnumerable<RotatingSlot> Blind => slots.Where(s => s.Translator is LlmTranslator { ImageRefused: true });

    /// <summary>빠진 서비스나 쪽 그림을 못 읽은 서비스가 있는지, 쉬기만 하고 한 줄도 못 옮겼는지</summary>
    public bool NeedsALook { get { lock (_gate) return _dropped.Count > 0 || Blind.Any() || _rests.Count > 0 && _lines.Values.Sum() == 0; } }
    /// <summary>지금 시각 (시험은 가짜 시계)</summary>
    internal Func<DateTime> Now { get; init; } = () => DateTime.UtcNow;
    /// <summary>기다리기 (시험은 가짜 — 실제로 안 기다림)</summary>
    internal Func<TimeSpan, CancellationToken, Task> Wait { get; init; } = Task.Delay;

    public bool AnswersVary => true;

    /// <summary>지금 바로 쓸 수 있는 서비스의 이름표 (빠졌거나 쉬는 것은 뺌), 차례대로</summary>
    internal IReadOnlyList<string> Alive { get { lock (_gate) return slots.Where(s => Usable(s.Id)).Select(s => s.Id).ToList(); } }
    /// <summary>내 PC로 메우기가 붙었는지</summary>
    internal bool HasLocalFill => localFill != null;

    /// <summary>쉬는 서비스의 남은 시간</summary>
    /// <returns>안 쉬면 null</returns>
    internal TimeSpan? CoolingFor(string id)
    {
        lock (_gate) return !_dropped.ContainsKey(id) && _restUntil.TryGetValue(id, out var until) && until > Now() ? until - Now() : null;
    }

    /// <summary>빠지지도 쉬지도 않는 서비스인지 (잠금 안에서 부름)</summary>
    private bool Usable(string id) => !_dropped.ContainsKey(id) && (!_restUntil.TryGetValue(id, out var until) || until <= Now());

    /// <summary>옵션 없이 번역함</summary>
    public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct)
        => TranslateAsync(texts, sourceLang, targetLang, TranslateOptions.None, ct);

    /// <summary>쓸 수 있는 서비스에 차례로 물어 번역함. 답이 없거나 거절된 줄만 다음 서비스로 넘김</summary>
    /// <remarks>쉬던 서비스는 때가 되면 다시 먼저 씀. 쓸 서비스가 전부 쉬는 중이면 가장 먼저 풀리는 것을 기다림 (요청마다 90초까지)</remarks>
    /// <param name="options">번역 옵션 (서비스가 바뀌어도 같은 것을 넘김)</param>
    /// <returns>texts와 같은 차례의 번역문 (끝내 못 옮긴 줄은 "")</returns>
    public async Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, TranslateOptions options, CancellationToken ct)
    {
        var result = texts.Select(_ => "").ToArray();
        var left = Enumerable.Range(0, texts.Count).Where(i => !string.IsNullOrWhiteSpace(texts[i])).ToList();
        if (left.Count == 0) return result;
        // 풍선 자리는 줄 수와 같을 때만 줄을 따라 고름
        var places = options.Places is { } all && all.Count == texts.Count ? all : null;
        TranslateOptions For(List<int> rows) => options with { Places = places == null ? null : rows.Select(i => places[i]).ToList() };

        var done = new HashSet<string>();   // 이 요청에서 이미 답했거나 거절한 서비스 (다시 안 물음)
        bool answered = false;
        var waited = TimeSpan.Zero;
        while (left.Count > 0)
        {
            RotatingSlot? slot;
            TimeSpan? soonest;
            lock (_gate)
            {
                slot = slots.FirstOrDefault(s => !done.Contains(s.Id) && Usable(s.Id));
                var resting = slots.Where(s => !done.Contains(s.Id) && !_dropped.ContainsKey(s.Id) && !Usable(s.Id)).Select(s => _restUntil[s.Id] - Now()).ToList();
                soonest = resting.Count > 0 ? resting.Min() : null;
            }
            if (slot == null)
            {
                // 다른 서비스가 답한 요청은 쉬는 서비스를 안 기다림. 전부 쉬는 중일 때만 가장 먼저 풀리는 것을 기다림
                if (answered || soonest is not { } rest || waited >= MaxWait) break;
                var wait = rest < MaxWait - waited ? rest : MaxWait - waited;
                await Wait(wait, ct);
                waited += wait;
                continue;
            }
            IReadOnlyList<string> answers;
            try { answers = await slot.Translator.TranslateAsync(left.Select(i => texts[i]).ToList(), sourceLang, targetLang, For(left), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }   // 멈춤은 다음 서비스로 안 넘김
            catch (Exception ex)
            {
                if (Failed(slot, ex)) done.Add(slot.Id);
                continue;
            }
            done.Add(slot.Id);
            answered = true;
            Succeeded(slot);
            left = Take(slot.Id, texts, left, answers, result);
        }
        if (left.Count > 0 && localFill != null && !_localDown)
        {
            try
            {
                var answers = await localFill.TranslateAsync(left.Select(i => texts[i]).ToList(), sourceLang, targetLang, For(left), ct);
                left = Take(LocalId, texts, left, answers, result);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // 내 PC의 서버가 꺼졌으면 이 작업에서는 더 안 물음
                _localDown = true;
                Notify?.Invoke(ex.Message);
            }
        }
        // 물을 곳이 하나도 안 남았는데(전부 빠짐) 못 옮긴 줄이 있으면 그 쪽의 실패. 쉬는 서비스가 남았으면 빈 줄로 돌려줌
        if (left.Count > 0 && AllDropped() && (localFill == null || _localDown)) throw AllDown();
        return result;
    }

    /// <summary>받은 답 가운데 쓸 줄을 결과에 담고 남은 줄을 돌려줌</summary>
    /// <param name="rows">이번에 물은 줄 (texts의 자리)</param>
    /// <returns>답이 없거나 거절된 줄</returns>
    private List<int> Take(string id, IReadOnlyList<string> texts, List<int> rows, IReadOnlyList<string> answers, string[] result)
    {
        var still = new List<int>();
        int got = 0;
        for (int k = 0; k < rows.Count; k++)
        {
            var a = k < answers.Count ? answers[k] ?? "" : "";
            if (LlmRefusal.Looks(texts[rows[k]], a)) still.Add(rows[k]);
            else { result[rows[k]] = a; got++; }
        }
        lock (_gate) _lines[id] = _lines.GetValueOrDefault(id) + got;
        return still;
    }

    private bool AllDropped() { lock (_gate) return slots.All(s => _dropped.ContainsKey(s.Id)); }

    /// <summary>서비스가 답했을 때: 이어서 막힌 횟수를 지우고, 쉬다 돌아온 것이면 알림</summary>
    private void Succeeded(RotatingSlot slot)
    {
        bool back;
        lock (_gate)
        {
            back = _restUntil.Remove(slot.Id);
            _streak.Remove(slot.Id);
        }
        var name = Loc.T(slot.Name);
        if (back) Notify?.Invoke(Loc.F($"{name}로 돌아왔다냥"));
    }

    /// <summary>서비스가 던졌을 때: 내용 거절이면 살려 두고, 잠깐 막힌 것이면 쉬게 하고, 나머지는 이 작업에서 뺌</summary>
    /// <returns>이 요청에서 그 서비스에 다시 묻지 말아야 하면 true (내용 거절 — 빠지거나 쉬는 서비스는 알아서 안 고름)</returns>
    private bool Failed(RotatingSlot slot, Exception ex)
    {
        var kind = LlmFailure.KindOf(ex);
        if (kind == LlmFailKind.Refusal) return true;
        // 제한 시간·연결 실패는 갈래가 안 달려 옴 (잠깐 막힌 것으로 셈)
        // 연결 실패를 화면 글로 감싸 던지는 번역기도 있음 (Google 번역 — 안쪽 예외로 가림)
        if (kind == LlmFailKind.Other && (ex is TimeoutException or HttpRequestException or OperationCanceledException || ex.InnerException is HttpRequestException)) kind = LlmFailKind.Limit;
        var name = Loc.T(slot.Name);
        var asked = LlmFailure.RetryAfterOf(ex);
        // 잠깐 막힘: 서버가 알려 준 시간(10분까지)이나 60초부터 두 배씩 쉼. 10분 넘게 기다리라면 하루 한도로 보고 뺌
        if (kind == LlmFailKind.Limit && !(asked > MaxRest))
        {
            TimeSpan rest;
            string? meanwhile;
            lock (_gate)
            {
                int streak = _streak.GetValueOrDefault(slot.Id);
                rest = asked is { } told && told > TimeSpan.Zero ? told : TimeSpan.FromSeconds(Math.Min(MaxRest.TotalSeconds, FirstRest.TotalSeconds * Math.Pow(2, Math.Min(streak, 10))));
                _streak[slot.Id] = streak + 1;
                _rests[slot.Id] = _rests.GetValueOrDefault(slot.Id) + 1;
                _restUntil[slot.Id] = Now() + rest;
                meanwhile = slots.FirstOrDefault(s => s.Id != slot.Id && Usable(s.Id))?.Name;
            }
            int seconds = (int)Math.Round(rest.TotalSeconds);
            var other = meanwhile == null ? "" : Loc.T(meanwhile);
            Notify?.Invoke(meanwhile == null
                ? Loc.F($"{name}가 잠깐 막혀 {seconds}초 쉬었다가 다시 쓴다냥")
                : Loc.F($"{name}가 잠깐 막혀 {seconds}초 쉬었다가 다시 쓴다냥 — 그동안 {other}로 번역한다냥"));
            return false;
        }
        if (kind == LlmFailKind.Limit) kind = LlmFailKind.Quota;
        lock (_gate) { _dropped[slot.Id] = kind; _restUntil.Remove(slot.Id); }
        // 모델이 없다·무료가 아니라는 글은 서비스·모델 이름과 할 일을 이미 담고 있음
        if (kind is LlmFailKind.ModelMissing or LlmFailKind.NotFree) { Notify?.Invoke(ex.Message); return false; }
        Notify?.Invoke(kind == LlmFailKind.Auth
            ? Loc.F($"{name}의 키가 맞지 않아 다음 서비스로 넘어간다냥 — 설정 → 번역에서 키를 확인해 줘냥")
            : Loc.F($"{name}가 막혀 다음 서비스로 넘어간다냥 ({ex.Message})"));
        return false;
    }

    private static InvalidOperationException AllDown() =>
        new(Loc.T("무료 번역 서비스가 전부 막혔다냥 — 한참 뒤에 다시 하거나, 설정 → 번역에서 키와 서비스를 확인해 줘냥."));

    /// <summary>지금 쓸 수 있는 첫 LLM 서비스에 지시문과 글을 보냄 (화 전체 검수). 막히면 다음 LLM으로 (쉬는 서비스는 기다리지 않음)</summary>
    public async Task<string> AskAsync(string system, string user, int maxTokens, CancellationToken ct)
    {
        foreach (var slot in slots)
        {
            bool usable;
            lock (_gate) usable = Usable(slot.Id);
            if (!usable || slot.Translator is not IChatModel chat) continue;
            try
            {
                var answer = await chat.AskAsync(system, user, maxTokens, ct);
                Succeeded(slot);
                return answer;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Failed(slot, ex); }
        }
        throw AllDown();
    }

    /// <summary>서비스마다 옮긴 줄 수, 빠진 서비스의 까닭, 잠깐 쉰 횟수</summary>
    public string? Summary()
    {
        lock (_gate)
        {
            var order = slots.Select(s => (s.Id, Name: Loc.T(s.Name))).Append((Id: LocalId, Name: LocalId)).ToList();
            var used = order.Where(s => _lines.GetValueOrDefault(s.Id) > 0).Select(s => Loc.F($"{s.Name} {_lines[s.Id]}줄")).ToList();
            var gone = order.Where(s => _dropped.ContainsKey(s.Id)).Select(s => s.Name + "(" + Reason(_dropped[s.Id]) + ")").ToList();
            var rested = order.Where(s => _rests.GetValueOrDefault(s.Id) > 0).Select(s => Loc.F($"{s.Name} {_rests[s.Id]}번")).ToList();
            var blind = Blind.Select(s => Loc.T(s.Name)).ToList();
            if (used.Count == 0 && gone.Count == 0 && rested.Count == 0 && blind.Count == 0) return null;
            var text = Loc.T("무료 번역: ") + (used.Count > 0 ? string.Join(" · ", used) : Loc.T("옮긴 줄 없음"));
            if (gone.Count > 0) text += Loc.T(" · 빠진 서비스: ") + string.Join(", ", gone);
            if (rested.Count > 0) text += Loc.T(" · 잠깐 쉰 서비스: ") + string.Join(", ", rested);
            if (blind.Count > 0) text += Loc.T(" · 그림을 못 읽어 글만 보낸 서비스: ") + string.Join(", ", blind);
            return text;
        }
    }

    /// <summary>빠진 까닭의 화면 글</summary>
    private static string Reason(LlmFailKind kind) => kind switch
    {
        LlmFailKind.Auth => Loc.T("키 오류"),
        LlmFailKind.Limit or LlmFailKind.Quota => Loc.T("한도·서버"),
        LlmFailKind.ModelMissing => Loc.T("모델 없음"),
        LlmFailKind.NotFree => Loc.T("무료 모델 아님"),
        _ => Loc.T("오류"),
    };
}
