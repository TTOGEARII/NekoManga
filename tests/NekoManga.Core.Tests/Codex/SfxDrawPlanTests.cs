using System.Drawing;
using System.Text.Json;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;

namespace NekoManga.Core.Tests.Codex;

/// <summary>효과음 그림 요청의 자리·크기·지시문 — Carrot resolveCodexImageSize·prepareCodexLetteringCanvas·letteringPrompt와 같은 값</summary>
public class SfxDrawPlanTests
{
    // 기준값은 Carrot codexImageSize.ts의 식을 Node로 돌린 값
    [Theory]
    [InlineData(160, 207, 720, 928)]
    [InlineData(639, 795, 736, 912)]
    [InlineData(517, 1468, 576, 1632)]
    [InlineData(300, 100, 1440, 480)]
    [InlineData(100, 300, 480, 1440)]
    [InlineData(50, 50, 816, 816)]
    [InlineData(1, 1, 816, 816)]
    [InlineData(1024, 1024, 1120, 1120)]
    [InlineData(2000, 2880, 2208, 3184)]
    [InlineData(3000, 4000, 2480, 3312)]
    public void ImageSize_MatchesCarrot(int w, int h, int ew, int eh) => Assert.Equal((ew, eh), SfxDrawPlan.ImageSize(w, h));

    [Theory]
    [InlineData(301, 100)]
    [InlineData(100, 301)]
    [InlineData(0, 10)]
    public void ImageSize_OutsideThreeToOne_Throws(int w, int h) => Assert.Throws<SfxDrawException>(() => SfxDrawPlan.ImageSize(w, h));

    [Fact]
    public void PixelRect_FloorsTheCornerAndCeilsTheSize()
    {
        Assert.Equal(new OpenCvSharp.Rect(100, 200, 51, 101), SfxDrawPlan.PixelRect(new SfxBox(100.5, 100.2, 50.1, 50.1), 1000, 2000));
        // 쪽 끝에 붙은 가는 상자도 쪽 안에 2픽셀
        Assert.Equal(new OpenCvSharp.Rect(998, 0, 2, 2), SfxDrawPlan.PixelRect(new SfxBox(999.9, 0, 0.01, 0.01), 1000, 1000));
    }

    [Fact]
    public void Canvas_WithinThreeToOne_IsUnchanged()
    {
        var box = new SfxBox(100, 100, 300, 100);
        var canvas = SfxDrawPlan.Canvas(300, 100, box, 1000, 1000);

        Assert.False(canvas.Widened);
        Assert.Equal((300, 100, 0, 0), (canvas.W, canvas.H, canvas.Left, canvas.Top));
        Assert.Equal(box, canvas.Render);
    }

    [Fact]
    public void Canvas_Thin_IsWidenedAndTheRenderBoxFollows()
    {
        var canvas = SfxDrawPlan.Canvas(100, 400, new SfxBox(10, 100, 50, 200), 2000, 2000);

        Assert.True(canvas.Widened);
        Assert.Equal((134, 400, 17, 0), (canvas.W, canvas.H, canvas.Left, canvas.Top));
        Assert.Equal(10 - 17 * 1000.0 / 2000, canvas.Render.X, 9);   // 쪽 밖(음수)도 됨
        Assert.Equal(100, canvas.Render.Y, 9);
        Assert.Equal(134 * 1000.0 / 2000, canvas.Render.W, 9);
        Assert.Equal(400 * 1000.0 / 2000, canvas.Render.H, 9);
    }

    [Fact]
    public void MatteChannel_PicksTheChannelTheLetteringUsesLeast()
    {
        Assert.Equal(1, SfxDrawPlan.MatteChannel(Color.FromArgb(0x11, 0x11, 0x11), Color.White));   // 같으면 초록
        Assert.Equal(2, SfxDrawPlan.MatteChannel(Color.FromArgb(0, 255, 0), Color.White));           // 초록 글자면 파랑
        Assert.Equal(0, SfxDrawPlan.MatteChannel(Color.FromArgb(0, 255, 255), Color.FromArgb(0, 200, 200)));
    }

    [Fact]
    public void Hangul_SplitsSyllablesIntoJamo()
    {
        Assert.Equal([new SfxJamo("꽉", "ㄲ", "ㅘ", "ㄱ")], SfxDrawPlan.Hangul("꽉"));
        Assert.Equal([new SfxJamo("쿵", "ㅋ", "ㅜ", "ㅇ")], SfxDrawPlan.Hangul("쿵!"));
        Assert.Equal([new SfxJamo("스", "ㅅ", "ㅡ", null), new SfxJamo("윽", "ㅇ", "ㅡ", "ㄱ")], SfxDrawPlan.Hangul("스윽♥"));
        Assert.Empty(SfxDrawPlan.Hangul("BANG!"));
    }

    private static SfxDrawRequest Request(string translation = "쿵!", bool widen = false, bool excluded = false)
    {
        var crop = widen ? new OpenCvSharp.Rect(20, 200, 100, 400) : new OpenCvSharp.Rect(0, 200, 300, 100);
        var canvas = SfxDrawPlan.Canvas(crop.Width, crop.Height, new SfxBox(10, 100, 50, 200), 2000, 2000);
        return new SfxDrawRequest("FX003", "ドクンッ", translation, "vertical", crop, 2000, 2000, canvas, 1, excluded);
    }

    [Fact]
    public void Label_DescribesTheCropLikeCarrot()
    {
        Assert.Equal("FX003; original source crop 300x100; vertical; sourceText=\"ドクンッ\"; native page=2000x2000; page-pixel crop={\"x\":0,\"y\":200,\"w\":300,\"h\":100}; "
            + "input-image boundaries (not necessarily physical page edges)={\"left\":true,\"top\":false,\"right\":false,\"bottom\":false}", SfxDrawPlan.Label(Request()));
        Assert.EndsWith("; User-excluded reference pixels have been blanked white. Ignore those areas when identifying source lettering; "
            + "the blanking is not a cutout to reproduce in the generated lettering.", SfxDrawPlan.Label(Request(excluded: true)));
        Assert.EndsWith("; Foreground-only canvas planned before generation: 134x400; original lettering area x=17, y=0, width=100, height=400. "
            + "Added flat matte is empty alpha space, not source artwork. Preserve the original lettering positions within this canvas.", SfxDrawPlan.Label(Request(widen: true)));
    }

    [Fact]
    public void Prompt_CarriesTheTextTheJamoTheMatteAndTheBudget()
    {
        var lines = SfxDrawPlan.Prompt(Request()).Split('\n');

        Assert.Equal(13, lines.Length);
        Assert.StartsWith("Create a foreground lettering asset", lines[0]);
        Assert.Contains("Render exactly \"쿵!\". Every character must be correct.", lines[0]);
        Assert.StartsWith("SCRIPT: ", lines[1]);
        Assert.StartsWith("KOREAN HANGUL: Required syllable blocks in reading order: [\"쿵\"]. Exact Unicode-derived components: "
            + "[{\"syllable\":\"쿵\",\"initial\":\"ㅋ\",\"vowel\":\"ㅜ\",\"final\":\"ㅇ\"}]. These component identities", lines[2]);
        Assert.StartsWith("ORIGINAL source lettering crop: FX003; original source crop 300x100;", lines[3]);
        Assert.StartsWith("LAYOUT: ", lines[4]);
        Assert.Equal(["", ""], lines[5..7]);   // 묶음 설명·서식 줄은 빔
        Assert.StartsWith("Generate only the complete lettering.", lines[7]);
        Assert.Equal("", lines[8]);
        Assert.StartsWith("Place the asset on a perfectly uniform flat #00ff00 chroma-key background", lines[9]);
        Assert.Equal("Destination is 300 by 100 ORIGINAL PAGE pixels. Match its aspect ratio and retain the source treatment when reduced to this size. "
            + "The app applies 0 degrees of rotation separately; do not duplicate it.", lines[10]);
        Assert.Equal("", lines[11]);
        Assert.Equal("Output budget: native destination 300x100px; desired detail 330x110px (1.1x each edge). Generate on a 1440x480px canvas, the supported size closest to that budget. "
            + "Use the declared foreground canvas and retain its relative lettering placement. Do not add further padding or change the composition. "
            + "Do not select high resolution or upscale beyond that minimum. Generate once only.", lines[12]);
    }

    [Fact]
    public void Prompt_WithoutHangul_LeavesThatLineEmpty()
    {
        var lines = SfxDrawPlan.Prompt(Request("BANG!")).Split('\n');

        Assert.Contains("Render exactly \"BANG!\"", lines[0]);
        Assert.Equal("", lines[2]);
    }

    private static readonly Lazy<JsonElement> DrawCases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "text-codex", "draw.cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    });

    /// <summary>입력: draw.cases.json의 사례 id / 반환: 그 입력으로 지은 그림 요청(캔버스·조각 설명이 기준값과 같은지 먼저 봄)과 기준값 줄</summary>
    private static (SfxDrawRequest Request, JsonElement Case) DrawCase(string id)
    {
        var c = DrawCases.Value.EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
        var i = c.GetProperty("input");
        JsonElement crop = i.GetProperty("crop"), page = i.GetProperty("page"), size = i.GetProperty("canvas"), group = i.GetProperty("group");
        var rect = new OpenCvSharp.Rect(crop[0].GetInt32(), crop[1].GetInt32(), crop[2].GetInt32(), crop[3].GetInt32());
        int pw = page[0].GetInt32(), ph = page[1].GetInt32();
        var canvas = SfxDrawPlan.Canvas(rect.Width, rect.Height, SfxBox.FromPixels(rect.X, rect.Y, rect.Right, rect.Bottom, pw, ph), pw, ph);
        Assert.Equal((size[0].GetInt32(), size[1].GetInt32()), (canvas.W, canvas.H));
        var r = new SfxDrawRequest(i.GetProperty("id").GetString()!, i.GetProperty("sourceText").GetString()!, i.GetProperty("translation").GetString()!,
            i.GetProperty("direction").GetString()!, rect, pw, ph, canvas, i.GetProperty("matteChannel").GetInt32(),
            Group: group.ValueKind == JsonValueKind.Null ? null : group.GetString());
        Assert.Equal(i.GetProperty("label").GetString(), SfxDrawPlan.Label(r));
        return (r, c);
    }

    // 기준값은 Carrot이 처음 그릴 때 보내는 지시문 전체 (letteringPrompt + 크기 꼬리, 묶음 설명은 나누기 사례의 결과)
    [Theory]
    [InlineData("draw-group")]
    [InlineData("draw-space-group")]   // 빈칸 설명도 Carrot은 줄을 씀
    public void DrawPrompt_WithGroup_MatchesCarrot(string id)
    {
        var (r, c) = DrawCase(id);
        var prompt = SfxDrawPlan.Prompt(r);

        Assert.Equal(c.GetProperty("prompt").GetString(), prompt);
        Assert.StartsWith("Additional observed family characteristics: ", prompt.Split('\n')[5]);
    }

    [Theory]
    [InlineData("draw-no-group")]      // 묶음이 갈림 → 설명 없음(null)
    [InlineData("draw-empty-group")]   // 빈 설명
    public void DrawPrompt_NoGroup_Unchanged(string id)
    {
        var (r, c) = DrawCase(id);
        var want = c.GetProperty("prompt").GetString();

        Assert.Equal(want, SfxDrawPlan.Prompt(r));
        // 묶음 칸 없이 지은 요청(지금까지의 꼴)도 바이트까지 같음
        Assert.Equal(want, SfxDrawPlan.Prompt(r with { Group = null }));
    }

    [Fact]
    public void Prompt_WithDefects_PutsCarrotsObservedDefectsLineAfterTheDestination()
    {
        var plain = SfxDrawPlan.Prompt(Request()).Split('\n');
        var again = SfxDrawPlan.Prompt(Request() with { Defects = "[{\"regionId\":\"FX003\"}]" }).Split('\n');

        int at = Array.FindIndex(plain, l => l.StartsWith("Destination is ", StringComparison.Ordinal)) + 1;
        Assert.Equal("", plain[at]);
        Assert.Equal("Observed defects: [{\"regionId\":\"FX003\"}]", again[at]);
        // 그 줄 말고는 같음
        Assert.Equal(plain.Where((_, i) => i != at), again.Where((_, i) => i != at));
        // 빈 결함은 줄 없음
        Assert.Equal(plain, SfxDrawPlan.Prompt(Request() with { Defects = "" }).Split('\n'));
    }
}
