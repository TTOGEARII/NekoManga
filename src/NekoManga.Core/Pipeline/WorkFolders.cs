namespace NekoManga.Core.Pipeline;

/// <summary>작업 폴더(<c>%AppData%\NekoManga\work\job-…</c>)와 ComfyUI에 올리고 받은 파일의 뒷정리</summary>
/// <remarks>작업이 끝나면 그 폴더를 지우고 (<see cref="Remove"/>), 앱 시작 때 오래된 것을 지움 (<see cref="SweepOld()"/>).
/// 중간 그림을 남기려면 환경변수 <c>NEKO_KEEP_WORK=1</c></remarks>
public static class WorkFolders
{
    public static string Root => Path.Combine(AppSettings.DataDir, "work");

    /// <summary>시작 때 이보다 오래된 작업 폴더를 지움 (다른 창·검토 대기 작업이 쓸 수 있어 넉넉히)</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    /// <summary>진단용. <c>NEKO_KEEP_WORK=1</c>이면 작업 폴더도 ComfyUI 입출력 파일도 안 지움</summary>
    public static bool Keep => Environment.GetEnvironmentVariable("NEKO_KEEP_WORK") == "1";

    /// <summary>새 작업 폴더 경로를 만듦 (폴더를 만들지는 않음), <c>job-&lt;시각&gt;-&lt;난수 4자&gt;</c></summary>
    /// <remarks>난수 꼬리는 같은 초에 시작한 두 작업이 한 폴더를 쓰지 않게 함 (먼저 끝난 쪽이 상대의 중간 그림을 지움)</remarks>
    /// <param name="root">작업 폴더들의 부모 (없으면 <see cref="Root"/>)</param>
    /// <returns>새 작업 폴더 경로</returns>
    public static string NewJobDir(string? root = null) =>
        Path.Combine(root ?? Root, $"job-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}");

    /// <summary>끝난 작업의 폴더를 지움 (이름이 <c>job-</c>로 시작하는 폴더만)</summary>
    /// <remarks>못 지워도 조용히 넘어감 (다음 시작 때 훑기가 다시 지움)</remarks>
    public static void Remove(string jobDir)
    {
        if (Keep) return;
        try
        {
            // job- 이름이 아니면 건드리지 않음
            if (Path.GetFileName(jobDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).StartsWith("job-", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(jobDir))
                Directory.Delete(jobDir, recursive: true);
        }
        catch { }
    }

    /// <summary>앱 시작 때 오래된 작업 폴더를 지움 (<c>NEKO_KEEP_WORK=1</c>이면 안 함)</summary>
    /// <returns>지운 폴더 수</returns>
    public static int SweepOld() => Keep ? 0 : SweepOld(Root, MaxAge);

    /// <summary>root 바로 아래 <c>job-*</c> 폴더 중 마지막 사용이 maxAge를 넘은 것을 지움 (다른 이름은 안 건드림)</summary>
    /// <param name="nowUtc">기준 시각 (시험용, 없으면 지금)</param>
    /// <returns>지운 폴더 수</returns>
    public static int SweepOld(string root, TimeSpan maxAge, DateTime? nowUtc = null)
    {
        int removed = 0;
        try
        {
            if (!Directory.Exists(root)) return 0;
            var cutoff = (nowUtc ?? DateTime.UtcNow) - maxAge;
            foreach (var dir in Directory.GetDirectories(root, "job-*"))
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) >= cutoff) continue;   // 기한 안이면 남김
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
                catch { }   // 폴더 하나 못 지워도 나머지 계속
        }
        catch { }
        return removed;
    }

    /// <summary>프롬프트 하나가 끝난 뒤 ComfyUI에 올린 입력 파일과 저장된 출력 파일을 지움</summary>
    /// <remarks>이름이 <c>nm_</c>로 시작하고 그 ComfyUI의 input(바로 아래)·output 안에 있는 앱이 만든 파일만 지움 (사용자의 ComfyUI라 그 밖은 안 건드림). 못 지워도 조용히 넘어감</remarks>
    /// <param name="comfyRoot">ComfyUI 설치 폴더 (아래에 <c>ComfyUI\input</c>·<c>output</c>)</param>
    /// <param name="outputFiles">ComfyClient.WaitAsync가 돌려준 출력 파일 경로들</param>
    /// <param name="outputPrefix">그 프롬프트의 SaveImage 접두사. 있으면 output 바로 아래의 <c>&lt;접두사&gt;_*</c>도 지움 (기다리기를 그만둬 출력 이름을 못 받은 경우)</param>
    /// <param name="inputNames">올린 입력 파일 이름들 (폴더 없이)</param>
    public static void RemoveComfyFiles(string comfyRoot, IEnumerable<string>? outputFiles, string? outputPrefix, params string?[] inputNames)
    {
        if (Keep) return;
        var outDir = Path.Combine(comfyRoot, "ComfyUI", "output");
        var inDir = Path.Combine(comfyRoot, "ComfyUI", "input");
        foreach (var f in outputFiles ?? []) DeleteOurs(f, outDir, anyDepth: true);
        // 앱이 만든 접두사(nm_…, 글자·숫자·밑줄만)일 때만 훑음
        if (outputPrefix is { Length: >= 8 } prefix && prefix.StartsWith("nm_", StringComparison.OrdinalIgnoreCase)
            && prefix.All(c => c == '_' || (c < 128 && char.IsLetterOrDigit(c))))
            try
            {
                foreach (var f in Directory.GetFiles(outDir, prefix + "_*")) DeleteOurs(f, outDir, anyDepth: false);
            }
            catch { }
        foreach (var n in inputNames)
            if (!string.IsNullOrEmpty(n)) DeleteOurs(Path.Combine(inDir, n), inDir, anyDepth: false);
    }

    /// <summary>앱이 만든 파일(<c>nm_</c>로 시작)만 under 폴더 안에서 지움</summary>
    /// <param name="under">이 폴더 안의 파일만 지움</param>
    /// <param name="anyDepth">true면 하위 폴더까지, false면 바로 아래만</param>
    private static void DeleteOurs(string file, string under, bool anyDepth)
    {
        try
        {
            var full = Path.GetFullPath(file);
            var dir = Path.GetFullPath(under).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            // nm_ 파일이 under 안에 있을 때만 (anyDepth가 아니면 바로 아래만)
            if (!Path.GetFileName(full).StartsWith("nm_", StringComparison.OrdinalIgnoreCase)) return;
            if (!full.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return;
            if (!anyDepth && !string.Equals(Path.GetDirectoryName(full) + Path.DirectorySeparatorChar, dir, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(full)) File.Delete(full);
        }
        catch { }
    }
}
