using System.Text.Json;
using System.Text.Json.Serialization;
using NekoManga.Core.Engine;
using OpenCvSharp;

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
    string Target = "",     // 번역한 목표 언어. 바꿔 돌릴 때 옛 언어의 글을 안 지키려는 것
                            // 옛 사이드카는 "" (지키지 않음)
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Edition = null) // 번역본에서 가져온 쪽의 번역본 쪽 파일 경로. 그 밖의 쪽은 null (json에 칸이 안 생김)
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
        RedrawnPage.Delete(outPath);   // 그 원고에 딸린 것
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
            try { ImgIo.CopyAtomic(tmp, outPath); }   // 임시 파일 뒤 교체 (복사가 도중에 끊겨도 옛 결과물이 안 깨짐)
            catch
            {
                try { if (before != null) ImgIo.WriteAllTextAtomic(jsonPath, before); else File.Delete(jsonPath); } catch { }   // 못 되돌려도 처음 오류를 던짐
                throw;
            }
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>쪽 공통 글자 크기를 붙든 식자 정보 — 이미 붙들었으면 그대로, 아니면 지금 블록으로 식자할 때의 값을 구해 붙듦</summary>
    /// <remarks>풍선을 숨기거나 되살리기 전에 부름 (안 붙들면 그 풍선이 가운뎃값에서 빠지거나 들어 손대지 않은 풍선의 크기가 바뀜).
    /// 재는 그림·비율은 <see cref="SaveAndRender"/>의 식자와 같게 (식자 전 원고 + 손질, 박제한 원본 크기)</remarks>
    /// <returns>붙든 식자 정보, 못 구했으면(0) 그대로</returns>
    /// <exception cref="InvalidDataException">식자 전 원고를 못 읽음</exception>
    /// <exception cref="IOException">손질·효과음·글 그림이 끝내 쥐여 있음</exception>
    internal LetterSidecar PinCommon(AppSettings settings)
    {
        if (CommonSize > 0) return this;
        using var measure = ImgIo.Read(BasePath, ImreadModes.Color);
        if (measure.Empty()) throw new InvalidDataException(Loc.F($"이미지를 읽지 못했다냥: {Path.GetFileName(BasePath)}"));
        // 식자가 재는 그림처럼 손질을 얹음 (얹을 효과음·글은 안 씀)
        LetterLayers.ApplyBeside(BasePath, Source, measure, settings.LetterFontFamily).Dispose();
        var scale = LetterScale.Resolve(measure.Cols, measure.Rows, SrcW, SrcH, Source);
        double common = TextRenderer.CommonSize(measure, Blocks, scale.X, scale.Y, settings);
        return common > 0 ? this with { CommonSize = common } : this;
    }

    /// <summary>효과음·글 그림을 얹을 식자 정보를 마련함 — 있으면 그대로, 없으면 지금 결과 그림을 식자 전 원고로 블록 없는 식자 정보를 씀 (제목만 끝난 쪽)</summary>
    /// <remarks>결과 그림은 png가 있으면 png, 없으면 '원본 그대로' 복사본 (출력 폴더가 원고 폴더면 원고 자신), 크기는 그 그림의 것.
    /// 있는데 못 읽거나(잠김·깨짐) 식자 전 원고가 없거나 남의 원고 것이면 덮지 않고 던짐 (고친 번역·남의 결과를 지킴).
    /// 식자 정보를 치워 둔 쪽(.json.prev만 있음 — 번역 실패)은 다음 번역이 되살릴 블록(손으로 넣음·고친 번역·손 상자·직접 나눈 줄)이 있거나 못 읽으면 아무것도 안 쓰고 던짐 (블록 없는 것으로 가리면 고친 번역이 다음 번역에 안 돌아감), 되살릴 것이 없으면 .prev를 지우고 감</remarks>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="target">번역 목표 언어 (새로 쓸 때 적음)</param>
    /// <returns>식자 정보와 base로 쓴 '원본 그대로' 복사본 (png를 쓴 뒤 <see cref="FinishLayers"/>에 넘김), 있던 식자 정보나 png면 복사본은 null</returns>
    /// <exception cref="IOException">식자 정보가 끝내 쥐여 있음, base를 못 씀</exception>
    /// <exception cref="InvalidDataException">식자 정보가 깨짐, 결과 그림이 없거나 못 읽음</exception>
    /// <exception cref="FileNotFoundException">식자 정보는 있는데 식자 전 원고가 없음</exception>
    /// <exception cref="InvalidOperationException">식자 정보가 다른 원고의 것, 되살릴 블록이 든 식자 정보를 치워 둔 쪽</exception>
    internal static (LetterSidecar Record, string? AsIsCopy) EnsureForLayers(string outPath, string source, string target)
    {
        // 식자 정보가 있으면 그대로 씀 (잠기거나 깨졌으면 던짐)
        if (PipelineRunner.LoadLetterRecordWaitingOutLock(outPath) != null)
        {
            var own = Load(outPath) ?? throw new FileNotFoundException(Loc.T("식자 정보나 식자 전 원고가 없다냥."));
            // 남의 원고 것이면 덮지 않음
            if (!own.BelongsTo(source)) throw new InvalidOperationException(Loc.T("이 결과 자리의 식자 정보는 다른 원고의 것이다냥 — 덮지 않았다냥."));
            return (own, null);
        }
        // 식자 정보를 치워 둔 쪽은 다음 번역이 되살릴 블록이 있거나 못 읽으면 새로 안 씀 — 고친 번역이 다음 번역에 돌아가게
        if (File.Exists(AsidePathFor(outPath)))
        {
            if (AsideCarries(outPath)) throw new InvalidOperationException(AsideRefusal);
            // 되살릴 것이 없는 낡은 .prev는 지우고 감 (대사 없는 제목 쪽이 늘 막히지 않게)
            DropAside(outPath);
        }
        // 지금 결과 그림: png가 있으면 png, 없으면 '원본 그대로' 복사본
        string? asIs = File.Exists(outPath) ? null : PipelineRunner.AsIsPathFor(outPath, source);
        var picture = asIs ?? outPath;
        using var img = File.Exists(picture) ? ImgIo.Read(picture) : new Mat();
        if (img.Empty()) throw new InvalidDataException(Loc.F($"결과 이미지를 읽지 못했다냥: {Path.GetFileName(picture)}"));
        var basePath = BasePathFor(outPath);
        // png는 그대로 복사, 복사본은 png로 다시 씀
        if (asIs == null) ImgIo.CopyAtomic(outPath, basePath);
        else if (!ImgIo.Write(basePath, img)) throw new IOException(Loc.F($"결과 저장에 실패했다냥: {basePath}"));
        var record = new LetterSidecar(source, img.Width, img.Height, basePath, [], SrcLen: MaskSidecar.LengthOf(source), Target: target);
        record.Save(outPath);
        return (record, asIs);
    }

    /// <summary>효과음·글 그림을 얹은 결과 png를 쓴 뒤의 마무리 — '원본 그대로' 복사본을 치우고 결과물의 주인을 적음</summary>
    /// <remarks>복사본이 원고 자신(출력 폴더 = 원고 폴더)이거나 결과물이거나 png 결과가 없으면 안 지움. 주인 기록은 러너와 같은 저장 함수 (못 써도 안 던짐)</remarks>
    /// <param name="outPath">결과 파일 경로</param>
    /// <param name="source">원고 경로</param>
    /// <param name="asIsCopy"><see cref="EnsureForLayers"/>가 돌려준 복사본, 없으면 null</param>
    /// <returns>주인 기록을 못 남겼을 때의 경고 글 (부르는 쪽이 알림), 됐으면 null</returns>
    internal static string? FinishLayers(string outPath, string source, string? asIsCopy)
    {
        // png 결과가 생겼을 때만 복사본을 치움 (png가 없으면 복사본이 유일한 결과)
        if (asIsCopy != null && File.Exists(outPath)) PipelineRunner.DeleteOther(asIsCopy, outPath, source);
        return PipelineRunner.RecordResultOwner(outPath, source);
    }

    /// <summary>입력: 치워 둔 식자 정보의 블록 / 반환: 다음 번역이 되살리는 블록인지 (손으로 넣음·고친 번역·손 상자·직접 나눈 줄·원문으로 되돌림)</summary>
    private static bool Carried(TextBlockInfo b) => b.Added || b.IsEdited() || b.ManualRect || b.ManualLines || b.KeptSource;

    /// <summary>식자 정보를 치워 둔 쪽에 결과를 못 넣을 때의 글</summary>
    internal static string AsideRefusal => Loc.T("식자 정보가 치워져 있다냥 — 번역을 켜고 다시 돌린 뒤 보내 줘냥");

    /// <summary>입력: 결과 파일 경로 / 반환: 치워 둔 식자 정보에 다음 번역이 되살릴 블록이 있는지 (못 읽어도 있는 셈)</summary>
    internal static bool AsideCarries(string outPath) => LoadAside(outPath) is not { Blocks: { } aside } || aside.Any(Carried);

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
