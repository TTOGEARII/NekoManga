using System.Reflection;
using Microsoft.ML.OnnxRuntime;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 세션 — 다른 내장 모델처럼 GPU 설정을 따르는 융합 끈 세션 (장치 오류면 Guard가 CPU로 내림, Carrot과 같음 — 사용자 결정).
/// CPU 스레드는 Carrot처럼 min(8, 논리 코어), 실행 중 멈추면 모델을 내리지 않고 취소로</summary>
public class KoharuLayoutSessionTests
{

    [Fact]
    public void CpuThreads_KoharuIsMin8Cores_OthersDefault()
    {
        int expected = Math.Max(1, Math.Min(8, Environment.ProcessorCount));
        Assert.Equal(expected, OnnxEnv.CpuThreadsFor(KoharuLayout.ModelFile));
        Assert.Equal(expected, OnnxEnv.CpuThreadsFor(OnnxEnv.Unfused(KoharuLayout.ModelFile)));
        Assert.Equal(0, OnnxEnv.CpuThreadsFor("ctd.onnx"));
        Assert.Equal(0, OnnxEnv.CpuThreadsFor(OnnxEnv.Unfused("lama_manga.onnx")));
    }

    /// <summary>ORT 실행 오류 (생성자가 internal이라 리플렉션으로)</summary>
    private static OnnxRuntimeException OrtError()
    {
        var ctor = typeof(OnnxRuntimeException).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
            .First(c => c.GetParameters().Length == 2 && c.GetParameters()[1].ParameterType == typeof(string));
        var code = ctor.GetParameters()[0].ParameterType;
        return (OnnxRuntimeException)ctor.Invoke([Enum.ToObject(code, 1), "Exiting due to terminate flag being set to true."]);
    }

    [Fact]
    public void RunOrStop_StoppedRunError_BecomesCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ex = Assert.Throws<OperationCanceledException>(() => KoharuLayout.RunOrStop<int>(() => throw OrtError(), cts.Token));
        Assert.Equal(cts.Token, ex.CancellationToken);
    }

    [Fact]
    public void RunOrStop_ErrorWithoutStop_StaysOnnxError()
    {
        // 멈추지 않았는데 난 오류는 그대로 — Guard가 보고 CPU로 내려야 함
        Assert.Throws<OnnxRuntimeException>(() => KoharuLayout.RunOrStop<int>(() => throw OrtError(), CancellationToken.None));
    }

    [Fact]
    public void RunOrStop_NoError_ReturnsTheResult()
    {
        Assert.Equal(7, KoharuLayout.RunOrStop(() => 7, CancellationToken.None));
    }

    private static List<KoharuDetection> Found(int n) => [.. Enumerable.Range(0, n).Select(i => new KoharuDetection { LabelId = 1, Box = [i, i, i + 1, i + 1], Score = 0.9 })];

    [Fact]
    public void FindOrRetry_GpuFindingNothing_DemotesAndRunsOnCpu()
    {
        // 이 PC의 DirectML은 예외 없이 감지 0개를 냄 — 그대로 두면 빈 기록이 굳어 그 쪽을 다시 안 찾음
        var results = new Queue<List<KoharuDetection>>([Found(0), Found(3)]);
        bool gpu = true;
        int demoted = 0;

        var (found, onGpu) = KoharuLayout.FindOrRetry(results.Dequeue, () => gpu, () => { demoted++; gpu = false; });

        Assert.Equal(3, found.Count);
        Assert.False(onGpu);
        Assert.Equal(1, demoted);
        Assert.Empty(results);
    }

    [Fact]
    public void FindOrRetry_GpuFindingSomething_IsKept()
    {
        int runs = 0, demoted = 0;

        var (found, onGpu) = KoharuLayout.FindOrRetry(() => { runs++; return Found(2); }, () => true, () => demoted++);

        Assert.Equal((2, true, 1, 0), (found.Count, onGpu, runs, demoted));
    }

    [Fact]
    public void FindOrRetry_CpuFindingNothing_IsAnEmptyPage()
    {
        // CPU가 못 찾은 것은 정말 빈 쪽 — 다시 안 돎
        int runs = 0, demoted = 0;

        var (found, onGpu) = KoharuLayout.FindOrRetry(() => { runs++; return Found(0); }, () => false, () => demoted++);

        Assert.Equal((0, false, 1, 0), (found.Count, onGpu, runs, demoted));
    }
}

/// <summary>Koharu 세션의 GPU 설정 따르기와 진단 스위치: NEKO_KOHARU_CPU=1이면 CPU 전용 세션 (그래픽카드 실행이 화면을 멈추는 PC에서 확인할 때) — 환경변수를 바꾸니 Env 묶음</summary>
[Collection(EnvCollection.Name)]
public class KoharuLayoutCpuSwitchTests
{
    [Fact]
    public void Session_IsTheUnfusedSessionThatFollowsTheGpuSetting()
    {
        var before = Environment.GetEnvironmentVariable("NEKO_KOHARU_CPU");
        try
        {
            Environment.SetEnvironmentVariable("NEKO_KOHARU_CPU", null);
            Assert.Equal((OnnxEnv.Unfused(KoharuLayout.ModelFile), false), KoharuLayout.Session);
        }
        finally { Environment.SetEnvironmentVariable("NEKO_KOHARU_CPU", before); }
    }

    [Fact]
    public void Session_WithTheCpuSwitch_IsCpuOnly()
    {
        var before = Environment.GetEnvironmentVariable("NEKO_KOHARU_CPU");
        try
        {
            Environment.SetEnvironmentVariable("NEKO_KOHARU_CPU", "1");
            Assert.Equal((OnnxEnv.Unfused(KoharuLayout.ModelFile), true), KoharuLayout.Session);
        }
        finally { Environment.SetEnvironmentVariable("NEKO_KOHARU_CPU", before); }
    }
}
