using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

// 결과 창 손질 탭의 채우기 — 고른 자리를 둘레에 맞춰 메움 (RegionFill). LaMa는 이 러너의 내장 AI 환경으로 돎
public partial class PipelineRunner
{
    /// <summary>채우기에 LaMa를 쓸 수 있는지 (모델 파일이 있는지)</summary>
    public bool CanLamaFill => new LamaInpainter(_onnx, unfusedOnGpu: true).IsReady;

    /// <summary>그림의 고른 자리를 메움 (백그라운드에서 돎)</summary>
    /// <param name="img">쪽 그림 (BGR, 직접 고침). 끝날 때까지 호출자가 안 건드려야 함</param>
    /// <param name="hole">고른 자리 (8U, img와 같은 크기)</param>
    /// <returns>방식별로 메운 픽셀 수와 못 메운 픽셀 수 (LaMa 모델이 없으면 LaMa로 갈 자리는 못 메움)</returns>
    public Task<FillOutcome> RetouchFillAsync(Mat img, Mat hole, FillMethod method, CancellationToken ct) =>
        Task.Run(() =>
        {
            // 글자 지우기와 같은 LaMa (GPU는 그래프 융합을 끔)
            var lama = new LamaInpainter(_onnx, unfusedOnGpu: true);
            return RegionFill.Fill(img, hole, method, lama.IsReady ? lama.Inpaint : null, ct);
        }, ct);
}
