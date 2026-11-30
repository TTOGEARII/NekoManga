using System.Collections.Concurrent;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>Hayai OCR v2.7 Supernova(ONNX)로 말풍선 블록을 통째로 읽음 (일본어·중국어·한국어·영어)</summary>
/// <remarks>원 모델 JustANormalTinkerer/hayai-ocr-v2.7-supernova (Apache-2.0), ONNX는 같은 작성자의 변환본
/// prefill(그림 + 시작 토큰)은 조각마다, decode(앞 토큰 + KV 캐시)는 한 쪽을 묶어 돌림
/// CPU만 씀: 받은 파일은 DirectML이 못 돌리고, fp16은 GPU에서 틀린 글을 내고, 큰 묶음은 GPU를 멈춤</remarks>
public class HayaiOcr(OnnxEnv env) : ITextRecognizer
{
    public const string PrefillFile = "hayai_prefill.onnx";
    public const string DecodeFile = "hayai_decode.onnx";
    public const string PosFile = "hayai_pos.npy";
    public const string TokenizerFile = "hayai_tokenizer.json";
    public static readonly string[] Files = { PrefillFile, DecodeFile, PosFile, TokenizerFile };

    // 특수 토큰 번호 (hayai_onnx_config.json). 글자표 어휘(0~15999) 밖
    internal const int Pad = 16000, Bos = 16001, Eos = 16002;
    /// <summary>조각 하나에서 내는 토큰 수 상한 (끝 토큰 없이 되풀이하는 조각이 무한히 안 돌게)</summary>
    internal const int MaxNewTokens = 128;
    /// <summary>decode 한 묶음의 조각 수 (보통 한 쪽이 한 묶음에 듦, 원본 기본값)</summary>
    private const int BatchSize = 32;
    /// <summary>KV 캐시 [층, 묶음, KV 머리, 자리, 차원]의 고정 축</summary>
    private const int Layers = 12, Heads = 2, HeadDim = 64;

    // 모델 입출력 이름
    private static readonly string[] PrefillInputs = { "pixel_values", "pos_embeds", "spatial_shapes", "bos_ids", "l_vis_arange" };
    private static readonly string[] PrefillOutputs = { "logits", "k_cache", "v_cache", "vis_valid" };
    private static readonly string[] DecodeInputs = { "input_ids", "past_attention_mask", "position_id", "k_cache_in", "v_cache_in" };
    private static readonly string[] DecodeOutputs = { "logits", "k_cache_out", "v_cache_out" };

    private readonly object _load = new();
    private HayaiTokenizer? _tokenizer;
    // 위치 임베딩 표(npy)와 패치 격자 모양별 계산 캐시
    private float[]? _posGrid;
    private int _posSide, _posDim;
    private readonly ConcurrentDictionary<(int Nh, int Nw), float[]> _posCache = new();

    public bool IsReady => Files.All(env.ModelExists);

    /// <summary>블록 조각들을 읽음. 작은 조각부터 묶어 decode함</summary>
    /// <param name="crops">블록 조각들 (BGR)</param>
    /// <returns>조각마다 읽은 글 (넣은 순서대로)</returns>
    public string[] RecognizeBatch(IReadOnlyList<Mat> crops)
    {
        EnsureLoaded();
        var items = crops.Select(Prepare).ToArray();
        var result = new string[crops.Count];
        foreach (var batch in Batches(items.Select(p => (p.VisTokens, p.Nh * p.Nw)).ToArray(), BatchSize))
        {
            var texts = Run(batch.Select(i => items[i]).ToArray());
            for (int k = 0; k < batch.Length; k++) result[batch[k]] = texts[k];
        }
        return result;
    }

    /// <summary>묶음을 짬 (작은 조각부터 batchSize개씩, 크기가 비슷한 것끼리 묶여 캐시 채움이 적음)</summary>
    /// <param name="items">조각마다 (시각 토큰 수, 패치 수)</param>
    /// <param name="batchSize">한 묶음의 조각 수</param>
    /// <returns>묶음마다 조각 번호들 (넣은 순서의 번호)</returns>
    internal static int[][] Batches(IReadOnlyList<(int VisTokens, int Patches)> items, int batchSize) =>
        Enumerable.Range(0, items.Count).OrderBy(i => items[i].VisTokens).ThenBy(i => items[i].Patches).Chunk(batchSize).ToArray();

    /// <summary>가장 높은 점수의 토큰을 이어 붙임 (끝·채움 토큰이 나온 줄은 다음 단계부터 뺌)</summary>
    /// <remarks>줄끼리 안 봐서 빼도 남은 줄 결과는 같음 (원본은 끝까지 같이 돌림)</remarks>
    /// <param name="firstLogits">prefill이 낸 첫 글자 점수 (batch × 어휘)</param>
    /// <param name="batch">줄 수</param>
    /// <param name="decode">(안 끝난 줄의 방금 토큰, 줄 번호들(오름차순), 단계 1~) → 그 줄들의 다음 글자 점수</param>
    /// <param name="maxNewTokens">줄마다 내는 토큰 수 상한</param>
    /// <returns>줄마다 고른 토큰들 (끝·채움 토큰 포함, 글자표가 풀 때 건너뜀)</returns>
    internal static List<int>[] Greedy(float[] firstLogits, int batch, Func<long[], int[], int, float[]> decode, int maxNewTokens = MaxNewTokens)
    {
        int vocab = firstLogits.Length / batch;
        var rows = new List<int>[batch];
        var active = new List<int>(batch);
        for (int i = 0; i < batch; i++)
        {
            int best = ArgMax(firstLogits.AsSpan(i * vocab, vocab));
            rows[i] = [best];
            if (best != Eos && best != Pad) active.Add(i);   // 안 끝난 줄만 이어감
        }
        for (int step = 1; step < maxNewTokens && active.Count > 0; step++)
        {
            var logits = decode(active.Select(i => (long)rows[i][^1]).ToArray(), active.ToArray(), step);
            var still = new List<int>(active.Count);
            for (int k = 0; k < active.Count; k++)
            {
                int best = ArgMax(logits.AsSpan(k * vocab, vocab));
                rows[active[k]].Add(best);
                if (best != Eos && best != Pad) still.Add(active[k]);   // 안 끝난 줄만 이어감
            }
            active = still;
        }
        return rows;
    }

    /// <summary>가장 큰 값의 자리</summary>
    private static int ArgMax(ReadOnlySpan<float> row)
    {
        int best = 0;
        float bestV = float.NegativeInfinity;
        for (int v = 0; v < row.Length; v++)
            if (row[v] > bestV) { bestV = row[v]; best = v; }
        return best;
    }

    /// <summary>조각별 KV 캐시를 한 묶음 캐시로 합침 (시각 토큰은 앞에서부터, 시작 토큰은 맨 끝자리, 사이는 0)</summary>
    /// <param name="caches">조각별 캐시 [층, 1, 머리, 시각 토큰 + 1, 차원] (끝자리가 시작 토큰)</param>
    /// <param name="visTokens">조각별 시각 토큰 수</param>
    /// <returns>묶음 캐시 [층, 조각 수, 머리, 가장 긴 시각 토큰 수 + 1, 차원] (원본의 묶음 prefill과 같은 짜임)</returns>
    internal static float[] MergeCaches(IReadOnlyList<float[]> caches, IReadOnlyList<int> visTokens, int layers, int heads, int headDim)
    {
        int b = caches.Count, longest = visTokens.Max(), slots = longest + 1;
        var merged = new float[layers * b * heads * slots * headDim];
        for (int j = 0; j < b; j++)
        {
            int vis = visTokens[j], own = vis + 1;
            for (int l = 0; l < layers; l++)
            for (int h = 0; h < heads; h++)
            {
                var src = caches[j].AsSpan((l * heads + h) * own * headDim, own * headDim);
                var dst = merged.AsSpan(((l * b + j) * heads + h) * slots * headDim, slots * headDim);
                // 시각 토큰은 앞에서부터, 시작 토큰은 맨 끝자리에
                src[..(vis * headDim)].CopyTo(dst);
                src[(vis * headDim)..].CopyTo(dst[(longest * headDim)..]);
            }
        }
        return merged;
    }

    /// <summary>KV 캐시에서 keep의 줄만 남긴 새 캐시를 만듦</summary>
    /// <param name="cache">캐시 [층, 줄, 나머지] (행 우선)</param>
    /// <param name="rows">지금 캐시의 줄 수</param>
    /// <param name="keep">남길 줄 자리 (지금 캐시 안의 번호, 오름차순)</param>
    /// <returns>남긴 줄만 든 새 캐시</returns>
    internal static float[] KeepRows(ReadOnlySpan<float> cache, int layers, int rows, int[] keep)
    {
        int block = cache.Length / (layers * rows);
        var kept = new float[layers * keep.Length * block];
        for (int l = 0; l < layers; l++)
        for (int k = 0; k < keep.Length; k++)
            cache.Slice((l * rows + keep[k]) * block, block).CopyTo(kept.AsSpan((l * keep.Length + k) * block, block));
        return kept;
    }

    /// <summary>진단: NEKO_HAYAI_PATCHES=128|192|256|384이면 패치 한도를 그 값으로 고정 (속도·정확도 비교용)</summary>
    private static readonly int? FixedBudget = int.TryParse(Environment.GetEnvironmentVariable("NEKO_HAYAI_PATCHES"), out int fixedBudget) && fixedBudget is 128 or 192 or 256 or 384 ? fixedBudget : null;   // loc:none

    /// <summary>조각 하나의 패치 (패치 값, 격자 행·열 수)</summary>
    private sealed record Prepared(float[] Patches, int Nh, int Nw)
    {
        /// <summary>시각 토큰 수 (패치 격자를 2×2로 묶은 수)</summary>
        public int VisTokens => (Nh + 1) / 2 * ((Nw + 1) / 2);
    }

    /// <summary>토크나이저와 위치 임베딩 표를 처음 한 번 읽음</summary>
    private void EnsureLoaded()
    {
        lock (_load)
        {
            if (_tokenizer != null) return;
            var (grid, rows, cols) = NpyFile.ReadFloat2D(env.ModelPath(PosFile));
            int side = (int)Math.Round(Math.Sqrt(rows));
            if (side * side != rows) throw new InvalidDataException(PosFile);   // 위치 임베딩은 정사각 격자여야 함
            (_posGrid, _posSide, _posDim) = (grid, side, cols);
            _tokenizer = HayaiTokenizer.Load(env.ModelPath(TokenizerFile));
        }
    }

    /// <summary>조각을 패치로 만듦 (모양에 맞는 한도를 골라 Pillow BILINEAR로 리사이즈, <see cref="HayaiPrep"/>)</summary>
    /// <param name="crop">조각 (BGR)</param>
    /// <returns>패치와 격자 크기</returns>
    private static Prepared Prepare(Mat crop)
    {
        var (rgb, w, h) = OcrCrop.ToRgb(crop);
        int budget = FixedBudget ?? HayaiPrep.SelectBudget(h, w).Budget;
        var (th, tw, nh, nw) = HayaiPrep.TargetSize(h, w, budget);
        var scaled = (tw, th) == (w, h) ? rgb : HayaiPrep.Bilinear(rgb, w, h, tw, th);
        var patches = new float[nh * nw * HayaiPrep.PatchDim];
        HayaiPrep.WritePatches(scaled, tw, th, patches);
        return new Prepared(patches, nh, nw);
    }

    /// <summary>한 묶음을 읽음. prefill은 조각마다 따로, decode는 묶어서 끝 토큰까지 되풀이</summary>
    /// <param name="part">묶음의 조각들</param>
    /// <returns>조각마다 읽은 글</returns>
    private string[] Run(Prepared[] part)
    {
        int b = part.Length, dim = _posDim, lVis = part.Max(p => p.VisTokens);
        using var runOptions = new RunOptions();

        // prefill(그림 인코더 + 첫 글자): 조각마다 따로 (묶으면 채움 때문에 오히려 느림)
        float[]? first = null;
        int vocab = 0;
        var ks = new float[b][];
        var vs = new float[b][];
        var visValid = new long[b * lVis];   // [b, lVis] 줄마다 실제 시각 토큰 자리 (나머지 0 = 채움)
        for (int j = 0; j < b; j++)
        {
            var p = part[j];
            int valid = p.Nh * p.Nw;
            // 패치 수를 PadMultiple 배수로 올림
            int nKeep = Math.Max(HayaiPrep.PadMultiple, (valid + HayaiPrep.PadMultiple - 1) / HayaiPrep.PadMultiple * HayaiPrep.PadMultiple);
            var pixels = new float[nKeep * HayaiPrep.PatchDim];
            var pos = new float[nKeep * dim];
            p.Patches.CopyTo(pixels, 0);
            _posCache.GetOrAdd((p.Nh, p.Nw), k => HayaiPrep.PosEmbed(_posGrid!, _posSide, dim, k.Nh, k.Nw)).CopyTo(pos, 0);
            var arange = new long[p.VisTokens];
            for (int i = 0; i < arange.Length; i++) arange[i] = i;
            using var pixelsV = OrtValue.CreateTensorValueFromMemory(pixels, [1, nKeep, HayaiPrep.PatchDim]);
            using var posV = OrtValue.CreateTensorValueFromMemory(pos, [1, nKeep, dim]);
            using var shapesV = OrtValue.CreateTensorValueFromMemory(new long[] { p.Nh, p.Nw }, [1, 2]);
            using var bosV = OrtValue.CreateTensorValueFromMemory(new long[] { Bos }, [1, 1]);
            using var arangeV = OrtValue.CreateTensorValueFromMemory(arange, [arange.Length]);
            // CPU 고정 (GPU는 안 씀, 이유는 클래스 주석)
            using var outs = env.Get(PrefillFile, cpuOnly: true).Run(runOptions, PrefillInputs, [pixelsV, posV, shapesV, bosV, arangeV], PrefillOutputs);
            var logits = outs[0].GetTensorDataAsSpan<float>();
            first ??= new float[b * (vocab = logits.Length)];
            logits.CopyTo(first.AsSpan(j * vocab));
            ks[j] = outs[1].GetTensorDataAsSpan<float>().ToArray();
            vs[j] = outs[2].GetTensorDataAsSpan<float>().ToArray();
            outs[3].GetTensorDataAsSpan<long>().CopyTo(visValid.AsSpan(j * lVis));
        }

        // decode: 한 묶음으로. 길이가 다른 캐시를 가장 긴 것에 맞춰 합침
        var lengths = part.Select(p => p.VisTokens).ToArray();
        float[]? k = MergeCaches(ks, lengths, Layers, Heads, HeadDim), v = MergeCaches(vs, lengths, Layers, Heads, HeadDim);
        IDisposableReadOnlyCollection<OrtValue>? state = null;   // 앞 단계 출력 (점수 + 늘어난 캐시). 첫 단계 전엔 없고 합친 캐시 k·v를 씀
        var inCache = Enumerable.Range(0, b).ToArray();          // 캐시에 든 줄들 (조각 번호, 오름차순)
        try
        {
            var rows = Greedy(first!, b, (ids, active, step) =>
            {
                // past = 시각 토큰 + 이미 넣은 토큰 (시작 토큰 + 앞 단계들), 넣은 토큰 자리는 늘 1
                int n = active.Length, past = lVis + step;
                var mask = new long[n * past];
                for (int a = 0; a < n; a++)
                {
                    Array.Copy(visValid, active[a] * lVis, mask, a * past, lVis);
                    Array.Fill(mask, 1L, a * past + lVis, step);
                }
                // 끝난 줄은 캐시에서 걷어 내고 남은 줄만 돌림
                var keep = n == inCache.Length ? null : active.Select(i => Array.IndexOf(inCache, i)).ToArray();
                float[]? kNow = k, vNow = v;
                if (state != null && keep != null)
                {
                    kNow = KeepRows(state[1].GetTensorDataAsSpan<float>(), Layers, inCache.Length, keep);
                    vNow = KeepRows(state[2].GetTensorDataAsSpan<float>(), Layers, inCache.Length, keep);
                }
                else if (state == null && keep != null)
                {
                    kNow = KeepRows(k, Layers, inCache.Length, keep);
                    vNow = KeepRows(v, Layers, inCache.Length, keep);
                }
                else if (state != null) kNow = vNow = null;   // 줄이 안 줄었으면 앞 단계 출력을 그대로 넣음 (복사 없음)
                inCache = active;

                long[] shape = [Layers, n, Heads, past, HeadDim];
                using var idsV = OrtValue.CreateTensorValueFromMemory(ids, [n, 1]);
                using var maskV = OrtValue.CreateTensorValueFromMemory(mask, [n, past]);
                using var stepV = OrtValue.CreateTensorValueFromMemory(new long[] { step }, [1]);
                using var kV = kNow == null ? null : OrtValue.CreateTensorValueFromMemory(kNow, shape);
                using var vV = vNow == null ? null : OrtValue.CreateTensorValueFromMemory(vNow, shape);
                var prev = state;
                state = env.Get(DecodeFile, cpuOnly: true).Run(runOptions, DecodeInputs, [idsV, maskV, stepV, kV ?? prev![1], vV ?? prev![2]], DecodeOutputs);
                prev?.Dispose();
                k = v = null;   // 합친 캐시는 첫 단계에서만 씀
                return state[0].GetTensorDataAsSpan<float>().ToArray();
            });

            // 깨진 바이트(U+FFFD)는 지움 (번역기에 안 보냄)
            return rows.Select(r => _tokenizer!.Decode(r).Replace("\uFFFD", "").Trim()).ToArray();
        }
        finally
        {
            state?.Dispose();
        }
    }
}
