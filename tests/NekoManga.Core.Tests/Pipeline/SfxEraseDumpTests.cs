using System.Text.Json;
using System.Text.RegularExpressions;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.SfxEraseAlignTests;

namespace NekoManga.Core.Tests;

/// <summary>개발용 덤프 NEKO_CODEX_DUMP: 지우기·그리기 턴마다 보낸 조각·마스크·받은 그림·수치를 남기고, 안 걸면 아무것도 안 씀 (쪽 전체 그림은 늘 안 씀)</summary>
[Collection(EnvCollection.Name)]
public sealed class SfxEraseDumpTests : IDisposable
{
    private const string Var = "NEKO_CODEX_DUMP";
    private readonly string? _was = Environment.GetEnvironmentVariable(Var);
    private readonly TempDir _t = new();

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Var, _was);
        _t.Dispose();
    }

    /// <summary>빈 덤프 폴더를 걸고 돌려줌</summary>
    private string DumpOn()
    {
        var dir = _t.At("dump");
        Directory.CreateDirectory(dir);
        Environment.SetEnvironmentVariable(Var, dir);
        return dir;
    }

    private static string[] Names(string dir) => [.. Directory.GetFiles(dir).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];

    private static (int X, int Y, int W, int H) RectOf(JsonElement e) => (e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32(), e.GetProperty("w").GetInt32(), e.GetProperty("h").GetInt32());

    private static (int W, int H) SizeOf(JsonElement e) => (e.GetProperty("width").GetInt32(), e.GetProperty("height").GetInt32());

    /// <summary>지시문이 청한 캔버스 크기 ("Generate on a WxHpx canvas")</summary>
    private static (int W, int H) Asked(string prompt)
    {
        var m = Regex.Match(prompt, @"Generate on a (\d+)x(\d+)px canvas");
        Assert.True(m.Success, prompt);
        return (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
    }

    /// <summary>덤프 폴더의 PNG가 하나도 쪽 크기가 아님 (쪽 전체 그림을 안 씀)</summary>
    private static void AssertNoPageImage(string dir)
    {
        foreach (var f in Directory.GetFiles(dir, "*.png"))
        {
            using var m = Cv2.ImDecode(File.ReadAllBytes(f), ImreadModes.Unchanged);
            Assert.False(m.Empty(), f);
            Assert.NotEqual((W, H), (m.Width, m.Height));
        }
    }

    private static Task<ErasedPiece> Erase(ISfxImageClient client, Mat page) =>
        SfxCodexEraseStage.EraseOneAsync(client, page, null, null, Box, "ドン", [], default);

    [Fact]
    public async Task Erase_DumpOn_WritesTheSentCropMaskAnswerAndRecord()
    {
        var dir = DumpOn();
        using var page = Inked();
        var plan = PlanOf();
        var answer = CleanCut(plan.Crop);
        var client = new Fake((_, _) => answer);

        using var piece = await Erase(client, page);

        var names = Names(dir);
        var id = Assert.Single(names, n => n.EndsWith(".json"))[..^".json".Length];
        Assert.Matches(@"^erase-\d+-[0-9a-f]{6}$", id);
        Assert.Equal([$"{id}-answer.png", $"{id}-mask.png", $"{id}-sent.png", $"{id}.json"], names);
        var call = Assert.Single(client.Calls);
        Assert.Equal(call.Crop, File.ReadAllBytes(Path.Combine(dir, $"{id}-sent.png")));
        Assert.Equal(call.Mask, File.ReadAllBytes(Path.Combine(dir, $"{id}-mask.png")));
        Assert.Equal(answer, File.ReadAllBytes(Path.Combine(dir, $"{id}-answer.png")));
        AssertNoPageImage(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal((34, 34, 112, 127), RectOf(r.GetProperty("rect")));
        Assert.Equal((W, H), SizeOf(r.GetProperty("pageSize")));
        Assert.Equal((24, 24, 64, 79), RectOf(r.GetProperty("erase")));
        Assert.Equal(Asked(call.Prompt), SizeOf(r.GetProperty("requestedSize")));
        Assert.Equal((112, 127), SizeOf(r.GetProperty("generatedSize")));
        Assert.False(r.GetProperty("aspectMismatch").GetBoolean());
        // 그대로 맞는 답은 곧은 길로 붙음 — 맞추기 길의 수는 없고 맞추지 않은 둘레의 수만
        Assert.Equal("direct", r.GetProperty("path").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("firstTry").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("framing").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("cropBounds").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("registration").ValueKind);
        var identity = r.GetProperty("identity");
        Assert.True(identity.GetProperty("samples").GetInt32() >= 32);
        Assert.Equal((0.0, 0.0), (identity.GetProperty("contextError").GetDouble(), identity.GetProperty("boundaryWorst").GetDouble()));
        // 둘레가 그대로라 소음 문턱은 바닥값
        Assert.Equal((24.0, 14.0), (r.GetProperty("thresholds").GetProperty("fine").GetDouble(), r.GetProperty("thresholds").GetProperty("coarse").GetDouble()));
        using var alpha = new Mat();
        Cv2.ExtractChannel(piece.Bgra, alpha, 3);
        Assert.Equal(Cv2.CountNonZero(alpha), r.GetProperty("changedPixels").GetInt32());
        Assert.Equal("ok", r.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Erase_DumpOn_RefusedTurnStillWritten()
    {
        var dir = DumpOn();
        using var page = Inked();
        var answer = Blank();

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(new Fake((_, _) => answer), page));

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        Assert.Equal(4, Names(dir).Length);
        Assert.Equal(answer, File.ReadAllBytes(Path.Combine(dir, $"{id}-answer.png")));
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal((172, 127), SizeOf(r.GetProperty("generatedSize")));
        Assert.True(r.GetProperty("aspectMismatch").GetBoolean());
        Assert.Equal(("aligned", "shape"), (r.GetProperty("path").GetString(), r.GetProperty("firstTry").GetString()));
        Assert.False(r.GetProperty("registration").GetProperty("accepted").GetBoolean());
        Assert.Equal("NoFit", r.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData(false, "default", 32, 116)]
    [InlineData(true, "native", 12, 155)]
    public async Task Erase_DumpOn_RecordsTheCropShape(bool native, string shape, int x, int w)
    {
        // 조각 모양 규칙(제목 native = 2:3·3:2, 기본 default = 2:1 안)과 그 규칙이 낸 조각 — 세로 상자
        var dir = DumpOn();
        using var page = Inked();
        var tall = new SfxBox(300, 100, 300, 600);
        var answer = CleanCut(SfxCodexEraseStage.PlanFor(tall, W, H, native)!.Crop);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, null, tall, "ドン", [], default, nativeShape: native);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(shape, r.TryGetProperty("shape", out var recorded) ? recorded.GetString() : null);
        Assert.Equal((x, 4, w, 232), RectOf(r.GetProperty("rect")));
        Assert.Equal("ok", r.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData(false, "none")]
    [InlineData(true, "hints")]
    public async Task Erase_DumpOn_RecordsTheZone(bool zoned, string zone)
    {
        // 글자 자리 상자를 넘겼으면 hints — 효과음 길처럼 안 넘기면 none
        var dir = DumpOn();
        using var page = Inked();
        using var mask = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(W - 10, H - 10, 10, 10), Scalar.All(255), -1);
        var client = new Fake((_, _) => CleanCut(PlanOf().Crop));

        using var piece = zoned ? await SfxCodexEraseStage.EraseOneAsync(client, page, null, mask, Box, "ドン", [], default, zone: PlanOf().Crop) : await Erase(client, page);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        Assert.Equal(zone, json.RootElement.TryGetProperty("zone", out var recorded) ? recorded.GetString() : null);
    }

    [Fact]
    public async Task Erase_DumpOn_ZoneRecordsTheTightShape()
    {
        // 글자 자리 상자를 넘긴 제목 지우기는 tight — 그 상자로 자른 조각과 그 조각의 캔버스를 남김
        var dir = DumpOn();
        using var page = Inked();
        var zone = new Rect(40, 50, 100, 100);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => CleanCut(zone)), page, null, null, Box, "ドン", [], default, nativeShape: true, zone: zone, tight: true);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(("tight", "hints"), (r.GetProperty("shape").GetString(), r.GetProperty("zone").GetString()));
        Assert.Equal((40, 50, 100, 100), RectOf(r.GetProperty("rect")));
        Assert.Equal((18, 8, 64, 79), RectOf(r.GetProperty("erase")));
        Assert.Equal((816, 816), SizeOf(r.GetProperty("requestedSize")));
        Assert.Equal("ok", r.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData(false, true, "native", "hints", 34, 34, 112, 127)]
    [InlineData(true, true, "tight", "hints", 44, 55, 82, 86)]
    [InlineData(true, false, "native", "none", 34, 34, 112, 127)]
    public async Task Erase_DumpOn_ShapeFollowsTheTightPlan_ZoneFollowsTheEvidence(bool tight, bool zoned, string shape, string zone, int x, int y, int w, int h)
    {
        // 조각 모양은 바짝 자르기 스위치를, 글자 자리는 근거에서 뺄 가림을 따름 — 바짝 자르기만 꺼도 hints
        var dir = DumpOn();
        using var page = Inked();
        using var hidden = SfxEraseZoneTests.Hidden(SfxEraseZoneTests.Zone);

        try { using (await SfxCodexEraseStage.EraseOneAsync(new Fake((sent, _) => sent), page, null, hidden, Box, "ドン", [], default, nativeShape: true, zone: zoned ? SfxEraseZoneTests.Zone : null, tight: tight)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal((shape, zone), (r.GetProperty("shape").GetString(), r.GetProperty("zone").GetString()));
        Assert.Equal((x, y, w, h), RectOf(r.GetProperty("rect")));
    }

    [Theory]
    [InlineData("boxed", "center-crop", 3)]
    [InlineData("stretched", "resize", 2)]
    public async Task Erase_DumpOn_ForcedPlacement_RecordsForcedAndTheClosestFrame(string kind, string framing, int tried)
    {
        // 맞지 않아도 넣은 지우기는 결과 forced — 고른 틀(framing·registration)은 본 틀 가운데 맞춘 뒤 둘레 오차가 가장 작은 것이고 받아들여지지 않은 채
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = SfxEraseZoneTests.Hidden(SfxEraseZoneTests.WideZone);
        var answer = SfxEraseZoneTests.Unfitting(kind, clean, hidden);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: true);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(("forced", framing), (r.GetProperty("outcome").GetString(), r.GetProperty("framing").GetString()));
        var frames = r.GetProperty("frames").EnumerateArray().ToList();
        Assert.Equal(tried, frames.Count);
        Assert.All(frames, f => Assert.False(f.GetProperty("accepted").GetBoolean()));
        var registration = r.GetProperty("registration");
        Assert.False(registration.GetProperty("accepted").GetBoolean());
        Assert.Equal(frames.Min(f => f.GetProperty("contextErrorAfter").GetDouble()), registration.GetProperty("contextErrorAfter").GetDouble());
        using var alpha = new Mat();
        Cv2.ExtractChannel(piece.Bgra, alpha, 3);
        Assert.Equal(Cv2.CountNonZero(alpha), r.GetProperty("changedPixels").GetInt32());
        // 넣을 자리 = 지울 네모에서 위쪽 가림 곁 한 줄과 귀퉁이 가림 곁을 뺀 것
        Assert.Equal(4767, r.GetProperty("forcedArea").GetInt32());
    }

    [Fact]
    public async Task Erase_DumpOn_ForcedPlacement_ReplacesLetteringBelowTheInflatedThreshold()
    {
        // 지울 네모 왼쪽의 보이는 글자 자리를 고르게 밝게 다시 그려 온 답 — 소음 문턱이 옅은 획의 대비보다 높아져도 넣기로 했으면 그 획까지 지운 그림으로 바뀜
        var dir = DumpOn();
        using var page = FlatClean();
        Cv2.Line(page, new Point(70, 70), new Point(110, 70), Scalar.All(40), 6, LineTypes.Link8);
        Cv2.Line(page, new Point(72, 100), new Point(108, 118), Scalar.All(170), 6, LineTypes.Link8);
        using var clean = FlatClean();
        using var hidden = SfxEraseZoneTests.Hidden(SfxEraseZoneTests.WideZone);
        var c = PlanOf().Crop;
        using var crop = SfxEraseZoneTests.Blackened(clean, hidden, 3);
        using (var strip = new Mat(crop, new Rect(0, 59 - c.Y, 58 - c.X, 78))) Cv2.Add(strip, Scalar.All(60), strip);
        var answer = SfxEraseZoneTests.Boxed(crop, 30);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: true);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal("forced", r.GetProperty("outcome").GetString());
        // 옅은 획의 대비(채널 차 가운데 가장 큰 것)가 부푼 문턱 아래
        double fine = r.GetProperty("thresholds").GetProperty("fine").GetDouble();
        Assert.True(fine > 38, $"fine={fine}");
        var mid = piece.Bgra.At<Vec4b>(109 - c.Y, 90 - c.X);
        Assert.Equal((200, 208, 194, 255), (mid.Item0, mid.Item1, mid.Item2, mid.Item3));
    }

    [Fact]
    public async Task Erase_DumpOn_ForcedButNothingToPlace_RecordedAsARefusedTurn()
    {
        // 넣을 자리가 빈 답은 안 넣은 턴 — 넣을 자리 수는 안 적음 (보이는 픽셀도 없음)
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = SfxEraseZoneTests.Hidden(new Rect(20, 55, 42, 86));
        var answer = SfxEraseZoneTests.Unfitting("boxed", clean, hidden);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() =>
            SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: true));

        Assert.Equal(SfxEraseSkip.Unchanged, ex.Skip);
        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal("Unchanged", r.GetProperty("outcome").GetString());
        Assert.False(r.TryGetProperty("forcedArea", out _));
        Assert.Equal(0, r.GetProperty("changedPixels").GetInt32());
    }

    [Theory]
    [InlineData("aligned")]
    [InlineData("direct")]
    public async Task Erase_DumpOn_AcceptedZoneFit_SameWithPlaceUnfittedOnOrOff(string path)
    {
        // 받아들여진 글자 자리 답은 넣기를 켜도 그대로 — 띠를 두르고 가림을 검게 돌려준 답(맞추기 길)·조각 안에 가린 픽셀이 없는 답(곧은 길) 모두 같은 조각, 넣은 표시·넣을 자리 없음
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = path == "aligned" ? SfxEraseZoneTests.Hidden(SfxEraseZoneTests.Zone) : SfxEraseZoneTests.Corner();
        byte[] answer;
        if (path == "aligned")
        {
            using var crop = SfxEraseZoneTests.Blackened(clean, hidden, 3);
            answer = SfxEraseZoneTests.Boxed(crop, 30);
        }
        else answer = CleanCut(PlanOf().Crop);
        Task<ErasedPiece> Run(bool place) =>
            SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: place);

        using var off = await Run(false);
        using var on = await Run(true);

        Assert.Equal((false, false), (off.Forced, on.Forced));
        Assert.Equal(off.At, on.At);
        Assert.Equal(0.0, Cv2.Norm(off.Bgra, on.Bgra, NormTypes.INF));
        var turns = Names(dir).Where(n => n.EndsWith(".json", StringComparison.Ordinal)).Select(n => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(dir, n)))).ToList();
        Assert.Equal(2, turns.Count);
        Assert.All(turns, r =>
        {
            Assert.Equal(("ok", path), (r.GetProperty("outcome").GetString(), r.GetProperty("path").GetString()));
            Assert.False(r.TryGetProperty("forcedArea", out _));
        });
    }

    [Theory]
    [InlineData("noFit", true, 55, "NoFit", true)]
    [InlineData("noFit", false, 55, "NoFit", false)]
    [InlineData("noFit", true, 45, "forced", false)]
    [InlineData("misaligned", true, 50, "Misaligned", true)]
    public async Task Erase_DumpOn_ForcedAnswerPastTheLimit_RecordsTheRefusalAndTheLimit(string kind, bool place, int add, string outcome, bool declined)
    {
        // 한도를 넘어 안 넣은 턴만 forceDeclined와 그 한도를 적고 결과는 건너뜀 까닭(못 맞춤·어긋남) — 넣기를 끈 턴·한도 안에서 넣은 턴은 안 적음
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = kind == "noFit" ? SfxEraseZoneTests.Hidden(SfxEraseZoneTests.WideZone) : SfxEraseZoneTests.Corner();
        var answer = kind == "noFit" ? SfxEraseZoneTests.Brighter(clean, hidden, add) : SfxEraseZoneTests.ShiftedBrighter(20, add);

        try { using (await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: place)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(outcome, r.GetProperty("outcome").GetString());
        Assert.Equal((declined, declined), (r.TryGetProperty("forceDeclined", out var flag), r.TryGetProperty("forceLimit", out var limit)));
        if (!declined) return;
        // 한도는 고른 틀의 맞춘 뒤 둘레 오차가 넘은 값 — 안 넣은 턴이라 넣을 자리 수는 없음
        Assert.True(flag.GetBoolean());
        Assert.Equal(0.2, limit.GetDouble());
        Assert.True(r.GetProperty("registration").GetProperty("contextErrorAfter").GetDouble() > limit.GetDouble());
        Assert.False(r.TryGetProperty("forcedArea", out _));
    }

    [Theory]
    [InlineData(70, 31, true, "NoFit", true)]
    [InlineData(70, 31, false, "NoFit", false)]
    [InlineData(72, 32, true, "forced", false)]
    public async Task Erase_DumpOn_ForcedAnswerWithTooFewContextSamples_RefusedEvenWhenTheyAgree(int stripWidth, int samples, bool place, string outcome, bool declined)
    {
        // 보이는 둘레 표본이 받아들임 바닥에 못 미치면 표본이 한도 안에서 맞아도 안 넣음 — 못 맞춤으로 건너뛰고 덤프에 forceDeclined, 바닥에 닿으면 넣음 (넣기를 끈 턴은 같은 건너뜀·표시 없음)
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = SfxEraseZoneTests.Strip(stripWidth);
        var answer = SfxEraseZoneTests.Brighter(clean, hidden, 20);

        try { using (await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: place)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        var registration = r.GetProperty("registration");
        // 답은 안 받아들여졌고 둘레 오차는 한도 안 — 안 넣은 턴의 까닭은 표본 수뿐
        Assert.False(registration.GetProperty("accepted").GetBoolean());
        Assert.Equal(samples, registration.GetProperty("samples").GetInt32());
        Assert.InRange(registration.GetProperty("contextErrorAfter").GetDouble(), 0.0, 0.2);
        Assert.Equal(outcome, r.GetProperty("outcome").GetString());
        Assert.Equal((declined, declined), (r.TryGetProperty("forceDeclined", out var flag), r.TryGetProperty("forceLimit", out var limit)));
        if (declined)
        {
            Assert.True(flag.GetBoolean());
            Assert.Equal(0.2, limit.GetDouble());
        }
        Assert.Equal(outcome == "forced", r.TryGetProperty("forcedArea", out _));
    }

    [Theory]
    [InlineData("noFit", 45)]
    [InlineData("noFit", 20)]
    [InlineData("misaligned", 30)]
    public async Task Erase_DumpOn_ForcedPiece_CarriesTheChosenFramesContextError(string kind, int add)
    {
        // 맞지 않아도 넣은 조각은 고른 틀의 맞춘 뒤 둘레 오차를 지님(이음새 경고의 근거) — 덤프가 적은 값과 같고, 어긋남은 맞추기 전 오차가 아님
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = kind == "noFit" ? SfxEraseZoneTests.Hidden(SfxEraseZoneTests.WideZone) : SfxEraseZoneTests.Corner();
        var answer = kind == "noFit" ? SfxEraseZoneTests.Brighter(clean, hidden, add) : SfxEraseZoneTests.ShiftedBrighter(20, add);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: true);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var registration = json.RootElement.GetProperty("registration");
        double after = registration.GetProperty("contextErrorAfter").GetDouble();
        Assert.True(piece.Forced);
        Assert.InRange(after, 0.05, 0.2);
        Assert.Equal(after, piece.ContextError, 1e-9);
        // 어긋남 답은 맞추기 전 오차가 넣기 한도 위라 그 값을 지니면 알아챔
        if (kind == "misaligned") Assert.True(registration.GetProperty("contextErrorBefore").GetDouble() > 0.2);
    }

    [Fact]
    public async Task TextSend_DumpOn_TitleWithHintsRecordsHints_ArtRecordsNone()
    {
        // 글 보내기: 줄 상자로 글자 자리를 지은 제목 지우기는 2:3·3:2 조각(native)과 hints, 같은 줄 상자를 가진 그림 속 글은 기본 조각과 none
        var dir = DumpOn();
        var title = TextSendRunTests.Page(_t, 0);
        var art = TextSendRunTests.Page(_t, 1, r => r with { Regions = [r.Regions[0] with { Kind = TextKind.Art }] });
        var images = new TextSendRunTests.FakeImages();
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new TextSendRunTests.FakeTexts()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [title, art], TextSendRun.AutoSends([title, art]), new TextRunOptions(true, true), null, default);

        Assert.Equal(2, outcome.Done);
        var turns = Names(dir).Where(n => n.StartsWith("erase-", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal)).Select(n =>
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, n)));
            var r = json.RootElement;
            return (r.GetProperty("shape").GetString(), r.TryGetProperty("zone", out var zone) ? zone.GetString() : null);
        }).Order().ToList();
        Assert.Equal([("default", "none"), ("native", "hints")], turns);
    }

    [Fact]
    public async Task TextSend_DumpOn_ZoneTitleByDefaultSendsThe2x3CropWhiteOutsideTheZone()
    {
        // 글자 자리가 있는 제목 지우기의 기본: 2:3·3:2 조각을 글자 자리 밖은 흰색으로 보내고 바꿀 자리는 지울 네모 가운데 글자 자리 안만 — 덤프는 native와 hints
        var dir = DumpOn();
        var page = TextSendRunTests.Page(_t, 0, paint: m => m.Rectangle(new Rect(0, 130, 200, 10), Scalar.All(40), -1));   // 2:3 조각에만 드는 글자 자리 밖의 띠
        var images = new TextSendRunTests.FakeImages();
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new TextSendRunTests.FakeTexts()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [page], TextSendRun.AutoSends([page]), new TextRunOptions(true, true), null, default);

        Assert.Equal((1, 0, 0), (outcome.Done, outcome.Refused, outcome.Failed));
        var erase = Assert.Single(images.Erases);
        using var source = ImgIo.Read(page.Source, ImreadModes.Color);
        using var expected = new Mat(source, new Rect(0, 4, 200, 142)).Clone();
        using (var outside = new Mat(142, 200, MatType.CV_8UC1, Scalar.All(255)))
        {
            outside.Rectangle(new Rect(8, 44, 184, 54), Scalar.All(0), -1);
            expected.SetTo(Scalar.All(255), outside);
        }
        using var sent = Cv2.ImDecode(erase.Crop, ImreadModes.Color);
        Assert.Equal((200, 142), (sent.Width, sent.Height));
        Assert.Equal(0.0, Cv2.Norm(sent, expected, NormTypes.INF));
        Assert.Equal((40, 255), (source.At<Vec3b>(135, 100).Item0, sent.At<Vec3b>(131, 100).Item0));
        using var mask = Cv2.ImDecode(erase.Mask, ImreadModes.Grayscale);
        using var allowed = new Mat(142, 200, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(new Rect(18, 44, 164, 54), Scalar.All(255), -1);
        Assert.Equal(0.0, Cv2.Norm(mask, allowed, NormTypes.INF));
        var id = Assert.Single(Names(dir), n => n.StartsWith("erase-", StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(("native", "hints"), (r.GetProperty("shape").GetString(), r.GetProperty("zone").GetString()));
        Assert.Equal((0, 4, 200, 142), RectOf(r.GetProperty("rect")));
    }

    /// <summary>덤프의 그 종류 기록을 번호 차례로 (이름에서 .json을 뗀 id와 내용)</summary>
    private static List<(string Id, JsonElement Json)> Turns(string dir, string kind) =>
        [.. Names(dir).Select(n => Regex.Match(n, "^(" + kind + @"-(\d+)-[0-9a-f]{6})\.json$")).Where(m => m.Success).OrderBy(m => int.Parse(m.Groups[2].Value))
            .Select(m => (m.Groups[1].Value, JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(dir, m.Value)))))];

    [Fact]
    public async Task TextSend_DumpOn_EachReadbackRecordedWithTheImageThatWasRead_AndTheRedrawWithItsPrompt()
    {
        // 그린 글자 다시 읽기마다 readback-번호.json(쪽·후보 id·번역·받은 답·읽힌 글·같은지)과 읽힌 그림, 다시 그리기는 결함 줄이 든 지시문까지 draw 기록에
        var dir = DumpOn();
        var page = TextSendRunTests.Page(_t, 0);
        string wrong = TextSendRunTests.FakeImages.Read("T001", "제목목");
        var images = new TextSendRunTests.FakeImages { Readback = n => n <= 2 ? wrong : null };   // 첫 그림은 두 번 다 다르게 읽힘
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new TextSendRunTests.FakeTexts()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [page], TextSendRun.AutoSends([page]), new TextRunOptions(true, true), null, default);

        Assert.Equal(1, outcome.Done);
        string? Str(JsonElement r, string key) => r.GetProperty(key).GetString();
        var reads = Turns(dir, "readback");
        Assert.Equal(3, reads.Count);
        Assert.Equal(("00.png", "T001", "제목", wrong, "제목목", false),
            (Str(reads[0].Json, "page"), Str(reads[0].Json, "regionId"), Str(reads[0].Json, "expected"), Str(reads[0].Json, "answer"), Str(reads[0].Json, "read"), reads[0].Json.GetProperty("match").GetBoolean()));
        Assert.Equal(("제목목", false), (Str(reads[1].Json, "read"), reads[1].Json.GetProperty("match").GetBoolean()));
        Assert.Equal(("제목", true), (Str(reads[2].Json, "read"), reads[2].Json.GetProperty("match").GetBoolean()));
        for (int i = 0; i < 3; i++) Assert.Equal(images.Readbacks[i].Png, File.ReadAllBytes(Path.Combine(dir, reads[i].Id + "-sent.png")));
        var draws = Turns(dir, "draw");
        Assert.Equal(2, draws.Count);
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(images.Draws[i].Prompt, Str(draws[i].Json, "prompt"));
            Assert.Equal(images.Draws[i].Png, File.ReadAllBytes(Path.Combine(dir, draws[i].Id + "-sent.png")));
        }
        Assert.DoesNotContain("Observed defects", Str(draws[0].Json, "prompt"));
        Assert.Contains("Observed defects: [{", Str(draws[1].Json, "prompt"));
    }

    [Fact]
    public async Task TextSend_DumpOn_PlanTurnRecordedWithTheCropItsPromptAndTheAnswer()
    {
        // 모양 나누기 턴마다 plan-번호.json(쪽·후보 id·요청 글·받은 답)과 보낸 조각 — 못 쓰는 답도 받은 그대로
        var dir = DumpOn();
        var page = TextSendRunTests.Page(_t, 0, r => r with { Regions = [r.Regions[0] with { Box = new SfxBox(50, 100, 900, 100) }] });
        var images = new TextSendRunTests.FakeImages { PlanAnswer = () => "not json" };
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new TextSendRunTests.FakeTexts()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [page], TextSendRun.AutoSends([page]), new TextRunOptions(true, true), null, default);

        Assert.Equal(1, outcome.Done);
        var plan = Assert.Single(Turns(dir, "plan"));
        var asked = Assert.Single(images.Plans);
        string? Str(string key) => plan.Json.GetProperty(key).GetString();
        Assert.Equal(("00.png", "T001", asked.Prompt, "not json"), (Str("page"), Str("regionId"), Str("prompt"), Str("answer")));
        Assert.Equal(asked.Png, File.ReadAllBytes(Path.Combine(dir, plan.Id + "-sent.png")));
    }

    [Fact]
    public async Task TextSend_DumpOn_UnusableReadbackAnswerRecordedAsIs()
    {
        // 못 쓰는 다시 읽기 답도 받은 그대로 남김 (읽힌 글·같은지는 비움)
        var dir = DumpOn();
        var page = TextSendRunTests.Page(_t, 0);
        var images = new TextSendRunTests.FakeImages { Readback = _ => "not json" };
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new TextSendRunTests.FakeTexts()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(images),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [page], TextSendRun.AutoSends([page]), new TextRunOptions(true, true), null, default);

        Assert.Equal(1, outcome.Done);
        var read = Assert.Single(Turns(dir, "readback")).Json;
        Assert.Equal("not json", read.GetProperty("answer").GetString());
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (read.GetProperty("read").ValueKind, read.GetProperty("match").ValueKind));
    }

    [Fact]
    public async Task TextSend_DumpOn_EachTranslationAndRefusalRecorded()
    {
        // 글 번역 답마다 text-번호.json — 쪽 이름·후보 id·종류·Codex가 읽은 원문·번역·방향, 거절이면 그 까닭 (그림은 안 남김)
        var dir = DumpOn();
        var good = TextSendRunTests.Page(_t, 0);
        var refused = TextSendRunTests.Page(_t, 1);
        var texts = new TextSendRunTests.FakeTexts
        {
            Answer = (page, target) => page.Name == "01.png"
                ? TextSendRunTests.FakeTexts.Miss(target, true, "글이 아님")
                : new([(target.RegionId, TextSendRunTests.FakeTexts.Item("제목 번역", "vertical"))], [], []),
        };
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(texts),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(new TextSendRunTests.FakeImages()),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [good, refused], TextSendRun.AutoSends([good, refused]), new TextRunOptions(true, true), null, default);

        Assert.Equal((1, 1), (outcome.Done, outcome.Refused));
        var names = Names(dir).Where(n => n.StartsWith("text-", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, names.Count);
        Assert.All(names, n => Assert.Matches(@"^text-\d+-[0-9a-f]{6}\.json$", n));
        var byPage = names.Select(n => JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(dir, n)))).ToDictionary(r => r.GetProperty("page").GetString()!);
        string? Str(JsonElement r, string key) => r.GetProperty(key).GetString();
        var t = byPage["00.png"];
        Assert.Equal(("T001", "title", "translated"), (Str(t, "regionId"), Str(t, "kind"), Str(t, "outcome")));
        Assert.Equal(("タイトル", "제목 번역", "vertical", null), (Str(t, "source"), Str(t, "translation"), Str(t, "direction"), Str(t, "reason")));
        var r = byPage["01.png"];
        Assert.Equal(("T001", "title", "refused"), (Str(r, "regionId"), Str(r, "kind"), Str(r, "outcome")));
        Assert.Equal((null, null, null, "글이 아님"), (Str(r, "source"), Str(r, "translation"), Str(r, "direction"), Str(r, "reason")));
    }

    [Fact]
    public async Task TextSend_DumpFolderUnwritable_TheRunStillFinishes()
    {
        // 덤프 자리가 파일이라 못 써도 글 보내기는 그대로 끝남
        var blocker = _t.At("not-a-folder");
        File.WriteAllText(blocker, "x");
        Environment.SetEnvironmentVariable(Var, blocker);
        var a = TextSendRunTests.Page(_t, 0);
        var run = new TextSendRun
        {
            TranslatorOverride = (_, _) => Task.FromResult<ISfxPageTranslator>(new TextSendRunTests.FakeTexts()),
            ImageOverride = (_, _) => Task.FromResult<ISfxImageClient>(new TextSendRunTests.FakeImages()),
        };

        var outcome = await run.RunAsync(TextSendRunTests.Settings(_t), [a], TextSendRun.AutoSends([a]), new TextRunOptions(true, true), null, default);

        Assert.Equal((1, 0, 0, false), (outcome.Done, outcome.Refused, outcome.Failed, outcome.Stopped));
        Assert.Equal("x", File.ReadAllText(blocker));
    }

    /// <summary>글 없는 조각을 (폭 + 60)으로 늘려 판을 다 채운 답 (꼴이 다름)</summary>
    private static byte[] Stretched()
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c);
        using var wide = new Mat();
        Cv2.Resize(cut, wide, new Size(c.Width + 60, c.Height), 0, 0, InterpolationFlags.Lanczos4);
        return Png(wide);
    }

    [Theory]
    [InlineData("far", "aligned", "misaligned", "Misaligned")]
    [InlineData("faint", "aligned", "unchanged", "ok")]
    [InlineData("stretched", "aligned", "shape", "ok")]
    [InlineData("hole", "direct", null, "Uncovered")]
    public async Task Erase_DumpOn_RecordsTheRoute(string kind, string path, string? firstTry, string outcome)
    {
        // 곧은 길(direct)·맞추기 길(aligned)과 맞추기 길로 간 까닭 — 꼴이 다름(shape)·곧은 길이 안 바뀜(unchanged)·맞추지 않은 둘레가 어긋남(misaligned)
        var dir = DumpOn();
        using var page = kind == "faint" ? FlatInked(120) : Inked();
        byte[] answer = kind switch { "far" => Shifted(30, 0), "faint" => FlatShifted(6, -4), "stretched" => Stretched(), _ => WithHole(100, 80) };

        try { using (await Erase(new Fake((_, _) => answer), page)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal((path, firstTry, outcome), (r.GetProperty("path").GetString(), r.GetProperty("firstTry").GetString(), r.GetProperty("outcome").GetString()));
        // 맞추지 않은 둘레는 곧은 길이 바뀐 자리를 찾았을 때만 잼
        Assert.Equal(kind == "far", r.GetProperty("identity").ValueKind == JsonValueKind.Object);
    }

    [Fact]
    public async Task Erase_DumpOn_IdentityNumbersAreCarrotsPreAlignmentNumbers()
    {
        // 곧은 길이 잰 맞추지 않은 둘레 = 맞추기 길의 자리 맞추기가 옮기기 전에 잰 수 (같은 바탕인 보낸 조각·같은 뺀 자리) — 둘레의 검열 자리는 보낸 조각에서만 흰색
        var dir = DumpOn();
        using var page = Inked();
        using var censor = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        censor.Rectangle(new Rect(36, 36, 18, 18), Scalar.All(255), -1);
        var answer = Shifted(30, 0);

        await Assert.ThrowsAsync<SfxDrawException>(() => SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, censor, null, Box, "ドン", [], default));

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(("aligned", "misaligned"), (r.GetProperty("path").GetString(), r.GetProperty("firstTry").GetString()));
        var identity = r.GetProperty("identity");
        var registration = r.GetProperty("registration");
        Assert.Equal(registration.GetProperty("samples").GetInt32(), identity.GetProperty("samples").GetInt32());
        Assert.Equal(registration.GetProperty("contextErrorBefore").GetDouble(), identity.GetProperty("contextError").GetDouble());
    }

    [Theory]
    [InlineData(true, "aligned", "zone", "ok")]
    [InlineData(false, "aligned", "unchanged", "Misaligned")]
    public async Task Erase_DumpOn_ZoneAnswerOfTheSameShape_RouteByHiddenPixels(bool zoned, string path, string? firstTry, string outcome)
    {
        // 같은 꼴의 답에 가린 흰색이 검게 돌아옴: 글자 자리가 있으면 곧은 길 없이 맞추기 길에서 맞춰 붙고, 없으면 가린 흰색이 소음 문턱을 부풀려 맞추기 길에서 어긋남으로 건너뜀
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = SfxEraseZoneTests.Hidden(SfxEraseZoneTests.Zone);
        using var crop = SfxEraseZoneTests.Blackened(clean, hidden, 3);
        var answer = Png(crop);

        try { using (await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: zoned ? PlanOf().Crop : null)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal((path, firstTry, outcome), (r.GetProperty("path").GetString(), r.GetProperty("firstTry").GetString(), r.GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task Erase_DumpOn_ZoneAnswerOfTheSameShape_AlignedNumbersLeaveHiddenPixelsOut()
    {
        // 맞추기 길의 둘레·경계·소음 문턱은 보이는 픽셀로만 잼 — 둘레가 그대로라 받아들여지고 둘레·경계 오차 0, 문턱은 바닥값
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        using var hidden = SfxEraseZoneTests.Hidden(SfxEraseZoneTests.Zone);
        using var crop = SfxEraseZoneTests.Blackened(clean, hidden, 3);
        var answer = Png(crop);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(("aligned", "zone"), (r.GetProperty("path").GetString(), r.GetProperty("firstTry").GetString()));
        var registration = r.GetProperty("registration");
        Assert.True(registration.GetProperty("accepted").GetBoolean());
        Assert.True(registration.GetProperty("samples").GetInt32() >= 32);
        Assert.Equal((0.0, 0.0), (registration.GetProperty("contextErrorAfter").GetDouble(), registration.GetProperty("boundary").GetProperty("worst").GetDouble()));
        Assert.Equal((24.0, 14.0), (r.GetProperty("thresholds").GetProperty("fine").GetDouble(), r.GetProperty("thresholds").GetProperty("coarse").GetDouble()));
    }

    [Fact]
    public async Task Erase_DumpOn_ZoneNoisyAnswer_ThresholdsFollowTheVisibleNoise()
    {
        // 채널마다 큰 잡음을 얹고 가린 흰색은 검게 돌아온 답: 소음 문턱은 보이는 잡음을 따라 바닥값보다 높음 — 가린 자리의 0이 문턱을 끌어내리지 않음 (못 맞춰 건너뛰어도 문턱은 덤프에 남음)
        var dir = DumpOn();
        using var page = Inked();
        using var noisy = Clean();
        var rnd = new Random(25);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                var v = noisy.At<Vec3b>(y, x);
                byte Jitter(byte b) => (byte)Math.Clamp(b + rnd.Next(-40, 41), 0, 255);
                noisy.Set(y, x, new Vec3b(Jitter(v.Item0), Jitter(v.Item1), Jitter(v.Item2)));
            }
        using var hidden = SfxEraseZoneTests.Hidden(SfxEraseZoneTests.Zone);
        using var crop = SfxEraseZoneTests.Blackened(noisy, hidden, 3);
        var answer = Png(crop);

        try { using (await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: PlanOf().Crop)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal("aligned", r.GetProperty("path").GetString());
        double fine = r.GetProperty("thresholds").GetProperty("fine").GetDouble(), coarse = r.GetProperty("thresholds").GetProperty("coarse").GetDouble();
        Assert.True(fine >= 27 && coarse >= 26, $"fine={fine} coarse={coarse}");
    }

    /// <summary>틀이 다른 답: (조각 폭 + 60) × 조각 높이의 흰 판에 글 없는 조각을 왼쪽에서 6px 띄워 놓음 (가운데가 아님)</summary>
    private static byte[] OffCenterLetterbox()
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(255));
        using (var at = new Mat(canvas, new Rect(6, 0, c.Width, c.Height)))
        using (var cut = new Mat(page, c))
            cut.CopyTo(at);
        return Png(canvas);
    }

    [Theory]
    [InlineData("exact", "")]
    [InlineData("far", "resize")]
    [InlineData("rescued", "resize")]
    [InlineData("blank", "resize center-crop")]
    [InlineData("offcenter", "resize center-crop matched-crop")]
    public async Task Erase_DumpOn_ListsEveryFramingTried(string kind, string framings)
    {
        // 맞추기 길이 본 틀을 본 차례대로 — 곧은 길이면 없음, 꼴이 같으면 통째로 늘린 틀 하나, 꼴이 다르면 맞을 때까지 자른 틀
        var dir = DumpOn();
        using var page = Inked();
        byte[] answer = kind switch { "exact" => CleanCut(PlanOf().Crop), "far" => Shifted(30, 0), "rescued" => Shifted(8, 0), "blank" => Blank(), _ => OffCenterLetterbox() };

        try { using (await Erase(new Fake((_, _) => answer), page)) { } }
        catch (SfxDrawException) { }

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var frames = json.RootElement.GetProperty("frames");
        if (framings == "")
        {
            Assert.Equal(JsonValueKind.Null, frames.ValueKind);
            return;
        }
        var list = frames.EnumerateArray().ToList();
        Assert.Equal(framings, string.Join(" ", list.Select(f => f.GetProperty("framing").GetString())));
        foreach (var f in list)
        {
            Assert.True(f.GetProperty("contextErrorAfter").GetDouble() >= 0);
            Assert.True(f.GetProperty("boundaryWorst").GetDouble() >= 0);
        }
        // 통째로 늘린 틀은 자른 자리가 없고, 맞은 틀은 마지막에만
        Assert.Equal(JsonValueKind.Null, list[0].GetProperty("cropBounds").ValueKind);
        Assert.All(list.SkipLast(1), f => Assert.False(f.GetProperty("accepted").GetBoolean()));
        double context = list[^1].GetProperty("contextErrorAfter").GetDouble(), worst = list[^1].GetProperty("boundaryWorst").GetDouble();
        // 조금 밀린 답: 적는 둘레 오차는 자리를 찾아 맞춘 뒤의 것이라 작음 (맞추기 전에는 문턱을 넘음)
        if (kind == "rescued") Assert.True(context <= 0.06, $"context={context}");
        if (kind == "offcenter")
        {
            Assert.Equal((30, 0, 112, 127), RectOf(list[1].GetProperty("cropBounds")));
            Assert.Equal((6, 0, 112, 127), RectOf(list[2].GetProperty("cropBounds")));
            Assert.True(list[2].GetProperty("accepted").GetBoolean());
            // 맞은 틀의 수는 받아들임 문턱 안 (둘레 오차 ≤ 0.06 · 지울 네모 경계 최악 ≤ 0.12), 앞의 두 틀은 둘레 오차가 문턱을 넘음
            Assert.True(context <= 0.06 && worst <= 0.12, $"context={context} worst={worst}");
            Assert.All(list.Take(2), f => Assert.True(f.GetProperty("contextErrorAfter").GetDouble() > 0.06));
        }
    }

    [Fact]
    public async Task Erase_DumpOn_FirstAcceptedFrameEndsTheSearch()
    {
        // 앞 틀이 맞으면 뒤 틀은 안 셈 — 가운데에서 조금 비켜 띠를 두른 답은 가운데 자른 틀이 맞춰 받아들여지고 맞춘 자리 틀은 안 봄
        var dir = DumpOn();
        using var page = Inked();
        using var clean = Clean();
        var c = PlanOf().Crop;
        using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(255));
        using (var at = new Mat(canvas, new Rect(27, 0, c.Width, c.Height)))
        using (var cut = new Mat(clean, c))
            cut.CopyTo(at);
        var answer = Png(canvas);

        using var piece = await Erase(new Fake((_, _) => answer), page);

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        var frames = r.GetProperty("frames").EnumerateArray().ToList();
        Assert.Equal("resize center-crop", string.Join(" ", frames.Select(f => f.GetProperty("framing").GetString())));
        Assert.True(frames[1].GetProperty("accepted").GetBoolean());
        Assert.Equal(("center-crop", "ok"), (r.GetProperty("framing").GetString(), r.GetProperty("outcome").GetString()));
    }

    /// <summary>그림 도구 대역 — 지우기 청에 정해 둔 예외를 던짐 (받은 그림 없음)</summary>
    private sealed class Thrower(Exception thrown) : ISfxImageClient
    {
        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct) => Task.FromException<byte[]>(thrown);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("turn")]
    public async Task Erase_DumpOn_FailedGenerationStillWritesSentMaskAndRecord(string kind)
    {
        // 지우기 청이 거절·실패해 받은 그림이 없어도 보낸 조각·마스크·기록은 남김 — 받은 그림 파일은 없고 결과는 error + 글의 첫 줄
        var dir = DumpOn();
        using var page = Inked();
        Exception thrown = kind == "refused" ? new SfxImageRefusedException("blocked by moderation\nsecond line", sexual: true) : new CodexException("turn failed\r\nmore");

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => Erase(new Thrower(thrown), page));

        Assert.Same(thrown, ex);
        var names = Names(dir);
        var id = Assert.Single(names, n => n.EndsWith(".json"))[..^".json".Length];
        Assert.Equal([$"{id}-mask.png", $"{id}-sent.png", $"{id}.json"], names);
        AssertNoPageImage(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(("error", kind == "refused" ? "blocked by moderation" : "turn failed"), (r.GetProperty("outcome").GetString(), r.GetProperty("error").GetString()));
        Assert.Equal(JsonValueKind.Null, r.GetProperty("generatedSize").ValueKind);
        Assert.Equal((W, H), SizeOf(r.GetProperty("pageSize")));
    }

    [Theory]
    [InlineData(true, "canceled", null)]
    [InlineData(false, "error", "timed out")]
    public async Task Erase_DumpOn_StopDuringTheTurn_RecordedAsCanceled_TimeoutStaysAnError(bool userStop, string outcome, string? error)
    {
        // 멈춤(토큰이 멈춤)은 canceled, 토큰은 그대로인 멈춤 예외(시간 초과 꼴)는 error + 글의 첫 줄 — 둘 다 같은 예외가 그대로 올라감
        var dir = DumpOn();
        using var page = Inked();
        using var cts = new CancellationTokenSource();
        if (userStop) cts.Cancel();
        Exception thrown = userStop ? new OperationCanceledException(cts.Token) : new TaskCanceledException("timed out\nmore");

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SfxCodexEraseStage.EraseOneAsync(new Thrower(thrown), page, null, null, Box, "ドン", [], cts.Token));

        Assert.Same(thrown, ex);
        var names = Names(dir);
        var id = Assert.Single(names, n => n.EndsWith(".json"))[..^".json".Length];
        Assert.Equal([$"{id}-mask.png", $"{id}-sent.png", $"{id}.json"], names);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal((outcome, error), (r.GetProperty("outcome").GetString(), r.GetProperty("error").GetString()));
    }

    [Fact]
    public async Task Erase_TwoTurns_TwoIdsNothingOverwritten()
    {
        var dir = DumpOn();
        using var page = Inked();
        var client = new Fake((_, _) => CleanCut(PlanOf().Crop));

        using (await Erase(client, page)) { }
        using (await Erase(client, page)) { }

        var ids = Names(dir).Where(n => n.EndsWith(".json")).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.Equal(8, Names(dir).Length);
    }

    /// <summary>그림 도구 대역 — 그림 청에 정해 둔 그림을 돌려줌</summary>
    private sealed class Drawer(byte[] reply) : ISfxImageClient
    {
        public readonly List<string> Prompts = [];
        public readonly List<byte[]> References = [];

        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
        {
            Prompts.Add(prompt);
            References.Add(pngs.Single());
            return Task.FromResult(reply);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>초록 바탕에 짙은 네모를 그린 64×48 그림 (효과음 기준 바탕 — 걷을 수 있음)</summary>
    private static byte[] Lettering()
    {
        using var m = new Mat(48, 64, MatType.CV_8UC3, new Scalar(0, 255, 0));
        Cv2.Rectangle(m, new Rect(16, 12, 32, 24), new Scalar(17, 17, 17), -1);
        return Png(m);
    }

    [Fact]
    public async Task Draw_DumpOn_WritesTheAnswerAndRecord()
    {
        var dir = DumpOn();
        using var page = Inked();
        var reply = Lettering();
        var client = new Drawer(reply);

        var drawn = await SfxImageRun.DrawAsync(client, page, Box, "sfx-FX001", "ドン", "쾅", "horizontal", null, default);

        Assert.NotEmpty(drawn.Png);
        var names = Names(dir);
        var id = Assert.Single(names, n => n.EndsWith(".json"))[..^".json".Length];
        Assert.Matches(@"^draw-\d+-[0-9a-f]{6}$", id);
        Assert.Equal([$"{id}-answer.png", $"{id}-sent.png", $"{id}.json"], names);
        Assert.Equal(reply, File.ReadAllBytes(Path.Combine(dir, $"{id}-answer.png")));
        // 보낸 참고 그림과 지시문도 그대로
        Assert.Equal(Assert.Single(client.References), File.ReadAllBytes(Path.Combine(dir, $"{id}-sent.png")));
        AssertNoPageImage(dir);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        var r = json.RootElement;
        Assert.Equal(Assert.Single(client.Prompts), r.GetProperty("prompt").GetString());
        Assert.Equal(Asked(Assert.Single(client.Prompts)), SizeOf(r.GetProperty("requestedSize")));
        Assert.Equal((64, 48), SizeOf(r.GetProperty("returnedSize")));
        Assert.Equal("ok", r.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task Draw_DumpOn_UnkeyableAnswerRecordsWhy()
    {
        var dir = DumpOn();
        using var page = Inked();
        using var white = new Mat(48, 64, MatType.CV_8UC3, Scalar.All(255));

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => SfxImageRun.DrawAsync(new Drawer(Png(white)), page, Box, "sfx-FX001", "ドン", "쾅", "horizontal", null, default));

        var id = Assert.Single(Names(dir), n => n.EndsWith(".json"))[..^".json".Length];
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, $"{id}.json")));
        Assert.Equal(ex.Message, json.RootElement.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task DumpOff_WritesNothing()
    {
        var dir = DumpOn();
        Environment.SetEnvironmentVariable(Var, null);
        using var page = Inked();

        using (await Erase(new Fake((_, _) => CleanCut(PlanOf().Crop)), page)) { }
        await SfxImageRun.DrawAsync(new Drawer(Lettering()), page, Box, "sfx-FX001", "ドン", "쾅", "horizontal", null, default);

        Assert.Empty(Names(dir));
    }

    [Fact]
    public async Task DumpFolderUnwritable_TheTurnStillSucceeds()
    {
        var blocker = _t.At("not-a-folder");
        File.WriteAllText(blocker, "x");
        Environment.SetEnvironmentVariable(Var, blocker);
        using var page = Inked();

        using var piece = await Erase(new Fake((_, _) => CleanCut(PlanOf().Crop)), page);
        var drawn = await SfxImageRun.DrawAsync(new Drawer(Lettering()), page, Box, "sfx-FX001", "ドン", "쾅", "horizontal", null, default);

        Assert.Equal(PlanOf().Crop, piece.At);
        Assert.NotEmpty(drawn.Png);
        Assert.Equal("x", File.ReadAllText(blocker));
    }
}
