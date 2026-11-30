using System.Diagnostics;

namespace NekoManga.Core.Comfy;

/// <summary>채색 엔진(ComfyUI)의 수명을 앱이 책임짐 (엔진은 헤드리스 서버, UI는 앱이 제공)</summary>
public static class EngineManager
{
    /// <summary>엔진이 응답하는지 (포트 기준, 앱이 띄웠든 사용자가 띄웠든 무관)</summary>
    /// <returns>응답하면 true</returns>
    public static async Task<bool> IsAliveAsync(AppSettings settings)
    {
        await using var server = new ComfyServer(settings);
        return await server.IsAliveAsync();
    }

    /// <summary>엔진을 켬 (이미 켜져 있으면 그대로)</summary>
    /// <remarks>KeepComfyWarm과 무관하게 Stop 전까지 살아남음 (서버를 고정함, ComfyServer.Pin)
    /// 앱이 끝나면 꺼짐 (ComfyServer.AppExiting). 기다리다 실패해도 깨어나는 중인 서버는 고정해 남김</remarks>
    public static Task StartAsync(AppSettings settings, IProgress<string>? status = null,
        CancellationToken ct = default) => StartAsync(new ComfyServer(settings), status, ct);

    /// <summary>StartAsync 본체 (시험이 가짜 장부의 서버를 넘김)</summary>
    internal static async Task StartAsync(ComfyServer server, IProgress<string>? status, CancellationToken ct)
    {
        await using (server)
        {
            // '엔진 켜기'는 명시적 행동이라 KeepComfyWarm=false여도 유지: 쥐기 전에 고정을 걸어 두면 놓을 때 그 서버에 고정이 남음
            // 이미 떠 있던 서버에 눌러도 같음. 앱이 닫히면 깨우는 중이어도 끔
            server.Pin();
            await server.EnsureRunningAsync(status, ct);
        }
    }

    /// <summary>이 앱(프로세스)의 작업이 지금 엔진을 쓰고 있는지 (본 작업, 다시 돌린 결과 창, 표지 색 뽑기)</summary>
    /// <remarks>쓰는 중에 Stop으로 끄면 그 작업이 연결 오류로 실패함 → 끄기 전에 보고 묻거나(설정 창의 끄기) 그만둠(자가 학습)
    /// 다른 NekoManga 프로세스의 작업과 브라우저에서 직접 쓰는 것은 모름 (장부가 프로세스 안에만 있음)</remarks>
    public static bool InUse => ComfyServer.Ledger.App.JobsUsing > 0;

    /// <summary>엔진을 끔: 이 앱의 ComfyRoot에서 뜬 python(main.py)을 찾아 종료함</summary>
    /// <returns>종료한 프로세스 수</returns>
    /// <remarks>다른 경로의 사용자 ComfyUI는 안 건드림 (ComfyRoot가 사용자의 ComfyUI를 가리키면 누가 띄웠든 꺼짐)
    /// 쓰는 작업이 있어도 끔 (명시적 행동), 물을지 그만둘지는 부르는 쪽이 InUse를 보고 정함</remarks>
    public static int Stop(AppSettings settings) => Stop(settings, ComfyServer.Ledger.App, KillPythons);

    /// <summary>Stop 본체 (시험이 가짜 장부와 가짜 '죽이기'를 넘겨 실제 python을 안 건드림)</summary>
    /// <returns>종료한 프로세스 수</returns>
    internal static int Stop(AppSettings settings, ComfyServer.Ledger ledger, Func<AppSettings, int> killPythons)
    {
        int killed = killPythons(settings);
        // 장부도 맞춤 (죽어 가는 cmd를 '깨어나는 중인 우리 서버'로 남기지 않게)
        ledger.EngineStopped();
        return killed;
    }

    /// <summary>ComfyRoot의 python_embeded에서 뜬 python 프로세스를 나무째 죽임</summary>
    /// <returns>죽인 프로세스 수</returns>
    private static int KillPythons(AppSettings settings)
    {
        int killed = 0;
        var rootPython = Path.GetFullPath(Path.Combine(settings.ComfyRoot, "python_embeded"));
        foreach (var p in Process.GetProcessesByName("python"))
        {
            try
            {
                var exe = p.MainModule?.FileName;
                if (exe != null && exe.StartsWith(rootPython, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    killed++;
                }
            }
            catch { /* 접근 못 하는 프로세스(다른 사용자 등)는 건너뜀 */ }
            finally { p.Dispose(); }
        }
        return killed;
    }

    /// <summary>설치된 모델 파일 이름 목록 (엔진 탭 드롭다운용, 폴더가 없으면 빈 목록)</summary>
    /// <param name="subdir">models 아래 폴더 이름</param>
    /// <returns>.safetensors·.ckpt 파일 이름</returns>
    public static IReadOnlyList<string> ListModels(AppSettings settings, string subdir)
    {
        var dir = Path.Combine(settings.ComfyRoot, "ComfyUI", "models", subdir);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir)
            .Where(f => f.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .Where(n => n != null)
            .Select(n => n!)
            .OrderBy(n => n)
            .ToList();
    }

    /// <summary>로컬 모델 파일을 엔진의 모델 폴더로 복사해 들여옴 (같은 이름이 있으면 그대로 둠)</summary>
    /// <param name="subdir">models 아래 폴더 이름</param>
    /// <returns>파일 이름</returns>
    public static string ImportModel(AppSettings settings, string subdir, string sourcePath)
    {
        var dir = Path.Combine(settings.ComfyRoot, "ComfyUI", "models", subdir);
        Directory.CreateDirectory(dir);
        var name = Path.GetFileName(sourcePath);
        var dest = Path.Combine(dir, name);
        if (!File.Exists(dest)) File.Copy(sourcePath, dest);
        return name;
    }

    /// <summary>URL에서 모델을 내려받아 모델 폴더에 넣음 (.part로 받다가 끝나면 교체)</summary>
    /// <param name="subdir">models 아래 폴더 이름</param>
    /// <param name="url">내려받을 주소 (civitai면 설정의 API 키를 Bearer로 보냄)</param>
    /// <returns>파일 이름</returns>
    public static async Task<string> DownloadModelAsync(AppSettings settings, string subdir, string url,
        IProgress<string>? status = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(settings.ComfyRoot, "ComfyUI", "models", subdir);
        Directory.CreateDirectory(dir);

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (url.Contains("civitai.com", StringComparison.OrdinalIgnoreCase)
            && settings.CivitaiApiKey.Trim().Length > 0)
            req.Headers.Authorization = new("Bearer", settings.CivitaiApiKey.Trim());

        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        // 파일명: Content-Disposition 우선, 없으면 URL 마지막 조각
        var name = resp.Content.Headers.ContentDisposition?.FileNameStar
                   ?? resp.Content.Headers.ContentDisposition?.FileName?.Trim('"');
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(new Uri(url).LocalPath);
        if (string.IsNullOrWhiteSpace(name) || !name.Contains('.')) name = "model.safetensors";

        var dest = Path.Combine(dir, name);
        var part = dest + ".part";
        long total = resp.Content.Headers.ContentLength ?? -1;

        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(part))
        {
            var buf = new byte[1 << 20];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) status?.Report(Loc.F($"받는 중이다냥... {done * 100 / total}% ({done / 1048576}MB)"));
                else status?.Report(Loc.F($"받는 중이다냥... {done / 1048576}MB"));
            }
        }
        File.Move(part, dest, overwrite: true);
        return name;
    }
}
