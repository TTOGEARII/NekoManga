using System.Text.Json;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 기록 판 3: <c>.neko\&lt;이름&gt;.sfx.json</c> — Carrot soundEffectReview v3 꼴(감지 영역·고친 상자·손 상자·완료·삭제) + 결과 블록·지운 조각·Off·revision</summary>
/// <remarks>식자 정보와 따로 둠 (대사 배치·[지우기]·번역 표가 모름). 주인은 결과 쪽 (ResultOwner 규칙 — 같은 경로면 원고를 다시 저장해도 이어 씀).
/// 없음·남의 것·판 3이 아닌 json은 없는 셈, 깨졌거나 끝내 쥐여 있으면 던짐</remarks>
public sealed record SfxSidecar
{
    /// <summary>지금 판</summary>
    public const int CurrentVersion = 3;
    /// <summary>감지 영역을 지은 쪽 (Carrot 영역 규칙의 이름)</summary>
    internal const string RegionsProducer = "hayai-regions-v1";

    /// <summary>판 (3이 아니면 효과음 기록이 아님)</summary>
    public int Version { get; init; }
    /// <summary>감지 영역을 지은 쪽</summary>
    public string Producer { get; init; } = "";
    /// <summary>원고 경로 (주인)</summary>
    public string Source { get; init; } = "";
    /// <summary>원고 바이트 길이 (주인)</summary>
    public long SrcLen { get; init; }
    /// <summary>원고 지문 (주인, ResultOwner.HashOf)</summary>
    public string SrcHash { get; init; } = "";
    /// <summary>감지 영역 (바뀌지 않음)</summary>
    public IReadOnlyList<SfxRegion> Regions { get; init; } = [];
    /// <summary>사용자가 고친 감지 영역의 상자</summary>
    public IReadOnlyList<SfxRegionOverride> RegionOverrides { get; init; } = [];
    /// <summary>사용자가 그린 영역</summary>
    public IReadOnlyList<SfxManualRegion> ManualRegions { get; init; } = [];
    /// <summary>번역을 확정한 영역</summary>
    public IReadOnlyList<SfxResolved> ResolvedRegions { get; init; } = [];
    /// <summary>삭제한 영역 (효과음 아님)</summary>
    public IReadOnlyList<string> DismissedRegionIds { get; init; } = [];
    /// <summary>효과음 결과 블록</summary>
    public IReadOnlyList<SfxBlock> Blocks { get; init; } = [];
    /// <summary>원문을 지운 조각 (쌓인 차례)</summary>
    public IReadOnlyList<SfxErasePatch> ErasePatches { get; init; } = [];
    /// <summary>다른 모드로 다시 식자한 쪽 — 효과음을 얹지 않음 (파일은 둠)</summary>
    public bool Off { get; init; }
    /// <summary>쪽 판 (효과음 창·이어서가 봄)</summary>
    public string Revision { get; init; } = "";

    /// <summary>결과 파일에 대응하는 효과음 기록(json) 경로</summary>
    public static string JsonPathFor(string outPath) => SfxFiles.ForOut(outPath).Json;

    /// <summary>그 원고의 빈 기록 (판 3, 주인 칸만)</summary>
    internal static SfxSidecar For(string source)
    {
        string full; try { full = Path.GetFullPath(source); } catch { full = source; }
        return new SfxSidecar
        {
            Version = CurrentVersion, Producer = RegionsProducer,
            Source = full, SrcLen = MaskSidecar.LengthOf(source), SrcHash = ResultOwner.HashOf(source),
        };
    }

    /// <summary>효과음 자리를 찾은 기록인지 — 효과음 창에서 상자만 그려 지은 기록은 아님 (다음 Carrot 방식 번역이 찾음)</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectsFound => Producer == RegionsProducer;

    /// <summary>자리를 찾은 적 없는 빈 기록 (효과음 창이 그린 상자를 담을 때)</summary>
    internal static SfxSidecar Undetected(string source) => For(source) with { Producer = "" };

    /// <summary>찾은 영역을 상자만 그려 둔 기록에 얹음 (그린 상자·결정·결과 블록은 남김)</summary>
    /// <param name="drawn">자리를 찾은 적 없는 기록</param>
    internal static SfxSidecar Found(KoharuManifest found, string source, SfxSidecar drawn) => Detected(found, source, drawn) with
    {
        ManualRegions = drawn.ManualRegions, DismissedRegionIds = drawn.DismissedRegionIds, ResolvedRegions = drawn.ResolvedRegions, Blocks = drawn.Blocks,
    };

    /// <summary>새 감지로 기록을 지음 (Carrot pageWorkflowOcr: 영역 = 효과음 영역, 고친 상자·손 상자·완료·삭제·결과 블록은 비움)</summary>
    /// <param name="found">Koharu 효과음 영역 (쪽 px)</param>
    /// <param name="source">원고 경로</param>
    /// <param name="old">이 쪽의 옛 기록 ('효과음 다시 찾기'), 없으면 null — 지운 조각과 Off만 물려받음</param>
    /// <returns>판 3 기록</returns>
    internal static SfxSidecar Detected(KoharuManifest found, string source, SfxSidecar? old) => For(source) with
    {
        Regions = [.. found.Effects.Select(e => new SfxRegion(e.RegionId,
            SfxBox.FromPixels(e.Box[0], e.Box[1], e.Box[2], e.Box[3], found.Width, found.Height), e.Confidence, [.. e.SourceDetectionIds]))],
        ErasePatches = old?.ErasePatches ?? [],
        Off = old?.Off ?? false,
    };

    /// <summary>대사에서 뺄 효과음 자리 — 유효 상자(고친 상자로 바꾼 감지 영역 + 손 상자)에서 삭제한 것을 뺌 (Carrot resolveEffectiveSoundEffectReviewRegions)</summary>
    /// <returns>0~1000 상자 (감지 영역 차례, 그 뒤 손 상자)</returns>
    internal IReadOnlyList<Rect2d> SplitBoxes()
    {
        var dismissed = DismissedRegionIds.ToHashSet(StringComparer.Ordinal);
        var overrides = new Dictionary<string, SfxBox>(StringComparer.Ordinal);
        foreach (var o in RegionOverrides) overrides[o.RegionId] = o.Box;   // 같은 영역을 두 번 고쳤으면 뒤의 것
        var boxes = new List<Rect2d>();
        foreach (var g in Regions)
            if (!dismissed.Contains(g.Id)) boxes.Add((overrides.GetValueOrDefault(g.Id) ?? g.Box).ToRect2d());
        foreach (var m in ManualRegions)
            if (!dismissed.Contains(m.Id)) boxes.Add(m.Box.ToRect2d());
        return boxes;
    }

    /// <summary>이 기록이 그 원고의 것인지 (ResultOwner 규칙: 같은 경로면 같은 쪽, 다르면 이름·길이·지문)</summary>
    /// <returns>같은 원고면 true</returns>
    public bool BelongsTo(string file) => new ResultOwner(Source, SrcLen, default, SrcHash).MatchesSource(file);

    /// <summary>기록을 그대로 씀 (임시 파일 뒤 바꿔치기)</summary>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="record">쓸 기록</param>
    /// <exception cref="IOException">못 씀</exception>
    internal static void Write(string outPath, SfxSidecar record) =>
        ImgIo.WriteAllTextAtomic(JsonPathFor(outPath), JsonSerializer.Serialize(record));

    /// <summary>이 원고의 효과음 기록을 읽음</summary>
    /// <returns>기록, 없거나 남의 것·판 3이 아니면 null</returns>
    /// <exception cref="IOException">다른 프로그램이 쥐어 끝내 못 읽음, 잠금이 아닌 까닭으로 못 읽음</exception>
    /// <exception cref="InvalidDataException">이 원고의 기록인데 깨짐</exception>
    public static SfxSidecar? Load(string outPath, string source) =>
        Load(JsonPathFor(outPath), source, RetouchSidecar.LockRetries, RetouchSidecar.LockWaitMs);

    /// <summary>경로를 직접 받아 기록을 읽음 (쥐인 파일은 잠깐 기다렸다 다시 읽음)</summary>
    /// <param name="retries">쥐여 있을 때 다시 읽어 볼 횟수</param>
    /// <param name="waitMs">다시 읽기 전에 쉬는 시간</param>
    /// <returns>기록, 없거나 남의 것·판 3이 아니면 null</returns>
    /// <exception cref="IOException">끝내 쥐여 있음, 잠금이 아닌 까닭으로 못 읽음</exception>
    /// <exception cref="InvalidDataException">이 원고의 기록인데 깨짐</exception>
    internal static SfxSidecar? Load(string json, string source, int retries, int waitMs)
    {
        for (int attempt = 0; ; attempt++)
        {
            string text;
            try
            {
                if (!File.Exists(json)) return null;
                text = File.ReadAllText(json);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                // 32·33 = 공유·잠금 위반, 끝내 안 풀리면 던짐 (없는 셈 치면 다시 감지해 결정·결과를 덮음)
                if (attempt >= retries)
                    throw new IOException(Loc.F($"효과음 기록(.neko 폴더의 {Path.GetFileName(json)})을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 잠시 뒤 다시 해 줘냥."), ex);
                Thread.Sleep(waitMs);
                continue;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }   // 그사이 지워짐은 없는 셈
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 클라우드 전용 파일·권한 등 잠금 아닌 읽기 실패도 던짐
                throw new IOException(Loc.F($"효과음 기록(.neko 폴더의 {Path.GetFileName(json)})을 읽지 못했다냥: {ex.Message}"), ex);
            }
            return Parse(text, json, source);
        }
    }

    /// <summary>기록 글을 풀어 판 3인지·이 원고의 것인지·온전한지 봄</summary>
    /// <returns>기록, 판 3이 아니거나 남의 것이면 null</returns>
    /// <exception cref="InvalidDataException">이 원고의 기록인데 깨짐 (json 아님·빈 칸·빈 원소·파일 이름이 될 id의 꼴·크기 0)</exception>
    private static SfxSidecar? Parse(string text, string json, string source)
    {
        SfxSidecar? r;
        try
        {
            // 판부터 봄 — 이름이 겹친 식자 정보·옛 꼴은 칸의 꼴이 달라도 없는 셈
            using (var doc = JsonDocument.Parse(text))
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(nameof(Version), out var v)
                    || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version != CurrentVersion) return null;
            r = JsonSerializer.Deserialize<SfxSidecar>(text);
        }
        catch (JsonException ex) { throw Broken(json, ex); }
        if (r == null || r.Source == null) throw Broken(json, null);
        // 남의 원고 것은 깨졌어도 없는 셈
        if (!r.BelongsTo(source)) return null;
        if (!Whole(r)) throw Broken(json, null);
        return r;
    }

    /// <summary>칸이 다 온전한지 (손으로 고쳐 빈 칸이 생긴 기록은 깨진 것 — 없는 셈 치면 담긴 결정·그림 자리를 덮음)</summary>
    private static bool Whole(SfxSidecar r) =>
        r.Producer != null && r.SrcHash != null && r.Revision != null
        && r.Regions != null && r.Regions.All(g => g?.Id != null && g.Box != null)
        && r.RegionOverrides != null && r.RegionOverrides.All(o => o?.RegionId != null && o.Box != null)
        && r.ManualRegions != null && r.ManualRegions.All(m => m?.Id != null && m.Box != null)
        && r.ResolvedRegions != null && r.ResolvedRegions.All(d => d?.RegionId != null && d.BlockId != null)
        && r.DismissedRegionIds != null && r.DismissedRegionIds.All(id => id != null)
        && r.Blocks != null && r.Blocks.All(b => b != null && FileId(b.Id) && b.RegionId != null && b.Box != null && b.SourceText != null && b.Translation != null && b.Verdict != null && b.Direction != null
            && (b.Layer == null || (b.Layer.SourceText != null && b.Layer.Translation != null)))
        && r.ErasePatches != null && r.ErasePatches.All(p => p != null && FileId(p.Id) && p.W > 0 && p.H > 0 && p.BaseW > 0 && p.BaseH > 0);

    /// <summary>파일 이름에 넣어도 되는 id인지 (영문·숫자·-·_, 1~64자 — 경로 문자 막기)</summary>
    internal static bool FileId(string? id) =>
        id is { Length: > 0 and <= 64 } && id.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');

    /// <summary>깨진 기록의 예외</summary>
    private static InvalidDataException Broken(string json, Exception? inner) =>
        new(Loc.F($"효과음 기록(.neko 폴더의 {Path.GetFileName(json)})이 깨졌다냥 — 지우면 다음 번역 때 새로 짓는다냥."), inner);
}

/// <summary>한 쪽의 효과음·글 파일 자리 (.neko 폴더 + 결과 이름 + 종류) — 그림 파일은 id로 지음</summary>
/// <param name="Dir">.neko 폴더</param>
/// <param name="Stem">결과 이름 (확장자 없음)</param>
/// <param name="Kind">파일 이름에 끼는 종류 — 효과음 sfx, 제목·그림 속 글 text</param>
internal readonly record struct SfxFiles(string Dir, string Stem, string Kind = "sfx")
{
    private const string BaseTail = ".base.png";

    /// <summary>기록</summary>
    internal string Json => Path.Combine(Dir, $"{Stem}.{Kind}.json");

    /// <summary>지운 조각 (BGRA)</summary>
    internal string Erase(string id) => Path.Combine(Dir, $"{Stem}.{Kind}-erase-{id}.png");

    /// <summary>결과 블록의 생성 그림 (BGRA)</summary>
    internal string Layer(string blockId) => Path.Combine(Dir, $"{Stem}.{Kind}-layer-{blockId}.png");

    /// <summary>결과 파일의 효과음·글 파일 자리</summary>
    /// <param name="kind">종류 (기본은 효과음)</param>
    internal static SfxFiles ForOut(string outPath, string kind = "sfx") =>
        new(Path.Combine(Path.GetDirectoryName(outPath)!, ".neko"), Path.GetFileNameWithoutExtension(outPath), kind);

    /// <summary>식자 전 원고(<c>&lt;이름&gt;.base.png</c>) 옆의 효과음·글 파일 자리</summary>
    /// <param name="kind">종류 (기본은 효과음)</param>
    /// <returns>자리, 이름이 .base.png로 안 끝나면 null</returns>
    internal static SfxFiles? Beside(string basePath, string kind = "sfx")
    {
        var name = Path.GetFileName(basePath);
        var dir = Path.GetDirectoryName(basePath);
        if (string.IsNullOrEmpty(dir) || !name.EndsWith(BaseTail, StringComparison.OrdinalIgnoreCase)) return null;
        return new SfxFiles(dir, name[..^BaseTail.Length], kind);
    }
}
