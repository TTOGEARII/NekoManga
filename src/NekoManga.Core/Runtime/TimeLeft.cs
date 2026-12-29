namespace NekoManga.Core.Runtime;

/// <summary>오래 도는 일의 남은 시간 어림 (지금까지의 평균 빠르기)</summary>
public static class TimeLeft
{
    /// <summary>이만큼 하기 전에는 어림하지 않음 (모델을 읽는 처음 몇 분에 속지 않게)</summary>
    internal const double LeastDone = 2;
    internal static readonly TimeSpan LeastTime = TimeSpan.FromSeconds(45);

    /// <summary>입력: 한 만큼·전체(쪽 수), 걸린 시간 / 반환: 남은 시간, 아직 모르거나 다 했으면 null</summary>
    public static TimeSpan? Of(double done, double total, TimeSpan elapsed) =>
        done < LeastDone || elapsed < LeastTime || total - done <= 0 ? null : elapsed * ((total - done) / done);

    /// <summary>입력: 남은 시간 / 반환: 화면에 보일 글 — 어림이라 길수록 성기게 끊음</summary>
    public static string Text(TimeSpan left)
    {
        double minutes = left.TotalMinutes;
        if (minutes < 1) return Loc.T("1분 안쪽 남음");
        double step = minutes >= 60 ? 10 : minutes >= 10 ? 5 : 1;
        int rounded = (int)(Math.Round(minutes / step, MidpointRounding.AwayFromZero) * step);
        return rounded < 60 ? Loc.F($"{rounded}분쯤 남음")
            : rounded % 60 == 0 ? Loc.F($"{rounded / 60}시간쯤 남음") : Loc.F($"{rounded / 60}시간 {rounded % 60}분쯤 남음");
    }
}
