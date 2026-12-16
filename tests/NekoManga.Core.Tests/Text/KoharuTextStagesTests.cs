using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Tests;

/// <summary>Koharu 영역 규칙의 text 다듬기 걸음마다 (준비 → 빌린 꼬리 → 넓고 성긴 text → 풍선 짝 → 합성 가르기) — 원본을 Node로 돌린 중간값 골든과 같아야 함.
/// 이 걸음들은 효과음 결과를 드물게만 바꿔 영역 골든으로는 못 지킴</summary>
public class KoharuTextStagesTests
{
    public static IEnumerable<object[]> TextCases() => KoharuGolden.Ids("regions_text.cases");

    /// <summary>입력: 마스크 바이트 / 반환: FNV-1a 64 (gen.mjs fnv와 같음)</summary>
    private static string Fnv(byte[] mask)
    {
        ulong h = 0xcbf29ce484222325;
        foreach (var b in mask) h = (h ^ b) * 0x100000001b3;
        return h.ToString("x16");
    }

    private static void SameStage(JsonElement expected, IReadOnlyList<MaskDetection> got, string stage)
    {
        var e = expected.EnumerateArray().ToList();
        Assert.True(e.Count == got.Count, $"{stage}: {e.Count} != {got.Count}");
        for (int i = 0; i < e.Count; i++)
        {
            Assert.Equal(e[i].GetProperty("id").GetString(), got[i].DetectionId);
            Assert.Equal(e[i].GetProperty("area").GetInt32(), got[i].MaskArea);
            Assert.Equal(e[i].GetProperty("box").EnumerateArray().Select(v => v.GetDouble()).ToArray(), got[i].MaskBox);
            Assert.Equal(e[i].GetProperty("centroid").EnumerateArray().Select(v => v.GetDouble()).ToArray(), got[i].Centroid);
            Assert.True(e[i].GetProperty("fnv").GetString() == Fnv(got[i].Mask), $"{stage} {got[i].DetectionId} mask");
        }
    }

    [Theory]
    [MemberData(nameof(TextCases))]
    public void TextStages_MatchCarrot(string id)
    {
        var scene = KoharuGolden.Case("regions_text.cases", id);
        var golden = KoharuGolden.Case("regions_text.golden", id);
        int width = scene.GetProperty("width").GetInt32(), height = scene.GetProperty("height").GetInt32();

        var prepared = KoharuRegions.PrepareDetections(KoharuRegionsTests.Detections(scene), width, height);
        var rawText = KoharuRegions.TrimBorrowedTextMaskTails(prepared.Where(d => d.Detection.LabelId == 0).ToList());
        var bubbles = prepared.Where(d => d.Detection.LabelId == 2).ToList();
        var panels = prepared.Where(d => d.Detection.LabelId == 3).ToList();
        var (kept, rejected) = KoharuRegions.RejectBroadSparseText(rawText, bubbles, panels);
        var assignments = KoharuRegions.AssignTextToBubbles(kept, bubbles);
        var dialogueText = KoharuRegions.IsolateDisjointChildCompositeMasks(kept, assignments);

        SameStage(golden.GetProperty("prepared"), prepared, "prepared");
        SameStage(golden.GetProperty("rawText"), rawText, "rawText");
        Assert.Equal(golden.GetProperty("kept").EnumerateArray().Select(v => v.GetString()!).ToArray(), kept.Select(d => d.DetectionId).ToArray());
        Assert.Equal(golden.GetProperty("rejected").GetInt32(), rejected);
        Assert.Equal(golden.GetProperty("assignments").EnumerateArray().Select(p => p[0].GetString() + ">" + p[1].GetString()).ToArray(),
            kept.Where(assignments.ContainsKey).Select(t => t.DetectionId + ">" + assignments[t].DetectionId).ToArray());
        SameStage(golden.GetProperty("dialogueText"), dialogueText, "dialogueText");
    }
}
