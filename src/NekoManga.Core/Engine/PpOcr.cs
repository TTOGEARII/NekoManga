using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>중국어 원고용 글자 읽기 (줄 감지 + 줄 인식)</summary>
/// <remarks>CPU만 씀. 작은 모델이고 입력 크기가 줄마다 달라 GPU 이득 없음</remarks>
public class PpOcr(OnnxEnv env) : ITextRecognizer
{
    public const string DetFile = "ppocr_det.onnx";
    public const string RecFile = "ppocr_rec.onnx";
    public const string DictFile = "ppocr_dict.txt";
    public static readonly string[] Files = { DetFile, RecFile, DictFile };

    private readonly object _load = new();
    private string[]? _vocab;

    public bool IsReady => Files.All(env.ModelExists);

    /// <summary>쪽 전체의 글줄을 찾음 (긴 변 DetLongSide로 봄)</summary>
    /// <param name="page">쪽 그림 (회색·BGR·BGRA)</param>
    /// <returns>글줄 상자 (쪽 좌표, 쪽 안으로 자름)</returns>
    public List<Rect> FindLines(Mat page)
    {
        if (page.Empty()) return [];
        var det = env.Get(DetFile, cpuOnly: true);
        using var run = new RunOptions();
        using var converted = page.Type() == MatType.CV_8UC3 ? null : new Mat();
        if (converted != null) Cv2.CvtColor(page, converted, page.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
        var bgr = converted ?? page;
        double ratio = PpOcrLines.DetRatio(bgr.Size(), bgr.Size());
        var canvas = PpOcrLines.CanvasFor(bgr.Width, bgr.Height, ratio);
        List<Rect> lines;
        using (var prob = Detect(PpOcrLines.DetInput(bgr, canvas), canvas, det, run))
            lines = PpOcrLines.Boxes(prob, canvas, bgr.Width, bgr.Height, ratio);
        var bounds = new Rect(0, 0, bgr.Width, bgr.Height);
        return lines.Select(r => r & bounds).Where(r => r.Width > 0 && r.Height > 0).ToList();
    }

    /// <summary>블록 조각들을 줄로 나눠 읽음</summary>
    /// <param name="crops">블록 조각들 (쪽 그림의 일부면 쪽 크기로 배율 정함)</param>
    /// <returns>조각마다 읽은 글 (줄을 못 찾으면 "")</returns>
    public string[] RecognizeBatch(IReadOnlyList<Mat> crops)
    {
        var vocab = Vocab();
        var det = env.Get(DetFile, cpuOnly: true);
        var rec = env.Get(RecFile, cpuOnly: true);
        using var run = new RunOptions();
        var result = new string[crops.Count];
        for (int i = 0; i < crops.Count; i++) result[i] = ReadBlock(crops[i], det, rec, run, vocab);
        return result;
    }

    /// <summary>글자 사전을 처음 한 번 읽음</summary>
    private string[] Vocab()
    {
        lock (_load) return _vocab ??= PpOcrLines.LoadVocab(env.ModelPath(DictFile));
    }

    /// <summary>블록 조각 하나를 읽음</summary>
    private static string ReadBlock(Mat crop, InferenceSession det, InferenceSession rec, RunOptions run, string[] vocab)
    {
        if (crop.Empty()) return "";
        // 배율은 원래 Mat으로 정함 (쪽 크기는 원래 Mat만 앎)
        double ratio = PpOcrLines.DetRatio(crop);
        Mat? converted = null;
        // 회색·BGRA면 BGR로 바꿔 둠
        if (crop.Type() != MatType.CV_8UC3)
        {
            converted = new Mat();
            Cv2.CvtColor(crop, converted, crop.Channels() == 4 ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.GRAY2BGR);
        }
        try
        {
            var bgr = converted ?? crop;
            var canvas = PpOcrLines.CanvasFor(bgr.Width, bgr.Height, ratio);
            List<Rect> lines;
            using (var prob = Detect(PpOcrLines.DetInput(bgr, canvas), canvas, det, run))
                lines = PpOcrLines.Order(PpOcrLines.Boxes(prob, canvas, bgr.Width, bgr.Height, ratio));
            if (lines.Count == 0) return "";
            // 줄 상자가 조각 밖으로 나갈 수 있어 흰 테를 두르고 자름
            int pad = PpOcrLines.PadFor(ratio);
            using var padded = new Mat();
            Cv2.CopyMakeBorder(bgr, padded, pad, pad, pad, pad, BorderTypes.Constant, Scalar.All(255));
            var texts = new List<string>(lines.Count);
            foreach (var b in lines)
            {
                using var line = new Mat(padded, new Rect(b.X + pad, b.Y + pad, b.Width, b.Height));
                texts.Add(Recognize(line, rec, run, vocab));
            }
            return PpOcrLines.Join(texts);
        }
        finally { converted?.Dispose(); }
    }

    /// <summary>줄 감지기를 돌려 확률 지도를 얻음</summary>
    /// <returns>확률 지도 (캔버스 크기, CV_32FC1)</returns>
    private static Mat Detect(float[] input, PpOcrLines.Canvas canvas, InferenceSession det, RunOptions run)
    {
        using var x = OrtValue.CreateTensorValueFromMemory(input, [1, 3, canvas.Height, canvas.Width]);
        using var outs = det.Run(run, [det.InputMetadata.Keys.First()], [x], [det.OutputMetadata.Keys.First()]);
        var data = outs[0].GetTensorDataAsSpan<float>();
        int plane = canvas.Width * canvas.Height;
        // 출력이 캔버스 크기가 아니면 다른 모델 파일임
        if (data.Length != plane) throw new InvalidDataException(DetFile);
        var prob = new Mat(canvas.Height, canvas.Width, MatType.CV_32FC1);
        Marshal.Copy(data.ToArray(), 0, prob.Data, plane);
        return prob;
    }

    /// <summary>줄 조각 하나를 읽음</summary>
    private static string Recognize(Mat line, InferenceSession rec, RunOptions run, string[] vocab)
    {
        var (input, width) = PpOcrLines.RecInput(line);
        using var x = OrtValue.CreateTensorValueFromMemory(input, [1, 3, PpOcrLines.RecHeight, width]);
        using var outs = rec.Run(run, [rec.InputMetadata.Keys.First()], [x], [rec.OutputMetadata.Keys.First()]);
        var shape = outs[0].GetTensorTypeAndShape().Shape;   // [1, 자리 수, 글자 수]
        return PpOcrLines.Decode(outs[0].GetTensorDataAsSpan<float>(), (int)shape[1], (int)shape[2], vocab);
    }
}
