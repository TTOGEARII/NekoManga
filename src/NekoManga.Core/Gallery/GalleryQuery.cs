using System.Globalization;
using System.Text.RegularExpressions;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Gallery;

/// <summary>찾는 말의 종류 (Word = 제목·작가·시리즈·등장인물·태그 어디든 든 낱말 — 종류를 안 붙인 낱말)</summary>
public enum GalleryTermKind { Artist, Group, Series, Character, Tag, Female, Male, Type, Word }

/// <summary>찾는 말 하나</summary>
/// <param name="Kind">종류</param>
/// <param name="Name">이름 (작은 글자, 낱말 사이는 빈칸)</param>
/// <param name="Exclude">이 말이 붙은 작품을 빼는지</param>
public sealed record GalleryTerm(GalleryTermKind Kind, string Name, bool Exclude)
{
    /// <summary>종류의 이름 (찾기 칸과 사이트의 길에 쓰는 글)</summary>
    private string KindName => Kind.ToString().ToLowerInvariant();

    /// <summary>찾기 칸에 그대로 넣을 수 있는 글 (빈칸은 밑줄로)</summary>
    public string Text => $"{(Exclude ? "-" : "")}{KindName}:{Name.Replace(' ', '_')}";

    /// <summary>입력: 언어 이름 (사이트의 글, 전체면 all) / 반환: 이 말이 붙은 작품 목록 파일의 길 (낱말은 목록이 없음)</summary>
    internal string ListPath(string language)
    {
        // 성별이 붙은 태그는 태그 폴더 안에 '성별:이름'으로 있음
        bool sexed = Kind is GalleryTermKind.Female or GalleryTermKind.Male;
        return $"{(sexed ? "tag" : KindName)}/{Uri.EscapeDataString(sexed ? $"{KindName}:{Name}" : Name)}-{language}.nozomi";   // loc:none
    }
}

/// <summary>찾기 칸의 글을 푼 것</summary>
/// <param name="Terms">찾는 말들 (비면 새 작품)</param>
/// <param name="OpenId">바로 열 작품 번호 (번호나 작품 주소를 넣었을 때)</param>
/// <param name="Problem">못 푼 까닭 (화면 글, 풀었으면 null)</param>
public sealed record GalleryQuery(IReadOnlyList<GalleryTerm> Terms, int? OpenId, string? Problem)
{
    /// <summary>다시 치면 같은 찾기가 되는 글 (낱말이 앞 — 이름 뒤에 두면 그 이름에 이어짐)</summary>
    public string Text => string.Join(' ', Terms.OrderBy(t => t.Kind == GalleryTermKind.Word ? 0 : 1).Select(t => Bare(t) ? $"{(t.Exclude ? "-" : "")}{t.Name}" : t.Text));

    /// <summary>종류를 안 붙여도 낱말로 읽히는지 (종류·주소로 읽힐 글이나, 그것만 적으면 작품 번호로 읽힐 수는 아님)</summary>
    private bool Bare(GalleryTerm term) =>
        term.Kind == GalleryTermKind.Word && !term.Name.StartsWith('-') && term.Name.IndexOfAny([':', '"', '/']) < 0
        && (Terms.Count > 1 || term.Exclude || !Regex.IsMatch(term.Name, @"^#?\d+$"));

    /// <summary>찾기 칸에 쓸 수 있는 종류의 이름들 (알림 글에 보임)</summary>
    private static readonly string KindNames = string.Join("·", Enum.GetNames<GalleryTermKind>().Select(n => n.ToLowerInvariant()));

    /// <summary>입력: 찾기 칸의 글 / 반환: 푼 것 (못 풀면 까닭만 — 풀다 만 말은 안 돌려줌)</summary>
    /// <remarks>종류:이름을 빈칸으로 늘어놓음 (다 붙은 작품을 찾음, 앞에 - 를 붙이면 뺌). 종류가 없는 낱말은 맨 앞이면 찾을 낱말, 이름 뒤면 그 이름에 이어 붙임 — 이름의 빈칸은 그대로 쓰거나 _ 로.
    /// 큰따옴표 안의 쌍점은 이름의 것. 숫자만 있거나 주소면 그 작품을 엶</remarks>
    public static GalleryQuery Parse(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return new GalleryQuery([], null, null);
        // 작품 번호나 작품 화면의 주소
        bool address = Regex.IsMatch(text, @"^(https?:)?//|^[^\s:""]+\.[^\s:""]+/\S*$", RegexOptions.IgnoreCase);
        if (address || Regex.IsMatch(text, @"^#?\d+$"))
        {
            var number = Regex.Match(text, address ? @"(?<!\d)(\d{1,9})(?:\.html)?(?:[?#]\S*)?$" : @"^#?(\d{1,9})$");
            return number.Success && int.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture) is > 0 and var id
                ? new GalleryQuery([], id, null)
                : Failed(Loc.T("작품 번호를 찾지 못했다냥 — 작품 번호나 작품 화면의 주소를 넣어 줘냥"));
        }

        var terms = new List<GalleryTerm>();
        foreach (var (word, colon, _) in Words(text))
        {
            bool exclude = word.StartsWith('-');
            if (colon >= 0)
            {
                var kind = word[(exclude ? 1 : 0)..colon];
                if (!kind.All(char.IsAsciiLetter) || !Enum.TryParse<GalleryTermKind>(kind, ignoreCase: true, out var known))
                    return Failed(Loc.F($"모르는 종류다냥: {kind} — {KindNames} 가운데 하나를 써 줘냥"));
                terms.Add(new GalleryTerm(known, word[(colon + 1)..], exclude));
            }
            // 종류가 없는 낱말: 이름 뒤면 그 이름의 것
            else if (!exclude && terms.Count > 0 && (terms[^1].Kind != GalleryTermKind.Word || terms[^1].Name.Length == 0))
                terms[^1] = terms[^1] with { Name = $"{terms[^1].Name} {word}" };
            else terms.Add(new GalleryTerm(GalleryTermKind.Word, exclude ? word[1..] : word, exclude));
        }
        // 이름을 사이트의 꼴로 (작은 글자, 빈칸 하나). 낱말은 하나씩
        var named = new List<GalleryTerm>();
        foreach (var term in terms)
        {
            var name = Named(term.Name);
            if (name.Length == 0) return Failed(Loc.F($"이름이 없다냥 — {term.Kind.ToString().ToLowerInvariant()}: 뒤에 이름을 적어 줘냥"));
            // 찾은 작품이 전부 뺄 작품이라 찾지 않음 (빼는 말로 쓰는 것은 됨)
            if (!term.Exclude && term.Kind is GalleryTermKind.Tag or GalleryTermKind.Female or GalleryTermKind.Male && GalleryInfo.IsMinorTag(name)) return Failed(GalleryInfo.MinorText);
            named.AddRange(term.Kind == GalleryTermKind.Word ? name.Split(' ').Select(w => term with { Name = w }) : [term with { Name = name }]);
        }
        // 낱말도 같음 (둘로 나눠 적은 말까지 봄 — high school)
        var words = named.Where(t => t is { Kind: GalleryTermKind.Word, Exclude: false }).Select(t => t.Name).ToList();
        if (words.Any(a => words.Any(b => GalleryInfo.IsMinorTitle($"{a} {b}")))) return Failed(GalleryInfo.MinorText);
        return new GalleryQuery(named, null, null);

        static GalleryQuery Failed(string why) => new([], null, why);
    }

    /// <summary>입력: 친 이름 / 반환: 사이트의 꼴 (작은 글자, _ 와 이어진 빈칸은 빈칸 하나)</summary>
    internal static string Named(string typed) => Regex.Replace(typed.Replace('_', ' '), @"\s+", " ").Trim().ToLowerInvariant();

    /// <summary>빈칸으로 낱말을 나눔 (큰따옴표 안은 안 나누고 따옴표는 뺌)</summary>
    /// <returns>낱말과 종류를 가르는 쌍점의 자리 (따옴표 밖의 첫 쌍점, 없으면 -1), 글에서 낱말이 시작하는 자리</returns>
    internal static IEnumerable<(string Word, int Colon, int Start)> Words(string text)
    {
        var word = new System.Text.StringBuilder();
        int colon = -1, start = -1;
        bool quoted = false;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i < text.Length ? text[i] : ' ';
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (word.Length > 0) yield return (word.ToString(), colon, start);
                word.Clear();
                (colon, start) = (-1, -1);
                continue;
            }
            if (start < 0) start = i;
            if (c == '"') { quoted = !quoted; continue; }
            if (c == ':' && !quoted && colon < 0) colon = word.Length;
            word.Append(c);
        }
        if (word.Length > 0) yield return (word.ToString().TrimEnd(), colon, start);   // 따옴표를 안 닫음
    }
}

/// <summary>목록의 언어 (설정 GalleryLanguages의 값과 사이트의 언어 이름)</summary>
public static class GalleryLanguages
{
    /// <summary>입력: 설정값 (ja,zh · ja · zh · en · ko · all) / 반환: 사이트의 언어 이름들 (전체면 null)</summary>
    public static IReadOnlyList<string>? Names(string setting) => setting == "all" ? null :
        [.. setting.Split(',').Select(code => code switch
        {
            "ja" => "japanese",   // loc:none
            "zh" => "chinese",    // loc:none
            "en" => "english",    // loc:none
            _ => "korean",        // loc:none
        })];

    /// <summary>입력: 사이트의 언어 이름 / 반환: 작가 폴더가 쓰는 언어 (그 밖의 언어·빈 글은 Unknown)</summary>
    public static BookLanguage BookOf(string name) => name switch
    {
        "japanese" => BookLanguage.Japanese,   // loc:none
        "chinese" => BookLanguage.Chinese,     // loc:none
        "english" => BookLanguage.English,     // loc:none
        "korean" => BookLanguage.Korean,       // loc:none
        _ => BookLanguage.Unknown,
    };
}
