using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>LanguageJudge — 읽은 글의 글자를 문자 종류로 세어 작품의 언어를 정함. 글만 다룸(그림·모델 없음).
/// 잘못 정하면 번역본이 미번역 폴더로 가거나 그 반대가 되고, 애매한 것을 확실하다고 하면 사용자가 볼 기회가 없어짐.</summary>
public class LanguageJudgeTests
{
    private static LetterCounts Of(int hangul = 0, int kana = 0, int han = 0, int latin = 0) => new(hangul, kana, han, latin);

    /// <summary>쪽마다 읽은 글자 수를 모은 작품</summary>
    private static ReadTally Book(params LetterCounts[] pages) => pages.Aggregate(new ReadTally(), (t, p) => t.Add(p));

    [Fact]
    public void Count_SortsLettersByScript_AndIgnoresTheRest()
    {
        var c = LanguageJudge.Count("안녕 ㅋㅋ こんにちは カタカナー 漢字 Hello, 123! …♪");

        Assert.Equal(4, c.Hangul);     // 안녕 + 낱자 ㅋㅋ
        Assert.Equal(10, c.Kana);      // こんにちは(5) + カタカナー(5, 장음 부호도 가나)
        Assert.Equal(2, c.Han);
        Assert.Equal(5, c.Latin);      // 숫자·문장 부호·빈칸은 안 셈
        Assert.Equal(21, c.Total);
    }

    [Fact]
    public void Count_NullOrEmpty_IsZero()
    {
        Assert.Equal(0, LanguageJudge.Count(null).Total);
        Assert.Equal(0, LanguageJudge.Count("").Total);
    }

    [Fact]
    public void Plus_AddsEachScript()
    {
        Assert.Equal(Of(3, 5, 7, 9), Of(1, 2, 3, 4) + Of(2, 3, 4, 5));
    }

    [Theory]
    [InlineData(200, 0, 0, 10, BookLanguage.Korean)]
    [InlineData(0, 150, 80, 5, BookLanguage.Japanese)]
    [InlineData(0, 0, 200, 10, BookLanguage.Chinese)]
    [InlineData(0, 0, 0, 300, BookLanguage.English)]
    public void Judge_OneScriptDominates_IsThatLanguage(int hangul, int kana, int han, int latin, BookLanguage expected)
    {
        var page = Of(hangul, kana, han, latin);
        var verdict = LanguageJudge.Judge(Book(page, page, page));

        Assert.Equal(expected, verdict.Language);
        Assert.True(verdict.Sure);
    }

    [Fact]
    public void Judge_KoreanWithLeftoverJapaneseSoundEffects_IsStillKorean()
    {
        // 번역본에 일본어 효과음이 남는 것은 흔함
        var page = Of(hangul: 100, kana: 20, han: 3);
        var verdict = LanguageJudge.Judge(Book(page, page, page));

        Assert.Equal(BookLanguage.Korean, verdict.Language);
        Assert.True(verdict.Sure);
    }

    [Fact]
    public void Judge_JapaneseWithAKoreanNoticePage_IsJapanese_ButNotSure()
    {
        // 미번역본에 한국어 안내 쪽이 붙는 것 — 한글 쪽이 보였으면 일본어라고도 못 박지 않음 (실제 원본에는 한글이 아예 없음)
        var verdict = LanguageJudge.Judge(Book(Of(hangul: 40), Of(kana: 250, han: 120)));

        Assert.Equal(BookLanguage.Japanese, verdict.Language);
        Assert.False(verdict.Sure);
    }

    [Fact]
    public void Judge_HangulSprinkledOnEveryPage_IsNotSureJapanese()
    {
        // 쪽마다 한글이 조금씩 읽힌 작품 (한글을 가나로 잘못 읽은 번역본일 수 있음)
        var page = Of(hangul: 10, kana: 45, latin: 5);

        var verdict = LanguageJudge.Judge(Book(page, page, page, page, page, page, page, page));

        Assert.False(verdict.Sure);
    }

    [Fact]
    public void Judge_OneHangulPage_InABookWithHardlyAnyOtherText_IsNotSureKorean()
    {
        // 글이 거의 없는 원본에 안내 쪽 하나 — 한글이 거의 전부여도 한 쪽뿐이면 번역본이라 하지 않음
        var pages = new[] { Of(hangul: 150) }.Concat(Enumerable.Repeat(Of(kana: 5), 7)).ToArray();

        Assert.False(LanguageJudge.Judge(Book(pages)).Sure);
        Assert.False(LanguageJudge.Clear(Book(Of(hangul: 150), Of())));   // 일찍 멈추지도 않음
    }

    [Fact]
    public void Judge_TwoHangulPages_AmongPagesWithLittleText_IsNotSure()
    {
        // 글이 몇 자뿐인 쪽도 "글 있는 쪽"으로 셈 — 안내·크레딧 두 쪽이 과반처럼 보이지 않게
        var pages = new[] { Of(hangul: 60), Of(hangul: 60), Of(kana: 100), Of(kana: 100) }.Concat(Enumerable.Repeat(Of(kana: 9), 4)).ToArray();

        Assert.False(LanguageJudge.Judge(Book(pages)).Sure);
    }

    [Fact]
    public void Judge_HanWithAFewKana_IsJapanese_NotChinese()
    {
        // 한자가 많아도 가나가 뚜렷하면 일본어
        Assert.Equal(BookLanguage.Japanese, LanguageJudge.Judge(Book(Of(kana: 40, han: 160))).Language);
        // 가나가 거의 없으면(잘못 읽은 몇 자) 중국어
        Assert.Equal(BookLanguage.Chinese, LanguageJudge.Judge(Book(Of(kana: 3, han: 200))).Language);
    }

    [Fact]
    public void Judge_TooFewLetters_IsNotSure()
    {
        var verdict = LanguageJudge.Judge(Book(Of(hangul: LanguageJudge.MinLetters - 1)));

        Assert.Equal(BookLanguage.Unknown, verdict.Language);
        Assert.False(verdict.Sure);
        Assert.True(LanguageJudge.Judge(Book(Of(hangul: LanguageJudge.MinLetters / 2), Of(hangul: LanguageJudge.MinLetters / 2))).Sure);   // 문턱은 포함
    }

    [Fact]
    public void Judge_TwoLanguagesAboutEven_IsNotSure_ButNamesTheLarger()
    {
        // 반반 섞인 작품은 사용자가 보고 고름 — 어느 쪽이 더 많은지는 알려 줌
        var verdict = LanguageJudge.Judge(Book(Of(hangul: 120, kana: 70, han: 30)));

        Assert.Equal(BookLanguage.Korean, verdict.Language);
        Assert.False(verdict.Sure);
    }

    [Theory]
    [InlineData(0, 0, 0, 200, true)]       // 글자가 넉넉하고 한 언어가 거의 전부
    [InlineData(0, 150, 60, 0, true)]      // 가나 + 한자는 한 언어로 셈
    [InlineData(100, 0, 0, 0, false)]      // 글자가 아직 모자람
    [InlineData(170, 30, 10, 0, false)]    // 다른 언어가 꽤 섞임 — 더 읽어 봄
    public void Clear_OnlyWhenThereIsPlentyAndOneLanguageIsNearlyAll(int hangul, int kana, int han, int latin, bool expected)
    {
        Assert.Equal(expected, LanguageJudge.Clear(Book(Of(hangul, kana, han, latin))));
    }

    [Fact]
    public void Add_CountsPagesWithText_AndPagesWhereHangulIsPlain()
    {
        var t = Book(Of(hangul: 30, kana: 20), Of(kana: 50), Of(hangul: 2, kana: 60), Of(kana: 2));

        Assert.Equal(164, t.Letters.Total);
        Assert.Equal(3, t.TextPages);      // 글자 몇 자뿐인 쪽은 글이 있는 쪽으로 안 셈
        Assert.Equal(1, t.HangulPages);    // 한글이 몇 자 섞인 쪽은 한글 쪽이 아님
    }

    [Fact]
    public void Judge_HangulOnMostPages_IsKorean_EvenWhenOtherLettersAreMore()
    {
        // 번역본의 말풍선에서도 가나·로마자가 꽤 읽힘 — 원본에는 한글이 아예 없으므로 한글이 쪽마다 보이면 번역본
        var verdict = LanguageJudge.Judge(Book(Of(15, 30, 5), Of(15, 30, 5), Of(15, 30, 5), Of(15, 30, 5)));

        Assert.Equal(BookLanguage.Korean, verdict.Language);
        Assert.True(verdict.Sure);
    }

    [Fact]
    public void Judge_JapaneseBookWithOneKoreanNoticePage_IsNotSure()
    {
        // 안내 쪽 하나의 한글이 많아도 다른 쪽이 전부 일본어면 번역본이라고 못 박지 않음 — 일본어라고도 못 박지 않음
        var pages = new[] { Of(hangul: 150) }.Concat(Enumerable.Repeat(Of(kana: 40), 7)).ToArray();

        Assert.False(LanguageJudge.Judge(Book(pages)).Sure);
    }

    [Fact]
    public void Judge_HangulOnTwoPagesOutOfMany_IsNotSure()
    {
        // 한글 쪽이 둘이어도 글 있는 쪽의 절반에 못 미치면(안내·후기 쪽) 번역본이라고 못 박지 않음
        var pages = new[] { Of(hangul: 100), Of(hangul: 100) }.Concat(Enumerable.Repeat(Of(kana: 40), 5)).ToArray();

        Assert.False(LanguageJudge.Judge(Book(pages)).Sure);
    }

    [Fact]
    public void Clear_SomeHangulAmongJapanese_KeepsReading()
    {
        // 한글이 조금 보였으면 일본어가 거의 전부여도 남은 쪽을 마저 읽음
        Assert.False(LanguageJudge.Clear(Book(Of(hangul: 20, kana: 180), Of(kana: 100))));
        Assert.True(LanguageJudge.Clear(Book(Of(kana: 200), Of(kana: 100))));
    }

    [Fact]
    public void Clear_HangulOnThreePages_StopsEarly_ButANoticePageDoesNot()
    {
        Assert.True(LanguageJudge.Clear(Book(Of(40, 20), Of(40, 20), Of(40, 20))));
        Assert.False(LanguageJudge.Clear(Book(Of(hangul: 150), Of(kana: 100))));
        Assert.False(LanguageJudge.Clear(Book(Of(40, 20), Of(40, 20))));   // 두 쪽으로는 아직
    }

    [Fact]
    public void Judge_Nothing_IsUnknown()
    {
        var verdict = LanguageJudge.Judge(Book());

        Assert.Equal(BookLanguage.Unknown, verdict.Language);
        Assert.False(verdict.Sure);
    }
}
