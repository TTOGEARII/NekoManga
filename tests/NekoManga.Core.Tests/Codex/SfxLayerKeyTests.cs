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
}
