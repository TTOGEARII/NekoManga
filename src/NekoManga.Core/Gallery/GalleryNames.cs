using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NekoManga.Core.Engine;
using NekoManga.Core.Library;

namespace NekoManga.Core.Gallery;

/// <summary>받은 작품이 놓일 자리</summary>
/// <param name="Artist">작가 폴더</param>
/// <param name="Folder">작품 폴더</param>
internal sealed record GalleryPlace(string Artist, string Folder);

/// <summary>받은 작품의 폴더 이름과 자리를 지음 (작가 폴더 창이 '제자리'로 보는 꼴 — ArtistNames)</summary>
/// <remarks>디스크의 이름이라 화면 언어를 따르지 않음</remarks>
internal static class GalleryNames
{
    /// <summary>작가도 모임도 없는 작품의 작가 폴더, 제목이 없는 작품의 이름</summary>
    private const string NoArtist = "작가 없음", NoTitle = "제목 없음";   // loc:none
    /// <summary>작가 폴더 이름의 한도와 남겨야 하는 제목의 길이 (글자 수)</summary>
    private const int MaxArtist = 60, MinTitle = 8;
    /// <summary>번역 결과의 파일 가운데 가장 긴 이름의 꼬리 (쪽 이름 뒤에 붙음 — 생성 글 그림을 쓰는 동안의 임시 파일)</summary>
    private const string LongestTail = "_webp.text-layer-t001.png.00000000.part";   // loc:none
    /// <summary>Windows가 장치로 여는 이름</summary>
    private static readonly HashSet<string> Devices = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })], StringComparer.OrdinalIgnoreCase);   // loc:none

    /// <summary>입력: 사이트의 글 / 반환: Windows 폴더 이름으로 쓸 수 있는 글 (남는 글자가 없으면 빈 글)</summary>
    /// <remarks>못 쓰는 글자는 모양이 닮은 전각으로 바꾸고, 안 보이는 글자(제어 글자·글의 방향을 바꾸는 글자)는 뺌. 빈칸은 하나로 줄이고 끝의 점·빈칸은 뗌 (Windows가 말없이 뗌)</remarks>
    internal static string Safe(string text)
    {
        var name = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) { if (name.Length > 0 && name[^1] != ' ') name.Append(' '); }
            else if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format) { }
            else if (rune.IsAscii && @"\/:*?""<>|".Contains((char)rune.Value)) name.Append(Wide((char)rune.Value));
            else name.Append(rune.ToString());
        }
        var safe = name.ToString().TrimEnd(' ', '.');
        if (safe.Length == 0) return "";
        // 점으로 시작하는 폴더는 작가 폴더의 훑기가 안 봄
        if (safe[0] == '.') safe = Wide('.') + safe[1..];
        // 장치 이름은 첫 점 앞까지만 봄
        int dot = safe.IndexOf('.');
        string head = (dot < 0 ? safe : safe[..dot]).TrimEnd(' ');
        return Devices.Contains(head) ? head + "_" + safe[head.Length..] : safe;

        static char Wide(char c) => (char)(c + 0xFEE0);
    }

    /// <summary>입력: 쪽 번호 (1부터) / 반환: 쪽 파일의 이름</summary>
    internal static string PageFile(int number) => string.Create(CultureInfo.InvariantCulture, $"{number:000}.webp");   // loc:none

    /// <summary>입력: 쪽 수 / 반환: 쪽 파일의 이름들 (차례대로)</summary>
    internal static IReadOnlyList<string> PageFiles(int count) => [.. Enumerable.Range(1, count).Select(PageFile)];

    /// <summary>입력: 작품 폴더의 이름 / 반환: 이름 끝의 작품 번호 (없으면 0)</summary>
    internal static int IdOf(string folder) =>
        Regex.Match(folder, @"\((\d+)\)$") is { Success: true } m && int.TryParse(m.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0;

    /// <summary>입력: 작품 폴더의 이름 / 반환: 끝의 번호를 뗀 제목 (번호가 없으면 이름 그대로)</summary>
    internal static string TitleOf(string folder) => IdOf(folder) > 0 ? folder[..folder.LastIndexOf('(')].TrimEnd() : folder;

    /// <summary>작품이 놓일 자리를 고름 (아무것도 안 만듦)</summary>
    /// <param name="info">작품</param>
    /// <param name="root">받는 폴더</param>
    /// <param name="dirExists">폴더가 있는지 묻는 함수 (번역·무검열 폴더는 이미 있는 이름을 씀)</param>
    /// <returns>&lt;받는 폴더&gt;\&lt;작가&gt;\&lt;자리&gt;\&lt;제목&gt; (&lt;번호&gt;) — 자리는 한국어판이면 번역, 무검열이면 무검열, 나머지는 미번역\언어 (모르는 언어는 미번역)</returns>
    /// <exception cref="IOException">받는 폴더의 경로가 너무 길어 이름을 줄여도 번역 결과가 탐색기의 한도를 넘음</exception>
    internal static GalleryPlace PlaceOf(GalleryInfo info, string root, Func<string, bool> dirExists)
    {
        string who = info.Artists.Concat(info.Groups).Select(Safe).FirstOrDefault(n => n.Length > 0) ?? NoArtist;
        string artist = Path.Combine(root, Cut(who, MaxArtist));
        string zone = info.BookLanguage == BookLanguage.Korean ? SortPlanner.TranslatedDir(artist, dirExists)
            : info.Uncensored ? ArtistNames.Uncensored.Select(n => Path.Combine(artist, n)).FirstOrDefault(dirExists) ?? Path.Combine(artist, ArtistNames.Uncensored[0])
            : ArtistNames.NameOf(info.BookLanguage) is { } language ? Path.Combine(artist, ArtistNames.Raw, language)
            : Path.Combine(artist, ArtistNames.Raw);

        string title = new[] { info.Title, info.JapaneseTitle }.Select(Safe).FirstOrDefault(n => n.Length > 0) ?? NoTitle;
        string number = string.Create(CultureInfo.InvariantCulture, $" ({info.Id})");
        // 작품 이름은 결과 폴더(<작품>\<작품>_neko\.neko\…)에서 한 번 더 나옴 → 남는 길이의 절반까지
        string last = PageFile(info.Pages.Count);
        int around = zone.Length + 1 + 1 + NekoResults.Suffix.Length + 1 + NekoResults.SidecarFolder.Length + 1 + Path.GetFileNameWithoutExtension(last).Length + LongestTail.Length;
        int room = (SortPlanner.MaxExplorerPath - 1 - around) / 2 - number.Length;
        if (room < MinTitle) throw new IOException(Loc.F($"받는 폴더의 경로가 너무 길다냥 — 더 짧은 자리로 바꿔 줘냥 ({root})"));
        return new GalleryPlace(artist, Path.Combine(zone, Cut(title, room) + number));
    }

    /// <summary>입력: 이름·한도 / 반환: 한도 안으로 자른 이름 (자르면 끝에 … — 이모지처럼 여러 칸을 쓰는 글자는 반으로 안 자름)</summary>
    private static string Cut(string name, int max)
    {
        if (name.Length <= max) return name;
        var cut = new StringBuilder(max);
        var letters = StringInfo.GetTextElementEnumerator(name);
        while (letters.MoveNext() && cut.Length + letters.GetTextElement().Length < max) cut.Append(letters.GetTextElement());
        return cut.ToString().TrimEnd(' ', '.') + "…";
    }
}
