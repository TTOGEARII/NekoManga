using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>글 자리를 그림 조각째 가져올지 본 결과</summary>
internal enum PieceCheck
{
    /// <summary>가져옴 (검열 자국으로 보이는 것은 도려내고 받는 쪽 그대로 둠)</summary>
    Taken,
    /// <summary>두 판이 같은 선을 따라 자를 수 없음 (조각이 너무 넓어짐)</summary>
    NoCleanCut,
    /// <summary>주는 쪽 그림이 없는 자리에 걸침</summary>
    OutsideDonor,
    /// <summary>받는 쪽 글이 주는 쪽에도 그대로 있음 (글이 바뀌는 자리가 아님)</summary>
    SameText,
    /// <summary>주는 쪽에 새 글이 없음 (번역본이 글을 안 넣은 자리 — 받는 쪽 글을 지우기만 하지 않음)</summary>
    NoNewText,
    /// <summary>검열 자국을 가를 수 없음: 자국이 받는 쪽 글 자리에 닿거나(도려내면 받는 쪽 글이 남고, 안 도려내면 자국이 따라옴) 넓게 뭉갠 그림(모자이크)이 있음</summary>
    MarkOverText,
}

/// <summary>조각 안에서 검열 자국으로 본 것의 갈래 (받는 쪽 글 자리에 닿아 조각을 그만둔 까닭)</summary>
internal enum PieceMark
{
    /// <summary>없음</summary>
    None,
    /// <summary>검은 막대</summary>
    Bar,
    /// <summary>톤이 바뀐 면 (비치는 덧칠 등)</summary>
    Tone,
    /// <summary>흰 막대 (새 글이 없는 흰 면·새 글에서 먼 흰 자리)</summary>
    White,
    /// <summary>지워진 그림 선</summary>
    Erased,
    /// <summary>회색으로 뭉갠 그림 (모자이크·흐림)</summary>
    Greyed,
    /// <summary>조각에 안 삼킨 덩어리 (받는 쪽 글에서 멀거나 볼 창 밖으로 이어짐)</summary>
    Far,
}

// 번역본의 말풍선 옮기기 — 둘째 걸음: 획으로 못 옮긴 글 자리를 그림 조각째 가져옴 (퍼즐 조각처럼, 글과 그 바탕을 같이)
internal static partial class EditionOverlay
{
    // ── 조각 자르기 ──
    /// <summary>조각의 끝에서 이만큼(px) 떨어진 띠에 두 판의 차이가 없어야 함 (그 띠를 따라 자르면 이음매가 없음)</summary>
    private const int BandIn = 6, BandOut = 16;
    /// <summary>띠에 있어도 되는 차이 픽셀: 띠 넓이의 이 몫 (바닥 BandFew)</summary>
    private const double BandShare = 0.004;
    private const int BandFew = 12;
    /// <summary>조각을 띠 안쪽으로 이만큼(px) 넓혀 자름</summary>
    private const int PieceGrow = 8;
    /// <summary>블록 상자 둘레로 볼 창(px)과 넓히는 횟수 한도</summary>
    private const int PieceWindow = 260, PieceSteps = 40;
    /// <summary>조각의 넓이 한도: 블록 상자 × PieceBoxes (바닥 PieceAreaMin), 쪽의 PiecePage 몫. 상자가 큰 블록(표지 제목·후기)은 상자 × BigBoxes까지</summary>
    private const int PieceBoxes = 10, PieceAreaMin = 60000;
    private const double PiecePage = 0.06, BigBoxes = 2;
    /// <summary>받는 쪽 글에서 글자 조각 크기 × ReachGlyphs(ReachMin~ReachMax px)보다 먼 차이 덩어리는 조각에 안 넣음 (도려냄)</summary>
    private const double ReachGlyphs = 2.5;
    private const int ReachMin = 80, ReachMax = 200;

    // ── 글이 바뀌는 자리인지 ──
    /// <summary>받는 쪽 글의 먹과 둘레의 밝기 차가 주는 쪽에서 이 몫 아래로 줄어야 글이 사라진 것</summary>
    private const double VanishShare = 0.5;

    // ── 도려낼 검열 자국 (조각 안, 받는 쪽 글 자리 밖) ──
    /// <summary>주는 쪽에서 흰 것(종이)·먹·검정으로 보는 밝기</summary>
    private const int White = 215, InkDark = 100, Black = 60;
    /// <summary>막대: 둘레(1.5~5.5px)의 흰 몫이 BareEdge 미만이고 검정 몫이 BarBlack 이상인 덩어리(반 굵기 ≥ FragmentHalf) 가운데
    /// 곧은 띠(긴 변 ≥ 짧은 변 × BarRatio, 기울어진 네모 채움 ≥ BarFill, 긴 변 ≥ BarLong px — 반 굵기 BarShortHalf 이상이면 BarShortLong px)이거나
    /// 통으로 굵은 덩어리(반 굵기 ≥ BlobHalf, 속 몫 ≥ BlobDeep, 긴 변 ≥ BlobLong px)</summary>
    private const double BareEdge = 0.4, BarBlack = 0.8, BarRatio = 2.5, BarFill = 0.55, BarShortHalf = 7, BlobHalf = 9, BlobDeep = 0.35, BarDeep = 4;
    private const int BarLong = 60, BarShortLong = 45, BlobLong = 120;
    /// <summary>흰 바탕 위의 막대는 이만큼 꽉 차고(기울어진 네모 채움) 긴(px) 띠만 (흰 테를 두른 굵은 글자 획 — 4권 z011 '개'의 ㅐ — 은 채움 0.64)</summary>
    private const double WhiteBarFill = 0.8;
    private const int WhiteBarLong = 100;
    /// <summary>막대 곁 FragmentReach px 안의 흰 테 없는 검은 덩어리(반 굵기 ≥ FragmentHalf)는 막대의 조각으로 봄. 막대에서 FragmentTouch px 안으로 붙은 것은 더 가는 것(반 굵기 ≥ CrumbHalf)도 (그림 선에 끊긴 막대 꼬리).
    /// 막대에서 주는 쪽의 검은 픽셀만 따라 FragmentTouch px 안에 닿는 덩어리도 막대 (그림 선에 갈린 막대 끝)</summary>
    private const int FragmentReach = 24, FragmentTouch = 6;
    private const double FragmentHalf = 5, CrumbHalf = 2.5;
    /// <summary>톤이 바뀐 면(비치는 덧칠·흐린 덧칠 등): 검정·흰 몫이 ToneShare 미만이고 반 굵기 ≥ ToneHalf인 덩어리</summary>
    private const double ToneShare = 0.5, ToneHalf = 6;
    /// <summary>굵은 흰 자리: 밝아진 종이색을 PatchOpen으로 열어 남는 PatchArea 이상의 덩어리. 그 흰 면에 새 글이 PatchInk 몫(바닥 MinInk px)은 있어야 하고,
    /// 새 글에서 글자 조각 크기 × BedGlyphs(BedMin~BedMax px) 넘게 떨어진 것이 PatchFar 이상이면 그 먼 자리는 도려냄</summary>
    private const int PatchOpen = 13, PatchArea = 600, PatchFar = 200, BedMin = 40, BedMax = 120;
    private const double PatchInk = 0.005, BedGlyphs = 1.5;
    /// <summary>지워진 먹(받는 쪽 PaperInk 이하이던 픽셀이 밝아짐): 새 글의 획에서 NearNewInk px 안은 새 글의 테라 뺌.
    /// 밝은 바탕(둘레 평균 PaperMean 이상)의 것은 그림 선을 지운 자국, 종이색이 아닌 데로 바뀐 것은 주는 쪽 흰 자리에서 NearWhite px 넘게 떨어졌을 때 뭉갠 자국(모자이크·흐림 — 둘레 GreyClose/2 px까지)</summary>
    private const int PaperInk = 127, PaperMean = 190, NearNewInk = 6, NearWhite = 24, GreyClose = 15;
    /// <summary>새 글의 근거로 치는 획: 이 크기(px)로 열면 사라지는 새 먹 (그림자를 두른 획·굵은 획까지 — 넓은 바탕은 안 셈)</summary>
    private const int ThinStroke = 15;
    /// <summary>블록 상자 안에서 이 크기(px)로 열면 사라지는 지워진·뭉갠 먹은 감지기가 못 잡은 받는 쪽 글의 획 (굵은 줄표까지)</summary>
    private const int BoxStroke = 15;
    /// <summary>블록 상자 안에서 이어진 글 색 먹 덩어리의 이 몫 넘게 글 마스크 안이면 마스크 밖의 끝도 감지기가 못 잡은 글 획 (자국으로 안 봄)</summary>
    private const double TipShare = 0.6;
    /// <summary>도려낼 때 둘레로 더 넓히는 px</summary>
    private const int CutMargin = 3;
    /// <summary>막대가 아닌 자국은 넓이 BigMark px 이상·반 굵기 BigHalf 이상인 덩어리만 글 자리에 닿았는지 봄 (잔 부스러기·가는 선은 도려내기만 함).
    /// 뭉갠 그림은 넓힌 면의 반 굵기가 MosaicHalf 이상이면 모자이크 (가는 선이 뭉개진 것은 아님)</summary>
    private const int BigMark = 2000;
    private const double BigHalf = 4, MosaicHalf = 12;

    // ── 검열 감지기로 다시 보기 (5판 — 규칙이 그만두려는 조각만) ──
    /// <summary>감지기 마스크를 이만큼(px) 넓혀 씀 (검출의 가장자리가 막대보다 조금 안쪽)</summary>
    internal const int OracleGrow = 6;
    /// <summary>규칙이 막대로 본 덩어리가 감지기 검출(넓힌 것)에서 이만큼(px) 안이면 같은 검열 (나란히 그은 막대 가운데 감지기가 놓친 것 — 실제 4권 77쪽 40px. 글 획은 172px 넘게 떨어짐)</summary>
    private const int OracleNear = 48;
    /// <summary>감지기 곁의 막대 꼴은 긴 변이 이만큼(px)이면 됨 (실제 4권 77쪽의 놓친 막대 44.9px — 곁의 글자 조각은 띠 꼴이 아님)</summary>
    private const int NearBarLong = 36;
    /// <summary>남긴 막대 곁(OracleNear px)의 곧은 띠가 그 막대와 이 각도(도) 안으로 나란하면 같은 빗금 묶음 (실제 4권 65쪽 — 감지기가 묶음의 한 줄만 찾음). 띠는 긴 변 ≥ 짧은 변 × ChainRatio·반 굵기 ≥ ChainHalf (결이 진 넷째 줄 40×18px·반 굵기 4.8)</summary>
    private const double ParallelDeg = 15, ChainRatio = 2, ChainHalf = 4;
    /// <summary>막대를 길이 방향으로 이어 갈 길이(px)와, 이어 갈 가로줄(막대 폭)에서 주는 쪽 검정이어야 하는 몫 (막대 끝이 곁의 글 획과 붙어 글로 남던 것 — 실제 4권 65쪽)</summary>
    private const int AxisReach = 32;
    private const double AxisSolid = 0.8;
    /// <summary>규칙이 옮기려는 조각이 감지 검출 안의 새 먹을 이만큼(px) 옮기면 감지기로 다시 봄 (글 획에 붙어 글로 본 막대 — 실제 1권 61쪽 4,500px, 막대 곁 글 획 끝은 수십 px)</summary>
    private const int CensorCopied = 200;
    /// <summary>감지기가 못 본 막대도 자국으로 보는 꼴: 흰 테 없이 꽉 차고(GeoFill) 굵고(반 굵기 GeoHalf) 긴(GeoLong px) 곧은 띠 (실제 4권 77쪽 — 채움 0.80·0.83, 긴 변 116·90)</summary>
    private const double GeoFill = 0.78, GeoHalf = 7;
    private const int GeoLong = 80;
    /// <summary>다시 볼 때 자국을 받는 쪽 글 둘레 띠 안으로 이만큼(px) 이어 도려냄 (띠 안으로 들어온 자국의 끝)</summary>
    private const int RingGrow = 8;
    /// <summary>도려낸 자리 밑에 남는 받는 쪽 글 획이 이보다(px) 많으면 그 자리는 그대로 둠 (메우기엔 넓음)</summary>
    internal const int RemnantMax = 1500;
    /// <summary>받는 쪽 글 자리 안의 굵은 검은 덩어리 가운데 받는 쪽도 검던 몫이 SolidOld 아래면 번역본이 새로 칠한 것. 넓이 SolidArea px 이상·볼록한 몫(볼록 껍질 대비) SolidConvex 이상인 것만 (굵은 획이 겹친 자리는 작거나 오목함)</summary>
    private const double SolidOld = 0.5, SolidConvex = 0.9;
    private const int SolidArea = 1000;
    /// <summary>다시 볼 때 자를 선을 찾는 넓은 볼 창(px)·조각 넓이 한도(쪽의 몫)·띠에 있어도 되는 차이의 몫 (망점이 조금 어긋난 띠)</summary>
    private const int PieceWindowWide = 640;
    private const double PiecePageWide = 0.15, BandShareWide = 0.012;

    /// <summary>진단용: 조각을 본 자리마다 (블록 번호, 갈래 그림)을 받음. 갈래 그림은 볼 창 크기 CV_8UC3, 차이만 그림 (원고 그림 없음 — <see cref="DrawTrace"/>)</summary>
    [ThreadStatic] internal static Action<int, Mat>? PieceTrace;

    /// <summary>블록의 받는 쪽 글: 어두운 글인지, 글자 조각 크기</summary>
    private readonly record struct BlockInk(bool Dark, double Glyph);

    /// <summary>블록 상자 안의 받는 쪽 글의 색·크기를 잼</summary>
    private static BlockInk InkOf(Mat a, Mat textMask, Rect r)
    {
        using var ar = new Mat(a, r);
        using var tr = new Mat(textMask, r);
        using var ink = new Mat();
        bool dark = DarkText(ar, tr);
        Cv2.Threshold(ar, ink, 127, 255, dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
        Cv2.BitwiseAnd(ink, tr, ink);
        return new BlockInk(dark, InkSize(ink).Piece);
    }

    /// <summary>획으로 못 옮긴 글 자리를 그림 조각째 가져옴 (글과 그 바탕을 같이, 검열 자국은 도려냄)</summary>
    /// <remarks>조각 = 블록 상자에서 시작해 둘레 띠에 두 판의 차이가 없을 때까지 닿은 차이 덩어리를 삼키며 넓힌 것 (받는 쪽 글에서 먼 덩어리는 안 삼킴).
    /// 두 판이 같은 선을 따라 잘라 주는 쪽 그림을 통째로 얹으니 톤·그림 위의 글, 흰 바탕(테·구름·글 상자)을 깐 글도 옮겨짐.
    /// 조각 안의 검열 자국(막대·흰 막대·지워진 선·뭉갠 자국·톤이 바뀐 면)은 도려내 받는 쪽 그대로 둠(<see cref="CheckPiece"/>).
    /// 자국이 받는 쪽 글 자리에 닿아 가를 수 없으면 그 자리는 통째로 그대로 둠</remarks>
    /// <param name="area">차이 덩어리마다의 넓이</param>
    /// <param name="boxOf">차이 덩어리마다의 상자</param>
    /// <param name="outcome">블록마다의 결과 (가져온 자리는 MovedAsPiece로 고침)</param>
    /// <param name="given">감지기가 준 블록 수 (그 뒤는 마스크에만 있는 글에 더한 블록 — 엄하게 봄)</param>
    /// <param name="hadInk">블록마다 글자 색 먹이 있었는지</param>
    /// <param name="checks">블록마다 조각을 본 결과 (안 본 자리는 null)</param>
    /// <param name="cut">블록마다 조각에서 도려낸 픽셀 수</param>
    /// <param name="why">블록마다 조각을 그만둔 자국의 갈래 (그만두지 않았으면 None)</param>
    /// <param name="pieces">가져올 조각의 픽셀 (CV_8UC1, 여기에 더함)</param>
    /// <param name="bars">막대로 본 자리 (CV_8UC1, 여기에 더함 — 어느 조각에서도·획으로도 안 옮김)</param>
    private static void TakePieces(Mat a, Mat b, Mat diff, Mat labels, int[] area, Rect[] boxOf, Mat textMask, Mat? valid, IReadOnlyList<Rect> blocks, int given, Rect page,
        OverlayOutcome?[] outcome, bool[] hadInk, PieceCheck?[] checks, int[] cut, PieceMark[] why, bool[] second, Mat pieces, Mat bars, Mat fill, Func<Mat?>? oracleOf)
    {
        // 획으로 못 옮긴 자리 전부: 옮긴 자리·두 판이 같은 자리가 아닌 것 (결과가 안 정해진 것은 종이 위가 아닌 글 — 먹이 있으면 봄)
        bool Left(int i) => outcome[i] == null ? hadInk[i] : outcome[i] is not (OverlayOutcome.Moved or OverlayOutcome.SameInBoth);
        if (!Enumerable.Range(0, blocks.Count).Any(Left)) return;
        using var mean = new Mat();
        Cv2.Blur(a, mean, new Size(15, 15));
        using var text7 = new Mat();
        using (var k15 = Ellipse(15)) Cv2.Dilate(textMask, text7, k15);
        // 받는 쪽 글 자리에 감지기가 못 잡은 글 획의 끝(블록 상자 안)도 넣음
        AddTips(a, textMask, blocks, page, text7);

        // 블록 하나의 조각을 한 번 봄 (wide = 넓은 창·한도, loose = 띠에 차이를 조금 더 허용, oracle = 그 쪽 번역본의 검열 마스크 — 있으면 감지기로 다시 보는 것)
        PieceTry Look(int i, Rect r, BlockInk ink, int reach, bool strict, bool wide, bool loose, Mat? oracle)
        {
            var t = new PieceTry { Win = WindowFor(r, reach, page, boxOf, area, wide) };
            using var excluded = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Piece = PieceAround(diff, labels, area, textMask, blocks, outcome, i, r, t.Win, page, reach, excluded, wide, loose);
            if (t.Piece == null) { t.Check = PieceCheck.NoCleanCut; return t; }
            if (valid != null)
            {
                // 주는 쪽 그림이 없는 자리에 걸친 조각은 못 가져옴
                using var have = new Mat(valid, t.Win);
                using var gap = new Mat();
                Cv2.BitwiseNot(have, gap);
                Cv2.BitwiseAnd(gap, t.Piece, gap);
                if (Cv2.CountNonZero(gap) > 0) { t.Check = PieceCheck.OutsideDonor; return t; }
            }
            t.Carve = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Bars = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Remnant = oracle == null ? null : new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Trace = PieceTrace == null ? null : new Mat(t.Win.Size, MatType.CV_8UC3, Scalar.All(235));
            using var oracleWin = oracle == null ? null : new Mat(oracle, t.Win);
            t.Check = CheckPiece(a, b, diff, textMask, text7, mean, t.Piece, excluded, ink, r, t.Win, strict, t.Carve, t.Bars, t.Trace, out t.Mark, oracleWin, t.Remnant);
            return t;
        }

        for (int i = 0; i < blocks.Count; i++)
        {
            if (!Left(i)) continue;
            var r = blocks[i] & page;
            if (r.Width < 2 || r.Height < 2) continue;
            var ink = InkOf(a, textMask, r);
            // 마스크에만 있는 글(더한 블록)은 엄하게 봄: 글이 바뀌는 자리가 아니면 조각을 볼 것 없고(먼저 봄 — 그런 자리가 많음), 조각에 자국이 하나라도 있으면 그만둠
            bool strict = i >= given;
            if (strict && !BaseTextGoes(a, b, textMask, r, ink.Dark, out _)) { checks[i] = PieceCheck.SameText; continue; }
            int reach = (int)Math.Clamp(Math.Round(ReachGlyphs * ink.Glyph), ReachMin, ReachMax);
            var look = Look(i, r, ink, reach, strict, false, false, null);
            // 규칙만으로 그만두려는 조각(규칙이 막대로 본 글 획·새 글 없는 자리·창 밖으로 이어진 차이)과 규칙이 옮기려는 조각에 감지기가 찾은 검열의 먹이 든 것(글 획에 붙어 글로 본 막대)은
            // 그 쪽 번역본의 검열 감지기로 다시 봄. 감지기가 없으면 그대로
            Mat? oracle = null;
            bool again = look.Check is PieceCheck.NoCleanCut or PieceCheck.NoNewText or PieceCheck.MarkOverText
                ? (oracle = oracleOf?.Invoke()) != null
                : look.Check == PieceCheck.Taken && (oracle = oracleOf?.Invoke()) != null && CopiesCensor(a, b, look, oracle);
            if (again)
            {
                // 자를 선이 없으면 넓은 창·한도로, 띠에 잔 차이(조금 어긋난 망점)를 조금 더 허용해 다시 자름
                bool noCut = look.Check == PieceCheck.NoCleanCut;
                bool far = look.Mark == PieceMark.Far;
                look.Dispose();
                look = Look(i, r, ink, reach, strict, noCut || far, noCut, oracle!);
                // 창 밖으로 이어진 차이(번역본의 큰 효과음 등)가 남는 받는 쪽 획을 덮으면 넓은 창으로 한 번 더
                if (look.Check == PieceCheck.MarkOverText && look.Mark == PieceMark.Far && !(noCut || far))
                {
                    look.Dispose();
                    look = Look(i, r, ink, reach, strict, true, false, oracle!);
                }
                second[i] = true;
            }
            using (look)
            {
                checks[i] = look.Check;
                why[i] = look.Mark;
                if (look.Trace != null) PieceTrace?.Invoke(i, look.Trace);
                // 막대로 본 자리는 조각을 그만둬도 적어 둠 (다른 조각·획 걸음으로도 안 옮김)
                if (look.Bars != null)
                    using (var slot = new Mat(bars, look.Win)) Cv2.BitwiseOr(slot, look.Bars, slot);
                if (look.Check != PieceCheck.Taken) continue;
                // 도려낸 자리는 받는 쪽 그대로
                var piece = look.Piece!;
                var carve = look.Carve!;
                using (var keep = new Mat())
                {
                    Cv2.BitwiseNot(carve, keep);
                    Cv2.BitwiseAnd(carve, piece, carve);
                    cut[i] = Cv2.CountNonZero(carve);
                    Cv2.BitwiseAnd(piece, keep, piece);
                }
                using (var slot = new Mat(pieces, look.Win)) Cv2.BitwiseOr(slot, piece, slot);
                // 도려낸 자리 밑에 남는 받는 쪽 획은 얹은 뒤 메움
                if (look.Remnant != null)
                    using (var slot = new Mat(fill, look.Win)) Cv2.BitwiseOr(slot, look.Remnant, slot);
                outcome[i] = OverlayOutcome.MovedAsPiece;
            }
        }
        // 제 조각은 그만뒀어도 다른 블록의 조각에 든 블록은 가져온 자리 (그 조각의 잣대로는 괜찮았던 것)
        for (int i = 0; i < blocks.Count; i++)
        {
            if (!Left(i)) continue;
            var r = blocks[i] & page;
            if (r.Width < 2 || r.Height < 2) continue;
            using var had = new Mat(pieces, r);
            if (Cv2.CountNonZero(had) < OwnCover * r.Width * r.Height) continue;
            outcome[i] = OverlayOutcome.MovedAsPiece;
            checks[i] = PieceCheck.Taken;
        }
    }


    /// <summary>블록 하나의 조각을 한 번 본 결과 (창 좌표의 조각·도려낼 자리·막대·남는 받는 쪽 획·갈래 그림)</summary>
    private sealed class PieceTry : IDisposable
    {
        public PieceCheck Check;
        public PieceMark Mark;
        public Rect Win;
        public Mat? Piece, Carve, Bars, Remnant, Trace;

        public void Dispose()
        {
            Piece?.Dispose();
            Carve?.Dispose();
            Bars?.Dispose();
            Remnant?.Dispose();
            Trace?.Dispose();
        }
    }

    /// <summary>블록 둘레의 조각을 구함: 둘레 띠에 차이가 없을 때까지, 띠에 닿은 차이 덩어리를 통째로 삼키며 넓힘</summary>
    /// <remarks>띠가 깨끗함 = 띠에 닿은 것이 잔 부스러기(MinBlob 미만의 덩어리) 몇 픽셀뿐. 획만 한 덩어리는 한 픽셀만 닿아도 삼킴 (조각 밖에 획 끝이 남지 않게).
    /// 받는 쪽 글에서 reach px보다 먼 덩어리와 창의 안쪽 끝에 닿는 덩어리(끝을 못 봄)는 안 삼키고 excluded에 적음 — 조각에서 도려냄
    /// (그런 잔 부스러기는 띠의 차이로 셈 — 온통 다른 쪽은 자를 선이 없음).
    /// 띠가 깨끗해도 남는 옆 블록의 글을 일부만 덮으면 그 블록을 통째로 넣고 더 넓힘 (반쯤 바뀐 블록을 안 남김)</remarks>
    /// <param name="area">차이 덩어리마다의 넓이</param>
    /// <param name="self">이 블록의 번호</param>
    /// <param name="r">블록 상자</param>
    /// <param name="win">볼 창 (쪽 좌표)</param>
    /// <param name="reach">이보다 받는 쪽 글에서 먼 덩어리는 안 삼킴 (px)</param>
    /// <param name="excluded">안 삼킨 덩어리의 픽셀 (창 크기 CV_8UC1, 여기에 적음)</param>
    /// <returns>조각 (창 크기 CV_8UC1, 받는 쪽이 치움). 너무 커지면 null</returns>
    private static Mat? PieceAround(Mat diff, Mat labels, int[] area, Mat textMask, IReadOnlyList<Rect> blocks, OverlayOutcome?[] outcome, int self, Rect r, Rect win, Rect page,
        int reach, Mat excluded, bool wide = false, bool loose = false)
    {
        using var diffWin = new Mat(diff, win);
        using var labelsWin = new Mat(labels, win);
        using var maskWin = new Mat(textMask, win);
        // 덩어리마다 받는 쪽 글까지 가장 가까운 거리와, 창의 안쪽 끝(쪽의 끝이 아닌 곳)에 닿는지
        var nearest = new Dictionary<int, float>();
        var atEdge = new HashSet<int>();
        using (var noText = new Mat())
        using (var toText = new Mat())
        {
            Cv2.BitwiseNot(maskWin, noText);
            Cv2.DistanceTransform(noText, toText, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            bool top = win.Top > page.Top, bottom = win.Bottom < page.Bottom, left = win.Left > page.Left, right = win.Right < page.Right;
            unsafe
            {
                int rows = labelsWin.Rows, cols = labelsWin.Cols;
                for (int y = 0; y < rows; y++)
                {
                    int* l = (int*)labelsWin.Ptr(y);
                    float* d = (float*)toText.Ptr(y);
                    bool edgeRow = (top && y == 0) || (bottom && y == rows - 1);
                    for (int x = 0; x < cols; x++)
                    {
                        int k = l[x];
                        if (k == 0) continue;
                        if (!nearest.TryGetValue(k, out float best) || d[x] < best) nearest[k] = d[x];
                        if (edgeRow || (left && x == 0) || (right && x == cols - 1)) atEdge.Add(k);
                    }
                }
            }
        }
        bool Takeable(int k) => !atEdge.Contains(k) && nearest.TryGetValue(k, out float d) && d <= reach;
        var shut = new HashSet<int>();
        using var region = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using (var seed = new Mat(region, new Rect(r.X - win.X, r.Y - win.Y, r.Width, r.Height))) seed.SetTo(Scalar.All(255));
        double limit = AreaLimit(r, page, wide);
        double bandShare = loose ? BandShareWide : BandShare;
        using var outside = new Mat();
        using var away = new Mat();
        for (int step = 0; step < PieceSteps; step++)
        {
            // 창 끝에 닿았는데 거기가 쪽의 끝이 아니면 그 너머를 못 봄. 너무 커진 것도 그만둠
            if (TouchesInnerEdge(region, win, page) || Cv2.CountNonZero(region) > limit) return null;
            // 모은 자리까지의 거리로 띠(BandIn~BandOut)와 조각(PieceGrow 안)을 가림
            Cv2.BitwiseNot(region, outside);
            Cv2.DistanceTransform(outside, away, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            var ids = new HashSet<int>();
            int bandPx = 0, hit = 0;
            bool stroke = false;
            unsafe
            {
                int rows = region.Rows, cols = region.Cols;
                for (int y = 0; y < rows; y++)
                {
                    float* d = (float*)away.Ptr(y);
                    byte* df = (byte*)diffWin.Ptr(y);
                    int* l = (int*)labelsWin.Ptr(y);
                    for (int x = 0; x < cols; x++)
                    {
                        if (d[x] <= BandIn || d[x] > BandOut) continue;
                        bandPx++;
                        if (df[x] == 0) continue;
                        int k = l[x];
                        // 안 삼킬 덩어리(획만 한 것)는 띠의 차이로 안 셈 (도려냄). 안 삼킬 잔 부스러기는 띠의 차이로 셈
                        if (shut.Contains(k)) continue;
                        if (!Takeable(k))
                        {
                            if (area[k] >= MinBlob) shut.Add(k);
                            else hit++;
                            continue;
                        }
                        hit++;
                        if (ids.Add(k) && area[k] >= MinBlob) stroke = true;
                    }
                }
            }
            if (hit > Math.Max(BandFew, bandShare * bandPx) || stroke)
            {
                // 띠가 지저분한데 삼킬 덩어리가 없음 (먼 잔 부스러기뿐): 깨끗이 자를 선이 없음
                if (ids.Count == 0) return null;
                // 띠에 닿은 덩어리를 통째로 삼킴
                unsafe
                {
                    int rows = region.Rows, cols = region.Cols;
                    for (int y = 0; y < rows; y++)
                    {
                        byte* rg = (byte*)region.Ptr(y);
                        int* l = (int*)labelsWin.Ptr(y);
                        for (int x = 0; x < cols; x++)
                            if (l[x] > 0 && ids.Contains(l[x])) rg[x] = 255;
                    }
                }
                continue;
            }
            // 띠가 깨끗함: 띠 안쪽까지 넓혀 자름
            var piece = new Mat();
            Cv2.Threshold(away, piece, PieceGrow, 255, ThresholdTypes.BinaryInv);
            piece.ConvertTo(piece, MatType.CV_8UC1);
            if (!TakeHalfCoveredBlocks(region, piece, diffWin, maskWin, blocks, outcome, self, win))
            {
                if (shut.Count > 0)
                    unsafe
                    {
                        int rows = excluded.Rows, cols = excluded.Cols;
                        for (int y = 0; y < rows; y++)
                        {
                            byte* ex = (byte*)excluded.Ptr(y);
                            int* l = (int*)labelsWin.Ptr(y);
                            for (int x = 0; x < cols; x++)
                                if (l[x] > 0 && shut.Contains(l[x])) ex[x] = 255;
                        }
                    }
                return piece;
            }
            piece.Dispose();
        }
        return null;
    }

    /// <summary>조각의 넓이 한도: 블록 상자 × PieceBoxes (바닥 PieceAreaMin), 쪽의 PiecePage 몫을 안 넘음 — 상자가 큰 블록은 상자 × BigBoxes까지 (조각은 상자에서 시작함)</summary>
    private static double AreaLimit(Rect r, Rect page, bool wide = false) => wide
        ? Math.Max(PiecePageWide * page.Width * page.Height, BigBoxes * r.Width * r.Height)
        : Math.Max(Math.Min(Math.Max((double)PieceBoxes * r.Width * r.Height, PieceAreaMin), PiecePage * page.Width * page.Height), BigBoxes * r.Width * r.Height);

    /// <summary>조각을 볼 창: 블록 상자 둘레 PieceWindow px에, 블록에서 reach px 안에 걸친 차이 덩어리(조각 한도 안의 것)의 상자를 더함</summary>
    /// <remarks>글에 이어진 덩어리가 창 밖으로 조금 넘쳐 못 자르는 일이 없게 (창 밖으로 이어진 덩어리는 안 삼킴)</remarks>
    private static Rect WindowFor(Rect r, int reach, Rect page, Rect[] boxOf, int[] area, bool wide = false)
    {
        int margin = wide ? PieceWindowWide : PieceWindow;
        var win = new Rect(r.X - margin, r.Y - margin, r.Width + 2 * margin, r.Height + 2 * margin);
        var near = new Rect(r.X - reach, r.Y - reach, r.Width + 2 * reach, r.Height + 2 * reach);
        double limit = AreaLimit(r, page, wide);
        const int pad = BandOut + PieceGrow;
        for (int k = 1; k < boxOf.Length; k++)
        {
            // 조각 한도보다 큰 덩어리는 어차피 못 삼킴
            if (area[k] > limit || !boxOf[k].IntersectsWith(near)) continue;
            win = win.Union(new Rect(boxOf[k].X - pad, boxOf[k].Y - pad, boxOf[k].Width + 2 * pad, boxOf[k].Height + 2 * pad));
        }
        return win & page;
    }

    /// <summary>조각이 남는 옆 블록의 글(글 마스크 아래의 차이)을 일부만 덮으면 그 블록의 상자를 모은 자리에 더함</summary>
    /// <returns>더한 블록이 있으면 true (더 넓혀 봐야 함)</returns>
    private static bool TakeHalfCoveredBlocks(Mat region, Mat piece, Mat diffWin, Mat maskWin, IReadOnlyList<Rect> blocks, OverlayOutcome?[] outcome, int self, Rect win)
    {
        bool added = false;
        for (int j = 0; j < blocks.Count; j++)
        {
            // 옮기는 블록은 제 글이 통째로 바뀌니 볼 것 없음
            if (j == self || outcome[j] is OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece) continue;
            var rj = blocks[j] & win;
            if (rj.Width < 2 || rj.Height < 2) continue;
            var here = new Rect(rj.X - win.X, rj.Y - win.Y, rj.Width, rj.Height);
            int own = 0, got = 0;
            using var pieceHere = new Mat(piece, here);
            using var diffHere = new Mat(diffWin, here);
            using var maskHere = new Mat(maskWin, here);
            unsafe
            {
                for (int y = 0; y < here.Height; y++)
                {
                    byte* pc = (byte*)pieceHere.Ptr(y);
                    byte* df = (byte*)diffHere.Ptr(y);
                    byte* mk = (byte*)maskHere.Ptr(y);
                    for (int x = 0; x < here.Width; x++)
                    {
                        if (df[x] == 0 || mk[x] == 0) continue;
                        own++;
                        if (pc[x] != 0) got++;
                    }
                }
            }
            if (got < MinBlob || got < PartLow * own || got >= OwnCover * own) continue;
            using var slot = new Mat(region, here);
            slot.SetTo(Scalar.All(255));
            added = true;
        }
        return added;
    }

    /// <summary>모은 자리가 창의 끝에 닿았는지 (쪽의 끝과 겹친 창 끝은 뺌)</summary>
    private static bool TouchesInnerEdge(Mat region, Rect win, Rect page)
    {
        bool Any(Rect edge)
        {
            using var strip = new Mat(region, edge);
            return Cv2.CountNonZero(strip) > 0;
        }
        return (win.Top > page.Top && Any(new Rect(0, 0, win.Width, 1)))
            || (win.Bottom < page.Bottom && Any(new Rect(0, win.Height - 1, win.Width, 1)))
            || (win.Left > page.Left && Any(new Rect(0, 0, 1, win.Height)))
            || (win.Right < page.Right && Any(new Rect(win.Width - 1, 0, 1, win.Height)));
    }

    /// <summary>조각을 가져와도 되는지 보고, 조각 안의 검열 자국을 도려낼 자리로 적음</summary>
    /// <remarks>받는 쪽 글이 주는 쪽에서 사라져야(<see cref="TextVanishes"/>) 글이 바뀌는 자리. 글 자리(받는 쪽 글 마스크 7px 불림) 밖에서 달라진 것 가운데
    /// 검열 자국으로 보이는 것은 도려냄: 막대(<see cref="MarkDarkShapes"/>), 톤이 바뀐 면, 새 글이 없는 흰 덩어리·새 글에서 멀리 뻗은 흰 자리(<see cref="MarkWhitePatches"/>),
    /// 지워지거나 뭉개진 그림의 먹, 안 삼킨 덩어리. 나머지(새 글과 그 바탕 — 검은 글을 품은 흰 면·흰 글을 품은 검은 면)는 가져옴.
    /// 주는 쪽에 새 글이 없거나 막대·큰 자국이 글 자리에 닿으면 그만둠 (도려내면 받는 쪽 글이 남음)</remarks>
    /// <param name="text7">받는 쪽 글 마스크를 7px 불린 것 (그 안의 차이는 글 바꿈)</param>
    /// <param name="mean">받는 쪽의 둘레 평균 (15×15)</param>
    /// <param name="piece">조각 (창 크기)</param>
    /// <param name="excluded">조각에 안 삼킨 덩어리 (창 크기)</param>
    /// <param name="ink">블록의 받는 쪽 글</param>
    /// <param name="r">블록 상자 (쪽 좌표)</param>
    /// <param name="strict">자국이 하나라도 있으면 그만둠 (마스크에만 있는 글)</param>
    /// <param name="carve">도려낼 자리 (창 크기, 여기에 적음)</param>
    /// <param name="bars">막대로 본 자리 (창 크기, 둘레 3px까지 — 여기에 적음)</param>
    /// <param name="trace">진단용 갈래 그림 (창 크기 CV_8UC3, 여기에 그림 — 없으면 null)</param>
    /// <param name="touched">글 자리에 닿은 자국의 갈래 (그만뒀을 때만)</param>
    /// <returns>가져와도 되면 Taken, 아니면 그만두는 까닭</returns>
    private static PieceCheck CheckPiece(Mat a, Mat b, Mat diff, Mat textMask, Mat text7, Mat mean, Mat piece, Mat excluded, BlockInk ink, Rect r, Rect win,
        bool strict, Mat carve, Mat bars, Mat? trace, out PieceMark touched, Mat? oracle = null, Mat? remnant = null)
    {
        touched = PieceMark.None;
        if (!BaseTextGoes(a, b, textMask, r, ink.Dark, out int baseInk)) return PieceCheck.SameText;
        using var aw = new Mat(a, win);
        using var bw = new Mat(b, win);
        using var mw = new Mat(mean, win);
        using var dw = new Mat(diff, win);
        using var t7w = new Mat(text7, win);
        using var tw = new Mat(textMask, win);
        var box = new Rect(r.X - win.X, r.Y - win.Y, r.Width, r.Height);
        // 조각 안의 차이를 갈래로 나눔: 어두워진 것(먹만큼 어두운 것 = 새 글의 획), 밝아진 것(밝은 새 먹 = 흰 글), 받는 쪽 글 자리 밖에서 어두워진·밝아진 것,
        // 밝아진 그림의 먹(밝은 바탕의 것 = 지워진 선, 모두 = 뭉갠 먹 후보 — 흰 자리 곁은 나중에 뺌), 주는 쪽의 검은 픽셀. 흰(종이) 픽셀은 창 전체에서 봄
        using var darker = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var newInk = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var newLight = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var darkOut = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var lightOut = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var erased = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var greyed = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var white = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var blackOut = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        unsafe
        {
            for (int y = 0; y < win.Height; y++)
            {
                byte* pc = (byte*)piece.Ptr(y);
                byte* df = (byte*)dw.Ptr(y);
                byte* pa = (byte*)aw.Ptr(y);
                byte* pb = (byte*)bw.Ptr(y);
                byte* t7 = (byte*)t7w.Ptr(y);
                byte* mn = (byte*)mw.Ptr(y);
                byte* dk = (byte*)darker.Ptr(y);
                byte* ni = (byte*)newInk.Ptr(y);
                byte* nl = (byte*)newLight.Ptr(y);
                byte* dout = (byte*)darkOut.Ptr(y);
                byte* lout = (byte*)lightOut.Ptr(y);
                byte* er = (byte*)erased.Ptr(y);
                byte* gr = (byte*)greyed.Ptr(y);
                byte* wh = (byte*)white.Ptr(y);
                byte* bo = (byte*)blackOut.Ptr(y);
                for (int x = 0; x < win.Width; x++)
                {
                    if (pb[x] >= White) wh[x] = 255;
                    if (pc[x] != 0 && t7[x] == 0 && pb[x] <= Black) bo[x] = 255;
                    if (pc[x] == 0 || df[x] == 0) continue;
                    bool inText = t7[x] != 0;
                    if (pb[x] < pa[x] - Tau)
                    {
                        dk[x] = 255;
                        if (pb[x] <= InkDark) ni[x] = 255;
                        if (!inText) dout[x] = 255;
                    }
                    else if (pb[x] > pa[x] + Tau)
                    {
                        if (pb[x] >= 255 - InkDark) nl[x] = 255;
                        if (inText) continue;
                        lout[x] = 255;
                        if (pa[x] <= PaperInk)
                        {
                            if (mn[x] >= PaperMean) er[x] = 255;
                            gr[x] = 255;
                        }
                    }
                }
            }
        }
        // 주는 쪽에 새 글(가는 어두운·밝은 획)이 없으면 받는 쪽 글을 지우기만 하게 됨.
        // 받는 쪽 글이 사라진 자리는 그 글 색의 반대로 바뀌니 그 색의 새 먹은 글 마스크 밖, 받는 쪽에서 그 글 색으로 둘레와 Tau 넘게 다르던 획(과 그 곁 2px)이 아닌 것만 셈 (감지기가 못 잡은 받는 쪽 글자가 지워진 것은 근거가 아님)
        using (var vanish = new Mat())
        {
            using (var stroke = new Mat())
            {
                if (ink.Dark) Cv2.Subtract(mw, aw, stroke); else Cv2.Subtract(aw, mw, stroke);
                Cv2.Threshold(stroke, stroke, Tau, 255, ThresholdTypes.Binary);
                using (var k5 = Ellipse(5)) Cv2.Dilate(stroke, stroke, k5);
                Cv2.BitwiseOr(stroke, tw, vanish);
            }
            Cv2.BitwiseNot(vanish, vanish);
            Cv2.BitwiseAnd(ink.Dark ? newLight : newInk, vanish, vanish);
            // 감지기로 다시 볼 때는 새 글이 없어도 가져옴 — 받는 쪽에만 있는 글(역자 주석 등)은 번역본 그대로 지움 (사용자 2026-12-11 "전부 번역본에서 가져와서")
            if (oracle == null && ThinInk(ink.Dark ? newInk : newLight) + ThinInk(vanish) < Evidence * baseInk) return PieceCheck.NoNewText;
        }
        using var barMarks = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var tones = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var beds = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        // 막대·흰 바탕 위의 막대·톤이 바뀐 면 (어두워진 것). 흰 글을 품은 검은 면은 새 글의 바탕
        MarkDarkShapes(darkOut, darker, white, bw, newInk, newLight, blackOut, tones, barMarks, beds);
        // 톤이 밝아진 면 (종이색이 아닌 데로 밝아짐)
        MarkTones(lightOut, bw, tones);
        // 새 글이 없는 흰 덩어리, 새 글에서 멀리 뻗은 흰 자리 → 흰 바탕(새 글이 든 흰 면)은 남김
        using var whiteIn = new Mat();
        Cv2.BitwiseAnd(white, piece, whiteIn);
        using var whites = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        MarkWhitePatches(lightOut, whiteIn, newInk, ink.Glyph, whites, beds);
        // 받는 쪽 글 자리 안에 번역본이 새로 칠한 굵은 검은 덩어리: 글 자리 밖만 보는 판정이 못 봄 (받는 쪽 획과 겹친 곳이 빠지면 가는 획처럼 보여 새 글로 셀 수 있음)
        // 받는 쪽 글이 흰 글이면 안 봄 (흰 글을 지운 자리에 드러난 검은 그림과 가를 수 없음)
        using var solid = ink.Dark ? SolidDarkInText(aw, bw, t7w, piece) : new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        // 그 덩어리 말고 새 먹이 따로 있는지 (있으면 덩어리는 그 글의 일부 — 꽉 찬 하트·굵은 붓 획 등)
        bool alone = false;
        if (Cv2.CountNonZero(solid) > 0)
            using (var others = new Mat())
            {
                using (var kNear = Ellipse(2 * NearNewInk + 1)) Cv2.Dilate(solid, others, kNear);
                Cv2.BitwiseNot(others, others);
                Cv2.BitwiseAnd(others, newInk, others);
                alone = Cv2.CountNonZero(others) < Evidence * baseInk;
            }
        if (oracle != null)
        {
            // 다시 볼 때: 규칙이 막대·흰 막대로 본 덩어리는 감지기 검출 곁이거나 틀림없는 막대 꼴일 때만 자국 (나머지는 번역본의 글 — 흰 테 없는 붓 획·테 없는 흰 글자)
            using var near = new Mat();
            using (var kNear = Ellipse(2 * OracleNear + 1)) Cv2.Dilate(oracle, near, kNear);
            KeepCensor(barMarks, near);
            KeepCensor(whites, near);
            // 감지 검열 곁의 막대 꼴 덩어리는 흰 테를 둘러도 같은 검열 (규칙이 글로 본 짧은 막대 — 나란히 그은 막대 가운데 감지기가 놓친 것)
            using var blackInText = new Mat();
            Cv2.Threshold(bw, blackInText, Black, 255, ThresholdTypes.BinaryInv);
            Cv2.BitwiseAnd(blackInText, t7w, blackInText);
            AddBarsNear(darkOut, bw, blackInText, near, barMarks);
            // 나란히 그은 빗금 묶음은 남긴 막대에서 한 줄씩 이어 감, 막대는 길이 방향으로 늘인 띠 안의 검정까지
            ChainParallelBars(darkOut, bw, oracle, barMarks);
            // 막대는 RingGrow px 안으로 이어진 주는 쪽 검정까지 막대: 받는 쪽 글 둘레 띠 안의 끝(새 글 먹으로 남아 옮겨지지 않게)과 받는 쪽도 어두워 차이로 덜 잡힌 끝
            using (var ext = new Mat())
            {
                using (var kRing = Ellipse(2 * RingGrow + 1)) Cv2.Dilate(barMarks, ext, kRing);
                using (var blackAll = new Mat())
                {
                    Cv2.Threshold(bw, blackAll, Black, 255, ThresholdTypes.BinaryInv);
                    Cv2.BitwiseAnd(ext, blackAll, ext);
                }
                Cv2.BitwiseAnd(ext, piece, ext);
                Cv2.BitwiseOr(barMarks, ext, barMarks);
            }
            // 글 자리 안의 굵은 검은 덩어리: 그것 말고 새 글이 없으면 감지기가 못 봐도 자국 (새 글의 근거가 그 덩어리뿐), 새 글이 따로 있으면 그 글의 일부(꽉 찬 하트 등)로 봄
            if (!alone) KeepCensor(solid, near);
            Cv2.BitwiseOr(barMarks, solid, barMarks);
            // 감지기가 찾은 자리는 조각 안에서 통째로 막대
            using var found = new Mat();
            Cv2.BitwiseAnd(oracle, piece, found);
            Cv2.BitwiseOr(barMarks, found, barMarks);
        }
        // 감지기 없이 볼 때 새 글이 그 덩어리뿐이면 가를 수 없음 (번역본이 받는 쪽 글 자리에 칠한 것 — 도려내면 받는 쪽 글이 남고 안 도려내면 덩어리가 따라옴)
        else if (alone)
        {
            touched = PieceMark.Bar;
            if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, [(PieceMark.Bar, solid)], solid);
            return PieceCheck.MarkOverText;
        }
        // 막대는 길이 방향으로 늘인 띠 안의 주는 쪽 검정까지 막대 (막대 끝이 곁의 글 획과 붙어 글로 남던 것 — 받는 쪽 글 마스크 안은 안 늘임)
        using (var blackAll = new Mat())
        using (var none = oracle == null ? new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0)) : null)
        {
            Cv2.Threshold(bw, blackAll, Black, 255, ThresholdTypes.BinaryInv);
            Cv2.BitwiseAnd(blackAll, piece, blackAll);
            ExtendAlongAxis(barMarks, oracle ?? none!, blackAll, tw);
        }
        // 블록 상자 안의 가는 지워진·뭉갠 먹은 감지기가 못 잡은 받는 쪽 글의 획 — 자국으로 안 봄 (굵은 것만 자국)
        using (var kBox = Ellipse(BoxStroke))
            foreach (var m in new[] { erased, greyed })
                using (var slot = new Mat(m, box))
                    Cv2.MorphologyEx(slot, slot, MorphTypes.Open, kBox);
        // 새 글의 먹 = 막대·톤으로 본 것을 뺀 새 먹
        using var textInk = new Mat();
        Cv2.BitwiseOr(barMarks, tones, textInk);
        Cv2.BitwiseNot(textInk, textInk);
        Cv2.BitwiseAnd(textInk, newInk, textInk);
        // 새 글의 곁(새 글의 먹 둘레 NearNewInk px·새 글의 바탕)은 지워진 먹·뭉갠 먹·톤에서 뺌 (새 글의 테)
        using (var keep = new Mat())
        {
            using (var kNew = Ellipse(2 * NearNewInk + 1)) Cv2.Dilate(textInk, keep, kNew);
            Cv2.BitwiseOr(keep, beds, keep);
            Cv2.BitwiseNot(keep, keep);
            Cv2.BitwiseAnd(erased, keep, erased);
            Cv2.BitwiseAnd(greyed, keep, greyed);
            Cv2.BitwiseAnd(tones, keep, tones);
        }
        // 주는 쪽 흰 자리 곁 NearWhite px는 흰 바탕의 번진 가장자리라 뭉갠 먹·톤에서 뺌
        using (var keep = new Mat())
        {
            using (var noWhite = new Mat())
            {
                Cv2.BitwiseNot(whiteIn, noWhite);
                Cv2.DistanceTransform(noWhite, keep, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            }
            Cv2.Threshold(keep, keep, NearWhite, 255, ThresholdTypes.Binary);
            keep.ConvertTo(keep, MatType.CV_8UC1);
            Cv2.BitwiseAnd(greyed, keep, greyed);
            Cv2.BitwiseAnd(tones, keep, tones);
        }
        // 종이색이 아닌 데로 뭉개진 먹: 둘레 GreyClose/2 px까지 넓혀 뭉갠 면째 도려냄 (모자이크의 어두워진 칸·흐림)
        if (Cv2.CountNonZero(greyed) > 0)
        {
            using var kClose = Ellipse(GreyClose);
            Cv2.Dilate(greyed, greyed, kClose);
            Cv2.BitwiseAnd(greyed, piece, greyed);
            using var noText = new Mat();
            Cv2.BitwiseNot(t7w, noText);
            Cv2.BitwiseAnd(greyed, noText, greyed);
        }
        using var marks = new Mat();
        Cv2.BitwiseOr(barMarks, tones, marks);
        Cv2.BitwiseOr(marks, whites, marks);
        Cv2.BitwiseOr(marks, erased, marks);
        Cv2.BitwiseOr(marks, greyed, marks);
        // 남길 새 글의 획 (자국이 아닌 새 글의 먹을 1px 넓힘): 도려낼 자리에서 뺌 (막대 곁의 글자를 갉지 않게)
        using var notKept = new Mat();
        using (var notMarks = new Mat())
        {
            Cv2.BitwiseNot(marks, notMarks);
            Cv2.BitwiseAnd(textInk, notMarks, notKept);
            using (var k3 = Ellipse(3)) Cv2.Dilate(notKept, notKept, k3);
            Cv2.BitwiseNot(notKept, notKept);
        }
        using var kCut = Ellipse(2 * CutMargin + 1);
        // 막대는 둘레까지 적음 (번진 가장자리도 안 옮기게)
        Cv2.Dilate(barMarks, bars, kCut);
        Cv2.BitwiseAnd(bars, notKept, bars);
        // 자국이 받는 쪽 글 자리에 닿으면 가를 수 없음 (자국이 글 밑으로 이어짐): 갈래마다 봄, 안 삼킨 덩어리도 같이
        using var spread = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var one = new Mat();
        using var touch = new Mat();
        var kinds = new[] { (PieceMark.Bar, barMarks), (PieceMark.Far, excluded), (PieceMark.Tone, tones), (PieceMark.White, whites), (PieceMark.Erased, erased), (PieceMark.Greyed, greyed) };
        foreach (var (kind, mask) in kinds)
        {
            Cv2.Dilate(mask, one, kCut);
            Cv2.BitwiseOr(spread, one, spread);
            // 새 글 없는 흰 면이 블록 상자 안에 넓으면 번역본이 받는 쪽 글(감지기가 못 잡은 글자의 몸 — 굵은 획·칠한 속)을 지우기만 한 자리 — 도려내면 받는 쪽 글자가 조각나 남음
            if (kind == PieceMark.White)
                using (var inBox = new Mat(mask, box))
                    if (Cv2.CountNonZero(inBox) >= PatchArea)
                    {
                        touched = kind;
                        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, null);
                        return PieceCheck.MarkOverText;
                    }
            // 다시 볼 때는 넓게 뭉갠 그림·글 자리에 닿은 자국으로 그만두지 않음 (도려내고 그 밑에 남는 받는 쪽 획만 봄 — 감지기가 모자이크·막대를 통째로 찾음).
            // 톤이 바뀐 면은 그대로 봄: 도려내면 글 둘레에만 번역본 톤이 남아 이음매가 생기고, 비치는 덧칠은 감지기가 못 봄
            if (oracle != null && kind != PieceMark.Tone) continue;
            // 넓게 뭉갠 그림(모자이크·흐림)은 칸 사이로 새어 나오니 깨끗이 도려낼 수 없음 — 글 자리에 안 닿아도 그만둠
            if (kind == PieceMark.Greyed)
                using (var big = BigOnly(mask, MosaicHalf))
                    if (Cv2.CountNonZero(big) > 0)
                    {
                        touched = kind;
                        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, big);
                        return PieceCheck.MarkOverText;
                    }
            // 막대는 조금만 닿아도 봄. 다른 자국은 큰 덩어리만 (글 둘레의 잔 부스러기·어긋난 선은 도려내기만 함)
            if (kind != PieceMark.Bar)
                using (var big = BigOnly(mask, BigHalf)) Cv2.Dilate(big, one, kCut);
            Cv2.BitwiseAnd(one, t7w, touch);
            if (Cv2.CountNonZero(touch) >= MinBlob)
            {
                touched = kind;
                if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, touch);
                return PieceCheck.MarkOverText;
            }
        }
        // 마스크에만 있는 글은 조각 안에 자국이 하나라도 보이면 그만둠 (가를 근거가 약함). 지운 그림 선은 도려내면 받는 쪽 선이 남을 뿐이라 뺌
        if (strict && oracle == null)
            foreach (var (kind, mask) in kinds)
            {
                if (kind == PieceMark.Erased) continue;
                Cv2.BitwiseAnd(mask, piece, one);
                if (Cv2.CountNonZero(one) == 0) continue;
                touched = kind;
                if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, null);
                return PieceCheck.MarkOverText;
            }
        // 도려낼 자리 = 자국을 넓힌 것에서 남길 새 글의 획을 뺀 것
        Cv2.BitwiseAnd(spread, notKept, carve);
        if (oracle != null)
        {
            // 다시 볼 때: 자국을 받는 쪽 글 둘레 띠 안으로 이어 도려냄 (띠 안으로 들어온 자국의 끝), 감지기가 찾은 자리는 새 글 획이 있어도 통째로
            using (var ring = new Mat())
            {
                Cv2.BitwiseOr(marks, excluded, ring);
                using (var kRing = Ellipse(2 * RingGrow + 1)) Cv2.Dilate(ring, ring, kRing);
                Cv2.BitwiseAnd(ring, t7w, ring);
                using (var notText = new Mat())
                {
                    Cv2.BitwiseNot(tw, notText);
                    Cv2.BitwiseAnd(ring, notText, ring);
                }
                Cv2.BitwiseAnd(ring, notKept, ring);
                Cv2.BitwiseOr(carve, ring, carve);
            }
            using (var found = new Mat())
            {
                Cv2.BitwiseAnd(oracle, piece, found);
                Cv2.Dilate(found, found, kCut);
                Cv2.BitwiseOr(carve, found, carve);
            }
            // 막대 둘레 CutMargin px 안의 주는 쪽 검정은 새 글 곁이어도 도려냄 (막대 끝이 곁의 점·획 때문에 남지 않게)
            using (var core = new Mat())
            using (var blackAll = new Mat())
            {
                Cv2.Dilate(barMarks, core, kCut);
                Cv2.Threshold(bw, blackAll, Black, 255, ThresholdTypes.BinaryInv);
                Cv2.BitwiseAnd(core, blackAll, core);
                Cv2.BitwiseAnd(core, piece, core);
                Cv2.BitwiseOr(carve, core, carve);
            }
            // 도려낸 자리 밑에 남는 받는 쪽 글의 획: 넓으면 그 자리는 그대로 둠 (메우기엔 넓음 — 감지기가 글을 덮은 자리를 검열로 본 것 등), 좁으면 얹은 뒤 메움
            using var left = new Mat();
            Cv2.BitwiseAnd(carve, tw, left);
            Cv2.BitwiseAnd(left, piece, left);
            if (Cv2.CountNonZero(left) > RemnantMax)
            {
                // 감지 자리 밖(규칙이 본 자국) 밑으로도 넓게 남으면 그 자리는 그대로 둠
                using (var byRule = new Mat())
                using (var found = new Mat())
                {
                    Cv2.BitwiseAnd(oracle, piece, found);
                    Cv2.Dilate(found, found, kCut);
                    Cv2.BitwiseNot(found, found);
                    Cv2.BitwiseAnd(left, found, byRule);
                    if (Cv2.CountNonZero(byRule) > RemnantMax)
                    {
                        touched = KindOver(left, kinds, kCut);
                        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, left);
                        return PieceCheck.MarkOverText;
                    }
                }
                // 감지 자리 밑으로 넓게 남으면 도려내지 않고 번역본 조각을 그대로 씀 (사용자 2026-12-11 "번역본 그대로 가져오기" — 감지 자리가 진짜 막대면 같이 옴)
                carve.SetTo(Scalar.All(0));
                bars.SetTo(Scalar.All(0));
                if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, left);
                return PieceCheck.Taken;
            }
            if (remnant != null) Cv2.BitwiseOr(remnant, left, remnant);
        }
        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, null);
        return PieceCheck.Taken;
    }

    /// <summary>블록의 받는 쪽 글이 주는 쪽에서 사라지는지 (<see cref="TextVanishes"/>)</summary>
    /// <param name="baseInk">블록 상자 안 글 마스크 아래의 받는 쪽 글자 색 픽셀 수</param>
    private static bool BaseTextGoes(Mat a, Mat b, Mat textMask, Rect r, bool dark, out int baseInk)
    {
        using var ar = new Mat(a, r);
        using var br = new Mat(b, r);
        using var tr = new Mat(textMask, r);
        using var inkHere = new Mat();
        Cv2.Threshold(ar, inkHere, 127, 255, dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
        Cv2.BitwiseAnd(inkHere, tr, inkHere);
        baseInk = Cv2.CountNonZero(inkHere);
        return TextVanishes(ar, br, inkHere, tr);
    }


    /// <summary>받는 쪽 글 자리(글 마스크 7px 불림)에 감지기가 못 잡은 글 획의 끝을 더함</summary>
    /// <remarks>블록 상자마다, 그 블록 글 색 먹의 이어진 덩어리가 TipShare 넘게 글 마스크 안이면 상자 안의 마스크 밖 끝도 글
    /// (번역본이 그 끝을 지우고 메운 자리를 자국으로 안 봄). 큰 그림 면에 이어진 획(덩어리의 대부분이 마스크 밖)은 안 넣음</remarks>
    /// <param name="text7">글 자리 (쪽 크기, 여기에 더함)</param>
    private static void AddTips(Mat a, Mat textMask, IReadOnlyList<Rect> blocks, Rect page, Mat text7)
    {
        using var tips = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        bool any = false;
        foreach (var block in blocks)
        {
            var r = block & page;
            if (r.Width < 2 || r.Height < 2) continue;
            using var ar = new Mat(a, r);
            using var tr = new Mat(textMask, r);
            using var ink = new Mat();
            Cv2.Threshold(ar, ink, PaperInk, 255, DarkText(ar, tr) ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary);
            using var lab = new Mat();
            int n = Cv2.ConnectedComponents(ink, lab, PixelConnectivity.Connectivity8, MatType.CV_32S);
            if (n <= 1) continue;
            var all = new int[n];
            var inMask = new int[n];
            unsafe
            {
                for (int y = 0; y < r.Height; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    byte* t = (byte*)tr.Ptr(y);
                    for (int x = 0; x < r.Width; x++)
                    {
                        if (l[x] == 0) continue;
                        all[l[x]]++;
                        if (t[x] != 0) inMask[l[x]]++;
                    }
                }
                for (int y = 0; y < r.Height; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    byte* t = (byte*)tr.Ptr(y);
                    byte* tp = (byte*)tips.Ptr(y + r.Y) + r.X;
                    for (int x = 0; x < r.Width; x++)
                    {
                        int k = l[x];
                        // 마스크 밖이고, 덩어리의 거의 다가 마스크 안인 먹 (글 획의 끝)
                        if (k == 0 || t[x] != 0 || inMask[k] <= TipShare * all[k]) continue;
                        tp[x] = 255;
                        any = true;
                    }
                }
            }
        }
        if (!any) return;
        using (var k15 = Ellipse(15)) Cv2.Dilate(tips, tips, k15);
        Cv2.BitwiseOr(text7, tips, text7);
    }

    /// <summary>새 먹 가운데 가는 획의 픽셀 수 (ThinStroke px로 열면 사라지는 것 — 넓은 바탕·덩어리는 안 셈)</summary>
    private static int ThinInk(Mat ink)
    {
        using var wide = new Mat();
        using (var k = Ellipse(ThinStroke)) Cv2.MorphologyEx(ink, wide, MorphTypes.Open, k);
        return Cv2.CountNonZero(ink) - Cv2.CountNonZero(wide);
    }

    /// <summary>진단용 갈래 그림: 조각 = 흰색, 받는 쪽 글 자리 = 연회색, 새 글의 흰 바탕 = 연노랑, 새 먹 = 검정,
    /// 자국 = 갈래마다의 색(막대 빨강·톤 주황·흰 막대 하늘색·지워진 선 자주·뭉갠 그림 갈색·안 삼킨 덩어리 초록), 글 자리에 닿은 곳 = 파랑</summary>
    private static void DrawTrace(Mat trace, Mat piece, Mat t7w, Mat beds, Mat newInk, (PieceMark Kind, Mat Mask)[] kinds, Mat? touch)
    {
        trace.SetTo(Scalar.All(255), piece);
        using (var zone = new Mat())
        {
            Cv2.BitwiseAnd(t7w, piece, zone);
            trace.SetTo(Scalar.All(205), zone);
        }
        trace.SetTo(new Scalar(170, 240, 255), beds);
        trace.SetTo(Scalar.All(0), newInk);
        foreach (var (kind, mask) in kinds)
            trace.SetTo(kind switch
            {
                PieceMark.Bar => new Scalar(0, 0, 230),
                PieceMark.Tone => new Scalar(0, 140, 255),
                PieceMark.White => new Scalar(255, 200, 80),
                PieceMark.Erased => new Scalar(200, 0, 200),
                PieceMark.Greyed => new Scalar(40, 90, 160),
                _ => new Scalar(0, 170, 0),
            }, mask);
        if (touch != null) trace.SetTo(new Scalar(255, 0, 0), touch);
    }


    /// <summary>받는 쪽 글 자리(글 마스크 7px 불림) 안에서 번역본이 새로 칠한 굵은 검은 덩어리</summary>
    /// <remarks>주는 쪽의 검정을 반 굵기 BlobHalf로 열어 남는 덩어리 가운데 받는 쪽도 검던 몫이 SolidOld 아래인 것 (흰 글 밑의 검은 그림은 원래 있던 것)</remarks>
    /// <returns>덩어리 마스크 (창 크기, 호출자가 해제)</returns>
    private static Mat SolidDarkInText(Mat aw, Mat bw, Mat t7w, Mat piece)
    {
        var solid = new Mat(aw.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var black = new Mat();
        Cv2.Threshold(bw, black, Black, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(black, t7w, black);
        Cv2.BitwiseAnd(black, piece, black);
        using (var kBlob = Ellipse(2 * (int)BlobHalf + 1)) Cv2.MorphologyEx(black, black, MorphTypes.Open, kBlob);
        // 굵은 검정이 없으면 볼 것 없음
        if (Cv2.CountNonZero(black) == 0) return solid;
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(black, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var old = new int[n];
        unsafe
        {
            int rows = lab.Rows, cols = lab.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)lab.Ptr(y);
                byte* pa = (byte*)aw.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && pa[x] <= Black) old[l[x]]++;
            }
        }
        var kind = new int[n];
        for (int k = 1; k < n; k++)
        {
            int px = st.At<int>(k, 4);
            // 작거나 받는 쪽에도 있던 검정이면 아님
            if (px < SolidArea || old[k] >= SolidOld * px) continue;
            var box = new Rect(st.At<int>(k, 0), st.At<int>(k, 1), st.At<int>(k, 2), st.At<int>(k, 3));
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            Cv2.FindContours(comp, out Point[][] outline, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            double hull = outline.Sum(c => Cv2.ContourArea(Cv2.ConvexHull(c)));
            // 오목한 것은 굵은 글 획이 겹친 자리
            if (hull > 0 && px >= SolidConvex * hull) kind[k] = 1;
        }
        PaintKinds(lab, kind, 1, solid);
        return solid;
    }

    /// <summary>자국 마스크에서 검열로 볼 덩어리만 남김: 감지기 검출 곁(near)에 닿거나 틀림없는 막대 꼴(<see cref="IsGeometricBar"/>)인 것. 나머지는 번역본의 글로 보고 지움</summary>
    private static void KeepCensor(Mat mask, Mat near)
    {
        if (Cv2.CountNonZero(mask) == 0) return;
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var touch = new bool[n];
        unsafe
        {
            int rows = lab.Rows, cols = lab.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)lab.Ptr(y);
                byte* nr = (byte*)near.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && nr[x] != 0) touch[l[x]] = true;
            }
        }
        var drop = new int[n];
        for (int k = 1; k < n; k++)
        {
            if (touch[k]) continue;
            var box = new Rect(st.At<int>(k, 0), st.At<int>(k, 1), st.At<int>(k, 2), st.At<int>(k, 3));
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            // 감지기가 못 봤어도 틀림없는 막대 꼴이면 남김
            if (!IsGeometricBar(comp)) drop[k] = 1;
        }
        using var gone = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.All(0));
        PaintKinds(lab, drop, 1, gone);
        mask.SetTo(Scalar.All(0), gone);
    }


    /// <summary>감지기 검출 곁(near)에 닿은 막대 꼴 어두운 덩어리를 막대(bars)에 더함: 거의 새까맣고(BarBlack) 반 굵기 FragmentHalf 이상인 곧은 띠 (긴 변 ≥ NearBarLong px, ≥ 짧은 변 × BarRatio, 채움 ≥ BarFill)</summary>
    /// <remarks>꼴은 받는 쪽 글 둘레 띠 안으로 이어진 검정(RingGrow px까지)을 붙여 잼 (띠에 걸려 잘린 막대가 짧아 보이지 않게)</remarks>
    /// <param name="darkOut">받는 쪽 글 자리 밖에서 어두워진 픽셀</param>
    /// <param name="bw">주는 쪽 그림 (창)</param>
    /// <param name="blackInText">받는 쪽 글 둘레 띠 안의 주는 쪽 검정</param>
    private static void AddBarsNear(Mat darkOut, Mat bw, Mat blackInText, Mat near, Mat bars)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(darkOut, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return;
        var touch = new bool[n];
        var black = new int[n];
        unsafe
        {
            int rows = lab.Rows, cols = lab.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)lab.Ptr(y);
                byte* nr = (byte*)near.Ptr(y);
                byte* pb = (byte*)bw.Ptr(y);
                for (int x = 0; x < cols; x++)
                {
                    int k = l[x];
                    if (k == 0) continue;
                    if (nr[x] != 0) touch[k] = true;
                    if (pb[x] <= Black) black[k]++;
                }
            }
        }
        var add = new int[n];
        for (int k = 1; k < n; k++)
        {
            int px = st.At<int>(k, 4);
            // 감지기 곁이 아니거나 작거나 새까맣지 않으면 아님
            if (!touch[k] || px < MinBlob || black[k] < BarBlack * px) continue;
            var box = new Rect(st.At<int>(k, 0) - RingGrow, st.At<int>(k, 1) - RingGrow, st.At<int>(k, 2) + 2 * RingGrow, st.At<int>(k, 3) + 2 * RingGrow)
                & new Rect(0, 0, lab.Cols, lab.Rows);
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            // 글 둘레 띠 안으로 이어진 검정을 붙임
            using (var ext = new Mat())
            using (var inText = new Mat(blackInText, box))
            {
                using (var kRing = Ellipse(2 * RingGrow + 1)) Cv2.Dilate(comp, ext, kRing);
                Cv2.BitwiseAnd(ext, inText, ext);
                Cv2.BitwiseOr(comp, ext, comp);
            }
            using var points = new Mat();
            Cv2.FindNonZero(comp, points);
            var rect = Cv2.MinAreaRect(points);
            double longSide = Math.Max(rect.Size.Width, rect.Size.Height), shortSide = Math.Min(rect.Size.Width, rect.Size.Height);
            double fill = points.Rows / Math.Max(1.0, longSide * shortSide);
            // 곧은 띠가 아니면 글 (구불한 획·짧은 점)
            if (longSide < NearBarLong || longSide < BarRatio * shortSide || fill < BarFill) continue;
            using var padded = new Mat();
            Cv2.CopyMakeBorder(comp, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
            using var dist = new Mat();
            Cv2.DistanceTransform(padded, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            Cv2.MinMaxLoc(dist, out _, out double half);
            // 가는 줄은 글 (줄표·획)
            if (half >= FragmentHalf) add[k] = 1;
        }
        PaintKinds(lab, add, 1, bars);
    }


    /// <summary>덩어리 하나의 띠 꼴: 긴 변·짧은 변·채움·반 굵기와 긴 변의 방향(도, 0~180)</summary>
    /// <param name="comp">덩어리 하나의 마스크 (CV_8UC1)</param>
    /// <returns>띠 꼴 수치 (점이 없으면 긴 변 0)</returns>
    private static (double Long, double Short, double Fill, double Half, double Angle) BandOf(Mat comp)
    {
        using var points = new Mat();
        Cv2.FindNonZero(comp, points);
        if (points.Rows == 0) return (0, 0, 0, 0, 0);
        var rect = Cv2.MinAreaRect(points);
        double longSide = Math.Max(rect.Size.Width, rect.Size.Height), shortSide = Math.Min(rect.Size.Width, rect.Size.Height);
        double angle = rect.Size.Width >= rect.Size.Height ? rect.Angle : rect.Angle + 90;
        angle = ((angle % 180) + 180) % 180;
        using var padded = new Mat();
        Cv2.CopyMakeBorder(comp, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        using var dist = new Mat();
        Cv2.DistanceTransform(padded, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        Cv2.MinMaxLoc(dist, out _, out double half);
        return (longSide, shortSide, points.Rows / Math.Max(1.0, longSide * shortSide), half, angle);
    }

    /// <summary>두 방향(도, 0~180)의 차이</summary>
    private static double AngleGap(double a, double b)
    {
        double d = Math.Abs(a - b) % 180;
        return Math.Min(d, 180 - d);
    }

    /// <summary>다시 볼 때 나란히 그은 빗금 묶음을 막대로 이어 감: 남긴 막대(감지 검출 포함)에서 OracleNear px 안의 막대 꼴(거의 새까만 곧은 띠) 덩어리가
    /// 가장 가까운 남긴 막대와 ParallelDeg 안으로 나란하면 막대 — 더한 것에서 다시 이어 감 (감지기가 묶음의 한 줄만 찾은 실제 4권 65쪽)</summary>
    /// <param name="darkOut">받는 쪽 글 자리 밖에서 어두워진 픽셀</param>
    /// <param name="bw">주는 쪽 그림 (창)</param>
    /// <param name="oracle">감지 검출 (창, 넓힌 것)</param>
    /// <param name="bars">남긴 막대 (더함)</param>
    private static void ChainParallelBars(Mat darkOut, Mat bw, Mat oracle, Mat bars)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(darkOut, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return;
        // 막대 꼴 후보와 그 방향
        var angle = new double[n];
        var candidate = new bool[n];
        var black = new int[n];
        unsafe
        {
            int rows = lab.Rows, cols = lab.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)lab.Ptr(y);
                byte* pb = (byte*)bw.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && pb[x] <= Black) black[l[x]]++;
            }
        }
        for (int k = 1; k < n; k++)
        {
            int px = st.At<int>(k, 4);
            if (px < MinBlob || black[k] < BarBlack * px) continue;
            var box = new Rect(st.At<int>(k, 0), st.At<int>(k, 1), st.At<int>(k, 2), st.At<int>(k, 3));
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            var band = BandOf(comp);
            // 곧은 띠가 아니면 후보 아님 (나란한 막대 곁에서만 보니 막대 꼴 잣대보다 조금 느슨함 — 결이 진 짧은 막대)
            if (band.Long < NearBarLong || band.Long < ChainRatio * band.Short || band.Fill < BarFill || band.Half < ChainHalf) continue;
            candidate[k] = true;
            angle[k] = band.Angle;
        }
        if (!candidate.Any(c => c)) return;
        var taken = new bool[n];
        for (int round = 0; round < 8; round++)
        {
            // 남긴 막대: 덩어리마다 방향 (띠 꼴만)
            using var kept = new Mat();
            Cv2.BitwiseOr(bars, oracle, kept);
            using var notKept = new Mat();
            Cv2.BitwiseNot(kept, notKept);
            using var dist = new Mat();
            using var nearest = new Mat();
            Cv2.DistanceTransformWithLabels(notKept, dist, nearest, DistanceTypes.L2, DistanceTransformMasks.Mask5, DistanceTransformLabelTypes.CComp);
            var keptAngle = new Dictionary<int, double>();
            using (var keptLab = new Mat())
            using (var keptSt = new Mat())
            using (var keptCe = new Mat())
            {
                int kn = Cv2.ConnectedComponentsWithStats(kept, keptLab, keptSt, keptCe, PixelConnectivity.Connectivity8, MatType.CV_32S);
                for (int j = 1; j < kn; j++)
                {
                    var box = new Rect(keptSt.At<int>(j, 0), keptSt.At<int>(j, 1), keptSt.At<int>(j, 2), keptSt.At<int>(j, 3));
                    using var labHere = new Mat(keptLab, box);
                    using var comp = new Mat();
                    Cv2.InRange(labHere, new Scalar(j), new Scalar(j), comp);
                    var band = BandOf(comp);
                    // 띠 꼴이 아닌 남긴 자리(덩어리진 검출)는 방향을 안 봄
                    if (band.Long < BarRatio * band.Short) continue;
                    // 그 덩어리의 한 점에서 거리 변환의 이름표를 얻음
                    using var pts = new Mat();
                    Cv2.FindNonZero(comp, pts);
                    var p = pts.At<Point>(0);
                    keptAngle[nearest.At<int>(box.Y + p.Y, box.X + p.X)] = band.Angle;
                }
            }
            var gap = new float[n];
            var near = new int[n];
            Array.Fill(gap, float.MaxValue);
            unsafe
            {
                int rows = lab.Rows, cols = lab.Cols;
                for (int y = 0; y < rows; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    float* d = (float*)dist.Ptr(y);
                    int* nl = (int*)nearest.Ptr(y);
                    for (int x = 0; x < cols; x++)
                    {
                        int k = l[x];
                        if (k == 0 || !candidate[k] || taken[k] || d[x] >= gap[k]) continue;
                        gap[k] = d[x];
                        near[k] = nl[x];
                    }
                }
            }
            var add = new int[n];
            bool grew = false;
            for (int k = 1; k < n; k++)
            {
                if (!candidate[k] || taken[k] || gap[k] > OracleNear) continue;
                // 가장 가까운 남긴 막대와 나란할 때만
                if (!keptAngle.TryGetValue(near[k], out double toward) || AngleGap(angle[k], toward) > ParallelDeg) continue;
                add[k] = 1;
                taken[k] = true;
                grew = true;
            }
            if (!grew) break;
            PaintKinds(lab, add, 1, bars);
        }
    }

    /// <summary>막대를 길이 방향으로 이어 감: 띠 꼴 막대(감지 검출 포함)의 양 끝에서 AxisReach px까지, 막대 폭의 가로줄이 거의(AxisSolid) 주는 쪽 검정인 동안 그 줄의 검정을 막대에 더함
    /// (막대 끝이 곁의 글 획과 붙어 글로 남던 것 — 듬성한 톤·가는 글 획에서는 멈춤). 받는 쪽 글 마스크 안은 재지도 더하지도 않음</summary>
    /// <param name="bars">남긴 막대 (더함)</param>
    /// <param name="oracle">감지 검출 (창, 넓힌 것 — 감지기 없이 볼 때는 빈 마스크)</param>
    /// <param name="black">조각 안의 주는 쪽 검정</param>
    /// <param name="text">받는 쪽 글 마스크 (창)</param>
    private static void ExtendAlongAxis(Mat bars, Mat oracle, Mat black, Mat text)
    {
        using var outside = new Mat();
        Cv2.BitwiseNot(text, outside);
        Cv2.BitwiseAnd(outside, black, outside);
        using var all = new Mat();
        Cv2.BitwiseOr(bars, oracle, all);
        Cv2.BitwiseAnd(all, outside, all);
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(all, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return;
        var added = new List<Point>();
        for (int k = 1; k < n; k++)
        {
            if (st.At<int>(k, 4) < MinBlob) continue;
            var box = new Rect(st.At<int>(k, 0), st.At<int>(k, 1), st.At<int>(k, 2), st.At<int>(k, 3));
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            using var points = new Mat();
            Cv2.FindNonZero(comp, points);
            var corners = Cv2.MinAreaRect(points).Points();
            var e1 = corners[1] - corners[0];
            var e2 = corners[2] - corners[1];
            double l1 = Math.Sqrt(e1.X * e1.X + e1.Y * e1.Y), l2 = Math.Sqrt(e2.X * e2.X + e2.Y * e2.Y);
            double longSide = Math.Max(l1, l2), shortSide = Math.Min(l1, l2);
            // 띠 꼴이 아니면 안 이어 감
            if (longSide < NearBarLong || longSide < BarRatio * shortSide) continue;
            // 긴 변 방향(u)·폭 방향(v)·가운데
            var axis = l1 >= l2 ? e1 : e2;
            double ux = axis.X / longSide, uy = axis.Y / longSide, vx = -uy, vy = ux;
            double cx = (corners[0].X + corners[2].X) / 2 + box.X, cy = (corners[0].Y + corners[2].Y) / 2 + box.Y;
            int half = (int)(shortSide / 2);
            // 양 끝에서 바깥으로 한 줄씩: 막대 폭의 가로줄이 거의 검정이면 그 줄의 검정을 더하고, 아니면 멈춤
            foreach (int dir in new[] { -1, 1 })
                for (int t = 1; t <= AxisReach; t++)
                {
                    double ax = cx + dir * (longSide / 2 + t) * ux, ay = cy + dir * (longSide / 2 + t) * uy;
                    int total = 0, row = added.Count;
                    for (int w = -half; w <= half; w++)
                    {
                        int x = (int)Math.Round(ax + w * vx), y = (int)Math.Round(ay + w * vy);
                        if (x < 0 || y < 0 || x >= outside.Cols || y >= outside.Rows) continue;
                        total++;
                        if (outside.At<byte>(y, x) != 0) added.Add(new Point(x, y));
                    }
                    if (total > 0 && added.Count - row >= AxisSolid * total) continue;
                    added.RemoveRange(row, added.Count - row);
                    break;
                }
        }
        foreach (var p in added) bars.Set(p.Y, p.X, (byte)255);
    }


    /// <summary>규칙이 옮기려는 조각이 감지기가 찾은 검열의 먹을 옮기는지: 조각에서 도려낼 자리를 뺀 곳 ∩ 주는 쪽이 Tau 넘게 어두워진 픽셀 ∩ 감지 검출(넓히기 전)이 CensorCopied px 이상</summary>
    /// <param name="a">받는 쪽 쪽 그림</param>
    /// <param name="b">주는 쪽 쪽 그림 (겹쳐 맞춘 것)</param>
    /// <param name="look">규칙으로 본 조각 (옮김으로 본 것)</param>
    /// <param name="oracle">감지 검출 (쪽, OracleGrow px 넓힌 것)</param>
    /// <returns>옮기면 검열의 먹이 따라오면 true</returns>
    private static bool CopiesCensor(Mat a, Mat b, PieceTry look, Mat oracle)
    {
        using var aw = new Mat(a, look.Win);
        using var bw = new Mat(b, look.Win);
        using var found = new Mat();
        using (var ow = new Mat(oracle, look.Win))
        using (var kGrow = Ellipse(2 * OracleGrow + 1))
            Cv2.Erode(ow, found, kGrow);
        using var copied = new Mat();
        Cv2.Subtract(aw, bw, copied);
        Cv2.Threshold(copied, copied, Tau, 255, ThresholdTypes.Binary);
        Cv2.BitwiseAnd(copied, look.Piece!, copied);
        using (var keep = new Mat())
        {
            Cv2.BitwiseNot(look.Carve!, keep);
            Cv2.BitwiseAnd(copied, keep, copied);
        }
        Cv2.BitwiseAnd(copied, found, copied);
        return Cv2.CountNonZero(copied) >= CensorCopied;
    }

    /// <summary>덩어리 하나가 틀림없는 막대 꼴인지: 꽉 차고(GeoFill) 굵고(반 굵기 GeoHalf) 긴(GeoLong px) 곧은 띠 (긴 변 ≥ 짧은 변 × BarRatio)</summary>
    /// <param name="comp">덩어리 하나의 마스크 (CV_8UC1)</param>
    private static bool IsGeometricBar(Mat comp)
    {
        using var points = new Mat();
        Cv2.FindNonZero(comp, points);
        if (points.Rows < MinBlob) return false;
        var rect = Cv2.MinAreaRect(points);
        double longSide = Math.Max(rect.Size.Width, rect.Size.Height), shortSide = Math.Min(rect.Size.Width, rect.Size.Height);
        double fill = points.Rows / Math.Max(1.0, longSide * shortSide);
        // 짧거나 덜 찬 것은 글 획 (탁점·붓 획)
        if (longSide < GeoLong || longSide < BarRatio * shortSide || fill < GeoFill) return false;
        using var padded = new Mat();
        Cv2.CopyMakeBorder(comp, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        using var dist = new Mat();
        Cv2.DistanceTransform(padded, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        Cv2.MinMaxLoc(dist, out _, out double half);
        return half >= GeoHalf;
    }

    /// <summary>남는 받는 쪽 획을 가장 많이 덮은 자국의 갈래 (그만둔 까닭으로 적음)</summary>
    private static PieceMark KindOver(Mat left, (PieceMark Kind, Mat Mask)[] kinds, Mat kCut)
    {
        var best = (Kind: PieceMark.Bar, Px: 0);
        using var one = new Mat();
        foreach (var (kind, mask) in kinds)
        {
            Cv2.Dilate(mask, one, kCut);
            Cv2.BitwiseAnd(one, left, one);
            int px = Cv2.CountNonZero(one);
            if (px > best.Px) best = (kind, px);
        }
        return best.Kind;
    }

    /// <summary>받는 쪽 글이 주는 쪽에서 사라지는지: 글의 먹과 그 둘레의 밝기 차가 주는 쪽에서 절반 아래로 줄어야 글이 바뀌는 자리</summary>
    /// <remarks>두 판에 같은 글(안 옮긴 효과음 등)은 옆의 다른 차이(검열 자국)를 조각으로 끌어오면 안 됨. 밝기 차로 봄: 흰 글이 흰 상자에 묻힌 것도 사라진 것</remarks>
    /// <param name="ink">받는 쪽 글의 먹 (블록 상자 크기)</param>
    /// <param name="mask">받는 쪽 글 마스크 (블록 상자 크기)</param>
    private static bool TextVanishes(Mat baseHere, Mat donorHere, Mat ink, Mat mask)
    {
        if (Cv2.CountNonZero(ink) < MinInk) return false;
        using var around = new Mat();
        using (var k15 = Ellipse(15)) Cv2.Dilate(mask, around, k15);
        using var notInk = new Mat();
        Cv2.BitwiseNot(ink, notInk);
        Cv2.BitwiseAnd(around, notInk, around);
        if (Cv2.CountNonZero(around) == 0) return false;
        double before = Math.Abs(Cv2.Mean(baseHere, ink).Val0 - Cv2.Mean(baseHere, around).Val0);
        double after = Math.Abs(Cv2.Mean(donorHere, ink).Val0 - Cv2.Mean(donorHere, around).Val0);
        return after <= VanishShare * before;
    }

    /// <summary>받는 쪽 글 밖에서 어두워진 덩어리 가운데 검열 자국을 적음 (막대는 bars에, 톤이 바뀐 면은 tones에, 흰 글을 품은 검은 면은 새 글의 바탕이라 beds에)</summary>
    /// <remarks>① 막대: 흰 테 없이 거의 새까만 곧은 띠나 통으로 굵은 덩어리, 그 곁의 흰 테 없는 검은 조각(다른 새 글의 획보다 막대에 가까운 것) — 실제 막대 18개·그대로 둔 자리의 글 덩어리 538개·옮겨진 어두운 덩어리 6,264개로 맞춤(글을 막대로 본 것 0)
    /// ② 흰 바탕 위의 막대: 새 글의 획보다 훨씬 굵고 꽉 찬(WhiteBarFill) 긴(WhiteBarLong) 곧은 띠 ③ 톤이 바뀐 면: 검지도 희지도 않은 굵은 면의 검지 않은 픽셀(비치는 덧칠 등).
    /// 흰 테를 두르거나 짧거나 구불한 굵은 획(손글씨 효과음)·가는 줄(줄표)·흰 글을 품은 검은 면(검은 상자의 흰 글)은 글로 봄</remarks>
    /// <param name="darkOut">받는 쪽 글 자리 밖에서 어두워진 픽셀</param>
    /// <param name="darker">어두워진 픽셀 전부 (새 글의 획 굵기를 잼)</param>
    /// <param name="white">주는 쪽의 흰 픽셀</param>
    /// <param name="bw">주는 쪽 (창)</param>
    /// <param name="newInk">어두운 새 먹</param>
    /// <param name="newLight">밝은 새 먹 (흰 글)</param>
    /// <param name="blackOut">받는 쪽 글 자리 밖 조각 안의 주는 쪽 검은 픽셀 (두 판에 같은 것도)</param>
    private static void MarkDarkShapes(Mat darkOut, Mat darker, Mat white, Mat bw, Mat newInk, Mat newLight, Mat blackOut, Mat tones, Mat bars, Mat beds)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(darkOut, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return;
        // 덩어리마다 가장 굵은 곳의 반 굵기, 속(가장자리에서 BarDeep 넘게 안쪽)·검정·흰 픽셀 수
        var half = new float[n];
        var deep = new int[n];
        var black = new int[n];
        var paper = new int[n];
        using (var dist = new Mat())
        {
            Cv2.DistanceTransform(darkOut, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            unsafe
            {
                int rows = lab.Rows, cols = lab.Cols;
                for (int y = 0; y < rows; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    float* d = (float*)dist.Ptr(y);
                    byte* pb = (byte*)bw.Ptr(y);
                    for (int x = 0; x < cols; x++)
                    {
                        int k = l[x];
                        if (k == 0) continue;
                        if (d[x] > half[k]) half[k] = d[x];
                        if (d[x] >= BarDeep) deep[k]++;
                        if (pb[x] <= Black) black[k]++;
                        else if (pb[x] >= White) paper[k]++;
                    }
                }
            }
        }
        // 새 글의 획 굵기: 어두워진 덩어리 전부(받는 쪽 글 아래에 놓인 획도)의 반 굵기 가운뎃값 (잴 덩어리가 없으면 — 새 먹이 잔 점뿐 — 바닥값)
        double newLimit;
        using (var lab2 = new Mat())
        using (var st2 = new Mat())
        using (var ce2 = new Mat())
        {
            int n2 = Cv2.ConnectedComponentsWithStats(darker, lab2, st2, ce2, PixelConnectivity.Connectivity8, MatType.CV_32S);
            var half2 = Thickness(darker, lab2, n2);
            var own = new List<double>();
            for (int k = 1; k < n2; k++)
                if (st2.At<int>(k, 4) >= MinBlob) own.Add(half2[k]);
            newLimit = own.Count == 0 ? BarThickMin : Math.Max(BarThickMin, BarThick * Quantile(own, 0.5));
        }
        var bounds = new Rect(0, 0, darkOut.Width, darkOut.Height);
        var kind = new int[n];   // 0 = 글, 1 = 막대, 2 = 톤이 바뀐 면, 3 = 막대 곁의 조각 후보 (흰 테 없는 검은 것), 4 = 막대에 바짝 붙어야 조각인 가는 것·아주 작은 것
        using var k11 = Ellipse(11);
        using var k3 = Ellipse(3);
        for (int k = 1; k < n; k++)
        {
            int px = st.At<int>(k, 4);
            double blackShare = (double)black[k] / px, paperShare = (double)paper[k] / px;
            // 아주 작은 검은 점은 막대에 바짝 붙었을 때만 막대의 조각 (번진 끝)
            if (px < MinBlob)
            {
                if (blackShare >= BarBlack) kind[k] = 4;
                continue;
            }
            // 톤이 바뀐 면: 검지도 희지도 않은 굵은 면
            if (blackShare < ToneShare && paperShare < ToneShare && half[k] >= ToneHalf) { kind[k] = 2; continue; }
            if (blackShare < BarBlack || half[k] < CrumbHalf) continue;
            var box = new Rect(st.At<int>(k, 0) - 8, st.At<int>(k, 1) - 8, st.At<int>(k, 2) + 16, st.At<int>(k, 3) + 16) & bounds;
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            // 흰 글을 품은 검은 면은 새 글의 바탕 (검은 상자의 흰 글)
            using (var filled = new Mat(comp.Size(), MatType.CV_8UC1, Scalar.All(0)))
            {
                Cv2.FindContours(comp, out Point[][] outline, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
                Cv2.DrawContours(filled, outline, -1, Scalar.All(255), -1);
                using var lightHere = new Mat(newLight, box);
                using var held = new Mat();
                Cv2.BitwiseAnd(filled, lightHere, held);
                if (Cv2.CountNonZero(held) >= PatchInk * Cv2.CountNonZero(filled))
                {
                    using var bedHere = new Mat(beds, box);
                    Cv2.BitwiseOr(bedHere, filled, bedHere);
                    continue;
                }
            }
            // 둘레(1.5~5.5px)의 흰 몫
            double edge = 1;
            using (var ring = new Mat())
            using (var near = new Mat())
            {
                Cv2.Dilate(comp, ring, k11);
                Cv2.Dilate(comp, near, k3);
                Cv2.BitwiseNot(near, near);
                Cv2.BitwiseAnd(ring, near, ring);
                int ringPx = Cv2.CountNonZero(ring);
                if (ringPx > 0)
                {
                    using var whiteHere = new Mat(white, box);
                    Cv2.BitwiseAnd(ring, whiteHere, ring);
                    edge = (double)Cv2.CountNonZero(ring) / ringPx;
                }
            }
            // 가는 검은 조각: 흰 테가 없으면 막대에 바짝 붙었을 때만 막대의 조각
            if (half[k] < FragmentHalf)
            {
                if (edge < BareEdge) kind[k] = 4;
                continue;
            }
            using var points = new Mat();
            Cv2.FindNonZero(comp, points);
            var rect = Cv2.MinAreaRect(points);
            double longSide = Math.Max(rect.Size.Width, rect.Size.Height), shortSide = Math.Min(rect.Size.Width, rect.Size.Height);
            double fill = px / Math.Max(1.0, longSide * shortSide), deepShare = (double)deep[k] / px;
            // 곧은 띠: 짧은 띠는 굵을 때만 (느낌표·줄표는 글)
            bool straight = longSide >= BarRatio * shortSide && fill >= BarFill && (longSide >= BarLong || (longSide >= BarShortLong && half[k] >= BarShortHalf));
            if (edge < BareEdge)
            {
                // 흰 테 없는 검은 덩어리: 곧은 띠나 통으로 굵은 덩어리는 막대, 나머지는 막대 곁에 있을 때만 막대의 조각
                if (straight || (half[k] >= BlobHalf && deepShare >= BlobDeep && longSide >= BlobLong)) kind[k] = 1;
                else kind[k] = 3;
            }
            // 흰 바탕 위의 막대: 새 글의 획보다 훨씬 굵고 꽉 찬 긴 띠 (흰 테를 두른 굵은 글자의 획 묶음은 덜 차거나 짧음)
            else if (straight && half[k] > newLimit && fill >= WhiteBarFill && longSide >= WhiteBarLong) kind[k] = 1;
        }
        using var barMask = new Mat(darkOut.Size(), MatType.CV_8UC1, Scalar.All(0));
        PaintKinds(lab, kind, 1, barMask);
        if (Cv2.CountNonZero(barMask) > 0 && (kind.Contains(3) || kind.Contains(4)))
        {
            // 막대에 FragmentTouch px 안으로 붙은 조각 후보(가는 것도)는 막대의 조각. FragmentReach px 안의 굵은 후보는 다른 새 글의 획보다 막대에 가까울 때만 (막대 곁의 글자는 글). 막대가 된 조각 곁도 다시 봄
            using var toText = new Mat();
            using (var away = new Mat())
            {
                // 다른 새 글의 획 = 새 먹 가운데 막대·조각 후보가 아닌 것
                using var candidates = new Mat(darkOut.Size(), MatType.CV_8UC1, Scalar.All(0));
                PaintKinds(lab, kind, 1, candidates);
                PaintKinds(lab, kind, 3, candidates);
                Cv2.BitwiseNot(candidates, away);
                Cv2.BitwiseAnd(away, newInk, away);
                Cv2.BitwiseNot(away, away);
                Cv2.DistanceTransform(away, toText, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            }
            using var toBar = new Mat();
            for (bool grew = true; grew;)
            {
                using (var away = new Mat())
                {
                    Cv2.BitwiseNot(barMask, away);
                    Cv2.DistanceTransform(away, toBar, DistanceTypes.L2, DistanceTransformMasks.Mask3);
                }
                var nearBar = Enumerable.Repeat(float.MaxValue, n).ToArray();
                var nearText = Enumerable.Repeat(float.MaxValue, n).ToArray();
                unsafe
                {
                    int rows = lab.Rows, cols = lab.Cols;
                    for (int y = 0; y < rows; y++)
                    {
                        int* l = (int*)lab.Ptr(y);
                        float* db = (float*)toBar.Ptr(y);
                        float* dt = (float*)toText.Ptr(y);
                        for (int x = 0; x < cols; x++)
                        {
                            int k = l[x];
                            if (k == 0 || kind[k] is not (3 or 4)) continue;
                            if (db[x] < nearBar[k]) nearBar[k] = db[x];
                            if (dt[x] < nearText[k]) nearText[k] = dt[x];
                        }
                    }
                }
                grew = false;
                for (int k = 1; k < n; k++)
                    if (kind[k] is 3 or 4 && (nearBar[k] <= FragmentTouch || (kind[k] == 3 && nearBar[k] <= FragmentReach && nearBar[k] < nearText[k])))
                    {
                        kind[k] = 1;
                        grew = true;
                    }
                barMask.SetTo(Scalar.All(0));
                PaintKinds(lab, kind, 1, barMask);
            }
        }
        if (Cv2.CountNonZero(barMask) > 0)
        {
            // 막대에서 주는 쪽의 검은 픽셀(과 어두워진 픽셀)만 따라 FragmentTouch px 안에 닿는 덩어리는 막대의 끝 (두 판에 같은 검은 그림 선에 갈린 막대)
            using var grow = barMask.Clone();
            using var path = new Mat();
            Cv2.BitwiseOr(blackOut, darkOut, path);
            for (int i = 0; i < FragmentTouch; i++)
            {
                Cv2.Dilate(grow, grow, k3);
                Cv2.BitwiseAnd(grow, path, grow);
            }
            var reached = new HashSet<int>();
            unsafe
            {
                int rows = lab.Rows, cols = lab.Cols;
                for (int y = 0; y < rows; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    byte* g = (byte*)grow.Ptr(y);
                    for (int x = 0; x < cols; x++)
                        if (g[x] != 0 && l[x] > 0 && kind[l[x]] != 2) reached.Add(l[x]);
                }
            }
            foreach (int k in reached) kind[k] = 1;
            barMask.SetTo(Scalar.All(0));
            PaintKinds(lab, kind, 1, barMask);
        }
        Cv2.BitwiseOr(bars, barMask, bars);
        // 톤이 바뀐 면은 검지 않은 픽셀만 (면 안의 검은 획은 새 글)
        using var toneMask = new Mat(darkOut.Size(), MatType.CV_8UC1, Scalar.All(0));
        PaintKinds(lab, kind, 2, toneMask);
        using (var notBlack = new Mat())
        {
            Cv2.Threshold(bw, notBlack, Black, 255, ThresholdTypes.Binary);
            Cv2.BitwiseAnd(toneMask, notBlack, toneMask);
        }
        Cv2.BitwiseOr(tones, toneMask, tones);
    }

    /// <summary>자국 가운데 큰 덩어리(넓이 BigMark 이상·반 굵기 minHalf 이상)만 남긴 것</summary>
    /// <returns>새 마스크 (받는 쪽이 치움)</returns>
    private static Mat BigOnly(Mat mask, double minHalf)
    {
        var big = new Mat(mask.Size(), MatType.CV_8UC1, Scalar.All(0));
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var half = Thickness(mask, lab, n);
        var kind = new int[n];
        for (int k = 1; k < n; k++)
            if (st.At<int>(k, 4) >= BigMark && half[k] >= minHalf) kind[k] = 1;
        PaintKinds(lab, kind, 1, big);
        return big;
    }

    /// <summary>덩어리 번호 그림에서 kind[k] == which인 덩어리를 mask에 칠함</summary>
    private static void PaintKinds(Mat lab, int[] kind, int which, Mat mask)
    {
        unsafe
        {
            int rows = lab.Rows, cols = lab.Cols;
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)lab.Ptr(y);
                byte* m = (byte*)mask.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0 && kind[l[x]] == which) m[x] = 255;
            }
        }
    }

    /// <summary>받는 쪽 글 밖에서 밝아진 굵은 면 가운데 검지도 희지도 않은 것(톤이 바뀐 면)을 tones에 적음</summary>
    /// <param name="changed">받는 쪽 글 밖에서 밝아진 픽셀</param>
    /// <param name="bw">주는 쪽 (창, 밝기를 맞춘 것)</param>
    private static void MarkTones(Mat changed, Mat bw, Mat tones)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(changed, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return;
        var half = new float[n];
        var plain = new int[n];
        using (var dist = new Mat())
        {
            Cv2.DistanceTransform(changed, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
            unsafe
            {
                int rows = lab.Rows, cols = lab.Cols;
                for (int y = 0; y < rows; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    float* d = (float*)dist.Ptr(y);
                    byte* pb = (byte*)bw.Ptr(y);
                    for (int x = 0; x < cols; x++)
                    {
                        int k = l[x];
                        if (k == 0) continue;
                        if (d[x] > half[k]) half[k] = d[x];
                        // 검지도 희지도 않은 픽셀
                        if (pb[x] > Black && pb[x] < White) plain[k]++;
                    }
                }
            }
        }
        var kind = new int[n];
        for (int k = 1; k < n; k++)
        {
            int px = st.At<int>(k, 4);
            if (px >= MinBlob && half[k] >= ToneHalf && plain[k] > (1 - ToneShare) * px) kind[k] = 1;
        }
        PaintKinds(lab, kind, 1, tones);
    }

    /// <summary>받는 쪽 글 밖에서 밝아진 자리의 굵은 속(흰 막대일 수 있는 것) 가운데 새 글의 흰 바탕이 아닌 것을 marks에 적음</summary>
    /// <remarks>그 자리가 든 주는 쪽의 흰 면(구멍 — 그 안의 글 획 — 을 메움) 안에 새 글이 있으면 흰 바탕(테·구름·글 상자)이라 남기고 beds에 적음.
    /// 새 글이 없는 흰 면은 흰 막대라 도려냄. 새 글이 있어도 거기서 멀리(글자 조각 크기 넘게) 뻗은 흰 자리가 넓으면 그 먼 자리는 도려냄</remarks>
    /// <param name="lightOut">받는 쪽 글 밖에서 밝아진 픽셀</param>
    /// <param name="whiteIn">조각 안의 주는 쪽 흰 픽셀</param>
    /// <param name="newInk">새 글의 획</param>
    /// <param name="glyph">받는 쪽 글자 조각 크기</param>
    /// <param name="beds">새 글의 흰 바탕 (여기에 적음)</param>
    private static void MarkWhitePatches(Mat lightOut, Mat whiteIn, Mat newInk, double glyph, Mat marks, Mat beds)
    {
        using var core = new Mat();
        using (var kOpen = Ellipse(PatchOpen)) Cv2.MorphologyEx(lightOut, core, MorphTypes.Open, kOpen);
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(core, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (!Enumerable.Range(1, Math.Max(0, n - 1)).Any(k => st.At<int>(k, 4) >= PatchArea)) return;
        using var faces = new Mat();
        Cv2.ConnectedComponents(whiteIn, faces, PixelConnectivity.Connectivity8, MatType.CV_32S);
        using var away = new Mat();
        using (var noInk = new Mat())
        {
            Cv2.BitwiseNot(newInk, noInk);
            Cv2.DistanceTransform(noInk, away, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        }
        double bed = Math.Clamp(BedGlyphs * glyph, BedMin, BedMax);
        for (int k = 1; k < n; k++)
        {
            if (st.At<int>(k, 4) < PatchArea) continue;
            var ids = new HashSet<int>();
            using var face = new Mat(lab.Size(), MatType.CV_8UC1, Scalar.All(0));
            using var far = new Mat(lab.Size(), MatType.CV_8UC1, Scalar.All(0));
            unsafe
            {
                int rows = lab.Rows, cols = lab.Cols;
                for (int y = 0; y < rows; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    int* fc = (int*)faces.Ptr(y);
                    float* d = (float*)away.Ptr(y);
                    byte* fa = (byte*)face.Ptr(y);
                    byte* fr = (byte*)far.Ptr(y);
                    for (int x = 0; x < cols; x++)
                    {
                        if (l[x] != k) continue;
                        fa[x] = 255;
                        if (fc[x] > 0) ids.Add(fc[x]);
                        if (d[x] > bed) fr[x] = 255;
                    }
                }
                // 이 자리가 든 흰 면을 더함
                for (int y = 0; y < rows; y++)
                {
                    int* fc = (int*)faces.Ptr(y);
                    byte* fa = (byte*)face.Ptr(y);
                    for (int x = 0; x < cols; x++)
                        if (fc[x] > 0 && ids.Contains(fc[x])) fa[x] = 255;
                }
            }
            Cv2.FindContours(face, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            using var filled = new Mat(face.Size(), MatType.CV_8UC1, Scalar.All(0));
            Cv2.DrawContours(filled, contours, -1, Scalar.All(255), -1);
            int faceArea = Cv2.CountNonZero(filled);
            using var inkIn = new Mat();
            Cv2.BitwiseAnd(filled, newInk, inkIn);
            // 새 글이 없는 흰 면 = 흰 막대: 그 면에서 밝아진 자리를 도려냄
            if (Cv2.CountNonZero(inkIn) < Math.Max(MinInk, PatchInk * faceArea))
            {
                using var gone = new Mat();
                Cv2.BitwiseAnd(filled, lightOut, gone);
                Cv2.BitwiseOr(marks, gone, marks);
                continue;
            }
            Cv2.BitwiseOr(beds, filled, beds);
            // 새 글에서 멀리 뻗은 흰 자리가 넓으면 그 먼 자리를 도려냄
            if (Cv2.CountNonZero(far) >= PatchFar)
            {
                Cv2.BitwiseOr(marks, far, marks);
                using var keep = new Mat();
                Cv2.BitwiseNot(far, keep);
                Cv2.BitwiseAnd(beds, keep, beds);
            }
        }
    }
}
