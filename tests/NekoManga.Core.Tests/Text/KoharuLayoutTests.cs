using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 세션 — 모델 없이 볼 수 있는 것만 (실제 실행은 하네스 sfxprobe로 봄)</summary>
public class KoharuLayoutTests
{
    [Fact]
    public void IsReady_WithoutModel_IsFalse()
    {
        using var dir = new TempDir();
        using var env = new OnnxEnv(new AppSettings { RuntimeRoot = dir.Root });

        Assert.False(new KoharuLayout(env).IsReady);
    }

    [Fact]
    public void Detect_WithoutModel_Throws()
    {
        using var dir = new TempDir();
        using var env = new OnnxEnv(new AppSettings { RuntimeRoot = dir.Root, OnnxGpu = "Off" });
        using var page = new Mat(40, 30, MatType.CV_8UC3, Scalar.White);

        Assert.Throws<FileNotFoundException>(() => new KoharuLayout(env).Detect(page));
    }

    [Fact]
    public void Detect_EmptyMat_Throws()
    {
        using var dir = new TempDir();
        using var env = new OnnxEnv(new AppSettings { RuntimeRoot = dir.Root, OnnxGpu = "Off" });
        using var page = new Mat();

        Assert.Throws<ArgumentException>(() => new KoharuLayout(env).Detect(page));
    }
}
