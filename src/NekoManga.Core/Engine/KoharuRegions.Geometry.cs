// Carrot Manga Translator(GPL-3.0, 377709c)의 src/main/textDetection/hayaiRegionGeometry.ts를 옮김 — 마스크·상자 도우미
namespace NekoManga.Core.Engine;

/// <summary>쪽 격자 마스크(0/1)를 단 감지 하나 — 바꿀 때는 새 객체 (원본도 펼쳐 복사함)</summary>
internal sealed class MaskDetection
{
    public required KoharuDetection Detection { get; init; }
    public required string DetectionId { get; init; }
    public required byte[] Mask { get; init; }
    public required int MaskWidth { get; init; }
    public required int MaskHeight { get; init; }
    public required int PageWidth { get; init; }
    public required int PageHeight { get; init; }
    public required int MaskArea { get; init; }
    public required double[] MaskBox { get; init; }
    public required double[] Centroid { get; init; }

    /// <summary>입력: 새 마스크와 그 격자 상자 / 반환: 넓이·쪽 상자·무게중심을 다시 센 새 감지</summary>
    public MaskDetection Rebuilt(byte[] mask, double[] gridBox) => new()
    {
        Detection = Detection,
        DetectionId = DetectionId,
        Mask = mask,
        MaskWidth = MaskWidth,
        MaskHeight = MaskHeight,
        PageWidth = PageWidth,
        PageHeight = PageHeight,
        MaskArea = KoharuRegions.CountMaskPixels(mask),
        MaskBox = KoharuRegions.GridBoxToPageBox(gridBox, MaskWidth, MaskHeight, PageWidth, PageHeight),
        Centroid = KoharuRegions.MaskCentroid(mask, MaskWidth, MaskHeight, PageWidth, PageHeight),
    };
}

/// <summary>짓는 중인 영역 (원본 MutableRegion)</summary>
internal sealed class MutableRegion
{
    public required string Kind;
    public required double[] Bbox;
    public required double DetectorConfidence;
    public required List<string> SourceDetectionIds;
    public required List<byte[]> SourceMasks;
    public required byte[] ProtectedMask;
    public required double[] Centroid;
    public required int MaskArea;
    public required List<string> OwnershipKeys;
    public required List<double[]> RecognitionBboxes;
}

/// <summary>묶음 찾기 (뿌리는 늘 작은 번호)</summary>
internal sealed class DisjointSet
{
    private readonly int[] _parents;

    public DisjointSet(int size) => _parents = Enumerable.Range(0, size).ToArray();

    public int Find(int value)
    {
        int parent = _parents[value];
        if (parent != value) _parents[value] = Find(parent);
        return _parents[value];
    }

    public void Union(int first, int second)
    {
        int left = Find(first), right = Find(second);
        if (left != right) _parents[Math.Max(left, right)] = Math.Min(left, right);
    }
}

internal static partial class KoharuRegions
{
    /// <summary>subject 마스크가 container 마스크 안에 든 비율</summary>
    internal static double MaskContainment(MaskDetection subject, MaskDetection container) =>
        (double)MaskIntersection(subject, container) / Math.Max(1, subject.MaskArea);

    internal static int MaskIntersection(MaskDetection first, MaskDetection second)
    {
        int count = 0;
        for (int i = 0; i < first.Mask.Length; i++)
            if (first.Mask[i] != 0 && second.Mask[i] != 0) count++;
        return count;
    }

    /// <summary>subject 상자의 가운데가 container 마스크 안인지</summary>
    internal static bool CenterInMask(MaskDetection container, double[] subjectBox)
    {
        double x = (subjectBox[0] + subjectBox[2]) / 2;
        double y = (subjectBox[1] + subjectBox[3]) / 2;
        int maskX = (int)Math.Max(0, Math.Min(container.MaskWidth - 1, Math.Floor(x / container.PageWidth * container.MaskWidth)));
        int maskY = (int)Math.Max(0, Math.Min(container.MaskHeight - 1, Math.Floor(y / container.PageHeight * container.MaskHeight)));
        return container.Mask[maskY * container.MaskWidth + maskX] != 0;
    }

    /// <summary>마스크를 덮는 격자 상자 [x1,y1,x2,y2), 비었으면 null</summary>
    internal static double[]? FindMaskBox(byte[] mask, int width, int height)
    {
        int left = width, top = height, right = -1, bottom = -1;
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0) continue;
            int x = i % width, y = i / width;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x);
            bottom = Math.Max(bottom, y);
        }
        return right < left ? null : [left, top, right + 1, bottom + 1];
    }

    internal static double[] GridBoxToPageBox(double[] box, int maskWidth, int maskHeight, int width, int height) =>
    [
        box[0] / maskWidth * width,
        box[1] / maskHeight * height,
        box[2] / maskWidth * width,
        box[3] / maskHeight * height,
    ];

    /// <summary>마스크 칸 중심들의 평균을 쪽 좌표로</summary>
    internal static double[] MaskCentroid(byte[] mask, int maskWidth, int maskHeight, int width, int height)
    {
        double sumX = 0, sumY = 0;
        int count = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0) continue;
            sumX += i % maskWidth;
            sumY += i / maskWidth;
            count++;
        }
        return
        [
            (sumX / Math.Max(1, count) + 0.5) / maskWidth * width,
            (sumY / Math.Max(1, count) + 0.5) / maskHeight * height,
        ];
    }

    internal static byte[] UnionMasks(IReadOnlyList<byte[]> masks)
    {
        var output = new byte[masks.Count > 0 ? masks[0].Length : 0];
        foreach (var mask in masks)
            for (int i = 0; i < output.Length; i++)
                if (mask[i] != 0) output[i] = 1;
        return output;
    }

    /// <summary>8이웃으로 iterations번 불림</summary>
    internal static byte[] DilateMask(byte[] mask, int width, int height, int iterations)
    {
        var current = mask;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            var next = (byte[])current.Clone();
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    if (current[y * width + x] == 0) continue;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int px = x + dx, py = y + dy;
                            if (px >= 0 && py >= 0 && px < width && py < height) next[py * width + px] = 1;
                        }
                }
            current = next;
        }
        return current;
    }

    internal static double BoxIntersection(double[] first, double[] second) =>
        Math.Max(0, Math.Min(first[2], second[2]) - Math.Max(first[0], second[0])) *
        Math.Max(0, Math.Min(first[3], second[3]) - Math.Max(first[1], second[1]));

    internal static double BoxIntersectionOverSubject(double[] subject, double[] container) =>
        BoxIntersection(subject, container) / Math.Max(1, BoxArea(subject));

    internal static double BboxIou(double[] first, double[] second)
    {
        double intersection = BoxIntersection(first, second);
        return intersection / Math.Max(1, BoxArea(first) + BoxArea(second) - intersection);
    }

    internal static double BoxArea(double[] box) => Math.Max(0, box[2] - box[0]) * Math.Max(0, box[3] - box[1]);

    /// <summary>쪽 상자의 넓이를 그 감지의 격자 칸 수로</summary>
    internal static double BoxAreaInGrid(double[] box, MaskDetection detection, int width, int height) =>
        BoxArea(box) * ((double)detection.MaskWidth / width) * ((double)detection.MaskHeight / height);

    internal static double[] UnionBoxes(IReadOnlyList<double[]> boxes) =>
    [
        boxes.Min(b => b[0]),
        boxes.Min(b => b[1]),
        boxes.Max(b => b[2]),
        boxes.Max(b => b[3]),
    ];

    internal static double[] PadBox(double[] box, int width, int height, double padding) =>
    [
        Math.Max(0, box[0] - padding),
        Math.Max(0, box[1] - padding),
        Math.Min(width, box[2] + padding),
        Math.Min(height, box[3] + padding),
    ];

    internal static double AxisGap(double firstLow, double firstHigh, double secondLow, double secondHigh) =>
        Math.Max(0, Math.Max(firstLow, secondLow) - Math.Min(firstHigh, secondHigh));

    /// <summary>한 축의 겹친 길이를 짧은 쪽 길이로 나눈 것</summary>
    internal static double AxisOverlap(double firstLow, double firstHigh, double secondLow, double secondHigh)
    {
        double overlap = Math.Max(0, Math.Min(firstHigh, secondHigh) - Math.Max(firstLow, secondLow));
        return overlap / Math.Max(1, Math.Min(firstHigh - firstLow, secondHigh - secondLow));
    }

    internal static bool PointInBox(double x, double y, double[] box) => x >= box[0] && y >= box[1] && x < box[2] && y < box[3];

    /// <summary>앞에서부터 다른 첫 값으로 견줌</summary>
    internal static int CompareTuple(double[] left, double[] right)
    {
        for (int i = 0; i < left.Length; i++)
            if (left[i] != right[i]) return left[i] < right[i] ? -1 : 1;
        return 0;
    }

    internal static int CountMaskPixels(byte[] mask)
    {
        int sum = 0;
        foreach (var v in mask) if (v != 0) sum++;
        return sum;
    }

    /// <summary>한 축의 줄마다 칸 수 (axis 0 = 열, 1 = 행)</summary>
    internal static int[] MaskAxisAreas(byte[] mask, int width, int height, int axis)
    {
        var areas = new int[axis == 0 ? width : height];
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0) continue;
            areas[axis == 0 ? i % width : i / width]++;
        }
        return areas;
    }

    /// <summary>한 축에서 before 이하(keepLow) 또는 after 이상만 남긴 마스크</summary>
    internal static byte[] KeepMaskAxisSide(byte[] mask, int width, int axis, int before, int after, bool keepLow)
    {
        var output = new byte[mask.Length];
        for (int i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0) continue;
            int coordinate = axis == 0 ? i % width : i / width;
            if (keepLow ? coordinate <= before : coordinate >= after) output[i] = 1;
        }
        return output;
    }
}
