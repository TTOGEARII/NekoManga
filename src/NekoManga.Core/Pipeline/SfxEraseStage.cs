using NekoManga.Core.Engine;
using OpenCvSharp;
using TextDetector = NekoManga.Core.Engine.TextDetector;

namespace NekoManga.Core.Pipeline;

/// <summary>효과음 원문을 지우는 것 (내장 글자 감지 + LaMa, 시험의 대역)</summary>
public interface ISfxEraser : IDisposable
{
    /// <summary>쪽의 글자 마스크를 찾음</summary>
    /// <returns>마스크 (8UC1, 쪽 크기, 255 = 글자 — 호출자가 해제)</returns>
    Mat FindText(Mat page);

    /// <summary>마스크 자리를 둘레 그림으로 메움</summary>
    /// <param name="page">그림 (BGR, 직접 고침)</param>
    /// <param name="mask">메울 자리 (8UC1, 255 = 메울 곳)</param>
    void Fill(Mat page, Mat mask);
}

/// <summary>내장 엔진으로 지우는 것 — 글자 감지기의 마스크와 글자 지우기용 LaMa</summary>
public sealed class SfxOnnxEraser : ISfxEraser
{
    private readonly OnnxEnv _env;
    private readonly TextDetector _detector;
    private readonly LamaInpainter _lama;

    /// <exception cref="FileNotFoundException">감지기나 LaMa 모델이 없음</exception>
    public SfxOnnxEraser(AppSettings s)
    {
        _env = new OnnxEnv(s);
        _detector = new TextDetector(_env);
        _lama = new LamaInpainter(_env, unfusedOnGpu: true);
        if (_detector.IsReady && _lama.IsReady) return;
        _env.Dispose();
        throw new FileNotFoundException(Loc.T("내장 엔진 모델이 없다냥. 설정 → 구성요소에서 설치해 줘냥."));
    }

    public Mat FindText(Mat page) => _detector.Detect(page).TextMask;

    public void Fill(Mat page, Mat mask) => _lama.Inpaint(page, mask);

    public void Dispose() => _env.Dispose();
}

/// <summary>상자 하나의 원문을 지운 조각 (파일·기록에 쓰기 전)</summary>
/// <param name="Bgra">지운 그림 + 바꾼 자리만 불투명 (BGRA, <paramref name="At"/> 크기)</param>
/// <param name="At">조각이 놓일 식자 전 원고의 픽셀 자리</param>
internal sealed record ErasedPiece(Mat Bgra, Rect At) : IDisposable
{
    /// <summary>원본과 맞지 않은 채 가장 덜 틀린 틀로 붙인 조각인지 (글자 자리 제목을 맞지 않아도 넣기로 했을 때)</summary>
    internal bool Forced { get; init; }

    /// <summary>맞지 않은 채 붙인 조각이 고른 틀의 맞춘 뒤 둘레 오차 — 맞게 붙인 조각은 안 채움 (이음새 경고를 낼지의 근거)</summary>
    internal double ContextError { get; init; }

    public void Dispose() => Bgra.Dispose();

    /// <summary>BGR 그림과 불투명도를 합쳐 조각을 지음</summary>
    /// <param name="bgr">조각의 그림 (BGR)</param>
    /// <param name="alpha">붙일 세기 (8UC1, bgr과 같은 크기)</param>
    /// <param name="at">조각이 놓일 쪽의 자리</param>
    /// <param name="forced">원본과 맞지 않은 채 붙인 조각인지</param>
    /// <param name="contextError">맞지 않은 채 붙인 조각이 고른 틀의 맞춘 뒤 둘레 오차</param>
    internal static ErasedPiece Of(Mat bgr, Mat alpha, Rect at, bool forced = false, double contextError = 0)
    {
        var piece = new Mat();
        var channels = bgr.Split();
        try { Cv2.Merge([channels[0], channels[1], channels[2], alpha], piece); }
        catch
        {
            piece.Dispose();
            throw;
        }
        finally { foreach (var c in channels) c.Dispose(); }
        return new ErasedPiece(piece, at) { Forced = forced, ContextError = contextError };
    }
}

/// <summary>효과음 원문 지우기 — 번역한 블록 자리의 글자만 메워 지운 조각으로 남김 (Carrot maybeInpaintTranslatedSoundEffectBlocks의 기본 지우기)</summary>
/// <remarks>식자 전 원고는 안 고침 (조각은 식자 때 얹음). 실패는 경고만 — 번역 블록은 그대로</remarks>
internal static class SfxEraseStage
{
    /// <summary>블록 상자에 든 글자 픽셀이 이보다 적으면 못 찾은 것</summary>
    internal const int MinTextPixels = 16;

    /// <summary>한 쪽의 블록들 자리를 지워 조각과 기록을 씀</summary>
    /// <param name="blocks">이번 실행이 만든 블록</param>
    /// <param name="warnings">경고를 더할 곳</param>
    /// <returns>조각을 하나라도 썼으면 true</returns>
    /// <exception cref="OperationCanceledException">멈춤</exception>
    internal static bool ErasePage(ISfxEraser eraser, string outPath, string source, IReadOnlyList<SfxBlock> blocks, List<string> warnings, CancellationToken ct)
    {
        string name = Path.GetFileName(source);
        try
        {
            var letter = LetterSidecar.Load(outPath) ?? throw new FileNotFoundException(Loc.T("식자 정보나 식자 전 원고가 없다냥."));
            using var page = ImgIo.Read(letter.BasePath, ImreadModes.Color);
            if (page.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(letter.BasePath)}"));
            int w = page.Width, h = page.Height;
            using var text = eraser.FindText(page);
            ct.ThrowIfCancellationRequested();
            CheckTextShape(text, page);
            using var mask = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
            var found = new List<(SfxBlock Block, Rect At)>();
            foreach (var b in blocks)
            {
                // 상자를 조금 넓혀 그 안의 글자만 (가장자리에 걸친 획까지)
                if (Around(b.Box, w, h) is not { } at) continue;
                if (!AddText(text, at, [], mask))
                {
                    warnings.Add(Loc.F($"{name}: 효과음 {b.Id}의 원문 글자를 못 찾아 그대로 뒀다냥 — 번역 블록은 그대로다냥."));
                    continue;
                }
                found.Add((b, at));
            }
            if (found.Count == 0) return false;
            using var erased = page.Clone();
            eraser.Fill(erased, mask);
            ct.ThrowIfCancellationRequested();

            var files = SfxFiles.ForOut(outPath);
            var patches = new List<SfxErasePatch>();
            foreach (var (b, at) in found)
            {
                using var piece = PieceOf(erased, mask, at);
                if (!ImgIo.Write(files.Erase(b.Id), piece.Bgra)) throw new IOException(Loc.F($"지운 조각을 저장하지 못했다냥: {Path.GetFileName(files.Erase(b.Id))}"));
                patches.Add(new SfxErasePatch(b.Id, at.X, at.Y, at.Width, at.Height, w, h));
            }
            var record = SfxSidecar.Load(outPath, source) ?? throw new InvalidDataException(Loc.F($"{name}: 효과음 기록을 찾지 못했다냥."));
            var ids = patches.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            SfxSidecar.Write(outPath, record with { ErasePatches = [.. record.ErasePatches.Where(p => !ids.Contains(p.Id)), .. patches] });
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            warnings.Add(Loc.F($"{name}: 효과음 원문을 지우지 못했다냥 — 번역 블록은 그대로다냥: {ex.Message}"));
            return false;
        }
    }

    /// <summary>상자 하나의 원문 글자를 지운 조각을 만듦 (파일·기록은 안 건드림)</summary>
    /// <param name="baseBgr">식자 전 원고 (BGR, 안 고침)</param>
    /// <param name="box">지울 원문의 상자</param>
    /// <param name="keep">건드리지 않을 다른 상자 (다른 효과음·글) — 2px 넓혀 지울 자리에서 뺌</param>
    /// <returns>조각 (호출자가 해제), 상자가 쪽 밖이거나 지울 글자가 모자라면 null</returns>
    /// <exception cref="InvalidDataException">글자 마스크의 꼴이 쪽과 다름</exception>
    internal static ErasedPiece? EraseOne(ISfxEraser eraser, Mat baseBgr, SfxBox box, IReadOnlyList<SfxBox> keep)
    {
        if (Around(box, baseBgr.Width, baseBgr.Height) is not { } at) return null;
        using var text = eraser.FindText(baseBgr);
        CheckTextShape(text, baseBgr);
        using var mask = new Mat(baseBgr.Rows, baseBgr.Cols, MatType.CV_8UC1, Scalar.All(0));
        if (!AddText(text, at, keep, mask)) return null;
        using var erased = baseBgr.Clone();
        eraser.Fill(erased, mask);
        return PieceOf(erased, mask, at);
    }

    /// <summary>글자 마스크가 쪽과 같은 꼴(크기·8UC1)인지 봄</summary>
    /// <exception cref="InvalidDataException">꼴이 다름</exception>
    private static void CheckTextShape(Mat text, Mat page)
    {
        if (text.Size() != page.Size() || text.Type() != MatType.CV_8UC1) throw new InvalidDataException(Loc.T("글자 마스크의 꼴이 쪽과 다르다냥."));
    }

    /// <summary>상자 둘레의 글자 픽셀을 불려 마스크에 더함 (곁 상자 자리는 뺌)</summary>
    /// <param name="text">쪽의 글자 마스크</param>
    /// <param name="at">상자 둘레 (쪽 자리)</param>
    /// <param name="keep">건드리지 않을 곁 상자</param>
    /// <param name="mask">더할 마스크 (쪽 크기)</param>
    /// <returns>글자가 모자라 못 더했으면 false (마스크는 안 고침)</returns>
    private static bool AddText(Mat text, Rect at, IReadOnlyList<SfxBox> keep, Mat mask)
    {
        using var grow = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(3, 3));
        using var view = new Mat(text, at);
        using var part = view.Clone();
        Cv2.Dilate(part, part, grow, iterations: 2);
        foreach (var other in keep)
        {
            var kept = SfxCodexEraseStage.KeepRect(other, text.Width, text.Height) & at;
            if (kept.Width > 0 && kept.Height > 0) part.Rectangle(new Rect(kept.X - at.X, kept.Y - at.Y, kept.Width, kept.Height), Scalar.All(0), -1);
        }
        if (Cv2.CountNonZero(part) < MinTextPixels) return false;
        using var slot = new Mat(mask, at);
        Cv2.BitwiseOr(slot, part, slot);
        return true;
    }

    /// <summary>조각 = 메운 그림의 그 자리, 마스크 자리만 불투명</summary>
    private static ErasedPiece PieceOf(Mat erased, Mat mask, Rect at)
    {
        using var bgr = new Mat(erased, at);
        using var alpha = new Mat(mask, at);
        return ErasedPiece.Of(bgr, alpha, at);
    }

    /// <summary>블록 상자를 조금 넓힌 쪽 안의 자리 (여백 = 짧은 변의 8%, 6px 이상)</summary>
    /// <returns>자리, 쪽 밖이면 null</returns>
    private static Rect? Around(SfxBox box, int w, int h)
    {
        if (box.ToPixels(w, h) is not { } r) return null;
        int margin = Math.Max(6, (int)Math.Round(Math.Min(r.Width, r.Height) * 0.08));
        long x1 = Math.Max(0L, (long)r.X - margin), y1 = Math.Max(0L, (long)r.Y - margin);
        long x2 = Math.Min(w, (long)r.X + r.Width + margin), y2 = Math.Min(h, (long)r.Y + r.Height + margin);
        return x2 > x1 && y2 > y1 ? new Rect((int)x1, (int)y1, (int)(x2 - x1), (int)(y2 - y1)) : null;
    }
}
