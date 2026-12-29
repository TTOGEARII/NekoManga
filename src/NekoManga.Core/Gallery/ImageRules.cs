using System.Globalization;
using System.Text.RegularExpressions;

namespace NekoManga.Core.Gallery;

/// <summary>쪽 그림과 표지의 주소를 짓는 규칙</summary>
/// <remarks>사이트가 자주 바꾸는 규칙 파일(번호 목록·기본값·길의 앞머리)은 실행하지 않고 글로 읽어 풀고, 해시로 주소를 짓는 법은 여기 옮겨 적음.
/// 해시의 끝 글자 + 그 앞 두 글자를 16진 번호로 읽어, 번호가 목록에 있는지로 하위 이름을 고름</remarks>
public sealed class ImageRules
{
    /// <summary>하위 이름을 고르는 값의 상한 (영문자 하나로 짓는 이름이라 이보다 크면 규칙이 바뀐 것)</summary>
    private const int MaxPick = 20;

    private readonly Dictionary<int, int> _picks;   // 번호 → 하위 이름을 고르는 값
    private readonly int _default;
    private readonly string _head, _domain;

    private ImageRules(Dictionary<int, int> picks, int other, string head, string domain) => (_picks, _default, _head, _domain) = (picks, other, head, domain);

    /// <summary>입력: 규칙 파일의 글·그림 도메인 / 반환: 규칙 (번호 목록·기본값·길의 앞머리 가운데 하나라도 없으면 던짐)</summary>
    public static ImageRules Parse(string js, string imageDomain)
    {
        // 길의 앞머리: b: '1700000000/' (길만 — 다른 주소면 안 받음)
        var head = Regex.Match(js, @"\bb:\s*'((?:[A-Za-z0-9_-]+/)+)'");
        var picks = new Dictionary<int, int>();
        var waiting = new List<int>();   // 값을 기다리는 번호들
        int? other = null;
        // 번호(case n:)와 값(o = n)을 나온 차례로 훑음 — 번호가 나오기 전의 값은 기본값, 그 뒤의 값은 앞에 모인 번호들의 것
        foreach (Match m in Regex.Matches(js, @"\bcase\s+(\d{1,5})\s*:|\bo\s*=\s*(\d{1,3})\b"))
        {
            if (m.Groups[1].Success) { waiting.Add(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)); continue; }
            int value = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            if (value > MaxPick) throw Shape();
            if (waiting.Count == 0) other ??= value;
            foreach (var n in waiting) picks[n] = value;
            waiting.Clear();
        }
        if (!head.Success || other == null || picks.Count == 0 || waiting.Count > 0) throw Shape();
        return new ImageRules(picks, other.Value, head.Groups[1].Value, imageDomain);

        static GalleryException Shape() => GalleryException.Shape(Loc.T("그림 주소의 규칙"));
    }

    /// <summary>입력: 쪽의 해시 / 반환: 쪽 그림(webp)의 주소</summary>
    public string PageUrl(string hash)
    {
        int n = NumberOf(hash);
        return string.Create(CultureInfo.InvariantCulture, $"https://w{1 + PickOf(n)}.{_domain}/{_head}{n}/{hash}.webp");   // loc:none
    }

    /// <summary>입력: 첫 쪽의 해시 / 반환: 표지(작은 webp)의 주소</summary>
    public string CoverUrl(string hash) =>
        $"https://{(char)('a' + PickOf(NumberOf(hash)))}tn.{_domain}/webpbigtn/{hash[^1]}/{hash[^3..^1]}/{hash}.webp";   // loc:none

    private int PickOf(int number) => _picks.GetValueOrDefault(number, _default);

    /// <summary>해시의 끝 글자 + 그 앞 두 글자를 16진으로 읽은 번호</summary>
    private static int NumberOf(string hash) => int.Parse($"{hash[^1]}{hash[^3..^1]}", NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}
