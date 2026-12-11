namespace NekoManga.Core.Engine;

/// <summary>중국어 원고의 읽기 손질: 한자를 닮은 가나로 읽힌 글자를 한자로 되돌림 (才 → オ, 了 → ろ)</summary>
/// <remarks>글자 읽기 엔진(PP-OCRv6 manga)은 일본어도 읽어서 닮은 글자를 가나로 내기도 함. 중국어 글에는 가나가 없으니
/// 한자가 으뜸인 글에서 홀로 낀 닮은 가나만 바꿈 (가나가 이어진 낱말·가나뿐인 효과음은 일본어 그대로)</remarks>
internal static class HanLookalikes
{
    /// <summary>닮은 가나 → 한자</summary>
    private static readonly Dictionary<char, char> Twins = new()
    {
        ['オ'] = '才', ['カ'] = '力', ['ロ'] = '口', ['ニ'] = '二', ['エ'] = '工', ['タ'] = '夕', ['ト'] = '卜', ['ハ'] = '八', ['ヌ'] = '又',
        ['ろ'] = '了', ['る'] = '了',
    };

    /// <summary>한자 글에 홀로 낀 닮은 가나를 한자로 바꿈</summary>
    /// <param name="text">읽은 글</param>
    /// <returns>고친 글 (바꿀 것이 없으면 받은 글 그대로)</returns>
    internal static string Fix(string text)
    {
        // 표의 가나가 없거나 중국어 글이 아니면 (가나뿐인 효과음·잡음) 그대로
        if (!text.Any(Twins.ContainsKey) || !EmbeddedTranslator.LooksLikeSource(text, "zh")) return text;
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!Twins.TryGetValue(text[i], out char han)) continue;
            // 앞이나 뒤가 가나면 일본어 낱말의 일부
            if (i > 0 && TranslationCheck.IsKana(text[i - 1]) || i + 1 < text.Length && TranslationCheck.IsKana(text[i + 1])) continue;
            chars[i] = han;
        }
        return new string(chars);
    }
}
