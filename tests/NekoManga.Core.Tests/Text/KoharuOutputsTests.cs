using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 출력 해석 (Carrot 377709c outputs.ts를 옮김) — 원본을 Node로 돌린 골든과 같아야 함</summary>
public class KoharuOutputsTests
{
    public static IEnumerable<object[]> ParseCases() => KoharuGolden.Ids("parse.cases");

    /// <summary>입력: 사례 / 반환: gen.mjs parseTensors와 같은 텐서 셋과 queries</summary>
    internal static (float[] Dets, float[] Labels, float[] Masks, long[] Queries) Tensors(JsonElement c)
    {
        var dets = new float[300 * 4];
        var labels = new float[300 * 5];
        for (int q = 0; q < 300; q++)
        {
            float[] d = [0.5f, 0.5f, 0.1f, 0.1f];
            float[] l = [-12, -12, -12, -12, -12];
            if (c.GetProperty("dets").TryGetProperty(q.ToString(), out var dj)) d = dj.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();
            if (c.GetProperty("labels").TryGetProperty(q.ToString(), out var lj)) l = lj.EnumerateArray().Select(v => (float)v.GetDouble()).ToArray();
            d.CopyTo(dets, q * 4);
            l.CopyTo(labels, q * 5);
        }
        var queries = c.GetProperty("queries").EnumerateArray().Select(v => v.GetInt64()).ToArray();
        var masks = new float[queries.Length * 480 * 480];
        Array.Fill(masks, (float)c.GetProperty("bg").GetDouble());
        for (int plane = 0; plane < queries.Length; plane++)
        {
            if (!c.GetProperty("masks").TryGetProperty(queries[plane].ToString(), out var rects)) continue;
            foreach (var r in rects.EnumerateArray())
            {
                int x0 = r.GetProperty("x0").GetInt32(), y0 = r.GetProperty("y0").GetInt32(), x1 = r.GetProperty("x1").GetInt32(), y1 = r.GetProperty("y1").GetInt32();
                float v = (float)r.GetProperty("v").GetDouble();
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++) masks[plane * 230400 + y * 480 + x] = v;
            }
        }
        return (dets, labels, masks, queries);
    }

    /// <summary>입력: logits / 반환: float32 리틀 엔디언 바이트의 FNV-1a 64 (16진, gen.mjs fnv와 같음)</summary>
    internal static string Fnv(float[] logits)
    {
        ulong h = 0xcbf29ce484222325;
        foreach (var f in logits)
        {
            uint bits = (uint)BitConverter.SingleToInt32Bits(f);
            for (int i = 0; i < 4; i++) h = (h ^ ((bits >> (8 * i)) & 0xff)) * 0x100000001b3;
        }
        return h.ToString("x16");
    }

    [Theory]
    [MemberData(nameof(ParseCases))]
    public void Parse_MatchesCarrot(string id)
    {
        var c = KoharuGolden.Case("parse.cases", id);
        var (dets, labels, masks, queries) = Tensors(c);
        var expected = KoharuGolden.Case("parse.golden", id).GetProperty("detections").EnumerateArray().ToList();

        var got = KoharuOutputs.Parse(dets, labels, masks, queries, c.GetProperty("width").GetInt32(), c.GetProperty("height").GetInt32());

        Assert.Equal(expected.Count, got.Count);
        for (int i = 0; i < got.Count; i++)
        {
            var e = expected[i];
            Assert.Equal(e.GetProperty("labelId").GetInt32(), got[i].LabelId);
            Assert.Equal(e.GetProperty("box").EnumerateArray().Select(v => v.GetDouble()).ToArray(), got[i].Box);
            double score = e.GetProperty("score").GetDouble();
            Assert.True(Math.Abs(score - got[i].Score) <= 1e-12 * score, $"{id}[{i}] score {score} != {got[i].Score}");
            var m = e.GetProperty("mask");
            Assert.Equal(m.GetProperty("width").GetInt32(), got[i].Mask.Width);
            Assert.Equal(m.GetProperty("height").GetInt32(), got[i].Mask.Height);
            Assert.Equal(m.GetProperty("positive").GetInt32(), got[i].Mask.Logits.Count(v => v > 0));
            Assert.Equal(m.GetProperty("fnv").GetString(), Fnv(got[i].Mask.Logits));
        }
    }

    [Fact]
    public void Parse_NonFiniteMask_Throws()
    {
        var (dets, labels, masks, queries) = Tensors(KoharuGolden.Case("parse.cases", "text-wins-query"));
        masks[105 * 480 + 105] = float.NaN;   // 고른 쿼리(첫 면)의 상자 안 칸

        Assert.Throws<InvalidDataException>(() => KoharuOutputs.Parse(dets, labels, masks, queries, 1920, 1920));
    }

    [Fact]
    public void Parse_WrongTensorLength_Throws()
    {
        var (dets, labels, masks, queries) = Tensors(KoharuGolden.Case("parse.cases", "text-wins-query"));

        Assert.Throws<InvalidDataException>(() => KoharuOutputs.Parse(dets, labels.AsSpan(0, 1499), masks, queries, 1920, 1920));
    }

    [Fact]
    public void Parse_QueriesNotIncreasing_Throws()
    {
        var (dets, labels, _, _) = Tensors(KoharuGolden.Case("parse.cases", "text-wins-query"));

        Assert.Throws<InvalidDataException>(() => KoharuOutputs.Parse(dets, labels, new float[2 * 230400], [5, 3], 1920, 1920));
    }
}
