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
        0x0B67579A10E1BDF9UL, 0x869CC28DD25DE482UL, 0xA6C376E85892323BUL, 0xE4895E5B23B10D6BUL,
        0xC55FD8A7F68DD354UL, 0xC164A49DC160B0FBUL, 0x520AC8FEA0F947A6UL, 0x8EDB4FC92B919C7EUL,
        0x4D120F9504AA441EUL, 0x69C5E98F07F668B9UL, 0x33EFE5BBEDE066F0UL, 0x6DB69E176EA3C21AUL,
        0xDCDED0F0A4AA0A2AUL, 0x8FD9159516998900UL, 0x9BFAE735D69D284BUL, 0x78475F7587AA62ECUL,
    ];

    /// <summary>제목의 라틴 낱말 하나나 이웃한 두 낱말 (빈칸 하나로 이음)</summary>
    internal static readonly ulong[] BuiltWords =
    [
        0x0B67579A10E1BDF9UL, 0x627A26D48EBEBB98UL, 0x869CC28DD25DE482UL, 0xC55FD8A7F68DD354UL,
        0x654D5DF261114C9DUL, 0xC164A49DC160B0FBUL, 0x8EDB4FC92B919C7EUL, 0xDCDED0F0A4AA0A2AUL,
        0x33EFE5BBEDE066F0UL, 0x31B25869B39F1BAAUL, 0x9F1C9ED30E18C430UL, 0x16CEDF80ADE01C62UL,
        0x9BFAE735D69D284BUL, 0x220035C424DECC6EUL, 0x78475F7587AA62ECUL, 0x2C29F99B7934D5F0UL,
        0x3F795708E4FB0FB4UL, 0xCEB05E611186AC16UL, 0x35C91AB821926200UL, 0x2D7848080C586AA5UL,
        0x5AFC86228330AE5EUL, 0xCDBD074ECBF31BB5UL, 0x7E48B820F4C8F672UL, 0x530D21D3827E76BEUL,
        0x9F2FB7064593AC3BUL, 0x6A8E6C9CC5D176FDUL, 0x56CB57ABBF86DDDDUL, 0xB543F64D0747F257UL,
    ];

    /// <summary>제목의 라틴 밖 글자 조각 (2~LongestPiece자 — 가림표는 ○ 하나로)</summary>
    internal static readonly ulong[] BuiltPieces =
    [
        0x1B19184F36A8D88EUL, 0x29E8473889F54428UL, 0x64C2C582415E7CFCUL, 0xB0B0A2ECC4E4E6D1UL,
        0x9B29E86E9402BA32UL, 0x2E3E3C29ED7B8673UL, 0xFF88E53B63547D39UL, 0x460A867807E126BDUL,
        0x17ECE02134ECBFD0UL, 0x3D2EBAB10BE105B1UL, 0x9FC06465DBECBFC2UL, 0x137F02C63065DF9BUL,
        0x4BBACDC9473B8A90UL, 0xFEA89F6B68D7CF75UL, 0x8E70653D6BA18BF9UL, 0xC7EEE1DC054F9B7CUL,
        0x22AFDB05798B577DUL, 0x9E53E472A2D46F7FUL, 0xDB0BAE46BCDBF882UL, 0xD5E7A7FB343F2514UL,
        0x6BB5EA91C8BD0891UL, 0xDDE27DE95A9D6852UL, 0x3A7FA8A2AAFE6E25UL, 0xDA351EC29EBC773AUL,
        0x2356A9B413F878B0UL, 0x5246F67F9DA53C66UL, 0xEA914864FF0201A5UL, 0xB0E8D30ECC04B552UL,
        0xBB7479E6E9BA76D9UL, 0x0116FE806C65D908UL, 0xEEEB035CF3433A82UL, 0x071B6B4B92FBA156UL,
        0xAE1E2B42457BF607UL, 0xB97838679C01AA9BUL, 0x5754DFF27FF8EBCAUL, 0xB4982ECE8446557AUL,
        0x57F0350AC9FEF19BUL, 0x24E8A5BC7841A69CUL, 0x1607224B9F3633ACUL, 0xCBCE26E76D88A843UL,
        0x2E13E59020BC7E18UL, 0x7502D4B64FDCA7BBUL, 0x99A0C431A1735525UL, 0xA61C51B8B759ECEFUL,
        0x38CAA372A62A9009UL,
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
