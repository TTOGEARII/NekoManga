using System.Runtime.InteropServices;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>글 자리를 그림 조각째 가져올지 본 결과</summary>
internal enum PieceCheck
{
    /// <summary>가져옴 (검열 자국은 도려냄)</summary>
    Taken,
    /// <summary>두 판이 같은 선을 따라 자를 수 없음</summary>
    NoCleanCut,
    /// <summary>주는 쪽 그림이 없는 자리에 걸침</summary>
    OutsideDonor,
    /// <summary>두 판에 같은 글 (글이 바뀌는 자리가 아님)</summary>
    SameText,
    /// <summary>주는 쪽에 새 글이 없음</summary>
    NoNewText,
    /// <summary>검열 자국이 글 자리에 닿거나 넓게 뭉갠 그림이 있음</summary>
    MarkOverText,
}

/// <summary>조각을 그만둔 검열 자국의 갈래</summary>
internal enum PieceMark
{
    /// <summary>없음</summary>
    None,
    /// <summary>검은 막대</summary>
    Bar,
    /// <summary>톤이 바뀐 면 (비치는 덧칠 등)</summary>
    Tone,
    /// <summary>흰 막대</summary>
    White,
    /// <summary>지워진 그림 선</summary>
    Erased,
    /// <summary>회색으로 뭉갠 그림 (모자이크·흐림)</summary>
    Greyed,
    /// <summary>조각에 안 삼킨 덩어리</summary>
    Far,
}

// 번역본 말풍선 옮기기의 둘째 걸음: 획으로 못 옮긴 글 자리를 바탕째 조각으로 가져옴
internal static partial class EditionOverlay
{
    // ── 조각 자르기 ──
    /// <summary>조각 끝에서 이만큼(px) 떨어진 띠에 차이가 없어야 이음매 없이 자름</summary>
    private const int BandIn = 6, BandOut = 16;
    /// <summary>띠에 있어도 되는 차이의 몫 (바닥 BandFew px)</summary>
    private const double BandShare = 0.004;
    private const int BandFew = 12;
    /// <summary>조각을 띠 안쪽으로 넓히는 px</summary>
    private const int PieceGrow = 8;
    /// <summary>블록 둘레 볼 창(px)과 넓히는 횟수 한도</summary>
    private const int PieceWindow = 260, PieceSteps = 40;
    /// <summary>조각 넓이 한도 (<see cref="AreaLimit"/>)</summary>
    private const int PieceBoxes = 10, PieceAreaMin = 60000;
    private const double PiecePage = 0.06, BigBoxes = 2;
    /// <summary>받는 쪽 글에서 글자 크기 × 이 배보다 먼 덩어리는 안 삼킴</summary>
    private const double ReachGlyphs = 2.5;
    private const int ReachMin = 80, ReachMax = 200;

    // ── 글이 바뀌는 자리인지 ──
    /// <summary>글과 둘레의 밝기 차가 이 몫 아래로 줄면 글이 사라진 것</summary>
    private const double VanishShare = 0.5;

    // ── 도려낼 검열 자국 (조각 안, 받는 쪽 글 자리 밖) ──
    /// <summary>주는 쪽에서 종이·먹·검정으로 보는 밝기</summary>
    private const int White = 215, InkDark = 100, Black = 60;
    /// <summary>막대 꼴 잣대: 흰 테 없는 새까만 곧은 띠나 통으로 굵은 덩어리</summary>
    private const double BareEdge = 0.4, BarBlack = 0.8, BarRatio = 2.5, BarFill = 0.55, BarShortHalf = 7, BlobHalf = 9, BlobDeep = 0.35, BarDeep = 4;
    private const int BarLong = 60, BarShortLong = 45, BlobLong = 120;
    /// <summary>흰 바탕 위 막대는 이만큼 꽉 차고 긴 띠만 (흰 테 두른 굵은 획과 가름)</summary>
    private const double WhiteBarFill = 0.8;
    private const int WhiteBarLong = 100;
    /// <summary>막대 곁의 흰 테 없는 검은 조각을 막대로 보는 거리·굵기</summary>
    private const int FragmentReach = 24, FragmentTouch = 6;
    private const double FragmentHalf = 5, CrumbHalf = 2.5;
    /// <summary>톤이 바뀐 면: 검정·흰 몫이 적은 굵은 덩어리</summary>
    private const double ToneShare = 0.5, ToneHalf = 6;
    /// <summary>굵은 흰 자리 잣대: 새 글이 없거나 새 글에서 먼 흰 면은 도려냄</summary>
    private const int PatchOpen = 13, PatchArea = 600, PatchFar = 200, BedMin = 40, BedMax = 120;
    private const double PatchInk = 0.005, BedGlyphs = 1.5;
    /// <summary>검은 글 상자: 번역본 검정 면의 바깥 테두리 안이 최소 네모의 이 몫 넘게 네모이고, 검정이 그 안의 이 몫을 넘으면 (흰 글자는 구멍)</summary>
    private const double TextBoxRect = 0.9, TextBoxSolid = 0.75;
    /// <summary>지워진 먹·뭉갠 먹 잣대 (새 글 곁·흰 자리 곁은 뺌)</summary>
    private const int PaperInk = 127, PaperMean = 190, NearNewInk = 6, NearWhite = 24, GreyClose = 15;
    /// <summary>이 크기(px)로 열면 사라지는 새 먹만 새 글의 근거로 셈</summary>
    private const int ThinStroke = 15;
    /// <summary>상자 안에서 이 크기로 열면 사라지는 지운 먹은 받는 쪽 글 획</summary>
    private const int BoxStroke = 15;
    /// <summary>먹 덩어리의 이 몫 넘게 마스크 안이면 밖의 끝도 글 획</summary>
    private const double TipShare = 0.6;
    /// <summary>도려낼 때 둘레로 더 넓히는 px</summary>
    private const int CutMargin = 3;
    /// <summary>막대 아닌 자국은 큰 덩어리만 닿음을 봄, 굵게 뭉갠 면은 모자이크</summary>
    private const int BigMark = 2000;
    private const double BigHalf = 4, MosaicHalf = 12;

    // ── 조각의 떠돌이 먹 (번역본의 글·바탕·효과음 자리 밖에서 새로 어두워진 먹) ──
    /// <summary>새 글 바탕 둘레로 지키는 px (흰 구름·글 상자의 테)</summary>
    private const int StrayBedRim = 6;
    /// <summary>반 굵기가 이보다(px) 큰 떠돌이 덩어리는 굵은 덩어리 (효과음 꼴)</summary>
    private const double StrayThick = 3;
    /// <summary>굵은 떠돌이 덩어리(곧고 가는 긴 줄 꼴은 빼고)의 픽셀 합이 이만큼이면 효과음 자리를 물음</summary>
    private const int SfxAskPx = 500;
    /// <summary>곧고 가는 긴 줄 꼴(검열선): 감싼 최소 네모의 짧은 변이 이(px) 이하이고 긴 변이 짧은 변의 StrayLineAspect 배 이상 — 효과음 자리를 물을지 셀 때 뺌</summary>
    private const double StrayLineWidth = 12, StrayLineAspect = 4;
    /// <summary>떠돌이 먹 둘레의 이만큼(px) 안에서 밝아진 픽셀은 그 흰 테로 같이 뺌</summary>
    private const int StrayRim = 6;
    /// <summary>번역본 글자 감지 마스크를 글 자리로 넓히는 px</summary>
    private const int TextZoneGrow = 6;
    /// <summary>효과음 글자 마스크를 효과음 자리로 넓히는 px (Koharu 마스크 격자가 성김)</summary>
    private const int SfxGrow = 8;
    /// <summary>다시 그린 풍선: 원고 풍선과 번역본 풍선이 서로의 경계에서 RedrawnSlack px 넘게 벗어난 넓이가 작은 풍선의 이 몫 이상이면 다시 그린 것 (테두리 굵기·스캔 차는 안 셈)</summary>
    private const double RedrawnShare = 0.06;
    private const int RedrawnSlack = 8;
    /// <summary>풍선으로 보는 볼록한 정도 (넓이 ÷ 볼록 껍질 넓이 — 칸 사이·몸 사이의 흰 면은 들쭉날쭉함)</summary>
    private const double RedrawnSolid = 0.75;
    /// <summary>풍선으로 보는 테두리: 안쪽 바로 밖 3px 고리에서 어두운(128 미만) 몫이 이 이상 (테두리 없는 그림의 흰 자리는 아님)</summary>
    private const double RedrawnOutline = 0.7;
    /// <summary>검정 상자(길쭉하지 않은 검열 상자): 감싼 최소 네모를 이만큼 채우고 반 굵기가 이(px) 이상인 새까만 덩어리</summary>
    private const double BoxFill = 0.85;
    private const int BoxHalf = 5;
    /// <summary>다시 그린 풍선 둘레로 떠돌이에서 빼는 px (새 테두리·옛 테두리)</summary>
    private const int RedrawnRim = 8;
    /// <summary>풍선을 찾을 때 종이로 보는 밝기 (이 값 이상)</summary>
    private const int RedrawnPaper = 200;
    /// <summary>번역본 풍선을 한 덩어리로 다시 잴 때 가장 큰 흰 덩어리가 고른 흰 면에서 차지해야 하는 몫 (나머지는 글자 속·표지 속 같은 작은 흰 조각)</summary>
    private const double RedrawnBody = 0.9;
    /// <summary>갈래 그림에서 떠돌이 먹의 색 (자홍)</summary>
    private static readonly Scalar StrayTrace = new(255, 0, 255);

    // ── 검열 감지기로 다시 보기 ──
    /// <summary>감지기 마스크를 넓히는 px (검출 가장자리가 막대보다 안쪽임)</summary>
    internal const int OracleGrow = 6;
    /// <summary>감지 검출에서 이만큼(px) 안의 막대 꼴은 같은 검열</summary>
    private const int OracleNear = 48;
    /// <summary>감지기 곁 막대 꼴의 긴 변 바닥(px)</summary>
    private const int NearBarLong = 36;
    /// <summary>남긴 막대와 이 각도 안으로 나란한 띠는 같은 빗금 묶음</summary>
    private const double ParallelDeg = 15, ChainRatio = 2, ChainHalf = 4;
    /// <summary>막대를 길이 방향으로 이어 갈 길이(px)와 줄의 검정 몫</summary>
    private const int AxisReach = 32;
    private const double AxisSolid = 0.8;
    /// <summary>조각이 감지 검출 안의 새 먹을 이만큼(px) 옮기면 다시 봄</summary>
    private const int CensorCopied = 200;
    /// <summary>감지기가 못 봐도 막대로 보는 꽉 찬 굵고 긴 띠 잣대</summary>
    private const double GeoFill = 0.78, GeoHalf = 7;
    private const int GeoLong = 80;
    /// <summary>자국을 글 둘레 띠 안으로 이어 도려내는 px</summary>
    private const int RingGrow = 8;
    /// <summary>도려낸 자리 밑 받는 쪽 획이 이보다(px) 많으면 메우기엔 넓음</summary>
    internal const int RemnantMax = 1500;
    /// <summary>글 자리 안에 번역본이 새로 칠한 크고 볼록한 검은 덩어리 잣대</summary>
    private const double SolidOld = 0.5, SolidConvex = 0.9;
    private const int SolidArea = 1000;
    /// <summary>다시 볼 때 넓은 볼 창·넓이 한도·띠 허용 몫</summary>
    private const int PieceWindowWide = 640;
    /// <summary>일부만 바뀐 블록: 둘레 창(px), 창 안 받는 쪽 먹의 하한, 사라진 먹·새 먹의 몫 하한, 바뀐 곳으로 볼 사라진 먹의 하한(px)</summary>
    private const int PartWindow = 41, PartInk = 30, PartMin = 80;
    private const double PartGone = 0.5, PartNew = 0.25;
    private const double PiecePageWide = 0.15, BandShareWide = 0.012;

    /// <summary>진단용: 블록마다 갈래 그림을 받음 (차이만 그림, <see cref="DrawTrace"/>)</summary>
    [ThreadStatic] internal static Action<int, Mat>? PieceTrace;

    /// <summary>블록의 받는 쪽 글: 어두운 글인지, 글자 크기</summary>
    private readonly record struct BlockInk(bool Dark, double Glyph);

    /// <summary>블록 상자 안 받는 쪽 글의 색·크기를 잼</summary>
    /// <returns>글 색과 글자 크기</returns>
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

    /// <summary>획으로 못 옮긴 글 자리를 바탕째 조각으로 가져옴 (검열 자국은 도려냄)</summary>
    /// <remarks>두 판이 같은 선을 따라 잘라야 이음매가 없음. 자국을 가를 수 없으면 그 자리는 그대로 둠</remarks>
    /// <param name="a">받는 쪽 그림</param>
    /// <param name="b">주는 쪽 그림 (겹쳐 맞춘 것)</param>
    /// <param name="area">차이 덩어리마다의 넓이</param>
    /// <param name="boxOf">차이 덩어리마다의 상자</param>
    /// <param name="outcome">블록마다의 결과 (가져오면 MovedAsPiece)</param>
    /// <param name="given">감지기가 준 블록 수 (그 뒤는 엄하게 봄)</param>
    /// <param name="hadInk">블록마다 글자 색 먹이 있었는지</param>
    /// <param name="checks">블록마다 본 결과 (안 봤으면 null)</param>
    /// <param name="cut">블록마다 도려낸 픽셀 수</param>
    /// <param name="why">블록마다 그만둔 자국의 갈래</param>
    /// <param name="second">블록마다 감지기로 다시 봤는지</param>
    /// <param name="pieces">가져올 조각 (여기에 더함)</param>
    /// <param name="bars">막대로 본 자리 (여기에 더함, 어디로도 안 옮김)</param>
    /// <param name="fill">얹은 뒤 메울 자리 (여기에 더함)</param>
    /// <param name="oracleOf">그 쪽 번역본의 검열 마스크를 구함 (없으면 null)</param>
    private static void TakePieces(Mat a, Mat b, Mat diff, Mat labels, int[] area, Rect[] boxOf, Mat textMask, Mat? valid, IReadOnlyList<Rect> blocks, int given, Rect page,
        OverlayOutcome?[] outcome, bool[] hadInk, PieceCheck?[] checks, int[] cut, PieceMark[] why, bool[] second, Mat pieces, Mat bars, Mat fill, Func<Mat?>? oracleOf, int[] partOf,
        (Rect Win, Mat Piece, Mat? Fill)?[] own, DonorZones? zones = null, Mat? stray = null, Mat? kept = null)
    {
        // 획으로 못 옮긴 자리 (결과 없는 것은 먹이 있을 때만)
        bool Left(int i) => outcome[i] == null ? hadInk[i] : outcome[i] is not (OverlayOutcome.Moved or OverlayOutcome.SameInBoth);
        if (!Enumerable.Range(0, blocks.Count).Any(Left)) return;
        using var mean = new Mat();
        Cv2.Blur(a, mean, new Size(15, 15));
        using var text7 = new Mat();
        using (var k15 = Ellipse(15)) Cv2.Dilate(textMask, text7, k15);
        // 감지기가 못 잡은 글 획의 끝도 글 자리로
        AddTips(a, textMask, blocks, page, text7);

        // 블록 하나의 조각을 봄 (wide = 넓은 창, loose = 띠 허용 큼, oracle 있으면 다시 보기, whole = 쪽 전체가 창)
        PieceTry Look(int i, Rect r, BlockInk ink, int reach, bool strict, bool wide, bool loose, Mat? oracle, bool whole = false)
        {
            var t = new PieceTry { Win = whole ? page : WindowFor(r, reach, page, boxOf, area, wide) };
            using var excluded = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Piece = PieceAround(diff, labels, area, textMask, blocks, outcome, i, r, t.Win, page, reach, excluded, wide, loose, partOf[i]);
            if (t.Piece == null) { t.Check = PieceCheck.NoCleanCut; return t; }
            if (valid != null)
            {
                // 주는 쪽 그림이 없는 자리에 걸친 조각: 받는 쪽 글 자리가 닿으면 못 가져오고, 안 닿으면 그 자리만 빼고 가져옴
                using var have = new Mat(valid, t.Win);
                using var gap = new Mat();
                Cv2.BitwiseNot(have, gap);
                Cv2.BitwiseAnd(gap, t.Piece, gap);
                if (Cv2.CountNonZero(gap) > 0)
                {
                    using (var textWin = new Mat(text7, t.Win)) Cv2.BitwiseAnd(gap, textWin, gap);
                    if (Cv2.CountNonZero(gap) > 0) { t.Check = PieceCheck.OutsideDonor; return t; }
                    Cv2.BitwiseAnd(t.Piece, have, t.Piece);
                }
            }
            t.Carve = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Bars = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Remnant = oracle == null ? null : new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            t.Trace = PieceTrace == null ? null : new Mat(t.Win.Size, MatType.CV_8UC3, Scalar.All(235));
            // 떠돌이 먹을 볼 때만 어두워진·밝아진 픽셀과 새 글 바탕을 떠 둠 (가져오기로 정한 조각에서 봄)
            if (zones != null)
            {
                t.DarkOut = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
                t.LightOut = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
                t.Beds = new Mat(t.Win.Size, MatType.CV_8UC1, Scalar.All(0));
            }
            using var oracleWin = oracle == null ? null : new Mat(oracle, t.Win);
            t.Check = CheckPiece(a, b, diff, textMask, text7, mean, t.Piece, excluded, ink, r, t.Win, strict, t.Carve, t.Bars, t.Trace, out t.Mark, oracleWin, t.Remnant, partOf[i] >= 0,
                t.DarkOut, t.LightOut, t.Beds);
            return t;
        }

        // 블록마다 번역본이 다시 그린 풍선 자리 (처음 필요할 때 한 번 — 조각마다 그 조각에 든 블록의 것을 모음)
        using var redrawnOf = new RedrawnBubbles();
        for (int i = 0; i < blocks.Count; i++)
        {
            if (!Left(i)) continue;
            var r = blocks[i] & page;
            if (r.Width < 2 || r.Height < 2) continue;
            var ink = InkOf(a, textMask, r);
            // 마스크에만 있는 글(더한 블록)은 엄하게 봄: 글이 안 바뀌면 바로 건너뜀
            bool strict = i >= given;
            // 블록의 바뀐 곳: 그 블록이 통째로 옮겨졌으면 같이 간 것
            bool part = partOf[i] >= 0;
            if (part && outcome[partOf[i]] is OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece) { outcome[i] = OverlayOutcome.SameInBoth; continue; }
            if (strict && !part && !BaseTextGoes(a, b, textMask, r, ink.Dark, out _)) { checks[i] = PieceCheck.SameText; continue; }
            int reach = (int)Math.Clamp(Math.Round(ReachGlyphs * ink.Glyph), ReachMin, ReachMax);
            var look = Look(i, r, ink, reach, strict, false, false, null);
            // 규칙이 그만두려는 조각과 검열 먹을 옮기려는 조각은 감지기로 다시 봄
            Mat? oracle = null;
            bool again = look.Check is PieceCheck.NoCleanCut or PieceCheck.NoNewText or PieceCheck.MarkOverText
                ? (oracle = oracleOf?.Invoke()) != null
                : look.Check == PieceCheck.Taken && (oracle = oracleOf?.Invoke()) != null && CopiesCensor(a, b, look, oracle);
            if (again)
            {
                // 자를 선이 없었으면 넓은 창·느슨한 띠로 다시 자름
                bool noCut = look.Check == PieceCheck.NoCleanCut;
                bool far = look.Mark == PieceMark.Far;
                look.Dispose();
                look = Look(i, r, ink, reach, strict, noCut || far, noCut, oracle!);
                // 창 밖으로 이어진 차이가 글을 덮으면 넓은 창으로 한 번 더
                if (look.Check == PieceCheck.MarkOverText && look.Mark == PieceMark.Far && !(noCut || far))
                {
                    look.Dispose();
                    look = Look(i, r, ink, reach, strict, true, false, oracle!);
                }
                // 넓은 창으로도 자를 선이 없으면 쪽 전체를 창으로 한 번 더 (차이가 창 끝까지 이어짐)
                if (look.Check == PieceCheck.NoCleanCut)
                {
                    look.Dispose();
                    look = Look(i, r, ink, reach, strict, true, true, oracle!, whole: true);
                }
                second[i] = true;
            }
            using (look)
            {
                checks[i] = look.Check;
                why[i] = look.Mark;
                // 막대 자리는 그만둬도 적어 둠 (어디로도 안 옮기게)
                if (look.Bars != null)
                    using (var slot = new Mat(bars, look.Win)) Cv2.BitwiseOr(slot, look.Bars, slot);
                if (look.Check != PieceCheck.Taken)
                {
                    if (look.Trace != null) PieceTrace?.Invoke(i, look.Trace);
                    continue;
                }
                // 도려낸 자리는 받는 쪽 그대로
                var piece = look.Piece!;
                var carve = look.Carve!;
                // 번역본이 다시 그린 풍선의 자리 (조각에 든 블록들의 것 — 번역본 글 자리를 알 때만, 처음 필요할 때 한 번)
                Mat? redrawn = null;
                bool redrawnAsked = false;
                Mat? Redrawn()
                {
                    if (redrawnAsked) return redrawn;
                    redrawnAsked = true;
                    if (zones?.Text is not { } text) return null;
                    redrawn = RedrawnIn(a, b, textMask, text, blocks, piece, look.Win, page, redrawnOf);
                    // 검열 감지 자리는 그 안이라도 안 풂 (감지기가 이미 돌았을 때만 — 새로 부르지 않음)
                    if (redrawn != null && oracle != null)
                        using (var found = new Mat(oracle, look.Win))
                            redrawn.SetTo(Scalar.All(0), found);
                    return redrawn;
                }
                try
                {
                    // 다시 그린 풍선 자리는 안 도려냄 (옛 풍선 조각이 새 테두리 곁에 안 남게 — 막대 꼴은 자리에서 이미 뺌)
                    if (zones != null && Cv2.CountNonZero(carve) > 0 && Redrawn() is { } bubble) carve.SetTo(Scalar.All(0), bubble);
                    using (var keep = new Mat())
                    {
                        Cv2.BitwiseNot(carve, keep);
                        Cv2.BitwiseAnd(carve, piece, carve);
                        cut[i] = Cv2.CountNonZero(carve);
                        Cv2.BitwiseAnd(piece, keep, piece);
                    }
                    using (var slot = new Mat(pieces, look.Win)) Cv2.BitwiseOr(slot, piece, slot);
                    // 떠돌이 먹은 이 조각에서만 빼서 따로 적음 (자리 판정은 그대로, 얹을 때만 뺌 — 다른 조각의 바탕은 안 건드림)
                    if (zones != null && stray != null && kept != null && look.DarkOut != null)
                    {
                        using var t7w = new Mat(text7, look.Win);
                        using var strayWin = new Mat(look.Win.Size, MatType.CV_8UC1, Scalar.All(0));
                        StrayInk(look.DarkOut, look.LightOut!, piece, t7w, look.Beds!, zones, look.Win, strayWin, Redrawn);
                        using (var slot = new Mat(stray, look.Win)) Cv2.BitwiseOr(slot, strayWin, slot);
                        using (var rest = new Mat())
                        {
                            Cv2.BitwiseNot(strayWin, rest);
                            Cv2.BitwiseAnd(rest, piece, rest);
                            using var slot = new Mat(kept, look.Win);
                            Cv2.BitwiseOr(slot, rest, slot);
                        }
                        look.Trace?.SetTo(StrayTrace, strayWin);
                    }
                }
                finally { redrawn?.Dispose(); }
                if (look.Trace != null) PieceTrace?.Invoke(i, look.Trace);
                // 도려낸 자리 밑 받는 쪽 획은 얹은 뒤 메움
                if (look.Remnant != null)
                    using (var slot = new Mat(fill, look.Win)) Cv2.BitwiseOr(slot, look.Remnant, slot);
                // 자리마다의 조각을 따로 적어 둠 (검열이 딸려 오면 그 자리만 물림)
                own[i] = (look.Win, piece.Clone(), look.Remnant?.Clone());
                outcome[i] = OverlayOutcome.MovedAsPiece;
            }
        }
        // 다른 블록의 조각에 거의 든 블록은 가져온 자리로 적음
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


    /// <summary>블록 하나의 조각을 본 결과 (마스크는 창 좌표)</summary>
    private sealed class PieceTry : IDisposable
    {
        public PieceCheck Check;
        public PieceMark Mark;
        public Rect Win;
        public Mat? Piece, Carve, Bars, Remnant, Trace, DarkOut, LightOut, Beds;

        public void Dispose()
        {
            Piece?.Dispose();
            Carve?.Dispose();
            Bars?.Dispose();
            Remnant?.Dispose();
            Trace?.Dispose();
            DarkOut?.Dispose();
            LightOut?.Dispose();
            Beds?.Dispose();
        }
    }

    /// <summary>번역본의 글·효과음 자리 (쪽 크기 0·255, 처음 물을 때 한 번만 구함)</summary>
    /// <param name="text">글 자리를 구할 함수 (null이면 모름)</param>
    /// <param name="sfx">효과음 자리를 구할 함수 (null이면 없음)</param>
    private sealed class DonorZones(Func<Mat?>? text, Func<Mat?>? sfx) : IDisposable
    {
        private Mat? _text, _sfx;
        private bool _textAsked, _sfxAsked;

        /// <summary>글 자리 (모르면 null)</summary>
        public Mat? Text
        {
            get
            {
                if (!_textAsked) { _textAsked = true; _text = text?.Invoke(); }
                return _text;
            }
        }

        /// <summary>효과음 자리를 물음 (쪽에서 한 번만)</summary>
        public void AskSfx()
        {
            if (_sfxAsked) return;
            _sfxAsked = true;
            _sfx = sfx?.Invoke();
        }

        /// <summary>이미 물은 효과음 자리 (안 물었거나 없으면 null — 묻지 않음)</summary>
        public Mat? SfxIfAsked => _sfxAsked ? _sfx : null;

        public void Dispose()
        {
            _text?.Dispose();
            _sfx?.Dispose();
        }
    }

    /// <summary>블록마다 구한 '번역본이 다시 그린 풍선' 자리와 그 창 (쪽 하나의 조각들이 같이 씀, 없으면 null)</summary>
    private sealed class RedrawnBubbles : Dictionary<int, (Mat Zone, Rect Win)?>, IDisposable
    {
        public void Dispose()
        {
            foreach (var z in Values) z?.Zone.Dispose();
        }
    }

    /// <summary>블록 둘레의 조각을 구함: 띠가 깨끗할 때까지 띠에 닿은 덩어리를 삼키며 넓힘</summary>
    /// <remarks>획만 한 덩어리는 한 픽셀만 닿아도 삼킴 (획 끝이 안 남게).
    /// 먼 덩어리·창 끝에 닿은 덩어리는 안 삼키고 도려냄</remarks>
    /// <param name="area">차이 덩어리마다의 넓이</param>
    /// <param name="self">이 블록의 번호</param>
    /// <param name="r">블록 상자</param>
    /// <param name="win">볼 창 (쪽 좌표)</param>
    /// <param name="reach">이보다 글에서 먼 덩어리는 안 삼킴 (px)</param>
    /// <param name="excluded">안 삼킨 덩어리 (창 크기, 여기에 적음)</param>
    /// <param name="wide">넓은 넓이 한도를 씀</param>
    /// <param name="loose">띠에 차이를 더 허용함</param>
    /// <returns>조각 (창 크기, 호출자가 해제). 못 자르면 null</returns>
    private static Mat? PieceAround(Mat diff, Mat labels, int[] area, Mat textMask, IReadOnlyList<Rect> blocks, OverlayOutcome?[] outcome, int self, Rect r, Rect win, Rect page,
        int reach, Mat excluded, bool wide = false, bool loose = false, int parent = -1)
    {
        using var diffWin = new Mat(diff, win);
        using var labelsWin = new Mat(labels, win);
        using var maskWin = new Mat(textMask, win);
        // 덩어리마다 글까지 최단 거리와 창 안쪽 끝에 닿는지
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
            // 창 안쪽 끝에 닿으면 너머를 못 봄, 너무 커져도 그만둠
            if (TouchesInnerEdge(region, win, page) || Cv2.CountNonZero(region) > limit) return null;
            // 모은 자리까지의 거리로 띠와 조각을 가림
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
                        // 안 삼킬 큰 덩어리는 도려내니 안 셈, 잔 부스러기는 셈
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
                // 띠가 지저분한데 삼킬 덩어리가 없으면 자를 선 없음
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
            if (!TakeHalfCoveredBlocks(region, piece, diffWin, maskWin, blocks, outcome, self, win, parent))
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

    /// <summary>조각의 넓이 한도 (상자 배수·쪽 몫, 큰 상자는 상자 배수까지)</summary>
    /// <param name="r">블록 상자</param>
    /// <param name="page">쪽</param>
    /// <param name="wide">넓은 한도를 씀</param>
    /// <returns>넓이 한도 (px)</returns>
    private static double AreaLimit(Rect r, Rect page, bool wide = false) => wide
        ? Math.Max(PiecePageWide * page.Width * page.Height, BigBoxes * r.Width * r.Height)
        : Math.Max(Math.Min(Math.Max((double)PieceBoxes * r.Width * r.Height, PieceAreaMin), PiecePage * page.Width * page.Height), BigBoxes * r.Width * r.Height);

    /// <summary>조각을 볼 창: 블록 둘레에 글 곁 덩어리의 상자를 더함</summary>
    /// <remarks>글에 이어진 덩어리가 창 밖으로 넘쳐 못 자르지 않게</remarks>
    /// <param name="r">블록 상자</param>
    /// <param name="reach">덩어리를 볼 블록 둘레 거리 (px)</param>
    /// <param name="wide">넓은 창을 씀</param>
    /// <returns>볼 창 (쪽 좌표)</returns>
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

    /// <summary>조각이 옆 블록의 글을 일부만 덮으면 그 블록 상자를 모은 자리에 더함</summary>
    /// <returns>더했으면 true (더 넓혀 봐야 함)</returns>
    private static bool TakeHalfCoveredBlocks(Mat region, Mat piece, Mat diffWin, Mat maskWin, IReadOnlyList<Rect> blocks, OverlayOutcome?[] outcome, int self, Rect win, int parent = -1)
    {
        bool added = false;
        for (int j = 0; j < blocks.Count; j++)
        {
            // 옮기는 블록은 제 글이 통째로 바뀌니 볼 것 없음
            // 바뀐 곳만 떼어 보는 조각은 제 블록(나머지는 같은 글)을 끌어들이지 않음
            if (j == self || j == parent || outcome[j] is OverlayOutcome.Moved or OverlayOutcome.MovedAsPiece) continue;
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

    /// <summary>모은 자리가 창의 안쪽 끝에 닿았는지 (쪽 끝은 뺌)</summary>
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

    /// <summary>조각을 가져와도 되는지 보고 검열 자국을 도려낼 자리로 적음</summary>
    /// <remarks>글 자리 밖의 막대·톤·흰 막대·지운 먹·뭉갠 먹은 도려내고, 새 글과 그 바탕은 가져옴.
    /// 자국이 글 자리에 닿으면 도려내도 받는 쪽 글이 남아 그만둠</remarks>
    /// <param name="text7">받는 쪽 글 마스크를 7px 불린 것</param>
    /// <param name="mean">받는 쪽 둘레 평균 (15×15)</param>
    /// <param name="piece">조각 (창 크기)</param>
    /// <param name="excluded">안 삼킨 덩어리 (창 크기)</param>
    /// <param name="ink">블록의 받는 쪽 글</param>
    /// <param name="r">블록 상자 (쪽 좌표)</param>
    /// <param name="win">볼 창 (쪽 좌표)</param>
    /// <param name="strict">자국이 하나라도 있으면 그만둠</param>
    /// <param name="carve">도려낼 자리 (여기에 적음)</param>
    /// <param name="bars">막대로 본 자리 (여기에 적음)</param>
    /// <param name="trace">진단용 갈래 그림 (없으면 null)</param>
    /// <param name="touched">그만둔 자국의 갈래</param>
    /// <param name="oracle">감지 검출 (창, 있으면 다시 보기)</param>
    /// <param name="remnant">얹은 뒤 메울 받는 쪽 획 (여기에 적음)</param>
    /// <param name="darkOutAt">가져오기로 정하면 글 자리 밖에서 어두워진 픽셀을 떠 둘 곳 (떠돌이 먹 재료, null이면 안 뜸)</param>
    /// <param name="lightOutAt">같은 때 글 자리 밖에서 밝아진 픽셀을 떠 둘 곳</param>
    /// <param name="bedsAt">같은 때 새 글 바탕을 떠 둘 곳</param>
    /// <returns>가져와도 되면 Taken, 아니면 그만둔 까닭</returns>
    private static PieceCheck CheckPiece(Mat a, Mat b, Mat diff, Mat textMask, Mat text7, Mat mean, Mat piece, Mat excluded, BlockInk ink, Rect r, Rect win,
        bool strict, Mat carve, Mat bars, Mat? trace, out PieceMark touched, Mat? oracle = null, Mat? remnant = null, bool part = false,
        Mat? darkOutAt = null, Mat? lightOutAt = null, Mat? bedsAt = null)
    {
        touched = PieceMark.None;
        // 블록의 바뀐 곳으로 고른 상자는 이미 글이 바뀌는 자리
        if (!BaseTextGoes(a, b, textMask, r, ink.Dark, out int baseInk) && !part) return PieceCheck.SameText;
        using var aw = new Mat(a, win);
        using var bw = new Mat(b, win);
        using var mw = new Mat(mean, win);
        using var dw = new Mat(diff, win);
        using var t7w = new Mat(text7, win);
        using var tw = new Mat(textMask, win);
        var box = new Rect(r.X - win.X, r.Y - win.Y, r.Width, r.Height);
        // 조각 안의 차이를 갈래로 나눔 (새 먹·흰 글·글 밖 변화·지운 먹·뭉갠 먹)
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
        // 새 글이 없으면 받는 쪽 글을 지우기만 하게 됨
        // 받는 쪽 글자가 지워진 자리는 새 글의 근거로 안 셈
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
            // 다시 볼 때는 새 글이 없어도 번역본 그대로 가져옴 (사용자 결정)
            if (oracle == null && ThinInk(ink.Dark ? newInk : newLight) + ThinInk(vanish) < Evidence * baseInk) return PieceCheck.NoNewText;
        }
        using var barMarks = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var tones = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var beds = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        // 어두워진 자국: 막대·톤이 바뀐 면
        MarkDarkShapes(darkOut, darker, white, bw, newInk, newLight, blackOut, tones, barMarks, beds);
        // 밝아진 톤
        MarkTones(lightOut, bw, tones);
        // 흰 막대 (새 글이 든 흰 바탕은 남김)
        using var whiteIn = new Mat();
        Cv2.BitwiseAnd(white, piece, whiteIn);
        using var whites = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        MarkWhitePatches(lightOut, whiteIn, newInk, ink.Glyph, whites, beds);
        // 글 자리 안에 새로 칠한 굵은 검정 (글 밖만 보는 판정이 못 봄)
        // 흰 글이면 안 봄 (드러난 검은 그림과 가를 수 없음)
        using var solid = ink.Dark ? SolidDarkInText(aw, bw, t7w, piece) : new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        // 그 덩어리 말고 새 먹이 있으면 덩어리는 글의 일부임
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
            // 감지 곁이거나 틀림없는 막대 꼴만 자국, 나머지는 번역본 글
            using var near = new Mat();
            using (var kNear = Ellipse(2 * OracleNear + 1)) Cv2.Dilate(oracle, near, kNear);
            KeepCensor(barMarks, near);
            KeepCensor(whites, near);
            // 감지 곁의 막대 꼴은 흰 테를 둘러도 같은 검열
            using var blackInText = new Mat();
            Cv2.Threshold(bw, blackInText, Black, 255, ThresholdTypes.BinaryInv);
            Cv2.BitwiseAnd(blackInText, t7w, blackInText);
            AddBarsNear(darkOut, bw, blackInText, near, barMarks);
            // 나란히 그은 빗금 묶음을 한 줄씩 이어 감
            ChainParallelBars(darkOut, bw, oracle, barMarks);
            // 막대에 이어진 주는 쪽 검정까지 막대 (끝이 새 글로 남지 않게)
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
            // 굵은 검정이 새 글의 전부면 감지기가 못 봐도 자국
            if (!alone) KeepCensor(solid, near);
            Cv2.BitwiseOr(barMarks, solid, barMarks);
            // 감지기가 찾은 자리는 통째로 막대
            using var found = new Mat();
            Cv2.BitwiseAnd(oracle, piece, found);
            Cv2.BitwiseOr(barMarks, found, barMarks);
        }
        // 감지기 없이 새 글이 그 덩어리뿐이면 가를 수 없음
        else if (alone)
        {
            touched = PieceMark.Bar;
            if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, [(PieceMark.Bar, solid)], solid);
            return PieceCheck.MarkOverText;
        }
        // 막대를 길이 방향으로 이어 감 (글 획에 붙은 끝이 안 남게)
        using (var blackAll = new Mat())
        using (var none = oracle == null ? new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0)) : null)
        {
            Cv2.Threshold(bw, blackAll, Black, 255, ThresholdTypes.BinaryInv);
            Cv2.BitwiseAnd(blackAll, piece, blackAll);
            ExtendAlongAxis(barMarks, oracle ?? none!, blackAll, tw);
        }
        // 상자 안의 가는 지운 먹은 받는 쪽 글 획이라 자국 아님
        using (var kBox = Ellipse(BoxStroke))
            foreach (var m in new[] { erased, greyed })
                using (var slot = new Mat(m, box))
                    Cv2.MorphologyEx(slot, slot, MorphTypes.Open, kBox);
        // 새 글의 먹 = 자국을 뺀 새 먹
        using var textInk = new Mat();
        Cv2.BitwiseOr(barMarks, tones, textInk);
        Cv2.BitwiseNot(textInk, textInk);
        Cv2.BitwiseAnd(textInk, newInk, textInk);
        // 새 글의 곁·바탕은 지운 먹·톤에서 뺌 (새 글의 테임)
        using (var keep = new Mat())
        {
            using (var kNew = Ellipse(2 * NearNewInk + 1)) Cv2.Dilate(textInk, keep, kNew);
            Cv2.BitwiseOr(keep, beds, keep);
            Cv2.BitwiseNot(keep, keep);
            Cv2.BitwiseAnd(erased, keep, erased);
            Cv2.BitwiseAnd(greyed, keep, greyed);
            Cv2.BitwiseAnd(tones, keep, tones);
        }
        // 흰 자리 곁은 번진 가장자리라 뭉갠 먹·톤에서 뺌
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
        // 뭉갠 먹은 넓혀 뭉갠 면째 도려냄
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
        // 남길 새 글 획은 도려낼 자리에서 뺌 (막대 곁 글자를 안 갉게)
        using var notKept = new Mat();
        using (var notMarks = new Mat())
        {
            Cv2.BitwiseNot(marks, notMarks);
            Cv2.BitwiseAnd(textInk, notMarks, notKept);
            using (var k3 = Ellipse(3)) Cv2.Dilate(notKept, notKept, k3);
            Cv2.BitwiseNot(notKept, notKept);
        }
        using var kCut = Ellipse(2 * CutMargin + 1);
        // 막대는 번진 둘레까지 적음
        Cv2.Dilate(barMarks, bars, kCut);
        Cv2.BitwiseAnd(bars, notKept, bars);
        // 자국이 글 자리에 닿으면 가를 수 없음: 갈래마다 봄
        using var spread = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using var one = new Mat();
        using var touch = new Mat();
        var kinds = new[] { (PieceMark.Bar, barMarks), (PieceMark.Far, excluded), (PieceMark.Tone, tones), (PieceMark.White, whites), (PieceMark.Erased, erased), (PieceMark.Greyed, greyed) };
        foreach (var (kind, mask) in kinds)
        {
            Cv2.Dilate(mask, one, kCut);
            Cv2.BitwiseOr(spread, one, spread);
            // 상자 안에 넓은 흰 막대는 받는 쪽 글자를 지운 것이라 그만둠
            if (kind == PieceMark.White)
                using (var inBox = new Mat(mask, box))
                    if (Cv2.CountNonZero(inBox) >= PatchArea)
                    {
                        touched = kind;
                        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, null);
                        return PieceCheck.MarkOverText;
                    }
            // 다시 볼 때는 톤만 봄 (나머지는 밑에 남는 획으로 판정)
            // 톤은 도려내면 이음매가 생기고 감지기도 못 봄
            if (oracle != null && kind != PieceMark.Tone) continue;
            // 넓게 뭉갠 그림은 깨끗이 못 도려내니 안 닿아도 그만둠
            if (kind == PieceMark.Greyed)
                using (var big = BigOnly(mask, MosaicHalf))
                    if (Cv2.CountNonZero(big) > 0)
                    {
                        touched = kind;
                        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, big);
                        return PieceCheck.MarkOverText;
                    }
            // 막대는 조금만 닿아도, 다른 자국은 큰 덩어리만 봄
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
        // 엄한 블록은 자국이 하나라도 있으면 그만둠 (지운 선은 뺌)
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
            // 자국 끝을 글 둘레 띠 안까지, 감지 자리는 통째로 도려냄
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
            // 막대 둘레 검정은 새 글 곁이어도 도려냄 (끝이 안 남게)
            using (var core = new Mat())
            using (var blackAll = new Mat())
            {
                Cv2.Dilate(barMarks, core, kCut);
                Cv2.Threshold(bw, blackAll, Black, 255, ThresholdTypes.BinaryInv);
                Cv2.BitwiseAnd(core, blackAll, core);
                Cv2.BitwiseAnd(core, piece, core);
                Cv2.BitwiseOr(carve, core, carve);
            }
            // 도려낸 자리 밑 받는 쪽 획: 좁으면 얹은 뒤 메움
            using var left = new Mat();
            Cv2.BitwiseAnd(carve, tw, left);
            Cv2.BitwiseAnd(left, piece, left);
            // 블록의 바뀐 곳만 떼어 본 조각: 제 상자 밖의 글(같은 글)은 남는 글이라 메우지 않음
            if (part)
            {
                using var own = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
                var near = new Rect(box.X - CutMargin, box.Y - CutMargin, box.Width + 2 * CutMargin, box.Height + 2 * CutMargin) & new Rect(0, 0, win.Width, win.Height);
                using (var slot = new Mat(own, near)) slot.SetTo(Scalar.All(255));
                Cv2.BitwiseAnd(left, own, left);
            }
            if (Cv2.CountNonZero(left) > RemnantMax)
            {
                // 규칙이 본 자국 밑에 넓게 남으면 그대로 둠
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
                // 감지 자리 밑에 넓게 남으면 안 도려내고 번역본 그대로 씀 (사용자 결정 — 번역 우선, 띠가 와도 됨). 블록의 바뀐 곳만 본 조각은 그만둠
                if (part)
                {
                    touched = KindOver(left, kinds, kCut);
                    if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, left);
                    return PieceCheck.MarkOverText;
                }
                carve.SetTo(Scalar.All(0));
                bars.SetTo(Scalar.All(0));
                if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, left);
                KeepForStray(darkOut, lightOut, beds, darkOutAt, lightOutAt, bedsAt);
                return PieceCheck.Taken;
            }
            if (remnant != null) Cv2.BitwiseOr(remnant, left, remnant);
        }
        if (trace != null) DrawTrace(trace, piece, t7w, beds, newInk, kinds, null);
        KeepForStray(darkOut, lightOut, beds, darkOutAt, lightOutAt, bedsAt);
        return PieceCheck.Taken;
    }

    /// <summary>가져오기로 정한 조각의 떠돌이 먹 재료(어두워진·밝아진 픽셀, 새 글 바탕)를 떠 둠 (떠 둘 곳이 null이면 안 함)</summary>
    private static void KeepForStray(Mat darkOut, Mat lightOut, Mat beds, Mat? darkOutAt, Mat? lightOutAt, Mat? bedsAt)
    {
        if (darkOutAt != null) darkOut.CopyTo(darkOutAt);
        if (lightOutAt != null) lightOut.CopyTo(lightOutAt);
        if (bedsAt != null) beds.CopyTo(bedsAt);
    }

    /// <summary>가져올 조각 안의 떠돌이 먹을 적음: 받는 쪽 글 자리·번역본 글 자리·새 글 바탕 밖에서 새로 어두워진 픽셀</summary>
    /// <remarks>효과음 꼴 덩어리(굵고 곧은 줄이 아닌 것)가 남으면 그 쪽의 효과음 자리를 물음 — 그 안은 PlanFor 끝에서 통째로 돌려놓음. 번진 가장자리와 두른 흰 테까지 넓혀 적음</remarks>
    /// <param name="darkOut">받는 쪽 글 자리 밖에서 어두워진 픽셀 (창)</param>
    /// <param name="lightOut">받는 쪽 글 자리 밖에서 밝아진 픽셀 (창)</param>
    /// <param name="piece">조각 (창)</param>
    /// <param name="t7w">받는 쪽 글 자리 (창)</param>
    /// <param name="beds">새 글의 바탕 (창)</param>
    /// <param name="zones">번역본의 글·효과음 자리 (null이면 안 봄)</param>
    /// <param name="win">창 (쪽 좌표)</param>
    /// <param name="stray">떠돌이 먹 (창 크기, 여기에 적음 — null이면 안 봄)</param>
    /// <param name="redrawn">번역본이 다시 그린 풍선의 자리를 구함 (창 크기, 없으면 null — 그 안은 안 뺌. 치우는 것은 부른 쪽)</param>
    private static void StrayInk(Mat darkOut, Mat lightOut, Mat piece, Mat t7w, Mat beds, DonorZones? zones, Rect win, Mat? stray, Func<Mat?>? redrawn = null)
    {
        if (zones == null || stray == null || Cv2.CountNonZero(darkOut) == 0) return;
        // 지킬 자리: 새 글 바탕과 그 테
        using var keep = new Mat();
        using (var kBed = Ellipse(2 * StrayBedRim + 1)) Cv2.Dilate(beds, keep, kBed);
        using var left = new Mat();
        void Outside()
        {
            Cv2.BitwiseNot(keep, left);
            Cv2.BitwiseAnd(left, darkOut, left);
        }
        Outside();
        if (Cv2.CountNonZero(left) == 0) return;
        // 번역본 글 자리를 모르면 안 뺌
        if (zones.Text is not { } text) return;
        using (var slot = new Mat(text, win)) Cv2.BitwiseOr(keep, slot, keep);
        Outside();
        if (Cv2.CountNonZero(left) == 0) return;
        // 효과음 꼴 덩어리(굵고 줄 꼴이 아닌 것)가 남으면 그 쪽의 효과음 자리를 물음 — 그 안은 PlanFor 끝에서 모든 조각에 돌려놓음
        if (SfxLikePx(left) >= SfxAskPx) zones.AskSfx();
        // 번진 둘레와 두른 흰 테까지, 조각 안의 받는 쪽 글 자리·지킬 자리 밖만
        using (var rim = new Mat())
        {
            using (var kRim = Ellipse(2 * StrayRim + 1)) Cv2.Dilate(left, rim, kRim);
            Cv2.BitwiseAnd(rim, lightOut, rim);
            using (var kCut = Ellipse(2 * CutMargin + 1)) Cv2.Dilate(left, left, kCut);
            Cv2.BitwiseOr(left, rim, left);
        }
        Cv2.BitwiseAnd(left, piece, left);
        Cv2.BitwiseOr(keep, t7w, keep);
        Cv2.BitwiseNot(keep, keep);
        Cv2.BitwiseAnd(left, keep, stray);
        // 번역본이 다시 그린 풍선의 자리는 안 뺌 (새 테두리를 빼면 글이 원고 풍선 밖으로 걸침)
        if (Cv2.CountNonZero(stray) > 0 && redrawn?.Invoke() is { } bubble) stray.SetTo(Scalar.All(0), bubble);
    }

    /// <summary>번역본이 다시 그린 풍선의 자리: 원고 풍선과 그 안에 든 번역본 글을 품은 번역본 풍선이 다르면 두 풍선과 둘레 띠</summary>
    /// <param name="a">받는 쪽 (회색)</param>
    /// <param name="b">번역본 (회색, 겹쳐 맞춘 것)</param>
    /// <param name="textMask">받는 쪽 글 마스크</param>
    /// <param name="donorText">번역본 글 자리 (쪽 크기)</param>
    /// <param name="r">받는 쪽 블록 상자</param>
    /// <returns>볼 창 크기의 마스크와 그 창 (블록 글이 두 판에 같거나, 두 풍선 가운데 하나라도 못 찾거나, 두 풍선이 거의 같으면 null)</returns>
    internal static (Mat Zone, Rect Win)? RedrawnBubble(Mat a, Mat b, Mat textMask, Mat donorText, Rect r, Rect page)
    {
        // 글이 바뀌는 블록만 (두 판에 같은 글이면 옮길 까닭이 없음)
        if (!BaseTextGoes(a, b, textMask, r, InkOf(a, textMask, r).Dark, out _)) return null;
        using var k7 = Ellipse(7);
        // 원고 풍선: 블록 글 곁의 종이
        using var oldSeed = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        using (var slot = new Mat(oldSeed, r))
        using (var m = new Mat(textMask, r))
            Cv2.Dilate(m, slot, k7);
        if (TextBubble(a, textMask, oldSeed, r, page) is not { } old) return null;
        using var oldInside = old.Inside;
        // 번역본 풍선: 원고 풍선 안에 든 번역본 글 곁의 종이
        using var nowSeed = new Mat(a.Size(), MatType.CV_8UC1, Scalar.All(0));
        using (var slot = new Mat(nowSeed, old.Win))
        using (var dt = new Mat(donorText, old.Win))
        {
            Cv2.Dilate(dt, slot, k7);
            Cv2.BitwiseAnd(slot, oldInside, slot);
        }
        // 안 잡히면 한 덩어리로 다시 잼 (쪽 끝에 닿은 글로 패인 홈·곁의 작은 흰 조각 때문에 빠진 것)
        if ((TextBubble(b, donorText, nowSeed, r, page) ?? TextBubble(b, donorText, nowSeed, r, page, oneBody: true)) is not { } now) return null;
        using var nowInside = now.Inside;
        // 두 풍선이 거의 같으면 다시 그린 것이 아님 (전과 같이 뺌)
        if (Apart(oldInside, nowInside) < RedrawnShare * Math.Min(Cv2.CountNonZero(oldInside), Cv2.CountNonZero(nowInside))) return null;
        // 두 풍선과 둘레 띠 (두 풍선은 같은 창에서 찾음)
        var both = new Mat();
        Cv2.BitwiseOr(oldInside, nowInside, both);
        using (var kRim = Ellipse(2 * RedrawnRim + 1)) Cv2.Dilate(both, both, kRim);
        return (both, old.Win);
    }

    /// <summary>조각에 든 블록들의 '번역본이 다시 그린 풍선' 자리를 모음 (블록마다 처음 필요할 때 한 번 구해 found에 둠 — 치우는 것은 부른 쪽)</summary>
    /// <param name="piece">조각 (창)</param>
    /// <param name="win">조각의 창</param>
    /// <returns>창 크기의 마스크 (없으면 null)</returns>
    internal static Mat? RedrawnIn(Mat a, Mat b, Mat textMask, Mat donorText, IReadOnlyList<Rect> blocks, Mat piece, Rect win, Rect page,
        Dictionary<int, (Mat Zone, Rect Win)?> found)
    {
        Mat? zone = null;
        for (int j = 0; j < blocks.Count; j++)
        {
            var r = blocks[j] & page;
            var inWin = r & win;
            if (r.Width < 2 || r.Height < 2 || inWin.Width < 1 || inWin.Height < 1) continue;
            // 조각에 안 든 블록은 안 봄
            using (var had = new Mat(piece, new Rect(inWin.X - win.X, inWin.Y - win.Y, inWin.Width, inWin.Height)))
                if (Cv2.CountNonZero(had) == 0) continue;
            if (!found.TryGetValue(j, out var bubble)) found[j] = bubble = RedrawnBubble(a, b, textMask, donorText, r, page);
            if (bubble is not { } z) continue;
            var common = z.Win & win;
            if (common.Width < 1 || common.Height < 1) continue;
            zone ??= new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
            using var src = new Mat(z.Zone, new Rect(common.X - z.Win.X, common.Y - z.Win.Y, common.Width, common.Height));
            using var dst = new Mat(zone, new Rect(common.X - win.X, common.Y - win.Y, common.Width, common.Height));
            Cv2.BitwiseOr(dst, src, dst);
        }
        if (zone != null) WithoutBars(zone, b, win);
        return zone;
    }

    /// <summary>다시 그린 풍선 자리에서 번역본의 막대 꼴·검정 상자 꼴 새까만 덩어리를 번진 둘레까지 뺌 (검열 막대·상자는 그 안이라도 안 옮김)</summary>
    /// <param name="zone">다시 그린 풍선 자리 (창, 여기서 고침)</param>
    private static void WithoutBars(Mat zone, Mat b, Rect win)
    {
        using var bw = new Mat(b, win);
        // 새까만 픽셀만 (회색 톤은 안 듦 — 톤과 이어진 막대도 떨어짐)
        using var black = new Mat();
        Cv2.Threshold(bw, black, Black, 255, ThresholdTypes.BinaryInv);
        // 자리에 닿은 덩어리 가운데 막대 꼴·검정 상자 꼴 (꼴은 자리 경계에 안 잘린 덩어리 전체로 봄, 번진 둘레까지)
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(black, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
        using var marks = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        for (int k = 1; k < n; k++)
        {
            if (stats.At<int>(k, 4) < MinBlob) continue;
            var box = new Rect(stats.At<int>(k, 0), stats.At<int>(k, 1), stats.At<int>(k, 2), stats.At<int>(k, 3));
            using var comp = new Mat();
            using (var lb = new Mat(labels, box)) Cv2.InRange(lb, new Scalar(k), new Scalar(k), comp);
            using (var touch = new Mat())
            {
                using (var zw = new Mat(zone, box)) Cv2.BitwiseAnd(zw, comp, touch);
                if (Cv2.CountNonZero(touch) == 0) continue;
            }
            if (!IsGeometricBar(comp) && !IsBlackBox(comp)) continue;
            using var at = new Mat(marks, box);
            at.SetTo(Scalar.All(255), comp);
        }
        if (Cv2.CountNonZero(marks) == 0) return;
        using (var kRim = Ellipse(2 * StrayRim + 1)) Cv2.Dilate(marks, marks, kRim);
        zone.SetTo(Scalar.All(0), marks);
    }

    /// <summary>검정 상자 꼴: 감싼 최소 네모를 꽉 채우고 두꺼운 덩어리 (길쭉하지 않은 검열 상자 — 막대 꼴보다 채움은 엄하고 길이는 안 봄)</summary>
    private static bool IsBlackBox(Mat comp)
    {
        using var points = new Mat();
        Cv2.FindNonZero(comp, points);
        if (points.Rows < MinBlob) return false;
        var rect = Cv2.MinAreaRect(points);
        if (points.Rows < BoxFill * rect.Size.Width * rect.Size.Height) return false;
        using var padded = new Mat();
        Cv2.CopyMakeBorder(comp, padded, 1, 1, 1, 1, BorderTypes.Constant, Scalar.All(0));
        using var dist = new Mat();
        Cv2.DistanceTransform(padded, dist, DistanceTypes.L2, DistanceTransformMasks.Mask3);
        Cv2.MinMaxLoc(dist, out _, out double half);
        return half >= BoxHalf;
    }

    /// <summary>두 마스크가 서로의 경계에서 RedrawnSlack px 넘게 벗어난 픽셀 수</summary>
    private static int Apart(Mat x, Mat y)
    {
        using var k = Ellipse(2 * RedrawnSlack + 1);
        using var near = new Mat();
        using var off = new Mat();
        Cv2.Dilate(y, near, k);
        Cv2.Subtract(x, near, off);
        int n = Cv2.CountNonZero(off);
        Cv2.Dilate(x, near, k);
        Cv2.Subtract(y, near, off);
        return n + Cv2.CountNonZero(off);
    }

    /// <summary>글을 품은 닫힌 흰 면(풍선)의 안쪽: 가는 목은 끊고(NeckOpen) 구멍까지 메움</summary>
    /// <param name="img">볼 판 (회색, 쪽 크기)</param>
    /// <param name="text">그 판의 글 자리 (쪽 크기 — 안쪽의 그림 선을 셀 때 뺌)</param>
    /// <param name="seed">풍선을 고르는 픽셀 (쪽 크기)</param>
    /// <param name="r">블록 상자 (볼 창·넓이 한도의 기준)</param>
    /// <param name="oneBody">한 덩어리로 다시 잼: 고른 면 가운데 가장 큰 흰 덩어리만(RedrawnBody 몫 미만이면 null) + 그 안의 쪽 끝에 닿은 글 획</param>
    /// <returns>창 크기의 안쪽과 그 창 (고를 면이 없거나 창 끝에 닿거나 너무 넓거나 들쭉날쭉하거나 안에 그림 선이 많거나 테두리가 안 검으면 null)</returns>
    private static (Mat Inside, Rect Win)? TextBubble(Mat img, Mat text, Mat seed, Rect r, Rect page, bool oneBody = false)
    {
        int grow = NeckWindow * Math.Max(r.Width, r.Height);
        var win = new Rect(r.X - grow, r.Y - grow, r.Width + 2 * grow, r.Height + 2 * grow) & page;
        using var paper = new Mat();
        using (var iw = new Mat(img, win)) Cv2.Threshold(iw, paper, RedrawnPaper - 1, 255, ThresholdTypes.Binary);
        using var core = new Mat();
        // 쪽 밖은 종이가 아닌 것으로 침 (쪽 끝의 가는 흰 테도 끊기게)
        using (var k = Ellipse(NeckOpen)) Cv2.MorphologyEx(paper, core, MorphTypes.Open, k, borderType: BorderTypes.Constant, borderValue: Scalar.All(0));
        using var labels = new Mat();
        if (Cv2.ConnectedComponents(core, labels, PixelConnectivity.Connectivity4, MatType.CV_32S) <= 1) return null;
        var ids = new HashSet<int>();
        using var region = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        using (var seedWin = new Mat(seed, win))
            unsafe
            {
                for (int y = 0; y < win.Height; y++)
                {
                    byte* sd = (byte*)seedWin.Ptr(y);
                    int* l = (int*)labels.Ptr(y);
                    for (int x = 0; x < win.Width; x++)
                        if (sd[x] != 0 && l[x] > 0) ids.Add(l[x]);
                }
                if (ids.Count == 0) return null;
                // 한 덩어리로 잴 때는 가장 큰 흰 덩어리만 (나머지가 작은 조각일 때만 — 조각난 흰 면은 풍선 아님)
                if (oneBody && (ids = OneBody(labels, ids)).Count == 0) return null;
                for (int y = 0; y < win.Height; y++)
                {
                    int* l = (int*)labels.Ptr(y);
                    byte* rg = (byte*)region.Ptr(y);
                    for (int x = 0; x < win.Width; x++)
                        if (l[x] > 0 && ids.Contains(l[x])) rg[x] = 255;
                }
            }
        // 한 덩어리로 잴 때는 쪽 끝에 닿은 글 획도 면에 넣음 (쪽 밖을 종이가 아닌 것으로 쳐 그 글자 자리가 홈으로 패임)
        if (oneBody) AddEdgeText(region, text, win, page);
        if (TouchesInnerEdge(region, win, page)) return null;
        int area = Cv2.CountNonZero(region);
        if (area > ClosedBoxes * r.Width * r.Height || area > ClosedPage * page.Width * page.Height) return null;
        Cv2.FindContours(region, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        // 들쭉날쭉한 흰 면(칸 사이·몸 사이)은 풍선이 아님
        double shape = 0, hull = 0;
        foreach (var c in contours)
        {
            shape += Cv2.ContourArea(c);
            hull += Cv2.ContourArea(Cv2.ConvexHull(c));
        }
        if (shape < RedrawnSolid * hull) return null;
        var inside = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        Cv2.DrawContours(inside, contours, -1, Scalar.All(255), -1);
        // 안쪽에 글 아닌 먹(그림 선)이 많으면 풍선이 아님 (몸의 흰 면 등)
        using var ink = new Mat();
        using (var iw = new Mat(img, win)) Cv2.Threshold(iw, ink, 127, 255, ThresholdTypes.BinaryInv);
        using (var tw = new Mat(text, win))
        using (var k15 = Ellipse(15))
        using (var off = new Mat())
        {
            Cv2.Dilate(tw, off, k15);
            Cv2.BitwiseNot(off, off);
            Cv2.BitwiseAnd(ink, off, ink);
        }
        Cv2.BitwiseAnd(ink, inside, ink);
        if (Cv2.CountNonZero(ink) > ClosedStray * Cv2.CountNonZero(inside))
        {
            inside.Dispose();
            return null;
        }
        // 테두리가 검어야 풍선 (테두리 없는 그림의 흰 자리·작은 흰 점은 아님)
        using var ring = new Mat();
        using (var k = Ellipse(7)) Cv2.Dilate(inside, ring, k);
        Cv2.Subtract(ring, inside, ring);
        using var darkRing = new Mat();
        using (var iw = new Mat(img, win)) Cv2.Threshold(iw, darkRing, 127, 255, ThresholdTypes.BinaryInv);
        Cv2.BitwiseAnd(darkRing, ring, darkRing);
        if (Cv2.CountNonZero(darkRing) < RedrawnOutline * Cv2.CountNonZero(ring))
        {
            inside.Dispose();
            return null;
        }
        return (inside, win);
    }

    /// <summary>고른 흰 덩어리 가운데 가장 큰 것 하나</summary>
    /// <param name="labels">덩어리 번호 (CV_32S)</param>
    /// <param name="ids">고른 덩어리 번호</param>
    /// <returns>가장 큰 덩어리 번호 하나 (그 몸이 고른 넓이의 RedrawnBody 몫에 못 미치면 빈 것 — 몸 = 그 덩어리 + 그 볼록 껍질 안에 반 넘게 든 덩어리)</returns>
    internal static unsafe HashSet<int> OneBody(Mat labels, HashSet<int> ids)
    {
        var size = new Dictionary<int, int>();
        int rows = labels.Rows, cols = labels.Cols;
        for (int y = 0; y < rows; y++)
        {
            int* l = (int*)labels.Ptr(y);
            for (int x = 0; x < cols; x++)
                if (l[x] > 0 && ids.Contains(l[x])) size[l[x]] = size.GetValueOrDefault(l[x]) + 1;
        }
        int top = size.MaxBy(p => p.Value).Key;
        // 가장 큰 덩어리의 볼록 껍질 (그 안에 든 조각은 글자 속 같은 구멍이라 몸으로 셈)
        using var hull = new Mat(rows, cols, MatType.CV_8UC1, Scalar.All(0));
        using (var mine = new Mat(rows, cols, MatType.CV_8UC1, Scalar.All(0)))
        {
            for (int y = 0; y < rows; y++)
            {
                int* l = (int*)labels.Ptr(y);
                byte* m = (byte*)mine.Ptr(y);
                for (int x = 0; x < cols; x++)
                    if (l[x] == top) m[x] = 255;
            }
            Cv2.FindContours(mine, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            foreach (var c in contours) Cv2.FillConvexPoly(hull, Cv2.ConvexHull(c), Scalar.All(255));
        }
        var within = new Dictionary<int, int>();
        for (int y = 0; y < rows; y++)
        {
            int* l = (int*)labels.Ptr(y);
            byte* h = (byte*)hull.Ptr(y);
            for (int x = 0; x < cols; x++)
                if (h[x] != 0 && size.ContainsKey(l[x])) within[l[x]] = within.GetValueOrDefault(l[x]) + 1;
        }
        int body = size.Where(p => p.Key == top || 2 * within.GetValueOrDefault(p.Key) >= p.Value).Sum(p => p.Value);
        return body >= RedrawnBody * size.Values.Sum() ? [top] : [];
    }

    /// <summary>흰 면의 볼록 껍질 안에서 쪽 끝에 닿은 글 덩어리의 획을 면에 더함</summary>
    /// <param name="region">창 크기의 흰 면 (제자리에 더함)</param>
    /// <param name="text">글 자리 (쪽 크기)</param>
    /// <param name="win">볼 창</param>
    /// <param name="page">쪽 범위 (창 끝 가운데 쪽 끝인 곳만 봄)</param>
    private static unsafe void AddEdgeText(Mat region, Mat text, Rect win, Rect page)
    {
        using var ink = new Mat();
        using (var tw = new Mat(text, win)) Cv2.Threshold(tw, ink, 0, 255, ThresholdTypes.Binary);
        using var labels = new Mat();
        if (Cv2.ConnectedComponents(ink, labels, PixelConnectivity.Connectivity8, MatType.CV_32S) <= 1) return;
        int rows = win.Height, cols = win.Width;
        // 쪽 끝에 닿은 글 덩어리
        var edge = new HashSet<int>();
        for (int y = 0; y < rows; y++)
        {
            int* l = (int*)labels.Ptr(y);
            if ((y == 0 && win.Top == page.Top) || (y == rows - 1 && win.Bottom == page.Bottom))
                for (int x = 0; x < cols; x++)
                    if (l[x] > 0) edge.Add(l[x]);
            if (win.Left == page.Left && l[0] > 0) edge.Add(l[0]);
            if (win.Right == page.Right && l[cols - 1] > 0) edge.Add(l[cols - 1]);
        }
        if (edge.Count == 0) return;
        // 흰 면의 볼록 껍질 안만 (곁의 다른 글·쪽 번호는 안 넣음)
        using var hull = new Mat(win.Size, MatType.CV_8UC1, Scalar.All(0));
        Cv2.FindContours(region, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        foreach (var c in contours) Cv2.FillConvexPoly(hull, Cv2.ConvexHull(c), Scalar.All(255));
        for (int y = 0; y < rows; y++)
        {
            int* l = (int*)labels.Ptr(y);
            byte* h = (byte*)hull.Ptr(y);
            byte* rg = (byte*)region.Ptr(y);
            for (int x = 0; x < cols; x++)
                if (h[x] != 0 && l[x] > 0 && edge.Contains(l[x])) rg[x] = 255;
        }
    }

    /// <summary>번역본 글 자리: 글자 감지 마스크를 넓힌 것과 글줄 상자</summary>
    /// <param name="textMask">번역본 글자 감지 마스크 (쪽 크기, CV_8UC1)</param>
    /// <param name="lines">글줄 감지 상자 (쪽 좌표)</param>
    /// <returns>쪽 크기 마스크 (호출자가 해제)</returns>
    internal static Mat TextZone(Mat textMask, IReadOnlyList<Rect> lines)
    {
        var zone = new Mat();
        using (var k = Ellipse(2 * TextZoneGrow + 1)) Cv2.Dilate(textMask, zone, k);
        FillBoxes(zone, lines);
        return zone;
    }

    /// <summary>번역본 효과음 자리: Koharu가 효과음(라벨 1)으로 본 글자 마스크를 쪽 크기로 펴 넓힌 것 (영역 상자는 안 씀 — 쪽의 절반을 덮기도 함)</summary>
    /// <param name="page">번역본 쪽의 Koharu 감지</param>
    /// <returns>쪽 크기 마스크 (호출자가 해제)</returns>
    internal static Mat SfxZone(Engine.KoharuPage page)
    {
        using var glyphs = new Mat(page.Height, page.Width, MatType.CV_8UC1, Scalar.All(0));
        foreach (var d in page.Detections.Where(d => d.LabelId == 1))
        {
            // 격자 logit을 쪽 크기로 쌍선형 → 0보다 크면 안
            using var grid = new Mat(d.Mask.Height, d.Mask.Width, MatType.CV_32FC1);
            Marshal.Copy(d.Mask.Logits, 0, grid.Data, d.Mask.Logits.Length);
            using var big = new Mat();
            Cv2.Resize(grid, big, glyphs.Size(), 0, 0, InterpolationFlags.Linear);
            using var on = new Mat();
            Cv2.Threshold(big, on, 0, 255, ThresholdTypes.Binary);
            on.ConvertTo(on, MatType.CV_8UC1);
            Cv2.BitwiseOr(glyphs, on, glyphs);
        }
        return SfxZone(glyphs);
    }

    /// <summary>번역본 효과음 자리: 효과음 글자 마스크를 SfxGrow px 넓힌 것</summary>
    /// <param name="glyphs">효과음 글자 마스크 (쪽 크기, CV_8UC1)</param>
    /// <returns>쪽 크기 마스크 (호출자가 해제)</returns>
    internal static Mat SfxZone(Mat glyphs)
    {
        var zone = new Mat();
        using (var k = Ellipse(2 * SfxGrow + 1)) Cv2.Dilate(glyphs, zone, k);
        return zone;
    }

    /// <summary>떠돌이 먹을 빼기 전 꼴의 옮길 자리 (옮길 자리 ∪ 떠돌이 − 막대) — 덩어리를 가를 때 씀 (떠돌이가 없으면 null)</summary>
    /// <param name="plan">옮길 자리 계획</param>
    /// <returns>쪽 크기 마스크 (호출자가 해제)</returns>
    internal static Mat? Joined(OverlayPlan plan)
    {
        if (Cv2.CountNonZero(plan.Stray) == 0) return null;
        var joined = new Mat();
        Cv2.BitwiseOr(plan.CopyMask, plan.Stray, joined);
        using var noBars = new Mat();
        Cv2.BitwiseNot(plan.Bars, noBars);
        Cv2.BitwiseAnd(joined, noBars, joined);
        return joined;
    }

    /// <summary>마스크에 네모들을 칠함 (쪽 밖은 자름)</summary>
    private static void FillBoxes(Mat mask, IEnumerable<Rect> boxes)
    {
        var page = new Rect(0, 0, mask.Width, mask.Height);
        foreach (var box in boxes)
        {
            var r = box & page;
            if (r.Width < 1 || r.Height < 1) continue;
            using var slot = new Mat(mask, r);
            slot.SetTo(Scalar.All(255));
        }
    }

    /// <summary>효과음 꼴 덩어리의 픽셀 합: 반 굵기가 StrayThick을 넘고 곧고 가는 긴 줄 꼴(검열선)이 아닌 것</summary>
    private static int SfxLikePx(Mat mask)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(mask, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var half = Thickness(mask, lab, n);
        int px = 0;
        for (int k = 1; k < n; k++)
        {
            if (half[k] <= StrayThick) continue;
            var box = new Rect(st.At<int>(k, 0), st.At<int>(k, 1), st.At<int>(k, 2), st.At<int>(k, 3));
            using var labHere = new Mat(lab, box);
            using var comp = new Mat();
            Cv2.InRange(labHere, new Scalar(k), new Scalar(k), comp);
            var band = BandOf(comp);
            // 곧고 가는 긴 줄은 검열선이라 안 셈
            if (band.Short <= StrayLineWidth && band.Long >= StrayLineAspect * Math.Max(1, band.Short)) continue;
            px += st.At<int>(k, 4);
        }
        return px;
    }

    /// <summary>블록의 받는 쪽 글이 주는 쪽에서 사라지는지</summary>
    /// <param name="r">블록 상자</param>
    /// <param name="dark">어두운 글인지</param>
    /// <param name="baseInk">마스크 아래 받는 쪽 글자 색 픽셀 수</param>
    /// <returns>사라지면 true</returns>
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


    /// <summary>글 자리에 감지기가 못 잡은 글 획의 끝을 더함</summary>
    /// <remarks>먹 덩어리가 거의 마스크 안일 때만 (그림에 이어진 획은 뺌)</remarks>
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
                        // 거의 마스크 안인 덩어리의 마스크 밖 끝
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

    /// <summary>새 먹 가운데 가는 획의 픽셀 수 (넓은 바탕은 안 셈)</summary>
    private static int ThinInk(Mat ink)
    {
        using var wide = new Mat();
        using (var k = Ellipse(ThinStroke)) Cv2.MorphologyEx(ink, wide, MorphTypes.Open, k);
        return Cv2.CountNonZero(ink) - Cv2.CountNonZero(wide);
    }

    /// <summary>진단용 갈래 그림을 그림 (자국은 갈래마다 색, 닿은 곳은 파랑)</summary>
    /// <param name="touch">글 자리에 닿은 곳 (없으면 null)</param>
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


    /// <summary>글 자리 안에 번역본이 새로 칠한 굵은 검은 덩어리를 찾음</summary>
    /// <remarks>받는 쪽도 검던 덩어리는 원래 있던 그림이라 뺌</remarks>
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

    /// <summary>자국 마스크에서 감지 곁이거나 틀림없는 막대 꼴인 덩어리만 남김</summary>
    /// <param name="mask">자국 마스크 (고침)</param>
    /// <param name="near">넓힌 감지 검출</param>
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


    /// <summary>감지 곁의 새까만 곧은 띠를 막대에 더함</summary>
    /// <remarks>글 둘레 띠에 잘린 막대가 짧아 보이지 않게 띠 안 검정을 붙여 잼</remarks>
    /// <param name="darkOut">글 자리 밖에서 어두워진 픽셀</param>
    /// <param name="bw">주는 쪽 그림 (창)</param>
    /// <param name="blackInText">글 둘레 띠 안의 주는 쪽 검정</param>
    /// <param name="near">넓힌 감지 검출</param>
    /// <param name="bars">막대 (여기에 더함)</param>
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


    /// <summary>덩어리 하나의 띠 꼴을 잼</summary>
    /// <param name="comp">덩어리 하나의 마스크</param>
    /// <returns>긴 변·짧은 변·채움·반 굵기·방향(도) (점이 없으면 0)</returns>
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

    /// <summary>나란히 그은 빗금 묶음을 막대로 이어 감 (감지기가 한 줄만 찾을 때)</summary>
    /// <param name="darkOut">글 자리 밖에서 어두워진 픽셀</param>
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
            // 곧은 띠가 아니면 후보 아님 (막대 곁만 보니 조금 느슨함)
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

    /// <summary>막대 양 끝에서 폭의 줄이 거의 검정인 동안 길이 방향으로 이어 감</summary>
    /// <remarks>받는 쪽 글 마스크 안은 재지도 더하지도 않음</remarks>
    /// <param name="bars">남긴 막대 (더함)</param>
    /// <param name="oracle">넓힌 감지 검출 (감지기 없으면 빈 마스크)</param>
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
            // 양 끝에서 한 줄씩: 줄이 거의 검정이면 더하고 아니면 멈춤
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


    /// <summary>옮기려는 조각이 감지 검출 안의 새 먹을 옮기는지</summary>
    /// <param name="a">받는 쪽 그림</param>
    /// <param name="b">주는 쪽 그림 (겹쳐 맞춘 것)</param>
    /// <param name="look">규칙이 옮기려는 조각</param>
    /// <param name="oracle">넓힌 감지 검출 (쪽)</param>
    /// <returns>검열 먹이 따라오면 true</returns>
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

    /// <summary>덩어리가 꽉 차고 굵고 긴 곧은 띠(틀림없는 막대)인지</summary>
    /// <param name="comp">덩어리 하나의 마스크</param>
    /// <returns>막대 꼴이면 true</returns>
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

    /// <summary>남는 받는 쪽 획을 가장 많이 덮은 자국의 갈래</summary>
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

    /// <summary>글과 둘레의 밝기 차가 주는 쪽에서 크게 줄었는지 (글이 사라짐)</summary>
    /// <remarks>두 판에 같은 글은 곁의 검열 자국을 끌어오므로 걸러야 함</remarks>
    /// <param name="ink">받는 쪽 글의 먹 (상자 크기)</param>
    /// <param name="mask">받는 쪽 글 마스크 (상자 크기)</param>
    /// <returns>사라졌으면 true</returns>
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

    /// <summary>글 밖에서 어두워진 덩어리 가운데 막대·톤이 바뀐 면을 적음</summary>
    /// <remarks>흰 테 두른 획·구불한 획·가는 줄은 글로 봄. 흰 글을 품은 검은 면은 새 글의 바탕</remarks>
    /// <param name="darkOut">글 자리 밖에서 어두워진 픽셀</param>
    /// <param name="darker">어두워진 픽셀 전부 (새 글 획 굵기를 잼)</param>
    /// <param name="white">주는 쪽의 흰 픽셀</param>
    /// <param name="bw">주는 쪽 (창)</param>
    /// <param name="newInk">어두운 새 먹</param>
    /// <param name="newLight">밝은 새 먹 (흰 글)</param>
    /// <param name="blackOut">글 자리 밖 조각 안의 주는 쪽 검정</param>
    /// <param name="tones">톤이 바뀐 면 (여기에 더함)</param>
    /// <param name="bars">막대 (여기에 더함)</param>
    /// <param name="beds">새 글의 바탕 (여기에 더함)</param>
    private static void MarkDarkShapes(Mat darkOut, Mat darker, Mat white, Mat bw, Mat newInk, Mat newLight, Mat blackOut, Mat tones, Mat bars, Mat beds)
    {
        using var lab = new Mat();
        using var st = new Mat();
        using var ce = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(darkOut, lab, st, ce, PixelConnectivity.Connectivity8, MatType.CV_32S);
        if (n <= 1) return;
        // 덩어리마다 반 굵기와 속·검정·흰 픽셀 수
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
        // 새 글의 획 굵기: 어두워진 덩어리 반 굵기의 가운뎃값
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
        var kind = new int[n];   // 0 글, 1 막대, 2 톤, 3 막대 곁 조각 후보, 4 바짝 붙어야 조각, 5 검은 글 상자의 일부
        // 번역본 검정의 이어진 면 번호와 면마다 검은 글 상자인지 (처음 물을 때 셈)
        using var blackLab = BlackRegions(bw);
        var boxes = new Dictionary<int, Mat?>();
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
            // 새 흰 글을 품은 검은 글 상자의 일부 (원고 상자보다 넓어진 자리·테 — 그 자리 흰 글자는 원고도 희어 새 흰 먹이 아님): 막대로 안 봄
            if (InTextBox(comp, box, blackLab, boxes, newLight))
            {
                kind[k] = 5;
                using var bedHere = new Mat(beds, box);
                Cv2.BitwiseOr(bedHere, comp, bedHere);
                continue;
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
                // 흰 테 없음: 곧은 띠·굵은 덩어리는 막대, 나머지는 조각 후보
                if (straight || (half[k] >= BlobHalf && deepShare >= BlobDeep && longSide >= BlobLong)) kind[k] = 1;
                else kind[k] = 3;
            }
            // 흰 바탕 위 막대: 새 글 획보다 훨씬 굵고 꽉 찬 긴 띠
            else if (straight && half[k] > newLimit && fill >= WhiteBarFill && longSide >= WhiteBarLong) kind[k] = 1;
        }
        using var barMask = new Mat(darkOut.Size(), MatType.CV_8UC1, Scalar.All(0));
        PaintKinds(lab, kind, 1, barMask);
        if (Cv2.CountNonZero(barMask) > 0 && (kind.Contains(3) || kind.Contains(4)))
        {
            // 막대에 붙은 후보, 새 글보다 막대에 가까운 굵은 후보는 막대 (되풀이)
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
            // 검은 픽셀만 따라 막대에 닿는 덩어리는 그림 선에 갈린 막대 끝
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
                        if (g[x] != 0 && l[x] > 0 && kind[l[x]] is not (2 or 5)) reached.Add(l[x]);
                }
            }
            foreach (int k in reached) kind[k] = 1;
            barMask.SetTo(Scalar.All(0));
            PaintKinds(lab, kind, 1, barMask);
        }
        foreach (var inside in boxes.Values) inside?.Dispose();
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


    /// <summary>번역본 검정(Black 이하)의 이어진 면 번호 (창 크기, CV_32S)</summary>
    internal static Mat BlackRegions(Mat bw)
    {
        using var black = new Mat();
        Cv2.Threshold(bw, black, Black, 255, ThresholdTypes.BinaryInv);
        var lab = new Mat();
        Cv2.ConnectedComponents(black, lab, PixelConnectivity.Connectivity8, MatType.CV_32S);
        return lab;
    }

    /// <summary>덩어리가 새 흰 글을 품은 검은 글 상자의 일부인지 (가장 많이 겹치는 번역본 검정 면을 봄)</summary>
    /// <param name="comp">덩어리 (box 크기)</param>
    /// <param name="box">덩어리 둘레 상자 (창 좌표)</param>
    /// <param name="blackLab">번역본 검정의 이어진 면 번호 (창 크기)</param>
    /// <param name="boxes">면마다 글 상자의 바깥 테두리 안 (글 상자가 아니면 null — 여기에 모아 둠, 호출자가 해제)</param>
    private static bool InTextBox(Mat comp, Rect box, Mat blackLab, Dictionary<int, Mat?> boxes, Mat newLight)
    {
        var count = new Dictionary<int, int>();
        using (var labHere = new Mat(blackLab, box))
            unsafe
            {
                for (int y = 0; y < box.Height; y++)
                {
                    int* l = (int*)labHere.Ptr(y);
                    byte* c = (byte*)comp.Ptr(y);
                    for (int x = 0; x < box.Width; x++)
                        if (c[x] != 0 && l[x] > 0) count[l[x]] = count.GetValueOrDefault(l[x]) + 1;
                }
            }
        if (count.Count == 0) return false;
        int region = count.MaxBy(kv => kv.Value).Key;
        if (!boxes.TryGetValue(region, out var inside)) boxes[region] = inside = TextBoxArea(blackLab, region, newLight);
        return inside != null;
    }

    /// <summary>번역본 검정 면 하나가 새 흰 글을 품은 검은 글 상자면 그 바깥 테두리 안을 돌려줌</summary>
    /// <remarks>테두리 안이 거의 네모(TextBoxRect)이고, 검정이 TextBoxSolid 몫 넘고(흰 글자는 구멍 — 모자이크 격자·빗금은 덜 참), 원고가 검던 자리의 새 흰 먹(가는 획)을 품을 때.
    /// 상자에 붙어 삐져나온 막대는 네모를 깨뜨려 글 상자로 안 봄</remarks>
    /// <param name="blackLab">번역본 검정의 이어진 면 번호 (창 크기)</param>
    /// <param name="region">면 번호</param>
    /// <returns>테두리 안 마스크 (창 크기, 호출자가 해제 — 글 상자가 아니면 null)</returns>
    internal static Mat? TextBoxArea(Mat blackLab, int region, Mat newLight)
    {
        var inside = new Mat(blackLab.Size(), MatType.CV_8UC1, Scalar.All(0));
        int px;
        Point[][] outline;
        using (var part = new Mat())
        {
            Cv2.InRange(blackLab, new Scalar(region), new Scalar(region), part);
            px = Cv2.CountNonZero(part);
            Cv2.FindContours(part, out outline, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            Cv2.DrawContours(inside, outline, -1, Scalar.All(255), -1);
        }
        int area = Cv2.CountNonZero(inside);
        bool ok = area >= MinInk && px >= TextBoxSolid * area;
        if (ok)
        {
            // 네모다움: 테두리 안 넓이 / 그 점들을 두르는 최소 네모
            var rect = Cv2.MinAreaRect(outline.SelectMany(c => c).ToArray());
            ok = area >= TextBoxRect * rect.Size.Width * rect.Size.Height;
        }
        if (ok)
            using (var held = new Mat())
            {
                Cv2.BitwiseAnd(inside, newLight, held);
                int ink = ThinInk(held);
                ok = ink >= MinInk && ink >= PatchInk * area;
            }
        if (ok) return inside;
        inside.Dispose();
        return null;
    }

    /// <summary>자국 가운데 넓고 굵은 덩어리만 남김</summary>
    /// <param name="minHalf">반 굵기 바닥</param>
    /// <returns>새 마스크 (호출자가 해제)</returns>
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

    /// <summary>글 밖에서 밝아진 굵은 면 가운데 톤이 바뀐 면을 적음</summary>
    /// <param name="changed">글 밖에서 밝아진 픽셀</param>
    /// <param name="bw">주는 쪽 (창)</param>
    /// <param name="tones">톤이 바뀐 면 (여기에 더함)</param>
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

    /// <summary>글 밖에서 밝아진 굵은 자리 가운데 흰 막대를 적음</summary>
    /// <remarks>새 글이 든 흰 면은 바탕이라 남김. 새 글에서 멀리 뻗은 넓은 흰 자리는 도려냄</remarks>
    /// <param name="lightOut">글 밖에서 밝아진 픽셀</param>
    /// <param name="whiteIn">조각 안의 주는 쪽 흰 픽셀</param>
    /// <param name="newInk">새 글의 획</param>
    /// <param name="glyph">받는 쪽 글자 크기</param>
    /// <param name="marks">흰 막대 (여기에 적음)</param>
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

    /// <summary>글이 일부만 바뀐 블록에서 바뀐 곳의 상자를 찾음</summary>
    /// <remarks>큰 효과음과 작은 글이 한 블록이면 블록째로는 같은 글로 보여 작은 글이 남음.
    /// 받는 쪽 먹이 사라지고 새 먹도 생긴 곳만 고름 (새 먹만 생긴 곳은 검열 자국일 수 있음)</remarks>
    /// <param name="a">받는 쪽 그림</param>
    /// <param name="b">주는 쪽 그림 (겹쳐 맞춘 것)</param>
    /// <param name="blocks">글 블록 (감지기 블록과 더한 블록)</param>
    /// <returns>바뀐 곳의 상자와 그 블록의 번호</returns>
    internal static List<(Rect Box, int Parent)> ChangedParts(Mat a, Mat b, Mat textMask, IReadOnlyList<Rect> blocks, Rect page)
    {
        var found = new List<(Rect, int)>();
        using var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 3));
        using var k15 = Ellipse(15);
        for (int i = 0; i < blocks.Count; i++)
        {
            var r = blocks[i] & page;
            if (r.Width < 2 || r.Height < 2) continue;
            bool dark = InkOf(a, textMask, r).Dark;
            // 블록째로 바뀌는 글은 그 블록이 맡음
            if (BaseTextGoes(a, b, textMask, r, dark, out int baseInk) || baseInk < MinInk) continue;
            using var ar = new Mat(a, r);
            using var br = new Mat(b, r);
            using var tr = new Mat(textMask, r);
            var inkKind = dark ? ThresholdTypes.BinaryInv : ThresholdTypes.Binary;
            using var ia = new Mat();
            using var ib = new Mat();
            Cv2.Threshold(ar, ia, 127, 255, inkKind);
            Cv2.Threshold(br, ib, 127, 255, inkKind);
            using var notA = new Mat();
            using var notB = new Mat();
            Cv2.BitwiseNot(ia, notA);
            Cv2.BitwiseNot(ib, notB);
            // 받는 쪽 글의 먹 · 그 가운데 사라진 먹 · 글 둘레에 새로 생긴 먹 (가장자리 1px은 겹침 오차라 깎음)
            using var ink = new Mat();
            using var gone = new Mat();
            using var fresh = new Mat();
            Cv2.BitwiseAnd(ia, tr, ink);
            Cv2.BitwiseAnd(ink, notB, gone);
            using (var zone = new Mat())
            {
                Cv2.Dilate(tr, zone, k15);
                Cv2.BitwiseAnd(ib, notA, fresh);
                Cv2.BitwiseAnd(fresh, zone, fresh);
            }
            Cv2.Erode(ink, ink, k3);
            Cv2.Erode(gone, gone, k3);
            Cv2.Erode(fresh, fresh, k3);
            if (Cv2.CountNonZero(gone) < PartMin) continue;
            // 둘레 창 안의 몫으로 바뀐 곳을 가림
            using var inkSum = WindowSum(ink);
            using var goneSum = WindowSum(gone);
            using var freshSum = WindowSum(fresh);
            using var changed = new Mat(r.Size, MatType.CV_8UC1, Scalar.All(0));
            unsafe
            {
                for (int y = 0; y < r.Height; y++)
                {
                    byte* pi = (byte*)ink.Ptr(y);
                    float* si = (float*)inkSum.Ptr(y);
                    float* sg = (float*)goneSum.Ptr(y);
                    float* sf = (float*)freshSum.Ptr(y);
                    byte* ch = (byte*)changed.Ptr(y);
                    for (int x = 0; x < r.Width; x++)
                        if (pi[x] != 0 && si[x] >= PartInk && sg[x] >= PartGone * si[x] && sf[x] >= PartNew * si[x]) ch[x] = 255;
                }
            }
            if (Cv2.CountNonZero(changed) == 0) continue;
            // 가까운 곳끼리 한 상자로
            Cv2.Dilate(changed, changed, k15);
            using var lab = new Mat();
            int n = Cv2.ConnectedComponents(changed, lab, PixelConnectivity.Connectivity8, MatType.CV_32S);
            var lost = new int[n];
            var x0 = new int[n]; var y0 = new int[n]; var x1 = new int[n]; var y1 = new int[n];
            Array.Fill(x0, int.MaxValue); Array.Fill(y0, int.MaxValue); Array.Fill(x1, -1); Array.Fill(y1, -1);
            unsafe
            {
                for (int y = 0; y < r.Height; y++)
                {
                    int* l = (int*)lab.Ptr(y);
                    byte* pi = (byte*)ink.Ptr(y);
                    byte* pg = (byte*)gone.Ptr(y);
                    for (int x = 0; x < r.Width; x++)
                    {
                        int k = l[x];
                        if (k == 0 || pi[x] == 0) continue;
                        if (pg[x] != 0) lost[k]++;
                        if (x < x0[k]) x0[k] = x;
                        if (x > x1[k]) x1[k] = x;
                        if (y < y0[k]) y0[k] = y;
                        if (y > y1[k]) y1[k] = y;
                    }
                }
            }
            for (int k = 1; k < n; k++)
                if (lost[k] >= PartMin)
                    found.Add((new Rect(r.X + x0[k] - 2, r.Y + y0[k] - 2, x1[k] - x0[k] + 5, y1[k] - y0[k] + 5) & page, i));
        }
        return found;
    }

    /// <summary>픽셀마다 둘레 창(PartWindow) 안의 켜진 픽셀 수</summary>
    private static Mat WindowSum(Mat mask)
    {
        using var f = new Mat();
        mask.ConvertTo(f, MatType.CV_32FC1, 1.0 / 255);
        var sum = new Mat();
        Cv2.BoxFilter(f, sum, MatType.CV_32FC1, new Size(PartWindow, PartWindow), null, false, BorderTypes.Constant);
        return sum;
    }
}
