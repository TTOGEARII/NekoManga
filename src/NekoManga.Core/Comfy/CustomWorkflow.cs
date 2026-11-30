using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Comfy;

/// <summary>사용자가 ComfyUI 화면에서 짠 워크플로를 앱 파이프라인에 끼우는 다리</summary>
/// <remarks>입력은 API 포맷 JSON(메뉴의 "Export (API)") 또는 화면 저장 포맷(nodes/links 배열)
/// 화면 포맷은 노드 정의가 있어야 풀 수 있음 (WorkflowConverter, /object_info 사용)
/// 그래서 Load는 그대로 두고, 엔진이 켜진 뒤 Resolve가 변환함
/// 규약 (둘만 지키면 됨)
///  · LoadImage 노드 하나 = 앱이 넣는 입력. 여러 개면 제목(_meta.title)에 "neko"나 "입력"이 든 것, 없으면 첫 번째
///    검열제거용이면 알파 채널이 마스크다(ComfyUI LoadImage 규약, 재생성과 동일).
///  · SaveImage 노드 하나 = 앱이 받는 출력. 여러 개면 제목에 "neko"나 "출력"이 든 것, 없으면 첫 번째
///    나머지 SaveImage는 PreviewImage로 바꿔 결과가 안 섞이게 함
/// 그 밖의 노드·값(모델·프롬프트·시드·샘플러)은 파일에 적힌 그대로 보냄 (앱은 안 건드림)</remarks>
public static class CustomWorkflow
{
    /// <summary>실행용 그래프와 고른 입력·출력 노드 (LoadImage·SaveImage 수 포함)</summary>
    public sealed record Prepared(JsonObject Prompt, string InputNodeId, string OutputNodeId, int LoadImageCount, int SaveImageCount);

    /// <summary>워크플로 JSON을 읽고 규약(LoadImage·SaveImage)을 검사함 (어기면 InvalidDataException)</summary>
    /// <returns>읽은 워크플로 (화면 포맷이면 변환 안 한 채로, 실행하려면 엔진을 켠 뒤 Resolve를 거쳐야 함)</returns>
    public static JsonObject Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException(Loc.F($"커스텀 워크플로 파일이 없다냥: {path}"));
        JsonNode? root;
        try { root = JsonNode.Parse(File.ReadAllText(path)); }
        catch (JsonException ex) { throw new InvalidDataException(Loc.F($"워크플로 JSON을 읽지 못했다냥: {ex.Message}")); }
        if (root is not JsonObject obj)
            throw new InvalidDataException(Loc.T("워크플로 JSON의 최상위가 객체가 아니다냥."));
        try
        {
            if (WorkflowConverter.IsUiFormat(obj))
            {
                // 화면 포맷: 켜진(mode 0) LoadImage·SaveImage가 하나씩 있어야 함
                var active = obj["nodes"]!.AsArray().OfType<JsonObject>()
                    .Where(n => (n["mode"]?.GetValue<int>() ?? 0) == 0).Select(n => n["type"]?.GetValue<string>()).ToList();
                if (!active.Contains("LoadImage")) throw new InvalidDataException(Loc.T("LoadImage 노드가 없다냥 — 원고를 넣을 LoadImage 노드가 하나 필요하다냥."));
                if (!active.Contains("SaveImage")) throw new InvalidDataException(Loc.T("SaveImage 노드가 없다냥 — 결과를 받을 SaveImage 노드가 하나 필요하다냥."));
                return obj;
            }
            CheckApi(obj);
            return obj;
        }
        catch (Exception ex) when (IsMalformed(ex)) { throw Unreadable(ex); }
    }

    /// <summary>읽어 둔 워크플로를 실행할 API 포맷으로 확정함 (화면 포맷이면 변환, 서버에 없는 노드·파일은 미리 알림)</summary>
    /// <param name="workflow">Load로 읽은 워크플로</param>
    /// <param name="objectInfo">켜진 엔진의 /object_info</param>
    /// <returns>API 포맷 워크플로</returns>
    public static JsonObject Resolve(JsonObject workflow, JsonObject objectInfo)
    {
        try
        {
            bool ui = WorkflowConverter.IsUiFormat(workflow);
            if (ui) CheckUiNodeIds(workflow);
            var api = ui ? WorkflowConverter.ToApi(workflow, objectInfo) : (JsonObject)workflow.DeepClone();
            CheckApi(api);
            WorkflowConverter.Validate(api, objectInfo);
            return api;
        }
        catch (Exception ex) when (IsMalformed(ex)) { throw Unconvertible(ex); }
    }

    /// <summary>워크플로 꼴이 틀려서 나는 .NET 예외인지</summary>
    /// <returns>꼴이 틀려서 난 예외면 true</returns>
    /// <remarks>같은 키가 두 번이면 ArgumentException, 값 형식이 틀리면 InvalidOperationException·FormatException
    /// 영어 메시지가 화면에 그대로 나가므로 InvalidDataException으로 바꾸고 원래 메시지를 끝에 붙임
    /// NullReferenceException은 코드 결함의 신호라 안 바꿈</remarks>
    internal static bool IsMalformed(Exception ex) =>
        ex is ArgumentException or InvalidOperationException or FormatException;

    /// <summary>Load에서 꼴이 틀린 파일을 읽을 수 있는 InvalidDataException으로 바꿈</summary>
    private static InvalidDataException Unreadable(Exception inner) =>
        new(Loc.T("워크플로 파일을 읽지 못했다냥: ComfyUI가 저장하는 꼴과 다른 곳이 있다냥. ") +
            Loc.T("손으로 고쳤으면 되돌리거나, ComfyUI에서 다시 저장하거나 'Export (API)'로 내보내 줘냥.") + Detail(inner), inner);

    /// <summary>Resolve에서 난 꼴 오류를 InvalidDataException으로 바꿈</summary>
    /// <remarks>서버의 /object_info 때문일 수도 있어서 파일 탓으로 단정하지 않음</remarks>
    private static InvalidDataException Unconvertible(Exception inner) =>
        new(Loc.T("워크플로를 이 ComfyUI에 맞게 바꾸지 못했다냥: 앱이 풀지 못하는 꼴이 있다냥. ") +
            Loc.T("손으로 고쳤으면 되돌리거나 ComfyUI에서 다시 저장해 보고, 그래도 같으면 'Export (API)' 파일을 골라 줘냥.") + Detail(inner), inner);

    /// <summary>원래 예외 메시지를 끝에 붙일 글로 만듦</summary>
    private static string Detail(Exception inner) => Loc.F($" (자세히: {inner.Message})");

    /// <summary>화면 포맷 노드에 id가 없는지 미리 검사함 (없으면 변환기가 NullReferenceException으로 터짐)</summary>
    /// <param name="ui">화면 포맷 워크플로</param>
    private static void CheckUiNodeIds(JsonObject ui)
    {
        if (ui["nodes"]!.AsArray().OfType<JsonObject>().Any(n => n["id"] is null))
            throw new InvalidDataException(Loc.T("워크플로 파일을 읽지 못했다냥: id가 없는 노드가 있다냥. ") +
                Loc.T("손으로 고쳤으면 되돌리거나, ComfyUI에서 다시 저장하거나 'Export (API)'로 내보내 줘냥."));
    }

    /// <summary>API 포맷 워크플로가 규약을 지키는지 검사함 (어기면 InvalidDataException)</summary>
    /// <param name="obj">API 포맷 워크플로</param>
    private static void CheckApi(JsonObject obj)
    {
        int loads = 0, saves = 0;
        foreach (var (id, node) in obj)
        {
            // 노드 자리에 객체가 아닌 값(comfy.settings.json 같은 파일)이면 인덱서가 영어 예외를 던지므로 미리 알림
            // Validate처럼 건너뛰지 않음 (Prepare가 같은 값에서 다시 터짐)
            if (node is not JsonObject n)
                throw new InvalidDataException(Loc.F($"워크플로 파일이 아니다냥 — '{id}' 항목이 노드가 아니다냥. ComfyUI에서 저장한 파일인지 확인해 줘냥."));
            // class_type이 글자가 아니어도 GetValue가 던지므로 없는 것과 같이 처리
            var ct = n["class_type"] is JsonValue v && v.TryGetValue<string>(out var type) ? type : null;
            if (ct == "LoadImage") loads++;
            else if (ct == "SaveImage") saves++;
            else if (ct == null) throw new InvalidDataException(Loc.T("API 포맷이 아니다냥 — 각 노드에 class_type이 있어야 한다냥. 'Export (API)' 파일인지 확인해 줘냥."));
        }
        if (loads == 0) throw new InvalidDataException(Loc.T("LoadImage 노드가 없다냥 — 원고를 넣을 LoadImage 노드가 하나 필요하다냥."));
        if (saves == 0) throw new InvalidDataException(Loc.T("SaveImage 노드가 없다냥 — 결과를 받을 SaveImage 노드가 하나 필요하다냥."));
    }

    /// <summary>업로드한 입력 파일 이름과 출력 접두사를 끼운 실행용 그래프를 만듦 (원본은 안 건드림)</summary>
    /// <param name="api">API 포맷 워크플로</param>
    /// <param name="uploadedName">서버에 올린 입력 파일 이름</param>
    /// <returns>실행용 그래프와 고른 입력·출력 노드</returns>
    public static Prepared Prepare(JsonObject api, string uploadedName, string filenamePrefix)
    {
        var p = (JsonObject)api.DeepClone();
        string? inId = PickNode(p, "LoadImage", "입력", out int loads);   // loc:none
        string? outId = PickNode(p, "SaveImage", "출력", out int saves);   // loc:none
        if (inId == null || outId == null) throw new InvalidDataException(Loc.T("LoadImage/SaveImage 노드를 찾지 못했다냥."));
        p[inId]!["inputs"]!["image"] = uploadedName;
        p[outId]!["inputs"]!["filename_prefix"] = filenamePrefix;
        // 고른 출력 말고는 PreviewImage로 바꿔 결과 파일이 안 섞이게 함
        foreach (var (id, node) in p)
            if (id != outId && node?["class_type"]?.GetValue<string>() == "SaveImage")
            {
                node["class_type"] = "PreviewImage";
                (node["inputs"] as JsonObject)?.Remove("filename_prefix");
            }
        return new Prepared(p, inId, outId, loads, saves);
    }

    /// <summary>classType 노드 중 제목에 neko(대소문자 무관)나 word가 든 첫 노드를 고름 (없으면 첫 노드)</summary>
    /// <param name="p">API 포맷 워크플로</param>
    /// <param name="word">제목에서 찾을 낱말 (LoadImage는 "입력", SaveImage는 "출력")</param>
    /// <param name="count">그 종류의 노드 수</param>
    /// <returns>고른 노드 id (그 종류가 없으면 null)</returns>
    /// <remarks>낱말은 종류마다 따로 봄 (함께 보면 '입력 마스크 확인' 같은 SaveImage가 출력으로 뽑힘)</remarks>
    private static string? PickNode(JsonObject p, string classType, string word, out int count)
    {
        string? first = null, titled = null; count = 0;
        foreach (var (id, node) in p)
        {
            if (node?["class_type"]?.GetValue<string>() != classType) continue;
            count++;
            first ??= id;
            var title = node["_meta"]?["title"]?.GetValue<string>() ?? "";
            if (titled == null && (title.Contains("neko", StringComparison.OrdinalIgnoreCase) || title.Contains(word)))
                titled = id;
        }
        return titled ?? first;
    }

    /// <summary>앱에 내장된 기본 검열제거 워크플로(사용자가 ComfyUI에서 짠 화면 포맷 JSON)를 ComfyUI의 워크플로 목록 폴더에 복사한다 —
    /// ComfyUI 화면의 워크플로 탐색기에서 "NekoManga_decensor_regen"으로 열어 고칠 수 있다. 복사된 경로를 돌려준다.</summary>
    public static string InstallBundledWorkflow(AppSettings s, string bundledJsonPath)
    {
        if (!File.Exists(bundledJsonPath)) throw new FileNotFoundException(Loc.F($"내장 워크플로 파일이 없다냥: {bundledJsonPath}"));
        var dir = Path.Combine(s.ComfyRoot, "ComfyUI", "user", "default", "workflows");
        Directory.CreateDirectory(dir);
        var dst = Path.Combine(dir, Path.GetFileName(bundledJsonPath));
        File.Copy(bundledJsonPath, dst, overwrite: true);
        return dst;
    }

    /// <summary>앱이 띄운 엔진의 ComfyUI 화면을 기본 브라우저로 엶 (모델·커스텀 노드·큐를 앱과 공유)</summary>
    public static void OpenUi(AppSettings s)
    {
        Process.Start(new ProcessStartInfo($"http://127.0.0.1:{s.ComfyPort}/") { UseShellExecute = true });
    }
}
