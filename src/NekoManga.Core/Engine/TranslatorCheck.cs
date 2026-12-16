using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Engine;

/// <summary>Ollama에 설치된 모델 이름을 읽는 곳 (시험은 가짜로 바꿔 끼움)</summary>
public interface IOllamaTags
{
    /// <summary>설치된 모델 이름을 읽음</summary>
    /// <param name="chatEndpoint">설정의 Ollama chat 주소</param>
    /// <returns>모델 이름들. 서버에 못 닿으면 던짐</returns>
    Task<IReadOnlyList<string>> ListAsync(string chatEndpoint, CancellationToken ct);
}

/// <summary>Ollama의 GET /api/tags로 설치된 모델을 읽음</summary>
public sealed class OllamaTags : IOllamaTags
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>chat 주소에서 모델 목록 주소를 지음 (…/v1/chat/completions → …/api/tags)</summary>
    /// <returns>http(s) 주소가 아니면 null</returns>
    internal static string? TagsUrl(string chatEndpoint)
    {
        if (!Uri.TryCreate((chatEndpoint ?? "").Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        var path = uri.AbsolutePath.TrimEnd('/');
        foreach (var tail in new[] { "/chat/completions", "/v1" })
            if (path.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) path = path[..^tail.Length];
        return uri.GetLeftPart(UriPartial.Authority) + path + "/api/tags";
    }

    /// <summary>모델 목록의 답에서 이름을 꺼냄 (빈 이름·겹친 이름은 뺌)</summary>
    /// <returns>이름들. 꼴이 다른 답이면 빈 목록</returns>
    internal static IReadOnlyList<string> ParseModels(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["models"] is not JsonArray models) return [];
            return models.Select(m => (m as JsonObject)?["name"]?.ToString() ?? "").Where(n => n.Length > 0).Distinct().ToList();
        }
        catch (JsonException) { return []; }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string chatEndpoint, CancellationToken ct)
    {
        if (TagsUrl(chatEndpoint) is not { } url) throw new InvalidOperationException(Loc.T("Ollama 주소가 http 주소 꼴이 아니다냥."));
        using var resp = await Http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        return ParseModels(await resp.Content.ReadAsStringAsync(ct));
    }
}

/// <summary>설정 창의 [연결 확인]: 로컬(Ollama)과 무료 서비스가 지금 되는지 물어봄</summary>
public static class TranslatorCheck
{
    /// <summary>Ollama 확인 결과</summary>
    /// <param name="Ok">서버에 닿고 고른 모델이 설치돼 있음</param>
    /// <param name="Models">설치된 모델 이름 (콤보에 채움)</param>
    public sealed record LocalResult(bool Ok, string Message, IReadOnlyList<string> Models);

    /// <summary>서비스 하나의 확인 결과</summary>
    /// <param name="Message">까닭을 다 적은 글 (툴팁)</param>
    /// <param name="Short">줄 안에 보일 짧은 글 (연결됨·키 오류 등)</param>
    /// <param name="Seconds">번역 요청에 걸린 초 (안 물었으면 0)</param>
    public sealed record FreeLine(string Id, string Name, bool Ok, string Message, string Short, double Seconds = 0);

    /// <summary>줄 안에 보일 글: ✔·✖ + 짧은 글, 성공이면 걸린 초도</summary>
    public static string RowText(FreeLine line) => !line.Ok ? "✖ " + line.Short
        : line.Seconds > 0 ? "✔ " + Loc.F($"{line.Short} · {line.Seconds:0.0}초") : "✔ " + line.Short;

    /// <summary>실패한 까닭의 짧은 글</summary>
    public static string ShortReason(Exception ex) => ex is TimeoutException ? Loc.T("시간 초과") : LlmFailure.KindOf(ex) switch
    {
        LlmFailKind.ModelMissing => Loc.T("모델 없음"),
        LlmFailKind.NotFree => Loc.T("무료 모델 아님"),
        LlmFailKind.Auth => Loc.T("키 오류"),
        LlmFailKind.Limit or LlmFailKind.Quota => Loc.T("한도·서버"),
        LlmFailKind.Refusal => Loc.T("거절"),
        _ => ex is HttpRequestException or TimeoutException or OperationCanceledException ? Loc.T("연결 실패") : Loc.T("오류"),
    };

    /// <summary>번역기 하나에 짧은 글 하나를 진짜로 번역시켜 봄 (번역할 때와 같은 길, 요청 한 번)</summary>
    private static async Task<FreeLine> AskAsync(string id, string name, ITranslator translator, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var answer = await translator.TranslateAsync(["こんにちは"], "ja", "ko", ct);
            bool ok = answer.Count > 0 && !LlmRefusal.Looks("こんにちは", answer[0]);
            double sec = clock.Elapsed.TotalSeconds;
            return ok ? new(id, name, true, Loc.T("번역 응답을 받았다냥"), Loc.T("번역 응답 확인"), sec) : new(id, name, false, Loc.T("답이 비었다냥 (생각만 하고 끝남) — 다른 모델을 골라 줘냥"), Loc.T("빈 답"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new(id, name, false, ex.Message, ShortReason(ex), clock.Elapsed.TotalSeconds); }
    }

    /// <summary>유료 카드에서 고른 LLM(DeepSeek·Grok)이 되는지 물어봄</summary>
    /// <param name="send">보내는 자리를 바꿔 끼우는 시험용 이음새</param>
    /// <returns>확인 결과. DeepL은 확인 안 함 (null)</returns>
    public static async Task<FreeLine?> PaidAsync(AppSettings s, CancellationToken ct, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null)
    {
        if (TranslatorFactory.ForPaidLlm(s, s.PaidEngine, send, check: true) is not { } llm) return null;
        var key = s.PaidEngine == "Grok" ? s.GrokApiKey : s.DeepSeekApiKey;
        // 키가 없으면 묻지 않음
        if (string.IsNullOrWhiteSpace(key)) return new(s.PaidEngine, s.PaidEngine, false, Loc.T("키가 없다냥"), Loc.T("키 없음"));
        return await AskAsync(s.PaidEngine, s.PaidEngine, llm, ct);
    }

    /// <summary>Ollama 서버에 닿는지, 고른 모델이 설치돼 있는지 보고, 그 모델에 짧은 글 하나를 번역시켜 봄</summary>
    /// <param name="send">보내는 자리를 바꿔 끼우는 시험용 이음새</param>
    public static async Task<LocalResult> LocalAsync(AppSettings s, IOllamaTags tags, CancellationToken ct,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null)
    {
        IReadOnlyList<string> models;
        try { models = await tags.ListAsync(TranslatorFactory.OllamaEndpointInUse(s), ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (InvalidOperationException ex) { return new(false, ex.Message, []); }   // 주소 꼴이 아님
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return new(false, Loc.T("Ollama 서버가 꺼져 있다냥 — Ollama를 실행한 뒤 다시 해 줘냥."), []);
        }
        var model = TranslatorFactory.OllamaModelInUse(s);
        bool installed = models.Any(m => m.Equals(model, StringComparison.OrdinalIgnoreCase) || m.Equals(model + ":latest", StringComparison.OrdinalIgnoreCase));
        if (!installed) return new(false, Loc.F($"Ollama에 {model}이 없다냥 (설치된 모델 {models.Count}개) — 받아 줘냥: ollama pull {model}"), models);
        // 목록에 있어도 못 도는 모델이 있어 진짜로 한 번 물어봄
        var line = await AskAsync("Ollama", "Ollama", TranslatorFactory.OllamaProbe(s, send), ct);
        return line.Ok
            ? new(true, Loc.F($"{model}의 번역 응답 확인 (설치된 모델 {models.Count}개)"), models)
            : new(false, line.Message, models);
    }

    /// <summary>켜 둔 무료 서비스마다 짧은 글 하나를 번역시켜 봄 (하나가 실패해도 나머지를 계속 봄)</summary>
    /// <param name="send">보내는 자리를 바꿔 끼우는 시험용 이음새</param>
    /// <param name="plain">LLM이 아닌 서비스(Google)의 번역기를 바꿔 끼우는 시험용 이음새</param>
    /// <param name="known">서비스마다 이미 받아 둔 모델 목록 (있으면 고른 모델이 그 안에 있는지부터 봄)</param>
    /// <returns>켜 둔 서비스의 결과, 목록 차례</returns>
    public static async Task<IReadOnlyList<FreeLine>> FreeAsync(AppSettings s, CancellationToken ct,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null, Func<FreeLlmService, ITranslator>? plain = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? known = null)
    {
        var lines = new List<FreeLine>();
        foreach (var f in s.FreeServices.Where(f => f.Enabled))
        {
            if (FreeLlmCatalog.Find(f.Id) is not { } e) continue;
            var name = Loc.T(e.Name);
            // 키가 없으면 묻지 않음
            if (e.NeedsKey && string.IsNullOrWhiteSpace(f.ApiKey)) { lines.Add(new(f.Id, name, false, Loc.T("키가 없다냥"), Loc.T("키 없음"))); continue; }
            // 무료가 아닌 모델이면 묻지 않음
            if (FreeLlmCatalog.NotFreeNote(f) is { } notFree) { lines.Add(new(f.Id, name, false, notFree, Loc.T("무료 모델 아님"))); continue; }
            // 받아 둔 목록에 없는 모델이면 묻지 않고 알림
            var model = FreeLlmCatalog.ModelInUse(f);
            if (e.IsLlm && known != null && known.TryGetValue(f.Id, out var listed) && listed.Count > 0 && !listed.Contains(model, StringComparer.OrdinalIgnoreCase))
            {
                lines.Add(new(f.Id, name, false, Loc.F($"{name}의 모델 목록에 {model}이 없다냥 — 설정에서 다시 골라 줘냥."), Loc.T("모델 없음")));
                continue;
            }
            var translator = e.IsLlm ? TranslatorFactory.ForFreeService(f, send, quick: true) : plain?.Invoke(f) ?? new GoogleTranslator();
            lines.Add(await AskAsync(f.Id, name, translator, ct));
        }
        return lines;
    }

    /// <summary>전용 VRAM에 알맞은 로컬 모델 크기 안내 한 줄</summary>
    /// <param name="vramMb">전용 VRAM (MB). 0이면 못 읽은 것</param>
    /// <returns>안내 글. 못 읽었으면 ""</returns>
    public static string VramAdvice(int vramMb)
    {
        if (vramMb <= 0) return "";
        int gb = (int)Math.Round(vramMb / 1024.0);
        string model = TranslatorFactory.OllamaDefaultModel;
        return gb switch
        {
            < 6 => Loc.F($"이 PC의 그래픽카드는 {gb}GB다냥 — 4B 안팎의 작은 모델만 돌고 느릴 수 있다냥"),
            < 11 => Loc.F($"이 PC의 그래픽카드는 {gb}GB다냥 — {model}쯤이 알맞다냥"),
            < 21 => Loc.F($"이 PC의 그래픽카드는 {gb}GB다냥 — 12B급 모델까지 돈다냥"),
            _ => Loc.F($"이 PC의 그래픽카드는 {gb}GB다냥 — 27B급 모델까지 돈다냥"),
        };
    }
}
