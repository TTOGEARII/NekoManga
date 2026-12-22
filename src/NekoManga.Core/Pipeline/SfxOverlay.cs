using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>한 쪽의 효과음·글(제목·그림 속 글) — 지운 조각과 결과 블록의 생성 그림·글꼴로 그린 글 (base 좌표로 옮겨 쪽 안쪽만 잘라 둔 것)</summary>
/// <remarks>둘은 따로 얹음 (조각은 쪽 단위, 그림은 블록 단위), 효과음과 글을 합치면 둘 다 효과음 다음에 글. 조각은 만들 때의 base 크기가 다르면 비율로 옮기고,
/// 그림은 켜져 있고 만들 때의 원문·번역이 지금 블록과 같을 때만 블록 상자를 꽉 채워 늘림 (Carrot과 같음), 쓸 그림이 없는 블록은 번역 글을 글꼴로 그림 (<see cref="SfxText"/>). 쪽 밖으로 나간 부분은 잘라 버림</remarks>
public sealed class SfxOverlay : IDisposable
{
    private readonly List<(Mat Piece, Point At)> _patches = [], _layers = [];

    /// <summary>얹을 조각·그림 수</summary>
    public int Count => _patches.Count + _layers.Count;

    private SfxOverlay() { }

    /// <summary>결과 파일 옆의 효과음·글 기록을 읽어 합친 얹을 것을 지음 (결과 창이 쪽을 읽을 때)</summary>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="rawBase">식자 전 원고 (BGR, 조각·손질 없음)</param>
    /// <returns>얹을 것 (호출자가 해제), 두 기록이 다 없거나 남의 것·깨짐·꺼짐이거나 얹을 것이 없으면 null</returns>
    /// <param name="font">글꼴로 그리는 블록의 글꼴, 없으면 기본</param>
    /// <exception cref="IOException">기록·그림이 끝내 쥐여 있음, 글 그림은 잠금 아닌 까닭으로 못 읽음도</exception>
    public static SfxOverlay? ForPage(string outPath, string source, Mat rawBase, string? font = null)
    {
        SfxSidecar? record;
        try { record = SfxSidecar.Load(outPath, source); }
        catch (InvalidDataException) { record = null; }   // 깨진 기록은 그리는 길에선 없는 셈 (글 기록은 따로 봄)
        return WithText(Load(SfxFiles.ForOut(outPath), record, rawBase, font), SfxFiles.ForOut(outPath, TextSidecar.FilesKind), source, rawBase, font);
    }

    /// <summary>효과음 기록의 지운 조각·생성 그림을 읽음</summary>
    /// <param name="files">이 쪽의 효과음 파일 자리</param>
    /// <param name="record">이 쪽의 효과음 기록 (주인은 부르는 쪽이 봄), 없으면 null</param>
    /// <param name="rawBase">조각·손질을 얹기 전 base (BGR)</param>
    /// <returns>얹을 것 (호출자가 해제), 하나도 없으면 null</returns>
    /// <exception cref="IOException">조각·그림 파일이 끝내 쥐여 있음</exception>
    internal static SfxOverlay? Load(SfxFiles files, SfxSidecar? record, Mat rawBase, string? font = null) =>
        Load(files, record, rawBase, RetouchSidecar.LockRetries, RetouchSidecar.LockWaitMs, font);

    /// <summary>효과음 기록의 지운 조각·생성 그림을 읽음 (쥐인 파일은 잠깐 기다렸다 다시 읽음)</summary>
    /// <param name="retries">쥐여 있을 때 다시 읽어 볼 횟수</param>
    /// <param name="waitMs">다시 읽기 전에 쉬는 시간</param>
    internal static SfxOverlay? Load(SfxFiles files, SfxSidecar? record, Mat rawBase, int retries, int waitMs, string? font = null)
    {
        // 기록이 없거나 꺼진 쪽은 안 얹음
        if (record == null || record.Off) return null;
        return Build(files, record.ErasePatches, record.Blocks, rawBase, retries, waitMs, font);
    }

    /// <summary>글 기록(제목·그림 속 글)의 지운 조각·생성 그림을 읽음 — 효과음과 같은 규칙</summary>
    /// <param name="files">이 쪽의 글 파일 자리 (Kind "text")</param>
    /// <param name="record">이 쪽의 글 기록 (주인은 부르는 쪽이 봄), 없으면 null</param>
    /// <param name="rawBase">조각·손질을 얹기 전 base (BGR)</param>
    /// <param name="font">글꼴로 그리는 블록의 글꼴, 없으면 기본</param>
    /// <returns>얹을 것 (호출자가 해제), 기록이 없거나 꺼졌거나 하나도 없으면 null</returns>
    /// <exception cref="IOException">조각·그림 파일이 끝내 쥐여 있거나 잠금 아닌 까닭으로 못 읽음</exception>
    internal static SfxOverlay? LoadText(SfxFiles files, TextSidecar? record, Mat rawBase, string? font = null)
    {
        // 기록이 없거나 꺼진 쪽(번역본 가져오기)은 안 얹음
        if (record == null || record.Off) return null;
        return Build(files, record.ErasePatches, record.Blocks, rawBase, RetouchSidecar.LockRetries, RetouchSidecar.LockWaitMs, font);
    }

    /// <summary>지운 조각·결과 블록을 얹을 조각·그림으로 지음 (효과음·글이 같이 씀)</summary>
    /// <param name="files">이 쪽의 그 종류 파일 자리</param>
    /// <param name="patches">지운 조각 (쌓인 차례)</param>
    /// <param name="blocks">결과 블록 (기록 차례)</param>
    /// <param name="rawBase">조각·손질을 얹기 전 base (BGR)</param>
    /// <param name="retries">쥐여 있을 때 다시 읽어 볼 횟수</param>
    /// <param name="waitMs">다시 읽기 전에 쉬는 시간</param>
    /// <param name="font">글꼴로 그리는 블록의 글꼴, 없으면 기본</param>
    /// <returns>얹을 것 (호출자가 해제), 하나도 없으면 null</returns>
    /// <exception cref="IOException">조각·그림 파일이 끝내 쥐여 있음, 글 종류는 잠금 아닌 까닭으로 못 읽음도</exception>
    private static SfxOverlay? Build(SfxFiles files, IReadOnlyList<SfxErasePatch> patches, IReadOnlyList<SfxBlock> blocks, Mat rawBase, int retries, int waitMs, string? font)
    {
        // 그림이 비면 안 얹음
        if (rawBase.Empty()) return null;
        int w = rawBase.Width, h = rawBase.Height;
        bool textKind = files.Kind == TextSidecar.FilesKind;
        var o = new SfxOverlay();
        try
        {
            // 지운 조각은 쌓인 차례로, 만들 때의 base 크기가 다르면 비율로 옮김
            foreach (var p in patches)
            {
                var at = p.BaseW == w && p.BaseH == h ? new Rect(p.X, p.Y, p.W, p.H) : Scaled(p, w, h);
                if (at is not { } rect || Visible(rect, w, h) == null) continue;
                using var piece = Piece(files.Erase(p.Id), retries, waitMs, textKind);
                // 그림이 기록의 크기와 다르면 안 맞음
                if (piece == null || piece.Width != p.W || piece.Height != p.H) continue;
                o._patches.Add(Place(piece, rect, w, h));
            }
            // 생성 그림은 켜져 있고 만들 때의 글이 지금 블록과 같을 때만 (Carrot getActiveGeneratedLettering), 아니면 글꼴로 — 기록 차례대로
            foreach (var b in blocks)
            {
                if (b.Layer is not { Enabled: true } layer || layer.SourceText != b.SourceText || layer.Translation != b.Translation)
                {
                    if (SfxText.Render(b, w, h, font) is { } text) o._layers.Add(text);
                    continue;
                }
                if (b.Box.ToPixels(w, h) is not { } rect || Visible(rect, w, h) == null) continue;
                using var piece = Piece(files.Layer(b.Id), retries, waitMs, textKind);
                if (piece == null) continue;
                o._layers.Add(Place(piece, rect, w, h));
            }
        }
        catch { o.Dispose(); throw; }
        if (o.Count > 0) return o;
        o.Dispose();
        return null;
    }

    /// <summary>효과음과 글의 얹을 것을 하나로 합침 — 지운 조각·그림 모두 효과음 다음에 글</summary>
    /// <param name="sfx">효과음 얹을 것 (맡아 놓음), 없으면 null</param>
    /// <param name="text">글 얹을 것 (맡아 놓음), 없으면 null</param>
    /// <returns>합친 것 (호출자가 해제), 둘 다 없으면 null</returns>
    internal static SfxOverlay? Merge(SfxOverlay? sfx, SfxOverlay? text)
    {
        // 한쪽만 있으면 그것
        if (text == null) return sfx;
        if (sfx == null) return text;
        // 글의 조각·그림을 효과음 뒤로 옮김 (그림은 옮기기만 — 놓는 것은 합친 쪽)
        sfx._patches.AddRange(text._patches);
        sfx._layers.AddRange(text._layers);
        text._patches.Clear();
        text._layers.Clear();
        return sfx;
    }

    /// <summary>효과음 얹을 것에 이 쪽의 글 기록을 더함</summary>
    /// <param name="sfx">효과음 얹을 것 (맡아 놓음), 없으면 null</param>
    /// <param name="files">이 쪽의 글 파일 자리 (Kind "text")</param>
    /// <param name="source">원고 경로 (글 기록의 주인을 봄)</param>
    /// <param name="rawBase">조각·손질을 얹기 전 base (BGR)</param>
    /// <param name="font">글꼴로 그리는 블록의 글꼴, 없으면 기본</param>
    /// <returns>합친 것 (호출자가 해제), 둘 다 없으면 null</returns>
    /// <exception cref="IOException">글 기록·그림이 끝내 쥐여 있거나 잠금 아닌 까닭으로 못 읽음</exception>
    internal static SfxOverlay? WithText(SfxOverlay? sfx, SfxFiles files, string source, Mat rawBase, string? font)
    {
        try
        {
            TextSidecar? record;
            try { record = TextSidecar.Load(files.Json, source, RetouchSidecar.LockRetries, RetouchSidecar.LockWaitMs); }
            catch (InvalidDataException) { record = null; }   // 깨진 글 기록은 그리는 길에선 없는 셈
            return Merge(sfx, LoadText(files, record, rawBase, font));
        }
        catch { sfx?.Dispose(); throw; }
    }

    /// <summary>생성 그림과 글꼴로 그린 글만 떠 둠 (뒤에서 그리는 동안 이 쪽의 것을 놓아도 쓰게)</summary>
    /// <returns>대사 뒤에 얹을 것만 든 새 것 (호출자가 해제)</returns>
    public SfxOverlay CloneLayers()
    {
        var o = new SfxOverlay();
        foreach (var (piece, at) in _layers) o._layers.Add((piece.Clone(), at));
        return o;
    }

    /// <summary>지운 조각을 얹음 (손질 전)</summary>
    /// <param name="bgr">그릴 그림 (BGR, base 크기, 직접 고침)</param>
    public void ApplyPatches(Mat bgr)
    {
        foreach (var (piece, at) in _patches) RetouchLayer.CompositeAt(bgr, piece, at);
    }

    /// <summary>생성 그림과 글꼴로 그린 글을 얹음 (대사를 그린 뒤)</summary>
    /// <param name="bgr">그릴 그림 (BGR, base 크기, 직접 고침)</param>
    public void ApplyLayers(Mat bgr)
    {
        foreach (var (piece, at) in _layers) RetouchLayer.CompositeAt(bgr, piece, at);
    }

    /// <summary>지운 조각의 자리를 지금 base 크기의 비율로 옮김</summary>
    /// <returns>옮긴 자리, 값이 터무니없으면 null</returns>
    private static Rect? Scaled(SfxErasePatch p, int w, int h)
    {
        double sx = (double)w / p.BaseW, sy = (double)h / p.BaseH;
        double x1 = p.X * sx, y1 = p.Y * sy, x2 = ((long)p.X + p.W) * sx, y2 = ((long)p.Y + p.H) * sy;
        if (!new[] { x1, y1, x2, y2 }.All(v => double.IsFinite(v) && Math.Abs(v) <= int.MaxValue / 2)) return null;
        int l = Px(x1), t = Px(y1), r = Px(x2), b = Px(y2);
        return r > l && b > t ? new Rect(l, t, r - l, b - t) : null;
    }

    private static int Px(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);

    /// <summary>자리 가운데 쪽 안에 드는 부분 (덧셈이 넘치지 않게 long으로)</summary>
    /// <returns>쪽 안 부분, 하나도 안 들면 null</returns>
    private static Rect? Visible(Rect at, int w, int h)
    {
        long x1 = Math.Max(0L, at.X), y1 = Math.Max(0L, at.Y);
        long x2 = Math.Min(w, (long)at.X + at.Width), y2 = Math.Min(h, (long)at.Y + at.Height);
        return x2 > x1 && y2 > y1 ? new Rect((int)x1, (int)y1, (int)(x2 - x1), (int)(y2 - y1)) : null;
    }

    /// <summary>조각을 자리 크기로 늘린 것 가운데 쪽 안 부분만 지음 (상자가 커도 쪽 크기만 씀)</summary>
    /// <returns>얹을 조각과 그 왼쪽 위 (쪽 좌표)</returns>
    private static (Mat Piece, Point At) Place(Mat piece, Rect at, int w, int h)
    {
        var shown = Visible(at, w, h)!.Value;
        return (Stretch(piece, at.Size, new Rect(shown.X - at.X, shown.Y - at.Y, shown.Width, shown.Height)), shown.Location);
    }

    /// <summary>BGRA 그림을 크기에 맞춰 늘림 — 곱한 알파로 늘려 투명한 자리의 색이 가장자리로 번지지 않게</summary>
    /// <param name="bgra">그림 (BGRA)</param>
    /// <param name="size">늘릴 크기</param>
    /// <param name="part">늘린 그림 가운데 지을 부분, 없으면 전부</param>
    /// <returns>새 그림 (호출자가 해제, 부분 크기), 크기가 같으면 그 부분의 복사</returns>
    internal static unsafe Mat Stretch(Mat bgra, Size size, Rect? part = null)
    {
        var want = part ?? new Rect(0, 0, size.Width, size.Height);
        if (bgra.Width == size.Width && bgra.Height == size.Height)
        {
            using var same = new Mat(bgra, want);
            return same.Clone();
        }
        int bw = bgra.Width, bh = bgra.Height;
        using var pm = new Mat(bh, bw, MatType.CV_32FC4);
        for (int y = 0; y < bh; y++)
        {
            byte* s = (byte*)bgra.Ptr(y);
            float* d = (float*)pm.Ptr(y);
            for (int x = 0; x < bw; x++, s += 4, d += 4)
            {
                float a = s[3] / 255f;
                d[0] = s[0] * a; d[1] = s[1] * a; d[2] = s[2] * a; d[3] = s[3];
            }
        }
        // 줄이는 축은 먼저 넓이 평균으로 상자 크기까지 줄임 (점 뽑기면 가는 획이 끊김), 늘리는 축은 그대로
        int rw = Math.Min(bw, size.Width), rh = Math.Min(bh, size.Height);
        bool shrink = rw < bw || rh < bh;
        using var reduced = new Mat();
        if (shrink) Cv2.Resize(pm, reduced, new Size(rw, rh), 0, 0, InterpolationFlags.Area);
        // 늘린 그림의 (x, y)는 줄인 그림의 ((x + 0.5)·가로 비 − 0.5, …) — Cv2.Resize와 같은 짝을 부분에만
        double sx = (double)rw / size.Width, sy = (double)rh / size.Height;
        using var map = new Mat(2, 3, MatType.CV_64FC1);
        map.Set(0, 0, sx); map.Set(0, 1, 0.0); map.Set(0, 2, (want.X + 0.5) * sx - 0.5);
        map.Set(1, 0, 0.0); map.Set(1, 1, sy); map.Set(1, 2, (want.Y + 0.5) * sy - 0.5);
        using var big = new Mat();
        Cv2.WarpAffine(shrink ? reduced : pm, big, map, want.Size, InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        var dst = new Mat(want.Size, MatType.CV_8UC4);
        for (int y = 0; y < want.Height; y++)
        {
            float* s = (float*)big.Ptr(y);
            byte* d = (byte*)dst.Ptr(y);
            for (int x = 0; x < want.Width; x++, s += 4, d += 4)
            {
                float a = s[3];
                // 알파가 거의 0이면 투명 검정
                if (a < 0.5f) { d[0] = d[1] = d[2] = d[3] = 0; continue; }
                float k = 255f / a;
                d[0] = Byte(s[0] * k); d[1] = Byte(s[1] * k); d[2] = Byte(s[2] * k); d[3] = Byte(a);
            }
        }
        return dst;
    }

    private static byte Byte(float v) => (byte)Math.Clamp((int)MathF.Round(v), 0, 255);

    /// <summary>조각 그림 하나를 읽음 (쥐인 파일은 잠깐 기다렸다 다시)</summary>
    /// <param name="textKind">글(제목·그림 속 글) 종류인지 — 알림 글과 잠금 아닌 읽기 실패를 가름</param>
    /// <returns>BGRA 그림, 없거나 깨졌거나 알파가 없으면 null (효과음은 못 읽음도 null)</returns>
    /// <exception cref="IOException">끝내 쥐여 있음, 글 종류는 잠금 아닌 까닭으로 못 읽음도</exception>
    private static Mat? Piece(string path, int retries, int waitMs, bool textKind)
    {
        for (int attempt = 0; ; attempt++)
        {
            Mat m;
            try
            {
                if (!File.Exists(path)) return null;
                m = ImgIo.Read(path, ImreadModes.Unchanged);
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
            {
                // 32·33 = 공유·잠금 위반, 끝내 안 풀리면 던짐 (효과음·제목·글이 빠진 결과물로 덮지 않게)
                if (attempt >= retries)
                    throw new IOException(textKind
                        ? Loc.F($"제목·글 그림(.neko 폴더의 {Path.GetFileName(path)})을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 제목·글이 빠진 결과물로 덮지 않도록 멈췄다냥. 잠시 뒤 다시 해 줘냥.")
                        : Loc.F($"효과음 그림(.neko 폴더의 {Path.GetFileName(path)})을 다른 프로그램이 쥐고 있어 읽지 못했다냥 — 효과음이 빠진 결과물로 덮지 않도록 멈췄다냥. 잠시 뒤 다시 해 줘냥."), ex);
                Thread.Sleep(waitMs);
                continue;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }   // 그사이 지워짐은 없는 셈
            catch (Exception ex) when (textKind && ex is IOException or UnauthorizedAccessException)
            {
                // 글 종류는 클라우드 전용 파일·권한 등 잠금 아닌 읽기 실패도 던짐 (끝난 제목이 빠진 결과물로 덮지 않게)
                throw new IOException(Loc.F($"제목·글 그림(.neko 폴더의 {Path.GetFileName(path)})을 읽지 못했다냥: {ex.Message}"), ex);
            }
            catch { return null; }   // 깨짐·효과음의 못 읽음은 없는 셈
            // 깨졌거나 알파가 없으면 안 맞음
            if (m.Empty() || m.Type() != MatType.CV_8UC4)
            {
                m.Dispose();
                return null;
            }
            return m;
        }
    }

    /// <summary>쥔 조각을 놓음</summary>
    public void Dispose()
    {
        foreach (var (piece, _) in _patches) piece.Dispose();
        foreach (var (piece, _) in _layers) piece.Dispose();
        _patches.Clear();
        _layers.Clear();
    }
}
