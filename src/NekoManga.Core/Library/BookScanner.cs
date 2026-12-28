namespace NekoManga.Core.Library;

/// <summary>작가 폴더를 훑은 것</summary>
/// <param name="Books">작품 (경로 순)</param>
/// <param name="Problems">못 읽은 폴더 등 (화면 글)</param>
/// <param name="ArtistHasPages">작가 폴더 자신에 쪽 그림이 바로 들어 있는지 (작품 폴더를 고른 것)</param>
/// <param name="ChildHoldsZone">바로 아래 폴더가 자리 폴더(미번역·번역·무검열·완료)를 품고 있는지 (모음 폴더를 고른 것)</param>
/// <param name="ResultFolders">NekoManga 결과 폴더 (작품이 아님)</param>
/// <param name="Unknown">주인 기록을 못 읽어 결과인지 모르는 작품 폴더</param>
internal sealed record ScanResult(IReadOnlyList<ArtistBook> Books, IReadOnlyList<string> Problems, bool ArtistHasPages, bool ChildHoldsZone,
    IReadOnlyList<string> ResultFolders, IReadOnlySet<string> Unknown);

/// <summary>작가 폴더에서 작품(쪽 그림 파일이 바로 든 폴더)을 찾고 든 자리를 매김</summary>
/// <remarks>걷는 규칙은 NekoOrganize의 BookScanner와 같음: 점으로 시작하는 폴더·보관 폴더·휴지통·찌꺼기 폴더·숨김+시스템 폴더·이어 붙인 폴더는 안 들어감.
/// 작가 폴더 바로 아래의 중복·학습은 안 보고, NekoManga 결과 폴더는 작품이 아님</remarks>
internal static class BookScanner
{
    /// <summary>보관 폴더의 이름 (NekoOrganize의 라이브러리 방식)</summary>
    internal const string HoldFolderName = "_nekoorg";   // loc:none
    /// <summary>치운 것·지운 것이 든 폴더 (보관 폴더, Windows와 NAS의 휴지통·스냅숏)</summary>
    private static readonly HashSet<string> TrashFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        HoldFolderName, "$RECYCLE.BIN", "RECYCLER", "System Volume Information", "#recycle", "@Recycle", "#snapshot", "@Recently-Snapshot", "lost+found",   // loc:none
    };
    /// <summary>프로그램이 만든 찌꺼기 폴더 (작품이 아니고 작품 폴더와 같이 옮겨도 됨)</summary>
    private static readonly HashSet<string> LitterFolders = new(StringComparer.OrdinalIgnoreCase) { "__MACOSX", "@eaDir" };   // loc:none
    /// <summary>Windows가 폴더마다 만드는 찌꺼기 파일</summary>
    private static readonly HashSet<string> LitterFiles = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "ehthumbs.db", "desktop.ini" };   // loc:none
    /// <summary>Windows가 지키는 폴더의 속성</summary>
    private const FileAttributes Protected = FileAttributes.Hidden | FileAttributes.System;
    /// <summary>쪽으로 세는 그림 확장자 (NekoOrganize와 같은 목록 — 번역 줄이 받는 파일과는 다름)</summary>
    private static readonly string[] PageExts = [".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".jp2"];   // loc:none
    /// <summary>쪽이지만 못 읽는 확장자</summary>
    private static readonly string[] UnreadableExts = [".avif", ".heic", ".heif", ".jxl"];   // loc:none

    /// <summary>작가 폴더를 훑어 작품을 모음</summary>
    /// <param name="artist">작가 폴더</param>
    /// <param name="found">작품을 찾을 때마다 지금까지 찾은 수를 알림</param>
    /// <returns>작품과 훑다 만난 것 (아무것도 쓰지 않음)</returns>
    internal static ScanResult Scan(string artist, CancellationToken ct = default, Action<int>? found = null)
    {
        var problems = new List<string>();
        var books = new List<ArtistBook>();
        var results = new List<string>();
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool childHoldsZone = false;
        ct.ThrowIfCancellationRequested();
        artist = Path.TrimEndingDirectorySeparator(Path.GetFullPath(artist));
        // 없는 폴더는 문제 하나로 끝
        if (!Directory.Exists(artist))
        {
            problems.Add(Loc.F($"폴더가 없다냥 — {artist}"));
            return new ScanResult(books, problems, false, false, results, unknown);
        }
        List<BookPage> own;
        List<string> top;
        try
        {
            own = PagesOf(new DirectoryInfo(artist));
            top = [.. new DirectoryInfo(artist).EnumerateDirectories().Where(Enters).Select(d => d.Name)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            problems.Add(Loc.F($"폴더를 읽지 못했다냥 — {artist}: {ex.Message}"));
            return new ScanResult(books, problems, false, false, results, unknown);
        }
        foreach (var name in top)
        {
            // 중복·학습은 NekoOrganize가 모아 둔 것이라 안 봄
            if (ArtistNames.IsSkipped(name)) continue;
            var dir = Path.Combine(artist, name);
            // 작가 폴더 바로 아래의 결과 폴더는 작품이 아님
            if (NekoResults.IsResultFolder(name)) { results.Add(dir); continue; }
            var zone = ArtistNames.ZoneOf(name);
            // 자리 폴더가 아닌 폴더가 자리 폴더를 품고 있으면 고른 것이 모음 폴더
            if (zone == null && HoldsZoneFolder(dir)) childHoldsZone = true;
            Walk(dir, zone ?? ArtistZone.Loose, zone == null ? artist : dir);
        }
        books.Sort((a, b) => ByFolderNames(a.Path, b.Path));
        return new ScanResult(books, problems, own.Count > 0, childHoldsZone, results, unknown);

        // 한 자리 아래를 걸으며 작품을 모음
        void Walk(string start, ArtistZone zone, string zoneRoot)
        {
            var pending = new Stack<string>();
            pending.Push(start);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = pending.Pop();
                List<BookPage> pages;
                List<string> children;
                try
                {
                    pages = PagesOf(new DirectoryInfo(dir));
                    children = [.. new DirectoryInfo(dir).EnumerateDirectories().Where(Enters).Select(d => d.Name)];
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    // 폴더 하나를 못 읽어도 나머지는 계속 훑음
                    problems.Add(Loc.F($"폴더를 읽지 못했다냥 — {dir}: {ex.Message}"));
                    continue;
                }
                if (pages.Count > 0)
                {
                    bool? owners = NekoResults.HasOwners(dir);
                    // 주인 기록이 든 폴더는 이름에서 _neko를 뗀 결과 폴더 (작품이 아니고 안 들어감)
                    if (owners == true) { results.Add(dir); continue; }
                    // 기록을 못 읽었으면 결과인지 모름 (작품으로 두되 붙듦)
                    if (owners == null) unknown.Add(dir);
                    books.Add(new ArtistBook(dir, artist, zone, zoneRoot, pages));
                    found?.Invoke(books.Count);
                }
                foreach (var name in children)
                {
                    // 결과 폴더는 작품으로 잡지도 들어가지도 않음
                    if (NekoResults.IsResultFolder(name)) { results.Add(Path.Combine(dir, name)); continue; }
                    pending.Push(Path.Combine(dir, name));
                }
            }
        }
    }

    /// <summary>입력: 폴더 / 반환: 바로 아래의 쪽 파일 목록 (자연 정렬, 폴더가 없으면 빈 목록)</summary>
    /// <remarks>옮기기 직전에 '찾았을 때 그대로인가'를 다시 볼 때도 씀</remarks>
    internal static IReadOnlyList<BookPage> ListPages(string folder)
    {
        var dir = new DirectoryInfo(folder);
        return dir.Exists ? PagesOf(dir) : [];
    }

    /// <summary>두 작품 폴더의 차례: 폴더 이름마다 자연 정렬 (2권이 10권 앞), 바깥 폴더가 제 안쪽 폴더보다 먼저</summary>
    internal static int ByFolderNames(string a, string b)
    {
        var x = a.Split(Path.DirectorySeparatorChar);
        var y = b.Split(Path.DirectorySeparatorChar);
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            int c = NaturalSort.Compare(x[i], y[i]);
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }

    /// <summary>입력: 폴더 이름 / 반환: 훑지 않는 이름인지 (점으로 시작·보관 폴더·휴지통·찌꺼기 폴더)</summary>
    internal static bool IsSkippedFolder(string name) =>
        name.StartsWith('.') || TrashFolders.Contains(name) || LitterFolders.Contains(name);

    /// <summary>입력: 파일 이름 / 반환: 쪽 그림인지 (읽을 수 있든 없든, 점으로 시작하면 아님)</summary>
    internal static bool IsPageFile(string path)
    {
        // 점으로 시작하는 파일은 쪽이 아님 (맥 압축의 자원 포크)
        if (Path.GetFileName(path).StartsWith('.')) return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return PageExts.Contains(ext) || UnreadableExts.Contains(ext);
    }

    /// <summary>입력: 파일 이름 / 반환: 쪽이지만 못 읽는 형식인지</summary>
    internal static bool IsUnreadablePage(string path) => UnreadableExts.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>작품 폴더에 쪽 파일과 사이드카·찌꺼기 말고 다른 것이 들어 있는지 (있으면 폴더째 옮기지 않고 쪽 파일만 옮김)</summary>
    /// <returns>다른 작품·딸린 파일·보관 폴더가 하나라도 있으면 true. 못 읽거나 들여다보지 않는 폴더가 있어도 true</returns>
    /// <remarks>같이 옮겨도 되는 것: 점으로 시작하는 폴더·파일, 찌꺼기 폴더·파일, 빈 폴더, 이어 붙인 폴더</remarks>
    internal static bool HasOtherContent(string folder)
    {
        try
        {
            var top = new DirectoryInfo(folder);
            // 바로 아래의 파일: 쪽 파일은 이 작품의 것
            if (top.EnumerateFiles().Any(f => !IsPageFile(f.Name) && !IsLitterFile(f.Name))) return true;
            var pending = new Stack<DirectoryInfo>([top]);
            while (pending.Count > 0)
            {
                foreach (var dir in pending.Pop().EnumerateDirectories())
                {
                    // 같이 옮겨도 되는 것
                    if (dir.Name.StartsWith('.') || LitterFolders.Contains(dir.Name) || dir.LinkTarget != null) continue;
                    // 들여다보지 않는 폴더는 모름
                    if (TrashFolders.Contains(dir.Name) || (dir.Attributes & Protected) == Protected) return true;
                    if (dir.EnumerateFiles().Any(f => !IsLitterFile(f.Name))) return true;
                    pending.Push(dir);
                }
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    /// <summary>입력: 파일 이름 / 반환: 작품 폴더와 같이 옮겨도 되는 찌꺼기 파일인지</summary>
    internal static bool IsLitterFile(string name) => name.StartsWith('.') || LitterFiles.Contains(name);

    /// <summary>입력: 하위 폴더 / 반환: 들어가 볼 폴더인지 (건너뛰는 이름·숨김+시스템·이어 붙인 폴더가 아님)</summary>
    internal static bool Enters(DirectoryInfo d) =>
        !IsSkippedFolder(d.Name)
        && (d.Attributes & Protected) != Protected
        && d.LinkTarget == null;

    /// <summary>입력: 폴더 / 반환: 바로 아래에 자리 폴더(미번역·번역·무검열·완료) 이름의 폴더가 있는지 (못 읽으면 false)</summary>
    private static bool HoldsZoneFolder(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateDirectories().Any(d => ArtistNames.ZoneOf(d.Name) != null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>입력: 폴더 / 반환: 바로 아래의 쪽 파일 (자연 정렬)</summary>
    private static List<BookPage> PagesOf(DirectoryInfo dir)
    {
        var pages = dir.EnumerateFiles().Where(f => IsPageFile(f.Name))
            .Select(f => new BookPage(f.Name, f.Length, f.LastWriteTimeUtc.Ticks)).ToList();
        pages.Sort((a, b) => NaturalSort.Compare(a.Name, b.Name));
        return pages;
    }
}
