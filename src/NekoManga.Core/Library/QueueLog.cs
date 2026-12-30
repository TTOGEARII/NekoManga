using System.Text.Json;
using NekoManga.Core.Gallery;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Library;

/// <summary>번역 줄이 돈 작품의 기록 (작가 폴더의 .nekoorg\translated.json — NekoOrganize가 안 쓰는 이름. 갤러리에서 받은 작가 폴더의 것은 앱의 설정 폴더에)</summary>
/// <remarks>작품이 끝날 때마다 씀 (앱이 꺼져도 그 작품까지는 남음). 다시 고르면 끝난 작품은 건너뛰고 덜 끝난 작품은 남은 쪽만 돎.
/// 디스크만으로는 글 없는 쪽과 번역에 실패해 검열 제거만 저장된 쪽을 못 가려서 번역까지 끝난 쪽을 적어 둠</remarks>
internal sealed class QueueLog
{
    /// <summary>기록 파일의 이름</summary>
    internal const string FileName = "translated.json";   // loc:none

    /// <summary>작품 하나의 기록</summary>
    /// <param name="Path">작품 폴더</param>
    /// <param name="Pages">그때의 쪽 수</param>
    /// <param name="Done">번역까지 끝난 쪽의 파일 이름</param>
    /// <param name="State">끝난 상태 (BookRunState의 이름)</param>
    /// <param name="FinishedAt">끝난 때 (ISO 8601)</param>
    /// <param name="Target">번역한 언어</param>
    /// <param name="Sign">그때의 쪽 목록의 서명 (쪽의 이름·길이 — 달라졌으면 기록을 안 믿음)</param>
    internal sealed record Entry(string Path, int Pages, List<string> Done, string State, string FinishedAt, string Target, string? Sign = null);

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>결과 자리를 셈할 때 쓰는 설정 (출력 폴더를 비움 = 작품 안의 &lt;작품 이름&gt;_neko)</summary>
    internal static readonly AppSettings InPlace = new() { OutputRoot = "" };

    private readonly string _path;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _changed, _broken, _unread;

    private QueueLog(string path) => _path = path;

    /// <summary>입력: 작가 폴더 / 반환: 기록 (파일이 없으면 빈 것, 깨졌으면 빈 것으로 시작하고 저장할 때 옛 파일을 비켜 둠)</summary>
    internal static QueueLog Load(string artist)
    {
        var log = new QueueLog(GalleryFolders.TranslatedLogOf(artist) ?? Path.Combine(artist, ArtistNames.RecordFolder, FileName));
        // 잠겼거나 못 읽은 기록은 없는 셈 침 (덜 끝난 작품은 결과물이 없는 쪽으로 가림) — 저장할 때 다시 읽어 합침
        try { log.ReadFile(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log._entries.Clear(); log._unread = true; }
        return log;
    }

    /// <summary>파일의 기록을 들임 (이미 든 작품은 그대로 둠). 깨진 파일이면 표시만 함. 못 읽으면 던짐</summary>
    private void ReadFile()
    {
        if (!File.Exists(_path)) return;
        string text = "";
        BookMover.Retrying(() => text = File.ReadAllText(_path));
        try
        {
            foreach (var entry in JsonSerializer.Deserialize<List<Entry>>(text, JsonOpts) ?? [])
                if (entry is { Path.Length: > 0, Done: not null }) _entries.TryAdd(entry.Path, entry);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { _broken = true; }
    }

    /// <summary>기록된 작품들</summary>
    internal IEnumerable<Entry> Entries => _entries.Values;

    /// <summary>입력: 작품 / 반환: 쪽 목록의 서명 (쪽의 이름·길이 — 옮겨도 그대로, 쪽이 늘거나 줄거나 갈아 끼워지면 달라짐)</summary>
    internal static string SignOf(ArtistBook book)
    {
        var text = string.Join("\n", book.Pages.Select(p => $"{p.Name.ToLowerInvariant()}|{p.Length}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
    }

    /// <summary>입력: 기록·작품 / 반환: 그 기록을 쓴 뒤로 작품의 쪽이 그대로인지 (아니면 기록의 끝난 쪽을 못 믿음)</summary>
    internal static bool Matches(Entry entry, ArtistBook book) => entry.Sign == SignOf(book);

    /// <summary>입력: 작품 폴더 / 반환: 그 작품의 기록 (없으면 null)</summary>
    internal Entry? Get(string bookPath) => _entries.GetValueOrDefault(Path.TrimEndingDirectorySeparator(bookPath));

    /// <summary>작품을 돈 결과를 적음 (그 작품의 옛 기록을 바꿈)</summary>
    /// <param name="donePages">번역까지 끝난 쪽의 파일 이름 (앞서 끝난 쪽 포함)</param>
    internal void Put(ArtistBook book, IEnumerable<string> donePages, BookRunState state, DateTime now, string target)
    {
        _entries[book.Path] = new Entry(book.Path, book.Pages.Count, [.. donePages.Distinct(StringComparer.OrdinalIgnoreCase)], state.ToString(), now.ToString("o"), target, SignOf(book));
        _changed = true;
    }

    /// <summary>옮긴 작품의 기록을 새 자리로 옮겨 적음</summary>
    internal void Rename(string from, string to)
    {
        if (!_entries.Remove(Path.TrimEndingDirectorySeparator(from), out var entry)) return;
        to = Path.TrimEndingDirectorySeparator(to);
        _entries[to] = entry with { Path = to };
        _changed = true;
    }

    /// <summary>입력: 작품 / 반환: 기록에 끝났다고 적혀 있고 번역 줄이 받는 쪽마다 결과물이 있는지 (쪽이 늘었으면 그 쪽의 결과가 없어 덜 끝난 작품)</summary>
    internal bool IsDone(ArtistBook book)
    {
        if (Get(book.Path) is not { } entry || entry.State != nameof(BookRunState.Done)) return false;
        try
        {
            return Enumerable.Range(0, book.Pages.Count).Where(i => ImgIo.IsImageFile(book.Pages[i].Name))
                .All(i => PipelineRunner.HasResultFor(PipelineRunner.OutputPathFor(InPlace, book.PagePath(i)), book.PagePath(i)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    /// <summary>입력: 작품 / 반환: 기록에 덜 끝났다고(일부·멈춤) 적혀 있고 쪽이 그대로인지</summary>
    internal bool IsUnfinished(ArtistBook book) =>
        Get(book.Path) is { } entry && Matches(entry, book) && entry.State != nameof(BookRunState.Done);

    /// <summary>바뀐 것이 있으면 파일에 씀 (임시 파일 뒤 교체). 읽을 때 깨져 있던 파일은 .broken-시각으로 비켜 둠</summary>
    /// <remarks>못 쓰면 던짐 (부르는 쪽이 알림)</remarks>
    internal void Save()
    {
        if (!_changed) return;
        // 읽을 때 못 읽었으면 지금 읽어 합침 (안 합치면 다른 작품의 기록을 지움). 아직 못 읽으면 던짐
        if (_unread) { ReadFile(); _unread = false; }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        if (_broken && File.Exists(_path))
            File.Move(_path, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{_path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}"), overwrite: true);
        _broken = false;
        ImgIo.WriteAllTextAtomic(_path, JsonSerializer.Serialize(_entries.Values.OrderBy(e => e.Path, StringComparer.OrdinalIgnoreCase).ToList(), JsonOpts));
        _changed = false;
    }
}

/// <summary>번역 줄에서 작품 하나의 돌 쪽을 고름</summary>
internal static class QueuePages
{
    /// <summary>입력: 작품·기록 / 반환: 이번에 돌 쪽과 작품의 모든 쪽 (번역 줄이 받는 것만 — 전체 경로, 쪽 차례)</summary>
    /// <remarks>기록이 있고 쪽이 그대로면 기록의 끝난 쪽을 뺀 것, 아니면 결과물이 없는 쪽. 남은 쪽이 없으면(다 끝난 작품을 사용자가 고름) 전부</remarks>
    internal static (IReadOnlyList<string> Files, IReadOnlyList<string> AllFiles) For(ArtistBook book, QueueLog log)
    {
        var all = Enumerable.Range(0, book.Pages.Count).Where(i => ImgIo.IsImageFile(book.Pages[i].Name)).Select(book.PagePath).ToList();
        List<string> left;
        if (log.Get(book.Path) is { } entry && QueueLog.Matches(entry, book))
        {
            var done = entry.Done.ToHashSet(StringComparer.OrdinalIgnoreCase);
            left = [.. all.Where(f => !done.Contains(Path.GetFileName(f)))];
        }
        else left = [.. all.Where(f => !HasResult(f))];
        return (left.Count > 0 ? left : all, all);
    }

    /// <summary>입력: 원고 쪽 / 반환: 작품 안의 결과 자리에 그 쪽의 결과물이 있는지 (못 보면 없는 것으로 — 다시 돎)</summary>
    private static bool HasResult(string file)
    {
        try { return PipelineRunner.HasResultFor(PipelineRunner.OutputPathFor(QueueLog.InPlace, file), file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }
}
