using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>그림 없이 지문을 손으로 만드는 도우미 — 맞대기·색인·계획 시험이 "어느 쪽과 어느 쪽이 같은가"를 마음대로 짤 수 있게.</summary>
internal static class HashTestHelpers
{
    /// <summary>번호마다 전혀 다른 그림 쪽(거리 0.5쯤). edit를 주면 같은 그림을 조금 고친 판이다(고친 칸이 cells개 — 번역·검열처럼 좁은 자리만 다르다).
    /// half로 고칠 자리를 위쪽 절반(1)이나 아래쪽 절반(2)으로 몰 수 있다(서로 다른 절반을 고친 두 판은 고친 만큼씩 더해져 멀어진다).</summary>
    public static PageHash Picture(int id, int edit = 0, int cells = 6, int half = 0)
    {
        var fine = new byte[17 * 17];
        new Random(id * 9973 + 1).NextBytes(fine);
        if (edit != 0)
        {
            var rnd = new Random(edit * 7919 + id);
            for (int i = 0; i < cells; i++)
            {
                int row = half == 0 ? rnd.Next(17) : half == 1 ? rnd.Next(8) : 9 + rnd.Next(8);
                fine[row * 17 + rnd.Next(17)] = (byte)rnd.Next(256);
            }
        }
        var coarse = new byte[9 * 9];
        new Random(id * 31 + 2).NextBytes(coarse);   // 거친 지문은 고친 판에서도 그대로다
        return PageHash.FromGrids(fine, coarse, 1200, 1700);
    }

    /// <summary>크기만 다른 같은 그림(해상도가 다른 판).</summary>
    public static PageHash Sized(PageHash page, int width, int height) =>
        new(page.Bits, page.Mask, page.CoarseH, page.CoarseV, width, height);

    /// <summary>빈 쪽(백지).</summary>
    public static PageHash Blank() => PageHash.FromGrids(new byte[17 * 17], new byte[9 * 9], 1200, 1700);

    /// <summary>번호들로 그림 쪽의 줄을 만든다.</summary>
    public static List<PageHash> Pictures(params int[] ids) => [.. ids.Select(id => Picture(id))];

    /// <summary>번호 범위로 그림 쪽의 줄을 만든다.</summary>
    public static List<PageHash> Pictures(Range ids)
    {
        var (start, length) = ids.GetOffsetAndLength(int.MaxValue);
        return [.. Enumerable.Range(start, length).Select(id => Picture(id))];
    }
}
