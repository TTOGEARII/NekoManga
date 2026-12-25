using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>줄 나눔의 한국어 규칙(LineBreaks.Between): 줄 끝 어절과 다음 줄 첫 어절 사이를 가르면 얼마나 나쁜지.</summary>
public class LineBreaksBondTests
{
    [Theory]
    // 부정 부사 + 말
    [InlineData("안", "돼", "Very")]
    [InlineData("못", "하겠어", "Very")]
    // 관형사 + 말
    [InlineData("이", "모양이…", "Strong")]
    [InlineData("그런", "말은", "Strong")]
    [InlineData("무슨", "소리야?", "Strong")]
    [InlineData("한", "번에", "Strong")]
    [InlineData("같은", "사람", "Strong")]
    [InlineData("다른", "방법", "Strong")]
    // 때를 가리키는 말 + 주·달·번
    [InlineData("이번", "달", "Strong")]
    [InlineData("다음", "주에", "Strong")]
    [InlineData("이번", "돈이", "None")]
    // 숫자 + 단위, 날짜
    [InlineData("100", "엔", "Strong")]
    [InlineData("３", "명", "Strong")]
    [InlineData("10월", "6일", "Strong")]
    // 꾸미는 말(-ㄴ·-ㄹ) + 의존명사
    [InlineData("할", "수", "Strong")]
    [InlineData("하는", "것도", "Strong")]
    [InlineData("빠졌을", "때", "Strong")]
    [InlineData("입은", "채로", "Strong")]
    [InlineData("줄", "테니까", "Strong")]
    [InlineData("하는", "거야?", "Strong")]
    [InlineData("좋은", "수업", "None")]
    [InlineData("예쁜", "거짓말", "None")]
    [InlineData("나는", "간다", "None")]
    [InlineData("오늘은", "바로", "None")]
    // -기 + 위해·전에 / 좋다·싫다
    [InlineData("읽기", "위해서야", "Strong")]
    [InlineData("하기", "전에", "Strong")]
    [InlineData("먹기", "좋아", "Mild")]
    [InlineData("저기", "좋은", "None")]
    [InlineData("얘기", "좋아해", "None")]
    // 본용언 + 보조용언
    [InlineData("하고", "싶어", "Strong")]
    [InlineData("먹고", "있어", "Strong")]
    [InlineData("하게", "됐어", "Mild")]
    [InlineData("해야", "돼", "Strong")]
    [InlineData("가야", "해", "Strong")]
    [InlineData("철수야", "해봐", "None")]
    [InlineData("하지", "마", "Strong")]
    [InlineData("가지", "않아", "Strong")]
    [InlineData("하지", "말고", "Strong")]
    [InlineData("하지", "마세요", "Strong")]
    [InlineData("아버지", "마음", "None")]
    [InlineData("기다려", "줘", "Strong")]
    [InlineData("해", "봐", "Strong")]
    [InlineData("찾아", "봤어", "Strong")]
    [InlineData("앉아", "있어", "Strong")]
    [InlineData("끝났다", "본론은", "None")]
    [InlineData("좋아", "내가", "None")]
    [InlineData("얼마나", "보고", "None")]
    // 의존명사 + 있다·없다·같다, ~ 같은
    [InlineData("것", "같아", "Mild")]
    [InlineData("수", "없어", "Mild")]
    [InlineData("원숭이", "같네", "Mild")]
    [InlineData("너", "같은", "Mild")]
    // ~ 안에·위로, 이름 + 선배·씨
    [InlineData("우리", "안에", "Mild")]
    [InlineData("책상", "위로", "Mild")]
    [InlineData("나", "안", "None")]
    [InlineData("하루카", "선배는", "Mild")]
    [InlineData("김", "씨가", "Mild")]
    // 뒷말에 붙는 한 글자 어절, ~의, ~에 대한
    [InlineData("난", "괜찮아", "Mild")]
    [InlineData("더", "해줘", "Mild")]
    [InlineData("달", "돈이", "None")]
    [InlineData("선배의", "말", "Mild")]
    [InlineData("만화에", "대한", "Mild")]
    [InlineData("너를", "위해", "Mild")]
    // 되풀이한 말
    [InlineData("저기", "저기", "Mild")]
    [InlineData("앗", "앗", "Mild")]
    // 이음 끝 뒤는 쉬는 자리
    [InlineData("했으니까", "이제", "Clause")]
    [InlineData("입고", "맨날", "Clause")]
    [InlineData("가면", "되잖아", "Clause")]
    [InlineData("먹고", "나서", "Clause")]
    // 문장부호 뒤는 쉬는 자리 (다른 규칙보다 먼저)
    [InlineData("그래,", "알았어", "Pause")]
    [InlineData("뭐야…", "그런", "Pause")]
    [InlineData("좋아♡", "정말", "Pause")]
    [InlineData("안!", "돼", "Pause")]
    [InlineData("…", "뭐야", "Pause")]
    // 한글이 없는 짝
    [InlineData("HELLO", "WORLD", "None")]
    [InlineData("OK,", "GO", "Pause")]
    [InlineData("100", "km", "None")]
    [InlineData("go", "go", "None")]
    // 한 글자 어절은 두 글자부터 보는 규칙에 안 걸림
    [InlineData("고", "있어", "None")]
    [InlineData("야", "해", "None")]
    [InlineData("지", "마", "None")]
    [InlineData("의", "말", "None")]
    [InlineData("「", "말", "None")]
    public void Between_Pair_GivesTheBond(string left, string right, string expected) =>
        Assert.Equal(expected, LineBreaks.Between(left, right).ToString());

    [Theory]
    [InlineData("", "말")]
    [InlineData("말", "")]
    [InlineData("", "")]
    public void Between_EmptyWord_IsNone(string left, string right) =>
        Assert.Equal(LineBreaks.Bond.None, LineBreaks.Between(left, right));

    [Fact]
    public void Between_QuotedWords_AreJudgedWithoutTheQuotes()
    {
        // 따옴표·괄호는 떼고 봄
        Assert.Equal(LineBreaks.Bond.Very, LineBreaks.Between("「안", "돼」"));
        Assert.Equal(LineBreaks.Bond.Strong, LineBreaks.Between("'할", "수'"));
    }
}
