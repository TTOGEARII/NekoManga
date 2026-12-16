using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 전처리 (Carrot 377709c preprocess.ts를 옮김) — 원본을 Node로 돌린 골든과 비트까지 같아야 함</summary>
public class KoharuPrepTests
{
    public static IEnumerable<object[]> PrepCases() => KoharuGolden.Ids("prep.cases");

    [Theory]
    [MemberData(nameof(PrepCases))]
    public void ToRgbChw_MatchesCarrot(string id)
    {
        var c = KoharuGolden.Case("prep.cases", id);
        int w = c.GetProperty("w").GetInt32(), h = c.GetProperty("h").GetInt32(), canvas = c.GetProperty("canvas").GetInt32();
        var expected = KoharuGolden.Case("prep.golden", id).GetProperty("values").EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();

        var got = KoharuPrep.ToRgbChw(KoharuGolden.Pixels(w * h * 4), w, h, 4, canvas);

        Assert.Equal(expected.Length, got.Length);
        for (int i = 0; i < got.Length; i++)
            Assert.True(BitConverter.SingleToInt32Bits(expected[i]) == BitConverter.SingleToInt32Bits(got[i]), $"{id}[{i}]: {expected[i]} != {got[i]}");
    }

    [Fact]
    public void ToRgbChw_BgrAndBgra_GiveTheSameTensor()
    {
        var bgra = KoharuGolden.Pixels(9 * 6 * 4);
        var bgr = new byte[9 * 6 * 3];
        for (int p = 0; p < 9 * 6; p++)
            for (int ch = 0; ch < 3; ch++) bgr[p * 3 + ch] = bgra[p * 4 + ch];

        Assert.Equal(KoharuPrep.ToRgbChw(bgra, 9, 6, 4, 8), KoharuPrep.ToRgbChw(bgr, 9, 6, 3, 8));
    }
}
