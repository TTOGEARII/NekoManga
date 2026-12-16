using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Engine;

/// <summary>무료 서비스의 모델 목록 다루기 (순수 판정: 답 읽기·번역에 쓸 모델만 거르기·저장한 모델이 없을 때 고르기)</summary>
public static class FreeModels
{
    /// <summary>이름으로 아는 번역에 못 쓰는 모델 (임베딩·재정렬·안전 분류·음성·그림·영상·검색·도구 전용 등)</summary>
    private static readonly Regex NotChat = new(
        @"embed|rerank|guard|safety|moderation|whisper|tts|speech|transcrib|audio|parakeet|(^|[-/._])asr|ocr|image|imagen|nano-banana|veo|video|flux|diffusion|sdxl|dall-e|lyria|" +
        @"retriev|detect|gliner|(^|[-/._])clip|(^|[-/._])aqa|(^|[-/._])live($|[-/._])|(^|[-/._])omni|(^|[-/._])genie|robotics|computer-use|customtools|toolcall|" +
        @"antigravity|deep-research|deci(sion|der)|starcoder|cosmos|(^|[-/._])ising|laguna|(^|[-/._])allam",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>이름으로 보아 번역(대화)에 쓸 수 있는 모델인지</summary>
    internal static bool IsChat(string id) => !string.IsNullOrWhiteSpace(id) && !NotChat.IsMatch(id);

    /// <summary>모델 목록의 답(OpenAI 꼴 {"data":[{"id":…}]})에서 이름을 꺼냄. Gemini의 "models/" 앞머리는 뗌</summary>
    /// <returns>이름들. 꼴이 다른 답이면 빈 목록</returns>
    public static IReadOnlyList<string> ParseIds(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["data"] is not JsonArray data) return [];
            return data.Select(m => (m as JsonObject)?["id"]?.ToString() ?? "")
                .Select(id => id.StartsWith("models/", StringComparison.Ordinal) ? id["models/".Length..] : id)
                .Where(id => id.Length > 0).ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>번역에 쓸 모델만 남겨 이름 차례로 놓음</summary>
    /// <remarks>무료로 쓸 수 있는 모델만 (<see cref="FreeLlmCatalog.IsFreeModel"/>): OpenRouter는 :free, Gemini는 flash·gemma 계열, 모든 서비스에서 대화용 아닌 모델을 뺌</remarks>
    /// <param name="serviceId">서비스 이름표</param>
    public static IReadOnlyList<string> Filter(string serviceId, IEnumerable<string> ids)
    {
        var kept = ids.Where(id => FreeLlmCatalog.IsFreeModel(serviceId, id));
        return kept.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>받은 목록에서 쓸 모델을 고름: 저장한 모델이 있으면 그대로, 없으면 선호 차례 → 계열 낱말 → 첫 항목</summary>
    /// <param name="saved">저장한 모델 이름 (비면 기본 모델을 쓰던 것)</param>
    /// <param name="list">받은 모델 목록 (비면 손대지 않음)</param>
    /// <returns>쓸 모델과, 쓰던 모델에서 바뀌었는지</returns>
    public static (string Model, bool Changed) Pick(FreeLlmEntry entry, string? saved, IReadOnlyList<string> list)
    {
        var was = string.IsNullOrWhiteSpace(saved) ? entry.DefaultModel : saved.Trim();
        if (list.Count == 0) return (was, false);
        string? Listed(string id) => list.FirstOrDefault(m => m.Equals(id, StringComparison.OrdinalIgnoreCase));
        var pick = Listed(was)
            ?? entry.Preferred.Select(Listed).FirstOrDefault(m => m != null)
            ?? entry.Families.Select(word => list.FirstOrDefault(m => m.Contains(word, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(m => m != null)
            ?? list[0];
        return (pick, !pick.Equals(was, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>무료 서비스의 모델 목록을 받는 곳 (시험은 가짜로 바꿔 끼움)</summary>
public interface IModelList
{
    /// <summary>그 서비스에서 번역에 쓸 수 있는 모델 이름을 받음 (거르고 차례를 놓은 것)</summary>
    /// <returns>모델 이름들. 못 받으면 던짐</returns>
    Task<IReadOnlyList<string>> ListAsync(FreeLlmService f, CancellationToken ct);
}

/// <summary>서비스의 GET …/models로 모델 목록을 받음</summary>
public sealed class HttpModelList : IModelList
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    /// <summary>보내는 자리를 바꿔 끼우는 시험용 이음새</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? SendOverride { get; init; }

    public async Task<IReadOnlyList<string>> ListAsync(FreeLlmService f, CancellationToken ct)
    {
        if (FreeLlmCatalog.Find(f.Id) is not { IsLlm: true } e) return [];
        var name = Loc.T(e.Name);
        var key = (f.ApiKey ?? "").Trim();
        // 키가 있어야 목록을 주는 서비스는 키 없이 안 물음
        if (e.ListNeedsKey && key.Length == 0) throw LlmFailure.Tag(new InvalidOperationException(Loc.T("키가 없다냥")), LlmFailKind.Auth);
        using var req = new HttpRequestMessage(HttpMethod.Get, e.ModelsUrl);
        if (key.Length > 0) req.Headers.Add("Authorization", $"Bearer {key}");
        HttpResponseMessage resp;
        try { resp = SendOverride != null ? await SendOverride(req, ct) : await Http.SendAsync(req, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw LlmFailure.Tag(new InvalidOperationException(Loc.F($"{name}의 모델 목록을 받으러 연결하지 못했다냥."), ex), LlmFailKind.Limit);
        }
        using var _ = resp;
        int code = (int)resp.StatusCode;
        if (code is 401 or 403)
            throw LlmFailure.Tag(new InvalidOperationException(Loc.F($"{name}의 모델 목록을 못 받았다냥 (HTTP {code}) — 키를 확인해 줘냥.")), LlmFailKind.Auth);
        if (!resp.IsSuccessStatusCode)
            throw LlmFailure.Tag(new InvalidOperationException(Loc.F($"{name}의 모델 목록을 못 받았다냥 (HTTP {code}).")), LlmFailure.KindOf(code));
        return FreeModels.Filter(f.Id, FreeModels.ParseIds(await resp.Content.ReadAsStringAsync(ct)));
    }
}
