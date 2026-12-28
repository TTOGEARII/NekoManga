using System.Text.RegularExpressions;
using OpenCvSharp;

namespace NekoManga.Core.Engine;

/// <summary>제목 묶음의 조각 하나</summary>
/// <param name="Box">상자 (쪽 픽셀)</param>
/// <param name="Text">읽은 글</param>
public sealed record TitlePart(Rect Box, string Text);

/// <summary>쪽의 제목 묶음 하나 (로고·부제·판 표시·작가 표기)</summary>
/// <param name="Id">묶음 번호 (Groups 안 차례)</param>
/// <param name="Box">묶음 상자 (쪽 픽셀)</param>
/// <param name="Members">든 읽은 블록 번호 (번역기 안에서만 씀)</param>
/// <param name="Extras">든 빠진 블록 번호 (원문 언어가 아니라 빠진 것)</param>
/// <param name="Parts">든 블록의 상자·글 (읽는 차례)</param>
/// <param name="Text">든 블록의 글을 읽는 차례로 공백으로 이은 것</param>
/// <param name="TitlePage">제목 쪽인지 (쪽의 묶음이 다 같은 값)</param>
/// <param name="Ink">붙은 상자 없는 글자 덩어리의 상자 (글자 감지가 마스크에만 잡은 글자 — Parts 끝에 같은 차례로 빈 글로 들어 있음), 없으면 null</param>
public sealed record TitleGroup(int Id, Rect Box, IReadOnlyList<int> Members, IReadOnlyList<int> Extras, IReadOnlyList<TitlePart> Parts, string Text, bool TitlePage,
    IReadOnlyList<Rect>? Ink = null);

/// <summary>한 쪽의 제목 묶음들</summary>
public sealed record PageTitles(int Width, int Height, IReadOnlyList<TitleGroup> Groups);

/// <summary>번역기가 원문 그대로 둘 제목</summary>
/// <param name="GroupIds">고른 묶음 번호</param>
/// <param name="Regions">끝난 제목 자리 (쪽을 0~1000으로 잰 값)</param>
/// <param name="Hidden">블록(쪽 px 자리·원문)이 창에서 보낸 끝난 결과가 숨긴 대사인지 — 끝난 자리 아래여도 번역함 (러너가 다시 숨김), 없으면 null</param>
/// <param name="WholePage">제목 쪽이라 쪽의 글을 통째로 원문 그대로 둘지 (번역·지우기·식자 안 함 — 사용자 결정)</param>
public sealed record TitleKeep(IReadOnlyList<int> GroupIds, IReadOnlyList<Rect2d> Regions, Func<Rect, string, bool>? Hidden = null, bool WholePage = false)
{
    /// <summary>고른 것 없음</summary>
    public static readonly TitleKeep None = new([], []);
}

/// <summary>쪽에서 제목 묶음을 찾음 (번역기가 읽은 블록으로만 — 그림은 안 봄)</summary>
/// <remarks>씨앗 줄(한자 로고 조각 줄, 제목 쪽이면 큰 가나 줄)에 둘레의 풍선 밖 글(부제·판 표시·작가 표기)을 붙임</remarks>
internal static partial class TitleGroups
{
    /// <summary>가나 씨앗의 글자 크기 = 쪽 짧은 변의 이 비율 이상</summary>
    internal const double KanaSeedShare = 0.10;
    /// <summary>가나 씨앗의 글자 수 (공백 뺌) 하한</summary>
    internal const int KanaSeedMinChars = 3;
    /// <summary>붙는 틈의 바닥 = 쪽 짧은 변의 이 비율 (묶음의 가장 큰 글자가 더 크면 그 크기)</summary>
    internal const double JoinGapShare = 0.03;
    /// <summary>작가 표기는 틈의 이 배까지 붙음</summary>
    internal const double CreditGapFactor = 2;
    /// <summary>묶음 상자 넓이의 상한 = 쪽 넓이의 이 비율</summary>
    internal const double GroupAreaMax = 0.5;
    /// <summary>제목 쪽 = 어느 묶음에도 안 든 읽은 블록이 이 수 이하</summary>
    internal const int TitlePageOthersMax = 4;
    /// <summary>제목 쪽 = 씨앗 조각의 한자가 이 수 이상인 묶음이 있음 (혼자인 큰 한 글자는 외침)</summary>
    internal const int TitleMinKanji = 2;
    /// <summary>세로 기둥 = 높이가 폭의 이 배 이상 (읽는 차례만 정함)</summary>
    internal const double ColumnAspect = 1.5;

    /// <summary>작가 표기 꼴</summary>
    [GeneratedRegex(@"原作|作画|漫画|原案|イラスト|presented\s*by|story|illust", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Credit();

    /// <summary>입력: 블록 상자·글 / 반환: 글자 크기 (px) = sqrt(상자 넓이 / 공백 뺀 글자 수)</summary>
    internal static double GlyphPx(DetectedBlock b, string text) =>
        Math.Sqrt((double)(b.X2 - b.X1) * (b.Y2 - b.Y1) / Math.Max(1, text.Count(c => !char.IsWhiteSpace(c))));

    /// <summary>입력: 두 큰 글자 조각과 글자 크기 / 반환: 한 줄로 붙었는지 (크기 2.5배 안·사이 글자 하나 안쪽)</summary>
    internal static bool InOneLine(DetectedBlock a, DetectedBlock b, double ga, double gb)
    {
        double big = Math.Max(ga, gb);
        if (big > 2.5 * Math.Min(ga, gb)) return false;
        int xo = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1), yo = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        // 놓인 방향의 사이를 잼
        if (xo >= 0.5 * Math.Min(a.X2 - a.X1, b.X2 - b.X1)) return Math.Max(0, Math.Max(b.Y1 - a.Y2, a.Y1 - b.Y2)) <= big;
        if (yo >= 0.5 * Math.Min(a.Y2 - a.Y1, b.Y2 - b.Y1)) return Math.Max(0, Math.Max(b.X1 - a.X2, a.X1 - b.X2)) <= big;
        return false;
    }

    /// <summary>입력: 블록·고른 블록·글자 크기 / 반환: 블록마다 줄 번호 (고른 블록끼리 InOneLine으로 이은 무리의 뿌리, 안 고른 블록은 제 번호)</summary>
    private static int[] Lines(IReadOnlyList<(DetectedBlock Box, string Text)> blocks, bool[] member, double[] glyph)
    {
        int n = blocks.Count;
        var group = Enumerable.Range(0, n).ToArray();
        int Root(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (member[i] && member[j] && InOneLine(blocks[i].Box, blocks[j].Box, glyph[i], glyph[j]))
                    group[Root(i)] = Root(j);
        var line = new int[n];
        for (int i = 0; i < n; i++) line[i] = Root(i);
        return line;
    }

    /// <summary>한자 제목 줄 — 한자만인 큰 글자 조각을 한 줄로 묶음 (KeepAsDrawn·Find가 같이 씀)</summary>
    internal sealed class KanjiLines
    {
        private readonly int[] _kanji, _line, _pieces;
        private readonly double _giant;

        /// <summary>블록마다 글자 크기 (px)</summary>
        internal double[] Glyph { get; }
        /// <summary>블록마다 한자만인 큰 글자인지 (제목 조각 후보)</summary>
        internal bool[] Candidate { get; }

        /// <summary>입력: 블록·쪽 크기 / 기능: 글자 크기·후보·줄을 잼 (풍선 판정은 안 함)</summary>
        internal KanjiLines(IReadOnlyList<(DetectedBlock Box, string Text)> blocks, int width, int height)
        {
            int n = blocks.Count, shortSide = Math.Min(width, height);
            double display = Math.Max(EmbeddedTranslator.DisplayMinPx, shortSide * EmbeddedTranslator.DisplayShare);
            _giant = Math.Max(EmbeddedTranslator.DisplayMinPx, shortSide * EmbeddedTranslator.GiantShare);
            Glyph = new double[n];
            Candidate = new bool[n];
            _kanji = new int[n];
            for (int i = 0; i < n; i++)
            {
                var (b, text) = blocks[i];
                Glyph[i] = GlyphPx(b, text);
                _kanji[i] = text.Count(TranslationCheck.IsKanji);
                Candidate[i] = _kanji[i] > 0 && !text.Any(TranslationCheck.IsKana) && Glyph[i] >= display;
            }
            _line = Lines(blocks, Candidate, Glyph);
            _pieces = new int[n];
            for (int i = 0; i < n; i++) if (Candidate[i]) _pieces[_line[i]]++;
        }

        /// <summary>입력: 블록 차례 / 반환: 줄 번호 (같은 줄이면 같음)</summary>
        internal int Line(int i) => _line[i];

        /// <summary>입력: 블록 차례 → 풍선 안인지 (없으면 다 풍선 밖) / 반환: 블록마다 풍선 밖 씨앗이 있는 줄의 후보인지</summary>
        /// <remarks>씨앗 = 아주 큰 글자, 또는 조각이 둘 이상인 줄의 한 글자. 풍선 판정은 씨앗 후보만, 줄마다 씨앗 하나를 찾을 때까지</remarks>
        internal bool[] Seeded(Func<int, bool>? inBubble)
        {
            int n = Glyph.Length;
            var titled = new HashSet<int>();
            for (int i = 0; i < n; i++)
                if (Candidate[i] && (Glyph[i] >= _giant || (_kanji[i] == 1 && _pieces[_line[i]] >= 2))
                    && !titled.Contains(_line[i]) && !(inBubble?.Invoke(i) ?? false))
                    titled.Add(_line[i]);
            var seeded = new bool[n];
            for (int i = 0; i < n; i++) seeded[i] = Candidate[i] && titled.Contains(_line[i]);
            return seeded;
        }
    }

    /// <summary>입력: 읽은 블록·빠진 블록 (원문 언어가 아니라 뺀 것, 글과 함께)·쪽 크기·풍선 안 판정·상자 없는 글자 덩어리를 찾는 함수 / 반환: 제목 묶음과 제목 쪽 판정</summary>
    /// <remarks>한자 씨앗 줄은 KeepAsDrawn의 제목 줄 그대로 (번역기의 제목 설정과 상관없이). 가나 씨앗은 한자 씨앗이 없고 제목 쪽일 때만.
    /// 풍선 판정은 필요한 블록만 한 번씩. 덩어리는 제목 쪽일 때만 찾고 제목 쪽 판정에는 안 낌 (다른 쪽의 큰 글자 둘레에는 손글씨 효과음 덩어리가 많음)</remarks>
    /// <param name="ink">상자 없는 글자 덩어리의 상자들 (<see cref="TitleInk.Blobs"/>), 안 붙이면 null</param>
    internal static PageTitles Find(IReadOnlyList<(DetectedBlock Box, string Text)> read, IReadOnlyList<(DetectedBlock Box, string Text)> rejected,
        int width, int height, Func<DetectedBlock, bool> inBubble, Func<IReadOnlyList<Rect>>? ink = null)
    {
        var page = new Page(read, rejected, width, height, inBubble);
        var lines = new KanjiLines(read, width, height);
        var seeded = lines.Seeded(i => !page.Outside(i));
        var seeds = Enumerable.Range(0, read.Count).Where(i => seeded[i]).GroupBy(lines.Line).Select(l => l.ToList()).ToList();
        var groups = page.Grow(seeds);
        // 제목 쪽 = 묶음 밖 글이 적고 씨앗 조각의 한자가 둘 이상인 묶음이 있음 (묶음이 없으면 판정이 쓰이지 않음)
        bool titlePage = page.Others(groups) <= TitlePageOthersMax
            && groups.Any(g => g.Units.Where(u => u < read.Count && seeded[u]).Sum(u => read[u].Text.Count(TranslationCheck.IsKanji)) >= TitleMinKanji);
        // 한자 씨앗이 없으면 큰 가나 줄을 씨앗으로 봄 — 제목 쪽일 때만 남김
        if (seeds.Count == 0)
        {
            var kana = page.Grow(page.KanaLines());
            if (page.Others(kana) <= TitlePageOthersMax) (groups, titlePage) = (kana, true);
        }
        // 제목 쪽이면 감지기가 상자를 안 낸 제목 글자를 붙이고 넓어진 상자에 블록을 한 번 더 붙임 (제목 쪽 판정은 위에서 끝남)
        if (titlePage && groups.Count > 0 && ink != null && page.AttachInk(groups, ink())) page.Grow(groups);
        return new PageTitles(width, height, groups.Select((g, id) => page.Group(g, id, titlePage)).ToList());
    }

    /// <summary>입력: 조각들 / 반환: 글이 있는 조각의 글을 공백으로 이은 것</summary>
    private static string JoinText(IEnumerable<TitlePart> parts) => string.Join(" ", parts.Select(p => p.Text).Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>입력: 조각 상자들 / 반환: 읽는 차례의 번호</summary>
    /// <remarks>줄 나누기는 EmbeddedTranslator.ReadingOrder와 같음 (위 → 아래). 세로 기둥이 든 줄은 오른쪽부터, 아니면 왼쪽부터 (가로쓰기)</remarks>
    private static List<int> ReadOrder(IReadOnlyList<DetectedBlock> boxes)
    {
        var left = Enumerable.Range(0, boxes.Count).OrderBy(i => boxes[i].Y1).ThenBy(i => i).ToList();
        var order = new List<int>(boxes.Count);
        double Middle(int i) => (boxes[i].X1 + boxes[i].X2) / 2.0;
        while (left.Count > 0)
        {
            int first = left[0];
            var a = boxes[first];
            var row = left.Where(i => i == first ||
                (Math.Min(a.Y2, boxes[i].Y2) - Math.Max(a.Y1, boxes[i].Y1)) * 2 > Math.Min(a.Y2 - a.Y1, boxes[i].Y2 - boxes[i].Y1)).ToList();
            bool columns = row.Any(i => boxes[i].Y2 - boxes[i].Y1 >= ColumnAspect * (boxes[i].X2 - boxes[i].X1));
            order.AddRange(columns ? row.OrderByDescending(Middle).ThenBy(i => i) : row.OrderBy(Middle).ThenBy(i => i));
            left.RemoveAll(row.Contains);
        }
        return order;
    }

    /// <summary>묶어 가는 블록들 — 번호·상자·가장 큰 글자 크기</summary>
    private sealed class Cluster
    {
        internal readonly List<int> Units = [];
        /// <summary>붙은 상자 없는 글자 덩어리</summary>
        internal readonly List<Rect> Ink = [];
        internal int X1 = int.MaxValue, Y1 = int.MaxValue, X2 = int.MinValue, Y2 = int.MinValue;
        internal double MaxGlyph;

        /// <summary>입력: 블록 번호·상자·글자 크기 / 기능: 블록을 넣고 상자를 넓힘</summary>
        internal void Add(int u, DetectedBlock b, double glyph)
        {
            Units.Add(u);
            Take(b.X1, b.Y1, b.X2, b.Y2);
            MaxGlyph = Math.Max(MaxGlyph, glyph);
        }

        /// <summary>입력: 다른 묶음 / 기능: 그 블록을 다 넣음</summary>
        internal void Absorb(Cluster o)
        {
            Units.AddRange(o.Units);
            Ink.AddRange(o.Ink);
            Take(o.X1, o.Y1, o.X2, o.Y2);
            MaxGlyph = Math.Max(MaxGlyph, o.MaxGlyph);
        }

        /// <summary>입력: 덩어리 상자 / 기능: 덩어리를 넣고 상자를 넓힘 (글자 크기는 모르니 안 바꿈)</summary>
        internal void AddInk(Rect r)
        {
            Ink.Add(r);
            Take(r.X, r.Y, r.Right, r.Bottom);
        }

        private void Take(int x1, int y1, int x2, int y2) => (X1, Y1, X2, Y2) = (Math.Min(X1, x1), Math.Min(Y1, y1), Math.Max(X2, x2), Math.Max(Y2, y2));

        /// <summary>입력: 상자 / 반환: 묶음 상자와의 틈 (가로·세로로 떨어진 거리 중 큰 쪽, 겹치면 0)</summary>
        internal int Gap(int x1, int y1, int x2, int y2) =>
            Math.Max(Math.Max(0, Math.Max(x1 - X2, X1 - x2)), Math.Max(0, Math.Max(y1 - Y2, Y1 - y2)));

        /// <summary>입력: 상자 / 반환: 묶음 상자와 합친 상자의 넓이</summary>
        internal long Area(int x1, int y1, int x2, int y2) =>
            (long)(Math.Max(X2, x2) - Math.Min(X1, x1)) * (Math.Max(Y2, y2) - Math.Min(Y1, y1));
    }

    /// <summary>한 쪽의 블록 — 읽은 것에 0부터, 빠진 것은 그 뒤로 이어 번호를 매김</summary>
    private sealed class Page
    {
        private readonly IReadOnlyList<(DetectedBlock Box, string Text)> _read, _rejected;
        private readonly Func<DetectedBlock, bool> _inBubble;
        private readonly bool?[] _bubble;
        private readonly double[] _glyph;
        private readonly double _floor, _areaMax, _kanaSeed;

        internal Page(IReadOnlyList<(DetectedBlock Box, string Text)> read, IReadOnlyList<(DetectedBlock Box, string Text)> rejected,
            int width, int height, Func<DetectedBlock, bool> inBubble)
        {
            (_read, _rejected, _inBubble) = (read, rejected, inBubble);
            int shortSide = Math.Min(width, height), n = read.Count + rejected.Count;
            _floor = shortSide * JoinGapShare;
            _areaMax = GroupAreaMax * width * height;
            _kanaSeed = Math.Max(EmbeddedTranslator.DisplayMinPx, shortSide * KanaSeedShare);
            _glyph = Enumerable.Range(0, n).Select(u => GlyphPx(Box(u), Text(u))).ToArray();
            _bubble = new bool?[n];
        }

        private DetectedBlock Box(int u) => u < _read.Count ? _read[u].Box : _rejected[u - _read.Count].Box;
        private string Text(int u) => u < _read.Count ? _read[u].Text : _rejected[u - _read.Count].Text;

        /// <summary>입력: 블록 번호 / 반환: 풍선 밖인지 (판정은 블록마다 한 번)</summary>
        internal bool Outside(int u) => !(_bubble[u] ??= _inBubble(Box(u)));

        /// <summary>반환: 큰 가나 줄 — 풍선 밖·손글씨 획 아님·글자 셋 이상·짧은 변 10% 이상인 읽은 블록을 InOneLine으로 묶음</summary>
        internal List<List<int>> KanaLines()
        {
            int n = _read.Count;
            var seed = new bool[n];
            for (int i = 0; i < n; i++)
            {
                var (b, text) = _read[i];
                seed[i] = !b.HandLettered && text.Any(TranslationCheck.IsKana) && text.Count(c => !char.IsWhiteSpace(c)) >= KanaSeedMinChars
                    && _glyph[i] >= _kanaSeed && Outside(i);
            }
            var line = Lines(_read, seed, _glyph);
            return Enumerable.Range(0, n).Where(i => seed[i]).GroupBy(i => line[i]).Select(l => l.ToList()).ToList();
        }

        /// <summary>입력: 씨앗 줄들 / 반환: 묶음들 — 맞닿은 묶음끼리 합치고 가까운 풍선 밖 글을 붙임 (바뀌지 않을 때까지)</summary>
        /// <remarks>틈 한도 = max(묶음의 가장 큰 글자, 짧은 변 3%), 작가 표기는 두 배. 합친 상자가 쪽 넓이의 절반을 넘으면 안 합침</remarks>
        internal List<Cluster> Grow(List<List<int>> seeds) => Grow(seeds.Select(line =>
        {
            var c = new Cluster();
            foreach (int u in line) c.Add(u, Box(u), _glyph[u]);
            return c;
        }).ToList());

        /// <summary>입력: 묶음들 / 반환: 같은 목록 — 맞닿은 묶음끼리 합치고 가까운 풍선 밖 글을 붙임 (바뀌지 않을 때까지)</summary>
        internal List<Cluster> Grow(List<Cluster> groups)
        {
            // 붙을 수 있는 블록 = 묶음 밖·글 있음·지어낸 글 아님 (풍선 밖인지는 닿을 때 봄)
            var free = Enumerable.Range(0, _glyph.Length).Where(u => !groups.Any(g => g.Units.Contains(u))
                && _glyph[u] >= EmbeddedTranslator.MisreadMaxPx && !string.IsNullOrWhiteSpace(Text(u))).ToList();
            for (bool changed = true; changed;)
            {
                changed = false;
                // 맞닿은 묶음끼리 합침 (로고 하나를 둘로 안 나눔)
                for (int a = 0; a < groups.Count; a++)
                    for (int z = groups.Count - 1; z > a; z--)
                    {
                        var (p, q) = (groups[a], groups[z]);
                        if (p.Gap(q.X1, q.Y1, q.X2, q.Y2) > Math.Max(Math.Max(p.MaxGlyph, q.MaxGlyph), _floor) || p.Area(q.X1, q.Y1, q.X2, q.Y2) > _areaMax) continue;
                        p.Absorb(q);
                        groups.RemoveAt(z);
                        changed = true;
                    }
                // 묶음 가까이의 풍선 밖 글을 붙임
                for (int k = 0; k < free.Count; k++)
                {
                    int u = free[k];
                    var b = Box(u);
                    double reach = Credit().IsMatch(Text(u)) ? CreditGapFactor : 1;
                    var into = groups.FirstOrDefault(g => g.Gap(b.X1, b.Y1, b.X2, b.Y2) <= Math.Max(g.MaxGlyph, _floor) * reach && g.Area(b.X1, b.Y1, b.X2, b.Y2) <= _areaMax);
                    if (into == null) continue;
                    // 풍선 안 글은 안 붙고 다시 보지도 않음
                    if (Outside(u)) { into.Add(u, b, _glyph[u]); changed = true; }
                    free.RemoveAt(k--);
                }
            }
            return groups;
        }

        /// <summary>입력: 묶음들·상자 없는 글자 덩어리 / 기능: 덩어리를 가까운 묶음에 붙임 / 반환: 하나라도 붙였는지</summary>
        /// <remarks>틈은 블록으로 된 묶음 상자에서 잼 — 붙은 덩어리를 타고 번지지 않게. 한도는 블록과 같음 (가장 큰 글자·짧은 변 3%·쪽의 절반).
        /// 풍선 판정은 안 함 — 그림 위의 제목 글자·검은 띠의 부제를 풍선 안으로 보는 일이 잦음</remarks>
        internal bool AttachInk(List<Cluster> groups, IReadOnlyList<Rect> ink)
        {
            var blocks = groups.Select(g => new Rect(g.X1, g.Y1, g.X2 - g.X1, g.Y2 - g.Y1)).ToList();
            bool any = false;
            foreach (var r in ink)
            {
                int k = Enumerable.Range(0, groups.Count).FirstOrDefault(i => Gap(blocks[i], r) <= Math.Max(groups[i].MaxGlyph, _floor)
                    && groups[i].Area(r.X, r.Y, r.Right, r.Bottom) <= _areaMax, -1);
                if (k < 0) continue;
                groups[k].AddInk(r);
                any = true;
            }
            return any;
        }

        /// <summary>입력: 두 상자 / 반환: 틈 (가로·세로로 떨어진 거리 중 큰 쪽, 겹치면 0)</summary>
        private static int Gap(Rect a, Rect b) =>
            Math.Max(Math.Max(0, Math.Max(b.X - a.Right, a.X - b.Right)), Math.Max(0, Math.Max(b.Y - a.Bottom, a.Y - b.Bottom)));

        /// <summary>입력: 묶음들 / 반환: 어느 묶음에도 안 든 읽은 블록 수 (지어낸 글은 안 셈)</summary>
        internal int Others(List<Cluster> groups) =>
            Enumerable.Range(0, _read.Count).Count(i => _glyph[i] >= EmbeddedTranslator.MisreadMaxPx && !groups.Any(g => g.Units.Contains(i)));

        /// <summary>입력: 묶음·번호·제목 쪽인지 / 반환: 내보낼 묶음 (조각과 글은 읽는 차례)</summary>
        internal TitleGroup Group(Cluster c, int id, bool titlePage)
        {
            var parts = ReadOrder(c.Units.Select(Box).ToList()).Select(k => c.Units[k])
                .Select(u => new TitlePart(new Rect(Box(u).X1, Box(u).Y1, Box(u).X2 - Box(u).X1, Box(u).Y2 - Box(u).Y1), Text(u))).ToList();
            // 덩어리는 블록 조각 뒤에 빈 글로 (위 → 아래)
            var ink = c.Ink.OrderBy(r => r.Y).ThenBy(r => r.X).ToList();
            parts.AddRange(ink.Select(r => new TitlePart(r, "")));
            var members = c.Units.Where(u => u < _read.Count).Order().ToList();
            var extras = c.Units.Where(u => u >= _read.Count).Select(u => u - _read.Count).Order().ToList();
            return new TitleGroup(id, new Rect(c.X1, c.Y1, c.X2 - c.X1, c.Y2 - c.Y1), members, extras, parts,
                JoinText(parts), titlePage, ink.Count == 0 ? null : ink);
        }
    }
}
