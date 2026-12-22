using OpenCvSharp;

namespace NekoManga.Core.Codex;

/// <summary>받은 지우기 답의 틀 고르기 — 조각 크기로 늘린 답이 안 맞고 꼴이 다르면 가운데·맞춘 자리를 잘라 봄 (Carrot codexRepairFraming·codexRepairComposite의 registerRepairFrame)</summary>
/// <remarks>늘리고 줄이는 방식은 우리 것 그대로(늘릴 때 Lanczos4·줄일 때 Area)</remarks>
internal static class SfxRepairFrames
{
    /// <summary>답의 꼴(비율)이 조각과 다르다고 볼 로그 차</summary>
    internal const double AspectSlack = 0.025;

    /// <summary>읽은 답 (BGR + 알파, 알파 없으면 다 불투명)</summary>
    internal sealed record Answer(Mat Bgr, Mat? Alpha) : IDisposable
    {
        public void Dispose() { Bgr.Dispose(); Alpha?.Dispose(); }
    }

    /// <summary>본 틀 하나 (본 차례대로 쌓임)</summary>
    /// <param name="CropBounds">잘라 쓴 답의 자리, 통째면 null</param>
    internal sealed record FrameTry(string Framing, Rect? CropBounds, SfxRepairAlign.Registration Registration);

    /// <summary>맞춘 틀</summary>
    /// <param name="Image">조각 크기의 틀 (BGR)</param>
    /// <param name="Alpha">그 알파 (8UC1), 다 불투명하면 null</param>
    /// <param name="AlignmentMask">맞출 때 뺀 자리 — 바뀐 자리를 작은 원판으로 넓힘 (8UC1)</param>
    /// <param name="Framing">resize(통째로 늘림)·center-crop·matched-crop</param>
    /// <param name="CropBounds">잘라 쓴 답의 자리, 통째면 null</param>
    /// <param name="AspectMismatch">답의 꼴이 조각과 다름</param>
    /// <param name="Tried">본 틀 전부 (본 차례대로, 고른 틀까지)</param>
    internal sealed record Fit(Mat Image, Mat? Alpha, Mat AlignmentMask, SfxRepairAlign.Registration Registration, string Framing, Rect? CropBounds, bool AspectMismatch,
        IReadOnlyList<FrameTry> Tried) : IDisposable
    {
        public void Dispose() { Image.Dispose(); Alpha?.Dispose(); AlignmentMask.Dispose(); }
    }

    /// <summary>두 크기의 꼴(비율)이 로그로 <see cref="AspectSlack"/> 넘게 다른지</summary>
    internal static bool AspectDiffers(Size answer, Size crop) => Math.Abs(Math.Log((double)answer.Width / answer.Height / ((double)crop.Width / crop.Height))) > AspectSlack;

    /// <summary>받은 바이트를 읽음 — 색은 늘 8비트 BGR, 알파는 하나라도 255가 아닐 때만</summary>
    /// <returns>읽은 답, 못 읽으면 null</returns>
    internal static Answer? Decode(byte[] raw)
    {
        var bgr = Cv2.ImDecode(raw, ImreadModes.Color);
        if (bgr.Empty())
        {
            bgr.Dispose();
            return null;
        }
        Mat? alpha = null;
        try
        {
            using (var any = Cv2.ImDecode(raw, ImreadModes.Unchanged))
                if (any.Channels() == 4 && any.Size() == bgr.Size())
                {
                    alpha = new Mat();
                    Cv2.ExtractChannel(any, alpha, 3);
                    if (alpha.Depth() != MatType.CV_8U) alpha.ConvertTo(alpha, MatType.CV_8U, 1.0 / 257);
                    Cv2.MinMaxLoc(alpha, out double least, out _);
                    if (least >= 255)
                    {
                        alpha.Dispose();
                        alpha = null;
                    }
                }
            return new Answer(bgr, alpha);
        }
        catch
        {
            bgr.Dispose();
            alpha?.Dispose();
            throw;
        }
    }

    /// <summary>답을 조각에 맞춤 — 통째로 늘린 틀부터, 꼴이 다르고 안 맞으면 자른 틀을 차례로 보고 처음 맞는 것을 씀</summary>
    /// <param name="sent">보낸 조각 (BGR)</param>
    /// <param name="erase">지울 네모 (조각 자리)</param>
    /// <param name="permission">바꿔도 되는 자리 (8UC1, 조각 크기)</param>
    /// <param name="unknown">근거로 안 쓸 자리 (8UC1, 조각 크기, 0 아니면 뺌), 없으면 null</param>
    /// <param name="closest">아무 틀도 안 맞을 때 통째로 늘린 틀 대신 맞춘 뒤 둘레 오차가 가장 작은 틀을 돌려줄지 (맞지 않아도 넣을 때)</param>
    /// <returns>맞춘 틀 — 아무것도 안 맞으면 통째로 늘린 틀, closest면 둘레 오차가 가장 작은 틀 (호출자가 해제)</returns>
    internal static Fit Register(Mat sent, Answer answer, Rect erase, Mat permission, Mat? unknown = null, bool closest = false)
    {
        var whole = new Rect(0, 0, answer.Bgr.Width, answer.Bgr.Height);
        bool aspectMismatch = AspectDiffers(whole.Size, sent.Size());
        var kept = Frame(sent, answer, whole, null, "resize", erase, permission, unknown);
        var tried = new List<FrameTry> { new("resize", null, kept.Registration) };
        try
        {
            if (aspectMismatch && !kept.Registration.Accepted)
                foreach (var (bounds, framing) in Crops(answer, sent, permission, unknown))
                {
                    var next = Frame(sent, answer, bounds, bounds, framing, erase, permission, unknown);
                    tried.Add(new FrameTry(framing, bounds, next.Registration));
                    // 맞은 틀은 바로 씀, 안 맞으면 둘레 오차가 더 작을 때만 바꿔 둠 (넣기로 했을 때)
                    bool take = next.Registration.Accepted || (closest && next.Registration.ContextErrorAfter < kept.Registration.ContextErrorAfter);
                    if (!take)
                    {
                        next.Dispose();
                        continue;
                    }
                    kept.Dispose();
                    kept = next;
                    if (kept.Registration.Accepted) break;
                }
            return kept with { AspectMismatch = aspectMismatch, Tried = tried };
        }
        catch
        {
            kept.Dispose();
            throw;
        }
    }

    /// <summary>답의 한 자리를 조각 크기로 늘려 맞춘 틀 (꼴 다름·본 틀은 비워 둠)</summary>
    /// <param name="bounds">답에서 쓸 자리</param>
    /// <param name="cropBounds">잘라 쓴 자리, 통째면 null</param>
    private static Fit Frame(Mat sent, Answer answer, Rect bounds, Rect? cropBounds, string framing, Rect erase, Mat permission, Mat? unknown)
    {
        var (image, alpha) = Resized(answer, bounds, sent.Size());
        try
        {
            var (mask, registration) = Align(sent, image, alpha, erase, permission, unknown);
            return new Fit(image, alpha, mask, registration, framing, cropBounds, false, []);
        }
        catch
        {
            image.Dispose();
            alpha?.Dispose();
            throw;
        }
    }

    /// <summary>틀 하나를 맞춤 — 바뀐 자리(조금 넓힘)를 빼고 둘레로 맞춤</summary>
    private static (Mat Mask, SfxRepairAlign.Registration Registration) Align(Mat sent, Mat image, Mat? alpha, Rect erase, Mat permission, Mat? unknown)
    {
        using var seed = SfxRepair.Seed(sent, image, permission, unknown);
        var mask = DilateDisk(seed, 3);
        try { return (mask, SfxRepairAlign.Register(sent, image, alpha, erase, mask, unknown)); }
        catch
        {
            mask.Dispose();
            throw;
        }
    }

    /// <summary>답의 한 자리를 조각 크기로 (줄일 때 Area·늘릴 때 Lanczos4)</summary>
    private static (Mat Bgr, Mat? Alpha) Resized(Answer answer, Rect bounds, Size size)
    {
        var flag = bounds.Width > size.Width ? InterpolationFlags.Area : InterpolationFlags.Lanczos4;
        var bgr = new Mat();
        Mat? alpha = null;
        try
        {
            using (var part = new Mat(answer.Bgr, bounds)) Cv2.Resize(part, bgr, size, 0, 0, flag);
            if (answer.Alpha == null) return (bgr, null);
            alpha = new Mat();
            using (var part = new Mat(answer.Alpha, bounds)) Cv2.Resize(part, alpha, size, 0, 0, flag);
            return (bgr, alpha);
        }
        catch
        {
            bgr.Dispose();
            alpha?.Dispose();
            throw;
        }
    }

    /// <summary>꼴이 다른 답에서 잘라 볼 자리 — 가운데, 그다음 안 바뀐 픽셀로 맞춘 자리 (꼴이 같으면 없음, 앞이 맞으면 뒤는 안 셈)</summary>
    private static IEnumerable<(Rect Bounds, string Framing)> Crops(Answer answer, Mat sent, Mat permission, Mat? unknown)
    {
        int w = sent.Width, h = sent.Height, gw = answer.Bgr.Width, gh = answer.Bgr.Height;
        double scale = Math.Min((double)gw / w, (double)gh / h);
        int cw = Math.Max(1, (int)SfxRepairAlign.JsRound(w * scale)), ch = Math.Max(1, (int)SfxRepairAlign.JsRound(h * scale));
        bool horizontal = gw > cw;
        int slack = horizontal ? gw - cw : gh - ch;
        int center = slack / 2;
        var centered = new Rect(horizontal ? center : 0, horizontal ? 0 : center, cw, ch);
        yield return (centered, "center-crop");
        if (MatchCropBounds(sent, permission, unknown, answer, centered, horizontal) is { } matched) yield return (matched, "matched-crop");
    }

    /// <summary>답이 늘어난 쪽으로 자리·폭을 훑어 안 바뀐 원본 픽셀과 가장 닮은 자리 (Carrot matchCropBounds)</summary>
    /// <returns>맞춘 자리, 표본이 모자라거나 오차가 크거나 멀리 떨어진 다른 자리도 비슷하거나 가운데와 같으면 null</returns>
    private static Rect? MatchCropBounds(Mat sent, Mat permission, Mat? unknown, Answer answer, Rect centered, bool horizontal)
    {
        int sw = sent.Width, sh = sent.Height, gw = answer.Bgr.Width, gh = answer.Bgr.Height;
        var source = SfxRepairAlign.Bytes(sent);
        var allowed = SfxRepairAlign.Bytes(permission);
        var hidden = unknown == null ? null : SfxRepairAlign.Bytes(unknown);
        var generated = SfxRepairAlign.Bytes(answer.Bgr);
        var alpha = answer.Alpha == null ? null : SfxRepairAlign.Bytes(answer.Alpha);
        int extent = horizontal ? gw : gh, proportional = horizontal ? centered.Width : centered.Height, stride = horizontal ? 1 : gw;
        // 그림이 늘어난 쪽으로 조금 늘거나 줄었을 수도 있음 — 맞추기를 다 돌리지 않고 폭 몇 가지만 견줌
        var spans = new List<int>();
        foreach (double factor in new[] { 1, 0.96, 1.04, 0.92, 1.08 })
        {
            int span = Math.Min(extent, Math.Max(1, (int)SfxRepairAlign.JsRound(proportional * factor)));
            if (!spans.Contains(span)) spans.Add(span);
        }
        var fits = new List<(int Span, double[] Errors)>();
        (double Error, int Offset, int Span) best = (double.PositiveInfinity, 0, proportional);
        foreach (int span in spans)
        {
            var samples = CropSamples(sw, sh, allowed, hidden, gw, horizontal ? span : centered.Width, horizontal ? centered.Height : span);
            if (samples.Count < 32) return null;
            var errors = new double[extent - span + 1];
            for (int offset = 0; offset < errors.Length; offset++)
            {
                double error = CropError(samples, source, generated, alpha, offset * stride);
                errors[offset] = error;
                if (error < best.Error) best = (error, offset, span);
            }
            fits.Add((span, errors));
        }
        // 되풀이된 칸·빈 종이는 어느 자리를 붙일지 못 정함
        int end = best.Offset + best.Span;
        double neighborhood = best.Span * Math.Max(3.0 / (horizontal ? sw : sh), 0.05);
        double competing = best.Error + Math.Max(1, best.Error * 0.1);
        if (best.Error > 0.06 * 255 || fits.Any(f => Competes(f.Errors, f.Span, best.Offset, end, neighborhood, competing))) return null;
        if (best.Span == proportional && best.Offset == (horizontal ? centered.X : centered.Y)) return null;
        return horizontal ? new Rect(best.Offset, centered.Y, best.Span, centered.Height) : new Rect(centered.X, best.Offset, centered.Width, best.Span);
    }

    /// <summary>가장 좋은 자리에서 멀리 떨어졌는데 오차가 비슷한 자리가 있는지</summary>
    private static bool Competes(double[] errors, int span, int bestOffset, int end, double neighborhood, double competing)
    {
        for (int offset = 0; offset < errors.Length; offset++)
            if (Math.Max(Math.Abs(offset - bestOffset), Math.Abs(offset + span - end)) > neighborhood && errors[offset] <= competing) return true;
        return false;
    }

    /// <summary>바꿔도 되는 자리·모르는 자리 밖의 원본 픽셀만 자리 근거로 씀 — 어긋난 격자로 뽑아 답의 자른 자리 좌표(밀기 전)에 짝지음</summary>
    /// <returns>(원본 픽셀 번호, 답 픽셀 번호)</returns>
    private static List<(int From, int To)> CropSamples(int sw, int sh, byte[] permission, byte[]? hidden, int generatedWidth, int cropW, int cropH)
    {
        var samples = new List<(int, int)>();
        int step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(permission.Length / 1024.0)));
        for (int top = 0; top < sh; top += step)
            for (int left = 0; left < sw; left += step)
            {
                int x = Math.Min(sw - 1, left + top / step % step);
                int y = Math.Min(sh - 1, top + left / step % step);
                int at = y * sw + x;
                if (permission[at] != 0 || (hidden != null && hidden[at] != 0)) continue;
                int u = (int)Math.Floor((x + 0.5) * cropW / sw);
                int v = (int)Math.Floor((y + 0.5) * cropH / sh);
                samples.Add((at, v * generatedWidth + u));
            }
        return samples;
    }

    /// <summary>한 자리의 평균 채널 차 (0~255) — 투명한 답 픽셀은 가장 큰 차</summary>
    private static double CropError(List<(int From, int To)> samples, byte[] source, byte[] generated, byte[]? alpha, int shift)
    {
        double error = 0;
        foreach (var (from, to) in samples)
        {
            int at = to + shift;
            if (alpha != null && alpha[at] != 255)
            {
                error += 3 * 255;
                continue;
            }
            for (int c = 0; c < 3; c++) error += Math.Abs(source[from * 3 + c] - generated[at * 3 + c]);
        }
        return error / (3 * samples.Count);
    }

    /// <summary>마스크를 반지름 r 원판으로 넓힘 — 줄마다 가로로 floor(√(r² − dy²))까지 (Carrot dilateBinaryMaskDisk)</summary>
    internal static Mat DilateDisk(Mat mask, int radius)
    {
        using var kernel = new Mat(radius * 2 + 1, radius * 2 + 1, MatType.CV_8UC1, Scalar.All(0));
        for (int dy = -radius; dy <= radius; dy++)
        {
            int reach = (int)Math.Floor(Math.Sqrt(radius * radius - dy * dy));
            for (int dx = -reach; dx <= reach; dx++) kernel.Set(dy + radius, dx + radius, (byte)1);
        }
        var grown = new Mat();
        Cv2.Dilate(mask, grown, kernel, null, 1, BorderTypes.Constant, Scalar.All(0));
        return grown;
    }
}
