using System.Text.Json;

namespace NekoManga.Core.Library;

/// <summary>옮긴 작품 한 건의 기록 (작가 폴더의 .nekoorg\moved.json — NekoOrganize와 같은 꼴)</summary>
/// <param name="From">원래 자리</param>
/// <param name="To">옮긴 자리</param>
/// <param name="Keeper">NekoOrganize가 쓰는 칸 (여기서는 늘 빈 글)</param>
/// <param name="Pages">옮긴 쪽 수</param>
/// <param name="Mode">"Folder"(폴더째) | "Files"(쪽 파일만)</param>
/// <param name="MovedAt">옮긴 시각 (ISO 8601)</param>
public sealed record MovedRecord(string From, string To, string Keeper, int Pages, string Mode, string MovedAt);

/// <summary>작품을 정해 준 자리로 옮김 — 지우지 않고 덮지 않음 (NekoOrganize의 HoldFolder.MoveTo와 같은 방식)</summary>
/// <remarks>작품 폴더에 쪽 말고 다른 것(안쪽 작품·딸린 파일)이 있으면 쪽 파일만 옮김 (그것들이 딸려 가면 안 됨)</remarks>
internal static class BookMover
{
    /// <summary>기록의 Mode: 폴더째 옮김 / 쪽 파일만 옮김</summary>
    internal const string ModeFolder = "Folder", ModeFiles = "Files";   // loc:none

    /// <summary>다시 해 보기 전에 기다리는 시간 (ms)</summary>
    private static readonly int[] RetryWaitsMs = [100, 300];

    /// <summary>작품을 정해 준 자리로 옮김</summary>
    /// <param name="book">옮길 작품</param>
    /// <param name="target">옮겨 갈 자리 (작품 폴더가 그 이름이 됨)</param>
    /// <param name="now">옮긴 시각</param>
    /// <returns>옮긴 기록 (기록 파일에는 아직 안 적음)</returns>
    /// <exception cref="IOException">자리가 이미 있음·경로가 너무 길어짐·파일이 잠김 (쪽을 옮기다 실패하면 옮긴 것을 제자리로 되돌린 뒤 던짐)</exception>
    internal static MovedRecord MoveTo(ArtistBook book, string target, DateTime now) => MoveTo(book, target, now, File.Move);

    /// <summary>작품을 정해 준 자리로 옮김 (파일을 옮기는 일은 moveFile이 함 — 시험이 실패를 지어 넣음)</summary>
    internal static MovedRecord MoveTo(ArtistBook book, string target, DateTime now, Action<string, string> moveFile)
    {
        bool filesOnly = Check(book, target);
        bool spotExists = Directory.Exists(target);
        // 폴더째 옮김 (같은 드라이브라 이름 바꾸기로 끝남)
        if (!filesOnly)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Retrying(() => Directory.Move(book.Path, target));
            return new MovedRecord(book.Path, target, "", book.Pages.Count, ModeFolder, now.ToString("o"));
        }

        Directory.CreateDirectory(target);
        var moved = new List<string>();
        try
        {
            foreach (var page in book.Pages)
            {
                Retrying(() => moveFile(Path.Combine(book.Path, page.Name), Path.Combine(target, page.Name)));
                moved.Add(page.Name);
            }
        }
        catch (Exception ex)
        {
            // 옮긴 쪽을 제자리로 되돌림, 못 돌아온 쪽이 있으면 어디에 남았는지 알림
            int stranded = 0;
            for (int i = moved.Count - 1; i >= 0; i--)
                try { Retrying(() => moveFile(Path.Combine(target, moved[i]), Path.Combine(book.Path, moved[i]))); }
                catch (Exception back) when (back is IOException or UnauthorizedAccessException) { stranded++; }
            if (stranded > 0)
                throw new IOException(Loc.F($"옮기다 멈췄는데 {stranded}쪽을 되돌리지 못했다냥 — {target} 에 남아 있다냥 ({ex.Message})"), ex);
            // 이번에 만든 빈 자리는 치움
            try { if (!spotExists && !Directory.EnumerateFileSystemEntries(target).Any()) Directory.Delete(target); } catch { }
            throw;
        }
        return new MovedRecord(book.Path, target, "", book.Pages.Count, ModeFiles, now.ToString("o"));
    }

    /// <summary>옮기기 전 확인: 그 자리에 파일이 이미 있거나 옮기면 경로가 탐색기의 한도를 넘게 되면 던짐 (아무것도 안 옮김)</summary>
    /// <returns>쪽 파일만 옮겨야 하면 true</returns>
    internal static bool Check(ArtistBook book, string target)
    {
        // 그 자리에 파일이 있으면 못 옮김, 폴더만 있으면(안쪽 작품을 먼저 옮겨 생긴 자리) 그 안에 쪽을 넣음
        bool spotExists = Directory.Exists(target);
        if (File.Exists(target) || (spotExists && Directory.EnumerateFiles(target).Any()))
            throw new IOException(Loc.T("가는 자리에 같은 이름이 이미 있다냥 — 덮지 않는다냥"));
        // 폴더째 옮기면 안 되는 경우: 자리가 이미 있음, 자리가 작품 폴더 안, 작품 폴더에 쪽 말고 다른 것이 있음
        bool filesOnly = spotExists || FolderPaths.IsUnder(target, book.Path) || BookScanner.HasOtherContent(book.Path);
        // 지금은 열리는데 옮기면 경로가 한도를 넘게 되는 작품은 안 옮김 — 폴더째면 안의 파일까지, 쪽만이면 쪽 이름
        int longest = filesOnly ? 1 + book.Pages.Select(p => p.Name.Length).DefaultIfEmpty(0).Max() : LongestInside(book.Path);
        if (target.Length + longest >= SortPlanner.MaxExplorerPath && book.Path.Length + longest < SortPlanner.MaxExplorerPath)
            throw new IOException(Loc.F($"옮기면 경로가 {SortPlanner.MaxExplorerPath}자를 넘어 탐색기로 못 연다냥 — 폴더 이름을 줄이고 다시 찾아 줘냥"));
        return filesOnly;
    }

    /// <summary>입력: 폴더 / 반환: 안에 든 파일의 가장 긴 상대 경로 + 구분자 1 (찌꺼기 이름의 파일은 안 셈, 링크는 안 따라감)</summary>
    private static int LongestInside(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        int root = Path.TrimEndingDirectorySeparator(folder).Length + 1;
        return 1 + Directory.EnumerateFiles(folder, "*", options).Where(f => !BookScanner.IsLitterFile(Path.GetFileName(f)))
            .Select(f => f.Length - root).DefaultIfEmpty(0).Max();
    }

    /// <summary>옮기기 하나를 함 — 다른 프로그램(동기화·백신)이 잠깐 쥔 것이면 잠시 뒤 다시 해 봄 (두 번까지)</summary>
    internal static void Retrying(Action move)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                move();
                return;
            }
            catch (Exception ex) when (attempt < RetryWaitsMs.Length && Transient(ex))
            {
                Thread.Sleep(RetryWaitsMs[attempt]);
            }
        }
    }

    /// <summary>입력: 예외 / 반환: 잠깐 막힌 것인지 (공유 위반·잠금 위반·접근 거부)</summary>
    private static bool Transient(Exception ex) =>
        ex is UnauthorizedAccessException || (ex is IOException && (ex.HResult & 0xFFFF) is 5 or 32 or 33);
}

/// <summary>옮긴 기록 파일 (작가 폴더의 .nekoorg\moved.json) — NekoOrganize의 언어로 나누기와 같은 자리·같은 꼴</summary>
internal static class MovedLog
{
    /// <summary>기록 파일의 이름</summary>
    internal const string FileName = "moved.json";   // loc:none

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>옮긴 기록을 작가 폴더의 기록 파일에 덧붙임 (한 번만 다시 씀, 임시 파일 뒤 교체)</summary>
    /// <remarks>있던 파일이 깨졌으면 덮지 않고 .broken-시각으로 비켜 둔 뒤 새로 시작함. 잠겼거나 못 쓰면 던짐 (잠긴 기록은 안 치움)</remarks>
    internal static void Append(string artist, IReadOnlyCollection<MovedRecord> added)
    {
        if (added.Count == 0) return;
        var dir = Path.Combine(artist, ArtistNames.RecordFolder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        var records = TryRead(path);
        // 깨진 기록은 비켜 둠
        if (records == null)
        {
            File.Move(path, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}"), overwrite: true);
            records = [];
        }
        records.AddRange(added);
        ImgIo.WriteAllTextAtomic(path, JsonSerializer.Serialize(records, JsonOpts));
    }

    /// <summary>입력: 작가 폴더 / 반환: 앞서 옮긴 기록의 '옮긴 자리 → 원래 자리' (기록이 없거나 못 읽으면 빈 것 — 아무것도 안 씀)</summary>
    internal static Dictionary<string, string> Origins(string artist)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var record in TryRead(Path.Combine(artist, ArtistNames.RecordFolder, FileName)) ?? []) map[record.To] = record.From;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return map;
    }

    /// <summary>입력: 기록 파일 / 반환: 기록 목록 (파일이 없으면 빈 목록), 내용이 깨졌으면 null</summary>
    /// <remarks>잠김·권한으로 못 읽으면 그대로 던짐 (깨진 것이 아님)</remarks>
    private static List<MovedRecord>? TryRead(string path)
    {
        if (!File.Exists(path)) return [];
        var text = File.ReadAllText(path);
        try
        {
            var records = JsonSerializer.Deserialize<List<MovedRecord>>(text, JsonOpts);
            return records != null && records.All(r => r is { From: not null, To: not null }) ? records : null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return null; }
    }
}
