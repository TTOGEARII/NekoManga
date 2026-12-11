using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>중국어 원고의 읽기 손질(<see cref="HanLookalikes"/>): 일본어도 읽는 엔진이 한자를 닮은 가나(才 → オ, 了 → ろ)로 읽은 것을 한자로 되돌림.
/// 중국어 글에는 가나가 없다는 것에 기댐 — 한자가 으뜸인 글에서, 가나끼리 이어지지 않고 홀로 낀 닮은 글자만.</summary>
public class HanLookalikesTests
{
    [Theory]
    [InlineData("オ华！", "才华！")]
    [InlineData("等下!オ华！突然之间别这么激烈！", "等下!才华！突然之间别这么激烈！")]
    [InlineData("这么一来反倒更有距离感ろ…", "这么一来反倒更有距离感了…")]
    [InlineData("之后我就直呼「你」る", "之后我就直呼「你」了")]
    [InlineData("用カ一点", "用力一点")]
    [InlineData("开ロ说话", "开口说话")]
    [InlineData("ヌ来了", "又来了")]
    [InlineData("ニ十エ人", "二十工人")]            // 한자를 사이에 두고 떨어진 것은 저마다 홀로
    public void Fix_AKanaTwinStandingAloneInChineseText_BecomesTheHanCharacter(string read, string expected) =>
        Assert.Equal(expected, HanLookalikes.Fix(read));

    [Theory]
    [InlineData('オ', '才')]
    [InlineData('カ', '力')]
    [InlineData('ロ', '口')]
    [InlineData('ニ', '二')]
    [InlineData('エ', '工')]
    [InlineData('タ', '夕')]
    [InlineData('ト', '卜')]
    [InlineData('ハ', '八')]
    [InlineData('ヌ', '又')]
    [InlineData('ろ', '了')]
    [InlineData('る', '了')]
    public void Fix_EveryTwinInTheTable(char kana, char han) => Assert.Equal($"我们{han}你们", HanLookalikes.Fix($"我们{kana}你们"));

    [Theory]
    [InlineData("ぷるん")]                       // 가나뿐인 효과음 (중국어판에 남은 일본어)
    [InlineData("ロ…")]                          // 한자가 없음
    [InlineData("ちロ")]
    [InlineData("ロAB")]                         // 한자가 글자의 절반에 못 미침 (잡음)
    [InlineData("何プムにチぷ")]
    [InlineData("真是太カワ了吧我说")]            // 가나가 이어진 낱말(뒤가 가나)은 일본어 그대로
    [InlineData("真是太ワカ了吧我说")]            // (앞이 가나)
    [InlineData("欢乐的时光真是转瞬即逝ー")]       // 표에 없는 가나(장음·は·か…)는 안 건드림
    [InlineData("擦了怎么か笨蛋")]
    [InlineData("你今天打算做什么？")]            // 가나가 없는 글
    [InlineData("")]
    public void Fix_LeavesEverythingElseAsRead(string read) => Assert.Equal(read, HanLookalikes.Fix(read));

    /// <summary>정해 둔 글을 돌려주는 가짜 읽기 엔진</summary>
    private sealed class Reader(params string[] texts) : ITextRecognizer
    {
        public bool IsReady => true;
        public string[] RecognizeBatch(IReadOnlyList<Mat> crops) => [.. texts];
    }

    [Fact]
    public void ReadTexts_ChineseSource_FixesTheTwins_OtherSourcesStayAsRead()
    {
        var reader = new Reader("オ华！", "ぷるん", "");

        Assert.Equal(["才华！", "ぷるん", ""], EmbeddedTranslator.ReadTexts(reader, [], "zh"));
        Assert.Equal(["才华！", "ぷるん", ""], EmbeddedTranslator.ReadTexts(reader, [], "zh-Hans"));
        Assert.Equal(["オ华！", "ぷるん", ""], EmbeddedTranslator.ReadTexts(reader, [], "ja"));
    }
}
