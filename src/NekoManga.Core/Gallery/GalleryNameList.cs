using System.Text.Json;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Gallery;

/// <summary>자동 완성에 뜨는 이름 하나</summary>
/// <param name="Kind">종류</param>
/// <param name="Name">이름 (작은 글자, 낱말 사이는 빈칸)</param>
/// <param name="Works">그 이름이 붙은 작품 수 (모르면 0)</param>
public sealed record GalleryName(GalleryTermKind Kind, string Name, int Works);

/// <summary>찾기 칸에 넣을 제안 하나</summary>
/// <param name="Name">이름</param>
/// <param name="Text">칸에 넣을 글 ("종류:이름", 빼는 말을 치고 있었으면 앞의 - 까지)</param>
/// <param name="Start">이 글이 대신할 자리의 처음 (끝은 커서)</param>
public sealed record GallerySuggestion(GalleryName Name, string Text, int Start);

/// <summary>찾기 칸의 자동 완성 — 사용자가 고른 태그 목록 파일의 이름에서 찾음 (앱에는 이름이 안 들어 있음)</summary>
/// <remarks>파일의 꼴: {"artist": [{"s": 이름, "t": 작품 수}, …], "group": …, "series": …, "character": …, "tag": …, "female": …, "male": …}. 입력금지 태그는 읽을 때 버림</remarks>
public sealed class GalleryNameList
{
    /// <summary>종류를 안 적었을 때 찾기 시작하는 글자 수, 낱말 가운데까지 보기 시작하는 글자 수</summary>
    private const int LeastPlain = 2, LeastInside = 3;

    /// <summary>작품의 종류 (목록 파일에 없어 늘 있음)</summary>
    private static readonly GalleryName[] Types = [.. new[] { "doujinshi", "manga", "artistcg", "gamecg", "imageset" }.Select(n => new GalleryName(GalleryTermKind.Type, n, 0))];   // loc:none

    private readonly GalleryName[] _names;

    private GalleryNameList(GalleryName[] names) => _names = names;

    /// <summary>이름의 수</summary>
    public int Count => _names.Length;

    /// <summary>입력: 태그 목록 파일의 글 / 반환: 그 이름들 (찾기 칸에 그대로 못 넣는 이름은 뺌)</summary>
    /// <exception cref="InvalidDataException">태그 목록이 아님 (읽을 이름이 하나도 없음)</exception>
    public static GalleryNameList Parse(string json)
    {
        var names = new List<GalleryName>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var list in doc.RootElement.EnumerateObject())
                    if (list.Value.ValueKind == JsonValueKind.Array && Enum.TryParse<GalleryTermKind>(list.Name, ignoreCase: true, out var kind))
                        foreach (var item in list.Value.EnumerateArray())
                            if (NameOf(kind, item) is { } name) names.Add(name);
        }
        catch (JsonException) { }
        return names.Count > 0 ? new GalleryNameList([.. names]) : throw new InvalidDataException(Loc.T("태그 목록으로 읽을 수 없는 파일이다냥"));
    }

    /// <summary>입력: 종류·목록의 한 칸 / 반환: 그 이름 (이름이 없거나, 찾기 칸에 못 넣거나, 입력금지 태그면 null)</summary>
    private static GalleryName? NameOf(GalleryTermKind kind, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("s", out var s) || s.ValueKind != JsonValueKind.String) return null;   // loc:none
        string name;
        try { name = s.GetString()!.Trim().ToLowerInvariant(); }
        catch (InvalidOperationException) { return null; }   // 짝 잃은 반쪽 글자가 든 이름
        // 찾기 칸은 _ 를 빈칸으로, 이어진 빈칸을 하나로 읽고 큰따옴표를 뗌
        if (name.Length == 0 || name.Contains('"') || Regex.IsMatch(name, @"_|\s\s|[^\S ]")) return null;
        if (kind is GalleryTermKind.Tag or GalleryTermKind.Female or GalleryTermKind.Male && GalleryInfo.IsMinorTag(name)) return null;
        return new GalleryName(kind, name, item.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out int works) ? works : 0);   // loc:none
    }

    /// <summary>고른 파일을 읽어 보고 앱의 자리에 사본을 둠 (원래 파일이 없어져도 되게)</summary>
    /// <param name="file">사용자가 고른 태그 목록 파일</param>
    /// <param name="to">사본을 둘 자리</param>
    /// <returns>읽은 이름들</returns>
    /// <exception cref="InvalidDataException">태그 목록이 아님 (있던 사본은 그대로)</exception>
    /// <exception cref="IOException">못 읽거나 못 씀</exception>
    public static GalleryNameList Import(string file, string to)
    {
        string json = File.ReadAllText(file);
        var names = Parse(json);
        ImgIo.WriteAllTextAtomic(to, json);
        return names;
    }

    /// <summary>입력: 사본의 자리 / 반환: 이름들 (없거나 못 읽으면 null)</summary>
    public static GalleryNameList? Load(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { return null; }
    }

    /// <summary>찾기 칸에서 치던 말에 맞는 이름들</summary>
    /// <param name="text">찾기 칸의 글</param>
    /// <param name="caret">커서의 자리 (낱말의 끝일 때만 뜸)</param>
    /// <param name="most">가장 많이 돌려줄 수</param>
    /// <returns>제안들 — 똑같은 이름 → 처음부터 맞는 이름 → 둘째 낱말부터 맞는 이름 → 낱말 가운데가 맞는 이름, 그 안에서는 작품이 많은 것부터</returns>
    public IReadOnlyList<GallerySuggestion> Suggest(string text, int caret, int most = 12)
    {
        if (caret <= 0 || caret > text.Length || char.IsWhiteSpace(text[caret - 1]) || (caret < text.Length && !char.IsWhiteSpace(text[caret]))) return [];
        var words = GalleryQuery.Words(text[..caret]).ToList();
        // 종류가 없는 낱말은 앞 이름에 이어지니 종류가 붙은 마지막 낱말부터 보고, 맞는 이름이 없으면 그 뒤의 낱말을 새 말로 봄
        for (int i = Math.Max(0, words.FindLastIndex(w => w.Colon >= 0)); i < words.Count; i++)
        {
            var (word, colon, start) = words[i];
            bool exclude = word.StartsWith('-');
            GalleryTermKind? kind = null;
            if (colon >= 0)
            {
                if (!Enum.TryParse<GalleryTermKind>(word[(exclude ? 1 : 0)..colon], ignoreCase: true, out var known)) continue;
                kind = known;
            }
            string head = colon >= 0 ? word[(colon + 1)..] : exclude ? word[1..] : word;
            string typed = GalleryQuery.Named(string.Join(' ', words.Skip(i + 1).Select(w => w.Word).Prepend(head)));
            if (kind == null && typed.Length < LeastPlain) continue;
            var found = Find(kind, typed, most);
            if (found.Count > 0) return [.. found.Select(n => new GallerySuggestion(n, new GalleryTerm(n.Kind, n.Name, exclude).Text, start))];
        }
        return [];
    }

    /// <summary>입력: 종류 (null이면 모두)·친 글·수 / 반환: 맞는 이름들 (좋은 것부터)</summary>
    private List<GalleryName> Find(GalleryTermKind? kind, string typed, int most)
    {
        var best = new List<(int Rank, GalleryName Name)>();   // 좋은 것부터, most개까지
        foreach (var name in kind == GalleryTermKind.Type ? Types : _names)
        {
            if ((kind != null && name.Kind != kind) || Rank(name.Name, typed) is not { } rank) continue;
            int at = best.Count;
            while (at > 0 && Before((rank, name), best[at - 1])) at--;
            if (at >= most) continue;
            best.Insert(at, (rank, name));
            if (best.Count > most) best.RemoveAt(most);
        }
        return [.. best.Select(b => b.Name)];

        static bool Before((int Rank, GalleryName Name) a, (int Rank, GalleryName Name) b) =>
            a.Rank != b.Rank ? a.Rank < b.Rank : a.Name.Works != b.Name.Works ? a.Name.Works > b.Name.Works : string.CompareOrdinal(a.Name.Name, b.Name.Name) < 0;
    }

    /// <summary>입력: 이름·친 글 / 반환: 맞는 정도 (작을수록 좋음, 안 맞으면 null)</summary>
    private static int? Rank(string name, string typed)
    {
        int at = name.IndexOf(typed, StringComparison.Ordinal);
        if (at < 0) return null;
        if (at == 0) return name.Length == typed.Length ? 0 : 1;
        // 낱말의 처음에서 맞는 자리가 있는지
        for (int i = at; i >= 0; i = name.IndexOf(typed, i + 1, StringComparison.Ordinal))
            if (!char.IsLetterOrDigit(name[i - 1])) return 2;
        return typed.Length >= LeastInside && !typed.Contains(' ') ? 3 : null;
    }

    /// <summary>고른 제안을 찾기 칸에 넣음</summary>
    /// <param name="text">찾기 칸의 글</param>
    /// <param name="caret">커서의 자리</param>
    /// <param name="chosen">고른 제안</param>
    /// <returns>새 글과 커서의 자리 (다음 말을 바로 칠 수 있게 빈칸 뒤)</returns>
    public static (string Text, int Caret) Put(string text, int caret, GallerySuggestion chosen)
    {
        string before = text[..chosen.Start] + chosen.Text + " ";
        return (before + text[caret..].TrimStart(), before.Length);
    }
}
