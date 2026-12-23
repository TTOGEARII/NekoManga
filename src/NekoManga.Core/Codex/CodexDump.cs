using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>개발용 덤프 — NEKO_CODEX_DUMP=폴더면 지우기·그리기 턴마다 보낸 조각·마스크·받은 그림과 수치를, 나누기·다시 읽기 턴마다 보낸 조각과 받은 답을, 글 번역 답마다 원문·번역을 남김 (쪽 전체 그림은 안 남김)</summary>
/// <remarks>안 걸면 아무것도 안 함. 못 써도 작업은 그대로. 이름의 번호 = 프로세스 안 차례 + 짧은 실행 id (나란히 돈 실행끼리 안 덮음)</remarks>
internal static class CodexDump
{
    private const string Variable = "NEKO_CODEX_DUMP";   // loc:none
    private static readonly string Run = Guid.NewGuid().ToString("N")[..6];
    private static readonly JsonSerializerOptions Options = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private static int _turns;

    /// <summary>지우기 턴 하나의 기록 (지우기 걸음이 아는 만큼 채움)</summary>
    /// <param name="crop">보낸 조각의 쪽 자리</param>
    /// <param name="erase">지울 네모의 조각 자리</param>
    /// <param name="requested">지시문이 청한 캔버스 크기</param>
    /// <param name="page">쪽 크기 (조각이 쪽을 거의 다 덮는지 PNG를 열기 전에 봄)</param>
    /// <param name="nativeShape">조각을 그림 모델이 제 꼴로 내는 2:3·3:2로 맞췄는지 (제목)</param>
    /// <param name="tight">조각을 글자 자리 상자로 바짝 잘랐는지 (제목)</param>
    /// <param name="hintZone">보낸 가림에 줄 상자로 지은 글자 자리 밖이 들어 가림을 근거에서 뺐는지 (제목)</param>
    internal sealed class EraseTurn(Rect crop, Rect erase, (int W, int H) requested, (int W, int H) page, bool nativeShape, bool tight, bool hintZone)
    {
        public Rect Crop => crop;
        public Rect Erase => erase;
        public (int W, int H) Requested => requested;
        public (int W, int H) Page => page;
        public bool NativeShape => nativeShape;
        public bool Tight => tight;
        public bool HintZone => hintZone;
        public Size? Generated { get; set; }
        public bool? AspectMismatch { get; set; }
        public string? Framing { get; set; }
        public Rect? CropBounds { get; set; }
        public SfxRepairAlign.Registration? Registration { get; set; }
        public (double Fine, double Coarse)? Thresholds { get; set; }
        /// <summary>조각에서 보이는 픽셀 수</summary>
        public int? ChangedPixels { get; set; }
        /// <summary>맞지 않아도 넣은 조각의 넣을 자리 픽셀 수 (바꿔도 되는 자리 − 모르는 자리), 안 넣었으면 null</summary>
        public int? ForcedArea { get; set; }
        /// <summary>맞지 않아도 넣기를 한도(둘레 표본 바닥·둘레 오차 한도)로 물린 턴의 둘레 오차 한도 (덤프에 forceDeclined와 같이 적음), 안 물렸으면 null</summary>
        public double? ForceLimit { get; set; }
        /// <summary>direct(곧은 길) · aligned(맞추기 길), 못 읽은 답은 null</summary>
        public string? Path { get; set; }
        /// <summary>맞추기 길로 간 까닭 — shape(꼴이 다름) · unchanged(곧은 길이 바뀐 자리를 못 찾음) · misaligned(맞추지 않은 둘레가 어긋남) · zone(가린 픽셀이 조각에 있는 글자 자리 지우기라 곧은 길이 없음)</summary>
        public string? FirstTry { get; set; }
        /// <summary>곧은 길이 잰 맞추지 않은 둘레 (잰 때만)</summary>
        public SfxRepairAlign.Identity? Identity { get; set; }
        /// <summary>맞추기 길이 본 틀 전부 (본 차례대로), 그 길을 안 탔으면 null</summary>
        public IReadOnlyList<SfxRepairFrames.FrameTry>? Frames { get; set; }
        /// <summary>건너뜀 아닌 실패의 글 첫 줄 (받은 그림이 없을 때도)</summary>
        public string? Error { get; set; }
        /// <summary>ok · forced(원본과 안 맞아도 둘레 오차가 가장 작은 틀로 넣음 — framing·registration이 그 틀) · 건너뜀 까닭 이름 · 멈춤은 canceled · 그 밖의 실패는 error</summary>
        public string Outcome { get; set; } = "error";   // loc:none
    }

    /// <summary>지우기 턴을 남김: erase-번호-sent.png·-mask.png·-answer.png(받은 그림이 있을 때만)·.json</summary>
    internal static void Erase(byte[] sent, byte[] mask, byte[]? answer, EraseTurn turn)
    {
        if (Folder() is not { } dir) return;
        try
        {
            string id = $"erase-{Next()}";   // loc:none
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{id}-sent.png"), sent);   // loc:none
            File.WriteAllBytes(Path.Combine(dir, $"{id}-mask.png"), mask);   // loc:none
            if (answer != null) File.WriteAllBytes(Path.Combine(dir, $"{id}-answer.png"), answer);   // loc:none
            var json = new JsonObject
            {
                ["repairId"] = id,
                ["rect"] = RectJson(turn.Crop),
                ["pageSize"] = SizeJson(turn.Page.W, turn.Page.H),
                ["erase"] = RectJson(turn.Erase),
                ["mode"] = "region",   // loc:none
                ["shape"] = turn.Tight ? "tight" : turn.NativeShape ? "native" : "default",   // loc:none
                ["zone"] = turn.HintZone ? "hints" : "none",   // loc:none
                ["requestedSize"] = SizeJson(turn.Requested.W, turn.Requested.H),
                ["generatedSize"] = turn.Generated is { } g ? SizeJson(g.Width, g.Height) : null,
                ["aspectMismatch"] = turn.AspectMismatch,
                ["path"] = turn.Path,
                ["firstTry"] = turn.FirstTry,
                ["identity"] = turn.Identity is { } i
                    ? new JsonObject { ["samples"] = i.Samples, ["contextError"] = i.ContextError, ["boundaryWorst"] = i.BoundaryWorst }
                    : null,
                ["framing"] = turn.Framing,
                ["cropBounds"] = turn.CropBounds is { } b ? RectJson(b) : null,
                ["registration"] = turn.Registration is { } r ? RegistrationJson(r) : null,
                ["frames"] = turn.Frames is { } frames ? new JsonArray([.. frames.Select(FrameJson)]) : null,
                ["thresholds"] = turn.Thresholds is { } t ? new JsonObject { ["fine"] = t.Fine, ["coarse"] = t.Coarse } : null,
                ["changedPixels"] = turn.ChangedPixels,
                ["outcome"] = turn.Outcome,
                ["error"] = turn.Error,
            };
            // 넣을 자리는 맞지 않아도 넣은 턴만 적음
            if (turn.ForcedArea is { } area) json["forcedArea"] = area;
            // 한도로 안 넣은 턴만 그 표시와 둘레 오차 한도를 적음
            if (turn.ForceLimit is { } limit)
            {
                json["forceDeclined"] = true;
                json["forceLimit"] = limit;
            }
            File.WriteAllText(Path.Combine(dir, $"{id}.json"), json.ToJsonString(Options));   // loc:none
        }
        catch (Exception)
        {
            // 덤프는 개발용 — 못 써도 작업은 그대로
        }
    }

    /// <summary>본 틀 하나 — 틀·자른 자리·받아들임·맞춘 뒤 둘레 오차·경계 최악</summary>
    private static JsonNode FrameJson(SfxRepairFrames.FrameTry f) => new JsonObject
    {
        ["framing"] = f.Framing,
        ["cropBounds"] = f.CropBounds is { } b ? RectJson(b) : null,
        ["accepted"] = f.Registration.Accepted,
        ["contextErrorAfter"] = f.Registration.ContextErrorAfter,
        ["boundaryWorst"] = f.Registration.Boundary.Worst,
    };

    /// <summary>그리기 턴을 남김: draw-번호-sent.png(보낸 참고 그림)·-answer.png·.json(지시문 포함)</summary>
    /// <param name="reference">보낸 참고 그림</param>
    /// <param name="prompt">보낸 지시문</param>
    /// <param name="requested">지시문이 청한 캔버스 크기</param>
    /// <param name="sent">보낸 참고 그림 크기</param>
    /// <param name="returned">받은 그림 크기, 못 읽었으면 null</param>
    /// <param name="outcome">ok · 바탕 걷기를 못 한 까닭</param>
    internal static void Draw(byte[] reference, string prompt, byte[] answer, (int W, int H) requested, (int W, int H) sent, Size? returned, string outcome)
    {
        if (Folder() is not { } dir) return;
        try
        {
            string id = $"draw-{Next()}";   // loc:none
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{id}-sent.png"), reference);   // loc:none
            File.WriteAllBytes(Path.Combine(dir, $"{id}-answer.png"), answer);   // loc:none
            var json = new JsonObject
            {
                ["id"] = id,
                ["prompt"] = prompt,
                ["requestedSize"] = SizeJson(requested.W, requested.H),
                ["sentSize"] = SizeJson(sent.W, sent.H),
                ["returnedSize"] = returned is { } r ? SizeJson(r.Width, r.Height) : null,
                ["outcome"] = outcome,
            };
            File.WriteAllText(Path.Combine(dir, $"{id}.json"), json.ToJsonString(Options));   // loc:none
        }
        catch (Exception)
        {
            // 덤프는 개발용 — 못 써도 작업은 그대로
        }
    }

    /// <summary>글 번역 답 하나를 남김: text-번호.json (그림 없음)</summary>
    /// <param name="page">원고 경로 (이름만 적음)</param>
    /// <param name="regionId">글 기록의 후보 id</param>
    /// <param name="kind">후보 종류</param>
    /// <param name="item">번역한 항목 (Codex가 읽은 원문·번역·방향), 거절이면 null</param>
    /// <param name="refusal">거절 까닭, 번역했으면 null</param>
    internal static void Text(string page, string regionId, string kind, TextCodexItem? item, string? refusal)
    {
        if (Folder() is not { } dir) return;
        try
        {
            string id = $"text-{Next()}";   // loc:none
            Directory.CreateDirectory(dir);
            var json = new JsonObject
            {
                ["id"] = id,
                ["page"] = Path.GetFileName(page),
                ["regionId"] = regionId,
                ["kind"] = kind,
                ["outcome"] = item != null ? "translated" : "refused",   // loc:none
                ["source"] = item?.Source,
                ["translation"] = item?.Translation,
                ["direction"] = item?.Direction,
                ["reason"] = refusal,
            };
            File.WriteAllText(Path.Combine(dir, $"{id}.json"), json.ToJsonString(Options));   // loc:none
        }
        catch (Exception)
        {
            // 덤프는 개발용 — 못 써도 작업은 그대로
        }
    }

    /// <summary>그린 글자 다시 읽기 한 번을 남김: readback-번호-sent.png(읽힌 그림)·.json(그리라고 한 글·받은 답·읽힌 글·같은지)</summary>
    /// <param name="page">원고 경로 (이름만 적음)</param>
    /// <param name="sent">읽힌 그림</param>
    /// <param name="answer">받은 답 그대로</param>
    /// <param name="read">답에서 읽은 글, 답을 못 썼으면 null (같은지도 비움)</param>
    internal static void Readback(string page, string regionId, string expected, byte[] sent, string answer, string? read)
    {
        if (Folder() is not { } dir) return;
        try
        {
            string id = $"readback-{Next()}";   // loc:none
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{id}-sent.png"), sent);   // loc:none
            var json = new JsonObject
            {
                ["id"] = id,
                ["page"] = Path.GetFileName(page),
                ["regionId"] = regionId,
                ["expected"] = expected,
                ["answer"] = answer,
                ["read"] = read,
                ["match"] = read == null ? null : TextReadback.Matches(read, expected),
            };
            File.WriteAllText(Path.Combine(dir, $"{id}.json"), json.ToJsonString(Options));   // loc:none
        }
        catch (Exception)
        {
            // 덤프는 개발용 — 못 써도 작업은 그대로
        }
    }

    /// <summary>나누기 턴 하나를 남김: plan-번호-sent.png(보낸 조각)·.json(요청 글·받은 답)</summary>
    /// <param name="page">원고 경로 (이름만 적음)</param>
    internal static void Plan(string page, string regionId, byte[] sent, string prompt, string answer)
    {
        if (Folder() is not { } dir) return;
        try
        {
            string id = $"plan-{Next()}";   // loc:none
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{id}-sent.png"), sent);   // loc:none
            var json = new JsonObject { ["id"] = id, ["page"] = Path.GetFileName(page), ["regionId"] = regionId, ["prompt"] = prompt, ["answer"] = answer };
            File.WriteAllText(Path.Combine(dir, $"{id}.json"), json.ToJsonString(Options));   // loc:none
        }
        catch (Exception)
        {
            // 덤프는 개발용 — 못 써도 작업은 그대로
        }
    }

    /// <summary>덤프 폴더, 안 걸었으면 null</summary>
    private static string? Folder() => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } dir ? dir : null;

    private static string Next() => $"{Interlocked.Increment(ref _turns):000}-{Run}";

    private static JsonObject RectJson(Rect r) => new() { ["x"] = r.X, ["y"] = r.Y, ["w"] = r.Width, ["h"] = r.Height };

    private static JsonObject SizeJson(int w, int h) => new() { ["width"] = w, ["height"] = h };

    private static JsonObject RegistrationJson(SfxRepairAlign.Registration r)
    {
        var transform = new JsonObject { ["dx"] = r.Transform.Dx, ["dy"] = r.Transform.Dy, ["scale"] = r.Transform.Scale };
        if (r.Transform.Seams is { } seams)
            transform["seams"] = new JsonObject
            {
                ["spacing"] = seams.Spacing,
                ["columns"] = seams.Columns,
                ["rows"] = seams.Rows,
                ["offsets"] = new JsonArray([.. seams.Offsets.Select(o => o is { } v ? (JsonNode)new JsonObject { ["dx"] = v.Dx, ["dy"] = v.Dy } : null)]),
            };
        return new JsonObject
        {
            ["accepted"] = r.Accepted,
            ["transform"] = transform,
            ["contextErrorBefore"] = r.ContextErrorBefore,
            ["contextErrorAfter"] = r.ContextErrorAfter,
            ["boundary"] = new JsonObject { ["sides"] = new JsonArray([.. r.Boundary.Sides.Select(s => (JsonNode?)s)]), ["worst"] = r.Boundary.Worst },
            ["maskBoundary"] = r.MaskBoundary is { } m ? new JsonObject { ["samples"] = m.Samples, ["mean"] = m.Mean, ["worst"] = m.Worst } : null,
            ["samples"] = r.Samples,
            ["supported"] = r.Supported,
            ["opaque"] = r.Opaque,
            ["reason"] = r.Reason,
        };
    }
}
