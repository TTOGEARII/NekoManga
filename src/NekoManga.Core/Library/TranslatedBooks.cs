namespace NekoManga.Core.Library;

/// <summary>NekoManga 번역이 끝난 작품을 찾음 (결과 폴더의 주인 기록으로 — 아무것도 안 씀)</summary>
/// <remarks>결과 폴더가 작품 안에 있든 다른 데로 옮겨 두었든(예: 무검열\번역완료\작품_neko) 주인 기록이 원고를 가리키면 그 작품의 결과.
/// 끝남 = 원고의 모든 쪽에 결과가 있고(NekoResults — NekoOrganize와 같은 판정) 결과 쪽의 절반 넘게 식자 정보가 있음.
/// 식자 정보가 없는 결과는 검열 제거만 돌린 것이고, 번역기가 중간에 막힌 작품도 뒤쪽은 검열 제거만 저장돼 결과가 쪽마다 있음 — 디스크로는 글 없는 쪽과 못 가려 비율로 봄</remarks>
internal static class TranslatedBooks
{
    /// <summary>입력: 작가 폴더를 훑은 것 / 반환: 번역이 끝난 작품 폴더들</summary>
    /// <param name="hashOf">원고 쪽 파일의 내용 지문을 내는 함수 (옮긴 작품을 맞댈 때만 불림 — 정리기가 캐시를 꽂음)</param>
    /// <remarks>못 읽은 결과 폴더는 끝났다고 하지 않음 (번역이 한 번 더 도는 쪽)</remarks>
    internal static HashSet<string> Find(ScanResult scan, CancellationToken ct = default, Func<string, string>? hashOf = null)
    {
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in scan.ResultFolders)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = NekoResults.Read(folder, hashOf);
                if (result is { State: NekoState.Finished, SourcePath: { } source } && MostlyLettered(folder))
                    done.Add(Path.TrimEndingDirectorySeparator(source));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return done;
    }

    /// <summary>입력: 결과 폴더 / 반환: 결과 쪽의 절반 넘게 식자 정보(.neko\&lt;쪽 이름&gt;.json)가 있는지</summary>
    private static bool MostlyLettered(string resultFolder)
    {
        var pages = BookScanner.ListPages(resultFolder);
        int lettered = pages.Count(p => NekoResults.HasLetters(resultFolder, [p]));
        return lettered > 0 && lettered * 2 >= pages.Count;
    }
}
