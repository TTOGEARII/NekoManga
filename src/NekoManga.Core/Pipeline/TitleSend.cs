using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>한 작업에서 자동으로 보낼 제목 묶음의 남은 수 (쪽끼리 같이 씀)</summary>
internal sealed class TitleBudget
{
    /// <summary>한 작업에 자동으로 보낼 상한 (사용자 결정)</summary>
    internal const int PerJob = 6;

    /// <summary>남은 수 — 한 작업에 자동으로 보낼 상한에서 시작함</summary>
    internal int Left = PerJob;
}

/// <summary>한 쪽에서 보낼 제목을 고를 때 보는 것</summary>
/// <param name="Auto">이 작업이 제목을 자동으로 보내는지</param>
/// <param name="MaskOk">보내기 전 가리기를 안 쓰거나 이 쪽의 가림을 확인함</param>
/// <param name="TouchesMask">보낼 상자(쪽 픽셀)가 가린 자리에 닿는지</param>
/// <param name="SfxResults">이 쪽에 얹힐 효과음 결과의 상자 (쪽 픽셀)</param>
/// <param name="EditedDialogue">고치거나 넣은 대사의 상자 (쪽 픽셀)</param>
/// <param name="SkipTitlePage">제목 쪽이면 통째로 비켜 둘지 (설정)</param>
internal sealed record TitleChoice(bool Auto, bool MaskOk, Func<Rect, bool> TouchesMask, IReadOnlyList<Rect> SfxResults, IReadOnlyList<Rect> EditedDialogue,
    bool SkipTitlePage = false);

/// <summary>한 번역 작업의 제목·글 후보 기록 상태 — Codex가 준비된 작업만 (작업마다 하나)</summary>
internal sealed class TextJob
{
    /// <summary>제목을 자동으로 보내는지 (작업 시작 때 메인 창이 넣은 값)</summary>
    internal bool Auto { get; init; }
    /// <summary>보내기 전 가리기의 저장소 (자동이고 가리기를 켰을 때만), 못 읽었거나 안 쓰면 null</summary>
    internal SfxMaskStore? Masks { get; init; }
    /// <summary>이 작업에 남은 자동 수</summary>
    internal TitleBudget Budget { get; } = new();

    /// <summary>작업의 기록 상태를 지음 — 자동이고 가리기를 켰으면 가림 저장소를 한 번 읽음</summary>
    /// <param name="s">작업의 설정</param>
    internal static TextJob Start(AppSettings s) => new()
    {
        Auto = s.TitleAutoOn,
        Masks = s.TitleAutoOn && s.SfxSendMask ? LoadMasks() : null,
    };

    /// <summary>가림 저장소를 읽음</summary>
    /// <returns>저장소, 깨졌거나 못 읽으면 null (어느 쪽도 확인 안 된 셈)</returns>
    private static SfxMaskStore? LoadMasks()
    {
        try { return SfxMaskStore.Load(SfxMaskStore.DefaultPath); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>번역 작업의 제목 고르기·후보 짓기 — 끝난 제목 자리는 늘 비켜 두고, 자동이면 보낼 묶음을 고름</summary>
internal static class TitleSend
{
    /// <summary>거절·실패한 상자와 같은 것으로 보는 겹침(IoU)의 하한</summary>
    internal const double RefusedIou = 0.5;

    /// <summary>번역기가 원문 그대로 둘 제목을 고름</summary>
    /// <param name="titles">이 쪽에서 찾은 제목 묶음</param>
    /// <param name="record">이 쪽의 글 기록 (꺼진 것도 결과를 씀 — 원고에서 번역하는 작업은 켬), 없으면 null</param>
    /// <param name="env">자동 여부·가림·겹칠 것</param>
    /// <param name="budget">이 작업에 남은 자동 수 (고른 만큼 줄임)</param>
    /// <returns>끝난 결과의 자리와 그것이 숨긴 대사(늘), 자동이면 쪽 차례로 남은 수 안에서 고른 묶음 번호 (사용자가 창에서 빼거나 종류를 바꾼 후보 자리는 안 고름, 상자를 고친 후보는 그 상자로 보되 겹침은 찾은 상자로도 봄)</returns>
    internal static TitleKeep Choose(PageTitles titles, TextSidecar? record, TitleChoice env, TitleBudget budget)
    {
        // 끝난 자리는 원문 상자 (그림을 받으며 넓힌 캔버스의 빈 띠로 대사·묶음을 덮지 않게)
        var done = record?.Blocks.Select(b => b.SourceBox ?? b.Box).ToList() ?? [];
        var regions = done.Select(b => b.ToRect2d()).ToList();
        int w = titles.Width, h = titles.Height;
        // 창에서 보낸 끝난 결과가 숨긴 대사는 끝난 자리 아래여도 번역하게 함 (러너가 다시 숨김)
        var hidden = TextSendRun.StillHidden(record);
        Func<Rect, string, bool>? shown = hidden.Count == 0 ? null : (r, text) => hidden.Any(d => TextSendRun.SameDialogue(d, r.X, r.Y, r.Right, r.Bottom, w, h, text));
        // 제목 쪽은 통째로 비켜 둠 — 고치거나 넣은 대사가 있는 쪽은 전처럼 번역함 (고친 글을 잃지 않게)
        bool whole = env.SkipTitlePage && env.EditedDialogue.Count == 0 && titles.Groups.Any(g => g.TitlePage);
        // 자동이 아니거나 가림을 확인 못 한 쪽은 끝난 자리만
        if (!env.Auto || !env.MaskOk) return new TitleKeep([], regions, shown, whole);
        var refused = record?.Refused.Select(f => f.Box).ToList() ?? [];
        var userOff = UserTurnedOff(record);
        var others = env.SfxResults.Concat(env.EditedDialogue).Select(r => Box(r, w, h)).Concat(done).ToList();
        var edited = EditedBoxes(titles, record);
        var chosen = new List<int>();
        for (int i = 0; i < titles.Groups.Count; i++)
        {
            var g = titles.Groups[i];
            // 남은 수를 다 쓰면 나머지는 창 후보로
            if (budget.Left <= 0) break;
            // 제목 쪽의 묶음만
            if (!g.TitlePage) continue;
            var box = Box(g.Box, w, h);
            // 이어받을 후보의 상자를 고쳤으면 작업 끝에 그 상자로 보내니 그 상자로 봄 (쪽 픽셀로 비면 가림을 못 보니 창 후보로)
            var send = edited[i] ?? box;
            Rect? px = edited[i] is { } e ? e.ToPixels(w, h) : g.Box;
            // 거절·실패한 상자, 사용자가 빼거나 종류를 바꾼 후보, 가린 자리, 효과음 결과·고친 대사·끝난 자리와 겹치는 묶음은 창 후보로
            // (겹침은 찾은 상자로도 봄 — 고른 묶음의 구성원은 고친 상자 밖이어도 원문으로 남음)
            if (px is not { } at || refused.Any(f => TextSidecar.Iou(send, f) >= RefusedIou) || userOff.Any(u => TextSidecar.Iou(box, u) >= TextSidecar.ReuseIou)
                || env.TouchesMask(at) || others.Any(o => SfxPending.Hides(send, o) || SfxPending.Hides(box, o))) continue;
            chosen.Add(g.Id);
            budget.Left--;
        }
        return new TitleKeep(chosen, regions, shown, whole);
    }

    /// <summary>묶음마다 기록에서 이어받을 후보(<see cref="TextSidecar.WithFound"/>와 같은 짝짓기)의 고친 상자</summary>
    /// <returns>묶음과 같은 차례, 고친 상자가 없으면 null</returns>
    private static SfxBox?[] EditedBoxes(PageTitles titles, TextSidecar? record)
    {
        var edited = new SfxBox?[titles.Groups.Count];
        if (record == null || record.RegionOverrides.Count == 0) return edited;
        int w = titles.Width, h = titles.Height;
        var ids = TextSidecar.Reuse(record, [.. titles.Groups.Select(g => new TextRegion("", KindOf(g), Box(g.Box, w, h)))]);
        var boxes = new Dictionary<string, SfxBox>(StringComparer.Ordinal);
        foreach (var o in record.RegionOverrides) boxes[o.RegionId] = o.Box;   // 같은 후보를 두 번 고쳤으면 뒤의 것
        for (int i = 0; i < ids.Length; i++)
            if (ids[i] is { } id && boxes.TryGetValue(id, out var b)) edited[i] = b;
        return edited;
    }

    /// <summary>사용자가 창에서 뺐거나 종류 고침으로 제목이 아닌 것으로 둔 후보의 상자 (찾은 것·손 상자, 뒤의 고침이 이김 — 고침 없이 그림 속 글로 기록된 것은 안 막음)</summary>
    /// <returns>상자 (0~1000), 기록이 없으면 빈 목록</returns>
    private static List<SfxBox> UserTurnedOff(TextSidecar? record)
    {
        if (record == null) return [];
        var dismissed = record.DismissedRegionIds.ToHashSet(StringComparer.Ordinal);
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var k in record.KindOverrides) kinds[k.RegionId] = k.Kind;
        return [.. record.Regions.Concat(record.ManualRegions)
            .Where(g => dismissed.Contains(g.Id) || (kinds.TryGetValue(g.Id, out var kind) && kind != TextKind.Title))
            .Select(g => g.Box)];
    }

    /// <summary>보내기 전 가리기에서 이 원고의 가림을 확인했는지</summary>
    /// <returns>항목이 있고 지문이 지금 파일과 같고 고치던 가림이 없으면 true</returns>
    internal static bool MaskConfirmed(SfxMaskStore? store, string source) => ConfirmedStrokes(store, source) != null;

    /// <summary>이 원고의 확인한 가림 획</summary>
    /// <returns>획 (가린 곳 없이 확인했으면 빈 목록), 확인 안 됐으면 null</returns>
    internal static IReadOnlyList<SfxMaskStroke>? ConfirmedStrokes(SfxMaskStore? store, string source)
    {
        string key; try { key = Path.GetFullPath(source); } catch { key = source; }
        // 항목이 없거나 고치던 가림이 있으면 확인 안 된 것
        if (store == null || !store.Pages.TryGetValue(key, out var page) || page.Draft != null) return null;
        string now;
        try { now = SfxMaskStore.Fingerprint(source); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }   // 원고를 못 읽으면 확인 안 된 것
        // 확인한 뒤 원고가 바뀌었으면 확인 안 된 것
        return string.Equals(page.Fingerprint, now, StringComparison.OrdinalIgnoreCase) ? page.Strokes : null;
    }

    /// <summary>제목 묶음과 번역기가 그대로 둔 글을 기록할 후보로 바꿈</summary>
    /// <remarks>제목 쪽의 묶음은 제목, 그 밖의 묶음과 묶음 밖의 그대로 둔 글(제목 글씨꼴·원문 언어 아님)은 그림 속 글.
    /// 효과음 꼴로 빠진 글과, 식자할 블록·제목 묶음·효과음 자리에 가린 글은 뺌</remarks>
    /// <param name="texts">번역기가 돌려준 이 쪽의 후보</param>
    /// <param name="keep">이 쪽에서 고른 것 (고른 묶음은 Auto)</param>
    /// <param name="lettered">이 쪽에 식자할 번역 블록</param>
    /// <param name="sfxRegions">이 쪽의 효과음 자리 (0~1000), 효과음 Carrot 방식 쪽이 아니면 null</param>
    /// <returns>후보 (id는 기록이 정함, 상자·힌트는 쪽을 0~1000으로), 묶음 뒤에 그림 속 글</returns>
    internal static IReadOnlyList<TextRegion> Found(PageTexts texts, TitleKeep keep, IReadOnlyList<TextBlockInfo> lettered, IReadOnlyList<Rect2d>? sfxRegions)
    {
        int w = texts.Titles.Width, h = texts.Titles.Height;
        var found = texts.Titles.Groups.Select(g => new TextRegion("", KindOf(g), Box(g.Box, w, h), g.Text,
            Auto: keep.GroupIds.Contains(g.Id), TitlePage: g.TitlePage,
            Hints: [.. g.Parts.Select(p => new TextRegionHint(Box(p.Box, w, h), p.Text))])).ToList();
        // 글이 이미 다뤄진 자리: 식자할 블록 (숨긴 것은 안 그려지니 뺌) + 제목 묶음 (고른 것도 아닌 것도)
        var taken = lettered.Where(b => !b.Hidden).Select(b => SfxBox.FromPixels(b.X1, b.Y1, b.X2, b.Y2, w, h)).Concat(found.Select(r => r.Box)).ToList();
        var sfxPx = sfxRegions == null ? null : EmbeddedTranslator.SfxRegionsPx(sfxRegions, w, h);
        foreach (var a in texts.Art)
        {
            // 효과음 꼴로 빠진 글은 후보가 아님
            if (a.Reason is not (ArtBlock.TitleKept or ArtBlock.NotSource)) continue;
            var box = Box(a.Box, w, h);
            // 다뤄진 자리와 겹치거나 효과음 자리에 덮인 글은 그쪽 몫
            if (taken.Any(o => SfxPending.Hides(box, o)) || (sfxPx != null && EmbeddedTranslator.UnderSfx(a.Box, sfxPx))) continue;
            found.Add(new TextRegion("", TextKind.Art, box, a.Text, Origin: a.Reason, Hints: [new TextRegionHint(box, a.Text)]));
        }
        return found;
    }

    /// <summary>입력: 묶음 / 반환: 기록할 종류 (제목 쪽의 묶음은 제목, 그 밖은 그림 속 글)</summary>
    private static string KindOf(TitleGroup g) => g.TitlePage ? TextKind.Title : TextKind.Art;

    /// <summary>쪽 픽셀 상자를 0~1000으로</summary>
    private static SfxBox Box(Rect r, int w, int h) => SfxBox.FromPixels(r.X, r.Y, r.Right, r.Bottom, w, h);
}
