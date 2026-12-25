using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>줄 나눔 고르기(LineBreaks.Choose): 어절 폭만 받아 어디서 나눌지를 고름 (글꼴 없이 돎).
/// 합성 입력은 한 글자 폭 10(글자 크기 10), 어절 사이 2.5, 줄 높이·줄 간격 13.3.</summary>
public class LineBreaksChooseTests
{
    private const double Em = 10;

    private static LineBreaks.Place Round(double w, double h) => new(w, h, true, Em * 1.33, Em * 1.33, Em, 0);
    private static LineBreaks.Place Box(double w, double h) => new(w, h, false, Em * 1.33, Em * 1.33, Em, 0);

    /// <summary>글자 수 × 10을 폭으로 삼아 고른 줄들 (못 고르면 빈 배열).</summary>
    private static string[] Lines(string text, LineBreaks.Place place)
    {
        var words = text.Split(' ');
        return Lines(words, words.Select(w => w.Length * Em).ToArray(), place);
    }

    private static string[] Lines(string[] words, double[] widths, LineBreaks.Place place)
    {
        var cuts = LineBreaks.Choose(words, widths, Em * 0.25, place with { Letters = words.Sum(w => w.Length) });
        return cuts == null ? [] : cuts.Select((c, i) => string.Join(' ', words[c..(i + 1 < cuts.Length ? cuts[i + 1] : words.Length)])).ToArray();
    }

    [Fact]
    public void Choose_RoomyPlace_KeepsOneLine() =>
        Assert.Equal(["가나다 라마바"], Lines("가나다 라마바", Round(400, 300)));

    [Fact]
    public void Choose_LineNearlyAsWideAsThePlace_TakesTwoLines() =>
        Assert.Equal(["가나다", "라마바"], Lines("가나다 라마바", Round(70, 300)));

    [Fact]
    public void Choose_TwoLinesTooTallForThePlace_KeepsTheTightLine() =>
        Assert.Equal(["가나다 라마바"], Lines("가나다 라마바", Round(70, 26)));

    [Fact]
    public void Choose_TightPair_StaysTogetherWhenAnotherBreakFits() =>
        Assert.Equal(["나는", "할 수 있어"], Lines("나는 할 수 있어", Round(60, 300)));

    [Fact]
    public void Choose_TightPair_TakesAnExtraLineRatherThanSplit() =>
        Assert.Equal(["가나다라", "할 수", "마바사아"], Lines("가나다라 할 수 마바사아", Round(70, 300)));

    [Fact]
    public void Choose_TightPairWiderThanThePlace_IsSplit() =>
        Assert.Equal(["할", "수"], Lines("할 수", Round(24, 300)));

    [Fact]
    public void Choose_BreakAfterPunctuation_IsPreferred() =>
        Assert.Equal(["그래,", "알았어 갈게"], Lines("그래, 알았어 갈게", Round(80, 300)));

    [Fact]
    public void Choose_LoneShortLastLine_IsAvoided() =>
        Assert.Equal(["가나다라마", "바사아자차 카"], Lines("가나다라마 바사아자차 카", Round(120, 300)));

    [Fact]
    public void Choose_LastLineUnderHalfTheAverage_IsAvoidedEvenAtAWeakBond() =>
        Assert.Equal(["선배의", "가나다라 마바"], Lines("선배의 가나다라 마바", Round(100, 300)));

    [Fact]
    public void Choose_BreakAfterAConnectiveEnding_IsPreferred() =>
        Assert.Equal(["가나다 입고", "라마바사"], Lines("가나다 입고 라마바사", Round(100, 300)));

    [Fact]
    public void Choose_BreakAfterAComma_BeatsTheLongerLastLine() =>
        Assert.Equal(["가나다 라마,", "바사아자"], Lines("가나다 라마, 바사아자", Round(120, 300)));

    [Fact]
    public void Choose_RoundPlace_NeverTakesALineOverTheWidthLimit()
    {
        // 한 줄은 둥근 자리 폭의 0.92를 넘고 두 줄은 높이가 넘침: 둥근 자리는 못 고르고 네모 자리는 한 줄
        Assert.Empty(Lines("가나다 라마바", Round(67, 27.5)));
        Assert.Equal(["가나다 라마바"], Lines("가나다 라마바", Box(67, 27.5)));
    }

    [Fact]
    public void Choose_BreaksThatCostTheSame_KeepTheLinesEven() =>
        Assert.Equal(["가나 다라", "마바 사아"], Lines("가나 다라 마바 사아", Round(100, 300)));

    [Fact]
    public void Choose_LowBubble_KeepsLinesAwayFromItsTopAndBottom()
    {
        // 같은 글·같은 폭: 높은 풍선은 석 줄, 낮은 풍선은 위아래 줄이 끝에 닿으니 두 줄
        string[] words = ["가나다", "라마바", "사아자"];
        double[] widths = [34.25, 34.25, 34.25];

        Assert.Equal(["가나다", "라마바", "사아자"], Lines(words, widths, Round(80, 200)));
        Assert.Equal(["가나다", "라마바 사아자"], Lines(words, widths, Round(80, 45.8)));
    }

    [Fact]
    public void Choose_WeakBond_IsKeptWhenTheOtherBreakIsFree() =>
        Assert.Equal(["가나의 다라", "마바사"], Lines("가나의 다라 마바사", Round(100, 300)));

    [Fact]
    public void Choose_NegatorAndVerb_StayTogetherEvenIfAnotherPairSplits() =>
        Assert.Equal(["가나다라", "안 되는", "거지~♡♡"], Lines("가나다라 안 되는 거지~♡♡", Round(90, 300)));

    [Fact]
    public void Choose_OneLetterLine_IsAvoided_ButAnInterjectionMayStandAlone()
    {
        // 폭이 같은 두 글: 한 글자 어절은 줄 하나를 못 차지하고, 쉼표로 끝난 감탄사는 차지함
        double[] widths = [10, 20, 20];

        Assert.Equal(["가 가나", "다라"], Lines(["가", "가나", "다라"], widths, Round(39, 200)));
        Assert.Equal(["앗,", "가나", "다라"], Lines(["앗,", "가나", "다라"], widths, Round(40, 200)));
        // 글자 수는 부호를 빼고 셈
        Assert.Equal(["「가 가나", "다라"], Lines(["「가", "가나", "다라"], widths, Round(39, 200)));
    }

    [Fact]
    public void Choose_SplitsThatCostTheSameOtherwise_PutTheLongerLineLast() =>
        Assert.Equal(["가나다", "라마 바사아자"], Lines("가나다 라마 바사아자", Box(100, 200)));

    [Fact]
    public void Choose_RoundPlace_CountsLinesFarFromTheMiddleAsTighter()
    {
        // 같은 글·같은 크기의 자리: 네모는 두 줄, 둥근 자리는 아랫줄이 풍선 끝에 가까워 세 줄
        Assert.Equal(["가나다라", "마바 사아자차"], Lines("가나다라 마바 사아자차", Box(70, 140)));
        Assert.Equal(["가나다라", "마바", "사아자차"], Lines("가나다라 마바 사아자차", Round(70, 140)));
    }

    [Fact]
    public void Choose_WordsWithoutHangul_BreakAfterTheComma() =>
        Assert.Equal(["AAAA", "BBBB,", "CCCC DDDD"], Lines(["AAAA", "BBBB,", "CCCC", "DDDD"], [40, 50, 40, 40], Round(110, 200)));

    [Fact]
    public void Choose_LinesOfOneLetterEach_AreRejected()
    {
        // 글이 여섯 자를 넘고 세 줄 이상인데 가장 긴 줄이 두 자에 못 미치면 버림
        string[] words = ["가", "나", "다", "라", "마", "바", "사", "아"];
        var widths = Enumerable.Repeat(10.0, 8).ToArray();

        Assert.Empty(Lines(words, widths, Round(11.5, 400)));
        Assert.Equal(["가 나", "다 라", "마 바", "사 아"], Lines(words, widths, Round(30, 400)));
    }

    [Fact]
    public void Choose_NoSplitFitsThePlace_ReturnsNull() =>
        Assert.Empty(Lines(["가나다라마바사", "아자차카타파하"], [70, 70], Round(50, 300)));

    [Theory]
    // 원형(파이썬)이 같은 입력에 낸 답
    [InlineData(new[] { 30.0, 30, 50, 10, 40, 20 }, 60, 60, true, null)]
    [InlineData(new[] { 20.0, 40, 50, 10, 50 }, 90, 60, false, new[] { 0, 2, 3 })]
    [InlineData(new[] { 30.0, 20, 40, 20, 10 }, 90, 240, false, new[] { 0, 2 })]
    [InlineData(new[] { 20.0, 10, 10 }, 90, 60, false, new[] { 0 })]
    [InlineData(new[] { 20.0, 30, 30 }, 90, 240, false, new[] { 0, 1 })]
    [InlineData(new[] { 20.0, 20, 20, 40, 30, 10, 30 }, 160, 60, false, new[] { 0, 3 })]
    // 여유의 값이 답을 가르는 입력: 아주 빠듯한 한 줄보다 두 줄 · 넉넉한 쪽으로 조금 기움 · 줄 길이가 크게 어긋나는 두 줄보다 한 줄
    [InlineData(new[] { 50.0, 30 }, 90, 40, true, new[] { 0, 1 })]
    [InlineData(new[] { 40.0, 40 }, 90, 60, true, new[] { 0, 1 })]
    [InlineData(new[] { 10.0, 40, 40 }, 100, 50, false, new[] { 0 })]
    // 둥근 자리
    [InlineData(new[] { 10.0, 30, 50, 40 }, 120, 130, true, new[] { 0, 2 })]
    [InlineData(new[] { 30.0, 40, 20, 20 }, 60, 50, true, new[] { 0, 1, 2 })]
    public void Choose_PlainWords_MatchesThePrototype(double[] widths, double w, double h, bool round, int[]? expected)
    {
        var words = widths.Select(x => new string('가', (int)(x / Em))).ToArray();
        var place = (round ? Round(w, h) : Box(w, h)) with { Letters = words.Sum(x => x.Length) };

        Assert.Equal(expected, LineBreaks.Choose(words, widths, Em * 0.25, place));
    }

    [Theory]
    // 줄 높이와 줄 간격이 다른 글꼴: 둘을 바꿔 넣으면 답이 달라지는 입력 (원형이 낸 답)
    [InlineData(new[] { 30.0, 10, 10, 40, 30 }, 60, 70, 11.5, 15.0, new[] { 0, 2, 4 })]
    [InlineData(new[] { 30.0, 10, 10, 40, 30 }, 60, 70, 15.0, 11.5, new[] { 0, 1, 3, 4 })]
    [InlineData(new[] { 10.0, 40, 10, 20, 50, 40 }, 80, 70, 11.5, 15.0, new[] { 0, 2, 4, 5 })]
    [InlineData(new[] { 10.0, 40, 10, 20, 50, 40 }, 80, 70, 15.0, 11.5, new[] { 0, 3, 5 })]
    public void Choose_LineHeightAndAdvanceDiffer_MatchesThePrototype(double[] widths, double w, double h, double lineHeight, double advance, int[] expected)
    {
        var words = widths.Select(x => new string('가', (int)(x / Em))).ToArray();
        var place = new LineBreaks.Place(w, h, true, lineHeight, advance, Em, words.Sum(x => x.Length));

        Assert.Equal(expected, LineBreaks.Choose(words, widths, Em * 0.25, place));
    }

    [Theory]
    [InlineData(double.NaN, 20.0)]
    [InlineData(double.PositiveInfinity, 20.0)]
    [InlineData(20.0, double.NaN)]
    public void Choose_WidthThatIsNotANumber_ReturnsNull(double first, double second) =>
        Assert.Null(LineBreaks.Choose(["가나", "다라"], [first, second], 2.5, Round(200, 200)));

    [Fact]
    public void Choose_SingleWord_ReturnsNull() =>
        Assert.Null(LineBreaks.Choose(["가나다"], [30], 2.5, Round(200, 200)));

    [Fact]
    public void Choose_MoreWordsThanTheLimit_ReturnsNull()
    {
        var sixteen = Enumerable.Repeat("가", 16).ToArray();
        var seventeen = Enumerable.Repeat("가", 17).ToArray();

        Assert.NotNull(LineBreaks.Choose(sixteen, Enumerable.Repeat(10.0, 16).ToArray(), 2.5, Round(400, 400)));
        Assert.Null(LineBreaks.Choose(seventeen, Enumerable.Repeat(10.0, 17).ToArray(), 2.5, Round(400, 400)));
    }

    [Fact]
    public void Choose_WidthsNotMatchingTheWords_ReturnsNull() =>
        Assert.Null(LineBreaks.Choose(["가나", "다라"], [20], 2.5, Round(200, 200)));

    [Theory]
    [InlineData(0, 200, 13.3, 13.3, 10)]
    [InlineData(200, 0, 13.3, 13.3, 10)]
    [InlineData(-5, 200, 13.3, 13.3, 10)]
    [InlineData(200, 200, 0, 13.3, 10)]
    [InlineData(200, 200, 13.3, 0, 10)]
    [InlineData(200, 200, 13.3, 13.3, 0)]
    [InlineData(double.NaN, 200, 13.3, 13.3, 10)]
    [InlineData(200, double.NaN, 13.3, 13.3, 10)]
    public void Choose_DegeneratePlace_ReturnsNull(double w, double h, double lineHeight, double advance, double size) =>
        Assert.Null(LineBreaks.Choose(["가나", "다라"], [20, 20], 2.5, new LineBreaks.Place(w, h, true, lineHeight, advance, size, 4)));

    [Fact]
    public void Choose_RandomInputs_StayInsideThePlaceAndKeepEveryWord()
    {
        var rng = new Random(11);
        int chosen = 0;
        for (int run = 0; run < 400; run++)
        {
            int m = rng.Next(2, 9);
            var widths = Enumerable.Range(0, m).Select(_ => 10.0 * rng.Next(1, 6)).ToArray();
            var words = widths.Select(x => new string('가', (int)(x / Em))).ToArray();
            double w = 40 + rng.Next(0, 160), h = 30 + rng.Next(0, 240);
            bool round = rng.Next(2) == 0;
            int letters = words.Sum(x => x.Length);
            var place = (round ? Round(w, h) : Box(w, h)) with { Letters = letters };

            var cuts = LineBreaks.Choose(words, widths, 2.5, place);
            if (cuts == null) continue;
            chosen++;

            // 줄 머리는 0에서 시작해 늘어남
            Assert.Equal(0, cuts[0]);
            Assert.True(cuts.Zip(cuts.Skip(1), (a, b) => b > a).All(x => x), string.Join(",", cuts));
            Assert.True(cuts[^1] < m);
            var lineWidths = cuts.Select((c, i) =>
            {
                int end = i + 1 < cuts.Length ? cuts[i + 1] : m;
                return widths[c..end].Sum() + (end - c - 1) * 2.5;
            }).ToArray();
            double widest = lineWidths.Max(), height = 13.3 + (cuts.Length - 1) * 13.3;
            // 옛 판정의 한도: 줄 폭, 자리 안에 드는지, 한 줄에 한두 자씩 쌓이지 않는지
            Assert.True(widest <= (round ? w * 0.92 : w) + 1e-9, $"run {run}: {widest} > {w}");
            double score = round ? Math.Pow(widest / w, 2.6) + Math.Pow(height / h, 2.6) : Math.Max(widest / (w * 1.05 + 2), height / (h + 2));
            Assert.True(score < 1.0001, $"run {run}: score {score}");
            Assert.False(letters > 6 && cuts.Length > 2 && widest < Em * 1.7, $"run {run}: narrow");
            Assert.Equal(cuts, LineBreaks.Choose(words, widths, 2.5, place));
        }
        Assert.True(chosen > 200, $"chosen {chosen}");
    }
}
