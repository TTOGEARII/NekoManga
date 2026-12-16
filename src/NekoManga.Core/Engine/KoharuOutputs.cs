// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/bubbleLayout/outputs.ts를 옮김
namespace NekoManga.Core.Engine;

/// <summary>Koharu 인스턴스 마스크 — 쪽 비율 격자(긴 변 480)의 logit, 0보다 크면 안</summary>
internal sealed class KoharuMask
{
    public required float[] Logits;
    public required int Width;
    public required int Height;
}

/// <summary>Koharu 감지 하나 (라벨 0 text · 1 onomatopoeia · 2 bubble · 3 panel, 상자는 쪽 픽셀 x1,y1,x2,y2)</summary>
internal sealed class KoharuDetection
{
    public int LabelId;
    public double[] Box = [];
    public double Score;
    public KoharuMask Mask = null!;
}

/// <summary>Koharu 출력(dets·labels·masks) 해석 — 문턱·라벨별 겹침 거르기·효과음 합치기·마스크 다듬기</summary>
internal static class KoharuOutputs
{
    /// <summary>쿼리 수</summary>
    public const int Queries = 300;

    /// <summary>마스크 한 변</summary>
    public const int MaskSize = 480;

    /// <summary>라벨별 점수 문턱 (넘어야 남음) — Koharu 앱 기본값</summary>
    public static readonly double[] Thresholds = [0.25, 0.4, 0.4, 0.4];

    private const int LogitClasses = 5;

    /// <summary>출력 텐서를 감지 목록으로</summary>
    /// <param name="dets">[1,300,4] 정규화 cx,cy,w,h (긴 변 기준)</param>
    /// <param name="labels">[1,300,5] 라벨 logit (다섯째는 안 씀)</param>
    /// <param name="masks">[1,N,480,480] 마스크 logit — N은 queries 수, queries가 null이면 300</param>
    /// <param name="queries">마스크 면이 가리키는 쿼리 번호(늘어나는 차례), 조밀하면 null</param>
    /// <param name="imageWidth">쪽 폭</param>
    /// <param name="imageHeight">쪽 높이</param>
    /// <returns>점수 내림 차례의 감지 (효과음은 합친 뒤)</returns>
    internal static List<KoharuDetection> Parse(ReadOnlySpan<float> dets, ReadOnlySpan<float> labels, ReadOnlySpan<float> masks,
        IReadOnlyList<long>? queries, int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0) throw Bad("image size");   // loc:none
        if (dets.Length != Queries * 4) throw Bad($"dets length {dets.Length}");   // loc:none
        if (labels.Length != Queries * LogitClasses) throw Bad($"labels length {labels.Length}");   // loc:none
        var planes = PlaneIndices(queries);
        int planeCount = planes?.Count ?? Queries;
        if (masks.Length != (long)planeCount * MaskSize * MaskSize) throw Bad($"masks length {masks.Length}");   // loc:none

        // 라벨 칸을 점수 내림으로 (안정 정렬), 앞 160칸만
        var ranked = new List<(int Slot, double Score)>(labels.Length);
        for (int slot = 0; slot < labels.Length; slot++)
        {
            double score = Sigmoid(labels[slot]);
            if (double.IsFinite(score)) ranked.Add((slot, score));
        }
        var top = ranked.OrderByDescending(e => e.Score).Take(160);

        // 쿼리마다 하나 (text가 넘으면 text가 이김) — 처음 넣은 차례를 지킴
        var order = new List<int>();
        var found = new Dictionary<int, KoharuDetection>();
        foreach (var (slot, score) in top)
        {
            int labelId = slot % LogitClasses;
            // 안 쓰는 다섯째 칸·문턱 이하면 넘김
            if (labelId > 3 || score <= Thresholds[labelId]) continue;
            int query = slot / LogitClasses;
            // 이미 있는 쿼리는 text일 때만 바꿈
            if (found.ContainsKey(query) && labelId != 0) continue;
            var box = Cxcywh(dets, query, imageWidth, imageHeight);
            if (box == null) continue;
            if (!found.ContainsKey(query)) order.Add(query);
            found[query] = new KoharuDetection { LabelId = labelId, Box = box, Score = score };
        }

        // 같은 라벨끼리 겹친 것 지우기 (효과음은 빼고), 남긴 것은 마스크를 옮겨 다듬음
        var kept = new List<KoharuDetection>();
        foreach (int query in order.OrderByDescending(q => found[q].Score))
        {
            var d = found[query];
            if (d.LabelId != 1 && kept.Any(other => other.LabelId == d.LabelId && Suppressed(d, other))) continue;
            int plane = planes == null ? query : planes.TryGetValue(query, out var p) ? p : throw Bad("selected mask is missing");   // loc:none
            d.Mask = CopyInstanceMask(masks, plane, imageWidth, imageHeight);
            if (d.LabelId < 2) ClipLetteringMask(d.Mask, d.Box, imageWidth, imageHeight);
            kept.Add(d);
        }
        var detections = MergeSoundEffects(kept);
        AssignSharedLetteringPixels(detections);
        return detections;
    }

    /// <summary>같은 라벨의 앞선 감지가 이것을 지우는지 (IoU ≥ 0.5, text는 포함 ≥ 0.8도)</summary>
    private static bool Suppressed(KoharuDetection d, KoharuDetection other)
    {
        var (iou, nested) = Overlap(d.Box, other.Box);
        return iou >= 0.5 || (d.LabelId == 0 && nested >= 0.8);
    }

    /// <summary>queries 텐서를 쿼리 → 면 번호로 (늘어나는 0~299여야 함), 없으면 null</summary>
    private static Dictionary<long, int>? PlaneIndices(IReadOnlyList<long>? queries)
    {
        if (queries == null) return null;
        var result = new Dictionary<long, int>();
        long previous = -1;
        for (int i = 0; i < queries.Count; i++)
        {
            long id = queries[i];
            if (id <= previous || id >= Queries) throw Bad("invalid mask index");   // loc:none
            result[id] = i;
            previous = id;
        }
        return result;
    }

    /// <summary>정규화 cx,cy,w,h를 쪽 픽셀 상자로 (쪽 안으로 자름), 넓이가 없으면 null</summary>
    private static double[]? Cxcywh(ReadOnlySpan<float> dets, int index, int width, int height)
    {
        int offset = index * 4;
        double cx = dets[offset], cy = dets[offset + 1], w = dets[offset + 2], h = dets[offset + 3];
        if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0) return null;
        double side = Math.Max(width, height);
        double[] box =
        [
            Math.Clamp((cx - w / 2) * side, 0, width),
            Math.Clamp((cy - h / 2) * side, 0, height),
            Math.Clamp((cx + w / 2) * side, 0, width),
            Math.Clamp((cy + h / 2) * side, 0, height),
        ];
        return box[2] > box[0] && box[3] > box[1] ? box : null;
    }

    /// <summary>480 격자 면 하나를 쪽 비율 격자로 쌍선형 옮김 (레터박스 뗌)</summary>
    private static KoharuMask CopyInstanceMask(ReadOnlySpan<float> masks, int index, int imageWidth, int imageHeight)
    {
        const int size = MaskSize;
        double scale = (double)size / Math.Max(imageWidth, imageHeight);
        double extentX = imageWidth * scale, extentY = imageHeight * scale;
        int width = Math.Max(1, (int)KoharuPrep.JsRound(extentX)), height = Math.Max(1, (int)KoharuPrep.JsRound(extentY));
        int offset = index * size * size;
        var logits = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            double sy = Math.Max(0, (y + 0.5) * extentY / height - 0.5);
            int top = (int)Math.Floor(sy), bottom = Math.Min(size - 1, top + 1);
            double fy = sy - top;
            for (int x = 0; x < width; x++)
            {
                double sx = Math.Max(0, (x + 0.5) * extentX / width - 0.5);
                int left = (int)Math.Floor(sx), right = Math.Min(size - 1, left + 1);
                double fx = sx - left;
                int row = offset + top * size, next = offset + bottom * size;
                double value = ((double)masks[row + left] * (1 - fx) + (double)masks[row + right] * fx) * (1 - fy)
                    + ((double)masks[next + left] * (1 - fx) + (double)masks[next + right] * fx) * fy;
                if (!double.IsFinite(value)) throw Bad("non-finite mask value");   // loc:none
                logits[y * width + x] = (float)value;
            }
        }
        return new KoharuMask { Logits = logits, Width = width, Height = height };
    }

    /// <summary>글자(text·효과음) 마스크를 상자 둘레로 자름 — 얇은 축으로 reach, 긴 축으로는 상자의 얇은 길이만큼</summary>
    private static void ClipLetteringMask(KoharuMask mask, double[] box, int pageWidth, int pageHeight)
    {
        double width = box[2] - box[0], height = box[3] - box[1];
        double reach = Math.Max(1, Math.Min(127, KoharuPrep.JsRound(6.0 * Math.Max(pageWidth, pageHeight) / 1024)));
        double across = height >= width ? reach : height;
        double down = height >= width ? width : reach;
        double x1 = (box[0] - across) * mask.Width / pageWidth;
        double x2 = (box[2] + across) * mask.Width / pageWidth;
        double y1 = (box[1] - down) * mask.Height / pageHeight;
        double y2 = (box[3] + down) * mask.Height / pageHeight;
        for (int y = 0; y < mask.Height; y++)
            for (int x = 0; x < mask.Width; x++)
                if (y + 0.5 < y1 || y + 0.5 >= y2 || x + 0.5 < x1 || x + 0.5 >= x2)
                {
                    int i = y * mask.Width + x;
                    mask.Logits[i] = Math.Min(mask.Logits[i], -1f);
                }
    }

    /// <summary>작은 글자가 큰 글자와 겹친 픽셀을 가짐 (큰 쪽의 그 칸 logit을 뒤집음)</summary>
    private static void AssignSharedLetteringPixels(List<KoharuDetection> detections)
    {
        var lettering = detections.Where(d => d.LabelId < 2).OrderBy(d => BoxArea(d.Box)).ToList();
        if (lettering.Count < 2) return;
        var claimed = new bool[lettering[0].Mask.Logits.Length];
        foreach (var d in lettering)
        {
            var logits = d.Mask.Logits;
            for (int i = 0; i < claimed.Length; i++)
            {
                if (logits[i] <= 0) continue;
                if (claimed[i]) logits[i] = -logits[i];
                else claimed[i] = true;
            }
        }
    }

    private static double BoxArea(double[] box) => (box[2] - box[0]) * (box[3] - box[1]);

    /// <summary>두 상자의 IoU와 작은 쪽 기준 포함</summary>
    private static (double Iou, double Nested) Overlap(double[] a, double[] b)
    {
        double both = Math.Max(0, Math.Min(a[2], b[2]) - Math.Max(a[0], b[0])) * Math.Max(0, Math.Min(a[3], b[3]) - Math.Max(a[1], b[1]));
        double left = BoxArea(a), right = BoxArea(b);
        return (both / (left + right - both), both / Math.Min(left, right));
    }

    /// <summary>겹친 효과음 합치기 — 상자가 겹치고(IoU ≥ 0.5 또는 포함 ≥ 0.8) 양의 마스크가 작은 쪽의 절반 이상 겹칠 때만, 더 안 합쳐질 때까지</summary>
    /// <returns>효과음 아닌 것 + 합친 효과음, 점수 내림</returns>
    private static List<KoharuDetection> MergeSoundEffects(List<KoharuDetection> detections)
    {
        var effects = detections.Where(d => d.LabelId == 1).ToList();
        int previousCount;
        do
        {
            previousCount = effects.Count;
            var merged = new List<KoharuDetection>();
            foreach (var effect in effects.OrderByDescending(e => e.Score).ToList())
            {
                var target = merged.FirstOrDefault(other => ShouldMerge(other, effect));
                if (target == null)
                {
                    merged.Add(effect);
                    continue;
                }
                double[] a = target.Box, b = effect.Box;
                target.Score = (target.Score * BoxArea(a) + effect.Score * BoxArea(b)) / (BoxArea(a) + BoxArea(b));
                target.Box = [Math.Min(a[0], b[0]), Math.Min(a[1], b[1]), Math.Max(a[2], b[2]), Math.Max(a[3], b[3])];
                var mask = target.Mask.Logits;
                var addition = effect.Mask.Logits;
                for (int i = 0; i < mask.Length; i++) mask[i] = Math.Max(mask[i], addition[i]);
            }
            effects = merged;
        } while (effects.Count < previousCount);
        return detections.Where(d => d.LabelId != 1).Concat(effects).OrderByDescending(d => d.Score).ToList();
    }

    /// <summary>앞서 남긴 효과음(other)과 이 효과음이 합쳐지는지</summary>
    private static bool ShouldMerge(KoharuDetection other, KoharuDetection effect)
    {
        var (iou, nested) = Overlap(other.Box, effect.Box);
        if (iou < 0.5 && nested < 0.8) return false;
        float[] a = other.Mask.Logits, b = effect.Mask.Logits;
        int both = 0, left = 0, right = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] > 0) left++;
            if (b[i] > 0) right++;
            if (a[i] > 0 && b[i] > 0) both++;
        }
        return both > 0 && both >= Math.Min(left, right) / 2.0;
    }

    /// <summary>logit → 확률 (유한하지 않으면 NaN)</summary>
    private static double Sigmoid(double value)
    {
        if (!double.IsFinite(value)) return double.NaN;
        return value >= 0 ? 1 / (1 + Math.Exp(-value)) : Math.Exp(value) / (1 + Math.Exp(value));
    }

    private static InvalidDataException Bad(string detail) => new(Loc.F($"Koharu 출력이 올바르지 않다냥: {detail}"));
}
