using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace NekoManga.Core.Engine;

/// <summary>감지된 글자 블록 (원본 이미지 좌표)</summary>
/// <param name="HandLettered">대사에서 갈라낸 손글씨 효과음 획 (<see cref="BubbleSplitter.SplitOffGiants"/>), 글과 무관하게 효과음 취급</param>
public record DetectedBlock(int X1, int Y1, int X2, int Y2, float Confidence, bool LangJa, bool HandLettered = false);

/// <summary>글자 감지 결과 (블록들 + 원본 크기 글자 마스크)</summary>
public record DetectionResult(IReadOnlyList<DetectedBlock> Blocks, Mat TextMask);

/// <summary>comictextdetector ONNX로 글자 블록·마스크 감지 (BT의 CTD 이식, DBNet 생략)</summary>
public class TextDetector(OnnxEnv env)
{
    public const string ModelFile = "ctd.onnx";
    internal const int InputSize = 1024;
    private const float ConfThresh = 0.4f;
    private const float NmsThresh = 0.35f;
    private const float MaskThresh = 0.3f;

    public bool IsReady => env.ModelExists(ModelFile);

    /// <summary>GPU 결과가 CPU와 같다고 확인됐는지 (null이면 대조 전)</summary>
    private static bool? _gpuVerified;
    private static readonly object VerifyLock = new();

    /// <summary>GPU용 세션 이름. 그래프 융합을 끔 (융합하면 GPU가 멈춤, <see cref="OnnxEnv.Unfused"/>)</summary>
    private static readonly string GpuName = OnnxEnv.Unfused(ModelFile);

    /// <summary>쪽 그림에서 글자 블록·마스크를 찾음. GPU는 첫 장을 CPU와 대조해 맞을 때만 씀</summary>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <returns>글자 블록들과 원본 크기 마스크 (8UC1, 255=글자 획)</returns>
    public DetectionResult Detect(Mat img)
    {
        // NEKO_CTD_CPU=1이면 감지기만 CPU로 돌림 (GPU 멈춤 확인용)
        if (Environment.GetEnvironmentVariable("NEKO_CTD_CPU") == "1") return DetectOn(img, cpuOnly: true);   // loc:none
        // 대조가 끝났거나 GPU를 안 쓰면 바로 감지
        if (_gpuVerified == true || !env.UsesGpu(GpuName)) return DetectOn(img, cpuOnly: false);
        // GPU가 오류 없이 빈 결과를 낸 적 있어(Guard로 못 막음) 첫 장에서 CPU와 대조
        lock (VerifyLock)
        {
            // 잠금을 기다리는 사이 다른 쪽이 대조를 끝냈을 수 있음
            if (_gpuVerified == true || !env.UsesGpu(GpuName)) return DetectOn(img, cpuOnly: false);
            // 이 장은 CPU 결과를 쓰고 GPU 결과와 견줌
            var cpu = DetectOn(img, cpuOnly: true);
            bool same = false;
            try
            {
                var gpu = DetectOn(img, cpuOnly: false);
                using (gpu.TextMask) same = env.UsesGpu(GpuName) && SameResult(cpu, gpu);
            }
            catch { /* GPU 실패 → 아래에서 CPU로 내림 */ }
            _gpuVerified = same;
            if (same) env.Release(ModelFile, cpuOnly: true);   // 대조용 CPU 세션 해제
            else env.Demote(GpuName);                        // 이후엔 CPU 세션을 씀
            if (Environment.GetEnvironmentVariable("NEKO_ONNX_DBG") == "1")
                Console.Error.WriteLine($"[onnx] {ModelFile}: GPU 대조 {(same ? "일치 — 이후 GPU" : "불일치 — CPU로 내려요")}");   // loc:none
            return cpu;
        }
    }

    /// <summary>두 감지 결과가 같은지 (블록 수 같고 상자 2px 안, 마스크 차이 2% 이하)</summary>
    /// <returns>같으면 true</returns>
    private static bool SameResult(DetectionResult a, DetectionResult b)
    {
        if (a.Blocks.Count != b.Blocks.Count) return false;
        for (int i = 0; i < a.Blocks.Count; i++)
        {
            var (p, q) = (a.Blocks[i], b.Blocks[i]);
            if (Math.Abs(p.X1 - q.X1) > 2 || Math.Abs(p.Y1 - q.Y1) > 2 || Math.Abs(p.X2 - q.X2) > 2 || Math.Abs(p.Y2 - q.Y2) > 2) return false;
        }
        using var diff = new Mat();
        Cv2.BitwiseXor(a.TextMask, b.TextMask, diff);
        return Cv2.CountNonZero(diff) <= 0.02 * Math.Max(1, Cv2.CountNonZero(a.TextMask));
    }

    /// <summary>모델을 돌려 글자 블록·마스크를 만듦</summary>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <param name="cpuOnly">true면 CPU 세션으로만 실행</param>
    /// <returns>글자 블록들과 원본 크기 마스크</returns>
    private DetectionResult DetectOn(Mat img, bool cpuOnly)
    {
        int imW = img.Width, imH = img.Height;

        // letterbox: 비율 유지로 줄이고 우·하단을 검게 채움
        double r = Math.Min((double)InputSize / imH, (double)InputSize / imW);
        int newW = (int)Math.Round(imW * r), newH = (int)Math.Round(imH * r);
        int dw = InputSize - newW, dh = InputSize - newH;

        using var resized = img.Resize(new Size(newW, newH), interpolation: InterpolationFlags.Linear);
        using var padded = new Mat();
        Cv2.CopyMakeBorder(resized, padded, 0, dh, 0, dw, BorderTypes.Constant, Scalar.Black);

        // HWC BGR byte → NCHW RGB float/255
        var input = new DenseTensor<float>(new[] { 1, 3, InputSize, InputSize });
        unsafe
        {
            // 버퍼에 바로 씀 (색인으로 넣으면 원소마다 색인 배열을 새로 만듦)
            var buf = input.Buffer.Span;
            const int plane = InputSize * InputSize;
            byte* p = (byte*)padded.DataPointer;
            long stride = (long)padded.Step();
            for (int y = 0; y < InputSize; y++)
            {
                byte* row = p + y * stride;
                int at = y * InputSize;
                for (int x = 0; x < InputSize; x++)
                {
                    buf[2 * plane + at + x] = row[x * 3 + 0] / 255f;
                    buf[plane + at + x] = row[x * 3 + 1] / 255f;
                    buf[at + x] = row[x * 3 + 2] / 255f;
                }
            }
        }

        // GPU 실행 오류면 CPU로 내려 한 번 더 (Guard)
        using var results = env.Guard(() => env.Get(cpuOnly ? ModelFile : GpuName, cpuOnly).Run(new[]
        {
            Microsoft.ML.OnnxRuntime.NamedOnnxValue.CreateFromTensor("images", input),
        }), cpuOnly ? [] : [GpuName]);

        var blk = results.First(v => v.Name == "blk").AsTensor<float>();   // [1, N, 7] cx cy w h obj c0 c1
        var seg = results.First(v => v.Name == "seg").AsTensor<float>();   // [1, 1, 1024, 1024]

        // YOLO 후처리: conf 필터 → NMS → 원본 좌표
        var boxes = new List<Rect2d>();
        var confs = new List<float>();
        var langs = new List<bool>();
        int n = blk.Dimensions[1];
        for (int i = 0; i < n; i++)
        {
            float obj = blk[0, i, 4];
            if (obj < ConfThresh) continue;
            float c0 = blk[0, i, 5], c1 = blk[0, i, 6];
            float clsConf = Math.Max(c0, c1) * obj;
            if (clsConf < ConfThresh) continue;
            float cx = blk[0, i, 0], cy = blk[0, i, 1], w = blk[0, i, 2], h = blk[0, i, 3];
            boxes.Add(new Rect2d(cx - w / 2, cy - h / 2, w, h));
            confs.Add(clsConf);
            langs.Add(c1 >= c0); // 클래스 1 = 일본어
        }

        CvDnn.NMSBoxes(boxes, confs, ConfThresh, NmsThresh, out int[] keep);

        // 패딩 뺀 입력 크기 → 원본 크기 비율
        double rw = (double)imW / (InputSize - dw), rh = (double)imH / (InputSize - dh);
        var blocks = new List<DetectedBlock>();
        foreach (var k in keep)
        {
            var b = boxes[k];
            int x1 = (int)Math.Clamp(b.X * rw, 0, imW - 1);
            int y1 = (int)Math.Clamp(b.Y * rh, 0, imH - 1);
            int x2 = (int)Math.Clamp((b.X + b.Width) * rw, 0, imW);
            int y2 = (int)Math.Clamp((b.Y + b.Height) * rh, 0, imH);
            if (x2 - x1 < 4 || y2 - y1 < 4) continue;   // 너무 작은 상자는 버림
            blocks.Add(new DetectedBlock(x1, y1, x2, y2, confs[k], langs[k]));
        }
        // 읽기 순서로 정렬: 위→아래, 오른→왼
        blocks.Sort((a, b2) => a.Y1 != b2.Y1 ? a.Y1.CompareTo(b2.Y1) : b2.X1.CompareTo(a.X1));

        // 글자 마스크: 패딩 잘라 원본 크기로
        using var maskSmall = new Mat(InputSize, InputSize, MatType.CV_8UC1);
        unsafe
        {
            // 답이 줄 차례로 이어진 버퍼면 바로 읽음 (아니면 색인으로)
            var flat = seg is DenseTensor<float> { IsReversedStride: false } dense && dense.Length == (long)InputSize * InputSize ? dense.Buffer.Span : default;
            byte* mp = (byte*)maskSmall.DataPointer;
            long ms = (long)maskSmall.Step();
            for (int y = 0; y < InputSize; y++)
            for (int x = 0; x < InputSize; x++)
                mp[y * ms + x] = (flat.IsEmpty ? seg[0, 0, y, x] : flat[y * InputSize + x]) > MaskThresh ? (byte)255 : (byte)0;
        }
        using var maskCropped = new Mat(maskSmall, new Rect(0, 0, InputSize - dw, InputSize - dh));
        var mask = new Mat();
        Cv2.Resize(maskCropped, mask, new Size(imW, imH), interpolation: InterpolationFlags.Linear);
        Cv2.Threshold(mask, mask, 127, 255, ThresholdTypes.Binary);
        // 글자 테두리 잔상까지 덮게 살짝 확장
        Cv2.Dilate(mask, mask, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7)));

        return new DetectionResult(blocks, mask);
    }
}
