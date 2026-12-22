using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 창·배지가 보는 후보 하나</summary>
/// <param name="RegionId">감지 영역 id 또는 그린 영역 id</param>
/// <param name="Box">유효 상자 (고친 상자가 있으면 그 상자)</param>
/// <param name="Confidence">감지 점수 (그린 영역은 1)</param>
/// <param name="RecognizedText">읽은 글 (고친 상자·그린 영역은 null)</param>
/// <param name="UserTouched">사용자가 상자를 고쳤거나 그렸는지</param>
public sealed record SfxCandidate(string RegionId, SfxBox Box, double Confidence, string? RecognizedText, bool UserTouched);

/// <summary>대기 후보와 쪽 판 (Carrot resolvePendingSoundEffectReviewRegions·createSoundEffectPageRevision) — 런처 배지·효과음 창·실행이 같이 씀</summary>
public static class SfxPending
{
    /// <summary>교집합 ÷ 후보 넓이가 이 값 이상이면 숨김</summary>
    internal const double RegionHideRatio = 0.16;
    /// <summary>교집합 ÷ 블록 넓이가 이 값 이상이면 숨김</summary>
    internal const double BlockHideRatio = 0.4;

    /// <summary>유효 영역 — 감지 영역(고친 상자면 그 상자, 판독은 버림) + 그린 영역</summary>
    /// <returns>감지 영역 차례, 그 뒤 그린 영역 (삭제·확정도 그대로 듦)</returns>
    public static IReadOnlyList<SfxCandidate> Effective(SfxSidecar r)
    {
        var overrides = new Dictionary<string, SfxBox>(StringComparer.Ordinal);
        foreach (var o in r.RegionOverrides) overrides[o.RegionId] = o.Box;   // 같은 영역을 두 번 고쳤으면 뒤의 것
        var list = new List<SfxCandidate>();
        foreach (var g in r.Regions)
            list.Add(overrides.TryGetValue(g.Id, out var box)
                ? new SfxCandidate(g.Id, box, g.Confidence, null, true)
                : new SfxCandidate(g.Id, g.Box, g.Confidence, g.RecognizedText, false));
        foreach (var m in r.ManualRegions) list.Add(new SfxCandidate(m.Id, m.Box, 1, null, true));
        return list;
    }

    /// <summary>대기 후보 — 유효 영역에서 삭제·확정을 빼고, 손대지 않은 후보는 대사 블록과 겹치면 숨김</summary>
    /// <param name="nonSfxBlocks">효과음이 아닌 식자 블록의 상자 (0~1000)</param>
    /// <returns>창에 보이고 배지가 세는 후보</returns>
    public static IReadOnlyList<SfxCandidate> Of(SfxSidecar r, IReadOnlyList<SfxBox> nonSfxBlocks)
    {
        var gone = r.DismissedRegionIds.ToHashSet(StringComparer.Ordinal);
        foreach (var d in r.ResolvedRegions) gone.Add(d.RegionId);
        return [.. Effective(r).Where(c => !gone.Contains(c.RegionId) && (c.UserTouched || !nonSfxBlocks.Any(b => Hides(c.Box, b))))];
    }

    /// <summary>후보가 블록에 숨는지 (Carrot: 교집합이 있고 후보 몫 0.16 이상이거나 블록 몫 0.4 이상)</summary>
    internal static bool Hides(SfxBox c, SfxBox b)
    {
        double iw = Math.Min(c.X + c.W, b.X + b.W) - Math.Max(c.X, b.X), ih = Math.Min(c.Y + c.H, b.Y + b.H) - Math.Max(c.Y, b.Y);
        if (iw <= 0 || ih <= 0) return false;
        double inter = iw * ih;
        return inter / Math.Max(1, c.W * c.H) >= RegionHideRatio || inter / Math.Max(1, b.W * b.H) >= BlockHideRatio;
    }

    /// <summary>식자 정보의 대사 블록 상자를 0~1000으로 바꿈 (효과음 블록은 뺌)</summary>
    /// <returns>상자들, 식자 정보가 없으면 빈 목록</returns>
    public static IReadOnlyList<SfxBox> DialogueBoxes(LetterSidecar? sc)
    {
        if (sc == null) return [];
        double w = Math.Max(1, sc.SrcW), h = Math.Max(1, sc.SrcH);
        return [.. sc.Blocks.Where(b => !b.Sfx).Select(b => new SfxBox(b.X1 * 1000.0 / w, b.Y1 * 1000.0 / h, (b.X2 - b.X1) * 1000.0 / w, (b.Y2 - b.Y1) * 1000.0 / h))];
    }

    /// <summary>식자 정보의 보이는 대사 블록 상자 (효과음·숨긴 블록은 뺌) — 글 후보를 가리는 대사 (창에서 보낸 글이 숨긴 대사는 안 가림)</summary>
    /// <returns>상자들 (0~1000), 식자 정보가 없으면 빈 목록</returns>
    internal static IReadOnlyList<SfxBox> ShownDialogueBoxes(LetterSidecar? sc) =>
        DialogueBoxes(sc == null ? null : sc with { Blocks = [.. sc.Blocks.Where(b => !b.Hidden)] });

    /// <summary>한 쪽의 대기 후보 (기록과 식자 정보를 읽음)</summary>
    /// <returns>대기 후보, 기록이 없으면 빈 목록</returns>
    /// <exception cref="IOException">기록을 못 읽음</exception>
    /// <exception cref="InvalidDataException">기록이 깨짐</exception>
    public static IReadOnlyList<SfxCandidate> OfPage(string outPath, string source)
    {
        var r = SfxSidecar.Load(outPath, source);
        return r == null ? [] : Of(r, DialogueBoxes(LetterOf(outPath, source)));
    }

    /// <summary>이 원고의 식자 정보 (없거나 남의 것이면 null)</summary>
    internal static LetterSidecar? LetterOf(string outPath, string source) =>
        LetterSidecar.LoadRecord(outPath) is { } sc && sc.BelongsTo(source) ? sc : null;

    /// <summary>쪽 판 — 식자 정보·식자 전 원고·검열 제거 전 원고·마스크 기록·효과음 기록(판 칸은 뺌)·글 기록(있을 때만)으로 지은 지문</summary>
    /// <remarks>볼 때마다 셈하고 기록에 적지 않음. 창을 연 때와 [시작] 때의 값이 다르면 그사이 쪽이 바뀐 것 (작업 끝 제목 걸음이 쓴 글 기록 포함)</remarks>
    /// <returns><c>page-v1:</c> + SHA-256</returns>
    public static string Revision(string outPath)
    {
        var parts = new StringBuilder()
            .Append("letter:").Append(ContentOf(LetterSidecar.JsonPathFor(outPath), null)).Append('\n')
            .Append("base:").Append(StampOf(LetterSidecar.BasePathFor(outPath))).Append('\n')
            .Append("pre:").Append(StampOf(MaskSidecar.PrePathFor(outPath))).Append('\n')
            .Append("mask:").Append(ContentOf(MaskSidecar.JsonPathFor(outPath), null)).Append('\n')
            .Append("sfx:").Append(ContentOf(SfxSidecar.JsonPathFor(outPath), nameof(SfxSidecar.Revision)));
        // 글 기록은 있을 때만 셈 (없으면 판에 안 듦)
        var text = TextSidecar.JsonPathFor(outPath);
        if (File.Exists(text)) parts.Append('\n').Append("text:").Append(ContentOf(text, null));
        return "page-v1:" + Hex(Encoding.UTF8.GetBytes(parts.ToString()));
    }

    /// <summary>그림 파일의 길이와 고친 때 (없으면 -, 못 보면 ?)</summary>
    private static string StampOf(string path)
    {
        try
        {
            var f = new FileInfo(path);
            return f.Exists ? $"{f.Length}:{f.LastWriteTimeUtc.Ticks}" : "-";
        }
        catch { return "?"; }
    }

    /// <summary>json 파일 내용의 지문 (없으면 -, 못 읽으면 ?)</summary>
    /// <param name="blank">비우고 셈할 칸 이름, 없으면 null</param>
    private static string ContentOf(string path, string? blank)
    {
        try
        {
            if (!File.Exists(path)) return "-";
            var bytes = File.ReadAllBytes(path);
            if (blank != null)
                try
                {
                    // 그 칸만 다른 기록은 같은 판
                    if (JsonNode.Parse(bytes) is JsonObject o && o.ContainsKey(blank)) { o[blank] = ""; bytes = Encoding.UTF8.GetBytes(o.ToJsonString()); }
                }
                catch (JsonException) { /* 깨진 기록은 글 그대로 셈 */ }
            return Hex(bytes);
        }
        catch { return "?"; }
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
