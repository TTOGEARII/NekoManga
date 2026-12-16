using Microsoft.ML.OnnxRuntime;

namespace NekoManga.Core.Engine;

/// <summary>내장 엔진의 ONNX 세션 관리. GPU(DirectML) 우선, 안 되면 CPU. 로드가 수 초 걸려 모델당 하나씩 캐시</summary>
/// <remarks>DirectML.dll이 실행 파일 옆에 없으면 옛 DirectML 1.0이 로드돼 887A0004로 실패하고 조용히 CPU로 돎</remarks>
public sealed class OnnxEnv(AppSettings settings) : IDisposable
{
    // 캐시된 세션과 그중 GPU에서 도는 것의 키
    private readonly Dictionary<string, InferenceSession> _sessions = new();
    private readonly HashSet<string> _gpuKeys = new();
    private readonly object _lock = new();

    public string ModelsDir => Path.Combine(settings.RuntimeRoot, "models");

    /// <summary>모델 파일의 전체 경로 (융합 끈 이름이면 원래 파일 이름으로)</summary>
    public string ModelPath(string fileName) => Path.Combine(ModelsDir, PlainName(fileName));

    // 그래프 융합을 끈 세션: 융합하면(모델 전체를 한 덩어리로 묶음) 감지기·LaMa에서 GPU가 멈춤 (887A0006)
    // 멈추면 같은 프로세스의 다른 모델도 그 장치를 못 씀
    // ep.dml.disable_graph_fusion=1로 끄면 멀쩡함. 같은 파일의 다른 이름(Unfused)으로 따로 둠 (이름을 안 바꾼 호출, 곧 검열 제거 세션은 그대로)
    private const string UnfusedMark = "?unfused";
    /// <summary>GPU에서 융합 없이 돌릴 세션 이름 (Get·Guard·UsesGpu·Demote에 파일 이름 대신 넘김)</summary>
    /// <param name="fileName">모델 파일 이름</param>
    /// <returns>융합 끈 세션 이름</returns>
    internal static string Unfused(string fileName) => IsUnfused(fileName) ? fileName : fileName + UnfusedMark;
    /// <summary>융합을 끈 세션 이름인지</summary>
    internal static bool IsUnfused(string name) => name.EndsWith(UnfusedMark, StringComparison.Ordinal);
    /// <summary>융합 끈 이름에서 원래 파일 이름을 되돌림</summary>
    internal static string PlainName(string name) => IsUnfused(name) ? name[..^UnfusedMark.Length] : name;
    /// <summary>DirectML 세션을 만들 때 거는 세션 설정 (융합 끈 이름이면 융합 끄기)</summary>
    internal static IReadOnlyDictionary<string, string> DmlSessionConfig(string name) =>
        IsUnfused(name) ? new Dictionary<string, string> { ["ep.dml.disable_graph_fusion"] = "1" } : new Dictionary<string, string>();
    /// <summary>융합 끈 이름의 요청이 실제로 쓸 세션을 정함 (GPU를 안 쓰면 원래 이름 세션과 같이 씀)</summary>
    /// <remarks>GPU에서 실패해 내려간 뒤엔 원래 이름의 CPU 전용 세션 (보통 세션은 융합한 GPU 세션일 수 있음)</remarks>
    /// <param name="name">요청한 세션 이름</param>
    /// <param name="cpuOnly">CPU 전용 요청인지</param>
    /// <param name="gpuWanted">설정·환경이 GPU를 쓰게 하는지</param>
    /// <param name="demoted">GPU 실행 실패로 내려간 모델인지</param>
    /// <returns>실제로 쓸 (세션 이름, CPU 전용 여부). 융합 안 끈 이름은 그대로</returns>
    internal static (string Name, bool CpuOnly) ResolveSession(string name, bool cpuOnly, bool gpuWanted, bool demoted)
    {
        if (!IsUnfused(name)) return (name, cpuOnly);   // 융합 안 끈 이름은 그대로
        if (cpuOnly || !gpuWanted) return (PlainName(name), cpuOnly);   // GPU를 안 쓰면 원래 이름 세션과 같이 씀
        return demoted ? (PlainName(name), true) : (name, false);   // 내려갔으면 원래 이름의 CPU 전용, 아니면 융합 끈 GPU 세션
    }

    /// <summary>모델 파일이 있는지</summary>
    public bool ModelExists(string fileName) => File.Exists(ModelPath(fileName));

    /// <summary>CPU 세션의 스레드 수 (Koharu만 Carrot처럼 min(8, 논리 코어), 나머지는 0 = ORT 기본)</summary>
    /// <param name="fileName">세션 이름 (융합 끈 이름도 됨)</param>
    internal static int CpuThreadsFor(string fileName) =>
        PlainName(fileName) == KoharuLayout.ModelFile ? Math.Max(1, Math.Min(8, Environment.ProcessorCount)) : 0;

    /// <summary>CPU 세션을 만듦 (정한 스레드 수가 없으면 전과 같은 기본 세션)</summary>
    private static InferenceSession CpuSession(string path, string fileName)
    {
        int threads = CpuThreadsFor(fileName);
        if (threads <= 0) return new InferenceSession(path);
        using var opt = new SessionOptions { IntraOpNumThreads = threads };   // ORT가 세션 생성 때 복사하므로 바로 해제해도 됨
        return new InferenceSession(path, opt);
    }

    /// <summary>세션 캐시 키 (CPU 전용은 따로)</summary>
    private static string Key(string fileName, bool cpuOnly) => cpuOnly ? fileName + "|cpu" : fileName;

    private readonly HashSet<string> _demoted = new();   // GPU에서 오류나 틀린 결과가 난 모델 (이후 CPU로만)
    private readonly List<InferenceSession> _retired = new();   // 내려진 GPU 세션 (쓰는 스레드가 있을 수 있어 Dispose까지 안 닫음)
    private readonly object _gpuRun = new();

    /// <summary>GPU 세션 실행을 한 줄로 세우는 잠금 (DirectML 세션은 여러 스레드의 동시 Run을 보장 안 함)</summary>
    public object GpuSync => _gpuRun;

    /// <summary>'자동'이 GPU를 쓰는 최소 전용 VRAM(MB). 내장 모델을 다 올리면 약 5GB라 작은 카드는 CPU보다 느려질 수 있음</summary>
    public const int AutoMinVramMb = 6000;
    private static readonly Lazy<int> BestVramMb = new(Runtime.SystemCheck.BestAdapterVramMb);

    /// <summary>지금 설정에서 내장 모델을 GPU(DirectML)에 올려도 되는지 (AppSettings.OnnxGpu)</summary>
    /// <remarks>Auto(기본)는 VRAM 6GB 이상이고 ComfyUI를 안 쓰는 작업일 때만 GPU (8GB 카드에서 SDXL과 VRAM을 다투지 않게)
    /// On=항상 GPU, Off=항상 CPU, NEKO_FORCE_CPU=1이 최우선</remarks>
    public bool GpuAllowed =>
        Allowed(settings.OnnxGpu, Environment.GetEnvironmentVariable("NEKO_FORCE_CPU") == "1", VramMb, JobUsesComfy ?? settings.UsesComfyApartFromTextRegen);

    /// <summary>ComfyUI를 안 쓰는 실행이라면 GPU를 쓰는지</summary>
    public bool GpuAllowedWithoutComfy =>
        Allowed(settings.OnnxGpu, Environment.GetEnvironmentVariable("NEKO_FORCE_CPU") == "1", VramMb, usesComfy: false);

    /// <summary>이번 실행이 ComfyUI를 쓰는지. 러너가 시작할 때(모델을 올리기 전에) 정함</summary>
    /// <remarks>null이면 설정으로 판단하되 글자 자리 다시 그리기는 뺌 (러너 준비를 안 거치는 길: 제자리 지우기·부위 감지·진단).
    /// 그 기능은 번역 실행에서만 돌고 그땐 값이 정해짐. 넣으면 SDXL을 안 쓰는 실행에서도 내장 AI가 CPU로 돎</remarks>
    public bool? JobUsesComfy { get; set; }

    /// <summary>전용 VRAM(MB)을 읽는 길 (시험이 바꿔 끼움, 기본은 레지스트리에서 한 번 읽은 값)</summary>
    internal Func<int> VramMb { get; init; } = () => BestVramMb.Value;

    /// <summary><see cref="GpuAllowed"/>의 판정만 떼어 낸 것 (시험이 표로 봄). VRAM은 Auto일 때만 물음</summary>
    /// <param name="onnxGpu">설정값 (Auto·On·Off)</param>
    /// <param name="forceCpu">NEKO_FORCE_CPU=1인지</param>
    /// <param name="vramMb">전용 VRAM(MB)을 읽는 함수</param>
    /// <param name="usesComfy">이번 실행이 ComfyUI를 쓰는지</param>
    /// <returns>GPU를 써도 되면 true</returns>
    internal static bool Allowed(string onnxGpu, bool forceCpu, Func<int> vramMb, bool usesComfy) => !forceCpu && onnxGpu switch
    {
        "On" => true,
        "Off" => false,
        _ => !usesComfy && vramMb() >= AutoMinVramMb,   // Auto: ComfyUI를 안 쓰고 VRAM이 충분할 때만 (글자 자리 다시 그리기도 SDXL을 씀)
    };

    /// <summary>모델 실행을 감쌈 (GPU 세션은 한 번에 하나씩, 실행 오류가 나면 그 모델을 CPU로 내리고 한 번 더)</summary>
    /// <param name="body">실행할 일. 다시 불려도 되어야 함 (안에서 Get으로 세션을 새로 받음)</param>
    /// <param name="files">쓰는 세션 이름들</param>
    /// <returns>body의 결과</returns>
    public T Guard<T>(Func<T> body, params string[] files)
    {
        foreach (var f in files) Get(f);   // 세션을 먼저 만들어야 GPU 여부를 앎
        bool gpu;
        lock (_lock) gpu = files.Any(_gpuKeys.Contains);
        if (!gpu) return body();   // CPU 세션이면 잠금 없이 바로
        lock (_gpuRun)
        {
            try { return body(); }
            // GPU 실행 오류 → 그 모델을 CPU로 내림
            catch (OnnxRuntimeException ex)
            {
                lock (_lock)
                {
                    foreach (var f in files.Where(_gpuKeys.Contains).ToArray())
                    {
                        _demoted.Add(f);
                        _gpuKeys.Remove(f);
                        if (_sessions.Remove(f, out var s) && !_sessions.ContainsValue(s)) _retired.Add(s);
                    }
                }
                if (Environment.GetEnvironmentVariable("NEKO_ONNX_DBG") == "1")
                    Console.Error.WriteLine($"[onnx] GPU 실행 실패 — CPU로 다시 돌려요 ({string.Join(", ", files)}): {ex.Message.Split('\n')[0]}");   // loc:none
                return body();   // Get이 _demoted를 보고 CPU 세션을 줌 (먼저 내려간 뒤 들어온 스레드도 같음)
            }
        }
    }

    /// <summary>모델 세션을 가져옴 (없으면 만들어 캐시). 설정이 허용하면 DirectML을 먼저 시도하고, 아니거나 안 되면 CPU</summary>
    /// <param name="fileName">모델 파일 이름 (융합 끈 이름도 가능)</param>
    /// <param name="cpuOnly">true면 CPU 세션으로 엶 (GPU에서 수치가 깨지는 모델용, 예: DeepCreamPy). GPU 세션과 따로 캐시</param>
    /// <returns>세션</returns>
    public InferenceSession Get(string fileName, bool cpuOnly = false)
    {
        lock (_lock)
        {
            // 융합 끈 이름이면 실제로 쓸 세션으로 바꿈
            if (IsUnfused(fileName))
                (fileName, cpuOnly) = ResolveSession(fileName, cpuOnly, gpuWanted: Environment.GetEnvironmentVariable("NEKO_FORCE_CPU") != "1" && GpuAllowed, demoted: _demoted.Contains(fileName));
            if (_sessions.TryGetValue(Key(fileName, cpuOnly), out var s)) return s;
            var path = ModelPath(fileName);
            if (!File.Exists(path))
                throw new FileNotFoundException(Loc.F($"엔진 모델이 없다냥: {fileName} — 설정 → 구성요소에서 설치해 줘냥."), path);

            InferenceSession session;
            string ep;
            bool gpu = false;
            if (cpuOnly)
            {
                session = CpuSession(path, fileName);
                ep = "CPU(pinned)";
            }
            else if (Environment.GetEnvironmentVariable("NEKO_FORCE_CPU") == "1")
            {
                session = CpuSession(path, fileName);
                ep = "CPU(forced)";
            }
            else if (!GpuAllowed || _demoted.Contains(fileName))
            {
                session = CpuSession(path, fileName);
                ep = _demoted.Contains(fileName) ? "CPU(GPU 실행 실패 뒤)" : "CPU(설정 — ComfyUI와 VRAM을 다투지 않게)";   // loc:none
            }
            else
            {
                // DirectML 어댑터를 0번부터 차례로 시도 (0번이 가상 어댑터일 수 있음). NEKO_DML_DEVICE=n으로 고정
                session = null!; ep = "";
                var forced = Environment.GetEnvironmentVariable("NEKO_DML_DEVICE");
                bool pinned = int.TryParse(forced, out var fd) && fd >= 0;
                var candidates = pinned ? new[] { fd } : new[] { 0, 1, 2, 3 };
                var errors = new List<string>();
                if (!pinned)
                {
                    // 먼저 고성능 GPU를 고르게 함 (0번은 노트북에서 보통 내장 그래픽). 이 옵션을 모르면 번호 순서로
                    try
                    {
                        using var opt = new SessionOptions();
                        foreach (var (key, value) in DmlSessionConfig(fileName)) opt.AddSessionConfigEntry(key, value);
                        opt.AppendExecutionProvider("DML", new Dictionary<string, string> { ["performance_preference"] = "high_performance", ["device_filter"] = "gpu" });
                        session = new InferenceSession(path, opt);
                        ep = "DirectML(high performance)";
                        gpu = true;
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"hp: {ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}");
                    }
                }
                // 고성능 선택이 안 됐으면 번호 순서로 시도
                if (session == null) foreach (var dev in candidates)
                {
                    try
                    {
                        using var opt = new SessionOptions();   // ORT가 세션 생성 때 복사하므로 바로 해제해도 됨
                        foreach (var (key, value) in DmlSessionConfig(fileName)) opt.AddSessionConfigEntry(key, value);
                        opt.AppendExecutionProvider_DML(dev);
                        session = new InferenceSession(path, opt);
                        ep = $"DirectML(device {dev})";
                        gpu = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"dev{dev}: {ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}");
                    }
                }
                if (session == null)
                {
                    // DirectML 불가 환경(원격 세션·구형 GPU 등)이면 CPU로
                    session = CpuSession(path, fileName);
                    ep = "CPU(fallback: " + string.Join(" | ", errors) + ")";
                }
            }
            // NEKO_ONNX_DBG=1이면 모델별 실행 공급자를 stderr에 적음 (조용한 CPU 폴백 확인용)
            if (Environment.GetEnvironmentVariable("NEKO_ONNX_DBG") == "1")
                Console.Error.WriteLine($"[onnx] {fileName}: {ep}");
            _sessions[Key(fileName, cpuOnly)] = session;
            if (gpu) _gpuKeys.Add(Key(fileName, cpuOnly));
            else _sessions.TryAdd(Key(fileName, true), session);   // GPU를 못 쓴 세션은 CPU 세션과 같아서 같이 걸어 둠 (CPU용을 또 열지 않게)
            return session;
        }
    }

    /// <summary>그 모델의 세션이 실제로 GPU(DirectML)에서 도는지 (세션이 없으면 만듦)</summary>
    public bool UsesGpu(string fileName)
    {
        Get(fileName);
        lock (_lock) return _gpuKeys.Contains(fileName);
    }

    /// <summary>그 모델을 이 실행 동안 CPU로 내림 (GPU가 오류 없이 틀린 결과를 낼 때). 다음 Get부터 CPU 세션을 줌</summary>
    public void Demote(string fileName)
    {
        lock (_lock)
        {
            _demoted.Add(fileName);
            _gpuKeys.Remove(fileName);
            if (_sessions.Remove(fileName, out var s) && !_sessions.ContainsValue(s)) _retired.Add(s);
        }
    }

    /// <summary>캐시된 세션 하나를 닫음 (검증용 CPU 세션 등). 같은 세션이 다른 키로도 걸려 있으면 그대로 둠</summary>
    public void Release(string fileName, bool cpuOnly)
    {
        lock (_lock)
        {
            string key = Key(fileName, cpuOnly);
            if (!_sessions.Remove(key, out var s)) return;
            _gpuKeys.Remove(key);
            if (!_sessions.ContainsValue(s)) s.Dispose();
        }
    }

    /// <summary>캐시된 세션을 모두 닫음</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var s in _sessions.Values.Concat(_retired).Distinct()) s.Dispose();
            _sessions.Clear();
            _retired.Clear();
            _gpuKeys.Clear();
        }
    }
}
