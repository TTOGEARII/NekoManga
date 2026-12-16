using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 효과음 영역 규칙 (Carrot 377709c hayaiRegionGeometry.ts의 효과음 갈래를 옮김) — 원본을 Node로 돌린 골든과 같아야 함</summary>
public class KoharuRegionsTests
{
    private static readonly string[] Labels = ["text", "onomatopoeia", "bubble", "panel"];

    public static IEnumerable<object[]> RegionCases() => KoharuGolden.Ids("regions.cases");

    /// <summary>입력: 장면 / 반환: gen.mjs sceneDetections와 같은 감지 목록</summary>
    internal static List<KoharuDetection> Detections(JsonElement scene)
    {
        int gw = scene.GetProperty("grid")[0].GetInt32(), gh = scene.GetProperty("grid")[1].GetInt32();
        float bg = (float)scene.GetProperty("bg").GetDouble();
        var result = new List<KoharuDetection>();
        foreach (var d in scene.GetProperty("detections").EnumerateArray())
        {
            var logits = new float[gw * gh];
            Array.Fill(logits, bg);
            foreach (var r in d.GetProperty("rects").EnumerateArray())
            {
                float v = (float)r.GetProperty("v").GetDouble();
                for (int y = r.GetProperty("y0").GetInt32(); y < r.GetProperty("y1").GetInt32(); y++)
                    for (int x = r.GetProperty("x0").GetInt32(); x < r.GetProperty("x1").GetInt32(); x++) logits[y * gw + x] = v;
            }
            result.Add(new KoharuDetection
            {
                LabelId = Array.IndexOf(Labels, d.GetProperty("label").GetString()),
                Box = d.GetProperty("box").EnumerateArray().Select(v => v.GetDouble()).ToArray(),
                Score = d.GetProperty("score").GetDouble(),
                Mask = new KoharuMask { Logits = logits, Width = gw, Height = gh },
            });
        }
        return result;
    }

    [Theory]
    [MemberData(nameof(RegionCases))]
    public void Build_MatchesCarrot(string id)
    {
        var scene = KoharuGolden.Case("regions.cases", id);
        var golden = KoharuGolden.Case("regions.golden", id);

        var got = KoharuRegions.Build(scene.GetProperty("width").GetInt32(), scene.GetProperty("height").GetInt32(), Detections(scene));

        var expected = golden.GetProperty("effects").EnumerateArray().ToList();
        Assert.Equal(expected.Count, got.Effects.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            var e = expected[i];
            var g = got.Effects[i];
            Assert.Equal(e.GetProperty("id").GetInt32(), g.Id);
            Assert.Equal(e.GetProperty("regionId").GetString(), g.RegionId);
            Assert.Equal(e.GetProperty("bbox").EnumerateArray().Select(v => v.GetDouble()).ToArray(), g.Box);
            Assert.Equal(e.GetProperty("detectorConfidence").GetDouble(), g.Confidence);
            Assert.Equal(e.GetProperty("sourceDetectionIds").EnumerateArray().Select(v => v.GetString()!).ToArray(), g.SourceDetectionIds);
            if (e.TryGetProperty("recognitionBboxes", out var rb))
                Assert.Equal(rb.EnumerateArray().Select(b => b.EnumerateArray().Select(v => v.GetDouble()).ToArray()).ToArray(), g.RecognitionBoxes);
            else
                Assert.Null(g.RecognitionBoxes);
        }
        var diag = golden.GetProperty("diag");
        Assert.Equal(diag.GetProperty("effectOverlapMerges").GetInt32(), got.EffectOverlapMerges);
        Assert.Equal(diag.GetProperty("effectOverlapCuts").GetInt32(), got.EffectOverlapCuts);
        Assert.Equal(diag.GetProperty("rejectedEffectCount").GetInt32(), got.RejectedEffectCount);
    }
}
