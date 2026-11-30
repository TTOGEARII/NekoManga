using System.Runtime.CompilerServices;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>MemoryTrim의 차례 — 언제 모으고 언제 미루는가. 가짜 수거·가짜 예약으로 본다(백그라운드 스레드도, 실제 수거도 없다).
/// 실제 수거가 메모리를 돌려주는지는 <see cref="MemoryTrimCollectTests"/>.</summary>
public class MemoryTrimTests
{
    /// <summary>수거를 세고, 예약된 일을 바로 돌리거나(기본) 모아 둔다.</summary>
    private sealed class Probe
    {
        public int Collected;
        public readonly List<Action> Scheduled = [];
        public MemoryTrim Make(bool runAtOnce = true) =>
            new(() => Collected++, work => { if (runAtOnce) work(); else Scheduled.Add(work); });
    }

    [Fact]
    public void Request_WithNoWorkRunning_CollectsOnce()
    {
        var p = new Probe();
        p.Make().Request();
        Assert.Equal(1, p.Collected);
    }

    [Fact]
    public void Request_WhileWorkRuns_DoesNotCollect()
    {
        // 작업이 도는 동안 결과 창을 닫는 식의 요청 — 도는 작업의 힙을 비웠다 다시 잡게 하지 않는다
        var p = new Probe();
        var trim = p.Make();
        using var work = trim.Hold();
        trim.Request();
        trim.Request();
        Assert.Equal(0, p.Collected);
    }

    [Fact]
    public void Hold_Released_CollectsEvenWithoutRequest()
    {
        // 작업이 끝난 것이 곧 요청이다 — 호출부가 따로 부르지 않아도 된다
        var p = new Probe();
        var trim = p.Make();
        trim.Hold().Dispose();
        Assert.Equal(1, p.Collected);
    }

    [Fact]
    public void Hold_Nested_CollectsOnlyWhenTheLastIsReleased()
    {
        // 본 작업이 도는 동안 결과 창의 [지우기]가 돌았다 끝났다 — 본 작업이 끝날 때까지 기다린다
        var p = new Probe();
        var trim = p.Make();
        var job = trim.Hold();
        var redo = trim.Hold();
        redo.Dispose();
        Assert.Equal(0, p.Collected);
        job.Dispose();
        Assert.Equal(1, p.Collected);
    }

    [Fact]
    public void Hold_DisposedTwice_IsCountedOnce()
    {
        // using으로 놓은 것을 finally가 한 번 더 놓아도 다른 작업의 몫까지 빼지 않는다
        var p = new Probe();
        var trim = p.Make();
        var job = trim.Hold();
        var redo = trim.Hold();
        redo.Dispose();
        redo.Dispose();
        Assert.Equal(0, p.Collected);
        job.Dispose();
        Assert.Equal(1, p.Collected);
    }

    [Fact]
    public void Request_WhileOneIsWaitingToRun_DoesNotScheduleAnother()
    {
        var p = new Probe();
        var trim = p.Make(runAtOnce: false);
        trim.Request();
        trim.Request();
        trim.Request();
        Assert.Single(p.Scheduled);
        p.Scheduled[0]();
        Assert.Equal(1, p.Collected);
        trim.Request();   // 돌고 난 뒤의 요청은 새로 예약한다
        Assert.Equal(2, p.Scheduled.Count);
    }

    [Fact]
    public void Scheduled_ButWorkStartedBeforeItRan_WaitsForThatWork()
    {
        // 창을 닫아 예약했는데 돌기 전에 [시작]을 눌렀다 — 예약된 것은 그냥 지나가고, 그 작업이 끝날 때 모은다
        var p = new Probe();
        var trim = p.Make(runAtOnce: false);
        trim.Request();
        var job = trim.Hold();
        p.Scheduled[0]();
        Assert.Equal(0, p.Collected);
        job.Dispose();
        Assert.Equal(2, p.Scheduled.Count);
        p.Scheduled[1]();
        Assert.Equal(1, p.Collected);
    }

    [Fact]
    public void Request_DuringCollection_CollectsOnceMore()
    {
        // 모으는 사이에 창이 하나 더 닫혔다 — 그 창이 놓은 것은 도는 수거가 못 봤을 수 있다. 끝나고 한 번 더(요청이 몇 번이었든 한 번)
        // 그 한 번도 도는 수거가 끝난 뒤에 돈다 — 둘이 겹쳐 돌지 않는다(프로세스를 멈추는 수거다)
        int collected = 0, running = 0, mostAtOnce = 0;
        MemoryTrim? trim = null;
        trim = new MemoryTrim(() =>
        {
            mostAtOnce = Math.Max(mostAtOnce, ++running);
            if (++collected == 1) { trim!.Request(); trim.Request(); }
            running--;
        }, work => work());
        trim.Request();
        Assert.Equal(2, collected);
        Assert.Equal(1, mostAtOnce);
    }

    [Fact]
    public async Task RequestsPouringInWhileItCollects_NeverRunTwoCollectionsAtOnce()
    {
        // 수거가 도는 사이의 요청은 '끝나면 한 번 더'로만 남아야 한다. 전에는 한 바퀴를 끝내고 다음 바퀴를 시작하는 사이에 잠금을 놓았다 잡아,
        // 그 틈에 온 요청이 수거를 하나 더 예약했다 — 공격적 수거(프로세스를 멈춘다) 둘이 같이 돌았다(검토 2026-11-29). 진짜 스레드로 몰아쳐 본다
        int running = 0, overlapped = 0, collected = 0;
        var trim = new MemoryTrim(() =>
        {
            if (Interlocked.Increment(ref running) > 1) Interlocked.Exchange(ref overlapped, 1);
            Interlocked.Increment(ref collected);
            Thread.SpinWait(2000);
            Interlocked.Decrement(ref running);
        }, work => new Thread(() => work()) { IsBackground = true }.Start());
        // 제 스레드로 몰아친다 — 스레드풀에 맡기면 다른 시험이 풀을 다 쓰는 동안 수거가 늦게 떠서(전체 시험을 돌릴 때 여덟 번에 두 번) '겨뤘다'는 조건을 못 채웠다.
        // 시간으로 끊지 않고 수거가 넉넉히 돌 때까지 몬다(한도 20초)
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var callers = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            while (Volatile.Read(ref collected) < 200 && !stop.IsCancellationRequested) trim.Request();
        }) { IsBackground = true }).ToList();
        callers.ForEach(c => c.Start());
        await Task.Run(() => callers.ForEach(c => c.Join()));
        SpinWait.SpinUntil(() => Volatile.Read(ref running) == 0, 5000);

        Assert.True(collected >= 200, $"수거가 거의 돌지 않았다({collected}) — 시험이 겨루지 못했다");
        Assert.Equal(0, overlapped);
    }

    [Fact]
    public void Collect_Throwing_DoesNotEscape_AndLaterRequestsStillCollect()
    {
        // 수거가 실패해도(메모리가 바닥난 순간 등) 작업의 끝을 오류로 만들지 않고, 다음 요청을 막지도 않는다
        int calls = 0;
        var trim = new MemoryTrim(() => { if (++calls == 1) throw new InvalidOperationException("boom"); }, work => work());
        trim.Request();
        trim.Hold().Dispose();
        Assert.Equal(2, calls);
    }
}

/// <summary>실제 수거 — 죽은 큰 배열을 지우고, 잡아 둔 힙까지 운영체제에 돌려주는지.
/// 프로세스 전체를 멈추는 수거라 다른 시험과 겹치지 않게 Env 묶음에서 돈다(잰 값에 다른 시험의 할당이 섞이지도 않는다).</summary>
[Collection(EnvCollection.Name)]
public class MemoryTrimCollectTests
{
    private const long Mb = 1L << 20;

    /// <summary>큰 배열 256MB를 살려 둔 채로 잰 (살아 있는 양, 잡아 둔 양) — 돌아가면 배열들은 죽은 것이 된다.
    /// 배열 하나는 4MB다: 작업이 실제로 쓰는 크기(그림 버퍼·무늬 메우기의 표)처럼 큰 객체 힙의 보통 구역(32MB)에 여럿이 든다.
    /// 구역 하나보다 큰 배열은 제 구역을 따로 받고 죽으면 바로 놓여서, 보통의 수거와 공격적 수거를 가르지 못한다.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (long Live, long Committed) MeasureWithBigArraysAlive()
    {
        var keep = new List<byte[]>();
        for (int i = 0; i < 64; i++)
        {
            var a = new byte[4 * Mb];
            Array.Fill(a, (byte)1);   // 채워야 실제로 잡힌다
            keep.Add(a);
        }
        GC.Collect();   // GetGCMemoryInfo는 마지막 수거 때의 값이다 — 이 배열들이 든 채로 한 번 돌려 둔다
        var measured = (GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes);
        GC.KeepAlive(keep);
        return measured;
    }

    [Fact]
    public void CollectNow_GivesBackDeadLargeArrays()
    {
        var before = MeasureWithBigArraysAlive();

        MemoryTrim.CollectNow();

        long live = GC.GetTotalMemory(false), committed = GC.GetGCMemoryInfo().TotalCommittedBytes;
        Assert.True(before.Live - live > 200 * Mb, $"살아 있는 양 {before.Live / Mb}MB → {live / Mb}MB");
        // 보통의 강제 수거는 죽은 배열은 지워도 잡아 둔 힙은 놓지 않는다(실측: 실제 40쪽 작업 뒤 683MB → 671MB) — 잡아 둔 양까지 줄어야 앱의 메모리가 줄어든다
        Assert.True(before.Committed - committed > 128 * Mb, $"잡아 둔 양 {before.Committed / Mb}MB → {committed / Mb}MB");
    }
}
