using NekoManga.Core.Comfy;
using NekoManga.Core.Decensor;
using NekoManga.Core.Engine;
using OpenCvSharp;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Pipeline;

/// <summary>한 장의 진행 보고</summary>
/// <param name="File">원고의 전체 경로 (메인 창이 행을 찾는 키, 이름만 주면 vol1\01.jpg·vol2\01.jpg가 한 행에 겹침)</param>
/// <param name="Percent">진행률 0~100 (-1은 진행률을 안 바꾸는 경고 보고)</param>
/// <param name="ReviewSummary">검토 대기로 남은 장이면 그 장의 감지 요약(아니면 null) — 화면이 '검토 대기 (더블클릭해 수정) · 요약'으로 다시 짓는다.
/// 전에는 화면이 <c>Stage</c>가 "검토 대기 · "로 시작하는지를 봤다 — 상태 글은 화면 언어를 따라 바뀌므로(Loc) 견주는 데 쓰지 않는다.</param>
/// <param name="TranslateFailed">번역이 실패해 검열을 지운 그림을 번역 없이 저장한 장 (끝 줄에서, 실패가 아니라 결과물이 있음). 메인 창이 이 표시로 셈 (글을 견주지 않음)</param>
/// <param name="Warning">끝난 장에 달린 경고 (끝 줄에서 — Stage의 ⚠ 뒤와 같은 글), 없으면 null</param>
public record PageProgress(string File, string Stage, double Percent, bool Done = false, string? Error = null, string? ReviewSummary = null, bool TranslateFailed = false, bool DecensorOnly = false, string? Warning = null);

/// <summary>페이지 처리 파이프라인
///
///   원고 → [검열제거: 검열 감지(Aletheia Lens + 기존 흰선 보완) → (검토) → 기본(Aletheia DeepCreamPy, 기존 흰선은 LaMa) / 재생성·커스텀(ComfyUI)]
///        → [번역: 내장 엔진이 글자 감지→OCR→번역→글자 지움, 검열을 지운 그림에서]
///        → [자동채색: ComfyUI SDXL]
///        → [식자: 번역문을 C#으로 렌더]
///        → 완성본
///
/// 번역·기본 검열제거는 전부 프로세스 안(ONNX)에서 돌고, 채색·재생성·커스텀 검열제거와 글자 자리 다시 그리기(기본 끔)만 ComfyUI가 필요하다.
/// 검열 감지·기본 복원은 2026-11-09에 Aletheia Lens 이식(AletheiaDecensor)으로 교체했고, 옛 경로('이전 방식' 엔진 = CensorNet/규칙 + LaMa)는
/// 2026-11-12 사용자 선택으로 삭제 — CensorNet·규칙 감지기는 Aletheia의 보완(흰 막대·색 검열)으로만 남는다.</summary>
public partial class PipelineRunner(AppSettings settings) : IDisposable
{
    private readonly OnnxEnv _onnx = new(settings);
    private AletheiaDecensor? _aletheia;
    private AletheiaDecensor Aletheia => _aletheia ??= new AletheiaDecensor(settings, _onnx);
    /// <summary>시험용 — 모델 없이 파이프라인을 돌릴 때 감지기를 바꿔 끼운다(규칙 감지기 등). 있으면 준비 단계의 Aletheia 모델 확인도 건너뛴다.
    /// ('이전 방식' 엔진이 있을 때는 그 규칙 감지기가 이 역할을 했다.)</summary>
    internal Func<Mat, IReadOnlyList<Rect>?, Mat?>? DetectorOverride { get; set; }
    /// <summary>시험용: 번역 단계 (글자 감지·읽기·번역·지우기)를 모델 없이 갈아 끼움. 있으면 번역 엔진을 안 만듦</summary>
    /// <remarks>검열 제거와 역식의 차례·넘기는 그림을 볼 때 씀 (<c>SeparateStagesTests</c>)</remarks>
    internal Func<TranslateCall, PageTranslation>? TranslatePageOverride { get; set; }
    /// <summary>번역 단계 한 번의 부름 (<see cref="TranslatePageOverride"/>가 받음)</summary>
    /// <param name="Previous">지킬 전의 블록 (다시 지우기면 그 장의 식자 블록)</param>
    /// <param name="Next">미리 읽어 두라고 알린 다음 쪽</param>
    /// <param name="EraseOnly">글만 다시 지우는 부름인지</param>
    /// <param name="Order">그 쪽의 차례 (이번 실행의 장 목록에서, 번역은 차례대로 돌지 않음). 다시 지우기는 -1</param>
    /// <param name="Sfx">대사에서 뺄 효과음 자리 (0~1000, Carrot 방식), 아니면 null</param>
    /// <param name="Only">번역할 자리만 정해 준 부름이면 그 자리 (번역본에서 못 가져온 글), 쪽 전체면 null</param>
    /// <param name="Fill">번역본에서 못 가져온 글을 번역해 넣는 부름인지</param>
    /// <param name="Titles">찾은 제목 묶음을 받아 원문 그대로 둘 것을 고르는 함수, 안 고르는 부름이면 null</param>
    /// <param name="Source">원본 언어가 '자동'일 때 가린 언어 (엔진이 그 언어로 읽음), 직접 고른 작업·못 가린 장이면 null</param>
    /// <param name="Scan">검열을 지운 쪽이면 지우기 전의 원고 (쪽 그림을 보고 번역하는 번역기에 보낼 그림), 아니면 null</param>
    internal sealed record TranslateCall(string Work, string WorkDir, string Key, IReadOnlyList<TextBlockInfo>? Previous, string? Next, bool EraseOnly, int Order = -1, IReadOnlyList<Rect2d>? Sfx = null,
        IReadOnlyList<Rect>? Only = null, bool Fill = false, Func<PageTitles, TitleKeep>? Titles = null, string? Source = null, string? Scan = null);
    /// <summary>시험용: 원본 언어를 가릴 때의 쪽 읽기를 모델 없이 갈아 끼움 (원고 쪽 → 블록마다 읽은 글)</summary>
    internal Func<string, IReadOnlyList<string>>? SourceReadOverride { get; set; }
    /// <summary>시험·하네스용: Codex가 준비됐는지를 갈아 끼움 (작업 하나 동안 한 번 물음), null이면 설치·홈 확인</summary>
    internal static Func<bool>? CodexReadyOverride { get; set; }
    /// <summary>Codex가 준비됐는지 — 설치돼 있고 로그인 자리가 있음 (설정 사본으로 도는 시험·하네스는 없음)</summary>
    private bool CodexReady() => CodexReadyOverride?.Invoke() ?? (Codex.CodexCli.FindExe(settings.RuntimeRoot) != null && Codex.CodexLaunch.Home() != null);
    /// <summary>시험용: 효과음 자리 찾기(Koharu)를 모델 없이 갈아 끼움 (원고 쪽 → 효과음 영역)</summary>
    internal Func<Mat, KoharuManifest>? KoharuOverride { get; set; }
    /// <summary>시험용: 번역본 가져오기의 글줄 감지(PP-OCR)를 모델 없이 갈아 끼움 (겹쳐 맞춘 번역본 쪽 → 글줄 상자)</summary>
    internal Func<Mat, IReadOnlyList<Rect>>? OverlayLinesOverride { get; set; }
    /// <summary>시험용: 번역본 가져오기의 효과음 글자 찾기(Koharu)를 모델 없이 갈아 끼움 (겹쳐 맞춘 번역본 쪽 → 효과음 글자 마스크, 쪽 크기)</summary>
    internal Func<Mat, Mat?>? OverlaySfxOverride { get; set; }
    /// <summary>시험용: 구성요소 받기를 HTTP 없이 갈아 끼움 (효과음 자리 찾기·글줄 감지 모델)</summary>
    internal Func<Runtime.Component, IProgress<Runtime.InstallProgress>, CancellationToken, Task>? InstallOverride { get; set; }
    /// <summary>시험용: 번역본 가져오기의 글자 감지 대역 (쪽 → 블록·획 마스크)</summary>
    internal Func<Mat, (IReadOnlyList<Rect> Blocks, Mat TextMask)>? OverlayDetectOverride { get; set; }
    /// <summary>시험용: 번역본에서 말풍선을 가져올 때의 검열 감지를 모델 없이 갈아 끼움 (겹쳐 맞춘 번역본 쪽 → 검열 마스크, null이면 못 찾음)</summary>
    internal Func<Mat, Mat?>? OverlayCensorOverride { get; set; }
    /// <summary>시험용 이음새 — 기본 복원(Aletheia·LaMa)을 모델 없이 갈아 끼운다: (그림, 마스크) → 그림을 제자리에서 고친다. 러너가 복원에 무엇을 넘기는지, 그 뒤 단계가 복원된 그림을 받는지 본다.</summary>
    internal Action<Mat, Mat>? RepairOverride { get; set; }
    /// <summary>시험용: 채색(ComfyUI)을 갈아 끼움 (작업 그림 경로 → 채색한 그림 경로). 있으면 ComfyUI를 안 띄움</summary>
    internal Func<string, string>? ColorizeOverride { get; set; }
    /// <summary>시험용: ComfyUI 서버 대신 쓸 클라이언트. 있으면 서버를 안 띄움</summary>
    internal ComfyClient? ClientOverride { get; set; }
    private string? _refImageName;   // IPAdapter용으로 업로드한 표지 (서버에 없으면 null)
    /// <summary>표지에서 새로 뽑은 캐릭터 색 태그를 받는 곳 (러너 스레드에서 부름)</summary>
    /// <remarks>러너가 설정 사본으로 돌 때 씀: 사본을 저장하면 그사이 사용자가 바꾼 설정을 옛 값으로 덮음</remarks>
    public Action<string>? ColorRefTagsCached { get; set; }
    /// <summary>마지막 작업의 번역기 요약 (무료 돌려쓰기가 쓴 서비스·빠진 서비스). 없으면 null</summary>
    public string? TranslatorNote { get; private set; }
    /// <summary>마지막 작업의 번역기 요약에 고른 대로 안 된 것이 있는지</summary>
    public bool TranslatorNoteLook { get; private set; }
    /// <summary>그것이 ChatGPT 계정·거절 쪽의 일인지 (고치는 설정 자리가 다름)</summary>
    public bool TranslatorNoteAtChatGpt { get; private set; }
    /// <summary>마지막 작업에서 SDXL로 다시 그린 글자 자리 수 (저장된 것만)</summary>
    public int RedrawnSpots { get; private set; }
    /// <summary>마지막 작업에서 자리마다 고를 수 있게 그리기 전 그림을 남긴 쪽들 (원고 경로, 끝난 차례)</summary>
    public IReadOnlyList<string> RedrawnFiles => _redrawnFiles;
    private readonly List<string> _redrawnFiles = [];
    /// <summary>마지막 작업이 원본 언어를 가린 결과의 알림 글 (원본 언어가 '자동'인 작업만, 아니면 null)</summary>
    public string? SourceNote { get; private set; }
    /// <summary>원본 언어 '자동'이 표본을 뽑을 책의 쪽 전부 (차례대로). 없으면 이번 작업의 쪽</summary>
    /// <remarks>멈췄다 이어서 하는 작업은 남은 쪽만 받음 — 그 몇 쪽으로 다시 가리면 앞에서 돌린 쪽과 다른 언어가 될 수 있어 메인 창이 목록 전체를 넘김</remarks>
    public IReadOnlyList<string>? SourceBook { get; set; }
    /// <summary>시험용: 작업 폴더를 %AppData% 대신 이 폴더 아래에 만듦 (사용자 폴더를 안 건드리게)</summary>
    internal string? WorkRootOverride { get; set; }
    /// <summary>시험용: 가장 최근에 준비한 작업의 폴더 경로 (중간 그림을 처음 쓸 때 생겨서 아무 단계도 안 돌면 없음)</summary>
    internal string? LastWorkDir { get; private set; }
    /// <summary>ComfyUI에 올리는 입력 파일 이름의 꼬리표 (같은 ComfyUI를 쓰는 다른 창의 작업과 이름이 같으면 먼저 끝난 쪽이 상대 입력을 지우므로)</summary>
    private readonly string _tag = Guid.NewGuid().ToString("N")[..4];
    private int _promptSeq;
    /// <summary>프롬프트 하나의 SaveImage 접두사 (<c>nm_&lt;종류&gt;_&lt;꼬리표&gt;_&lt;순번&gt;</c>, 프롬프트마다 다름)</summary>
    /// <remarks>ComfyUI는 직전과 똑같은 그래프면 노드를 다시 안 돌리고 지난번 결과(파일 이름)를 그대로 답함.
    /// 프롬프트가 끝나면 출력 파일을 지우므로 접두사가 같으면 이미 지운 파일을 가리켜 실패하기에 매번 바꿈. 꼬리표가 들어 있어 이 접두사로 훑어 지워도 다른 창의 출력은 안 걸림</remarks>
    internal string NextOutputPrefix(string kind) => $"nm_{kind}_{_tag}_{Interlocked.Increment(ref _promptSeq)}";

    /// <summary>그림 하나를 올려 워크플로 하나를 돌리고 결과를 넘김 (채색·커스텀 검열 제거·표지 색 태그 뽑기)</summary>
    /// <remarks>take는 출력 파일이 아직 있을 때 불리고, 그 뒤 어떻게 끝나든 ComfyUI 폴더에는 안 남김: 올린 입력은 답을 못 받았어도 부탁한 이름으로 치움.
    /// 기다리다 그만두면 (시간 초과·연결 오류) 그 프롬프트를 거둠 (안 거두면 서버가 끝까지 돌아 치운 뒤에 출력이 남음). 사용자 취소는 WaitAsync·QueuePromptAsync가 이미 거둠</remarks>
    /// <param name="uploadName">올릴 때 부탁한 파일 이름</param>
    /// <param name="graphFor">서버가 준 파일 이름을 받아 그래프를 짓는 함수</param>
    /// <param name="take">출력 파일이 있을 때 결과를 꺼내는 함수</param>
    /// <returns>take가 돌려준 값</returns>
    internal static async Task<T> RunOneImageWorkflowAsync<T>(ComfyClient client, string comfyRoot, string comfyOutputDir, byte[] png, string uploadName, string? outPrefix,
        Func<string, JsonObject> graphFor, TimeSpan timeout, Func<ComfyClient.ComfyResult, T> take, CancellationToken ct)
    {
        string? up = null, pid = null;
        ComfyClient.ComfyResult? r = null;
        try
        {
            up = await client.UploadImageAsync(png, uploadName, ct);
            pid = await client.QueuePromptAsync(graphFor(up), ct);
            r = await client.WaitAsync(pid, comfyOutputDir, timeout, ct);
            return take(r);
        }
        catch (Exception) when (pid != null && r == null && !ct.IsCancellationRequested)
        {
            await client.CancelPromptAsync(pid);   // 되는 데까지만 (던지지 않음)
            throw;
        }
        finally { WorkFolders.RemoveComfyFiles(comfyRoot, r?.OutputFiles, outPrefix, up, uploadName); }
    }
    private readonly ComfyServer _server = new(settings);

    /// <summary>시험용: 프로세스·HTTP 없는 가짜 장부의 ComfyServer를 넣음</summary>
    internal PipelineRunner(AppSettings s, ComfyServer server) : this(s) => _server = server;

    /// <summary>한 실행의 공유 상태 (PrepareAsync가 채우고 Stage1·Stage2가 같이 씀)</summary>
    private sealed class RunContext
    {
        public required IProgress<PageProgress> Progress;
        public EmbeddedTranslator? Translator;
        /// <summary>이번 실행이 번역을 하는지 (번역 엔진이 있거나 시험 대역이 있음)</summary>
        public bool Translate;
        /// <summary>원본 언어가 '자동'인 작업이 가린 언어 (직접 고른 작업·안 가린 실행은 null)</summary>
        public string? Source;
        /// <summary>원본 언어가 '자동'일 때 글을 다시 지우는 엔진 (장마다 가린 언어별로 하나씩)</summary>
        public readonly Dictionary<string, EmbeddedTranslator> Erasers = [];
        /// <summary>이번 실행이 효과음 Carrot 방식인지 (번역 + SfxFlowInUse, 다시 렌더링은 아님) — 쪽마다 효과음 자리를 찾아 기록하고 대사에서 뺌</summary>
        public bool SfxFlow;
        /// <summary>기록이 있어도 효과음 자리를 다시 찾는지 ('효과음 다시 찾기')</summary>
        public bool SfxRefind;
        /// <summary>제목·그림 속 글 후보를 기록하는 작업이면 그 상태 (원고에서 번역 + 번역본 아님 + Codex 준비), 아니면 null</summary>
        public TextJob? Texts;
        /// <summary>효과음 자리 찾기 (효과음 흐름이나 번역본 가져오기이고 시험 대역이 없을 때)</summary>
        public KoharuLayout? Koharu;
        /// <summary>미리 찾기 시작한 다음 쪽의 효과음 자리 (원고 경로 → 찾는 일)</summary>
        public readonly Dictionary<string, Task<KoharuManifest>> SfxAhead = [];
        /// <summary>번역본 가져오기면 그 쪽들과 글자 감지기 (아니면 null)</summary>
        public EditionDonors? Donors;
        /// <summary>번역본에서 못 가져온 글을 번역 못 하는 까닭 (엔진이 없을 때, 작업에 한 번만 알림)</summary>
        public string? FillMissing;
        public bool FillWarned;
        public Engine.TextDetector? OverlayDetector;
        /// <summary>번역본 쪽의 글줄 감지 (번역본 가져오기의 글 자리 — 진짜 감지기일 때만)</summary>
        public Engine.PpOcr? OverlayLines;
        /// <summary>번역본에서 말풍선을 가져올 때 규칙이 그만두려는 조각을 다시 보는 검열 감지기 (모델이 없으면 null — 그때는 규칙만)와, 쪽끼리 같이 쓰는 잠금</summary>
        public Engine.AletheiaDetector? OverlayCensor;
        public readonly object OverlayCensorGate = new();
        public required LamaInpainter Lama;
        public bool ComfyRegen, ComfyCustom;
        /// <summary>재생성·커스텀의 '부위 통째 다시 그리기'용 부위 감지기 — 그 모드이고 설정이 켜져 있을 때만. 모델이 없으면(IsReady false) 확장 경로만.</summary>
        public BodyPartDetector? BodyParts;
        public JsonObject? CustomDecensor, CustomColor;
        public ComfyClient? Client;
        public string ComfyOutputDir = "";
        public required string WorkDir;
        /// <summary>이번 실행의 원고 전체 경로 키 (결과물·옛 이름 옮기기가 목록의 원고 파일을 안 건드리게)</summary>
        public HashSet<string> FileKeys = new(StringComparer.Ordinal);
        /// <summary>결과 경로를 정한 설정 사본 (RunAsync 시작 때 박제, 결과 자리 충돌 안내가 씀)</summary>
        public AppSettings? PathSettings;
        /// <summary>이번 실행에서 장이 차지한 결과 자리 → 그 원고 (검사를 통과한 장만 넣음, 같은 자리로 떨어지는 뒤 장은 실패: ResultSlotConflict ②)</summary>
        public Dictionary<string, string> TakenSlots = new(StringComparer.Ordinal);
        public CancellationToken Ct;
        /// <summary>검토 흐름 — 감지가 비어도 사용자가 칠할 수 있게 빈 마스크를 만들고, 마스크 사이드카를 남긴다.</summary>
        public bool Review;
        /// <summary>페이지별 검토 흐름 (검토 대기 알림은 RunPerPageAsync가 한다).</summary>
        public bool PerPage;
        /// <summary>이번 실행의 장 전부 (차례대로, 번역 걸음이 다음 장을 번역 쪽에 미리 알릴 때 봄: NextToTranslate). 다시 렌더링에는 없음</summary>
        public IReadOnlyList<ReviewPage>? Pages;
        /// <summary>두 단계로 도는지 (번역 + 검열 제거): 모든 쪽 복원 → 모든 쪽 역식. 다시 렌더링은 false</summary>
        public bool Phases;
    }

    /// <summary>원고들을 파이프라인으로 처리함 (본 작업)</summary>
    public async Task RunAsync(IReadOnlyList<string> files, IProgress<PageProgress> progress, CancellationToken ct)
    {
        // 이 작업의 ComfyUI 사용 (PrepareAsync의 EnsureRunningAsync가 잡음)은 끝나면 놓음, 취소·예외로 끝나도
        // KeepComfyWarm=false여도 다른 사용자 (작업 중에 열린 결과 창의 [채색부터 다시] 등)가 쥐고 있으면 서버는 안 끔 (ComfyServer)
        try { await RunCoreAsync(files, progress, ct); }
        finally { _server.Release(); }
    }

    /// <summary>준비한 뒤 장마다 1차·2차를 돌림 (검토 흐름이면 그 방식대로, 번역 + 검열 제거면 모든 장의 복원 뒤 역식)</summary>
    private async Task RunCoreAsync(IReadOnlyList<string> files, IProgress<PageProgress> progress, CancellationToken ct)
    {
        if (files.Count == 0) return;
        (SourceNote, RedrawnSpots) = (null, 0);
        _redrawnFiles.Clear();
        var pathSettings = settings.ShallowClone();   // 결과 경로는 지금의 출력 폴더로 (준비 중 설정 창에서 바꿔도 이 작업은 시작 때 폴더에 씀)
        var cx = await PrepareAsync(files, progress, needTranslator: settings.EnableTranslate, ct);
        cx.PathSettings = pathSettings;
        var pages = new List<ReviewPage>(files.Count);
        foreach (var f in files)
        {
            var stem = OutputStemFor(pathSettings, f);
            var pg = new ReviewPage(f) { OutPath = OutputPathFor(pathSettings, f), Stem = stem, WorkKey = $"{pages.Count:D4}_{stem}", FromSource = true };
            // 드물게 둘이 같은 결과 자리로 떨어짐 (출력 폴더 고정 + 상위 폴더 이름까지 같은 두 화: A\ch1\001.jpg·B\ch1\001.jpg)
            // 1차의 결과 자리 검사가 실제로 차지한 장만 쓰게 하고 나머지는 실패로 둠 (목록 순서로 미리 정하면 자리의 사이드카 주인이 뒤에 올 때 둘 다 막힘)
            pages.Add(pg);
        }

        // ── 검토 흐름 (2026-10-20 "감지 → 사용자가 마스크 추가 → 제거", 2026-10-21 페이지별 방식 추가)
        //    Window: 모든 페이지 1차 → 검토 창 하나(ReviewMasks) → 모든 페이지 2차 (옛 방식)
        //    PerPage: 1차를 돌리며 감지 0인 페이지는 곧장 2차 큐로, 감지된 페이지는 '검토 대기'(PageWaiting)로 두고 ConfirmPage가 오면 2차 큐로.
        //    둘 다 아니면(설정 꺼짐·헤드리스) 페이지마다 1차·2차를 이어서 돈다.
        //    번역 + 검열 제거(Phases)면 셋 다 2차 = 복원 걸음만, 역식은 모든 장이 끝난 뒤 쪽 차례대로(LetterPhaseAsync).
        bool windowReview = settings.EnableDecensor && settings.DecensorReview && settings.DecensorReviewMode == "Window" && ReviewMasks != null;
        bool perPage = settings.EnableDecensor && settings.DecensorReview && settings.DecensorReviewMode == "PerPage" && PageWaiting != null;
        cx.Review = windowReview || perPage;
        cx.PerPage = perPage;
        cx.Pages = pages;
        cx.Phases = cx.Translate && settings.EnableDecensor;   // 화 전체의 검열 제거 → 역식 (사용자 결정)
        try
        {
            if (windowReview) await RunWindowReviewAsync(cx, pages, ct);
            else if (perPage) await RunPerPageAsync(cx, pages, ct);
            else
            {
                for (int i = 0; i < pages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    try { Stage1(cx, pages[i]); await (cx.Phases ? RestoreStep(cx, pages[i], i) : Stage2(cx, pages[i], i)); }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }   // 사용자 취소만 전체 중단 (HTTP 시간 초과도 같은 예외라 그 장만 실패)
                    catch (Exception ex) { Fail(cx, pages[i], ex); }
                }
            }
            if (cx.Phases) await LetterPhaseAsync(cx, pages, ct);   // 2단계: 복원이 끝난 쪽들을 쪽 차례대로 역식
        }
        finally
        {
            // 먼저 쓴 검열 제거 결과만 남은 쪽은 끝 줄로 알림 (파일은 안 씀 → 창 닫기의 기다림 안에 끝남)
            foreach (var pg in pages)
                if (pg.Provisional && pg.Error == null)
                    progress.Report(new(pg.File, Loc.T("끝나기 전에 멈춰 검열 제거만 저장했다냥") + WarnSuffix(pg), 100, Done: true, DecensorOnly: true, Warning: pg.Warning));
            // 미리 읽던 다음 쪽이 남았으면 (멈춤·실패) 끝나기를 기다려 치움: 이 뒤에 모델이 내려감
            if (cx.Translator != null) await cx.Translator.DropPrefetchedAsync();
            TranslatorNote = cx.Translator?.TranslationSummary();
            TranslatorNoteLook = cx.Translator?.TranslationNeedsALook ?? false;
            TranslatorNoteAtChatGpt = cx.Translator?.TranslationLookAtChatGpt ?? false;
            // 대사 번역이 쥔 ChatGPT 세션을 놓음 (작업 끝의 제목 걸음이 Codex 문을 잡을 수 있게)
            if (cx.Translator != null) await cx.Translator.CloseJobAsync();
            await DropSfxAheadAsync(cx);
            foreach (var pg in pages) pg.DisposeMats();
            lock (_waiting) _waiting.Clear();
            WorkFolders.Remove(cx.WorkDir);   // 중간 그림은 여기까지 (결과물·사이드카는 출력 폴더에 있음), 멈추거나 실패해도 지움
        }
    }

    /// <summary>이 실행이 ComfyUI를 쓰는지 (자동 채색, 재생성/커스텀 검열 제거, 글자 자리 다시 그리기)</summary>
    /// <remarks>글자 자리 다시 그리기는 번역기를 쓰는 실행에서만 (결과 창의 다시 지우기·다시 식자·다시 검열 제거는 SDXL로 글자 자리를 안 그림).
    /// 설정의 <see cref="AppSettings.UsesComfy"/>는 시작 전 안내용 ('쓸 수 있는 설정인가'), 이것은 실행 하나의 답</remarks>
    internal static bool NeedsComfy(AppSettings s, bool needTranslator) =>
        s.UsesComfyApartFromTextRegen || (needTranslator && s.UsesTextRegen);

    /// <summary>입력: 설정 / 반환: 채색을 끈 사본 (채색 대역을 건 시험의 ComfyUI 판정)</summary>
    private static AppSettings NoColor(AppSettings s)
    {
        var copy = s.ShallowClone();
        copy.EnableAutoColor = false;
        return copy;
    }

    /// <summary>번역기에 줄 설정 — 효과음 Carrot 방식이면 '대사처럼'(풍선 밖 글도 대사) 사본 (사용자 결정)</summary>
    /// <remarks>번역기 안의 판정(효과음 꼴 거르기·제목 규칙·효과음 표시 부탁·늦은 블록)이 '대사처럼'과 같아짐. 효과음 자리와 겹친 블록은 번역 부름에 넘긴 자리로 뺌</remarks>
    /// <returns>흐름이면 TranslateBubbleOnly를 끈 사본, 아니면 그 설정 그대로</returns>
    /// <summary>번역본에서 못 가져온 글을 번역해 넣는 엔진의 설정: 대사만 (풍선 밖 효과음은 그대로 둠 — 사용자 결정), 다시 그리기·늦은 단계 없음</summary>
    internal static AppSettings FillSettings(AppSettings s)
    {
        var copy = s.ShallowClone();
        copy.TranslateBubbleOnly = true;
        copy.SfxMode = "Keep";   // loc:none
        copy.TranslateDialogueChatGpt = false;
        return copy;
    }

    internal static AppSettings TranslatorSettings(AppSettings s)
    {
        if (!s.SfxFlowInUse) return s;
        var copy = s.ShallowClone();
        copy.TranslateBubbleOnly = false;
        return copy;
    }

    /// <summary>원본 언어 '자동'을 이번 작업의 언어로 정함: 원고에서 고르게 뽑은 쪽을 중국어용 엔진으로 읽어 일본어·중국어를 가림 (사용자 결정)</summary>
    /// <remarks>가리는 데 쓴 세션은 따로 열고 닫음 — 작업의 세션이 가릴 때의 GPU·CPU 판정으로 굳지 않게</remarks>
    /// <returns>가린 언어를 넣은 설정 사본 (가릴 글이 모자라면 일본어). 읽을 길이 없는 시험 대역이면 받은 설정 그대로, 읽을 엔진의 모델이 없으면 null</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private async Task<AppSettings?> SourcedAsync(IReadOnlyList<string> files, IProgress<PageProgress> progress, CancellationToken ct)
    {
        OnnxEnv? env = null;
        try
        {
            Func<string, CancellationToken, Task<IReadOnlyList<string>>> read;
            if (SourceReadOverride is { } fake) read = (file, _) => Task.FromResult(fake(file));
            else if (TranslatePageOverride != null) return settings;
            else
            {
                env = new OnnxEnv(settings) { JobUsesComfy = _onnx.JobUsesComfy };
                var probe = new EmbeddedTranslator(settings.WithSource(SourceLanguage.Chinese), env);
                if (!probe.IsReady) return null;
                read = probe.ReadTextsAsync;
            }
            Report(progress, files, Loc.T("원본 언어를 가리는 중이다냥…"), 3);
            // 이어서 하는 작업은 책 전체에서 뽑음 (남은 쪽만으로 가리면 앞에서 돌린 쪽과 달라질 수 있음)
            var found = await SourceLanguage.DetectAsync(SourceBook ?? files, read, ct);
            SourceNote = found switch
            {
                { Lang: SourceLanguage.Chinese } => Loc.T("원본 언어를 중국어로 봤다냥"),
                { Lang: SourceLanguage.Japanese } => Loc.T("원본 언어를 일본어로 봤다냥"),
                // 뽑은 쪽을 하나도 못 읽음 (글이 모자란 것과 다른 일)
                { Pages: 0 } => Loc.T("원본 언어를 가릴 쪽을 읽지 못해 일본어로 본다냥"),
                _ => Loc.T("원본 언어를 가릴 글이 모자라 일본어로 본다냥"),
            };
            Report(progress, files, SourceNote, 4);
            return settings.WithSource(found.Lang ?? SourceLanguage.Japanese);
        }
        finally { env?.Dispose(); }
    }

    /// <summary>효과음 자리 찾기 모델이 없으면 받음 (작업 준비 — 묻지 않음)</summary>
    /// <exception cref="InvalidOperationException">못 받음 (다시 시작하면 이어받음)</exception>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private Task EnsureKoharuAsync(IReadOnlyList<string> files, IProgress<PageProgress> progress, CancellationToken ct) =>
        EnsureModelAsync(Runtime.ComponentCatalog.ModelKoharuLayout, m => Loc.F($"효과음 자리 찾기 모델 받는 중이다냥 — {m}"),
            m => Loc.F($"효과음 자리 찾기 모델을 못 받았다냥 — 다시 시작하면 이어받는다냥: {m}"), files, progress, ct);

    /// <summary>번역본 가져오기의 글줄 감지 모델이 없으면 받음 (작업 준비 — 묻지 않음)</summary>
    /// <exception cref="InvalidOperationException">못 받음 (다시 시작하면 이어받음)</exception>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private Task EnsurePpOcrDetAsync(IReadOnlyList<string> files, IProgress<PageProgress> progress, CancellationToken ct) =>
        EnsureModelAsync(Runtime.ComponentCatalog.ModelPpOcrDet, m => Loc.F($"글줄 감지 모델 받는 중이다냥 — {m}"),
            m => Loc.F($"글줄 감지 모델을 못 받았다냥 — 다시 시작하면 이어받는다냥: {m}"), files, progress, ct);

    /// <summary>구성요소 모델이 없으면 받음 (작업 준비 — 묻지 않음)</summary>
    /// <param name="getting">받는 중 글 (받기의 진행 글을 넣음)</param>
    /// <param name="failed">못 받은 글 (오류 글을 넣음)</param>
    /// <exception cref="InvalidOperationException">못 받음 (다시 시작하면 이어받음)</exception>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private async Task EnsureModelAsync(Runtime.Component model, Func<string, string> getting, Func<string, string> failed,
        IReadOnlyList<string> files, IProgress<PageProgress> progress, CancellationToken ct)
    {
        var installer = new Runtime.ComponentInstaller(settings);
        if (installer.IsInstalled(model)) return;
        var got = new Relay<Runtime.InstallProgress>(p => Report(progress, files, getting(p.Message), 5));
        try { await (InstallOverride ?? ((c, p, t) => installer.InstallAsync(c, p, t)))(model, got, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw new InvalidOperationException(failed(ex.Message), ex); }
    }

    /// <summary>받은 자리에서 바로 알리는 진행 (Progress&lt;T&gt;처럼 다른 스레드로 미루지 않음)</summary>
    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>이 러너의 내장 AI 환경 (시험이 봄)</summary>
    internal OnnxEnv Onnx => _onnx;

    /// <summary>모델·구성요소 확인, ComfyUI 기동, 표지 색 참조 준비 (RunAsync와 RedoPageAsync가 공유)</summary>
    /// <returns>이번 실행의 공유 상태</returns>
    private async Task<RunContext> PrepareAsync(IReadOnlyList<string> files, IProgress<PageProgress> progress, bool needTranslator, CancellationToken ct)
    {
        // 이 실행이 ComfyUI를 쓰는지 내장 AI의 GPU 자동 규칙에 알림 (세션은 처음 만들 때의 판정으로 굳으므로 모델을 올리기 전에)
        bool needComfy = NeedsComfy(ColorizeOverride == null ? settings : NoColor(settings), needTranslator);   // 채색 대역이 있으면 채색 몫만 ComfyUI 없이 셈 (시험)
        _onnx.JobUsesComfy = needComfy;
        (_textRegenFailStreak, _textRegenGaveUp) = (0, false);   // 글자 자리 다시 그리기의 '이어진 실패'는 작업마다 다시 셈
        // 번역본 가져오기는 번역 엔진 없이 글자 감지기만 씀
        bool overlay = needTranslator && settings.UsesTranslatedEdition;
        // 원본 언어가 자동이면 번역 엔진을 만들기 전에 원고를 조금 읽어 가림 (가린 언어는 이 실행의 설정 사본에만 넣음)
        var sourced = settings;
        if (needTranslator && !overlay && settings.SourceIsAuto)
            sourced = await SourcedAsync(files, progress, ct)
                ?? throw new FileNotFoundException(Loc.T("원본 언어 '자동'에 쓸 글자 읽기 모델이 아직 없다냥 — 설정 → 구성요소에서 받아 줘냥."));
        var translator = needTranslator && !overlay && TranslatePageOverride == null ? new EmbeddedTranslator(TranslatorSettings(sourced), _onnx) : null;
        var lama = new LamaInpainter(_onnx);

        bool comfyRegen = settings.EnableDecensor && settings.DecensorMode == "ComfyRegen";
        bool comfyCustom = settings.EnableDecensor && settings.DecensorMode == "ComfyCustom";
        bool colorCustom = settings.EnableAutoColor && !string.IsNullOrWhiteSpace(settings.ColorCustomWorkflow);
        bool textRegen = needTranslator && settings.UsesTextRegen;   // 글자 자리 다시 그리기: 번역기를 쓰는 실행에서만 (결과 창의 다시 지우기·다시 채색은 안 돎)

        if (translator is { IsReady: false })
            throw new FileNotFoundException(Loc.T("번역 엔진 모델이 아직 없다냥 — 설정 → 구성요소에서 받아 줘냥."));
        EditionDonors? donors = null;
        string? fillMissing = null;
        Engine.TextDetector? overlayDetector = null;
        Engine.AletheiaDetector? overlayCensor = null;
        Engine.PpOcr? overlayLines = null;
        if (overlay)
        {
            // 옮긴 글이 채색에 뭉개져 같이 못 씀
            if (settings.EnableAutoColor) throw new InvalidOperationException(Loc.T("번역본에서 말풍선 가져오기는 채색과 같이 못 쓴다냥 — 채색을 끄고 다시 시작해 줘냥."));
            donors = EditionDonors.Open(settings.TranslatedEditionDir);
            donors.Expect(files);
            if (OverlayDetectOverride == null && !(overlayDetector = new Engine.TextDetector(_onnx)).IsReady)
                throw new FileNotFoundException(Loc.T("글자 감지 모델이 아직 없다냥 — 설정 → 구성요소에서 받아 줘냥."));
            // 검열 감지기는 있으면 씀 (규칙이 그만두려는 조각을 다시 봄) — 없어도 시작함
            if (OverlayCensorOverride == null && new Engine.AletheiaDetector(_onnx) is { IsReady: true } censorDetector) overlayCensor = censorDetector;
            // 못 가져온 대사를 번역해 넣을 엔진: 없어도 시작함 (그 글은 원문으로 두고 알림)
            if (settings.EditionFillTranslate)
            {
                // 원본 언어가 자동이면 그 글을 읽을 언어를 가림 (가릴 엔진의 모델이 없으면 엔진이 없는 것과 같게)
                var fill = settings.SourceIsAuto ? await SourcedAsync(files, progress, ct) : settings;
                sourced = fill ?? settings;
                if (TranslatePageOverride == null)
                {
                    var fillEngine = fill == null ? null : new EmbeddedTranslator(FillSettings(fill), _onnx);
                    if (fillEngine is { IsReady: true }) translator = fillEngine;
                    else fillMissing = fill == null ? Loc.T("원본 언어 '자동'에 쓸 글자 읽기 모델이 아직 없다냥") : Loc.T("번역 엔진 모델이 아직 없다냥");
                }
            }
            // 쪽 짝짓기는 한 번만, 같은 쪽이 없으면 다른 책이라 시작 안 함
            var edition = donors;
            if (await Task.Run(() => edition.Pair(ct), ct) == 0)
                throw new InvalidOperationException(Loc.T("번역본 폴더에 이 원고와 같은 쪽이 하나도 없다냥 — 같은 만화의 번역본 폴더인지 확인해 줘냥."));
        }
        if (settings.EnableDecensor && !comfyRegen && !comfyCustom && !lama.IsReady)
            throw new FileNotFoundException(Loc.T("검열제거(기본) 모델(LaMa)이 아직 없다냥 — 설정 → 구성요소에서 받아 줘냥."));
        if (settings.EnableDecensor && DetectorOverride == null)
        {
            if (!Aletheia.DetectorReady) throw new FileNotFoundException(AletheiaDecensor.DetectorMissing);
            if (!comfyRegen && !comfyCustom && !Aletheia.InpainterReady) throw new FileNotFoundException(AletheiaDecensor.InpainterMissing);
        }
        if (needComfy && !settings.ComfyAvailable)
            throw new FileNotFoundException(
                (settings.EnableAutoColor ? Loc.T("자동 채색") : comfyRegen ? Loc.T("재생성 검열제거") : comfyCustom ? Loc.T("커스텀 워크플로 검열제거") : Loc.T("글자 자리 다시 그리기")) +
                Loc.T(" 기능은 ComfyUI가 필요하다냥 — 설정 → 구성요소에서 설치해 줘냥."));
        if (comfyRegen) CheckRegenModels();
        if (textRegen) CheckTextRegenModels();
        if (settings.EnableAutoColor && !colorCustom && ColorizeOverride == null && MissingColorPart(settings) is { } missingColor) throw new FileNotFoundException(missingColor);
        // 효과음 Carrot 방식: 효과음 자리 찾기 모델은 묻지 않고 받음 (끊기면 다음 작업이 이어받음)
        if (needTranslator && settings.SfxFlowInUse) await EnsureKoharuAsync(files, progress, ct);
        // 번역본 가져오기: 번역본의 글줄 감지·효과음 자리 찾기 모델도 묻지 않고 받음 (조각에서 글이 아닌 새 먹을 가림 — 진짜 감지기로 돌 때만, 다른 확인을 다 지난 뒤)
        if (overlay && OverlayDetectOverride == null)
        {
            await EnsurePpOcrDetAsync(files, progress, ct);
            await EnsureKoharuAsync(files, progress, ct);
            overlayLines = new Engine.PpOcr(_onnx);
        }

        var cx = new RunContext
        {
            Progress = progress,
            Translator = translator,
            Translate = needTranslator,
            Source = settings.SourceIsAuto && !sourced.SourceIsAuto ? sourced.TranslateSource : null,
            SfxFlow = needTranslator && settings.SfxFlowInUse,
            SfxRefind = needTranslator && settings.SfxFlowInUse && settings.SfxRefind,
            // 제목·그림 속 글 후보는 원고에서 번역하고 Codex가 준비된 작업만 기록 (아니면 번역기도 지금 그대로)
            Texts = needTranslator && !overlay && CodexReady() ? TextJob.Start(settings) : null,
            Koharu = (needTranslator && settings.SfxFlowInUse || overlayLines != null) && KoharuOverride == null ? new KoharuLayout(_onnx) : null,
            Donors = donors, FillMissing = fillMissing, OverlayDetector = overlayDetector, OverlayCensor = overlayCensor, OverlayLines = overlayLines,
            Lama = lama,
            ComfyRegen = comfyRegen, ComfyCustom = comfyCustom,
            BodyParts = (comfyRegen || comfyCustom) && settings.RegenWholeRegion ? new BodyPartDetector(_onnx) : null,
            // 커스텀 워크플로 파일은 시작 전에 한 번 읽어 규약(LoadImage/SaveImage)을 검사한다 — 페이지마다 같은 오류로 실패하지 않게
            CustomDecensor = comfyCustom ? CustomWorkflow.Load(settings.CustomDecensorWorkflow) : null,
            CustomColor = colorCustom ? CustomWorkflow.Load(settings.ColorCustomWorkflow) : null,
            WorkDir = WorkFolders.NewJobDir(WorkRootOverride),
            FileKeys = files.Select(FileKey).ToHashSet(StringComparer.Ordinal),
            Ct = ct,
        };

        if (needComfy)
        {
            var status = new Progress<string>(m => Report(progress, files, m, 10));
            if (ClientOverride == null) await _server.EnsureRunningAsync(status, ct);   // 이 러너의 사용을 잡음 (놓기는 RunAsync 끝·Dispose)
            cx.Client = ClientOverride ?? new ComfyClient(_server.BaseUrl);
            cx.ComfyOutputDir = Path.Combine(settings.ComfyRoot, "ComfyUI", "output");

            // 커스텀 워크플로: 화면 저장 포맷이면 여기서 API 포맷으로 바꾸고, 서버에 없는 노드·모델 파일을 첫 페이지 전에 알린다
            if (cx.CustomDecensor != null || cx.CustomColor != null)
            {
                var nodeInfo = await cx.Client.GetObjectInfoAsync(ct);
                if (cx.CustomDecensor != null) cx.CustomDecensor = CustomWorkflow.Resolve(cx.CustomDecensor, nodeInfo);
                if (cx.CustomColor != null) cx.CustomColor = CustomWorkflow.Resolve(cx.CustomColor, nodeInfo);
            }

            // 표지가 등록돼 있는데 색 태그를 안 뽑았으면 여기서 한 번 뽑아 캐시함
            if (settings.EnableAutoColor && settings.ColorRefTags.Trim().Length == 0
                && settings.ColorRefImage.Trim().Length > 0 && File.Exists(settings.ColorRefImage))
                try
                {
                    Report(progress, files, Loc.T("표지에서 캐릭터 색 뽑는 중이다냥..."), 12);
                    settings.ColorRefTags = await ColorRefHelper.ExtractAsync(settings, settings.ColorRefImage, null, ct);
                    // 캐시는 살아 있는 설정에 남겨야 다음 작업이 다시 안 뽑음 (메인 창은 설정 사본을 주므로 적을 곳을 따로 알리고, 없으면 --run이라 제 설정을 저장)
                    if (ColorRefTagsCached != null) ColorRefTagsCached(settings.ColorRefTags);
                    else settings.Save();
                }
                catch { /* 표지 분석 실패는 치명적이지 않음 → 참고 색 없이 진행 */ }

            // 표지 정밀 매칭 (IPAdapter): 모델이 설치돼 있고 서버가 노드를 알면 표지를 올려 둠
            if (settings.EnableAutoColor && settings.ColorRefImage.Trim().Length > 0
                && File.Exists(settings.ColorRefImage) && ColorRefHelper.IpAdapterAvailable(settings))
                try
                {
                    if (await cx.Client.HasNodeAsync("IPAdapter", ct))
                    {
                        var refBytes = await File.ReadAllBytesAsync(settings.ColorRefImage, ct);
                        _refImageName = await cx.Client.UploadImageAsync(refBytes, "nm_cover_ref.png", ct);
                    }
                    // 노드를 모르면 서버가 설치 전부터 떠 있던 것이라 이번 실행은 태그만으로 감
                }
                catch { _refImageName = null; }
        }
        LastWorkDir = cx.WorkDir;
        return cx;
    }

    /// <summary>그 장을 실패로 표시하고 알림</summary>
    private static void Fail(RunContext cx, ReviewPage pg, Exception ex)
    {
        pg.Error = pg.Provisional ? ex.Message + Loc.T(" — 검열 제거만 된 결과는 남았다냥") : ex.Message;   // 먼저 쓴 결과가 남았으면 알림
        cx.Progress.Report(new(pg.File, Loc.T("실패"), 100, Done: true, Error: pg.Error, DecensorOnly: pg.Provisional));   // 남은 결과물을 목록이 보이게
    }

    // ── 1차: 검열 감지 — 원고에서(마스크는 페이지가 들고 있다 — 검토 창/마스크 탭이 편집한다) ──
    // 번역은 검열을 지운 뒤 2차에서 함 (사용자 결정)
    // 그래서 이 단계는 번역을 켜든 끄든 같은 그림(원고)으로 같은 일을 한다
    /// <summary>1차: 결과 자리 검사, 옛 이름 옮기기, 검열 감지</summary>
    private void Stage1(RunContext cx, ReviewPage pg)
    {
        // 앱이 번역한 결과물은 다시 번역 안 함 (식자된 글을 잘못 읽음)
        if (cx.Translate && TranslatedResultReason(pg.File) is { } done) throw new IOException(done);
        if (ResultSlotConflict(cx, pg) is { } conflict) throw new IOException(conflict);
        MigrateLegacyName(cx, pg);   // 옛 이름 (<원고 이름>.png) 밑에 남은 이 원고의 결과·사이드카를 새 이름으로 한 번 옮김
        if (settings.EnableDecensor) FindCensor(cx, pg);
    }

    /// <summary>이 장의 검열 마스크를 정한다 — 저장된 마스크가 있으면 그것을 쓰고, 없으면 감지한다. 작업 그림은 원고다.</summary>
    private void FindCensor(RunContext cx, ReviewPage pg)
    {
        var name = pg.File;
        var progress = cx.Progress;
        using var img = ImgIo.Read(pg.WorkPath, ImreadModes.Color);
        // 읽지 못한 원고(0바이트·깨진 파일)는 여기서 그 장의 실패로 — 빈 그림이 감지기로 가면 OpenCV 내부 문구로 실패하거나(Aletheia·막대·모자이크)
        // 색 검열 감지처럼 '검열 없음'으로 통과해 못 읽은 원고가 '원본 그대로' 복사된다
        if (img.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(pg.WorkPath)}"));

        // 같은 원고를 다시 돌릴 때: .neko에 남은 마스크(사용자가 고친 것 포함)가 있으면 감지 대신 쓴다 — 고친 마스크가 재실행에도 유지된다
        // 사이드카는 결과 파일 이름으로만 찾아지므로 **같은 원고인지**(경로 또는 이름+바이트 길이)를 꼭 확인한다 — 출력 폴더를 고정해 두고
        // 1화·2화처럼 파일 이름·해상도가 같은 다른 원고를 돌리면 남의 마스크로 감지·검토를 건너뛰는 사고가 난다
        // json·마스크 PNG가 잠겨 있으면 기다렸다 다시 읽고, 끝내 못 읽으면 그 장을 실패로 둔다 — 없는 것으로 치고 새로 감지하면 검토 흐름이 고친 마스크를 덮는다
        if (settings.ReuseStoredMasks && LoadSidecarWaitingOutLock(pg.OutPath, brokenThrows: false) is { } stored && stored.MatchesSource(pg.File)
            && stored.SrcW == img.Width && stored.SrcH == img.Height && LoadMaskWaitingOutLock(pg.OutPath) is { } storedMask)
        {
            // 폴더를 옮긴 경우 경로 갱신 (결과 창의 대기 판정이 이 경로를 쓴다). 옛 경로가 아직 있으면(폴더를 복사함) 소유권은 그대로 — 마스크만 빌려 쓴다
            if ((!string.Equals(stored.Source, pg.File, StringComparison.OrdinalIgnoreCase) || stored.SrcLen == 0)
                && (stored.SrcLen == 0 || !File.Exists(stored.Source)))
                try { (stored with { Source = pg.File, SrcLen = MaskSidecar.LengthOf(pg.File) }).Save(pg.OutPath); }
                catch (Exception ex) { Warn(cx, pg, Loc.T("마스크 경로 갱신 실패다냥: ") + ex.Message); }
            pg.Mask = storedMask;
            pg.Kinds = MaskSidecar.LoadKinds(pg.OutPath);   // 지난번 감지가 남긴 종류 지도 — 같은 엔진으로 지운다 (옛 사이드카엔 없다 → 전부 막대 모델)
            pg.AutoMask = MaskSidecar.LoadAuto(pg.OutPath);
            pg.Skip = stored.Skip;
            pg.StoredConfirmed = stored.Confirmed;
            pg.MaskSavedAt = stored.SavedAt;
            pg.Summary = stored.Summary;   // 감지 요약을 그대로 둔다 — 표시용 문자열로 덮어쓰면 학습 재료 index에 그게 남는다 (상태 줄에만 '저장된 마스크'를 쓴다)
            progress.Report(new(name, pg.Skip ? Loc.T("저장된 마스크 — 검열 없음으로 표시됨") : Loc.F($"저장된 마스크 사용{(stored.Edited ? Loc.T(" (수정됨)") : "")}"), 46));
            // 검열 제거 전 원고(pre)는 이번 실행의 그림(원고)으로 갱신한다 — 검토를 끈 실행도: 저장된 마스크를 다시 쓴 장은 이 사이드카로 다시 렌더링된다(결과 창 [지우기]는 pre에서 시작한다).
            // 번역이 먼저 돌던 때(2026-11-29 전)의 pre는 글을 지운 그림이다 — 검토 흐름일 때만 갱신해서, 검토 없이 다시 돌리면 지난 실행의 pre가 남았다
            // ([지우기]가 원문이 남은 그림 위에 번역을 식자하거나, 글이 지워진 그림을 번역 없이 내놓았다 — 합성 쪽으로 재현)
            try { ImgIo.Write(MaskSidecar.PrePathFor(pg.OutPath), img); }
            catch (Exception ex) { pg.SidecarError = ex.Message; Warn(cx, pg, Loc.T("원고 사본(.pre) 갱신 실패다냥: ") + ex.Message); }
            if (cx.Review) pg.SidecarSaved = MaskSidecar.HasPre(pg.OutPath);   // 갱신에 실패해도 옛 pre가 남아 있으면 마스크 탭은 열린다
            return;
        }

        progress.Report(new(name, Loc.T("검열 영역 찾는 중이다냥"), 45));
        // 검열은 원고에서 찾는다 — 번역을 켜도 끈 것과 같은 그림, 같은 글 블록이다(글 블록은 넘기지 않는다: 빈 목록이면 말풍선 필터가 원고에서 다시 찾는다 — DetectCensor의 autoBubbles, ~0.5초).
        // 번역이 먼저 돌던 때는 글을 지운 그림에서 찾았다 — 흰 글이 든 검은 글 상자가 글이 지워지며 온통 검은 네모가 되어 '막대'로 잡혔고(기본 복원이 그 상자를 뭉갰다), 원고에서 잡히던 자리가 빠지기도 했다
        // (실측: 한 화 90쪽 가운데 16쪽이 달랐다 — 새 자리 14곳·사라진 자리 5곳. 글 블록과 거의 같은 자리의 검출만 걷어 내는 DropTextEraseHits로는 못 막았다 — 이제 부르지 않는다).
        // 검열 추적: Aletheia Lens(막대·모자이크) + 전용 AI·규칙의 보완(AletheiaDecensor.Detect)
        var mask = DetectCensor(img, [], out var kindUsed, out var kinds, autoBubbles: settings.DecensorBubbleFilter, veilGroup: Path.GetDirectoryName(pg.File));
        pg.Kinds = kinds;
        pg.Summary = kindUsed;
        if (settings.DecensorTarget == "Auto")
            progress.Report(new(name, Loc.F($"검열 분석: {kindUsed}"), 46));
        // 검토 흐름에서는 감지가 비었어도 사용자가 칠할 수 있게 빈 마스크를 준다
        pg.Mask = mask ?? (cx.Review ? new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black) : null);
        if (cx.Review)
        {
            pg.AutoMask = pg.Mask?.Clone();   // 수정 전 사본 — '자동 감지로' 되돌리기 + 학습 재료의 '자동 감지' 쪽
            // 감지가 없어도 사이드카를 남긴다 — 나중에 결과 창의 마스크 탭에서 놓친 검열을 칠해 다시 돌릴 수 있게
            pg.SidecarSaved = SaveMaskSidecar(cx, pg, confirmed: false, edited: false, pre: img, freshDetection: true);
            if (!cx.PerPage) progress.Report(new(name, mask == null ? Loc.T("검토 대기 (감지 없음)") : Loc.T("검토 대기"), 48));   // 페이지별은 호출부가 대기/진행을 알린다
        }
        else ReplaceEarlierMaskRecord(cx, pg, img);   // 검토 없는 실행: 옛 기록이 있을 때만 이번 감지로 바꿈
    }

    // ── 2차: 검열 제거 → 번역·글자 지우기(검열을 지운 그림에서) → 채색 → 식자/저장 ──
    /// <summary>2차를 한 줄로: 복원 걸음 → 역식 걸음 (두 단계로 안 나누는 작업·다시 렌더링)</summary>
    /// <param name="i">장의 차례 (이번 실행의 장 목록에서)</param>
    private async Task Stage2(RunContext cx, ReviewPage pg, int i)
    {
        await RestoreStep(cx, pg, i);
        await LetterStep(cx, pg, i);
    }

    /// <summary>검열 제거 단계가 ComfyUI를 썼고 번역 단계는 안 쓰는지 (그러면 모델을 내리고 내장 AI가 그래픽카드를 씀)</summary>
    /// <param name="translate">이번 실행이 번역하는지</param>
    /// <param name="restoredWithComfy">복원이 재생성·커스텀이었는지</param>
    /// <param name="gpuWithoutComfy">ComfyUI를 안 쓰는 실행이면 내장 AI가 그래픽카드를 쓰는지 (끔·VRAM 부족이면 내려 봐야 이득 없음)</param>
    internal static bool GpuAfterRestore(AppSettings s, bool translate, bool restoredWithComfy, bool gpuWithoutComfy) =>
        restoredWithComfy && gpuWithoutComfy && !s.EnableAutoColor && !(translate && s.UsesTextRegen);

    /// <summary>2단계: 복원이 끝난 쪽들을 쪽 차례대로 역식 (앞 쪽 문맥·미리 읽기가 차례대로 맞음)</summary>
    /// <param name="pages">이번 실행의 장 전부 (실패했거나 복원 전인 쪽은 건너뜀)</param>
    private async Task LetterPhaseAsync(RunContext cx, IReadOnlyList<ReviewPage> pages, CancellationToken ct)
    {
        // 복원이 ComfyUI를 썼고 번역 단계는 안 쓰면: 모델을 바로 내리고 내장 AI가 그래픽카드를 씀 (못 내리면 CPU 그대로)
        // 이미 연 세션은 그대로, 이제부터 여는 모델(글자 감지·읽기·LaMa)만 해당
        if (cx.Client != null && GpuAfterRestore(settings, cx.Translate, cx.ComfyRegen || cx.ComfyCustom, _onnx.GpuAllowedWithoutComfy)
            && await cx.Client.UnloadModelsNowAsync(ct))
            _onnx.JobUsesComfy = false;
        for (int i = 0; i < pages.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var pg = pages[i];
            if (pg.Error != null || pg.Restored == null) continue;
            try { await LetterStep(cx, pg, i); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }   // 사용자 취소만 전체 중단
            catch (Exception ex) { Fail(cx, pg, ex); }
        }
    }

    /// <summary>복원 걸음: 마스크 자리의 검열을 지우고 그 그림 경로를 쪽에 적음 (지울 게 없으면 작업 그림 그대로)</summary>
    /// <param name="i">장의 차례 (이번 실행의 장 목록에서)</param>
    private async Task RestoreStep(RunContext cx, ReviewPage pg, int i)
    {
        // 마스크·종류 지도는 복원까지만 씀 → 끝나면(실패해도) 바로 놓음 (작업 끝까지 쥐면 쪽마다 그림 크기 둘~셋이 쌓임)
        try { await RestoreCore(cx, pg, i); }
        finally { pg.DisposeMats(); }
    }

    /// <summary>복원 걸음의 본체 (<see cref="RestoreStep"/>이 끝에서 마스크를 놓음)</summary>
    private async Task RestoreCore(RunContext cx, ReviewPage pg, int i)
    {
        var name = pg.File; var work = pg.WorkPath;
        var progress = cx.Progress;
        // 취소는 단계 경계에서 (결과 창 [취소]), 돌기 시작한 ONNX 추론은 안 끊음
        // 여기서 멈추면 지난 결과가 그대로 남음 (결과물은 역식 걸음 끝에서, 2단계 실행은 복원 뒤 빈 자리에만 먼저 씀)
        cx.Ct.ThrowIfCancellationRequested();
        // 차례를 기다리는 사이 결과 창이 이 장의 마스크를 고쳐 저장했으면 그 마스크로 돈다(2026-11-13 점검 4번)
        if (settings.EnableDecensor) RefreshMaskIfSavedSince(pg);
        if (settings.EnableDecensor && pg.Mask != null && !pg.Skip && Cv2.CountNonZero(pg.Mask) > 0)
        {
            using var img = ImgIo.Read(work, ImreadModes.Color);
            // 1차 뒤에 망가진 작업 파일, 결과 창 [채색부터 다시]의 깨진 검열 제거 전 원고(.pre.png) — 마스크 크기 맞추기의 OpenCV 오류 대신 알아볼 문구로
            if (img.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(work)}"));
            var mask = pg.Mask;
            if (mask.Size() != img.Size())
            {
                var rs = new Mat(); Cv2.Resize(mask, rs, img.Size(), 0, 0, InterpolationFlags.Nearest); mask = rs;
            }
            try
            {
            if (cx.ComfyCustom)
            {
                // 부위 통째 다시 그리기(2026-11-12): 검열 조각이 덮은 부위 전체로 마스크를 넓힌다(합집합 하나 — 커스텀 규약은 LoadImage 알파 하나). 저장 마스크(pg.Mask)는 그대로
                var wide = RegenMaskFor(img, mask, cx.BodyParts);
                if (!ReferenceEquals(mask, pg.Mask)) mask.Dispose();
                mask = wide;
                progress.Report(new(name, Loc.T("검열 지우는 중이다냥 (커스텀 워크플로·GPU)"), 50));
                await ComfyCustomDecensorAsync(cx.Client!, cx.ComfyOutputDir, cx.CustomDecensor!, img, mask, i, cx.Ct);
            }
            else if (cx.ComfyRegen)
            {
                // 재생성 v3: 영역마다 잘라 SDXL 두 단계(RegenPlanFor → ComfyRegenDecensorAsync). 저장 마스크는 그대로.
                // 사용자가 조각에 고른 성별(결과 창의 ♂/♀ 표시)은 재생성 직전에 사이드카에서 읽는다 — 차례를 기다리는 사이에 고른 것도 따라간다. 못 읽으면(잠김) 그 장의 실패
                // 채색 뒤 그림에서 시작한 다시 렌더링: 이 그림은 이미 한 번 다시 그려졌다 — 질내사정의 자동 판단은 검열 제거 전 원고에서 본다(검수 2026-11-16)
                using var cumPre = pg.Colorized && MaskSidecar.HasPre(pg.OutPath) ? ImgIo.Read(MaskSidecar.PrePathFor(pg.OutPath), ImreadModes.Color) : null;
                var plan = RegenPlanFor(img, mask, cx.BodyParts, marks: SexMarksFor(pg.OutPath, pg.File, img.Size()), cumSource: cumPre is { } pre0 && !pre0.Empty() ? pre0 : null,
                    kinds: pg.Kinds, veilGroup: Path.GetDirectoryName(pg.File), liftGrow: pg.MaskGrown);
                try
                {
                    // 이 장의 시드를 고정해 두었으면 그 시드로 — 재생성 직전에 읽어, 차례를 기다리는 사이의 고정·해제도 따라간다. 쓴 시드는 결과물을 쓴 뒤 사이드카에 적는다(FinishMaskSidecar)
                    var locked = LockedSeedsFor(pg.OutPath, pg.File);
                    string lockNote = locked != null ? Loc.T(", 시드 고정") : "";
                    // 시드는 영역 순서로 맞춘다 — 고정할 때보다 영역이 늘었으면(마스크·여유·설정이 달라졌다) 새 영역은 새 시드로 그려진다. 한 번 알리고, 그 시드도 고정에 든다(FinishedRecord).
                    // 줄어든 쪽은 알리지 않는다: 남은 시드를 버리지 않으므로 그 장을 돌릴 때마다 같은 경고가 되풀이된다
                    if (locked != null && plan.Count > locked.Count)
                        Warn(cx, pg, Loc.F($"고정한 시드는 {locked.Count}개인데 영역이 {plan.Count}개로 늘었다냥 — 늘어난 영역은 새 시드로 그리고 고정에 넣었다냥"));
                    var stage = new Progress<string>(m => progress.Report(new(name, Loc.F($"검열 자리 {m} (SDXL·GPU{lockNote})"), 50)));
                    progress.Report(new(name, Loc.F($"검열 자리 재생성 중이다냥 (SDXL·GPU, 영역 {plan.Count}{lockNote})"), 50));
                    pg.RegenSeeds = await ComfyRegenDecensorAsync(cx.Client!, cx.ComfyOutputDir, img, plan, i, cx.Ct, status: stage, lockedSeeds: locked);
                }
                finally { foreach (var rg in plan) rg.Dispose(); }
            }
            else
            {
                progress.Report(new(name, Loc.T("검열 지우는 중이다냥 (기본·Aletheia)"), 50));
                var kindsMap = pg.Kinds;
                if (RepairOverride != null) RepairOverride(img, mask);
                else await Task.Run(() => Aletheia.Repair(img, mask, kindsMap, cx.Lama), cx.Ct);   // 보완으로 찾은 자리(CensorKind.Legacy)는 LaMa로
            }
            }
            finally { if (!ReferenceEquals(mask, pg.Mask)) mask.Dispose(); }   // 크기를 맞추거나 넓힌 마스크는 실패·멈춤에도 놓음
            work = Path.Combine(cx.WorkDir, pg.WorkKey + ".decensored.png");   // 한 작업 폴더를 모든 장이 쓴다 — 1화\001.jpg·2화\001.jpg가 서로 덮지 않게 순번 포함 키
            Directory.CreateDirectory(cx.WorkDir);
            ImgIo.Write(work, img);
            // 결과 자리가 비었으면 먼저 써 둠: 멈추거나 역식이 실패해도 검열 제거 결과가 남음 (사용자 결정), 지난 결과물은 완성본으로만 덮음
            if (cx.Phases && !File.Exists(pg.OutPath)) SaveDecensorOnly(cx, pg, work);
        }
        pg.Restored = work;
        cx.Ct.ThrowIfCancellationRequested();   // 검열 제거 뒤 (기본 모델은 ct를 모르고 끝까지 돈다 — 여기서 잡는다)
        if (cx.Phases)   // 2단계를 기다림: 검열을 지웠는지 행에 보임
            progress.Report(new(name, string.Equals(work, pg.WorkPath, StringComparison.OrdinalIgnoreCase)
                ? Loc.T("검열 없음 — 번역 차례를 기다린다냥") : Loc.T("검열 제거 끝 — 번역 차례를 기다린다냥"), 52));
    }

    /// <summary>검열 제거만 된 결과를 빈 결과 자리에 먼저 씀 (2단계 전에 멈추거나 역식이 실패해도 남게, 사용자 결정)</summary>
    /// <param name="decensored">방금 저장한 검열 지운 작업 그림 (다시 인코딩하지 않고 복사)</param>
    /// <remarks>번역 실패 저장과 같은 길: 결과 png → 옛 식자 정보 옆으로 → 주인 기록 → '원본 그대로' 복사본 치움 → 마스크 사이드카 마무리. 완성본은 역식 걸음이 덮음</remarks>
    private void SaveDecensorOnly(RunContext cx, ReviewPage pg, string decensored)
    {
        ForgetStaleRecords(pg, colorized: false);
        Directory.CreateDirectory(Path.GetDirectoryName(pg.OutPath)!);
        ImgIo.CopyAtomic(decensored, pg.OutPath);
        SetStaleLetteringAside(cx, pg);   // 옛 식자 정보는 .prev로: 이번 번역이 읽어 고친 글을 지킴
        SaveResultOwner(cx, pg);
        DeleteOther(AsIsPathFor(pg.OutPath, pg.File), pg.OutPath, pg.File);
        FinishMaskSidecar(cx, pg, colorized: false);
        pg.Provisional = true;
    }

    /// <summary>역식 걸음: 글자 읽기·번역·지우기 → 채색 → 식자·저장 (시작 그림은 복원 걸음의 결과)</summary>
    /// <param name="i">장의 차례 (이번 실행의 장 목록에서)</param>
    private async Task LetterStep(RunContext cx, ReviewPage pg, int i)
    {
        var name = pg.File; var file = pg.File; var work = pg.Restored ?? pg.WorkPath;
        var progress = cx.Progress;
        pg.Began = true;   // 번역에 들어감: 앞 장의 번역이 이 장을 미리 읽지 않음 (NextToTranslate)
        cx.Ct.ThrowIfCancellationRequested();
        // 채색 뒤 그림에서 시작한 다시 렌더링은 채색을 안 돌려도 결과물이 채색된 그림이라 끝에서 사이드카에 그대로 적음
        bool colorized = pg.Colorized;

        // ── 역식의 앞 절반 (글자 찾기 → 읽기 → 번역 → 글자 지우기): 검열을 지운 그림에서 (사용자 결정) ──
        // 검열 제거는 번역을 켜든 끄든 원고에서 같은 일을 하고, 역식은 그 결과물을 원고처럼 받는다(검열이 없던 장은 원고 그대로).
        // 본 작업만 번역한다. 다시 렌더링은 번역하지 않는다 — pre에 원문 글이 남아 있는 장만 글을 다시 지우고(EraseAgain), 식자는 그 장의 식자 정보의 글로 한다
        if (cx.Translate && pg.FromSource) work = await TranslateAsync(cx, pg, i, work, censorRemoved: !string.Equals(work, pg.WorkPath, StringComparison.OrdinalIgnoreCase));
        else if (pg.EraseAgain) work = await EraseAgainAsync(cx, pg, i, work);
        var blocks = pg.Blocks;
        cx.Ct.ThrowIfCancellationRequested();   // 번역·글자 지우기 뒤

        // ── 자동채색 (ComfyUI) ──
        bool freshColor = false;   // 이번 작업이 채색을 새로 돌렸는지
        if (settings.EnableAutoColor && (cx.Client != null || ColorizeOverride != null))
        {
            progress.Report(new(name, cx.CustomColor != null ? Loc.T("채색 중이다냥 (커스텀 워크플로)") : Loc.T("채색 중이다냥 (장당 1~2분)"), 60));
            var png = await File.ReadAllBytesAsync(work, cx.Ct);
            var colorOut = NextOutputPrefix("color");
            work = ColorizeOverride != null ? ColorizeOverride(work) : await RunOneImageWorkflowAsync(cx.Client!, settings.ComfyRoot, cx.ComfyOutputDir, png, $"nm_cl_{_tag}_{i}.png", colorOut,
                up => cx.CustomColor != null
                    ? CustomWorkflow.Prepare(cx.CustomColor, up, colorOut).Prompt
                    : WorkflowBuilder.BuildAutoColor(settings, up, colorOut, _refImageName),
                TimeSpan.FromMinutes(20),
                r =>
                {
                    if (r.OutputFiles.Count == 0)
                        throw new InvalidOperationException(Loc.T("채색 결과 파일이 없다냥."));
                    // 채색 결과는 식자가 끝날 때까지 쓰므로 작업 폴더로 옮기고 ComfyUI의 출력 폴더에서는 지움
                    var colored = Path.Combine(cx.WorkDir, pg.WorkKey + ".colored" + Path.GetExtension(r.OutputFiles[^1]));
                    Directory.CreateDirectory(cx.WorkDir);
                    File.Copy(r.OutputFiles[^1], colored, overwrite: true);
                    return colored;
                }, cx.Ct);
            colorized = true;
            freshColor = true;
        }
        cx.Ct.ThrowIfCancellationRequested();   // 결과물을 쓰기 전의 마지막 취소 경계 (채색 뒤·식자 전)

        // ── 식자(번역문 렌더) 및 최종 저장 ──
        var outPath = pg.OutPath;   // 작업 시작 때 정한 경로 (다시 계산 안 함, 1차의 마스크 사이드카와 같은 이름이어야 함)
        var (sfxDraw, sfxWrite) = SfxRecordsFor(cx, pg);   // 얹을·쓸 효과음 기록 (쥐여 있으면 아무것도 쓰기 전에 그 장의 실패)
        // 치워 둔 식자 정보만 있고 다음 번역이 되살릴 글을 품으면 다시 렌더링은 글·효과음 층 때문에 식자 정보를 새로 쓰지 않음 (빈 식자 정보가 고친 글을 가림)
        bool asideHeld = !pg.FromSource && !File.Exists(LetterSidecar.JsonPathFor(outPath)) && File.Exists(LetterSidecar.AsidePathFor(outPath)) && LetterSidecar.AsideCarries(outPath);
        // 다시 렌더링은 글 기록에 얹을 결과가 있으면 블록이 없어도 식자 (쥐여 있으면 아무것도 쓰기 전에 그 장의 실패)
        bool layersOnDisk = !pg.FromSource && TextLayersOnDisk(cx, pg);
        if (!pg.FromSource) pg.TextLayers = layersOnDisk && !asideHeld;
        // 치운 식자 정보 때문에 글·효과음 층을 못 얹었을 때만 알림
        if (asideHeld && (layersOnDisk || HasSfx(sfxDraw))) Warn(cx, pg, LetterSidecar.AsideRefusal);
        // 옮긴 글은 base에만 있어 채색한 장처럼 적음 (다시 렌더링이 base에서 시작)
        colorized |= pg.Overlaid;
        ForgetStaleRecords(pg, colorized);   // 결과물을 쓰기 전에 — 쓴 뒤의 기록(FinishMaskSidecar)이 실패하거나 그 전에 꺼져도 옛 값(채색 여부·재생성 시드)이 새 결과물을 속이지 않게
        bool textOn = TurnTextOn(cx, pg);   // 원고에서 번역한 쪽의 꺼진 글 기록을 켬 (식자가 디스크의 기록을 얹음)
        // 번역이 실패한 장은 효과음 후보·글 결과가 있어도 식자 정보를 새로 쓰지 않음 (전의 식자 정보를 옆으로 치워 고친 글을 지킴)
        if (blocks.Count > 0 || pg.Overlaid || (((HasSfx(sfxDraw) && !asideHeld) || pg.TextLayers) && !pg.TranslateFailed))
        {
            // 글을 옮긴 장·효과음이나 제목·글만 있는 장도 블록 없이 식자 정보를 남김 (결과 창에서 손질하고 효과음 창·제목 걸음이 번역한 글을 얹게)
            if (blocks.Count > 0) progress.Report(new(name, Loc.T("식자 중이다냥"), 92));
            // 번역본 가져오기는 결과가 번역본 쪽이라 글 기록을 안 얹음, 식자가 실패하면 켠 글 기록을 되돌림 (남은 옛 결과물에 끝난 제목이 안 얹히게)
            int shown;
            try { shown = LetterAndSave(work, file, blocks, outPath, settings, pg.LetterCommon, pg.SrcW, pg.SrcH, IsOurWorkPng(cx.WorkDir, work), sfxDraw, texts: cx.Donors == null, edition: pg.Edition); }
            catch when (textOn) { TurnTextBackOff(pg); throw; }
            if (shown > 0) Warn(cx, pg, Loc.F($"원문으로 되돌려 둔 글 {shown}개를 번역으로 다시 보인다냥 (그림의 크기가 달라져 되살린 글을 못 얹었다냥)"));
            KeepRedrawn(cx, pg, work);
            // 새로 채색한 쪽에 끝난 글의 지운 조각을 얹었으면 알림 (조각은 넣을 때의 바탕 색 그대로)
            if (freshColor && TextPatchesOn(pg)) Warn(cx, pg, Loc.T("채색을 새로 해 끝난 제목·그림 속 글의 지운 조각이 옛 색으로 얹혔다냥 — 🔊 창에서 다시 보내 줘냥"));
        }
        else if (work == file)
        {
            // 아무것도 감지·수정 안 됨 (work가 원본 그대로): 다시 인코딩하지 않고 원본을 확장자 그대로 내보냄 (jpg를 png로 재인코딩하면 파일만 커지고 득이 없음)
            // 출력 폴더가 원고 폴더면 '원본 그대로'는 원본 자신이라 복사 안 함
            // 이 가지는 원고를 디코드하지 않으므로 길이만 봄 (끊긴 0바이트 원고가 0바이트 '원본 그대로'로 성공하지 않게, 지난 결과도 그대로 둠)
            var src = new FileInfo(file);
            if (src.Exists && src.Length == 0) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(file)}"));
            var asIs = AsIsPathFor(outPath, file);
            Directory.CreateDirectory(Path.GetDirectoryName(asIs)!);
            if (!string.Equals(asIs, file, StringComparison.OrdinalIgnoreCase))
            {
                ImgIo.CopyAtomic(file, asIs);   // 임시 파일 뒤 교체 + 수정 시각 지금 (결과 창이 복사 중인 파일을 안 읽게)
                SaveResultOwner(cx, pg);        // 이 복사본이 어느 원고 것인지 (사이드카가 하나도 없는 장이라 이것이 유일한 근거)
            }
            DeleteOther(outPath, asIs, file);   // 지난 실행의 png 결과가 남았으면 치움 (이 이름은 이 원고만 씀)
            SetStaleLetteringAside(cx, pg);
            FinishMaskSidecar(cx, pg, colorized: false);   // 원본 그대로 — 채색도 검열 제거도 돌지 않았다
            TurnTextOff(cx, pg);   // 번역본 가져오기면 결과 있는 글 기록을 끔
            // 번역본 가져오기만 켰으면 검열 얘기가 아님
            pg.FinalStage = cx.Donors != null && !settings.EnableDecensor ? Loc.T("옮길 글 없음 — 원본 그대로다냥") : Loc.T("검열 없음 — 원본 그대로다냥");
            progress.Report(new(name, pg.FinalStage + WarnSuffix(pg), 100, Done: true, TranslateFailed: pg.TranslateFailed, Warning: pg.Warning));
            return;
        }
        else
        {
            // 결과는 항상 png로 저장 (원본이 webp여도 확장자만 png가 되지 않게 OpenCV로 다시 인코딩)
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            using var done = ImgIo.Read(work, ImreadModes.Color);
            try
            {
                if (done.Empty())
                    throw new InvalidDataException(Loc.F($"결과 이미지를 읽지 못했다냥: {Path.GetFileName(work)}"));
                ImgIo.Write(outPath, done);
            }
            catch when (textOn) { TurnTextBackOff(pg); throw; }   // 못 쓰면 켠 글 기록을 되돌림
            SetStaleLetteringAside(cx, pg);
        }
        // 결과물(png)이 어느 원고 것인지 남김 (식자 사이드카는 원고를 못 읽으면 안 남으므로 식자한 장도, 글자 없는 장도). 결과 창 [채색부터 다시]도 이 길로 옴
        pg.Provisional = false;   // 완성본을 씀
        SaveResultOwner(cx, pg);
        DeleteOther(AsIsPathFor(outPath, file), outPath, file);   // 지난 실행의 '원본 그대로' 복사본이 남았으면 치움
        FinishMaskSidecar(cx, pg, colorized);   // 고친 마스크가 이 결과물에 반영됐다(표시를 지운다), 이 결과물이 채색된 그림인지·재생성이 쓴 시드도 적어 둔다
        SaveSfxRecord(cx, pg, sfxWrite);   // 효과음 흐름이면 합친 기록을, 효과음 흐름이 아닌 번역이면 기록을 끔 (결과물·주인 기록 뒤, 끝 줄 앞)
        TurnTextOff(cx, pg);   // 번역본 가져오기면 결과 있는 글 기록을 끔

        pg.FinalStage = Loc.T("완료");
        progress.Report(new(name, pg.FinalStage + WarnSuffix(pg), 100, Done: true, TranslateFailed: pg.TranslateFailed, Warning: pg.Warning));
    }

    /// <summary>글자 지운 자리를 다시 그린 쪽이면 그리기 전 그림을 결과 옆에 남김 (결과 창이 자리마다 고르게), 아니면 지난 것을 지움</summary>
    /// <remarks>못 남겨도 결과물은 맞으니 알리기만 함</remarks>
    /// <param name="work">식자한 바탕 그림 (글 지운 그림이거나 채색한 그림)</param>
    private void KeepRedrawn(RunContext cx, ReviewPage pg, string work)
    {
        try { if (RedrawnPage.Keep(work, pg.OutPath)) _redrawnFiles.Add(pg.File); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn(cx, pg, Loc.T("다시 그리기 전 그림을 남기지 못해 이 장은 손질 탭에서 고를 수 없다냥: ") + ex.Message); }
    }

    /// <summary>식자 없이 결과물을 새로 썼을 때 이 원고의 옛 식자 정보를 옆으로 치움 (<see cref="LetterSidecar.SetAside"/>)</summary>
    /// <remarks>번역을 끄고 다시 돌렸거나 이번엔 글이 없는 경우. 그대로 두면 결과 창이 없는 글을 보여 주고 [지우기]가 옛 번역을 원고 위에 식자함.
    /// 원고에서 새로 돌린 실행만 치움 (다시 렌더링은 그 장의 식자 정보로 도는 길). 못 치우면 경고만 (결과물은 이미 맞게 쓰였음)</remarks>
    private static void SetStaleLetteringAside(RunContext cx, ReviewPage pg)
    {
        if (!pg.FromSource) return;   // 다시 렌더링은 안 건드림
        try { LetterSidecar.SetAside(pg.OutPath, pg.File); }
        catch (Exception ex) { Warn(cx, pg, Loc.T("옛 식자 정보를 치우지 못했다냥: ") + ex.Message); }
    }

    /// <summary>역식의 앞 절반: 검열을 지운 그림에서 글을 찾아 읽고 번역하고 지움</summary>
    /// <remarks>블록은 장에 적고 (2차의 끝에서 식자함) 글 지운 그림의 경로를 돌려줌.
    /// 번역이 실패하고 이 장의 검열을 지웠으면 그 그림을 그대로 돌려주고 블록 없이 감 (번역 없이 저장: <see cref="ReviewPage.TranslateFailed"/>)</remarks>
    /// <param name="work">검열을 지운 그림 (검열이 없던 장은 원고)</param>
    /// <param name="censorRemoved">이 장의 검열을 지웠는지</param>
    /// <returns>글 지운 그림의 경로</returns>
    private async Task<string> TranslateAsync(RunContext cx, ReviewPage pg, int i, string work, bool censorRemoved)
    {
        var name = pg.File;
        // 번역본 가져오기면 읽기·번역·지우기 대신 그림째 옮김
        if (cx.Donors != null) return await OverlayAsync(cx, pg, work);
        var status = new Progress<string>(m => cx.Progress.Report(new(name, m, 55)));
        // 전에 돌려 사용자가 번역을 고쳐 두었으면 그 글은 다시 번역한 글로 안 덮음 (TranslateKeepEdited), 못 읽으면 알리고 새 번역으로 감
        IReadOnlyList<TextBlockInfo>? previous = null;
        if (settings.TranslateKeepEdited)
        {
            // 식자 정보가 잠겨 있으면 (백신·동기화) 여기서 던져 그 장을 멈춤: 새 번역으로 가면 식자 걸음이 그 json을 새 블록으로 덮어 고친 글이 사라짐
            // 깨진 것은 읽을 것이 없으니 알리고 새 번역으로 감 (멈추면 그 장을 영영 다시 못 돌림)
            previous = PreviousBlocks(pg.OutPath, pg.File, settings.TranslateTarget, out bool unreadable);
            if (unreadable) Warn(cx, pg, Loc.T("전에 고친 번역을 읽지 못했다냥(식자 정보가 깨졌다냥) — 이 장은 새 번역으로 간다냥"));
        }
        // 지키기를 꺼도 손으로 넣은 글은 옮김, 켰으면 번역기가 옮김 (사용자 결정)
        var handOld = settings.TranslateKeepEdited ? null : EarlierBlocksOrNone(pg.OutPath, pg.File, settings.TranslateTarget);
        // 제목·그림 속 글 기록: 쥐였거나 못 읽으면 던짐 = 그 장의 실패 (번역하기 전), 깨졌으면 경고 한 번 하고 그 쪽은 안 고르고 안 씀
        var (text, textBroken) = ReadTextRecord(cx, pg);
        pg.TextRecord = text;
        // 번역 응답을 기다리는 동안 다음 쪽을 미리 읽게 함
        string? next = NextToTranslate(cx, i);
        // 번역(효과음 자리 찾기 포함)이 실패해도 검열을 지운 그림은 버리지 않고 번역 없이 저장함 (사용자 결정)
        // 그 뒤는 번역을 끈 실행과 같음: 채색을 켰으면 채색하고 식자 없이 저장, 전의 식자 정보는 옆으로 치움 (SetStaleLetteringAside, 다음 번역 때 고친 글이 돌아옴)
        // 검열을 지울 것이 없던 장은 남길 게 없으니 던져서 그 장의 실패로 둠 (전의 식자 정보를 못 읽은 실패도 이 앞에서 던져 그 장의 실패)
        string Untranslated(Exception ex)
        {
            pg.Blocks = [];
            pg.TranslateFailed = true;
            Warn(cx, pg, Loc.F($"번역에 실패해 검열을 지운 그림을 번역 없이 저장했다냥 — {ex.Message}"));
            return work;
        }
        // 효과음 Carrot 방식: 이 쪽의 효과음 자리 — 기록이 있으면 그대로, 없거나 '다시 찾기'면 원고에서 찾아 바로 기록 (번역 성공과 상관없이)
        IReadOnlyList<Rect2d>? sfx = null;
        if (cx.SfxFlow)
        {
            var (record, broken) = ReadSfxRecord(cx, pg);   // 쥐였거나 못 읽으면 던짐 = 그 장의 실패 (다시 찾아 덮으면 결정·결과를 잃음)
            // 효과음 창에서 상자만 그려 둔 기록은 자리를 찾은 적이 없어 지금 찾음
            bool drawnOnly = record is { EffectsFound: false } && !cx.SfxRefind;
            if (record == null || cx.SfxRefind || drawnOnly)
            {
                KoharuManifest found;
                try { found = await FindSfxAsync(cx, pg); }
                catch (OperationCanceledException) when (cx.Ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (censorRemoved) { return Untranslated(SfxFailure(ex)); }
                catch (Exception ex) { throw SfxFailure(ex); }
                record = drawnOnly ? SfxSidecar.Found(found, pg.File, record!) : SfxSidecar.Detected(found, pg.File, record);
                // 깨진 기록은 덮지 않음 (지우면 다음 번역 때 새로 지음)
                if (!broken) WriteSfxRecord(pg, record);
            }
            pg.SfxRecord = record;
            sfx = record.SplitBoxes();
            // 이 쪽을 번역·지우는 동안 다음 쪽의 자리를 미리 찾음
            StartSfxAhead(cx, i);
        }
        // 끝난 제목은 늘 비켜 두고, Codex가 준비된 작업이 자동이면 보낼 묶음도 고름 (깨진 기록의 쪽은 번역기 그대로)
        var keep = TitleKeep.None;
        var titles = textBroken ? null : TitleKeepFor(cx, pg, text, previous ?? handOld, k => keep = k);
        // 고른 묶음이 기록되지 않으면 그만큼 작업의 자동 상한을 돌려줌 (다음 제목 쪽이 씀)
        void RefundTitles()
        {
            if (cx.Texts == null || keep.GroupIds.Count == 0) return;
            cx.Texts.Budget.Left += keep.GroupIds.Count;
            keep = TitleKeep.None;
        }
        // 검열을 지운 쪽이면, 쪽 그림을 보고 번역하는 번역기에는 지우기 전의 원고를 보내게 함 (검열을 지운 그림은 밖으로 안 나감)
        string? scan = censorRemoved ? pg.File : null;
        PageTranslation tr;
        try
        {
            tr = TranslatePageOverride != null
                ? TranslatePageOverride(new TranslateCall(work, cx.WorkDir, pg.WorkKey, previous, next, false, i, sfx, Titles: titles, Source: cx.Source, Scan: scan))
                : await cx.Translator!.TranslatePageAsync(work, cx.WorkDir, status, cx.Ct, pg.WorkKey, next, previous, order: i, sfxRegions: sfx, titleKeep: titles, scanPath: scan);   // 쪽의 차례 (쪽마다 검토하면 번역이 차례대로 안 돌아, 앞 쪽 문맥을 차례로 고름)
        }
        catch (OperationCanceledException) when (cx.Ct.IsCancellationRequested) { throw; }   // 사용자 취소만 작업 전체를 멈춤
        catch (Exception ex) when (censorRemoved) { RefundTitles(); return Untranslated(ex); }
        catch (Exception) { RefundTitles(); throw; }   // 그 장의 실패
        // 번역기가 읽은 그림은 원고이거나 크기가 같은 그림 (검열을 지운 것)이라 그 크기를 식자에 넘김 (원본을 크기만 보려고 다시 디코드하지 않게)
        (pg.SrcW, pg.SrcH) = (tr.Width, tr.Height);
        pg.Blocks = tr.Blocks;
        // 찾은 후보를 기록함 (Codex가 준비된 작업만, 깨진 기록은 안 덮음)
        bool recorded = false;
        if (cx.Texts != null && !textBroken && tr.Texts != null) pg.TextRecord = SaveTextCandidates(cx, pg, text, tr.Texts, keep, out recorded);
        if (!recorded) RefundTitles();
        // 얹을 결과가 있거나 보낼 제목을 고른 쪽은 블록이 없어도 식자 정보를 남김 (작업 끝 제목 걸음이 얹을 바탕)
        pg.TextLayers = HasTextResults(pg.TextRecord) || keep.GroupIds.Count > 0;
        if (handOld != null)
        {
            // 손으로 넣은 글을 새 블록 뒤에 붙임 (겹치면 숨김)
            var carried = TextBlockInfo.CarryAdded(tr.Blocks, handOld, out int handAdded);
            if (handAdded > 0)
            {
                pg.Blocks = carried;
                ((IProgress<string>)status).Report(Loc.F($"손으로 넣은 글 {handAdded}개는 그대로 둔다냥"));
            }
        }
        // 전에 원문으로 되돌린 자리는 이번에도 원문으로 (손질 레이어에 그 원문이 남아 있음, 목표 언어를 바꿔도 같음)
        if (EarlierBlocksOrNone(pg.OutPath, pg.File, target: null) is { } earlier)
        {
            pg.Blocks = TextBlockInfo.CarryKeptSource(pg.Blocks, earlier, out int keptSource);
            if (keptSource > 0) ((IProgress<string>)status).Report(Loc.F($"원문으로 되돌린 글 {keptSource}개는 그대로 둔다냥"));
        }
        // 창에서 보낸 끝난 결과가 숨긴 대사는 다시 숨김 (지운 조각과 그림 사이에 끼지 않게, 되돌리면 되살림)
        pg.Blocks = TextSendRun.HideAgain(pg.Blocks, text, pg.SrcW, pg.SrcH);
        // 다른 번역기로 메웠거나 못 옮긴 줄이 있으면 그 장의 경고로 남김
        if (ReviewWarning(tr.Blocks) is { } check) Warn(cx, pg, check);
        // 글자 지운 자리 다시 그리기: LaMa가 뭉갠 자리 (그림 위의 글)만 SDXL로, 실패해도 이 장은 LaMa 결과로 감 (경고만)
        if (settings.UsesTextRegen && tr.RegenMaskPath != null && cx.Client != null
            && await TextRegenFileAsync(cx.Client, cx.ComfyOutputDir, tr.InpaintedPath, tr.RegenMaskPath, i, cx.Ct, status, tr.RegenBlocks) is { } regenWarn)
            Warn(cx, pg, regenWarn);
        return tr.InpaintedPath;
    }

    /// <summary>다음에 번역할 쪽의 그림 (미리 읽어 두라고 번역 쪽에 알림)</summary>
    /// <remarks>번역으로 가져갈 그림이 정해진 쪽만: 2단계면 복원된 그림(<see cref="ReviewPage.Restored"/>), 한 줄 흐름은 검열 제거를 안 쓸 때의 원고.
    /// 틀려도 결과는 같음 (미리 읽은 것은 열쇠가 달라 버려짐: <see cref="Prefetched{T}"/>)</remarks>
    /// <param name="i">지금 장의 차례</param>
    /// <returns>다음 쪽의 그림 경로, 미리 읽을 수 없으면 null</returns>
    private string? NextToTranslate(RunContext cx, int i)
    {
        if (cx.Pages is not { } all || i < 0 || i + 1 >= all.Count) return null;
        var next = all[i + 1];
        if (next.Error != null || next.Began) return null;   // 실패했거나 이미 번역에 들어간 쪽은 미리 읽어 봐야 버림
        if (next.Restored != null) return next.Restored;   // 2단계: 다음 쪽은 이미 복원됨 → 그 그림으로
        return !settings.EnableDecensor ? next.File : null;   // 한 줄 흐름: 검열 제거를 안 쓰면 원고 그대로 번역으로 감
    }

    /// <summary>다시 렌더링: 검열 제거 전 원고(pre)에 원문 글이 남아 있는 장은 검열을 다시 지운 그림(<paramref name="work"/>)에서 글을 다시 지운다 — 번역기는 부르지 않는다
    /// (식자는 그 장의 식자 정보의 글로 한다 — 손으로 고친 글·자리가 그대로 남는다). 글 지운 그림의 경로를 돌려준다.
    /// 번역 모델(글자 감지·읽기·LaMa)이 있어야 한다 — 없으면 그 장의 실패(글을 못 지운 채 식자하면 원문 위에 번역이 겹친다).</summary>
    private async Task<string> EraseAgainAsync(RunContext cx, ReviewPage pg, int i, string work)
    {
        var name = pg.File;
        var status = new Progress<string>(m => cx.Progress.Report(new(name, m, 55)));
        PageTranslation tr;
        // 원본 언어가 자동이면 그 장을 읽었던 언어를 식자 정보의 원문으로 가림 (못 가리면 설정 그대로 — 엔진이 일본어로 읽음)
        var pinned = SourceLanguage.Pin(settings, pg.Blocks);
        if (TranslatePageOverride != null)
            tr = TranslatePageOverride(new TranslateCall(work, cx.WorkDir, pg.WorkKey, pg.Blocks, null, true, Source: ReferenceEquals(pinned, settings) ? null : pinned.TranslateSource));
        else
        {
            var eraser = Eraser(cx, pinned);
            if (!eraser.IsReady) throw new FileNotFoundException(EraseAgainNeedsModels);   // 다시 렌더링이 시작 전에 먼저 보므로 (RedoPageAsync) 여기는 그 사이 모델이 사라진 경우
            tr = await eraser.TranslatePageAsync(work, cx.WorkDir, status, cx.Ct, pg.WorkKey, eraseFor: pg.Blocks);
        }
        // 식자 정보의 블록 중 제 원문을 못 찾은 것: 검열을 다시 지운 그림에서 글이 달리 잡힘 (재생성이 그 자리를 다시 그렸거나 감지가 흔들림), 그 자리에 원문이 남았을 수 있음
        if (tr.Unmatched > 0) Warn(cx, pg, Loc.F($"식자한 글 {tr.Unmatched}개는 지울 원문을 그림에서 못 찾았다냥 — 그 자리에 원문이 남았는지 확인해 줘냥"));
        if (settings.UsesTextRegen && tr.RegenMaskPath != null)
        {
            // 글자 자리 다시 그리기는 ComfyUI를 씀: 이 다시 렌더링이 엔진을 쓰는 실행 (재생성·채색)일 때만 돌고, 아니면 그 자리는 LaMa 결과 (알림)
            if (cx.Client == null) Warn(cx, pg, Loc.T("글자 자리 다시 그리기(SDXL)는 이 다시 렌더링에서 돌지 않았다냥 — 그 자리는 LaMa로 메웠다냥"));
            else if (await TextRegenFileAsync(cx.Client, cx.ComfyOutputDir, tr.InpaintedPath, tr.RegenMaskPath, i, cx.Ct, status, tr.RegenBlocks) is { } regenWarn) Warn(cx, pg, regenWarn);
        }
        return tr.InpaintedPath;
    }

    /// <summary>글을 다시 지울 엔진 — 실행에서 한 번 만들어 같이 씀 (원본 언어가 자동이면 가린 언어마다 하나)</summary>
    /// <param name="pinned">그 장의 언어를 넣은 설정 (<see cref="SourceLanguage.Pin(AppSettings, IEnumerable{TextBlockInfo})"/> — 안 가렸으면 러너의 설정 그대로)</param>
    private EmbeddedTranslator Eraser(RunContext cx, AppSettings pinned)
    {
        if (ReferenceEquals(pinned, settings)) return cx.Translator ??= new EmbeddedTranslator(settings, _onnx);
        if (!cx.Erasers.TryGetValue(pinned.TranslateSource, out var eraser)) cx.Erasers[pinned.TranslateSource] = eraser = new EmbeddedTranslator(pinned, _onnx);
        return eraser;
    }

    /// <summary>글을 다시 지워야 하는데 번역 모델이 없을 때의 안내 글</summary>
    internal static string EraseAgainNeedsModels => Loc.T("이 장은 검열을 지운 뒤 글자를 다시 지워야 하는데 번역 엔진 모델이 없다냥 — 설정 → 구성요소에서 받아 줘냥.");

    /// <summary>검열 제거 전 원고(pre)와 원고가 다른 그림이라고 보는 문턱 — 값이 <see cref="PreTextLevel"/> 넘게 다른 픽셀이 <see cref="PreTextPixels"/>개 이상이면 pre는 글을 지운 그림이다
    /// (글자 획은 검정이 바탕색으로 200쯤 바뀐다. 같은 원고를 다시 디코드한 차이는 0이고 디코더가 바뀌어도 한두 단계다).</summary>
    internal const int PreTextLevel = 40, PreTextPixels = 30;

    /// <summary>검열 제거 전 원고(pre)에 원문 글이 남아 있는가 = pre가 원고 그대로인가. 검열을 지운 뒤에 번역한 결과(2026-11-29~)는 그렇고, 번역이 먼저 돌던 때의 결과는 pre가 이미 글을 지운 그림이다.
    /// 식자 정보에 적어 두지 않고 그림으로 가린다 — 옛 결과의 자리에서 새로 돌리다 멈춘 장(pre만 새로 쓰였다)도 맞게 가려진다.
    /// 원고를 못 읽거나 크기가 다르면 견줄 수 없다: 남아 있다고 본다(이미 지운 그림에서는 다시 지울 글이 없을 뿐이지만, 안 지우면 원문 위에 번역이 식자된다).</summary>
    internal static bool PreHoldsSourceText(string prePath, string file)
    {
        try
        {
            using var pre = ImgIo.Read(prePath, ImreadModes.Color);
            if (pre.Empty()) return false;   // 못 읽는 pre는 2차가 그 장의 실패로 멈춘다 — 여기서 정할 것이 없다
            using var src = ImgIo.Read(file, ImreadModes.Color);
            if (src.Empty() || src.Size() != pre.Size()) return true;
            using var diff = new Mat();
            Cv2.Absdiff(pre, src, diff);
            // 어느 채널이든 문턱을 넘으면 다른 픽셀이다 — 밝기로 뭉쳐 보면 색만 다른 그림이 같은 그림으로 읽힌다
            using var alike = new Mat();
            Cv2.InRange(diff, Scalar.All(0), Scalar.All(PreTextLevel), alike);
            return pre.Rows * pre.Cols - Cv2.CountNonZero(alike) < PreTextPixels;
        }
        catch { return true; }
    }

    /// <summary>이 원고를 전에 같은 목표 언어로 돌린 결과의 식자 블록을 구함 (고친 번역을 지킬 때 봄: <see cref="TextBlockInfo.CarryEdits"/>)</summary>
    /// <remarks>식자 정보가 없거나, 다른 원고의 것이거나, 같은 이름의 원고가 다른 그림으로 바뀌었거나 (길이가 다름), 목표 언어가 다르면 null (한국어로 고친 글을 영어 결과에 남기지 않음).
    /// json이 잠겨 있으면 기다렸다 다시 읽고 끝내 못 읽으면 던짐 (그 장의 실패: 삼키면 2차가 새 블록으로 덮어 고친 글이 사라짐). 깨진 json은 unreadable로 알리고 null</remarks>
    /// <param name="unreadable">깨진 json이라 못 읽었으면 true</param>
    /// <returns>전의 블록, 없으면 null</returns>
    internal static IReadOnlyList<TextBlockInfo>? PreviousBlocks(string outPath, string file, string? target, out bool unreadable)
    {
        unreadable = false;
        LetterSidecar? record;
        try { record = LoadLetterRecordWaitingOutLock(outPath); }
        catch (InvalidDataException) { unreadable = true; return null; }
        // 본 식자 정보가 없으면 치워 둔 것에서 (번역 없이 다시 돌린 장: LetterSidecar.SetAside), 번역을 다시 켜고 돌리면 고친 글이 돌아옴
        record ??= LetterSidecar.LoadAside(outPath);
        if (record == null || !record.BelongsTo(file)) return null;
        if (record.SrcLen > 0 && record.SrcLen != MaskSidecar.LengthOf(file)) return null;   // 같은 이름의 원고가 다른 그림으로 바뀜
        return target == null || string.Equals(record.Target, target, StringComparison.OrdinalIgnoreCase) ? record.Blocks : null;
    }

    /// <summary>전의 블록을 구함, 못 읽으면 없는 셈 (손으로 넣은 글 옮기기용)</summary>
    /// <remarks>잠겼거나 깨져도 그 장을 멈추지 않음</remarks>
    /// <returns>전의 블록, 없거나 못 읽으면 null</returns>
    internal static IReadOnlyList<TextBlockInfo>? EarlierBlocksOrNone(string outPath, string file, string? target)
    {
        try { return PreviousBlocks(outPath, file, target, out _); }
        catch (IOException) { return null; }
    }

    /// <summary>번역을 확인할 줄이 있으면 그 장의 경고 글을 만듦 (다른 번역기로 메움·못 옮김)</summary>
    /// <returns>경고 글, 확인할 줄이 없으면 null</returns>
    internal static string? ReviewWarning(IReadOnlyList<TextBlockInfo> blocks)
    {
        int filled = blocks.Count(b => b.NeedsReview() && b.Review == ReviewMark.Filled);
        int failed = blocks.Count(b => b.NeedsReview() && b.Review != ReviewMark.Filled && b.Review != ReviewMark.Revised);   // 화 전체 검수가 고친 줄은 실패가 아님
        if (filled + failed == 0) return null;
        return Loc.F($"번역을 확인할 줄 {filled + failed}개다냥 (다른 번역기로 메움 {filled} · 못 옮김 {failed}) — 결과 창 식자 탭의 ⚠ 표시를 보라냥");
    }

    /// <summary>완료 줄에 붙일 경고 꼬리</summary>
    private static string WarnSuffix(ReviewPage pg) => pg.Warning == null ? "" : " · ⚠ " + pg.Warning;

    /// <summary>장의 경고 자리는 하나라 뒤의 경고가 앞의 것을 덮지 않게 이음 (같은 글은 한 번만)</summary>
    /// <param name="earlier">앞의 경고 (없으면 null)</param>
    /// <returns>이어 붙인 경고 글</returns>
    internal static string JoinWarning(string? earlier, string message)
    {
        if (string.IsNullOrEmpty(earlier)) return message;
        return earlier.Split(" / ").Contains(message) ? earlier : earlier + " / " + message;
    }

    /// <summary>치명적이지 않은 문제를 알림 (행 상태에 바로 보이고 그 장의 '완료' 줄에도 붙음, 여럿이면 이어서)</summary>
    private static void Warn(RunContext cx, ReviewPage pg, string message)
    {
        pg.Warning = JoinWarning(pg.Warning, message);
        cx.Progress.Report(new(pg.File, message, -1));   // 진행률은 그대로 (-1 = 안 바꿈, 48%로 되돌리면 92%까지 간 행이 뒤로 감)
    }

    /// <summary>효과음 흐름: 이 쪽의 기록을 읽음</summary>
    /// <returns>(기록, 깨졌는지) — 없거나 남의 것이면 (null, false), 깨졌으면 경고하고 (null, true)</returns>
    /// <exception cref="IOException">쥐였거나 못 읽음 (그 장의 실패)</exception>
    private static (SfxSidecar? Record, bool Broken) ReadSfxRecord(RunContext cx, ReviewPage pg)
    {
        try { return (SfxSidecar.Load(pg.OutPath, pg.File), false); }
        catch (InvalidDataException ex)
        {
            Warn(cx, pg, ex.Message);
            return (null, true);
        }
    }

    /// <summary>원고 쪽에서 효과음 자리를 찾음 (Koharu — 글을 지운 그림이 아니라 원고로)</summary>
    /// <returns>효과음 영역 (쪽 px)</returns>
    /// <exception cref="OperationCanceledException">멈춤 (실행 중이어도 끊음)</exception>
    private async Task<KoharuManifest> FindSfxAsync(RunContext cx, ReviewPage pg)
    {
        cx.Progress.Report(new(pg.File, Loc.T("효과음 자리 찾는 중이다냥"), 55));
        Task<KoharuManifest>? ahead;
        lock (cx.SfxAhead) cx.SfxAhead.Remove(pg.File, out ahead);
        // 앞 쪽이 미리 찾기 시작했으면 그것을 받음
        return await (ahead ?? FindSfxTask(cx, pg.File));
    }

    /// <summary>원고 한 쪽의 효과음 자리 찾기를 뒤에서 돌림</summary>
    private Task<KoharuManifest> FindSfxTask(RunContext cx, string file) => Task.Run(() =>
    {
        using var page = ImgIo.Read(file, ImreadModes.Color);
        if (page.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(file)}"));
        return KoharuOverride != null ? KoharuOverride(page) : cx.Koharu!.FindEffects(page, cx.Ct);
    }, cx.Ct);

    /// <summary>다음 쪽의 효과음 자리를 미리 찾기 시작함 (자리를 찾아야 하는 쪽만, 한 번에 하나)</summary>
    /// <param name="i">지금 장의 차례</param>
    private void StartSfxAhead(RunContext cx, int i)
    {
        if (cx.Pages is not { } all || i < 0 || i + 1 >= all.Count) return;
        var next = all[i + 1];
        if (next.Error != null || next.Began) return;
        if (!cx.SfxRefind)
        {
            // 찾은 기록이 있거나 기록을 못 읽는 쪽은 그 쪽의 차례에 맡김
            try { if (SfxSidecar.Load(next.OutPath, next.File) is { EffectsFound: true }) return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
        }
        lock (cx.SfxAhead)
        {
            if (cx.SfxAhead.Count > 0) return;
            var task = FindSfxTask(cx, next.File);
            _ = task.ContinueWith(x => _ = x.Exception, TaskScheduler.Default);   // 안 받아 간 실패가 떠돌지 않게
            cx.SfxAhead[next.File] = task;
        }
    }

    /// <summary>미리 찾던 일이 남았으면 끝나기를 기다림 (이 뒤에 모델이 내려감)</summary>
    private static async Task DropSfxAheadAsync(RunContext cx)
    {
        Task<KoharuManifest>[] left;
        lock (cx.SfxAhead) { left = [.. cx.SfxAhead.Values]; cx.SfxAhead.Clear(); }
        foreach (var task in left)
            try { await task; } catch { }
    }

    /// <summary>효과음 자리 찾기의 실패를 까닭이 보이게 감쌈</summary>
    private static InvalidOperationException SfxFailure(Exception ex) => new(Loc.F($"효과음 자리 찾기가 실패했다냥: {ex.Message}"), ex);

    /// <summary>효과음 흐름: 감지한 기록을 씀</summary>
    /// <exception cref="IOException">못 씀 (그 장의 실패)</exception>
    private static void WriteSfxRecord(ReviewPage pg, SfxSidecar record)
    {
        try { SfxSidecar.Write(pg.OutPath, record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(Loc.F($"효과음 기록을 저장하지 못했다냥: {ex.Message}"), ex);
        }
    }

    /// <summary>이 쪽의 효과음 기록: 식자에 얹을 것과 작업 끝에 쓸 것</summary>
    /// <remarks>효과음 흐름의 번역 = 번역 걸음이 읽거나 지은 기록을 얹고, 꺼져 있었으면 결과물 뒤에 켠 것을 씀 ·
    /// 다시 렌더링 = 기록 파일이 있을 때만 읽어 얹음 (효과음을 안 쓴 쪽은 원고를 안 건드림) · 그 밖의 실행 = 아무것도 안 읽음 (식자가 없는 다시 렌더링은 얹을 효과음이 있는 쪽만 얹음).
    /// 깨진 기록은 경고하고 얹지 않음 (기록은 그대로)</remarks>
    /// <returns>(얹을 기록, 쓸 기록), 없으면 null</returns>
    /// <exception cref="IOException">기록이 끝내 쥐여 있음 (그 장의 실패 — 아무것도 쓰기 전)</exception>
    private static (SfxSidecar? Draw, SfxSidecar? Write) SfxRecordsFor(RunContext cx, ReviewPage pg)
    {
        // 효과음 흐름: 이번 실행은 Carrot 방식이라 효과음을 얹음 (Off는 결과물을 쓴 뒤에 끔 — 중간에 멈춘 쪽에 섞이지 않게)
        if (pg.FromSource && cx.SfxFlow)
            return pg.SfxRecord is { } r ? (r with { Off = false }, r.Off ? r with { Off = false } : null) : (null, null);
        // 효과음 흐름이 아닌 번역·검열 제거만 한 실행은 안 읽음
        if (pg.FromSource) return (null, null);
        // 다시 렌더링은 기록이 없으면 안 읽음
        if (!File.Exists(SfxSidecar.JsonPathFor(pg.OutPath))) return (null, null);
        try
        {
            var r = SfxSidecar.Load(pg.OutPath, pg.File);
            // 식자가 없는 다시 렌더링은 얹을 효과음이 있는 쪽만
            return pg.Blocks.Count > 0 || pg.Overlaid || HasSfx(r) ? (r, null) : (null, null);
        }
        catch (InvalidDataException ex)
        {
            Warn(cx, pg, Loc.F($"효과음을 얹지 못했다냥: {ex.Message}"));
            return (null, null);
        }
    }

    /// <summary>얹을 것이 있는 켜진 효과음 기록인지 (대사가 없어도 식자 정보를 남길 쪽)</summary>
    private static bool HasSfx(SfxSidecar? r) =>
        r is { Off: false } && (r.Regions.Count > 0 || r.ManualRegions.Count > 0 || r.Blocks.Count > 0 || r.ErasePatches.Count > 0);

    /// <summary>작업 끝에 효과음 기록을 고침: 효과음 흐름이면 꺼져 있던 기록을 켬, 효과음 흐름이 아닌 번역이면 있는 기록을 끔</summary>
    /// <remarks>못 쓰면 경고만 남김 (결과물은 이미 맞게 쓰임)</remarks>
    /// <param name="write">쓸 기록 (<see cref="SfxRecordsFor"/>), 없으면 null</param>
    private static void SaveSfxRecord(RunContext cx, ReviewPage pg, SfxSidecar? write)
    {
        try
        {
            if (pg.FromSource && cx.SfxFlow) { if (write != null) SfxSidecar.Write(pg.OutPath, write); }
            else if (pg.FromSource && cx.Translate) TurnSfxOff(pg);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cx.Ct.IsCancellationRequested)
        {
            Warn(cx, pg, Loc.F($"효과음 기록을 고치지 못했다냥: {ex.Message}"));
        }
    }

    /// <summary>효과음 흐름이 아닌 번역이 다시 식자한 쪽의 기록을 끔 (그 뒤 어느 길로 식자해도 효과음을 안 얹음, 파일은 둠)</summary>
    /// <exception cref="IOException">기록이 끝내 쥐여 있음</exception>
    /// <exception cref="InvalidDataException">기록이 깨짐</exception>
    private static void TurnSfxOff(ReviewPage pg)
    {
        if (!File.Exists(SfxSidecar.JsonPathFor(pg.OutPath))) return;   // 기록이 없으면 끌 것도 없음
        if (SfxSidecar.Load(pg.OutPath, pg.File) is { Off: false } old) SfxSidecar.Write(pg.OutPath, old with { Off = true });
    }

    /// <summary>이 쪽의 제목·그림 속 글 기록을 읽음 (끝난 제목을 지키고 후보를 더하려고)</summary>
    /// <returns>기록(없거나 남의 것이면 null)과 깨졌는지 — 깨졌으면 경고 한 번</returns>
    /// <exception cref="IOException">쥐였거나 못 읽음 (그 장의 실패 — 끝난 제목 자리를 대사로 번역해 덮지 않게)</exception>
    private static (TextSidecar? Record, bool Broken) ReadTextRecord(RunContext cx, ReviewPage pg)
    {
        try { return (TextSidecar.Load(pg.OutPath, pg.File), false); }
        catch (InvalidDataException ex)
        {
            Warn(cx, pg, ex.Message);
            return (null, true);
        }
    }

    /// <summary>글 기록에 얹을 결과(블록·지운 조각)가 있는지 — 꺼짐은 안 봄 (원고에서 번역하는 작업은 켬)</summary>
    private static bool HasTextResults(TextSidecar? r) => r != null && (r.Blocks.Count > 0 || r.ErasePatches.Count > 0);

    /// <summary>이 쪽의 켜진 글 기록에 지운 조각이 있는지 (식자가 얹는 것)</summary>
    /// <returns>있으면 true, 기록이 없거나 꺼졌거나 못 읽으면 false</returns>
    private static bool TextPatchesOn(ReviewPage pg)
    {
        try { return TextSidecar.Load(pg.OutPath, pg.File) is { Off: false, ErasePatches.Count: > 0 }; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>번역기가 원문 그대로 둘 제목을 고르는 함수를 지음 — 끝난 결과는 늘 비켜 두고, Codex가 준비된 작업이 자동이면 보낼 묶음도 고름</summary>
    /// <param name="record">이 쪽의 글 기록 (꺼진 것도 결과를 씀), 없으면 null</param>
    /// <param name="earlier">전 식자 정보의 블록 (고치거나 넣은 대사와 겹치는 묶음은 안 보냄), 없으면 null</param>
    /// <param name="chosen">번역기가 부르면 고른 것을 받음</param>
    /// <returns>함수, Codex가 준비 안 됐고 얹을 결과도 없고 제목 쪽을 비켜 두지도 않으면 null (번역기가 묶음을 찾지도 않음)</returns>
    private Func<PageTitles, TitleKeep>? TitleKeepFor(RunContext cx, ReviewPage pg, TextSidecar? record, IReadOnlyList<TextBlockInfo>? earlier, Action<TitleKeep> chosen)
    {
        // 제목 쪽은 통째로 비켜 둠 (Codex 준비와 상관없이, 책의 어느 쪽이든 — 사용자 결정)
        bool skip = settings.TranslateSkipTitlePages;
        // 기록할 것도 지킬 것도 비켜 둘 것도 없으면 번역기는 지금 그대로
        if (cx.Texts == null && !HasTextResults(record) && !skip) return null;
        bool auto = cx.Texts?.Auto == true;
        // 가리기를 켠 자동은 가림을 확인한 쪽만, 가린 자리에 닿는 묶음은 빼고
        var strokes = auto && settings.SfxSendMask ? TitleSend.ConfirmedStrokes(cx.Texts!.Masks, pg.File) : null;
        bool maskOk = !settings.SfxSendMask || strokes != null;
        var edited = (earlier ?? []).Where(b => b.IsEdited() || b.Added || b.ManualRect).Select(b => new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1)).ToList();
        var budget = cx.Texts?.Budget ?? new TitleBudget();
        return titles =>
        {
            int w = titles.Width, h = titles.Height;
            using var mask = strokes is { Count: > 0 } ? Codex.SfxMask.Rasterize(w, h, strokes) : null;
            // 효과음 흐름이 이 쪽에 얹을 효과음 결과
            var sfx = (pg.SfxRecord?.Blocks ?? []).Select(b => b.Box.ToPixels(w, h)).OfType<Rect>().ToList();
            var keep = TitleSend.Choose(titles, record, new TitleChoice(auto, maskOk,
                r => mask != null && Codex.SfxMask.Touches(mask, SfxBox.FromPixels(r.X, r.Y, r.Right, r.Bottom, w, h)), sfx, edited, skip), budget);
            chosen(keep);
            return keep;
        };
    }

    /// <summary>이번에 찾은 후보로 글 기록을 다시 지어 씀</summary>
    /// <remarks>옛 것과 다르고, 옛 것이 있거나 찾은 것이 있을 때만 씀. 그림 속 글은 이 쪽의 식자할 블록·효과음 자리를 비켜서 찾음</remarks>
    /// <param name="old">이 쪽의 글 기록 (주인이 맞는 것), 없으면 null</param>
    /// <param name="texts">번역기가 돌려준 이 쪽의 후보</param>
    /// <param name="keep">이 쪽에서 고른 것 (Auto)</param>
    /// <param name="saved">찾은 것이 기록에 남았는지 (같은 것이라 안 쓴 것도 남은 셈), 못 썼으면 false</param>
    /// <returns>지금의 기록, 못 썼으면 옛 것 (경고)</returns>
    private static TextSidecar? SaveTextCandidates(RunContext cx, ReviewPage pg, TextSidecar? old, PageTexts texts, TitleKeep keep, out bool saved)
    {
        saved = true;
        var found = TitleSend.Found(texts, keep, pg.Blocks, pg.SfxRecord?.SplitBoxes());
        // 옛 기록도 찾은 것도 없으면 새 파일을 안 만듦
        if (old == null && found.Count == 0) return null;
        var next = TextSidecar.WithFound(old, pg.File, found);
        // 같은 것을 또 찾았으면 안 씀 (목록 칸이 참조 비교라 json으로 견줌)
        if (System.Text.Json.JsonSerializer.Serialize(next) == System.Text.Json.JsonSerializer.Serialize(old)) return old;
        try
        {
            TextSidecar.Write(pg.OutPath, next);
            return next;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn(cx, pg, Loc.F($"제목·글 기록을 고치지 못했다냥: {ex.Message}"));
            saved = false;
            return old;
        }
    }

    /// <summary>다시 렌더링: 이 쪽의 글 기록에 얹을 결과가 있는지 (블록이 없어도 식자 갈래로 가려고)</summary>
    /// <returns>켜진 기록에 결과가 있으면 true, 없거나 깨졌으면 false (깨진 것은 경고)</returns>
    /// <exception cref="IOException">기록이 쥐여 있음 (아무것도 쓰기 전에 그 장의 실패)</exception>
    private static bool TextLayersOnDisk(RunContext cx, ReviewPage pg)
    {
        if (!File.Exists(TextSidecar.JsonPathFor(pg.OutPath))) return false;
        try { return TextSidecar.Load(pg.OutPath, pg.File) is { HasLayers: true }; }
        catch (InvalidDataException ex)
        {
            Warn(cx, pg, ex.Message);
            return false;
        }
    }

    /// <summary>원고에서 번역한 쪽의 꺼진 글 기록을 켬 (번역본 가져오기가 끈 것) — 식자가 디스크의 기록을 얹으므로 결과물을 쓰기 직전에</summary>
    /// <returns>켜서 썼으면 true (결과물을 못 쓰면 되돌림 — <see cref="TurnTextBackOff"/>)</returns>
    private static bool TurnTextOn(RunContext cx, ReviewPage pg)
    {
        if (pg.TextRecord is not { Off: true } read) return false;
        try
        {
            bool wrote = false;
            // 그사이 고쳤을 수 있어 다시 읽어 Off만 고침
            if (TextSidecar.Load(pg.OutPath, pg.File) is { Off: true } now)
            {
                TextSidecar.Write(pg.OutPath, now with { Off = false });
                wrote = true;
            }
            pg.TextRecord = read with { Off = false };
            return wrote;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cx.Ct.IsCancellationRequested)
        {
            Warn(cx, pg, Loc.F($"제목·글 기록을 고치지 못했다냥: {ex.Message}"));
            return false;
        }
    }

    /// <summary>켠 글 기록을 다시 끔 — 결과물을 못 써 옛 결과물이 남은 쪽 (그 위에 끝난 제목이 얹히지 않게)</summary>
    /// <remarks>처음 오류를 던지는 길이라 못 끄면 그대로 둠</remarks>
    private static void TurnTextBackOff(ReviewPage pg)
    {
        try
        {
            if (TextSidecar.Load(pg.OutPath, pg.File) is { Off: false } now) TextSidecar.Write(pg.OutPath, now with { Off = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    /// <summary>번역본 가져오기로 결과물을 쓴 쪽은 결과 있는 글 기록을 끔 (결과가 번역본 쪽이라 안 얹음, 원고에서 다시 번역하면 켬)</summary>
    private static void TurnTextOff(RunContext cx, ReviewPage pg)
    {
        if (!pg.FromSource || cx.Donors == null || !File.Exists(TextSidecar.JsonPathFor(pg.OutPath))) return;
        try
        {
            if (TextSidecar.Load(pg.OutPath, pg.File) is { HasLayers: true } old) TextSidecar.Write(pg.OutPath, old with { Off = true });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cx.Ct.IsCancellationRequested)
        {
            Warn(cx, pg, Loc.F($"제목·글 기록을 고치지 못했다냥: {ex.Message}"));
        }
    }

    /// <summary>모든 원고 행에 같은 진행 글을 알림</summary>
    private static void Report(IProgress<PageProgress> p, IReadOnlyList<string> files, string stage, double pct)
    {
        foreach (var f in files) p.Report(new(f, stage, pct));
    }

    /// <summary>작업 그림(<paramref name="work"/>)이 **이 작업이 쓴 글자 지운 그림**인가 — 작업 폴더 안의 <c>*.inpainted.png</c>. 그런 그림은 우리 인코더가 BGR 8비트로 쓴 것이라
    /// 식자 전 원고로 그대로 복사해도 디코드해 다시 인코딩한 것과 바이트까지 같다. 채색 결과(ComfyUI가 쓴 png — 워크플로가 박혀 있고 알파가 있을 수 있다)·원본 그대로·다시 렌더링의 그림은 아니다.
    /// 검열 제거 뒤의 그림(<c>*.decensored.png</c>)도 넣지 않았다: 같은 인코더가 쓴 것이지만 검열 제거를 지난 결과물을 다루는 길은 전과 한 걸음도 다르지 않게 둔다
    /// (번역을 켠 장은 검열을 지운 뒤에 글을 지우므로 식자 걸음에 오는 그림이 <c>*.inpainted.png</c>다 — 그것은 복사한다).</summary>
    internal static bool IsOurWorkPng(string workDir, string work)
    {
        try
        {
            return work.EndsWith(".inpainted.png", StringComparison.OrdinalIgnoreCase)
                && string.Equals(Path.GetFullPath(Path.GetDirectoryName(work) ?? ""), Path.GetFullPath(workDir), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }   // 이상한 경로 — 아니라고 보고 전처럼 다시 인코딩한다
    }

    /// <summary>식자 걸음 (2차의 끝): 식자 전 원고와 식자 정보를 결과의 .neko에 남기고 번역 글을 그려 결과물을 씀</summary>
    /// <remarks>식자 정보가 있어야 결과 창 식자 탭이 글꼴·색·번역문을 바꿔 다시 식자할 수 있음 (없으면 번역부터 다시 돌려야 함).
    /// 쪽마다 하던 헛일을 줄임: 원본 크기는 번역 걸음이 적어 둔 것을 쓰고 (0이면 원본에서 읽음), 작업 그림은 한 번만 디코드하고,
    /// 식자 전 원고는 이 작업이 쓴 png면 파일을 복사함 (바이트까지 같음). 작업 그림을 못 읽으면 그 장의 실패 (식자 정보도 안 남김).
    /// 손질 레이어(<see cref="RetouchSidecar"/>)·효과음·글 지운 조각은 식자 앞에, 효과음·글 생성 그림(<see cref="SfxOverlay"/>)은 식자 뒤에 얹음 (base 파일엔 안 굽음)</remarks>
    /// <param name="commonSize">쪽 공통 글자 크기 (px)</param>
    /// <param name="srcW">원본 가로 (0이면 원본에서 읽음)</param>
    /// <param name="srcH">원본 세로 (0이면 원본에서 읽음)</param>
    /// <param name="workIsOurPng">작업 그림이 이 작업이 쓴 글자 지운 png인지 (<see cref="IsOurWorkPng"/>)</param>
    /// <param name="sfx">얹을 효과음 기록 (<see cref="SfxRecordsFor"/>), 없으면 null</param>
    /// <param name="texts">디스크의 글 기록(제목·그림 속 글)도 얹을지 (번역본 가져오기 작업은 false)</param>
    /// <param name="edition">번역본에서 가져온 쪽의 번역본 쪽 파일 (식자 정보에 적음), 그 밖의 쪽은 null</param>
    /// <returns>원문으로 되돌려 뒀지만 번역으로 다시 보인 글 수 (되살린 원문이 든 손질 레이어를 못 얹은 쪽)</returns>
    internal static int LetterAndSave(string work, string file, IReadOnlyList<TextBlockInfo> blocks, string outPath, AppSettings settings, double commonSize,
        int srcW, int srcH, bool workIsOurPng, SfxSidecar? sfx = null, bool texts = true, string? edition = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        using var baseImg = ImgIo.Read(work);
        if (srcW <= 0 || srcH <= 0)
        {
            using var srcImg = ImgIo.Read(file);
            (srcW, srcH) = srcImg.Empty() ? (0, 0) : (srcImg.Width, srcImg.Height);
        }
        // 손질 레이어·효과음·글 그림을 먼저 읽음 (쥐여 있으면 아무것도 쓰기 전에 던짐)
        using var retouch = baseImg.Empty() ? null : RetouchSidecar.Load(outPath, file, baseImg.Width, baseImg.Height);
        // 되살린 원문은 레이어에만 있음: 못 얹으면 (채색해 크기가 달라짐 등) 숨긴 번역을 다시 보임 (빈 자리로 두지 않게)
        int shown = 0;
        var given = blocks;
        if (retouch == null) blocks = TextBlockInfo.DropKeptSource(blocks, out shown);
        var sfxLayers = baseImg.Empty() ? null : SfxOverlay.Load(SfxFiles.ForOut(outPath), sfx, baseImg, settings.LetterFontFamily);
        // 디스크의 글 기록을 더함 (효과음 것은 WithText가 맡음), 번역본 가져오기 작업은 안 읽음
        using var overlay = texts && !baseImg.Empty() ? SfxOverlay.WithText(sfxLayers, SfxFiles.ForOut(outPath, TextSidecar.FilesKind), file, baseImg, settings.LetterFontFamily) : sfxLayers;
        // 식자 전 원고로 쓸 그림은 얹기 전에 떠 둠 (아래의 얹기가 baseImg에 손질·지운 조각을 굽음 — 우리 png면 파일을 복사하니 안 뜸)
        using var plain = workIsOurPng || baseImg.Empty() ? null : baseImg.Clone();
        // 결과 그림을 먼저 씀: 못 그리거나 못 바꾸면(다른 프로그램이 쥠) 식자 전 원고·식자 정보에 손대기 전에 던짐 (기록만 새것이 되지 않게)
        // 손질·지운 조각은 식자 앞에, 생성 그림은 대사 뒤에 얹음 (base 파일은 손질·효과음 없이 씀) — 풍선은 효과음 없는 그림으로 잼
        using (var draw = baseImg.Type() == MatType.CV_8UC3 ? LetterLayers.Compose(baseImg, retouch, overlay) : null)
            TextRenderer.RenderBlocks(baseImg, Path.GetFileName(work), file, srcW, srcH, blocks, outPath, settings, commonSize, draw, overlay is { } top ? top.ApplyLayers : null);
        if (!baseImg.Empty() && srcW > 0 && srcH > 0)
        {
            var basePath = LetterSidecar.BasePathFor(outPath);
            if (workIsOurPng) ImgIo.CopyAtomic(work, basePath);
            else ImgIo.Write(basePath, plain!);
            new LetterSidecar(file, srcW, srcH, basePath, [.. blocks], SrcLen: MaskSidecar.LengthOf(file), CommonSize: commonSize, Target: settings.TranslateTarget, Edition: edition).Save(outPath);
            LetterSidecar.DropAside(outPath);   // 새 식자 정보가 생겨 번역 없이 돌릴 때 치워 둔 옛 것은 이제 안 씀
            if (shown > 0) RetouchSidecar.TakeKept(outPath, file, given, srcW, srcH);
        }
        return shown;
    }

    /// <summary>ONNX 세션을 닫고 이 러너의 ComfyUI 사용을 놓음</summary>
    /// <remarks>결과 창 러너는 수동 작업 ([채색부터 다시]·Comfy 복원)마다 안 놓고 창이 닫힐 때 놓음 (작업마다 놓으면 KeepComfyWarm=false에서 매번 서버를 다시 띄우느라 느림)</remarks>
    public void Dispose()
    {
        _server.Release();
        _onnx.Dispose();
    }
}
