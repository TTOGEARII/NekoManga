using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Comfy;

/// <summary>ComfyUI HTTP API 클라이언트 (이미지 올리기 → 워크플로 실행 → 결과 받기)</summary>
public class ComfyClient(string baseUrl)
{
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient Http = SharedHttp;

    /// <summary>시험용: 가짜 응답기로 서버 없이 요청·응답을 봄</summary>
    internal ComfyClient(string baseUrl, HttpMessageHandler handler) : this(baseUrl) =>
        Http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>완료를 묻는 간격 (ms, 시험에서 줄임) — 이만큼 끝난 것을 늦게 알아서 짧게 둠 (묻는 것은 가벼운 GET)</summary>
    internal int PollMs { get; init; } = 500;

    /// <summary>요청 하나를 기다리는 한도 (넘기면 <see cref="TimeoutException"/>)</summary>
    /// <remarks>HttpClient Timeout이 무한이라 답 없는 서버에서는 요청이 영영 안 끝남
    /// 사용자 취소(취소 예외)와 구별됨. 2분은 모델 올리느라 바쁜 서버를 실패로 안 만들 만큼</remarks>
    internal TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(120);

    // 주소별로 엔진에 마지막으로 일을 시킨 때 (TickCount64), 쥔 채 쉬는 엔진 판별용
    // 러너마다 ComfyClient를 따로 만들어서 static으로 둠
    private static readonly ConcurrentDictionary<string, long> LastUsed = new();

    /// <summary>요청 하나를 <see cref="RequestTimeout"/> 안에서 보냄</summary>
    /// <param name="request">제한 토큰을 받아 요청을 보내는 함수</param>
    /// <returns>서버 응답</returns>
    /// <remarks>넘기면 TimeoutException, 사용자가 멈추면 취소 예외 그대로
    /// 작업의 요청은 모두 이 길을 타며 '마지막 사용'을 적음
    /// 모델 내리는 길(줄 확인·/free)과 거두기는 안 탐 (세면 '방금 씀'이 되어 계속 다시 내림)</remarks>
    private async Task<HttpResponseMessage> SendAsync(Func<CancellationToken, Task<HttpResponseMessage>> request, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(RequestTimeout);
        LastUsed[baseUrl] = Environment.TickCount64;
        try { return await request(limit.Token); }
        // 사용자 취소가 아니라 한도 초과일 때만
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new TimeoutException(Loc.F($"엔진(ComfyUI)이 {(int)RequestTimeout.TotalSeconds}초 동안 답하지 않는다냥."));
        }
        finally { LastUsed[baseUrl] = Environment.TickCount64; }   // 기다린 동안도 쓰는 중이었음 (요청 하나가 2분까지 걸림)
    }

    /// <summary>서버가 해당 노드 클래스를 아는지</summary>
    /// <returns>알면 true</returns>
    /// <remarks>커스텀 노드를 설치하고 서버를 안 껐으면 모를 수 있음</remarks>
    public async Task<bool> HasNodeAsync(string classType, CancellationToken ct)
    {
        try
        {
            using var r = await SendAsync(t => Http.GetAsync($"{baseUrl}/object_info/{classType}", t), ct);
            if (!r.IsSuccessStatusCode) return false;
            var body = await r.Content.ReadAsStringAsync(ct);
            return body.Contains(classType);
        }
        catch { return false; }
    }

    /// <summary>서버가 아는 모든 노드의 정의를 받음 (워크플로 변환·실행 전 점검용)</summary>
    /// <returns>/object_info 응답</returns>
    public async Task<JsonObject> GetObjectInfoAsync(CancellationToken ct)
    {
        using var r = await SendAsync(t => Http.GetAsync($"{baseUrl}/object_info", t), ct);
        r.EnsureSuccessStatusCode();
        return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)) as JsonObject
               ?? throw new InvalidDataException(Loc.T("ComfyUI의 노드 정보(/object_info)를 읽지 못했다냥."));
    }

    /// <summary>input 폴더로 이미지를 올림 (같은 이름이면 덮어씀)</summary>
    /// <returns>서버가 답한 파일 이름 (보통 fileName 그대로)</returns>
    /// <remarks>답을 못 받아도(멈춤·연결 오류·요청 한도) 파일은 이미 쓰였을 수 있음
    /// 호출부가 답 이름과 부탁한 이름 둘 다로 치움 (WorkFolders.RemoveComfyFiles)</remarks>
    public async Task<string> UploadImageAsync(byte[] png, string fileName, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var img = new ByteArrayContent(png);
        img.Headers.ContentType = new("image/png");
        form.Add(img, "image", fileName);
        form.Add(new StringContent("true"), "overwrite");
        using var resp = await SendAsync(t => Http.PostAsync($"{baseUrl}/upload/image", form, t), ct);
        resp.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))!;
        return json["name"]!.GetValue<string>();
    }

    /// <summary>API 포맷 워크플로를 줄에 넣음 (넣는 중에 멈추면 그 프롬프트를 거둠)</summary>
    /// <param name="prompt">API 포맷 워크플로</param>
    /// <returns>prompt_id</returns>
    public async Task<string> QueuePromptAsync(JsonObject prompt, CancellationToken ct)
    {
        // id를 미리 지어 보냄 (요청 도중 멈춰 답을 못 받아도 그 id로 거둘 수 있게)
        // 새 ComfyUI는 소문자 하이픈 UUID만 받고 옛 ComfyUI는 이 값을 무시함 → 반환은 늘 서버가 답한 id
        var id = Guid.NewGuid().ToString();
        var body = new JsonObject { ["prompt"] = prompt, ["prompt_id"] = id };
        try
        {
            using var resp = await SendAsync(t => Http.PostAsync($"{baseUrl}/prompt",
                new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), t), ct);
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(Loc.F($"워크플로 검증 실패다냥: {Truncate(ExplainRejection(text), 2000)}"));
            return JsonNode.Parse(text)!["prompt_id"]!.GetValue<string>();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await CancelPromptAsync(id);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or TimeoutException)
        {
            // 끊겨서 서버가 받았는지 모름 → 지어 보낸 id로 거둠 (받았으면 끝까지 돌아 호출부가 출력을 치운 뒤 그림이 남음. 옛 ComfyUI는 못 거둠)
            // 서버가 거절한 것(위의 InvalidOperationException)은 줄에 없음
            await CancelPromptAsync(id);
            throw;
        }
    }

    /// <summary>워크플로 거절 응답(JSON)을 사용자가 읽을 글로 풂</summary>
    /// <returns>읽을 글 (모르는 꼴이면 응답 그대로)</returns>
    /// <remarks>노드 없음·모델 파일 없음(value_not_in_list)은 할 일을 같이 적음</remarks>
    internal static string ExplainRejection(string body)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (System.Text.Json.JsonException) { return body; }
        if (root?["error"] is not JsonObject err) return body;
        static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

        var message = Str(err["message"]);
        // 노드 없음: 새 ComfyUI는 종류·노드 이름을 따로 주고 옛 ComfyUI는 글로만 알림 ("node X does not exist")
        var node = Str((err["extra_info"] as JsonObject)?["class_type"]);
        if (node.Length == 0 && System.Text.RegularExpressions.Regex.Match(message, "node (.+?) does not exist") is { Success: true } m) node = m.Groups[1].Value;
        if (node.Length > 0 && (Str(err["type"]) == "missing_node_type" || message.Contains("does not exist")))
            return Loc.F($"엔진(ComfyUI)에 '{node}' 노드가 없다냥 — 설정 → 구성요소에서 설치한 뒤 엔진을 껐다 켜 줘냥.");

        var lines = new List<string>();
        if (root["node_errors"] is JsonObject nodes)
            foreach (var (_, n) in nodes)
            {
                var cls = Str(n?["class_type"]);
                foreach (var e in n?["errors"] as JsonArray ?? [])
                {
                    var info = e?["extra_info"] as JsonObject;
                    var value = info?["received_value"] is { } rv ? (Str(rv) is { Length: > 0 } s ? s : rv.ToJsonString()) : "";
                    lines.Add(Str(e?["type"]) == "value_not_in_list"
                        ? Loc.F($"{cls}: '{value}'을(를) 엔진에서 찾을 수 없다냥 ({Str(info?["input_name"])}) — 설정 → 구성요소에서 받거나 파일 이름을 확인해 줘냥.")
                        : $"{cls}: {Str(e?["message"])} ({Str(e?["details"])})");
                }
            }
        if (lines.Count > 0) return string.Join("\n", lines.Distinct().Take(6));
        return message.Length > 0 ? message + (Str(err["details"]) is { Length: > 0 } d ? $" ({d})" : "") : body;
    }

    /// <summary>실행 결과 (SaveImage 출력 파일 경로, ShowText 글)</summary>
    public record ComfyResult(IReadOnlyList<string> OutputFiles, IReadOnlyList<string> Texts);

    /// <summary>완료까지 기다려 결과를 받음 (사용자가 멈추면 프롬프트를 거두고 취소 예외로 끝남)</summary>
    /// <param name="comfyOutputDir">서버 output 폴더</param>
    /// <returns>SaveImage 출력 파일의 절대 경로들과 ShowText 내용</returns>
    public async Task<ComfyResult> WaitAsync(string promptId, string comfyOutputDir,
        TimeSpan timeout, CancellationToken ct)
    {
        try { return await PollAsync(promptId, comfyOutputDir, timeout, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 폴링만 그만두면 서버에서 끝까지 돌아 다음 작업이 그 뒤에 줄을 섬 → 프롬프트를 거둠
            await CancelPromptAsync(promptId);
            throw;
        }
    }

    /// <summary>이 프롬프트만 거둠 (줄에 있으면 빼고, 돌고 있으면 끊음)</summary>
    /// <remarks>남의 프롬프트는 안 건드림. 되는 데까지만 하고 예외는 안 냄 (멈추기를 막지 않게)</remarks>
    public async Task CancelPromptAsync(string promptId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using (await PostJsonAsync("/queue", new JsonObject { ["delete"] = new JsonArray(promptId) }, cts.Token)) { }
            // 끊기 전에 도는 게 우리 것인지 확인 (옛 ComfyUI의 /interrupt는 본문을 안 보고 도는 것을 끊음)
            // 항목은 (번호, prompt_id, 프롬프트, …) 꼴
            using var queue = await Http.GetAsync($"{baseUrl}/queue", cts.Token);
            if (!queue.IsSuccessStatusCode) return;
            var running = (JsonNode.Parse(await queue.Content.ReadAsStringAsync(cts.Token)) as JsonObject)?["queue_running"] as JsonArray;
            bool ours = running != null && running.Any(item =>
                item is JsonArray { Count: >= 2 } a && a[1] is JsonValue id && id.TryGetValue<string>(out var s) && s == promptId);
            if (!ours) return;
            using (await PostJsonAsync("/interrupt", new JsonObject { ["prompt_id"] = promptId }, cts.Token)) { }
        }
        catch { }
    }

    /// <summary>작업이 서버를 놓은 뒤 모델을 내리기까지 두는 시간</summary>
    /// <remarks>놓자마자 내리면 곧 이어지는 작업이 모델을 다시 읽음 (결과 창에서 다시 돌리는 사이에도 잠깐 놓임)</remarks>
    internal TimeSpan UnloadGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>유예 뒤 줄이 비기를 기다리는 한도 (그보다 오래 차 있으면 남이 쓰는 중)</summary>
    /// <remarks>모델을 올리는 중에 멈춘 프롬프트는 다 올릴 때까지 줄에 남음</remarks>
    internal TimeSpan UnloadPatience { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>줄이 비었는지 다시 묻는 간격 (ms, 시험에서 줄임)</summary>
    internal int UnloadPollMs { get; init; } = 1000;

    /// <summary>모델을 내리는 길의 요청 하나를 기다리는 한도 (시험에서 줄임)</summary>
    internal TimeSpan UnloadRequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>엔진이 올려 둔 모델을 내리게 함 (POST /free로 모델 내리기 + 실행 캐시 비우기)</summary>
    /// <param name="wanted">false가 되면 그만둠 (그사이 작업이 서버를 쥐었거나 앱이 끝남)</param>
    /// <returns>서버가 부탁을 받았으면 true</returns>
    /// <remarks>캐시까지 비워야 함 (캐시가 모델을 쥐면 VRAM에서만 내려가고 RAM에 남음)
    /// <see cref="UnloadGrace"/> 뒤 줄이 비어 있을 때만 보냄 (차 있으면 남이 쓰는 중이라 내리면 그쪽이 다시 읽음)
    /// 멈춘 프롬프트가 끊기는 중일 수 있어 <see cref="UnloadPatience"/>까지 다시 봄. 예외는 안 냄</remarks>
    public async Task<bool> UnloadModelsAsync(Func<bool>? wanted = null)
    {
        await Task.Delay(UnloadGrace);
        return await FreeWhenEmptyAsync(wanted, UnloadPatience);
    }

    /// <summary>유예 없이 지금 모델을 내리게 함 (줄이 비었을 때만, 한 번만 봄)</summary>
    /// <remarks>검열 제거 단계가 끝나고 번역 단계가 그래픽카드를 쓰기 전에 부름. 차 있으면 남이 쓰는 중이라 그만둠. 예외는 안 냄</remarks>
    /// <returns>내리게 했으면 true</returns>
    /// <param name="ct">작업의 취소 ([멈추기]면 답을 기다리지 않고 그만둠)</param>
    public Task<bool> UnloadModelsNowAsync(CancellationToken ct = default) => FreeWhenEmptyAsync(null, TimeSpan.Zero, ct);

    /// <summary>줄이 비어 있을 때만 POST /free를 보냄 (차 있으면 patience까지 다시 봄)</summary>
    /// <param name="wanted">false가 되면 그만둠</param>
    /// <param name="patience">줄이 비기를 기다리는 한도</param>
    /// <returns>서버가 부탁을 받았으면 true</returns>
    /// <remarks>UnloadModelsAsync와 UnloadWhenQuietAsync가 같이 씀. 예외는 안 냄</remarks>
    private async Task<bool> FreeWhenEmptyAsync(Func<bool>? wanted, TimeSpan patience, CancellationToken ct = default)
    {
        try
        {
            var giveUp = DateTime.UtcNow + patience;
            while (true)
            {
                if (ct.IsCancellationRequested || (wanted != null && !wanted())) return false;
                bool empty;
                using (var asking = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    asking.CancelAfter(UnloadRequestTimeout);
                    try
                    {
                        using var queue = await Http.GetAsync($"{baseUrl}/queue", asking.Token);
                        if (!queue.IsSuccessStatusCode) return false;
                        // 줄을 못 읽으면 비었다고 안 봄
                        var q = JsonNode.Parse(await queue.Content.ReadAsStringAsync(asking.Token)) as JsonObject;
                        if (q?["queue_running"] is not JsonArray running || q["queue_pending"] is not JsonArray pending) return false;
                        empty = running.Count == 0 && pending.Count == 0;
                    }
                    // 답이 없으면(바쁨) 한도까지 다시 묻고, 연결 오류(서버 꺼짐)는 바로 그만둠
                    catch (OperationCanceledException) { empty = false; }
                }
                if (ct.IsCancellationRequested) return false;   // 멈췄으면 그만둠 (답이 없어 끊긴 것과 구별)
                if (empty)
                {
                    // 묻는 사이 다음 작업이 쥐었을 수 있어 보내기 직전에 한 번 더 확인
                    if (wanted != null && !wanted()) return false;
                    using var sending = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sending.CancelAfter(UnloadRequestTimeout);
                    using var free = await PostJsonAsync("/free", new JsonObject { ["unload_models"] = true, ["free_memory"] = true }, sending.Token);
                    return free.IsSuccessStatusCode;
                }
                if (DateTime.UtcNow >= giveUp) return false;
                await Task.Delay(UnloadPollMs, ct);
            }
        }
        catch { return false; }
    }

    /// <summary>쥔 채 쉬는 엔진이 모델을 내리기까지의 시간 (이 앱이 일을 안 시킨 지 이만큼이면 내림)</summary>
    /// <remarks><see cref="UnloadGrace"/>보다 길게 둠 (다시 돌리는 사이에 내리면 매번 모델을 다시 읽음). 5분 (사용자 결정)</remarks>
    internal TimeSpan IdleLimit { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>서버를 쥔 동안 지켜보다가, 일을 안 시킨 지 <see cref="IdleLimit"/>이 지나면 모델을 내리게 함</summary>
    /// <param name="held">서버를 쥐고 있으면 true (false가 되면 다음에 깰 때 끝남)</param>
    /// <remarks>쥔 동안은 놓은 뒤 유예(UnloadModelsAsync)가 안 돌아서 따로 지켜봄 (창을 열어 둔 채 자리를 비우면 엔진이 모델을 쥐고 있음).
    /// 한도는 마지막으로 일을 시킨 때부터 셈 (그게 지켜보기 전이면 시작한 때부터. 쥔 때부터만 세면 긴 작업의 프롬프트 사이에 내림).
    /// 한 번 내렸으면 다시 일을 시킬 때까지 안 보내고, 못 보냈으면 한도 뒤에 다시 봄. 예외는 안 냄</remarks>
    public async Task UnloadWhenQuietAsync(Func<bool> held)
    {
        try
        {
            long from = Environment.TickCount64;   // 지켜보기 시작한 때
            long done = -1;                        // 이 사용 뒤로는 이미 내림
            long LastUse() => Math.Max(from, LastUsed.GetValueOrDefault(baseUrl));
            while (held())
            {
                long last = LastUse();
                var wait = last == done ? IdleLimit : IdleLimit - TimeSpan.FromMilliseconds(Environment.TickCount64 - last);
                if (wait > TimeSpan.Zero)
                {
                    // 덜 쉬었으면 한도가 될 때, 이미 내렸으면 한도 뒤에 다시 봄 (그사이 일을 시켰는지)
                    await Task.Delay(wait);
                    continue;
                }
                // 줄은 한 번만 봄 (차 있으면 남의 작업이라 한도 뒤에 다시 옴)
                // 비기를 기다리면 남의 프롬프트 사이에 내려 그쪽이 모델을 다시 읽음
                // 묻는 사이 다시 일을 시켰거나 다 놓았으면 그만둠
                if (await FreeWhenEmptyAsync(() => held() && LastUse() == last, TimeSpan.Zero)) done = last;
                else await Task.Delay(IdleLimit);
            }
        }
        catch { }
    }

    /// <summary>JSON 본문을 POST로 보냄</summary>
    private Task<HttpResponseMessage> PostJsonAsync(string path, JsonObject body, CancellationToken ct) =>
        Http.PostAsync($"{baseUrl}{path}", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);

    /// <summary>기록에 없는 프롬프트의 줄을 몇 번에 한 번 볼지 (묻는 간격의 배수)</summary>
    private const int QueueCheckEvery = 10;

    /// <summary>입력: 프롬프트 id / 반환: 줄(도는 것·기다리는 것)에 없으면 true, 있으면 false, 줄을 못 읽었으면 null (사라진 것으로 안 봄)</summary>
    private async Task<bool?> GoneFromQueueAsync(string promptId, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var queue = await Http.GetAsync($"{baseUrl}/queue", cts.Token);
            if (!queue.IsSuccessStatusCode) return null;
            var q = JsonNode.Parse(await queue.Content.ReadAsStringAsync(cts.Token)) as JsonObject;
            if (q?["queue_running"] is not JsonArray running || q["queue_pending"] is not JsonArray pending) return null;
            // 항목은 (번호, prompt_id, 프롬프트, …) 꼴
            bool Has(JsonArray items) => items.Any(item => item is JsonArray { Count: >= 2 } a && a[1] is JsonValue id && id.TryGetValue<string>(out var s) && s == promptId);
            return !Has(running) && !Has(pending);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>완료될 때까지 /history를 되풀이해 물어 결과를 모음 (한도 초과면 TimeoutException)</summary>
    /// <returns>출력 파일 경로들과 글</returns>
    private async Task<ComfyResult> PollAsync(string promptId, string comfyOutputDir,
        TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        int polls = 0, gone = 0;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(PollMs, ct);
            HttpResponseMessage answer;
            try { answer = await SendAsync(t => Http.GetAsync($"{baseUrl}/history/{promptId}", t), ct); }
            // 답이 없으면(바쁨·멈춤) 한도까지 다시 묻고, 연결 오류(서버 꺼짐)는 바로 던짐
            catch (TimeoutException) { continue; }
            using var resp = answer;
            if (!resp.IsSuccessStatusCode) continue;
            var hist = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct)) as JsonObject;
            if (hist == null || !hist.ContainsKey(promptId))
            {
                // 기록에 아직 없음 — 가끔 줄도 봄: 줄에도 없기를 두 번 잇달아 보면(사이에 기록을 한 번 더 봄) 누가 지운 것이라 한도까지 안 기다림
                if (++polls % QueueCheckEvery == 0 && await GoneFromQueueAsync(promptId, ct) is { } missing)
                {
                    gone = missing ? gone + 1 : 0;
                    if (gone >= 2) throw new InvalidOperationException(Loc.T("엔진의 대기 줄에서 작업이 사라졌다냥 — ComfyUI 화면에서 지웠거나 엔진이 다시 시작됐다냥."));
                }
                continue;
            }

            var entry = hist[promptId]!;
            var status = entry["status"];
            var statusStr = status?["status_str"]?.GetValue<string>();
            var completed = status?["completed"]?.GetValue<bool>() ?? false;
            if (statusStr == "error")
            {
                var msg = ExtractError(status);
                throw new InvalidOperationException(Loc.F($"엔진 실행 오류다냥: {msg}"));
            }
            if (!completed) continue;

            var files = new List<string>();
            var texts = new List<string>();
            if (entry["outputs"] is JsonObject outputs)
                foreach (var (_, outNode) in outputs)
                {
                    if (outNode?["images"] is JsonArray imgs)
                        foreach (var im in imgs)
                        {
                            if (im?["type"]?.GetValue<string>() != "output") continue;   // output만 받음 (temp 미리보기 제외)
                            var sub = im["subfolder"]?.GetValue<string>() ?? "";
                            files.Add(Path.Combine(comfyOutputDir, sub, im["filename"]!.GetValue<string>()));
                        }
                    if (outNode?["text"] is JsonArray txts)
                        foreach (var t in txts)
                            if (t != null) texts.Add(t.GetValue<string>());
                }
            return new ComfyResult(files, texts);
        }
        throw new TimeoutException(Loc.T("작업이 제한 시간을 넘겼다냥."));
    }

    /// <summary>히스토리 status에서 실행 오류 글을 만듦 (예외 메시지 + 트레이스백 끝 + 로그 경로)</summary>
    /// <param name="status">히스토리의 status 노드</param>
    /// <returns>사용자에게 보일 오류 글</returns>
    private static string ExtractError(JsonNode? status)
    {
        try
        {
            if (status?["messages"] is JsonArray msgs)
                foreach (var m in msgs)
                    if (m is JsonArray { Count: >= 2 } arr && arr[0]?.GetValue<string>() == "execution_error")
                    {
                        var info = arr[1];
                        // 예외 메시지만으로는 원인을 못 찾는 일이 많아 트레이스백 끝 3줄을 같이 보임
                        var tail = info?["traceback"] is JsonArray tb
                            ? string.Join(" | ", tb.TakeLast(3).Select(t => t?.GetValue<string>()?.Trim()).Where(t => !string.IsNullOrEmpty(t)))
                            : "";
                        var msg = $"{info?["node_type"]} — {Truncate(info?["exception_message"]?.GetValue<string>() ?? "", 500)}";
                        if (tail.Length > 0) msg += Loc.F($"\n위치: {Truncate(tail, 600)}");
                        return Loc.F($"{msg}\n자세한 로그: {ComfyServer.LogPath}");
                    }
        }
        catch { }
        return Loc.F($"원인 미상이다냥 (로그: {ComfyServer.LogPath})");
    }

    /// <summary>n자를 넘으면 자르고 "…"를 붙임</summary>
    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
