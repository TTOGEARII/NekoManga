using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace NekoManga.Core.Gallery;

/// <summary>갤러리에서 받은 작품을 두는 폴더</summary>
public static class GalleryFolders
{
    /// <summary>받는 폴더의 이름 (사용자 결정)</summary>
    public const string Name = "nekono_hitomi";   // loc:none

    /// <summary>입력: 설정 / 반환: 지금 쓰는 받는 폴더 (고른 것, 없으면 내려받기 폴더 안 — 만들지는 않음)</summary>
    public static string InUse(AppSettings s) => s.GalleryRoot.Trim() is { Length: > 0 } chosen ? chosen : Path.Combine(Downloads(), Name);

    /// <summary>입력: 사용자가 고른 폴더 / 반환: 그 안의 받는 폴더 (고른 것이 이미 그 이름이면 그대로)</summary>
    public static string RootIn(string picked)
    {
        picked = Path.TrimEndingDirectorySeparator(picked);
        return IsRoot(picked) ? picked : Path.Combine(picked, Name);
    }

    /// <summary>시험용: 갤러리의 기록을 두는 폴더 (시험이 사용자의 설정 폴더에 안 쓰게)</summary>
    internal static string? RecordsOverride { get; set; }

    /// <summary>갤러리의 기록을 두는 폴더 — 앱의 설정 파일 옆 (받는 폴더에는 받은 그림과 번역 결과만 남김 — 사용자 결정)</summary>
    internal static string Records => RecordsOverride ?? AppSettings.SidePath("gallery");   // loc:none

    /// <summary>받아 놓고 번역이 남은 작품의 목록 파일</summary>
    public static string ToTranslate => Path.Combine(Records, "to-translate.json");   // loc:none

    /// <summary>찾기 칸의 자동 완성에 쓰는 태그 목록의 사본 (사용자가 고른 파일에서 — GalleryNameList)</summary>
    public static string Names => Path.Combine(Records, "names.json");   // loc:none

    /// <summary>입력: 작가 폴더 / 반환: 번역 줄이 그 작가의 기록을 둘 파일 (받는 폴더 바로 아래의 작가 폴더가 아니면 null — 기록은 그 작가 폴더 안에)</summary>
    internal static string? TranslatedLogOf(string artist)
    {
        artist = Path.TrimEndingDirectorySeparator(Path.GetFullPath(artist));
        if (Path.GetDirectoryName(artist) is not { } parent || !IsRoot(parent)) return null;
        // 받는 폴더를 바꿔 쓰면 같은 이름의 작가 폴더가 둘일 수 있어 경로의 지문을 붙임
        string mark = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(artist.ToLowerInvariant())))[..8].ToLowerInvariant();
        return Path.Combine(Records, "translated", $"{Path.GetFileName(artist)} {mark}.json");   // loc:none
    }

    /// <summary>입력: 폴더 / 반환: 받는 폴더의 이름인지</summary>
    private static bool IsRoot(string folder) => string.Equals(Path.GetFileName(folder), Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>반환: Windows의 내려받기 폴더 (사용자가 옮겨 뒀으면 옮긴 자리, 못 물으면 사용자 폴더 아래의 Downloads)</summary>
    private static string Downloads()
    {
        IntPtr at = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out at) == 0 && Marshal.PtrToStringUni(at) is { Length: > 0 } path) return path;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        finally { if (at != IntPtr.Zero) Marshal.FreeCoTaskMem(at); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");   // loc:none
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}
