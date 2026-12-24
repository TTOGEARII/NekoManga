using NekoManga.Core.Codex;
using NekoManga.Core.Engine;
using OpenCvSharp;

namespace NekoManga.Core.Pipeline;

/// <summary>글 보내기의 넣기·되돌리기 — 한 대상을 기록·그림 파일·식자 정보·결과물에 한꺼번에 넣고, 도중에 실패하면 이번에 쓴 것을 다 되돌림</summary>
public sealed partial class TextSendRun
{
    /// <summary>되살릴 대사로 보는 상자 겹침(IoU)의 하한 (원문도 같아야 함)</summary>
    internal const double UnhideIou = 0.9;

    /// <summary>되돌린 결과의 거절 까닭 (기록에 적는 표시 — 보여 줄 때 번역)</summary>
    internal static readonly string RevertedReason = Loc.Key("되돌림");

    /// <summary>한 대상의 결과를 넣음 — 식자 정보 마련 → 그림·조각 PNG → 글 기록 → 결과물 다시 그리기, 도중에 실패하면 이번에 쓴 것을 다 되돌리고 던짐</summary>
    /// <remarks>다 넣은 뒤: 갈아 끼운 옛 그림 파일 치우기 → '원본 그대로' 복사본 치우기·주인 기록 → 겹친 효과음 후보 빼기 (뒤의 둘은 실패해도 경고만)</remarks>
    /// <param name="drawn">그린 그림, 글꼴 글이면 null</param>
    /// <param name="piece">지운 조각, 안 지웠으면 null</param>
    /// <param name="baseSize">지운 조각을 만든 식자 전 원고의 크기</param>
    /// <param name="warnings">마무리 경고를 더할 곳</param>
    /// <param name="over">결과가 덮는 상자 (0~1000 — 숨길 대사·뺄 효과음 후보를 이 상자로 봄), 보낸 상자 전체면 null</param>
    /// <exception cref="Exception">못 넣음 (쪽의 파일은 전 그대로)</exception>
    private void Commit(AppSettings s, TextSend send, TextCodexItem item, SfxImageRun.Drawn? drawn, ErasedPiece? piece, Size baseSize, List<string> warnings,
        SfxBox? over = null)
    {
        var page = send.Page;
        var spot = over ?? send.Box;
        var files = SfxFiles.ForOut(page.OutPath, TextSidecar.FilesKind);
        string id = BlockHead + send.RegionId, letterJson = LetterSidecar.JsonPathFor(page.OutPath);
        var undo = new Stack<Action>();
        string? asIs;
        try
        {
            // 기록은 넣기 바로 전에 다시 읽음 (창·다른 작업이 그사이 고쳤을 수 있음)
            var record = TextSidecar.Load(page.OutPath, page.Source) ?? throw new InvalidDataException(Loc.F($"{Path.GetFileName(page.Source)}: 제목·글 기록을 찾지 못했다냥."));
            // 식자 정보가 없던 쪽은 지금 결과 그림으로 지음 — 이번에 쓴 식자 정보·base는 되돌릴 때 지우고, 지운 낡은 .prev는 되살림
            bool hadLetter = File.Exists(letterJson);
            Keep(letterJson, undo);
            if (!hadLetter)
            {
                Keep(LetterSidecar.BasePathFor(page.OutPath), undo);
                Keep(LetterSidecar.AsidePathFor(page.OutPath), undo);
            }
            (var letter, asIs) = LetterSidecar.EnsureForLayers(page.OutPath, page.Source, s.TranslateTarget);
            if (drawn != null) Put(files.Layer(id), drawn.Png, undo);
            SfxErasePatch? patch = null;
            if (piece != null)
            {
                Put(files.Erase(id), Png(piece.Bgra, files.Erase(id)), undo);
                patch = new SfxErasePatch(id, piece.At.X, piece.At.Y, piece.At.Width, piece.At.Height, baseSize.Width, baseSize.Height);
            }
            var blocks = letter.Blocks.ToList();
            bool unhid = false;
            List<TextHiddenDialogue> stillOver = [];
            // 창에서 다시 보내면 옛 결과가 숨긴 대사를 먼저 되살려 새 상자로 다시 셈 (안 겹치게 된 대사가 숨은 채 남지 않게)
            if (send.Redo && !send.Auto)
            {
                var old = record.HiddenDialogue.Where(h => h.BlockId == id).ToList();
                blocks = Unhide(letter, old, out var matched);
                unhid = matched.Count > 0;
                // 식자 정보에서 못 찾은 옛 숨김은 새 상자가 그 자리를 여전히 덮을 때만 남김 (다음 번역이 다시 숨기게)
                stillOver = [.. old.Where(h => !matched.Contains(h) && SfxPending.Hides(spot, h.Box))];
            }
            // 창에서 보낸 것만 겹친 대사를 숨김 (지우지 않음 — 되돌리면 되살림)
            List<int> hide = send.Auto ? [] : Overlapped(blocks, letter, spot);
            var hidden = stillOver.Concat(hide.Select(i => new TextHiddenDialogue(id, DialogueBox(blocks[i], letter), blocks[i].SourceText ?? ""))).ToList();
            // 숨기거나 되살리기 전에 쪽 공통 글자 크기를 붙듦 (가운뎃값이 바뀌어 손대지 않은 풍선 크기가 바뀌지 않게) — 둘 다 없으면 식자 정보 그대로
            var shown = hide.Count == 0 && !unhid ? letter : letter.PinCommon(s) with { Blocks = [.. blocks.Select((b, i) => hide.Contains(i) ? b with { Hidden = true } : b)] };
            Keep(files.Json, undo);
            WriteText(page.OutPath, Committed(record, send, item, drawn?.Render, patch, hidden, s.TranslateTarget, over));
            shown.SaveAndRender(page.OutPath, s);
        }
        catch
        {
            // 쓴 차례의 거꾸로 되돌림 (못 되돌린 것은 남을 뿐 — 처음 오류를 던짐)
            while (undo.Count > 0)
                try { undo.Pop()(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        // 갈아 끼운 옛 결과의 그림 파일 — 이번 결과가 안 쓰면 치움
        if (drawn == null) TryDelete(files.Layer(id));
        if (piece == null) TryDelete(files.Erase(id));
        if (LetterSidecar.FinishLayers(page.OutPath, page.Source, asIs) is { } owner) warnings.Add(owner);
        DismissSfx(page, spot, warnings);
    }

    /// <summary>입력: 글 기록·보낸 것·답·그림이 놓일 상자·지운 조각·숨긴 대사·목표 언어 / 반환: 결과를 넣은 기록</summary>
    /// <remarks>블록 상자는 그림이 놓일 상자(그린 글자 자리 — 글꼴 글이면 보낸 상자)이고 보낸 상자와 다르면 원문 상자로 보낸 상자도 적음 (답의 조각 상자는 안 씀 — 로고의 일부만 돌려받아도 반쪽 그림이 되지 않게).
    /// 같은 후보의 옛 결과와 그것이 숨긴 대사 기록을 갈아 끼우고, 보낸 상자와 겹친 거절 기록은 지우고, 꺼 둔 기록은 켬. 제 언어가 없는 옛 결과에는 기록의 언어를 적음</remarks>
    /// <param name="render">그림이 놓일 상자, 글꼴 글이면 null</param>
    /// <param name="target">결과를 번역한 목표 언어 (그 결과와 기록의 언어로 적음)</param>
    /// <param name="over">결과가 덮는 상자 (일부 줄만 번역됐으면 그 줄의 상자 — 글꼴 글을 이 상자에 씀), 보낸 상자 전체면 null</param>
    private static TextSidecar Committed(TextSidecar r, TextSend send, TextCodexItem item, SfxBox? render, SfxErasePatch? patch, IReadOnlyList<TextHiddenDialogue> hidden,
        string target, SfxBox? over = null)
    {
        string id = BlockHead + send.RegionId;
        var box = render ?? over ?? send.Box;
        var block = new SfxBlock(id, send.RegionId, box, item.Source, item.Translation, render == null ? null : new SfxLayer(true, item.Source, item.Translation),
            item.TextRole, item.Confidence ?? 1, item.Direction, box == send.Box ? null : send.Box);
        var patches = r.ErasePatches.Where(p => p.Id != id).ToList();
        if (patch != null) patches.Add(patch);
        return r with
        {
            Blocks = [.. r.Blocks.Where(b => b.Id != id && b.RegionId != send.RegionId), block],
            // 제 언어가 없는 옛 결과에는 지금 기록의 언어를 적어 둠 (기록의 언어를 이번 것으로 바꿔도 그 결과의 판정이 안 바뀌게)
            ResolvedRegions = [.. r.ResolvedRegions.Where(d => d.RegionId != send.RegionId).Select(d => string.IsNullOrEmpty(d.Target) && !string.IsNullOrEmpty(r.Target) ? d with { Target = r.Target } : d),
                new TextResolved(send.RegionId, id, send.Auto, DateTime.UtcNow, target)],
            ErasePatches = patches,
            Refused = [.. r.Refused.Where(f => TextSidecar.Iou(f.Box, send.Box) < TextPending.RefusedIou)],
            HiddenDialogue = [.. r.HiddenDialogue.Where(h => h.BlockId != id), .. hidden],
            Off = false,
            Target = target,
        };
    }

    /// <summary>입력: 블록 목록·그 식자 정보·보낸 상자 / 반환: 그 상자와 겹치는 보이는 대사 블록의 차례 (효과음 블록·숨긴 것은 뺌 — SfxPending.Hides 문턱)</summary>
    private static List<int> Overlapped(IReadOnlyList<TextBlockInfo> blocks, LetterSidecar letter, SfxBox box) =>
        [.. Enumerable.Range(0, blocks.Count).Where(i => blocks[i] is { Sfx: false, Hidden: false } b && SfxPending.Hides(box, DialogueBox(b, letter)))];

    /// <summary>입력: 식자 정보·되살릴 숨긴 대사 / 반환: 그 대사를 되살린 블록 목록 (원문이 같고 상자가 거의 같은 숨긴 블록만 — 되돌리기·다시 보내기가 같이 씀)</summary>
    /// <param name="matched">되살린 블록을 찾은 숨긴 대사 (못 찾은 것은 빠짐)</param>
    private static List<TextBlockInfo> Unhide(LetterSidecar letter, IEnumerable<TextHiddenDialogue> hidden, out List<TextHiddenDialogue> matched)
    {
        var blocks = letter.Blocks.ToList();
        matched = [];
        foreach (var h in hidden)
        {
            int i = blocks.FindIndex(b => b is { Hidden: true, Sfx: false } && SameDialogue(h, b.X1, b.Y1, b.X2, b.Y2, letter.SrcW, letter.SrcH, b.SourceText));
            if (i < 0) continue;
            blocks[i] = blocks[i] with { Hidden = false };
            matched.Add(h);
        }
        return blocks;
    }

    /// <summary>입력: 대사 블록·그 식자 정보 / 반환: 블록 상자 (0~1000 — SfxPending.DialogueBoxes와 같은 셈)</summary>
    private static SfxBox DialogueBox(TextBlockInfo b, LetterSidecar letter) => DialogueBox(b.X1, b.Y1, b.X2, b.Y2, letter.SrcW, letter.SrcH);

    /// <summary>입력: 쪽 px 자리·쪽 크기 / 반환: 0~1000 상자</summary>
    private static SfxBox DialogueBox(int x1, int y1, int x2, int y2, int srcW, int srcH)
    {
        double w = Math.Max(1, srcW), h = Math.Max(1, srcH);
        return new SfxBox(x1 * 1000.0 / w, y1 * 1000.0 / h, (x2 - x1) * 1000.0 / w, (y2 - y1) * 1000.0 / h);
    }

    /// <summary>입력: 숨긴 대사·블록의 쪽 px 자리·쪽 크기·원문 / 반환: 그 숨긴 대사와 같은 블록인지 (원문이 같고 상자 겹침이 UnhideIou 이상 — 되돌리기·다시 숨기기가 같이 씀)</summary>
    internal static bool SameDialogue(TextHiddenDialogue hidden, int x1, int y1, int x2, int y2, int srcW, int srcH, string? text) =>
        text == hidden.SourceText && TextSidecar.Iou(DialogueBox(x1, y1, x2, y2, srcW, srcH), hidden.Box) >= UnhideIou;

    /// <summary>입력: 글 기록 / 반환: 결과가 아직 있는 창 보내기가 숨긴 대사, 기록이 없으면 빈 목록</summary>
    internal static IReadOnlyList<TextHiddenDialogue> StillHidden(TextSidecar? record) =>
        record == null ? [] : [.. record.HiddenDialogue.Where(h => record.Blocks.Any(b => b.Id == h.BlockId))];

    /// <summary>다시 번역한 블록 가운데 창에서 보낸 끝난 결과가 숨긴 대사를 다시 숨김 (효과음 블록은 안 봄)</summary>
    /// <param name="record">이 쪽의 글 기록 (꺼진 것도 봄), 없으면 null</param>
    /// <param name="srcW">블록 좌표의 쪽 너비</param>
    /// <returns>다시 숨긴 블록들, 숨길 것이 없으면 받은 목록 그대로</returns>
    internal static IReadOnlyList<TextBlockInfo> HideAgain(IReadOnlyList<TextBlockInfo> blocks, TextSidecar? record, int srcW, int srcH)
    {
        var hidden = StillHidden(record);
        bool Again(TextBlockInfo b) => !b.Sfx && !b.Hidden && hidden.Any(h => SameDialogue(h, b.X1, b.Y1, b.X2, b.Y2, srcW, srcH, b.SourceText));
        // 숨길 것이 없으면 그대로
        if (!blocks.Any(Again)) return blocks;
        return [.. blocks.Select(b => Again(b) ? b with { Hidden = true } : b)];
    }

    /// <summary>보낸 상자와 겹치는 안 끝난 효과음 후보를 효과음 기록의 뺀 것으로 옮김 (나중에 두 번 그려지지 않게) — 기록이 없으면 그대로, 못 하면 경고만</summary>
    private static void DismissSfx(SfxPageRef page, SfxBox box, List<string> warnings)
    {
        try
        {
            var sfx = SfxSidecar.Load(page.OutPath, page.Source);
            if (sfx == null) return;
            var gone = sfx.DismissedRegionIds.Concat(sfx.ResolvedRegions.Select(d => d.RegionId)).ToHashSet(StringComparer.Ordinal);
            var hit = SfxPending.Effective(sfx).Where(c => !gone.Contains(c.RegionId) && SfxPending.Hides(c.Box, box)).Select(c => c.RegionId).ToList();
            if (hit.Count == 0) return;
            SfxSidecar.Write(page.OutPath, sfx with { DismissedRegionIds = [.. sfx.DismissedRegionIds, .. hit] });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            warnings.Add(Loc.F($"{Path.GetFileName(page.Source)}: 겹친 효과음 후보를 빼지 못했다냥 — 효과음 창에서 빼 줘냥: {ex.Message}"));
        }
    }

    /// <summary>끝난 제목·그림 속 글을 원문으로 되돌림 — 결과(블록·끝남·지운 조각·그림 파일)를 빼고, 그 결과가 숨긴 대사를 되살리고, 그 상자를 거절로 남겨 다음 작업부터 자동에서 뺌</summary>
    /// <remarks>기록을 쓰고 결과물을 다시 그림 — 다시 그리지 못하면 기록을 전으로 되돌리고 던짐. 그림 파일은 다 된 뒤에 지움</remarks>
    /// <param name="regionId">되돌릴 후보 id</param>
    /// <exception cref="InvalidOperationException">기록·결과가 없음, 식자 정보가 다른 원고의 것</exception>
    /// <exception cref="FileNotFoundException">식자 정보·식자 전 원고가 없음</exception>
    /// <exception cref="IOException">기록·결과물을 못 읽거나 못 씀 (기록은 전 그대로)</exception>
    /// <exception cref="InvalidDataException">기록이 깨짐</exception>
    public static void Revert(string outPath, string source, string regionId, AppSettings s)
    {
        string name = Path.GetFileName(source);
        var record = TextSidecar.Load(outPath, source) ?? throw new InvalidOperationException(Loc.F($"{name}: 제목·글 기록을 찾지 못했다냥."));
        string id = record.ResolvedRegions.LastOrDefault(d => d.RegionId == regionId)?.BlockId ?? BlockHead + regionId;
        var block = record.Blocks.FirstOrDefault(b => b.Id == id) ?? throw new InvalidOperationException(Loc.F($"{name}: 되돌릴 결과가 없다냥."));
        var letter = LetterSidecar.Load(outPath) ?? throw new FileNotFoundException(Loc.T("식자 정보나 식자 전 원고가 없다냥."));
        if (!letter.BelongsTo(source)) throw new InvalidOperationException(Loc.T("이 결과 자리의 식자 정보는 다른 원고의 것이다냥 — 덮지 않았다냥."));
        // 그 결과가 숨긴 대사를 되살림 (원문이 같고 상자가 거의 같을 때)
        var blocks = Unhide(letter, record.HiddenDialogue.Where(h => h.BlockId == id), out var matched);
        // 되살리기 전에 쪽 공통 글자 크기를 붙듦 (되살린 풍선이 가운뎃값에 들어 손대지 않은 풍선 크기가 바뀌지 않게)
        var shown = (matched.Count > 0 ? letter.PinCommon(s) : letter) with { Blocks = blocks };
        var next = record with
        {
            Blocks = [.. record.Blocks.Where(b => b.Id != id)],
            ResolvedRegions = [.. record.ResolvedRegions.Where(d => d.RegionId != regionId && d.BlockId != id)],
            ErasePatches = [.. record.ErasePatches.Where(p => p.Id != id)],
            HiddenDialogue = [.. record.HiddenDialogue.Where(h => h.BlockId != id)],
            Refused = [.. record.Refused, new TextRefusal(block.SourceBox ?? block.Box, RevertedReason, DateTime.UtcNow)],
        };
        var json = TextSidecar.JsonPathFor(outPath);
        var old = File.ReadAllBytes(json);
        TextSidecar.Write(outPath, next);
        try { shown.SaveAndRender(outPath, s); }
        catch
        {
            // 결과물을 못 바꾸면 기록도 전 그대로 (식자 정보는 SaveAndRender가 되돌림)
            try { WriteBytes(json, old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        // 그림 파일은 기록에서 빠진 뒤에 지움
        var files = SfxFiles.ForOut(outPath, TextSidecar.FilesKind);
        TryDelete(files.Layer(id));
        TryDelete(files.Erase(id));
    }

    /// <summary>글 기록을 씀 (시험은 갈아 끼움)</summary>
    /// <exception cref="IOException">못 씀</exception>
    private void WriteText(string outPath, TextSidecar record)
    {
        if (WriteOverride != null) WriteOverride(outPath, record);
        else TextSidecar.Write(outPath, record);
    }

    /// <summary>파일의 지금 바이트를 떠 두고 되돌리는 일을 쌓음 — 없던 파일은 지우고, 바뀐 파일만 옛 바이트로 (안 바뀐 파일은 시각도 그대로)</summary>
    /// <exception cref="IOException">못 읽음</exception>
    private static void Keep(string path, Stack<Action> undo)
    {
        var old = File.Exists(path) ? File.ReadAllBytes(path) : null;
        undo.Push(() =>
        {
            if (old == null) TryDelete(path);
            else if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(old)) WriteBytes(path, old);
        });
    }

    /// <summary>그림 파일을 씀 — 되돌리면 옛 파일로, 없던 것이면 지움</summary>
    /// <exception cref="IOException">못 씀</exception>
    private static void Put(string path, byte[] png, Stack<Action> undo)
    {
        Keep(path, undo);
        WriteBytes(path, png);
    }

    /// <summary>바이트를 그 자리에 씀 (임시 파일 뒤 바꿔치기 — 옛 파일을 잠깐 쥔 프로그램이 있으면 다시 해 봄)</summary>
    /// <exception cref="IOException">못 씀</exception>
    private static void WriteBytes(string path, byte[] bytes) => ImgIo.WriteAllBytesAtomic(path, bytes);

    /// <summary>입력: 조각 그림·쓸 경로 / 반환: PNG 바이트</summary>
    /// <exception cref="IOException">못 만듦</exception>
    private static byte[] Png(Mat bgra, string path) =>
        Cv2.ImEncode(".png", bgra, out var png) ? png : throw new IOException(Loc.F($"지운 조각을 저장하지 못했다냥: {Path.GetFileName(path)}"));

    /// <summary>파일을 지움 (못 지우면 남을 뿐)</summary>
    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
