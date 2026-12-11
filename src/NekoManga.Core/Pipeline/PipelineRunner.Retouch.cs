using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

// 손질 탭의 채우기, LaMa는 이 러너의 내장 AI 환경으로 돎
public partial class PipelineRunner
{
    /// <summary>LaMa 모델이 있는지</summary>
    public bool CanLamaFill => new LamaInpainter(_onnx, unfusedOnGpu: true).IsReady;

    /// <summary>고른 자리를 백그라운드에서 메움</summary>
    /// <param name="img">쪽 그림 (BGR, 직접 고침, 끝날 때까지 건드리면 안 됨)</param>
    /// <param name="hole">고른 자리 (8U, img와 같은 크기)</param>
    /// <returns>방식별 메운 픽셀 수·못 메운 픽셀 수</returns>
    public Task<FillOutcome> RetouchFillAsync(Mat img, Mat hole, FillMethod method, CancellationToken ct) =>
        Task.Run(() =>
        {
            // GPU에선 그래프 융합을 끔 (융합하면 GPU가 멈춤)
            var lama = new LamaInpainter(_onnx, unfusedOnGpu: true);
            return RegionFill.Fill(img, hole, method, lama.IsReady ? lama.Inpaint : null, ct);
        }, ct);
}
