using System.Text.RegularExpressions;

namespace NekoManga.Core.Pipeline;

/// <summary>식자의 줄 나눔 고르기: 어절 사이 어디서 나눌지를 값으로 따져 정함 (글꼴은 모름, 폭만 받음)</summary>
internal static class LineBreaks
{
    /// <summary>두 어절 사이의 붙음새 (클수록 가르면 안 됨, 음수는 쉬는 자리)</summary>
    internal enum Bond { Pause = -2, Clause = -1, None = 0, Mild = 1, Strong = 2, Very = 3 }

    /// <summary>어절 앞뒤에서 떼고 보는 부호</summary>
    private static readonly char[] EdgeMarks = "…‥⋯·.,!?~♡♥—―-ㅡ\"'“”‘’「」『』()[]<>〜～、。！？♪☆★ㅋㅎㅠㅜ".ToCharArray();   // loc:none
    /// <summary>이 부호로 끝난 어절 뒤는 쉬는 자리</summary>
    private const string PauseMarks = "…‥⋯.,!?~♡♥、。！？〜～♪";

    private static readonly HashSet<string> Negators = ["안", "못"];   // loc:none
    private static readonly HashSet<string> Determiners =
    [
        "그", "이", "저", "내", "네", "제", "한", "두", "세", "몇", "첫", "새", "딴", "웬", "온", "각", "옛", "헌", "별",   // loc:none
        "무슨", "어떤", "어느", "이런", "그런", "저런", "요런", "아무", "모든", "여러", "다른", "같은", "온갖", "오랜", "어떠한", "이러한", "그러한",   // loc:none
    ];
    /// <summary>뒷말에 붙는 한 글자 어절</summary>
    private const string LeadingOnes = "난넌전걘얜쟨날널절걜왜뭐뭘뭔더덜잘좀꼭다또막참꽤딱푹쭉확싹텅갓곧늘꽉";   // loc:none
    private static readonly HashSet<string> TimeWords = ["이번", "다음", "지난", "저번", "요번", "매"];   // loc:none
    private static readonly string[] TimeHeads = ["주", "달", "해", "번", "일", "년", "날", "시간", "학기", "차례", "기회"];   // loc:none
    private static readonly string[] Postpositions = ["대한", "대해", "관한", "관해", "의한", "의해", "따른", "따라", "위한", "위해", "인한", "인해", "비해", "걸쳐"];   // loc:none
    private static readonly string[] ClauseEnds =
    [
        "니까", "지만", "는데", "은데", "인데", "한데", "면서", "다가", "도록", "려고", "더니", "거나", "든지", "길래", "므로", "느라", "어서", "아서", "해서", "라서", "고서",   // loc:none
        "으면", "하면", "다면", "이면", "려면", "니깐", "는데도", "더라도", "어도", "아도", "해도",   // loc:none
    ];
    /// <summary>의존명사로 시작하는 어절 (뒤에 조사·어미 넉 자까지)</summary>
    private static readonly Regex Dependent = new(
        "^(만큼|대로|때문|따름|나름|무렵|동안|정도|것|거|게|건|걸|겁|수|줄|때|데|뿐|적|듯|채|리|터|셈|척|체|중|편|뻔|바|지|김|통|탓|테|텐)[가-힣]{0,4}$",   // loc:none
        RegexOptions.CultureInvariant);
    /// <summary>의존명사처럼 시작하지만 다른 낱말인 것</summary>
    private static readonly string[] NotDependent =
    [
        "거짓", "거기", "거의", "거리", "거울", "거북", "거절", "거래", "거부", "수업", "수학", "수영", "수술", "수건", "수준", "수상", "수고", "수박", "수요", "수도", "수면", "수염", "수치", "수줍",   // loc:none
        "줄기", "줄넘", "때리", "때려", "데려", "데리", "데이", "적당", "적어", "적은", "적이", "적극", "채소", "채우", "리본", "터지", "터져", "터뜨", "체육", "체력", "체온", "체중", "체험",   // loc:none
        "중요", "중간", "중학", "중심", "편지", "편의", "편하", "편한", "편안", "바로", "바보", "바다", "바람", "바지", "바쁘", "바쁜", "바꾸", "바꿔", "바닥", "바깥",   // loc:none
        "지금", "지나", "지난", "지켜", "지키", "지우", "지워", "지하", "지갑", "지각", "지옥", "지도", "김치", "김밥", "통화", "통하", "통해", "통과", "탓하", "정도껏", "동안에도",   // loc:none
    ];
    private static readonly string[] AfterNominal = ["위해", "위한", "때문", "전에", "전까지", "전엔", "전부터", "직전", "시작", "마련", "일쑤", "십상"];   // loc:none
    private static readonly string[] AdjectiveAfterNominal = ["싫", "쉽", "쉬워", "쉬운", "어렵", "어려", "힘들", "좋"];   // loc:none
    /// <summary>-기로 끝나지만 명사형이 아닌 낱말</summary>
    private static readonly string[] NounsInGi = ["여기", "저기", "거기", "얘기", "야기", "자기", "아기", "고기"];   // loc:none
    private static readonly string[] AuxAfterGo = ["있", "싶", "계"];   // loc:none
    private static readonly string[] AuxAfterGe = ["돼", "되", "됐", "된", "될", "됩", "해", "하", "했", "할", "한", "합", "만들"];   // loc:none
    private static readonly string[] AuxAfterYa = ["해", "하", "했", "할", "한", "합", "돼", "되", "됐", "된", "될", "됩", "겠"];   // loc:none
    private static readonly string[] AuxAfterJi = ["않", "못하", "못해", "못했", "못한", "못할", "말고", "말아", "말라", "말자", "맙"];   // loc:none
    private static readonly string[] AuxAfterA =
    [
        "줘", "주", "줄", "준", "줬", "줍", "봐", "봤", "볼", "보", "본", "봅", "버려", "버렸", "버리", "버릴", "버린", "놔", "놓", "놨", "둬", "두", "뒀", "둘", "둔",   // loc:none
        "있", "드려", "드릴", "드리", "드렸", "드린", "달라",   // loc:none
    ];
    /// <summary>이 글자로 끝난 두 글자 이상 어절은 -아/-어 꼴로 안 봄 (종결 어미·조사)</summary>
    private const string NotConnective = "다나가까자마바라야냐랴사하차카타파";   // loc:none
    /// <summary>한 글자 -아/-어 꼴</summary>
    private const string OneSyllableVerbs = "해봐와줘둬놔돼써꺼켜펴서깨떼";   // loc:none
    private static readonly string[] BoundNouns = ["것", "거", "수", "줄", "리", "적", "필요"];   // loc:none
    private static readonly string[] BoundNounTails = ["있", "없", "같"];   // loc:none
    private static readonly Regex Title = new("^(선배|선생님|씨|님|군|양|짱|쨩)[가-힣]{0,2}$", RegexOptions.CultureInvariant);   // loc:none
    private static readonly Regex Position = new(
        "^(안|속|위|밑|옆|앞|뒤|밖|사이|아래|곁|끝)(에|에서|으로|로|의|은|는|이|을|도|까지|부터|엔|쪽|만)[가-힣]{0,2}$", RegexOptions.CultureInvariant);   // loc:none
    private static readonly Regex DateHead = new(@"\d+(년|월|시|분)$", RegexOptions.CultureInvariant);   // loc:none
    private static readonly Regex DateTail = new(@"^\d+(월|일|시|분|초)", RegexOptions.CultureInvariant);   // loc:none

    /// <summary>줄 끝 어절과 다음 줄 첫 어절 사이의 붙음새를 봄 (한국어 규칙, 한글 없는 짝은 문장부호만 봄)</summary>
    /// <param name="left">줄 끝에 올 어절</param>
    /// <param name="right">다음 줄 머리에 올 어절</param>
    /// <returns>붙음새</returns>
    internal static Bond Between(string left, string right)
    {
        if (left.Length > 0 && PauseMarks.Contains(left[^1])) return Bond.Pause;
        string a = left.Trim(EdgeMarks), b = right.Trim(EdgeMarks);
        if (a.Length == 0 || b.Length == 0 || !(HasHangul(a) || HasHangul(b))) return Bond.None;
        if (Negators.Contains(a)) return Bond.Very;
        if (a == b) return Bond.Mild;   // 되풀이한 말
        if (Determiners.Contains(a)) return Bond.Strong;
        if (TimeWords.Contains(a) && StartsWithAny(b, TimeHeads)) return Bond.Strong;
        if (a.All(char.IsDigit)) return Bond.Strong;

        char last = a[^1];
        // 꾸미는 말(-ㄴ·-ㄹ) + 의존명사
        if (Jong(last) is 4 or 8 && Dependent.IsMatch(b) && !StartsWithAny(b, NotDependent)) return Bond.Strong;
        if (last == '기' && a.Length >= 2 && !EndsWithAny(a, NounsInGi))   // loc:none
        {
            if (StartsWithAny(b, AfterNominal)) return Bond.Strong;
            if (StartsWithAny(b, AdjectiveAfterNominal)) return Bond.Mild;
        }
        if (DateHead.IsMatch(a) && DateTail.IsMatch(b)) return Bond.Strong;

        // 본용언 + 보조용언
        if (a.Length >= 2 && last == '고' && StartsWithAny(b, AuxAfterGo)) return Bond.Strong;   // loc:none
        if (a.Length >= 2 && last == '게' && StartsWithAny(b, AuxAfterGe)) return Bond.Mild;   // loc:none
        if (a.Length >= 2 && last == '야' && StartsWithAny(b, AuxAfterYa))   // loc:none
            return OpenVowel(a[^2]) ? Bond.Strong : Bond.None;   // -어야·-아야일 때만 (부르는 말 '~야'는 아님)
        if (a.Length >= 2 && last == '지' && (StartsWithAny(b, AuxAfterJi) || b == "마" || (b.Length >= 2 && b[0] == '마' && "라요세렴셔".Contains(b[1]))))   // loc:none
            return Bond.Strong;
        bool connective = (a.Length >= 2 && Jong(last) == 0 && OpenVowel(last) && !NotConnective.Contains(last)) || (a.Length == 1 && OneSyllableVerbs.Contains(last));
        if (connective && StartsWithAny(b, AuxAfterA)) return Bond.Strong;

        if (BoundNouns.Contains(a) && StartsWithAny(b, BoundNounTails)) return Bond.Mild;
        if (b.Length >= 2 && b[0] == '같') return Bond.Mild;   // ~ 같은·~ 같아 (loc:none)
        if (Position.IsMatch(b)) return Bond.Mild;             // ~ 안에·~ 위로
        if (Title.IsMatch(b)) return Bond.Mild;                // 이름 + 선배·씨
        if (a.Length == 1 && LeadingOnes.Contains(last)) return Bond.Mild;
        if (last == '의' && a.Length >= 2) return Bond.Mild;   // loc:none
        if (StartsWithAny(b, Postpositions) && "에을를로".Contains(last)) return Bond.Mild;   // ~에 대한·~을 위해 (loc:none)
        if (a.Length >= 2 && (EndsWithAny(a, ClauseEnds) || "고서면며".Contains(last))) return Bond.Clause;   // loc:none
        return Bond.None;
    }

    /// <summary>글이 놓일 자리와 그 글자 크기에서의 줄 치수 (px)</summary>
    /// <param name="Width">자리 폭</param>
    /// <param name="Height">자리 높이</param>
    /// <param name="Round">둥근 풍선인지 (아니면 네모 자리)</param>
    /// <param name="LineHeight">한 줄의 높이</param>
    /// <param name="Advance">줄에서 다음 줄까지의 거리</param>
    /// <param name="Size">글자 크기</param>
    /// <param name="Letters">글의 글자 수 (공백 빼고)</param>
    internal readonly record struct Place(double Width, double Height, bool Round, double LineHeight, double Advance, double Size, int Letters);

    /// <summary>모든 나눔을 다 세어 보는 어절 수의 한도 (그 위는 고르지 않음)</summary>
    internal const int MaxWords = 16;

    // 가른 자리의 값 (줄 하나 = 1)
    private const double VeryCost = 3.0, StrongCost = 2.0, MildCost = 0.7, ClauseGain = 0.2, PauseGain = 0.3;
    // 줄 길이 고르기, 끝 줄을 길게, 한 글자 줄, 외톨이 끝 줄(평균 줄 폭의 이 몫 미만)
    private const double Even = 0.3, Tail = 0.15, OneLetter = 0.5, Orphan = 0.8, OrphanShare = 0.45;
    // 풍선 안 여유: 점수가 Roomy까지는 넉넉, Snug까지 가파르게, 그 위는 완만하게
    private const double RoomWeight = 0.3, Roomy = 0.50, Snug = 0.65, Steep = 8.0, Slow = 2.5;
    // 자리에 드는지의 한도 (TextRenderer의 판정과 같은 값)
    private const double Curve = 2.6, RoundWrap = 0.92, FitLimit = 1.0001, NarrowestEm = 1.7;

    /// <summary>어절 사이의 모든 나눔 가운데 값이 가장 싼 것을 고름</summary>
    /// <remarks>값 = 줄 수 + 가른 자리(<see cref="Between"/>) + 줄 길이 고르기 + 끝 줄 길게 + 한 글자 줄·외톨이 끝 줄 + 풍선 안 여유.
    /// 자리에 안 드는 나눔(줄 폭·초타원·한두 자씩 쌓임)은 버림.</remarks>
    /// <param name="words">어절들 (한 문단)</param>
    /// <param name="widths">어절 폭(px)</param>
    /// <param name="space">어절 사이 간격(px)</param>
    /// <param name="place">글이 놓일 자리와 줄 치수</param>
    /// <returns>줄마다 첫 어절의 번호 (첫 값은 0), 고를 것이 없으면 null</returns>
    internal static int[]? Choose(IReadOnlyList<string> words, IReadOnlyList<double> widths, double space, Place place)
    {
        int m = words.Count;
        if (m < 2 || m > MaxWords || widths.Count != m) return null;
        double w = place.Width, h = place.Height, lineH = place.LineHeight, advance = place.Advance;
        if (!(w > 0 && h > 0 && lineH > 0 && advance > 0 && place.Size > 0)) return null;   // NaN도 걸림

        var splitCost = new double[m - 1];   // 어절 t 뒤에서 가르는 값
        for (int t = 0; t + 1 < m; t++) splitCost[t] = CostOf(Between(words[t], words[t + 1]));
        var letterCount = new int[m];        // 어절의 글자·숫자 수
        var pre = new double[m + 1];         // 어절 폭의 누적
        for (int t = 0; t < m; t++)
        {
            letterCount[t] = words[t].Count(char.IsLetterOrDigit);
            pre[t + 1] = pre[t] + widths[t];
        }
        double wrapCap = place.Round ? w * RoundWrap : w;
        var farByLines = new double[m + 1][];   // 줄 수마다: 줄이 풍선 가운데에서 먼 정도 (둥근 자리)

        int[]? best = null;
        double bestCost = double.PositiveInfinity;
        var starts = new int[m];
        var lineW = new double[m];
        for (int mask = 0; mask < 1 << (m - 1); mask++)
        {
            // 비트 t가 서 있으면 어절 t 뒤에서 나눔
            int n = 0, from = 0;
            bool fits = true;
            double widest = 0;
            for (int t = 0; t < m; t++)
            {
                if (t != m - 1 && (mask >> t & 1) == 0) continue;
                double l = pre[t + 1] - pre[from] + (t - from) * space;
                if (l > wrapCap) { fits = false; break; }
                starts[n] = from; lineW[n] = l; n++; from = t + 1;
                if (l > widest) widest = l;
            }
            if (!fits) continue;

            // 자리에 드는지
            double height = lineH + (n - 1) * advance, tall = height / (h + 2);
            if (place.Round)
            {
                if (Math.Pow(widest / w, Curve) + Math.Pow(height / h, Curve) >= FitLimit) continue;
            }
            else if (Math.Max(widest / (w * 1.05 + 2), tall) >= FitLimit) continue;
            if (place.Letters > 6 && n > 2 && widest < place.Size * NarrowestEm) continue;

            // 여유 점수: 줄이 놓인 높이에서 풍선에 얼마나 차는지 (가장 빠듯한 줄의 값)
            double avg = (pre[m] + (m - n) * space) / n;
            double room = 0;
            if (place.Round && farByLines[n] == null)
            {
                var table = farByLines[n] = new double[n];
                for (int k = 0; k < n; k++)
                {
                    double top = -height / 2 + k * advance, bottom = top + lineH;
                    table[k] = Math.Pow(Math.Max(Math.Abs(top), Math.Abs(bottom)) / (h / 2), Curve);
                }
            }
            for (int k = 0; k < n; k++)
            {
                double ck = place.Round
                    ? Math.Pow(lineW[k] / w, Curve) + farByLines[n][k]
                    : Math.Pow(Math.Max(lineW[k] / (w * 1.05 + 2), tall), Curve);
                if (ck > room) room = ck;
            }

            double cost = n;
            for (int k = 0; k < n; k++)
            {
                int end = k + 1 < n ? starts[k + 1] : m;
                if (k + 1 < n) cost += splitCost[end - 1];
                double d = (lineW[k] - avg) / avg;   // 줄 길이는 고르게
                cost += Even * d * d;
                if (n < 2) continue;
                int count = 0;
                for (int q = starts[k]; q < end; q++) count += letterCount[q];
                // 쉬는 부호로 끝난 한 어절(감탄사)은 한 글자라도 줄 하나를 차지해도 됨
                bool interjection = end - starts[k] == 1 && words[starts[k]].Length > 0 && PauseMarks.Contains(words[starts[k]][^1]);
                if (count <= 1 && !interjection) cost += OneLetter;
            }
            if (n >= 2)
            {
                cost += Tail * (lineW[0] - lineW[n - 1]) / avg;
                if (lineW[n - 1] < OrphanShare * avg) cost += Orphan;
            }
            cost += RoomWeight * room;
            if (room > Roomy) cost += Steep * (Math.Min(room, Snug) - Roomy) + Slow * Math.Max(0.0, room - Snug);

            if (cost < bestCost)
            {
                bestCost = cost;
                best = starts[..n];
            }
        }
        return best;
    }

    private static double CostOf(Bond bond) => bond switch
    {
        Bond.Very => VeryCost,
        Bond.Strong => StrongCost,
        Bond.Mild => MildCost,
        Bond.Clause => -ClauseGain,
        Bond.Pause => -PauseGain,
        _ => 0,
    };

    private static bool HasHangul(string s) => s.Any(c => c is >= '가' and <= '힣');   // loc:none

    /// <summary>받침 번호 (없으면 0, 한글 음절이 아니면 -1)</summary>
    private static int Jong(char c) => c is >= '가' and <= '힣' ? (c - '가') % 28 : -1;   // loc:none

    /// <summary>-아/-어로 끝난 꼴의 모음인지 (ㅏ ㅐ ㅓ ㅔ ㅕ ㅖ ㅘ ㅙ ㅝ)</summary>
    private static bool OpenVowel(char c) => c is >= '가' and <= '힣' && (c - '가') / 28 % 21 is 0 or 1 or 4 or 5 or 6 or 7 or 9 or 10 or 14;   // loc:none

    private static bool StartsWithAny(string s, string[] heads)
    {
        foreach (var h in heads)
            if (s.StartsWith(h, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool EndsWithAny(string s, string[] tails)
    {
        foreach (var t in tails)
            if (s.EndsWith(t, StringComparison.Ordinal)) return true;
        return false;
    }
}
