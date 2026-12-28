namespace NekoManga.Core.Library;

/// <summary>폴더 경로끼리의 관계 (훑기·옮기기·정리가 같이 씀)</summary>
internal static class FolderPaths
{
    /// <summary>path가 folder 안(아래)에 있는지 (folder 자신은 아님, 대소문자 무시)</summary>
    /// <param name="path">볼 경로</param>
    /// <param name="folder">감싸는 폴더</param>
    /// <returns>전체 경로로 풀어 folder의 아래이면 true</returns>
    internal static bool IsUnder(string path, string folder)
    {
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }
}
