namespace NekoManga.Core.Engine;

/// <summary>nar-small은 65자까지만 읽어서 긴 글을 줄 사이에서 갈라 읽음 (넘으면 글 전체가 깨짐)</summary>
internal static class NarSplit
{
    /// <summary>가르기 깊이 상한 (조각 하나가 많아야 16토막, 계속 넘치는 그림이 무한히 돌지 않게)</summary>
    public const int MaxDepth = 4;

    /// <summary>조각을 읽음. 넘쳤거나 깨졌고 가를 곳이 있으면 둘로 갈라 읽은 것을 차례대로 이음</summary>
    /// <param name="rgb">RGB 조각 (행 우선)</param>
    /// <param name="read">한 번 읽는 함수 (RGB, 너비, 높이) → (글, 넘침 = 65자 안에 끝 표시 없음)</param>
    /// <param name="depth">지금까지 가른 깊이</param>
    /// <returns>읽은 글 (가를 곳이 없거나 깊이를 다 쓰면 읽힌 그대로)</returns>
    public static string Read(byte[] rgb, int w, int h, Func<byte[], int, int, (string Text, bool Overflow)> read, int depth = 0)
    {
        var (text, overflow) = read(rgb, w, h);
        bool garbled = !overflow && Garbled(text);
        // 멀쩡히 읽힌 글(길이로만 가르면 새로 틀림)·깊이 초과·가를 곳 없음이면 그대로
        if (!(overflow || garbled) || depth >= MaxDepth || Find(rgb, w, h) is not { } parts) return text;
        var (first, second) = parts;
        string joined = Read(Cut(rgb, w, first), first.W, first.H, read, depth + 1) + Read(Cut(rgb, w, second), second.W, second.H, read, depth + 1);
        if (overflow) return joined;   // 넘친 판은 끝까지 안 읽힌 것이라 견줄 것 없이 버림
        // 가른 것은 나아졌을 때만 씀 (겹침이 안 줄었거나 글이 절반 넘게 사라졌으면 처음 것)
        var (was, wasRepeats) = CountRepeats(text);
        var (now, nowRepeats) = CountRepeats(joined);
        bool better = now * 2 >= was && (long)nowRepeats * was < (long)wasRepeats * now;
        return better ? joined : text;
    }

    /// <summary>읽힌 글이 깨졌는지 (글이 너무 많으면 모델이 글자를 겹쳐 냄)</summary>
    /// <returns>16자 넘는 글에서 앞 글자와 같은 글자가 12% 넘으면 true</returns>
    public static bool Garbled(string text)
    {
        var (letters, repeats) = CountRepeats(text);
        return letters >= 16 && repeats * 100 >= letters * 12;   // 짧은 글은 원래 겹치는 말이 많아 안 따짐
    }

    /// <summary>글자 수와 바로 앞 글자와 같은 글자의 수를 셈 (문장부호·늘인 소리 ー는 안 셈)</summary>
    /// <returns>(글자 수, 겹친 글자 수)</returns>
    private static (int Letters, int Repeats) CountRepeats(string text)
    {
        int letters = 0, repeats = 0;
        char previous = '\0';
        foreach (char c in text)
        {
            if (!char.IsLetterOrDigit(c) || c == 'ー') continue;
            letters++;
            if (c == previous) repeats++;
            previous = c;
        }
        return (letters, repeats);
    }

    /// <summary>RGB 그림에서 사각형을 잘라 냄</summary>
    /// <param name="rgb">RGB 그림 (행 우선)</param>
    /// <param name="w">그림 너비</param>
    /// <param name="r">잘라 낼 사각형</param>
    /// <returns>잘라 낸 RGB 바이트</returns>
    public static byte[] Cut(byte[] rgb, int w, (int X, int Y, int W, int H) r)
    {
        var cut = new byte[r.W * r.H * 3];
        for (int y = 0; y < r.H; y++)
            Buffer.BlockCopy(rgb, ((r.Y + y) * w + r.X) * 3, cut, y * r.W * 3, r.W * 3);
        return cut;
    }

    /// <summary>줄(기둥) 사이의 틈에서 조각을 둘로 가름 (틈은 그림만 보고 찾음)</summary>
    /// <returns>읽는 차례대로 (세로쓰기는 오른쪽 반 먼저, 가로쓰기는 위쪽 반 먼저). 가를 곳이 없으면 null</returns>
    public static ((int X, int Y, int W, int H) First, (int X, int Y, int W, int H) Second)? Find(byte[] rgb, int w, int h)
    {
        // 너무 작거나 밝기가 한 가지뿐이면 못 가름
        if (w < 8 || h < 8 || InkMask(rgb, w, h) is not { } ink) return null;
        DropLongStrokes(ink, w, h);
        var rows = new int[h];
        var cols = new int[w];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (ink[y * w + x]) { rows[y]++; cols[x]++; }
        // 띠: 글자 픽셀이 있는 자리. 행 기준은 가로쓰기의 줄, 열 기준은 세로쓰기의 기둥
        var rowBands = Bands(rows);
        var columnBands = Bands(cols);
        // 줄 = 좁은 틈으로만 떨어진 띠를 이은 것 (후리가나·가지런한 글자 칸은 틈이 좁아 이어짐)
        var lines = Merge(rowBands);
        var columns = Merge(columnBands);

        bool byColumns, glyphGaps = false;
        if (lines.Count >= 2 || columns.Count >= 2)
            // 줄이 둘 이상인 쪽이 줄 방향. 둘 다면 더 줄다운 쪽
            byColumns = columns.Count >= 2 && (lines.Count < 2 || LineLikeness(columns) > LineLikeness(lines));
        else if (w >= h ? columnBands.Count >= 2 : rowBands.Count >= 2)
        {
            // 줄이 하나뿐인 긴 글: 글자 사이에서 가름 (가로로 길면 가로 한 줄, 세로로 길면 기둥 하나)
            byColumns = w >= h;
            glyphGaps = true;
        }
        else return null;

        if (byColumns)
        {
            int cut = MiddleGap(glyphGaps ? columnBands : columns, w);
            var left = (0, 0, cut, h);
            var right = (cut, 0, w - cut, h);
            // 기둥이면 오른쪽부터, 가로 한 줄이면 왼쪽부터 (넓은 한 줄은 낱말 덩어리가 기둥처럼 보임)
            bool oneHorizontalLine = glyphGaps || (lines.Count <= 1 && w >= 4 * h);
            return oneHorizontalLine ? (left, right) : (right, left);
        }
        else
        {
            int cut = MiddleGap(glyphGaps ? rowBands : lines, h);
            return ((0, 0, w, cut), (0, cut, w, h - cut));
        }
    }

    /// <summary>좁은 틈(띠 굵기 가운뎃값의 1/4 미만)으로만 떨어진 띠들을 하나로 이음</summary>
    /// <returns>이은 띠들 (시작, 끝)</returns>
    private static List<(int Start, int End)> Merge(List<(int Start, int End)> bands)
    {
        var merged = new List<(int Start, int End)>();
        if (bands.Count == 0) return merged;
        var thickness = bands.Select(b => b.End - b.Start).Order().ToArray();
        double narrow = thickness[thickness.Length / 2] / 4.0;
        foreach (var band in bands)
        {
            if (merged.Count > 0 && band.Start - merged[^1].End < narrow) merged[^1] = (merged[^1].Start, band.End);
            else merged.Add(band);
        }
        return merged;
    }

    /// <summary>띠들이 얼마나 줄다운지 점수로 냄 (굵기에 견준 틈 넓이를 굵기의 들쭉날쭉함으로 깎음)</summary>
    /// <returns>클수록 줄다움</returns>
    private static double LineLikeness(List<(int Start, int End)> bands)
    {
        var gaps = Gaps(bands).Order().ToArray();
        var thickness = bands.Select(b => b.End - b.Start).Order().ToArray();
        double median = thickness[thickness.Length / 2];
        var deviation = thickness.Select(v => Math.Abs(v - median)).Order().ToArray();
        double spread = deviation[deviation.Length / 2] / median;
        return gaps[gaps.Length / 2] / median / (1 + 4 * spread);
    }

    /// <summary>글자 픽셀 표를 만듦 (Otsu로 밝기를 갈라 적은 쪽이 글자)</summary>
    /// <returns>글자 픽셀 표 (밝기가 한 가지뿐이면 null)</returns>
    private static bool[]? InkMask(byte[] rgb, int w, int h)
    {
        int n = w * h;
        var gray = new byte[n];
        var hist = new int[256];
        for (int i = 0; i < n; i++)
        {
            gray[i] = (byte)((rgb[i * 3] * 299 + rgb[i * 3 + 1] * 587 + rgb[i * 3 + 2] * 114) / 1000);
            hist[gray[i]]++;
        }
        int lo = Array.FindIndex(hist, c => c > 0), hi = Array.FindLastIndex(hist, c => c > 0);
        if (hi - lo < 40) return null;   // 밝기 폭이 좁으면 글자가 없음
        // Otsu: 두 무리 사이 분산이 가장 큰 문턱
        long total = 0;
        for (int v = 0; v < 256; v++) total += (long)v * hist[v];
        long sumBelow = 0;
        int below = 0, threshold = lo;
        double best = -1;
        for (int v = lo; v < hi; v++)
        {
            below += hist[v];
            sumBelow += (long)v * hist[v];
            int above = n - below;
            if (below == 0 || above == 0) continue;
            double diff = (double)sumBelow / below - (double)(total - sumBelow) / above;
            double between = (double)below * above * diff * diff;
            if (between > best) { best = between; threshold = v; }
        }
        int dark = 0;
        for (int v = 0; v <= threshold; v++) dark += hist[v];
        bool inkIsDark = dark * 2 <= n;   // 어두운 쪽이 적으면 어두운 쪽이 글자
        var ink = new bool[n];
        for (int i = 0; i < n; i++) ink[i] = gray[i] <= threshold == inkIsDark;
        return ink;
    }

    /// <summary>너비나 높이의 90% 이상 가로지르는 덩어리를 글자 표에서 뺌 (테두리가 빈 띠를 가림)</summary>
    private static void DropLongStrokes(bool[] ink, int w, int h)
    {
        var seen = new bool[ink.Length];
        var stack = new Stack<int>();
        var members = new List<int>();
        for (int start = 0; start < ink.Length; start++)
        {
            if (!ink[start] || seen[start]) continue;
            members.Clear();
            int minX = w, maxX = 0, minY = h, maxY = 0;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int at = stack.Pop(), x = at % w, y = at / w;
                members.Add(at);
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int next = ny * w + nx;
                    if (!ink[next] || seen[next]) continue;
                    seen[next] = true;
                    stack.Push(next);
                }
            }
            // 너비나 높이를 거의 다 가로지르면 테두리로 봄
            if ((maxX - minX + 1) * 10 >= w * 9 || (maxY - minY + 1) * 10 >= h * 9)
                foreach (int at in members) ink[at] = false;
        }
    }

    /// <summary>글자 픽셀이 있는 띠들을 찾음 (빈 자리는 상대 높이로 가름, 0픽셀만 틈으로 보면 괘선에 속음)</summary>
    /// <param name="profile">행 또는 열별 글자 픽셀 수</param>
    /// <returns>띠들 (시작, 끝). 끝은 포함 안 함</returns>
    private static List<(int Start, int End)> Bands(int[] profile)
    {
        var bands = new List<(int Start, int End)>();
        var all = profile.Order().ToArray();
        var filledOnes = all.Where(v => v > 0).ToArray();
        if (filledOnes.Length == 0) return bands;
        // 빈 자리 높이(아래 1할)와 글 자리 높이(글자 있는 자리의 위 사분위)
        double low = all[all.Length / 10], high = filledOnes[filledOnes.Length * 3 / 4];
        // 빈 자리가 글 자리의 35%를 넘으면 이 방향엔 골이 없음 (띠 안의 옅은 자리를 틈으로 안 읽게)
        double threshold = low < high * 0.35 ? low + (high - low) * 0.15 : -1;   // 틈 = 빈 자리 높이에서 글 자리 쪽으로 15% 올라온 데까지
        int start = -1;
        for (int i = 0; i <= profile.Length; i++)
        {
            bool filled = i < profile.Length && profile[i] > threshold;
            if (filled && start < 0) start = i;
            else if (!filled && start >= 0) { bands.Add((start, i)); start = -1; }
        }
        // 굵기 가운뎃값의 절반보다 가는 띠는 뺌 (탁점·문장부호만 걸린 띠, 남은 선 조각)
        var thickness = bands.Select(b => b.End - b.Start).Order().ToArray();
        double median = thickness[thickness.Length / 2];
        return bands.Where(b => b.End - b.Start >= median / 2).ToList();
    }

    /// <summary>띠 사이 틈의 넓이들</summary>
    private static IEnumerable<int> Gaps(List<(int Start, int End)> bands) =>
        Enumerable.Range(1, bands.Count - 1).Select(i => bands[i].Start - bands[i - 1].End);

    /// <summary>넓은 틈(가장 넓은 틈의 절반 이상) 중 한가운데에 가까운 틈의 한복판을 고름 (좁은 틈은 후리가나만 넘어감)</summary>
    /// <param name="size">가를 방향의 조각 크기 (너비나 높이)</param>
    /// <returns>가를 자리 (좌표)</returns>
    private static int MiddleGap(List<(int Start, int End)> bands, int size)
    {
        int widest = Gaps(bands).Max(), best = -1;
        double bestDistance = double.MaxValue;
        for (int i = 1; i < bands.Count; i++)
        {
            if ((bands[i].Start - bands[i - 1].End) * 2 < widest) continue;   // 후리가나 사이 같은 좁은 틈은 건너뜀
            int cut = (bands[i - 1].End + bands[i].Start) / 2;
            double distance = Math.Abs(cut - size / 2.0);
            if (distance < bestDistance) { bestDistance = distance; best = cut; }
        }
        return best;
    }
}
