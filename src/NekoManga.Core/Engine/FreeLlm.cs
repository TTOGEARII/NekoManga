namespace NekoManga.Core.Engine;

/// <summary>무료 번역 목록의 한 줄 (설정에 저장됨). 차례가 곧 쓰는 차례</summary>
public sealed record FreeLlmService
{
    /// <summary>서비스 이름표 (<see cref="FreeLlmCatalog"/>의 Id)</summary>
    public string Id { get; set; } = "";
    public bool Enabled { get; set; }
    public string ApiKey { get; set; } = "";
    /// <summary>모델 이름. 비우면 그 서비스의 기본 모델</summary>
    public string Model { get; set; } = "";
}

/// <summary>무료 서비스 목록. 내용이 같으면 같은 값으로 봄 (설정끼리 견줄 때)</summary>
public sealed class FreeServiceList : List<FreeLlmService>
{
    public FreeServiceList() { }
    public FreeServiceList(IEnumerable<FreeLlmService> items) : base(items) { }

    /// <summary>항목까지 새로 만든 복사본</summary>
    public FreeServiceList Clone() => new(this.Select(f => f with { }));

    public override bool Equals(object? obj) => obj is FreeServiceList other && this.SequenceEqual(other);
    public override int GetHashCode() => this.Aggregate(Count, (h, f) => HashCode.Combine(h, f));
}

/// <summary>무료 서비스 하나의 고정 정보</summary>
/// <param name="Name">화면에 보일 이름 (보여 줄 때 Loc.T)</param>
/// <param name="Endpoint">OpenAI 호환 chat 주소 (LLM이 아니면 "")</param>
/// <param name="Preferred">먼저 고를 모델들 (앞의 것이 기본 모델). 목록을 받으면 그 안에 있는 첫 것을 씀</param>
/// <param name="KeyUrl">키 받는 쪽 주소 (키가 없으면 "")</param>
/// <param name="Hint">안내 한 줄 (보여 줄 때 Loc.T)</param>
/// <param name="ReasoningEffort">추론을 줄이려고 같이 보내는 reasoning_effort 값 (""면 안 보냄)</param>
public sealed record FreeLlmEntry(string Id, string Name, string Endpoint, string[] Preferred, string KeyUrl, bool NeedsKey, string Hint, string ReasoningEffort = "")
{
    /// <summary>LLM 서비스인지 (Google 번역은 아님)</summary>
    public bool IsLlm => Endpoint.Length > 0;
    /// <summary>모델 목록을 받기 전에 쓰는 기본 모델 (첫 선호)</summary>
    public string DefaultModel => Preferred.Length > 0 ? Preferred[0] : "";
    /// <summary>선호 모델이 목록에 하나도 없을 때 이름에 이 낱말이 든 첫 모델을 고름 (앞의 낱말부터)</summary>
    public string[] Families { get; init; } = [];
    /// <summary>모델 목록을 받는 데 키가 있어야 하는지</summary>
    public bool ListNeedsKey { get; init; } = true;
    /// <summary>줄 아래에 더 보일 주의 한 줄 (보여 줄 때 Loc.T, 없으면 "")</summary>
    public string Warning { get; init; } = "";
    /// <summary>모델 목록 주소 (chat 주소 곁의 /models). LLM이 아니면 ""</summary>
    public string ModelsUrl => IsLlm ? Endpoint[..^"/chat/completions".Length] + "/models" : "";
}

/// <summary>무료 번역 서비스 목록과 키 받는 곳 (주소는 여기 적힌 것만 엶)</summary>
public static class FreeLlmCatalog
{
    public const string GoogleId = "Google";

    /// <summary>기본 차례의 서비스들 — 빠르고 잘 되는 것부터 (Groq·NVIDIA 1초 안쪽, Gemini lite 2초, OpenRouter 4초쯤) (Google은 LLM이 아니고 맨 끝). 무료로 쓸 수 있는 것만 둠 (Cerebras는 카드·체험뿐이라 뺌 — 사용자 결정)</summary>
    public static IReadOnlyList<FreeLlmEntry> All { get; } =
    [
        new("Groq", "Groq", "https://api.groq.com/openai/v1/chat/completions",
            ["qwen/qwen3.8-27b", "openai/gpt-oss-120b", "openai/gpt-oss-20b"],
            "https://console.groq.com/keys", true, Loc.Key("카드 없이 쓰는 무료 등급이다냥 (분·하루 한도)"), "none") { Families = ["qwen", "gpt-oss", "llama"] },
        new("Nvidia", "NVIDIA", "https://integrate.api.nvidia.com/v1/chat/completions",
            ["qwen/qwen4-35b-a3b", "nvidia/riva-translate-4b-instruct-v2", "z-ai/glm-5.3-flash", "moonshotai/kimi-k3.1-pro"],   // 실제로 불러 본 차례 (gemma-3은 목록에 있어도 404)
            "https://build.nvidia.com", true, Loc.Key("개발·시험용 무료 접근이다냥 (속도 제한)")) { Families = ["qwen", "glm", "llama"], ListNeedsKey = false },
        new("Gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
            ["gemini-flash-lite-latest", "gemini-3.5-flash-lite", "gemini-3.1-flash-lite", "gemini-3.8-flash"],   // lite가 빠름 (보통 flash는 한 줄에 30초~1분)
            "https://aistudio.google.com/apikey", true, Loc.Key("무료 등급의 글은 학습에 쓰일 수 있고, 성인 대사는 막힐 수 있다냥"))
        { Families = ["flash-lite", "flash"], Warning = Loc.Key("무료 등급 키만 넣어 줘냥 — 결제를 켠 프로젝트의 키는 요금이 나올 수 있다냥") },
        new("OpenRouter", "OpenRouter", "https://openrouter.ai/api/v1/chat/completions",
            ["nvidia/nemotron-3-ultra-550b-a55b:free", "google/gemma-4-31b-it:free", "nvidia/nemotron-3.5-super-vl:free", "z-ai/glm-5.3:free"],
            "https://openrouter.ai/settings/keys", true, Loc.Key("무료 모델(:free)은 하루 50건쯤이다냥")) { Families = ["nemotron", "gemma", "qwen"], ListNeedsKey = false },
        new(GoogleId, Loc.Key("Google 번역"), "", [], "", false, Loc.Key("키 없이 바로 된다냥 (AI 번역은 아니다냥)")),
    ];

    /// <summary>유료 번역기의 키 만드는 쪽·Ollama 받는 곳 (Grok은 키 쪽이 팀마다 달라 콘솔 첫 쪽)</summary>
    private static readonly Dictionary<string, string> OtherUrls = new()
    {
        ["DeepSeek"] = "https://platform.deepseek.com/api_keys",
        ["Grok"] = "https://console.x.ai/",
        ["DeepL"] = "https://www.deepl.com/your-account/keys",
        ["Ollama"] = "https://ollama.com/download",
    };

    /// <summary>이름표로 서비스를 찾음</summary>
    /// <returns>없으면 null</returns>
    public static FreeLlmEntry? Find(string? id) => All.FirstOrDefault(e => e.Id == id);

    /// <summary>키 받는 쪽(또는 받는 곳) 주소</summary>
    /// <param name="id">무료 서비스·유료 번역기·"Ollama"</param>
    /// <returns>모르는 이름이면 ""</returns>
    public static string KeyUrl(string id) => Find(id)?.KeyUrl ?? OtherUrls.GetValueOrDefault(id, "");

    /// <summary>브라우저로 열어도 되는 주소인지 (https이고 목록에 적힌 것만)</summary>
    public static bool CanOpen(string? url) =>
        !string.IsNullOrEmpty(url) && url.StartsWith("https://", StringComparison.Ordinal)
        && (All.Any(e => e.KeyUrl == url) || OtherUrls.ContainsValue(url));

    /// <summary>새 설치의 목록 (전부 들어 있고 Google만 켬)</summary>
    public static FreeServiceList Defaults() => new(All.Select(e => new FreeLlmService { Id = e.Id, Enabled = e.Id == GoogleId }));

    /// <summary>읽은 목록을 손봄: 모르는 서비스·겹친 항목을 빼고 null 글을 비우고 빠진 서비스를 끈 채 뒤에 채움</summary>
    /// <param name="list">읽은 목록 (null이면 기본 목록)</param>
    public static FreeServiceList Normalize(FreeServiceList? list)
    {
        if (list == null) return Defaults();
        var seen = new HashSet<string>();
        var kept = new FreeServiceList();
        foreach (var f in list)
        {
            if (f == null || Find(f.Id) == null || !seen.Add(f.Id)) continue;
            f.ApiKey ??= ""; f.Model ??= "";
            kept.Add(f);
        }
        foreach (var e in All)
            if (seen.Add(e.Id)) kept.Add(new FreeLlmService { Id = e.Id });
        return kept;
    }

    /// <summary>지금 쓸 수 있는 서비스 (켜짐 + 키가 필요하면 키 있음), 목록 차례</summary>
    public static IReadOnlyList<FreeLlmService> Usable(AppSettings s) =>
        s.FreeServices.Where(f => f.Enabled && Find(f.Id) is { } e && (!e.NeedsKey || !string.IsNullOrWhiteSpace(f.ApiKey))).ToList();

    /// <summary>키 칸을 고친 것을 줄에 담음. 빈 칸에 처음 키가 들어오면 그 서비스를 켬 (그 뒤로는 체크를 안 건드림)</summary>
    /// <param name="key">칸의 글 (앞뒤 공백은 뗌)</param>
    /// <returns>이번에 켰으면 true</returns>
    public static bool KeyEdited(FreeLlmService f, string? key)
    {
        bool had = !string.IsNullOrWhiteSpace(f.ApiKey);
        f.ApiKey = (key ?? "").Trim();
        if (had || f.ApiKey.Length == 0 || f.Enabled) return false;
        f.Enabled = true;
        return true;
    }

    /// <summary>켜 뒀지만 키가 없어 건너뛰는 줄인지</summary>
    public static bool SkippedForKey(FreeLlmService f) =>
        f.Enabled && Find(f.Id) is { NeedsKey: true } && string.IsNullOrWhiteSpace(f.ApiKey);

    /// <summary>줄을 빠른 차례로 놓음: 확인에 성공한 켜 둔 줄(빠른 것부터) → 켜 뒀지만 실패했거나 안 잰 줄 → 꺼 둔 줄 → Google 번역(늘 맨 끝)</summary>
    /// <remarks>같은 묶음 안에서는(시간이 같을 때도) 지금 차례를 지킴. 넘긴 목록은 안 바꿈</remarks>
    /// <param name="checks">서비스마다의 확인 결과 (성공 여부·걸린 초)</param>
    /// <returns>새 차례의 줄들 (같은 줄 객체)</returns>
    public static IReadOnlyList<FreeLlmService> SortBySpeed(IReadOnlyList<FreeLlmService> list, IReadOnlyDictionary<string, (bool Ok, double Seconds)> checks)
    {
        int Group(FreeLlmService f) => f.Id == GoogleId ? 3 : !f.Enabled ? 2 : checks.TryGetValue(f.Id, out var c) && c.Ok ? 0 : 1;
        double Speed(FreeLlmService f) => Group(f) == 0 ? checks[f.Id].Seconds : 0;
        // OrderBy는 안정 정렬이라 같은 값은 지금 차례대로
        return list.OrderBy(Group).ThenBy(Speed).ToList();
    }

    /// <summary>빠른 차례를 정하기 전에 먼저 재야 하는 줄 (켜 둔 LLM 줄에 키가 있는데 확인 결과가 없음)</summary>
    public static IReadOnlyList<FreeLlmService> Untimed(IReadOnlyList<FreeLlmService> list, IReadOnlyDictionary<string, (bool Ok, double Seconds)> checks) =>
        list.Where(f => f.Enabled && Find(f.Id) is { IsLlm: true } && !string.IsNullOrWhiteSpace(f.ApiKey) && !checks.ContainsKey(f.Id)).ToList();

    /// <summary>그 서비스에서 요금 없이 쓸 수 있는 모델인지 (무료 방식은 이런 모델로만 보냄 — 사용자 결정)</summary>
    /// <remarks>OpenRouter는 :free로 끝나는 것만, Gemini는 무료 등급이 있는 flash 계열만, Groq·NVIDIA는 번역에 쓸 수 있는 모델이면 됨. 모르는 서비스는 아님</remarks>
    public static bool IsFreeModel(string serviceId, string? modelId)
    {
        if (serviceId == GoogleId) return true;   // 모델이 없음
        var id = (modelId ?? "").Trim();
        if (id.StartsWith("models/", StringComparison.Ordinal)) id = id["models/".Length..];
        if (id.Length == 0 || !FreeModels.IsChat(id)) return false;
        return serviceId switch
        {
            "OpenRouter" => id.EndsWith(":free", StringComparison.Ordinal) && !id.StartsWith('~'),
            // gemma는 생각을 답에 섞어 보내고 2.5는 새 사용자에게 닫혀 뺌
            "Gemini" => id.Contains("flash", StringComparison.OrdinalIgnoreCase)
                        && !id.StartsWith("gemini-4-", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("gemini-2.5-", StringComparison.OrdinalIgnoreCase)
                        && !GeminiPro.IsMatch(id),
            "Groq" or "Nvidia" => true,
            _ => false,
        };
    }

    private static readonly System.Text.RegularExpressions.Regex GeminiPro = new(@"(^|-)pro($|-)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>줄의 모델이 무료가 아닐 때 보일 글 (그 서비스로는 안 보냄)</summary>
    /// <returns>무료 모델이면 null</returns>
    public static string? NotFreeNote(FreeLlmService f)
    {
        if (Find(f.Id) is not { IsLlm: true } e) return null;
        var model = ModelInUse(f);
        if (IsFreeModel(f.Id, model)) return null;
        var name = Loc.T(e.Name);
        return f.Id == "OpenRouter"
            ? Loc.F($"{name}는 무료 모델(:free)만 쓴다냥 — 설정에서 다시 골라 줘냥 ({model})")
            : Loc.F($"{name}는 무료 등급이 있는 모델만 쓴다냥 — 설정에서 다시 골라 줘냥 ({model})");
    }

    /// <summary>쓸 모델 이름 (비우면 기본 모델)</summary>
    public static string ModelInUse(FreeLlmService f) => string.IsNullOrWhiteSpace(f.Model) ? Find(f.Id)?.DefaultModel ?? "" : f.Model.Trim();
}
