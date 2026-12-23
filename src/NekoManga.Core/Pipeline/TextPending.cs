namespace NekoManga.Core.Pipeline;

/// <summary>글 창·배지가 보는 후보 하나</summary>
/// <param name="RegionId">후보 id (찾은 것 T001…, 손 상자 TM001…)</param>
/// <param name="Kind"><see cref="TextKind"/> (종류를 고쳤으면 고친 종류)</param>
/// <param name="Box">유효 상자 (고친 상자가 있으면 그 상자)</param>
/// <param name="RecognizedText">읽은 글 (고친 상자는 null)</param>
/// <param name="UserTouched">사용자가 상자를 고쳤거나 그렸는지</param>
/// <param name="Done">번역·그림이 끝났는지</param>
/// <param name="Auto">끝났으면 자동으로 끝냈는지, 안 끝났으면 이번 작업이 자동으로 보내려고 고른 것인지</param>
/// <param name="Refused">거절·실패한 상자와 겹치는지 — 자동으로는 다시 안 보냄</param>
/// <param name="OtherLanguage">끝난 결과를 지금 목표 언어와 다른 언어로 넣었는지 — 창은 안 끝난 것처럼 고르고 셈 (자동으로는 다시 안 보냄)</param>
/// <param name="UserTranslation">사용자가 손으로 넣은 번역 (앞뒤 빈칸 뗌), 없으면 null — 있으면 보낼 때 ChatGPT 번역을 건너뜀</param>
public sealed record TextCandidate(string RegionId, string Kind, SfxBox Box, string? RecognizedText, bool UserTouched, bool Done, bool Auto, bool Refused,
    bool OtherLanguage = false, string? UserTranslation = null);

/// <summary>글 후보 목록 — 글 창·배지·실행이 같이 씀 (효과음의 <see cref="SfxPending"/>과 같은 짜임)</summary>
public static class TextPending
{
    /// <summary>거절 상자와 이 값(IoU) 이상 겹치면 거절된 후보</summary>
    internal const double RefusedIou = 0.5;

    /// <summary>글 후보 — (찾은 것 + 손 상자) − 뺀 것에 상자·종류 고침을 반영하고, 그림 속 글은 안 끝났고 손대지 않았으면 대사 블록과 겹칠 때 숨김</summary>
    /// <remarks>끝난 후보(<see cref="TextCandidate.Done"/>)는 남기고 대사에 덮여도 안 숨김 — 창에서 되돌리거나 다시 보낼 수 있게 (창에서 보내면 겹친 대사가 숨으므로 숨기면 닿을 수 없음).
    /// 제목도 늘 보임. 종류를 고치거나 번역을 손으로 넣은 것은 사용자가 손댄 것이라 숨기지 않음 (<see cref="TextCandidate.UserTouched"/>는 상자를 고치거나 그린 것만)</remarks>
    /// <param name="dialogue">보이는 대사 블록의 상자 (0~1000) — 숨김(Hidden)·효과음(Sfx) 블록은 뺀 것을 넘김</param>
    /// <param name="target">지금 목표 언어 — 주면 다른 언어로 끝난 후보에 표시함, 없으면 안 봄</param>
    /// <returns>찾은 것 차례, 그 뒤 손 상자</returns>
    public static IReadOnlyList<TextCandidate> Of(TextSidecar r, IReadOnlyList<SfxBox> dialogue, string? target = null)
    {
        var gone = r.DismissedRegionIds.ToHashSet(StringComparer.Ordinal);
        var done = new Dictionary<string, TextResolved>(StringComparer.Ordinal);
        foreach (var d in r.ResolvedRegions) done[d.RegionId] = d;   // 같은 후보가 두 번 끝났으면 뒤의 것
        var boxes = new Dictionary<string, SfxBox>(StringComparer.Ordinal);
        foreach (var o in r.RegionOverrides) boxes[o.RegionId] = o.Box;   // 같은 후보를 두 번 고쳤으면 뒤의 것
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var k in r.KindOverrides) kinds[k.RegionId] = k.Kind;
        var typed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var u in r.UserTranslations) typed[u.RegionId] = u.Text;   // 같은 후보에 두 번 넣었으면 뒤의 것

        // 다른 언어 표시는 목표 언어를 줬고 얹히는 기록일 때만 (번역본 가져오기가 꺼 둔 기록은 안 얹힘)
        bool judge = !r.Off && target != null;
        var list = new List<TextCandidate>();
        foreach (var (g, drawn) in r.Regions.Select(g => (g, false)).Concat(r.ManualRegions.Select(g => (g, true))))
        {
            if (gone.Contains(g.Id)) continue;
            bool boxEdited = boxes.TryGetValue(g.Id, out var editedBox), kindEdited = kinds.TryGetValue(g.Id, out var editedKind);
            var box = boxEdited ? editedBox! : g.Box;
            var kind = kindEdited ? editedKind! : g.Kind;
            bool touched = drawn || boxEdited, finished = done.TryGetValue(g.Id, out var resolved);
            var mine = TextUserTranslation.Clean(typed.GetValueOrDefault(g.Id));
            // 그림 속 글은 대사와 겹치면 숨김 — 끝난 것·손댄 것·종류를 고친 것·번역을 손으로 넣은 것·제목은 안 숨김
            if (kind == TextKind.Art && !finished && !touched && !kindEdited && mine == null && dialogue.Any(b => SfxPending.Hides(box, b))) continue;
            // 끝난 것은 자동으로 끝냈는지, 안 끝난 것은 이번 작업이 고른 것인지
            list.Add(new TextCandidate(g.Id, kind, box, boxEdited ? null : g.RecognizedText, touched, finished, finished ? resolved!.Auto : g.Auto,
                r.Refused.Any(f => TextSidecar.Iou(f.Box, box) >= RefusedIou), finished && judge && OtherLanguage(resolved!, r, target!),
                mine));
        }
        return list;
    }

    /// <summary>입력: 끝난 결과·기록·지금 목표 언어 / 반환: 결과를 다른 언어로 넣었는지 (결과의 언어, 없으면 기록의 언어로 봄 — 둘 다 비면 언어 칸이 없던 옛 결과라 같은 언어)</summary>
    private static bool OtherLanguage(TextResolved d, TextSidecar r, string target)
    {
        string lang = string.IsNullOrEmpty(d.Target) ? r.Target : d.Target;
        return !string.IsNullOrEmpty(lang) && !string.Equals(lang, target, StringComparison.OrdinalIgnoreCase);
    }
}
