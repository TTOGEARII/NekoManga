using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Gallery;

/// <summary>늘 거르는 작품의 태그·제목 낱말 — 그런 작품은 보여 주지도 받지도 않음 (끄는 설정 없음)</summary>
/// <remarks>목록은 정규화한 글의 SHA-256 앞 8바이트로만 둠 — 낱말 자체는 소스·시험·주석·화면 글에 안 적음 (사용자 결정)</remarks>
internal sealed class GalleryBan
{
    /// <summary>제목에서 이어 보는 조각의 가장 긴 글자 수</summary>
    internal const int LongestPiece = 6;

    /// <summary>태그 이름 (종류 없이, 작은 글자, 빈칸 하나)</summary>
    internal static readonly ulong[] BuiltTags =
    [
        0x26AF6E0D421DF635U,0xC35795AC0BCA29ADU,0x22655718480BC8D2U,0xB96576845A8142CAU,0x94E75D7E3AB1C48BU,
        0x9877769D701535D8U,0x0D0153A093597B97U,0x724E5B04F32A343BU,0xF2E1074E1D005F2DU,0x4FE1A09FB8E5B455U
    ];

    /// <summary>제목의 라틴 낱말 하나나 이웃한 두 낱말 (빈칸 하나로 이음)</summary>
    internal static readonly ulong[] BuiltWords =
    [
        0x26AF6E0D421DF635U,0xC35795AC0BCA29ADU,0x22655718480BC8D2U,0xB96576845A8142CAU,0x94E75D7E3AB1C48BU,
        0x9877769D701535D8U,0x0D0153A093597B97U,0x724E5B04F32A343BU,0xF2E1074E1D005F2DU,0x4FE1A09FB8E5B455U
    ];

    /// <summary>제목의 라틴 밖 글자 조각 (2~LongestPiece자 — 가림표는 ○ 하나로)</summary>
    internal static readonly ulong[] BuiltPieces =
    [
        0x26AF6E0D421DF635U,0xC35795AC0BCA29ADU,0x22655718480BC8D2U,0xB96576845A8142CAU,0x94E75D7E3AB1C48BU,
        0x9877769D701535D8U,0x0D0153A093597B97U,0x724E5B04F32A343BU,0xF2E1074E1D005F2DU,0x4FE1A09FB8E5B455U
    ];

    private static readonly GalleryBan Built = new(BuiltTags, BuiltWords, BuiltPieces);
    private static readonly AsyncLocal<GalleryBan?> Swapped = new();

    private readonly HashSet<ulong> _tags, _words, _pieces;

    /// <summary>입력: 태그·라틴 낱말·조각의 해시 (Hash로 지은 것)</summary>
    internal GalleryBan(IEnumerable<ulong> tags, IEnumerable<ulong> words, IEnumerable<ulong> pieces) =>
        (_tags, _words, _pieces) = ([.. tags], [.. words], [.. pieces]);

    /// <summary>시험이 바꿔 끼운 목록 (이 흐름에서만 — 나란히 도는 시험과 안 섞임, 없으면 지어 둔 목록)</summary>
    internal static GalleryBan? Override { get => Swapped.Value; set => Swapped.Value = value; }

    private static GalleryBan Current => Swapped.Value ?? Built;

    /// <summary>보여 주지도 받지도 않는 까닭의 화면 글</summary>
    internal static string Text => Loc.T("거르는 태그나 낱말이 든 작품은 보여 주지도 받지도 않는다냥");

    /// <summary>입력: 태그 이름 (종류 없이) / 반환: 거르는 태그인지 (큰 글자·밑줄·이어진 빈칸은 사이트의 꼴로 봄)</summary>
    internal static bool Tag(string name) =>
        Current._tags.Contains(Hash(Regex.Replace(name.Replace('_', ' ').Trim().ToLowerInvariant(), @"\s+", " ")));

    /// <summary>입력: 제목이나 그 낱말 / 반환: 거르는 낱말이 들었는지</summary>
    /// <remarks>라틴 글자는 낱말 하나나 이웃한 두 낱말이 통째로 맞아야 하고, 나머지 글자는 이어진 조각이 어디서든 맞으면 됨</remarks>
    internal static bool Title(string title)
    {
        var ban = Current;
        var plain = Plain(title);
        string? before = null;
        foreach (Match word in Regex.Matches(plain, "[a-z0-9]+"))
        {
            if (ban._words.Contains(Hash(word.Value)) || before != null && ban._words.Contains(Hash($"{before} {word.Value}"))) return true;
            before = word.Value;
        }
        // 라틴 밖 글자 (빈칸·라틴 글자에서 끊김)
        for (int i = 0; i < plain.Length; i++)
        {
            if (plain[i] < 0x80) continue;
            for (int end = i + 1; end < plain.Length && end - i < LongestPiece && plain[end] >= 0x80; end++)
                if (ban._pieces.Contains(Hash(plain[i..(end + 1)]))) return true;
        }
        return false;
    }

    /// <summary>입력: 제목 / 반환: 모양만 다른 글자를 같게 한 글 (전각·반각, 가림표의 여러 꼴 → ○, 작은 글자)</summary>
    private static string Plain(string title)
    {
        try { title = title.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { }   // 짝 잃은 반쪽 글자가 든 글은 그대로 봄
        return Regex.Replace(title, "[〇◯●◎]", "○").ToLowerInvariant();
    }

    /// <summary>입력: 정규화한 글 / 반환: UTF-8의 SHA-256 앞 8바이트 (큰 끝)</summary>
    internal static ulong Hash(string text) => BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
