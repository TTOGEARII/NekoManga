using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>DrawnText — 결과 창의 번역 칸에 풍선에 그려진 줄대로 줄을 바꿔 보이고, 칸에서 고친 글을 블록의 글로 되돌림.
/// 되돌린 글이 원래와 다르면 손대지 않은 번역이 '고친 글'이 되고, 줄을 잘못 읽으면 자동 줄 나눔이 말없이 꺼짐</summary>
public class DrawnTextTests
{
    private const string Line = "응, 선생님 벌써 돌아왔어?";

    private static TextBlockInfo Block(string text, bool manual = false, bool sfx = false, bool vertical = false) =>
        new(0, 0, 100, 100, "", text, 20, vertical, "#000000", ManualLines: manual, Sfx: sfx);

    private static DrawnText Of(string text, params string[] lines) => DrawnText.Of(Block(text), lines);

    [Theory]
    [InlineData(Line, new[] { "응, 선생님", "벌써 돌아왔어?" }, "응, 선생님\n벌써 돌아왔어?")]
    [InlineData(Line, new[] { "응,", "선생님", "벌써", "돌아왔어?" }, "응,\n선생님\n벌써\n돌아왔어?")]
    [InlineData(Line, new[] { Line }, Line)]
    [InlineData("가나다라마바", new[] { "가나다", "라마바" }, "가나다\n라마바")]             // 어절 가운데서 꺾인 줄
    [InlineData(" 가  나 다 ", new[] { "가 나", "다" }, " 가  나\n다 ")]                      // 식자는 겹친 빈칸을 줄이지만 글은 그대로
    [InlineData("가 나\n다 라 마", new[] { "가 나", "다 라", "마" }, "가 나\n다 라\n마")]      // 적어 둔 줄바꿈은 그대로
    [InlineData("가\n\n나 다", new[] { "가", "", "나", "다" }, "가\n\n나\n다")]
    public void Of_BreaksTheTextWhereTheBubbleDoes_AndKeepsTheText(string text, string[] lines, string shown)
    {
        var drawn = Of(text, lines);

        Assert.Equal(shown, drawn.Shown);
        Assert.Equal(text, drawn.Text);
        Assert.False(drawn.ByHand);
    }

    [Theory]
    [InlineData((object)new string[0])]                              // 안 그린 블록 (숨김)
    [InlineData((object)new[] { "응,", "선생님" })]                      // 글이 남음
    [InlineData((object)new[] { "응, 선생님", "벌써 돌아왔어? 응" })]  // 다른 글의 줄 (다시 그리기 전)
    [InlineData((object)new[] { "웅, 산생님", "벌써 돌아왔어?" })]    // 글자 수만 같음
    [InlineData((object)new[] { "다른 글" })]
    public void Of_LinesOfAnotherText_ShowsTheTextAsItIs(string[] lines) => Assert.Equal((Line, Line), (Of(Line, lines).Shown, Of(Line, lines).Text));

    [Fact]
    public void Of_LinesSplitByHand_AndStackedSounds_AreShownAsWritten()
    {
        Assert.Equal("가 나\n다", DrawnText.Of(Block("가 나\n다", manual: true), ["가 나", "다"]).Shown);
        Assert.Equal("두근두근", DrawnText.Of(Block("두근두근", sfx: true, vertical: true), ["두", "근", "두", "근"]).Shown);
        Assert.Equal("두근\n두근", DrawnText.Of(Block("두근 두근", sfx: true), ["두근", "두근"]).Shown);
    }

    [Theory]
    [InlineData("응, 선생님\n이제 돌아왔어?", "응, 선생님 이제 돌아왔어?")]
    [InlineData("선생님\n벌써 돌아왔어?", "선생님 벌써 돌아왔어?")]
    [InlineData("응, 선생님\n벌써 돌아왔어? 일찍 왔네", "응, 선생님 벌써 돌아왔어? 일찍 왔네")]
    [InlineData("응, 선생님 \n벌써 돌아왔어?", Line)]      // 줄 끝에 친 빈칸은 원래 있던 빈칸
    [InlineData("응, 선생님\n 벌써 돌아왔어?", Line)]
    [InlineData("다른 글로 갈아 끼움", "다른 글로 갈아 끼움")]   // 전부 지우고 새로 침
    [InlineData("표에서 붙여 넣은 글\n", "표에서 붙여 넣은 글")]   // 복사한 줄에 딸려 온 줄 끝은 줄 나누기가 아님
    [InlineData("", "")]
    public void Typed_LettersOnly_StaysAutomatic(string typed, string text)
    {
        var now = Of(Line, "응, 선생님", "벌써 돌아왔어?").Typed(typed);

        Assert.Equal((typed, text, false), (now.Shown, now.Text, now.ByHand));
    }

    [Fact]
    public void Typed_LetterByLetter_KeepsTheBreaksWhereTheyBelong_AndBackAgainIsTheSameText()
    {
        var now = Of("가 나 다 라 마", "가 나", "다 라", "마");
        // 가운데 줄을 고치고, 앞줄을 고치고, 다시 원래대로
        foreach (var typed in new[] { "가 나\n다 라ㅇ\n마", "가 나\n다 라요\n마", "가하 나\n다 라요\n마" }) now = now.Typed(typed);
        Assert.Equal(("가하 나 다 라요 마", false), (now.Text, now.ByHand));

        foreach (var typed in new[] { "가 나\n다 라요\n마", "가 나\n다 라\n마" }) now = now.Typed(typed);

        Assert.Equal(("가 나 다 라 마", false), (now.Text, now.ByHand));   // 번역기의 글과 같음 = 고친 글이 아님
    }

    [Fact]
    public void Typed_NextToALineBreakThatIsInTheText_KeepsIt()
    {
        // 글에 적어 둔 줄바꿈 옆에 빈칸을 쳐도 그 줄바꿈은 남음 (자동으로 나뉜 줄의 빈칸과 다름)
        var now = Of("가 나\n다 라", "가 나", "다 라").Typed("가 나 \n다 라");

        Assert.Equal(("가 나 \n다 라", false), (now.Text, now.ByHand));
    }

    [Fact]
    public void Typed_AWordBrokenInTheMiddle_IsNotSplitInTwo()
    {
        Assert.Equal("가나다라마사", Of("가나다라마바", "가나다", "라마바").Typed("가나다\n라마사").Text);
    }

    [Theory]
    [InlineData("응,\n선생님\n벌써 돌아왔어?")]       // Enter로 한 줄 더 나눔 (빈칸 자리)
    [InlineData("응, 선생님\n\n벌써 돌아왔어?")]
    [InlineData("응, 선생님\n벌써 돌아왔어?\n")]
    [InlineData("응, 선생님벌써 돌아왔어?")]          // 줄 합치기 (Backspace)
    [InlineData("응, 선생님 벌써 돌아왔어?")]         // 줄바꿈을 골라 빈칸으로
    [InlineData("응, 선생님\n붙여 넣은\n두 줄\n벌써 돌아왔어?")]
    public void Typed_LinesChanged_AreTheUsersLinesFromThenOn(string typed)
    {
        var now = Of(Line, "응, 선생님", "벌써 돌아왔어?").Typed(typed);
        Assert.Equal((typed, typed, true), (now.Shown, now.Text, now.ByHand));

        // 그 뒤로 글자만 고쳐도 나눈 줄 그대로
        now = now.Typed(typed + "!");
        Assert.Equal((typed + "!", true), (now.Text, now.ByHand));
    }

    [Theory]
    [InlineData("가 라\n마 바", "가 라 마 바")]     // 두 줄에 걸친 글을 골라 지움
    [InlineData("가 나\n다 라", "가 나 다 라")]     // 끝줄을 통째로
    [InlineData("마 바", "마 바")]
    public void Typed_RemovingWordsAcrossLines_StaysAutomatic(string typed, string text)
    {
        var now = Of("가 나 다 라 마 바", "가 나", "다 라", "마 바").Typed(typed);

        Assert.Equal((text, false), (now.Text, now.ByHand));
    }

    [Fact]
    public void Typed_RemovingAnEmptiedLine_IsNotAJoin()
    {
        // 끝줄의 글자를 다 지운 뒤 빈 줄까지 지움 — 줄을 합친 것이 아님
        var now = Of("가 나 다", "가 나", "다").Typed("가 나\n").Typed("가 나");
        Assert.Equal(("가 나", false), (now.Text.TrimEnd(), now.ByHand));

        now = Of("가 나 다", "가", "나 다").Typed("\n나 다").Typed("나 다");
        Assert.Equal(("나 다", false), (now.Text.TrimStart(), now.ByHand));
    }

    [Fact]
    public void Typed_ALineEndThatCameAlongWithAPaste_StaysOutOfTheText()
    {
        // 칸에는 빈 끝줄이 남아 있어도 그 뒤의 고침에서 되살아나지 않음 (끝의 빈 줄까지 식자하면 글이 반 줄 위로 감)
        var now = Of(Line, "응, 선생님", "벌써 돌아왔어?").Typed("새 글\n").Typed("새로운 글\n");

        Assert.Equal(("새로운 글", false), (now.Text, now.ByHand));
    }

    [Theory]
    [InlineData("꺄아아아\n아아악", "꺄아아아아아악", "꺄아아아아아악")]     // 어절 가운데서 나눈 줄이 벌어지지 않게
    [InlineData("응,\n선생님\n벌써 돌아왔어?", Line, Line)]
    [InlineData("응,\n오빠\n벌써 돌아왔어?", Line, "응, 오빠 벌써 돌아왔어?")]
    [InlineData("가 나\n다", "", "가 나 다")]                             // 번역기의 글을 모름
    public void Joined_UndoesLinesSplitByHand(string text, string machine, string expected) => Assert.Equal(expected, DrawnText.Joined(text, machine));

    [Fact]
    public void Typed_TheSameText_ChangesNothing()
    {
        var drawn = Of(Line, "응, 선생님", "벌써 돌아왔어?");

        Assert.Same(drawn, drawn.Typed(drawn.Shown));
    }

    [Theory]
    [InlineData("가 나\n다 라", 0, "가\n나 다\n라", 0)]
    [InlineData("가 나\n다 라", 3, "가\n나 다\n라", 3)]     // '나' 뒤
    [InlineData("가 나\n다 라", 4, "가\n나 다\n라", 4)]     // 줄 머리 = '나'와 빈칸 뒤
    [InlineData("가 나\n다 라", 7, "가\n나 다\n라", 7)]
    [InlineData("가 나 ", 4, "가\n나", 3)]
    [InlineData("가 나", 99, "가", 1)]
    public void CaretIn_StaysAfterTheSameLetters(string from, int caret, string to, int expected) => Assert.Equal(expected, DrawnText.CaretIn(from, caret, to));
}
