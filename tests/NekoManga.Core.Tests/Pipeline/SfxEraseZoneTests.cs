using NekoManga.Core.Codex;
using NekoManga.Core.Pipeline;
using OpenCvSharp;
using static NekoManga.Core.Tests.SfxEraseAlignTests;

namespace NekoManga.Core.Tests;

/// <summary>글자 자리를 둔 제목의 Codex 지우기: 보내기 전에 흰색으로 가린 자리(글자 자리 밖·사용자 가림)와 그 곁을 맞추기·톤·차이의 근거로 안 씀 — 그 흰색을 검게 돌려주고 검은 띠를 두른 답도 맞추되 꼴과 상관없이 맞아야 붙임, 글자 자리가 없는 길은 그대로</summary>
public class SfxEraseZoneTests
{
    /// <summary>글자 자리 (쪽 픽셀) — 획을 넉넉히 두르고 왼쪽은 지울 네모 밖으로 더 넓음</summary>
    internal static readonly Rect Zone = new(44, 55, 82, 86);

    /// <summary>지울 네모 왼쪽 아래 귀퉁이의 가림 (획에서 멂)</summary>
    private static readonly Rect Notch = new(58, 126, 11, 11);

    /// <summary>지울 네모 왼쪽으로 더 넓은 글자 자리 (쪽 픽셀) — 지울 네모 밖의 보이는 둘레가 넉넉함</summary>
    internal static readonly Rect WideZone = new(30, 55, 96, 86);

    // ── 도우미 ──

    /// <summary>보내기 전 가림 (쪽 크기 8UC1, 255 = 가림) — 글자 자리 밖 전부와 귀퉁이</summary>
    internal static Mat Hidden(Rect zone)
    {
        var mask = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        mask.Rectangle(zone, Scalar.All(0), -1);
        mask.Rectangle(Notch, Scalar.All(255), -1);
        return mask;
    }

    /// <summary>보낸 조각 자리의 쪽을 자르고 가린 자리를 bleed px 넘게 검게 칠한 조각 — 그림 도구가 흰 가림을 검게, 경계는 조금 번져 돌려준 답</summary>
    internal static Mat Blackened(Mat page, Mat hidden, int bleed)
    {
        var c = PlanOf().Crop;
        var crop = new Mat(page, c).Clone();
        using var part = new Mat(hidden, c).Clone();
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2 * bleed + 1, 2 * bleed + 1));
        using var spread = new Mat();
        Cv2.Dilate(part, spread, kernel);
        crop.SetTo(Scalar.All(0), spread);
        return crop;
    }

    /// <summary>조각을 더 넓은 검은 판의 left px 자리에 둔 답 (PNG) — 남는 폭의 절반이면 가운데</summary>
    internal static byte[] Boxed(Mat crop, int left)
    {
        var c = PlanOf().Crop;
        using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC3, Scalar.All(0));
        using (var at = new Mat(canvas, new Rect(left, 0, c.Width, c.Height))) crop.CopyTo(at);
        return Png(canvas);
    }

    /// <summary>원본과 안 맞는 글자 자리 답 (PNG) — 가림을 검게 돌려주고 지울 네모 왼쪽 경계 띠의 일부를 다시 그려 와 어느 틀도 안 받아들여짐.
    /// boxed는 띠를 둘러 가운데 자른 틀이(맞춘 자리 틀도 봄), stretched는 폭을 두 배로 늘려 통째로 늘린 틀이 가장 덜 틀림</summary>
    internal static byte[] Unfitting(string kind, Mat clean, Mat hidden)
    {
        var c = PlanOf().Crop;
        using var crop = Blackened(clean, hidden, 3);
        crop.Rectangle(new Rect(53 - c.X, 60 - c.Y, 5, 25), Scalar.All(0), -1);
        if (kind == "boxed") return Boxed(crop, 30);
        using var wide = new Mat();
        Cv2.Resize(crop, wide, new Size(crop.Width * 2, crop.Height), 0, 0, InterpolationFlags.Nearest);
        return Png(wide);
    }

    /// <summary>가림을 검게 돌려준 글자 자리 답에 밝기를 더한 것 (PNG) — 꼴·자리는 같지만 둘레가 달라 안 받아들여짐, 더한 만큼 맞춘 뒤 둘레 오차가 큼</summary>
    internal static byte[] Brighter(Mat clean, Mat hidden, int add)
    {
        using var crop = Blackened(clean, hidden, 3);
        Cv2.Add(crop, Scalar.All(add), crop);
        return Png(crop);
    }

    /// <summary>글 없는 쪽을 dx px 밀어 자르고 밝기를 더한 답 (PNG) — 조각 안에 가린 픽셀이 없는 글자 자리에서 어긋남 규칙에 걸림, 더한 만큼 맞춘 뒤 둘레 오차가 큼</summary>
    internal static byte[] ShiftedBrighter(int dx, int add)
    {
        var c = PlanOf().Crop;
        using var page = Clean();
        using var cut = new Mat(page, new Rect(c.X - dx, c.Y, c.Width, c.Height)).Clone();
        Cv2.Add(cut, Scalar.All(add), cut);
        return Png(cut);
    }

    /// <summary>조각 밖 귀퉁이만 가린 것 (쪽 크기 8UC1) — 글자 자리가 조각을 다 덮어 조각 안에 가린 픽셀이 없음</summary>
    internal static Mat Corner()
    {
        var mask = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        mask.Rectangle(new Rect(W - 10, H - 10, 10, 10), Scalar.All(255), -1);
        return mask;
    }

    /// <summary>WideZone 답을 넣을 자리 (조각 크기 8UC1) — 지울 네모에서 위쪽 가림 곁 한 줄과 귀퉁이 가림 곁을 뺀 것</summary>
    private static Mat ForcedArea()
    {
        var c = PlanOf().Crop;
        var area = new Mat(c.Height, c.Width, MatType.CV_8UC1, Scalar.All(0));
        area.Rectangle(new Rect(58 - c.X, 59 - c.Y, 64, 78), Scalar.All(255), -1);
        area.Rectangle(new Rect(58 - c.X, 122 - c.Y, 15, 15), Scalar.All(0), -1);
        return area;
    }

    /// <summary>획을 바짝 두른 자리 밖을 다 가린 것 (쪽 크기 8UC1) — 보이는 둘레가 거의 없음</summary>
    private static Mat Snug()
    {
        using var inked = Inked();
        using var clean = Clean();
        using var diff = new Mat();
        Cv2.Absdiff(inked, clean, diff);
        using var gray = diff.CvtColor(ColorConversionCodes.BGR2GRAY);
        using var glyph = gray.Threshold(0, 255, ThresholdTypes.Binary);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(13, 13));
        using var near = new Mat();
        Cv2.Dilate(glyph, near, kernel);
        var hidden = new Mat();
        Cv2.BitwiseNot(near, hidden);
        return hidden;
    }

    /// <summary>획 둘레만 보이는 가림(Snug)에 조각 위쪽의 가로 띠 하나를 더 보이게 한 것 (쪽 크기 8UC1, 255 = 가림) — 띠 폭이 보이는 둘레 표본 수를 정함 (가림 곁은 근거에서 빠지고 표본은 두 픽셀 간격)</summary>
    internal static Mat Strip(int width)
    {
        var mask = Snug();
        mask.Rectangle(new Rect(38, 38, width, 10), Scalar.All(0), -1);
        return mask;
    }

    /// <summary>지우기 걸음과 같은 꼴의 입력: 보낸 조각(가림은 흰색)·바꿔도 되는 자리(지울 네모 − 가림)·조각 자리의 지울 네모·근거에서 뺄 자리</summary>
    private static (Mat Sent, Mat Allowed, Rect Erase, Mat? Unknown) Inputs(Mat page, Mat hidden)
    {
        var plan = PlanOf();
        var sent = new Mat(page, plan.Crop).Clone();
        using var part = new Mat(hidden, plan.Crop);
        SfxMask.ApplyWhite(sent, part);
        var erase = new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height);
        var allowed = new Mat(plan.Crop.Height, plan.Crop.Width, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(erase, Scalar.All(255), -1);
        allowed.SetTo(Scalar.All(0), part);
        return (sent, allowed, erase, SfxCodexEraseStage.Unknown([hidden], plan.Crop));
    }

    /// <summary>답을 맞춘 틀 — unknown이면 글자 자리 길(가린 자리를 근거에서 뺌), 아니면 가림만 있는 길</summary>
    private static SfxRepairFrames.Fit FitOf(Mat page, Mat hidden, byte[] answer, bool unknown)
    {
        var (sent, allowed, erase, left) = Inputs(page, hidden);
        using (sent)
        using (allowed)
        using (left)
        using (var decoded = SfxRepairFrames.Decode(answer)!)
            return SfxRepairFrames.Register(sent, decoded, erase, allowed, unknown ? left : null);
    }

    private static Task<ErasedPiece> Erase(byte[] answer, Mat page, Mat hidden, bool zoned, bool placeUnfitted = false) =>
        SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, Box, "ドン", [], default, zone: zoned ? PlanOf().Crop : null, placeUnfitted: placeUnfitted);

    /// <summary>조각을 쪽에 얹은 그림이 조각 자리 전체에서 글 없는 쪽과 채널마다 tol 안 (획은 지워지고 둘레·가린 자리는 그대로)</summary>
    private static void AssertShowsClean(ErasedPiece piece, Mat page, Mat clean, int tol)
    {
        Assert.Equal(PlanOf().Crop, piece.At);
        int worst = 0, rows = piece.At.Height, cols = piece.At.Width;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                var under = page.At<Vec3b>(piece.At.Y + y, piece.At.X + x);
                var want = clean.At<Vec3b>(piece.At.Y + y, piece.At.X + x);
                var p = piece.Bgra.At<Vec4b>(y, x);
                double a = p.Item3 / 255.0;
                for (int k = 0; k < 3; k++) worst = Math.Max(worst, Math.Abs((int)Math.Round(under[k] * (1 - a) + p[k] * a) - want[k]));
            }
        Assert.True(worst <= tol, $"worst={worst}");
    }

    // ── 띠를 두르고 가린 자리를 검게 돌려준 답 ──

    [Theory]
    [InlineData(30, "center-crop")]
    [InlineData(6, "matched-crop")]
    public void Register_ZoneAnswer_HiddenAreaBlackAndBoxed_FoundOnlyWhenHiddenPixelsAreUnknown(int left, string framing)
    {
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(clean, hidden, 3);
        var answer = Boxed(crop, left);

        using var zoned = FitOf(page, hidden, answer, unknown: true);
        using var masked = FitOf(page, hidden, answer, unknown: false);

        Assert.True(zoned.Registration.Accepted, zoned.Registration.Reason);
        Assert.Equal((framing, (Rect?)new Rect(left, 0, 112, 127)), (zoned.Framing, zoned.CropBounds));
        Assert.False(masked.Registration.Accepted);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(6)]
    public async Task EraseOne_ZoneTitle_HiddenAreaBlackAndBoxed_PlacedAsTheErasedZone(int left)
    {
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(clean, hidden, 3);

        using var piece = await Erase(Boxed(crop, left), page, hidden, zoned: true);

        AssertShowsClean(piece, page, clean, 8);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(6)]
    public async Task EraseOne_SameAnswerWithoutAZone_RefusedAsNoFit(int left)
    {
        // 가림만 있는 길: 가린 흰색이 둘레로 쓰여 어느 틀도 안 맞음
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(clean, hidden, 3);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Boxed(crop, left), page, hidden, zoned: false));

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
    }

    // ── 바짝 자르기만 꺼도 글자 자리는 근거에서 빠짐 ──

    [Fact]
    public async Task EraseOne_ZoneWithoutTheTightPlan_SendsTheShapeCropAndStillPlacesTheRecordedStyleAnswer()
    {
        // 바짝 자르기 스위치만 끈 제목은 2:3·3:2 조각으로 가고, 글자 자리 밖 가림은 그대로 근거에서 빠져 검게 돌아온 가림·띠를 두른 답도 맞춰 붙음
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(clean, hidden, 3);
        var client = new Fake((_, _) => Boxed(crop, 30));

        using var piece = await SfxCodexEraseStage.EraseOneAsync(client, page, null, hidden, Box, "ドン", [], default, nativeShape: true, zone: Zone);

        using (var sent = Cv2.ImDecode(Assert.Single(client.Calls).Crop, ImreadModes.Color)) Assert.Equal((112, 127), (sent.Width, sent.Height));
        AssertShowsClean(piece, page, clean, 8);
    }

    [Fact]
    public void Register_ZoneAnswer_StrokeNearTheZoneEdge_HiddenPixelsBesideItsMaskLeftOut()
    {
        // 글자 자리 오른쪽 끝이 가로획 끝에 바짝 붙음 — 검게 번진 가림이 맞출 때 뺀 자리 바로 곁에 닿아도 그 경계로 안 잼
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(new Rect(44, 55, 76, 86));
        using var crop = Blackened(clean, hidden, 3);

        using var fit = FitOf(page, hidden, Boxed(crop, 30), unknown: true);

        Assert.True(fit.Registration.Accepted, fit.Registration.Reason);
        Assert.Equal("center-crop", fit.Framing);
    }

    [Fact]
    public void Register_UnknownOfAnotherSize_Throws()
    {
        using var image = new Mat(10, 10, MatType.CV_8UC3, Scalar.All(0));
        using var unknown = new Mat(9, 10, MatType.CV_8UC1, Scalar.All(0));

        Assert.Throws<ArgumentException>(() => SfxRepairAlign.Register(image, image, null, new Rect(2, 2, 4, 4), null, unknown));
    }

    [Fact]
    public void Unknown_ZoneTouchingTheCropEdge_HiddenPixelsPastTheCropStayOut()
    {
        // 바짝 자른 조각은 글자 자리가 조각 끝에 닿고 그 바로 밖이 가림 — 조각 밖의 가림은 조각 안으로 넓혀 들지 않아 조각 끝 띠도 근거로 씀
        var crop = new Rect(40, 50, 100, 120);
        using var hidden = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        hidden.Rectangle(crop, Scalar.All(0), -1);
        hidden.Rectangle(new Rect(80, 100, 10, 10), Scalar.All(255), -1);

        using var unknown = SfxCodexEraseStage.Unknown([null, hidden], crop)!;

        // 조각 안의 가림 하나만 사방으로 넓혀짐
        using var expected = new Mat(120, 100, MatType.CV_8UC1, Scalar.All(0));
        expected.Rectangle(new Rect(36, 46, 18, 18), Scalar.All(255), -1);
        Assert.Equal(0.0, Cv2.Norm(unknown, expected, NormTypes.INF));
    }

    // ── 근거가 모자라면 여전히 건너뜀 ──

    [Fact]
    public void Register_ZoneAnswer_TooLittleVisibleContext_NoFrameHasEnoughContext()
    {
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Snug();
        using var crop = Blackened(clean, hidden, 0);

        using var fit = FitOf(page, hidden, Boxed(crop, 30), unknown: true);

        Assert.NotEmpty(fit.Tried);
        Assert.All(fit.Tried, f => Assert.Equal((false, "정합을 검증할 주변 문맥이 부족합니다."), (f.Registration.Accepted, f.Registration.Reason)));
    }

    [Fact]
    public async Task EraseOne_ZoneTitle_TooLittleVisibleContext_StillRefused()
    {
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Snug();
        using var crop = Blackened(clean, hidden, 0);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Boxed(crop, 30), page, hidden, zoned: true));

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_ZoneTitle_SameShapeTooLittleVisibleContext_RefusedAsNoFit()
    {
        // 꼴이 같은 답도 글자 자리를 둔 지우기는 맞추기 길에서 맞아야 붙임 — 보이는 둘레가 거의 없으면 맞춰 보지 않은 채 붙이지 않고 못 맞춤
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Snug();
        using var crop = Blackened(clean, hidden, 0);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Png(crop), page, hidden, zoned: true));

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_ZoneTitle_AnswerThatErasedNothing_RefusedAsNoFit()
    {
        // 글은 그대로이고 가린 흰색만 검게 번져 돌아온 답 — 가린 자리 곁의 차를 바뀐 자리로 안 세어 바뀐 자리가 없으니 맞았는지 확인할 경계도 없음
        using var page = Inked();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(page, hidden, 3);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Png(crop), page, hidden, zoned: true));

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
    }

    // ── 톤 ──

    [Fact]
    public async Task EraseOne_ZoneTitle_HiddenAreaBackWhite_ToneMatchedFromVisiblePixelsOnly()
    {
        // 밝은 곳만 어둡게 꺾여 온 답(가운데·가장 밝은 끝은 그대로)에 가린 자리는 흰색 그대로 — 가린 흰색이 밝은 띠의 톤 맞춤을 흐리지 않음
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        var c = PlanOf().Crop;
        using var crop = new Mat(clean, c).Clone();
        static byte Dim(byte b) => (byte)Math.Round(b <= 127 ? b : b <= 190 ? 127 + (b - 127) * 48.0 / 63 : 175 + (b - 190) * 80.0 / 65);
        for (int y = 0; y < c.Height; y++)
            for (int x = 0; x < c.Width; x++)
            {
                var v = crop.At<Vec3b>(y, x);
                crop.Set(y, x, new Vec3b(Dim(v.Item0), Dim(v.Item1), Dim(v.Item2)));
            }
        using (var part = new Mat(hidden, c)) crop.SetTo(Scalar.All(255), part);

        using var piece = await Erase(Boxed(crop, 30), page, hidden, zoned: true);

        AssertShowsClean(piece, page, clean, 6);
    }

    // ── 글자 자리 안의 검열 자리 ──

    /// <summary>글자 자리 안이지만 획에서 먼 검열 자리 (쪽 픽셀) — 지울 네모 왼쪽에 걸침</summary>
    private static readonly Rect Censored = new(46, 80, 14, 14);

    [Fact]
    public async Task EraseOne_ZoneTitle_CensorInsideTheZone_LeftOutOfTheEvidenceToo()
    {
        // 글자 자리 안의 검열 자리도 보낼 때 칠한 흰색이라 검게 돌아옴 — 가림과 같이 근거에서 빼 맞춰 붙음 (검열 자리는 그대로)
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        using var censor = new Mat(H, W, MatType.CV_8UC1, Scalar.All(0));
        censor.Rectangle(Censored, Scalar.All(255), -1);
        using var covered = new Mat();
        Cv2.BitwiseOr(hidden, censor, covered);
        using var crop = Blackened(clean, covered, 3);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => Boxed(crop, 30)), page, censor, hidden, Box, "ドン", [], default, zone: PlanOf().Crop);

        AssertShowsClean(piece, page, clean, 8);
    }

    // ── 맞지 않아도 넣기 (사용자 요청, 기본 끔) ──

    [Theory]
    [InlineData("boxed")]
    [InlineData("stretched")]
    public async Task EraseOne_ZoneAnswerThatDoesNotFit_RefusedAsNoFitByDefault(string kind)
    {
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(WideZone);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Unfitting(kind, clean, hidden), page, hidden, zoned: true));

        Assert.Equal(SfxEraseSkip.NoFit, ex.Skip);
    }

    [Theory]
    [InlineData("boxed")]
    [InlineData("stretched")]
    public async Task EraseOne_ZoneAnswerThatDoesNotFit_PlacedWithTheClosestFrameWhenAsked(string kind)
    {
        // 넣기로 했으면 맞춘 뒤 둘레 오차가 가장 작은 틀(boxed는 가운데 자른 틀, stretched는 통째로 늘린 틀)로 붙임 — 다른 틀이면 지울 네모에 어긋난 그림이 남음
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(WideZone);

        using var piece = await Erase(Unfitting(kind, clean, hidden), page, hidden, zoned: true, placeUnfitted: true);

        Assert.True(piece.Forced);
        AssertShowsClean(piece, page, clean, 8);
    }

    [Fact]
    public async Task EraseOne_ZoneAnswerWithAHoleOnlyTheStretchedFrameShows_ClosestFramePlacedWhenAsked()
    {
        // 덮음은 붙일 틀로 봄: 통째로 늘린 틀에서만 지울 네모에 드는 투명 구멍은 가운데 자른 틀을 붙이는 데 안 걸림 (넣지 않을 때는 그 틀에서 덮지 못함)
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(WideZone);
        var c = PlanOf().Crop;
        using var crop = Blackened(clean, hidden, 3);
        crop.Rectangle(new Rect(53 - c.X, 60 - c.Y, 5, 25), Scalar.All(0), -1);
        using var canvas = new Mat(c.Height, c.Width + 60, MatType.CV_8UC4, new Scalar(0, 0, 0, 255));
        using (var at = new Mat(canvas, new Rect(30, 0, c.Width, c.Height))) Cv2.CvtColor(crop, at, ColorConversionCodes.BGR2BGRA);
        canvas.Rectangle(new Rect(40, 60, 10, 10), new Scalar(0, 0, 0, 0), -1);
        var answer = Png(canvas);

        var refused = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(answer, page, hidden, zoned: true));
        using var piece = await Erase(answer, page, hidden, zoned: true, placeUnfitted: true);

        Assert.Equal(SfxEraseSkip.Uncovered, refused.Skip);
        Assert.True(piece.Forced);
        AssertShowsClean(piece, page, clean, 8);
    }

    [Theory]
    [InlineData("boxed")]
    [InlineData("stretched")]
    public async Task EraseOne_ForcedPiece_PastItsBorderBandTheWholeAreaIsTheOpaqueAnswer(string kind)
    {
        // 넣기로 한 조각은 바뀐 자리를 문턱으로 고르지 않고 넣을 자리 전체를 바꿈 — 가장자리 띠보다 안쪽은 다 불투명하고 톤 맞춘 답 그대로(이 답은 톤이 같은 글 없는 쪽)
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(WideZone);

        using var piece = await Erase(Unfitting(kind, clean, hidden), page, hidden, zoned: true, placeUnfitted: true);

        using var area = ForcedArea();
        using var deep = new Mat();
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(17, 17)))
            Cv2.Erode(area, deep, kernel, null, 1, BorderTypes.Constant, Scalar.All(0));
        var c = PlanOf().Crop;
        int inside = 0, off = 0;
        for (int y = 0; y < c.Height; y++)
            for (int x = 0; x < c.Width; x++)
            {
                if (deep.At<byte>(y, x) == 0) continue;
                inside++;
                var p = piece.Bgra.At<Vec4b>(y, x);
                var want = clean.At<Vec3b>(c.Y + y, c.X + x);
                if (p.Item3 != 255 || p.Item0 != want.Item0 || p.Item1 != want.Item1 || p.Item2 != want.Item2) off++;
            }
        Assert.True(inside > 0);
        Assert.Equal(0, off);
    }

    [Fact]
    public async Task EraseOne_ForcedPiece_OpacityRampsDownToTheAreaBorder()
    {
        // 넣을 자리의 가장자리에서 안쪽으로 띠 하나만큼 불투명도가 오름 — 가장자리 바로 안은 거의 투명, 띠 가운데쯤은 반투명, 띠를 지나면 다 불투명
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(WideZone);

        using var piece = await Erase(Unfitting("boxed", clean, hidden), page, hidden, zoned: true, placeUnfitted: true);

        var c = PlanOf().Crop;
        byte At(int x, int y) => piece.Bgra.At<Vec4b>(y - c.Y, x - c.X).Item3;
        Assert.InRange(At(90, 59), 1, 63);
        Assert.InRange(At(90, 63), 64, 254);
        Assert.Equal(255, At(90, 68));
    }

    [Theory]
    [InlineData("boxed")]
    [InlineData("stretched")]
    public async Task EraseOne_ForcedPiece_CoversTheAreaAndNothingOutsideIt(string kind)
    {
        // 넣을 자리는 다 보이고 그 밖(바꿔도 되는 자리 밖·가림 곁)은 하나도 안 바뀜
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(WideZone);

        using var piece = await Erase(Unfitting(kind, clean, hidden), page, hidden, zoned: true, placeUnfitted: true);

        using var area = ForcedArea();
        using var alpha = new Mat();
        Cv2.ExtractChannel(piece.Bgra, alpha, 3);
        using var shown = new Mat();
        Cv2.Compare(alpha, Scalar.All(0), shown, CmpTypes.GT);
        using var outside = new Mat();
        Cv2.BitwiseNot(area, outside);
        using var leak = new Mat();
        Cv2.BitwiseAnd(shown, outside, leak);
        Assert.Equal(0, Cv2.CountNonZero(leak));
        Assert.Equal(Cv2.CountNonZero(area), Cv2.CountNonZero(shown));
    }

    [Fact]
    public async Task EraseOne_ForcedPiece_NothingToPlace_RefusedAsUnchanged()
    {
        // 글자 자리가 지울 네모에 가림 곁 폭만큼만 걸쳐 넣을 자리가 비면 — 둘레 띠의 차가 흐림으로 번져 바뀐 자리가 있어도 넣을 것이 없어 안 지워짐
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(new Rect(20, 55, 42, 86));

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Unfitting("boxed", clean, hidden), page, hidden, zoned: true, placeUnfitted: true));

        Assert.Equal(SfxEraseSkip.Unchanged, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_ZoneAnswerMisaligned_RefusedByDefault()
    {
        // 조각 안에 가린 픽셀이 없는 글자 자리 지우기 — 꼴이 같아 못 맞춤이 아니라 어긋남 규칙에 걸림
        using var page = Inked();
        using var corner = Corner();

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() =>
            SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => Shifted(30, 0)), page, null, corner, Box, "ドン", [], default, zone: PlanOf().Crop));

        Assert.Equal(SfxEraseSkip.Misaligned, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_ZoneAnswerMisaligned_PlacedWhenAsked()
    {
        // 어긋난 답도 넣을 자리 전체를 바꿈 — 조각 안에 가린 픽셀이 없어 바꿔도 되는 자리(지울 네모)가 다 보이고 가장자리 띠 안쪽은 다 불투명
        using var page = Inked();
        using var corner = Corner();

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => Shifted(30, 0)), page, null, corner, Box, "ドン", [], default, zone: PlanOf().Crop, placeUnfitted: true);

        Assert.True(piece.Forced);
        var plan = PlanOf();
        Assert.Equal(plan.Crop, piece.At);
        using var allowed = new Mat(plan.Crop.Height, plan.Crop.Width, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(new Rect(plan.Window.X - plan.Crop.X, plan.Window.Y - plan.Crop.Y, plan.Window.Width, plan.Window.Height), Scalar.All(255), -1);
        using var alpha = new Mat();
        Cv2.ExtractChannel(piece.Bgra, alpha, 3);
        Assert.Equal(Cv2.CountNonZero(allowed), Cv2.CountNonZero(alpha));
        using var deep = new Mat();
        using (var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(17, 17)))
            Cv2.Erode(allowed, deep, kernel, null, 1, BorderTypes.Constant, Scalar.All(0));
        int inside = 0, faint = 0, rows = deep.Rows, cols = deep.Cols;
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++)
            {
                if (deep.At<byte>(y, x) == 0) continue;
                inside++;
                if (alpha.At<byte>(y, x) != 255) faint++;
            }
        Assert.True(inside > 0);
        Assert.Equal(0, faint);
    }

    [Fact]
    public async Task EraseOne_ZoneAnswerThatErasedNothing_StillUnchangedWhenAsked()
    {
        // 넣기로 해도 바뀐 자리가 없는 답은 안 붙임
        using var page = Inked();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(page, hidden, 3);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Png(crop), page, hidden, zoned: true, placeUnfitted: true));

        Assert.Equal(SfxEraseSkip.Unchanged, ex.Skip);
    }

    [Fact]
    public async Task EraseOne_ZoneAnswerTransparentInTheWindow_StillUncoveredWhenAsked()
    {
        using var page = Inked();
        using var clean = Clean();
        using var hidden = Hidden(Zone);
        using var crop = Blackened(clean, hidden, 3);
        using var bgra = new Mat();
        Cv2.CvtColor(crop, bgra, ColorConversionCodes.BGR2BGRA);
        var c = PlanOf().Crop;
        bgra.Rectangle(new Rect(100 - c.X, 80 - c.Y, 10, 10), new Scalar(0, 0, 0, 0), -1);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(Png(bgra), page, hidden, zoned: true, placeUnfitted: true));

        Assert.Equal(SfxEraseSkip.Uncovered, ex.Skip);
    }

    [Theory]
    [InlineData("noFit")]
    [InlineData("misaligned")]
    public async Task EraseOne_ForcedAnswerPastTheLimit_RefusedForTheSameReasonAsWithoutTheOption(string kind)
    {
        // 넣기로 했어도 고른 틀의 맞춘 뒤 둘레 오차가 한도를 넘는 답은 안 넣음 — 넣기를 끈 것과 같은 까닭(못 맞춤·어긋남)과 글로 건너뜀
        using var page = Inked();
        using var clean = Clean();
        using var hidden = kind == "noFit" ? Hidden(WideZone) : Corner();
        var answer = kind == "noFit" ? Brighter(clean, hidden, 55) : ShiftedBrighter(20, 50);

        var off = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(answer, page, hidden, zoned: true));
        var on = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(answer, page, hidden, zoned: true, placeUnfitted: true));

        Assert.Equal(kind == "noFit" ? SfxEraseSkip.NoFit : SfxEraseSkip.Misaligned, off.Skip);
        Assert.Equal((off.Skip, off.Message), (on.Skip, on.Message));
    }

    [Theory]
    [InlineData("noFit")]
    [InlineData("misaligned")]
    public async Task EraseOne_ForcedAnswerUnderTheLimit_StillPlaced(string kind)
    {
        // 맞춘 뒤 둘레 오차가 한도 안이면 넣기를 끄면 건너뛰는 답도 넣음
        using var page = Inked();
        using var clean = Clean();
        using var hidden = kind == "noFit" ? Hidden(WideZone) : Corner();
        var answer = kind == "noFit" ? Brighter(clean, hidden, 45) : ShiftedBrighter(20, 30);

        var off = await Assert.ThrowsAsync<SfxDrawException>(() => Erase(answer, page, hidden, zoned: true));
        using var piece = await Erase(answer, page, hidden, zoned: true, placeUnfitted: true);

        Assert.Equal(kind == "noFit" ? SfxEraseSkip.NoFit : SfxEraseSkip.Misaligned, off.Skip);
        Assert.True(piece.Forced);
    }

    [Theory]
    [InlineData("blank", "NoFit")]
    [InlineData("far", "Misaligned")]
    public async Task EraseOne_NoZone_PlaceUnfittedChangesNothing(string kind, string skip)
    {
        // 글자 자리가 없는 지우기(효과음·그림 속 글·글자 자리 없는 제목)는 넣기 선택을 안 봄 — 같은 까닭으로 건너뜀
        using var page = Inked();
        var answer = kind == "blank" ? Blank() : Shifted(30, 0);

        var ex = await Assert.ThrowsAsync<SfxDrawException>(() =>
            SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, null, Box, "ドン", [], default, placeUnfitted: true));

        Assert.Equal(skip, ex.Skip?.ToString());
    }

    [Fact]
    public async Task EraseOne_NoZone_PlaceUnfitted_SamePieceAsWithout()
    {
        // 맞추기 길로 살린 답은 넣기 선택과 상관없이 같은 바이트
        using var page = Inked();
        var answer = Shifted(8, 0);

        using var with = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, null, Box, "ドン", [], default, placeUnfitted: true);
        using var without = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, null, Box, "ドン", [], default);

        Assert.False(with.Forced);
        Assert.Equal(without.At, with.At);
        Assert.Equal(0.0, Cv2.Norm(without.Bgra, with.Bgra, NormTypes.INF));
    }

    // ── 지운 조각의 가장자리 ──

    [Fact]
    public void Compose_UnknownBandInsideTheAllowedArea_OpacityDoesNotRampIntoIt()
    {
        // 바꿔도 되는 자리에 걸친 모르는 띠 — 곁의 바뀐 자리에서 번지는 불투명도가 그 띠로는 안 번짐 (가장자리를 띠 앞에서 잼)
        using var original = new Mat(60, 60, MatType.CV_8UC3, Scalar.All(100));
        using var received = original.Clone();
        received.Rectangle(new Rect(20, 10, 30, 40), Scalar.All(220), -1);
        using var allowed = new Mat(60, 60, MatType.CV_8UC1, Scalar.All(0));
        allowed.Rectangle(new Rect(8, 8, 46, 44), Scalar.All(255), -1);
        using var unknown = new Mat(60, 60, MatType.CV_8UC1, Scalar.All(0));
        unknown.Rectangle(new Rect(8, 8, 8, 44), Scalar.All(255), -1);

        using var patch = SfxRepair.Compose(original, received, allowed, allowed, unknown);

        using var band = new Mat(patch.Opacity, new Rect(8, 8, 8, 44));
        Assert.Equal(0, Cv2.CountNonZero(band));
        Assert.Equal(255, patch.Opacity.At<byte>(30, 35));
    }

    [Fact]
    public void Whole_AreaReachingTheCropEdge_RampsThereToo()
    {
        // 넣을 자리가 조각 끝까지 닿아도 조각 끝을 가장자리로 봄 — 조각 밖 원고와의 이음매가 딱 끊기지 않게
        using var allowed = new Mat(40, 60, MatType.CV_8UC1, Scalar.All(255));

        var (opacity, area) = SfxRepair.Whole(allowed, null, 8);

        using (opacity)
        {
            Assert.Equal(40 * 60, area);
            Assert.InRange(opacity.At<byte>(20, 0), 1, 63);
            Assert.InRange(opacity.At<byte>(0, 30), 1, 63);
            Assert.Equal(255, opacity.At<byte>(20, 30));
        }
    }

    [Theory]
    [InlineData("left")]
    [InlineData("top")]
    [InlineData("right")]
    [InlineData("bottom")]
    public void Whole_PageBorderSide_NotRamped_OtherSidesStillRamp(string side)
    {
        // 쪽 끝에 닿은 조각 끝은 이을 원고가 없어 그 끝 줄까지 다 불투명 — 쪽 안쪽의 조각 끝은 그대로 부드럽게
        using var allowed = new Mat(40, 60, MatType.CV_8UC1, Scalar.All(255));

        var (opacity, area) = SfxRepair.Whole(allowed, null, 8, (side == "left", side == "top", side == "right", side == "bottom"));

        using (opacity)
        {
            Assert.Equal(40 * 60, area);
            // 네 끝의 가운데 (행, 열)
            foreach (var (name, y, x) in new[] { ("left", 20, 0), ("top", 0, 30), ("right", 20, 59), ("bottom", 39, 30) })
                if (name == side) Assert.Equal(255, opacity.At<byte>(y, x));
                else Assert.InRange(opacity.At<byte>(y, x), 1, 63);
        }
    }

    [Theory]
    [InlineData(true)]    // 쪽 왼쪽 위 귀퉁이
    [InlineData(false)]   // 쪽 오른쪽 아래 귀퉁이
    public async Task EraseOne_ForcedCropAtThePageCorner_OpaqueUpToThePageEdges(bool topLeft)
    {
        // 쪽 끝에 닿은 조각을 맞지 않아도 넣으면 그 끝들은 부드럽게 안 함 — 쪽 안쪽의 넣을 자리 끝은 그대로 부드럽게
        using var page = Inked();
        var box = topLeft ? new SfxBox(0, 0, 300, 250) : new SfxBox(700, 750, 300, 250);
        var plan = SfxCodexEraseStage.PlanFor(box, W, H)!;
        var w = plan.Window;
        // 글자 자리는 지울 네모를 쪽 안쪽 두 변으로 넓혀 그 띠를 맞출 둘레로 둠 — 어둡게 한 답은 안 맞지만 둘레 오차가 한도 안
        var zone = topLeft ? new Rect(w.X, w.Y, w.Width + 16, w.Height + 16) : new Rect(w.X - 16, w.Y - 16, w.Width + 16, w.Height + 16);
        using var hidden = new Mat(H, W, MatType.CV_8UC1, Scalar.All(255));
        hidden.Rectangle(zone, Scalar.All(0), -1);
        using var clean = Clean();
        using var cut = new Mat(clean, plan.Crop).Clone();
        Cv2.Subtract(cut, Scalar.All(40), cut);
        var answer = Png(cut);

        using var piece = await SfxCodexEraseStage.EraseOneAsync(new Fake((_, _) => answer), page, null, hidden, box, "ドン", [], default, zone: plan.Crop, placeUnfitted: true);

        Assert.True(piece.Forced);
        byte At(int x, int y) => piece.Bgra.At<Vec4b>(y - plan.Crop.Y, x - plan.Crop.X).Item3;
        int midX = w.X + w.Width / 2, midY = w.Y + w.Height / 2;
        // 쪽 끝 두 쪽은 끝 줄까지 불투명, 쪽 안쪽 두 쪽은 넣을 자리(= 지울 네모)의 끝 줄이 거의 투명
        var (edgeX, edgeY, innerX, innerY) = topLeft ? (w.X, w.Y, w.Right - 1, w.Bottom - 1) : (w.Right - 1, w.Bottom - 1, w.X, w.Y);
        Assert.Equal((topLeft, topLeft, !topLeft, !topLeft), (plan.Crop.X == 0, plan.Crop.Y == 0, plan.Crop.Right == W, plan.Crop.Bottom == H));
        Assert.Equal((255, 255), (At(edgeX, midY), At(midX, edgeY)));
        Assert.InRange(At(innerX, midY), 1, 63);
        Assert.InRange(At(midX, innerY), 1, 63);
    }
}
