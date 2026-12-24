using NekoManga.Core.Engine;

namespace NekoManga.Core.Pipeline;

/// <summary>원본 언어 '자동': 읽은 글로 일본어·중국어 가운데 하나를 가림 (작업마다 한 언어 — 사용자 결정)</summary>
/// <remarks>블록마다 중국어 꼴·일본어 꼴을 가려 그 수로 정함.
/// 중국어판에는 일본어 글(효과음·작가 표기)이 남고 일본어 책에 한자뿐인 글은 드물어, 중국어 꼴이 절반이 안 돼도 중국어로 봄.
/// 일본어 읽기 엔진은 한자를 가나로 지어 읽어 못 가림 — 작업 시작 때는 중국어용 엔진으로 읽은 글을 봄</remarks>
internal static class SourceLanguage
{
    internal const string Japanese = "ja";
    internal const string Chinese = "zh";
    /// <summary>작업 시작 때 읽어 볼 쪽 수</summary>
    internal const int SamplePages = 8;
    /// <summary>가리는 데 필요한 표 수 (모자라면 못 가림)</summary>
    internal const int MinBlocks = 2;
    /// <summary>중국어 꼴: 이어져야 하는 한자 수</summary>
    internal const int HanRun = 4;
    /// <summary>일본어 꼴: 한자·가나 수의 하한</summary>
    internal const int JaLetters = 4;

    /// <summary>글 하나가 어느 언어 꼴인지</summary>
    /// <param name="text">읽은 글 (블록 하나)</param>
    /// <returns>가나 없이 한자가 넷 이상 이어지면 중국어, 한자·가나가 넷 이상이고 그 3할 이상이 가나면 일본어.
    /// 그 밖은 null (짧은 글·무늬를 읽은 글·낱 가나가 낀 한자 글). 글자를 세는 법은 <see cref="Letters"/></returns>
    internal static string? Looks(string text)
    {
        var (han, kana, run) = Letters(text);
        if (kana == 0) return run >= HanRun ? Chinese : null;
        return han + kana >= JaLetters && KanaHeavy(han, kana) ? Japanese : null;
    }

    /// <summary>글의 한자·가나 글자 수와 가장 긴 한자 토막을 셈</summary>
    /// <remarks>빈칸·숫자·대사에도 나오는 문장부호(늘임표·가운뎃점 포함)는 글자로 안 치고 토막도 안 끊음 — 한자 글의 줄표·말줄임 점이 가나로 읽혀도 가나가 아님</remarks>
    private static (int Han, int Kana, int Run) Letters(string text)
    {
        int han = 0, kana = 0, run = 0, longest = 0;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsDigit(c) || EmbeddedTranslator.PatternSoft.Contains(c)) continue;
            if (TranslationCheck.IsKanji(c)) { han++; longest = Math.Max(longest, ++run); continue; }
            run = 0;
            if (TranslationCheck.IsKana(c)) kana++;
        }
        return (han, kana, longest);
    }

    /// <summary>한자·가나 가운데 가나가 3할 이상인지 (일본어 글)</summary>
    private static bool KanaHeavy(int han, int kana) => kana * 10 >= (han + kana) * 3;

    /// <summary>글들의 표를 셈</summary>
    /// <returns>중국어 꼴·일본어 꼴 블록 수</returns>
    internal static (int Zh, int Ja) Tally(IEnumerable<string> texts)
    {
        int zh = 0, ja = 0;
        foreach (var text in texts)
        {
            var looks = Looks(text);
            if (looks == Chinese) zh++;
            else if (looks == Japanese) ja++;
        }
        return (zh, ja);
    }

    /// <summary>표로 언어를 정함</summary>
    /// <returns>중국어 꼴이 표의 4할 이상이면 중국어, 아니면 일본어. 표가 모자라면 null</returns>
    internal static string? Decide(int zh, int ja) => zh + ja < MinBlocks ? null : zh * 5 >= (zh + ja) * 2 ? Chinese : Japanese;

    /// <summary>읽어 볼 쪽을 고름</summary>
    /// <param name="pages">작업의 쪽 수</param>
    /// <returns>쪽 번호 (오름차순). 적으면 전부, 많으면 책을 고르게 나눈 토막마다 한가운데 쪽 (앞쪽만 보면 표지·작가 표기에 쏠림)</returns>
    internal static int[] Sample(int pages)
    {
        int count = Math.Clamp(pages, 0, SamplePages);
        return [.. Enumerable.Range(0, count).Select(i => (int)((2L * i + 1) * pages / (2 * count)))];
    }

    /// <summary>이미 읽은 글(식자 정보의 원문)이 어느 언어인지 — 글이 조금이어도 가림</summary>
    /// <remarks>맞는 엔진으로 읽어 번역한 글이라 블록 표가 아니라 글자를 모아 봄: 중국어 글에는 가나가 낱자로만 끼고 일본어 글은 가나가 절반을 넘음</remarks>
    /// <returns>가나가 한자·가나의 3할 이상이면 일본어, 아니면 중국어. 한자도 가나도 없으면 null</returns>
    internal static string? OfRead(IEnumerable<string> texts)
    {
        int han = 0, kana = 0;
        foreach (var text in texts)
        {
            var (h, k, _) = Letters(text);
            han += h;
            kana += k;
        }
        if (han + kana == 0) return null;
        return KanaHeavy(han, kana) ? Japanese : Chinese;
    }

    /// <summary>작업 시작 때 가린 결과</summary>
    /// <param name="Lang">가린 언어, 가릴 글이 모자라면 null</param>
    /// <param name="Zh">중국어 꼴 블록 수</param>
    /// <param name="Ja">일본어 꼴 블록 수</param>
    /// <param name="Pages">읽은 쪽 수</param>
    internal sealed record Found(string? Lang, int Zh, int Ja, int Pages);

    /// <summary>원고에서 고르게 뽑은 쪽을 읽어 원본 언어를 가림 (쪽마다 정하지 않고 표를 모아 한 번에)</summary>
    /// <param name="files">이번 작업의 원고 (차례대로)</param>
    /// <param name="read">쪽 하나를 중국어용 엔진으로 읽어 블록마다의 글을 돌려주는 함수</param>
    /// <returns>가린 결과. 못 읽는 쪽은 건너뜀 (그 쪽의 실패는 제 차례에 알림)</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    internal static async Task<Found> DetectAsync(IReadOnlyList<string> files, Func<string, CancellationToken, Task<IReadOnlyList<string>>> read, CancellationToken ct)
    {
        int zh = 0, ja = 0, pages = 0;
        foreach (int i in Sample(files.Count))
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<string> texts;
            try { texts = await read(files[i], ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { continue; }
            var (z, j) = Tally(texts);
            zh += z;
            ja += j;
            pages++;
        }
        return new Found(Decide(zh, ja), zh, ja, pages);
    }

    /// <summary>원본 언어가 '자동'이면 이미 읽은 글로 언어를 정해 넣은 설정을 돌려줌 (작업 밖의 길: 다시 지우기·화 전체 검수·보내기)</summary>
    /// <param name="blocks">식자 정보의 블록 (읽은 원문을 봄)</param>
    /// <returns>가렸으면 그 언어의 사본. 직접 고른 설정이거나 못 가리면 받은 설정 그대로</returns>
    internal static AppSettings Pin(AppSettings s, IEnumerable<TextBlockInfo> blocks) =>
        s.SourceIsAuto && OfRead(blocks.Select(b => b.SourceText ?? "")) is { } lang ? s.WithSource(lang) : s;

    /// <summary>원본 언어가 '자동'이면 그 결과들의 식자 정보로 언어를 정해 넣은 설정을 돌려줌</summary>
    /// <param name="outPaths">결과물 경로들 (한 화 — 식자 정보가 없는 쪽은 건너뜀)</param>
    /// <returns>가렸으면 그 언어의 사본. 직접 고른 설정이거나 못 가리면 받은 설정 그대로</returns>
    internal static AppSettings Pin(AppSettings s, IEnumerable<string> outPaths) =>
        s.SourceIsAuto ? Pin(s, outPaths.SelectMany(p => LetterSidecar.LoadRecord(p)?.Blocks ?? [])) : s;
}
