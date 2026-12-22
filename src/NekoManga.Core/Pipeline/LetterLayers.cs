using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>식자 바탕 짓기: 재는 그림(base + 손질)과 그리는 그림(base + 효과음 지운 조각 + 글 지운 조각 + 손질) — 효과음·글 생성 그림은 대사를 그린 뒤 위에 얹음</summary>
/// <remarks>풍선 재기·어두움 판정은 재는 그림으로 — 효과음·글을 내도 대사 배치가 안 바뀜. 효과음·글이 없으면 그리는 그림이 없어 전과 같음</remarks>
internal static class LetterLayers
{
    /// <summary>식자 바탕 둘을 지음</summary>
    /// <param name="baseBgr">식자 전 원고 (BGR, 직접 고침 → base + 손질 = 재는 그림)</param>
    /// <param name="retouchBgra">손질 레이어 (BGRA, base 크기), 없으면 null</param>
    /// <param name="sfx">효과음·글을 합친 것 (지운 조각만 씀 — 생성 그림은 대사 뒤에), 없으면 null</param>
    /// <returns>그리는 그림 (호출자가 해제), 효과음·글이 없으면 null</returns>
    internal static Mat? Compose(Mat baseBgr, Mat? retouchBgra, SfxOverlay? sfx)
    {
        Mat? draw = null;
        // 효과음·글이 있으면 지운 조각(효과음 → 글) → 손질 차례로 따로 그림 (생성 그림은 대사 뒤에)
        if (sfx != null)
        {
            draw = baseBgr.Clone();
            try
            {
                sfx.ApplyPatches(draw);
                if (retouchBgra != null) RetouchLayer.Composite(draw, retouchBgra);
            }
            catch { draw.Dispose(); throw; }
        }
        if (retouchBgra != null) RetouchLayer.Composite(baseBgr, retouchBgra);
        return draw;
    }

    /// <summary>식자 전 원고(<c>&lt;이름&gt;.base.png</c>) 옆의 손질·효과음·글을 얹음 (경로판 식자)</summary>
    /// <param name="basePath">식자 전 원고의 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="baseBgr">그 파일에서 읽은 그림 (BGR, 직접 고침 → 재는 그림)</param>
    /// <returns>그리는 그림과 대사 뒤에 얹을 효과음·글 (호출자가 해제), 효과음·글이 없으면 둘 다 null</returns>
    /// <param name="font">글꼴로 그리는 효과음·글 블록의 글꼴, 없으면 기본</param>
    /// <exception cref="IOException">손질·효과음·글 파일이 끝내 쥐여 있음, 글 그림은 잠금 아닌 까닭으로 못 읽음도</exception>
    internal static LetterDraw ApplyBeside(string basePath, string source, Mat baseBgr, string? font = null)
    {
        if (baseBgr.Empty() || baseBgr.Type() != MatType.CV_8UC3) return new LetterDraw(null, null);
        using var retouch = RetouchSidecar.LoadBeside(basePath, source, baseBgr.Width, baseBgr.Height);
        var sfx = SfxBeside(basePath, source, baseBgr, font);
        try { return new LetterDraw(Compose(baseBgr, retouch, sfx), sfx); }
        catch { sfx?.Dispose(); throw; }
    }

    /// <summary>base 옆의 효과음과 글을 합친 것 (깨진 기록은 저마다 없는 셈)</summary>
    /// <exception cref="IOException">기록·그림이 끝내 쥐여 있음, 글 그림은 잠금 아닌 까닭으로 못 읽음도</exception>
    private static SfxOverlay? SfxBeside(string basePath, string source, Mat baseBgr, string? font)
    {
        if (SfxFiles.Beside(basePath) is not { } files) return null;
        SfxSidecar? record;
        try { record = SfxSidecar.Load(files.Json, source, RetouchSidecar.LockRetries, RetouchSidecar.LockWaitMs); }
        catch (InvalidDataException) { record = null; }   // 깨진 기록은 그리는 길에선 없는 셈 (식자는 전과 같이, 글 기록은 따로 봄)
        return SfxOverlay.WithText(SfxOverlay.Load(files, record, baseBgr, font), files with { Kind = TextSidecar.FilesKind }, source, baseBgr, font);
    }
}

/// <summary>경로판 식자의 바탕 — 그리는 그림과 대사 뒤에 얹을 효과음·글</summary>
/// <param name="Draw">그리는 그림 (지운 조각 + 손질), 효과음·글이 없으면 null</param>
/// <param name="Sfx">대사 뒤에 얹을 생성 그림, 없으면 null</param>
internal sealed record LetterDraw(Mat? Draw, SfxOverlay? Sfx) : IDisposable
{
    /// <summary>쥔 그림을 놓음</summary>
    public void Dispose()
    {
        Draw?.Dispose();
        Sfx?.Dispose();
    }
}
