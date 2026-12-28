using NekoManga.Core.Engine;

namespace NekoManga.Core.Library;

/// <summary>작가 폴더 안의 자리 폴더 이름 — NekoOrganize의 기본값과 같음 (두 앱이 같은 작가 폴더를 다룸). 디스크의 이름이라 번역하지 않음</summary>
public static class ArtistNames
{
    /// <summary>미번역 작품의 폴더 (그 아래에 언어 폴더)</summary>
    public const string Raw = "미번역";   // loc:none
    /// <summary>번역 작품의 폴더 이름들 (첫 것이 새로 만들 때의 이름)</summary>
    public static readonly IReadOnlyList<string> Translated = ["번역", "번역완", "번역완료"];   // loc:none
    /// <summary>무검열 작품의 폴더 이름들</summary>
    public static readonly IReadOnlyList<string> Uncensored = ["무검열", "무삭제", "무수정"];   // loc:none
    /// <summary>NekoOrganize가 가장 좋은 판을 모아 둔 폴더</summary>
    public const string Done = "완료";   // loc:none
    /// <summary>NekoOrganize가 밀려난 판을 모아 둔 폴더 (안 봄)</summary>
    public const string Duplicate = "중복";   // loc:none
    /// <summary>NekoOrganize가 학습 짝을 모아 둔 폴더 (안 봄)</summary>
    public const string Training = "학습";   // loc:none
    /// <summary>옮긴 기록을 두는 폴더 (작가 폴더 안, 점 폴더라 안 훑음)</summary>
    public const string RecordFolder = ".nekoorg";   // loc:none
    /// <summary>미번역 아래 언어 폴더의 이름</summary>
    public const string Japanese = "일본어", Chinese = "중국어", English = "영어";   // loc:none

    /// <summary>입력: 작가 폴더 바로 아래의 폴더 이름 / 반환: 그 이름의 자리 (이름 전체가 같을 때만 — 대소문자 무시), 자리 폴더가 아니면 null</summary>
    public static ArtistZone? ZoneOf(string folderName)
    {
        if (Same(folderName, Raw)) return ArtistZone.Raw;
        if (Translated.Any(n => Same(folderName, n))) return ArtistZone.Translated;
        if (Uncensored.Any(n => Same(folderName, n))) return ArtistZone.Uncensored;
        if (Same(folderName, Done)) return ArtistZone.Done;
        return null;
    }

    /// <summary>입력: 작가 폴더 바로 아래의 폴더 이름 / 반환: 아예 안 보는 폴더인지 (중복·학습)</summary>
    public static bool IsSkipped(string folderName) => Same(folderName, Duplicate) || Same(folderName, Training);

    /// <summary>입력: 폴더 이름 / 반환: 그 이름이 언어 폴더면 그 언어, 아니면 null</summary>
    public static BookLanguage? LanguageOf(string folderName) =>
        Same(folderName, Japanese) ? BookLanguage.Japanese
        : Same(folderName, Chinese) ? BookLanguage.Chinese
        : Same(folderName, English) ? BookLanguage.English
        : null;

    /// <summary>입력: 언어 / 반환: 그 언어의 폴더 이름 (한국어·모름은 폴더가 없어 null)</summary>
    public static string? NameOf(BookLanguage language) => language switch
    {
        BookLanguage.Japanese => Japanese,
        BookLanguage.Chinese => Chinese,
        BookLanguage.English => English,
        _ => null,
    };

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
