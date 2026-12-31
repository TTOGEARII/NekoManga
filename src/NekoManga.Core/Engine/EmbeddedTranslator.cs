using System.Text.RegularExpressions;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>번역된 말풍선 하나 (원본 이미지 좌표)</summary>
/// <remarks>ManualRect 뒤는 전부 기본값이 있는 끝 매개변수라 옛 사이드카 JSON도 그대로 읽힘.
/// StyleScale 이하는 블록별 스타일 덮어쓰기 (결과 창의 '이 풍선만')</remarks>
public record TextBlockInfo(
    int X1, int Y1, int X2, int Y2,
    string SourceText,
    string Translation,
    double FontSize,
    bool Vertical,
    string FontColorHex,
    bool ManualRect = false,       // 손으로 조정한 상자 → 식자 때 풍선 폭 자동 측정(WidenToBubble)을 건너뜀
    double StyleScale = 1.0,       // 블록별 크기 배율 (1 = 쪽 공통 크기 그대로)
    string Align = "",             // Left/Center/Right, 비면 쪽 기본(LetterAlign)
    int BoldOverride = -1,         // -1 = 쪽 설정, 0 = 보통, 1 = 굵게
    bool Italic = false,           // 쪽 기본(LetterItalic)에 더해 켬
    double LineSpacing = 0,        // 줄간격 배율, 0이면 쪽 기본(LetterLineSpacing)
    string ColorOverride = "",     // 블록별 글자색 #RRGGBB (비면 전역 규칙)
    double RotationDeg = 0,        // 글자 회전 (도)
    // 아래 넷은 결과 창 식자 탭의 '선택한 풍선' 글자 속성 (없으면 자동·쪽 설정)
    double SizePx = 0,             // 글자 크기 (결과 그림 px), 0 = 자동 (풍선에 맞춤 × StyleScale)
    string FontFamily = "",        // 글꼴, 비면 쪽 설정
    double OutlinePx = -1,         // 외곽선 두께 (px), 음수 = 쪽 설정(자동 두께), 0 = 없음
    string OutlineColor = "",      // 외곽선 색 #RRGGBB, 비면 쪽 설정
    bool Hidden = false,           // 숨김 (지우지 않고 안 그림, 되살릴 수 있음)
    bool ManualLines = false,      // 줄을 직접 나눔 → Translation의 줄바꿈 그대로 그리고 자동 줄 나눔 안 함
    bool Added = false,            // [새 글 넣기]로 넣은 블록 (원문 없음, 지우면 숨기지 않고 목록에서 뺌)
    bool Sfx = false,              // 풍선 밖 효과음 (원문을 지우고 굵게 덮음, 자리에 맞춘 크기, TextRenderer.SfxStyle)
    string Machine = "",           // 번역기가 낸 글. Translation이 이와 다르면 사용자가 고친 글 (IsEdited), 비면 모름
    string Review = "",            // 번역 확인 까닭 (ReviewMark), 비면 없음. 글을 고치면 표시가 안 보임 (NeedsReview)
    // 아래 넷은 원문 글자를 픽셀에서 잰 값 (SourceGlyph, 식자가 원문의 크기·굵기·글꼴을 따라감)
    // 잰 값만 저장하고 굵게·명조의 문턱은 식자 때 걺 (문턱을 고쳐도 다시 번역 안 해도 됨). 0 = 못 잼 → 전처럼 식자
    double SrcEm = 0,              // 글자 한 칸 크기 (원본 px)
    double SrcStroke = 0,          // 고른 획 굵기 ÷ SrcEm
    double SrcThick = 0,           // 굵은 획 굵기 ÷ SrcEm (굵기 판정이 보는 값)
    double SrcContrast = 0,        // 세로 획 ÷ 가로 획 굵기 (명조 2 이상, 고딕 1쯤), 0 = 못 잼
    string Prior = "",             // 화 전체 검수가 고치기 전의 글 (되돌리기용, 두 번 검수해도 처음 글 유지)
    string PriorReview = "",       // 검수가 덮은 확인 표시 (Filled·Failed), 되돌릴 때 복원 (ChapterReview.Restore)
    string Declined = "",          // 되돌리기로 거절한 검수 글 (같은 글은 다시 안 받음)
    // 늦게 넣은 블록 종류 (0 = 보통, LateBlocks의 상수). 기존 식자·문맥에 안 낌
    int Late = 0,
    // 원문으로 되돌린 글 (숨기고 원고의 글을 손질 레이어에 되살림 — SourceBack). 켜졌을 때만 적음
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool KeptSource = false)
{
    /// <summary>식자 탭에 보여 줄 원문 (OCR 글, 앞뒤 공백·줄바꿈 뗌)</summary>
    /// <returns>원문. [새 글 넣기]로 만든 글·옛 json이라 없으면 "" (창이 칸을 접음)</returns>
    public string ShownSource() => SourceText?.Trim() ?? "";

    /// <summary>번역을 확인해야 하는 줄인지 (표시가 있고 글이 번역기가 낸 그대로일 때). 사용자가 고치면 확인한 것으로 봄</summary>
    /// <remarks>속성이 아니라 메서드인 것은 속성이면 사이드카 json에 섞여 나가서임</remarks>
    /// <returns>확인할 줄이면 true</returns>
    public bool NeedsReview() => !string.IsNullOrEmpty(Review) && Translation == Machine;

    /// <summary>사용자가 번역 글을 고쳤는지 (번역기가 낸 글을 알고 지금 글이 다를 때). 다시 돌려도 이 글은 지킴</summary>
    /// <returns>고쳤으면 true</returns>
    public bool IsEdited() => !string.IsNullOrEmpty(Machine) && Translation != Machine;

    /// <summary>원문이 같을 때 '같은 풍선'으로 보는 자리 겹침(IoU)의 하한</summary>
    internal const double CarrySamePlace = 0.5;
    /// <summary>글을 달리 읽었을 때 '같은 풍선'으로 보는 자리 겹침의 하한 (거의 같은 상자일 때만)</summary>
    internal const double CarrySameBox = 0.8;
    /// <summary>그때 두 원문이 비슷해야 하는 비율 (같은 글자 수 ÷ 긴 쪽 길이). 같은 자리의 전혀 다른 글에는 안 옮김</summary>
    internal const double CarryAlike = 0.6;

    /// <summary>다시 번역한 블록에 전 식자 정보에서 사용자가 고친 글을 옮김 (사용자 결정)</summary>
    /// <remarks>같은 풍선 = 원문이 같고 자리가 겹치거나 그 원문이 양쪽에 하나뿐, 또는 원문이 비슷하고 상자가 거의 같음.
    /// 옮기는 건 글과 직접 나눈 줄뿐 (자리·크기·색은 새로 잡은 대로). Machine은 이번 번역기 글로 둬서 다음에도 '고친 글'로 남음.
    /// 옛 블록은 한 번만 쓰고 효과음과 대사는 섞지 않음</remarks>
    /// <param name="fresh">다시 번역한 블록들</param>
    /// <param name="old">전 식자 정보의 블록들</param>
    /// <param name="kept">옮긴 줄 수</param>
    /// <returns>고친 글을 옮긴 블록들</returns>
    public static List<TextBlockInfo> CarryEdits(IReadOnlyList<TextBlockInfo> fresh, IReadOnlyList<TextBlockInfo> old, out int kept)
    {
        var result = fresh.ToList();
        kept = 0;
        // 공백을 뺀 원문 (비교용)
        static string Key(TextBlockInfo b) => string.Concat((b.SourceText ?? "").Where(c => !char.IsWhiteSpace(c)));
        // 두 상자의 겹침 비율 (IoU)
        static double Iou(TextBlockInfo a, TextBlockInfo b)
        {
            double w = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1), h = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
            if (w <= 0 || h <= 0) return 0;
            double inter = w * h, union = (double)(a.X2 - a.X1) * (a.Y2 - a.Y1) + (double)(b.X2 - b.X1) * (b.Y2 - b.Y1) - inter;
            return union <= 0 ? 0 : inter / union;
        }
        // 두 글이 비슷한지 (같이 든 글자 수(중복 포함) ÷ 긴 쪽 길이 ≥ CarryAlike)
        static bool Alike(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return false;
            var left = b.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
            int common = 0;
            foreach (char c in a)
                if (left.TryGetValue(c, out int n) && n > 0) { left[c] = n - 1; common++; }
            return common >= CarryAlike * Math.Max(a.Length, b.Length);
        }
        var used = new bool[old.Count];
        for (int i = 0; i < result.Count; i++)
        {
            var f = result[i];
            string key = Key(f);
            int best = -1;
            double bestScore = -1;
            for (int j = 0; j < old.Count; j++)
            {
                var o = old[j];
                if (used[j] || !o.IsEdited() || o.Sfx != f.Sfx) continue;   // [새 글 넣기]로 넣은 글은 번역기 글이 없어 IsEdited가 아님
                double iou = Iou(f, o);
                bool same = key.Length > 0 && Key(o) == key;
                bool only = same && fresh.Count(x => Key(x) == key) == 1 && old.Count(x => Key(x) == key) == 1;   // 원문이 양쪽에 하나뿐 (상자를 옮겨 놓은 블록)
                if (!(same ? iou >= CarrySamePlace || only : iou >= CarrySameBox && Alike(key, Key(o)))) continue;
                double score = iou + (same ? 1 : 0);   // 원문이 같은 쪽 우선, 그 안에서는 더 겹치는 쪽
                if (score > bestScore) { best = j; bestScore = score; }
            }
            if (best < 0) continue;
            used[best] = true;
            result[i] = f with { Translation = old[best].Translation, ManualLines = old[best].ManualLines };
            kept++;
        }
        return result;
    }

    /// <summary>옮긴 손글과 겹친다고 보는 하한 (작은 상자 대비)</summary>
    internal const double CarryAddedOverlap = 0.5;

    /// <summary>다시 번역한 블록 뒤에 전의 손으로 넣은 글을 붙임 (사용자 결정)</summary>
    /// <remarks>새로 잡힌 글이 손글과 겹치면 새 글을 숨김 (글이 둘 그려지지 않게)</remarks>
    /// <param name="fresh">다시 번역한 블록들</param>
    /// <param name="old">전 식자 정보의 블록들</param>
    /// <param name="carried">옮긴 손글 수</param>
    /// <returns>fresh 뒤에 손글을 붙인 블록들</returns>
    public static List<TextBlockInfo> CarryAdded(IReadOnlyList<TextBlockInfo> fresh, IReadOnlyList<TextBlockInfo> old, out int carried)
    {
        var result = fresh.ToList();
        var added = old.Where(o => o.Added).ToList();
        carried = added.Count;
        if (carried == 0) return result;
        // 전에도 보이던 자동 글 (숨겨 둔 것은 뺌)
        var before = old.Where(o => !o.Added && !o.Hidden).ToList();
        for (int i = 0; i < result.Count; i++)
        {
            var f = result[i];
            if (f.Added || f.Hidden) continue;
            if (before.Any(o => Overlap(f, o) >= CarryAddedOverlap)) continue;   // 전에도 그 자리에 있던 글
            // 새 글이 보이는 손글과 겹치면 숨김
            if (added.Any(a => !a.Hidden && Overlap(f, a) >= CarryAddedOverlap)) result[i] = f with { Hidden = true };
        }
        result.AddRange(added);
        return result;
    }

    /// <summary>두 상자가 겹친 넓이 ÷ 둘 중 작은 상자</summary>
    private static double Overlap(TextBlockInfo a, TextBlockInfo b)
    {
        double w = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1), h = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        if (w <= 0 || h <= 0) return 0;
        double small = Math.Min((double)(a.X2 - a.X1) * (a.Y2 - a.Y1), (double)(b.X2 - b.X1) * (b.Y2 - b.Y1));
        return small <= 0 ? 0 : w * h / small;
    }

    /// <summary>원문으로 되돌려 둔 글의 번역을 다시 보임 (되살린 원문을 얹을 수 없게 된 쪽)</summary>
    /// <param name="shown">다시 보인 수</param>
    /// <returns>고친 블록들, 그런 글이 없으면 받은 그대로</returns>
    public static IReadOnlyList<TextBlockInfo> DropKeptSource(IReadOnlyList<TextBlockInfo> blocks, out int shown)
    {
        shown = blocks.Count(b => b.KeptSource);
        return shown == 0 ? blocks : [.. blocks.Select(b => b.KeptSource ? b with { Hidden = false, KeptSource = false } : b)];
    }

    /// <summary>다시 번역한 블록 가운데 전에 원문으로 되돌린 자리의 것을 숨김</summary>
    /// <remarks>되살린 원문은 손질 레이어에 남아 있어, 그 자리에 번역을 또 그리면 겹쳐 보임. 글은 달리 읽힐 수 있어 자리로 가림</remarks>
    /// <param name="fresh">다시 번역한 블록들</param>
    /// <param name="old">전 식자 정보의 블록들</param>
    /// <param name="kept">숨긴 수</param>
    /// <returns>원문으로 둘 것을 숨긴 블록들</returns>
    public static List<TextBlockInfo> CarryKeptSource(IReadOnlyList<TextBlockInfo> fresh, IReadOnlyList<TextBlockInfo> old, out int kept)
    {
        var spots = old.Where(o => o.KeptSource).ToList();
        var result = fresh.Select(f => !f.Added && spots.Any(o => Overlap(f, o) >= CarryAddedOverlap) ? f with { Hidden = true, KeptSource = true } : f).ToList();
        kept = result.Count(b => b.KeptSource);
        return result;
    }
}

/// <summary>번역을 확인할 까닭의 표시값 (<see cref="TextBlockInfo.Review"/>). 실패를 흔적 없이 '완료'로 두지 않으려는 것 (사용자 결정)</summary>
/// <remarks>검증에 걸린 줄을 다시 묻고 다른 번역기로 메우는 건 그대로 두고 표시만 남김. 화면 글이 아니라 표시값이라 창과 검수 표가 제 말로 옮김</remarks>
public static class ReviewMark
{
    /// <summary>검증에 걸린 줄을 다른 번역기(Google)의 답으로 메움</summary>
    public const string Filled = "Filled";
    /// <summary>끝까지 검증에 걸렸거나 답이 없음 (걸린 답이나 원문이 그대로 식자됨)</summary>
    public const string Failed = "Failed";
    /// <summary>화 전체 검수(<see cref="Pipeline.ChapterReview"/>)가 고친 줄. 전 글은 <see cref="TextBlockInfo.Prior"/>. 실패가 아니라 장의 경고에 안 셈</summary>
    public const string Revised = "Revised";
}

/// <summary>한 쪽의 번역 결과 (글자 지운 그림 경로 + 블록들)</summary>
/// <param name="RegenMaskPath">SDXL로 다시 그릴 자리의 마스크 (쪽 크기 PNG, 255 = 대상). 설정(TextRegen)이 꺼져 있거나 대상이 없으면 null</param>
/// <param name="RegenBlocks">그 마스크에 든 블록 수 (진행 줄에 보임)</param>
/// <param name="Width">읽은 그림의 폭 (px, 블록 좌표의 기준). 러너가 식자 때 원본을 다시 디코드하지 않게 넘김. 0 = 모름</param>
/// <param name="Height">읽은 그림의 높이 (px)</param>
/// <param name="Unmatched">글만 다시 지울 때 넘긴 식자 블록 중 원문을 못 찾은 수 (원문이 안 지워졌을 수 있어 러너가 장의 경고로 남김). 번역한 부름은 0</param>
/// <param name="Texts">제목·그림 속 글 후보. 부른 쪽이 비켜 둘 제목을 고르는 함수를 넘겼을 때만 (글만 다시 지우는 부름은 null)</param>
public record PageTranslation(string InpaintedPath, IReadOnlyList<TextBlockInfo> Blocks, string? RegenMaskPath = null, int RegenBlocks = 0, int Width = 0, int Height = 0, int Unmatched = 0, PageTexts? Texts = null);

/// <summary>번역도 지우기도 안 한 글 하나 (그림 속 글 후보)</summary>
/// <param name="Box">상자 (쪽 픽셀)</param>
/// <param name="Text">읽은 글</param>
/// <param name="Reason">남은 까닭 (<see cref="Drop"/>·<see cref="TitleKept"/>·<see cref="NotSource"/>)</param>
public sealed record ArtBlock(Rect Box, string Text, string Reason)
{
    /// <summary>풍선 밖 효과음 꼴로 빠짐</summary>
    public const string Drop = "drop";
    /// <summary>제목 로고 규칙(KeepAsDrawn)이 그대로 둠</summary>
    public const string TitleKept = "title-kept";
    /// <summary>원문 언어 글이 아니라 빠짐</summary>
    public const string NotSource = "not-source";
}

/// <summary>한 쪽의 제목·그림 속 글 후보 (부른 쪽이 비켜 둘 제목을 고를 때만 돌려줌)</summary>
/// <param name="Titles">찾은 제목 묶음</param>
/// <param name="Kept">원문 그대로 둔 묶음 번호 (고른 것 중 쪽에 있는 것)</param>
/// <param name="Art">그림 속 글 후보 (어느 묶음에도 안 든 것)</param>
public sealed record PageTexts(PageTitles Titles, IReadOnlyList<int> Kept, IReadOnlyList<ArtBlock> Art);

/// <summary>글 블록의 역할: 대사 | 풍선 밖 효과음 (지우고 번역으로 덮음) | 뺌 (풍선 밖 효과음을 그대로 둠)</summary>
public enum BlockRole { Dialogue, Sfx, Drop }

/// <summary>번역기 블록 고리가 읽은 블록에 정한 갈래 (<see cref="EmbeddedTranslator.ClassifyBlock"/>, 풍선·효과음 판정에서 빠지면 Drop)</summary>
internal enum BlockFate
{
    /// <summary>앞 갈래에 안 걸림 — 풍선·효과음 판정을 거쳐 번역·지우기로 감</summary>
    Translate,
    /// <summary>정해 준 자리 밖 (번역본에서 이미 가져온 글 등)</summary>
    Elsewhere,
    /// <summary>보낼 제목 묶음의 구성원이거나 끝난 제목 자리 아래의 풍선 밖 글·묶음 구성원 (제목 걸음이 맡음)</summary>
    Title,
    /// <summary>통째로 비켜 둔 제목 쪽의 글 (보낼 제목 말고 전부) — 그림 속 글 후보</summary>
    TitlePage,
    /// <summary>그대로 둘 글 (제목 로고 조각·지어낸 글) — 그림 속 글 후보</summary>
    AsDrawn,
    /// <summary>효과음 자리와 겹침 (Carrot 방식)</summary>
    SfxArea,
    /// <summary>풍선 밖 효과음 꼴로 빠짐 — 그림 속 글 후보</summary>
    Drop,
}

/// <summary>블록을 지운 방식 (<see cref="EmbeddedTranslator.EraseBlock"/>): 단색으로 칠함 | 둘레의 무늬로 메울 자리에 넣음 (TextureFill) | LaMa 마스크에 넣음</summary>
internal enum EraseKind { Solid, Texture, Lama }

/// <summary>내장 번역 파이프라인: 감지(CTD) → 풍선 나누기·합치기·효과음 가르기 → 글자 읽기 → 번역 → 글자 지우기. 전부 프로세스 안(ONNX Runtime + OpenCV)에서 돎</summary>
/// <remarks>글자 읽기 엔진은 설정 OcrEngine. 글자 지우기는 단색 풍선이면 획만 칠하고, 무늬 바탕이면 둘레 무늬로 메우고, 나머지는 LaMa
/// TextRegen을 켜면 이 클래스는 대상 마스크만 남기고 러너가 뒤에 SDXL로 다시 그림</remarks>
public class EmbeddedTranslator(AppSettings settings, OnnxEnv env)
{
    private readonly TextDetector _detector = new(env);
    // 원문 언어: 만들 때 정함 (원본 언어를 못 가린 '자동'은 일본어로 읽음 — 번역기·글 판정에 '자동'이 안 넘어가게)
    private readonly string _source = settings.TranslateSourceInUse;
    // 쓰는 엔진 하나만 씀 (모델이 없어도 다른 엔진으로 안 넘어감)
    private readonly ITextRecognizer _ocr = settings.OcrEngineInUse switch
    {
        "PpOcr" => new PpOcr(env), "Hayai" => new HayaiOcr(env), _ => new NarOcr(env),
    };
    private readonly LamaInpainter _lama = new(env, unfusedOnGpu: true);   // 글자 지우기용 LaMa (GPU는 그래프 융합을 끔, 융합하면 GPU가 멈춤)

    /// <summary>감지기·글자 읽기·LaMa 모델이 다 있는지</summary>
    public bool IsReady => _detector.IsReady && _ocr.IsReady && _lama.IsReady;

    /// <summary>한 쪽의 읽기 단계 결과 (감지 → 풍선 나누기·기둥 합치기·효과음 떼기 → 글자 읽기)</summary>
    /// <remarks>번역·지우기와 갈라 둔 것은 다음 쪽을 미리 읽어 두려고 (<see cref="Prefetched{T}"/>). 쪽 그림과 마스크(Mat)는 다 쓴 쪽이 해제함</remarks>
    private sealed class PageReading(Mat img, Mat textMask) : IDisposable
    {
        public Mat Img => img;
        public Mat TextMask => textMask;
        /// <summary>감지기가 낸 상자 그대로 (나누고 합치기 전). 지울 블록의 '제 글' 상자를 가릴 때 씀 (OwnBoxes)</summary>
        public IReadOnlyList<DetectedBlock> Detected = [];
        /// <summary>나누고 합친 블록 전부 (못 읽은 것·갈라낸 손글씨 획 포함)</summary>
        public List<DetectedBlock> DetBlocks = [];
        /// <summary>읽힌 블록과 그 글</summary>
        public List<(DetectedBlock Box, string Text)> Blocks = [];
        /// <summary>원문 언어 글이 아니라 뺀 블록과 그 글 (빈 글은 없음). 제목 묶음·그림 속 글 후보만 봄</summary>
        public List<(DetectedBlock Box, string Text)> Rejected = [];
        /// <summary>단계별로 걸린 시간 (NEKO_TIMING, 미리 읽었으면 그때 잰 값)</summary>
        public readonly List<string> Laps = [];
        /// <summary>쪽 그림과 글자 마스크를 해제</summary>
        public void Dispose() { textMask.Dispose(); img.Dispose(); }
    }

    /// <summary>다음 쪽의 읽기 단계를 미리 돌려 두는 자리 (한 쪽만 앞섬)</summary>
    private readonly Prefetched<PageReading> _ahead = new();

    /// <summary>미리 읽어 둔 다음 쪽을 버림. 작업이 끝나거나 멈출 때 부름</summary>
    /// <remarks>읽는 중이면 끝나기를 기다림 (모델을 내리기 전에 읽기가 끝나 있어야 해서)</remarks>
    public Task DropPrefetchedAsync() => _ahead.DropAsync();

    /// <summary>쪽 그림을 읽어 글 블록을 찾고 글자까지 읽음 (번역 설정은 원문 언어만 봄). 실패하면 든 Mat을 해제하고 던짐</summary>
    /// <param name="status">진행 줄 (미리 읽을 땐 null)</param>
    /// <param name="ahead">앞 쪽을 번역하는 동안 미리 읽는 것이면 true (시간 기록에 표시만 남김)</param>
    /// <returns>읽기 결과 (받은 쪽이 해제)</returns>
    private async Task<PageReading> ReadPageAsync(string imagePath, IProgress<string>? status, CancellationToken ct, bool ahead = false)
    {
        var img = ImgIo.Read(imagePath, ImreadModes.Color);
        try
        {
            if (img.Empty())
                throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(imagePath)}"));

            // NEKO_TIMING=<파일>이면 단계별로 걸린 시간을 적음 (느린 곳 확인용)
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var laps = new List<string>();
            if (ahead) laps.Add("미리 읽음");   // loc:none
            void Lap(string name) { laps.Add($"{name}={clock.ElapsedMilliseconds}ms"); clock.Restart(); }

            status?.Report(Loc.T("말풍선 찾는 중이다냥"));
            var det = await Task.Run(() => _detector.Detect(img), ct);
            Lap("감지");   // loc:none
            var textMask = det.TextMask;
            try
            {
                // 맞닿은 풍선 묶음이 한 블록으로 잡히면 풍선별로 나눔 (안 나누면 여러 풍선 대사가 한꺼번에 번역됨)
                // 블록마다 따로 재는 일이라 나란히 돌림 (결과와 차례는 그대로)
                var detBlocks = await Task.Run(() => det.Blocks.AsParallel().AsOrdered().WithCancellation(ct)
                    .SelectMany(b => BubbleSplitter.Split(img, textMask, b, det.Blocks)).ToList(), ct);
                if (detBlocks.Count > det.Blocks.Count) // 읽기 순서 복원 (위→아래, 오른→왼)
                    detBlocks.Sort((a, b2) => a.Y1 != b2.Y1 ? a.Y1.CompareTo(b2.Y1) : b2.X1.CompareTo(a.X1));
                Lap("풍선 나누기");   // loc:none
                // 반대로 한 풍선의 글 기둥이 따로 잡힌 것은 다시 하나로 (따로 두면 반 토막 번역이 좁은 띠에 들어가 옆 기둥 번역과 겹침)
                detBlocks = await Task.Run(() => BubbleSplitter.MergeSiblings(img, textMask, detBlocks), ct);
                Lap("기둥 합치기");   // loc:none
                // 대사에 붙은 손글씨 효과음 획은 따로 뗌, 안 떼면 대사를 지울 때 같이 지워짐 (사용자 결정)
                detBlocks = await Task.Run(() => BubbleSplitter.SplitOffGiants(img, textMask, detBlocks), ct);
                Lap("효과음 떼기");   // loc:none

                // ── OCR ──
                // 한 쪽의 블록을 한 묶음으로 읽음 (따로 읽으면 디코더 실행이 블록 수만큼 곱해짐)
                var blocks = new List<(DetectedBlock Box, string Text)>();
                var rejected = new List<(DetectedBlock Box, string Text)>();
                var readable = new List<DetectedBlock>();
                var crops = new List<Mat>();
                try
                {
                    foreach (var b in detBlocks)
                    {
                        var pad = BubbleSolver.Enlarge(new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1), 1.1, img.Width, img.Height);
                        var crop = new Mat(img, pad);
                        // 거의 단색(검은 페이지 노이즈·흰 여백)인 블록은 글자가 있을 수 없으니 OCR·번역을 건너뜀
                        if (IsFlatCrop(crop)) { crop.Dispose(); continue; }
                        readable.Add(b);
                        crops.Add(crop);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (crops.Count > 0)
                    {
                        status?.Report(Loc.F($"글자 읽는 중이다냥 ({crops.Count}개 말풍선)"));
                        var texts = await Task.Run(() => ReadTexts(_ocr, crops, _source), ct);
                        (blocks, rejected) = SplitRead(readable, texts, _source);
                    }
                }
                finally
                {
                    foreach (var crop in crops) crop.Dispose();
                }
                Lap($"글자 읽기({detBlocks.Count}블록)");   // loc:none

                var page = new PageReading(img, textMask) { Detected = det.Blocks, DetBlocks = detBlocks, Blocks = blocks, Rejected = rejected };
                page.Laps.AddRange(laps);
                return page;
            }
            catch { textMask.Dispose(); throw; }
        }
        catch { img.Dispose(); throw; }
    }

    /// <summary>읽은 글을 번역할 블록과 원문 언어가 아니라 뺀 블록으로 나눔 (빈 글은 버림, 차례는 그대로)</summary>
    /// <param name="readable">읽은 블록 (글과 같은 차례)</param>
    /// <param name="texts">읽은 글</param>
    /// <param name="source">원문 언어</param>
    /// <returns>번역할 블록, 원문 언어 글자가 하나도 없는 블록 (기호·숫자·알파벳 잡음 — 제목 묶음·그림 속 글 후보로만 남김)</returns>
    internal static (List<(DetectedBlock Box, string Text)> Blocks, List<(DetectedBlock Box, string Text)> Rejected) SplitRead(IReadOnlyList<DetectedBlock> readable,
        IReadOnlyList<string> texts, string source)
    {
        var blocks = new List<(DetectedBlock Box, string Text)>();
        var rejected = new List<(DetectedBlock Box, string Text)>();
        for (int i = 0; i < texts.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(texts[i])) continue;
            if (!LooksLikeSource(texts[i], source)) { rejected.Add((readable[i], texts[i])); continue; }
            blocks.Add((readable[i], texts[i]));
        }
        return (blocks, rejected);
    }

    /// <summary>블록이 정해 준 자리 가운데 하나와 겹치는지 (겹친 넓이가 둘 중 작은 쪽의 절반 이상)</summary>
    internal static bool InAny(Rect block, IReadOnlyList<Rect> places)
    {
        foreach (var p in places)
        {
            var both = block & p;
            if (both.Width <= 0 || both.Height <= 0) continue;
            long shared = (long)both.Width * both.Height;
            long smaller = Math.Min((long)block.Width * block.Height, (long)p.Width * p.Height);
            if (shared * 2 >= smaller) return true;
        }
        return false;
    }

    /// <summary>입력: 쪽 그림 / 반환: 그 쪽의 제목 묶음 (진단용 — 번역할 때와 같은 읽기 + 묶음 찾기만, 번역·지우기 안 함)</summary>
    internal async Task<PageTitles> ScanTitlesAsync(string imagePath, CancellationToken ct)
    {
        if (!_detector.IsReady || !_ocr.IsReady)
            throw new FileNotFoundException(Loc.T("내장 엔진 모델이 없다냥. 설정 → 구성요소에서 설치해 줘냥."));
        using var page = await _ahead.TakeOrReadAsync(Path.GetFullPath(imagePath), () => ReadPageAsync(imagePath, null, ct));
        var img = page.Img;
        var textMask = page.TextMask;
        return await Task.Run(() => FindTitles(page, page.Blocks,
            d => BubbleSolver.IsInBubble(img, textMask, new Rect(d.X1, d.Y1, d.X2 - d.X1, d.Y2 - d.Y1))), ct);
    }

    /// <summary>쪽을 읽어 블록마다 읽은 글만 돌려줌 (번역·지우기 안 함 — 원본 언어 가리기가 씀)</summary>
    /// <returns>읽힌 글 전부 (원문 언어가 아니라 뺀 블록의 글도, 빈 글은 없음)</returns>
    internal async Task<IReadOnlyList<string>> ReadTextsAsync(string imagePath, CancellationToken ct)
    {
        using var page = await ReadPageAsync(imagePath, null, ct);
        return [.. page.Blocks.Select(b => b.Text), .. page.Rejected.Select(b => b.Text)];
    }

    /// <summary>쪽의 제목 묶음을 찾음 — 묶음 둘레의 상자 없는 글자 덩어리(글자 감지가 마스크에만 잡은 제목 글자)도 붙임</summary>
    /// <param name="page">읽은 쪽</param>
    /// <param name="read">읽은 블록</param>
    /// <param name="inBubble">블록 자리가 풍선 안인지</param>
    private static PageTitles FindTitles(PageReading page, IReadOnlyList<(DetectedBlock Box, string Text)> read, Func<DetectedBlock, bool> inBubble) =>
        TitleGroups.Find(read, page.Rejected, page.Img.Width, page.Img.Height, inBubble, () =>
        {
            // 덩어리를 못 찾아도 번역은 계속함 (덩어리 없이 전처럼)
            try { return TitleInk.Blobs(page.TextMask, [.. page.DetBlocks.Select(b => new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1))]); }
            catch (OpenCVException) { return []; }
        });

    /// <summary>한 쪽을 처리함. 글자 지운 그림을 workDir에 저장하고 블록·번역을 돌려줌</summary>
    /// <param name="workDir">작업 폴더 (글자 지운 그림·다시 그릴 자리 마스크를 저장)</param>
    /// <param name="stem">작업 폴더에 남길 중간 파일 이름 (확장자 없이). 비우면 원고 이름, 러너는 결과물 이름을 넘겨 01.jpg·01.png가 안 덮이게 함</param>
    /// <param name="nextImagePath">다음에 번역할 쪽 (있으면). 이 쪽의 지우기가 끝나면 그 쪽의 읽기 단계를 미리 돌려 둠</param>
    /// <param name="previous">이 원고를 전에 돌린 결과의 블록 (있으면). 사용자가 고친 글은 새 번역으로 덮지 않음 (<see cref="TextBlockInfo.CarryEdits"/>)</param>
    /// <param name="eraseFor">글만 다시 지울 때 넘기는 식자 블록 (이때는 번역기를 안 부르고 돌려주는 블록은 빔). 지울 블록은 이것이 정함 (<see cref="LetteredAs"/>)</param>
    /// <param name="order">이 쪽의 차례 (0부터). 번역이 쪽 차례대로 돌지 않아 앞 쪽 문맥을 차례가 앞인 쪽에서 고르려고 받음</param>
    /// <param name="sfxRegions">효과음 자리 (쪽을 0~1000으로 잰 값, Carrot 방식) — 겹친 블록은 원문 그대로 둠. null이면 거르지 않음</param>
    /// <param name="only">번역할 자리 (쪽 좌표). 있으면 이 자리와 겹치는 블록만 다루고 나머지 글은 그대로 둠 (번역본에서 못 가져온 글만 번역할 때). null이면 전부</param>
    /// <param name="titleKeep">찾은 제목 묶음을 받아 원문 그대로 둘 것을 고르는 함수 (러너). 있으면 묶음을 찾고, 고른 묶음과 끝난 제목 자리의 풍선 밖 글·묶음 구성원은 번역도 지우기도 안 하고, 후보를 돌려줌 (<see cref="PageTranslation.Texts"/>). null이면 찾지도 않음. 글만 다시 지울 때는 안 씀</param>
    /// <param name="scanPath">검열을 지우기 전의 원고 (검열을 지운 쪽만). 쪽 그림을 보고 번역하는 번역기에는 이 쪽 그림 대신 이것을 보냄 (<see cref="ScanOf"/>)</param>
    /// <returns>글자 지운 그림 경로·블록·다시 그릴 자리 마스크 (<see cref="PageTranslation"/>)</returns>
    public async Task<PageTranslation> TranslatePageAsync(
        string imagePath, string workDir, IProgress<string>? status, CancellationToken ct, string? stem = null,
        string? nextImagePath = null, IReadOnlyList<TextBlockInfo>? previous = null, IReadOnlyList<TextBlockInfo>? eraseFor = null, int? order = null, IReadOnlyList<Rect2d>? sfxRegions = null,
        IReadOnlyList<Rect>? only = null, Func<PageTitles, TitleKeep>? titleKeep = null, string? scanPath = null)
    {
        bool eraseOnly = eraseFor != null;
        int at = order ?? _calls;   // 이 쪽의 차례 (안 주면 부른 순서)
        _calls++;
        if (!IsReady)
            throw new FileNotFoundException(Loc.T("내장 엔진 모델이 없다냥. 설정 → 구성요소에서 설치해 줘냥."));

        // 미리 읽어 둔 것이 있으면 쓰고, 없으면 지금 읽음
        using var page = await _ahead.TakeOrReadAsync(Path.GetFullPath(imagePath), () => ReadPageAsync(imagePath, status, ct));
        var img = page.Img;
        var textMask = page.TextMask;
        var detBlocks = page.DetBlocks;
        var blocks = page.Blocks;
        // 늦은 단계: 남는 목소리 꼴 글·놓친 글만 본 단계 뒤에 따로 다룸
        // 정해 준 자리만 다루는 부름은 늦은 단계를 안 돎 (그 밖의 글은 건드리지 않음)
        bool lateOn = only == null && LateBlocks.On(settings, TranslatorOverride != null || TranslatorFactory.IsLlm(settings));
        var lateVoice = new List<(DetectedBlock Box, string Text)>();   // 풍선 밖 효과음으로 빠진 목소리 꼴 블록
        var lateAgain = new List<Rect>();                               // 다시 지울 때 첫 감지에 있는 늦은 블록
        var lateSeek = new List<TextBlockInfo>();                       // 다시 지울 때 다시 감지해야 찾는 늦은 블록
        using var late = new LateWork();

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var laps = new List<string>(page.Laps);
        void Lap(string name) { laps.Add($"{name}={clock.ElapsedMilliseconds}ms"); clock.Restart(); }

        // ── 풍선 밖 효과음 가르기 (TranslateBubbleOnly, SfxMode, CarrotMangaTranslator 참고) ──
        // 풍선 밖이고(BubbleSolver.IsInBubble) 글이 효과음 꼴(LooksLikeSfx)인 블록은 대사가 아님 (Decide, 사용자 결정)
        // Keep이면 번역·지우기·식자 다 안 함 (번역기가 폭주하기 쉽고 식자해도 그림만 가림)
        // Replace면 짧게 옮겨 원문을 지우고 굵게 덮음 (TextBlockInfo.Sfx)
        // 풍선 판정만으론 대사가 빠져서 두 조건을 같이 검 (테두리가 안 닫힌 풍선이 많음)
        var roles = new List<BlockRole>(blocks.Count);
        int outsideBubble = 0, sfxCount = 0, titleKept = 0;
        int sfxKept = 0;   // 효과음 자리와 겹쳐 원문으로 둔 블록 (Carrot 방식)
        PageTexts? texts = null;   // 부른 쪽에 돌려줄 제목·그림 속 글 후보 (titleKeep이 있을 때만)
        PageTitles? titles = null;   // 찾은 제목 묶음 (고르는 함수가 있을 때만)
        var keep = TitleKeep.None;   // 원문 그대로 둘 제목 (늦은 단계에도 알림)
        // 그대로 둘 블록의 자리 (획이 옆 블록의 지우기 창에 걸려 지워지지 않게 마스크에서 뺌, ProtectStrokes)
        // 읽히지 않아 여기까지 못 온 갈라낸 손글씨 획도 그대로 둠
        var keptAsIs = detBlocks.Where(d => d.HandLettered && !blocks.Any(k => ReferenceEquals(k.Box, d)))
            .Select(d => new Rect(d.X1, d.Y1, d.X2 - d.X1, d.Y2 - d.Y1)).ToList();
        int unmatched = 0;
        var promoted = new HashSet<int>();   // 흰 바탕이라 번역기에 맡긴 효과음 꼴 블록
        if (eraseOnly)
        {
            // 글만 다시 지우기: 지울 블록은 그 장의 식자 정보가 정함 (처음 식자한 블록 = 지운 블록, 손으로 넣은 블록은 원문이 없음)
            // 지금 설정·이번 읽기로 다시 고르면 번역이 원문 위에 식자되거나 식자 안 한 글이 지워질 수 있음
            // 그대로 둘 자리(keptAsIs)는 처음과 같은 뜻: 식자 정보에 없는 글 중 읽힌 것과 갈라낸 손글씨 획
            var was = eraseFor!.Where(l => !l.Added).ToList();
            var found = new bool[was.Count];
            var kept = new List<(DetectedBlock Box, string Text)>();
            keptAsIs.Clear();
            foreach (var d in detBlocks)
            {
                var rect = new Rect(d.X1, d.Y1, d.X2 - d.X1, d.Y2 - d.Y1);
                string text = blocks.FirstOrDefault(k => ReferenceEquals(k.Box, d)).Text ?? "";
                int hit = LetteredAsFirstLook(rect, text, was);
                if (hit < 0)
                {
                    // 다시 찾았던 글을 첫 감지가 잡았으면 본 단계 뒤에 지움
                    int again = LateBlocks.CoveredFound(rect, was);
                    if (again >= 0) { found[again] = true; keptAsIs.Add(rect); lateAgain.Add(rect); continue; }
                    if (text.Length > 0 || d.HandLettered) keptAsIs.Add(rect);
                    continue;
                }
                found[hit] = true;
                // 늦게 지운 블록은 같은 차례로 본 단계 뒤에 지움
                if (was[hit].Late >= LateBlocks.Voice) { keptAsIs.Add(rect); lateAgain.Add(rect); continue; }
                kept.Add((d, text));
                roles.Add(BlockRole.Dialogue);
            }
            blocks = kept;
            // 첫 감지에 없는 늦은 블록은 본 단계 뒤에 다시 감지해 찾음
            for (int k = 0; k < was.Count; k++)
                if (!found[k] && was[k].Late >= LateBlocks.Voice) { lateSeek.Add(was[k]); found[k] = true; }
            unmatched = Enumerable.Range(0, was.Count).Count(i => !found[i] && !was[i].Hidden);
        }
        else
        {
            var kept = new List<(DetectedBlock Box, string Text)>();
            // 효과음을 표시하는 번역기면 흰 바탕 위 효과음 꼴 글은 번역기에 맡김
            bool asksSfx = MarksSfx(settings, TranslatorOverride != null || TranslatorFactory.IsLlm(settings));
            // 제목 로고 조각·지어낸 글은 번역도 지우기도 안 함
            var read = blocks;
            // 풍선 판정은 블록 자리마다 한 번 (제목 로고 규칙과 제목 묶음 찾기가 같이 씀)
            var bubbleAt = new Dictionary<Rect, bool>();
            bool InBubbleOnce(Rect r) => bubbleAt.TryGetValue(r, out bool inside) ? inside : bubbleAt[r] = BubbleSolver.IsInBubble(img, textMask, r);
            // 무늬를 글로 읽은 블록은 일본어가 아닌 원고에서만 가림 (일본어 원고는 전과 같게)
            bool patterns = !LangCode.IsJapanese(_source);
            var asDrawn = await Task.Run(() => KeepAsDrawn(read, img.Width, img.Height, settings.TranslateBubbleOnly,
                k => InBubbleOnce(new Rect(read[k].Box.X1, read[k].Box.Y1, read[k].Box.X2 - read[k].Box.X1, read[k].Box.Y2 - read[k].Box.Y1)), patterns), ct);
            var sfxPx = sfxRegions == null ? null : SfxRegionsPx(sfxRegions, img.Width, img.Height);
            // 부른 쪽이 고른 제목 묶음과 끝난 제목 자리의 풍선 밖 글·묶음 구성원은 원문 그대로 둠 (제목 걸음이 맡음). 고르는 함수가 없으면 찾지도 않음
            if (titleKeep != null)
            {
                titles = await Task.Run(() => FindTitles(page, read, d => InBubbleOnce(new Rect(d.X1, d.Y1, d.X2 - d.X1, d.Y2 - d.Y1))), ct);
                keep = titleKeep(titles);
                // 통째로 비켜 둔 제목 쪽은 늦은 단계도 안 돎
                if (keep.WholePage) lateOn = false;
            }
            // 블록마다 정한 갈래: 정해 준 자리 밖·보낼 제목·끝난 제목 자리의 풍선 밖 글·묶음 구성원·그대로 둘 글·효과음 자리의 글은 원문 그대로 (번역·지우기 안 함)
            // 끝난 제목 자리 아래의 묶음 밖 블록은 풍선 판정(그림 분석)이 끼어 한 번에 따로 돌림
            var fates = await Task.Run(() => ClassifyBlocks(read, only, titles, keep, asDrawn, sfxPx, InBubbleOnce), ct);
            for (int k = 0; k < blocks.Count; k++)
            {
                if (fates[k] != BlockFate.Translate) continue;
                var (b, text) = blocks[k];
                var rect = new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1);
                // 효과음 꼴 = 글이 그렇게 생겼거나 갈라낸 손글씨 획 (OCR이 뭘로 읽었든)
                bool looks = settings.TranslateBubbleOnly && (LooksLikeSfx(text) || b.HandLettered);
                bool inBubble = !looks || await Task.Run(() => BubbleSolver.IsInBubble(img, textMask, rect), ct);   // 그림 분석은 효과음 꼴일 때만
                // 떼어 둔 큰 손글씨 효과음은 맡기지 않음
                bool asks = !inBubble && asksSfx && !b.HandLettered
                    && await Task.Run(() => AsksTranslator(text, rect, img.Width, img.Height, () => BubbleSolver.OnWhitePaper(img, textMask, rect)), ct);
                var role = Decide(looks, inBubble, settings, asks);
                if (role == BlockRole.Drop)
                {
                    fates[k] = BlockFate.Drop;
                    // 목소리 꼴이면 본 단계 뒤에 따로 번역함
                    if (lateOn && !b.HandLettered && LateBlocks.IsVoice(text, rect, img.Width, img.Height)) lateVoice.Add((b, text));
                    continue;
                }
                if (asks) promoted.Add(kept.Count);
                kept.Add((b, text));
                roles.Add(role);
                if (role == BlockRole.Sfx) sfxCount++;
            }
            blocks = kept;
            // 번역하지 않는 글은 옆 블록 지우기에 안 걸리게 자리만 남김 (고른 묶음·끝난 자리의 빠진 블록도)
            keptAsIs.AddRange(KeptPlaces(read, fates, titles, keep, page.Rejected));
            outsideBubble = fates.Count(f => f == BlockFate.Drop);
            titleKept = fates.Count(f => f == BlockFate.AsDrawn);
            sfxKept = fates.Count(f => f == BlockFate.SfxArea);
            // 부른 쪽에 돌려줄 제목·그림 속 글 후보
            if (titles != null) texts = TextsOf(titles, keep, read, fates, page.Rejected, patterns);
            // 거른 수를 진행 줄에 남김 (대사가 빠졌을 때 OCR 실패와 이 거르기를 가리려고)
            if (outsideBubble > 0) status?.Report(Loc.F($"풍선 밖 효과음 {outsideBubble}개는 번역하지 않는다냥"));
            if (sfxCount > 0) status?.Report(Loc.F($"효과음 {sfxCount}개는 지우고 번역으로 덮는다냥"));
            if (titleKept > 0) status?.Report(Loc.F($"제목 글씨처럼 큰 글자·잘못 읽힌 글 {titleKept}개는 번역하지 않고 그대로 둔다냥"));
            if (sfxKept > 0) status?.Report(Loc.F($"효과음 자리와 겹친 글 {sfxKept}개는 번역하지 않고 그대로 둔다냥"));
            // 보낼 제목은 이 쪽에 있는 고른 묶음 수로 셈 (끝난 제목 자리 아래라 둔 블록은 안 셈)
            int sending = texts?.Kept.Count ?? 0;
            if (sending > 0) status?.Report(Loc.F($"보낼 제목 {sending}개는 번역하지 않고 둔다냥"));
            if (keep.WholePage) status?.Report(Loc.T("제목 쪽이라 번역하지 않고 원문 그대로 둔다냥"));
        }
        Lap($"풍선 밖 글 거르기({outsideBubble}블록 제외, 효과음 {sfxCount}, 그대로 {titleKept})");   // loc:none

        // ── 번역 (배치) ──
        // 번역 요청은 띄워 두고 글자 지우기를 바로 시작함 (지우기는 번역문이 필요 없음)
        // 받는 건 지우기·메우기·LaMa가 끝난 뒤. 효과음이 섞인 쪽만 먼저 받음 (OverlapsTranslation). 번역이 실패하면 그 쪽이 실패함 (저장 전에 받음)
        IReadOnlyList<string> translations = Array.Empty<string>();
        string engine = TranslatorFactory.EngineLabel(settings);
        // 번역 요청을 기다리며 5초마다 경과 초를 진행 줄에 띄움 (느린 LLM은 쪽당 1~2분 걸려 멈춘 게 아님을 알림)
        async Task<IReadOnlyList<string>> WaitShowingSeconds(Task<IReadOnlyList<string>> request, DateTime started)
        {
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var ticker = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(5000, tick.Token);
                        var sec = (int)(DateTime.UtcNow - started).TotalSeconds;
                        status?.Report(Loc.F($"번역 중이다냥 ({blocks.Count}개 말풍선 · {engine} {sec}초)"));
                    }
                }
                catch (OperationCanceledException) { }
            });
            try { return await request; }
            finally { tick.Cancel(); await ticker; }
        }
        Task<IReadOnlyList<string>>? pending = null;
        var marks = new string[blocks.Count];   // 블록별 번역 확인 까닭 (ReviewMark), 요청이 끝난 뒤에 읽음
        var sfxTags = new bool[blocks.Count];   // 번역기가 소리 글씨로 표시한 줄 (요청 뒤에 읽음)
        bool marking = false;   // 번역기에 효과음 표시를 부탁했는지
        var requested = DateTime.UtcNow;
        var requestClock = System.Diagnostics.Stopwatch.StartNew();
        // 다음 쪽의 읽기 단계를 이 쪽의 지우기 앞에서 미리 띄움: 지우기(CPU)와 읽기(모델)가 겹쳐 돎. 실패는 그 쪽 차례에 그 쪽의 실패로 나옴
        // 전에는 지우기·LaMa 뒤에 띄웠음 (무늬 메우기와 코어를 다툰다고) — 빠른 번역기에서는 응답이 이미 와 있어 겹칠 틈이 없었음. NEKO_AHEAD_EARLY=0이면 옛 자리 (견줄 때)
        bool aheadEarly = nextImagePath != null && Environment.GetEnvironmentVariable("NEKO_AHEAD_EARLY") != "0";   // loc:none
        if (aheadEarly)
        {
            string early = nextImagePath!;
            _ahead.Start(Path.GetFullPath(early), () => ReadPageAsync(early, null, ct, ahead: true));
        }
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var stopRequest = new CancelOnExit(requestCts);   // 지우다 예외·취소로 나가면 떠 있는 요청도 거둠
        if (blocks.Count > 0 && !eraseOnly)
        {
            var translator = JobTranslator();
            // 대사를 ChatGPT로 번역하는 작업이 더 안 묻게 됐으면 (처음부터 안 묻는 작업도) 고른 번역기의 이름만 보임
            if (translator is ChatGptTranslator { Asking: false }) engine = TranslatorFactory.EngineLabel(settings, chatGpt: false);
            status?.Report(Loc.F($"번역 중이다냥 ({blocks.Count}개 말풍선 · {engine})"));
            // 번역기의 알림(서비스를 뺐다·ChatGPT가 못 준 쪽·그림을 못 읽는 모델)을 진행 줄에
            if (translator is ITranslationReport told) told.Notify = note => status?.Report(note);
            // 쪽 그림(옵션, 기본 끔)은 지우기 전 원고로 만들고, 그림을 못 쓰는 번역기(Google·DeepL)에는 안 만듦
            byte[]? pageImage = settings.TranslateSendImage && TranslatorFactory.IsLlm(translator) ? PageJpeg(img) : null;
            // 쪽 그림을 보고 번역하는 번역기에는 블록 상자를 주고, 아직 묻는 중이면 쪽 그림도 줌 (검열을 지운 쪽은 지우기 전 원고)
            (byte[]? Jpeg, int Width, int Height)? scan = null;
            if (translator is ChatGptTranslator seeing) scan = seeing.Asking && ScanOf(img, scanPath) is { } sent ? sent : (null, 0, 0);
            marking = MarksSfx(settings, TranslatorFactory.IsLlm(translator) || TranslatorOverride != null);
            var request = TranslateBlocksAsync(translator, blocks, roles, Glossary.Parse(settings.TranslateGlossary), ContextBefore(_spoken, at, ContextLines), new Size(img.Width, img.Height), pageImage, marks, sfxTags, requestCts.Token, scan);
            _ = request.ContinueWith(_ => requestClock.Stop(), TaskContinuationOptions.ExecuteSynchronously);
            if (OverlapsTranslation(roles))
            {
                pending = request;
                // 요청을 안 기다리고 나가면 예외를 받을 곳이 없음 → '관찰되지 않은 예외'를 막으려고 본 것으로 처리
                _ = request.ContinueWith(done => _ = done.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            }
            else translations = await WaitShowingSeconds(request, requested);
        }
        if (pending == null) Lap($"번역({blocks.Count}개·{engine})");   // loc:none

        // ── 글자 색 추출 + 글자 지우기 ──
        // 효과음 표시를 받을 수 있으면 되돌리려고 지우기 전 원본을 남김
        using var original = marking ? img.Clone() : null;
        status?.Report(Loc.T("글자 지우는 중이다냥"));
        var result = new List<TextBlockInfo>();
        var lettered = new List<(int Index, Rect Rect, string Color, bool Sfx)>();   // 지운 블록 (번역을 받은 뒤 식자 정보로 만듦)
        using var lamaMask = new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black);
        // 지울 블록 = 번역해 식자할 블록. 못 옮긴 효과음("")은 지우지도 덮지도 않고 원문 그대로 둠
        bool WillErase(int i) => !(roles[i] == BlockRole.Sfx && (i >= translations.Count || string.IsNullOrWhiteSpace(translations[i])));
        var erasedRects = new List<Rect>();
        for (int i = 0; i < blocks.Count; i++)
        {
            var r = new Rect(blocks[i].Box.X1, blocks[i].Box.Y1, blocks[i].Box.X2 - blocks[i].Box.X1, blocks[i].Box.Y2 - blocks[i].Box.Y1);
            if (WillErase(i)) erasedRects.Add(r); else keptAsIs.Add(r);
        }
        // 지울 블록마다 '제 글' 상자 (감지기 상자 둘 이상을 합친 블록은 감싼 상자 말고 그 상자들, 감싼 상자엔 빈 모서리가 생김)
        var detected = page.Detected.Select(d => new Rect(d.X1, d.Y1, d.X2 - d.X1, d.Y2 - d.Y1)).ToList();
        var erasedParts = erasedRects.Select(r => OwnBoxes(r, detected)).ToList();
        // 지울 글의 획 = 감지기 마스크 - (그대로 둘 블록·남의 획) + 놓친 획 (PrepareStrokes)
        // 단색 판정·흰 테·메우기·LaMa 마스크가 전부 이것을 봄. 글자 색은 원래 마스크(textMask)로 잼
        using var strokes = await Task.Run(() => PrepareStrokes(img, textMask, keptAsIs, erasedRects, erasedParts), ct);
        // 지울 마스크 = 지울 글의 획 + 그림·톤 위 글의 흰 테(フチ). 테가 마스크 밖에 남으면 허연 글자 모양 얼룩이 됨
        using var eraseMask = strokes.Clone();
        // 무늬 바탕(톤·줄무늬·속도선) 위 글자는 둘레 무늬로 메움 (TextureFill, LaMa는 회색으로 뭉갬). EraseTextureFill을 끄면 전부 LaMa
        using var textureMask = settings.EraseTextureFill ? new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black) : null;
        using var textureJobs = new OwnedMasks();   // 블록마다 창과 제 구멍
        // SDXL로 다시 그릴 자리 (TextRegen): 단색으로 못 칠한 블록 중 구멍 둘레에 그림·무늬가 있는 것만 모음 (BubbleSolver.RegenStats, 흰 풍선 안은 LaMa 그대로)
        // 무늬로 메운 블록도 같은 판정이라 포함 (켜면 메운 자리 위에 SDXL이 다시 그림). 꺼져 있으면 만들지도 쓰지도 않음
        // NEKO_TEXTREGEN_DBG=<파일>이면 블록별 수치만 적음 (문턱 맞출 때)
        using var regenMask = settings.TextRegen ? new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black) : null;
        string? regenDbg = Environment.GetEnvironmentVariable("NEKO_TEXTREGEN_DBG") is { Length: > 0 } rd ? rd : null;
        // 이 쪽에서 감지한 블록 전부의 자리 (번역 안 한 효과음·못 읽은 블록 포함). 다시 그릴 구멍에 남의 글자가 안 섞이게 EraseBlock이 봄
        var pageRects = detBlocks.Select(d => new Rect(d.X1, d.Y1, d.X2 - d.X1, d.Y2 - d.Y1)).ToList();
        bool needLama = false;
        int sfxSkipped = 0, regenBlocks = 0;
        // 원문 글자의 크기·획을 지우기 전 그림에서 잼 (대사만, 효과음은 안 씀). 못 재면 0 (식자가 쪽의 다른 블록 값을 따름)
        // 나란히 재도 빨라지지 않아 차례로 잼
        var glyphs = eraseOnly ? new GlyphStats[blocks.Count] : await Task.Run(() => Enumerable.Range(0, blocks.Count).Select(i => roles[i] == BlockRole.Sfx || !WillErase(i) ? default
            : SourceGlyph.Measure(img, textMask, new Rect(blocks[i].Box.X1, blocks[i].Box.Y1, blocks[i].Box.X2 - blocks[i].Box.X1, blocks[i].Box.Y2 - blocks[i].Box.Y1), blocks[i].Text)).ToArray(), ct);
        Lap("원문 글자 재기");   // loc:none

        for (int i = 0; i < blocks.Count; i++)
        {
            var (b, text) = blocks[i];
            var rect = new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1);
            bool sfx = roles[i] == BlockRole.Sfx;
            if (!WillErase(i)) { sfxSkipped++; continue; }

            string color = SampleTextColor(img, textMask, rect);
            var erased = await Task.Run(() => EraseBlock(img, strokes, eraseMask, rect, lamaMask, textureMask, regenMask, pageRects, textureJobs), ct);
            if (erased.Kind == EraseKind.Lama) needLama = true;
            if (erased.RegenWanted && regenMask != null) regenBlocks++;
            if (erased.Kind != EraseKind.Solid && regenDbg != null)
                try { File.AppendAllText(regenDbg, $"{Path.GetFileName(imagePath)}: [{b.X1},{b.Y1},{b.X2},{b.Y2}] white={erased.White:0.00} black={erased.Black:0.00} wanted={erased.RegenWanted} kind={erased.Kind}{Environment.NewLine}"); } catch { }   // loc:none

            lettered.Add((i, rect, color, sfx));
        }

        if (sfxSkipped > 0) status?.Report(Loc.F($"효과음 {sfxSkipped}개는 옮기지 못해 그대로 둔다냥"));
        Lap("글자 지우기(단색)");   // loc:none
        // 무늬 메우기는 LaMa보다 먼저 (아직 뭉개지지 않은 원래 무늬가 재료). 재료에서는 쪽의 글자 획 전부(그대로 둘 효과음 포함)를 뺌
        if (textureJobs.Count > 0)
        {
            using var avoid = new Mat();
            Cv2.BitwiseOr(textMask, eraseMask, avoid);
            status?.Report(Loc.F($"배경 무늬 메우는 중이다냥 ({textureJobs.Count}곳)"));
            string tag = stem ?? Path.GetFileNameWithoutExtension(imagePath);
            var fill = await Task.Run(() => FillTextures(img, textureJobs, avoid, lamaMask, ct, tag, regenMask), ct);
            if (fill.HandedOver) needLama = true;
            regenBlocks = Math.Max(0, regenBlocks - fill.KeptOutOfRegen);
            Lap($"배경 무늬 메우기({textureJobs.Count})");   // loc:none
        }
        if (needLama)
        {
            status?.Report(Loc.T("배경 복원 중이다냥 (LaMa)"));
            await Task.Run(() => _lama.Inpaint(img, lamaMask), ct);
            Lap("배경 복원(LaMa)");   // loc:none
        }

        // 늦은 단계: 더 번역할 글을 찾기만 함 (번역·지우기는 아래)
        // 실패하면 이 단계만 건너뜀
        static Rect RectOf(DetectedBlock b) => new(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1);
        var lateList = new List<(DetectedBlock Box, string Text, int Kind, Mat Mask, string Color, GlyphStats Glyph, double Paper)>();
        if (lateOn && !eraseOnly)
        {
            try
            {
                // 비켜 둔 제목 자리도 아는 자리로 넘김 (늦은 단계가 제목을 번역하지 않게)
                var (missed, mask2) = await FindMissedAsync(img, LateKnown(pageRects, detected, titles, keep), ct);
                late.Mask2 = mask2;
                // 획이 남의 블록 상자에 걸친 블록은 뺌 (글이 반쯤 남음)
                var seen = lateVoice.Select(v => (v.Box, v.Text, Kind: LateBlocks.Voice, Mask: textMask)).Concat(missed.Select(m => (m.Box, m.Text, Kind: LateBlocks.Found, Mask: mask2!)))
                    .Where(c => LateBlocks.Erasable(c.Mask, RectOf(c.Box), [.. detBlocks.Where(d => !ReferenceEquals(d, c.Box)).Select(RectOf)])).ToList();
                int cut = lateVoice.Count + missed.Count - seen.Count, thin = 0;
                var covers = new List<string>();   // 후보마다 덮인 몫 (기록용)
                if (seen.Count > 0)
                {
                    // 지울 획이 먹을 다 덮는 블록만 받음 (덜 덮이면 조각이 남음)
                    var mine = seen.Select(c => RectOf(c.Box)).ToList();
                    using var plan = await Task.Run(() => LateBlocks.LateStrokes(img, [.. seen.Select(c => (RectOf(c.Box), c.Mask))], [.. pageRects.Where(r => !mine.Contains(r))], textMask, eraseMask), ct);
                    foreach (var (b, text, kind, mask) in seen)
                    {
                        var (cover, inBox, paper) = LateBlocks.InkCovered(img, plan, mask, RectOf(b));
                        covers.Add($"{cover:0.00}·{inBox:0.00}");
                        if (!LateBlocks.Clean(cover, inBox, kind)) { thin++; continue; }
                        // 글자 색·크기는 지우기 전 그림에서 잼
                        lateList.Add((b, text, kind, mask, SampleTextColor(img, mask, RectOf(b)), SourceGlyph.Measure(img, mask, RectOf(b), text), paper));
                    }
                }
                Lap($"늦은 블록 찾기({lateList.Count}, 걸쳐서 뺌 {cut}, 덜 덮여 뺌 {thin}, 덮임 {string.Join('/', covers)})");   // loc:none
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                lateList.Clear();
                status?.Report(Loc.T("더 찾는 단계에 실패해 건너뛴다냥: ") + ex.Message);
            }
        }
        else if (eraseOnly && (lateAgain.Count > 0 || lateSeek.Count > 0))
        {
            // 글만 다시 지우기: 늦게 지운 블록을 같은 차례로 다시 지움
            // 실패해도 쪽은 계속함. 못 지운 블록은 원문 못 찾은 블록으로 셈
            int missing = 0;
            try
            {
                var jobs = lateAgain.Select(r => (Rect: r, Mask: textMask)).ToList();
                if (lateSeek.Count > 0)
                {
                    var again = await Task.Run(() => _detector.Detect(img), ct);
                    late.Mask2 = again.TextMask;
                    var bounds = new Rect(0, 0, img.Width, img.Height);
                    foreach (var l in lateSeek)
                    {
                        var r = new Rect(l.X1, l.Y1, l.X2 - l.X1, l.Y2 - l.Y1) & bounds;
                        bool there = false;
                        if (!l.ManualRect && r.Width > 0 && r.Height > 0)
                        {
                            using var roi = new Mat(again.TextMask, r);
                            there = Cv2.CountNonZero(roi) > 0;
                        }
                        if (there) jobs.Add((r, again.TextMask));
                        else if (!l.Hidden) missing++;   // 그림에서 못 찾음
                    }
                }
                // 남의 블록 상자에 걸쳐 다 못 지우는 블록도 셈
                var mine = jobs.Select(j => j.Rect).ToList();
                var others = pageRects.Where(r => !mine.Contains(r)).ToList();
                missing += jobs.Count(j => !LateBlocks.Erasable(j.Mask, j.Rect, others));
                if (jobs.Count > 0) await EraseLateAsync(img, jobs, pageRects, textMask, late.Mask2, eraseMask, null, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                missing = lateAgain.Count + lateSeek.Count(l => !l.Hidden);
                status?.Report(Loc.T("더 찾는 단계에 실패해 건너뛴다냥: ") + ex.Message);
            }
            unmatched += missing;
        }

        // 옛 자리 (NEKO_AHEAD_EARLY=0): 이 쪽의 지우기·LaMa가 끝난 뒤에 띄움
        if (nextImagePath != null && !aheadEarly)
        {
            string next = nextImagePath;
            _ahead.Start(Path.GetFullPath(next), () => ReadPageAsync(next, null, ct, ahead: true));
        }

        // 띄워 둔 번역을 받음 (지우는 동안 왔으면 바로, 아직이면 경과 초를 띄우며 기다림)
        if (pending != null)
        {
            if (!pending.IsCompleted) status?.Report(Loc.F($"번역 중이다냥 ({blocks.Count}개 말풍선 · {engine})"));
            translations = await WaitShowingSeconds(pending, requested);
            laps.Add($"번역({blocks.Count}개·{engine}, 지우기와 나란히)={requestClock.ElapsedMilliseconds}ms");   // loc:none
            Lap("번역 기다림");   // loc:none
        }
        // 효과음으로 표시된 풍선 밖 큰 글씨는 원문으로 되돌림
        // 풍선 판정은 지우기 전 원본으로 (지운 그림은 빈 자리가 풍선처럼 보임)
        var keptSfx = new HashSet<int>();
        var voiced = new HashSet<int>();   // 효과음으로 표시됐지만 목소리 꼴이라 번역할 블록
        if (original != null)
        {
            Mat before = original;
            foreach (var (i, rect, _, sfx) in lettered)
                if (!sfx && sfxTags[i] && KeepsMarkedSfx(blocks[i].Text, rect, img.Width, img.Height, promoted.Contains(i)) && !await Task.Run(() => BubbleSolver.IsInBubble(before, textMask, rect), ct))
                {
                    // 목소리 꼴이면 번역함. 번역이 비었거나 확인 표시가 붙으면 되돌림
                    bool voice = lateOn && !blocks[i].Box.HandLettered && LateBlocks.IsVoice(blocks[i].Text, rect, img.Width, img.Height)
                        && LateBlocks.Usable(i < translations.Count ? translations[i] : "", marks[i]);
                    if (voice)
                    {
                        // 지운 자리가 상했거나 재다 실패하면 되돌림
                        var others = pageRects.Where(r => r != rect).ToList();
                        try { voice = await Task.Run(() => LateBlocks.ErasedWell(before, img, textMask, rect, others), ct); }
                        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { voice = false; }
                    }
                    if (voice) voiced.Add(i); else keptSfx.Add(i);
                }
        }
        if (keptSfx.Count > 0)
        {
            RestoreDrawn(img, original!, [.. lettered.Where(l => keptSfx.Contains(l.Index)).Select(l => l.Rect)], [.. lettered.Where(l => !keptSfx.Contains(l.Index)).Select(l => l.Rect)], regenMask);
            status?.Report(Loc.F($"효과음 {keptSfx.Count}개는 원문 그대로 둔다냥"));
            Lap($"효과음 되돌리기({keptSfx.Count})");   // loc:none
        }
        foreach (var (i, rect, color, sfx) in eraseOnly ? [] : lettered)   // 글만 다시 지울 때는 블록을 안 지음 (식자 정보는 넘긴 쪽에 있음)
        {
            // 원문 그대로 둔 효과음은 식자 안 함
            if (keptSfx.Contains(i) || voiced.Contains(i)) continue;   // 목소리 꼴 블록은 아래에서 끝에 붙임
            var (b, text) = blocks[i];
            var tr = i < translations.Count ? translations[i] : "";
            string mark = marks[i] ?? "";
            if (string.IsNullOrWhiteSpace(tr)) { tr = text; mark = ReviewMark.Failed; }   // 답이 없으면 원문이 그대로 식자됨 → 확인할 줄
            tr = TameRunaway(PolishTranslation(tr, settings.TranslateTarget), text);
            result.Add(new TextBlockInfo(
                b.X1, b.Y1, b.X2, b.Y2, text, tr,
                EstimateFontSize(rect, tr.Length),
                // 세로 판정: 효과음은 높이가 폭의 1.5배 넘으면 (글자를 쌓음, Carrot 방식), 대사는 1.3배 (가로로 그려서 풍선 재기에만 씀)
                Vertical: rect.Height > rect.Width * (sfx ? 1.5 : 1.3),
                color, Sfx: sfx, Machine: tr, Review: mark,
                SrcEm: Math.Round(glyphs[i].Em, 1), SrcStroke: Math.Round(glyphs[i].Stroke, 3), SrcThick: Math.Round(glyphs[i].Thick, 3), SrcContrast: Math.Round(glyphs[i].Contrast, 2)));
        }
        // 늦은 블록을 번역하고 지워 식자 정보로 만듦
        var lateInfos = new List<TextBlockInfo>();
        if (lateOn && !eraseOnly && (voiced.Count > 0 || lateList.Count > 0))
        {
            var voicedRects = lettered.Where(l => voiced.Contains(l.Index)).Select(l => l.Rect).ToList();
            var letteredRects = lettered.Where(l => !keptSfx.Contains(l.Index) && !voiced.Contains(l.Index)).Select(l => l.Rect).ToList();
            Mat? today = null;
            try
            {
                string? why = null;
                // 이 단계가 실패해도 쪽은 실패로 두지 않음
                try
                {
                    // 늦은 블록 없는 그림 (견줌의 기준·버릴 때 돌아갈 그림)
                    today = img.Clone();
                    if (voicedRects.Count > 0) RestoreDrawn(today, original!, voicedRects, letteredRects, null);
                    TextBlockInfo LateInfo(DetectedBlock b, string text, string tr, string color, GlyphStats glyph, int kind)
                    {
                        var rect = RectOf(b);
                        tr = TameRunaway(PolishTranslation(tr, settings.TranslateTarget), text);
                        return new TextBlockInfo(b.X1, b.Y1, b.X2, b.Y2, text, tr, EstimateFontSize(rect, tr.Length), Vertical: rect.Height > rect.Width * 1.3, color, Machine: tr,
                            SrcEm: Math.Round(glyph.Em, 1), SrcStroke: Math.Round(glyph.Stroke, 3), SrcThick: Math.Round(glyph.Thick, 3), SrcContrast: Math.Round(glyph.Contrast, 2), Late: kind);
                    }
                    foreach (var (i, _, color, _) in lettered)
                        if (voiced.Contains(i)) lateInfos.Add(LateInfo(blocks[i].Box, blocks[i].Text, translations[i], color, glyphs[i], LateBlocks.Marked));
                    // 본 번역을 다 받은 뒤 따로 보냄 (요청이 겹치지 않게)
                    IReadOnlyList<string> lateTr = [];
                    var lateMarks = new string[lateList.Count];
                    var lateSfx = new bool[lateList.Count];
                    if (lateList.Count > 0)
                    {
                        using var lateCts = CancellationTokenSource.CreateLinkedTokenSource(requestCts.Token);
                        lateCts.CancelAfter(TimeSpan.FromSeconds(LateBlocks.WaitSeconds));
                        try
                        {
                            var extra = JobTranslator();
                            var boxes = lateList.Select(l => RectOf(l.Box)).ToList();
                            var opts = DialogueOptions(settings, Glossary.Parse(settings.TranslateGlossary), ContextBefore(_spoken, at, ContextLines), boxes, new Size(img.Width, img.Height), null);
                            lateTr = await WaitShowingSeconds(TranslateLateAsync(extra, [.. lateList.Select(l => l.Text)], boxes, opts, _source, settings.TranslateTarget,
                                lateCts.Token, lateMarks, lateSfx), DateTime.UtcNow);
                            Lap($"늦은 블록 번역({lateList.Count})");   // loc:none
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                        {
                            // 늦은 블록 번역 실패는 쪽의 실패가 아님
                            status?.Report(Loc.T("더 찾은 글의 번역에 실패해 그대로 둔다냥: ") + (ex is OperationCanceledException ? Loc.T("시간 초과") : ex.Message));
                        }
                    }
                    // 못 쓸 답의 블록은 안 넣고 안 지움
                    var jobs = new List<(Rect Rect, Mat Mask)>();
                    var jobInfos = new List<TextBlockInfo>();
                    var papers = new List<double>();
                    for (int k = 0; k < lateList.Count; k++)
                    {
                        var l = lateList[k];
                        string tr = k < lateTr.Count ? lateTr[k] : "";
                        if (!LateBlocks.Takes(l.Text, RectOf(l.Box), img.Width, img.Height, tr, lateMarks[k], lateSfx[k])) continue;
                        jobs.Add((RectOf(l.Box), l.Mask));
                        jobInfos.Add(LateInfo(l.Box, l.Text, tr, l.Color, l.Glyph, l.Kind));
                        papers.Add(l.Paper);
                    }
                    if (jobs.Count > 0)
                    {
                        // 지워 보니 바탕이 상한 블록은 안 넣음
                        var erased = await EraseLateAsync(img, jobs, pageRects, textMask, late.Mask2, eraseMask, papers, ct);
                        for (int j = 0; j < jobs.Count; j++)
                            if (erased[j]) lateInfos.Add(jobInfos[j]);
                        Lap($"늦은 블록 지우기({erased.Count(e => e)}/{jobs.Count})");   // loc:none
                    }
                    if (lateInfos.Count > 0)
                    {
                        var before = today!;
                        var existing = result;
                        var added = lateInfos;
                        why = await Task.Run(() => LateBlocks.WhyDropped(before, img, existing, added, settings), ct);
                        if (why != null) status?.Report(Loc.F($"더 찾은 글 {lateInfos.Count}개는 옆 풍선의 식자가 달라져 그대로 둔다냥"));
                    }
                    else why = "받은 블록 없음";   // loc:none
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    why = ex.GetType().Name;
                    status?.Report(Loc.T("더 찾는 단계에 실패해 건너뛴다냥: ") + ex.Message);
                }
                if (why != null)
                {
                    DropLate(img, today, original, voicedRects, letteredRects, regenMask);
                    lateInfos = [];
                }
                else status?.Report(Loc.F($"풍선 밖 목소리·놓친 글 {lateInfos.Count}개도 번역한다냥"));
                Lap($"늦은 블록 견주기({lateInfos.Count}{(why == null ? "" : ", " + why)})");   // loc:none
            }
            finally { today?.Dispose(); }
        }
        // 사용자가 전에 고친 글은 새 번역으로 덮지 않음 (previous는 러너가 설정 TranslateKeepEdited일 때만 넘김)
        // 고친 글은 문맥에 넣기 전에 옮김 (늦은 블록은 따로 맞춤)
        if (previous is { Count: > 0 })
        {
            var (carried, carriedLate) = LateBlocks.CarryEdits(result, lateInfos, previous, out int kept);
            if (kept > 0)
            {
                result = carried;
                lateInfos = carriedLate;
                status?.Report(Loc.F($"고친 번역 {kept}줄은 그대로 둔다냥"));
            }
        }
        // 앞 쪽 문맥 (TranslateCarryContext): 이 쪽 대사를 제 차례에 적어 두고 뒤 쪽 LLM 번역에 참고로 넘김 (ContextBefore, 효과음 제외)
        // 못 옮겨 원문으로 둔 줄도 안 넣음 (LLM이 원문을 두라고 배우지 않게). 글만 다시 지울 때는 번역한 것이 없음
        if (settings.TranslateCarryContext && !eraseOnly)
            _spoken[at] = SpokenLines(result);
        // 늦은 블록은 문맥을 적은 뒤 끝에 붙임
        result.AddRange(lateInfos);
        // 손으로 넣은 글은 전 식자 정보에서 옮겨 맨 끝에 붙임
        if (previous is { Count: > 0 })
        {
            result = TextBlockInfo.CarryAdded(result, previous, out int handAdded);
            if (handAdded > 0) status?.Report(Loc.F($"손으로 넣은 글 {handAdded}개는 그대로 둔다냥"));
        }

        Directory.CreateDirectory(workDir);
        var outPath = Path.Combine(workDir, (stem ?? Path.GetFileNameWithoutExtension(imagePath)) + ".inpainted.png");
        ImgIo.Write(outPath, img);
        // 다시 그릴 자리가 있으면 마스크를 작업 폴더에 남김 (러너 PipelineRunner.TextRegenFileAsync가 읽음). 못 쓰면 없는 것으로 (LaMa 결과 그대로)
        string? regenPath = null;
        if (regenMask != null && Cv2.CountNonZero(regenMask) > 0)
        {
            regenPath = Path.Combine(workDir, (stem ?? Path.GetFileNameWithoutExtension(imagePath)) + ".textregen.png");
            if (!ImgIo.TryWrite(regenPath, regenMask)) regenPath = null;   // Write는 못 쓰면 던져서 이 장이 실패하므로 TryWrite를 씀
        }
        Lap("저장");   // loc:none
        if (Environment.GetEnvironmentVariable("NEKO_TIMING") is { Length: > 0 } timing)
            try { File.AppendAllText(timing, Path.GetFileName(imagePath) + ": " + string.Join(", ", laps) + Environment.NewLine); } catch { }
        return new PageTranslation(outPath, result, regenPath, regenPath != null ? regenBlocks : 0, img.Cols, img.Rows, unmatched, texts);
    }

    /// <summary>늦은 단계가 쥐는 그림 (쪽 처리가 끝나면 해제)</summary>
    private sealed class LateWork : IDisposable
    {
        /// <summary>글 지운 그림에서 다시 감지한 글자 마스크, 찾은 것이 없으면 null</summary>
        public Mat? Mask2;
        /// <summary>쥔 그림을 해제</summary>
        public void Dispose() => Mask2?.Dispose();
    }

    /// <summary>늦은 블록을 번역함 (다른 번역기로 메우지 않음)</summary>
    /// <remarks>메운 답은 안 쓰고, 메우는 요청이 늘면 본 요청이 막힐 수 있음</remarks>
    /// <param name="texts">읽은 글들</param>
    /// <param name="boxes">블록 상자들 (texts와 같은 차례)</param>
    /// <param name="marks">줄별 확인 표시를 채울 배열</param>
    /// <param name="sfxTags">줄별 효과음 표시를 채울 배열</param>
    /// <returns>texts와 같은 차례의 번역문</returns>
    internal static async Task<IReadOnlyList<string>> TranslateLateAsync(ITranslator translator, IReadOnlyList<string> texts, IReadOnlyList<Rect> boxes, TranslateOptions opts,
        string sourceLang, string targetLang, CancellationToken ct, string[] marks, bool[] sfxTags) =>
        await TranslateInReadingOrderAsync(translator, texts, boxes, opts, sourceLang, targetLang, ct, NoFill.Instance, marks, sfxTags);

    /// <summary>아무것도 안 옮기는 번역기 (메우기를 끔)</summary>
    private sealed class NoFill : ITranslator
    {
        /// <summary>하나뿐인 인스턴스</summary>
        public static readonly NoFill Instance = new();

        /// <summary>줄마다 빈 답을 돌려줌</summary>
        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> texts, string sourceLang, string targetLang, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([.. texts.Select(_ => "")]);
    }

    /// <summary>뒤 쪽 번역에 문맥으로 넘길 이 쪽의 대사 (원문, 번역)</summary>
    /// <remarks>효과음·원문으로 둔 줄·늦은 블록은 뺌</remarks>
    /// <param name="blocks">이 쪽의 식자 블록</param>
    /// <returns>문맥으로 넘길 줄들</returns>
    internal static List<(string Source, string Translation)> SpokenLines(IReadOnlyList<TextBlockInfo> blocks) =>
        [.. blocks.Where(r => !r.Sfx && r.Late == 0 && r.Translation != r.SourceText).Select(r => (r.SourceText, r.Translation))];

    /// <summary>첫 감지 블록이 어느 식자 블록의 원문인지 찾음 (다시 찾은 블록은 뺌)</summary>
    /// <remarks>다시 찾은 블록에 작은 조각이 맞으면 조각만 지워져 뺌</remarks>
    /// <param name="detected">감지한 블록의 상자</param>
    /// <param name="text">그 블록에서 읽은 글</param>
    /// <param name="lettered">식자 정보의 블록들</param>
    /// <returns>맞는 블록의 번호 (lettered 안), 없으면 -1</returns>
    internal static int LetteredAsFirstLook(Rect detected, string text, IReadOnlyList<TextBlockInfo> lettered)
    {
        var first = new List<int>();
        for (int k = 0; k < lettered.Count; k++)
            if (lettered[k].Late != LateBlocks.Found) first.Add(k);
        if (first.Count == lettered.Count) return LetteredAs(detected, text, lettered);   // 다시 찾은 블록이 없음
        int hit = LetteredAs(detected, text, [.. first.Select(k => lettered[k])]);
        return hit < 0 ? -1 : first[hit];
    }

    /// <summary>글 지운 그림을 다시 감지해 놓친 글을 찾음</summary>
    /// <remarks>첫 감지 자리와 겹치면 버리고, 목소리 꼴·문장만 받음</remarks>
    /// <param name="erased">본 단계가 글을 지운 그림</param>
    /// <param name="known">첫 감지의 블록·상자 자리들</param>
    /// <returns>찾은 블록과 글, 글자 마스크 (없으면 null, 호출자가 해제)</returns>
    private async Task<(List<(DetectedBlock Box, string Text)> Found, Mat? Mask)> FindMissedAsync(Mat erased, IReadOnlyList<Rect> known, CancellationToken ct)
    {
        var det = await Task.Run(() => _detector.Detect(erased), ct);
        var mask = det.TextMask;
        try
        {
            var found = new List<(DetectedBlock Box, string Text)>();
            var readable = new List<DetectedBlock>();
            var crops = new List<Mat>();
            try
            {
                foreach (var b in det.Blocks)
                {
                    var rect = new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1);
                    if (LateBlocks.Known(rect, known)) continue;   // 이미 아는 자리
                    var crop = new Mat(erased, BubbleSolver.Enlarge(rect, 1.1, erased.Width, erased.Height));
                    if (IsFlatCrop(crop)) { crop.Dispose(); continue; }
                    readable.Add(b);
                    crops.Add(crop);
                }
                ct.ThrowIfCancellationRequested();
                if (crops.Count > 0)
                {
                    var texts = await Task.Run(() => ReadTexts(_ocr, crops, _source), ct);
                    for (int i = 0; i < texts.Length; i++)
                    {
                        var b = readable[i];
                        if (string.IsNullOrWhiteSpace(texts[i]) || !LooksLikeSource(texts[i], _source)) continue;
                        if (LateBlocks.Accepts(texts[i], new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1), erased.Width, erased.Height)) found.Add((b, texts[i]));
                    }
                }
            }
            finally
            {
                foreach (var crop in crops) crop.Dispose();
            }
            if (found.Count > 0) return (found, mask);
            mask.Dispose();
            return (found, null);
        }
        catch { mask.Dispose(); throw; }
    }

    /// <summary>늦은 블록들을 본 단계와 같은 방식으로 사본에서 지우고 제 자리만 옮김</summary>
    /// <remarks>남의 블록 상자는 안 건드림. 도중에 실패하면 그림은 그대로. 바탕이 상한 블록은 빼고 다시 지움</remarks>
    /// <param name="img">본 단계가 글을 지운 그림 (직접 고침)</param>
    /// <param name="jobs">늦은 블록 자리와 그 글자 마스크</param>
    /// <param name="pageRects">첫 감지 블록 전부의 자리</param>
    /// <param name="textMask">첫 감지의 글자 마스크</param>
    /// <param name="mask2">다시 감지한 글자 마스크 (없으면 null)</param>
    /// <param name="erasedBefore">본 단계가 지운 자리 (획 + 흰 테)</param>
    /// <param name="papers">블록마다 바탕 밝기 (null이면 바탕을 안 봄)</param>
    /// <returns>블록마다 지워서 옮겼는지</returns>
    private async Task<bool[]> EraseLateAsync(Mat img, IReadOnlyList<(Rect Rect, Mat Mask)> jobs, IReadOnlyList<Rect> pageRects, Mat textMask, Mat? mask2, Mat erasedBefore,
        IReadOnlyList<double>? papers, CancellationToken ct)
    {
        var keep = Enumerable.Repeat(true, jobs.Count).ToArray();
        for (int round = 0; round < 2; round++)
        {
            var now = jobs.Where((_, j) => keep[j]).ToList();
            if (now.Count == 0) break;
            var rects = now.Select(j => j.Rect).ToList();
            // 남의 첫 감지 블록 (지울 늦은 블록의 상자는 뺌)
            var others = pageRects.Where(r => !rects.Contains(r)).ToList();
            using var work = img.Clone();
            using var strokes = await Task.Run(() => LateBlocks.LateStrokes(work, now, others, textMask, erasedBefore), ct);
            using var eraseMask = strokes.Clone();
            using var lamaMask = new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black);
            using var textureMask = settings.EraseTextureFill ? new Mat(img.Rows, img.Cols, MatType.CV_8UC1, Scalar.Black) : null;
            using var textureJobs = new OwnedMasks();
            var all = pageRects.Concat(rects).ToList();
            bool needLama = false;
            foreach (var rect in rects)
            {
                var erased = await Task.Run(() => EraseBlock(work, strokes, eraseMask, rect, lamaMask, textureMask, null, all, textureJobs), ct);
                if (erased.Kind == EraseKind.Lama) needLama = true;
            }
            if (textureJobs.Count > 0)
            {
                using var avoid = new Mat();
                Cv2.BitwiseOr(textMask, eraseMask, avoid);
                if (mask2 != null) Cv2.BitwiseOr(avoid, mask2, avoid);
                var fill = await Task.Run(() => FillTextures(work, textureJobs, avoid, lamaMask, ct), ct);
                if (fill.HandedOver) needLama = true;
            }
            if (needLama) await Task.Run(() => _lama.Inpaint(work, lamaMask), ct);
            if (papers != null && round == 0)
            {
                // 바탕이 상한 블록이 있으면 그 블록을 빼고 처음부터 다시 지움
                bool spoiled = false;
                for (int j = 0; j < jobs.Count; j++)
                    if (LateBlocks.Spoiled(img, work, LateBlocks.Reach(jobs[j].Rect, img.Width, img.Height), others, papers[j], jobs[j].Rect)) { keep[j] = false; spoiled = true; }
                if (spoiled) continue;
            }
            LateBlocks.PasteInside(img, work, [.. rects.Select(r => LateBlocks.Reach(r, img.Width, img.Height))], others);
            return keep;
        }
        return new bool[jobs.Count];   // 다 상해 옮긴 것이 없음
    }

    /// <summary>상자 하나의 글을 읽음 (상자 둘레를 넉넉히 넣은 창에 글자 감지를 한 번 돌림)</summary>
    /// <remarks>상자에 절반 이상 든 감지 블록만 씀: 블록마다 작업과 같은 조각으로 읽어 읽는 차례로 잇고, 획은 그 블록 자리 안의 마스크만.
    /// 든 블록이 없으면 상자를 통째로 읽고 획은 없음</remarks>
    /// <param name="view">쪽 그림 (BGR, 안 고침)</param>
    /// <param name="box">읽을 상자 (쪽 안)</param>
    /// <returns>읽은 글과 지울 획 (쪽 크기, 상자 밖 0, 호출자가 해제 — 든 블록이 없으면 null)</returns>
    internal (string Text, Mat? Strokes) ReadRegion(Mat view, Rect box)
    {
        // 고른 면이면 읽지 않음 (빈 종이에서도 글자 하나를 지어냄)
        if (Pipeline.RegionTranslate.Blank(view, box)) return ("", null);
        // 작업이 보는 크기(쪽 통째)로 먼저 감지함 (큰 글은 가까이서 보면 블록이 안 잡히거나 잘려 잡힘)
        var page = new Rect(0, 0, view.Width, view.Height);
        var (full, rects) = ScanRegion(view, page, box);
        try
        {
            var picked = Pipeline.RegionTranslate.Qualifying(rects, box).Select(i => rects[i]).ToList();
            // 든 블록이 없으면 둘레만 넣은 창으로 한 번 더 (작업이 놓친 작은 글은 가까이서 잡힘, 작은 조각이면 마스크가 풍선 테두리까지 번져 창은 넉넉히)
            var window = Pipeline.RegionTranslate.ContextWindow(box, view.Size(), TextDetector.InputSize);
            if (picked.Count == 0 && window != page)
            {
                var (closeMask, closeRects) = ScanRegion(view, window, box);
                var closePicked = Pipeline.RegionTranslate.Qualifying(closeRects, box).Select(i => closeRects[i]).ToList();
                // 창에서도 든 블록이 없으면 상자를 읽고, 획은 창 것부터 찾음
                if (closePicked.Count == 0)
                {
                    using (closeMask)
                    {
                        var loose = BoxStrokes(closeMask, box, closeRects) ?? BoxStrokes(full, box, rects);
                        return (ReadBox(view, box), loose);
                    }
                }
                full.Dispose();
                (full, rects, picked) = (closeMask, closeRects, closePicked);
            }
            if (picked.Count == 0) return (ReadBox(view, box), BoxStrokes(full, box, rects));
            var strokes = Pipeline.RegionTranslate.BlockStrokes(full, box, picked);
            var crops = new List<Mat>();
            try
            {
                // 블록마다 작업과 같은 조각으로 읽고 읽는 차례로 이음
                var kept = new List<Rect>();
                foreach (var r in picked)
                {
                    var crop = new Mat(view, BubbleSolver.Enlarge(r, 1.1, view.Width, view.Height));
                    if (IsFlatCrop(crop)) { crop.Dispose(); continue; }
                    crops.Add(crop);
                    kept.Add(r);
                }
                var texts = crops.Count > 0 ? ReadTexts(_ocr, crops, _source) : [];
                return (Pipeline.RegionTranslate.JoinInOrder(texts, kept, LangCode.ReadsRightToLeft(_source)), strokes);
            }
            catch { strokes?.Dispose(); throw; }
            finally { foreach (var c in crops) c.Dispose(); }
        }
        finally { full.Dispose(); }
    }

    /// <summary>쪽의 한 창을 감지해 블록을 작업처럼 풍선마다 나누고 한 풍선의 기둥은 다시 합침</summary>
    /// <param name="view">쪽 그림</param>
    /// <param name="window">감지할 창 (쪽 px)</param>
    /// <param name="box">고른 상자 (두 배 자리에 안 닿는 블록은 뺌 — 글이 빽빽한 쪽에서 나누기·합치기가 오래 걸리지 않게)</param>
    /// <returns>글자 마스크(쪽 크기, 호출자가 해제)와 블록 상자들(쪽 px)</returns>
    private (Mat Mask, List<Rect> Rects) ScanRegion(Mat view, Rect window, Rect box)
    {
        using var piece = new Mat(view, window).Clone();
        var det = _detector.Detect(piece);
        using var detMask = det.TextMask;
        var near = Pipeline.RegionTranslate.NearArea(box, window);
        var dets = det.Blocks.Where(b => new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1).IntersectsWith(near)).ToList();
        var split = dets.SelectMany(b => BubbleSplitter.Split(piece, detMask, b, dets)).ToList();
        if (split.Count > dets.Count) split.Sort((a, b2) => a.Y1 != b2.Y1 ? a.Y1.CompareTo(b2.Y1) : b2.X1.CompareTo(a.X1));
        split = BubbleSplitter.MergeSiblings(piece, detMask, split);
        var rects = split.Select(b => new Rect(b.X1 + window.X, b.Y1 + window.Y, b.X2 - b.X1, b.Y2 - b.Y1)).ToList();
        var full = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.Black);
        using (var dst = new Mat(full, window)) detMask.CopyTo(dst);
        return (full, rects);
    }

    /// <summary>든 블록이 없는 상자의 획: 상자 안 획의 절반 넘게를 쥔 블록의 것, 블록이 하나도 안 닿았으면 상자 안 획 전부</summary>
    /// <returns>획 마스크 (쪽 크기, 호출자가 해제), 없으면 null</returns>
    private static Mat? BoxStrokes(Mat mask, Rect box, IReadOnlyList<Rect> rects) =>
        Pipeline.RegionTranslate.Dominant(mask, box, rects) is int d
            ? Pipeline.RegionTranslate.BlockStrokes(mask, box, [rects[d]])
            : Pipeline.RegionTranslate.LooseStrokes(mask, box, rects);

    /// <summary>상자를 통째로 읽음</summary>
    private string ReadBox(Mat view, Rect box)
    {
        using var whole = new Mat(view, box);
        return ReadTexts(_ocr, [whole], _source).FirstOrDefault() ?? "";
    }

    /// <summary>상자 하나의 글을 지운 그림을 만듦 (view는 안 고침)</summary>
    /// <remarks>획이 있으면 늦은 블록의 지우기와 같은 차례 (획 준비 → 블록 지우기 → 무늬 메우기 → LaMa, 옮기는 자리는 Reach에서 남의 블록을 뺀 것).
    /// 상자 전체면 손질 탭의 채우기와 같은 길 (RegionFill)</remarks>
    /// <param name="view">쪽 그림 (BGR)</param>
    /// <param name="mask">지울 마스크 (쪽 크기)</param>
    /// <param name="box">상자 (쪽 안)</param>
    /// <param name="whole">마스크가 상자 전체인지</param>
    /// <param name="others">남의 블록 상자들 (안 건드림)</param>
    /// <returns>지운 그림 (쪽 크기, 호출자가 해제)</returns>
    internal async Task<Mat> EraseRegionAsync(Mat view, Mat mask, Rect box, bool whole, IReadOnlyList<Rect> others, CancellationToken ct)
    {
        var result = view.Clone();
        try
        {
            // 상자 전체면 둘레에 맞춰 메움
            if (whole)
            {
                await Task.Run(() => RegionFill.Fill(result, mask, FillMethod.Auto, _lama.Inpaint, ct), ct);
                return result;
            }
            using var work = view.Clone();
            using var none = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.Black);
            using var strokes = await Task.Run(() => LateBlocks.LateStrokes(work, [(box, mask)], others, mask, none), ct);
            using var eraseMask = strokes.Clone();
            using var lamaMask = new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.Black);
            using var textureMask = settings.EraseTextureFill ? new Mat(view.Rows, view.Cols, MatType.CV_8UC1, Scalar.Black) : null;
            using var textureJobs = new OwnedMasks();
            var all = others.Append(box).ToList();
            var erased = await Task.Run(() => EraseBlock(work, strokes, eraseMask, box, lamaMask, textureMask, null, all, textureJobs), ct);
            bool needLama = erased.Kind == EraseKind.Lama;
            if (textureJobs.Count > 0)
            {
                using var avoid = new Mat();
                Cv2.BitwiseOr(mask, eraseMask, avoid);
                var fill = await Task.Run(() => FillTextures(work, textureJobs, avoid, lamaMask, ct), ct);
                if (fill.HandedOver) needLama = true;
            }
            if (needLama) await Task.Run(() => _lama.Inpaint(work, lamaMask), ct);
            LateBlocks.PasteInside(result, work, [LateBlocks.Reach(box, view.Width, view.Height)], others);
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    /// <summary>쪽별 대사 (원문 → 번역), 쪽 차례순. 차례가 뒤인 쪽의 LLM 번역에 문맥으로 넘김 (TranslateCarryContext)</summary>
    /// <remarks>번역은 쪽 차례대로 돌지 않음 (검토를 기다린 쪽은 뒤에 번역됨). '마지막에 번역한 줄'을 넘기면 뒤 쪽 대사가 앞 쪽 문맥으로 들어가서
    /// 쪽마다 적어 두고 차례가 앞인 쪽 것만 고름 (<see cref="ContextBefore"/>)</remarks>
    private readonly SortedList<int, List<(string Source, string Translation)>> _spoken = new();
    /// <summary>차례를 안 준 부름의 차례 (부른 순서)</summary>
    private int _calls;

    /// <summary>차례가 앞인 쪽들의 대사를 쪽 차례로 이어 가까운 max줄만 고름. 차례가 뒤인 쪽은 먼저 번역돼 있어도 안 넣음</summary>
    /// <param name="pages">쪽 차례 → 대사 (원문, 번역)</param>
    /// <returns>문맥으로 보낼 대사들 (오래된 것부터)</returns>
    internal static (string Source, string Translation)[] ContextBefore(SortedList<int, List<(string Source, string Translation)>> pages, int order, int max)
    {
        var lines = new List<(string Source, string Translation)>();
        foreach (var (at, said) in pages)
        {
            if (at >= order) break;   // 이 쪽과 뒤 쪽은 뺌
            lines.AddRange(said);
        }
        return lines.Count > max ? [.. lines.GetRange(lines.Count - max, max)] : [.. lines];
    }

    /// <summary>감지한 블록이 식자 정보의 어느 블록의 원문인지 찾음 (글만 다시 지울 때 지울 블록을 고름)</summary>
    /// <remarks>① 자리가 겹침: 겹친 넓이가 둘 중 작은 쪽의 절반 이상이면 같은 글 (여럿이면 가장 잘 맞는 것). 손으로 옮긴 블록(ManualRect)은 자리를 안 봄
    /// ② 못 찾으면 손으로 옮긴 블록 중 원문이 읽은 글과 같은 것 (자리를 지킨 블록은 글로 안 맞춤, 같은 효과음이 쪽에 둘 있을 수 있어서)</remarks>
    /// <param name="detected">감지한 블록의 상자</param>
    /// <param name="text">그 블록에서 읽은 글 (안 읽혔으면 "")</param>
    /// <param name="lettered">식자 정보의 블록들 (손으로 넣은 블록 Added는 뺌)</param>
    /// <returns>맞는 블록의 번호, 없으면 -1</returns>
    internal static int LetteredAs(Rect detected, string text, IReadOnlyList<TextBlockInfo> lettered)
    {
        string read = text.Trim();
        int moved = -1, best = -1;
        double bestFit = 0;
        long area = (long)detected.Width * detected.Height;
        for (int i = 0; i < lettered.Count; i++)
        {
            var l = lettered[i];
            if (l.ManualRect)   // 손으로 옮긴 블록은 자리 대신 글로 맞춤
            {
                if (moved < 0 && read.Length > 0 && l.ShownSource() == read) moved = i;
                continue;
            }
            var at = new Rect(l.X1, l.Y1, l.X2 - l.X1, l.Y2 - l.Y1);
            var both = at & detected;
            if (both.Width <= 0 || both.Height <= 0) continue;
            long shared = (long)both.Width * both.Height, its = (long)at.Width * at.Height;
            if (2 * shared < Math.Min(its, area)) continue;   // 겹침이 작은 쪽의 절반 미만이면 다른 블록
            // 겹치는 블록이 여럿이면 IoU가 가장 큰 것 (큰 블록에 맞추면 작은 블록이 '못 찾은 블록'으로 남음)
            double fit = (double)shared / (its + area - shared);
            if (fit > bestFit) { bestFit = fit; best = i; }
        }
        return best >= 0 ? best : moved;
    }

    /// <summary>번역기를 바꿔 끼우는 확인용 이음새 (글자 지우기만 볼 때 가짜 번역기를 꽂음). null이면 설정대로 <see cref="TranslatorFactory.Create"/></summary>
    internal ITranslator? TranslatorOverride { get; set; }

    /// <summary>이 작업의 번역기. 한 번 만들어 쪽마다 같이 씀 (돌려쓰기가 막힌 서비스를 작업 동안 기억함)</summary>
    private ITranslator? _jobTranslator;
    internal ITranslator JobTranslator() => TranslatorOverride ?? (_jobTranslator ??= MakeJobTranslator(settings));

    /// <summary>작업의 번역기를 만드는 자리 (시험의 이음새)</summary>
    internal Func<AppSettings, ITranslator> MakeJobTranslator { get; init; } = JobTranslatorFor;

    /// <summary>설정대로 작업의 번역기를 만듦: 고른 번역기, 대사를 ChatGPT로 번역하는 설정이면 그것으로 감쌈</summary>
    internal static ITranslator JobTranslatorFor(AppSettings s) => ChatGptTranslator.For(s, TranslatorFactory.Create(s));

    /// <summary>작업의 번역기가 쥔 것을 놓음 (ChatGPT 세션). 작업이 끝나거나 멈출 때 부름</summary>
    /// <remarks>놓다가 실패해도 안 던짐 (작업의 뒷정리 도중에 부름)</remarks>
    public async Task CloseJobAsync()
    {
        if (_jobTranslator is not IAsyncDisposable held) return;
        try { await held.DisposeAsync(); }
        catch (Exception) { }
    }

    /// <summary>작업이 끝난 뒤 번역기가 남긴 요약 (무료 돌려쓰기가 쓴 서비스·빠진 서비스)</summary>
    /// <returns>알릴 것이 없으면 null</returns>
    public string? TranslationSummary() => (_jobTranslator as ITranslationReport)?.Summary();

    /// <summary>번역기 요약에 고른 대로 안 된 것이 있는지</summary>
    public bool TranslationNeedsALook => _jobTranslator is ITranslationReport { NeedsALook: true };

    /// <summary>그것이 ChatGPT 계정·거절 쪽의 일인지</summary>
    public bool TranslationLookAtChatGpt => _jobTranslator is ITranslationReport { AtChatGpt: true };

    /// <summary>번역 요청을 글자 지우기와 나란히 보내도 되는지 (블록이 전부 대사일 때만)</summary>
    /// <remarks>효과음은 번역이 비면 지우지 않으므로 번역을 먼저 받아야 지울 블록이 정해짐</remarks>
    /// <returns>나란히 보내도 되면 true</returns>
    internal static bool OverlapsTranslation(IReadOnlyList<BlockRole> roles) => roles.Count > 0 && !roles.Contains(BlockRole.Sfx);

    /// <summary>using을 벗어날 때 토큰 소스를 취소함</summary>
    private sealed class CancelOnExit(CancellationTokenSource cts) : IDisposable
    {
        /// <summary>토큰 소스를 취소함</summary>
        public void Dispose() { try { cts.Cancel(); } catch (ObjectDisposedException) { } }   // 먼저 치워졌으면 취소할 것도 없음
    }
    /// <summary>문맥으로 넘기는 최근 대사 줄 수 (한두 쪽 분량). 더 길면 프롬프트만 커지고 LLM이 옛 줄까지 번역해 버림</summary>
    internal const int ContextLines = 30;

    /// <summary>블록의 역할을 정함. 풍선 밖이면서 효과음 꼴일 때만 SfxMode를 따르고 그 밖은 대사</summary>
    /// <param name="asksTranslator">번역기에 맡길 글인지 (Keep에서만 봄)</param>
    /// <returns>Replace면 효과음, Keep이면 뺌 (맡길 글이면 대사), 그 밖은 대사</returns>
    internal static BlockRole Decide(bool looksSfx, bool inBubble, AppSettings s, bool asksTranslator = false)
    {
        if (!s.TranslateBubbleOnly || !looksSfx || inBubble) return BlockRole.Dialogue;
        if (s.SfxMode == "Replace") return BlockRole.Sfx;
        // 맡긴 글은 번역기가 효과음으로 표시하면 나중에 원문으로 되돌림
        return asksTranslator ? BlockRole.Dialogue : BlockRole.Drop;
    }

    /// <summary>번역기에 효과음 표시를 부탁하는지 정함</summary>
    /// <remarks>표시 부탁과 맡기기가 같은 조건을 써야 맡긴 글이 표시를 받음</remarks>
    /// <param name="llm">번역기가 LLM인지</param>
    /// <returns>부탁하면 true</returns>
    internal static bool MarksSfx(AppSettings s, bool llm) => s.TranslateBubbleOnly && s.SfxMode == "Keep" && llm;

    /// <summary>효과음 자리와 이만큼(교차 ÷ 블록 넓이) 겹친 블록은 대사에서 뺌 — 큰 상자에 반쯤 걸린 말풍선은 대사로 둠 (사용자 결정)</summary>
    internal const double SfxBlockShare = 0.7;

    /// <summary>0~1000 효과음 자리를 쪽 픽셀로 바꿈 (반올림 없음)</summary>
    /// <returns>쪽 px 상자</returns>
    internal static IReadOnlyList<Rect2d> SfxRegionsPx(IReadOnlyList<Rect2d> norm, int w, int h) =>
        [.. norm.Select(r => new Rect2d(r.X * w / 1000, r.Y * h / 1000, r.Width * w / 1000, r.Height * h / 1000))];

    /// <summary>블록이 효과음 자리 하나와 많이 겹치는지 (영역끼리 합치지 않음)</summary>
    /// <returns>교차 ÷ 블록 넓이가 SfxBlockShare 이상인 자리가 있으면 true, 넓이 없는 블록은 false</returns>
    internal static bool UnderSfx(Rect block, IReadOnlyList<Rect2d> regionsPx)
    {
        double area = (double)block.Width * block.Height;   // 넓이 없는 블록은 교차도 없어 아래에서 false
        foreach (var r in regionsPx)
        {
            double iw = Math.Min(block.Right, r.X + r.Width) - Math.Max(block.X, r.X);
            double ih = Math.Min(block.Bottom, r.Y + r.Height) - Math.Max(block.Y, r.Y);
            if (iw > 0 && ih > 0 && iw * ih / area >= SfxBlockShare) return true;
        }
        return false;
    }

    /// <summary>SizedToAsk: 맡길 블록 짧은 변 상한 (쪽 짧은 변 대비)</summary>
    internal const double AskMaxShare = 0.2;

    /// <summary>번역기에 맡길 만한 크기인지 (큰 장식 글씨·효과음은 아님)</summary>
    /// <param name="block">블록 상자</param>
    /// <param name="width">쪽 너비</param>
    /// <param name="height">쪽 높이</param>
    /// <returns>맡길 만하면 true</returns>
    internal static bool SizedToAsk(Rect block, int width, int height) => Math.Min(block.Width, block.Height) <= AskMaxShare * Math.Min(width, height);

    /// <summary>AsksTranslator: 숨소리로 맡길 블록 짧은 변 상한 (쪽 짧은 변 대비)</summary>
    internal const double BreathMaxShare = 0.05;

    /// <summary>글이 히라가나 한 소리뿐인지 봄 (채움 글자는 뺌)</summary>
    /// <remarks>가타카나 한 소리는 흔히 효과음 조각이라 안 봄</remarks>
    /// <param name="text">읽은 글</param>
    /// <returns>히라가나 한 소리면 true</returns>
    internal static bool BreathLike(string text)
    {
        char? sound = null;
        foreach (var ch in text)
        {
            if (SfxFiller.Contains(ch)) continue;
            if (ch is < 'ぁ' or > 'ゖ') return false;   // 히라가나가 아님
            if (sound != null && ch != sound) return false;   // 두 소리
            sound = ch;
        }
        return sound != null;
    }

    /// <summary>풍선 밖 효과음 꼴 글을 번역기에 맡길지 정함</summary>
    /// <remarks>흰 바탕 위 글과 작은 숨소리만. 큰 글씨는 안 맡김</remarks>
    /// <param name="text">읽은 글</param>
    /// <param name="block">블록 상자</param>
    /// <param name="width">쪽 너비</param>
    /// <param name="height">쪽 높이</param>
    /// <param name="onWhitePaper">흰 바탕 위인지 (필요할 때만 부름)</param>
    /// <returns>맡기면 true</returns>
    internal static bool AsksTranslator(string text, Rect block, int width, int height, Func<bool> onWhitePaper)
    {
        if (!SizedToAsk(block, width, height)) return false;   // 쪽만 한 글씨
        // 작은 숨소리는 톤·그림 위여도 맡김
        if (BreathLike(text) && Math.Min(block.Width, block.Height) <= BreathMaxShare * Math.Min(width, height)) return true;
        return onWhitePaper();
    }

    /// <summary>대사와 효과음을 따로 번역함. 대사는 용어집 + 앞 쪽 문맥, 효과음은 용어집 → 내장 사전(SfxDictionary) → 번역기(효과음 지시문) 순</summary>
    /// <param name="recent">앞 쪽 대사 (문맥)</param>
    /// <param name="page">쪽 그림 크기</param>
    /// <param name="pageImage">쪽 그림 JPEG (없으면 null)</param>
    /// <param name="marks">블록별 확인 표시를 채워 돌려줄 배열</param>
    /// <param name="scan">보낼 쪽 그림 (쪽 그림을 보고 번역하는 번역기일 때만, <see cref="DialogueOptions"/>)</param>
    /// <returns>blocks와 같은 순서·길이의 번역문. 못 옮긴 줄은 "" (호출부가 원문으로 둠)</returns>
    private async Task<IReadOnlyList<string>> TranslateBlocksAsync(ITranslator translator, IReadOnlyList<(DetectedBlock Box, string Text)> blocks,
        IReadOnlyList<BlockRole> roles, IReadOnlyList<(string Source, string Target)> glossary, (string Source, string Translation)[] recent, Size page, byte[]? pageImage, string[] marks, bool[] sfxTags, CancellationToken ct,
        (byte[]? Jpeg, int Width, int Height)? scan = null)
    {
        var result = new string[blocks.Count];
        var dialogue = new List<int>();
        var pendingSfx = new List<int>();
        for (int i = 0; i < blocks.Count; i++)
        {
            if (roles[i] != BlockRole.Sfx) { dialogue.Add(i); continue; }
            var text = blocks[i].Text.Trim();
            var hit = glossary.FirstOrDefault(g => g.Source == text).Target ?? SfxDictionary.Lookup(text, settings.TranslateTarget);
            if (hit != null) result[i] = hit; else pendingSfx.Add(i);
        }
        if (dialogue.Count > 0)
        {
            var boxes = dialogue.Select(i => new Rect(blocks[i].Box.X1, blocks[i].Box.Y1, blocks[i].Box.X2 - blocks[i].Box.X1, blocks[i].Box.Y2 - blocks[i].Box.Y1)).ToList();
            var opts = DialogueOptions(settings, glossary, recent, boxes, page, pageImage, scan);
            var dialogueMarks = new string[dialogue.Count];
            var dialogueTags = new bool[dialogue.Count];
            var tr = await TranslateInReadingOrderAsync(translator, dialogue.Select(i => blocks[i].Text).ToList(), boxes, opts, _source, settings.TranslateTarget, ct, marks: dialogueMarks, sfxTags: dialogueTags);
            for (int k = 0; k < dialogue.Count; k++) { result[dialogue[k]] = tr[k]; marks[dialogue[k]] = dialogueMarks[k]; sfxTags[dialogue[k]] = dialogueTags[k]; }
        }
        if (pendingSfx.Count > 0)
        {
            // 효과음엔 확인 표시를 안 붙임 (못 옮긴 효과음은 원문 그대로라 식자되는 글이 없음)
            var tr = await TranslateCheckedAsync(translator, pendingSfx.Select(i => blocks[i].Text).ToList(), new TranslateOptions(glossary, [], Sfx: true), _source, settings.TranslateTarget, ct);
            for (int k = 0; k < pendingSfx.Count; k++) result[pendingSfx[k]] = tr[k];
        }
        return result;
    }

    /// <summary>풍선들을 읽는 차례로 늘어놓음 (줄은 위에서 아래로, 줄 안은 오른쪽부터(일본 만화) 또는 왼쪽부터)</summary>
    /// <remarks>줄 = 안 고른 풍선 중 맨 위 풍선과 세로로 겹친 길이가 더 낮은 쪽 높이의 절반을 넘는 것들.
    /// 블록 차례(위쪽 끝 → 오른쪽)는 나란한 두 풍선을 몇 px 차이로 뒤집어서 줄로 묶음. 칸 나눔은 안 봐서 칸이 좌우로 갈린 쪽은 어긋날 수 있음</remarks>
    /// <param name="rightToLeft">true면 줄 안에서 오른쪽부터</param>
    /// <returns>읽는 차례의 인덱스</returns>
    internal static int[] ReadingOrder(IReadOnlyList<Rect> boxes, bool rightToLeft)
    {
        var left = Enumerable.Range(0, boxes.Count).OrderBy(i => boxes[i].Y).ThenBy(i => i).ToList();
        var order = new List<int>(boxes.Count);
        double Middle(int i) => boxes[i].X + boxes[i].Width / 2.0;
        while (left.Count > 0)
        {
            int first = left[0];
            var anchor = boxes[first];
            var row = left.Where(i => i == first ||
                (Math.Min(anchor.Bottom, boxes[i].Bottom) - Math.Max(anchor.Y, boxes[i].Y)) * 2 > Math.Min(anchor.Height, boxes[i].Height)).ToList();
            order.AddRange(rightToLeft ? row.OrderByDescending(Middle).ThenBy(i => i) : row.OrderBy(Middle).ThenBy(i => i));
            left.RemoveAll(row.Contains);
        }
        return order.ToArray();
    }

    /// <summary>대사를 읽는 차례로 번역기에 보내고 답을 받은 차례(블록 차례)로 되돌림 (식자·사이드카의 블록 차례는 그대로)</summary>
    /// <param name="boxes">풍선 상자들 (texts와 같은 차례)</param>
    /// <param name="opts">번역 옵션 (Places도 boxes와 같은 차례여야 하며, 수가 다르면 자리를 안 보냄)</param>
    /// <param name="fallback">못 옮긴 줄을 메울 번역기 (null이면 Google, 시험은 가짜를 넣음)</param>
    /// <param name="marks">줄별 확인 표시(ReviewMark)를 채울 배열</param>
    /// <returns>texts와 같은 차례의 번역문</returns>
    internal static async Task<string[]> TranslateInReadingOrderAsync(ITranslator translator, IReadOnlyList<string> texts, IReadOnlyList<Rect> boxes, TranslateOptions opts,
        string sourceLang, string targetLang, CancellationToken ct, ITranslator? fallback = null, string[]? marks = null, bool[]? sfxTags = null)
    {
        if (boxes.Count != texts.Count) return await TranslateCheckedAsync(translator, texts, opts, sourceLang, targetLang, ct, fallback, marks, sfxTags);   // 상자 수가 안 맞으면 차례를 못 정함
        var order = ReadingOrder(boxes, rightToLeft: LangCode.ReadsRightToLeft(sourceLang));
        var places = opts.Places is { } p && p.Count == texts.Count ? order.Select(i => p[i]).ToList() : null;
        var sentMarks = marks != null ? new string[texts.Count] : null;
        var sentTags = sfxTags != null ? new bool[texts.Count] : null;
        // 쪽 그림을 보는 번역기에 주는 상자도 줄과 같은 차례로
        var seen = opts.Boxes is { } b && b.Count == texts.Count ? order.Select(i => b[i]).ToList() : null;
        var sent = await TranslateCheckedAsync(translator, order.Select(i => texts[i]).ToList(), opts with { Places = places, Boxes = seen }, sourceLang, targetLang, ct, fallback, sentMarks, sentTags);
        var result = new string[texts.Count];
        for (int k = 0; k < order.Length; k++)
        {
            result[order[k]] = sent[k];
            if (marks != null && order[k] < marks.Length) marks[order[k]] = sentMarks![k];   // 확인 표시도 답과 같이 블록의 차례로
            if (sfxTags != null && order[k] < sfxTags.Length) sfxTags[order[k]] = sentTags![k];   // 효과음 표시도
        }
        return result;
    }

    /// <summary>번역기에 보내는 쪽 그림의 긴 변 상한 (px). 그림을 읽는 모델이 받는 크기에 맞춤 (글자는 OCR이 읽으니 그림은 화자·분위기만 보이면 됨)</summary>
    internal const int PageImageMaxSide = 1568;

    /// <summary>쪽 그림을 번역기에 보낼 JPEG(품질 85)으로 만듦. 긴 변이 <see cref="PageImageMaxSide"/>를 넘으면 줄임 (작은 쪽은 안 키움)</summary>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <returns>JPEG 바이트</returns>
    internal static byte[] PageJpeg(Mat img)
    {
        double scale = Math.Min(1.0, PageImageMaxSide / (double)Math.Max(img.Width, img.Height));
        if (scale >= 1.0) return img.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 85));
        using var small = new Mat();
        Cv2.Resize(img, small, new Size((int)Math.Round(img.Width * scale), (int)Math.Round(img.Height * scale)), 0, 0, InterpolationFlags.Area);
        return small.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 85));
    }


    /// <summary>쪽 그림을 보고 번역하는 번역기에 보내는 쪽 그림의 JPEG 품질</summary>
    internal const int ScanJpegQuality = 90;

    /// <summary>쪽 그림을 통째로 JPEG으로 만듦 (쪽 그림을 보고 번역하는 번역기용). 원고 크기 그대로 두고, 그림을 읽는 모델이 원래 크기로 받는 한도를 넘는 쪽만 그 안으로 줄임</summary>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <returns>JPEG 바이트와 그 그림의 크기</returns>
    internal static (byte[] Jpeg, int Width, int Height) ScanJpeg(Mat img)
    {
        var (width, height) = Codex.SfxCodexImages.VisionSize(img.Width, img.Height);
        var quality = new ImageEncodingParam(ImwriteFlags.JpegQuality, ScanJpegQuality);
        if (width == img.Width && height == img.Height) return (img.ImEncode(".jpg", quality), width, height);
        using var small = new Mat();
        Cv2.Resize(img, small, new Size(width, height), 0, 0, InterpolationFlags.Area);
        return (small.ImEncode(".jpg", quality), width, height);
    }


    /// <summary>쪽 그림을 보고 번역하는 번역기에 보낼 그림을 지음: 검열을 지운 쪽이면 지우기 전의 원고, 아니면 이 쪽 그림</summary>
    /// <param name="img">번역하는 쪽 그림 (검열을 지웠으면 지운 그림)</param>
    /// <param name="manuscriptPath">검열을 지우기 전의 원고 (검열을 지운 쪽만), 없으면 null</param>
    /// <returns>보낼 그림, 원고를 못 쓰면 null (못 읽음·크기가 다름 — 검열을 지운 그림을 대신 보내지 않음)</returns>
    internal static (byte[] Jpeg, int Width, int Height)? ScanOf(Mat img, string? manuscriptPath)
    {
        if (manuscriptPath == null) return ScanJpeg(img);
        using var manuscript = ReadManuscript(manuscriptPath);
        // 못 읽은 빈 그림도 크기가 달라 여기서 걸림
        return manuscript.Width == img.Width && manuscript.Height == img.Height ? ScanJpeg(manuscript) : null;
    }

    /// <summary>원고 그림을 읽음</summary>
    /// <returns>못 읽으면 빈 그림</returns>
    private static Mat ReadManuscript(string path)
    {
        try { return ImgIo.Read(path, ImreadModes.Color); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Mat(); }
    }

    /// <summary>대사 요청에 같이 보낼 옵션을 만듦: 번역 지침, 풍선 자리, 용어집, 앞 쪽 문맥, 쪽 그림</summary>
    /// <param name="recent">앞 쪽 대사 (TranslateCarryContext가 켜졌을 때만 씀)</param>
    /// <param name="boxes">풍선 상자들. 한가운데의 쪽 안 위치(0~100%)를 자리로 보냄</param>
    /// <param name="page">쪽 그림 크기</param>
    /// <param name="pageImage">쪽 그림 JPEG (TranslateSendImage가 켜졌을 때만 보냄, 기본 끔)</param>
    /// <param name="scan">쪽 그림을 보고 번역하는 번역기일 때만: 보낼 쪽 그림과 그 크기 (그림 없이 주면 블록 상자만 실음 — 더 안 묻는 작업·원고를 못 쓴 쪽)</param>
    /// <returns>대사용 번역 옵션</returns>
    internal static TranslateOptions DialogueOptions(AppSettings s, IReadOnlyList<(string Source, string Target)> glossary, IReadOnlyList<(string Source, string Translation)> recent,
        IReadOnlyList<Rect> boxes, Size page, byte[]? pageImage, (byte[]? Jpeg, int Width, int Height)? scan = null)
    {
        static int Percent(double at, int size) => size <= 0 ? 0 : Math.Clamp((int)Math.Round(at * 100 / size), 0, 100);
        return new TranslateOptions(glossary, s.TranslateCarryContext ? recent : [], Sfx: false)
        {
            Guide = new TranslateGuide(s.TranslateHonorifics, s.TranslateTone, s.TranslateNotes.Trim(), TranslateGuide.ParseCharacters(s.TranslateCharacters)),
            Places = boxes.Select(b => (Percent(b.X + b.Width / 2.0, page.Width), Percent(b.Y + b.Height / 2.0, page.Height))).ToList(),
            PageImage = s.TranslateSendImage ? pageImage : null,
            // 풍선 밖 효과음을 두는 설정이면 소리 글씨 줄을 표시하게 함
            MarkSfx = s.TranslateBubbleOnly && s.SfxMode == "Keep",
            // 쪽 그림을 보고 번역하는 번역기에만: 쪽 그림과 블록 상자
            Scan = scan?.Jpeg,
            ScanSize = scan is { } sent ? (sent.Width, sent.Height) : default,
            Boxes = scan != null ? [.. boxes] : null,
            PageSize = scan != null ? (page.Width, page.Height) : default,
        };
    }

    /// <summary>블록 하나의 글자를 지움. 번역 쪽 루프(TranslatePageAsync)에서 블록마다의 판단만 떼어 낸 것 (모델 없이 시험 가능)</summary>
    /// <remarks>① 단색 풍선이면 획만 칠함 (Solid). 흰 테를 더하기 전 마스크(textMask)로 판정해야 함 (더하면 풍선 테두리에 닿아 LaMa로 넘어감)
    /// ② 둘레에 무늬·그림이면 이 블록의 획만 textureMask에 넣고 (Texture), 아니면 창(1.15배) 안 획 전부를 lamaMask에 넣음 (Lama)
    /// ③ regenMask가 있으면 둘레에 무늬·그림인 블록의 제 획을 거기에도 넣음. 옆 블록 획이 섞이면 그 블록의 깨끗한 풍선에 무늬가 그려짐</remarks>
    /// <param name="img">쪽 그림 (아직 메우기 전)</param>
    /// <param name="textMask">지울 글의 획 마스크</param>
    /// <param name="eraseMask">지울 마스크 (획 + 흰 테, 흰 테를 여기에 더함)</param>
    /// <param name="rect">블록 상자</param>
    /// <param name="lamaMask">LaMa로 지울 자리 마스크</param>
    /// <param name="textureMask">둘레 무늬로 메울 자리 마스크 (null이면 무늬 메우기를 안 씀)</param>
    /// <param name="regenMask">SDXL로 다시 그릴 자리 마스크 (null이면 안 씀)</param>
    /// <param name="pageBlocks">이 쪽에서 감지한 블록 전부의 자리 (남의 획을 빼는 데 씀)</param>
    /// <param name="textureJobs">주면 무늬로 메울 블록의 (창, 제 구멍)을 여기에 더함 (호출자가 해제)</param>
    /// <returns>지운 방식, SDXL로 다시 그릴 만한지, 구멍 둘레의 흰·검은 비율</returns>
    internal static (EraseKind Kind, bool RegenWanted, double White, double Black) EraseBlock(Mat img, Mat textMask, Mat eraseMask, Rect rect, Mat lamaMask, Mat? textureMask, Mat? regenMask,
        IReadOnlyList<Rect> pageBlocks, List<(Rect Area, Mat Own)>? textureJobs = null)
    {
        if (BubbleSolver.TrySolidFill(img, textMask, rect)) return (EraseKind.Solid, false, 0, 0);
        var window = BubbleSolver.Enlarge(rect, 1.15, img.Width, img.Height);
        // 흰 테·갇힌 틈(이 블록의 획에 두른 것)을 지울 마스크에 더함. 테가 창(1.15배) 밖으로 나가면 구멍을 모으는 자리(roi)를 거기까지 넓힘
        // (안 넓히면 좁은 줄에서 테 바깥쪽이 지울 마스크에는 들고 구멍에는 안 들어 글 양옆에 흰 띠가 남음). 더한 것이 없는 블록(흰 풍선)은 창 그대로
        var roi = window;
        using var halo = BubbleSolver.TextHalo(img, textMask, rect, out var haloWindow, pageBlocks);
        if (halo != null)
        {
            using (var into = new Mat(eraseMask, haloWindow)) Cv2.BitwiseOr(into, halo, into);
            using var points = new Mat();
            Cv2.FindNonZero(halo, points);
            var reach = Cv2.BoundingRect(points);
            roi = (window | new Rect(reach.X + haloWindow.X, reach.Y + haloWindow.Y, reach.Width, reach.Height)) & new Rect(0, 0, img.Width, img.Height);
        }
        // 이 블록의 구멍 = 창 안의 지울 마스크 + 창 밖으로 나간 제 흰 테 (넓어진 자리의 남의 획은 안 모음)
        using var src = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.Black);
        using (var from = new Mat(eraseMask, window))
        using (var to = new Mat(src, new Rect(window.X - roi.X, window.Y - roi.Y, window.Width, window.Height)))
            from.CopyTo(to);
        if (halo != null)
        {
            var cut = haloWindow & roi;
            using var from = new Mat(halo, new Rect(cut.X - haloWindow.X, cut.Y - haloWindow.Y, cut.Width, cut.Height));
            using var to = new Mat(src, new Rect(cut.X - roi.X, cut.Y - roi.Y, cut.Width, cut.Height));
            Cv2.BitwiseOr(to, from, to);
        }
        // 구멍 둘레에 무늬·그림이 있는지 (img는 아직 메우기 전이라 원래 그림에서 잼)
        var (wanted, white, black) = BubbleSolver.RegenStats(img, eraseMask, roi, src);
        bool texture = wanted && textureMask != null;
        if (!texture)
        {
            using var dst = new Mat(lamaMask, roi);
            Cv2.BitwiseOr(dst, src, dst);
        }
        if (wanted && (textureMask != null || regenMask != null))
        {
            // 이 블록의 획만: 창 안의 마스크에서 다른 블록의 자리를 뺌 (제 자리와 겹친 부분은 제 것)
            using var keep = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.White);
            foreach (var other in pageBlocks)
            {
                if (other == rect) continue;
                var cut = other & roi;
                if (cut.Width > 0 && cut.Height > 0) keep.Rectangle(new Rect(cut.X - roi.X, cut.Y - roi.Y, cut.Width, cut.Height), Scalar.Black, -1);
            }
            var mine = rect & roi;
            if (mine.Width > 0 && mine.Height > 0) keep.Rectangle(new Rect(mine.X - roi.X, mine.Y - roi.Y, mine.Width, mine.Height), Scalar.White, -1);
            Mat? own = new Mat();
            try
            {
                Cv2.BitwiseAnd(src, keep, own);
                if (textureMask != null) { using var textureDst = new Mat(textureMask, roi); Cv2.BitwiseOr(textureDst, own, textureDst); }
                if (regenMask != null) { using var regenDst = new Mat(regenMask, roi); Cv2.BitwiseOr(regenDst, own, regenDst); }
                // 메울 일감 = 이 블록의 창과 제 구멍 (쪽 마스크를 창으로 다시 자르면 창에 걸친 옆 블록의 획이 섞임, 호출부가 해제)
                if (texture && textureJobs != null) { textureJobs.Add((roi, own)); own = null; }
            }
            finally { own?.Dispose(); }
        }
        return (texture ? EraseKind.Texture : EraseKind.Lama, wanted, white, black);
    }

    /// <summary>그대로 둘 블록의 획을 지울 글의 획 마스크에서 비움. 지울 블록의 자리와 겹친 부분은 남김 (사용자 결정)</summary>
    /// <remarks>안 비우면 그대로 둘 효과음이 옆 블록의 지우기 창(1.15배)에 걸려 지워지고, 풍선 옆 효과음 획 때문에 깨끗한 풍선도 LaMa로 넘어감 (단색 판정 창 1.7배)
    /// 어느 블록에도 안 든 획은 안 건드림</remarks>
    /// <param name="strokes">지울 글의 획 마스크 (직접 고침)</param>
    /// <param name="keptAsIs">그대로 둘 블록의 자리 (풍선 밖 효과음·못 옮긴 효과음·갈라낸 손글씨 획)</param>
    /// <param name="erased">지울 블록의 자리</param>
    internal static void ProtectStrokes(Mat strokes, IReadOnlyList<Rect> keptAsIs, IReadOnlyList<Rect> erased)
    {
        if (keptAsIs.Count == 0) return;
        var bounds = new Rect(0, 0, strokes.Width, strokes.Height);
        using var clear = new Mat(strokes.Rows, strokes.Cols, MatType.CV_8UC1, Scalar.Black);
        foreach (var r in keptAsIs) { var c = r & bounds; if (c.Width > 0 && c.Height > 0) clear.Rectangle(c, Scalar.White, -1); }
        foreach (var r in erased) { var c = r & bounds; if (c.Width > 0 && c.Height > 0) clear.Rectangle(c, Scalar.Black, -1); }
        strokes.SetTo(Scalar.Black, clear);
    }

    /// <summary>지울 블록의 글이 든 상자들을 구함: 감지기 상자 중 넓이의 절반 넘게 블록 안에 든 것이 둘 이상이면 그 상자들, 아니면 블록 자신</summary>
    /// <remarks>엇갈린 두 기둥을 합친 블록(<see cref="BubbleSplitter.MergeSiblings"/>)은 감싼 상자에 빈 모서리가 생기고 거기 든 획은 이 블록의 글이 아님 (<see cref="BubbleSolver.DropUnownedStrokes"/>).
    /// 풍선 나누기 조각(Split)은 글을 다 못 덮어서 안 씀</remarks>
    /// <param name="block">지울 블록의 자리</param>
    /// <param name="detected">감지기가 낸 상자들</param>
    /// <returns>블록의 글이 든 상자들</returns>
    internal static IReadOnlyList<Rect> OwnBoxes(Rect block, IReadOnlyList<Rect> detected)
    {
        var inside = detected.Where(d => d.Width > 0 && d.Height > 0 && (long)(d & block).Width * (d & block).Height * 2 > (long)d.Width * d.Height).ToList();
        return inside.Count >= 2 ? inside : [block];
    }

    /// <summary>무늬 메우기 일감 목록. 해제하면 든 마스크도 같이 해제</summary>
    private sealed class OwnedMasks : List<(Rect Area, Mat Own)>, IDisposable
    {
        /// <summary>든 마스크를 해제하고 목록을 비움</summary>
        public void Dispose() { foreach (var (_, own) in this) own.Dispose(); Clear(); }
    }

    /// <summary>지울 글의 획 마스크를 만듦 (감지기 마스크의 사본, 원래 마스크는 글자 색을 재는 데 그대로 둠)</summary>
    /// <remarks>① 그대로 둘 블록의 획 비움 (<see cref="ProtectStrokes"/>) ② 어느 지울 블록의 것도 아닌 획 비움 (<see cref="BubbleSolver.DropUnownedStrokes"/>, 상자로 안 잡힌 효과음이 대사 창에 걸려 지워지는 것 방지)
    /// ③ 상자마다 놓친 획 더함 (<see cref="BubbleSolver.AddMissedStrokes"/>, 상자 안에 그림이 섞이면 손 안 댐). 단색 판정·흰 테·메우기·LaMa 마스크가 전부 이것을 봄
    /// ②③은 보너스라 실패하면 그 단계(③은 그 블록)만 건너뜀</remarks>
    /// <param name="textMask">감지기 글자 마스크</param>
    /// <param name="keptAsIs">그대로 둘 블록의 자리</param>
    /// <param name="erased">지울 블록의 자리</param>
    /// <param name="parts">지울 블록마다 제 글의 상자들 (<see cref="OwnBoxes"/>), null이면 블록 자신</param>
    /// <returns>지울 글의 획 마스크 (호출자가 해제)</returns>
    internal static Mat PrepareStrokes(Mat img, Mat textMask, IReadOnlyList<Rect> keptAsIs, IReadOnlyList<Rect> erased, IReadOnlyList<IReadOnlyList<Rect>>? parts = null)
    {
        var strokes = textMask.Clone();
        try
        {
            ProtectStrokes(strokes, keptAsIs, erased);
            var boxes = parts ?? erased.Select(r => (IReadOnlyList<Rect>)[r]).ToList();
            try { BubbleSolver.DropUnownedStrokes(strokes, boxes); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
            // 놓친 획은 제 글의 상자 안에서만 찾음 (감싼 상자로 찾으면 방금 비운 효과음이 다시 들어옴)
            foreach (var box in boxes.SelectMany(own => own))
            {
                try { BubbleSolver.AddMissedStrokes(img, strokes, box); }
                catch (Exception ex) when (ex is not OperationCanceledException) { }
            }
            return strokes;
        }
        catch { strokes.Dispose(); throw; }
    }

    /// <summary>무늬 메우기(<see cref="TextureFill.FillAll"/>)를 돌리고 못 메운 일감의 제 구멍만 LaMa 마스크에 넘김 (옆 블록의 획은 그 블록 일감이 맡음)</summary>
    /// <remarks>regenMask를 주면 되풀이 무늬를 격자로 이은 일감의 구멍은 거기서 뺌 (이미 둘레와 똑같아서 SDXL이 점·얼룩만 얹음)
    /// shift-map으로 베껴 메운 자리(어긋난 조각이 남음)와 LaMa로 넘긴 자리는 그대로 다시 그림</remarks>
    /// <param name="jobs">메울 일감 (창, 제 구멍)</param>
    /// <param name="avoid">무늬 재료에서 뺄 획 마스크</param>
    /// <param name="lamaMask">못 메운 구멍을 더할 LaMa 마스크</param>
    /// <param name="tag">진단 덤프 파일 이름 앞머리</param>
    /// <param name="regenMask">SDXL로 다시 그릴 자리 마스크 (null이면 안 건드림)</param>
    /// <returns>HandedOver = LaMa로 넘긴 것이 있는지, KeptOutOfRegen = 다시 그릴 자리에서 뺀 일감 수</returns>
    internal static (bool HandedOver, int KeptOutOfRegen) FillTextures(Mat img, IReadOnlyList<(Rect Area, Mat Own)> jobs, Mat avoid, Mat lamaMask, CancellationToken ct = default, string? tag = null,
        Mat? regenMask = null)
    {
        var filled = TextureFill.FillAll(img, jobs, avoid, out var byLattice, ct, tag);
        bool handedOver = false;
        int kept = 0;
        for (int k = 0; k < jobs.Count; k++)
        {
            if (filled[k])
            {
                if (byLattice[k] && regenMask != null)
                {
                    using var regenDst = new Mat(regenMask, jobs[k].Area);
                    regenDst.SetTo(Scalar.Black, jobs[k].Own);
                    kept++;
                }
                continue;
            }
            using var dst = new Mat(lamaMask, jobs[k].Area);
            Cv2.BitwiseOr(dst, jobs[k].Own, dst);
            handedOver = true;
        }
        return (handedOver, kept);
    }

    /// <summary>번역하고 검증함 (TranslationCheck: 목표 언어 글자가 없거나 원문 글자가 남거나 효과음이 길면 거부)</summary>
    /// <remarks>걸린 줄만 LLM에 한 번 더 묻고 (Google·DeepL은 같은 답이 와서 안 물음), 그래도 걸리면 Google로 메움.
    /// 끝내 못 옮긴 줄은 대사면 처음 답 그대로 (비면 "", 호출부가 원문으로 둠), 효과음이면 "" (호출부가 지우지도 덮지도 않음)</remarks>
    /// <param name="opts">번역 옵션 (Sfx면 효과음 검증)</param>
    /// <param name="fallback">못 옮긴 줄을 메울 번역기 (null이면 Google, 시험은 가짜를 넣음)</param>
    /// <param name="marks">줄별 확인 표시(ReviewMark)를 채울 배열</param>
    /// <returns>texts와 같은 순서의 번역문</returns>
    internal static async Task<string[]> TranslateCheckedAsync(ITranslator translator, IReadOnlyList<string> texts, TranslateOptions opts, string sourceLang, string targetLang,
        CancellationToken ct, ITranslator? fallback = null, string[]? marks = null, bool[]? sfxTags = null)
    {
        var tagged = new bool[texts.Count];
        // 효과음 표시를 부탁했으면 답 앞의 표시를 떼고 줄마다 적어 둠
        string Answer(IReadOnlyList<string> answers, int i, out bool tag)
        {
            var a = i < answers.Count ? answers[i] ?? "" : "";
            tag = false;
            return opts.MarkSfx ? LlmTranslator.StripSfxTag(a, out tag) : a;
        }
        var first = await translator.TranslateAsync(texts, sourceLang, targetLang, opts, ct);
        // 대사를 ChatGPT로 번역하는 번역기가 감싼 번역기에 넘긴 요청이면, 뒤의 걸음(다시 묻기·Google 메우기)은 감싼 번역기만 쓸 때와 같게 함
        if (translator is ChatGptTranslator chat && first is not ChatGptTranslator.ByChatGpt) translator = chat.Inner;
        var result = texts.Select((_, i) => Answer(first, i, out tagged[i])).ToArray();
        bool Ok(int i, string tr) => TranslationCheck.IsAcceptable(PolishTranslation(tr, targetLang), targetLang, opts.Sfx, texts[i]);
        void Mark(int i, string mark) { if (marks != null && i < marks.Length) marks[i] = mark; }
        var bad = Enumerable.Range(0, texts.Count).Where(i => !Ok(i, result[i])).ToList();
        if (bad.Count > 0 && translator.AnswersVary)
        {
            // 걸린 줄만 떼어 다시 물으면 문맥이 없어 이어지는 문장의 끝 조각을 엉뚱하게 옮김
            // 쪽 전체를 같은 옵션으로 다시 묻고 걸린 줄의 답만 바꿈 (통과한 줄은 처음 답 그대로, 다시 온 답이 더 나은지는 모름)
            var again = await translator.TranslateAsync(texts, sourceLang, targetLang, opts, ct);
            foreach (int i in bad)
            {
                var a = Answer(again, i, out bool tag);
                // 다시 온 답이 통과하면 그 답과 그 답의 표시를 씀
                if (i < again.Count && Ok(i, a)) { result[i] = a; tagged[i] = tag; }
            }
            bad = bad.Where(i => !Ok(i, result[i])).ToList();
        }
        if (bad.Count > 0 && translator is not GoogleTranslator)   // Google의 답이 걸린 줄을 Google로 다시 메울 순 없음
        {
            try
            {
                var fb = await (fallback ?? new GoogleTranslator()).TranslateAsync(bad.Select(i => texts[i]).ToList(), sourceLang, targetLang, opts, ct);
                for (int k = 0; k < bad.Count; k++)
                    if (k < fb.Count && Ok(bad[k], fb[k] ?? "")) { result[bad[k]] = fb[k]; Mark(bad[k], ReviewMark.Filled); }   // 고른 번역기의 글이 아니라 확인할 줄로 남김
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { }   // Google 오류 → 처음 답으로 둠 (아래에서 '못 옮김'으로 표시됨)
            bad = bad.Where(i => !Ok(i, result[i])).ToList();
        }
        foreach (var i in bad) Mark(i, ReviewMark.Failed);   // 끝까지 걸린 줄 (걸린 답이 그대로 감)
        if (opts.Sfx) foreach (var i in bad) result[i] = "";   // 못 옮긴 효과음은 지우지도 덮지도 않음
        if (sfxTags != null) for (int i = 0; i < texts.Count && i < sfxTags.Length; i++) sfxTags[i] = tagged[i];
        return result;
    }

    /// <summary><see cref="TameRunaway"/>의 상한: 번역문 길이는 원문의 RunawayRatio배(짧은 원문은 RunawayMinChars자까지), 같은 글자는 MaxRepeat번까지 이어짐</summary>
    /// <remarks>한국어는 일본어보다 글자 수가 비슷하거나 적어서 4배면 정상 번역은 안 걸림</remarks>
    internal const int RunawayRatio = 4, RunawayMinChars = 60, MaxRepeat = 8;

    /// <summary>폭주한 번역문을 억제함. 상한 안이면 그대로 두고, 넘으면 같은 글자 이어짐을 접고, 그래도 길면 상한에서 자름 (서로게이트 쌍은 안 가름)</summary>
    /// <remarks>LLM이 늘인 소리를 되풀이하다 토큰 상한까지 채우면 수만 자가 옴. GDI+ 글 API 한계(32K자)를 넘어 식자가 던지고 풍선에도 안 들어감
    /// 식자기도 따로 길이를 막음 (TextRenderer.MaxTextChars, 다른 길로 온 글 때문에)</remarks>
    /// <param name="source">원문 (상한 계산용)</param>
    /// <returns>억제한 번역문</returns>
    internal static string TameRunaway(string tr, string source)
    {
        int limit = Math.Max(RunawayMinChars, RunawayRatio * source.Length);
        if (tr.Length <= limit) return tr;
        var sb = new System.Text.StringBuilder(limit);
        int run = 0;
        for (int i = 0; i < tr.Length; i++)
        {
            run = i > 0 && tr[i] == tr[i - 1] ? run + 1 : 1;
            if (run <= MaxRepeat) sb.Append(tr[i]);
        }
        if (sb.Length > limit) sb.Length = char.IsHighSurrogate(sb[limit - 1]) ? limit - 1 : limit;
        return sb.ToString();
    }

    /// <summary>원문이 효과음·늘인 소리처럼 생겼는지. 풍선 밖 판정과 같이 써서 번역에서 뺌 (TranslateBubbleOnly)</summary>
    /// <remarks>한자가 있으면 대사. 문장부호가 있고 알맹이(채움 글자를 빼고 같은 글자 되풀이를 접은 것)가 둘 이상이면 대사
    /// 같은 글자가 셋 넘게 이어지면 효과음, 그 밖에 문장부호가 있으면 대사, 알맹이가 한 글자 이하면 효과음 ("あ"·"ぐっっ"), 나머지는 대사
    /// 한국어·영어 한 음절 대사("네"·"I")가 걸리므로 알맹이 규칙은 가나 글에만 씀 (채움 글자 표가 일본어 것). 근거 수치는 notes/translate-letter.md</remarks>
    /// <returns>효과음 꼴이면 true</returns>
    public static bool LooksLikeSfx(string source)
    {
        var s = source.Trim();
        if (s.Length == 0) return true;
        bool kana = false;
        foreach (var ch in s)
        {
            if (IsKanji(ch)) return false;   // 한자 = 대사
            kana |= IsKana(ch);
        }
        // 알맹이: 채움 글자를 빼고 이어진 같은 글자는 하나로 ("いやだあああ！" → 'いやだ')
        var core = new System.Text.StringBuilder();
        foreach (var ch in s)
            if (!SfxFiller.Contains(ch) && (core.Length == 0 || core[^1] != ch)) core.Append(ch);
        bool marks = s.IndexOfAny(SentenceMarks) >= 0;
        if (marks && core.Length >= 2) return false;   // 늘인 소리가 섞여도 말이 있는 대사
        int run = 1;
        for (int i = 1; i < s.Length; i++)
        {
            run = s[i] == s[i - 1] && Array.IndexOf(RunBreakers, s[i]) < 0 ? run + 1 : 1;   // "..."·"……"는 되풀이가 아니다
            if (run >= 3) return true;   // "あああ"·"はーーー" 같은 꼴
        }
        if (marks) return false;
        return kana && core.Length <= 1;
    }


    /// <summary>큰 글자의 바닥 (px). 작은 그림에서 보통 글이 큰 글자가 안 되게</summary>
    internal const double DisplayMinPx = 40;
    /// <summary>큰 글자 = 쪽 짧은 변의 이 비율 이상</summary>
    internal const double DisplayShare = 0.04;
    /// <summary>아주 큰 글자 = 쪽 짧은 변의 이 비율 이상</summary>
    internal const double GiantShare = 0.10;
    /// <summary>글자 크기가 이보다 작으면 읽기 엔진이 지어낸 글</summary>
    internal const double MisreadMaxPx = 12;

    /// <summary>번역도 지우기도 안 할 블록을 고름 (제목 로고 조각·지어낸 글)</summary>
    /// <remarks>로고는 조각마다 옮겨져 반쪽 번역이 됨 (사용자 결정).
    /// 한자만인 큰 글자 조각을 줄로 묶고 풍선 밖 씨앗이 있는 줄만 그대로 둠</remarks>
    /// <param name="blocks">읽은 블록과 글</param>
    /// <param name="width">쪽 너비</param>
    /// <param name="height">쪽 높이</param>
    /// <param name="titles">제목 규칙을 쓸지</param>
    /// <param name="inBubble">블록 차례 → 풍선 안인지 (없으면 다 풍선 밖)</param>
    /// <param name="patterns">무늬를 글로 읽은 블록도 그대로 둘지 (<see cref="LooksLikePattern"/> — 일본어 원고는 재 본 자료가 없어 안 봄)</param>
    /// <returns>블록마다 그대로 둘지</returns>
    internal static bool[] KeepAsDrawn(IReadOnlyList<(DetectedBlock Box, string Text)> blocks, int width, int height, bool titles, Func<int, bool>? inBubble = null,
        bool patterns = false)
    {
        var lines = new TitleGroups.KanjiLines(blocks, width, height);
        // 상자에 견줘 글이 너무 많으면 지어낸 글
        var keep = lines.Glyph.Select(g => g < MisreadMaxPx).ToArray();
        if (patterns)
            for (int i = 0; i < keep.Length; i++) keep[i] |= LooksLikePattern(blocks[i].Text);
        if (!titles) return keep;
        // 제목 줄 = 풍선 밖 씨앗이 있는 줄, 그 조각은 다 그대로
        var seeded = lines.Seeded(inBubble);
        for (int i = 0; i < keep.Length; i++) keep[i] |= seeded[i];
        return keep;
    }

    /// <summary>무늬를 글로 읽은 것인지 — 한자·가나가 두 글자 이하 토막 셋 이상으로 흩어지고, 그 사이에 꾸밈 기호가 두 가지 이상이거나 꾸밈 기호와 낱 라틴 글자가 같이 낌</summary>
    /// <remarks>소품의 되풀이 무늬에 글자 감지가 상자를 내면 읽기 엔진이 기호와 낱글자를 섞어 읽음.
    /// 느낌표류·하트·점·괄호·숫자·가림 동그라미는 대사에도 나와 없는 셈 치고, 가린 글자 표시 한 가지(＊)만 낀 대사는 안 걸림</remarks>
    internal static bool LooksLikePattern(string text)
    {
        var hard = text.Where(c => !char.IsWhiteSpace(c) && !char.IsDigit(c) && !PatternSoft.Contains(c)).ToArray();
        int runs = 0, longest = 0, run = 0, latin = 0;
        var deco = new HashSet<char>();
        for (int i = 0; i < hard.Length; i++)
        {
            char c = hard[i];
            if (IsKanji(c) || IsKana(c))
            {
                if (++run == 1) runs++;
                longest = Math.Max(longest, run);
                continue;
            }
            run = 0;
            // 낱 라틴 글자 (양옆이 라틴이 아님) · 꾸밈 기호
            if (char.IsAsciiLetter(c)) latin += (i > 0 && char.IsAsciiLetter(hard[i - 1])) || (i + 1 < hard.Length && char.IsAsciiLetter(hard[i + 1])) ? 0 : 1;
            else if (!char.IsLetterOrDigit(c)) deco.Add(c);
        }
        return runs >= 3 && longest <= 2 && (deco.Count >= 2 || (deco.Count >= 1 && latin >= 1));
    }

    /// <summary>무늬 판정에서 없는 셈 치는 글자 (대사에도 나오는 문장부호·하트·늘임표·괄호·가림 동그라미). 원본 언어 가리기(SourceLanguage)도 같이 씀</summary>
    internal const string PatternSoft = "…‥・･、。，．,.!?！？~〜～♡♥❤♪♫ー「」『』【】（）()○〇●";

    /// <summary>입력: 제목 묶음·부른 쪽이 고른 것·읽은 블록 수 / 반환: 읽은 블록마다 고른 묶음의 구성원인지</summary>
    internal static bool[] TitleKeepMask(PageTitles titles, TitleKeep keep, int readCount)
    {
        var mask = new bool[readCount];
        foreach (var g in titles.Groups)
            if (keep.GroupIds.Contains(g.Id))
                foreach (int k in g.Members) mask[k] = true;
        return mask;
    }

    /// <summary>입력: 부른 쪽이 고른 것·쪽 크기 / 반환: 끝난 제목 자리 (쪽 px — 효과음 자리와 같은 셈), 없으면 null</summary>
    internal static IReadOnlyList<Rect2d>? KeepRegionsPx(TitleKeep keep, int w, int h) => keep.Regions.Count == 0 ? null : SfxRegionsPx(keep.Regions, w, h);

    /// <summary>입력: 블록 자리·원문·끝난 제목 자리(쪽 px, 없으면 null)·부른 쪽이 고른 것 / 반환: 끝난 자리에 덮인 블록인지 (창에서 보낸 결과가 숨긴 대사는 아님 — 번역해 다시 숨김)</summary>
    internal static bool UnderFinished(Rect rect, string text, IReadOnlyList<Rect2d>? keepPx, TitleKeep keep) =>
        keepPx != null && UnderSfx(rect, keepPx) && keep.Hidden?.Invoke(rect, text) != true;

    /// <summary>읽은 블록 하나의 앞 갈래 — 차례대로 보고 처음 걸린 것</summary>
    /// <param name="rect">블록 상자 (쪽 px)</param>
    /// <param name="text">읽은 글</param>
    /// <param name="only">다룰 자리, 쪽 전체면 null</param>
    /// <param name="chosen">보낼 제목 묶음의 구성원인지</param>
    /// <param name="member">찾은 제목 묶음의 구성원인지 (고르지 않은 묶음도)</param>
    /// <param name="keepPx">끝난 제목 자리 (쪽 px), 없으면 null</param>
    /// <param name="keep">고른 것 (창에서 숨긴 대사를 가림)</param>
    /// <param name="asDrawn">그대로 둘 글인지 (<see cref="KeepAsDrawn"/>)</param>
    /// <param name="sfxPx">효과음 자리 (쪽 px), 효과음 흐름이 아니면 null</param>
    /// <param name="inBubble">블록 자리가 풍선 안인지 (끝난 제목 자리 아래의 묶음 밖 블록만 물음)</param>
    /// <returns>걸린 갈래, 아무것도 안 걸리면 Translate (풍선·효과음 판정으로)</returns>
    internal static BlockFate ClassifyBlock(Rect rect, string text, IReadOnlyList<Rect>? only, bool chosen, bool member, IReadOnlyList<Rect2d>? keepPx, TitleKeep keep,
        bool asDrawn, IReadOnlyList<Rect2d>? sfxPx, Func<Rect, bool> inBubble)
    {
        // 정해 준 자리 밖의 글은 그대로 둠 (번역본에서 이미 가져온 글 등)
        if (only != null && !InAny(rect, only)) return BlockFate.Elsewhere;
        // 보낼 제목 묶음·끝난 제목 자리의 글은 원문 그대로 (번역·지우기 안 함)
        // 끝난 자리 아래여도 묶음 밖의 풍선 안 글은 대사라 번역함 (묶음 구성원은 제목 조각이라 안 물음)
        if (chosen || (UnderFinished(rect, text, keepPx, keep) && (member || !inBubble(rect)))) return BlockFate.Title;
        // 통째로 비켜 둔 제목 쪽은 나머지 글도 전부 원문 그대로 (사용자 결정)
        if (keep.WholePage) return BlockFate.TitlePage;
        // 제목 로고 조각·지어낸 글은 그대로 둠
        if (asDrawn) return BlockFate.AsDrawn;
        // 효과음 자리와 겹친 블록은 원문 그대로 (번역·지우기·식자 안 함, 사용자 결정)
        if (sfxPx != null && UnderSfx(rect, sfxPx)) return BlockFate.SfxArea;
        return BlockFate.Translate;
    }

    /// <summary>읽은 블록마다 앞 갈래를 정함 (<see cref="ClassifyBlock"/>)</summary>
    /// <param name="read">읽은 블록</param>
    /// <param name="only">다룰 자리, 쪽 전체면 null</param>
    /// <param name="titles">찾은 제목 묶음, 고르는 함수가 없던 쪽은 null</param>
    /// <param name="keep">고른 것</param>
    /// <param name="asDrawn">블록마다 그대로 둘 글인지 (<see cref="KeepAsDrawn"/>)</param>
    /// <param name="sfxPx">효과음 자리 (쪽 px), 효과음 흐름이 아니면 null</param>
    /// <param name="inBubble">블록 자리가 풍선 안인지</param>
    /// <returns>블록마다 걸린 갈래 (블록 차례)</returns>
    internal static BlockFate[] ClassifyBlocks(IReadOnlyList<(DetectedBlock Box, string Text)> read, IReadOnlyList<Rect>? only, PageTitles? titles, TitleKeep keep,
        IReadOnlyList<bool> asDrawn, IReadOnlyList<Rect2d>? sfxPx, Func<Rect, bool> inBubble)
    {
        var chosen = titles == null ? new bool[read.Count] : TitleKeepMask(titles, keep, read.Count);
        var members = titles?.Groups.SelectMany(g => g.Members).ToHashSet() ?? [];
        var keepPx = titles == null ? null : KeepRegionsPx(keep, titles.Width, titles.Height);
        return [.. read.Select((r, k) => ClassifyBlock(new Rect(r.Box.X1, r.Box.Y1, r.Box.X2 - r.Box.X1, r.Box.Y2 - r.Box.Y1), r.Text,
            only, chosen[k], members.Contains(k), keepPx, keep, asDrawn[k], sfxPx, inBubble))];
    }

    /// <summary>입력: 제목 묶음·부른 쪽이 고른 것 / 반환: 늦은 단계에 알릴 비켜 둔 자리 — 고른 묶음 상자 + 끝난 제목 자리를 바깥쪽으로 덮는 px 상자</summary>
    internal static List<Rect> KeptTitleAreas(PageTitles titles, TitleKeep keep)
    {
        var areas = titles.Groups.Where(g => keep.GroupIds.Contains(g.Id)).Select(g => g.Box).ToList();
        if (KeepRegionsPx(keep, titles.Width, titles.Height) is { } px)
            foreach (var r in px)
            {
                int x1 = (int)Math.Floor(r.X), y1 = (int)Math.Floor(r.Y);
                areas.Add(new Rect(x1, y1, (int)Math.Ceiling(r.X + r.Width) - x1, (int)Math.Ceiling(r.Y + r.Height) - y1));
            }
        return areas;
    }

    /// <summary>늦은 단계가 아는 자리 — 늦은 단계가 비켜 둔 제목을 다시 찾아 번역하지 않게 그 자리도 넣음</summary>
    /// <param name="pageRects">나누고 합친 블록 자리</param>
    /// <param name="detected">감지기 상자 그대로</param>
    /// <param name="titles">찾은 제목 묶음, 고르는 함수가 없던 쪽은 null</param>
    /// <param name="keep">고른 것</param>
    /// <returns>블록 자리, 감지기 상자, 비켜 둔 제목 자리 (<see cref="KeptTitleAreas"/>)</returns>
    internal static List<Rect> LateKnown(IReadOnlyList<Rect> pageRects, IReadOnlyList<Rect> detected, PageTitles? titles, TitleKeep keep)
    {
        List<Rect> known = [.. pageRects, .. detected];
        if (titles != null) known.AddRange(KeptTitleAreas(titles, keep));
        return known;
    }

    /// <summary>입력: 제목 묶음·부른 쪽이 고른 것·빠진 블록 / 반환: 그대로 둘 빠진 블록의 자리 — 고른 묶음의 Extras와 끝난 제목 자리에 덮인 것 (구성원과 같은 덮임 규칙)</summary>
    internal static List<Rect> KeptRejected(PageTitles titles, TitleKeep keep, IReadOnlyList<(DetectedBlock Box, string Text)> rejected)
    {
        var extras = titles.Groups.Where(g => keep.GroupIds.Contains(g.Id)).SelectMany(g => g.Extras).ToHashSet();
        var px = KeepRegionsPx(keep, titles.Width, titles.Height);
        var kept = new List<Rect>();
        for (int j = 0; j < rejected.Count; j++)
        {
            var b = rejected[j].Box;
            var rect = new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1);
            if (extras.Contains(j) || (px != null && UnderSfx(rect, px))) kept.Add(rect);
        }
        return kept;
    }

    /// <summary>원문 그대로 둘 자리 (옆 블록의 지우기 창에 획이 안 걸리게 마스크에서 뺌)</summary>
    /// <param name="read">읽은 블록</param>
    /// <param name="fates">블록마다 정한 갈래</param>
    /// <param name="titles">찾은 제목 묶음, 고르는 함수가 없던 쪽은 null</param>
    /// <param name="keep">고른 것</param>
    /// <param name="rejected">원문 언어가 아니라 빠진 블록</param>
    /// <returns>고른 묶음·끝난 자리의 빠진 블록 자리 (<see cref="KeptRejected"/>) 뒤에 번역하지 않는 읽은 블록 자리 (블록 차례)</returns>
    internal static List<Rect> KeptPlaces(IReadOnlyList<(DetectedBlock Box, string Text)> read, IReadOnlyList<BlockFate> fates, PageTitles? titles, TitleKeep keep,
        IReadOnlyList<(DetectedBlock Box, string Text)> rejected)
    {
        var places = titles == null ? [] : KeptRejected(titles, keep, rejected);
        for (int k = 0; k < read.Count; k++)
        {
            if (fates[k] == BlockFate.Translate) continue;
            var b = read[k].Box;
            places.Add(new Rect(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1));
        }
        return places;
    }

    /// <summary>입력: 제목 묶음·고른 것·읽은 블록과 고리가 정한 갈래 (블록마다)·빠진 블록 / 반환: 러너에 돌려줄 제목·그림 속 글 후보</summary>
    /// <remarks>그림 속 글은 어느 묶음에도 안 든 블록만, 빈 글·지어낸 글은 뺌</remarks>
    /// <param name="patterns">무늬를 글로 읽은 블록도 후보에서 뺄지 (KeepAsDrawn에 준 값과 같게)</param>
    internal static PageTexts TextsOf(PageTitles titles, TitleKeep keep, IReadOnlyList<(DetectedBlock Box, string Text)> read, IReadOnlyList<BlockFate> fates,
        IReadOnlyList<(DetectedBlock Box, string Text)> rejected, bool patterns = false)
    {
        var members = titles.Groups.SelectMany(g => g.Members).ToHashSet();
        var extras = titles.Groups.SelectMany(g => g.Extras).ToHashSet();
        var finished = KeepRegionsPx(keep, titles.Width, titles.Height);
        // 글이 있고 지어낸 글이 아닌지 (무늬를 가릴 때는 무늬를 읽은 글도 뺌)
        bool Readable((DetectedBlock Box, string Text) b) =>
            !string.IsNullOrWhiteSpace(b.Text) && TitleGroups.GlyphPx(b.Box, b.Text) >= MisreadMaxPx && !(patterns && LooksLikePattern(b.Text));
        static Rect RectOf(DetectedBlock b) => new(b.X1, b.Y1, b.X2 - b.X1, b.Y2 - b.Y1);
        static ArtBlock Art((DetectedBlock Box, string Text) b, string reason) => new(RectOf(b.Box), b.Text, reason);
        // 후보가 되는 갈래의 까닭: 그대로 둔 글·통째로 비켜 둔 제목 쪽의 글·풍선 밖 효과음 꼴로 빠진 글만
        static string? Reason(BlockFate fate) => fate switch { BlockFate.AsDrawn or BlockFate.TitlePage => ArtBlock.TitleKept, BlockFate.Drop => ArtBlock.Drop, _ => null };
        var art = new List<ArtBlock>();
        // 읽은 블록 — 효과음 꼴로 빠진 손글씨 획은 뺌
        for (int k = 0; k < read.Count; k++)
            if (Reason(fates[k]) is { } reason && !members.Contains(k) && Readable(read[k]) && !(reason == ArtBlock.Drop && read[k].Box.HandLettered))
                art.Add(Art(read[k], reason));
        // 원문 언어가 아니라 빠진 블록 — 손글씨 획·글자 없는 잡음·끝난 자리에 덮인 것은 뺌
        for (int j = 0; j < rejected.Count; j++)
            if (!extras.Contains(j) && !rejected[j].Box.HandLettered && rejected[j].Text.Any(char.IsLetter) && Readable(rejected[j])
                && !(finished != null && UnderSfx(RectOf(rejected[j].Box), finished)))
                art.Add(Art(rejected[j], ArtBlock.NotSource));
        return new PageTexts(titles, [.. titles.Groups.Where(g => keep.GroupIds.Contains(g.Id)).Select(g => g.Id)], art);
    }


    /// <summary>되돌릴 블록 상자 둘레 여백 (px). 흰 테·LaMa 번짐까지</summary>
    private const int RestorePad = 24;

    /// <summary>원문으로 둘 블록의 지운 자리를 지우기 전 픽셀로 되돌림</summary>
    /// <remarks>식자할 다른 블록 상자는 안 건드림 (옆 원문이 되살아나지 않게). 다시 그릴 마스크에서도 뺌</remarks>
    /// <param name="img">글자를 지운 그림 (제자리에서 고침)</param>
    /// <param name="original">지우기 전 그림</param>
    /// <param name="keep">되돌릴 블록 상자</param>
    /// <param name="others">식자할 블록 상자 (지운 그대로 둠)</param>
    /// <param name="regenMask">다시 그릴 자리 마스크, 없으면 null</param>
    internal static void RestoreDrawn(Mat img, Mat original, IReadOnlyList<Rect> keep, IReadOnlyList<Rect> others, Mat? regenMask)
    {
        var page = new Rect(0, 0, img.Width, img.Height);
        static Rect Grow(Rect r, int d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);
        foreach (var box in keep)
        {
            var roi = Grow(box, RestorePad).Intersect(page);
            if (roi.Width <= 0 || roi.Height <= 0) continue;
            // 되돌릴 곳 = 여백 안 - 다른 블록 상자 (식자될 자리라 뺌)
            using var area = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.White);
            foreach (var o in others)
            {
                var ex = Grow(o, 4).Intersect(roi);
                if (ex.Width > 0 && ex.Height > 0) Cv2.Rectangle(area, new Rect(ex.X - roi.X, ex.Y - roi.Y, ex.Width, ex.Height), Scalar.Black, -1);
            }
            using var now = new Mat(img, roi);
            using var was = new Mat(original, roi);
            // 바뀐 픽셀만
            using var diff = new Mat();
            Cv2.Absdiff(now, was, diff);
            using var same = new Mat();
            Cv2.InRange(diff, Scalar.All(0), Scalar.All(0), same);
            using var changed = new Mat();
            Cv2.BitwiseNot(same, changed);
            Cv2.BitwiseAnd(changed, area, changed);
            was.CopyTo(now, changed);
            if (regenMask != null)
                using (var rm = new Mat(regenMask, roi)) rm.SetTo(Scalar.Black, area);
        }
    }

    /// <summary>늦은 블록을 다 버리고 늦은 블록 없는 그림으로 돌아감</summary>
    /// <remarks>목소리 꼴 블록은 본 단계에서 지워져 다시 그릴 자리에도 들어 있음 — 원문으로 돌아간 자리를 거기서도 뺌 (안 빼면 원문 위에 그림이 그려짐)</remarks>
    /// <param name="today">늦은 블록 없는 그림, 못 지었으면 null</param>
    /// <param name="voiced">원문으로 돌아갈 목소리 꼴 블록의 상자</param>
    /// <param name="lettered">식자할 블록의 상자</param>
    /// <param name="regenMask">다시 그릴 자리 마스크, 없으면 null</param>
    internal static void DropLate(Mat img, Mat? today, Mat? original, IReadOnlyList<Rect> voiced, IReadOnlyList<Rect> lettered, Mat? regenMask)
    {
        today?.CopyTo(img);
        if (voiced.Count > 0) RestoreDrawn(img, original!, voiced, lettered, regenMask);
    }

    /// <summary>효과음으로 표시된 줄을 원문으로 둘 만한지 봄</summary>
    /// <remarks>큰 글자이고 하트가 없을 때만 (풍선 속 대사에 일본어가 남지 않게)</remarks>
    /// <param name="text">읽은 글</param>
    /// <param name="box">블록 상자</param>
    /// <param name="width">쪽 너비</param>
    /// <param name="height">쪽 높이</param>
    /// <param name="anySize">크기를 안 봄 (번역기에 맡긴 글)</param>
    /// <returns>원문으로 둘 만하면 true</returns>
    internal static bool KeepsMarkedSfx(string text, Rect box, int width, int height, bool anySize = false)
    {
        // 하트가 든 글은 신음·대사
        if (text.IndexOfAny(['♡', '♥', '❤']) >= 0) return false;
        if (anySize) return true;
        double glyph = Math.Sqrt((double)box.Width * box.Height / Math.Max(1, text.Count(c => !char.IsWhiteSpace(c))));
        return glyph >= Math.Max(DisplayMinPx, Math.Min(width, height) * DisplayShare);
    }

    /// <summary>한자(CJK 통합 한자 + 확장 A)인지. <see cref="LooksLikeSource"/>와 같은 범위</summary>
    private static bool IsKanji(char ch) => ch is (>= '一' and <= '鿿') or (>= '㐀' and <= '䶿');
    /// <summary>가나(히라가나·가타카나·반각 가타카나)인지</summary>
    private static bool IsKana(char ch) => ch is (>= 'ぁ' and <= 'ヿ') or (>= 'ｦ' and <= 'ﾟ');

    /// <summary>문장부호 (있으면 대사 쪽)</summary>
    private static readonly char[] SentenceMarks = ['、', '。', '？', '?', '！', '!', '「', '」', '『', '』'];
    /// <summary>이어져도 되풀이로 안 세는 글자 ("..."·"……" 등)</summary>
    private static readonly char[] RunBreakers = ['.', '…', '・', '、', '。', '!', '?', '！', '？', ' ', '　'];
    /// <summary>효과음의 알맹이를 가릴 때 빼는 채움 글자 (장음·기호·작은 가나·탁점)</summary>
    internal const string SfxFiller = "ー〜～~♡♥…・.,、。!?！？ 　\n\tっッぁぃぅぇぉゃゅょゎァィゥェォャュョヮ゛゜゙゚";

    /// <summary>번역문 뒷손질: 일본어가 아닌 목표 언어에 남은 장음 기호 ー·〜는 ~로, 전각 ！？는 반각으로 바꿈</summary>
    /// <remarks>LLM이 "또ー!?"처럼 그대로 두는 것을 막고, 세로쓰기 기호가 가로 식자에서 긴 막대로 그려지는 것도 막음.
    /// 중국어는 반각이 아니라 전각 부호로 맞추고 (<see cref="PolishChinese"/>), 일본어는 손 안 댐. 어느 언어인지는 <see cref="LangCode"/>가 정함</remarks>
    /// <param name="targetLang">목표 언어 코드 (settings.json 값 그대로)</param>
    /// <returns>손질한 번역문</returns>
    internal static string PolishTranslation(string tr, string targetLang)
    {
        // 일본어는 ー·〜·！？·・・・·‥ 가 전부 맞는 표기라 하나도 안 바꿈 (ja-JP·jpn 같은 꼴도 같음)
        if (LangCode.IsJapanese(targetLang)) return tr;
        if (LangCode.IsChinese(targetLang)) return PolishChinese(tr);
        // 여기부터는 한국어·영어(와 그 밖의 언어)
        tr = tr.Replace('ー', '~').Replace('〜', '~').Replace('～', '~');
        tr = tr.Replace('！', '!').Replace('？', '?');
        tr = DropSmallTsu(tr);
        // 가운뎃점 말줄임은 가로 식자에서 점이 띄엄띄엄 그려짐 → 셋 이상 이어진 것은 개수만큼 마침표로 바꿈 (여섯 점은 "......")
        // 둘 이하는 그대로 둠 (하나는 '빨강・파랑' 같은 열거일 수 있음)
        return MiddleDotRun.Replace(tr, m => new string('.', m.Length)).Replace("‥", "..");
    }

    private static readonly Regex MiddleDotRun = new("・{3,}", RegexOptions.Compiled);

    /// <summary>번역문에 남은 끊는 소리 っ·ッ를 뗌. 일본어가 아닌 번역문에 남은 건 LLM이 원문의 끝을 그대로 붙인 것 ("귀여워っ♡")</summary>
    /// <remarks>안 떼면 '원문 글자가 남았다'(TranslationCheck)로 걸려 그 줄을 다시 물음. っ·ッ가 없는 글은 한 글자도 안 바뀜</remarks>
    /// <returns>っ·ッ를 뗀 번역문</returns>
    private static string DropSmallTsu(string tr) => tr.IndexOfAny(SmallTsu) < 0 ? tr : tr.Replace("っ", "").Replace("ッ", "");   // loc:none
    private static readonly char[] SmallTsu = ['っ', 'ッ'];

    /// <summary>중국어 번역문 뒷손질. 중국어 조판은 전각 문장부호가 표준이라 한국어·영어용 바꾸기를 그대로 쓰면 맞는 표기가 틀어짐</summary>
    /// <remarks>ー·〜(U+301C)·반각 ~ → ～(U+FF5E, 중국어 글꼴이 쓰는 것). 장음 표시는 ～ 하나로 모으되 범위·어림 표시의 ~는 <see cref="KeepsHalfWidthTilde"/>로 남김
    /// ・・・ → …… (중국어 줄임표는 여섯 점, 여섯 개마다 하나), ‥ → …. ！？와 전각 부호(，。：；（）「」『』、)는 이미 맞는 표기라 안 건드림
    /// 식자는 늘 가로로 그려서 ～·……가 세로쓰기 꼴로 눕는 일은 없음</remarks>
    /// <returns>손질한 번역문</returns>
    private static string PolishChinese(string tr)
    {
        tr = DropSmallTsu(tr);
        tr = tr.Replace('ー', '～').Replace('〜', '～');
        var text = tr;
        tr = HalfWidthTildeRun.Replace(tr, m => KeepsHalfWidthTilde(text, m.Index, m.Length) ? m.Value : new string('～', m.Length));
        return MiddleDotRun.Replace(tr, m => new string('…', 2 * ((m.Length + 5) / 6))).Replace('‥', '…');
    }

    private static readonly Regex HalfWidthTildeRun = new("~+", RegexOptions.Compiled);

    /// <summary>중국어 번역문의 반각 ~가 늘인 소리 표시가 아니라 범위·어림 표시인지 (그러면 ～로 안 바꿈)</summary>
    /// <remarks>하나짜리이고, 바로 뒤가 숫자이거나 (1~2·~10·约~10, 전각 숫자 포함) 앞뒤가 모두 로마자·숫자일 때 (A~Z)만 그렇다고 봄.
    /// 띄어 쓴 "1 ~ 2"는 ～가 되는데 중국어 조판도 범위를 ～로 써서 틀린 표기는 아님</remarks>
    /// <param name="index">~가 이어진 구간의 시작 위치</param>
    /// <param name="length">이어진 ~의 개수</param>
    /// <returns>범위·어림 표시면 true</returns>
    private static bool KeepsHalfWidthTilde(string text, int index, int length)
    {
        if (length != 1 || index + 1 >= text.Length) return false;
        char next = text[index + 1];
        if (char.IsDigit(next)) return true;
        return char.IsAsciiLetter(next) && index > 0 && (char.IsAsciiLetter(text[index - 1]) || char.IsDigit(text[index - 1]));
    }

    /// <summary>블록 안 글자 획 픽셀의 평균색을 식자 글자색으로 구함</summary>
    /// <param name="img">쪽 그림 (BGR)</param>
    /// <returns>#RRGGBB. 획이 모자라거나 실패하면 검정</returns>
    internal static string SampleTextColor(Mat img, Mat textMask, Rect rect)
    {
        try
        {
            using var imRoi = new Mat(img, rect);
            using var mkRoi = new Mat(textMask, rect);
            if (Cv2.CountNonZero(mkRoi) < 8) return "#000000";   // 획이 너무 적으면 검정
            var mean = Cv2.Mean(imRoi, mkRoi); // BGR
            return $"#{(int)mean.Val2:X2}{(int)mean.Val1:X2}{(int)mean.Val0:X2}";
        }
        catch { return "#000000"; }
    }

    /// <summary>블록 넓이와 글자 수로 글자 크기를 어림함 (11~64)</summary>
    /// <param name="charCount">번역문 글자 수</param>
    /// <returns>글자 크기 (px)</returns>
    private static double EstimateFontSize(Rect rect, int charCount)
    {
        double area = (double)rect.Width * rect.Height;
        double size = Math.Sqrt(area / Math.Max(1, charCount)) * 0.85;
        return Math.Clamp(size, 11, 64);
    }

    /// <summary>블록이 거의 단색(표준편차가 아주 작음)인지. 단색이면 글자가 있을 수 없음 (검은 페이지의 노이즈, 빈 여백)</summary>
    /// <returns>단색이면 true</returns>
    internal static bool IsFlatCrop(Mat crop)
    {
        if (crop.Empty()) return true;
        using var gray = new Mat();
        if (crop.Channels() == 1) crop.CopyTo(gray); else Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.MeanStdDev(gray, out _, out var std);
        return std.Val0 < 6;
    }

    /// <summary>OCR 결과가 원문 언어의 글처럼 보이는지 (글자 중 원문 문자 집합의 비율이 절반 이상)</summary>
    /// <remarks>일본어는 가나·한자, 중국어는 한자, 한국어는 한글·한자, 그 외는 Letter로 셈. 글자 읽기가 잡음·영문 손글씨("END")에도 'Ekゅ' 같은 환각을 내서 한 글자 포함으로는 못 거름</remarks>
    /// <param name="text">OCR 글</param>
    /// <returns>원문 언어의 글이면 true</returns>
    /// <summary>블록 조각들을 읽음 (중국어면 닮은 가나를 한자로 손질)</summary>
    /// <param name="ocr">글자 읽기 엔진</param>
    /// <param name="crops">블록 조각들</param>
    /// <param name="sourceLang">원문 언어 코드</param>
    /// <returns>조각마다 읽은 글</returns>
    internal static string[] ReadTexts(ITextRecognizer ocr, IReadOnlyList<Mat> crops, string sourceLang)
    {
        var texts = ocr.RecognizeBatch(crops);
        if (LangCode.IsChinese(sourceLang))
            for (int i = 0; i < texts.Length; i++) texts[i] = HanLookalikes.Fix(texts[i]);
        return texts;
    }

    internal static bool LooksLikeSource(string text, string sourceLang)
    {
        // 언어 판정은 뒷손질(PolishTranslation)과 같은 LangCode를 씀
        var lang = LangCode.Primary(sourceLang);
        int letters = 0, hits = 0;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch)) continue;
            letters++;
            int c = ch;
            bool kana = c is >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0xFF66 and <= 0xFF9F;
            bool han = c is >= 0x4E00 and <= 0x9FFF or >= 0x3400 and <= 0x4DBF;
            bool hangul = c is >= 0xAC00 and <= 0xD7A3 or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F;
            bool hit = lang switch
            {
                "ja" => kana || han,
                "zh" => han,
                "ko" => hangul || han,
                _ => char.IsLetter(ch),
            };
            if (hit) hits++;
        }
        return hits > 0 && hits * 2 >= letters;
    }
}
