using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests;

/// <summary>JobSummary — 작업이 끝난 뒤 메인 창에 보이는 요약: 몇 장이 됐고, 안 된 장은 왜 안 됐는지.
/// 전에는 상태 줄 하나에 다 붙어 앞 몇 글자만 보였음. 수가 틀리거나 까닭이 빠지면 안 된 장을 됐다고 믿게 됨</summary>
public class JobSummaryTests
{
    private static JobPage Good(string name) => new(@"C:\m\" + name, true, null, null, false);
    private static JobPage Broken(string name, string why) => new(@"C:\m\" + name, false, why, null, false);
    private static JobPage Warned(string name, string about) => new(@"C:\m\" + name, true, null, about, false);
    private static JobPage Untranslated(string name, string why) => new(@"C:\m\" + name, true, null, why, true);
    private static JobPage Left(string name) => new(@"C:\m\" + name, false, null, null, false);

    [Fact]
    public void Pages_AllDone_IsOneGoodLine()
    {
        var notes = JobSummary.Pages([Good("1.png"), Good("2.png")]);

        Assert.Equal([new JobNote(JobNoteKind.Good, "완료 2장")], notes);
    }

    [Fact]
    public void Pages_CountsEveryPageOnce()
    {
        // 번역이 실패해 검열 제거만 저장한 장은 완료가 아님, 멈춰서 못 한 장은 남은 장
        var notes = JobSummary.Pages([Good("1.png"), Broken("2.png", "못 읽음"), Untranslated("3.png", "서버가 막힘"), Left("4.png"), Left("5.png"), Warned("6.png", "확인할 줄 2개")]);

        Assert.Equal((JobNoteKind.Look, "완료 2장 · 번역 실패 1장 (검열 제거만 저장) · 실패 1장 · 남은 장 2장"), (notes[0].Kind, notes[0].Text));
    }

    [Fact]
    public void Pages_OnlyStopped_IsNotAWarning()
    {
        // 사용자가 멈춘 것은 볼 것이 아니라 알림
        Assert.Equal([new JobNote(JobNoteKind.Info, "완료 1장 · 남은 장 1장")], JobSummary.Pages([Good("1.png"), Left("2.png")]));
    }

    [Fact]
    public void Pages_SaysWhy_FailuresFirst_AndLeadsToThePage()
    {
        var notes = JobSummary.Pages([Warned("1.png", "확인할 줄 2개"), Broken("2.png", "못 읽음")]);

        Assert.Equal(
        [
            new JobNote(JobNoteKind.Look, "2.png 실패 — 못 읽음", JobNoteGo.Page, @"C:\m\2.png"),
            new JobNote(JobNoteKind.Look, "1.png — 확인할 줄 2개", JobNoteGo.Page, @"C:\m\1.png"),
        ], notes.Skip(1));
    }

    [Fact]
    public void Pages_TheSameReason_IsOneLine()
    {
        // 번역 서버가 막히면 모든 장이 같은 까닭으로 끝남
        var pages = Enumerable.Range(1, 40).Select(n => Broken($"{n}.png", "서버가 막힘")).ToList();

        var notes = JobSummary.Pages(pages);

        Assert.Equal(2, notes.Count);
        Assert.Equal("1.png 외 39장 실패 — 서버가 막힘", notes[1].Text);
    }

    [Fact]
    public void Pages_ManyReasons_AreCut_AndTheRestIsCounted()
    {
        var pages = Enumerable.Range(1, 9).Select(n => Broken($"{n}.png", $"까닭 {n}")).Append(Broken("10.png", "까닭 9")).ToList();

        var notes = JobSummary.Pages(pages);

        Assert.Equal(1 + JobSummary.MostReasons + 1, notes.Count);
        Assert.Equal("6.png 실패 — 까닭 6", notes[JobSummary.MostReasons].Text);
        Assert.Equal(new JobNote(JobNoteKind.Look, "그 밖에 4장도 봐 줘냥 — 목록의 상태 칸에 까닭이 있다냥"), notes[^1]);
    }

    [Theory]
    [InlineData("첫 줄\n둘째 줄", "첫 줄 둘째 줄")]
    [InlineData("  빈칸  ", "빈칸")]
    public void Pages_ReasonsAreOneLine(string why, string shown) =>
        Assert.EndsWith("— " + shown, JobSummary.Pages([Broken("1.png", why)])[1].Text);

    [Fact]
    public void Pages_Nothing_IsEmpty() => Assert.Empty(JobSummary.Pages([]));

    [Fact]
    public void Worth_OnlyWhenThereIsMoreThanTheCount()
    {
        // 별일 없이 끝난 작업은 상태 줄로 충분함
        Assert.False(JobSummary.Worth([new(JobNoteKind.Good, "완료 2장")]));
        Assert.True(JobSummary.Worth([new(JobNoteKind.Info, "완료 1장 · 남은 장 1장")]));
        Assert.True(JobSummary.Worth([new(JobNoteKind.Good, "완료 2장"), new(JobNoteKind.Good, "대사 번역: ChatGPT 2쪽")]));
        Assert.True(JobSummary.Worth([new(JobNoteKind.Good, "3줄을 고쳤다", JobNoteGo.Reviewed)]));   // 갈 곳이 있으면 한 줄이어도 보임
        Assert.False(JobSummary.Worth([]));
    }
}
