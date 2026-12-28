// NekoManga 결과 폴더(…_neko) 읽기: owner 기록으로 원본 작품을 찾고 번역이 끝났는지 가림 (읽기만 하고 아무것도 쓰지 않음)
using System.Security.Cryptography;
using System.Text.Json;
using IoPath = System.IO.Path;

namespace NekoManga.Core.Library;

/// <summary>NekoManga 결과 폴더의 번역 상태</summary>
public enum NekoState
{
    /// <summary>원본의 모든 쪽에 짝이 맞는 결과 쪽이 있음</summary>
    Finished,
    /// <summary>원본은 찾았지만 결과 쪽이 덜 찼음 (번역 중)</summary>
    InProgress,
    /// <summary>원본을 못 찾음</summary>
    NoSource,
}

/// <summary>결과 쪽 하나의 주인 기록 (결과 폴더의 .neko 안, 쪽 이름에서 확장자를 뗀 이름의 .owner) — 필드 이름은 NekoManga가 쓰는 json 그대로</summary>
/// <param name="Source">원본 쪽의 전체 경로</param>
/// <param name="SrcLen">원본 쪽의 바이트 길이</param>
/// <param name="SrcHash">원본 쪽 내용의 지문 (SHA-256 앞 16바이트, 16진수 32자). 옛 기록은 없음 (null이나 빈 글)</param>
public sealed record NekoOwner(string Source, long SrcLen, string? SrcHash);

/// <summary>결과 폴더 하나를 읽은 것</summary>
/// <param name="Path">결과 폴더의 전체 경로</param>
/// <param name="SourcePath">원본 작품 폴더. 못 찾으면 null</param>
/// <param name="State">끝남·번역 중·원본 없음</param>
/// <param name="Unreadable">있는데 못 읽은 owner 수 + 지문을 못 낸 원본 쪽 수 (짝이 없는 것으로 쳤음 — 부르는 쪽이 알림)</param>
public sealed record NekoResult(string Path, string? SourcePath, NekoState State, int Unreadable = 0)
{
    /// <summary>원본 작품의 이름 — 원본 폴더가 있으면 그 이름, 없으면 결과 폴더 이름에서 끝의 _neko를 뗀 것</summary>
    public string SourceName => SourcePath is { } source ? NameOf(source) : WithoutSuffix(NameOf(Path));

    /// <summary>폴더의 이름 (드라이브 뿌리면 경로 그대로)</summary>
    private static string NameOf(string folder) =>
        IoPath.GetFileName(IoPath.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;

    /// <summary>결과 폴더 이름이면 끝의 _neko를 뗌</summary>
    private static string WithoutSuffix(string name) =>
        NekoResults.IsResultFolder(name) ? name[..^NekoResults.Suffix.Length] : name;
}

/// <summary>NekoManga가 번역해 놓은 결과 폴더(…_neko)를 읽음 — 쪽마다 .neko 안의 owner에 적힌 원본으로 원본 작품을 찾고, 원본의 쪽에 빠짐없이 짝이 있으면 끝난 것으로 봄</summary>
/// <remarks>
/// NekoManga는 끝남 표시를 남기지 않아서 "원본의 모든 쪽에 짝이 맞는 owner가 있다"가 끝남의 전부.
/// 글 없는 쪽과 무검열화 뒤 번역에 실패한 쪽은 디스크로 구별되지 않음 (둘 다 png와 owner만 있음) → "쪽이 다 있다"까지만 보장.
/// 같은 원본으로 보는 기준은 NekoManga의 ResultOwner와 같음 (SameSource) — 지금 지문을 못 낸 경우만 다름 (여기서는 짝이 아님)
/// </remarks>
public static class NekoResults
{
    /// <summary>결과 폴더 이름의 끝 (NekoManga 기본 자리는 작품 폴더 안의 작품이름_neko)</summary>
    public const string Suffix = "_neko";   // loc:none

    /// <summary>결과 폴더 안의 사이드카 폴더 (쪽이 아님)</summary>
    public const string SidecarFolder = ".neko";   // loc:none

    private const string OwnerExtension = ".owner";   // loc:none

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    /// <summary>폴더 이름이 NekoManga 결과 폴더인지</summary>
    /// <param name="name">폴더 이름 (경로 없이)</param>
    /// <returns>끝이 _neko(대소문자 무시)이고 그 앞에 글자가 있으면 true. _neko만이거나 _nekoorg처럼 뒤에 더 붙으면 false</returns>
    public static bool IsResultFolder(string name) =>
        name.Length > Suffix.Length && name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>결과 폴더 하나를 읽어 원본을 찾고 끝났는지 가림</summary>
    /// <param name="resultFolder">결과 폴더의 전체 경로 (끝 구분자 없이)</param>
    /// <param name="hashOf">원본 쪽 파일의 지문을 내는 함수. 기본은 HashOf (시험이 대신 줌)</param>
    /// <returns>원본을 owner가 가리키는 폴더에서, 못 찾으면 결과 폴더의 부모에서 찾음. 원본의 쪽이 하나도 빠짐없이 어떤 결과 쪽의 owner와 같은 원본이면 Finished, 아니면 InProgress. 원본이 없으면 NoSource</returns>
    /// <remarks>맨 위의 쪽만 결과 쪽으로 봄 (.neko 안은 쪽이 아님). owner를 못 읽은 쪽·지문을 못 낸 원본 쪽은 짝이 없는 것으로 치고 계속 감(Unreadable에 셈). 폴더를 못 읽는 오류는 그대로 올려 부르는 쪽이 그 결과의 실패로 알림</remarks>
    public static NekoResult Read(string resultFolder, Func<string, string>? hashOf = null)
    {
        hashOf ??= HashOf;
        var (owners, unreadable) = OwnersOf(resultFolder);
        var (folder, pages) = FindSource(resultFolder, owners);
        if (folder is null) return new NekoResult(resultFolder, null, NekoState.NoSource, unreadable);   // 원본이 없으면 끝났는지 따질 수 없음
        // 원본의 쪽마다 그 이름을 가리키는 owner 가운데 같은 원본이 있어야 끝남 (지문을 못 낸 쪽을 다 세게 모든 쪽을 봄)
        var unhashed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string Hash(string file)
        {
            var hash = hashOf(file);
            if (hash.Length == 0) unhashed.Add(file);
            return hash;
        }
        var byName = owners.ToLookup(o => IoPath.GetFileName(o.Source), StringComparer.OrdinalIgnoreCase);
        var matched = pages.Select(p => byName[p.Name].Any(o => SameSource(o, IoPath.Combine(folder, p.Name), p.Length, Hash))).ToList();
        return new NekoResult(resultFolder, folder, matched.All(m => m) ? NekoState.Finished : NekoState.InProgress, unreadable + unhashed.Count);
    }

    /// <summary>결과에 식자 기록(.neko\&lt;쪽 이름&gt;.json)이 하나라도 있는지 — 번역한 결과에만 생김 (검열 제거만 한 결과에는 없음)</summary>
    /// <param name="resultFolder">결과 폴더</param>
    /// <param name="pages">결과의 쪽</param>
    public static bool HasLetters(string resultFolder, IEnumerable<BookPage> pages) =>
        pages.Any(p => File.Exists(IoPath.Combine(resultFolder, SidecarFolder, IoPath.GetFileNameWithoutExtension(p.Name) + ".json")));   // loc:none

    /// <summary>폴더 안에 NekoManga의 owner 기록(.neko\*.owner)이 있는지 — 이름(_neko)을 뗀 결과 폴더도 알아봄</summary>
    /// <returns>있으면 true, 없으면 false, 못 읽으면 null (결과인지 모름 — 부르는 쪽이 알림)</returns>
    public static bool? HasOwners(string folder)
    {
        try
        {
            var sidecar = IoPath.Combine(folder, SidecarFolder);
            return Directory.Exists(sidecar) && Directory.EnumerateFiles(sidecar, "*" + OwnerExtension).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>작품 폴더 안에 아직 모르는 NekoManga 결과 폴더가 있는지 (이름이 _neko로 끝나거나 owner 기록이 있음 — 못 읽으면 있는 것으로 봄)</summary>
    /// <param name="known">이미 아는 결과로 치고 넘어갈 폴더 경로들</param>
    internal static bool NewResultInside(string folder, HashSet<string> known)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return Directory.EnumerateDirectories(folder, "*", options).Any(d =>
                !known.Contains(d) && IoPath.GetFileName(d) != SidecarFolder
                && (IsResultFolder(IoPath.GetFileName(d)) || HasOwners(d) != false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    /// <summary>결과 폴더의 owner들이 원본으로 가리키는 작품 폴더들 (지문을 안 냄 — 얽힌 원본을 찾는 데 씀)</summary>
    /// <param name="resultFolder">결과 폴더</param>
    /// <returns>원본 폴더의 전체 경로들 (겹치지 않게)</returns>
    /// <param name="complete">있는 owner를 다 읽었는지 (false면 원본이 더 있을 수 있음)</param>
    /// <remarks>폴더를 못 읽으면 던짐</remarks>
    public static IReadOnlyList<string> SourceFolders(string resultFolder, out bool complete)
    {
        var (owners, unreadable) = OwnersOf(resultFolder);
        complete = unreadable == 0;
        return [.. owners.Select(o => IoPath.GetDirectoryName(o.Source)).Where(d => !string.IsNullOrEmpty(d)).Select(d => d!).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>쪽 하나의 owner 파일(json)을 읽음</summary>
    /// <param name="path">owner 파일의 경로</param>
    /// <returns>기록. 파일이 없거나 못 읽거나(잠김·깨짐) 원본 경로로 못 쓰는 기록이면 null</returns>
    internal static NekoOwner? ReadOwner(string path)
    {
        try
        {
            var owner = JsonSerializer.Deserialize<NekoOwner>(File.ReadAllText(path), JsonOpts);
            // 원본 경로가 없거나 경로로 못 쓰는 글자가 있으면 짝을 지을 수 없음
            if (owner is null || string.IsNullOrWhiteSpace(owner.Source) || owner.Source.IndexOfAny(IoPath.GetInvalidPathChars()) >= 0) return null;
            return owner;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;   // 그 쪽만 짝이 없는 것으로 둠
        }
    }

    /// <summary>원본 쪽 파일 내용의 지문 — NekoManga가 owner에 적는 SrcHash와 같은 꼴</summary>
    /// <param name="file">원본 쪽 파일</param>
    /// <returns>전체 SHA-256의 앞 16바이트를 16진수(대문자) 32자로. 못 읽으면 빈 글 (지문이 적힌 owner와는 짝이 안 맞음)</returns>
    /// <remarks>다른 프로그램(NekoManga)이 쥔 파일도 읽도록 공유를 열어 둠</remarks>
    internal static string HashOf(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(fs), 0, 16);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>owner가 이 원본 쪽의 것인지 (NekoManga의 ResultOwner와 같은 기준 — 지문을 못 낸 경우만 다름)</summary>
    /// <param name="o">쪽 하나의 owner</param>
    /// <param name="sourceFile">원본 쪽 파일의 전체 경로</param>
    /// <param name="length">그 파일의 바이트 길이</param>
    /// <param name="hashOf">파일 내용의 지문을 내는 함수 (이름·길이가 맞고 owner에 지문이 적혀 있을 때만 부름)</param>
    /// <returns>전체 경로가 같으면 true (고쳐 저장한 원본도). 아니면 파일 이름·길이가 같고, owner에 지문이 없거나 (대소문자 무시로) 같을 때 true</returns>
    /// <remarks>지금 지문을 못 냈으면(빈 글) 짝이 아닌 것으로 봄 — NekoManga(ResultOwner.MatchesSource)는 같은 것으로 보지만 여기서는 잘못 끝났다고 보는 쪽이 더 나쁨</remarks>
    internal static bool SameSource(NekoOwner o, string sourceFile, long length, Func<string, string> hashOf)
    {
        if (string.Equals(o.Source, sourceFile, StringComparison.OrdinalIgnoreCase)) return true;   // 경로가 같으면 같은 원본
        // 폴더를 옮겨도 이름과 길이는 그대로 (이름만 같은 다른 원본은 길이가 다름)
        if (o.SrcLen != length || !string.Equals(IoPath.GetFileName(o.Source), IoPath.GetFileName(sourceFile), StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrEmpty(o.SrcHash)) return true;   // 옛 기록은 지문이 없어 이름·길이까지만 봄
        return string.Equals(o.SrcHash, hashOf(sourceFile), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>결과 쪽마다 .neko 안의 owner를 읽음</summary>
    /// <returns>읽힌 owner들과, 있는데 못 읽은 owner 수 (없는 owner는 번역 전 쪽이라 안 셈)</returns>
    private static (List<NekoOwner> Owners, int Unreadable) OwnersOf(string resultFolder)
    {
        var owners = new List<NekoOwner>();
        int unreadable = 0;
        foreach (var page in BookScanner.ListPages(resultFolder))
        {
            var path = IoPath.Combine(resultFolder, SidecarFolder, IoPath.GetFileNameWithoutExtension(page.Name) + OwnerExtension);
            if (ReadOwner(path) is { } owner) owners.Add(owner);
            else if (File.Exists(path)) unreadable++;   // 있는데 못 읽음 (잠김·깨짐)
        }
        return (owners, unreadable);
    }

    /// <summary>원본 작품 폴더와 그 쪽을 찾음</summary>
    /// <param name="resultFolder">결과 폴더</param>
    /// <param name="owners">읽힌 owner들</param>
    /// <returns>owner가 가리키는 폴더 가운데 쪽이 든 것에서 가장 많이 가리키는 폴더 (같으면 먼저 나온 것). 없으면 결과 폴더의 부모 — owner의 원본 이름이 다 그 부모의 쪽일 때 (NekoManga 기본 자리). 그것도 아니면 (null, 빈 목록)</returns>
    private static (string? Folder, IReadOnlyList<BookPage> Pages) FindSource(string resultFolder, List<NekoOwner> owners)
    {
        var pointed = owners.Select(SourceFolderOf).OfType<string>()
            .GroupBy(f => f, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count());
        foreach (var group in pointed)
        {
            var pages = BookScanner.ListPages(group.Key);
            if (pages.Count > 0) return (group.Key, pages);   // 없는 폴더나 쪽이 없는 폴더는 원본이 아님 (비교할 쪽이 없으면 "다 있다"가 되어 버림)
        }
        // 가리키는 폴더가 없으면 NekoManga 기본 자리 (작품 폴더 안의 결과)라고 봄 — 작품 폴더 이름을 바꾼 경우. owner가 없으면 근거가 없음
        if (owners.Count > 0 && IoPath.GetDirectoryName(resultFolder) is { } parent)
        {
            var pages = BookScanner.ListPages(parent);
            var names = pages.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (pages.Count > 0 && owners.All(o => names.Contains(IoPath.GetFileName(o.Source)))) return (parent, pages);   // 쪽이 있고 owner의 원본 이름이 다 그 안에 있음
        }
        return (null, []);
    }

    /// <summary>owner가 가리키는 원본 쪽이 든 폴더</summary>
    /// <returns>폴더. 전체 경로가 아니면 null (상대 경로는 어디인지 모름)</returns>
    private static string? SourceFolderOf(NekoOwner o) =>
        IoPath.IsPathFullyQualified(o.Source) ? IoPath.GetDirectoryName(o.Source) : null;
}
