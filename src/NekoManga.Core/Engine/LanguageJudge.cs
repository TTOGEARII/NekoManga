namespace NekoManga.Core.Engine;

/// <summary>작품의 글에서 읽힌 언어</summary>
public enum BookLanguage { Unknown, Korean, Japanese, Chinese, English }

/// <summary>읽은 글의 글자 수 (문자 종류별 — 숫자·부호·빈칸은 안 셈)</summary>
/// <param name="Hangul">한글 (음절·낱자)</param>
/// <param name="Kana">히라가나·가타카나</param>
/// <param name="Han">한자</param>
/// <param name="Latin">로마자</param>
public readonly record struct LetterCounts(int Hangul, int Kana, int Han, int Latin)
{
    /// <summary>센 글자 전부</summary>
    public int Total => Hangul + Kana + Han + Latin;

    public static LetterCounts operator +(LetterCounts a, LetterCounts b) =>
        new(a.Hangul + b.Hangul, a.Kana + b.Kana, a.Han + b.Han, a.Latin + b.Latin);
}

/// <summary>작품에서 읽은 것의 합 (쪽마다 Add로 모음)</summary>
/// <param name="Letters">읽은 글자 수의 합</param>
/// <param name="TextPages">글이 있던 쪽 수</param>
/// <param name="HangulPages">한글이 뚜렷한 쪽 수</param>
public readonly record struct ReadTally(LetterCounts Letters, int TextPages, int HangulPages)
{
    /// <summary>쪽 하나를 더함</summary>
    public ReadTally Add(LetterCounts page) => new(Letters + page,
        TextPages + (page.Total >= LanguageJudge.TextLetters ? 1 : 0),
        HangulPages + (LanguageJudge.HangulPage(page) ? 1 : 0));
}

/// <summary>언어 판정</summary>
/// <param name="Language">읽힌 언어 (한글이 뚜렷하면 한국어, 아니면 가장 많은 언어 — 글자가 모자라면 Unknown)</param>
/// <param name="Sure">믿고 옮겨도 되는지 (false면 사용자가 보고 고름)</param>
public readonly record struct LanguageVerdict(BookLanguage Language, bool Sure);

/// <summary>읽은 글의 글자를 문자 종류로 세어 언어를 정함 (모델 없음 — 글만 받음)</summary>
public static class LanguageJudge
{
    /// <summary>판정에 필요한 글자 수 (이보다 적으면 모름)</summary>
    public const int MinLetters = 40;
    /// <summary>확실하다고 볼 으뜸 언어의 몫</summary>
    internal const double SureShare = 0.65;
    /// <summary>한자·가나 가운데 가나가 이만큼은 있어야 일본어 (그 아래는 잘못 읽은 몇 자로 봄)</summary>
    internal const double KanaShare = 0.05;
    /// <summary>이만큼 읽혔고 으뜸 언어가 ClearShare 이상이면 남은 쪽은 안 읽음</summary>
    internal const int EnoughLetters = 150;
    /// <summary>남은 쪽을 안 읽어도 될 만큼 한 언어가 차지하는 몫</summary>
    internal const double ClearShare = 0.9;
    /// <summary>한글이 이만큼이면 한국어 글 (번역본의 말풍선에도 가나·로마자가 읽힘 — 원본에는 한글이 없음)</summary>
    internal const double HangulShare = 0.2;
    /// <summary>한글 쪽으로 볼 만큼 글이 있는 쪽의 글자 수</summary>
    internal const int PageLetters = 10;
    /// <summary>글 있는 쪽으로 세는 글자 수 (몇 자뿐인 쪽도 셈 — 한글 쪽이 과반인지 볼 때의 분모)</summary>
    internal const int TextLetters = 3;
    /// <summary>한글이 이만큼 보였으면 다른 언어라고 못 박지 않음</summary>
    internal const double MixShare = 0.05;
    /// <summary>한글 쪽이 이만큼 모이면 남은 쪽은 안 읽음</summary>
    internal const int ClearHangulPages = 3;

    /// <summary>쪽의 글에서 한글이 뚜렷한지 (몇 자 섞인 것은 아님)</summary>
    internal static bool HangulPage(LetterCounts page) => page.Total >= PageLetters && page.Hangul >= page.Total * HangulShare;

    /// <summary>글의 글자를 문자 종류별로 셈</summary>
    /// <param name="text">읽은 글 (null이면 0)</param>
    public static LetterCounts Count(string? text)
    {
        int hangul = 0, kana = 0, han = 0, latin = 0;
        foreach (char c in text ?? "")
        {
            if (c is >= '가' and <= '힣' or >= 'ㄱ' and <= 'ㆎ') hangul++;
            else if (c is >= 'ぁ' and <= 'ゖ' or >= 'ァ' and <= 'ー') kana++;
            else if (c is >= '一' and <= '鿿' or >= '㐀' and <= '䶿') han++;
            else if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z') latin++;
        }
        return new LetterCounts(hangul, kana, han, latin);
    }

    /// <summary>글자 수로 언어를 정함</summary>
    /// <param name="tally">작품에서 읽은 것 (뽑은 쪽들의 합)</param>
    /// <returns>언어와, 믿고 옮겨도 될 만큼 뚜렷한지</returns>
    public static LanguageVerdict Judge(ReadTally tally)
    {
        var counts = tally.Letters;
        // 글자가 모자라면 모름
        if (counts.Total < MinLetters) return new LanguageVerdict(BookLanguage.Unknown, false);
        // 한글이 뚜렷하면 한국어 — 여러 쪽에 고루 있을 때만 확실 (안내 쪽 하나로는 한글이 거의 전부여도 못 박지 않음)
        if (counts.Hangul >= counts.Total * HangulShare)
            return new LanguageVerdict(BookLanguage.Korean, HangulSpread(tally, 2));
        var top = Top(counts);
        // 한글이 눈에 띄게 보였으면 다른 언어라고도 못 박지 않음
        return new LanguageVerdict(top.Language, !HangulSeen(tally) && top.Letters >= counts.Total * SureShare);
    }

    /// <summary>한글이 눈에 띄는지 (한글 쪽이 있거나 한글이 MixShare 이상)</summary>
    private static bool HangulSeen(ReadTally tally) =>
        tally.HangulPages > 0 || (tally.Letters.Hangul > 0 && tally.Letters.Hangul >= tally.Letters.Total * MixShare);

    /// <summary>한글 쪽이 least장 이상이고 글이 있는 쪽의 절반 이상인지</summary>
    private static bool HangulSpread(ReadTally tally, int least) =>
        tally.HangulPages >= least && tally.HangulPages * 2 >= tally.TextPages;

    /// <summary>더 읽지 않아도 될 만큼 뚜렷한지 (글자가 넉넉하고, 한 언어가 거의 전부이거나 한글 쪽이 여럿)</summary>
    /// <param name="tally">지금까지 읽은 것</param>
    public static bool Clear(ReadTally tally)
    {
        var counts = tally.Letters;
        if (counts.Total < EnoughLetters) return false;
        if (counts.Hangul >= counts.Total * HangulShare) return HangulSpread(tally, ClearHangulPages);
        return !HangulSeen(tally) && Top(counts).Letters >= counts.Total * ClearShare;
    }

    /// <summary>가장 많이 읽힌 언어와 그 글자 수 (한자는 가나가 뚜렷하면 일본어 글, 아니면 중국어 글로 셈)</summary>
    private static (BookLanguage Language, int Letters) Top(LetterCounts counts)
    {
        int cjk = counts.Kana + counts.Han;
        bool japanese = cjk > 0 && counts.Kana >= cjk * KanaShare;
        (BookLanguage Language, int Letters)[] shares =
        [
            (BookLanguage.Korean, counts.Hangul),
            (japanese ? BookLanguage.Japanese : BookLanguage.Chinese, cjk),
            (BookLanguage.English, counts.Latin),
        ];
        return shares.MaxBy(s => s.Letters);
    }
}
