using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>제목 로고처럼 큰 한자 글씨의 조각은 번역도 지우기도 안 함 (EmbeddedTranslator.KeepAsDrawn).
/// 로고가 글자 묶음마다 따로 잡혀 조각마다 소리만 옮겨지고 못 잡은 글자는 원문으로 남아 반쪽 번역이 됐음 (2026-12-01 사용자 "이렇게 될 거면 번역을 하지 말아주고").
/// 좌표는 그 화의 실제 블록 (1973×2880 쪽, 표지는 2880×1173).</summary>
public class TitleLetteringTests
{
    private const int W = 1973, H = 2880;

    private static (DetectedBlock Box, string Text) B(int x1, int y1, int x2, int y2, string text, bool hand = false) =>
        (new DetectedBlock(x1, y1, x2, y2, 0.9f, true, hand), text);

    private static bool[] Keep(int w, int h, bool titles, params (DetectedBlock Box, string Text)[] blocks) =>
        EmbeddedTranslator.KeepAsDrawn(blocks, w, h, titles);

    [Theory]
    // 소품의 되풀이 무늬를 읽은 글 — 한자가 한두 글자 토막으로 흩어지고 꾸밈 기호 두 가지가 낌
    [InlineData("★米･氷X米X米*♡X*丈", true)]
    [InlineData("米★氷＊丈", true)]
    // 꾸밈 기호 한 가지 + 낱 라틴 글자
    [InlineData("米X氷*丈", true)]
    // 가나 토막도 글자 토막
    [InlineData("ア★イ＊ウ", true)]
    // 토막이 둘뿐이거나 세 글자 토막·라틴 낱말이 든 글은 무늬가 아님
    [InlineData("祝★開店☆", false)]
    [InlineData("米★氷＊大丈夫", false)]
    [InlineData("米OK氷*丈", false)]
    // 대사: 토막이 길거나, 가린 글자 표시 한 가지뿐이거나, 하트·점·숫자·괄호뿐
    [InlineData("不要過來！", false)]
    [InlineData("【完全版】", false)]
    [InlineData("嗯…啊…啊♡", false)]
    [InlineData("啊♡啊♡啊♡", false)]
    [InlineData("操＊的＊＊她", false)]
    [InlineData("A級、B級、C級", false)]
    [InlineData("1個2個3個", false)]
    [InlineData("★本日限定★特別版★", false)]
    [InlineData("あ…あ…あっ", false)]
    [InlineData("", false)]
    public void LooksLikePattern_SymbolSoupOnly(string text, bool pattern)
    {
        Assert.Equal(pattern, EmbeddedTranslator.LooksLikePattern(text));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void KeepAsDrawn_PatternReadAsText_KeptWhenAsked(bool patterns, bool kept)
    {
        // 무늬를 글로 읽은 블록은 번역도 지우기도 안 함 — 보라고 한 작업에서만 (일본어 원고는 안 봄)
        var keep = EmbeddedTranslator.KeepAsDrawn([B(1028, 0, 1340, 255, "★米･氷X米X米*♡X*丈"), B(300, 900, 380, 1100, "不要過來")], 1443, 2047, true, patterns: patterns);

        Assert.Equal([kept, false], keep);
    }

    /// <summary>풍선 판정을 주고 고름 (inBubble = 블록 차례 → 풍선 안인지)</summary>
    private static bool[] KeepJudged(int w, int h, Func<int, bool> inBubble, params (DetectedBlock Box, string Text)[] blocks) =>
        EmbeddedTranslator.KeepAsDrawn(blocks, w, h, true, inBubble);

    [Fact]
    public void Keep_TitlePiecesInColumn_AreKept() =>
        // 4쪽(2880×1918)의 '#有'·'料'(米로 읽힘) — 큰 글자(4%)지만 아주 큰 글자(10%)는 아님
        Assert.Equal([true, true], Keep(2880, 1918, true, B(1419, 443, 1512, 721, "#有"), B(1388, 755, 1461, 887, "米")));

    [Fact]
    public void Keep_LoneBigKanjiAlone_IsTranslated() =>
        // 큰 한자 한 글자가 혼자면 외침일 수 있음 — 같은 줄의 다른 큰 조각이 있을 때만 제목
        Assert.Equal([false], Keep(2880, 1918, true, B(1388, 755, 1461, 887, "何")));

    [Fact]
    public void Keep_TitlePiecesAllInBubble_AreTranslated() =>
        // 조각이 다 풍선 안이면 큰 외침들 — 제목은 적어도 한 조각이 그림 위
        Assert.Equal([false, false], KeepJudged(2880, 1918, _ => true, B(1419, 443, 1512, 721, "#有"), B(1388, 755, 1461, 887, "米")));

    [Fact]
    public void Keep_TitlePieceJudgedInBubble_FollowsItsLine() =>
        // 5쪽 '#有'는 흰 테두리 때문에 풍선 안으로 판정됨 — 같은 줄의 '料'가 그림 위라 같이 그대로
        Assert.Equal([true, true], KeepJudged(W, H, k => k == 0, B(119, 89, 370, 471, "#有"), B(103, 631, 358, 854, "料")));

    [Fact]
    public void Keep_GiantKanjiInBubble_IsTranslated() =>
        Assert.Equal([false], KeepJudged(W, H, _ => true, B(109, 1225, 364, 2789, "#料少女女")));

    [Fact]
    public void Keep_CoverSubtitlePiece_JoinsTitle()
    {
        // 표지 부제 【完全版】에서 '完'이 안 잡혀 남은 '全版' — 제목 줄과 크기가 1.93배라도 같이 그대로 (반쪽 번역 막기)
        var keep = Keep(2880, 1173, true,
            B(1368, 252, 1498, 544, "#有料"), B(1425, 553, 1497, 637, "少"), B(1292, 640, 1343, 741, "全版"), B(1399, 660, 1500, 755, "女"));

        Assert.Equal([true, true, true, true], keep);
    }

    [Fact]
    public void Keep_GiantKanjiColumn_IsKept() =>
        Assert.Equal([true], Keep(W, H, true, B(109, 1225, 364, 2789, "#料少女女")));

    [Fact]
    public void Keep_TitleRow_KeepsKanjiPiecesTogether()
    {
        // 두 글자 조각(料斗)은 혼자서는 안 걸리지만 한 줄의 다른 조각이 걸리면 같이 그대로 (반쪽 번역 막기)
        var keep = Keep(W, H, true,
            B(300, 2530, 530, 2752, "有"), B(618, 2527, 843, 2752, "料斗"), B(1022, 2532, 1156, 2695, "少", hand: true), B(1257, 2527, 1476, 2749, "女"));

        Assert.Equal([true, true, true, true], keep);
    }

    [Fact]
    public void Keep_TitleColumn_OnCover() =>
        Assert.Equal([true, true, true], Keep(2880, 1173, true, B(1368, 252, 1498, 544, "#有料"), B(1425, 553, 1497, 637, "少"), B(1399, 660, 1500, 755, "女")));

    [Fact]
    public void Keep_TwoKanjiShout_IsTranslated() =>
        Assert.Equal([false], Keep(W, H, true, B(100, 100, 265, 310, "変態")));

    [Fact]
    public void Keep_LoneKanjiAtDialogueSize_IsTranslated() =>
        Assert.Equal([false], Keep(W, H, true, B(500, 500, 545, 545, "何")));

    [Fact]
    public void Keep_SmallPageText_IsTranslated() =>
        // 작은 그림(짧은 변 351px)에서는 4%가 14px — 40px 바닥 아래의 보통 글 두 조각
        Assert.Equal([false, false], Keep(351, 500, true, B(100, 100, 126, 126, "日"), B(100, 130, 126, 156, "本")));

    [Fact]
    public void Keep_KanaNextToTitle_IsTranslated()
    {
        // 제목 기둥 바로 아래 작가 이름(가나)은 줄 맞춤으로 끌려오지 않음
        var keep = Keep(2880, 1173, true,
            B(1368, 252, 1498, 544, "#有料"), B(1425, 553, 1497, 637, "少"), B(1399, 660, 1500, 755, "女"), B(1407, 821, 1473, 1098, "どじろー"));

        Assert.Equal([true, true, true, false], keep);
    }

    [Fact]
    public void Keep_KanaMixedLineNextToTitle_IsTranslated()
    {
        // 가나가 섞인 큰 글(외침·문장)은 제목 줄에 붙어도 번역
        var keep = Keep(2880, 1173, true,
            B(1368, 252, 1498, 544, "#有料"), B(1425, 553, 1497, 637, "少"), B(1399, 660, 1500, 755, "女"), B(1407, 821, 1473, 1098, "大人の本"));

        Assert.Equal([true, true, true, false], keep);
    }

    [Fact]
    public void Keep_LongTextInTinyBox_IsKept() =>
        // 20×25 상자에 21자 — 읽기 엔진이 지어낸 글
        Assert.Equal([true], Keep(2880, 1173, true, B(1295, 598, 1315, 623, "タクシー運転手さん一番うまい店に連れてって!")));

    [Fact]
    public void Keep_TitlesOff_OnlyMisreadKept() =>
        // 풍선 밖 글도 대사처럼 번역하는 설정이면 제목 규칙은 안 씀
        Assert.Equal([false, true], Keep(W, H, false, B(103, 631, 358, 854, "料"), B(1295, 598, 1315, 623, "タクシー運転手さん一番うまい店に連れてって!")));
}
