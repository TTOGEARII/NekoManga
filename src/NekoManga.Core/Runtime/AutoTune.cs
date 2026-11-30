using System.Globalization;

namespace NekoManga.Core.Runtime;

/// <summary>설치 PC 사양(그래픽카드·VRAM·RAM)에 맞춰 설정을 추천·적용함 (사용자 결정)</summary>
/// <remarks>
/// 기준은 실측: 8GB는 채색 1.5MP가 상한, 6GB는 --lowvram + 1.0MP. ComfyUI가 RAM을 13GB까지 써서 16GB 미만이면 미리 켜기·꺼두지 않기를 끔.
/// 전용 GPU가 없거나 엔진 빌드가 지원 안 하면 채색·엔진 검열제거를 끄고 내장 엔진만 씀.
/// 값이 이미 같으면 목록에 안 넣음 (사용자가 손댄 값이 바뀌는지 보고 고르게).
/// </remarks>
public static class AutoTune
{
    /// <summary>바꿀 설정 항목 하나 (Label·From·To·Why는 사용자에게 보여 주는 글)</summary>
    /// <param name="Key">적용 분기 식별자 (표시 문구와 분리해 라벨을 고쳐도 Apply가 안 깨지게)</param>
    public sealed record Change(string Key, string Label, string From, string To, string Why, Action<AppSettings> Apply);

    /// <summary>PC 사양에 맞춘 추천 계획</summary>
    /// <param name="Vendor">"nvidia"|"nvidia-old"|"amd"|"none"</param>
    public sealed record Plan(string Vendor, string GpuName, int VramMb, double RamGb, IReadOnlyList<Change> Changes)
    {
        /// <summary>화면에 보일 하드웨어 한 줄 (카드 이름 · VRAM · RAM)</summary>
        public string HardwareLine =>
            (GpuName.Length > 0 ? GpuName : Vendor switch { "amd" => Loc.T("AMD Radeon (이름 미확인)"), "nvidia" or "nvidia-old" => Loc.T("NVIDIA (이름 미확인)"), _ => Loc.T("전용 그래픽카드 없음") }) +
            (VramMb > 0 ? $" · VRAM {VramMb / 1024.0:0.#}GB" : "") +
            (RamGb > 0 ? $" · RAM {RamGb:0}GB" : "");
        /// <summary>바꿀 항목을 줄마다 풀어 쓴 글 (없으면 바꿀 것 없다는 안내)</summary>
        public string Summary => Changes.Count == 0
            ? Loc.T("지금 설정이 이 PC에 맞는다냥 — 바꿀 것이 없다냥.")
            : string.Join("\n", Changes.Select(c => $"• {c.Label}: {c.From} → {c.To}  ({c.Why})"));
    }

    /// <summary>현재 설정과 견줘 바꿀 항목을 계산함 (적용은 안 함)</summary>
    /// <returns>추천 계획</returns>
    /// <remarks>nvidia-smi 조회가 1~2초 걸릴 수 있어 UI 스레드 밖에서 부를 것</remarks>
    public static Plan Build(AppSettings s) => Build(s, SystemCheck.QueryNvidiaAll());

    /// <summary>이미 물어 둔 nvidia-smi 목록으로 계획을 세움</summary>
    /// <param name="smi">SystemCheck.QueryNvidiaAll 결과</param>
    /// <returns>추천 계획</returns>
    /// <remarks>
    /// nvidia-smi는 한 흐름에 한 번만 물음 (따로 부르면 멈춘 nvidia-smi를 8초씩 두 번 기다림)
    /// 설치 창은 점검에 쓴 목록을 그대로 넘김
    /// </remarks>
    public static Plan Build(AppSettings s, IReadOnlyList<SystemCheck.Gpu> smi) => Build(s, smi, SystemCheck.DisplayAdapters(), SystemCheck.RamGb());

    /// <summary>하드웨어에서 읽은 것을 받아 카드 고르기부터 계획까지 이음</summary>
    /// <param name="smi">nvidia-smi 목록</param>
    /// <param name="adapters">레지스트리의 디스플레이 어댑터 이름들</param>
    /// <param name="ram">RAM (GB)</param>
    /// <returns>추천 계획</returns>
    /// <remarks>카드 고르기·VRAM·'너무 오래됨' 판정이 모두 같은 목록에서 나옴 (nvidia-smi가 VRAM을 못 준 카드와 AMD만 레지스트리를 읽음)</remarks>
    internal static Plan Build(AppSettings s, IReadOnlyList<SystemCheck.Gpu> smi, IReadOnlyList<string> adapters, double ram)
    {
        var (vendor, name) = SystemCheck.JudgeVendor(smi, adapters);
        if (s.GpuVendor != "auto") { vendor = s.GpuVendor; name = SystemCheck.AdapterNameFor(vendor, adapters); }   // 고른 벤더의 카드 이름으로만 판정함
        int vram = 0;
        bool nvidia = vendor is "nvidia" or "nvidia-old";
        // 엔진이 쓸 카드 한 장(PickNvidiaGpu)의 VRAM·이름을 씀 (레지스트리 첫 키는 뽑은 옛 카드의 흔적일 수 있음)
        var nv = nvidia ? SystemCheck.PickNvidiaGpu(smi) : null;
        if (nv != null) { vram = nv.MemoryMb; name = nv.Name; }
        if (vram == 0 && name.Length > 0) vram = SystemCheck.AdapterVramMb(name);   // smi가 VRAM을 못 준 카드·AMD는 레지스트리로
        return BuildFor(s, vendor, name, vram, ram, nvidia && SystemCheck.NvidiaTooOld(smi, adapters));
    }

    /// <summary>계획을 세움 (하드웨어를 묻지 않음)</summary>
    /// <param name="vendor">"nvidia"|"nvidia-old"|"amd"|"none"</param>
    /// <param name="name">카드 이름 (모르면 빈 글)</param>
    /// <param name="vram">VRAM (MB). 모르면 0</param>
    /// <param name="ram">RAM (GB). 모르면 0</param>
    /// <param name="gpuTooOld">NVIDIA 카드가 어느 묶음으로도 채색 엔진을 못 돌리는 세대면 true</param>
    /// <returns>추천 계획</returns>
    internal static Plan BuildFor(AppSettings s, string vendor, string name, int vram, double ram, bool gpuTooOld = false)
    {
        var ch = new List<Change>();
        var d = new AppSettings(); // 기본값 원본
        string Mp(double v) => v <= 0 ? Loc.T("원본 크기") : v.ToString("0.#", CultureInfo.InvariantCulture) + "MP";   // 해상도 표기 (0 이하면 원본 크기)

        // 케플러·페르미는 구형 묶음도 못 돌림 → VRAM에 맞춰 낮추지 않고 GPU 없는 PC처럼 채색을 끔
        bool gpuUsable = vendor is "nvidia" or "nvidia-old" or "amd"
                         && (vendor != "amd" || name.Length == 0 || SystemCheck.LooksRocmSupported(name))
                         && !gpuTooOld;
        string why = vendor == "none" ? Loc.T("전용 그래픽카드가 없다냥")
                   : gpuTooOld ? Loc.T("그래픽카드가 너무 오래돼 채색 엔진을 돌릴 수 없다냥")
                   : Loc.T("엔진 빌드가 이 그래픽카드를 지원하지 않는다냥");
        if (!gpuUsable)
        {
            if (s.EnableAutoColor) ch.Add(new("color-off", Loc.T("자동 채색"), Loc.T("켬"), Loc.T("끔"), why, x => x.EnableAutoColor = false));
            if (s.DecensorMode is "ComfyRegen" or "ComfyCustom") ch.Add(new("decensor-basic", Loc.T("검열 제거 방식"), s.DecensorMode, Loc.T("기본 (내장 모델)"), why, x => x.DecensorMode = "Basic"));
            if (s.TextRegen) ch.Add(new("textregen-off", Loc.T("글자 자리 다시 그리기"), Loc.T("켬"), Loc.T("끔"), why, x => x.TextRegen = false));
            if (s.EnableSelfTraining) ch.Add(new("selftrain-off", Loc.T("자가 학습"), Loc.T("켬"), Loc.T("끔"), why, x => x.EnableSelfTraining = false));
        }
        else if (vram > 0)
        {
            // VRAM 등급: 8GB 미만 빠듯(--lowvram·1.0MP), 8~12GB 표준(1.5MP), 12GB 이상 여유(2.0MP)
            // 재생성 축소(regen-mp)는 제안 안 함 (영역마다 RegenCropSize로 잘라 보내서 쪽 전체 축소가 필요 없음)
            double colorMp = vram < 8000 ? 1.0 : vram < 12000 ? 1.5 : 2.0;
            string tier = $"VRAM {vram / 1024.0:0.#}GB";
            bool lowvram = vram < 8000;
            if (Math.Abs(s.ColorMegapixels - colorMp) > 0.01) ch.Add(new("color-mp", Loc.T("채색 해상도"), Mp(s.ColorMegapixels), Mp(colorMp), tier, x => x.ColorMegapixels = colorMp));
            // 선화 해상도는 빠듯한 카드에서만 낮춤 (넉넉한 카드에서 사용자가 올린 값은 건드릴 이유 없음)
            if (lowvram && s.PreprocResolution > 1024) ch.Add(new("preproc-res", Loc.T("선화 추출 해상도"), s.PreprocResolution.ToString(), "1024", tier, x => x.PreprocResolution = 1024));
            if (lowvram && s.RegenPreprocResolution > 1024) ch.Add(new("regen-res", Loc.T("재생성 선화 해상도"), s.RegenPreprocResolution.ToString(), "1024", tier, x => x.RegenPreprocResolution = 1024));
            // 글자 자리 다시 그리기의 선화 해상도도 같이 낮춤 (설정 창에 칸이 없어 직접 낮출 수 없음)
            if (lowvram && s.TextRegenPreprocResolution > 1024) ch.Add(new("textregen-res", Loc.T("글자 자리 선화 해상도"), s.TextRegenPreprocResolution.ToString(), "1024", tier, x => x.TextRegenPreprocResolution = 1024));
            var args = s.ComfyExtraArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            bool hasLow = args.Contains("--lowvram") || args.Contains("--novram");
            if (lowvram && !hasLow)
            {
                var to = string.Join(' ', args.Append("--lowvram"));
                ch.Add(new("extra-args", Loc.T("엔진 인자"), args.Count == 0 ? Loc.T("(없음)") : s.ComfyExtraArgs, to, tier + Loc.T(" — 메모리 절약 모드"), x => x.ComfyExtraArgs = to));
            }
            else if (!lowvram && args.Contains("--lowvram"))
            {
                var to = string.Join(' ', args.Where(a => a != "--lowvram"));
                ch.Add(new("extra-args", Loc.T("엔진 인자"), s.ComfyExtraArgs, to.Length == 0 ? Loc.T("(없음)") : to, tier + Loc.T(" — 절약 모드 불필요"), x => x.ComfyExtraArgs = to));
            }
        }

        // 엔진 상주: GPU를 못 쓰거나 RAM이 16GB 미만이면 평소엔 꺼 둠 (ComfyUI가 RAM을 13GB까지 씀)
        string? warmWhy = !gpuUsable ? why
                        : ram > 0 && ram < 15.5 ? Loc.F($"RAM {ram:0}GB — 엔진이 메모리를 10GB 넘게 써서 평소엔 꺼 두는 게 낫다냥") : null;
        if (warmWhy != null)
        {
            if (s.PrewarmComfyOnLaunch) ch.Add(new("prewarm-off", Loc.T("엔진 미리 켜기"), Loc.T("켬"), Loc.T("끔"), warmWhy, x => x.PrewarmComfyOnLaunch = false));
            if (s.KeepComfyWarm) ch.Add(new("keepwarm-off", Loc.T("엔진 꺼두지 않기"), Loc.T("켬"), Loc.T("끔"), warmWhy, x => x.KeepComfyWarm = false));
        }
        return new Plan(vendor, name, vram, ram, ch);
    }

    /// <summary>Build가 낸 계획을 설정에 적용함 (저장은 호출자가)</summary>
    /// <param name="p">Build가 낸 계획</param>
    public static void Apply(AppSettings s, Plan p)
    {
        foreach (var c in p.Changes) c.Apply(s);
    }
}
