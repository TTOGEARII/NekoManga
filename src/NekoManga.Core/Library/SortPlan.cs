using NekoManga.Core.Engine;
using IoPath = System.IO.Path;

namespace NekoManga.Core.Library;

/// <summary>작가 폴더 정리에서 작품 하나의 할 일</summary>
public enum SortAction
{
    /// <summary>이미 맞는 자리에 있음</summary>
    Stay,
    /// <summary>읽은 언어의 자리로 옮김</summary>
    Move,
    /// <summary>옮기지 않고 그대로 둠 (까닭은 SortNote)</summary>
    Leave,
}

/// <summary>옮기지 않는 까닭</summary>
public enum SortNote
{
    /// <summary>까닭 없음 (옮기거나 제자리)</summary>
    None,
    /// <summary>언어가 확실하지 않음 (글이 모자람·섞임·못 읽은 쪽)</summary>
    Unsure,
    /// <summary>NekoManga 결과가 얽힌 작품</summary>
    Held,
    /// <summary>옮기지 않는 자리(무검열·완료)의 작품이거나 자리 폴더 자신</summary>
    FixedZone,
    /// <summary>옮길 자리에 같은 이름이 이미 있음</summary>
    Collision,
    /// <summary>옮기면 경로가 탐색기의 한도를 넘음</summary>
    TooLong,
}

/// <summary>번역된 판·같은 작품 꼬리표의 종류</summary>
public enum EditionKind
{
    /// <summary>꼬리표 없음</summary>
    None,
    /// <summary>이 미번역본의 쪽이 번역된 판 안에 들어 있음 (번역할 필요가 없음)</summary>
    HasTranslation,
    /// <summary>같은 원고의 다른 미번역본이 번역될 것 (이 벌은 건너뜀)</summary>
    SameWork,
    /// <summary>이 작품의 NekoManga 번역이 끝남</summary>
    Translated,
}

/// <summary>번역된 판·같은 작품 꼬리표</summary>
/// <param name="Kind">종류</param>
/// <param name="Other">근거가 된 작품 폴더 (번역된 판·남긴 판), 없으면 null</param>
public sealed record EditionNote(EditionKind Kind, string? Other);

/// <summary>작가 폴더 정리의 한 줄</summary>
/// <param name="Book">작품</param>
/// <param name="Letters">읽은 글자 수 (뽑은 쪽들의 합)</param>
/// <param name="PagesRead">읽은 쪽 수</param>
/// <param name="PagesFailed">읽으려다 못 읽은 쪽 수</param>
/// <param name="Verdict">언어 판정</param>
/// <param name="Action">할 일</param>
/// <param name="Target">옮겨 갈 자리 (옮기지 않으면 null)</param>
/// <param name="Note">옮기지 않는 까닭</param>
/// <param name="Edition">번역된 판·같은 작품 꼬리표 (없으면 null — 옮기기와는 무관, 번역할 작품을 고르는 데 씀)</param>
public sealed record SortItem(ArtistBook Book, LetterCounts Letters, int PagesRead, int PagesFailed, LanguageVerdict Verdict, SortAction Action, string? Target, SortNote Note, EditionNote? Edition = null)
{
    /// <summary>옮기는 줄인지</summary>
    public bool Moves => Action == SortAction.Move;
}

/// <summary>작가 폴더 정리의 찾기 결과</summary>
/// <param name="Artist">작가 폴더의 전체 경로</param>
/// <param name="Items">작품마다 한 줄 (경로 순)</param>
/// <param name="Problems">훑다 만난 문제 (화면 글)</param>
/// <param name="LooksLikeCollection">작가 폴더가 아니라 작가 폴더 여럿이 든 모음 폴더로 보이는지</param>
/// <param name="ArtistHasPages">작가 폴더 자신에 쪽 그림이 바로 들어 있는지 (작품 폴더를 고른 것)</param>
public sealed record SortPlan(string Artist, IReadOnlyList<SortItem> Items, IReadOnlyList<string> Problems, bool LooksLikeCollection, bool ArtistHasPages)
{
    /// <summary>옮기는 줄</summary>
    public IEnumerable<SortItem> Moves => Items.Where(i => i.Moves);
}

/// <summary>읽은 언어로 작품이 갈 자리를 정함 (순수 — 파일을 안 봄)</summary>
internal static class SortPlanner
{
    /// <summary>탐색기가 여는 경로 길이의 한도</summary>
    internal const int MaxExplorerPath = 260;

    /// <summary>작품 하나의 할 일과 갈 자리</summary>
    /// <param name="book">작품</param>
    /// <param name="verdict">언어 판정</param>
    /// <param name="held">NekoManga 결과가 얽힌 작품인지</param>
    /// <param name="translatedDir">이 작가의 번역 폴더</param>
    /// <param name="taken">그 자리가 이미 찼는지 (디스크에 있거나 앞 줄이 차지함)</param>
    /// <param name="foreign">가는 자리의 윗폴더가 이 작품과 남남인 작품인지 (없으면 안 가림)</param>
    /// <returns>할 일·자리(옮길 때만)·옮기지 않는 까닭</returns>
    internal static (SortAction Action, string? Target, SortNote Note) Decide(ArtistBook book, LanguageVerdict verdict, bool held, string translatedDir, Func<string, bool> taken, Func<string, bool>? foreign = null)
    {
        // 무검열·완료 자리는 안 옮김
        if (book.Zone is ArtistZone.Uncensored or ArtistZone.Done) return (SortAction.Leave, null, SortNote.FixedZone);
        // 결과가 얽힌 작품은 판정이 확실해도 안 옮김
        if (held) return (SortAction.Leave, null, SortNote.Held);
        // 확실하지 않으면 안 옮김
        if (!verdict.Sure || verdict.Language == BookLanguage.Unknown) return (SortAction.Leave, null, SortNote.Unsure);
        var relative = book.RelativePath;
        // 자리 폴더 자신이 작품이면 옮길 이름이 없음
        if (relative == ".") return (SortAction.Leave, null, SortNote.FixedZone);
        var parts = relative.Split(IoPath.DirectorySeparatorChar);
        if (book.Zone == ArtistZone.Raw && ArtistNames.LanguageOf(parts[0]) != null)
        {
            // 언어 폴더 자신이 작품이면(쪽이 바로 듦) 옮길 이름이 없음
            if (parts.Length == 1) return (SortAction.Leave, null, SortNote.FixedZone);
            // 미번역 아래의 언어 폴더는 떼고 다시 붙임 (겹겹이 안 쌓이게)
            relative = IoPath.Combine(parts[1..]);
        }
        // 번역 자리의 작품은 제 폴더가 번역 폴더 (번역·번역완이 같이 있어도 서로 안 옮김)
        var home = book.Zone == ArtistZone.Translated ? book.ZoneRoot : translatedDir;
        var root = verdict.Language == BookLanguage.Korean ? home : IoPath.Combine(book.Artist, ArtistNames.Raw, ArtistNames.NameOf(verdict.Language)!);
        var target = IoPath.Combine(root, relative);
        if (string.Equals(target, book.Path, StringComparison.OrdinalIgnoreCase)) return (SortAction.Stay, null, SortNote.None);
        // 가는 자리의 윗폴더가 남남인 작품이면 그 안으로 들어가 섞이게 됨 (같은 이름의 다른 시리즈)
        if (foreign != null)
            for (var dir = IoPath.GetDirectoryName(target); dir != null && dir.Length > root.Length; dir = IoPath.GetDirectoryName(dir))
                if (foreign(dir)) return (SortAction.Leave, null, SortNote.Collision);
        // 그 자리에 이미 있는 것은 덮지도 섞지도 않음
        if (taken(target)) return (SortAction.Leave, null, SortNote.Collision);
        // 지금은 열리는데 옮기면 경로가 한도를 넘게 되는 작품은 안 옮김
        int longest = 1 + book.Pages.Select(p => p.Name.Length).DefaultIfEmpty(0).Max();
        if (target.Length + longest >= MaxExplorerPath && book.Path.Length + longest < MaxExplorerPath) return (SortAction.Leave, null, SortNote.TooLong);
        return (SortAction.Move, target, SortNote.None);
    }

    /// <summary>입력: 작가 폴더·폴더가 있는지 묻는 함수 / 반환: 이 작가의 번역 폴더 (있는 번역·번역완·번역완료 가운데 첫 것, 없으면 번역)</summary>
    internal static string TranslatedDir(string artist, Func<string, bool> dirExists) =>
        ArtistNames.Translated.Select(n => IoPath.Combine(artist, n)).FirstOrDefault(dirExists) ?? IoPath.Combine(artist, ArtistNames.Translated[0]);

    /// <summary>입력: 훑은 것 / 반환: 작가 폴더가 아니라 모음 폴더로 보이는지</summary>
    /// <remarks>바로 아래 폴더가 자리 폴더를 품고 있거나, 섞인 작품의 절반 이상(둘 이상)이 한 겹 더 안쪽에 있음</remarks>
    internal static bool LooksLikeCollection(ScanResult scan)
    {
        if (scan.ChildHoldsZone) return true;
        var loose = scan.Books.Where(b => b.Zone == ArtistZone.Loose).ToList();
        int nested = loose.Count(b => b.Depth >= 2);
        return nested >= 2 && nested * 2 >= loose.Count;
    }
}
