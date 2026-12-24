namespace NekoManga.Core.Runtime;

/// <summary>구성요소를 받아 설치하는 형식</summary>
public enum ComponentKind
{
    /// <summary>7z 아카이브 (내려받아 RuntimeRoot에 풂, 7zr.exe 사용)</summary>
    Archive7z,
    /// <summary>zip 아카이브 (지정 폴더에 풂)</summary>
    ArchiveZip,
    /// <summary>단일 파일 (지정 경로로 내려받음)</summary>
    File,
}

/// <summary>설치할 구성요소 하나 (받는 곳·설치 위치·존재 확인 경로)</summary>
public record Component(
    string Id,
    string DisplayName,
    ComponentKind Kind,
    string Url,
    /// <summary>RuntimeRoot 기준 상대 목적지 (압축은 풀 폴더, 파일은 파일 경로)</summary>
    string Target,
    /// <summary>설치 여부를 판정하는 존재 확인 경로 (RuntimeRoot 기준 상대)</summary>
    string Probe,
    long ApproxBytes,
    /// <summary>zip 최상위 폴더 한 겹을 벗겨서 풂 (GitHub 소스 zip용)</summary>
    bool StripRootFolder = false,
    /// <summary>civitai처럼 Authorization 토큰이 필요할 수 있는 다운로드인지</summary>
    bool UseCivitaiKey = false,
    /// <summary>ComfyUI 전용 구성요소 (채색·재생성·커스텀). 내장 기능에는 불필요</summary>
    bool ForComfy = false,
    /// <summary>이 구성요소가 대체한 옛 파일 (RuntimeRoot 기준 상대). 설치 뒤 지움. 예: Carve lama_fp32.onnx</summary>
    string[]? Obsolete = null,
    /// <summary>단일 파일의 SHA-256(16진). 있으면 받은 뒤 확인하고 다르면 설치 안 함</summary>
    string? Sha256 = null,
    /// <summary>커스텀 노드의 requirements.txt (RuntimeRoot 기준 상대). 있으면 푼 뒤 ComfyUI의 내장 파이썬에 pip로 설치함</summary>
    string? Requirements = null,
    /// <summary>이 구성요소에 필요한 파이썬 패키지. Requirements처럼 ComfyUI의 내장 파이썬에 설치함</summary>
    string[]? PipPackages = null,
    /// <summary>채색에만 쓰는 구성요소(태거·문자열 노드·IPAdapter) — 준비 창에서 채색을 빼면 받지 않는다(AppSettings.InstallColor).
    /// 재생성 검열 제거가 쓰는 것(ComfyUI·체크포인트·ControlNet·LayerStyle·전처리기 노드)은 여기 넣지 않는다 — 그것은 늘 받는다.</summary>
    bool ColorOnly = false,
    /// <summary>OCR 엔진 모델이면 그 엔진 이름 (쓸 때만 받음), 아니면 null</summary>
    string? Ocr = null,
    /// <summary>효과음 Carrot 방식(AppSettings.SfxFlowInUse)·번역본 가져오기에서만 쓰는 구성요소 — 그 작업의 준비가 묻지 않고 받음 (앱 시작의 준비 창은 안 띄움)</summary>
    bool SfxOnly = false
)
{
    /// <summary>파이썬 패키지 설치가 딸린 구성요소인지</summary>
    public bool HasDeps => Requirements != null || PipPackages != null;
}

/// <summary>준비 창에서 한 번에 고르는 기능 묶음</summary>
public enum InstallFeature
{
    /// <summary>번역·식자</summary>
    Translate,
    /// <summary>검열 제거 (기본 복원)</summary>
    DecensorBasic,
    /// <summary>검열 제거 (ComfyUI 재생성)</summary>
    DecensorRegen,
    /// <summary>자동 채색</summary>
    Color,
    /// <summary>효과음 Carrot 방식</summary>
    SfxCarrot,
    /// <summary>검열 감지 자가 학습</summary>
    SelfTrain,
}

/// <summary>필요한 구성요소 목록 (실제 설치에 쓰는 URL)</summary>
public static class ComponentCatalog
{
    public const string ComfyDirName = "ComfyUI_windows_portable";

    // ── 내장 엔진 모델 (번역·검열 감지·기본 검열제거 — 필수, 총 ~0.8GB: 글자 읽기를 기본(manga-ocr-nar-small)으로 받을 때. Hayai OCR이면 ~1.0GB) ──
    public static readonly Component ModelCtd = new(
        "model-ctd", Loc.Key("텍스트 감지 모델 (comictextdetector)"), ComponentKind.File,
        "https://huggingface.co/dreMaz/mit_models/resolve/main/comictextdetector.pt.onnx",
        "models/ctd.onnx", "models/ctd.onnx", 94_670_000);

    /// <summary>마스크 영역을 메우는 배경 복원 모델 (만화·애니로 학습한 big-lama를 ONNX로 옮긴 것, fp32 211MB)</summary>
    /// <remarks>
    /// 원본은 dreMaz/AnimeMangaInpainting lama_large_512px.ckpt (MIT, 만화·애니 30만 장 미세조정)
    /// 변환 스크립트는 D:\NekoManga-train\lama_manga\lama_port.py
    /// 211MB라 git(100MiB 제한)에 못 넣어 고정 태그 models의 사전 릴리스 자산으로 올림 (latest 릴리스와 무관하게 주소 고정).
    /// 이 자산을 올리기 전에는 아래 URL이 404라 새 설치·업그레이드의 엔진 설치가 통째로 실패함 → 커밋/태그 전에 한 번 올릴 것
    /// (GitHub CLI 필요: `winget install GitHub.cli` 후 `gh auth login`, 또는 웹 Releases UI에서 수동 업로드):
    /// `gh release create models -R TTOGEARII/NekoManga --prerelease --target 44c4380424aaebd6b28ee695c395fff9c621d8ff --title "모델 자산"
    ///   --notes "앱이 내려받는 대용량 모델 (lama_manga.onnx)" "D:\NekoManga-train\lama_manga\lama_manga.onnx"`
    /// --target은 가장 오래된 커밋(v0.1.0): latest는 릴리스 created_at 기준이라 사전 릴리스 표시가 풀려도 latest가 안 되게 함.
    /// 확인: `curl -sI https://github.com/TTOGEARII/NekoManga/releases/download/models/lama_manga.onnx` 가 302(objects.githubusercontent.com)면 OK.
    /// 옛 Carve lama_fp32.onnx(208MB)는 설치 후 Obsolete로 지움.
    /// </remarks>
    public static readonly Component ModelLama = new(
        "model-lama", Loc.Key("배경 복원 모델 (LaMa 만화판)"), ComponentKind.File,
        "https://github.com/TTOGEARII/NekoManga/releases/download/models/lama_manga.onnx",
        "models/lama_manga.onnx", "models/lama_manga.onnx", 210_935_000,
        Obsolete: new[] { "models/lama_fp32.onnx" });

    // ── 글자 읽기: manga-ocr-nar-small (기본, 사용자 결정. muscgab/manga-ocr-nar-small) ──
    // 가중치 라이선스는 CC BY-NC-SA 4.0 (비영리·같은 조건), 코드는 Apache-2.0. 비영리 개인 프로젝트라 우리 releases에 올림 (사용자 결정)
    // 원 저장소(판 81ff4f3)의 onnx/mangaocr_nar_small_fp32.onnx·nar_vocabulary_6817.json을
    // 바꾸지 않고 이름만 바꿔 models 사전 릴리스에 올림 (.claude/tools/gh_release_nar_ocr.py, 사용자가 돌림)
    // 라이선스 전문 ocr_nar_LICENSE_MODEL.txt·고지 ocr_nar_NOTICE.md도 같이 올리고 릴리스 설명에 출처·라이선스를 적음
    // 아래 해시는 원 저장소의 SHA256SUMS와 같음. 설정 창·README에 라이선스를 적어 뒀고, 상업적으로 쓰는 사람은 다른 엔진을 고름

    public static readonly Component ModelNarOcr = new(
        "model-nar-ocr", Loc.Key("글자 인식 모델 (manga-ocr-nar-small)"), ComponentKind.File,
        ModelAssets + "/ocr_nar.onnx",
        "models/ocr_nar.onnx", "models/ocr_nar.onnx", 213_095_336,
        Sha256: "5ee628dfd40c59c522022d87c31f8f903104198877b9ba4cf795603dc540dcf5", Ocr: "NarSmall");

    public static readonly Component ModelNarVocab = new(
        "model-nar-vocab", Loc.Key("글자 인식 사전 (manga-ocr-nar-small)"), ComponentKind.File,
        ModelAssets + "/ocr_nar_vocab.json",
        "models/ocr_nar_vocab.json", "models/ocr_nar_vocab.json", 48_538,
        Sha256: "9f1059427b54216c869dbf1244157f86bef74b1a0061c46a6001402c6f0c1dbf", Ocr: "NarSmall");

    // ── 글자 읽기: Hayai OCR v2.7 Supernova (설정에서 고르면 받음) ──
    // 원 모델 JustANormalTinkerer/hayai-ocr-v2.7-supernova는 Apache-2.0, 받는 것은 같은 작성자의 ONNX 변환본
    // fp16 파일: 이 엔진은 CPU에서만 돌고, CPU에선 fp32와 읽은 글·속도가 같아서 크기가 절반인 쪽을 씀
    // int8은 묶음에 따라 글이 달라진 조각이 있어(양자화 연산이 CPU 종류를 탐) 안 씀
    // 저장소의 main이 바뀌어도 같은 파일을 받게 판(커밋)을 박아 둠
    private const string HayaiRepo = "https://huggingface.co/JustANormalTinkerer/hayai-ocr-v2.7-supernova-onnx/resolve/bc1e39f962b6c500a4855bd8eb4e02f11483bedb";

    public static readonly Component ModelHayaiPrefill = new(
        "model-hayai-prefill", Loc.Key("글자 인식 모델 1/2 (Hayai OCR)"), ComponentKind.File,
        HayaiRepo + "/hayai_prefill_fp16.onnx",
        "models/hayai_prefill.onnx", "models/hayai_prefill.onnx", 303_632_441,
        Sha256: "ae5336c2a02d4d3642ae5627c8baa887eeb6df90d41d0001e7cc85bbf574ca54", Ocr: "Hayai");

    public static readonly Component ModelHayaiDecode = new(
        "model-hayai-decode", Loc.Key("글자 인식 모델 2/2 (Hayai OCR)"), ComponentKind.File,
        HayaiRepo + "/hayai_decode_fp16.onnx",
        "models/hayai_decode.onnx", "models/hayai_decode.onnx", 124_728_101,
        Sha256: "3db27feda91ff581682e7ee2b8244c1d810c818c6d8f8f142e7ac7b519919662", Ocr: "Hayai");

    public static readonly Component ModelHayaiPos = new(
        "model-hayai-pos", Loc.Key("글자 인식 위치 표 (Hayai OCR)"), ComponentKind.File,
        HayaiRepo + "/pos_embedding.npy",
        "models/hayai_pos.npy", "models/hayai_pos.npy", 786_560,
        Sha256: "39f018f1ad06c8183d0eaa1531186b7241706678304f1bf50814604211ac1039", Ocr: "Hayai");

    public static readonly Component ModelHayaiTokenizer = new(
        "model-hayai-tokenizer", Loc.Key("글자 인식 사전 (Hayai OCR)"), ComponentKind.File,
        HayaiRepo + "/tokenizer.json",
        "models/hayai_tokenizer.json", "models/hayai_tokenizer.json", 1_247_253,
        Sha256: "f8a0a909c628a684fe463094614e236a8b1d3609e7770f77e7beafaf1056bf13", Ocr: "Hayai");

    // ── 글자 읽기: PP-OCRv6_manga (중국어 원고일 때 받음, Apache-2.0) ──
    // fp16은 입력까지 반정밀이라 fp32를 씀. 같은 파일을 받게 커밋을 박아 둠
    private const string PpOcrRepo = "https://huggingface.co/Kellenok/PP-OCRv6_manga/resolve/d65838996a00ef6b1c73ca3a700d7a8c5fbbef8a";

    public static readonly Component ModelPpOcrDet = new(
        "model-ppocr-det", Loc.Key("글줄 감지 모델 (중국어 원고)"), ComponentKind.File,
        PpOcrRepo + "/det/manga_det.onnx",
        "models/ppocr_det.onnx", "models/ppocr_det.onnx", 1_816_958,
        Sha256: "97c434ae8deaad83513fb132b605d5085a3af8ffac2cb15e2aa096815c206172", Ocr: "PpOcr");

    public static readonly Component ModelPpOcrRec = new(
        "model-ppocr-rec", Loc.Key("글줄 인식 모델 (중국어 원고)"), ComponentKind.File,
        PpOcrRepo + "/rec/manga_rec.onnx",
        "models/ppocr_rec.onnx", "models/ppocr_rec.onnx", 21_334_702,
        Sha256: "5288bd221a9a047c6b7d1ff56bb98de8c875fb613df98ebe8754946448bda540", Ocr: "PpOcr");

    public static readonly Component ModelPpOcrDict = new(
        "model-ppocr-dict", Loc.Key("글줄 인식 사전 (중국어 원고)"), ComponentKind.File,
        PpOcrRepo + "/ppocrv6_dict.txt",
        "models/ppocr_dict.txt", "models/ppocr_dict.txt", 76_327,
        Sha256: "4f0f8971ecb95e3a4d278985d6eaac154413e81fda0b4c941db17389580e9e9b", Ocr: "PpOcr");

    /// <summary>NekoManga 맞춤 검열 검출 모델 — 이 앱 전용으로 직접 학습했다 (릴리스 자산).
    /// 무검열 원고에 검열을 합성 + 검열/무검열 쌍 diff 실라벨로 학습해, 흰 막대·흰 박스·
    /// 단색 밀기·검은 막대·모자이크를 한 번에 찾는다 (CensorNet 주석 참조).</summary>
    public static readonly Component ModelCensor = new(
        "model-censor", Loc.Key("검열 감지 AI 모델 (NekoManga 전용)"), ComponentKind.File,
        "https://github.com/TTOGEARII/NekoManga/releases/latest/download/censor_seg.onnx",
        "models/censor_seg.onnx", "models/censor_seg.onnx", 14_060_000);

    // ── Aletheia Lens (https://github.com/Cec1c/Aletheia-Lens, GPL-3.0) — 2026-11-09부터 검열 감지·기본 복원의 주력 엔진 ──
    // 모델은 그 프로젝트가 배포하는 파일 그대로다(이름만 aletheia_*로 바꿨다 — SHA-256이 원본과 같다).
    //   감지: hent-AI Mask R-CNN을 ONNX로 내보낸 weights.onnx — 원본은 그 저장소의 모델 전용 릴리스 `models-v1` 자산
    //         (SHA-256 94E49F37…EFC87B, 그 저장소 .github/model-assets.sha256 기록값과 일치 확인).
    //   복원: DeepCreamPy bar/mosaic ONNX — 원본은 그 저장소 커밋 94871aa의 models/deepcreampy/.
    // **받는 곳은 우리 `models` 사전 릴리스다 (2026-11-09 사용자 결정).** 처음에는 그 저장소에서 직접 받았는데, 그쪽이 간헐적으로 504를 내서
    // 새 설치가 막힐 수 있었다. 세 파일을 `D:\NekoManga-train\lama_manga\gh_release_aletheia.py`로 올렸다(해시 확인 → 업로드 → 주소 확인).
    // 모델을 바꾸면 같은 스크립트로 다시 올리고 아래 Sha256을 고칠 것. 릴리스 설명에 출처와 라이선스(GPL-3.0)를 적어 두었다.
    private const string ModelAssets = "https://github.com/TTOGEARII/NekoManga/releases/download/models";

    public static readonly Component ModelAletheiaDetector = new(
        "model-aletheia-mrcnn", Loc.Key("검열 감지 모델 (Aletheia Lens · Mask R-CNN)"), ComponentKind.File,
        ModelAssets + "/aletheia_mrcnn.onnx",
        "models/aletheia_mrcnn.onnx", "models/aletheia_mrcnn.onnx", 254_400_000,
        Sha256: "94E49F37B2454C1964385673E80C2F6664AD5D5153F4D2C9DB85661AC5EFC87B");

    public static readonly Component ModelAletheiaBar = new(
        "model-aletheia-bar", Loc.Key("검열 복원 모델 1/2 — 막대 (Aletheia Lens · DeepCreamPy)"), ComponentKind.File,
        ModelAssets + "/aletheia_bar.onnx",
        "models/aletheia_bar.onnx", "models/aletheia_bar.onnx", 14_647_000,
        Sha256: "BA32B5ABE0303CD452C466516C2F88F3CBF0337B34867470DBDF4FFA6EC55B2A");

    public static readonly Component ModelAletheiaMosaic = new(
        "model-aletheia-mosaic", Loc.Key("검열 복원 모델 2/2 — 모자이크 (Aletheia Lens · DeepCreamPy)"), ComponentKind.File,
        ModelAssets + "/aletheia_mosaic.onnx",
        "models/aletheia_mosaic.onnx", "models/aletheia_mosaic.onnx", 14_647_000,
        Sha256: "339503F625AD0AEA902B5ACD4ADC491741E53235E47B6C4DDD77AA3CC1D351F2");

    // ── 효과음 자리 찾기: Koharu Layout HighRes (Carrot 방식·번역본 가져오기 작업의 준비가 묻지 않고 받음) ──
    // 원 모델 Apache-2.0(NOTICE), 학습 그림은 Manga109 약관을 따름. 우리 릴리스에 다시 올리지 않고 HF 변환본을 바로 받음 (사용자 결정, Carrot과 같은 고정 판)
    public static readonly Component ModelKoharuLayout = new(
        "model-koharu-layout", Loc.Key("효과음 자리 찾기 모델 (Koharu Layout)"), ComponentKind.File,
        "https://huggingface.co/erdeneetemp/koharu-layout-highres-onnx/resolve/a5818861f184f496c2e45063c9542ffb7abccd37/model.onnx",
        "models/" + Engine.KoharuLayout.ModelFile, "models/" + Engine.KoharuLayout.ModelFile, 174_648_069,
        Sha256: "b2f8807dfd00adc82233f4456e79a32fdc32d658ddb2a7a0182c523c638e52ea", SfxOnly: true);

    // ── Codex 실행 파일 (효과음 Carrot 방식 — 계정 카드·작업이 CodexCli로 받음, 준비 창·구성요소 목록엔 안 넣음) ──
    public static readonly Component CodexPackage = new(
        "codex-cli", Loc.Key("Codex 실행 파일 (OpenAI Codex 0.172.0)"), ComponentKind.File,
        Codex.CodexCli.Url, "codex/download/codex-" + Codex.CodexCli.PackageVersion + ".tgz", "codex/download/codex-" + Codex.CodexCli.PackageVersion + ".tgz",
        Codex.CodexCli.Bytes, Sha256: Codex.CodexCli.Sha256);

    /// <summary>검열 감지 모델의 PyTorch 가중치 — 자가 학습(SelfTrainer)의 시작점. ComfyUI의 python_embeded로만 학습하므로 ComfyUI 묶음에 넣는다 (7MB).
    /// 학습 스크립트(assets/training/selftrain.py)가 쓰는 ultralytics와 ONNX 내보내기에 드는 onnx·onnxslim도 같이 깐다 — 포터블에는 들어 있지 않다
    /// (2026-11-18 새 PC 설치 시험: 받은 포터블 cu130에 ultralytics 없음. 예전 설명의 "ultralytics 내장"은 이 PC의 옛 ComfyUI에 손으로 깔려 있던 것).</summary>
    public static readonly Component ModelCensorPt = new(
        "model-censor-pt", Loc.Key("검열 감지 AI 학습용 가중치 (자가 학습)"), ComponentKind.File,
        "https://github.com/TTOGEARII/NekoManga/releases/latest/download/censor_seg.pt",
        "models/censor_seg.pt", "models/censor_seg.pt", 7_120_000, ForComfy: true,
        PipPackages: ["ultralytics", "onnx", "onnxslim"]);

    /// <summary>부위 감지 모델 — deepghs/anime_censor_detection v1.0_s(MIT, YOLOv8s detect, 만화·일러스트 학습, 클래스 nipple_f·penis·pussy).
    /// 재생성·커스텀 ComfyUI 검열 제거가 검열 조각이 덮은 부위 전체를 다시 그리게 하는 데 쓴다(RegenRegion, 2026-11-12 사용자 요청). 선택 구성요소 —
    /// 없으면 조각을 배율로만 넓힌다. ModelCtd처럼 Hugging Face에서 직접 받는다(파일 44.6MB, 그쪽 LFS 주소가 안정적). SHA-256은 2026-11-11에 받아 잰 값.
    /// 라벨 원고 144쪽 평가: 임계 0.12에서 검은 막대 94%·모자이크 79%·흰선 36%의 조각이 부위 상자로 덮였다(scratchpad censor_model/eval_detector.py).</summary>
    public static readonly Component ModelBodyParts = new(
        "model-bodyparts", Loc.Key("부위 감지 모델 (anime_censor_detection, MIT) — 재생성·커스텀용"), ComponentKind.File,
        "https://huggingface.co/deepghs/anime_censor_detection/resolve/main/censor_detect_v1.0_s/model.onnx",
        "models/bodyparts.onnx", "models/bodyparts.onnx", 44_586_353, ForComfy: true,
        Sha256: "2c2524824d7d320c5619a0a73702a2e2186f619067c823d211e94f7cfe489cba");

    /// <summary>질내사정 판단 모델 — SmilingWolf/wd-v1-4-moat-tagger-v2(Apache-2.0, WD 태거). 재생성이 검열 조각 둘레에 질내사정의 흔적이 있는지 가리는 데 쓴다
    /// (Engine.CumDetector, 2026-11-16 사용자 요청). 선택 구성요소 — 없으면 자동 판단 없이 결과 창에서 직접 고른 조각에만 사정 태그를 넣는다.
    /// 연결된 ComfyUI의 WD14 노드가 같은 파일을 받아 뒀으면 그것을 쓴다(다시 받지 않는다). SHA-256은 2026-11-16에 Hugging Face의 X-Linked-ETag와 이 PC의 파일을 견준 값.</summary>
    public static readonly Component ModelWdTagger = new(
        "model-wdtagger", Loc.Key("질내사정 판단 모델 (WD 태거 moat v2, Apache-2.0) — 재생성용"), ComponentKind.File,
        "https://huggingface.co/SmilingWolf/wd-v1-4-moat-tagger-v2/resolve/main/model.onnx",
        "models/wdtagger.onnx", "models/wdtagger.onnx", 326_197_340, ForComfy: true,
        Sha256: "b8cef913be4c9e8d93f9f903e74271416502ce0b4b04df0ff1e2f00df488aa03");

    // ── ComfyUI (채색·재생성·커스텀 검열제거 전용 — 선택 설치) ──
    public static readonly Component SevenZip = new(
        "7zr", Loc.Key("7-Zip 압축해제기"), ComponentKind.File,
        "https://www.7-zip.org/a/7zr.exe",
        "tools/7zr.exe", "tools/7zr.exe", 600_000, ForComfy: true);

    public static readonly Component ComfyPortable = new(
        "comfyui", Loc.Key("ComfyUI (포터블, 내장 Python 포함)"), ComponentKind.Archive7z,
        "https://github.com/comfyanonymous/ComfyUI/releases/latest/download/ComfyUI_windows_portable_nvidia.7z",
        ".", $"{ComfyDirName}/ComfyUI/main.py", 1_800_000_000, ForComfy: true);

    /// <summary>그래픽카드 종류에 맞는 ComfyUI 포터블 주소를 돌려줌</summary>
    /// <param name="vendor">"nvidia" | "nvidia-old" | "amd"</param>
    /// <remarks>
    /// nvidia = CUDA 13 (RTX 20 이상, 드라이버 580+), nvidia-old = CUDA 12.6 (GTX 10 이하), amd = ROCm (Radeon RDNA2+, Windows 11)
    /// amd는 압축이 ComfyUI_windows_portable_amd로 풀려서 설치기가 ComfyUI_windows_portable로 이름을 맞춤
    /// 셋 다 안의 ComfyUI·python_embeded 구조는 같아 노드·모델 경로와 실행 명령은 공통
    /// </remarks>
    public static string ComfyPortableUrl(string vendor) => vendor switch
    {
        "amd" => "https://github.com/comfyanonymous/ComfyUI/releases/latest/download/ComfyUI_windows_portable_amd.7z",
        "nvidia-old" => "https://github.com/comfyanonymous/ComfyUI/releases/latest/download/ComfyUI_windows_portable_nvidia_cu126.7z",
        _ => ComfyPortable.Url,
    };
    public const string ComfyAmdDirName = "ComfyUI_windows_portable_amd";

    public static readonly Component NodeWd14 = new(
        "node-wd14", Loc.Key("WD14 Tagger 노드 (자동 태그)"), ComponentKind.ArchiveZip,
        "https://github.com/pythongosssss/ComfyUI-WD14-Tagger/archive/refs/heads/main.zip",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger/wd14tagger.py", 1_000_000,
        StripRootFolder: true, ForComfy: true,
        Requirements: $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger/requirements.txt", ColorOnly: true);

    /// <summary>채색·표지 색 추출의 자동 태그 모델 (SmilingWolf/wd-eva02-large-tagger-v3, Apache-2.0)</summary>
    /// <remarks>
    /// 설정 ColorTaggerModel의 기본값. WD14 노드가 처음 쓸 때 제 폴더 models에 받는 파일 그대로임
    /// (model.onnx → &lt;이름&gt;.onnx, selected_tags.csv → &lt;이름&gt;.csv)
    /// 노드에 맡기면 첫 채색이 진행률 없이 1.2GB를 받느라 멈춘 듯 보이고 느린 회선에선 작업 제한 시간(표지 색 추출 5분)이 먼저 지남
    /// 그래서 설치 때 받아 둠. SHA-256은 Hugging Face의 X-Linked-ETag와 견준 값이고, 사전(csv)은 그쪽이 고칠 수 있어 해시를 안 검
    /// </remarks>
    public static readonly Component ModelColorTagger = new(
        "model-colortagger", Loc.Key("자동 태그 모델 (WD eva02 large v3, 1.2GB)"), ComponentKind.File,
        "https://huggingface.co/SmilingWolf/wd-eva02-large-tagger-v3/resolve/main/model.onnx",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger/models/wd-eva02-large-tagger-v3.onnx",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger/models/wd-eva02-large-tagger-v3.onnx",
        1_260_435_999, ForComfy: true,
        Sha256: "9e768793060c7939b277ccb382783e8670e8a042d29d77aa736be0c8cc898bfc", ColorOnly: true);

    public static readonly Component ModelColorTaggerTags = new(
        "model-colortagger-tags", Loc.Key("자동 태그 사전"), ComponentKind.File,
        "https://huggingface.co/SmilingWolf/wd-eva02-large-tagger-v3/resolve/main/selected_tags.csv",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger/models/wd-eva02-large-tagger-v3.csv",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-WD14-Tagger/models/wd-eva02-large-tagger-v3.csv",
        308_468, ForComfy: true, ColorOnly: true);

    public static readonly Component NodeCustomScripts = new(
        "node-pysssss", Loc.Key("Custom-Scripts 노드 (문자열 결합)"), ComponentKind.ArchiveZip,
        "https://github.com/pythongosssss/ComfyUI-Custom-Scripts/archive/refs/heads/main.zip",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-Custom-Scripts",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI-Custom-Scripts/pysssss.py", 2_000_000,
        StripRootFolder: true, ForComfy: true, ColorOnly: true);

    public static readonly Component NodeLayerStyle = new(
        "node-layerstyle", Loc.Key("LayerStyle 노드 (이미지 합성)"), ComponentKind.ArchiveZip,
        "https://github.com/chflame163/ComfyUI_LayerStyle/archive/refs/heads/main.zip",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI_LayerStyle",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI_LayerStyle/__init__.py", 40_000_000,
        StripRootFolder: true, ForComfy: true,
        Requirements: $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI_LayerStyle/requirements.txt");

    public static readonly Component NodeControlnetAux = new(
        "node-cnaux", Loc.Key("ControlNet 전처리기 노드 (LineArt·XDoG)"), ComponentKind.ArchiveZip,
        "https://github.com/Fannovel16/comfyui_controlnet_aux/archive/refs/heads/main.zip",
        $"{ComfyDirName}/ComfyUI/custom_nodes/comfyui_controlnet_aux",
        $"{ComfyDirName}/ComfyUI/custom_nodes/comfyui_controlnet_aux/__init__.py", 2_000_000,
        StripRootFolder: true, ForComfy: true,
        Requirements: $"{ComfyDirName}/ComfyUI/custom_nodes/comfyui_controlnet_aux/requirements.txt");

    public static readonly Component ModelCheckpoint = new(
        "model-wai", Loc.Key("채색 체크포인트 WAI-illustrious v17 (6.5GB)"), ComponentKind.File,
        "https://civitai.com/api/download/models/2883731?fileId=2763986",
        $"{ComfyDirName}/ComfyUI/models/checkpoints/waiIllustriousSDXL_v170.safetensors",
        $"{ComfyDirName}/ComfyUI/models/checkpoints/waiIllustriousSDXL_v170.safetensors",
        6_938_040_682, UseCivitaiKey: true, ForComfy: true,
        // 키 없이 받은 파일을 잰 값. 6.5GB를 남의 서버에서 받으니 깨졌거나 다른 것이 그 이름으로 저장되지 않게 확인함
        Sha256: "f116b0c78ff441467b0cdc8f1936e1ed18ea31e9997c7b132b1b8db533f0bd04");

    public static readonly Component ModelControlnet = new(
        "model-cn-union", "ControlNet union promax (2.4GB)", ComponentKind.File,
        "https://huggingface.co/xinsir/controlnet-union-sdxl-1.0/resolve/main/diffusion_pytorch_model_promax.safetensors",
        $"{ComfyDirName}/ComfyUI/models/controlnet/controlnet-union-sdxl-promax.safetensors",
        $"{ComfyDirName}/ComfyUI/models/controlnet/controlnet-union-sdxl-promax.safetensors",
        2_510_000_000, ForComfy: true);

    // ── 표지 정밀 매칭 (IPAdapter, 선택이지만 기본 설치) ──
    public static readonly Component NodeIpAdapter = new(
        "node-ipadapter", Loc.Key("IPAdapter 노드 (표지 색 매칭)"), ComponentKind.ArchiveZip,
        "https://github.com/cubiq/ComfyUI_IPAdapter_plus/archive/refs/heads/main.zip",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI_IPAdapter_plus",
        $"{ComfyDirName}/ComfyUI/custom_nodes/ComfyUI_IPAdapter_plus/IPAdapterPlus.py", 400_000,
        StripRootFolder: true, ForComfy: true, ColorOnly: true);

    public static readonly Component ModelIpAdapter = new(
        "model-ipadapter", Loc.Key("IPAdapter SDXL 모델 (0.85GB)"), ComponentKind.File,
        "https://huggingface.co/h94/IP-Adapter/resolve/main/sdxl_models/ip-adapter-plus_sdxl_vit-h.safetensors",
        $"{ComfyDirName}/ComfyUI/models/ipadapter/ip-adapter-plus_sdxl_vit-h.safetensors",
        $"{ComfyDirName}/ComfyUI/models/ipadapter/ip-adapter-plus_sdxl_vit-h.safetensors",
        847_517_000, ForComfy: true, ColorOnly: true);

    public static readonly Component ModelClipVision = new(
        "model-clipvision", Loc.Key("CLIP 비전 모델 ViT-H (2.5GB)"), ComponentKind.File,
        "https://huggingface.co/h94/IP-Adapter/resolve/main/models/image_encoder/model.safetensors",
        $"{ComfyDirName}/ComfyUI/models/clip_vision/CLIP-ViT-H-14-laion2B-s32B-b79K.safetensors",
        $"{ComfyDirName}/ComfyUI/models/clip_vision/CLIP-ViT-H-14-laion2B-s32B-b79K.safetensors",
        2_528_373_000, ForComfy: true, ColorOnly: true);

    /// <summary>설치 순서대로 (내장 엔진 모델 먼저, ComfyUI는 뒤에)</summary>
    public static IReadOnlyList<Component> All { get; } = new[]
    {
        ModelCtd, ModelLama, ModelNarOcr, ModelNarVocab, ModelHayaiPrefill, ModelHayaiDecode, ModelHayaiPos, ModelHayaiTokenizer,
        ModelPpOcrDet, ModelPpOcrRec, ModelPpOcrDict,
        ModelCensor,
        ModelAletheiaDetector, ModelAletheiaBar, ModelAletheiaMosaic, ModelKoharuLayout,
        SevenZip, ComfyPortable,
        NodeWd14, ModelColorTagger, ModelColorTaggerTags, NodeCustomScripts, NodeLayerStyle, NodeControlnetAux, NodeIpAdapter,
        ModelCheckpoint, ModelControlnet, ModelIpAdapter, ModelClipVision, ModelCensorPt, ModelBodyParts, ModelWdTagger,
    };

    public static IEnumerable<Component> EngineComponents => All.Where(c => !c.ForComfy);
    public static IEnumerable<Component> ComfyComponents => All.Where(c => c.ForComfy);

    /// <summary>기능 하나를 쓰는 데 받아야 하는 구성요소 (준비 창의 기능 단추)</summary>
    /// <param name="feature">기능</param>
    /// <param name="s">설정 — 글자 읽기 모델은 지금 쓰는 엔진 것 (중국어 원고면 중국어용, 원본 언어가 자동이면 둘 다)</param>
    /// <returns>설치 순서대로. 설치 여부·'채색도 설치' 같은 받기 설정은 안 봄</returns>
    public static IReadOnlyList<Component> ForFeature(InstallFeature feature, AppSettings s)
    {
        // 번역·식자: 글자 감지 + 쓰는 글자 읽기 엔진 + 글자 지움
        Component[] translate = [ModelCtd, ModelLama, .. All.Where(c => c.Ocr != null && s.UsesOcr(c.Ocr))];
        Component[] comfy = [SevenZip, ComfyPortable];
        Component[] need = feature switch
        {
            InstallFeature.Translate => translate,
            // 기본 복원: 감지 + 흰 막대 보완 + 막대·모자이크 복원 (준비가 LaMa도 봄)
            InstallFeature.DecensorBasic => [ModelLama, ModelCensor, ModelAletheiaDetector, ModelAletheiaBar, ModelAletheiaMosaic],
            // 재생성: 감지 + ComfyUI의 마스크·선화 노드와 SDXL 모델, 부위·사정 판단 모델(선택)
            InstallFeature.DecensorRegen => [ModelCensor, ModelAletheiaDetector, .. comfy, NodeLayerStyle, NodeControlnetAux,
                                             ModelCheckpoint, ModelControlnet, ModelBodyParts, ModelWdTagger],
            // 채색: 태거·문자열·합성·선화 노드와 SDXL 모델, 표지 색 매칭(IPAdapter)
            InstallFeature.Color => [.. comfy, NodeWd14, ModelColorTagger, ModelColorTaggerTags, NodeCustomScripts, NodeLayerStyle, NodeControlnetAux,
                                     NodeIpAdapter, ModelCheckpoint, ModelControlnet, ModelIpAdapter, ModelClipVision],
            InstallFeature.SfxCarrot => [.. translate, ModelKoharuLayout],
            // 자가 학습: ComfyUI의 파이썬 + 학습 시작 가중치 + 지금 감지 모델
            InstallFeature.SelfTrain => [ModelCensor, .. comfy, ModelCensorPt],
            _ => [],
        };
        return All.Where(need.Contains).ToList();
    }

    public static string FirstRunNote =>
        Loc.T("번역·기본 검열 제거 모델(0.8GB)과 재생성 엔진(ComfyUI, 약 12GB)을 받는다냥.\n· 채색까지 쓰려면 '채색도 설치'를 체크해 줘냥(약 5GB 더).");
}
