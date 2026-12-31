using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NekoManga.Core.Runtime;

/// <summary>ComfyUI 묶음(채색·재생성·자가 학습)을 설치·실행하기 전에 PC가 조건을 갖췄는지 점검함</summary>
/// <remarks>
/// torch(CUDA 13 빌드)는 NVIDIA 드라이버 580 이상과 VC++ 2015-2022 x64 런타임이 없으면 WinError 1114로 죽음 → 설치 창에서 미리 알림.
/// WMI(System.Management)는 설치본에서 어셈블리 로드가 터진 적이 있어 안 씀 (nvidia-smi 프로세스·레지스트리·GC 메모리 정보만 씀).
/// </remarks>
public static class SystemCheck
{
    public const int MinDriverMajor = 580;          // CUDA 13.x 런타임 최소 드라이버 (R580)
    public const int MinVcBuild = 30;               // VC++ 14.30 이상 (VS 2022 런타임)
    public const string DriverUrl = "https://www.nvidia.com/Download/index.aspx?lang=kr";
    public const string VcRedistUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe";

    /// <summary>nvidia-smi가 읽은 카드 하나</summary>
    public sealed record Gpu(string Name, string Driver, int DriverMajor, int MemoryMb);
    /// <summary>점검 항목 하나 (실패한 Blocking 항목은 설치를 막고 나머지는 경고)</summary>
    public sealed record Item(string Title, bool Ok, bool Blocking, string Detail, string? FixUrl, string? FixLabel);
    /// <summary>점검 결과</summary>
    /// <param name="GpuTooOld">막은 까닭이 옛 NVIDIA 카드(어느 묶음도 못 돌림)면 true. 따를 수 없는 "위 항목을 해결한 뒤…" 뒷말을 안 붙임</param>
    public sealed record Report(IReadOnlyList<Item> Items, bool GpuTooOld = false)
    {
        public bool HasBlocking => Items.Any(i => !i.Ok && i.Blocking);
        public bool HasWarning => Items.Any(i => !i.Ok && !i.Blocking);
        public string Summary => string.Join("\n", Items.Where(i => !i.Ok).Select(i => (i.Blocking ? "✖ " : "⚠ ") + i.Title + " — " + i.Detail));

        /// <summary>설치 창이 막힌 항목들 아래에 붙이는 말</summary>
        /// <remarks>너무 오래된 카드는 해결할 항목이 없어서, 판정이 틀릴 수 있는 경우(새 카드를 막 달아 드라이버가 없음)에 할 일만 적음</remarks>
        public string BlockedNote => Loc.T("번역·검열 감지·기본 복원은 영향 없이 설치된다냥. ") +
            (GpuTooOld ? Loc.T("새 그래픽카드를 방금 달았다면 드라이버를 설치한 뒤 [다시 확인]을 눌러 줘냥.") : Loc.T("위 항목을 해결한 뒤 [다시 확인]을 누르면 엔진도 이어서 받는다냥."));

        /// <summary>엔진 묶음을 건너뛰고 내장 엔진만 설치했을 때 설치 창 아래 줄에 적는 말</summary>
        public string LeftoverNote => GpuTooOld
            ? Loc.T("내장 엔진은 준비됐다냥. 이 그래픽카드로는 채색 엔진을 못 써 받지 않았다냥 — 번역·기본 검열 제거는 바로 쓸 수 있다냥.")
            : Loc.T("내장 엔진은 준비됐다냥. 채색 엔진은 위 조건을 해결한 뒤 [다시 확인] → [준비 시작!]으로 받는다냥.");
    }

    /// <summary>nvidia-smi로 드라이버·GPU 이름·VRAM을 읽음</summary>
    /// <returns>엔진이 쓸 카드 (PickNvidiaGpu). 드라이버가 없으면 null</returns>
    public static Gpu? QueryNvidia() => PickNvidiaGpu(QueryNvidiaAll());

    /// <summary>nvidia-smi가 보는 NVIDIA 카드 전부를 읽음</summary>
    /// <returns>꽂힌 카드 목록. 드라이버가 없거나 nvidia-smi가 답하지 않으면 빈 목록</returns>
    /// <remarks>
    /// 멈춘 nvidia-smi는 부를 때마다 8초를 기다리게 함 → 한 흐름(점검 + 맞춤 설정, 로그 진단)에서는 한 번만 부름
    /// 그 목록을 받는 오버로드로 넘겨 씀. 캐시는 안 함 (드라이버를 올리거나 카드를 바꾼 뒤의 [다시 확인]은 새로 물어야 함)
    /// </remarks>
    public static IReadOnlyList<Gpu> QueryNvidiaAll()
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=driver_version,name,memory.total --format=csv,noheader,nounits")
            { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p == null) return [];
            // 출력이 짧아 파이프가 안 참 → 먼저 기다려야 멈춘 nvidia-smi(드라이버 크래시 뒤 흔함)에 8초 타임아웃이 먹음
            if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return []; }
            return ParseNvidiaSmi(p.StandardOutput.ReadToEnd());
        }
        catch { return []; }
    }

    /// <summary>nvidia-smi csv 출력을 카드마다 읽음</summary>
    /// <param name="output">nvidia-smi 출력 (카드당 한 줄: 드라이버, 이름, VRAM)</param>
    /// <returns>카드 목록. 꼴이 안 맞는 줄(오류 문구 등)은 건너뜀</returns>
    /// <remarks>첫 줄만 읽으면 화면용 옛 카드가 앞 순서(PCI 순)일 때 같이 꽂은 새 카드를 못 봄</remarks>
    internal static IReadOnlyList<Gpu> ParseNvidiaSmi(string output)
    {
        var list = new List<Gpu>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Split(',').Select(s => s.Trim()).ToArray();
            if (parts.Length < 3) continue;
            int major = int.TryParse(parts[0].Split('.')[0], out var m) ? m : 0;
            // 쉼표 든 오류 문구·값을 못 읽은 카드('[Unknown Error]')는 안 셈 (금지 목록에 안 걸려 '지원 카드'로 뽑히기 때문)
            if (major == 0 || parts[1].Length == 0 || parts[1].StartsWith('[')) continue;
            int mem = int.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var mm) ? mm : 0;
            list.Add(new Gpu(parts[1], parts[0], major, mem));
        }
        return list;
    }

    /// <summary>VC++ 2015-2022 x64 런타임 버전을 레지스트리에서 읽음</summary>
    /// <returns>버전. 설치돼 있지 않으면 null</returns>
    public static Version? VcRuntime()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64")
                        ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64");
            if (k == null) return null;
            if ((k.GetValue("Installed") as int?) != 1) return null;
            int major = k.GetValue("Major") as int? ?? 0, minor = k.GetValue("Minor") as int? ?? 0, bld = k.GetValue("Bld") as int? ?? 0;
            return new Version(major, minor, bld);
        }
        catch { return null; }
    }

    /// <summary>PC의 RAM 크기(GB)를 GC 정보로 읽음. 못 읽으면 0</summary>
    public static double RamGb()
    {
        try { return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1073741824.0; } catch { return 0; }
    }

    /// <summary>CUDA 13이 버린 세대(튜링 앞: 케플러·맥스웰·파스칼·볼타와 그 이전)인지 이름으로 거칠게 판정</summary>
    /// <param name="name">그래픽카드 이름</param>
    /// <returns>버린 세대면 true</returns>
    /// <remarks>
    /// 옛 세대는 더 안 느는 닫힌 목록이라 이름 꼴을 빠짐없이 적음
    /// 어느 꼴에도 안 걸리면(모르는 이름·앞으로 나올 카드) 지원으로 봄: 지원 카드를 막는 쪽이 더 해로움
    /// </remarks>
    public static bool LooksUnsupportedByCuda13(string name) => Cuda13Dropped.IsMatch(name);

    // 튜링 이후(GTX 16xx, RTX 전부, MX450·550·570, T400·600·1000, Quadro T·RTX, TITAN RTX, Tesla T4, A100·H100 등)는
    // 어느 꼴에도 걸리면 안 됨
    // 1세대 맥스웰(GTX 750 Ti·Quadro K2200·940MX)과 케플러(GTX 780)는 걸려야 함
    private static readonly Regex Cuda13Dropped = new(string.Join("|",
        @"\bGTX ?(?:\d{3}|10\d\d)(?!\d)",           // 세 자리 GTX 전부(6xx·7xx·9xx, 노트북 포함)와 GTX 10xx. GTX 16xx(튜링)는 제외
        @"\bGTX TITAN|\bTITAN [XV]",                // GTX TITAN·Black·Z·X, TITAN X·Xp·V. TITAN RTX는 지원
        @"\bGTS? ?\d",                              // GT 710~740·GT 1030 등 (GT·GTS는 튜링부터 없음)
        @"\bGEFORCE \d",                            // 시리즈 글자 없이 숫자가 붙는 노트북 이름 (940MX·9xxM·8xxM)
        @"\bMX ?[1-3]\d\d(?!\d)",                   // MX110~MX350. MX450·550·570은 지원
        @"\bQUADRO (?:[KMP]\d|G[PV]100|\d|FX|NVS)", // Quadro K·M·P, GP100·GV100, 페르미 4000류, FX·NVS. Quadro T·RTX는 지원
        @"\bNVS \d",                                // NVS 310·510·810
        @"\bTESLA [KMPVCS]",                        // Tesla K80·M60·P40·V100·PG503과 페르미 C2050·M2090. T4·A100 등은 지원
        @"\bGRID [KMPV]\d",                         // 가상 GPU GRID K520·M60·P40·V100. GRID T4는 지원
        @"\bP10[246]-\d"),                          // 채굴 카드 P102-100·P104-100·P106-100
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>구형 묶음(CUDA 12.6)으로도 채색 엔진을 못 돌리는 세대(케플러·페르미와 그 이전)인지 이름으로 판정</summary>
    /// <param name="name">그래픽카드 이름</param>
    /// <returns>그 세대면 true</returns>
    /// <remarks>
    /// 이 세대의 드라이버는 47x(케플러)·39x(페르미)에서 끝났고, CUDA 12.6 런타임은 드라이버 MinDriverMajorCu126 이상이 필요함
    /// torch 빌드도 이 세대를 뺌
    /// LooksUnsupportedByCuda13와 달리 확실한 이름만 적음 (틀리면 드라이버만 올리면 되는 맥스웰·파스칼에 "쓸 수 없다"고 말하게 됨)
    /// 그래서 맥스웰이 섞인 이름(GTX 745·750·860M, GeForce 830M~845M·910M~940M, Quadro K620·K1200·K2200, NVS)은 뺌
    /// 그런 카드는 드라이버 버전 점검이 맡고, NvidiaTooOld도 이름만으로 끝내지 않고 드라이버 버전과 같이 봄
    /// </remarks>
    public static bool LooksTooOldForGpuEngine(string name) => TooOldForCu126.IsMatch(name);

    // 여기 걸리는 이름은 Cuda13Dropped에도 걸려야 함 (테스트가 확인. 아니면 PickNvidiaGpu가 '지원 세대'로 먼저 뽑음)
    private static readonly Regex TooOldForCu126 = new(string.Join("|",
        @"\bGT[XS]? ?[1-6]\d\d(?!\d)",              // GT·GTS·GTX 1xx~6xx(노트북 포함)는 전부 케플러 이전. 네 자리(GT 1030·GTX 1060·1650)는 제외
        @"\bGT ?7\d\d",                             // GT 705~740, 720M~755M (케플러 또는 페르미 재탕, GT 710·730 포함)
        @"\bGTX ?7[6-8]\d",                         // GTX 760·770·780(Ti), 760M~780M (케플러). GTX 745·750(Ti)는 맥스웰이라 제외
        @"\bGTX ?8[78]0M",                          // GTX 870M·880M (케플러). 850M은 맥스웰, 860M은 둘이 같은 이름이라 제외
        @"\bGTX TITAN(?! ?X)",                      // GTX TITAN·Black·Z (케플러). TITAN X는 맥스웰이라 제외
        @"\bGEFORCE (?:[2-7]\d\d(?!\d)|8[0-2][05]M)", // 시리즈 글자 없는 GeForce 210·605·705M·710M, 800M~825M (페르미·케플러)
        @"\bQUADRO K(?:420|600|2000D?|4[02]00|5[02]00|6000|500M|[56]10M|[1-5][01]00M)(?!\d)",   // 케플러 Quadro K. K620·K1200·K2200(M)은 맥스웰이라 제외
        @"\bQUADRO (?:\d|FX)",                      // 페르미 Quadro 600·2000·4000·5000·6000, 410(케플러), FX
        @"\bTESLA (?:K\d|[CMS][12]0\d\d)",          // Tesla K10~K80, 페르미 C2050·M2090·S2050. M4·M10·M40·M60(맥스웰)은 숫자가 짧아 제외
        @"\bGRID K\d"),                             // GRID K1·K2·K340·K520 (케플러)
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>꽂힌 NVIDIA 카드가 모두 채색 엔진을 못 돌리는 옛 세대인지 판정함</summary>
    /// <param name="smi">QueryNvidiaAll 목록 (레지스트리의 어댑터 이름도 같이 봄)</param>
    /// <returns>모두 옛 세대면 true</returns>
    public static bool NvidiaTooOld(IReadOnlyList<Gpu> smi) => NvidiaTooOld(smi, DisplayAdapters());

    /// <summary>옛 세대 판정 (하드웨어를 묻지 않음)</summary>
    /// <param name="smi">nvidia-smi가 본 카드</param>
    /// <param name="adapters">레지스트리 DriverDesc 목록 (DisplayAdapters)</param>
    /// <returns>'너무 오래됨'이면 true</returns>
    /// <remarks>
    /// nvidia-smi가 답하면 카드가 모두 이름이 옛 세대이고 드라이버가 MinDriverMajorCu126 미만일 때만
    /// 드라이버가 그 이상이면 이름과 상관없이 드라이버를 믿음
    /// 답하지 않으면(페르미의 39x 드라이버는 nvidia-smi를 PATH에 안 둠) 레지스트리에 NVIDIA 이름이 있을 때만
    /// 못 알아본 어댑터가 하나라도 있으면 false (MayBeAnotherCard)
    /// 카드를 막 바꾼 PC는 새 카드가 드라이버 없이 기본 어댑터로 잡히고 옛 카드 흔적만 남아 잘못 말하게 되기 때문
    /// 한계: 흔적 키와 꽂힌 카드를 레지스트리로 못 가름
    /// 새 카드가 어댑터로도 안 잡히면 '너무 오래됨'이 나오니 안내 끝에 드라이버 주소를 남김
    /// </remarks>
    internal static bool NvidiaTooOld(IReadOnlyList<Gpu> smi, IReadOnlyList<string> adapters)
    {
        if (adapters.Any(MayBeAnotherCard)) return false;
        return smi.Count > 0 ? smi.All(g => g.DriverMajor < MinDriverMajorCu126 && LooksTooOldForGpuEngine(g.Name))
                             : NvidiaAdapters(adapters).Count > 0;   // 옛 세대가 아닌 NVIDIA 이름은 위에서 걸러서 남은 건 전부 옛 세대
    }

    /// <summary>이 어댑터가 '옛 NVIDIA 카드 말고 다른 그래픽카드'일 수 있는지</summary>
    /// <param name="a">레지스트리 어댑터 이름</param>
    /// <returns>정체를 아는 것(너무 오래된 NVIDIA, 드라이버가 깔린 인텔·AMD, 가상·원격 화면)만 빼고 true</returns>
    /// <remarks>
    /// 드라이버 없는 카드 이름은 Windows 언어마다 달라서('Microsoft Basic Display Adapter'·'Microsoft 기본 디스플레이 어댑터')
    /// 그 이름을 찾지 않고 아는 이름을 뺌
    /// 옛 세대가 아닌 NVIDIA 이름(RTX 4070 등)도 true (꽂혀 있는데 지금 드라이버가 못 보는 카드일 수 있음)
    /// </remarks>
    private static bool MayBeAnotherCard(string a) =>
        !IsVirtualName(a) && !IsRemoteDisplayName(a) && !IsAmdName(a) && !a.Contains("Intel", StringComparison.OrdinalIgnoreCase) && !LooksTooOldForGpuEngine(a);

    /// <summary>그래픽카드가 아닌 화면 어댑터(원격 데스크톱·Hyper-V·Indirect Display·DisplayLink·spacedesk)인지</summary>
    /// <remarks>IsVirtualName에 안 넣은 이유: 그쪽은 자동 감지·내장 AI의 VRAM 기준도 같이 써서, '너무 오래됨' 판정에만 씀</remarks>
    private static bool IsRemoteDisplayName(string a) =>
        new[] { "Remote Display", "Hyper-V", "Indirect Display", "DisplayLink", "spacedesk" }.Any(k => a.Contains(k, StringComparison.OrdinalIgnoreCase));

    public const string AmdDriverUrl = "https://www.amd.com/en/support/download/drivers.html";
    public const int MinDriverMajorCu126 = 528;      // CUDA 12.6 런타임(마이너 버전 호환)의 사실상 최소 드라이버

    /// <summary>레지스트리의 디스플레이 어댑터 이름(DriverDesc) 목록을 읽음 (WMI 없이 카드 이름·벤더를 봄)</summary>
    /// <returns>어댑터 이름들. 못 읽으면 빈 목록</returns>
    public static IReadOnlyList<string> DisplayAdapters()
    {
        var list = new List<string>();
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return list;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
            {
                using var k = cls.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is string d && d.Length > 0) list.Add(d);
            }
        }
        catch { }
        return list;
    }

    /// <summary>레지스트리 HardwareInformation.qwMemorySize로 어댑터 VRAM을 읽음 (nvidia-smi가 없는 AMD도 됨)</summary>
    /// <param name="adapterName">어댑터 이름 (DriverDesc)</param>
    /// <returns>VRAM (MB). 모르면 0</returns>
    public static int AdapterVramMb(string adapterName)
    {
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return 0;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
            {
                using var k = cls.OpenSubKey(sub);
                if (k?.GetValue("DriverDesc") is not string d || d != adapterName) continue;
                // 같은 이름의 000N 키가 여럿일 수 있음 (드라이버 재설치 흔적) → 값 없는 유령 키는 건너뛰고 계속 찾음
                var v = k.GetValue("HardwareInformation.qwMemorySize") ?? k.GetValue("HardwareInformation.MemorySize");
                long bytes = v switch
                {
                    long l => l,
                    int i => (uint)i,
                    byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
                    byte[] b when b.Length == 4 => BitConverter.ToUInt32(b, 0),
                    _ => 0,
                };
                if (bytes > 0) return (int)(bytes / 1048576);
            }
        }
        catch { }
        return 0;
    }

    /// <summary>가상 어댑터를 뺀 그래픽카드 중 전용 VRAM이 가장 큰 것을 읽음 (레지스트리만 읽어 빠름)</summary>
    /// <returns>VRAM (MB). 모르면 0</returns>
    /// <remarks>내장 그래픽은 전용 메모리가 작게(수백 MB~1GB) 잡힘 → '내장 AI를 GPU에 올려도 되는가'의 기준 (OnnxEnv.GpuAllowed)</remarks>
    public static int BestAdapterVramMb()
    {
        int best = 0;
        foreach (var a in DisplayAdapters().Where(a => !IsVirtualName(a)).Distinct()) best = Math.Max(best, AdapterVramMb(a));
        return best;
    }

    /// <summary>NVIDIA·GeForce 이름인지</summary>
    private static bool IsNvidiaName(string a) => a.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || a.Contains("GeForce", StringComparison.OrdinalIgnoreCase);
    /// <summary>AMD·Radeon 이름인지</summary>
    private static bool IsAmdName(string a) => a.Contains("AMD", StringComparison.OrdinalIgnoreCase) || a.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
    /// <summary>가상 어댑터(Virtual·Parsec) 이름인지</summary>
    private static bool IsVirtualName(string a) => a.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || a.Contains("Parsec", StringComparison.OrdinalIgnoreCase);

    /// <summary>고른 벤더에 해당하는 어댑터 이름을 찾음</summary>
    /// <param name="vendor">"nvidia"|"nvidia-old"|"amd"</param>
    /// <returns>이름. 없으면 "" (사용자가 종류를 직접 골랐을 때 다른 벤더 카드 이름으로 판정하지 않게)</returns>
    public static string AdapterNameFor(string vendor) => AdapterNameFor(vendor, DisplayAdapters());

    /// <summary>이미 읽어 둔 어댑터 목록(DisplayAdapters)에서 고름</summary>
    internal static string AdapterNameFor(string vendor, IReadOnlyList<string> adapters)
    {
        var list = adapters.Where(a => !IsVirtualName(a));
        return (vendor == "amd" ? PickAmd(list) : list.FirstOrDefault(IsNvidiaName)) ?? "";
    }

    /// <summary>Radeon 이름 여럿 가운데 엔진이 쓸 카드를 고름 (라이젠의 내장 그래픽도 Radeon 이름이라 첫 이름으로 보면 안 됨)</summary>
    /// <param name="names">어댑터 이름들 (Radeon이 아닌 이름은 무시)</param>
    /// <returns>ROCm이 돌리는 세대 → 그 밖의 꽂는 카드 → 내장 그래픽 순으로 고른 이름 (같은 등급이면 앞 이름). 없으면 null</returns>
    internal static string? PickAmd(IEnumerable<string> names) =>
        names.Where(IsAmdName).OrderByDescending(AmdRank).FirstOrDefault();   // 정렬이 안정적이라 같은 등급은 키 순서가 남음

    /// <summary>Radeon 등급 (2 = ROCm 지원 세대, 1 = 그 밖의 꽂는 카드, 0 = 내장 그래픽 꼴 이름 '… Graphics')</summary>
    private static int AmdRank(string name) =>
        LooksRocmSupported(name) ? 2 : name.Contains("Graphics", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

    /// <summary>가상 어댑터를 뺀 NVIDIA 어댑터 이름들</summary>
    private static IReadOnlyList<string> NvidiaAdapters(IReadOnlyList<string> adapters) => adapters.Where(a => !IsVirtualName(a) && IsNvidiaName(a)).ToList();

    /// <summary>그래픽카드 종류를 감지함 (판정은 JudgeVendor)</summary>
    /// <returns>종류("nvidia"=RTX 20+, "nvidia-old"=GTX 10 이하, "amd", "none")와 카드 이름</returns>
    public static (string Vendor, string Name) DetectVendor() => DetectVendor(QueryNvidiaAll());

    /// <summary>이미 물어 둔 nvidia-smi 목록으로 감지함 (한 흐름에서 nvidia-smi를 다시 안 부르려고)</summary>
    /// <param name="smi">QueryNvidiaAll 목록</param>
    public static (string Vendor, string Name) DetectVendor(IReadOnlyList<Gpu> smi) => JudgeVendor(smi, DisplayAdapters());

    /// <summary>그래픽카드 종류를 판정함 (하드웨어를 묻지 않음)</summary>
    /// <param name="smi">nvidia-smi가 본 카드 (없거나 답이 없으면 빈 목록)</param>
    /// <param name="adapters">레지스트리 DriverDesc 목록 (가상 어댑터는 무시)</param>
    /// <returns>종류와 카드 이름 (여러 장이면 엔진이 쓸 카드 PickNvidiaGpu 기준. 지원 세대가 한 장이라도 있으면 "nvidia")</returns>
    /// <remarks>
    /// nvidia-smi가 답하면 그 카드들로만 봄 (레지스트리 000N 키는 뽑은 카드도 남겨서 첫 키로 판정하면 옛 카드 흔적이 감지를 뒤집음).
    /// nvidia-smi가 없을 때는 NVIDIA 이름이 있어도 Radeon이 있으면 AMD로 봄 (카드 교체 PC).
    /// </remarks>
    internal static (string Vendor, string Name) JudgeVendor(IReadOnlyList<Gpu> smi, IReadOnlyList<string> adapters)
    {
        if (smi.Count > 0) return NvidiaVendor(PickNvidiaGpu(smi)!.Name);   // nvidia-smi가 답하면 그 카드로만 판정
        var list = adapters.Where(a => !IsVirtualName(a)).ToList();
        var nv = list.Where(IsNvidiaName).ToList();
        var amd = PickAmd(list);
        if (nv.Count > 0 && amd == null) return NvidiaVendor(PickNvidia(nv)!);   // NVIDIA 이름만 있으면 그걸로
        if (amd != null) return ("amd", amd);   // Radeon이 있으면 AMD (NVIDIA는 카드 교체 흔적일 수 있음)
        return ("none", list.FirstOrDefault() ?? "");
    }

    /// <summary>카드 이름으로 종류를 정함 (CUDA 13이 버린 세대면 "nvidia-old")</summary>
    private static (string Vendor, string Name) NvidiaVendor(string name) => (LooksUnsupportedByCuda13(name) ? "nvidia-old" : "nvidia", name);

    /// <summary>NVIDIA 카드 여러 장 가운데 엔진(ComfyUI의 torch)이 쓸 카드 한 장을 고름</summary>
    /// <param name="gpus">nvidia-smi가 본 카드</param>
    /// <returns>고른 카드. 빈 목록이면 null</returns>
    /// <remarks>
    /// 엔진은 CUDA 0번을 쓰는데 이게 nvidia-smi 첫 줄(PCI 순)이 아님: CUDA는 기본값 FASTEST_FIRST로 빠른 카드부터 셈
    /// 그래서 이름으로 빠르기를 어림함
    /// ① 세대 등급: CUDA 13 지원 세대 → 구형 묶음 세대 → 어느 묶음도 못 돌리는 세대 순
    /// ② 같은 등급은 GeForce 시리즈·번호로 견줌 (4070이 2060보다, 4090이 3090보다 앞. 같으면 Ti·SUPER 쪽)
    /// ③ 안 갈리면(모르는 이름·같은 카드 두 장·4070과 3080처럼 엇갈림) VRAM이 작은 카드
    /// 틀려도 해상도만 낮아지는 쪽이라서 (큰 쪽이 틀리면 메모리 부족으로 죽음). VRAM도 같으면 smi 순서, VRAM 0은 맨 뒤
    /// 한계: 어림이라 실제 CUDA 기준과 다를 수 있음 (화면의 카드와 엔진이 쓰는 카드가 다를 수 있음). 장치 고르기 기능은 안 둠
    /// </remarks>
    internal static Gpu? PickNvidiaGpu(IReadOnlyList<Gpu> gpus)
    {
        if (gpus.Count == 0) return null;
        int top = gpus.Max(g => EngineRank(g.Name));
        var tier = gpus.Where(g => EngineRank(g.Name) == top).Select(g => (Gpu: g, Key: GeForceKey(g.Name))).ToList();
        // 후보 = 이름을 못 읽은 카드 + 다른 카드에 확실히 밀리지 않는 카드
        var candidates = tier.Where(c => c.Key is not { } k || !tier.Any(o => o.Key is { } ok && Beats(ok, k))).Select(c => c.Gpu);
        return candidates.OrderBy(g => g.MemoryMb > 0 ? g.MemoryMb : int.MaxValue).First();   // 정렬이 안정적이라 VRAM이 같으면 smi 순서가 남음
    }

    /// <summary>세대 등급 (2 = CUDA 13 지원, 1 = 구형 묶음 세대, 0 = 어느 묶음도 못 돌림)</summary>
    private static int EngineRank(string name) => !LooksUnsupportedByCuda13(name) ? 2 : LooksTooOldForGpuEngine(name) ? 0 : 1;

    // 'GeForce RTX 4070 Ti SUPER'·'GeForce GTX 1660 Ti'·'GeForce GTX 980M' 꼴만 읽음
    // 번호 체계가 다른 이름(RTX A4000, RTX 4000 Ada, TITAN RTX, Tesla T4)은 'GeForce'가 없어 안 걸림
    // (걸리면 'RTX 4000 Ada'를 40 시리즈 00번으로 읽음)
    private static readonly Regex GeForceModel = new(@"\bGEFORCE (?:RTX|GTX) ?(\d{3,4})(?!\d)(?:MX?\b)?( TI\b)?( SUPER\b)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>GeForce 이름에서 (시리즈, 등급 번호, Ti·SUPER) 값을 읽음</summary>
    /// <returns>예: 4070 Ti SUPER = (40, 70, 3), GTX 980 = (9, 80, 0). 읽을 수 없으면 null</returns>
    private static (int Series, int Model, int Suffix)? GeForceKey(string name)
    {
        var m = GeForceModel.Match(name);
        if (!m.Success) return null;
        int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return (n / 100, n % 100, (m.Groups[2].Success ? 2 : 0) + (m.Groups[3].Success ? 1 : 0));   // 접미사 없음 / SUPER / Ti / Ti SUPER 순
    }

    /// <summary>a가 b보다 확실히 빠른지</summary>
    /// <returns>시리즈도 번호도 뒤지지 않고 하나는 앞설 때만 true (엇갈리면 4070과 3080처럼 어느 쪽도 안 이김)</returns>
    private static bool Beats((int Series, int Model, int Suffix) a, (int Series, int Model, int Suffix) b) =>
        a.Series >= b.Series && a.Model >= b.Model && (a.Series > b.Series || a.Model > b.Model || a.Suffix > b.Suffix);

    /// <summary>이름만 아는 목록(nvidia-smi가 없어 레지스트리로 볼 때)에서 카드를 고름</summary>
    /// <returns>PickNvidiaGpu와 같은 규칙으로 고른 이름 (VRAM을 몰라 이름으로 못 가르면 첫 이름). 빈 목록이면 null</returns>
    internal static string? PickNvidia(IReadOnlyList<string> names) => PickNvidiaGpu(names.Select(n => new Gpu(n, "", 0, 0)).ToList())?.Name;

    /// <summary>'RTX 20 이상'(CUDA 13 묶음) 선택을 막을지 판정함</summary>
    /// <param name="smiNames">nvidia-smi가 본 카드 이름들</param>
    /// <returns>카드가 모두 CUDA 13이 버린 세대일 때만 true (지원 카드가 한 장이라도 있으면 false)</returns>
    internal static bool BlocksCuda13(IReadOnlyList<string> smiNames) => smiNames.Count > 0 && smiNames.All(LooksUnsupportedByCuda13);

    /// <summary>ROCm(Windows)이 지원하는 Radeon 세대인지 이름으로 거칠게 판정함</summary>
    /// <param name="name">Radeon 이름</param>
    /// <returns>RX 6000(RDNA2)·7000·9000·Ryzen AI Max 내장이면 true (RX 5000·Vega는 미지원)</returns>
    public static bool LooksRocmSupported(string name)
    {
        var n = name.ToUpperInvariant();
        if (n.Contains("RX 6") || n.Contains("RX 7") || n.Contains("RX 9") || n.Contains("AI MAX") || n.Contains("W7") || n.Contains("PRO R9")) return true;
        return false;
    }

    /// <summary>ComfyUI 묶음 조건을 점검함 (종류는 자동 감지)</summary>
    public static Report CheckForComfy() => CheckForComfy("auto");

    /// <summary>ComfyUI 묶음 조건을 점검함</summary>
    /// <param name="vendor">설정 GpuVendor ("auto"면 감지)</param>
    /// <returns>점검 결과</returns>
    public static Report CheckForComfy(string vendor) => CheckForComfy(vendor, QueryNvidiaAll());

    /// <summary>이미 물어 둔 nvidia-smi 목록으로 점검함 (감지·드라이버·세대 점검과 맞춤 설정이 같은 목록을 봄)</summary>
    /// <param name="smi">QueryNvidiaAll 목록</param>
    public static Report CheckForComfy(string vendor, IReadOnlyList<Gpu> smi) => CheckForComfy(vendor, smi, DisplayAdapters());

    /// <summary>점검 본체. 그래픽카드 쪽 판정은 넘겨받은 두 목록으로만 하고 VC++·RAM·AMD의 VRAM은 여기서 읽음</summary>
    /// <param name="adapters">레지스트리 DriverDesc 목록 (DisplayAdapters)</param>
    internal static Report CheckForComfy(string vendor, IReadOnlyList<Gpu> smi, IReadOnlyList<string> adapters)
    {
        var items = new List<Item>();
        bool tooOld = false;
        var (detected, detName) = JudgeVendor(smi, adapters);
        if (vendor == "auto") vendor = detected;
        else detName = AdapterNameFor(vendor, adapters);   // 종류를 직접 골랐으면 그 벤더의 어댑터 이름만 씀
        if (vendor == "amd")
        {
            bool win11 = Environment.OSVersion.Version.Build >= 22000;
            bool found = detName.Length > 0;
            items.Add(new(Loc.T("그래픽카드"), found, false, found ? detName + Loc.T(" (AMD — ROCm 포터블)") : Loc.T("AMD Radeon을 찾지 못했다냥 — 그래도 AMD용(ROCm) 포터블을 받는다냥. 종류를 잘못 고른 건 아닌지 확인하라냥."), null, null));
            items.Add(new("Windows 11", win11, true,
                win11 ? Loc.F($"빌드 {Environment.OSVersion.Version.Build} (충분)") : Loc.F($"빌드 {Environment.OSVersion.Version.Build} — AMD용 엔진(ROCm)은 Windows 11이 필요하다냥."), null, null));
            bool genOk = !found || LooksRocmSupported(detName);
            items.Add(new(Loc.T("Radeon 세대"), genOk, true,
                genOk ? Loc.T("RDNA2 이상(RX 6000/7000/9000)으로 보인다냥. AMD Software(Adrenalin)를 최신으로 유지하라냥.") : Loc.F($"{detName} — ROCm(Windows)이 지원하지 않는 세대다냥(RX 5000·Vega 등). 번역·검열제거는 되지만 채색·재생성은 못 돌린다냥."),
                genOk ? AmdDriverUrl : null, Loc.T("AMD 드라이버 받기")));
            int vram = found ? AdapterVramMb(detName) : 0;
            if (vram > 0)
                items.Add(new("VRAM", vram >= 8000, false, $"{vram / 1024.0:0.#}GB" + (vram < 8000 ? Loc.T(" — ROCm은 메모리를 넉넉히 써서 8GB 미만이면 채색·재생성이 실패하기 쉽다냥 (--lowvram·1.0MP 권장)") : ""), null, null));
            items.Add(new(Loc.T("참고"), true, false, Loc.T("AMD용 엔진은 ComfyUI 공식 ROCm 포터블(초기 지원)이라 NVIDIA보다 느리거나 일부 노드가 안 될 수 있다냥. VRAM 8GB 이상 권장."), null, null));
        }
        else if (vendor == "none")
        {
            items.Add(new(Loc.T("그래픽카드"), false, true, Loc.T("NVIDIA나 AMD 그래픽카드를 찾지 못했다냥. 채색·재생성·자가 학습은 전용 GPU가 필요하다냥 (번역·검열제거는 CPU로 된다냥)."), null, null));
        }
        else
        {
            items.AddRange(NvidiaItems(vendor == "nvidia-old", smi, adapters));
            tooOld = NvidiaTooOld(smi, adapters);
        }
        var vc = VcRuntime();
        bool vcOk = vc != null && (vc.Major > 14 || (vc.Major == 14 && vc.Minor >= MinVcBuild));
        items.Add(new(Loc.T("Visual C++ 런타임 (x64)"), vcOk, true,
            vcOk ? Loc.F($"{vc} (충분)") : (vc == null ? Loc.T("설치돼 있지 않다냥") : Loc.F($"{vc} — 너무 오래됐다냥")) + Loc.T(". 엔진의 torch가 VC++ 2015–2022 x64 런타임을 요구한다냥 — 받아서 설치한 뒤 다시 확인하라냥."),
            vcOk ? null : VcRedistUrl, Loc.T("VC++ 런타임 받기")));
        double ram = RamGb();
        bool ramOk = ram >= 15.5;
        items.Add(new(Loc.T("메모리(RAM)"), ramOk, false,
            ramOk ? $"{ram:0}GB" + (ram < 30 ? Loc.T(" — 16GB는 채색 중 다른 프로그램을 닫아 두는 편이 안전하다냥") : "") : Loc.F($"{ram:0}GB — 채색 엔진(SDXL)은 16GB 이상을 권한다냥."), null, null));
        return new Report(items, tooOld);
    }

    /// <summary>NVIDIA 쪽 점검 항목(드라이버·그래픽카드·VRAM)을 만듦 (하드웨어를 묻지 않음)</summary>
    /// <param name="old">구형 묶음(CUDA 12.6)을 받는 경우면 true</param>
    /// <param name="smi">nvidia-smi가 본 카드</param>
    /// <param name="adapters">레지스트리 DriverDesc 목록</param>
    /// <returns>점검 항목들</returns>
    /// <remarks>카드 이름은 nvidia-smi가 답하지 않을 때만 adapters에서 고르고, '너무 오래됨' 판정은 늘 둘을 같이 봄</remarks>
    internal static IReadOnlyList<Item> NvidiaItems(bool old, IReadOnlyList<Gpu> smi, IReadOnlyList<string> adapters)
    {
        var items = new List<Item>();
        var gpu = PickNvidiaGpu(smi);   // 여러 장이면 엔진이 쓸 카드의 이름·VRAM을 보임 (드라이버는 모든 카드가 같음)
        // 케플러·페르미와 그 이전은 어느 묶음으로도 채색 엔진이 안 돎
        // 드라이버·VRAM 항목을 늘어놓으면 따를 수 없는 "드라이버를 올리세요" 안내가 되니 한 줄로 끝냄
        // 드라이버 주소는 남김 (새 카드를 막 달아 아직 어댑터로도 안 잡힌 PC면 이 판정이 틀린 것이고 드라이버를 깔아야 풀림)
        if (NvidiaTooOld(smi, adapters))
        {
            var name = gpu?.Name ?? PickNvidia(NvidiaAdapters(adapters)) ?? "";
            items.Add(new(Loc.T("그래픽카드"), false, true,
                Loc.F($"{name} — 너무 오래된 그래픽카드라 GPU 채색(채색·재생성·자가 학습)은 못 쓴다냥. 드라이버를 올려도 안 된다냥. 번역과 기본 검열 제거는 CPU로 쓸 수 있다냥."),
                DriverUrl, Loc.T("드라이버 받기")));
            return items;
        }
        int minDrv = old ? MinDriverMajorCu126 : MinDriverMajor;
        if (gpu == null)
        {
            items.Add(new(Loc.T("NVIDIA 드라이버"), false, true, Loc.T("NVIDIA 드라이버를 찾지 못했다냥 (nvidia-smi 없음). 드라이버를 설치해 줘냥."), DriverUrl, Loc.T("드라이버 받기")));
            return items;
        }
        bool drvOk = gpu.DriverMajor >= minDrv;
        items.Add(new(Loc.T("NVIDIA 드라이버"), drvOk, true,
            drvOk ? Loc.F($"{gpu.Driver} (충분)") : Loc.F($"{gpu.Driver} — 엔진의 {(old ? "CUDA 12.6" : "CUDA 13")} 런타임은 {minDrv} 이상이 필요하다냥. 최신 GeForce 드라이버로 올린 뒤 재부팅하라냥."),
            drvOk ? null : DriverUrl, Loc.T("드라이버 받기")));
        // 'RTX 20 이상'을 골랐는데 꽂힌 카드가 모두 CUDA 13이 버린 세대면 막음 (설치해도 채색 엔진이 안 돎)
        // 지원 카드가 한 장이라도 있으면 안 막음 (c10.dll 1114 사고는 지원 세대 GTX 1660에 옛 드라이버를 쓴 경우라 위 드라이버 항목이 맡음)
        bool genBad = !old && BlocksCuda13(smi.Select(g => g.Name).ToList());
        items.Add(new(Loc.T("그래픽카드"), !genBad, true, genBad
            ? Loc.F($"{gpu.Name} — CUDA 13이 지원하지 않는 세대다냥. 그래픽카드 종류를 'NVIDIA GTX 10 이하 (구형)'으로 바꿔 줘냥.")
            : gpu.Name + (old ? Loc.T(" — GTX 10 이하용 CUDA 12.6 포터블을 받는다냥 (느릴 수 있다냥)") : Loc.T(" — CUDA 13 포터블")), null, null));
        bool vramOk = gpu.MemoryMb >= 6000;
        items.Add(new("VRAM", vramOk, false,
            vramOk ? $"{gpu.MemoryMb / 1024.0:0.#}GB" + (gpu.MemoryMb < 8000 ? Loc.T(" — 6GB는 빠듯하다냥: 엔진 인자 --lowvram, 채색 해상도 1.0MP를 권한다냥") : "")
                   : Loc.F($"{gpu.MemoryMb / 1024.0:0.#}GB — 6GB 미만이라 채색·재생성이 메모리 부족으로 실패하기 쉽다냥."), null, null));
        return items;
    }

    /// <summary>ComfyUI가 시작 직후 죽었을 때 로그 꼬리에서 흔한 원인을 읽어 할 일을 알려 줌</summary>
    /// <param name="logPath">ComfyUI 로그 파일</param>
    /// <param name="vendor">설정 GpuVendor ("auto"면 감지)</param>
    /// <returns>안내 글. 원인을 모르면 null</returns>
    public static string? DiagnoseComfyLog(string logPath, string vendor = "auto") => DiagnoseComfyLog(logPath, vendor, QueryNvidiaAll);

    /// <summary>로그를 읽어 원인을 안내함 (nvidia-smi 조회를 함수로 받음)</summary>
    /// <param name="querySmi">nvidia-smi를 묻는 함수. torch DLL 오류일 때만 한 번 부름 (점검과 벤더 판정이 같은 목록을 씀)</param>
    /// <param name="adapters">레지스트리 DriverDesc 목록 (null이면 여기서 읽음)</param>
    internal static string? DiagnoseComfyLog(string logPath, string vendor, Func<IReadOnlyList<Gpu>> querySmi, IReadOnlyList<string>? adapters = null)
    {
        try
        {
            if (!File.Exists(logPath)) return null;
            var txt = File.ReadAllText(logPath);
            if (txt.Contains("WinError 1114") || txt.Contains("c10.dll") || txt.Contains("DLL load failed") || txt.Contains("WinError 126"))
            {
                var smi = querySmi();
                adapters ??= DisplayAdapters();
                var r = CheckForComfy(vendor, smi, adapters);
                var why = r.Items.Where(i => !i.Ok && i.Blocking).Select(i => i.Title + ": " + i.Detail).ToList();
                bool amd = (vendor == "auto" ? JudgeVendor(smi, adapters).Vendor : vendor) == "amd";
                // 너무 오래된 카드에 드라이버·VC++ 주소를 붙이면 받아도 소용없는 것을 받으라는 말이 됨
                // → 새 카드를 막 단 경우의 드라이버 주소만 남김
                return Loc.T("엔진의 torch DLL을 올리지 못했다냥. ") + (why.Count > 0 ? string.Join(" / ", why)
                    : amd ? Loc.T("최신 AMD Software(Adrenalin)와 VC++ 2015–2022 x64 런타임이 필요하다냥.")
                          : Loc.F($"NVIDIA 드라이버 {MinDriverMajor} 이상과 VC++ 2015–2022 x64 런타임이 필요하다냥."))
                    + (r.GpuTooOld ? Loc.F($" 새 그래픽카드를 방금 달았다면 드라이버를 설치한 뒤 다시 시도해 줘냥 (드라이버: {DriverUrl})")
                                   : Loc.F($" (드라이버: {(amd ? AmdDriverUrl : DriverUrl)}, VC++: {VcRedistUrl})"));
            }
            if (txt.Contains("CUDA out of memory") || txt.Contains("OutOfMemoryError"))
                return Loc.T("GPU 메모리가 부족했다냥 — 설정 → 엔진 → 고급 옵션의 추가 실행 인자에 --lowvram 을 넣고 채색 해상도를 1.0MP로 낮춰 보라냥.");
            if (txt.Contains("Torch not compiled with CUDA") || txt.Contains("no kernel image is available"))
                return Loc.T("이 그래픽카드는 엔진 빌드가 지원하지 않는다냥. GTX 10 이하면 설정 → 엔진의 '그래픽카드 종류'를 바꾸고 포터블 폴더를 지운 뒤 다시 설치하라냥 (AMD는 RX 6000 이상). 번역·검열제거는 된다냥.");
            if (txt.Contains("HIP error") || txt.Contains("hipErrorNoBinaryForGpu") || txt.Contains("rocBLAS"))
                return Loc.T("AMD 엔진(ROCm)이 이 Radeon을 지원하지 않거나 드라이버가 오래됐다냥. AMD Software(Adrenalin)를 최신으로 올리고 RX 6000/7000/9000 계열인지 확인하라냥.");
            return null;
        }
        catch { return null; }
    }
}
