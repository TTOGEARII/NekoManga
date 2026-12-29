using NekoManga.Core.Gallery;

namespace NekoManga.Core.Tests;

/// <summary>쪽 그림의 주소 짓기 — 사이트가 자주 바꾸는 규칙 글을 실행하지 않고 읽어 풂 (손으로 지은 규칙).
/// 규칙을 못 풀었는데 넘어가면 모든 쪽이 404가 되거나 다른 그림을 받음</summary>
public class ImageRulesTests
{
    // 해시의 끝 세 글자 1ab → 끝 글자 b + 앞 두 글자 1a = 0xb1a = 2842
    private static readonly string Listed = new string('0', 61) + "1ab";
    private static readonly string Other = new string('0', 61) + "0cd";   // 0xd0c = 3340

    private static string Rules(string cases = "case 17:\ncase 2842:\no = 1; break;\n", string head = "var o = 0;", string tail = "b: '1700000000/'") =>
        "'use strict';\ngg = { m: function(g) {\n" + head + "\nswitch (g) {\n" + cases + "}\nreturn o;\n},\n" +
        "s: function(h) { var m = /(..)(.)$/.exec(h); return parseInt(m[2]+m[1], 16).toString(10); },\n" + tail + "\n};";

    [Fact]
    public void Urls_FollowTheHashAndTheList()
    {
        var rules = ImageRules.Parse(Rules(), "img.example");

        Assert.Equal("https://w2.img.example/1700000000/2842/" + Listed + ".webp", rules.PageUrl(Listed));
        Assert.Equal("https://w1.img.example/1700000000/3340/" + Other + ".webp", rules.PageUrl(Other));
        Assert.Equal("https://btn.img.example/webpbigtn/b/1a/" + Listed + ".webp", rules.CoverUrl(Listed));
        Assert.Equal("https://atn.img.example/webpbigtn/d/0c/" + Other + ".webp", rules.CoverUrl(Other));
    }

    [Fact]
    public void Urls_TheDefaultMayBeTheOtherOne()
    {
        // 목록에 든 번호가 0이고 나머지가 1인 날도 있음
        var rules = ImageRules.Parse(Rules("case 2842:\no = 0; break;\n", "var o = 1;"), "img.example");

        Assert.StartsWith("https://w1.", rules.PageUrl(Listed));
        Assert.StartsWith("https://w2.", rules.PageUrl(Other));
    }

    [Fact]
    public void Urls_EachGroupOfCasesHasItsOwnValue()
    {
        var rules = ImageRules.Parse(Rules("case 5:\no = 1; break;\ncase 2842:\ncase 6:\no = 2; break;\ncase 3340:\no = 1; break;\n"), "img.example");

        Assert.StartsWith("https://w3.", rules.PageUrl(Listed));
        Assert.StartsWith("https://ctn.", rules.CoverUrl(Listed));
        Assert.StartsWith("https://w2.", rules.PageUrl(Other));
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html></html>")]
    [InlineData("")]
    public void Parse_SomethingElse_IsAFormatProblem(string text) =>
        Assert.Equal(GalleryProblem.Format, Assert.Throws<GalleryException>(() => ImageRules.Parse(text, "img.example")).Problem);

    [Fact]
    public void Parse_AMissingPart_IsAFormatProblem()
    {
        void Fails(string text) => Assert.Equal(GalleryProblem.Format, Assert.Throws<GalleryException>(() => ImageRules.Parse(text, "img.example")).Problem);
        Fails(Rules(tail: "c: 'x/'"));                                  // 길의 앞머리가 없음
        Fails(Rules(tail: "b: 'https://elsewhere.example/'"));          // 길이 아니라 다른 주소
        Fails(Rules(cases: ""));                                        // 번호 목록이 없음
        Fails(Rules(head: ""));                                         // 기본값이 없음
        Fails(Rules(cases: "case 5:\n"));                               // 번호의 값이 없음
        Fails(Rules(cases: "case 5:\no = 1; break;\ncase 2842:\nreturn 1;\n"));   // 뒤 묶음만 값의 꼴이 바뀜 (그 번호들만 틀린 주소가 됨)
        Fails(Rules(cases: "case 5:\no = 90; break;\n"));               // 하위 이름으로 못 쓰는 값
    }
}
