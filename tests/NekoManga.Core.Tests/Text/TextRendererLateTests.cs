using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.TextTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>늦게 넣은 블록(TextBlockInfo.Late: 풍선 밖 목소리·다시 감지해 찾은 글)의 식자. 기존 블록의 자리·크기 계산에는 끼지 않음
/// (끼면 이웃 여유·넓히기 벽·쪽 공통 크기·쪽 다수 굵기가 움직여 손 안 댄 풍선이 달라짐)</summary>
public class TextRendererLateTests
{
    private static AppSettings Arial() => new() { LetterFontFamily = "Arial" };

    private static TextBlockInfo Block(int x1, int y1, int x2, int y2, string text, int late = 0) =>
        new(x1, y1, x2, y2, "あ", text, 20, false, "#000000", Late: late);

    [Fact]
    public void PlanLayout_LateBlock_DoesNotMoveOrResizeTheOthers()
    {
        // 흰 쪽 위 글 둘, 그 하나 바로 옆에 블록이 하나 더 옴: 보통 블록이면 이웃 여유(줄 폭 넘침)와 넓히기 벽이 달라짐
        using var page = SolidPage(1000, 1400, 255);
        var a = Block(100, 300, 400, 380, "가나다라 마바사아 자차카타");
        var b = Block(100, 700, 400, 780, "가나다라 마바사");
        var extra = Block(420, 300, 520, 380, "하하");

        var alone = TextRenderer.PlanLayout(page, [a, b], 1, 1, Arial());
        var withNormal = TextRenderer.PlanLayout(page, [a, b, extra], 1, 1, Arial());
        var withLate = TextRenderer.PlanLayout(page, [a, b, extra with { Late = 2 }], 1, 1, Arial());

        Assert.NotEqual(alone[0], withNormal[0]);   // 보통 블록이면 a가 달라지는 배치여야 이 시험이 뜻이 있음
        Assert.Equal(alone[0], withLate[0]);
        Assert.Equal(alone[1], withLate[1]);
        Assert.True(withLate[2].Size > 0, $"{withLate[2]}");   // 늦은 블록도 제 자리를 받음
    }

    [Fact]
    public void PlanLayout_LateBlockInTheMiddleOfTheList_OthersKeepTheirLayout()
    {
        // 늦은 블록 뒤에 손으로 넣은 글이 붙으면 늦은 블록이 목록 가운데에 옴: 앞뒤의 기존 블록은 늦은 블록이 없을 때와 같음
        using var page = SolidPage(1000, 1400, 255);
        var a = Block(100, 300, 400, 380, "가나다라 마바사아 자차카타");
        var b = Block(100, 700, 400, 780, "가나다라 마바사");
        var late = Block(420, 300, 520, 380, "하하", late: 2);

        var alone = TextRenderer.PlanLayout(page, [a, b], 1, 1, Arial());
        var mixed = TextRenderer.PlanLayout(page, [a, late, b], 1, 1, Arial());

        Assert.Equal(alone[0], mixed[0]);
        Assert.Equal(alone[1], mixed[2]);
        Assert.True(mixed[1].Size > 0, $"{mixed[1]}");
    }

    [Fact]
    public void PlanLayout_LateBlock_StaysOutOfTheOthersTextArea()
    {
        // 넓은 풍선 하나에 기존 블록(왼쪽)과 늦은 블록(가운데): 기존 블록의 글 자리는 제 상자보다 넓게 잡힘
        // 늦은 블록이 상자만 벽으로 보면 풍선을 왼쪽으로 재다가 그 글 자리를 덮음 → 글 자리도 벽
        using var page = SolidPage(1400, 1400, 255);
        DrawBubble(page, 675, 700, 575, 120);
        var a = Block(150, 660, 350, 740, "가나다라 마바사아 자차카타");
        var late = Block(700, 660, 900, 740, "하하", late: 2);

        var plan = TextRenderer.PlanLayout(page, [a, late], 1, 1, Arial());
        Assert.True(plan[0].Rect.Right > 360, $"{plan[0].Rect}");   // 기존 블록의 글 자리가 상자(350)를 넘어야 이 시험이 뜻이 있음

        Assert.True(plan[1].Size > 0, $"{plan[1]}");
        var both = System.Drawing.RectangleF.Intersect(plan[0].Rect, plan[1].Rect);
        Assert.True(both.Width <= 0 || both.Height <= 0, $"{plan[0].Rect} {plan[1].Rect}");
    }

    [Fact]
    public void PlanLayout_OnlyLateBlocks_ArePlannedLikeOrdinaryOnes()
    {
        using var page = SolidPage(1000, 1400, 255);
        var a = Block(100, 300, 400, 380, "가나다라 마바사아");

        var normal = TextRenderer.PlanLayout(page, [a], 1, 1, Arial());
        var late = TextRenderer.PlanLayout(page, [a with { Late = 2 }], 1, 1, Arial());

        Assert.Equal(normal[0], late[0]);
    }

    [Fact]
    public void CommonSize_IgnoresLateBlocks()
    {
        // 작은 블록 셋이 끼면 중앙값이 그 크기로 내려감: 늦은 블록은 쪽 공통 크기에 끼지 않음
        using var page = SolidPage(600, 1457, 255);
        var bubble = new TextBlockInfo(100, 600, 500, 900, "", "HHHH HHHH", 20, false, "#000000", ManualRect: true);
        var small1 = new TextBlockInfo(20, 20, 36, 36, "", "H", 20, false, "#000000", ManualRect: true, Late: 2);
        var small2 = small1 with { Y1 = 80, Y2 = 96 };
        var small3 = small1 with { Y1 = 140, Y2 = 156 };

        var alone = TextRenderer.CommonSize(page, [bubble], 1, 1, Arial());
        var withLate = TextRenderer.CommonSize(page, [bubble, small1, small2, small3], 1, 1, Arial());
        var withNormal = TextRenderer.CommonSize(page, [bubble, small1 with { Late = 0 }, small2 with { Late = 0 }, small3 with { Late = 0 }], 1, 1, Arial());

        Assert.True(withNormal < alone - 1, $"{withNormal} {alone}");   // 보통 블록이면 중앙값이 내려감
        Assert.Equal(alone, withLate, 0.01);
    }

    [Fact]
    public void PlanLayout_LateBlock_UsesThePageSizeOfTheOthers()
    {
        // 늦은 블록의 글자 크기는 기존 블록들의 쪽 공통 크기를 따름 (늦은 블록까지 넣어 다시 구하면 넓은 늦은 블록이 크기를 끌어올림)
        using var page = SolidPage(600, 1457, 255);
        var small = new TextBlockInfo(20, 20, 140, 50, "", "HHHH HHHH", 20, false, "#000000", ManualRect: true);
        var wide = new TextBlockInfo(100, 600, 500, 900, "", "HH", 20, false, "#000000", ManualRect: true, Late: 2);

        var common = TextRenderer.CommonSize(page, [small], 1, 1, Arial());
        var plan = TextRenderer.PlanLayout(page, [small, wide], 1, 1, Arial());

        Assert.True(common < 20, $"{common}");
        Assert.Equal(common, plan[1].Size, 0.01);
    }

    [Fact]
    public void WithSourceStyle_PageMajorityWeight_IgnoresLateBlocks()
    {
        // 굵기가 불분명한 블록은 쪽의 다수를 따름: 기존 블록의 다수는 '보통', 늦은 블록 셋이 굵어도 안 뒤집힘
        var s = new AppSettings { LetterFontFamily = "Arial", LetterAutoWeight = true };
        double between = (TextRenderer.RegularMax + TextRenderer.BoldMin) / 2;
        var unclear = new TextBlockInfo(0, 0, 100, 100, "あ", "가", 20, false, "#000000", SrcEm: 40, SrcThick: between);
        var thin = unclear with { SrcThick = TextRenderer.RegularMax - 0.01 };
        var bold = unclear with { SrcThick = TextRenderer.BoldMin + 0.01 };

        var withNormal = TextRenderer.WithSourceStyle([unclear, thin, bold, bold, bold], s);
        var withLate = TextRenderer.WithSourceStyle([unclear, thin, bold with { Late = 2 }, bold with { Late = 2 }, bold with { Late = 2 }], s);

        Assert.Equal(1, withNormal[0].BoldOverride);   // 보통 블록 셋이 굵으면 다수가 굵게
        Assert.Equal(0, withLate[0].BoldOverride);     // 늦은 블록은 다수에 안 낌
        Assert.Equal(1, withLate[2].BoldOverride);     // 늦은 블록 자신의 굵기는 제 값대로
    }

    [Fact]
    public void Late_SurvivesTheSidecarJson_AndOldJsonReadsAsZero()
    {
        var b = Block(1, 2, 3, 4, "가", late: 3);
        var json = System.Text.Json.JsonSerializer.Serialize(new[] { b });
        Assert.Equal(3, System.Text.Json.JsonSerializer.Deserialize<TextBlockInfo[]>(json)![0].Late);
        // 옛 식자 정보에는 칸이 없음
        var old = json.Replace(",\"Late\":3", "");
        Assert.DoesNotContain("Late", old);
        Assert.Equal(0, System.Text.Json.JsonSerializer.Deserialize<TextBlockInfo[]>(old)![0].Late);
    }
}
