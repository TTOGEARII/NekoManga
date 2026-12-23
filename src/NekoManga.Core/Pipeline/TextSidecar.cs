using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NekoManga.Core.Pipeline;

/// <summary>글 종류 — 기록에 적히는 값</summary>
public static class TextKind
{
    /// <summary>작품·권 제목, 표지 로고</summary>
    public const string Title = "title";
    /// <summary>그림 속 글</summary>
    public const string Art = "art";

    /// <summary>입력: 종류 / 반환: 화면 이름 (제목, 그 밖은 그림 속 글)</summary>
    public static string Shown(string kind) => kind == Title ? Loc.T("제목") : Loc.T("그림 속 글");
}

/// <summary>제목 묶음의 한 조각 — 묶음 안 글 상자 하나와 거기서 읽은 글 (번역 요청에 힌트로 보냄)</summary>
/// <param name="Box">쪽을 0~1000으로 잰 상자</param>
/// <param name="Text">그 상자에서 읽은 글</param>
public sealed record TextRegionHint(SfxBox Box, string Text);

/// <summary>글 후보 하나 (작업이 찾았거나 사용자가 그림) — 고침은 따로 (<see cref="TextSidecar.RegionOverrides"/>·<see cref="TextSidecar.KindOverrides"/>)</summary>
/// <param name="Id">기록 안 id — 찾은 것은 T001…, 손 상자는 TM001…</param>
/// <param name="Kind"><see cref="TextKind"/></param>
/// <param name="Box">상자 (0~1000)</param>
/// <param name="RecognizedText">읽은 글, 없으면 빈 글</param>
/// <param name="Origin">온 곳 (찾은 까닭·옮겨 온 효과음 id 등), 없으면 빈 글</param>
/// <param name="Auto">이번 작업이 자동으로 보내려고 고른 것</param>
/// <param name="TitlePage">제목 쪽에서 찾은 것</param>
/// <param name="Hints">제목 묶음의 조각들 (그림 속 글 후보는 제 상자·글 하나), 없으면 null</param>
public sealed record TextRegion(string Id, string Kind, SfxBox Box, string RecognizedText = "", string Origin = "", bool Auto = false, bool TitlePage = false,
    IReadOnlyList<TextRegionHint>? Hints = null);

/// <summary>사용자가 고친 후보의 종류</summary>
public sealed record TextKindOverride(string RegionId, string Kind, DateTime UpdatedAt);

/// <summary>번역·그림이 끝난 후보 → 결과 블록</summary>
/// <param name="Auto">작업이 자동으로 보낸 것 (창에서 보냈으면 false)</param>
/// <param name="Target">결과를 넣은 목표 언어 (빈 값은 이 칸이 없던 옛 결과 — 기록의 <see cref="TextSidecar.Target"/>을 따름)</param>
public sealed record TextResolved(string RegionId, string BlockId, bool Auto, DateTime ResolvedAt, string Target = "");

/// <summary>거절·실패한 상자 — 다음 작업이 자동으로 다시 보내지 않음</summary>
public sealed record TextRefusal(SfxBox Box, string Reason, DateTime At);

/// <summary>창에서 보낸 글에 가려 숨긴 대사 (되돌리면 되살림)</summary>
public sealed record TextHiddenDialogue(string BlockId, SfxBox Box, string SourceText);

/// <summary>효과음으로 옮긴 글 후보 — [초기화]가 되돌리려고 적음 (효과음 기록에는 온 곳 칸이 없음)</summary>
/// <param name="RegionId">옮긴 글 후보 id (지운 표시로 남음)</param>
/// <param name="SfxRegionId">그때 지은 효과음 그린 영역 id (manual-…)</param>
public sealed record TextSfxMove(string RegionId, string SfxRegionId);

/// <summary>사용자가 손으로 넣은 번역 — 있으면 보낼 때 ChatGPT 번역을 건너뛰고 이 글로 그림</summary>
/// <param name="RegionId">후보 id</param>
/// <param name="Text">번역 글</param>
public sealed record TextUserTranslation(string RegionId, string Text, DateTime UpdatedAt)
{
    /// <summary>글의 길이 한도 (Codex 번역의 한도와 같음)</summary>
    public const int MaxChars = 300;

    /// <summary>입력: 적은 글 / 반환: 앞뒤 빈칸을 떼고 한도까지 자른 글, 비었으면 null</summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim();
        if (t.Length <= MaxChars) return t;
        // 한도에 걸친 짝 글자는 통째로 뺌
        int cut = char.IsHighSurrogate(t[MaxChars - 1]) ? MaxChars - 1 : MaxChars;
        return t[..cut].TrimEnd();
    }
}

/// <summary>제목·그림 속 글 기록 판 1: <c>.neko\&lt;이름&gt;.text.json</c> — 후보·고친 상자와 종류·뺀 것·끝난 것·결과 블록·지운 조각·거절·숨긴 대사·효과음으로 옮긴 것</summary>
/// <remarks>효과음 기록(<see cref="SfxSidecar"/>)을 본뜨되 파일은 따로 둠 (효과음 기록의 판·Off·다시 찾기가 글 결과를 건드리지 않게). 식자 정보와도 따로.
/// 주인은 효과음 기록과 같은 규칙에, 같은 경로라도 원고 내용(지문)이 바뀌었으면 남의 것 (끝난 제목이 다른 그림의 자리에 얹히지 않게).
/// 없음·남의 것·판이 다른 json은 없는 셈, 이 원고의 것인데 깨졌거나 끝내 쥐여 있으면 던짐</remarks>
public sealed record TextSidecar
{
    /// <summary>지금 판</summary>
    public const int CurrentVersion = 1;
    /// <summary>파일 이름에 끼는 종류 (<see cref="SfxFiles"/>)</summary>
    internal const string FilesKind = "text";
    /// <summary>찾은 후보 id의 머리 (T001…)</summary>
    internal const string FoundIdHead = "T";
    /// <summary>손 상자 id의 머리 (TM001…)</summary>
    internal const string ManualIdHead = "TM";
    /// <summary>옛 후보의 id를 이어받는 겹침(IoU)의 하한</summary>
    internal const double ReuseIou = 0.5;

    /// <summary>판 (1이 아니면 이 기록이 아님)</summary>
    public int Version { get; init; }
    /// <summary>원고 경로 (주인)</summary>
    public string Source { get; init; } = "";
    /// <summary>원고 바이트 길이 (주인)</summary>
    public long SrcLen { get; init; }
    /// <summary>원고 지문 (주인, ResultOwner.HashOf)</summary>
    public string SrcHash { get; init; } = "";
    /// <summary>작업이 찾은 후보</summary>
    public IReadOnlyList<TextRegion> Regions { get; init; } = [];
    /// <summary>손 상자·효과음에서 옮긴 것</summary>
    public IReadOnlyList<TextRegion> ManualRegions { get; init; } = [];
    /// <summary>사용자가 고친 후보의 상자</summary>
    public IReadOnlyList<SfxRegionOverride> RegionOverrides { get; init; } = [];
    /// <summary>사용자가 고친 후보의 종류</summary>
    public IReadOnlyList<TextKindOverride> KindOverrides { get; init; } = [];
    /// <summary>뺀 후보</summary>
    public IReadOnlyList<string> DismissedRegionIds { get; init; } = [];
    /// <summary>끝난 후보</summary>
    public IReadOnlyList<TextResolved> ResolvedRegions { get; init; } = [];
    /// <summary>결과 블록</summary>
    public IReadOnlyList<SfxBlock> Blocks { get; init; } = [];
    /// <summary>원문을 지운 조각 (쌓인 차례)</summary>
    public IReadOnlyList<SfxErasePatch> ErasePatches { get; init; } = [];
    /// <summary>거절·실패한 상자</summary>
    public IReadOnlyList<TextRefusal> Refused { get; init; } = [];
    /// <summary>숨긴 대사</summary>
    public IReadOnlyList<TextHiddenDialogue> HiddenDialogue { get; init; } = [];
    /// <summary>효과음으로 옮긴 후보 (이 칸이 없는 옛 기록은 빈 목록)</summary>
    public IReadOnlyList<TextSfxMove> SfxMoves { get; init; } = [];
    /// <summary>손으로 넣은 번역 (이 칸이 없는 옛 기록은 빈 목록)</summary>
    public IReadOnlyList<TextUserTranslation> UserTranslations { get; init; } = [];
    /// <summary>번역본 가져오기 작업이 켬 — 글을 얹지 않음 (파일은 둠)</summary>
    public bool Off { get; init; }
    /// <summary>마지막으로 결과를 넣은 목표 언어 — 결과마다의 언어가 없는 옛 결과가 따름 (빈 값은 이 칸이 없던 옛 기록 — 지금 목표 언어와 같은 것으로 봄)</summary>
    public string Target { get; init; } = "";

    /// <summary>얹을 결과(블록·지운 조각)가 있는지 — 꺼진 기록은 없는 셈</summary>
    [JsonIgnore]
    public bool HasLayers => !Off && (Blocks.Count > 0 || ErasePatches.Count > 0);

    /// <summary>결과 파일에 대응하는 글 기록(json) 경로</summary>
    public static string JsonPathFor(string outPath) => SfxFiles.ForOut(outPath, FilesKind).Json;

    /// <summary>그 원고의 빈 기록 (판 1, 주인 칸만)</summary>
    internal static TextSidecar For(string source)
    {
        string full; try { full = Path.GetFullPath(source); } catch { full = source; }
        return new TextSidecar
        {
            Version = CurrentVersion,
            Source = full, SrcLen = MaskSidecar.LengthOf(source), SrcHash = ResultOwner.HashOf(source),
        };
    }

    /// <summary>이 기록이 그 원고의 것인지 (ResultOwner 규칙 + 같은 경로여도 지문이 달라졌으면 아님)</summary>
    /// <remarks>경로·이름·길이를 먼저 보고 원고 지문은 그다음에 한 번만 냄 (그리는 길이 식자마다 읽음)</remarks>
    /// <returns>같은 원고면 true</returns>
    public bool BelongsTo(string file)
    {
        // 경로가 다르고 이름·길이도 다르면 남의 것
        if (!MaskSidecar.SameSource(Source, SrcLen, file)) return false;
        // 지문 없는 기록은 경로·이름·길이까지만 봄
        if (string.IsNullOrEmpty(SrcHash)) return true;
        // 같은 경로로 이어 쓰는 원고도 내용이 바뀌었으면 남의 것 (지금 못 내면 견줄 것이 없음)
        var now = ResultOwner.HashOf(file);
        return now.Length == 0 || string.Equals(now, SrcHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>두 상자(0~1000)의 겹침 비율 — 교집합 ÷ 합집합</summary>
    /// <returns>0~1, 겹치지 않거나(변만 닿아도) 넓이가 없으면 0</returns>
    internal static double Iou(SfxBox a, SfxBox b)
    {
        double iw = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X), ih = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
        if (iw <= 0 || ih <= 0) return 0;
        double inter = iw * ih, union = a.W * a.H + b.W * b.H - inter;
        return union > 0 ? inter / union : 0;
    }

    /// <summary>머리말 뒤에 수만 붙은 id 가운데 가장 큰 수 (T001이면 1, TM001은 T 쪽에서 안 셈)</summary>
    private static int MaxNumber(string head, IEnumerable<string> ids)
    {
        int max = 0;
        foreach (var id in ids)
            if (id != null && id.Length > head.Length && id.StartsWith(head, StringComparison.Ordinal)
                && int.TryParse(id.AsSpan(head.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n > max) max = n;
        return max;
    }

    /// <summary>번호로 id를 지음 (세 자리 이상)</summary>
    private static string IdOf(string head, int number) => head + number.ToString("000", CultureInfo.InvariantCulture);

    /// <summary>쓰인 id 다음 번호의 새 id (머리말은 <see cref="FoundIdHead"/>·<see cref="ManualIdHead"/>)</summary>
    /// <param name="used">이미 쓰인 id들 — 다른 머리말의 것은 안 셈</param>
    internal static string NextId(string head, IEnumerable<string> used) => IdOf(head, MaxNumber(head, used) + 1);

    /// <summary>이번 작업이 찾은 후보로 기록을 다시 지음 — 옛 후보와 같은 종류(손댄 안 끝난 후보는 종류 상관없이)이고 상자 IoU ≥ ReuseIou면 옛 id를 이어받고, 나머지는 새 id(T001…)</summary>
    /// <remarks>이어받은 후보의 고침·뺀 표시·효과음으로 옮긴 것은 남고 사라진 후보의 것은 버림. 끝난 후보(끝난 표시가 있는 것)는 못 찾아도 옛 자리에 그 고침과 함께 남음.
    /// 손 상자·결과·지운 조각·거절·숨긴 대사·Off·Target은 그대로.
    /// 새 번호는 결과가 가리키는 번호 뒤로 이음 (사라진 후보의 결과가 남아 있으므로 그 번호를 새 후보에 주면 새 후보가 끝난 것으로 보임).
    /// Auto·TitlePage·Hints는 이번에 찾은 값 (못 찾아 옛 자리에 남긴 끝난 후보는 옛 값). 같은 것을 또 찾으면 같은 기록이 됨 (러너가 옛 것과 견줘 다를 때만 씀)</remarks>
    /// <param name="old">이 쪽의 옛 기록 (주인이 맞는 것), 없으면 null</param>
    /// <param name="source">원고 경로 (주인 칸을 이 원고로 새로 적음)</param>
    /// <param name="found">이번에 찾은 후보 (id는 무시)</param>
    internal static TextSidecar WithFound(TextSidecar? old, string source, IReadOnlyList<TextRegion> found)
    {
        var reused = Reuse(old, found);
        int n = old == null ? 0 : MaxNumber(FoundIdHead, old.Regions.Select(g => g.Id).Concat(old.ManualRegions.Select(m => m.Id))
            .Concat(old.ResolvedRegions.Select(d => d.RegionId)).Concat(old.Blocks.Select(b => b.RegionId)));
        var regions = new List<TextRegion>(found.Count);
        for (int i = 0; i < found.Count; i++) regions.Add(found[i] with { Id = reused[i] ?? IdOf(FoundIdHead, ++n) });
        // 끝난 후보는 이번에 못 찾아도 옛 자리에 그대로 남김 (번역기가 끝난 자리를 비켜 두어 안 찾아짐 — 지우면 창이 그 결과를 못 되돌림)
        if (old != null)
        {
            var finished = old.ResolvedRegions.Select(d => d.RegionId).ToHashSet(StringComparer.Ordinal);
            var present = regions.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
            for (int i = 0; i < old.Regions.Count; i++)
                if (finished.Contains(old.Regions[i].Id) && !present.Contains(old.Regions[i].Id)) regions.Insert(Math.Min(i, regions.Count), old.Regions[i]);
        }
        var record = For(source) with { Regions = regions };
        if (old == null) return record;

        // 사라진 후보의 고침·뺀 표시는 버림
        var alive = regions.Select(g => g.Id).Concat(old.ManualRegions.Select(m => m.Id)).ToHashSet(StringComparer.Ordinal);
        return record with
        {
            ManualRegions = old.ManualRegions,
            RegionOverrides = [.. old.RegionOverrides.Where(o => alive.Contains(o.RegionId))],
            KindOverrides = [.. old.KindOverrides.Where(k => alive.Contains(k.RegionId))],
            DismissedRegionIds = [.. old.DismissedRegionIds.Where(alive.Contains)],
            ResolvedRegions = old.ResolvedRegions,
            Blocks = old.Blocks,
            ErasePatches = old.ErasePatches,
            Refused = old.Refused,
            HiddenDialogue = old.HiddenDialogue,
            SfxMoves = [.. old.SfxMoves.Where(m => alive.Contains(m.RegionId))],
            UserTranslations = [.. old.UserTranslations.Where(u => alive.Contains(u.RegionId))],
            Off = old.Off,
            Target = old.Target,
        };
    }

    /// <summary>찾은 후보마다 이어받을 옛 id를 정함 — 같은 종류이고 IoU ≥ ReuseIou인 쌍을 더 겹친 것부터 짝지은 뒤,
    /// 짝 없는 옛 후보 가운데 사용자가 손댄 것(뺌·상자·종류 고침·효과음으로 옮김·손으로 넣은 번역)은 안 끝났으면 종류와 상관없이 같은 규칙으로 짝지음 (옛 id는 한 번만)</summary>
    /// <param name="old">옛 기록, 없으면 null</param>
    /// <param name="found">이번에 찾은 후보</param>
    /// <returns>찾은 후보와 같은 차례의 id, 이어받을 것이 없으면 null</returns>
    internal static string?[] Reuse(TextSidecar? old, IReadOnlyList<TextRegion> found)
    {
        var ids = new string?[found.Count];
        if (old == null) return ids;
        var taken = new HashSet<int>();
        Pair(old.Regions, found, ids, taken, (f, o) => f.Kind == o.Kind);
        // 제목 쪽 판정이 바뀌어 종류가 달라져도 손댄 후보의 표시가 안 버려지게 (끝난 후보는 옛 자리에 남으니 뺌)
        var marked = old.DismissedRegionIds.Concat(old.RegionOverrides.Select(o => o.RegionId)).Concat(old.KindOverrides.Select(k => k.RegionId))
            .Concat(old.SfxMoves.Select(m => m.RegionId)).Concat(old.UserTranslations.Select(u => u.RegionId))
            .Except(old.ResolvedRegions.Select(d => d.RegionId), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        Pair(old.Regions, found, ids, taken, (_, o) => marked.Contains(o.Id));
        return ids;
    }

    /// <summary>짝 없는 찾은 후보와 안 쓴 옛 후보 가운데 조건에 맞고 IoU ≥ ReuseIou인 쌍을 더 겹친 것부터 짝지음</summary>
    /// <param name="ids">찾은 후보마다 이어받은 id (채움)</param>
    /// <param name="taken">이미 쓴 옛 후보의 차례 (채움)</param>
    /// <param name="fits">찾은 후보와 옛 후보가 짝이 될 수 있는지</param>
    private static void Pair(IReadOnlyList<TextRegion> old, IReadOnlyList<TextRegion> found, string?[] ids, HashSet<int> taken, Func<TextRegion, TextRegion, bool> fits)
    {
        var pairs = new List<(double Iou, int Found, int Old)>();
        for (int i = 0; i < found.Count; i++)
            for (int j = 0; j < old.Count; j++)
            {
                if (!fits(found[i], old[j])) continue;
                double iou = Iou(found[i].Box, old[j].Box);
                if (iou >= ReuseIou) pairs.Add((iou, i, j));
            }
        foreach (var (_, i, j) in pairs.OrderByDescending(p => p.Iou).ThenBy(p => p.Found).ThenBy(p => p.Old))
            if (ids[i] == null && taken.Add(j)) ids[i] = old[j].Id;
    }

    /// <summary>기록을 그대로 씀 (임시 파일 뒤 바꿔치기)</summary>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="record">쓸 기록</param>
    /// <exception cref="IOException">못 씀</exception>
    internal static void Write(string outPath, TextSidecar record) =>
        ImgIo.WriteAllTextAtomic(JsonPathFor(outPath), JsonSerializer.Serialize(record));

    /// <summary>이 원고의 글 기록을 읽음</summary>
    /// <returns>기록, 없거나 남의 것(원고 내용이 바뀐 것 포함)·판 1이 아니면 null</returns>
    /// <exception cref="IOException">다른 프로그램이 쥐어 끝내 못 읽음, 잠금이 아닌 까닭으로 못 읽음</exception>
    /// <exception cref="InvalidDataException">이 원고의 기록인데 깨짐</exception>
    public static TextSidecar? Load(string outPath, string source) =>
        Load(JsonPathFor(outPath), source, RetouchSidecar.LockRetries, RetouchSidecar.LockWaitMs);

    /// <summary>경로를 직접 받아 기록을 읽음 (쥐인 파일은 잠깐 기다렸다 다시 읽음)</summary>
    /// <param name="retries">쥐여 있을 때 다시 읽어 볼 횟수</param>
    /// <param name="waitMs">다시 읽기 전에 쉬는 시간</param>
    /// <returns>기록, 없거나 남의 것·판 1이 아니면 null</returns>
    /// <exception cref="IOException">끝내 쥐여 있음, 잠금이 아닌 까닭으로 못 읽음</exception>
    /// <exception cref="InvalidDataException">이 원고의 기록인데 깨짐</exception>
    internal static TextSidecar? Load(string json, string source, int retries, int waitMs)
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
                // 32·33 = 공유·잠금 위반, 끝내 안 풀리면 던짐 (없는 셈 치면 다시 찾아 끝난 제목을 덮음)
                if (attempt >= retries)
                    throw new IOException(Loc.F($"제목·글 기록(.neko 폴더의 {Path.GetFileName(json)})을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 잠시 뒤 다시 해 줘냥."), ex);
                Thread.Sleep(waitMs);
                continue;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }   // 그사이 지워짐은 없는 셈
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 클라우드 전용 파일·권한 등 잠금 아닌 읽기 실패도 던짐
                throw new IOException(Loc.F($"제목·글 기록(.neko 폴더의 {Path.GetFileName(json)})을 읽지 못했다냥: {ex.Message}"), ex);
            }
            return Parse(text, json, source);
        }
    }

    /// <summary>기록 글을 풀어 판 1인지·이 원고의 것인지·온전한지 봄</summary>
    /// <returns>기록, 판 1이 아니거나 남의 것이면 null</returns>
    /// <exception cref="InvalidDataException">이 원고의 기록인데 깨짐 (json 아님·빈 칸·빈 원소·파일 이름이 될 id의 꼴·크기 0)</exception>
    private static TextSidecar? Parse(string text, string json, string source)
    {
        TextSidecar? r;
        try
        {
            // 판부터 봄 — 이름이 겹친 다른 기록·옛 꼴은 칸의 꼴이 달라도 없는 셈
            using (var doc = JsonDocument.Parse(text))
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(nameof(Version), out var v)
                    || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int version) || version != CurrentVersion) return null;
            r = JsonSerializer.Deserialize<TextSidecar>(text);
        }
        catch (JsonException ex) { throw Broken(json, ex); }
        if (r == null || r.Source == null) throw Broken(json, null);
        // 남의 원고 것은 깨졌어도 없는 셈
        if (!r.BelongsTo(source)) return null;
        if (!Whole(r)) throw Broken(json, null);
        return r;
    }

    /// <summary>칸이 다 온전한지 (손으로 고쳐 빈 칸이 생긴 기록은 깨진 것 — 없는 셈 치면 담긴 결정·그림 자리를 덮음)</summary>
    private static bool Whole(TextSidecar r) =>
        r.SrcHash != null
        && r.Regions != null && r.Regions.All(WholeRegion)
        && r.ManualRegions != null && r.ManualRegions.All(WholeRegion)
        && r.RegionOverrides != null && r.RegionOverrides.All(o => o?.RegionId != null && o.Box != null)
        && r.KindOverrides != null && r.KindOverrides.All(k => k?.RegionId != null && k.Kind != null)
        && r.DismissedRegionIds != null && r.DismissedRegionIds.All(id => id != null)
        && r.ResolvedRegions != null && r.ResolvedRegions.All(d => d?.RegionId != null && d.BlockId != null)
        && r.Blocks != null && r.Blocks.All(b => b != null && SfxSidecar.FileId(b.Id) && b.RegionId != null && b.Box != null && b.SourceText != null && b.Translation != null && b.Verdict != null && b.Direction != null
            && (b.Layer == null || (b.Layer.SourceText != null && b.Layer.Translation != null)))
        && r.ErasePatches != null && r.ErasePatches.All(p => p != null && SfxSidecar.FileId(p.Id) && p.W > 0 && p.H > 0 && p.BaseW > 0 && p.BaseH > 0)
        && r.Refused != null && r.Refused.All(f => f?.Box != null && f.Reason != null)
        && r.HiddenDialogue != null && r.HiddenDialogue.All(h => h?.BlockId != null && h.Box != null && h.SourceText != null)
        && r.SfxMoves != null && r.SfxMoves.All(m => m?.RegionId != null && m.SfxRegionId != null)
        && r.UserTranslations != null && r.UserTranslations.All(u => u?.RegionId != null && u.Text != null);

    /// <summary>후보의 칸이 다 온전한지 (힌트 조각 포함)</summary>
    private static bool WholeRegion(TextRegion? g) =>
        g?.Id != null && g.Kind != null && g.Box != null && g.RecognizedText != null && g.Origin != null
        && (g.Hints == null || g.Hints.All(h => h?.Box != null && h.Text != null));

    /// <summary>깨진 기록의 예외</summary>
    private static InvalidDataException Broken(string json, Exception? inner) =>
        new(Loc.F($"제목·글 기록(.neko 폴더의 {Path.GetFileName(json)})이 깨졌다냥 — 지우면 다음 번역 때 새로 짓는다냥."), inner);
}
