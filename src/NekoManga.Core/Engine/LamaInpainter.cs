using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>LaMa(ONNX)로 마스크 영역을 메움. 전체를 512로 줄이면 뭉개져서 ROI만 잘라 처리해 되붙임</summary>
/// <remarks>모델은 만화·애니 학습 big-lama (dreMaz/AnimeMangaInpainting lama_large_512px.ckpt, MIT)
/// FFT를 DFT 행렬 곱으로 전개해 이식. 입력 image 0–1, mask 1=구멍, 출력 0–255.
/// fp32 211MB (fp16은 BN running_var 범위 초과로 출력이 깨짐). 모델 파일은 models 사전 릴리스 자산 (ComponentCatalog)</remarks>
public class LamaInpainter(OnnxEnv env, bool unfusedOnGpu = false)
{
    public const string ModelFile = "lama_manga.onnx";
    private const int Size = 512;

    /// <summary>실제로 여는 모델 파일 (NEKO_LAMA_MODEL=파일명으로 바꿔 A/B 벤치, 예: 옛 lama_fp32.onnx)</summary>
    /// <remarks>models 안의 파일명만 받고 경로가 섞이면 무시. 설치 판정(ComponentCatalog Probe)은 기본 파일만 봄</remarks>
    public static string ActiveModelFile =>
        Environment.GetEnvironmentVariable("NEKO_LAMA_MODEL") is { Length: > 0 } f && Path.GetFileName(f) == f ? f : ModelFile;

    public bool IsReady => env.ModelExists(ActiveModelFile);

    /// <summary>마스크 영역을 구멍 조각 단위로 메움</summary>
    /// <param name="img">그림 (BGR), 제자리 수정됨</param>
    /// <param name="mask">지울 영역 (8UC1, 255=지울 곳)</param>
    public void Inpaint(Mat img, Mat mask)
    {
        // FindContours가 입력 마스크를 망가뜨려서 복제본으로 찾음 (원본 mask는 ROI 복원에 씀)
        using var forContours = mask.Clone();
        Cv2.FindContours(forContours, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        if (contours.Length == 0) return;

        foreach (var roi in PlanRois(mask, contours.Select(Cv2.BoundingRect).ToList(), unfusedOnGpu)) InpaintRoi(img, mask, roi);
    }

    /// <summary>입력: 지울 마스크·구멍 상자들·글자 지우기인지 / 반환: 모델에 넣을 ROI들 (구멍 조각 + 둘레 맥락, 차례대로 메움)</summary>
    /// <remarks>검열 복원(tight = false)은 전과 같음: 둘레를 붙인 묶음을 조각내고 조각마다 둘레를 또 붙임.
    /// 글자 지우기(tight = true)는 묶음 안의 **마스크가 덮은 자리만** 조각내고 둘레는 한 번만 붙임 — 전에는 둘레까지 구멍으로 보고 나눠 글 한 덩이를 두서너 번 메웠음 (사용자 결정: 경계가 조금 달라져도 됨)</remarks>
    internal static List<Rect> PlanRois(Mat mask, List<Rect> boxes, bool tight)
    {
        int imW = mask.Cols, imH = mask.Rows;
        var rois = new List<Rect>();
        foreach (var merged in MergeRois(boxes, imW, imH))
        {
            var hole = merged;
            if (tight)
            {
                using var inside = new Mat(mask, merged);
                var box = Cv2.BoundingRect(inside);
                if (box.Width == 0 || box.Height == 0) continue;
                hole = new Rect(merged.X + box.X, merged.Y + box.Y, box.Width, box.Height);
            }
            // 구멍을 조각으로 나눠 조각마다 주변 맥락을 붙임 (전체가 구멍이면 참고할 주변이 없어 얼룩짐)
            // 조각 상한 360은 글자 지우기에도 그대로 씀 (160으로 줄여도 얼룩은 그대로, 모델의 한계)
            int chunk = Math.Max(96, Math.Min(360, Math.Max(hole.Width, hole.Height)));
            for (int hy = hole.Y; hy < hole.Bottom; hy += chunk)
            for (int hx = hole.X; hx < hole.Right; hx += chunk)
            {
                var part = new Rect(hx, hy,
                    Math.Min(chunk, hole.Right - hx), Math.Min(chunk, hole.Bottom - hy));
                // 마스크가 빈 조각은 건너뜀
                using (var mp = new Mat(mask, part))
                    if (Cv2.CountNonZero(mp) == 0) continue;
                rois.Add(tight ? WithSquareContext(part, imW, imH) : WithContext(part, imW, imH));
            }
        }
        return rois;
    }

    /// <summary>구멍 조각의 사방에 긴 변만큼(48px 이상) 맥락을 붙인 ROI (묶음에 붙이던 둘레와 같은 규칙 — 구멍이 ROI의 1/3쯤)</summary>
    private static Rect WithSquareContext(Rect hole, int imW, int imH)
    {
        int pad = Math.Max(48, Math.Max(hole.Width, hole.Height));
        return ClampRect(new Rect(hole.X - pad, hole.Y - pad, hole.Width + pad * 2, hole.Height + pad * 2), imW, imH);
    }

    /// <summary>구멍 둘레에 구멍 크기만큼 맥락을 붙인 ROI를 구함 (구멍이 ROI의 1/3을 넘으면 복원이 무너짐)</summary>
    /// <returns>맥락이 붙은 ROI (그림 안으로 자름)</returns>
    private static Rect WithContext(Rect hole, int imW, int imH)
    {
        int padX = hole.Width, padY = hole.Height;
        int x1 = Math.Max(0, hole.X - padX), y1 = Math.Max(0, hole.Y - padY);
        int x2 = Math.Min(imW, hole.Right + padX), y2 = Math.Min(imH, hole.Bottom + padY);
        return new Rect(x1, y1, x2 - x1, y2 - y1);
    }

    /// <summary>ROI 하나를 512×512로 모델에 넣어 마스크 부분만 되붙임</summary>
    /// <param name="img">그림 (BGR), 제자리 수정됨</param>
    /// <param name="mask">지울 영역 (8UC1)</param>
    /// <param name="roi">처리할 영역</param>
    private void InpaintRoi(Mat img, Mat mask, Rect roi)
    {
        using var crop = new Mat(img, roi);
        using var mcrop = new Mat(mask, roi);

        var image = new DenseTensor<float>(new[] { 1, 3, Size, Size });
        var maskT = new DenseTensor<float>(new[] { 1, 1, Size, Size });
        using (var ci = crop.Resize(new Size(Size, Size), interpolation: InterpolationFlags.Linear))
        using (var cm = mcrop.Resize(new Size(Size, Size), interpolation: InterpolationFlags.Nearest))
        {
            unsafe
            {
                byte* pi = (byte*)ci.DataPointer; long si = (long)ci.Step();
                byte* pm = (byte*)cm.DataPointer; long sm = (long)cm.Step();
                for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    byte* px = pi + y * si + x * 3;
                    image[0, 0, y, x] = px[2] / 255f;
                    image[0, 1, y, x] = px[1] / 255f;
                    image[0, 2, y, x] = px[0] / 255f;
                    maskT[0, 0, y, x] = pm[y * sm + x] > 127 ? 1f : 0f;
                }
            }
        }

        // GPU 실행 오류면 CPU로 내려 한 번 더 (Guard)
        // unfusedOnGpu(글자 지우기)면 GPU 그래프 융합을 끔 (융합하면 GPU가 멈춤). 검열 제거 쪽은 그대로
        string name = unfusedOnGpu ? OnnxEnv.Unfused(ActiveModelFile) : ActiveModelFile;
        using var results = env.Guard(() => env.Get(name).Run(new[]
        {
            NamedOnnxValue.CreateFromTensor("image", image),
            NamedOnnxValue.CreateFromTensor("mask", maskT),
        }), name);
        // 평탄 버퍼로 읽음 (Tensor가 DenseTensor가 아닐 수 있어 [0,c,y,x] 인덱서는 틀린 값이 나옴)
        var output = results.First().AsEnumerable<float>().ToArray(); // [1,3,512,512] RGB 0–255, row-major
        int plane = Size * Size;

        using var outMat = new Mat(Size, Size, MatType.CV_8UC3);
        unsafe
        {
            byte* po = (byte*)outMat.DataPointer; long so = (long)outMat.Step();
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int idx = y * Size + x;
                byte* px = po + y * so + x * 3;
                // 출력은 RGB 평면 순서, Mat에는 BGR로 씀
                px[2] = (byte)Math.Clamp(output[idx], 0, 255);
                px[1] = (byte)Math.Clamp(output[plane + idx], 0, 255);
                px[0] = (byte)Math.Clamp(output[2 * plane + idx], 0, 255);
            }
        }

        // 원본 크기로 되돌려 마스크 부분만 교체 (FeatherPaste)
        // crop은 img를 공유하는 뷰라 여기에 쓰면 img가 바뀜
        using var outFull = outMat.Resize(new Size(roi.Width, roi.Height), interpolation: InterpolationFlags.Linear);
        FeatherPaste(crop, outFull, mcrop);
    }

    /// <summary>복원 결과를 crop의 마스크 부분에 되붙임 (경계를 안쪽으로 부드럽게 섞어 덧붙인 티를 없앰)</summary>
    /// <param name="crop">ROI 조각 (8UC3), 제자리 수정됨</param>
    /// <param name="outFull">복원 결과 (8UC3, crop과 같은 크기)</param>
    /// <param name="mcrop">마스크 (8UC1, crop과 같은 크기)</param>
    private static void FeatherPaste(Mat crop, Mat outFull, Mat mcrop)
    {
        using var alpha = new Mat();
        // 마스크를 침식 후 블러해서 알파가 마스크 밖으로 안 번짐
        Cv2.Erode(mcrop, alpha, Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5)));
        alpha.ConvertTo(alpha, MatType.CV_32F, 1.0 / 255);
        Cv2.GaussianBlur(alpha, alpha, new Size(7, 7), 0);
        using var a3 = new Mat();
        Cv2.Merge([alpha, alpha, alpha], a3);
        using var cropF = new Mat();
        crop.ConvertTo(cropF, MatType.CV_32FC3);
        using var outF = new Mat();
        outFull.ConvertTo(outF, MatType.CV_32FC3);
        using var ones = new Mat(a3.Size(), a3.Type(), Scalar.All(1));
        using var inv = new Mat();
        Cv2.Subtract(ones, a3, inv);
        using var p1 = cropF.Mul(inv).ToMat();
        using var p2 = outF.Mul(a3).ToMat();
        using var blended = new Mat();
        Cv2.Add(p1, p2, blended);
        blended.ConvertTo(crop, MatType.CV_8UC3);
    }

    /// <summary>겹치거나 가까운 박스를 합치고 사방에 여백을 준 ROI 목록을 만듦</summary>
    /// <param name="boxes">구멍 박스들 (제자리 수정됨)</param>
    /// <returns>ROI 목록</returns>
    public static List<Rect> MergeRois(List<Rect> boxes, int imW, int imH)
    {
        // 여백: 구멍이 ROI의 1/3 이하여야 LaMa가 잘 메움 → 사방으로 구멍 크기만큼 패딩 (ROI ≈ 구멍의 3배)
        for (int i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            int pad = Math.Max(48, Math.Max(b.Width, b.Height));
            boxes[i] = ClampRect(new Rect(b.X - pad, b.Y - pad, b.Width + pad * 2, b.Height + pad * 2), imW, imH);
        }
        // 겹치는 것끼리 합침 (더 안 합쳐질 때까지 반복)
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < boxes.Count && !merged; i++)
            for (int j = i + 1; j < boxes.Count && !merged; j++)
                if (boxes[i].IntersectsWith(boxes[j]))
                {
                    boxes[i] = boxes[i].Union(boxes[j]);
                    boxes.RemoveAt(j);
                    merged = true;
                }
        }
        return boxes;
    }

    /// <summary>사각형을 그림 안으로 자름 (최소 1×1)</summary>
    private static Rect ClampRect(Rect r, int w, int h)
    {
        int x1 = Math.Max(0, r.X), y1 = Math.Max(0, r.Y);
        int x2 = Math.Min(w, r.X + r.Width), y2 = Math.Min(h, r.Y + r.Height);
        return new Rect(x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
    }
}
