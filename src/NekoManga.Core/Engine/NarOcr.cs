using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>nar-small 입력 만들기. 원본 preprocess.py와 어긋나면 읽기만 조용히 나빠짐 (NarOcrTests)</summary>
internal static class NarPrep
{
    /// <summary>패치 수 상한 · 패치 한 변(px) · 패치 하나의 값 수</summary>
    public const int Budget = 324, Patch = 14, Feat = Patch * Patch * 3;
    // CLIP 정규화 평균·표준편차
    private static readonly float[] Mean = { 0.48145466f, 0.4578275f, 0.40821073f };
    private static readonly float[] Std = { 0.26862954f, 0.26130258f, 0.27577711f };

    /// <summary>패치 격자·리사이즈 크기를 구함 (원본처럼 이분 탐색 60번, 같은 배정밀도)</summary>
    /// <returns>패치 격자(행 Gh·열 Gw)와 리사이즈 크기(Rw×Rh)</returns>
    public static (int Gh, int Gw, int Rw, int Rh) ResizedSize(int height, int width)
    {
        double lo = 1e-4, hi = 1000.0;
        for (int i = 0; i < 60; i++)
        {
            double mid = (lo + hi) / 2;
            // 격자가 상한 안이면 배율을 키우고, 넘으면 줄임
            if (Math.Ceiling(height * mid / Patch) * Math.Ceiling(width * mid / Patch) <= Budget) lo = mid;
            else hi = mid;
        }
        int gh = (int)Math.Ceiling(height * lo / Patch), gw = (int)Math.Ceiling(width * lo / Patch);
        // 파이썬 round()처럼 딱 절반이면 짝수 쪽으로 (Math.Round 기본과 같음)
        int rw = Math.Max(1, Math.Min(gw * Patch, (int)Math.Round(width * lo)));
        int rh = Math.Max(1, Math.Min(gh * Patch, (int)Math.Round(height * lo)));
        return (gh, gw, rw, rh);
    }

    /// <summary>RGB 조각을 모델이 볼 크기로 리사이즈함 (Pillow BICUBIC과 같은 바이트, <see cref="PilResample"/>)</summary>
    /// <param name="rgb">RGB 8비트 조각 (행 우선)</param>
    /// <param name="gh">패치 격자 행 수</param>
    /// <param name="gw">패치 격자 열 수</param>
    /// <param name="rw">리사이즈 너비</param>
    /// <param name="rh">리사이즈 높이</param>
    /// <returns>리사이즈한 RGB 바이트</returns>
    public static byte[] Resize(byte[] rgb, int w, int h, out int gh, out int gw, out int rw, out int rh)
    {
        (gh, gw, rw, rh) = ResizedSize(h, w);
        return PilResample.Bicubic(rgb, w, h, rw, rh);
    }

    /// <summary>리사이즈한 그림 테두리 픽셀(위·아래 줄, 왼·오른 칸, 모서리는 두 번)의 채널별 가운뎃값</summary>
    /// <param name="small">리사이즈한 RGB 바이트</param>
    /// <returns>채널별 가운뎃값 (가운데 둘의 평균, 소수는 버림. 원본의 astype(uint8))</returns>
    private static byte[] BorderMedian(byte[] small, int rw, int rh)
    {
        var median = new byte[3];
        var values = new byte[2 * rw + 2 * rh];
        for (int ch = 0; ch < 3; ch++)
        {
            int k = 0;
            for (int x = 0; x < rw; x++) values[k++] = small[x * 3 + ch];
            for (int x = 0; x < rw; x++) values[k++] = small[((rh - 1) * rw + x) * 3 + ch];
            for (int y = 0; y < rh; y++) values[k++] = small[y * rw * 3 + ch];
            for (int y = 0; y < rh; y++) values[k++] = small[(y * rw + rw - 1) * 3 + ch];
            Array.Sort(values);
            median[ch] = (byte)((values[k / 2 - 1] + values[k / 2]) / 2);
        }
        return median;
    }

    /// <summary>조각을 모델 입력(패치들)으로 폄. 안 쓰는 뒤쪽은 0으로 덮음 (버퍼를 조각마다 다시 써도 되게)</summary>
    /// <param name="rgb">RGB 8비트 조각 (행 우선)</param>
    /// <param name="p">패치 값 [324 × 588] (패치 안은 채널 → 줄 → 칸)</param>
    /// <param name="v">쓰는 패치 1, 나머지 0 [324]</param>
    /// <param name="r">패치의 줄 번호 [324]</param>
    /// <param name="c">패치의 칸 번호 [324]</param>
    /// <returns>패치 격자 (행·열)</returns>
    public static (int Gh, int Gw) Fill(byte[] rgb, int w, int h, float[] p, float[] v, int[] r, int[] c)
    {
        var small = Resize(rgb, w, h, out int gh, out int gw, out int rw, out int rh);
        var fill = BorderMedian(small, rw, rh);
        // 값 0~255 → 정규화 값 표 (채널별)
        var lut = new float[3][];
        for (int ch = 0; ch < 3; ch++)
        {
            lut[ch] = new float[256];
            for (int value = 0; value < 256; value++) lut[ch][value] = (value / 255f - Mean[ch]) / Std[ch];
        }
        int n = gh * gw, plane = Patch * Patch;
        for (int pr = 0; pr < gh; pr++)
        for (int pc = 0; pc < gw; pc++)
        {
            int at = (pr * gw + pc) * Feat;
            for (int y = 0; y < Patch; y++)
            {
                int yy = pr * Patch + y;
                for (int x = 0; x < Patch; x++)
                {
                    int xx = pc * Patch + x, o = y * Patch + x;
                    bool inside = yy < rh && xx < rw;   // 리사이즈 그림 밖은 테두리 가운뎃값으로 채움
                    int src = (yy * rw + xx) * 3;
                    for (int ch = 0; ch < 3; ch++) p[at + ch * plane + o] = lut[ch][inside ? small[src + ch] : fill[ch]];
                }
            }
        }
        // 안 쓰는 뒤쪽은 0으로 (버퍼 재사용)
        Array.Clear(p, n * Feat, p.Length - n * Feat);
        for (int i = 0; i < v.Length; i++)
        {
            bool used = i < n;
            v[i] = used ? 1f : 0f;
            r[i] = used ? i / gw : 0;
            c[i] = used ? i % gw : 0;
        }
        return (gh, gw);
    }
}

/// <summary>nar-small 글자표 (nar_vocabulary_6817.json). 번호가 글자 자리, 글자 수(6,817)가 끝 표시</summary>
internal sealed class NarVocab
{
    private readonly string[] _chars;

    private NarVocab(string[] chars) => _chars = chars;

    /// <summary>끝 표시 번호</summary>
    public int Eos => _chars.Length;

    /// <summary>글자표를 읽음. 꼴이 다르면 <see cref="InvalidDataException"/> (조용히 빈 글을 내지 않음)</summary>
    /// <param name="path">글자표 json 경로</param>
    /// <returns>글자표</returns>
    public static NarVocab Load(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var chars = doc.RootElement.GetProperty("characters").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
            if (chars.Length == 0) throw new InvalidDataException(Path.GetFileName(path));
            return new NarVocab(chars);
        }
        // 다른 파일이거나 내려받다 깨진 파일
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException(Path.GetFileName(path), ex);
        }
    }

    /// <summary>모델이 낸 번호들을 글로 풂. 첫 끝 표시에서 끊고 표 밖 번호는 건너뜀</summary>
    /// <param name="ids">모델이 낸 번호들</param>
    /// <returns>읽은 글</returns>
    public string Decode(ReadOnlySpan<int> ids)
    {
        var sb = new StringBuilder(ids.Length);
        foreach (int id in ids)
        {
            if (id == Eos) break;
            if (id >= 0 && id < _chars.Length) sb.Append(_chars[id]);
        }
        return sb.ToString();
    }
}

/// <summary>manga-ocr-nar-small로 말풍선 블록을 통째로 읽음 (일본어만, 65자까지, 넘으면 <see cref="NarSplit"/>이 가름)</summary>
/// <remarks>모델 muscgab/manga-ocr-nar-small, 가중치 라이선스 CC BY-NC-SA 4.0(비영리)
/// 비영리 개인 프로젝트라 모델 릴리스에 원본 그대로 재배포 (고지는 ComponentCatalog, 사용자 결정)
/// 상업용은 Hayai OCR(Apache-2.0)·manga-ocr 고름</remarks>
public class NarOcr(OnnxEnv env) : ITextRecognizer
{
    public const string ModelFile = "ocr_nar.onnx";
    public const string VocabFile = "ocr_nar_vocab.json";
    public static readonly string[] Files = { ModelFile, VocabFile };

    /// <summary>GPU용 세션 이름 (그래프 융합을 끔, 융합하면 GPU가 멈춤). CPU 대조 세션은 파일 이름 그대로</summary>
    private static readonly string GpuName = OnnxEnv.Unfused(ModelFile);
    /// <summary>GPU 대조에 쓰는 조각 수 상한 (첫 쪽이 커도 이만큼만 CPU로 다시 읽음)</summary>
    private const int CheckCrops = 4;

    // 모델 입력·출력 이름
    private static readonly string[] Inputs = { "P", "V", "R", "C", "H", "W" };
    private static readonly string[] Outputs = { "ids" };

    /// <summary>GPU가 낸 글이 CPU와 같다고 확인됐는지 (null이면 대조 전)</summary>
    private static bool? _gpuVerified;
    private static readonly object VerifyLock = new();

    private readonly object _load = new();
    private NarVocab? _vocab;

    public bool IsReady => Files.All(env.ModelExists);

    /// <summary>블록 조각들을 읽음. 프로세스 첫 쪽은 앞 조각 몇 개를 CPU와 대조해 GPU 사용 여부를 정함</summary>
    /// <param name="crops">블록 조각들 (BGR)</param>
    /// <returns>조각마다 읽은 글 (넣은 순서대로)</returns>
    public string[] RecognizeBatch(IReadOnlyList<Mat> crops)
    {
        if (crops.Count == 0) return [];
        // 글자표는 처음 한 번만 읽음
        lock (_load) _vocab ??= NarVocab.Load(env.ModelPath(VocabFile));
        var items = crops.Select(OcrCrop.ToRgb).ToArray();
        // 대조가 끝났거나 GPU를 안 쓰면 바로 읽음
        if (_gpuVerified == true || !OnGpu) return Read(items);
        // 첫 쪽: 앞 조각을 CPU로도 읽어 같을 때만 이후 GPU를 씀
        lock (VerifyLock)
        {
            // 기다리는 사이 다른 쪽이 대조를 끝냈을 수 있음
            if (_gpuVerified == true || !OnGpu) return Read(items);
            var probe = items[..CheckCount(items.Length)];
            var (texts, same) = CrossCheck(() => Run(probe, cpuOnly: true), () => Run(probe, cpuOnly: false));
            same &= OnGpu;   // 대조 중 CPU로 내려갔으면 확인 안 된 것
            _gpuVerified = same;
            if (same) env.Release(ModelFile, cpuOnly: true);   // 대조용 CPU 세션 해제
            else env.Demote(GpuName);                          // 이후엔 CPU 세션을 씀
            if (Environment.GetEnvironmentVariable("NEKO_ONNX_DBG") == "1")
                Console.Error.WriteLine($"[onnx] {ModelFile}: GPU 대조({probe.Length}조각) {(same ? "일치 — 이후 GPU" : "불일치 — CPU로 내려요")}");   // loc:none
            // 전부 대조했으면 그 글을 그대로 쓰고, 일부만 했으면 전체를 읽음
            return probe.Length == items.Length ? texts : Read(items);
        }
    }

    private bool OnGpu => env.UsesGpu(GpuName);

    /// <summary>GPU로 읽음 (읽는 사이 내려갔으면 다시 읽음)</summary>
    private string[] Read((byte[] Rgb, int W, int H)[] items) => RedoIfDemoted(() => OnGpu, () => Run(items, cpuOnly: false));

    /// <summary>GPU 대조에 쓸 조각 수 (앞에서 <see cref="CheckCrops"/>개까지)</summary>
    /// <param name="crops">전체 조각 수</param>
    internal static int CheckCount(int crops) => Math.Min(crops, CheckCrops);

    /// <summary>같은 조각들을 CPU와 GPU로 읽어 견줌. 쓰는 글은 늘 CPU 것</summary>
    /// <param name="onCpu">CPU로 읽는 함수</param>
    /// <param name="onGpu">GPU로 읽는 함수</param>
    /// <returns>CPU가 읽은 글, GPU 글이 조각마다 같으면 true (GPU 실행이 던져도 false)</returns>
    internal static (string[] Texts, bool Same) CrossCheck(Func<string[]> onCpu, Func<string[]> onGpu)
    {
        var cpu = onCpu();
        bool same = false;
        try { same = onGpu().SequenceEqual(cpu); }
        catch { /* GPU 실패 → 호출부가 CPU로 내림 (TextDetector 대조와 같음) */ }
        return (cpu, same);
    }

    /// <summary>읽는 사이 GPU에서 내려갔으면 처음부터 다시 읽음 (멈추기 직전 GPU는 오류 없이 쓰레기를 냄)</summary>
    /// <param name="onGpu">지금 GPU로 도는지</param>
    /// <param name="read">쪽 전체를 읽는 함수</param>
    /// <returns>읽은 글 (내려갔으면 다시 읽은 것)</returns>
    internal static string[] RedoIfDemoted(Func<bool> onGpu, Func<string[]> read)
    {
        bool before = onGpu();
        var texts = read();
        return before && !onGpu() ? read() : texts;
    }

    /// <summary>조각들을 모델로 읽음</summary>
    /// <param name="items">RGB 조각들 (행 우선)</param>
    /// <param name="cpuOnly">true면 CPU에 고정한 세션 (GPU 대조용)</param>
    /// <returns>조각마다 읽은 글</returns>
    private string[] Run((byte[] Rgb, int W, int H)[] items, bool cpuOnly)
    {
        var p = new float[NarPrep.Budget * NarPrep.Feat];
        var v = new float[NarPrep.Budget];
        var r = new int[NarPrep.Budget];
        var c = new int[NarPrep.Budget];
        int[] gh = new int[1], gw = new int[1];
        // 입력 버퍼는 조각마다 다시 씀 (텐서가 이 배열을 그대로 봄)
        using var runOptions = new RunOptions();
        using var pV = OrtValue.CreateTensorValueFromMemory(p, [NarPrep.Budget, NarPrep.Feat]);
        using var vV = OrtValue.CreateTensorValueFromMemory(v, [NarPrep.Budget]);
        using var rV = OrtValue.CreateTensorValueFromMemory(r, [NarPrep.Budget]);
        using var cV = OrtValue.CreateTensorValueFromMemory(c, [NarPrep.Budget]);
        using var hV = OrtValue.CreateTensorValueFromMemory(gh, [1]);
        using var wV = OrtValue.CreateTensorValueFromMemory(gw, [1]);
        OrtValue[] values = [pV, vV, rV, cV, hV, wV];

        // 조각(또는 가른 토막) 하나를 읽음. 65자 안에 끝 표시가 없으면 Overflow
        (string Text, bool Overflow) ReadOne(byte[] rgb, int w, int h)
        {
            (gh[0], gw[0]) = NarPrep.Fill(rgb, w, h, p, v, r, c);
            // cpuOnly면 CPU 고정 세션, 아니면 Guard가 GPU 오류 때 CPU로 내림
            using var outs = cpuOnly
                ? env.Get(ModelFile, cpuOnly: true).Run(runOptions, Inputs, values, Outputs)
                : env.Guard(() => env.Get(GpuName).Run(runOptions, Inputs, values, Outputs), GpuName);
            var ids = outs[0].GetTensorDataAsSpan<int>();
            return (_vocab!.Decode(ids), ids.IndexOf(_vocab.Eos) < 0);   // 끝 표시가 없으면 넘친 것
        }

        var texts = new string[items.Length];
        for (int i = 0; i < items.Length; i++)
            texts[i] = NarSplit.Read(items[i].Rgb, items[i].W, items[i].H, ReadOne).Trim();
        return texts;
    }
}
