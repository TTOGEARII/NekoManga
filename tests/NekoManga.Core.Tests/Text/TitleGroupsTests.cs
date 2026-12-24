using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>쪽의 제목 묶음 찾기 (TitleGroups.Find) — 로고·부제·판 표시·작가 표기를 한 묶음으로, 제목 쪽인지 판정</summary>
public class TitleGroupsTests
{
    private static (DetectedBlock Box, string Text) B(int x1, int y1, int x2, int y2, string text, bool hand = false) =>
        (new DetectedBlock(x1, y1, x2, y2, 0.9f, true, hand), text);

    private static PageTitles Find(int w, int h, (DetectedBlock Box, string Text)[] read,
        (DetectedBlock Box, string Text)[]? rejected = null, Func<DetectedBlock, bool>? inBubble = null, Rect[]? ink = null) =>
        TitleGroups.Find(read, rejected ?? [], w, h, inBubble ?? (_ => false), ink == null ? null : () => ink);

    /// <summary>1443×2047 쪽의 세로 로고 — 글자 감지가 세 글자까지만 상자를 냄 (넷째 글자·부제 판은 마스크에만 있음), 아래에 판 표시</summary>
    private static readonly (DetectedBlock Box, string Text)[] CutLogo =
        [B(97, 163, 277, 335, "有"), B(105, 439, 277, 605, "料"), B(111, 707, 277, 865, "少"), B(164, 1185, 209, 1407, "【完全版】")];
    private static readonly Rect Fourth = new(71, 975, 222, 153), Plate = new(45, 395, 56, 534);

    /// <summary>1400×2000 쪽 위쪽의 한자 로고 (아주 큰 글자 — 씨앗)</summary>
    private static readonly (DetectedBlock Box, string Text) Logo = B(400, 200, 1000, 350, "有料少女");

    [Fact]
    public void Find_CoverLogoWithCredit_OneGroup()
    {
        // 중국어판 표지: 위 부제 + 로고 두 조각 + 판 표시 + 원문 언어가 아니라 빠진 작가 표기, 멀리 대사 하나
        var titles = Find(1400, 2000,
            [B(200, 100, 800, 140, "~付了錢就能讓我〇〇的女孩子~"), B(200, 160, 650, 310, "#有料"), B(680, 160, 980, 310, "少女"),
             B(700, 340, 950, 390, "[完全版]"), B(100, 1700, 200, 1900, "大好き")],
            [B(500, 470, 950, 500, "presented by どじろー")],
            b => b.Y1 >= 1500);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0, 1, 2, 3], g.Members);
        Assert.Equal([0], g.Extras);
        Assert.True(g.TitlePage);
        Assert.Equal(new Rect(200, 100, 780, 400), g.Box);
        Assert.Equal("~付了錢就能讓我〇〇的女孩子~ #有料 少女 [完全版] presented by どじろー", g.Text);
        Assert.Equal(new TitlePart(new Rect(500, 470, 450, 30), "presented by どじろー"), g.Parts[^1]);
    }

    [Fact]
    public void Find_UnboxedInkByTheTitle_JoinsTheGroup()
    {
        // 상자 없는 글자 덩어리는 묶음에 붙고, 넓어진 상자에 판 표시 블록이 이어 붙음 — 먼 덩어리는 안 붙음
        var far = new Rect(900, 1500, 200, 200);
        var titles = Find(1443, 2047, CutLogo, ink: [far, Fourth, Plate]);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0, 1, 2, 3], g.Members);
        Assert.Equal([Plate, Fourth], g.Ink);
        Assert.Equal(new Rect(45, 163, 248, 1244), g.Box);
        Assert.True(g.TitlePage);
        // 조각은 블록(읽는 차례) 뒤에 덩어리(글 없음)
        Assert.Equal(["有", "料", "少", "【完全版】", "", ""], g.Parts.Select(p => p.Text));
        Assert.Equal([Plate, Fourth], g.Parts.Skip(4).Select(p => p.Box));
        Assert.Equal("有 料 少 【完全版】", g.Text);
    }

    [Fact]
    public void Find_InkBetweenTwoGroups_TheMergedGroupKeepsIt()
    {
        // 아래 큰 글자 묶음에만 닿는 덩어리가 그 묶음을 넓혀 위 묶음과 닿으면 합침 — 뒤 묶음이 가진 덩어리도 합친 묶음에 남음
        var between = new Rect(100, 620, 200, 200);
        (DetectedBlock Box, string Text)[] read = [B(100, 100, 250, 250, "有"), B(100, 270, 250, 420, "料"), B(100, 1000, 360, 1260, "少"), B(100, 1280, 360, 1540, "女")];
        Assert.Equal(2, Find(1443, 2047, read).Groups.Count);

        var g = Assert.Single(Find(1443, 2047, read, ink: [between]).Groups);

        Assert.Equal([0, 1, 2, 3], g.Members);
        Assert.Equal([between], g.Ink);
    }

    [Fact]
    public void Find_WithoutInk_TheCutLogoStaysCut()
    {
        // 덩어리를 안 주면 전과 같음 — 판 표시는 틈이 넓어 안 붙음
        var g = Assert.Single(Find(1443, 2047, CutLogo).Groups);

        Assert.Equal([0, 1, 2], g.Members);
        Assert.Null(g.Ink);
        Assert.Equal(new Rect(97, 163, 180, 702), g.Box);
    }

    [Fact]
    public void Find_InkBeyondTheBlocksReach_DoesNotChain()
    {
        // 덩어리는 블록으로 된 묶음 상자에서 잰 틈으로만 붙음 — 붙은 덩어리를 타고 더 먼 덩어리로 번지지 않음
        var next = new Rect(71, 1200, 222, 150);
        var g = Assert.Single(Find(1443, 2047, CutLogo[..3], ink: [Fourth, next]).Groups);

        Assert.Equal([Fourth], g.Ink);
    }

    [Fact]
    public void Find_Ink_IsNotAskedAboutBubbles()
    {
        // 덩어리는 풍선 판정을 안 함 — 그림 위의 제목 글자를 풍선 안으로 보는 일이 잦음
        var asked = new List<DetectedBlock>();
        var g = Assert.Single(Find(1443, 2047, CutLogo[..3], inBubble: b => { asked.Add(b); return b.Y1 >= 900; }, ink: [Fourth]).Groups);

        Assert.Equal([Fourth], g.Ink);
        Assert.DoesNotContain(asked, b => b.Y1 == Fourth.Y);
    }

    [Fact]
    public void Find_InkPastHalfThePage_DoesNotJoin()
    {
        // 붙이면 묶음 상자가 쪽의 절반을 넘는 덩어리는 안 붙음
        var g = Assert.Single(Find(1443, 2047, CutLogo[..3], ink: [new Rect(280, 200, 1100, 1700)]).Groups);

        Assert.Null(g.Ink);
    }

    [Fact]
    public void Find_NotATitlePage_DoesNotTakeInk()
    {
        // 덩어리는 제목 쪽의 묶음에만 — 제목 쪽 판정은 붙이기 전의 블록으로 하고 (묶음 밖 글 다섯), 아닌 쪽은 마스크를 훑지도 않음
        var read = CutLogo.Concat(Enumerable.Range(0, 4).Select(k => B(700 + k % 2 * 300, 300 + k / 2 * 600, 760 + k % 2 * 300, 540 + k / 2 * 600, "不要過來"))).ToArray();
        var titles = TitleGroups.Find(read, [], 1443, 2047, b => b.X1 >= 600, () => throw new InvalidOperationException("asked"));

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0, 1, 2], g.Members);
        Assert.Null(g.Ink);
        Assert.False(g.TitlePage);
    }

    [Fact]
    public void Find_NoGroups_DoesNotLookForInk()
    {
        // 묶음이 없는 쪽은 덩어리를 찾지 않음 (마스크를 안 훑음)
        var titles = TitleGroups.Find([B(100, 1700, 200, 1900, "大好き")], [], 1400, 2000, _ => false, () => throw new InvalidOperationException("asked"));

        Assert.Empty(titles.Groups);
    }

    [Fact]
    public void Find_NormalPage_NotTitlePage()
    {
        // 아주 큰 한자 기둥 + 풍선 대사 8개 — 묶음은 남되 제목 쪽은 아님
        var read = new List<(DetectedBlock Box, string Text)> { B(109, 1225, 364, 2789, "#料少女女") };
        for (int k = 0; k < 8; k++)
            read.Add(B(900 + k % 4 * 300, 200 + k / 4 * 600, 950 + k % 4 * 300, 400 + k / 4 * 600, "なにこれ"));

        var titles = Find(1973, 2880, [.. read], inBubble: b => b.X1 >= 800);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0], g.Members);
        Assert.False(g.TitlePage);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void Find_TitlePage_AtMostFourOtherBlocks(int others, bool titlePage)
    {
        var read = new List<(DetectedBlock Box, string Text)> { Logo };
        for (int k = 0; k < others; k++) read.Add(B(100 + 200 * k, 1500, 160 + 200 * k, 1740, "だめだよ"));

        var titles = Find(1400, 2000, [.. read], inBubble: b => b.Y1 >= 1300);

        Assert.Equal(titlePage, Assert.Single(titles.Groups).TitlePage);
    }

    [Fact]
    public void Find_TitlePage_IgnoresMisreadBlocks()
    {
        // 읽기 엔진이 지어낸 글(작은 상자에 긴 글)은 묶음 밖 글로 안 셈
        var read = new List<(DetectedBlock Box, string Text)> { Logo };
        for (int k = 0; k < 5; k++) read.Add(B(100 + 60 * k, 1500, 120 + 60 * k, 1525, "タクシー運転手さん一番うまい店に連れてって!"));

        Assert.True(Assert.Single(Find(1400, 2000, [.. read]).Groups).TitlePage);
    }

    [Theory]
    [InlineData("有料", 300, 160, true)]
    [InlineData("有", 160, 160, false)]
    [InlineData("啊!", 160, 300, false)]
    public void Find_TitlePage_NeedsTwoKanjiInSeed(string text, int boxW, int boxH, bool titlePage)
    {
        // 제목 쪽은 씨앗 조각의 한자가 둘 이상 — 혼자인 아주 큰 한 글자(외침)는 묶음만 남음
        var titles = Find(1443, 2047, [B(500, 500, 500 + boxW, 500 + boxH, text)]);

        Assert.Equal(titlePage, Assert.Single(titles.Groups).TitlePage);
    }

    [Fact]
    public void Find_LoneGiantKanjiShout_NotTitlePage()
    {
        // 실제 쪽(1443×2047)의 큰 한 글자 외침 + 작은 그림 속 글 하나 — 외침 묶음은 그림 속 글 후보로 남고 제목 쪽은 아님
        var titles = Find(1443, 2047, [B(139, 591, 217, 770, "嘩啦!"), B(423, 880, 617, 1225, "啊!")]);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([1], g.Members);
        Assert.False(g.TitlePage);
    }

    [Fact]
    public void Find_TitlePage_CountsSeedKanjiOnly()
    {
        // 외침 곁에 붙은 작은 글의 한자는 안 셈 (씨앗 조각만)
        var titles = Find(1443, 2047, [B(423, 880, 617, 1225, "啊!"), B(650, 900, 750, 950, "好痛")]);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0, 1], g.Members);
        Assert.False(g.TitlePage);
    }

    [Fact]
    public void Find_TitlePage_SumsKanjiOfSeedPieces()
    {
        // 한 글자씩 잡힌 로고 조각 둘 (한 줄) — 합쳐 한자 둘이라 제목 쪽
        var titles = Find(1443, 2047, [B(400, 200, 560, 360, "有"), B(400, 380, 560, 540, "料")]);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0, 1], g.Members);
        Assert.True(g.TitlePage);
    }

    [Fact]
    public void Find_TitlePage_SharedByEveryGroupOnPage()
    {
        // 제목 쪽 판정은 쪽 단위 — 진짜 제목 곁의 혼자인 큰 한 글자 묶음도 같은 값 (제목과 같이 자동으로 감)
        var titles = Find(1443, 2047, [B(400, 200, 700, 360, "有料"), B(500, 1500, 660, 1660, "啊")]);

        Assert.Equal(2, titles.Groups.Count);
        Assert.Equal([0], titles.Groups[0].Members);
        Assert.Equal([1], titles.Groups[1].Members);
        Assert.All(titles.Groups, g => Assert.True(g.TitlePage));
    }

    [Fact]
    public void Find_JapaneseKanaLogo_OnSparsePage()
    {
        // 가나 로고는 제목 쪽에서만 씨앗 — 영어 부제·작가 이름은 빠진 블록
        var titles = Find(1400, 2000,
            [B(150, 200, 1250, 425, "ろーちゃんといっしょ!"), B(200, 1400, 260, 1640, "えっ"), B(1000, 1500, 1060, 1800, "まってよ")],
            [B(700, 440, 1180, 480, "With RO-Chan!"), B(1100, 520, 1220, 550, "呂500")],
            b => b.Y1 >= 1300);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0], g.Members);
        Assert.Equal([0, 1], g.Extras);
        Assert.True(g.TitlePage);
        Assert.Equal("ろーちゃんといっしょ! With RO-Chan! 呂500", g.Text);
    }

    [Fact]
    public void Find_KanaShoutOnBusyPage_NotSeed()
    {
        // 큰 가나 외침이라도 대사가 많은 쪽이면 씨앗이 아님
        var read = new List<(DetectedBlock Box, string Text)> { B(100, 300, 260, 1100, "やめてえぇ") };
        for (int k = 0; k < 6; k++)
            read.Add(B(600 + k % 3 * 250, 300 + k / 3 * 700, 660 + k % 3 * 250, 540 + k / 3 * 700, "だめだよ"));

        var titles = Find(1400, 2000, [.. read], inBubble: b => b.X1 >= 500);

        Assert.Empty(titles.Groups);
    }

    [Theory]
    [InlineData("ドドン", 170, false, true)]
    [InlineData("ドン", 170, false, false)]
    [InlineData("ドドン", 170, true, false)]
    [InlineData("ドドン", 130, false, false)]
    [InlineData("ABC", 170, false, false)]
    public void Find_KanaSeed_ThreeCharsBigNotHand(string text, int glyph, bool hand, bool seed)
    {
        // 가나 씨앗 = 가나가 든 글·글자 셋 이상·짧은 변 10% 이상·손글씨 획 아님
        var titles = Find(1400, 2000, [B(300, 300, 300 + glyph * text.Length, 300 + glyph, text, hand)]);

        Assert.Equal(seed, titles.Groups.Count == 1);
    }

    [Theory]
    [InlineData("ザクッ")]
    [InlineData("ふたりぐらし")]
    [InlineData("恋するオトメ")]
    public void Find_BigKanaLeftInATranslatedEdition_NotSeed(string text)
    {
        // 번역판에 원문으로 남은 큰 가나 글(빠진 블록)은 한산한 쪽에서도 씨앗이 아님 — 효과음과 제목을 못 가름 (그림 속 글 후보로 남음)
        var big = B(300, 300, 300 + 170 * text.Length, 470, text);
        var titles = Find(1400, 2000, [B(900, 1500, 960, 1740, "不要")], [big], b => b.Y1 >= 1400);

        Assert.Empty(titles.Groups);
        // 같은 블록이 읽은 블록이면 씨앗 (크기·글자 수·자리는 씨앗 조건을 채움)
        Assert.Single(Find(1400, 2000, [B(900, 1500, 960, 1740, "不要"), big], inBubble: b => b.Y1 >= 1400).Groups);
    }

    [Fact]
    public void Find_KanaSeed_OnlyWithoutKanjiGroup()
    {
        // 한자 씨앗 묶음이 있으면 멀리 있는 큰 가나는 씨앗으로 안 봄
        var titles = Find(1400, 2000, [Logo, B(100, 1200, 280, 1920, "ドドドド")]);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0], g.Members);
    }

    [Fact]
    public void Find_InBubbleSeed_Ignored()
    {
        // 씨앗 크기라도 풍선 안이면 외침 — 한자 기둥도 가나 외침도
        var titles = Find(1973, 2880, [B(109, 1225, 364, 2789, "#料少女女"), B(1400, 300, 1600, 1500, "やめてえぇ")], inBubble: _ => true);

        Assert.Empty(titles.Groups);
    }

    [Fact]
    public void Find_LoneBigKanji_NoGroup() =>
        // 혼자인 큰 두 글자는 씨앗이 아님 (KeepAsDrawn과 같음)
        Assert.Empty(Find(1973, 2880, [B(100, 100, 265, 310, "変態")]).Groups);

    [Fact]
    public void Find_GroupStopsAtHalfPage()
    {
        // 한 줄씩 이어 붙다가 합친 상자가 쪽 넓이의 절반을 넘게 되는 블록부터는 안 붙음
        var read = new List<(DetectedBlock Box, string Text)> { B(100, 100, 220, 220, "題") };
        for (int k = 0; k < 7; k++) read.Add(B(100, 260 + 100 * k, 900, 320 + 100 * k, "あいうえおかきく"));

        var g = Assert.Single(Find(1000, 1000, [.. read]).Groups);

        Assert.Equal([0, 1, 2, 3, 4, 5], g.Members);
        Assert.True((long)g.Box.Width * g.Box.Height <= 500_000);
    }

    [Fact]
    public void Find_CreditJoinsFarther()
    {
        // 로고에서 글자 크기보다 멀어도 작가 표기는 두 배까지 붙고, 같은 거리의 다른 글은 안 붙음
        var titles = Find(1400, 2000, [Logo, B(600, 570, 780, 600, "作画 どじろー"), B(90, 250, 180, 280, "夏の日")]);

        Assert.Equal([0, 1], Assert.Single(titles.Groups).Members);
    }

    [Fact]
    public void Find_DiagonalBlock_JoinsByLargerAxisGap()
    {
        // 틈 = 가로·세로로 떨어진 거리 중 큰 쪽 (비스듬히 120·120 떨어진 글은 로고 글자 크기 150 안)
        var titles = Find(1400, 2000, [Logo, B(1120, 470, 1300, 500, "どじろー")]);

        Assert.Equal([0, 1], Assert.Single(titles.Groups).Members);
    }

    [Fact]
    public void Find_JudgesBubbles_OnlyNearbyAndOnce()
    {
        // 풍선 판정(그림 분석)은 줄마다 씨앗 하나를 찾을 때까지와 묶음에 닿는 글만, 블록마다 한 번
        // 로고 둘째 조각은 줄이 이미 씨앗을 얻어 안 보고, 풍선 안 큰 한자는 씨앗 볼 때 한 번만, 먼 대사는 안 봄
        var read = new (DetectedBlock Box, string Text)[]
        {
            B(400, 200, 700, 350, "有料"), B(720, 200, 1020, 350, "少女"), B(1000, 400, 1400, 800, "何"),
            B(100, 1500, 160, 1740, "だめだよ"), B(400, 1500, 460, 1740, "だめだよ"), B(700, 1500, 760, 1740, "だめだよ"),
        };
        var calls = new int[read.Length];

        var titles = Find(1400, 2000, read, inBubble: b =>
        {
            int k = Array.FindIndex(read, x => ReferenceEquals(x.Box, b));
            calls[k]++;
            return k == 2;
        });

        Assert.Equal([0, 1], Assert.Single(titles.Groups).Members);
        Assert.Equal([1, 0, 1, 0, 0, 0], calls);
    }

    [Fact]
    public void Find_InBubbleBlock_DoesNotJoin()
    {
        var titles = Find(1400, 2000, [Logo, B(500, 400, 900, 440, "やさしい世界")], inBubble: b => b.Y1 == 400);

        Assert.Equal([0], Assert.Single(titles.Groups).Members);
    }

    [Fact]
    public void Find_MisreadBlock_DoesNotJoin()
    {
        // 작은 상자에 글이 너무 많은 블록 (읽기 엔진이 지어낸 글)
        var titles = Find(1400, 2000, [Logo, B(500, 400, 520, 425, "タクシー運転手さん一番うまい店に連れてって!")]);

        Assert.Equal([0], Assert.Single(titles.Groups).Members);
    }

    [Fact]
    public void Find_BlankRejected_DoesNotJoin()
    {
        var titles = Find(1400, 2000, [Logo], [B(500, 400, 900, 440, "  ")]);

        Assert.Empty(Assert.Single(titles.Groups).Extras);
    }

    [Fact]
    public void Find_SeedLinesNearby_OneGroup()
    {
        // 크기가 2.5배 넘게 달라 한 줄이 아닌 두 씨앗 줄도 둘 중 큰 글자만큼 가까우면 한 묶음 (로고를 반으로 안 보냄)
        var titles = Find(1400, 2000, [B(320, 450, 378, 508, "少"), B(400, 450, 458, 508, "女"), B(300, 200, 600, 350, "有料")]);

        Assert.Equal([0, 1, 2], Assert.Single(titles.Groups).Members);
    }

    [Fact]
    public void Find_SeedGroups_DoNotMergePastHalfPage()
    {
        // 가까워도 합친 상자가 쪽 넓이의 절반을 넘으면 묶음 둘로 둠
        var titles = Find(1000, 1000, [B(50, 50, 350, 650, "有料"), B(600, 700, 710, 920, "少女")]);

        Assert.Equal(2, titles.Groups.Count);
        Assert.Equal([0, 1], titles.Groups.Select(g => g.Id));
        Assert.Equal([0], titles.Groups[0].Members);
        Assert.Equal([1], titles.Groups[1].Members);
    }

    [Fact]
    public void Find_CoverColumn_TextInReadingOrder()
    {
        // 실제 표지(2880×1173)의 세로 제목 기둥 — 옆 기둥(全版)은 오른쪽부터, 아래 작가 이름도 붙음
        var titles = Find(2880, 1173,
            [B(1368, 252, 1498, 544, "#有料"), B(1425, 553, 1497, 637, "少"), B(1292, 640, 1343, 741, "全版"), B(1399, 660, 1500, 755, "女"), B(1407, 821, 1473, 1098, "どじろー")]);

        var g = Assert.Single(titles.Groups);
        Assert.Equal([0, 1, 2, 3, 4], g.Members);
        Assert.Equal("#有料 少 女 全版 どじろー", g.Text);
    }

    [Fact]
    public void Find_TitleRow_TextLeftToRight()
    {
        // 실제 화 제목 쪽(1973×2880)의 가로 제목 줄 — 가로쓰기는 왼쪽부터
        var titles = Find(1973, 2880,
            [B(300, 2530, 530, 2752, "有"), B(618, 2527, 843, 2752, "料斗"), B(1022, 2532, 1156, 2695, "少", hand: true), B(1257, 2527, 1476, 2749, "女")]);

        Assert.Equal("有 料斗 少 女", Assert.Single(titles.Groups).Text);
    }

    [Fact]
    public void Find_KanjiSeedLines_HoldEveryTitleKeepAsDrawnKeeps()
    {
        // 한자 씨앗 줄은 KeepAsDrawn의 제목 줄과 같음 — 제목 규칙이 그대로 둔 조각은 다 어느 묶음에 듦
        var r = new Random(1219);
        const string pool = "有料少女全版何日本題ろーちゃんドキ#";
        for (int c = 0; c < 2000; c++)
        {
            int w = r.Next(400, 3000), h = r.Next(400, 3000), n = r.Next(1, 10), shortSide = Math.Min(w, h);
            var blocks = new (DetectedBlock Box, string Text)[n];
            for (int i = 0; i < n; i++)
            {
                string text = new string(Enumerable.Range(0, r.Next(1, 4)).Select(_ => pool[r.Next(pool.Length)]).ToArray());
                int g = (int)(shortSide * (0.01 + r.NextDouble() * 0.15)), x = r.Next(w), y = r.Next(h);
                bool across = r.Next(2) == 0;
                blocks[i] = B(x, y, x + g * (across ? text.Length : 1), y + g * (across ? 1 : text.Length), text);
            }
            var bubble = Enumerable.Range(0, n).Select(_ => r.NextDouble() < 0.3).ToArray();
            var keep = EmbeddedTranslator.KeepAsDrawn(blocks, w, h, true, k => bubble[k]);

            var titles = Find(w, h, blocks, inBubble: b => bubble[Array.FindIndex(blocks, x => ReferenceEquals(x.Box, b))]);

            for (int i = 0; i < n; i++)
                if (keep[i] && TitleGroups.GlyphPx(blocks[i].Box, blocks[i].Text) >= 12)
                    Assert.Contains(titles.Groups, t => t.Members.Contains(i));
        }
    }
}
