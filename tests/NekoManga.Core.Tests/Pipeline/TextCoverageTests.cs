using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>번역 답이 제목 후보의 어느 줄을 번역했는지 가리기 (TextCoverage.Of) — 번역 안 된 줄은 지우지도 덮지도 않으려고</summary>
public class TextCoverageTests
{
    /// <summary>세로 로고 한 단(有·料·少 블록 + 상자 없는 # · 女), 옆의 부제 판·장식(상자 없음), 아래 판 표시 블록</summary>
    private static readonly Rect[] Boxes =
    [
        new(97, 163, 180, 172), new(105, 439, 172, 166), new(111, 707, 166, 158), new(164, 1185, 45, 222),
        new(199, 65, 66, 92), new(45, 395, 56, 534), new(275, 791, 50, 82), new(71, 975, 222, 153),
    ];
    private static readonly string[] Texts = ["有", "料", "少", "【完全版】", "", "", "", ""];
    private const string Title = "#有料少女", Sub = "～付了钱就能让我○○的女孩子～", Mark = "【完全版】";

    private static TextCoverage.Result Of(string source, Rect[]? boxes = null, string[]? texts = null) =>
        TextCoverage.Of(boxes ?? Boxes, texts ?? Texts, source);

    [Fact]
    public void Of_EveryLineRead_All()
    {
        Assert.Equal(TextCoverage.Kind.All, Of(Title + Sub + Mark).Kind);
    }

    [Fact]
    public void Of_TitleOnly_KeepsItsColumn()
    {
        // 큰 글자만 번역됨 — 그 단의 블록과 같은 단의 상자 없는 글자(# · 女)만, 옆의 부제 판·장식과 판 표시는 원문으로 남김
        var got = Of(Title);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0, 1, 2, 4, 7], got.Lines);
        Assert.Equal(new Rect(71, 65, 222, 1063), got.Box);
    }

    [Fact]
    public void Of_SourceHasMuchMoreThanTheReadLines_All()
    {
        // 답의 원문에 번역된 줄로 설명 안 되는 글자가 많이 남음 (상자 없는 부제도 읽었거나 글자 읽기가 틀린 줄) — 가리지 않고 전처럼
        Assert.Equal(TextCoverage.Kind.All, Of(Title + Sub).Kind);
    }

    [Theory]
    [InlineData("甲乙丙丁戊", "Some")]     // 남는 글자 하나 — 읽기 차이로 봄
    [InlineData("甲乙丙丁戊己", "All")]    // 둘 = 안 번역된 줄(넉 자)의 절반 — 그 줄을 다르게 읽은 것일 수 있음
    public void Of_UnexplainedLetters_HalfOfTheShortestUnreadLineMeansItMayBeRead(string source, string kind)
    {
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 600, 400, 100)];
        Assert.Equal(kind, Of(source, boxes: boxes, texts: ["甲乙丙丁", "子丑寅卯"]).Kind.ToString());
    }

    [Fact]
    public void Of_UnexplainedLetters_AreMeasuredAgainstTheShortestUnreadLine()
    {
        // 안 번역된 줄이 여럿이면 가장 짧은 줄(석 자)에 견줌 — 남는 글자 둘이면 그 줄을 채울 만함
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 600, 900, 100), new(100, 1100, 300, 100)];
        string[] texts = ["甲乙丙丁", "子丑寅卯辰巳午未申酉", "天地人"];
        Assert.Equal(TextCoverage.Kind.Some, Of("甲乙丙丁戊", boxes: boxes, texts: texts).Kind);
        Assert.Equal(TextCoverage.Kind.All, Of("甲乙丙丁戊己", boxes: boxes, texts: texts).Kind);
    }

    [Fact]
    public void Of_NoLineMatches_All()
    {
        // 번역된 줄이 하나도 없으면 글자 읽기가 틀렸을 수 있음 — 전처럼 다룸
        Assert.Equal(TextCoverage.Kind.All, Of("右科小").Kind);
        Assert.Equal(TextCoverage.Kind.All, Of(Sub).Kind);
        // 답의 원문이 한 글자뿐이어도 (남는 글자가 적어도) 같음
        Assert.Equal(TextCoverage.Kind.All, Of("右").Kind);
    }

    [Fact]
    public void Of_NoLineOfThreeLetters_All()
    {
        // 글자 셋 미만인 줄뿐이면 글로 못 가림
        Rect[] boxes = [new(100, 100, 150, 150), new(900, 900, 150, 150)];
        Assert.Equal(TextCoverage.Kind.All, Of("甲", boxes: boxes, texts: ["甲", "乙"]).Kind);
    }

    [Theory]
    [InlineData("甲乙丙丁", "All")]
    [InlineData("甲乙", "All")]
    [InlineData("甲", "Some")]
    public void Of_LineIsReadWhenHalfItsLettersAreInTheSource(string read, string kind)
    {
        // 줄 글자의 절반이 답의 원문에 있으면 번역된 줄 (읽기 차이를 봐줌) — 둘째 줄은 늘 번역된 줄
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 600, 400, 100)];
        Assert.Equal(kind, Of(read + "戊己庚辛", boxes: boxes, texts: ["甲乙丙丁", "戊己庚辛"]).Kind.ToString());
        // 설명 안 되는 글자는 없음 (원문의 글자가 다 번역된 줄에 있음)
    }

    [Fact]
    public void Of_ReadLinesAroundAnUnreadLine_None()
    {
        // 번역된 줄들의 상자가 안 번역된 줄을 덮으면 떼어 낼 수 없음
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 400, 400, 100), new(100, 700, 400, 100)];
        Assert.Equal(TextCoverage.Kind.None, Of("甲乙丙丁壬癸子丑", boxes: boxes, texts: ["甲乙丙丁", "戊己庚辛", "壬癸子丑"]).Kind);
    }

    [Fact]
    public void Of_PiecesOfOneLine_AreJudgedTogether()
    {
        // 한 글자씩 갈린 로고 조각은 한 줄로 이어 가림 — 줄로는 번역 안 된 것
        var got = Of(Mark);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([3], got.Lines);
    }

    [Fact]
    public void Of_LongHintsSideBySide_AreJudgedApart()
    {
        // 글자 셋 이상인 힌트는 옆에 붙어 있어도 따로 가림 (한 줄로 이으면 절반이 맞아 둘 다 번역된 것으로 보임)
        Rect[] boxes = [new(100, 100, 300, 80), new(420, 100, 300, 80)];
        var got = Of("甲乙丙丁", boxes: boxes, texts: ["甲乙丙丁", "戊己庚辛"]);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0], got.Lines);
    }

    [Fact]
    public void Of_ShortHintBetweenAReadAndAnUnreadLine_GoesWithTheReadOne()
    {
        // 짧은 힌트(#)가 번역된 줄과 안 번역된 줄에 똑같이 이어지면 번역된 줄을 따라감 — 무늬를 읽은 블록 곁의 # 가 원문으로 남아 두 번 보이지 않게
        Rect[] boxes = [new(1016, 1, 313, 208), new(1347, 68, 47, 69), new(1228, 174, 177, 611)];
        var got = Of("#有料少女", boxes: boxes, texts: ["米氷米米丈", "井", "有料少"]);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([1, 2], got.Lines);
    }

    [Fact]
    public void Of_WidthAndCase_AreIgnored()
    {
        // 전각·반각, 대소문자가 달라도 같은 글자로 견줌
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 600, 400, 100)];
        Assert.Equal(TextCoverage.Kind.Some, Of("abcd", boxes: boxes, texts: ["ＡＢＣＤ", "子丑寅卯"]).Kind);
    }

    [Theory]
    [InlineData("魔王城", "Some")]          // 둘째 줄의 글자가 답에 없음 — 안 번역된 줄
    [InlineData("魔王城完全版", "All")]     // 글자 읽기가 둘째 줄을 틀리게 읽음 (完全版 → 宗全阪) — 답은 그 줄도 읽었으니 전처럼 다 지우고 그림
    [InlineData("魔王城完全", "All")]       // 틀리게 읽은 줄과 겹친 글자(全)도 번역된 줄로 설명 안 되는 글자
    public void Of_MisreadLine_ReadInTheAnswer_IsNotLeftBehind(string source, string kind)
    {
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 600, 400, 100)];
        Assert.Equal(kind, Of(source, boxes: boxes, texts: ["魔王城", "宗全阪"]).Kind.ToString());
    }

    [Fact]
    public void Of_PunctuationInTheSource_IsNotCounted()
    {
        // 답의 원문에 붙은 문장 부호는 설명 안 되는 글자로 안 셈
        Rect[] boxes = [new(100, 100, 400, 100), new(100, 600, 400, 100)];
        Assert.Equal(TextCoverage.Kind.Some, Of("タイトル！？", boxes: boxes, texts: ["タイトル", "ふくだい"]).Kind);
    }

    [Fact]
    public void Of_TwoLetterHint_FollowsTheLineItContinues()
    {
        // 두 글자 힌트는 글로 가리기엔 짧음 — 답에 없어도 같은 줄로 이어진 번역된 줄을 따라감
        Rect[] boxes = [new(100, 100, 400, 100), new(520, 100, 150, 100), new(100, 600, 400, 100)];
        var got = Of("甲乙丙丁", boxes: boxes, texts: ["甲乙丙丁", "前編", "子丑寅卯"]);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0, 1], got.Lines);
    }

    [Fact]
    public void Of_LineIsRead_FromHalfItsLetters()
    {
        // 다섯 글자 가운데 둘(4할)이 답에 있는 줄은 안 번역된 줄
        Rect[] two = [new(100, 100, 400, 100), new(100, 600, 500, 100)];
        Assert.Equal(TextCoverage.Kind.Some, Of("甲乙丙丁戊己", boxes: two, texts: ["甲乙丙丁", "戊己庚辛壬"]).Kind);
        // 네 글자 가운데 둘(절반)이 답에 있는 줄은 번역된 줄 — 셋째 줄만 원문으로 남김
        Rect[] three = [new(100, 100, 400, 100), new(100, 600, 400, 100), new(100, 1100, 800, 100)];
        var got = Of("甲乙丙丁戊己", boxes: three, texts: ["甲乙丙丁", "戊己庚辛", "子丑寅卯辰巳午未"]);
        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0, 1], got.Lines);
    }

    [Fact]
    public void Of_UnboxedInk_FollowsALineOnlyInItsColumnAndNearby()
    {
        // 덩어리는 단을 가로지르는 쪽으로 절반 이상 겹치고 틈이 단 굵기의 두 배 안이어야 그 단으로 이어진 것
        // — 3할 겹친 것·멀리(틈 500) 떨어진 것은 원문으로, 7할 겹친 가까운 것은 번역된 단을 따라감
        Rect[] boxes = [new(100, 100, 100, 600), new(600, 100, 100, 600), new(170, 720, 100, 80), new(130, 820, 100, 80), new(100, 1200, 100, 80)];
        var got = Of("甲乙丙丁", boxes: boxes, texts: ["甲乙丙丁", "子丑寅卯", "", "", ""]);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0, 3], got.Lines);
    }

    [Fact]
    public void Of_UnboxedInkBetweenTwoLines_GoesWithTheOneItOverlapsMore()
    {
        // 두 단에 다 이어지는 덩어리는 더 많이 겹치는 단을 따라감 (위의 번역된 단과는 통째로, 아래의 안 번역된 단과는 6할)
        Rect[] boxes = [new(100, 100, 100, 400), new(100, 520, 100, 80), new(140, 620, 200, 400)];
        var got = Of("甲乙丙丁", boxes: boxes, texts: ["甲乙丙丁", "", "子丑寅卯"]);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0, 1], got.Lines);
        // 겹친 비율은 덩어리 폭에 견줌 — 좁은 번역된 단(6할)보다 넓은 안 번역된 단(8할)에 더 겹치면 원문으로 남김
        Rect[] wide = [new(120, 100, 60, 400), new(100, 520, 100, 80), new(120, 620, 400, 500)];
        Assert.Equal([0], Of("甲乙丙丁", boxes: wide, texts: ["甲乙丙丁", "", "子丑寅卯"]).Lines);
    }

    [Theory]
    [InlineData(380, "Some")]   // 안 번역된 줄의 3할이 번역된 줄들의 상자 안 — 떼어 낼 수 있음
    [InlineData(220, "None")]   // 7할 — 그림이 그 줄을 덮음
    public void Of_ReadBoxOverAnUnreadLine_BlocksFromHalf(int x, string kind)
    {
        Rect[] boxes = [new(100, 100, 400, 100), new(x, 250, 400, 100), new(100, 500, 400, 100)];
        Assert.Equal(kind, Of("甲乙丙丁壬癸子丑", boxes: boxes, texts: ["甲乙丙丁", "戊己庚辛", "壬癸子丑"]).Kind.ToString());
    }

    [Fact]
    public void Of_EmptySource_All()
    {
        Assert.Equal(TextCoverage.Kind.All, Of("").Kind);
    }

    /// <summary>가로 제목 한 줄(글 있음) + 같은 줄의 상자 없는 # + 아랫줄의 상자 없는 부제 두 토막 (글자 다섯·여섯쯤)</summary>
    private static readonly Rect[] Row = [new(100, 100, 880, 200), new(20, 120, 60, 160), new(100, 340, 300, 60), new(430, 340, 350, 60)];
    private static readonly string[] RowTexts = ["甲乙丙丁", "", "", ""];

    [Fact]
    public void Of_EveryLineRead_LooseInkNotInTheAnswer_IsLeftBehind()
    {
        // 글로 가린 줄은 다 번역됐는데 답의 원문에 다른 글자가 없음 — 줄에 안 이어지는 상자 없는 덩어리(아랫줄 부제)는 안 읽은 것이라 원문으로 남김
        var got = Of("#甲乙丙丁", boxes: Row, texts: RowTexts);

        Assert.Equal(TextCoverage.Kind.Some, got.Kind);
        Assert.Equal([0, 1], got.Lines);
        Assert.Equal(new Rect(20, 100, 960, 200), got.Box);
    }

    [Theory]
    [InlineData("甲乙丙丁戊己", "Some")]    // 남는 글자 둘 — 가장 작은 덩어리(글자 다섯쯤)의 절반이 안 됨
    [InlineData("甲乙丙丁戊己庚", "All")]   // 셋 = 절반 이상 — 그 덩어리도 읽은 것일 수 있어 전처럼 다 지우고 그림
    public void Of_EveryLineRead_LooseInk_IsReadWhenTheAnswerHasLettersForHalfOfTheSmallest(string source, string kind)
    {
        Assert.Equal(kind, Of(source, boxes: Row, texts: RowTexts).Kind.ToString());
    }

    [Fact]
    public void Of_EveryLineRead_LooseInk_ExactlyHalfCountsAsRead()
    {
        // 덩어리가 글자 넷쯤이면 남는 글자 둘 = 딱 절반 — 읽은 것일 수 있는 쪽으로 봄
        Rect[] boxes = [Row[0], new(100, 340, 240, 60)];
        Assert.Equal(TextCoverage.Kind.All, Of("甲乙丙丁戊己", boxes: boxes, texts: ["甲乙丙丁", ""]).Kind);
        Assert.Equal(TextCoverage.Kind.Some, Of("甲乙丙丁戊", boxes: boxes, texts: ["甲乙丙丁", ""]).Kind);
    }

    [Fact]
    public void Of_EveryLineRead_LooseInk_TheSmallestSetsTheBar()
    {
        // 남는 글자 하나: 작은 덩어리(글자 하나 반쯤)가 있으면 그것을 읽은 것일 수 있음 — 큰 덩어리만 있으면 안 읽은 것
        Rect[] small = [Row[0], new(100, 340, 90, 60), Row[3]];
        Assert.Equal(TextCoverage.Kind.All, Of("甲乙丙丁戊", boxes: small, texts: ["甲乙丙丁", "", ""]).Kind);
        Rect[] big = [Row[0], Row[3]];
        Assert.Equal(TextCoverage.Kind.Some, Of("甲乙丙丁戊", boxes: big, texts: ["甲乙丙丁", ""]).Kind);
    }

    [Fact]
    public void Of_EveryLineRead_LooseInkUnderTheReadBox_All()
    {
        // 번역된 줄들의 상자가 덩어리를 덮으면 떼어 낼 수 없음 — 덩어리가 글자인지도 몰라 거절하지 않고 전처럼 다 지우고 그림
        Rect[] boxes = [new(100, 100, 880, 200), new(100, 700, 880, 200), new(400, 440, 60, 120)];
        Assert.Equal(TextCoverage.Kind.All, Of("甲乙丙丁戊己庚辛", boxes: boxes, texts: ["甲乙丙丁", "戊己庚辛", ""]).Kind);
    }

    [Fact]
    public void Of_EveryLineRead_ShortTextApart_StillAll()
    {
        // 글이 있는 짧은 힌트는 줄에 안 이어져도 전처럼 다룸 (덩어리만 따로 봄)
        Rect[] boxes = [Row[0], new(100, 340, 60, 60)];
        Assert.Equal(TextCoverage.Kind.All, Of("甲乙丙丁", boxes: boxes, texts: ["甲乙丙丁", "戊"]).Kind);
    }
}
