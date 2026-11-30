using System.Security.Cryptography;
using System.Text.Json;

namespace NekoManga.Core.Pipeline;

/// <summary>결과물의 주인 기록 (그 결과가 어느 원고에서 나왔는지). 결과 폴더의 <c>.neko\&lt;이름&gt;.owner</c> (json)</summary>
/// <remarks>고정 출력 폴더에서 다른 원고가 앞 원고의 결과를 덮어쓰는 것을 막는 근거 (검사는 <c>PipelineRunner.OtherSlotOwner</c>).
/// 안 옮김 (결과 이름이 원고 하나로 정해짐). 식자 사이드카에 안 얹음 (결과 창이 그것을 '다시 식자 가능'으로 읽음).
/// 확장자 .owner는 .json·.png 사이드카와 이름이 겹치지 않게 하려는 것</remarks>
/// <param name="SrcLen">원고 파일 바이트 길이 (경로가 달라져도 같은 원고인지 가리는 근거)</param>
/// <param name="SrcHash">원고 파일 내용의 지문 (<see cref="HashOf"/>). 비어 있으면 이름+길이까지만 봄</param>
internal record ResultOwner(string Source, long SrcLen, DateTime SavedAt, string SrcHash = "")
{
    /// <summary>이 기록이 그 원고의 것인지</summary>
    /// <remarks>경로가 같으면 같은 원고 (고쳐 저장한 원고도). 다르면 이름·길이에 내용 지문도 같아야 함
    /// (bmp 같은 무압축 포맷은 해상도가 같으면 길이가 늘 같아, 지문 없이는 다른 원고의 결과를 덮어씀).
    /// 지문이 없거나 못 내면 이름+길이까지만 봄</remarks>
    /// <returns>같은 원고면 true</returns>
    public bool MatchesSource(string file)
    {
        if (MaskSidecar.SameSource(Source, 0, file)) return true;          // 길이 0 = 경로만 비교
        if (!MaskSidecar.SameSource(Source, SrcLen, file)) return false;   // 이름 또는 길이가 다름
        if (string.IsNullOrEmpty(SrcHash)) return true;   // 지문 없는 기록(옛 기록·못 읽은 원고)은 이름+길이까지만 봄
        var now = HashOf(file);
        // 지금 지문을 못 냈으면 (잠김) 같은 것으로 봄
        return now.Length == 0 || string.Equals(now, SrcHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>원고 파일 내용의 지문 (전체 SHA-256의 앞 16바이트, 16진수 32자)</summary>
    /// <remarks>통째로 읽음. 머리나 표본만 보면 안 됨 (해상도 같은 bmp는 머리가 같고, 여백 넓은 쪽은 표본이 다 흰 줄)</remarks>
    /// <returns>지문, 못 읽으면 빈 문자열</returns>
    internal static string HashOf(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            return Convert.ToHexString(SHA256.HashData(fs), 0, 16);
        }
        catch { return ""; }
    }

    /// <summary>결과 파일에 대응하는 주인 기록 파일의 경로</summary>
    public static string PathFor(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath)!, ".neko", Path.GetFileNameWithoutExtension(outPath) + ".owner");

    /// <summary>이 결과 자리의 주인을 적음 (있던 기록은 무조건 바꿔 씀, 못 쓰면 던짐)</summary>
    /// <remarks>결과물을 쓴 쪽은 이것 대신 <see cref="Record"/>를 부름</remarks>
    /// <returns>적은 기록</returns>
    public static ResultOwner Write(string outPath, string source) => Describe(source).Save(outPath);

    /// <summary>방금 쓴 결과물의 주인을 적음 (결과물을 쓴 뒤에 부름, 못 쓰면 던짐)</summary>
    /// <remarks>기존 기록이 같은 장(이름·길이·지문)을 다른 경로로 가리키고 그 원고가 그대로면 기록을 안 바꿈.
    /// 복사본을 한 번 돌린 것만으로 주인이 넘어가 원래 원고가 제 결과에 막히는 것을 막음</remarks>
    /// <returns>남은 기록 (기존 것을 유지했으면 그것)</returns>
    public static ResultOwner Record(string outPath, string source)
    {
        var now = Describe(source);
        // 기존 주인이 그대로면 유지
        if (Load(outPath) is { } prev && prev.KeepsOwnershipOver(now)) return prev;
        return now.Save(outPath);
    }

    /// <summary>원고 경로로 지금 기록을 만듦 (저장은 안 함)</summary>
    private static ResultOwner Describe(string source)
    {
        string full; try { full = Path.GetFullPath(source); } catch { full = source; }   // 상대 경로 원고(--run)도 다음 실행에서 가려지게 전체 경로로
        return new ResultOwner(full, MaskSidecar.LengthOf(source), DateTime.Now, HashOf(source));
    }

    /// <summary>이 기록을 결과 옆 .neko 폴더에 씀</summary>
    private ResultOwner Save(string outPath)
    {
        ImgIo.WriteAllTextAtomic(PathFor(outPath), JsonSerializer.Serialize(this));   // 임시 파일 뒤 교체 (.neko 폴더가 없으면 만들고, 잠기면 재시도)
        return this;
    }

    /// <summary>기존 기록이 같은 장을 다른 경로로 들고 온 now에게 주인 자리를 안 넘기는지 (<see cref="Record"/>의 규칙)</summary>
    /// <remarks>옛 경로의 원고는 길이까지만 확인함 (지문까지 내면 복사한 폴더를 돌릴 때마다 원래 원고를 또 읽음)</remarks>
    /// <returns>기존 주인을 유지해야 하면 true</returns>
    private bool KeepsOwnershipOver(ResultOwner now) =>
        !string.IsNullOrWhiteSpace(Source) && SrcLen > 0 && SrcLen == now.SrcLen
        && !MaskSidecar.SameSource(Source, 0, now.Source)
        && string.Equals(Path.GetFileName(Source), Path.GetFileName(now.Source), StringComparison.OrdinalIgnoreCase)
        && (string.IsNullOrEmpty(SrcHash) || now.SrcHash.Length == 0 || string.Equals(SrcHash, now.SrcHash, StringComparison.OrdinalIgnoreCase))
        && MaskSidecar.LengthOf(Source) == SrcLen;

    /// <summary>결과 자리의 주인 기록을 읽음</summary>
    /// <remarks>잠김과 '없음'을 갈라야 하는 쪽은 파일 유무를 따로 봄 (사이드카 Load와 같은 계약)</remarks>
    /// <returns>기록, 없거나 못 읽으면(깨짐·잠김) null</returns>
    public static ResultOwner? Load(string outPath)
    {
        try
        {
            var path = PathFor(outPath);
            return File.Exists(path) ? JsonSerializer.Deserialize<ResultOwner>(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }
}
