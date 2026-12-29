using NekoManga.Core.Runtime;

namespace NekoManga.Core.Library;

/// <summary>번역 줄의 남은 시간 — 진행 보고를 받아 쪽 수로 셈함</summary>
/// <param name="books">줄에 든 작품들 (아직 차례가 안 온 작품은 그림 수로 봄, 시작하면 돌 쪽 수로 바뀜)</param>
/// <param name="now">시험용 시계</param>
public sealed class QueueClock(IEnumerable<QueueBook> books, Func<DateTime>? now = null)
{
    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    private readonly Dictionary<string, double> _ahead = books.ToDictionary(b => b.Book.Path, b => (double)b.Book.Pages.Count(p => ImgIo.IsImageFile(p.Name)), StringComparer.OrdinalIgnoreCase);
    private DateTime? _started;
    private double _finished;

    /// <summary>입력: 진행 보고 / 반환: 줄이 끝날 때까지 남은 시간, 아직 모르면 null</summary>
    public TimeSpan? Seen(QueueProgress p)
    {
        _started ??= _now();
        double running = 0;
        if (p.Result != null)
        {
            // 건너뛴 작품은 돌 쪽이 0이라 한 만큼에도 안 들어감
            if (_ahead.Remove(p.BookPath)) _finished += p.PagesTotal;
        }
        else
        {
            _ahead[p.BookPath] = p.PagesTotal;
            running = p.PagesTotal * Math.Clamp(p.Percent, 0, 100) / 100;
        }
        return TimeLeft.Of(_finished + running, _finished + _ahead.Values.Sum(), _now() - _started.Value);
    }
}
