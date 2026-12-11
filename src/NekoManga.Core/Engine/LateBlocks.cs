using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>본 단계 뒤에 따로 넣는 블록의 규칙</summary>
/// <remarks>기존 블록이 안 달라지게 제 자리만 따로 지우고 번역함. 기존 식자가 바뀌는 쪽은 안 넣음</remarks>
internal static class LateBlocks
{
    /// <summary>번역기가 효과음으로 표시했지만 목소리 꼴이라 번역한 블록</summary>
    internal const int Marked = 1;
    /// <summary>풍선 밖 효과음으로 빠지던 목소리 꼴 블록</summary>
    internal const int Voice = 2;
    /// <summary>글 지운 그림에서 다시 감지해 찾은 글</summary>
    internal const int Found = 3;

    /// <summary>목소리 꼴 블록 짧은 변 상한 (쪽 짧은 변 대비)</summary>
    internal const double VoiceMaxShare = 0.10;
    /// <summary>문장으로 볼 서로 다른 가나 수 하한</summary>
    internal const int SentenceKana = 4;
    /// <summary>그 가운데 히라가나 수 하한</summary>
    internal const int SentenceHiragana = 3;
    /// <summary>문장 글자 크기 하한 (px). 더 작으면 지어낸 글</summary>
    internal const double SentenceMinEm = 12;
    /// <summary>문장 글자 크기 상한 (쪽 짧은 변 대비). 더 크면 제목·장식</summary>
    internal const double SentenceMaxEmShare = 0.06;
    /// <summary>첫 감지 자리와 겹쳤다고 보는 비율 (제 넓이 대비)</summary>
    internal const double KnownShare = 0.10;
    /// <summary>지울 때 건드려도 되는 자리의 상자 배율</summary>
    internal const double ReachRatio = 1.3;
    /// <summary>지울 때 건드려도 되는 상자 둘레 폭 (px)</summary>
    internal const int ReachPad = 32;
    /// <summary>지울 획이 먹을 덮어야 하는 몫 하한</summary>
    internal const double MinInkCovered = 0.95;
    /// <summary>다시 찾은 글의 상자 안 먹 덮임 하한</summary>
    internal const double MinInkCoveredInBox = 0.9;
    /// <summary>먹을 가릴 수 있는 획과 바탕의 밝기 차 하한</summary>
    internal const double InkMinContrast = 40;
    /// <summary>남은 글 조각을 가리는 창 배율. 이 밖까지 이어지면 선·테두리로 봄</summary>
    internal const double InkWindow = 1.15;
    /// <summary>상자 안 먹을 잴 때 가장자리에서 줄이는 몫</summary>
    internal const double InkBoxInset = 0.05;
    /// <summary>늦은 블록 번역을 기다리는 상한 (초)</summary>
    internal const int WaitSeconds = 60;
    /// <summary><see cref="Spoiled"/>: 종이 밝기 폭 · 상했다고 볼 밝기 변화 · 상한 몫 상한</summary>
    internal const double SpoilPaperBand = 40, SpoilShift = 60, SpoilShare = 0.1;
    /// <summary><see cref="Spoiled"/>: 상자 밖에서 지워진 먹 상한 (상자 안 대비)</summary>
    internal const double EdgeLossMax = 0.1;
    /// <summary><see cref="Spoiled"/>: 상자 밖으로 치지 않는 여유 (px)</summary>
    internal const int EdgeMargin = 4;
    /// <summary>획이 남의 블록 상자에 걸친 몫 상한</summary>
    internal const double LostStrokeShare = 0.03;

    /// <summary>목소리로 보는 히라가나 (모음·ん·は행)</summary>
    private const string VoiceKana = "あいうえおんはひふへほ";

    /// <summary>늦은 단계를 돌지 정함</summary>
    /// <remarks>효과음 표시를 부탁하는 작업만. 채색·글자 자리 다시 그리기는 다른 자리까지 바뀌어 안 돎. NEKO_LATE=0이면 끔</remarks>
    /// <param name="llm">번역기가 LLM인지</param>
    /// <returns>돌면 true</returns>
    internal static bool On(AppSettings s, bool llm) =>
        EmbeddedTranslator.MarksSfx(s, llm) && !s.EnableAutoColor && !s.TextRegen && Environment.GetEnvironmentVariable("NEKO_LATE") != "0";

    /// <summary>글이 목소리(신음·숨·감탄) 꼴인지 봄</summary>
    /// <remarks>가타카나·다른 자음 소리는 효과음일 수 있어 안 봄</remarks>
    /// <param name="text">읽은 글</param>
    /// <returns>목소리 꼴이면 true</returns>
    internal static bool VoiceLike(string text)
    {
        var core = new List<char>();
        foreach (var ch in text)
        {
            if (EmbeddedTranslator.SfxFiller.Contains(ch)) continue;
            if (core.Count == 0 || core[^1] != ch) core.Add(ch);
        }
        if (core.Count == 0) return false;   // 알맹이 없음 (기호뿐)
        if (core.All(c => VoiceKana.Contains(c))) return true;
        return core.Count == 2 && core[0] == 'ん' && IsHiragana(core[1]);
    }

    /// <summary>히라가나인지</summary>
    private static bool IsHiragana(char ch) => ch is >= 'ぁ' and <= 'ゖ';

    /// <summary>가타카나인지</summary>
    private static bool IsKatakana(char ch) => ch is >= 'ァ' and <= 'ヺ';

    /// <summary>목소리 꼴 글로 볼 만한 크기인지 (큰 글씨는 효과음일 수 있음)</summary>
    /// <returns>작으면 true</returns>
    internal static bool VoiceSized(Rect block, int width, int height) => Math.Min(block.Width, block.Height) <= VoiceMaxShare * Math.Min(width, height);

    /// <summary>풍선 밖이어도 번역할 목소리인지</summary>
    /// <returns>목소리면 true</returns>
    internal static bool IsVoice(string text, Rect block, int width, int height) => VoiceSized(block, width, height) && VoiceLike(text);

    /// <summary>다시 찾은 글이 문장인지 봄</summary>
    /// <remarks>가로 글줄은 목차·이름표가 많아 안 받음</remarks>
    /// <param name="text">읽은 글</param>
    /// <param name="block">블록 상자</param>
    /// <param name="width">쪽 너비</param>
    /// <param name="height">쪽 높이</param>
    /// <returns>문장이면 true</returns>
    internal static bool SentenceLike(string text, Rect block, int width, int height)
    {
        if (block.Height < block.Width) return false;   // 가로 글줄
        if (EmbeddedTranslator.LooksLikeSfx(text)) return false;
        var kana = new HashSet<char>();
        int hiragana = 0, letters = 0;
        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch)) letters++;
            if (EmbeddedTranslator.SfxFiller.Contains(ch)) continue;
            if (IsHiragana(ch)) { if (kana.Add(ch)) hiragana++; }
            else if (IsKatakana(ch)) kana.Add(ch);
        }
        if (kana.Count < SentenceKana || hiragana < SentenceHiragana) return false;
        double side = Math.Min(width, height);
        double em = Math.Sqrt((double)block.Width * block.Height / Math.Max(1, letters));
        return em >= SentenceMinEm && em <= SentenceMaxEmShare * side && Math.Min(block.Width, block.Height) <= EmbeddedTranslator.AskMaxShare * side;
    }

    /// <summary>다시 찾은 글을 받을지 정함 (목소리 꼴이거나 문장)</summary>
    /// <remarks>목소리 꼴도 작은 글자는 안 받음 (얼룩이 가나로 읽힌 것)</remarks>
    /// <returns>받으면 true</returns>
    internal static bool Accepts(string text, Rect block, int width, int height) =>
        (IsVoice(text, block, width, height) && Math.Sqrt((double)block.Width * block.Height / Math.Max(1, text.Count(c => !char.IsWhiteSpace(c)))) >= SentenceMinEm)
        || SentenceLike(text, block, width, height);

    /// <summary>상자가 첫 감지 자리와 겹치는지 봄</summary>
    /// <remarks>남긴 효과음·지운 글 자국이 다시 잡히는 것을 거름</remarks>
    /// <param name="fresh">다시 감지한 상자</param>
    /// <param name="known">첫 감지의 블록·상자 자리들</param>
    /// <returns>아는 자리면 true</returns>
    internal static bool Known(Rect fresh, IReadOnlyList<Rect> known)
    {
        long area = (long)fresh.Width * fresh.Height;
        if (area <= 0) return true;
        // 판에 칠해 셈 (겹친 자리를 두 번 안 셈)
        using var covered = new Mat(fresh.Height, fresh.Width, MatType.CV_8UC1, Scalar.Black);
        foreach (var k in known)
        {
            var both = k & fresh;
            if (both.Width > 0 && both.Height > 0) Cv2.Rectangle(covered, new Rect(both.X - fresh.X, both.Y - fresh.Y, both.Width, both.Height), Scalar.White, -1);
        }
        return Cv2.CountNonZero(covered) >= KnownShare * area;
    }

    /// <summary>블록의 획 중 남의 블록 상자 안에 든 몫</summary>
    /// <remarks>남의 상자 안은 못 지워 몫이 크면 글이 반쯤 남음</remarks>
    /// <param name="mask">글자 마스크 (쪽 크기)</param>
    /// <param name="block">블록 상자</param>
    /// <param name="others">남의 블록 상자들</param>
    /// <returns>몫 (0~1), 획이 없거나 그림 밖이면 1</returns>
    internal static double StrokesInOthers(Mat mask, Rect block, IReadOnlyList<Rect> others)
    {
        var r = block & new Rect(0, 0, mask.Width, mask.Height);
        if (r.Width <= 0 || r.Height <= 0) return 1;
        using var view = new Mat(mask, r);
        using var own = view.Clone();
        int total = Cv2.CountNonZero(own);
        if (total == 0) return 1;
        foreach (var o in others)
        {
            var both = o & r;
            if (both.Width > 0 && both.Height > 0) Cv2.Rectangle(own, new Rect(both.X - r.X, both.Y - r.Y, both.Width, both.Height), Scalar.Black, -1);
        }
        return (double)(total - Cv2.CountNonZero(own)) / total;
    }

    /// <summary>늦은 블록을 제 자리에서 다 지울 수 있는지 봄</summary>
    /// <param name="mask">글자 마스크 (쪽 크기)</param>
    /// <param name="block">블록 상자</param>
    /// <param name="others">남의 블록 상자들</param>
    /// <returns>지울 수 있으면 true</returns>
    internal static bool Erasable(Mat mask, Rect block, IReadOnlyList<Rect> others) => StrokesInOthers(mask, block, others) <= LostStrokeShare;

    /// <summary>늦은 블록을 지울 때 건드려도 되는 자리</summary>
    /// <param name="box">블록 상자</param>
    /// <returns>건드려도 되는 자리</returns>
    internal static Rect Reach(Rect box, int width, int height) =>
        (BubbleSolver.Enlarge(box, ReachRatio, width, height) | new Rect(box.X - ReachPad, box.Y - ReachPad, box.Width + 2 * ReachPad, box.Height + 2 * ReachPad))
        & new Rect(0, 0, width, height);

    /// <summary>늦은 블록들의 지울 획을 본 단계와 같은 방식으로 고름</summary>
    /// <remarks>첫 감지 마스크에서는 본 단계가 이미 지운 획을 뺌</remarks>
    /// <param name="img">지금 그림</param>
    /// <param name="jobs">늦은 블록 자리와 그 글자 마스크</param>
    /// <param name="others">남의 첫 감지 블록 자리들</param>
    /// <param name="textMask">첫 감지의 글자 마스크</param>
    /// <param name="erasedBefore">본 단계가 지운 자리 (획 + 흰 테)</param>
    /// <returns>지울 획 마스크 (쪽 크기, 호출자가 해제)</returns>
    internal static Mat LateStrokes(Mat img, IReadOnlyList<(Rect Rect, Mat Mask)> jobs, IReadOnlyList<Rect> others, Mat textMask, Mat erasedBefore)
    {
        var all = new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black);
        try
        {
            var masks = new List<Mat>();
            foreach (var (_, mask) in jobs)
                if (!masks.Any(m => ReferenceEquals(m, mask))) masks.Add(mask);
            foreach (var mask in masks)
            {
                var mine = jobs.Where(j => ReferenceEquals(j.Mask, mask)).Select(j => j.Rect).ToList();
                // 다른 마스크로 지울 늦은 블록도 이 마스크에서는 남의 블록
                var kept = others.Concat(jobs.Where(j => !ReferenceEquals(j.Mask, mask)).Select(j => j.Rect)).ToList();
                using var from = mask.Clone();
                if (ReferenceEquals(mask, textMask)) from.SetTo(Scalar.Black, erasedBefore);
                using var part = EmbeddedTranslator.PrepareStrokes(img, from, kept, mine);
                Cv2.BitwiseOr(all, part, all);
            }
            return all;
        }
        catch { all.Dispose(); throw; }
    }

    /// <summary>글의 먹이 지울 획에 덮인 몫을 잼</summary>
    /// <remarks>창 밖까지 이어진 먹은 테두리·선이라 안 셈. 획과 바탕이 안 갈리면 0</remarks>
    /// <param name="img">글을 지우기 전 그림</param>
    /// <param name="plan">지울 획 마스크 (쪽 크기)</param>
    /// <param name="raw">그 블록의 감지기 글자 마스크 (쪽 크기)</param>
    /// <param name="box">블록 상자</param>
    /// <returns>덮인 몫·상자 안 덮인 몫·바탕 밝기 (못 재면 0)</returns>
    internal static (double Covered, double InBox, double Paper) InkCovered(Mat img, Mat plan, Mat raw, Rect box)
    {
        var reach = Reach(box, img.Width, img.Height);
        int w = reach.Width, h = reach.Height;
        if (w <= 0 || h <= 0) return (0, 0, 0);
        using var view = new Mat(img, reach);
        using var gray = new Mat();
        if (view.Channels() >= 3) Cv2.CvtColor(view, gray, ColorConversionCodes.BGR2GRAY); else view.CopyTo(gray);
        var win = BubbleSolver.Enlarge(box, InkWindow, img.Width, img.Height);
        using var inWin = new Mat(h, w, MatType.CV_8UC1, Scalar.Black);
        var winHere = new Rect(win.X - reach.X, win.Y - reach.Y, win.Width, win.Height) & new Rect(0, 0, w, h);
        if (winHere.Width <= 0 || winHere.Height <= 0) return (0, 0, 0);
        inWin.Rectangle(winHere, Scalar.White, -1);
        using var planHere = Binary(plan, reach);
        using var rawHere = Binary(raw, reach);
        using var seed = new Mat();
        Cv2.BitwiseAnd(planHere, inWin, seed);
        if (Cv2.CountNonZero(seed) == 0) return (0, 0, 0);
        using var rawIn = new Mat();
        Cv2.BitwiseAnd(rawHere, inWin, rawIn);
        var inside = Cv2.CountNonZero(rawIn) > 0 ? rawIn : seed;
        // 바탕 색은 마스크 가장자리에서, 획 색은 바탕에서 먼 끝값으로 잼
        using var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var shrunk = new Mat();
        Cv2.Erode(inside, shrunk, k3);
        gray.GetArray(out byte[] g);
        inside.GetArray(out byte[] inMask);
        shrunk.GetArray(out byte[] inShrunk);
        var all = new int[256];
        var rim = new int[256];
        int allCount = 0, rimCount = 0;
        for (int i = 0; i < g.Length; i++)
        {
            if (inMask[i] == 0) continue;
            all[g[i]]++;
            allCount++;
            if (inShrunk[i] == 0) { rim[g[i]]++; rimCount++; }
        }
        double paper = rimCount > 0 ? Percentile(rim, rimCount, 0.5) : Percentile(all, allCount, 0.5);
        double lo = Percentile(all, allCount, 0.05), hi = Percentile(all, allCount, 0.95);
        double text = paper - lo >= hi - paper ? lo : hi;
        if (Math.Abs(text - paper) < InkMinContrast) return (0, 0, 0);   // 획과 바탕이 안 갈림
        using var ink = new Mat();
        Cv2.Threshold(gray, ink, (text + paper) / 2, 255, text < paper ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
        // 지울 획 안쪽에 닿은 먹 덩어리만 그 글의 획임
        using var labels = new Mat();
        int count = Cv2.ConnectedComponents(ink, labels, PixelConnectivity.Connectivity8, MatType.CV_32S);
        labels.GetArray(out int[] label);
        using var k7 = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(7, 7));
        using var core = new Mat();
        Cv2.Erode(seed, core, k7);
        core.GetArray(out byte[] inCore);
        seed.GetArray(out byte[] inSeed);
        bool coreHasInk = false;
        for (int i = 0; i < label.Length && !coreHasInk; i++) coreHasInk = inCore[i] != 0 && label[i] != 0;
        var seeds = coreHasInk ? inCore : inSeed;
        var mine = new bool[count];
        for (int i = 0; i < label.Length; i++)
            if (seeds[i] != 0 && label[i] != 0) mine[label[i]] = true;
        // 덜 덮인 먹을 조각으로 나눠 창 밖까지 이어진 조각을 가림
        planHere.GetArray(out byte[] inPlan);
        rawHere.GetArray(out byte[] inRaw);
        inWin.GetArray(out byte[] inWindow);
        var left = new byte[label.Length];
        for (int i = 0; i < label.Length; i++)
            if (label[i] != 0 && mine[label[i]] && inPlan[i] == 0) left[i] = 255;
        using var leftMat = new Mat(h, w, MatType.CV_8UC1);
        leftMat.SetArray(left);
        using var pieces = new Mat();
        int pieceCount = Cv2.ConnectedComponents(leftMat, pieces, PixelConnectivity.Connectivity8, MatType.CV_32S);
        pieces.GetArray(out int[] piece);
        var passing = new bool[pieceCount];
        for (int i = 0; i < piece.Length; i++)
            if (piece[i] != 0 && inWindow[i] == 0) passing[piece[i]] = true;
        int insetX = (int)(box.Width * InkBoxInset), insetY = (int)(box.Height * InkBoxInset);
        var inner = new Rect(box.X + insetX - reach.X, box.Y + insetY - reach.Y, box.Width - 2 * insetX, box.Height - 2 * insetY);
        long covered = 0, residue = 0, boxInk = 0, boxCovered = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                if (label[i] == 0 || !mine[label[i]]) continue;
                bool planned = inPlan[i] != 0;
                if (planned) { if (inWindow[i] != 0) covered++; }
                else if (!passing[piece[i]] || inRaw[i] != 0) residue++;
                if (x >= inner.X && x < inner.X + inner.Width && y >= inner.Y && y < inner.Y + inner.Height)
                {
                    boxInk++;
                    if (planned) boxCovered++;
                }
            }
        return (covered + residue == 0 ? 0 : (double)covered / (covered + residue), boxInk == 0 ? 0 : (double)boxCovered / boxInk, paper);
    }

    /// <summary>마스크의 한 자리를 0·255로 만든 사본</summary>
    private static Mat Binary(Mat mask, Rect roi)
    {
        using var view = new Mat(mask, roi);
        var binary = new Mat();
        Cv2.Threshold(view, binary, 0, 255, ThresholdTypes.Binary);
        return binary;
    }

    /// <summary>밝기 분포에서 아래부터 p 몫째 값</summary>
    private static double Percentile(int[] histogram, int count, double p)
    {
        long want = Math.Max(1, (long)Math.Ceiling(count * p)), seen = 0;
        for (int v = 0; v < histogram.Length; v++)
        {
            seen += histogram[v];
            if (seen >= want) return v;
        }
        return histogram.Length - 1;
    }

    /// <summary>늦은 블록을 지운 자리가 상했는지 봄</summary>
    /// <remarks>종이가 무늬로 메워졌거나 상자 밖 테두리가 같이 지워지면 상한 것</remarks>
    /// <param name="before">늦은 블록을 지우기 전 그림</param>
    /// <param name="after">지운 그림</param>
    /// <param name="area">건드려도 되는 자리</param>
    /// <param name="forbidden">안 볼 자리 (남의 블록 상자)</param>
    /// <param name="paper">바탕 밝기</param>
    /// <param name="box">블록 상자</param>
    /// <returns>상했으면 true</returns>
    internal static bool Spoiled(Mat before, Mat after, Rect area, IReadOnlyList<Rect> forbidden, double paper, Rect box)
    {
        area &= new Rect(0, 0, before.Width, before.Height);
        if (area.Width <= 0 || area.Height <= 0) return false;
        using var was = Gray(before, area);
        using var now = Gray(after, area);
        using var allowed = new Mat(area.Height, area.Width, MatType.CV_8UC1, Scalar.White);
        foreach (var f in forbidden)
        {
            var c = f & area;
            if (c.Width > 0 && c.Height > 0) allowed.Rectangle(new Rect(c.X - area.X, c.Y - area.Y, c.Width, c.Height), Scalar.Black, -1);
        }
        was.GetArray(out byte[] a);
        now.GetArray(out byte[] b);
        allowed.GetArray(out byte[] ok);
        // 여유만큼 넓힌 상자 (area 좌표)
        int bx1 = box.X - EdgeMargin - area.X, by1 = box.Y - EdgeMargin - area.Y, bx2 = box.X + box.Width + EdgeMargin - area.X, by2 = box.Y + box.Height + EdgeMargin - area.Y;
        long changed = 0, spoiled = 0, goneIn = 0, goneOut = 0;
        for (int y = 0; y < area.Height; y++)
            for (int x = 0; x < area.Width; x++)
            {
                int i = y * area.Width + x;
                if (ok[i] == 0 || a[i] == b[i]) continue;
                changed++;
                bool wasPaper = Math.Abs(a[i] - paper) <= SpoilPaperBand;
                if (wasPaper && Math.Abs(b[i] - a[i]) > SpoilShift) spoiled++;
                // 먹이던 것이 종이 색이 됨 = 지워진 먹
                if (Math.Abs(a[i] - paper) > SpoilShift && Math.Abs(b[i] - paper) <= SpoilPaperBand)
                {
                    if (x >= bx1 && x < bx2 && y >= by1 && y < by2) goneIn++; else goneOut++;
                }
            }
        return changed > 0 && (spoiled > SpoilShare * changed || goneOut > EdgeLossMax * goneIn);
    }

    /// <summary>본 단계가 지운 자리가 멀쩡한지 봄</summary>
    /// <remarks>상했거나 바탕을 못 재면 원문으로 되돌림</remarks>
    /// <param name="original">지우기 전 그림</param>
    /// <param name="erased">본 단계가 글을 지운 그림</param>
    /// <param name="mask">첫 감지의 글자 마스크</param>
    /// <param name="box">블록 상자</param>
    /// <param name="others">남의 첫 감지 블록 상자들</param>
    /// <returns>멀쩡하면 true</returns>
    internal static bool ErasedWell(Mat original, Mat erased, Mat mask, Rect box, IReadOnlyList<Rect> others)
    {
        var ink = InkCovered(original, mask, mask, box);
        if (ink.Covered <= 0) return false;   // 바탕을 못 잼
        return !Spoiled(original, erased, Reach(box, original.Width, original.Height), others, ink.Paper, box);
    }

    /// <summary>그림의 한 자리를 밝기(회색) 사본으로</summary>
    private static Mat Gray(Mat img, Rect roi)
    {
        using var view = new Mat(img, roi);
        var gray = new Mat();
        if (view.Channels() >= 3) Cv2.CvtColor(view, gray, ColorConversionCodes.BGR2GRAY); else view.CopyTo(gray);
        return gray;
    }

    /// <summary>늦은 블록이 깨끗이 지워질지 봄</summary>
    /// <remarks>상자 안 몫은 다시 찾은 글에만 봄</remarks>
    /// <param name="covered">덮인 몫</param>
    /// <param name="inBox">상자 안의 덮인 몫</param>
    /// <param name="kind">늦은 블록의 종류</param>
    /// <returns>깨끗이 지워지면 true</returns>
    internal static bool Clean(double covered, double inBox, int kind) => covered >= MinInkCovered && (kind != Found || inBox >= MinInkCoveredInBox);

    /// <summary>첫 감지 블록이 다시 찾았던 블록의 글을 통째로 잡았는지 찾음</summary>
    /// <remarks>겹침이 양쪽 넓이의 절반 이상일 때만. 손으로 옮긴 블록은 안 봄</remarks>
    /// <param name="detected">첫 감지 블록의 상자</param>
    /// <param name="lettered">식자 정보의 블록들</param>
    /// <returns>그 블록의 번호 (lettered 안), 없으면 -1</returns>
    internal static int CoveredFound(Rect detected, IReadOnlyList<TextBlockInfo> lettered)
    {
        long area = (long)detected.Width * detected.Height;
        int best = -1;
        long bestShared = 0;
        for (int k = 0; k < lettered.Count; k++)
        {
            var l = lettered[k];
            if (l.Late != Found || l.ManualRect) continue;
            var at = new Rect(l.X1, l.Y1, l.X2 - l.X1, l.Y2 - l.Y1);
            var both = at & detected;
            if (both.Width <= 0 || both.Height <= 0) continue;
            long shared = (long)both.Width * both.Height;
            if (2 * shared < (long)at.Width * at.Height || 2 * shared < area) continue;
            if (shared > bestShared) { best = k; bestShared = shared; }
        }
        return best;
    }

    /// <summary>늦은 블록의 번역을 쓸 수 있는지 봄</summary>
    /// <remarks>검증에 걸렸거나 메운 답은 안 씀 (깨끗하던 쪽에 경고가 생김)</remarks>
    /// <param name="translation">번역문</param>
    /// <param name="mark">확인 표시 (없으면 null이나 "")</param>
    /// <returns>쓸 수 있으면 true</returns>
    internal static bool Usable(string translation, string? mark) => !string.IsNullOrWhiteSpace(translation) && string.IsNullOrEmpty(mark);

    /// <summary>따로 번역한 늦은 블록의 답을 받을지</summary>
    /// <remarks>효과음으로 표시된 글은 목소리 꼴일 때만 받음</remarks>
    /// <param name="text">읽은 글</param>
    /// <param name="block">블록 상자</param>
    /// <param name="translation">번역문</param>
    /// <param name="mark">확인 표시</param>
    /// <param name="markedSfx">번역기가 효과음으로 표시했는지</param>
    /// <returns>받으면 true</returns>
    internal static bool Takes(string text, Rect block, int width, int height, string translation, string? mark, bool markedSfx) =>
        Usable(translation, mark) && (!markedSfx || IsVoice(text, block, width, height));

    /// <summary>허락한 자리 안에서만 그림을 옮김</summary>
    /// <param name="into">받을 그림 (직접 고침)</param>
    /// <param name="from">옮길 그림 (같은 크기)</param>
    /// <param name="allowed">옮겨도 되는 자리</param>
    /// <param name="forbidden">안 건드릴 자리 (기존 블록)</param>
    internal static void PasteInside(Mat into, Mat from, IReadOnlyList<Rect> allowed, IReadOnlyList<Rect> forbidden)
    {
        var bounds = new Rect(0, 0, into.Width, into.Height);
        using var mask = new Mat(into.Rows, into.Cols, MatType.CV_8UC1, Scalar.Black);
        foreach (var r in allowed) { var c = r & bounds; if (c.Width > 0 && c.Height > 0) mask.Rectangle(c, Scalar.White, -1); }
        foreach (var r in forbidden) { var c = r & bounds; if (c.Width > 0 && c.Height > 0) mask.Rectangle(c, Scalar.Black, -1); }
        from.CopyTo(into, mask);
    }

    /// <summary>늦은 블록을 넣어도 기존 식자가 그대로인지 봄</summary>
    /// <remarks>두 그림을 실제로 식자해 견줌</remarks>
    /// <param name="before">늦은 블록을 지우기 전 그림</param>
    /// <param name="after">늦은 블록까지 지운 그림</param>
    /// <param name="existing">기존 블록들</param>
    /// <param name="late">늦은 블록들</param>
    /// <returns>그대로면 true</returns>
    internal static bool KeepsOthers(Mat before, Mat after, IReadOnlyList<TextBlockInfo> existing, IReadOnlyList<TextBlockInfo> late, AppSettings settings) =>
        WhyDropped(before, after, existing, late, settings) == null;

    /// <summary>늦은 블록을 버릴 까닭을 찾음 (기록용)</summary>
    /// <param name="before">늦은 블록을 지우기 전 그림</param>
    /// <param name="after">늦은 블록까지 지운 그림</param>
    /// <param name="existing">기존 블록들</param>
    /// <param name="late">늦은 블록들</param>
    /// <returns>버릴 까닭, 그대로 둬도 되면 null</returns>
    internal static string? WhyDropped(Mat before, Mat after, IReadOnlyList<TextBlockInfo> existing, IReadOnlyList<TextBlockInfo> late, AppSettings settings)
    {
        if (late.Count == 0) return null;
        // 러너와 같게 그림 (늦은 단계는 채색이 없어 배율 1)
        using var lettered = TextRenderer.Render(before, existing, 1, 1, settings, out _, out var was);
        using var both = TextRenderer.Render(after, [.. existing, .. late], 1, 1, settings, out _, out var now);
        for (int i = 0; i < existing.Count; i++)
            if (!was[i].Equals(now[i])) return "식자 달라짐";   // loc:none
        foreach (var l in late)
        {
            var box = new System.Drawing.RectangleF(l.X1, l.Y1, l.X2 - l.X1, l.Y2 - l.Y1);
            foreach (var plan in was)
                if (plan.Size > 0 && System.Drawing.RectangleF.Intersect(plan.Rect, box) is { Width: > 0, Height: > 0 }) return "글 자리에 겹침";   // loc:none
        }
        var page = new Rect(0, 0, after.Width, after.Height);
        foreach (var plan in was)
        {
            if (plan.Size <= 0) continue;
            // 글 자리에 걸친 픽셀 전부 (DarkBehind와 같은 범위)
            int x1 = (int)Math.Floor(plan.Rect.Left), y1 = (int)Math.Floor(plan.Rect.Top);
            var roi = new Rect(x1, y1, (int)Math.Ceiling(plan.Rect.Right) - x1, (int)Math.Ceiling(plan.Rect.Bottom) - y1) & page;
            if (roi.Width <= 0 || roi.Height <= 0) continue;
            using var a = new Mat(before, roi);
            using var b = new Mat(after, roi);
            using var diff = new Mat();
            Cv2.Absdiff(a, b, diff);
            using var flat = diff.Reshape(1);
            if (Cv2.CountNonZero(flat) > 0) return "글 자리 픽셀 바뀜";   // loc:none
        }
        return SameInk(before, lettered, both) ? null : "글이 겹쳐 그려짐";   // loc:none
    }

    /// <summary>기존 글이 그려진 픽셀이 늦은 글까지 그린 그림에서도 같은지</summary>
    /// <remarks>기존 글의 픽셀 = 식자 전 그림과 다른 곳</remarks>
    /// <param name="before">식자 전 그림 (늦은 블록을 지우기 전)</param>
    /// <param name="lettered">기존 블록만 식자한 그림</param>
    /// <param name="both">늦은 블록까지 지우고 식자한 그림</param>
    /// <returns>같으면 true</returns>
    internal static bool SameInk(Mat before, Mat lettered, Mat both)
    {
        using var drawn = new Mat();
        Cv2.Absdiff(lettered, before, drawn);
        using var blank = new Mat();
        Cv2.InRange(drawn, Scalar.All(0), Scalar.All(0), blank);
        using var changed = new Mat();
        Cv2.Absdiff(lettered, both, changed);
        using var same = new Mat();
        Cv2.InRange(changed, Scalar.All(0), Scalar.All(0), same);
        // 그려진 픽셀 중 달라진 것이 있으면 안 됨
        using var bad = new Mat();
        Cv2.BitwiseOr(blank, same, bad);
        return Cv2.CountNonZero(bad) == bad.Rows * bad.Cols;
    }

    /// <summary>다시 번역한 블록에 전의 고친 글을 종류끼리 옮김</summary>
    /// <remarks>섞으면 기존 블록의 짝이 달라짐. 종류가 바뀐 글은 원문·자리가 같을 때만</remarks>
    /// <param name="existing">다시 번역한 기존 블록</param>
    /// <param name="late">다시 번역한 늦은 블록</param>
    /// <param name="previous">전 식자 정보의 블록들</param>
    /// <param name="kept">옮긴 줄 수</param>
    /// <returns>고친 글을 옮긴 기존 블록과 늦은 블록</returns>
    internal static (List<TextBlockInfo> Existing, List<TextBlockInfo> Late) CarryEdits(IReadOnlyList<TextBlockInfo> existing, IReadOnlyList<TextBlockInfo> late,
        IReadOnlyList<TextBlockInfo> previous, out int kept)
    {
        var oldPlain = previous.Where(p => p.Late == 0).ToList();
        var oldLate = previous.Where(p => p.Late != 0).ToList();
        var a = TextBlockInfo.CarryEdits(existing, oldPlain, out int plain);
        var b = TextBlockInfo.CarryEdits(late, oldLate, out int lateKept);
        kept = plain + lateKept + CarryAcross(a, existing, oldLate) + CarryAcross(b, late, oldPlain);
        return (a, b);
    }

    /// <summary>종류가 바뀐 글의 고친 글을 옮김</summary>
    /// <param name="carried">옮기는 중인 블록들 (직접 고침)</param>
    /// <param name="fresh">옮기기 전의 블록들 (같은 차례)</param>
    /// <param name="old">다른 종류의 옛 블록들</param>
    /// <returns>옮긴 줄 수</returns>
    private static int CarryAcross(List<TextBlockInfo> carried, IReadOnlyList<TextBlockInfo> fresh, IReadOnlyList<TextBlockInfo> old)
    {
        static string Key(TextBlockInfo b) => string.Concat((b.SourceText ?? "").Where(c => !char.IsWhiteSpace(c)));
        static double Iou(TextBlockInfo a, TextBlockInfo b)
        {
            double w = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1), h = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
            if (w <= 0 || h <= 0) return 0;
            double inter = w * h, union = (double)(a.X2 - a.X1) * (a.Y2 - a.Y1) + (double)(b.X2 - b.X1) * (b.Y2 - b.Y1) - inter;
            return union <= 0 ? 0 : inter / union;
        }
        int kept = 0;
        var used = new bool[old.Count];
        for (int i = 0; i < carried.Count; i++)
        {
            if (!ReferenceEquals(carried[i], fresh[i])) continue;   // 이미 고친 글을 받음
            var f = carried[i];
            string key = Key(f);
            if (key.Length == 0) continue;
            for (int j = 0; j < old.Count; j++)
            {
                var o = old[j];
                if (used[j] || !o.IsEdited() || o.Sfx != f.Sfx || Key(o) != key || Iou(f, o) < TextBlockInfo.CarrySamePlace) continue;
                used[j] = true;
                carried[i] = f with { Translation = o.Translation, ManualLines = o.ManualLines };
                kept++;
                break;
            }
        }
        return kept;
    }
}
