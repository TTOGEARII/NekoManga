using System.Diagnostics;

namespace NekoManga.Core.Comfy;

/// <summary>ComfyUI portable을 헤드리스(API 서버만)로 띄우고 내림 (이미 떠 있으면 그대로 씀)</summary>
/// <remarks>서버는 포트마다 하나를 앱 안의 모든 사용자(본 작업·결과 창·표지 색)가 같이 씀
/// 쥐기는 EnsureRunningAsync, 놓기는 Release
/// 마지막 사용자가 놓으면 KeepComfyWarm=false인 서버는 끄고, 켜 두는 서버는 모델만 내림
/// 쥔 채 쉬어도 이 앱이 일을 안 시킨 지 한도가 지나면 모델을 내림 (결과 창은 닫힐 때까지 쥠)
/// 앱이 끝나면 NekoManga가 띄운 서버는 모두 끔 (AppExiting), 사용자가 따로 띄운 서버는 그대로
/// 장부는 프로세스 안에만 있고 다른 NekoManga와는 띄우기·끝날 때 끄기만 맞춤 (StartFile)
/// 한계: 프로세스 사이에는 누가 쓰는 중인지 안 셈 (기본 설정에선 안 일어남)
/// → 띄운 쪽이 KeepComfyWarm=false면 합류한 쪽 작업 중에도 끌 수 있음</remarks>
public class ComfyServer(AppSettings settings) : IAsyncDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly Ledger _ledger = Ledger.App;

    /// <summary>시험용: 프로세스·HTTP 대신 가짜를 넣은 장부로 공유·놓기 규칙만 봄</summary>
    internal ComfyServer(AppSettings s, Ledger ledger) : this(s) => _ledger = ledger;

    public string BaseUrl => $"http://127.0.0.1:{settings.ComfyPort}";
    /// <summary>이 포트의 서버를 이 앱이 띄웠고 아직 살아 있는지 (사용자가 띄운 서버는 false)</summary>
    public bool WeStartedIt => _ledger.IsOurs(settings.ComfyPort);

    /// <summary>엔진의 로그·기동 기록을 두는 폴더 (%AppData%\NekoManga, NEKO_SETTINGS와 무관)</summary>
    /// <remarks>진단용: NEKO_COMFY_STATE에 폴더를 주면 그 폴더를 씀 (사용자의 엔진을 안 건드리고 가짜 엔진으로 수명을 볼 때)
    /// 로그·기록이 포트와 상관없이 하나라, 안 바꾸면 끝나는 진단 앱이 기록에 적힌 사용자의 엔진을 끔</remarks>
    private static string StateDir => Environment.GetEnvironmentVariable("NEKO_COMFY_STATE") is { Length: > 0 } dir
        ? Path.GetFullPath(dir)   // 상대 경로면 기록과 로그가 서로 다른 곳을 가리켜서 절대 경로로 바꿈
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NekoManga");

    /// <summary>ComfyUI의 stdout/stderr 로그 (노드 오류의 트레이스백이 남음)</summary>
    public static string LogPath => Path.Combine(StateDir, "comfy.log");

    /// <summary>프로세스 사이의 기동 기록(StartFile) 경로 (로그 옆, 포트와 상관없이 하나)</summary>
    internal static string StartRecordPath => Path.Combine(StateDir, "comfy.start");

    private static string WakingText => Loc.T("엔진 깨우는 중이다냥... (첫 시작은 1~2분)");

    /// <summary>서버가 응답하는지</summary>
    /// <returns>응답하면 true</returns>
    public Task<bool> IsAliveAsync() => _ledger.IsAliveAsync(BaseUrl);

    /// <summary>서버가 안 떠 있으면 띄우고 응답할 때까지 기다림</summary>
    /// <remarks>이 인스턴스가 쓰기 시작한 것으로 셈 (다 쓰면 Release)</remarks>
    public async Task EnsureRunningAsync(IProgress<string>? status = null, CancellationToken ct = default)
    {
        int port = settings.ComfyPort;
        var baseUrl = $"http://127.0.0.1:{port}";
        // 먼저 쥠 (보고 나서 쥐면 그사이 마지막 사용자가 놓아 서버가 꺼질 수 있음)
        _ledger.Hold(this, port, settings.KeepComfyWarm);
        if (await _ledger.IsAliveAsync(baseUrl)) return;

        var root = settings.ComfyRoot;
        var python = Path.Combine(root, "python_embeded", "python.exe");
        var main = Path.Combine(root, "ComfyUI", "main.py");
        if (!File.Exists(python) || !File.Exists(main))
            throw new FileNotFoundException(Loc.T("ComfyUI가 없다냥. 설정 → 구성요소에서 설치해 줘냥."), main);

        status?.Report(WakingText);

        // 한 포트에 서버는 하나: 다른 사용자가 띄우는 중이면 기다렸다가 그것을 씀
        // 둘 다 띄우면 늦은 cmd가 comfy.log를 못 열어 exit 1로 죽고, 죽은 쪽이 장부에 적히면 산 서버를 못 끔
        var gate = _ledger.StartGate(port);
        var asked = DateTime.UtcNow;   // 한도는 관문 앞 대기 시간부터 셈 (응답 없는 서버를 여럿이 차례로 기다리지 않게)
        await gate.WaitAsync(ct);
        try
        {
            if (await _ledger.IsAliveAsync(baseUrl)) return;   // 기다리는 사이 다른 사용자가 띄웠을 수 있음

            // 우리 서버가 아직 깨어나는 중이면 새로 안 띄우고 기다림 (죽었을 때만 새로 띄움)
            var proc = _ledger.LiveProc(port);
            bool ours = proc != null;   // false면 남이 띄운 서버: 기다리기만 하고 안 끔
            var deadline = asked + _ledger.StartLimit;
            bool toldWaitingForOther = false;   // 상태 문구가 '다른 NekoManga가 깨우는 중'으로 바뀐 상태
            while (true)
            {
                if (proc == null)   // 기다릴 서버가 아직 없음
                {
                    // 출력은 cmd로 로그 파일에 리다이렉트함 (RedirectStandardOutput 파이프는 안 됨)
                    // 앱이 끝나면 남은 서버의 stdout 파이프가 끊겨, 재사용 시 KSampler가 "[Errno 22] Invalid argument"로 터짐
                    var extraArgs = string.IsNullOrWhiteSpace(settings.ComfyExtraArgs) ? "" : " " + settings.ComfyExtraArgs.Trim();
                    var cmdline = $"\"{python}\" -s \"{main}\" --port {port} --disable-auto-launch{extraArgs}";
                    // 띄우기는 프로세스 사이에서도 한 번에 하나 (ClaimAsync): 다른 프로세스가 깨우는 중인 서버가 있으면 그것을 기다림
                    var claim = await _ledger.ClaimAsync(port, new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c \"{cmdline} > \"{LogPath}\" 2>&1\"",
                        WorkingDirectory = root,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        // 파일 출력은 cp949 등이라 노드가 이모지를 찍으면 UnicodeEncodeError로 로드 실패 → UTF-8로 고정
                        Environment = { ["PYTHONIOENCODING"] = "utf-8" },
                    }, ct);
                    // 다른 포트의 서버가 살아 있으면 이 포트로는 못 띄움 (그 서버가 comfy.log를 쥠) → 바로 알림
                    if (claim.Port != port)
                        throw new InvalidOperationException(
                            Loc.F($"포트 {claim.Port}에 띄운 ComfyUI가 돌고 있어 포트 {port}로는 하나 더 못 띄운다냥 — 앱이 띄우는 ComfyUI는 한 번에 하나다냥. ") +
                            Loc.F($"설정 → 엔진 → 고급 옵션의 포트를 {claim.Port}로 맞춰 줘냥. 바꾸려면 포트가 {claim.Port}인 채로 엔진을 끈 뒤 바꾸라냥."));
                    proc = claim.Proc;
                    ours = claim.Ours;
                    if (ours)
                    {
                        _ledger.Started(port, proc);   // 바로 적음 (기다리다 실패해도 다음 사용자가 기다리고 마지막 사용자가 끌 수 있게)
                        deadline = DateTime.UtcNow + _ledger.StartLimit;   // 새로 띄웠으니 한도도 지금부터
                        // 남의 서버가 죽어 우리가 띄운 경우 상태 문구를 되돌림
                        if (toldWaitingForOther) status?.Report(WakingText);
                        toldWaitingForOther = false;
                    }
                    else
                    {
                        status?.Report(Loc.T("다른 NekoManga가 깨우는 엔진을 기다리는 중이다냥..."));   // 한도는 그대로 (남의 서버라고 더 오래 기다리지 않음)
                        toldWaitingForOther = true;
                    }
                }
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException(ours
                        ? Loc.T("ComfyUI 서버가 제한 시간 안에 응답하지 않았다냥.")
                        // 남의 서버를 한도까지 기다린 경우: 기다린 대상과 볼 곳을 알림
                        // 로그 진단(DiagnoseComfyLog)은 못 붙임: 산 서버가 쥔 comfy.log는 FileShare.ReadWrite로 열어야 읽힘
                        : Loc.T("다른 NekoManga가 깨우던 엔진이 제한 시간 안에 응답하지 않았다냥 — 아직 깨는 중이거나 멈췄을 수 있다냥. ") +
                          Loc.F($"조금 뒤 다시 해 보고, 계속 그러면 설정 → 엔진의 [끄기]로 끈 뒤 다시 하라냥. 로그: {LogPath}"));
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited)
                {
                    // 다른 프로세스가 띄우던 서버가 죽음 → 이제 띄울 수 있으니 처음부터 다시 봄
                    if (!ours) { proc = null; continue; }
                    // 흔한 원인(드라이버·VC++ 런타임·VRAM)은 로그에서 읽어 할 일을 알려 줌
                    var hint = Runtime.SystemCheck.DiagnoseComfyLog(LogPath, settings.GpuVendor);
                    throw new InvalidOperationException(
                        Loc.F($"ComfyUI가 시작하자마자 꺼졌다냥 (exit {proc.ExitCode}). ") + (hint != null ? hint + " " : "") + Loc.F($"로그: {LogPath}"));
                }
                if (await _ledger.IsAliveAsync(baseUrl)) return;
                await Task.Delay(_ledger.Poll, ct);
            }
        }
        finally { gate.Release(); }
    }

    /// <summary>'엔진 켜기'용: 이 인스턴스가 쥔 서버를 EngineManager.Stop 전까지 둠 (KeepComfyWarm과 무관)</summary>
    /// <remarks>EnsureRunningAsync 전에 부름 (기다리다 실패했어도 놓을 때 고정이 남음)</remarks>
    internal void Pin() => _ledger.Pin(this);

    /// <summary>NekoManga 프로세스가 끝남: 이 프로세스와 먼저 끝난 NekoManga가 띄운 서버를 끔</summary>
    /// <param name="force">true면 다른 NekoManga가 떠 있어도 끔 (앱을 지울 때, 지운 뒤엔 꺼 줄 쪽이 없음)</param>
    /// <remarks>KeepComfyWarm·'엔진 켜기' 고정·작업이 안 놓은 것과 상관없이 끔 (닫으면 Release가 돌기 전에 프로세스가 끝남)
    /// 먼저 끝난 쪽이 남긴 서버는 기동 기록으로 찾음. 사용자가 따로 띄운 ComfyUI는 그대로
    /// 다른 NekoManga가 떠 있으면 아무것도 안 끔 (Ledger.AppExiting). 꺼지기를 기다리지 않음 (종료를 늦추지 않게)
    /// 여러 번 불러도 됨</remarks>
    public static void AppExiting(bool force = false)
    {
        // 제 표지를 먼저 내리고 남을 봄 (같이 끝나는 다른 NekoManga가 서로 '떠 있다'고 세지 않게)
        AppPresence.Leave();
        Ledger.App.AppExiting(othersRunning: !force && AppPresence.OthersPresent());
    }

    /// <summary>NekoManga 프로세스가 떴음을 알림 (진입점 Program.Main이 맨 먼저 부름)</summary>
    /// <remarks>다른 NekoManga가 끝날 때 이 표지를 보고 엔진을 남겨 둠
    /// 안 부르는 프로세스(엔진을 안 쓰는 도구)는 안 셈</remarks>
    public static void AppRunning() => AppPresence.Announce();

    // 표지의 범위는 엔진 기록 폴더 (NEKO_COMFY_STATE로 따로 쓰는 진단 실행과 사용자의 앱은 서로 안 셈)
    private static readonly Presence AppPresence = new(
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(StateDir.ToUpperInvariant())))[..16]);

    /// <summary>이 인스턴스의 사용을 놓음 (여러 번 불러도 한 번만 놓음)</summary>
    /// <remarks>놓은 뒤에도 EnsureRunningAsync로 다시 쥘 수 있음
    /// 마지막 사용자가 놓았고 KeepComfyWarm=false이며 고정이 아니면 이 앱이 띄운 서버를 끔 (사용자가 띄운 서버는 안 끔)
    /// 안 끄는 서버는 마지막 작업이 놓았을 때 모델을 내리게 함 (UnloadWhenIdle)</remarks>
    public void Release() => _ledger.Release(this, settings.KeepComfyWarm);

    /// <summary>사용을 놓음 (Release)</summary>
    public ValueTask DisposeAsync()
    {
        Release();
        return ValueTask.CompletedTask;
    }

    /// <summary>서버가 /system_stats에 응답하는지</summary>
    private static async Task<bool> PingAsync(string baseUrl)
    {
        try
        {
            using var r = await Http.GetAsync($"{baseUrl}/system_stats");
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>로그 폴더를 만들고 cmd를 띄움 (python 출력은 cmd가 로그 파일로 보냄)</summary>
    private static IServerProcess StartCmd(ProcessStartInfo psi)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        return new CmdProcess(Process.Start(psi)!);
    }

    /// <summary>켜 둔 서버의 모델(RAM·VRAM 수 GB)을 내리게 함 (마지막 작업이 놓았을 때, 기다리지 않음)</summary>
    /// <param name="stillIdle">false가 되면(그사이 누가 쥠) 그만둠</param>
    /// <remarks>유예(UnloadGrace) 뒤 줄이 비면 보냄 (곧 이어지는 작업이 모델을 다시 읽지 않게)</remarks>
    private static void UnloadWhenIdle(int port, Func<bool> stillIdle) =>
        _ = Task.Run(() => new ComfyClient($"http://127.0.0.1:{port}").UnloadModelsAsync(stillIdle));

    /// <summary>서버를 쥔 채 쉬면 IdleLimit 뒤 모델을 내리게 지켜봄</summary>
    /// <param name="held">false가 되면 그만둠</param>
    /// <remarks>결과 창은 닫힐 때까지 서버를 쥐어서 놓을 때의 요청(UnloadWhenIdle)만으로는 모델이 남음</remarks>
    private static void UnloadWhenQuiet(int port, Func<bool> held) =>
        _ = Task.Run(() => new ComfyClient($"http://127.0.0.1:{port}").UnloadWhenQuietAsync(held));

    /// <summary>'이 NekoManga가 떠 있다'는 표지 (프로세스마다 이름 있는 커널 객체 하나, 이름에 범위와 pid)</summary>
    /// <param name="scope">표지의 범위 (엔진 기록 폴더)</param>
    /// <remarks>프로세스가 죽으면 OS가 치워서 낡은 표지가 안 남음
    /// 끝나는 앱은 제 표지를 먼저 내리고 남의 표지를 봄 (둘을 한꺼번에 닫아도 하나는 혼자임을 알고 엔진을 끔)
    /// 표지를 모르는 옛 버전은 못 셈 → 옛 버전과 같이 띄우고 새 버전을 닫으면 엔진이 꺼짐</remarks>
    internal sealed class Presence(string scope)
    {
        private Mutex? _mine;   // 이름만 만들고 쥐지 않음 (다른 프로세스는 있는지만 봄)

        /// <summary>pid의 표지 이름 (이름 있는 커널 객체)</summary>
        private string Name(int pid) => $@"Local\NekoManga.alive.{scope}.{pid}";

        /// <summary>이 프로세스가 떠 있다고 알림</summary>
        /// <param name="pid">시험에서 다른 앱 자리에 세울 프로세스의 pid</param>
        public void Announce(int? pid = null)
        {
            try { _mine ??= new Mutex(false, Name(pid ?? Environment.ProcessId)); }
            catch { /* 못 알리면 세어지지 않을 뿐 */ }
        }

        /// <summary>표지를 내림</summary>
        public void Leave()
        {
            try { _mine?.Dispose(); }
            catch { }
            _mine = null;
        }

        /// <summary>표지를 든 다른 프로세스가 있는지 (살아 있는 프로세스의 표지만 셈)</summary>
        /// <param name="self">시험에서 제 pid 대신 줄 값</param>
        /// <returns>있으면 true (못 보면 없는 것으로 쳐서 엔진을 끄는 쪽으로)</returns>
        public bool OthersPresent(int? self = null)
        {
            int me = self ?? Environment.ProcessId;
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch { return false; }
            try
            {
                foreach (var p in all)
                {
                    if (p.Id == me) continue;
                    try
                    {
                        if (!Mutex.TryOpenExisting(Name(p.Id), out var theirs)) continue;
                        theirs.Dispose();
                        return true;
                    }
                    catch { }
                }
                return false;
            }
            finally { foreach (var p in all) p.Dispose(); }
        }
    }

    /// <summary>이 앱이 띄운 서버 프로세스 (cmd → python), 시험에서는 가짜를 넣음</summary>
    internal interface IServerProcess
    {
        bool HasExited { get; }
        int ExitCode { get; }
        /// <summary>프로세스 나무째 죽임</summary>
        void Kill();
    }

    /// <summary>이 앱이 띄운 cmd 프로세스</summary>
    internal sealed class CmdProcess(Process p) : IServerProcess
    {
        public bool HasExited => p.HasExited;
        public int ExitCode => p.ExitCode;
        public void Kill() => p.Kill(entireProcessTree: true);
        public int Id => p.Id;
        /// <summary>프로세스 시작 시각 (UTC ticks), pid와 함께 적어 두면 pid 재사용에 안 속음</summary>
        public long StartedUtc => p.StartTime.ToUniversalTime().Ticks;
    }

    /// <summary>다른 NekoManga가 띄운 서버(cmd): 살아 있는지만 봄</summary>
    /// <remarks>기다리는 쪽은 안 끔 (끄는 것은 앱이 끝날 때의 StartFile.StopLive뿐)</remarks>
    private sealed class WatchedProcess(Process p) : IServerProcess
    {
        public bool HasExited { get { try { return p.HasExited; } catch { return true; } } }
        public int ExitCode => 0;
        public void Kill() { }   // 남의 서버라 끄지 않음
    }

    /// <summary>ClaimAsync의 답: 기다릴 서버 프로세스와 포트 (Ours=false면 다른 프로세스가 먼저 띄운 것)</summary>
    internal readonly record struct Claimed(int Port, IServerProcess Proc, bool Ours);

    /// <summary>프로세스 사이의 기동 조율 (시험에서는 가짜를 넣음)</summary>
    internal interface IStartBoard
    {
        /// <summary>서버 하나만 띄움: 산 서버가 있으면(깨어나는 중이어도) 그것을, 없으면 띄워서 기록하고 돌려줌</summary>
        Task<Claimed> ClaimAsync(int port, Func<IServerProcess> launch, CancellationToken ct);

        /// <summary>앱이 끝남: 적힌 서버가 살아 있으면 끔 (cmd와 그 아래 python까지)</summary>
        /// <remarks>이 프로세스가 안 띄운 NekoManga의 서버를 끄는 길은 이것뿐</remarks>
        void StopLive();
    }

    /// <summary>프로세스 사이의 기동 기록: 파일 하나(StartRecordPath)에 "포트 cmd의 pid 시작 시각"을 적음</summary>
    /// <remarks>죽은 프로세스가 잠금을 안 남기게 한 장치 둘
    /// ① 관문은 이 파일을 혼자 여는 것 (FileShare.None): 쥔 프로세스가 죽으면 OS가 핸들을 닫음
    /// ② 적힌 cmd가 지금 살아 있을 때만 기록을 믿음 (pid + 시작 시각): 서버가 죽으면 기록이 저절로 낡음
    /// 이 기록을 모르는 옛 버전이 띄운 서버는 못 알아봄
    /// 앱이 끝날 때 이 기록으로 먼저 끝난 NekoManga의 서버를 끔 (StopLive), 사용자가 띄운 ComfyUI는 안 건드림
    /// 한계: 기록에 ComfyRoot가 없어서 포트는 같고 ComfyRoot가 다른 두 프로세스는 한 서버에 합류함 (개발용 구성)
    /// → 폴더가 다른 쪽은 결과 그림을 못 찾음</remarks>
    internal sealed class StartFile(string path) : IStartBoard
    {
        /// <summary>기록을 혼자 열어 산 서버가 적혀 있으면 그것을, 없으면 띄워서 적음</summary>
        /// <returns>기다릴 서버 (Ours=false면 남이 띄운 것)</returns>
        public async Task<Claimed> ClaimAsync(int port, Func<IServerProcess> launch, CancellationToken ct)
        {
            using var file = await OpenAloneAsync(ct);
            // 기록에 산 서버가 있으면 띄우지 않고 그것을 돌려줌
            if (file != null && ReadLive(file) is { } live) return new Claimed(live.Port, new WatchedProcess(live.Proc), false);
            // 없으면 띄워서 적음 (파일을 못 열었으면 적지 않고 띄우기만 함)
            var proc = launch();
            if (file != null) Write(file, port, proc);
            return new Claimed(port, proc, true);
        }

        /// <summary>적힌 서버(cmd)가 살아 있으면 프로세스 나무째로 끔 (메모리를 쥔 것은 아래의 python)</summary>
        /// <remarks>끝나는 길이라 오래 안 기다림 (파일을 쥔 쪽이 있으면 0.5초까지만 다시 열고, 기록이 없으면 만들지 않음)</remarks>
        public void StopLive()
        {
            using var file = OpenAlone(TimeSpan.FromMilliseconds(500));
            if (file == null || ReadLive(file) is not { } live) return;
            using (live.Proc)
            {
                try { live.Proc.Kill(entireProcessTree: true); }
                catch { /* 그사이 끝났거나 권한이 다름 (관리자로 띄운 앱의 서버) */ }
            }
        }

        /// <summary>기록 파일을 혼자 엶</summary>
        /// <param name="patience">다른 프로세스가 쥐고 있을 때 다시 시도하는 한도</param>
        /// <returns>기록이 없거나 한도까지 못 열면 null</returns>
        private FileStream? OpenAlone(TimeSpan patience)
        {
            var giveUp = DateTime.UtcNow + patience;
            while (true)
            {
                try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }   // 기록이 없으면 null
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow >= giveUp) return null;
                }
                Thread.Sleep(30);
            }
        }

        /// <summary>기록 파일을 혼자 엶 (다른 프로세스가 쥐고 있으면 놓을 때까지 다시 시도)</summary>
        /// <returns>5초가 지나도 못 열면 null (권한·백신 등이라 조율 없이 띄움)</returns>
        private async Task<FileStream?> OpenAloneAsync(CancellationToken ct)
        {
            var giveUp = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (true)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow >= giveUp) return null;
                }
                await Task.Delay(30, ct);
            }
        }

        /// <summary>적힌 서버(cmd)가 살아 있으면 그 포트와 프로세스를 읽음</summary>
        /// <returns>낡은 기록(읽기 실패·pid 없음·시작 시각이 다름)이면 null</returns>
        /// <remarks>StopLive도 이 판정을 씀: 시작 시각까지 맞아야 그 서버 (pid만 보고 끄면 남의 프로그램을 죽임)</remarks>
        private static (int Port, Process Proc)? ReadLive(FileStream f)
        {
            try
            {
                var buf = new byte[Math.Min(f.Length, 64)];
                f.Position = 0;
                f.ReadExactly(buf);
                var parts = System.Text.Encoding.ASCII.GetString(buf).Split(' ');
                if (parts.Length != 3 || !int.TryParse(parts[0], out var port) || !int.TryParse(parts[1], out var pid) || !long.TryParse(parts[2], out var started)) return null;
                var p = Process.GetProcessById(pid);   // 없는 pid면 ArgumentException
                if (p.HasExited || p.StartTime.ToUniversalTime().Ticks != started) { p.Dispose(); return null; }
                return (port, p);
            }
            catch { return null; }   // 권한이 달라 못 보는 프로세스도 여기 (알아보지 못하면 새로 띄움)
        }

        /// <summary>기록 파일에 "포트 pid 시작시각"을 적음</summary>
        private static void Write(FileStream f, int port, IServerProcess proc)
        {
            try
            {
                if (proc is not CmdProcess cmd) return;
                f.SetLength(0);
                f.Position = 0;
                f.Write(System.Text.Encoding.ASCII.GetBytes($"{port} {cmd.Id} {cmd.StartedUtc}"));
            }
            catch { /* 못 적으면 다른 프로세스가 이 서버를 못 알아볼 뿐 */ }
        }
    }

    /// <summary>이 앱 프로세스 안의 ComfyUI 서버 장부 (포트마다 사용자 수·띄운 서버·'엔진 켜기' 고정)</summary>
    /// <param name="board">프로세스 사이의 기동 기록 (없으면 조율 없이 띄움)</param>
    /// <param name="unload">켜 둔 서버에 모델을 내리라는 요청 (포트, 아직 아무도 안 쓰는지)</param>
    /// <param name="quiet">쥔 채 쉬는 서버를 지켜보는 요청 (포트, 아직 쥐고 있는지)</param>
    /// <remarks>러너·도우미마다 ComfyServer가 따로여도 장부는 하나(App)라 마지막 사용자를 앎
    /// 러너가 여러 스레드(Task.Run)에서 도니 잠금 안에서만 고침. 시험은 프로세스·HTTP 대신 가짜를 넣은 장부로 규칙만 봄</remarks>
    internal sealed class Ledger(Func<string, Task<bool>> isAlive, Func<ProcessStartInfo, IServerProcess> launch, TimeSpan? poll = null, TimeSpan? startLimit = null,
        IStartBoard? board = null, Action<int, Func<bool>>? unload = null, Action<int, Func<bool>>? quiet = null)
    {
        public static readonly Ledger App = new(PingAsync, StartCmd, board: new StartFile(StartRecordPath), unload: UnloadWhenIdle, quiet: UnloadWhenQuiet);

        private sealed class Slot
        {
            public int Users;
            public int Holds;              // 지금까지 쥔 횟수 (유예 중·지켜보는 중에 새로 쥔 쪽이 있는지 가림)
            public IServerProcess? Proc;   // 이 앱이 띄운 서버 (사용자가 띄웠거나 남이 남긴 서버면 null)
            public bool Pinned;            // '엔진 켜기'로 켬 (다 놓아도 EngineManager.Stop 전까지 둠, 앱이 끝나면 끔)
            public readonly SemaphoreSlim StartGate = new(1, 1);
        }

        private readonly object _lock = new();
        private readonly Dictionary<int, Slot> _slots = [];
        private readonly Dictionary<object, int> _holders = [];   // 사용을 쥔 인스턴스 → 포트 (인스턴스당 한 번만 셈)
        private readonly HashSet<object> _pinners = [];           // '엔진 켜기' 인스턴스 (쥔 동안 그 서버를 고정으로 봄, 놓을 때 고정을 남김)
        private bool _appExited;                                  // 앱이 끝나며 서버를 껐음 (그 뒤에 적히는 서버도 바로 끔)

        /// <summary>띄운 서버의 응답을 다시 보는 간격</summary>
        public TimeSpan Poll { get; } = poll ?? TimeSpan.FromMilliseconds(1500);
        /// <summary>서버를 띄운(또는 깨어나는 중인 서버를 기다리기 시작한) 뒤 응답을 기다리는 한도</summary>
        public TimeSpan StartLimit { get; } = startLimit ?? TimeSpan.FromMinutes(4);

        /// <summary>서버가 응답하는지</summary>
        public Task<bool> IsAliveAsync(string baseUrl) => isAlive(baseUrl);

        /// <summary>port에 서버를 띄움 (프로세스 사이에서도 한 번에 하나만, IStartBoard)</summary>
        /// <returns>산 서버가 있으면 그것 (Ours=false, Port는 그 서버의 것), 없으면 새로 띄운 것</returns>
        /// <remarks>기동 기록이 없는 장부(시험)는 그냥 띄움</remarks>
        public Task<Claimed> ClaimAsync(int port, ProcessStartInfo psi, CancellationToken ct) =>
            board == null ? Task.FromResult(new Claimed(port, Launch(port, psi), true)) : board.ClaimAsync(port, () => Launch(port, psi), ct);

        /// <summary>서버를 띄우고 장부에 적음 (AppExiting과 같은 잠금 안에서)</summary>
        /// <remarks>끝난 뒤에는 안 띄우고, 띄우는 중에 끝내기가 오면 끝내기가 기다렸다가 그 서버를 끔 (엔진이 남는 것을 막음)
        /// 기록 파일을 쥔 채 이 잠금을 기다려도 교착이 안 남 (끝내기는 0.5초 뒤 물러남, StopLive)</remarks>
        private IServerProcess Launch(int port, ProcessStartInfo psi)
        {
            lock (_lock)
            {
                if (_appExited) throw new OperationCanceledException();   // 앱이 끝나는 중 (띄우면 꺼 줄 사람이 없음)
                var proc = launch(psi);
                SlotOf(port).Proc = proc;
                return proc;
            }
        }

        /// <summary>user가 port의 서버를 쓰기 시작함 (이미 쥐었으면 그대로, 다른 포트를 쥐었으면 그쪽은 놓음)</summary>
        /// <param name="user">사용자 (ComfyServer 인스턴스)</param>
        public void Hold(object user, int port, bool keepWarm)
        {
            lock (_lock)
            {
                if (_holders.TryGetValue(user, out var held))
                {
                    if (held == port) return;
                    Drop(user, held, keepWarm);
                }
                _holders[user] = port;
                var s = SlotOf(port);
                s.Users++;
                int holds = ++s.Holds;
                // 쥔 동안은 놓을 때의 요청(Drop)이 안 오니 따로 지켜보게 함
                // 새로 쥘 때마다 새로 걸고 앞의 것은 StillHeld로 그만두게 해서 지켜보기는 하나만 삶
                quiet?.Invoke(port, () => StillHeld(port, holds));
            }
        }

        /// <summary>user의 사용을 놓음 (쥐고 있지 않으면 아무 일 없음, 여러 번 불러도 안전)</summary>
        public void Release(object user, bool keepWarm)
        {
            lock (_lock)
            {
                if (_holders.TryGetValue(user, out var port)) Drop(user, port, keepWarm);
                _pinners.Remove(user);
            }
        }

        /// <summary>이 앱이 port에 서버를 띄웠음을 적음 (새 프로세스라 '엔진 켜기' 고정은 풀림)</summary>
        /// <remarks>고정은 켤 때 떠 있던 서버에 붙음</remarks>
        public void Started(int port, IServerProcess proc)
        {
            lock (_lock)
            {
                var s = SlotOf(port);
                s.Proc = proc;
                s.Pinned = false;
                // 종료와 엇갈려 끝난 뒤에 띄웠으면 바로 끔 (아니면 끌 사람이 없음)
                if (_appExited) Kill(s);
            }
        }

        /// <summary>user를 '엔진 켜기'로 적음 (놓을 때 그 포트의 서버에 고정을 남김)</summary>
        /// <remarks>고정이면 다 놓아도, KeepComfyWarm=false여도 안 끔 (앱이 끝날 때는 끔)
        /// 쥐기 전에 불러 둠 (이미 쥐고 있으면 지금 서버를 바로 고정). 깨우기만 하는 사용자라 놓을 때 모델은 안 내림</remarks>
        public void Pin(object user)
        {
            lock (_lock)
            {
                _pinners.Add(user);
                if (_holders.TryGetValue(user, out var port)) SlotOf(port).Pinned = true;
            }
        }

        /// <summary>앱이 끝남: 이 앱이 띄운 서버를 모두 끔 (고정·KeepComfyWarm·안 놓은 사용자와 상관없이)</summary>
        /// <param name="othersRunning">다른 NekoManga가 떠 있으면 true (아무것도 안 끔, 마지막에 끝나는 쪽이 끔)</param>
        /// <remarks>먼저 끝난 NekoManga가 남긴 서버(기동 기록)도 끔. 사용자가 따로 띄운 서버는 그대로</remarks>
        public void AppExiting(bool othersRunning)
        {
            lock (_lock)
            {
                if (othersRunning) return;
                _appExited = true;
                foreach (var s in _slots.Values) Kill(s);
                try { board?.StopLive(); }
                catch { }
            }
        }

        /// <summary>port의 서버를 띄우는 관문 (한 번에 하나)</summary>
        public SemaphoreSlim StartGate(int port) { lock (_lock) return SlotOf(port).StartGate; }
        /// <summary>이 앱이 띄운 서버가 port에 살아 있는지</summary>
        public bool IsOurs(int port) { lock (_lock) return _slots.TryGetValue(port, out var s) && s.Proc is { HasExited: false }; }
        /// <summary>이 앱이 port에 띄운 서버 프로세스 (깨어나는 중이어도), 없거나 죽었으면 null</summary>
        public IServerProcess? LiveProc(int port) { lock (_lock) return _slots.TryGetValue(port, out var s) && s.Proc is { HasExited: false } p ? p : null; }
        /// <summary>port의 서버를 쥔 사용자 수</summary>
        public int UsersOf(int port) { lock (_lock) return _slots.TryGetValue(port, out var s) ? s.Users : 0; }

        /// <summary>지금 서버를 쥐고 있는 작업 수 (본 작업·결과 창·표지 색 뽑기, '엔진 켜기'가 깨우느라 쥔 것은 안 셈)</summary>
        /// <remarks>포트를 안 가림 (엔진 끄기가 ComfyRoot의 python을 포트와 상관없이 모두 죽이므로)</remarks>
        public int JobsUsing { get { lock (_lock) return _holders.Keys.Count(u => !_pinners.Contains(u)); } }

        /// <summary>'엔진 끄기'가 python을 죽인 뒤 장부에서 이 앱이 띄운 서버를 모두 내림 (cmd가 남았으면 끔)</summary>
        /// <remarks>'엔진 켜기' 고정은 안 풂 (고정은 띄운 서버가 적혀 있을 때만 보고, 다음 서버는 Started가 고정 없이 적음)
        /// 안 적으면 죽어 가는 cmd를 '깨어나는 중인 우리 서버'로 보고 다음 기동이 그것을 기다리다 실패함
        /// 쥔 사용자는 그대로 둠 (작업이 끝나며 놓고, 그 전에 다시 쓰면 새 서버를 띄움)</remarks>
        public void EngineStopped()
        {
            lock (_lock)
                foreach (var s in _slots.Values) Kill(s);
        }

        /// <summary>port의 칸 (없으면 만듦)</summary>
        private Slot SlotOf(int port) => _slots.TryGetValue(port, out var s) ? s : (_slots[port] = new Slot());

        /// <summary>user의 사용을 놓고, 마지막 사용자였으면 서버를 끄거나 모델을 내리게 함 (_lock 안에서만 부름)</summary>
        private void Drop(object user, int port, bool keepWarm)
        {
            _holders.Remove(user);
            var s = SlotOf(port);
            s.Users--;
            // '엔진 켜기'가 놓으면 그 서버를 고정 (기다리다 실패했어도 깨어나는 중인 서버는 남김)
            bool engineStart = _pinners.Contains(user);
            if (engineStart) s.Pinned = true;
            if (s.Users > 0) return;   // 아직 쓰는 사용자가 있음
            if (!keepWarm && !s.Pinned && s.Proc != null)
            {
                // 마지막 사용자가 놓았으니 끔 (잠금 안에서 끔: 정한 뒤 새 사용자가 끼어들 틈이 없게)
                Kill(s);
                return;
            }
            // 켜 둔 서버는 마지막 작업이 놓았을 때 모델을 내리게 함 (안 내리면 RAM·VRAM 수 GB를 계속 쥠)
            // '엔진 켜기'는 깨우기만 했고, 앱이 끝나며 끈 서버는 보낼 곳이 없어 제외
            // 유예 중에 누가 쥐면 그만두게 StillIdle을 같이 넘김
            int holds = s.Holds;
            if (!engineStart && !_appExited) unload?.Invoke(port, () => StillIdle(port, holds));
        }

        /// <summary>모델을 내리라는 요청이 아직 유효한지 (그 뒤로 아무도 안 쥐었고 앱이 안 끝났음)</summary>
        private bool StillIdle(int port, int holds)
        {
            lock (_lock) return !_appExited && _slots.TryGetValue(port, out var s) && s.Users == 0 && s.Holds == holds;
        }

        /// <summary>지켜보기가 아직 유효한지 (새로 쥔 쪽이 없고, 아직 누가 쥐고 있고, 앱이 안 끝났음)</summary>
        /// <remarks>새로 쥔 쪽이 있으면 그쪽의 지켜보기가 맡음</remarks>
        private bool StillHeld(int port, int holds)
        {
            lock (_lock) return !_appExited && _slots.TryGetValue(port, out var s) && s.Users > 0 && s.Holds == holds;
        }

        /// <summary>칸의 서버를 끄고 지움 (_lock 안에서만 부름, 끄기를 기다리지 않음)</summary>
        private static void Kill(Slot s)
        {
            try { if (s.Proc is { HasExited: false } p) p.Kill(); }
            catch { }
            s.Proc = null;
        }
    }
}
