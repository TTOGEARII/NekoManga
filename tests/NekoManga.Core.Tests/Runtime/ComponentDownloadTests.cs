using System.Net;
using System.Net.Http.Headers;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>ComponentInstaller의 내려받기 — 네트워크 없이 가짜 응답(Send 이음새)으로 끊김·멈춤·이어받기·잘못된 응답을 본다.</summary>
public class ComponentDownloadTests
{
    private static readonly byte[] Body = [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))];

    private static Component FileComponent(string? sha = null, bool civitai = false) => new(
        "test-file", "시험 파일", ComponentKind.File, "https://example.invalid/file.bin", "models/file.bin", "models/file.bin", Body.Length,
        UseCivitaiKey: civitai, Sha256: sha);

    private static ComponentInstaller Make(TempDir t, Func<HttpRequestMessage, int, HttpResponseMessage> reply, List<long?> ranges)
    {
        int n = 0;
        return new ComponentInstaller(new AppSettings { RuntimeRoot = t.At("rt") })
        {
            IdleTimeout = TimeSpan.FromMilliseconds(300),
            RetryDelay = TimeSpan.Zero,
            Send = (req, _) =>
            {
                ranges.Add(req.Headers.Range?.Ranges.Single().From);
                return Task.FromResult(reply(req, n++));
            },
        };
    }

    /// <summary>from부터의 본문을 주는 응답 — cut 바이트를 준 뒤 끊기거나(IOException) stall이면 멈춘다(읽기가 끝나지 않음).</summary>
    private static HttpResponseMessage Respond(long from, int? cut = null, bool stall = false)
    {
        var rest = Body[(int)from..];
        var resp = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new StreamContent(new FlakyStream(rest, cut, stall)),
        };
        resp.Content.Headers.ContentLength = rest.Length;
        resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return resp;
    }

    private sealed class FlakyStream(byte[] data, int? cut, bool stall) : Stream
    {
        private int _pos;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int limit = cut ?? data.Length;
            if (_pos >= limit)
            {
                if (cut == null) return 0;
                if (!stall) throw new IOException("연결이 끊겼다");
                await Task.Delay(Timeout.Infinite, ct);   // 멈춘 연결 — 취소될 때까지 돌아오지 않는다
            }
            int n = Math.Min(Math.Min(buffer.Length, 1000), limit - _pos);
            data.AsMemory(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]   // 받는 도중 연결이 끊김
    [InlineData(true)]    // 받는 도중 응답이 멈춤(와이파이가 끊겨 읽기가 돌아오지 않음) — 예전에는 앱을 끌 때까지 그대로 멈춰 있었다
    public async Task Download_ConnectionDropsOrStalls_ResumesFromWhereItStopped(bool stall)
    {
        using var t = new TempDir();
        var ranges = new List<long?>();
        var installer = Make(t, (req, n) => n == 0 ? Respond(0, cut: 2000, stall) : Respond(req.Headers.Range!.Ranges.Single().From!.Value), ranges);
        var c = FileComponent();

        await installer.InstallAsync(c, new Progress<InstallProgress>(), CancellationToken.None);

        Assert.Equal([null, 2000L], ranges);   // 둘째 요청은 받은 데서부터
        Assert.Equal(Body, File.ReadAllBytes(installer.Resolve(c.Target)));
        Assert.False(File.Exists(installer.Resolve(c.Target) + ".part"));
    }

    /// <summary>판이 바뀌는 서버: 조건(If-Range)이 지금 판과 같거나 없으면 달라는 데서부터(206), 다르면 통째로(200) 줌</summary>
    private static HttpResponseMessage Versioned(HttpRequestMessage req, byte[] body, string tag, DateTimeOffset? modified = null)
    {
        long from = req.Headers.Range?.Ranges.Single().From ?? 0;
        var cond = req.Headers.IfRange;
        bool same = cond == null || (cond.EntityTag != null ? cond.EntityTag.Tag == tag : cond.Date == modified);
        if (!same) from = 0;
        var resp = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent(body[(int)from..]) };
        resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        resp.Headers.ETag = EntityTagHeaderValue.Parse(tag);
        resp.Content.Headers.LastModified = modified;
        return resp;
    }

    [Fact]
    public async Task Download_ResumeAfterTheServerFileChanged_StartsOverInsteadOfMixingTheTwo()
    {
        // 받다 끊긴 사이 서버의 파일이 새 판으로 바뀜 — 그냥 이어받으면 옛 판의 앞 + 새 판의 뒤가 섞인 파일이 됨. 처음 받은 판의 표를 If-Range로 실어 바뀌었으면 통째로 다시 받음
        using var t = new TempDir();
        var ranges = new List<long?>();
        byte[] newer = [.. Body.Select(b => (byte)(b ^ 0xFF))];
        var installer = Make(t, (req, n) =>
        {
            if (n > 0) return Versioned(req, newer, "\"v2\"");
            var first = Respond(0, cut: 2000);
            first.Headers.ETag = EntityTagHeaderValue.Parse("\"v1\"");
            return first;
        }, ranges);
        var c = FileComponent();

        await installer.InstallAsync(c, new Progress<InstallProgress>(), CancellationToken.None);

        Assert.Equal(newer, File.ReadAllBytes(installer.Resolve(c.Target)));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(installer.Resolve(c.Target))!, "*.part*"));   // 판의 표를 적어 둔 파일도 치움
    }

    [Fact]
    public async Task Download_ResumeOfTheSameFile_StillAppends_AndAWeakTagFallsBackToTheDate()
    {
        // 약한 ETag(W/)는 이어받기 조건으로 못 씀 → 수정 시각으로. 판이 그대로면 받은 데서부터 이어 붙임
        using var t = new TempDir();
        var ranges = new List<long?>();
        var conditions = new List<DateTimeOffset?>();
        var modified = new DateTimeOffset(2026, 12, 1, 3, 4, 5, TimeSpan.Zero);
        var installer = Make(t, (req, n) =>
        {
            conditions.Add(req.Headers.IfRange?.Date);
            if (n > 0) return Versioned(req, Body, "W/\"x\"", modified);
            var first = Respond(0, cut: 2000);
            first.Headers.ETag = EntityTagHeaderValue.Parse("W/\"x\"");
            first.Content.Headers.LastModified = modified;
            return first;
        }, ranges);
        var c = FileComponent();

        await installer.InstallAsync(c, new Progress<InstallProgress>(), CancellationToken.None);

        Assert.Equal([null, 2000L], ranges);
        Assert.Equal([null, modified], conditions);
        Assert.Equal(Body, File.ReadAllBytes(installer.Resolve(c.Target)));
    }

    [Fact]
    public async Task Download_KeepsFailingWithoutProgress_GivesUpAndKeepsThePart()
    {
        using var t = new TempDir();
        var ranges = new List<long?>();
        // 첫 요청만 2000바이트를 주고, 그 뒤로는 한 바이트도 못 받고 끊긴다
        var installer = Make(t, (req, n) => n == 0 ? Respond(0, cut: 2000) : Respond(req.Headers.Range!.Ranges.Single().From!.Value, cut: 0), ranges);
        var c = FileComponent();

        await Assert.ThrowsAsync<IOException>(() => installer.InstallAsync(c, new Progress<InstallProgress>(), CancellationToken.None));

        Assert.Equal(1 + ComponentInstaller.MaxResumes + 1, ranges.Count);   // 진전이 있던 첫 번째는 세지 않는다
        Assert.False(File.Exists(installer.Resolve(c.Target)));
        Assert.Equal(2000, new FileInfo(installer.Resolve(c.Target) + ".part").Length);   // 다음 설치가 이어받는다
    }

    [Fact]
    public async Task Download_ServerSaysNo_FailsAtOnceWithoutRetrying()
    {
        using var t = new TempDir();
        var ranges = new List<long?>();
        var installer = Make(t, (_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized), ranges);

        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            installer.InstallAsync(FileComponent(civitai: true), new Progress<InstallProgress>(), CancellationToken.None));

        Assert.Single(ranges);
        Assert.Contains("civitai", ex.Message);
    }

    [Fact]
    public async Task Download_HtmlPageInsteadOfTheFile_IsRejected()
    {
        // 로그인이 필요한 모델은 200으로 로그인 쪽(HTML)을 주기도 한다 — 그것을 체크포인트 이름으로 저장하면 '설치됨'인데 쓸 수 없다
        using var t = new TempDir();
        var ranges = new List<long?>();
        var installer = Make(t, (_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>") };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            return resp;
        }, ranges);
        var c = FileComponent(civitai: true);

        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() => installer.InstallAsync(c, new Progress<InstallProgress>(), CancellationToken.None));

        Assert.Single(ranges);
        Assert.Contains("civitai", ex.Message);
        Assert.False(File.Exists(installer.Resolve(c.Target)));
        Assert.False(File.Exists(installer.Resolve(c.Target) + ".part"));
    }

    [Fact]
    public async Task Download_UserCancels_StopsWithoutRetrying()
    {
        using var t = new TempDir();
        var ranges = new List<long?>();
        using var cts = new CancellationTokenSource();
        var installer = Make(t, (_, _) => Respond(0, cut: 2000, stall: true), ranges);
        installer.IdleTimeout = TimeSpan.FromSeconds(30);
        cts.CancelAfter(200);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(FileComponent(), new Progress<InstallProgress>(), cts.Token));
        Assert.Single(ranges);
    }

    [Fact]
    public void Catalog_Checkpoint_HasSha()
    {
        // 6.5GB를 남의 서버에서 받는다 — 깨졌거나 다른 파일이 그 이름으로 저장되지 않게 확인한다
        Assert.Equal("f116b0c78ff441467b0cdc8f1936e1ed18ea31e9997c7b132b1b8db533f0bd04", ComponentCatalog.ModelCheckpoint.Sha256, ignoreCase: true);
        Assert.Equal(6_938_040_682, ComponentCatalog.ModelCheckpoint.ApproxBytes);
    }

    [Fact]
    public void IsInstalled_ComfyPortable_HalfExtracted_IsNotInstalled()
    {
        // 압축을 풀다 꺼지면 main.py는 있는데 python_embeded가 덜 풀렸을 수 있다 — 다 받은 압축 파일이 tmp에 남아 있으면 풀기가 끝나지 않은 것이다
        using var t = new TempDir();
        var installer = new ComponentInstaller(new AppSettings { RuntimeRoot = t.At("rt"), GpuVendor = "nvidia" });
        var c = ComponentCatalog.ComfyPortable;
        RuntimeTestHelpers.Touch(installer.Resolve(c.Probe));
        var archive = RuntimeTestHelpers.Touch(installer.Resolve("tmp/comfyui-nvidia.7z"));
        Assert.False(installer.IsInstalled(c));
        File.Delete(archive);
        Assert.True(installer.IsInstalled(c));
    }


    [Fact]
    public async Task InstallAsync_ZipLeftFromAnInterruptedExtract_IsFinishedWithoutDownloadingAgain()
    {
        // 풀다 끊기면 확인 파일만 먼저 풀려 있을 수 있음 — 남은 zip이 '덜 풀림' 표시: 설치됨으로 안 보고, 다시 설치하면 그 zip으로 마저 품
        using var t = new TempDir();
        var installer = new ComponentInstaller(new AppSettings { RuntimeRoot = t.At("rt") });
        var c = ComponentCatalog.NodeCustomScripts with { Url = "https://127.0.0.1:1/none.zip" };   // 다시 받으려 들면 실패함
        RuntimeTestHelpers.Touch(installer.Resolve(c.Probe));
        var zip = installer.Resolve($"tmp/{c.Id}.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            archive.CreateEntry("root/" + Path.GetFileName(c.Probe));
            archive.CreateEntry("root/py/later.py");
        }
        Assert.False(installer.IsInstalled(c));

        await installer.InstallAsync(c, new Progress<InstallProgress>(), CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(installer.Resolve(c.Target), "py", "later.py")));
        Assert.False(File.Exists(zip));
        Assert.True(installer.IsInstalled(c));
    }


    [Theory]
    [InlineData("ERROR: C:\\rt\\tmp\\comfyui-nvidia.7z\nCan not open the file as archive", false)]   // 깨진 묶음 — 남기면 다음에도 다시 안 받고 같은 자리에서 실패함
    [InlineData("ERROR: Data Error : python_embeded\\python313.dll", false)]
    [InlineData("ERROR: Unexpected end of archive", false)]
    [InlineData("ERROR: There is not enough space on the disk : ComfyUI\\main.py", true)]   // 묶음은 멀쩡 — 1.8GB를 다시 받게 하지 않음
    public async Task InstallAsync_SevenZipFails_DropsTheArchiveOnlyWhenItIsBroken(string output, bool kept)
    {
        using var t = new TempDir();
        var calls = new List<(string Exe, string[] Args)>();
        var installer = new ComponentInstaller(new AppSettings { RuntimeRoot = t.At("rt"), GpuVendor = "nvidia" })
        {
            RunProcess = (exe, args, _) => { calls.Add((exe, [.. args])); return Task.FromResult((2, output)); },
        };
        var sevenZip = RuntimeTestHelpers.Touch(installer.Resolve(ComponentCatalog.SevenZip.Target));
        var archive = RuntimeTestHelpers.Touch(installer.Resolve("tmp/comfyui-nvidia.7z"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            installer.InstallAsync(ComponentCatalog.ComfyPortable, new Progress<InstallProgress>(), CancellationToken.None, "nvidia"));

        // 7zr은 출력을 읽고 취소하면 꺼지는 실행기로 돌림 (받은 묶음을 다시 안 받고 풀기부터)
        var call = Assert.Single(calls);
        Assert.Equal(sevenZip, call.Exe);
        Assert.Equal(["x", "-y", "-o" + installer.Resolve(ComponentCatalog.ComfyPortable.Target), archive], call.Args);
        Assert.Contains("exit 2", ex.Message);
        Assert.Equal(kept, File.Exists(archive));
    }
}
