namespace NekoManga.Core.Gallery;

/// <summary>목록에서 숨길 말 하나 — 이 말이 붙은 작품은 목록에 안 나옴 (번호로 여는 것과 받아 둔 것은 그대로)</summary>
/// <param name="Kind">종류 (null이면 성별과 상관없이 그 이름의 태그, Word면 제목에 든 낱말)</param>
/// <param name="Name">이름 (작은 글자, 낱말 사이는 빈칸)</param>
public sealed record GalleryHide(GalleryTermKind? Kind, string Name)
{
    /// <summary>적어 두는 글 (Of로 다시 읽으면 같음)</summary>
    public string Text => Kind is { } kind ? new GalleryTerm(kind, Name, false).Text : Name.Replace(' ', '_');

    /// <summary>입력: 친 글 (종류:이름이나 이름만 — 빼는 말처럼 앞에 - 를 붙여도 됨) / 반환: 숨길 말 (이름이 없으면 null)</summary>
    public static GalleryHide? Of(string typed)
    {
        typed = typed.Trim().TrimStart('-');
        int colon = typed.IndexOf(':');
        GalleryTermKind? kind = null;
        if (colon > 0 && typed[..colon].All(char.IsAsciiLetter) && Enum.TryParse<GalleryTermKind>(typed[..colon], ignoreCase: true, out var known)) (kind, typed) = (known, typed[(colon + 1)..]);
        var name = GalleryQuery.Named(typed.Replace("\"", ""));
        return name.Length > 0 ? new GalleryHide(kind, name) : null;
    }

    /// <summary>입력: 설정의 글 (한 줄에 하나) / 반환: 숨길 말들 (못 읽는 줄과 겹치는 것은 뺌)</summary>
    public static IReadOnlyList<GalleryHide> Parse(string lines) => [.. GalleryPast.Lines(lines).Select(Of).OfType<GalleryHide>().Distinct()];

    /// <summary>입력: 작품 / 반환: 이 말이 붙은 작품인지</summary>
    public bool Hits(GalleryInfo info) => Kind == null ? info.Tags.Any(t => Same(t.Name)) : Kind switch
    {
        GalleryTermKind.Artist => info.Artists.Any(Same),
        GalleryTermKind.Group => info.Groups.Any(Same),
        GalleryTermKind.Series => info.Series.Any(Same),
        GalleryTermKind.Character => info.Characters.Any(Same),
        GalleryTermKind.Type => Same(info.Type),
        GalleryTermKind.Word => info.Title.Contains(Name, StringComparison.OrdinalIgnoreCase) || info.JapaneseTitle.Contains(Name, StringComparison.OrdinalIgnoreCase),
        _ => info.Tags.Any(t => Same(t.Name) && t.Sex == Kind switch { GalleryTermKind.Female => GallerySex.Female, GalleryTermKind.Male => GallerySex.Male, _ => GallerySex.None }),
    };

    /// <summary>입력: 찾는 말 / 반환: 이 말을 찾는 것인지 (찾는 말에 넣은 태그는 숨기지 않음)</summary>
    internal bool IsWantedBy(GalleryTerm term) => !term.Exclude && term.Name == Name && (Kind == null ? term.Kind is GalleryTermKind.Tag or GalleryTermKind.Female or GalleryTermKind.Male : term.Kind == Kind);

    private bool Same(string name) => string.Equals(GalleryQuery.Named(name), Name, StringComparison.Ordinal);

    /// <summary>입력: 설정·숨길 말 / 기능: 설정에 더함 / 반환: 새로 더했으면 true (이미 있으면 false)</summary>
    public static bool Add(AppSettings s, GalleryHide hide)
    {
        var all = Parse(s.GalleryHidden);
        if (all.Contains(hide)) return false;
        s.GalleryHidden = string.Join("\n", all.Append(hide).Select(h => h.Text));
        return true;
    }

    /// <summary>입력: 설정·숨길 말 / 기능: 설정에서 뺌</summary>
    public static void Drop(AppSettings s, GalleryHide hide) => s.GalleryHidden = string.Join("\n", Parse(s.GalleryHidden).Where(h => h != hide).Select(h => h.Text));
}
