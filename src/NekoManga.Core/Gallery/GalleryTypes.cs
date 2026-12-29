using System.Text.Json;
using System.Text.RegularExpressions;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Gallery;

/// <summary>갤러리 사이트를 읽다 생긴 문제의 갈래</summary>
public enum GalleryProblem
{
    /// <summary>주소의 이름을 못 찾음 (설정의 주소가 틀렸거나 사이트가 주소를 바꿈)</summary>
    Address,
    /// <summary>연결이 안 됨·끊김·답이 늦음</summary>
    Connect,
    /// <summary>요청이 잦다고 사이트가 막음</summary>
    Busy,
    /// <summary>그 자리에 없음</summary>
    NotFound,
    /// <summary>자료의 꼴이 알던 것과 다름 (사이트가 바뀜)</summary>
    Format,
    /// <summary>온 것이 그 쪽의 그림이 아님</summary>
    BadImage,
    /// <summary>그 밖의 사이트 오류</summary>
    Server,
}

/// <summary>갤러리 사이트를 읽다 생긴 문제 (Message는 화면 글)</summary>
public sealed class GalleryException(GalleryProblem problem, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>문제의 갈래</summary>
    public GalleryProblem Problem { get; } = problem;

    /// <summary>입력: 무엇을 읽다가인지 (화면 글) / 반환: 자료의 꼴이 알던 것과 다르다는 문제</summary>
    internal static GalleryException Shape(string what, Exception? inner = null) =>
        new(GalleryProblem.Format, Loc.F($"사이트가 준 자료의 꼴이 알던 것과 다르다냥 ({what}) — 사이트가 바뀐 것 같다냥"), inner);
}

/// <summary>태그가 가리키는 인물의 성별</summary>
public enum GallerySex { None, Female, Male }

/// <summary>작품을 보여 주지도 받지도 않는 까닭</summary>
public enum GalleryRefusal
{
    /// <summary>까닭 없음 (보여 주고 받을 수 있음)</summary>
    None,
    /// <summary>입력금지로 보이는 인물의 태그가 붙었거나 제목에 그런 말이 듦 (늘 뺌 — 끄는 설정 없음)</summary>
    Minor,
    /// <summary>사이트가 막아 둔 작품</summary>
    Blocked,
    /// <summary>동영상 작품</summary>
    Video,
    /// <summary>쪽이 없는 작품</summary>
    NoPages,
}

/// <summary>태그 하나</summary>
/// <param name="Name">태그 이름 (사이트의 글 그대로)</param>
/// <param name="Sex">태그가 가리키는 성별</param>
public sealed record GalleryTag(string Name, GallerySex Sex);

/// <summary>쪽 하나</summary>
/// <param name="Hash">쪽 그림의 해시 (주소를 짓는 재료 — 16진 64자)</param>
/// <param name="Width">원본 가로 (모르면 0)</param>
/// <param name="Height">원본 세로 (모르면 0)</param>
public sealed record GalleryPage(string Hash, int Width, int Height);

/// <summary>같은 작품의 다른 언어판</summary>
/// <param name="Id">작품 번호</param>
/// <param name="Language">언어 이름 (사이트의 글 — korean 등)</param>
public sealed record GalleryEdition(int Id, string Language);

/// <summary>사이트의 작품 하나</summary>
/// <param name="Id">작품 번호</param>
/// <param name="Title">제목</param>
/// <param name="JapaneseTitle">원제 (없으면 빈 글)</param>
/// <param name="Language">언어 이름 (사이트의 글, 없으면 빈 글)</param>
/// <param name="Type">종류 (사이트의 글 — manga·doujinshi 등)</param>
/// <param name="Date">올라온 날 (yyyy-MM-dd)</param>
/// <param name="Artists">작가들</param>
/// <param name="Groups">모임들</param>
/// <param name="Series">원작들</param>
/// <param name="Characters">등장인물들</param>
/// <param name="Tags">태그들</param>
/// <param name="Pages">쪽들 (차례대로)</param>
/// <param name="Editions">다른 언어판들 (이 작품은 뺌)</param>
/// <param name="Blocked">사이트가 막아 둔 작품인지</param>
public sealed record GalleryInfo(int Id, string Title, string JapaneseTitle, string Language, string Type, string Date,
    IReadOnlyList<string> Artists, IReadOnlyList<string> Groups, IReadOnlyList<string> Series, IReadOnlyList<string> Characters,
    IReadOnlyList<GalleryTag> Tags, IReadOnlyList<GalleryPage> Pages, IReadOnlyList<GalleryEdition> Editions, bool Blocked)
{
    /// <summary>입력: 태그 이름 / 반환: 입력 금지 태그가 존재하는지</summary>
    internal static bool IsMinorTag(string name) => false;

    /// <summary>입력: 제목이나 그 낱말 / 반환: 입력 금지 태그가 존재하는지 </summary>
    internal static bool IsMinorTitle(string title) => false;

    /// <summary>입력: 제목 / 반환: 모양만 다른 글자를 같게 한 글 (전각·반각, 가림표의 여러 꼴 → ○, 붙임표·밑줄 → 빈칸)</summary>
    private static string Plain(string title)
    {
        try { title = title.Normalize(System.Text.NormalizationForm.FormKC); }
        catch (ArgumentException) { }   // 짝 잃은 반쪽 글자가 든 글은 그대로 봄
        return Regex.Replace(Regex.Replace(title, "[〇◯●◎]", "○"), @"[\s_\-‐-―]+", " ");
    }

    /// <summary>그런 작품을 빼는 까닭의 화면 글</summary>
    internal static string MinorText => Loc.T("입력금지로 보이는 인물이 나오는 작품은 보여 주지도 받지도 않는다냥");

    /// <summary>이 작품을 보여 주지도 받지도 않는 까닭 (없으면 None) — 목록·상세·받기·번역이 다 이것을 봄</summary>
    public GalleryRefusal Refusal =>
        Tags.Any(t => IsMinorTag(t.Name)) || IsMinorTitle(Title) || IsMinorTitle(JapaneseTitle) ? GalleryRefusal.Minor
        : Blocked ? GalleryRefusal.Blocked
        : string.Equals(Type, "anime", StringComparison.OrdinalIgnoreCase) ? GalleryRefusal.Video   // loc:none
        : Pages.Count == 0 ? GalleryRefusal.NoPages
        : GalleryRefusal.None;

    /// <summary>보여 주지도 받지도 않는 까닭의 화면 글 (없으면 null)</summary>
    public string? RefusalText => Refusal switch
    {
        GalleryRefusal.Minor => MinorText,
        GalleryRefusal.Blocked => Loc.T("사이트가 막아 둔 작품이다냥"),
        GalleryRefusal.Video => Loc.T("동영상 작품은 받지 않는다냥"),
        GalleryRefusal.NoPages => Loc.T("쪽이 없는 작품이다냥"),
        _ => null,
    };

    /// <summary>작가 폴더가 쓰는 언어 (그 밖의 언어는 Unknown)</summary>
    public BookLanguage BookLanguage => GalleryLanguages.BookOf(Language);

    /// <summary>무검열 태그가 붙었는지</summary>
    public bool Uncensored => Tags.Any(t => string.Equals(t.Name, "uncensored", StringComparison.OrdinalIgnoreCase));   // loc:none

    /// <summary>한국어판 (이 작품이 한국어거나 없으면 null)</summary>
    public GalleryEdition? KoreanEdition => BookLanguage == BookLanguage.Korean ? null : Editions.FirstOrDefault(e => e.Language == "korean");   // loc:none

    /// <summary>입력: 작품 정보 파일의 글 (var 이름 = {…};) / 반환: 작품 (꼴이 다르면 던짐)</summary>
    /// <remarks>번호·성별·막힘 칸은 글·수·참거짓 어느 것으로 와도 읽음. 목록 칸은 없거나 null이면 빈 목록이지만 쪽 목록은 칸이 있어야 함</remarks>
    public static GalleryInfo Parse(string text)
    {
        int open = text.IndexOf('{'), close = text.LastIndexOf('}');
        if (open < 0 || close <= open) throw Shape();
        try
        {
            using var doc = JsonDocument.Parse(text.AsMemory(open, close - open + 1));
            var root = doc.RootElement;
            int id = Number(root, "id");
            if (id <= 0 || !root.TryGetProperty("files", out _)) throw Shape();
            var pages = Items(root, "files").Select(f => new GalleryPage(Hash(f), Number(f, "width"), Number(f, "height"))).ToList();
            var tags = Items(root, "tags").Select(t => new GalleryTag(Text(t, "tag"), Set(t, "female") ? GallerySex.Female : Set(t, "male") ? GallerySex.Male : GallerySex.None)).ToList();
            var editions = Items(root, "languages").Select(l => new GalleryEdition(Number(l, "galleryid"), Text(l, "name"))).Where(e => e.Id > 0 && e.Id != id).ToList();
            var date = Text(root, "date");
            return new GalleryInfo(id, Text(root, "title"), Text(root, "japanese_title"), Text(root, "language"), Text(root, "type"),
                Regex.IsMatch(date, @"^\d{4}-\d{2}-\d{2}") ? date[..10] : date,
                Names("artists", "artist"), Names("groups", "group"), Names("parodys", "parody"), Names("characters", "character"), tags, pages, editions, Set(root, "blocked"));

            // 이름 하나씩 든 목록 (빈 이름은 뺌)
            List<string> Names(string list, string name) => [.. Items(root, list).Select(x => Text(x, name)).Where(n => n.Length > 0)];
        }
        // 반쪽만 온 글자가 든 글은 json으로는 맞는데 풀 때 이 예외로 옴
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw Shape(ex); }

        static GalleryException Shape(Exception? inner = null) => GalleryException.Shape(Loc.T("작품 정보"), inner);

        // 목록 칸의 항목들 (없거나 null이면 빈 목록, 목록이 아니면 꼴이 다른 것)
        static IEnumerable<JsonElement> Items(JsonElement at, string name)
        {
            if (!at.TryGetProperty(name, out var list) || list.ValueKind == JsonValueKind.Null) return [];
            if (list.ValueKind != JsonValueKind.Array || list.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Object)) throw Shape();
            return list.EnumerateArray();
        }

        static string Text(JsonElement at, string name) =>
            at.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

        static int Number(JsonElement at, string name) => !at.TryGetProperty(name, out var v) ? 0
            : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n
            : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int s) ? s : 0;

        // 켜진 칸인지 (1·"1"·true)
        static bool Set(JsonElement at, string name) => at.TryGetProperty(name, out var v) && v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => v.GetDouble() != 0,
            JsonValueKind.String => v.GetString() is not ("" or "0"),
            _ => false,
        };

        // 쪽의 해시 (주소를 짓는 재료라 꼴이 다르면 못 받음)
        static string Hash(JsonElement at)
        {
            var hash = Text(at, "hash");
            return Regex.IsMatch(hash, "^[0-9a-f]{64}$") ? hash : throw Shape();
        }
    }
}

/// <summary>작품 번호 목록 파일 (4바이트 큰 끝 정수의 줄)</summary>
public static class GalleryIds
{
    /// <summary>입력: 목록 파일의 바이트 / 반환: 작품 번호들 (차례대로), 번호가 아닌 것이면 던짐</summary>
    public static int[] Decode(byte[] bytes)
    {
        var ids = new int[bytes.Length / 4];
        for (int i = 0; i < ids.Length; i++) ids[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(i * 4));
        // 막힘 안내 같은 다른 글이 온 것을 번호로 읽지 않게 (작품 번호는 아홉 자리까지)
        if (bytes.Length % 4 != 0 || ids.Any(id => id is <= 0 or > 999_999_999)) throw GalleryException.Shape(Loc.T("작품 목록"));
        return ids;
    }
}
