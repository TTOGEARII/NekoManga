using System.Text;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Pipeline;

/// <summary>풍선에 그려진 줄대로 줄을 바꿔 보이는 글 — 결과 창의 번역 칸에 보이는 글과 블록에 적을 글을 오감 (사용자 결정: 칸의 줄 = 대사의 줄)</summary>
/// <remarks>글자만 고치면 자동 줄 나눔 그대로고, 사용자가 줄을 나누거나 합치면 그때부터 칸의 줄이 곧 그리는 줄</remarks>
public sealed class DrawnText
{
    /// <summary>자동으로 나뉜 줄 하나의 줄바꿈</summary>
    /// <param name="At">보이는 글에서의 자리</param>
    /// <param name="Gap">줄바꿈이 대신한 빈칸 (어절 가운데서 꺾였으면 빈 글)</param>
    private readonly record struct Break(int At, string Gap);

    private readonly IReadOnlyList<Break> _breaks;

    private DrawnText(string shown, string text, bool byHand, IReadOnlyList<Break> breaks) => (Shown, Text, ByHand, _breaks) = (shown, text, byHand, breaks);

    /// <summary>칸에 보이는 글 (줄바꿈은 \n)</summary>
    public string Shown { get; }

    /// <summary>블록에 적을 글 (자동으로 나뉜 줄의 줄바꿈은 원래의 빈칸으로)</summary>
    public string Text { get; }

    /// <summary>사용자가 칸에서 줄을 나누거나 합쳤는지 (그러면 Text = Shown)</summary>
    public bool ByHand { get; }

    /// <summary>입력: 글 / 반환: 적힌 그대로 보이는 글</summary>
    public static DrawnText Plain(string text) => new(text, text, false, []);

    /// <summary>블록의 글을 그려진 줄대로 나눠 보임</summary>
    /// <param name="b">블록</param>
    /// <param name="lines">그 블록이 그려진 줄들 (TextRenderer.Render가 돌려준 것)</param>
    /// <returns>나눠 보인 글 — 직접 나눈 줄·글자를 세로로 쌓는 효과음·이 글의 줄이 아닌 것(아직 다시 안 그림, 숨김)은 적힌 그대로</returns>
    public static DrawnText Of(TextBlockInfo b, IReadOnlyList<string> lines)
    {
        string text = b.Translation.Replace("\r\n", "\n");
        if (b.ManualLines || (b.Sfx && b.Vertical)) return Plain(text);
        var shown = new StringBuilder(text.Length);
        var breaks = new List<Break>();
        int at = 0;   // 글에서 다음에 볼 자리
        for (int n = 0; n < lines.Count; n++)
        {
            // 줄이 바뀌는 자리의 빈칸은 줄바꿈으로 (적어 둔 줄바꿈이 있으면 그대로)
            if (n > 0)
            {
                int end = at;
                while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
                if (!text.AsSpan(at, end - at).Contains('\n'))
                {
                    breaks.Add(new Break(shown.Length, text[at..end]));
                    shown.Append('\n');
                    at = end;
                }
            }
            // 줄의 글자를 글에서 차례대로 맞춰 봄 (식자는 겹친 빈칸을 줄이니 빈칸은 안 견줌)
            foreach (char c in lines[n])
            {
                if (char.IsWhiteSpace(c)) continue;
                while (at < text.Length && char.IsWhiteSpace(text[at])) shown.Append(text[at++]);
                if (at >= text.Length || text[at] != c) return Plain(text);
                shown.Append(text[at++]);
            }
        }
        // 줄들에 없는 글자가 남았으면 이 글의 줄이 아님
        if (!string.IsNullOrWhiteSpace(text[at..])) return Plain(text);
        return new DrawnText(shown.Append(text, at, text.Length - at).ToString(), text, false, breaks);
    }

    /// <summary>칸의 글이 바뀐 것을 받아 적음</summary>
    /// <param name="now">바뀐 뒤 칸의 글 (줄바꿈은 \n)</param>
    /// <returns>새 글 — 줄바꿈을 새로 넣었거나 글자는 둔 채 두 줄을 합쳤으면 그 줄 그대로(ByHand), 아니면 자동으로 나뉜 줄바꿈을 원래의 빈칸으로 되돌린 글</returns>
    public DrawnText Typed(string now)
    {
        if (now == Shown) return this;
        // 바뀐 자리 = 앞뒤로 같은 데를 뺀 가운데
        int most = Math.Min(Shown.Length, now.Length), head = 0, tail = 0;
        while (head < most && Shown[head] == now[head]) head++;
        while (tail < most - head && Shown[^(tail + 1)] == now[^(tail + 1)]) tail++;
        var (before, after) = (Shown[head..^tail], now[head..^tail]);
        // 글 끝에 붙여 넣은 글에 딸려 온 줄 끝은 줄 나누기가 아님
        if (tail == 0 && !string.IsNullOrWhiteSpace(after)) after = after.TrimEnd();
        if (ByHand || after.Contains('\n') || Joins(before, after, Shown[..head], Shown[^tail..])) return new DrawnText(now, now, true, []);

        // 남은 줄바꿈의 자리를 옮김
        int shift = now.Length - Shown.Length;
        var breaks = _breaks.Where(b => b.At < head).Concat(_breaks.Where(b => b.At >= Shown.Length - tail).Select(b => b with { At = b.At + shift })).ToList();
        var text = new StringBuilder(now);
        foreach (var (at, gap) in breaks.AsEnumerable().Reverse())
        {
            // 줄 끝이나 다음 줄 앞에 빈칸을 쳤으면 그것이 원래의 빈칸을 대신함
            bool spaced = (at > 0 && now[at - 1] == ' ') || (at + 1 < now.Length && now[at + 1] == ' ');
            text.Remove(at, 1).Insert(at, spaced ? "" : gap);
        }
        return new DrawnText(now, text.ToString().TrimEnd('\n'), false, breaks);
    }

    /// <summary>입력: 없앤 글·넣은 글·그 앞뒤의 글 / 반환: 글자는 둔 채 두 줄을 합친 것인지 (글자가 없는 줄을 지운 것은 아님)</summary>
    private static bool Joins(string before, string after, string above, string below) =>
        before.Contains('\n') && string.IsNullOrWhiteSpace(before) && string.IsNullOrWhiteSpace(after)
        && !string.IsNullOrWhiteSpace(above[(above.LastIndexOf('\n') + 1)..]) && !string.IsNullOrWhiteSpace(below.Split('\n')[0]);

    /// <summary>직접 나눈 줄을 도로 이어 붙임 (다시 자동으로 나눌 글)</summary>
    /// <param name="text">줄을 직접 나눈 글</param>
    /// <param name="machine">번역기가 낸 글 (모르면 빈 글)</param>
    /// <returns>번역기의 글에서 줄만 나눈 것이면 그 글 (어절 가운데서 나눈 줄이 벌어지지 않게), 아니면 줄바꿈을 빈칸으로 바꾼 글</returns>
    public static string Joined(string text, string machine)
    {
        static string Letters(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));
        return Letters(text) == Letters(machine) ? machine : string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>커서를 줄이 다르게 나뉜 같은 글로 옮김</summary>
    /// <param name="from">앞의 글</param>
    /// <param name="caret">앞의 글에서 커서의 자리</param>
    /// <param name="to">새 글</param>
    /// <returns>새 글에서 앞의 글자 수가 같은 자리 (글자 뒤에 친 빈칸도 있는 만큼 건너뜀)</returns>
    public static int CaretIn(string from, int caret, string to)
    {
        var passed = from.AsSpan(0, Math.Clamp(caret, 0, from.Length));
        int letters = 0, spaces = 0, at = 0;
        foreach (char c in passed)
            if (char.IsWhiteSpace(c)) spaces++;
            else (letters, spaces) = (letters + 1, 0);
        for (; letters > 0 && at < to.Length; at++)
            if (!char.IsWhiteSpace(to[at])) letters--;
        for (; spaces > 0 && at < to.Length && char.IsWhiteSpace(to[at]); at++) spaces--;
        return at;
    }
}
