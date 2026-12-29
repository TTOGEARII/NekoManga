using System.Text.RegularExpressions;

namespace NekoManga.Core.Pipeline;

/// <summary>요약의 줄이 말하는 것: 잘됨 | 알아 둘 것 | 고른 대로 안 돼 볼 것</summary>
public enum JobNoteKind { Good, Info, Look }

/// <summary>요약의 줄에서 바로 갈 곳: 없음 | 그 장 | 효과음·글 창 | 번역 설정 | 추가 기능 설정 (ChatGPT 계정·카드) | 그 장의 다시 그린 자리 고르기 | 검수가 고친 줄</summary>
public enum JobNoteGo { None, Page, Sounds, TranslateSettings, FeatureSettings, Redrawn, Reviewed }

/// <summary>작업 끝 요약의 한 줄</summary>
/// <param name="Kind">말하는 것</param>
/// <param name="Text">글</param>
/// <param name="Go">바로 갈 곳</param>
/// <param name="Page">갈 장의 원고 경로 (Go가 Page일 때)</param>
public sealed record JobNote(JobNoteKind Kind, string Text, JobNoteGo Go = JobNoteGo.None, string? Page = null);

/// <summary>작업에 든 장 하나의 끝 상태</summary>
/// <param name="Source">원고 경로</param>
/// <param name="Done">끝났는지 (실패했거나 멈춰서 못 했으면 false)</param>
/// <param name="Error">실패한 까닭, 없으면 null</param>
/// <param name="Warning">끝났지만 알릴 것, 없으면 null</param>
/// <param name="Untranslated">번역이 실패해 검열 제거만 저장했는지</param>
public sealed record JobPage(string Source, bool Done, string? Error, string? Warning, bool Untranslated);

/// <summary>작업이 끝난 뒤 메인 창에 보일 요약을 지음</summary>
public static class JobSummary
{
    /// <summary>까닭을 몇 가지까지 줄로 보일지 (나머지는 수로만)</summary>
    public const int MostReasons = 6;

    /// <summary>입력: 작업에 든 장들 (차례대로) / 반환: 장 수 한 줄 + 안 됐거나 볼 장의 까닭 (실패 먼저, 같은 까닭은 한 줄로)</summary>
    public static IReadOnlyList<JobNote> Pages(IReadOnlyList<JobPage> pages)
    {
        if (pages.Count == 0) return [];
        int failed = pages.Count(p => p.Error != null), untranslated = pages.Count(p => p.Error == null && p.Untranslated);
        int done = pages.Count(p => p.Error == null && !p.Untranslated && p.Done), left = pages.Count - failed - untranslated - done;
        var counts = new List<string> { Loc.F($"완료 {done}장") };
        if (untranslated > 0) counts.Add(Loc.F($"번역 실패 {untranslated}장 (검열 제거만 저장)"));
        if (failed > 0) counts.Add(Loc.F($"실패 {failed}장"));
        if (left > 0) counts.Add(Loc.F($"남은 장 {left}장"));
        var notes = new List<JobNote> { new(failed + untranslated > 0 ? JobNoteKind.Look : left > 0 ? JobNoteKind.Info : JobNoteKind.Good, string.Join(" · ", counts)) };

        var reasons = pages.Where(p => p.Error != null || p.Warning != null)
            .GroupBy(p => (Failed: p.Error != null, Why: OneLine(p.Error ?? p.Warning!)))
            .OrderByDescending(g => g.Key.Failed).ToList();
        foreach (var g in reasons.Take(MostReasons))
        {
            var first = g.First();
            string name = Path.GetFileName(first.Source);
            int others = g.Count() - 1;
            string who = others > 0 ? Loc.F($"{name} 외 {others}장") : name;
            notes.Add(new(JobNoteKind.Look, g.Key.Failed ? Loc.F($"{who} 실패 — {g.Key.Why}") : $"{who} — {g.Key.Why}", JobNoteGo.Page, first.Source));
        }
        int rest = reasons.Skip(MostReasons).Sum(g => g.Count());
        if (rest > 0) notes.Add(new(JobNoteKind.Look, Loc.F($"그 밖에 {rest}장도 봐 줘냥 — 목록의 상태 칸에 까닭이 있다냥")));
        return notes;
    }

    /// <summary>입력: 요약의 줄들 / 반환: 띠를 띄울 만한지 (별일도 갈 곳도 없이 끝났으면 상태 줄로 충분함)</summary>
    public static bool Worth(IReadOnlyList<JobNote> notes) => notes.Count > 1 || notes is [{ Kind: not JobNoteKind.Good } or { Go: not JobNoteGo.None }];

    private static string OneLine(string text) => Regex.Replace(text, @"\s+", " ").Trim();
}
