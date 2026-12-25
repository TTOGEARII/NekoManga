namespace NekoManga.Core.Engine;

/// <summary>번역기에 글과 같이 넘기는 옵션. CarrotMangaTranslator 참고 (사용자 결정)</summary>
/// <param name="Glossary">용어집 (원문 → 번역, 반드시 이대로)</param>
/// <param name="Context">앞 쪽의 대사 (문맥용, 번역 안 함)</param>
/// <param name="Sfx">효과음이면 true (짧은 의성어로 옮김)</param>
public sealed record TranslateOptions(
    IReadOnlyList<(string Source, string Target)> Glossary,
    IReadOnlyList<(string Source, string Translation)> Context,
    bool Sfx)
{
    public static readonly TranslateOptions None = new([], [], false);

    /// <summary>작품 지침 (경칭·톤·작품 메모·인물 메모). LLM 번역기의 대사 요청에만 씀</summary>
    public TranslateGuide Guide { get; init; } = TranslateGuide.Default;
    /// <summary>풍선 한가운데의 쪽 안 자리 (%, 왼쪽 위가 0,0), 줄마다. 줄 수와 같을 때만 줄 앞에 붙여 보냄 (이어지는 풍선을 번역기가 알게)</summary>
    public IReadOnlyList<(int X, int Y)>? Places { get; init; }
    /// <summary>쪽 그림 (JPEG). 설정에서 켰을 때만 (기본 끔), 그림을 읽는 모델에 글과 같이 보냄</summary>
    public byte[]? PageImage { get; init; }
    /// <summary>소리 글씨 줄에 &lt;SFX&gt; 표시를 붙이게 함 (LLM 번역기의 대사 요청만 — 풍선 밖 효과음을 원문으로 두려고)</summary>
    public bool MarkSfx { get; init; }
    /// <summary>쪽 그림 통째 (JPEG, 원고 크기). 쪽 그림을 보고 번역하는 번역기(ChatGPT 대사 번역)에만 붙임</summary>
    public byte[]? Scan { get; init; }
    /// <summary><see cref="Scan"/>의 크기 (px)</summary>
    public (int Width, int Height) ScanSize { get; init; }
    /// <summary>블록 상자 (원고 px), 줄마다. <see cref="Scan"/>과 같이 붙임</summary>
    public IReadOnlyList<OpenCvSharp.Rect>? Boxes { get; init; }
    /// <summary>원고 크기 (px): <see cref="Boxes"/>의 좌표 틀</summary>
    public (int Width, int Height) PageSize { get; init; }
}

/// <summary>작품 지침 (설정의 값 그대로)</summary>
/// <param name="Honorifics">경칭: "Keep" (그대로, 기본) | "Natural" (목표 언어에서 자연스럽게) | "Drop" (뺌)</param>
/// <param name="Tone">말투: "Natural" (자연스러운 입말, 기본) | "Literal" (원문에 가깝게)</param>
/// <param name="Notes">작품 메모 (자유 글)</param>
/// <param name="Characters">인물과 말투</param>
public sealed record TranslateGuide(string Honorifics, string Tone, string Notes, IReadOnlyList<(string Name, string Voice)> Characters)
{
    /// <summary>프롬프트에 넣는 상한 (설정 칸에는 더 적어도 됨): 인물은 앞에서부터 MaxCharacters명, 메모는 MaxNotesChars자까지</summary>
    public const int MaxCharacters = 60, MaxNotesChars = 4000;

    public static readonly TranslateGuide Default = new("Keep", "Natural", "", []);

    /// <summary>인물 메모를 읽음. 한 줄에 하나 "이름=말투" (탭도 됨, #은 주석). 용어집과 같은 규칙</summary>
    /// <param name="text">설정의 인물 메모 글</param>
    /// <returns>(이름, 말투) 목록</returns>
    public static List<(string Name, string Voice)> ParseCharacters(string? text) => Glossary.Parse(text);
}

/// <summary>용어집 글 읽기와, 지시문을 못 주는 번역기(Google·DeepL)용 원문 치환</summary>
public static class Glossary
{
    /// <summary>용어집 글을 읽음. 한 줄에 하나 "원문=번역" (탭도 됨, #으로 시작하면 주석)</summary>
    /// <param name="text">설정의 용어집 글</param>
    /// <returns>(원문, 번역) 목록</returns>
    public static List<(string Source, string Target)> Parse(string? text)
    {
        var list = new List<(string Source, string Target)>();
        if (string.IsNullOrWhiteSpace(text)) return list;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int sep = line.IndexOf('\t');
            if (sep < 0) sep = line.IndexOf('=');
            if (sep <= 0) continue;
            var src = line[..sep].Trim();
            var tgt = line[(sep + 1)..].Trim();
            if (src.Length == 0 || tgt.Length == 0) continue;
            list.Add((src, tgt));
        }
        return list;
    }

    /// <summary>원문 속 용어를 번역어로 바꿈. 긴 용어부터 (짧은 용어가 긴 용어의 일부일 때 긴 쪽이 먼저 맞아야 해서)</summary>
    /// <remarks>원문에 다른 언어 낱말이 끼는 셈이라 Google·DeepL이 앞뒤를 어색하게 옮길 수 있음. LLM 번역기는 치환 대신 지시문으로 넘김</remarks>
    /// <returns>용어를 바꾼 원문</returns>
    public static string ApplySource(string text, IReadOnlyList<(string Source, string Target)> glossary)
    {
        if (glossary.Count == 0 || string.IsNullOrEmpty(text)) return text;
        foreach (var (src, tgt) in glossary.OrderByDescending(g => g.Source.Length))
            text = text.Replace(src, tgt, StringComparison.Ordinal);
        return text;
    }
}

/// <summary>번역문 검증 (Carrot 규칙): 비면 안 되고, 목표 언어 글자가 있어야 하며, 원문 글자(가나·한자)가 남으면 안 됨. 효과음은 <see cref="SfxMaxChars"/>자 안</summary>
/// <remarks>목표가 일본어면 검사 안 하고, 중국어면 가나만 막음 (한자를 씀). 실패한 줄은 호출부(EmbeddedTranslator)가 다시 물음</remarks>
public static class TranslationCheck
{
    /// <summary>효과음 번역의 글자 수 상한 (한국 만화 효과음은 보통 2~6자, 넘으면 번역기가 설명을 붙인 것)</summary>
    public const int SfxMaxChars = 12;

    /// <summary>번역문이 검증을 통과하는지 봄</summary>
    /// <param name="sfx">효과음이면 true (글자 수 상한을 검)</param>
    /// <param name="source">원문 (있으면). 한글이 없어도 원문이 가나·한자 두 자 이하의 짧은 글("OK"·"3")이면 옮길 게 없어 그대로가 맞음</param>
    /// <returns>통과하면 true</returns>
    public static bool IsAcceptable(string? translation, string targetLang, bool sfx, string? source = null)
    {
        var t = (translation ?? "").Trim();
        if (t.Length == 0) return false;
        if (sfx && t.Length > SfxMaxChars) return false;
        if (LangCode.IsJapanese(targetLang)) return true;
        if (LangCode.IsChinese(targetLang)) return !t.Any(IsKana);
        if (t.Any(c => IsKana(c) || IsKanji(c))) return false;
        if (LangCode.Primary(targetLang) == "ko" && !t.Any(c => c is >= '가' and <= '힣'))   // 한글이 없으면 거부 (원문이 짧은 가나·한자 글이면 통과)
            return source != null && source.Count(c => IsKana(c) || IsKanji(c)) <= 2;
        return true;
    }

    /// <summary>한자(CJK 통합 한자 + 확장 A)인지. EmbeddedTranslator.LooksLikeSource와 같은 범위</summary>
    internal static bool IsKanji(char ch) => ch is (>= '一' and <= '鿿') or (>= '㐀' and <= '䶿');
    /// <summary>가나(히라가나·가타카나·반각 가타카나)인지. 장음 기호 ー도 포함 (한국어·영어 번역문은 PolishTranslation이 먼저 ~로 바꿈)</summary>
    internal static bool IsKana(char ch) => ch is (>= 'ぁ' and <= 'ヿ') or (>= 'ｦ' and <= 'ﾟ');
}
