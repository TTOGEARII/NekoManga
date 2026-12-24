using System.Text;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>번역 답이 제목 후보의 어느 줄을 번역했는지 가림 — ChatGPT가 번역하지 않은 줄은 지우지도 덮지도 않으려고 (사용자 결정)</summary>
/// <remarks>ChatGPT는 상자 안의 글 가운데 한 덩이(큰 글자만·부제만)만 번역해 돌려줄 때가 있음.
/// 줄 = 글자 셋 이상인 힌트 하나, 또는 짧은 힌트끼리 한 줄로 이은 것 (한 글자씩 갈린 로고 조각). 빈 글 힌트 = 상자 없는 글자 덩어리</remarks>
internal static class TextCoverage
{
    /// <summary>글로 가리는 줄의 글자 수 하한 (그 아래는 곁의 줄을 따라감)</summary>
    internal const int DecidedLetters = 3;
    /// <summary>번역된 줄 = 줄 글자의 이 비율 이상이 답의 원문에 있음 (읽기 차이를 봐줌)</summary>
    internal const double CoveredShare = 0.5;
    /// <summary>답의 원문에 번역된 줄의 글로 설명 안 되는 글자가 가장 짧은 안 번역된 줄 글자 수의 이 비율 이상 남으면 그 줄도 읽은 것일 수 있음 — 가리지 않음</summary>
    internal const double ExtraShare = 0.5;
    /// <summary>같은 단으로 이어짐 = 단을 가로지르는 쪽으로 좁은 것의 이 비율 이상 겹침</summary>
    internal const double RunOverlap = 0.5;
    /// <summary>같은 단으로 이어짐 = 읽는 방향의 틈이 줄 굵기의 이 배 안</summary>
    internal const double RunGap = 2;
    /// <summary>번역된 줄의 상자가 안 번역된 줄을 이 비율 이상 덮으면 떼어 낼 수 없음</summary>
    internal const double BlockedShare = 0.5;

    /// <summary>가린 결과 — All: 다 번역됐거나 가릴 수 없음 (전처럼 다룸) · Some: 일부만 번역됨 · None: 번역된 줄을 떼어 낼 수 없음</summary>
    internal enum Kind { All, Some, None }

    /// <summary>가린 결과</summary>
    /// <param name="Lines">번역된 힌트 번호 (Some일 때만, 차례대로)</param>
    /// <param name="Box">번역된 힌트를 다 품는 상자 (Some일 때만)</param>
    internal sealed record Result(Kind Kind, IReadOnlyList<int> Lines, Rect Box);

    private static readonly Result Everything = new(Kind.All, [], default), Nothing = new(Kind.None, [], default);

    /// <summary>입력: 힌트 상자 (쪽 픽셀)·힌트 글 (덩어리는 빈 글)·답의 원문 / 반환: 번역된 힌트</summary>
    /// <remarks>글자 읽기가 틀려 줄이 안 번역된 것으로 보일 수 있어, 번역된 줄이 하나도 없거나 답의 원문에 번역된 줄로 설명 안 되는 글자가 많으면 가리지 않음</remarks>
    internal static Result Of(IReadOnlyList<Rect> boxes, IReadOnlyList<string> texts, string source)
    {
        var said = Letters(source).ToHashSet();
        if (said.Count == 0) return Everything;
        int n = boxes.Count;
        var letters = texts.Select(t => Letters(t).ToList()).ToList();
        // 짧은 힌트끼리만 한 줄로 이음 — 긴 힌트는 옆에 붙어 있어도 따로 가림 (무늬를 읽은 넓은 블록이 로고와 한 줄이 되지 않게)
        bool Short(int i) => letters[i].Count is > 0 and < DecidedLetters;
        var line = Enumerable.Range(0, n).ToArray();
        int Root(int i) { while (line[i] != i) i = line[i] = line[line[i]]; return i; }
        var blocks = boxes.Select(b => new DetectedBlock(b.X, b.Y, b.Right, b.Bottom, 0, true)).ToList();
        var glyph = Enumerable.Range(0, n).Select(i => TitleGroups.GlyphPx(blocks[i], texts[i])).ToArray();
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (Short(i) && Short(j) && TitleGroups.InOneLine(blocks[i], blocks[j], glyph[i], glyph[j])) line[Root(i)] = Root(j);
        // 글자 셋 이상인 줄만 글로 가림
        var decided = Enumerable.Range(0, n).Where(i => letters[i].Count > 0).GroupBy(Root)
            .Select(g => (Members: g.ToList(), Box: g.Select(i => boxes[i]).Aggregate((a, b) => a | b), Letters: g.SelectMany(i => letters[i]).ToList()))
            .Where(l => l.Letters.Count >= DecidedLetters).ToList();
        if (decided.Count == 0) return Everything;
        var covered = decided.Select(l => l.Letters.Count(said.Contains) >= CoveredShare * l.Letters.Count).ToList();
        if (!covered.Any(c => c)) return Everything;
        // 답의 원문에서 번역된 줄의 글로 설명 안 되는 글자 수
        var explained = decided.Where((_, k) => covered[k]).SelectMany(l => l.Letters).ToHashSet();
        int extra = said.Count(c => !explained.Contains(c));
        var lineBoxes = decided.Select(l => l.Box).ToList();
        // 글로 가린 줄이 다 번역됐으면 줄에 안 이어지는 상자 없는 덩어리만 따로 봄
        if (covered.All(c => c)) return LooseInk(boxes, letters, lineBoxes, covered, extra);
        // 답의 원문이 번역된 줄의 글로 설명돼야 함 — 남는 글자가 안 번역된 줄 하나를 채울 만하면 그 줄도 읽은 것일 수 있음 (글자 읽기가 틀린 줄·상자 없는 글)
        int shortest = decided.Where((_, k) => !covered[k]).Min(l => l.Letters.Count);
        if (extra >= ExtraShare * shortest) return Everything;

        var take = new bool[n];
        var inLine = new HashSet<int>();
        for (int k = 0; k < decided.Count; k++)
            foreach (int i in decided[k].Members)
            {
                inLine.Add(i);
                take[i] = covered[k];
            }
        for (int i = 0; i < n; i++)
        {
            if (inLine.Contains(i)) continue;
            // 짧은 줄·덩어리는 같은 단으로 이어지는 줄을 따라감 — 그런 줄이 없으면 원문으로 남김
            int owner = Owner(boxes[i], lineBoxes, covered);
            take[i] = owner >= 0 && covered[owner];
        }
        var lines = Enumerable.Range(0, n).Where(i => take[i]).ToList();
        var box = lines.Select(i => boxes[i]).Aggregate((a, b) => a | b);
        // 번역된 줄의 상자가 안 번역된 줄을 덮으면 그림이 그 줄을 덮음
        for (int k = 0; k < decided.Count; k++)
            if (!covered[k] && Share(lineBoxes[k], box) >= BlockedShare) return Nothing;
        return new Result(Kind.Some, lines, box);
    }

    /// <summary>입력: 힌트 상자·힌트 글자·줄 상자·줄마다 번역됐는지 (다 번역됨)·답의 원문에 남는 글자 수 / 반환: 줄에 안 이어지는 상자 없는 덩어리를 뺀 힌트 (뺄 것이 없으면 All)</summary>
    /// <remarks>덩어리는 글을 몰라 답이 읽었는지 글자로 못 가림 — 남는 글자가 가장 작은 덩어리의 글자 수 어림의 절반을 못 채우면 안 읽은 것으로 보고 원문으로 남김.
    /// 번역된 자리의 상자가 덩어리를 덮으면 떼어 낼 수 없어 전처럼 다 지움 (덩어리가 글자인지도 모름)</remarks>
    private static Result LooseInk(IReadOnlyList<Rect> boxes, List<List<char>> letters, List<Rect> lineBoxes, List<bool> covered, int extra)
    {
        var loose = Enumerable.Range(0, boxes.Count).Where(i => letters[i].Count == 0 && Owner(boxes[i], lineBoxes, covered) < 0).ToList();
        if (loose.Count == 0 || extra >= ExtraShare * loose.Min(i => InkLetters(boxes[i]))) return Everything;
        var lines = Enumerable.Range(0, boxes.Count).Where(i => !loose.Contains(i)).ToList();
        var box = lines.Select(i => boxes[i]).Aggregate((a, b) => a | b);
        return loose.Any(i => Share(boxes[i], box) >= BlockedShare) ? Everything : new Result(Kind.Some, lines, box);
    }

    /// <summary>입력: 덩어리 상자 / 반환: 든 글자 수 어림 (긴 변 ÷ 짧은 변 — 한 줄로 늘어선 글자)</summary>
    private static double InkLetters(Rect r) => (double)Math.Max(r.Width, r.Height) / Math.Max(1, Math.Min(r.Width, r.Height));

    /// <summary>입력: 글 / 반환: 견줄 글자 (글자·숫자만, 폭·대소문자를 맞춤)</summary>
    private static IEnumerable<char> Letters(string text) => text.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant);

    /// <summary>입력: 힌트 상자·줄 상자들·줄마다 번역됐는지 / 반환: 같은 단으로 이어지는 줄 가운데 가장 많이 겹치는 줄의 번호 (같으면 번역된 줄), 없으면 -1</summary>
    private static int Owner(Rect hint, List<Rect> lines, List<bool> covered)
    {
        int best = -1;
        double bestShare = 0;
        for (int k = 0; k < lines.Count; k++)
        {
            var l = lines[k];
            bool vertical = l.Height >= l.Width;
            // 단을 가로지르는 쪽의 겹침과 읽는 방향의 틈
            int overlap = vertical ? Math.Min(hint.Right, l.Right) - Math.Max(hint.X, l.X) : Math.Min(hint.Bottom, l.Bottom) - Math.Max(hint.Y, l.Y);
            int mine = vertical ? hint.Width : hint.Height, theirs = vertical ? l.Width : l.Height;
            int gap = vertical ? Math.Max(0, Math.Max(hint.Y - l.Bottom, l.Y - hint.Bottom)) : Math.Max(0, Math.Max(hint.X - l.Right, l.X - hint.Right));
            if (overlap < RunOverlap * Math.Min(mine, theirs) || gap > RunGap * theirs) continue;
            double share = (double)overlap / mine;
            if (best < 0 || share > bestShare || (share == bestShare && covered[k] && !covered[best])) (best, bestShare) = (k, share);
        }
        return best;
    }

    /// <summary>입력: 두 상자 / 반환: a 넓이 가운데 b와 겹친 비율</summary>
    private static double Share(Rect a, Rect b)
    {
        var both = a & b;
        return both.Width <= 0 || both.Height <= 0 ? 0 : (double)both.Width * both.Height / Math.Max(1, (double)a.Width * a.Height);
    }
}
