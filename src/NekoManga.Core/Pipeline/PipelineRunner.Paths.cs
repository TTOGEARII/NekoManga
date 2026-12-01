using NekoManga.Core.Comfy;
using NekoManga.Core.Decensor;
using NekoManga.Core.Engine;
using OpenCvSharp;
using System.Text.Json.Nodes;

namespace NekoManga.Core.Pipeline;

// 결과물 경로: 이름·폴더 규칙, 결과 자리 충돌 확인·정리, 옛 이름으로 남은 결과 옮기기
public partial class PipelineRunner
{
    /// <summary>이 장의 결과 자리에 쓰면 안 되는 까닭을 찾음</summary>
    /// <remarks>① 결과 자리가 목록의 다른 원고 ② 이번 실행의 앞 장이 이미 차지한 자리 ③ 자리의 사이드카·주인 기록이 다른 원고의 것 (<see cref="SidecarConflict"/>).
    /// 출력 폴더를 고정하면 다른 화의 같은 이름 장이 한 자리로 모여 나중 원고가 앞 원고의 결과를 조용히 덮으므로, 덮기 전에 멈춤.
    /// ②는 이 검사를 통과한 장만 자리를 차지한 것으로 봄. 통과한 자리에 남의 주인 기록이 있으면 치움 (<see cref="DropForeignOwnerRecord"/>)</remarks>
    /// <returns>쓰면 안 되는 까닭 (안내 글), 없으면 null (이 장이 그 자리를 차지함)</returns>
    private static string? ResultSlotConflict(RunContext cx, ReviewPage pg)
    {
        var name = Path.GetFileName(pg.OutPath);
        var asIs = AsIsPathFor(pg.OutPath, pg.File);
        bool hitsSource = cx.FileKeys.Contains(FileKey(pg.OutPath))
                          || (!string.Equals(FileKey(asIs), FileKey(pg.File), StringComparison.Ordinal) && cx.FileKeys.Contains(FileKey(asIs)));
        // ① 결과 자리가 목록의 다른 원고
        if (hitsSource) return Loc.F($"결과 파일 이름({name})이 목록의 다른 원고와 같다냥 — 덮지 않도록 이 장은 건너뛴다냥.");
        var slot = FileKey(pg.OutPath);
        // ② 이번 실행의 앞 장이 이미 차지한 자리
        if (cx.TakenSlots.TryGetValue(slot, out var first))
        {
            // 출력 폴더 탓은 고정했고 두 원고의 폴더가 다를 때만 (같은 폴더의 01.jpg·01_jpg.png는 어느 출력 폴더에서나 같은 자리)
            if (!string.IsNullOrWhiteSpace(cx.PathSettings?.OutputRoot) && !SameDir(first, pg.File))
                return Loc.F($"결과 파일 이름({name})이 목록의 다른 원고({first})와 같다냥 — 폴더 이름이 같은 화가 섞였다냥. ") +
                       Loc.T("출력 폴더를 바꿔 따로 돌리거나 비워(원고 폴더 옆 _neko) 줘냥.");   // 같은 출력 폴더로 따로 돌리면 ③에 막힘 (사이드카도 주인 기록도 없는 결과만 덮임)
            return Loc.F($"결과 파일 이름({name})이 같은 폴더의 다른 원고({Path.GetFileName(first)})와 같다냥 — 덮지 않도록 이 장은 건너뛴다냥. ") +
                   RenameOneOfTheTwo;
        }
        // ③ 자리의 사이드카·주인 기록이 다른 원고의 것
        if (SidecarConflict(cx, pg, out bool foreignRecord) is { } why) return why;
        if (foreignRecord) DropForeignOwnerRecord(pg);
        cx.TakenSlots[slot] = pg.File;   // 통과한 장만 자리를 차지함
        return null;
    }

    /// <summary>같은 폴더의 두 원고가 한 결과 자리로 떨어질 때 (01.jpg·01_jpg.png)의 안내 (②·③ 모두 같은 말)</summary>
    private static string RenameOneOfTheTwo => Loc.T("둘 중 하나의 파일 이름을 바꿔 줘냥.");

    /// <summary>③ 결과 자리의 사이드카가 다른 원고의 것이거나 잠겨 주인을 확인 못 했을 때의 안내를 만듦 (<see cref="OtherSlotOwner"/>)</summary>
    /// <remarks>안내는 상황에 맞춤 (덮일 것이 결과 파일이면 그 이름, 사이드카만 있으면 '저장된 마스크·식자 자료').
    /// 같은 폴더의 같은 이름 원고 (01.jpg·01.png)가 주인이면 옛 이름으로 남은 자료라 그 원고를 먼저 돌려 새 이름으로 옮기게 함 (<see cref="MigrateLegacyName"/>).
    /// 같은 폴더의 다른 원고도 지금 규칙으로 이 자리를 쓰면 '지운 뒤 다시'로는 번갈아 막히므로 둘 중 하나의 이름을 바꾸게 함</remarks>
    /// <param name="foreignRecord">충돌은 아닌데 자리에 이 원고 것이 아닌 주인 기록이 남았는지</param>
    /// <returns>안내 글, 충돌이 없으면 null</returns>
    private static string? SidecarConflict(RunContext cx, ReviewPage pg, out bool foreignRecord)
    {
        var owner = OtherSlotOwner(pg, SlotFollowsSource(cx.PathSettings), out var ownerLen, out var locked, out foreignRecord);
        // 주인이 없으면: 잠겨 확인 못 했을 때만 안내, 아니면 충돌 없음
        if (owner == null)
            return locked == null ? null
                : Loc.F($"결과 자리의 사이드카(.neko 폴더의 {Path.GetFileName(locked)})를 다른 프로그램이 쥐고 있어 누구의 결과인지 확인하지 못했다냥 — ") +
                  Loc.T("덮지 않도록 이 장은 건너뛴다냥. 잠시 뒤 다시 돌려 줘냥.");
        // 옛 이름 자료의 주인: 폴더를 옮겼으면 적힌 경로는 옛 경로라, 이 폴더의 그 이름 원고를 경로 또는 이름+길이로 가림
        // (옛 이름 옮기기도 같은 판정)
        var sibling = Path.Combine(Path.GetDirectoryName(pg.File) ?? "", Path.GetFileName(owner));
        bool legacySibling = !string.Equals(FileKey(sibling), FileKey(pg.File), StringComparison.Ordinal)
                             && string.Equals(Path.GetFileNameWithoutExtension(sibling), Path.GetFileNameWithoutExtension(pg.File), StringComparison.OrdinalIgnoreCase)
                             && File.Exists(sibling)
                             && (string.Equals(FileKey(sibling), FileKey(owner), StringComparison.Ordinal) || (ownerLen > 0 && MaskSidecar.LengthOf(sibling) == ownerLen));
        if (legacySibling) owner = sibling;
        // 같은 폴더의 다른 원고가 지금 규칙으로 이 자리를 씀: 이름이 겹친 것이라 전체 경로 대신 파일 이름으로 가리킴 (②와 같은 꼴)
        bool sameFolderTwin = !legacySibling && cx.PathSettings != null && SameDir(owner, pg.File) && File.Exists(owner)
                              && string.Equals(FileKey(OutputPathFor(cx.PathSettings, owner)), FileKey(pg.OutPath), StringComparison.Ordinal);
        var who = sameFolderTwin ? Loc.F($"같은 폴더의 다른 원고({Path.GetFileName(owner)})") : Loc.F($"전에 돌린 다른 원고({owner})");
        var result = ResolveResultPath(pg.OutPath, owner);   // 그 원고의 결과물 (png, 없으면 '원본 그대로' 복사본), 둘 다 없으면 원고 경로가 옴
        bool hasResult = !string.Equals(FileKey(result), FileKey(owner), StringComparison.Ordinal);
        var msg = hasResult
            ? Loc.F($"결과 파일 이름({Path.GetFileName(result)})이 {who}의 결과와 같다냥 — 덮지 않도록 이 장은 건너뛴다냥.")
            : Loc.F($"결과 이름({Path.GetFileNameWithoutExtension(pg.OutPath)})의 마스크·식자 자료(.neko 폴더)가 {who}의 것이다냥 — 덮지 않도록 이 장은 건너뛴다냥.");
        if (sameFolderTwin) return msg + " " + RenameOneOfTheTwo;
        if (!File.Exists(owner)) msg += Loc.T(" 그 원고가 지금 없어도 이것이 하나뿐인 사본일 수 있다냥.");
        // 옛 이름 형제 원고의 자료가 아직 안 옮겨졌으면 그 원고부터 돌리라고 안내
        if (legacySibling && cx.PathSettings != null)
        {
            var ownerOut = OutputPathFor(cx.PathSettings, owner);
            if (!File.Exists(MaskSidecar.JsonPathFor(ownerOut)) && !File.Exists(LetterSidecar.JsonPathFor(ownerOut)))
                return msg + Loc.F($" 같은 폴더의 {Path.GetFileName(owner)}부터 한 번 돌리면 옛 이름의 자료가 새 이름으로 옮겨져 이 장도 돌릴 수 있다냥.");
        }
        // 출력 폴더를 고정했을 때만 바꾸라고 안내
        if (!string.IsNullOrWhiteSpace(cx.PathSettings?.OutputRoot)) msg += Loc.T(" 출력 폴더를 바꾸거나 비워(원고 폴더 옆 _neko) 줘냥.");
        return msg + (hasResult ? Loc.T(" 덮어도 되는 결과면 그것과 .neko 폴더의 같은 이름 파일을 지운 뒤 다시 돌려 줘냥.")
                                : Loc.T(" 덮어도 되는 자료면 .neko 폴더의 같은 이름 파일을 지운 뒤 다시 돌려 줘냥."));
    }

    /// <summary>결과 자리의 사이드카·주인 기록이 다른 원고의 것이면 그 원고 경로를 찾음</summary>
    /// <remarks>근거는 마스크 사이드카·식자 사이드카·결과 주인 기록 (<see cref="ResultOwner"/>), 하나라도 남의 것이면 충돌 (<see cref="IsOtherSource"/>).
    /// 식자 사이드카는 json만 읽음 (<see cref="LetterSidecar.LoadRecord"/>: BasePath가 절대 경로라 출력 폴더를 옮기면 Load가 null이 됨).
    /// 주인 기록은 그 원고의 결과물이 그 자리에 있을 때만 근거 (<see cref="HasResultOf"/>), 결과물이 아예 없으면 읽지도 않음 (<see cref="SlotHasResult"/>).
    /// 깨진 사이드카는 근거 없음. 주인 기록이 없는 결과 (옛 결과, 기록을 못 써 경고가 난 것)는 주인을 못 가려 덮임</remarks>
    /// <param name="slotFollowsSource">결과 자리가 원고 폴더에서 정해지는지 (<see cref="SlotFollowsSource"/>)</param>
    /// <param name="ownerLen">주인을 알려 준 사이드카가 적은 원고 길이 (옛 사이드카는 0)</param>
    /// <param name="locked">json이 있는데 잠겨 못 읽었으면 그 경로 (근거 없음으로 덮으면 잠금이 풀린 뒤 이 원고 결과와 남의 사이드카가 섞여 남음)</param>
    /// <param name="foreignRecord">충돌은 아닌데 자리에 이 원고 것이 아닌 주인 기록이 남았는지 (호출부가 치움: <see cref="DropForeignOwnerRecord"/>)</param>
    /// <returns>다른 원고의 경로, 없으면 null</returns>
    private static string? OtherSlotOwner(ReviewPage pg, bool slotFollowsSource, out long ownerLen, out string? locked, out bool foreignRecord)
    {
        ownerLen = 0;
        locked = null;
        foreignRecord = false;
        try
        {
            var ms = MaskSidecar.Load(pg.OutPath);
            if (ms != null && IsOtherSource(ms.Source, ms.SrcLen, ms.MatchesSource(pg.File), pg.File, slotFollowsSource)) { ownerLen = ms.SrcLen; return ms.Source; }
            // 사이드카 json이 있는데 잠겨 못 읽었으면 locked로 알림 (아래 식자 사이드카도 같음)
            if (ms == null && IsLocked(MaskSidecar.JsonPathFor(pg.OutPath))) locked = MaskSidecar.JsonPathFor(pg.OutPath);
            var ls = LetterSidecar.LoadRecord(pg.OutPath);
            if (ls != null && IsOtherSource(ls.Source, ls.SrcLen, ls.BelongsTo(pg.File), pg.File, slotFollowsSource)) { ownerLen = ls.SrcLen; return ls.Source; }
            if (ls == null && IsLocked(LetterSidecar.JsonPathFor(pg.OutPath))) locked ??= LetterSidecar.JsonPathFor(pg.OutPath);
            var ownerPath = ResultOwner.PathFor(pg.OutPath);
            if (!File.Exists(ownerPath)) return null;
            // 지킬 결과물이 없는 자리는 기록이 누구 것이든 막지 않음. 잠겨 있어도 안 기다리고 치우지도 않음 (이 원고 것일 수 있음)
            bool hasResult = SlotHasResult(pg.OutPath, pg.File), owLocked = false;
            var ow = hasResult ? LoadOwnerWaitingOutLock(pg.OutPath, out owLocked) : ResultOwner.Load(pg.OutPath);
            if (ow == null && !hasResult && IsLocked(ownerPath)) return null;
            bool same = ow != null && ow.MatchesSource(pg.File);
            if (ow != null && hasResult && IsOtherSource(ow.Source, ow.SrcLen, same, pg.File, slotFollowsSource) && HasResultOf(pg.OutPath, ow.Source))
            { ownerLen = ow.SrcLen; return ow.Source; }
            // 잠겨 못 읽었으면 locked로, 읽었는데 남의 기록이면 foreignRecord로
            if (owLocked) locked ??= ownerPath;
            else foreignRecord = !same;
        }
        catch { /* 사이드카를 못 읽으면 근거 없음 */ }
        return null;
    }

    /// <summary>그 결과 자리에 원고 source의 결과물 (png 또는 그 원고 확장자의 '원본 그대로' 복사본)이 실제로 있는지</summary>
    private static bool HasResultOf(string outPath, string source) =>
        !string.Equals(FileKey(ResolveResultPath(outPath, source)), FileKey(source), StringComparison.Ordinal);

    /// <summary>그 결과 자리에 결과물이 하나라도 있는지 (png, 또는 어느 확장자든 '원본 그대로' 복사본 <c>&lt;결과 이름&gt;.&lt;확장자&gt;</c>)</summary>
    /// <remarks>주인 기록을 못 읽어 주인의 확장자를 모를 때도 지킬 것이 있는지 알아야 해서 이름으로 찾음. 폴더를 못 읽으면 있는 것으로 봄 (조심스러운 쪽).
    /// 흔한 경우 (png 결과, 이 원고와 같은 확장자의 복사본)는 폴더를 훑기 전에 바로 봄</remarks>
    /// <returns>있으면 true</returns>
    private static bool SlotHasResult(string outPath, string file)
    {
        if (File.Exists(outPath)) return true;
        var asIs = AsIsPathFor(outPath, file);
        if (!string.Equals(FileKey(asIs), FileKey(file), StringComparison.Ordinal) && File.Exists(asIs)) return true;
        try
        {
            var dir = Path.GetDirectoryName(outPath)!;
            var stem = Path.GetFileNameWithoutExtension(outPath);
            if (!Directory.Exists(dir)) return false;
            return File.Exists(Path.Combine(dir, stem))   // 확장자 없는 원고의 복사본
                   || Directory.EnumerateFiles(dir, stem + ".*").Any(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase));
        }
        catch { return true; }   // 폴더를 못 읽으면 있는 것으로 봄
    }

    /// <summary>결과 주인 기록을 읽되, 공유·잠금 위반이면 두 번까지 기다렸다 다시 읽음 (<see cref="LoadSidecarWaitingOutLock"/>와 같은 요령)</summary>
    /// <remarks>잠깐의 잠금 (백신 검사·동기화)을 기다림: 모든 결과에 이 기록이 있어 안 기다리면 같은 원고를 다시 돌려도 잠긴 장이 실패함. 없거나 깨진 기록은 null (근거 없음)</remarks>
    /// <param name="locked">끝내 잠겨 있으면 true (호출부가 그 장을 '잠시 뒤 다시'로 둠)</param>
    /// <returns>기록, 없거나 깨졌거나 끝내 잠겼으면 null</returns>
    private static ResultOwner? LoadOwnerWaitingOutLock(string outPath, out bool locked)
    {
        locked = false;
        var path = ResultOwner.PathFor(outPath);
        for (int attempt = 0; ; attempt++)
        {
            if (ResultOwner.Load(outPath) is { } ow) return ow;
            if (!File.Exists(path)) return null;
            if (!IsLocked(path))
            {
                // 잠겨 있지 않은데 못 읽음: 읽는 사이 풀렸을 수 있어 한 번 더 읽어 보고, 그래도 안 되면 깨진 기록
                if (ResultOwner.Load(outPath) is { } unlocked) return unlocked;
                if (!IsLocked(path)) return null;
            }
            if (attempt >= 2) { locked = true; return null; }
            Thread.Sleep(700);
        }
    }

    /// <summary>검사를 통과한 자리에 남은, 이 원고 것이 아닌 주인 기록을 지움 (낡은·옛·깨진 기록)</summary>
    /// <remarks>결과를 쓴 뒤 새 기록으로 바꿔 쓰지만 (<see cref="RecordResultOwner"/>) 그 쓰기가 실패하면 이 원고의 결과와 남의 기록이 섞여 남음:
    /// 다음부터 이 원고는 제 결과에 막히고 그 원고는 이것을 덮으므로 덮기로 정한 시점에 먼저 치움. 읽기 전용이면 풀고 지움, 못 지워도 장은 안 막음 (쓴 뒤 다시 시도, 남으면 그때 경고)</remarks>
    private static void DropForeignOwnerRecord(ReviewPage pg)
    {
        try { DeleteOwnerRecord(ResultOwner.PathFor(pg.OutPath)); } catch { }
    }

    /// <summary>주인 기록 파일을 지움 (읽기 전용이면 풀고)</summary>
    private static void DeleteOwnerRecord(string path)
    {
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    /// <summary>방금 쓴 결과물의 주인을 적음 (<see cref="ResultOwner.Record"/>): 다음에 같은 결과 자리로 떨어진 다른 원고가 덮지 않게</summary>
    /// <remarks>결과물을 쓴 뒤에 부름 (먼저 적으면 2차가 도중에 실패할 때 남의 옛 결과가 이 원고 것으로 적힘). 결과물을 안 쓴 장 (출력 폴더 = 원고 폴더의 '원본 그대로')은 안 부름.
    /// 러너 밖에서 결과물을 쓰는 곳 (결과 창 [저장])도 부름 (안 쓰면 낡은 남의 기록이 남은 자리에 저장한 결과가 그 원고 것으로 읽힘).
    /// 못 적어도 결과는 나왔으니 실패로 안 두고, 뒤따를 일을 경고 글로 돌려줌 (남은 기록이 이 원고 것이면 경고 없음)</remarks>
    /// <returns>경고 글, 문제없으면 null</returns>
    public static string? RecordResultOwner(string outPath, string source)
    {
        try { ResultOwner.Record(outPath, source); return null; }
        catch (Exception ex)
        {
            var path = ResultOwner.PathFor(outPath);
            var name = Path.GetFileName(path);
            bool left = File.Exists(path);
            // 남은 기록이 이 원고 것이면 따르는 일이 없음
            if (left && ResultOwner.Load(outPath) is { } old && old.MatchesSource(source)) return null;
            // 남의 것·못 읽는 기록은 지우고 한 번 더 써 봄
            if (left)
                try
                {
                    DeleteOwnerRecord(path);
                    ResultOwner.Record(outPath, source);
                    return null;
                }
                catch { left = File.Exists(path); }
            return left
                ? Loc.F($"결과의 주인 기록(.neko 폴더의 {name})을 고치지도 지우지도 못했다냥 — 다른 원고의 것이면 다음에 이 원고를 건너뛰고, ") +
                  Loc.F($"그 원고를 돌리면 이 결과가 덮인다냥. .neko 폴더의 그 파일을 지워 줘냥: {ex.Message}")
                : Loc.F($"결과의 주인 기록(.neko 폴더의 {name})을 쓰지 못했다냥 — 주인 표시 없이 남아, 결과 이름이 같은 다른 원고를 ") +
                  Loc.F($"돌리면 묻지 않고 덮인다냥: {ex.Message}");
        }
    }

    /// <summary>결과의 주인 기록을 적고, 못 적으면 그 장에 경고를 남김</summary>
    private static void SaveResultOwner(RunContext cx, ReviewPage pg)
    {
        if (RecordResultOwner(pg.OutPath, pg.File) is { } warning) Warn(cx, pg, warning);
    }

    /// <summary>사이드카가 이 원고의 것이 아니라는 근거가 되는지</summary>
    /// <remarks>원고 길이를 적은 사이드카는 '다른 원고' 판정만으로 충돌 (그 원고가 지금 디스크에 없어도: 외장 드라이브가 잠깐 안 보일 수 있고 남은 결과가 유일한 사본일 수 있음).
    /// 결과 자리가 원고 폴더에서 정해지면, 주인이 없고 파일 이름이 같은 사이드카는 폴더를 결과째 옮긴 뒤 다시 저장한 같은 장이라 충돌 아님.
    /// 길이 기록이 없는 옛 사이드카는 그 원고가 아직 있을 때만 충돌. 원고 경로가 비었으면 깨진 사이드카라 근거 없음</remarks>
    /// <param name="source">사이드카에 적힌 원고 경로</param>
    /// <param name="srcLen">사이드카에 적힌 원고 길이 (옛 사이드카는 0)</param>
    /// <param name="sameSource">사이드카가 이 원고 것으로 읽히는지</param>
    /// <returns>다른 원고의 사이드카면 true</returns>
    private static bool IsOtherSource(string? source, long srcLen, bool sameSource, string file, bool slotFollowsSource)
    {
        if (sameSource || string.IsNullOrWhiteSpace(source)) return false;
        // 원고가 아직 있으면 충돌
        if (File.Exists(source)) return true;
        // 폴더를 결과째 옮긴 뒤 다시 저장한 같은 장인지
        bool movedSamePage = slotFollowsSource && string.Equals(Path.GetFileName(source), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
        return srcLen > 0 && !movedSamePage;
    }

    /// <summary>결과 자리가 원고 폴더에서 정해지는지 (출력 폴더를 비웠을 때, 원고 폴더 안의 _neko)</summary>
    /// <remarks>출력 폴더를 고정하면 폴더 이름이 같은 여러 화가 한 자리로 모임 (고정한 폴더가 원고 폴더 자신이어도 다른 곳의 같은 이름 폴더가 같은 자리로 떨어지므로 고정으로 봄).
    /// 시작 때 박제한 설정으로 보고, 없으면 고정한 것으로 봄 (더 조심스러운 쪽)</remarks>
    /// <param name="s">시작 때 박제한 설정</param>
    private static bool SlotFollowsSource(AppSettings? s) => s != null && string.IsNullOrWhiteSpace(s.OutputRoot);

    /// <summary>파일이 있는데 다른 프로그램이 쥐고 있어 (공유·잠금 위반) 지금 읽을 수 없는지</summary>
    /// <remarks>사이드카 Load가 깨진 파일과 똑같이 null로 삼키는 경우를 가름. Load와 같은 공유 모드로 한 번 읽어 봄 (없거나 다른 이유로 못 읽으면 false)</remarks>
    private static bool IsLocked(string path)
    {
        if (!File.Exists(path)) return false;
        try { File.ReadAllBytes(path); return false; }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33) { return true; }   // 32 = 공유 위반, 33 = 잠금 위반
        catch { return false; }
    }

    /// <summary>같은 결과 이름의 다른 형태 (png ↔ '원본 그대로' 복사본)를 지움 (한 원고의 결과는 둘 중 하나만 남아야 보기 규칙이 안 헷갈림)</summary>
    /// <param name="other">지울 다른 형태의 경로</param>
    /// <param name="written">방금 쓴 파일</param>
    /// <param name="source">원고 (원본 자신)</param>
    private static void DeleteOther(string other, string written, string source)
    {
        // 방금 쓴 파일과 원본 자신은 절대 안 지움
        if (string.Equals(FileKey(other), FileKey(written), StringComparison.Ordinal) || string.Equals(FileKey(other), FileKey(source), StringComparison.Ordinal)) return;
        try { if (File.Exists(other)) File.Delete(other); } catch { }
    }

    /// <summary>옛 이름 (<c>01.png</c>)으로 남은 결과를 근거가 있는 만큼만 새 이름으로 한 번 옮김</summary>
    /// <remarks>옛 규칙에서는 같은 폴더의 01.jpg·01.png가 결과·사이드카를 서로 덮었음. 지금 규칙 (<see cref="OutputStemFor"/>)으로 이름이 바뀐 원고만 대상.
    /// 마스크 사이드카는 그 원고 것이면 옮기되 png의 근거는 못 됨 (결과물보다 먼저 써짐). 결과물은 식자 사이드카가 이 원고 것이거나,
    /// 기본 출력 폴더이고 그 이름의 원고가 폴더에 이것 하나뿐일 때만 옮김. 출력 폴더가 원고 폴더면 안 옮김 (사용자 원고일 수 있음).
    /// 새 이름 자리에 있는 것·원고 자신·목록의 원고는 안 건드림. 옛 이름 자리에 주인 기록이 있으면 (읽지 못해도) 옛 버전의 결과가 아니라 옮기지 않음.
    /// 알고 둔 것: png 원고를 jpg로 다시 저장하고 png를 지운 뒤 돌리면 옛 01.png 결과가 남음 (같은 장인지 알 길이 없음)</remarks>
    private static void MigrateLegacyName(RunContext cx, ReviewPage pg)
    {
        var dir = Path.GetDirectoryName(pg.OutPath)!;
        var srcDir = Path.GetDirectoryName(pg.File) ?? "";
        var name = Path.GetFileNameWithoutExtension(pg.File);
        var legacy = Path.Combine(dir, name + ".png");
        var legacyAsIs = Path.Combine(dir, Path.GetFileName(pg.File));   // 옛 '원본 그대로' 복사본 = 출력 폴더의 원고 이름 그대로
        var asIs = AsIsPathFor(pg.OutPath, pg.File);
        bool Movable(string f) => File.Exists(f) && !cx.FileKeys.Contains(FileKey(f)) && !string.Equals(FileKey(f), FileKey(pg.File), StringComparison.Ordinal);
        bool legacyPng = !string.Equals(FileKey(legacy), FileKey(pg.OutPath), StringComparison.Ordinal);
        bool legacyCopy = !string.Equals(FileKey(legacyAsIs), FileKey(asIs), StringComparison.Ordinal) && Movable(legacyAsIs);
        if (!legacyPng && !legacyCopy) return;
        bool inSourceDir = SameDir(pg.OutPath, pg.File);
        bool defaultDir = string.Equals(NormDirKey(dir), NormDirKey(DefaultOutputDirFor(pg.File)), StringComparison.Ordinal);   // 폴더 이름 규칙은 한 곳에서 (상대 경로 포함)
        try
        {
            bool resultsOurs = false;
            if (legacyPng)
            {
                var ms = MaskSidecar.Load(legacy);
                var ls = LetterSidecar.Load(legacy);
                if (ms != null && ms.MatchesSource(pg.File)) MaskSidecar.MoveLegacy(legacy, pg.OutPath);
                bool lettered = ls != null && ls.BelongsTo(pg.File);
                if (lettered) LetterSidecar.MoveLegacy(legacy, pg.OutPath);
                // 주인 기록이 있는데 이 원고 것으로 안 읽히면 (남의 것·잠김·깨짐) 결과물은 그대로 둠 (사이드카는 위에서 제 근거로 이미 옮김)
                bool ownedByOther = File.Exists(ResultOwner.PathFor(legacy)) && ResultOwner.Load(legacy)?.MatchesSource(pg.File) != true;
                resultsOurs = !ownedByOther && (lettered || (defaultDir && SoleSourceNamed(srcDir, name, pg.File)));
                if (resultsOurs && !inSourceDir && Movable(legacy) && !File.Exists(pg.OutPath)) File.Move(legacy, pg.OutPath);
            }
            // '원본 그대로' 복사본은 원고 이름을 확장자까지 그대로 썼음 (기본 출력 폴더는 원고 폴더 하나의 결과만 받아 이 원고 것뿐)
            if (legacyCopy && !inSourceDir && (defaultDir || resultsOurs) && !File.Exists(asIs)) File.Move(legacyAsIs, asIs);
        }
        catch (Exception ex) { Warn(cx, pg, Loc.T("옛 이름의 결과를 새 이름으로 옮기지 못했다냥: ") + ex.Message); }
    }

    /// <summary>원고 폴더에 name.* 이미지가 file 하나뿐인지 (01.jpg와 01.png가 같이 있으면 옛 01.png 결과의 주인을 모름)</summary>
    private static bool SoleSourceNamed(string srcDir, string name, string file)
    {
        try
        {
            var same = Directory.EnumerateFiles(string.IsNullOrEmpty(srcDir) ? "." : srcDir, name + ".*")
                                .Where(f => ImgIo.IsImageFile(f) && string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase))
                                .Take(2).ToList();
            return same.Count == 1 && string.Equals(FileKey(same[0]), FileKey(file), StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>이 러너의 설정으로 원고의 결과물 경로를 구함</summary>
    public string OutputPathFor(string inputFile) => OutputPathFor(settings, inputFile);

    /// <summary>원고의 결과물 경로 (러너 없이도 계산 가능: 메인 창·결과 창이 결과물과 .neko 사이드카 위치를 알아야 할 때)</summary>
    /// <remarks>이름은 원고 하나만 보고 정함 (<see cref="OutputStemFor"/>): 목록에 무엇이 같이 있는지와 무관해서 장을 넣고 빼도 이름이 안 바뀜</remarks>
    /// <returns>결과물 png 경로</returns>
    public static string OutputPathFor(AppSettings s, string inputFile) =>
        Path.Combine(OutputDirFor(s, inputFile), OutputStemFor(s, inputFile) + ".png");

    /// <summary>결과 폴더: 출력 폴더를 고정했으면 그것, 아니면 원고 폴더 안의 _neko</summary>
    public static string OutputDirFor(AppSettings s, string inputFile) =>
        !string.IsNullOrWhiteSpace(s.OutputRoot) ? s.OutputRoot : DefaultOutputDirFor(inputFile);

    /// <summary>출력 폴더를 비웠을 때의 결과 폴더: 원고 폴더 안의 <c>&lt;원고 폴더 이름&gt;_neko</c></summary>
    /// <remarks>절대 경로의 원고는 받은 경로 그대로에서 계산함 (이름이 달라지면 이미 만든 결과·사이드카를 못 찾음).
    /// 드라이브·공유 루트의 원고는 폴더 이름이 없어 이름 없는 <c>_neko</c> (<c>D:\_neko</c>)로 둠 (드라이브 글자를 넣으면 다른 글자로 붙을 때 못 찾음).
    /// 상대 경로 (<c>--run 01.png</c>)만 전체 경로로 바꿔 계산함 (<see cref="NamingPathOf"/>)</remarks>
    /// <returns>결과 폴더 경로</returns>
    internal static string DefaultOutputDirFor(string inputFile)
    {
        var dir = Path.GetDirectoryName(NamingPathOf(inputFile))!;
        return Path.Combine(dir, Path.GetFileName(dir) + "_neko");
    }


    /// <summary>번역을 켠 작업이 이 원고를 번역하면 안 되는 까닭 (앱이 번역해 식자한 결과물)</summary>
    /// <remarks>식자 기록(.neko의 json)이 있으면 이미 번역한 결과물. 기본 결과 폴더(&lt;원고 폴더&gt;\&lt;원고 폴더 이름&gt;_neko) 안인데 기록이 하나도 없으면 무엇을 했는지 몰라 막음 (.neko가 없어진 결과 폴더).
    /// 검열 제거·채색만 한 결과물(주인·마스크 기록만)은 번역 가능. 다시 번역하면 글자 읽기가 식자된 글을 엉뚱하게 읽어 뜻 없는 글이 식자됨 (2026-12-01)</remarks>
    /// <param name="file">원고 경로</param>
    /// <returns>까닭 (화면 글), 번역해도 되면 null</returns>
    internal static string? TranslatedResultReason(string file)
    {
        // 식자 기록이 있으면 이미 번역한 결과물
        if (File.Exists(LetterSidecar.JsonPathFor(file)))
            return Loc.T("이미 번역한 결과물이라 다시 번역하지 않는다냥 — 번역 전 원고를 넣어 줘냥.");
        var dir = Path.GetDirectoryName(NamingPathOf(file));
        var parent = string.IsNullOrEmpty(dir) ? null : Path.GetDirectoryName(dir);
        bool inResultFolder = !string.IsNullOrEmpty(parent)
            && string.Equals(Path.GetFileName(dir), Path.GetFileName(parent) + "_neko", StringComparison.OrdinalIgnoreCase);
        // 결과 폴더 안인데 기록이 하나도 없으면 막음
        if (inResultFolder && !File.Exists(ResultOwner.PathFor(file)) && !File.Exists(MaskSidecar.JsonPathFor(file)))
            return Loc.T("NekoManga 결과 폴더의 그림이라 번역하지 않는다냥 (이미 번역한 그림을 다시 번역하면 글이 깨진다냥) — 번역 전 원고를 넣어 줘냥.");
        return null;
    }

    /// <summary>폴더를 끌어다 놓았을 때 원고로 받을 파일 후보를 모음 (하위 폴더까지, 앱이 만든 것은 뺌)</summary>
    /// <remarks>뺄 것: 사이드카 폴더 (<c>.neko</c>), 그 폴더의 결과 폴더 (<see cref="DefaultOutputDirFor"/>), 설정에서 고정한 출력 폴더 안의 결과물.
    /// 고정한 출력 폴더는 폴더째 안 뺌 (원고 폴더 자신이거나 상위일 수 있음): <c>.neko</c>에 기록 (주인 기록·마스크·식자 json)이 있는 파일만 결과물로 보고 뺌.
    /// 결과 폴더는 원고 폴더 안에 생겨서, 안 빼면 한 번 돌린 폴더를 다시 올릴 때 결과물과 사이드카 그림까지 원고 행이 됨.
    /// 끌어다 놓은 폴더 자신은 무엇이든 받고 (결과 폴더를 직접 올리는 건 사용자의 선택) 그 안의 <c>.neko</c>만 뺌. 그림인지는 안 가림 (못 읽는 그림은 받는 쪽이 알림: <see cref="ImgIo.UnreadableNotice"/>)</remarks>
    /// <param name="skippedDirs">건너뛴 결과 폴더가 담김 (상태 줄 안내용, <c>.neko</c>는 안 담음)</param>
    /// <returns>원고 후보 파일 목록</returns>
    public static List<string> EnumerateSourceFiles(string dir, AppSettings s, List<string>? skippedDirs = null)
    {
        var files = new List<string>();
        var fixedOut = string.IsNullOrWhiteSpace(s.OutputRoot) ? null : NormDirKey(s.OutputRoot);
        static bool HasResultRecord(string file) =>
            File.Exists(ResultOwner.PathFor(file)) || File.Exists(MaskSidecar.JsonPathFor(file)) || File.Exists(LetterSidecar.JsonPathFor(file));
        void Walk(string cur, int depth)
        {
            List<string> here;
            try { here = [.. Directory.EnumerateFiles(cur)]; }
            catch { return; }   // 없는 폴더·권한 없음
            // 고정한 출력 폴더에서는 결과 기록이 있는 파일 (결과물)을 뺌
            if (fixedOut != null && NormDirKey(cur) == fixedOut)
            {
                int all = here.Count;
                here.RemoveAll(HasResultRecord);
                if (here.Count < all) skippedDirs?.Add(cur);
            }
            files.AddRange(here);
            if (depth >= 64) return;   // 자기 자신을 가리키는 연결 폴더 대비
            string[] subs;
            try { subs = Directory.GetDirectories(cur); } catch { return; }
            var ownResults = NormDirKey(DefaultOutputDirFor(Path.Combine(cur, "x")));
            foreach (var sub in subs)
            {
                if (string.Equals(Path.GetFileName(sub), ".neko", StringComparison.OrdinalIgnoreCase)) continue;
                // 이 폴더의 결과 폴더는 건너뜀
                if (NormDirKey(sub) == ownResults) { skippedDirs?.Add(sub); continue; }
                Walk(sub, depth + 1);
            }
        }
        Walk(dir, 0);
        return files;
    }

    /// <summary>결과 폴더·이름을 정할 때 보는 원고 경로: 절대 경로는 받은 그대로, 상대 경로만 전체 경로로</summary>
    /// <remarks>절대 경로를 전체 경로로 풀면 <c>vol1.\</c> 같은 폴더의 끝 점이 떨어져 이름이 달라짐. 전체 경로로 못 바꾸는 경로 (잘못된 문자 등)는 받은 그대로</remarks>
    private static string NamingPathOf(string inputFile)
    {
        try { return Path.IsPathFullyQualified(inputFile) ? inputFile : Path.GetFullPath(inputFile); }
        catch { return inputFile; }
    }

    /// <summary>결과물 이름 (확장자 없이)</summary>
    /// <remarks>결과는 늘 .png라 원고 확장자를 이름에 남겨 같은 폴더의 01.jpg·01.png·01.webp가 서로 덮지 않게 함:
    /// png 원고는 이름 그대로 (<c>01</c>, 단 출력 폴더가 원고 폴더면 원본을 덮지 않게 <c>01_png</c>), 그 밖의 원고는 <c>이름_확장자</c> (<c>01_jpg</c>),
    /// 출력 폴더를 고정했으면 앞에 원고의 상위 폴더 이름 (<c>vol1_01_jpg</c>: 여러 화의 001.jpg가 한 폴더로 모임). 옛 이름 결과는 1차가 한 번 새 이름으로 옮김 (<c>MigrateLegacyName</c>)</remarks>
    /// <returns>확장자 없는 결과물 이름</returns>
    public static string OutputStemFor(AppSettings s, string inputFile)
    {
        var stem = Path.GetFileNameWithoutExtension(inputFile);
        var ext = Path.GetExtension(inputFile).TrimStart('.').ToLowerInvariant();
        bool sameDir = string.Equals(NormDirKey(OutputDirFor(s, inputFile)), NormDirKey(Path.GetDirectoryName(inputFile) ?? ""), StringComparison.Ordinal);
        if (ext != "png" || sameDir) stem += "_" + (ext.Length > 0 ? ext : "src");
        if (!string.IsNullOrWhiteSpace(s.OutputRoot))
        {
            // 절대 경로는 폴더 부분을 전체 경로로 풀어 그 이름을 씀 (이 식을 바꾸면 이미 만든 결과를 못 찾음)
            // 상대 경로만 먼저 전체 경로로 바꿈 (이름만 준 원고는 폴더 부분이 비어 앞머리가 빠졌음). 드라이브·공유 루트 원고는 폴더 이름이 없어 앞머리 없음
            string parent; try { parent = Path.GetFileName(Path.GetFullPath(Path.GetDirectoryName(NamingPathOf(inputFile)) ?? "")); } catch { parent = ""; }
            if (parent.Length > 0) stem = parent + "_" + stem;
        }
        return stem;
    }

    /// <summary>두 파일이 같은 폴더에 있는지 (전체 경로·끝 구분자·대소문자 무시)</summary>
    private static bool SameDir(string a, string b) =>
        string.Equals(NormDirKey(Path.GetDirectoryName(a) ?? ""), NormDirKey(Path.GetDirectoryName(b) ?? ""), StringComparison.Ordinal);

    /// <summary>폴더 비교 키 (전체 경로, 끝 구분자 뗌, 소문자)</summary>
    private static string NormDirKey(string d)
    {
        try { d = Path.GetFullPath(string.IsNullOrEmpty(d) ? "." : d); } catch { }
        return d.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
    }

    /// <summary>경로 비교 키 (전체 경로 소문자)</summary>
    public static string FileKey(string file)
    {
        try { return Path.GetFullPath(file).ToLowerInvariant(); } catch { return file.ToLowerInvariant(); }
    }

    /// <summary>이 원고의 결과물로 보여 줄 파일을 고름: 결과물(.png) → 원본 그대로 복사본 → 원본 (메인 창·결과 창이 같은 규칙을 씀)</summary>
    /// <remarks>2차는 둘 중 하나를 쓰면 다른 하나를 지우지만, 지우기가 막혀 둘 다 남았으면 더 나중에 쓰인 쪽</remarks>
    /// <returns>보여 줄 파일 경로</returns>
    public static string ResolveResultPath(string outPath, string source)
    {
        var asIs = AsIsPathFor(outPath, source);
        bool hasOut = File.Exists(outPath);
        bool hasAsIs = !string.Equals(asIs, source, StringComparison.OrdinalIgnoreCase) && !string.Equals(asIs, outPath, StringComparison.OrdinalIgnoreCase) && File.Exists(asIs);
        if (!hasOut && !hasAsIs) return source;   // 결과물이 없으면 원고
        if (hasOut && hasAsIs) return File.GetLastWriteTimeUtc(asIs) > File.GetLastWriteTimeUtc(outPath) ? asIs : outPath;
        return hasOut ? outPath : asIs;
    }

    /// <summary>이 원고의 결과물이 그 자리에 있는지 (결과물 png 또는 '원본 그대로' 복사본): 2차가 한 번이라도 끝난 장인지의 근거</summary>
    /// <remarks>1차만 돌고 멈춘 장 (검토 대기에서 멈춤·2차 실패)은 사이드카만 있고 결과물이 없음. 결과 창은 그런 장의 마스크 저장을 '고친 장'으로 세지 않음
    /// (다시 렌더링하면 식자·채색 없는 결과물이 '완료'로 남기 때문, [시작]이 처음부터 돌려야 하는 장). 출력 폴더가 원고 폴더라 '원본 그대로'가 원본 자신인 장은 파일로는 근거가 없어 false.
    /// 2단계 실행이 복원 뒤 멈춘 장은 검열 제거만 된 결과물이 있어 여기서는 끝난 장으로 셈 (알고 둔 것)</remarks>
    public static bool HasResultFor(string outPath, string source) =>
        !string.Equals(ResolveResultPath(outPath, source), source, StringComparison.OrdinalIgnoreCase);

    /// <summary>검열이 없어 원본을 확장자 그대로 내보낼 때의 경로 (결과물과 같은 이름에 원본 확장자, 출력 폴더가 원고 폴더면 원본 자신이라 복사 안 함)</summary>
    public static string AsIsPathFor(string outPath, string inputFile)
    {
        if (SameDir(outPath, inputFile)) return inputFile;
        var ext = Path.GetExtension(inputFile);
        return Path.ChangeExtension(outPath, string.IsNullOrEmpty(ext) ? null : ext);   // 확장자 없는 원고는 "01." 이 아니라 "01"
    }
}
