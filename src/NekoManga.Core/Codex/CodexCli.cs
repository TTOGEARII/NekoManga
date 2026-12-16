using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NekoManga.Core.Runtime;

namespace NekoManga.Core.Codex;

/// <summary>Codex 실행 파일(npm 0.172.0 Windows 묶음)을 받아 풀고 영수증으로 확인함 (Carrot managedCliRuntime과 같은 규칙)</summary>
/// <remarks>영수증 = 묶음 sha256 + 푼 파일 목록(경로·크기). 찾을 때마다 다시 세어 같아야 설치된 셈</remarks>
public static class CodexCli
{
    public const string Version = "0.172.0", PackageVersion = "0.172.0-win32-x64";
    public const string Url = "https://registry.npmjs.org/@openai/codex/-/codex-0.172.0-win32-x64.tgz";
    public const long Bytes = 196_154_811;
    /// <summary>풀었을 때의 크기 (npm 정보)</summary>
    public const long UnpackedBytes = 548_562_559;
    public const string Sha256 = "4e45a12e8711a35ba9de65b45c49dc400e67a8bd0e2c18a7793673bddbe67b0d";
    public const string ExeRelative = "vendor/x86_64-pc-windows-msvc/bin/codex.exe";
    private const string ReceiptName = ".installed.json";

    /// <summary>시험용: 드라이브 여유 공간 (null이면 진짜)</summary>
    internal static Func<string, long>? FreeSpaceOverride;
    /// <summary>시험용: 묶음 받기 (받을 경로·진행·취소, null이면 진짜)</summary>
    internal static Func<string, IProgress<InstallProgress>, CancellationToken, Task>? DownloadOverride;

    /// <summary>설치 폴더 (판 + sha256 앞 12자, Carrot과 같은 꼴)</summary>
    /// <param name="runtimeRoot">RuntimeRoot</param>
    /// <returns>runtimeRoot\codex\0.172.0-win32-x64-4e45a12e8711</returns>
    public static string InstallDir(string runtimeRoot) => Path.Combine(runtimeRoot, "codex", $"{PackageVersion}-{Sha256[..12]}");

    /// <summary>영수증이 맞는 설치의 실행 파일을 찾음</summary>
    /// <param name="runtimeRoot">RuntimeRoot</param>
    /// <returns>codex.exe 경로, 없거나 영수증과 다르거나 링크면 null</returns>
    public static string? FindExe(string runtimeRoot)
    {
        var dir = InstallDir(runtimeRoot);
        try
        {
            var info = new DirectoryInfo(dir);
            // 없거나 링크면 설치 안 된 셈
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            var receipt = Path.Combine(dir, ReceiptName);
            if (!File.Exists(receipt)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(receipt));
            var root = doc.RootElement;
            if (root.GetProperty("sha256").GetString() != Sha256) return null;
            var files = root.GetProperty("files");
            bool hasExe = files.EnumerateArray().Any(f => f.GetProperty("path").GetString() == ExeRelative);
            // 다시 센 파일 목록이 영수증과 글자까지 같아야 함
            if (!hasExe || files.GetRawText() != Inventory(dir)) return null;
            return Path.Combine(dir, ExeRelative.Replace('/', Path.DirectorySeparatorChar));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            return null;   // 못 읽는 영수증·링크 항목은 설치 안 된 셈
        }
    }

    /// <summary>실행 파일을 받아 설치함 (이미 맞게 있으면 그대로)</summary>
    /// <param name="runtimeRoot">RuntimeRoot</param>
    /// <param name="progress">받기 진행</param>
    /// <returns>codex.exe 경로</returns>
    /// <exception cref="IOException">공간 부족·받기 실패</exception>
    /// <exception cref="InvalidDataException">해시·판·파일이 안 맞거나 안전하지 않은 항목</exception>
    public static async Task<string> InstallAsync(string runtimeRoot, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (FindExe(runtimeRoot) is { } ready) return ready;
        var codexDir = Path.Combine(runtimeRoot, "codex");
        Directory.CreateDirectory(codexDir);
        // 프로세스 사이 한 줄: 잠금 파일을 쥔 쪽만 설치, 기다린 쪽은 이미 설치됐으면 그대로 씀
        await using var held = await LockAsync(Path.Combine(codexDir, "install.lock"), ct);
        if (FindExe(runtimeRoot) is { } done) return done;
        var dir = InstallDir(runtimeRoot);
        // 끊긴 설치가 남긴 스테이징을 걷음 (잠금을 쥔 쪽만 설치하니 남아 있는 것은 다 낡은 것)
        foreach (var old in Directory.GetDirectories(codexDir, Path.GetFileName(dir) + "-staging-*")) TryDelete(old);
        CheckSpace(codexDir);
        var tgz = Path.Combine(codexDir, "download", $"codex-{PackageVersion}.tgz");
        if (DownloadOverride is { } fake) await fake(tgz, progress, ct);
        else await new ComponentInstaller(new AppSettings { RuntimeRoot = runtimeRoot }).DownloadFileAsync(ComponentCatalog.CodexPackage, tgz, progress, ct);
        var staging = $"{dir}-staging-{Path.GetRandomFileName().Replace(".", "")}";
        try
        {
            progress.Report(new(ComponentCatalog.CodexPackage.Id, Loc.T("Codex 실행 파일을 푸는 중이다냥..."), 99, 0, 0));
            ExtractTgz(tgz, staging, ct);
            Validate(staging);
            File.WriteAllText(Path.Combine(staging, ReceiptName), $"{{\"sha256\":\"{Sha256}\",\"files\":{Inventory(staging)}}}");
            // 영수증이 안 맞는 옛 설치는 걷어 내고 바꿔 넣음
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.Move(staging, dir);
            File.Delete(tgz);
        }
        finally
        {
            if (Directory.Exists(staging)) TryDelete(staging);
        }
        return FindExe(runtimeRoot) ?? throw new InvalidDataException(BadPackage);
    }

    /// <summary>tgz를 풂 — npm의 package/ 한 겹을 벗김</summary>
    /// <param name="tgz">묶음 경로</param>
    /// <param name="destDir">풀 폴더</param>
    /// <param name="ct">항목마다 멈춤을 봄</param>
    /// <exception cref="InvalidDataException">링크·절대 경로·드라이브·'..' 항목</exception>
    internal static void ExtractTgz(string tgz, string destDir, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        using var fs = File.OpenRead(tgz);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var tar = new TarReader(gz);
        while (tar.GetNextEntry() is { } e)
        {
            ct.ThrowIfCancellationRequested();
            var name = e.Name.Replace('\\', '/');
            // 링크·절대 경로·드라이브·'..'는 거부 (풀 곳 밖으로 못 나가게)
            if (e.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink
                || name.StartsWith('/') || name.Contains(':') || name.Split('/').Contains(".."))
                throw Unsafe(name);
            int slash = name.IndexOf('/');
            var rel = slash < 0 ? "" : name[(slash + 1)..];
            if (rel.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(root, rel));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw Unsafe(name);
            switch (e.EntryType)
            {
                case TarEntryType.Directory:
                    Directory.CreateDirectory(target);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    e.ExtractToFile(target, overwrite: true);
                    break;
                // 확장 머리글 등 나머지는 건너뜀
            }
        }
    }

    /// <summary>폴더의 파일 목록 JSON (경로 '/'·서수 정렬·파일만·영수증 뺌)</summary>
    /// <param name="dir">설치 폴더</param>
    /// <returns>[{"path":…,"bytes":…},…]</returns>
    /// <exception cref="InvalidDataException">링크 항목</exception>
    internal static string Inventory(string dir)
    {
        var root = Path.GetFullPath(dir);
        var list = new List<(string Path, long Bytes)>();
        void Walk(DirectoryInfo d)
        {
            foreach (var e in d.EnumerateFileSystemInfos())
            {
                // 링크는 안 받음 (영수증 밖 파일을 끌어들이지 않게)
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException(Unsafe(e.FullName).Message);
                if (e is DirectoryInfo sub) Walk(sub);
                else if (e is FileInfo f && Path.GetRelativePath(root, f.FullName).Replace('\\', '/') is var rel && rel != ReceiptName)
                    list.Add((rel, f.Length));
            }
        }
        Walk(new DirectoryInfo(root));
        list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        var sb = new StringBuilder("[");
        for (int i = 0; i < list.Count; i++)
            sb.Append(i == 0 ? "" : ",").Append("{\"path\":").Append(JsonSerializer.Serialize(list[i].Path)).Append(",\"bytes\":").Append(list[i].Bytes).Append('}');
        return sb.Append(']').ToString();
    }

    private static string BadPackage => Loc.T("받은 Codex 실행 파일의 판이나 파일이 올바르지 않다냥.");

    private static InvalidDataException Unsafe(string name) => new(Loc.F($"Codex 묶음에 안전하지 않은 경로가 있다냥: {name}"));

    /// <summary>푼 묶음의 판·실행 파일 확인 (Carrot과 같은 조건)</summary>
    private static void Validate(string staging)
    {
        var pkg = Path.Combine(staging, "package.json");
        string? version = null;
        if (File.Exists(pkg))
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(pkg));
                version = doc.RootElement.TryGetProperty("version", out var v) ? v.GetString() : null;
            }
            catch (JsonException) { }
        if (version != PackageVersion || !File.Exists(Path.Combine(staging, ExeRelative))) throw new InvalidDataException(BadPackage);
    }

    /// <summary>받기 전 공간 확인 (받기 + 풀기의 1.1배)</summary>
    /// <exception cref="IOException">모자람</exception>
    private static void CheckSpace(string codexDir)
    {
        var drive = Path.GetPathRoot(Path.GetFullPath(codexDir))!;
        long free = FreeSpaceOverride?.Invoke(codexDir) ?? new DriveInfo(drive).AvailableFreeSpace;
        long need = (long)((Bytes + UnpackedBytes) * 1.1);
        if (free < need)
            throw new IOException(Loc.F($"Codex 실행 파일을 받을 공간이 모자라다냥 — {drive}에 {(need - free) / (1 << 20)}MB가 더 필요하다냥."));
    }

    /// <summary>잠금 파일을 쥠 (다른 쪽이 쥐면 놓을 때까지 기다림)</summary>
    private static async Task<FileStream> LockAsync(string path, CancellationToken ct)
    {
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(200, ct); }
        }
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // 못 지우면 다음 설치가 걷음
    }
}
