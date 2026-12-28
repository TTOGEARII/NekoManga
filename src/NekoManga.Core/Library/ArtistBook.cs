using IoPath = System.IO.Path;

namespace NekoManga.Core.Library;

/// <summary>작품의 쪽 파일 하나</summary>
/// <param name="Name">파일 이름 (폴더 없이)</param>
/// <param name="Length">바이트 길이</param>
/// <param name="WriteTicks">마지막 수정 시각 (UTC 틱). 길이와 함께 '찾았을 때 그대로인가'를 가림</param>
public sealed record BookPage(string Name, long Length, long WriteTicks);

/// <summary>작가 폴더 안에서 작품이 든 자리</summary>
public enum ArtistZone
{
    /// <summary>작가 폴더 바로 아래 섞여 있음 (자리 폴더 밖)</summary>
    Loose,
    /// <summary>미번역 폴더 안</summary>
    Raw,
    /// <summary>번역 폴더 안</summary>
    Translated,
    /// <summary>무검열 폴더 안 (옮기지 않음)</summary>
    Uncensored,
    /// <summary>완료 폴더 안 (옮기지 않음)</summary>
    Done,
}

/// <summary>작품 하나 (쪽 그림 파일이 바로 아래에 든 폴더)</summary>
/// <param name="Path">작품 폴더의 전체 경로</param>
/// <param name="Artist">작가 폴더의 전체 경로</param>
/// <param name="Zone">든 자리</param>
/// <param name="ZoneRoot">자리 폴더의 전체 경로 (섞인 작품은 작가 폴더)</param>
/// <param name="Pages">쪽 파일들 (자연 정렬)</param>
public sealed record ArtistBook(string Path, string Artist, ArtistZone Zone, string ZoneRoot, IReadOnlyList<BookPage> Pages)
{
    /// <summary>작품 폴더의 이름</summary>
    public string Name => IoPath.GetFileName(Path) is { Length: > 0 } name ? name : Path;

    /// <summary>자리 폴더 기준 상대 경로 (옮길 자리에서 지킬 이름 — 자리 폴더 자신이면 ".")</summary>
    public string RelativePath => IoPath.GetRelativePath(ZoneRoot, Path);

    /// <summary>상대 경로의 마디 수 (자리 폴더 바로 아래면 1)</summary>
    public int Depth => RelativePath.Split(IoPath.DirectorySeparatorChar, IoPath.AltDirectorySeparatorChar).Length;

    /// <summary>못 읽는 형식의 쪽이 있는지</summary>
    public bool HasUnreadablePages => Pages.Any(p => BookScanner.IsUnreadablePage(p.Name));

    /// <summary>입력: 쪽 차례 / 반환: 쪽 파일의 전체 경로</summary>
    public string PagePath(int index) => IoPath.Combine(Path, Pages[index].Name);
}
