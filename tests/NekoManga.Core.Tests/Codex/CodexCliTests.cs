using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using NekoManga.Core.Codex;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Tests;

/// <summary>Codex 실행 파일 받기·풀기·영수증 (CodexCli) — Carrot managedCliRuntime과 같은 영수증 규칙, 받기는 가짜</summary>
[Collection(EnvCollection.Name)]
public class CodexCliTests : IDisposable
{
    private readonly TempDir _dir = new();
    private int _downloads;

    public CodexCliTests()
    {
        CodexCli.FreeSpaceOverride = _ => long.MaxValue;
        CodexCli.DownloadOverride = async (dest, _, ct) =>
        {
            Interlocked.Increment(ref _downloads);
            await Task.Delay(150, ct);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            WriteTgz(dest);
        };
    }

    public void Dispose()
    {
        CodexCli.FreeSpaceOverride = null;
        CodexCli.DownloadOverride = null;
        _dir.Dispose();
    }

    private string Root => _dir.At("rt");

    private static void WriteTgz(string path, string version = CodexCli.PackageVersion, bool withExe = true, Action<TarWriter>? extra = null) =>
        CodexTestKit.WriteTgz(path, version, withExe, extra);

    private static void Add(TarWriter tar, string name, string text) => CodexTestKit.Add(tar, name, text);

    private static IProgress<InstallProgress> NoProgress => new Progress<InstallProgress>();

    [Fact]
    public void Pinned_Values_AreCarrots()
    {
        Assert.Equal("0.172.0", CodexCli.Version);
        Assert.Equal("0.172.0-win32-x64", CodexCli.PackageVersion);
        Assert.Equal("https://registry.npmjs.org/@openai/codex/-/codex-0.172.0-win32-x64.tgz", CodexCli.Url);
        Assert.Equal(196_154_811, CodexCli.Bytes);
        Assert.Equal("4e45a12e8711a35ba9de65b45c49dc400e67a8bd0e2c18a7793673bddbe67b0d", CodexCli.Sha256);
        Assert.Equal("vendor/x86_64-pc-windows-msvc/bin/codex.exe", CodexCli.ExeRelative);
        Assert.Equal(Path.Combine("r", "codex", "0.172.0-win32-x64-4e45a12e8711"), CodexCli.InstallDir("r"));
    }

    [Fact]
    public async Task Install_ThenFindExe_ReturnsTheExe()
    {
        var exe = await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);

        Assert.Equal(Path.Combine(CodexCli.InstallDir(Root), "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe"), exe);
        Assert.True(File.Exists(exe));
        Assert.Equal(exe, CodexCli.FindExe(Root));
        Assert.Equal(1, _downloads);
        Assert.Equal(exe, await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None));   // 이미 있으면 안 받음
        Assert.Equal(1, _downloads);
    }

    [Fact]
    public async Task Install_SweepsLeftoverStagingFolders()
    {
        var stale = CodexCli.InstallDir(Root) + "-staging-old123";
        Directory.CreateDirectory(Path.Combine(stale, "vendor"));
        File.WriteAllText(Path.Combine(stale, "vendor", "codex.exe"), "끊긴 설치");

        await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);

        Assert.False(Directory.Exists(stale));
    }

    [Fact]
    public async Task Install_CancelAfterDownload_StopsBeforeInstalling()
    {
        using var cts = new CancellationTokenSource();
        CodexCli.DownloadOverride = (dest, _, _) =>
        {
            WriteTgz(dest);
            cts.Cancel();
            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CodexCli.InstallAsync(Root, NoProgress, cts.Token));

        Assert.Null(CodexCli.FindExe(Root));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "codex"), "*-staging-*"));
    }

    [Fact]
    public async Task Find_FileSizeChanged_IsNull()
    {
        var exe = await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);
        File.AppendAllText(exe, "x");

        Assert.Null(CodexCli.FindExe(Root));
    }

    [Fact]
    public async Task Find_ExtraFile_IsNull()
    {
        await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);
        File.WriteAllText(Path.Combine(CodexCli.InstallDir(Root), "vendor", "planted.dll"), "x");

        Assert.Null(CodexCli.FindExe(Root));
    }

    [Fact]
    public async Task Find_ReceiptShaDiffers_IsNull()
    {
        await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);
        var receipt = Path.Combine(CodexCli.InstallDir(Root), ".installed.json");
        File.WriteAllText(receipt, File.ReadAllText(receipt).Replace(CodexCli.Sha256, new string('0', 64)));

        Assert.Null(CodexCli.FindExe(Root));
    }

    [Fact]
    public async Task Find_NoReceipt_IsNull()
    {
        await CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);
        File.Delete(Path.Combine(CodexCli.InstallDir(Root), ".installed.json"));

        Assert.Null(CodexCli.FindExe(Root));
        Assert.Null(CodexCli.FindExe(_dir.At("nothing-here")));
    }

    [Fact]
    public void Extract_StripsPackageRoot()
    {
        var tgz = _dir.At("a.tgz");
        WriteTgz(tgz);

        CodexCli.ExtractTgz(tgz, _dir.At("x"));

        Assert.True(File.Exists(_dir.At("x", "package.json")));
        Assert.True(File.Exists(Path.Combine(_dir.At("x"), CodexCli.ExeRelative)));
        Assert.False(Directory.Exists(_dir.At("x", "package")));
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("absolute")]
    [InlineData("drive")]
    [InlineData("link")]
    public void Extract_UnsafeEntry_Throws(string kind)
    {
        var tgz = _dir.At("bad.tgz");
        WriteTgz(tgz, extra: tar =>
        {
            switch (kind)
            {
                case "parent": Add(tar, "package/../evil.txt", "x"); break;
                case "absolute": Add(tar, "/evil.txt", "x"); break;
                case "drive": Add(tar, "package/C:/evil.txt", "x"); break;
                default: tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "package/vendor/link") { LinkName = "../../evil" }); break;
            }
        });

        Assert.Throws<InvalidDataException>(() => CodexCli.ExtractTgz(tgz, _dir.At("x")));
        Assert.False(File.Exists(_dir.At("evil.txt")));
    }

    [Fact]
    public async Task Install_WrongPackageVersion_ThrowsAndCleansStaging()
    {
        CodexCli.DownloadOverride = (dest, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            WriteTgz(dest, version: "0.171.0-win32-x64");
            return Task.CompletedTask;
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None));

        Assert.False(Directory.Exists(CodexCli.InstallDir(Root)));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Root, "codex"), "*staging*"));
    }

    [Fact]
    public async Task Install_MissingExe_Throws()
    {
        CodexCli.DownloadOverride = (dest, _, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            WriteTgz(dest, withExe: false);
            return Task.CompletedTask;
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None));
        Assert.Null(CodexCli.FindExe(Root));
    }

    [Fact]
    public async Task Install_NotEnoughSpace_ThrowsBeforeDownload()
    {
        CodexCli.FreeSpaceOverride = _ => 100L << 20;   // 100MB

        var ex = await Assert.ThrowsAsync<IOException>(() => CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None));

        Assert.Contains("공간", ex.Message);
        Assert.Equal(0, _downloads);
    }

    [Fact]
    public async Task Install_TwiceAtOnce_InstallsOnce()
    {
        var a = CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);
        var b = CodexCli.InstallAsync(Root, NoProgress, CancellationToken.None);

        var both = await Task.WhenAll(a, b);

        Assert.Equal(both[0], both[1]);
        Assert.Equal(1, _downloads);
    }

    [Fact]
    public void Inventory_SortsOrdinalAndUsesSlash()
    {
        var d = _dir.At("inv");
        Directory.CreateDirectory(Path.Combine(d, "sub"));
        File.WriteAllText(Path.Combine(d, "b.txt"), "bb");
        File.WriteAllText(Path.Combine(d, "A.txt"), "a");
        File.WriteAllText(Path.Combine(d, "sub", "c.txt"), "ccc");
        File.WriteAllText(Path.Combine(d, ".installed.json"), "{}");

        Assert.Equal("[{\"path\":\"A.txt\",\"bytes\":1},{\"path\":\"b.txt\",\"bytes\":2},{\"path\":\"sub/c.txt\",\"bytes\":3}]", CodexCli.Inventory(d));
    }
}
