using System.Text.Json;
using NekoManga.Core.Library;

namespace NekoManga.Core.Tests;

/// <summary>임시 폴더에 작품 폴더를 만드는 도우미 — 훑기·옮기기 시험은 파일의 이름·크기만 보므로 쪽은 작은 가짜 파일</summary>
internal static class LibraryTestHelpers
{
    /// <summary>폴더를 만들고 그 안에 쪽 파일들을 씀. 파일마다 길이가 다름 (10, 11, 12 …)</summary>
    public static string MakeBook(string folder, params string[] pageNames)
    {
        Directory.CreateDirectory(folder);
        for (int i = 0; i < pageNames.Length; i++)
            File.WriteAllBytes(Path.Combine(folder, pageNames[i]), new byte[10 + i]);
        return folder;
    }

    /// <summary>쪽이 n장인 작품 폴더 (001.jpg …)</summary>
    public static string MakeBook(string folder, int pages) =>
        MakeBook(folder, [.. Enumerable.Range(1, pages).Select(i => $"{i:000}.jpg")]);

    /// <summary>정션(이어 붙인 폴더)을 만듦: link가 target을 가리킴. 지울 때는 Directory.Delete(link) — 가리키는 폴더는 그대로</summary>
    public static void MakeJunction(string link, string target)
    {
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
               { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!)
            p.WaitForExit(15000);
        Assert.True(Directory.Exists(link) && Directory.GetFileSystemEntries(link).Length == Directory.GetFileSystemEntries(target).Length, "전제: 정션을 만들 수 있다(NTFS)");
    }

    /// <summary>결과 쪽 하나의 주인 기록을 씀 (결과 폴더의 .neko 안 — NekoManga가 쓰는 꼴)</summary>
    public static void Own(string resultFolder, string resultPage, string sourceFile, long srcLen, string? srcHash = null)
    {
        var dir = Path.Combine(resultFolder, ".neko");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, Path.GetFileNameWithoutExtension(resultPage) + ".owner"),
            JsonSerializer.Serialize(new { Source = sourceFile, SrcLen = srcLen, SrcHash = srcHash }));
    }

    /// <summary>작품의 쪽마다 결과 폴더에 결과물과 주인 기록을 씀 (NekoManga가 번역해 둔 꼴)</summary>
    /// <param name="lettered">결과마다 식자 정보를 둘지 (없으면 검열 제거만 돌린 결과)</param>
    /// <param name="letteredPages">식자 정보를 둘 쪽 수 (앞에서부터 — null이면 전부)</param>
    /// <param name="sourceAs">주인 기록에 적을 원고 경로 (옮긴 작품을 흉내 냄 — null이면 지금 경로). 적는 지문은 진짜 내용의 것</param>
    /// <param name="skip">결과를 안 만들 쪽 (덜 끝난 작품)</param>
    /// <param name="asIs">원본 그대로 둔 쪽 (결과가 png가 아니라 원고의 확장자)</param>
    public static void TranslateInto(string resultFolder, string book, bool lettered = true, Func<string, bool>? skip = null, Func<string, bool>? asIs = null,
        int? letteredPages = null, Func<string, string>? sourceAs = null)
    {
        Directory.CreateDirectory(Path.Combine(resultFolder, ".neko"));
        int done = 0;
        foreach (var page in Directory.GetFiles(book).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(page);
            if (skip?.Invoke(name) == true) continue;
            // 결과 이름: 01.jpg → 01_jpg.png, 01.png → 01.png
            string ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
            string stem = Path.GetFileNameWithoutExtension(name) + (ext == "png" ? "" : "_" + ext);
            string resultPage = stem + (asIs?.Invoke(name) == true ? "." + ext : ".png");
            File.WriteAllBytes(Path.Combine(resultFolder, resultPage), [1, 2, 3]);
            if (sourceAs == null) Own(resultFolder, resultPage, page, new FileInfo(page).Length);
            else Own(resultFolder, resultPage, sourceAs(page), new FileInfo(page).Length, NekoResults.HashOf(page));
            if (lettered && (letteredPages == null || done < letteredPages)) File.WriteAllText(Path.Combine(resultFolder, ".neko", stem + ".json"), "{}");
            done++;
        }
    }

    /// <summary>작가 폴더를 훑음</summary>
    public static ScanResult Scan(string artist) => BookScanner.Scan(artist);

    /// <summary>훑은 작품 가운데 그 폴더의 것</summary>
    public static ArtistBook BookAt(this IEnumerable<ArtistBook> books, string folder) =>
        books.Single(b => string.Equals(b.Path, folder, StringComparison.OrdinalIgnoreCase));
}
