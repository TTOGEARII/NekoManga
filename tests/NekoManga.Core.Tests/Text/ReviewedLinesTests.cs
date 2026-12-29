using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>화 전체 검수가 고친 줄을 화째로 모아 보고 되돌리기(ReviewedLines) — 결과 창에서 쪽마다 풍선을 찾아다니지 않게</summary>
public class ReviewedLinesTests
{
    private static AppSettings Settings() => new() { LetterFontFamily = "Arial", TranslateSource = "ja", TranslateTarget = "ko" };

    private static TextBlockInfo B(int y, string src, string tr) => new(100, y, 260, y + 160, src, tr, 20, false, "#000000", Machine: tr);

    /// <summary>검수가 고친 줄 (전의 글 before → 지금 글 after)</summary>
    private static TextBlockInfo Fixed(int y, string src, string before, string after, string priorReview = "") =>
        B(y, src, after) with { Review = ReviewMark.Revised, Prior = before, PriorReview = priorReview };

    private static string MakePage(TempDir t, string name, AppSettings s, params TextBlockInfo[] blocks)
    {
        var outPath = t.At(name + ".png");
        var basePath = LetterSidecar.BasePathFor(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(basePath)!);
        using (var white = new Mat(800, 600, MatType.CV_8UC3, Scalar.All(255))) ImgIo.Write(basePath, white);
        new LetterSidecar(t.At(name + "-src.png"), 600, 800, basePath, [.. blocks], Target: "ko").SaveAndRender(outPath, s);
        return outPath;
    }

    private static TextBlockInfo Block(string outPath, int i) => LetterSidecar.Load(outPath)!.Blocks[i];

    [Fact]
    public void Of_ListsTheFixedLinesOfEveryPage_InPageOrder()
    {
        using var t = new TempDir();
        var s = Settings();
        var one = MakePage(t, "p1", s, B(100, "行こう", "가자"), Fixed(400, "田中くん", "타나카 군", "다나카 군"));
        var two = MakePage(t, "p2", s, Fixed(100, "ねえ", "저기", "있잖아"));
        var edited = MakePage(t, "p3", s, Fixed(100, "はい", "네", "응") with { Translation = "그래" });   // 그 뒤에 내가 또 고친 줄 — 내 글이라 안 보임

        var lines = ReviewedLines.Of([one, edited, t.At("없는 장.png"), two, one]);

        Assert.Equal([(one, 1), (two, 0)], lines.Select(l => (l.OutPath, l.Index)));
        Assert.Equal(("田中くん", "타나카 군", "다나카 군"), (lines[0].Source, lines[0].Before, lines[0].After));
    }

    [Theory]
    [InlineData("")]
    [InlineData(ReviewMark.Filled)]   // 전에 '확인할 줄'이던 것은 그 표시까지 돌아옴
    public void Put_GoesBackAndForth_AndLettersThePageAgain(string priorReview)
    {
        using var t = new TempDir();
        var s = Settings();
        var page = MakePage(t, "p1", s, B(100, "行こう", "가자"), Fixed(400, "田中くん", "타나카 군", "다나카 군", priorReview));
        var line = Assert.Single(ReviewedLines.Of([page]));
        var was = LetterSidecar.Load(page)!.Blocks;
        var drawn = File.ReadAllBytes(page);

        Assert.Equal(1, ReviewedLines.Put([line], restore: true, s));

        Assert.Equal(("타나카 군", priorReview), (Block(page, 1).Translation, priorReview.Length > 0 ? Block(page, 1).Review : ""));
        Assert.NotEqual(drawn, File.ReadAllBytes(page));
        Assert.Equal(0, ReviewedLines.Put([line], restore: true, s));   // 이미 되돌린 줄

        Assert.Equal(1, ReviewedLines.Put([line], restore: false, s));

        Assert.Equal(was, LetterSidecar.Load(page)!.Blocks);           // 표시·전의 글까지 처음 그대로
        Assert.Equal(drawn, File.ReadAllBytes(page));
    }

    [Fact]
    public void Put_KeepsWhatChangedSince_ExceptTheText()
    {
        // 목록을 띄운 뒤 결과 창에서 자리를 옮긴 풍선: 글만 바뀌고 자리는 그대로
        using var t = new TempDir();
        var s = Settings();
        var page = MakePage(t, "p1", s, Fixed(100, "ねえ", "저기", "있잖아"));
        var line = Assert.Single(ReviewedLines.Of([page]));
        var sc = LetterSidecar.Load(page)!;
        (sc with { Blocks = [sc.Blocks[0] with { X1 = 40, ManualRect = true }] }).SaveAndRender(page, s);

        ReviewedLines.Put([line], restore: true, s);
        Assert.Equal(("저기", 40, true), (Block(page, 0).Translation, Block(page, 0).X1, Block(page, 0).ManualRect));
        ReviewedLines.Put([line], restore: false, s);
        Assert.Equal(("있잖아", 40, true), (Block(page, 0).Translation, Block(page, 0).X1, Block(page, 0).ManualRect));
    }

    [Fact]
    public void Put_ALineTheUserChangedInTheMeantime_IsLeftAlone()
    {
        using var t = new TempDir();
        var s = Settings();
        var page = MakePage(t, "p1", s, Fixed(100, "ねえ", "저기", "있잖아"), Fixed(400, "はい", "네", "응"));
        var lines = ReviewedLines.Of([page]);
        var sc = LetterSidecar.Load(page)!;
        (sc with { Blocks = [sc.Blocks[0] with { Translation = "내 글" }, sc.Blocks[1]] }).SaveAndRender(page, s);

        Assert.Equal(1, ReviewedLines.Put(lines, restore: true, s));   // 한 장의 두 줄을 한 번에 — 고친 줄은 빼고

        Assert.Equal(["내 글", "네"], LetterSidecar.Load(page)!.Blocks.Select(b => b.Translation));
    }

    [Fact]
    public void Put_AnotherLineIsAtThatNumberNow_IsLeftAlone_ThoughItReadsTheSame()
    {
        // 그사이 다시 돌려 번호가 밀린 장: 글이 우연히 같아도 다른 풍선임
        using var t = new TempDir();
        var s = Settings();
        var page = MakePage(t, "p1", s, Fixed(100, "ねえ", "저기", "있잖아"));
        var lines = ReviewedLines.Of([page]);
        MakePage(t, "p1", s, B(100, "あのさ", "있잖아"), Fixed(400, "ねえ", "저기", "있잖아"));

        Assert.Equal(0, ReviewedLines.Put(lines, restore: true, s));

        Assert.Equal(["있잖아", "있잖아"], LetterSidecar.Load(page)!.Blocks.Select(b => b.Translation));
        Assert.False(lines[0].IsRestoredIn(LetterSidecar.Load(page)!));
    }

    [Fact]
    public void Put_ThePageIsGone_SaysSo()
    {
        using var t = new TempDir();
        var s = Settings();
        var page = MakePage(t, "p1", s, Fixed(100, "ねえ", "저기", "있잖아"));
        var lines = ReviewedLines.Of([page]);
        File.Delete(LetterSidecar.JsonPathFor(page));

        Assert.ThrowsAny<IOException>(() => ReviewedLines.Put(lines, restore: true, s));
    }

    [Fact]
    public void StateOf_ReadsWhichTextIsThereNow()
    {
        using var t = new TempDir();
        var s = Settings();
        var page = MakePage(t, "p1", s, Fixed(100, "ねえ", "저기", "있잖아"));
        var line = Assert.Single(ReviewedLines.Of([page]));

        Assert.False(line.IsRestoredIn(LetterSidecar.Load(page)!));
        ReviewedLines.Put([line], restore: true, s);
        Assert.True(line.IsRestoredIn(LetterSidecar.Load(page)!));
    }
}
