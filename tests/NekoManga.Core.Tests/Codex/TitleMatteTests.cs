using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>컬러 제목의 단색 바탕 채널 고르기 — 조각이 가장 덜 쓰는 채널 (치우친 정도의 99번째 백분위가 가장 작은 것, 같으면 초록·파랑·빨강 차례)</summary>
public class TitleMatteTests
{
    /// <summary>Mat은 BGR이라 순서를 바꿔 줌</summary>
    private static Scalar Rgb(int r, int g, int b) => new(b, g, r);

    /// <summary>바탕 위에 채운 네모(30%)와 그 외곽선을 얹은 100×40 조각</summary>
    private static Mat Logo(Scalar back, Scalar fill, Scalar line)
    {
        var m = new Mat(40, 100, MatType.CV_8UC3, back);
        Cv2.Rectangle(m, new Rect(10, 8, 50, 24), fill, -1);
        Cv2.Rectangle(m, new Rect(10, 8, 50, 24), line, 3);
        return m;
    }

    [Fact]
    public void Channel_GreenLogo_AvoidsGreen()
    {
        using var crop = Logo(Rgb(255, 255, 255), Rgb(0, 200, 0), Rgb(0, 90, 0));

        Assert.Equal(2, TitleMatte.Channel(crop));   // 빨강·파랑이 같으면 파랑
    }

    [Fact]
    public void Channel_PinkAndBlack_PicksGreen()
    {
        using var crop = Logo(Rgb(255, 255, 255), Rgb(255, 20, 147), Rgb(0, 0, 0));

        Assert.Equal(1, TitleMatte.Channel(crop));   // 초록·파랑이 같으면 초록
    }

    [Fact]
    public void Channel_Gray_PicksGreen()
    {
        using var crop = Logo(Rgb(200, 200, 200), Rgb(40, 40, 40), Rgb(250, 250, 250));

        Assert.Equal(1, TitleMatte.Channel(crop));   // 치우친 데가 없으면 셋이 같음
    }

    [Fact]
    public void Channel_BlueSky_AvoidsBlue()
    {
        using var crop = Logo(Rgb(60, 140, 230), Rgb(255, 255, 255), Rgb(220, 220, 230));   // 하늘에 흰 구름

        Assert.Equal(1, TitleMatte.Channel(crop));   // 빨강·초록이 같으면 초록
    }

    [Fact]
    public void Channel_BlueAndGreen_PicksRed()
    {
        using var crop = Logo(Rgb(30, 90, 220), Rgb(20, 200, 40), Rgb(10, 60, 20));   // 파란 바탕의 초록 글자

        Assert.Equal(0, TitleMatte.Channel(crop));   // 빨강만 안 씀
    }

    [Fact]
    public void Channel_Cyan_PicksGreen()
    {
        using var crop = Logo(Rgb(255, 255, 255), Rgb(0, 200, 200), Rgb(0, 100, 100));   // 청록 글자

        Assert.Equal(1, TitleMatte.Channel(crop));   // 초록·파랑이 같이 센 곳은 어느 쪽으로도 안 치우친 것
    }

    [Fact]
    public void Channel_VioletAndGreen_PicksRed()
    {
        using var crop = Logo(Rgb(255, 255, 255), Rgb(0, 200, 0), Rgb(200, 0, 210));   // 초록 글자에 보라 외곽선

        Assert.Equal(0, TitleMatte.Channel(crop));   // 보라의 빨강은 파랑에 눌려 빨강으로 치우친 게 아님
    }

    [Fact]
    public void Channel_DustyRoseAndGreen_PicksBlue()
    {
        using var crop = Logo(Rgb(255, 255, 255), Rgb(0, 200, 0), Rgb(150, 50, 140));   // 초록 글자에 장밋빛 외곽선

        Assert.Equal(2, TitleMatte.Channel(crop));   // 장밋빛의 파랑은 빨강에 눌려 파랑으로 치우친 게 아님 (빨강은 조금 치우침)
    }

    [Theory]
    [InlineData(25, 40, 0, 1)]
    [InlineData(25, 40, 10, 1)]    // 1%까지는 튀는 픽셀로 치고 안 셈
    [InlineData(25, 40, 11, 2)]    // 1%를 넘으면 셈 — 초록을 피해 파랑
    [InlineData(25, 40, 300, 2)]
    [InlineData(7, 143, 10, 1)]    // 1,001픽셀 — 1% 몫이 정수가 아니어도 1%를 넘으면 셈
    [InlineData(7, 143, 11, 2)]
    public void Channel_StrayPixels_OnlyOverOnePercentCount(int rows, int cols, int strays, int want)
    {
        using var crop = new Mat(rows, cols, MatType.CV_8UC3, Rgb(128, 128, 128));   // 회색
        for (int i = 0; i < strays; i++) crop.Set(i / cols, i % cols, new Vec3b(0, 255, 0));   // 순수 초록

        Assert.Equal(want, TitleMatte.Channel(crop));
    }

    [Fact]
    public void Channel_SubMatrix_ReadsOnlyThatRegion()
    {
        // 왼쪽 반은 초록, 오른쪽 반은 파랑인 쪽
        using var page = new Mat(40, 100, MatType.CV_8UC3, Rgb(0, 255, 0));
        using var crop = new Mat(page, new Rect(50, 0, 50, 40));
        crop.SetTo(Rgb(0, 0, 255));

        Assert.Equal(1, TitleMatte.Channel(crop));   // 오른쪽 조각은 파랑만 씀 — 빨강·초록 같으면 초록
        Assert.Equal(0, TitleMatte.Channel(page));   // 쪽 전체면 초록·파랑을 다 써서 빨강
    }

    [Fact]
    public void Channel_NotEightBitBgr_Throws()
    {
        foreach (var type in new[] { MatType.CV_8UC1, MatType.CV_8UC4, MatType.CV_16UC3 })
        {
            using var m = new Mat(4, 4, type, Scalar.All(0));
            Assert.Throws<ArgumentException>(() => TitleMatte.Channel(m));
        }
        using var empty = new Mat();
        Assert.Throws<ArgumentException>(() => TitleMatte.Channel(empty));
    }

    /// <summary>그림 도구가 고른 채널의 바탕에 로고(흰 바탕이 아닌 픽셀)를 그렸다고 치고 바탕을 걷어, 불투명하게 안 남은 로고 픽셀 수를 셈</summary>
    private static int Punched(Mat crop, int channel)
    {
        using var back = new Mat();
        Cv2.InRange(crop, Scalar.All(255), Scalar.All(255), back);
        using var ink = new Mat();
        Cv2.BitwiseNot(back, ink);
        using var sheet = new Mat(crop.Rows, crop.Cols, MatType.CV_8UC3, channel switch { 0 => Rgb(255, 0, 0), 1 => Rgb(0, 255, 0), _ => Rgb(0, 0, 255) });
        crop.CopyTo(sheet, ink);
        using var keyed = SfxLayerKey.Key(sheet, channel);

        int rows = keyed.Rows, cols = keyed.Cols, punched = 0;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
                if (ink.At<byte>(y, x) != 0 && keyed.At<Vec4b>(y, x).Item3 != 255) punched++;
        return punched;
    }

    [Theory]
    [InlineData(0, 200, 0, 0, 90, 0)]        // 초록 글자
    [InlineData(255, 20, 147, 0, 0, 0)]      // 분홍 글자·검은 외곽선
    [InlineData(0, 200, 200, 0, 100, 100)]   // 청록 글자
    [InlineData(0, 200, 0, 200, 0, 210)]     // 초록 글자에 보라 외곽선
    [InlineData(0, 200, 0, 150, 50, 140)]    // 초록 글자에 장밋빛 외곽선
    public void Channel_ChosenMatte_KeysOutWithoutPunchingTheLogo(int fr, int fg, int fb, int lr, int lg, int lb)
    {
        using var crop = Logo(Rgb(255, 255, 255), Rgb(fr, fg, fb), Rgb(lr, lg, lb));

        Assert.Equal(0, Punched(crop, TitleMatte.Channel(crop)));   // 로고 픽셀이 하나도 안 비침
    }
}

/// <summary>DrawAsync가 효과음 길 그대로이면서 바탕 채널·묶음 설명을 받는지 (가짜 그림 도구가 받은 지시문·그림으로 봄)</summary>
public class TitleMatteDrawTests
{
    private static Scalar Rgb(int r, int g, int b) => new(b, g, r);

    /// <summary>자리마다 색이 달라 조각이 어디서 왔는지 알 수 있는 400×300 쪽 (BGR)</summary>
    private static Mat Page()
    {
        const int w = 400, h = 300;
        var page = new Mat(h, w, MatType.CV_8UC3);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                page.Set(y, x, new Vec3b((byte)(x * 7 + y), (byte)(y * 5 + x * 3), (byte)(x + y * 11)));
        return page;
    }

    /// <summary>3:1 안의 조각 (120×60)과 3:1을 넘어 바탕으로 넓히는 가는 조각 (240×12 → 240×80)</summary>
    private static SfxBox BoxOf(bool thin) => thin ? new SfxBox(100, 400, 600, 40) : new SfxBox(100, 100, 300, 200);

    /// <summary>받은 지시문·그림을 적고 정한 그림을 돌려주는 그림 대역</summary>
    private sealed class CapturingImages(byte[] reply) : ISfxImageClient
    {
        public string? Prompt;
        public IReadOnlyList<byte[]>? Pngs;

        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
        {
            (Prompt, Pngs) = (prompt, pngs);
            return Task.FromResult(reply);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>고른 채널의 바탕에 검은 네모 하나를 그린 그림 (PNG)</summary>
    private static byte[] MatteReply(int channel)
    {
        using var m = new Mat(64, 64, MatType.CV_8UC3, channel switch { 0 => Rgb(255, 0, 0), 1 => Rgb(0, 255, 0), _ => Rgb(0, 0, 255) });
        Cv2.Rectangle(m, new Rect(16, 16, 32, 32), new Scalar(17, 17, 17), -1);
        Cv2.ImEncode(".png", m, out var png);
        return png;
    }

    /// <summary>바꾸기 전 길이 보내던 참고 그림 — 조각 그대로, 가는 조각이면 초록 바탕 가운데에 조각</summary>
    private static byte[] GreenReference(Mat page, Rect rect, SfxCanvas canvas)
    {
        using var crop = new Mat(page, rect);
        using var sheet = canvas.Widened ? new Mat(canvas.H, canvas.W, MatType.CV_8UC3, Rgb(0, 255, 0)) : crop.Clone();
        if (canvas.Widened)
        {
            using var at = new Mat(sheet, new Rect(canvas.Left, canvas.Top, crop.Width, crop.Height));
            crop.CopyTo(at);
        }
        Cv2.ImEncode(".png", sheet, out var png);
        return png;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DrawAsync_NoMatte_SameRequestAsBefore(bool thin)
    {
        using var page = Page();
        var box = BoxOf(thin);
        var images = new CapturingImages(MatteReply(1));

        var drawn = await SfxImageRun.DrawAsync(images, page, box, "FX001", "ドン", "쾅", "horizontal", null, default);

        // 효과음 길 그대로 — 검은 글·흰 테라 초록 바탕, 묶음 줄 없음, 조각 그대로
        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var canvas = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height);
        Assert.Equal(thin, canvas.Widened);
        Assert.Equal(SfxDrawPlan.Prompt(new SfxDrawRequest("FX001", "ドン", "쾅", "horizontal", rect, page.Width, page.Height, canvas, 1)), images.Prompt);
        Assert.Contains("flat #00ff00 chroma-key", images.Prompt);
        Assert.DoesNotContain("Additional observed family characteristics", images.Prompt);
        Assert.Equal(GreenReference(page, rect, canvas), Assert.Single(images.Pngs!));
        Assert.Equal(canvas.Render, drawn.Render);
    }

    /// <summary>바탕 채널의 색 (BGR)</summary>
    private static Vec3b MatteBgr(int channel) => channel switch { 0 => new Vec3b(0, 0, 255), 1 => new Vec3b(0, 255, 0), _ => new Vec3b(255, 0, 0) };

    [Theory]
    [InlineData(0, "#ff0000")]
    [InlineData(1, "#00ff00")]
    [InlineData(2, "#0000ff")]
    public async Task DrawAsync_WithMatte_AsksAndKeysThatChannel(int channel, string hex)
    {
        using var page = Page();
        var box = BoxOf(true);
        var images = new CapturingImages(MatteReply(channel));

        var drawn = await SfxImageRun.DrawAsync(images, page, box, "T001", "ドン", "쾅", "horizontal", null, default, matteChannel: channel);

        // 지시문은 고른 채널과 제목·글 캔버스(3:2 안)로 지은 요청과 같음
        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var canvas = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height, SfxDrawPlan.TextCanvasRatio);
        Assert.Equal(SfxDrawPlan.Prompt(new SfxDrawRequest("T001", "ドン", "쾅", "horizontal", rect, page.Width, page.Height, canvas, channel)), images.Prompt);
        Assert.Contains($"flat {hex} chroma-key", images.Prompt);
        // 넓힌 참고 그림의 덧댄 바탕도 그 색
        using var sent = Cv2.ImDecode(images.Pngs![0], ImreadModes.Color);
        Assert.Equal(MatteBgr(channel), sent.At<Vec3b>(0, 0));
        // 받은 그림은 그 채널로 바탕을 걷고 글자 자리(네모 + 사방 4픽셀)만 남김 — 바탕은 투명, 글자는 남음
        using var layer = Cv2.ImDecode(drawn.Png, ImreadModes.Unchanged);
        Assert.Equal((40, 40), (layer.Width, layer.Height));
        Assert.Equal(0, layer.At<Vec4b>(0, 0).Item3);
        Assert.Equal(255, layer.At<Vec4b>(20, 20).Item3);
    }

    [Fact]
    public async Task DrawAsync_WithMatte_LongCrop_IsSentOnAThreeToTwoCanvas()
    {
        // 제목·그림 속 글은 길쭉한 조각을 3:2 캔버스 가운데에 놓아 보냄 (그림 도구가 그 비율 그대로 돌려줌 — 3:1 캔버스는 다른 비율로 돌아와 글자가 눌림)
        using var page = Page();
        var box = BoxOf(true);
        var images = new CapturingImages(MatteReply(1));

        await SfxImageRun.DrawAsync(images, page, box, "T001", "ドン", "쾅", "horizontal", null, default, matteChannel: 1);

        // 조각 240×12 → 캔버스 240×160, 조각은 위에서 74
        using var sent = Cv2.ImDecode(images.Pngs![0], ImreadModes.Color);
        Assert.Equal((240, 160), (sent.Width, sent.Height));
        Assert.Equal(MatteBgr(1), sent.At<Vec3b>(73, 0));
        Assert.Equal(page.At<Vec3b>(120, 40), sent.At<Vec3b>(74, 0));
        Assert.Equal(page.At<Vec3b>(131, 279), sent.At<Vec3b>(85, 239));
        Assert.Equal(MatteBgr(1), sent.At<Vec3b>(86, 239));
        Assert.Contains("Foreground-only canvas planned before generation: 240x160; original lettering area x=0, y=74, width=240, height=12.", images.Prompt);
    }

    [Fact]
    public async Task DrawAsync_WithMatte_LayerIsCutToTheLettering_AndItsBoxFollows()
    {
        // 받은 그림에서 글자가 있는 자리만 레이어로 남기고 놓일 상자도 그만큼 줄임 (캔버스 전체가 상자면 곁의 후보까지 가려진 것으로 봄)
        using var page = Page();
        var box = BoxOf(false);
        var images = new CapturingImages(MatteReply(1));

        var drawn = await SfxImageRun.DrawAsync(images, page, box, "T001", "ドン", "쾅", "horizontal", null, default, matteChannel: 1);

        // 받은 그림 64×64의 네모 (16,16,32,32)에 사방 4픽셀 → (12,12,40,40)
        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var whole = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height, SfxDrawPlan.TextCanvasRatio).Render;
        Assert.Equal(whole.X + 12 / 64.0 * whole.W, drawn.Render.X, 9);
        Assert.Equal(whole.Y + 12 / 64.0 * whole.H, drawn.Render.Y, 9);
        Assert.Equal(40 / 64.0 * whole.W, drawn.Render.W, 9);
        Assert.Equal(40 / 64.0 * whole.H, drawn.Render.H, 9);
    }

    [Fact]
    public async Task DrawAsync_WithGroup_AddsTheStyleGroupLine_OnlyToThePrompt()
    {
        using var page = Page();
        var box = BoxOf(false);
        var images = new CapturingImages(MatteReply(1));

        await SfxImageRun.DrawAsync(images, page, box, "T001", "ドン", "쾅", "horizontal", null, default, group: "gold lettering with a dark outline");

        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var canvas = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height);
        Assert.Contains("Additional observed family characteristics: \"gold lettering with a dark outline\". Use only where consistent with the source crop.", images.Prompt);
        Assert.Equal(GreenReference(page, rect, canvas), Assert.Single(images.Pngs!));   // 그림은 그대로
    }

    [Fact]
    public async Task DrawAsync_WithMatte_WideReply_BoxIsScaledBySideOfTheReply()
    {
        // 받은 그림이 정사각형이 아니어도 잘라 낸 자리를 가로는 너비로·세로는 높이로 상자에 옮김
        using var page = Page();
        var box = BoxOf(false);
        byte[] reply;
        using (var m = new Mat(64, 96, MatType.CV_8UC3, Rgb(0, 255, 0)))
        {
            Cv2.Rectangle(m, new Rect(30, 16, 24, 32), new Scalar(17, 17, 17), -1);
            Cv2.ImEncode(".png", m, out reply);
        }
        var images = new CapturingImages(reply);

        var drawn = await SfxImageRun.DrawAsync(images, page, box, "T001", "ドン", "쾅", "horizontal", null, default, matteChannel: 1);

        // 받은 그림 96×64의 네모 (30,16,24,32)에 사방 4픽셀 → (26,12,32,40)
        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var whole = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height, SfxDrawPlan.TextCanvasRatio).Render;
        Assert.Equal(whole.X + 26 / 96.0 * whole.W, drawn.Render.X, 9);
        Assert.Equal(whole.Y + 12 / 64.0 * whole.H, drawn.Render.Y, 9);
        Assert.Equal(32 / 96.0 * whole.W, drawn.Render.W, 9);
        Assert.Equal(40 / 64.0 * whole.H, drawn.Render.H, 9);
        using var layer = Cv2.ImDecode(drawn.Png, ImreadModes.Unchanged);
        Assert.Equal((32, 40), (layer.Width, layer.Height));
    }

    /// <summary>그림의 모양과 픽셀 전부의 지문</summary>
    private static string Digest(Mat m)
    {
        using var flat = m.Clone();
        var raw = new byte[flat.Total() * flat.ElemSize()];
        Marshal.Copy(flat.Data, raw, 0, raw.Length);
        var head = Encoding.ASCII.GetBytes($"{m.Cols}x{m.Rows} type {m.Type().Value}:");
        return Convert.ToHexString(SHA256.HashData(head.Concat(raw).ToArray()))[..20];
    }

    /// <summary>초록 바탕의 흑백 효과음 그림 — 흰 테를 두른 검은 획, 흐린 가장자리와 자잘한 잡음 (PNG)</summary>
    private static byte[] BlackAndWhiteSfx()
    {
        using var m = new Mat(96, 160, MatType.CV_8UC3, Rgb(0, 255, 0));
        foreach (var (from, to) in new[] { (new Point(30, 30), new Point(130, 66)), (new Point(40, 70), new Point(120, 24)) })
            Cv2.Line(m, from, to, Scalar.All(255), 22, LineTypes.AntiAlias);
        foreach (var (from, to) in new[] { (new Point(30, 30), new Point(130, 66)), (new Point(40, 70), new Point(120, 24)) })
            Cv2.Line(m, from, to, new Scalar(17, 17, 17), 10, LineTypes.AntiAlias);
        Cv2.GaussianBlur(m, m, new Size(5, 5), 1.2);
        var rnd = new Random(26);
        int rows = m.Rows, cols = m.Cols;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                var v = m.At<Vec3b>(y, x);
                byte Jitter(byte b) => (byte)Math.Clamp(b + rnd.Next(-5, 6), 0, 255);
                m.Set(y, x, new Vec3b(Jitter(v.Item0), Jitter(v.Item1), Jitter(v.Item2)));
            }
        Cv2.ImEncode(".png", m, out var png);
        return png;
    }

    /// <summary>제목 레이어의 가장자리 풀기를 넣기 전 코드가 그 효과음 그림에서 걷어 낸 레이어의 지문</summary>
    private const string SfxLayerGolden = "74E7B8B4287628B939E6";

    [Fact]
    public async Task DrawAsync_NoMatte_BlackAndWhiteSfx_SameLayerAsBefore()
    {
        // 효과음 길(바탕 채널 없음)은 바탕만 걷음 — 기준값은 바꾸기 전 코드로 떠 둠
        using var page = Page();
        var images = new CapturingImages(BlackAndWhiteSfx());

        var drawn = await SfxImageRun.DrawAsync(images, page, BoxOf(false), "FX001", "ドン", "쾅", "horizontal", null, default);

        using var layer = Cv2.ImDecode(drawn.Png, ImreadModes.Unchanged);
        Assert.Equal(SfxLayerGolden, Digest(layer));
    }

    [Fact]
    public async Task DrawAsync_WithMatte_TitleLayerEdgesUnmixed()
    {
        // 바탕 채널을 받은 제목 길은 바탕을 걷은 뒤 섞인 가장자리도 풂 — 분홍이 많이 섞인 빛도 섞인 만큼만 비침
        using var page = Page();
        var (glow, truth) = SfxLayerKeyTests.PinkGlow();
        byte[] reply;
        using (glow) Cv2.ImEncode(".png", glow, out reply);
        var images = new CapturingImages(reply);

        var drawn = await SfxImageRun.DrawAsync(images, page, BoxOf(false), "T001", "ドン", "쾅", "horizontal", null, default, matteChannel: 1);

        using var layer = Cv2.ImDecode(drawn.Png, ImreadModes.Unchanged);
        // 레이어는 빛이 닿는 자리만 남김 — 받은 그림(80×80)에서 잘린 자리를 놓일 상자로 되짚음
        var box = BoxOf(false);
        var rect = SfxDrawPlan.PixelRect(box, page.Width, page.Height);
        var whole = SfxDrawPlan.Canvas(rect.Width, rect.Height, box, page.Width, page.Height, SfxDrawPlan.TextCanvasRatio).Render;
        int left = (int)Math.Round((drawn.Render.X - whole.X) / whole.W * 80), top = (int)Math.Round((drawn.Render.Y - whole.Y) / whole.H * 80);
        Assert.InRange(left, 1, 28);
        var edge = new Point(28, 40);   // 글자 네모 왼쪽의 짙게 섞인 빛
        Assert.InRange(layer.At<Vec4b>(edge.Y - top, edge.X - left).Item3 / 255.0, truth[edge.Y, edge.X] - 0.08, truth[edge.Y, edge.X] + 0.08);
    }
}
