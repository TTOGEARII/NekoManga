using System.Numerics;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>쪽 그림 하나의 지문과 "같은 그림인가" 판정</summary>
/// <remarks>
/// 그림을 17×17로 줄여 옆 칸·아래 칸과의 밝기 차를 봄 (가로 16×16 + 세로 16×16 = 512자리).
/// 자리마다 방향(왼쪽·위가 더 밝은가)과 뚜렷함(차의 크기 ≥ FlatLevel)을 한 비트씩 가짐.
/// 번역 글자·모자이크·막대는 좁은 자리만 바꾸고, 다른 그림은 뚜렷한 자리부터 다름.
/// 상수를 바꾸면 Signature가 바뀌어 옛 캐시가 버려짐
/// </remarks>
public sealed class PageHash
{
    /// <summary>한 방향의 자리 수 (격자는 17×17)</summary>
    public const int Grid = 16;
    /// <summary>지문의 64비트 낱말 수 (512비트)</summary>
    public const int Words = 8;
    /// <summary>옆 칸과의 밝기 차(0~255)가 이보다 작으면 밋밋한 자리 (견주지 않음)</summary>
    public const int FlatLevel = 6;
    /// <summary>뚜렷한 자리가 이 이하면 빈 쪽 (백지·검은 쪽)</summary>
    public const int BlankBits = 8;
    /// <summary>두 쪽이 함께 뚜렷한 자리가 이만큼은 있어야 그 짝을 '그림 쪽끼리의 짝'(증거)으로 셈</summary>
    public const int MinEvidenceBits = 48;
    /// <summary>같은 그림으로 보는 거리의 한도</summary>
    public const double MaxDistance = 0.12;

    /// <summary>지문을 만드는 방식의 이름 (캐시가 판을 가림)</summary>
    public static readonly string Signature = $"grid17/coarse9/flat{FlatLevel}/jpeg4-else-full/v1";

    /// <summary>방향 비트 (뚜렷한 자리만, 밋밋한 자리는 0). 자리 = 가로 차는 행×16+열, 세로 차는 256+행×16+열</summary>
    public ulong[] Bits { get; }
    /// <summary>뚜렷한 자리</summary>
    public ulong[] Mask { get; }
    /// <summary>색인용 거친 지문: 9×9 격자의 가로 차가 뚜렷이 양(왼쪽이 밝음)인 자리 (행×8+열)</summary>
    public ulong CoarseH { get; }
    /// <summary>색인용 거친 지문: 세로 차가 뚜렷이 양(위가 밝음)인 자리</summary>
    public ulong CoarseV { get; }
    /// <summary>그림의 가로 (원래 크기)</summary>
    public int Width { get; }
    /// <summary>그림의 세로</summary>
    public int Height { get; }
    /// <summary>뚜렷한 자리 수</summary>
    public int Info { get; }
    /// <summary>빈 쪽인지 (빈 쪽끼리는 같은 것으로 치고, 그림 쪽과는 다름)</summary>
    public bool IsBlank => Info <= BlankBits;

    /// <summary>지문을 값으로 만듦 (캐시가 되살릴 때도 씀)</summary>
    internal PageHash(ulong[] bits, ulong[] mask, ulong coarseH, ulong coarseV, int width, int height)
    {
        Bits = bits;
        Mask = mask;
        CoarseH = coarseH;
        CoarseV = coarseV;
        Width = width;
        Height = height;
        int info = 0;
        foreach (var w in mask) info += BitOperations.PopCount(w);
        Info = info;
    }

    /// <summary>쪽 그림 파일의 지문을 뽑음</summary>
    /// <returns>지문. 못 읽으면 null</returns>
    public static PageHash? Read(string path)
    {
        using var gray = ImgIo.ReadGray(path, out int width, out int height);
        return Compute(gray, width, height);
    }

    /// <summary>회색조 그림의 지문을 뽑음</summary>
    /// <param name="gray">회색조 그림 (줄여 읽은 것이어도 됨)</param>
    /// <param name="width">그림의 원래 가로 (지문에 적어 둠)</param>
    /// <param name="height">그림의 원래 세로</param>
    /// <returns>지문. 빈 그림이면 null</returns>
    public static PageHash? Compute(Mat gray, int width, int height)
    {
        if (gray.Empty()) return null;
        // 8비트 한 채널이 아니면(색·16비트로 읽힌 그림) 맞춰 바꿈
        using var plain = new Mat();
        if (gray.Type() != MatType.CV_8UC1)
        {
            using var one = new Mat();
            if (gray.Channels() == 1) gray.CopyTo(one);
            else Cv2.CvtColor(gray, one, gray.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
            one.ConvertTo(plain, MatType.CV_8UC1, one.Depth() == MatType.CV_16U ? 1 / 257.0 : 1);
            gray = plain;
        }
        using var fine = new Mat();
        using var coarse = new Mat();
        Cv2.Resize(gray, fine, new Size(Grid + 1, Grid + 1), 0, 0, InterpolationFlags.Area);
        Cv2.Resize(gray, coarse, new Size(9, 9), 0, 0, InterpolationFlags.Area);
        if (!fine.GetArray(out byte[] f) || !coarse.GetArray(out byte[] c)) return null;
        return FromGrids(f, c, width, height);
    }

    /// <summary>줄인 격자에서 지문을 만듦 (순수 함수)</summary>
    /// <param name="fine">17×17 밝기 (행 우선)</param>
    /// <param name="coarse">9×9 밝기 (행 우선)</param>
    /// <returns>지문</returns>
    public static PageHash FromGrids(ReadOnlySpan<byte> fine, ReadOnlySpan<byte> coarse, int width, int height)
    {
        const int row = Grid + 1;
        var bits = new ulong[Words];
        var mask = new ulong[Words];
        for (int y = 0; y < Grid; y++)
            for (int x = 0; x < Grid; x++)
            {
                int here = fine[y * row + x];
                Put(bits, mask, y * Grid + x, here - fine[y * row + x + 1]);                    // 옆 칸과의 차
                Put(bits, mask, Grid * Grid + y * Grid + x, here - fine[(y + 1) * row + x]);    // 아래 칸과의 차
            }
        ulong coarseH = 0, coarseV = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                int here = coarse[y * 9 + x];
                if (here - coarse[y * 9 + x + 1] >= FlatLevel) coarseH |= 1UL << (y * 8 + x);
                if (here - coarse[(y + 1) * 9 + x] >= FlatLevel) coarseV |= 1UL << (y * 8 + x);
            }
        return new PageHash(bits, mask, coarseH, coarseV, width, height);
    }

    /// <summary>자리 하나의 비트를 넣음 (차가 밋밋하면 안 넣음)</summary>
    private static void Put(ulong[] bits, ulong[] mask, int at, int difference)
    {
        if (Math.Abs(difference) < FlatLevel) return;
        mask[at >> 6] |= 1UL << (at & 63);
        if (difference > 0) bits[at >> 6] |= 1UL << (at & 63);
    }

    /// <summary>두 지문의 자리를 셈</summary>
    /// <returns>Common = 둘 다 뚜렷한 자리, Diff = 그 가운데 방향이 다른 자리, Union = 한쪽이라도 뚜렷한 자리</returns>
    public static (int Common, int Diff, int Union) Compare(PageHash a, PageHash b)
    {
        int common = 0, diff = 0, union = 0;
        for (int w = 0; w < Words; w++)
        {
            ulong both = a.Mask[w] & b.Mask[w];
            common += BitOperations.PopCount(both);
            diff += BitOperations.PopCount((a.Bits[w] ^ b.Bits[w]) & both);
            union += BitOperations.PopCount(a.Mask[w] | b.Mask[w]);
        }
        return (common, diff, union);
    }

    /// <summary>두 쪽의 거리 (0 = 같음, 0.5쯤 = 서로 다른 그림)</summary>
    /// <remarks>방향이 다른 자리는 1, 한쪽만 뚜렷한 자리는 0.5로 쳐서 한쪽이라도 뚜렷한 자리 수로 나눔.
    /// 한쪽만 뚜렷한 자리를 안 세면 칸 틀만 같은 다른 쪽이 같다고 나옴 (틀의 선은 방향까지 같음)</remarks>
    public static double Distance(PageHash a, PageHash b)
    {
        var (common, diff, union) = Compare(a, b);
        return union == 0 ? 0 : (diff + 0.5 * (union - common)) / union;
    }

    /// <summary>같은 그림인지</summary>
    /// <returns>거리가 한도 이하면 true. 빈 쪽은 빈 쪽하고만 같음</returns>
    public static bool Same(PageHash a, PageHash b) =>
        a.IsBlank || b.IsBlank ? a.IsBlank && b.IsBlank : Distance(a, b) <= MaxDistance;

    /// <summary>그 짝이 증거가 되는지 (둘 다 그림 쪽이고 함께 뚜렷한 자리가 넉넉함)</summary>
    public static bool IsEvidence(PageHash a, PageHash b) =>
        !a.IsBlank && !b.IsBlank && Compare(a, b).Common >= MinEvidenceBits;
}
