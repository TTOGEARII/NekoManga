using NekoManga.Core.Codex;
using OpenCvSharp;

namespace NekoManga.Core.Tests.Codex;

/// <summary>받은 효과음 그림의 단색 바탕 걷기 — Carrot removeLetteringMatte·assertTransparentLettering과 같은 규칙</summary>
public class SfxLayerKeyTests
{
    private static readonly Scalar Green = new(0, 255, 0);

    /// <summary>초록 바탕에 검은 네모 하나 (BGR)</summary>
    private static Mat GreenWithInk()
    {
        var m = new Mat(40, 60, MatType.CV_8UC3, Green);
        Cv2.Rectangle(m, new Rect(20, 10, 20, 20), new Scalar(17, 17, 17), -1);
        return m;
    }

    [Fact]
    public void Key_RemovesTheMatteAndKeepsTheInk()
    {
        using var src = GreenWithInk();
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(MatType.CV_8UC4, keyed.Type());
        Assert.Equal(new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(0, 0));
        Assert.Equal(new Vec4b(17, 17, 17, 255), keyed.At<Vec4b>(20, 30));
    }

    [Fact]
    public void Key_BlendedEdge_BecomesHalfTransparentInkColour()
    {
        using var src = GreenWithInk();
        src.Set(5, 5, new Vec3b(8, 136, 8));   // 검정(17)과 초록이 반씩 섞인 가장자리
        using var keyed = SfxLayerKey.Key(src, 1);

        var px = keyed.At<Vec4b>(5, 5);
        Assert.InRange(px.Item3, 120, 135);
        Assert.InRange(px.Item1, 0, 40);   // 초록 기운이 빠짐
    }

    [Fact]
    public void Key_NearlyMattePixels_AreFullyCleared()
    {
        using var src = GreenWithInk();
        src.Set(5, 5, new Vec3b(20, 255, 20));   // 남는 알파가 0.12에 못 미침
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(5, 5));
    }

    [Fact]
    public void Key_UsesTheStrongestCornerAsTheMatte()
    {
        using var src = GreenWithInk();
        src.Set(0, 0, new Vec3b(17, 17, 17));   // 귀퉁이 하나를 글자가 덮음
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(255, keyed.At<Vec4b>(0, 0).Item3);
        Assert.Equal(0, keyed.At<Vec4b>(39, 59).Item3);
    }

    [Fact]
    public void Key_NoMatteBackground_Throws()
    {
        using var white = new Mat(40, 60, MatType.CV_8UC3, Scalar.All(255));
        Cv2.Rectangle(white, new Rect(20, 10, 20, 20), new Scalar(17, 17, 17), -1);

        Assert.Throws<SfxDrawException>(() => SfxLayerKey.Key(white, 1));
    }

    [Fact]
    public void Key_OnlyMatte_Throws()
    {
        using var empty = new Mat(40, 60, MatType.CV_8UC3, Green);

        Assert.Throws<SfxDrawException>(() => SfxLayerKey.Key(empty, 1));
    }

    [Fact]
    public void Key_AlreadyTransparent_IsKeptAsIs()
    {
        using var src = new Mat(40, 60, MatType.CV_8UC4, new Scalar(0, 0, 0, 0));
        Cv2.Rectangle(src, new Rect(20, 10, 20, 20), new Scalar(17, 17, 17, 255), -1);
        using var keyed = SfxLayerKey.Key(src, 1);

        Assert.Equal(new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(0, 0));
        Assert.Equal(new Vec4b(17, 17, 17, 255), keyed.At<Vec4b>(20, 30));
    }

    [Fact]
    public void Key_OtherMatteChannel_Works()
    {
        using var src = new Mat(40, 60, MatType.CV_8UC3, new Scalar(255, 0, 0));   // 파란 바탕 (BGR)
        Cv2.Rectangle(src, new Rect(20, 10, 20, 20), new Scalar(0, 255, 0), -1);   // 초록 글자
        using var keyed = SfxLayerKey.Key(src, 2);

        Assert.Equal(0, keyed.At<Vec4b>(0, 0).Item3);
        Assert.Equal(new Vec4b(0, 255, 0, 255), keyed.At<Vec4b>(20, 30));
    }

    [Fact]
    public void Encode_RoundTripsThroughPng()
    {
        using var src = GreenWithInk();
        using var keyed = SfxLayerKey.Key(src, 1);
        var png = SfxLayerKey.Encode(keyed);
        using var back = Cv2.ImDecode(png, ImreadModes.Unchanged);

        Assert.Equal(MatType.CV_8UC4, back.Type());
        Assert.Equal(new Vec4b(17, 17, 17, 255), back.At<Vec4b>(20, 30));
        Assert.Throws<SfxDrawException>(() => SfxLayerKey.Encode(keyed, maxBytes: 10));
    }

    // ── 제목 레이어: 바탕 채널이 낮은 글자색(분홍 등)이 바탕과 섞인 가장자리 ──

    /// <summary>분홍 (BGR)</summary>
    internal static readonly Vec3b Pink = new(128, 0, 255);

    private static readonly Vec3b Matte = new(0, 255, 0);

    /// <summary>Carrot 걷기가 투명으로 두는 옅은 섞임의 끝</summary>
    private const double Faint = 0.12;

    /// <summary>초록 바탕에 색을 t만큼 섞은 픽셀 (채널마다 반올림)</summary>
    private static Vec3b Mix(Vec3b color, double t)
    {
        byte Channel(byte to, byte from) => (byte)Math.Round(from + t * (to - from));
        return new Vec3b(Channel(color.Item0, Matte.Item0), Channel(color.Item1, Matte.Item1), Channel(color.Item2, Matte.Item2));
    }

    /// <summary>분홍 글자(가운데 네모)에서 초록 바탕으로 옅어지는 분홍 빛 — 네모에서 한 칸씩 멀어질수록 분홍이 고르게 옅어지다 바탕이 됨</summary>
    /// <returns>그림 (BGR)과 픽셀마다 섞인 분홍의 참 비율</returns>
    internal static (Mat Image, double[,] Truth) PinkGlow()
    {
        const int size = 80, ring = 9;
        var glyph = new Rect(30, 30, 20, 20);
        var image = new Mat(size, size, MatType.CV_8UC3);
        var truth = new double[size, size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int d = Math.Max(Math.Max(glyph.X - x, x - glyph.Right + 1), Math.Max(glyph.Y - y, y - glyph.Bottom + 1));
                double t = d <= 0 ? 1 : d <= ring ? 1 - 0.1 * d : 0;
                truth[y, x] = t;
                image.Set(y, x, Mix(Pink, t));
            }
        return (image, truth);
    }

    /// <summary>색 p가 초록과 분홍을 잇는 선 위 어디쯤인지(0 = 초록, 1 = 분홍)와 그 선에서 떨어진 거리</summary>
    private static (double T, double Residual) OnPinkLine(Vec3b p)
    {
        double[] d = [Pink.Item0 - Matte.Item0, Pink.Item1 - Matte.Item1, Pink.Item2 - Matte.Item2];
        double[] q = [p.Item0 - Matte.Item0, p.Item1 - Matte.Item1, p.Item2 - Matte.Item2];
        double t = (q[0] * d[0] + q[1] * d[1] + q[2] * d[2]) / (d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        return (t, Math.Sqrt(Enumerable.Range(0, 3).Sum(k => (q[k] - t * d[k]) * (q[k] - t * d[k]))));
    }

    /// <summary>두 색의 거리 (BGR)</summary>
    private static double Distance(Vec4b a, Vec3b b) =>
        Math.Sqrt(Math.Pow(a.Item0 - b.Item0, 2) + Math.Pow(a.Item1 - b.Item1, 2) + Math.Pow(a.Item2 - b.Item2, 2));

    [Fact]
    public void Key_TitleEdges_PinkGlowIntoGreen_UnmixedToPinkAtTheTrueAlpha()
    {
        // 분홍이 반 넘게 섞인 빛은 초록 기운이 안 남아 Carrot 걷기로는 불투명한 국방색 테로 남음 — 제목 레이어는 섞인 비율을 알파로(아주 옅은 섞임은 투명), 글자색을 분홍으로 되돌림
        var (src, truth) = PinkGlow();
        using (src)
        using (var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true))
        {
            int opaqueMixes = 0, offColour = 0, rows = src.Rows, cols = src.Cols;
            double worstAlpha = 0;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    var p = keyed.At<Vec4b>(y, x);
                    var (t, residual) = OnPinkLine(src.At<Vec3b>(y, x));
                    if (residual <= 18 && t > 0.15 && t < 0.85 && p.Item3 == 255) opaqueMixes++;
                    worstAlpha = Math.Max(worstAlpha, Math.Abs(p.Item3 / 255.0 - (truth[y, x] < Faint ? 0 : truth[y, x])));
                    if (p.Item3 > 0 && Distance(p, Pink) > 18) offColour++;
                }
            Assert.Equal((0, 0), (opaqueMixes, offColour));
            Assert.True(worstAlpha <= 0.08, $"worst alpha error {worstAlpha:F3}");
        }
    }

    [Theory]
    [InlineData(255, 255, 255)]   // 흰 글자
    [InlineData(0, 255, 255)]     // 노란 글자 (BGR)
    public void Key_TitleEdges_WhiteOrYellowFill_KeptAsIs(int b, int g, int r)
    {
        using var src = new Mat(40, 60, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 10, 20, 20), new Scalar(b, g, r), -1);

        using var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true);

        int rows = src.Rows, cols = src.Cols;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                bool fill = x >= 20 && x < 40 && y >= 10 && y < 30;
                Assert.Equal(fill ? new Vec4b((byte)b, (byte)g, (byte)r, 255) : new Vec4b(0, 0, 0, 0), keyed.At<Vec4b>(y, x));
            }
    }

    /// <summary>분홍 없는 로고 — 흰·노랑·하늘색 글자는 가장자리가 초록 바탕과 고르게 섞여 아주 옅은 끝까지 가고, 검은 획은 가장자리가 또렷함</summary>
    private static Mat PlainLogo()
    {
        const int ring = 5;
        var m = new Mat(60, 132, MatType.CV_8UC3, Green);
        void Glyph(Rect r, Vec3b color)
        {
            for (int y = r.Y - ring; y < r.Bottom + ring; y++)
                for (int x = r.X - ring; x < r.Right + ring; x++)
                {
                    int d = Math.Max(Math.Max(r.X - x, x - r.Right + 1), Math.Max(r.Y - y, y - r.Bottom + 1));
                    m.Set(y, x, Mix(color, d <= 0 ? 1 : 1 - d / (ring + 1.0)));
                }
        }
        Glyph(new Rect(8, 12, 20, 36), new Vec3b(255, 255, 255));
        Glyph(new Rect(44, 12, 20, 36), new Vec3b(0, 255, 255));
        Glyph(new Rect(80, 12, 20, 36), new Vec3b(255, 255, 0));
        Cv2.Rectangle(m, new Rect(114, 8, 12, 44), new Scalar(17, 17, 17), -1);
        return m;
    }

    [Fact]
    public void Key_TitleEdges_LogoWithoutPink_SameBytesAsCarrot()
    {
        // 바탕 채널이 높은 글자색의 섞인 가장자리는 Carrot 걷기가 이미 맞게 풂 — 제목 레이어도 바이트가 같음
        using var src = PlainLogo();

        using var carrot = SfxLayerKey.Key(src, 1);
        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        Assert.Equal(0.0, Cv2.Norm(carrot, title, NormTypes.INF));
    }

    [Fact]
    public void Key_TitleEdges_AlreadyTransparent_IsKeptAsIs()
    {
        // 바탕색이 없어 그대로 쓰는 그림은 풀지 않음 — 어두운 분홍(그림자)이 분홍에 섞인 것으로 읽히지 않음
        using var src = new Mat(40, 60, MatType.CV_8UC4, new Scalar(0, 0, 0, 0));
        Cv2.Rectangle(src, new Rect(8, 10, 20, 20), new Scalar(128, 0, 255, 255), -1);
        Cv2.Rectangle(src, new Rect(32, 10, 20, 20), new Scalar(64, 0, 128, 255), -1);

        using var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true);

        Assert.Equal(new Vec4b(128, 0, 255, 255), keyed.At<Vec4b>(20, 18));
        Assert.Equal(new Vec4b(64, 0, 128, 255), keyed.At<Vec4b>(20, 42));
    }

    /// <summary>그림에 채널마다 ±amount 안의 잡음을 얹음 (바탕도 완전한 단색이 아니게 — 그림 도구가 돌려주는 꼴)</summary>
    private static void AddNoise(Mat image, int seed, int amount)
    {
        var rnd = new Random(seed);
        int rows = image.Rows, cols = image.Cols;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                var v = image.At<Vec3b>(y, x);
                byte Jitter(byte b) => (byte)Math.Clamp(b + rnd.Next(-amount, amount + 1), 0, 255);
                image.Set(y, x, new Vec3b(Jitter(v.Item0), Jitter(v.Item1), Jitter(v.Item2)));
            }
    }

    /// <summary>참 비율이 같은 픽셀끼리 알파·색의 평균을 냄 — 섞인 픽셀(0과 1 사이)만</summary>
    private static Dictionary<double, (double Alpha, Vec3d Colour, int Opaque)> RingMeans(Mat keyed, double[,] truth)
    {
        var sums = new Dictionary<double, (double A, double B, double G, double R, int Seen, int Visible, int Opaque)>();
        int rows = keyed.Rows, cols = keyed.Cols;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                double t = truth[y, x];
                if (t <= 0 || t >= 1) continue;
                var p = keyed.At<Vec4b>(y, x);
                var s = sums.GetValueOrDefault(t);
                s.A += p.Item3 / 255.0;
                s.Seen++;
                if (p.Item3 == 255) s.Opaque++;
                if (p.Item3 > 0) (s.B, s.G, s.R, s.Visible) = (s.B + p.Item0, s.G + p.Item1, s.R + p.Item2, s.Visible + 1);
                sums[t] = s;
            }
        return sums.ToDictionary(kv => kv.Key, kv => (kv.Value.A / kv.Value.Seen,
            kv.Value.Visible == 0 ? new Vec3d() : new Vec3d(kv.Value.B / kv.Value.Visible, kv.Value.G / kv.Value.Visible, kv.Value.R / kv.Value.Visible), kv.Value.Opaque));
    }

    [Fact]
    public void Key_TitleEdges_NoisyPinkGlow_StillUnmixed()
    {
        // 잡음 낀 빛(그림 도구가 돌려주는 꼴)도 섞인 비율로 풂 — 띠마다 반쯤 섞인 픽셀이 불투명하게 안 남고 알파의 평균은 섞인 비율, 색의 평균은 분홍
        var (src, truth) = PinkGlow();
        using (src)
        {
            AddNoise(src, 26, 9);
            using var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true);
            foreach (var (t, ring) in RingMeans(keyed, truth))
            {
                if (t > 0.15 && t < 0.85) Assert.True(ring.Opaque == 0, $"t={t}: {ring.Opaque} opaque");
                Assert.True(Math.Abs(ring.Alpha - (t < Faint ? 0 : t)) <= 0.08, $"t={t}: alpha {ring.Alpha:F3}");
                if (t >= Faint) Assert.True(Math.Sqrt(Math.Pow(ring.Colour.Item0 - Pink.Item0, 2) + Math.Pow(ring.Colour.Item1 - Pink.Item1, 2) + Math.Pow(ring.Colour.Item2 - Pink.Item2, 2)) <= 18, $"t={t}: colour {ring.Colour}");
            }
        }
    }

    /// <summary>빨강 (BGR)</summary>
    private static readonly Vec3b Red = new(30, 30, 220);

    [Fact]
    public void Key_TitleEdges_TwoColourGlows_EachUnmixedToItsOwnColour()
    {
        // 분홍 글자와 빨강 글자의 빛이 따로 — 팔레트가 두 색을 다 품어 빛마다 제 글자색으로 풂
        using var src = new Mat(80, 160, MatType.CV_8UC3, Green);
        var truth = new double[80, 160];
        var colourOf = new Vec3b[80, 160];
        foreach (var (glyph, colour) in new[] { (new Rect(30, 30, 20, 20), Pink), (new Rect(110, 30, 16, 16), Red) })
            for (int y = glyph.Y - 8; y < glyph.Bottom + 8; y++)
                for (int x = glyph.X - 8; x < glyph.Right + 8; x++)
                {
                    int d = Math.Max(Math.Max(glyph.X - x, x - glyph.Right + 1), Math.Max(glyph.Y - y, y - glyph.Bottom + 1));
                    double t = d <= 0 ? 1 : 1 - 0.1 * d;
                    src.Set(y, x, Mix(colour, t));
                    (truth[y, x], colourOf[y, x]) = (t, colour);
                }

        using var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true);

        foreach (var colour in new[] { Pink, Red })
        {
            var only = new double[80, 160];
            for (int y = 0; y < 80; y++)
                for (int x = 0; x < 160; x++)
                    if (colourOf[y, x] == colour) only[y, x] = truth[y, x];
            foreach (var (t, ring) in RingMeans(keyed, only))
            {
                Assert.True(Math.Abs(ring.Alpha - t) <= 0.08, $"{colour} t={t}: alpha {ring.Alpha:F3}");
                // 아주 옅은 끝은 바탕 곁에서 비슷한 색의 선이 겹쳐 더 진한 색으로 읽힐 수 있어 색은 겹치지 않는 띠만 봄
                if (t >= 0.3) Assert.True(Math.Sqrt(Math.Pow(ring.Colour.Item0 - colour.Item0, 2) + Math.Pow(ring.Colour.Item1 - colour.Item1, 2) + Math.Pow(ring.Colour.Item2 - colour.Item2, 2)) <= 18, $"{colour} t={t}: colour {ring.Colour}");
            }
        }
    }

    [Fact]
    public void Key_TitleEdges_NoisyLogo_NeverMoreOpaqueThanCarrot()
    {
        // 푸는 것은 Carrot 걷기보다 옅은 섞임만 — 잡음 낀 흰·노랑·하늘색 로고에서도 어느 픽셀도 더 불투명해지지 않음
        using var src = PlainLogo();
        AddNoise(src, 27, 6);

        using var carrot = SfxLayerKey.Key(src, 1);
        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        int rows = src.Rows, cols = src.Cols, raised = 0;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
                if (title.At<Vec4b>(y, x).Item3 > carrot.At<Vec4b>(y, x).Item3) raised++;
        Assert.Equal(0, raised);
    }


    /// <summary>초록 바탕의 네모 글자 (20,20)~(59,59) — 바깥 3px은 초록과 고르게 섞이고, 안쪽 (32,32)~(47,47)은 칠한 네모 (둘레 1px은 글자색과 칠의 반반)</summary>
    private static Mat FilledGlyph(Vec3b glyph, Vec3b fill)
    {
        var m = new Mat(80, 80, MatType.CV_8UC3, Green);
        var body = new Rect(20, 20, 40, 40);
        for (int y = 0; y < 80; y++)
            for (int x = 0; x < 80; x++)
            {
                int d = Math.Max(Math.Max(body.X - x, x - body.Right + 1), Math.Max(body.Y - y, y - body.Bottom + 1));
                if (d <= 3) m.Set(y, x, d <= 0 ? glyph : Mix(glyph, 1 - 0.25 * d));
            }
        var half = new Vec3b((byte)Math.Round((glyph.Item0 + fill.Item0) / 2.0), (byte)Math.Round((glyph.Item1 + fill.Item1) / 2.0), (byte)Math.Round((glyph.Item2 + fill.Item2) / 2.0));
        for (int y = 31; y <= 48; y++)
            for (int x = 31; x <= 48; x++)
                m.Set(y, x, x == 31 || x == 48 || y == 31 || y == 48 ? half : fill);
        return m;
    }

    // 바탕과 섞인 가장자리만 풀고 거기서 이어지지 않는 안쪽 칠은 Carrot 걷기 그대로 — 초록과 반 섞인 자홍과 회색 칠은 같은 색이라도 자리로 가름
    [Theory]
    [InlineData(255, 0, 255, 128, 128, 128)]   // 자홍 글자 + 회색 칠
    [InlineData(0, 0, 255, 0, 80, 175)]        // 빨강 글자 + 갈색 칠 (BGR)
    public void Key_TitleEdges_InnerFillOnTheMatteLine_KeptAsCarrot(int gb, int gg, int gr, int fb, int fg, int fr)
    {
        var glyph = new Vec3b((byte)gb, (byte)gg, (byte)gr);
        using var src = FilledGlyph(glyph, new Vec3b((byte)fb, (byte)fg, (byte)fr));

        using var carrot = SfxLayerKey.Key(src, 1);
        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        // 칠과 그 둘레는 Carrot 그대로
        for (int y = 31; y <= 48; y++)
            for (int x = 31; x <= 48; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        // 바탕과 섞인 가장자리는 섞인 비율의 알파·글자색으로 풂
        foreach (var (d, t) in new[] { (1, 0.75), (2, 0.5), (3, 0.25) })
        {
            var p = title.At<Vec4b>(40, 20 - d);
            Assert.True(Math.Abs(p.Item3 / 255.0 - t) <= 0.02, $"d={d}: alpha {p.Item3}");
            Assert.True(Distance(p, glyph) <= 18, $"d={d}: colour {p}");
        }
    }


    // 가는 테의 가운데가 글자색까지 못 가도(섞임 0.9) 테 안의 칠(섞임 0.5)로는 띠가 안 번짐 — 섞임이 줄어드는 쪽이라
    [Fact]
    public void Key_TitleEdges_FillInsideAThinOutline_KeptAsCarrot()
    {
        var magenta = new Vec3b(255, 0, 255);
        using var src = new Mat(80, 140, MatType.CV_8UC3, Green);
        // 글자색 그대로인 굵은 획 (팔레트에 글자색이 들게)
        Cv2.Rectangle(src, new Rect(10, 20, 30, 40), new Scalar(255, 0, 255), -1);
        // 가는 테: 바깥 2px은 초록과 섞이고 테 한 줄은 섞임 0.9, 그 안은 회색 칠
        for (int y = 18; y < 62; y++)
            for (int x = 68; x < 112; x++)
            {
                int d = Math.Max(Math.Max(70 - x, x - 109), Math.Max(20 - y, y - 59));
                src.Set(y, x, d == 2 ? Mix(magenta, 0.3) : d == 1 ? Mix(magenta, 0.6) : d == 0 ? Mix(magenta, 0.9) : new Vec3b(128, 128, 128));
            }

        using var carrot = SfxLayerKey.Key(src, 1);
        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        for (int y = 21; y < 59; y++)
            for (int x = 71; x < 109; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        var rim = title.At<Vec4b>(40, 70);
        Assert.True(Math.Abs(rim.Item3 / 255.0 - 0.9) <= 0.02, $"rim alpha {rim.Item3}");
        Assert.True(Distance(rim, magenta) <= 18, $"rim colour {rim}");
    }

    // 두 획 사이 좁은 틈에 고르게 낀 빛(섞임이 같음)은 틈 끝의 바탕에서 이어져 끝까지 풂
    [Fact]
    public void Key_TitleEdges_EvenMixAlongANarrowGap_AllUnmixed()
    {
        var magenta = new Vec3b(255, 0, 255);
        using var src = new Mat(60, 100, MatType.CV_8UC3, Green);
        // 위아래 획과 오른쪽 끝을 잇는 획 — 틈은 왼쪽 끝에서만 바탕에 닿음
        Cv2.Rectangle(src, new Rect(10, 20, 80, 10), new Scalar(255, 0, 255), -1);
        Cv2.Rectangle(src, new Rect(10, 32, 80, 10), new Scalar(255, 0, 255), -1);
        Cv2.Rectangle(src, new Rect(90, 20, 6, 22), new Scalar(255, 0, 255), -1);
        var half = Mix(magenta, 0.5);
        for (int y = 30; y < 32; y++)
            for (int x = 10; x < 90; x++)
                src.Set(y, x, half);

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        for (int y = 30; y < 32; y++)
            for (int x = 10; x < 90; x++)
            {
                var p = title.At<Vec4b>(y, x);
                Assert.True(Math.Abs(p.Item3 / 255.0 - 0.5) <= 0.02 && Distance(p, magenta) <= 18, $"({x},{y}): {p}");
            }
    }

    // 다른 팔레트 색의 섞임으로만 풀리는 칠은 빛 띠에 닿아도 띠로 안 번짐 — 분홍 빛에 붙은 갈색 칠(초록과 빨강을 잇는 선 위)은 Carrot 걷기 그대로
    [Fact]
    public void Key_TitleEdges_FillTouchingAnotherColoursGlow_KeptAsCarrot()
    {
        var (glow, truth) = PinkGlow();   // 분홍 글자 (30,30)~(49,49) + 9칸 빛
        using var src = new Mat(80, 120, MatType.CV_8UC3, Green);
        using (glow) glow.CopyTo(new Mat(src, new Rect(0, 0, 80, 80)));
        // 팔레트에 빨강이 들게 빛 없는 빨강 글자
        Cv2.Rectangle(src, new Rect(92, 30, 20, 20), new Scalar(0, 0, 255), -1);
        // 글자 오른쪽 빛(글자에서 2~6칸, 섞임 0.8~0.4) 안의 갈색 칠 — 바깥쪽 빛(섞임 0.3)에 닿고 바탕에는 안 닿음
        var fill = new Rect(51, 35, 5, 10);
        Cv2.Rectangle(src, fill, new Scalar(0, 80, 175), -1);

        using var carrot = SfxLayerKey.Key(src, 1);
        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        // 갈색 칠과 빨강 글자는 Carrot 그대로
        for (int y = fill.Y; y < fill.Bottom; y++)
            for (int x = fill.X; x < fill.Right; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        for (int y = 30; y < 50; y++)
            for (int x = 92; x < 112; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        // 칠에 닿은 바깥쪽 빛과 칠에서 먼 빛은 섞인 비율의 알파·분홍으로 풂
        foreach (var (x, y) in new[] { (56, 40), (57, 40), (24, 40), (22, 40), (40, 24) })
        {
            var p = title.At<Vec4b>(y, x);
            Assert.True(Math.Abs(p.Item3 / 255.0 - truth[y, x]) <= 0.02 && Distance(p, Pink) <= 18, $"({x},{y}) t={truth[y, x]}: {p}");
        }
    }

    // 잡음이 한 글자색을 가까운 두 묶음으로 가르면(바탕에서 본 방향이 거의 같음) 짙은 섞임에서 서로의 선에서 18 넘게 떨어져도 한 띠로 이어 풂 — 좁은 틈에 두 색조가 번갈아 낀 빛 (바깥 끝 0.5 → 막힌 끝 0.95)
    [Fact]
    public void Key_TitleEdges_GlowSplitAcrossTwoCloseShades_StillOneBand()
    {
        var a = new Vec3b(128, 0, 255);
        var b = new Vec3b(104, 0, 255);   // 바탕에서 본 방향이 a와 거의 같은 색조
        using var src = new Mat(60, 60, MatType.CV_8UC3, Green);
        // 위아래 획(두 색조)과 오른쪽 끝을 잇는 획 — 1px 틈은 왼쪽 끝에서만 바탕에 닿음
        Cv2.Rectangle(src, new Rect(10, 20, 20, 10), new Scalar(a.Item0, a.Item1, a.Item2), -1);
        Cv2.Rectangle(src, new Rect(10, 31, 20, 10), new Scalar(b.Item0, b.Item1, b.Item2), -1);
        Cv2.Rectangle(src, new Rect(30, 20, 6, 21), new Scalar(a.Item0, a.Item1, a.Item2), -1);
        double MixAt(int x) => 0.5 + 0.45 * (x - 10) / 19.0;
        for (int x = 10; x < 30; x++) src.Set(30, x, Mix(x % 2 == 0 ? a : b, MixAt(x)));

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        for (int x = 10; x < 30; x++)
        {
            var p = title.At<Vec4b>(30, x);
            Assert.True(Math.Abs(p.Item3 / 255.0 - MixAt(x)) <= 0.03 && Distance(p, x % 2 == 0 ? a : b) <= 18, $"({x},30) t={MixAt(x):F3}: {p}");
        }
    }

    // 글자 속에 갇힌 틈(ㄹ·ㅇ의 속) — 빛이 사방에서 겹쳐 온전한 바탕이 한 픽셀도 없어도 섞인 비율로 풂 (Carrot 걷기로는 가운데가 국방색 얼룩으로 남음)
    [Fact]
    public void Key_TitleEdges_GlowFillingAnEnclosedCounter_UnmixedWithoutATransparentNeighbour()
    {
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        // 빨강 테 (20,20)~(59,59) 두께 8 — 속 (28,28)~(51,51)은 테에서 멀어질수록 빛이 옅어짐: 섞임 0.9 → 가운데 0.35
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), new Scalar(Red.Item0, Red.Item1, Red.Item2), -1);
        var truth = new double[80, 80];
        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 52; x++)
            {
                int d = Math.Min(Math.Min(x - 27, 52 - x), Math.Min(y - 27, 52 - y));
                truth[y, x] = 0.9 - 0.05 * (d - 1);
                src.Set(y, x, Mix(Red, truth[y, x]));
            }

        using var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true);

        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 52; x++)
            {
                var p = keyed.At<Vec4b>(y, x);
                Assert.True(Math.Abs(p.Item3 / 255.0 - truth[y, x]) <= 0.08 && Distance(p, Red) <= 18, $"({x},{y}) t={truth[y, x]:F2}: {p}");
            }
        // 테는 그대로
        Assert.Equal(new Vec4b(Red.Item0, Red.Item1, Red.Item2, 255), keyed.At<Vec4b>(24, 24));
    }

    // 갇힌 틈이라도 바탕이 안 비치는 칠(초록 기운 없음)은 그대로 — 빨강 글자 속의 갈색 칠은 초록과 빨강을 잇는 선 위에 있어도 Carrot 걷기 그대로
    [Fact]
    public void Key_TitleEdges_EnclosedFillWithoutMatteTint_KeptAsCarrot()
    {
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), new Scalar(Red.Item0, Red.Item1, Red.Item2), -1);
        var brown = Mix(Red, 0.7);
        Cv2.Rectangle(src, new Rect(28, 28, 24, 24), new Scalar(brown.Item0, brown.Item1, brown.Item2), -1);

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);
        using var carrot = SfxLayerKey.Key(src, 1);

        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 52; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        Assert.Equal(255, title.At<Vec4b>(40, 40).Item3);
    }

    // 흰 칠 속의 질감(살짝 초록빛 도는 연회색 얼룩)은 흰색과 바탕을 잇는 선 가까이 있어도 그대로 — Carrot 걷기가 이미 거의 불투명하게 둔 픽셀은 틈의 빛으로 안 봄
    [Fact]
    public void Key_TitleEdges_FaintlyTintedSpeckleInsideAWhiteFill_KeptAsCarrot()
    {
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), Scalar.All(255), -1);
        // 얼룩 (BGR 235,238,236) — 초록이 2 높아 Carrot 걷기로 알파 253
        Cv2.Rectangle(src, new Rect(34, 34, 6, 6), new Scalar(235, 238, 236), -1);

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);
        using var carrot = SfxLayerKey.Key(src, 1);

        for (int y = 30; y < 50; y++)
            for (int x = 30; x < 50; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        Assert.Equal(253, title.At<Vec4b>(36, 36).Item3);
    }

    // 칠에 낀 잡음(바탕 채널이 몇 단계 높음)으로는 갇힌 틈으로 안 봄 — 자홍 글자 속 회색 칠은 초록과 자홍의 반반과 같은 색이라 씨앗 하나면 칠 전체가 반투명 자홍으로 풀림
    [Theory]
    [InlineData(0)]   // 한 픽셀만 초록이 2 높음
    [InlineData(2)]   // 칠에 ±2 잡음
    [InlineData(6)]   // 칠에 ±6 잡음
    public void Key_TitleEdges_NoisyGreyFillInsideMagenta_NotTakenForTrappedGlow(int noise)
    {
        var grey = new Vec3b(128, 128, 128);
        using var src = FilledGlyph(new Vec3b(255, 0, 255), grey);
        if (noise == 0) src.Set(40, 40, new Vec3b(128, 130, 128));
        else
        {
            using var fill = new Mat(src, new Rect(32, 32, 16, 16));
            AddNoise(fill, 27, noise);
        }

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);

        // 칠은 불투명한 회색 그대로
        for (int y = 33; y <= 46; y++)
            for (int x = 33; x <= 46; x++)
            {
                var p = title.At<Vec4b>(y, x);
                Assert.True(p.Item3 >= 240 && Distance(p, grey) <= 30, $"({x},{y}): {p}");
            }
    }

    // 바탕 기운이 뚜렷한 얼룩이라도 Carrot 걷기의 알파가 섞임과 비슷하면(흰색 선 위) 그대로
    [Fact]
    public void Key_TitleEdges_ClearlyTintedSpeckleOnTheWhiteLine_KeptAsCarrot()
    {
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), Scalar.All(255), -1);
        // 얼룩 (BGR 213,242,215) — Carrot 걷기 알파 0.894, 흰색과의 섞임 0.839
        Cv2.Rectangle(src, new Rect(34, 34, 6, 6), new Scalar(213, 242, 215), -1);

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);
        using var carrot = SfxLayerKey.Key(src, 1);

        for (int y = 30; y < 50; y++)
            for (int x = 30; x < 50; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        Assert.Equal(228, title.At<Vec4b>(36, 36).Item3);
    }

    /// <summary>색을 s만큼 어둡게 (채널마다 반올림)</summary>
    private static Vec3b Shade(Vec3b color, double s) => new((byte)Math.Round(color.Item0 * s), (byte)Math.Round(color.Item1 * s), (byte)Math.Round(color.Item2 * s));

    // 그림자가 낀 띠의 테 — 띠 색이 어두워지며 바탕으로 옅어지는 테는 띠 색과 바탕을 잇는 선에서 벗어나 Carrot 걷기의 국방색으로 남았음: 초록이 비친 픽셀은 어두워진 띠 색과 바탕의 섞임으로 풂
    [Fact]
    public void Key_TitleEdges_ShadedHaloAroundABand_UnmixedToTheDarkenedColour()
    {
        var crimson = new Vec3b(78, 21, 234);
        using var src = new Mat(80, 120, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(40, 20, 40, 40), new Scalar(crimson.Item0, crimson.Item1, crimson.Item2), -1);
        // 띠 양옆 8px: 띠에서 멀어질수록 옅어지고(섞임 0.9 → 0.2) 어두워짐(밝기 0.9 → 0.55)
        double T(int d) => 0.9 - 0.1 * (d - 1);
        for (int d = 1; d <= 8; d++)
            for (int y = 20; y < 60; y++)
            {
                var shaded = Mix(Shade(crimson, 0.9 - 0.05 * (d - 1)), T(d));
                src.Set(y, 40 - d, shaded);
                src.Set(y, 79 + d, shaded);
            }

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);
        using var carrot = SfxLayerKey.Key(src, 1);

        foreach (int x in new[] { 40, 79 })
            for (int d = 1; d <= 8; d++)
            {
                var p = title.At<Vec4b>(40, x == 40 ? 40 - d : 79 + d);
                // 초록이 비친 바깥 줄들(d ≥ 4)은 섞인 비율의 알파·붉은 색으로 (국방색 아님), 안쪽 줄들은 Carrot 걷기보다 불투명해지지 않고 붉은 색
                Assert.True(p.Item1 * 2 <= p.Item2 && p.Item3 <= carrot.At<Vec4b>(40, x == 40 ? 40 - d : 79 + d).Item3, $"d={d}: {p}");
                if (d >= 4) Assert.True(Math.Abs(p.Item3 / 255.0 - T(d)) <= 0.08, $"d={d}: {p}");
            }
    }

    // 갇힌 틈의 빛이 가운데로 갈수록 어두워져 글자색의 선에서 벗어나도 풂 (그림 도구가 그린 빛은 고른 섞임이 아니라 가운데가 어두움)
    [Fact]
    public void Key_TitleEdges_ShadedGlowInAnEnclosedCounter_Unmixed()
    {
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), new Scalar(Red.Item0, Red.Item1, Red.Item2), -1);
        var truth = new double[80, 80];
        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 52; x++)
            {
                int d = Math.Min(Math.Min(x - 27, 52 - x), Math.Min(y - 27, 52 - y));
                truth[y, x] = 0.9 - 0.05 * (d - 1);
                // 테에서 멀어질수록 옅어지고(0.9 → 0.35) 어두워짐(1 → 0.7)
                src.Set(y, x, Mix(Shade(Red, 1 - 0.3 * (d - 1) / 11.0), truth[y, x]));
            }

        using var keyed = SfxLayerKey.Key(src, 1, unmixEdges: true);

        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 52; x++)
            {
                var p = keyed.At<Vec4b>(y, x);
                Assert.True(Math.Abs(p.Item3 / 255.0 - truth[y, x]) <= 0.08 && p.Item1 * 2 <= p.Item2, $"({x},{y}) t={truth[y, x]:F2}: {p}");
            }
    }

    // 어두워진 색으로 보는 것은 바탕이 비친 픽셀뿐 — 빛 틈 곁의 불투명한 어두운 칠(초록이 빨강보다 낮음)은 어두워진 글자색과 바탕의 섞임과 같은 색이어도 그대로
    [Fact]
    public void Key_TitleEdges_OpaqueDarkFillBesideAGlowPocket_KeptAsCarrot()
    {
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), new Scalar(Red.Item0, Red.Item1, Red.Item2), -1);
        // 속의 왼쪽 반 (28,28)~(39,51): 왼쪽 테에서 멀어질수록 옅어지는 빛 (섞임 0.9 → 0.35)
        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 40; x++)
                src.Set(y, x, Mix(Red, 0.9 - 0.05 * (x - 28)));
        // 오른쪽 반 (40,28)~(51,51): 어두운 갈색 칠 — 밝기 0.8인 빨강과 초록의 0.7 섞임과 같은 색 (빨강의 선에서는 벗어남)
        var fill = Mix(Shade(Red, 0.8), 0.7);
        Cv2.Rectangle(src, new Rect(40, 28, 12, 24), new Scalar(fill.Item0, fill.Item1, fill.Item2), -1);

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);
        using var carrot = SfxLayerKey.Key(src, 1);

        // 칠은 그대로 (불투명)
        for (int y = 28; y < 52; y++)
            for (int x = 41; x < 52; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        Assert.Equal(255, title.At<Vec4b>(40, 46).Item3);
        // 빛은 풀림
        Assert.InRange(title.At<Vec4b>(40, 39).Item3 / 255.0, 0.35 - 0.08, 0.35 + 0.08);
    }

    // 어두워진 색으로만 봄 — 팔레트의 글자색보다 밝은 빛(그 색이 불투명한 자리가 없음)은 글자색을 '밝혀' 풀지 않고 그대로
    [Fact]
    public void Key_TitleEdges_GlowBrighterThanAnyPaletteColour_KeptAsCarrot()
    {
        var dark = Shade(Red, 0.8);
        using var src = new Mat(80, 80, MatType.CV_8UC3, Green);
        Cv2.Rectangle(src, new Rect(20, 20, 40, 40), new Scalar(dark.Item0, dark.Item1, dark.Item2), -1);
        // 속 전체가 글자색보다 밝은 빨강과 초록의 반반 (선에서 18 넘게 벗어나고 초록이 비침)
        var half = Mix(Red, 0.5);
        Cv2.Rectangle(src, new Rect(28, 28, 24, 24), new Scalar(half.Item0, half.Item1, half.Item2), -1);

        using var title = SfxLayerKey.Key(src, 1, unmixEdges: true);
        using var carrot = SfxLayerKey.Key(src, 1);

        for (int y = 28; y < 52; y++)
            for (int x = 28; x < 52; x++)
                Assert.Equal(carrot.At<Vec4b>(y, x), title.At<Vec4b>(y, x));
        Assert.InRange(title.At<Vec4b>(40, 40).Item3, 200, 254);   // 초록이 비쳐 Carrot 걷기로도 반투명
    }

    // ── 글자 자리만 남기기 ──

    [Fact]
    public void Trim_CropsToTheVisiblePixelsWithAMargin()
    {
        using var layer = new Mat(100, 200, MatType.CV_8UC4, Scalar.All(0));
        Cv2.Rectangle(layer, new Rect(60, 30, 40, 20), new Scalar(10, 20, 30, 255), -1);
        layer.Set(70, 120, new Vec4b(1, 2, 3, 9));   // 옅게 비치는 픽셀도 보이는 것

        using var cut = SfxLayerKey.Trim(layer, out var kept);

        // 보이는 자리 (60,30)~(120,70)에 사방 4픽셀
        Assert.Equal(new Rect(56, 26, 69, 49), kept);
        Assert.Equal((69, 49), (cut.Width, cut.Height));
        Assert.Equal(new Vec4b(10, 20, 30, 255), cut.At<Vec4b>(4, 4));
        Assert.Equal(new Vec4b(1, 2, 3, 9), cut.At<Vec4b>(44, 64));
        Assert.Equal(0, cut.At<Vec4b>(0, 0).Item3);
    }

    [Fact]
    public void Trim_MarginStopsAtTheLayerEdges()
    {
        using var layer = new Mat(50, 80, MatType.CV_8UC4, Scalar.All(0));
        Cv2.Rectangle(layer, new Rect(1, 0, 78, 49), new Scalar(0, 0, 0, 255), -1);

        using var cut = SfxLayerKey.Trim(layer, out var kept);

        Assert.Equal(new Rect(0, 0, 80, 50), kept);
        Assert.Equal((80, 50), (cut.Width, cut.Height));
    }

    [Fact]
    public void Trim_NothingVisible_KeepsTheWholeLayer()
    {
        using var layer = new Mat(50, 80, MatType.CV_8UC4, Scalar.All(0));

        using var cut = SfxLayerKey.Trim(layer, out var kept);

        Assert.Equal(new Rect(0, 0, 80, 50), kept);
        Assert.Equal((80, 50), (cut.Width, cut.Height));
    }

    [Fact]
    public void Trim_ReturnsItsOwnPixels()
    {
        // 받은 레이어를 버려도 남는 사본
        Mat cut;
        using (var layer = new Mat(50, 80, MatType.CV_8UC4, Scalar.All(0)))
        {
            Cv2.Rectangle(layer, new Rect(20, 20, 10, 10), new Scalar(5, 6, 7, 255), -1);
            cut = SfxLayerKey.Trim(layer, out _);
            layer.SetTo(Scalar.All(99));
        }
        using (cut) Assert.Equal(new Vec4b(5, 6, 7, 255), cut.At<Vec4b>(4, 4));
    }
}
