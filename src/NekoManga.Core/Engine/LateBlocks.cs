using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>늦게 넣는 블록의 규칙 (<see cref="TextBlockInfo.Late"/>): 풍선 밖 효과음으로 빠지던 목소리 꼴 글, 글 지운 그림에서 다시 감지해 찾은 글</summary>
/// <remarks>전부터 번역되던 블록이 달라지지 않게 본 단계가 끝난 뒤 제 자리만 따로 지우고 따로 번역함.
/// 넣었을 때 기존 블록의 식자가 달라지는 쪽은 넣지 않음 (<see cref="KeepsOthers"/>). 근거 수치는 notes/translate-letter.md</remarks>
internal static class LateBlocks
{
    /// <summary>번역기가 효과음으로 표시했지만 목소리 꼴이라 번역한 블록 (본 단계에서 지운 그대로)</summary>
    internal const int Marked = 1;
    /// <summary>풍선 밖 효과음으로 빠지던 목소리 꼴 블록 (첫 감지에 있음)</summary>
    internal const int Voice = 2;
    /// <summary>글 지운 그림에서 다시 감지해 찾은 글</summary>
    internal const int Found = 3;

    /// <summary>목소리 꼴 블록 짧은 변의 상한 (쪽 짧은 변 대비), 더 큰 소리 글씨는 효과음일 수 있음</summary>
    internal const double VoiceMaxShare = 0.10;
    /// <summary>문장으로 볼 서로 다른 가나 수의 하한 (효과음은 한두 소리의 되풀이)</summary>
    internal const int SentenceKana = 4;
    /// <summary>그 가운데 히라가나 수의 하한 (가타카나·한자뿐인 이름표·효과음을 거름)</summary>
    internal const int SentenceHiragana = 3;
    /// <summary>문장 글자 크기의 하한 (px), 더 작으면 읽기 엔진이 지어낸 글</summary>
    internal const double SentenceMinEm = 12;
    /// <summary>문장 글자 크기의 상한 (쪽 짧은 변 대비), 더 크면 제목·장식 글씨</summary>
    internal const double SentenceMaxEmShare = 0.06;
    /// <summary>다시 감지한 상자가 첫 감지의 것과 겹쳤다고 보는 비율 (제 넓이 대비)</summary>
    internal const double KnownShare = 0.10;
    /// <summary>늦은 블록을 지울 때 건드려도 되는 자리 (<see cref="Reach"/>)의 상자 배율. 지우기 창(1.15배)과 흰 테를 재는 창(1.3배)을 덮음</summary>
    internal const double ReachRatio = 1.3;
    /// <summary>늦은 블록을 지울 때 건드려도 되는 자리의 상자 둘레 폭 (px). 흰 테가 닿는 곳(26px)을 덮음</summary>
    internal const int ReachPad = 32;
    /// <summary>지울 획이 글의 먹을 덮어야 하는 몫의 하한 (<see cref="InkCovered"/>). 덜 덮인 글은 지워도 조각이 남아 안 받음</summary>
    internal const double MinInkCovered = 0.95;
    /// <summary>다시 감지해 찾은 글은 상자 안의 먹도 이만큼 덮여야 함 (다시 감지한 마스크는 손글씨를 반만 잡기도 함)</summary>
    internal const double MinInkCoveredInBox = 0.9;
    /// <summary>먹을 가릴 수 있는 획과 바탕의 밝기 차 하한</summary>
    internal const double InkMinContrast = 40;
    /// <summary>남은 글 조각을 가리는 창 (상자의 배율, 블록 지우기 창과 같음). 덜 덮인 먹이 이 밖까지 이어지면 지나가는 선·테두리·바탕으로 봄</summary>
    internal const double InkWindow = 1.15;
    /// <summary>상자 안의 먹을 잴 때 상자 가장자리에서 줄이는 몫 (풍선 테두리는 상자 가장자리에 걸침)</summary>
    internal const double InkBoxInset = 0.05;
    /// <summary>늦은 블록의 번역을 기다리는 상한 (초). 넘으면 그 쪽의 늦은 블록은 그대로 둠</summary>
    internal const int WaitSeconds = 60;
    /// <summary><see cref="Spoiled"/>: 종이로 보는 밝기 폭 (바탕 밝기에서) · 상했다고 보는 밝기 변화 · 바뀐 픽셀 중 상한 몫의 상한</summary>
    internal const double SpoilPaperBand = 40, SpoilShift = 60, SpoilShare = 0.1;
    /// <summary><see cref="Spoiled"/>: 상자 밖에서 지워진 먹의 상한 (상자 안에서 지워진 먹 대비). 넘으면 풍선 테두리를 같이 지운 것</summary>
    internal const double EdgeLossMax = 0.1;
    /// <summary><see cref="Spoiled"/>: 상자 밖으로 치지 않는 여유 (px)</summary>
    internal const int EdgeMargin = 4;
    /// <summary>획이 남의 블록 상자에 걸쳤다고 보는 몫의 상한 (제 획 대비). 넘으면 그 블록은 그대로 둠</summary>
    internal const double LostStrokeShare = 0.03;

    /// <summary>목소리로 보는 히라가나: 모음·ん·は행 (신음·숨·감탄이 이 소리로 시작함)</summary>
    private const string VoiceKana = "あいうえおんはひふへほ";

    /// <summary>늦은 단계를 돌지 (번역기에 효과음 표시를 부탁하는 작업이고 지운 그림을 다시 그리는 단계가 없을 때)</summary>
    /// <remarks>효과음 표시를 부탁하는 조건(<see cref="EmbeddedTranslator.MarksSfx"/>)과 같음: 풍선 밖 효과음을 그대로 두는 설정 + LLM 번역기. Google·DeepL은 전과 같음 (따로 보내는 요청이 늘면 안 됨).
    /// 채색·글자 자리 다시 그리기는 지운 그림 전체가 입력이라 늦은 블록이 다른 자리의 결과까지 바꿈. NEKO_LATE=0이면 끔 (전후를 견줄 때)</remarks>
    /// <param name="llm">번역기가 LLM인지</param>
    /// <returns>돌면 true</returns>
    internal static bool On(AppSettings s, bool llm) =>
        EmbeddedTranslator.MarksSfx(s, llm) && !s.EnableAutoColor && !s.TextRegen && Environment.GetEnvironmentVariable("NEKO_LATE") != "0";

    /// <summary>글이 목소리(신음·숨·감탄) 꼴인지: 채움 글자를 빼고 이어진 같은 글자를 접은 알맹이가 히라가나 모음·ん·は행뿐이거나 ん + 히라가나 한 글자</summary>
    /// <remarks>가타카나나 다른 자음으로 시작하는 소리("ばっ"·"ドキ")는 효과음일 수 있어 안 봄</remarks>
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

    /// <summary>목소리 꼴 글로 볼 만한 크기인지 (큰 소리 글씨는 효과음일 수 있음)</summary>
    /// <returns>블록 짧은 변이 쪽 짧은 변의 <see cref="VoiceMaxShare"/> 이하면 true</returns>
    internal static bool VoiceSized(Rect block, int width, int height) => Math.Min(block.Width, block.Height) <= VoiceMaxShare * Math.Min(width, height);

    /// <summary>풍선 밖 효과음 꼴이어도 번역할 목소리인지 (크기 + 글 꼴)</summary>
    /// <returns>목소리면 true</returns>
    internal static bool IsVoice(string text, Rect block, int width, int height) => VoiceSized(block, width, height) && VoiceLike(text);

    /// <summary>다시 감지해 찾은 글이 문장인지: 세로 기둥이고 효과음 꼴이 아니고 서로 다른 가나가 넉넉하고 글자 크기가 보통 글</summary>
    /// <remarks>가로 글줄 조각은 목차·광고·이름표가 많아 안 받음 (앞부분만 따로 번역돼 반쪽이 됨)</remarks>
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

    /// <summary>글 지운 그림에서 다시 찾은 글을 받을지 (목소리 꼴이거나 문장)</summary>
    /// <remarks>목소리 꼴도 글자 크기가 <see cref="SentenceMinEm"/> 이상일 때만 (작은 얼룩이 가나 한 글자로 읽힌 것을 거름, 첫 감지가 거르는 것과 같은 하한)</remarks>
    /// <returns>받으면 true</returns>
    internal static bool Accepts(string text, Rect block, int width, int height) =>
        (IsVoice(text, block, width, height) && Math.Sqrt((double)block.Width * block.Height / Math.Max(1, text.Count(c => !char.IsWhiteSpace(c)))) >= SentenceMinEm)
        || SentenceLike(text, block, width, height);

    /// <summary>상자가 이미 아는 자리와 겹치는지 (첫 감지의 블록·상자와 겹친 자리가 제 넓이의 <see cref="KnownShare"/> 이상)</summary>
    /// <remarks>그대로 둔 효과음과 지운 글의 옅은 자국이 다시 잡히는 것을 거름. 작은 겹침 여럿도 합쳐서 봄</remarks>
    /// <param name="fresh">다시 감지한 상자</param>
    /// <param name="known">첫 감지의 블록·상자 자리들</param>
    /// <returns>아는 자리면 true</returns>
    internal static bool Known(Rect fresh, IReadOnlyList<Rect> known)
    {
        long area = (long)fresh.Width * fresh.Height;
        if (area <= 0) return true;
        // 겹친 자리를 상자 크기 판에 칠해 넓이를 셈 (블록 상자와 감지기 상자처럼 서로 겹친 자리를 두 번 안 셈)
        using var covered = new Mat(fresh.Height, fresh.Width, MatType.CV_8UC1, Scalar.Black);
        foreach (var k in known)
        {
            var both = k & fresh;
            if (both.Width > 0 && both.Height > 0) Cv2.Rectangle(covered, new Rect(both.X - fresh.X, both.Y - fresh.Y, both.Width, both.Height), Scalar.White, -1);
        }
        return Cv2.CountNonZero(covered) >= KnownShare * area;
    }

    /// <summary>블록의 획 중 남의 블록 상자 안에 든 몫</summary>
    /// <remarks>남의 상자 안은 늦게 지울 때 안 건드림 (기존 블록의 픽셀). 몫이 크면 글이 반쯤 남은 채 번역이 얹힘</remarks>
    /// <param name="mask">글자 마스크 (쪽 크기, 0이 아니면 획)</param>
    /// <param name="block">블록 상자</param>
    /// <param name="others">남의 블록 상자들</param>
    /// <returns>남의 상자 안에 든 획의 몫 (0~1), 획이 없거나 상자가 그림 밖이면 1</returns>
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

    /// <summary>늦은 블록을 제 자리에서 다 지울 수 있는지 (획이 남의 블록 상자에 <see cref="LostStrokeShare"/> 넘게 안 걸침)</summary>
    /// <param name="mask">글자 마스크 (쪽 크기)</param>
    /// <param name="block">블록 상자</param>
    /// <param name="others">남의 블록 상자들</param>
    /// <returns>지울 수 있으면 true</returns>
    internal static bool Erasable(Mat mask, Rect block, IReadOnlyList<Rect> others) => StrokesInOthers(mask, block, others) <= LostStrokeShare;

    /// <summary>늦은 블록을 지울 때 건드려도 되는 자리: 상자의 <see cref="ReachRatio"/>배 창과 상자 둘레 <see cref="ReachPad"/>px 중 넓은 쪽 (그림 안)</summary>
    /// <param name="box">블록 상자</param>
    /// <returns>건드려도 되는 자리</returns>
    internal static Rect Reach(Rect box, int width, int height) =>
        (BubbleSolver.Enlarge(box, ReachRatio, width, height) | new Rect(box.X - ReachPad, box.Y - ReachPad, box.Width + 2 * ReachPad, box.Height + 2 * ReachPad))
        & new Rect(0, 0, width, height);

    /// <summary>늦은 블록들의 지울 획을 고름: 본 단계와 같은 방식 (<see cref="EmbeddedTranslator.PrepareStrokes"/>)으로, 마스크마다 따로</summary>
    /// <remarks>상자 밖으로 나간 제 획(하트 끝·삐침)도 지움. 남의 첫 감지 블록 상자 안의 획과 주인 없는 획은 빼고, 상자 안의 놓친 획은 더함.
    /// 첫 감지의 마스크에서는 본 단계가 이미 지운 획을 뺌 (지운 옆 블록의 획 조각이 다시 지워지지 않게)</remarks>
    /// <param name="img">지금 그림 (놓친 획을 찾는 데 씀)</param>
    /// <param name="jobs">늦은 블록의 자리와 그 획이 든 글자 마스크 (첫 감지의 것 또는 다시 감지한 것)</param>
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

    /// <summary>글의 먹이 지울 획에 덮인 몫을 잼 (덜 덮였으면 지워도 글자 조각이 남음)</summary>
    /// <remarks>먹 = 획 색에 가까운 픽셀 중 지울 획 안쪽에 닿은 덩어리 (바탕 색은 감지기 마스크 가장자리의 중앙값, 획 색은 마스크 안 밝기의 끝값 중 바탕에서 먼 쪽: 검은 글·흰 글 다 잼).
    /// 남는 글 = 덜 덮인 먹 중 ① 창(상자의 <see cref="InkWindow"/>배) 안에 온전히 든 조각 (잘린 획) ② 감지기 마스크는 덮었는데 지울 획에서 빠진 것 (남의 블록 상자 안이라 못 지움).
    /// 창 밖까지 이어진 조각은 글에 닿은 풍선 테두리·바탕·지나가는 선이라 안 셈. 그래서 놓친 획이 그런 선에 닿은 경우는 상자 안의 몫(InBox)으로 따로 봄.
    /// 획과 바탕의 밝기가 안 갈리면 못 재므로 0</remarks>
    /// <param name="img">글을 지우기 전 그림</param>
    /// <param name="plan">지울 획 마스크 (쪽 크기, <see cref="LateStrokes"/>)</param>
    /// <param name="raw">그 블록의 감지기 글자 마스크 (쪽 크기)</param>
    /// <param name="box">블록 상자</param>
    /// <returns>Covered = 덮인 먹 ÷ (덮인 먹 + 남는 글), InBox = 상자(가장자리 <see cref="InkBoxInset"/> 줄임) 안의 먹 중 덮인 몫, Paper = 바탕의 밝기 (못 재면 셋 다 0)</returns>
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
        // 바탕 색은 마스크 가장자리 한 줄에서 (감지기 마스크는 획보다 넓어 가장자리는 종이), 획 색은 마스크 안의 밝기 끝값 중 바탕에서 먼 쪽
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
        // 지울 획 안쪽에 닿은 먹 덩어리가 그 글의 획 (마스크의 불린 가장자리에만 걸친 선은 아님)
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

    /// <summary>늦은 블록을 지운 자리가 상했는지: 종이였던 곳이 둘레의 무늬·그림으로 메워졌거나, 상자 밖의 먹(풍선 테두리)이 같이 지워짐</summary>
    /// <remarks>풍선 판정이 못 읽는 풍선은 마스크가 풍선을 통째로 덮기도 해서, 둘레가 무늬면 풍선 안까지 무늬로 메워져 풍선이 사라짐.
    /// 다시 감지한 마스크는 글에 붙은 풍선 테두리까지 덮기도 해서 풍선에 구멍이 남. 그런 블록은 그대로 둠</remarks>
    /// <param name="before">늦은 블록을 지우기 전 그림</param>
    /// <param name="after">지운 그림</param>
    /// <param name="area">그 블록이 건드려도 되는 자리 (<see cref="Reach"/>)</param>
    /// <param name="forbidden">안 옮길 자리 (남의 블록 상자, 거기는 안 봄)</param>
    /// <param name="paper">바탕의 밝기 (<see cref="InkCovered"/>)</param>
    /// <param name="box">블록 상자</param>
    /// <returns>바뀐 픽셀 중 종이였다가 크게 달라진 것이 <see cref="SpoilShare"/>를 넘거나, 상자 밖에서 지워진 먹이 상자 안의 <see cref="EdgeLossMax"/>를 넘으면 true</returns>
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
        // 상자 (여유만큼 넓힘)의 자리, area 좌표로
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

    /// <summary>본 단계가 지운 블록의 지운 자리가 멀쩡한지 (번역기가 효과음으로 표시했지만 목소리 꼴이라 안 되돌릴 블록을 고를 때)</summary>
    /// <remarks>전엔 원문으로 되돌려서 상한 자리가 안 보였음. 상했거나 (<see cref="Spoiled"/>) 바탕을 못 재면 전처럼 되돌림</remarks>
    /// <param name="original">지우기 전 그림</param>
    /// <param name="erased">본 단계가 글을 지운 그림</param>
    /// <param name="mask">첫 감지의 글자 마스크</param>
    /// <param name="box">블록 상자</param>
    /// <param name="others">남의 첫 감지 블록 상자들 (거기서 바뀐 것은 그 블록의 것이라 안 봄)</param>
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

    /// <summary>늦은 블록을 지우면 글이 깨끗이 지워질지 (<see cref="InkCovered"/>의 두 값으로)</summary>
    /// <remarks>첫 감지의 마스크(목소리 꼴 블록)는 보통 블록을 지우는 것과 같은 마스크라 상자 안은 따로 안 봄</remarks>
    /// <param name="covered">덮인 몫</param>
    /// <param name="inBox">상자 안의 덮인 몫</param>
    /// <param name="kind">늦은 블록의 종류</param>
    /// <returns>깨끗이 지워지면 true</returns>
    internal static bool Clean(double covered, double inBox, int kind) => covered >= MinInkCovered && (kind != Found || inBox >= MinInkCoveredInBox);

    /// <summary>글만 다시 지울 때 첫 감지 블록이 다시 감지해 찾았던 블록(<see cref="Found"/>)의 글을 통째로 잡은 것인지 찾음</summary>
    /// <remarks>겹친 자리가 양쪽 넓이의 절반 이상일 때만 (그 블록 안의 조각이나 그 블록을 삼킨 큰 상자는 아님). 손으로 옮긴 블록은 자리를 못 믿어 안 봄</remarks>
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

    /// <summary>늦은 블록의 번역을 쓸 수 있는지 (비지 않았고 확인 표시가 안 붙음)</summary>
    /// <remarks>검증에 걸렸거나 다른 번역기로 메운 답은 안 씀 (전엔 깨끗하던 쪽에 확인 표시와 경고가 생김), 그 블록은 전처럼 그대로 둠</remarks>
    /// <param name="translation">번역문</param>
    /// <param name="mark">확인 표시 (<see cref="ReviewMark"/>), 없으면 null이나 ""</param>
    /// <returns>쓸 수 있으면 true</returns>
    internal static bool Usable(string translation, string? mark) => !string.IsNullOrWhiteSpace(translation) && string.IsNullOrEmpty(mark);

    /// <summary>따로 번역한 늦은 블록의 답을 받을지</summary>
    /// <remarks>쓸 수 있는 번역이고 (<see cref="Usable"/>), 번역기가 효과음으로 표시한 글은 목소리 꼴일 때만.
    /// 목소리 꼴은 표시와 상관없이 번역하고 (표시가 돌릴 때마다 달라짐) 문장 꼴은 표시를 따름 (효과음이 번역되면 안 됨)</remarks>
    /// <param name="text">읽은 글</param>
    /// <param name="block">블록 상자</param>
    /// <param name="translation">번역문</param>
    /// <param name="mark">확인 표시, 없으면 null이나 ""</param>
    /// <param name="markedSfx">번역기가 효과음으로 표시했는지</param>
    /// <returns>받으면 true</returns>
    internal static bool Takes(string text, Rect block, int width, int height, string translation, string? mark, bool markedSfx) =>
        Usable(translation, mark) && (!markedSfx || IsVoice(text, block, width, height));

    /// <summary>허락한 자리 안에서만 그림을 옮김 (금지 자리는 그 안이어도 안 건드림)</summary>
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

    /// <summary>늦은 블록을 넣어도 기존 블록의 식자가 그대로인지 봄 (아니면 그 쪽의 늦은 블록을 버림)</summary>
    /// <remarks>두 그림을 실제로 식자해서 봄 (기존 블록만 ↔ 늦은 블록까지).
    /// ① 기존 블록의 자리·크기·줄 폭이 같음 (지운 자리가 풍선 재기에 걸리면 달라짐)
    /// ② 늦은 블록의 상자가 기존 블록의 글 자리와 안 겹침 (겹치면 늦은 글이 설 자리가 없음)
    /// ③ 기존 블록의 글 자리 아래 픽셀이 지우기 전과 같음 (글 색 자동 반전이 그 자리의 밝기를 봄)
    /// ④ 기존 글이 그려진 픽셀이 같음 (<see cref="SameInk"/>: 늦은 글이 기존 글 위에 그려지거나 기존 글이 다르게 그려지면 다름)</remarks>
    /// <param name="before">늦은 블록을 지우기 전 그림 (전과 같은 글 지운 그림)</param>
    /// <param name="after">늦은 블록까지 지운 그림</param>
    /// <param name="existing">기존 블록들</param>
    /// <param name="late">늦은 블록들</param>
    /// <returns>그대로면 true</returns>
    internal static bool KeepsOthers(Mat before, Mat after, IReadOnlyList<TextBlockInfo> existing, IReadOnlyList<TextBlockInfo> late, AppSettings settings) =>
        WhyDropped(before, after, existing, late, settings) == null;

    /// <summary>늦은 블록을 버릴 까닭 (<see cref="KeepsOthers"/>의 조건 중 걸린 것). 시간 기록에만 적음</summary>
    /// <param name="before">늦은 블록을 지우기 전 그림</param>
    /// <param name="after">늦은 블록까지 지운 그림</param>
    /// <param name="existing">기존 블록들</param>
    /// <param name="late">늦은 블록들</param>
    /// <returns>버릴 까닭, 그대로 둬도 되면 null</returns>
    internal static string? WhyDropped(Mat before, Mat after, IReadOnlyList<TextBlockInfo> existing, IReadOnlyList<TextBlockInfo> late, AppSettings settings)
    {
        if (late.Count == 0) return null;
        // 러너가 식자하는 것과 같게 그림 (배율 1: 늦은 단계는 채색을 안 켠 작업에서만 돎)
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
            // 글 자리에 걸친 픽셀 전부 (TextRenderer.DarkBehind가 재는 범위와 같게 바깥으로 올림)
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
    /// <remarks>기존 글의 픽셀 = 기존 블록만 식자한 그림이 식자 전 그림과 다른 곳 (글자와 외곽선). 색 하나라도 다르면 다른 것</remarks>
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
        // 그려진 픽셀(blank가 아님) 중 달라진 픽셀(same이 아님)이 있으면 안 됨
        using var bad = new Mat();
        Cv2.BitwiseOr(blank, same, bad);
        return Cv2.CountNonZero(bad) == bad.Rows * bad.Cols;
    }

    /// <summary>다시 번역한 블록에 전 식자 정보의 고친 글을 옮김 (<see cref="TextBlockInfo.CarryEdits"/>): 기존 블록은 기존 블록끼리, 늦은 블록은 늦은 블록끼리</summary>
    /// <remarks>섞어서 맞추면 같은 글의 늦은 블록 때문에 기존 블록의 짝이 달라짐. 종류가 바뀐 글 (번역기의 효과음 표시가 돌릴 때마다 달라짐)은 원문이 같고 같은 자리일 때만 옮김</remarks>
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

    /// <summary>종류가 바뀐 글의 고친 글을 옮김: 아직 못 받은 블록에 원문이 같고 같은 자리인 옛 블록의 글</summary>
    /// <param name="carried">옮기는 중인 블록들 (직접 고침)</param>
    /// <param name="fresh">옮기기 전의 블록들 (같은 차례, 이미 받은 블록을 가리는 데 씀)</param>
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
