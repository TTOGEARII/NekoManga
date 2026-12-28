namespace NekoManga.Core.Library;

/// <summary>이름의 자연 정렬 (숫자는 값으로 견줌: 2 &lt; 10). 쪽 파일의 차례를 정함</summary>
/// <remarks>탐색기 정렬(StrCmpLogicalW)은 Windows 설정을 타서 안 씀 (같은 폴더는 어디서 돌려도 같은 차례여야 캐시·맞춤이 안 흔들림)</remarks>
public static class NaturalSort
{
    /// <summary>자연 정렬 비교자</summary>
    public static readonly IComparer<string> Comparer = Comparer<string>.Create(Compare);

    /// <summary>두 이름을 견줌</summary>
    /// <param name="a">이름</param>
    /// <param name="b">이름</param>
    /// <returns>a가 앞이면 음수, 뒤면 양수, 글자까지 똑같을 때만 0</returns>
    public static int Compare(string a, string b)
    {
        int i = 0, j = 0, padding = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                // 숫자 덩어리끼리는 값으로 견줌 (앞의 0을 떼고 길이 → 글자 순)
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var da = a.AsSpan(si, i - si).TrimStart('0');
                var db = b.AsSpan(sj, j - sj).TrimStart('0');
                if (da.Length != db.Length) return da.Length < db.Length ? -1 : 1;
                int byDigit = da.SequenceCompareTo(db);
                if (byDigit != 0) return byDigit;
                // 값이 같으면 0이 많은 쪽이 먼저 (끝까지 같을 때만 씀)
                if (padding == 0) padding = (j - sj).CompareTo(i - si);
                continue;
            }
            // 글자는 대소문자 없이 견줌
            char ca = char.ToUpperInvariant(a[i]), cb = char.ToUpperInvariant(b[j]);
            if (ca != cb) return ca < cb ? -1 : 1;
            i++; j++;
        }
        if (i < a.Length) return 1;    // b가 a의 머리 → b가 먼저
        if (j < b.Length) return -1;
        return padding != 0 ? padding : string.CompareOrdinal(a, b);
    }
}
