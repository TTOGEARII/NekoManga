using System.Text.Json.Nodes;
using NekoManga.Core.Comfy;
using static NekoManga.Core.Tests.ComfyTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>재생성 그래프(WorkflowBuilder.BuildRegenCrop)의 비치는 영역 꼴 — 새로 그리는 1단계 없이 입력 그림에서 바로 다듬고 세기를 받는다. 기본 인자의 그래프는 전과 같다.</summary>
public class WorkflowBuilderSeeThroughTests
{
    private static AppSettings Settings() => new() { RegenSeed = 7, RegenDenoise = 0.62, RegenInpaintCnStrength = 0.25 };

    private static JsonNode Link(JsonObject g, string id, string input) => Inputs(g[id]!.AsObject())[input]!;

    [Fact]
    public void BuildRegenCrop_DefaultArguments_GiveTheTwoStageGraphAsBefore()
    {
        var s = Settings();
        string plain = WorkflowBuilder.BuildRegenCrop(s, "in.png", "erase.png", "out", "penis", 1024, 1024).ToJsonString();
        Assert.Equal(plain, WorkflowBuilder.BuildRegenCrop(s, "in.png", "erase.png", "out", "penis", 1024, 1024, stage1: true, denoise: null).ToJsonString());
        var g = WorkflowBuilder.BuildRegenCrop(s, "in.png", "erase.png", "out", "penis", 1024, 1024);
        Assert.True(g.ContainsKey("16")); Assert.True(g.ContainsKey("21")); Assert.True(g.ContainsKey("27"));
        Assert.Equal("27", Link(g, "30", "pixels")[0]!.GetValue<string>());
        Assert.Equal(0.62, Link(g, "32", "denoise").GetValue<double>(), 6);
    }

    [Fact]
    public void BuildRegenCrop_Stage1Off_HasNoRedrawNodes_AndRefinesStraightFromTheInput()
    {
        var g = WorkflowBuilder.BuildRegenCrop(Settings(), "in.png", null, "out", "penis", 1024, 1024, stage1: false, denoise: 0.3);
        foreach (string id in new[] { "21", "5", "24", "25", "9", "14", "15", "26", "16", "17", "27" }) Assert.False(g.ContainsKey(id), $"노드 {id}가 남음");
        Assert.Equal("1", Link(g, "28", "image")[0]!.GetValue<string>());          // 선화는 입력 그림에서
        Assert.Equal("1", Link(g, "30", "pixels")[0]!.GetValue<string>());         // 다듬기의 시작 그림도
        Assert.Equal("1", Link(g, "18", "destination")[0]!.GetValue<string>());    // 합성의 바탕도
        Assert.Equal(0.3, Link(g, "32", "denoise").GetValue<double>(), 6);
        Assert.Equal(8L, Link(g, "32", "seed").GetValue<long>());                   // 2단계 시드는 전과 같은 식(첫 시드 + 1) — 세기만 바꾼 비교가 같은 시드로 되게
        Assert.Equal("in.png", Str(Link(g, "1", "image")));
        Only(g, "SaveImage");
        Assert.Single(OfType(g, "LoadImage"));
    }

    [Fact]
    public void BuildRegenCrop_Stage1On_NeedsTheEraseImage()
    {
        Assert.Throws<ArgumentNullException>(() => WorkflowBuilder.BuildRegenCrop(Settings(), "in.png", null, "out", "penis", 1024, 1024));
    }

    [Fact]
    public void BuildRegenCrop_DenoiseOverride_AppliesToTheSecondStageOnly()
    {
        var g = WorkflowBuilder.BuildRegenCrop(Settings(), "in.png", "erase.png", "out", "penis", 1024, 1024, denoise: 0.4);
        Assert.Equal(0.4, Link(g, "32", "denoise").GetValue<double>(), 6);
        Assert.Equal(1.0, Link(g, "16", "denoise").GetValue<double>(), 6);
    }
}
