using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>컬러 제목·그림 속 글을 그릴 때 쓸 단색 바탕 채널 고르기 — 글에 없는 채널이라야 바탕을 걷어도 글에 구멍이 안 남음</summary>
internal static class TitleMatte
{
    /// <summary>조각이 가장 덜 쓰는 바탕 채널 — 그 채널로 치우친 정도(c − 나머지 둘의 큰 쪽, 음수는 0)의 99번째 백분위가 가장 작은 것</summary>
    /// <param name="cropBgr">원문 조각 (BGR 8비트 3채널)</param>
    /// <returns>0=R 1=G 2=B (SfxDrawPlan.MatteChannel과 같은 번호), 같으면 초록·파랑·빨강 차례</returns>
    /// <exception cref="ArgumentException">조각이 BGR 8비트 3채널이 아님</exception>
    internal static unsafe int Channel(Mat cropBgr)
    {
        if (cropBgr.Type() != MatType.CV_8UC3) throw new ArgumentException("crop must be 8-bit BGR", nameof(cropBgr));   // loc:none
        int w = cropBgr.Cols, h = cropBgr.Rows;
        byte* data = cropBgr.DataPointer;
        long step = cropBgr.Step();

        // 채널(R·G·B)마다 치우친 정도별 픽셀 수
        var lean = new long[3 * 256];
        for (int y = 0; y < h; y++)
        {
            byte* p = data + y * step;
            for (int x = 0; x < w; x++, p += 3)
            {
                int b = p[0], g = p[1], r = p[2];
                lean[Math.Max(0, r - Math.Max(g, b))]++;
                lean[256 + Math.Max(0, g - Math.Max(r, b))]++;
                lean[512 + Math.Max(0, b - Math.Max(r, g))]++;
            }
        }
        // 1%까지는 튀는 픽셀로 치고 안 셈
        long rank = ((long)w * h * 99 + 99) / 100;
        int[] top = [ValueAtRank(lean, 0, rank), ValueAtRank(lean, 256, rank), ValueAtRank(lean, 512, rank)];
        return new[] { 1, 2, 0 }.OrderBy(c => top[c]).First();
    }

    /// <summary>히스토그램에서 작은 쪽부터 rank번째 픽셀의 값</summary>
    private static int ValueAtRank(long[] hist, int at, long rank)
    {
        long seen = 0;
        for (int v = 0; v < 256; v++)
        {
            seen += hist[at + v];
            if (seen >= rank) return v;
        }
        return 255;
    }
}
