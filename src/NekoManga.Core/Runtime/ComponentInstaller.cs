using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;

namespace NekoManga.Core.Runtime;

/// <summary>설치 진행 상황 (구성요소 id, 글, 퍼센트, 받은 바이트와 전체 바이트)</summary>
public record InstallProgress(string ComponentId, string Message, double Percent, long BytesDone, long BytesTotal);

/// <summary>구성요소(ComfyUI·커스텀노드·모델·BallonsTranslator)를 내려받아 RuntimeRoot에 설치함</summary>
/// <remarks>대용량 파일은 .part로 받다가 끝나면 이름을 바꿔서, 중단해도 이어받을 수 있음</remarks>
public class ComponentInstaller(AppSettings settings)
{
    private static readonly HttpClient Http = CreateClient();

    /// <summary>받기용 HttpClient를 만듦 (전체 시간 제한 없음)</summary>
    private static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("NekoManga/1.0");
        return c;
    }

    /// <summary>구성요소의 상대 경로가 가리키는 실제 자리를 구함</summary>
    /// <param name="relative">RuntimeRoot 기준 상대 경로</param>
    /// <returns>절대 경로. 연결한 ComfyUI가 있으면 ComfyUI 폴더 아래는 그쪽으로, 나머지(엔진 모델·7zr·tmp)는 RuntimeRoot</returns>
    /// <remarks>
    /// 설치 확인과 받는 곳이 다르면 연결한 ComfyUI에 쓰이지 않는 사본이 생기고 준비 창에 다시 '필요'로 나옴
    /// (체크포인트는 6.5GB를 헛받음)
    /// </remarks>
    public string Resolve(string relative)
    {
        const string comfy = ComponentCatalog.ComfyDirName;
        if (!OwnsPython && (relative == comfy || relative.StartsWith(comfy + "/", StringComparison.Ordinal)))
            return Path.GetFullPath(Path.Combine(settings.LinkedComfyRoot.Trim(), relative[comfy.Length..].TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));
        return Path.GetFullPath(Path.Combine(settings.RuntimeRoot, relative));
    }

    /// <summary>구성요소가 설치돼 있는지 봄</summary>
    /// <returns>설치돼 있으면 true</returns>
    public bool IsInstalled(Component c)
    {
        // 질내사정 판단 모델은 ComfyUI의 WD14 노드가 같은 파일을 받아 뒀으면 그것을 쓴다(Engine.CumDetector) — 326MB를 다시 받으라고 하지 않는다
        if (c.Id == ComponentCatalog.ModelWdTagger.Id && Engine.CumDetector.ComfyNodeCopy(settings.ComfyRoot) != null) return true;
        // tmp에 다 받은 포터블 압축 파일이 남아 있으면 풀기가 안 끝난 것 (풀고 나서야 지움)
        // 풀다 꺼지면 main.py만 있고 python_embeded가 덜 풀려 '설치됨'으로 보면 고칠 길이 없음. 다시 설치하면 남은 압축 파일로 마저 품
        if (c.Id == ComponentCatalog.ComfyPortable.Id && OwnsPython && Directory.Exists(Resolve("tmp"))
            && Directory.EnumerateFiles(Resolve("tmp"), $"{c.Id}-*.7z").Any()) return false;
        // 다 받은 zip이 tmp에 남아 있으면 풀기가 안 끝난 것 (풀다 끊기면 확인 파일만 먼저 풀려 있을 수 있음 — 다시 설치하면 남은 zip으로 마저 품)
        if (c.Kind == ComponentKind.ArchiveZip && File.Exists(Resolve($"tmp/{c.Id}.zip"))) return false;
        // 파이썬 패키지가 필요한 노드는 그 설치까지 끝나야 설치된 것 (파일만 있으면 ComfyUI가 노드를 못 읽음)
        // 연결한 ComfyUI에 이미 있던 것은 파일만 봄 (사용자가 넣어 쓰던 것)
        return File.Exists(Resolve(c.Probe)) && (!c.HasDeps || !OwnsPython || File.Exists(DepsMarker(c)));
    }

    /// <summary>파이썬 패키지 설치가 끝났다는 표식 파일 경로 (폴더 구성요소는 그 폴더 안, 파일 하나짜리는 그 파일 옆)</summary>
    internal string DepsMarker(Component c) =>
        c.Kind == ComponentKind.File ? Resolve(c.Target) + ".neko-deps" : Path.Combine(Resolve(c.Target), ".neko-deps");

    /// <summary>ComfyUI가 앱이 깐 것인지 (연결해 둔 ComfyUI가 없으면 true)</summary>
    /// <remarks>
    /// 연결한 ComfyUI는 사용자 것이라 거기 이미 있는 노드는 패키지를 따지지도 고치지도 않음
    /// 빠진 것을 앱이 새로 넣을 때만 패키지를 같이 넣음 (이미 깔린 패키지는 버전을 묶어 두므로 안 바뀜)
    /// </remarks>
    private bool OwnsPython => string.IsNullOrWhiteSpace(settings.LinkedComfyRoot);

    /// <summary>파일은 받았는데 파이썬 패키지가 안 깔린 노드를 찾음</summary>
    /// <returns>고칠 구성요소들. 앱이 시작할 때 있으면 준비 창을 띄움 (연결된 ComfyUI는 사용자 것이라 안 봄)</returns>
    public IReadOnlyList<Component> NeedsRepair() =>
        !OwnsPython ? []
        : ComponentCatalog.All.Where(c => c.HasDeps && File.Exists(Resolve(c.Probe)) && !File.Exists(DepsMarker(c))).ToList();

    /// <summary>받을 대상인지 봄</summary>
    /// <returns>채색 전용은 채색을 켰을 때만, OCR 모델은 쓰는 엔진 것만 (원본 언어가 자동이면 중국어용도), 효과음 자리 찾기 모델은 Carrot 방식일 때만 true</returns>
    public bool IsWanted(Component c) => (!c.ColorOnly || settings.InstallColor) && (c.Ocr == null || settings.UsesOcr(c.Ocr)) && (!c.SfxOnly || settings.SfxFlowInUse);

    /// <summary>설치 안 된 구성요소 전부</summary>
    public IReadOnlyList<Component> Missing() =>
        ComponentCatalog.All.Where(c => !IsInstalled(c)).ToList();

    /// <summary>내장 기능에 필요한데 빠진 구성요소 (고르지 않은 글자 읽기 엔진의 모델은 뺌, 효과음 자리 찾기 모델은 작업이 받아서 뺌)</summary>
    public IReadOnlyList<Component> MissingEngine() =>
        ComponentCatalog.EngineComponents.Where(c => IsWanted(c) && !c.SfxOnly && !IsInstalled(c)).ToList();

    /// <summary>자동 감지일 때 그래픽카드 종류를 묻는 함수 (시험에서 nvidia-smi 대신 넣음)</summary>
    internal Func<string> DetectVendor = () => SystemCheck.DetectVendor().Vendor;

    /// <summary>ComfyUI 포터블을 어느 그래픽카드용 묶음으로 받을지 정함</summary>
    /// <param name="detectedVendor">같은 흐름의 점검이 이미 감지한 종류. null이면 여기서 감지</param>
    /// <returns>설정에서 고른 종류. 자동이면 넘긴 감지 결과, 그것도 없으면 새로 감지한 종류</returns>
    internal string ComfyVendor(string? detectedVendor) =>
        settings.GpuVendor != "auto" ? settings.GpuVendor : detectedVendor ?? DetectVendor();

    /// <summary>구성요소 하나를 설치함</summary>
    /// <param name="c">설치할 구성요소</param>
    /// <param name="progress">진행 상황을 받는 곳</param>
    /// <param name="detectedVendor">같은 흐름의 PC 점검이 이미 감지한 그래픽카드 종류. null이면 여기서 새로 물음 (설치기만 따로 쓸 때)</param>
    /// <remarks>
    /// 설치 창은 점검에 쓴 nvidia-smi 답으로 정한 종류를 넘김
    /// 따로 또 물으면 멈춘 nvidia-smi를 8초씩 두 번 기다리고 점검이 본 카드와 받는 묶음이 어긋날 수 있음
    /// </remarks>
    public async Task InstallAsync(Component c, IProgress<InstallProgress> progress, CancellationToken ct, string? detectedVendor = null)
    {
        Directory.CreateDirectory(settings.RuntimeRoot);
        // 연결한 폴더에 ComfyUI가 없으면 연결이 틀린 것 (RuntimeRoot에 받아도 앱은 연결한 쪽을 돌려서 안 쓰임)
        if (c.Id == ComponentCatalog.ComfyPortable.Id && !OwnsPython)
            throw new InvalidOperationException(Loc.F($"연결한 폴더에 ComfyUI가 없다냥: {settings.LinkedComfyRoot}\n설정 → 구성요소 → 기존 설치 연결의 경로를 고치거나 비워 줘냥."));
        // 패키지가 딸린 구성요소는 파일이 있으면 다시 안 받고 패키지만 깜
        // 연결한 ComfyUI에서는 앱이 지금 새로 넣는 것에만 패키지를 깜
        bool had = c.HasDeps && File.Exists(Resolve(c.Probe));
        bool installDeps = c.HasDeps && (OwnsPython || !had);
        switch (c.Kind)
        {
            case ComponentKind.File:
                if (!had) await DownloadAsync(c, Resolve(c.Target), progress, ct);
                if (installDeps) await InstallDepsAsync(c, progress, ct);
                break;

            case ComponentKind.ArchiveZip:
            {
                var tmp = Resolve($"tmp/{c.Id}.zip");
                bool unfinished = File.Exists(tmp);   // 다 받고 풀다 끊긴 zip — 다시 안 받고 마저 품
                if (!had || unfinished)
                {
                    if (!unfinished) await DownloadAsync(c, tmp, progress, ct);
                    progress.Report(new(c.Id, Loc.T("압축 푸는 중이다냥..."), 99, 0, 0));
                    try { ExtractZip(tmp, Resolve(c.Target), c.StripRootFolder); }
                    catch (InvalidDataException) { File.Delete(tmp); throw; }   // 깨진 zip은 지움 (남기면 다음에도 같은 자리에서 실패함)
                    File.Delete(tmp);
                }
                if (installDeps) await InstallDepsAsync(c, progress, ct);
                break;
            }

            case ComponentKind.Archive7z:
            {
                // ComfyUI 포터블은 그래픽카드 종류(GpuVendor, auto면 감지)에 맞는 묶음을 받음
                bool isComfy = c.Id == ComponentCatalog.ComfyPortable.Id;
                string vendor = "nvidia";
                if (isComfy)
                {
                    vendor = ComfyVendor(detectedVendor);
                    c = c with { Url = ComponentCatalog.ComfyPortableUrl(vendor) };
                }
                var amdDir = Resolve(ComponentCatalog.ComfyAmdDirName); var stdDir = Resolve(ComponentCatalog.ComfyDirName);
                // 풀어 두고 이름만 못 바꾼 AMD 폴더가 있으면(백신이 잡은 경우 등) 1.8GB를 다시 안 받고 이름 변경부터 함
                bool amdExtracted = isComfy && File.Exists(Path.Combine(amdDir, "ComfyUI", "main.py"));
                if (!amdExtracted)
                {
                    // 임시 파일 이름에 벤더를 넣음 (받다 만 NVIDIA .part에 AMD 묶음을 이어 붙이면 깨진 7z가 됨)
                    var tmp = Resolve(isComfy ? $"tmp/{c.Id}-{vendor}.7z" : $"tmp/{c.Id}.7z");
                    if (!File.Exists(tmp)) await DownloadAsync(c, tmp, progress, ct);   // 다 받고 풀다 멈췄으면 다시 안 받음
                    progress.Report(new(c.Id, Loc.T("압축 푸는 중이다냥... (수 분 걸린다냥)"), 99, 0, 0));
                    await Extract7zAsync(tmp, Resolve(c.Target), ct);
                    File.Delete(tmp);
                }
                // AMD 묶음은 ComfyUI_windows_portable_amd로 풀림 → 나머지 구성요소·실행 경로가 기대하는 이름으로 맞춤
                // 판정은 폴더 유무가 아니라 Probe(main.py)로 (받다 만 표준 폴더가 남으면 설치가 영원히 '필요'로 묶임)
                if (isComfy && Directory.Exists(amdDir) && !File.Exists(Resolve(c.Probe)))
                {
                    if (Directory.Exists(stdDir)) Directory.Delete(stdDir, true);
                    for (int attempt = 0; ; attempt++)
                    {
                        try { Directory.Move(amdDir, stdDir); break; }
                        catch (IOException) when (attempt < 5) { await Task.Delay(1000, ct); }   // 백신이 갓 풀린 파일을 잡고 있는 동안 재시도
                    }
                }
                break;
            }
        }
        RemoveObsolete(c);
        progress.Report(new(c.Id, Loc.T("완료"), 100, c.ApproxBytes, c.ApproxBytes));
    }

    /// <summary>프로그램을 돌려 끝날 때까지 기다리고 종료 코드와 출력(표준 출력 + 오류)을 돌려줌 (시험에서 pip 대신 넣음)</summary>
    internal Func<string, IReadOnlyList<string>, CancellationToken, Task<(int Exit, string Output)>> RunProcess = RunProcessAsync;

    /// <summary>입력: 실행 파일·인자 / 반환: 창 없이 출력을 받아 돌릴 시작 정보 — pip가 이 PC의 pip 설정 파일을 안 읽게 함</summary>
    internal static ProcessStartInfo StartInfo(string exe, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        // 파이썬을 따로 깔아 쓰는 PC의 pip.ini를 안 따름 (가상 환경 강제·사용자 설치·다른 색인이 내장 파이썬의 설치를 막음)
        psi.Environment["PIP_CONFIG_FILE"] = "nul";   // loc:none
        psi.StandardOutputEncoding = psi.StandardErrorEncoding = System.Text.Encoding.UTF8;
        return psi;
    }

    /// <summary>프로그램을 돌려 종료 코드와 출력을 모음 (취소하면 프로세스 트리를 끔)</summary>
    private static async Task<(int Exit, string Output)> RunProcessAsync(string exe, IReadOnlyList<string> args, CancellationToken ct)
    {
        using var p = Process.Start(StartInfo(exe, args))!;
        try
        {
            // 두 흐름을 같이 읽음 (하나만 읽으면 다른 쪽 버퍼가 차서 pip가 멈춤)
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, await stdout + await stderr);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    /// <summary>구성요소의 requirements.txt·패키지를 ComfyUI의 내장 파이썬에 설치하고 표식을 남김</summary>
    /// <remarks>이미 깔린 패키지는 지금 버전으로 묶음 (-c): 노드의 요구가 ComfyUI의 torch·numpy를 바꾸면 ComfyUI가 깨짐</remarks>
    private async Task InstallDepsAsync(Component c, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var python = Resolve($"{ComponentCatalog.ComfyDirName}/python_embeded/python.exe");
        if (!File.Exists(python))
            throw new FileNotFoundException(Loc.T("ComfyUI의 파이썬(python.exe)이 없다냥. 구성요소 설치 순서를 확인하라냥."), python);
        progress.Report(new(c.Id, Loc.T("파이썬 패키지 설치 중이다냥... (1~2분 걸린다냥)"), 99, 0, 0));

        // --isolated: 이 PC의 PIP_* 환경 변수를 안 따름 (설정 파일은 StartInfo가 막음)
        string[] pip = ["-s", "-m", "pip", "--isolated"];
        var (listExit, listed) = await RunProcess(python, [.. pip, "list", "--format=freeze", "--disable-pip-version-check"], ct);
        if (listExit != 0) throw DepsFailed(c, listExit, listed);
        var constraints = Resolve($"tmp/{c.Id}-constraints.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(constraints)!);
        // "이름==버전" 꼴만 씀 (경고 줄이나 "이름 @ file://…" 꼴은 제약 파일에서 오류가 남)
        List<string> pins = [.. listed.Split('\n').Select(l => l.Trim()).Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"^[A-Za-z0-9._-]+==\S+$"))];
        await File.WriteAllLinesAsync(constraints, pins, ct);

        string[] what = [.. c.Requirements != null ? new[] { "-r", Resolve(c.Requirements) } : [], .. c.PipPackages ?? []];
        string[] install = [.. pip, "install", "--disable-pip-version-check", "--no-warn-script-location", "-c", constraints, .. what];
        var (exit, output) = await RunProcess(python, install, ct);
        if (exit != 0)
        {
            // 깔린 것 전부를 묶으면 먼저 깔린 노드가 들인 패키지와 이 노드의 요구가 어긋날 때 못 풂 → ComfyUI가 쓰는 것만 묶어 한 번 더
            var comfy = Resolve($"{ComponentCatalog.ComfyDirName}/ComfyUI/requirements.txt");
            var core = CorePins(pins, File.Exists(comfy) ? await File.ReadAllLinesAsync(comfy, ct) : []);
            if (core.Count < pins.Count)
            {
                await File.WriteAllLinesAsync(constraints, core, ct);
                (exit, output) = await RunProcess(python, install, ct);
            }
        }
        if (exit != 0) throw DepsFailed(c, exit, output);
        File.Delete(constraints);

        // opencv-python(-headless)과 opencv-contrib-python은 같은 cv2 폴더에 풀려 나중에 깔린 쪽이 덮음
        // opencv-python이 뒤면 cv2.ximgproc이 사라져 LayerStyle이 안 뜸 → 둘 다 있으면 contrib를 맨 뒤에 다시 깜
        var (afterExit, after) = await RunProcess(python, [.. pip, "list", "--format=freeze", "--disable-pip-version-check"], ct);
        if (afterExit != 0) throw DepsFailed(c, afterExit, after);
        var installed = after.Split('\n').Select(l => l.Trim()).ToList();
        var contrib = installed.FirstOrDefault(l => l.StartsWith("opencv-contrib-python==", StringComparison.OrdinalIgnoreCase));
        if (contrib != null && installed.Any(l => l.StartsWith("opencv-python==", StringComparison.OrdinalIgnoreCase)
                                               || l.StartsWith("opencv-python-headless==", StringComparison.OrdinalIgnoreCase)))
        {
            var (fixExit, fixOut) = await RunProcess(python,
                [.. pip, "install", "--disable-pip-version-check", "--no-warn-script-location", "--force-reinstall", "--no-deps", contrib], ct);
            if (fixExit != 0) throw DepsFailed(c, fixExit, fixOut);
        }
        await File.WriteAllTextAsync(DepsMarker(c), DateTime.UtcNow.ToString("o"), ct);
    }

    /// <summary>입력: 깔린 패키지의 "이름==버전" 줄들·ComfyUI의 requirements.txt 줄들 / 반환: ComfyUI 자신이 쓰는 패키지의 줄만 (torch 묶음·numpy는 늘 남김)</summary>
    internal static List<string> CorePins(IEnumerable<string> pins, IEnumerable<string> comfyRequirements)
    {
        // 이름은 대소문자와 구분 기호(-_.)를 안 가림
        static string Name(string text) => System.Text.RegularExpressions.Regex.Replace(text, "[-_.]+", "-").ToLowerInvariant();
        HashSet<string> core = ["torch", "torchvision", "torchaudio", "numpy"];
        foreach (var line in comfyRequirements)
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*([A-Za-z0-9][A-Za-z0-9._-]*)");
            if (m.Success) core.Add(Name(m.Groups[1].Value));
        }
        return [.. pins.Where(p => core.Contains(Name(p[..p.IndexOf("==", StringComparison.Ordinal)])))];
    }

    /// <summary>패키지 설치 실패 예외를 만듦 (출력 끝 600자만 담음)</summary>
    private static InvalidOperationException DepsFailed(Component c, int exit, string output)
    {
        var tail = output.Trim();
        if (tail.Length > 600) tail = "…" + tail[^600..];
        return new InvalidOperationException(Loc.F($"{Loc.T(c.DisplayName)} 파이썬 패키지 설치 실패다냥 (exit {exit}): {tail}"));
    }

    /// <summary>이 구성요소가 대체한 옛 파일을 지움 (예: 만화판 LaMa를 깐 뒤 Carve lama_fp32.onnx 208MB)</summary>
    /// <remarks>
    /// 설치가 끝난 뒤에만 부르므로 실패해도 새 파일은 이미 있음. 삭제 실패(잠김 등)는 무시
    /// A/B용 NEKO_LAMA_MODEL이 가리키는 파일은 남김
    /// </remarks>
    private void RemoveObsolete(Component c)
    {
        var keep = Environment.GetEnvironmentVariable("NEKO_LAMA_MODEL");
        foreach (var rel in c.Obsolete ?? [])
        {
            var path = Resolve(rel);
            if (!string.IsNullOrEmpty(keep) && string.Equals(Path.GetFileName(path), keep, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 다음 설치 때 다시 시도됨 */ }
        }
    }

    /// <summary>요청을 보내고 응답 머리까지 받음 (시험에서 가짜 응답을 넣음)</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Send =
        (req, ct) => Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

    /// <summary>이 시간 동안 한 바이트도 안 오면 멈춘 연결로 보고 끊음 (HttpClient의 Timeout은 전체 시간이라 큰 파일엔 못 씀)</summary>
    internal TimeSpan IdleTimeout = TimeSpan.FromSeconds(60);
    /// <summary>끊긴 뒤 이어받기까지 기다리는 시간의 단위 (실패가 이어지면 그 횟수만큼 곱함)</summary>
    internal TimeSpan RetryDelay = TimeSpan.FromSeconds(3);
    /// <summary>한 바이트도 더 못 받은 채 이어받기를 되풀이하는 최대 횟수 (조금이라도 받았으면 다시 셈)</summary>
    internal const int MaxResumes = 5;

    /// <summary>서버가 주지 않겠다고 한 것(HTTP 오류·파일 대신 웹 페이지). 다시 보내도 같아서 이어받기를 안 함</summary>
    private sealed class DownloadRejectedException(string message) : HttpRequestException(message);

    /// <summary>구성요소 체계 밖의 묶음 받기 입구 (Codex 실행 파일) — DownloadAsync와 같음</summary>
    internal Task DownloadFileAsync(Component c, string dest, IProgress<InstallProgress> progress, CancellationToken ct) => DownloadAsync(c, dest, progress, ct);

    /// <summary>파일을 받아 dest에 둠 (끊기면 이어받고, 해시가 있으면 확인)</summary>
    /// <param name="dest">최종 저장 경로 (받는 동안은 .part)</param>
    private async Task DownloadAsync(Component c, string dest, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var part = dest + ".part";
        static long Size(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

        // 끊기거나 멈추면 받은 데서부터 스스로 이어받음
        for (int stuck = 0; ; )
        {
            long before = Size(part);
            try { await FetchAsync(c, part, progress, ct); break; }
            catch (Exception ex) when (ex is IOException or TimeoutException or HttpRequestException and not DownloadRejectedException)
            {
                stuck = Size(part) > before ? 0 : stuck + 1;
                if (stuck > MaxResumes) throw;
                progress.Report(new(c.Id, Loc.F($"연결이 끊겼다냥 — 이어받는 중 ({Math.Max(1, stuck)}/{MaxResumes})"), 0, 0, 0));
                await Task.Delay(RetryDelay * Math.Max(1, stuck), ct);
            }
        }

        // 해시가 적힌 구성요소는 받은 파일을 확인함 (남의 저장소 모델은 주소가 같아도 내용이 바뀌거나 깨질 수 있음)
        if (c.Sha256 is { Length: > 0 } expected)
        {
            progress.Report(new(c.Id, Loc.T("받은 파일 확인 중이다냥..."), 99, 0, 0));
            string actual;
            await using (var fs = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
                actual = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(fs, ct));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                File.Delete(ValidatorPath(part));
                throw new InvalidDataException(Loc.F($"{Loc.T(c.DisplayName)} 파일이 깨졌거나 배포본이 바뀌었다냥 (해시 불일치) — 다시 시도해 줘냥."));
            }
        }
        File.Move(part, dest, overwrite: true);
        try { File.Delete(ValidatorPath(part)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>받는 파일(.part) 옆에 그 판의 표(ETag·수정 시각)를 적어 두는 파일</summary>
    private static string ValidatorPath(string part) => part + ".tag";   // loc:none

    /// <summary>응답이 알린 판의 표를 적어 둠 (강한 ETag, 없으면 수정 시각 — 둘 다 없으면 옛 표를 지움). 못 써도 받기는 계속함</summary>
    private static void SaveValidator(string part, HttpResponseMessage resp)
    {
        try
        {
            string? line = resp.Headers.ETag is { IsWeak: false } tag ? "E " + tag.Tag   // loc:none
                : resp.Content.Headers.LastModified is { } modified ? "D " + modified.ToString("r", System.Globalization.CultureInfo.InvariantCulture) : null;   // loc:none
            if (line == null) File.Delete(ValidatorPath(part));
            else File.WriteAllText(ValidatorPath(part), line);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>적어 둔 판의 표를 이어받기 조건으로 읽음</summary>
    /// <returns>조건. 적어 둔 것이 없거나 못 읽으면 null (조건 없이 이어받음 — 전과 같음)</returns>
    private static RangeConditionHeaderValue? ReadValidator(string part)
    {
        try
        {
            if (!File.Exists(ValidatorPath(part))) return null;
            string line = File.ReadAllText(ValidatorPath(part)).Trim();
            if (line.StartsWith("E ", StringComparison.Ordinal) && EntityTagHeaderValue.TryParse(line[2..], out var tag) && !tag.IsWeak) return new RangeConditionHeaderValue(tag);   // loc:none
            if (line.StartsWith("D ", StringComparison.Ordinal)   // loc:none
                && DateTimeOffset.TryParseExact(line[2..], "r", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var modified))
                return new RangeConditionHeaderValue(modified);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>한 번의 요청으로 .part에 이어 받음</summary>
    /// <remarks>끝까지 받으면 돌아오고, 끊기면 IOException·HttpRequestException, 멈추면 TimeoutException을 던짐</remarks>
    private async Task FetchAsync(Component c, string part, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            // 게이트웨이 오류(502·503·504)는 잠깐 뒤 다시 보냄
            // (GitHub 릴리스 자산 주소가 간헐적으로 504를 줌. 한 번 실패로 설치 전체가 멈추지 않게)
            HttpResponseMessage resp;
            for (int attempt = 0; ; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, c.Url);
                if (c.UseCivitaiKey && !string.IsNullOrWhiteSpace(settings.CivitaiApiKey))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.CivitaiApiKey);
                if (existing > 0)
                {
                    req.Headers.Range = new RangeHeaderValue(existing, null);
                    // 받던 판이 그대로일 때만 이어 받음 (그사이 서버 파일이 바뀌었으면 서버가 통째로 다시 줌 — 두 판이 섞이지 않게)
                    if (ReadValidator(part) is { } sameFile) req.Headers.IfRange = sameFile;
                }

                idle.CancelAfter(IdleTimeout);
                resp = await Send(req, idle.Token);
                int code = (int)resp.StatusCode;
                if (code == 416 && existing > 0)
                {
                    // 받다 만 파일이 사실 다 받은 것(옮기기 직전에 앱이 꺼짐)이거나 서버 파일보다 크면 이어받기 범위가 비어 416이 남
                    // 지우고 처음부터 다시 받음 (그대로 두면 영원히 설치가 안 됨)
                    resp.Dispose();
                    try { File.Delete(part); File.Delete(ValidatorPath(part)); } catch (IOException) { }
                    existing = 0; attempt--;
                    continue;
                }
                if (code is not (502 or 503 or 504) || attempt >= 3) break;
                resp.Dispose();
                progress.Report(new(c.Id, Loc.F($"서버가 잠깐 응답하지 않는다냥 (HTTP {code}) — 다시 시도 {attempt + 1}/3"), 0, 0, 0));
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                await Task.Delay(TimeSpan.FromSeconds(4 * (attempt + 1)), ct);
            }
            using var respDispose = resp;
            if (existing > 0 && resp.StatusCode != System.Net.HttpStatusCode.PartialContent)
            {
                existing = 0; // 서버가 이어받기를 지원 안 함 → 처음부터
            }
            var civitaiHint = c.UseCivitaiKey ? Loc.T(" — civitai 로그인이 필요한 모델일 수 있다냥. 설정에서 civitai API 키를 넣어 줘냥.") : "";
            if (!resp.IsSuccessStatusCode)
            {
                var hint = (int)resp.StatusCode is 401 or 403 ? civitaiHint : "";
                throw new DownloadRejectedException(Loc.F($"{Loc.T(c.DisplayName)} 다운로드 실패다냥 (HTTP {(int)resp.StatusCode}){hint}"));
            }
            // 로그인이 필요한 모델은 200으로 로그인 페이지를 주기도 함 (모델 이름으로 저장하면 '설치됨'인데 못 씀)
            if (string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
                throw new DownloadRejectedException(Loc.F($"{Loc.T(c.DisplayName)} 다운로드 실패다냥 — 파일 대신 웹 페이지가 왔다냥{civitaiHint}"));

            if (existing == 0) SaveValidator(part, resp);   // 처음부터 받는 판의 표를 적어 둠 (이어받을 때 견줌)
            long? length = resp.Content.Headers.ContentLength;
            long total = (length ?? 0) + existing;
            if (total <= 0) total = c.ApproxBytes;

            long done = existing;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(part, existing > 0 ? FileMode.Append : FileMode.Create,
                                                  FileAccess.Write, FileShare.None, 1 << 20))
            {
                var buf = new byte[1 << 20];
                var lastReport = DateTime.MinValue;
                while (true)
                {
                    idle.CancelAfter(IdleTimeout);   // 읽을 때마다 다시 잼 (오는 동안은 안 끊음)
                    int n = await src.ReadAsync(buf, idle.Token);
                    if (n <= 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if ((DateTime.UtcNow - lastReport).TotalMilliseconds > 200)
                    {
                        lastReport = DateTime.UtcNow;
                        progress.Report(new(c.Id, $"{done / 1048576.0:n0} / {total / 1048576.0:n0} MB",
                                            total > 0 ? Math.Min(98, done * 100.0 / total) : 0, done, total));
                    }
                }
            }
            // 서버가 알린 길이보다 덜 오고 끝났으면 끊긴 것 (덜 받은 파일을 완성본으로 옮기지 않음)
            if (length is > 0 && done < existing + length.Value)
                throw new IOException(Loc.F($"{Loc.T(c.DisplayName)} — 받는 도중 연결이 끊겼다냥."));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(Loc.F($"{Loc.T(c.DisplayName)} — 서버가 {(int)IdleTimeout.TotalSeconds}초 동안 응답하지 않았다냥."));
        }
    }

    /// <summary>zip을 destDir에 품</summary>
    /// <param name="stripRoot">true면 최상위 폴더 한 겹(GitHub 소스 zip의 저장소-main/)을 벗김</param>
    /// <remarks>destDir 밖으로 풀리는 항목(../, 절대 경로)과 destDir 자신으로 풀리는 파일 항목(.)은 건너뜀 (zip-slip 방지)</remarks>
    internal static void ExtractZip(string zipPath, string destDir, bool stripRoot)
    {
        Directory.CreateDirectory(destDir);
        // 끝에 구분자를 붙여 비교함 (그냥 StartsWith면 destDir 이름으로 시작하는 형제 경로(../이름-evil/x.py)도 통과함)
        var root = Path.GetFullPath(destDir);
        if (!Path.EndsInDirectorySeparator(root)) root += Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (stripRoot)
            {
                var slash = name.IndexOf('/');
                if (slash < 0) continue; // 루트 폴더 자체
                name = name[(slash + 1)..];
            }
            if (name.Length == 0) continue;
            var target = Path.GetFullPath(Path.Combine(destDir, name.Replace('/', Path.DirectorySeparatorChar)));
            // zip-slip 방지. destDir 자신의 폴더 항목('./')은 GetFullPath가 끝 구분자를 남겨 root와 같아지므로 받음
            // destDir 자신으로 풀리는 파일 항목('.'·'sub/..')은 탈출 항목처럼 건너뜀
            // (받으면 ExtractToFile이 던져 설치가 통째로 멈추고 뒤 항목도 안 풀림)
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            if (name.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
            if (Directory.Exists(target)) continue;   // 이미 있는 폴더로 풀리는 파일 항목('js/.' 등)도 같은 이유로 건너뜀
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>7zr로 7z 압축을 destDir에 품</summary>
    private async Task Extract7zAsync(string archive, string destDir, CancellationToken ct)
    {
        var sevenZip = Resolve(ComponentCatalog.SevenZip.Target);
        if (!File.Exists(sevenZip))
            throw new FileNotFoundException(Loc.T("7zr.exe가 없다냥. 구성요소 설치 순서를 확인하라냥."), sevenZip);
        Directory.CreateDirectory(destDir);
        // 인자는 하나씩 넘김 (한 줄로 이으면 드라이브 뿌리(E:\)를 고른 경우 -o"E:\"의 끝 역슬래시가 따옴표를 먹어 7zr이 실패함)
        // 출력을 읽으며 기다리고 취소하면 끔 (안 읽으면 오류가 많을 때 7zr이 멈추고, 안 끄면 취소 뒤에도 뒤에서 계속 풂)
        var (exit, output) = await RunProcess(sevenZip, ["x", "-y", "-o" + destDir, archive], ct);
        if (exit == 0) return;
        var tail = output.Trim();
        if (tail.Length > 600) tail = "…" + tail[^600..];
        // 묶음이 깨졌으면 지움 (남기면 다음에도 다시 안 받고 같은 자리에서 실패함) — 공간 부족·잠긴 파일이면 남겨 다시 안 받게 함
        bool broken = BrokenArchiveSigns.Any(sign => output.Contains(sign, StringComparison.OrdinalIgnoreCase));
        if (broken) try { File.Delete(archive); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        throw new InvalidOperationException(broken
            ? Loc.F($"받은 압축 파일이 깨져 있어 지웠다냥 — 다시 누르면 새로 받는다냥 (exit {exit}): {tail}")
            : Loc.F($"7z 압축 해제 실패다냥 (exit {exit}): {tail}"));
    }

    /// <summary>7zr 출력에서 묶음 자체가 깨졌다는 글 (받다가 섞였거나 덜 받은 파일)</summary>
    private static readonly string[] BrokenArchiveSigns = ["as archive", "Data Error", "CRC Failed", "Unexpected end of", "Headers Error", "Unconfirmed start of archive"];   // loc:none
}
