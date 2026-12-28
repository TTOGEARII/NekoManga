namespace NekoManga.Core.Library;

/// <summary>NekoManga 결과가 얽혀 옮기면 안 되는 작품들</summary>
/// <param name="All">원고를 모르는 결과가 있어 이 작가의 작품을 전부 붙드는지</param>
/// <param name="Paths">결과의 주인 기록이 원고로 가리키는 작품 폴더와, 기록을 못 읽어 결과인지 모르는 작품 폴더</param>
/// <param name="ResultFolders">결과 폴더들 (그것을 품은 작품도 붙듦)</param>
/// <param name="Problems">기록을 못 읽은 까닭 (화면 글)</param>
internal sealed record HeldSet(bool All, IReadOnlySet<string> Paths, IReadOnlyList<string> ResultFolders, IReadOnlyList<string> Problems)
{
    /// <summary>입력: 작품 폴더 / 반환: 붙드는 작품인지</summary>
    internal bool Holds(string bookPath) =>
        All || Paths.Contains(bookPath) || ResultFolders.Any(r => FolderPaths.IsUnder(r, bookPath));
}

/// <summary>훑은 결과에서 NekoManga 결과가 얽힌 작품을 가림 (NekoOrganize의 LanguageScanner와 같은 판정)</summary>
/// <remarks>얽힌 작품: 안에 결과 폴더가 있음 · 어떤 결과의 주인 기록이 원고로 가리킴 · 기록을 못 읽어 결과인지 모름 · 어떤 결과의 주인 기록을 못 읽음(원고를 몰라 전부)</remarks>
internal static class HeldBooks
{
    /// <summary>입력: 작가 폴더를 훑은 것 / 반환: 붙드는 작품들</summary>
    internal static HeldSet Find(ScanResult scan, CancellationToken ct = default)
    {
        var held = new HashSet<string>(scan.Unknown, StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        bool all = false;
        foreach (var result in scan.ResultFolders)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var sources = NekoResults.SourceFolders(result, out bool complete);
                foreach (var source in sources) held.Add(source);
                // 못 읽은 주인 기록이 있으면 원고가 더 있을 수 있음
                if (!complete)
                {
                    all = true;
                    problems.Add(Loc.F($"번역 결과의 기록을 다 읽지 못해 어느 작품의 것인지 모른다냥 — 이 작가의 작품은 그대로 둔다냥 ({result})"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                all = true;
                problems.Add(Loc.F($"번역 결과 폴더를 읽지 못했다냥 — {result}: {ex.Message}"));
            }
        }
        return new HeldSet(all, held, scan.ResultFolders, problems);
    }
}
