using NekoManga.Core.Engine;

namespace NekoManga.Core.Pipeline;

/// <summary>화 전체 검수가 고친 줄 하나</summary>
/// <param name="OutPath">그 장의 결과 파일</param>
/// <param name="Index">그 장의 블록 번호</param>
/// <param name="Revised">검수가 고친 그대로의 블록 (다시 고친 글로 돌아갈 때 씀)</param>
public sealed record ReviewedLine(string OutPath, int Index, TextBlockInfo Revised)
{
    public string Source => Revised.ShownSource();
    /// <summary>고치기 전의 글</summary>
    public string Before => Revised.Prior;
    /// <summary>검수가 고친 글</summary>
    public string After => Revised.Translation;

    /// <summary>입력: 그 장의 지금 식자 정보 / 반환: 전의 글로 되돌려져 있는지</summary>
    public bool IsRestoredIn(LetterSidecar now) => Here(now) is { } b && b.Translation == Before && Before != After;

    /// <summary>그 장의 지금 식자 정보에서 이 줄의 블록 (다른 원문이 된 번호면 null)</summary>
    internal TextBlockInfo? Here(LetterSidecar now) => Index < now.Blocks.Count && now.Blocks[Index].SourceText == Revised.SourceText ? now.Blocks[Index] : null;
}

/// <summary>검수가 고친 줄을 화째로 모으고, 전의 글이나 고친 글로 바꿈</summary>
public static class ReviewedLines
{
    /// <summary>입력: 결과 파일들 (목록 차례) / 반환: 검수가 고친 줄들 (쪽 차례, 그 뒤에 내가 또 고친 줄은 뺌)</summary>
    public static IReadOnlyList<ReviewedLine> Of(IReadOnlyList<string> outPaths)
    {
        var lines = new List<ReviewedLine>();
        foreach (var path in outPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            LetterSidecar? sc = null;
            try { sc = LetterSidecar.Load(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }   // 못 읽는 장은 뺌
            if (sc == null) continue;
            for (int i = 0; i < sc.Blocks.Count; i++)
                if (sc.Blocks[i] is { Review: ReviewMark.Revised, Prior.Length: > 0 } b && b.NeedsReview()) lines.Add(new(path, i, b));
        }
        return lines;
    }

    /// <summary>줄들을 전의 글이나 고친 글로 바꾸고 그 장들을 다시 식자함 (한 장은 한 번)</summary>
    /// <remarks>글과 표시만 바꿈 (그사이 옮긴 자리·크기는 그대로). 그사이 다른 글로 고친 줄은 안 건드림</remarks>
    /// <param name="restore">true면 전의 글로, false면 검수가 고친 글로</param>
    /// <returns>바꾼 줄 수</returns>
    /// <exception cref="IOException">식자 정보를 못 읽거나 결과물을 못 씀</exception>
    public static int Put(IReadOnlyList<ReviewedLine> lines, bool restore, AppSettings s)
    {
        int changed = 0;
        foreach (var page in lines.GroupBy(l => l.OutPath, StringComparer.OrdinalIgnoreCase))
        {
            var sc = LetterSidecar.Load(page.Key) ?? throw new IOException(Loc.T("식자 정보를 다시 읽지 못했다냥"));
            var blocks = sc.Blocks.ToList();
            int here = 0;
            foreach (var line in page)
            {
                if (line.Here(sc) is not { } now || now.Translation != (restore ? line.After : line.Before)) continue;
                // 되돌리기는 결과 창과 같은 규칙, 다시 고친 글로는 글에 딸린 표시까지 검수 때 그대로
                blocks[line.Index] = restore ? ChapterReview.Restore(now) : now with
                {
                    Translation = line.Revised.Translation, Machine = line.Revised.Machine, Review = line.Revised.Review,
                    Prior = line.Revised.Prior, PriorReview = line.Revised.PriorReview, Declined = line.Revised.Declined,
                };
                here++;
            }
            if (here == 0) continue;
            (sc with { Blocks = blocks }).SaveAndRender(page.Key, s);
            changed += here;
        }
        return changed;
    }
}
