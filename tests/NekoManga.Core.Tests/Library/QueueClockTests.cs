using NekoManga.Core.Engine;
using NekoManga.Core.Library;
using NekoManga.Core.Runtime;
using static NekoManga.Core.Tests.LibraryTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>남은 시간 어림(TimeLeft)과 번역 줄의 셈(QueueClock) — 시계는 가짜</summary>
public class QueueClockTests
{
    [Theory]
    [InlineData(1.9, 40, 600, null)]     // 두 쪽도 안 했으면 모름
    [InlineData(10, 40, 44, null)]       // 시작한 지 얼마 안 됨
    [InlineData(40, 40, 600, null)]      // 다 함
    [InlineData(10, 40, 600, 1800.0)]    // 쪽마다 1분 → 서른 쪽 = 30분
    [InlineData(2, 5, 60, 90.0)]
    public void Of_IsTheAveragePaceSoFar(double done, double total, double seconds, double? left) =>
        Assert.Equal(left, TimeLeft.Of(done, total, TimeSpan.FromSeconds(seconds))?.TotalSeconds);

    [Theory]
    [InlineData(20, "1분 안쪽 남음")]
    [InlineData(60, "1분쯤 남음")]
    [InlineData(9 * 60 + 40, "10분쯤 남음")]
    [InlineData(23 * 60, "25분쯤 남음")]
    [InlineData(58 * 60, "1시간쯤 남음")]
    [InlineData(64 * 60, "1시간쯤 남음")]
    [InlineData(80 * 60, "1시간 20분쯤 남음")]
    [InlineData(3 * 3600 + 34 * 60, "3시간 30분쯤 남음")]
    public void Text_GetsCoarserTheLongerItIs(double seconds, string text) => Assert.Equal(text, TimeLeft.Text(TimeSpan.FromSeconds(seconds)));

    private static QueueProgress Step(QueueBook book, int pages, double percent) => new(0, 2, book.Book.Path, BookRunState.Running, 0, pages, "", percent);

    private static QueueProgress End(QueueBook book, int pages, BookRunState state = BookRunState.Done) =>
        new(0, 2, book.Book.Path, state, pages, pages, "", 100, new BookRunResult(state, pages, [], 0, 0, []));

    [Fact]
    public void Seen_CountsThePagesOfEveryBook()
    {
        using var t = new TempDir();
        QueueBook Book(string name, int pages)
        {
            var dir = MakeBook(t.At("작가", name), pages);
            return new QueueBook(Scan(t.At("작가")).Books.BookAt(dir), BookLanguage.Japanese);
        }
        var (a, b, c) = (Book("a", 10), Book("b", 20), Book("c", 6));
        var clock = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var queue = new QueueClock([a, b, c], () => clock);

        Assert.Null(queue.Seen(Step(a, 10, 0)));
        clock += TimeSpan.FromMinutes(5);
        Assert.Equal(31, queue.Seen(Step(a, 10, 50))!.Value.TotalMinutes, 3);      // 5쪽에 5분 → 남은 31쪽
        clock += TimeSpan.FromMinutes(5);
        Assert.Equal(26, queue.Seen(End(a, 10))!.Value.TotalMinutes, 3);
        // 둘째 작품은 전에 하다 만 것이라 4쪽만 돎 → 남은 것은 4 + 6
        Assert.Equal(10, queue.Seen(Step(b, 4, 0))!.Value.TotalMinutes, 3);
        clock += TimeSpan.FromMinutes(4);
        Assert.Equal(6, queue.Seen(End(b, 4))!.Value.TotalMinutes, 3);
        // 건너뛴 작품은 남은 것에서만 빠짐
        Assert.Null(queue.Seen(End(c, 0, BookRunState.Skipped)));
    }
}
