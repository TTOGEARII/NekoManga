using System.Security.Cryptography;
using NekoManga.Core.Engine;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>ReadingModels — 언어 읽기에 드는 모델이 있는지 보고, NekoOrganize가 받아 둔 같은 파일을 해시가 맞을 때만 복사해 씀. 작은 가짜 파일만 씀(진짜 모델·내려받기 없음)</summary>
public class ReadingModelsTests
{
    private static Component Part(string file, byte[]? content) => new("t-" + file, file, ComponentKind.File, "http://x/" + file, "models/" + file, "models/" + file,
        content?.Length ?? 3, Sha256: content == null ? null : Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant());

    private static string Write(string dir, string file, byte[] content)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, file);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void Missing_EmptyRuntime_ListsTheDetectorAndTheFourHayaiFiles()
    {
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("runtime") };

        Assert.Equal(["model-ctd", "model-hayai-prefill", "model-hayai-decode", "model-hayai-pos", "model-hayai-tokenizer"], ReadingModels.Missing(s).Select(c => c.Id));
        Assert.Equal(ReadingModels.Needed.Sum(c => c.ApproxBytes), ReadingModels.Bytes(ReadingModels.Missing(s)));
    }

    [Fact]
    public void Missing_InstalledFiles_AreNotListed()
    {
        using var t = new TempDir();
        var s = new AppSettings { RuntimeRoot = t.At("runtime") };
        Write(t.At("runtime", "models"), "ctd.onnx", [1]);
        Write(t.At("runtime", "models"), "hayai_pos.npy", [1]);

        Assert.Equal(["model-hayai-prefill", "model-hayai-decode", "model-hayai-tokenizer"], ReadingModels.Missing(s).Select(c => c.Id));
    }

    [Fact]
    public void CopyFrom_SameHash_IsCopied()
    {
        using var t = new TempDir();
        byte[] content = [1, 2, 3, 4, 5];
        Write(t.At("org"), "a.bin", content);
        var part = Part("a.bin", content);

        int copied = ReadingModels.CopyFrom([part], t.At("org"), c => t.At("runtime", c.Target));

        Assert.Equal(1, copied);
        Assert.Equal(content, File.ReadAllBytes(t.At("runtime", "models/a.bin")));
        Assert.Equal(content, File.ReadAllBytes(t.At("org", "a.bin")));   // 원본은 그대로 (옮기지 않고 복사)
    }

    [Fact]
    public void CopyFrom_DifferentHash_IsNotCopied()
    {
        using var t = new TempDir();
        Write(t.At("org"), "a.bin", [1, 2, 3, 4, 6]);   // 길이는 같고 한 바이트 다름

        int copied = ReadingModels.CopyFrom([Part("a.bin", [1, 2, 3, 4, 5])], t.At("org"), c => t.At("runtime", c.Target));

        Assert.Equal(0, copied);
        Assert.False(File.Exists(t.At("runtime", "models/a.bin")));
    }

    [Fact]
    public void CopyFrom_PartWithoutAHash_IsNotCopied()
    {
        // 해시를 모르는 파일은 같은 파일인지 확인할 길이 없어 안 가져옴
        using var t = new TempDir();
        Write(t.At("org"), "a.bin", [1, 2, 3]);

        Assert.Equal(0, ReadingModels.CopyFrom([Part("a.bin", null)], t.At("org"), c => t.At("runtime", c.Target)));
        Assert.False(File.Exists(t.At("runtime", "models/a.bin")));
    }

    [Fact]
    public void CopyFrom_ExistingTarget_IsNotOverwritten()
    {
        using var t = new TempDir();
        byte[] content = [1, 2, 3];
        Write(t.At("org"), "a.bin", content);
        Write(t.At("runtime", "models"), "a.bin", [9]);

        Assert.Equal(0, ReadingModels.CopyFrom([Part("a.bin", content)], t.At("org"), c => t.At("runtime", c.Target)));
        Assert.Equal([9], File.ReadAllBytes(t.At("runtime", "models/a.bin")));
    }

    [Fact]
    public void CopyFrom_MissingSourceOrFolder_CopiesNothing()
    {
        using var t = new TempDir();
        byte[] content = [1, 2, 3];
        Write(t.At("org"), "other.bin", content);

        Assert.Equal(0, ReadingModels.CopyFrom([Part("a.bin", content)], t.At("org"), c => t.At("runtime", c.Target)));
        Assert.Equal(0, ReadingModels.CopyFrom([Part("a.bin", content)], t.At("nowhere"), c => t.At("runtime", c.Target)));
    }

    [Fact]
    public void CpuSettings_TurnsTheGpuOff_OnACopy()
    {
        var s = new AppSettings { OnnxGpu = "On", RuntimeRoot = @"C:\rt" };

        var cpu = ReadingModels.CpuSettings(s);

        Assert.Equal("Off", cpu.OnnxGpu);
        Assert.Equal(@"C:\rt", cpu.RuntimeRoot);
        Assert.Equal("On", s.OnnxGpu);   // 받은 설정은 그대로
    }
}

/// <summary>PageTextReader — 쪽을 못 읽으면 예외 없이 null (모델 없이 되는 갈래만)</summary>
public class PageTextReaderTests
{
    [Fact]
    public void Read_EmptyOrMissingFile_IsNull()
    {
        using var t = new TempDir();
        using var env = new OnnxEnv(new AppSettings { RuntimeRoot = t.At("runtime"), OnnxGpu = "Off" });
        var reader = new PageTextReader(env);
        File.WriteAllBytes(t.At("empty.jpg"), []);
        File.WriteAllBytes(t.At("broken.png"), [1, 2, 3, 4]);

        Assert.Null(reader.Read(t.At("empty.jpg")));
        Assert.Null(reader.Read(t.At("broken.png")));
        Assert.Null(reader.Read(t.At("missing.jpg")));
        Assert.False(reader.IsReady);   // 빈 런타임 — 모델 없음
        Assert.Null(reader.TakeError());   // 그림을 못 연 것은 읽기 오류가 아님
    }

    [Fact]
    public void Read_FailureWhileReading_IsNull_AndTheErrorCanBeTakenOnce()
    {
        // 그림은 멀쩡한데 읽다 실패(여기서는 모델 파일 없음)하면 까닭을 한 번 돌려줌 — 정리기가 모델 고장과 깨진 그림을 가림
        using var t = new TempDir();
        using var env = new OnnxEnv(new AppSettings { RuntimeRoot = t.At("runtime"), OnnxGpu = "Off" });
        var reader = new PageTextReader(env);
        using (var page = new OpenCvSharp.Mat(64, 48, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(255)))
            ImgIo.Write(t.At("page.png"), page);

        Assert.Null(reader.Read(t.At("page.png")));

        Assert.False(string.IsNullOrEmpty(reader.TakeError()));
        Assert.Null(reader.TakeError());
    }
}
