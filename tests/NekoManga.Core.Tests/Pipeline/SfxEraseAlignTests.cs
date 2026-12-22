using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.PipelineTestHelpers;

namespace NekoManga.Core.Tests;

/// <summary>Codex 지우기 답의 자리 맞추기 (Carrot codexRepairFraming·Composite·TypesettingRegistration): 그대로 맞는 답·밀린 답·틀이 다른 답·못 맞추는 답</summary>
public class SfxEraseAlignTests
{
    internal const int W = 200, H = 300;

    /// <summary>지울 상자 — 쪽 (60,60,60,75), 지울 네모 (58,58,64,79), 보낼 조각 (34,34,112,127): 쪽 끝에서 떨어져 밀린 답도 쪽에서 자를 수 있음</summary>
    internal static readonly SfxBox Box = new(300, 200, 300, 250);

    // ── 도우미 ──

    /// <summary>글 없는 쪽: 8px 격자의 난수 밝기를 늘린 덩어리 무늬 + 짙은 선 셋 (자리를 맞출 둘레가 어디나 있음)</summary>
    internal static Mat Clean()
    {
        var rnd = new Random(1221);
        const int cell = 8;
        int gw = W / cell + 2, gh = H / cell + 2;
        using var coarse = new Mat(gh, gw, MatType.CV_8UC3);
        for (int y = 0; y < gh; y++)
            for (int x = 0; x < gw; x++)
            {
                int v = rnd.Next(50, 210);
                coarse.Set(y, x, new Vec3b((byte)v, (byte)(v + 8), (byte)(v - 6)));
            }
        using var big = new Mat();
        Cv2.Resize(coarse, big, new Size(gw * cell, gh * cell), 0, 0, InterpolationFlags.Linear);
        var page = new Mat(big, new Rect(cell / 2, cell / 2, W, H)).Clone();
        Cv2.Line(page, new Point(0, 40), new Point(W, 250), new Scalar(30, 30, 30), 2, LineTypes.Link8);
        Cv2.Line(page, new Point(150, 0), new Point(20, H), new Scalar(25, 25, 25), 2, LineTypes.Link8);
        Cv2.Line(page, new Point(0, 180), new Point(W, 120), new Scalar(35, 35, 35), 1, LineTypes.Link8);
        return page;
    }

    /// <summary>글 있는 쪽: 글 없는 쪽의 지울 네모 안에 짙은 획 셋</summary>
    internal static Mat Inked()
    {
        var page = Clean();
        Cv2.Line(page, new Point(70, 70), new Point(110, 70), Scalar.All(15), 6, LineTypes.Link8);
        Cv2.Line(page, new Point(90, 70), new Point(90, 125), Scalar.All(15), 6, LineTypes.Link8);
        Cv2.Line(page, new Point(72, 100), new Point(108, 118), Scalar.All(15), 6, LineTypes.Link8);
        return page;
    }

    internal static SfxCodexEraseStage.Plan PlanOf() => SfxCodexEraseStage.PlanFor(Box, W, H)!;

    internal static byte[] Png(Mat m)
    {
        Cv2.ImEncode(".png", m, out var png);
        return png;
    }

    /// <summary>글 없는 쪽에서 자른 조각 (PNG)</summary>
    internal static byte[] CleanCut(Rect r)
    {
        using var page = Clean();
        using var cut = new Mat(page, r);
        return Png(cut);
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

    /// <summary>그림 도구 대역 — 지우기 청에 정해 둔 답을 돌려주고 받은 것을 적음</summary>
    internal sealed class Fake(Func<byte[], byte[], byte[]> reply) : ISfxImageClient
    {
        public readonly List<(string Prompt, byte[] Crop, byte[] Mask)> Calls = [];

        public Task<byte[]> GenerateAsync(string prompt, IReadOnlyList<byte[]> pngs, CancellationToken ct)
        {
            Calls.Add((prompt, pngs[0], pngs[1]));
            return Task.FromResult(reply(pngs[0], pngs[1]));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static Task<ErasedPiece> Erase(ISfxImageClient client, Mat page) =>
        SfxCodexEraseStage.EraseOneAsync(client, page, null, null, Box, "ドン", [], default);

    // ── 그대로 맞는 답: 자리 맞추기를 넣기 전과 같은 조각 ──

    [Theory]
    [InlineData("noisy", "96ABC19B6C5B3317ED1E")]
    [InlineData("quantized", "2411102E8C8A027617D7")]
    [InlineData("jpeg", "EAC7338DF19057AE6922")]
    [InlineData("requested", "25FD36348B0A168101ED")]
    [InlineData("smaller", "51A1CA605855F7F8BB05")]
    [InlineData("png16", "5EABA984739CC6BA9247")]
    public async Task EraseOne_AlignedAnswerWithNoise_SamePieceAsBeforeAlignment(string kind, string golden)
    {
        // 둘레는 그대로이고 잡음·거친 단계·JPEG 손실·크기(지시문이 청한 768×864 캔버스로 크게 받아 줄임 · 작게 받아 늘림)·16비트 PNG만 다른 답
        // 기준값은 자리 맞추기를 넣기 전 코드로 떠 둠 — 16비트 불투명 답은 8비트 그대로인 답과 같은 바이트
        using var page = Inked();
        byte[] answer = kind switch
        {
            "noisy" => Noisy(),
            "quantized" => Quantized(),
            "jpeg" => Jpeg(),
            "requested" => Resized(768, 864),
            "smaller" => Resized(84, 95),
            _ => Png16(65535),
        };

        using var piece = await Erase(new Fake((_, _) => answer), page);

        Assert.Equal(PlanOf().Crop, piece.At);
        Assert.Equal(golden, Digest(piece.Bgra));
    }

    /// <summary>자리 맞추기를 넣기 전 코드가 낸 조각의 지문 (글 없는 쪽을 보낸 조각 자리에서 자른 답)</summary>
    private const string ExactGolden = "5EABA984739CC6BA9247";

    /// <summary>같은 답에 밝기·대비를 조금 바꾼 것 (v × 0.96 + 8) — 넣기 전 코드가 낸 지문</summary>
    private const string TonedGolden = "78C53042BC64FDE47D5E";

    [Fact]
    public async Task EraseOne_ExactAnswer_SamePieceAsBeforeAlignment()
    {
        using var page = Inked();
        var plan = PlanOf();
        var client = new Fake((_, _) => CleanCut(plan.Crop));

        using var piece = await Erase(client, page);

        Assert.Equal(plan.Crop, piece.At);
        Assert.Equal(ExactGolden, Digest(piece.Bgra));
        AssertGlyphGoneElseKept(piece);
    }

    /// <summary>획 한가운데는 글 없는 쪽의 색이 불투명, 지울 네모 안의 먼 자리(획에서 20px 넘게)는 투명</summary>
    private static void AssertGlyphGoneElseKept(ErasedPiece piece)
    {
        using var clean = Clean();
        var mid = piece.Bgra.At<Vec4b>(95 - piece.At.Y, 90 - piece.At.X);
        Assert.Equal((clean.At<Vec3b>(95, 90), (byte)255), (new Vec3b(mid.Item0, mid.Item1, mid.Item2), mid.Item3));
        Assert.Equal(0, piece.Bgra.At<Vec4b>(130 - piece.At.Y, 62 - piece.At.X).Item3);
    }

    [Fact]
    public async Task EraseOne_ExactAnswerWithToneCast_SamePieceAsBeforeAlignment()
    {
        using var page = Inked();
        var plan = PlanOf();
        var client = new Fake((_, _) =>
        {
            using var clean = Clean();
            using var cut = new Mat(clean, plan.Crop).Clone();
            cut.ConvertTo(cut, -1, 0.96, 8);
            return Png(cut);
        });

        using var piece = await Erase(client, page);

        Assert.Equal(plan.Crop, piece.At);
        Assert.Equal(TonedGolden, Digest(piece.Bgra));
        AssertGlyphGoneElseKept(piece);
    }

    // ── 답 짓기 ──

    /// <summary>글 없는 쪽을 (dx, dy)만큼 밀어 자른 답 — 답의 (x + dx, y + dy)가 조각의 (x, y)</summary>
    internal static byte[] Shifted(int dx, int dy)
    {
        var c = PlanOf().Crop;
        return CleanCut(new Rect(c.X - dx, c.Y - dy, c.Width, c.Height));
    }

    /// <summary>틀이 다른 답: (조각 폭 + pad) × 조각 높이의 흰 판에 글 없는 조각을 왼쪽에서 left px 띄워 놓음 (pad 60이면 가운데는 30)</summary>
    private static byte[] Letterboxed(int left, int pad = 60)
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var canvas = new Mat(c.Height, c.Width + pad, MatType.CV_8UC3, Scalar.All(255));
        using (var at = new Mat(canvas, new Rect(left, 0, c.Width, c.Height)))
        using (var cut = new Mat(page, c))
            cut.CopyTo(at);
        return Png(canvas);
    }

    /// <summary>틀이 다른 빈 답: (조각 폭 + 60) × 조각 높이의 회색 판</summary>
    internal static byte[] Blank()
    {
        var c = PlanOf().Crop;
        using var m = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(128));
        return Png(m);
    }

    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    /// <summary>글 없는 조각에 고정 씨앗의 ±3 잡음</summary>
    internal static byte[] Noisy()
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c).Clone();
        var rnd = new Random(77);
        int rows = c.Height, cols = c.Width;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                var v = cut.At<Vec3b>(y, x);
                cut.Set(y, x, new Vec3b(Clamp(v.Item0 + rnd.Next(-3, 4)), Clamp(v.Item1 + rnd.Next(-3, 4)), Clamp(v.Item2 + rnd.Next(-3, 4))));
            }
        return Png(cut);
    }

    /// <summary>글 없는 조각을 16단계로 거칠게 (가운데 값)</summary>
    internal static byte[] Quantized()
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c).Clone();
        int rows = c.Height, cols = c.Width;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                var v = cut.At<Vec3b>(y, x);
                cut.Set(y, x, new Vec3b((byte)(v.Item0 / 16 * 16 + 8), (byte)(v.Item1 / 16 * 16 + 8), (byte)(v.Item2 / 16 * 16 + 8)));
            }
        return Png(cut);
    }

    /// <summary>글 없는 조각의 JPEG(품질 80) 바이트</summary>
    internal static byte[] Jpeg()
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c);
        return cut.ImEncode(".jpg", new ImageEncodingParam(ImwriteFlags.JpegQuality, 80));
    }

    /// <summary>글 없는 조각을 w×h로 늘리거나 줄인 답 (늘릴 때 Lanczos4·줄일 때 Area)</summary>
    internal static byte[] Resized(int w, int h)
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c);
        using var m = new Mat();
        Cv2.Resize(cut, m, new Size(w, h), 0, 0, w > c.Width ? InterpolationFlags.Lanczos4 : InterpolationFlags.Area);
        return Png(m);
    }

    /// <summary>글 없는 조각을 16비트 BGRA PNG로 — 알파가 65535가 아니면 쪽 (100, 80)의 10×10만 그 알파</summary>
    internal static byte[] Png16(ushort alphaInWindow)
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c);
        using var bgra = new Mat();
        Cv2.CvtColor(cut, bgra, ColorConversionCodes.BGR2BGRA);
        using var wide = new Mat();
        bgra.ConvertTo(wide, MatType.CV_16UC4, 257);
        if (alphaInWindow != 65535)
            wide.Rectangle(new Rect(100 - c.X, 80 - c.Y, 10, 10), new Scalar(0, 0, 0, alphaInWindow), -1);
        return Png(wide);
    }

    /// <summary>글 없는 쪽에 지울 네모를 12px 넘게 둘러싼 평평한 네모를 깐 것 (번잡한 그림 위의 밋밋한 제목 자리)</summary>
    internal static Mat FlatClean()
    {
        var page = Clean();
        page.Rectangle(new Rect(46, 46, 88, 103), new Scalar(200, 208, 194), -1);
        return page;
    }

    /// <summary>평평한 네모 위에 옅은 획 셋 (밝기 ink)</summary>
    internal static Mat FlatInked(int ink)
    {
        var page = FlatClean();
        Cv2.Line(page, new Point(70, 70), new Point(110, 70), Scalar.All(ink), 6, LineTypes.Link8);
        Cv2.Line(page, new Point(90, 70), new Point(90, 125), Scalar.All(ink), 6, LineTypes.Link8);
        Cv2.Line(page, new Point(72, 100), new Point(108, 118), Scalar.All(ink), 6, LineTypes.Link8);
        return page;
    }

    /// <summary>평평한 네모를 깐 쪽을 (dx, dy)만큼 밀어 자른 답</summary>
    internal static byte[] FlatShifted(int dx, int dy)
    {
        var c = PlanOf().Crop;
        using var page = FlatClean();
        using var cut = new Mat(page, new Rect(c.X - dx, c.Y - dy, c.Width, c.Height));
        return Png(cut);
    }

    /// <summary>바꿔도 되는 자리 (조각 크기 8UC1, 지울 네모만 255)</summary>
    private static Mat WindowMask()
    {
        var plan = PlanOf();
        var allowed = new Mat(plan.Crop.Height, plan.Crop.Width, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height), Scalar.All(255), -1);
        return allowed;
    }

    /// <summary>곧은 길(자리 맞추기 없이 바꿔도 되는 자리 밖으로 톤을 맞춰 견줌)이 이 답에서 찾는 바뀐 픽셀 수와 두 소음 문턱 — 시험 입력이 그 길을 타는지 보는 전제</summary>
    private static (int Changed, double Fine, double Coarse) OldPath(Mat page, byte[] answer)
    {
        using var sent = new Mat(page, PlanOf().Crop).Clone();
        using var allowed = WindowMask();
        using var got = Cv2.ImDecode(answer, ImreadModes.Color);
        using var patch = SfxRepair.Compose(sent, got, allowed, allowed);
        return (patch.Changed, patch.Fine, patch.Coarse);
    }

    /// <summary>글 없는 조각을 BGRA로 — 쪽 (x, y)의 10×10 자리만 알파 alpha인 검정</summary>
    internal static byte[] WithHole(int x, int y, byte alpha = 0)
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c);
        using var bgra = new Mat();
        Cv2.CvtColor(cut, bgra, ColorConversionCodes.BGR2BGRA);
        bgra.Rectangle(new Rect(x - c.X, y - c.Y, 10, 10), new Scalar(0, 0, 0, alpha), -1);
        return Png(bgra);
    }

    /// <summary>획 자리 (글 있는 쪽과 없는 쪽이 다른 픽셀, 조각 크기 8UC1)</summary>
    private static Mat GlyphMask(Mat inked, Mat clean)
    {
        var c = PlanOf().Crop;
        using var diff = new Mat();
        Cv2.Absdiff(new Mat(inked, c), new Mat(clean, c), diff);
        using var gray = new Mat();
        Cv2.CvtColor(diff, gray, ColorConversionCodes.BGR2GRAY);
        var mask = new Mat();
        Cv2.Threshold(gray, mask, 0, 255, ThresholdTypes.Binary);
        return mask;
    }

    /// <summary>조각을 글 있는 쪽에 얹은 그림 (조각 크기 BGR) — 원고·결과 합성과 같은 알파 섞기</summary>
    private static Mat Composite(ErasedPiece piece, Mat page)
    {
        var result = new Mat(piece.At.Size, MatType.CV_8UC3);
        using var under = new Mat(page, piece.At);
        int rows = piece.At.Height, cols = piece.At.Width;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                var o = under.At<Vec3b>(y, x);
                var p = piece.Bgra.At<Vec4b>(y, x);
                double a = p.Item3 / 255.0;
                result.Set(y, x, new Vec3b((byte)Math.Round(o.Item0 * (1 - a) + p.Item0 * a), (byte)Math.Round(o.Item1 * (1 - a) + p.Item1 * a),
                    (byte)Math.Round(o.Item2 * (1 - a) + p.Item2 * a)));
            }
        return result;
    }

    /// <summary>얹은 그림에서 획이 글 없는 쪽 색으로 바뀌고(차 8 안), 지울 네모 안에서 획과 12px 넘게 먼 자리는 하나도 안 바뀜 (밀린 둘레가 겹쳐 비치지 않음)</summary>
    /// <param name="inked">보낸 쪽, 없으면 글 있는 쪽</param>
    /// <param name="clean">그 쪽의 글 없는 판, 없으면 글 없는 쪽</param>
    private static void AssertGlyphGoneWithoutGhost(ErasedPiece piece, Mat? inked = null, Mat? clean = null)
    {
        var plan = PlanOf();
        Assert.Equal(plan.Crop, piece.At);
        using var ownInked = inked == null ? Inked() : null;
        using var ownClean = clean == null ? Clean() : null;
        inked ??= ownInked!;
        clean ??= ownClean!;
        using var cleanCrop = new Mat(clean, plan.Crop);
        using var glyph = GlyphMask(inked, clean);
        using var shown = Composite(piece, inked);
        using var diff = new Mat();
        Cv2.Absdiff(shown, cleanCrop, diff);
        using var worst = new Mat();
        Cv2.CvtColor(diff, worst, ColorConversionCodes.BGR2GRAY);
        int stillInked = 0, ghost = 0, far = 0;
        using var near = new Mat();
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(25, 25))) Cv2.Dilate(glyph, near, kernel);
        var window = new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height);
        int rows = plan.Crop.Height, cols = plan.Crop.Width;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                if (glyph.At<byte>(y, x) != 0)
                {
                    var d = diff.At<Vec3b>(y, x);
                    if (Math.Max(d.Item0, Math.Max(d.Item1, d.Item2)) > 8) stillInked++;
                }
                else if (window.Contains(x, y) && near.At<byte>(y, x) == 0)
                {
                    far++;
                    if (piece.Bgra.At<Vec4b>(y, x).Item3 != 0) ghost++;
                }
            }
        Assert.True(far > 200, $"far={far}");
        Assert.Equal((0, 0), (stillInked, ghost));
    }

    private static async Task<SfxDrawException> Refused(byte[] answer)
    {
        using var page = Inked();
        return await Assert.ThrowsAsync<SfxDrawException>(() => Erase(new Fake((_, _) => answer), page));
    }

    // ── 곧은 길이 못 붙이는 답: 맞추기 길로 살림 ──

    [Theory]
    [InlineData(-5, 4)]
    [InlineData(8, 0)]
    public async Task EraseOne_ShiftedAnswerWithInflatedThresholds_RescuedByRegistration(int dx, int dy)
    {
        // 많이 밀린 답: 곧은 길은 몇 픽셀만 바뀐 자리로 남기고 두 소음 문턱이 부풂 — 맞추지 않은 둘레에서 어긋남 규칙이 걸려 자리를 맞춘 뒤 지움
        using var page = Inked();
        var answer = Shifted(dx, dy);
        var (changed, fine, coarse) = OldPath(page, answer);
        Assert.True(changed > 0 && fine > 72 && coarse > 42, $"changed={changed} fine={fine} coarse={coarse}");

        using var piece = await Erase(new Fake((_, _) => answer), page);

        AssertGlyphGoneWithoutGhost(piece);
    }

    [Fact]
    public async Task EraseOne_FaintTitleOnFlatBox_OldPathSeesNothing_RescuedByRegistration()
    {
        // 번잡한 그림 위 평평한 자리의 옅은 글 + 밀린 답: 둘레의 차가 소음 문턱을 부풀려 곧은 길은 바뀐 자리 0(안 지워짐) — 자리를 맞추면 지워짐
        using var page = FlatInked(120);
        using var flat = FlatClean();
        var answer = FlatShifted(6, -4);
        Assert.Equal(0, OldPath(page, answer).Changed);

        using var piece = await Erase(new Fake((_, _) => answer), page);

        AssertGlyphGoneWithoutGhost(piece, page, flat);
    }

    /// <summary>자리 맞추기를 넣기 전 코드가 낸 조각의 지문 — 조금(3,−2) 밀린 답 (그 코드로 떠 둠)</summary>
    private const string SlightShiftGolden = "2FDE3E1F2A427D626C49";

    [Fact]
    public async Task EraseOne_SlightlyShiftedAnswer_KeepsTodaysPiece_KnownLimit()
    {
        // 알려진 한계: 조금 밀린 답은 곧은 길이 바뀐 자리를 찾고 문턱도 안 부풀어 어긋남 규칙에 안 걸림 — 맞추지 않은 채 붙여 둘레가 겹쳐 비칠 수 있음
        using var page = Inked();
        var answer = Shifted(3, -2);
        var (changed, fine, _) = OldPath(page, answer);
        Assert.True(changed > 0 && fine <= 72, $"changed={changed} fine={fine}");

        using var piece = await Erase(new Fake((_, _) => answer), page);

        Assert.Equal(SlightShiftGolden, Digest(piece.Bgra));
    }

    // ── 틀이 다른 답: 맞춰서 씀 ──

    [Theory]
    [InlineData(30)]
    [InlineData(6)]
    public async Task EraseOne_LetterboxedAnswer_ErasesTheGlyphWithoutAGhost(int left)
    {
        using var page = Inked();

        using var piece = await Erase(new Fake((_, _) => Letterboxed(left)), page);

        AssertGlyphGoneWithoutGhost(piece);
    }

    // ── 못 맞추는 답: 건너뜀 ──

    [Fact]
    public async Task EraseOne_BlankAnswerOfAnotherShape_RefusedAsNoFit()
    {
        var ex = await Refused(Blank());

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
        Assert.Equal("생성된 배경을 작업 영역에 맞춰도 원본 경계가 맞지 않아 보류했다냥.", ex.Message);
    }

    [Fact]
    public async Task EraseOne_AnswerShiftedPastTheSearch_RefusedAsMisaligned()
    {
        // 곧은 길은 몇 픽셀을 붙이려 하지만 규칙이 걸려 맞추기 길로 감 — 맞춰도 둘레가 안 맞음
        using (var page = Inked())
        {
            var (changed, fine, coarse) = OldPath(page, Shifted(30, 0));
            Assert.True(changed > 0 && fine > 72 && coarse > 42, $"changed={changed} fine={fine} coarse={coarse}");
        }

        var ex = await Refused(Shifted(30, 0));

        Assert.Equal(SfxEraseSkip.Misaligned, ex.Skip);
        Assert.Equal("생성된 배경의 구도·경계가 원본과 맞지 않아 적용하지 못했다냥.", ex.Message);
    }

    [Fact]
    public async Task EraseOne_SixteenBitAnswerHalfTransparentInTheWindow_RefusedAsUncovered()
    {
        // 16비트 알파도 8비트로 줄여 봄 (32896 → 128)
        var ex = await Refused(Png16(32896));

        Assert.Equal(SfxEraseSkip.Uncovered, ex.Skip);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(254)]
    public async Task EraseOne_AnswerTransparentInTheWindow_RefusedAsUncovered(byte alpha)
    {
        var ex = await Refused(WithHole(100, 80, alpha));

        Assert.Equal(SfxEraseSkip.Uncovered, ex.Skip);
        Assert.Equal("Codex 결과가 고른 자리를 다 덮지 못했다냥.", ex.Message);
    }

    [Fact]
    public async Task EraseOne_AnswerTransparentOnlyOutsideTheWindow_StillErases()
    {
        // 지울 네모 밖만 투명하면 덮음 확인에 안 걸리고 곧은 길 그대로 붙임 (기준값은 자리 맞추기를 넣기 전 코드로 떠 둠)
        using var page = Inked();

        using var piece = await Erase(new Fake((_, _) => WithHole(38, 40)), page);

        using var alpha = new Mat();
        Cv2.ExtractChannel(piece.Bgra, alpha, 3);
        Assert.Equal(255, alpha.At<byte>(95 - piece.At.Y, 90 - piece.At.X));
        Assert.Equal("733F3B8EEC4980BD50CA", Digest(piece.Bgra));
    }

    [Fact]
    public async Task EraseOne_LetterboxedAnswerTransparentInTheWindow_RefusedAsUncovered()
    {
        // 틀이 다른 답은 맞추기 길로 가고, 거기서도 지울 네모가 투명하면 덮지 못함 (못 맞춤보다 먼저)
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, c);
        using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC4, new Scalar(255, 255, 255, 255));
        using (var at = new Mat(canvas, new Rect(30, 0, c.Width, c.Height))) Cv2.CvtColor(cut, at, ColorConversionCodes.BGR2BGRA);
        canvas.Rectangle(new Rect(30 + 100 - c.X, 80 - c.Y, 10, 10), new Scalar(0, 0, 0, 0), -1);

        var ex = await Refused(Png(canvas));

        Assert.Equal(SfxEraseSkip.Uncovered, ex.Skip);
    }

    // ── 맞춘 틀 (Carrot registerRepairFrame) ──

    /// <summary>답을 지우기 걸음과 같은 꼴(보낸 조각·허용 마스크·조각 자리의 지울 네모, 곁 상자·가림 없음)로 맞춤</summary>
    /// <param name="inked">보낸 쪽, 없으면 글 있는 쪽</param>
    private static SfxRepairFrames.Fit FitOf(byte[] answer, Mat? inked = null)
    {
        var plan = PlanOf();
        using var page = inked?.Clone() ?? Inked();
        using var sent = new Mat(page, plan.Crop).Clone();
        var erase = new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height);
        using var allowed = new Mat(plan.Crop.Height, plan.Crop.Width, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(erase, Scalar.All(255), -1);
        using var decoded = SfxRepairFrames.Decode(answer)!;
        return SfxRepairFrames.Register(sent, decoded, erase, allowed);
    }

    [Fact]
    public void Register_ExactAnswer_IdentityAccepted()
    {
        using var fit = FitOf(CleanCut(PlanOf().Crop));

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("resize", (Rect?)null, false), (fit.Framing, fit.CropBounds, fit.AspectMismatch));
        Assert.Equal(new SfxRepairAlign.Transform(0, 0, 1), fit.Registration.Transform);
        Assert.Equal(0, fit.Registration.ContextErrorAfter);
    }

    [Theory]
    [InlineData(3, -2)]
    [InlineData(-3, -3)]
    public void Register_ShiftedAnswer_AcceptedWithThatShift(int dx, int dy)
    {
        using var fit = FitOf(Shifted(dx, dy));

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal("resize", fit.Framing);
        var t = fit.Registration.Transform;
        Assert.True(Math.Abs(t.Dx - dx) <= 0.25 && Math.Abs(t.Dy - dy) <= 0.25 && Math.Abs(t.Scale - 1) <= 0.005, t.ToString());
    }

    [Fact]
    public void Register_LetterboxedAnswer_CenterCrop()
    {
        using var fit = FitOf(Letterboxed(30));

        Assert.True(fit.AspectMismatch);
        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("center-crop", (Rect?)new Rect(30, 0, 112, 127)), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public void Register_OffCenterLetterbox_MatchedCrop()
    {
        using var fit = FitOf(Letterboxed(6));

        Assert.True(fit.AspectMismatch);
        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("matched-crop", (Rect?)new Rect(6, 0, 112, 127)), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public void Register_BlankAnswerOfAnotherShape_NotAccepted()
    {
        using var fit = FitOf(Blank());

        Assert.True(fit.AspectMismatch);
        Assert.False(fit.Registration.Accepted);
        Assert.Equal(("resize", (Rect?)null), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public void Register_AnswerWithNothingErased_NotAccepted()
    {
        // 바뀐 자리가 없으면 맞출 때 뺀 자리의 경계 표본이 없어 맞음을 못 믿음 (둘레 오차는 0이어도)
        var plan = PlanOf();
        using var page = Inked();
        using var same = new Mat(page, plan.Crop).Clone();

        using var fit = FitOf(Png(same));

        Assert.False(fit.Registration.Accepted);
        Assert.Equal((0, 0.0), (fit.Registration.MaskBoundary!.Samples, fit.Registration.ContextErrorAfter));
    }

    [Fact]
    public void Register_NoContextLeft_NotAccepted()
    {
        // 맞출 때 뺀 자리가 조각을 다 덮으면 둘레 표본이 없음 — Carrot의 '문맥 부족' 까닭
        var plan = PlanOf();
        using var page = Inked();
        using var sent = new Mat(page, plan.Crop).Clone();
        using var clean = Clean();
        using var answer = new Mat(clean, plan.Crop).Clone();
        using var everything = new Mat(sent.Size(), MatType.CV_8UC1, Scalar.All(255));
        var erase = new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height);

        var r = SfxRepairAlign.Register(sent, answer, null, erase, everything);

        Assert.Equal((false, 0), (r.Accepted, r.Samples));
        Assert.Equal("정합을 검증할 주변 문맥이 부족합니다.", r.Reason);
        Assert.Equal(new SfxRepairAlign.Transform(0, 0, 1), r.Transform);
    }

    [Fact]
    public void Register_StretchedOffCenterLetterbox_MatchedCropWithThatSpan()
    {
        // 그림 도구가 늘어난 쪽으로 그림을 조금(4%) 늘려 붙인 답 — 맞춘 자리 찾기가 폭도 몇 가지로 견줌
        var c = PlanOf().Crop;
        using var clean = Clean();
        using var cut = new Mat(clean, c);
        using var stretched = new Mat();
        Cv2.Resize(cut, stretched, new Size(116, c.Height), 0, 0, InterpolationFlags.Lanczos4);
        using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(255));
        using (var at = new Mat(canvas, new Rect(6, 0, 116, c.Height))) stretched.CopyTo(at);

        using var fit = FitOf(Png(canvas));

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("matched-crop", (Rect?)new Rect(6, 0, 116, 127)), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public void Register_NewEdgeAroundTheWindow_NotAccepted()
    {
        // 지울 네모 둘레에 새 테두리를 그린 답 — 둘레 전체 오차는 작아도 경계 띠의 오차가 커서 안 받아들임
        var plan = PlanOf();
        using var clean = Clean();
        using var answer = new Mat(clean, plan.Crop).Clone();
        var w = plan.Window;
        answer.Rectangle(new Rect(w.X - plan.Crop.X - 3, w.Y - plan.Crop.Y - 3, w.Width + 6, w.Height + 6), Scalar.All(15), 2);

        using var fit = FitOf(Png(answer));

        Assert.False(fit.Registration.Accepted);
        Assert.True(fit.Registration.ContextErrorAfter <= 0.06 && fit.Registration.Boundary.Worst > 0.12,
            $"after={fit.Registration.ContextErrorAfter} worst={fit.Registration.Boundary.Worst}");
    }

    [Fact]
    public void Register_ShiftThatWouldUncoverTheWindow_NeverChosen()
    {
        // 쪽 왼쪽 끝의 상자 — 답이 왼쪽으로 3px 밀려 참 자리가 지울 네모를 답 밖으로 내보냄: 둘레 오차가 더 작아도 그 틀은 안 고름
        var plan = SfxCodexEraseStage.PlanFor(new SfxBox(0, 200, 300, 250), W, H)!;
        using var clean = Clean();
        using var sent = new Mat(clean, plan.Crop).Clone();
        using var answer = new Mat(clean, new Rect(plan.Crop.X + 3, plan.Crop.Y, plan.Crop.Width, plan.Crop.Height)).Clone();
        using var nothing = new Mat(sent.Size(), MatType.CV_8UC1, Scalar.All(0));
        var erase = new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height);
        Assert.Equal(0, erase.X);

        var r = SfxRepairAlign.Register(sent, answer, null, erase, nothing);

        Assert.True(r.Supported, r.Transform.ToString());
    }

    [Fact]
    public void Register_LetterboxWithOddSlack_CenterIsFloored()
    {
        using var fit = FitOf(Letterboxed(30, pad: 61));

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("center-crop", (Rect?)new Rect(30, 0, 112, 127)), (fit.Framing, fit.CropBounds));
    }

    /// <summary>같은 그림 둘을 나란히 둔 답 (BGRA) — 오른쪽 것을 숨기면 알파 0</summary>
    private static byte[] Twice(bool hideRight)
    {
        var c = PlanOf().Crop;
        using var clean = Clean();
        using var cut = new Mat(clean, c);
        using var bgra = new Mat();
        Cv2.CvtColor(cut, bgra, ColorConversionCodes.BGR2BGRA);
        using var twice = new Mat(c.Height, c.Width * 2, MatType.CV_8UC4);
        using (var a = new Mat(twice, new Rect(0, 0, c.Width, c.Height))) bgra.CopyTo(a);
        using (var b = new Mat(twice, new Rect(c.Width, 0, c.Width, c.Height)))
        {
            bgra.CopyTo(b);
            using var hidden = new Mat(c.Height, c.Width, MatType.CV_8UC1, Scalar.All(0));
            if (hideRight) Cv2.InsertChannel(hidden, b, 3);
        }
        return Png(twice);
    }

    [Fact]
    public void Register_ArtDrawnTwice_NoCropChosen()
    {
        // 같은 그림이 둘이면 어느 쪽을 붙일지 못 정함 — 맞춘 자리를 안 고름 (되풀이된 칸·빈 종이)
        using var fit = FitOf(Twice(hideRight: false));

        Assert.False(fit.Registration.Accepted);
        Assert.Equal(("resize", (Rect?)null), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public void Register_ArtDrawnTwiceOneHidden_TheVisibleCopyIsChosen()
    {
        // 투명한 픽셀은 가장 큰 차로 셈 — 숨은 쪽은 견줄 자리가 못 됨
        using var fit = FitOf(Twice(hideRight: true));

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("matched-crop", (Rect?)new Rect(0, 0, 112, 127)), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public void Register_LetteringCoversMostOfTheBox_StillMatched()
    {
        // 지울 글이 상자를 거의 다 덮어도 맞춘 자리는 바꿔도 되는 자리 밖의 원본 픽셀로만 찾음
        using var page = Clean();
        page.Rectangle(new Rect(62, 62, 56, 71), Scalar.All(15), -1);

        using var fit = FitOf(Letterboxed(6), page);

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal(("matched-crop", (Rect?)new Rect(6, 0, 112, 127)), (fit.Framing, fit.CropBounds));
    }

    [Fact]
    public async Task EraseOne_SurroundingsBrightenedBoxUntouched_RefusedAsMisaligned()
    {
        // 상자 둘레만 훨씬 밝게 바뀌고 지울 네모는 그대로인 답 — 바뀐 자리 0인데 맞춘 뒤에도 둘레·경계 오차가 큼 (소음 문턱은 안 부풂)
        var plan = PlanOf();
        using var page = Inked();
        using var answer = new Mat(page, plan.Crop).Clone();
        using (var brighter = answer.Clone())
        using (var outside = new Mat(answer.Size(), MatType.CV_8UC1, Scalar.All(255)))
        {
            Cv2.Add(brighter, Scalar.All(45), brighter);
            outside.Rectangle(new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height), Scalar.All(0), -1);
            brighter.CopyTo(answer, outside);
        }

        var ex = await Refused(Png(answer));

        Assert.Equal(SfxEraseSkip.Misaligned, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_BoxFillingItsCrop_LetterboxedAnswer_ToneStillMatched()
    {
        // 상자가 조각을 다 채워 바꿔도 되는 자리 밖 픽셀이 없음 — 틀이 다른 답은 맞추기 길로 가고, 톤은 안 바뀐 자리(맞출 때 뺀 자리 밖)로 잼
        var whole = new SfxBox(0, 0, 1000, 1000);
        using var page = Inked();
        using var answer = Clean();
        answer.ConvertTo(answer, -1, 1, 10);
        using var canvas = new Mat(H, W + 60, MatType.CV_8UC3, Scalar.All(255));
        using (var at = new Mat(canvas, new Rect(30, 0, W, H))) answer.CopyTo(at);
        var plan = SfxCodexEraseStage.PlanFor(whole, W, H)!;
        Assert.Equal((plan.Crop, plan.Window), (new Rect(0, 0, W, H), new Rect(0, 0, W, H)));

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => Png(canvas)), page, null, null, whole, "ドン", [], default);

        using var clean = Clean();
        int worst = 0;
        foreach (var (x, y) in new[] { (90, 95), (90, 80), (100, 70), (80, 104) })
        {
            var got = piece.Bgra.At<Vec4b>(y, x);
            var want = clean.At<Vec3b>(y, x);
            Assert.Equal(255, got.Item3);
            for (int k = 0; k < 3; k++) worst = Math.Max(worst, Math.Abs(got[k] - want[k]));
        }
        Assert.True(worst <= 6, $"worst={worst}");
    }

    // ── Carrot과 같은 수: 같은 입력을 Carrot 2a1a92ae의 registerTypesettingPatch·compositeRegisteredPatch(Node 24)로 돌린 값 ──

    /// <summary>시험 틀 하나 (조각 크기 BGR + 알파) — 지우기 걸음이 짓는 틀과 같은 꼴</summary>
    private static (Mat Image, Mat? Alpha) Frame(string name)
    {
        var c = PlanOf().Crop;
        using var clean = Clean();
        switch (name)
        {
            case "toned":
            {
                var cut = new Mat(clean, c).Clone();
                cut.ConvertTo(cut, -1, 0.96, 8);
                return (cut, null);
            }
            case "hole":
            {
                var cut = new Mat(clean, c).Clone();
                var hole = new Rect(100 - c.X, 80 - c.Y, 10, 10);
                cut.Rectangle(hole, Scalar.All(0), -1);
                var alpha = new Mat(cut.Size(), MatType.CV_8UC1, Scalar.All(255));
                alpha.Rectangle(hole, Scalar.All(0), -1);
                return (cut, alpha);
            }
            case "box6_center":
            case "box30_resize":
            {
                int left = name == "box6_center" ? 6 : 30;
                using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(255));
                using (var at = new Mat(canvas, new Rect(left, 0, c.Width, c.Height)))
                using (var cut = new Mat(clean, c))
                    cut.CopyTo(at);
                var frame = new Mat();
                if (name == "box6_center")
                    using (var part = new Mat(canvas, new Rect(30, 0, c.Width, c.Height))) part.CopyTo(frame);
                else Cv2.Resize(canvas, frame, c.Size, 0, 0, InterpolationFlags.Area);
                return (frame, null);
            }
            default:
            {
                var parts = name.Split('_');
                var a = SfxRepairFrames.Decode(Shifted(int.Parse(parts[1]), int.Parse(parts[2])))!;
                return (a.Bgr, a.Alpha);
            }
        }
    }

    [Theory]
    [InlineData("shift_0_0", true, 0d, 0d, 1d, -1, 2528, 0d, 0d, 0d, 263, 0d, 0d, true, "A73374B98DD141CC32EC")]
    [InlineData("shift_3_-2", true, 3d, -2d, 1d, -1, 2166, 0.11541696536065148, 0d, 0d, 366, 0d, 0d, true, "BF38667D55865F83D1CA")]
    [InlineData("shift_-5_4", false, -5d, 4d, 1d, -1, 2316, 0.15575552932133319, 0.011124109359629273, 0d, 395, 0.036255551945666896, 0.2564350936954293, true, "F793B4B306F3D1140F87")]
    [InlineData("shift_30_0", false, 9.125, -7.25, 1.0525, 1, 2540, 0.1754557207506764, 0.16971977259904814, 0.232907649597164, 364, 0.21706503800793944, 0.38129073496732857, true, "6A50A135A681475E54B8")]
    [InlineData("shift_2_3", true, 2d, 3.25, 0.9924999999999999, 11, 2315, 0.112242405598806, 0.013079935923574546, 0.008122554940169993, 331, 0.004589519245274649, 0.015939997800501364, true, "5C88E6EDBC2DB23B45AC")]
    [InlineData("toned", true, 0d, 0d, 0.99875, -1, 2523, 0.012054714436981364, 0.013738119842230567, 0.014973252819533408, 265, 0.012867985162156577, 0.024849163132917605, true, "B11A1892842726A7FC48")]
    [InlineData("box6_center", false, -11.875, 11.875, 0.9774999999999999, -1, 3348, 0.254767959735348, 0.19400423824192867, 0.20112974494570865, 0, 1d, 0d, true, "49FBD22BADE8BB60ACBF")]
    [InlineData("box30_resize", false, -11.5, 0.5, 0.9675, -1, 3348, 0.2682098426162495, 0.23395271398297424, 0.5442628151241223, 0, 1d, 0d, true, "A541B34294F9BC4D7812")]
    [InlineData("hole", false, 0d, 0d, 1d, -1, 2465, 0d, 0d, 0d, 263, 0d, 0d, false, "96EC8F14F8778E616048")]
    public void Register_SameNumbersAsCarrot(string name, bool accepted, double dx, double dy, double scale, int seamsMoved, int samples, double before, double after,
        double worst, int maskSamples, double maskMean, double maskWorst, bool opaque, string composite)
    {
        // seamsMoved: 둘레 어긋남이 없으면 -1, 있으면 움직인 마디 수
        var plan = PlanOf();
        using var page = Inked();
        using var sent = new Mat(page, plan.Crop).Clone();
        var erase = new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height);
        using var allowed = new Mat(plan.Crop.Height, plan.Crop.Width, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(erase, Scalar.All(255), -1);
        var (image, alpha) = Frame(name);
        using (image)
        using (alpha)
        using (var seed = SfxRepair.Seed(sent, image, allowed))
        using (var mask = SfxRepairFrames.DilateDisk(seed, 3))
        {
            var r = SfxRepairAlign.Register(sent, image, alpha, erase, mask);
            var t = r.Transform;
            int moved = t.Seams == null ? -1 : t.Seams.Offsets.Count(o => o is { } v && (v.Dx != 0 || v.Dy != 0));
            Assert.Equal((accepted, dx, dy, scale, seamsMoved, samples), (r.Accepted, t.Dx, t.Dy, t.Scale, moved, r.Samples));
            Assert.Equal((before, after, worst), (r.ContextErrorBefore, r.ContextErrorAfter, r.Boundary.Worst));
            Assert.Equal((maskSamples, maskMean, maskWorst), (r.MaskBoundary!.Samples, r.MaskBoundary.Mean, r.MaskBoundary.Worst));
            Assert.Equal((true, opaque), (r.Supported, r.Opaque));
            using var aligned = SfxRepairAlign.Composite(image, t);
            Assert.Equal(composite, Convert.ToHexString(SHA256.HashData(SfxRepairAlign.Bytes(aligned)))[..20]);
        }
    }

    // ── 쪽 단위: 새 건너뜀의 경고 ──

    /// <summary>쪽 하나: 원고 = 식자 전 원고 = 결과물(글 있는 쪽), 식자 정보(대사 하나), 효과음 기록(블록 하나)</summary>
    private static SfxPageRef PageWithBlock(TempDir t)
    {
        var src = t.At("vol", "00.png");
        Directory.CreateDirectory(t.At("vol"));
        using (var m = Inked()) Assert.True(ImgIo.Write(src, m));
        var outPath = t.At("out", "00.png");
        Directory.CreateDirectory(t.At("out", ".neko"));
        File.Copy(src, LetterSidecar.BasePathFor(outPath));
        File.Copy(src, outPath);
        new LetterSidecar(src, W, H, LetterSidecar.BasePathFor(outPath),
            [new TextBlockInfo(150, 250, 190, 290, "あ", "대사", 12, false, "#000000")], MaskSidecar.LengthOf(src), Target: "ko").Save(outPath);
        SfxSidecar.Write(outPath, SfxSidecar.For(src) with { Blocks = [new SfxBlock("sfx-FX001", "FX001", Box, "ドン", "쾅")] });
        return new SfxPageRef(outPath, src, 0);
    }

    [Theory]
    [InlineData("blank", "00.png: 효과음 sfx-FX001은 생성된 배경을 작업 영역에 맞춰도 원본 경계가 맞지 않아 보류했다냥 — 원문은 그대로다냥.")]
    [InlineData("far", "00.png: 효과음 sfx-FX001은 생성된 배경의 구도·경계가 원본과 맞지 않아 못 지웠다냥 — 원문은 그대로다냥.")]
    [InlineData("hole", "00.png: 효과음 sfx-FX001은 Codex 결과가 고른 자리를 다 덮지 못해 못 지웠다냥 — 원문은 그대로다냥.")]
    public async Task ErasePage_NewRefusals_WarnAndWriteNothing(string answer, string warning)
    {
        using var t = new TempDir();
        var a = PageWithBlock(t);
        var before = FilesUnder(t.Root).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(t.Root, f)))));
        byte[] reply = answer switch { "blank" => Blank(), "far" => Shifted(30, 0), _ => WithHole(100, 80) };
        var warnings = new List<string>();

        var done = await SfxCodexEraseStage.ErasePageAsync(new Fake((_, _) => reply), a.OutPath, a.Source, SfxSidecar.Load(a.OutPath, a.Source)!.Blocks, warnings, default);

        Assert.Equal((false, false), done);
        Assert.Equal([warning], warnings);
        Assert.Equal(before, FilesUnder(t.Root).ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(t.Root, f))))));
    }
}
