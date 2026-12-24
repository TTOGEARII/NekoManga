using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>원본 언어 '자동'의 가리는 규칙: 읽은 글 블록마다 중국어 꼴·일본어 꼴을 가려 그 표로 정한다 (값의 근거는 notes/source-auto.md)</summary>
public class SourceLanguageTests
{
    [Theory]
    // 중국어 꼴: 가나 없이 한자가 넷 이상 이어짐
    [InlineData("你在干什么啊", "zh")]
    [InlineData("一二三四", "zh")]
    [InlineData("不要啊，快住手！", "zh")]        // 쉼표·느낌표는 없는 셈 (여섯 자가 이어짐)
    [InlineData("不要…不要", "zh")]               // 말줄임표도
    [InlineData("一二 三四", "zh")]               // 빈칸도
    [InlineData("一二1三四", "zh")]               // 숫자도
    [InlineData("明日来了", "zh")]
    [InlineData("一二三四ー", "zh")]              // 한자 글에 낀 늘임표·가운뎃점은 가나가 아님 (줄표·말줄임 점을 그렇게 읽음)
    [InlineData("我・・・我不知道", "zh")]
    // 일본어 꼴: 한자·가나 넷 이상 + 그 3할 이상이 가나
    [InlineData("なにしてるの", "ja")]
    [InlineData("先生、おはようございます", "ja")]
    [InlineData("大丈夫だよ", "ja")]
    [InlineData("ドキドキ", "ja")]
    [InlineData("一二あい", "ja")]
    [InlineData("一二三四五六七あいう", "ja")]    // 열 가운데 가나 셋
    // 표 없음
    [InlineData("一二三", null)]                  // 한자가 넷이 안 됨
    [InlineData("你好", null)]
    [InlineData("一二X三四", null)]               // 라틴 글자가 끼면 끊김
    [InlineData("一二三四あ", null)]              // 가나가 하나라도 끼면 중국어 꼴이 아님 (가나 하나로는 일본어 꼴도 아님)
    [InlineData("キャーーー", null)]              // 늘임표·가운뎃점은 글자가 아님 (빼면 가나 둘)
    [InlineData("一二三あ", null)]
    [InlineData("一あい", null)]                  // 글자가 넷이 안 됨
    [InlineData("あっ", null)]
    [InlineData("一二三四五六七八あい", null)]    // 열 가운데 가나 둘
    [InlineData("東京都千代田区永田町にて", null)]
    [InlineData("ABC123", null)]
    [InlineData("", null)]
    public void Looks_VotesByTheLettersOfOneBlock(string text, string? expected)
    {
        Assert.Equal(expected, SourceLanguage.Looks(text));
    }

    [Theory]
    [InlineData("★米･氷X米X米*♡X*丈")]
    [InlineData("米*****O风米风*")]
    public void Looks_PatternSoup_HasNoVote(string text)
    {
        // 소품의 무늬를 글로 읽은 블록 (한자 낱글자 + 기호) — 표가 되면 일본어 책의 표지가 중국어로 넘어감
        Assert.Null(SourceLanguage.Looks(text));
    }

    [Fact]
    public void Looks_KanjiOnlyJapanese_CountsAsChinese()
    {
        // 한자뿐인 일본어 글은 글자만으로는 못 가림 (드물어서 표로 밀림)
        Assert.Equal(SourceLanguage.Chinese, SourceLanguage.Looks("絶対無敵"));
    }

    [Fact]
    public void Tally_CountsEachBlockOnce_AndSkipsBlocksWithoutAVote()
    {
        var (zh, ja) = SourceLanguage.Tally(["你在干什么啊", "なにしてるの", "你好", "", "不要啊，快住手！", "ドキドキ", "大丈夫だよ"]);

        Assert.Equal((2, 3), (zh, ja));
    }

    [Theory]
    // 표가 둘은 있어야 가림
    [InlineData(0, 0, null)]
    [InlineData(1, 0, null)]
    [InlineData(0, 1, null)]
    [InlineData(2, 0, "zh")]
    [InlineData(0, 2, "ja")]
    // 중국어 꼴이 4할 이상이면 중국어 (중국어판에는 일본어 글이 남지만 일본어 책에 한자뿐인 글은 드묾)
    [InlineData(1, 1, "zh")]
    [InlineData(1, 2, "ja")]
    [InlineData(2, 3, "zh")]
    [InlineData(4, 6, "zh")]
    [InlineData(3, 5, "ja")]
    // 일본어 글이 남은 중국어판의 앞쪽 몇 쪽 · 책에서 고르게 뽑은 쪽들
    [InlineData(3, 2, "zh")]
    [InlineData(5, 4, "zh")]
    [InlineData(36, 5, "zh")]
    [InlineData(1, 40, "ja")]
    public void Decide_ChineseFromFourTenthsOfTheVotes(int zh, int ja, string? expected)
    {
        Assert.Equal(expected, SourceLanguage.Decide(zh, ja));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "0")]
    [InlineData(5, "0,1,2,3,4")]
    [InlineData(8, "0,1,2,3,4,5,6,7")]
    [InlineData(9, "0,1,2,3,5,6,7,8")]
    [InlineData(16, "1,3,5,7,9,11,13,15")]
    [InlineData(231, "14,43,72,101,129,158,187,216")]     // 책을 여덟 토막으로 나눈 한가운데
    public void Sample_AllPagesOfASmallJob_OtherwiseEightSpreadAcrossTheBook(int pages, string expected)
    {
        Assert.Equal(expected, string.Join(",", SourceLanguage.Sample(pages)));
    }

    [Fact]
    public void Sample_IsAlwaysDistinctAscendingAndInRange()
    {
        for (int pages = 9; pages <= 300; pages++)
        {
            var got = SourceLanguage.Sample(pages);
            Assert.Equal(SourceLanguage.SamplePages, got.Length);
            Assert.True(got[0] >= 0 && got[^1] < pages, $"{pages}쪽");
            for (int i = 1; i < got.Length; i++) Assert.True(got[i] > got[i - 1], $"{pages}쪽");
        }
    }

    [Theory]
    // 맞는 엔진으로 읽은 글은 글자를 모아 가나가 3할 이상이면 일본어, 아니면 중국어 (글이 조금이어도 가림)
    [InlineData(new[] { "你在干什么啊" }, "zh")]
    [InlineData(new[] { "なにしてるの" }, "ja")]
    [InlineData(new[] { "不要", "啊" }, "zh")]
    [InlineData(new[] { "先生", "あっ" }, "ja")]
    [InlineData(new[] { "なにしてるの", "先生" }, "ja")]                      // 어느 블록의 글자든 다 모음
    [InlineData(new[] { "一二三四五六七", "あいう" }, "ja")]                  // 열 가운데 가나 셋
    [InlineData(new[] { "一二三四五六七八", "あい" }, "zh")]                  // 열 가운데 가나 둘
    [InlineData(new[] { "全員集合！", "わかりました", "はい！" }, "ja")]      // 블록마다가 아니라 글자를 모아 봄 (한자뿐인 블록이 끼어도)
    [InlineData(new[] { "不要", "你の" }, "zh")]                              // 중국어 글에 낀 낱 가나
    [InlineData(new[] { "不要・・・", "啊ー" }, "zh")]                        // 말줄임 점·늘임표는 글자가 아님
    [InlineData(new[] { "ABC", "" }, null)]
    [InlineData(new string[0], null)]
    public void OfRead_DecidesEvenFromLittleText(string[] texts, string? expected)
    {
        Assert.Equal(expected, SourceLanguage.OfRead(texts));
    }

    // ── 작업 시작 때: 고르게 뽑은 쪽만 읽어 표를 모음 ──

    private static readonly string[] ChinesePage = ["你在干什么啊", "我不知道你在说什么"];
    private static readonly string[] JapanesePage = ["なにしてるの", "大丈夫だよ"];
    private static string[] Files(int n) => [.. Enumerable.Range(0, n).Select(i => $"p{i:D3}.png")];
    private static Task<IReadOnlyList<string>> Read(string[] texts) => Task.FromResult<IReadOnlyList<string>>(texts);

    [Fact]
    public async Task DetectAsync_ReadsOnlyTheSampledPages()
    {
        var files = Files(20);
        var read = new List<string>();

        await SourceLanguage.DetectAsync(files, (f, _) => { read.Add(f); return Read(ChinesePage); }, CancellationToken.None);

        Assert.Equal(SourceLanguage.Sample(20).Select(i => files[i]), read);
    }

    [Fact]
    public async Task DetectAsync_PoolsTheVotesOfAllSampledPages()
    {
        // 쪽마다 정하지 않고 표를 모아 한 번에 정함 (한 쪽은 일본어 글뿐이어도)
        var files = Files(8);

        var found = await SourceLanguage.DetectAsync(files, (f, _) => Read(f == files[0] ? JapanesePage : ChinesePage), CancellationToken.None);

        Assert.Equal(new SourceLanguage.Found(SourceLanguage.Chinese, 14, 2, 8), found);
    }

    [Fact]
    public async Task DetectAsync_JapaneseBook_IsJapanese()
    {
        var found = await SourceLanguage.DetectAsync(Files(40), (_, _) => Read(JapanesePage), CancellationToken.None);

        Assert.Equal(new SourceLanguage.Found(SourceLanguage.Japanese, 0, 16, 8), found);
    }

    [Fact]
    public async Task DetectAsync_UnreadablePage_IsSkipped()
    {
        // 못 읽는 쪽 하나가 가리기를 막지 않음 (그 쪽의 실패는 제 차례에 알림)
        var files = Files(8);

        var found = await SourceLanguage.DetectAsync(files, (f, _) => f == files[3] ? throw new InvalidDataException("깨진 그림") : Read(ChinesePage), CancellationToken.None);

        Assert.Equal(new SourceLanguage.Found(SourceLanguage.Chinese, 14, 0, 7), found);
    }

    [Fact]
    public async Task DetectAsync_Cancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        int reads = 0;

        var task = SourceLanguage.DetectAsync(Files(8), (_, ct) =>
        {
            if (++reads == 2) cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Read(ChinesePage);
        }, cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task DetectAsync_CancelledOnTheLastPage_StillThrows()
    {
        // 마지막 쪽을 읽다 멈춰도 멈춤을 삼키고 판정을 돌려주지 않음
        using var cts = new CancellationTokenSource();
        int reads = 0;

        var task = SourceLanguage.DetectAsync(Files(2), (_, ct) =>
        {
            if (++reads == 2) cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Read(ChinesePage);
        }, cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task DetectAsync_TooLittleText_LangIsNull()
    {
        var found = await SourceLanguage.DetectAsync(Files(3), (_, _) => Read(["你好"]), CancellationToken.None);

        Assert.Equal(new SourceLanguage.Found(null, 0, 0, 3), found);
    }

    [Fact]
    public async Task DetectAsync_NoFiles_LangIsNull()
    {
        var found = await SourceLanguage.DetectAsync([], (_, _) => throw new InvalidOperationException("읽을 쪽이 없음"), CancellationToken.None);

        Assert.Equal(new SourceLanguage.Found(null, 0, 0, 0), found);
    }

    // ── 작업 밖: 이미 읽은 글(식자 정보의 원문)로 그 책의 언어를 정함 ──

    private static TextBlockInfo Block(string source) => new(0, 0, 10, 10, source, "번역", 12, false, "#000000");

    [Fact]
    public void Pin_PickedSource_IsTheSameSettings()
    {
        var s = new AppSettings { TranslateSource = "ja" };

        Assert.Same(s, SourceLanguage.Pin(s, [Block("你在干什么啊")]));
    }

    [Theory]
    [InlineData("你在干什么啊", "zh")]
    [InlineData("なにしてるの", "ja")]
    public void Pin_AutoSource_TakesTheLanguageOfTheRecordedSource(string read, string expected)
    {
        var s = new AppSettings { TranslateSource = "auto", TranslateTarget = "en" };

        var pinned = SourceLanguage.Pin(s, [Block(read)]);

        Assert.Equal((expected, "en"), (pinned.TranslateSource, pinned.TranslateTarget));
        Assert.Equal("auto", s.TranslateSource);
    }

    [Fact]
    public void Pin_AutoSource_NothingToTellFrom_StaysAsItIs()
    {
        var s = new AppSettings { TranslateSource = "auto" };

        Assert.Same(s, SourceLanguage.Pin(s, Array.Empty<TextBlockInfo>()));
        Assert.Same(s, SourceLanguage.Pin(s, [Block("ABC"), Block("")]));
    }

    [Fact]
    public void Pin_AutoSource_ReadsTheLetterRecordsOfTheResults()
    {
        using var t = new TempDir();
        var s = new AppSettings { TranslateSource = "auto" };
        string a = t.At("out", "01.png"), b = t.At("out", "02.png"), none = t.At("out", "03.png");
        new LetterSidecar("src1.png", 10, 10, "base1.png", [Block("你在干什么啊")]).Save(a);
        new LetterSidecar("src2.png", 10, 10, "base2.png", [Block("我不知道你在说什么"), Block("なにしてるの")]).Save(b);

        Assert.Equal("zh", SourceLanguage.Pin(s, [a, b, none]).TranslateSource);   // 화의 식자 정보를 모아 봄
        Assert.Same(s, SourceLanguage.Pin(s, [none]));                               // 식자 정보가 없으면 못 가림
        var picked = new AppSettings { TranslateSource = "ja" };
        Assert.Same(picked, SourceLanguage.Pin(picked, [a, b]));
    }
}
