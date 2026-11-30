using System.Text.Json;
using NekoManga.Core.Engine;

namespace NekoManga.Core.Pipeline;

/// <summary>식자를 나중에 다시 할 수 있게 남기는 사이드카 (식자 직전 원고 base + 번역 블록)</summary>
/// <remarks>결과 폴더의 <c>.neko\&lt;이름&gt;.json / .base.png</c>에 저장됨. 결과 창의 식자 탭이 읽어 블록 수정·재식자에 씀.
/// 식자는 글자를 구워 넣으므로 이게 없으면 글꼴 하나 바꾸려고 번역부터 다시 돌려야 함</remarks>
public record LetterSidecar(
    string Source,          // 원본 파일 경로
    int SrcW, int SrcH,     // 원본 크기 (원본이 지워져도 좌표 환산되게 박제)
    string BasePath,        // 식자 전 원고 (글자 지움·검열 제거·채색까지 끝난 상태)
    List<TextBlockInfo> Blocks,
    long SrcLen = 0,        // 원본 바이트 길이 (경로가 달라져도 같은 원고인지 가림, 옛 사이드카는 0)
    double CommonSize = 0,  // 쪽 공통 글자 크기(px). 결과 창에서 고치기 시작한 쪽에만 적힘
                            // 한 풍선을 고쳐도 다른 풍선의 자동 크기가 안 바뀌게 붙든 값, 0이면 식자 때마다 구함
    string Target = "")     // 번역한 목표 언어. 바꿔 돌릴 때 옛 언어의 글을 안 지키려는 것
                            // 옛 사이드카는 "" (지키지 않음)
{
    /// <summary>이 사이드카가 그 원고의 것인지 (이름과 길이가 같으면 폴더를 옮긴 같은 원고)</summary>
    /// <param name="dims">원고 크기 (길이가 없는 옛 사이드카용)</param>
    /// <returns>같은 원고면 true</returns>
    public bool BelongsTo(string file, (int w, int h)? dims = null)
    {
        if (string.Equals(Full(Source), Full(file), StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.Equals(Path.GetFileName(Source), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)) return false;
        if (SrcLen > 0) return SrcLen == MaskSidecar.LengthOf(file);   // 길이가 있으면 길이로 견줌
        return dims is { } d && d.w == SrcW && d.h == SrcH;   // 길이 없는 옛 사이드카는 크기로 견줌
    }

    /// <summary>전체 경로로 바꿈 (못 바꾸면 그대로)</summary>
    private static string Full(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    /// <summary>결과 파일에 대응하는 식자 사이드카(json) 경로</summary>
    public static string JsonPathFor(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath)!, ".neko",
            Path.GetFileNameWithoutExtension(outPath) + ".json");

    /// <summary>결과 파일에 대응하는 식자 전 원고(base) 경로</summary>
    public static string BasePathFor(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath)!, ".neko",
            Path.GetFileNameWithoutExtension(outPath) + ".base.png");

    /// <summary>치워 둔 식자 정보의 경로 (<see cref="SetAside"/>)</summary>
    public static string AsidePathFor(string outPath) => JsonPathFor(outPath) + ".prev";

    /// <summary>식자 없이 새로 만든 결과물이라 file의 옛 식자 정보를 옆으로 치움 (<c>&lt;이름&gt;.json.prev</c>)</summary>
    /// <remarks>안 지우는 까닭: 손으로 고친 번역이 들어 있어 다음 번역 때 '전의 블록'으로 넘겨 지킴 (PipelineRunner.PreviousBlocks).
    /// 식자 전 원고(base)는 지움. 이 원고의 것이 아니거나 못 읽는 식자 정보는 안 건드림</remarks>
    /// <returns>치웠으면 true</returns>
    internal static bool SetAside(string outPath, string file)
    {
        var json = JsonPathFor(outPath);
        // 없거나 이 원고의 것이 아니면 안 건드림
        if (!File.Exists(json) || LoadRecord(outPath) is not { } rec || !rec.BelongsTo(file)) return false;
        File.Move(json, AsidePathFor(outPath), overwrite: true);
        try { File.Delete(BasePathFor(outPath)); }
        catch { /* 못 지우면 남을 뿐 */ }
        return true;
    }

    /// <summary>치워 둔 식자 정보를 읽음</summary>
    /// <returns>식자 정보, 없거나 못 읽으면 null</returns>
    internal static LetterSidecar? LoadAside(string outPath)
    {
        try
        {
            var path = AsidePathFor(outPath);
            return File.Exists(path) ? JsonSerializer.Deserialize<LetterSidecar>(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }

    /// <summary>치워 둔 식자 정보를 지움 (새 식자 정보가 생겼을 때)</summary>
    internal static void DropAside(string outPath)
    {
        try { File.Delete(AsidePathFor(outPath)); }
        catch { }
    }

    /// <summary>식자 사이드카(json)를 저장함</summary>
    public void Save(string outPath)
    {
        var path = JsonPathFor(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ImgIo.WriteAllTextAtomic(path, JsonSerializer.Serialize(this));
    }

    /// <summary>고친 블록으로 결과물을 다시 식자해 제자리에 덮고 사이드카도 저장함 (번역 표 들여오기·화 전체 검수가 같이 씀)</summary>
    /// <remarks>임시 파일에 먼저 그려, 못 그리면 식자 정보도 결과물도 옛것 그대로 (둘이 어긋나지 않게).
    /// 결과물을 못 바꾸면 (다른 프로그램이 쥠) 방금 쓴 식자 정보를 되돌리고 던짐. 좌표는 박제한 원본 크기로 환산.
    /// 마스크 사이드카·주인 기록은 안 건드림</remarks>
    public void SaveAndRender(string outPath, AppSettings settings)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"neko-sheet-{Guid.NewGuid():N}.png");
        var jsonPath = JsonPathFor(outPath);
        try
        {
            TextRenderer.RenderBlocks(BasePath, Source, SrcW, SrcH, Blocks, tmp, settings, CommonSize);
            var before = File.Exists(jsonPath) ? File.ReadAllText(jsonPath) : null;
            Save(outPath);   // 고친 글이 다음 다시 렌더링·결과 창에도 남게
            try { File.Copy(tmp, outPath, overwrite: true); }
            catch
            {
                try { if (before != null) ImgIo.WriteAllTextAtomic(jsonPath, before); else File.Delete(jsonPath); } catch { }   // 못 되돌려도 처음 오류를 던짐
                throw;
            }
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>옛 이름의 사이드카를 새 이름으로 옮김 (결과 이름 규칙이 바뀐 뒤 한 번만 씀)</summary>
    /// <remarks>새 이름 자리에 이미 사이드카가 있으면 안 건드림</remarks>
    /// <param name="fromOut">옛 이름의 결과 파일 경로</param>
    /// <param name="toOut">새 이름의 결과 파일 경로</param>
    public static void MoveLegacy(string fromOut, string toOut)
    {
        var sc = Load(fromOut);
        if (sc == null || File.Exists(JsonPathFor(toOut))) return;
        var newBase = BasePathFor(toOut);
        Directory.CreateDirectory(Path.GetDirectoryName(newBase)!);
        // base는 이 .neko의 것을 옮김 (json의 BasePath는 절대 경로라 복사해 온 폴더면 옛 폴더를 가리킴)
        var ownBase = BasePathFor(fromOut);
        if (File.Exists(ownBase)) File.Move(ownBase, newBase, overwrite: true);
        else File.Copy(sc.BasePath, newBase, overwrite: true);
        (sc with { BasePath = newBase }).Save(toOut);
        try { File.Delete(JsonPathFor(fromOut)); } catch { }
    }

    /// <summary>json과 식자 전 원고(base)가 모두 있을 때만 읽어 돌려줌 (다시 식자하려면 둘 다 필요)</summary>
    /// <remarks>base는 이 결과의 .neko 폴더에서 먼저 찾고 없으면 json에 적힌 경로에서 찾음 (돌려주는 BasePath는 찾은 자리).
    /// json의 BasePath는 절대 경로라 폴더를 옮기거나 드라이브 글자가 바뀌면 없는 곳을 가리킴 (그대로 다시 렌더링하면 번역 글이 빠진 결과로 덮음)</remarks>
    /// <returns>식자 정보, 둘 중 하나라도 없으면 null</returns>
    public static LetterSidecar? Load(string outPath)
    {
        try
        {
            var sc = LoadRecord(outPath);
            if (sc == null) return null;
            var own = BasePathFor(outPath);
            // 이 폴더의 base가 우선, 없으면 json에 적힌 경로
            if (File.Exists(own)) return string.Equals(sc.BasePath, own, StringComparison.OrdinalIgnoreCase) ? sc : sc with { BasePath = own };
            return File.Exists(sc.BasePath) ? sc : null;
        }
        catch { return null; }
    }

    /// <summary>json만 읽음 (식자 전 원고 유무는 안 봄)</summary>
    /// <remarks>그 결과 자리의 주인(Source·SrcLen)만 볼 때 씀. BasePath는 절대 경로라 출력 폴더를 옮기면 <see cref="Load"/>는 null이 됨</remarks>
    /// <returns>식자 정보, 없거나 못 읽으면 null</returns>
    internal static LetterSidecar? LoadRecord(string outPath)
    {
        try
        {
            var path = JsonPathFor(outPath);
            return File.Exists(path) ? JsonSerializer.Deserialize<LetterSidecar>(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }
}
