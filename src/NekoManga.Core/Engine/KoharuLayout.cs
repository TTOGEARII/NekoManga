// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/bubbleLayout/detector.ts·constants.ts를 옮김 (실행은 NekoManga OnnxEnv)
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>Koharu 한 쪽의 감지 결과</summary>
/// <param name="Width">쪽 폭</param>
/// <param name="Height">쪽 높이</param>
/// <param name="Detections">KoharuOutputs.Parse의 결과</param>
/// <param name="Gpu">실행이 GPU(DirectML)에서 끝났는지</param>
internal sealed record KoharuPage(int Width, int Height, List<KoharuDetection> Detections, bool Gpu);

/// <summary>Koharu Layout HighRes(RF-DETR Seg 2XL, 1920) — 쪽의 text·효과음·풍선·칸을 찾음</summary>
/// <remarks>GPU는 융합을 끈 세션(<see cref="Session"/>), 실행 오류면 Guard가 이 모델을 CPU로 내리고 그 쪽을 다시 돌림 (다음 작업은 새 OnnxEnv라 다시 GPU).
/// 모델 파일은 구성요소(ComponentCatalog.ModelKoharuLayout)가 고정 판으로 받음</remarks>
internal sealed class KoharuLayout(OnnxEnv env)
{
    /// <summary>모델 파일 이름 (RuntimeRoot\models)</summary>
    public const string ModelFile = "koharu-layout-highres.onnx";

    private static readonly string GpuName = OnnxEnv.Unfused(ModelFile);
    private static readonly string[] Outputs = ["dets", "labels", "masks"];

    /// <summary>쓸 세션 (이름, CPU 전용) — GPU 설정을 따르는 융합 끈 세션 (Carrot과 같음, 사용자 결정). NEKO_KOHARU_CPU=1이면 CPU만 (진단용)</summary>
    /// <remarks>DirectML이 예외 없이 틀린 값을 내는 GPU에서는 그 쪽 결과가 틀리고, 장치가 멈추면 Guard가 CPU로 내림</remarks>
    internal static (string Name, bool CpuOnly) Session => (GpuName, Environment.GetEnvironmentVariable("NEKO_KOHARU_CPU") == "1");   // loc:none

    /// <summary>모델 파일이 있는지</summary>
    public bool IsReady => env.ModelExists(ModelFile);

    /// <summary>쪽 하나를 감지함 — 원고 그림을 넘길 것 (글을 지운 그림이 아니라)</summary>
    /// <param name="bgr">쪽 그림 (8UC3 BGR)</param>
    /// <param name="ct">멈춤 (실행 중이어도 끊음)</param>
    /// <returns>쪽 크기와 감지 목록</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    internal KoharuPage Detect(Mat bgr, CancellationToken ct = default)
    {
        if (bgr.Empty() || bgr.Type() != MatType.CV_8UC3)
            throw new ArgumentException(Loc.T("Koharu 입력 그림 크기가 올바르지 않다냥."));
        ct.ThrowIfCancellationRequested();
        int width = bgr.Width, height = bgr.Height;
        float[] chw;
        using (var copy = bgr.IsContinuous() ? null : bgr.Clone())
        {
            var src = copy ?? bgr;
            unsafe
            {
                chw = KoharuPrep.ToRgbChw(new ReadOnlySpan<byte>((void*)src.DataPointer, width * height * 3), width, height, 3, KoharuPrep.InputSize);
            }
        }
        var input = new DenseTensor<float>(chw, [1, 3, KoharuPrep.InputSize, KoharuPrep.InputSize]);
        var (name, cpuOnly) = Session;
        var (detections, gpu) = FindOrRetry(() => Run(input, name, cpuOnly, width, height, ct), () => !cpuOnly && env.UsesGpu(name), () => env.Demote(name));
        return new KoharuPage(width, height, detections, gpu);
    }

    /// <summary>한 번 돌려 감지 목록을 풂</summary>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    private List<KoharuDetection> Run(DenseTensor<float> input, string name, bool cpuOnly, int width, int height, CancellationToken ct)
    {
        // 멈추면 33초 실행을 도중에 끊음
        using var run = new RunOptions();
        using var stop = ct.Register(() => run.Terminate = true);
        using var results = env.Guard(() => RunOrStop(() => env.Get(name, cpuOnly).Run([NamedOnnxValue.CreateFromTensor("input", input)], Outputs, run), ct),
            cpuOnly ? [] : [name]);
        ct.ThrowIfCancellationRequested();
        var dets = Dense(results, "dets");
        var labels = Dense(results, "labels");
        var masks = Dense(results, "masks");
        return KoharuOutputs.Parse(dets.Buffer.Span, labels.Buffer.Span, masks.Buffer.Span, null, width, height);
    }

    /// <summary>GPU 실행이 아무것도 못 찾으면 틀린 값으로 보고 이 모델을 CPU로 내려 한 번 더 돎</summary>
    /// <remarks>예외 없이 감지 0개를 내는 DirectML이 있음 — 그대로 두면 빈 기록이 굳어 그 쪽을 다시 안 찾음. CPU가 못 찾은 것은 빈 쪽</remarks>
    /// <param name="run">한 번 돌리기</param>
    /// <param name="onGpu">방금 돈 실행이 GPU였는지</param>
    /// <param name="demote">이 모델을 CPU로 내리기</param>
    /// <returns>감지 목록과 GPU에서 끝났는지</returns>
    internal static (List<KoharuDetection> Found, bool Gpu) FindOrRetry(Func<List<KoharuDetection>> run, Func<bool> onGpu, Action demote)
    {
        var found = run();
        bool gpu = onGpu();
        if (found.Count > 0 || !gpu) return (found, gpu);
        demote();
        return (run(), false);
    }

    /// <summary>쪽 하나의 효과음 후보 영역 (감지 → Carrot 영역 규칙)</summary>
    /// <param name="bgr">쪽 그림 (8UC3 BGR, 원고)</param>
    /// <param name="ct">멈춤</param>
    /// <returns>효과음 영역과 진단</returns>
    internal KoharuManifest FindEffects(Mat bgr, CancellationToken ct = default)
    {
        var page = Detect(bgr, ct);
        return KoharuRegions.Build(page.Width, page.Height, page.Detections);
    }

    /// <summary>실행 하나를 돌리고, 멈춰서 끊긴 실행의 오류는 취소로 바꿈</summary>
    /// <remarks>그대로 두면 Guard가 GPU 오류로 보고 모델을 CPU로 내린 뒤 다시 돌림</remarks>
    /// <returns>실행 결과</returns>
    /// <exception cref="OperationCanceledException">멈춘 뒤의 실행 오류</exception>
    internal static T RunOrStop<T>(Func<T> run, CancellationToken ct)
    {
        try { return run(); }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
    }

    /// <summary>이름으로 출력 텐서를 꺼냄 (조밀한 꼴로)</summary>
    /// <exception cref="InvalidDataException">그 출력이 없음</exception>
    private static DenseTensor<float> Dense(IEnumerable<DisposableNamedOnnxValue> results, string name)
    {
        var tensor = results.FirstOrDefault(v => v.Name == name)?.AsTensor<float>()
            ?? throw new InvalidDataException(Loc.F($"Koharu 출력이 올바르지 않다냥: {name}"));
        return tensor as DenseTensor<float> ?? tensor.ToDenseTensor();
    }
}
