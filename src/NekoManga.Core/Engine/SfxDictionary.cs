using System.Text;
using System.Text.Json;

namespace NekoManga.Core.Engine;

/// <summary>내장 의성어·의태어 사전 (한국어 목표만). 흔한 효과음은 번역기에 보내기 전에 여기서 바로 옮김</summary>
/// <remarks>표는 <c>Lang\sfx_ja_ko.json</c>. 번역기가 "ドキドキ"를 설명문으로 옮기거나 원문을 돌려줘서 둠 (CarrotMangaTranslator 참고).
/// 열쇠는 <see cref="Normalize"/>로 맞추고, 되풀이("ドキドキドキ")는 단위로 접어 번역도 그만큼 되풀이함</remarks>
public static class SfxDictionary
{
    /// <summary>일본어 → 한국어 표 (처음 쓸 때 읽음)</summary>
    private static readonly Lazy<Dictionary<string, string>> Ko = new(() => Load("sfx_ja_ko.json"));

    /// <summary>효과음 원문의 내장 번역을 찾음</summary>
    /// <returns>번역. 표에 없거나 한국어가 아니면 null (번역기로 보냄)</returns>
    public static string? Lookup(string source, string targetLang)
    {
        if (LangCode.Primary(targetLang) != "ko") return null;   // 표는 한국어뿐
        var key = Normalize(source);
        if (key.Length == 0) return null;
        var table = Ko.Value;
        if (table.TryGetValue(key, out var hit)) return hit;

        // 되풀이: 짧은 단위를 k번 쓴 꼴이면 표의 번역 조각을 k번(최대 6) 되풀이
        for (int ul = 1; ul <= key.Length / 2; ul++)
        {
            if (key.Length % ul != 0) continue;
            var unit = key[..ul];
            int k = key.Length / ul;
            if (string.Concat(Enumerable.Repeat(unit, k)) != key) continue;
            for (int m = 1; m <= 3 && m < k; m++)
            {
                if (!table.TryGetValue(string.Concat(Enumerable.Repeat(unit, m)), out var ko)) continue;
                var koUnit = UnitOf(ko, m);
                return koUnit == null ? ko : string.Concat(Enumerable.Repeat(koUnit, Math.Min(k, 6)));
            }
            break;
        }
        return null;
    }

    /// <summary>번역 <paramref name="ko"/>가 같은 조각 m개로 된 꼴이면 그 조각을 돌려줌 ("두근두근", 2 → "두근")</summary>
    /// <param name="ko">표의 번역</param>
    /// <param name="m">조각 수</param>
    /// <returns>조각. 그런 꼴이 아니면 null (되풀이 없이 그대로 씀)</returns>
    private static string? UnitOf(string ko, int m)
    {
        if (m == 1) return ko;
        if (ko.Length % m != 0) return null;
        var u = ko[..(ko.Length / m)];
        return string.Concat(Enumerable.Repeat(u, m)) == ko ? u : null;
    }

    /// <summary>찾기 열쇠를 만듦: NFKC → 히라가나 → 공백·문장부호·기호 제거, 장음은 하나로 접고 끝의 것은 뗌</summary>
    /// <remarks>장음을 남겨서 ガーン ≠ ガン, 끝 장음을 떼서 ドキドキ〜 = ドキドキ</remarks>
    /// <returns>정규화한 열쇠</returns>
    public static string Normalize(string s)
    {
        var t = (s ?? "").Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(t.Length);
        foreach (var raw in t)
        {
            char ch = raw;
            if (ch is 'ー' or '〜' or '～' or '~' or '-' or '―' or '－')   // NFKC가 ～를 ~로 바꾸므로 ~도 장음으로 봄
            {
                if (sb.Length > 0 && sb[^1] != 'ー') sb.Append('ー');
                continue;
            }
            if (ch is >= 'ァ' and <= 'ヶ') ch = (char)(ch - 0x60);   // 가타카나 ァ~ヶ → 히라가나 (코드 0x60 차이)
            if (char.IsWhiteSpace(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch) || char.IsControl(ch)) continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        while (sb.Length > 0 && sb[^1] == 'ー') sb.Length--;
        return sb.ToString();
    }

    /// <summary>내장 JSON 표를 읽어 정규화한 열쇠로 담음</summary>
    /// <param name="file">Lang 폴더의 표 파일 이름</param>
    /// <returns>열쇠 → 번역 표 (파일이 없으면 빈 표)</returns>
    private static Dictionary<string, string> Load(string file)
    {
        var table = new Dictionary<string, string>();
        using var stream = typeof(SfxDictionary).Assembly.GetManifestResourceStream($"NekoManga.Core.Lang.{file}");
        if (stream == null) return table;
        using var doc = JsonDocument.Parse(stream);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (p.Name.StartsWith('_') || p.Value.ValueKind != JsonValueKind.String) continue;   // "_"로 시작하는 항목은 설명이라 건너뜀
            var key = Normalize(p.Name);
            var value = (p.Value.GetString() ?? "").Trim();
            if (key.Length > 0 && value.Length > 0) table.TryAdd(key, value);   // 정규화로 겹치는 열쇠는 먼저 적은 것 우선
        }
        return table;
    }
}
